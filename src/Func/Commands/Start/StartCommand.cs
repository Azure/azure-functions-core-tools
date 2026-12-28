// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Globalization;
using Azure.Functions.Cli.Commands.Start;
using Azure.Functions.Cli.Commands.Start.Azurite;
using Azure.Functions.Cli.Commands.Start.Azurite.Orchestration;
using Azure.Functions.Cli.Commands.Start.Host;
using Azure.Functions.Cli.Commands.Start.Initialization;
using Azure.Functions.Cli.Commands.Start.Initialization.Rendering;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.Console;
using Azure.Functions.Cli.Console.Clipboard;
using Azure.Functions.Cli.Console.Terminal;
using Azure.Functions.Cli.Hosting;
using Azure.Functions.Cli.Hosting.Dashboard;
using Azure.Functions.Cli.Hosting.Dashboard.Rendering;
using Azure.Functions.Cli.Hosting.Events;
using Azure.Functions.Cli.Projects;
using Microsoft.Extensions.Options;

namespace Azure.Functions.Cli.Commands;

/// <summary>
/// Launches the Azure Functions host runtime via 'azfunc run' (also aliased
/// as 'azfunc start' for backward compatibility).
/// </summary>
internal sealed class StartCommand : FuncCliCommand, IBuiltInCommand
{
    public Option<int?> PortOption { get; } = new("--port", "-p")
    {
        Description = "The port to listen on (default: 7071)"
    };

    public Option<string?> CorsOption { get; } = new("--cors")
    {
        Description = "A comma-separated list of CORS origins"
    };

    public Option<string?> AddressOption { get; } = new("--address")
    {
        Description = "The local IP address to bind to (default: 127.0.0.1)"
    };

    public Option<bool> HttpsOption { get; } = new("--https")
    {
        Description = "Serve HTTPS instead of HTTP; requires --cert"
    };

    public Option<string?> CertificateOption { get; } = new("--cert")
    {
        Description = "Path to a PFX certificate with a private key"
    };

    public Option<string?> CertificatePasswordFileOption { get; } = new("--cert-password-file")
    {
        Description = "Path to a text file containing the PFX password"
    };

    public Option<bool> CorsCredentialsOption { get; } = new("--cors-credentials")
    {
        Description = "Allow cross-origin authenticated requests"
    };

    public Option<string[]?> FunctionsOption { get; } = new("--functions")
    {
        Description = "A space-separated list of functions to load",
        Arity = ArgumentArity.ZeroOrMore
    };

    public Option<bool> NoBuildOption { get; } = new("--no-build")
    {
        Description = "Do not build the project before running"
    };

    public Option<bool> EnableAuthOption { get; } = new("--enable-auth")
    {
        Description = "Enable full authentication handling"
    };

    public Option<string?> HostVersionOption { get; } = new("--host-version", "-v")
    {
        Description = "The host runtime version to use (e.g., 4.1049.0)"
    };

    public Option<string?> ProfileOption { get; } = new("--profile")
    {
        Description = "The Azure Functions profile to apply while resolving host, worker, and bundle versions"
    };

    public Option<bool> OfflineOption { get; } = new("--offline")
    {
        Description = "Use locally installed workloads and avoid network dependency installation during project preparation"
    };

    public Option<string?> FormatOption { get; } = new("--format")
    {
        Description = "Output mode: compact (full-screen interactive TUI), plain (CI / non-TTY), "
            + "or json (NDJSON for AI agents). Defaults to auto-detect."
    };

    public Option<bool> NoTuiOption { get; } = new("--no-tui")
    {
        Description = "Alias for --format=plain. Disables the interactive TUI."
    };

    public Option<string?> LogFileOption { get; } = new("--log-file")
    {
        Description = "Mirror all host events to the specified log file."
    };

    public Option<bool> DemoOption { get; } = new("--demo")
    {
        Description = "Demo: use the synthetic host event stream instead of launching the host workload.",
        Hidden = true,
    };

    public Option<bool> NoAzuriteOption { get; } = new("--no-azurite")
    {
        Description = "Disable managed Azurite. The host will start without probing or starting a local emulator."
    };

    // TODO: Either support the legacy behavior or evaluate remaining callers (including Visual Studio) and remove their usage.
    public Option<bool> PauseOnErrorOption { get; } = new("--pause-on-error")
    {
        Description = "Legacy Visual Studio compatibility option.",
        Hidden = true,
    };

