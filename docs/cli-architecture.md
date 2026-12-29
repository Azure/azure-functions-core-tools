# How the CLI Works

This document explains the runtime architecture of the Azure Functions Core Tools v5 CLI — how commands are composed, how telemetry is wired, and how the console layer works.

> **Status**: v5 is in active development. As of this PR, the workload abstractions, the DI host that loads workloads, profile inspection, and the `azfunc workload install` / `uninstall` commands are wired into the CLI. Workloads are installed from a local `.nupkg` on disk; NuGet feed acquisition lands in a follow-up. Built-in commands that depend on workload contributions (e.g. `azfunc new app`) report "no workloads installed" and exit cleanly until at least one workload is installed.

## Startup Flow

Each invocation first builds a host without installed workloads and parses the arguments with that built-in command tree. `CliInvocation` then asks the selected command whether it needs workloads (`FuncCliCommand.GetWorkloadRequirement`). Version and bulk uninstall never do; help and `workload list` do only when workloads are registered. An unmatched token or parse error always activates workloads, because it may name a workload command. When workloads are needed, the built-in host is disposed, a shared workload usage lease is acquired, and an activated host is built and reparsed. Both parses use the same response-file contents. If admission fails, the built-in parse still determines whether the error is reported as JSON. A home that cannot be written and has no lease file proceeds without a lease.

```
Program.cs
  ├── Build IInteractionService (Spectre + DefaultTheme)
  │
  ├── CliInvocation.CreateAsync
  │   ├── Build a host without workloads and parse with the built-in tree
  │   ├── Built-in route: keep this host and parse result
  │   └── Otherwise: dispose it, take a shared workload usage lease, then:
  │
  ├── HostApplicationBuilder
  │   ├── Register IInteractionService
  │   └── WorkloadRegistration.RegisterWorkloads(FunctionsCliBuilder)
  │       └── For each installed workload: workload.Configure(workloadBuilder)
  │           (workloadBuilder is scoped to the WorkloadInfo so RegisterCommand
  │            calls tag commands with the owning workload; the builder also
  │            registers IProjectStack and any supporting services)
  │
  ├── Parser.CreateCommand(host.Services), then Parser.Parse
  │   ├── Build root command
  │   ├── Resolve every FuncCliCommand from DI:
  │   │     ├── Built-in commands (IBuiltInCommand): init, new, start, update, pack, publish, version, help, profile, workload
  │   │     └── ExternalCommand wrappers (each carries the WorkloadInfo for the
  │   │         workload that called RegisterCommand)
  │   ├── Skip workload commands that collide with built-ins or with each
  │   │   other; emit a warning to stderr that names the offending workload(s)
  │   └── Replace help rendering with Spectre on all commands
  │
  ├── host.StartAsync()    ← OTel listeners subscribed before any tracing
  │
  ├── Wire cancellation (Ctrl+C / SIGTERM via CancellationTokenSource)
  ├── Fire background CLI version check (non-blocking)
  │
  ├── Start root command activity (telemetry wraps the entire invocation)
  │
  ├── Invoke the parse result from the selected host
  │
  ├── Print CLI version upgrade notice (if newer v5 release available)
  │
  ├── Record command metrics (name, exit code, duration)
  │
  ├── host.StopAsync(3s)  ← flushes OTel exporters with a bounded wait
  │
  └── Error handling
      ├── OperationCanceledException → exit 130
      ├── GracefulException → user-friendly error, exit 1
      └── Exception → "unexpected error", exit 1
```

## Command Tree

The executable is `azfunc` (`azfunc.exe` on Windows). Use `Constants.CliName` in command help, examples, and diagnostics. The template engine still uses the host identifier `func` so existing `func.host.json` files and host conditions continue to work.

