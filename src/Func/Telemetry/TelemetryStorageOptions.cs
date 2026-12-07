// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryStorageOptions
{
    public string StorageDirectory { get; set; } = string.Empty;

    public string FuncHomeDirectory { get; set; } = string.Empty;

    public string LockFilePath { get; set; } = string.Empty;

    public string LaunchLockFilePath { get; set; } = string.Empty;

    public string SourceUploaderExecutablePath { get; set; } = string.Empty;

    public string RunnerDirectory { get; set; } = string.Empty;

    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaximumRuntime { get; set; } = TimeSpan.FromMinutes(5);

    public int MaximumBatchSize { get; set; } = 512;
}
