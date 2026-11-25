# Building a New Workload

This guide walks through building a workload for the Azure Functions Core Tools v5 CLI. A workload is a NuGet package that the CLI loads at runtime to extend its behavior, most commonly to provide `func init` / `func new` support for a specific language stack (e.g. Node.js, Python, Java), but a workload can also contribute brand-new subcommands.

> **Spec**: this guide is the authoring view. The on-disk and on-feed layout, the `workload.json` schema, the `kind` discriminator (`workload` / `content` / `meta` / `rid-pointer`), and the install pipeline are specified in [`./proposed/workload-package-layout.md`](./proposed/workload-package-layout.md). Consult that doc for the contract; this guide stays focused on the happy-path authoring experience for `kind: workload`.

## Architecture

```
┌─────────────────────────────────┐
│  Func (the CLI executable)      │
│  Builds a host, loads workloads │
│  via AssemblyLoadContext        │
└──────────┬──────────────────────┘
           │ references (compile-time)
           ▼
┌─────────────────────────────────┐
│  Abstractions                   │
│  NuGet package with the         │
│  Workload base class,           │
│  FunctionsCliBuilder,           │
│  IProjectInitializer, …         │
└──────────┬──────────────────────┘
           │ referenced by (compile-time)
           ▼
┌─────────────────────────────────┐
│  Your Workload                  │
│  e.g. Workloads.Node             │
│  NuGet package, loaded at       │
│  runtime via reflection         │
└─────────────────────────────────┘
```

**Key principle**: workloads reference only `Abstractions`, never `Func`. The CLI loads workloads dynamically — there is no compile-time dependency from the CLI to any workload.

## How a Workload Plugs In

The CLI builds a `HostApplicationBuilder` at startup. Each installed workload is loaded into its own `AssemblyLoadContext`, instantiated, and handed a `FunctionsCliBuilder`:

```
1. CLI builds the host (HostApplicationBuilder)
2. For each entry in ~/.azure-functions/workloads.json:
     ├── Load the workload assembly into an isolated AssemblyLoadContext
     ├── Activate the Workload type named in the package's workload.json
     └── Call workload.Configure(builder)        ← workload registers services here
3. CLI builds the root command tree from DI
     ├── Built-in commands resolve workload-contributed services they consume
     │   (e.g. InitCommand consumes IEnumerable<IProjectInitializer>)
     └── Every command registered through builder.RegisterCommand(...) is
         added as a root subcommand, tagged with the workload that registered it
4. Command dispatch
```

The shape mirrors WebJobs' `IWebJobsStartup`. `Configure(FunctionsCliBuilder)` is the workload's only seam, and everything beyond it is plain .NET DI.

## Quick Start

