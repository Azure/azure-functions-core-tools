# Azure Functions CLI Java worker workload

This workload provides the Java language worker for running Java Functions
apps locally with Azure Functions CLI.

## Install

Run `azfunc setup` in a Java project to install its local dependencies, including
the worker. To install just the worker:

```shell
azfunc workload install java-worker
```

## Requirements

Use Azure Functions CLI v5 and install JDK 21 to run Java apps. Install Maven
3.6 or later (`mvn` on `PATH` or a project `mvnw` wrapper) to build them.

## Usage

Run `azfunc run` in a Java project. The host starts the worker to execute the
app's functions; there is no separate worker command to run.

## Learn more

- [Java stack workload](https://github.com/Azure/azure-functions-core-tools/blob/main/src/Workloads/Stacks/Java/README.md)
