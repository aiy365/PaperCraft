using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PaperCraft.App.Services.Intelligence;

public static class TencentTc3Signer
{
    private const string Algorithm = "TC3-HMAC-SHA256";
    private const string SignedHeaders = "content-type;host;x-tc-action";

    public static string CreateAuthorization(
        string secretId,
        string secretKey,
        string service,
        string host,
        string action,
        string contentType,
        string payload,
        long unixTimestamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentNullException.ThrowIfNull(payload);

        var timestamp = unixTimestamp.ToString(CultureInfo.InvariantCulture);
        var date = DateTimeOffset
            .FromUnixTimeSeconds(unixTimestamp)
            .UtcDateTime
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var canonicalHeaders =
            $"content-type:{contentType.Trim().ToLowerInvariant()}\n" +
            $"host:{host.Trim().ToLowerInvariant()}\n" +
            $"x-tc-action:{action.Trim().ToLowerInvariant()}\n";
        var canonicalRequest =
            $"POST\n/\n\n{canonicalHeaders}\n{SignedHeaders}\n{Sha256Hex(payload)}";
        var credentialScope = $"{date}/{service}/tc3_request";
        var stringToSign =
            $"{Algorithm}\n{timestamp}\n{credentialScope}\n{Sha256Hex(canonicalRequest)}";

        var secretDate = HmacSha256(Encoding.UTF8.GetBytes($"TC3{secretKey}"), date);
        var secretService = HmacSha256(secretDate, service);
        var secretSigning = HmacSha256(secretService, "tc3_request");
        var signatureBytes = HmacSha256(secretSigning, stringToSign);

        try
        {
            var signature = Convert.ToHexStringLower(signatureBytes);
            return $"{Algorithm} Credential={secretId}/{credentialScope}, " +
                   $"SignedHeaders={SignedHeaders}, Signature={signature}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretDate);
            CryptographicOperations.ZeroMemory(secretService);
            CryptographicOperations.ZeroMemory(secretSigning);
            CryptographicOperations.ZeroMemory(signatureBytes);
        }
    }

    private static byte[] HmacSha256(byte[] key, string value) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value));

    private static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
