// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Templates.Packages;
using Azure.Functions.Cli.Tests.Update;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplateSearchTests
{
    private const string IndexUrl = "https://cdn.test/templates/search-index.json";

    // The Functions index shape contains package and template metadata; optional properties may be omitted.
    private const string Index = """
        {
          "TemplatePackages": [
            {
              "Name": "Azure.Functions.Templates.Core",
              "Version": "2.0.1",
              "Templates": [
                {
                  "Identity": "Azure.Functions.Template.Timer",
                  "Name": "Timer trigger",
                  "ShortNameList": ["timer"],
                  "Author": "Microsoft",
                  "Description": "A function that runs on a schedule."
                }
              ]
            },
            {
              "Name": "Contoso.Templates.Web",
              "Version": "1.2.0",
              "Description": "Web templates for Contoso",
              "Templates": [
                {
                  "Identity": "Azure.Functions.Template.Http",
                  "Name": "HTTP trigger",
                  "ShortNameList": ["http", "http-trigger"],
                  "GroupIdentity": "Azure.Functions.Template.Http.Group",
                  "Precedence": 100,
                  "Author": "Microsoft",
                  "Description": "A function that runs when it receives an HTTP request.",
                  "Classifications": ["Azure Functions", "HTTP"],
                  "TagsCollection": { "language": "C#", "type": "item" },
                  "Parameters": [
                    {
                      "Name": "authLevel",
                      "DataType": "choice",
                      "Description": "The authorization level.",
                      "Choices": {
                        "anonymous": { "Description": "No key required", "DisplayName": "Anonymous" },
                        "function": { "Description": "Function key required", "DisplayName": "Function" }
                      }
                    }
                  ],
                  "Stacks": ["dotnet"]
                }
              ]
            }
          ]
        }
        """;

    [Fact]
    public async Task ReadAsync_MapsIndexedTemplatesToOwningPackages()
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        index.SkippedEntryCount.Should().Be(0);
        index.Search("trigger").Should().BeEquivalentTo(
            [
                new TemplateSearchResult(
                    "Contoso.Templates.Web", "1.2.0", "Azure.Functions.Template.Http", "HTTP trigger", ["http", "http-trigger"], "Microsoft",
                    "A function that runs when it receives an HTTP request.", ["Azure Functions", "HTTP"])
                {
                    PackageDescription = "Web templates for Contoso",
                    GroupIdentity = "Azure.Functions.Template.Http.Group",
                    Precedence = 100,
                    Tags = new Dictionary<string, string> { ["language"] = "C#", ["type"] = "item" },
                    Parameters =
                    [
                        new TemplateSearchParameter(
                            "authLevel", "choice", "The authorization level.",
                            [new("anonymous", "Anonymous", "No key required"), new("function", "Function", "Function key required")]),
                    ],
                    Stacks = ["dotnet"],
                },
                new TemplateSearchResult(
                    "Azure.Functions.Templates.Core", "2.0.1", "Azure.Functions.Template.Timer", "Timer trigger", ["timer"], "Microsoft",
                    "A function that runs on a schedule.", []),
            ],
            o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task ReadMatchingAsync_ReturnsOnlyMatchingTemplates()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Index));

        TemplateSearchIndex index = await TemplateSearchIndex.ReadMatchingAsync(stream, "timer", TestContext.Current.CancellationToken);

        index.Templates.Should().ContainSingle().Which.PackageId.Should().Be("Azure.Functions.Templates.Core");
        index.SkippedEntryCount.Should().Be(0);
    }

    [Fact]
    public async Task ReadMatchingAsync_ValidatesDuplicatePropertiesInNonmatchingTemplates()
    {
        const string json = """
            {
              "TemplatePackages": [
                {
                  "Name": "Example.Templates",
                  "Templates": [
                    {
                      "Identity": "Example.Other", "Name": "Other", "ShortNameList": ["other"],
                      "Ignored": { "name": 1, "NAME": 2 }
                    }
                  ]
                }
              ]
            }
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        Func<Task> act = () => TemplateSearchIndex.ReadMatchingAsync(stream, "timer", TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage("*duplicate property*");
    }

    [Fact]
    public async Task ReadAsync_IgnoresMalformedOptionalTemplateMetadata()
    {
        const string json = """
            {
              "TemplatePackages": [
                {
                  "Name": "Odd.Templates",
                  "Description": 5,
                  "Templates": [
                    {
                      "Identity": "Odd", "Name": "Odd", "ShortNameList": [ "odd" ],
                      "Precedence": "high", "TagsCollection": { "language": 1, "type": "item" }, "Stacks": "dotnet",
                      "Parameters": [ { "DataType": "string" }, { "Name": "p", "Choices": { "a": null } }, 3 ]
                    }
                  ]
                }
              ]
            }
            """;

        TemplateSearchResult template = (await ReadIndexAsync(json)).Templates.Should().ContainSingle().Subject;

        template.PackageDescription.Should().BeNull();
        template.Precedence.Should().Be(0);
        template.Tags.Should().Equal(new Dictionary<string, string> { ["type"] = "item" });
        template.Language.Should().BeNull();
        template.Stacks.Should().BeEmpty();
        template.Parameters.Should().ContainSingle().Which.Should().BeEquivalentTo(new TemplateSearchParameter("p", null, null, [new("a", null, null)]));
    }

    [Fact]
    public async Task ReadAsync_SkipsMalformedEntriesAndAcceptsBareShortName()
    {
        const string json = """
            {
              "templatePackages": [
                {
                  "name": "Lenient.Templates",
                  "templates": [
                    { "identity": "Lenient.Bare", "name": "Bare short name", "shortNameList": "bare", "classifications": null, "stacks": null },
                    { "identity": "Lenient.Whitespace", "name": "Whitespace short name", "shortNameList": [ " " ] },
                    { "Identity": "Lenient.Empty", "Name": "Empty short names", "ShortNameList": [] },
                    { "Identity": "Lenient.Null", "Name": "Null short names", "ShortNameList": null },
                    { "Identity": "Lenient.NoName", "ShortNameList": [ "noname" ] },
                    { "Name": "No identity", "ShortNameList": [ "noidentity" ] },
                    "not-an-object"
                  ]
                },
                { "Version": "1.0.0", "Templates": [] },
                { "Name": "No.Templates" },
                42
              ]
            }
            """;

        TemplateSearchIndex index = await ReadIndexAsync(json);

        index.SkippedEntryCount.Should().Be(9);
        index.Templates.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new TemplateSearchResult("Lenient.Templates", null, "Lenient.Bare", "Bare short name", ["bare"], null, null, []));
    }

    [Theory]
    [InlineData("TIMER", "Timer trigger")]
    [InlineData("http-trig", "HTTP trigger")]
    [InlineData(" HTTP ", "HTTP trigger")]
    [InlineData("azure functions")]
    [InlineData("contoso")]
    [InlineData("c#")]
    [InlineData("DOTNET")]
    [InlineData("Microsoft")]
    [InlineData("Azure.Functions.Template.Http")]
    [InlineData("request")]
    [InlineData("trigger", "HTTP trigger", "Timer trigger")]
    [InlineData("item")]
    [InlineData("missing")]
    public async Task Search_MatchesOnlyNameOrShortNameIgnoringCase(string name, params string[] expected)
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        index.Search(name).Select(t => t.Name).Should().Equal(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Search_MissingOrBlankNameIsRejected(string? name)
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        Action act = () => index.Search(name!);

        act.Should().Throw<ArgumentException>().WithParameterName("name");
    }

    [Theory]
    [InlineData("""{}""", "no 'TemplatePackages' array")]
    [InlineData("""{ "TemplatePackages": {} }""", "no 'TemplatePackages' array")]
    [InlineData("""[]""", "must be a JSON object")]
    [InlineData("""{ "TemplatePackages": """, "not valid JSON")]
    [InlineData("""{ "Metadata": "one", "metadata": "two", "TemplatePackages": [] }""", "duplicate property")]
    [InlineData("""{ "Metadata": "one", "Metadata": "two", "TemplatePackages": [] }""", "duplicate property")]
    [InlineData("""{ "TemplatePackages": [ { "Name": "A", "name": "B", "Templates": [] } ] }""", "duplicate property")]
    [InlineData(
        """{ "TemplatePackages": [ { "Name": "A", "Templates": [ { "Identity": "T", "identity": "U", "Name": "T", "ShortNameList": "t" } ] } ] }""",
        "duplicate property")]
    [InlineData("""{ "TemplatePackages": [], "Metadata": { "x": 1, "X": 2 } }""", "duplicate property")]
    [InlineData("""{ "TemplatePackages": [ { "Name": "A", "Templates": [], "Extra": [ { "y": 1, "Y": 2 } ] } ] }""", "duplicate property")]
    [InlineData("""{ "TemplatePackages": [ { "Templates": [ { "z": 1, "Z": 2 } ] } ] }""", "duplicate property")]
    public async Task ReadAsync_RejectsMalformedIndex(string json, string message)
    {
        Func<Task> act = () => ReadIndexAsync(json);

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage($"*{message}*");
    }

    [Fact]
    public async Task ReadAsync_RejectsInvalidEscapedSurrogateAsInvalidData()
    {
        const string json = """
            {
              "TemplatePackages": [
                {
                  "Name": "Example.Templates",
                  "Templates": [
                    { "Identity": "Example.Timer", "Name": "Timer \uD800", "ShortNameList": ["timer"] }
                  ]
                }
              ]
            }
            """;

        Func<Task> act = () => ReadIndexAsync(json);

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage("*string that cannot be decoded*");
    }

    [Fact]
    public async Task SearchAsync_DownloadsConfiguredIndexAndFiltersTemplates()
    {
        var lastModified = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
        var handler = new StubHttpMessageHandler((_, _) => Json(Index, "\"v1\"", lastModified));
        var cache = new MemoryTemplateSearchCache();

        IReadOnlyList<TemplateSearchResult> results = await CreateSearch(IndexUrl, handler, cache: cache)
            .SearchAsync("timer", TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.PackageId.Should().Be("Azure.Functions.Templates.Core");
        handler.LastRequest!.RequestUri.Should().Be(new Uri(IndexUrl));
        cache.Entry.Should().BeEquivalentTo(CacheEntry(lastModified: lastModified));
    }

    [Fact]
    public async Task SearchAsync_ReusesCacheWhenServerReturnsNotModified()
    {
        var lastModified = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry(lastModified: lastModified) };
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotModified));

        IReadOnlyList<TemplateSearchResult> results = await CreateSearch(IndexUrl, handler, cache: cache)
            .SearchAsync("timer", TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.PackageId.Should().Be("Azure.Functions.Templates.Core");
        handler.LastRequest!.Headers.IfNoneMatch.Should().ContainSingle().Which.Tag.Should().Be("\"v1\"");
        handler.LastRequest.Headers.IfModifiedSince.Should().Be(lastModified);
        cache.WriteCount.Should().Be(1);
    }

    [Fact]
    public async Task SearchAsync_FreshCacheAvoidsNetworkAndSupportsDifferentQueries()
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry() with { IsFresh = true } };
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No request expected."));
        var search = CreateSearch(IndexUrl, handler, cache: cache);

        var timer = await search.SearchAsync("timer", TestContext.Current.CancellationToken);
        var http = await search.SearchAsync("http", TestContext.Current.CancellationToken);

        timer.Should().ContainSingle().Which.Name.Should().Be("Timer trigger");
        http.Should().ContainSingle().Which.Name.Should().Be("HTTP trigger");
        handler.LastRequest.Should().BeNull();
    }

    [Fact]
    public async Task SearchAsync_ForceRefreshDownloadsWithoutValidatorsEvenWhenCacheIsFresh()
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry() with { IsFresh = true } };
        var handler = new StubHttpMessageHandler((_, _) => Json(Index.Replace("Timer trigger", "New timer trigger", StringComparison.Ordinal), "\"v2\""));

        var results = await CreateSearch(IndexUrl, handler, cache: cache)
            .SearchAsync("timer", forceRefresh: true, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.Name.Should().Be("New timer trigger");
        handler.LastRequest!.Headers.IfNoneMatch.Should().BeEmpty();
        handler.LastRequest.Headers.IfModifiedSince.Should().BeNull();
        handler.LastRequest.Headers.CacheControl!.NoCache.Should().BeTrue();
        cache.Entry!.ETag.Should().Be("\"v2\"");
    }

    [Fact]
    public async Task SearchAsync_InvalidFreshCacheIsDiscardedBeforeUnconditionalDownload()
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry(content: "invalid json") with { IsFresh = true } };
        var handler = new StubHttpMessageHandler((_, _) => Json(Index, "\"v2\""));

        var results = await CreateSearch(IndexUrl, handler, cache: cache).SearchAsync("timer", TestContext.Current.CancellationToken);

        results.Should().ContainSingle();
        handler.LastRequest!.Headers.IfNoneMatch.Should().BeEmpty();
        cache.Invalidated.Should().BeTrue();
    }

    [Theory]
    [InlineData("no-cache", 0)]
    [InlineData("max-age=300", 300)]
    [InlineData("max-age=7200", 3600)]
    public async Task SearchAsync_RespectsServerFreshnessRestrictions(string cacheControl, int expectedSeconds)
    {
        var cache = new MemoryTemplateSearchCache();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = Json(Index, "\"v1\"");
            response.Headers.CacheControl = CacheControlHeaderValue.Parse(cacheControl);
            return response;
        });

        await CreateSearch(IndexUrl, handler, cache: cache).SearchAsync("timer", TestContext.Current.CancellationToken);

        cache.Entry!.FreshnessLifetime.Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Fact]
    public async Task SearchAsync_PersistentCacheSkipsRequestsUntilExpiryAndRenewsOnNotModified()
    {
        using TempDirectory home = new PhysicalFileSystem().CreateTempDirectory();
        var clock = Substitute.For<TimeProvider>();
        var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z");
        clock.GetUtcNow().Returns(start);
        var paths = new CliConfigurationPathsOptions(home.Path);
        var fileSystem = new PhysicalFileSystem();
        var cache = new FileTemplateSearchCache(fileSystem, paths, clock, NullLogger<FileTemplateSearchCache>.Instance);
        int requests = 0;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            requests++;
            return request.Headers.IfNoneMatch.Count > 0 ? new HttpResponseMessage(HttpStatusCode.NotModified) : Json(Index, "\"v1\"");
        });
        await CreateSearch(IndexUrl, handler, cache: cache).SearchAsync("timer", TestContext.Current.CancellationToken);

        clock.GetUtcNow().Returns(start.AddMinutes(59));
        var reader = new FileTemplateSearchCache(fileSystem, paths, clock, NullLogger<FileTemplateSearchCache>.Instance);
        var results = await CreateSearch(IndexUrl, handler, cache: reader).SearchAsync("http", TestContext.Current.CancellationToken);
        results.Should().ContainSingle().Which.Name.Should().Be("HTTP trigger");
        requests.Should().Be(1);

        clock.GetUtcNow().Returns(start.AddHours(1));
        await CreateSearch(IndexUrl, handler, cache: reader).SearchAsync("timer", TestContext.Current.CancellationToken);
        requests.Should().Be(2);
        handler.LastRequest!.Headers.IfNoneMatch.Should().ContainSingle();

        clock.GetUtcNow().Returns(start.AddHours(1).AddMinutes(59));
        await CreateSearch(IndexUrl, handler, cache: reader).SearchAsync("timer", TestContext.Current.CancellationToken);
        requests.Should().Be(2);
    }

    [Fact]
    public async Task SearchAsync_RetriesUnconditionallyWhenNotModifiedCacheIsInvalid()
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry(content: "not json") };
        int requests = 0;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            requests++;
            return requests == 1
                ? new HttpResponseMessage(HttpStatusCode.NotModified)
                : Json(Index, "\"v2\"");
        });

        IReadOnlyList<TemplateSearchResult> results = await CreateSearch(IndexUrl, handler, cache: cache)
            .SearchAsync("timer", TestContext.Current.CancellationToken);

        results.Should().ContainSingle();
        requests.Should().Be(2);
        handler.LastRequest!.Headers.IfNoneMatch.Should().BeEmpty();
        cache.Invalidated.Should().BeTrue();
        cache.Entry!.ETag.Should().Be("\"v2\"");
    }

    [Fact]
    public async Task SearchAsync_InvalidFreshIndexDoesNotLeaveOlderCacheEntry()
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry() };
        var handler = new StubHttpMessageHandler((_, _) => Json("""{"Packages":[]}""", "\"v2\""));

        Func<Task> act = () => CreateSearch(IndexUrl, handler, cache: cache)
            .SearchAsync("timer", TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplateSearchException>().WithMessage("*not supported*");
        cache.Invalidated.Should().BeTrue();
        cache.WriteCount.Should().Be(0);
        cache.Entry.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchAsync_ReusesCacheOnlyWhenNotModifiedComesFromTheCachedRedirectTarget(bool targetChanged)
    {
        var previous = new Uri("https://cdn.test/v1/index.json");
        var target = targetChanged ? new Uri("https://cdn.test/v2/index.json") : previous;
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry(resource: previous, lastModified: DateTimeOffset.UnixEpoch) };
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            requests.Add(request);

            // Simulate the built-in redirect handler, which rewrites the request URI to the final hop.
            request.RequestUri = target;
            HttpResponseMessage response = request.Headers.IfNoneMatch.Any()
                ? new HttpResponseMessage(HttpStatusCode.NotModified)
                : Json(Index.Replace("Timer trigger", "New timer trigger", StringComparison.Ordinal), "\"v2\"");
            response.RequestMessage = request;
            return response;
        });

        var results = await CreateSearch(IndexUrl, handler, cache: cache).SearchAsync("timer", TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.Name.Should().Be(targetChanged ? "New timer trigger" : "Timer trigger");
        requests[0].Headers.IfNoneMatch.Should().ContainSingle().Which.Tag.Should().Be("\"v1\"");
        requests[0].Headers.IfModifiedSince.Should().Be(DateTimeOffset.UnixEpoch);
        if (targetChanged)
        {
            requests.Should().HaveCount(2);
            requests[1].Headers.IfNoneMatch.Should().BeEmpty();
            requests[1].Headers.IfModifiedSince.Should().BeNull();
            cache.Entry!.ResourceKey.Should().Be(FileTemplateSearchCache.GetUriKey(target));
        }
        else
        {
            requests.Should().ContainSingle();
            cache.Entry!.ResourceKey.Should().Be(FileTemplateSearchCache.GetUriKey(previous));
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task SearchAsync_NoStoreDiscardsCacheWithoutLosingResults(HttpStatusCode statusCode)
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry() };
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = statusCode == HttpStatusCode.OK ? Json(Index, "\"v2\"") : new HttpResponseMessage(statusCode);
            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            return response;
        });

        var results = await CreateSearch(IndexUrl, handler, cache: cache).SearchAsync("timer", TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.Name.Should().Be("Timer trigger");
        cache.Entry.Should().BeNull();
        cache.WriteCount.Should().Be(0);
    }

    [Theory]
    [InlineData("iso-8859-1")]
    [InlineData("unknown-charset")]
    public async Task SearchAsync_PreservesUtf8IndexBytesRegardlessOfDeclaredCharset(string charset)
    {
        const string templateName = "D\u00e9clencheur";
        string index = Index.Replace("Timer trigger", templateName, StringComparison.Ordinal);
        var cache = new MemoryTemplateSearchCache();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = Json(index, "\"v1\"");
            response.Content.Headers.ContentType!.CharSet = charset;
            return response;
        });

        var results = await CreateSearch(IndexUrl, handler, cache: cache).SearchAsync(templateName, TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.Name.Should().Be(templateName);
        cache.Entry!.Content.Should().Equal(Encoding.UTF8.GetBytes(index));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task SearchAsync_MissingOrBlankNameIsRejectedWithoutRequest(string? name)
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No request expected."));

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync(name!, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("name");
        handler.LastRequest.Should().BeNull();
    }

    [Theory]
    [InlineData(null, TemplateSearchOptionsSetup.DefaultIndexUrl)]
    [InlineData("  ", TemplateSearchOptionsSetup.DefaultIndexUrl)]
    [InlineData(IndexUrl, IndexUrl)]
    public void Options_UseEnvironmentIndexUrlOrDefault(string? configured, string expected)
    {
        var environment = Substitute.For<IProcessEnvironment>();
        environment.Get(TemplateSearchOptionsSetup.IndexUrlEnvironmentVariable).Returns(configured);
        var options = new TemplateSearchOptions();

        new TemplateSearchOptionsSetup(environment).Configure(options);

        options.IndexUrl.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task SearchAsync_UnconfiguredIndexGivesGuidanceWithoutRequest(string? indexUrl)
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No request expected."));

        Func<Task> act = () => CreateSearch(indexUrl, handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplateSearchException>()
            .WithMessage($"*not configured*{TemplateSearchOptionsSetup.IndexUrlEnvironmentVariable}*");
        handler.LastRequest.Should().BeNull();
    }

    [Theory]
    [InlineData("cdn.test/index.json")]
    [InlineData("file:///C:/secret/index.json")]
    [InlineData("https://user:secret@cdn.test/index.json")]
    [InlineData("https://cdn.test/index.json#secret")]
    public async Task SearchAsync_InvalidIndexUrlIsRejectedWithoutEchoingIt(string indexUrl)
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No request expected."));

        Func<Task> act = () => CreateSearch(indexUrl, handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("absolute HTTP(S) URL").And.NotContain("secret");
        handler.LastRequest.Should().BeNull();
    }

    [Fact]
    public async Task SearchAsync_HttpFailureReportsStatusAndRedactsQuery()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = $"Not Found at {IndexUrl}?sig=secret" });

        Func<Task> act = () => CreateSearch(IndexUrl + "?sig=secret", handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain($"'{IndexUrl}'").And.Contain($"HTTP 404 (Not Found at {IndexUrl})");
        error.ToString().Should().NotContain("secret");
        handler.LastRequest!.RequestUri!.Query.Should().Be("?sig=secret");
    }

    [Fact]
    public async Task SearchAsync_NetworkFailureIsWrapped()
    {
        var failure = new HttpRequestException("Connection refused.");
        var handler = new StubHttpMessageHandler((_, _) => throw failure);

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("Could not download").And.Contain(IndexUrl);
        error.InnerException.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task SearchAsync_NestedNetworkFailureDiagnosticsAreRedacted()
    {
        var failure = new HttpRequestException(
            "Redirect failed.", new IOException($"Could not connect to https://user:pass@mirror.test/index.json?sig=secret and {IndexUrl}?sig=secret."));
        var handler = new StubHttpMessageHandler((_, _) => throw failure);

        Func<Task> act = () => CreateSearch(IndexUrl + "?sig=secret", handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        string details = (await act.Should().ThrowAsync<TemplateSearchException>()).Which.ToString();
        details.Should().Contain("https://mirror.test/index.json").And.Contain("Redirect failed.")
            .And.NotContain("secret").And.NotContain("pass@");
    }

    [Fact]
    public async Task SearchAsync_UnparseableCredentialUrlIsRedacted()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("Could not reach http://user:pass@127.0.0.1:bad/path."));

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        string details = (await act.Should().ThrowAsync<TemplateSearchException>()).Which.ToString();
        details.Should().Contain("[unparseable URL]").And.NotContain("user").And.NotContain("pass");
    }

    [Fact]
    public async Task SearchAsync_TimeoutIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new TaskCanceledException("Timed out.", new TimeoutException($"No response from {IndexUrl}?sig=secret.")));

        Func<Task> act = () => CreateSearch(IndexUrl + "?sig=secret", handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("Timed out");
        error.ToString().Should().Contain(IndexUrl).And.NotContain("secret");
    }

    [Fact]
    public async Task SearchAsync_StalledBodyAfterHeadersTimesOut()
    {
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) });

        Func<Task> act = () => CreateSearch(IndexUrl, handler, TimeSpan.FromMilliseconds(200))
            .SearchAsync("timer", TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<TemplateSearchException>()).Which.Message.Should().Contain("Timed out");
    }

    [Fact]
    public async Task SearchAsync_DuplicatePropertyIndexIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) => Json("""{ "TemplatePackages": [], "templatepackages": [] }"""));

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("is not supported").And.Contain("duplicate property");
        error.InnerException.Should().BeOfType<InvalidDataException>();
    }

    [Fact]
    public async Task SearchAsync_IndexWithoutTemplatePackagesIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) => Json("""{ "Packages": [] }"""));

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync("timer", TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("is not supported").And.Contain("TemplatePackages");
        error.InnerException.Should().BeOfType<InvalidDataException>();
    }

    [Fact]
    public async Task SearchAsync_CancellationPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            cancellation.Cancel();
            throw new TaskCanceledException();
        });

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync("timer", cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static async Task<TemplateSearchIndex> ReadIndexAsync(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await TemplateSearchIndex.ReadAsync(stream, TestContext.Current.CancellationToken);
    }

    private static HttpResponseMessage Json(string json, string? etag = null, DateTimeOffset? lastModified = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (etag is not null)
        {
            response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        }

        response.Content.Headers.LastModified = lastModified;
        return response;
    }

    private static TemplateSearchCacheEntry CacheEntry(string content = Index, Uri? resource = null, DateTimeOffset? lastModified = null) =>
        new(FileTemplateSearchCache.GetUriKey(resource ?? new Uri(IndexUrl)), "\"v1\"", lastModified, Encoding.UTF8.GetBytes(content));

    private static TemplateSearch CreateSearch(
        string? indexUrl, HttpMessageHandler handler, TimeSpan? timeout = null, ITemplateSearchCache? cache = null)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(TemplateSearch.HttpClientName).Returns(_ =>
        {
            var client = new HttpClient(handler, disposeHandler: false);
            if (timeout is { } value)
            {
                client.Timeout = value;
            }

            return client;
        });
        cache ??= new MemoryTemplateSearchCache();
        return new TemplateSearch(factory, Options.Create(new TemplateSearchOptions { IndexUrl = indexUrl }), cache, NullLogger<TemplateSearch>.Instance);
    }

    private sealed class MemoryTemplateSearchCache : ITemplateSearchCache
    {
        public TemplateSearchCacheEntry? Entry { get; set; }

        public bool Invalidated { get; private set; }

        public int WriteCount { get; private set; }

        public Task<TemplateSearchCacheEntry?> ReadAsync(Uri indexUri, CancellationToken cancellationToken) => Task.FromResult(Entry);

        public Task WriteAsync(Uri indexUri, TemplateSearchCacheEntry entry, CancellationToken cancellationToken)
        {
            Entry = entry;
            WriteCount++;
            return Task.CompletedTask;
        }

        public Task InvalidateAsync(Uri indexUri, CancellationToken cancellationToken)
        {
            Entry = null;
            Invalidated = true;
            return Task.CompletedTask;
        }
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
