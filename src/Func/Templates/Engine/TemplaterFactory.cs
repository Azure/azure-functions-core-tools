// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;

namespace Azure.Functions.Cli.Templates.Engine;

/// <summary>
/// Creates templaters using the configured template engine components and settings location.
/// </summary>
/// <param name="configurationPaths">The service to resolve configuration paths from.</param>
/// <param name="componentProvider">The provider that builds template engine components.</param>
/// <param name="fileSystem">The file system the template engine and post actions operate on.</param>
/// <param name="versionProvider">The CLI version provider.</param>
internal sealed class TemplaterFactory(
    CliConfigurationPathsOptions configurationPaths, IFuncTemplateComponentProvider componentProvider, IO.IFileSystem fileSystem,
    ICliVersionProvider? versionProvider = null)
    : ITemplaterFactory
{
    /// <summary>
    /// Sub-directory (under the CLI home) that holds the engine's settings,
    /// installed template packages, and caches.
    /// </summary>
    private const string SettingsDirectoryName = "templates";

    private readonly CliConfigurationPathsOptions _configurationPaths = configurationPaths
        ?? throw new ArgumentNullException(nameof(configurationPaths));
    private readonly IFuncTemplateComponentProvider _componentProvider = componentProvider
        ?? throw new ArgumentNullException(nameof(componentProvider));
    private readonly TemplateEngineFileSystem _fileSystem = new(fileSystem ?? throw new ArgumentNullException(nameof(fileSystem)));
    private readonly string _hostVersion = (versionProvider ?? AssemblyCliVersionProvider.Instance).Version;

    public Templater Create(TemplateEngineContext context)
        => Create(context, checkOnly: false);

    public Templater CreateForCheckOnly(TemplateEngineContext context)
        => Create(context, checkOnly: true);

    private Templater Create(TemplateEngineContext context, bool checkOnly)
    {
        ArgumentNullException.ThrowIfNull(context);
        string settingsLocation = Path.Combine(_configurationPaths.Home, SettingsDirectoryName);
        return new Templater(context, settingsLocation, _componentProvider.Get(),
            GetFileSystem(settingsLocation, checkOnly), _hostVersion);
    }

    private IPhysicalFileSystem GetFileSystem(string settingsLocation, bool checkOnly)
    {
        if (!checkOnly)
        {
            return _fileSystem;
        }

        string hostSettingsDirectory = Path.Combine(settingsLocation, FuncTemplateEngineHost.Identifier);
        IPhysicalFileSystem readOnlyFileSystem = new ReadOnlyTemplateHiveFileSystem(_fileSystem, settingsLocation);
        string hostSettingsVirtualizationPath = !_fileSystem.DirectoryExists(settingsLocation)
            ? settingsLocation
            : _fileSystem.DirectoryExists(hostSettingsDirectory)
                ? Path.Combine(hostSettingsDirectory, _hostVersion)
                : hostSettingsDirectory;
        IPhysicalFileSystem virtualizedFileSystem = new Microsoft.TemplateEngine.Utils.InMemoryFileSystem(
            hostSettingsVirtualizationPath, readOnlyFileSystem);
        string packagesDirectory = Path.Combine(settingsLocation, "packages");
        return _fileSystem.DirectoryExists(packagesDirectory)
            ? virtualizedFileSystem
            : new Microsoft.TemplateEngine.Utils.InMemoryFileSystem(packagesDirectory, virtualizedFileSystem);
    }
}
