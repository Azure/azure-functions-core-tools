// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Text;
using Azure.Functions.Cli.Templates.Packages;
using Azure.Functions.Cli.Tests.Update;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplateSearchTests
{
    private const string IndexUrl = "https://cdn.test/templates/searchCacheV2.json";

    // Matches what the .NET SDK's template search cache serializer writes for version 2.0: every property is emitted (nulls included),
    // ShortNameList and Classifications are always arrays, a single owner is a bare string, and packages are sorted by name.
    private const string Index = """
        {
          "Version": "2.0",
          "TemplatePackages": [
            {
              "Name": "Contoso.Functions.Templates",
              "Version": "1.2.0",
              "TotalDownloads": 1200,
              "Owners": "contoso",
              "Reserved": true,
              "Description": "Contoso Functions templates",
              "IconUrl": "https://cdn.test/icon.png",
              "Templates": [
                {
                  "Identity": "Contoso.Functions.Http.CSharp",
                  "GroupIdentity": "Contoso.Functions.Http",
                  "Precedence": 0,
                  "Name": "HTTP trigger",
                  "ShortNameList": [ "http", "httptrigger" ],
                  "Author": null,
                  "Description": null,
                  "ThirdPartyNotices": null,
                  "Classifications": [ "Azure Functions", "Web" ],
                  "TagsCollection": { "language": "C#", "type": "item" },
                  "Parameters": [],
                  "BaselineInfo": {},
                  "PostActions": []
                },
                {
                  "Identity": "Contoso.Functions.Timer.CSharp",
                  "GroupIdentity": "Contoso.Functions.Timer",
                  "Precedence": 100,
                  "Name": "Timer trigger",
                  "ShortNameList": [ "timer" ],
                  "Author": "Contoso",
                  "Description": "Runs on a schedule.",
                  "ThirdPartyNotices": null,
                  "Classifications": [ "Azure Functions", "Trigger" ],
                  "TagsCollection": { "language": "C#", "type": "item" },
                  "Parameters": [
                    {
                      "Name": "schedule",
                      "DataType": "choice",
                      "Description": "CRON schedule.",
                      "DefaultIfOptionWithoutValue": null,
                      "Choices": { "0 */5 * * * *": { "Description": "Every five minutes", "DisplayName": null } }
                    }
                  ],
                  "BaselineInfo": {},
                  "PostActions": [ "210d431b-a78b-4d2f-b762-4ed3e3ea9025" ]
                }
              ]
            },
            {
              "Name": "Fabrikam.Queue.Templates",
              "Version": null,
              "TotalDownloads": 0,
              "Owners": [ "fabrikam", "fabrikam-bot" ],
              "Reserved": false,
              "Description": null,
              "IconUrl": null,
              "Templates": [
                {
                  "Identity": "Fabrikam.Queue",
                  "GroupIdentity": null,
                  "Precedence": 0,
                  "Name": "Queue trigger",
                  "ShortNameList": [ "queue" ],
                  "Author": null,
                  "Description": null,
                  "ThirdPartyNotices": null,
                  "Classifications": [ "Trigger" ],
                  "TagsCollection": {},
                  "Parameters": [],
                  "BaselineInfo": {},
                  "PostActions": []
                }
              ]
            }
          ]
        }
        """;

    [Fact]
    public async Task ReadAsync_MapsDotnetSearchCacheTemplatesToOwningPackages()
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        index.SkippedEntryCount.Should().Be(0);
        index.Search(null).Should().BeEquivalentTo(
            [
                new TemplateSearchResult(
                    "Contoso.Functions.Templates", "1.2.0", "Contoso.Functions.Http.CSharp", "HTTP trigger", ["http", "httptrigger"], null, null,
                    ["Azure Functions", "Web"]),
                new TemplateSearchResult("Fabrikam.Queue.Templates", null, "Fabrikam.Queue", "Queue trigger", ["queue"], null, null, ["Trigger"]),
                new TemplateSearchResult(
                    "Contoso.Functions.Templates", "1.2.0", "Contoso.Functions.Timer.CSharp", "Timer trigger", ["timer"], "Contoso", "Runs on a schedule.",
                    ["Azure Functions", "Trigger"]),
            ],
            o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task ReadAsync_AcceptsWhatTheDotnetReaderAcceptsAndSkipsWhatItRejects()
    {
        const string json = """
            {
              "version": "2.0",
              "templatePackages": [
                {
                  "name": "Lenient.Templates",
                  "templates": [
                    { "identity": "Lenient.Bare", "name": "Bare short name", "shortNameList": "bare", "classifications": "ignored" },
                    { "Identity": "Lenient.Empty", "Name": "Empty short names", "ShortNameList": [] },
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

        index.SkippedEntryCount.Should().Be(7);
        index.Templates.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new TemplateSearchResult("Lenient.Templates", null, "Lenient.Bare", "Bare short name", ["bare"], null, null, []));
    }
    [Theory]
    [InlineData("TIMER", "Timer trigger")]
    [InlineData("httptrig", "HTTP trigger")]
    [InlineData(" web ", "HTTP trigger")]
    [InlineData("fabrikam", "Queue trigger")]
    [InlineData("trigger", "HTTP trigger", "Queue trigger", "Timer trigger")]
    [InlineData("missing")]
    public async Task Search_MatchesNameShortNameClassificationOrPackageIdIgnoringCase(string query, params string[] expected)
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        index.Search(query).Select(t => t.Name).Should().Equal(expected);
    }

    [Theory]
    [InlineData("""{ "TemplatePackages": [] }""", "no 'Version'")]
    [InlineData("""{ "Version": "1.0.0.3", "TemplatePackages": [] }""", "'1.0.0.3' is not supported")]
    [InlineData("""{ "Version": 2, "TemplatePackages": [] }""", "no 'Version'")]
    [InlineData("""{ "Version": "2.0" }""", "no 'TemplatePackages' array")]
    [InlineData("""{ "Version": "2.0", "TemplatePackages": {} }""", "no 'TemplatePackages' array")]
    [InlineData("""[]""", "must be a JSON object")]
    [InlineData("""{ "Version": """, "not valid JSON")]
    [InlineData("""{ "Version": "2.0", "version": "2.0", "TemplatePackages": [] }""", "duplicate property")]
    [InlineData("""{ "Version": "2.0", "Version": "2.0", "TemplatePackages": [] }""", "duplicate property")]
    [InlineData("""{ "Version": "2.0", "TemplatePackages": [ { "Name": "A", "name": "B", "Templates": [] } ] }""", "duplicate property")]
    [InlineData(
        """{ "Version": "2.0", "TemplatePackages": [ { "Name": "A", "Templates": [ { "Identity": "T", "identity": "U", "Name": "T", "ShortNameList": "t" } ] } ] }""",
        "duplicate property")]
    public async Task ReadAsync_RejectsUnsupportedOrMalformedIndex(string json, string message)
    {
        Func<Task> act = () => ReadIndexAsync(json);

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage($"*{message}*");
    }

    [Fact]
    public async Task SearchAsync_DownloadsConfiguredIndexAndFiltersTemplates()
    {
        var handler = new StubHttpMessageHandler((_, _) => Json(Index));

        IReadOnlyList<TemplateSearchResult> results = await CreateSearch(IndexUrl, handler).SearchAsync("queue", TestContext.Current.CancellationToken);

        results.Should().ContainSingle().Which.PackageId.Should().Be("Fabrikam.Queue.Templates");
        handler.LastRequest!.RequestUri.Should().Be(new Uri(IndexUrl));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task SearchAsync_UnconfiguredIndexGivesGuidanceWithoutRequest(string? indexUrl)
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No request expected."));

        Func<Task> act = () => CreateSearch(indexUrl, handler).SearchAsync(null, TestContext.Current.CancellationToken);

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

        Func<Task> act = () => CreateSearch(indexUrl, handler).SearchAsync(null, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("absolute HTTP(S) URL").And.NotContain("secret");
        handler.LastRequest.Should().BeNull();
    }

    [Fact]
    public async Task SearchAsync_HttpFailureReportsStatusAndRedactsQuery()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = $"Not Found at {IndexUrl}?sig=secret" });

        Func<Task> act = () => CreateSearch(IndexUrl + "?sig=secret", handler).SearchAsync(null, TestContext.Current.CancellationToken);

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

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync(null, TestContext.Current.CancellationToken);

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

        Func<Task> act = () => CreateSearch(IndexUrl + "?sig=secret", handler).SearchAsync(null, TestContext.Current.CancellationToken);

        string details = (await act.Should().ThrowAsync<TemplateSearchException>()).Which.ToString();
        details.Should().Contain("https://mirror.test/index.json").And.Contain("Redirect failed.")
            .And.NotContain("secret").And.NotContain("pass@");
    }

    [Fact]
    public async Task SearchAsync_TimeoutIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new TaskCanceledException("Timed out.", new TimeoutException($"No response from {IndexUrl}?sig=secret.")));

        Func<Task> act = () => CreateSearch(IndexUrl + "?sig=secret", handler).SearchAsync(null, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("Timed out");
        error.ToString().Should().Contain(IndexUrl).And.NotContain("secret");
    }

    [Fact]
    public async Task SearchAsync_DuplicatePropertyIndexIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) => Json("""{ "Version": "2.0", "VERSION": "2.0", "TemplatePackages": [] }"""));

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync(null, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("is not supported").And.Contain("duplicate property");
        error.InnerException.Should().BeOfType<InvalidDataException>();
    }

    [Fact]
    public async Task SearchAsync_UnsupportedIndexIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) => Json("""{ "Version": "1.0.0.0", "TemplatePackages": [] }"""));

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync(null, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("is not supported").And.Contain("Expected version '2.0'");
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

        Func<Task> act = () => CreateSearch(IndexUrl, handler).SearchAsync(null, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    private static async Task<TemplateSearchIndex> ReadIndexAsync(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await TemplateSearchIndex.ReadAsync(stream, TestContext.Current.CancellationToken);
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static TemplateSearch CreateSearch(string? indexUrl, HttpMessageHandler handler)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(TemplateSearch.HttpClientName).Returns(_ => new HttpClient(handler, disposeHandler: false));
        return new TemplateSearch(factory, Options.Create(new TemplateSearchOptions { IndexUrl = indexUrl }), NullLogger<TemplateSearch>.Instance);
    }
}
