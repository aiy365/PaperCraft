using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PaperCraft.App.Services.Printing;
using PaperCraft.App.Services.Reimbursement;
using PaperCraft.App.Services.Settings;
using PaperCraft.Core;

namespace PaperCraft.App.Views;

public partial class ReimbursementCalibrationWindow : Window
{
    private const double MinimumGuideGapMillimeters = 2;
    private readonly LocalSettingsStore _settingsStore;
    private readonly IPrinterCatalog _printerCatalog;
    private readonly WpfPrintTicketService _printTicketService;
    private readonly WpfPrintJobService _printJobService;
    private readonly ReimbursementFormRenderService _renderer = new();
    private readonly CalibrationImageRegistrationService _imageRegistrationService = new();
    private readonly List<FieldAdjustmentItem> _fieldAdjustments = [];
    private readonly List<double> _verticalGuides = [];
    private readonly List<double> _horizontalGuides = [];
    private readonly string? _preferredPrinterName;
    private ApplicationSettings _settings = new();
    private CalibrationImageReference? _blankReference;
    private CalibrationImageReference? _printedReference;
    private BitmapSource? _blankRectified;
    private BitmapSource? _printedRectified;
    private PreviewMode _previewMode = PreviewMode.Blank;
    private Point? _dragStartPoint;
    private double _dragStartX;
    private double _dragStartY;
    private bool _isReady;
    private bool _isPrinting;
    private bool _suppressRefresh;
    private bool _suppressModeEvent;
    private bool _calibrationSaved;
    private double _guidePaperWidth;
    private double _guidePaperHeight;

    public ReimbursementCalibrationWindow(
        LocalSettingsStore settingsStore,
        string? preferredPrinterName = null)
        : this(
            settingsStore,
            new WpfPrinterCatalog(),
            new WpfPrintTicketService(),
            new WpfPrintJobService(),
            preferredPrinterName)
    {
    }

    public ReimbursementCalibrationWindow(
        LocalSettingsStore settingsStore,
        IPrinterCatalog printerCatalog,
        WpfPrintTicketService printTicketService,
        WpfPrintJobService printJobService,
        string? preferredPrinterName = null)
    {
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _printerCatalog = printerCatalog ?? throw new ArgumentNullException(nameof(printerCatalog));
        _printTicketService = printTicketService ?? throw new ArgumentNullException(nameof(printTicketService));
        _printJobService = printJobService ?? throw new ArgumentNullException(nameof(printJobService));
        _preferredPrinterName = preferredPrinterName;
        InitializeComponent();
    }

