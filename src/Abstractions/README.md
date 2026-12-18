# Azure Functions CLI abstractions

`Azure.Functions.Cli.Abstractions` contains the shared contracts used by the
Azure Functions CLI and its workloads. These APIs let workload packages
integrate with CLI services such as project stacks, templates, workers,
filesystem access, and command handling.

The package is intended for authors building workloads compatible with the
Azure Functions CLI. Choose an abstractions package version compatible with the
CLI/workload release you target; these contracts are not a standalone Functions
runtime or general-purpose SDK.

## Install

```shell
dotnet add package Azure.Functions.Cli.Abstractions
```

For examples of the workload model and supported CLI behavior, see the
[Azure Functions CLI repository](https://github.com/Azure/azure-functions-core-tools).
