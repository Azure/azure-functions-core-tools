### Azure Functions CLI 5.0.0-rc.2

- Add `func templates search` to search the repository-hosted template index. (#6108, #6142)
- Add `func templates details <template>` to show template metadata, options, and the package or workload that provides it. (#6188)
- Group template list results and evaluate template constraints before displaying or creating templates. (#6213, #6221)
- Support stable and staging CDN channels for workload installations. (#6217)
- `func new` refuses to write template output outside the project folder or under `.func/`, for example `--name ../x`, and exits 1 without writing files. (#6149)
- Workloads can declare the CLI they need: `minCliVersion` and `requiredCapabilities` in a v2 `workload.json`, written by the Workload SDK from `WorkloadMinCliVersion` and `WorkloadRequiredCapability`. Workloads without them behave as before. (#5890)
- An explicit `func workload install` of a version or local package that needs a newer CLI, or a capability this CLI lacks, fails with the reason and changes nothing; `--force` does not bypass it. Unpinned installs, `func workload update`, `func setup`, and host and worker auto-install during `func run` take the newest compatible version instead and say which newer version they skipped. (#5890)
- At startup, an installed workload this CLI can't use is skipped with a warning instead of loaded; an older compatible installed version is used when present, and then `func workload list` explains the skipped version instead of warning on every command. A damaged `workload.json` is skipped with the reinstall command; one that can't be read right now (for example, locked) loads as before. `func workload list` marks skipped versions `(incompatible)` and adds `incompatibleReason` to JSON. (#5890)
- A workload built for a different CLI (`MissingMethodException`, `MissingFieldException` or `TypeLoadException` from workload code) now reports which workload is incompatible and how to fix it instead of an unexpected error. (#5890)
- Publish the CLI with ReadyToRun for faster startup at the cost of a larger download. Workload packages are unchanged. (#6255)
- **Compatibility:** This release includes breaking project and post-action context changes; workloads must be rebuilt against the matching RC.2 Abstractions package. (#6175, #6178)
