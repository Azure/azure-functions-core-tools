### Azure Functions CLI <version>

- Add `func templates details <template>` to show template metadata, options, and the package or workload that provides it. (#6188)
- `func new` rejects function names the Functions host can't load, including path separators, `..` and `host`, and exits 1 without writing files. (#6205)
