// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

internal sealed class TelemetryStorageOptions
{
    public string StorageDirectory { get; set; } = string.Empty;

    public string LockFilePath { get; set; } = string.Empty;

    public string UploaderExecutablePath { get; set; } = string.Empty;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaximumRuntime { get; set; } = TimeSpan.FromMinutes(5);
}
