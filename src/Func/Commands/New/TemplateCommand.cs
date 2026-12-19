// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.IO;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;
using Microsoft.TemplateEngine.Abstractions.Constraints;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// Base class for commands that accept options authored by an installed template.
/// </summary>
/// <remarks>
/// The optional template name precedes template-authored options. The output directory defaults to the current directory.
/// Template-authored options are only known after a template is selected, so unmatched tokens are not parse errors
/// for these commands. The command binds the remaining tokens against the selected template and rejects leftovers.
/// </remarks>
internal abstract class TemplateCommand : FuncCliCommand
{
    public Argument<string?> TemplateArgument { get; } = new("template-name")
    {
        Description = "The short name of the template to use.",
        // Keep unknown template options and their values together for the selected template.
        Arity = ArgumentArity.ZeroOrMore,
        CustomParser = ParseTemplateName,
    };

    public OutputOption OutputOption { get; } = new();

    /// <summary>
    /// Creates the command with <see cref="OutputOption"/>. A command that declares its own template argument passes
    /// <see langword="false"/> for <paramref name="addTemplateNameArgument"/>, so it has no
    /// <see cref="TemplateArgument"/>.
    /// </summary>
    protected TemplateCommand(string name, string description, bool addTemplateNameArgument = true)
        : base(name, description)
    {
        TreatUnmatchedTokensAsErrors = false;
        if (addTemplateNameArgument)
        {
            TemplateArgument.Validators.Add(ValidateTemplateArgument);
            Arguments.Add(TemplateArgument);
        }

        Options.Add(OutputOption);
    }

    /// <summary>
    /// Parser configuration for re-parsing tokens this command's parse already produced. Response files were expanded
    /// by that parse and are not expanded again.
    /// </summary>
    protected internal static ParserConfiguration TokenParserConfiguration { get; } = new()
    {
        EnablePosixBundling = false,
        ResponseFileTokenReplacer = null,
    };

    internal static string DescribeConstraintFailure(FuncTemplateInfo template, TemplateConstraintResult failure)
    {
        string? guidance = failure.CallToAction;
        if (string.IsNullOrWhiteSpace(guidance) && failure.EvaluationStatus == TemplateConstraintResult.Status.NotEvaluated)
        {
            guidance = "Report this to the template author.";
        }

        return $"Template '{template.Identity}': {failure.ConstraintType} ({failure.EvaluationStatus}): " +
            failure.LocalizedErrorMessage + (string.IsNullOrWhiteSpace(guidance) ? string.Empty : $" {guidance}");
    }

    /// <summary>
    /// Reads the stack's attributes from the existing files in <paramref name="projectDirectory"/> on every call and
    /// validates them against the shared attribute rules. Nothing is changed or saved; attributes the stack can't
    /// determine are left out.
    /// </summary>
    /// <exception cref="ProjectAttributeResolutionException">
    /// The stack can't read its project files, or it returns an invalid or duplicate attribute. The message is ready
    /// to show.
    /// </exception>
    internal static async Task<IReadOnlyDictionary<string, string>> ReadValidatedProjectAttributesAsync(
        IProjectStack stack, IDirectory projectDirectory, CancellationToken cancellationToken)
    {
        IEnumerable<KeyValuePair<string, string>> attributes;
        try
        {
            attributes = await stack.ReadProjectAttributesAsync(projectDirectory, cancellationToken);
        }
        catch (ProjectAttributeResolutionException ex)
        {
            throw new ProjectAttributeResolutionException(
                $"Could not detect project attributes in '{projectDirectory.FullName}': {ex.Message}", ex);
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return StackAttributeRules.Validate(attributes, $"stack '{stack.Descriptor.Identifier}'");
        }
        catch (ArgumentException ex) when (ex is not ArgumentNullException)
        {
            throw new ProjectAttributeResolutionException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Returns, in command-line order, the tokens after this command that were not consumed by its options, its
    /// arguments, or inherited recursive options.
    /// </summary>
    /// <param name="parseResult">The parse result for this command.</param>
    /// <param name="passThroughOptions">
    /// Options whose tokens are returned as if they were unmatched, so the selected template owns them.
    /// </param>
    protected internal static IReadOnlyList<string> GetTemplateTokens(ParseResult parseResult,
        IReadOnlyCollection<Option> passThroughOptions)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        ArgumentNullException.ThrowIfNull(passThroughOptions);

        return [.. GetUnconsumedTokenIndexes(parseResult, passThroughOptions)
            .Select(index => parseResult.Tokens[index].Value)];
    }

    /// <summary>
    /// Returns a diagnostic when a token the parse left unconsumed is a value System.CommandLine rejected for
    /// the Boolean option immediately before it, such as <c>--flag=value</c>; otherwise <see langword="null"/>.
    /// </summary>
    /// <param name="parseResult">The parse result for a command whose options include the Boolean option.</param>
    protected internal static string? GetInvalidBooleanValueError(ParseResult parseResult)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        // Template-owned tokens can precede the rejected value; inspect it before stripping built-in options.
        foreach (int index in GetUnconsumedTokenIndexes(parseResult, []))
        {
            if (index == 0)
            {
                continue;
            }

            Token value = parseResult.Tokens[index];
            Token previous = parseResult.Tokens[index - 1];
            if (value.Type == TokenType.Argument && !value.Value.StartsWith('-') && previous.Type == TokenType.Option
                && parseResult.CommandResult.Command.Options.Any(option => option.ValueType == typeof(bool)
                    && (option.Name == previous.Value || option.Aliases.Contains(previous.Value))))
            {
                return $"Invalid value '{value.Value}' for option '{previous.Value}'. Expected 'true' or 'false'.";
            }
        }

        return null;
    }

