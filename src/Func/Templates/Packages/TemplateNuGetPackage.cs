// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Abstractions.TemplatePackage;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Retains the NuGet identity and feed in the engine's managed-package state.
/// </summary>
internal sealed class TemplateNuGetPackage : IManagedTemplatePackage
{
    internal const string SourceKey = "NuGetSource";
    internal const string PackageIdKey = "PackageId";
    internal const string VersionKey = "Version";

    private readonly IFileSystem _fileSystem;

    public TemplateNuGetPackage(
        IInstaller installer, IManagedTemplatePackageProvider provider, IFileSystem fileSystem,
        string path, string packageId, string version, string source)
    {
        Installer = installer ?? throw new ArgumentNullException(nameof(installer));
        ManagedProvider = provider ?? throw new ArgumentNullException(nameof(provider));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        TemplateCatalog.ValidatePackageId(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        FuncTemplateNugetInstaller.ValidateSource(source);
        MountPointUri = path;
        Identifier = packageId;
        Version = version;
        Source = source;
    }

    /// <inheritdoc />
    public IInstaller Installer { get; }

    /// <inheritdoc />
    public IManagedTemplatePackageProvider ManagedProvider { get; }

    /// <inheritdoc />
    public ITemplatePackageProvider Provider => ManagedProvider;

    /// <inheritdoc />
    public string MountPointUri { get; }

    /// <inheritdoc />
    public DateTime LastChangeTime => _fileSystem.GetLastWriteTimeUtc(MountPointUri);

    /// <inheritdoc />
    public string Identifier { get; }

    /// <inheritdoc />
    public string Version { get; }

    /// <inheritdoc />
    public string DisplayName => $"{Identifier}::{Version}";

    /// <inheritdoc />
    public bool IsLocalPackage => false;

    internal string Source { get; }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> GetDetails() => new Dictionary<string, string>
    {
        [PackageIdKey] = Identifier,
        [VersionKey] = Version,
        [SourceKey] = Source,
    };
}
