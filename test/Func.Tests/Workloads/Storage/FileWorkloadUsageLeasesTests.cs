// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests.Workloads.Storage;

public sealed class FileWorkloadUsageLeasesTests : IDisposable
{
    private readonly string _packageDirectory = Directory.CreateTempSubdirectory("workload-leases-").FullName;
    private readonly string _install;
    private readonly string _trash;

    public FileWorkloadUsageLeasesTests()
    {
        _install = Directory.CreateDirectory(Path.Combine(_packageDirectory, "1.0.0")).FullName;
        File.WriteAllText(Path.Combine(_install, "payload.txt"), "payload");
        _trash = Path.Combine(_packageDirectory, ".trash-test");
    }

    public void Dispose() => Directory.Delete(_packageDirectory, recursive: true);

    [Fact]
    public async Task TryRetire_LeasedByAnotherHolder_KeepsDirectoryUntilReleased()
    {
        using FileWorkloadUsageLeases retiring = new();
        retiring.EnableLeases(_install);
        FileWorkloadUsageLeases otherProcess = new();
        (await otherProcess.AcquireAsync(_install, TestContext.Current.CancellationToken)).Should().BeTrue();

        retiring.TryRetire(_install, _trash).Should().BeFalse();
        File.ReadAllText(Path.Combine(_install, "payload.txt")).Should().Be("payload");
        File.Exists(FileWorkloadUsageLeases.GetLeasePath(_install)).Should().BeTrue("a failed retire must keep the lease file");

        otherProcess.Dispose();
        retiring.TryRetire(_install, _trash).Should().BeTrue();
        Directory.Exists(_install).Should().BeFalse();
        File.ReadAllText(Path.Combine(_trash, "payload.txt")).Should().Be("payload");
        File.Exists(FileWorkloadUsageLeases.GetLeasePath(_install)).Should().BeFalse();
    }

    [Fact]
    public async Task TryRetire_OnlyThisHolderLeases_Retires()
    {
        using FileWorkloadUsageLeases leases = new();
        leases.EnableLeases(_install);
        (await leases.AcquireAsync(_install, TestContext.Current.CancellationToken)).Should().BeTrue();

        leases.TryRetire(_install, _trash).Should().BeTrue();

        Directory.Exists(_install).Should().BeFalse();
    }

    [Fact]
    public async Task AcquireAsync_DirectoryRetiredAfterRegistryRead_ReturnsFalse()
    {
        using FileWorkloadUsageLeases writer = new();
        writer.EnableLeases(_install);
        writer.TryRetire(_install, _trash).Should().BeTrue();
        using FileWorkloadUsageLeases reader = new();

        (await reader.AcquireAsync(_install, TestContext.Current.CancellationToken)).Should().BeFalse();
    }

    [Fact]
    public async Task AcquireAsync_WhileRetireHoldsLeaseFile_ReportsDirectoryGone()
    {
        using FileWorkloadUsageLeases reader = new(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(10));
        string leasePath = FileWorkloadUsageLeases.GetLeasePath(_install);
        Task<bool> acquire;
        using (new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            acquire = reader.AcquireAsync(_install, TestContext.Current.CancellationToken);
            Directory.Move(_install, _trash);
        }

        (await acquire.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Should().BeFalse();
    }

    [Fact]
    public async Task AcquireAsync_NoLeaseFile_UsesDirectoryWithoutWriting()
    {
        using FileWorkloadUsageLeases leases = new();

        (await leases.AcquireAsync(_install, TestContext.Current.CancellationToken)).Should().BeTrue();

        Directory.EnumerateFiles(_packageDirectory).Should().BeEmpty("readers must not write to the workload home");
    }

    [Fact]
    public void DeleteStaleLeases_RemovesOnlyLeasesWithoutDirectory()
    {
        using FileWorkloadUsageLeases leases = new();
        leases.EnableLeases(_install);
        string stale = FileWorkloadUsageLeases.GetLeasePath(Path.Combine(_packageDirectory, "0.9.0"));
        File.WriteAllText(stale, string.Empty);

        leases.DeleteStaleLeases(_packageDirectory);

        Directory.EnumerateFiles(_packageDirectory).Should().Equal(FileWorkloadUsageLeases.GetLeasePath(_install));
    }
}
