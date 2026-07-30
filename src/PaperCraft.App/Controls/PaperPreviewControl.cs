using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PaperCraft.App.Services.Rendering;
using PaperCraft.Core;

namespace PaperCraft.App.Controls;

public sealed class PaperPreviewControl : FrameworkElement
{
    private int _dragSourceIndex = -1;

    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model),
        typeof(PaperPreviewModel),
        typeof(PaperPreviewControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectedSlotIndexProperty = DependencyProperty.Register(
        nameof(SelectedSlotIndex),
        typeof(int),
        typeof(PaperPreviewControl),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EdgeControlMarginProperty = DependencyProperty.Register(
        nameof(EdgeControlMargin),
        typeof(Thickness),
        typeof(PaperPreviewControl),
        new PropertyMetadata(new Thickness(8)));

    public event EventHandler<int>? SlotSelected;

    public event EventHandler<(int Source, int Target)>? SlotSwapRequested;

    public PaperPreviewModel? Model
    {
        get => (PaperPreviewModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public int SelectedSlotIndex
    {
        get => (int)GetValue(SelectedSlotIndexProperty);
        set => SetValue(SelectedSlotIndexProperty, value);
    }

    public Thickness EdgeControlMargin
    {
        get => (Thickness)GetValue(EdgeControlMarginProperty);
        private set => SetValue(EdgeControlMarginProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRectangle(
            new SolidColorBrush(Color.FromRgb(233, 238, 245)),
            null,
            new Rect(RenderSize));

        var outerPadding = GetOuterPadding();
        if (Model is null ||
            RenderSize.Width <= outerPadding * 2 ||
            RenderSize.Height <= outerPadding * 2)
        {
            DrawEmptyState(drawingContext);
            return;
        }

        var paperRect = GetPaperRect(Model.PaperSize);
        UpdateEdgeControlMargin(paperRect);
        drawingContext.DrawRoundedRectangle(
            new SolidColorBrush(Color.FromArgb(40, 15, 23, 42)),
            null,
            new Rect(paperRect.X + 7, paperRect.Y + 9, paperRect.Width, paperRect.Height),
            3,
            3);
        drawingContext.DrawRectangle(Brushes.White, new Pen(new SolidColorBrush(Color.FromRgb(203, 213, 225)), 1), paperRect);

        var scale = paperRect.Width / Model.PaperSize.Width;
        DrawNonPrintableArea(drawingContext, paperRect, scale);
        foreach (var slot in Model.Slots)
        {
            DrawSlot(drawingContext, paperRect, scale, slot);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();

        if (Model is null)
        {
            return;
        }

        var selectedIndex = GetSlotAt(e.GetPosition(this));
        if (selectedIndex < 0)
        {
            return;
        }

        _dragSourceIndex = selectedIndex;
        CaptureMouse();
        SelectedSlotIndex = selectedIndex;
        SlotSelected?.Invoke(this, selectedIndex);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        Focus();
        var selectedIndex = GetSlotAt(e.GetPosition(this));
        if (selectedIndex < 0)
        {
            return;
        }

        SelectedSlotIndex = selectedIndex;
        SlotSelected?.Invoke(this, selectedIndex);
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        if (GetSlotAt(Mouse.GetPosition(this)) < 0)
        {
            e.Handled = true;
            return;
        }

        base.OnContextMenuOpening(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragSourceIndex < 0)
        {
            return;
        }

        var targetIndex = GetSlotAt(e.GetPosition(this));
        var sourceIndex = _dragSourceIndex;
        _dragSourceIndex = -1;
        ReleaseMouseCapture();
        if (targetIndex >= 0 && targetIndex != sourceIndex)
        {
            SlotSwapRequested?.Invoke(this, (sourceIndex, targetIndex));
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragSourceIndex = -1;
    }

    private int GetSlotAt(Point position)
    {
        if (Model is null)
        {
            return -1;
        }

        var paperRect = GetPaperRect(Model.PaperSize);
        if (!paperRect.Contains(position))
        {
            return -1;
        }

        var scale = paperRect.Width / Model.PaperSize.Width;
        var xMm = (position.X - paperRect.X) / scale;
        var yMm = (position.Y - paperRect.Y) / scale;
        return Model.Slots.FirstOrDefault(slot =>
            xMm >= slot.Bounds.X &&
            xMm <= slot.Bounds.Right &&
            yMm >= slot.Bounds.Y &&
            yMm <= slot.Bounds.Bottom)?.Index ?? -1;
    }

    private Rect GetPaperRect(SizeMm paperSize)
    {
        var outerPadding = GetOuterPadding();
        var availableWidth = Math.Max(1, RenderSize.Width - (outerPadding * 2));
        var availableHeight = Math.Max(1, RenderSize.Height - (outerPadding * 2));
        var scale = Math.Min(availableWidth / paperSize.Width, availableHeight / paperSize.Height);
        var width = paperSize.Width * scale;
        var height = paperSize.Height * scale;
        return new Rect(
            (RenderSize.Width - width) / 2,
            (RenderSize.Height - height) / 2,
            width,
            height);
    }

    private double GetOuterPadding() =>
        Math.Clamp(Math.Min(RenderSize.Width, RenderSize.Height) * 0.06, 5, 28);

    private void UpdateEdgeControlMargin(Rect paperRect)
    {
        const double sideControlHalfWidth = 19;
        const double horizontalControlHalfHeight = 18;
        var margin = new Thickness(
            Math.Max(4, (paperRect.Left / 2) - sideControlHalfWidth),
            Math.Max(4, (paperRect.Top / 2) - horizontalControlHalfHeight),
            Math.Max(4, ((RenderSize.Width - paperRect.Right) / 2) - sideControlHalfWidth),
            Math.Max(4, ((RenderSize.Height - paperRect.Bottom) / 2) - horizontalControlHalfHeight));
        if (margin != EdgeControlMargin)
        {
            EdgeControlMargin = margin;
        }
    }

    private void DrawNonPrintableArea(DrawingContext context, Rect paperRect, double scale)
    {
        if (Model?.PrintableArea is not { } printable)
        {
            return;
        }

        var area = ToDeviceRect(paperRect, printable, scale);
        var shade = new SolidColorBrush(Color.FromArgb(Model.FullSheetMode ? (byte)72 : (byte)35, 239, 68, 68));
        context.DrawRectangle(shade, null, new Rect(paperRect.Left, paperRect.Top, paperRect.Width, Math.Max(0, area.Top - paperRect.Top)));
        context.DrawRectangle(shade, null, new Rect(paperRect.Left, area.Bottom, paperRect.Width, Math.Max(0, paperRect.Bottom - area.Bottom)));
        context.DrawRectangle(shade, null, new Rect(paperRect.Left, area.Top, Math.Max(0, area.Left - paperRect.Left), area.Height));
        context.DrawRectangle(shade, null, new Rect(area.Right, area.Top, Math.Max(0, paperRect.Right - area.Right), area.Height));
        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(130, 239, 68, 68)), 1), area);
    }

    private void DrawSlot(
        DrawingContext context,
        Rect paperRect,
        double scale,
        PreviewSlotModel slot)
    {
        var cell = ToDeviceRect(paperRect, slot.Bounds, scale);
        context.PushClip(new RectangleGeometry(cell));
        context.DrawRectangle(new SolidColorBrush(Color.FromRgb(250, 252, 255)), null, cell);

        if (slot.Image is not null)
        {
            DrawImage(context, cell, slot.Image, slot.FitMode, NormalizeRotation(slot.RotationDegrees), scale);
        }
        else
        {
            DrawSlotPlaceholder(context, cell, slot.Label);
        }

        context.Pop();
        var selected = slot.Index == SelectedSlotIndex;
        var border = new Pen(
            new SolidColorBrush(selected ? Color.FromRgb(37, 99, 235) : Color.FromRgb(148, 163, 184)),
            selected ? 2.4 : 0.9);
        context.DrawRectangle(null, border, cell);
    }

    private static void DrawImage(
        DrawingContext context,
        Rect cell,
        BitmapSource image,
        FitMode fitMode,
        int rotation,
        double millimeterScale)
    {
        var previewPixelsPerDip =
            millimeterScale / UnitConversion.MillimetersToDip(1);
        var logicalSlot = new Rect(
            0,
            0,
            cell.Width / previewPixelsPerDip,
            cell.Height / previewPixelsPerDip);
        var placement = ImagePlacementCalculator.Calculate(
            logicalSlot,
            image,
            fitMode,
            rotation);
        var destination = new Rect(
            cell.X + (placement.ImageDestination.X * previewPixelsPerDip),
            cell.Y + (placement.ImageDestination.Y * previewPixelsPerDip),
            placement.ImageDestination.Width * previewPixelsPerDip,
            placement.ImageDestination.Height * previewPixelsPerDip);

        if (placement.RotationDegrees != 0)
        {
            context.PushTransform(new RotateTransform(
                placement.RotationDegrees,
                cell.X + (placement.RotationCenter.X * previewPixelsPerDip),
                cell.Y + (placement.RotationCenter.Y * previewPixelsPerDip)));
        }

        context.DrawImage(image, destination);

        if (placement.RotationDegrees != 0)
        {
            context.Pop();
        }
    }

    private static Rect ToDeviceRect(Rect paperRect, RectMm bounds, double scale) =>
        new(
            paperRect.X + (bounds.X * scale),
            paperRect.Y + (bounds.Y * scale),
            bounds.Width * scale,
            bounds.Height * scale);

    private static int NormalizeRotation(int rotation)
    {
        var normalized = rotation % 360;
        if (normalized < 0)
        {
            normalized += 360;
        }

        return normalized;
    }

    private static void DrawSlotPlaceholder(DrawingContext context, Rect cell, string label)
    {
        var text = new FormattedText(
            label,
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"),
            Math.Clamp(Math.Min(cell.Width, cell.Height) / 8, 10, 22),
            new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            1);
        context.DrawText(text, new Point(
            cell.X + ((cell.Width - text.Width) / 2),
            cell.Y + ((cell.Height - text.Height) / 2)));
    }

    private void DrawEmptyState(DrawingContext context)
    {
        var text = new FormattedText(
            "导入图片或 PDF 开始排版",
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"),
            16,
            new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            1);
        context.DrawText(text, new Point(
            Math.Max(12, (RenderSize.Width - text.Width) / 2),
            Math.Max(12, (RenderSize.Height - text.Height) / 2)));
    }
}
