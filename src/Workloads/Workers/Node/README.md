# Azure Functions CLI Node.js worker workload

This workload provides the Node.js language worker for running JavaScript
and TypeScript Functions apps locally with Azure Functions CLI.

## Install

Run `azfunc setup` in a Node.js project to install its local dependencies,
including the worker. To install just the worker:

```shell
azfunc workload install node-worker
```

## Requirements

Use Azure Functions CLI v5. Install a
[supported Node.js version](https://learn.microsoft.com/azure/azure-functions/functions-versions#languages)
to run apps. Install npm to restore project dependencies.

## Usage

Run `azfunc run` in a Node.js project. The host starts the worker to execute
the app's functions; there is no separate worker command to run.

## Learn more

- [Node.js stack workload](https://github.com/Azure/azure-functions-core-tools/blob/main/src/Workloads/Stacks/Node/README.md)
