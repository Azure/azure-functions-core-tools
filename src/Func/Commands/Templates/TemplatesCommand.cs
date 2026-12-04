// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Hosting;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Groups project-independent template package management commands.
/// </summary>
internal sealed class TemplatesCommand : FuncCliCommand, IBuiltInCommand
{
    public TemplatesCommand(TemplatesListCommand list, TemplatesInstallCommand install, TemplatesUninstallCommand uninstall)
        : base("templates", "List templates and manage template packages.")
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(uninstall);
        Subcommands.Add(list);
        Subcommands.Add(install);
        Subcommands.Add(uninstall);
    }
}
