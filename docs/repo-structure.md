# Repository Structure

This document describes the Azure Functions Core Tools v5 codebase — projects, build system, CI, and how everything fits together.

## Overview

The v5 CLI is built with [System.CommandLine](https://github.com/dotnet/command-line-api) and [Spectre.Console](https://spectreconsole.net/), targeting **.NET 11**. It follows a **workload model** (similar to the `dotnet` CLI) where the base CLI provides core commands and infrastructure while language-specific functionality (templates, init, pack) is delivered via independently installable workload packages. The base CLI, the host that loads workloads, the public abstractions library, and the `azfunc workload install` / `uninstall` commands are all in the tree today; NuGet feed-based acquisition lands in a follow-up PR.

## Project Layout

```
azure-functions-core-tools/
├── src/
│   ├── Func/                          # Main CLI executable (assembly: azfunc)
│   └── Abstractions/                  # Shared types for workload authors (NuGet)
|   └── Workloads/
|       ├── <Name>/                    # Ungrouped workload projects, e.g. Host
|       └── <kind>/
|           └── <Name>/                # Grouped workload projects, e.g. Stacks/Python
├── test/
│   └── Func.Tests/                    # CLI unit tests
|   └── Workloads/
|       ├── <Name>.Tests/              # Ungrouped workload tests
|       └── <kind>/
|           └── <Name>.Tests/          # Grouped workload tests, e.g. Stacks/Python.Tests
├── eng/
│   ├── build/                         # MSBuild props/targets
│   │   ├── Packages.props             # Central package version pins
│   │   ├── Engineering.targets        # Shared build targets
│   │   └── Telemetry.props            # Telemetry key injection
│   └── ci/                            # Azure Pipelines YAML
│       ├── cli-public-build.yml          # CLI PR validation + nightly
│       ├── cli-official-build.yml        # CLI release builds
│       ├── abstractions-public-build.yml # Abstractions PR validation
│       ├── abstractions-official-build.yml # Abstractions release + NuGet pack
│       ├── code-mirror.yml               # Mirror to engineering repo
│       ├── release/                      # Release pipelines for CLI, Abstractions, and workloads
│       └── templates/                    # Shared pipeline templates
├── docs/                              # Developer documentation
└── out/                               # Build artifacts (gitignored)
```

`Azure.Functions.Cli.slnx` solution folders should mirror the source and test
hierarchy for workload projects. Grouped workloads belong under solution
folders like `/src/Workloads/<kind>/` and `/test/Workloads/<kind>/`; ungrouped
workloads use `/src/Workloads/` and `/test/Workloads/`.

## Projects

### Templates documentation and source

Start with [Templates Architecture](templates/README.md) for the proposed `azfunc new app` and `azfunc new` design, historical document status and approval gates.

The Microsoft.TemplateEngine-based `Templater` and its factory live in `src/Func/Templates/Engine/`; `test/Func.Tests/Templates/Engine/` contains their tests. The `azfunc new` command family lives in `src/Func/Commands/New/`. For `azfunc new app`, stacks in `src/Workloads/Stacks/` select exact project template identities, with no handwritten initialization fallback.

Workload roots feed the engine through a read-only provider. Engine settings and the persistent template cache still use the CLI-home `templates` hive. Standalone `azfunc new` management uses that same hive, not a second catalog.

Stack metadata and template selection live in `src/Abstractions/Projects/IProjectStack.cs`; installed metadata is validated by `src/Func/Projects/InstalledProjectStackCatalog.cs`. These source locations do not establish Functions Host Runtime qualification.

### `src/Func` — The CLI Executable

The main tool users install and run. Assembly name is `azfunc`.

| Directory          | Purpose |
|--------------------|---------|
| `Commands/`        | Built-in commands (init, new, pack, start, version, help) + `FuncCliCommand`, `FuncRootCommand`, `SpectreHelpAction`, `WorkloadHints` |
| `Commands/Workload/` | `azfunc workload` parent command + `azfunc workload list` |
| `Console/`         | `IInteractionService` abstraction + Spectre.Console implementation, theme |
| `Common/`          | Shared utilities — `Constants`, `Stacks` (stack registry), `VersionChecker` |
| `Hosting/`         | `DefaultFunctionsCliBuilder` (internal `FunctionsCliBuilder` impl), `BuiltInCommands` DI registrations, and `WorkloadRegistration` (workload bootstrap seam) |
| `Workloads/`       | `ExternalCommand` — internal `FuncCliCommand` adapter that wraps a workload-supplied `FuncCommand` and carries the owning `WorkloadInfo`. `WorkloadDetectorContribution` mirrors the same pattern for `IProjectDetector` registrations. |
| `Workloads/Resolution/` | `IWorkloadResolver` + supporting types (`ILocalSettingsReader`, `IDirectoryMarkerMatcher`) implementing the spec §5.2 resolution algorithm |
| `Workloads/Invocation/` | `IWorkloadInvoker` + `WorkloadProtocolException` implementing the spec §6.3 invocation error contract (id-prefixed messages, "please file an issue" hint for protocol failures) |
| `Telemetry/`       | `CliTelemetry` (ActivitySource + Meter), activity / metric extensions (export currently disabled) |
| `Program.cs`       | Entry point — host, telemetry, command tree, error handling |
| `Parser.cs`        | Command tree composition — resolves every `FuncCliCommand` from DI, partitions into built-ins (`IBuiltInCommand`) and workload-contributed (`ExternalCommand`), wires Spectre help |

### `src/Abstractions` — Workload Contracts

A packable NuGet library (`Azure.Functions.Cli.Abstractions`) hosting the public types workload authors program against. Workload authors reference this package — they never reference `Func` cli directly.

#### Public API tracking

Until GA, record the API (including nullable annotations) in `PublicAPI.Unshipped.txt`; `PublicAPI.Shipped.txt` contains only `#nullable enable`. To add an API, use the IDE code fix for RS0016 or run `dotnet format analyzers src/Abstractions/Abstractions.csproj --diagnostics RS0016`, then review the diff. If an API is removed before GA, delete its entry from Unshipped. After GA, mark removals from Shipped with the `*REMOVED*` prefix in Unshipped.

At GA and each subsequent release, run the promotion script (not during preview development):

```powershell
pwsh ./eng/scripts/mark-api-shipped.ps1 -WhatIf
pwsh ./eng/scripts/mark-api-shipped.ps1
```

The script defaults to `src/Abstractions` regardless of the current directory. It merges and deduplicates entries in ordinal order, applies `*REMOVED*` entries, and preserves `#nullable enable` as the first line in both files. Unshipped is reset to just that header. Both input files must already have the header. It prints the number of API additions and removals, including under `-WhatIf`. Review the resulting diff before committing it. Use `-ProjectDirectory <directory>` to target another baseline pair.

See the [Public API Analyzer guide](https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/PublicApiAnalyzers/PublicApiAnalyzers.Help.md) for details.

`src/Abstractions/Directory.Version.props` sets the Abstractions package version prefix independently of the CLI version. The Abstractions assembly version uses the same major and minor numbers; package patch versions and prerelease suffixes do not change the assembly version. After GA, increase the contract minor version for additive public API changes and the major version for removals or other breaking changes. The Abstractions contract-version workflow checks public API changes in pull requests against this policy.

| File / Type | Role |
|-------------|------|
| `Common/GracefulException` | User-friendly exception with optional verbose detail; drives non-zero exit codes |
| `Workloads/IWorkload` | Workload entry point — identity properties + `Configure(FunctionsCliBuilder)` |
| `Workloads/FunctionsCliBuilder` | DI seam (abstract base) — `Services` for plain DI plus `RegisterCommand(...)` overloads for top-level commands |
| `Commands/FuncCommand` | Parser-independent base for workload-contributed top-level commands (Name, Description, Options, Arguments, Subcommands, ExecuteAsync) |
| `Commands/FuncCommandOption`, `FuncCommandArgument`, `FuncCommandInvocationContext` | Typed descriptors and the invocation context used by `FuncCommand` |
| `Commands/IFuncCommandOptionValues`, `Projects/IStartHostOptionContributor` | Read declared options and contribute stack-specific `run`/`start` configuration without a parser dependency |
| `Projects/IProjectStack` | Stack metadata and exact init template selection |
| `Projects/ProjectInitContext`, `ProjectInitOperation` | Resolved facts for Create or Adopt template selection |

## Build System

| File | Purpose |
|------|---------|
| `global.json` | Pins .NET SDK 11.0.100, allows prerelease |
| `Directory.Build.props` | Defines `RepoRoot`, `ArtifactsPath=out/`, publish/package paths |
| `Directory.Build.targets` | Imports `eng/build/Engineering.targets` |
| `Directory.Packages.props` | Enables Central Package Management, imports `eng/build/Packages.props` |
| `eng/build/Packages.props` | Pins all NuGet package versions centrally |
| `eng/build/Telemetry.props` | Injects telemetry instrumentation key as assembly attribute |
| `src/Directory.Build.props` | Sets `IsPackable=true`, package output to `out/pkg/` |

Each project also has its own `Directory.Version.props` for independent versioning.

### Build Commands

```bash
dotnet restore                          # Restore packages
dotnet build                            # Build all projects in the solution
dotnet test                             # Run all tests
dotnet publish src/Func/                # Publish CLI for distribution
```

### Output Structure

```
out/
├── bin/          # Build output (per-project subdirectories)
├── pub/          # Publish output
└── pkg/          # Package output
```

## CI Pipelines

Each component has its own CI pipeline with **path-scoped triggers**, enabling independent build and release cadences.

| Pipeline | File | Triggers On |
|----------|------|-------------|
| CLI public build | `eng/ci/cli-public-build.yml` | PRs touching the CLI, nightly schedule |
| CLI official build | `eng/ci/cli-official-build.yml` | Release branches |
| Abstractions public | `eng/ci/abstractions-public-build.yml` | PRs touching `src/Abstractions/` |
| Abstractions official | `eng/ci/abstractions-official-build.yml` | Release builds, NuGet pack |
| Workload release | `eng/ci/release/official-release.workload.*.yml` | Manual workload package releases |
| Code mirror | `eng/ci/code-mirror.yml` | Mirror to engineering repo |

## Test Patterns

- **Framework**: xUnit + NSubstitute
- **`TestInteractionService`**: In-memory `IInteractionService` that captures all output and returns deterministic values for prompts
- **Temp directories**: Tests that touch the filesystem create temp dirs and clean up via `IDisposable`

```bash
dotnet test                             # All projects
dotnet test test/Func.Tests/        # CLI tests only
```

## Branching Strategy

| Branch | Purpose |
|--------|---------|
| `main` | Stable v4 release branch |
| `vnext` | Base branch for v5 development |
