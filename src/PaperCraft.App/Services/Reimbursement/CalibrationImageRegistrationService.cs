using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PaperCraft.App.Services.Reimbursement;

public sealed record CalibrationImageReference(
    string Path,
    int RotationDegrees,
    IReadOnlyList<Point> Corners);

public sealed class CalibrationImageRegistrationService
{
    private const double SingularTolerance = 0.000_000_001;

    public static IReadOnlyList<Point> DefaultCorners { get; } =
    [
        new(0.02, 0.02),
        new(0.98, 0.02),
        new(0.98, 0.98),
        new(0.02, 0.98),
    ];

    public BitmapSource LoadOrientedBitmap(string path, int rotationDegrees)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        BitmapSource bitmap = decoder.Frames[0];
        var normalizedRotation = NormalizeRotation(rotationDegrees);
        if (normalizedRotation != 0)
        {
            bitmap = new TransformedBitmap(bitmap, new RotateTransform(normalizedRotation));
        }

        if (bitmap.CanFreeze)
        {
            bitmap.Freeze();
        }

        return bitmap;
    }

    public BitmapSource Rectify(
        CalibrationImageReference reference,
        double paperWidthMillimeters,
        double paperHeightMillimeters,
        int outputWidth = 1600)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!AreCornersValid(reference.Corners))
        {
            throw new ArgumentException("The four paper corners are invalid.", nameof(reference));
        }

        if (!double.IsFinite(paperWidthMillimeters) || paperWidthMillimeters <= 0 ||
            !double.IsFinite(paperHeightMillimeters) || paperHeightMillimeters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(paperWidthMillimeters));
        }

        if (outputWidth is < 320 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(outputWidth));
        }

        var source = LoadOrientedBitmap(reference.Path, reference.RotationDegrees);
        var converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var sourceStride = checked(converted.PixelWidth * 4);
        var sourcePixels = new byte[checked(sourceStride * converted.PixelHeight)];
        converted.CopyPixels(sourcePixels, sourceStride, 0);

        var outputHeight = Math.Clamp(
            (int)Math.Round(outputWidth * paperHeightMillimeters / paperWidthMillimeters),
            1,
            4096);
        var destinationStride = checked(outputWidth * 4);
        var destinationPixels = new byte[checked(destinationStride * outputHeight)];
        FillWhite(destinationPixels);

        var sourceCorners = reference.Corners
            .Select(point => new Point(
                point.X * (converted.PixelWidth - 1),
                point.Y * (converted.PixelHeight - 1)))
            .ToArray();
        var destinationCorners = new[]
        {
            new Point(0, 0),
            new Point(outputWidth - 1, 0),
            new Point(outputWidth - 1, outputHeight - 1),
            new Point(0, outputHeight - 1),
        };
        if (!TryCreateHomography(destinationCorners, sourceCorners, out var homography))
        {
            throw new InvalidOperationException("无法根据所选纸张四角完成透视校正。");
        }

        for (var y = 0; y < outputHeight; y++)
        {
            for (var x = 0; x < outputWidth; x++)
            {
                var denominator = (homography[6] * x) + (homography[7] * y) + 1;
                if (Math.Abs(denominator) < SingularTolerance)
                {
                    continue;
                }

                var sourceX = ((homography[0] * x) + (homography[1] * y) + homography[2]) /
                              denominator;
                var sourceY = ((homography[3] * x) + (homography[4] * y) + homography[5]) /
                              denominator;
                SampleBilinear(
                    sourcePixels,
                    sourceStride,
                    converted.PixelWidth,
                    converted.PixelHeight,
                    sourceX,
                    sourceY,
                    destinationPixels,
                    (y * destinationStride) + (x * 4));
            }
        }

        var result = BitmapSource.Create(
            outputWidth,
            outputHeight,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            destinationPixels,
            destinationStride);
        result.Freeze();
        return result;
    }

    public static bool AreCornersValid(IReadOnlyList<Point>? corners)
    {
        if (corners is null || corners.Count != 4 ||
            corners.Any(static point =>
                !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
                point.X is < 0 or > 1 || point.Y is < 0 or > 1))
        {
            return false;
        }

        var signedArea = 0d;
        for (var index = 0; index < corners.Count; index++)
        {
            var current = corners[index];
            var next = corners[(index + 1) % corners.Count];
            signedArea += (current.X * next.Y) - (next.X * current.Y);
        }

        if (signedArea < 0.02)
        {
            return false;
        }

        for (var index = 0; index < corners.Count; index++)
        {
            var previous = corners[(index + 3) % corners.Count];
            var current = corners[index];
            var next = corners[(index + 1) % corners.Count];
            var cross = ((current.X - previous.X) * (next.Y - current.Y)) -
                        ((current.Y - previous.Y) * (next.X - current.X));
            if (cross <= 0.0001)
            {
                return false;
            }
        }

        return true;
    }

    public static string CopyToAppData(string sourcePath, string logicalName)
    {
        var sourceFullPath = Path.GetFullPath(sourcePath);
        var extension = Path.GetExtension(sourceFullPath);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".png";
        }

        var targetDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PaperCraft",
            "calibration-images");
        Directory.CreateDirectory(targetDirectory);
        var safeLogicalName = string.Concat(
            logicalName.Where(static character => char.IsLetterOrDigit(character) || character == '-'));
        var targetPath = Path.GetFullPath(Path.Combine(
            targetDirectory,
            $"{safeLogicalName}{extension.ToLowerInvariant()}"));
        if (!string.Equals(sourceFullPath, targetPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sourceFullPath, targetPath, overwrite: true);
        }

        return targetPath;
    }

    public static int NormalizeRotation(int rotationDegrees)
    {
        var normalized = rotationDegrees % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }

    private static void FillWhite(byte[] pixels)
    {
        for (var index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = 255;
            pixels[index + 1] = 255;
            pixels[index + 2] = 255;
            pixels[index + 3] = 255;
        }
    }

    private static void SampleBilinear(
        byte[] source,
        int sourceStride,
        int sourceWidth,
        int sourceHeight,
        double x,
        double y,
        byte[] destination,
        int destinationOffset)
    {
        if (x < 0 || y < 0 || x > sourceWidth - 1 || y > sourceHeight - 1)
        {
            return;
        }

        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        var x1 = Math.Min(x0 + 1, sourceWidth - 1);
        var y1 = Math.Min(y0 + 1, sourceHeight - 1);
        var xWeight = x - x0;
        var yWeight = y - y0;
        var topLeft = (y0 * sourceStride) + (x0 * 4);
        var topRight = (y0 * sourceStride) + (x1 * 4);
        var bottomLeft = (y1 * sourceStride) + (x0 * 4);
        var bottomRight = (y1 * sourceStride) + (x1 * 4);
        for (var channel = 0; channel < 4; channel++)
        {
            var top = (source[topLeft + channel] * (1 - xWeight)) +
                      (source[topRight + channel] * xWeight);
            var bottom = (source[bottomLeft + channel] * (1 - xWeight)) +
                         (source[bottomRight + channel] * xWeight);
            destination[destinationOffset + channel] = (byte)Math.Clamp(
                Math.Round((top * (1 - yWeight)) + (bottom * yWeight)),
                0,
                255);
        }
    }

    private static bool TryCreateHomography(
        IReadOnlyList<Point> from,
        IReadOnlyList<Point> to,
        out double[] coefficients)
    {
        var matrix = new double[8, 8];
        var values = new double[8];
        for (var index = 0; index < 4; index++)
        {
            var x = from[index].X;
            var y = from[index].Y;
            var targetX = to[index].X;
            var targetY = to[index].Y;
            var row = index * 2;
            matrix[row, 0] = x;
            matrix[row, 1] = y;
            matrix[row, 2] = 1;
            matrix[row, 6] = -targetX * x;
            matrix[row, 7] = -targetX * y;
            values[row] = targetX;
            matrix[row + 1, 3] = x;
            matrix[row + 1, 4] = y;
            matrix[row + 1, 5] = 1;
            matrix[row + 1, 6] = -targetY * x;
            matrix[row + 1, 7] = -targetY * y;
            values[row + 1] = targetY;
        }

        return TrySolveLinearSystem(matrix, values, out coefficients);
    }

    private static bool TrySolveLinearSystem(
        double[,] matrix,
        double[] values,
        out double[] solution)
    {
        var size = values.Length;
        var augmented = new double[size, size + 1];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                augmented[row, column] = matrix[row, column];
            }

            augmented[row, size] = values[row];
        }

        for (var pivot = 0; pivot < size; pivot++)
        {
            var pivotRow = pivot;
            for (var row = pivot + 1; row < size; row++)
            {
                if (Math.Abs(augmented[row, pivot]) > Math.Abs(augmented[pivotRow, pivot]))
                {
                    pivotRow = row;
                }
            }

            if (Math.Abs(augmented[pivotRow, pivot]) < SingularTolerance)
            {
                solution = [];
                return false;
            }

            if (pivotRow != pivot)
            {
                for (var column = pivot; column <= size; column++)
                {
                    (augmented[pivot, column], augmented[pivotRow, column]) =
                        (augmented[pivotRow, column], augmented[pivot, column]);
                }
            }

            var divisor = augmented[pivot, pivot];
            for (var column = pivot; column <= size; column++)
            {
                augmented[pivot, column] /= divisor;
            }

            for (var row = 0; row < size; row++)
            {
                if (row == pivot)
                {
                    continue;
                }

                var factor = augmented[row, pivot];
                for (var column = pivot; column <= size; column++)
                {
                    augmented[row, column] -= factor * augmented[pivot, column];
                }
            }
        }

        solution = new double[size];
        for (var index = 0; index < size; index++)
        {
            solution[index] = augmented[index, size];
        }

        return true;
    }
}
