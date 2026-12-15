// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Init;
using Azure.Functions.Cli.Commands.Profile;
using Azure.Functions.Cli.Commands.Setup;
using Azure.Functions.Cli.Commands.Templates;
using Azure.Functions.Cli.Commands.Update;
using Azure.Functions.Cli.Commands.Workload;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Catalog;
using Microsoft.Extensions.DependencyInjection;

namespace Azure.Functions.Cli.Hosting;

/// <summary>
/// Registers the CLI's built-in top-level commands with DI so they flow
/// through the same composition path as workload-contributed commands.
/// HelpCommand is the lone exception — it requires the constructed root as
/// a back-reference, so Parser builds it after assembling the tree.
/// </summary>
internal static class BuiltInCommands
{
    public static IServiceCollection AddBuiltInCommands(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ICliVersionProvider, AssemblyCliVersionProvider>();
        services.AddSingleton<IWorkloadHintRenderer, WorkloadHintRenderer>();

        // VersionCommand is also resolved by Parser to wire `func` (no args)
        // to detailed-version output, so register the concrete type and
        // surface it as a top-level FuncCliCommand.
        services.AddSingleton<VersionCommand>();
        services.AddSingleton<FuncCliCommand>(sp => sp.GetRequiredService<VersionCommand>());

        services.AddSingleton<FuncCliCommand, LegacyInitCommand>();
        services.AddSingleton<InitWorkflow>();
        services.AddSingleton<TemplatedInitHandler>();
        services.AddSingleton<InitCommand>();
        services.AddSingleton<TemplatesSearchCommand>();
        services.AddSingleton<TemplatesInstallCommand>();
        services.AddSingleton<TemplatesUninstallCommand>();
        services.AddSingleton<TemplatesListCommand>();
        services.AddSingleton<TemplatesDetailsCommand>();
        services.AddSingleton<TemplatesUpdateCommand>();
        services.AddSingleton<FuncCliCommand>(sp =>
        {
            IInteractionService interaction = sp.GetRequiredService<IInteractionService>();
            IFunctionsProjectResolver resolver = sp.GetRequiredService<IFunctionsProjectResolver>();
            ITemplaterFactory templater = sp.GetRequiredService<ITemplaterFactory>();
            IProjectStackConfiguration configuration = sp.GetRequiredService<IProjectStackConfiguration>();
            TemplatedInitHandler appCreation = sp.GetRequiredService<TemplatedInitHandler>();
            IO.IFileSystem fileSystem = sp.GetRequiredService<IO.IFileSystem>();
            NewCommand command = new(interaction, resolver, templater, configuration, appCreation, fileSystem);
            command.Subcommands.Add(sp.GetRequiredService<InitCommand>());
            command.Subcommands.Add(new NewCommand(interaction, resolver, templater, configuration, appCreation, fileSystem, requiresTemplate: true));
            command.Subcommands.Add(sp.GetRequiredService<TemplatesListCommand>());
            command.Subcommands.Add(sp.GetRequiredService<TemplatesSearchCommand>());
            command.Subcommands.Add(sp.GetRequiredService<TemplatesDetailsCommand>());
            command.Subcommands.Add(sp.GetRequiredService<TemplatesInstallCommand>());
            command.Subcommands.Add(sp.GetRequiredService<TemplatesUninstallCommand>());
            command.Subcommands.Add(sp.GetRequiredService<TemplatesUpdateCommand>());
            return command;
        });
        services.AddSingleton<FuncCliCommand, StartCommand>();
        services.AddSingleton<FuncCliCommand, PackCommand>();
        services.AddSingleton<FuncCliCommand, PublishCommand>();
        services.AddSingleton<FuncCliCommand, UpdateCommand>();
        services.AddSingleton<ProfileListCommand>();
        services.AddSingleton<ProfileShowCommand>();
        services.AddSingleton<ProfileSetCommand>();
        services.AddSingleton<FuncCliCommand, ProfileCommand>();

        // Setup command and dependencies
        services.AddSingleton<StackPackageCatalog>();
        services.AddSingleton<ISetupFeatureResolver, SetupFeatureResolver>();
        services.AddSingleton<ISetupProfileScopeResolver, SetupProfileScopeResolver>();
        services.AddSingleton<ISetupDependencyPlanBuilder, SetupDependencyPlanBuilder>();
        services.AddSingleton<ISetupDependencyInstaller, SetupDependencyInstaller>();
        services.AddSingleton<ISetupRunner, SetupRunner>();
        services.AddSingleton<FuncCliCommand, SetupCommand>();

        // Shared dashboard primitives (renderers and per-invocation pipeline
        // are constructed inline by StartCommand so cancellation flows
        // cleanly through System.CommandLine's invocation scope).
        services.AddSingleton<Hosting.Dashboard.FunctionPalette>();
        services.AddSingleton<CompactDashboardShortcutLabels>();

        // WorkloadCommand has WorkloadListCommand as a subcommand. Register
        // the list command as its own concrete type (not as FuncCliCommand) so
        // it doesn't get added at the top level by GetServices<FuncCliCommand>().
        services.AddSingleton<WorkloadListCommand>();
        services.AddSingleton<WorkloadInstallCommand>();
        services.AddSingleton<WorkloadUninstallCommand>();
        services.AddSingleton<WorkloadUpdateCommand>();
        services.AddSingleton<WorkloadSearchCommand>();
        services.AddSingleton<WorkloadPruneCommand>();
        services.AddSingleton<FuncCliCommand, WorkloadCommand>();

        return services;
    }
}
