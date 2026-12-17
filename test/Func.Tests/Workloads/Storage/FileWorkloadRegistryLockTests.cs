// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests.Workloads.Storage;

public sealed class FileWorkloadRegistryLockTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("workload-lock-").FullName;
    private readonly WorkloadPathsOptions _paths;

    public FileWorkloadRegistryLockTests() => _paths = new WorkloadPathsOptions(_home);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task RunAsync_HeldByAnotherHandle_ThrowsBusyWithoutRunningAction()
    {
        using FileStream held = HoldLockFile();
        FileWorkloadRegistryLock registryLock = new(_paths, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));
        bool ran = false;

        Func<Task> act = () => registryLock.RunAsync(() => Task.FromResult(ran = true), TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<WorkloadBusyException>())
            .Which.InnerException.Should().BeAssignableTo<IOException>();
        ran.Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_HolderReleases_RunsAction()
    {
        FileStream held = HoldLockFile();
        FileWorkloadRegistryLock registryLock = new(_paths, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(20));

        Task<int> waiting = registryLock.RunAsync(() => Task.FromResult(42), TestContext.Current.CancellationToken);
        await held.DisposeAsync();

        (await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Should().Be(42);
    }

    [Fact]
    public async Task RunAsync_CanceledWhileWaiting_ThrowsOperationCanceled()
    {
        using FileStream held = HoldLockFile();
        FileWorkloadRegistryLock registryLock = new(_paths, TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(20));
        using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(100));

        Func<Task> act = () => registryLock.RunAsync(() => Task.FromResult(true), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task RunAsync_NestedForSameRegistry_DoesNotWaitForItself()
    {
        FileWorkloadRegistryLock outer = new(_paths, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));
        FileWorkloadRegistryLock inner = new(_paths, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));

        int result = await outer.RunAsync(
            () => inner.RunAsync(() => Task.FromResult(7), TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);

        result.Should().Be(7);
    }

    [Fact]
    public async Task RunAsync_ActionThrows_ReleasesLock()
    {
        FileWorkloadRegistryLock registryLock = new(_paths, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(20));

        Func<Task> failing = () => registryLock.RunAsync<bool>(
            () => throw new InvalidOperationException("boom"), TestContext.Current.CancellationToken);
        await failing.Should().ThrowExactlyAsync<InvalidOperationException>();

        using FileStream reacquired = HoldLockFile();
    }

    private FileStream HoldLockFile()
    {
        string lockPath = _paths.WorkloadRegistryPath + ".lock";
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        return new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
}
