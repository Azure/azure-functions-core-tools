# Azure Functions CLI – Python workload

This workload extends the Azure Functions CLI (`func`) with Python project
support: `func init --stack python` template selection, template-owned options,
and (via the workload model) any future Python-only commands.

## Install

```bash
func workload install Azure.Functions.Cli.Workloads.Python
# or by alias
func workload install python
```

## Status

Preview. Creation selects `Azure.Functions.Cli.Python.Project.Python` from
installed project templates. Adoption only persists CLI configuration.

Item templates name functions the way Core Tools v4 does. A valid `--name` is
the function name and, for HTTP triggers, the route. A valid name starts with a
letter, ends with a letter or digit, and has 2-128 letters, digits, or
underscores. Any other name uses the template's default name (for example
`http_trigger`) and prints "Function Name is not valid.". Like v4, the host
rejects the name `host` when it starts. The `function_` prefix belongs only to
the blueprint module filename (`functions/function_<name>.py`) used by project
discovery, not to function names or HTTP routes.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
