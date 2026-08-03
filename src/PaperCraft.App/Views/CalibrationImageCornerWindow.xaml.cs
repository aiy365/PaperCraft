using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PaperCraft.App.Services.Reimbursement;

namespace PaperCraft.App.Views;

public partial class CalibrationImageCornerWindow : Window
{
    private readonly CalibrationImageRegistrationService _registrationService;
    private readonly string _path;
    private readonly Point[] _corners;
    private BitmapSource? _bitmap;
    private int _rotationDegrees;

    public CalibrationImageCornerWindow(
        CalibrationImageRegistrationService registrationService,
        string path,
        int rotationDegrees = 0,
        IReadOnlyList<Point>? corners = null)
    {
        _registrationService = registrationService ?? throw new ArgumentNullException(nameof(registrationService));
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _rotationDegrees = CalibrationImageRegistrationService.NormalizeRotation(rotationDegrees);
        _corners = (corners is { Count: 4 }
                ? corners
                : CalibrationImageRegistrationService.DefaultCorners)
            .ToArray();
        InitializeComponent();
        LoadBitmap();
    }

    public CalibrationImageReference? Result { get; private set; }

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => Rotate(-90);

    private void RotateRight_Click(object sender, RoutedEventArgs e) => Rotate(90);

    private void ResetCorners_Click(object sender, RoutedEventArgs e)
    {
        ResetCorners();
        RefreshOverlay();
    }

    private void ImageCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RefreshOverlay();

    private void CornerHandle_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb { Tag: string tag } || !int.TryParse(tag, out var index))
        {
            return;
        }

        var imageRect = GetDisplayedImageRect();
        if (imageRect.Width <= 0 || imageRect.Height <= 0)
        {
            return;
        }

        var current = _corners[index];
        _corners[index] = new Point(
            Math.Clamp(current.X + (e.HorizontalChange / imageRect.Width), 0, 1),
            Math.Clamp(current.Y + (e.VerticalChange / imageRect.Height), 0, 1));
        RefreshOverlay();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!CalibrationImageRegistrationService.AreCornersValid(_corners))
        {
            StatusText.Foreground = Brushes.IndianRed;
            StatusText.Text = "四角发生交叉或范围过小，请按左上、右上、右下、左下重新框选。";
            return;
        }

        Result = new CalibrationImageReference(_path, _rotationDegrees, _corners.ToArray());
        DialogResult = true;
    }

    private void Rotate(int deltaDegrees)
    {
        _rotationDegrees = CalibrationImageRegistrationService.NormalizeRotation(
            _rotationDegrees + deltaDegrees);
        ResetCorners();
        LoadBitmap();
    }

    private void LoadBitmap()
    {
        try
        {
            _bitmap = _registrationService.LoadOrientedBitmap(_path, _rotationDegrees);
            SourceImage.Source = _bitmap;
            StatusText.Foreground = Brushes.SlateGray;
            StatusText.Text = $"旋转 {_rotationDegrees}°。拖动四角后点击“完成透视校正”。";
            Dispatcher.BeginInvoke(RefreshOverlay);
        }
        catch (Exception exception) when (
            exception is IOException or NotSupportedException or InvalidOperationException)
        {
            StatusText.Foreground = Brushes.IndianRed;
            StatusText.Text = $"图片读取失败：{exception.Message}";
        }
    }

    private void ResetCorners()
    {
        for (var index = 0; index < _corners.Length; index++)
        {
            _corners[index] = CalibrationImageRegistrationService.DefaultCorners[index];
        }
    }

    private void RefreshOverlay()
    {
        if (_bitmap is null || ImageCanvas.ActualWidth <= 0 || ImageCanvas.ActualHeight <= 0)
        {
            return;
        }

        SourceImage.Width = ImageCanvas.ActualWidth;
        SourceImage.Height = ImageCanvas.ActualHeight;
        Canvas.SetLeft(SourceImage, 0);
        Canvas.SetTop(SourceImage, 0);
        var imageRect = GetDisplayedImageRect();
        var points = _corners
            .Select(point => new Point(
                imageRect.Left + (point.X * imageRect.Width),
                imageRect.Top + (point.Y * imageRect.Height)))
            .ToArray();
        PaperPolygon.Points = new PointCollection(points);
        var handles = new[]
        {
            TopLeftHandle,
            TopRightHandle,
            BottomRightHandle,
            BottomLeftHandle,
        };
        for (var index = 0; index < handles.Length; index++)
        {
            Canvas.SetLeft(handles[index], points[index].X - (handles[index].Width / 2));
            Canvas.SetTop(handles[index], points[index].Y - (handles[index].Height / 2));
        }
    }

    private Rect GetDisplayedImageRect()
    {
        if (_bitmap is null || ImageCanvas.ActualWidth <= 0 || ImageCanvas.ActualHeight <= 0)
        {
            return Rect.Empty;
        }

        var scale = Math.Min(
            ImageCanvas.ActualWidth / _bitmap.PixelWidth,
            ImageCanvas.ActualHeight / _bitmap.PixelHeight);
        var width = _bitmap.PixelWidth * scale;
        var height = _bitmap.PixelHeight * scale;
        return new Rect(
            (ImageCanvas.ActualWidth - width) / 2,
            (ImageCanvas.ActualHeight - height) / 2,
            width,
            height);
    }
}
