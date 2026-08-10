using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text.Json;

namespace PaperCraft.Core;

public sealed class ProjectPackage
{
    private readonly IReadOnlyDictionary<string, byte[]> assetContents;

    public ProjectPackage(
        ProjectManifest manifest,
        IReadOnlyDictionary<string, byte[]> assetContents)
    {
        Manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        ArgumentNullException.ThrowIfNull(assetContents);

        var copiedContents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (path, content) in assetContents)
        {
            var validatedPath = PackagePathValidation.EnsureAssetPath(path, nameof(assetContents));
            ArgumentNullException.ThrowIfNull(content);
            if (!copiedContents.TryAdd(validatedPath, content.ToArray()))
            {
                throw new ArgumentException("Package asset paths must be unique.", nameof(assetContents));
            }
        }

        var declaredPaths = manifest.Assets
            .Select(asset => asset.PackagePath)
            .ToHashSet(StringComparer.Ordinal);
        if (!declaredPaths.SetEquals(copiedContents.Keys))
        {
            throw new ArgumentException(
                "Asset contents must exactly match the package paths declared by the manifest.",
                nameof(assetContents));
        }

        this.assetContents = new ReadOnlyDictionary<string, byte[]>(copiedContents);
    }

    public ProjectManifest Manifest { get; }

    public IReadOnlyCollection<string> AssetPaths => assetContents.Keys.ToArray();

    public byte[] GetAssetContent(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        if (!assetContents.TryGetValue(packagePath, out var content))
        {
            throw new KeyNotFoundException($"The package contains no asset named '{packagePath}'.");
        }

        return content.ToArray();
    }

    internal ReadOnlyMemory<byte> GetAssetMemory(string packagePath) => assetContents[packagePath];
}

public static class ProjectPackageStore
{
    public const string ManifestEntryName = "manifest.json";

    public static async Task<byte[]> ToBytesAsync(
        ProjectPackage package,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        using var stream = new MemoryStream();
        await WritePackageAsync(stream, package, cancellationToken).ConfigureAwait(false);
        return stream.ToArray();
    }

    public static async Task<ProjectPackage> LoadAsync(
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken = default)
    {
        using var stream = new MemoryStream(content.ToArray(), writable: false);
        return await LoadAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ProjectPackage> LoadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries.Where(entry => !entry.FullName.EndsWith('/')))
        {
            if (!entries.TryAdd(entry.FullName, entry))
            {
                throw new InvalidDataException($"The package has duplicate entry '{entry.FullName}'.");
            }
        }

        if (!entries.TryGetValue(ManifestEntryName, out var manifestEntry))
        {
            throw new InvalidDataException("The package has no manifest.json entry.");
        }

        ProjectManifest manifest;
        await using (var manifestStream = manifestEntry.Open())
        {
            manifest = await JsonSerializer.DeserializeAsync<ProjectManifest>(
                           manifestStream,
                           ProjectJson.Options,
                           cancellationToken)
                       .ConfigureAwait(false)
                ?? throw new InvalidDataException("The package manifest is empty.");
        }

        var declaredPaths = manifest.Assets
            .Select(asset => asset.PackagePath)
            .ToHashSet(StringComparer.Ordinal);
        var unexpectedEntries = entries.Keys
            .Where(name => name != ManifestEntryName && !declaredPaths.Contains(name))
            .ToArray();
        if (unexpectedEntries.Length > 0)
        {
            throw new InvalidDataException(
                $"The package contains undeclared entries: {string.Join(", ", unexpectedEntries)}.");
        }

        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var packagePath in declaredPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entries.TryGetValue(packagePath, out var assetEntry))
            {
                throw new InvalidDataException(
                    $"The package is missing declared asset '{packagePath}'.");
            }

            await using var assetStream = assetEntry.Open();
            using var buffer = new MemoryStream();
            await assetStream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            contents.Add(packagePath, buffer.ToArray());
        }

        return new ProjectPackage(manifest, contents);
    }

    private static async Task WritePackageAsync(
        Stream stream,
        ProjectPackage package,
        CancellationToken cancellationToken)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);

        var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
        await using (var manifestStream = manifestEntry.Open())
        {
            await JsonSerializer.SerializeAsync(
                    manifestStream,
                    package.Manifest,
                    ProjectJson.Options,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var path in package.AssetPaths.Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var assetEntry = archive.CreateEntry(path, CompressionLevel.Optimal);
            await using var assetStream = assetEntry.Open();
            await assetStream.WriteAsync(package.GetAssetMemory(path), cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
