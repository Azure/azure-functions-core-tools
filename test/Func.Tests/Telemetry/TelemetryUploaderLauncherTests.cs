// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryUploaderLauncherTests
{
    private static readonly TelemetryStorageOptions _options = new()
    {
        StorageDirectory = Path.Combine("home", "telemetry", "storage"),
        LockFilePath = Path.Combine("home", "telemetry", "uploader.lock"),
        UploaderExecutablePath = Path.Combine("install", "func-telemetry"),
    };

    [Fact]
    public void EnsureRunning_NoPendingTelemetry_DoesNotLaunch()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploaderLauncher launcher = CreateLauncher(storage, fileLock, processLauncher);

        launcher.EnsureRunning();

        fileLock.DidNotReceive().TryAcquire(Arg.Any<string>());
        processLauncher.DidNotReceive().Start(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void EnsureRunning_AnotherUploaderOwnsLock_DoesNotLaunch()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        storage.HasPendingTelemetry(_options.StorageDirectory).Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire(_options.LockFilePath).Returns((IDisposable?)null);
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploaderLauncher launcher = CreateLauncher(storage, fileLock, processLauncher);

        launcher.EnsureRunning();

        processLauncher.DidNotReceive().Start(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public void EnsureRunning_PendingTelemetryAndLockAvailable_LaunchesUploader()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        storage.HasPendingTelemetry(_options.StorageDirectory).Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable lease = Substitute.For<IDisposable>();
        fileLock.TryAcquire(_options.LockFilePath).Returns(lease);
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploaderLauncher launcher = CreateLauncher(storage, fileLock, processLauncher);

        launcher.EnsureRunning();

        lease.Received(1).Dispose();
        processLauncher.Received(1).Start(_options.UploaderExecutablePath, Path.Combine("home", "telemetry"));
    }

    private static TelemetryUploaderLauncher CreateLauncher(
        ITelemetryStorage storage,
        ITelemetryFileLock fileLock,
        IBackgroundProcessLauncher processLauncher)
    {
        return new TelemetryUploaderLauncher(storage, fileLock, processLauncher, Options.Create(_options));
    }
}
