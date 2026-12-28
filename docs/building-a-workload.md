# Building a New Workload

This guide walks through building a workload for the Azure Functions CLI v5. A workload is a NuGet package that the CLI loads at runtime to extend its behavior, most commonly to provide `azfunc new app` / `azfunc new` support for a specific language stack (e.g. Node.js, Python, Java), but a workload can also contribute brand-new subcommands.

> For the underlying on-disk and on-feed layout and the `kind` discriminator, see the [package layout proposal](../proposed/workload-package-layout.md). This guide describes the current workload SDK and stack contracts.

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
│  IProjectStack, …               │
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
     │   (e.g. NewAppWorkflow consumes installed IProjectStack registrations)
     └── Every command registered through builder.RegisterCommand(...) is
         added as a root subcommand, tagged with the workload that registered it
4. Command dispatch
```

The shape mirrors WebJobs' `IWebJobsStartup`. `Configure(FunctionsCliBuilder)` is the workload's only seam, and everything beyond it is plain .NET DI.

## Quick Start

1. Create a class library project under `src/Workloads/<kind>/<Name>/` that targets `net11.0` and packs as `PackageType=FuncCliWorkload`; omit `<kind>/` for workloads that do not belong to a grouping
2. Reference `Azure.Functions.Cli.Abstractions` (with `PrivateAssets=all` and `ExcludeAssets=runtime` so it isn't shipped inside your package)
3. If this package provides a project stack, declare its `StackIdentifier`, `Title`, and `Description` in the project
4. Subclass `Workload`, register its stack and capabilities in `Configure`, and mark the assembly with `[assembly: CliWorkload<YourWorkload>()]`
5. Let the workload SDK generate `workload.json`. A workload that only contributes commands does not need a stack
6. Add a `README.md` next to the csproj — `Release.props` auto-includes it as `<PackageReadmeFile>` so it surfaces on NuGet feeds and in `azfunc workload list`
7. Build, package, and explicitly install your unsigned development package with `azfunc workload install <path-to-nupkg> --allow-untrusted`. See [workload publisher trust](workload-publisher-trust.md).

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
    <StackIdentifier>node</StackIdentifier>
    <PackAsWorkload>true</PackAsWorkload>
    <WorkloadKind>workload</WorkloadKind>
  </PropertyGroup>

  <ItemGroup>
    <InternalsVisibleTo Include="Azure.Functions.Cli.Workloads.Node.Tests" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="$(SrcRoot)Abstractions/Abstractions.csproj" />
  </ItemGroup>

</Project>
```

`<StackIdentifier>` supplies `StackDescriptor.Identifier`, the stable spelling accepted by `azfunc new app --stack` and stored in `.func/config.json`. `WorkerRuntime` defaults to this ID. Override it when the host uses a different name: the Go workload declares `<StackIdentifier>go</StackIdentifier>` and `<WorkerRuntime>native</WorkerRuntime>`. `Title` is a human label, never an input alias.

The SDK projects this declaration into NuGet (`stack:<id>`, `alias:<id>`, `worker-runtime:<runtime>`, title and description) and into the package's `workload.json`. The CLI associates it with the **evaluated NuGet package ID**, not a naming convention. For example, a project may declare `<StackIdentifier>comet</StackIdentifier>` and `<PackageId>Contoso.DevKit</PackageId>`. It appears in `azfunc workload search --stack` and installs with `azfunc workload install Contoso.DevKit --exact`. Declaring a stack does not create an `azfunc setup` dependency recipe.

When several packages declare the same alias or stack ID, the CLI prefers packages in the reserved `Azure.Functions.Cli.Workloads.` namespace and reports ambiguity only if that still leaves more than one. Install a specific package by ID with `--exact`.

