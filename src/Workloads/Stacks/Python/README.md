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

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
