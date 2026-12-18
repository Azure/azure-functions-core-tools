# Azure Functions CLI

The Azure Functions CLI (`func`) lets you create, run, and debug Azure
Functions projects locally.

## Install

Install the .NET tool package:

```shell
dotnet tool install --global Azure.Functions.Cli
```

The package selects the self-contained CLI for your operating system and
architecture. To update an existing installation:

```shell
dotnet tool update --global Azure.Functions.Cli
```

## Get started

Set up the host and a language workload, then create and run a project:

```shell
func setup
func new app --output MyFunctionApp
cd MyFunctionApp
func run
```

Use `func run --help` to see host options. In supported terminals, the CLI
provides an interactive log dashboard; use `--no-tui` for streamed text or
`--format=json` for newline-delimited JSON output.

## Offline runs

`func run --offline` uses installed workloads and prevents CLI-managed
dependency downloads during preparation. .NET builds use existing restore
assets, Go uses local modules and toolchains, and Maven runs offline. A Maven
wrapper is not run offline because it can download Maven; build first and use
`--no-build`. Node.js requires `node_modules` to exist. Python projects with
`requirements.txt` currently cannot synchronize dependencies offline and must
be run without `--offline`.

Offline mode does not sandbox project-controlled build scripts, MSBuild targets,
or Maven plugins. Such code can still access the network. `--no-build` skips
optional builds, not dependency installation, and combines independently with
workload-specific preparation options.

## Telemetry

The CLI collects anonymous usage data to help improve the product. Set
`FUNC_CLI_TELEMETRY_OPTOUT` to any value other than `no`, `n`, `0`, `false`, or
`off` to opt out. The legacy `FUNCTIONS_CORE_TOOLS_TELEMETRY_OPTOUT` variable
is also honored.

## Documentation

- [Azure Functions documentation](https://learn.microsoft.com/azure/azure-functions)
- [Azure Functions CLI repository](https://github.com/Azure/azure-functions-core-tools)
