// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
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

    /// <summary>
    /// Restricts an enum-valued option to its member names, rejecting the numeric values enum conversion would accept.
    /// </summary>
    internal static void RequireNamedValues<TEnum>(Option<TEnum> option)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(option);
        string[] names = Enum.GetNames<TEnum>();
        option.Validators.Add(result =>
        {
            foreach (Token token in result.Tokens)
            {
                if (!names.Contains(token.Value, StringComparer.OrdinalIgnoreCase))
                {
                    result.AddError(
                        $"'{token.Value}' is not a valid value for {option.Name}. Use one of: {string.Join(", ", names.Select(n => n.ToLowerInvariant()))}.");
                }
            }
        });
    }

    internal static bool IsJsonFormat(OptionResult? format)
    {
        // Avoid changing parser errors or preempting help/version actions for malformed options.
        return format is not null && !format.Errors.Any() && format.Tokens.Count == 1
            && string.Equals(format.Tokens[0].Value, "json", StringComparison.OrdinalIgnoreCase);
    }
}
