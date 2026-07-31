using System.IO.Compression;
using System.Text;
using PaperCraft.Core;
using Xunit;

namespace PaperCraft.Tests.Core;

public sealed class PersistenceTests
{
    [Fact]
    public async Task ProjectPackage_RoundTripsManifestAndDeduplicatedSourceContent()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var packagePath = Path.Combine(temporaryDirectory.Path, "sample.pcraft");
        var package = CreatePdfPackage("First");

        await ProjectPackageStore.SaveAsync(packagePath, package);
        var loaded = await ProjectPackageStore.LoadAsync(packagePath);

        Assert.Equal(ProjectManifest.CurrentFormatVersion, loaded.Manifest.FormatVersion);
        Assert.Equal("First", loaded.Manifest.Name);
        Assert.Equal(FitMode.Cover, loaded.Manifest.DefaultFitMode);
        Assert.Equal("Arrange by topic", loaded.Manifest.Prompt);
        Assert.Equal("Grouped into two slots", loaded.Manifest.AiOutput);
        Assert.Equal("Manually corrected OCR summary", loaded.Manifest.OcrText);
        Assert.Equal(2, loaded.Manifest.Assets.Count);
        Assert.Equal("Recognized page one", loaded.Manifest.Assets[0].OcrText);
        Assert.Equal(
            "Recognized transformed page one",
            loaded.Manifest.Assets[0].OcrCache["engine|rotation=90|cover"]);
        Assert.Equal(90, loaded.Manifest.Pages[0].Slots[0].RotationDegrees);
        Assert.Equal(FitMode.ActualSize, loaded.Manifest.Pages[0].Slots[0].FitModeOverride);
        Assert.Equal(new ImageCrop(0.1, 0.05, 0.2, 0.15), loaded.Manifest.Pages[0].Slots[0].Crop);
        Assert.Equal([1d], loaded.Manifest.Pages[0].RowWeights);
        Assert.Equal([0.35, 0.65], loaded.Manifest.Pages[0].ColumnWeights);
        Assert.Single(loaded.AssetPaths);
        Assert.Equal(
            package.GetAssetContent(package.AssetPaths.Single()),
            loaded.GetAssetContent(loaded.AssetPaths.Single()));

