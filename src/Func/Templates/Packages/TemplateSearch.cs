// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Azure.Functions.Cli.Templates.Packages.UrlRedaction;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Searches individual templates in the configured template search index, independently of NuGet package acquisition.
/// </summary>
internal class TemplateSearch(
    IHttpClientFactory httpClientFactory,
    IOptions<TemplateSearchOptions> options,
    ITemplateSearchCache cache,
    ILogger<TemplateSearch> logger)
{
    internal const string HttpClientName = "FuncTemplateSearch";

    private const int MaxRedirects = 50;

    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
    private readonly TemplateSearchOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    private readonly ITemplateSearchCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    private readonly ILogger<TemplateSearch> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>
    /// Downloads the index and returns templates whose name or short name contains the supplied name, ignoring case.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    /// <exception cref="TemplateSearchException">
    /// The index URL is not configured or invalid, or the index cannot be downloaded or is not a supported format.
    /// </exception>
    public virtual async Task<IReadOnlyList<TemplateSearchResult>> SearchAsync(string name, CancellationToken cancellationToken)
        => await SearchAsync(name, forceRefresh: false, cancellationToken);

    /// <summary>
    /// Searches the index, optionally bypassing cached content and validators to download a fresh copy.
    /// </summary>
    public virtual async Task<IReadOnlyList<TemplateSearchResult>> SearchAsync(string name, bool forceRefresh, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Uri indexUri = GetIndexUri();
        string displayUrl = indexUri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        return await DownloadAsync(indexUri, displayUrl, name, forceRefresh, cancellationToken);
    }

    private async Task<IReadOnlyList<TemplateSearchResult>> DownloadAsync(
        Uri indexUri, string displayUrl, string name, bool forceRefresh, CancellationToken cancellationToken)
    {
        try
        {
            TemplateSearchCacheEntry? cached = forceRefresh ? null : await _cache.ReadAsync(indexUri, cancellationToken);
            if (cached?.IsFresh is true)
            {
                try
                {
                    return await ParseMatchingAsync(cached.Content, name, cancellationToken);
                }
                catch (InvalidDataException)
                {
                    await _cache.InvalidateAsync(indexUri, cancellationToken);
                    cached = null;
                    _logger.LogDebug("The fresh template search cache is invalid; downloading a new index.");
                }
            }

            using HttpClient client = _httpClientFactory.CreateClient(HttpClientName);
            (HttpResponseMessage response, string resourceKey, bool sentValidators) =
                await SendAsync(client, indexUri, cached, forceRefresh, cancellationToken);
            using HttpResponseMessage responseLifetime = response;
            if (response.StatusCode != HttpStatusCode.NotModified)
            {
                return await ReadResponseAsync(response, indexUri, resourceKey, displayUrl, name, cancellationToken);
            }

            if (sentValidators && cached is not null)
            {
                bool noStore = response.Headers.CacheControl?.NoStore is true;
                if (noStore)
                {
                    await _cache.InvalidateAsync(indexUri, cancellationToken);
                }

                try
                {
                    IReadOnlyList<TemplateSearchResult> matches = await ParseMatchingAsync(cached.Content, name, cancellationToken);
                    if (!noStore)
                    {
                        await _cache.WriteAsync(indexUri, cached with
                        {
                            ETag = response.Headers.ETag?.ToString() ?? cached.ETag,
                            LastModified = response.Content.Headers.LastModified ?? cached.LastModified,
                            FreshnessLifetime = GetFreshnessLifetime(response, cached.FreshnessLifetime),
                        }, cancellationToken);
                    }

                    return matches;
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

            (HttpResponseMessage retry, string retryResourceKey, _) = await SendAsync(client, indexUri, cached: null, forceRefresh: true, cancellationToken);
            using HttpResponseMessage retryLifetime = retry;
            return await ReadResponseAsync(retry, indexUri, retryResourceKey, displayUrl, name, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new TemplateSearchException(
                $"Could not download the template search index from '{displayUrl}'. Check your connection and retry.", RedactException(ex));
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TemplateSearchException($"Timed out downloading the template search index from '{displayUrl}'. Retry later.", RedactException(ex));
        }
        catch (InvalidDataException ex)
        {
            throw new TemplateSearchException($"The template search index at '{displayUrl}' is not supported: {RedactUrls(ex.Message)}", RedactException(ex));
        }
    }

    private Uri GetIndexUri()
    {
        const string indexUrlEnvironmentVariable = TemplateSearchOptionsSetup.IndexUrlEnvironmentVariable;
        if (string.IsNullOrWhiteSpace(_options.IndexUrl))
        {
            throw new TemplateSearchException(
                $"Template search is not configured. Set {indexUrlEnvironmentVariable} to the URL of a template search index, " +
                "or install a known package with 'func templates install <package-id>'.");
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

    private static async Task<(HttpResponseMessage Response, string ResourceKey, bool SentValidators)> SendAsync(
        HttpClient client, Uri indexUri, TemplateSearchCacheEntry? cached, bool forceRefresh, CancellationToken cancellationToken)
    {
        // Use one timeout for all redirect hops and the final body download.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(client.Timeout);
        Uri target = indexUri;
        for (int redirects = 0; ; redirects++)
        {
            using HttpRequestMessage request = new(HttpMethod.Get, target);
            if (forceRefresh)
            {
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            }

            string resourceKey = FileTemplateSearchCache.GetUriKey(target);
            if (cached?.ResourceKey == resourceKey)
            {
                if (cached.ETag is { } etag)
                {
                    request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(etag));
                }

                request.Headers.IfModifiedSince = cached.LastModified;
            }

            HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (redirects < MaxRedirects && GetRedirectTarget(response, target) is { } next)
            {
                response.Dispose();
                target = next;
                continue;
            }

            bool owned = true;
            try
            {
                if (response.IsSuccessStatusCode)
                {
                    await response.Content.LoadIntoBufferAsync(client.MaxResponseContentBufferSize, timeout.Token);
                }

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
    }

    private static Uri? GetRedirectTarget(HttpResponseMessage response, Uri current)
    {
        if (response.StatusCode is not (HttpStatusCode.MultipleChoices or HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            || response.Headers.Location is not { } location
            || !Uri.TryCreate(current, location, out Uri? target)
            || (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps)
            || (current.Scheme == Uri.UriSchemeHttps && target.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(target.UserInfo))
        {
            return null;
        }

        return target;
    }

    private async Task<IReadOnlyList<TemplateSearchResult>> ReadResponseAsync(
        HttpResponseMessage response, Uri indexUri, string resourceKey, string displayUrl, string name, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new TemplateSearchException(
                $"Could not download the template search index from '{displayUrl}': HTTP {(int)response.StatusCode} ({RedactUrls(response.ReasonPhrase ?? string.Empty)}). " +
                "Check the index URL and retry.");
        }

        await _cache.InvalidateAsync(indexUri, cancellationToken);
        byte[] content = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        IReadOnlyList<TemplateSearchResult> results = await ParseMatchingAsync(content, name, cancellationToken);
        if (response.Headers.CacheControl?.NoStore is not true)
        {
            TemplateSearchCacheEntry entry = new(resourceKey, response.Headers.ETag?.ToString(), response.Content.Headers.LastModified, content)
            {
                FreshnessLifetime = GetFreshnessLifetime(response, TimeSpan.FromHours(1)),
            };
            await _cache.WriteAsync(indexUri, entry, cancellationToken);
        }

        return results;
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

    private async Task<IReadOnlyList<TemplateSearchResult>> ParseMatchingAsync(
        byte[] content, string name, CancellationToken cancellationToken)
    {
        using MemoryStream stream = new(content, writable: false);
        TemplateSearchIndex index = await TemplateSearchIndex.ReadMatchingAsync(stream, name, cancellationToken);
        if (index.SkippedEntryCount > 0)
        {
            _logger.LogDebug("Skipped {Count} malformed entries in template search index", index.SkippedEntryCount);
        }

        return index.Search(name);
    }
}