Search uses the `FuncCliWorkload` package type, not the optional `func-workload` tag. On sources without server-side package-type filtering, such as Azure Artifacts, the CLI reads package manifests to verify the type without downloading package archives. Unfiltered discovery on these sources (such as the `azfunc setup` stack picker and alias resolution) only considers packages whose IDs start with `Azure.Functions.Cli.`; find workloads published under other IDs with a search query, or install them by package ID with `--exact`. Ordinary dependencies and RID-specific implementation packages are excluded. For searches over 1,000 results, the feed needs to confirm the package type in its results; otherwise, the CLI reports an error rather than scanning the whole feed or returning a partial inventory. Narrow the search or install a known package ID with `--exact`.

Search reads metadata for the exact version and source. Installation captures the actual package manifest in that version's registry entry. Help and project commands use the installed descriptor without querying the feed. A preview can change its title while an installed stable version continues to show its own title.

Before reading the workload manifest, installation checks the `.nuspec` package type version for `FuncCliWorkload` and `FuncCliWorkloadRidPackage`. This contract version is separate from the package release version. The CLI compares only the major and minor components. Its supported range starts at `.0` of the referenced Abstractions version's major and ends at that version's minor, inclusive. For example, Abstractions `5.0` supports `[5.0, 5.0]`, while `5.2` would support `[5.0, 5.2]`. The CLI also accepts `0.0`, including when the version is omitted.

After loading the entry assembly into its collectible context, but before resolving the workload's entry-point type, the CLI checks its assembly references. If the assembly references `Azure.Functions.Cli.Abstractions`, the reference must have the same major version as the copy bundled with the CLI and a minor version no greater than the bundled minor version. Build and revision numbers are ignored. An incompatible reference produces a clear contract error instead of a later type-load failure.

The SDK adds `FuncCliWorkload` to regular workloads and RID pointers using the major and minor version of the Abstractions project. If the workload already declares that package type, the SDK keeps its version (including an omitted version) and preserves any other declared types. RID implementations still use `FuncCliWorkloadRidPackage` without a contract version.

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

Users install, update, uninstall, and list the pointer identity. The CLI records the selected physical implementation and RID as ownership details; `azfunc workload list --format json` exposes both logical and physical package IDs.

Use the repository's `PackAsWorkload` targets to generate `workload.json` and put the
entry assembly and private dependencies under `tools/any` or `tools/<rid>`. Test
the actual package and publish output. Unlike the build directory, neither layout
guarantees a `.deps.json` next to the entry assembly.

To build against a packed contract, use a `PackageReference` to
`Azure.Functions.Cli.Abstractions` with `PrivateAssets="all"` and
`ExcludeAssets="runtime"` instead of the project reference above. Use the
matching `eng/build/Workloads` targets and SDK tasks from this repository.
`System.CommandLine` is no longer a shared contract assembly or a transitive
dependency of Abstractions. If your implementation uses it privately, reference
it directly and include its runtime assets. Neither the command nor the start
contributor API requires that reference.

Add a sibling `Directory.Version.props` for the workload version:

```xml
<Project>
  <PropertyGroup>
    <VersionPrefix>1.0.0</VersionPrefix>
    <VersionSuffix>preview.1</VersionSuffix>
  </PropertyGroup>
</Project>
```

Add a `release_notes.md` for the upcoming release only:

```markdown
### Azure.Functions.Cli.Workloads.Node <version>

- <entry>
```

Replace `<version>` and `<entry>` when preparing the release. After publishing, reset the file to the blank template rather than keeping previous releases in it.

The SDK generates the manifest and packages the workload's publish output. The generated `entryPoint` and the assembly's `CliWorkload` attribute identify the workload to activate. Do not maintain a second copy of the stack declaration in C# or hand-author SDK-generated tags.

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

`Workload` is an abstract class in `Azure.Functions.Cli.Abstractions` (under `Azure.Functions.Cli.Workloads`). The CLI loader instantiates the type named in `workload.json`, then calls `Configure(builder)`. Command-only workloads use a public parameterless constructor. A stack workload opts in to its package's descriptor by declaring a public constructor that takes exactly one `StackDescriptor`. If that constructor exists, the loader always uses it and reports a missing stack declaration rather than passing `null`.

