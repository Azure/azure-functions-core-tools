// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Azure.Functions.Cli;
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Commands.Start;
using Azure.Functions.Cli.Commands.Start.Azurite.Launching;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Theme;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Hosting.FirstRun;
using Azure.Functions.Cli.Telemetry;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

if ((OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
    && args is [UnixAzuriteSupervisor.InvocationArgument, string executable, .. string[] childArguments])
{
    using Stream owner = System.Console.OpenStandardInput();
    using Stream stdout = System.Console.OpenStandardOutput();
    using Stream stderr = System.Console.OpenStandardError();
    return await new UnixAzuriteSupervisor().RunAsync(executable, childArguments, owner, stdout, stderr, CancellationToken.None);
}

// Force UTF-8 stdout so glyphs like →, ●, ✗, ◉ render correctly on Windows
// consoles (which default to OEM/ANSI code pages that map them to '?').
// Safe on non-Windows platforms: the runtime is already UTF-8 there, this is
// effectively a no-op. Some legacy terminals throw on Out/Error encoding
// changes (e.g., redirected to a pipe that doesn't allow it), so guard.
try
{
    System.Console.OutputEncoding = System.Text.Encoding.UTF8;
}
catch (System.IO.IOException)
{
    // Output isn't a real console (e.g., closed handle) — proceed regardless.
}

DefaultTheme theme = new();
SpectreInteractionService interaction = new(theme);
UnexpectedErrorReporter unexpectedErrors = new(interaction);

// Wire cancellation to Ctrl+C / SIGTERM
// First Ctrl+C: graceful shutdown. Second Ctrl+C: force exit.
using var cts = new CancellationTokenSource();
ConsoleInterruptCoordinator interrupts = new(cts.Cancel, Environment.Exit);
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    interrupts.RequestStop();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) => interrupts.RestoreTerminal();

// Leave advisories disabled until the parsed command establishes its output contract.
Task<string?> versionCheckTask = Task.FromResult<string?>(null);
bool allowAdvisories = false;
string? jsonError = null;
bool jsonOutput = false;
bool reservesStandardOutput = false;

var stopwatch = Stopwatch.StartNew();
int exitCode = 0;

// Best-effort fallback for the metric tag when we fail before the parse
// resolves a command path (e.g. host startup blows up). The activity gets
// no `cli.command.name` tag at all in that window, but the metric needs a
// non-null value.
string commandName = "unknown";

