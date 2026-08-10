using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PaperCraft.App.ViewModels;
using PaperCraft.Core;

namespace PaperCraft.Tests.App;

public sealed class EditorWorkflowTests
{
    [Theory]
    [InlineData("每笔交易输出一行四列 TSV", true)]
    [InlineData("你是严格的报销凭证整理器。最终只输出一个 JSON 数组", true)]
    [InlineData("你是严格的报销凭证整理器。根字段固定为 entries。最终只输出合法 JSON。", false)]
    public void PromptMigration_OnlyReplacesKnownLegacyFormats(string prompt, bool expected)
    {
        Assert.Equal(expected, global::PaperCraft.App.MainWindow.IsLegacyReimbursementPrompt(prompt));
    }

    [Fact]
    public void ManualReimbursementDrafts_AreDirectlyEditableAndLimitedToFive()
    {
        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel
            {
                NextReimbursementNumber = 8,
            };

            for (var index = 0; index < 5; index++)
            {
                Assert.True(editor.TryAddManualReimbursementDraft());
            }

            Assert.False(editor.TryAddManualReimbursementDraft());
            Assert.Equal(5, editor.ReimbursementEntries.Count);
            Assert.Equal(13, editor.NextReimbursementNumber);
            Assert.Equal("人工录入", editor.ReimbursementEntries[0].SourceLabel);
            Assert.Equal(8, editor.ReimbursementEntries[0].Number);
            Assert.Equal(12, editor.ReimbursementEntries[4].Number);
            await Task.CompletedTask;
        });
    }

    [Fact]
    public void ReimbursementDraftEditsAndIssueSelection_AreSavedWithWorkspace()
    {
        ProjectPackage? snapshot = null;
        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel
            {
                NextReimbursementNumber = 8,
            };
            Assert.True(editor.TryAddManualReimbursementDraft());
            editor.ReimbursementEntries[0].Summary = "人工修正内容";
            editor.ReimbursementEntries[0].Amount = 16.50m;
            editor.ReimbursementEntries[0].IncludeInIssue = false;
            snapshot = await editor.CreateWorkspacePackageAsync();
        });

        RunOnSta(async () =>
        {
            using var restored = new MainWindowViewModel();
            await restored.LoadWorkspacePackageAsync(snapshot!);

            var draft = Assert.Single(restored.ReimbursementEntries);
            Assert.Equal("人工修正内容", draft.Summary);
            Assert.Equal(16.50m, draft.Amount);
            Assert.False(draft.IncludeInIssue);
            Assert.Equal(9, restored.NextReimbursementNumber);
            Assert.False(restored.IsDirty);

            draft.Amount = 18.80m;
            Assert.True(restored.IsDirty);
        });
    }

    [Fact]
    public void ClearAll_RemovesDerivedDraftDataAndUndoRestoresIt()
    {
        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            editor.OcrText = "本次 OCR";
            editor.AiOutput = "本次 AI";
            Assert.True(editor.TryAddManualReimbursementDraft());

            Assert.True(editor.ClearAllAssets());
            Assert.Empty(editor.ReimbursementEntries);
            Assert.Empty(editor.OcrText);
            Assert.Empty(editor.AiOutput);

            editor.Undo();
            Assert.Single(editor.ReimbursementEntries);
            Assert.Equal("本次 OCR", editor.OcrText);
            Assert.Equal("本次 AI", editor.AiOutput);
            await Task.CompletedTask;
        });
    }

    [Fact]
    public void ImageImport_UndoRedo_DatabasePayloadRoundTrip()
    {
        using var temporary = new TemporaryDirectory();
        var imagePath = Path.Combine(temporary.Path, "source.png");
        CreateTestPng(imagePath);
        ProjectPackage? snapshot = null;

        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            await editor.ImportFilesAsync([imagePath]);

            Assert.Single(editor.Assets);
            Assert.Single(editor.Pages);
            Assert.All(
                editor.Pages[0].Page.Slots,
                static slot => Assert.Null(slot.AssetId));
            editor.AssignAllAssetsToSlots();
            Assert.Equal(editor.Assets[0].Id, editor.Pages[0].Page.Slots[0].AssetId);
            editor.Assets[0].CacheOcr("windows-local|contain", "cached receipt text");
            editor.OcrText = "人工修正后的 OCR 汇总";

            editor.SelectedSlotIndex = 0;
            editor.RotateSelectedSlot();
            Assert.Equal(90, editor.Pages[0].Page.Slots[0].RotationDegrees);
            Assert.True(editor.CanUndo);

            editor.Undo();
            Assert.Equal(0, editor.Pages[0].Page.Slots[0].RotationDegrees);
            editor.Redo();
            Assert.Equal(90, editor.Pages[0].Page.Slots[0].RotationDegrees);

            snapshot = await editor.CreateWorkspacePackageAsync();
        });

        RunOnSta(async () =>
        {
            using var restored = new MainWindowViewModel();
            await restored.LoadWorkspacePackageAsync(snapshot!);
            Assert.Single(restored.Assets);
            Assert.Equal(90, restored.Pages[0].Page.Slots[0].RotationDegrees);
            Assert.True(restored.Assets[0].TryGetCachedOcr(
                "windows-local|contain",
                out var cachedText));
            Assert.Equal("cached receipt text", cachedText);
            Assert.Equal("人工修正后的 OCR 汇总", restored.OcrText);
            Assert.False(restored.IsDirty);
        });
    }

    [Fact]
    public void RemoveRecycledSources_RemovesMatchingAssetsAndTheirSlots()
    {
        using var temporary = new TemporaryDirectory();
        var firstPath = Path.Combine(temporary.Path, "first.png");
        var secondPath = Path.Combine(temporary.Path, "second.png");
        CreateTestPng(firstPath);
        CreateTestPng(secondPath);

        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            await editor.ImportFilesAsync([firstPath, secondPath]);
            editor.AssignAllAssetsToSlots();
            var firstSourceId = editor.Assets[0].WorkingAsset.Asset.SourceFileId;
            var secondAssetId = editor.Assets[1].Id;

            var removed = editor.RemoveRecycledSources([firstSourceId]);

            Assert.Equal(1, removed);
            Assert.Single(editor.Assets);
            Assert.Equal(secondAssetId, editor.Assets[0].Id);
            Assert.Equal(secondAssetId, editor.Pages[0].Page.Slots[0].AssetId);
            Assert.DoesNotContain(
                editor.Pages.SelectMany(static page => page.Page.Slots),
                slot => slot.AssetId != secondAssetId && slot.AssetId.HasValue);
            Assert.True(File.Exists(firstPath));

            editor.Undo();
            Assert.Equal(2, editor.Assets.Count);
            Assert.Equal(2, editor.Pages[0].Page.Slots.Count(slot => slot.AssetId.HasValue));
        });
    }

    [Fact]
    public void InvalidLayoutEdit_IsRejectedAndCurrentSetupRemainsPrintable()
    {
        RunOnSta(() =>
        {
            using var editor = new MainWindowViewModel();
            var originalMargin = editor.Margin;
            var originalGap = editor.Gap;
            var originalSetup = editor.CurrentPageSetup;

            editor.Margin = 1000;
            editor.Gap = 1000;

            Assert.Equal(originalMargin, editor.Margin);
            Assert.Equal(originalGap, editor.Gap);
            Assert.Equal(originalSetup, editor.CurrentPageSetup);
            Assert.NotEmpty(editor.StatusMessage);

            var accepted = editor.SetPrinterPrintableArea(new RectMm(0, 0, 1, 1));

            Assert.False(accepted);
            Assert.Equal(originalSetup, editor.CurrentPageSetup);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void StartupPreferences_ApplyGridAndPromptWithoutDirtyingWorkspace()
    {
        RunOnSta(() =>
        {
            using var editor = new MainWindowViewModel();

            editor.ApplyStartupPreferences(4, 5, "默认报销提示词", 180, 260);

            Assert.Equal(4, editor.Rows);
            Assert.Equal(5, editor.Columns);
            Assert.Equal("默认报销提示词", editor.Prompt);
            Assert.Equal(180, editor.CustomWidth);
            Assert.Equal(260, editor.CustomHeight);
            Assert.Equal(PageOrientation.Landscape, editor.Orientation);
            Assert.False(editor.IsDirty);
            Assert.False(editor.CanUndo);

            editor.ResetWorkspace(3, 2, "默认报销提示词", 190, 280);
            Assert.Equal(3, editor.Rows);
            Assert.Equal(2, editor.Columns);
            Assert.Equal("默认报销提示词", editor.Prompt);
            Assert.Equal(PaperKind.A4, editor.PaperKind);
            Assert.Equal(PageOrientation.Landscape, editor.Orientation);
            Assert.Equal(190, editor.CustomWidth);
            Assert.Equal(280, editor.CustomHeight);
            Assert.Equal(FitMode.Contain, editor.DefaultFitMode);
            Assert.False(editor.IsDirty);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void CustomPaperPreference_UpdatesFutureCustomPaperWithoutChangingA4Layout()
    {
        RunOnSta(() =>
        {
            using var editor = new MainWindowViewModel();
            var a4Size = editor.CurrentPageSetup.Paper.Size;

            Assert.True(editor.ApplyCustomPaperPreference(180, 260));
            Assert.Equal(a4Size, editor.CurrentPageSetup.Paper.Size);
            Assert.Equal(180, editor.CustomWidth);
            Assert.Equal(260, editor.CustomHeight);

            editor.PaperKind = PaperKind.Custom;
            Assert.Equal(new SizeMm(260, 180), editor.CurrentPageSetup.Paper.Size);
            Assert.False(editor.ApplyCustomPaperPreference(180, 260));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void SelectCustomPaper_AppliesSavedSizeAsOneLayoutChange()
    {
        RunOnSta(() =>
        {
            using var editor = new MainWindowViewModel();

            editor.SelectCustomPaper(180, 260);

            Assert.Equal(PaperKind.Custom, editor.PaperKind);
            Assert.Equal(180, editor.CustomWidth);
            Assert.Equal(260, editor.CustomHeight);
            Assert.True(editor.IsCustomPaper);
            Assert.True(editor.IsLandscape);
            Assert.True(editor.CanUndo);

            editor.Undo();
            Assert.Equal(PaperKind.A4, editor.PaperKind);
            Assert.Equal(210, editor.CustomWidth);
            Assert.Equal(297, editor.CustomHeight);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void EdgeGridAdjustment_CompactsAssignmentsAndPreservesPresentation()
    {
        using var temporary = new TemporaryDirectory();
        var imagePaths = Enumerable.Range(1, 7)
            .Select(index => Path.Combine(temporary.Path, $"source-{index}.png"))
            .ToArray();
        foreach (var imagePath in imagePaths)
        {
            CreateTestPng(imagePath);
        }

        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            await editor.ImportFilesAsync(imagePaths);
            editor.AssignAllAssetsToSlots();
            var assetIds = editor.Assets.Select(static asset => asset.Id).ToArray();

            editor.SelectedSlotIndex = 1;
            editor.ClearSelectedSlot();
            editor.SelectedSlotIndex = 2;
            editor.RotateSelectedSlotLeft();
            editor.SetSelectedSlotFitMode(FitMode.Cover);
            Assert.Equal(270, editor.Pages[0].Page.Slots[2].RotationDegrees);

            Assert.True(editor.AdjustGrid(GridEdge.Top, -1));
            Assert.Equal(1, editor.Rows);
            Assert.Equal(3, editor.Columns);
            Assert.Equal(2, editor.Pages.Count);
            Assert.Equal(
                [assetIds[0], assetIds[2], assetIds[3], assetIds[4], assetIds[5], assetIds[6]],
                editor.Pages
                    .SelectMany(static page => page.Page.Slots)
                    .Select(static slot => slot.AssetId)
                    .ToArray());
            Assert.Equal(270, editor.Pages[0].Page.Slots[1].RotationDegrees);
            Assert.Equal(FitMode.Cover, editor.Pages[0].Page.Slots[1].FitModeOverride);
            Assert.Equal(1, editor.SelectedPage?.Number);
            Assert.Equal(1, editor.SelectedSlotIndex);
            Assert.All(editor.Pages, static page => Assert.NotNull(page.Preview));
            Assert.Equal(7, editor.Assets.Count);

            editor.Undo();
            Assert.Equal(2, editor.Rows);
            Assert.Equal(3, editor.Columns);
            Assert.Equal(2, editor.Pages.Count);
            Assert.Null(editor.Pages[0].Page.Slots[1].AssetId);
            Assert.Equal(assetIds[2], editor.Pages[0].Page.Slots[2].AssetId);
            Assert.Equal(270, editor.Pages[0].Page.Slots[2].RotationDegrees);

            editor.Redo();
            Assert.Equal(1, editor.Rows);
            Assert.Equal(3, editor.Columns);
            Assert.Equal(2, editor.Pages.Count);
            Assert.Equal(assetIds[2], editor.Pages[0].Page.Slots[1].AssetId);

            Assert.True(editor.AdjustGrid(GridEdge.Bottom, 1));
            Assert.Equal(2, editor.Rows);
            Assert.Single(editor.Pages);
            Assert.Equal(
                [assetIds[0], assetIds[2], assetIds[3], assetIds[4], assetIds[5], assetIds[6]],
                editor.Pages[0].Page.Slots
                    .Select(static slot => slot.AssetId)
                    .ToArray());

            editor.Undo();
            Assert.Equal(1, editor.Rows);
            Assert.Equal(2, editor.Pages.Count);
            editor.Redo();
            Assert.Equal(2, editor.Rows);
            Assert.Single(editor.Pages);

            Assert.True(editor.AdjustGrid(GridEdge.Left, 1));
            Assert.Equal(4, editor.Columns);
            Assert.Equal(
                [assetIds[0], assetIds[2], assetIds[3], assetIds[4], assetIds[5], assetIds[6], null, null],
                editor.Pages[0].Page.Slots
                    .Select(static slot => slot.AssetId)
                    .ToArray());
            Assert.Equal(270, editor.Pages[0].Page.Slots[1].RotationDegrees);
            Assert.Equal(FitMode.Cover, editor.Pages[0].Page.Slots[1].FitModeOverride);

            Assert.True(editor.AdjustGrid(GridEdge.Right, -1));
            Assert.Equal(3, editor.Columns);
            Assert.Equal(
                [assetIds[0], assetIds[2], assetIds[3], assetIds[4], assetIds[5], assetIds[6]],
                editor.Pages[0].Page.Slots
                    .Select(static slot => slot.AssetId)
                    .ToArray());
            Assert.Throws<ArgumentOutOfRangeException>(
                () => editor.AdjustGrid((GridEdge)999, 1));
        });
    }

    [Fact]
    public void AddBlankPage_InsertsAfterSelectionAndSelectsInsertedPage()
    {
        using var temporary = new TemporaryDirectory();
        var imagePaths = Enumerable.Range(1, 7)
            .Select(index => Path.Combine(temporary.Path, $"page-source-{index}.png"))
            .ToArray();
        foreach (var imagePath in imagePaths)
        {
            CreateTestPng(imagePath);
        }

        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            await editor.ImportFilesAsync(imagePaths);
            editor.AssignAllAssetsToSlots();
            Assert.Equal(2, editor.Pages.Count);
            var originalFirstPage = editor.Pages[0].Page.Slots
                .Select(static slot => slot.AssetId)
                .ToArray();
            var originalSecondPage = editor.Pages[1].Page.Slots
                .Select(static slot => slot.AssetId)
                .ToArray();

            editor.SelectedPage = editor.Pages[1];
            editor.AddBlankPage();

            Assert.Equal(3, editor.Pages.Count);
            Assert.Equal(3, editor.SelectedPage?.Number);
            Assert.All(
                editor.Pages[2].Page.Slots,
                static slot => Assert.Null(slot.AssetId));
            Assert.Equal(
                originalFirstPage,
                editor.Pages[0].Page.Slots.Select(static slot => slot.AssetId));
            Assert.Equal(
                originalSecondPage,
                editor.Pages[1].Page.Slots.Select(static slot => slot.AssetId));

            editor.Undo();
            Assert.Equal(2, editor.Pages.Count);
            Assert.Equal(2, editor.SelectedPage?.Number);
            Assert.Equal(
                originalSecondPage,
                editor.Pages[1].Page.Slots.Select(static slot => slot.AssetId));

            editor.Redo();
            Assert.Equal(3, editor.Pages.Count);
            Assert.Equal(3, editor.SelectedPage?.Number);
            Assert.All(
                editor.Pages[2].Page.Slots,
                static slot => Assert.Null(slot.AssetId));

            editor.SelectedPage = null;
            editor.AddBlankPage();

            Assert.Equal(4, editor.Pages.Count);
            Assert.Equal(4, editor.SelectedPage?.Number);
            Assert.All(
                editor.Pages[3].Page.Slots,
                static slot => Assert.Null(slot.AssetId));
            Assert.Equal(
                originalFirstPage,
                editor.Pages[0].Page.Slots.Select(static slot => slot.AssetId));
        });
    }

    [Fact]
    public void GridResize_IsPerPageAndNewPageInheritsCurrentProportions()
    {
        RunOnSta(() =>
        {
            using var editor = new MainWindowViewModel();
            var originalWidths = editor.Pages[0].Page.Slots
                .Where(static slot => slot.Row == 0)
                .Select(static slot => slot.Bounds.Width)
                .ToArray();
            editor.AddBlankPage();

            editor.BeginGridResize(GridAxis.Columns, boundaryIndex: 0);
            editor.UpdateGridResize(deltaMillimeters: 18);
            editor.CompleteGridResize();

            var resizedWidths = editor.Pages[1].Page.Slots
                .Where(static slot => slot.Row == 0)
                .Select(static slot => slot.Bounds.Width)
                .ToArray();
            Assert.Equal(originalWidths, editor.Pages[0].Page.Slots
                .Where(static slot => slot.Row == 0)
                .Select(static slot => slot.Bounds.Width));
            Assert.NotEqual(originalWidths[0], resizedWidths[0]);
            Assert.Equal(
                originalWidths.Sum(),
                resizedWidths.Sum(),
                precision: 8);

            editor.AddBlankPage();
            Assert.Equal(
                resizedWidths,
                editor.Pages[2].Page.Slots
                    .Where(static slot => slot.Row == 0)
                    .Select(static slot => slot.Bounds.Width));

            editor.SelectedPage = editor.Pages[1];
            editor.ResetCurrentPageGridAxis(GridAxis.Columns);
            Assert.Equal(originalWidths, editor.Pages[1].Page.Slots
                .Where(static slot => slot.Row == 0)
                .Select(static slot => slot.Bounds.Width));
            editor.Undo();
            Assert.Equal(resizedWidths, editor.Pages[1].Page.Slots
                .Where(static slot => slot.Row == 0)
                .Select(static slot => slot.Bounds.Width));

            editor.Undo();
            Assert.Equal(2, editor.Pages.Count);
            editor.Undo();
            Assert.Equal(originalWidths, editor.Pages[1].Page.Slots
                .Where(static slot => slot.Row == 0)
                .Select(static slot => slot.Bounds.Width));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void DoubleClickAssignment_CanAppendTheSameAssetRepeatedly()
    {
        using var temporary = new TemporaryDirectory();
        var imagePath = Path.Combine(temporary.Path, "repeat.png");
        CreateTestPng(imagePath);

        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            await editor.ImportFilesAsync([imagePath]);
            editor.SelectedAsset = editor.Assets[0];

            editor.AssignSelectedAssetToFirstSlotOfCurrentPage();
            editor.AssignSelectedAssetToFirstSlotOfCurrentPage();
            editor.AssignSelectedAssetToFirstSlotOfCurrentPage();

            Assert.Equal(
                [editor.Assets[0].Id, editor.Assets[0].Id, editor.Assets[0].Id],
                editor.Pages[0].Page.Slots
                    .Take(3)
                    .Select(static slot => slot.AssetId));
            Assert.Equal(1, editor.SelectedPage?.Number);
            Assert.Equal(2, editor.SelectedSlotIndex);

            editor.Undo();
            Assert.Null(editor.Pages[0].Page.Slots[2].AssetId);
        });
    }

    [Fact]
    public void SlotCrop_IsUndoableResettableAndPersisted()
    {
        using var temporary = new TemporaryDirectory();
        var imagePath = Path.Combine(temporary.Path, "crop-source.png");
        CreateTestPng(imagePath);
        var crop = new ImageCrop(0.1, 0.2, 0.15, 0.05);
        ProjectPackage? snapshot = null;

        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            await editor.ImportFilesAsync([imagePath]);
            editor.AssignAllAssetsToSlots();
            editor.SelectedSlotIndex = 0;

            editor.BeginSlotCrop(0);
            editor.UpdateSlotCrop(crop);
            editor.CompleteSlotCrop();

            Assert.Equal(crop, editor.Pages[0].Page.Slots[0].Crop);
            editor.Undo();
            Assert.True(editor.Pages[0].Page.Slots[0].Crop.IsEmpty);
            editor.Redo();
            Assert.Equal(crop, editor.Pages[0].Page.Slots[0].Crop);

            editor.ResetSelectedSlotCrop();
            Assert.True(editor.Pages[0].Page.Slots[0].Crop.IsEmpty);
            editor.Undo();
            Assert.Equal(crop, editor.Pages[0].Page.Slots[0].Crop);
            snapshot = await editor.CreateWorkspacePackageAsync();
        });

        RunOnSta(async () =>
        {
            using var restored = new MainWindowViewModel();
            await restored.LoadWorkspacePackageAsync(snapshot!);
            Assert.Equal(crop, restored.Pages[0].Page.Slots[0].Crop);
        });
    }

    [Fact]
    public void AssignFirstSlotAndClearAll_AreScopedUndoableOperations()
    {
        using var temporary = new TemporaryDirectory();
        var firstPath = Path.Combine(temporary.Path, "first.png");
        var secondPath = Path.Combine(temporary.Path, "second.png");
        CreateTestPng(firstPath);
        CreateTestPng(secondPath);

        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            await editor.ImportFilesAsync([firstPath, secondPath]);
            var selectedAssetId = editor.Assets[0].Id;
            editor.SelectedAsset = editor.Assets[0];
            editor.AddBlankPage();

            editor.AssignSelectedAssetToFirstSlotOfCurrentPage();

            Assert.Equal(2, editor.SelectedPage?.Number);
            Assert.Equal(0, editor.SelectedSlotIndex);
            Assert.Equal(selectedAssetId, editor.Pages[1].Page.Slots[0].AssetId);
            Assert.All(
                editor.Pages[0].Page.Slots,
                static slot => Assert.Null(slot.AssetId));

            Assert.True(editor.ClearAllAssets());
            Assert.Empty(editor.Assets);
            Assert.Single(editor.Pages);
            Assert.All(
                editor.Pages[0].Page.Slots,
                static slot => Assert.Null(slot.AssetId));
            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));

            editor.Undo();
            Assert.Equal(2, editor.Assets.Count);
            Assert.Equal(selectedAssetId, editor.Pages[1].Page.Slots[0].AssetId);
            Assert.True(editor.ClearAllAssets());
            Assert.False(editor.ClearAllAssets());
        });
    }

    [Fact]
    public void EdgeGridAdjustment_EmptyWorkspaceAlwaysKeepsOnePage()
    {
        RunOnSta(() =>
        {
            using var editor = new MainWindowViewModel();

            Assert.True(editor.AdjustGrid(GridEdge.Top, -1));
            Assert.True(editor.AdjustGrid(GridEdge.Left, -1));

            Assert.Equal(1, editor.Rows);
            Assert.Equal(2, editor.Columns);
            Assert.Single(editor.Pages);
            Assert.All(
                editor.Pages[0].Page.Slots,
                static slot => Assert.Null(slot.AssetId));
            return Task.CompletedTask;
        });
    }

    private static void RunOnSta(Func<Task> action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action().GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(
                $"STA workflow failed: {failure}");
        }
    }

    private static void CreateTestPng(string path)
    {
        const int width = 32;
        const int height = 20;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = 40;
            pixels[index + 1] = 120;
            pixels[index + 2] = 220;
            pixels[index + 3] = 255;
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "PaperCraft.Tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