```
azfunc
├── init (hidden)          Migration guidance to azfunc new app
├── new <template>        Create a project or function from a template
│   ├── app               Create a default project, adopt, or repair
│   └── create <template> Create from an explicit template name or identity
├── run [path]            Start the Functions host (alias: start)
├── setup                 Prepare host, worker, stack, and extension bundle workloads
├── update                Update in-place installations; show owner guidance for externally managed installations
├── profile
│   ├── list [path]       List available profiles
│   ├── show <name> [path]  Show profile details
│   └── set <name> [path]   Set the project default profile
├── workload
│   ├── install           Install a workload
│   ├── uninstall         Uninstall a workload
│   ├── update            Update an installed workload in place
│   ├── list              List installed workloads
│   ├── search            Search the workload catalog
│   └── prune             Remove inactive side-by-side workload installs
├── version (hidden)      Print version info
├── pack (hidden)         Stub — directs users to v4 Core Tools
├── publish (hidden)      Stub — directs users to Azure CLI / v4 Core Tools
└── help (hidden)         Print help
```

Workloads can add their own subcommands by calling `builder.RegisterCommand(...)` from inside `IWorkload.Configure` (see [building-a-workload.md](building-a-workload.md)). Workload commands are described in parser-independent terms via `FuncCommand` / `FuncCommandOption` / `FuncCommandArgument`; the host wraps each one in an internal `ExternalCommand` adapter that translates the descriptors to `System.CommandLine` and tracks the registering workload for diagnostics.

`azfunc help` shows general help. Supply a command path, such as `azfunc help workload install`,
to show the same command help as `azfunc workload install --help` without executing the command.
Paths can include nested subcommands and aliases; an unknown path reports an error and exits with code 1.

### Template package commands

[Template package management](templates/package-management.md)
uses the same `new` command group:

```text
azfunc new
├── search <name> [--force-refresh]  Search templates and show the package that provides each one
├── details <template> [--format <table|default|json>]  Show a template's details and providing package
├── install <package-id>  Install a template NuGet package
├── list [filter] [--format <table|default|json>]  List installed templates
├── uninstall <package-id>  Uninstall a managed template package
└── update [<package-id>]  Update one or all managed template packages
```

Like workload commands, install uses one feed: `--source`, then
`FUNC_CLI_TEMPLATES_SOURCE`, then nuget.org. It does not read `NuGet.Config`.
Search instead downloads a JSON index produced by scanning NuGet packages and
indexing individual templates, and maps results to the package ID to install. A required
name matches template names or short names, ignoring case; additional filters
are deferred. It does not query NuGet search or use the
install feed configuration. Search defaults to the Azure Functions CDN index;
`FUNC_CLI_TEMPLATES_SEARCH_INDEX_URL` overrides it.
Install delegates package storage and registration to the engine's managed
provider through a source-aware installer that verifies archive integrity,
package identity/version, and the `FuncTemplate` package type, without a
template pre-scan. Replacement follows the engine's managed-provider semantics:
the previous version is removed first and is not restored if the replacement
fails. The engine records the package ID, version, and feed; matching ID/version
is a no-op regardless of feed. List discovers individual visible templates from
managed packages and active workloads, optionally filtering by name or short
name, without contacting template package feeds. `--format json` emits an array
(empty when no templates match), while `table` and its `default` alias select table
output. The normal CLI version advisory may contact GitHub for table output when its
cache is absent or expired. Search, list, and details suppress the advisory in JSON
mode. Details resolves a template by identity (including hidden
templates) or by visible name or short name and shows its metadata, options, and the
template package or workload that provides it.
Update checks each managed NuGet package against
its recorded feed and uses the managed provider's update path, reporting
per-package results and continuing after failures. Stable packages select
stable updates; installed prerelease packages include prereleases. Workload
template roots are not updated. Search, install, uninstall, list, details, and update do not require an initialized Functions
project and skip first-run workload setup. The NuGet acquisition, package
lifecycle, search, and CLI integration layers are implemented.

## In-place CLI updates

`azfunc update` first runs the current executable's `--version` through the process
runner to preload its process-launch dependencies while the original single-file
bundle is still available. It then downloads and checks the archive's SHA-256
checksum, extracts it, and checks for the running executable's filename at the
archive root before replacing any files. This prevents an older preview archive
from overwriting a separate `func` installation. CDN archives still use the
`func-<rid>` prefix and the installation metadata file remains `func.installation.json`.
The installed executable's `--version` verifies the result. Copy failures,
verification failures, and cancellation during installation trigger rollback.

## Command Architecture

