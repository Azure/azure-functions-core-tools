### Azure Functions CLI <version>

- Add `func templates details <template>` to show template metadata, options, and the package or workload that provides it. (#6188)
- Write workload subprocess output from `IFunctionsReporter.Output` and `Error` to the terminal as is, so npm warnings during `func init` no longer print as `Error: npm warn ...`. When `func new --format json` reserves stdout, both go to stderr. (#6204)
