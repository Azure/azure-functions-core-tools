# Azure.Functions.Cli.Workloads.Go

## Unreleased

## 1.0.0-rc.1

- Bundle Go project, HTTP-trigger, and timer-trigger templates; generated projects require Go 1.25 or later. (#5992, #6000)
- Add core trigger templates. (#6084)
- Publish stack metadata in the workload manifest and create projects from the bundled workload templates selected by `func init`. (#5987, #5988, #6126)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-rc.1 or later for the template-based initialization contracts and `System.CommandLine` 3.0.0; earlier CLI builds fail to load this workload. (#6126, #6152)

## 1.0.0-preview.3

- Retarget the stack workload to `net11.0` for the .NET 11-based Azure Functions CLI; generated Go applications are unchanged.
- Add a workload template root with placeholder scaffolding for future Go templates. (#5960)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-preview.7 or later for the .NET 11 runtime and contracts.

## 1.0.0-preview.2

- Register shared stack and language metadata through `IProjectStack`, keeping existing `func init` scaffolding and options unchanged. (#5707)
- Package through the shared workload SDK with a generated manifest instead of a checked-in manifest. (#5523)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-preview.4 or later for the new `IProjectStack` contract; older CLIs cannot safely load this binary.
