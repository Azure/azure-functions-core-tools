// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

/// <summary>
/// Builds the OpenTelemetry pipelines used by CLI commands and the background telemetry uploader.
/// </summary>
internal interface ITelemetryPipelineFactory
{
    /// <summary>
    /// Builds the providers that record CLI spans and metrics. Call before starting any CLI activity.
    /// </summary>
    public TelemetryPipeline CreateCommandPipeline(TelemetryExportSettings settings);

    /// <summary>
    /// Builds an exporter that records nothing and only uploads telemetry already in offline storage.
    /// </summary>
    public ITelemetryUploadSession CreateUploadSession(TelemetryExportSettings settings);
}
