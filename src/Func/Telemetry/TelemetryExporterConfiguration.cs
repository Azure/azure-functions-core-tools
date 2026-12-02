// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Monitor.OpenTelemetry.Exporter;

namespace Azure.Functions.Cli.Telemetry;

internal static class TelemetryExporterConfiguration
{
    private const string StorageSubDirectoryName = "azure-functions-cli";

    public static void ConfigureProducerProcess()
    {
        ConfigureStorageIdentity();
        AppContext.SetSwitch("Azure.Monitor.OpenTelemetry.Exporter.PersistOnForceFlush", true);
        AppContext.SetSwitch("Azure.Monitor.OpenTelemetry.Exporter.DisablePersistOnShutdown", false);
        AppContext.SetData("Azure.Monitor.OpenTelemetry.Exporter.ShutdownDrainBudgetMilliseconds", 0);
    }

    public static void ConfigureUploaderProcess() => ConfigureStorageIdentity();

    public static void Configure(AzureMonitorExporterOptions options, string connectionString, string storageDirectory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);

        options.ConnectionString = connectionString;
        options.StorageDirectory = storageDirectory;
        options.EnableLiveMetrics = false;
        options.EnableStandardMetrics = false;
        options.EnablePerformanceCounters = false;
        options.EnableTraceBasedLogsSampler = false;
        options.TracesPerSecond = null;
        options.SamplingRatio = 1.0f;
        options.Retry.NetworkTimeout = TimeSpan.FromSeconds(5);
    }

    private static void ConfigureStorageIdentity()
    {
        AppContext.SetData("Azure.Monitor.OpenTelemetry.Exporter.StorageSubDirectory", StorageSubDirectoryName);
    }
}
