// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Owns the OpenTelemetry providers for a CLI process. Disposing shuts them down, which persists
/// pending telemetry to the exporter's offline storage.
/// </summary>
internal sealed class TelemetryPipeline(TracerProvider tracerProvider, MeterProvider meterProvider) : IDisposable
{
    private readonly TracerProvider _tracerProvider = tracerProvider ?? throw new ArgumentNullException(nameof(tracerProvider));
    private readonly MeterProvider _meterProvider = meterProvider ?? throw new ArgumentNullException(nameof(meterProvider));

    public void Dispose()
    {
        _tracerProvider.Dispose();
        _meterProvider.Dispose();
    }
}
