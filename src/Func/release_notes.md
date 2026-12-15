### Azure Functions CLI 5.0.0-rc.3

- Workloads declare the workload contract they were built for as the version of their package type: `FuncCliWorkload`, or `FuncCliWorkloadRidPackage` for a runtime-specific implementation. The Workload SDK writes version 1.0; authors don't set it. This CLI accepts contract versions 0.0 to 1.0 and refuses newer ones, reading the version from the `.nuspec` before anything is copied. A package with no contract version reads as 0.0, so the RC1 and RC2 stacks, the host and worker packages and template packages keep installing and running. (#6245)
- An explicit `func workload install` of a version or local package this CLI can't use fails with the reason, names the newest version this CLI supports when there is one, and changes nothing; `--force` does not bypass it. Unpinned installs, `func workload update`, `func setup`, and host and worker auto-install during `func run` take the newest compatible version instead and say which newer version they skipped. A newer version whose manifest schema this CLI doesn't know is skipped the same way, and an installed copy is checked before it is reused. (#6245)
- At startup, an installed workload this CLI can't use is skipped with a warning and the other workloads still load; an older compatible installed version is used when present, and then `func workload list` explains the skipped version instead of warning on every command. A damaged `workload.json` or `.nuspec` is skipped with the reinstall command; one that can't be read right now (for example, locked) loads as before. `func workload list` marks skipped versions `(incompatible)` and adds `incompatibleReason` to JSON. Warnings go to stderr, so `--format json` output stays valid. (#6245)
- A workload built for a different CLI (`MissingMethodException`, `MissingFieldException` or `TypeLoadException` from workload code) now reports which workload is incompatible and how to fix it instead of an unexpected error. (#6245)
- `func workload install` suggests `--prerelease` only when a prerelease version exists, and when the package source can't be reached it says what to check and to try again. (#6245)
- **Compatibility:** RC1 and RC2 don't check the contract version: they install the RC3 stacks, which may fail with a missing-method error. Update the CLI before updating workloads. After switching to an older preview CLI, clear the workload store and reinstall your workloads. (#6245)

### Azure Functions CLI 5.0.0-rc.2

- Add `func templates search` to search the repository-hosted template index. (#6108, #6142)
- Add `func templates details <template>` to show template metadata, options, and the package or workload that provides it. (#6188)
- Group template list results and evaluate template constraints before displaying or creating templates. (#6213, #6221)
- Support stable and staging CDN channels for workload installations. (#6217)
- `func new` refuses to write template output outside the project folder or under `.func/`, for example `--name ../x`, and exits 1 without writing files. (#6149)
- Publish the CLI with ReadyToRun for faster startup at the cost of a larger download. Workload packages are unchanged. (#6255)
- func run now stops the managed Azurite it started on every Ctrl+C, including during startup, in Python apps, and when func is closed or killed on Windows. SIGTERM now stops plain and JSON runs gracefully too. (#6278)
- **Compatibility:** This release includes breaking project and post-action context changes; workloads must be rebuilt against the matching RC.2 Abstractions package. (#6175, #6178)
