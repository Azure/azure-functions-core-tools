# Azure Functions CLI Python worker workload

This workload provides the Python language worker for running Python
Functions apps locally with Azure Functions CLI.

## Install

Run `azfunc setup` in a Python project to install its local dependencies,
including the worker. To install just the worker:

```shell
azfunc workload install python-worker
```

## Requirements

Use Azure Functions CLI v5 and install a Python 3.11 or later interpreter
supported by the worker package for your platform. The Windows Arm64 package
supports Python 3.15 only.

## Usage

Run `azfunc run` in a Python project. The host starts the worker to execute
the app's functions; there is no separate worker command to run.

## Learn more

- [Python stack workload](https://github.com/Azure/azure-functions-core-tools/blob/main/src/Workloads/Stacks/Python/README.md)
