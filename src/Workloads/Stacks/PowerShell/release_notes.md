### Azure.Functions.Cli.Workloads.PowerShell 1.0.0-rc.3

- **Compatibility:** Packed with workload contract 1.0 (package type `FuncCliWorkload` version 1.0, and the same contract in the assembly). RC1 and RC2 CLIs don't check the contract version and may fail to run this version; update the CLI first. (#6245)

### Azure.Functions.Cli.Workloads.PowerShell 1.0.0-rc.2

- Add PowerShell Queue and Blob trigger templates. (#6226)
- Standardize bundled template metadata and adapt project contexts to the `IDirectory` filesystem abstraction. Requires Azure Functions CLI and Abstractions 5.0.0-rc.2. (#6178, #6197)
