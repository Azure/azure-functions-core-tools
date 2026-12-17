// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;

namespace Azure.Functions.Cli.Tests.Workloads.Compatibility;

public sealed class WorkloadAssemblyContractTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("workload-assembly-contract-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Read_AssemblyWithTheContract_ReturnsIt()
    {
        string assembly = TestWorkloadAssembly.Write(Path.Combine(_root, "Workload.dll"), "1.0");

        WorkloadAssemblyContract.Read(assembly, WorkloadAssemblyContract.GetName(runtimeIdentifierPackage: false)).Should().Be(new Version(1, 0));
    }

    [Fact]
    public void Read_RuntimeIdentifierPackage_ReadsOnlyItsOwnName()
    {
        string assembly = TestWorkloadAssembly.Write(Path.Combine(_root, "Workload.dll"), "1.0", WorkloadPackageTypes.RuntimeIdentifierPackage);

        WorkloadAssemblyContract.Read(assembly, WorkloadAssemblyContract.GetName(runtimeIdentifierPackage: true)).Should().Be(new Version(1, 0));
        WorkloadAssemblyContract.Read(assembly, WorkloadAssemblyContract.GetName(runtimeIdentifierPackage: false)).Should().BeNull();
    }

    [Fact]
    public void Read_AssemblyWithoutTheContract_ReturnsNull()
    {
        string assembly = TestWorkloadAssembly.Write(Path.Combine(_root, "Workload.dll"), contract: null);

        WorkloadAssemblyContract.Read(assembly, WorkloadPackageTypes.Workload).Should().BeNull();
    }

    [Fact]
    public void Read_ContractThatIsNotAVersion_Throws()
    {
        string assembly = TestWorkloadAssembly.Write(Path.Combine(_root, "Workload.dll"), "one");

        FluentActions.Invoking(() => WorkloadAssemblyContract.Read(assembly, WorkloadPackageTypes.Workload)).Should().ThrowExactly<InvalidWorkloadException>()
            .WithMessage($"'{assembly}' declares an invalid FuncCliWorkload contract version 'one'.");
    }

    [Theory]
    [InlineData(new byte[] { 0x4D, 0x5A })]
    [InlineData(new byte[] { 0x7B, 0x7D })]
    public void Read_FileThatIsNotAnAssembly_Throws(byte[] contents)
    {
        string path = Path.Combine(_root, "Workload.dll");
        File.WriteAllBytes(path, contents);

        FluentActions.Invoking(() => WorkloadAssemblyContract.Read(path, WorkloadPackageTypes.Workload)).Should().ThrowExactly<InvalidWorkloadException>()
            .Which.Message.Should().StartWith($"'{path}' isn't a .NET assembly");
    }

    [Theory]
    [InlineData("1.0", "1.0", null)]
    [InlineData("1.0", "1.0.0", null)]
    [InlineData("1.0", null, "its assembly declares workload contract 1.0, but its package declares 0.0")]
    [InlineData("1.1", "1.0", "its assembly declares workload contract 1.1, but its package declares 1.0")]
    public void DescribeMismatch_ComparesNormalizedVersions(string assembly, string? package, string? expected)
        => WorkloadAssemblyContract.DescribeMismatch(Version.Parse(assembly), package is null ? null : Version.Parse(package)).Should().Be(expected);
}
