using System.Printing;

namespace PaperCraft.App.Services.Printing;

public interface IPrinterCatalog
{
    PrinterQueryResult<IReadOnlyList<PrinterQueueInfo>> GetPrinters();

    PrinterQueryResult<PrinterCapabilitiesSnapshot> GetCapabilities(
        string queueName,
        PrintTicket? ticket = null);
}

public sealed class WpfPrinterCatalog : IPrinterCatalog
{
    public PrinterQueryResult<IReadOnlyList<PrinterQueueInfo>> GetPrinters()
    {
        if (!OperatingSystem.IsWindows())
        {
            return PrinterQueryResult<IReadOnlyList<PrinterQueueInfo>>.Failure(
                PrinterQueryStatus.UnsupportedPlatform,
                "Windows printing is not available on this platform.");
        }

        try
        {
            using var server = new LocalPrintServer();
            var defaultQueueName = TryGetDefaultQueueFullName(server);
            var queues = server.GetPrintQueues(
                [
                    EnumeratedPrintQueueTypes.Local,
                    EnumeratedPrintQueueTypes.Connections,
                ]);

            var result = new List<PrinterQueueInfo>();
            foreach (PrintQueue queue in queues)
            {
                using (queue)
                {
                    result.Add(new PrinterQueueInfo(
                        queue.Name,
                        queue.FullName,
                        string.Equals(queue.FullName, defaultQueueName, StringComparison.OrdinalIgnoreCase),
                        queue.QueueStatus));
                }
            }

            return PrinterQueryResult<IReadOnlyList<PrinterQueueInfo>>.Success(result);
        }
        catch (UnauthorizedAccessException exception)
        {
            return PrinterQueryResult<IReadOnlyList<PrinterQueueInfo>>.Failure(
                PrinterQueryStatus.Unavailable,
                $"Printer access was denied: {exception.Message}");
        }
        catch (PrintSystemException exception)
        {
            return PrinterQueryResult<IReadOnlyList<PrinterQueueInfo>>.Failure(
                PrinterQueryStatus.Failed,
                $"Windows could not enumerate printers: {exception.Message}");
        }
    }

    public PrinterQueryResult<PrinterCapabilitiesSnapshot> GetCapabilities(
        string queueName,
        PrintTicket? ticket = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queueName);

        if (!OperatingSystem.IsWindows())
        {
            return PrinterQueryResult<PrinterCapabilitiesSnapshot>.Failure(
                PrinterQueryStatus.UnsupportedPlatform,
                "Windows printing is not available on this platform.");
        }

        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(queueName);
            var capabilities = queue.GetPrintCapabilities(ticket ?? queue.UserPrintTicket);
            return PrinterQueryResult<PrinterCapabilitiesSnapshot>.Success(
                PrinterCapabilitiesMapper.Map(queue.Name, capabilities));
        }
        catch (UnauthorizedAccessException exception)
        {
            return PrinterQueryResult<PrinterCapabilitiesSnapshot>.Failure(
                PrinterQueryStatus.Unavailable,
                $"Printer access was denied: {exception.Message}");
        }
        catch (PrintQueueException exception)
        {
            return PrinterQueryResult<PrinterCapabilitiesSnapshot>.Failure(
                PrinterQueryStatus.Unavailable,
                $"Printer '{queueName}' is unavailable: {exception.Message}");
        }
        catch (PrintSystemException exception)
        {
            return PrinterQueryResult<PrinterCapabilitiesSnapshot>.Failure(
                PrinterQueryStatus.Failed,
                $"Windows could not read capabilities for '{queueName}': {exception.Message}");
        }
    }

    private static string? TryGetDefaultQueueFullName(LocalPrintServer server)
    {
        try
        {
            using var defaultQueue = server.DefaultPrintQueue;
            return defaultQueue.FullName;
        }
        catch (PrintSystemException)
        {
            return null;
        }
    }
}
