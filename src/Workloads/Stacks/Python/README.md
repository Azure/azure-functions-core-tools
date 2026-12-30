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

Use the updated Python workload with a matching CLI. Valid function names are
kept as entered. Otherwise, the templates remove accents, convert selected
Latin letters (for example, `ß` to `ss`), and replace unsupported characters with
underscores. For example, `azfunc new httptrigger --name my-func` creates `my_func`
and reports the name change. The resulting name must use 2-128 ASCII letters,
digits, or underscores, start with a letter, end with a letter or digit, and not
be `host` (case-insensitive). If the name cannot be normalized, `--name` fails
without creating files; at the interactive prompt, you can try again. The
templates do not fall back to a default for invalid input.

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
