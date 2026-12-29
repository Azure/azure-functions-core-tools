// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Commands.New;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Renders rich help generated from real <see cref="Command"/> metadata.
/// </summary>
internal class HelpCommand : FuncCliCommand
{
    public Argument<string[]> CommandArgument { get; } = new("command")
    {
        Description = "The command to get help for.",
        Arity = ArgumentArity.ZeroOrMore
    };

    private readonly IInteractionService _interaction;
    private readonly FuncRootCommand _rootCommand;
    private readonly ICliVersionProvider _versionProvider;

    public HelpCommand(IInteractionService interaction, FuncRootCommand rootCommand, ICliVersionProvider versionProvider)
        : base("help", "Show help information for Azure Functions CLI.")
    {
        ArgumentNullException.ThrowIfNull(interaction);
        ArgumentNullException.ThrowIfNull(rootCommand);
        ArgumentNullException.ThrowIfNull(versionProvider);
        Hidden = true;
        _interaction = interaction;
        _rootCommand = rootCommand;
        _versionProvider = versionProvider;
        CommandArgument.Validators.Add(result =>
        {
            foreach (Token token in result.Tokens)
            {
                if (token.Value.StartsWith('-'))
                {
                    result.AddError($"Unrecognized option '{token.Value}'.");
                }
            }
        });
        Arguments.Add(CommandArgument);
    }

    internal override WorkloadRequirement GetWorkloadRequirement(ParseResult parseResult) => WorkloadRequirement.IfInstalled;

    protected override Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        string[] commandPath = parseResult.GetValue(CommandArgument) ?? [];