    protected static bool HasReservedForceOption(ParseResult parseResult)
        => parseResult.Tokens.Any(token => token.Type == TokenType.Option && token.Value == "--force");

    private protected static bool IsBareInvocation(ParseResult parseResult, TemplateCreationRequest request, Option? allowedOption = null)
        => request.Template is null && request.TemplateTokens.Count == 0
            && !parseResult.CommandResult.Command.Options.Any(option => option != allowedOption && !option.Recursive
                && parseResult.GetResult(option) is { Implicit: false });

    protected static string? GetMisplacedTemplateNameError(ParseResult parseResult, Argument<string?> templateArgument)
    {
        if (parseResult.GetResult(templateArgument) is not { Tokens.Count: > 0 } argumentResult)
        {
            return null;
        }

        Command command = parseResult.CommandResult.Command;
        int commandTokenIndex = -1;
        for (int index = 0; index < parseResult.Tokens.Count; index++)
        {
            Token token = parseResult.Tokens[index];
            if (token == parseResult.CommandResult.IdentifierToken)
            {
                commandTokenIndex = index;
                break;
            }
        }

        // Parsing a command directly omits its identifier from the token list.
        int firstArgumentIndex = commandTokenIndex + 1;
        if (firstArgumentIndex < parseResult.Tokens.Count
            && parseResult.Tokens[firstArgumentIndex] == argumentResult.Tokens[0])
        {
            return null;
        }

        return GetMisplacedInputError(GetCommandPath(command));
    }

    protected string? GetMisplacedParentInputError(ParseResult parseResult)
    {
        if (Parents.OfType<TemplateCommand>().FirstOrDefault() is not { } parent)
        {
            return null;
        }

        foreach (Option option in parent.Options.Where(option => !option.Recursive))
        {
            if (parseResult.GetResult(option) is { Implicit: false })
            {
                return GetMisplacedInputError(GetCommandPath(parent));
            }
        }

        return parent.Arguments.Any(argument => parseResult.GetResult(argument) is { Tokens.Count: > 0 })
            ? GetMisplacedInputError(GetCommandPath(parent))
            : null;
    }

    private static string GetCommandPath(Command command)
    {
        List<string> names = [];
        for (Command? current = command; current is TemplateCommand; current = current.Parents.OfType<Command>().FirstOrDefault())
        {
            names.Insert(0, current.Name);
        }

        return $"{Constants.CliName} {string.Join(' ', names)}";
    }

    private static string GetMisplacedInputError(string commandPath)
        => $"The subcommand or template name must immediately follow '{commandPath}'.";

