// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using NuGet.Common;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using PackageSource = NuGet.Configuration.PackageSource;

namespace Azure.Functions.Cli.Workloads.Catalog;

/// <summary>
/// V3 NuGet feed client built on <c>NuGet.Protocol</c>. Drives search via
/// the source's <c>SearchQueryService</c> entry and version/download via
/// <see cref="FindPackageByIdResource"/>. Uses package manifests to verify
/// workload types when the search endpoint does not support filtering.
/// </summary>
internal class NuGetProtocolSourceClient(SourceRepository repository)
{
    // Limit unverified inventory to the size of one maximum-size nuget.org search page.
    private const int MaxClientFilteredHits = 1000;

    // Feeds without package-type filtering are limited to first-party workloads so discovery
    // doesn't read the manifest of every package on a large feed or upstream proxy.
    private const string ClientFilteredPackagePrefix = "Azure.Functions.Cli";

    private readonly SourceRepository _repository = repository ?? throw new ArgumentNullException(nameof(repository));

    public PackageSource Source => _repository.PackageSource;

    public async Task<IReadOnlyList<CatalogSearchResult>> SearchWorkloadAsync(CatalogSearchQuery query, bool allVersions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        ServiceIndexResourceV3? serviceIndex = await _repository.GetResourceAsync<ServiceIndexResourceV3>(cancellationToken);
        Uri? typedSearchUrl = serviceIndex?.GetServiceEntryUri("SearchQueryService/3.5.0");
        Uri? searchUrl = (typedSearchUrl ?? serviceIndex?.GetServiceEntryUri(
            "SearchQueryService", "SearchQueryService/3.0.0-rc", "SearchQueryService/3.0.0-beta"))
            ?? throw new InvalidOperationException(
                $"Source '{Source.Source}' does not advertise a SearchQueryService entry. Workload search requires a V3 NuGet feed.");

        bool useServerFilter = typedSearchUrl is not null;
        Uri? packageBaseUrl = useServerFilter ? null : serviceIndex?.GetServiceEntryUri("PackageBaseAddress/3.0.0");
        bool restrictToCliPrefix = !useServerFilter && string.IsNullOrWhiteSpace(query.Filter);
        CatalogSearchQuery page = restrictToCliPrefix ? query with { Filter = ClientFilteredPackagePrefix } : query;
        bool includePrerelease = query.IncludePrerelease == true;
        bool hasUnconfirmedHits = false;
        HashSet<string> visited = [with(StringComparer.OrdinalIgnoreCase)];
        List<CatalogSearchResult> rows = [];
        using SourceCacheContext cache = new();
        PackageMetadataResource? registration = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JObject? raw = await FetchSearchResponseAsync(BuildV3SearchUri(searchUrl, page, useServerFilter), cancellationToken);
            if (raw?["data"] is not JArray hits)
            {
                throw new WorkloadCatalogException($"Source '{Source.Source}' returned an invalid workload search page.");
            }

            // Bound the scan when the source doesn't confirm every search hit is a workload.
            int next = page.Skip + hits.Count;
            int? total = (int?)raw["totalHits"];
            hasUnconfirmedHits |= hits.Any(hit => DeclaresWorkloadPackageType(hit["packageTypes"]) is not true);
            if (hasUnconfirmedHits && Math.Max(next, total.GetValueOrDefault()) - query.Skip > MaxClientFilteredHits)
            {
                throw new WorkloadCatalogException($"Source '{Source.Source}' returned a broad search without confirming the '{WorkloadPackageTypes.Workload}' package type. Refine the search or install a known package ID with --exact.");
            }

            foreach ((CatalogSearchResult hit, bool hasWorkloadType) in ParseV3Hits(raw, Source))
            {
                if (!visited.Add(hit.PackageId) || (!allVersions && !includePrerelease && hit.LatestVersion.IsPrerelease))
                {
                    continue;
                }

                if (restrictToCliPrefix && !HasClientFilteredPrefix(hit.PackageId))
                {
                    continue;
                }

                if (!useServerFilter && !hasWorkloadType && !await IsWorkloadVersionAsync(packageBaseUrl, hit.PackageId, hit.LatestVersion, cancellationToken))
                {
                    continue;
                }

                if (!allVersions)
                {
                    rows.Add(hit);
                    continue;
                }

                // The search hit describes only the latest version. On legacy feeds, registration
                // supplies display metadata but each older version needs its own type check.
                registration ??= await GetRequiredResourceAsync<PackageMetadataResource>(cancellationToken);
                IEnumerable<IPackageSearchMetadata> versions = await registration.GetMetadataAsync(hit.PackageId, includePrerelease, includeUnlisted: false,
                    cache, NullLogger.Instance, cancellationToken);
                foreach (IPackageSearchMetadata version in versions)
                {
                    if (version.IsListed
                        && (includePrerelease || !version.Identity.Version.IsPrerelease)
                        && (useServerFilter || version.Identity.Version == hit.LatestVersion
                            || await IsWorkloadVersionAsync(packageBaseUrl, version.Identity.Id, version.Identity.Version, cancellationToken)))
                    {
                        rows.Add(CreateResult(version.Identity.Id, version.Identity.Version, version.Title, version.Description, version.Tags, Source));
                    }
                }
            }

            // Some feeds report zero total hits even on non-empty pages.
            bool lastPage = total is > 0
                ? next >= total.Value
                : total is null && hits.Count < (page.Take ?? CatalogSearchQuery.DefaultTake);
            if (hits.Count == 0 || lastPage)
            {
                return rows;
            }

            page = page with { Skip = next };
        }
    }

    private static bool HasClientFilteredPrefix(string packageId)
        => packageId.Length > ClientFilteredPackagePrefix.Length
            && packageId[ClientFilteredPackagePrefix.Length] == '.'
            && packageId.StartsWith(ClientFilteredPackagePrefix, StringComparison.OrdinalIgnoreCase);

    private async Task<bool> IsWorkloadVersionAsync(Uri? packageBaseUrl, string id, NuGetVersion version, CancellationToken cancellationToken)
    {
        if (packageBaseUrl is null)
        {
            throw new WorkloadCatalogException(
                $"Source '{Source.Source}' does not provide package manifests for workload filtering. Use a different source or install a known package ID with --exact.");
        }

        string normalizedId = Uri.EscapeDataString(id.ToLowerInvariant());
        string normalizedVersion = Uri.EscapeDataString(version.ToNormalizedString().ToLowerInvariant());
        Uri manifestUrl = new($"{packageBaseUrl.AbsoluteUri.TrimEnd('/')}/{normalizedId}/{normalizedVersion}/{normalizedId}.nuspec");
        HttpSourceResource http = await GetRequiredResourceAsync<HttpSourceResource>(cancellationToken);
        try
        {
            return await http.HttpSource.ProcessStreamAsync(
                new HttpSourceRequest(manifestUrl, NullLogger.Instance),
                async stream =>
                {
                    if (stream is null)
                    {
                        throw new WorkloadCatalogException($"Source '{Source.Source}' returned an empty package manifest for '{id}' {version}.");
                    }

                    using var reader = XmlReader.Create(stream, new XmlReaderSettings { Async = true });
                    XDocument manifest = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
                    return new NuspecReader(manifest).GetPackageTypes().Any(type => IsWorkloadPackageType(type.Name));
                },
                NullLogger.Instance,
                cancellationToken);
        }
        catch (Exception ex) when (ex is XmlException or PackagingException)
        {
            throw new WorkloadCatalogException($"Source '{Source.Source}' returned an invalid package manifest for '{id}' {version}.", ex);
        }
    }

    public async Task<IReadOnlyList<NuGetVersion>> ListVersionsAsync(string packageId, CancellationToken cancellationToken)
    {
        FindPackageByIdResource findResource = await GetRequiredResourceAsync<FindPackageByIdResource>(cancellationToken);
        using var cache = new SourceCacheContext();

        IEnumerable<NuGetVersion> versions = await findResource.GetAllVersionsAsync(packageId, cache, NullLogger.Instance, cancellationToken);

        return versions?.ToList() ?? [];
    }

    public async Task<IReadOnlyList<NuGetVersion>> ListListedVersionsAsync(string packageId, CancellationToken cancellationToken)
    {
        PackageMetadataResource metadata = await GetRequiredResourceAsync<PackageMetadataResource>(cancellationToken);
        using var cache = new SourceCacheContext { NoCache = true };

        IEnumerable<IPackageSearchMetadata> versions = await metadata.GetMetadataAsync(
            packageId, includePrerelease: true, includeUnlisted: false, cache, NullLogger.Instance, cancellationToken);

        return versions.Where(version => version.IsListed).Select(version => version.Identity.Version).ToList();
    }

    public async Task<Stream> OpenPackageAsync(string packageId, NuGetVersion version, CancellationToken cancellationToken, bool bypassCache = false)
    {
        // Spool to a temp file so the caller gets a seekable stream that
        // PackageArchiveReader can consume without keeping NuGet.Protocol's
        // internal buffers alive. The stream is returned to the caller
        // (transferring ownership), so we can't use `await using` here;
        // the try/catch guards against leaking the file if the download
        // fails before we hand it back.
        string tempPath = Path.Combine(Path.GetTempPath(), $"funccli-workload-{Path.GetRandomFileName()}.nupkg");
        FileStream fileStream = new(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 4096, FileOptions.DeleteOnClose);
        try
        {
            FindPackageByIdResource resource = await GetRequiredResourceAsync<FindPackageByIdResource>(cancellationToken);
            using SourceCacheContext cache = new() { NoCache = bypassCache };
            bool copied = await resource.CopyNupkgToStreamAsync(packageId, version, fileStream, cache, NullLogger.Instance, cancellationToken);

            if (!copied)
            {
                throw new WorkloadPackageNotFoundException(
                    $"Package '{packageId}' {version} was not found on source '{Source.Name}'.");
            }

            fileStream.Position = 0;
            return fileStream;
        }
        catch
        {
            await fileStream.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Issues the V3 search request through NuGet's <see cref="HttpSource"/>
    /// so credential providers, retries, proxy, and HTTP cache configured
    /// for the source all apply. Virtual so tests can stub the JSON
    /// response without standing up an HTTP server.
    /// </summary>
    internal virtual async Task<JObject?> FetchSearchResponseAsync(Uri searchUri, CancellationToken cancellationToken)
    {
        HttpSourceResource httpSourceResource = await GetRequiredResourceAsync<HttpSourceResource>(cancellationToken);
        return await httpSourceResource.HttpSource.GetJObjectAsync(
            new HttpSourceRequest(searchUri, NullLogger.Instance), NullLogger.Instance, cancellationToken);
    }

    /// <summary>
    /// Resolves a NuGet resource that this client cannot operate without.
    /// NuGet.Protocol returns null when the source does not provide the
    /// requested resource type.
    /// </summary>
    private async Task<T> GetRequiredResourceAsync<T>(CancellationToken cancellationToken)
        where T : class, INuGetResource
    {
        T? resource = await _repository.GetResourceAsync<T>(cancellationToken);
        return resource ?? throw new NuGetResourceUnavailableException(
            $"Source '{Source.Source}' does not provide the required package resource '{typeof(T).Name}'.");
    }

    private static Uri BuildV3SearchUri(Uri searchUrl, CatalogSearchQuery query, bool useServerFilter)
    {
        List<string> qs =
        [
            "q=" + Uri.EscapeDataString(query.Filter ?? string.Empty),
            "skip=" + query.Skip.ToString(CultureInfo.InvariantCulture),
            "take=" + (query.Take ?? CatalogSearchQuery.DefaultTake).ToString(CultureInfo.InvariantCulture),
            "prerelease=" + (query.IncludePrerelease ?? false).ToString(CultureInfo.InvariantCulture).ToLowerInvariant(),
            "semVerLevel=2.0.0",
        ];

        if (useServerFilter)
        {
            // NuGet.Client sends packageTypeFilter, which nuget.org ignores.
            qs.Add("packageType=" + WorkloadPackageTypes.Workload);
        }

        return new Uri(searchUrl.AbsoluteUri + (searchUrl.Query.Length == 0 ? "?" : "&") + string.Join("&", qs));
    }

    /// <summary>
    /// Parses the V3 search response, excluding packages that explicitly declare only other types.
    /// </summary>
    internal static IReadOnlyList<(CatalogSearchResult Result, bool HasWorkloadType)> ParseV3Hits(JObject response, PackageSource source)
    {
        if (response["data"] is not JArray data)
        {
            return [];
        }

        List<(CatalogSearchResult Result, bool HasWorkloadType)> results = [with(data.Count)];
        foreach (JToken hit in data)
        {
            string? id = (string?)hit["id"];
            string? versionString = (string?)hit["version"];
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(versionString) ||
                !NuGetVersion.TryParse(versionString, out NuGetVersion? version))
            {
                continue;
            }

            bool? hasWorkloadType = DeclaresWorkloadPackageType(hit["packageTypes"]);
            if (hasWorkloadType is false)
            {
                continue;
            }

            results.Add((CreateResult(id, version, (string?)hit["title"], (string?)hit["description"], GetTagsString(hit["tags"]), source),
                hasWorkloadType is true));
        }

        return results;
    }

    private static CatalogSearchResult CreateResult(string id, NuGetVersion version, string? title, string? description, string? tags, PackageSource source)
        => new(id, version, title, description, WorkloadPackageTags.ParseValues(tags, WorkloadPackageTags.AliasPrefix), source)
        {
            Kind = WorkloadPackageTags.ParseLastValue(tags, WorkloadPackageTags.KindPrefix),
            Rid = WorkloadPackageTags.ParseLastValue(tags, WorkloadPackageTags.RuntimeIdentifierPrefix),
            Stack = WorkloadPackageTags.ParseStack(tags, title, description),
        };

    private static string? GetTagsString(JToken? tags)
    {
        // V3 search responses represent tags either as a space-delimited
        // string or as a JSON array of individual tag strings, depending
        // on the source implementation. Normalise both to the
        // space-delimited form the tag parsers expect.
        if (tags is JArray array)
        {
            return string.Join(' ', array.Select(t => (string?)t).Where(t => !string.IsNullOrWhiteSpace(t)));
        }

        if (tags is JValue { Value: string s })
        {
            return s;
        }

        return null;
    }

    // Older search endpoints may omit packageTypes entirely.
    private static bool? DeclaresWorkloadPackageType(JToken? packageTypes)
    {
        if (packageTypes is not JArray array || array.Count == 0)
        {
            return null;
        }

        foreach (JToken entry in array)
        {
            string? name = entry is JObject objectEntry ? (string?)objectEntry["name"] : (entry as JValue)?.Value as string;
            if (IsWorkloadPackageType(name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWorkloadPackageType(string? name)
        => string.Equals(name, WorkloadPackageTypes.Workload, StringComparison.OrdinalIgnoreCase);
}
