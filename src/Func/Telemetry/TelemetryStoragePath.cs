// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;

namespace Azure.Functions.Cli.Telemetry;

internal static class TelemetryStoragePath
{
    public static string CreatePartition(string telemetryRoot, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(connectionString));
        return Path.Combine(telemetryRoot, "storage", Convert.ToHexStringLower(hash.AsSpan(0, 8)));
    }

    public static string CreateLockPath(string telemetryRoot, string connectionString, string lockName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(lockName);

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(connectionString));
        return Path.Combine(telemetryRoot, "locks", $"{Convert.ToHexStringLower(hash.AsSpan(0, 8))}.{lockName}.lock");
    }
}
