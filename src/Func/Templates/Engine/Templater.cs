// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.CompilerServices;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using Microsoft.TemplateEngine.Abstractions.TemplateFiltering;
using Microsoft.TemplateEngine.Edge;
using Microsoft.TemplateEngine.Edge.Settings;
using Microsoft.TemplateEngine.Utils;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Command-scoped entry point for discovering templates installed in the func template engine.
/// </summary>
internal sealed class Templater : IDisposable
{
    private readonly EngineEnvironmentSettings _settings;
    private readonly TemplatePackageManager _packageManager;
    private bool _disposed;

    /// <summary>
    /// Initializes a templater for a command-scoped engine environment.
    /// </summary>
    /// <param name="context">The current command context.</param>
    /// <param name="settingsLocation">The engine settings directory.</param>
    /// <param name="components">The components to register with the engine.</param>
    /// <param name="fileSystem">The template engine file system.</param>
    public Templater(
        TemplateEngineContext context, string settingsLocation, IReadOnlyList<ICoreTemplateComponent> components,
        IPhysicalFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsLocation);
        ArgumentNullException.ThrowIfNull(components);
        ArgumentNullException.ThrowIfNull(fileSystem);

        Context = context;
        _settings = new(
            new FuncTemplateEngineHost(context, components, fileSystem),
            settingsLocation: settingsLocation,
            environment: new TemplateEngineEnvironment());
        _packageManager = new(_settings);
    }

    public TemplateEngineContext Context { get; }

    internal IEngineEnvironmentSettings Settings
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _settings;
        }
    }

    /// <summary>
    /// Lists the templates installed in the func template engine.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">A template's host configuration is invalid.</exception>
    /// <exception cref="IOException">A template source or host configuration could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to a template source or host configuration was denied.</exception>
    public async Task<TemplateResolutionResult> ListAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IReadOnlyList<ITemplateInfo> templates = await _packageManager.GetTemplatesAsync(cancellationToken);
        return new TemplateResolutionResult(
            [.. templates.Select(template => FuncTemplateInfo.Create(template, _settings))]);
    }

    /// <summary>
    /// Lists visible templates matching a name or short name, excluding failed constraints unless bypassed.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">A template's host configuration is invalid.</exception>
    /// <exception cref="IOException">A template source or host configuration could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to a template source or host configuration was denied.</exception>
    internal async Task<TemplateListingResult> ListVisibleTemplatesAsync(
        string? filter, bool ignoreConstraints, CancellationToken cancellationToken)
    {
        IReadOnlyList<FuncTemplateInfo> templates = (await ListAsync(cancellationToken)).Templates;
        cancellationToken.ThrowIfCancellationRequested();
        string? query = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();

        FuncTemplateInfo[] candidates = [.. templates
            .Where(template => !template.HostData.IsHidden
                && (query is null
                    || template.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || template.ShortNameList.Any(name => name.Contains(query, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.Name, StringComparer.Ordinal)
            .ThenBy(template => template.Identity, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.Identity, StringComparer.Ordinal)];

        if (ignoreConstraints || candidates.Length == 0)
        {
            return new(candidates, 0);
        }

        using TemplateConstraintManager manager = new(_settings);
        HashSet<string> allowed = [.. (await manager.EvaluateConstraintsAsync(candidates, cancellationToken))
            .Where(template => template.Result.All(result => result.EvaluationStatus == TemplateConstraintResult.Status.Allowed))
            .Select(template => template.Template.Identity)];
        cancellationToken.ThrowIfCancellationRequested();
        FuncTemplateInfo[] visible = [.. candidates.Where(template => allowed.Contains(template.Identity))];
        return new(visible, candidates.Length - visible.Length);
    }

    /// <summary>
    /// Finds templates by exact identity, falling back to exact visible names or short names, with their owning packages.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">A matching template's host configuration is invalid.</exception>
    /// <exception cref="IOException">A template source or host configuration could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to a template source or host configuration was denied.</exception>
    internal async Task<IReadOnlyList<TemplateDetails>> FindTemplateDetailsAsync(string reference, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        ObjectDisposedException.ThrowIf(_disposed, this);
        string query = reference.Trim();
        IReadOnlyList<ITemplateInfo> templates = await _packageManager.GetTemplatesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        FuncTemplateInfo[] matches = [.. templates
            .Where(template => string.Equals(template.Identity, query, StringComparison.OrdinalIgnoreCase))
            .Select(template => FuncTemplateInfo.Create(template, _settings))];
        if (matches.Length == 0)
        {
            matches = [.. templates
                .Where(template => string.Equals(template.Name, query, StringComparison.OrdinalIgnoreCase)
                    || template.ShortNameList.Contains(query, StringComparer.OrdinalIgnoreCase))
                .Select(template => FuncTemplateInfo.Create(template, _settings))
                .Where(template => !template.HostData.IsHidden)];
        }

        if (matches.Length == 0)
        {
            return [];
        }

        // Mount point URIs are compared ordinally, as the engine does when mapping templates to packages.
        Dictionary<string, ITemplatePackage> packages = [with(StringComparer.Ordinal)];
        foreach (ITemplatePackage package in await _packageManager.GetTemplatePackagesAsync(false, cancellationToken))
        {
            packages.TryAdd(package.MountPointUri, package);
        }

        return [.. matches
            .OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.Name, StringComparer.Ordinal)
            .ThenBy(template => template.Identity, StringComparer.OrdinalIgnoreCase)
            .ThenBy(template => template.Identity, StringComparer.Ordinal)
            .Select(template => new TemplateDetails(template, GetOrigin(template, packages)))];
    }

    private static TemplateOrigin GetOrigin(FuncTemplateInfo template, Dictionary<string, ITemplatePackage> packages)
        => packages.GetValueOrDefault(template.MountPointUri) switch
        {
            TemplateNuGetPackage package => new(
                TemplateOriginKind.TemplatePackage, package.MountPointUri, package.Identifier, package.Version, package.Source),
            WorkloadTemplatePackageProviderFactory.Package package => new(
                TemplateOriginKind.Workload, package.MountPointUri, package.Root.PackageId, package.Root.Version),
            IManagedTemplatePackage package => new(
                TemplateOriginKind.TemplatePackage, package.MountPointUri, package.Identifier, package.Version),
            _ => new(TemplateOriginKind.Unknown, template.MountPointUri),
        };

    /// <summary>
    /// Lists project templates for <paramref name="language"/> using the engine's package-manager filters, keeping
    /// the engine's match details for each candidate.
    /// </summary>
    public Task<TemplateResolutionResult> ListProjectTemplatesAsync(string language, CancellationToken cancellationToken = default)
        => ListTemplatesAsync("project", language, cancellationToken);

    /// <summary>
    /// Lists item templates for <paramref name="language"/> using the engine's package-manager filters, keeping
    /// the engine's match details for each candidate.
    /// </summary>
    public Task<TemplateResolutionResult> ListItemTemplatesAsync(string language, CancellationToken cancellationToken = default)
        => ListTemplatesAsync("item", language, cancellationToken);

    // For mismatch diagnostics only: check installed metadata without loading host data or applying project constraints.
    internal async Task<ITemplateInfo?> FindInstalledTemplateAsync(
        string type, string reference, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IReadOnlyList<ITemplateInfo> templates = await _packageManager.GetTemplatesAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        IEnumerable<ITemplateInfo> candidates = templates.Where(template =>
            string.Equals(template.TagsCollection.GetValueOrDefault("type"), type, StringComparison.OrdinalIgnoreCase));
        return candidates.FirstOrDefault(template => string.Equals(template.Identity, reference, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(template => template.ShortNameList.Contains(reference, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Matches an exact item identity first, falling back to exact short names in the same language.
    /// </summary>
    public async Task<TemplateResolutionResult> MatchItemTemplatesAsync(
        string language, string reference, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        TemplateResolutionResult matches = await ListTemplatesAsync("item", language, cancellationToken, IdentityFilter);
        return matches.Templates.Count != 0
            ? matches
            : await ListTemplatesAsync("item", language, cancellationToken, ShortNameFilter);

        MatchInfo IdentityFilter(ITemplateInfo template) => new(nameof(ITemplateInfo.Identity), reference,
            string.Equals(template.Identity, reference, StringComparison.OrdinalIgnoreCase)
                ? MatchKind.Exact : MatchKind.Mismatch);

        MatchInfo ShortNameFilter(ITemplateInfo template) => new(MatchInfo.BuiltIn.ShortName, reference,
            template.ShortNameList.Contains(reference, StringComparer.OrdinalIgnoreCase)
                ? MatchKind.Exact : MatchKind.Mismatch);
    }

    private async Task<TemplateResolutionResult> ListTemplatesAsync(
        string type, string language, CancellationToken cancellationToken,
        params Func<ITemplateInfo, MatchInfo?>[] filters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);

        IReadOnlyList<ITemplateMatchInfo> matches = await _packageManager.GetTemplatesAsync(
            WellKnownSearchFilters.MatchesAllCriteria,
            [
                WellKnownSearchFilters.TypeFilter(type),
                WellKnownSearchFilters.LanguageFilter(language),
                .. filters
            ],
            cancellationToken);
        return new TemplateResolutionResult(
            [.. matches.Select(match => (FuncTemplateInfo.Create(match.Info, _settings), match))]);
    }

    /// <summary>
    /// Evaluates the template's constraints with the Template Engine's constraint manager.
    /// </summary>
    public async Task<IReadOnlyList<TemplateConstraintResult>> EvaluateConstraintsAsync(
        FuncTemplateInfo template, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(template);
        using TemplateConstraintManager manager = new(_settings);
        return (await manager.EvaluateConstraintsAsync([template], cancellationToken)).Single().Result;
    }

    /// <summary>
    /// Lists project templates with an exact, case-insensitive short name before the language is known.
    /// </summary>
    public async Task<TemplateResolutionResult> ListProjectTemplatesByNameAsync(
        string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<ITemplateMatchInfo> matches = await _packageManager.GetTemplatesAsync(
            WellKnownSearchFilters.MatchesAllCriteria,
            [
                WellKnownSearchFilters.TypeFilter("project"),
                WellKnownSearchFilters.NameFilter(name),
            ],
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new TemplateResolutionResult(
            [.. matches
                .Where(match => match.MatchDisposition.All(disposition => disposition.Kind == MatchKind.Exact))
                .Select(match => (FuncTemplateInfo.Create(match.Info, _settings), match))]);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _packageManager.Dispose();
        _settings.Dispose();
    }

    internal Task<IReadOnlyList<IManagedTemplatePackage>> GetManagedPackagesAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _packageManager.GetManagedTemplatePackagesAsync(true, cancellationToken);
    }

    /// <summary>
    /// Installs a resolved NuGet template package, replacing any other installed version and recording its feed.
    /// </summary>
    /// <remarks>
    /// The engine removes the previous version before downloading the new one, so a failed replacement leaves neither.
    /// </remarks>
    /// <exception cref="TemplatePackageException">Installation failed.</exception>
    /// <exception cref="IOException">Access to local template storage failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to local template storage was denied.</exception>
    public async Task<TemplatePackageInstallResult> InstallPackageAsync(
        TemplatePackageReference package, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(package);

        TemplateNuGetPackage? previous = await FindPackageAsync(package.Id, cancellationToken);
        if (previous is not null && NuGetVersion.Parse(previous.Version!) == package.Version)
        {
            if (previous.Exists)
            {
                return TemplatePackageInstallResult.AlreadyInstalled;
            }

            UninstallResult removed = (await previous.ManagedProvider.UninstallAsync([previous], cancellationToken)).Single();
            if (!removed.Success)
            {
                throw new TemplatePackageException($"Could not repair '{package.Id}'. {removed.ErrorMessage}");
            }
        }

        InstallRequest request = new(previous?.Identifier ?? package.Id, package.Version.ToNormalizedString(),
            details: new Dictionary<string, string> { [TemplateNuGetPackage.SourceKey] = package.Source });
        IManagedTemplatePackageProvider provider = _packageManager.GetBuiltInManagedProvider(InstallationScope.Global);
        InstallResult result = (await provider.InstallAsync([request], cancellationToken)).Single();
        if (!result.Success)
        {
            throw new TemplatePackageException(
                $"Could not install '{package.Id}'. {result.ErrorMessage} Any previous version may have been removed; retry installation.");
        }

        return TemplatePackageInstallResult.Installed;
    }

    /// <summary>
    /// Removes an installed NuGet template package without contacting a feed.
    /// </summary>
    /// <exception cref="TemplatePackageException">The package is not installed or removal failed.</exception>
    /// <exception cref="IOException">Access to local template storage failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to local template storage was denied.</exception>
    public async Task UninstallPackageAsync(string packageId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        TemplateCatalog.ValidatePackageId(packageId);

        TemplateNuGetPackage package = await FindPackageAsync(packageId, cancellationToken)
            ?? throw new TemplatePackageException(
                $"Template package '{packageId}' is not installed. Supply its package ID, not a template name.");
        UninstallResult result = (await package.ManagedProvider.UninstallAsync([package], cancellationToken)).Single();
        if (!result.Success)
        {
            throw new TemplatePackageException($"Could not uninstall '{packageId}'. {result.ErrorMessage}");
        }
    }

    /// <summary>
    /// Updates or checks one installed package, or all managed NuGet packages when no ID is supplied, using their recorded feeds.
    /// </summary>
    /// <exception cref="TemplatePackageException">The package ID is invalid or not installed.</exception>
    /// <exception cref="IOException">Access to local template storage failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to local template storage was denied.</exception>
    public async IAsyncEnumerable<TemplatePackageUpdateResult> UpdatePackagesAsync(
        string? packageId, bool checkOnly, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (packageId is not null)
        {
            TemplateCatalog.ValidatePackageId(packageId);
        }

        TemplateNuGetPackage[] packages = [.. (await GetManagedPackagesAsync(cancellationToken))
            .OfType<TemplateNuGetPackage>()
            .Where(package => packageId is null || string.Equals(package.Identifier, packageId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(package => package.Identifier, StringComparer.OrdinalIgnoreCase)];
        if (packageId is not null && packages.Length == 0)
        {
            throw new TemplatePackageException(
                $"Template package '{packageId}' is not installed. Supply its package ID, not a template name.");
        }

        foreach (TemplateNuGetPackage package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return await UpdatePackageAsync(package, checkOnly, cancellationToken);
        }
    }

    private async Task<TemplatePackageUpdateResult> UpdatePackageAsync(
        TemplateNuGetPackage package, bool checkOnly, CancellationToken cancellationToken)
    {
        bool missingArchive = !package.Exists;
        bool repaired = false;
        if (!checkOnly && missingArchive)
        {
            try
            {
                await InstallPackageAsync(
                    new TemplatePackageReference(package.Identifier, NuGetVersion.Parse(package.Version), package.Source), cancellationToken);
            }
            catch (Exception ex) when (ex is TemplatePackageException or IOException or UnauthorizedAccessException)
            {
                return new(package.Identifier, package.Version, null,
                    $"Could not repair the missing package archive. {ex.Message} Run 'func templates install {package.Identifier} " +
                    $"--version {package.Version} --source \"{package.Source}\"' to recover.", MissingArchive: missingArchive);
            }

            package = await FindPackageAsync(package.Identifier, cancellationToken)
                ?? throw new InvalidOperationException("The repaired template package was not registered.");
            repaired = true;
        }

        IReadOnlyList<CheckUpdateResult> checks;
        try
        {
            checks = checkOnly
                ? await package.Installer.GetLatestVersionAsync([package], package.ManagedProvider, cancellationToken)
                : await package.ManagedProvider.GetLatestVersionsAsync([package], cancellationToken);
        }
        catch (Exception ex) when (ex is TemplatePackageException or IOException or UnauthorizedAccessException)
        {
            return new(package.Identifier, package.Version, null, $"Could not check for updates. {ex.Message}",
                repaired, missingArchive);
        }

        cancellationToken.ThrowIfCancellationRequested();
        CheckUpdateResult check = checks.Single();

        if (!check.Success)
        {
            return new(package.Identifier, package.Version, null, $"Could not check for updates. {check.ErrorMessage}",
                repaired, missingArchive);
        }

        if (check.IsLatestVersion)
        {
            return new(package.Identifier, package.Version, null, null, repaired, missingArchive);
        }

        string latestVersion = check.LatestVersion
            ?? throw new InvalidOperationException("The template installer returned an update without a version.");
        if (checkOnly)
        {
            return new(package.Identifier, package.Version, latestVersion, null, MissingArchive: missingArchive);
        }

        string? failure;
        try
        {
            UpdateResult updated = (await package.ManagedProvider.UpdateAsync(
                [new UpdateRequest(package, latestVersion)], cancellationToken)).Single();
            if (updated.Success)
            {
                return new(package.Identifier, package.Version, latestVersion, null, repaired, missingArchive);
            }

            failure = updated.ErrorMessage;
        }
        catch (Exception ex) when (ex is TemplatePackageException or IOException or UnauthorizedAccessException)
        {
            failure = ex.Message;
        }

        return new(package.Identifier, package.Version, null,
            $"{failure} The previous version may have been removed; run 'func templates install {package.Identifier} " +
            $"--version {package.Version} --source \"{package.Source}\"' to recover.", repaired, missingArchive);
    }

    private async Task<TemplateNuGetPackage?> FindPackageAsync(string packageId, CancellationToken cancellationToken)
        => (await GetManagedPackagesAsync(cancellationToken)).OfType<TemplateNuGetPackage>()
            .SingleOrDefault(package => string.Equals(package.Identifier, packageId, StringComparison.OrdinalIgnoreCase));
}
