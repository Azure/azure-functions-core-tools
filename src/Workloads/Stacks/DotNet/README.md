# Azure Functions CLI .NET workload

The .NET workload adds C# and F# project and function templates to the Azure
Functions CLI.

## Install

```shell
func workload install dotnet
```

## Create and run a project

Create a C# project targeting .NET 10:

```shell
func new app --output MyApp --stack dotnet --language csharp
cd MyApp
func setup
func run
```

Use `--language fsharp` to create an F# project. The project templates also
accept `--no-http` and `--no-telemetry`.

The F# templates include HTTP, Timer, Queue Storage, Event Grid, Event Grid
Blob, Service Bus queue and topic, Event Hubs, and Cosmos DB triggers.

## Target frameworks

The C# and F# templates target .NET 10 by default. To create a C# project
targeting .NET 11, install the .NET 11 SDK and pass `--target-framework net11.0`:

```shell
func new app --output MyApp --stack dotnet --language csharp --target-framework net11.0
```

The F# project template supports .NET 10 only. Existing projects are built
with the installed .NET SDK when running `func run`; use `--no-build` to use
existing build output.
