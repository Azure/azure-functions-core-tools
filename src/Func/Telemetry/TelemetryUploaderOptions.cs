// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Timing for <see cref="TelemetryUploader"/>.
/// </summary>
internal sealed class TelemetryUploaderOptions
{
    /// <summary>
    /// Gets the longest the uploader stays alive. Covers the exporter's three-minute blob lease, so
    /// blobs a CLI process leased as it exited are reclaimed and sent within one uploader run.
    /// </summary>
    public TimeSpan MaxLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets how often the uploader checks storage and requests another upload.
    /// </summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);
}
