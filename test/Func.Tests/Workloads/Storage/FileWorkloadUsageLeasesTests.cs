// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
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
        File.Exists(FileWorkloadUsageLeases.GetLeasePath(_install)).Should().BeTrue(
            "a reused version name keeps its lease file, so a reader holding it still blocks the next retirement");
    }

    [Fact]
    public void TryRetire_UniqueDirectory_DeletesLeaseFile()
    {
        string unique = Directory.CreateDirectory(Path.Combine(_packageDirectory, WorkloadInstallDirectory.CreateUniqueName("1.0.0"))).FullName;
        using FileWorkloadUsageLeases leases = new();
        leases.EnableLeases(unique);

        leases.TryRetire(unique, _trash).Should().BeTrue();

        File.Exists(FileWorkloadUsageLeases.GetLeasePath(unique)).Should().BeFalse();
    }

    [Fact]
    public async Task AcquireAsync_VersionDirectoryReusedAfterRetire_LeaseBlocksNextRetire()
    {
        using FileWorkloadUsageLeases writer = new();
        writer.EnableLeases(_install);
        writer.TryRetire(_install, _trash).Should().BeTrue();
        Directory.CreateDirectory(_install);
        using FileWorkloadUsageLeases reader = new();

        (await reader.AcquireAsync(_install, TestContext.Current.CancellationToken)).Should().BeTrue();

        writer.TryRetire(_install, Path.Combine(_packageDirectory, ".trash-second")).Should().BeFalse();
    }

    [Fact]
    public async Task AcquireAsync_RetireHoldsLeaseFilePastWaitLimit_ThrowsBusy()
    {
        using FileWorkloadUsageLeases writer = new();
        writer.EnableLeases(_install);
        using FileWorkloadUsageLeases reader = new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(10));
        using FileStream retiring = new(FileWorkloadUsageLeases.GetLeasePath(_install), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Func<Task> act = () => reader.AcquireAsync(_install, TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<WorkloadBusyException>();
    }

    [Fact]
    public async Task TryRetire_LeaseHeldByAnotherProcess_KeepsDirectoryUntilItExits()
    {
        string? flock = OperatingSystem.IsWindows() ? null : new[] { "/usr/bin/flock", "/bin/flock" }.FirstOrDefault(File.Exists);
        Assert.SkipUnless(OperatingSystem.IsWindows() || flock is not null, "Needs PowerShell on Windows or the flock utility on Unix to hold a lease from another process.");
        using FileWorkloadUsageLeases retiring = new();
        retiring.EnableLeases(_install);
        string leasePath = FileWorkloadUsageLeases.GetLeasePath(_install);

        // The child opens the lease file with the same shared read access the CLI uses, then waits for stdin to close.
        ProcessStartInfo startInfo = OperatingSystem.IsWindows()
            ? new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
                $"$s = [IO.File]::Open('{leasePath.Replace("'", "''", StringComparison.Ordinal)}', 'Open', 'Read', 'ReadWrite'); [Console]::Out.WriteLine('held'); [Console]::Out.Flush(); [void][Console]::In.ReadLine()"])
            : new(flock!, ["-s", leasePath, "-c", "echo held; read line"]);
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        using Process holder = Process.Start(startInfo)!;
        try
        {
            (await holder.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Should().Be("held");

            retiring.TryRetire(_install, _trash).Should().BeFalse();
            Directory.Exists(_install).Should().BeTrue();
        }
        finally
        {
            holder.StandardInput.Close();
            await holder.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        retiring.TryRetire(_install, _trash).Should().BeTrue();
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
    public void DeleteStaleLeases_RemovesOnlyUniqueLeasesWithoutDirectory()
    {
        using FileWorkloadUsageLeases leases = new();
        leases.EnableLeases(_install);
        string staleUnique = FileWorkloadUsageLeases.GetLeasePath(Path.Combine(_packageDirectory, WorkloadInstallDirectory.CreateUniqueName("0.9.0")));
        string staleVersion = FileWorkloadUsageLeases.GetLeasePath(Path.Combine(_packageDirectory, "0.9.0"));
        File.WriteAllText(staleUnique, string.Empty);
        File.WriteAllText(staleVersion, string.Empty);

        leases.DeleteStaleLeases(_packageDirectory);

        Directory.EnumerateFiles(_packageDirectory).Should().BeEquivalentTo([FileWorkloadUsageLeases.GetLeasePath(_install), staleVersion]);
    }
}