```csharp
// NodeWorkload.cs
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Projects;
using Microsoft.Extensions.DependencyInjection;

[assembly: CliWorkload<Azure.Functions.Cli.Workloads.Node.NodeWorkload>()]

namespace Azure.Functions.Cli.Workloads.Node;

/// <summary>
/// Entry-point for the Node.js workload. Registers the project stack
/// and any Node-specific services.
/// </summary>
public sealed class NodeWorkload(StackDescriptor descriptor) : Workload
{
    private readonly NodeProjectStack _stack = new(descriptor);

    public override void Configure(FunctionsCliBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton(_stack);
        builder.Services.AddSingleton<IProjectStack>(_stack);
        // builder.RegisterCommand<NodeTopLevelCommand>();
        // …any other services your providers depend on
    }
}

internal sealed class NodeProjectStack(StackDescriptor descriptor) : IProjectStack
{
    public StackDescriptor Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
    public IReadOnlyList<LanguageDescriptor> SupportedLanguages { get; } =
        [new("javascript", "JavaScript", "js"), new("typescript", "TypeScript", "ts")];

    public ValueTask<string?> GetInitTemplateAsync(ProjectInitContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        if (!SupportedLanguages.Contains(context.Language))
        {
            throw new ArgumentException("Unsupported language.", nameof(context));
        }

        return context.Operation switch
        {
            ProjectInitOperation.Adopt => new((string?)null),
            ProjectInitOperation.Create => new(context.Language.LanguageIdentifier == "javascript"
                ? "Azure.Functions.Cli.Node.Project.JavaScript" : "Azure.Functions.Cli.Node.Project.TypeScript"),
            _ => throw new ArgumentException("Unsupported init operation.", nameof(context)),
        };
    }
}
```

The loader passes the descriptor from this package version's registry entry directly to the entry-point constructor. Share the resulting stack with this workload's project factories and start option contributors. Lookups match CLI IDs case-insensitively, but an `IProjectStack` registration must preserve its package version's exact ID, runtime, display name, and description. A command-only package does not need to register a stack. Do not register an unkeyed `StackDescriptor` in the shared service collection: it cannot distinguish between installed owners.

For a packaged worker, the first argument to `FunctionsWorkerReference.FromWorkload` identifies the **worker to install or resolve**, not the CLI stack. For example, a stack that uses the Go worker calls `FromWorkload("go", stack.Descriptor.WorkerRuntime)` even if its CLI identifier is `comet`. The host receives the runtime from the descriptor.

Language descriptors are ordered. Give each a stable CLI ID, a display label, and explicit input aliases. `IsMatch` trims and matches the ID and aliases case-insensitively, not the label. For C#, declare `new("csharp", "C#", "c#")`; both `--language CSharp` and `--language c#` select the same descriptor. Commands emit `csharp`, not a lowercased display label. Shared languages are resolved within the selected stack.

## Step 3: Select init templates on IProjectStack

Override `IProjectStack.ReadProjectAttributesAsync` to read attributes from the existing project files in the supplied `IDirectory`.
Use `projectDirectory.GetFile(...)`, `projectDirectory.GetDirectory(...)`, or `projectDirectory.FileSystem` for filesystem operations. Do not reopen the same paths through the physical filesystem.
Don't infer values from CLI options, defaults, or the selected language, and don't modify the directory.
The CLI validates and snapshots them for constraints and bindings on every project template run, including
explicit templates and adoption. The default returns no attributes. Omit uncertain facts, including those not
yet established in an empty directory.
Throw `ProjectAttributeResolutionException` when the project's current state prevents detection (for example,
an unreadable or malformed project file); the CLI shows its message and stops. The CLI never persists attributes in `.func/config.json`; prefer
deriving facts from project files so manual project changes are reflected on the next run.

Implement `GetInitTemplateAsync` as shown above. `ProjectInitContext` contains the operation
(`Create` or `Adopt`), resolved language, target working directory (`IDirectory`), and optional project name.
Missing-language completion uses `Adopt`.
Selection must not modify the project. Return the exact `template.json` identity,
not a short name; the CLI resolves it among installed project templates for the language.

