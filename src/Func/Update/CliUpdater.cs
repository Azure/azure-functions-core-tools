// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Formats.Tar;
using System.IO.Compression;
using Azure.Functions.Cli.IO;
using IO = Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Common.Processes;
using Microsoft.Extensions.Logging;
using Semver;

namespace Azure.Functions.Cli.Update;

/// <inheritdoc cref="ICliUpdater" />
internal sealed partial class CliUpdater(
    IHttpClientFactory httpClientFactory,
    IO.IFileSystem fileSystem,
    IProcessRunner processRunner,
    IUpdateLockProvider updateLockProvider,
    ILogger<CliUpdater> logger) : ICliUpdater
{
    private const string OldFileSuffix = ".old";

    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
    private readonly IO.IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly IProcessRunner _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    private readonly IUpdateLockProvider _updateLockProvider = updateLockProvider ?? throw new ArgumentNullException(nameof(updateLockProvider));
    private readonly ILogger<CliUpdater> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public async Task UpdateAsync(Release release, string binaryPath, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(binaryPath);

        if (binaryPath.Length == 0)
        {
            throw new GracefulException("Could not determine the current func installation path.", isUserError: true);
        }

        string installDir = Path.GetDirectoryName(binaryPath)!;
        using IDisposable updateLock = _updateLockProvider.Acquire(installDir);

        // Load process-launch dependencies while the original single-file bundle is still available.
        ProcessOutcome preflight = await _processRunner.RunAsync(
            new ProcessRunRequest(binaryPath, ["--version"], installDir, TimeSpan.FromSeconds(30)),
            cancellationToken);
        if (preflight.ExitCode is not 0)
        {
            throw new GracefulException(
                "Could not run the current func executable before updating. " +
                "Check that 'func --version' runs successfully and try again.",
                isUserError: true);
        }

        // Stage the download on the same volume as the install directory so
        // File.Move never crosses volume boundaries.
        using IO.TempDirectory tempWorkDir = _fileSystem.GetDirectory(installDir).CreateTempSubDirectory();
        string archivePath = Path.Combine(tempWorkDir.FullName, $"func-update.{Release.ArchiveExtension}");
        using IO.TempDirectory extractDir = _fileSystem.GetDirectory(installDir).CreateTempSubDirectory();

        // Tracks files that were successfully swapped so we can roll them back.
        List<(string TargetPath, string BackupPath)> swappedFiles = [];

        try
        {
            Log.DownloadingVersion(_logger, release.Version);
            progress?.Report(new UpdateProgress(UpdatePhase.Downloading));
            await DownloadAsync(release, archivePath, progress, cancellationToken);

            await VerifyChecksumAsync(release, archivePath, cancellationToken);

            Log.ExtractingUpdatePackage(_logger);
            progress?.Report(new UpdateProgress(UpdatePhase.Extracting));
            try
            {
                ExtractArchive(archivePath, extractDir.FullName);
            }
            catch (InvalidDataException ex)
            {
                throw new GracefulException(
                    $"Failed to extract the downloaded package for func {release.Version}. The archive may be corrupt. Try running 'func update' again.",
                    ex,
                    isUserError: true);
            }

            IFile[] extractedFiles = [.. _fileSystem.GetDirectory(extractDir.FullName).EnumerateFiles(searchOption: SearchOption.AllDirectories)];
            if (extractedFiles.Length == 0)
            {
                throw new GracefulException(
                    $"The downloaded archive for func {release.Version} is empty.",
                    isUserError: true);
            }

            Log.UpdatingFiles(_logger, extractedFiles.Length);
            progress?.Report(new UpdateProgress(UpdatePhase.Installing));

            foreach (IFile extractedFile in extractedFiles)
            {
                string relativePath = Path.GetRelativePath(extractDir.FullName, extractedFile.FullName);

                // Defense-in-depth against zip-slip: reject any path that escapes
                // the install directory. .NET's extraction APIs already prevent
                // this, but we validate as a second layer.
                if (relativePath.StartsWith("..", StringComparison.Ordinal))
                {
                    throw new GracefulException(
                        $"The archive contains a path that escapes the install directory: '{relativePath}'. " +
                        "This may indicate a corrupted or tampered archive.",
                        isUserError: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                string targetPath = Path.Combine(installDir, relativePath);
                string backupPath = targetPath + OldFileSuffix;

                // Ensure the target subdirectory exists (archive may contain nested structure)
                if (Path.GetDirectoryName(targetPath) is { } targetDir)
                {
                    _fileSystem.GetDirectory(targetDir).Create();
                }

                if (_fileSystem.GetFile(targetPath).Exists)
                {
                    _fileSystem.GetFile(targetPath).MoveTo(backupPath, overwrite: true);
                }

                // Track before CopyFile so rollback can restore the backup even
                // if the copy fails (e.g. disk full).
                swappedFiles.Add((targetPath, backupPath));
                extractedFile.CopyTo(targetPath, overwrite: true);
            }

            progress?.Report(new UpdateProgress(UpdatePhase.Verifying));
            await VerifyAsync(release, binaryPath, installDir, cancellationToken);

            // Best-effort removal of backups; on Windows the running exe may
            // still be locked, in which case it gets overwritten on the next update.
            foreach ((string _, string backupPath) in swappedFiles)
            {
                TryDeleteFile(backupPath);
            }

            Log.InstalledSuccessfully(_logger, release.Version);
        }
        catch (Exception)
        {
            if (swappedFiles.Count > 0)
            {
                TryRollback(swappedFiles, installDir);
            }

            throw;
        }
    }

    private void TryRollback(List<(string TargetPath, string BackupPath)> swappedFiles, string installDir)
    {
        bool anyFailed = false;

        foreach ((string targetPath, string backupPath) in swappedFiles)
        {
            try
            {
                // Remove the new file that was copied in
                if (_fileSystem.GetFile(targetPath).Exists)
                {
                    _fileSystem.GetFile(targetPath).Delete();
                }

                // Restore the backup if one was created
                if (_fileSystem.GetFile(backupPath).Exists)
                {
                    _fileSystem.GetFile(backupPath).MoveTo(targetPath);
                }
            }
            catch (Exception ex)
            {
                anyFailed = true;
                Log.RollbackFileFailed(_logger, ex, targetPath);
            }
        }

        if (anyFailed)
        {
            Log.RollbackFailed(_logger, installDir);
        }
        else
        {
            Log.PreviousVersionRestored(_logger);
        }
    }

    private async Task DownloadAsync(Release release, string zipPath, IProgress<UpdateProgress>? progress, CancellationToken cancellationToken)
    {
        try
        {
            using HttpClient httpClient = _httpClientFactory.CreateClient(UpdateRegistration.HttpClientName);
            using HttpResponseMessage response = await httpClient.GetAsync(
                release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new GracefulException(
                    $"CDN returned {(int)response.StatusCode} while downloading func {release.Version}. Try again later.",
                    isUserError: true);
            }

            long? totalBytes = response.Content.Headers.ContentLength;
            await using Stream content = await response.Content.ReadAsStreamAsync(cancellationToken);

            // Reporting on reads enables live progress while preserving the existing file-writer abstraction.
            Stream source = progress is null
                ? content
                : new ProgressReadStream(content, totalBytes, progress);

            await _fileSystem.GetFile(zipPath).WriteAsync(source, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new GracefulException(
                $"Could not reach the CDN to download func {release.Version}. Check your connection and run 'func update' again.",
                ex,
                isUserError: true);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GracefulException(
                $"Timed out while downloading func {release.Version}. Check your connection and run 'func update' again.",
                ex,
                isUserError: true);
        }
    }

    private async Task VerifyChecksumAsync(Release release, string filePath, CancellationToken cancellationToken)
    {
        string actual = Convert.ToHexStringLower(await _fileSystem.GetFile(filePath).GetHashAsync(cancellationToken));

        if (!string.Equals(actual, release.Sha256Checksum, StringComparison.OrdinalIgnoreCase))
        {
            throw new GracefulException(
                $"Checksum mismatch for func {release.Version}. " +
                $"Expected '{release.Sha256Checksum}' but got '{actual}'. " +
                "Try running 'func update' again.",
                isUserError: true);
        }

        Log.ChecksumVerified(_logger, release.Version);
    }

    private async Task VerifyAsync(Release release, string binaryPath, string installDir, CancellationToken cancellationToken)
    {
        ProcessOutcome outcome = await _processRunner.RunAsync(
            new ProcessRunRequest(binaryPath, ["--version"], installDir, TimeSpan.FromSeconds(30)),
            cancellationToken);

        if (outcome.ExitCode is not 0 || !VersionOutputMatches(outcome.StandardOutput, release.Version))
        {
            throw new GracefulException(
                $"Verification failed after installing func {release.Version}. " +
                $"The binary reported: '{outcome.StandardOutput.Trim()}'.",
                isUserError: true);
        }
    }

    private static bool VersionOutputMatches(string output, SemVersion expectedVersion)
    {
        foreach (string line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (SemVersion.TryParse(line, SemVersionStyles.Strict, out SemVersion? reportedVersion) &&
                SemVersion.PrecedenceComparer.Compare(reportedVersion, expectedVersion) == 0)
            {
                return true;
            }
        }

        return false;
    }

    private void ExtractArchive(string archivePath, string destinationDirectory)
    {
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipFile.ExtractToDirectory(_fileSystem.GetFile(archivePath), _fileSystem.GetDirectory(destinationDirectory), overwriteFiles: true);
        }
        else if (archivePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            TarFile.ExtractToDirectory(_fileSystem.GetFile(archivePath), _fileSystem.GetDirectory(destinationDirectory), overwriteFiles: true);
        }
        else
        {
            throw new GracefulException(
                $"Unsupported archive format: '{Path.GetFileName(archivePath)}'. Expected .zip or .tar.gz.",
                isUserError: true);
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            _fileSystem.GetFile(path).Delete();
        }
        catch (Exception ex)
        {
            // On Windows the running exe may be locked; it'll be overwritten
            // on the next update via MoveFile with overwrite: true.
            Log.CouldNotRemoveOldFile(_logger, ex, path);
        }
    }

    private static partial class Log
    {
        [LoggerMessage(LogLevel.Information, "Downloading func {Version}.")]
        public static partial void DownloadingVersion(ILogger logger, object version);

        [LoggerMessage(LogLevel.Information, "Extracting update package.")]
        public static partial void ExtractingUpdatePackage(ILogger logger);

        [LoggerMessage(LogLevel.Information, "Updating {Count} file(s).")]
        public static partial void UpdatingFiles(ILogger logger, int count);

        [LoggerMessage(LogLevel.Information, "func {Version} installed successfully.")]
        public static partial void InstalledSuccessfully(ILogger logger, object version);

        [LoggerMessage(LogLevel.Debug, "Could not remove {File}; it will be overwritten on the next update.")]
        public static partial void CouldNotRemoveOldFile(ILogger logger, Exception ex, string file);

        [LoggerMessage(LogLevel.Error, "The installation at {InstallDir} may be in an inconsistent state. Some files could not be rolled back.")]
        public static partial void RollbackFailed(ILogger logger, string installDir);

        [LoggerMessage(LogLevel.Error, "Could not restore {File} during rollback.")]
        public static partial void RollbackFileFailed(ILogger logger, Exception ex, string file);

        [LoggerMessage(LogLevel.Information, "Previous version restored.")]
        public static partial void PreviousVersionRestored(ILogger logger);

        [LoggerMessage(LogLevel.Debug, "Checksum verified for {Version}.")]
        public static partial void ChecksumVerified(ILogger logger, object version);
    }
}
