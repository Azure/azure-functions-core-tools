// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;

namespace Azure.Functions.Cli.Workloads.Sdk.Tests;

public class WorkloadAssemblyContractTests
{
    [Fact]
    public void Build_WritesTheContractIntoTheWorkloadAssembly()
        => ReadContracts(TestHelpers.GetProjectAssemblyPath("Workloads.DotNet")).Should().Equal(("FuncCliWorkload", "1.0"));

    [Fact]
    public void Build_DoesNotWriteTheContractIntoAnAssemblyThatIsNotAWorkload()
        => ReadContracts(TestHelpers.GetProjectAssemblyPath("Abstractions")).Should().BeEmpty();

    private static (string Key, string? Value)[] ReadContracts(string assemblyPath)
    {
        using var mlc = MetadataLoadContext.Create(assemblyPath);
        Assembly assembly = mlc.LoadFromAssemblyPath(assemblyPath);
        return [.. assembly.GetCustomAttributesData()
            .Where(a => a.AttributeType.FullName == typeof(AssemblyMetadataAttribute).FullName)
            .Select(a => ((string)a.ConstructorArguments[0].Value!, (string?)a.ConstructorArguments[1].Value))
            .Where(m => m.Item1.StartsWith("FuncCliWorkload", StringComparison.Ordinal))];
    }
}
