// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// The template argument and options shared by <c>azfunc new</c> and <c>azfunc new create</c>.
/// </summary>
/// <remarks>
/// Each command owns its own instances so parse results stay unambiguous; both bind them into the same
/// <see cref="TemplateCreationRequest"/>.
/// </remarks>
internal sealed class TemplateCreationOptions
{
    public TemplateCreationOptions(string templateDescription)
    {
        // A '-'-prefixed token, which may be a template option, is never the template.
        // The argument accepts the whole run of argument tokens and passes the rest on in their original order.
        TemplateArgument = new("template")
        {
            Description = templateDescription,
            Arity = ArgumentArity.ZeroOrMore,
            CustomParser = result => IsMissingTemplateToken(result) ? null : result.Tokens[0].Value,
            Validators = { ValidateTemplate },
        };
    }

    public Argument<string?> TemplateArgument { get; }

    public Option<string?> NameOption { get; } = new("--name", "-n")
    {
        Description = "Project or function name.",
    };

    public Option<bool> ForceOption { get; } = new("--force")
    {
        Description = "Reserved for future use.",
        Hidden = true,
    };

    public Option<bool> NonInteractiveOption { get; } = new("--non-interactive")
    {
        Description = "Refuse to prompt.",
    };

    public Option<AllowRunScripts?> AllowScriptsOption { get; } = TemplateCommand.CreateAllowScriptsOption();

    public Option<string?> LanguageOption { get; } = new("--language", "-l")
    {
        Description = "Programming language for a project or the language of the existing project.",
    };

    public Option<string?> StackOption { get; } = new("--stack")
    {
        Description = "Stack to use when creating a project.",
    };

    public void AddTo(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        command.Arguments.Add(TemplateArgument);
        command.Options.Add(NameOption);
        command.Options.Add(ForceOption);
        command.Options.Add(NonInteractiveOption);
        command.Options.Add(AllowScriptsOption);
        command.Options.Add(LanguageOption);
        command.Options.Add(StackOption);
    }

    public TemplateCreationRequest Bind(ParseResult parseResult, WorkingDirectory output, IReadOnlyList<Option> reservedOptions)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(reservedOptions);

        return new(
            output,
            parseResult.GetValue(TemplateArgument)?.Trim(),
            parseResult.GetValue(NameOption),
            parseResult.GetValue(StackOption),
            parseResult.GetValue(LanguageOption),
            parseResult.GetValue(AllowScriptsOption),
            parseResult.GetValue(NonInteractiveOption),
            reservedOptions,
            TemplateCommand.GetTemplateTokens(parseResult, []));
    }

    private static bool IsMissingTemplateToken(ArgumentResult result)
        => result.Tokens.Count == 0 || result.Tokens[0].Value.StartsWith('-');

    private static void ValidateTemplate(ArgumentResult result)
    {
        result.OnlyTake(IsMissingTemplateToken(result) ? 0 : 1);
        if (result.Tokens.Count > 0 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
        {
            result.AddError("The template name cannot be empty.");
        }
    }
}
