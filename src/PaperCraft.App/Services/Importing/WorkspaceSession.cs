using System.IO;

namespace PaperCraft.App.Services.Importing;

public sealed class WorkspaceSession : IDisposable
{
    private readonly string _cacheRoot;
    private bool _disposed;

    public WorkspaceSession()
    {
        _cacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PaperCraft",
            "Cache");
        CacheDirectory = Path.Combine(_cacheRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(CacheDirectory);
    }

    public string CacheDirectory { get; }

    public string GetPathForPackageAsset(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        var fileName = Path.GetFileName(packagePath.Replace('/', Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("素材包路径没有有效文件名。", nameof(packagePath));
        }

        return Path.Combine(CacheDirectory, fileName);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            var root = Path.GetFullPath(_cacheRoot)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var target = Path.GetFullPath(CacheDirectory)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (target.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(CacheDirectory))
            {
                Directory.Delete(CacheDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A best-effort cleanup must never make the user's document fail to close.
        }
        catch (UnauthorizedAccessException)
        {
            // A later startup cleanup can remove stale cache entries.
        }
    }
}
