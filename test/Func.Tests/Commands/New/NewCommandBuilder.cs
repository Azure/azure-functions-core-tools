// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands.New;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.Packages;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Commands.New;

/// <summary>
/// Builds <see cref="NewCommand"/> with its subcommands the same way DI composes it.
/// </summary>
internal static class NewCommandBuilder
{
    public static NewCommand Create(
        IInteractionService interaction,
        IFunctionsProjectResolver projectResolver,
        ITemplaterFactory templaterFactory,
        IProjectStackConfiguration configuration,
        NewAppTemplateHandler appTemplateHandler,
        IEnumerable<IProjectStack>? stacks = null,
        IFileSystem? fileSystem = null)
    {
        TemplateCatalog catalog = new(Options.Create(new TemplateCatalogOptions()), _ => throw new InvalidOperationException());
        InstalledProjectStackCatalog stackCatalog = new(stacks ?? []);
        return new(
            interaction,
            new NewOverview(interaction, templaterFactory, stackCatalog),
            new NewAppCommand(appTemplateHandler, stacks ?? []),
            new NewCreateCommand(interaction, projectResolver, templaterFactory, configuration, appTemplateHandler,
                stackCatalog, fileSystem ?? new SystemFileSystem()),
            new NewListCommand(templaterFactory, interaction),
            new NewSearchCommand(new TemplateSearch(Substitute.For<ITemplateSearchCatalog>()), interaction),
            new NewDetailsCommand(templaterFactory, interaction),
            new NewInstallCommand(catalog, templaterFactory, interaction),
            new NewUninstallCommand(templaterFactory, interaction),
            new NewUpdateCommand(templaterFactory, interaction));
    }
}
