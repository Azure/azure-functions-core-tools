// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Templates.Packages;

public sealed class TemplateSearchCacheTests
{
    [Fact]
    public async Task ReadAsync_RestoresEntryAcrossInstancesWithoutPersistingUrlCredentials()
    {
        using TempDirectory home = new PhysicalFileSystem().CreateTempDirectory();
        var paths = new CliConfigurationPathsOptions(home.Path);
        Uri indexUri = new("https://cdn.test/index.json?sig=secret");
        var resource = new Uri("https://cdn.test/redirected.json?sig=redirect-secret");
        var expected = new TemplateSearchCacheEntry(
            FileTemplateSearchCache.GetUriKey(resource), "\"v1\"", DateTimeOffset.Parse("2026-12-01T10:00:00Z"), """{"TemplatePackages":[]}"""u8.ToArray());
        var fileSystem = new PhysicalFileSystem();
        var writer = new FileTemplateSearchCache(fileSystem, paths, TimeProvider.System, NullLogger<FileTemplateSearchCache>.Instance);
        var reader = new FileTemplateSearchCache(fileSystem, paths, TimeProvider.System, NullLogger<FileTemplateSearchCache>.Instance);

        await writer.WriteAsync(indexUri, expected, TestContext.Current.CancellationToken);

        (await reader.ReadAsync(indexUri, TestContext.Current.CancellationToken)).Should().BeEquivalentTo(expected with { IsFresh = true });
        IReadOnlyList<string> files = fileSystem.GetFiles(home.Path);
        files.Should().NotBeEmpty();
        string metadata = await fileSystem.ReadAllTextIfExistsAsync(
            files.Single(path => path.EndsWith(".metadata.json", StringComparison.Ordinal)),
            TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("Cache metadata was not written.");
        metadata.Should().NotContain("\"Version\"");
        foreach (string file in files)
        {
            (await fileSystem.ReadAllTextIfExistsAsync(file, TestContext.Current.CancellationToken)).Should().NotContain("secret");
        }

        (await reader.ReadAsync(new Uri("https://cdn.test/index.json?sig=other"), TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task ReadAsync_RejectsCorruptCachedContent()
    {
        using TempDirectory home = new PhysicalFileSystem().CreateTempDirectory();
        var paths = new CliConfigurationPathsOptions(home.Path);
        var fileSystem = new PhysicalFileSystem();
        Uri indexUri = new("https://cdn.test/index.json");
        var cache = new FileTemplateSearchCache(fileSystem, paths, TimeProvider.System, NullLogger<FileTemplateSearchCache>.Instance);

        await cache.WriteAsync(indexUri, Entry(indexUri), TestContext.Current.CancellationToken);
        string contentFile = fileSystem.GetFiles(home.Path).Single(path => !path.EndsWith(".metadata.json", StringComparison.Ordinal));
        await fileSystem.WriteAllTextAsync(contentFile, "corrupt", TestContext.Current.CancellationToken);

        (await cache.ReadAsync(indexUri, TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task WriteAsync_ResponseWithoutValidatorsCanBeReusedWithinFreshnessWindow()
    {
        using TempDirectory home = new PhysicalFileSystem().CreateTempDirectory();
        var paths = new CliConfigurationPathsOptions(home.Path);
        var cache = new FileTemplateSearchCache(new PhysicalFileSystem(), paths, TimeProvider.System, NullLogger<FileTemplateSearchCache>.Instance);
        Uri indexUri = new("https://cdn.test/index.json");

        var entry = Entry(indexUri);
        await cache.WriteAsync(indexUri, entry, TestContext.Current.CancellationToken);
        await cache.WriteAsync(indexUri, entry with { ETag = null }, TestContext.Current.CancellationToken);

        (await cache.ReadAsync(indexUri, TestContext.Current.CancellationToken)).Should().BeEquivalentTo(entry with { ETag = null, IsFresh = true });
    }

    [Theory]
    [InlineData(59, true)]
    [InlineData(60, false)]
    [InlineData(61, false)]
    [InlineData(-1, false)]
    public async Task ReadAsync_UsesOneHourFreshnessWindow(int ageMinutes, bool expectedFresh)
    {
        using TempDirectory home = new PhysicalFileSystem().CreateTempDirectory();
        var clock = Substitute.For<TimeProvider>();
        var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z");
        clock.GetUtcNow().Returns(start);
        var cache = new FileTemplateSearchCache(
            new PhysicalFileSystem(), new CliConfigurationPathsOptions(home.Path), clock, NullLogger<FileTemplateSearchCache>.Instance);
        var uri = new Uri("https://cdn.test/index.json");
        await cache.WriteAsync(uri, Entry(uri), TestContext.Current.CancellationToken);

        clock.GetUtcNow().Returns(start.AddMinutes(ageMinutes));
        var entry = await cache.ReadAsync(uri, TestContext.Current.CancellationToken);

        entry.Should().NotBeNull();
        entry!.IsFresh.Should().Be(expectedFresh);
    }

    [Fact]
    public async Task WriteAsync_RevalidationRestartsFreshnessWindow()
    {
        using TempDirectory home = new PhysicalFileSystem().CreateTempDirectory();
        var clock = Substitute.For<TimeProvider>();
        var start = DateTimeOffset.Parse("2026-12-08T10:00:00Z");
        clock.GetUtcNow().Returns(start);
        var cache = new FileTemplateSearchCache(
            new PhysicalFileSystem(), new CliConfigurationPathsOptions(home.Path), clock, NullLogger<FileTemplateSearchCache>.Instance);
        var uri = new Uri("https://cdn.test/index.json");
        await cache.WriteAsync(uri, Entry(uri), TestContext.Current.CancellationToken);
        clock.GetUtcNow().Returns(start.AddHours(2));
        var stale = await cache.ReadAsync(uri, TestContext.Current.CancellationToken);

        await cache.WriteAsync(uri, stale!, TestContext.Current.CancellationToken);
        clock.GetUtcNow().Returns(start.AddHours(2).AddMinutes(59));

        (await cache.ReadAsync(uri, TestContext.Current.CancellationToken))!.IsFresh.Should().BeTrue();
    }

    private static TemplateSearchCacheEntry Entry(Uri indexUri) =>
        new(FileTemplateSearchCache.GetUriKey(indexUri), "\"v1\"", null, """{"TemplatePackages":[]}"""u8.ToArray());
}
