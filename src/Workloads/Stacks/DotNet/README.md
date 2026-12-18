# Azure Functions CLI .NET workload

This workload extends the Azure Functions CLI (`azfunc`) with C# and F#
project and function templates.

## Install

```shell
azfunc workload install dotnet
```

## Requirements

Use Azure Functions CLI v5. Install a .NET SDK that supports your app's target
framework and make `dotnet` available on `PATH`. Projects target .NET 10 by
default.

## Usage

### Getting started

List the available templates, create a project, and add a function:

```shell
azfunc new list
azfunc new app --stack dotnet --language <csharp|fsharp> --output MyApp
cd MyApp
azfunc new httptrigger --name Hello
```

Add `-?` to any `azfunc new` command to see its options, for example
`azfunc new app --stack dotnet --language csharp -?`.

### Run

From the project directory, build and run the app:

```shell
azfunc run
```

Run `azfunc run -?` for more options.

## Learn more

- [Azure Functions .NET isolated worker guide](https://learn.microsoft.com/azure/azure-functions/dotnet-isolated-process-guide)
