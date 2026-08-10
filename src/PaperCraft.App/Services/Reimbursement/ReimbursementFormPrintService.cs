using System.Windows;
using PaperCraft.App.Services.Printing;
using PaperCraft.App.Services.Settings;
using PaperCraft.Core;

namespace PaperCraft.App.Services.Reimbursement;

public sealed record ReimbursementFormPrintOutcome(
    bool IsSubmittedToQueue,
    string Message);

public sealed class ReimbursementFormPrintService
{
    private readonly WpfPrintTicketService _ticketService;
    private readonly WpfPrintJobService _jobService;
    private readonly ReimbursementFormRenderService _renderer;

    public ReimbursementFormPrintService()
        : this(
            new WpfPrintTicketService(),
            new WpfPrintJobService(),
            new ReimbursementFormRenderService())
    {
    }

    public ReimbursementFormPrintService(
        WpfPrintTicketService ticketService,
        WpfPrintJobService jobService,
        ReimbursementFormRenderService renderer)
    {
        _ticketService = ticketService ?? throw new ArgumentNullException(nameof(ticketService));
        _jobService = jobService ?? throw new ArgumentNullException(nameof(jobService));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
    }

    public async Task<ReimbursementFormPrintOutcome> SubmitAsync(
        string printerName,
        IReadOnlyList<ReimbursementEntry> entries,
        ApplicationSettings settings,
        DateTimeOffset issueTimestamp,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(settings);
        if (entries.Count == 0)
        {
            return new ReimbursementFormPrintOutcome(false, "没有可打印的报销记录。");
        }

        var pages = CreatePages(entries, settings.ReimbursementUnit, issueTimestamp);
        return await SubmitPagesAsync(
            printerName,
            pages,
            settings,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ReimbursementFormPrintOutcome> SubmitGroupsAsync(
        string printerName,
        IReadOnlyList<IReadOnlyList<ReimbursementEntry>> entryGroups,
        ApplicationSettings settings,
        DateTimeOffset issueTimestamp,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(entryGroups);
        ArgumentNullException.ThrowIfNull(settings);
        if (entryGroups.Count == 0 || entryGroups.Any(static group => group.Count == 0))
        {
            return new ReimbursementFormPrintOutcome(false, "拆分后的每张报销单都必须至少包含一项费用。");
        }

        if (entryGroups.Any(static group => group.Count > ReimbursementFormRenderService.MaximumEntriesPerForm))
        {
            return new ReimbursementFormPrintOutcome(false, "每张报销单最多只能包含 5 项费用。");
        }

        var issueDate = DateOnly.FromDateTime(issueTimestamp.LocalDateTime);
        var pages = entryGroups
            .Select(group => new ReimbursementFormPage(
                settings.ReimbursementUnit,
                issueDate,
                group.Sum(static entry => entry.AttachmentCount),
                group))
            .ToArray();
        return await SubmitPagesAsync(
            printerName,
            pages,
            settings,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<ReimbursementFormPrintOutcome> SubmitPagesAsync(
        string printerName,
        IReadOnlyList<ReimbursementFormPage> pages,
        ApplicationSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(settings);

        var calibration = BuildCalibration(settings);
        var ticketResult = _ticketService.Build(
            printerName,
            new PrintTicketRequest { Copies = 1 });
        if (!ticketResult.IsReady || ticketResult.Ticket is null)
        {
            return new ReimbursementFormPrintOutcome(
                false,
                ticketResult.Error ?? "报销单打印机驱动拒绝了当前套打设置。");
        }

        var pageSize = new Size(
            UnitConversion.MillimetersToDip(calibration.WidthMillimeters),
            UnitConversion.MillimetersToDip(calibration.HeightMillimeters));
        var paginator = new CallbackDocumentPaginator(
            pages.Count,
            pageSize,
            new Rect(pageSize),
            context =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return _renderer.Render(pages[context.PageIndex], calibration);
            });
        var result = await _jobService
            .SubmitAsync(printerName, ticketResult.Ticket, paginator, cancellationToken)
            .ConfigureAwait(false);
        return new ReimbursementFormPrintOutcome(result.IsSubmittedToQueue, result.Message);
    }

    public static ReimbursementFormCalibration BuildCalibration(ApplicationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ReimbursementPrintGridCalibration? grid = new(
            settings.ReimbursementFormObservedVerticalGuidePositionsMm,
            settings.ReimbursementFormObservedHorizontalGuidePositionsMm);
        if (!ReimbursementFormRenderService.IsValidPrintGrid(
                grid,
                settings.ReimbursementFormWidthMm,
                settings.ReimbursementFormHeightMm))
        {
            grid = null;
        }

        return new ReimbursementFormCalibration(
            settings.ReimbursementFormWidthMm,
            settings.ReimbursementFormHeightMm,
            settings.ReimbursementFormOffsetXmm,
            settings.ReimbursementFormOffsetYmm,
            settings.ReimbursementFormScale,
            settings.ReimbursementFormFieldOffsets
                .Where(static offset => !string.IsNullOrWhiteSpace(offset.FieldKey))
                .ToDictionary(
                    static offset => offset.FieldKey,
                    static offset => new ReimbursementFieldOffset(
                        offset.OffsetXmm,
                        offset.OffsetYmm)),
            grid);
    }

    public static IReadOnlyList<ReimbursementFormPage> CreatePages(
        IReadOnlyList<ReimbursementEntry> entries,
        string reimbursementUnit,
        DateTimeOffset issueTimestamp)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var issueDate = DateOnly.FromDateTime(issueTimestamp.LocalDateTime);
        return entries
            .Chunk(ReimbursementFormRenderService.MaximumEntriesPerForm)
            .Select(chunk => new ReimbursementFormPage(
                reimbursementUnit,
                issueDate,
                chunk.Sum(static entry => entry.AttachmentCount),
                chunk))
            .ToArray();
    }
}
