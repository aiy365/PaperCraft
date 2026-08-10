using System.Text.Json;
using System.Text.Json.Serialization;

namespace PaperCraft.Core;

internal static class ProjectJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}

internal static class PackagePathValidation
{
    public static string EnsureAssetPath(string? path, string parameterName)
    {
        var value = DomainValidation.EnsureNotBlank(path, parameterName);
        if (value.Contains('\\', StringComparison.Ordinal)
            || value.StartsWith("/", StringComparison.Ordinal)
            || !value.StartsWith("assets/", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Package asset paths must use forward slashes and start with 'assets/'.",
                parameterName);
        }

        var segments = value.Split('/');
        if (segments.Any(segment => segment.Length == 0 || segment is "." or ".."))
        {
            throw new ArgumentException(
                "Package asset paths cannot contain empty, current, or parent segments.",
                parameterName);
        }

        return value;
    }
}
