// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// An exporter connected to offline storage that uploads persisted telemetry until disposed.
/// </summary>
internal interface ITelemetryUploadSession : IDisposable
{
    /// <summary>
    /// Starts an upload of everything in storage without waiting for it, reclaiming expired leases first.
    /// </summary>
    public void RequestUpload();
}
