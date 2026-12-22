### Azure.Functions.Cli.Workloads.DotNet 1.0.0-rc.3

- Find the `dotnet` host on `PATH` when the other lookups fail, so restore works on Linux installations that don't set `DOTNET_ROOT`. (#6254)
- Declare the .NET debug and JSON output options for `azfunc run` and `azfunc start` through CLI option definitions instead of `System.CommandLine`. The flags and their behavior are unchanged. (#6346)
- **Compatibility:** Adapt template post-actions to `IFile` targets and stamp the package with the workload contract version. Requires Azure Functions CLI and Abstractions 5.0.0-rc.3. (#6256, #6350)
