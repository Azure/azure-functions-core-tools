// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Describes whether installation changed the managed package inventory.
/// </summary>
internal enum TemplatePackageInstallResult
{
    Installed,
    AlreadyInstalled,
}

/// <summary>
/// Resolves install requests and delegates package lifecycle operations to the engine's managed provider.
/// </summary>
internal class TemplatePackageService(
    TemplateCatalog catalog, ITemplaterFactory factory, CliConfigurationPathsOptions paths)
{
    private readonly TemplateCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly ITemplaterFactory _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    private readonly CliConfigurationPathsOptions _paths = paths ?? throw new ArgumentNullException(nameof(paths));

    /// <summary>
    /// Resolves an exact version before asking the managed provider to install or replace a package.
    /// </summary>
    /// <exception cref="TemplatePackageException">Resolution or installation failed.</exception>
    /// <exception cref="ArgumentException">The source is not an HTTP(S) feed URL.</exception>
    /// <exception cref="IOException">Access to the template hive failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the template hive was denied.</exception>
    public virtual async Task<TemplatePackageInstallResult> InstallAsync(
        string packageId, string? version, string? source, bool prerelease, CancellationToken cancellationToken)
    {
        TemplateCatalog.ValidatePackageId(packageId);
        string feed = _catalog.GetSource(source).Source;
        FuncTemplateNugetInstaller.ValidateSource(feed);
        NuGetVersion resolved = await _catalog.ResolveVersionAsync(packageId, version, feed, prerelease, cancellationToken);
        using Templater templater = CreateTemplater();
        IManagedTemplatePackage? previous = await FindInstalledAsync(templater, packageId, cancellationToken);
        if (previous?.Version is string installedVersion && NuGetVersion.Parse(installedVersion) == resolved)
        {
            return TemplatePackageInstallResult.AlreadyInstalled;
        }

        InstallRequest request = new(previous?.Identifier ?? packageId.ToLowerInvariant(), resolved.ToNormalizedString(),
            details: new Dictionary<string, string> { [TemplateNuGetPackage.SourceKey] = feed });
        InstallResult result = await templater.InstallAsync(request, cancellationToken);
        if (!result.Success)
        {
            throw new TemplatePackageException(
                $"Could not install '{packageId}'. {result.ErrorMessage} Any previous version may have been removed; retry installation.");
        }

        return TemplatePackageInstallResult.Installed;
    }

    /// <summary>
    /// Removes a managed NuGet package without contacting a feed.
    /// </summary>
    /// <exception cref="TemplatePackageException">The package is not installed or removal failed.</exception>
    /// <exception cref="IOException">Access to the template hive failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the template hive was denied.</exception>
    public virtual async Task UninstallAsync(string packageId, CancellationToken cancellationToken)
    {
        TemplateCatalog.ValidatePackageId(packageId);
        using Templater templater = CreateTemplater();
        IManagedTemplatePackage? package = await FindInstalledAsync(templater, packageId, cancellationToken);
        if (package is null)
        {
            throw new TemplatePackageException($"Template package '{packageId}' is not installed. Supply its NuGet package ID, not a template name.");
        }

        UninstallResult result = await templater.UninstallAsync(package, cancellationToken);
        if (!result.Success)
        {
            throw new TemplatePackageException($"Could not uninstall '{packageId}'. {result.ErrorMessage}");
        }
    }

    private static async Task<IManagedTemplatePackage?> FindInstalledAsync(
        Templater templater, string packageId, CancellationToken cancellationToken)
    {
        IReadOnlyList<IManagedTemplatePackage> packages = await templater.GetManagedPackagesAsync(cancellationToken);
        return packages.OfType<TemplateNuGetPackage>()
            .SingleOrDefault(package => string.Equals(package.Identifier, packageId, StringComparison.OrdinalIgnoreCase));
    }

    private Templater CreateTemplater() => _factory.Create(new(WorkingDirectory.FromExplicit(_paths.Home)));
}
