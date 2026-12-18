# Azure Functions CLI abstractions

`Azure.Functions.Cli.Abstractions` contains the shared contracts used by the
Azure Functions CLI (`azfunc`) and its workloads. These APIs let workload packages
integrate with CLI services such as project stacks, templates, workers,
filesystem access, and command handling.

Use this package when authoring a CLI workload, not when building a Functions
app. It is not a standalone Functions runtime.

## Install

```shell
dotnet package add Azure.Functions.Cli.Abstractions
```

## Usage

Use this package to create modular workloads that integrate with and can be
installed by the Azure Functions CLI (`azfunc`).

## Learn more

- [Build a workload](https://github.com/Azure/azure-functions-core-tools/blob/main/docs/building-a-workload.md)
- [Public contract source](https://github.com/Azure/azure-functions-core-tools/tree/main/src/Abstractions)
