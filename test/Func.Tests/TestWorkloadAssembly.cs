// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using System.Reflection.Emit;
using Azure.Functions.Cli.Workloads;

namespace Azure.Functions.Cli.Tests;

/// <summary>
/// Writes a minimal .NET assembly with the workload contract the Workload SDK writes
/// (<c>[assembly: AssemblyMetadata("FuncCliWorkload", "1.0")]</c>), another value, or none, as built before the SDK wrote it.
/// </summary>
internal static class TestWorkloadAssembly
{
    public static byte[] Create(string? contract = "1.0", string name = WorkloadPackageTypes.Workload)
    {
        PersistedAssemblyBuilder builder = new(new AssemblyName("Test"), typeof(object).Assembly);
        builder.DefineDynamicModule("Test");
        if (contract is not null)
        {
            ConstructorInfo constructor = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
            builder.SetCustomAttribute(new CustomAttributeBuilder(constructor, [name, contract]));
        }

        using var stream = new MemoryStream();
        builder.Save(stream);
        return stream.ToArray();
    }

    public static string Write(string path, string? contract = "1.0", string name = WorkloadPackageTypes.Workload)
    {
        File.WriteAllBytes(path, Create(contract, name));
        return path;
    }
}
