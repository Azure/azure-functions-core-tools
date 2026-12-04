// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine.Parsing;
using Azure.Functions.Cli.Hosting;

namespace Azure.Functions.Cli.Commands.Templates;

/// <summary>
/// Groups project-independent template discovery and package management commands.
/// </summary>
internal sealed class TemplatesCommand : FuncCliCommand, IBuiltInCommand
{
    public TemplatesCommand(
        TemplatesSearchCommand search, TemplatesInstallCommand install, TemplatesUninstallCommand uninstall,
        TemplatesListCommand list, TemplatesUpdateCommand update)
        : base("templates", "Search and list templates and manage template packages.")
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(uninstall);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(update);
        Subcommands.Add(search);
        Subcommands.Add(install);
        Subcommands.Add(uninstall);
        Subcommands.Add(list);
        Subcommands.Add(update);
    }

    internal static bool IsJsonFormat(OptionResult? format)
    {
        // Avoid changing parser errors or preempting help/version actions for malformed options.
        return format is not null && !format.Errors.Any() && format.Tokens.Count == 1
            && string.Equals(format.Tokens[0].Value, "json", StringComparison.OrdinalIgnoreCase);
    }
}
