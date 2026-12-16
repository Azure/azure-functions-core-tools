![Azure Functions Logo](https://raw.githubusercontent.com/Azure/azure-functions-core-tools/refs/heads/main/eng/res/functions.png)

|Branch|Status|
|------|------|
|main|[![Build Status](https://dev.azure.com/azfunc/public/_apis/build/status%2Fazure%2Fazure-functions-core-tools%2Fcoretools.public?repoName=Azure%2Fazure-functions-core-tools&branchName=main)](https://dev.azure.com/azfunc/public/_build/latest?definitionId=579&repoName=Azure%2Fazure-functions-core-tools&branchName=main) |
|vnext|[![Build Status](https://dev.azure.com/azfunc/public/_apis/build/status%2Fazure%2Fazure-functions-core-tools%2Fcoretools.public?repoName=Azure%2Fazure-functions-core-tools&branchName=vnext)](https://dev.azure.com/azfunc/public/_build/latest?definitionId=579&repoName=Azure%2Fazure-functions-core-tools&branchName=vnext)|

# Azure Functions CLI

The Azure Functions CLI provides a local development experience for creating, developing, testing, running, and debugging Azure Functions.

## Installation

### One-line install

**PowerShell** (Windows, macOS, Linux):

```powershell
irm https://aka.ms/func-cli/install.ps1 | iex
```

**Bash** (macOS, Linux):

```bash
curl -sSL https://aka.ms/func-cli/install.sh | bash
```

Both scripts auto-detect your OS and architecture, download the latest 5.x release from GitHub, and install to `~/.azure-functions`.

> v5 is currently pre-release only. Add `--prerelease` / `-Prerelease` (see below) until the first stable 5.x ships.

If a v4 `func` is already on PATH (e.g., from npm), the installer leaves it as the default and installs a `func5` wrapper alongside so you can run v5 side-by-side without breaking v4.

### Options

Pass flags to the installer using the patterns below. The PowerShell script also supports `-WhatIf` to preview changes without writing anything, plus the standard `-Verbose`, `-SkipPath`, and `-KeepArchive` switches; the Bash script exposes the same via `--dry-run`, `--verbose`, `--skip-path`, `--keep-archive`, and prints the full list with `--help`.

| Option | PowerShell | Bash |
|--------|-----------|------|
| Include pre-releases | `iex "& { $(irm https://aka.ms/func-cli/install.ps1) } -Prerelease"` | `curl -sSL https://aka.ms/func-cli/install.sh \| bash -s -- --prerelease` |
| Specific version | `iex "& { $(irm https://aka.ms/func-cli/install.ps1) } -Version 5.0.0"` | `curl -sSL https://aka.ms/func-cli/install.sh \| bash -s -- --version 5.0.0` |
| Custom install dir | `iex "& { $(irm https://aka.ms/func-cli/install.ps1) } -InstallPath ~/my-tools"` | `curl -sSL https://aka.ms/func-cli/install.sh \| bash -s -- --install-path ~/my-tools` |
| Preview without writing | `iex "& { $(irm https://aka.ms/func-cli/install.ps1) } -WhatIf"` | `curl -sSL https://aka.ms/func-cli/install.sh \| bash -s -- --dry-run` |
| Show help | `iex "& { $(irm https://aka.ms/func-cli/install.ps1) } -Help"` | `curl -sSL https://aka.ms/func-cli/install.sh \| bash -s -- --help` |

The Bash script also still honours the legacy environment variables (`VERSION`, `PRERELEASE=true`, `INSTALL_DIR`, `FORCE=true`, `SOURCE`) for back-compat. Flags take precedence.

### Unattended install

To chain commands after the installer (e.g., in CI pipelines or Dockerfiles), source the updated PATH and then run `func` directly:

**PowerShell:**

```powershell
iex "& { $(irm https://aka.ms/func-cli/install.ps1) }"
func workload install dotnet
```

**Bash:**

```bash
curl -sSL https://aka.ms/func-cli/install.sh | bash
source ~/.bashrc
func workload install node
```

The install script adds `~/.azure-functions` to your PATH automatically. In PowerShell, the current session is updated immediately. In Bash, you need to `source` your shell profile to pick up the change before running `func`.

In GitHub Actions, the installer also appends the install dir to `$GITHUB_PATH`, so `func` is on PATH in subsequent steps without needing to source anything.

## Usage

```bash
func <command> [arguments] [options]
```

| Command | Description |
|---------|-------------|
| `func init [template-name] [--output <path>]` | Initialize a new Azure Functions project |
| `func new [template] [--output <path>]` | Add a function to an existing Functions project |
| `func run [path]` | Start the Functions host locally (alias: `func start`) |
| `func workload install <id>` | Install a language workload |
| `func workload list` | List installed workloads |
| `func version` | Display version information |
| `func help [command]` | Display help for a command |

`func init` uses the current directory unless `--output` (or `-o`) specifies a
destination. A positional argument selects an installed template by short name,
so replace the former `func init my-app` directory syntax with
`func init --output my-app`. For a fresh scaffold, point `--output` at a new
or empty directory.

`func run` uses a full-screen log dashboard in supported interactive terminals.
Scroll with the mouse or keyboard, drag to select logs, and press Ctrl+C to copy
a selection or stop the host when nothing is selected. Use `--no-tui` for
streaming text or `--format=json` for NDJSON. See
[output modes and controls](docs/func-start-output-modes.md) for history limits,
clipboard behavior, and terminal compatibility.

## Architecture

The Template Engine infrastructure is implemented under `src/Func/Templates/Engine` using `Microsoft.TemplateEngine`.
`func new` filters installed item templates by the project's effective language and checks the selected template's
native constraints against attributes read from the current project files. Only `Allowed` proceeds to option binding
and native preflight; a refused template writes no project files, including with `--force`.
`func new` reads these attributes once, before it selects a template. If the stack can't read them (for example, from a
malformed `package.json`) or returns an invalid attribute, `func new` exits 1 before selecting any template, including
templates without constraints, and writes nothing, as `func init` stops before it runs a template.

`func new --list` remains unavailable. `func new` skips first-run setup and fails without modifying a directory that is
not a recognized Functions project.

`func init`, setup, and Functions runtime execution remain available.

The v5 CLI is a ground-up rebuild using:

- **System.CommandLine 3.0.0** — command parsing (following the dotnet CLI model)
- **Spectre.Console** — rich terminal output (tables, prompts, spinners)
- **Dependency Injection** — Microsoft.Extensions.DependencyInjection
- **.NET 11** — target framework
- **Workload model** — core CLI + optional language workloads (dotnet, node, python, etc.)

## Project Structure

```
src/
  Func/                    # CLI application
    Commands/              # Command definitions (one file per command)
    Console/               # Console output abstractions (Spectre wrappers)
    Workloads/             # Workload engine (contracts, manager, manifest)
    Program.cs             # Entry point with DI wiring
    Parser.cs              # Command tree composition
  Abstractions/            # Public abstractions
  Workloads/
    <kind>/<Name>/         # An individual grouped workload
    <Name>/                # An individual ungrouped workload
test/
  Func.Tests/              # Unit tests core cli (xUnit + NSubstitute)
  Workloads/
    <kind>/<Name>.Tests/   # Unit tests for a grouped workload
    <Name>.Tests/          # Unit tests for an ungrouped workload
eng/
  build/                   # MSBuild props and targets
  ci/                      # CI pipeline definitions (Azure DevOps)
  scripts/                 # Build and validation scripts
  res/                     # Resources (icons, MSI assets)
docs/
  cli-architecture.md      # CLI architecture
  repo-structure.md        # Repository navigation
  templates/README.md      # Templates Architecture entry point (proposed)
Azure.Functions.Cli.slnx   # Solution file
```

## Development

**Prerequisites:** .NET 11 SDK (see `global.json` for the exact version)

### Build

```bash
dotnet restore
dotnet build
```

### Test

```bash
dotnet test
```

### Run Locally

```bash
# Option 1 — dotnet run
dotnet run --project src/Func -- <command> [args]

# Option 2 — add to PATH
export PATH="$PATH:$(pwd)/out/bin/Func/debug"
func <command>
```

### Package as a .NET tool

From the repository root, build and install the tool from the local package output:

```bash
dotnet pack src/Func/Func.csproj -c Release -p:PackFuncAsTool=true
dotnet tool install --global Azure.Functions.Cli --source ./out/pkg/release --prerelease
func --version
```

Packing produces an `Azure.Functions.Cli` pointer package and one self-contained
package per supported runtime. The .NET SDK selects the matching package when
installing the tool. When publishing to a feed, publish the runtime packages
before the pointer. Update a global tool installation with
`dotnet tool update --global Azure.Functions.Cli` using the same feed.

### Set Up Language Workloads

`func setup` installs the host and the selected language's stack and worker workloads,
plus templates and extension bundles where applicable. Supported stacks are `dotnet`,
`node`, `python`, `go`, `java`, and `powershell`. For example:

```bash
func setup --features java --yes
func setup --features powershell --yes
```

In an existing project, setup uses its configured runtime when `--features` is omitted.
The interactive picker shows friendly names such as `.NET` and `Node.js`; the
"Already installed" list also shows stack identifiers, for example `node (Node.js)`.
Command-line arguments and configuration continue to use stack identifiers such as
`dotnet` and `node`.
`func setup --check` checks the same dependencies without installing them and returns
a nonzero exit code when a required stack workload is missing.

### Run Locally with Workloads

One-time bootstrap (per workload you want to test, into ./.debug-workloads/):

```bash
dotnet build src/Func/Func.csproj
dotnet build src/Workloads/Stacks/Node/Workloads.Node.csproj \
 -t:DeployForDebug -p:FuncCliEnsureWorkloadInstalled=true
```

That packs the workload, runs func workload install against `./.debug-workloads/`, and drops the freshly built DLL+PDB into the install dir.

Inner loop (after editing workload source, no re-install, no pack):

```bash
dotnet build src/Workloads/Stacks/Node/Workloads.Node.csproj -t:DeployForDebug
```

> Just copies the new DLL+PDB over the installed one.

Run the CLI against that home:

```bash
export FUNC_CLI_WORKLOADS_HOME="$PWD/.debug-workloads"
./out/bin/Func/debug/func <args>
```

#### One-shot script

`eng/scripts/debug-workloads.ps1` wraps the above for every workload in the repo, so you can bootstrap a full home in one command:

```bash
pwsh ./eng/scripts/debug-workloads.ps1                  # all workloads
pwsh ./eng/scripts/debug-workloads.ps1 -Project Node    # just one
pwsh ./eng/scripts/debug-workloads.ps1 -Feature node    # everything `func setup --features node` installs
pwsh ./eng/scripts/debug-workloads.ps1 -Clean           # wipe + reinstall
```

`-Feature` accepts `host`, `runtime`, `dotnet`, `node`, `python`, `go`, `java`, `powershell` (or any combination, deduped).

Inner loop with the script (sub-second, copy-only):

```bash
pwsh ./eng/scripts/debug-workloads.ps1 -Project Node -SkipFuncBuild
```

Reach for the `build-workloads` skill instead when what you're testing is `func workload install` itself (feed resolution, manifest behaviour, etc.). Otherwise the script above is faster because it skips the NuGet feed.

### Publish a Self-Contained Build

```bash
dotnet publish src/Func/Func.csproj -c Release -r osx-arm64
./out/pub/Func/release_osx-arm64/func --version
```

Common runtime identifiers: `osx-arm64`, `osx-x64`, `linux-x64`, `win-x64`

## Branches

| Branch | Description |
|--------|-------------|
| `main` | v4 — current stable release |
| `vnext` | v5 — next-generation CLI rebuild |

## Documentation

- [Templates Architecture](docs/templates/README.md) — proposed design for `func init` and `func new`, document status and review gates; not implementation approval.
- [Code and test Azure Functions locally](https://docs.microsoft.com/azure/azure-functions/functions-run-local)
- [Contributing Guide](CONTRIBUTING.md)
- [Design proposals](proposed/)

Files under `proposed/` capture design intent while a design is being shaped and reviewed, so they may lag the current implementation. Submit new proposals against `vnext`; after a design is accepted and implemented, move it to `accepted/` in a follow-up change.

## Telemetry

The Azure Functions CLI collects usage data in order to help us improve your experience.
The data is anonymous and doesn't include any user specific or personal information. The data is collected by Microsoft.

You can opt-out of telemetry by setting the `FUNC_CLI_TELEMETRY_OPTOUT` environment variable to any value other than `no`, `n`, `0`, `false`, or `off`. The legacy `FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT` variable from Core Tools v4 is still honored.

These values are case-insensitive and ignore surrounding whitespace. An unset or empty variable does not opt out; a whitespace-only value does. If either variable opts out, telemetry is disabled regardless of the other variable's value.

[Microsoft privacy statement](https://privacy.microsoft.com/privacystatement)

## Screen-reader friendly output

Set the `FUNC_CLI_ACCESSIBLE_OUTPUT` environment variable to `1` to print tables and option lists as one labeled line per row (for example, `Option: --verbose, Description: Enable verbose output`), so screen readers keep column context. `func start` also streams labeled function rows instead of opening the compact dashboard, even on an interactive terminal. Explicit `--format=json` is unchanged. Use `export FUNC_CLI_ACCESSIBLE_OUTPUT=1` in a POSIX shell or `$env:FUNC_CLI_ACCESSIBLE_OUTPUT = "1"` in PowerShell. Unset the variable to restore the default output.

## License

This project is under the benevolent umbrella of the [.NET Foundation](http://www.dotnetfoundation.org/) and is licensed under [the MIT License](LICENSE).

This project has adopted the [Microsoft Open Source Code of Conduct](https://opensource.microsoft.com/codeofconduct/). For more information see the [Code of Conduct FAQ](https://opensource.microsoft.com/codeofconduct/faq/) or contact [opencode@microsoft.com](mailto:opencode@microsoft.com) with any additional questions or comments.

## Contact Us

For questions on Azure Functions or the tools:

- [Azure Functions Q&A Forum](https://docs.microsoft.com/answers/topics/azure-functions.html)
- [Azure-Functions tag on StackOverflow](http://stackoverflow.com/questions/tagged/azure-functions)
- [File bugs on GitHub](https://github.com/Azure/azure-functions-core-tools/issues)