        return Task.FromResult(commandPath.Length == 0
            ? ShowGeneralHelp()
            : ShowCommandHelp(commandPath));
    }

    /// <summary>Shows top-level help: product banner, command list, global options.</summary>
    internal int ShowGeneralHelp()
    {
        string version = _versionProvider.Version;

        _interaction.WriteBlankLine();
        _interaction.WriteTitle(Constants.ProductName);
        _interaction.WriteLine(l=>l.Muted(version));
        _interaction.WriteBlankLine();
        _interaction.WriteHint("Create, develop, test, and deploy Azure Functions from the command line.");
        _interaction.WriteBlankLine();

        _interaction.WriteSectionHeader("Usage");
        _interaction.WriteBlankLine();
        _interaction.WriteLine(l => l
            .Plain("  ")
            .Command($"{Constants.CliName} ")
            .Placeholder("<command> ")
            .OptionalArg("[path] ")
            .OptionsPlaceholder("[options]"));
        _interaction.WriteBlankLine();

        var commands = _rootCommand.Subcommands
            .Where(c => !c.Hidden)
            .Select(c => new DefinitionItem(c.Name, c.Description ?? string.Empty))
            .ToList();
        if (commands.Count > 0)
        {
            _interaction.WriteSectionHeader("Commands");
            _interaction.WriteBlankLine();
            _interaction.WriteDefinitionList(commands, "Command", "Description");
            _interaction.WriteBlankLine();
        }

        _interaction.WriteSectionHeader("Global Options");
        _interaction.WriteBlankLine();
        IEnumerable<DefinitionItem> options = _rootCommand.Options
            .Where(o => o is not HelpOption && o.Name != "--version")
            .Select(o => new DefinitionItem(FormatOptionName(o), o.Description ?? string.Empty))
            .Append(new DefinitionItem("--help, -h", "Show help information"))
            .Append(new DefinitionItem("--version", "Display the current version"));
        _interaction.WriteDefinitionList(options, "Option", "Description");
        _interaction.WriteBlankLine();

        _interaction.WriteHint($"For screen-reader friendly output, set {Constants.AccessibleOutputEnvironmentVariable}=1.");
        _interaction.WriteLine(l => l.Muted($"Documentation: {Constants.DocsUrl}"));
        _interaction.WriteBlankLine();

        return 0;
    }

    /// <summary>
    /// Shows help for a command path.
    /// </summary>
    internal int ShowCommandHelp(params string[] commandPath)
    {
        ArgumentNullException.ThrowIfNull(commandPath);

        if (commandPath.Length == 0)
        {
            return ShowGeneralHelp();
        }

        Command command = _rootCommand;
        foreach (string segment in commandPath)
        {
            Command? subcommand = command.Subcommands.FirstOrDefault(c =>
                c.Name.Equals(segment, StringComparison.OrdinalIgnoreCase) ||
                c.Aliases.Contains(segment, StringComparer.OrdinalIgnoreCase));
            if (subcommand is null)
            {
                _interaction.WriteError($"Unknown command: '{string.Join(' ', commandPath)}'. Run '{Constants.CliName} help' for available commands.");
                return 1;
            }

            command = subcommand;
        }

        RenderCommandHelp(command);
        return 0;
    }

    /// <summary>
    /// Renders help for any <see cref="Command"/>. Used by both <c>azfunc help &lt;command&gt; [&lt;subcommand&gt;...]</c>
    /// and the global <c>--help</c> / <c>-h</c> handler.
    /// </summary>
    internal void RenderCommandHelp(Command command)
    {
        string commandPath = BuildCommandPath(command);

        WriteHeader(command, commandPath, command.Description);
        WriteUsageSection(command, commandPath);
        WriteArgumentsSection(command);
        WriteSubcommandsSection(command);

        IEnumerable<IGrouping<StackDescriptor?, Option>> optionGroups = GetHelpOptions(command)
            .Where(o => !o.Hidden && o is not HelpOption)
            .GroupBy<Option, StackDescriptor?>(o => (command as FuncCliCommand)?.GetOptionHelpStack(o), ReferenceEqualityComparer.Instance)
            .OrderBy(group => group.Key is not null)
            .ThenBy(group => group.Key?.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key?.Identifier, StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<StackDescriptor?, Option> group in optionGroups)
        {
            WriteOptionsSection(group.Key?.DisplayName ?? "Options", group);
        }
    }

    internal void RenderTemplateHelp(Command command, FuncTemplateInfo template, string? reference,
        IEnumerable<Option> generalOptions, IEnumerable<Option> templateOptions)
    {
        string commandPath = reference is null ? BuildCommandPath(command) : $"{BuildCommandPath(command)} {reference}";
        WriteHeader(command, commandPath, string.IsNullOrWhiteSpace(template.Description) ? template.Name : template.Description, includeTips: false);
        WriteUsageSection(command, commandPath, includeCommandShape: false);
        WriteOptionsSection("Options", generalOptions.Where(option => !option.Hidden && option is not HelpOption));
        Option[] visibleOptions = [.. templateOptions.Where(option => !option.Hidden)];
        if (visibleOptions.Length > 0)
        {
            WriteOptionsSection("Template Options", visibleOptions);
        }

        if (template.HostData.UsageExamples.Count > 0)
        {
            _interaction.WriteSectionHeader("Examples");
            _interaction.WriteBlankLine();
            foreach (string example in template.HostData.UsageExamples)
            {
                _interaction.WriteLine(line => line.Command(example));
            }

            _interaction.WriteBlankLine();
        }
    }

    /// <summary>
    /// Writes the command title and (when present) description block.
    /// Exposed so custom help actions can compose their own output using
    /// the same header style as the default renderer.
    /// </summary>
    internal void WriteHeader(Command command, string commandPath, string? description, bool includeTips = true)
    {
        _interaction.WriteBlankLine();
        _interaction.WriteTitle(commandPath);
        _interaction.WriteBlankLine();

        if (!string.IsNullOrEmpty(description))
        {
            _interaction.WriteHint(description);
            _interaction.WriteBlankLine();
        }

        if (includeTips && command is FuncCliCommand func && func.GetHelpFooterHint() is { Length: > 0 } hint)
        {
            _interaction.WriteSectionHeader("Tips");
            _interaction.WriteBlankLine();
            _interaction.WriteHint(hint);
            _interaction.WriteBlankLine();
        }
    }

    /// <summary>
    /// Writes the "Usage" section for <paramref name="command"/>. Exposed
    /// for reuse by custom help actions that need the same layout but a
    /// different options section.
    /// </summary>
    internal void WriteUsageSection(Command command, string commandPath, bool includeCommandShape = true)
    {
        _interaction.WriteSectionHeader("Usage");
        _interaction.WriteBlankLine();
        WriteUsageLine(command, commandPath, includeCommandShape);
        _interaction.WriteBlankLine();
    }

    /// <summary>
    /// Writes the "Arguments" section when the command has any non-hidden
    /// arguments. No-op otherwise. Exposed for reuse by custom help actions.
    /// </summary>
    internal void WriteArgumentsSection(Command command)
    {
        var args = command.Arguments.Where(a => !a.Hidden).ToList();
        if (args.Count == 0)
        {
            return;
        }

        _interaction.WriteSectionHeader("Arguments");
        _interaction.WriteBlankLine();
        _interaction.WriteDefinitionList(
            args.Select(a => new DefinitionItem(FormatArgumentName(a), a.Description ?? string.Empty)), "Argument", "Description");
        _interaction.WriteBlankLine();
    }

    /// <summary>
    /// Writes the "Commands" section when the command has any non-hidden
    /// subcommands. No-op otherwise. Exposed for reuse by custom help actions.
    /// </summary>
    internal void WriteSubcommandsSection(Command command)
    {
        var subcommands = command.Subcommands.Where(c => !c.Hidden).ToList();
        if (subcommands.Count == 0)
        {
            return;
        }

        _interaction.WriteSectionHeader("Commands");
        _interaction.WriteBlankLine();
        _interaction.WriteDefinitionList(
            subcommands.Select(c => new DefinitionItem(c.Name, c.Description ?? string.Empty)), "Command", "Description");
        _interaction.WriteBlankLine();
    }

    /// <summary>
    /// Writes a titled options section with the standard option-name +
    /// description layout. Exposed so custom help actions can render
    /// multiple option groups under different titles (e.g. "Options" plus
    /// "Template Options (&lt;id&gt;)") while keeping the formatting
    /// identical to the default single-section renderer.
    /// </summary>
    internal void WriteOptionsSection(string title, IEnumerable<Option> options)
    {
        ArgumentException.ThrowIfNullOrEmpty(title);
        ArgumentNullException.ThrowIfNull(options);

        _interaction.WriteSectionHeader(title);
        _interaction.WriteBlankLine();
        _interaction.WriteDefinitionList(
            options.Select(o => new DefinitionItem(FormatOptionName(o), o.Description ?? string.Empty)), "Option", "Description");
        _interaction.WriteBlankLine();
    }

    /// <summary>
    /// Writes the usage line for a command, composing each token with its
    /// semantic style (command, placeholder, optional arg, options hint).
    /// </summary>
    private void WriteUsageLine(Command command, string commandPath, bool includeCommandShape)
    {
        if (includeCommandShape && command is NewCommand)
        {
            WriteNewUsageLines(commandPath);
            return;
        }

        _interaction.WriteLine(line =>
        {
            line.Plain("  ").Command(commandPath);

            foreach (Argument arg in command.Arguments.Where(a => includeCommandShape && !a.Hidden))
            {
                line.Plain(" ");
                if (arg.Arity.MinimumNumberOfValues > 0)
                {
                    line.Placeholder(FormatArgumentName(arg));
                }
                else
                {
                    line.OptionalArg(FormatArgumentName(arg));
                }
            }

            if (includeCommandShape && command.Subcommands.Any(c => !c.Hidden))
            {
                line.Plain(" ").Placeholder("<command>");
            }

            if (GetHelpOptions(command).Any(o => !o.Hidden && o is not HelpOption))
            {
                line.Plain(" ").Muted("[options]");
            }
        });
    }

    private void WriteNewUsageLines(string commandPath)
    {
        _interaction.WriteLine(line => line
            .Plain("  ").Command(commandPath)
            .Plain(" ").Placeholder("<command>")
            .Plain(" ").OptionalArg("[arguments]")
            .Plain(" ").Muted("[options]"));
        _interaction.WriteLine(line => line
            .Plain("  ").Command(commandPath)
            .Plain(" ").Placeholder("<template>")
            .Plain(" ").Muted("[options]"));
    }

    private static string FormatArgumentName(Argument argument)
        => argument.Arity.MinimumNumberOfValues > 0 ? $"<{argument.Name}>" : $"[{argument.Name}]";

    private static IEnumerable<Option> GetHelpOptions(Command command)
        => (command as FuncCliCommand)?.GetHelpOptions() ?? command.Options;

    /// <summary>
    /// Builds the full command path from the root, e.g. <c>azfunc workload install</c>
    /// for a nested subcommand. Falls back to <c>azfunc</c> for the root command.
    /// Exposed for reuse by custom help actions.
    /// </summary>
    internal static string BuildCommandPath(Command command)
    {
        if (command is RootCommand)
        {
            return Constants.CliName;
        }

        var names = new List<string>();
        Symbol? current = command;
        while (current is not null and not RootCommand)
        {
            names.Add(current.Name);
            current = current.Parents.FirstOrDefault();
        }

        names.Reverse();
        return $"{Constants.CliName} {string.Join(' ', names)}";
    }

    private string FormatOptionName(Option option)
    {
        var names = new List<string> { option.Name };
        names.AddRange(option.Aliases.Where(a => a != option.Name));
        return string.Join(", ", names);
    }
}
