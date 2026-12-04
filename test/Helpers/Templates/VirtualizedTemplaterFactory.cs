// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Templates.Engine;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.PhysicalFileSystem;
using Microsoft.TemplateEngine.Edge;

namespace Azure.Functions.Cli.TestHelpers.Templates;

internal sealed class VirtualizedTemplaterFactory(
    CliConfigurationPathsOptions paths,
    IFuncTemplateComponentProvider components,
    IPhysicalFileSystem fileSystem) : ITemplaterFactory
{
    private readonly CliConfigurationPathsOptions _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    private readonly IFuncTemplateComponentProvider _components = components ?? throw new ArgumentNullException(nameof(components));
    private readonly IPhysicalFileSystem _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));

    public Templater Create(TemplateEngineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EngineEnvironmentSettings settings = new(
            new VirtualizedTemplateEngineHost(context, _components.Get(), _fileSystem),
            settingsLocation: Path.Combine(_paths.Home, "templates"),
            environment: new TemplateEngineEnvironment());
        return new Templater(context, settings);
    }
}

internal sealed class VirtualizedTemplateEngineHost(
    TemplateEngineContext context, IReadOnlyList<ICoreTemplateComponent> components, IPhysicalFileSystem fileSystem)
    : FuncTemplateEngineHost(context, components), ITemplateEngineHost
{
    IPhysicalFileSystem ITemplateEngineHost.FileSystem { get; } = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
}
