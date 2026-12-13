### Azure.Functions.Cli.Workloads.PowerShell 1.0.0-rc.3

- **Compatibility:** Declares `minCliVersion` `5.0.0-rc.2` in a v2 `workload.json`. Released RC1 and RC2 cannot read v2; update the CLI first. Current dev builds with the compatibility gate satisfy this preview minimum. The minimum becomes `5.0.0` at GA. (#6245)

### Azure.Functions.Cli.Workloads.PowerShell 1.0.0-rc.2

- Add PowerShell Queue and Blob trigger templates. (#6226)
- Standardize bundled template metadata and adapt project contexts to the `IDirectory` filesystem abstraction. Requires Azure Functions CLI and Abstractions 5.0.0-rc.2. (#6178, #6197)
