// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryUploaderLauncher(
    ITelemetryStorage storage,
    ITelemetryFileLock fileLock,
    TelemetryUploaderExecutable executable,
    IBackgroundProcessLauncher processLauncher,
    IOptions<TelemetryStorageOptions> options)
{
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly ITelemetryFileLock _fileLock = fileLock ?? throw new ArgumentNullException(nameof(fileLock));
    private readonly TelemetryUploaderExecutable _executable = executable ?? throw new ArgumentNullException(nameof(executable));
    private readonly IBackgroundProcessLauncher _processLauncher = processLauncher ?? throw new ArgumentNullException(nameof(processLauncher));
    private readonly TelemetryStorageOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));

    public async Task EnsureRunningAsync(CancellationToken cancellationToken)
    {
        if (!_storage.HasPendingTelemetry(_options.StorageDirectory))
        {
            return;
        }

        using (IDisposable? lease = _fileLock.TryAcquire(_options.LaunchLockFilePath))
        {
            if (lease is null)
            {
                return;
            }

            if (_storage.HasPendingTelemetry(_options.StorageDirectory))
            {
                string executablePath = await _executable.PrepareAsync(cancellationToken);
                _processLauncher.Start(executablePath, _options.StorageDirectory, _options.FuncHomeDirectory);
            }
        }
    }
}

internal class TelemetryUploaderExecutable(IOptions<TelemetryStorageOptions> options)
{
    private readonly TelemetryStorageOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));

    public virtual async Task<string> PrepareAsync(CancellationToken cancellationToken)
    {
        string hash = await ComputeHashAsync(_options.SourceUploaderExecutablePath, cancellationToken);
        string destinationDirectory = Path.Combine(_options.RunnerDirectory, hash);
        CreatePrivateDirectory(destinationDirectory);

        string destinationPath = Path.Combine(destinationDirectory, Path.GetFileName(_options.SourceUploaderExecutablePath));
        if (File.Exists(destinationPath))
        {
            string existingHash = await ComputeHashAsync(destinationPath, cancellationToken);
            if (!string.Equals(hash, existingHash, StringComparison.Ordinal))
            {
                File.Delete(destinationPath);
            }
        }

        if (!File.Exists(destinationPath))
        {
            string temporaryPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.Copy(_options.SourceUploaderExecutablePath, temporaryPath);
                string copiedHash = await ComputeHashAsync(temporaryPath, cancellationToken);
                if (!string.Equals(hash, copiedHash, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("The copied telemetry uploader failed integrity validation.");
                }

                try
                {
                    File.Move(temporaryPath, destinationPath);
                }
                catch (IOException) when (File.Exists(destinationPath))
                {
                    // Another foreground process published the same verified executable.
                }
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                destinationPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        TryDeleteOneOldVersion(destinationDirectory);
        return destinationPath;
    }

    private static async Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }

    private void TryDeleteOneOldVersion(string currentDirectory)
    {
        if (!Directory.Exists(_options.RunnerDirectory))
        {
            return;
        }

        string? staleDirectory = Directory.EnumerateDirectories(_options.RunnerDirectory)
            .Where(path => !string.Equals(path, currentDirectory, StringComparison.OrdinalIgnoreCase))
            .OrderBy(Directory.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (staleDirectory is null)
        {
            return;
        }

        try
        {
            Directory.Delete(staleDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A previous helper can remain mapped while it finishes uploading.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup must not prevent launching the current helper.
        }
    }

    private static void CreatePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"Telemetry runner directory '{path}' cannot be a reparse point.");
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
