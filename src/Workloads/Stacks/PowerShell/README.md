# Azure Functions CLI – PowerShell workload

This workload extends the Azure Functions CLI (`azfunc`) with PowerShell project
support: `azfunc new app --stack powershell` and `azfunc new` template selection,
template-owned options, and (via the workload model) any future PowerShell-only
commands.

## Install

```bash
azfunc workload install Azure.Functions.Cli.Workloads.PowerShell
# or by alias
azfunc workload install powershell
```

## Templates

The workload includes TemplateEngine templates for a PowerShell project
(`func-proj` or `powershell`), HTTP trigger (`httptrigger`), timer trigger
(`timertrigger`), queue trigger (`queuetrigger`), and blob trigger
(`blobtrigger`). `azfunc new app` creates the project, and `azfunc new` adds a
function; its first argument is the item template's short name:

```shell
azfunc new app --output MyApp --stack powershell
cd MyApp
azfunc new httptrigger --name Hello
azfunc new timertrigger --name Tick
azfunc new queuetrigger --name ProcessOrders --queue-name orders
azfunc new blobtrigger --name ProcessUploads --path uploads
```

Projects include `host.json`, `local.settings.json`, `profile.ps1`, `.funcignore`,
and a sample `HelloWorld` HTTP function. Each function has its own directory
containing `run.ps1` and `function.json`; use a unique name for each function.

Project options include `no-http`, `runtime-version` (7.6, the default and only
supported version; 7.4 reached end of life), `managed-dependencies` (disabled by
default), `managed-identity` (disabled by default), `enable-azurerm-alias`
(disabled by default), `no-bundles`, and `bundles-channel` (Stable, Preview, or
Experimental).
Enabling managed dependencies adds `requirements.psd1`, which lists the `Az`
module, and enables them in `host.json`; add any other modules your app needs
to that file. No PowerShell Gallery lookup or module installation runs
during generation.

`managed-identity` signs in to Azure PowerShell with the app's managed identity
at startup, and `enable-azurerm-alias` lets scripts written for AzureRm run
against the Az modules. Both run only when the required Az module is available.

HTTP triggers support `auth-level` (`function` by default, `anonymous`, or
`admin`). Timer triggers use `0 */5 * * * *`; edit the generated `function.json`
to change the schedule. Queue triggers support `queue-name` (default
`myqueue-items`) and `connection` (default `AzureWebJobsStorage`). Blob triggers
support `path` (the container, default `samples-workitems`) and `connection`. The
default local storage setting uses Azurite, which must be running when testing
timer, queue, or blob triggers locally.

Packaged script templates use a `.ps1.txt` suffix to avoid NuGet installation
script handling. TemplateEngine renames them to `.ps1` during generation.

## Status

Preview. Adoption only persists CLI configuration.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
