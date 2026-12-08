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

`func new` writes each Python function to `functions/function_<Name>.py`. A v5
`func init` app registers those blueprints automatically. In an existing
`function_app.py` that doesn't use the v5 discovery loop, `func new` prints the
import and registration for the generated module unless it finds a direct
registration. Add the lines after creating `app` if your own loader doesn't
already register the blueprint. The CLI doesn't edit `function_app.py`.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
