using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Printing;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PaperCraft.App.Services.Files;
using PaperCraft.App.Services.Importing;
using PaperCraft.App.Services.Intelligence;
using PaperCraft.App.Services.Printing;
using PaperCraft.App.Services.Reimbursement;
using PaperCraft.App.Services.Rendering;
using PaperCraft.App.Services.Settings;
using PaperCraft.App.ViewModels;
using PaperCraft.App.Views;
using PaperCraft.Core;
using CoreOrientation = PaperCraft.Core.PageOrientation;
using PrintOrientation = System.Printing.PageOrientation;

namespace PaperCraft.App;

public partial class MainWindow : Window
{
    private const string LegacyReimbursementPromptMarker = "每笔交易输出一行四列 TSV";

    private sealed record PreparedReimbursementEvidence(
        ReimbursementEntry Entry,
        byte[] Png,
        string DestinationPath);

    private readonly MainWindowViewModel _viewModel = new();
    private readonly WpfPrinterCatalog _printerCatalog = new();
    private readonly WpfPrintTicketService _printTicketService = new();
    private readonly WpfPrintJobService _printJobService = new();
    private readonly SafeSourceFileService _sourceFileService = new();
    private readonly WindowsShellContextMenu _shellContextMenu = new();
    private readonly WpfPageRenderService _pageRenderer = new();
    private readonly ReimbursementFormPrintService _reimbursementFormPrintService = new();
    private readonly ReimbursementLedgerStore _reimbursementLedgerStore = new();
    private readonly ReimbursementHistoryStore _reimbursementHistoryStore = new();
    private readonly PdfPageRenderer _pdfRenderer = new();
    private readonly LocalSettingsStore _settingsStore = new();
    private readonly HttpClient _httpClient = new();
    private readonly DispatcherTimer _recoveryTimer;
    private readonly Dictionary<Guid, BitmapSource> _detailImageCache = [];
    private readonly Queue<Guid> _detailImageCacheOrder = [];
    private readonly string _recoveryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PaperCraft",
        "Recovery",
        "autosave.pcraft");
    private ApplicationSettings _settings = new();
    private PrinterCapabilitiesSnapshot? _printerCapabilities;
    private CancellationTokenSource? _operationCancellation;
    private CancellationTokenSource? _assetPreviewCancellation;
    private CancellationTokenSource? _slotDetailCancellation;
    private bool _allowClose;
    private bool _isBusy;
    private bool _isSavingRecovery;
    private bool _isClosing;
    private bool _startupPreferencesApplied;
    private long _lastRecoveryVersion = -1;

    public MainWindow()
    {
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
        InitializeComponent();
        DataContext = _viewModel;

        PaperPreview.SlotSelected += (_, index) => _viewModel.SelectedSlotIndex = index;
        PaperPreview.SlotSwapRequested += (_, move) => _viewModel.SwapSlots(move.Source, move.Target);
        PaperPreview.DetailImageRequested += PaperPreview_DetailImageRequested;
        PaperPreview.GridResizeStarted += (_, resize) =>
            _viewModel.BeginGridResize(resize.Axis, resize.BoundaryIndex);
        PaperPreview.GridResizeDeltaChanged += (_, deltaMm) =>
            _viewModel.UpdateGridResize(deltaMm);
        PaperPreview.GridResizeCompleted += (_, _) =>
            _viewModel.CompleteGridResize();
        PaperPreview.GridResizeResetRequested += (_, axis) =>
            _viewModel.ResetCurrentPageGridAxis(axis);
        PaperPreview.SlotCropStarted += (_, slotIndex) =>
        {
            _viewModel.SelectedSlotIndex = slotIndex;
            _viewModel.BeginSlotCrop(slotIndex);
        };
        PaperPreview.SlotCropChanged += (_, crop) =>
            _viewModel.UpdateSlotCrop(crop);
        PaperPreview.SlotCropCompleted += (_, _) =>
            _viewModel.CompleteSlotCrop();
        PaperPreview.SlotCropResetRequested += (_, slotIndex) =>
        {
            _viewModel.SelectedSlotIndex = slotIndex;
            _viewModel.ResetSelectedSlotCrop();
        };
        _viewModel.Pages.CollectionChanged += Pages_CollectionChanged;
        _recoveryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(20),
        };
        _recoveryTimer.Tick += RecoveryTimer_Tick;
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RunUiOperationAsync(
            async token =>
            {
                CleanupStalePrintCaches();
                await LoadSettingsAsync(token);
                RefreshPrinters();
                await TryRestoreRecoveryAsync(token);
                UpgradeLegacyProjectPrompt();
            },
            "初始化失败");
        _recoveryTimer.Start();
    }

    private void Pages_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel.Pages.Count > 0)
        {
            CustomPageRangeText.Text = $"1-{_viewModel.Pages.Count}";
        }
    }

    private async void ImportFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = CreateImportDialog("导入图片或 PDF");
        if (dialog.ShowDialog(this) == true)
        {
            await ImportPathsAsync(dialog.FileNames);
        }
    }

    private async void ImportIntoSelectedSlot_Click(object sender, RoutedEventArgs e)
    {
        var dialog = CreateImportDialog("导入到当前槽位");
        if (dialog.ShowDialog(this) == true)
        {
            await ImportPathsAsync(dialog.FileNames, replaceSelectedSlot: true);
        }
    }

    private async void PasteIntoSelectedSlot_Click(object sender, RoutedEventArgs e) =>
        await PasteClipboardAsync(replaceSelectedSlot: true);

    private void ResetSelectedSlotCrop_Click(object sender, RoutedEventArgs e) =>
        _viewModel.ResetSelectedSlotCrop();

    private static OpenFileDialog CreateImportDialog(string title) =>
        new()
        {
            Title = title,
            Multiselect = true,
            Filter = "支持的素材|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff;*.pdf|" +
                     "图片|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.tif;*.tiff|PDF|*.pdf|所有文件|*.*",
        };

    private async Task ImportPathsAsync(IEnumerable<string> paths)
    {
        await ImportPathsAsync(paths, replaceSelectedSlot: false);
    }

    private async Task ImportPathsAsync(
        IEnumerable<string> paths,
        bool replaceSelectedSlot)
    {
        var supported = paths
            .Where(AssetImportService.IsSupportedFile)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (supported.Length == 0)
        {
            ShowInformation("没有可导入的图片或 PDF。", "导入素材");
            return;
        }

        await RunUiOperationAsync(
            token => replaceSelectedSlot
                ? _viewModel.ImportFilesIntoSelectedSlotAsync(supported, token)
                : _viewModel.ImportFilesAsync(supported, token),
            "导入失败");
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            await ImportPathsAsync(paths);
        }
    }

    private void AssetList_MouseDoubleClick(object sender, MouseButtonEventArgs e) =>
        _viewModel.AssignSelectedAssetToFirstSlotOfCurrentPage();

    private void AssignSelectedAsset_Click(object sender, RoutedEventArgs e) =>
        _viewModel.AssignSelectedAssetToSlot();

    private void AssignAllAssets_Click(object sender, RoutedEventArgs e) =>
        _viewModel.AssignAllAssetsToSlots();

    private void ClearAllAssets_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.ClearAllAssets())
        {
            return;
        }

        CancelAssetPreviewRequest();
        _slotDetailCancellation?.Cancel();
        PaperPreview.ClearDetailImage();
        _detailImageCache.Clear();
        _detailImageCacheOrder.Clear();
    }

    private void RemoveAssetCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement
            {
                DataContext: AssetItemViewModel asset,
            })
        {
            return;
        }

        CancelAllAssetRecycleConfirmations();
        _viewModel.SelectedAsset = asset;
        _viewModel.RemoveSelectedAsset();
        ClearPreviewImageCaches();
        e.Handled = true;
    }

    private void ArmAssetRecycle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement
            {
                DataContext: AssetItemViewModel asset,
            } ||
            !asset.CanRecycleSource)
        {
            return;
        }

        CancelAllAssetRecycleConfirmations(asset);
        _viewModel.SelectedAsset = asset;
        asset.IsRecycleConfirmationVisible = true;
        _viewModel.StatusMessage = asset.WorkingAsset.Asset.Kind == AssetKind.PdfPage
            ? "再次确认：将 PDF 原文件移入回收站，并移除它的全部页面"
            : "再次确认：将原文件移入回收站并移除素材";
        e.Handled = true;
    }

    private void CancelAssetRecycle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement
            {
                DataContext: AssetItemViewModel asset,
            })
        {
            asset.IsRecycleConfirmationVisible = false;
            _viewModel.StatusMessage = "已取消删除源文件";
        }

        e.Handled = true;
    }

    private void AssetList_PreviewMouseRightButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        var container = ItemsControl.ContainerFromElement(
            AssetList,
            e.OriginalSource as DependencyObject) as ListBoxItem;
        if (container?.DataContext is not AssetItemViewModel asset)
        {
            return;
        }

        CancelAllAssetRecycleConfirmations();
        _viewModel.SelectedAsset = asset;
        var screenPosition = PointToScreen(e.GetPosition(this));
        if (!_shellContextMenu.Show(
                this,
                asset.SourcePath,
                screenPosition,
                out var error))
        {
            _viewModel.StatusMessage =
                $"无法打开源文件菜单：{DiagnosticRedactor.Redact(error ?? "未知错误")}";
        }
        else if (!File.Exists(asset.SourcePath))
        {
            _viewModel.StatusMessage =
                "源文件已被移动或删除；工程内缓存仍可预览、保存和打印";
        }

        asset.RefreshSourceAvailability();
        e.Handled = true;
    }

    private void ConfirmAssetRecycle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement
            {
                DataContext: AssetItemViewModel asset,
            } ||
            !asset.IsRecycleConfirmationVisible)
        {
            return;
        }

        var sourceId = asset.WorkingAsset.Asset.SourceFileId;
        var sourceName = Path.GetFileName(asset.SourcePath);
        var result = _sourceFileService.Recycle(
            new SourceFileCandidate(asset.SourcePath, IsEligible: true));
        asset.IsRecycleConfirmationVisible = false;
        if (!result.IsCleanupComplete)
        {
            _viewModel.StatusMessage =
                $"未删除“{sourceName}”：{DiagnosticRedactor.Redact(result.Message)}";
            e.Handled = true;
            return;
        }

        var removedCount = _viewModel.RemoveRecycledSources([sourceId]);
        ClearPreviewImageCaches();
        _viewModel.StatusMessage = result.WasRecycled
            ? $"“{sourceName}”已移入回收站，并移除 {removedCount} 项素材"
            : $"原文件已不存在，已移除 {removedCount} 项素材";
        e.Handled = true;
    }

    private async void AssetThumbnail_MouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement
            {
                DataContext: AssetItemViewModel asset,
            })
        {
            return;
        }

        _viewModel.SelectedAsset = asset;
        CancelAssetPreviewRequest();
        var cancellation = new CancellationTokenSource();
        _assetPreviewCancellation = cancellation;
        try
        {
            var image = await GetDetailImageAsync(asset, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var preview = new AssetPreviewWindow(asset.DisplayName, image)
            {
                Owner = this,
            };
            preview.ShowDialog();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidDataException or NotSupportedException or ArgumentException)
        {
            _viewModel.StatusMessage =
                $"素材预览失败：{DiagnosticRedactor.Redact(exception.Message)}";
        }
        finally
        {
            if (ReferenceEquals(_assetPreviewCancellation, cancellation))
            {
                _assetPreviewCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private async void PaperPreview_DetailImageRequested(object? sender, Guid assetId)
    {
        _slotDetailCancellation?.Cancel();
        var asset = _viewModel.Assets.FirstOrDefault(candidate => candidate.Id == assetId);
        if (asset is null)
        {
            _slotDetailCancellation = null;
            PaperPreview.ClearDetailImage();
            return;
        }

        var cancellation = new CancellationTokenSource();
        _slotDetailCancellation = cancellation;
        try
        {
            var image = await GetDetailImageAsync(asset, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (ReferenceEquals(_slotDetailCancellation, cancellation))
            {
                PaperPreview.SetDetailImage(assetId, image);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidDataException or NotSupportedException or ArgumentException)
        {
            PaperPreview.ClearDetailImage();
            _viewModel.StatusMessage =
                $"放大镜预览失败：{DiagnosticRedactor.Redact(exception.Message)}";
        }
        finally
        {
            if (ReferenceEquals(_slotDetailCancellation, cancellation))
            {
                _slotDetailCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void CancelAssetPreviewRequest()
    {
        _assetPreviewCancellation?.Cancel();
        _assetPreviewCancellation = null;
    }

    private void ClearPreviewImageCaches()
    {
        CancelAssetPreviewRequest();
        _slotDetailCancellation?.Cancel();
        _slotDetailCancellation = null;
        PaperPreview.ClearDetailImage();
        _detailImageCache.Clear();
        _detailImageCacheOrder.Clear();
    }

    private void CancelAllAssetRecycleConfirmations(
        AssetItemViewModel? except = null)
    {
        foreach (var asset in _viewModel.Assets)
        {
            if (!ReferenceEquals(asset, except))
            {
                asset.IsRecycleConfirmationVisible = false;
            }
        }
    }

    private void AddPage_Click(object sender, RoutedEventArgs e) =>
        _viewModel.AddBlankPage();

    private void DeletePage_Click(object sender, RoutedEventArgs e) =>
        _viewModel.DeleteCurrentPage();

    private void MovePageUp_Click(object sender, RoutedEventArgs e) =>
        _viewModel.MoveCurrentPage(-1);

    private void MovePageDown_Click(object sender, RoutedEventArgs e) =>
        _viewModel.MoveCurrentPage(1);

    private void ClearSlot_Click(object sender, RoutedEventArgs e) =>
        _viewModel.ClearSelectedSlot();

    private void RotateSlot_Click(object sender, RoutedEventArgs e)
    {
        var direction = sender switch
        {
            FrameworkElement { Tag: string tag } => tag,
            _ => "Right",
        };
        if (string.Equals(direction, "Left", StringComparison.Ordinal))
        {
            _viewModel.RotateSelectedSlotLeft();
            return;
        }

        _viewModel.RotateSelectedSlotRight();
    }

    private void SetSlotFitMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string mode })
        {
            return;
        }

        _viewModel.SetSelectedSlotFitMode(mode switch
        {
            "Contain" => FitMode.Contain,
            "Cover" => FitMode.Cover,
            "ActualSize" => FitMode.ActualSize,
            _ => null,
        });
    }

    private void OpenButtonMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button)
        {
            return;
        }

        menu.DataContext = button.DataContext;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void SetPaperKind_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value } &&
            Enum.TryParse<PaperKind>(value, out var paperKind))
        {
            if (paperKind == PaperKind.Custom)
            {
                _viewModel.SelectCustomPaper(
                    _settings.CustomPaperWidthMm,
                    _settings.CustomPaperHeightMm);
            }
            else
            {
                _viewModel.PaperKind = paperKind;
            }
        }
    }

    private void SetOrientation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value } &&
            Enum.TryParse<CoreOrientation>(value, out var orientation))
        {
            _viewModel.Orientation = orientation;
        }
    }

    private void SetDefaultFitMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value } &&
            Enum.TryParse<FitMode>(value, out var fitMode))
        {
            _viewModel.DefaultFitMode = fitMode;
        }
    }

    private void AdjustGridEdge_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string action })
        {
            return;
        }

        var parts = action.Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !Enum.TryParse<GridEdge>(parts[0], out var edge) ||
            !int.TryParse(parts[1], out var delta))
        {
            return;
        }

        _viewModel.AdjustGrid(edge, delta);
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => _viewModel.Undo();

    private void Redo_Click(object sender, RoutedEventArgs e) => _viewModel.Redo();

    private async void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (await ConfirmDiscardOrSaveAsync())
        {
            var currentRows = _viewModel.Rows;
            var currentColumns = _viewModel.Columns;
            DeleteRecoveryFile();
            _viewModel.NewProject(
                currentRows,
                currentColumns,
                GetDefaultAiProfile(_settings)?.DefaultPrompt,
                _settings.CustomPaperWidthMm,
                _settings.CustomPaperHeightMm);
        }
    }

    private async void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardOrSaveAsync())
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "打开纸匠工程",
            Filter = "纸匠工程|*.pcraft|所有文件|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var opened = await RunUiOperationAsync(
            token => _viewModel.LoadProjectAsync(dialog.FileName, token),
            "打开工程失败");
        if (opened)
        {
            DeleteRecoveryFile();
        }
    }

    private async void SaveProject_Click(object sender, RoutedEventArgs e) =>
        await SaveProjectWithDialogAsync();

    private async Task<bool> SaveProjectWithDialogAsync()
    {
        var path = _viewModel.ProjectPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            var dialog = new SaveFileDialog
            {
                Title = "保存纸匠工程",
                Filter = "纸匠工程|*.pcraft",
                DefaultExt = ".pcraft",
                AddExtension = true,
                FileName = SanitizeFileName(_viewModel.ProjectName),
            };
            if (dialog.ShowDialog(this) != true)
            {
                return false;
            }

            path = dialog.FileName;
        }

        var saved = await RunUiOperationAsync(
            token => _viewModel.SaveProjectAsync(path, token),
            "保存工程失败");
        if (saved)
        {
            DeleteRecoveryFile();
        }

        return saved;
    }

    private async void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow(_settingsStore)
        {
            Owner = this,
        };
        if (window.ShowDialog() == true)
        {
            await RunUiOperationAsync(LoadSettingsAsync, "刷新设置失败");
        }
    }

    private async Task LoadSettingsAsync(CancellationToken cancellationToken)
    {
        _settings = await _settingsStore.LoadAsync(cancellationToken);
        var changed = EnsureDefaultProfiles(_settings);
        if (changed)
        {
            await _settingsStore.SaveAsync(_settings, cancellationToken);
        }

        if (!_startupPreferencesApplied)
        {
            _viewModel.ApplyStartupPreferences(
                _settings.LastGridRows,
                _settings.LastGridColumns,
                GetDefaultAiProfile(_settings)?.DefaultPrompt,
                _settings.CustomPaperWidthMm,
                _settings.CustomPaperHeightMm);
            _startupPreferencesApplied = true;
        }

        var ledger = await _reimbursementLedgerStore.LoadAsync(
            _settings.ReimbursementArchiveRoot,
            cancellationToken);
        _viewModel.NextReimbursementNumber = ledger.NextNumber;
    }

    private async Task TryRestoreRecoveryAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_recoveryPath))
        {
            return;
        }

        try
        {
            await _viewModel.LoadRecoveryAsync(_recoveryPath, cancellationToken);
            _lastRecoveryVersion = _viewModel.ChangeVersion;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DeleteRecoveryFile();
            _viewModel.StatusMessage = $"上次工作状态无法恢复，已使用新工程：{exception.Message}";
        }
    }

    private async void RecoveryTimer_Tick(object? sender, EventArgs e)
    {
        if (_isBusy ||
            _isSavingRecovery ||
            !_viewModel.IsDirty ||
            _lastRecoveryVersion == _viewModel.ChangeVersion)
        {
            return;
        }

        await SaveRecoverySnapshotAsync();
    }

    private async Task<bool> SaveRecoverySnapshotAsync()
    {
        _isSavingRecovery = true;
        var versionBeingSaved = _viewModel.ChangeVersion;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_recoveryPath)!);
            await _viewModel.SaveRecoveryAsync(_recoveryPath);
            _lastRecoveryVersion = versionBeingSaved;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _viewModel.StatusMessage = $"工作状态自动保存失败：{exception.Message}";
            return false;
        }
        finally
        {
            _isSavingRecovery = false;
        }
    }

    private void DeleteRecoveryFile()
    {
        try
        {
            if (File.Exists(_recoveryPath))
            {
                File.Delete(_recoveryPath);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            _viewModel.StatusMessage =
                $"旧恢复副本暂未清理：{exception.Message}";
        }
    }

    private static bool EnsureDefaultProfiles(ApplicationSettings settings)
    {
        var changed = false;
        if (!double.IsFinite(settings.CustomPaperWidthMm) ||
            settings.CustomPaperWidthMm is < 20 or > 2000)
        {
            settings.CustomPaperWidthMm = 210;
            changed = true;
        }

        if (!double.IsFinite(settings.CustomPaperHeightMm) ||
            settings.CustomPaperHeightMm is < 20 or > 2000)
        {
            settings.CustomPaperHeightMm = 297;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(settings.ReimbursementArchiveRoot))
        {
            settings.ReimbursementArchiveRoot = @"C:\证件\纸匠报销归档";
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(settings.ReimbursementUnit))
        {
            settings.ReimbursementUnit = "IT";
            changed = true;
        }

        if (!double.IsFinite(settings.ReimbursementFormWidthMm) ||
            settings.ReimbursementFormWidthMm is < 50 or > 500)
        {
            settings.ReimbursementFormWidthMm = 210;
            changed = true;
        }

        if (!double.IsFinite(settings.ReimbursementFormHeightMm) ||
            settings.ReimbursementFormHeightMm is < 50 or > 500)
        {
            settings.ReimbursementFormHeightMm = 110;
            changed = true;
        }

        if (!double.IsFinite(settings.ReimbursementFormOffsetXmm) ||
            settings.ReimbursementFormOffsetXmm is < -100 or > 100)
        {
            settings.ReimbursementFormOffsetXmm = 0;
            changed = true;
        }

        if (!double.IsFinite(settings.ReimbursementFormOffsetYmm) ||
            settings.ReimbursementFormOffsetYmm is < -100 or > 100)
        {
            settings.ReimbursementFormOffsetYmm = 0;
            changed = true;
        }

        if (!double.IsFinite(settings.ReimbursementFormScale) ||
            settings.ReimbursementFormScale is < 0.5 or > 2)
        {
            settings.ReimbursementFormScale = 1;
            changed = true;
        }

        if (settings.OcrProviders.Count == 0)
        {
            settings.OcrProviders.Add(ProviderProfiles.TencentGeneralInvoiceOcr("tencent-default"));
            settings.OcrProviders.Add(ProviderProfiles.TencentGeneralAccurateOcr("tencent-default"));
            settings.OcrProviders.Add(ProviderProfiles.WindowsLocalOcr("zh-Hans"));
            settings.SelectedOcrProviderId = settings.OcrProviders[0].Id;
            changed = true;
        }

        if (settings.AiProviders.Count == 0)
        {
            settings.AiProviders.Add(ProviderProfiles.MiniMaxTokenPlanChina("minimax-token-plan"));
            settings.AiProviders.Add(new AiProviderProfile(
                "local-openai",
                "本机 / 局域网 OpenAI 兼容",
                new Uri("http://127.0.0.1:11434/v1", UriKind.Absolute),
                "请在设置中填写模型",
                AiProtocol.OpenAiChatCompletions,
                "local-openai",
                DefaultPrompt: MainWindowViewModel.BuiltInReimbursementPrompt));
            settings.AiProviders.Add(ProviderProfiles.VolcanoArk(
                "volcano-ark",
                "请在设置中填写 Endpoint ID"));
            settings.SelectedAiProviderId = settings.AiProviders[0].Id;
            changed = true;
        }

        for (var index = 0; index < settings.AiProviders.Count; index++)
        {
            var profile = settings.AiProviders[index];
            if (profile.DefaultPrompt?.Contains(
                    LegacyReimbursementPromptMarker,
                    StringComparison.Ordinal) == true)
            {
                settings.AiProviders[index] = profile with
                {
                    DefaultPrompt = MainWindowViewModel.BuiltInReimbursementPrompt,
                };
                changed = true;
            }
        }

        if (!settings.OcrProviders.Any(profile =>
                string.Equals(
                    profile.Id,
                    settings.SelectedOcrProviderId,
                    StringComparison.Ordinal)))
        {
            settings.SelectedOcrProviderId = settings.OcrProviders.FirstOrDefault()?.Id;
            changed = true;
        }

        if (!settings.AiProviders.Any(profile =>
                string.Equals(
                    profile.Id,
                    settings.SelectedAiProviderId,
                    StringComparison.Ordinal)))
        {
            settings.SelectedAiProviderId = settings.AiProviders.FirstOrDefault()?.Id;
            changed = true;
        }

        return changed;
    }

    private void UpgradeLegacyProjectPrompt()
    {
        if (_viewModel.Prompt.Contains(
                LegacyReimbursementPromptMarker,
                StringComparison.Ordinal))
        {
            _viewModel.Prompt = MainWindowViewModel.BuiltInReimbursementPrompt;
            _viewModel.StatusMessage = "已恢复上次工作状态，并将旧版 TSV 报销提示词升级为 JSON。";
        }
    }

    private static OcrProviderProfile? GetDefaultOcrProfile(ApplicationSettings settings) =>
        settings.OcrProviders.FirstOrDefault(profile =>
            string.Equals(
                profile.Id,
                settings.SelectedOcrProviderId,
                StringComparison.Ordinal));

    private static AiProviderProfile? GetDefaultAiProfile(ApplicationSettings settings) =>
        settings.AiProviders.FirstOrDefault(profile =>
            string.Equals(
                profile.Id,
                settings.SelectedAiProviderId,
                StringComparison.Ordinal));

    private void RefreshPrinters_Click(object sender, RoutedEventArgs e) => RefreshPrinters();

    private void OpenPrinterPreferences_Click(object sender, RoutedEventArgs e)
    {
        if (PrinterCombo.SelectedItem is not PrinterQueueInfo printer)
        {
            _viewModel.StatusMessage = "请先选择打印机";
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo("rundll32.exe")
            {
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("printui.dll,PrintUIEntry");
            startInfo.ArgumentList.Add("/e");
            startInfo.ArgumentList.Add("/n");
            startInfo.ArgumentList.Add(printer.Name);
            _ = Process.Start(startInfo);
            _viewModel.StatusMessage =
                "已打开驱动设置；灰色出现粗网点时，可尝试“系统半色调”，并保持省墨关闭";
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            _viewModel.StatusMessage =
                $"无法打开驱动设置：{DiagnosticRedactor.Redact(exception.Message)}";
        }
    }

    private void RefreshPrinters()
    {
        var selectedName = (PrinterCombo.SelectedItem as PrinterQueueInfo)?.Name;
        var selectedReimbursementName = (ReimbursementPrinterCombo.SelectedItem as PrinterQueueInfo)?.Name;
        var result = _printerCatalog.GetPrinters();
        if (!result.IsSuccess || result.Value is null)
        {
            PrinterCombo.ItemsSource = null;
            ReimbursementPrinterCombo.ItemsSource = null;
            PrinterCapabilityText.Text = result.Error ?? "无法枚举 Windows 打印机。";
            PrintButton.IsEnabled = false;
            IssueReimbursementButton.IsEnabled = false;
            CompleteReimbursementButton.IsEnabled = false;
            return;
        }

        PrinterCombo.ItemsSource = result.Value;
        ReimbursementPrinterCombo.ItemsSource = result.Value;
        PrinterCombo.SelectedItem = result.Value.FirstOrDefault(printer =>
                                        string.Equals(
                                            printer.Name,
                                            selectedName,
                                            StringComparison.OrdinalIgnoreCase))
                                    ?? result.Value.FirstOrDefault(printer =>
                                        string.Equals(
                                            printer.Name,
                                            _settings.LastPrinterName,
                                            StringComparison.OrdinalIgnoreCase))
                                    ?? result.Value.FirstOrDefault(static printer => printer.IsDefault)
                                    ?? result.Value.FirstOrDefault();
        ReimbursementPrinterCombo.SelectedItem = result.Value.FirstOrDefault(printer =>
                                                    string.Equals(
                                                        printer.Name,
                                                        selectedReimbursementName,
                                                        StringComparison.OrdinalIgnoreCase))
                                                ?? result.Value.FirstOrDefault(printer =>
                                                    string.Equals(
                                                        printer.Name,
                                                        _settings.LastReimbursementPrinterName,
                                                        StringComparison.OrdinalIgnoreCase))
                                                ?? PrinterCombo.SelectedItem
                                                ?? result.Value.FirstOrDefault(static printer => printer.IsDefault)
                                                ?? result.Value.FirstOrDefault();
        PrintButton.IsEnabled = result.Value.Count > 0;
        IssueReimbursementButton.IsEnabled = result.Value.Count > 0;
        CompleteReimbursementButton.IsEnabled = result.Value.Count > 0;
        if (result.Value.Count == 0)
        {
            PrinterCapabilityText.Text = "Windows 没有已安装的打印机。";
        }
    }

    private void ReimbursementPrinterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReimbursementPrinterCombo.SelectedItem is PrinterQueueInfo printer)
        {
            _settings.LastReimbursementPrinterName = printer.Name;
            _viewModel.StatusMessage = $"报销单打印机：{printer.Name}";
        }
    }

    private void PrinterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PrinterCombo.SelectedItem is not PrinterQueueInfo printer)
        {
            _printerCapabilities = null;
            DuplexCombo.ItemsSource = null;
            PrintButton.IsEnabled = false;
            CompleteReimbursementButton.IsEnabled = false;
            return;
        }

        _settings.LastPrinterName = printer.Name;
        var result = _printerCatalog.GetCapabilities(printer.Name);
        if (!result.IsSuccess || result.Value is null)
        {
            _printerCapabilities = null;
            DuplexCombo.ItemsSource = new[] { Duplexing.OneSided };
            DuplexCombo.SelectedIndex = 0;
            PrinterCapabilityText.Text = result.Error ?? "无法读取打印机驱动能力。";
            PrintButton.IsEnabled = false;
            return;
        }

        _printerCapabilities = result.Value;
        var duplexModes = result.Value.DuplexModes
            .Where(mode => mode is Duplexing.OneSided
                or Duplexing.TwoSidedLongEdge
                or Duplexing.TwoSidedShortEdge)
            .Distinct()
            .ToList();
        if (!duplexModes.Contains(Duplexing.OneSided))
        {
            duplexModes.Insert(0, Duplexing.OneSided);
        }

        DuplexCombo.ItemsSource = duplexModes;
        DuplexCombo.SelectedItem = Duplexing.OneSided;
        PrintButton.IsEnabled = true;

        _ = ApplyPrintableArea(result.Value);
        var paperCount = result.Value.PaperSizes.Count;
        var duplexText = duplexModes.Count > 1
            ? string.Join(" / ", duplexModes.Select(DisplayDuplexCompact))
            : "仅单面";
        var bestResolution = PrintQualitySelector.SelectHighestResolution(
            result.Value.PageResolutions);
        var resolutionText = bestResolution is null
            ? null
            : DisplayResolution(bestResolution);
        var monochromeOnly =
            result.Value.OutputColors.Count > 0 &&
            result.Value.OutputColors.All(static color => color == OutputColor.Monochrome);
        PrinterCapabilityText.Text =
            $"{paperCount} 种驱动纸张 · {duplexText}" +
            (resolutionText is null ? string.Empty : $" · 最高 {resolutionText}") +
            (monochromeOnly ? " · 单色半色调" : string.Empty) +
            $" · {DisplayPrinterStatus(printer.Status)}";
        PrinterCapabilityText.ToolTip = monochromeOnly
            ? "单色激光机会用黑白网点表现灰色。若网点过粗，可打开“驱动设置”尝试系统半色调或改善灰度打印。"
            : null;
    }

    private static string DisplayPrinterStatus(PrintQueueStatus status)
    {
        if (status == PrintQueueStatus.None)
        {
            return "就绪";
        }

        var labels = new List<string>();
        AddStatus(PrintQueueStatus.Printing, "打印中");
        AddStatus(PrintQueueStatus.Processing, "处理中");
        AddStatus(PrintQueueStatus.Busy, "忙碌");
        AddStatus(PrintQueueStatus.Paused, "已暂停");
        AddStatus(PrintQueueStatus.Offline, "离线");
        AddStatus(PrintQueueStatus.PaperOut, "缺纸");
        AddStatus(PrintQueueStatus.PaperJam, "卡纸");
        AddStatus(PrintQueueStatus.DoorOpen, "舱门打开");
        AddStatus(PrintQueueStatus.TonerLow, "墨粉不足");
        AddStatus(PrintQueueStatus.NoToner, "墨粉用尽");
        AddStatus(PrintQueueStatus.OutputBinFull, "出纸槽已满");
        AddStatus(PrintQueueStatus.UserIntervention, "需要人工处理");
        AddStatus(PrintQueueStatus.Error, "错误");
        return labels.Count > 0
            ? string.Join(" / ", labels)
            : "需要关注";

        void AddStatus(PrintQueueStatus flag, string label)
        {
            if (status.HasFlag(flag))
            {
                labels.Add(label);
            }
        }
    }

    private bool ApplyPrintableArea(PrinterCapabilitiesSnapshot capabilities)
    {
        if (capabilities.PrintableArea is not { } area)
        {
            return _viewModel.SetPrinterPrintableArea(null);
        }

        return _viewModel.SetPrinterPrintableArea(new RectMm(
            UnitConversion.DipToMillimeters(area.OriginX),
            UnitConversion.DipToMillimeters(area.OriginY),
            UnitConversion.DipToMillimeters(area.Width),
            UnitConversion.DipToMillimeters(area.Height)));
    }

    private static string DisplayDuplexCompact(Duplexing duplex) =>
        duplex switch
        {
            Duplexing.TwoSidedLongEdge => "长边双面",
            Duplexing.TwoSidedShortEdge => "短边双面",
            _ => "单面",
        };

    private static string DisplayResolution(PageResolution resolution)
    {
        if (resolution.X is { } x && resolution.Y is { } y)
        {
            return $"{x}×{y} dpi";
        }

        return resolution.QualitativeResolution switch
        {
            PageQualitativeResolution.High => "高分辨率",
            PageQualitativeResolution.Normal => "普通分辨率",
            PageQualitativeResolution.Draft => "草稿分辨率",
            _ => "驱动最高分辨率",
        };
    }

    private void PrintRangeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomPageRangeText is null)
        {
            return;
        }

        CustomPageRangeText.IsEnabled =
            (PrintRangeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "Custom";
    }

    private async void IssueReimbursement_Click(object sender, RoutedEventArgs e) =>
        await IssueReimbursementAsync();

    private async void CompleteReimbursement_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var generated = await RunUiOperationAsync(
            async token =>
            {
                await RunOcrAsync(token);
                await GenerateAiAndCreateDraftAsync(token);
            },
            "识别或生成失败");
        if (!generated)
        {
            return;
        }

        var draftCount = _viewModel.GetReimbursementDraftEntries()
            .Count(static entry => entry.Status == ReimbursementStatus.Draft);
        if (draftCount == 0)
        {
            ShowInformation("识别完成，但没有生成可出具的报销草稿。", "本次报销");
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            $"已生成 {draftCount} 条报销草稿。\n\n点击“是”后将保存且打印报销单，并继续打印当前版面；打印前可先在草稿表格中修改内容。\n\n是否继续？",
            "确认完成本次报销",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
        {
            _viewModel.StatusMessage = "已生成报销草稿，等待确认打印。";
            return;
        }

        var reimbursementIssued = await IssueReimbursementAsync();
        if (!reimbursementIssued)
        {
            return;
        }

        var layoutPrinted = await PrintCurrentLayoutAsync(recycleAfterSubmit: true);
        if (!layoutPrinted)
        {
            ShowInformation(
                "报销单已经打印并登记；当前版面尚未提交。可直接点击“打印当前版面”重试，避免重复出具报销单。",
                "本次报销部分完成");
        }
    }

    private async Task<bool> IssueReimbursementAsync()
    {
        if (_isBusy)
        {
            return false;
        }

        if (ReimbursementPrinterCombo.SelectedItem is not PrinterQueueInfo printer)
        {
            ShowInformation("请先选择报销单打印机。", "报销单出具");
            return false;
        }

        var entries = _viewModel.GetReimbursementDraftEntries()
            .Where(static entry => entry.Status == ReimbursementStatus.Draft)
            .ToArray();
        if (entries.Length == 0)
        {
            ShowInformation("请先生成或填写报销草稿。", "报销单出具");
            return false;
        }

        var duplicateNumber = entries
            .GroupBy(static entry => entry.Number)
            .FirstOrDefault(static group => group.Count() > 1)
            ?.Key;
        if (duplicateNumber is not null)
        {
            ShowError($"报销编号 {duplicateNumber} 重复。", "报销草稿无效");
            return false;
        }

        if (entries.Any(static entry => entry.Amount <= 0))
        {
            ShowError("报销金额必须大于 0。", "报销草稿无效");
            return false;
        }

        ReimbursementLedger ledger;
        HistoricalReimbursementIndex importedHistory;
        try
        {
            ledger = await _reimbursementLedgerStore.LoadAsync(_settings.ReimbursementArchiveRoot);
            importedHistory = await _reimbursementHistoryStore.LoadAsync(_settings.ReimbursementArchiveRoot);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ShowError(
                $"无法读取报销台账，已阻止出具以避免重复报销风险。\n\n{exception.Message}",
                "报销查重失败");
            return false;
        }

        var duplicateMatches = ReimbursementDuplicateDetector.FindMatches(
            entries,
            ledger.Entries,
            importedHistory.Records,
            includeLowRisk: true);
        var blockingDuplicates = duplicateMatches
            .Where(static match => match.IsBlocking)
            .ToArray();
        if (blockingDuplicates.Length > 0)
        {
            ShowError(
                BuildReimbursementDuplicateMessage(
                    blockingDuplicates,
                    "发现可能重复报销，已阻止出具。"),
                "发现重复报销");
            return false;
        }

        var lowRiskDuplicates = duplicateMatches
            .Where(static match => !match.IsBlocking)
            .ToArray();
        if (lowRiskDuplicates.Length > 0)
        {
            _viewModel.StatusMessage =
                $"查重提示：{lowRiskDuplicates.Length} 条记录日期和金额相同，请人工核对后继续。";
        }

        var timestamp = DateTimeOffset.Now;
        var batchId = ReimbursementBatch.CreateBatchId(timestamp);
        var evidence = Array.Empty<PreparedReimbursementEvidence>();
        var submitted = false;

        var operationSucceeded = await RunUiOperationAsync(
            async token =>
            {
                _viewModel.StatusMessage = "正在准备报销证据归档图片…";
                evidence = await PrepareReimbursementEvidenceAsync(
                    entries,
                    _settings.ReimbursementArchiveRoot,
                    timestamp,
                    token);

                var fingerprintedEntries = evidence
                    .Select(static item => item.Entry)
                    .ToArray();
                var finalDuplicateMatches = ReimbursementDuplicateDetector.FindMatches(
                        fingerprintedEntries,
                        ledger.Entries,
                        importedHistory.Records,
                        includeLowRisk: false)
                    .Where(static match => match.IsBlocking)
                    .ToArray();
                if (finalDuplicateMatches.Length > 0)
                {
                    throw new InvalidOperationException(BuildReimbursementDuplicateMessage(
                        finalDuplicateMatches,
                        "证据归档图查重发现重复记录，任务未提交。"));
                }

                _viewModel.StatusMessage = "正在向 Windows 队列提交报销单套打任务…";
                var result = await _reimbursementFormPrintService.SubmitAsync(
                    printer.Name,
                    fingerprintedEntries,
                    _settings,
                    timestamp,
                    token);
                if (!result.IsSubmittedToQueue)
                {
                    throw new InvalidOperationException(result.Message);
                }

                submitted = true;
                _viewModel.StatusMessage = "报销单已提交 Windows 队列，正在写入归档与台账…";
                Directory.CreateDirectory(_settings.ReimbursementArchiveRoot);
                var printedEntries = new List<ReimbursementEntry>(evidence.Length);
                foreach (var item in evidence)
                {
                    await File.WriteAllBytesAsync(item.DestinationPath, item.Png, token);
                    printedEntries.Add(item.Entry.MarkPrinted(
                        batchId,
                        item.DestinationPath,
                        timestamp));
                }

                ledger = ledger.AddPrintedEntries(printedEntries);
                await _reimbursementLedgerStore.SaveAsync(
                    _settings.ReimbursementArchiveRoot,
                    ledger,
                    token);
                _viewModel.MarkReimbursementDraftsPrinted(
                    printedEntries.ToDictionary(static entry => entry.Id));
                _viewModel.NextReimbursementNumber = ledger.NextNumber;
                _settings.LastReimbursementPrinterName = printer.Name;
                _viewModel.StatusMessage =
                    $"报销单出具完成：1 张报销单 · {printedEntries.Count} 项费用 · 批次 {batchId}";
            },
            "报销单出具失败");

        if (submitted && operationSucceeded)
        {
            await PersistUiPreferencesAsync();
            _viewModel.ClearReimbursementDrafts();
            _viewModel.StatusMessage =
                $"保存且打印完成：1 张报销单 · {entries.Length} 项费用 · 草稿已清空";
        }

        return submitted && operationSucceeded;
    }

    private async void Print_Click(object sender, RoutedEventArgs e) =>
        await PrintCurrentLayoutAsync(recycleAfterSubmit: true);

    private async Task<bool> PrintCurrentLayoutAsync(bool recycleAfterSubmit)
    {
        if (_isBusy)
        {
            return false;
        }

        if (PrinterCombo.SelectedItem is not PrinterQueueInfo printer)
        {
            ShowInformation("请先选择打印机。", "打印");
            return false;
        }

        if (!TryResolveSelectedPages(out var pageNumbers, out var rangeError))
        {
            ShowError(rangeError, "打印范围无效");
            return false;
        }

        if (!int.TryParse(CopiesText.Text, out var copies) || copies is < 1 or > 999)
        {
            ShowError("份数必须是 1 到 999 之间的整数。", "打印设置无效");
            return false;
        }

        PageSetup setup;
        try
        {
            setup = _viewModel.CurrentPageSetup;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or ArgumentException)
        {
            ShowError(exception.Message, "当前版式无效");
            return false;
        }

        var ticketRequest = BuildTicketRequest(setup, copies);
        var ticketResult = _printTicketService.Build(printer.Name, ticketRequest);
        if (!ticketResult.IsReady || ticketResult.Ticket is null)
        {
            ShowError(
                ticketResult.Error ?? "打印机驱动拒绝了当前设置。",
                "无法提交打印任务");
            return false;
        }

        var exactCapabilities = _printerCatalog.GetCapabilities(printer.Name, ticketResult.Ticket);
        if (!exactCapabilities.IsSuccess || exactCapabilities.Value is null)
        {
            ShowError(
                exactCapabilities.Error ?? "驱动没有返回当前票据的可打印区域。",
                "无法验证打印票据");
            return false;
        }

        var selectedResolution = PrintQualitySelector.SelectHighestResolution(
            exactCapabilities.Value.PageResolutions);
        var selectedOutputQuality = PrintQualitySelector.SelectBestOutputQuality(
            exactCapabilities.Value.OutputQualities);
        if (selectedResolution is not null || selectedOutputQuality is not null)
        {
            ticketRequest = ticketRequest with
            {
                Resolution = selectedResolution,
                OutputQuality = selectedOutputQuality,
            };
            ticketResult = _printTicketService.Build(printer.Name, ticketRequest);
            if (!ticketResult.IsReady || ticketResult.Ticket is null)
            {
                ShowError(
                    ticketResult.Error ?? "打印机驱动拒绝了最高质量设置。",
                    "无法启用高质量打印");
                return false;
            }

            exactCapabilities = _printerCatalog.GetCapabilities(
                printer.Name,
                ticketResult.Ticket);
            if (!exactCapabilities.IsSuccess || exactCapabilities.Value is null)
            {
                ShowError(
                    exactCapabilities.Error ?? "驱动没有返回高质量票据的可打印区域。",
                    "无法验证高质量打印票据");
                return false;
            }
        }

        if (!ApplyPrintableArea(exactCapabilities.Value))
        {
            ShowError(
                _viewModel.StatusMessage,
                "当前版式不适合打印机可打印区域");
            return false;
        }

        setup = _viewModel.CurrentPageSetup;
        var manifest = _viewModel.CreateManifest();
        var selectedPages = PrintPageSelection.SelectContentPages(
            manifest.Pages,
            pageNumbers);
        if (selectedPages.Count == 0)
        {
            ShowError(
                "所选范围内没有可打印内容（空白页不会输出）。",
                "打印");
            return false;
        }

        var pageSize = new Size(
            UnitConversion.MillimetersToDip(setup.Paper.Size.Width),
            UnitConversion.MillimetersToDip(setup.Paper.Size.Height));
        var printableArea = GetPaginatorPrintableArea(exactCapabilities.Value, pageSize);
        var workingAssets = _viewModel.Assets.ToDictionary(
            static asset => asset.Id,
            static asset => asset.WorkingAsset);

        var submitted = false;
        var printCacheDirectory = CreatePrintCacheDirectory();
        try
        {
            await RunUiOperationAsync(
                async token =>
                {
                    _viewModel.StatusMessage = "正在准备 PDF 打印页…";
                    var preparedPdfPages = await PreparePdfPrintPagesAsync(
                        selectedPages,
                        workingAssets,
                        printCacheDirectory,
                        token);
                    var paginator = new CallbackDocumentPaginator(
                        selectedPages.Count,
                        pageSize,
                        printableArea,
                        context =>
                        {
                            token.ThrowIfCancellationRequested();
                            var page = selectedPages[context.PageIndex];
                            var images = LoadPageImages(
                                page,
                                workingAssets,
                                preparedPdfPages,
                                token);
                            return _pageRenderer.RenderPage(
                                setup,
                                page,
                                manifest.DefaultFitMode,
                                images);
                        });

                    _viewModel.StatusMessage = "正在向 Windows 打印队列提交任务…";
                    var result = await _printJobService.SubmitAsync(
                        printer.Name,
                        ticketResult.Ticket,
                        paginator,
                        token);
                    if (!result.IsSubmittedToQueue)
                    {
                        throw new InvalidOperationException(result.Message);
                    }

                    submitted = true;
                    _viewModel.StatusMessage =
                        "任务已提交 Windows 队列" +
                        (selectedResolution is null
                            ? string.Empty
                            : $" · {DisplayResolution(selectedResolution)}") +
                        "（这不代表已经物理出纸）";
                },
                "打印任务提交失败");
        }
        finally
        {
            try
            {
                DeletePrintCacheDirectory(printCacheDirectory);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                _viewModel.StatusMessage =
                    $"打印临时文件稍后清理：{exception.Message}";
            }
        }

        if (!submitted)
        {
            return false;
        }

        if (recycleAfterSubmit && RecycleAfterPrintCheck.IsChecked == true)
        {
            RecycleEligibleSources(manifest, pageNumbers);
        }

        return true;
    }

    private PrintTicketRequest BuildTicketRequest(PageSetup setup, int copies)
    {
        var selectedDuplex = DuplexCombo.SelectedItem is Duplexing duplex
            ? duplex
            : Duplexing.OneSided;
        Duplexing? requestedDuplex =
            selectedDuplex == Duplexing.OneSided &&
            _printerCapabilities?.DuplexModes.Count == 0
                ? null
                : selectedDuplex;
        var request = new PrintTicketRequest
        {
            Orientation = setup.Paper.Orientation == CoreOrientation.Portrait
                ? PrintOrientation.Portrait
                : PrintOrientation.Landscape,
            Duplex = requestedDuplex,
            Copies = copies,
        };

        return setup.Paper.Kind switch
        {
            PaperKind.A4 => request with { PaperSizeName = PageMediaSizeName.ISOA4 },
            PaperKind.A5 => request with { PaperSizeName = PageMediaSizeName.ISOA5 },
            _ => request with
            {
                CustomPaperWidth = UnitConversion.MillimetersToDip(setup.Paper.PortraitSize.Width),
                CustomPaperHeight = UnitConversion.MillimetersToDip(setup.Paper.PortraitSize.Height),
            },
        };
    }

    private async Task<PreparedReimbursementEvidence[]> PrepareReimbursementEvidenceAsync(
        IReadOnlyList<ReimbursementEntry> entries,
        string archiveRoot,
        DateTimeOffset timestamp,
        CancellationToken cancellationToken)
    {
        var manifest = _viewModel.CreateManifest();
        var result = new List<PreparedReimbursementEvidence>(entries.Count);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (page, slot) = ResolveReimbursementSource(manifest, entry);
            if (slot.AssetId is not { } assetId)
            {
                throw new InvalidOperationException(
                    $"报销编号 {entry.Number} 的来源槽位没有图片。");
            }

            var workingAsset = _viewModel.FindWorkingAsset(assetId)
                ?? throw new InvalidOperationException(
                    $"报销编号 {entry.Number} 找不到来源素材缓存。");
            var bitmap = await LoadWorkingAssetBitmapAsync(
                workingAsset,
                pdfWidth: 2600,
                cancellationToken);
            var png = _pageRenderer.RenderSlotPng(
                manifest.PageSetup,
                page,
                slot.Index,
                manifest.DefaultFitMode,
                new Dictionary<Guid, BitmapSource> { [assetId] = bitmap },
                outputDpi: 300);
            var fileName = ReimbursementFileName.CreateEvidenceFileName(
                entry,
                timestamp,
                ".png");
            var destinationPath = ReimbursementFileName.GetUniquePath(archiveRoot, fileName);
            var evidenceImageHash = Convert
                .ToHexString(SHA256.HashData(png))
                .ToLowerInvariant();
            result.Add(new PreparedReimbursementEvidence(
                ReimbursementDuplicateFingerprint.EnsureFingerprint(entry with
                {
                    SourceAssetId = assetId,
                    EvidenceImageHash = evidenceImageHash,
                    DuplicateKey = null,
                }),
                png,
                destinationPath));
        }

        return result.ToArray();
    }

    private static (ProjectPage Page, PageSlot Slot) ResolveReimbursementSource(
        ProjectManifest manifest,
        ReimbursementEntry entry)
    {
        var pageNumber = entry.SourcePageNumber;
        var slotNumber = entry.SourceSlotNumber;
        if ((pageNumber is null || slotNumber is null) &&
            ReimbursementDraftParser.TryParseSource(
                entry.SourceLabel,
                out var parsedPageNumber,
                out var parsedSlotNumber))
        {
            pageNumber = parsedPageNumber;
            slotNumber = parsedSlotNumber;
        }

        if (pageNumber is null || slotNumber is null)
        {
            throw new InvalidOperationException(
                $"报销编号 {entry.Number} 的来源“{entry.SourceLabel}”不是可定位槽位；请在报销草稿的“来源”格填写“第 X 页 · 槽位 Y”。");
        }

        var page = manifest.Pages.FirstOrDefault(candidate => candidate.Number == pageNumber.Value)
            ?? throw new InvalidOperationException(
                $"报销编号 {entry.Number} 的来源页 {pageNumber} 不存在。");
        if (slotNumber.Value > page.Slots.Count)
        {
            throw new InvalidOperationException(
                $"报销编号 {entry.Number} 的来源槽位 {slotNumber} 不存在。");
        }

        return (page, page.Slots[slotNumber.Value - 1]);
    }

    private static Rect GetPaginatorPrintableArea(
        PrinterCapabilitiesSnapshot capabilities,
        Size pageSize)
    {
        if (capabilities.PrintableArea is not { } area)
        {
            return new Rect(pageSize);
        }

        var x = Math.Clamp(area.OriginX, 0, Math.Max(0, pageSize.Width - 0.01));
        var y = Math.Clamp(area.OriginY, 0, Math.Max(0, pageSize.Height - 0.01));
        var width = Math.Clamp(area.Width, 0.01, pageSize.Width - x);
        var height = Math.Clamp(area.Height, 0.01, pageSize.Height - y);
        return new Rect(x, y, width, height);
    }

    private static IReadOnlyDictionary<Guid, BitmapSource> LoadPageImages(
        ProjectPage page,
        IReadOnlyDictionary<Guid, WorkingAsset> workingAssets,
        IReadOnlyDictionary<Guid, string> preparedPdfPages,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, BitmapSource>();
        foreach (var assetId in page.Slots
                     .Where(static slot => slot.AssetId.HasValue)
                     .Select(static slot => slot.AssetId!.Value)
                     .Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!workingAssets.TryGetValue(assetId, out var workingAsset))
            {
                continue;
            }

            var sourcePath = workingAsset.Asset.Kind == AssetKind.PdfPage
                ? preparedPdfPages.TryGetValue(assetId, out var preparedPath)
                    ? preparedPath
                    : throw new InvalidOperationException(
                        $"PDF 页 {workingAsset.Asset.PdfPage!.PageNumber} 尚未准备完成。")
                : workingAsset.CachedSourcePath;
            result[assetId] = ImageLoader.LoadOriented(sourcePath);
        }

        return result;
    }

    private async Task<IReadOnlyDictionary<Guid, string>> PreparePdfPrintPagesAsync(
        IReadOnlyList<ProjectPage> pages,
        IReadOnlyDictionary<Guid, WorkingAsset> workingAssets,
        string cacheDirectory,
        CancellationToken cancellationToken)
    {
        var pdfAssetIds = pages
            .SelectMany(static page => page.Slots)
            .Where(static slot => slot.AssetId.HasValue)
            .Select(static slot => slot.AssetId!.Value)
            .Distinct()
            .Where(assetId =>
                workingAssets.TryGetValue(assetId, out var asset) &&
                asset.Asset.Kind == AssetKind.PdfPage)
            .ToArray();
        var prepared = new Dictionary<Guid, string>();
        for (var index = 0; index < pdfAssetIds.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var assetId = pdfAssetIds[index];
            var asset = workingAssets[assetId];
            _viewModel.StatusMessage =
                $"正在准备 PDF 打印页（{index + 1}/{pdfAssetIds.Length}）…";
            var bytes = await _pdfRenderer.RenderPngAsync(
                asset.CachedSourcePath,
                asset.Asset.PdfPage!.PageNumber,
                destinationWidth: 2600,
                destinationHeight: 0,
                cancellationToken);
            var path = Path.Combine(cacheDirectory, $"{assetId:N}.png");
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            prepared.Add(assetId, path);
        }

        return prepared;
    }

    private async Task<BitmapSource> LoadWorkingAssetBitmapAsync(
        WorkingAsset workingAsset,
        uint pdfWidth,
        CancellationToken cancellationToken)
    {
        if (workingAsset.Asset.Kind == AssetKind.PdfPage)
        {
            return await _pdfRenderer.RenderThumbnailAsync(
                workingAsset.CachedSourcePath,
                workingAsset.Asset.PdfPage!.PageNumber,
                pdfWidth,
                cancellationToken);
        }

        return await Task.Run(
            () => ImageLoader.LoadOriented(workingAsset.CachedSourcePath),
            cancellationToken);
    }

    private async Task<BitmapSource> GetDetailImageAsync(
        AssetItemViewModel asset,
        CancellationToken cancellationToken)
    {
        if (_detailImageCache.TryGetValue(asset.Id, out var cached))
        {
            return cached;
        }

        var image = await LoadWorkingAssetBitmapAsync(
            asset.WorkingAsset,
            pdfWidth: 2400,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        const int cacheLimit = 2;
        while (_detailImageCache.Count >= cacheLimit &&
               _detailImageCacheOrder.TryDequeue(out var expiredAssetId))
        {
            _detailImageCache.Remove(expiredAssetId);
        }

        _detailImageCache[asset.Id] = image;
        _detailImageCacheOrder.Enqueue(asset.Id);
        return image;
    }

    private void RecycleEligibleSources(
        ProjectManifest manifest,
        IReadOnlyCollection<int> printedPageNumbers)
    {
        var eligible = SourceCleanupEligibility.FindEligibleSources(
            manifest,
            printedPageNumbers);
        var recycled = 0;
        var alreadyAbsent = 0;
        var failed = 0;
        var failureMessages = new List<string>();
        var completedSourceIds = new List<Guid>();
        foreach (var source in eligible)
        {
            var result = _sourceFileService.Recycle(
                new SourceFileCandidate(source.OriginalPath, IsEligible: true));
            if (result.IsCleanupComplete)
            {
                if (result.WasRecycled)
                {
                    recycled++;
                }
                else
                {
                    alreadyAbsent++;
                }

                completedSourceIds.Add(source.SourceFileId);
            }
            else
            {
                failed++;
                failureMessages.Add($"{Path.GetFileName(source.OriginalPath)}：{result.Message}");
            }
        }

        var retained = manifest.Assets
            .Select(static asset => asset.SourceFileId)
            .Distinct()
            .Count() - eligible.Count;
        var removedAssets = _viewModel.RemoveRecycledSources(completedSourceIds);
        if (removedAssets > 0)
        {
            CancelAssetPreviewRequest();
            _slotDetailCancellation?.Cancel();
            PaperPreview.ClearDetailImage();
            _detailImageCache.Clear();
            _detailImageCacheOrder.Clear();
        }

        _viewModel.StatusMessage =
            $"源文件处理完成：{recycled} 个进入回收站，{alreadyAbsent} 个原文件已不存在，" +
            $"素材列表移除 {removedAssets} 项，" +
            $"{failed} 个失败，{retained} 个因部分打印而保留";

        if (failureMessages.Count > 0)
        {
            ShowError(
                $"已成功移入回收站：{recycled} 个\n" +
                $"原文件已不存在并移出列表：{alreadyAbsent} 个\n" +
                $"保留/失败：{failed} 个\n\n" +
                string.Join("\n", failureMessages.Take(8)),
                "源文件处理结果");
        }
    }

    private async void RecognizeAndGenerate_Click(object sender, RoutedEventArgs e)
    {
        await RunUiOperationAsync(
            async token =>
            {
                await RunOcrAsync(token);
                await GenerateAiAndCreateDraftAsync(token);
            },
            "识别或生成失败");
    }

    private async void RunOcrOnly_Click(object sender, RoutedEventArgs e)
    {
        await RunUiOperationAsync(RunOcrAsync, "OCR 识别失败");
    }

    private async void GenerateFromOcr_Click(object sender, RoutedEventArgs e)
    {
        await RunUiOperationAsync(GenerateAiAndCreateDraftAsync, "AI 生成失败");
    }

    private void CancelRecognition_Click(object sender, RoutedEventArgs e) =>
        _operationCancellation?.Cancel();

    private async void SaveDefaultPrompt_Click(object sender, RoutedEventArgs e)
    {
        var prompt = _viewModel.Prompt.Trim();
        if (string.IsNullOrWhiteSpace(prompt))
        {
            ShowError("提示词不能为空。", "无法保存默认提示词");
            return;
        }

        await RunUiOperationAsync(
            async token =>
            {
                var latest = await _settingsStore.LoadAsync(token);
                EnsureDefaultProfiles(latest);
                var profile = GetDefaultAiProfile(latest)
                    ?? throw new InvalidOperationException(
                        "请先在“连接设置”中选择默认 AI 连接。");
                var index = latest.AiProviders.FindIndex(candidate =>
                    string.Equals(candidate.Id, profile.Id, StringComparison.Ordinal));
                latest.AiProviders[index] = profile with { DefaultPrompt = prompt };
                await _settingsStore.SaveAsync(latest, token);
                _settings = latest;
                _viewModel.StatusMessage =
                    $"已保存为“{profile.DisplayName}”的新工程默认提示词";
            },
            "保存默认提示词失败");
    }

    private async Task RunOcrAsync(CancellationToken cancellationToken)
    {
        var profile = GetDefaultOcrProfile(_settings)
            ?? throw new InvalidOperationException(
                "请先在“连接设置”中选择默认 OCR 引擎。");

        if (!TryResolveSelectedPages(out var pageNumbers, out var rangeError))
        {
            throw new InvalidOperationException(rangeError);
        }

        var recognizer = await CreateRecognizerAsync(profile, cancellationToken);
        var manifest = _viewModel.CreateManifest();
        var segments = new List<OcrSegmentResult>();
        var slots = manifest.Pages
            .Where(page => pageNumbers.Contains(page.Number))
            .OrderBy(static page => page.Number)
            .SelectMany(page => page.Slots
                .Where(static slot => slot.AssetId.HasValue)
                .OrderBy(static slot => slot.Index)
                .Select(slot => (Page: page, Slot: slot)))
            .ToArray();
        if (slots.Length == 0)
        {
            throw new InvalidOperationException("当前打印范围内没有可识别的槽位。");
        }

        var completed = 0;
        foreach (var item in slots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            completed++;
            _viewModel.StatusMessage =
                $"正在 OCR：第 {item.Page.Number} 页槽位 {item.Slot.Index + 1}（{completed}/{slots.Length}）";

            var assetId = item.Slot.AssetId!.Value;
            var cacheKey = BuildOcrCacheKey(profile, item.Slot, manifest.DefaultFitMode);
            var assetViewModel = _viewModel.Assets.FirstOrDefault(asset => asset.Id == assetId)
                ?? throw new InvalidOperationException($"找不到槽位 {item.Slot.Index + 1} 的素材。");
            if (assetViewModel.TryGetCachedOcr(cacheKey, out var cachedText))
            {
                segments.Add(new OcrSegmentResult(
                    item.Page.Number,
                    item.Slot.Index + 1,
                    cachedText));
                continue;
            }

            var workingAsset = _viewModel.FindWorkingAsset(assetId)
                ?? throw new InvalidOperationException($"找不到槽位 {item.Slot.Index + 1} 的缓存素材。");
            var bitmap = await LoadWorkingAssetBitmapAsync(
                workingAsset,
                2200,
                cancellationToken);
            var png = _pageRenderer.RenderSlotPng(
                manifest.PageSetup,
                item.Page,
                item.Slot.Index,
                manifest.DefaultFitMode,
                new Dictionary<Guid, BitmapSource> { [assetId] = bitmap },
                outputDpi: 220);
            var segment = await recognizer.RecognizeAsync(
                new OcrInput(
                    item.Page.Number,
                    item.Slot.Index + 1,
                    png,
                    workingAsset.DisplayName),
                cancellationToken);
            segments.Add(segment);
            assetViewModel.CacheOcr(cacheKey, segment.Text);
            assetViewModel.OcrText = segment.Text;
        }

        _viewModel.OcrText = string.Join(
            $"{Environment.NewLine}{Environment.NewLine}",
            segments
                .OrderBy(static segment => segment.PageNumber)
                .ThenBy(static segment => segment.SlotNumber)
                .Select(segment =>
                    $"【第 {segment.PageNumber} 页 · 槽位 {segment.SlotNumber}】{Environment.NewLine}" +
                    segment.Text.Trim()));
        var requestIds = segments
            .Select(static segment => segment.RequestId)
            .Where(static requestId => !string.IsNullOrWhiteSpace(requestId))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        _viewModel.StatusMessage = requestIds.Length == 0
            ? $"OCR 完成：{segments.Count} 个槽位"
            : $"OCR 完成：{segments.Count} 个槽位 · RequestId {string.Join(", ", requestIds.Take(3))}";
    }

    private async Task<IOcrRecognizer> CreateRecognizerAsync(
        OcrProviderProfile profile,
        CancellationToken cancellationToken)
    {
        if (profile.Kind == OcrProviderKind.WindowsLocal)
        {
            return new WindowsOcrRecognizer(profile);
        }

        if (string.IsNullOrWhiteSpace(profile.CredentialName))
        {
            throw new InvalidOperationException("腾讯 OCR 配置没有凭据引用名称。");
        }

        var credentials = await _settingsStore.GetTencentCredentialsAsync(
            profile.CredentialName,
            cancellationToken);
        return credentials is null
            ? throw new InvalidOperationException("腾讯 OCR 尚未配置 SecretId / SecretKey。请先打开“连接设置”。")
            : new TencentOcrRecognizer(_httpClient, profile, credentials);
    }

    private static string BuildOcrCacheKey(
        OcrProviderProfile profile,
        PageSlot slot,
        FitMode defaultFitMode)
    {
        var fit = slot.FitModeOverride ?? defaultFitMode;
        return string.Join(
            "|",
            profile.Id,
            profile.Kind,
            profile.CredentialName,
            profile.Region,
            profile.LanguageTag,
            slot.AssetId,
            slot.RotationDegrees,
            fit,
            slot.Crop.Left.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture),
            slot.Crop.Top.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture),
            slot.Crop.Right.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture),
            slot.Crop.Bottom.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture),
            slot.Bounds.Width.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
            slot.Bounds.Height.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task GenerateAiAsync(CancellationToken cancellationToken)
    {
        var profile = GetDefaultAiProfile(_settings)
            ?? throw new InvalidOperationException(
                "请先在“连接设置”中选择默认 AI 连接。");

        if (string.IsNullOrWhiteSpace(_viewModel.OcrText))
        {
            throw new InvalidOperationException("OCR 文本为空。请先识别，或在文本框内粘贴/输入内容。");
        }

        var apiKey = await _settingsStore.GetApiKeyAsync(
            profile.CredentialName,
            cancellationToken) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(apiKey) &&
            ProviderProfiles.RequiresApiKey(profile))
        {
            throw new InvalidOperationException(
                $"{profile.DisplayName} 尚未配置 API Key。OCR 文本未发送；请先打开“连接设置”。");
        }

        var systemPrompt = string.IsNullOrWhiteSpace(_viewModel.Prompt)
            ? null
            : _viewModel.Prompt;
        _viewModel.StatusMessage = $"正在请求 {profile.DisplayName}…";
        var result = await new AiClient(_httpClient).SendPromptAsync(
            profile,
            apiKey,
            new AiPrompt(
                _viewModel.OcrText,
                systemPrompt,
                profile.MaxOutputTokens,
                profile.Temperature),
            cancellationToken);
        _viewModel.AiOutput = result.Text;
        _viewModel.StatusMessage = result.Tokens is null
            ? $"AI 完成 · HTTP {(int)result.StatusCode} · {result.Latency.TotalSeconds:0.0}s"
            : $"AI 完成 · HTTP {(int)result.StatusCode} · {result.Latency.TotalSeconds:0.0}s · " +
              $"Token {result.Tokens.TotalTokens}";
    }

    private async Task GenerateAiAndCreateDraftAsync(CancellationToken cancellationToken)
    {
        await GenerateAiAsync(cancellationToken);
        _viewModel.CreateReimbursementDraftsFromIntelligenceText();
        await WarnReimbursementDraftDuplicatesAsync();
    }

    private void CopyAiOutput_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_viewModel.AiOutput))
        {
            return;
        }

        try
        {
            Clipboard.SetText(_viewModel.AiOutput);
            _viewModel.StatusMessage = "已复制 AI 回复";
        }
        catch (Exception exception) when (
            exception is System.Runtime.InteropServices.COMException
            or InvalidOperationException)
        {
            ShowError(exception.Message, "复制失败");
        }
    }

    private async void BuildReimbursementDraft_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CreateReimbursementDraftsFromIntelligenceText();
        await WarnReimbursementDraftDuplicatesAsync();
    }

    private void ClearReimbursementDraft_Click(object sender, RoutedEventArgs e) =>
        _viewModel.ClearReimbursementDrafts();

    private void DeleteSelectedReimbursementEntry_Click(object sender, RoutedEventArgs e)
    {
        if (ReimbursementEntriesGrid.SelectedItem is not ReimbursementEntryItemViewModel item)
        {
            _viewModel.StatusMessage = "请先选择要删除的报销草稿。";
            return;
        }

        _viewModel.RemoveReimbursementEntry(item.Id);
    }

    private async Task WarnReimbursementDraftDuplicatesAsync()
    {
        var entries = _viewModel.GetReimbursementDraftEntries()
            .Where(static entry => entry.Status == ReimbursementStatus.Draft)
            .ToArray();
        if (entries.Length == 0)
        {
            return;
        }

        ReimbursementLedger ledger;
        HistoricalReimbursementIndex importedHistory;
        try
        {
            ledger = await _reimbursementLedgerStore.LoadAsync(_settings.ReimbursementArchiveRoot);
            importedHistory = await _reimbursementHistoryStore.LoadAsync(_settings.ReimbursementArchiveRoot);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _viewModel.StatusMessage =
                $"报销查重暂不可用：{DiagnosticRedactor.Redact(exception.Message)}";
            return;
        }

        var matches = ReimbursementDuplicateDetector.FindMatches(
            entries,
            ledger.Entries,
            importedHistory.Records,
            includeLowRisk: true);
        var blockingMatches = matches
            .Where(static match => match.IsBlocking)
            .ToArray();
        if (blockingMatches.Length > 0)
        {
            ShowInformation(
                BuildReimbursementDuplicateMessage(
                    blockingMatches,
                    "发现可能重复报销。草稿已保留；出具时会阻止这些条目。"),
                "报销查重提示");
            return;
        }

        if (matches.Count > 0)
        {
            _viewModel.StatusMessage =
                $"查重提示：{matches.Count} 条记录日期和金额相同，请人工核对。";
        }
    }

    private void OpenReimbursementManager_Click(object sender, RoutedEventArgs e)
    {
        var window = new ReimbursementManagerWindow(
            _settingsStore,
            _reimbursementLedgerStore)
        {
            Owner = this,
        };
        window.ShowDialog();
    }

    private async void OpenReimbursementCalibration_Click(object sender, RoutedEventArgs e)
    {
        var preferredPrinterName = ReimbursementPrinterCombo.SelectedItem is PrinterQueueInfo printer
            ? printer.Name
            : _settings.LastReimbursementPrinterName;
        var window = new ReimbursementCalibrationWindow(
            _settingsStore,
            preferredPrinterName)
        {
            Owner = this,
        };
        window.ShowDialog();
        if (window.WasSaved)
        {
            await RunUiOperationAsync(LoadSettingsAsync, "刷新套打校准设置失败");
            _viewModel.StatusMessage = "报销单套打校准已更新。";
        }
    }

    private bool TryResolveSelectedPages(
        out IReadOnlyCollection<int> pageNumbers,
        out string error)
    {
        pageNumbers = Array.Empty<int>();
        error = string.Empty;
        var pageCount = _viewModel.Pages.Count;
        if (pageCount == 0)
        {
            error = "工程中没有页面。";
            return false;
        }

        var mode = (PrintRangeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "All";
        if (mode == "All")
        {
            pageNumbers = Enumerable.Range(1, pageCount).ToArray();
            return true;
        }

        if (mode == "Current")
        {
            pageNumbers = new[] { _viewModel.CurrentPageNumber };
            return true;
        }

        var pages = new SortedSet<int>();
        var parts = CustomPageRangeText.Text
            .Replace('，', ',')
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            var range = part
                .Replace('—', '-')
                .Replace('–', '-')
                .Split('-', StringSplitOptions.TrimEntries);
            if (range.Length == 1 &&
                int.TryParse(range[0], out var single) &&
                single >= 1 &&
                single <= pageCount)
            {
                pages.Add(single);
                continue;
            }

            if (range.Length == 2 &&
                int.TryParse(range[0], out var from) &&
                int.TryParse(range[1], out var to) &&
                from >= 1 &&
                to >= from &&
                to <= pageCount)
            {
                foreach (var page in Enumerable.Range(from, (to - from) + 1))
                {
                    pages.Add(page);
                }

                continue;
            }

            error = $"“{part}”不是有效页码。请输入 1-{pageCount} 范围内的页码，例如 1-3,5。";
            return false;
        }

        if (pages.Count == 0)
        {
            error = "请至少输入一个页码。";
            return false;
        }

        pageNumbers = pages.ToArray();
        return true;
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape &&
            _viewModel.Assets.Any(static asset => asset.IsRecycleConfirmationVisible))
        {
            CancelAllAssetRecycleConfirmations();
            _viewModel.StatusMessage = "已取消删除源文件";
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _isBusy)
        {
            _operationCancellation?.Cancel();
            e.Handled = true;
            return;
        }

        var isTextEditor = Keyboard.FocusedElement is TextBoxBase;
        if (e.Key == Key.Delete && !isTextEditor)
        {
            _viewModel.ClearSelectedSlot();
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.V when !isTextEditor:
                await PasteClipboardAsync(
                    replaceSelectedSlot: _viewModel.SelectedSlotIndex >= 0);
                e.Handled = true;
                break;
            case Key.S:
                await SaveProjectWithDialogAsync();
                e.Handled = true;
                break;
            case Key.O:
                OpenProject_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.N:
                NewProject_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.P:
                Print_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.Z when !isTextEditor:
                _viewModel.Undo();
                e.Handled = true;
                break;
            case Key.Y when !isTextEditor:
                _viewModel.Redo();
                e.Handled = true;
                break;
        }
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.Assets.Any(static asset => asset.IsRecycleConfirmationVisible) ||
            IsInsideAssetRecycleAction(e.OriginalSource as DependencyObject))
        {
            return;
        }

        CancelAllAssetRecycleConfirmations();
        _viewModel.StatusMessage = "已取消删除源文件";
    }

    private static bool IsInsideAssetRecycleAction(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is FrameworkElement
                {
                    Tag: "AssetRecycleAction",
                })
            {
                return true;
            }

            element = element switch
            {
                Visual => VisualTreeHelper.GetParent(element),
                FrameworkContentElement contentElement => contentElement.Parent,
                _ => LogicalTreeHelper.GetParent(element),
            };
        }

        return false;
    }

    private async Task PasteClipboardAsync(bool replaceSelectedSlot = false)
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToArray();
                await ImportPathsAsync(files, replaceSelectedSlot);
                return;
            }

            if (!Clipboard.ContainsImage())
            {
                _viewModel.StatusMessage = "剪贴板中没有图片或支持的文件";
                return;
            }

            var image = Clipboard.GetImage();
            if (image is null)
            {
                return;
            }

            var temporaryDirectory = Path.Combine(
                Path.GetTempPath(),
                "PaperCraft",
                "Clipboard");
            Directory.CreateDirectory(temporaryDirectory);
            var temporaryPath = Path.Combine(
                temporaryDirectory,
                $"clipboard-{Guid.NewGuid():N}.png");
            try
            {
                await File.WriteAllBytesAsync(
                    temporaryPath,
                    ImageLoader.EncodePng(image));
                await ImportPathsAsync([temporaryPath], replaceSelectedSlot);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        catch (Exception exception) when (
            exception is System.Runtime.InteropServices.COMException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            ShowError(exception.Message, "粘贴失败");
        }
    }

    private async Task<bool> ConfirmDiscardOrSaveAsync()
    {
        if (!_viewModel.IsDirty)
        {
            return true;
        }

        var result = MessageBox.Show(
            this,
            "当前工程有尚未保存的改动。\n\n是否先保存？",
            "纸匠 PaperCraft",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);
        return result switch
        {
            MessageBoxResult.Yes => await SaveProjectWithDialogAsync(),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            _recoveryTimer.Stop();
            _operationCancellation?.Cancel();
            _assetPreviewCancellation?.Cancel();
            _slotDetailCancellation?.Cancel();
            _httpClient.Dispose();
            _viewModel.Dispose();
            return;
        }

        e.Cancel = true;
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        if (_isBusy)
        {
            _operationCancellation?.Cancel();
            _viewModel.StatusMessage = "正在取消当前操作，请稍候…";
            _isClosing = false;
            return;
        }

        _recoveryTimer.Stop();
        while (_isSavingRecovery)
        {
            _viewModel.StatusMessage = "正在完成恢复副本写入，请稍候…";
            await Task.Delay(50);
        }

        var stateSaved = await SaveRecoverySnapshotAsync();
        if (!stateSaved)
        {
            var closeAnyway = MessageBox.Show(
                this,
                "当前工作状态自动保存失败。继续关闭可能丢失本次修改，是否仍要关闭？",
                "无法自动保存工程",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (closeAnyway != MessageBoxResult.Yes)
            {
                _isClosing = false;
                _recoveryTimer.Start();
                return;
            }
        }

        await PersistUiPreferencesAsync();
        _allowClose = true;
        Close();
    }

    private async Task PersistUiPreferencesAsync()
    {
        try
        {
            var latest = await _settingsStore.LoadAsync();
            latest.LastPrinterName =
                (PrinterCombo.SelectedItem as PrinterQueueInfo)?.Name
                ?? latest.LastPrinterName;
            latest.LastReimbursementPrinterName =
                (ReimbursementPrinterCombo.SelectedItem as PrinterQueueInfo)?.Name
                ?? latest.LastReimbursementPrinterName;
            latest.LastGridRows = _viewModel.Rows;
            latest.LastGridColumns = _viewModel.Columns;
            await _settingsStore.SaveAsync(latest);
            _settings = latest;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError(
                $"未能保存上次打印机和槽位数量：{DiagnosticRedactor.Redact(exception.Message)}",
                "偏好保存失败");
        }
    }

    private async Task<bool> RunUiOperationAsync(
        Func<CancellationToken, Task> operation,
        string errorTitle)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (_isBusy)
        {
            _viewModel.StatusMessage = "已有操作正在执行";
            return false;
        }

        _isBusy = true;
        _operationCancellation = new CancellationTokenSource();
        SetBusyState(true);
        try
        {
            await operation(_operationCancellation.Token);
            return true;
        }
        catch (OperationCanceledException) when (_operationCancellation.IsCancellationRequested)
        {
            _viewModel.StatusMessage = "操作已取消";
            return false;
        }
        catch (Exception exception)
        {
            var message = DiagnosticRedactor.Redact(exception.Message);
            _viewModel.StatusMessage = $"{errorTitle}：{message}";
            ShowError(message, errorTitle);
            return false;
        }
        finally
        {
            _operationCancellation.Dispose();
            _operationCancellation = null;
            _isBusy = false;
            SetBusyState(false);
        }
    }

    private void SetBusyState(bool busy)
    {
        BusyProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RecognizeButton.IsEnabled = !busy;
        SaveDefaultPromptButton.IsEnabled = !busy;
        PrintButton.IsEnabled = !busy && PrinterCombo.SelectedItem is not null;
        IssueReimbursementButton.IsEnabled = !busy && ReimbursementPrinterCombo.SelectedItem is not null;
        CompleteReimbursementButton.IsEnabled = !busy &&
                                                 PrinterCombo.SelectedItem is not null &&
                                                 ReimbursementPrinterCombo.SelectedItem is not null;
    }

    private static string CreatePrintCacheDirectory()
    {
        var root = Path.GetFullPath(Path.Combine(
            Path.GetTempPath(),
            "PaperCraft",
            "PrintJobs"));
        var path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupStalePrintCaches()
    {
        var root = Path.GetFullPath(Path.Combine(
            Path.GetTempPath(),
            "PaperCraft",
            "PrintJobs"));
        if (!Directory.Exists(root))
        {
            return;
        }

        var cutoff = DateTime.UtcNow.AddHours(-24);
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            var candidate = Path.GetFullPath(directory);
            var parent = Path.GetDirectoryName(candidate);
            var leaf = Path.GetFileName(candidate);
            if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(leaf, "N", out _) ||
                Directory.GetLastWriteTimeUtc(candidate) >= cutoff)
            {
                continue;
            }

            try
            {
                Directory.Delete(candidate, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                // A live job or security scanner may still hold the directory.
                // The next startup will retry after the age threshold.
            }
        }
    }

    private static void DeletePrintCacheDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        var root = Path.GetFullPath(Path.Combine(
            Path.GetTempPath(),
            "PaperCraft",
            "PrintJobs"));
        var candidate = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(candidate);
        var leaf = Path.GetFileName(candidate);
        if (!string.Equals(parent, root, StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(leaf, "N", out _))
        {
            throw new InvalidOperationException(
                "拒绝清理不属于纸匠打印临时目录的路径。");
        }

        Directory.Delete(candidate, recursive: true);
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var sanitized = new string(value
            .Select(character => invalid.Contains(character) ? '_' : character)
            .ToArray())
            .Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "未命名工程" : sanitized;
    }

    private static string BuildReimbursementDuplicateMessage(
        IReadOnlyCollection<ReimbursementDuplicateMatch> matches,
        string heading)
    {
        var lines = new List<string> { heading };
        foreach (var match in matches.Take(5))
        {
            lines.Add(string.Empty);
            lines.Add($"{DisplayDuplicateSeverity(match.Severity)}：{match.Reason}");
            lines.Add(
                $"当前：编号 {match.Candidate.Number} / {DisplayReimbursementEntryCompact(match.Candidate)}");
            if (match.IsSameBatch)
            {
                lines.Add($"同批：编号 {match.Existing.Number} / {DisplayReimbursementEntryCompact(match.Existing)}");
            }
            else if (match.Existing.IsHistorical)
            {
                lines.Add($"旧台账：{DisplayReimbursementEntryCompact(match.Existing)}");
            }
            else
            {
                var status = match.Existing.Status is { } value
                    ? ReimbursementStatusRules.ToDisplayText(value)
                    : "历史记录";
                lines.Add($"历史：编号 {match.Existing.Number} / {status} / {DisplayReimbursementEntryCompact(match.Existing)}");
            }
            if (!match.IsSameBatch &&
                !string.IsNullOrWhiteSpace(match.Existing.ArchivedEvidencePath))
            {
                lines.Add($"归档：{match.Existing.ArchivedEvidencePath}");
            }
        }

        if (matches.Count > 5)
        {
            lines.Add(string.Empty);
            lines.Add($"其余 {matches.Count - 5} 条已省略。");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string DisplayDuplicateSeverity(ReimbursementDuplicateSeverity severity) =>
        severity switch
        {
            ReimbursementDuplicateSeverity.Confirmed => "确定重复",
            ReimbursementDuplicateSeverity.High => "高度疑似",
            ReimbursementDuplicateSeverity.Low => "低风险提示",
            _ => "疑似重复",
        };

    private static string DisplayReimbursementEntryCompact(ReimbursementEntry entry)
    {
        var date = string.IsNullOrWhiteSpace(entry.DateText) ? "日期待确认" : entry.DateText;
        var source = string.IsNullOrWhiteSpace(entry.SourceLabel) ? "来源待确认" : entry.SourceLabel;
        return $"{date} / {entry.Amount:0.00} / {entry.Summary} / {source}";
    }

    private static string DisplayReimbursementEntryCompact(ReimbursementDuplicateReference entry)
    {
        var date = string.IsNullOrWhiteSpace(entry.DateText) ? "日期待确认" : entry.DateText;
        var source = string.IsNullOrWhiteSpace(entry.SourceLabel) ? "来源待确认" : entry.SourceLabel;
        return $"{date} / {entry.Amount:0.00} / {entry.Summary} / {source}";
    }

    private void ShowError(string message, string title) =>
        MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);

    private void ShowInformation(string message, string title) =>
        MessageBox.Show(
            this,
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Information);
}
