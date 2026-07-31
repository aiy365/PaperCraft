using PaperCraft.App.Services.Files;

namespace PaperCraft.Tests.Printing;

public sealed class SafeSourceFileServiceTests
{
    [Fact]
    public void Recycle_DoesNotInspectOrMoveFile_WhenCallerMarksItIneligible()
    {
        var recycleBin = new FakeRecycleBin(isSupported: true);
        var service = new SafeSourceFileService(recycleBin);

        var result = service.Recycle(new SourceFileCandidate(
            "this need not be a valid path",
            IsEligible: false));

        Assert.Equal(SourceFileRecycleStatus.NotEligible, result.Status);
        Assert.True(result.OriginalPreserved);
        Assert.Equal(0, recycleBin.MoveCount);
    }

    [Fact]
    public void Recycle_RejectsWildcardBecauseSourceMustIdentifyOneFile()
    {
        var recycleBin = new FakeRecycleBin(isSupported: true);
        var service = new SafeSourceFileService(recycleBin);

        var result = service.Recycle(new SourceFileCandidate(
            Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "*.pdf"),
            IsEligible: true));

        Assert.Equal(SourceFileRecycleStatus.InvalidPath, result.Status);
        Assert.Equal(0, recycleBin.MoveCount);
    }

    [Fact]
    public void Recycle_RejectsNetworkPathWithoutAttemptingPermanentDeletion()
    {
        var recycleBin = new FakeRecycleBin(isSupported: true);
        var service = new SafeSourceFileService(recycleBin);

        var result = service.Recycle(new SourceFileCandidate(
            @"\\server.example\finance\invoice.pdf",
            IsEligible: true));

        Assert.Equal(SourceFileRecycleStatus.InvalidPath, result.Status);
        Assert.True(result.OriginalPreserved);
        Assert.Contains("Network", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, recycleBin.MoveCount);
    }

    [Fact]
    public void Recycle_TreatsAlreadyMissingSourceAsCompletedCleanup()
    {
        var sourcePath = Path.Combine(
            Path.GetTempPath(),
            $"papercraft-missing-{Guid.NewGuid():N}.png");
        var recycleBin = new FakeRecycleBin(isSupported: true);

        var result = new SafeSourceFileService(recycleBin).Recycle(
            new SourceFileCandidate(sourcePath, IsEligible: true));

        Assert.Equal(SourceFileRecycleStatus.SourceNotFound, result.Status);
        Assert.True(result.IsCleanupComplete);
        Assert.False(result.WasRecycled);
        Assert.Equal(0, recycleBin.MoveCount);
    }

    [Fact]
    public void Recycle_PreservesExistingFile_WhenRecycleBinIsUnsupported()
    {
        var sourcePath = typeof(SafeSourceFileServiceTests).Assembly.Location;
        var recycleBin = new FakeRecycleBin(isSupported: false);

        var result = new SafeSourceFileService(recycleBin).Recycle(
            new SourceFileCandidate(sourcePath, IsEligible: true));

        Assert.Equal(SourceFileRecycleStatus.UnsupportedPlatform, result.Status);
        Assert.True(result.OriginalPreserved);
        Assert.True(File.Exists(sourcePath));
        Assert.Equal(0, recycleBin.MoveCount);
    }

    [Fact]
    public void Recycle_PreservesExistingFile_WhenRecycleOperationFails()
    {
        var sourcePath = typeof(SafeSourceFileServiceTests).Assembly.Location;
        var recycleBin = new FakeRecycleBin(
            isSupported: true,
            failure: new IOException("Recycle Bin unavailable"));

        var result = new SafeSourceFileService(recycleBin).Recycle(
            new SourceFileCandidate(sourcePath, IsEligible: true));

        Assert.Equal(SourceFileRecycleStatus.FailedPreserved, result.Status);
        Assert.True(result.OriginalPreserved);
        Assert.True(File.Exists(sourcePath));
        Assert.Equal(1, recycleBin.MoveCount);
    }

    private sealed class FakeRecycleBin : IWindowsRecycleBin
    {
        private readonly Exception? _failure;

        public FakeRecycleBin(bool isSupported, Exception? failure = null)
        {
            IsSupported = isSupported;
            _failure = failure;
        }

        public bool IsSupported { get; }

        public int MoveCount { get; private set; }

        public void MoveFileToRecycleBin(string fullPath)
        {
            MoveCount++;
            if (_failure is not null)
            {
                throw _failure;
            }
        }
    }
}
