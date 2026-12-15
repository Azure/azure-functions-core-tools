// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.IO.Compression;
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
}
