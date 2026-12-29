# Azure Functions CLI PowerShell workload

This workload extends the Azure Functions CLI (`azfunc`) with PowerShell
project and function templates.

## Install

```shell
azfunc workload install powershell
```

## Requirements

Use Azure Functions CLI v5. Install PowerShell 7.6 and make `pwsh` available
on `PATH`.

## Usage

### Getting started

List the available templates, create a project, and add a function:

```shell
azfunc new list
azfunc new app --language powershell --output MyApp
cd MyApp
azfunc new httptrigger --name Hello
```

Add `-?` to any `azfunc new` command to see its options, for example
`azfunc new app --language powershell -?`.

### Run

From the project directory, run the app:

```shell
azfunc run
```

Run `azfunc run -?` for more options.

## Learn more

- [Azure Functions PowerShell developer guide](https://learn.microsoft.com/azure/azure-functions/functions-reference-powershell)
