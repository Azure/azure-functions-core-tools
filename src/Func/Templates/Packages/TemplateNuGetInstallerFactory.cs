// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using IO = Azure.Functions.Cli.IO;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Installer;

namespace Azure.Functions.Cli.Templates.Packages;

/// <summary>
/// Supplies the source-aware NuGet installer to the engine's managed provider.
/// </summary>
internal sealed class TemplateNuGetInstallerFactory(
    TemplateCatalog catalog, TemplatePackageVerifier verifier, IO.IFileSystem fileSystem) : IInstallerFactory
{
    private readonly TemplateCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    private readonly TemplatePackageVerifier _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
    private readonly IO.IFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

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
}
