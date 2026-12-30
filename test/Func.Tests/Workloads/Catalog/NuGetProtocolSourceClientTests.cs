// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using Azure.Functions.Cli.Workloads.Catalog;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NuGet.Common;
using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using PackageSource = NuGet.Configuration.PackageSource;

namespace Azure.Functions.Cli.Tests.Workloads.Catalog;

public sealed class NuGetProtocolSourceClientTests
{
    private static readonly PackageSource _source = new(
        "https://feed.test/v3/index.json",
        "test");

    [Fact]
    public void ParseV3Hits_ParsesIdVersionAndAliasesFromTagsString()
    {
        var response = JObject.Parse("""
            {
              "data": [
                {
                  "id": "Workloads.Python",
                  "version": "1.2.3",
                  "tags": "alias:python language:python"
                }
              ]
            }
            """);

        CatalogSearchResult only = NuGetProtocolSourceClient.ParseV3Hits(response, _source).Should().ContainSingle().Subject.Result;
        only.PackageId.Should().Be("Workloads.Python");
        only.Aliases.Should().Equal(["python"]);
    }

    [Fact]
    public void ParseV3Hits_ParsesTagsArrayInAdditionToString()
    {
        var response = JObject.Parse("""
            {
              "data": [
                {
                  "id": "Workloads.Node",
                  "version": "1.0.0",
                  "tags": [ "alias:node", "language:javascript", "alias:nodejs" ]
                }
              ]
            }
            """);

        NuGetProtocolSourceClient.ParseV3Hits(response, _source).Should().ContainSingle()
            .Which.Result.Aliases.Should().Equal(["node", "nodejs"]);
    }

    [Fact]
    public void ParseV3Hits_ParsesKindTag()
    {
        var response = JObject.Parse("""
            {
              "data": [
                { "id": "Workloads.Python", "version": "1.0.0", "tags": "alias:python kind:workload" },
                { "id": "Workloads.Host",   "version": "1.0.0", "tags": [ "alias:host", "kind:content" ] },
                { "id": "Workloads.NoKind", "version": "1.0.0", "tags": "alias:misc" }
              ]
            }
            """);

        var results = NuGetProtocolSourceClient.ParseV3Hits(response, _source).Select(hit => hit.Result).ToList();

        results.Count.Should().Be(3);
        results.Single(r => r.PackageId == "Workloads.Python").Kind.Should().Be("workload");
        results.Single(r => r.PackageId == "Workloads.Host").Kind.Should().Be("content");
        results.Single(r => r.PackageId == "Workloads.NoKind").Kind.Should().BeNull();
    }

    [Fact]
    public void ParseV3Hits_SkipsEntriesMissingIdOrVersion()
    {
        var response = JObject.Parse("""
            {
              "data": [
                { "version": "1.0.0" },
                { "id": "A" },
                { "id": "B", "version": "not-a-version" }
              ]
            }
            """);

        NuGetProtocolSourceClient.ParseV3Hits(response, _source).Should().BeEmpty();
    }

    [Fact]
    public void ParseV3Hits_ReturnsEmptyWhenDataMissing()
    {
        var response = JObject.Parse("""{ "totalHits": 0 }""");

        NuGetProtocolSourceClient.ParseV3Hits(response, _source).Should().BeEmpty();
    }

    [Fact]
    public void ParseV3Hits_RejectsOtherPackageTypesAndMarksUntypedHitsUnconfirmed()
    {
        var response = JObject.Parse("""
            {
              "data": [
                {
                  "id": "Workloads.Python",
                  "version": "1.0.0",
                  "packageTypes": [ { "name": "FuncCliWorkload" } ]
                },
                {
                  "id": "Azure.Functions.Cli.Abstractions",
                  "version": "5.0.0",
                  "packageTypes": [ { "name": "Dependency" } ]
                },
                {
                  "id": "Workloads.NoPackageTypes",
                  "version": "1.0.0"
                }
              ]
            }
            """);

        var results = NuGetProtocolSourceClient.ParseV3Hits(response, _source);

        results.Count.Should().Be(2);
        results.Should().Contain(r => r.Result.PackageId == "Workloads.Python" && r.HasWorkloadType);
        results.Should().Contain(r => r.Result.PackageId == "Workloads.NoPackageTypes" && !r.HasWorkloadType);
        results.Should().NotContain(r => r.Result.PackageId == "Azure.Functions.Cli.Abstractions");
    }

