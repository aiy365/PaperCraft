using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PaperCraft.Core;

namespace PaperCraft.App.Services.Reimbursement;

public sealed record ReimbursementFormCalibration(
    double WidthMillimeters,
    double HeightMillimeters,
    double OffsetXMillimeters,
    double OffsetYMillimeters,
    double Scale,
    IReadOnlyDictionary<string, ReimbursementFieldOffset>? FieldOffsets = null,
    ReimbursementPrintGridCalibration? PrintGrid = null);

public sealed record ReimbursementPrintGridCalibration(
    IReadOnlyList<double> ObservedVerticalLinesMillimeters,
    IReadOnlyList<double> ObservedHorizontalLinesMillimeters);

public sealed record ReimbursementFieldOffset(double OffsetXMillimeters, double OffsetYMillimeters);

public sealed record ReimbursementFormFieldDefinition(
    string Key,
    string Label,
    double XMillimeters,
    double YMillimeters,
    double WidthMillimeters,
    double HeightMillimeters = 6);

public sealed record ReimbursementFormPage(
    string ReimbursementUnit,
    DateOnly IssueDate,
    int AttachmentPageCount,
    IReadOnlyList<ReimbursementEntry> Entries);

public sealed class ReimbursementFormRenderService
{
    public const int MaximumEntriesPerForm = 5;

    public const int CalibrationGuideCount = 6;

    public const string FormNumberFieldKey = "form.number";

    public const string UnitFieldKey = "form.unit";

    public const string YearFieldKey = "form.year";

    public const string MonthFieldKey = "form.month";

    public const string DayFieldKey = "form.day";

    public const string AttachmentPageCountFieldKey = "form.attachment-pages";

    public const string TotalAttachmentCountFieldKey = "total.attachments";

    public const string TotalAmountFieldKey = "total.amount";

    public const string PayableAmountFieldKey = "total.payable";

    public static readonly IReadOnlyList<ReimbursementFormFieldDefinition> CapitalAmountFields =
    [
        new("capital.shiwan", "拾万", 32.5, 94.5, 7),
        new("capital.wan", "万", 43.0, 94.5, 7),
        new("capital.qian", "仟", 53.5, 94.5, 7),
        new("capital.bai", "佰", 64.0, 94.5, 7),
        new("capital.shi", "拾", 74.5, 94.5, 7),
        new("capital.yuan", "元", 85.0, 94.5, 7),
        new("capital.jiao", "角", 95.5, 94.5, 7),
        new("capital.fen", "分", 106.0, 94.5, 7),
    ];

    public static readonly IReadOnlyList<ReimbursementFormFieldDefinition> AllFields =
        BuildAllFields();

    public static string ExpenseContentFieldKey(int rowIndex) =>
        $"row.{rowIndex}.content";

    public static string RowAttachmentCountFieldKey(int rowIndex) =>
        $"row.{rowIndex}.attachments";

    public static string RowAmountFieldKey(int rowIndex) =>
        $"row.{rowIndex}.amount";

