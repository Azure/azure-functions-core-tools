// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.InteropServices;
using Azure.Functions.Cli.Common;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryRuntime(
    DiskActivityListener activityListener,
    DiskMetricListener metricListener,
    TelemetryUploadLauncher launcher,
    ITelemetryStorage storage,
    TelemetryOptions options) : IDisposable
{
    private readonly DiskActivityListener _activityListener =
        activityListener ?? throw new ArgumentNullException(nameof(activityListener));
    private readonly DiskMetricListener _metricListener = metricListener ?? throw new ArgumentNullException(nameof(metricListener));
    private readonly TelemetryUploadLauncher _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly TelemetryOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    public async Task CompleteAsync(string commandName, CancellationToken cancellationToken)
    {
        _metricListener.Flush();
        _storage.EnforceBounds(_options.StorageDirectory, _options);
        if (!_options.SuppressUpload && !string.Equals(commandName, "update", StringComparison.OrdinalIgnoreCase))
        {
            await _launcher.EnsureRunningAsync(cancellationToken);
        }
    }

    public void Dispose()
    {
        _activityListener.Dispose();
        _metricListener.Dispose();
    }
}

internal sealed class TelemetryRuntimeFactory(
    TelemetryDirectoryProvider directories,
    ITelemetryStorage storage,
    ITelemetryFileLock fileLock,
    IBackgroundProcessLauncher processLauncher,
    ITelemetryNoticeStore noticeStore,
    IProcessEnvironment environment,
    TimeProvider timeProvider,
    string configuredConnectionString)
{
    private readonly TelemetryDirectoryProvider _directories = directories ?? throw new ArgumentNullException(nameof(directories));
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly ITelemetryFileLock _fileLock = fileLock ?? throw new ArgumentNullException(nameof(fileLock));
    private readonly IBackgroundProcessLauncher _processLauncher =
        processLauncher ?? throw new ArgumentNullException(nameof(processLauncher));
    private readonly ITelemetryNoticeStore _noticeStore = noticeStore ?? throw new ArgumentNullException(nameof(noticeStore));
    private readonly IProcessEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly string _configuredConnectionString =
        configuredConnectionString ?? throw new ArgumentNullException(nameof(configuredConnectionString));

    public TelemetryRuntime? Create()
    {
        if (!_directories.TryCreateRoot(out string? telemetryRoot))
        {
            return null;
        }

        string funcHome = Path.GetDirectoryName(telemetryRoot)
            ?? throw new InvalidOperationException("The telemetry root must have a parent directory.");
        string? optOut = _environment.Get(TelemetryConfiguration.OptOutEnvironmentVariable);
        string? legacyOptOut = _environment.Get(TelemetryConfiguration.LegacyOptOutEnvironmentVariable);
        string? dotNetOptOut = _environment.Get(TelemetryConfiguration.DotNetOptOutEnvironmentVariable);
        bool isOptedOut = TelemetryConfiguration.IsOptedOut(optOut)
            || TelemetryConfiguration.IsOptedOut(legacyOptOut)
            || TelemetryConfiguration.IsOptedOut(dotNetOptOut);
        if (!TelemetryConfiguration.TryGetConnectionString(
                _configuredConnectionString,
                optOut,
                legacyOptOut,
                dotNetOptOut,
                out string? connectionString))
        {
            if (isOptedOut)
            {
                _storage.DeleteAll(telemetryRoot);
            }

            return null;
        }

        if (!_noticeStore.IsRecorded(funcHome))
        {
            return null;
        }

        TelemetryOptions options = CreateOptions(funcHome, telemetryRoot, connectionString);
        options.SuppressUpload = TelemetryConfiguration.IsOptedOut(
            _environment.Get(TelemetryConfiguration.SuppressUploadEnvironmentVariable));
        WorkloadBootMetricListener.EnsureRegistered();

        DiskMetricListener metricListener = new(_storage, options, _timeProvider);
        DiskActivityExporter activityExporter = new(_storage, options, _timeProvider, metricListener);
        DiskActivityListener activityListener = new(activityExporter);
        TelemetryUploadLauncher launcher = new(_storage, _fileLock, _processLauncher, options);
        return new(activityListener, metricListener, launcher, _storage, options);
    }

    internal static TelemetryOptions CreateOptions(string funcHome, string telemetryRoot, string connectionString) => new()
    {
        FuncHomeDirectory = funcHome,
        TelemetryRoot = telemetryRoot,
        StorageDirectory = TelemetryStoragePath.CreatePartition(telemetryRoot, connectionString),
        DrainLockFilePath = TelemetryStoragePath.CreateLockPath(telemetryRoot, connectionString, "drain"),
        LaunchLockFilePath = TelemetryStoragePath.CreateLockPath(telemetryRoot, connectionString, "launch"),
        ExecutablePath = Environment.ProcessPath ?? throw new InvalidOperationException("The current executable path is unavailable."),
        EntryAssemblyPath = GetEntryAssemblyPath(),
        ConnectionString = connectionString,
    };

    private static string? GetEntryAssemblyPath()
    {
        string commandPath = Environment.GetCommandLineArgs()[0];
        return string.Equals(Path.GetExtension(commandPath), ".dll", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(commandPath)
            : null;
    }
}

internal static class TelemetryResourceAttributes
{
    public const string InstallationId = "azure.functions.cli.installation_id";
}
