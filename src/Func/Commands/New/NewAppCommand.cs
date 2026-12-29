// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Templates.Engine;
using Azure.Functions.Cli.Templates.PostActions;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// Initializes or adopts an Azure Functions project using installed templates.
/// </summary>
/// <remarks>
/// Uses the stack's default template for creation. Existing projects can be adopted or completed without overwriting files.
/// </remarks>
internal sealed class NewAppCommand : TemplateCommand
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
        Description = "Run without interactive prompts; fail if required input is missing.",
    };

    public Option<bool> ForceOption { get; } = new("--force")
    {
        Description = "Reserved for future use.",
        Hidden = true,
    };

    private readonly NewAppTemplateHandler _appTemplateHandler;

    public NewAppCommand(NewAppTemplateHandler appTemplateHandler, IEnumerable<IProjectStack> stacks)
        : base("app", "Create, adopt, or repair an Azure Functions project.", addTemplateNameArgument: false)
    {
        _appTemplateHandler = appTemplateHandler ?? throw new ArgumentNullException(nameof(appTemplateHandler));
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
        $"Run `{Constants.CliName} new app --language <language> --help` to see the default project template's options. "
        + $"To use a named project template, run `{Constants.CliName} new <template>`. "
        + $"Run `{Constants.CliName} new list` to find installed templates of type 'project' and use a value from the Short names column. "
        + $"Looking for more stacks? Run `{Constants.CliName} workload search --stack` to list installable stack workloads.";

    internal override void ValidateParseResult(ParseResult parseResult, IReadOnlyList<string> originalTokens)
    {
        if (!HasReservedForceOption(parseResult))
        {
            base.ValidateParseResult(parseResult, originalTokens);
        }
    }

    internal override async Task<int> ShowHelpAsync(ParseResult parseResult, HelpCommand help, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(help);

        (bool selected, FuncTemplateInfo? template) = await _appTemplateHandler.GetDefaultTemplateForHelpAsync(
            parseResult.GetValue(OutputOption)!,
            parseResult.GetValue(StackOption),
            parseResult.GetValue(LanguageOption),
            parseResult.GetValue(NameOption),
            cancellationToken);
        if (!selected)
        {
            return await base.ShowHelpAsync(parseResult, help, cancellationToken);
        }

        if (template is null)
        {
            return 1;
        }

        IReadOnlyList<Option> generalOptions = GetReservedOptions([]);
        IEnumerable<Option> templateOptions;
        try
        {
            templateOptions = TemplateArgumentBinder.CreateOptions(template, generalOptions).Keys;
        }
        catch (InvalidOperationException ex)
        {
            throw new Common.GracefulException(ex.Message, isUserError: true);
        }

        help.RenderTemplateHelp(this, template, null, generalOptions, templateOptions);
        return 0;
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
            throw new Common.GracefulException($"The '--force' option of '{Constants.CliName} new app' is reserved for future use.", isUserError: true);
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
                $"'{Constants.CliName} new app' does not take a template name. Run '{Constants.CliName} new create {first}' to use a named template.", isUserError: true);
        }

        return _appTemplateHandler.RunAsync(new NewAppRequest(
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
            ? $"{description}. Set up a stack (`{Constants.CliName} setup --features <id>`) to see supported values."
            : $"{description}. Supported values: {supported}.";
    }
}
