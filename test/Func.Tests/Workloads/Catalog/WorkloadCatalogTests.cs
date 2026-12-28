// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Workloads.Catalog;
using Azure.Functions.Cli.Workloads.Install;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NuGet.Common;
using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using PackageSource = NuGet.Configuration.PackageSource;

namespace Azure.Functions.Cli.Tests.Workloads.Catalog;

public sealed class WorkloadCatalogTests
{
    private static readonly PackageSource _defaultSource = new("https://default.test/v3/index.json", "default");
    private static readonly PackageSource _altSource = new("https://override.test/v3/index.json", "override");

    [Fact]
    public async Task SearchAsync_DelegatesToConfiguredSource()
    {
        NuGetProtocolSourceClient client = BuildClient(_defaultSource, search: [("alpha", "1.0.0")]);
        WorkloadCatalog catalog = NewCatalog((_defaultSource, client));

        IReadOnlyList<CatalogSearchResult> results = await catalog.SearchAsync(
            new CatalogSearchQuery(), TestContext.Current.CancellationToken);

        CatalogSearchResult only = results.Should().ContainSingle().Subject;
        only.PackageId.Should().Be("alpha");
        only.Source.Name.Should().Be(_defaultSource.Name);
    }

    [Fact]
    public async Task SearchAsync_Source_ConsultsOnlyOverride()
    {
        NuGetProtocolSourceClient defaultClient = BuildClient(_defaultSource, search: [("default-pkg", "1.0.0")]);
        NuGetProtocolSourceClient overrideClient = BuildClient(_altSource, search: [("override-pkg", "1.0.0")]);

        var sourceProvider = Substitute.For<IPackageSourceProvider>();
        sourceProvider.GetSource(null).Returns(_defaultSource);
        sourceProvider.GetSource(_altSource.Source).Returns(_altSource);

        var catalog = new WorkloadCatalog(
            Options.Create(new WorkloadCatalogOptions()),
            sourceProvider,
            source => source.Name == _defaultSource.Name ? defaultClient : overrideClient);

        IReadOnlyList<CatalogSearchResult> results = await catalog.SearchAsync(
            new CatalogSearchQuery { Source = _altSource.Source }, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Subject.PackageId.Should().Be("override-pkg");
    }

    [Fact]
    public async Task ResolveAlias_FindsUntaggedWorkloadOnNuGetOrg()
    {
        var nuget = new PackageSource(Constants.DefaultNuGetSource.Url, Constants.DefaultNuGetSource.Name);
        var index = new ServiceIndexResourceV3(JObject.Parse("""
            {"version":"3.0.0","resources":[
                {"@id":"https://legacy.test/query","@type":"SearchQueryService"},
                {"@id":"https://typed.test/query","@type":"SearchQueryService/3.5.0"}
            ]}
            """), DateTime.UtcNow);
        var client = new FakeClient(TestRepository.Build(nuget, index), null, uri =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            uri.Host.Should().Be("typed.test");
            query["packageType"].Should().Be("FuncCliWorkload");
            return string.IsNullOrEmpty(query["q"])
                ? JObject.Parse("""
                    {"totalHits":2,"data":[
                        {"id":"Unrelated","version":"2.0.0","packageTypes":["Dependency"],"tags":"alias:comet"},
                        {"id":"Contoso.DevKit","version":"1.0.0","packageTypes":["FuncCliWorkload"],"tags":"stack:comet worker-runtime:native alias:comet","title":"Comet"}
                    ]}
                    """)
                : SearchResponse();
        });
        var packages = new WorkloadPackageSource(NewCatalog((nuget, client)), Substitute.For<IWorkloadPackageInspector>(), Options.Create(new WorkloadCatalogOptions()));

        var result = await packages.ResolveAsync("comet", null, nuget.Source, false, false, TestContext.Current.CancellationToken);

        result.PackageId.Should().Be("Contoso.DevKit");
        result.Version.Should().Be(V("1.0.0"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task SearchAsync_BoundsOnlyUnverifiedInventories(bool reportsTotal, bool allWorkloads)
    {
        const int pageSize = 500;
        const int hitCount = 1001;
        var requests = 0;
        var client = new FakeClient(TestRepository.Build(_defaultSource, NewServiceIndex()), null, uri =>
        {
            requests++;
            int skip = int.Parse(System.Web.HttpUtility.ParseQueryString(uri.Query)["skip"]!);
            var hits = new JArray();
            foreach (int i in Enumerable.Range(skip, Math.Min(pageSize, hitCount - skip)))
            {
                var hit = new JObject { ["id"] = $"Package.{i}", ["version"] = "1.0.0" };
                if (allWorkloads || i == 0 || (!reportsTotal && i == hitCount - 1))
                {
                    hit["packageTypes"] = new JArray("FuncCliWorkload");
                }
                else if (reportsTotal)
                {
                    hit["packageTypes"] = new JArray("Dependency");
                }
                hits.Add(hit);
            }

            return reportsTotal ? new JObject { ["totalHits"] = hitCount, ["data"] = hits } : new JObject { ["data"] = hits };
        });
        var catalog = NewCatalog((_defaultSource, client));

        var act = () => catalog.SearchAsync(new CatalogSearchQuery { Take = pageSize }, TestContext.Current.CancellationToken);

        if (allWorkloads)
        {
            (await act()).Should().HaveCount(hitCount);
        }
        else
        {
            await act.Should().ThrowExactlyAsync<WorkloadCatalogException>().WithMessage("*FuncCliWorkload*--exact*");
            requests.Should().Be(reportsTotal ? 1 : 3);
        }
    }

    [Fact]
    public async Task SearchAsync_LegacySourceWithoutManifests_ReportsFilteringUnavailable()
    {
        var index = new ServiceIndexResourceV3(JObject.Parse("""
            {"version":"3.0.0","resources":[
                {"@id":"https://legacy.test/query","@type":"SearchQueryService/3.0.0-beta"}
            ]}
            """), DateTime.UtcNow);
        var client = new FakeClient(TestRepository.Build(_defaultSource, index), SearchResponse(("Azure.Functions.Cli.Untagged", "1.0.0")));
        var catalog = NewCatalog((_defaultSource, client));

        var act = () => catalog.SearchAsync(new(), TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<WorkloadCatalogException>().WithMessage("*does not provide package manifests*--exact*");
    }

    [Fact]
    public async Task SearchAsync_LegacySourceWithFilter_KeepsMatchingWorkloadOutsideCliPrefix()
    {
        var index = new ServiceIndexResourceV3(JObject.Parse("""
            {"version":"3.0.0","resources":[
                {"@id":"https://legacy.test/query","@type":"SearchQueryService/3.0.0-beta"}
            ]}
            """), DateTime.UtcNow);
        List<string?> queries = [];
        var client = new FakeClient(TestRepository.Build(_defaultSource, index), null, uri =>
        {
            queries.Add(System.Web.HttpUtility.ParseQueryString(uri.Query)["q"]);
            return JObject.Parse("""
                {"totalHits":1,"data":[{"id":"Contoso.DevKit","version":"1.0.0","packageTypes":["FuncCliWorkload"]}]}
                """);
        });
        WorkloadCatalog catalog = NewCatalog((_defaultSource, client));

        IReadOnlyList<CatalogSearchResult> results = await catalog.SearchAsync(
            new CatalogSearchQuery { Filter = "Contoso.DevKit" }, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.PackageId.Should().Be("Contoso.DevKit");
        queries.Should().Equal("Contoso.DevKit");
    }

    [Fact]
    public async Task SearchAsync_ZeroTotalOnShortPage_ContinuesToNextPage()
    {
        var index = new ServiceIndexResourceV3(JObject.Parse("""
            {"version":"3.0.0","resources":[
                {"@id":"https://legacy.test/query","@type":"SearchQueryService/3.0.0-beta"}
            ]}
            """), DateTime.UtcNow);
        List<int> offsets = [];
        var client = new FakeClient(TestRepository.Build(_defaultSource, index), null, uri =>
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            int skip = int.Parse(query["skip"]!);
            offsets.Add(skip);
            JArray hits = skip switch
            {
                0 => JArray.Parse("""[{"id":"Library","version":"1.0.0","packageTypes":["Dependency"]}]"""),
                1 => JArray.Parse("""[{"id":"Azure.Functions.Cli.Workloads.DevKit","version":"1.0.0","packageTypes":["FuncCliWorkload"]}]"""),
                _ => [],
            };
            return new JObject { ["totalHits"] = 0, ["data"] = hits };
        });
        WorkloadCatalog catalog = NewCatalog((_defaultSource, client));

        IReadOnlyList<CatalogSearchResult> results = await catalog.SearchAsync(
            new CatalogSearchQuery { Take = 2 }, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.PackageId.Should().Be("Azure.Functions.Cli.Workloads.DevKit");
        offsets.Should().Equal(0, 1, 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchVersionsAsync_UsesTheSelectedSourcesListedVersionMetadataAcrossPages(bool includePrerelease)
    {
        const string id = "Contoso.DevKit";
        var metadata = Substitute.For<PackageMetadataResource>();
        IPackageSearchMetadata[] versions =
        [
            VersionMetadata("0.9.0", "Before stacks", "kind:workload alias:comet"),
            VersionMetadata("1.0.0", "Comet", "kind:workload alias:legacy alias:comet stack:comet worker-runtime:comet"),
            VersionMetadata("2.0.0-preview.1", "Comet Next", "kind:workload alias:comet stack:comet worker-runtime:native"),
        ];
        metadata.GetMetadataAsync(id, includePrerelease, false, Arg.Any<SourceCacheContext>(), Arg.Any<ILogger>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<IPackageSearchMetadata>>(versions));

        var repo = TestRepository.Build(_altSource, NewServiceIndex(), metadata);
        var offsets = new List<int>();
        var client = new FakeClient(repo, response: null, uri =>
        {
            var offset = int.Parse(System.Web.HttpUtility.ParseQueryString(uri.Query)["skip"]!);
            offsets.Add(offset);
            var hit = offset == 0
                ? JObject.Parse("""{"id":"Unrelated","version":"4.0.0","packageTypes":[{"name":"Dependency"}]}""")
                : JObject.Parse("""{"id":"Contoso.DevKit","version":"2.0.0-preview.1","title":"Latest hit, not the stable title"}""");
            return new JObject { ["data"] = new JArray(hit), ["totalHits"] = 2 };
        });
        var provider = Substitute.For<IPackageSourceProvider>();
        provider.GetSource(_altSource.Source).Returns(_altSource);
        var catalog = new WorkloadCatalog(Options.Create(new WorkloadCatalogOptions { IncludePrerelease = true }), provider, source =>
        {
            source.Should().BeSameAs(_altSource);
            return client;
        });

        var rows = await catalog.SearchVersionsAsync(new CatalogSearchQuery { Source = _altSource.Source, Take = 1, IncludePrerelease = includePrerelease }, TestContext.Current.CancellationToken);

        offsets.Should().Equal(0, 1);
        rows.Should().OnlyContain(row => row.PackageId == id && row.Source == _altSource);
        rows.Single(row => row.LatestVersion == V("0.9.0")).Stack.Should().BeNull();
        var stable = rows.Single(row => row.LatestVersion == V("1.0.0"));
        stable.Stack!.Identifier.Should().Be("comet");
        stable.Stack.DisplayName.Should().Be("Comet");
        stable.Stack.WorkerRuntime.Should().Be("comet");
        stable.Stack.Description.Should().Be("Comet tooling");
        stable.Aliases.Should().Equal("legacy", "comet");
        if (includePrerelease)
        {
            var preview = rows.Single(row => row.LatestVersion.IsPrerelease);
            preview.Stack!.DisplayName.Should().Be("Comet Next");
            preview.Stack.WorkerRuntime.Should().Be("native");
            preview.Stack.Description.Should().Be("Comet Next tooling");
        }
        else
        {
            rows.Should().NotContain(row => row.LatestVersion.IsPrerelease);
        }

        static IPackageSearchMetadata VersionMetadata(string version, string title, string tags)
        {
            var result = Substitute.For<IPackageSearchMetadata>();
            result.Identity.Returns(new PackageIdentity(id, V(version)));
            result.IsListed.Returns(true);
            result.Tags.Returns(tags);
            result.Title.Returns(title);
            result.Description.Returns($"{title} tooling");
            return result;
        }
    }

    [Fact]
    public async Task SearchVersionsAsync_UnavailableMetadataSource_IsNotAnEmptyInventory()
    {
        var catalog = NewCatalog((_defaultSource, BuildClient(_defaultSource, search: [("Contoso.DevKit", "1.0.0")])));

        var act = () => catalog.SearchVersionsAsync(new(), TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<WorkloadCatalogException>().WithMessage($"*{_defaultSource.Source}*");
    }

    [Fact]
    public async Task ResolveAlias_ConflictingOwnersOnDifferentFeedPages_RequiresExactPackageId()
    {
        var client = new FakeClient(TestRepository.Build(_defaultSource, NewServiceIndex()), null, uri =>
        {
            string id = uri.Query.Contains("skip=0&", StringComparison.Ordinal) ? "Contoso.DevKit" : "Another.Owner";
            JObject page = SearchResponse((id, "1.0.0"));
            page["totalHits"] = 2;
            page["data"]![0]!["tags"] = "kind:workload stack:comet worker-runtime:comet alias:comet";
            page["data"]![0]!["title"] = "Comet";
            return page;
        });
        var source = new WorkloadPackageSource(NewCatalog((_defaultSource, client)), Substitute.For<IWorkloadPackageInspector>(), Options.Create(new WorkloadCatalogOptions()));

        var act = () => source.ResolveAsync("comet", null, _defaultSource.Source, false, false, TestContext.Current.CancellationToken);

        await act.Should().ThrowExactlyAsync<AmbiguousPackageMatchException>().WithMessage("*Contoso.DevKit*Another.Owner*--exact*");
    }

    [Fact]
    public async Task ResolveLatestVersionAsync_PicksHighestStable_WhenPrereleaseDisabled()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0"), V("2.0.0-beta.1"), V("1.5.0")])));

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionAsync(
            "alpha", includePrerelease: false, cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().NotBeNull();
        resolved!.Version.Should().Be(V("1.5.0"));
        resolved.Source.Name.Should().Be(_defaultSource.Name);
    }

    [Fact]
    public async Task ResolveLatestVersionAsync_IncludesPrerelease_WhenEnabled()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0"), V("2.0.0-beta.1"), V("1.5.0")])));

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionAsync(
            "alpha", includePrerelease: true, cancellationToken: TestContext.Current.CancellationToken);

        resolved!.Version.Should().Be(V("2.0.0-beta.1"));
    }

    [Fact]
    public async Task ResolveLatestVersionAsync_IncludesPrerelease_WhenEnvironmentOverrideEnabled()
    {
        WorkloadCatalog catalog = NewCatalog(
            new WorkloadCatalogOptions { IncludePrerelease = true },
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0"), V("2.0.0-beta.1"), V("1.5.0")])));

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionAsync(
            "alpha", includePrerelease: null, cancellationToken: TestContext.Current.CancellationToken);

        resolved!.Version.Should().Be(V("2.0.0-beta.1"));
    }

    [Fact]
    public async Task SearchAsync_IncludesPrerelease_WhenEnvironmentOverrideEnabled()
    {
        NuGetProtocolSourceClient client = BuildClient(_defaultSource, search: [("alpha", "2.0.0-beta.1")]);
        WorkloadCatalog catalog = NewCatalog(new WorkloadCatalogOptions { IncludePrerelease = true }, (_defaultSource, client));

        await catalog.SearchAsync(
            new CatalogSearchQuery { IncludePrerelease = null },
            TestContext.Current.CancellationToken);

        var fakeClient = client.Should().BeOfType<FakeClient>().Subject;
        fakeClient.LastSearchUri.Should().NotBeNull();
        fakeClient.LastSearchUri!.Query.Should().ContainEquivalentOf("prerelease=true");
    }

    [Fact]
    public async Task ResolveLatestVersionInRangeAsync_IncludesPrerelease_WhenEnvironmentOverrideEnabled()
    {
        WorkloadCatalog catalog = NewCatalog(
            new WorkloadCatalogOptions { IncludePrerelease = true },
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0"), V("2.0.0-beta.1"), V("1.5.0")])));
        var range = VersionRange.Parse("[2.0.0-beta.1,2.0.0)");

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionInRangeAsync(
            "alpha", range, includePrerelease: null, cancellationToken: TestContext.Current.CancellationToken);

        resolved!.Version.Should().Be(V("2.0.0-beta.1"));
    }

    [Fact]
    public async Task ResolveLatestVersionInRangeAsync_ExactStableRange_MatchesPrereleaseCandidate_WhenIncludePrereleaseTrue()
    {
        // Regression: the published profile pins node "[3.13.0]" exact but
        // only a "3.13.0-preview.1" candidate exists upstream. NuGet's
        // VersionRange.Satisfies rejects prerelease candidates inside a
        // stable range, so the resolver must apply a prerelease-aware
        // bounds check when IncludePrerelease is on.
        WorkloadCatalog catalog = NewCatalog(
            new WorkloadCatalogOptions { IncludePrerelease = true },
            (_defaultSource, BuildClient(_defaultSource, versions: [V("3.13.0-preview.1")])));
        var range = VersionRange.Parse("[3.13.0]");

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionInRangeAsync(
            "node", range, includePrerelease: null, cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().NotBeNull();
        resolved!.Version.Should().Be(V("3.13.0-preview.1"));
    }

    [Fact]
    public async Task ResolveLatestVersionInRangeAsync_ExplicitFalse_OverridesOptions()
    {
        WorkloadCatalog catalog = NewCatalog(
            new WorkloadCatalogOptions { IncludePrerelease = true },
            (_defaultSource, BuildClient(_defaultSource, versions: [V("3.13.0-preview.1")])));
        var range = VersionRange.Parse("[3.13.0]");

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionInRangeAsync(
            "node", range, includePrerelease: false, cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().BeNull();
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("yes", true)]
    [InlineData("on", true)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("off", false)]
    public void Configure_EnvOverride_WinsBothDirections(string value, bool expected)
    {
        IProcessEnvironment processEnvironment = Substitute.For<IProcessEnvironment>();
        processEnvironment.Get(Constants.WorkloadsSourceEnvironmentVariable).Returns((string?)null);
        processEnvironment.Get(Constants.WorkloadsPrereleaseEnvironmentVariable).Returns(value);
        // CLI version is intentionally prerelease to prove the env value, not auto-detect, wins.
        ICliVersionProvider cliVersionProvider = StubCliVersion("5.0.0-preview.1");
        WorkloadCatalogOptionsSetup setup = new(processEnvironment, cliVersionProvider);
        WorkloadCatalogOptions options = new();

        setup.Configure(options);

        options.IncludePrerelease.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("anything")]
    public void Configure_NoEnvOverride_AutoDetectsFromCliPrerelease(string? value)
    {
        IProcessEnvironment processEnvironment = Substitute.For<IProcessEnvironment>();
        processEnvironment.Get(Constants.WorkloadsSourceEnvironmentVariable).Returns((string?)null);
        processEnvironment.Get(Constants.WorkloadsPrereleaseEnvironmentVariable).Returns(value);
        ICliVersionProvider cliVersionProvider = StubCliVersion("5.0.0-preview.1");
        WorkloadCatalogOptionsSetup setup = new(processEnvironment, cliVersionProvider);
        WorkloadCatalogOptions options = new();

        setup.Configure(options);

        options.IncludePrerelease.Should().BeTrue();
    }

    [Fact]
    public void Configure_StableCli_DefaultsToFalse()
    {
        IProcessEnvironment processEnvironment = Substitute.For<IProcessEnvironment>();
        processEnvironment.Get(Constants.WorkloadsSourceEnvironmentVariable).Returns((string?)null);
        processEnvironment.Get(Constants.WorkloadsPrereleaseEnvironmentVariable).Returns((string?)null);
        ICliVersionProvider cliVersionProvider = StubCliVersion("5.0.0");
        WorkloadCatalogOptionsSetup setup = new(processEnvironment, cliVersionProvider);
        WorkloadCatalogOptions options = new();

        setup.Configure(options);

        options.IncludePrerelease.Should().BeFalse();
    }

    [Fact]
    public void Configure_PrereleaseCli_EnvDisablesOverride()
    {
        IProcessEnvironment processEnvironment = Substitute.For<IProcessEnvironment>();
        processEnvironment.Get(Constants.WorkloadsSourceEnvironmentVariable).Returns((string?)null);
        processEnvironment.Get(Constants.WorkloadsPrereleaseEnvironmentVariable).Returns("false");
        ICliVersionProvider cliVersionProvider = StubCliVersion("5.0.0-preview.1");
        WorkloadCatalogOptionsSetup setup = new(processEnvironment, cliVersionProvider);
        WorkloadCatalogOptions options = new();

        setup.Configure(options);

        options.IncludePrerelease.Should().BeFalse();
    }

    [Fact]
    public void Configure_ResolvesSourceOverride()
    {
        IProcessEnvironment processEnvironment = Substitute.For<IProcessEnvironment>();
        processEnvironment.Get(Constants.WorkloadsSourceEnvironmentVariable).Returns("https://source.test/v3/index.json");
        processEnvironment.Get(Constants.WorkloadsPrereleaseEnvironmentVariable).Returns((string?)null);
        WorkloadCatalogOptionsSetup setup = new(processEnvironment, StubCliVersion("5.0.0"));
        WorkloadCatalogOptions options = new();

        setup.Configure(options);

        options.Source.Should().Be("https://source.test/v3/index.json");
    }

    [Fact]
    public async Task ResolveLatestVersionAsync_ConstrainsToSameMajor_WhenAllowMajorFalse()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0"), V("1.5.0"), V("2.0.0"), V("2.1.0")])));

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionAsync(
            "alpha", includePrerelease: false, currentVersion: V("1.0.0"), allowMajor: false,
            cancellationToken: TestContext.Current.CancellationToken);

        resolved!.Version.Should().Be(V("1.5.0"));
    }

    [Fact]
    public async Task ResolveLatestVersionAsync_NoMatch_ReturnsNull()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0-beta")])));

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionAsync(
            "alpha", includePrerelease: false, cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().BeNull();
    }

    [Fact]
    public async Task ResolveLatestVersionInRangeAsync_PicksHighestStableInsideRange()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("4.900.0"), V("4.1048.199"), V("4.1048.200"), V("4.1100.0")])));

        var range = VersionRange.Parse("[1.8.1, 4.1048.200)");

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionInRangeAsync(
            "alpha", range, includePrerelease: false, cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().NotBeNull();
        resolved!.Version.Should().Be(V("4.1048.199"));
        resolved.Source.Name.Should().Be(_defaultSource.Name);
    }

    [Fact]
    public async Task ResolveLatestVersionOnChannelAsync_PicksHighestVersionAcceptedByPredicate()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions:
                [V("1.0.0"), V("2.0.0-preview.1"), V("2.0.0-preview.3"), V("2.0.0-experimental.1")])));

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionOnChannelAsync(
            "alpha", v => v.Release.StartsWith("preview", StringComparison.Ordinal), cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().NotBeNull();
        resolved!.Version.Should().Be(V("2.0.0-preview.3"));
    }

    [Fact]
    public async Task ResolveLatestVersionOnChannelAsync_NoVersionAccepted_ReturnsNull()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0"), V("2.0.0")])));

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionOnChannelAsync(
            "alpha", v => v.IsPrerelease, cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().BeNull();
    }

    [Fact]
    public async Task ResolveLatestVersionOnChannelAsync_PrereleaseCandidate_RespectsRange()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("4.10.0-ci.1"), V("4.20.0-ci.1")])));
        var range = VersionRange.Parse("[4.0.0, 4.15.0)");

        ResolvedPackage? resolved = await catalog.ResolveLatestVersionOnChannelAsync(
            "alpha", _ => true, versionRange: range, cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().NotBeNull();
        resolved!.Version.Should().Be(V("4.10.0-ci.1"));
    }

    [Fact]
    public async Task ResolveVersionAsync_ReturnsResolvedPackage_WhenSourceHasVersion()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0"), V("2.0.0")])));

        ResolvedPackage? resolved = await catalog.ResolveVersionAsync(
            "alpha", V("2.0.0"), cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().NotBeNull();
        resolved!.Version.Should().Be(V("2.0.0"));
        resolved.Source.Name.Should().Be(_defaultSource.Name);
    }

    [Fact]
    public async Task ResolveVersionAsync_VersionMissing_ReturnsNull()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0")])));

        ResolvedPackage? resolved = await catalog.ResolveVersionAsync(
            "alpha", V("9.9.9"), cancellationToken: TestContext.Current.CancellationToken);

        resolved.Should().BeNull();
    }

    [Fact]
    public async Task ResolveVersionAsync_PreservesPackageId()
    {
        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, BuildClient(_defaultSource, versions: [V("1.0.0")])));

        ResolvedPackage? resolved = await catalog.ResolveVersionAsync(
            "Alpha", V("1.0.0"), cancellationToken: TestContext.Current.CancellationToken);

        resolved!.PackageId.Should().Be("Alpha");
    }

    [Fact]
    public async Task DownloadAsync_DelegatesToResolvedSource()
    {
        byte[] payload = [1, 2, 3];
        FindPackageByIdResource find = Substitute.For<FindPackageByIdResource>();
        find.CopyNupkgToStreamAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Any<Stream>(),
                Arg.Any<SourceCacheContext>(), Arg.Any<ILogger>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                Stream dest = ci.ArgAt<Stream>(2);
                await dest.WriteAsync(payload);
                return true;
            });

        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, new NuGetProtocolSourceClient(TestRepository.Build(_defaultSource, find))));

        await using Stream result = await catalog.DownloadAsync(
            new ResolvedPackage("alpha", V("1.0.0"), _defaultSource), TestContext.Current.CancellationToken);

        var copied = new MemoryStream();
        await result.CopyToAsync(copied, TestContext.Current.CancellationToken);
        copied.ToArray().Should().Equal(payload);
    }

    [Fact]
    public async Task DownloadAsync_NotFound_Throws()
    {
        FindPackageByIdResource find = Substitute.For<FindPackageByIdResource>();
        find.CopyNupkgToStreamAsync(
                Arg.Any<string>(), Arg.Any<NuGetVersion>(), Arg.Any<Stream>(),
                Arg.Any<SourceCacheContext>(), Arg.Any<ILogger>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(false));

        WorkloadCatalog catalog = NewCatalog(
            (_defaultSource, new NuGetProtocolSourceClient(TestRepository.Build(_defaultSource, find))));

        await FluentActions.Awaiting(() => catalog.DownloadAsync(new ResolvedPackage("alpha", V("1.0.0"), _defaultSource))).Should().ThrowAsync<WorkloadPackageNotFoundException>();
    }

    private static NuGetVersion V(string v) => NuGetVersion.Parse(v);

    private sealed class FakeClient(SourceRepository repo, JObject? response, Func<Uri, JObject?>? getPage = null) : NuGetProtocolSourceClient(repo)
    {
        public Uri? LastSearchUri { get; private set; }

        internal override Task<JObject?> FetchSearchResponseAsync(Uri searchUri, CancellationToken cancellationToken)
        {
            LastSearchUri = searchUri;
            return Task.FromResult(getPage is null ? response : getPage(searchUri));
        }
    }

    private static JObject SearchResponse(params (string Id, string Version)[] hits)
    {
        var data = new JArray();
        foreach ((string id, string version) in hits)
        {
            data.Add(new JObject
            {
                ["id"] = id,
                ["version"] = version,
            });
        }

        return new JObject { ["data"] = data, ["totalHits"] = hits.Length };
    }

    private static ServiceIndexResourceV3 NewServiceIndex()
    {
        // Minimal V3 service index that advertises a SearchQueryService URL.
        // The URL itself is irrelevant since FakeClient short-circuits the
        // actual HTTP fetch; advertise server-side filtering so fixtures need no manifests.
        var json = JObject.Parse("""
            {
              "version": "3.0.0",
              "resources": [
                { "@id": "https://search.test/query", "@type": "SearchQueryService/3.5.0" }
              ]
            }
            """);
        return new ServiceIndexResourceV3(json, DateTime.UtcNow);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolveLatestVersion_TransportFailure_WrapsUnlessCallerCanceled(bool cancel)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var failure = new HttpRequestException("Feed unavailable.");
        var resource = Substitute.For<FindPackageByIdResource>();
        resource.GetAllVersionsAsync(Arg.Any<string>(), Arg.Any<SourceCacheContext>(), Arg.Any<ILogger>(), cancellation.Token)
            .Returns(_ =>
            {
                if (cancel)
                {
                    cancellation.Cancel();
                }

                return Task.FromException<IEnumerable<NuGetVersion>>(failure);
            });
        var client = new FakeClient(TestRepository.Build(_defaultSource, NewServiceIndex(), resource), null);
        WorkloadCatalog catalog = NewCatalog((_defaultSource, client));

        Func<Task> resolve = () => catalog.ResolveLatestVersionAsync("alpha", false, cancellationToken: cancellation.Token);

        if (cancel)
        {
            await resolve.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            var error = (await resolve.Should().ThrowAsync<WorkloadCatalogException>()).Which;
            error.InnerException.Should().BeSameAs(failure);
        }
    }

    private static NuGetProtocolSourceClient BuildClient(
        PackageSource source,
        (string Id, string Version)[]? search = null,
        IEnumerable<NuGetVersion>? versions = null)
    {
        FindPackageByIdResource? findResource = null;
        if (versions is not null)
        {
            findResource = Substitute.For<FindPackageByIdResource>();
            findResource.GetAllVersionsAsync(Arg.Any<string>(), Arg.Any<SourceCacheContext>(), Arg.Any<ILogger>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(versions));
        }

        SourceRepository repo = TestRepository.Build(source, NewServiceIndex(), findResource);
        return new FakeClient(repo, search is null ? null : SearchResponse(search));
    }

    private static WorkloadCatalog NewCatalog(params (PackageSource Source, NuGetProtocolSourceClient Client)[] entries)
        => NewCatalog(new WorkloadCatalogOptions(), entries);

    private static WorkloadCatalog NewCatalog(WorkloadCatalogOptions options, params (PackageSource Source, NuGetProtocolSourceClient Client)[] entries)
    {
        var sourceProvider = Substitute.For<IPackageSourceProvider>();
        sourceProvider.GetSource(Arg.Any<string?>()).Returns(entries[0].Source);

        var byName = entries.ToDictionary(e => e.Source.Name, e => e.Client, StringComparer.OrdinalIgnoreCase);
        return new WorkloadCatalog(Options.Create(options), sourceProvider, source => byName[source.Name]);
    }

    private static ICliVersionProvider StubCliVersion(string informational)
    {
        ICliVersionProvider provider = Substitute.For<ICliVersionProvider>();
        provider.InformationalVersion.Returns(informational);
        provider.Version.Returns(informational.Split('-', '+')[0]);
        provider.IsPrerelease.Returns(informational.Contains('-'));
        return provider;
    }
}
