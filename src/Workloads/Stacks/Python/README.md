# Azure Functions CLI Python workload

This workload extends the Azure Functions CLI (`azfunc`) with Python project
and function templates, using uv or pip for dependencies.

## Install

```shell
azfunc workload install python
```

## Requirements

Use Azure Functions CLI v5. Install Python 3.11 or later; Windows ARM64
supports Python 3.15 only. New projects use uv by default, so install
[uv](https://docs.astral.sh/uv/getting-started/installation/) unless you choose
pip.

## Usage

### Getting started

List the available templates, create a project, and add a function:

```shell
azfunc new list
azfunc new app --language python --output MyApp
cd MyApp
azfunc new httptrigger --name hello
```

Python function names use 2-128 ASCII letters, digits, or underscores. Start
with a letter and end with a letter or digit. With an updated CLI and Python
workload, an invalid `--name` fails without creating files; an invalid name
entered at the interactive prompt is rejected and the prompt asks again.

Add `-?` to any `azfunc new` command to see its options, for example
`azfunc new app --language python -?`.

### Run

From the project directory, restore dependencies and run the app:

```shell
azfunc run
```

Run `azfunc run -?` for more options.

## Learn more

- [Azure Functions Python developer guide](https://learn.microsoft.com/azure/azure-functions/functions-reference-python)
