// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Workloads.Discovery;
using Microsoft.Extensions.Options;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using PackageSource = NuGet.Configuration.PackageSource;

namespace Azure.Functions.Cli.Workloads.Catalog;

/// <summary>
/// Resolves the configured source via <see cref="IPackageSourceProvider"/>,
/// builds a <see cref="NuGetProtocolSourceClient"/> for it, and delegates the
/// catalog operations workload commands need: search, version resolution,
/// and package download.
/// </summary>
internal sealed class WorkloadCatalog(IOptions<WorkloadCatalogOptions> options, IPackageSourceProvider sourceProvider, Func<PackageSource, NuGetProtocolSourceClient> clientFactory) : IWorkloadCatalog
{
    private readonly WorkloadCatalogOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    private readonly IPackageSourceProvider _sourceProvider = sourceProvider ?? throw new ArgumentNullException(nameof(sourceProvider));
    private readonly Func<PackageSource, NuGetProtocolSourceClient> _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));

    /// <inheritdoc />
    public Task<IReadOnlyList<CatalogSearchResult>> SearchAsync(CatalogSearchQuery query, CancellationToken cancellationToken = default)
        => SearchCoreAsync(query, allVersions: false, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<CatalogSearchResult>> SearchVersionsAsync(CatalogSearchQuery query, CancellationToken cancellationToken = default)
        => SearchCoreAsync(query, allVersions: true, cancellationToken);

    /// <inheritdoc />
    public async Task<Version> ReadContractVersionAsync(CatalogSearchResult result, CancellationToken cancellationToken)
    {
        try
        {
            return await _clientFactory(result.Source).ReadContractVersionAsync(result.PackageId, result.LatestVersion, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidWorkloadException or NuGetProtocolException or NuGetResourceUnavailableException
            or HttpRequestException or IOException or Newtonsoft.Json.JsonException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new WorkloadCatalogException($"Could not read contract metadata for '{result.PackageId}' {result.LatestVersion}: {ex.Message}", ex);
        }
    }

    private async Task<IReadOnlyList<CatalogSearchResult>> SearchCoreAsync(CatalogSearchQuery query, bool allVersions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegative(query.Skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Take ?? CatalogSearchQuery.DefaultTake);

        NuGetProtocolSourceClient client;
        try
        {
            client = ResolveClient(query.Source);
        }
        catch (ArgumentException ex)
        {
            throw new WorkloadCatalogException(ex.Message, ex);
        }

        try
        {
            return await client.SearchWorkloadAsync(query with { IncludePrerelease = IncludePrerelease(query.IncludePrerelease) }, allVersions, cancellationToken);
        }
        catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException
            or Newtonsoft.Json.JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new WorkloadCatalogException($"Could not read package metadata from '{client.Source.Source}': {ex.Message}", ex);
        }
    }

    /// <inheritdoc />
    public async Task<ResolvedPackage?> ResolveLatestVersionAsync(string packageId, bool? includePrerelease, NuGetVersion? currentVersion = null,
        bool allowMajor = true, string? source = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        bool effectiveIncludePrerelease = IncludePrerelease(includePrerelease);

        return await ResolveMatchingVersionAsync(
            packageId,
            source,
            cancellationToken,
            versions => SelectLatest(
                versions,
                candidate => (effectiveIncludePrerelease || !candidate.IsPrerelease)
                    && (allowMajor || currentVersion is null || candidate.Major == currentVersion.Major)));
    }

    /// <inheritdoc />
    public async Task<ResolvedPackage?> ResolveLatestVersionInRangeAsync(string packageId, VersionRange versionRange, bool? includePrerelease, string? source = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(versionRange);
        bool effectiveIncludePrerelease = IncludePrerelease(includePrerelease);

        return await ResolveMatchingVersionAsync(packageId, source, cancellationToken,
            versions => SelectLatest(versions, candidate => SatisfiesRange(versionRange, candidate, effectiveIncludePrerelease)));
    }

    /// <inheritdoc />
    public async Task<ResolvedPackage?> ResolveLatestVersionOnChannelAsync(string packageId, Func<NuGetVersion, bool> matchesChannel,
        VersionRange? versionRange = null, string? source = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(matchesChannel);

        return await ResolveMatchingVersionAsync(packageId, source, cancellationToken,
            versions => SelectLatest(versions, candidate => matchesChannel(candidate)
                && (versionRange is null || SatisfiesRange(versionRange, candidate, includePrerelease: true))));
    }

    /// <inheritdoc />
    public async Task<ResolvedPackage?> ResolveVersionAsync(string packageId, NuGetVersion version, string? source = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(version);

        return await ResolveMatchingVersionAsync(packageId, source, cancellationToken,
            versions => versions.Any(candidate => candidate.Equals(version)) ? version : null);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<NuGetVersion>> ListVersionsAsync(string packageId, string? source = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        return ReadVersionsAsync(ResolveClient(source), packageId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Stream> DownloadAsync(ResolvedPackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        return _clientFactory(package.Source).OpenPackageAsync(package.PackageId, package.Version, cancellationToken);
    }

    private NuGetProtocolSourceClient ResolveClient(string? source)
        => _clientFactory(_sourceProvider.GetSource(source));

    private bool IncludePrerelease(bool? includePrerelease) => includePrerelease ?? _options.IncludePrerelease;

    private async Task<ResolvedPackage?> ResolveMatchingVersionAsync(string packageId, string? source, CancellationToken cancellationToken,
        Func<IReadOnlyList<NuGetVersion>, NuGetVersion?> selectVersion)
    {
        NuGetProtocolSourceClient client = ResolveClient(source);
        IReadOnlyList<NuGetVersion> versions = await ReadVersionsAsync(client, packageId, cancellationToken);
        NuGetVersion? selected = selectVersion(versions);

        return selected is null ? null : new ResolvedPackage(packageId, selected, client.Source);
    }

    private static async Task<IReadOnlyList<NuGetVersion>> ReadVersionsAsync(
        NuGetProtocolSourceClient client, string packageId, CancellationToken cancellationToken)
    {
        try
        {
            return await client.ListVersionsAsync(packageId, cancellationToken);
        }
        catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException
            or NuGetResourceUnavailableException or Newtonsoft.Json.JsonException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new WorkloadCatalogException($"Could not read versions of '{packageId}' from '{client.Source.Source}': {ex.Message}", ex);
        }
    }

    private static NuGetVersion? SelectLatest(IEnumerable<NuGetVersion> versions, Func<NuGetVersion, bool> predicate)
    {
        NuGetVersion? best = null;
        foreach (NuGetVersion candidate in versions)
        {
            if (!predicate(candidate))
            {
                continue;
            }

            if (best is null || candidate > best)
            {
                best = candidate;
            }
        }

        return best;
    }

    private static bool SatisfiesRange(VersionRange range, NuGetVersion candidate, bool includePrerelease)
        => WorkloadVersionRanges.SatisfiesRange(range, candidate, includePrerelease);
}