All commands extend `FuncCliCommand` → `System.CommandLine.Command`.

### FuncCliCommand

Provides shared infrastructure:
- **`SetAction`** wiring — connects `ExecuteAsync` to the command
- **`[path]` argument** — available to commands that use `AddPathArgument()`. Read the resolved value with `parseResult.GetValue(PathArgument!)`, which returns a `WorkingDirectory` the command must thread through its work explicitly. `azfunc new app` and `azfunc new` use `--output` instead. The CLI never mutates `Directory.SetCurrentDirectory`.
- **Parse result access** — commands read option values via `parseResult.GetValue(MyOption)`

### Command Lifecycle

```
1. Constructor
   ├── Set name and description (passed to base Command)
   ├── Define and add Options / Arguments
   └── Call SetAction(handler) to wire the execution method

2. Parser.CreateCommand()
   └── Adds command to root command tree

3. InvokeAsync (when user runs the command)
   └── handler(parseResult, cancellationToken)
       ├── Read option/argument values from parseResult
       ├── Use IInteractionService for prompts and output
       └── Return exit code (0 = success)
```

### Option/Argument Conventions

Options and arguments are defined as instance properties on the command class so each resolved command owns its own option instances (no shared mutable parser state across tests):

```csharp
// Option with short alias and default value
public Option<string> NameOption { get; } = new("--name", "-n")
{
    Description = "The name of the function app project"
};

// Option with default value factory
public Option<string> FrameworkOption { get; } = new("--target-framework")
{
    Description = "The target framework (default: net10.0)",
    DefaultValueFactory = _ => "net10.0"
};

// Positional argument (via FuncCliCommand)
AddPathArgument(); // adds optional [path] argument
```

## Stacks

A stack is a workload-owned project target. Its manifest supplies the descriptor's `Identifier`, `WorkerRuntime`, and `DisplayName`; its `IProjectStack` supplies the ordered language descriptors.

- `--stack` on `azfunc new app` selects a stack by CLI ID. The `-s` shorthand is only available on `azfunc new app`. `FUNCTIONS_WORKER_RUNTIME` in `local.settings.json` identifies a stack only by its host runtime.
- Each workload's project factory recognizes its own project markers. The CLI project resolver applies the persisted stack choice, or the local host runtime when no CLI config exists, before probing the eligible factories.

## Console / UI Layer

**All console I/O goes through `IInteractionService`** — never `Console.Write*` and
never raw Spectre markup (`[red]…[/]`). This enables testability (in-memory
capture), non-interactive mode (prompts return defaults), and theming.

### Theming

A single `ITheme` exposes `Style` values for semantic roles (`Command`,
`Placeholder`, `Path`, `Muted`, `Heading`, `Success`, `Error`, `Warning`, etc.).
`DefaultTheme` holds the production palette. Swapping the implementation is the
only change required to add a no-color or high-contrast variant.

### Output Methods

| Method | Goes To | Purpose |
|--------|---------|---------|
| `WriteLine(text)` | stdout | Plain text |
| `WriteLine(l => l.Muted("Run ").Command($"{Constants.CliName} new app"))` | stdout | Composed styled line via `InlineLine` |
| `Write(IRenderable)` | stdout | Spectre `Grid`/`Table`/`Panel` escape hatch |
| `WriteTitle(text)` | stdout | Product / document title |
| `WriteSectionHeader(title)` | stdout | Horizontal rule with title |
| `WriteHint(message)` | stdout | Muted informational text |
| `WriteSuccess(message)` | stdout | `✓ message` in success color |
| `WriteError(message)` | stderr | `Error: message` in error color |
| `WriteWarning(message)` | stderr | `Warning: message` in warning color |
| `WriteDefinitionList(items)` | stdout | Aligned `label    description` rows (Spectre `Grid` — no manual padding) |
| `WriteTable(columns, rows)` | stdout | Bordered data table |
| `WriteBlankLine()` | stdout | Empty line |

### `InlineLine` composition

`WriteLine(Action<InlineLine>)` provides a fluent, theme-aware builder for lines
that mix multiple styles. Role-named methods (`.Command(...)`, `.Placeholder(...)`,
`.Path(...)`, `.Muted(...)`, …) append styled segments. Literal content is escaped
automatically — callers never type `[...]` tags or call `EscapeMarkup()`.