    // Demo-only knob: scales the number of functions DemoEventSource
    // generates so layout variants (full-table ≤8 vs. status-strip >8) can
    // be demoed without code changes. Hidden from --help; intended for
    // demos and screenshots. Also overridable via FUNC_DEMO_FUNCTIONS.
    public Option<int?> DemoFunctionsOption { get; } = new("--demo-functions")
    {
        Description = "Demo: number of functions to load (clamped to a minimum of 5).",
        Hidden = true,
    };

    private readonly IInteractionService _interaction;
    private readonly FunctionPalette _palette;
    private readonly ICliVersionProvider _versionProvider;
    private readonly IStartInitializationRunner _initializationRunner;
    private readonly CompactDashboardShortcutLabels _shortcutLabels;
    private readonly StartDashboardEventStreamFactory _eventStreamFactory;
    private readonly IOptionsMonitor<HostStartupOptions> _hostStartupOptions;
    private IReadOnlyList<StartOptionBinding> _startOptionBindings = [];
    private readonly ITerminalSessionFactory? _terminalFactory;
    private readonly IClipboardWriter? _clipboard;
    private readonly ConsoleInterruptCoordinator? _interrupts;

    public StartCommand(
        IInteractionService interaction,
        FunctionPalette palette,
        ICliVersionProvider versionProvider,
        IStartInitializationRunner initializationRunner,
        IOptionsMonitor<HostStartupOptions> hostStartupOptions,
        CompactDashboardShortcutLabels shortcutLabels,
        IPlatform platform,
        StartDashboardEventStreamFactory? eventStreamFactory = null,
        ITerminalSessionFactory? terminalFactory = null,
        IClipboardWriter? clipboard = null,
        ConsoleInterruptCoordinator? interrupts = null)
        : base("run", "Launch the Azure Functions host runtime.")
    {
        ArgumentNullException.ThrowIfNull(interaction);

        // 'start' is the legacy name from Core Tools v4 and earlier. Kept as
        // an alias so existing scripts, package.json entries, and muscle
        // memory continue to work after the canonical rename to 'run'.
        Aliases.Add("start");

        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(versionProvider);
        ArgumentNullException.ThrowIfNull(initializationRunner);
        ArgumentNullException.ThrowIfNull(hostStartupOptions);
        ArgumentNullException.ThrowIfNull(shortcutLabels);
        ArgumentNullException.ThrowIfNull(platform);

        _interaction = interaction;
        _palette = palette;
        _versionProvider = versionProvider;
        _initializationRunner = initializationRunner;
        _shortcutLabels = shortcutLabels;
        _eventStreamFactory = eventStreamFactory ?? new StartDashboardEventStreamFactory();
        _hostStartupOptions = hostStartupOptions;
        _terminalFactory = terminalFactory;
        _clipboard = clipboard;
        _interrupts = interrupts;

        AddPathArgument();
        Options.Add(PortOption);
        Options.Add(AddressOption);
        Options.Add(HttpsOption);
        Options.Add(CertificateOption);
        Options.Add(CertificatePasswordFileOption);
        Options.Add(CorsOption);
        Options.Add(CorsCredentialsOption);
        Options.Add(FunctionsOption);
        Options.Add(NoBuildOption);
        Options.Add(EnableAuthOption);
        Options.Add(ProfileOption);
        Options.Add(HostVersionOption);
        Options.Add(OfflineOption);
        Options.Add(FormatOption);
        Options.Add(NoTuiOption);
        Options.Add(LogFileOption);
        Options.Add(DemoOption);
        Options.Add(DemoFunctionsOption);
        Options.Add(NoAzuriteOption);
        Options.Add(PauseOnErrorOption);
        Validators.Add(ValidateHttpsOptions);
    }

    internal void BindStackOptions(IEnumerable<IStartHostOptionContributor> contributors)
    {
        // Contributors can reuse built-in options; those must remain in the general help section.
        IReadOnlyList<Option> builtInOptions = GetReservedOptions([]);
        _startOptionBindings = StartOptionBinding.Bind(this, builtInOptions, contributors);
        foreach (Option option in _startOptionBindings.SelectMany(binding => binding.Options).Except(builtInOptions))
        {
            Options.Add(option);
        }

        foreach (StartOptionBinding binding in _startOptionBindings)
        {
            RegisterStackOptionHelp(binding.Descriptor, binding.Options.Except(builtInOptions));
        }
    }

