using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PaperCraft.App.ViewModels;
using PaperCraft.Core;

namespace PaperCraft.Tests.App;

public sealed class EditorWorkflowTests
{
    [Fact]
    public void ImageImport_UndoRedo_ProjectAndRecoveryRoundTrip()
    {
        using var temporary = new TemporaryDirectory();
        var imagePath = Path.Combine(temporary.Path, "source.png");
        CreateTestPng(imagePath);
        var projectPath = Path.Combine(temporary.Path, "workflow.pcraft");
        var recoveryPath = Path.Combine(temporary.Path, "autosave.pcraft");

        RunOnSta(async () =>
        {
            using var editor = new MainWindowViewModel();
            await editor.ImportFilesAsync([imagePath]);

            Assert.Single(editor.Assets);
            Assert.Single(editor.Pages);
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

            await editor.SaveProjectAsync(projectPath);
            await editor.SaveRecoveryAsync(recoveryPath);
            Assert.False(editor.IsDirty);
        });

        RunOnSta(async () =>
        {
            using var restored = new MainWindowViewModel();
            await restored.LoadProjectAsync(projectPath);
            Assert.Single(restored.Assets);
            Assert.Equal(90, restored.Pages[0].Page.Slots[0].RotationDegrees);
            Assert.True(restored.Assets[0].TryGetCachedOcr(
                "windows-local|contain",
                out var cachedText));
            Assert.Equal("cached receipt text", cachedText);
            Assert.Equal("人工修正后的 OCR 汇总", restored.OcrText);
            Assert.Equal(projectPath, restored.ProjectPath);
            Assert.False(restored.IsDirty);

            await restored.LoadRecoveryAsync(recoveryPath);
            Assert.Null(restored.ProjectPath);
            Assert.True(restored.IsDirty);
            Assert.Equal(90, restored.Pages[0].Page.Slots[0].RotationDegrees);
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
    public void StartupPreferences_ApplyGridAndPromptWithoutDirtyingNewProject()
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

            editor.NewProject(3, 2, "新工程提示词", 190, 280);
            Assert.Equal(3, editor.Rows);
            Assert.Equal(2, editor.Columns);
            Assert.Equal("新工程提示词", editor.Prompt);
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
    public void AddBlankPage_InsertsBeforeSelectionAndSelectsInsertedPage()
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
            Assert.Equal(2, editor.SelectedPage?.Number);
            Assert.All(
                editor.Pages[1].Page.Slots,
                static slot => Assert.Null(slot.AssetId));
            Assert.Equal(
                originalFirstPage,
                editor.Pages[0].Page.Slots.Select(static slot => slot.AssetId));
            Assert.Equal(
                originalSecondPage,
                editor.Pages[2].Page.Slots.Select(static slot => slot.AssetId));

            editor.Undo();
            Assert.Equal(2, editor.Pages.Count);
            Assert.Equal(2, editor.SelectedPage?.Number);
            Assert.Equal(
                originalSecondPage,
                editor.Pages[1].Page.Slots.Select(static slot => slot.AssetId));

            editor.Redo();
            Assert.Equal(3, editor.Pages.Count);
            Assert.Equal(2, editor.SelectedPage?.Number);
            Assert.All(
                editor.Pages[1].Page.Slots,
                static slot => Assert.Null(slot.AssetId));

            editor.SelectedPage = null;
            editor.AddBlankPage();

            Assert.Equal(4, editor.Pages.Count);
            Assert.Equal(1, editor.SelectedPage?.Number);
            Assert.All(
                editor.Pages[0].Page.Slots,
                static slot => Assert.Null(slot.AssetId));
            Assert.Equal(
                originalFirstPage,
                editor.Pages[1].Page.Slots.Select(static slot => slot.AssetId));
        });
    }

    [Fact]
    public void EdgeGridAdjustment_EmptyProjectAlwaysKeepsOnePage()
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
