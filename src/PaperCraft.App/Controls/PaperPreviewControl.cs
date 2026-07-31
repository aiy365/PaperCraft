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
    private GridAxis? _gridResizeAxis;
    private int _gridResizeBoundaryIndex = -1;
    private Point _gridResizeStart;
    private double _gridResizeMillimeterScale;
    private int _cropDragSlotIndex = -1;
    private CropEdge? _cropDragEdge;
    private ImageCrop _cropDragBaseline;
    private CropEdge? _hoveredCropEdge;
    private GridAxis? _hoveredGridAxis;
    private int _hoveredGridBoundaryIndex = -1;
    private int _magnifierSlotIndex = -1;
    private Point _magnifierPosition;
    private Guid? _detailImageAssetId;
    private Guid? _requestedDetailAssetId;
    private BitmapSource? _detailImage;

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

    public event EventHandler<Guid>? DetailImageRequested;

    public event EventHandler<(GridAxis Axis, int BoundaryIndex)>? GridResizeStarted;

    public event EventHandler<double>? GridResizeDeltaChanged;

    public event EventHandler? GridResizeCompleted;

    public event EventHandler<GridAxis>? GridResizeResetRequested;

    public event EventHandler<int>? SlotCropStarted;

    public event EventHandler<ImageCrop>? SlotCropChanged;

    public event EventHandler? SlotCropCompleted;

    public event EventHandler<int>? SlotCropResetRequested;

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

    public void SetDetailImage(Guid assetId, BitmapSource image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _detailImageAssetId = assetId;
        _requestedDetailAssetId = assetId;
        _detailImage = image;
        InvalidateVisual();
    }

    public void ClearDetailImage()
    {
        _detailImageAssetId = null;
        _requestedDetailAssetId = null;
        _detailImage = null;
        HideMagnifier();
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

        if (IsHitTestVisible)
        {
            DrawGridDividers(drawingContext, paperRect, scale);
            DrawCropOverlay(drawingContext, paperRect, scale);
        }

        DrawMagnifier(drawingContext, paperRect, scale);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();

        if (Model is null)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (TryGetGridDividerAt(
                position,
                out var axis,
                out var boundaryIndex))
        {
            if (e.ClickCount >= 2)
            {
                HideMagnifier();
                ClearHoveredGridDivider();
                GridResizeResetRequested?.Invoke(this, axis);
                e.Handled = true;
                return;
            }

            var paperRect = GetPaperRect(Model.PaperSize);
            _gridResizeAxis = axis;
            _gridResizeBoundaryIndex = boundaryIndex;
            _gridResizeStart = position;
            _gridResizeMillimeterScale = paperRect.Width / Model.PaperSize.Width;
            HideMagnifier();
            CaptureMouse();
            Cursor = axis == GridAxis.Columns
                ? Cursors.SizeWE
                : Cursors.SizeNS;
            GridResizeStarted?.Invoke(this, (axis, boundaryIndex));
            e.Handled = true;
            return;
        }

        if (TryGetCropEdgeAt(position, out var cropSlot, out var cropEdge))
        {
            if (e.ClickCount >= 2)
            {
                SelectedSlotIndex = cropSlot.Index;
                SlotSelected?.Invoke(this, cropSlot.Index);
                HideMagnifier();
                SlotCropResetRequested?.Invoke(this, cropSlot.Index);
                e.Handled = true;
                return;
            }

            _cropDragSlotIndex = cropSlot.Index;
            _cropDragEdge = cropEdge;
            _cropDragBaseline = cropSlot.Crop;
            HideMagnifier();
            CaptureMouse();
            Cursor = GetCropCursor(cropEdge);
            SlotCropStarted?.Invoke(this, cropSlot.Index);
            e.Handled = true;
            return;
        }

        var selectedIndex = GetSlotAt(position);
        if (selectedIndex < 0)
        {
            return;
        }

        _dragSourceIndex = selectedIndex;
        HideMagnifier();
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
        if (_gridResizeAxis is not null)
        {
            EndGridResize();
            e.Handled = true;
            return;
        }

        if (_cropDragEdge is not null)
        {
            EndCropDrag();
            e.Handled = true;
            return;
        }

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
        EndGridResize(releaseCapture: false);
        EndCropDrag(releaseCapture: false);
        _dragSourceIndex = -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        if (_gridResizeAxis is { } resizeAxis)
        {
            var deltaPixels = resizeAxis == GridAxis.Columns
                ? position.X - _gridResizeStart.X
                : position.Y - _gridResizeStart.Y;
            if (_gridResizeMillimeterScale > 0)
            {
                GridResizeDeltaChanged?.Invoke(
                    this,
                    deltaPixels / _gridResizeMillimeterScale);
            }

            Cursor = resizeAxis == GridAxis.Columns
                ? Cursors.SizeWE
                : Cursors.SizeNS;
            HideMagnifier();
            return;
        }

        if (_cropDragEdge is { } cropEdge &&
            GetSlotModel(_cropDragSlotIndex) is { } cropSlot)
        {
            var cell = GetSlotDeviceRect(cropSlot);
            var cropFrame = GetCropFrame(cell);
            var value = cropEdge switch
            {
                CropEdge.Left => (position.X - cropFrame.Left) / cropFrame.Width,
                CropEdge.Top => (position.Y - cropFrame.Top) / cropFrame.Height,
                CropEdge.Right => (cropFrame.Right - position.X) / cropFrame.Width,
                CropEdge.Bottom => (cropFrame.Bottom - position.Y) / cropFrame.Height,
                _ => throw new ArgumentOutOfRangeException(nameof(cropEdge)),
            };
            var crop = ImagePlacementCalculator.SetDisplayedCropEdge(
                _cropDragBaseline,
                cropEdge,
                value,
                NormalizeRotation(cropSlot.RotationDegrees));
            SlotCropChanged?.Invoke(this, crop);
            Cursor = GetCropCursor(cropEdge);
            HideMagnifier();
            return;
        }

        if (_dragSourceIndex >= 0 || e.LeftButton == MouseButtonState.Pressed)
        {
            HideMagnifier();
            return;
        }

        if (TryGetGridDividerAt(position, out var axis, out var boundaryIndex))
        {
            SetHoveredGridDivider(axis, boundaryIndex);
            _hoveredCropEdge = null;
            Cursor = axis == GridAxis.Columns
                ? Cursors.SizeWE
                : Cursors.SizeNS;
            HideMagnifier();
            return;
        }

        if (TryGetCropEdgeAt(position, out _, out var hoveredCropEdge))
        {
            ClearHoveredGridDivider();
            if (_hoveredCropEdge != hoveredCropEdge)
            {
                _hoveredCropEdge = hoveredCropEdge;
                InvalidateVisual();
            }

            Cursor = GetCropCursor(hoveredCropEdge);
            HideMagnifier();
            return;
        }

        ClearHoveredGridDivider();
        if (_hoveredCropEdge is not null)
        {
            _hoveredCropEdge = null;
            InvalidateVisual();
        }

        Cursor = Cursors.Arrow;
        var slot = GetSlotModelAt(position);
        if (slot?.AssetId is not { } assetId || slot.Image is null)
        {
            HideMagnifier();
            return;
        }

        _magnifierSlotIndex = slot.Index;
        _magnifierPosition = position;
        if (_detailImageAssetId != assetId || _detailImage is null)
        {
            if (_requestedDetailAssetId != assetId)
            {
                _requestedDetailAssetId = assetId;
                DetailImageRequested?.Invoke(this, assetId);
            }
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        HideMagnifier();
    }

    private int GetSlotAt(Point position)
        => GetSlotModelAt(position)?.Index ?? -1;

    private PreviewSlotModel? GetSlotModelAt(Point position)
    {
        if (Model is null)
        {
            return null;
        }

        var paperRect = GetPaperRect(Model.PaperSize);
        if (!paperRect.Contains(position))
        {
            return null;
        }

        var scale = paperRect.Width / Model.PaperSize.Width;
        var xMm = (position.X - paperRect.X) / scale;
        var yMm = (position.Y - paperRect.Y) / scale;
        return Model.Slots.FirstOrDefault(slot =>
            xMm >= slot.Bounds.X &&
            xMm <= slot.Bounds.Right &&
            yMm >= slot.Bounds.Y &&
            yMm <= slot.Bounds.Bottom);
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
            DrawImage(
                context,
                cell,
                slot.Image,
                slot.FitMode,
                NormalizeRotation(slot.RotationDegrees),
                scale,
                slot.Crop);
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

    private void DrawMagnifier(
        DrawingContext context,
        Rect paperRect,
        double millimeterScale)
    {
        if (Model is null ||
            _magnifierSlotIndex < 0 ||
            _detailImage is null ||
            _detailImageAssetId is null)
        {
            return;
        }

        var slot = Model.Slots.FirstOrDefault(candidate =>
            candidate.Index == _magnifierSlotIndex &&
            candidate.AssetId == _detailImageAssetId);
        if (slot is null)
        {
            return;
        }

        var cell = ToDeviceRect(paperRect, slot.Bounds, millimeterScale);
        var previewPixelsPerDip =
            millimeterScale / UnitConversion.MillimetersToDip(1);
        var logicalSlot = new Rect(
            0,
            0,
            cell.Width / previewPixelsPerDip,
            cell.Height / previewPixelsPerDip);
        var logicalPointer = new Point(
            (_magnifierPosition.X - cell.X) / previewPixelsPerDip,
            (_magnifierPosition.Y - cell.Y) / previewPixelsPerDip);
        var rotation = NormalizeRotation(slot.RotationDegrees);
        var sourcePoint = ImagePlacementCalculator.MapRenderedPointToImage(
            logicalSlot,
            _detailImage,
            slot.FitMode,
            rotation,
            logicalPointer,
            slot.Crop);
        if (sourcePoint is null)
        {
            return;
        }

        var frameSize = Math.Min(
            188,
            Math.Max(80, Math.Min(RenderSize.Width, RenderSize.Height) - 16));
        const double offset = 18;
        var frameX = _magnifierPosition.X + offset;
        if (frameX + frameSize > RenderSize.Width - 8)
        {
            frameX = _magnifierPosition.X - frameSize - offset;
        }

        var frameY = _magnifierPosition.Y + offset;
        if (frameY + frameSize > RenderSize.Height - 8)
        {
            frameY = _magnifierPosition.Y - frameSize - offset;
        }

        frameX = Math.Clamp(frameX, 8, Math.Max(8, RenderSize.Width - frameSize - 8));
        frameY = Math.Clamp(frameY, 8, Math.Max(8, RenderSize.Height - frameSize - 8));
        var frame = new Rect(frameX, frameY, frameSize, frameSize);
        var inner = new Rect(
            frame.X + 6,
            frame.Y + 6,
            Math.Max(1, frame.Width - 12),
            Math.Max(1, frame.Height - 12));

        context.DrawRoundedRectangle(
            new SolidColorBrush(Color.FromArgb(45, 15, 23, 42)),
            null,
            new Rect(frame.X + 5, frame.Y + 6, frame.Width, frame.Height),
            8,
            8);
        context.DrawRoundedRectangle(
            Brushes.White,
            new Pen(new SolidColorBrush(Color.FromRgb(100, 116, 139)), 1.2),
            frame,
            7,
            7);
        context.DrawRectangle(
            new SolidColorBrush(Color.FromRgb(248, 250, 252)),
            null,
            inner);

        var cropSource = ImagePlacementCalculator.GetCropSourceRect(
            _detailImage,
            slot.Crop);
        var sampleWidth = Math.Min(inner.Width, cropSource.Width);
        var sampleHeight = Math.Min(inner.Height, cropSource.Height);
        var sampleX = Math.Clamp(
            sourcePoint.Value.X - (sampleWidth / 2),
            cropSource.Left,
            Math.Max(cropSource.Left, cropSource.Right - sampleWidth));
        var sampleY = Math.Clamp(
            sourcePoint.Value.Y - (sampleHeight / 2),
            cropSource.Top,
            Math.Max(cropSource.Top, cropSource.Bottom - sampleHeight));
        var destination = new Rect(
            inner.X + ((inner.Width - sampleWidth) / 2),
            inner.Y + ((inner.Height - sampleHeight) / 2),
            sampleWidth,
            sampleHeight);
        var brush = new ImageBrush(_detailImage)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(sampleX, sampleY, sampleWidth, sampleHeight),
            Stretch = Stretch.Fill,
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);

        context.PushClip(new RectangleGeometry(inner, 3, 3));
        if (rotation != 0)
        {
            context.PushTransform(new RotateTransform(
                rotation,
                inner.X + (inner.Width / 2),
                inner.Y + (inner.Height / 2)));
        }

        context.DrawRectangle(brush, null, destination);
        if (rotation != 0)
        {
            context.Pop();
        }

        context.Pop();
        context.DrawRectangle(
            null,
            new Pen(new SolidColorBrush(Color.FromRgb(203, 213, 225)), 1),
            inner);

        var badge = new FormattedText(
            "1:1",
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"),
            10,
            Brushes.White,
            1);
        var badgeBounds = new Rect(
            inner.X + 6,
            inner.Y + 6,
            badge.Width + 10,
            badge.Height + 4);
        context.DrawRoundedRectangle(
            new SolidColorBrush(Color.FromArgb(205, 37, 99, 235)),
            null,
            badgeBounds,
            4,
            4);
        context.DrawText(
            badge,
            new Point(badgeBounds.X + 5, badgeBounds.Y + 2));
    }

    private static void DrawImage(
        DrawingContext context,
        Rect cell,
        BitmapSource image,
        FitMode fitMode,
        int rotation,
        double millimeterScale,
        ImageCrop crop)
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
            rotation,
            crop);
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

        var brush = new ImageBrush(image)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = ImagePlacementCalculator.GetCropSourceRect(image, crop),
            Stretch = Stretch.Fill,
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        context.DrawRectangle(brush, null, destination);

        if (placement.RotationDegrees != 0)
        {
            context.Pop();
        }
    }

    private void DrawGridDividers(
        DrawingContext context,
        Rect paperRect,
        double scale)
    {
        if (Model is null || Model.Slots.Count < 2)
        {
            return;
        }

        var columns = GetAxisBands(GridAxis.Columns);
        var rows = GetAxisBands(GridAxis.Rows);
        if (columns.Count == 0 || rows.Count == 0)
        {
            return;
        }

        var gridLeft = paperRect.X + (columns[0].Start * scale);
        var gridRight = paperRect.X + (columns[^1].End * scale);
        var gridTop = paperRect.Y + (rows[0].Start * scale);
        var gridBottom = paperRect.Y + (rows[^1].End * scale);

        for (var index = 0; index < columns.Count - 1; index++)
        {
            var x = paperRect.X + (((columns[index].End + columns[index + 1].Start) / 2) * scale);
            var emphasized =
                _gridResizeAxis == GridAxis.Columns &&
                _gridResizeBoundaryIndex == index ||
                _hoveredGridAxis == GridAxis.Columns &&
                _hoveredGridBoundaryIndex == index;
            context.DrawLine(
                CreateDividerPen(emphasized),
                new Point(x, gridTop),
                new Point(x, gridBottom));
        }

        for (var index = 0; index < rows.Count - 1; index++)
        {
            var y = paperRect.Y + (((rows[index].End + rows[index + 1].Start) / 2) * scale);
            var emphasized =
                _gridResizeAxis == GridAxis.Rows &&
                _gridResizeBoundaryIndex == index ||
                _hoveredGridAxis == GridAxis.Rows &&
                _hoveredGridBoundaryIndex == index;
            context.DrawLine(
                CreateDividerPen(emphasized),
                new Point(gridLeft, y),
                new Point(gridRight, y));
        }
    }

    private void DrawCropOverlay(
        DrawingContext context,
        Rect paperRect,
        double scale)
    {
        if (Model is null ||
            GetSlotModel(SelectedSlotIndex) is not { Image: not null } slot)
        {
            return;
        }

        var cell = ToDeviceRect(paperRect, slot.Bounds, scale);
        var frame = GetCropFrame(cell);
        var crop = ImagePlacementCalculator.MapCropToDisplayed(
            slot.Crop,
            NormalizeRotation(slot.RotationDegrees));
        var cropRect = new Rect(
            frame.Left + (frame.Width * crop.Left),
            frame.Top + (frame.Height * crop.Top),
            frame.Width * (1 - crop.Left - crop.Right),
            frame.Height * (1 - crop.Top - crop.Bottom));
        var shade = new SolidColorBrush(Color.FromArgb(45, 15, 23, 42));
        context.DrawRectangle(
            shade,
            null,
            new Rect(frame.Left, frame.Top, frame.Width, Math.Max(0, cropRect.Top - frame.Top)));
        context.DrawRectangle(
            shade,
            null,
            new Rect(frame.Left, cropRect.Bottom, frame.Width, Math.Max(0, frame.Bottom - cropRect.Bottom)));
        context.DrawRectangle(
            shade,
            null,
            new Rect(frame.Left, cropRect.Top, Math.Max(0, cropRect.Left - frame.Left), cropRect.Height));
        context.DrawRectangle(
            shade,
            null,
            new Rect(cropRect.Right, cropRect.Top, Math.Max(0, frame.Right - cropRect.Right), cropRect.Height));

        DrawCropEdge(context, CropEdge.Left, cropRect.TopLeft, cropRect.BottomLeft);
        DrawCropEdge(context, CropEdge.Top, cropRect.TopLeft, cropRect.TopRight);
        DrawCropEdge(context, CropEdge.Right, cropRect.TopRight, cropRect.BottomRight);
        DrawCropEdge(context, CropEdge.Bottom, cropRect.BottomLeft, cropRect.BottomRight);
    }

    private void DrawCropEdge(
        DrawingContext context,
        CropEdge edge,
        Point start,
        Point end)
    {
        var emphasized = _cropDragEdge == edge || _hoveredCropEdge == edge;
        var pen = new Pen(
            new SolidColorBrush(emphasized
                ? Color.FromRgb(234, 88, 12)
                : Color.FromRgb(71, 85, 105)),
            emphasized ? 2.2 : 1.5)
        {
            DashStyle = new DashStyle([5, 3], 0),
        };
        context.DrawLine(pen, start, end);
    }

    private bool TryGetGridDividerAt(
        Point position,
        out GridAxis axis,
        out int boundaryIndex)
    {
        axis = default;
        boundaryIndex = -1;
        if (Model is null)
        {
            return false;
        }

        var paperRect = GetPaperRect(Model.PaperSize);
        var scale = paperRect.Width / Model.PaperSize.Width;
        var columns = GetAxisBands(GridAxis.Columns);
        var rows = GetAxisBands(GridAxis.Rows);
        if (columns.Count == 0 || rows.Count == 0)
        {
            return false;
        }

        const double tolerance = 7;
        var gridLeft = paperRect.X + (columns[0].Start * scale);
        var gridRight = paperRect.X + (columns[^1].End * scale);
        var gridTop = paperRect.Y + (rows[0].Start * scale);
        var gridBottom = paperRect.Y + (rows[^1].End * scale);
        if (position.Y >= gridTop - tolerance && position.Y <= gridBottom + tolerance)
        {
            for (var index = 0; index < columns.Count - 1; index++)
            {
                var x = paperRect.X + (((columns[index].End + columns[index + 1].Start) / 2) * scale);
                if (Math.Abs(position.X - x) <= tolerance)
                {
                    axis = GridAxis.Columns;
                    boundaryIndex = index;
                    return true;
                }
            }
        }

        if (position.X >= gridLeft - tolerance && position.X <= gridRight + tolerance)
        {
            for (var index = 0; index < rows.Count - 1; index++)
            {
                var y = paperRect.Y + (((rows[index].End + rows[index + 1].Start) / 2) * scale);
                if (Math.Abs(position.Y - y) <= tolerance)
                {
                    axis = GridAxis.Rows;
                    boundaryIndex = index;
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryGetCropEdgeAt(
        Point position,
        out PreviewSlotModel slot,
        out CropEdge edge)
    {
        slot = null!;
        edge = default;
        if (Model is null ||
            GetSlotModel(SelectedSlotIndex) is not { Image: not null } selected)
        {
            return false;
        }

        var cell = GetSlotDeviceRect(selected);
        var frame = GetCropFrame(cell);
        var crop = ImagePlacementCalculator.MapCropToDisplayed(
            selected.Crop,
            NormalizeRotation(selected.RotationDegrees));
        var left = frame.Left + (frame.Width * crop.Left);
        var top = frame.Top + (frame.Height * crop.Top);
        var right = frame.Right - (frame.Width * crop.Right);
        var bottom = frame.Bottom - (frame.Height * crop.Bottom);
        const double tolerance = 7;

        if (position.Y >= top - tolerance && position.Y <= bottom + tolerance)
        {
            if (Math.Abs(position.X - left) <= tolerance)
            {
                slot = selected;
                edge = CropEdge.Left;
                return true;
            }

            if (Math.Abs(position.X - right) <= tolerance)
            {
                slot = selected;
                edge = CropEdge.Right;
                return true;
            }
        }

        if (position.X >= left - tolerance && position.X <= right + tolerance)
        {
            if (Math.Abs(position.Y - top) <= tolerance)
            {
                slot = selected;
                edge = CropEdge.Top;
                return true;
            }

            if (Math.Abs(position.Y - bottom) <= tolerance)
            {
                slot = selected;
                edge = CropEdge.Bottom;
                return true;
            }
        }

        return false;
    }

    private IReadOnlyList<(double Start, double End)> GetAxisBands(GridAxis axis)
    {
        if (Model is null)
        {
            return [];
        }

        const double tolerance = 0.0001;
        var bands = Model.Slots
            .Select(slot => axis == GridAxis.Columns
                ? (Start: slot.Bounds.X, End: slot.Bounds.Right)
                : (Start: slot.Bounds.Y, End: slot.Bounds.Bottom))
            .OrderBy(band => band.Start)
            .ToList();
        var unique = new List<(double Start, double End)>();
        foreach (var band in bands)
        {
            if (unique.Count == 0 ||
                Math.Abs(unique[^1].Start - band.Start) > tolerance)
            {
                unique.Add(band);
            }
        }

        return unique;
    }

    private PreviewSlotModel? GetSlotModel(int slotIndex) =>
        Model?.Slots.FirstOrDefault(slot => slot.Index == slotIndex);

    private Rect GetSlotDeviceRect(PreviewSlotModel slot)
    {
        if (Model is null)
        {
            return Rect.Empty;
        }

        var paperRect = GetPaperRect(Model.PaperSize);
        var scale = paperRect.Width / Model.PaperSize.Width;
        return ToDeviceRect(paperRect, slot.Bounds, scale);
    }

    private static Rect GetCropFrame(Rect cell)
    {
        var inset = Math.Clamp(Math.Min(cell.Width, cell.Height) * 0.015, 3, 6);
        return new Rect(
            cell.Left + inset,
            cell.Top + inset,
            Math.Max(1, cell.Width - (inset * 2)),
            Math.Max(1, cell.Height - (inset * 2)));
    }

    private static Cursor GetCropCursor(CropEdge edge) =>
        edge is CropEdge.Left or CropEdge.Right
            ? Cursors.SizeWE
            : Cursors.SizeNS;

    private static Pen CreateDividerPen(bool emphasized) =>
        new(
            new SolidColorBrush(emphasized
                ? Color.FromRgb(37, 99, 235)
                : Color.FromRgb(15, 23, 42)),
            emphasized ? 4 : 3);

    private void SetHoveredGridDivider(GridAxis axis, int boundaryIndex)
    {
        if (_hoveredGridAxis == axis &&
            _hoveredGridBoundaryIndex == boundaryIndex)
        {
            return;
        }

        _hoveredGridAxis = axis;
        _hoveredGridBoundaryIndex = boundaryIndex;
        InvalidateVisual();
    }

    private void ClearHoveredGridDivider()
    {
        if (_hoveredGridAxis is null)
        {
            return;
        }

        _hoveredGridAxis = null;
        _hoveredGridBoundaryIndex = -1;
        InvalidateVisual();
    }

    private void EndGridResize(bool releaseCapture = true)
    {
        if (_gridResizeAxis is null)
        {
            return;
        }

        _gridResizeAxis = null;
        _gridResizeBoundaryIndex = -1;
        _gridResizeMillimeterScale = 0;
        if (releaseCapture && IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        Cursor = Cursors.Arrow;
        GridResizeCompleted?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    private void EndCropDrag(bool releaseCapture = true)
    {
        if (_cropDragEdge is null)
        {
            return;
        }

        _cropDragSlotIndex = -1;
        _cropDragEdge = null;
        if (releaseCapture && IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        Cursor = Cursors.Arrow;
        SlotCropCompleted?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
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

    private void HideMagnifier()
    {
        if (_magnifierSlotIndex < 0)
        {
            return;
        }

        _magnifierSlotIndex = -1;
        InvalidateVisual();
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
