// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.IO;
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

    private readonly IFile _file;

    public TemplateNuGetPackage(
        IInstaller installer, IManagedTemplatePackageProvider provider, IFile file,
        string packageId, string version, string source, string? mountPointUri = null)
    {
        Installer = installer ?? throw new ArgumentNullException(nameof(installer));
        ManagedProvider = provider ?? throw new ArgumentNullException(nameof(provider));
        _file = file ?? throw new ArgumentNullException(nameof(file));
        TemplateCatalog.ValidatePackageId(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        FuncTemplateNugetInstaller.ValidateSource(source);
        MountPointUri = mountPointUri ?? _file.FullName;
        ArgumentException.ThrowIfNullOrWhiteSpace(MountPointUri);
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
    public DateTime LastChangeTime => _file.LastWriteTimeUtc;

    /// <inheritdoc />
    public string Identifier { get; }

    /// <inheritdoc />
    public string Version { get; }

    /// <inheritdoc />
    public string DisplayName => $"{Identifier}::{Version}";

    /// <inheritdoc />
    public bool IsLocalPackage => false;

    internal bool Exists => _file.Exists;

    internal string Source { get; }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> GetDetails() => new Dictionary<string, string>
    {
        [PackageIdKey] = Identifier,
        [VersionKey] = Version,
        [SourceKey] = Source,
    };
}
