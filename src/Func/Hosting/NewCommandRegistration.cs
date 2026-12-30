// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.New;
using Microsoft.Extensions.DependencyInjection;

namespace Azure.Functions.Cli.Hosting;

/// <summary>
/// Registers <c>azfunc new</c> and its subcommands.
/// </summary>
internal static class NewCommandRegistration
{
    public static IServiceCollection AddNewCommand(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Subcommands are registered as their concrete types, not FuncCliCommand, so they are only reachable
        // through NewCommand and not added at the top level.
        services.AddSingleton<NewAppWorkflow>();
        services.AddSingleton<NewAppTemplateHandler>();
        services.AddSingleton<NewAppCommand>();
        services.AddSingleton<NewCreateCommand>();
        services.AddSingleton<NewListCommand>();
        services.AddSingleton<NewSearchCommand>();
        services.AddSingleton<NewDetailsCommand>();
        services.AddSingleton<NewInstallCommand>();
        services.AddSingleton<NewUninstallCommand>();
        services.AddSingleton<NewUpdateCommand>();
        services.AddSingleton<NewOverview>();
        services.AddSingleton<FuncCliCommand, NewCommand>();

        return services;
    }
}