    protected override async Task<int> ExecuteAsync(ParseResult parseResult, CancellationToken cancellationToken)
    {
        WorkingDirectory workingDirectory = parseResult.GetValue(PathArgument!)!;
        if (!workingDirectory.Exists)
        {
            string displayPath = workingDirectory.OriginalPath ?? workingDirectory.Info.FullName;
            throw new GracefulException($"The specified path does not exist: '{displayPath}'", isUserError: true);
        }

        OutputMode mode = ResolveOutputMode(parseResult);

        mode = OutputModeResolver.ApplyTerminalSafetyFallback(mode, _interaction, out bool downgraded,
            fullScreenAvailable: _terminalFactory is not null && _interaction.CanUseFullScreen(_terminalFactory));
        if (downgraded)
        {
            _interaction.WriteWarning("Interactive input or ANSI output is unavailable; falling back to --format=plain.");
        }

        HostStartupOptions hostStartupOptions = GetHostStartupOptions(workingDirectory.Info);
        StartCommandOptions options = CreateStartOptions(parseResult, workingDirectory, mode, hostStartupOptions);
        if (options.DemoMode && options.Https is not null)
        {
            throw new GracefulException("--https cannot be used in demo mode.", isUserError: true);
        }

        DashboardLogFileSink? eventSink = CreateLogFileSink(options.LogFilePath);
        int? hostExitCode = null;
        try
        {
            int exitCode = await RunHostAsync(options, mode, eventSink, cancellationToken);
            hostExitCode = exitCode;
            if (exitCode != 0 && eventSink is not null)
            {
                string message = string.Create(CultureInfo.InvariantCulture, $"The host exited with code {exitCode}.");
                await TryWriteLogFileFailureAsync(eventSink, message, cancellationToken);
            }

            return exitCode;
        }
        catch (Exception ex) when (hostExitCode is null && ex is not OperationCanceledException && eventSink is not null)
        {
            await TryWriteLogFileFailureAsync(eventSink, ex.Message, cancellationToken);
            throw;
        }
        finally
        {
            if (eventSink is not null)
            {
                try
                {
                    await eventSink.DisposeAsync();
                }
                catch (IOException ex) when (hostExitCode is not 0)
                {
                    _interaction.WriteWarning($"Could not close the log file: {DiagnosticUrlRedactor.RedactText(ex.Message)}");
                }
            }
        }
    }

