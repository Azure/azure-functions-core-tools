// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using Microsoft.TemplateEngine.Edge.Settings;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Preflights packages and orchestrates managed-provider installation, removal, and package recovery.
/// </summary>
internal class TemplatePackageService(
    TemplateCatalog catalog,
    TemplatePackageValidator validator,
    ITemplaterFactory factory,
    IFileSystem fileSystem,
    IWorkloadTemplateSource workloadTemplates,
    TemplatePackageVerifier verifier,
    IInteractionService interaction)
{
    private readonly TemplateCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly TemplatePackageValidator _validator = validator ?? throw new ArgumentNullException(nameof(validator));
    private readonly ITemplaterFactory _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly IWorkloadTemplateSource _workloadTemplates = workloadTemplates ?? throw new ArgumentNullException(nameof(workloadTemplates));
    private readonly TemplatePackageVerifier _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));

    /// <summary>
    /// Validates the downloaded archive's identity, package types, host metadata, and template identities before hive mutation, then installs it.
    /// </summary>
    /// <exception cref="TemplatePackageException">Validation, acquisition, mutation, cache verification, or recovery failed.</exception>
    /// <exception cref="ArgumentException">The source is not an HTTP(S) feed URL.</exception>
    /// <exception cref="IOException">Archive access or an engine operation failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the template hive was denied.</exception>
    public virtual async Task<bool> InstallAsync(
        string packageId, string? version, string? source, bool prerelease, CancellationToken cancellationToken)
    {
        TemplateCatalog.ValidatePackageId(packageId);
        string resolvedSource = _catalog.GetSource(source).Source;
        NuGetVersion resolvedVersion = await _catalog.ResolveVersionAsync(packageId, version, resolvedSource, prerelease, cancellationToken);
        using Templater? inspection = _fileSystem.DirectoryExists(_factory.HivePath) ? CreateTemplater() : null;
        IManagedTemplatePackage? previous = inspection is null ? null : await FindInstalledAsync(inspection, packageId, cancellationToken);
        using TempDirectory download = _fileSystem.CreateTempDirectory();
        TemplatePackageBackup? backup = null;
        if (previous is not null && NuGetVersion.Parse(previous.Version!) == resolvedVersion)
        {
            backup = await PrepareBackupAsync(packageId, previous, download.Path, cancellationToken);
            if (backup.Path is not null)
            {
                return false;
            }
        }

        string packagePath = await StagePackageAsync(packageId, resolvedVersion, resolvedSource, download.Path, cancellationToken);
        // Hold the verified archive open until the engine copies it.
        await using Stream staged = _fileSystem.OpenReadIfExists(packagePath)
            ?? throw new TemplatePackageException("The downloaded template package could not be staged.");
        IReadOnlyList<string> identities = await ValidateStagedPackageAsync(staged, packagePath, packageId, resolvedVersion, download.Path, cancellationToken);
        backup ??= await PrepareBackupAsync(packageId, previous, download.Path, cancellationToken);

        inspection?.Dispose();
        cancellationToken.ThrowIfCancellationRequested();
        await InstallWithRecoveryAsync(packageId, resolvedVersion, packagePath, identities, backup, cancellationToken);

        return true;
    }

    /// <summary>
    /// Removes a managed NuGet package ID without touching read-only workload roots.
    /// </summary>
    /// <exception cref="TemplatePackageException">The ID is not installed, belongs to a workload, or mutation/recovery failed.</exception>
    /// <exception cref="IOException">Hive access failed.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the template hive was denied.</exception>
    public virtual async Task UninstallAsync(string packageId, CancellationToken cancellationToken)
    {
        TemplateCatalog.ValidatePackageId(packageId);
        using Templater inspection = CreateTemplater();
        IManagedTemplatePackage? installed = await FindInstalledAsync(inspection, packageId, cancellationToken);
        if (installed is null)
        {
            IReadOnlyList<WorkloadTemplateRoot> roots = await _workloadTemplates.GetRootsAsync(cancellationToken);
            string message = roots.Any(r => string.Equals(r.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
                ? $"'{packageId}' belongs to a workload. Run 'func workload uninstall {packageId}' instead."
                : $"Template package '{packageId}' is not installed. Supply its NuGet package ID, not a template name.";
            throw new TemplatePackageException(message);
        }

        using TempDirectory recovery = _fileSystem.CreateTempDirectory();
        TemplatePackageBackup backup = await PrepareBackupAsync(packageId, installed, recovery.Path, cancellationToken);

        inspection.Dispose();
        cancellationToken.ThrowIfCancellationRequested();
        bool completed = false;
        bool mutationStarted = false;
        bool removingPrevious = false;
        try
        {
            using Templater templater = CreateTemplater();
            IManagedTemplatePackage current = await FindInstalledAsync(templater, packageId, cancellationToken)
                ?? throw new TemplatePackageException($"Template package '{packageId}' is no longer installed.");
            mutationStarted = true;
            removingPrevious = true;
            await RemoveAsync(templater, current, cancellationToken);
            removingPrevious = false;
            await templater.RefreshAsync(cancellationToken);
            if (await FindInstalledAsync(templater, packageId, cancellationToken) is not null)
            {
                throw new TemplatePackageException($"Template package '{packageId}' remains installed after removal.");
            }

            _validator.VerifyPackageTemplatesAbsent(await templater.GetTemplatesAsync(current, cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            completed = true;
        }
        finally
        {
            if (mutationStarted && !completed)
            {
                await RecoverAsync(packageId, backup.Path, backup.Version, backup.Identities, removingPrevious, CancellationToken.None);
            }
        }
    }

    private string HiveParent => Path.GetDirectoryName(_factory.HivePath)!;

    private TemplateEngineContext Context => new(WorkingDirectory.FromExplicit(HiveParent));

    private Templater CreateTemplater() => _factory.Create(Context);

    private async Task<string> StagePackageAsync(
        string packageId, NuGetVersion version, string source, string directory, CancellationToken cancellationToken)
    {
        string packagePath = Path.Combine(directory, "package.nupkg");
        await using Stream package = await _catalog.OpenPackageAsync(packageId, version, source, cancellationToken);
        await _fileSystem.SaveStreamToFileAsync(packagePath, package, cancellationToken);
        return packagePath;
    }

    private async Task<IReadOnlyList<string>> ValidateStagedPackageAsync(
        Stream staged, string packagePath, string packageId, NuGetVersion version, string directory, CancellationToken cancellationToken)
    {
        await _verifier.VerifyAsync(staged, cancellationToken);
        TemplatePackageContents contents = _validator.Validate(staged, packageId, version, cancellationToken);
        await ValidateDiscoveryAsync(packagePath, Path.Combine(directory, "staged-hive"), contents, cancellationToken);
        return contents.Identities;
    }

    private async Task<TemplatePackageBackup> PrepareBackupAsync(
        string packageId, IManagedTemplatePackage? previous, string directory, CancellationToken cancellationToken)
    {
        if (previous is null)
        {
            return new(null, null, []);
        }

        var version = NuGetVersion.Parse(previous.Version!);
        await using Stream? previousArchive = _fileSystem.OpenReadIfExists(previous.MountPointUri);
        if (previousArchive is null)
        {
            _interaction.WriteWarning($"The installed template package '{packageId}' is missing. It cannot be restored if this operation fails.");
            return new(null, version, []);
        }

        string backupPath = Path.Combine(directory, "previous.nupkg");
        await _fileSystem.SaveStreamToFileAsync(backupPath, previousArchive, cancellationToken);
        await using Stream backup = _fileSystem.OpenReadIfExists(backupPath)
            ?? throw new TemplatePackageException("The previous template package could not be backed up.");
        try
        {
            await _verifier.VerifyAsync(backup, cancellationToken);
            TemplatePackageContents contents = _validator.Validate(backup, packageId, version, cancellationToken);
            await ValidateDiscoveryAsync(backupPath, Path.Combine(directory, "backup-hive"), contents, cancellationToken);
            return new(backupPath, version, contents.Identities);
        }
        catch (TemplatePackageException ex)
        {
            _interaction.WriteWarning($"The installed template package '{packageId}' cannot be validated and cannot be restored if this operation fails. {ex.Message}");
            return new(null, version, []);
        }
    }

    private async Task InstallWithRecoveryAsync(
        string packageId, NuGetVersion version, string packagePath, IReadOnlyList<string> identities,
        TemplatePackageBackup backup, CancellationToken cancellationToken)
    {
        bool mutationStarted = false;
        bool completed = false;
        bool removingPrevious = false;
        try
        {
            using Templater templater = CreateTemplater();
            IManagedTemplatePackage? installed = await FindInstalledAsync(templater, packageId, cancellationToken);
            if (installed is not null)
            {
                mutationStarted = true;
                removingPrevious = true;
                await RemoveAsync(templater, installed, cancellationToken);
                removingPrevious = false;
            }

            mutationStarted = true;
            await InstallArchiveAsync(templater, packagePath, packageId, version, identities, cancellationToken);
            completed = true;
        }
        finally
        {
            if (mutationStarted && !completed)
            {
                // Recovery must finish even when the operation's token was canceled.
                await RecoverAsync(packageId, backup.Path, backup.Version, backup.Identities, removingPrevious, CancellationToken.None);
            }
        }
    }

    private async Task ValidateDiscoveryAsync(string path, string settingsLocation, TemplatePackageContents contents, CancellationToken cancellationToken)
    {
        using Templater templater = _factory.CreateForPackageScan(Context, settingsLocation);
        Scanner scanner = new(templater.Settings);
        using ScanResult result = await scanner.ScanAsync(path, logValidationResults: false, returnInvalidTemplates: true, cancellationToken);
        _validator.VerifyScanned(result.Templates, contents);
    }

    private async Task InstallArchiveAsync(
        Templater templater, string path, string packageId, NuGetVersion version, IReadOnlyList<string> identities, CancellationToken cancellationToken)
    {
        // Let the managed provider finish the archive-and-registration operation before observing cancellation.
        InstallResult result = await templater.InstallAsync(new InstallRequest(path, force: true), CancellationToken.None);
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.Success)
        {
            throw new TemplatePackageException($"Template package installation failed: {result.ErrorMessage}");
        }

        IManagedTemplatePackage installed = await FindInstalledAsync(templater, packageId, cancellationToken)
            ?? throw new TemplatePackageException("The engine did not retain the installed package.");
        if (NuGetVersion.Parse(installed.Version!) != version)
        {
            throw new TemplatePackageException("The engine did not retain the requested package version.");
        }

        await templater.RefreshAsync(cancellationToken);
        _validator.VerifyInstalled(
            await templater.GetTemplatesAsync(installed, cancellationToken),
            await templater.GetTemplatesAsync(cancellationToken),
            identities,
            templater.Settings);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task RecoverAsync(
        string packageId, string? backupPath, NuGetVersion? previousVersion, IReadOnlyList<string> previousIdentities,
        bool removingPrevious, CancellationToken recoveryToken)
    {
        try
        {
            using Templater templater = CreateTemplater();
            IManagedTemplatePackage? partial = await FindInstalledAsync(templater, packageId, recoveryToken);
            // A failed removal may have left the original registered; don't delete it without a restorable backup.
            bool originalStillRegistered = removingPrevious && backupPath is null && previousVersion is not null && partial is not null
                && NuGetVersion.Parse(partial.Version!) == previousVersion;
            if (partial is not null && !originalStillRegistered)
            {
                await RemoveAsync(templater, partial, recoveryToken);
            }

            if (backupPath is not null && previousVersion is not null)
            {
                await InstallArchiveAsync(templater, backupPath, packageId, previousVersion, previousIdentities, recoveryToken);
            }
            else
            {
                await templater.RefreshAsync(recoveryToken);
                if (partial is not null && !originalStillRegistered)
                {
                    _validator.VerifyPackageTemplatesAbsent(await templater.GetTemplatesAsync(partial, recoveryToken));
                }
            }
        }
        catch (IOException ex)
        {
            throw RecoveryFailure(packageId, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw RecoveryFailure(packageId, ex);
        }
        catch (TemplatePackageException ex)
        {
            throw RecoveryFailure(packageId, ex);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw RecoveryFailure(packageId, ex);
        }
        catch (InvalidOperationException ex)
        {
            throw RecoveryFailure(packageId, ex);
        }
    }

    private static TemplatePackageException RecoveryFailure(string packageId, Exception exception)
        => new($"Template package '{packageId}' may be missing or partially installed. Recovery failed: {exception.Message} "
            + "Check the package state before retrying; repeating this command may not repair a partial installation.", exception);

    private async Task<IManagedTemplatePackage?> FindInstalledAsync(Templater templater, string id, CancellationToken cancellationToken)
    {
        IReadOnlyList<IManagedTemplatePackage> packages = await templater.GetManagedPackagesAsync(cancellationToken);
        return packages.SingleOrDefault(p => string.Equals(p.Identifier, id, StringComparison.OrdinalIgnoreCase));
    }

    private async Task RemoveAsync(Templater templater, IManagedTemplatePackage package, CancellationToken cancellationToken)
    {
        // Keep provider deletion and registration updates together, then roll back if cancellation was requested.
        UninstallResult result = await templater.UninstallAsync(package, CancellationToken.None);
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.Success)
        {
            throw new TemplatePackageException($"Template package uninstallation failed: {result.ErrorMessage}");
        }
    }

    private sealed record TemplatePackageBackup(string? Path, NuGetVersion? Version, IReadOnlyList<string> Identities);
}
