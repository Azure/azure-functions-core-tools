// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryUploaderTests
{
    [Fact]
    public async Task DrainAsync_LockHeldByAnotherUploader_ReturnsImmediately()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire("lock").Returns((IDisposable?)null);
        TelemetryUploader uploader = CreateUploader(storage, fileLock);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        fileLock.Received(1).TryAcquire("lock");
        storage.DidNotReceive().HasPendingTelemetry(Arg.Any<string>());
    }

    [Fact]
    public async Task DrainAsync_NewWorkArrivesDuringExit_ReacquiresLockAndDrains()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        storage.HasPendingTelemetry("storage").Returns(true, false, true, false, false);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable firstLease = Substitute.For<IDisposable>();
        IDisposable secondLease = Substitute.For<IDisposable>();
        fileLock.TryAcquire("lock").Returns(firstLease, secondLease);
        TelemetryUploader uploader = CreateUploader(storage, fileLock);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        fileLock.Received(2).TryAcquire("lock");
        firstLease.Received(1).Dispose();
        secondLease.Received(1).Dispose();
    }

    [Fact]
    public async Task DrainAsync_Cancellation_ReleasesLock()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        storage.HasPendingTelemetry("storage").Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable lease = Substitute.For<IDisposable>();
        fileLock.TryAcquire("lock").Returns(lease);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        TelemetryUploader uploader = CreateUploader(storage, fileLock, TimeSpan.FromSeconds(1));

        Func<Task> act = () => uploader.DrainAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        lease.Received(1).Dispose();
    }

    [Fact]
    public async Task DrainAsync_MaximumRuntimeElapsed_PreservesBacklogAndReleasesLock()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        storage.HasPendingTelemetry("storage").Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable lease = Substitute.For<IDisposable>();
        fileLock.TryAcquire("lock").Returns(lease);
        TelemetryUploader uploader = CreateUploader(storage, fileLock, maximumRuntime: TimeSpan.Zero);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        lease.Received(1).Dispose();
        storage.Received().HasPendingTelemetry("storage");
    }

    private static TelemetryUploader CreateUploader(
        ITelemetryStorage storage,
        ITelemetryFileLock fileLock,
        TimeSpan? pollInterval = null,
        TimeSpan? maximumRuntime = null)
    {
        return new TelemetryUploader(
            storage,
            fileLock,
            TimeProvider.System,
            Options.Create(new TelemetryStorageOptions
            {
                StorageDirectory = "storage",
                LockFilePath = "lock",
                PollInterval = pollInterval ?? TimeSpan.Zero,
                MaximumRuntime = maximumRuntime ?? TimeSpan.FromMinutes(5),
            }));
    }
}
