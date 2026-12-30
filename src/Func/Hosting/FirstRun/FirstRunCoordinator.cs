// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using Azure.Functions.Cli.Commands.New;
using Azure.Functions.Cli.Commands.Setup;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Workloads.Catalog;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Hosting.FirstRun;

/// <summary>
/// Default coordinator. Skips quickly when this is clearly not the
/// user's first interactive command, otherwise prompts and delegates
/// to <see cref="ISetupRunner"/>. Once setup has been handled, also
/// surfaces a muted breadcrumb when the user previously declined but
/// still has no workloads installed.
/// </summary>
internal sealed class FirstRunCoordinator(
    IInteractionService interaction,
    IFirstRunStateStore stateStore,
    ISetupRunner setupRunner,
    IOptions<WorkloadCatalogOptions> catalogOptions) : IFirstRunCoordinator
{
    private const string PromptParagraph1 =
        $"Looks like this is your first time running {Constants.CliName}.";

    private const string PromptParagraph2 =
        "Azure Functions CLI uses workloads to install language stacks and the Functions host. "
        + $"Run `{Constants.CliName} setup` to choose a stack and install its development dependencies.";

    private const string PromptParagraph3 =
        $"You can also discover stack packages later with `{Constants.CliName} workload search --stack`.";

    private const string PromptMessage = $"Run `{Constants.CliName} setup` now?";

    private const string BreadcrumbHint =
        $"Tip: run `{Constants.CliName} setup` to install your dev environment and language stack dependencies.";

    // Top-level command segments that should not trigger the first-run prompt
    // or breadcrumb. We deliberately do NOT skip on "help" / "unknown" here:
    // those are what the resolver returns for a bare `azfunc` invocation, which
    // is the canonical first-run trigger. Explicit `--help`/`-h` invocations
    // are handled by the token check below. "version" stays because it only
    // arises from `azfunc --verbose` with no subcommand, which is a CLI-
    // inspection gesture, not a real first command. "update" must inspect its
    // installation metadata before any setup activity. "workload" covers every
    // `azfunc workload ...` subcommand: a user reaching for those is already
    // managing their setup directly. Only the default `new app` flow can
    // prompt for setup; other template commands provide their own guidance.
    private static readonly HashSet<string> _skippedRootCommands =
        [with(StringComparer.OrdinalIgnoreCase), "init", "new", "setup", "update", "version", "workload"];

    private static readonly HashSet<string> _skippedTokens =
        [with(StringComparer.OrdinalIgnoreCase), "--help", "-h", "-?", "/?", "--version", "-v"];

    // CommandNameResolver returns these when the user didn't actually type a
    // command name: "help" for bare `azfunc`, "version" for `azfunc --verbose`,
    // "unknown" when the parse failed. We still want to prompt + run setup in
    // those cases, but the post-setup "Re-run `azfunc <name>`" hint doesn't make
    // sense (re-run what?), so we short-circuit with a generic message instead.
    private static readonly HashSet<string> _commandNameSentinels =
        [with(StringComparer.OrdinalIgnoreCase), "help", "version", "unknown"];

    private readonly IInteractionService _interaction = interaction ?? throw new ArgumentNullException(nameof(interaction));
    private readonly IFirstRunStateStore _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
    private readonly ISetupRunner _setupRunner = setupRunner ?? throw new ArgumentNullException(nameof(setupRunner));
    private readonly WorkloadCatalogOptions _catalogOptions = catalogOptions?.Value ?? throw new ArgumentNullException(nameof(catalogOptions));

    public async Task<int?> EnsureFirstRunPromptedAsync(string commandName, ParseResult parseResult, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parseResult);

        if (!_interaction.IsInteractive)
        {
            // Don't pester the user in CI / piped scenarios, and don't mark
            // the marker either: they may run interactively next time.
            return null;
        }

        if (IsSkipped(commandName, parseResult))
        {
            return null;
        }

        FirstRunState state = await _stateStore.GetStateAsync(cancellationToken);

        switch (state)
        {
            case FirstRunState.WorkloadsInstalled:
                return null;

            case FirstRunState.MarkerWithoutWorkloads:
                _interaction.WriteHint(BreadcrumbHint);
                return null;

            case FirstRunState.NeverPrompted:
                return await HandleFirstRunAsync(commandName, cancellationToken);

            default:
                return null;
        }
    }

    private static bool IsSkipped(string commandName, ParseResult parseResult)
    {
        // A bare invocation has the telemetry name "help" too, but only the
        // explicit help command must stay entirely outside setup and discovery.
        if (string.Equals(parseResult.CommandResult.Command.Name, "help", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(commandName))
        {
            int spaceIndex = commandName.IndexOf(' ');
            string rootSegment = spaceIndex < 0 ? commandName : commandName[..spaceIndex];
            bool skips = parseResult.CommandResult.Command is NewAppCommand app
                ? app.SkipsFirstRun(parseResult)
                : _skippedRootCommands.Contains(rootSegment);
            if (skips)
            {
                return true;
            }
        }

        foreach (System.CommandLine.Parsing.Token token in parseResult.Tokens)
        {
            if (_skippedTokens.Contains(token.Value))
            {
                return true;
            }
        }

        // Bare `azfunc` (no tokens) is the canonical first-run trigger and
        // must always be considered, even if the parser produced a
        // "Required command was not provided" error. For any other parse
        // error (typo, bad option), stay quiet until the user fixes their
        // command line.
        bool isBareInvocation = parseResult.Tokens.Count == 0;
        if (!isBareInvocation && parseResult.Errors.Count > 0)
        {
            return true;
        }

        return false;
    }

    private async Task<int?> HandleFirstRunAsync(string commandName, CancellationToken cancellationToken)
    {
        _interaction.WriteBlankLine();
        _interaction.WriteLine(PromptParagraph1);
        _interaction.WriteBlankLine();
        _interaction.WriteLine(PromptParagraph2);
        _interaction.WriteBlankLine();
        _interaction.WriteLine(PromptParagraph3);
        _interaction.WriteBlankLine();

        bool runSetup;
        try
        {
            runSetup = await _interaction.ConfirmAsync(PromptMessage, defaultValue: true, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C at the prompt = "stop pestering me". Write the marker
            // so we don't ask again next time, then propagate the cancel.
            // Use None: the inbound token is already cancelled, and the
            // intent here is precisely to persist *despite* cancellation.
            await TryMarkCompleteAsync(CancellationToken.None);
            throw;
        }

        bool setupRan = false;
        if (runSetup)
        {
            setupRan = await RunSetupAsync(cancellationToken);
        }
        else
        {
            _interaction.WriteHint($"Skipping setup. Run `{Constants.CliName} setup` later when you're ready.");
        }

        await _stateStore.MarkCompleteAsync(cancellationToken);

        // After a successful setup we always short-circuit the user's original
        // command. The workload loader snapshots templates/bundles/host metadata
        // at host build time, so anything the user typed (init, run,
        // start, ...) is operating against the pre-install view
        // and would either fail outright ("no project here") or silently use
        // stale metadata. Asking them to re-run is the only safe answer until
        // we add an in-process reload.
        //
        // "help" (bare `azfunc`), "version" (`azfunc --verbose`), and "unknown"
        // (parse error) aren't real commands the user typed, so the generic
        // "setup complete" line is enough; we don't want to print
        // "Re-run `azfunc help`".
        if (setupRan)
        {
            _interaction.WriteBlankLine();
            if (string.IsNullOrEmpty(commandName) || _commandNameSentinels.Contains(commandName))
            {
                _interaction.WriteHint($"Setup complete. Run `{Constants.CliName} <command>` to use the new stacks.");
            }
            else
            {
                _interaction.WriteHint($"Setup complete. Re-run `{Constants.CliName} {commandName.ToLowerInvariant()}` to use the new stacks.");
            }

            return 0;
        }

        return null;
    }

    private async Task<bool> RunSetupAsync(CancellationToken cancellationToken)
    {
        var options = new SetupCommandOptions(
            WorkingDirectory: new DirectoryInfo(Environment.CurrentDirectory),
            Features: [],
            ProfileNames: [],
            Source: null,
            InstallPolicy: SetupInstallPolicy.LatestCompatible,
            IncludePrerelease: _catalogOptions.IncludePrerelease,
            NonInteractive: false,
            AssumeYes: false,
            Check: false,
            OutputMode: SetupOutputMode.Plain);

        try
        {
            SetupRunResult result = await _setupRunner.RunAsync(options, cancellationToken);
            return result.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Surface the failure but don't block the user's original
            // command: they explicitly asked us to try setup, and the
            // command they typed may still succeed (or fail with its own
            // clearer error).
            _interaction.WriteWarning($"Setup did not complete: {DiagnosticUrlRedactor.RedactText(ex.Message)}");
            return false;
        }
    }

    private async Task TryMarkCompleteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _stateStore.MarkCompleteAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The user already cancelled; let the outer catch propagate
            // the original OCE.
        }
        catch (Exception)
        {
            // Failing to mark on a cancel path is a minor nuisance (one
            // extra prompt next time), not worth surfacing on top of the
            // cancellation the user just triggered.
        }
    }
}
