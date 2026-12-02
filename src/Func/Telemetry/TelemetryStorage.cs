// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace Azure.Functions.Cli.Telemetry;

internal interface ITelemetryStorage
{
    public bool HasPendingTelemetry(string storageDirectory);
}

internal sealed class TelemetryStorage : ITelemetryStorage
{
    public bool HasPendingTelemetry(string storageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);

        return Directory.Exists(storageDirectory)
            && Directory.EnumerateFiles(storageDirectory, "*", SearchOption.AllDirectories).Any();
    }
}
