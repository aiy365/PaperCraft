using System.Globalization;
using System.Printing;
using System.Windows.Data;
using PaperCraft.Core;

namespace PaperCraft.App.Infrastructure;

public sealed class DisplayTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            PaperKind.A4 => "A4",
            PaperKind.A5 => "A5",
            PaperKind.Custom => "自定义",
            PaperCraft.Core.PageOrientation.Portrait => "纵向",
            PaperCraft.Core.PageOrientation.Landscape => "横向",
            FitMode.Contain => "完整等比显示（不裁切）",
            FitMode.Cover => "等比填满槽位（会裁切）",
            FitMode.ActualSize => "按图片原始 DPI 尺寸",
            Duplexing.OneSided => "单面",
            Duplexing.TwoSidedLongEdge => "双面 · 长边翻转（像书本）",
            Duplexing.TwoSidedShortEdge => "双面 · 短边翻转（像台历）",
            ReimbursementStatus status => ReimbursementStatusRules.ToDisplayText(status),
            null => string.Empty,
            _ => value.ToString() ?? string.Empty,
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
