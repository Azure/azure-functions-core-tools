// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Compatibility;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Tests.Workloads.Install;

public sealed class WorkloadInstallerCompatibilityTests : WorkloadInstallerTestBase
{
    [Fact]
    public async Task InstallFromPackage_RequiresNewerCli_RejectsBeforeDeploying()
    {
        string nupkg = BuildManifestNupkg("1.0.0", minCliVersion: "99.0.0");
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        Func<Task> act = () => installer.InstallFromPackageAsync(nupkg, cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>()).Which.Message
            .Should().Be("Workload 'Test.Workload@1.0.0' is not compatible with this CLI: requires Azure Functions CLI 99.0.0 or later (running 5.0.0). Update the CLI, or install a workload version compatible with this CLI.");
        Directory.Exists(Paths.GetInstallDirectory("Test.Workload", "1.0.0")).Should().BeFalse();
        await Store.DidNotReceive().SaveWorkloadAsync(Arg.Any<WorkloadEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InstallFromCatalog_UnpinnedNewestIncompatible_InstallsNewestCompatibleVersion()
    {
        ResolvedPackage v1 = Publish("1.0.0", minCliVersion: null);
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        Catalog.ResolveLatestVersionAsync("test.workload", false, null, true, null, Arg.Any<CancellationToken>()).Returns(v2);
        Catalog.ListVersionsAsync("test.workload", null, Arg.Any<CancellationToken>()).Returns([v1.Version, v2.Version]);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        WorkloadInstallResult result = await installer.InstallFromCatalogAsync(
            "test.workload", version: null, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        result.Entry.PackageVersion.Should().Be("1.0.0");
        result.SkippedIncompatibleVersion.Should().Be("Skipped 'Test.Workload@2.0.0': requires Azure Functions CLI 99.0.0 or later (running 5.0.0).");
    }

    [Fact]
    public async Task InstallFromCatalog_PinnedIncompatibleVersion_DoesNotFallBack()
    {
        ResolvedPackage v2 = Publish("2.0.0", minCliVersion: "99.0.0");
        Catalog.ResolveVersionAsync("test.workload", v2.Version, null, Arg.Any<CancellationToken>()).Returns(v2);
        WorkloadInstaller installer = NewInstaller(metadataReader: new WorkloadMetadataReader(), compatibility: Checker("5.0.0"));

        Func<Task> act = () => installer.InstallFromCatalogAsync(
            "test.workload", v2.Version, source: null, includePrerelease: false, exact: true, force: false,
            cancellationToken: TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<IncompatibleWorkloadException>();
        await Catalog.DidNotReceive().ListVersionsAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    private ResolvedPackage Publish(string version, string? minCliVersion)
    {
        string nupkg = BuildManifestNupkg(version, minCliVersion);
        ResolvedPackage resolved = NewResolved("test.workload", version);
        Catalog.ResolveVersionAsync("test.workload", resolved.Version, null, Arg.Any<CancellationToken>()).Returns(resolved);
        Catalog.DownloadAsync(resolved, Arg.Any<CancellationToken>()).Returns(_ => File.OpenRead(nupkg));
        return resolved;
    }

    private string BuildManifestNupkg(string version, string? minCliVersion)
    {
        string schema = minCliVersion is null ? WorkloadManifestSchema.PackageManifestV1Schema : WorkloadManifestSchema.PackageManifestV2Schema;
        string requirement = minCliVersion is null ? string.Empty : $", \"minCliVersion\": \"{minCliVersion}\"";
        string manifest = $$"""
            {
              "$schema": "{{schema}}",
              "kind": "workload",
              "entryPoint": { "assemblyPath": "Test.dll", "type": "Test.Type" }{{requirement}}
            }
            """;
        return BuildNupkg(version: version, extraFiles: [(WriteTempFile("workload.json", manifest), "workload.json")]);
    }

    private static WorkloadCompatibilityChecker Checker(string version)
    {
        var provider = Substitute.For<ICliVersionProvider>();
        provider.Version.Returns(version);
        return new WorkloadCompatibilityChecker(provider, []);
    }
}