1. Create a class library project under `src/Workloads/<kind>/<Name>/` that targets `net11.0` and packs as `PackageType=FuncCliWorkload`; omit `<kind>/` for workloads that do not belong to a grouping
2. Reference `Azure.Functions.Cli.Abstractions` (with `PrivateAssets=all` and `ExcludeAssets=runtime` so it isn't shipped inside your package)
3. Subclass `Workload` and override `DisplayName`, `Description`, and `Configure`
4. Inside `Configure`, register an `IProjectInitializer`, an `IProjectDetector` (so the resolver can claim directories owned by your workload), and/or top-level commands via `builder.RegisterCommand(...)` plus any supporting services
5. Add a `workload.json` next to your csproj describing the entry-point assembly and type
6. Add a `README.md` next to the csproj — `Release.props` auto-includes it as `<PackageReadmeFile>` so it surfaces on NuGet feeds and in `func workload list`
7. Build, package, and explicitly install your unsigned development package with `func workload install <path-to-nupkg> --allow-untrusted`. See [workload publisher trust](workload-publisher-trust.md).

## Step 1: Create the Project

Use `src/Workloads/<kind>/<Name>/` for grouped workloads. Stack workloads use
`Stacks` as the kind, while workloads without a grouping can live directly
under `src/Workloads/<Name>/`.

```bash
mkdir src/Workloads/<kind>/Node
cd src/Workloads/<kind>/Node
```

For ungrouped workloads, omit the `<kind>/` segment from the commands above.

Create the `Workloads.Node.csproj`. The csproj is the single source of truth for packaging; there are no per-folder `Directory.Build.props` for workloads.

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <Title>Node.js</Title>
    <Description>Azure Functions CLI tooling for Node.js projects.</Description>
    <PackageType>FuncCliWorkload</PackageType>
    <PackageTags>kind:workload alias:node alias:javascript alias:typescript func-workload</PackageTags>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <SuppressDependenciesWhenPacking>true</SuppressDependenciesWhenPacking>
    <NoWarn>$(NoWarn);NU5128;NU5100</NoWarn>
  </PropertyGroup>

  <ItemGroup>
    <InternalsVisibleTo Include="Azure.Functions.Cli.Workloads.Node.Tests" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="$(SrcRoot)Abstractions/Abstractions.csproj">
      <PrivateAssets>all</PrivateAssets>
      <ExcludeAssets>runtime</ExcludeAssets>
    </ProjectReference>
  </ItemGroup>

  <ItemGroup>
    <None Include="workload.json" Pack="true" PackagePath="/" />
    <None Include="$(OutputPath)$(AssemblyName).dll" Pack="true" PackagePath="tools/any/" Visible="false" />
  </ItemGroup>

</Project>
```

What each piece does:

- `PackageType=FuncCliWorkload` is how the CLI's catalog discovers workload packages (see `docs/proposed/workload-package-layout.md` §5, §7).
- `Title` is the display name surfaced by NuGet feed UIs; `Description` is the one-line summary. The `Workload` class's `DisplayName` / `Description` overrides serve the same purpose for `func workload list` (no duplication: feed metadata vs. running CLI).
- `PackageTags` should include exactly one `kind:<workload|content|meta>` tag matching `workload.json`'s `kind`, plus one or more `alias:<name>` tags so `func workload install <alias>` resolves. `func-workload` is recommended for generic feed UI discoverability.
- `IncludeBuildOutput=false` + the explicit `<None Include="$(OutputPath)$(AssemblyName).dll" ... PackagePath="tools/any/" />` puts the workload assembly under `tools/any/` instead of `lib/`, which is where the loader looks.
- `<None Include="workload.json" ... PackagePath="/" />` ships the manifest at the package root.
- `SuppressDependenciesWhenPacking=true` plus `PrivateAssets=all` / `ExcludeAssets=runtime` on the `Abstractions` reference keep the workload self-contained: the CLI provides Abstractions (and the other host-shared contract assemblies, see §9.2 of the layout spec) at runtime. The same `PrivateAssets=all` rule applies to **every** `<PackageReference>` you add later, not just `Abstractions`.
- `NU5128`/`NU5100` are suppressed because we deliberately ship without `lib/` and place files under `tools/any/`.

### Runtime-specific workload packages

Set `RuntimeIdentifiers` when a workload's payload differs by platform. The Workload SDK then produces one user-facing pointer package and one implementation package per RID:

```xml
<PropertyGroup>
  <RuntimeIdentifiers>win-x64;linux-x64;linux-arm64;osx-x64;osx-arm64</RuntimeIdentifiers>
  <PackAsWorkload>true</PackAsWorkload>
  <WorkloadKind>content</WorkloadKind>
  <WorkloadAlias>python-worker</WorkloadAlias>
</PropertyGroup>
```

- The pointer keeps the project package ID, uses package type `FuncCliWorkload`, and contains a `kind: rid-pointer` manifest whose `packages` map selects the implementation for each RID.
- Each implementation uses the package ID `<pointer-package-id>.<rid>`, package type `FuncCliWorkloadRidPackage`, and retains the authored `workload` or `content` kind.
- The SDK writes `runtimeIdentifier` into every implementation manifest and adds the matching `rid:<rid>` package tag. Do not author either value independently.
- Implementation payloads ship under `tools/<rid>/` rather than `tools/any/`; the CLI derives the content root from the manifest's `runtimeIdentifier`.
- Publish the pointer and every implementation at the same exact version and to the same feed. The CLI resolves only the mapped package ID at the pointer's exact version from the source that supplied the pointer.

Users install, update, uninstall, and list the pointer identity. The CLI records the selected physical implementation and RID as ownership details; `func workload list --json` exposes both logical and physical package IDs.

> **Pack scope.** The package must contain the publish output (workload `.dll`, `.deps.json`, optional `.pdb`, every transitive managed dependency, and any `runtimes/<rid>/` assets the dependencies ship). Use the Workload SDK's `PackAsWorkload` targets rather than manually copying only the primary assembly when a workload has a runtime dependency closure.

Add a sibling `Directory.Version.props` for the workload version:

```xml
<Project>
  <PropertyGroup>
    <VersionPrefix>1.0.0</VersionPrefix>
    <VersionSuffix>preview.1</VersionSuffix>
  </PropertyGroup>
</Project>
```

And a `release_notes.md`:

```markdown
# Azure.Functions.Cli.Workloads.Node

## 1.0.0-preview.1

- Initial scaffold of the Node.js workload (entry point + stub project initializer).
```

Add a `workload.json` that points at your entry-point type. `assemblyPath` is **relative to the package root**, with a legacy `tools/any/` fallback (no leading `/`, no `..`); `type` is the FQN of your `Workload` subclass. Assemblies conventionally live under `tools/<rid>/` or `tools/any/`. For RID-specific assemblies, include `tools/<rid>/` in `assemblyPath`; the loader does not automatically search that directory.

```json
{
  "$schema": "https://aka.ms/func-workloads/package/v1/schema.json",
  "kind": "workload",
  "entryPoint": {
    "assemblyPath": "Azure.Functions.Cli.Workloads.Node.dll",
    "type": "Azure.Functions.Cli.Workloads.Node.NodeWorkload"
  }
}
```

Runtime (`kind: workload`) manifests may also declare an optional single string
`templateRoot`, such as `"content/templates"`, relative to the **physical package root**
(not `tools/any/` or `tools/<rid>/`). Missing or null means no declared template root.
The CLI validates this declaration and persists it in the installed workload registry.
The declaration alone does not install a TemplateEngine package.
Content, meta, and RID-pointer manifests cannot declare a non-null `templateRoot`.
For SDK-generated manifests, set `<WorkloadTemplateRoot>content/templates</WorkloadTemplateRoot>`
in the workload project. For multi-RID runtime workloads, the SDK omits the root
from the generated pointer manifest and retains it in each implementation manifest;
the authored property remains available for content layout.
To bundle files from another project, add
`Pack="true"` to its `ProjectReference`. The workload SDK packs that project's
copy-to-output items, using each item's `TargetPath` as its package path. Add
`TargetPathPrefix` to the same reference to place those items under a directory
in both the build output and the package. The .NET stack workload references
`Workloads.Templates.DotNet` with `TargetPathPrefix="$(WorkloadTemplateRoot)"`,
so the template project stays layout-agnostic.

Go, Java, Node.js, PowerShell, and Python use the same wiring with empty template
projects under `src/Workloads/Templates/` and one skipped placeholder test per
project under `test/Workloads/Templates/`. Until template files are added, each
template project contains a `placeholder.txt` so the declared `content/templates`
directory exists in the package. Remove it when adding templates.

Paths must be relative according to the current platform's `Path.IsPathRooted`
rules. The CLI normalizes both slash styles, combines the declaration with the
package directory, and uses `Path.GetFullPath` to reject paths that resolve outside
or to the package root itself. Containment is separator-bounded and compared
case-insensitively on Windows, ordinally elsewhere. `.` and `..` segments and
repeated separators are resolved; registry paths use `/` without trailing separators.
This is lexical containment, not symbolic-link resolution or a guarantee that
directory names are valid on every filesystem. Authors must choose names supported
on their target platforms.

The registry stores package identity, not an absolute installation path. When reading entries, the workload store hydrates the non-serialized `PackageRoot` from the configured workload home, package id, and version. Entries saved or returned by ownership changes are bound to that same store's paths.

Add a `README.md` next to the csproj. `Release.props` auto-wires it as `<PackageReadmeFile>` (and the Functions icon as `<PackageIcon>`), so both surface on NuGet feeds without extra packing config. Use it to describe the workload's purpose, the language(s) it supports, and any prerequisites.

## Step 2: Subclass `Workload`

`Workload` is an abstract class in `Azure.Functions.Cli.Abstractions` (under `Azure.Functions.Cli.Workloads`). The CLI loader instantiates the type named in `workload.json` and calls `Configure`. **It must have a parameterless constructor.**

```csharp
// NodeWorkload.cs
using Azure.Functions.Cli.Workloads;
using Microsoft.Extensions.DependencyInjection;

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Entry-point for the Node.js workload. Registers the project initializer
/// and any Node-specific services.
/// </summary>
public sealed class NodeWorkload : Workloads.Workload
{
    public override string DisplayName => "Node.js";

    public override string Description => "Azure Functions CLI tooling for Node.js projects.";

    public override void Configure(FunctionsCliBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton<IProjectInitializer, NodeProjectInitializer>();
        // builder.RegisterCommand<NodeTopLevelCommand>();
        // …any other services your providers depend on
    }
}
```

`DisplayName` and `Description` surface in `func workload list`. Package id and version aren't on the class: they come from the csproj/`Directory.Version.props` (single source of truth) and are persisted in the global registry at install time.

## Step 3: Implement IProjectInitializer

`IProjectInitializer` extends `func init`. Each registered initializer owns a stack, contributes any extra options it needs, and scaffolds the project.

```csharp
// NodeProjectInitializer.cs
using System.CommandLine;
using System.CommandLine.Parsing;
using Azure.Functions.Cli.Workloads;

namespace Azure.Functions.Cli.Workloads.Node;

internal sealed class NodeProjectInitializer : IProjectInitializer
{
    public string Stack => "node";

    public string DisplayName => "Node.js";

    public IReadOnlyList<string> SupportedLanguages => ["JavaScript", "TypeScript"];

    public bool CanHandle(string stack) =>
        stack.Equals("node",       StringComparison.OrdinalIgnoreCase) ||
        stack.Equals("javascript", StringComparison.OrdinalIgnoreCase) ||
        stack.Equals("typescript", StringComparison.OrdinalIgnoreCase);

    // Workload-specific options. Registered through the supplied IInitOptionRegistry,
    // which is what lets options like `--no-bundles` that multiple stacks contribute
    // appear once in --help and resolve to the same instance for every workload that
    // reads them back. Stash the canonical instance returned by GetOrAdd and read
    // values from it inside InitializeAsync.
    public Option<string> PackageManagerOption { get; private set; } = default!;

    public IReadOnlyList<Option> GetInitOptions(IInitOptionRegistry registry)
    {
        PackageManagerOption = registry.GetOrAdd(new Option<string>("--package-manager")
        {
            Description = "The package manager to use (npm, yarn, pnpm)",
            DefaultValueFactory = _ => "npm"
        });

        return [PackageManagerOption];
    }

    public async Task InitializeAsync(
        InitContext context,
        ParseResult parseResult,
        CancellationToken cancellationToken = default)
    {
        var packageManager = parseResult.GetValue(PackageManagerOption) ?? "npm";
        var language       = context.Language ?? "JavaScript";
        var projectPath    = context.WorkingDirectory.Info.FullName;

        await File.WriteAllTextAsync(
            Path.Combine(projectPath, "package.json"),
            GeneratePackageJson(context.ProjectName ?? "my-functions-app"),
            cancellationToken);

        // …host.json, local.settings.json, tsconfig.json, etc.
    }

    // ... helper methods to generate file contents ...
}
```

### Contexts

`func init` (and other built-in commands) pass the workload a context object. Common inputs live on the `WorkloadContext` base record; command-specific inputs live on the derived record.

| Type | Provides |
|------|----------|
| `WorkloadContext` (base) | `WorkingDirectory` — the directory (`DirectoryInfo` + `WasExplicit` flag) the command is operating from. The CLI guarantees `WorkingDirectory.Info` exists before invoking your initializer, so you don't need to call `Directory.CreateDirectory`. Stack-specific concepts like dotnet's `.csproj` are not modelled here; workloads add their own options for those. |
| `InitContext` | `ProjectName`, `Language`, `Force` |

Workload-specific option values flow through the `ParseResult`, so the CLI never has to know about your options.

## Step 4 (optional): Contribute New Commands

For "feature" workloads that aren't tied to a stack — say a Durable Functions workload — register top-level commands through `builder.RegisterCommand(...)`. Workload commands derive from `FuncCommand` (in `Azure.Functions.Cli.Workloads`), which is parser-independent: you describe the command's name, description, options, arguments, and subcommands using lightweight descriptors, and read parsed values through a `FuncCommandInvocationContext` at execution time. The CLI tracks which workload each command came from for diagnostics and collision reporting.

```csharp
using Azure.Functions.Cli.Workloads;

internal sealed class DurableCommand : FuncCommand
{
    private static readonly FuncCommandOption<string> InstanceOption =
        new("--instance-id", "-i", "Orchestration instance id");

    public override string Name => "durable";

    public override string Description => "Manage Durable Functions";

    public override IReadOnlyList<FuncCommand> Subcommands =>
    [
        new ListInstancesCommand(),
        new StartNewCommand(),
    ];

    public override Task<int> ExecuteAsync(
        FuncCommandInvocationContext context,
        CancellationToken cancellationToken) => Task.FromResult(0);

    private sealed class ListInstancesCommand : FuncCommand
    {
        public override string Name => "get-instances";

        public override string Description => "List orchestration instances.";

        public override IReadOnlyList<FuncCommandOption> Options => [InstanceOption];

        public override Task<int> ExecuteAsync(
            FuncCommandInvocationContext context,
            CancellationToken cancellationToken)
        {
            var instanceId = context.GetValue(InstanceOption);
            // …list instances…
            return Task.FromResult(0);
        }
    }

    private sealed class StartNewCommand : FuncCommand
    {
        public override string Name => "start-new";

        public override string Description => "Start a new orchestration.";

        public override Task<int> ExecuteAsync(
            FuncCommandInvocationContext context,
            CancellationToken cancellationToken) => Task.FromResult(0);
    }
}

public sealed class DurableWorkload : Workloads.Workload
{
    public override string DisplayName => "Durable Functions";

    public override string Description => "Durable Functions management commands.";

    public override void Configure(FunctionsCliBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Pick the overload that fits how your command is constructed:
        //   builder.RegisterCommand(new DurableCommand());        // simple instance
        //   builder.RegisterCommand<DurableCommand>();            // DI-constructed (recommended)
        //   builder.RegisterCommand(typeof(DurableCommand));      // by runtime Type
        builder.RegisterCommand<DurableCommand>();
    }
}
```

This produces `func durable get-instances`, `func durable start-new`, and so on. Reading parsed values goes through the supplied `FuncCommandInvocationContext` using the **same descriptor instance** the command exposes through `Options` / `Arguments` — descriptors are looked up by reference identity, so don't construct a new descriptor every time you read a value.

> The host wraps your `FuncCommand` in an internal adapter that carries the owning `WorkloadInfo`, so `func` can identify the source workload in collision warnings and diagnostics. Don't register raw `System.CommandLine.Command` services through `builder.Services` — the parser only consumes commands registered through `RegisterCommand`.

## Template Post Actions

Workloads can implement `Azure.Functions.Cli.Templates.PostActions.IPostActionProcessor`
and register it during `Configure`:

```csharp
public override void Configure(FunctionsCliBuilder builder)
{
    builder.AddTemplateComponent<MyPostActionProcessor>();
}
```

`IPostActionProcessor` extends the CLI-owned `ITemplateComponent`. Its `Guid Id`
matches a template's `postActions[].actionId`, and its
`Task<bool> ProcessAsync(PostActionContext context, CancellationToken cancellationToken)`
returns `true` on success or `false` when the action failed and manual instructions
should be displayed. Forward cancellation to any asynchronous work. Unexpected
exceptions propagate; they are not converted into successful actions.

The context contains the action ID, read-only arguments, description, manual
instructions, `ContinueOnError`, output directory, relative primary output paths,
file-change metadata, a source-file matcher, and a `Reporter`. Collections are
independent, immutable snapshots.
Both primary outputs and file-change target paths use `/` directory separators
on all platforms. File changes describe effects evaluated by the engine, not a
filesystem audit.
Workloads need only the `Abstractions` reference: no `Microsoft.TemplateEngine`
types, engine settings, or engine service providers cross the boundary.

When available, `context.FileMatcher.MatchTargetPaths(pattern)` applies template
glob semantics to source-relative paths and returns the corresponding generated
target paths. `FileMatcher` is null when source-path metadata is unavailable.

`context.GetConfiguredFiles("files")` resolves the named argument's source
patterns to absolute generated paths. It supports semicolon-delimited strings
or JSON arrays and accepts an optional target-path predicate.

For the standard restore action, derive from `RestorePostAction`. It supplies
the action ID, selects `files` or falls back to primary outputs, and attempts
each target. Implement `CanProcess` for the supported template tags and
`RestoreAsync` for one target; return false for expected restore failures.

For the standard add-reference action (`B17581D1-C5C9-4489-8F0A-004BE667B814`),
derive from `AddReferencePostAction<TReference>`, where `TReference` is the
workload's `PostActionReference` subtype. It validates the required `reference` and
`referenceType` arguments and the optional `version`, then selects targets from
`targetFiles`. When nothing matches, it calls the virtual `TryFindTargets`,
which finds nothing by default. Targets are processed in order, stopping at the
first failure. In the workload processor's constructor, declare supported
reference types and their methods:

```csharp
RegisterReferenceHandlers(
    ("package", AddPackageReferenceAsync),
    ("project", AddProjectReferenceAsync));
```

Each method takes `(PostActionContext context, string targetPath,
PostActionReference reference, CancellationToken cancellationToken)` and returns
`Task<bool>`. Type names are matched case-insensitively; blank names, null
handlers, and duplicate names are rejected. The base class defines no reference
types. Unregistered types report an unsupported-reference error. Handlers own
type-specific reporting and interpretation of reference properties, including
any path resolution or template rename handling. The default `TryGetReference`
implementation populates the subtype's properties from matching post-action
arguments; override it when a workload needs custom creation or conversion.
Subtypes can add properties for ecosystem-specific values such as registries
or classifiers.
`context.GetConfiguredPaths(name)` resolves an argument's paths against the
output directory without source matching.

Use `context.Reporter.ReportStatus(message)` for status and
`context.Reporter.WriteLog(line, FunctionsReportSeverity.Info)` for subprocess
output. `Warning` and `Error` severities are also available. This uses the same
`IFunctionsReporter` contract and `FunctionsReportSeverity` enum as project
host-run reporting. The CLI currently supplies a no-op reporter to post-action
processors, so their status and output are discarded. When a processor returns
`false`, the dispatcher still displays the template's manual instructions.

The generic registration activates the processor through DI and retains it as a
singleton. An already-registered implementation is reused and remains owned by
DI. Otherwise the CLI creates and disposes it. The instance overload,
`builder.AddTemplateComponent(processor)`, leaves disposal to its caller.
The CLI currently bridges post-action processors to the engine. Other
`ITemplateComponent` contracts can be registered but are ignored until the CLI
supports them; arbitrary template-engine types are not exposed.

The .NET stack workload registers the standard NuGet restore action
(`210D431B-A78B-4D2F-B762-4ED3E3EA9025`) for `dotnet` templates tagged with
`C#`, `csharp`, `F#`, or `fsharp` (case-insensitive). Its optional `files`
argument accepts the same source-relative patterns as `dotnet new`, either as a
semicolon-delimited string or a JSON array. If no files match, it restores the
primary outputs instead; no matching files and no primary outputs is a success.

It also registers the add-reference action (`B17581D1-C5C9-4489-8F0A-004BE667B814`)
for the same templates, running `dotnet add <target> package <id> [--version <v>]`
or `dotnet add <target> reference <project>`. When `targetFiles` matches no
generated files, it follows `dotnet new`: it uses the single project file in the
nearest directory at or above the output directory, filtered by the literal
`projectFileExtensions` (compared case-insensitively). Multiple projects in that
directory are an error. If none are found, existing `targetFiles` paths are used.
Its project-reference handler resolves references to absolute paths, following
template renames when the reference matches exactly one generated file.

### Selecting a Processor

Implement `bool CanProcess(PostActionSelectionContext context)` to declare
applicability. The immutable context contains the selected template's `Stack` and
`Language` tags, trimmed but otherwise unchanged. Missing or blank tags are
represented by empty strings, so workloads can reject them in `CanProcess`.
A runtime workload can contribute processors for any stack without registering
an `IProjectStack`:

```csharp
public bool CanProcess(PostActionSelectionContext context)
{
    ArgumentNullException.ThrowIfNull(context);
    return string.Equals(context.Stack, "node", StringComparison.OrdinalIgnoreCase)
        && (string.Equals(context.Language, "TypeScript", StringComparison.OrdinalIgnoreCase)
            || string.Equals(context.Language, "ts", StringComparison.OrdinalIgnoreCase));
}
```

Processors choose accepted values and aliases explicitly; the CLI does not
resolve them through installed stacks. A workload that owns an `IProjectStack`
can instead return `context.IsCompatibleWith(stack)`, which matches the stack ID
and its supported languages or aliases case-insensitively. `CanProcess` must be synchronous and
side-effect-free. For example, the predicate above accepts this template:

```json
{
  "tags": {
    "stack": "node",
    "language": "TypeScript"
  }
}
```

Core CLI processors always win for their action IDs, without evaluating workload
predicates. Otherwise the CLI evaluates every registered candidate's `CanProcess`
for that action ID before executing any processor. Exactly one must accept the
context. No eligible processor or multiple eligible
registrations produce a diagnostic without executing a workload processor.
Overlaps are detected for the selected template at dispatch, not at registration.
Conflict diagnostics identify the contributing workloads and processor types.
Repeated registration of the same eligible instance is also a conflict.

There is no registration-order or first-success fallback, even when only one
processor is installed. A `false` execution result is a failure, not permission
to try another processor after possible side effects. Manual instructions and
`continueOnError` apply as for other post-action failures. Predicate exceptions
propagate just like unexpected execution exceptions.

`func new` dispatches post actions after successful item creation; registering
a processor makes it available to that command. `func init` does not yet
dispatch post actions. Dry runs never evaluate predicates or execute
processors. Script permission policy remains deferred.

## Reading Workload-Specific Options

Built-in commands collect options from every registered provider during command construction, so they appear in `--help` automatically. Inside `InitializeAsync` (or any other provider method), read your option values from the supplied `ParseResult`:

```csharp
var packageManager = parseResult.GetValue(PackageManagerOption);
```

This is how workloads read their own options without the CLI needing to know about them.

`func init` groups stack-specific options under `IProjectInitializer.DisplayName`; `func run` / `func start` uses the matching `IProjectStack.DisplayName`. Stack headings follow the general `Options` section in ordinal, case-insensitive alphabetical order; options within each group retain their registration order. Stack IDs are matched case-insensitively, with the contributor's stack ID used when no descriptor is registered. Return the canonical options from the registry so shared options remain in the general `Options` section without duplicates. Built-in and bundle options also stay in that general section.

## Testing

The contract is plain DI, so tests don't need the host:

```csharp
[Fact]
public void Configure_RegistersInitializer()
{
    var services = new ServiceCollection();
    var builder = Substitute.For<FunctionsCliBuilder>();
    builder.Services.Returns(services);

    new NodeWorkload().Configure(builder);

    using var sp = services.BuildServiceProvider();
    var initializers = sp.GetServices<IProjectInitializer>().ToList();
    Assert.Single(initializers);
    Assert.IsType<NodeProjectInitializer>(initializers[0]);
}
```

Use NSubstitute to verify `AddTemplateComponent<T>()` or instance registrations
without starting the host. Test processors directly with a `PostActionContext`
and substitute their I/O dependencies. The CLI's integration tests cover
predicate selection, overlap rejection, core precedence, and isolated assembly loading.

Initializers are themselves easy to unit-test: drive them with a temp directory and a synthetic `ParseResult`.

## Debugging

Workloads load into the CLI process via `LoadFromAssemblyPath`, so the
debugger steps into them as long as the workload's PDB sits next to its DLL
in the install directory.

The `DeployForDebug` MSBuild target (in `eng/build/WorkloadDebug.targets`,
imported by every project) handles the build + copy. It's safe to invoke on
any project; it no-ops for anything that isn't `PackageType=FuncCliWorkload`.

```bash
dotnet build src/Workloads/Stacks/Node/Workloads.Node.csproj -t:DeployForDebug \
    -p:FuncCliWorkloadsHome=$PWD/.debug-workloads
```

The home is resolved as `$(FuncCliWorkloadsHome)` property, then
`FUNC_CLI_WORKLOADS_HOME` env var, then `$(RepoRoot).debug-workloads`.

### Two modes

By default `DeployForDebug` is **deploy-only**: it errors if no install of
`<id>@<version>` exists at the resolved home. This is intentional. The
install state of the home is part of what you're debugging (e.g. "what does
`func run` do when only the stack is installed and the worker is missing?"),
so the target won't silently mutate it.

Pass `-p:FuncCliEnsureWorkloadInstalled=true` to opt into a one-time pack +
`func workload install --force` when the install is missing. Subsequent runs
detect the install and skip straight to the copy.

Publisher verification also applies to that install step. For unsigned local
builds, explicitly preinstall the package with
`func workload install <path-to-nupkg> --allow-untrusted --force` in the same
`FUNC_CLI_WORKLOADS_HOME` first. The debug target does not bypass publisher trust.

### VS Code launch configs

Two profiles wrap the two modes:

- **Run func cli (debug workload)** uses `-t:DeployForDebug` only. Expects
  you to have set up the home you want to test against.
- **Run func cli (debug workload, auto-install)** adds
  `-p:FuncCliEnsureWorkloadInstalled=true`. Good for the first iteration on
  a fresh `.debug-workloads/` when the package satisfies publisher trust.
  For unsigned local builds, use the explicit preinstall step above.

Both pick a stack csproj (Node / Python / DotNet / Go) and point
`FUNC_CLI_WORKLOADS_HOME` at `${workspaceFolder}/.debug-workloads`.
Breakpoints in both Func and the workload source bind once the workload
loads.

> The picker only lists stack workloads, since the content-only packages
> (host, workers, extension bundles) have no managed entry assembly to step
> into.

### Bootstrapping richer scenarios

The auto-install mode only installs the workload you picked. For end-to-end
runs (`func run`) you also need a host and the matching language worker
installed, since workload installs are not transitive today. Three recipes:

- **Rebuild preinstalled workloads**: `eng/scripts/debug-workloads.ps1`
  drives `DeployForDebug` for workloads in the repo, using
  `.debug-workloads/` so VS Code F5 finds them. For unsigned local builds,
  first pack and explicitly install every workload you intend to deploy with
  `func workload install <path-to-nupkg> --allow-untrusted --force`, using
  `FUNC_CLI_WORKLOADS_HOME` set to that same directory. Use the file-based
  recipe below as a starting point.
  ```bash
  pwsh ./eng/scripts/debug-workloads.ps1                # rebuild all preinstalled workloads
  pwsh ./eng/scripts/debug-workloads.ps1 -Project Node  # iterate on one preinstalled workload
  ```
  An existing install of each workload's current package ID/version is
  required for the copy-only path. Missing installs trigger strict installation;
  the script does not bypass publisher trust. `-Clean` removes the workloads
  home before attempting installation, so it cannot bootstrap unsigned local
  builds. After cleaning the home, explicitly preinstall those packages again
  before rerunning without `-Clean`.
- **Single language, file-based**: pack and install just what you need.
  ```bash
  dotnet pack src/Workloads/Host/Workloads.Host.csproj                -c Debug -o /tmp/funcpkgs
  dotnet pack src/Workloads/Workers/Node/Workloads.Workers.Node.csproj -c Debug -o /tmp/funcpkgs
  export FUNC_CLI_WORKLOADS_HOME="$PWD/.debug-workloads"
  ./out/bin/Func/debug/func workload install /tmp/funcpkgs/Azure.Functions.Cli.Workloads.Host.*.nupkg --allow-untrusted
  ./out/bin/Func/debug/func workload install /tmp/funcpkgs/Azure.Functions.Cli.Workloads.Workers.Node.*.nupkg --allow-untrusted
  ```
- **All workloads via a local feed**: see the `build-workloads` skill in
  `.github/skills/build-workloads/`. Use this when what you're testing is
  `func workload install` itself (feed resolution, manifest behaviour, etc.).
  Otherwise the script above is faster.

Once bootstrapped, every F5 redeploys only the workload you're iterating on
and leaves the rest of the home untouched.

## Solution + CI

Add the project (and its test project) to the solution:

```bash
dotnet sln add src/Workloads/<kind>/Node/Workloads.Node.csproj
dotnet sln add test/Workloads/<kind>/Node.Tests/Workloads.Node.Tests.csproj
```

For ungrouped workloads, omit the `<kind>/` segment from the solution paths.

After adding the projects, ensure `Azure.Functions.Cli.slnx` places them in
solution folders that mirror the filesystem hierarchy:

```xml
<Folder Name="/src/Workloads/<kind>/">
  <Project Path="src/Workloads/<kind>/Node/Workloads.Node.csproj" />
</Folder>
<Folder Name="/test/Workloads/<kind>/">
  <Project Path="test/Workloads/<kind>/Node.Tests/Workloads.Node.Tests.csproj" />
</Folder>
```

For ungrouped workloads, use `/src/Workloads/` and `/test/Workloads/` as the
solution folders. Do not leave grouped workload projects under only `/src/` or
`/test/`.

Workloads share a single CI job template, `eng/ci/templates/jobs/build-workload.yml`, parameterised by `WorkloadProjectName`. Each workload owns two thin pipeline files that extend the 1ES template and pass that parameter:

- `eng/ci/workloads/<name>/public-build.yml` — 1ES Unofficial template (PR + branch builds).
- `eng/ci/workloads/<name>/official-build.yml` — 1ES Official template (push + release branches, with the pack stage).

Both should set path filters to scope triggers to:

- `src/Abstractions/**`
- `src/Workloads/<kind>/<Name>/**`
- `test/Workloads/<kind>/<Name>.Tests/**`
- `eng/ci/templates/jobs/build-workload.yml`
- The pipeline file itself

For ungrouped workloads, omit the `<kind>/` segment from the path filters.

Use the Python pipelines (`eng/ci/workloads/python/{public,official}-build.yml`) as the reference. New workloads should not introduce per-workload job/step templates: `build-workload.yml` already covers build, test, and pack.

## Checklist

- [ ] New project `src/Workloads/<kind>/<Name>/Workloads.<Name>.csproj`, packs as `PackageType=FuncCliWorkload`, references `Abstractions` with `PrivateAssets=all` / `ExcludeAssets=runtime`
- [ ] `Directory.Version.props` and `release_notes.md` next to the csproj
- [ ] `README.md` next to the csproj (auto-packed by `Release.props` as `<PackageReadmeFile>`)
- [ ] `workload.json` next to the csproj, listing the entry-point `assemblyPath` and `type`
- [ ] Subclass of `Workload` with a parameterless constructor, overriding `DisplayName`, `Description`, and `Configure`
- [ ] `Configure(FunctionsCliBuilder)` null-checks `builder` and registers an `IProjectInitializer` and/or top-level commands via `builder.RegisterCommand(...)`
- [ ] `IProjectInitializer.GetInitOptions(IInitOptionRegistry registry)` registers any extra options the initializer needs via `registry.GetOrAdd(...)` and returns the canonical instances (return `[]` for stubs; only throw from `InitializeAsync`)
- [ ] Test project `test/Workloads/<kind>/<Name>.Tests/Workloads.<Name>.Tests.csproj`, assembly name `Azure.Functions.Cli.Workloads.<Name>.Tests` (matches the workload's `InternalsVisibleTo`)
- [ ] Both projects added to `Azure.Functions.Cli.slnx` under solution folders that mirror their source and test paths
- [ ] `eng/ci/workloads/<name>/{public,official}-build.yml` extending `eng/ci/templates/jobs/build-workload.yml` with `WorkloadProjectName: <Name>`
- [ ] `dotnet build` and `dotnet test` pass
