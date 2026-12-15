# Azure Functions CLI – Node workload

This workload extends the Azure Functions CLI (`func`) with Node.js project
support (JavaScript and TypeScript): `func new app --stack node` scaffolding,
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
discover them through the workload's `templateRoot`. Migrating `func new app` and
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

To check that TypeScript rebuilds remove output for deleted functions, explicitly
select the integration test:

```bash
dotnet test test/Workloads/Templates/Node.Tests -- --explicit only --filter-trait Category=Node
```

This explicit test is tagged with the `Integration` and `Node` categories.
Install Node.js LTS with npm from https://nodejs.org/ and ensure `node --version`
and `npm --version` work in your terminal. The test checks both tools before
installing dependencies or building. It requires registry access for `npm install`
unless `NODE_TEMPLATE_TEST_NODE_MODULES` points to an existing installation of the
generated project's dependencies. With that variable set, the test copies the
dependencies and builds without running `npm install` or requiring registry access.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
