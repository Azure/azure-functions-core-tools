# Azure Functions CLI Extension Bundles workload

This workload provides the Azure Functions extension bundles used by
applications running with the `azfunc` CLI.

## Install

Run `azfunc setup` in your project to install the bundle, or install it directly:

```shell
azfunc workload install bundles
```

## Requirements

Use Azure Functions CLI v5 with an app whose `host.json` uses extension
bundles.

## Usage

`azfunc setup` installs the bundle channel that the project's `host.json`
requests, defaulting to stable. The host uses the installed bundle when you run
the app:

```shell
azfunc run
```

Run `azfunc setup -?` for more options.

## Learn more

- [Azure Functions extension bundles](https://learn.microsoft.com/azure/azure-functions/extension-bundles)
