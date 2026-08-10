using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using PaperCraft.Core;

namespace PaperCraft.App.ViewModels;

public static class ReimbursementSplitPlanner
{
    public static IReadOnlyDictionary<Guid, int> AssignEvenly(
        IReadOnlyList<ReimbursementEntry> entries,
        int formCount)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ValidateFormCount(entries.Count, formCount);
        return entries
            .Select((entry, index) => new
            {
                entry.Id,
                Target = (index * formCount / entries.Count) + 1,
            })
            .ToDictionary(static item => item.Id, static item => item.Target);
    }

    public static IReadOnlyList<IReadOnlyList<ReimbursementEntry>> CreateGroups(
        IReadOnlyList<ReimbursementEntry> entries,
        IReadOnlyDictionary<Guid, int> assignments,
        int formCount)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(assignments);
        ValidateFormCount(entries.Count, formCount);
        if (assignments.Count != entries.Count || entries.Any(entry => !assignments.ContainsKey(entry.Id)))
        {
            throw new InvalidOperationException("每项费用都必须指定一张新的报销单。");
        }

        var groups = Enumerable.Range(1, formCount)
            .Select(target => (IReadOnlyList<ReimbursementEntry>)entries
                .Where(entry => assignments[entry.Id] == target)
                .OrderBy(static entry => entry.Number)
                .ToArray())
            .ToArray();
        if (groups.Any(static group => group.Count == 0))
        {
            throw new InvalidOperationException("拆分后的每张报销单都必须至少包含一项费用。");
        }

        if (assignments.Values.Any(target => target < 1 || target > formCount))
        {
            throw new InvalidOperationException("费用项目的报销单归属超出可选范围。");
        }

        return groups;
    }

    private static void ValidateFormCount(int entryCount, int formCount)
    {
        if (entryCount < 2)
        {
            throw new InvalidOperationException("一项费用无法继续拆分。");
        }

        if (formCount < 2 || formCount > Math.Min(5, entryCount))
        {
            throw new ArgumentOutOfRangeException(nameof(formCount), "拆分数量必须为 2–5 张，且不能多于费用项数。");
        }
    }
}

public sealed class ReimbursementSplitItemViewModel : INotifyPropertyChanged
{
    private int _targetFormNumber;

    public ReimbursementSplitItemViewModel(
        ReimbursementEntry entry,
        ObservableCollection<int> targetOptions,
        int targetFormNumber)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        TargetOptions = targetOptions ?? throw new ArgumentNullException(nameof(targetOptions));
        _targetFormNumber = targetFormNumber;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ReimbursementEntry Entry { get; }

    public ObservableCollection<int> TargetOptions { get; }

    public string NumberText => $"n{Entry.Number:D4}";

    public string DateText => ReimbursementBatchRowViewModel.ResolveDateText(Entry);

    public string Summary => Entry.Summary;

    public string AmountText => Entry.Amount.ToString("0.00", CultureInfo.InvariantCulture);

    public int TargetFormNumber
    {
        get => _targetFormNumber;
        set
        {
            if (_targetFormNumber == value)
            {
                return;
            }

            _targetFormNumber = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TargetFormNumber)));
        }
    }
}

public sealed record ReimbursementSplitSummaryViewModel(
    int FormNumber,
    int ItemCount,
    int AttachmentCount,
    decimal Amount)
{
    public string Title => $"报销单 {FormNumber}";

    public string Detail => $"{ItemCount} 项 · {AttachmentCount} 张凭证";

    public string AmountText => $"¥{Amount:0.00}";
}
