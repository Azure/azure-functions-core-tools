# Azure Functions CLI PowerShell worker workload

This workload provides the PowerShell language worker for running PowerShell
Functions apps locally with Azure Functions CLI.

## Install

Run `azfunc setup` in a PowerShell project to install its local dependencies,
including the worker. To install just the worker:

```shell
azfunc workload install powershell-worker
```

## Requirements

Use Azure Functions CLI v5. Install PowerShell 7.6 and make `pwsh` available
on `PATH`.

## Usage

Run `azfunc run` in a PowerShell project. The host starts the worker to
execute the app's functions; there is no separate worker command to run.

## Learn more

- [PowerShell stack workload](https://github.com/Azure/azure-functions-core-tools/blob/main/src/Workloads/Stacks/PowerShell/README.md)