Creation requires an identity. Adoption may return null for configuration-only adoption,
or an operation-specific identity to add missing files. Adoption templates cannot overwrite
or delete existing files. Invalid identities, unavailable templates, and preflight conflicts
fail before configuration changes or template generation.

Project files, parameter definitions, aliases, and setup belong to templates and native
post-actions. There is no stack option registry, handwritten scaffolding fallback, or
post-creation stack callback. General init help lists only CLI-owned options.
An explicit init template option is deferred; when introduced, it must bypass stack selection.

The CLI owns `.func/config.json` persistence through `IProjectStackConfiguration`; workloads
do not write it. When adopting, the CLI resolves `FUNCTIONS_WORKER_RUNTIME` against the
stack's worker runtime before selection. This is a breaking workload contract change:
rebuild workloads against the new abstractions. PowerShell currently has no shipped
project template; creation fails with template-installation guidance until one is supplied.

## Step 4 (optional): Contribute New Commands

For workloads that aren't tied to a stack, such as a Durable Functions command, omit `StackIdentifier` and register top-level commands through `builder.RegisterCommand(...)`. Workload commands derive from `FuncCommand` (in `Azure.Functions.Cli.Commands`), which is parser-independent: you describe the command's name, description, options, arguments, and subcommands using lightweight descriptors, and read parsed values through a `FuncCommandInvocationContext` at execution time. The CLI tracks which workload each command came from for diagnostics and collision reporting.

