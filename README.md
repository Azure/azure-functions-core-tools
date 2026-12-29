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

Both scripts auto-detect your OS and architecture, download the latest 5.x release from the Azure Functions CDN, and install to `~/.azure-functions`.

> By default the installers resolve the latest stable 5.x release. Add `-Prerelease` / `--prerelease` (see below) to include pre-releases.

Run **`azfunc`** for v5. The standalone installers leave the Core Tools v4 `func` command alone and no longer create a `func5` wrapper. The npm packages also provide `azfun` and `azurefunctions`.

If you installed an earlier v5 preview as `func`, rerun the installer or update through your package manager. Replace `func` or `func5` with `azfunc` in scripts that target v5, including the `start` script in existing Node.js projects. Your `.func` project configuration and `FUNC_CLI_*` environment variables stay the same.

To install a preview that shipped as `func`, use that release's installer. `azfunc update` only installs releases that ship `azfunc`.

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

To chain commands after the installer (e.g., in CI pipelines or Dockerfiles), source the updated PATH and then run `azfunc` directly:

**PowerShell:**

```powershell
iex "& { $(irm https://aka.ms/func-cli/install.ps1) }"
azfunc workload install dotnet
```

**Bash:**

```bash
curl -sSL https://aka.ms/func-cli/install.sh | bash
source ~/.bashrc
azfunc workload install node
```

The install script adds `~/.azure-functions` to your PATH automatically. On Windows, PowerShell updates the current session immediately. On macOS and Linux, source your shell profile or open a new terminal before running `azfunc`.

In GitHub Actions, the installer also appends the install dir to `$GITHUB_PATH`, so `azfunc` is on PATH in subsequent steps without needing to source anything.

## Usage

```bash
azfunc <command> [arguments] [options]
```

| Command | Description |
|---------|-------------|
| `azfunc new app [--output <path>]` | Create, adopt, or repair a Functions project |
| `azfunc new [template] [--output <path>]` | Add a function or create a project from a named template |
| `azfunc new list` | List installed templates |
| `azfunc run [path]` | Start the Functions host locally (alias: `azfunc start`) |
| `azfunc workload install <id>` | Install a language workload |
| `azfunc workload list` | List installed workloads |
| `azfunc version` | Display version information |
| `azfunc help [command]` | Display help for a command |

Use `azfunc new app --output my-app` to scaffold with the default template for
the selected language. `--language` (`-l`) selects an installed language;
use `--stack` if more than one installed stack supports it. Without `--output`
(`-o`), creation targets the current directory. Inside an initialized project,
`azfunc new <template>` creates an item. It finds the nearest `.func/config.json`
at or above the output directory and can create a missing subdirectory after
preflight succeeds. To use a named project template, target a new or empty
directory outside an initialized project. Use `azfunc new create <template>` if
the name matches a subcommand such as `app` or `list`. Add `--help` after a
template name to see its options and examples without creating files.

`azfunc run` uses a full-screen log dashboard in supported interactive terminals.
Scroll with the mouse or keyboard, drag to select logs, and press Ctrl+C to copy
a selection or stop the host when nothing is selected. Use `--no-tui` for
streaming text or `--format=json` for NDJSON. See
[output modes and controls](docs/func-start-output-modes.md) for history limits,
clipboard behavior, and terminal compatibility.

## Architecture

The Template Engine infrastructure is implemented under `src/Func/Templates/Engine` using `Microsoft.TemplateEngine`.
`azfunc new` filters installed item templates by the project's effective language and checks the selected template's
native constraints against attributes read from the current project files. Only `Allowed` proceeds to option binding
and native preflight; a refused template writes no project files. Creation does not support `--force`.
`azfunc new` reads these attributes once, before it selects a template. If the stack can't read them (for example, from a
malformed `package.json`) or returns an invalid attribute, `azfunc new` exits 1 before selecting any template, including
templates without constraints, and writes nothing.

