using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PaperCraft.App.Views;

public partial class AssetPreviewWindow : Window
{
    private const double MinimumZoom = 1;
    private const double MaximumZoom = 8;
    private const double ZoomStep = 1.15;

    private double _zoom = MinimumZoom;
    private double _offsetX;
    private double _offsetY;
    private Point? _dragStart;
    private Point _dragStartOffset;

    public AssetPreviewWindow(string displayName, BitmapSource image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(image);

        InitializeComponent();
        Title = $"图片预览 · {displayName}";
        FileNameText.Text = displayName;
        ImageInfoText.Text =
            $"{image.PixelWidth} × {image.PixelHeight} px · 滚轮缩放，放大后拖动，双击还原";
        PreviewImage.Source = image;
    }

    private void PreviewViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var previousZoom = _zoom;
        var zoomFactor = e.Delta > 0 ? ZoomStep : 1 / ZoomStep;
        var nextZoom = Math.Clamp(previousZoom * zoomFactor, MinimumZoom, MaximumZoom);
        if (Math.Abs(nextZoom - previousZoom) < 0.001)
        {
            e.Handled = true;
            return;
        }

        var pointer = e.GetPosition(PreviewViewport);
        var contentX = (pointer.X - _offsetX) / previousZoom;
        var contentY = (pointer.Y - _offsetY) / previousZoom;
        _zoom = nextZoom;
        _offsetX = pointer.X - (contentX * nextZoom);
        _offsetY = pointer.Y - (contentY * nextZoom);
        ApplyTransform();
        e.Handled = true;
    }

    private void PreviewViewport_MouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ResetView();
            e.Handled = true;
            return;
        }

        if (_zoom <= MinimumZoom)
        {
            return;
        }

        _dragStart = e.GetPosition(PreviewViewport);
        _dragStartOffset = new Point(_offsetX, _offsetY);
        PreviewViewport.CaptureMouse();
        PreviewViewport.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void PreviewViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } dragStart
            || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var current = e.GetPosition(PreviewViewport);
        _offsetX = _dragStartOffset.X + current.X - dragStart.X;
        _offsetY = _dragStartOffset.Y + current.Y - dragStart.Y;
        ApplyTransform();
        e.Handled = true;
    }

    private void PreviewViewport_MouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        if (_dragStart is null)
        {
            return;
        }

        EndDrag();
        e.Handled = true;
    }

    private void PreviewViewport_LostMouseCapture(object sender, MouseEventArgs e) =>
        EndDrag(releaseCapture: false);

    private void PreviewViewport_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ApplyTransform();

    private void ApplyTransform()
    {
        ClampOffsets();
        PreviewTransform.Matrix = new Matrix(
            _zoom,
            0,
            0,
            _zoom,
            _offsetX,
            _offsetY);
        ZoomText.Text = _zoom <= MinimumZoom
            ? "适应窗口"
            : $"{_zoom:0.0}×";
    }

    private void ClampOffsets()
    {
        if (_zoom <= MinimumZoom
            || PreviewViewport.ActualWidth <= 0
            || PreviewViewport.ActualHeight <= 0)
        {
            _offsetX = 0;
            _offsetY = 0;
            return;
        }

        _offsetX = Math.Clamp(
            _offsetX,
            PreviewViewport.ActualWidth * (1 - _zoom),
            0);
        _offsetY = Math.Clamp(
            _offsetY,
            PreviewViewport.ActualHeight * (1 - _zoom),
            0);
    }

    private void ResetView()
    {
        _zoom = MinimumZoom;
        _offsetX = 0;
        _offsetY = 0;
        ApplyTransform();
    }

    private void EndDrag(bool releaseCapture = true)
    {
        _dragStart = null;
        PreviewViewport.Cursor = Cursors.Arrow;
        if (releaseCapture && PreviewViewport.IsMouseCaptured)
        {
            PreviewViewport.ReleaseMouseCapture();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
