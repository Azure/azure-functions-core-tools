// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Security;
using System.Text.Json;

namespace Azure.Functions.Cli.Workloads.Sdk.Tests;

public class WorkloadPackageTypeTests
{
    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("", "", "", true, "FuncCliWorkload, 3.7")]
    [InlineData("win-x64", "", "", true, "FuncCliWorkload, 3.7")]
    [InlineData("win-x64", "win-x64", "", false, "FuncCliWorkloadRidPackage")]
    [InlineData("", "", "Custom, 2.0", false, "FuncCliWorkload, 4.2;Custom, 2.0")]
    [InlineData("", "", "funccliworkload;Custom, 2.0", false, "funccliworkload;Custom, 2.0")]
    [InlineData("win-x64", "", "FuncCliWorkload, 0.5;Custom, 2.0", false, "FuncCliWorkload, 0.5;Custom, 2.0")]
    public async Task SetWorkloadPackageType_SetsContractVersionOnlyForNewOuterTypes(
        string runtimeIdentifiers, string runtimeIdentifier, string packageType, bool hasReference, string expected)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        DirectoryInfo directory = Directory.CreateTempSubdirectory("workload-package-type-");
        try
        {
            string project = Path.Combine(directory.FullName, "Workload.csproj");
            string targets = Path.Combine(AppContext.BaseDirectory, "Workload.Pack.targets");
            string reference = hasReference ? """<ProjectReference Include="Referenced/Abstractions.csproj" />""" : string.Empty;
            string abstractionsFolder = hasReference ? "Referenced" : "Abstractions";
            Directory.CreateDirectory(Path.Combine(directory.FullName, abstractionsFolder));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, abstractionsFolder, "Abstractions.csproj"), $"""
                <Project>
                  <Target Name="GetWorkloadContractVersion" Returns="{(hasReference ? "3.7" : "4.2")}" />
                </Project>
                """, cancellationToken);

            await File.WriteAllTextAsync(project, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RuntimeIdentifiers>{runtimeIdentifiers}</RuntimeIdentifiers>
                    <RuntimeIdentifier>{runtimeIdentifier}</RuntimeIdentifier>
                    <PackageType>{packageType}</PackageType>
                    <SrcRoot>$(MSBuildProjectDirectory)/</SrcRoot>
                  </PropertyGroup>
                  <ItemGroup>{reference}</ItemGroup>
                  <Import Project="{SecurityElement.Escape(targets)}" />
                  <Target Name="ReadPackPackageTypes" DependsOnTargets="SetWorkloadPackageType">
                    <ItemGroup>
                      <PackPackageType Include="$(PackageType)" />
                    </ItemGroup>
                  </Target>
                </Project>
                """, cancellationToken);

            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = AppContext.BaseDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { "msbuild", project, "-nologo", "-t:ReadPackPackageTypes", "-getItem:PackPackageType" },
            };
            using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("MSBuild process did not start.");
            Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            string actual = await output;
            process.ExitCode.Should().Be(0, $"MSBuild output: {actual}{await error}");
            using var result = JsonDocument.Parse(actual);
            result.RootElement.GetProperty("Items").GetProperty("PackPackageType").EnumerateArray()
                .Select(item => item.GetProperty("Identity").GetString()).Should().Equal(expected.Split(';'));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
