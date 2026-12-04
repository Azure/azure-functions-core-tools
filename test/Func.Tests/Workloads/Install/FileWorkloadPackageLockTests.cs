// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Install;

namespace Azure.Functions.Cli.Tests.Workloads.Install;

public sealed class FileWorkloadPackageLockTests : IDisposable
{
    private readonly string _packageDirectory = Path.Combine(
        Directory.CreateTempSubdirectory("workload-lock-").FullName, "example.workload");

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_packageDirectory)!, recursive: true);

    [Fact]
    public async Task AcquireAsync_WhileHeld_WaitsUntilReleased()
    {
        FileWorkloadPackageLock packageLock = new(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(10));
        IDisposable held = await packageLock.AcquireAsync(_packageDirectory, TestContext.Current.CancellationToken);

        Task<IDisposable> waiting = packageLock.AcquireAsync(_packageDirectory, TestContext.Current.CancellationToken);

        // The first attempt runs before AcquireAsync returns, so an incomplete task already failed to take the lock.
        waiting.IsCompleted.Should().BeFalse();
        held.Dispose();
        using IDisposable acquired = await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        File.Exists(Path.Combine(_packageDirectory, FileWorkloadPackageLock.LockFileName)).Should().BeTrue();
    }

    [Fact]
    public async Task AcquireAsync_HeldPastWaitLimit_ThrowsWorkloadBusyException()
    {
        FileWorkloadPackageLock packageLock = new(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(10));
        using IDisposable held = await packageLock.AcquireAsync(_packageDirectory, TestContext.Current.CancellationToken);

        Func<Task> act = () => packageLock.AcquireAsync(_packageDirectory, TestContext.Current.CancellationToken);

        WorkloadBusyException exception = (await act.Should().ThrowExactlyAsync<WorkloadBusyException>()).Which;
        exception.Message.Should().Contain("'example.workload'").And.Contain("try again");
        exception.InnerException.Should().BeOfType<IOException>();
    }

    [Fact]
    public async Task AcquireAsync_CancelledWhileWaiting_ThrowsOperationCanceledException()
    {
        FileWorkloadPackageLock packageLock = new(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(10));
        using IDisposable held = await packageLock.AcquireAsync(_packageDirectory, TestContext.Current.CancellationToken);
        using CancellationTokenSource cancellation = new();
        Task<IDisposable> waiting = packageLock.AcquireAsync(_packageDirectory, cancellation.Token);

        cancellation.Cancel();

        await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<OperationCanceledException>();
    }
}