using (Activity? activity = CliTelemetry.Trace.StartCommandActivity())
{
    FuncRootCommand? rootCommand = null;
    ParseResult? commandParseResult = null;
    try
    {
        string[] normalizedArgs = LegacyStartArgumentNormalizer.Normalize(args);
        using CliInvocation invocation = await CliInvocation.CreateAsync(interaction, interrupts, new WorkloadPathsOptions(),
            normalizedArgs, (builtInRoot, builtInParse) =>
            {
                // Keep a failure before activation, such as a busy workload home, in this command's output contract.
                rootCommand = builtInRoot;
                commandParseResult = builtInParse;
                if (builtInParse.CommandResult.Command is FuncCliCommand command && command.ReservesStandardOutput(builtInParse))
                {
                    reservesStandardOutput = true;
                    interaction.RedirectTextToStandardError();
                }
            }, cts.Token);
        IHost host = invocation.Host;
        await host.StartAsync(cts.Token);

        rootCommand = invocation.RootCommand;
        commandParseResult = invocation.ParseResult;

        commandName = CommandNameResolver.ResolveCommandName(commandParseResult, rootCommand);
        var selectedCommand = commandParseResult.CommandResult.Command as FuncCliCommand;
        jsonOutput = selectedCommand?.WritesJsonOutput(commandParseResult) is true;
        reservesStandardOutput = selectedCommand?.ReservesStandardOutput(commandParseResult) is true;
        if (reservesStandardOutput)
        {
            interaction.RedirectTextToStandardError();
        }

        allowAdvisories = !jsonOutput && !string.Equals(commandName, "update", StringComparison.OrdinalIgnoreCase)
            && selectedCommand?.SuppressAdvisories(commandParseResult) is not true;
        if (allowAdvisories)
        {
            versionCheckTask = VersionChecker.CheckForUpdateAsync(cts.Token);
        }

        activity?.SetCommandName(commandName);

        if (commandParseResult.Errors.Count > 0 && selectedCommand?.SuppressParseErrorHelp(commandParseResult) is true)
        {
            // The default parse-error action also prints human-readable help and typo suggestions on stdout.
            throw new CommandParsingException(
                string.Join(Environment.NewLine, commandParseResult.Errors.Select(error => error.Message)));
        }

        IFirstRunCoordinator firstRunCoordinator = host.Services.GetRequiredService<IFirstRunCoordinator>();
        int? firstRunExitCode = await firstRunCoordinator.EnsureFirstRunPromptedAsync(commandName, commandParseResult, cts.Token);
        if (firstRunExitCode is int firstRunResult)
        {
            exitCode = firstRunResult;
        }
        else
        {
            var config = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
            bool ownsTermination = selectedCommand?.OwnsProcessTermination(commandParseResult) is true;
            if (ownsTermination)
            {
                config.ProcessTerminationTimeout = null;
            }

            using PosixSignalRegistration? termination = ownsTermination
                ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
                {
                    context.Cancel = true;
                    interrupts.RequestStop(143);
                })
                : null;
            exitCode = await commandParseResult.InvokeAsync(config, cts.Token);
        }
    }
    catch (OperationCanceledException)
    {
        // SIGINT — not a failure to record on the activity.
        exitCode = 130;
        jsonError = "The operation was cancelled.";
    }
    catch (GracefulException ex)
    {
        activity?.Fail(ex);
        jsonError = DiagnosticUrlRedactor.RedactText(ex.Message);
        interaction.WriteError(jsonError);

        if (ex.VerboseMessage is not null
            && rootCommand is not null
            && commandParseResult?.GetValue(rootCommand.VerboseOption) is true)
        {
            interaction.WriteError(DiagnosticUrlRedactor.RedactText(ex.VerboseMessage));
        }

        exitCode = 1;
    }
    catch (Exception ex)
    {
        activity?.Fail(ex);
        jsonError = unexpectedErrors.Report(
            ex, rootCommand is not null && commandParseResult?.GetValue(rootCommand.VerboseOption) is true);
        exitCode = 1;
    }
    finally
    {
        stopwatch.Stop();
        CliTelemetry.Metric.RecordCommand(commandName, exitCode, stopwatch.ElapsedMilliseconds);
    }
} // activity disposed (and stopped) here, before host shutdown flushes

// Keep failure diagnostics on stderr and a single machine-readable outcome on stdout.
if (reservesStandardOutput && exitCode != 0)
{
    interaction.WriteJson(new Dictionary<string, object?>
    {
        ["success"] = false,
        ["exit_code"] = exitCode,
        ["error"] = jsonError,
    });
}

// Skip trailing advisories for setup checks and machine-readable output, including after failures.
// Other commands retain the bounded version notice unless cancelled.
if (allowAdvisories && exitCode != 130)
{
    await PrintVersionNotice(interaction, versionCheckTask, cts.Token);
}

// Container disposal (triggered by `using var host` going out of scope)
// disposes the OTel providers, which flushes pending telemetry. No explicit
// flush needed here.
return exitCode;

/// <summary>
/// Prints a version update notice if a newer version is available.
/// Waits at most 1 second for the background check to complete, or
/// returns immediately if <paramref name="cancellationToken"/> fires.
/// </summary>
static async Task PrintVersionNotice(IInteractionService interaction, Task<string?> versionCheckTask, CancellationToken cancellationToken)
{
    try
    {
        // Wait at most 1 second for the background check, but bail
        // immediately if cancellation has been requested.
        Task completed = await Task.WhenAny(versionCheckTask, Task.Delay(1000, cancellationToken));
        if (completed != versionCheckTask)
        {
            return;
        }

        string? latestVersion = await versionCheckTask;
        if (latestVersion is not null)
        {
            interaction.WriteBlankLine();
            interaction.WriteLine(l => l
                .Warning($"A newer version of Azure Functions CLI is available ({latestVersion})."));
        }
    }
    catch (Exception)
    {
        // Best-effort
    }
}
