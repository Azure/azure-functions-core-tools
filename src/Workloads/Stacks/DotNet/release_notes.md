### Azure.Functions.Cli.Workloads.DotNet 1.0.0-rc.3

- **Compatibility:** Declares `minCliVersion` `5.0.0-rc.2` in a v2 `workload.json`. Released RC1 and RC2 cannot read v2; update the CLI first. Current dev builds with the compatibility gate satisfy this preview minimum. The minimum becomes `5.0.0` at GA. (#6245)

### Azure.Functions.Cli.Workloads.DotNet 1.0.0-rc.2

- Add F# templates for Queue, Event Grid, Event Grid Blob, Service Bus, Event Hubs, and Cosmos DB triggers. (#6171, #6172)
- **Compatibility:** Adapt project contexts to the `IDirectory` filesystem abstraction; requires Azure Functions CLI and Abstractions 5.0.0-rc.2. (#6178)
