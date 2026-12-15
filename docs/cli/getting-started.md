# Get started with the Azure Functions CLI v5

This guide walks through installing the Azure Functions CLI v5 (`func` 5.x), setting up a language stack, and creating, extending and running a function app. It covers JavaScript and TypeScript (Node.js), Python and C# (.NET). For every command and option, see the [command reference](command-reference.md).

## Install the CLI

<!-- TODO: confirm GA install steps -->

PowerShell (Windows, macOS, Linux):

```powershell
irm https://aka.ms/func-cli/install.ps1 | iex
```

Bash (macOS, Linux):

```bash
curl -sSL https://aka.ms/func-cli/install.sh | bash
```

The installer detects your OS and architecture, installs `func` to `~/.azure-functions`, and adds that folder to your `PATH`. In Bash, reload your shell profile (for example `source ~/.bashrc`) before you run `func`.

Check the installed version:

```console
func --version
```

For build, runtime, OS and architecture details, run `func --verbose`.

## Prerequisites

Install the tools for the languages you use. `func` doesn't install them for you.

| Language | You need |
| --- | --- |
| JavaScript, TypeScript | Node.js with `npm` on `PATH`. `func init` runs `npm install`. |
| Python | Python 3.11 or later. Projects use [uv](https://docs.astral.sh/uv/) by default; pip is also supported. |
| C# | The .NET 10 SDK. |

### Azurite

New projects set `AzureWebJobsStorage` to `UseDevelopmentStorage=true` in `local.settings.json`, so the Functions host uses the [Azurite](https://learn.microsoft.com/azure/storage/common/storage-use-azurite) storage emulator. Storage-based triggers, such as timer, queue and blob triggers, need it. Install Azurite with npm:

```console
npm install -g azurite
```

When `AzureWebJobsStorage` points at development storage, `func run` starts Azurite for you if it finds it in the project's `node_modules/.bin` folder or on `PATH`, or reuses an Azurite that's already listening. Use `func run --no-azurite` to turn this off.

## Set up a stack

The Functions host, the language workers, the extension bundle and each language stack are installed as *workloads*. `func setup` installs everything a stack needs:

```console
func setup --features node
func setup --features python
func setup --features dotnet
```

- Each stack installs the Functions host and the stack package, which includes the stack's project and function templates. `node` and `python` also install their language worker and the extension bundle.
- Use the stack IDs above. Host runtime names such as `dotnet-isolated` aren't accepted.
- Without `--features`, `func setup` asks which stacks to set up. In a project, `func setup --yes` sets up the project's stack; outside a project, it installs only the host and the extension bundle.
- `func setup --features node --check` checks what's installed without installing or updating anything.
- `func workload list` shows the installed workloads.

## Create a project

`func init` creates a project from a project template. Pass the folder with `--output` (`-o`); without it, `func init` uses the current folder. The optional positional argument is a template short name, not a folder. `func init` doesn't overwrite an existing project; to start over, use a new or empty folder.

### JavaScript

```console
func init --stack node --language javascript --output js-app
cd js-app
```

This creates `package.json`, `host.json`, `local.settings.json`, `.funcignore` and a sample HTTP function in `src/functions/HelloWorld.js`, then runs `npm install`. Add `--no-http` to leave out the sample function.

### TypeScript

```console
func init --stack node --language typescript --output ts-app
cd ts-app
```

TypeScript projects also get `tsconfig.json`, and the sample function is `src/functions/HelloWorld.ts`.

### Python

```console
func init --stack python --output py-app
cd py-app
```

The project uses uv: `func init` runs `uv sync`, so uv must be installed. To use pip instead:

```console
func init --stack python --package-manager pip --output py-pip-app
```

New projects declare `requires-python = ">=3.11"`. `--python-version` sets the Python version that uv uses (default `3.15`).

### C\#

```console
func init --stack dotnet --language csharp --output cs-app
cd cs-app
```

This creates a .NET isolated worker project that targets `net10.0`. Add `--target-framework net11.0` (`-tfm`) to target .NET 11.

### See a template's options

`func init --help` shows only the options that every template shares. To see a project template's own options and their defaults, use `func templates details`:

```console
func templates details javascript
func templates details csharp
func templates details python --format json
```

## Add a function

Run `func new` in the project folder, with the template short name as the first argument:

```console
func new httptrigger --name HttpExample --auth-level anonymous
```

- Template options, such as `--auth-level`, go on the same command line. `func new httptrigger --help` doesn't list them; run `func templates details httptrigger`.
- To add a function from outside the project, pass the project folder with `--output`, for example `func new timertrigger --name TimerExample --output js-app`. For `func new`, `--output` is the project folder, not a folder for the function.
- `func new` writes only inside the project folder and never under `.func/`, even with `--force`.
- If a template wants to run a script and you decline it, or pass `--allow-scripts no`, the function is still created and `func new` prints the steps to finish by hand.

The function templates for JavaScript, TypeScript, Python and C# are `httptrigger`, `timertrigger`, `queuetrigger`, `blobtrigger`, `eventgridtrigger`, `eventgridblobtrigger`, `eventhubtrigger`, `cosmosdbtrigger`, `servicebusqueuetrigger` and `servicebustopictrigger`.

## List and inspect templates

```console
func templates list
func templates list http
func templates details httptrigger
```

- `func templates list` shows the installed templates in two tables: Project templates, which you use with `func init <short-name>`, and Item templates, which you use with `func new <short-name>` in a project. Add a filter to match names and short names.
- It hides templates for stacks that aren't installed; when every matching template is hidden, it says how many. Add `--ignore-constraints` to show them.
- `func templates details <template>` shows the package that provides a template and its options with their defaults. When a short name matches more than one template, such as the JavaScript and TypeScript `httptrigger`, it shows all of them.

## Run the app

From the project folder:

```console
func run
```

Then call the function from another terminal:

```console
curl http://localhost:7071/api/HttpExample
```

- `func start` is an alias of `func run`.
- `--port` (`-p`) changes the port (default 7071).
- `--format` chooses the output: `compact` (full screen), `plain` (for CI or redirected output) or `json` (one JSON event per line). By default it's detected from the terminal. `--no-tui` is the same as `--format plain`.
- To load only some functions, repeat `--functions`: `func run --functions HttpExample --functions TimerExample`.
- `--offline` uses only the installed workloads and doesn't download dependencies.

## Quickstart sample apps

Quickstart sample apps (HTTP, timer, Cosmos DB, Event Hubs, Service Bus, SQL, Durable Functions, MCP, agents and more) are template packages.

1. Find a sample:

   ```console
   func templates search http
   ```

   The search text is required and matches template names and short names. Each result shows the template's short name and the package ID that provides it.

2. Install the package:

   ```console
   func templates install Azure.Functions.Templates.HttpTypeScript
   ```

3. Create the app from the template's short name:

   ```console
   func init functions-quickstart-typescript-http --output qs-app
   ```

   To see the template's options first, run `func templates details functions-quickstart-typescript-http`.

4. Optionally, remove the package when you're done:

   ```console
   func templates uninstall Azure.Functions.Templates.HttpTypeScript
   ```

`func templates list` hides an installed sample when its stack isn't installed. Set up the stack with `func setup`, or add `--ignore-constraints` to see it anyway.

## Troubleshooting

| Problem | What to do |
| --- | --- |
| `func init` says no installed stack matches `--stack` | Run `func setup --features <stack>`, for example `func setup --features node`. `func workload search --stack` lists the available stacks. Use `dotnet`, not `dotnet-isolated`. |
| `func init MyFolder ...` fails | The positional argument is a template name. Use `func init --output MyFolder ...`. |
| `func init` says the folder already contains a Functions project | `func init` doesn't overwrite a project. Use `--output` with a new or empty folder. |
| `func init` says a template is an item template, or `func new` says it's a project template | Use project templates with `func init` and item templates with `func new` in a project folder. `func templates list` shows each kind in its own table. |
| `func new` says `Missing '.func\config.json'` | Run `func new` in the project folder, or pass the project folder with `--output`. If the folder isn't a project yet, run `func init` first. |
| `func new --template ...` isn't recognized | Pass the template as the first argument: `func new httptrigger --name MyFunction`. |
| An installed template doesn't appear in `func templates list` | Its stack isn't installed. Run `func setup --features <stack>`, or use `func templates list --ignore-constraints`. |
| `--output json` or `--json` isn't recognized | Use `--format json`. On `init` and `new`, `--output` is a folder. |
| `func init` fails during `npm install` or `uv sync` | Check that `npm` or `uv` is installed and can reach its package registry, then run `npm install` or `uv sync` in the project folder. |
| Python version errors | Use Python 3.11 or later. |
| Storage triggers don't start, or the host can't reach storage | Install Azurite (`npm install -g azurite`), or start it yourself and run `func run --no-azurite`. |
| `func setup` or `func run` can't reach the package feed | Check your network and proxy settings. `func setup --check` shows what's missing and `func workload list` shows what's installed. |

To report a problem, [open an issue](https://github.com/Azure/azure-functions-core-tools/issues/new/choose) and include the output of `func --verbose` and `func workload list`.
