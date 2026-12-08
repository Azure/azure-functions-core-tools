// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Common.Processes;
using Azure.Functions.Cli.Tests.IO;
using Azure.Functions.Cli.Update;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Semver;
using Xunit;

namespace Azure.Functions.Cli.Tests.Update;

public sealed class CliUpdaterTests
{
    // Build paths through the same System.IO APIs the production code uses so
    // separators match on every platform (/ on Linux/macOS, \ on Windows).
    private static readonly string _fakeProcessPath = Path.GetFullPath(Path.Combine("/fake", "install", "func"));
    private static readonly string _fakeInstallDir = Path.GetDirectoryName(_fakeProcessPath)!;
    private static readonly string _fakeBackupPath = _fakeProcessPath + ".old";
    private static readonly byte[] _fakeArchiveBytes = CreateArchiveBytes(("func", "updated binary"));

    private static readonly Release _stableRelease = new(
        SemVersion.Parse("5.1.0", SemVersionStyles.Strict),
        new Uri("public/cli/v5/5.1.0/Azure.Functions.Cli.linux-x64.5.1.0.zip", UriKind.Relative))
    {
        Sha256Checksum = Convert.ToHexStringLower(SHA256.HashData(_fakeArchiveBytes)),
    };

    [Fact]
    public async Task UpdateAsync_HappyPath_PreloadsProcessRunnerBeforeUpdateAndVerifiesAfterSwap()
    {
        // Arrange
        (CliUpdater updater, InMemoryFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.0.0\n"), OkOutcome("5.1.0\n"));

        SeedFile(fileSystem, _fakeProcessPath);

        // Act
        await updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None);

        // Assert: the extracted binary replaced the existing installation.
        fileSystem.GetFile(_fakeProcessPath).Exists.Should().BeTrue();
        (await fileSystem.GetFile(_fakeProcessPath).ReadAllTextAsync(CancellationToken.None))
            .Should().Be("updated binary");
        fileSystem.GetFile(_fakeBackupPath).Exists.Should().BeFalse();

        await processRunner.Received(2).RunAsync(
            Arg.Is<ProcessRunRequest>(request => request.FileName == _fakeProcessPath
                && request.WorkingDirectory == _fakeInstallDir
                && request.Arguments.SequenceEqual(new[] { "--version" })
                && request.Timeout == TimeSpan.FromSeconds(30)),
            CancellationToken.None);
    }

    [Fact]
    public async Task UpdateAsync_ResolvedExecutablePath_UpdatesAndVerifiesTarget()
    {
        string linkedProcessPath = Path.GetFullPath(Path.Combine("/fake", "links", "func"));
        string resolvedProcessPath = Path.GetFullPath(Path.Combine("/fake", "packages", "func", "func"));
        string resolvedInstallDir = Path.GetDirectoryName(resolvedProcessPath)!;
        IUpdateLockProvider updateLockProvider = Substitute.For<IUpdateLockProvider>();
        updateLockProvider.Acquire(resolvedInstallDir).Returns(Substitute.For<IDisposable>());
        (CliUpdater updater, InMemoryFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            SuccessDownloadHandler(),
            updateLockProvider);

        SeedFile(fileSystem, resolvedProcessPath);

        await updater.UpdateAsync(_stableRelease, resolvedProcessPath, progress: null, CancellationToken.None);

        updateLockProvider.Received(1).Acquire(resolvedInstallDir);
        fileSystem.GetFile(resolvedProcessPath).Exists.Should().BeTrue();
        fileSystem.GetFile(linkedProcessPath).Exists.Should().BeFalse();
        (await fileSystem.GetFile(resolvedProcessPath).ReadAllTextAsync(CancellationToken.None))
            .Should().Be("updated binary");
        await processRunner.Received(2).RunAsync(
            Arg.Is<ProcessRunRequest>(request => request.FileName == resolvedProcessPath && request.WorkingDirectory == resolvedInstallDir),
            CancellationToken.None);
    }

    [Fact]
    public async Task UpdateAsync_VerificationOutputWithBuildMetadata_Succeeds()
    {
        (CliUpdater updater, InMemoryFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.1.0+abc1234\n"));
        SeedFile(fileSystem, _fakeProcessPath);

        await updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None);

        (await fileSystem.GetFile(_fakeProcessPath).ReadAllTextAsync(CancellationToken.None))
            .Should().Be("updated binary");
    }

