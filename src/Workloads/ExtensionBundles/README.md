# Azure Functions CLI – Extension Bundles workload

This workload provides the Azure Functions extension bundles used by
applications running with the `func` CLI.

| Channel       | Workload pkg version   | host.json `extensionBundle.id`                                      |
|---------------|------------------------|---------------------------------------------------------------------|
| stable        | `4.39.1`               | `Microsoft.Azure.Functions.ExtensionBundle`                         |
| preview       | `4.50.0-preview.1`      | `Microsoft.Azure.Functions.ExtensionBundle.Preview`                 |
| experimental  | `4.8.0-experimental.1` | `Microsoft.Azure.Functions.ExtensionBundle.Experimental`            |

## Channel selection in `func setup` and `func new app`

`func setup` installs the **stable** bundle by default. When a project's
`host.json` opts into a channel via `extensionBundle.id` (the `.Preview` or
`.Experimental` id above), setup installs the matching channel for both the
bundle and the script-stack templates (Node, Python). If that channel has
nothing published, setup falls back to the stable channel and prints a
warning rather than failing; the warning points at
`func workload search bundles --prerelease` so you can see what is available.

`func new app -s <stack> -c preview|experimental` scaffolds a `host.json` pinned
to the chosen channel. If no bundle workload for that channel is installed, it
prints a hint to run `func workload search bundles --prerelease`.

## Install

```bash
func workload install bundles
```

To install a specific bundle package version, append `@<version>` to the
workload alias. Multiple versions can be installed side by side.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
- [Bundles workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/bundles-workload-spec.md)