```csharp
interaction.WriteLine(l => l
    .Muted("Run ")
    .Command($"{Constants.CliName} new app")
    .Muted(" to create a project."));
```

### Interactive Prompts

| Method | Returns | Non-Interactive Behavior |
|--------|---------|------------------------|
| `ConfirmAsync(prompt, defaultValue, cancellationToken)` | `bool` | Returns `defaultValue` when stdout input is unavailable |
| `ConfirmAsync(prompt, defaultValue, whenInputUnavailable, cancellationToken)` | `bool` | Returns `whenInputUnavailable`; an empty interactive answer still uses `defaultValue` |
| `PromptForSelection(title, choices)` | `string` | Returns first choice |
| `PromptForInput(prompt, defaultValue)` | `string` | Returns `defaultValue` |
| `ShowStatusAsync<T>(message, action)` | `T` | Runs action, prints status text |
| `StatusAsync(message, action)` | — | Runs action, prints status text |
| `RunWithProgressAsync<T>(initialDescription, action)` | `T` | Runs action; prints each description change as a line |

`RunWithProgressAsync` exposes an `IProgressContext` to the action, which long-running operations can use to update the description, set/report numeric progress, or increment. The Spectre implementation renders a live progress bar; in non-interactive mode each description change is written as a separate line so logs remain readable.

Confirmation prompts use stdout input and do not require ANSI or stderr capabilities. Cancellation and input errors propagate rather than approving the operation.

### `IsInteractive` Property

Returns `true` when both injected output consoles support input and ANSI. This is the conservative gate for flows combining stdout rendering and stderr selection prompts, not a universal prompt capability or permission to perform an operation. Individual prompt methods check their target console. Destructive confirmations use the explicit unavailable-input fallback instead of treating `IsInteractive == false` as approval.

## Workload System

The CLI is designed around a workload model: the base CLI provides core commands and infrastructure, while stack- and feature-specific behavior is delivered by independently installable workloads. Workloads contribute behavior through plain .NET DI.

### Architecture

```
CLI (Func)
  │
  │ references
  ▼
Abstractions (Azure.Functions.Cli.Abstractions)    ← NuGet package
  │
  │ referenced by
  ▼
Workload (e.g. Azure.Functions.Cli.Workloads.Dotnet) ← NuGet package, loaded at runtime
```

The CLI has no compile-time reference to workloads. It loads each runtime
workload dynamically in its own `AssemblyLoadContext`. The
loader and workload packaging targets share Abstractions, DI abstractions,
configuration abstractions, and `Microsoft.Extensions.Primitives` with the host.
Keep `System.CommandLine`, `Spectre.Console`, and `Microsoft.TemplateEngine`
types out of public contracts and host-provided service keys.

### Extension Points

The abstractions library exposes the surface workload authors program against:

| Type | Role |
|------|------|
| `Workload` | The entry point. Its `Configure(FunctionsCliBuilder)` method registers capabilities. Stack entry points opt in to their installed package's `StackDescriptor` through a constructor parameter; other entry points use a parameterless constructor. |
| `FunctionsCliBuilder` | Supplies `Services` and methods to register commands and project factories. |
| `IProjectStack` | Describes the stack and selects an exact project-template identity for init, without generating or configuring project files. |
| `ProjectInitContext` / `ProjectInitOperation` | Supplies Create or Adopt, resolved language, working directory, and optional project name. Adoption includes missing-language completion and may select no template. |
| `FuncCommand` | Parser-independent base for workload-contributed top-level commands. Describes `Name`, `Description`, `Options`, `Arguments`, `Subcommands`, and an `ExecuteAsync(FuncCommandInvocationContext, CancellationToken)`. |
| `FuncCommandOption` / `FuncCommandArgument` | Typed descriptors. Pass the same instance to `GetValue` that the command or contributor declared. |
| `IFuncCommandOptionValues` | Reads only the options declared by one contributor or command for this invocation. |
| `FuncCommandInvocationContext` | Implements `IFuncCommandOptionValues` and also reads positional arguments for a `FuncCommand`. |
| `IStartHostOptionContributor` | Declares `run`/`start` options and translates their values into a `StartHostConfiguration` for its stack. |

