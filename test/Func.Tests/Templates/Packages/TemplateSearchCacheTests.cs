// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.Extensions.Logging.Abstractions;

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
            TemplateSearchCache.GetUriKey(resource), "\"v1\"", DateTimeOffset.Parse("2026-12-01T10:00:00Z"), """{"Version":"2.0"}"""u8.ToArray());
        var fileSystem = new PhysicalFileSystem();
        var writer = new TemplateSearchCache(fileSystem, paths, NullLogger<TemplateSearchCache>.Instance);
        var reader = new TemplateSearchCache(fileSystem, paths, NullLogger<TemplateSearchCache>.Instance);

        await writer.WriteAsync(indexUri, expected, TestContext.Current.CancellationToken);

        (await reader.ReadAsync(indexUri, TestContext.Current.CancellationToken)).Should().BeEquivalentTo(expected);
        IReadOnlyList<string> files = fileSystem.GetFiles(home.Path);
        files.Should().NotBeEmpty();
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
        var cache = new TemplateSearchCache(fileSystem, paths, NullLogger<TemplateSearchCache>.Instance);

        await cache.WriteAsync(indexUri, Entry(indexUri), TestContext.Current.CancellationToken);
        string contentFile = fileSystem.GetFiles(home.Path).Single(path => !path.EndsWith(".metadata.json", StringComparison.Ordinal));
        await fileSystem.WriteAllTextAsync(contentFile, "corrupt", TestContext.Current.CancellationToken);

        (await cache.ReadAsync(indexUri, TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task WriteAsync_ResponseWithoutValidatorsInvalidatesPriorEntry()
    {
        using TempDirectory home = new PhysicalFileSystem().CreateTempDirectory();
        var paths = new CliConfigurationPathsOptions(home.Path);
        var cache = new TemplateSearchCache(new PhysicalFileSystem(), paths, NullLogger<TemplateSearchCache>.Instance);
        Uri indexUri = new("https://cdn.test/index.json");

        var entry = Entry(indexUri);
        await cache.WriteAsync(indexUri, entry, TestContext.Current.CancellationToken);
        await cache.WriteAsync(indexUri, entry with { ETag = null }, TestContext.Current.CancellationToken);

        (await cache.ReadAsync(indexUri, TestContext.Current.CancellationToken)).Should().BeNull();
    }

    private static TemplateSearchCacheEntry Entry(Uri indexUri) =>
        new(TemplateSearchCache.GetUriKey(indexUri), "\"v1\"", null, """{"Version":"2.0"}"""u8.ToArray());
}
