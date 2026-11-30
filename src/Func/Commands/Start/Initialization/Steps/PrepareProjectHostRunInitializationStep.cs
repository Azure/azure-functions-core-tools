// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Projects;
using Azure.Functions.Cli.Workers;

namespace Azure.Functions.Cli.Commands.Start.Initialization;

/// <summary>
/// Lets the resolved project prepare host process state before startup.
/// Populates the environment dictionary the host will see: <c>local.settings.json</c> values,
/// <c>FUNCTIONS_WORKER_RUNTIME</c>, the worker directory hint, and any bundle env vars.
/// </summary>
internal sealed class PrepareProjectHostRunInitializationStep(
    ILocalSettingsProvider localSettingsProvider,
    IProcessEnvironment processEnvironment,
    IHostSecretsDirectory hostSecretsDirectory) : FuncStartInitializationStep
{
    public const string StepId = "prepare_host_run";

    private const string KeyVaultReferencePrefix = "@Microsoft.KeyVault(";

    private readonly ILocalSettingsProvider _localSettingsProvider = localSettingsProvider
        ?? throw new ArgumentNullException(nameof(localSettingsProvider));

    private readonly IProcessEnvironment _processEnvironment = processEnvironment
        ?? throw new ArgumentNullException(nameof(processEnvironment));

    private readonly IHostSecretsDirectory _hostSecretsDirectory = hostSecretsDirectory
        ?? throw new ArgumentNullException(nameof(hostSecretsDirectory));

    public override string Id => StepId;

    public override string Title => "Prepare project";

    public override StartInitializationDisplayKind DisplayKind => StartInitializationDisplayKind.Progress;

    public override async Task<StartInitializationStepResult> ExecuteAsync(StartInitializationStepContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        FunctionsProject project = context.State.Project
            ?? throw new InvalidOperationException("Functions project was not resolved.");

        IFunctionsWorker worker = context.State.Worker
            ?? throw new InvalidOperationException("Functions worker was not resolved.");

        Dictionary<string, string> environmentVariables = await BuildEnvironmentVariablesAsync(context, project, worker, cancellationToken);
        context.State.HostSecretsPath = _hostSecretsDirectory.GetPath(project.WorkingDirectory.FullName);

        // Emit stack-specific startup notices through the structured renderer so JSON mode
        // is not corrupted by plain-text writes.
        if (context.Options.StackHostConfigurations.TryGetValue(project.Stack, out StartHostConfiguration? stackConfiguration)
            && !string.IsNullOrWhiteSpace(stackConfiguration.StartupNotice))
        {
            await context.ReportLogAsync(stackConfiguration.StartupNotice, FunctionsReportSeverity.Info, cancellationToken);
        }

        var hostRunContext = new FunctionsProjectHostRunContext(
            project.WorkingDirectory,
            worker,
            environmentVariables,
            skipBuild: context.Options.NoBuild,
            offline: context.Options.Offline)
        {
            Items = stackConfiguration is null ? new() : new(stackConfiguration.Items),
        };

        await using var reporter = new FunctionsProjectHostRunReporter(context, cancellationToken);
        hostRunContext.Reporter = reporter;

        await project.PrepareForHostRunAsync(hostRunContext, cancellationToken);
        await reporter.CompleteAsync();

        context.State.HostRunContext = hostRunContext;

        return StartInitializationStepResult.Completed(hostRunContext.StartupDirectory.FullName);
    }

    private async Task<Dictionary<string, string>> BuildEnvironmentVariablesAsync(
        StartInitializationStepContext context, FunctionsProject project, IFunctionsWorker worker, CancellationToken cancellationToken)
    {
        // Priority (low -> high): local.settings.json Values (gated by current process env),
        // host state, worker hints, bundle vars. A shell-set env var beats local.settings.json:
        // users override settings per-shell for CI, debugging, and secret rotation, and a stale
        // value in local.settings.json must not silently win. Bundle vars and worker hints sit
        // on top because the CLI just resolved them; in particular, the resolved
        // FUNCTIONS_WORKER_RUNTIME overrides whatever local.settings.json declares so a stale
        // value can't steer the host into a confusing "wrong language" failure deep in startup.
        LocalSettingsSnapshot localSettings = _localSettingsProvider.Get(project.WorkingDirectory);
        if (localSettings.LoadError is { } loadError)
        {
            await context.ReportLogAsync(
                $"Ignoring local.settings.json: {loadError} Fix the file and restart 'func run'.",
                FunctionsReportSeverity.Warning,
                cancellationToken);
        }

        if (localSettings.IsEncrypted)
        {
            throw new GracefulException(
                "Azure Functions CLI cannot start the Functions Host while local.settings.json is encrypted. "
                + "Decrypt the file before trying again, "
                + "or remove it if it is no longer needed.",
                isUserError: true);
        }

        if (localSettings.SkippedNonStringValueNames.Count > 0)
        {
            string names = string.Join(",", localSettings.SkippedNonStringValueNames.Select(name => $"\"{name}\""));
            await context.ReportLogAsync(
                $"Skipping the following keys [{names}] from local.settings.json: values must be strings. "
                    + "Quote numbers and booleans, and store each nested value as its own string setting.",
                FunctionsReportSeverity.Warning,
                cancellationToken);
        }

        if (localSettings.HasNonObjectValues)
        {
            await context.ReportLogAsync(
                "Ignoring Values in local.settings.json: 'Values' must be a JSON object. Fix the file and restart 'func run'.",
                FunctionsReportSeverity.Warning,
                cancellationToken);
        }

        var environmentVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await MergeLocalSettingsValuesAsync(context, localSettings.Values, environmentVariables, cancellationToken);

        foreach ((string name, string value) in context.State.HostEnvironmentVariables)
        {
            environmentVariables[name] = value;
        }

        environmentVariables[FunctionsProjectHostRunContext.WorkerRuntimeEnvironmentVariable] = worker.WorkerRuntime;

        string? workerDirectory = Path.GetDirectoryName(worker.WorkerConfigPath);
        if (!string.IsNullOrEmpty(workerDirectory))
        {
            // The host scans `languageWorkers:<runtime>:workerDirectory` for a worker.config.json.
            // Pointing it at the resolved workload content folder lets installed workers light up
            // without copying assets into the project.
            string key = $"languageWorkers__{worker.WorkerRuntime}__workerDirectory";
            environmentVariables[key] = workerDirectory;
        }

        foreach ((string name, string value) in context.State.BundleEnvVarsForHost)
        {
            environmentVariables[name] = value;
        }

        // Stack-specific host adjustments (e.g. .NET worker debug wait / JSON output) sit on top:
        // the user asked for them explicitly on the command line, so they win over inherited values.
        if (context.Options.StackHostConfigurations.TryGetValue(project.Stack, out StartHostConfiguration? stackConfiguration))
        {
            foreach ((string name, string value) in stackConfiguration.EnvironmentVariables)
            {
                environmentVariables[name] = value;
            }
        }

        return environmentVariables;
    }

    private async Task MergeLocalSettingsValuesAsync(
        StartInitializationStepContext context,
        IReadOnlyDictionary<string, string> values,
        Dictionary<string, string> environmentVariables,
        CancellationToken cancellationToken)
    {
        foreach ((string name, string value) in values)
        {
            if (string.IsNullOrEmpty(name))
            {
                await context.ReportLogAsync("Skipping local setting with empty key.", FunctionsReportSeverity.Warning, cancellationToken);
                continue;
            }

            if (_processEnvironment.Get(name) is not null)
            {
                await context.ReportLogAsync(
                    $"Skipping '{name}' from local.settings.json: already set in the current environment.",
                    FunctionsReportSeverity.Warning,
                    cancellationToken);
                continue;
            }

            if (value.TrimStart().StartsWith(KeyVaultReferencePrefix, StringComparison.OrdinalIgnoreCase))
            {
                await context.ReportLogAsync(
                    $"Passing '{name}' from local.settings.json unresolved: Key Vault references are not supported. "
                        + "Set the secret value directly or in the current environment.",
                    FunctionsReportSeverity.Warning,
                    cancellationToken);
            }

            // Empty string is intentionally preserved: callers use it to clear an inherited value.
            environmentVariables[name] = value;
        }
    }
}
