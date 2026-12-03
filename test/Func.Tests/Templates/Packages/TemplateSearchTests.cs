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

    // Mirrors the dotnet new search cache v2.0 shape, including the SDK's bare-string single-value lists,
    // mixed-case property names, and fields this reader ignores.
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
                  "Identity": "Contoso.Functions.Timer.CSharp",
                  "GroupIdentity": "Contoso.Functions.Timer",
                  "Precedence": 100,
                  "Name": "Timer trigger",
                  "ShortNameList": "timer",
                  "Author": "Contoso",
                  "Description": "Runs on a schedule.",
                  "Classifications": [ "Azure Functions", "Trigger" ],
                  "TagsCollection": { "language": "C#", "type": "item" },
                  "Parameters": [ { "Name": "schedule", "DataType": "string", "Choices": null } ],
                  "BaselineInfo": {},
                  "PostActions": [ "210d431b-a78b-4d2f-b762-4ed3e3ea9025" ]
                },
                {
                  "identity": "Contoso.Functions.Http.CSharp",
                  "name": "HTTP trigger",
                  "shortNameList": [ "http", "httptrigger" ],
                  "classifications": [ "Azure Functions", "Web" ]
                },
                { "Identity": "Contoso.Broken", "ShortNameList": "broken" }
              ]
            },
            {
              "Name": "Fabrikam.Queue.Templates",
              "Owners": [ "fabrikam" ],
              "Templates": [
                { "Identity": "Fabrikam.Queue", "Name": "Queue trigger", "ShortNameList": [ "queue" ], "Classifications": [ "Trigger" ] }
              ]
            },
            { "Version": "1.0.0", "Templates": [] },
            42
          ]
        }
        """;

    [Fact]
    public async Task ReadAsync_MapsDotnetSearchCacheTemplatesToOwningPackages()
    {
        TemplateSearchIndex index = await ReadIndexAsync(Index);

        index.SkippedEntryCount.Should().Be(3);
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
