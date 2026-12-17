### Azure.Functions.Cli.Workloads.DotNet 1.0.0-rc.3

- **Compatibility:** Packed with workload contract 1.0 (package type `FuncCliWorkload` version 1.0, and the same contract in the assembly). RC1 and RC2 CLIs don't check the contract version and may fail to run this version; update the CLI first. (#6245)

### Azure.Functions.Cli.Workloads.DotNet 1.0.0-rc.2

- Add F# templates for Queue, Event Grid, Event Grid Blob, Service Bus, Event Hubs, and Cosmos DB triggers. (#6171, #6172)
- **Compatibility:** Adapt project contexts to the `IDirectory` filesystem abstraction; requires Azure Functions CLI and Abstractions 5.0.0-rc.2. (#6178)
