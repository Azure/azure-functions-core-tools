### Azure Functions CLI 5.0.0-rc.3

- Workloads declare the CLI they need in a v2 `workload.json`: `minCliVersion`, required for `kind: workload`, and `requiredCapabilities`, optional. The Workload SDK writes them from `WorkloadMinCliVersion` and `WorkloadRequiredCapability`. `minCliVersion` is SemVer 2.0 with three numeric parts, an optional prerelease label and no build metadata. A v2 `kind: workload` manifest without a minimum, or with a malformed one, is rejected; v1 workloads without either property behave as before. (#6245)
- An explicit `func workload install` of a version or local package that needs a newer CLI, or a capability this CLI lacks, fails with the reason and changes nothing; `--force` does not bypass it. Unpinned installs, `func workload update`, `func setup`, and host and worker auto-install during `func run` take the newest compatible version instead and say which newer version they skipped. A newer version whose manifest schema this CLI doesn't know is skipped the same way, and an installed copy is checked before it is reused. (#6245)
- At startup, an installed workload this CLI can't use is skipped with a warning instead of loaded; an older compatible installed version is used when present, and then `func workload list` explains the skipped version instead of warning on every command. A manifest with a missing or malformed requirement is skipped and the warning says to install a different version; another damaged `workload.json` is skipped with the reinstall command; one that can't be read right now (for example, locked) loads as before. `func workload list` marks skipped versions `(incompatible)` and adds `incompatibleReason` to JSON. Warnings go to stderr, so `--format json` output stays valid. (#6245)
- A CLI build that can't parse its own version refuses workloads that set a minimum instead of loading them. (#6245)
- A workload built for a different CLI (`MissingMethodException`, `MissingFieldException` or `TypeLoadException` from workload code) now reports which workload is incompatible and how to fix it instead of an unexpected error. (#6245)
- **Compatibility:** The preview stacks declare `minCliVersion` `5.0.0-rc.2` in a v2 manifest. CLIs older than RC3 can't install the newest stacks; update the CLI first. Released RC1 and RC2 report an unsupported schema without fallback. Current dev builds with the gate can install these stacks without a version-label override. At GA, the CLI version and stack minimum move to `5.0.0` together. After switching to an older preview CLI, clear the workload store and reinstall your workloads. (#6245)

### Azure Functions CLI 5.0.0-rc.2

- Add `func templates search` to search the repository-hosted template index. (#6108, #6142)
- Add `func templates details <template>` to show template metadata, options, and the package or workload that provides it. (#6188)
- Group template list results and evaluate template constraints before displaying or creating templates. (#6213, #6221)
- Support stable and staging CDN channels for workload installations. (#6217)
- `func new` refuses to write template output outside the project folder or under `.func/`, for example `--name ../x`, and exits 1 without writing files. (#6149)
- Publish the CLI with ReadyToRun for faster startup at the cost of a larger download. Workload packages are unchanged. (#6255)
- **Compatibility:** This release includes breaking project and post-action context changes; workloads must be rebuilt against the matching RC.2 Abstractions package. (#6175, #6178)
