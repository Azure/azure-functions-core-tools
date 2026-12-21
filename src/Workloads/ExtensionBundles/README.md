# Azure Functions CLI – Extension Bundles workload

This package ships the Azure Functions extension bundle payload for the
`azfunc` CLI. It is a content workload: the package carries files only,
with no entry-point assembly and no runtime services. `azfunc run`
resolves the install directory by package id and reads the bundle
layout directly.

The bundle payload version is encoded directly in the workload pkg
version (1:1 mapping; this is a content-only workload, so there is no
separate workload code to version).

| Channel       | Workload pkg version   | host.json `extensionBundle.id`                                      |
|---------------|------------------------|---------------------------------------------------------------------|
| stable        | `4.39.1`               | `Microsoft.Azure.Functions.ExtensionBundle`                         |
| preview       | `4.50.0-preview.1`      | `Microsoft.Azure.Functions.ExtensionBundle.Preview`                 |
| experimental  | `4.8.0-experimental.1` | `Microsoft.Azure.Functions.ExtensionBundle.Experimental`            |

The prerelease label, when present, names the channel and includes a numeric
package revision. `azfunc` always reports the 3-part bundle version (`4.39.1`)
in user-facing logs.

## Channel selection in `azfunc setup` and `azfunc new app`

`azfunc setup` installs the **stable** bundle by default. When a project's
`host.json` opts into a channel via `extensionBundle.id` (the `.Preview` or
`.Experimental` id above), setup installs the matching channel for both the
bundle and the script-stack templates (Node, Python). If that channel has
nothing published, setup falls back to the stable channel and prints a
warning rather than failing; the warning points at
`azfunc workload search bundles --prerelease` so you can see what is available.

`azfunc new app -s <stack> -c preview|experimental` scaffolds a `host.json` pinned
to the chosen channel. If no bundle workload for that channel is installed, it
prints a hint to run `azfunc workload search bundles --prerelease`.

## Install

```bash
azfunc workload install Azure.Functions.Cli.Workloads.ExtensionBundles@4.39.1
# or by alias
azfunc workload install bundles@4.39.1
```

Multiple bundle versions coexist via `--force`.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
- [Bundles workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/bundles-workload-spec.md)
