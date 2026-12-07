// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Monitor.OpenTelemetry.Exporter;

namespace Azure.Functions.Cli.TelemetryUploader;

internal static class TelemetryExporterConfiguration
{
    public static void Configure(AzureMonitorExporterOptions options, string connectionString, string storageDirectory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);

        options.ConnectionString = connectionString;
        options.StorageDirectory = storageDirectory;
        options.DisableOfflineStorage = false;
        options.EnableLiveMetrics = false;
        options.EnableStandardMetrics = false;
        options.EnablePerformanceCounters = false;
        options.EnableTraceBasedLogsSampler = false;
        options.TracesPerSecond = null;
        options.SamplingRatio = 1.0f;
        options.Retry.NetworkTimeout = TimeSpan.FromSeconds(5);
    }
}
