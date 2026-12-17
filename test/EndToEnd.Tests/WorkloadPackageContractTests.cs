// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;

namespace Azure.Functions.Cli.EndToEnd.Tests;

[Trait("Category", "E2E")]
public sealed class WorkloadPackageContractTests(WorkloadFeedFixture feed)
{
    [Fact(Explicit = true)]
    public async Task Pack_WritesTheWorkloadContractVersionAndAV1Manifest()
    {
        IReadOnlyDictionary<string, string> packages = await feed.GetPackagesAsync(TestContext.Current.CancellationToken);

        foreach (string package in packages.Values)
        {
            using ZipArchive archive = ZipFile.OpenRead(package);
            ZipArchiveEntry nuspec = archive.Entries.Single(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            using Stream stream = nuspec.Open();
            XElement[] packageTypes = [.. XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName == "packageType")];
            packageTypes.Should().ContainSingle(e => (string?)e.Attribute("name") == "FuncCliWorkload", package)
                .Which.Attribute("version")?.Value.Should().Be("1.0", package);
        }

        using ZipArchive stack = ZipFile.OpenRead(packages["Azure.Functions.Cli.Workloads.DotNet"]);
        using Stream manifest = stack.GetEntry("workload.json")!.Open();
        using JsonDocument json = await JsonDocument.ParseAsync(manifest, cancellationToken: TestContext.Current.CancellationToken);
        json.RootElement.GetProperty("$schema").GetString().Should().Be("https://aka.ms/func-workloads/package/v1/schema.json");
        json.RootElement.TryGetProperty("minCliVersion", out _).Should().BeFalse();
    }

    [Fact(Explicit = true)]
    public async Task Pack_WritesTheSameContractIntoTheAssemblyOfEveryWorkloadThatRunsCode()
    {
        IReadOnlyDictionary<string, string> packages = await feed.GetPackagesAsync(TestContext.Current.CancellationToken);
        int checkedPackages = 0;

        foreach (string package in packages.Values)
        {
            using ZipArchive archive = ZipFile.OpenRead(package);
            using JsonDocument? json = await ReadManifestAsync(archive);
            if (json?.RootElement.GetProperty("kind").GetString() != "workload")
            {
                continue;
            }

            string packageType = json.RootElement.TryGetProperty("runtimeIdentifier", out _) ? "FuncCliWorkloadRidPackage" : "FuncCliWorkload";
            string assemblyPath = json.RootElement.GetProperty("entryPoint").GetProperty("assemblyPath").GetString()!.Replace('\\', '/');
            ZipArchiveEntry assembly = archive.GetEntry(assemblyPath) ?? archive.GetEntry($"tools/any/{assemblyPath}")!;
            using var image = new MemoryStream();
            using (Stream stream = assembly.Open())
            {
                await stream.CopyToAsync(image, TestContext.Current.CancellationToken);
            }

            image.Position = 0;
            ReadAssemblyMetadata(image, packageType).Should().Be(ReadPackageTypeVersion(archive, packageType), package);
            checkedPackages++;
        }

        checkedPackages.Should().BeGreaterThan(0);
    }

    private static async Task<JsonDocument?> ReadManifestAsync(ZipArchive archive)
    {
        if (archive.GetEntry("workload.json") is not { } entry)
        {
            return null;
        }

        using Stream manifest = entry.Open();
        return await JsonDocument.ParseAsync(manifest, cancellationToken: TestContext.Current.CancellationToken);
    }

    private static string? ReadPackageTypeVersion(ZipArchive archive, string packageType)
    {
        ZipArchiveEntry nuspec = archive.Entries.Single(e => !e.FullName.Contains('/') && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using Stream stream = nuspec.Open();
        return XDocument.Load(stream).Descendants().Single(e => e.Name.LocalName == "packageType" && (string?)e.Attribute("name") == packageType).Attribute("version")?.Value;
    }

    // Reads [assembly: AssemblyMetadata(key, value)] without loading the assembly, independently of the CLI's reader.
    private static string? ReadAssemblyMetadata(Stream assembly, string key)
    {
        using var pe = new PEReader(assembly);
        MetadataReader reader = pe.GetMetadataReader();
        foreach (CustomAttributeHandle handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference
                || reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is not { Kind: HandleKind.TypeReference } parent
                || !reader.StringComparer.Equals(reader.GetTypeReference((TypeReferenceHandle)parent).Name, "AssemblyMetadataAttribute"))
            {
                continue;
            }

            BlobReader value = reader.GetBlobReader(attribute.Value);
            value.ReadUInt16();
            if (value.ReadSerializedString() == key)
            {
                return value.ReadSerializedString();
            }
        }

        return null;
    }
}
