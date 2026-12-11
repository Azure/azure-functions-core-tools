### Azure Functions CLI <version>

- Add `func templates details <template>` to show template metadata, options, and the package or workload that provides it. (#6188)
- `func new` refuses to write template output outside the project folder or under `.func/`, for example `--name ../x`, and exits 1 without writing files. (#6149)
- Publish the CLI with ReadyToRun for faster startup at the cost of a larger download. Workload packages are unchanged. (#6255)
