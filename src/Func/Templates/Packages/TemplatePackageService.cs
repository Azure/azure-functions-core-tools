// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions.Installer;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Coordinates managed template package updates through the engine's installer and provider.
/// </summary>
internal class TemplatePackageService(ITemplaterFactory templaterFactory)
{
    private readonly ITemplaterFactory _templaterFactory = templaterFactory ?? throw new ArgumentNullException(nameof(templaterFactory));

    /// <summary>
    /// Updates one installed package, or all managed NuGet packages when no ID is supplied, using their recorded feeds.
    /// </summary>
    /// <exception cref="TemplatePackageException">The package ID is invalid or not installed.</exception>
    /// <exception cref="IOException">Access to local template storage failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to local template storage was denied.</exception>
    public virtual async Task<IReadOnlyList<TemplatePackageUpdateResult>> UpdateAsync(string? packageId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (packageId is not null)
        {
            TemplateCatalog.ValidatePackageId(packageId);
        }

        using Templater templater = _templaterFactory.Create(new TemplateEngineContext(WorkingDirectory.FromCwd()));
        TemplateNuGetPackage[] packages = [.. (await templater.GetManagedPackagesAsync(cancellationToken))
            .OfType<TemplateNuGetPackage>()
            .Where(package => packageId is null || string.Equals(package.Identifier, packageId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(package => package.Identifier, StringComparer.OrdinalIgnoreCase)];
        if (packageId is not null && packages.Length == 0)
        {
            throw new TemplatePackageException(
                $"Template package '{packageId}' is not installed. Supply its NuGet package ID, not a template name.");
        }

        List<TemplatePackageUpdateResult> results = [];
        foreach (TemplateNuGetPackage package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await UpdatePackageAsync(package, cancellationToken));
        }

        return results;
    }

    private async Task<TemplatePackageUpdateResult> UpdatePackageAsync(TemplateNuGetPackage package, CancellationToken cancellationToken)
    {
        CheckUpdateResult check;
        try
        {
            check = (await package.ManagedProvider.GetLatestVersionsAsync([package], cancellationToken)).Single();
        }
        catch (Exception ex) when (ex is TemplatePackageException or IOException or UnauthorizedAccessException)
        {
            return new(package.Identifier, package.Version, null, $"Could not check for updates. {ex.Message}");
        }

        if (!check.Success)
        {
            return new(package.Identifier, package.Version, null, $"Could not check for updates. {check.ErrorMessage}");
        }

        if (check.IsLatestVersion)
        {
            return new(package.Identifier, package.Version, null, null);
        }

        string latestVersion = check.LatestVersion
            ?? throw new InvalidOperationException("The template installer returned an update without a version.");
        string? failure;
        try
        {
            UpdateResult updated = (await package.ManagedProvider.UpdateAsync(
                [new UpdateRequest(package, latestVersion)], cancellationToken)).Single();
            if (updated.Success)
            {
                return new(package.Identifier, package.Version, latestVersion, null);
            }

            failure = updated.ErrorMessage;
        }
        catch (Exception ex) when (ex is TemplatePackageException or IOException or UnauthorizedAccessException)
        {
            failure = ex.Message;
        }

        return new(package.Identifier, package.Version, null,
            $"{failure} The previous version may have been removed; run 'func templates install {package.Identifier} " +
            $"--version {package.Version} --source \"{package.Source}\"' to recover.");
    }
}