        using var archive = ZipFile.OpenRead(packagePath);
        Assert.NotNull(archive.GetEntry(ProjectPackageStore.ManifestEntryName));
        Assert.NotNull(archive.GetEntry(package.AssetPaths.Single()));
    }

    [Fact]
    public async Task ProjectPackage_SaveReplacesExistingFileAndCleansTemporaryFile()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var packagePath = Path.Combine(temporaryDirectory.Path, "replace.pcraft");

        await ProjectPackageStore.SaveAsync(packagePath, CreatePdfPackage("First"));
        await ProjectPackageStore.SaveAsync(packagePath, CreatePdfPackage("Second"));

        var loaded = await ProjectPackageStore.LoadAsync(packagePath);
        Assert.Equal("Second", loaded.Manifest.Name);
        Assert.Empty(Directory.EnumerateFiles(
            temporaryDirectory.Path,
            ".replace.pcraft.*.tmp"));
    }

    [Fact]
    public void ProjectPackage_RequiresExactlyTheDeclaredSafeAssetPaths()
    {
        var setup = CreateSetup();
        var sourceId = Guid.NewGuid();
        var unsafePath = Assert.Throws<ArgumentException>(() => new ProjectAsset(
            Guid.NewGuid(),
            sourceId,
            "photo.png",
            "assets/../photo.png",
            AssetKind.Image));
        Assert.Contains("paths", unsafePath.Message, StringComparison.OrdinalIgnoreCase);

        var asset = new ProjectAsset(
            Guid.NewGuid(),
            sourceId,
            "photo.png",
            $"assets/{sourceId:N}.png",
            AssetKind.Image);
        var manifest = ProjectManifest.Create(
            "Missing",
            setup,
            [asset],
            AutoPaginator.Paginate([asset], setup));

        Assert.Throws<ArgumentException>(() => new ProjectPackage(manifest, new Dictionary<string, byte[]>()));
    }

    [Fact]
    public async Task ProjectPackage_LoadRejectsUndeclaredArchiveEntries()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var packagePath = Path.Combine(temporaryDirectory.Path, "extra.pcraft");
        await ProjectPackageStore.SaveAsync(packagePath, CreatePdfPackage("Extra"));

        using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update))
        {
            var extra = archive.CreateEntry("unexpected.bin");
            await using var stream = extra.Open();
            await stream.WriteAsync(new byte[] { 1 });
        }

        await Assert.ThrowsAsync<InvalidDataException>(
            () => ProjectPackageStore.LoadAsync(packagePath));
    }

    [Fact]
    public async Task ProjectPackage_LoadRejectsUnsupportedManifestVersion()
    {
        using var temporaryDirectory = new TemporaryDirectory();
        var packagePath = Path.Combine(temporaryDirectory.Path, "future.pcraft");
        await ProjectPackageStore.SaveAsync(packagePath, CreatePdfPackage("Future"));

        using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update))
        {
            var manifestEntry = archive.GetEntry(ProjectPackageStore.ManifestEntryName)!;
            string json;
            await using (var readStream = manifestEntry.Open())
            using (var reader = new StreamReader(readStream, Encoding.UTF8))
            {
                json = await reader.ReadToEndAsync();
            }

            manifestEntry.Delete();
            var replacement = archive.CreateEntry(ProjectPackageStore.ManifestEntryName);
            await using var writeStream = replacement.Open();
            await using var writer = new StreamWriter(writeStream, new UTF8Encoding(false));
            await writer.WriteAsync(json.Replace(
                $"\"formatVersion\": {ProjectManifest.CurrentFormatVersion}",
                "\"formatVersion\": 999",
                StringComparison.Ordinal));
        }

        await Assert.ThrowsAnyAsync<Exception>(
            () => ProjectPackageStore.LoadAsync(packagePath));
    }

    private static ProjectPackage CreatePdfPackage(string name)
    {
        var setup = CreateSetup();
        var sourceId = Guid.NewGuid();
        var packageAssetPath = $"assets/{sourceId:N}.pdf";
        var assets = new[]
        {
            new ProjectAsset(
                Guid.NewGuid(),
                sourceId,
                @"C:\input\pages.pdf",
                packageAssetPath,
                AssetKind.PdfPage,
                new PdfPageInfo(1, 2),
                ocrText: "Recognized page one",
                ocrCache: new Dictionary<string, string>
                {
                    ["engine|rotation=90|cover"] = "Recognized transformed page one",
                }),
            new ProjectAsset(
                Guid.NewGuid(),
                sourceId,
                @"C:\input\pages.pdf",
                packageAssetPath,
                AssetKind.PdfPage,
                new PdfPageInfo(2, 2)),
        };
        var rowWeights = new[] { 1d };
        var columnWeights = new[] { 0.35, 0.65 };
        var slots = GridCalculator.CalculateSlots(
                setup,
                rowWeights,
                columnWeights)
            .Select((slot, index) => slot
                .Assign(assets[index].Id))
            .ToArray();
        slots[0] = slots[0]
            .WithPresentation(90, FitMode.ActualSize)
            .WithCrop(new ImageCrop(0.1, 0.05, 0.2, 0.15));
        var pages = new[]
        {
            new ProjectPage(1, slots, rowWeights, columnWeights),
        };
        var manifest = ProjectManifest.Create(
            name,
            setup,
            assets,
            pages,
            defaultFitMode: FitMode.Cover,
            prompt: "Arrange by topic",
            aiOutput: "Grouped into two slots",
            ocrText: "Manually corrected OCR summary");
        return new ProjectPackage(
            manifest,
            new Dictionary<string, byte[]>
            {
                [packageAssetPath] = [0x25, 0x50, 0x44, 0x46],
            });
    }

    private static PageSetup CreateSetup() => new(
        PaperDefinition.A4(PageOrientation.Landscape),
        new GridDefinition(
            1,
            2,
            ThicknessMm.Uniform(10),
            5,
            0,
            LayoutAreaMode.FullSheet));

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"PaperCraft.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