    [Fact]
    public void ParseV3Hits_PackageTypeMatchIsCaseInsensitive()
    {
        var response = JObject.Parse("""
            {
              "data": [
                {
                  "id": "Workloads.Host",
                  "version": "1.0.0",
                  "packageTypes": [ { "name": "funccliworkload" } ]
                }
              ]
            }
            """);

        NuGetProtocolSourceClient.ParseV3Hits(response, _source).Should().ContainSingle().Which.HasWorkloadType.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchWorkloadAsync_LegacyFeed_SearchesCliPrefixAndFiltersPackagesAndVersionsByManifest(bool allVersions)
    {
        const string workloadId = "Azure.Functions.Cli.Tools.Sample";
        const string preview = "2.0.0-Preview.1+Build.7";
        var index = new ServiceIndexResourceV3(JObject.Parse("""
            {"version":"3.0.0","resources":[
                {"@id":"https://feed.test/query","@type":"SearchQueryService/3.0.0-beta"},
                {"@id":"https://feed.test/flat","@type":"PackageBaseAddress/3.0.0"}
            ]}
            """), DateTime.UtcNow);
        var registration = Substitute.For<PackageMetadataResource>();
        IPackageSearchMetadata[] versions = [VersionMetadata(workloadId, "0.9.0"), VersionMetadata(workloadId, "1.0.0"), VersionMetadata(workloadId, preview)];
        IPackageSearchMetadata library = VersionMetadata("Azure.Functions.Cli.Library", "1.0.0");
        registration.GetMetadataAsync(workloadId, true, false, Arg.Any<SourceCacheContext>(), Arg.Any<ILogger>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<IPackageSearchMetadata>>(versions));
        registration.GetMetadataAsync("Azure.Functions.Cli.Library", true, false, Arg.Any<SourceCacheContext>(), Arg.Any<ILogger>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<IPackageSearchMetadata>>([library]));
        using var clientHandler = new HttpClientHandler();
        using var handler = new FeedHttpHandler(uri => uri.PathAndQuery switch
        {
            var path when uri.AbsolutePath == "/query" && !path.StartsWith("/query?q=Azure.Functions.Cli&", StringComparison.Ordinal) =>
                throw new InvalidOperationException($"Unexpected search: {uri}"),
            var path when uri.AbsolutePath == "/query" && path.Contains("skip=0&", StringComparison.Ordinal) => """
                {"totalHits":0,"data":[
                    {"id":"Azure.Functions.Cli.Library","version":"1.0.0","tags":"func-workload"},
                    {"id":"Azure.Functions.Cli.Tools.Sample.win-x64","version":"2.0.0","tags":"func-workload rid:win-x64"}
                ]}
                """,
            var path when uri.AbsolutePath == "/query" && path.Contains("skip=2&", StringComparison.Ordinal) => $$"""
                {"totalHits":0,"data":[
                    {"id":"{{workloadId}}","version":"{{preview}}"},
                    {"id":"Contoso.Tools","version":"1.0.0"}
                ]}
                """,
            var path when uri.AbsolutePath == "/query" && path.Contains("skip=4&", StringComparison.Ordinal) =>
                """{"totalHits":0,"data":[]}""",
            "/flat/azure.functions.cli.library/1.0.0/azure.functions.cli.library.nuspec"
                or "/flat/azure.functions.cli.tools.sample/1.0.0/azure.functions.cli.tools.sample.nuspec" =>
                "<package><metadata /></package>",
            "/flat/azure.functions.cli.tools.sample.win-x64/2.0.0/azure.functions.cli.tools.sample.win-x64.nuspec" =>
                """<package><metadata><packageTypes><packageType name="FuncCliWorkloadRidPackage" /></packageTypes></metadata></package>""",
            "/flat/azure.functions.cli.tools.sample/2.0.0-preview.1/azure.functions.cli.tools.sample.nuspec"
                or "/flat/azure.functions.cli.tools.sample/0.9.0/azure.functions.cli.tools.sample.nuspec" =>
                """<package><metadata><packageTypes><packageType name="funccliworkload" /></packageTypes></metadata></package>""",
            _ => throw new InvalidOperationException($"Unexpected request: {uri}"),
        });
        using var httpSource = new HttpSource(_source,
            () => Task.FromResult<HttpHandlerResource>(new HttpHandlerResourceV3(clientHandler, handler)), NullThrottle.Instance);
        var client = new NuGetProtocolSourceClient(TestRepository.Build(_source, index, registration, new HttpSourceResource(httpSource)));

        var rows = await client.SearchWorkloadAsync(new() { IncludePrerelease = true, Take = 2 }, allVersions, TestContext.Current.CancellationToken);

        rows.Should().OnlyContain(row => row.PackageId == workloadId);
        rows.Select(row => row.LatestVersion).Should().Equal(allVersions
            ? [NuGetVersion.Parse("0.9.0"), NuGetVersion.Parse(preview)]
            : [NuGetVersion.Parse(preview)]);

        static IPackageSearchMetadata VersionMetadata(string id, string version)
        {
            var metadata = Substitute.For<IPackageSearchMetadata>();
            metadata.Identity.Returns(new PackageIdentity(id, NuGetVersion.Parse(version)));
            metadata.IsListed.Returns(true);
            return metadata;
        }
    }


    [Fact]
    public async Task ListVersionsAsync_ReturnsResolvedVersions()
    {
        FindPackageByIdResource find = Substitute.For<FindPackageByIdResource>();
        find.GetAllVersionsAsync(
                "Workloads.Python",
                Arg.Any<SourceCacheContext>(),
                Arg.Any<ILogger>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<NuGetVersion>>(
            [
                NuGetVersion.Parse("1.0.0"),
                NuGetVersion.Parse("2.0.0"),
                NuGetVersion.Parse("2.0.0-beta.1"),
            ]));

        NuGetProtocolSourceClient client = NewClient(findResource: find);
        IReadOnlyList<NuGetVersion> versions = await client.ListVersionsAsync("Workloads.Python", CancellationToken.None);

        versions.Should().Equal([NuGetVersion.Parse("1.0.0"), NuGetVersion.Parse("2.0.0"), NuGetVersion.Parse("2.0.0-beta.1")]);
    }

    [Fact]
    public async Task ListVersionsAsync_NullEnumerable_ReturnsEmpty()
    {
        FindPackageByIdResource find = Substitute.For<FindPackageByIdResource>();
        find.GetAllVersionsAsync(Arg.Any<string>(), Arg.Any<SourceCacheContext>(), Arg.Any<ILogger>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<NuGetVersion>>(null!));

        NuGetProtocolSourceClient client = NewClient(findResource: find);
        (await client.ListVersionsAsync("workload.absent", CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task OpenPackageAsync_ReturnsSeekableStreamWithBytes()
    {
        byte[] payload = [0x50, 0x4B, 0x03, 0x04];
        FindPackageByIdResource find = Substitute.For<FindPackageByIdResource>();
        find.CopyNupkgToStreamAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion>(),
                Arg.Any<Stream>(),
                Arg.Any<SourceCacheContext>(),
                Arg.Any<ILogger>(),
                Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                var dest = ci.ArgAt<Stream>(2);
                ci.ArgAt<SourceCacheContext>(3).NoCache.Should().BeFalse();
                await dest.WriteAsync(payload);
                return true;
            });

        NuGetProtocolSourceClient client = NewClient(findResource: find);
        await using Stream stream = await client.OpenPackageAsync(
            "Workloads.Python",
            NuGetVersion.Parse("1.2.3"),
            CancellationToken.None);

        stream.CanSeek.Should().BeTrue();
        var copied = new MemoryStream();
        await stream.CopyToAsync(copied, TestContext.Current.CancellationToken);
        copied.ToArray().Should().Equal(payload);
    }

    [Fact]
    public async Task OpenPackageAsync_NotFound_Throws()
    {
        FindPackageByIdResource find = Substitute.For<FindPackageByIdResource>();
        find.CopyNupkgToStreamAsync(
                Arg.Any<string>(),
                Arg.Any<NuGetVersion>(),
                Arg.Any<Stream>(),
                Arg.Any<SourceCacheContext>(),
                Arg.Any<ILogger>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(false));

        NuGetProtocolSourceClient client = NewClient(findResource: find);

        await FluentActions.Awaiting(() => client.OpenPackageAsync("workload.absent", NuGetVersion.Parse("1.0.0"), CancellationToken.None)).Should().ThrowAsync<WorkloadPackageNotFoundException>();
    }

    private static NuGetProtocolSourceClient NewClient(FindPackageByIdResource? findResource = null)
    {
        SourceRepository repo = TestRepository.Build(_source, findResource);
        return new NuGetProtocolSourceClient(repo);
    }

    [Fact]
    public void ParseV3Hits_ExcludesTemplatePackagesFromWorkloadSearch()
    {
        var response = JObject.Parse("""
            {"data":[
              {"id":"templates.test","version":"1.0.0","packageTypes":["FuncTemplate"]},
              {"id":"workloads.test","version":"1.0.0","packageTypes":["FuncCliWorkload"]},
              {"id":"untyped.test","version":"1.0.0"}
            ]}
            """);

        NuGetProtocolSourceClient.ParseV3Hits(response, _source)
            .Select(r => r.Result.PackageId).Should().Equal("workloads.test", "untyped.test");
    }

    private sealed class FeedHttpHandler(Func<Uri, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request.RequestUri!)) });
    }
}
