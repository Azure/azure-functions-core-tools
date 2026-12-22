// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.New;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workloads;
using Microsoft.Extensions.DependencyInjection;

namespace Azure.Functions.Cli;

/// <summary>
/// Assembles the root command tree from DI. Every top-level command —
/// built-in or workload-contributed — is resolved as a <see cref="FuncCliCommand"/>
/// from the container so the composition path is uniform. HelpCommand is
/// constructed inline because it needs a back-reference to the constructed
/// root.
///
/// Built-in commands are tagged with <see cref="IBuiltInCommand"/>; their
/// names form the reserved set. Workload-contributed commands flow through
/// <see cref="ExternalCommand"/>, which carries the owning
/// <see cref="WorkloadInfo"/>. Workload commands whose name collides with a
/// built-in (or with another workload command) are skipped at startup with
/// a warning to stderr that names the workload, leaving the rest of the CLI
/// usable.
/// </summary>
internal static class Parser
{
    /// <summary>
    /// Returns whether a parse of the built-in command tree needs installed workloads loaded.
    /// </summary>
    /// <remarks>
    /// Without workloads, a workload command parses as an unmatched token or as a built-in command after one, so any
    /// unmatched token or parse error requires activation and a reparse with the complete tree.
    /// </remarks>
    internal static WorkloadRequirement GetWorkloadRequirement(ParseResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Errors.Count > 0 || result.UnmatchedTokens.Count > 0)
        {
            return WorkloadRequirement.Required;
        }

