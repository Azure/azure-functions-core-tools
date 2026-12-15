# Azure Functions CLI v5 command reference

This page lists the commands and options of the Azure Functions CLI v5 (`func` 5.x). For a walkthrough, see [Get started](getting-started.md).

Template options aren't part of `func init --help` or `func new --help`. To see a template's options and their defaults, run `func templates details <template>`.

## Global

```text
func <command> [path] [options]
```

| Option | Description |
| --- | --- |
| `--verbose` | Enable verbose output. `func --verbose` with no command prints a table with the version, build, runtime, OS and architecture. |
| `--help`, `-h` | Show help. |
| `--version` | Show the CLI version. |

Commands: [`init`](#func-init), [`new`](#func-new), [`templates`](#func-templates), [`run`](#func-run), [`update`](#func-update), [`profile`](#func-profile), [`setup`](#func-setup) and [`workload`](#func-workload). `func` with no arguments shows the same help as `func --help`.

These commands aren't listed in help:

| Command | Description |
| --- | --- |
| `func help [command]` | Show help for a command, for example `func help workload install`. |
| `func version` | Same as `func --version`. |
| `func start [path] [options]` | Alias of `func run`, with the same arguments and options. |
| `func pack`, `func publish` | Not supported in v5. They print guidance for deploying with the Azure CLI or v4 and exit with code 1. |

Commands that print data take `--format`. There's no `--json` option, and `--output` is a folder on `init` and `new`.

## func init

Create a Functions project from a project template.

```text
func init [template-name] [options]
```

| Argument or option | Description |
| --- | --- |
| `<template-name>` | Short name of a project template, such as `javascript`, `typescript`, `python`, `csharp`, or the short name of an installed sample template. `func templates list` shows these in its Project templates table. It isn't a folder; use `--output` for the folder. |
| `--output`, `-o` | The folder to create the project in. Default: the current folder. `func init` doesn't overwrite an existing project; to start over, use a new or empty folder. |
| `--stack`, `-s` | The stack to use. Supported values are the installed stacks: `dotnet`, `go`, `node`, `powershell`, `python`. |
| `--name`, `-n` | The name of the function app project. |
| `--language`, `-l` | The programming language: `csharp`, `fsharp`, `go`, `javascript`, `powershell`, `python` or `typescript`, depending on the installed stacks. |
| `--allow-scripts` | Template scripts: `yes` runs them without asking, `no` skips them, `prompt` asks before each one. Default: `prompt` in an interactive console, otherwise `no`. A skipped script doesn't fail the command; its manual steps are printed instead. |

`--stack` takes a stack ID. Host runtime names such as `dotnet-isolated` aren't stack IDs. When no installed stack matches, `func init` lists the installed stacks and suggests `func workload search --stack`.

Template options go on the same command line, for example `func init --stack node --language typescript --no-http --output my-app`.

### Project template options

| Template | Options (default) |
| --- | --- |
| `javascript`, `typescript` | `--no-http` (false): leave out the sample HTTP function. `--no-bundles` (false). `--bundles-channel`, `-c`: `Stable` (default), `Preview` or `Experimental`. `func init` runs `npm install`, so `npm` must be on `PATH`. |
| `python` | `--package-manager`: `pip` or `uv` (default: the detected manager, otherwise uv). `--python-version` (`3.15`): the Python version to pin for uv. Projects declare `requires-python = ">=3.11"`. `host.json` uses the stable extension bundle `[4.*, 5.0.0)`. |
| `csharp` | `--target-framework`, `-tfm`: `net10.0` (default) or `net11.0`. `--no-http` (false). `--no-telemetry` (false). |
| `fsharp` | `--target-framework`, `-tfm`: `net10.0` (default). `--no-http` (false). `--no-telemetry` (false). |
| `go` | `--module`: the Go module path (default: derived from the project name). `--no-http` (false). `host.json` uses the stable extension bundle. |
| `powershell` | `--no-http` (false). `--runtime-version`: `7.6` (default). `--managed-dependencies` (false): add `requirements.psd1`. `--managed-identity` (false). `--enable-azurerm-alias` (false). `--no-bundles` (false). `--bundles-channel`, `-c`: `Stable` (default), `Preview` or `Experimental`. |

## func new

Create a function from a template in an existing project.

```text
func new [template] [options]
```

| Argument or option | Description |
| --- | --- |
| `<template>` | The template's short name or identity, such as `httptrigger`. |
| `--output`, `-o` | The project folder. Default: the current folder. It must contain `.func/config.json`; run `func init` first. |
| `--name`, `-n` | The function name. |
| `--force` | Overwrite files that the template creates. The rest of the project isn't changed. |
| `--non-interactive` | Don't prompt for input. |
| `--allow-scripts` | `yes`, `no` or `prompt`, as for `func init`. If you decline a script, the function is still created and the manual steps are printed. |
| `--list`, `-l` | Not available yet. Use `func templates list`. |
| `--format` | Output: `plain` (default) or `json`. |

Template options go on the same command line, for example `func new httptrigger --name HttpExample --auth-level anonymous`. `func new <template> --help` doesn't list them; use `func templates details <template>`.

Every file a template writes must be inside the project folder and outside `.func/`, even with `--force`. Otherwise `func new` stops without writing anything.

### Function template options

The JavaScript, TypeScript, Python and C# stacks share these templates and options, with two differences: C# and Python list the `--auth-level` values as `Function`, `Anonymous` and `Admin` (lowercase works too), and only JavaScript and TypeScript have `--consumer-group`.

| Short name | Options (default) |
| --- | --- |
| `httptrigger` | `--auth-level`: `function` (default), `anonymous` or `admin`. |
| `timertrigger` | None. |
| `blobtrigger` | `--connection` (`AzureWebJobsStorage`), `--path` (`samples-workitems`). |
| `eventgridblobtrigger` | `--connection` (`AzureWebJobsStorage`), `--path` (`samples-workitems`). |
| `eventgridtrigger` | None. |
| `queuetrigger` | `--connection` (`AzureWebJobsStorage`), `--queue-name` (`myqueue-items`). |
| `eventhubtrigger` | `--connection` (`EventHubConnection`), `--event-hub-name` (`samples-workitems`), `--consumer-group` (`$Default`, JavaScript and TypeScript only). |
| `cosmosdbtrigger` | `--connection` (`CosmosDBConnection`), `--database-name` (`databaseName`), `--container-name` (`containerName`). |
| `servicebusqueuetrigger` | `--connection` (`ServiceBusConnection`), `--queue-name` (`myqueue`). |
| `servicebustopictrigger` | `--connection` (`ServiceBusConnection`), `--topic-name` (`mytopic`), `--subscription-name` (`mysubscription`). |

Node.js function templates need a project that uses the Node.js v4 programming model, which `func init` creates.

PowerShell has `httptrigger` (`--auth-level`, as above), `timertrigger`, `queuetrigger` and `blobtrigger` (options as above). Each function is a folder with `function.json` and `run.ps1`.

## func templates

Search and list templates, and manage template packages. These commands don't need a project.

| Command | Arguments and options |
| --- | --- |
| `func templates search <name>` | Search the online template index. `<name>` is required and matches template names and short names, ignoring case. Results show the template, short names, language, stacks, package ID and version. `--format`: `default` (table) or `json`. `--force-refresh`: download a fresh index instead of using the cached one. |
| `func templates install <package-id>` | Install a template package, by default the latest stable version. `--version`: an exact version, including prerelease versions. `--source`: a NuGet V3 feed URL (HTTP or HTTPS); default: nuget.org. `--prerelease`: include prerelease versions when resolving the latest version. |
| `func templates uninstall <package-id>` | Uninstall a template package. |
| `func templates list [filter]` | List installed templates, optionally filtered by name or short name. The default output has two tables: Project templates, for `func init <short-name>`, and Item templates, for `func new <short-name>`. `--format`: `default` (tables) or `json`. `--ignore-constraints`: include templates whose stack isn't installed, which are hidden by default. When every matching template is hidden, the command says how many. |
| `func templates details <template>` | Show a template's package and options. `<template>` is an identity, name or short name; when it matches more than one template, all of them are shown. Only installed templates are shown. `--format`: `default` (table) or `json`. |
| `func templates update [package-id]` | Update one or all template packages from the feed they were installed from. `--check-only`, `--dry-run`: check for updates without changing anything. |

### Sample templates

Quickstart sample apps are template packages named `Azure.Functions.Templates.*`. To create one:

```console
func templates search typescript-http
func templates install Azure.Functions.Templates.HttpTypeScript
func init functions-quickstart-typescript-http --output qs-app
```

## func run

Start the Functions host for a project. `func start` is an alias.

```text
func run [path] [options]
```

| Argument or option | Description |
| --- | --- |
| `<path>` | The project folder. Default: the current folder. |
| `--port`, `-p` | The port to listen on. Default: 7071. |
| `--address` | The local IP address to bind to. Default: `127.0.0.1`. |
| `--cors` | A comma-separated list of CORS origins. |
| `--cors-credentials` | Allow cross-origin authenticated requests. |
| `--functions` | A function to load. Repeat it to load more: `--functions A --functions B`. |
| `--no-build` | Don't build the project before running it. |
| `--enable-auth` | Enable full authentication handling. |
| `--profile` | The profile to apply when resolving the host, worker and bundle versions. |
| `--host-version`, `-v` | The host version to use, for example `4.1049.0`. |
| `--offline` | Use only the installed workloads and don't download dependencies while preparing the project. |
| `--format` | Output: `compact` (full-screen), `plain` (CI or redirected output) or `json` (one JSON event per line). Default: detected from the terminal. |
| `--no-tui` | Same as `--format plain`. |
| `--log-file` | Also write all host events to this file. |
| `--no-azurite` | Don't start Azurite. By default, when `AzureWebJobsStorage` points at local development storage, `func run` starts Azurite if it finds it in the project's `node_modules/.bin` folder or on `PATH`, or reuses one that's already listening. |

With the .NET stack installed, .NET projects also accept:

| Option | Description |
| --- | --- |
| `--dotnet-isolated-debug` | Pause the .NET worker process on startup until a debugger attaches. |
| `--enable-json-output` | Emit JSON line output from the .NET worker when applicable. |
| `--json-output-file` | A file that receives the JSON output. Implies `--enable-json-output`. |

## func update

Update the Azure Functions CLI. By default, it updates to the latest stable release.

| Option | Description |
| --- | --- |
| `--prerelease` | Update to the latest release, including prerelease versions. |
| `--version` | Install a specific version, including an older one. |
| `--yes`, `-y` | Don't ask for confirmation. |

`func update` updates the CLI itself. To update workloads, use `func workload update`.

## func profile

Inspect and manage profiles, which constrain the host, worker and extension bundle versions for a project.

| Command | Arguments and options |
| --- | --- |
| `func profile list [path]` | List available profiles. `--source`: a comma-separated list of `project`, `user` and `built-in`. `--format`: `default` (table) or `json`. |
| `func profile show <name> [path]` | Show a profile. `--raw`: show the definition without inherited values. |
| `func profile set <name> [path]` | Set the project's default profile. Writes `defaultProfile` to `.func/config.json` and adds the name to its `profiles` list. |

Profiles come from the built-in profiles and two files:

- Project: `.func/profiles.json` in the project folder.
- User: `profiles.json` in the CLI home folder, `~/.azure-functions` by default.

Each file is a JSON object keyed by profile name, with `"$schema": "https://aka.ms/func-custom-profiles/v1/schema.json"`.

## func setup

Install the workloads that a stack needs: the Functions host, the stack, and its language worker and extension bundle.

```text
func setup [path] [options]
```

| Option | Description |
| --- | --- |
| `--features` | What to install. Repeat it or use a comma-separated list. Values: a stack ID, such as `node`, `python`, `dotnet`, `go` or `powershell`; a worker name, to set up a standalone worker; `runtime` (the host and extension bundle); or `host` (the host only). |
| `--profile` | A profile to use for version constraints. Repeatable. |
| `--profiles` | A comma-separated list of profiles to use for version constraints. |
| `--install-policy` | `latest-compatible` (default) or `if-needed`. |
| `--source` | The package source URL to resolve and install workloads from. |
| `--prerelease` | Allow prerelease workload versions. Default: stable versions on a stable CLI build, prerelease versions on a prerelease build. |
| `--non-interactive` | Don't prompt for input. |
| `--yes`, `-y` | Skip the stack picker. Without `--features`, set up the project's stack, or only the host and extension bundle outside a project. |
| `--check` | Check the selected dependencies without installing or updating workloads. Cached package metadata may be refreshed. |
| `--format` | Output: `plain` (default) or `json` (one JSON event per line). |

Each stack installs the host and the stack package, which contains the stack's project and function templates. All stacks except `dotnet` also install their language worker and the extension bundle. Use the stack ID `dotnet`; `dotnet-isolated`, `dotnet-inprocess` and `.net` aren't accepted.

## func workload

Manage individual workloads. To set up everything a stack needs, use `func setup`.

| Command | Arguments and options |
| --- | --- |
| `func workload list` | List installed workloads. `--all-versions`, `-a`. `--format`: `default` (table) or `json`. |
| `func workload install <id>` | Install a workload. `<id>` is a package ID, an alias, or the path to a local `.nupkg` file. `--version`, `-v`: default: the latest stable version. `--source`: a NuGet V3 feed URL. `--prerelease`: default follows the CLI build. `--exact`, `-e`. `--force`, `-f`: install another version alongside the installed one, or reinstall the same version. `--allow-untrusted`: skip publisher trust checks; use only for development packages you trust. |
| `func workload uninstall <id>` | Uninstall a workload. `--version`, `-v`: default: the only installed version. `--all-versions`, `-a`. `--exact`, `-e`. |
| `func workload update [id]` | Update one workload, or all with `--all` (not both). `--version`, `-v`: the installed version to replace (default: the highest). `--major`. `--source`. `--prerelease`. `--exact`, `-e`. `--allow-untrusted`. |
| `func workload search [query]` | Search for workloads; leave out `[query]` to list all. `--source`. `--prerelease`. `--stack`: show only stack workloads. `--format`: `default` (cards) or `json`. |
| `func workload prune [id]` | Remove inactive installed versions, for all workloads by default. `--exact`, `-e`. |
