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

internal sealed record TemplateSearchCacheEntry(string? ETag, DateTimeOffset? LastModified, string Content);

/// <summary>
/// Stores validated index responses under a URL-derived key and reuses them for conditional requests.
/// </summary>
internal sealed class TemplateSearchCache(
    IFileSystem fileSystem,
    CliConfigurationPathsOptions configurationPaths,
    ILogger<TemplateSearchCache> logger) : ITemplateSearchCache
{
    private const int CacheVersion = 1;
    private const string CacheDirectoryName = "template-search";

    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly CliConfigurationPathsOptions _configurationPaths = configurationPaths ?? throw new ArgumentNullException(nameof(configurationPaths));
    private readonly ILogger<TemplateSearchCache> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    public async Task<TemplateSearchCacheEntry?> ReadAsync(Uri indexUri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(indexUri);
        cancellationToken.ThrowIfCancellationRequested();
        string key = GetKey(indexUri);

        try
        {
            CacheMetadata? metadata = await ReadMetadataAsync(key, cancellationToken);
            if (metadata is null || !IsValidMetadata(metadata) || metadata.ContentHash is not { } contentHash)
            {
                return null;
            }

            string? content = await _fileSystem.ReadAllTextIfExistsAsync(GetContentPath(key, contentHash), cancellationToken);
            if (content is null || !string.Equals(GetContentHash(content), contentHash, StringComparison.Ordinal))
            {
                _logger.LogDebug("Template search cache content is missing or corrupt.");
                return null;
            }

            return new TemplateSearchCacheEntry(metadata.ETag, metadata.LastModified, content);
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
        if (entry.ETag is null && entry.LastModified is null)
        {
            await InvalidateAsync(indexUri, cancellationToken);
            return;
        }

        string key = GetKey(indexUri);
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
            await _fileSystem.WriteAllTextAsync(contentPath, entry.Content, cancellationToken);
            CacheMetadata metadata = new(CacheVersion, contentHash, entry.ETag, entry.LastModified);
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
        string key = GetKey(indexUri);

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

    private string GetMetadataPath(string key) =>
        Path.Combine(_configurationPaths.Home, CacheDirectoryName, $"{key}.metadata.json");

    private string GetContentPath(string key, string contentHash) =>
        Path.Combine(_configurationPaths.Home, CacheDirectoryName, $"{key}.{contentHash}.json");

    private static string GetKey(Uri indexUri) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(indexUri.AbsoluteUri)));

    private static string GetContentHash(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static bool IsValidMetadata(CacheMetadata metadata)
        => metadata.Version == CacheVersion
            && IsValidHash(metadata.ContentHash)
            && (metadata.ETag is null || EntityTagHeaderValue.TryParse(metadata.ETag, out _));

    private static bool IsValidHash(string? hash)
        => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    private sealed record CacheMetadata(int Version, string? ContentHash, string? ETag, DateTimeOffset? LastModified);
}
