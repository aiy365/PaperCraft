using System.Text.Json.Serialization;

namespace PaperCraft.Core;

public static class UnitConversion
{
    public const double MillimetersPerInch = 25.4;
    public const double DipsPerInch = 96.0;

    public static double MillimetersToDip(double millimeters)
    {
        EnsureFinite(millimeters, nameof(millimeters));
        return millimeters * DipsPerInch / MillimetersPerInch;
    }

    public static double DipToMillimeters(double dip)
    {
        EnsureFinite(dip, nameof(dip));
        return dip * MillimetersPerInch / DipsPerInch;
    }

    private static void EnsureFinite(double value, string parameterName)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(parameterName, "The value must be finite.");
        }
    }
}

public readonly record struct SizeMm
{
    [JsonConstructor]
    public SizeMm(double width, double height)
    {
        DomainValidation.EnsurePositiveFinite(width, nameof(width));
        DomainValidation.EnsurePositiveFinite(height, nameof(height));
        Width = width;
        Height = height;
    }

    public double Width { get; }

    public double Height { get; }
}

public readonly record struct ThicknessMm
{
    [JsonConstructor]
    public ThicknessMm(double left, double top, double right, double bottom)
    {
        DomainValidation.EnsureNonNegativeFinite(left, nameof(left));
        DomainValidation.EnsureNonNegativeFinite(top, nameof(top));
        DomainValidation.EnsureNonNegativeFinite(right, nameof(right));
        DomainValidation.EnsureNonNegativeFinite(bottom, nameof(bottom));
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public double Left { get; }

    public double Top { get; }

    public double Right { get; }

    public double Bottom { get; }

    public static ThicknessMm Uniform(double value) => new(value, value, value, value);

    public static ThicknessMm Zero { get; } = new(0, 0, 0, 0);
}

public readonly record struct RectMm
{
    [JsonConstructor]
    public RectMm(double x, double y, double width, double height)
    {
        DomainValidation.EnsureFinite(x, nameof(x));
        DomainValidation.EnsureFinite(y, nameof(y));
        DomainValidation.EnsurePositiveFinite(width, nameof(width));
        DomainValidation.EnsurePositiveFinite(height, nameof(height));
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double X { get; }

    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    [JsonIgnore]
    public double Right => X + Width;

    [JsonIgnore]
    public double Bottom => Y + Height;

    public bool Contains(RectMm other, double tolerance = 0.000_001)
    {
        DomainValidation.EnsureNonNegativeFinite(tolerance, nameof(tolerance));
        return other.X >= X - tolerance
            && other.Y >= Y - tolerance
            && other.Right <= Right + tolerance
            && other.Bottom <= Bottom + tolerance;
    }

    public RectMm Deflate(ThicknessMm thickness)
    {
        var width = Width - thickness.Left - thickness.Right;
        var height = Height - thickness.Top - thickness.Bottom;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("The margins leave no usable area.");
        }

        return new RectMm(
            X + thickness.Left,
            Y + thickness.Top,
            width,
            height);
    }
}

internal static class DomainValidation
{
    public static void EnsureFinite(double value, string parameterName)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(parameterName, "The value must be finite.");
        }
    }

    public static void EnsurePositiveFinite(double value, string parameterName)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "The value must be finite and greater than zero.");
        }
    }

    public static void EnsureNonNegativeFinite(double value, string parameterName)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "The value must be finite and non-negative.");
        }
    }

    public static string EnsureNotBlank(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("The value cannot be blank.", parameterName);
        }

        return value;
    }

    public static string? EnsureOptionalText(string? value, string parameterName)
    {
        if (value is not null && string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(
                "The value must be null or contain non-whitespace text.",
                parameterName);
        }

        return value;
    }
}
