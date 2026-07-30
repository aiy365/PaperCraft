using System.Net;
using System.Net.Http;
using System.Text.Json;
using PaperCraft.App.Services.Intelligence;

namespace PaperCraft.Tests.Intelligence;

public sealed class TencentOcrTests
{
    [Fact]
    public void Tc3Signer_ProducesStableHmacSignature()
    {
        var authorization = TencentTc3Signer.CreateAuthorization(
            "test-id",
            "test-secret",
            "ocr",
            "ocr.tencentcloudapi.com",
            "GeneralAccurateOCR",
            "application/json; charset=utf-8",
            """{"ImageBase64":"AQID"}""",
            1_551_113_065);

        Assert.Equal(
            "TC3-HMAC-SHA256 Credential=test-id/2019-02-25/ocr/tc3_request, " +
            "SignedHeaders=content-type;host;x-tc-action, " +
            "Signature=a9d851db5904a2ccb6c79669b384d99b18d9e76c59faef990e8560ad81dca60f",
            authorization);
    }

    [Fact]
    public async Task GeneralAccurateOcr_SignsRequestAndParsesTextLines()
    {
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(new Uri("https://ocr.tencentcloudapi.com/"), request.RequestUri);
            Assert.Equal(
                "GeneralAccurateOCR",
                Assert.Single(request.Headers.GetValues("X-TC-Action")));
            Assert.Equal("1551113065", Assert.Single(request.Headers.GetValues("X-TC-Timestamp")));
            Assert.StartsWith(
                "TC3-HMAC-SHA256 Credential=test-id/2019-02-25/ocr/tc3_request",
                Assert.Single(request.Headers.GetValues("Authorization")),
                StringComparison.Ordinal);

            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(
                Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                body.RootElement.GetProperty("ImageBase64").GetString());

            return FakeHttpMessageHandler.JsonResponse(
                """
                {
                  "Response": {
                    "TextDetections": [
                      { "DetectedText": "第一页" },
                      { "DetectedText": "第二行" }
                    ],
                    "RequestId": "ocr-request"
                  }
                }
                """);
        });
        using var httpClient = new HttpClient(handler);
        var recognizer = new TencentOcrRecognizer(
            httpClient,
            ProviderProfiles.TencentGeneralAccurateOcr("tencent"),
            new TencentCredentials("test-id", "test-secret"),
            new FixedTimeProvider(1_551_113_065));

        var result = await recognizer.RecognizeAsync(new OcrInput(2, 3, [1, 2, 3]));

        Assert.Equal(2, result.PageNumber);
        Assert.Equal(3, result.SlotNumber);
        Assert.Equal($"第一页{Environment.NewLine}第二行", result.Text);
        Assert.Equal("ocr-request", result.RequestId);
    }

    [Fact]
    public async Task GeneralInvoiceOcr_ParsesStructuredInvoiceAsReadableText()
    {
        var handler = new FakeHttpMessageHandler(async (request, cancellationToken) =>
        {
            Assert.Equal(
                "RecognizeGeneralInvoice",
                Assert.Single(request.Headers.GetValues("X-TC-Action")));
            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.True(body.RootElement.GetProperty("EnablePdf").GetBoolean());
            Assert.False(body.RootElement.GetProperty("EnableMultiplePage").GetBoolean());

            return FakeHttpMessageHandler.JsonResponse(
                """
                {
                  "Response": {
                    "MixedInvoiceItems": [{
                      "TypeDescription": "增值税发票",
                      "SubTypeDescription": "增值税专用发票",
                      "SingleInvoiceInfos": {
                        "VatSpecialInvoice": {
                          "Buyer": "示例公司",
                          "Total": "100.00",
                          "Polygon": { "X": 1 }
                        }
                      }
                    }],
                    "RequestId": "invoice-request"
                  }
                }
                """);
        });
        using var httpClient = new HttpClient(handler);
        var recognizer = new TencentOcrRecognizer(
            httpClient,
            ProviderProfiles.TencentGeneralInvoiceOcr("tencent"),
            new TencentCredentials("test-id", "test-secret"),
            new FixedTimeProvider(1_551_113_065));

        var result = await recognizer.RecognizeAsync(new OcrInput(1, 1, [4, 5, 6]));

        Assert.Contains("增值税专用发票", result.Text, StringComparison.Ordinal);
        Assert.Contains("Buyer: 示例公司", result.Text, StringComparison.Ordinal);
        Assert.Contains("Total: 100.00", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Polygon", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TencentOcr_HonorsCallerCancellation()
    {
        var handler = new FakeHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return FakeHttpMessageHandler.JsonResponse("{}");
        });
        using var httpClient = new HttpClient(handler);
        var recognizer = new TencentOcrRecognizer(
            httpClient,
            ProviderProfiles.TencentGeneralAccurateOcr("tencent"),
            new TencentCredentials("test-id", "test-secret"));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            recognizer.RecognizeAsync(
                new OcrInput(1, 1, [1]),
                cancellation.Token));
    }

    private sealed class FixedTimeProvider(long unixTimestamp) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            DateTimeOffset.FromUnixTimeSeconds(unixTimestamp);
    }
}
