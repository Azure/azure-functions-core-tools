# Azure.Functions.Cli.Workloads.PowerShell

## Unreleased

## 1.0.0-rc.1

- Bundle PowerShell project, HTTP-trigger, and timer-trigger templates; managed dependencies remain opt-in. (#5994, #6013)
- Add opt-in `managed-identity` and `enable-azurerm-alias` project options; both are guarded on the Az modules being available, and managed dependencies now require the `Az` module. (#5994)
- Default PowerShell projects to runtime version 7.6; 7.4 reached end of life and is no longer accepted. (#5994)
- Publish stack metadata in the workload manifest and create projects from the bundled workload templates selected by `func init`. (#5987, #5988, #6126)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-rc.1 or later for the template-based initialization contracts and `System.CommandLine` 3.0.0; earlier CLI builds fail to load this workload. (#6126, #6152)

## 1.0.0-preview.3

- Retarget the stack workload to `net11.0` for the .NET 11-based Azure Functions CLI; generated PowerShell applications are unchanged.
- Add a workload template root with placeholder scaffolding for future PowerShell templates. (#5960)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-preview.7 or later for the .NET 11 runtime and contracts.

## 1.0.0-preview.2

- Register shared stack and language metadata through `IProjectStack`, keeping existing `func init` scaffolding, managed-dependency options, and runtime-version selection unchanged. (#5707)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-preview.4 or later for the new `IProjectStack` contract; older CLIs cannot safely load this binary.
