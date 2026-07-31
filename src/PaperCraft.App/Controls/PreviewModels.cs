using System.Windows.Media.Imaging;
using PaperCraft.Core;

namespace PaperCraft.App.Controls;

public sealed record PreviewSlotModel(
    int Index,
    RectMm Bounds,
    Guid? AssetId,
    BitmapSource? Image,
    FitMode FitMode,
    int RotationDegrees,
    ImageCrop Crop,
    string Label);

public sealed record PaperPreviewModel(
    SizeMm PaperSize,
    RectMm? PrintableArea,
    bool FullSheetMode,
    IReadOnlyList<PreviewSlotModel> Slots);
