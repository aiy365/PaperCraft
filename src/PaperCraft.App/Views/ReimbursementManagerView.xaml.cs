using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PaperCraft.App.Services.Printing;
using PaperCraft.App.Services.Reimbursement;
using PaperCraft.App.Services.Settings;
using PaperCraft.App.ViewModels;
using PaperCraft.Core;

namespace PaperCraft.App.Views;

public partial class ReimbursementManagerView : UserControl
{
    private readonly LocalSettingsStore _settingsStore;
    private readonly ReimbursementLedgerStore _ledgerStore;
    private readonly ReimbursementHistoryStore _historyStore;
    private readonly ReimbursementFormPrintService _formPrintService = new();
    private readonly ReimbursementEvidencePrintService _evidencePrintService = new();
    private readonly WpfPrinterCatalog _printerCatalog = new();
    private readonly ObservableCollection<ReimbursementBatchRowViewModel> _rows = [];
    private readonly ObservableCollection<ReimbursementBatchEditItem> _inlineEditItems = [];
    private ApplicationSettings _settings = new();
    private ReimbursementLedger _ledger = ReimbursementLedger.Empty();
    private int _historyCount;
    private ReimbursementBatchRowViewModel? _editingBatch;
    private bool _printersReady;

    public ReimbursementManagerView(
        LocalSettingsStore settingsStore,
        ReimbursementLedgerStore ledgerStore,
        ReimbursementHistoryStore? historyStore = null)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _ledgerStore = ledgerStore ?? throw new ArgumentNullException(nameof(ledgerStore));
        _historyStore = historyStore ?? new ReimbursementHistoryStore();
        InitializeComponent();
        LedgerGrid.ItemsSource = _rows;
        InlineEditorGrid.ItemsSource = _inlineEditItems;
        StatusFilterCombo.ItemsSource = new object[]
        {
            "全部",
            ReimbursementStatus.Printed,
            ReimbursementStatus.Reimbursed,
            ReimbursementStatus.Reconciled,
        };
        StatusFilterCombo.SelectedIndex = 0;
    }

    private Window ShellWindow =>
        Window.GetWindow(this)
        ?? Application.Current?.MainWindow
        ?? throw new InvalidOperationException("报销管理尚未附加到主窗口。");

    public Task RefreshAsync() => ReloadAsync();

    public bool TryLeave()
    {
        if (_editingBatch is null)
        {
            return true;
        }

        if (MessageBox.Show(
                ShellWindow,
                $"{_editingBatch.NumberText} 还有未保存的修改。离开报销管理将放弃这些修改，是否继续？",
                "放弃未保存修改",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return false;
        }

        DiscardInlineEdit();
        return true;
    }

    private async void Refresh_OnClick(object sender, RoutedEventArgs e) => await ReloadAsync();

    private void StatusFilterCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void SearchText_OnTextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void LedgerGrid_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_editingBatch is null)
        {
            RefreshDetailPane();
        }
        UpdateActionAvailability();
        UpdateSummaryText();
    }

    private void LedgerGrid_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LedgerGrid.SelectedItems.Count == 1 && LedgerGrid.SelectedItem is ReimbursementBatchRowViewModel)
        {
            BeginInlineEdit();
            e.Handled = true;
        }
    }

    private void InlineEditorGrid_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_editingBatch is not null || LedgerGrid.SelectedItems.Count != 1)
        {
            return;
        }

        var sourceCell = FindVisualParent<DataGridCell>(e.OriginalSource as DependencyObject);
        BeginInlineEdit(sourceCell?.Column.DisplayIndex ?? 2);
        e.Handled = true;
    }

    private void DetailRow_OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not DataGridRow { DataContext: ReimbursementBatchEditItem item } row)
        {
            return;
        }

        row.ToolTip = CreateEvidencePreviewToolTip(item);
    }

    private void DetailRow_OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is DataGridRow row)
        {
            row.ToolTip = null;
        }
    }

    private ToolTip CreateEvidencePreviewToolTip(ReimbursementBatchEditItem item)
    {
        var workArea = SystemParameters.WorkArea;
        var previewSize = CalculateEvidencePreviewSize(workArea.Width, workArea.Height);
        var panel = new StackPanel { MaxWidth = previewSize.Width + 20 };
        panel.Children.Add(new TextBlock
        {
            Text = $"{item.NumberText} · {item.Summary}",
            FontWeight = FontWeights.SemiBold,
            Foreground = TryFindResource("InkBrush") as Brush ?? Brushes.Black,
            TextWrapping = TextWrapping.Wrap,
        });

        var preview = item.EvidencePreview;
        if (preview is not null)
        {
            panel.Children.Add(new Border
            {
                Margin = new Thickness(0, 10, 0, 8),
                Padding = new Thickness(8),
                Background = Brushes.White,
                BorderBrush = TryFindResource("BorderBrush") as Brush ?? Brushes.LightGray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = new Image
                {
                    Source = preview,
                    MaxWidth = previewSize.Width,
                    MaxHeight = previewSize.Height,
                    Stretch = Stretch.Uniform,
                    SnapsToDevicePixels = true,
                },
            });
            panel.Children.Add(new TextBlock
            {
                Text = item.EvidenceFileName,
                FontSize = 11,
                Foreground = TryFindResource("MutedInkBrush") as Brush ?? Brushes.DimGray,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        else
        {
            panel.Children.Add(new TextBlock
            {
                Margin = new Thickness(0, 9, 0, 0),
                Text = item.EvidenceStatusText,
                Foreground = TryFindResource("MutedInkBrush") as Brush ?? Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        return new ToolTip
        {
            Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse,
            HorizontalOffset = 14,
            VerticalOffset = 12,
            MaxWidth = workArea.Width * 0.76,
            MaxHeight = workArea.Height * 0.80,
            Padding = new Thickness(12),
            Content = panel,
        };
    }

    internal static Size CalculateEvidencePreviewSize(double workAreaWidth, double workAreaHeight)
    {
        if (!double.IsFinite(workAreaWidth) || workAreaWidth <= 0 ||
            !double.IsFinite(workAreaHeight) || workAreaHeight <= 0)
        {
            return new Size(720, 480);
        }

        // The image itself uses roughly 64% of the available height. Together with the
        // title and filename, the whole tooltip stays within 80% of the working area.
        var previewWidth = Math.Min(Math.Max(720, workAreaWidth * 0.62), workAreaWidth * 0.72);
        var previewHeight = Math.Min(Math.Max(360, workAreaHeight * 0.64), workAreaHeight * 0.76);
        return new Size(previewWidth, previewHeight);
    }

    private void LedgerGrid_OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var row = ItemsControl.ContainerFromElement(
            LedgerGrid,
            e.OriginalSource as DependencyObject) as ListBoxItem;
        if (row?.DataContext is not ReimbursementBatchRowViewModel)
        {
            return;
        }

        if (!row.IsSelected)
        {
            LedgerGrid.SelectedItems.Clear();
            row.IsSelected = true;
        }

        LedgerGrid.Focus();
    }

    private async void MarkReimbursed_OnClick(object sender, RoutedEventArgs e) => await UpdateSelectedStatusAsync(ReimbursementStatus.Reimbursed);

    private async void MarkReconciled_OnClick(object sender, RoutedEventArgs e) => await UpdateSelectedStatusAsync(ReimbursementStatus.Reconciled);

    private void Edit_OnClick(object sender, RoutedEventArgs e) => BeginInlineEdit();

    private async void Split_OnClick(object sender, RoutedEventArgs e)
    {
        if (ReprintPrinterCombo.SelectedItem is not PrinterQueueInfo formPrinter)
        {
            MessageBox.Show(ShellWindow, "请先选择报销单打印机。", "拆分报销单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var batches = GetSelectedBatchRows();
        if (batches.Count != 1)
        {
            MessageBox.Show(ShellWindow, "请选择一张需要拆分的报销单。", "拆分报销单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var batch = batches[0];
        if (batch.ItemCount < 2)
        {
            MessageBox.Show(ShellWindow, "这张报销单只有一项费用，无法继续拆分。", "拆分报销单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (batch.Status != ReimbursementStatus.Printed)
        {
            MessageBox.Show(
                ShellWindow,
                "只有“已打印”且尚未报销的整单可以拆分。已经报销或销账的记录不能改组，以免账务状态失真。",
                "当前状态不能拆分",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var splitWindow = new SplitReimbursementWindow(batch) { Owner = ShellWindow };
        if (splitWindow.ShowDialog() != true)
        {
            return;
        }

        var evidencePrinter = EvidencePrinterCombo.SelectedItem as PrinterQueueInfo;
        if (PrintEvidenceWithReprintCheck.IsChecked == true && evidencePrinter is null)
        {
            MessageBox.Show(ShellWindow, "已勾选同时打印凭证，请选择凭证打印机。", "拆分报销单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var formsSubmitted = false;
        var ledgerSaved = false;
        try
        {
            var timestamp = DateTimeOffset.Now;
            var issueTimestamp = batch.IssueTimestamp ?? timestamp;
            var printOutcome = await _formPrintService.SubmitGroupsAsync(
                formPrinter.Name,
                splitWindow.Groups,
                _settings,
                issueTimestamp);
            if (!printOutcome.IsSubmittedToQueue)
            {
                throw new InvalidOperationException(printOutcome.Message);
            }
            formsSubmitted = true;

            var assignments = new Dictionary<Guid, string>();
            for (var index = 0; index < splitWindow.Groups.Count; index++)
            {
                var newBatchId = $"RB{timestamp:yyyyMMddHHmmssfff}-S{index + 1}";
                foreach (var entry in splitWindow.Groups[index])
                {
                    assignments.Add(entry.Id, newBatchId);
                }
            }

            var entryIds = batch.Entries.Select(static entry => entry.Id).ToArray();
            var updatedLedger = _ledger
                .ReassignBatches(assignments, timestamp)
                .MarkReprinted(entryIds, timestamp);
            await _ledgerStore.SaveAsync(_settings.ReimbursementArchiveRoot, updatedLedger);
            _ledger = updatedLedger;
            ledgerSaved = true;
            _settings.LastReimbursementPrinterName = formPrinter.Name;
            await _settingsStore.SaveAsync(_settings);

            var evidenceText = string.Empty;
            if (PrintEvidenceWithReprintCheck.IsChecked == true && evidencePrinter is not null)
            {
                var evidenceOutcome = await _evidencePrintService.SubmitAsync(
                    evidencePrinter.Name,
                    batch.Entries);
                if (evidenceOutcome.IsSubmittedToQueue)
                {
                    _settings.LastPrinterName = evidencePrinter.Name;
                    await _settingsStore.SaveAsync(_settings);
                    evidenceText = $"，并提交 {evidenceOutcome.PrintedEvidenceCount} 张凭证";
                }
                else
                {
                    MessageBox.Show(
                        ShellWindow,
                        $"报销单已成功拆分并进入打印队列，但凭证没有提交：\n\n{evidenceOutcome.Message}",
                        "凭证打印未完成",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }

            ApplyFilter();
            StatusText.Text = $"已将 {batch.NumberText} 拆成 {splitWindow.Groups.Count} 张报销单{evidenceText}；费用编号和查重记录保持不变。";
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            var prefix = formsSubmitted && !ledgerSaved
                ? "新的报销单可能已经进入打印队列，但台账未能保存拆分结果。请先检查打印队列，不要立即重复拆分。\n\n"
                : ledgerSaved
                    ? "拆分结果已经保存，报销单也已提交；后续的设置保存或凭证打印未完成。\n\n"
                    : string.Empty;
            if (ledgerSaved)
            {
                ApplyFilter();
                StatusText.Text = "报销单拆分已保存，但后续操作未全部完成。";
            }
            else if (formsSubmitted)
            {
                StatusText.Text = "打印队列与拆分台账可能不一致，请先检查打印队列。";
            }
            MessageBox.Show(ShellWindow, prefix + exception.Message, "拆分未全部完成", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenArchiveRoot_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_settings.ReimbursementArchiveRoot);
            Process.Start(new ProcessStartInfo { FileName = _settings.ReimbursementArchiveRoot, UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(ShellWindow, exception.Message, "无法打开归档目录", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BeginInlineEdit(int editorColumnIndex = 2)
    {
        var selected = GetSelectedBatchRows();
        if (selected.Count != 1)
        {
            MessageBox.Show(ShellWindow, "请选择一张报销单；双击报销单即可直接编辑本单的全部费用。", "编辑报销单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var batch = selected[0];
        if (batch.Entries.Any(static entry => entry.Status is ReimbursementStatus.Reimbursed or ReimbursementStatus.Reconciled) &&
            MessageBox.Show(ShellWindow, "这张报销单已经进入财务流程，继续编辑会留下修改时间。是否继续？", "编辑历史报销单", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        _editingBatch = batch;
        ShowBatchDetails(batch);
        SetInlineEditingState(true);
        StatusText.Text = $"正在编辑 {batch.NumberText}；其他整单操作已暂时锁定，保存或放弃修改后恢复。";
        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () =>
            {
                if (_inlineEditItems.Count == 0)
                {
                    return;
                }

                InlineEditorGrid.SelectedItem = _inlineEditItems[0];
                var columnIndex = Math.Clamp(editorColumnIndex, 1, InlineEditorGrid.Columns.Count - 1);
                InlineEditorGrid.CurrentCell = new DataGridCellInfo(
                    _inlineEditItems[0],
                    InlineEditorGrid.Columns[columnIndex]);
                InlineEditorGrid.ScrollIntoView(_inlineEditItems[0], InlineEditorGrid.Columns[columnIndex]);
                InlineEditorGrid.Focus();
                InlineEditorGrid.BeginEdit();
            });
    }

    private void CopySelectedNumber_OnClick(object sender, RoutedEventArgs e)
    {
        var batches = GetSelectedBatchRows();
        if (batches.Count == 0)
        {
            MessageBox.Show(ShellWindow, "请选择要复制编号的报销单。", "复制报销单编号", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, batches.Select(static batch => batch.NumberText)));
            StatusText.Text = $"已复制 {batches.Count} 张报销单的编号";
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            MessageBox.Show(ShellWindow, exception.Message, "无法复制编号", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static T? FindVisualParent<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T target)
            {
                return target;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private void CancelInlineEdit_OnClick(object sender, RoutedEventArgs e)
        => DiscardInlineEdit();

    private void DiscardInlineEdit()
    {
        var batch = _editingBatch;
        _editingBatch = null;
        SetInlineEditingState(false);
        if (batch is not null)
        {
            ShowBatchDetails(batch);
        }
        else
        {
            RefreshDetailPane();
        }
        UpdateSummaryText();
    }

    private async void SaveInlineEdit_OnClick(object sender, RoutedEventArgs e)
    {
        if (_editingBatch is null)
        {
            return;
        }

        InlineEditorGrid.CommitEdit();
        InlineEditorGrid.CommitEdit();
        var replacements = new List<ReimbursementEntry>(_inlineEditItems.Count);
        foreach (var item in _inlineEditItems)
        {
            if (!item.TryCreateReplacement(out var replacement, out var error))
            {
                MessageBox.Show(ShellWindow, error, "内容无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            replacements.Add(replacement);
        }

        try
        {
            var updated = _ledger;
            var timestamp = DateTimeOffset.Now;
            foreach (var entry in replacements)
            {
                updated = updated.UpdateEntry(entry, timestamp);
            }

            await _ledgerStore.SaveAsync(_settings.ReimbursementArchiveRoot, updated);
            _ledger = updated;
            var numberText = _editingBatch.NumberText;
            var batchKey = _editingBatch.BatchKey;
            _editingBatch = null;
            SetInlineEditingState(false);
            ApplyFilter(batchKey);
            StatusText.Text = $"已保存 {numberText} 的整单修改";
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ShellWindow, exception.Message, "无法保存直接修改", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshDetailPane()
    {
        var selected = GetSelectedBatchRows();
        if (selected.Count == 1)
        {
            ShowBatchDetails(selected[0]);
            return;
        }

        _inlineEditItems.Clear();
        InlineEditorGrid.Visibility = Visibility.Collapsed;
        EmptyDetailsBorder.Visibility = Visibility.Visible;
        DetailModeBadge.Visibility = Visibility.Collapsed;
        if (selected.Count == 0)
        {
            DetailTitleText.Text = "请选择一张报销单";
            DetailSubtitleText.Text = "从左侧选择整单后，这里会完整显示 1–5 项费用。";
            DetailEmptyTitleText.Text = _rows.Count == 0 ? "没有符合条件的报销单" : "选择一张报销单";
            DetailEmptyBodyText.Text = _rows.Count == 0
                ? "可调整搜索或状态筛选；金额搜索同时匹配整单合计和单个项目。"
                : "查看项目、金额和附件张数；双击左侧整单即可直接编辑。";
        }
        else
        {
            var amount = selected.Sum(static batch => batch.Amount);
            DetailTitleText.Text = $"已选择 {selected.Count} 张报销单";
            DetailSubtitleText.Text = $"共 {selected.Sum(static batch => batch.ItemCount)} 项费用 · 合计 ¥{amount:0.00}";
            DetailEmptyTitleText.Text = "当前为批量选择";
            DetailEmptyBodyText.Text = "可在下方批量重打或推进整单状态；编辑和拆分需要只选择一张报销单。";
        }
    }

    private void ShowBatchDetails(ReimbursementBatchRowViewModel batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        _inlineEditItems.Clear();
        foreach (var entry in batch.Entries.OrderBy(static entry => entry.Number))
        {
            _inlineEditItems.Add(new ReimbursementBatchEditItem(entry));
        }

        DetailTitleText.Text = batch.NumberText;
        var reprintText = batch.ReprintCount == 0 ? "未重打" : $"已重打 {batch.ReprintCount} 次";
        DetailSubtitleText.Text =
            $"{batch.StatusText} · {batch.DateText} · {batch.ItemCount} 项 / {batch.AttachmentCount} 张凭证 · " +
            $"合计 ¥{batch.Amount:0.00} · {reprintText} · 批次 {batch.BatchIdText}";
        DetailModeBadge.Visibility = Visibility.Visible;
        DetailModeText.Text = _editingBatch is null ? "查看" : "编辑中";
        EmptyDetailsBorder.Visibility = Visibility.Collapsed;
        InlineEditorGrid.Visibility = Visibility.Visible;
    }

    private void SetInlineEditingState(bool editing)
    {
        InlineEditorGrid.IsReadOnly = !editing;
        InlineEditorActions.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        DetailModeBadge.Visibility = _inlineEditItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        DetailModeText.Text = editing ? "编辑中" : "查看";
        LedgerGrid.IsEnabled = !editing;
        SearchText.IsEnabled = !editing;
        StatusFilterCombo.IsEnabled = !editing;
        PrintOptionsBorder.IsEnabled = !editing;
        BatchActionPanel.IsEnabled = !editing;
        StatusActionPanel.IsEnabled = !editing;
        UpdateActionAvailability();
    }

    private void UpdateActionAvailability()
    {
        var selected = GetSelectedBatchRows();
        var available = _editingBatch is null;
        var single = selected.Count == 1 ? selected[0] : null;
        var entries = selected.SelectMany(static batch => batch.Entries).ToArray();

        EditBatchButton.IsEnabled = available && single is not null;
        SplitBatchButton.IsEnabled = available &&
                                     _printersReady &&
                                     single is { ItemCount: >= 2, Status: ReimbursementStatus.Printed };
        ReprintButton.IsEnabled = available && _printersReady && selected.Count > 0;
        MarkReimbursedButton.IsEnabled = available &&
                                         entries.Any(static entry => entry.Status == ReimbursementStatus.Printed) &&
                                         entries.All(static entry => entry.Status is ReimbursementStatus.Printed or ReimbursementStatus.Reimbursed);
        MarkReconciledButton.IsEnabled = available &&
                                         entries.Any(static entry => entry.Status == ReimbursementStatus.Reimbursed) &&
                                         entries.All(static entry => entry.Status is ReimbursementStatus.Reimbursed or ReimbursementStatus.Reconciled);
        DeleteBatchButton.IsEnabled = available && selected.Count > 0;
        PrintOptionsBorder.IsEnabled = available && _printersReady && selected.Count > 0;
    }

    private async void Delete_OnClick(object sender, RoutedEventArgs e)
    {
        var batches = GetSelectedBatchRows();
        if (batches.Count == 0)
        {
            MessageBox.Show(ShellWindow, "请选择要永久删除的报销单。", "永久删除", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var entries = batches.SelectMany(static batch => batch.Entries).ToArray();
        var amount = batches.Sum(static batch => batch.Amount);
        var result = MessageBox.Show(
            ShellWindow,
            $"将永久删除 {batches.Count} 张报销单、{entries.Length} 项费用（合计 ¥{amount:0.00}）及其归档证据。\n\n编号不会重新计算；原始素材文件不受影响。此操作不可恢复，是否继续？",
            "确认永久删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var archiveRoot = Path.GetFullPath(_settings.ReimbursementArchiveRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var evidencePaths = entries
                .Select(static entry => entry.ArchivedEvidencePath)
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFullPath(path!))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var outsideRoot = evidencePaths.FirstOrDefault(path => !path.StartsWith(archiveRoot, StringComparison.OrdinalIgnoreCase));
            if (outsideRoot is not null)
            {
                throw new InvalidOperationException($"检测到归档路径不在纸匠归档目录内，已停止删除：{outsideRoot}");
            }

            var updatedLedger = _ledger.RemoveEntries(entries.Select(static entry => entry.Id));
            var retainedEvidencePaths = updatedLedger.Entries
                .Select(static entry => entry.ArchivedEvidencePath)
                .Where(static path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetFullPath(path!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            await _ledgerStore.SaveAsync(_settings.ReimbursementArchiveRoot, updatedLedger);
            _ledger = updatedLedger;

            var deletionFailures = new List<string>();
            foreach (var evidencePath in evidencePaths.Where(path => !retainedEvidencePaths.Contains(path)))
            {
                try
                {
                    if (File.Exists(evidencePath))
                    {
                        File.Delete(evidencePath);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    deletionFailures.Add($"{evidencePath}：{exception.Message}");
                }
            }

            _editingBatch = null;
            _inlineEditItems.Clear();
            SetInlineEditingState(false);
            ApplyFilter();
            StatusText.Text = deletionFailures.Count == 0
                ? $"已永久删除 {batches.Count} 张报销单；编号序列保持不变。"
                : $"台账已删除 {batches.Count} 张报销单，但有 {deletionFailures.Count} 个归档文件未能删除。";
            if (deletionFailures.Count > 0)
            {
                MessageBox.Show(
                    ShellWindow,
                    "报销记录已永久删除，但以下归档文件仍被系统占用或无权删除：\n\n" +
                    string.Join("\n", deletionFailures.Take(6)),
                    "部分归档文件未删除",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(ShellWindow, exception.Message, "永久删除失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Reprint_OnClick(object sender, RoutedEventArgs e)
    {
        if (ReprintPrinterCombo.SelectedItem is not PrinterQueueInfo printer)
        {
            MessageBox.Show(ShellWindow, "请先选择报销单打印机。", "重打整单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var batches = GetSelectedBatchRows();
        if (batches.Count == 0)
        {
            MessageBox.Show(ShellWindow, "请选择至少一张已出具的报销单。", "重打整单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (batches.Any(static batch => batch.Entries.Any(entry => entry.Status == ReimbursementStatus.Draft)))
        {
            MessageBox.Show(ShellWindow, "草稿还没有正式出具，不能重打；请先在工作台完成报销单出具。", "重打整单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var evidencePrinter = EvidencePrinterCombo.SelectedItem as PrinterQueueInfo;
        if (PrintEvidenceWithReprintCheck.IsChecked == true && evidencePrinter is null)
        {
            MessageBox.Show(ShellWindow, "已勾选同时打印凭证，请选择凭证打印机。", "重打整单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var successfulIds = new List<Guid>();
        var completedBatches = 0;
        var acceptedButNotRecorded = false;
        try
        {
            foreach (var batch in batches)
            {
                var issueTimestamp = batch.IssueTimestamp ?? DateTimeOffset.Now;
                var outcome = await _formPrintService.SubmitAsync(
                    printer.Name,
                    batch.Entries,
                    _settings,
                    issueTimestamp);
                if (!outcome.IsSubmittedToQueue) throw new InvalidOperationException(outcome.Message);
                acceptedButNotRecorded = true;
                var batchIds = batch.Entries.Select(static entry => entry.Id).ToArray();
                var updatedLedger = _ledger.MarkReprinted(batchIds, DateTimeOffset.Now);
                await _ledgerStore.SaveAsync(_settings.ReimbursementArchiveRoot, updatedLedger);
                _ledger = updatedLedger;
                acceptedButNotRecorded = false;
                successfulIds.AddRange(batchIds);
                completedBatches++;
            }

            _settings.LastReimbursementPrinterName = printer.Name;
            await _settingsStore.SaveAsync(_settings);

            var evidenceText = string.Empty;
            if (PrintEvidenceWithReprintCheck.IsChecked == true && evidencePrinter is not null)
            {
                var evidenceOutcome = await _evidencePrintService.SubmitAsync(
                    evidencePrinter.Name,
                    batches.SelectMany(static batch => batch.Entries).ToArray());
                if (evidenceOutcome.IsSubmittedToQueue)
                {
                    _settings.LastPrinterName = evidencePrinter.Name;
                    await _settingsStore.SaveAsync(_settings);
                    evidenceText = $"，并提交 {evidenceOutcome.PrintedEvidenceCount} 张凭证";
                }
                else
                {
                    MessageBox.Show(
                        ShellWindow,
                        $"报销单已进入打印队列，但凭证没有提交：\n\n{evidenceOutcome.Message}",
                        "凭证打印未完成",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }

            ApplyFilter(batches.Count == 1 ? batches[0].BatchKey : null);
            StatusText.Text = $"已重打 {batches.Count} 张报销单（{successfulIds.Count} 项费用）{evidenceText}；没有生成新编号。";
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var progress = acceptedButNotRecorded
                ? "当前报销单可能已经进入打印队列，但台账未能记录本次重打。请先检查打印队列，避免立即重复提交。\n\n"
                : completedBatches > 0
                    ? $"前 {completedBatches} 张报销单已经成功重打并写入台账，后续任务已停止。\n\n"
                    : string.Empty;
            if (completedBatches > 0)
            {
                ApplyFilter(batches.Count == 1 ? batches[0].BatchKey : null);
            }
            StatusText.Text = acceptedButNotRecorded
                ? "打印队列与台账状态可能不一致，请先检查打印队列。"
                : $"重打在第 {completedBatches + 1} 张停止；已完成 {completedBatches} 张。";
            MessageBox.Show(ShellWindow, progress + exception.Message, "重打未全部完成", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task ReloadAsync()
    {
        _printersReady = false;
        ReprintPrinterCombo.ItemsSource = null;
        EvidencePrinterCombo.ItemsSource = null;
        try
        {
            _editingBatch = null;
            SetInlineEditingState(false);
            StatusText.Text = "正在读取本地报销台账…";
            _settings = await _settingsStore.LoadAsync();
            _ledger = await _ledgerStore.LoadAsync(_settings.ReimbursementArchiveRoot);
            ApplyFilter();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText.Text = "台账加载失败";
            MessageBox.Show(ShellWindow, exception.Message, "无法加载报销管理", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        try
        {
            var history = await _historyStore.LoadAsync(_settings.ReimbursementArchiveRoot);
            _historyCount = history.Records.Count;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _historyCount = 0;
            MessageBox.Show(
                ShellWindow,
                $"报销台账已经正常加载，但历史查重库暂时不可用：\n\n{exception.Message}\n\n这不会隐藏或修改现有报销记录。",
                "历史查重库未加载",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        UpdateSummaryText();

        PrinterQueryResult<IReadOnlyList<PrinterQueueInfo>>? printerResult = null;
        try
        {
            printerResult = await Task.Run(_printerCatalog.GetPrinters);
        }
        catch (Exception)
        {
            // Printer drivers are external to the ledger. A broken or stalled driver
            // must never prevent existing reimbursement records from being managed.
        }

        var printers = printerResult?.Value ?? Array.Empty<PrinterQueueInfo>();
        ReprintPrinterCombo.ItemsSource = printers;
        ReprintPrinterCombo.SelectedItem = printers.FirstOrDefault(printer =>
            string.Equals(printer.Name, _settings.LastReimbursementPrinterName, StringComparison.OrdinalIgnoreCase))
            ?? printers.FirstOrDefault(static printer => printer.IsDefault)
            ?? printers.FirstOrDefault();
        EvidencePrinterCombo.ItemsSource = printers;
        EvidencePrinterCombo.SelectedItem = printers.FirstOrDefault(printer =>
            string.Equals(printer.Name, _settings.LastPrinterName, StringComparison.OrdinalIgnoreCase))
            ?? printers.FirstOrDefault(static printer => printer.IsDefault)
            ?? printers.FirstOrDefault();
        _printersReady = printers.Count > 0;
        UpdateActionAvailability();
        if (!_printersReady)
        {
            StatusText.Text += " · 打印机暂不可用，查看和账务操作不受影响";
        }
    }

    private void ApplyFilter(string? preferredBatchKey = null)
    {
        if (!IsInitialized) return;
        var selected = GetSelectedBatchRows();
        var batchKeyToRestore = preferredBatchKey ??
            (selected.Count == 1 ? selected[0].BatchKey : null);
        var selectedStatus = StatusFilterCombo.SelectedItem is ReimbursementStatus status ? status : (ReimbursementStatus?)null;
        var query = SearchText?.Text.Trim() ?? string.Empty;
        var batches = CreateBatchRows(_ledger.Entries)
            .Where(batch => selectedStatus is null || batch.Status == selectedStatus)
            .Where(batch => batch.MatchesSearch(query))
            .OrderByDescending(static batch => batch.SortNumber)
            .ToArray();
        _rows.Clear();
        foreach (var batch in batches) _rows.Add(batch);
        BatchListCountText.Text = $"{_rows.Count} 张";
        if (batchKeyToRestore is not null &&
            _rows.FirstOrDefault(row => string.Equals(row.BatchKey, batchKeyToRestore, StringComparison.Ordinal)) is { } restored)
        {
            LedgerGrid.SelectedItem = restored;
            LedgerGrid.ScrollIntoView(restored);
        }
        else if (_rows.Count > 0)
        {
            LedgerGrid.SelectedItem = _rows[0];
            LedgerGrid.ScrollIntoView(_rows[0]);
        }
        else
        {
            RefreshDetailPane();
        }
        UpdateSummaryText();
    }

    private async Task UpdateSelectedStatusAsync(ReimbursementStatus nextStatus)
    {
        var batches = GetSelectedBatchRows();
        if (batches.Count == 0)
        {
            MessageBox.Show(ShellWindow, "请选择至少一张报销单。", "整单状态", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (batches.Any(static batch => batch.Status is null))
        {
            MessageBox.Show(ShellWindow, "所选报销单内部状态不一致，无法整单更新；请先检查这张报销单的条目。", "整单状态不能跳跃", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var selectedEntries = batches.SelectMany(static batch => batch.Entries).ToArray();
        var invalid = selectedEntries.FirstOrDefault(entry => entry.Status != nextStatus && ReimbursementStatusRules.GetNextStatus(entry.Status) != nextStatus);
        if (invalid is not null)
        {
            var invalidBatch = batches.First(batch => batch.Entries.Any(entry => entry.Id == invalid.Id));
            MessageBox.Show(
                ShellWindow,
                $"{invalidBatch.NumberText} 不能直接变更为“{ReimbursementStatusRules.ToDisplayText(nextStatus)}”。请按“已打印 → 已报销 → 已销账”顺序操作，且整单条目必须处于同一阶段。",
                "整单状态不能跳跃",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            var timestamp = DateTimeOffset.Now;
            var updatedLedger = _ledger;
            foreach (var entry in selectedEntries.Where(entry => entry.Status != nextStatus))
            {
                updatedLedger = updatedLedger.UpdateStatus(entry.Id, nextStatus, timestamp);
            }
            await _ledgerStore.SaveAsync(_settings.ReimbursementArchiveRoot, updatedLedger);
            _ledger = updatedLedger;
            ApplyFilter();
            var amount = batches.Sum(static batch => batch.Amount);
            StatusText.Text = $"已将 {batches.Count} 张报销单（{selectedEntries.Length} 项）标记为{ReimbursementStatusRules.ToDisplayText(nextStatus)} · 合计 ¥{amount:0.00}";
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ShellWindow, exception.Message, "无法更新整单状态", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private IReadOnlyList<ReimbursementBatchRowViewModel> GetSelectedBatchRows() =>
        LedgerGrid.SelectedItems.OfType<ReimbursementBatchRowViewModel>().ToArray();

    private void UpdateSummaryText()
    {
        if (StatusText is null) return;
        var filteredAmount = _rows.Sum(static row => row.Amount);
        var selected = GetSelectedBatchRows();
        var selectedAmount = selected.Sum(static row => row.Amount);
        var selectedText = selected.Count == 0
            ? string.Empty
            : $" · 已选 {selected.Count} 张 / ¥{selectedAmount:0.00}";
        StatusText.Text = $"当前显示 {_rows.Count} 张报销单 · 金额合计 ¥{filteredAmount:0.00}{selectedText} · 历史查重 {_historyCount} 条";
    }

    private static IReadOnlyList<ReimbursementBatchRowViewModel> CreateBatchRows(IReadOnlyList<ReimbursementEntry> entries) =>
        entries
            .GroupBy(entry => string.IsNullOrWhiteSpace(entry.BatchId) ? $"entry:{entry.Id:N}" : $"batch:{entry.BatchId}", StringComparer.Ordinal)
            .Select(group => new ReimbursementBatchRowViewModel(group.OrderBy(static entry => entry.Number).ToArray()))
            .ToArray();
}
