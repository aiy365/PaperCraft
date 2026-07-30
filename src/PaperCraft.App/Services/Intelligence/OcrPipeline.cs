namespace PaperCraft.App.Services.Intelligence;

public sealed class OcrPipeline
{
    public async Task<OcrBatchResult> RecognizeAsync(
        IOcrRecognizer recognizer,
        IEnumerable<OcrInput> inputs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(inputs);

        var orderedInputs = inputs
            .OrderBy(static input => input.PageNumber)
            .ThenBy(static input => input.SlotNumber)
            .ToArray();

        var results = new List<OcrSegmentResult>(orderedInputs.Length);
        foreach (var input in orderedInputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await recognizer.RecognizeAsync(input, cancellationToken).ConfigureAwait(false));
        }

        return new OcrBatchResult(results, Compose(results));
    }

    public static string Compose(IEnumerable<OcrSegmentResult> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        return string.Join(
            $"{Environment.NewLine}{Environment.NewLine}",
            segments
                .OrderBy(static segment => segment.PageNumber)
                .ThenBy(static segment => segment.SlotNumber)
                .Select(static segment => segment.Text.Trim())
                .Where(static text => text.Length > 0));
    }
}
