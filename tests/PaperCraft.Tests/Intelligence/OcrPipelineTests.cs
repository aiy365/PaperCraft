using PaperCraft.App.Services.Intelligence;

namespace PaperCraft.Tests.Intelligence;

public sealed class OcrPipelineTests
{
    [Fact]
    public async Task Pipeline_OrdersAndConcatenatesResultsByPageThenSlot()
    {
        var recognizer = new EchoRecognizer();
        var inputs = new[]
        {
            new OcrInput(2, 1, [21]),
            new OcrInput(1, 2, [12]),
            new OcrInput(1, 1, [11]),
        };

        var result = await new OcrPipeline().RecognizeAsync(recognizer, inputs);

        Assert.Collection(
            result.Segments,
            segment => Assert.Equal((1, 1), (segment.PageNumber, segment.SlotNumber)),
            segment => Assert.Equal((1, 2), (segment.PageNumber, segment.SlotNumber)),
            segment => Assert.Equal((2, 1), (segment.PageNumber, segment.SlotNumber)));
        Assert.Equal(
            string.Join(
                $"{Environment.NewLine}{Environment.NewLine}",
                "page 1 slot 1",
                "page 1 slot 2",
                "page 2 slot 1"),
            result.Text);
    }

    private sealed class EchoRecognizer : IOcrRecognizer
    {
        public Task<OcrSegmentResult> RecognizeAsync(
            OcrInput input,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OcrSegmentResult(
                input.PageNumber,
                input.SlotNumber,
                $"page {input.PageNumber} slot {input.SlotNumber}"));
    }
}