```csharp
using Azure.Functions.Cli.Commands;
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

public sealed class DurableWorkload : Workload
{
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

This produces `azfunc durable get-instances`, `azfunc durable start-new`, and so on. Reading parsed values goes through the supplied `FuncCommandInvocationContext` using the **same descriptor instance** the command exposes through `Options` / `Arguments` — descriptors are looked up by reference identity, so don't construct a new descriptor every time you read a value.

> The host wraps your `FuncCommand` in an internal adapter that carries the owning `WorkloadInfo`, so `azfunc` can identify the source workload in collision warnings and diagnostics. Don't register raw `System.CommandLine.Command` services through `builder.Services` — the parser only consumes commands registered through `RegisterCommand`.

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

`context.Action` is a CLI-owned `PostAction` record with the engine's action
metadata: `ActionId`, `Args`, `Description`, `ManualInstructions`, and
`ContinueOnError`. The CLI supplies a `PostAction` using the action's
argument dictionary directly; key comparison follows that dictionary's comparer.
`context.Outputs` is a `PostActionOutputs` containing `OutputDirectory`,
`PrimaryOutputs`, and `FileChanges`; output collections are independent,
immutable snapshots. `OutputDirectory` is an `IDirectory` and each primary
output is an `IFile` from the same `IFileSystem`; use those entries (and their
`FileSystem`) for file access rather than raw paths. Each `TemplateFileChange`
carries the template's `SourceRelativePath`, generated `TargetRelativePath`,
and `Kind`. File-change target paths are relative to `OutputDirectory` and use
`/` directory separators on all platforms. File changes describe effects evaluated by the engine, not a
filesystem audit.
Workloads need only the `Abstractions` reference: no `Microsoft.TemplateEngine`
types, engine settings, or engine service providers cross the boundary.

`PostActionContext` inherits `TemplateContext`, which provides `Configuration`,
`Reporter`, and `TryGetHostParamDefault(name, out value)`. Read environment
configuration with `context.Configuration["MySetting"]` or
`context.Configuration.GetSection("MySection")["Child"]`. Configuration is a
per-action snapshot of the engine environment, including its overrides; keys
are case-insensitive and `MySection__Child` maps to `MySection:Child`. If keys
normalize to the same name, the last enumerated value wins. Changing this
configuration does not modify the engine environment or another action's snapshot.
It is not the generated project's configuration.

Host defaults are separate: use
`context.TryGetHostParamDefault("WorkingDirectory", out string? directory)` or
`context.TryGetHostParamDefault("func:stack", out string? stack)`. The bool result
distinguishes an unavailable parameter from a supplied null value. Lookups
delegate to the current host; do not retain the context beyond post-action execution.

When constructing `PostActionContext` in tests, pass a `PostAction` (for example,
`new PostAction(actionId, arguments)`), a `PostActionOutputs`, and the required
`IConfiguration`, followed by the optional reporter. The old flat
properties and constructors have been removed; use `context.Action.Args`
instead of `context.Arguments`, and `context.Outputs.OutputDirectory` instead of
`context.OutputBasePath`. Use an in-memory `IFileSystem` to build the output
directory and primary output files in tests.
A directly constructed context returns false for host-default lookups; derive
a test context and override `TryGetHostParamDefault` when needed. Reporter
defaults to a no-op sink. The CLI and SDK share configuration abstractions and
change-token contracts with workloads; do not ship private copies of them.

`context.Outputs.FileChanges` is an `ITemplateFileChangeList`.
`context.Outputs.FileChanges.MatchSourcePattern(pattern)` applies template
glob semantics to source-relative paths and returns the matching
`TemplateFileChange` items. Use `context.Outputs.OutputDirectory.GetFile(item.TargetRelativePath)`
to resolve its generated file. In tests, substitute `ITemplateFileChangeList` to control matches.

`context.GetConfiguredFiles("files")` resolves the named argument's source
patterns to generated `IFile` entries under `OutputDirectory`. It supports
semicolon-delimited strings or JSON arrays and accepts an optional
`Func<IFile, bool>` predicate.
`context.TryGetConfiguredFiles("files", out var files)` returns false when the
argument is absent or blank. It returns true with an empty list when no files
match or source matching is unavailable.

For the standard restore action, derive from `RestorePostAction`. It supplies
the action ID, selects configured `files`, and attempts each unique target.
Configured patterns that match no files fail without falling back. When `files`
is absent or blank, `TryFindTargets` defaults to primary outputs; override it to
choose different targets or report a discovery failure. Implement `CanProcess`
for the supported template tags and `RestoreAsync(context, IFile target, cancellationToken)` for one target; return false
for expected restore failures.

For the standard add-reference action (`B17581D1-C5C9-4489-8F0A-004BE667B814`),
derive from `AddReferencePostAction<TReference>`, where `TReference` is the
workload's `PostActionReference` subtype. It validates the required `reference` and
`referenceType` arguments and the optional `version`, then selects targets from
`targetFiles`. If that argument is absent or blank, it calls the virtual
`TryFindTargets`, which finds nothing by default. If configured patterns match
no generated files, processing fails rather than discovering a different
target. Duplicate targets (by full path) are processed once. Targets are processed in
order, stopping at the first failure. In the workload processor's constructor,
declare supported reference types and their methods:

```csharp
RegisterReferenceHandlers(
    ("package", AddPackageReferenceAsync),
    ("project", AddProjectReferenceAsync));