Item creation requires an initialized Functions project. Use `azfunc new app` first to initialize or adopt a project.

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
azfunc <command>
```

### Package as a .NET tool

From the repository root, build and install the tool from the local package output:

```bash
dotnet pack src/Func/Func.csproj -c Release -p:PackFuncAsTool=true
dotnet tool install --global Azure.Functions.Cli --source ./out/pkg/release --prerelease
azfunc --version
```

Packing produces an `Azure.Functions.Cli` pointer package and one self-contained
package per supported runtime. The .NET SDK selects the matching package when
installing the tool. When publishing to a feed, publish the runtime packages
before the pointer. Update a global tool installation with
`dotnet tool update --global Azure.Functions.Cli` using the same feed.

### Set Up Language Workloads

`azfunc setup` installs the host and the selected language's stack and worker workloads,
plus templates and extension bundles where applicable. Supported stacks are `dotnet`,
`node`, `python`, `go`, `java`, and `powershell`. For example:

```bash
azfunc setup --features java --yes
azfunc setup --features powershell --yes
```

In an existing project, setup uses its configured runtime when `--features` is omitted.
The interactive picker shows friendly names such as `.NET` and `Node.js`; the
"Already installed" list also shows stack identifiers, for example `node (Node.js)`.
Command-line arguments and configuration continue to use stack identifiers such as
`dotnet` and `node`.
`azfunc setup --check` checks the same dependencies without installing them and returns
a nonzero exit code when a required stack workload is missing.

### Run Locally with Workloads

One-time bootstrap (per workload you want to test, into ./.debug-workloads/):

```bash
dotnet build src/Func/Func.csproj
dotnet build src/Workloads/Stacks/Node/Workloads.Node.csproj \
 -t:DeployForDebug -p:FuncCliEnsureWorkloadInstalled=true
```

That packs the workload, runs `azfunc workload install` against `./.debug-workloads/`, and drops the freshly built DLL+PDB into the install dir.

Inner loop (after editing workload source, no re-install, no pack):

```bash
dotnet build src/Workloads/Stacks/Node/Workloads.Node.csproj -t:DeployForDebug
```

> Just copies the new DLL+PDB over the installed one.

Run the CLI against that home:

```bash
export FUNC_CLI_WORKLOADS_HOME="$PWD/.debug-workloads"
./out/bin/Func/debug/azfunc <args>
```

#### One-shot script

`eng/scripts/debug-workloads.ps1` wraps the above for every workload in the repo, so you can bootstrap a full home in one command:

```bash
pwsh ./eng/scripts/debug-workloads.ps1                  # all workloads
pwsh ./eng/scripts/debug-workloads.ps1 -Project Node    # just one
pwsh ./eng/scripts/debug-workloads.ps1 -Feature node    # everything `azfunc setup --features node` installs
pwsh ./eng/scripts/debug-workloads.ps1 -Clean           # wipe + reinstall
```

`-Feature` accepts `host`, `runtime`, `dotnet`, `node`, `python`, `go`, `java`, `powershell` (or any combination, deduped).

Inner loop with the script (sub-second, copy-only):

```bash
pwsh ./eng/scripts/debug-workloads.ps1 -Project Node -SkipFuncBuild
```

Reach for the `build-workloads` skill instead when what you're testing is `azfunc workload install` itself (feed resolution, manifest behaviour, etc.). Otherwise the script above is faster because it skips the NuGet feed.

### Publish a Self-Contained Build

```bash
dotnet publish src/Func/Func.csproj -c Release -r osx-arm64
./out/pub/Func/release_osx-arm64/azfunc --version
```

Common runtime identifiers: `osx-arm64`, `osx-x64`, `linux-x64`, `win-x64`

## Branches

| Branch | Description |
|--------|-------------|
| `main` | v4 — current stable release |
| `vnext` | v5 — next-generation CLI rebuild |

## Documentation

- [Templates Architecture](docs/templates/README.md) — template design, document status, and review gates.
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
