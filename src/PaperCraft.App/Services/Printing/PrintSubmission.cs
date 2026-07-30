using System.Printing;
using System.Windows.Documents;
using System.Windows.Documents.Serialization;
using System.Windows.Xps;

namespace PaperCraft.App.Services.Printing;

public enum PrintSubmissionStatus
{
    SubmittedToQueue,
    Cancelled,
    UnsupportedPlatform,
    FailedToSubmit,
}

public sealed record PrintSubmissionResult(
    PrintSubmissionStatus Status,
    string Message)
{
    public bool IsSubmittedToQueue => Status == PrintSubmissionStatus.SubmittedToQueue;
}

public sealed class PrintWriterCompletedEventArgs : EventArgs
{
    public PrintWriterCompletedEventArgs(bool cancelled, Exception? error)
    {
        Cancelled = cancelled;
        Error = error;
    }

    public bool Cancelled { get; }

    public Exception? Error { get; }
}

public interface IPrintDocumentWriter : IDisposable
{
    event EventHandler<PrintWriterCompletedEventArgs>? WritingCompleted;

    void WriteAsync(DocumentPaginator paginator, PrintTicket ticket);

    void CancelAsync();
}

public interface IPrintDocumentWriterFactory
{
    IPrintDocumentWriter Create(string queueName);
}

public sealed class WpfPrintJobService
{
    private readonly IPrintDocumentWriterFactory _writerFactory;

    public WpfPrintJobService()
        : this(new WpfPrintDocumentWriterFactory())
    {
    }

    public WpfPrintJobService(IPrintDocumentWriterFactory writerFactory)
    {
        _writerFactory = writerFactory ?? throw new ArgumentNullException(nameof(writerFactory));
    }

    public async Task<PrintSubmissionResult> SubmitAsync(
        string queueName,
        PrintTicket ticket,
        DocumentPaginator paginator,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(paginator);

        if (cancellationToken.IsCancellationRequested)
        {
            return new PrintSubmissionResult(
                PrintSubmissionStatus.Cancelled,
                "The print submission was cancelled before it started.");
        }

        if (!OperatingSystem.IsWindows())
        {
            return new PrintSubmissionResult(
                PrintSubmissionStatus.UnsupportedPlatform,
                "Windows printing is not available on this platform.");
        }

        IPrintDocumentWriter writer;
        try
        {
            writer = _writerFactory.Create(queueName);
        }
        catch (Exception exception) when (
            exception is PrintSystemException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException)
        {
            return Failed($"Printer '{queueName}' could not create a print writer: {exception.Message}");
        }

        using (writer)
        {
            var completion = new TaskCompletionSource<PrintSubmissionResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            EventHandler<PrintWriterCompletedEventArgs>? completedHandler = null;
            completedHandler = (_, eventArgs) =>
            {
                if (eventArgs.Cancelled)
                {
                    completion.TrySetResult(new PrintSubmissionResult(
                        PrintSubmissionStatus.Cancelled,
                        "The print submission was cancelled before the queue accepted it."));
                }
                else if (eventArgs.Error is not null)
                {
                    completion.TrySetResult(Failed(
                        $"The print writer did not submit the job: {eventArgs.Error.Message}"));
                }
                else
                {
                    completion.TrySetResult(new PrintSubmissionResult(
                        PrintSubmissionStatus.SubmittedToQueue,
                        "The Windows print writer submitted the job to the queue. This does not confirm that any page was physically printed."));
                }
            };

            writer.WritingCompleted += completedHandler;
            try
            {
                using var cancellationRegistration = cancellationToken.Register(
                    () =>
                    {
                        try
                        {
                            writer.CancelAsync();
                        }
                        catch (Exception exception) when (
                            exception is InvalidOperationException
                            or ObjectDisposedException)
                        {
                            completion.TrySetResult(Failed(
                                $"The print writer could not cancel the submission: {exception.Message}"));
                        }
                    });

                try
                {
                    writer.WriteAsync(paginator, ticket);
                }
                catch (Exception exception) when (
                    exception is PrintSystemException
                    or InvalidOperationException
                    or ArgumentException)
                {
                    return Failed($"The print writer could not start the submission: {exception.Message}");
                }

                return await completion.Task.ConfigureAwait(false);
            }
            finally
            {
                writer.WritingCompleted -= completedHandler;
            }
        }
    }

    private static PrintSubmissionResult Failed(string message)
    {
        return new PrintSubmissionResult(PrintSubmissionStatus.FailedToSubmit, message);
    }
}

public sealed class WpfPrintDocumentWriterFactory : IPrintDocumentWriterFactory
{
    public IPrintDocumentWriter Create(string queueName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);

        var server = new LocalPrintServer();
        PrintQueue? queue = null;
        try
        {
            queue = server.GetPrintQueue(queueName);
            var writer = PrintQueue.CreateXpsDocumentWriter(queue);
            return new WpfPrintDocumentWriter(server, queue, writer);
        }
        catch
        {
            queue?.Dispose();
            server.Dispose();
            throw;
        }
    }

    private sealed class WpfPrintDocumentWriter : IPrintDocumentWriter
    {
        private readonly LocalPrintServer _server;
        private readonly PrintQueue _queue;
        private readonly XpsDocumentWriter _writer;
        private bool _disposed;

        public WpfPrintDocumentWriter(
            LocalPrintServer server,
            PrintQueue queue,
            XpsDocumentWriter writer)
        {
            _server = server;
            _queue = queue;
            _writer = writer;
            _writer.WritingCancelled += OnWritingCancelled;
            _writer.WritingCompleted += OnWritingCompleted;
        }

        public event EventHandler<PrintWriterCompletedEventArgs>? WritingCompleted;

        public void WriteAsync(DocumentPaginator paginator, PrintTicket ticket)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _writer.WriteAsync(paginator, ticket);
        }

        public void CancelAsync()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _writer.CancelAsync();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _writer.WritingCancelled -= OnWritingCancelled;
            _writer.WritingCompleted -= OnWritingCompleted;
            _queue.Dispose();
            _server.Dispose();
            _disposed = true;
        }

        private void OnWritingCancelled(object? sender, WritingCancelledEventArgs eventArgs)
        {
            WritingCompleted?.Invoke(
                this,
                new PrintWriterCompletedEventArgs(cancelled: true, eventArgs.Error));
        }

        private void OnWritingCompleted(object? sender, WritingCompletedEventArgs eventArgs)
        {
            WritingCompleted?.Invoke(
                this,
                new PrintWriterCompletedEventArgs(eventArgs.Cancelled, eventArgs.Error));
        }
    }
}