```

Each method takes `(PostActionContext context, IFile target,
TReference reference, CancellationToken cancellationToken)` and returns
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
host-run reporting. The CLI writes post-action status as a hint and log lines
at Info, Warning, or Error severity; Info lines are written as plain text. When
a processor returns `false`, the dispatcher still displays the template's
manual instructions.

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
semicolon-delimited string or a JSON array. When `files` is absent or blank, it
restores primary outputs; no primary outputs is a success. Configured patterns
that match no files fail.

The Node workload registers the same action for `node` templates tagged with
`JavaScript` or `TypeScript` (case-insensitive). It runs `npm install` in the
directory containing each matched `package.json`. When `files` is absent
or blank, it selects `package.json` primary outputs; no such output is a failure.
Targets not named `package.json`, process-start failures, and non-zero exits are
reported as restore failures so the template's manual instructions can be displayed.

The Python workload supports this action for uv-managed `pyproject.toml`
targets in Python templates. Set `files` to the generated `pyproject.toml`
and provide manual `uv sync` instructions. It runs `uv sync` in the target
directory, honoring uv configuration and `UV_PROJECT_ENVIRONMENT`. Missing uv
and failed syncs report failure. Restore of `requirements.txt` is not
implemented by this post-action.

The Python project template gives an explicit `--package-manager uv` or
`--package-manager pip` choice precedence. It preserves the package manager
detected for an existing uv- or pip-managed project, and uses uv for a fresh
project with no existing or explicit choice. `--python-version` controls the
generated pin (3.14 by default; use 3.15 on Windows ARM64).
These options and defaults belong entirely to the template, without an
initializer or a shared template-defaults API.

The .NET workload also registers the add-reference action (`B17581D1-C5C9-4489-8F0A-004BE667B814`)
for the same templates, running `dotnet add <target> package <id> [--version <v>]`
or `dotnet add <target> reference <project>`. When `targetFiles` is absent or
blank, it follows `dotnet new`: it uses the single project file in the
nearest directory at or above the output directory, filtered by the literal
`projectFileExtensions` (compared ordinally). Project-file discovery uses the
platform's file-name casing rules. Multiple projects in that
directory are an error.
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

`azfunc new app` and `azfunc new` dispatch post actions after successful template
creation; registering a processor makes it available to both commands. Dry runs
never evaluate predicates or execute processors.

Both commands take `--allow-scripts yes|no|prompt` for 'Run script' post actions:
`yes` runs them without asking, `no` skips them, and `prompt` asks before each
script. Without the option, the CLI prompts on interactive consoles and skips
otherwise; `azfunc new` also skips with `--non-interactive` or `--format json`. A
skipped script shows its manual instructions and command, keeps the created files,
and fails neither command. The CLI applies this policy whichever processor handles
the action; it is consent, not a sandbox, so an allowed script runs with the
user's permissions.

## Reading Workload-Specific Options

For `azfunc new app`, put workload-specific parameters and aliases in template metadata. The CLI
binds them to the selected template; the stack selector never receives a `ParseResult`.

For `azfunc run` and its `start` alias, register at most one contributor per stack ID,
using the same stack instance as your project factory. For the example above, add
`builder.Services.AddSingleton<IStartHostOptionContributor, NodeStartOptions>()`
in `NodeWorkload.Configure`.

```csharp
using Azure.Functions.Cli.Commands;
using Azure.Functions.Cli.Projects;

namespace Azure.Functions.Cli.Workloads.Node;

internal sealed class NodeStartOptions(NodeProjectStack stack) : IStartHostOptionContributor
{
    private static readonly FuncCommandOption<bool> _noSync = new("--no-sync", null, "Skip dependency synchronization.");

    public IProjectStack Stack { get; } = stack ?? throw new ArgumentNullException(nameof(stack));
    public IReadOnlyList<FuncCommandOption> Options { get; } = [_noSync];

    public StartHostConfiguration Configure(IFuncCommandOptionValues options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.GetValue(_noSync))
        {
            return StartHostConfiguration.Empty;
        }

