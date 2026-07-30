using System.Text.RegularExpressions;

namespace PaperCraft.App.Services.Intelligence;

public static partial class DiagnosticRedactor
{
    private const string Mask = "***";

    private static readonly HashSet<string> SensitiveHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "Proxy-Authorization",
        "X-Api-Key",
        "Api-Key",
        "X-TC-Token",
        "X-TC-SecretId",
        "X-TC-SecretKey",
        "Cookie",
        "Set-Cookie",
    };

    public static string Redact(string? value, params string?[] sensitiveValues)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? string.Empty;
        }

        var redacted = HeaderSecretRegex().Replace(value, match => $"{match.Groups["prefix"].Value}{Mask}");
        redacted = JsonSecretRegex().Replace(redacted, match => $"{match.Groups["prefix"].Value}{Mask}");
        redacted = QuerySecretRegex().Replace(redacted, match => $"{match.Groups["prefix"].Value}{Mask}");

        foreach (var sensitiveValue in sensitiveValues)
        {
            if (!string.IsNullOrEmpty(sensitiveValue))
            {
                redacted = redacted.Replace(sensitiveValue, Mask, StringComparison.Ordinal);
            }
        }

        return redacted;
    }

    public static IReadOnlyDictionary<string, string> RedactHeaders(
        IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        return headers.ToDictionary(
            static header => header.Key,
            header => SensitiveHeaderNames.Contains(header.Key)
                ? Mask
                : Redact(string.Join(", ", header.Value)),
            StringComparer.OrdinalIgnoreCase);
    }

    [GeneratedRegex(
        """(?<prefix>["']?(?:api[-_]?key|access[-_]?token|secret(?:[-_]?(?:id|key))?|password|authorization|x-api-key)["']?\s*[:=]\s*["']?)[^"',\s}&]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JsonSecretRegex();

    [GeneratedRegex(
        """(?<prefix>\b(?:Bearer|Basic)\s+)[A-Za-z0-9+/_.~=-]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderSecretRegex();

    [GeneratedRegex(
        """(?<prefix>[?&](?:api[-_]?key|access[-_]?token|secret(?:[-_]?(?:id|key))?|password)=)[^&#\s]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuerySecretRegex();
}
