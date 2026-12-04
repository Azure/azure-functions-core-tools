// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Monitor.OpenTelemetry.Exporter;
using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class CliTelemetryManager(
    IOptions<TelemetryStorageOptions> options,
    TelemetryDirectoryProvider directories,
    IFileSystem fileSystem,
    IProcessEnvironment processEnvironment)
{
    private const int FlushTimeoutMilliseconds = 3000;
    private readonly TelemetryStorageOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    private readonly TelemetryDirectoryProvider _directories = directories ?? throw new ArgumentNullException(nameof(directories));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly IProcessEnvironment _processEnvironment = processEnvironment ?? throw new ArgumentNullException(nameof(processEnvironment));
    private TracerProvider? _tracerProvider;
    private MeterProvider? _meterProvider;

    public bool HasAzureMonitor => _tracerProvider is not null && _meterProvider is not null;

    public void Initialize()
    {
        if (!_fileSystem.FileExists(_options.UploaderExecutablePath)
            || TelemetryConfiguration.HasApplicationIdentity(
                _processEnvironment.Get(TelemetryConfiguration.CloudRoleNameEnvironmentVariable),
                _processEnvironment.Get(TelemetryConfiguration.CloudRoleInstanceEnvironmentVariable),
                _processEnvironment.Get(TelemetryConfiguration.ComponentVersionEnvironmentVariable))
            || !CliTelemetry.TryGetConnectionString(out string? connectionString)
            || !_directories.TryCreateRoot(out string? telemetryRoot))
        {
            return;
        }

        _options.StorageDirectory = TelemetryStoragePath.CreatePartition(telemetryRoot, Constants.TelemetryInstrumentationKey);
        _options.LockFilePath = TelemetryStoragePath.CreateLockPath(telemetryRoot, Constants.TelemetryInstrumentationKey);
        string? statsbeatDisabled = _processEnvironment.Get(TelemetryConfiguration.DisableStatsbeatEnvironmentVariable);
        string? sdkStatsDisabled = _processEnvironment.Get(TelemetryConfiguration.DisableSdkStatsEnvironmentVariable);
        _processEnvironment.Set(TelemetryConfiguration.DisableStatsbeatEnvironmentVariable, bool.TrueString);
        _processEnvironment.Set(TelemetryConfiguration.DisableSdkStatsEnvironmentVariable, bool.TrueString);
        try
        {
            TelemetryExporterConfiguration.ConfigureProducerProcess();
            _tracerProvider = Sdk.CreateTracerProviderBuilder()
                .SetResourceBuilder(CliTelemetry.CreateResourceBuilder())
                .AddSource(CliTelemetry.SourceName)
                .AddAzureMonitorTraceExporter(options =>
                    TelemetryExporterConfiguration.Configure(options, connectionString, _options.StorageDirectory))
                .Build();
            _meterProvider = Sdk.CreateMeterProviderBuilder()
                .SetResourceBuilder(CliTelemetry.CreateResourceBuilder())
                .AddMeter(CliTelemetry.SourceName)
                .AddAzureMonitorMetricExporter(options =>
                    TelemetryExporterConfiguration.Configure(options, connectionString, _options.StorageDirectory))
                .Build();
        }
        finally
        {
            _processEnvironment.Set(TelemetryConfiguration.DisableStatsbeatEnvironmentVariable, statsbeatDisabled);
            _processEnvironment.Set(TelemetryConfiguration.DisableSdkStatsEnvironmentVariable, sdkStatsDisabled);
        }
    }

    public void Persist()
    {
        _tracerProvider?.ForceFlush(FlushTimeoutMilliseconds);
    }

    public void Shutdown()
    {
        _tracerProvider?.Dispose();
        _meterProvider?.Dispose();
        _tracerProvider = null;
        _meterProvider = null;
    }
}
