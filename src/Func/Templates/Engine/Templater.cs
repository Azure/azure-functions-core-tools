// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Templates.Packages;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Constraints;
using Microsoft.TemplateEngine.Abstractions.Installer;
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
    public Templater(
        TemplateEngineContext context, string settingsLocation, IReadOnlyList<ICoreTemplateComponent> components)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsLocation);
        ArgumentNullException.ThrowIfNull(components);

        Context = context;
        _settings = new(new FuncTemplateEngineHost(context, components), settingsLocation: settingsLocation);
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
    public async Task<TemplateResolutionResult> ListAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        IReadOnlyList<ITemplateInfo> templates = await _packageManager.GetTemplatesAsync(cancellationToken);
        return new TemplateResolutionResult(
            [.. templates.Select(template => FuncTemplateInfo.Create(template, _settings))]);
    }

    /// <summary>
    /// Lists project templates for <paramref name="language"/> using the engine's package-manager filters, keeping
    /// the engine's match details for each candidate.
    /// </summary>
    public async Task<TemplateResolutionResult> ListProjectTemplatesAsync(string language,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);

        IReadOnlyList<ITemplateMatchInfo> matches = await _packageManager.GetTemplatesAsync(
            WellKnownSearchFilters.MatchesAllCriteria,
            [
                WellKnownSearchFilters.TypeFilter("project"),
                WellKnownSearchFilters.LanguageFilter(language)
            ],
            cancellationToken);
        return new TemplateResolutionResult(
            [.. matches.Select(match => (FuncTemplateInfo.Create(match.Info, _settings), match))]);
    }

    /// <summary>
    /// Evaluates a candidate with the native manager, retaining malformed declarations as native failures.
    /// </summary>
    public async Task<IReadOnlyList<TemplateConstraintResult>> EvaluateConstraintsAsync(
        FuncTemplateInfo template, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(template);
        if (await _settings.FindMalformedConstraintsAsync(template, cancellationToken) is { } error)
        {
            return [TemplateConstraintResult.CreateInitializationFailure("template",
                $"Invalid constraints in '{template.ConfigPlace}': {error} Report this to the template author.")];
        }

        using TemplateConstraintManager manager = new(_settings);
        return (await manager.EvaluateConstraintsAsync([template.Template], cancellationToken)).Single().Result;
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
                $"Template package '{packageId}' is not installed. Supply its NuGet package ID, not a template name.");
        UninstallResult result = (await package.ManagedProvider.UninstallAsync([package], cancellationToken)).Single();
        if (!result.Success)
        {
            throw new TemplatePackageException($"Could not uninstall '{packageId}'. {result.ErrorMessage}");
        }
    }

    private async Task<TemplateNuGetPackage?> FindPackageAsync(string packageId, CancellationToken cancellationToken)
        => (await GetManagedPackagesAsync(cancellationToken)).OfType<TemplateNuGetPackage>()
            .SingleOrDefault(package => string.Equals(package.Identifier, packageId, StringComparison.OrdinalIgnoreCase));
}