        var configuration = new StartHostConfiguration();
        configuration.Items.Add("node:sync-mode", "disabled");
        return configuration;
    }
}
```

**Migrating a contributor:** Replace `GetStartOptions(StartOptionRegistry)` with
`Options`, replace `Configure(ParseResult)` with `Configure(IFuncCommandOptionValues)`,
and rebuild. Declare a `FuncCommandOption<T>` once and pass that exact instance
to `GetValue`, even for shared options. A new descriptor with the same name is
not a valid key. The reader is valid only during `Configure`; it cannot read
positional arguments or undeclared options. Descriptors support one short name,
not custom parsers, validators, or completions.

Declare `run` options without an explicit default, even when only one stack
uses the option. Apply stack-specific defaults in `Configure`. For example,
declare `new FuncCommandOption<int?>("--limit", "-l", "Limit")` and use
`options.GetValue(_limit) ?? 12` to preserve an explicit `--limit 0`.
Options on a workload's own `FuncCommand` can still declare defaults.

Stacks can share a name when the type and short name agree. Conflicts are errors
regardless of registration order. Contributors cannot use inherited global option
names or aliases such as `--verbose`, `--help`, or `-h`, even with the same type.

To reuse a built-in `run` option, declare its primary name and type without a
new alias. For example, `new FuncCommandOption<int?>("--port", null, "Port")`
reads `null` when omitted, before the CLI applies settings. A contributor reading
`--functions` as `string[]?` receives `null` when the option is omitted and an
empty array when `--functions` is supplied without any names.

Built-in and shared options appear once in general help. Other options appear in declaration order
under `Stack.Descriptor.DisplayName`, with stack headings sorted in ordinal,
case-insensitive alphabetical order.

The CLI calls `Configure` before resolving the project. It copies only the matching
stack's `StartHostConfiguration.Items` to `FunctionsProjectHostRunContext.Items`
for `PrepareForHostRunAsync`; it does not add them to the host or worker environment.

For `ArgumentException` or `InvalidOperationException` from `Configure`, the CLI
writes the stack ID and error message to stderr, adding the full exception there only with `--verbose`.
For `GracefulException`, it uses only the verbose detail supplied by the workload.

Project factories receive `ProjectCreationContext.WorkingDirectory` as an `IDirectory`; return that entry from `FunctionsProject.WorkingDirectory`. If preparation changes `FunctionsProjectHostRunContext.StartupDirectory` (for example, to a build output directory), resolve that entry through the project's filesystem. Workloads that used `WorkingDirectory.Info` or `DirectoryInfo` in these contracts must update their implementations and rebuild.

Use `Items.Add<IMyOptions>(value)` and `Items.Get<IMyOptions>()` when both sides share the same contract type. Otherwise, agree on a case-sensitive string key and a value both sides can read, for example `Items.Add("my-stack:sync-mode", "local")` and `Items.Get<string>("my-stack:sync-mode")`. Type keys and string keys are distinct. Adding a duplicate key throws rather than replacing the original value. Keep payloads free of `System.CommandLine` types.

Preparation must honor `context.Offline`: use local resources for workload-managed preparation or fail with actionable guidance. User-controlled build scripts and plugins are not sandboxed. `context.SkipBuild` independently skips optional builds, not dependency installation, so workload-specific options that skip synchronization should be handled separately.

`context.Worker` is the worker the CLI selected for this run, including any runtime override from the project's `FunctionsWorkerReference`. Use it to inspect the worker's ID, version, and `WorkerConfigPath`. The CLI sets `FUNCTIONS_WORKER_RUNTIME` in `context.EnvironmentVariables` from `context.Worker.WorkerRuntime` and points the host at that runtime's worker directory, so don't change it during preparation.

## Testing

The contract is plain DI, so tests don't need the host:

```csharp
[Fact]
public void Configure_RegistersStack()
{
    var services = new ServiceCollection();
    var builder = Substitute.For<FunctionsCliBuilder>();
    builder.Services.Returns(services);
    var descriptor = new StackDescriptor("node", "node", "Node.js");

    new NodeWorkload(descriptor).Configure(builder);

    using var sp = services.BuildServiceProvider();
    var stack = Assert.Single(sp.GetServices<IProjectStack>());
    Assert.IsType<NodeProjectStack>(stack);
    Assert.Same(descriptor, stack.Descriptor);
}
```

Use NSubstitute to verify `AddTemplateComponent<T>()` or instance registrations
without starting the host. Test processors directly with a `PostActionContext`
and substitute their I/O dependencies. The CLI's integration tests cover
predicate selection, overlap rejection, core precedence, and isolated assembly loading.

Test template selection directly with a `ProjectInitContext`, including creation identities,
null adoption, unsupported languages/operations, and cancellation. No project generation is needed.

## Debugging

Workloads load into the CLI process via `LoadFromAssemblyPath`, so the
debugger steps into them as long as the workload's PDB sits next to its DLL
in the install directory.

The `DeployForDebug` MSBuild target (in `eng/build/WorkloadDebug.targets`,
imported by every project) handles the build + copy. It's safe to invoke on
any project; it skips projects that do not set `PackAsWorkload=true`.

```bash
dotnet build src/Workloads/Stacks/Node/Workloads.Node.csproj -t:DeployForDebug \
    -p:FuncCliWorkloadsHome=$PWD/.debug-workloads
