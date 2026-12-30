// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using Azure.Functions.Cli.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Azure.Functions.Cli.Console;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Acquires the configured template search index, independently of package acquisition and query matching.
/// </summary>
internal sealed class TemplateSearchCatalog(
    [FromKeyedServices(TemplateSearchCatalog.HttpClientName)] HttpClient httpClient,
    IOptions<TemplateSearchOptions> options,
    ITemplateSearchCache cache,
    ILogger<TemplateSearchCatalog> logger) : ITemplateSearchCatalog
{
    internal const string HttpClientName = "FuncTemplateSearch";

    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly TemplateSearchOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    private readonly ITemplateSearchCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    private readonly ILogger<TemplateSearchCatalog> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>
    /// Gets the complete index, optionally bypassing cached content and validators.
    /// </summary>
    /// <exception cref="TemplateSearchException">
    /// The index URL is not configured or invalid, or the index cannot be downloaded or is not a supported format.
    /// </exception>
    public async Task<TemplateSearchIndex> GetIndexAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Uri indexUri = GetIndexUri();
        string displayUrl = indexUri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        return await DownloadAsync(indexUri, displayUrl, forceRefresh, cancellationToken);
    }

    private async Task<TemplateSearchIndex> DownloadAsync(
        Uri indexUri, string displayUrl, bool forceRefresh, CancellationToken cancellationToken)
    {
        try
        {
            TemplateSearchCacheEntry? cached = forceRefresh ? null : await _cache.ReadAsync(indexUri, cancellationToken);
            if (cached?.IsFresh is true)
            {
                try
                {
                    return await ReadIndexAsync(cached.Content, cancellationToken);
                }
                catch (InvalidDataException)
                {
                    await _cache.InvalidateAsync(indexUri, cancellationToken);
                    cached = null;
                    _logger.LogDebug("The fresh template search cache is invalid; downloading a new index.");
                }
            }

            (HttpResponseMessage response, string resourceKey, bool sentValidators) =
                await SendAsync(indexUri, cached, forceRefresh, cancellationToken);
            using HttpResponseMessage responseLifetime = response;
            if (response.StatusCode != HttpStatusCode.NotModified)
            {
                return await ReadResponseAsync(response, indexUri, resourceKey, displayUrl, cancellationToken);
            }

            if (sentValidators && cached is not null && cached.ResourceKey != resourceKey)
            {
                // Redirects keep conditional headers, so a 304 from a different final URL doesn't validate the cached body.
                _logger.LogDebug("The template search index redirect target changed; retrying without validators.");
            }
            else if (sentValidators && cached is not null)
            {
                bool noStore = response.Headers.CacheControl?.NoStore is true;
                if (noStore)
                {
                    await _cache.InvalidateAsync(indexUri, cancellationToken);
                }

                try
                {
                    TemplateSearchIndex index = await ReadIndexAsync(cached.Content, cancellationToken);
                    if (!noStore)
                    {
                        await _cache.WriteAsync(indexUri, cached with
                        {
                            ETag = response.Headers.ETag?.ToString() ?? cached.ETag,
                            LastModified = response.Content.Headers.LastModified ?? cached.LastModified,
                            FreshnessLifetime = GetFreshnessLifetime(response, cached.FreshnessLifetime),
                        }, cancellationToken);
                    }

                    return index;
                }
                catch (InvalidDataException)
                {
                    if (!noStore)
                    {
                        await _cache.InvalidateAsync(indexUri, cancellationToken);
                    }

                    _logger.LogDebug("The cached template search index is invalid; retrying without validators.");
                }
            }

            (HttpResponseMessage retry, string retryResourceKey, _) = await SendAsync(indexUri, cached: null, forceRefresh: true, cancellationToken);
            using HttpResponseMessage retryLifetime = retry;
            return await ReadResponseAsync(retry, indexUri, retryResourceKey, displayUrl, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new TemplateSearchException(
                $"Could not download the template search index from '{displayUrl}'. Check your connection and retry.", DiagnosticUrlRedactor.RedactException(ex));
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TemplateSearchException($"Timed out downloading the template search index from '{displayUrl}'. Retry later.", DiagnosticUrlRedactor.RedactException(ex));
        }
        catch (InvalidDataException ex)
        {
            throw new TemplateSearchException($"The template search index at '{displayUrl}' is not supported: {DiagnosticUrlRedactor.RedactText(ex.Message)}", DiagnosticUrlRedactor.RedactException(ex));
        }
    }

    private Uri GetIndexUri()
    {
        const string indexUrlEnvironmentVariable = TemplateSearchOptionsSetup.IndexUrlEnvironmentVariable;
        if (string.IsNullOrWhiteSpace(_options.IndexUrl))
        {
            throw new TemplateSearchException(
                $"Template search is not configured. Set {indexUrlEnvironmentVariable} to the URL of a template search index, " +
                $"or install a known package with '{Constants.CliName} new install <package-id>'.");
        }

        // The configured value is not echoed because it may contain credentials.
        if (!Uri.TryCreate(_options.IndexUrl.Trim(), UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new TemplateSearchException($"{indexUrlEnvironmentVariable} must be an absolute HTTP(S) URL without user information or a fragment.");
        }

        return uri;
    }

    private async Task<(HttpResponseMessage Response, string ResourceKey, bool SentValidators)> SendAsync(
        Uri indexUri, TemplateSearchCacheEntry? cached, bool forceRefresh, CancellationToken cancellationToken)
    {
        // Use one timeout for the request, any redirects, and the final body download.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_httpClient.Timeout);
        using HttpRequestMessage request = new(HttpMethod.Get, indexUri);
        if (forceRefresh)
        {
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        }

        if (cached is not null)
        {
            if (cached.ETag is { } etag)
            {
                request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(etag));
            }

            request.Headers.IfModifiedSince = cached.LastModified;
        }

        HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        bool owned = true;
        try
        {
            if (response.IsSuccessStatusCode)
            {
                await response.Content.LoadIntoBufferAsync(_httpClient.MaxResponseContentBufferSize, timeout.Token);
            }

            // The redirect handler updates the request URI to the final hop.
            string resourceKey = FileTemplateSearchCache.GetUriKey(response.RequestMessage?.RequestUri ?? indexUri);
            bool sentValidators = request.Headers.IfNoneMatch.Count > 0 || request.Headers.IfModifiedSince.HasValue;
            owned = false;
            return (response, resourceKey, sentValidators);
        }
        finally
        {
            if (owned)
            {
                response.Dispose();
            }
        }
    }

    private async Task<TemplateSearchIndex> ReadResponseAsync(
        HttpResponseMessage response, Uri indexUri, string resourceKey, string displayUrl, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new TemplateSearchException(
                $"Could not download the template search index from '{displayUrl}': HTTP {(int)response.StatusCode} ({DiagnosticUrlRedactor.RedactText(response.ReasonPhrase ?? string.Empty)}). " +
                "Check the index URL and retry.");
        }

        await _cache.InvalidateAsync(indexUri, cancellationToken);
        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        TemplateSearchIndex index = await TemplateSearchIndex.ReadAsync(stream, cancellationToken);
        if (response.Headers.CacheControl?.NoStore is not true)
        {
            byte[] content = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            TemplateSearchCacheEntry entry = new(resourceKey, response.Headers.ETag?.ToString(), response.Content.Headers.LastModified, content)
            {
                FreshnessLifetime = GetFreshnessLifetime(response, TimeSpan.FromHours(1)),
            };
            await _cache.WriteAsync(indexUri, entry, cancellationToken);
        }

        return index;
    }

    private static TimeSpan GetFreshnessLifetime(HttpResponseMessage response, TimeSpan fallback)
    {
        CacheControlHeaderValue? control = response.Headers.CacheControl;
        if (control?.NoCache is true)
        {
            return TimeSpan.Zero;
        }

        TimeSpan lifetime = control?.MaxAge ?? fallback;
        lifetime -= response.Headers.Age ?? TimeSpan.Zero;
        return lifetime < TimeSpan.Zero ? TimeSpan.Zero : lifetime > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : lifetime;
    }

    private static async Task<TemplateSearchIndex> ReadIndexAsync(byte[] content, CancellationToken cancellationToken)
    {
        using MemoryStream stream = new(content, writable: false);
        return await TemplateSearchIndex.ReadAsync(stream, cancellationToken);
    }
}
