using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace PaperCraft.App.Services.Intelligence;

public sealed class TencentOcrRecognizer : IOcrRecognizer
{
    private const string ApiVersion = "2018-11-19";
    private const string ContentType = "application/json; charset=utf-8";
    private const string Host = "ocr.tencentcloudapi.com";
    private const string Service = "ocr";
    private static readonly Uri Endpoint = new($"https://{Host}/", UriKind.Absolute);

    private readonly HttpClient _httpClient;
    private readonly OcrProviderProfile _profile;
    private readonly TencentCredentials _credentials;
    private readonly TimeProvider _timeProvider;

    public TencentOcrRecognizer(
        HttpClient httpClient,
        OcrProviderProfile profile,
        TencentCredentials credentials,
        TimeProvider? timeProvider = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _timeProvider = timeProvider ?? TimeProvider.System;

        if (profile.Kind is not (
            OcrProviderKind.TencentGeneralAccurate or
            OcrProviderKind.TencentGeneralInvoice))
        {
            throw new ArgumentException("A Tencent OCR profile is required.", nameof(profile));
        }

        if (profile.TimeoutSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(profile), "TimeoutSeconds must be positive.");
        }
    }

    public async Task<OcrSegmentResult> RecognizeAsync(
        OcrInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();

        var action = _profile.Kind == OcrProviderKind.TencentGeneralInvoice
            ? "RecognizeGeneralInvoice"
            : "GeneralAccurateOCR";
        var payload = CreatePayload(input, _profile.Kind);
        var timestamp = _timeProvider.GetUtcNow().ToUnixTimeSeconds();

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.Host = Host;
        request.Headers.TryAddWithoutValidation("X-TC-Action", action);
        request.Headers.TryAddWithoutValidation("X-TC-Version", ApiVersion);
        request.Headers.TryAddWithoutValidation(
            "X-TC-Timestamp",
            timestamp.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(_profile.Region))
        {
            request.Headers.TryAddWithoutValidation("X-TC-Region", _profile.Region);
        }

        if (!string.IsNullOrWhiteSpace(_credentials.SecurityToken))
        {
            request.Headers.TryAddWithoutValidation("X-TC-Token", _credentials.SecurityToken);
        }

        var authorization = TencentTc3Signer.CreateAuthorization(
            _credentials.SecretId,
            _credentials.SecretKey,
            Service,
            Host,
            action,
            ContentType,
            payload,
            timestamp);
        request.Headers.TryAddWithoutValidation("Authorization", authorization);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_profile.TimeoutSeconds));
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            var parsed = ParseResponse(body, _profile.Kind);

            if (!response.IsSuccessStatusCode || parsed.ErrorMessage is not null)
            {
                var message = parsed.ErrorMessage ??
                              $"腾讯 OCR 返回 HTTP {(int)response.StatusCode} ({response.StatusCode})。";
                throw new IntelligenceRequestException(
                    DiagnosticRedactor.Redact(
                        message,
                        _credentials.SecretId,
                        _credentials.SecretKey,
                        _credentials.SecurityToken),
                    response.StatusCode,
                    parsed.RequestId,
                    stopwatch.Elapsed);
            }

            if (string.IsNullOrWhiteSpace(parsed.Text))
            {
                throw new IntelligenceRequestException(
                    "腾讯 OCR 成功响应中没有可用文本。",
                    response.StatusCode,
                    parsed.RequestId,
                    stopwatch.Elapsed);
            }

            return new OcrSegmentResult(
                input.PageNumber,
                input.SlotNumber,
                parsed.Text.Trim(),
                parsed.RequestId);
        }
        catch (JsonException exception)
        {
            stopwatch.Stop();
            throw new IntelligenceRequestException(
                "腾讯 OCR 返回了无法解析的 JSON。",
                null,
                null,
                stopwatch.Elapsed,
                exception);
        }
        catch (OperationCanceledException exception) when (
            !cancellationToken.IsCancellationRequested &&
            timeout.IsCancellationRequested)
        {
            stopwatch.Stop();
            throw new TimeoutException(
                $"腾讯 OCR 请求在 {_profile.TimeoutSeconds.ToString(CultureInfo.InvariantCulture)} 秒后超时。",
                exception);
        }
    }

    private static string CreatePayload(OcrInput input, OcrProviderKind kind)
    {
        var body = new Dictionary<string, object?>
        {
            ["ImageBase64"] = Convert.ToBase64String(input.Content),
        };

        if (kind == OcrProviderKind.TencentGeneralInvoice)
        {
            body["EnablePdf"] = true;
            body["EnableMultiplePage"] = false;
        }

        return JsonSerializer.Serialize(body);
    }

    private static ParsedOcrResponse ParseResponse(string body, OcrProviderKind kind)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("Response", out var response) ||
            response.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Tencent response envelope is missing.");
        }

        var requestId = GetString(response, "RequestId");
        if (response.TryGetProperty("Error", out var error) &&
            error.ValueKind == JsonValueKind.Object)
        {
            var code = GetString(error, "Code");
            var message = GetString(error, "Message");
            return new ParsedOcrResponse(
                string.Empty,
                requestId,
                string.Join(": ", new[] { code, message }.Where(static value => !string.IsNullOrWhiteSpace(value))));
        }

        var text = kind == OcrProviderKind.TencentGeneralInvoice
            ? ParseInvoiceText(response)
            : ParseAccurateText(response);
        return new ParsedOcrResponse(text, requestId, null);
    }

    private static string ParseAccurateText(JsonElement response)
    {
        if (!response.TryGetProperty("TextDetections", out var detections) ||
            detections.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        return string.Join(
            Environment.NewLine,
            detections.EnumerateArray()
                .Select(static detection =>
                    GetString(detection, "DetectedText") ??
                    GetString(detection, "Description"))
                .Where(static text => !string.IsNullOrWhiteSpace(text)));
    }

    private static string ParseInvoiceText(JsonElement response)
    {
        if (!response.TryGetProperty("MixedInvoiceItems", out var invoices) ||
            invoices.ValueKind != JsonValueKind.Array)
        {
            return ParseAccurateText(response);
        }

        var invoiceBlocks = new List<string>();
        foreach (var invoice in invoices.EnumerateArray())
        {
            var lines = new List<string>();
            var description =
                GetString(invoice, "SubTypeDescription") ??
                GetString(invoice, "TypeDescription");
            if (!string.IsNullOrWhiteSpace(description))
            {
                lines.Add(description);
            }

            if (invoice.TryGetProperty("SingleInvoiceInfos", out var details))
            {
                FlattenInvoice(details, null, lines);
            }

            if (lines.Count > 0)
            {
                invoiceBlocks.Add(string.Join(Environment.NewLine, lines.Distinct(StringComparer.Ordinal)));
            }
        }

        return string.Join($"{Environment.NewLine}{Environment.NewLine}", invoiceBlocks);
    }

    private static void FlattenInvoice(JsonElement value, string? propertyName, List<string> lines)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    if (ShouldSkipInvoiceProperty(property.Name))
                    {
                        continue;
                    }

                    FlattenInvoice(property.Value, property.Name, lines);
                }

                break;

            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    FlattenInvoice(item, propertyName, lines);
                }

                break;

            case JsonValueKind.String:
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text) && propertyName is not null)
                {
                    lines.Add($"{propertyName}: {text.Trim()}");
                }

                break;

            case JsonValueKind.Number:
                if (propertyName is not null)
                {
                    lines.Add($"{propertyName}: {value.GetRawText()}");
                }

                break;
        }
    }

    private static bool ShouldSkipInvoiceProperty(string propertyName) =>
        propertyName.Contains("Image", StringComparison.OrdinalIgnoreCase) ||
        propertyName.Contains("Polygon", StringComparison.OrdinalIgnoreCase) ||
        propertyName.Contains("Coord", StringComparison.OrdinalIgnoreCase) ||
        propertyName.Equals("Angle", StringComparison.OrdinalIgnoreCase);

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed record ParsedOcrResponse(string Text, string? RequestId, string? ErrorMessage);
}
