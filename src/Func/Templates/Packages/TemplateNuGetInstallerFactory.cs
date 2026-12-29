// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using Azure.Functions.Cli.Common;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Installer;
using NuGet.Versioning;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Supplies the source-aware NuGet installer to the engine's managed provider.
/// </summary>
internal sealed class TemplateNuGetInstallerFactory(
    TemplateCatalog catalog, TemplatePackageVerifier verifier, IFileSystem fileSystem) : IInstallerFactory
{
    private readonly TemplateCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly TemplatePackageVerifier _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
    private readonly IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    private readonly ConcurrentDictionary<Guid, Stream> _preparedArchives = new();

    /// <inheritdoc />
    public Guid Id => new("02c6338f-94d7-4922-a8db-d38ef76b7817");

    /// <inheritdoc />
    public string Name => "Azure Functions NuGet";

    /// <inheritdoc />
    public IInstaller CreateInstaller(IEngineEnvironmentSettings settings, string installPath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(installPath);
        return new FuncTemplateNugetInstaller(this, _catalog, _verifier, _fileSystem, installPath);
    }

    internal async Task<PreparedTemplatePackage> PreparePackageAsync(
        TemplatePackageReference package, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(package);
        FuncTemplateNugetInstaller.ValidateSource(package.Source);
        Stream archive = await DownloadAsync(package.Id, package.Version, package.Source, cancellationToken);
        bool transferred = false;
        try
        {
            await _verifier.VerifyAsync(archive, package.Id, package.Version, cancellationToken);
            archive.Position = 0;

            var token = Guid.NewGuid();
            if (!_preparedArchives.TryAdd(token, archive))
            {
                throw new InvalidOperationException("Could not register the staged template package.");
            }

            transferred = true;
            return new PreparedTemplatePackage(this, token);
        }
        finally
        {
            if (!transferred)
            {
                await archive.DisposeAsync();
            }
        }
    }

    internal async Task<Stream> DownloadAsync(
        string id, NuGetVersion version, string source, CancellationToken cancellationToken)
    {
        try
        {
            return await _catalog.OpenPackageAsync(id, version, source, cancellationToken);
        }
        catch (IOException ex)
        {
            throw new TemplatePackageException(
                $"Could not download '{id}' {version.ToNormalizedString()}. Check your network connection and --source, then retry.", ex);
        }
    }

    // Transfer ownership once so the installer can use the stream without sharing its position.
    internal Stream TakePreparedArchive(Guid token)
    {
        if (!_preparedArchives.TryRemove(token, out Stream? archive))
        {
            throw new TemplatePackageException("The verified template package is no longer available. Retry the installation.");
        }

        return archive;
    }

    internal void ReleasePreparedPackage(Guid token)
    {
        if (_preparedArchives.TryRemove(token, out Stream? archive))
        {
            archive.Dispose();
        }
    }
}
