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

Item templates use the sanitized `--name` value as the runtime function name
and, for HTTP triggers, the route. The `function_` prefix belongs only to the
blueprint module filename (`functions/function_<name>.py`) used by project
discovery, not ordinary runtime names or HTTP routes. Names that start with a
non-letter or equal the reserved name `host` (case-insensitive) retain the
prefix so they remain valid host function names.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
