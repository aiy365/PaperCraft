using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PaperCraft.App.Services.Printing;
using PaperCraft.App.Services.Reimbursement;
using PaperCraft.App.Services.Settings;
using PaperCraft.App.ViewModels;
using PaperCraft.Core;

namespace PaperCraft.App.Views;

public partial class ReimbursementManagerWindow : Window
{
    private readonly LocalSettingsStore _settingsStore;
    private readonly ReimbursementLedgerStore _ledgerStore;
    private readonly ReimbursementHistoryStore _historyStore = new();
    private readonly ReimbursementFormPrintService _formPrintService = new();
    private readonly WpfPrinterCatalog _printerCatalog = new();
    private readonly ObservableCollection<ReimbursementBatchRowViewModel> _rows = [];
    private readonly ObservableCollection<ReimbursementBatchEditItem> _inlineEditItems = [];
    private ApplicationSettings _settings = new();
    private ReimbursementLedger _ledger = ReimbursementLedger.Empty();
    private int _historyCount;
    private ReimbursementBatchRowViewModel? _editingBatch;

    public ReimbursementManagerWindow(LocalSettingsStore settingsStore, ReimbursementLedgerStore ledgerStore)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _ledgerStore = ledgerStore ?? throw new ArgumentNullException(nameof(ledgerStore));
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

    private async void Window_OnLoaded(object sender, RoutedEventArgs e) => await ReloadAsync();

    private async void Refresh_OnClick(object sender, RoutedEventArgs e) => await ReloadAsync();

    private void StatusFilterCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void SearchText_OnTextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void LedgerGrid_OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSummaryText();

