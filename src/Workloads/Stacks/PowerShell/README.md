# Azure Functions CLI – PowerShell workload

This workload extends the Azure Functions CLI (`func`) with PowerShell project
support: `func init --stack powershell` template selection, template-owned options,
and (via the workload model) any future PowerShell-only commands.

## Install

```bash
func workload install Azure.Functions.Cli.Workloads.PowerShell
# or by alias
func workload install powershell
```

## Status

Preview. Creation requires an installed project template with identity
`Azure.Functions.Cli.PowerShell.Project`. The shipped template content is
currently a placeholder, so creation fails with installation guidance until
compatible content is supplied. Adoption only persists CLI configuration.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
