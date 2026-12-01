# Azure Functions CLI – Node workload

This workload extends the Azure Functions CLI (`func`) with Node.js project
support (JavaScript and TypeScript): `func init --stack node` scaffolding,
language-specific options, and (via the workload model) any future Node-only
commands.

## Install

```bash
func workload install Azure.Functions.Cli.Workloads.Node
# or by alias
func workload install node
```

## Bundled templates

The workload package includes JavaScript and TypeScript project, HTTP trigger,
and timer trigger templates under `content/templates`. The template engine can
discover them through the workload's `templateRoot`. Migrating `func init` and
`func new` to these templates is separate work. HTTP triggers support function,
anonymous, and admin authorization levels, defaulting to function; their
templates declare `--auth-level` and `-a` aliases for future CLI integration.
Project settings use Azurite for local storage so timer triggers can start locally.
The project templates declare an npm restore post-action for the func host; a
Node restore processor is not yet implemented. The action is skipped by
`dotnet new`, which uses the same action ID for NuGet restore.

## Template testing

From the repository root, run `dotnet test test/Workloads/Templates/Node.Tests`.
The default tests require only the .NET SDK, including checks that `dotnet new`
generates JavaScript and TypeScript projects without running the npm restore
post-action.

To also check that TypeScript rebuilds remove output for deleted functions, set
`FUNC_NODE_TEMPLATE_BUILD_TESTS=1` and run the same command. This opt-in test is
tagged with the `Integration` category and additionally requires Node.js, npm,
and access to the npm registry. To reuse an existing installation of the generated
project's dependencies instead of running `npm install`, set
`NODE_TEMPLATE_TEST_NODE_MODULES` to its `node_modules` directory.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
