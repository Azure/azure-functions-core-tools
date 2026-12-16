// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryFileLockTests
{
    [Fact]
    public void TryAcquire_CompetingLease_ReturnsNullUntilReleased()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"func-telemetry-lock-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "uploader.lock");
        TelemetryFileLock fileLock = new();

        try
        {
            using IDisposable? first = fileLock.TryAcquire(path);
            IDisposable? competing = fileLock.TryAcquire(path);

            first.Should().NotBeNull();
            competing.Should().BeNull();

            first.Dispose();
            IDisposable? afterRelease = fileLock.TryAcquire(path);
            afterRelease.Should().NotBeNull();
            afterRelease.Dispose();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
