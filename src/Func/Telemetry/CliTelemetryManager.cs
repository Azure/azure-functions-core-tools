// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Telemetry;

internal sealed class WorkloadBootTelemetry
{
    public DateTimeOffset StartTimeUtc { get; private set; }

    public long DurationMilliseconds { get; private set; }

    public int WorkloadCount { get; private set; }

    public string? ErrorType { get; private set; }

    public bool HasValue { get; private set; }

    public void Record(DateTimeOffset startTimeUtc, long durationMilliseconds, int workloadCount, string? errorType)
    {
        StartTimeUtc = startTimeUtc;
        DurationMilliseconds = durationMilliseconds;
        WorkloadCount = workloadCount;
        ErrorType = errorType;
        HasValue = true;
    }
}

internal sealed class CliTelemetryManager(
    IOptions<TelemetryStorageOptions> options,
    TelemetryDirectoryProvider directories,
    ITelemetryStorage storage,
    IFileSystem fileSystem,
    IProcessEnvironment processEnvironment)
{
    private readonly TelemetryStorageOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    private readonly TelemetryDirectoryProvider _directories = directories ?? throw new ArgumentNullException(nameof(directories));
    private readonly ITelemetryStorage _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly IProcessEnvironment _processEnvironment = processEnvironment ?? throw new ArgumentNullException(nameof(processEnvironment));

    public bool IsEnabled { get; private set; }

    public void Initialize()
    {
        if (!_fileSystem.FileExists(_options.SourceUploaderExecutablePath)
            || !TelemetryConfiguration.TryGetConnectionString(
                Constants.TelemetryConnectionString,
                _processEnvironment.Get(TelemetryConfiguration.OptOutEnvironmentVariable),
                _processEnvironment.Get(TelemetryConfiguration.LegacyOptOutEnvironmentVariable),
                out string? connectionString)
            || !_directories.TryCreateRoot(out string? telemetryRoot))
        {
            return;
        }

        _options.StorageDirectory = TelemetryStoragePath.CreatePartition(telemetryRoot, connectionString);
        _options.FuncHomeDirectory = Path.GetDirectoryName(telemetryRoot)
            ?? throw new InvalidOperationException("The telemetry root must have a parent directory.");
        _options.LockFilePath = TelemetryStoragePath.CreateLockPath(telemetryRoot, connectionString, "drain");
        _options.LaunchLockFilePath = TelemetryStoragePath.CreateLockPath(telemetryRoot, connectionString, "launch");
        _options.RunnerDirectory = Path.Combine(telemetryRoot, "runners");
        IsEnabled = true;
    }

    public void Persist(TelemetryEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (IsEnabled)
        {
            _storage.Write(_options.StorageDirectory, envelope);
        }
    }

}