    private async Task TryWriteLogFileFailureAsync(DashboardLogFileSink eventSink, string message, CancellationToken cancellationToken)
    {
        try
        {
            await eventSink.WriteFailureAsync(message, cancellationToken);
        }
        catch (IOException ex)
        {
            _interaction.WriteWarning($"Could not write the failure to the log file: {DiagnosticUrlRedactor.RedactText(ex.Message)}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Keep the original run failure if cancellation interrupts diagnostic output.
        }
    }

    private async Task<int> RunHostAsync(StartCommandOptions options, OutputMode mode, IDashboardEventSink? eventSink, CancellationToken cancellationToken)
    {
        var initializationContext = new StartInitializationContext(
            options,
            _versionProvider.Version,
            _interaction.IsInteractive,
            CanPrompt: _interaction.IsInteractive && mode != OutputMode.Json);

        StartInitializationResult initializationResult;
        IReadOnlyList<StartInitializationEvent> initializationEvents;
        IStartInitializationRenderer startInitializationRenderer = CreateInitializationRenderer(mode, initializationContext.CliVersion);
        await using (var initializationRenderer = new RecordingStartInitializationRenderer(startInitializationRenderer))
        {
            initializationResult = await _initializationRunner.RunAsync(initializationContext, initializationRenderer, cancellationToken);
            try
            {
                if (!initializationRenderer.HasCompleted)
                {
                    var completedEvent = new StartInitializationCompletedEvent(DateTimeOffset.UtcNow, initializationResult);
                    await initializationRenderer.OnEventAsync(completedEvent, cancellationToken);
                }
            }
            catch
            {
                // Ctrl+C can land here, after startup but before this command owns the host and managed Azurite below.
                await ReleaseStartedResourcesAsync(initializationResult);
                throw;
            }

            initializationEvents = [.. initializationRenderer.Events];
        }

        // Take ownership of the host stream now so any failure before pipeline completion still tears the process down.
        await using IHostEventStream hostEventStream = initializationResult.EventStream;
        await using ManagedAzuriteHandle? azurite = initializationResult.ManagedAzurite;

        AzuriteFailureDetectingHostEventStream? azuriteFailureDetector = null;
        string? azuriteResetGuidance = null;
        FunctionsProjectHostRunOutcome? outcome = null;
        try
        {
            if (mode == OutputMode.Compact && (_terminalFactory is null || !_interaction.CanUseFullScreen(_terminalFactory)))
            {
                mode = OutputMode.Plain;
                _interaction.WriteWarning("Full-screen input is unavailable after initialization; continuing with --format=plain for this run.");
                await using PlainStartInitializationRenderer replay = new(_interaction);
                foreach (StartInitializationEvent initializationEvent in initializationEvents)
                {
                    await replay.OnEventAsync(initializationEvent, cancellationToken);
                }
            }

            var state = new DashboardState();
            IDashboardRenderer renderer = CreateRenderer(mode, initializationResult.RunInfo);
            IHostEventStream hostStreamForDashboard = hostEventStream;
            if (initializationResult.AzuritePaths is { } azuritePaths)
            {
                azuriteResetGuidance = BuildAzuriteResetGuidance(azuritePaths);
                azuriteFailureDetector = new AzuriteFailureDetectingHostEventStream(hostEventStream, azuriteResetGuidance);
                hostStreamForDashboard = azuriteFailureDetector;
            }

            var hostFailureDetector = new HostFailureDetectingHostEventStream(hostStreamForDashboard, BuildHostFailureMessage);
            hostStreamForDashboard = hostFailureDetector;

            IHostEventStream dashboardEventStream = _eventStreamFactory.Create(mode, initializationEvents, hostStreamForDashboard);
            var pipeline = new DashboardPipeline(state, dashboardEventStream, renderer, eventSink, _interaction);
            int exitCode = await pipeline.RunAsync(cancellationToken);
            outcome = FunctionsProjectHostRunOutcomes.Completed(exitCode);
            return exitCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = FunctionsProjectHostRunOutcomes.Canceled();
            throw;
        }
        catch (Exception ex)
        {
            outcome = FunctionsProjectHostRunOutcomes.Failed(ex);
            throw;
        }
        finally
        {
            if (outcome is not null)
            {
                await CompleteProjectHostRunAsync(initializationResult, outcome);
            }

            // Repeat the managed-Azurite reset guidance after the dashboard has
            // torn down so it is the last thing the user sees when the emulator
            // returned a 500 during the run.
            if (azuriteFailureDetector?.Detected == true && azuriteResetGuidance is not null)
            {
                _interaction.WriteWarning(azuriteResetGuidance);
            }
        }
    }

    private async Task CompleteProjectHostRunAsync(StartInitializationResult initializationResult, FunctionsProjectHostRunOutcome outcome)
    {
        using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var completionContext = new FunctionsProjectHostRunCompletionContext(initializationResult.HostRunContext, outcome);

        try
        {
            await initializationResult.Project.CompleteHostRunAsync(completionContext, cleanupCts.Token);
        }
        catch (OperationCanceledException) when (cleanupCts.IsCancellationRequested)
        {
            _interaction.WriteWarning("Project cleanup did not complete within 5 seconds.");
        }
        catch (Exception ex)
        {
            // Project cleanup runs after the host outcome is known, so keep the
            // original host result primary and surface cleanup as a warning.
            _interaction.WriteWarning($"Project cleanup failed: {DiagnosticUrlRedactor.RedactText(ex.Message)}");
        }
    }

    private static async Task ReleaseStartedResourcesAsync(StartInitializationResult initializationResult)
    {
        try
        {
            await initializationResult.EventStream.DisposeAsync();
        }
        catch
        {
            // Best effort: keep the original failure primary.
        }

        if (initializationResult.ManagedAzurite is { } azurite)
        {
            await azurite.DisposeAsync();
        }
    }

    private static string BuildAzuriteResetGuidance(AzuriteManagedPaths paths)
        => $"Managed Azurite returned a 500 (Internal Server Error), which usually means its data directory is "
            + $"corrupted or in a bad state. Delete '{paths.DataDirectory}' to reset Azurite, then run '{Constants.CliName} run' again. "
            + $"Azurite debug log: '{paths.LogFilePath}'.";

    private static string BuildHostFailureMessage(HostLogEntry failure)
    {
        string runtime = failure.GetAttribute<string>(HostLogAttributeKeys.WorkerRuntime) ?? "language";
        string message = $"The {runtime} worker failed and could not be restarted, so the host stopped.";

        if (failure.ExceptionDetails is { } cause)
        {
            message += $" Cause: {cause.FormatSummary()}";
        }

        return DiagnosticUrlRedactor.RedactText(message);
    }

    private HostStartupOptions GetHostStartupOptions(DirectoryInfo projectDirectory)
        => ProjectDirectoryResolver.IsProjectDirectory(projectDirectory)
            ? _hostStartupOptions.CurrentValue
            : _hostStartupOptions.Get(Path.GetFullPath(projectDirectory.FullName));

    private static DashboardLogFileSink? CreateLogFileSink(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return DashboardLogFileSink.Create(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            string message = $"Could not open log file '{path}': {ex.Message}";
            throw new GracefulException(message, isUserError: true, verboseMessage: ex.ToString());
        }
    }

    private StartCommandOptions CreateStartOptions(
        ParseResult parseResult,
        WorkingDirectory workingDirectory,
        OutputMode mode,
        HostStartupOptions hostStartupOptions)
        => new(
            workingDirectory,
            parseResult.GetValue(PortOption) ?? hostStartupOptions.Port,
            ParseCors(parseResult.GetValue(CorsOption) ?? hostStartupOptions.Cors),
            parseResult.GetValue(CorsCredentialsOption) || hostStartupOptions.CorsCredentials is true,
            parseResult.GetValue(FunctionsOption) ?? [],
            parseResult.GetValue(NoBuildOption),
            parseResult.GetValue(EnableAuthOption),
            parseResult.GetValue(ProfileOption),
            parseResult.GetValue(HostVersionOption),
            parseResult.GetValue(OfflineOption),
            mode,
            parseResult.GetValue(NoTuiOption),
            parseResult.GetValue(LogFileOption),
            parseResult.GetValue(DemoOption) || ParseBooleanEnvironmentVariable("FUNC_START_DEMO"),
            ParseFunctionCount(
                parseResult.GetValue(DemoFunctionsOption),
                Environment.GetEnvironmentVariable("FUNC_DEMO_FUNCTIONS")),
            ParseSpeedMultiplier(Environment.GetEnvironmentVariable("FUNC_DEMO_SPEED")),
            ParseAutoExit(Environment.GetEnvironmentVariable("FUNC_DEMO_AUTOEXIT")),
            parseResult.GetValue(NoAzuriteOption),
            BuildStackHostConfigurations(parseResult),
            parseResult.GetValue(AddressOption) ?? hostStartupOptions.Address,
            CreateHttpsOptions(parseResult));

    private void ValidateHttpsOptions(CommandResult result)
    {
        string? certificate = result.GetValue(CertificateOption);
        string? passwordFile = result.GetValue(CertificatePasswordFileOption);
        if (result.GetValue(HttpsOption))
        {
            if (string.IsNullOrWhiteSpace(certificate))
            {
                result.AddError("--https requires --cert <pfx>.");
            }
            else if (passwordFile is not null && string.IsNullOrWhiteSpace(passwordFile))
            {
                result.AddError("--cert-password-file requires a non-empty path.");
            }
        }
        else if (certificate is not null || passwordFile is not null)
        {
            result.AddError("--cert and --cert-password-file require --https.");
        }
    }

    private StartHttpsOptions? CreateHttpsOptions(ParseResult parseResult)
    {
        if (parseResult.GetValue(CertificateOption) is not { } certificate)
        {
            return null;
        }

        string certificatePath = ResolveCertificatePath(certificate, CertificateOption.Name);
        string? passwordFilePath = parseResult.GetValue(CertificatePasswordFileOption);
        if (passwordFilePath is not null)
        {
            passwordFilePath = ResolveCertificatePath(passwordFilePath, CertificatePasswordFileOption.Name);
        }

        return new StartHttpsOptions(certificatePath, passwordFilePath);
    }

    private static string ResolveCertificatePath(string path, string option)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            throw new GracefulException($"{option} must specify a valid file path.", ex, isUserError: true);
        }
    }

    private IReadOnlyDictionary<IProjectStack, StartHostConfiguration> BuildStackHostConfigurations(ParseResult parseResult)
    {
        Dictionary<IProjectStack, StartHostConfiguration> configurations = [with(ReferenceEqualityComparer.Instance)];
        foreach (StartOptionBinding binding in _startOptionBindings)
        {
            StartHostConfiguration configuration;
            try
            {
                configuration = binding.Configure(parseResult);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or GracefulException)
            {
                var graceful = ex as GracefulException;
                string? verboseMessage = graceful is null && IsVerbose(parseResult) ? ex.ToString() : graceful?.VerboseMessage;
                throw new GracefulException($"Stack '{binding.Descriptor.Identifier}' could not configure its run options: {ex.Message}",
                    ex, isUserError: graceful?.IsUserError == true, verboseMessage: verboseMessage);
            }

            configurations.Add(binding.Stack, configuration);
        }

        return configurations;
    }

    private static string[] ParseCors(string? cors)
        => string.IsNullOrWhiteSpace(cors)
            ? []
            : [.. cors.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static double ParseSpeedMultiplier(string? raw)
    {
        const double @default = 0.25;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return @default;
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value > 0
            ? value
            : @default;
    }

    private static bool ParseBooleanEnvironmentVariable(string name)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        return raw.Equals("1", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ParseAutoExit(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        return raw.Trim() is "1" or "true" or "TRUE" or "True" or "yes" or "YES" or "on" or "ON";
    }

    private static int ParseFunctionCount(int? cliValue, string? envRaw)
    {
        // CLI option takes precedence over the env-var fallback. Both are
        // clamped to a minimum of 5 because the scripted opener and
        // expansion together always discover 5 functions; lower values
        // would be silently overridden by the source anyway.
        const int Default = 5;

        if (cliValue is { } cli)
        {
            return Math.Max(Default, cli);
        }

        if (!string.IsNullOrWhiteSpace(envRaw)
            && int.TryParse(envRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return Math.Max(Default, parsed);
        }

        return Default;
    }

    internal override bool WritesJsonOutput(ParseResult parseResult) => UsesJsonFormat(parseResult, FormatOption);

    // Run streams NDJSON rather than a single JSON document with a failure envelope.
    internal override bool ReservesStandardOutput(ParseResult parseResult) => false;

    internal override bool SuppressParseErrorHelp(ParseResult parseResult) =>
        parseResult.Action is ParseErrorAction && WritesJsonOutput(parseResult);

    // Every run format stops the host, workers and managed Azurite before returning, so it needs the whole shutdown,
    // not the parser's two-second limit. The bounded host and Azurite stop timeouts keep the wait finite.
    internal override bool OwnsProcessTermination(ParseResult parseResult)
        => ReferenceEquals(parseResult.Action, Action) && parseResult.Errors.Count == 0;

    private OutputMode ResolveOutputMode(ParseResult parseResult)
    {
        string? raw = parseResult.GetValue(FormatOption);
        OutputMode? explicitMode = null;
        if (!string.IsNullOrEmpty(raw))
        {
            if (!OutputModeResolver.TryParse(raw, out OutputMode parsed))
            {
                throw new GracefulException($"--format must be one of: compact, plain, json. Got '{raw}'.", isUserError: true);
            }

            explicitMode = parsed;
        }

        bool noTui = parseResult.GetValue(NoTuiOption);
        return OutputModeResolver.Resolve(explicitMode, noTui, _interaction);
    }

    private IDashboardRenderer CreateRenderer(OutputMode mode, DashboardRunInfo runInfo) => mode switch
    {
        OutputMode.Json => new JsonRenderer(),
        OutputMode.Plain => new PlainRenderer(_interaction),
        OutputMode.Compact => new CompactRenderer(_interaction, _palette, _shortcutLabels, runInfo: runInfo,
            terminalFactory: _terminalFactory, clipboard: _clipboard, interrupts: _interrupts),
        _ => throw new InvalidOperationException($"Unsupported output mode: {mode}"),
    };

    private IStartInitializationRenderer CreateInitializationRenderer(OutputMode mode, string cliVersion) => mode switch
    {
        OutputMode.Json => new JsonStartInitializationRenderer(),
        OutputMode.Plain => new PlainStartInitializationRenderer(_interaction),
        OutputMode.Compact => new CompactStartInitializationRenderer(_interaction, cliVersion),
        _ => throw new InvalidOperationException($"Unsupported output mode: {mode}"),
    };
}