        return result.CommandResult.Command switch
        {
            FuncCliCommand command => command.GetWorkloadRequirement(result),
            FuncRootCommand when result.Action is VersionOptionAction => WorkloadRequirement.None,
            FuncRootCommand => WorkloadRequirement.IfInstalled,
            _ => WorkloadRequirement.Required,
        };
    }

    /// <summary>
    /// Creates a parser configuration that reuses each response file's expansion, so every parse in one invocation
    /// sees the same tokens even if the file changes in between.
    /// </summary>
    internal static ParserConfiguration CreateInvocationConfiguration()
    {
        ParserConfiguration configuration = new() { EnablePosixBundling = false };
        TryReplaceToken replaceToken = configuration.ResponseFileTokenReplacer!;
        var replacements = new Dictionary<string, (bool Success, IReadOnlyList<string>? Tokens, string? Error)>(StringComparer.Ordinal);

        configuration.ResponseFileTokenReplacer = (string token, out IReadOnlyList<string>? tokens, out string? error) =>
        {
            if (!replacements.TryGetValue(token, out (bool Success, IReadOnlyList<string>? Tokens, string? Error) replacement))
            {
                bool success = replaceToken(token, out tokens, out error);
                replacements.Add(token, (success, tokens, error));
                return success;
            }

            (bool replaced, tokens, error) = replacement;
            return replaced;
        };

        return configuration;
    }

    /// <summary>
    /// Parses CLI arguments and validates command-specific parse details.
    /// </summary>
    public static ParseResult Parse(RootCommand rootCommand, string[] arguments, ParserConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(rootCommand);
        ArgumentNullException.ThrowIfNull(arguments);

        // Preserve inline values before System.CommandLine splits them.
        List<string> originalTokens = [.. arguments];
        // TODO: Validate inline Boolean options originating in response files.
        configuration ??= new() { EnablePosixBundling = false };

        ParseResult result = rootCommand.Parse(arguments, configuration);
        result = ReparseNewTemplateRoute(rootCommand, result, originalTokens, configuration);
        result = ValidateOptionLikeArguments(rootCommand, result, originalTokens, configuration);
        if (result.CommandResult.Command is FuncCliCommand command && ReferenceEquals(result.Action, command.Action))
        {
            command.ValidateParseResult(result, originalTokens);
        }

        return result;
    }

    private static ParseResult ValidateOptionLikeArguments(
        RootCommand rootCommand,
        ParseResult parseResult,
        IReadOnlyList<string> originalTokens,
        ParserConfiguration configuration)
    {
        if (parseResult.Errors.Count > 0
            || parseResult.CommandResult.Command is not FuncCliCommand command
            || !ReferenceEquals(parseResult.Action, command.Action)
            || !command.TreatUnmatchedTokensAsErrors
            || command is TemplateCommand)
        {
            return parseResult;
        }

        List<(Argument Argument, int Index, Token Token)> optionLikeArguments = [];
        foreach (ArgumentResult argumentResult in parseResult.CommandResult.Children.OfType<ArgumentResult>())
        {
            for (int index = 0; index < argumentResult.Tokens.Count; index++)
            {
                Token token = argumentResult.Tokens[index];
                if (token.Value.Length > 1 && token.Value[0] == '-'
                    && !IsNegativeNumericValue(argumentResult.Argument, token.Value))
                {
                    optionLikeArguments.Add((argumentResult.Argument, index, token));
                }
            }
        }

        if (optionLikeArguments.Count == 0)
        {
            return parseResult;
        }

        HashSet<Token> candidateTokens = [with(ReferenceEqualityComparer.Instance)];
        candidateTokens.UnionWith(optionLikeArguments.Select(candidate => candidate.Token));

        HashSet<Token> tokensBeforeTerminator = [with(ReferenceEqualityComparer.Instance)];
        bool afterTerminator = false;
        foreach (Token token in parseResult.Tokens)
        {
            if (token.Type == TokenType.DoubleDash)
            {
                afterTerminator = true;
            }
            else if (!afterTerminator && candidateTokens.Contains(token))
            {
                tokensBeforeTerminator.Add(token);
            }
        }

        if (tokensBeforeTerminator.Count == 0)
        {
            return parseResult;
        }

        HashSet<string> optionNames = [];
        for (Command? current = command; current is not null;
            current = current.Parents.OfType<Command>().FirstOrDefault())
        {
            foreach (Option option in current.Options.Where(option => ReferenceEquals(current, command) || option.Recursive))
            {
                optionNames.Add(option.Name);
                optionNames.UnionWith(option.Aliases);
            }
        }

        Dictionary<Argument, List<(int Index, string Value, string Name)>> invalidArguments = [];
        foreach ((Argument argument, int index, Token token) in optionLikeArguments)
        {
            if (!tokensBeforeTerminator.Contains(token) || IsKnownOption(token.Value, optionNames))
            {
                continue;
            }

            int valueSeparator = token.Value.IndexOfAny(['=', ':']);
            string optionName = valueSeparator < 0 ? token.Value : token.Value[..valueSeparator];
            if (!invalidArguments.TryGetValue(argument, out List<(int, string, string)>? invalidTokens))
            {
                invalidTokens = [];
                invalidArguments.Add(argument, invalidTokens);
            }

            invalidTokens.Add((index, token.Value, optionName));
        }

        if (invalidArguments.Count == 0)
        {
            return parseResult;
        }

        // Add errors during parsing so System.CommandLine selects its parse-error action and renders usage.
        List<(Argument Argument, Action<ArgumentResult> Validator)> validators = [];
        foreach ((Argument argument, List<(int Index, string Value, string Name)> invalidTokens) in invalidArguments)
        {
            Action<ArgumentResult> validator = result =>
            {
                foreach ((int index, string value, string name) in invalidTokens)
                {
                    if (index < result.Tokens.Count && result.Tokens[index].Value == value)
                    {
                        result.AddError($"Unrecognized option '{name}'.");
                    }
                }
            };

            argument.Validators.Add(validator);
            validators.Add((argument, validator));
        }

        try
        {
            return rootCommand.Parse(originalTokens, configuration);
        }
        finally
        {
            foreach ((Argument argument, Action<ArgumentResult> validator) in validators)
            {
                argument.Validators.Remove(validator);
            }
        }
    }

    private static bool IsKnownOption(string token, IReadOnlySet<string> optionNames)
    {
        int valueSeparator = token.IndexOfAny(['=', ':']);
        string optionName = valueSeparator < 0 ? token : token[..valueSeparator];
        return optionNames.Contains(optionName);
    }

    private static bool IsNegativeNumericValue(Argument argument, string value)
    {
        Type type = argument.ValueType;
        if (type != typeof(sbyte) && type != typeof(short) && type != typeof(int)
            && type != typeof(long) && type != typeof(float) && type != typeof(double)
            && type != typeof(decimal))
        {
            return false;
        }

        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    /// <summary>
    /// Re-parses <c>azfunc new</c> because System.CommandLine does not yet know per-template options and may mistake
    /// <c>list</c> in <c>azfunc new http --auth-level list</c> for the <c>list</c> subcommand.
    /// </summary>
    private static ParseResult ReparseNewTemplateRoute(
        RootCommand rootCommand,
        ParseResult parseResult,
        IReadOnlyList<string> originalTokens,
        ParserConfiguration configuration)
    {
        NewCommand? newCommand = FindNewCommand(parseResult);
        // FindNewCommand walks the resolved command's parent chain. Reparse only when parsing selected a
        // descendant of `new`; if `new` itself was selected, there is no subcommand dispatch to correct.
        if (newCommand is null || ReferenceEquals(parseResult.CommandResult.Command, newCommand))
        {
            return parseResult;
        }

        int commandTokenIndex = -1;
        for (int index = 0; index < parseResult.Tokens.Count; index++)
        {
            Token token = parseResult.Tokens[index];
            if (token.Type == TokenType.Command && token.Value.Equals(newCommand.Name, StringComparison.OrdinalIgnoreCase))
            {
                commandTokenIndex = index;
                break;
            }
        }

        int firstArgumentIndex = commandTokenIndex + 1;
        // A child named by the first token is the intended route. A later child match may instead be a
        // template option value, so retry without the child commands.
        if (commandTokenIndex < 0 || firstArgumentIndex >= parseResult.Tokens.Count
            || newCommand.Subcommands.Any(subcommand => subcommand.Name.Equals(
                parseResult.Tokens[firstArgumentIndex].Value, StringComparison.OrdinalIgnoreCase)))
        {
            return parseResult;
        }

        // Revisit a FuncCliCommand reparse hook if more commands need bespoke parse handling.
        // System.CommandLine can select a child command after a template-owned option it cannot parse.
        Command[] subcommands = [.. newCommand.Subcommands];
        newCommand.Subcommands.Clear();
        try
        {
            return rootCommand.Parse([.. originalTokens], configuration);
        }
        finally
        {
            foreach (Command subcommand in subcommands)
            {
                newCommand.Subcommands.Add(subcommand);
            }
        }
    }

    private static NewCommand? FindNewCommand(ParseResult parseResult)
    {
        for (Command? command = parseResult.CommandResult.Command; command is not null;
            command = command.Parents.OfType<Command>().FirstOrDefault())
        {
            if (command is NewCommand newCommand)
            {
                return newCommand;
            }
        }

        return null;
    }

    /// <summary>
    /// Creates and configures the root CLI command, resolving all
    /// <see cref="FuncCliCommand"/> services from <paramref name="services"/>.
    /// </summary>
    public static FuncRootCommand CreateCommand(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        IInteractionService interaction = services.GetRequiredService<IInteractionService>();
        var rootCommand = new FuncRootCommand();
        VersionCommand versionCommand = services.GetRequiredService<VersionCommand>();
        ICliVersionProvider versionProvider = services.GetRequiredService<ICliVersionProvider>();

        // HelpCommand needs the constructed root, so it can't be DI-resolved
        // ahead of the root. Built inline and added first.
        var helpCommand = new HelpCommand(interaction, rootCommand, versionProvider);
        rootCommand.Subcommands.Add(helpCommand);

        var allCommands = services.GetServices<FuncCliCommand>().ToList();

        // Defensive: every FuncCliCommand resolved from DI must be either a
        // built-in or an ExternalCommand (workload-contributed). Anything
        // else is a CLI bug — fail fast at startup so it's caught in tests
        // rather than producing untraceable workload commands.
        foreach (FuncCliCommand? command in allCommands)
        {
            if (command is not IBuiltInCommand && command is not ExternalCommand)
            {
                throw new InvalidOperationException(
                    $"Top-level command '{command.GetType().FullName}' (name: '{command.Name}') is registered " +
                    "as a FuncCliCommand but is neither IBuiltInCommand nor ExternalCommand. " +
                    "Built-in commands must implement IBuiltInCommand; workload commands must be registered " +
                    "through FunctionsCliBuilder.RegisterCommand. This is a CLI bug.");
            }
        }

        // First pass: built-ins. Their names form the reserved set, plus
        // help (added above). Built-ins are trusted by construction — any
        // collision among them is a CLI bug, not a workload problem, so we
        // throw rather than skip.
        var reservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { helpCommand.Name };
        foreach (FuncCliCommand command in allCommands.OfType<IBuiltInCommand>().Cast<FuncCliCommand>())
        {
            if (!reservedNames.Add(command.Name))
            {
                throw new InvalidOperationException(
                    $"Two built-in commands share the name '{command.Name}'. This is a CLI bug.");
            }

            rootCommand.Subcommands.Add(command);
            if (command is StartCommand start)
            {
                // Recursive options are visible only after the command has a parent.
                start.BindStackOptions(services.GetServices<IStartHostOptionContributor>());
            }
        }

        // Second pass: workload-contributed commands. A command that
        // collides with a built-in is skipped (built-in wins). Two workload
        // commands colliding with each other are both skipped — picking one
        // would be non-deterministic from the user's perspective.
        var workloadCommands = allCommands.OfType<ExternalCommand>().ToList();
        var workloadNameGroups = workloadCommands
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (ExternalCommand? command in workloadCommands)
        {
            if (reservedNames.Contains(command.Name))
            {
                interaction.WriteWarning(
                    $"Workload '{command.Workload.PackageId}' tried to register top-level command " +
                    $"'{command.Name}', which is reserved by the CLI. This command was not loaded.");
                continue;
            }

            List<ExternalCommand> siblings = workloadNameGroups[command.Name];
            if (siblings.Count > 1)
            {
                string workloadList = string.Join(", ", siblings
                    .Select(c => $"'{c.Workload.PackageId}'")
                    .Distinct(StringComparer.Ordinal));
                interaction.WriteWarning(
                    $"Workloads {workloadList} all registered top-level command '{command.Name}'. "
                    + "All conflicting registrations were skipped. "
                    + $"Run `{Constants.CliName} workload uninstall <name>` to keep one.");
                continue;
            }

            rootCommand.Subcommands.Add(command);
        }

        ReplaceHelpAction(rootCommand, helpCommand);
        ReplaceVersionAction(rootCommand, versionCommand);
        ConfigureRootAction(rootCommand, helpCommand, versionCommand);

        return rootCommand;
    }

    private static void ReplaceHelpAction(FuncRootCommand rootCommand, HelpCommand helpCommand)
    {
        var spectreHelp = new SpectreHelpAction(helpCommand);

        SetHelpAction(rootCommand, spectreHelp);

        foreach (Command sub in rootCommand.Subcommands)
        {
            SetHelpAction(sub, spectreHelp);

            foreach (Command nested in sub.Subcommands)
            {
                SetHelpAction(nested, spectreHelp);
            }
        }
    }

    private static void ReplaceVersionAction(FuncRootCommand rootCommand, VersionCommand versionCommand)
    {
        rootCommand.Options.OfType<VersionOption>().Single().Action = new VersionOptionAction(versionCommand);
    }

    private static void SetHelpAction(Command command, SpectreHelpAction action)
    {
        HelpOption? helpOption = command.Options.OfType<HelpOption>().FirstOrDefault();
        helpOption?.Action = action;
    }

    private static void ConfigureRootAction(FuncRootCommand rootCommand, HelpCommand helpCommand, VersionCommand versionCommand)
    {
        rootCommand.SetAction(parseResult =>
        {
            if (parseResult.GetValue(rootCommand.VerboseOption))
            {
                return versionCommand.ExecuteDetailed();
            }

            return helpCommand.ShowGeneralHelp();
        });
    }
}
