### Azure.Functions.Cli.Workloads.PowerShell 1.0.0-rc.3

- **Compatibility:** Declares `minCliVersion` `5.0.0-rc.3` in a v2 `workload.json`. Requires Azure Functions CLI 5.0.0-rc.3 or later; RC1 and RC2 refuse to install it with an unsupported-schema error. (#6245)

### Azure.Functions.Cli.Workloads.PowerShell 1.0.0-rc.2

- Add PowerShell Queue and Blob trigger templates. (#6226)
- Standardize bundled template metadata and adapt project contexts to the `IDirectory` filesystem abstraction. Requires Azure Functions CLI and Abstractions 5.0.0-rc.2. (#6178, #6197)
