// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// File-system backed <see cref="ITelemetryStorage"/> over the exporter's offline storage directory.
/// </summary>
internal sealed class TelemetryStorage(TelemetryExportSettings settings) : ITelemetryStorage
{
    // Ready blobs end in ".blob"; blobs leased by an upload end in ".lock". Partially written ".tmp"
    // files are ignored so one orphaned by a crash can't keep the uploader alive.
    private static readonly string[] _pendingExtensions = [".blob", ".lock"];

    private static readonly EnumerationOptions _enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
    };

    private readonly TelemetryExportSettings _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    /// <inheritdoc/>
    public bool HasPendingTelemetry()
    {
        if (!Directory.Exists(_settings.StorageDirectory))
        {
            return false;
        }

        return Directory.EnumerateFiles(_settings.StorageDirectory, "*", _enumeration)
            .Any(path => _pendingExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
    }

    /// <inheritdoc/>
    public IDisposable? TryAcquireUploaderLock()
    {
        Directory.CreateDirectory(_settings.StorageDirectory);

        try
        {
            // The handle is the lock (exclusive on Windows, flock on Unix), so a crashed uploader
            // releases it automatically and a stale file left behind never blocks the next one.
            return new FileStream(_settings.UploaderLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
