# .NET workload (developer notes)

Repository-only implementation and test notes.

## Templates and post-actions

The project templates are packaged under `content/templates/csharp` and
`content/templates/fsharp`; the workload manifest exposes that directory as
`templateRoot`. Both project templates declare the standard restore post-action
(`210D431B-A78B-4D2F-B762-4ED3E3EA9025`). The workload handles .NET templates
tagged C# or F# (including aliases, case-insensitively).

For restore actions, an optional `files` argument accepts source-file glob
patterns as a semicolon-delimited string or JSON array. Matched targets are
restored in pattern and file-change order; configured patterns with no matches
fail. Without `files`, primary outputs are used. Targets outside the output
directory are rejected. Restore is attempted for each target, cancellation
propagates, and failures include the template's manual instructions.

HTTP and timer item templates declare the standard add-reference post-action
(`B17581D1-C5C9-4489-8F0A-004BE667B814`). The workload processes package
references with `dotnet add <target> package <id>` and project references with
`dotnet add <target> reference <project>`. Targets come from `targetFiles`, or
from the single project file in the nearest directory at or above the output
directory when `targetFiles` is absent. Multiple projects or configured
patterns with no matches fail; processing stops at the first failure.
Framework references are unsupported. Both `func new app` and `func new`
process these actions after creating template files.

The F# project template uses `Microsoft.Azure.Functions.Worker.Sdk` to generate
function metadata from the compiled assembly rather than the C# source
generator. Its `.fs` files are listed in compile order with `Program.fs` last.
F# item templates print instructions for adding generated files to the project
before `Program.fs`. HTTP items also require
`ConfigureFunctionsWebApplication()` in `Program.fs`. Event Grid Blob items
require `Microsoft.Azure.Functions.Worker.BlobStorageExtensionStartup().Configure(builder)`
below `let builder = FunctionsApplication.CreateBuilder(args)`. F# does not run
the source generator that registers extension startup code, so these steps are
printed before package installation is attempted.

The workload locates `dotnet` using `DOTNET_HOST_PATH`, the current process when
it is the `dotnet` host, `DOTNET_ROOT`, platform-default installation paths,
and absolute directories on `PATH`.

## Tests

Run the workload tests from the repository root:

```shell
dotnet test test/Workloads/Stacks/DotNet.Tests
```

The template projects are under `src/Workloads/Templates/DotNet`.
