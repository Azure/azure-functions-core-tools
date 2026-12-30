// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Hosting;

namespace Azure.Functions.Cli.Commands.New;

/// <summary>
/// Parent <c>azfunc new</c> command. Subcommands create projects and manage templates; <c>azfunc new &lt;template&gt;</c>
/// delegates to <see cref="NewCreateCommand"/>.
/// </summary>
/// <remarks>
/// Options this command does not own belong to the selected template and are bound once it is selected.
/// </remarks>
internal sealed class NewCommand : TemplateCommand, IBuiltInCommand
{
    private const string CommandDescription = "Create projects and functions or manage templates.";

    private readonly TemplateCreationOptions _options = new("Name of the template to run.");
    private readonly IInteractionService _interaction;
    private readonly NewCreateCommand _createCommand;
    private readonly NewOverview _overview;

    public NewCommand(
        IInteractionService interaction,
        NewOverview overview,
        NewAppCommand appCommand,
        NewCreateCommand createCommand,
        NewListCommand listCommand,
        NewSearchCommand searchCommand,
        NewDetailsCommand detailsCommand,
        NewInstallCommand installCommand,
        NewUninstallCommand uninstallCommand,
        NewUpdateCommand updateCommand)
        : base("new", CommandDescription, addTemplateNameArgument: false)
    {
        ArgumentNullException.ThrowIfNull(appCommand);
        ArgumentNullException.ThrowIfNull(listCommand);
        ArgumentNullException.ThrowIfNull(searchCommand);
        ArgumentNullException.ThrowIfNull(detailsCommand);
        ArgumentNullException.ThrowIfNull(installCommand);
        ArgumentNullException.ThrowIfNull(uninstallCommand);
        ArgumentNullException.ThrowIfNull(updateCommand);
        _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
        _createCommand = createCommand ?? throw new ArgumentNullException(nameof(createCommand));
        _overview = overview ?? throw new ArgumentNullException(nameof(overview));

        _options.AddTo(this);

        Subcommands.Add(appCommand);
        Subcommands.Add(createCommand);
        Subcommands.Add(listCommand);
        Subcommands.Add(searchCommand);
        Subcommands.Add(detailsCommand);
        Subcommands.Add(installCommand);
        Subcommands.Add(uninstallCommand);
        Subcommands.Add(updateCommand);
    }

    public new Argument<string?> TemplateArgument => _options.TemplateArgument;

    protected override string HelpFooterHint =>
        $"Run `{Constants.CliName} new list` to browse installed templates or `{Constants.CliName} new <template> --help` to see template options.";

    internal override void ValidateParseResult(ParseResult parseResult, IReadOnlyList<string> originalTokens)
    {
        if (!HasReservedForceOption(parseResult))
        {
            base.ValidateParseResult(parseResult, originalTokens);
        }
    }

    internal override async Task<int> ShowHelpAsync(ParseResult parseResult, HelpCommand help, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(parseResult.GetValue(TemplateArgument)))
        {
            return await base.ShowHelpAsync(parseResult, help, cancellationToken);
        }

        if (parseResult.Errors.Count > 0)
        {
            _interaction.WriteError(string.Join(Environment.NewLine, parseResult.Errors.Select(error => error.Message)));
            return 1;
        }

        if (GetMisplacedTemplateNameError(parseResult, _options.TemplateArgument) is { } misplacedTemplate)
        {
            _interaction.WriteError(misplacedTemplate);
            return 1;
        }

        return await _createCommand.ShowTemplateHelpAsync(this, Bind(parseResult), help, cancellationToken);
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        if (HasReservedForceOption(parseResult))
        {
            _interaction.WriteError($"The '--force' option of '{Constants.CliName} new' is reserved for future use.");
            return 1;
        }

        if (GetMisplacedTemplateNameError(parseResult, _options.TemplateArgument) is { } misplacedTemplate)
        {
            _interaction.WriteError(misplacedTemplate);
            return 1;
        }

        if (GetInvalidBooleanValueError(parseResult) is { } booleanError)
        {
            _interaction.WriteError(booleanError);
            return 1;
        }

        TemplateCreationRequest request = Bind(parseResult);
        if (IsBareInvocation(parseResult, request, allowedOption: OutputOption))
        {
            await base.ExecuteAsync(parseResult, cancellationToken);
            await _overview.RenderAdditionalFeaturesAsync([.. Subcommands.SelectMany(command => command.Aliases.Prepend(command.Name))],
                cancellationToken);
            return 0;
        }

        return await _createCommand.CreateAsync(request, cancellationToken);
    }

    private TemplateCreationRequest Bind(ParseResult parseResult)
        => _options.Bind(parseResult, parseResult.GetValue(OutputOption)!, GetReservedOptions([]));
}