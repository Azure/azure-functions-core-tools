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

When launching the host, `azfunc run` sets `FUNC_CLI_SECRETS_PATH` to the app's
folder for file-based host secrets. The host requires an absolute path, ignores
deferred worker settings that try to override it, and creates the folder only
when the configured secrets backend needs local files.

## Learn more

- [Develop and run Azure Functions locally](https://learn.microsoft.com/azure/azure-functions/functions-run-local)
