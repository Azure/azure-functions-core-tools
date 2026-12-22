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
    private readonly ConcurrentDictionary<Guid, PreparedArchiveSnapshot> _preparedArchives = new();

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
        TempDirectory staging = _fileSystem.CreateTempDirectory();
        Stream? guard = null;
        bool transferred = false;
        try
        {
            string archivePath = Path.Combine(staging.Path, $"{package.Id}.{package.Version.ToNormalizedString()}.nupkg");
            await using (Stream download = await DownloadAsync(
                package.Id, package.Version, package.Source, cancellationToken))
            {
                await _fileSystem.SaveStreamToFileAsync(archivePath, download, cancellationToken);
            }

            guard = _fileSystem.OpenReadIfExists(archivePath)
                ?? throw new FileNotFoundException("The staged template package could not be reopened.", archivePath);
            await _verifier.VerifyAsync(guard, package.Id, package.Version, cancellationToken);

            var token = Guid.NewGuid();
            if (!_preparedArchives.TryAdd(token, new PreparedArchiveSnapshot(staging, archivePath, guard)))
            {
                throw new InvalidOperationException("Could not register the staged template package.");
            }

            transferred = true;
            guard = null;
            return new PreparedTemplatePackage(this, token);
        }
        finally
        {
            guard?.Dispose();
            if (!transferred)
            {
                staging.Dispose();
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

    internal Stream OpenPreparedArchive(Guid token)
    {
        if (!_preparedArchives.TryGetValue(token, out PreparedArchiveSnapshot? snapshot))
        {
            throw new TemplatePackageException("The verified template package is no longer available. Retry the installation.");
        }

        return _fileSystem.OpenReadIfExists(snapshot.Path)
            ?? throw new IOException("The verified template package could not be reopened from temporary storage.");
    }

    internal void ReleasePreparedPackage(Guid token)
    {
        if (_preparedArchives.TryRemove(token, out PreparedArchiveSnapshot? snapshot))
        {
            snapshot.Dispose();
        }
    }

    private sealed class PreparedArchiveSnapshot(TempDirectory staging, string path, Stream guard) : IDisposable
    {
        private Stream? _guard = guard;

        internal string Path { get; } = path;

        public void Dispose()
        {
            Interlocked.Exchange(ref _guard, null)?.Dispose();
            staging.Dispose();
        }
    }
}
