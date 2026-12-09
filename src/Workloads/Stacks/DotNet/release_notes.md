# Azure.Functions.Cli.Workloads.DotNet

## Unreleased

## 1.0.0-rc.1

- Create C# and F# projects from bundled workload templates and remove the legacy project initialization. (#6111, #6126)
- Add F# project and item templates, and tell users to add new F# function files to the project. (#6103, #6118)
- Add core trigger templates and an HTTP trigger authorization level parameter. (#6004, #6082)
- Add template restore and `dotnet add reference` post actions, and constrain the restore target fallback. (#6003, #6009, #6080)
- Add `AzureWebJobsStorage` to the project template. (#6110)
- Publish stack metadata in the workload manifest. (#5987, #5988)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-rc.1 or later for the template-based initialization contracts and `System.CommandLine` 3.0.0; earlier CLI builds fail to load this workload. (#6126, #6152)

## 1.0.0-preview.4

- Retarget the stack workload to `net11.0` for the .NET 11-based Azure Functions CLI; generated applications still default to `net10.0`.
- Bundle .NET project and function templates in the stack workload. (#5936, #5938)
- Surface .NET build errors during `func run` and suppress successful output-path lookup messages for `--no-build`. (#5954, #5839)
- **Compatibility:** Requires Azure Functions CLI 5.0.0-preview.7 or later for the .NET 11 runtime and contracts.

## 1.0.0-preview.3

- Support `func init --target-framework net11.0` for C# projects while retaining `net10.0` as the default. Reject .NET 11 F# initialization with the same guidance as v4.
