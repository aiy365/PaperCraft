using System.IO;
using Microsoft.VisualBasic.FileIO;

namespace PaperCraft.App.Services.Files;

public sealed record SourceFileCandidate(
    string SourcePath,
    bool IsEligible);

public enum SourceFileRecycleStatus
{
    Recycled,
    NotEligible,
    InvalidPath,
    SourceNotFound,
    UnsupportedPlatform,
    FailedPreserved,
}

public sealed record SourceFileRecycleResult(
    SourceFileRecycleStatus Status,
    string? CanonicalPath,
    bool OriginalPreserved,
    string Message)
{
    public bool WasRecycled => Status == SourceFileRecycleStatus.Recycled;

    public bool IsCleanupComplete =>
        Status is SourceFileRecycleStatus.Recycled
            or SourceFileRecycleStatus.SourceNotFound;
}

public interface IWindowsRecycleBin
{
    bool IsSupported { get; }

    void MoveFileToRecycleBin(string fullPath);
}

public sealed class SafeSourceFileService
{
    private readonly IWindowsRecycleBin _recycleBin;

    public SafeSourceFileService()
        : this(new WindowsRecycleBin())
    {
    }

    public SafeSourceFileService(IWindowsRecycleBin recycleBin)
    {
        _recycleBin = recycleBin ?? throw new ArgumentNullException(nameof(recycleBin));
    }

    public SourceFileRecycleResult Recycle(SourceFileCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        if (!candidate.IsEligible)
        {
            return new SourceFileRecycleResult(
                SourceFileRecycleStatus.NotEligible,
                null,
                true,
                "The caller marked the source file as ineligible. It was left unchanged.");
        }

        if (!TryGetCanonicalFilePath(candidate.SourcePath, out var fullPath, out var pathError))
        {
            return new SourceFileRecycleResult(
                SourceFileRecycleStatus.InvalidPath,
                null,
                true,
                pathError);
        }

        if (!File.Exists(fullPath))
        {
            return new SourceFileRecycleResult(
                SourceFileRecycleStatus.SourceNotFound,
                fullPath,
                false,
                "The source file does not exist. No delete operation was attempted.");
        }

        if (!_recycleBin.IsSupported)
        {
            return new SourceFileRecycleResult(
                SourceFileRecycleStatus.UnsupportedPlatform,
                fullPath,
                true,
                "The Windows Recycle Bin is unavailable. The source file was left unchanged.");
        }

        try
        {
            _recycleBin.MoveFileToRecycleBin(fullPath);
            return new SourceFileRecycleResult(
                SourceFileRecycleStatus.Recycled,
                fullPath,
                false,
                "The source file was moved to the Windows Recycle Bin.");
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or OperationCanceledException)
        {
            return new SourceFileRecycleResult(
                SourceFileRecycleStatus.FailedPreserved,
                fullPath,
                true,
                $"The source file could not be moved to the Recycle Bin and was left unchanged: {exception.Message}");
        }
    }

    private static bool TryGetCanonicalFilePath(
        string sourcePath,
        out string fullPath,
        out string error)
    {
        fullPath = string.Empty;

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            error = "A single, non-empty source file path is required.";
            return false;
        }

        if (!Path.IsPathFullyQualified(sourcePath))
        {
            error = "The source file path must be fully qualified so it identifies exactly one file.";
            return false;
        }

        if (sourcePath.IndexOfAny(['*', '?']) >= 0)
        {
            error = "Wildcards are not allowed; the source must identify exactly one file.";
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(sourcePath);
            if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            {
                error = "Network paths do not have a reliably recoverable Windows Recycle Bin. The source was left unchanged.";
                return false;
            }

            var root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType == DriveType.Network)
                {
                    error = "Mapped network drives do not have a reliably recoverable Windows Recycle Bin. The source was left unchanged.";
                    return false;
                }
            }

            error = string.Empty;
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or NotSupportedException
            or PathTooLongException
            or IOException
            or UnauthorizedAccessException)
        {
            error = $"The source file path is invalid: {exception.Message}";
            return false;
        }
    }
}

public sealed class WindowsRecycleBin : IWindowsRecycleBin
{
    public bool IsSupported => OperatingSystem.IsWindows();

    public void MoveFileToRecycleBin(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);

        if (!IsSupported)
        {
            throw new PlatformNotSupportedException("The Windows Recycle Bin is unavailable.");
        }

        FileSystem.DeleteFile(
            fullPath,
            UIOption.OnlyErrorDialogs,
            RecycleOption.SendToRecycleBin,
            UICancelOption.ThrowException);
    }
}
