// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;

namespace Azure.Functions.Cli.Telemetry;

internal static class TelemetryStoragePath
{
    public static string CreatePartition(string telemetryRoot, string instrumentationKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentationKey);

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(instrumentationKey));
        return Path.Combine(telemetryRoot, "storage", Convert.ToHexStringLower(hash.AsSpan(0, 8)));
    }

    public static string CreateLockPath(string telemetryRoot, string instrumentationKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(instrumentationKey);

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(instrumentationKey));
        return Path.Combine(telemetryRoot, "locks", $"{Convert.ToHexStringLower(hash.AsSpan(0, 8))}.lock");
    }
}
