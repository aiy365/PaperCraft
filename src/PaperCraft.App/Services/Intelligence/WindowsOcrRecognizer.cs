using System.IO;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace PaperCraft.App.Services.Intelligence;

public sealed class WindowsOcrRecognizer : IOcrRecognizer
{
    private readonly OcrEngine _engine;
    private readonly int _timeoutSeconds;

    public WindowsOcrRecognizer(OcrProviderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Kind != OcrProviderKind.WindowsLocal)
        {
            throw new ArgumentException("A Windows local OCR profile is required.", nameof(profile));
        }

        _engine = CreateEngine(profile.LanguageTag) ??
                  throw new InvalidOperationException(
                      string.IsNullOrWhiteSpace(profile.LanguageTag)
                          ? "Windows 没有可用于当前用户语言的 OCR 引擎。"
                          : $"Windows OCR 不支持语言“{profile.LanguageTag}”。");
        _timeoutSeconds = profile.TimeoutSeconds > 0
            ? profile.TimeoutSeconds
            : throw new ArgumentOutOfRangeException(
                nameof(profile),
                "TimeoutSeconds must be positive.");
    }

    public async Task<OcrSegmentResult> RecognizeAsync(
        OcrInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));
        var operationToken = timeout.Token;

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(input.Content);
                await writer.StoreAsync().AsTask(operationToken).ConfigureAwait(false);
                await writer.FlushAsync().AsTask(operationToken).ConfigureAwait(false);
                writer.DetachStream();
            }

            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream)
                .AsTask(operationToken)
                .ConfigureAwait(false);
            using var bitmap = await decoder
                .GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                .AsTask(operationToken)
                .ConfigureAwait(false);

            if (bitmap.PixelWidth > OcrEngine.MaxImageDimension ||
                bitmap.PixelHeight > OcrEngine.MaxImageDimension)
            {
                throw new InvalidDataException(
                    $"图片尺寸超过 Windows OCR 的 {OcrEngine.MaxImageDimension} 像素限制。");
            }

            var result = await _engine
                .RecognizeAsync(bitmap)
                .AsTask(operationToken)
                .ConfigureAwait(false);
            var text = string.Join(
                Environment.NewLine,
                result.Lines
                    .Select(static line => line.Text)
                    .Where(static line => !string.IsNullOrWhiteSpace(line)));

            return new OcrSegmentResult(
                input.PageNumber,
                input.SlotNumber,
                text);
        }
        catch (OperationCanceledException exception) when (
            !cancellationToken.IsCancellationRequested &&
            timeout.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Windows OCR 请求在 {_timeoutSeconds} 秒后超时。",
                exception);
        }
    }

    private static OcrEngine? CreateEngine(string? languageTag)
    {
        if (string.IsNullOrWhiteSpace(languageTag))
        {
            return OcrEngine.TryCreateFromUserProfileLanguages();
        }

        try
        {
            return OcrEngine.TryCreateFromLanguage(new Language(languageTag));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