    private void LedgerGrid_OnMouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (LedgerGrid.SelectedItems.Count == 1 && LedgerGrid.SelectedItem is ReimbursementBatchRowViewModel)
        {
            BeginInlineEdit();
        }
    }

    private async void MarkReimbursed_OnClick(object sender, RoutedEventArgs e) => await UpdateSelectedStatusAsync(ReimbursementStatus.Reimbursed);

    private async void MarkReconciled_OnClick(object sender, RoutedEventArgs e) => await UpdateSelectedStatusAsync(ReimbursementStatus.Reconciled);

    private void Edit_OnClick(object sender, RoutedEventArgs e) => BeginInlineEdit();

    private void OpenArchiveRoot_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_settings.ReimbursementArchiveRoot);
            Process.Start(new ProcessStartInfo { FileName = _settings.ReimbursementArchiveRoot, UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(this, exception.Message, "无法打开归档目录", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BeginInlineEdit()
    {
        var selected = GetSelectedBatchRows();
        if (selected.Count != 1)
        {
            MessageBox.Show(this, "请选择一张报销单；双击报销单即可直接编辑本单的全部费用。", "编辑报销单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var batch = selected[0];
        if (batch.Entries.Any(static entry => entry.Status is ReimbursementStatus.Reimbursed or ReimbursementStatus.Reconciled) &&
            MessageBox.Show(this, "这张报销单已经进入财务流程，继续编辑会留下修改时间。是否继续？", "编辑历史报销单", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        _editingBatch = batch;
        _inlineEditItems.Clear();
        foreach (var entry in batch.Entries.OrderBy(static entry => entry.Number))
        {
            _inlineEditItems.Add(new ReimbursementBatchEditItem(entry));
        }
        InlineEditorTitle.Text = $"正在编辑 {batch.NumberText} · {batch.ItemCount} 项 · 本单 ¥{batch.AmountText}";
        InlineEditorBorder.Visibility = Visibility.Visible;
        StatusText.Text = "已进入直接编辑模式；修改完成后点击“保存整单修改”。";
    }

    private void CancelInlineEdit_OnClick(object sender, RoutedEventArgs e)
    {
        _editingBatch = null;
        _inlineEditItems.Clear();
        InlineEditorBorder.Visibility = Visibility.Collapsed;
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
                MessageBox.Show(this, error, "内容无效", MessageBoxButton.OK, MessageBoxImage.Warning);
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

            _ledger = updated;
            await _ledgerStore.SaveAsync(_settings.ReimbursementArchiveRoot, _ledger);
            var numberText = _editingBatch.NumberText;
            _editingBatch = null;
            _inlineEditItems.Clear();
            InlineEditorBorder.Visibility = Visibility.Collapsed;
            ApplyFilter();
            StatusText.Text = $"已保存 {numberText} 的整单修改";
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "无法保存直接修改", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Delete_OnClick(object sender, RoutedEventArgs e)
    {
        var batches = GetSelectedBatchRows();
        if (batches.Count == 0)
        {
            MessageBox.Show(this, "请选择要永久删除的报销单。", "永久删除", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var entries = batches.SelectMany(static batch => batch.Entries).ToArray();
        var amount = batches.Sum(static batch => batch.Amount);
        var result = MessageBox.Show(
            this,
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
            InlineEditorBorder.Visibility = Visibility.Collapsed;
            ApplyFilter();
            StatusText.Text = deletionFailures.Count == 0
                ? $"已永久删除 {batches.Count} 张报销单；编号序列保持不变。"
                : $"台账已删除 {batches.Count} 张报销单，但有 {deletionFailures.Count} 个归档文件未能删除。";
            if (deletionFailures.Count > 0)
            {
                MessageBox.Show(
                    this,
                    "报销记录已永久删除，但以下归档文件仍被系统占用或无权删除：\n\n" +
                    string.Join("\n", deletionFailures.Take(6)),
                    "部分归档文件未删除",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(this, exception.Message, "永久删除失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Reprint_OnClick(object sender, RoutedEventArgs e)
    {
        if (ReprintPrinterCombo.SelectedItem is not PrinterQueueInfo printer)
        {
            MessageBox.Show(this, "请先选择报销单打印机。", "重打整单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var batches = GetSelectedBatchRows();
        if (batches.Count == 0)
        {
            MessageBox.Show(this, "请选择至少一张已出具的报销单。", "重打整单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (batches.Any(static batch => batch.Entries.Any(entry => entry.Status == ReimbursementStatus.Draft)))
        {
            MessageBox.Show(this, "草稿还没有正式出具，不能重打；请先在主界面完成报销单出具。", "重打整单", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var successfulIds = new List<Guid>();
            foreach (var batch in batches)
            {
                var issueTimestamp = batch.IssueTimestamp ?? DateTimeOffset.Now;
                var outcome = await _formPrintService.SubmitAsync(
                    printer.Name,
                    batch.Entries,
                    _settings,
                    issueTimestamp);
                if (!outcome.IsSubmittedToQueue) throw new InvalidOperationException(outcome.Message);
                successfulIds.AddRange(batch.Entries.Select(static entry => entry.Id));
            }

            _ledger = _ledger.MarkReprinted(successfulIds, DateTimeOffset.Now);
            await _ledgerStore.SaveAsync(_settings.ReimbursementArchiveRoot, _ledger);
            _settings.LastReimbursementPrinterName = printer.Name;
            await _settingsStore.SaveAsync(_settings);
            ApplyFilter();
            StatusText.Text = $"已重打 {batches.Count} 张报销单（{successfulIds.Count} 项费用）；没有生成新编号。";
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "重打整单失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task ReloadAsync()
    {
        try
        {
            _settings = await _settingsStore.LoadAsync();
            _ledger = await _ledgerStore.LoadAsync(_settings.ReimbursementArchiveRoot);
            var history = await _historyStore.LoadAsync(_settings.ReimbursementArchiveRoot);
            _historyCount = history.Records.Count;

            var printerResult = _printerCatalog.GetPrinters();
            var printers = printerResult.Value ?? Array.Empty<PrinterQueueInfo>();
            ReprintPrinterCombo.ItemsSource = printers;
            ReprintPrinterCombo.SelectedItem = printers.FirstOrDefault(printer =>
                string.Equals(printer.Name, _settings.LastReimbursementPrinterName, StringComparison.OrdinalIgnoreCase))
                ?? printers.FirstOrDefault(static printer => printer.IsDefault)
                ?? printers.FirstOrDefault();

            ApplyFilter();
            UpdateSummaryText();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusText.Text = "台账加载失败";
            MessageBox.Show(this, exception.Message, "无法加载报销管理", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyFilter()
    {
        if (!IsInitialized) return;
        var selectedStatus = StatusFilterCombo.SelectedItem is ReimbursementStatus status ? status : (ReimbursementStatus?)null;
        var query = SearchText?.Text.Trim() ?? string.Empty;
        var batches = CreateBatchRows(_ledger.Entries)
            .Where(batch => selectedStatus is null || batch.Status == selectedStatus)
            .Where(batch => string.IsNullOrWhiteSpace(query) ||
                            batch.NumberText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            batch.BatchIdText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            batch.DateText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            batch.SummaryText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            batch.AmountText.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(static batch => batch.SortNumber)
            .ToArray();
        _rows.Clear();
        foreach (var batch in batches) _rows.Add(batch);
        UpdateSummaryText();
    }

    private async Task UpdateSelectedStatusAsync(ReimbursementStatus nextStatus)
    {
        var batches = GetSelectedBatchRows();
        if (batches.Count == 0)
        {
            MessageBox.Show(this, "请选择至少一张报销单。", "整单状态", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (batches.Any(static batch => batch.Status is null))
        {
            MessageBox.Show(this, "所选报销单内部状态不一致，无法整单更新；请先检查这张报销单的条目。", "整单状态不能跳跃", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var selectedEntries = batches.SelectMany(static batch => batch.Entries).ToArray();
        var invalid = selectedEntries.FirstOrDefault(entry => entry.Status != nextStatus && ReimbursementStatusRules.GetNextStatus(entry.Status) != nextStatus);
        if (invalid is not null)
        {
            MessageBox.Show(
                this,
                $"{batches[0].NumberText} 不能直接变更为“{ReimbursementStatusRules.ToDisplayText(nextStatus)}”。请按“已打印 → 已报销 → 已销账”顺序操作，且整单条目必须处于同一阶段。",
                "整单状态不能跳跃",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            var timestamp = DateTimeOffset.Now;
            foreach (var entry in selectedEntries.Where(entry => entry.Status != nextStatus))
            {
                _ledger = _ledger.UpdateStatus(entry.Id, nextStatus, timestamp);
            }
            await _ledgerStore.SaveAsync(_settings.ReimbursementArchiveRoot, _ledger);
            ApplyFilter();
            var amount = batches.Sum(static batch => batch.Amount);
            StatusText.Text = $"已将 {batches.Count} 张报销单（{selectedEntries.Length} 项）标记为{ReimbursementStatusRules.ToDisplayText(nextStatus)} · 合计 ¥{amount:0.00}";
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "无法更新整单状态", MessageBoxButton.OK, MessageBoxImage.Warning);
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
