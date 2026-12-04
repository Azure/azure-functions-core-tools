// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Hosting;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Groups project-independent template package management commands.
/// </summary>
internal sealed class TemplatesCommand : FuncCliCommand, IBuiltInCommand
{
    public TemplatesCommand(TemplatesInstallCommand install, TemplatesUninstallCommand uninstall, TemplatesUpdateCommand update)
        : base("templates", "Install, uninstall, and update template packages.")
    {
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(uninstall);
        ArgumentNullException.ThrowIfNull(update);
        Subcommands.Add(install);
        Subcommands.Add(uninstall);
        Subcommands.Add(update);
    }
}
