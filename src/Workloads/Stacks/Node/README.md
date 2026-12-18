# Azure Functions CLI Node.js workload

This workload extends the Azure Functions CLI (`azfunc`) with JavaScript and
TypeScript project and function templates.

## Install

```shell
azfunc workload install node
```

## Requirements

Use Azure Functions CLI v5. Install a
[supported Node.js version](https://learn.microsoft.com/azure/azure-functions/functions-versions#languages)
and npm.

## Usage

### Getting started

List the available templates, create a project, and add a function:

```shell
azfunc new list
azfunc new app --stack node --language <javascript|typescript> --output MyApp
cd MyApp
azfunc new httptrigger --name Hello
```

Add `-?` to any `azfunc new` command to see its options, for example
`azfunc new app --stack node --language javascript -?`.

### Run

From the project directory, run the app:

```shell
azfunc run
```

Run `azfunc run -?` for more options.

## Learn more

- [Azure Functions Node.js developer guide](https://learn.microsoft.com/azure/azure-functions/functions-reference-node)
