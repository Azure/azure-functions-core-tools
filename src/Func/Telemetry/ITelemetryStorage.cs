// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Inspects the shared telemetry offline storage and coordinates the single background uploader.
/// </summary>
internal interface ITelemetryStorage
{
    /// <summary>
    /// Returns <c>true</c> when persisted telemetry, including blobs leased by an in-flight upload, is waiting to be sent.
    /// </summary>
    /// <exception cref="IOException">The storage directory could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The storage directory could not be read.</exception>
    public bool HasPendingTelemetry();

    /// <summary>
    /// Takes the cross-process uploader lock, or returns <c>null</c> when another uploader holds it.
    /// </summary>
    /// <exception cref="IOException">The storage directory could not be created.</exception>
    /// <exception cref="UnauthorizedAccessException">The storage directory could not be created.</exception>
    public IDisposable? TryAcquireUploaderLock();
}
