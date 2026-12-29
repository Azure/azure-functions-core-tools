// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;
using NuGet.Packaging;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Installs remote FuncTemplate packages through the shared catalog while the engine owns registration.
/// </summary>
internal sealed class FuncTemplateNugetInstaller(
    TemplateNuGetInstallerFactory factory, TemplateCatalog catalog, TemplatePackageVerifier verifier, IFileSystem fileSystem, string installPath)
    : IInstaller, ISerializableInstaller
{
    private readonly TemplateNuGetInstallerFactory _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    private readonly TemplateCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly TemplatePackageVerifier _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly string _installPath = !string.IsNullOrWhiteSpace(installPath)
        ? installPath : throw new ArgumentException("Supply the managed packages directory.", nameof(installPath));

    /// <inheritdoc />
    public IInstallerFactory Factory => _factory;

    /// <inheritdoc />
    public Task<bool> CanInstallAsync(InstallRequest installationRequest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installationRequest);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(
            (installationRequest.InstallerName is null || installationRequest.InstallerName == Factory.Name)
            && PackageIdValidator.IsValidPackageId(installationRequest.PackageIdentifier)
            && (installationRequest.Version is null || NuGetVersion.TryParse(installationRequest.Version, out _)));
    }

    /// <inheritdoc />
    public async Task<InstallResult> InstallAsync(
        InstallRequest installRequest, IManagedTemplatePackageProvider provider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installRequest);
        ArgumentNullException.ThrowIfNull(provider);
        if (!await CanInstallAsync(installRequest, cancellationToken))
        {
            return InstallResult.CreateFailure(installRequest, InstallerErrorCode.UnsupportedRequest, "Supply a remote package ID and, optionally, an exact version.", []);
        }

        installRequest.Details.TryGetValue(TemplateNuGetPackage.SourceKey, out string? requestedSource);
        string source;
        try
        {
            source = _catalog.GetSource(requestedSource).Source;
        }
        catch (ArgumentException ex)
        {
            return InstallResult.CreateFailure(installRequest, InstallerErrorCode.InvalidSource, ex.Message, []);
        }

        try
        {
            ValidateSource(source);
            NuGetVersion version = await _catalog.ResolveVersionAsync(
                installRequest.PackageIdentifier, installRequest.Version, source, prerelease: false, cancellationToken);
            await using Stream archive = await OpenVerifiedArchiveAsync(
                installRequest, installRequest.PackageIdentifier, version, source, cancellationToken);

            _fileSystem.CreateDirectory(_installPath);
            using TempDirectory staging = _fileSystem.CreateTempDirectory(_installPath);
            string stagedPath = Path.Combine(staging.Path, $"{installRequest.PackageIdentifier}.{version}.nupkg");
            await _fileSystem.SaveStreamToFileAsync(stagedPath, archive, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            string path = GetPackagePath(installRequest.PackageIdentifier, version);
            // Replace orphaned files from interrupted installs, not registered packages.
            _fileSystem.MoveFile(stagedPath, path, overwrite: true);
            TemplateNuGetPackage package = new(this, provider, _fileSystem.GetFileInfo(path),
                installRequest.PackageIdentifier, version.ToNormalizedString(), source);
            return InstallResult.CreateSuccess(installRequest, package, []);
        }
        catch (TemplatePackageException ex)
        {
            return InstallResult.CreateFailure(installRequest, InstallerErrorCode.GenericError, ex.Message, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return InstallResult.CreateFailure(installRequest, InstallerErrorCode.GenericError,
                $"Cannot save the template package to local template storage. Check permissions for the CLI home directory and retry. {ex.Message}", []);
        }
    }

    /// <inheritdoc />
    public Task<UninstallResult> UninstallAsync(
        IManagedTemplatePackage templatePackage, IManagedTemplatePackageProvider provider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(templatePackage);
        ArgumentNullException.ThrowIfNull(provider);
        cancellationToken.ThrowIfCancellationRequested();
        TemplateNuGetPackage package = RequirePackage(templatePackage);
        try
        {
            _fileSystem.DeleteFile(package.MountPointUri);
            return Task.FromResult(UninstallResult.CreateSuccess(package));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(UninstallResult.CreateFailure(package, InstallerErrorCode.GenericError,
                $"Cannot remove '{package.Identifier}' from local template storage. Check permissions for the CLI home directory and retry. {ex.Message}"));
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CheckUpdateResult>> GetLatestVersionAsync(
        IEnumerable<IManagedTemplatePackage> templatePackages, IManagedTemplatePackageProvider provider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(templatePackages);
        ArgumentNullException.ThrowIfNull(provider);
        List<CheckUpdateResult> results = [];
        foreach (IManagedTemplatePackage templatePackage in templatePackages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TemplateNuGetPackage package = RequirePackage(templatePackage);
            try
            {
                var current = NuGetVersion.Parse(package.Version);
                NuGetVersion latest = await _catalog.ResolveVersionAsync(
                    package.Identifier, null, package.Source, current.IsPrerelease, cancellationToken);
                results.Add(CheckUpdateResult.CreateSuccess(package,
                    (latest > current ? latest : current).ToNormalizedString(), latest <= current));
            }
            catch (TemplatePackageException ex)
            {
                results.Add(CheckUpdateResult.CreateFailure(package, InstallerErrorCode.GenericError, ex.Message, []));
            }
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<UpdateResult> UpdateAsync(
        UpdateRequest updateRequest, IManagedTemplatePackageProvider provider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(updateRequest);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(updateRequest.Version);
        TemplateNuGetPackage package = RequirePackage(updateRequest.TemplatePackage);
        NuGetVersion version = await _catalog.ResolveVersionAsync(
            package.Identifier, updateRequest.Version, package.Source, prerelease: false, cancellationToken);
        UninstallResult removed = await UninstallAsync(package, provider, cancellationToken);
        if (!removed.Success)
        {
            return UpdateResult.CreateFailure(updateRequest, removed.Error, removed.ErrorMessage!, []);
        }

        InstallRequest request = new(package.Identifier, version.ToNormalizedString(), Factory.Name,
            new Dictionary<string, string> { [TemplateNuGetPackage.SourceKey] = package.Source });
        InstallResult installed = await InstallAsync(request, provider, cancellationToken);
        return UpdateResult.FromInstallResult(updateRequest, installed);
    }

    /// <inheritdoc />
    public TemplatePackageData Serialize(IManagedTemplatePackage templatePackage)
    {
        TemplateNuGetPackage package = RequirePackage(templatePackage);
        return new(Factory.Id, package.MountPointUri, package.LastChangeTime, package.GetDetails());
    }

    /// <inheritdoc />
    public IManagedTemplatePackage Deserialize(IManagedTemplatePackageProvider provider, TemplatePackageData data)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(data);
        if (data.InstallerId != Factory.Id || data.Details is null
            || !data.Details.TryGetValue(TemplateNuGetPackage.PackageIdKey, out string? id)
            || !data.Details.TryGetValue(TemplateNuGetPackage.VersionKey, out string? version)
            || !data.Details.TryGetValue(TemplateNuGetPackage.SourceKey, out string? source)
            || !PackageIdValidator.IsValidPackageId(id) || !NuGetVersion.TryParse(version, out NuGetVersion? parsed))
        {
            throw new ArgumentException("The managed template package has invalid installer, identity, version, or source data.", nameof(data));
        }

        return new TemplateNuGetPackage(this, provider, _fileSystem.GetFileInfo(data.MountPointUri),
            id, parsed.ToNormalizedString(), source);
    }

    internal static void ValidateSource(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https")
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new TemplatePackageException(
                "Supply an HTTP(S) V3 feed URL without embedded credentials, query parameters, or fragments; the feed is saved for updates.");
        }
    }

    private async Task<Stream> OpenVerifiedArchiveAsync(
        InstallRequest request, string id, NuGetVersion version, string source, CancellationToken cancellationToken)
    {
        if (request.Details.TryGetValue(PreparedTemplatePackage.InstallTokenKey, out string? tokenText))
        {
            if (!Guid.TryParseExact(tokenText, "N", out Guid token))
            {
                throw new TemplatePackageException("The prepared template package token is invalid. Retry the installation.");
            }

            return _factory.TakePreparedArchive(token);
        }

        Stream archive = await _factory.DownloadAsync(id, version, source, cancellationToken);
        bool verified = false;
        try
        {
            await _verifier.VerifyAsync(archive, id, version, cancellationToken);
            verified = true;
            return archive;
        }
        finally
        {
            if (!verified)
            {
                await archive.DisposeAsync();
            }
        }
    }

    private string GetPackagePath(string id, NuGetVersion version)
        => Path.Combine(_installPath, $"{id}.{version.ToNormalizedString()}.nupkg");

    private TemplateNuGetPackage RequirePackage(IManagedTemplatePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return package is TemplateNuGetPackage managed && managed.Installer.Factory.Id == Factory.Id
            ? managed : throw new ArgumentException("The package is not managed by the Azure Functions template installer.", nameof(package));
    }
}