    public DrawingVisual Render(
        ReimbursementFormPage formPage,
        ReimbursementFormCalibration calibration)
    {
        ArgumentNullException.ThrowIfNull(formPage);
        ValidateCalibration(calibration);
        var pageWidth = Mm(calibration.WidthMillimeters);
        var pageHeight = Mm(calibration.HeightMillimeters);
        var visual = new DrawingVisual();
        using var context = visual.RenderOpen();
        context.PushClip(new RectangleGeometry(new Rect(0, 0, pageWidth, pageHeight)));
        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, pageWidth, pageHeight));

        DrawTextField(context, calibration, FormNumberFieldKey, CreateFormNumber(formPage), 8, 22.8, 10.5, maxWidthMm: 58);
        DrawTextField(context, calibration, UnitFieldKey, formPage.ReimbursementUnit, 17, 22.8, 10.5, maxWidthMm: 55);
        DrawTextField(context, calibration, YearFieldKey, formPage.IssueDate.Year.ToString(CultureInfo.InvariantCulture), 102, 22.4, 12);
        DrawTextField(context, calibration, MonthFieldKey, formPage.IssueDate.Month.ToString(CultureInfo.InvariantCulture), 116, 22.4, 12);
        DrawTextField(context, calibration, DayFieldKey, formPage.IssueDate.Day.ToString(CultureInfo.InvariantCulture), 129, 22.4, 12);
        DrawTextField(
            context,
            calibration,
            AttachmentPageCountFieldKey,
            formPage.AttachmentPageCount.ToString(CultureInfo.InvariantCulture),
            188,
            23.4,
            10,
            TextAlignment.Center,
            maxWidthMm: 9);

        var totalAmount = decimal.Zero;
        var totalAttachments = 0;
        for (var index = 0; index < Math.Min(MaximumEntriesPerForm, formPage.Entries.Count); index++)
        {
            var entry = formPage.Entries[index];
            var y = 34.9 + (index * 9.8);
            DrawTextField(context, calibration, ExpenseContentFieldKey(index), entry.Summary, 31, y, 11, maxWidthMm: 54);
            DrawTextField(
                context,
                calibration,
                RowAttachmentCountFieldKey(index),
                entry.AttachmentCount.ToString(CultureInfo.InvariantCulture),
                87.3,
                y,
                10.5,
                TextAlignment.Center,
                maxWidthMm: 12);
            DrawTextField(
                context,
                calibration,
                RowAmountFieldKey(index),
                entry.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                102,
                y,
                10.5,
                TextAlignment.Right,
                maxWidthMm: 20);
            totalAmount += entry.Amount;
            totalAttachments += entry.AttachmentCount;
        }

        DrawTextField(
            context,
            calibration,
            TotalAttachmentCountFieldKey,
            totalAttachments.ToString(CultureInfo.InvariantCulture),
            87.3,
            84.4,
            10.5,
            TextAlignment.Center,
            maxWidthMm: 12);
        DrawTextField(
            context,
            calibration,
            TotalAmountFieldKey,
            totalAmount.ToString("0.00", CultureInfo.InvariantCulture),
            102,
            84.4,
            10.5,
            TextAlignment.Right,
            maxWidthMm: 20);
        DrawCapitalAmount(context, calibration, totalAmount);
        DrawTextField(
            context,
            calibration,
            PayableAmountFieldKey,
            totalAmount.ToString("0.00", CultureInfo.InvariantCulture),
            177,
            94.5,
            11,
            TextAlignment.Right,
            maxWidthMm: 20);

        context.Pop();
        return visual;
    }

    private static IReadOnlyList<ReimbursementFormFieldDefinition> BuildAllFields()
    {
        var fields = new List<ReimbursementFormFieldDefinition>
        {
            new(FormNumberFieldKey, "左上角编号", 8, 22.8, 58),
            new(UnitFieldKey, "报销单位", 17, 22.8, 55),
            new(YearFieldKey, "日期·年", 102, 22.4, 12),
            new(MonthFieldKey, "日期·月", 116, 22.4, 10),
            new(DayFieldKey, "日期·日", 129, 22.4, 10),
            new(AttachmentPageCountFieldKey, "附件页数", 188, 23.4, 9),
        };
        for (var index = 0; index < MaximumEntriesPerForm; index++)
        {
            var y = 34.9 + (index * 9.8);
            fields.Add(new ReimbursementFormFieldDefinition(
                ExpenseContentFieldKey(index),
                $"第 {index + 1} 行·费用内容",
                31,
                y,
                54));
            fields.Add(new ReimbursementFormFieldDefinition(
                RowAttachmentCountFieldKey(index),
                $"第 {index + 1} 行·张数",
                87.3,
                y,
                12));
            fields.Add(new ReimbursementFormFieldDefinition(
                RowAmountFieldKey(index),
                $"第 {index + 1} 行·金额",
                102,
                y,
                20));
        }

        fields.Add(new ReimbursementFormFieldDefinition(
            TotalAttachmentCountFieldKey,
            "张数合计",
            87.3,
            84.4,
            12));
        fields.Add(new ReimbursementFormFieldDefinition(
            TotalAmountFieldKey,
            "金额合计",
            102,
            84.4,
            20));
        fields.AddRange(CapitalAmountFields);
        fields.Add(new ReimbursementFormFieldDefinition(
            PayableAmountFieldKey,
            "应付款金额",
            177,
            94.5,
            20));
        return fields;
    }

    public DrawingVisual RenderCalibrationGridPage(
        ReimbursementFormCalibration calibration,
        bool applyPrintGridCorrection = false)
    {
        ValidateCalibration(calibration);
        var pageWidth = Mm(calibration.WidthMillimeters);
        var pageHeight = Mm(calibration.HeightMillimeters);
        var visual = new DrawingVisual();
        using var context = visual.RenderOpen();
        context.PushClip(new RectangleGeometry(new Rect(0, 0, pageWidth, pageHeight)));
        context.DrawRectangle(Brushes.White, null, new Rect(0, 0, pageWidth, pageHeight));
        var vertical = CreateVerticalGuidePositions(calibration.WidthMillimeters);
        var horizontal = CreateHorizontalGuidePositions(calibration.HeightMillimeters);
        var drawVertical = applyPrintGridCorrection &&
                           IsValidPrintGrid(
                               calibration.PrintGrid,
                               calibration.WidthMillimeters,
                               calibration.HeightMillimeters)
            ? vertical.Select(position => MapTargetCoordinate(
                    position,
                    vertical,
                    calibration.PrintGrid!.ObservedVerticalLinesMillimeters))
                .ToArray()
            : vertical;
        var drawHorizontal = applyPrintGridCorrection &&
                             IsValidPrintGrid(
                                 calibration.PrintGrid,
                                 calibration.WidthMillimeters,
                                 calibration.HeightMillimeters)
            ? horizontal.Select(position => MapTargetCoordinate(
                    position,
                    horizontal,
                    calibration.PrintGrid!.ObservedHorizontalLinesMillimeters))
                .ToArray()
            : horizontal;
        var linePen = new Pen(Brushes.DodgerBlue, 0.8);
        for (var index = 0; index < vertical.Count; index++)
        {
            var x = Mm(drawVertical[index]);
            context.DrawLine(linePen, new Point(x, Mm(5)), new Point(x, pageHeight - Mm(5)));
            DrawText(context, (index + 1).ToString(CultureInfo.InvariantCulture), drawVertical[index] + 1.5, 5.8, 9, maxWidthMm: 8);
            DrawText(context, (index + 1).ToString(CultureInfo.InvariantCulture), drawVertical[index] + 1.5, calibration.HeightMillimeters - 10, 9, maxWidthMm: 8);
        }

        for (var index = 0; index < horizontal.Count; index++)
        {
            var y = Mm(drawHorizontal[index]);
            context.DrawLine(linePen, new Point(Mm(5), y), new Point(pageWidth - Mm(5), y));
            var label = ((char)('A' + index)).ToString(CultureInfo.InvariantCulture);
            DrawText(context, label, 5.8, drawHorizontal[index] + 1.5, 9, maxWidthMm: 8);
            DrawText(context, label, calibration.WidthMillimeters - 10, drawHorizontal[index] + 1.5, 9, maxWidthMm: 8);
        }

        DrawText(
            context,
            applyPrintGridCorrection ? "纸匠校正复核格：竖线 1–6 / 横线 A–F" : "纸匠原始测量格：竖线 1–6 / 横线 A–F",
            8,
            1.5,
            8.5,
            maxWidthMm: 100);
        context.Pop();
        return visual;
    }

    public static IReadOnlyList<double> CreateVerticalGuidePositions(double pageWidthMillimeters) =>
        CreateGuidePositions(pageWidthMillimeters);

    public static IReadOnlyList<double> CreateHorizontalGuidePositions(double pageHeightMillimeters) =>
        CreateGuidePositions(pageHeightMillimeters);

    public static bool IsValidPrintGrid(
        ReimbursementPrintGridCalibration? grid,
        double pageWidthMillimeters,
        double pageHeightMillimeters) =>
        grid is not null &&
        IsValidGuidePositions(grid.ObservedVerticalLinesMillimeters, pageWidthMillimeters) &&
        IsValidGuidePositions(grid.ObservedHorizontalLinesMillimeters, pageHeightMillimeters);

    public static double MapTargetCoordinate(
        double targetMillimeters,
        IReadOnlyList<double> requestedGuidePositionsMillimeters,
        IReadOnlyList<double> observedGuidePositionsMillimeters)
    {
        ArgumentNullException.ThrowIfNull(requestedGuidePositionsMillimeters);
        ArgumentNullException.ThrowIfNull(observedGuidePositionsMillimeters);
        if (requestedGuidePositionsMillimeters.Count != observedGuidePositionsMillimeters.Count ||
            requestedGuidePositionsMillimeters.Count < 2 ||
            !IsStrictlyIncreasing(requestedGuidePositionsMillimeters) ||
            !IsStrictlyIncreasing(observedGuidePositionsMillimeters) ||
            !double.IsFinite(targetMillimeters))
        {
            throw new ArgumentException("打印校准格线必须数量一致并按坐标递增。", nameof(observedGuidePositionsMillimeters));
        }

        var last = observedGuidePositionsMillimeters.Count - 1;
        var segment = targetMillimeters <= observedGuidePositionsMillimeters[0]
            ? 0
            : targetMillimeters >= observedGuidePositionsMillimeters[last]
                ? last - 1
                : FindSegment(observedGuidePositionsMillimeters, targetMillimeters);
        var observedStart = observedGuidePositionsMillimeters[segment];
        var observedEnd = observedGuidePositionsMillimeters[segment + 1];
        var ratio = (targetMillimeters - observedStart) / (observedEnd - observedStart);
        var requestedStart = requestedGuidePositionsMillimeters[segment];
        var requestedEnd = requestedGuidePositionsMillimeters[segment + 1];
        return requestedStart + (ratio * (requestedEnd - requestedStart));
    }

    private static IReadOnlyList<double> CreateGuidePositions(double lengthMillimeters)
    {
        if (!double.IsFinite(lengthMillimeters) || lengthMillimeters <= 20)
        {
            throw new ArgumentOutOfRangeException(nameof(lengthMillimeters));
        }

        const double edge = 10;
        var step = (lengthMillimeters - (edge * 2)) / (CalibrationGuideCount - 1);
        return Enumerable.Range(0, CalibrationGuideCount)
            .Select(index => edge + (index * step))
            .ToArray();
    }

    private static void ValidateCalibration(ReimbursementFormCalibration calibration)
    {
        if (!double.IsFinite(calibration.WidthMillimeters) ||
            calibration.WidthMillimeters <= 0 ||
            !double.IsFinite(calibration.HeightMillimeters) ||
            calibration.HeightMillimeters <= 0 ||
            !double.IsFinite(calibration.OffsetXMillimeters) ||
            !double.IsFinite(calibration.OffsetYMillimeters) ||
            !double.IsFinite(calibration.Scale) ||
            calibration.Scale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(calibration));
        }
    }

    private static void DrawText(
        DrawingContext context,
        string text,
        double xMm,
        double yMm,
        double fontSizePt,
        TextAlignment alignment = TextAlignment.Left,
        double maxWidthMm = 30)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.GetCultureInfo("zh-CN"),
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("SimSun"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            fontSizePt * 96 / 72,
            Brushes.Black,
            1.0)
        {
            MaxTextWidth = Mm(maxWidthMm),
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = alignment,
        };
        context.DrawText(formatted, new Point(Mm(xMm), Mm(yMm)));
    }

    private static void DrawTextField(
        DrawingContext context,
        ReimbursementFormCalibration calibration,
        string fieldKey,
        string text,
        double xMm,
        double yMm,
        double fontSizePt,
        TextAlignment alignment = TextAlignment.Left,
        double maxWidthMm = 30)
    {
        var (x, y) = ResolveFieldPosition(calibration, fieldKey, xMm, yMm);
        DrawText(
            context,
            text,
            x,
            y,
            fontSizePt * calibration.Scale,
            alignment,
            maxWidthMm * calibration.Scale);
    }

    private static void DrawCapitalAmount(
        DrawingContext context,
        ReimbursementFormCalibration calibration,
        decimal amount)
    {
        var digits = FormatCapitalAmountDigits(amount);
        for (var index = 0; index < CapitalAmountFields.Count; index++)
        {
            var field = CapitalAmountFields[index];
            var text = digits[index];
            if (text.Length == 0)
            {
                continue;
            }

            DrawTextField(
                context,
                calibration,
                field.Key,
                text,
                field.XMillimeters,
                field.YMillimeters,
                11,
                TextAlignment.Center,
                maxWidthMm: 7);
        }
    }

    public static IReadOnlyList<string> FormatCapitalAmountDigits(decimal amount)
    {
        var rounded = decimal.Round(Math.Abs(amount), 2, MidpointRounding.AwayFromZero);
        var capped = Math.Min(999_999.99m, rounded);
        var integer = (int)decimal.Truncate(capped);
        var cents = (int)((capped - integer) * 100);
        var values = new[]
        {
            integer / 100_000 % 10,
            integer / 10_000 % 10,
            integer / 1_000 % 10,
            integer / 100 % 10,
            integer / 10 % 10,
            integer % 10,
            cents / 10,
            cents % 10,
        };
        var result = new string[CapitalAmountFields.Count];
        const int integerFieldCount = 6;
        var firstIntegerIndex = Array.FindIndex(values, 0, integerFieldCount, static digit => digit > 0);
        for (var index = 0; index < integerFieldCount; index++)
        {
            result[index] = firstIntegerIndex < 0 || index < firstIntegerIndex
                ? "ⓧ"
                : ChineseDigit(values[index]);
        }

        result[6] = ChineseDigit(values[6]);
        result[7] = ChineseDigit(values[7]);
        return result;
    }

    private static string CreateFormNumber(ReimbursementFormPage formPage)
    {
        if (formPage.Entries.Count == 0)
        {
            return "n0000";
        }

        return string.Join(
            " ",
            formPage.Entries
                .OrderBy(static entry => entry.Number)
                .Select(static entry => $"n{entry.Number:D4}"));
    }

    private static string ChineseDigit(int digit) =>
        digit switch
        {
            0 => "零",
            1 => "壹",
            2 => "贰",
            3 => "叁",
            4 => "肆",
            5 => "伍",
            6 => "陆",
            7 => "柒",
            8 => "捌",
            9 => "玖",
            _ => string.Empty,
        };

    private static (double X, double Y) ApplyFieldOffset(
        ReimbursementFormCalibration calibration,
        string fieldKey,
        double xMm,
        double yMm)
    {
        if (calibration.FieldOffsets is not null &&
            calibration.FieldOffsets.TryGetValue(fieldKey, out var offset))
        {
            return (
                xMm + offset.OffsetXMillimeters,
                yMm + offset.OffsetYMillimeters);
        }

        return (xMm, yMm);
    }

    private static (double X, double Y) ResolveFieldPosition(
        ReimbursementFormCalibration calibration,
        string fieldKey,
        double xMm,
        double yMm)
    {
        var (localX, localY) = ApplyFieldOffset(calibration, fieldKey, xMm, yMm);
        var targetX = calibration.OffsetXMillimeters + (localX * calibration.Scale);
        var targetY = calibration.OffsetYMillimeters + (localY * calibration.Scale);
        if (!IsValidPrintGrid(
                calibration.PrintGrid,
                calibration.WidthMillimeters,
                calibration.HeightMillimeters))
        {
            return (targetX, targetY);
        }

        var requestedVertical = CreateVerticalGuidePositions(calibration.WidthMillimeters);
        var requestedHorizontal = CreateHorizontalGuidePositions(calibration.HeightMillimeters);
        return (
            MapTargetCoordinate(
                targetX,
                requestedVertical,
                calibration.PrintGrid!.ObservedVerticalLinesMillimeters),
            MapTargetCoordinate(
                targetY,
                requestedHorizontal,
                calibration.PrintGrid.ObservedHorizontalLinesMillimeters));
    }

    private static bool IsValidGuidePositions(
        IReadOnlyList<double>? positions,
        double pageLengthMillimeters) =>
        positions is not null &&
        positions.Count == CalibrationGuideCount &&
        positions.All(position =>
            double.IsFinite(position) &&
            position >= 0 &&
            position <= pageLengthMillimeters) &&
        IsStrictlyIncreasing(positions);

    private static bool IsStrictlyIncreasing(IReadOnlyList<double> positions)
    {
        for (var index = 1; index < positions.Count; index++)
        {
            if (positions[index] - positions[index - 1] < 0.5)
            {
                return false;
            }
        }

        return true;
    }

    private static int FindSegment(IReadOnlyList<double> positions, double value)
    {
        for (var index = 0; index < positions.Count - 1; index++)
        {
            if (value <= positions[index + 1])
            {
                return index;
            }
        }

        return positions.Count - 2;
    }

    private static double Mm(double value) => UnitConversion.MillimetersToDip(value);
}
