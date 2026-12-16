// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests.Workloads.Install;

public sealed class WorkloadDirectoryReplacerTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("workload-replacer-").FullName;
    private readonly WorkloadPathsOptions _paths;
    private readonly WorkloadDirectoryReplacer _replacer;
    private readonly string _installPath;
    private readonly string _packageDirectory;

    public WorkloadDirectoryReplacerTests()
    {
        _paths = new WorkloadPathsOptions(_home);
        _replacer = new WorkloadDirectoryReplacer(_paths, new FileWorkloadRegistryLock(_paths));
        _installPath = _paths.GetInstallDirectory("example.workload", "1.0.0");
        _packageDirectory = Path.GetDirectoryName(_installPath)!;
        Directory.CreateDirectory(_installPath);
        File.WriteAllText(Path.Combine(_installPath, "payload.txt"), "old");
    }

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void CompletePurge_LiveInstallPath_RejectsWithoutDeleting()
    {
        Action delete = () => _replacer.CompletePurge(_installPath);

        delete.Should().ThrowExactly<IOException>().WithMessage("*purge marker*is invalid*");
        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old");
    }

    [Fact]
    public void CompletePurge_RecordedRetirement_KeepsReplacementAndUnmarkedLookAlike()
    {
        string retired = _replacer.RetireForPurge(_installPath)!;
        _replacer.MarkLivePurgeCommitted(retired);
        Directory.CreateDirectory(_installPath);
        File.WriteAllText(Path.Combine(_installPath, "payload.txt"), "replacement");
        string lookAlike = Directory.CreateDirectory(_installPath + WorkloadDirectoryReplacer.PurgeSeparator + Guid.NewGuid().ToString("N")).FullName;
        File.WriteAllText(Path.Combine(lookAlike, "payload.txt"), "unowned");
        WorkloadDirectoryReplacer retry = new(_paths, new FileWorkloadRegistryLock(_paths));

        retry.Recover(_packageDirectory).Should().BeEmpty("the ordinary replacement sweep must leave purge payloads alone");
        retry.GetLivePurgeRetirement(_installPath).Should().BeNull("a new installation must not inherit the committed retirement");
        (string installPath, string retiredPath) = retry.GetPendingPurges().Should().ContainSingle().Subject;
        (installPath, retiredPath).Should().Be((_installPath, retired));
        Action deleteUnmarked = () => retry.CompletePurge(lookAlike);
        deleteUnmarked.Should().Throw<IOException>();
        retry.CompletePurge(retiredPath);

        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("replacement");
        File.ReadAllText(Path.Combine(lookAlike, "payload.txt")).Should().Be("unowned");
        Directory.Exists(retired).Should().BeFalse();
        retry.GetPendingPurges().Should().BeEmpty();
    }

    [Fact]
    public void RetireForPurge_RenameFails_RetryClearsMarkerWithoutDeletingLivePayload()
    {
        FailingPurgeRenameReplacer failing = new(_paths);
        Action retire = () => failing.RetireForPurge(_installPath);

        retire.Should().ThrowExactly<IOException>().WithMessage("Purge rename failed.");

        (string installPath, string retiredPath) = _replacer.GetPendingPurges().Should().ContainSingle().Subject;
        installPath.Should().Be(_installPath);
        Directory.Exists(retiredPath).Should().BeFalse();
        _replacer.CompletePurge(retiredPath);
        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old");
        _replacer.GetPendingPurges().Should().BeEmpty();
    }

    [Fact]
    public void CompletePurge_FileHeldAfterRename_KeepsMarkerUntilRetryDeletesPayload()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Open file handles can block deletion on Windows.");
        string retired = _replacer.RetireForPurge(_installPath)!;
        string payload = Path.Combine(retired, "payload.txt");
        using (FileStream holder = File.Open(payload, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Action complete = () => _replacer.CompletePurge(retired);
            Exception error = complete.Should().Throw<Exception>().Which;
            (error is IOException or UnauthorizedAccessException).Should().BeTrue();
            File.ReadAllText(payload).Should().Be("old");
            _replacer.GetPendingPurges().Should().ContainSingle().Which.RetiredPath.Should().Be(retired);
        }

        _replacer.CompletePurge(retired);

        Directory.Exists(retired).Should().BeFalse();
        _replacer.GetPendingPurges().Should().BeEmpty();
    }

    [Fact]
    public void RetireForPurge_PendingReplacementWithNoLivePayload_PreservesRecoverySource()
    {
        string aside = _replacer.MoveAside(_installPath)!;

        Action retire = () => _replacer.RetireForPurge(_installPath);

        retire.Should().ThrowExactly<IOException>().WithMessage("*interrupted replacement*");
        File.ReadAllText(Path.Combine(aside, "payload.txt")).Should().Be("old");
        _replacer.GetPendingPurges().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, "new", "old")]
    [InlineData(true, "old", "new")]
    public void RecoverPurgeTarget_TwoPayloads_RecordsObsoleteCopyForRetry(bool rollback, string retained, string obsolete)
    {
        string aside = _replacer.MoveAside(_installPath)!;
        string marker = Path.Combine(_packageDirectory, WorkloadDirectoryReplacer.ReplacingMarkerPrefix + "1.0.0");
        if (rollback)
        {
            File.AppendAllText(marker, "\nrollback");
        }

        Directory.CreateDirectory(_installPath);
        File.WriteAllText(Path.Combine(_installPath, "payload.txt"), "new");
        string lookAlike = Directory.CreateDirectory(_installPath + ".old_" + Guid.NewGuid().ToString("N")).FullName;

        string retired = _replacer.RecoverPurgeTarget(_installPath)!;

        File.Exists(marker).Should().BeFalse();
        Directory.Exists(aside).Should().BeFalse();
        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be(retained);
        File.ReadAllText(Path.Combine(retired, "payload.txt")).Should().Be(obsolete);
        WorkloadDirectoryReplacer retry = new(_paths, new FileWorkloadRegistryLock(_paths));
        retry.GetPendingPurges().Should().ContainSingle().Which.RetiredPath.Should().Be(retired);
        retry.CompletePurge(retired);
        Directory.Exists(retired).Should().BeFalse();
        Directory.Exists(lookAlike).Should().BeTrue();
    }

    [Fact]
    public void Restore_NewPayloadInPlace_PutsPreviousDirectoryBackAndReturnsNewOne()
    {
        string asidePath = _replacer.MoveAside(_installPath)!;
        Directory.CreateDirectory(_installPath);
        File.WriteAllText(Path.Combine(_installPath, "payload.txt"), "new");

        IReadOnlyList<string> leftovers = _replacer.Restore(_installPath, asidePath);

        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old");
        File.ReadAllText(Path.Combine(leftovers.Should().ContainSingle().Subject, "payload.txt")).Should().Be("new");
        Directory.EnumerateFiles(_packageDirectory).Should().BeEmpty();
    }

    [Fact]
    public void Recover_InstallMissing_RestoresAsideDirectory()
    {
        _replacer.MoveAside(_installPath);

        IReadOnlyList<string> leftovers = _replacer.Recover(_packageDirectory);

        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old");
        leftovers.Should().BeEmpty();
        Directory.EnumerateFileSystemEntries(_packageDirectory).Should().Equal(_installPath);
    }

    [Fact]
    public void Recover_InstallInPlace_KeepsItAndReturnsAsideDirectory()
    {
        string asidePath = _replacer.MoveAside(_installPath)!;
        Directory.CreateDirectory(_installPath);
        File.WriteAllText(Path.Combine(_installPath, "payload.txt"), "new");

        IReadOnlyList<string> leftovers = _replacer.Recover(_packageDirectory);

        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("new", "the process exited after the new payload was in place");
        leftovers.Should().Equal(asidePath);
        Directory.EnumerateFiles(_packageDirectory).Should().BeEmpty();
    }

    [Fact]
    public void Recover_MarkerWithoutValidAsideName_RemovesMarkerOnly()
    {
        string unrelated = Path.Combine(_packageDirectory, "1.0.0.old_user-backup");
        Directory.CreateDirectory(unrelated);
        File.WriteAllText(Path.Combine(_packageDirectory, WorkloadDirectoryReplacer.ReplacingMarkerPrefix + "1.0.0"), "1.0.0.old_user-backup");
        Directory.Delete(_installPath, recursive: true);

        IReadOnlyList<string> leftovers = _replacer.Recover(_packageDirectory);

        leftovers.Should().BeEmpty();
        Directory.Exists(_installPath).Should().BeFalse("only a generated aside name the marker recorded is restored");
        Directory.EnumerateFileSystemEntries(_packageDirectory).Should().Equal(unrelated);
    }

    [Fact]
    public async Task RecoverInterruptedAsync_LockHeldByAnotherProcess_WaitsForLock()
    {
        string asidePath = _replacer.MoveAside(_installPath)!;
        WorkloadDirectoryReplacer startup = new(_paths, new FileWorkloadRegistryLock(_paths, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(20)));
        Task recovery;
        using (new FileStream(_paths.WorkloadRegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            recovery = startup.RecoverInterruptedAsync(TestContext.Current.CancellationToken);

            recovery.IsCompleted.Should().BeFalse("the marker may belong to a replacement another process is running");
            Directory.Exists(asidePath).Should().BeTrue();
        }

        await recovery;

        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old");
        Directory.EnumerateFiles(_packageDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task RecoverInterruptedAsync_LockHeldPastWait_LeavesReplacementInProgress()
    {
        string asidePath = _replacer.MoveAside(_installPath)!;
        WorkloadDirectoryReplacer startup = new(_paths, new FileWorkloadRegistryLock(_paths, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(20)));
        using (new FileStream(_paths.WorkloadRegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await startup.RecoverInterruptedAsync(TestContext.Current.CancellationToken);

            Directory.Exists(asidePath).Should().BeTrue();
            File.Exists(MarkerPath).Should().BeTrue();
        }
    }

    [Fact]
    public void Recover_RollbackMarker_UndoesReplacementThatLooksComplete()
    {
        string asidePath = _replacer.MoveAside(_installPath)!;
        Directory.CreateDirectory(_installPath);
        File.WriteAllText(Path.Combine(_installPath, "payload.txt"), "new");
        File.WriteAllText(MarkerPath, Path.GetFileName(asidePath) + "\nrollback");

        IReadOnlyList<string> leftovers = _replacer.Recover(_packageDirectory);

        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old", "the registry never referenced the new payload");
        File.ReadAllText(Path.Combine(leftovers.Should().ContainSingle().Subject, "payload.txt")).Should().Be("new");
        File.Exists(MarkerPath).Should().BeFalse();
    }

    [Fact]
    public void Restore_NewPayloadCannotBeMoved_RecordsRollbackForRecovery()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows blocks renaming a directory that contains an open file.");
        string asidePath = _replacer.MoveAside(_installPath)!;
        Directory.CreateDirectory(_installPath);
        string newFile = Path.Combine(_installPath, "payload.txt");
        File.WriteAllText(newFile, "new");
        using (new FileStream(newFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _replacer.Restore(_installPath, asidePath).Should().BeEmpty();
        }

        _replacer.Recover(_packageDirectory);

        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old", "recovery must finish the rollback, not keep the new payload");
    }

    [Fact]
    public void Recover_MarkerUnreadable_KeepsAsideDirectories()
    {
        string asidePath = _replacer.MoveAside(_installPath)!;
        using (new FileStream(MarkerPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            IReadOnlyList<string> leftovers = _replacer.Recover(_packageDirectory);

            leftovers.Should().BeEmpty("the aside directory may be the only copy of the registered install");
        }

        Directory.Exists(asidePath).Should().BeTrue();
        _replacer.Recover(_packageDirectory);
        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old");
    }

    [Fact]
    public void RecoverAll_ReturnsLeftoversFromEveryPackage()
    {
        string otherPackage = Path.GetDirectoryName(_paths.GetInstallDirectory("other.workload", "2.0.0"))!;
        string leftover = Path.Combine(otherPackage, "2.0.0" + WorkloadDirectoryReplacer.AsideSeparator + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(leftover);

        _replacer.RecoverAll().Should().Equal(leftover);
    }

    [Fact]
    public void MoveAside_UnfinishedReplacement_RefusesAndKeepsMarker()
    {
        string asidePath = _replacer.MoveAside(_installPath)!;
        string marker = File.ReadAllText(MarkerPath);

        // Recovery couldn't restore the aside directory, so its marker is the only record of where the payload is.
        FluentActions.Invoking(() => _replacer.MoveAside(_installPath)).Should().Throw<WorkloadBusyException>()
            .WithMessage("*earlier replacement*");

        File.ReadAllText(MarkerPath).Should().Be(marker);
        Directory.Exists(asidePath).Should().BeTrue();
    }

    [Fact]
    public void RecordRollback_WriteFailsPartway_KeepsOriginalMarker()
    {
        string asidePath = _replacer.MoveAside(_installPath)!;
        string marker = File.ReadAllText(MarkerPath);
        FailingMarkerReplacer failing = new(_paths);

        failing.RecordRollback(_installPath, asidePath);

        File.ReadAllText(MarkerPath).Should().Be(marker, "a failed write must not truncate the existing marker");
        Directory.EnumerateFiles(_packageDirectory).Should().Equal(MarkerPath);
    }

    [Fact]
    public void Recover_LeftoverTemporaryMarker_IsDeletedAndNotTreatedAsMarker()
    {
        string tempMarker = Path.Combine(_packageDirectory, ".marker-tmp_" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(tempMarker, "partial");

        _replacer.Recover(_packageDirectory).Should().BeEmpty();

        File.Exists(tempMarker).Should().BeFalse();
        File.ReadAllText(Path.Combine(_installPath, "payload.txt")).Should().Be("old");
    }

    private sealed class FailingPurgeRenameReplacer(IWorkloadPaths paths) : WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths))
    {
        internal override void MoveDirectory(string source, string destination) => throw new IOException("Purge rename failed.");
    }

    private sealed class FailingMarkerReplacer(IWorkloadPaths paths) : WorkloadDirectoryReplacer(paths, new FileWorkloadRegistryLock(paths))
    {
        internal override void WriteMarkerContent(Stream stream, string content)
        {
            stream.Write([(byte)content[0]]);
            throw new IOException("disk full");
        }
    }

    private string MarkerPath => Path.Combine(_packageDirectory, WorkloadDirectoryReplacer.ReplacingMarkerPrefix + "1.0.0");

    [Theory]
    [InlineData("1.0.0.old_0123456789abcdef0123456789abcdef", true)]
    [InlineData("1.0.0-preview.3.old_0123456789abcdef0123456789abcdef", true)]
    [InlineData("1.0.0.old_0123456789ABCDEF0123456789ABCDEF", false)]
    [InlineData("1.0.0.old_0123456789abcdef", false)]
    [InlineData("notes.old_0123456789abcdef0123456789abcdef", false)]
    [InlineData("1.0.0.old-0123456789abcdef0123456789abcdef", false)]
    public void IsAsideName_MatchesOnlyGeneratedNames(string name, bool expected)
        => WorkloadDirectoryReplacer.IsAsideName(name).Should().Be(expected);

    [Theory]
    [InlineData("1.0.0.staging_0123456789abcdef0123456789abcdef", true)]
    [InlineData("1.0.0-preview.staging-0123456789abcdef0123456789abcdef", false)]
    public void IsStagingName_NeverMatchesAnInstallDirectory(string name, bool expected)
        => WorkloadDirectoryReplacer.IsStagingName(name).Should().Be(expected);
}
