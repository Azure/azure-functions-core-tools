// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.DotNet;

/// <summary>
/// Contributes the .NET-specific <c>azfunc start</c>/<c>azfunc run</c> options that existed in
/// Core Tools v4: worker debug wait, JSON line output, and JSON output file capture. Each maps
/// to the environment variables/startup hook the .NET worker reads.
/// </summary>
internal sealed class DotNetStartOptionContributor(DotNetProjectStack stack) : IStartHostOptionContributor
{
    internal const string DebuggerWaitEnvironmentVariable = "FUNCTIONS_ENABLE_DEBUGGER_WAIT";
    internal const string JsonOutputEnvironmentVariable = "FUNCTIONS_ENABLE_JSON_OUTPUT";
    internal const string WorkerStartupHook = "Microsoft.Azure.Functions.Worker.Core";

    internal const string StartupHooksEnvironmentVariable = "DOTNET_STARTUP_HOOKS";

    // DOTNET_STARTUP_HOOKS can't be set on the host process: it's a .NET app and its runtime would
    // try to load the worker-only hook assembly at startup and crash before the worker launches.
    // The host re-emits any variable carrying this prefix (with the prefix stripped) after its own
    // boot, so only the worker child inherits it. Prefix is a contract with the host (see
    // StartHostConfiguration.DeferredWorkerEnvironmentPrefix). Value composed here so the host
    // stays value-agnostic.
    internal const string DeferredWorkerEnvironmentPrefix = StartHostConfiguration.DeferredWorkerEnvironmentPrefix;

    internal const string DeferredStartupHooksEnvironmentVariable =
        DeferredWorkerEnvironmentPrefix + StartupHooksEnvironmentVariable;

    internal const string DebuggerWaitNotice =
        "The .NET isolated worker will pause on startup until a debugger attaches.";

    private static readonly FuncCommandOption<bool> _debugOption =
        new("--dotnet-isolated-debug", null, "Pauses the .NET Worker process on startup until a debugger is attached.");

    private static readonly FuncCommandOption<bool> _jsonOutputOption =
        new("--enable-json-output", null, "Emit JSON line output from the .NET worker when applicable.");

    private static readonly FuncCommandOption<string?> _jsonOutputFileOption =
        new("--json-output-file", null, "Path to a file that receives the JSON output (implies --enable-json-output).");

    public IProjectStack Stack { get; } = stack ?? throw new ArgumentNullException(nameof(stack));

    public IReadOnlyList<FuncCommandOption> Options { get; } = [_debugOption, _jsonOutputOption, _jsonOutputFileOption];

    public StartHostConfiguration Configure(IFuncCommandOptionValues options)
    {
        ArgumentNullException.ThrowIfNull(options);

        bool debug = options.GetValue(_debugOption);
        string? jsonOutputFile = options.GetValue(_jsonOutputFileOption);

        // A JSON output file only makes sense alongside JSON output, so requesting one turns it on.
        bool jsonOutput = options.GetValue(_jsonOutputOption) || !string.IsNullOrWhiteSpace(jsonOutputFile);

        if (!debug && !jsonOutput)
        {
            return StartHostConfiguration.Empty;
        }

        var environmentVariables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (debug)
        {
            environmentVariables[DebuggerWaitEnvironmentVariable] = bool.TrueString;
        }

        if (jsonOutput)
        {
            environmentVariables[JsonOutputEnvironmentVariable] = bool.TrueString;
        }

        // Either flag requires the worker startup hook so the worker honours the env vars above.
        // Deferred (not set as DOTNET_STARTUP_HOOKS) so the host doesn't load it into itself.
        environmentVariables[DeferredStartupHooksEnvironmentVariable] = WorkerStartupHook;

        return new StartHostConfiguration
        {
            EnvironmentVariables = environmentVariables,
            OutputInterceptor = new DotNetHostOutputInterceptor(jsonOutputFile),
            StartupNotice = debug ? DebuggerWaitNotice : null,
        };
    }
}
