// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Microsoft.Extensions.Logging;

namespace Azure.Functions.Cli.Templates.Packages;

internal interface ITemplateSearchCache
{
    public Task<TemplateSearchCacheEntry?> ReadAsync(Uri indexUri, CancellationToken cancellationToken);

    public Task WriteAsync(Uri indexUri, TemplateSearchCacheEntry entry, CancellationToken cancellationToken);

    public Task InvalidateAsync(Uri indexUri, CancellationToken cancellationToken);
}

internal sealed record TemplateSearchCacheEntry(string ResourceKey, string? ETag, DateTimeOffset? LastModified, byte[] Content)
{
    public bool IsFresh { get; init; }

    public TimeSpan FreshnessLifetime { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>
/// Stores validated index responses under a URL-derived key and reuses them for conditional requests.
/// </summary>
internal sealed class TemplateSearchCache(
    IFileSystem fileSystem,
    CliConfigurationPathsOptions configurationPaths,
    TimeProvider timeProvider,
    ILogger<TemplateSearchCache> logger) : ITemplateSearchCache
{
    private const int CacheVersion = 3;
    private const string CacheDirectoryName = "template-search";

    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly CliConfigurationPathsOptions _configurationPaths = configurationPaths ?? throw new ArgumentNullException(nameof(configurationPaths));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly ILogger<TemplateSearchCache> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public async Task<TemplateSearchCacheEntry?> ReadAsync(Uri indexUri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(indexUri);
        cancellationToken.ThrowIfCancellationRequested();
        string key = GetUriKey(indexUri);

        try
        {
            CacheMetadata? metadata = await ReadMetadataAsync(key, cancellationToken);
            if (metadata is null
                || metadata.ContentHash is not { } contentHash
                || metadata.ResourceKey is not { } resourceKey
                || !IsValidMetadata(metadata))
            {
                return null;
            }

            using Stream? stream = _fileSystem.OpenReadIfExists(GetContentPath(key, contentHash));
            if (stream is null)
            {
                _logger.LogDebug("Template search cache content is missing.");
                return null;
            }

            using MemoryStream buffer = new();
            await stream.CopyToAsync(buffer, cancellationToken);
            byte[] content = buffer.ToArray();
            if (!string.Equals(GetContentHash(content), contentHash, StringComparison.Ordinal))
            {
                _logger.LogDebug("Template search cache content is corrupt.");
                return null;
            }

            TimeSpan age = _timeProvider.GetUtcNow() - metadata.ValidatedAt;
            return new TemplateSearchCacheEntry(resourceKey, metadata.ETag, metadata.LastModified, content)
            {
                IsFresh = age >= TimeSpan.Zero && age < metadata.FreshnessLifetime,
                FreshnessLifetime = metadata.FreshnessLifetime,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogDebug(ex, "Unable to read template search cache.");
            return null;
        }
    }

    public async Task WriteAsync(Uri indexUri, TemplateSearchCacheEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(indexUri);
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();
        string key = GetUriKey(indexUri);
        CacheMetadata? previous = null;
        try
        {
            previous = await ReadMetadataAsync(key, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogDebug(ex, "Unable to read prior template search cache metadata.");
        }

        try
        {
            string contentHash = GetContentHash(entry.Content);
            string contentPath = GetContentPath(key, contentHash);
            if (previous?.ContentHash != contentHash || !_fileSystem.FileExists(contentPath))
            {
                using TempDirectory staging = _fileSystem.CreateTempDirectory(CacheDirectoryPath);
                string stagedPath = Path.Combine(staging.Path, "index.json");
                using MemoryStream content = new(entry.Content, writable: false);
                await _fileSystem.SaveStreamToFileAsync(stagedPath, content, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _fileSystem.MoveFile(stagedPath, contentPath, overwrite: true);
            }

            CacheMetadata metadata = new(
                CacheVersion, contentHash, entry.ResourceKey, entry.ETag, entry.LastModified,
                _timeProvider.GetUtcNow(), entry.FreshnessLifetime);
            await _fileSystem.WriteAllTextAsync(GetMetadataPath(key), JsonSerializer.Serialize(metadata), cancellationToken);

            if (previous is { ContentHash: not null } && IsValidHash(previous.ContentHash) && previous.ContentHash != contentHash)
            {
                await _fileSystem.DeleteFileIfExistsAsync(GetContentPath(key, previous.ContentHash));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogDebug(ex, "Unable to write template search cache.");
        }
    }

    public async Task InvalidateAsync(Uri indexUri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(indexUri);
        cancellationToken.ThrowIfCancellationRequested();
        string key = GetUriKey(indexUri);

        try
        {
            CacheMetadata? metadata = null;
            try
            {
                metadata = await ReadMetadataAsync(key, cancellationToken);
            }
            catch (JsonException ex)
            {
                _logger.LogDebug(ex, "Template search cache metadata is invalid.");
            }

            await _fileSystem.DeleteFileIfExistsAsync(GetMetadataPath(key));
            if (metadata is { ContentHash: not null } && IsValidHash(metadata.ContentHash))
            {
                await _fileSystem.DeleteFileIfExistsAsync(GetContentPath(key, metadata.ContentHash));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogDebug(ex, "Unable to invalidate template search cache.");
        }
    }

    private async Task<CacheMetadata?> ReadMetadataAsync(string key, CancellationToken cancellationToken)
    {
        string? json = await _fileSystem.ReadAllTextIfExistsAsync(GetMetadataPath(key), cancellationToken);
        return json is null ? null : JsonSerializer.Deserialize<CacheMetadata>(json);
    }

    internal static string GetUriKey(Uri indexUri) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(indexUri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped))));

    private string CacheDirectoryPath => Path.Combine(_configurationPaths.Home, CacheDirectoryName);

    private string GetMetadataPath(string key) => Path.Combine(CacheDirectoryPath, $"{key}.metadata.json");

    private string GetContentPath(string key, string contentHash) => Path.Combine(CacheDirectoryPath, $"{key}.{contentHash}.json");

    private static string GetContentHash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static bool IsValidMetadata(CacheMetadata metadata)
        => metadata.Version == CacheVersion
            && IsValidHash(metadata.ContentHash)
            && IsValidHash(metadata.ResourceKey)
            && metadata.FreshnessLifetime >= TimeSpan.Zero
            && metadata.FreshnessLifetime <= TimeSpan.FromHours(1)
            && (metadata.ETag is null || EntityTagHeaderValue.TryParse(metadata.ETag, out _));

    private static bool IsValidHash(string? hash)
        => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    private sealed record CacheMetadata(
        int Version, string? ContentHash, string? ResourceKey, string? ETag, DateTimeOffset? LastModified,
        DateTimeOffset ValidatedAt, TimeSpan FreshnessLifetime);
}
