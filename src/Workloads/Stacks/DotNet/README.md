# Azure.Functions.Cli.Workloads.DotNet

## Bundled templates

The workload package includes C# and F# project, HTTP trigger, and timer
trigger templates from `Workloads.Templates.DotNet` under
`content/templates/csharp` and `content/templates/fsharp`, respectively.
Its generated `workload.json` declares that directory as `templateRoot` so the CLI
template engine can discover the templates after workload installation.

Both project templates accept `--no-http` and `--no-telemetry`. The HTTP extension
supplies the ASP.NET Core framework reference transitively. The F# project uses
`Microsoft.Azure.Functions.Worker.Sdk` to generate function metadata from the
compiled assembly; F# does not run the C# source generator. It compiles every
`.fs` file in the project folder, with `Program.fs` last.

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

The dispatcher runs during template-based `func init` but is not yet wired into
`func new`. F# item templates emit `.fs` files and declare `.fsproj` package
references. Projects whose `.fsproj` uses
`<Compile Include="*.fs" Exclude="Program.fs" />` followed by
`<Compile Include="Program.fs" />`, as the F# project template does, compile
every `.fs` file in the project folder before `Program.fs`. F# projects created
before the template used this pattern, and other F# projects, need either that
pattern or a `Compile` item for each generated file before `Program.fs`.
Once `func new` runs these post actions, it shows this reminder only if a
post-action fails, so check the `.fsproj` after adding a function.
HTTP items also require `ConfigureFunctionsWebApplication()` in `Program.fs`.

## Target frameworks

`func init` supports C# and F# projects targeting `net10.0` (the default):

```shell
func init MyApp --stack dotnet --language fsharp
```

For C# projects, select .NET 11 explicitly:

```shell
func init MyApp --stack dotnet --language csharp --target-framework net11.0
```

As in v4, .NET 11 isolated project initialization is not yet supported for F#.
Use C# or target .NET 10 instead.

Creating .NET 11 projects requires a .NET 11 SDK. If no bundled project template
is available for the selected language, the legacy initializer installs
`Microsoft.Azure.Functions.Worker.ProjectTemplates` into its private `dotnet new`
hive. Existing projects are built with the installed `dotnet` SDK when running
`func start` or `func run`; `--no-build` uses the existing build output. It runs
MSBuild's `GetTargetPath` target to locate that output without compiling.
Successful lookups are silent; failed lookups include the captured diagnostics.
The CLI and workload binaries target .NET 11.

## 1.0.0-preview.1

- Initial scaffold of the .NET workload (entry point + stub project initializer).