    internal override void ValidateParseResult(ParseResult parseResult, IReadOnlyList<string> originalTokens)
    {
        IReadOnlyList<Option> options = GetReservedOptions([]);
        foreach (string token in originalTokens)
        {
            if (token == "--")
            {
                break;
            }

            int separator = token.IndexOfAny(['=', ':']);
            if (separator < 0)
            {
                continue;
            }

            string name = token[..separator];
            Option? option = options.FirstOrDefault(candidate => candidate.ValueType == typeof(bool)
                && (candidate.Name == name || candidate.Aliases.Contains(name)));
            if (option is not null && parseResult.GetResult(option) is not null
                && !bool.TryParse(token.AsSpan(separator + 1), out _))
            {
                throw new CommandParsingException(
                    $"Invalid value '{token[(separator + 1)..]}' for option '{name}'. Expected 'true' or 'false'.");
            }
        }
    }

    private static string? ParseTemplateName(ArgumentResult result)
        => result.Tokens.Count == 0 || result.Tokens[0].Value.StartsWith('-')
            ? null
            : result.Tokens[0].Value;

    private static void ValidateTemplateArgument(ArgumentResult result)
    {
        if (result.Tokens.Count > 0)
        {
            result.OnlyTake(result.Tokens[0].Value.StartsWith('-') ? 0 : 1);
            if (result.Tokens.Count > 0 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
            {
                result.AddError("The template name cannot be empty.");
            }
        }
    }

    // Indexes into ParseResult.Tokens, in command-line order, of the tokens after this command that no option,
    // argument, or inherited recursive option consumed.
    private static IEnumerable<int> GetUnconsumedTokenIndexes(ParseResult parseResult,
        IReadOnlyCollection<Option> passThroughOptions)
    {
        HashSet<Token> consumed = [with(ReferenceEqualityComparer.Instance)];
        foreach (SymbolResult child in parseResult.CommandResult.Children)
        {
            if (child is OptionResult optionResult && !passThroughOptions.Contains(optionResult.Option))
            {
                if (optionResult.IdentifierToken is { } identifier)
                {
                    consumed.Add(identifier);
                }

                consumed.UnionWith(optionResult.Tokens);
            }
            else if (child is ArgumentResult argumentResult)
            {
                consumed.UnionWith(argumentResult.Tokens);
            }
        }

        HashSet<string> consumedOptionNames = [with(StringComparer.Ordinal)];
        foreach (OptionResult optionResult in parseResult.CommandResult.Children.OfType<OptionResult>())
        {
            if (!passThroughOptions.Contains(optionResult.Option))
            {
                consumedOptionNames.Add(optionResult.Option.Name);
                consumedOptionNames.UnionWith(optionResult.Option.Aliases);
            }
        }

        int commandTokenIndex = -1;
        for (int index = 0; index < parseResult.Tokens.Count; index++)
        {
            if (parseResult.Tokens[index].Type == TokenType.Command)
            {
                commandTokenIndex = index;
            }
        }

        // Repeated identifiers of a non-template option are recorded once as the identifier token, so later
        // occurrences are excluded by option name.
        return Enumerable.Range(commandTokenIndex + 1, parseResult.Tokens.Count - commandTokenIndex - 1)
            .Where(index => parseResult.Tokens[index] is var token
                && !consumed.Contains(token)
                && !(token.Type == TokenType.Option && consumedOptionNames.Contains(token.Value)));
    }

    /// <summary>
    /// Creates the <c>--allow-scripts</c> option that sets the consent policy for template 'Run script' post actions.
    /// </summary>
    internal static Option<AllowRunScripts?> CreateAllowScriptsOption()
    {
        Option<AllowRunScripts?> option = new("--allow-scripts")
        {
            Description = "Allow template scripts: yes runs without asking, no skips, prompt asks before each script. " +
                "Defaults to prompt on interactive consoles and no otherwise.",
            HelpName = "yes|no|prompt",
        };
        option.AcceptOnlyFromAmong("yes", "no", "prompt");
        return option;
    }

    /// <summary>
    /// Returns the options a template may not redefine: this command's options, excluding
    /// <paramref name="templateOwnedOptions"/>, and recursive options inherited from parent commands.
    /// </summary>
    protected IReadOnlyList<Option> GetReservedOptions(IReadOnlyCollection<Option> templateOwnedOptions)
    {
        ArgumentNullException.ThrowIfNull(templateOwnedOptions);

        List<Option> options = [.. Options.Where(option => !templateOwnedOptions.Contains(option))];
        for (Command? parent = Parents.OfType<Command>().FirstOrDefault(); parent is not null;
            parent = parent.Parents.OfType<Command>().FirstOrDefault())
        {
            options.AddRange(parent.Options.Where(option => option.Recursive));
        }

        return options;
    }
}
