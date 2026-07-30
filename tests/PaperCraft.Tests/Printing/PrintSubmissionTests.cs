using PaperCraft.App.Services.Printing;
using System.Printing;
using System.Windows.Documents;

namespace PaperCraft.Tests.Printing;

public sealed class PrintSubmissionTests
{
    [Fact]
    public async Task SubmitAsync_ReportsOnlyQueueSubmission_WhenWritingCompletesSuccessfully()
    {
        var writer = new FakePrintDocumentWriter(
            instance => instance.Complete(cancelled: false, error: null));
        var service = new WpfPrintJobService(new FakeWriterFactory(writer));

        var result = await service.SubmitAsync(
            "Fake printer",
            new PrintTicket(),
            new StubPaginator());

        Assert.Equal(PrintSubmissionStatus.SubmittedToQueue, result.Status);
        Assert.Contains("does not confirm", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, writer.WriteCount);
        Assert.True(writer.Disposed);
    }

    [Fact]
    public async Task SubmitAsync_ReportsWriterFailure_WithoutClaimingSubmission()
    {
        var writer = new FakePrintDocumentWriter(
            instance => instance.Complete(
                cancelled: false,
                error: new InvalidOperationException("driver failed")));
        var service = new WpfPrintJobService(new FakeWriterFactory(writer));

        var result = await service.SubmitAsync(
            "Fake printer",
            new PrintTicket(),
            new StubPaginator());

        Assert.Equal(PrintSubmissionStatus.FailedToSubmit, result.Status);
        Assert.False(result.IsSubmittedToQueue);
        Assert.Contains("driver failed", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubmitAsync_DoesNotCreateWriter_WhenAlreadyCancelled()
    {
        var factory = new FakeWriterFactory(
            new FakePrintDocumentWriter(_ => throw new InvalidOperationException()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await new WpfPrintJobService(factory).SubmitAsync(
            "Fake printer",
            new PrintTicket(),
            new StubPaginator(),
            cancellation.Token);

        Assert.Equal(PrintSubmissionStatus.Cancelled, result.Status);
        Assert.Equal(0, factory.CreateCount);
    }

    [Fact]
    public async Task SubmitAsync_CancelsAnInProgressWriter_WithoutClaimingSubmission()
    {
        var writer = new FakePrintDocumentWriter(_ => { });
        var service = new WpfPrintJobService(new FakeWriterFactory(writer));
        using var cancellation = new CancellationTokenSource();

        var submission = service.SubmitAsync(
            "Fake printer",
            new PrintTicket(),
            new StubPaginator(),
            cancellation.Token);
        cancellation.Cancel();

        var result = await submission.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(PrintSubmissionStatus.Cancelled, result.Status);
        Assert.False(result.IsSubmittedToQueue);
        Assert.Equal(1, writer.CancelCount);
    }

    private sealed class FakeWriterFactory : IPrintDocumentWriterFactory
    {
        private readonly IPrintDocumentWriter _writer;

        public FakeWriterFactory(IPrintDocumentWriter writer)
        {
            _writer = writer;
        }

        public int CreateCount { get; private set; }

        public IPrintDocumentWriter Create(string queueName)
        {
            CreateCount++;
            return _writer;
        }
    }

    private sealed class FakePrintDocumentWriter : IPrintDocumentWriter
    {
        private readonly Action<FakePrintDocumentWriter> _onWrite;

        public FakePrintDocumentWriter(Action<FakePrintDocumentWriter> onWrite)
        {
            _onWrite = onWrite;
        }

        public event EventHandler<PrintWriterCompletedEventArgs>? WritingCompleted;

        public int WriteCount { get; private set; }

        public bool Disposed { get; private set; }

        public int CancelCount { get; private set; }

        public void WriteAsync(DocumentPaginator paginator, PrintTicket ticket)
        {
            WriteCount++;
            _onWrite(this);
        }

        public void CancelAsync()
        {
            CancelCount++;
            Complete(cancelled: true, error: null);
        }

        public void Complete(bool cancelled, Exception? error)
        {
            WritingCompleted?.Invoke(this, new PrintWriterCompletedEventArgs(cancelled, error));
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }

    private sealed class StubPaginator : DocumentPaginator
    {
        public override bool IsPageCountValid => true;

        public override int PageCount => 1;

        public override System.Windows.Size PageSize { get; set; } = new(100, 100);

        public override IDocumentPaginatorSource Source => null!;

        public override DocumentPage GetPage(int pageNumber)
        {
            return DocumentPage.Missing;
        }
    }
}
