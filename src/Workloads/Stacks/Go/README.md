# Azure Functions CLI Go workload

This workload extends the Azure Functions CLI (`azfunc`) with Go project and
function templates.

## Install

```shell
azfunc workload install go
```

## Requirements

Use Azure Functions CLI v5. Install Go 1.25 or later and make `go` available
on `PATH`.

## Usage

### Getting started

List the available templates, create a project, and add a function:

```shell
azfunc new list
azfunc new app --language go --output MyApp
cd MyApp
azfunc new httptrigger --name Hello
```

Add `-?` to any `azfunc new` command to see its options, for example
`azfunc new app --language go -?`.

### Run

From the project directory, build and run the app:

```shell
azfunc run
```

Run `azfunc run -?` for more options.

## Learn more

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
