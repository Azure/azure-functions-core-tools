// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Azure.Functions.Cli.Templates.Packages.UrlRedaction;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Searches individual templates in the configured template search index, independently of NuGet package acquisition.
/// </summary>
internal class TemplateSearch(IHttpClientFactory httpClientFactory, IOptions<TemplateSearchOptions> options, ILogger<TemplateSearch> logger)
{
    internal const string HttpClientName = "FuncTemplateSearch";

    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
    private readonly TemplateSearchOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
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
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Uri indexUri = GetIndexUri();
        string displayUrl = indexUri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        TemplateSearchIndex index = await DownloadAsync(indexUri, displayUrl, cancellationToken);
        if (index.SkippedEntryCount > 0)
        {
            _logger.LogDebug("Skipped {Count} malformed entries in template search index {IndexUrl}", index.SkippedEntryCount, displayUrl);
        }

        return index.Search(name);
    }

    private Uri GetIndexUri()
    {
        const string variable = TemplateSearchOptionsSetup.IndexUrlEnvironmentVariable;
        if (string.IsNullOrWhiteSpace(_options.IndexUrl))
        {
            throw new TemplateSearchException(
                $"Template search is not configured. Set {variable} to the URL of a template search index, " +
                "or install a known package with 'func templates install <package-id>'.");
        }

        // The configured value is not echoed because it may contain credentials.
        if (!Uri.TryCreate(_options.IndexUrl.Trim(), UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new TemplateSearchException($"{variable} must be an absolute HTTP(S) URL without user information or a fragment.");
        }

        return uri;
    }

    private async Task<TemplateSearchIndex> DownloadAsync(Uri indexUri, string displayUrl, CancellationToken cancellationToken)
    {
        HttpClient client = _httpClientFactory.CreateClient(HttpClientName);
        try
        {
            // Buffer the body so HttpClient.Timeout also covers a server that stalls after sending headers.
            using HttpResponseMessage response = await client.GetAsync(indexUri, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new TemplateSearchException(
                    $"Could not download the template search index from '{displayUrl}': HTTP {(int)response.StatusCode} ({RedactUrls(response.ReasonPhrase ?? string.Empty)}). " +
                    "Check the index URL and retry.");
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await TemplateSearchIndex.ReadAsync(stream, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new TemplateSearchException(
                $"Could not download the template search index from '{displayUrl}'. Check your connection and retry.", RedactException(ex));
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TemplateSearchException($"Timed out downloading the template search index from '{displayUrl}'. Retry later.", RedactException(ex));
        }
        catch (InvalidDataException ex)
        {
            throw new TemplateSearchException($"The template search index at '{displayUrl}' is not supported: {RedactUrls(ex.Message)}", RedactException(ex));
        }
    }
}
