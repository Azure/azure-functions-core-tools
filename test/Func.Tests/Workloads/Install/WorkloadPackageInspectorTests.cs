// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Compression;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Install;
using Azure.Functions.Cli.Workloads.Storage;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Workloads.Install;

public sealed class WorkloadPackageInspectorTests : IDisposable
{
    private static readonly Version _abstractionsVersion = typeof(Workload).Assembly.GetName().Version!;
    private readonly string _root = Directory.CreateTempSubdirectory("workload-inspector-").FullName;
    private readonly WorkloadPackageInspector _inspector;

    public WorkloadPackageInspectorTests()
    {
        IWorkloadRuntimeIdentifierProvider runtimeIdentifierProvider = Substitute.For<IWorkloadRuntimeIdentifierProvider>();
        runtimeIdentifierProvider.Current.Returns("win-x64");
        WorkloadRidPackageSelector selector = new(runtimeIdentifierProvider);
        _inspector = new WorkloadPackageInspector(new WorkloadMetadataReader(), selector);
    }

    public static TheoryData<string> SupportedCurrentContractVersions =>
    [
        _abstractionsVersion.ToString(2),
        $"{_abstractionsVersion.Major}.0.1.2",
    ];

    public static TheoryData<string, string> UnsupportedFutureContractVersions => new()
    {
        { WorkloadPackageTypes.Workload, $"{_abstractionsVersion.Major}.{_abstractionsVersion.Minor + 1}" },
        { WorkloadPackageTypes.RuntimeIdentifierPackage, $"{_abstractionsVersion.Major}.{_abstractionsVersion.Minor + 1}" },
        { WorkloadPackageTypes.Workload, $"{_abstractionsVersion.Major + 1}.0" },
    };

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(null)]
    [InlineData("0.0")]
    [InlineData("0.0.1.2")]
    [MemberData(nameof(SupportedCurrentContractVersions))]
    public async Task InspectAsync_SupportedContractVersion_AcceptsPackage(string? contractVersion)
    {
        string path = CreatePackage(WorkloadPackageTypes.Workload, contractVersion, includeManifest: true);

        InspectedWorkloadPackage package = await _inspector.InspectAsync(path, TestContext.Current.CancellationToken);

        package.Role.Should().Be(WorkloadPackageRole.Ordinary);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.0")]
    [MemberData(nameof(SupportedCurrentContractVersions))]
    public async Task InspectAsync_SupportedRidContractVersion_AcceptsPackage(string? contractVersion)
    {
        string path = CreatePackage(WorkloadPackageTypes.RuntimeIdentifierPackage, contractVersion, includeManifest: true);

        InspectedWorkloadPackage package = await _inspector.InspectAsync(path, TestContext.Current.CancellationToken);

        package.Role.Should().Be(WorkloadPackageRole.RuntimeIdentifierImplementation);
    }

    [Theory]
    [InlineData(WorkloadPackageTypes.Workload, "0.1")]
    [InlineData(WorkloadPackageTypes.Workload, "1.0")]
    [InlineData(WorkloadPackageTypes.Workload, "4.9")]
    [InlineData(WorkloadPackageTypes.RuntimeIdentifierPackage, "1.0")]
    [MemberData(nameof(UnsupportedFutureContractVersions))]
    public async Task InspectAsync_UnsupportedContractVersion_RejectsPackageBeforeReadingManifest(string packageType, string contractVersion)
    {
        string path = CreatePackage(packageType, contractVersion);

        Func<Task> act = () => _inspector.InspectAsync(path, TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<InvalidWorkloadException>()
            .WithMessage($"*example.workload*unsupported workload contract version {contractVersion}*{packageType}*" +
                $"[{_abstractionsVersion.Major}.0, {_abstractionsVersion.ToString(2)}]*");
    }

    [Fact]
    public async Task InspectAsync_MalformedContractVersion_ReportsInvalidPackageTypeMetadata()
    {
        string path = CreatePackage(WorkloadPackageTypes.Workload, "invalid-version");

        Func<Task> act = () => _inspector.InspectAsync(path, TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<InvalidWorkloadException>()
            .WithMessage("*example.workload*invalid package type metadata*invalid-version*");
    }

    [Fact]
    public void MatchesIdentity_UnreadablePackage_ReturnsFalse()
    {
        string path = Path.Combine(_root, "not-a-package.nupkg");
        File.WriteAllText(path, "invalid");

        bool matches = _inspector.MatchesIdentity(path, "example.workload", "1.0.0");

        matches.Should().BeFalse();
    }

    [Fact]
    public void ValidateIdentity_MismatchedPackage_Throws()
    {
        WorkloadPackageIdentity identity = new("other.workload", "2.0.0", [], [], [], null, null);

        Action act = () => _inspector.ValidateIdentity(identity, "example.workload", "1.0.0");

        act.Should().ThrowExactly<InvalidWorkloadException>()
            .WithMessage("*example.workload*1.0.0*other.workload*2.0.0*");
    }

    private string CreatePackage(string packageType, string? contractVersion, bool includeManifest = false)
    {
        string path = Path.Combine(_root, "example.workload.nupkg");
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        bool isRidPackage = packageType == WorkloadPackageTypes.RuntimeIdentifierPackage;
        string packageId = isRidPackage ? "example.workload.win-x64" : "example.workload";
        string tags = isRidPackage ? "<tags>rid:win-x64</tags>" : string.Empty;
        string versionAttribute = contractVersion is null ? string.Empty : $" version=\"{contractVersion}\"";
        using (StreamWriter nuspec = new(archive.CreateEntry("example.workload.nuspec").Open()))
        {
            nuspec.Write($"""
                <package>
                  <metadata>
                    <id>{packageId}</id>
                    <version>3.0.0</version>
                    {tags}
                    <packageTypes>
                      <packageType name="{packageType}"{versionAttribute} />
                      <packageType name="Other" version="2.0" />
                    </packageTypes>
                  </metadata>
                </package>
                """);
        }

        if (includeManifest)
        {
            string runtimeIdentifier = isRidPackage ? """, "runtimeIdentifier": "win-x64" """ : string.Empty;
            using StreamWriter manifest = new(archive.CreateEntry(WorkloadMetadataReader.MetadataFileName).Open());
            manifest.Write($$"""
                {
                  "$schema": "{{WorkloadManifestSchema.PackageManifestV1Schema}}",
                  "kind": "content"{{runtimeIdentifier}}
                }
                """);
        }

        return path;
    }
}