    public bool WasSaved { get; private set; }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _settings = await _settingsStore.LoadAsync();
        LoadFields(_settings);
        RefreshPrinters();
        _isReady = true;
        _calibrationSaved = true;
        RefreshRectifiedImages();
        SetPreviewMode(PreviewMode.Blank);
        UpdateGridStatus();
        StatusText.Text = "第 1 步：导入空白报销单，并用蓝色内容格圈准打印位置。";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isPrinting)
        {
            e.Cancel = true;
            StatusText.Text = "校准页正在提交 Windows 队列，请稍候。";
            return;
        }

        base.OnClosing(e);
    }

    private void LoadFields(ApplicationSettings settings)
    {
        WidthBox.Text = settings.ReimbursementFormWidthMm.ToString("0.##", CultureInfo.CurrentCulture);
        HeightBox.Text = settings.ReimbursementFormHeightMm.ToString("0.##", CultureInfo.CurrentCulture);
        OffsetXBox.Text = settings.ReimbursementFormOffsetXmm.ToString("0.##", CultureInfo.CurrentCulture);
        OffsetYBox.Text = settings.ReimbursementFormOffsetYmm.ToString("0.##", CultureInfo.CurrentCulture);
        ScaleBox.Text = settings.ReimbursementFormScale.ToString("0.###", CultureInfo.CurrentCulture);
        _blankReference = CreateReference(
            settings.ReimbursementFormBlankBackgroundPath,
            settings.ReimbursementFormBlankBackgroundRotationDegrees,
            settings.ReimbursementFormBlankBackgroundCorners);
        _printedReference = CreateReference(
            settings.ReimbursementFormPrintedCalibrationBackgroundPath,
            settings.ReimbursementFormPrintedCalibrationBackgroundRotationDegrees,
            settings.ReimbursementFormPrintedCalibrationBackgroundCorners);
        LoadFieldAdjustments(settings);
        LoadGuidePositions(settings);
        UpdateImageStatusTexts();
    }

    private void LoadFieldAdjustments(ApplicationSettings settings)
    {
        var saved = (settings.ReimbursementFormFieldOffsets ?? [])
            .Where(static offset => !string.IsNullOrWhiteSpace(offset.FieldKey))
            .GroupBy(static offset => offset.FieldKey, StringComparer.Ordinal)
            .ToDictionary(
                static group => group.Key,
                static group => group.Last(),
                StringComparer.Ordinal);
        _fieldAdjustments.Clear();
        foreach (var definition in ReimbursementFormRenderService.AllFields)
        {
            _fieldAdjustments.Add(saved.TryGetValue(definition.Key, out var offset)
                ? new FieldAdjustmentItem(
                    definition,
                    offset.OffsetXmm,
                    offset.OffsetYmm)
                : new FieldAdjustmentItem(definition, 0, 0));
        }
    }

    private void LoadGuidePositions(ApplicationSettings settings)
    {
        if (!TryReadPaperSize(out var width, out var height, out _))
        {
            width = 210;
            height = 110;
        }

        var savedGrid = new ReimbursementPrintGridCalibration(
            settings.ReimbursementFormObservedVerticalGuidePositionsMm ?? [],
            settings.ReimbursementFormObservedHorizontalGuidePositionsMm ?? []);
        _verticalGuides.Clear();
        _horizontalGuides.Clear();
        if (ReimbursementFormRenderService.IsValidPrintGrid(savedGrid, width, height))
        {
            _verticalGuides.AddRange(savedGrid.ObservedVerticalLinesMillimeters);
            _horizontalGuides.AddRange(savedGrid.ObservedHorizontalLinesMillimeters);
            _guidePaperWidth = width;
            _guidePaperHeight = height;
            return;
        }

        _verticalGuides.AddRange(ReimbursementFormRenderService.CreateVerticalGuidePositions(width));
        _horizontalGuides.AddRange(ReimbursementFormRenderService.CreateHorizontalGuidePositions(height));
        _guidePaperWidth = width;
        _guidePaperHeight = height;
    }

    private void RefreshPrinters_Click(object sender, RoutedEventArgs e) => RefreshPrinters();

    private void RefreshPrinters()
    {
        var result = _printerCatalog.GetPrinters();
        if (!result.IsSuccess)
        {
            StatusText.Text = result.Error ?? "无法读取打印机。";
            return;
        }

        var printers = (result.Value ?? [])
            .OrderByDescending(static printer => printer.IsDefault)
            .ThenBy(static printer => printer.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        PrinterCombo.ItemsSource = printers;
        var preferred = FirstNonEmpty(
            _preferredPrinterName,
            _settings.LastReimbursementPrinterName,
            _settings.LastPrinterName);
        PrinterCombo.SelectedItem =
            printers.FirstOrDefault(printer =>
                string.Equals(printer.Name, preferred, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(printer.FullName, preferred, StringComparison.OrdinalIgnoreCase))
            ?? printers.FirstOrDefault(static printer => printer.IsDefault)
            ?? printers.FirstOrDefault();
    }

    private void CalibrationTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isReady || _suppressRefresh)
        {
            return;
        }

        _calibrationSaved = false;
        RefreshRectifiedImages();
        EnsureGuidePositionsMatchPaper();
        UpdateGridStatus();
        UpdatePreview();
    }

    private void StepExpander_OnExpanded(object sender, RoutedEventArgs e)
    {
        foreach (var step in new[] { StepOneExpander, StepTwoExpander, StepThreeExpander, StepFourExpander })
        {
            if (step is not null && !ReferenceEquals(step, sender))
            {
                step.IsExpanded = false;
            }
        }
    }

    private void ImportBlank_Click(object sender, RoutedEventArgs e) => ImportImage(ImageSlot.Blank);

    private void ImportPrinted_Click(object sender, RoutedEventArgs e) => ImportImage(ImageSlot.Printed);

    private void ReframeBlank_Click(object sender, RoutedEventArgs e) => ReframeImage(ImageSlot.Blank);

    private void ReframePrinted_Click(object sender, RoutedEventArgs e) => ReframeImage(ImageSlot.Printed);

    private void ClearBlank_Click(object sender, RoutedEventArgs e) => ClearImage(ImageSlot.Blank);

    private void ClearPrinted_Click(object sender, RoutedEventArgs e) => ClearImage(ImageSlot.Printed);

    private void ResetGrid_Click(object sender, RoutedEventArgs e)
    {
        _calibrationSaved = false;
        ResetGuidePositions();
        SetPreviewMode(PreviewMode.Printed);
        StatusText.Text = "格线已回到原始 1–6 / A–F 位置；请重新拖到实测线中心。";
    }

    private void ResetFieldOffsets_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _fieldAdjustments)
        {
            item.OffsetXMillimeters = 0;
            item.OffsetYMillimeters = 0;
        }

        _calibrationSaved = false;
        UpdateGridStatus();
        UpdatePreview();
        StatusText.Text = "所有内容格已恢复初始位置；整体偏移和缩放未改变。";
    }

    private void PreviewMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressModeEvent ||
            sender is not RadioButton { Tag: string mode } ||
            !Enum.TryParse(mode, out PreviewMode parsed))
        {
            return;
        }

        _previewMode = parsed;
        if (_isReady)
        {
            UpdatePreview();
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadCalibration(out var calibration, out var error))
        {
            ShowError(error, "无法保存校准");
            return;
        }

        _settings = await _settingsStore.LoadAsync();
        ApplyCalibration(_settings, calibration);
        if (PrinterCombo.SelectedItem is PrinterQueueInfo printer)
        {
            _settings.LastReimbursementPrinterName = printer.Name;
        }

        await _settingsStore.SaveAsync(_settings);
        WasSaved = true;
        _calibrationSaved = true;
        UpdateGridStatus();
        StatusText.Text = "内容格、正交格线、两张基准图片和打印机均已保存。可打印校正复核格确认落点。";
    }

    private async void PrintTest_Click(object sender, RoutedEventArgs e) =>
        await PrintGridAsync(applyCorrection: false);

    private async void PrintVerification_Click(object sender, RoutedEventArgs e) =>
        await PrintGridAsync(applyCorrection: true);

    private async Task PrintGridAsync(bool applyCorrection)
    {
        if (_isPrinting)
        {
            return;
        }

        if (!TryReadCalibration(out var calibration, out var error))
        {
            ShowError(error, "无法打印校准格");
            return;
        }

        if (PrinterCombo.SelectedItem is not PrinterQueueInfo printer)
        {
            ShowError("请先选择报销单打印机。", "无法打印校准格");
            return;
        }

        var ticketResult = _printTicketService.Build(
            printer.Name,
            new PrintTicketRequest { Copies = 1 });
        if (!ticketResult.IsReady || ticketResult.Ticket is null)
        {
            ShowError(ticketResult.Error ?? "打印机驱动拒绝了当前设置。", "无法打印校准格");
            return;
        }

        var pageSize = new Size(
            UnitConversion.MillimetersToDip(calibration.WidthMillimeters),
            UnitConversion.MillimetersToDip(calibration.HeightMillimeters));
        var paginator = new CallbackDocumentPaginator(
            1,
            pageSize,
            new Rect(pageSize),
            _ => _renderer.RenderCalibrationGridPage(calibration, applyCorrection));
        _isPrinting = true;
        PrintTestButton.IsEnabled = false;
        PrintVerificationButton.IsEnabled = false;
        StatusText.Text = applyCorrection
            ? "正在提交校正复核格…"
            : "正在提交原始测量格…";
        try
        {
            var result = await _printJobService.SubmitAsync(
                printer.Name,
                ticketResult.Ticket,
                paginator);
            if (!result.IsSubmittedToQueue)
            {
                ShowError(result.Message, "校准格未提交");
                return;
            }

            StatusText.Text = applyCorrection
                ? "校正复核格已提交；只需肉眼确认线位，不要把它重新导入参与计算。"
                : "原始测量格已提交。请用同方向放入一张预印空白报销单，打印后完整拍摄并导入第 2 步。";
        }
        finally
        {
            _isPrinting = false;
            PrintTestButton.IsEnabled = true;
            UpdateGridStatus();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ImportImage(ImageSlot slot)
    {
        var dialog = new OpenFileDialog
        {
            Title = slot == ImageSlot.Blank ? "导入未打印的空白报销单" : "导入打印过测量格的报销单",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var cornerDialog = new CalibrationImageCornerWindow(
            _imageRegistrationService,
            dialog.FileName)
        {
            Owner = this,
        };
        if (cornerDialog.ShowDialog() != true || cornerDialog.Result is null)
        {
            return;
        }

        try
        {
            var copiedPath = CalibrationImageRegistrationService.CopyToAppData(
                dialog.FileName,
                slot == ImageSlot.Blank ? "reimbursement-form-blank" : "reimbursement-form-printed");
            var reference = cornerDialog.Result with { Path = copiedPath };
            SetReference(slot, reference);
            if (slot == ImageSlot.Printed)
            {
                ResetGuidePositions(updatePreview: false);
            }

            RefreshRectifiedImage(slot);
            _calibrationSaved = false;
            UpdateImageStatusTexts();
            SetPreviewMode(slot == ImageSlot.Blank ? PreviewMode.Blank : PreviewMode.Printed);
            StatusText.Text = slot == ImageSlot.Blank
                ? "空白单已拉正。请拖动蓝色内容格，使每个格子落进对应的预印表格。"
                : "实测单已拉正，格线已回到原始位置。请把 1–6 / A–F 逐条拖到照片中的实际线中心。";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            ShowError($"图片导入或四角拉正失败：{exception.Message}", "无法导入校准图片");
        }
    }

    private void ReframeImage(ImageSlot slot)
    {
        var reference = GetReference(slot);
        if (reference is null || !File.Exists(reference.Path))
        {
            ShowError("请先导入这张校准图片。", "无法重选四角");
            return;
        }

        var dialog = new CalibrationImageCornerWindow(
            _imageRegistrationService,
            reference.Path,
            reference.RotationDegrees,
            reference.Corners)
        {
            Owner = this,
        };
        if (dialog.ShowDialog() != true || dialog.Result is null)
        {
            return;
        }

        SetReference(slot, dialog.Result);
        RefreshRectifiedImage(slot);
        _calibrationSaved = false;
        UpdateImageStatusTexts();
        SetPreviewMode(slot == ImageSlot.Blank ? PreviewMode.Blank : PreviewMode.Printed);
    }

    private void ClearImage(ImageSlot slot)
    {
        SetReference(slot, null);
        if (slot == ImageSlot.Blank)
        {
            _blankRectified = null;
        }
        else
        {
            _printedRectified = null;
            ResetGuidePositions(updatePreview: false);
        }

        _calibrationSaved = false;
        UpdateImageStatusTexts();
        UpdateGridStatus();
        UpdatePreview();
    }

    private void RefreshRectifiedImages()
    {
        RefreshRectifiedImage(ImageSlot.Blank);
        RefreshRectifiedImage(ImageSlot.Printed);
        UpdateImageStatusTexts();
    }

    private void RefreshRectifiedImage(ImageSlot slot)
    {
        var reference = GetReference(slot);
        if (reference is null || !File.Exists(reference.Path) ||
            !TryReadPaperSize(out var width, out var height, out _))
        {
            if (slot == ImageSlot.Blank)
            {
                _blankRectified = null;
            }
            else
            {
                _printedRectified = null;
            }

            return;
        }

        try
        {
            var rectified = _imageRegistrationService.Rectify(reference, width, height);
            if (slot == ImageSlot.Blank)
            {
                _blankRectified = rectified;
            }
            else
            {
                _printedRectified = rectified;
            }
        }
        catch (Exception exception) when (
            exception is IOException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            if (slot == ImageSlot.Blank)
            {
                _blankRectified = null;
            }
            else
            {
                _printedRectified = null;
            }

            StatusText.Text = $"四角拉正失败：{exception.Message}";
        }
    }

    private void SetPreviewMode(PreviewMode mode)
    {
        _previewMode = mode;
        _suppressModeEvent = true;
        try
        {
            BlankModeRadio.IsChecked = mode == PreviewMode.Blank;
            PrintedModeRadio.IsChecked = mode == PreviewMode.Printed;
            CompareModeRadio.IsChecked = mode == PreviewMode.Compare;
        }
        finally
        {
            _suppressModeEvent = false;
        }

        if (_isReady)
        {
            UpdatePreview();
        }
    }

    private void UpdatePreview()
    {
        if (!TryReadCalibration(out var calibration, out var error))
        {
            StatusText.Text = error;
            return;
        }

        try
        {
            var pageWidth = UnitConversion.MillimetersToDip(calibration.WidthMillimeters);
            var pageHeight = UnitConversion.MillimetersToDip(calibration.HeightMillimeters);
            PreviewSurface.Width = pageWidth;
            PreviewSurface.Height = pageHeight;
            PreviewImage.Width = pageWidth;
            PreviewImage.Height = pageHeight;
            FieldOverlayCanvas.Width = pageWidth;
            FieldOverlayCanvas.Height = pageHeight;
            GridOverlayCanvas.Width = pageWidth;
            GridOverlayCanvas.Height = pageHeight;
            PreviewImage.Source = CreatePreviewBitmap(pageWidth, pageHeight);
            RebuildOverlays(calibration);
        }
        catch (Exception exception) when (
            exception is ArgumentOutOfRangeException or InvalidOperationException or ArgumentException)
        {
            StatusText.Text = exception.Message;
        }
    }

    private BitmapSource CreatePreviewBitmap(double pageWidth, double pageHeight)
    {
        var pageBounds = new Rect(0, 0, pageWidth, pageHeight);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, pageBounds);
            switch (_previewMode)
            {
                case PreviewMode.Blank:
                    DrawImage(context, _blankRectified, pageBounds, 1);
                    break;
                case PreviewMode.Printed:
                    DrawImage(context, _printedRectified, pageBounds, 1);
                    break;
                case PreviewMode.Compare:
                    DrawImage(context, _blankRectified, pageBounds, 1);
                    DrawImage(context, _printedRectified, pageBounds, 0.48);
                    break;
            }
        }

        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(pageWidth)),
            Math.Max(1, (int)Math.Ceiling(pageHeight)),
            96,
            96,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private void RebuildOverlays(ReimbursementFormCalibration calibration)
    {
        FieldOverlayCanvas.Children.Clear();
        GridOverlayCanvas.Children.Clear();
        FieldOverlayCanvas.Visibility = _previewMode == PreviewMode.Blank
            ? Visibility.Visible
            : Visibility.Collapsed;
        GridOverlayCanvas.Visibility = _previewMode == PreviewMode.Printed
            ? Visibility.Visible
            : Visibility.Collapsed;
        DragAllFieldsToggle.IsEnabled = _previewMode == PreviewMode.Blank;
        if (_previewMode == PreviewMode.Blank)
        {
            foreach (var item in _fieldAdjustments)
            {
                var thumb = new Thumb
                {
                    DataContext = item,
                    Style = (Style)FindResource("FieldCellThumbStyle"),
                    ToolTip = $"{item.Label}：拖动定位；双击恢复此格",
                };
                thumb.DragStarted += FieldThumb_DragStarted;
                thumb.DragDelta += FieldThumb_DragDelta;
                thumb.DragCompleted += FieldThumb_DragCompleted;
                thumb.PreviewMouseLeftButtonDown += FieldThumb_PreviewMouseLeftButtonDown;
                FieldOverlayCanvas.Children.Add(thumb);
                PositionFieldThumb(thumb, item, calibration);
            }
        }
        else if (_previewMode == PreviewMode.Printed)
        {
            for (var index = 0; index < _verticalGuides.Count; index++)
            {
                AddGuideThumb(new GuideLineItem(GuideAxis.Vertical, index, (index + 1).ToString(CultureInfo.InvariantCulture)));
            }

            for (var index = 0; index < _horizontalGuides.Count; index++)
            {
                AddGuideThumb(new GuideLineItem(GuideAxis.Horizontal, index, ((char)('A' + index)).ToString()));
            }
        }
    }

    private void PositionFieldThumb(
        Thumb thumb,
        FieldAdjustmentItem item,
        ReimbursementFormCalibration calibration)
    {
        var x = calibration.OffsetXMillimeters +
                ((item.Definition.XMillimeters + item.OffsetXMillimeters) * calibration.Scale);
        var y = calibration.OffsetYMillimeters +
                ((item.Definition.YMillimeters + item.OffsetYMillimeters) * calibration.Scale);
        thumb.Width = UnitConversion.MillimetersToDip(item.Definition.WidthMillimeters * calibration.Scale);
        thumb.Height = UnitConversion.MillimetersToDip(item.Definition.HeightMillimeters * calibration.Scale);
        Canvas.SetLeft(thumb, UnitConversion.MillimetersToDip(x));
        Canvas.SetTop(thumb, UnitConversion.MillimetersToDip(y));
    }

    private void FieldThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is not Thumb { DataContext: FieldAdjustmentItem item })
        {
            return;
        }

        _dragStartPoint = Mouse.GetPosition(FieldOverlayCanvas);
        if (DragAllFieldsToggle.IsChecked == true &&
            TryParseDouble(OffsetXBox.Text, out var offsetX) &&
            TryParseDouble(OffsetYBox.Text, out var offsetY))
        {
            _dragStartX = offsetX;
            _dragStartY = offsetY;
        }
        else
        {
            _dragStartX = item.OffsetXMillimeters;
            _dragStartY = item.OffsetYMillimeters;
        }
    }

    private void FieldThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_dragStartPoint is null ||
            sender is not Thumb { DataContext: FieldAdjustmentItem item } thumb ||
            !TryReadCalibration(out var calibration, out _))
        {
            return;
        }

        var current = Mouse.GetPosition(FieldOverlayCanvas);
        var deltaX = UnitConversion.DipToMillimeters(current.X - _dragStartPoint.Value.X);
        var deltaY = UnitConversion.DipToMillimeters(current.Y - _dragStartPoint.Value.Y);
        if (DragAllFieldsToggle.IsChecked == true)
        {
            SetGlobalOffsets(
                Math.Clamp(_dragStartX + deltaX, -100, 100),
                Math.Clamp(_dragStartY + deltaY, -100, 100));
            if (TryReadCalibration(out calibration, out _))
            {
                foreach (var child in FieldOverlayCanvas.Children.OfType<Thumb>())
                {
                    if (child.DataContext is FieldAdjustmentItem childItem)
                    {
                        PositionFieldThumb(child, childItem, calibration);
                    }
                }
            }
        }
        else
        {
            var targetX = calibration.OffsetXMillimeters +
                          ((item.Definition.XMillimeters + _dragStartX) * calibration.Scale) +
                          deltaX;
            var targetY = calibration.OffsetYMillimeters +
                          ((item.Definition.YMillimeters + _dragStartY) * calibration.Scale) +
                          deltaY;
            var cellWidth = item.Definition.WidthMillimeters * calibration.Scale;
            var cellHeight = item.Definition.HeightMillimeters * calibration.Scale;
            targetX = Math.Clamp(targetX, 0, Math.Max(0, calibration.WidthMillimeters - cellWidth));
            targetY = Math.Clamp(targetY, 0, Math.Max(0, calibration.HeightMillimeters - cellHeight));
            item.OffsetXMillimeters =
                ((targetX - calibration.OffsetXMillimeters) / calibration.Scale) -
                item.Definition.XMillimeters;
            item.OffsetYMillimeters =
                ((targetY - calibration.OffsetYMillimeters) / calibration.Scale) -
                item.Definition.YMillimeters;
            PositionFieldThumb(thumb, item, calibration);
        }

        _calibrationSaved = false;
    }

    private void FieldThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _dragStartPoint = null;
        UpdateGridStatus();
        UpdatePreview();
    }

    private void FieldThumb_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not Thumb { DataContext: FieldAdjustmentItem item })
        {
            return;
        }

        item.OffsetXMillimeters = 0;
        item.OffsetYMillimeters = 0;
        _calibrationSaved = false;
        UpdateGridStatus();
        e.Handled = true;
        UpdatePreview();
        StatusText.Text = $"“{item.Label}”已恢复初始位置。";
    }

    private void SetGlobalOffsets(double offsetX, double offsetY)
    {
        _suppressRefresh = true;
        try
        {
            OffsetXBox.Text = offsetX.ToString("0.##", CultureInfo.CurrentCulture);
            OffsetYBox.Text = offsetY.ToString("0.##", CultureInfo.CurrentCulture);
        }
        finally
        {
            _suppressRefresh = false;
        }
    }

    private void AddGuideThumb(GuideLineItem item)
    {
        var thumb = new Thumb
        {
            DataContext = item,
            Style = (Style)FindResource(item.Axis == GuideAxis.Vertical
                ? "VerticalGuideThumbStyle"
                : "HorizontalGuideThumbStyle"),
            ToolTip = $"格线 {item.Label}：拖动压住照片中的同名实测线；双击复位",
        };
        thumb.DragStarted += GuideThumb_DragStarted;
        thumb.DragDelta += GuideThumb_DragDelta;
        thumb.DragCompleted += GuideThumb_DragCompleted;
        thumb.PreviewMouseLeftButtonDown += GuideThumb_PreviewMouseLeftButtonDown;
        GridOverlayCanvas.Children.Add(thumb);
        PositionGuideThumb(thumb, item);
    }

    private void PositionGuideThumb(Thumb thumb, GuideLineItem item)
    {
        const double hitWidth = 14;
        if (item.Axis == GuideAxis.Vertical)
        {
            thumb.Width = hitWidth;
            thumb.Height = GridOverlayCanvas.Height;
            Canvas.SetLeft(thumb, UnitConversion.MillimetersToDip(_verticalGuides[item.Index]) - (hitWidth / 2));
            Canvas.SetTop(thumb, 0);
        }
        else
        {
            thumb.Width = GridOverlayCanvas.Width;
            thumb.Height = hitWidth;
            Canvas.SetLeft(thumb, 0);
            Canvas.SetTop(thumb, UnitConversion.MillimetersToDip(_horizontalGuides[item.Index]) - (hitWidth / 2));
        }
    }

    private void GuideThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is not Thumb { DataContext: GuideLineItem item })
        {
            return;
        }

        _dragStartPoint = Mouse.GetPosition(GridOverlayCanvas);
        _dragStartX = item.Axis == GuideAxis.Vertical
            ? _verticalGuides[item.Index]
            : _horizontalGuides[item.Index];
    }

    private void GuideThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_dragStartPoint is null ||
            sender is not Thumb { DataContext: GuideLineItem item } thumb ||
            !TryReadPaperSize(out var width, out var height, out _))
        {
            return;
        }

        var current = Mouse.GetPosition(GridOverlayCanvas);
        var delta = item.Axis == GuideAxis.Vertical
            ? UnitConversion.DipToMillimeters(current.X - _dragStartPoint.Value.X)
            : UnitConversion.DipToMillimeters(current.Y - _dragStartPoint.Value.Y);
        var positions = item.Axis == GuideAxis.Vertical ? _verticalGuides : _horizontalGuides;
        var pageLength = item.Axis == GuideAxis.Vertical ? width : height;
        var minimum = item.Index == 0
            ? 1
            : positions[item.Index - 1] + MinimumGuideGapMillimeters;
        var maximum = item.Index == positions.Count - 1
            ? pageLength - 1
            : positions[item.Index + 1] - MinimumGuideGapMillimeters;
        positions[item.Index] = Math.Clamp(_dragStartX + delta, minimum, maximum);
        _calibrationSaved = false;
        PositionGuideThumb(thumb, item);
    }

    private void GuideThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _dragStartPoint = null;
        UpdateGridStatus();
    }

    private void GuideThumb_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 ||
            sender is not Thumb { DataContext: GuideLineItem item } thumb ||
            !TryReadPaperSize(out var width, out var height, out _))
        {
            return;
        }

        var defaults = item.Axis == GuideAxis.Vertical
            ? ReimbursementFormRenderService.CreateVerticalGuidePositions(width)
            : ReimbursementFormRenderService.CreateHorizontalGuidePositions(height);
        var positions = item.Axis == GuideAxis.Vertical ? _verticalGuides : _horizontalGuides;
        positions[item.Index] = defaults[item.Index];
        _calibrationSaved = false;
        PositionGuideThumb(thumb, item);
        UpdateGridStatus();
        e.Handled = true;
    }

    private void ResetGuidePositions(bool updatePreview = true)
    {
        if (!TryReadPaperSize(out var width, out var height, out _))
        {
            return;
        }

        _verticalGuides.Clear();
        _verticalGuides.AddRange(ReimbursementFormRenderService.CreateVerticalGuidePositions(width));
        _horizontalGuides.Clear();
        _horizontalGuides.AddRange(ReimbursementFormRenderService.CreateHorizontalGuidePositions(height));
        _guidePaperWidth = width;
        _guidePaperHeight = height;
        UpdateGridStatus();
        if (updatePreview)
        {
            UpdatePreview();
        }
    }

    private void EnsureGuidePositionsMatchPaper()
    {
        if (!TryReadPaperSize(out var width, out var height, out _))
        {
            return;
        }

        var grid = new ReimbursementPrintGridCalibration(_verticalGuides, _horizontalGuides);
        if (Math.Abs(width - _guidePaperWidth) > 0.01 ||
            Math.Abs(height - _guidePaperHeight) > 0.01 ||
            !ReimbursementFormRenderService.IsValidPrintGrid(grid, width, height))
        {
            ResetGuidePositions(updatePreview: false);
        }
    }

    private void UpdateGridStatus()
    {
        if (!TryReadPaperSize(out var width, out var height, out _))
        {
            return;
        }

        var defaultVertical = ReimbursementFormRenderService.CreateVerticalGuidePositions(width);
        var defaultHorizontal = ReimbursementFormRenderService.CreateHorizontalGuidePositions(height);
        var maximumX = _verticalGuides.Count == defaultVertical.Count
            ? _verticalGuides.Zip(defaultVertical, static (actual, expected) => Math.Abs(actual - expected)).Max()
            : 0;
        var maximumY = _horizontalGuides.Count == defaultHorizontal.Count
            ? _horizontalGuides.Zip(defaultHorizontal, static (actual, expected) => Math.Abs(actual - expected)).Max()
            : 0;
        GridStatusText.Text = _printedRectified is null
            ? "等待导入打印过原始测量格的报销单。"
            : maximumX < 0.01 && maximumY < 0.01
                ? "格线仍在原始位置；请逐条压住照片中的实测线。"
                : $"格线已调整：X 最大 {maximumX:0.00} mm，Y 最大 {maximumY:0.00} mm。不会产生旋转或斜切。";
        PrintVerificationButton.IsEnabled = _printedRectified is not null && _calibrationSaved;
    }

    private static void DrawImage(
        DrawingContext context,
        BitmapSource? image,
        Rect bounds,
        double opacity)
    {
        if (image is null)
        {
            return;
        }

        context.PushOpacity(opacity);
        context.DrawImage(image, bounds);
        context.Pop();
    }

    private void UpdateImageStatusTexts()
    {
        BlankStatusText.Text = BuildImageStatus(_blankReference, _blankRectified, "空白报销单");
        PrintedStatusText.Text = BuildImageStatus(_printedReference, _printedRectified, "实测报销单");
        UpdateGridStatus();
    }

    private static string BuildImageStatus(
        CalibrationImageReference? reference,
        BitmapSource? rectified,
        string label)
    {
        if (reference is null)
        {
            return $"尚未导入{label}";
        }

        if (!File.Exists(reference.Path))
        {
            return $"{Path.GetFileName(reference.Path)}（缓存文件不存在）";
        }

        return rectified is null
            ? $"{Path.GetFileName(reference.Path)}（四角尚未拉正）"
            : $"{Path.GetFileName(reference.Path)} / 四角已拉正 / 旋转 {reference.RotationDegrees}°";
    }

    private void ApplyCalibration(
        ApplicationSettings settings,
        ReimbursementFormCalibration calibration)
    {
        settings.ReimbursementFormWidthMm = calibration.WidthMillimeters;
        settings.ReimbursementFormHeightMm = calibration.HeightMillimeters;
        settings.ReimbursementFormOffsetXmm = calibration.OffsetXMillimeters;
        settings.ReimbursementFormOffsetYmm = calibration.OffsetYMillimeters;
        settings.ReimbursementFormScale = calibration.Scale;
        settings.ReimbursementFormFieldOffsets = _fieldAdjustments
            .Where(static item => Math.Abs(item.OffsetXMillimeters) > 0.0001 ||
                                  Math.Abs(item.OffsetYMillimeters) > 0.0001)
            .Select(static item => new ReimbursementFormFieldOffsetSetting
            {
                FieldKey = item.Key,
                OffsetXmm = item.OffsetXMillimeters,
                OffsetYmm = item.OffsetYMillimeters,
            })
            .ToList();
        settings.ReimbursementFormObservedVerticalGuidePositionsMm = _verticalGuides.ToList();
        settings.ReimbursementFormObservedHorizontalGuidePositionsMm = _horizontalGuides.ToList();
        ApplyReference(settings, _blankReference, ImageSlot.Blank);
        ApplyReference(settings, _printedReference, ImageSlot.Printed);
    }

    private static void ApplyReference(
        ApplicationSettings settings,
        CalibrationImageReference? reference,
        ImageSlot slot)
    {
        var corners = reference?.Corners
            .Select(static point => new CalibrationImageCornerSetting { X = point.X, Y = point.Y })
            .ToList() ?? [];
        if (slot == ImageSlot.Blank)
        {
            settings.ReimbursementFormBlankBackgroundPath = reference?.Path;
            settings.ReimbursementFormBlankBackgroundRotationDegrees = reference?.RotationDegrees ?? 0;
            settings.ReimbursementFormBlankBackgroundCorners = corners;
        }
        else
        {
            settings.ReimbursementFormPrintedCalibrationBackgroundPath = reference?.Path;
            settings.ReimbursementFormPrintedCalibrationBackgroundRotationDegrees = reference?.RotationDegrees ?? 0;
            settings.ReimbursementFormPrintedCalibrationBackgroundCorners = corners;
        }
    }

    private bool TryReadCalibration(
        out ReimbursementFormCalibration calibration,
        out string error)
    {
        calibration = default!;
        if (!TryReadPaperSize(out var width, out var height, out error))
        {
            return false;
        }

        if (!TryParseDouble(OffsetXBox.Text, out var offsetX) || offsetX is < -100 or > 100)
        {
            error = "整体横向偏移必须是 -100–100 mm。";
            return false;
        }

        if (!TryParseDouble(OffsetYBox.Text, out var offsetY) || offsetY is < -100 or > 100)
        {
            error = "整体纵向偏移必须是 -100–100 mm。";
            return false;
        }

        if (!TryParseDouble(ScaleBox.Text, out var scale) || scale is < 0.5 or > 2)
        {
            error = "整体缩放必须是 0.5–2。";
            return false;
        }

        var grid = new ReimbursementPrintGridCalibration(_verticalGuides, _horizontalGuides);
        if (!ReimbursementFormRenderService.IsValidPrintGrid(grid, width, height))
        {
            error = "1–6 / A–F 格线必须保持顺序，且相邻线至少相距 2 mm。";
            return false;
        }

        var fieldOffsets = _fieldAdjustments
            .Where(static item => Math.Abs(item.OffsetXMillimeters) > 0.0001 ||
                                  Math.Abs(item.OffsetYMillimeters) > 0.0001)
            .ToDictionary(
                static item => item.Key,
                static item => new ReimbursementFieldOffset(
                    item.OffsetXMillimeters,
                    item.OffsetYMillimeters),
                StringComparer.Ordinal);
        calibration = new ReimbursementFormCalibration(
            width,
            height,
            offsetX,
            offsetY,
            scale,
            fieldOffsets,
            grid);
        error = string.Empty;
        return true;
    }

    private bool TryReadPaperSize(out double width, out double height, out string error)
    {
        width = 0;
        height = 0;
        if (!TryParseDouble(WidthBox.Text, out width) || width is < 50 or > 500)
        {
            error = "纸张宽度必须是 50–500 mm。";
            return false;
        }

        if (!TryParseDouble(HeightBox.Text, out height) || height is < 50 or > 500)
        {
            error = "纸张高度必须是 50–500 mm。";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static CalibrationImageReference? CreateReference(
        string? path,
        int rotationDegrees,
        IReadOnlyList<CalibrationImageCornerSetting>? savedCorners)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var corners = (savedCorners ?? [])
            .Select(static point => new Point(point.X, point.Y))
            .ToArray();
        if (!CalibrationImageRegistrationService.AreCornersValid(corners))
        {
            corners = CalibrationImageRegistrationService.DefaultCorners.ToArray();
        }

        return new CalibrationImageReference(
            path,
            CalibrationImageRegistrationService.NormalizeRotation(rotationDegrees),
            corners);
    }

    private CalibrationImageReference? GetReference(ImageSlot slot) =>
        slot == ImageSlot.Blank ? _blankReference : _printedReference;

    private void SetReference(ImageSlot slot, CalibrationImageReference? reference)
    {
        if (slot == ImageSlot.Blank)
        {
            _blankReference = reference;
        }
        else
        {
            _printedReference = reference;
        }
    }

    private static bool TryParseDouble(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private void ShowError(string message, string title) =>
        MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;

    public sealed class FieldAdjustmentItem
    {
        public FieldAdjustmentItem(
            ReimbursementFormFieldDefinition definition,
            double offsetXMillimeters,
            double offsetYMillimeters)
        {
            Definition = definition;
            OffsetXMillimeters = offsetXMillimeters;
            OffsetYMillimeters = offsetYMillimeters;
        }

        public ReimbursementFormFieldDefinition Definition { get; }

        public string Key => Definition.Key;

        public string Label => Definition.Label;

        public double OffsetXMillimeters { get; set; }

        public double OffsetYMillimeters { get; set; }
    }

    private sealed record GuideLineItem(GuideAxis Axis, int Index, string Label);

    private enum GuideAxis
    {
        Vertical,
        Horizontal,
    }

    private enum ImageSlot
    {
        Blank,
        Printed,
    }

    private enum PreviewMode
    {
        Blank,
        Printed,
        Compare,
    }
}
