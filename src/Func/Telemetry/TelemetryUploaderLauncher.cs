// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Decides whether a finished command should start the background telemetry uploader, and starts it.
/// </summary>
internal sealed class TelemetryUploaderLauncher(ITelemetryStorage storage, IUploaderProcessStarter starter)
{
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly IUploaderProcessStarter _starter = starter ?? throw new ArgumentNullException(nameof(starter));

    /// <summary>
    /// Starts the uploader when storage has telemetry and no uploader is running. Call after the
    /// command's telemetry pipeline has been disposed so its own data is already persisted.
    /// </summary>
    /// <returns><c>true</c> when an uploader process was started.</returns>
    public bool TryLaunch(string commandName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandName);

        // 'update' renamed the running binary to its fixed '.old' backup, so relaunching from the
        // current process path would pin that backup and block the next update. The next command
        // starts the uploader from the new binary instead.
        if (string.Equals(commandName, "update", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            if (!_storage.HasPendingTelemetry())
            {
                return false;
            }

            // Probe and release: the child takes the lock itself. A concurrent launch can still
            // race past this check, in which case the loser exits as soon as it starts.
            using (IDisposable? probe = _storage.TryAcquireUploaderLock())
            {
                if (probe is null)
                {
                    return false;
                }
            }

            _starter.Start();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
            or InvalidOperationException or PlatformNotSupportedException)
        {
            // Best-effort: telemetry stays in storage and a later command retries the upload.
            return false;
        }
    }
}
