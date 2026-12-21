# Azure Functions CLI

The Azure Functions CLI v5 (`azfunc`) lets you create, run, and debug Azure
Functions projects locally. The v4 command remains `func`.

## Install

Install the .NET tool package:

```shell
dotnet tool install --global Azure.Functions.Cli
```

## Requirements

Install the .NET 11 SDK so the `dotnet` tool commands are available. The CLI
is self-contained; a separate .NET runtime installation is not required.
Packages are available for x64 and Arm64 on Windows, Linux, and macOS.

## Usage

### Getting started

Run `azfunc setup` to choose workloads interactively, or
`azfunc setup --features dotnet` to install the .NET workload directly. Then
list templates, create a project, and add a function:

```shell
azfunc new list
azfunc new app --language csharp --output MyApp
cd MyApp
azfunc new httptrigger --name Hello
```

Add `-?` to any `azfunc` command to see its options, for example
`azfunc new app --language csharp -?`.

### Run

From the project directory, run the app:

```shell
azfunc run
```

Run `azfunc run -?` for more options.

The CLI collects anonymous usage data to help improve the product. Set
`FUNC_CLI_TELEMETRY_OPTOUT=1` to opt out.

## Learn more

- [Azure Functions documentation](https://learn.microsoft.com/azure/azure-functions)
- [Azure Functions CLI repository](https://github.com/Azure/azure-functions-core-tools)
