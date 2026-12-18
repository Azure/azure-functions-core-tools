# Azure Functions CLI Host workload

This workload provides the Azure Functions host that the CLI uses to run
Functions apps locally.

## Install

```shell
azfunc workload install host
```

`azfunc setup --features host` also installs the host for local runs.

## Requirements

Use Azure Functions CLI v5. No separate Functions host or .NET runtime install
is needed; the workload is self-contained.

## Usage

From a Functions project directory, start the host:

```shell
azfunc run
```

Run `azfunc run -?` for more options.

## Learn more

- [Develop and run Azure Functions locally](https://learn.microsoft.com/azure/azure-functions/functions-run-local)
