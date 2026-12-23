// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Templates.Packages;
using Azure.Functions.Cli.Tests.Update;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplateSearchCatalogTests : IDisposable
{
    private const string IndexUrl = "https://cdn.test/templates/search-index.json";
    private const string Index = TemplateSearchIndexTests.Index;

    private readonly List<HttpClient> _clients = [];

    public void Dispose()
    {
        foreach (HttpClient client in _clients)
        {
            client.Dispose();
        }
    }

    [Fact]
    public async Task GetIndexAsync_DownloadsConfiguredIndexAndReturnsCompleteCatalog()
    {
        var lastModified = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
        var handler = new StubHttpMessageHandler((_, _) => Json(Index, "\"v1\"", lastModified));
        var cache = new MemoryTemplateSearchCache();

        TemplateSearchIndex results = await CreateCatalog(IndexUrl, handler, cache: cache)
            .GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        results.Templates.Should().HaveCount(2);
        results.Search("timer").Should().ContainSingle().Which.PackageId.Should().Be("Azure.Functions.Templates.Core");
        handler.LastRequest!.RequestUri.Should().Be(new Uri(IndexUrl));
        cache.Entry.Should().BeEquivalentTo(CacheEntry(lastModified: lastModified));
    }

    [Fact]
    public async Task GetIndexAsync_ReusesCacheWhenServerReturnsNotModified()
    {
        var lastModified = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry(lastModified: lastModified) };
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.NotModified));

        TemplateSearchIndex results = await CreateCatalog(IndexUrl, handler, cache: cache)
            .GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        results.Search("timer").Should().ContainSingle().Which.PackageId.Should().Be("Azure.Functions.Templates.Core");
        handler.LastRequest!.Headers.IfNoneMatch.Should().ContainSingle().Which.Tag.Should().Be("\"v1\"");
        handler.LastRequest.Headers.IfModifiedSince.Should().Be(lastModified);
        cache.WriteCount.Should().Be(1);
    }

    [Fact]
    public async Task GetIndexAsync_FreshCacheAvoidsNetworkAndSupportsDifferentQueries()
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry() with { IsFresh = true } };
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No request expected."));
        var catalog = CreateCatalog(IndexUrl, handler, cache: cache);

        var timer = await catalog.GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);
        var http = await catalog.GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        timer.Search("timer").Should().ContainSingle().Which.Name.Should().Be("Timer trigger");
        http.Search("http").Should().ContainSingle().Which.Name.Should().Be("HTTP trigger");
        handler.LastRequest.Should().BeNull();
    }

    [Fact]
    public async Task GetIndexAsync_ForceRefreshDownloadsWithoutValidatorsEvenWhenCacheIsFresh()
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry() with { IsFresh = true } };
        var handler = new StubHttpMessageHandler((_, _) => Json(Index.Replace("Timer trigger", "New timer trigger", StringComparison.Ordinal), "\"v2\""));

        var results = await CreateCatalog(IndexUrl, handler, cache: cache)
            .GetIndexAsync(forceRefresh: true, TestContext.Current.CancellationToken);

        results.Search("timer").Should().ContainSingle().Which.Name.Should().Be("New timer trigger");
        handler.LastRequest!.Headers.IfNoneMatch.Should().BeEmpty();
        handler.LastRequest.Headers.IfModifiedSince.Should().BeNull();
        handler.LastRequest.Headers.CacheControl!.NoCache.Should().BeTrue();
        cache.Entry!.ETag.Should().Be("\"v2\"");
    }

    [Theory]
    [InlineData("invalid json")]
    [InlineData("""{"TemplatePackages":[{"Name":"A","Templates":[{"Identity":"A","Name":"A","ShortNameList":"a"}]}]}""")]
    public async Task GetIndexAsync_InvalidFreshCacheIsDiscardedBeforeUnconditionalDownload(string invalidIndex)
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry(content: invalidIndex) with { IsFresh = true } };
        var handler = new StubHttpMessageHandler((_, _) => Json(Index, "\"v2\""));

        var results = await CreateCatalog(IndexUrl, handler, cache: cache).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        results.Search("timer").Should().ContainSingle();
        handler.LastRequest!.Headers.IfNoneMatch.Should().BeEmpty();
        cache.Invalidated.Should().BeTrue();
    }

    [Theory]
    [InlineData("no-cache", 0)]
    [InlineData("max-age=300", 300)]
    [InlineData("max-age=7200", 3600)]
    public async Task GetIndexAsync_RespectsServerFreshnessRestrictions(string cacheControl, int expectedSeconds)
    {
        var cache = new MemoryTemplateSearchCache();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = Json(Index, "\"v1\"");
            response.Headers.CacheControl = CacheControlHeaderValue.Parse(cacheControl);
            return response;
        });

        await CreateCatalog(IndexUrl, handler, cache: cache).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        cache.Entry!.FreshnessLifetime.Should().Be(TimeSpan.FromSeconds(expectedSeconds));
    }

    [Fact]
    public async Task GetIndexAsync_PersistentCacheSkipsRequestsUntilExpiryAndRenewsOnNotModified()
    {
        var fileSystem = new VirtualTemplateFileSystem();
        var clock = Substitute.For<TimeProvider>();
        var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z");
        clock.GetUtcNow().Returns(start);
        var paths = new CliConfigurationPathsOptions(fileSystem.Home);
        var cache = new FileTemplateSearchCache(fileSystem, paths, clock, NullLogger<FileTemplateSearchCache>.Instance);
        int requests = 0;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            requests++;
            return request.Headers.IfNoneMatch.Count > 0 ? new HttpResponseMessage(HttpStatusCode.NotModified) : Json(Index, "\"v1\"");
        });
        await CreateCatalog(IndexUrl, handler, cache: cache).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        clock.GetUtcNow().Returns(start.AddMinutes(59));
        var reader = new FileTemplateSearchCache(fileSystem, paths, clock, NullLogger<FileTemplateSearchCache>.Instance);
        var results = await CreateCatalog(IndexUrl, handler, cache: reader).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);
        results.Search("http").Should().ContainSingle().Which.Name.Should().Be("HTTP trigger");
        requests.Should().Be(1);

        clock.GetUtcNow().Returns(start.AddHours(1));
        await CreateCatalog(IndexUrl, handler, cache: reader).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);
        requests.Should().Be(2);
        handler.LastRequest!.Headers.IfNoneMatch.Should().ContainSingle();

        clock.GetUtcNow().Returns(start.AddHours(1).AddMinutes(59));
        await CreateCatalog(IndexUrl, handler, cache: reader).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);
        requests.Should().Be(2);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"TemplatePackages":[{"Name":"A","Templates":[{"Identity":"A","Name":"A","ShortNameList":"a"}]}]}""")]
    public async Task GetIndexAsync_RetriesUnconditionallyWhenNotModifiedCacheIsInvalid(string invalidIndex)
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry(content: invalidIndex) };
        int requests = 0;
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            requests++;
            return requests == 1
                ? new HttpResponseMessage(HttpStatusCode.NotModified)
                : Json(Index, "\"v2\"");
        });

        TemplateSearchIndex results = await CreateCatalog(IndexUrl, handler, cache: cache)
            .GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        results.Search("timer").Should().ContainSingle();
        requests.Should().Be(2);
        handler.LastRequest!.Headers.IfNoneMatch.Should().BeEmpty();
        cache.Invalidated.Should().BeTrue();
        cache.Entry!.ETag.Should().Be("\"v2\"");
    }

    [Theory]
    [InlineData("""{"Packages":[]}""")]
    [InlineData("""{"TemplatePackages":[{"Name":"A","Templates":[{"Identity":"A","Name":"A","ShortNameList":["a"],"Parameters":[{}]}]}]}""")]
    public async Task GetIndexAsync_InvalidFreshIndexDoesNotLeaveOlderCacheEntry(string invalidIndex)
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry() };
        var handler = new StubHttpMessageHandler((_, _) => Json(invalidIndex, "\"v2\""));

        Func<Task> act = () => CreateCatalog(IndexUrl, handler, cache: cache)
            .GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplateSearchException>().WithMessage("*not supported*");
        cache.Invalidated.Should().BeTrue();
        cache.WriteCount.Should().Be(0);
        cache.Entry.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetIndexAsync_ReusesCacheOnlyWhenNotModifiedComesFromTheCachedRedirectTarget(bool targetChanged)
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

        var results = await CreateCatalog(IndexUrl, handler, cache: cache).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        results.Search("timer").Should().ContainSingle().Which.Name.Should().Be(targetChanged ? "New timer trigger" : "Timer trigger");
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
    public async Task GetIndexAsync_NoStoreDiscardsCacheWithoutLosingResults(HttpStatusCode statusCode)
    {
        var cache = new MemoryTemplateSearchCache { Entry = CacheEntry() };
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = statusCode == HttpStatusCode.OK ? Json(Index, "\"v2\"") : new HttpResponseMessage(statusCode);
            response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
            return response;
        });

        var results = await CreateCatalog(IndexUrl, handler, cache: cache).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        results.Search("timer").Should().ContainSingle().Which.Name.Should().Be("Timer trigger");
        cache.Entry.Should().BeNull();
        cache.WriteCount.Should().Be(0);
    }

    [Theory]
    [InlineData("iso-8859-1")]
    [InlineData("unknown-charset")]
    public async Task GetIndexAsync_PreservesUtf8IndexBytesRegardlessOfDeclaredCharset(string charset)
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

        var results = await CreateCatalog(IndexUrl, handler, cache: cache).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        results.Search(templateName).Should().ContainSingle().Which.Name.Should().Be(templateName);
        cache.Entry!.Content.Should().Equal(Encoding.UTF8.GetBytes(index));
    }

    [Theory]
    [InlineData(null, TemplateSearchOptionsSetup.DefaultIndexUrl)]
    [InlineData("  ", TemplateSearchOptionsSetup.DefaultIndexUrl)]
    [InlineData(IndexUrl, IndexUrl)]
    public void Options_UseEnvironmentIndexUrlOrDefault(string? configured, string expected)
    {
        ICliConfigurationProvider configurationProvider = Substitute.For<ICliConfigurationProvider>();
        configurationProvider.GetEnvironmentConfiguration(Arg.Any<string[]>()).Returns(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TEMPLATES_SEARCH_INDEX_URL"] = configured,
            })
            .Build());
        var options = new TemplateSearchOptions();

        new TemplateSearchOptionsSetup(configurationProvider).Configure(options);

        options.IndexUrl.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task GetIndexAsync_UnconfiguredIndexGivesGuidanceWithoutRequest(string? indexUrl)
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No request expected."));

        Func<Task> act = () => CreateCatalog(indexUrl, handler).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<TemplateSearchException>()
            .WithMessage($"*not configured*{TemplateSearchOptionsSetup.IndexUrlEnvironmentVariable}*");
        handler.LastRequest.Should().BeNull();
    }

    [Theory]
    [InlineData("cdn.test/index.json")]
    [InlineData("file:///C:/secret/index.json")]
    [InlineData("https://user:secret@cdn.test/index.json")]
    [InlineData("https://cdn.test/index.json#secret")]
    public async Task GetIndexAsync_InvalidIndexUrlIsRejectedWithoutEchoingIt(string indexUrl)
    {
        var handler = new StubHttpMessageHandler((_, _) => throw new InvalidOperationException("No request expected."));

        Func<Task> act = () => CreateCatalog(indexUrl, handler).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("absolute HTTP(S) URL").And.NotContain("secret");
        handler.LastRequest.Should().BeNull();
    }

    [Fact]
    public async Task GetIndexAsync_HttpFailureReportsStatusAndRedactsQuery()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.NotFound) { ReasonPhrase = $"Not Found at {IndexUrl}?sig=secret" });

        Func<Task> act = () => CreateCatalog(IndexUrl + "?sig=secret", handler).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain($"'{IndexUrl}'").And.Contain($"HTTP 404 (Not Found at {IndexUrl})");
        error.ToString().Should().NotContain("secret");
        handler.LastRequest!.RequestUri!.Query.Should().Be("?sig=secret");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetIndexAsync_NetworkFailureIsWrappedWithoutReusingStaleCache(bool hasStaleCache)
    {
        var failure = new HttpRequestException("Connection refused.");
        var handler = new StubHttpMessageHandler((_, _) => throw failure);

        var cache = new MemoryTemplateSearchCache { Entry = hasStaleCache ? CacheEntry() : null };

        Func<Task> act = () => CreateCatalog(IndexUrl, handler, cache: cache).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("Could not download").And.Contain(IndexUrl);
        error.InnerException.Should().BeSameAs(failure);
        cache.WriteCount.Should().Be(0);
    }

    [Fact]
    public async Task GetIndexAsync_NestedNetworkFailureDiagnosticsAreRedacted()
    {
        var failure = new HttpRequestException(
            "Redirect failed.", new IOException($"Could not connect to https://user:pass@mirror.test/index.json?sig=secret and {IndexUrl}?sig=secret."));
        var handler = new StubHttpMessageHandler((_, _) => throw failure);

        Func<Task> act = () => CreateCatalog(IndexUrl + "?sig=secret", handler).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        string details = (await act.Should().ThrowAsync<TemplateSearchException>()).Which.ToString();
        details.Should().Contain("https://mirror.test/index.json").And.Contain("Redirect failed.")
            .And.NotContain("secret").And.NotContain("pass@");
    }

    [Fact]
    public async Task GetIndexAsync_UnparseableCredentialUrlIsRedacted()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("Could not reach http://user:pass@127.0.0.1:bad/path."));

        Func<Task> act = () => CreateCatalog(IndexUrl, handler).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        string details = (await act.Should().ThrowAsync<TemplateSearchException>()).Which.ToString();
        details.Should().Contain("[unparseable URL]").And.NotContain("user").And.NotContain("pass");
    }

    [Fact]
    public async Task GetIndexAsync_TimeoutIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new TaskCanceledException("Timed out.", new TimeoutException($"No response from {IndexUrl}?sig=secret.")));

        Func<Task> act = () => CreateCatalog(IndexUrl + "?sig=secret", handler).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("Timed out");
        error.ToString().Should().Contain(IndexUrl).And.NotContain("secret");
    }

    [Fact]
    public async Task GetIndexAsync_StalledBodyAfterHeadersTimesOut()
    {
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) });

        Func<Task> act = () => CreateCatalog(IndexUrl, handler, TimeSpan.FromMilliseconds(200))
            .GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<TemplateSearchException>()).Which.Message.Should().Contain("Timed out");
    }

    [Fact]
    public async Task GetIndexAsync_DuplicatePropertyIndexIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) => Json("""{ "TemplatePackages": [], "templatepackages": [] }"""));

        Func<Task> act = () => CreateCatalog(IndexUrl, handler).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("is not supported").And.Contain("duplicate property");
        error.InnerException.Should().BeOfType<InvalidDataException>();
    }

    [Fact]
    public async Task GetIndexAsync_IndexWithoutTemplatePackagesIsWrapped()
    {
        var handler = new StubHttpMessageHandler((_, _) => Json("""{ "Packages": [] }"""));

        Func<Task> act = () => CreateCatalog(IndexUrl, handler).GetIndexAsync(forceRefresh: false, TestContext.Current.CancellationToken);

        var error = (await act.Should().ThrowAsync<TemplateSearchException>()).Which;
        error.Message.Should().Contain("is not supported").And.Contain("TemplatePackages");
        error.InnerException.Should().BeOfType<InvalidDataException>();
    }

    [Fact]
    public async Task GetIndexAsync_CancellationPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            cancellation.Cancel();
            throw new TaskCanceledException();
        });

        Func<Task> act = () => CreateCatalog(IndexUrl, handler).GetIndexAsync(forceRefresh: false, cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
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

    private TemplateSearchCatalog CreateCatalog(
        string? indexUrl, HttpMessageHandler handler, TimeSpan? timeout = null, ITemplateSearchCache? cache = null)
    {
        var client = new HttpClient(handler, disposeHandler: false);
        _clients.Add(client);
        if (timeout is { } value)
        {
            client.Timeout = value;
        }

        cache ??= new MemoryTemplateSearchCache();
        return new TemplateSearchCatalog(
            client, Options.Create(new TemplateSearchOptions { IndexUrl = indexUrl }), cache, NullLogger<TemplateSearchCatalog>.Instance);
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
