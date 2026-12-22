### Azure Functions CLI 5.0.0-rc.2

- Add `func templates search` to search the repository-hosted template index. (#6108, #6142)
- Add `func templates details <template>` to show template metadata, options, and the package or workload that provides it. (#6188)
- Group template list results and evaluate template constraints before displaying or creating templates. (#6213, #6221)
- Support stable and staging CDN channels for workload installations. (#6217)
- `func new` refuses to write template output outside the project folder or under `.func/`, for example `--name ../x`, and exits 1 without writing files. (#6149)
- Publish the CLI with ReadyToRun for faster startup at the cost of a larger download. Workload packages are unchanged. (#6255)
- func run now stops the managed Azurite it started on every Ctrl+C, including during startup, in Python apps, and when func is closed or killed on Windows. SIGTERM now stops plain and JSON runs gracefully too. (#6278)
- Fix `func workload install --force` failing on Windows with "Access to the path ... is denied" and leaving a partially deleted workload registered. Reinstalling or updating a workload now renames the existing install directory aside, moves the new payload into the same path, and then updates the registry; if anything fails before the registry is updated, the previous install is put back. A replacement interrupted by a crash is restored by the next workload command or CLI start. Concurrent workload changes from separate CLI processes now wait for each other instead of overwriting each other's registry updates. A CLI that starts while another process is replacing a workload waits briefly for it to finish, and `func workload prune` rechecks that a newer version is still installed before removing an older one. Stop `func start` before reinstalling or updating a workload it uses. (#5856)
- **Compatibility:** This release includes breaking project and post-action context changes; workloads must be rebuilt against the matching RC.2 Abstractions package. (#6175, #6178)
- Numbers and booleans in `local.settings.json` `Values` are now passed to the app as strings. Previously they were dropped. (#6034)
- `azfunc run` now warns about an unreadable `local.settings.json`, unsupported values and Key Vault references. `azfunc publish` now links to publishing guidance. (#6034)
