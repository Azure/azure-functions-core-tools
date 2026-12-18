# Node.js workload (developer notes)

Repository-only test guidance.

The project templates declare a restore post-action that runs `npm install`
when created with `func`. `dotnet new` skips the action because it uses the
same action ID for its own package restore.

Run the workload template tests from the repository root:

```shell
dotnet test test/Workloads/Templates/Node.Tests
```

The default tests require only the .NET SDK. The explicit integration test
checks that TypeScript rebuilds remove output for deleted functions:

```shell
dotnet test test/Workloads/Templates/Node.Tests -- --explicit only --filter-trait Category=Node
```

It requires Node.js LTS with npm and registry access for `npm install`, unless
`NODE_TEMPLATE_TEST_NODE_MODULES` points to an existing installation of the
generated project's dependencies.
