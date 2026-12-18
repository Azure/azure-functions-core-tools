# Azure Functions CLI (developer notes)

Repository-only guidance for building and testing the CLI.

## Build and test

Use the .NET SDK selected by the repository's `global.json`:

```shell
dotnet restore
dotnet build
dotnet test
```

Run the CLI from the repository root:

```shell
dotnet run --project src/Func -- <command> [args]
```

Publish a self-contained build for the current host runtime:

```shell
dotnet publish src/Func/Func.csproj -c Release -r win-x64
./out/pub/Func/release_win-x64/azfunc --version
```

## Package as a .NET tool

From the repository root, build and install the tool from the local package
output:

```shell
dotnet pack src/Func/Func.csproj -c Release -p:PackFuncAsTool=true
dotnet tool install --global Azure.Functions.Cli --source ./out/pkg/release --prerelease
azfunc --version
```

Packing produces an `Azure.Functions.Cli` pointer package and a self-contained
package for each supported runtime. The .NET SDK selects the matching runtime
package when installing the tool. When publishing to a feed, publish runtime
packages before the pointer package.

## Iterate on workloads

Build and deploy a workload once to a local workload home:

```shell
dotnet build src/Func/Func.csproj
dotnet build src/Workloads/Stacks/Node/Workloads.Node.csproj -t:DeployForDebug -p:FuncCliEnsureWorkloadInstalled=true
```

After editing workload source, deploy again without reinstalling or repacking:

```shell
dotnet build src/Workloads/Stacks/Node/Workloads.Node.csproj -t:DeployForDebug
```

Run the CLI against that workload home:

```shell
$env:FUNC_CLI_WORKLOADS_HOME = "$PWD/.debug-workloads"
./out/bin/Func/debug/azfunc <args>
```

`eng/scripts/debug-workloads.ps1` can bootstrap all workloads or a selected
project/feature. Use the `build-workloads` skill when testing workload feed
resolution or installation itself.

The same script supports focused and copy-only iteration:

```powershell
pwsh ./eng/scripts/debug-workloads.ps1 -Project Node
pwsh ./eng/scripts/debug-workloads.ps1 -Feature node
pwsh ./eng/scripts/debug-workloads.ps1 -Project Node -SkipFuncBuild
```

`-Feature` accepts `host`, `runtime`, `dotnet`, `node`, `python`, `go`, `java`,
and `powershell`.

## Repository map

- `src/Func/` contains the CLI, command handlers, console abstractions, and
  workload engine.
- `src/Abstractions/` contains shared contracts used by the CLI and workloads.
- `src/Workloads/` contains stack, worker, host, and template workloads.
- `test/` contains CLI and workload tests.
- `eng/` contains build props, CI pipelines, and engineering scripts.
- `docs/` contains CLI and template architecture documentation.

The CLI is built with System.CommandLine, Spectre.Console, dependency
injection, and .NET 11. Optional language functionality is supplied by
installable workloads.
