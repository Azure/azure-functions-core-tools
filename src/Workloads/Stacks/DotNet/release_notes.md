### Azure.Functions.Cli.Workloads.DotNet 1.0.0-rc.2

- Declare the .NET debug and JSON output options for `azfunc run` and `azfunc start` through CLI descriptors instead of `System.CommandLine`. The flags and their behavior are unchanged.
- Add F# templates for Queue, Event Grid, Event Grid Blob, Service Bus, Event Hubs, and Cosmos DB triggers. (#6171, #6172)
- **Compatibility:** Adapt project contexts to the `IDirectory` filesystem abstraction; requires Azure Functions CLI and Abstractions 5.0.0-rc.2. (#6178)
