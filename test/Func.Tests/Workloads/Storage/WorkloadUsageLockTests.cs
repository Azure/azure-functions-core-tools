// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Storage;

namespace Azure.Functions.Cli.Tests.Workloads.Storage;

public sealed class WorkloadUsageLockTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("workload-usage-lock-").FullName;
    private readonly WorkloadPathsOptions _paths;

    public WorkloadUsageLockTests() => _paths = new WorkloadPathsOptions(_home);

    private string LeasePath => _paths.WorkloadRegistryPath + ".usage";

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.Delete(_home, recursive: true);
    }

    [Fact]
    public void Acquire_ReadOnlyHomeWithoutLease_SharedProceedsButExclusiveFails()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This scenario requires Unix directory permissions.");
            return;
        }

        File.SetUnixFileMode(_home, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        using (new WorkloadUsageLock(_paths).Acquire(exclusive: false))
        {
            File.Exists(LeasePath).Should().BeFalse();
        }

        Action purge = () => new WorkloadUsageLock(_paths).Acquire(exclusive: true);
        purge.Should().Throw<UnauthorizedAccessException>();
    }

    [Fact]
    public void Acquire_ReadOnlyHomeWithLeaseHeldExclusively_SharedReportsBusy()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("This scenario requires Unix directory permissions.");
            return;
        }

        using IDisposable purge = new WorkloadUsageLock(_paths).Acquire(exclusive: true);
        File.SetUnixFileMode(_home, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        Action reader = () => new WorkloadUsageLock(_paths).Acquire(exclusive: false);

        reader.Should().Throw<WorkloadBusyException>().WithMessage("*purging workloads*");
    }
}
