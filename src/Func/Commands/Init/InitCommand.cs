// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands.Init;
using Azure.Functions.Cli.Commands.Templating;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Initializes or adopts an Azure Functions project using installed templates.
/// </summary>
/// <remarks>
/// Uses the stack's default template for creation. Existing projects can be adopted or completed without overwriting files.
/// </remarks>
internal sealed class InitCommand : TemplateCommand
{
    public Option<string?> StackOption { get; } = new("--stack", "-s");

    public Option<string?> NameOption { get; } = new("--name", "-n")
    {
        Description = "The name of the Function App project"
    };

    public Option<string?> LanguageOption { get; } = new("--language", "-l");

    public Option<AllowRunScripts?> AllowScriptsOption { get; } = CreateAllowScriptsOption();

    public Option<bool> NonInteractiveOption { get; } = new("--non-interactive")
    {
        Description = "Refuse to prompt.",
    };

    public Option<bool> ForceOption { get; } = new("--force")
    {
        Description = "Reserved for future use.",
        Hidden = true,
    };

    private readonly TemplatedInitHandler _templatedInit;

    public InitCommand(TemplatedInitHandler templatedInit, IEnumerable<IProjectStack> stacks)
        : base("app", "Create, adopt, or repair an Azure Functions project.", addTemplateNameArgument: false)
    {
        _templatedInit = templatedInit ?? throw new ArgumentNullException(nameof(templatedInit));
        ArgumentNullException.ThrowIfNull(stacks);

        IReadOnlyList<IProjectStack> installed = stacks.ToList();
        StackOption.Description = BuildOptionDescription(
            "The stack to use", installed.Select(stack => stack.Descriptor.Identifier));
        LanguageOption.Description = BuildOptionDescription(
            "The programming language",
            installed.SelectMany(stack => stack.SupportedLanguages).Select(l => l.LanguageIdentifier));

        Options.Add(StackOption);
        Options.Add(NameOption);
        Options.Add(LanguageOption);
        Options.Add(AllowScriptsOption);
        Options.Add(NonInteractiveOption);
        Options.Add(ForceOption);
    }

    protected override string HelpFooterHint =>
        "To use a named project template, run `func new <template>`. " +
        "Run `func new list` to find installed templates of type 'project' and use a value from the Short names column. " +
        "Looking for more stacks? Run `func workload search --stack` to list installable stack workloads.";

    internal override void ValidateParseResult(ParseResult parseResult, IReadOnlyList<string> originalTokens)
    {
        if (!HasReservedForceOption(parseResult))
        {
            base.ValidateParseResult(parseResult, originalTokens);
        }
    }

    internal bool SkipsFirstRun(ParseResult parseResult)
        => parseResult.GetValue(NonInteractiveOption)
            || HasReservedForceOption(parseResult)
            || GetMisplacedParentInputError(parseResult) is not null
            || GetTemplateTokens(parseResult, []) is [var first, ..] && !first.StartsWith('-');

    protected override Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        if (HasReservedForceOption(parseResult))
        {
            throw new Common.GracefulException("The '--force' option of 'func new app' is reserved for future use.", isUserError: true);
        }

        if (GetMisplacedParentInputError(parseResult) is { } misplacedInput)
        {
            throw new Common.GracefulException(misplacedInput, isUserError: true);
        }

        if (GetInvalidBooleanValueError(parseResult) is { } booleanError)
        {
            throw new Common.GracefulException(booleanError, isUserError: true);
        }

        IReadOnlyList<string> tokens = GetTemplateTokens(parseResult, []);
        if (tokens is [var first, ..] && !first.StartsWith('-'))
        {
            throw new Common.GracefulException(
                $"'func new app' does not take a template name. Run 'func new create {first}' to use a named template.", isUserError: true);
        }

        return _templatedInit.RunAsync(new InitRequest(
            parseResult.GetValue(OutputOption)!,
            null,
            parseResult.GetValue(NameOption),
            parseResult.GetValue(StackOption),
            parseResult.GetValue(LanguageOption),
            parseResult.GetValue(AllowScriptsOption),
            GetReservedOptions([]),
            tokens,
            parseResult.GetValue(NonInteractiveOption)), cancellationToken);
    }

    private static string BuildOptionDescription(string description, IEnumerable<string> values)
    {
        string supported = string.Join(", ",
            values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
        return supported.Length == 0
            ? $"{description}. Set up a stack (`func setup --features <id>`) to see supported values."
            : $"{description}. Supported values: {supported}.";
    }
}
