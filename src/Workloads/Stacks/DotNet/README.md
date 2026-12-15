# Azure.Functions.Cli.Workloads.DotNet

## Bundled templates

The workload package includes C# and F# project and trigger templates from
`Workloads.Templates.DotNet` under `content/templates/csharp` and
`content/templates/fsharp`, respectively. F# includes HTTP, Timer, Queue Storage,
Event Grid, Event Grid Blob, Service Bus queue and topic, Event Hubs, and Cosmos
DB triggers.
Its generated `workload.json` declares that directory as `templateRoot` so the CLI
template engine can discover the templates after workload installation.

Both project templates accept `--no-http` and `--no-telemetry`. The HTTP extension
supplies the ASP.NET Core framework reference transitively. The F# project uses
`Microsoft.Azure.Functions.Worker.Sdk` to generate function metadata from the
compiled assembly; F# does not run the C# source generator. The project template
lists its `.fs` files explicitly in compile order, with `Program.fs` last. Item
templates print instructions to add each generated source file before
`Program.fs`.

The project templates declare the standard NuGet restore post action
(`210D431B-A78B-4D2F-B762-4ED3E3EA9025`). The workload registers a processor
for `dotnet` templates tagged with C# or F# (including `csharp`/`fsharp`
aliases, case-insensitively). The optional `files` argument accepts source-file
glob patterns as a semicolon-delimited string or JSON array, following
`dotnet new`. Unique matched targets restore in pattern and file-change order;
configured patterns with no matches fail. When `files` is absent or blank, primary
outputs are used, and no primary outputs is a success. Targets resolving outside
the output directory are rejected before any restore.
Every target is attempted even after a restore failure; cancellation propagates.
Restore output and detailed errors are streamed through the shared post-action
reporter. The dispatcher also displays the template's manual instructions on
failure.

The HTTP and timer trigger templates declare the standard add-reference post
action (`B17581D1-C5C9-4489-8F0A-004BE667B814`) for their extension packages.
The workload processes it for the same templates by running `dotnet add <target>
package <id>` (with `--version` when set) or `dotnet add <target> reference
<project>`. Targets come from `targetFiles` matches; if that argument is absent or blank, as in
`dotnet new`, the single project file in the nearest directory at or above the
output directory is used, filtered by the literal `projectFileExtensions`.
Multiple projects there are an error. Configured `targetFiles` with no matches
fail. Processing stops at the first failure. Framework references are unsupported.

Template-based `func new app` and `func new` both run these post actions after the
template's files are created.

The workload locates `dotnet` using `DOTNET_HOST_PATH`, the current process when
it is the `dotnet` host, `DOTNET_ROOT`, and platform-default installation paths,
in that order. If none is found, it searches absolute directories on `PATH`.
This also supports distribution-installed SDKs when the CLI runs as a global tool
and no `DOTNET_ROOT` is set.

F# item templates emit `.fs` files and declare `.fsproj` package
references. Add each generated file to a `Compile` item before `Program.fs`;
the item template prints this instruction after creation.
HTTP items also require `ConfigureFunctionsWebApplication()` in `Program.fs`.
Event Grid Blob items also require
`Microsoft.Azure.Functions.Worker.BlobStorageExtensionStartup().Configure(builder)`
in `Program.fs` immediately below `let builder = FunctionsApplication.CreateBuilder(args)`,
with the same indentation. F# does not run the source generator that registers
extension startup code; the item template prints both manual steps before
attempting package installation, so they remain visible if installation fails.

## Target frameworks

The bundled C# and F# project templates target `net10.0` by default:

```shell
func new app --output MyApp --stack dotnet --language fsharp
```

For C# projects, select .NET 11 explicitly:

```shell
func new app --output MyApp --stack dotnet --language csharp --target-framework net11.0
```

The bundled F# project template supports .NET 10 only. .NET project creation
requires a matching installed template and does not fall back to `dotnet new`.

Creating .NET 11 projects requires a .NET 11 SDK. Existing projects are built
with the installed `dotnet` SDK when running `func start` or `func run`;
`--no-build` uses the existing build output. It runs MSBuild's `GetTargetPath`
target to locate that output without compiling. Successful lookups are silent;
failed lookups include the captured diagnostics. The CLI and workload binaries
target .NET 11.

## 1.0.0-preview.1

- Initial scaffold of the .NET workload (entry point + stub project initializer).