    [Fact]
    public async Task UpdateAsync_WithProgress_ReportsDownloadBytesAndPipelinePhases()
    {
        (CliUpdater updater, InMemoryFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());
        RecordingProgress progress = new();

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.1.0\n"));
        SeedFile(fileSystem, _fakeProcessPath);

        await updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress, CancellationToken.None);

        Assert.Collection(
            progress.Values.Where(value => value.BytesRead is null),
            value => Assert.Equal(UpdatePhase.Downloading, value.Phase),
            value => Assert.Equal(UpdatePhase.Extracting, value.Phase),
            value => Assert.Equal(UpdatePhase.Installing, value.Phase),
            value => Assert.Equal(UpdatePhase.Verifying, value.Phase));
        UpdateProgress[] downloadProgress = [.. progress.Values.Where(value => value.BytesRead is not null)];
        Assert.NotEmpty(downloadProgress);
        Assert.All(downloadProgress, value => Assert.Equal(UpdatePhase.Downloading, value.Phase));
        Assert.Equal(_fakeArchiveBytes.Length, downloadProgress[^1].BytesRead);
        Assert.All(downloadProgress, value => Assert.Equal(_fakeArchiveBytes.Length, value.TotalBytes));
    }

    [Fact]
    public async Task UpdateAsync_DownloadNonSuccessStatus_ThrowsGracefulWithRetryHint()
    {
        // Arrange
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        (CliUpdater updater, _, _) = CreateUpdater(httpHandler: handler);

        // Act + Assert
        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("503", ex.Message, StringComparison.Ordinal);
        Assert.Contains("again", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateAsync_DownloadTimeout_ThrowsGracefulWithRetryHint()
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new OperationCanceledException("timeout"));
        (CliUpdater updater, _, _) = CreateUpdater(httpHandler: handler);

        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.True(ex.IsUserError);
        Assert.Contains("Timed out", ex.Message, StringComparison.Ordinal);
        Assert.Contains("again", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.IsType<OperationCanceledException>(ex.InnerException);
    }

    [Fact]
    public async Task UpdateAsync_CallerCancellation_PropagatesCancellation()
    {
        (CliUpdater updater, _, _) = CreateUpdater(httpHandler: SuccessDownloadHandler());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, cancellation.Token));
    }

    [Fact]
    public async Task UpdateAsync_LockUnavailable_DoesNotStageOrDownload()
    {
        IUpdateLockProvider updateLockProvider = Substitute.For<IUpdateLockProvider>();
        updateLockProvider.Acquire(_fakeInstallDir).Returns(_ =>
            throw new GracefulException("another update", isUserError: true));
        (CliUpdater updater, InMemoryFileSystem fileSystem, _) = CreateUpdater(
            httpHandler: SuccessDownloadHandler(),
            updateLockProvider);

        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Equal("another update", ex.Message);
        fileSystem.GetDirectory(_fakeInstallDir).Exists.Should().BeFalse();
        fileSystem.AllFiles.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAsync_BodyTimeout_ThrowsGracefulAndReleasesLock(bool failOnOpen)
    {
        var failure = new OperationCanceledException("body timeout");
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new FailingHttpContent(failure, failOnOpen),
        });
        IUpdateLockProvider lockProvider = Substitute.For<IUpdateLockProvider>();
        IDisposable updateLock = Substitute.For<IDisposable>();
        lockProvider.Acquire(_fakeInstallDir).Returns(updateLock);
        (CliUpdater updater, InMemoryFileSystem fileSystem, _) = CreateUpdater(handler, lockProvider);

        var ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.True(ex.IsUserError);
        Assert.Contains("Timed out", ex.Message, StringComparison.Ordinal);
        Assert.Contains("run 'func update' again", ex.Message, StringComparison.Ordinal);
        Assert.Same(failure, ex.InnerException);
        fileSystem.GetFile(_fakeProcessPath).Exists.Should().BeFalse();
        updateLock.Received(1).Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAsync_CallerCancellationDuringBodyRead_PropagatesCancellation(bool failOnOpen)
    {
        using var cancellation = new CancellationTokenSource();
        var failure = new OperationCanceledException(cancellation.Token);
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new FailingHttpContent(failure, failOnOpen, cancellation.Cancel),
        });
        (CliUpdater updater, InMemoryFileSystem fileSystem, _) = CreateUpdater(handler);

        var ex = await Assert.ThrowsAsync<OperationCanceledException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, cancellation.Token));

        Assert.Same(failure, ex);
        Assert.Equal(cancellation.Token, ex.CancellationToken);
    }

    [Fact]
    public async Task UpdateAsync_DownloadReadFailure_PreservesIoError()
    {
        IOException failure = new("disk read failed");
        StubHttpMessageHandler handler = new((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new FailingHttpContent(failure, failOnOpen: true),
        });
        (CliUpdater updater, InMemoryFileSystem fileSystem, _) = CreateUpdater(handler);

        var ex = await Assert.ThrowsAsync<IOException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Same(failure, ex);
        fileSystem.GetFile(_fakeProcessPath).Exists.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateAsync_VerificationOutputMismatch_RollsBackInstallation()
    {
        // Arrange
        (CliUpdater updater, InMemoryFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("4.0.0\n")); // wrong version

        fileSystem.AddFile(_fakeProcessPath, "old binary");

        // Act + Assert
        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("Verification failed", ex.Message, StringComparison.OrdinalIgnoreCase);

        fileSystem.GetFile(_fakeProcessPath).Exists.Should().BeTrue();
        (await fileSystem.GetFile(_fakeProcessPath).ReadAllTextAsync(CancellationToken.None)).Should().Be("old binary");
        fileSystem.GetFile(_fakeBackupPath).Exists.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateAsync_ChecksumMismatch_ThrowsGracefulBeforeExtract()
    {
        // Arrange — release carries an expected checksum that won't match
        Release releaseWithChecksum = _stableRelease with { Sha256Checksum = new('b', 64) };
        string actualChecksum = _stableRelease.Sha256Checksum;

        (CliUpdater updater, InMemoryFileSystem fileSystem, _) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        // Act + Assert
        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(releaseWithChecksum, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("Checksum mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(releaseWithChecksum.Sha256Checksum, ex.Message, StringComparison.Ordinal);
        Assert.Contains(actualChecksum, ex.Message, StringComparison.Ordinal);

        fileSystem.GetFile(_fakeProcessPath).Exists.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateAsync_MatchingChecksum_VerifiesBeforeExtraction()
    {
        (CliUpdater updater, InMemoryFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.1.0\n"));

        SeedFile(fileSystem, _fakeProcessPath);

        // Act
        await updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None);

        (await fileSystem.GetFile(_fakeProcessPath).ReadAllTextAsync(CancellationToken.None))
            .Should().Be("updated binary");
    }

    [Fact]
    public async Task UpdateAsync_VerificationFailure_RollsBackAllFiles()
    {
        string targetLib = Path.Combine(_fakeInstallDir, "libgrpc.so");
        string backupLib = targetLib + ".old";
        string newLib = Path.Combine(_fakeInstallDir, "subdir", "new-lib.so");
        byte[] archiveBytes = CreateArchiveBytes(
            ("func", "updated binary"), ("libgrpc.so", "updated library"), ("subdir/new-lib.so", "new library"));
        Release release = CreateRelease(archiveBytes);

        (CliUpdater updater, InMemoryFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            SuccessDownloadHandler(archiveBytes));

        bool newLibWasInstalled = false;
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromResult(OkOutcome("5.0.0\n")),
            _ =>
            {
                newLibWasInstalled = fileSystem.GetFile(newLib).Exists;
                return Task.FromResult(OkOutcome("4.0.0\n"));
            });

        fileSystem.AddFile(_fakeProcessPath, "old binary");
        fileSystem.AddFile(targetLib, "old library");

        // Act + Assert
        await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(release, _fakeProcessPath, progress: null, CancellationToken.None));

        (await fileSystem.GetFile(_fakeProcessPath).ReadAllTextAsync(CancellationToken.None)).Should().Be("old binary");
        (await fileSystem.GetFile(targetLib).ReadAllTextAsync(CancellationToken.None)).Should().Be("old library");
        fileSystem.GetFile(_fakeBackupPath).Exists.Should().BeFalse();
        fileSystem.GetFile(backupLib).Exists.Should().BeFalse();
        newLibWasInstalled.Should().BeTrue();
        fileSystem.GetFile(newLib).Exists.Should().BeFalse();
        await processRunner.Received(2).RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateAsync_EmptyArchive_ThrowsGraceful()
    {
        // Arrange
        byte[] archiveBytes = CreateArchiveBytes();
        (CliUpdater updater, _, _) = CreateUpdater(
            SuccessDownloadHandler(archiveBytes));
        Release release = CreateRelease(archiveBytes);

        // Act + Assert
        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(release, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("empty", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateAsync_PathTraversal_IsRejectedBeforeSwap()
    {
        byte[] archiveBytes = CreateArchiveBytes(("../etc/crontab", "malicious"));
        (CliUpdater updater, InMemoryFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            SuccessDownloadHandler(archiveBytes));
        Release release = CreateRelease(archiveBytes);

        // Act + Assert
        IOException ex = await Assert.ThrowsAsync<IOException>(
            () => updater.UpdateAsync(release, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("would extract outside", ex.Message, StringComparison.OrdinalIgnoreCase);

        fileSystem.GetFile(_fakeProcessPath).Exists.Should().BeFalse();
        fileSystem.GetFile(Path.Combine(_fakeInstallDir, "etc", "crontab")).Exists.Should().BeFalse();
        await processRunner.Received(1).RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    public async Task UpdateAsync_PreflightProcessFailure_DoesNotStageOrSwap(int? exitCode, bool timedOut, bool executableNotFound)
    {
        var (updater, fileSystem, processRunner) = CreateUpdater(SuccessDownloadHandler());
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(new ProcessOutcome(exitCode, "5.1.0", "failed", timedOut, executableNotFound));

        var exception = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, CancellationToken.None));

        Assert.Contains("before updating", exception.Message, StringComparison.Ordinal);
        fileSystem.GetDirectory(_fakeInstallDir).Exists.Should().BeFalse();
        fileSystem.AllFiles.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    public async Task UpdateAsync_VerificationProcessFailure_RollsBack(int? exitCode, bool timedOut, bool executableNotFound)
    {
        var (updater, fileSystem, processRunner) = CreateUpdater(SuccessDownloadHandler());
        fileSystem.AddFile(_fakeProcessPath, "old binary");
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.0.0\n"), new ProcessOutcome(exitCode, "5.1.0", "failed", timedOut, executableNotFound));

        var exception = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, CancellationToken.None));

        Assert.Contains("after installing", exception.Message, StringComparison.Ordinal);
        fileSystem.GetFile(_fakeBackupPath).Exists.Should().BeFalse();
        (await fileSystem.GetFile(_fakeProcessPath).ReadAllTextAsync(CancellationToken.None)).Should().Be("old binary");
    }

    [Fact]
    public async Task UpdateAsync_PreflightCancelled_DoesNotStageOrSwapAndReleasesLock()
    {
        var lockProvider = Substitute.For<IUpdateLockProvider>();
        var updateLock = Substitute.For<IDisposable>();
        lockProvider.Acquire(_fakeInstallDir).Returns(updateLock);
        var (updater, fileSystem, processRunner) = CreateUpdater(SuccessDownloadHandler(), lockProvider);
        using var cancellation = new CancellationTokenSource();
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), cancellation.Token).Returns(_ =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<ProcessOutcome>(cancellation.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, cancellation.Token));

        fileSystem.GetDirectory(_fakeInstallDir).Exists.Should().BeFalse();
        fileSystem.AllFiles.Should().BeEmpty();
        updateLock.Received(1).Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAsync_VerificationProcessThrows_RollsBackAndReleasesLock(bool cancelled)
    {
        var lockProvider = Substitute.For<IUpdateLockProvider>();
        var updateLock = Substitute.For<IDisposable>();
        lockProvider.Acquire(_fakeInstallDir).Returns(updateLock);
        var (updater, fileSystem, processRunner) = CreateUpdater(SuccessDownloadHandler(), lockProvider);
        fileSystem.AddFile(_fakeProcessPath, "old binary");
        using var cancellation = new CancellationTokenSource();
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), cancellation.Token).Returns(
            _ => Task.FromResult(OkOutcome("5.0.0\n")),
            _ =>
            {
                if (!cancelled) throw new IOException("process failed");
                cancellation.Cancel();
                return Task.FromCanceled<ProcessOutcome>(cancellation.Token);
            });

        if (cancelled)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, cancellation.Token));
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, cancellation.Token));
        }

        fileSystem.GetFile(_fakeBackupPath).Exists.Should().BeFalse();
        (await fileSystem.GetFile(_fakeProcessPath).ReadAllTextAsync(CancellationToken.None)).Should().Be("old binary");
        updateLock.Received(1).Dispose();
    }

    [Fact]
    public async Task UpdateAsync_NullRelease_ThrowsBeforeAcquiringLock()
    {
        var lockProvider = Substitute.For<IUpdateLockProvider>();
        var (updater, _, _) = CreateUpdater(SuccessDownloadHandler(), lockProvider);

        await Assert.ThrowsAsync<ArgumentNullException>(() => updater.UpdateAsync(null!, _fakeProcessPath, null, CancellationToken.None));

        lockProvider.DidNotReceive().Acquire(Arg.Any<string>());
    }

    [Fact]
    public async Task UpdateAsync_NullBinaryPath_ThrowsBeforeAcquiringLock()
    {
        var lockProvider = Substitute.For<IUpdateLockProvider>();
        var (updater, _, _) = CreateUpdater(SuccessDownloadHandler(), lockProvider);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => updater.UpdateAsync(_stableRelease, null!, null, CancellationToken.None));

        lockProvider.DidNotReceive().Acquire(Arg.Any<string>());
    }

    [Fact]
    public async Task UpdateAsync_EmptyBinaryPath_ThrowsBeforeAcquiringLock()
    {
        var lockProvider = Substitute.For<IUpdateLockProvider>();
        var (updater, _, _) = CreateUpdater(SuccessDownloadHandler(), lockProvider);

        var exception = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, string.Empty, null, CancellationToken.None));

        Assert.True(exception.IsUserError);
        lockProvider.DidNotReceive().Acquire(Arg.Any<string>());
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static (CliUpdater Updater, InMemoryFileSystem FileSystem, IProcessRunner ProcessRunner)
        CreateUpdater(StubHttpMessageHandler httpHandler, IUpdateLockProvider? updateLockProvider = null)
    {
        InMemoryFileSystem fileSystem = new();
        IProcessRunner processRunner = Substitute.For<IProcessRunner>();
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>()).Returns(OkOutcome("5.1.0\n"));
        if (updateLockProvider is null)
        {
            updateLockProvider = Substitute.For<IUpdateLockProvider>();
            updateLockProvider.Acquire(_fakeInstallDir).Returns(Substitute.For<IDisposable>());
        }

        var client = new HttpClient(httpHandler, disposeHandler: false)
        {
            BaseAddress = new Uri("https://cdn.functions.azure.com/"),
        };
        IHttpClientFactory httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(UpdateRegistration.HttpClientName).Returns(client);

        CliUpdater updater = new(
            httpClientFactory,
            fileSystem,
            processRunner,
            updateLockProvider,
            NullLogger<CliUpdater>.Instance);
        return (updater, fileSystem, processRunner);
    }

    private static void SeedFile(InMemoryFileSystem fileSystem, string path) => fileSystem.AddEmptyFile(path);

    private static Release CreateRelease(byte[] archiveBytes) =>
        _stableRelease with { Sha256Checksum = Convert.ToHexStringLower(SHA256.HashData(archiveBytes)) };

    private static byte[] CreateArchiveBytes(params (string Path, string Contents)[] files)
    {
        using MemoryStream stream = new();
        if (Release.ArchiveExtension is "zip")
        {
            using ZipArchive archive = new(stream, ZipArchiveMode.Create, leaveOpen: true);
            foreach ((string path, string contents) in files)
            {
                using StreamWriter writer = new(archive.CreateEntry(path).Open());
                writer.Write(contents);
            }
        }
        else
        {
            using GZipStream gzip = new(stream, CompressionLevel.Optimal, leaveOpen: true);
            using TarWriter archive = new(gzip, leaveOpen: true);
            foreach ((string path, string contents) in files)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(contents);
                TarEntry entry = new PaxTarEntry(TarEntryType.RegularFile, path)
                {
                    DataStream = new MemoryStream(bytes),
                };
                archive.WriteEntry(entry);
                entry.DataStream.Dispose();
            }
        }

        return stream.ToArray();
    }

    private static StubHttpMessageHandler SuccessDownloadHandler(byte[]? archiveBytes = null)
    {
        return new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(archiveBytes ?? _fakeArchiveBytes),
        });
    }

    private static ProcessOutcome OkOutcome(string stdout) =>
        new(ExitCode: 0, StandardOutput: stdout, StandardError: string.Empty, TimedOut: false, ExecutableNotFound: false);

    private sealed class RecordingProgress : IProgress<UpdateProgress>
    {
        public List<UpdateProgress> Values { get; } = [];

        public void Report(UpdateProgress value) => Values.Add(value);
    }
}
