# Azure Functions CLI Go worker workload

This workload lets the Azure Functions host launch a locally built Go app.

## Install

Run `azfunc setup` in a Go project to install its local dependencies, including
the worker. To install just the worker:

```shell
azfunc workload install go-worker
```

## Requirements

Use Azure Functions CLI v5 and install Go 1.25 or later to build the app.

## Usage

Run `azfunc run` in a Go project. The Go stack builds the app and the host
launches its executable; there is no separate worker command to run.

## Learn more

- [Go stack workload](https://github.com/Azure/azure-functions-core-tools/blob/main/src/Workloads/Stacks/Go/README.md)
