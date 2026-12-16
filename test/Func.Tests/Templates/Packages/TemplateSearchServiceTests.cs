// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Templates.Packages;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplateSearchServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchAsync_QueriesCatalogAndForwardsRefreshAndCancellation(bool forceRefresh)
    {
        var catalog = Substitute.For<ITemplateSearchCatalog>();
        var index = new TemplateSearchIndex(
        [
            new("Example.Templates", "1.0", "Timer", "Timer trigger", ["timer"], null, null, []),
            new("Example.Templates", "1.0", "Http", "HTTP trigger", ["http"], null, null, []),
        ]);
        using var cancellation = new CancellationTokenSource();
        catalog.GetIndexAsync(forceRefresh, cancellation.Token).Returns(index);
        var search = new TemplateSearch(catalog);

        var results = await search.SearchAsync("timer", forceRefresh, cancellation.Token);

        results.Should().ContainSingle().Which.Identity.Should().Be("Timer");
        await catalog.Received(1).GetIndexAsync(forceRefresh, cancellation.Token);
        index.Templates.Should().HaveCount(2);
    }

    [Fact]
    public async Task SearchAsync_DefaultDoesNotForceRefresh()
    {
        var catalog = Substitute.For<ITemplateSearchCatalog>();
        catalog.GetIndexAsync(false, TestContext.Current.CancellationToken).Returns(new TemplateSearchIndex([]));

        await new TemplateSearch(catalog).SearchAsync("timer", TestContext.Current.CancellationToken);

        await catalog.Received(1).GetIndexAsync(false, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task SearchAsync_InvalidQueryDoesNotAcquireIndex(string? name)
    {
        var catalog = Substitute.For<ITemplateSearchCatalog>();
        var search = new TemplateSearch(catalog);

        Func<Task> act = () => search.SearchAsync(name!, TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("name");
        catalog.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_AlreadyCanceledDoesNotAcquireIndex()
    {
        var catalog = Substitute.For<ITemplateSearchCatalog>();
        var search = new TemplateSearch(catalog);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Func<Task> act = () => search.SearchAsync("timer", cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        catalog.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task SearchAsync_CatalogFailurePropagates()
    {
        var catalog = Substitute.For<ITemplateSearchCatalog>();
        var failure = new TemplateSearchException("Index unavailable.");
        catalog.GetIndexAsync(false, TestContext.Current.CancellationToken).ThrowsAsync(failure);

        Func<Task> act = () => new TemplateSearch(catalog).SearchAsync("timer", TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<TemplateSearchException>()).Which.Should().BeSameAs(failure);
    }

    [Fact]
    public void Constructor_NullCatalogIsRejected()
    {
        Action act = () => _ = new TemplateSearch(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("catalog");
    }
}
