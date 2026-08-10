using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using PaperCraft.App.ViewModels;
using PaperCraft.Core;

namespace PaperCraft.App.Views;

public partial class SplitReimbursementWindow : Window
{
    private readonly IReadOnlyList<ReimbursementEntry> _entries;
    private readonly ObservableCollection<ReimbursementSplitItemViewModel> _items = [];
    private readonly ObservableCollection<int> _targetOptions = [];
    private int _formCount = 2;
    private bool _isReady;

    public SplitReimbursementWindow(ReimbursementBatchRowViewModel batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        _entries = batch.Entries.OrderBy(static entry => entry.Number).ToArray();
        if (_entries.Count < 2)
        {
            throw new InvalidOperationException("一项费用无法继续拆分。");
        }

        InitializeComponent();
        ItemsGrid.ItemsSource = _items;
        SourceBatchText.Text = $"{batch.NumberText} · {_entries.Count} 项 · 合计 ¥{batch.Amount:0.00}";
        Count2Button.IsEnabled = _entries.Count >= 2;
        Count3Button.IsEnabled = _entries.Count >= 3;
        Count4Button.IsEnabled = _entries.Count >= 4;
        Count5Button.IsEnabled = _entries.Count >= 5;
        _isReady = true;
        Count2Button.IsChecked = true;
        SetFormCount(2);
    }

    public IReadOnlyList<IReadOnlyList<ReimbursementEntry>> Groups { get; private set; } = [];

    private void CountButton_OnChecked(object sender, RoutedEventArgs e)
    {
        if (!_isReady || sender is not RadioButton { Tag: string text } || !int.TryParse(text, out var count))
        {
            return;
        }

        SetFormCount(count);
    }

    private void SetFormCount(int formCount)
    {
        _formCount = formCount;
        _targetOptions.Clear();
        foreach (var target in Enumerable.Range(1, formCount))
        {
            _targetOptions.Add(target);
        }

        var assignments = ReimbursementSplitPlanner.AssignEvenly(_entries, formCount);
        _items.Clear();
        foreach (var entry in _entries)
        {
            var item = new ReimbursementSplitItemViewModel(entry, _targetOptions, assignments[entry.Id]);
            item.PropertyChanged += Item_OnPropertyChanged;
            _items.Add(item);
        }

        ConfirmButton.Content = $"拆分并打印 {formCount} 张";
        RebuildSummaries();
    }

    private void Item_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReimbursementSplitItemViewModel.TargetFormNumber))
        {
            RebuildSummaries();
        }
    }

    private void RebuildSummaries()
    {
        SummariesControl.ItemsSource = Enumerable.Range(1, _formCount)
            .Select(target =>
            {
                var entries = _items
                    .Where(item => item.TargetFormNumber == target)
                    .Select(static item => item.Entry)
                    .ToArray();
                return new ReimbursementSplitSummaryViewModel(
                    target,
                    entries.Length,
                    entries.Sum(static entry => entry.AttachmentCount),
                    entries.Sum(static entry => entry.Amount));
            })
            .ToArray();
    }

    private void Confirm_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var assignments = _items.ToDictionary(static item => item.Entry.Id, static item => item.TargetFormNumber);
            Groups = ReimbursementSplitPlanner.CreateGroups(_entries, assignments, _formCount);
            DialogResult = true;
        }
        catch (InvalidOperationException exception)
        {
            MessageBox.Show(this, exception.Message, "无法拆分", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
