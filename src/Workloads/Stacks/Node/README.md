# Azure Functions CLI – Node workload

This workload extends the Azure Functions CLI (`func`) with Node.js project
support (JavaScript and TypeScript), including project scaffolding and
language-specific options.

## Install

```bash
func workload install Azure.Functions.Cli.Workloads.Node
# or by alias
func workload install node
```

## Bundled templates

The workload package includes JavaScript and TypeScript project templates and
item templates for HTTP, timer, queue, blob, Event Grid, Event Grid blob, Event
Hubs, Cosmos DB, and Service Bus queue and topic triggers under
`content/templates`. `func new app --stack node` creates a project from them,
and `func new` adds functions. HTTP triggers support function, anonymous, and
admin authorization levels, defaulting to function; pass `--auth-level` (or
`-a`) to `func new` to choose one.
Project settings use Azurite for local storage so timer triggers can start locally.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
