// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Common.Processes;
using Azure.Functions.Cli.Update;
using CliIO = global::Azure.Functions.Cli.IO;
using IFileSystem = global::Azure.Functions.Cli.IO.IFileSystem;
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
    private static readonly string _fakeTempWorkDir = Path.GetFullPath(Path.Combine(_fakeInstallDir, ".func-update-work"));
    private static readonly string _fakeExtractDir = Path.GetFullPath(Path.Combine(_fakeInstallDir, ".func-update-extract"));
    private static readonly string _fakeExtractedBinary = Path.Combine(_fakeExtractDir, Path.GetFileName(_fakeProcessPath));
    private static readonly byte[] _fakeArchiveBytes = CreateArchiveBytes();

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
        (CliUpdater updater, IFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.0.0\n"), OkOutcome("5.1.0\n"));

        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);
        string archivePath = Path.Combine(_fakeTempWorkDir, $"func-update.{Release.ArchiveExtension}");
        CliIO.IFile downloadFile = fileSystem.GetFile(archivePath);
        CliIO.IFile installedFile = fileSystem.GetFile(_fakeProcessPath);
        CliIO.IFile extractedFile = fileSystem.GetFile(_fakeExtractedBinary);
        fileSystem.ClearReceivedCalls();
        downloadFile.ClearReceivedCalls();
        installedFile.ClearReceivedCalls();
        extractedFile.ClearReceivedCalls();

        // Act
        await updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None);

        // Assert: binary renamed to .old, new binary copied in
        fileSystem.GetFile(_fakeProcessPath).Received(1).MoveTo(_fakeBackupPath, true);
        fileSystem.GetFile(_fakeExtractedBinary).Received(1).CopyTo(_fakeProcessPath, true);

        await processRunner.Received(2).RunAsync(
            Arg.Is<ProcessRunRequest>(request => request.FileName == _fakeProcessPath
                && request.WorkingDirectory == _fakeInstallDir
                && request.Arguments.SequenceEqual(new[] { "--version" })
                && request.Timeout == TimeSpan.FromSeconds(30)),
            CancellationToken.None);
        Received.InOrder(() =>
        {
            _ = processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), CancellationToken.None);
            _ = downloadFile.Create();
            installedFile.MoveTo(_fakeBackupPath, true);
            extractedFile.CopyTo(_fakeProcessPath, true);
            _ = processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), CancellationToken.None);
        });
        downloadFile.Received(2).Open(Arg.Any<FileStreamOptions>());
    }

    [Fact]
    public async Task UpdateAsync_ResolvedExecutablePath_UpdatesAndVerifiesTarget()
    {
        string linkedProcessPath = Path.GetFullPath(Path.Combine("/fake", "links", "func"));
        string resolvedProcessPath = Path.GetFullPath(Path.Combine("/fake", "packages", "func", "func"));
        string resolvedInstallDir = Path.GetDirectoryName(resolvedProcessPath)!;
        string resolvedTempWorkDir = Path.Combine(resolvedInstallDir, ".func-update-work");
        string resolvedExtractDir = Path.Combine(resolvedInstallDir, ".func-update-extract");
        string extractedBinary = Path.Combine(resolvedExtractDir, Path.GetFileName(resolvedProcessPath));
        IUpdateLockProvider updateLockProvider = Substitute.For<IUpdateLockProvider>();
        updateLockProvider.Acquire(resolvedInstallDir).Returns(Substitute.For<IDisposable>());
        (CliUpdater updater, IFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            SuccessDownloadHandler(),
            updateLockProvider);

        SetExtractedFiles(fileSystem, resolvedExtractDir, extractedBinary);
        SetFileExists(fileSystem, resolvedProcessPath, true);

        await updater.UpdateAsync(_stableRelease, resolvedProcessPath, progress: null, CancellationToken.None);

        updateLockProvider.Received(1).Acquire(resolvedInstallDir);
        fileSystem.GetDirectory(resolvedInstallDir).Received(2).GetDirectory(Arg.Any<string>());
        fileSystem.GetFile(resolvedProcessPath).Received(1).MoveTo(resolvedProcessPath + ".old", true);
        fileSystem.GetFile(extractedBinary).Received(1).CopyTo(resolvedProcessPath, true);
        fileSystem.GetFile(linkedProcessPath).DidNotReceive().MoveTo(Arg.Any<string>(), Arg.Any<bool>());
        fileSystem.GetFile(Arg.Any<string>()).DidNotReceive().CopyTo(linkedProcessPath, Arg.Any<bool>());
        await processRunner.Received(2).RunAsync(
            Arg.Is<ProcessRunRequest>(request => request.FileName == resolvedProcessPath && request.WorkingDirectory == resolvedInstallDir),
            CancellationToken.None);
    }

    [Fact]
    public async Task UpdateAsync_VerificationOutputWithBuildMetadata_Succeeds()
    {
        (CliUpdater updater, IFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.1.0+abc1234\n"));
        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);

        await updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None);

        fileSystem.GetFile(_fakeExtractedBinary).Received(1).CopyTo(_fakeProcessPath, true);
    }

    [Fact]
    public async Task UpdateAsync_WithProgress_ReportsDownloadBytesAndPipelinePhases()
    {
        (CliUpdater updater, IFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());
        RecordingProgress progress = new();

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.1.0\n"));
        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);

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
        (CliUpdater updater, IFileSystem fileSystem, _) = CreateUpdater(
            httpHandler: SuccessDownloadHandler(),
            updateLockProvider);

        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Equal("another update", ex.Message);
        fileSystem.GetDirectory(_fakeInstallDir).DidNotReceive().GetDirectory(Arg.Any<string>());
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
        (CliUpdater updater, IFileSystem fileSystem, _) = CreateUpdater(handler, lockProvider);

        var ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.True(ex.IsUserError);
        Assert.Contains("Timed out", ex.Message, StringComparison.Ordinal);
        Assert.Contains("run 'func update' again", ex.Message, StringComparison.Ordinal);
        Assert.Same(failure, ex.InnerException);
        fileSystem.GetFile(_fakeExtractedBinary).DidNotReceive().CopyTo(Arg.Any<string>(), Arg.Any<bool>());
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
        (CliUpdater updater, IFileSystem fileSystem, _) = CreateUpdater(handler);

        var ex = await Assert.ThrowsAsync<OperationCanceledException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, cancellation.Token));

        Assert.Same(failure, ex);
        Assert.Equal(cancellation.Token, ex.CancellationToken);
    }

    [Fact]
    public async Task UpdateAsync_DownloadWriteFailure_PreservesIoError()
    {
        (CliUpdater updater, IFileSystem fileSystem, _) = CreateUpdater(SuccessDownloadHandler());
        var failure = new IOException("disk full");
        string archivePath = Path.Combine(_fakeTempWorkDir, $"func-update.{Release.ArchiveExtension}");
        fileSystem.GetFile(archivePath).Create(Arg.Any<bool>()).Returns<Stream>(_ => throw failure);

        var ex = await Assert.ThrowsAsync<IOException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Same(failure, ex);
    }

    [Fact]
    public async Task UpdateAsync_VerificationOutputMismatch_RollsBackInstallation()
    {
        // Arrange
        (CliUpdater updater, IFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("4.0.0\n")); // wrong version

        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);
        SetFileExists(fileSystem, _fakeBackupPath, true);

        // Act + Assert
        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("Verification failed", ex.Message, StringComparison.OrdinalIgnoreCase);

        fileSystem.GetFile(_fakeProcessPath).Received(1).MoveTo(_fakeBackupPath, true);
        fileSystem.GetFile(_fakeExtractedBinary).Received(1).CopyTo(_fakeProcessPath, true);
        fileSystem.GetFile(_fakeProcessPath).Received(1).Delete();
        fileSystem.GetFile(_fakeBackupPath).Received(1).MoveTo(_fakeProcessPath, false);
    }

    [Fact]
    public async Task UpdateAsync_SwapRenameFileFails_DoesNotRollbackAndRethrows()
    {
        // Arrange
        (CliUpdater updater, IFileSystem fileSystem, _) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);

        // The rename throws to simulate a locked file scenario
        fileSystem.GetFile(_fakeProcessPath).When(file => file.MoveTo(_fakeBackupPath, true))
            .Do(_ => throw new IOException("access denied"));

        // Act + Assert
        await Assert.ThrowsAsync<IOException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        // Swap never completed, so rollback should NOT attempt to restore backup
        fileSystem.GetFile(_fakeBackupPath).DidNotReceive().MoveTo(_fakeProcessPath, false);
    }

    [Fact]
    public async Task UpdateAsync_ChecksumMismatch_ThrowsGracefulBeforeExtract()
    {
        // Arrange — release carries an expected checksum that won't match
        Release releaseWithChecksum = _stableRelease with { Sha256Checksum = new('b', 64) };
        string actualChecksum = _stableRelease.Sha256Checksum;

        (CliUpdater updater, IFileSystem fileSystem, _) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        // Act + Assert
        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(releaseWithChecksum, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("Checksum mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(releaseWithChecksum.Sha256Checksum, ex.Message, StringComparison.Ordinal);
        Assert.Contains(actualChecksum, ex.Message, StringComparison.Ordinal);

        fileSystem.GetDirectory(_fakeExtractDir)
            .DidNotReceive()
            .EnumerateFiles(Arg.Any<string>(), Arg.Any<SearchOption>());
        fileSystem.GetFile(_fakeExtractedBinary).DidNotReceive().CopyTo(Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task UpdateAsync_MatchingChecksum_VerifiesBeforeExtraction()
    {
        (CliUpdater updater, IFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.1.0\n"));

        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);
        string archivePath = Path.Combine(_fakeTempWorkDir, $"func-update.{Release.ArchiveExtension}");
        CliIO.IFile archiveFile = fileSystem.GetFile(archivePath);
        CliIO.IDirectory extractedDirectory = fileSystem.GetDirectory(_fakeExtractDir);
        fileSystem.ClearReceivedCalls();
        archiveFile.ClearReceivedCalls();
        extractedDirectory.ClearReceivedCalls();

        // Act
        await updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None);

        archiveFile.Received(2).Open(Arg.Any<FileStreamOptions>());
        Received.InOrder(() =>
        {
            _ = archiveFile.Open(Arg.Any<FileStreamOptions>());
            _ = archiveFile.Open(Arg.Any<FileStreamOptions>());
            _ = extractedDirectory.EnumerateFiles(Arg.Any<string>(), Arg.Any<SearchOption>());
        });
    }

    [Fact]
    public async Task UpdateAsync_VerificationFailure_RollsBackAllFiles()
    {
        // Arrange — archive contains two files (e.g. func + a native dependency)
        string fakeLib = Path.Combine(_fakeExtractDir, "libgrpc.so");
        string targetLib = Path.Combine(_fakeInstallDir, "libgrpc.so");
        string backupLib = targetLib + ".old";

        (CliUpdater updater, IFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("4.0.0\n"));

        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary, fakeLib);
        SetFileExists(fileSystem, _fakeProcessPath, true);
        SetFileExists(fileSystem, targetLib, true);
        SetFileExists(fileSystem, _fakeBackupPath, true);
        SetFileExists(fileSystem, backupLib, true);

        // Act + Assert
        await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        // Both files were swapped
        fileSystem.GetFile(_fakeProcessPath).Received(1).MoveTo(_fakeBackupPath, true);
        fileSystem.GetFile(_fakeExtractedBinary).Received(1).CopyTo(_fakeProcessPath, true);
        fileSystem.GetFile(targetLib).Received(1).MoveTo(backupLib, true);
        fileSystem.GetFile(fakeLib).Received(1).CopyTo(targetLib, true);

        // Both files were rolled back
        fileSystem.GetFile(_fakeProcessPath).Received(1).Delete();
        fileSystem.GetFile(_fakeBackupPath).Received(1).MoveTo(_fakeProcessPath, false);
        fileSystem.GetFile(targetLib).Received(1).Delete();
        fileSystem.GetFile(backupLib).Received(1).MoveTo(targetLib, false);
        await processRunner.Received(2).RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateAsync_CopyFileFails_RollsBackAlreadyRenamedFile()
    {
        // Arrange — MoveFile succeeds (original renamed to .old) but CopyFile
        // throws (e.g. disk full). The entry is tracked before CopyFile so
        // rollback knows to restore the backup.
        (CliUpdater updater, IFileSystem fileSystem, _) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);
        SetFileExists(fileSystem, _fakeBackupPath, true);

        fileSystem.GetFile(_fakeExtractedBinary).When(file => file.CopyTo(_fakeProcessPath, true))
            .Do(_ => throw new IOException("disk full"));

        // Act + Assert
        await Assert.ThrowsAsync<IOException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        // The original was renamed to .old successfully
        fileSystem.GetFile(_fakeProcessPath).Received(1).MoveTo(_fakeBackupPath, true);

        // Rollback should restore it: delete the (non-existent) new file attempt,
        // then move .old back to the original path
        fileSystem.GetFile(_fakeBackupPath).Received(1).MoveTo(_fakeProcessPath, false);
    }

    [Fact]
    public async Task UpdateAsync_EmptyArchive_ThrowsGraceful()
    {
        // Arrange
        (CliUpdater updater, IFileSystem fileSystem, _) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        SetExtractedFiles(fileSystem, _fakeExtractDir);

        // Act + Assert
        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("empty", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UpdateAsync_PathTraversal_ThrowsGracefulBeforeSwap()
    {
        // Arrange — simulate an extracted file that escapes the extract directory
        string maliciousPath = Path.GetFullPath(Path.Combine(_fakeExtractDir, "..", "etc", "crontab"));

        (CliUpdater updater, IFileSystem fileSystem, IProcessRunner processRunner) = CreateUpdater(
            httpHandler: SuccessDownloadHandler());

        SetExtractedFiles(fileSystem, _fakeExtractDir, maliciousPath);

        // Act + Assert
        GracefulException ex = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, progress: null, CancellationToken.None));

        Assert.Contains("escapes the install directory", ex.Message, StringComparison.OrdinalIgnoreCase);

        // No file operations should have been attempted
        fileSystem.GetFile(Arg.Any<string>()).DidNotReceive().MoveTo(Arg.Any<string>(), Arg.Any<bool>());
        fileSystem.GetFile(Arg.Any<string>()).DidNotReceive().CopyTo(Arg.Any<string>(), Arg.Any<bool>());
        await processRunner.Received(1).RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    public async Task UpdateAsync_PreflightProcessFailure_DoesNotStageOrSwap(int? exitCode, bool timedOut, bool executableNotFound)
    {
        var (updater, fileSystem, processRunner) = CreateUpdater(SuccessDownloadHandler());
        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(new ProcessOutcome(exitCode, "5.1.0", "failed", timedOut, executableNotFound));

        var exception = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, CancellationToken.None));

        Assert.Contains("before updating", exception.Message, StringComparison.Ordinal);
        fileSystem.GetDirectory(_fakeInstallDir).DidNotReceive().GetDirectory(Arg.Any<string>());
        string archivePath = Path.Combine(_fakeTempWorkDir, $"func-update.{Release.ArchiveExtension}");
        fileSystem.GetFile(archivePath).DidNotReceive().Create(Arg.Any<bool>());
        fileSystem.GetFile(Arg.Any<string>()).DidNotReceive().MoveTo(Arg.Any<string>(), Arg.Any<bool>());
        fileSystem.GetFile(Arg.Any<string>()).DidNotReceive().CopyTo(Arg.Any<string>(), Arg.Any<bool>());
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(null, true, false)]
    [InlineData(null, false, true)]
    public async Task UpdateAsync_VerificationProcessFailure_RollsBack(int? exitCode, bool timedOut, bool executableNotFound)
    {
        var (updater, fileSystem, processRunner) = CreateUpdater(SuccessDownloadHandler());
        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);
        SetFileExists(fileSystem, _fakeBackupPath, true);
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), Arg.Any<CancellationToken>())
            .Returns(OkOutcome("5.0.0\n"), new ProcessOutcome(exitCode, "5.1.0", "failed", timedOut, executableNotFound));

        var exception = await Assert.ThrowsAsync<GracefulException>(
            () => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, CancellationToken.None));

        Assert.Contains("after installing", exception.Message, StringComparison.Ordinal);
        fileSystem.GetFile(_fakeExtractedBinary).Received(1).CopyTo(_fakeProcessPath, true);
        fileSystem.GetFile(_fakeBackupPath).Received(1).MoveTo(_fakeProcessPath, false);
    }

    [Fact]
    public async Task UpdateAsync_PreflightCancelled_DoesNotStageOrSwapAndReleasesLock()
    {
        var lockProvider = Substitute.For<IUpdateLockProvider>();
        var updateLock = Substitute.For<IDisposable>();
        lockProvider.Acquire(_fakeInstallDir).Returns(updateLock);
        var (updater, fileSystem, processRunner) = CreateUpdater(SuccessDownloadHandler(), lockProvider);
        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        using var cancellation = new CancellationTokenSource();
        processRunner.RunAsync(Arg.Any<ProcessRunRequest>(), cancellation.Token).Returns(_ =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<ProcessOutcome>(cancellation.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, cancellation.Token));

        fileSystem.GetDirectory(_fakeInstallDir).DidNotReceive().GetDirectory(Arg.Any<string>());
        fileSystem.GetFile(Arg.Any<string>()).DidNotReceive().MoveTo(Arg.Any<string>(), Arg.Any<bool>());
        fileSystem.GetFile(Arg.Any<string>()).DidNotReceive().CopyTo(Arg.Any<string>(), Arg.Any<bool>());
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
        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary);
        SetFileExists(fileSystem, _fakeProcessPath, true);
        SetFileExists(fileSystem, _fakeBackupPath, true);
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

        fileSystem.GetFile(_fakeBackupPath).Received(1).MoveTo(_fakeProcessPath, false);
        updateLock.Received(1).Dispose();
    }

    [Fact]
    public async Task UpdateAsync_CancelledBetweenCopies_RollsBackChangedFilesOnly()
    {
        var (updater, fileSystem, _) = CreateUpdater(SuccessDownloadHandler());
        string secondFile = Path.Combine(_fakeExtractDir, "second-file");
        SetExtractedFiles(fileSystem, _fakeExtractDir, _fakeExtractedBinary, secondFile);
        SetFileExists(fileSystem, _fakeProcessPath, true);
        SetFileExists(fileSystem, _fakeBackupPath, true);
        using var cancellation = new CancellationTokenSource();
        fileSystem.GetFile(_fakeExtractedBinary).When(file => file.CopyTo(_fakeProcessPath, true)).Do(_ => cancellation.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.UpdateAsync(_stableRelease, _fakeProcessPath, null, cancellation.Token));

        fileSystem.GetFile(_fakeBackupPath).Received(1).MoveTo(_fakeProcessPath, false);
        fileSystem.GetFile(secondFile).DidNotReceive().CopyTo(Arg.Any<string>(), Arg.Any<bool>());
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

    private static (CliUpdater Updater, IFileSystem FileSystem, IProcessRunner ProcessRunner)
        CreateUpdater(StubHttpMessageHandler httpHandler, IUpdateLockProvider? updateLockProvider = null)
    {
        IFileSystem fileSystem = CreateFileSystem();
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

    private static IFileSystem CreateFileSystem()
    {
        IFileSystem fileSystem = Substitute.For<IFileSystem>();
        Dictionary<string, CliIO.IFile> files = [];
        Dictionary<string, CliIO.IDirectory> directories = [];
        Dictionary<string, byte[]> contents = [];

        CliIO.IFile GetFile(string path)
        {
            if (!files.TryGetValue(path, out CliIO.IFile? file))
            {
                file = Substitute.For<CliIO.IFile>();
                file.FullName.Returns(path);
                file.FileSystem.Returns(fileSystem);
                file.Exists.Returns(false);
                file.Open(Arg.Any<FileStreamOptions>()).Returns(callInfo =>
                {
                    if (!contents.TryGetValue(path, out byte[]? bytes))
                    {
                        throw new FileNotFoundException();
                    }

                    return new MemoryStream(bytes, writable: false);
                });
                file.Create(Arg.Any<bool>()).Returns(_ => new PersistedMemoryStream(bytes =>
                {
                    contents[path] = bytes;
                    file.Exists.Returns(true);
                }));
                file.CopyTo(Arg.Any<string>(), Arg.Any<bool>()).Returns(callInfo =>
                {
                    string destinationPath = callInfo.ArgAt<string>(0);
                    CliIO.IFile destination = GetFile(destinationPath);
                    if (contents.TryGetValue(path, out byte[]? bytes))
                    {
                        contents[destinationPath] = bytes;
                    }

                    destination.Exists.Returns(true);
                    return destination;
                });
                file.MoveTo(Arg.Any<string>(), Arg.Any<bool>()).Returns(callInfo =>
                {
                    string destinationPath = callInfo.ArgAt<string>(0);
                    CliIO.IFile destination = GetFile(destinationPath);
                    if (contents.Remove(path, out byte[]? bytes))
                    {
                        contents[destinationPath] = bytes;
                    }

                    file.Exists.Returns(false);
                    destination.Exists.Returns(true);
                    return destination;
                });
                file.When(item => item.Delete()).Do(_ =>
                {
                    contents.Remove(path);
                    file.Exists.Returns(false);
                });
                files.Add(path, file);
            }

            return file;
        }

        CliIO.IDirectory GetDirectory(string path)
        {
            if (!directories.TryGetValue(path, out CliIO.IDirectory? directory))
            {
                directory = Substitute.For<CliIO.IDirectory>();
                directory.FullName.Returns(path);
                directory.Name.Returns(Path.GetFileName(path));
                directory.FileSystem.Returns(fileSystem);
                directory.Exists.Returns(false);
                directory.GetFile(Arg.Any<string>()).Returns(callInfo =>
                    GetFile(Path.Combine(path, callInfo.Arg<string>())));
                int tempIndex = 0;
                string[] tempPaths = [Path.Combine(path, ".func-update-work"), Path.Combine(path, ".func-update-extract")];
                directory.GetDirectory(Arg.Any<string>()).Returns(_ =>
                {
                    string tempPath = tempPaths[Math.Min(tempIndex, tempPaths.Length - 1)];
                    tempIndex++;
                    return GetDirectory(tempPath);
                });
                directory.EnumerateFiles(Arg.Any<string>(), Arg.Any<SearchOption>()).Returns([]);
                directory.EnumerateDirectories(Arg.Any<string>(), Arg.Any<SearchOption>()).Returns([]);
                directories.Add(path, directory);
            }

            return directory;
        }

        fileSystem.GetFile(Arg.Any<string>()).Returns(callInfo => GetFile(callInfo.Arg<string>()));
        fileSystem.GetDirectory(Arg.Any<string>()).Returns(callInfo => GetDirectory(callInfo.Arg<string>()));

        return fileSystem;
    }

    private static void SetExtractedFiles(IFileSystem fileSystem, string directoryPath, params string[] paths)
    {
        CliIO.IFile[] files = [.. paths.Select(fileSystem.GetFile)];
        foreach (CliIO.IFile file in files)
        {
            file.Exists.Returns(true);
            file.Create().Dispose();
        }

        fileSystem.GetDirectory(directoryPath)
            .EnumerateFiles(Arg.Any<string>(), Arg.Any<SearchOption>())
            .Returns(files);
    }

    private static void SetFileExists(IFileSystem fileSystem, string path, bool exists) =>
        fileSystem.GetFile(path).Exists.Returns(exists);

    private static byte[] CreateArchiveBytes()
    {
        using MemoryStream stream = new();
        if (Release.ArchiveExtension is "zip")
        {
            using ZipArchive archive = new(stream, ZipArchiveMode.Create, leaveOpen: true);
        }
        else
        {
            using GZipStream gzip = new(stream, CompressionLevel.Optimal, leaveOpen: true);
            using TarWriter archive = new(gzip, leaveOpen: true);
        }

        return stream.ToArray();
    }

    private sealed class PersistedMemoryStream(Action<byte[]> save) : MemoryStream
    {
        private readonly Action<byte[]> _save = save;
        private bool _saved;

        protected override void Dispose(bool disposing)
        {
            Save();

            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            Save();
            return base.DisposeAsync();
        }

        private void Save()
        {
            if (!_saved)
            {
                _saved = true;
                _save(ToArray());
            }
        }
    }

    private static StubHttpMessageHandler SuccessDownloadHandler()
    {
        byte[] fakeZipBytes = [0x50, 0x4B, 0x05, 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]; // empty zip end-of-central-dir
        return new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(_fakeArchiveBytes),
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