`ExternalCommand` and `StartCommand` use the same option adapter. External commands
reject duplicate tokens. The parser attaches `run` to the root before binding
stack options so the CLI can reserve inherited option names and aliases.
It then maps each contributor's descriptors to shared parser symbols.
Conflicts affect `run` and `start`, not unrelated commands.
See [reading workload-specific options](building-a-workload.md#reading-workload-specific-options).

`WorkloadInfo` (the render-ready manifest entry consumed by `azfunc workload list`) is a CLI-internal type — workload authors don't see it.

### Lifecycle

```
Configure (CLI startup):
  HostApplicationBuilder
    ├── services.AddBuiltInCommands()       ← built-ins enter DI here
    └── WorkloadRegistration.RegisterWorkloads(builder)
        ├── Discover installed workloads               ← future PR (loader)
        ├── Activate each IWorkload type
        └── workload.Configure(workloadBuilder)        ← per-workload, scoped
                                                        to a WorkloadInfo
            └── builder.Services.AddSingleton<IProjectStack>(stack)
                builder.RegisterCommand(new MyTopLevelCommand())     // optional
                builder.RegisterCommand<MyDiCommand>()               // optional
                builder.RegisterCommand(typeof(MyByTypeCommand))     // optional

Build commands (Parser.CreateCommand):
  ├── Resolve every FuncCliCommand from DI:
  │     ├── Built-ins (IBuiltInCommand) — names form the reserved set
  │     └── ExternalCommand wrappers — each carries the source WorkloadInfo
  ├── Built-in collisions throw (CLI bug); workload commands that collide with
  │   built-ins or with each other are skipped with a warning that names the
  │   workload(s)
  ├── NewAppWorkflow uses installed IProjectStack registrations for stack/language selection
  ├── WorkloadListCommand depends on IWorkloadProvider
  └── HelpCommand built last with a back-reference to the constructed root

Invoke (when the user runs a command):
  └── azfunc new app resolves a named project template or IProjectStack (by --stack / project signals /
      single-installed / prompt), then executes the exact installed template identity.
      Adoption may instead select no template and only persist CLI configuration.
```

### Empty State (Today)

Until any workload SDK lands, no `workloads.json` exists in `~/.azure-functions/`, so `IWorkloadProvider.GetWorkloadsAsync` resolves to an empty list. With no workloads installed:

- `azfunc workload list` prints `No workloads installed.`
- `azfunc new app` prints "No stacks installed." and a hint to install one (exit code 1).
- If an installed item template is requested outside an initialized project, `azfunc new <template>` exits 1 and directs the user to run `azfunc new app` first.

## Error Handling

The CLI uses `GracefulException` (defined in `Abstractions`) for all user-facing errors:

```csharp
throw new GracefulException(
    "Failed to create project.",
    verboseMessage: "Check that the .NET SDK is installed.");
```

- `GracefulException` → exit code 1. The message goes to stderr. With `--verbose`, any additional detail also goes to stderr.
- Unhandled exceptions → "An unexpected error occurred", exit code 1
- `Ctrl+C` / `SIGTERM` → exit code 130

## Telemetry

**CLI telemetry export is disabled.** The CLI retains its diagnostic instrumentation but does not register any trace or metric exporters.

### How It Works

- `CliTelemetry` owns a single `ActivitySource` and `Meter`, both named `azure.functions.cli`.
- The root activity wraps the entire command invocation; command name, exit code, OS, and runtime version land as activity tags / resource attributes.
- A `Counter<long>` records command-execution counts with the same dimensions, plus a `Histogram<double>` for command duration in milliseconds.

### Opt-Out

`CliTelemetry.TryGetConnectionString` still evaluates the instrumentation key and opt-out environment variables, but nothing calls it while export is disabled.

### Instrumentation Key

The telemetry instrumentation key is injected at build time via `eng/build/Telemetry.props` as an assembly attribute. Local builds use an all-zeros placeholder. CI builds override via `/p:TelemetryInstrumentationKey=<key>`. Neither enables export.

## CLI Home Directory

The CLI persists configuration, profiles, caches, the version-check stamp, workloads, and the template engine hive under a single CLI home directory. By default this is `~/.azure-functions/`.

- Project-aware host settings bind from the effective configuration: CLI environment variables, user `config.json`, project `local.settings.json`, and project `.func/config.json` in increasing precedence, followed by explicit command-line options. CLI-wide service overrides bind from an environment-only configuration view, so project files cannot redirect template search, package feeds, workload discovery, or update/profile endpoints.
- **Override**: set `FUNC_CLI_HOME` to an absolute path to relocate the entire home (handy for sandboxed CI, devcontainers, or per-user installs that can't write the user profile).
- The env var is read directly (not via `IConfiguration`) so host config, global config, or project `.func/config.json` can't redirect it.
- `FUNC_CLI_WORKLOADS_HOME` overrides the workloads root independently of `FUNC_CLI_HOME`.
- **Build-time**: `-p:FuncHomeBesideBinary=true` changes the default to the `azfunc` executable's own directory (the .NET tool already installs each version into an isolated folder). Nightly builds use this so each installed version keeps isolated workloads and state, and `dotnet tool update` / `uninstall` removes them with the old version.
- **Host secrets**: `azfunc run` passes a per-app folder for file-based secrets at `host/secrets/<app-key>/`, where `<app-key>` is a SHA-256 hash of the project's full path. The CLI sets `FUNC_CLI_SECRETS_PATH` on the host process last, so project settings and deferred worker variables can't override it, and the host fails to start if it's missing. The host creates the folder only when its configured secrets backend uses local files, including sentinel files; runs with no secrets backend don't create it. On Unix, newly created `host/secrets/` and app folders use mode `0700`; existing folders have non-owner and special permission bits removed without changing their owner permission bits. On Windows they inherit the CLI home's permissions.

On Windows, `azfunc run` launches the host through a directory junction if the
host executable path is 260 characters or longer. The junction is named
`func-host-<hash>` under the current user's local application data directory,
where the hash identifies the host workload directory it points to. Runs of the
same host directory share the junction, and each run keeps it open so it can't
be removed or retargeted while in use. The last run to release a junction
removes it, and each `azfunc run` on Windows also prunes any junction no run is
using, such as one left behind by a run that was killed. This requires a filesystem that supports junctions and
write access to the local application data directory. If the junction can't be
used, set `FUNC_CLI_WORKLOADS_HOME` to a short, writable folder and reinstall
the workloads there.

## Version Upgrade Check

At startup, the CLI runs a non-blocking background check for newer v5 releases via the GitHub Releases API.

- **Cache**: Results are cached in `~/.azure-functions/.version-check` with a 24-hour TTL
- **Timeout**: 5-second HTTP timeout, 1-second bounded wait at end of command execution
- **Offline**: Silently skipped if the network is unavailable
- **Scope**: Only checks for v5 releases (tags starting with `5.`), ignoring drafts and prereleases
- **Rate limits**: GitHub allows 60 unauthenticated requests/hour; the 24h cache prevents hitting this

If a newer version is found, a notice is printed after the command completes.

## HTTP Client Defaults

`HttpClientDefaults.AddCliHttpDefaults()` applies a `User-Agent` header (`AzureFunctionsCli/{version} ({os})`) to every `IHttpClientFactory` client. Individual features configure their own timeouts per-client.

## Project and Item Creation

### `azfunc new app`

```
1. Read project identity. For explicitly named project templates, start at azfunc new <template> instead.
2. Resolve the language and stack. When needed, prompt once with eligible installed languages.
3. If all selectors and project signals agree:
   ├── .func/config.json present → complete a missing language on a multi-language stack; otherwise refuse
   ├── host.json only            → adopt; optional adoption template
   └── new project              → require a creation template
4. Ask GetInitTemplateAsync for the default before writes; completion maps to Adopt.
5. Resolve the exact template identity and preflight its arguments/effects, then persist CLI config and generate.
   A null adoption selection skips the engine and only creates/completes CLI config.
```

**Adopt mode** (host.json present, no `.func/config.json`):

`--stack` accepts `StackDescriptor.Identifier`, never a display label or an alternate host spelling.
`FUNCTIONS_WORKER_RUNTIME` in `local.settings.json`, on the other hand, matches only the descriptor's `WorkerRuntime`.
For example `native` matches Go; the config stores `"runtime": "go"`. `--language` / `-l` narrows eligible stacks. If more than one still matches, use `--stack`. An unknown or conflicting value is an error, not a fallback.

The CLI compares the selected stack and language with the detected project's descriptors before writing. Language inputs match a language ID or explicit alias in that stack; the file records the canonical `LanguageIdentifier` only for a multi-language stack. Once `.func/config.json` exists it is authoritative: project resolution does not reinterpret local settings as a CLI ID, implicitly adopt the directory, or rewrite its configuration.

If a multi-language project has no language fingerprint, adoption prompts for the language before creating `.func/config.json`. In a noninteractive session, pass `--language <id>`; without it, init reports the supported IDs and leaves the project untouched. A single-language stack needs no prompt.

Template metadata owns creation parameters and aliases. Use `azfunc new app --output my-app` to scaffold with a default template; `app` accepts no positional template name. Use `azfunc new <template> --output my-app` to name a project template explicitly. Named templates cannot adopt or repair existing projects. Adoption templates may add files but cannot replace existing content. See [Templates Architecture](templates/architecture.md#azfunc-new-app).

Init help lists CLI-owned options, not legacy stack options. `azfunc run` (alias `start`) still groups its contributed options by the owning descriptor's `DisplayName`; built-in/shared options remain general. Stack IDs are matched case-insensitively.

### `azfunc setup`

Use `--features host` for the Functions host, `--features runtime` for the host
and extension bundle, or a stack's CLI identifier for its setup recipe. Installed
manifests and the selected workload source supply the stack-to-package association;
display names, install aliases, and package naming conventions do not.

For an installed stack, the default `latest-compatible` policy upgrades only to
a version of its owning package that still declares that stack for the current
platform and prerelease policy. `--check` uses the same target without installing
it. `--install-policy if-needed` keeps a usable installed stack without querying
the feed for it; if discovery is offline, `latest-compatible` can also keep that
stack and reports why. Before installing a selected version or attaching a RID
implementation to its owner, setup verifies the stack against the package
manifest. A catalog declaration alone cannot replace the active stack.

If a stack has no setup recipe, setup fails before installing any dependencies and
suggests `azfunc workload install <package-id> --exact`. Use `azfunc workload search
--stack` to list packages that declare a stack. Standalone worker features remain
supported; they require a matching worker workload. A missing worker remains
optional for recipes that install a stack.

Setup reads `.func/config.json`'s `stack.runtime` as a CLI identifier. Without that
file, it resolves `FUNCTIONS_WORKER_RUNTIME` from `local.settings.json` against the
declared host runtime. For example, Go declares host runtime `native`, but explicit
selection is `--features go`, and the profile worker key remains `go`.

### `azfunc new`

An exact installed project-template short name can create a project in a new or empty destination. Inside an initialized project, `azfunc new`
creates items and validates that `--language`, when supplied, matches the project. `azfunc new create <template>` follows
the same routing but treats subcommand names as literal template names. Item requests outside initialized projects get
`azfunc new app` guidance without writes.

For item creation, the nearest `.func/config.json` at or above `--output` identifies the project. Generated files still
go to the requested directory, which the template engine creates if missing after successful preflight.
`azfunc new <template> --help` and `azfunc new create <template> --help` show options and examples for the selected template.

```
1. Resolve the existing Functions project and its effective language.
2. Filter installed item templates by language and item type, then select the positional template reference by
   identity, then short name, or by interactive prompt.
3. Bind template-owned options and require a nonblank function name.
4. Run native dry-run preflight, refuse planned output outside the project folder or under `.func/`, and create only
   the selected item's files.
5. Dispatch merged post actions and report generated files, retaining them if an action fails.
```

Creation rejects `--force` and does not offer a JSON format. Use `azfunc new list` to browse templates. A failed or
unsupported post action exits 1; a declined script does not fail the command. The hidden `azfunc init` command only
reports migration guidance, and `azfunc templates` has been removed.