```

The home is resolved as `$(FuncCliWorkloadsHome)` property, then
`FUNC_CLI_WORKLOADS_HOME` env var, then `$(RepoRoot).debug-workloads`.
For a multi-RID workload such as the Functions host, pass `-r <rid>` (for
example, `-r win-x64`). Only the selected implementation is installed, not
the outer pointer package.

### Two modes

By default `DeployForDebug` is **deploy-only**: it errors if no install of
`<id>@<version>` exists at the resolved home. This is intentional. The
install state of the home is part of what you're debugging (e.g. "what does
`azfunc run` do when only the stack is installed and the worker is missing?"),
so the target won't silently mutate it.

Pass `-p:FuncCliEnsureWorkloadInstalled=true` to opt into a one-time pack +
`azfunc workload install` when the install is missing. Subsequent runs
detect the install and skip straight to the copy.

Publisher verification also applies to that install step. For unsigned local
builds, explicitly preinstall the package with
`azfunc workload install <path-to-nupkg> --allow-untrusted` in the same
`FUNC_CLI_WORKLOADS_HOME` first. The debug target does not bypass publisher trust.

If the installed `workload.json` is missing or differs from the build, both
modes stop without changing the installation. After changing a stack ID,
worker runtime, title or description, use a new package version or point
`FuncCliWorkloadsHome` at a fresh debug home.

### VS Code launch configs

Two profiles wrap the two modes:

- **Run azfunc (debug workload)** uses `-t:DeployForDebug` only. Expects
  you to have set up the home you want to test against.
- **Run azfunc (debug workload, auto-install)** adds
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
runs (`azfunc run`) you also need a host and the matching language worker
installed, since workload installs are not transitive today. Three recipes:

- **Rebuild preinstalled workloads**: `eng/scripts/debug-workloads.ps1`
  drives `DeployForDebug` for workloads in the repo, using
  `.debug-workloads/` so VS Code F5 finds them. For unsigned local builds,
  first pack and explicitly install every workload you intend to deploy with
  `azfunc workload install <path-to-nupkg> --allow-untrusted`, using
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
  ./out/bin/Func/debug/azfunc workload install /tmp/funcpkgs/Azure.Functions.Cli.Workloads.Host.*.nupkg --allow-untrusted
  ./out/bin/Func/debug/azfunc workload install /tmp/funcpkgs/Azure.Functions.Cli.Workloads.Workers.Node.*.nupkg --allow-untrusted
  ```
- **All workloads via a local feed**: see the `build-workloads` skill in
  `.github/skills/build-workloads/`. Use this when what you're testing is
  `azfunc workload install` itself (feed resolution, manifest behaviour, etc.).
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
- [ ] Generated `workload.json` in the package, and stack metadata declared in the project if it provides a stack
- [ ] Subclass of `Workload` with a `CliWorkload` assembly attribute, a `Configure` implementation, and either a public parameterless constructor or a public `StackDescriptor` constructor for stack workloads
- [ ] `Configure(FunctionsCliBuilder)` null-checks `builder` and registers an `IProjectStack` and/or top-level commands via `builder.RegisterCommand(...)`
- [ ] `IProjectStack.GetInitTemplateAsync` selects an exact project template identity for creation and an optional identity for adoption, without mutating files
- [ ] Test project `test/Workloads/<kind>/<Name>.Tests/Workloads.<Name>.Tests.csproj`, assembly name `Azure.Functions.Cli.Workloads.<Name>.Tests` (matches the workload's `InternalsVisibleTo`)
- [ ] Both projects added to `Azure.Functions.Cli.slnx` under solution folders that mirror their source and test paths
- [ ] `eng/ci/workloads/<name>/{public,official}-build.yml` extending `eng/ci/templates/jobs/build-workload.yml` with `WorkloadProjectName: <Name>`
- [ ] `dotnet build` and `dotnet test` pass
