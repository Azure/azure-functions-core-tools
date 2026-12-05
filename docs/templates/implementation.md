# Implementing the Template Engine

**Status:** Template-driven project initialization in `func init`; not release-qualified

This document describes the existing CLI v5 infrastructure, what remains to be implemented, and how to validate the first `func init` and `func new` integration. The [architecture](architecture.md) describes the proposed behavior and safety boundaries.

## What exists today

The current CLI includes:

- `TemplaterFactory`, `TemplateEngineContext`, `FuncTemplateEngineHost`, and `Templater`: a command-scoped engine environment, a persistent CLI template hive, installed-template discovery through `TemplatePackageManager.GetTemplatesAsync`, filtered project-template discovery, and native dry-run validation and instantiation through `FuncTemplateInfo.InstantiateAsync`, which delegates to `TemplateCreator`. `Templater` does not require a single project template; several can coexist. The factory gets engine components from `IFuncTemplateComponentProvider.Get()`, which combines built-in components, `ICoreTemplateComponent` registrations, and supported bridges for workload `ITemplateComponent` contracts; no separate engine-session abstraction is used.
- `FuncTemplateInfo` and `TemplateResolutionResult`: discovery returns wrappers that forward `ITemplateInfo` metadata, retain the original engine template as `Template`, and expose parsed `func.host.json` metadata through `HostData`. Filtered project-template discovery also retains each candidate's native `ITemplateMatchInfo` in `TemplateResolutionResult.Matches`, keyed by the candidate; the caller still selects among all candidates.
- `IProjectStack.GetInitTemplateAsync`: a required selection-only contract taking `ProjectInitContext` (Create/Adopt, resolved language, directory, optional name) and returning an exact `template.json` identity. Adoption includes missing-language completion and may return null; creation requires a nonempty identity. All six stacks implement it. There are no initializer registrations, handwritten scaffolding, stack option registry, or configuration callbacks.
- `func init` resolves the selected identity among language-compatible project templates with ordinal matching, never short-name fallback. `TemplateLanguage.ToTemplateTag` maps the canonical ID (for example `csharp` to `C#`); CLI config retains the canonical ID. Template metadata owns aliases, parameter types, and defaults; unknown arguments and repeated native assignments fail before mutation. Missing content fails with installation guidance. Explicit init `--template` selection is deferred and must eventually bypass the stack selector.
- `src/Func/Commands/Init/`: `InitWorkflow` resolves installed stack/language and existing project state. `TemplatedInitHandler` selects once, binds arguments, dry-runs, prepares the destination for creation only, persists CLI config, generates, dispatches native post-actions, checks cancellation, then reports success. Null adoption selections only persist/complete configuration and reject unused template arguments without creating an engine. Adoption templates must have create-only file effects and execute without force. Forced creation uses native selective overwrite, never directory clearing; native post-actions are not sandboxed. Configuration writes use `IProjectStackConfiguration` and happen before generation. Force updates only stack identity and language in readable `.func/config.json`, preserving all other settings, then writes through a staged file move. An unreadable config is replaced if possible, with a warning naming the read failure and confirming replacement. Other `.func` files are left alone. Later failures can leave config and partial template content; adoption diagnostics recommend manual review. Failed/unsupported post-actions exit 1 with diagnostics/manual instructions; unexpected exceptions and cancellation propagate. No setup callback follows the actions. Staged generation and rollback remain follow-up work.
- `TemplateCommand` and `TemplateArgumentBinder`: template commands disable treating unmatched tokens as errors; the binder receives the leftover tokens, binds recognized template options, and rejects the rest. Diagnostics come from System.CommandLine parse results, including invalid Boolean values such as `--no-http=garbage`. Preflight reports invalid template values with their option names and available choices. `PathArgument` never consumes a `-`-prefixed token, so other commands still report such tokens as unrecognized. The grammar is `func init <path> [template options]`; a path following template options is rejected.
- `NewCommand` retains the current public argument surface. Its migration handler reports scaffolding and template listing unavailable and returns exit code 1 before modifying the target. The first-run coordinator skips `func new`, so the unavailable-command handler returns its error without running setup.
- `FirstRunCoordinator`: for eligible commands, setup can complete before the handler and ask the user to rerun. `func new` skips first-run setup.
- Workload template roots: a workload can declare an optional `templateRoot` in `workload.json`. The workload store persists it and hydrates the package root, the loader resolves it for active runtime workloads, and `WorkloadTemplatePackageProviderFactory` exposes the roots to the engine as read-only template packages. The .NET, Go, Node.js, and Python workloads package their project, HTTP trigger, and Timer trigger templates under `content/templates` and declare that directory as `templateRoot`. The .NET workload includes C# and F# project and trigger templates. Both .NET HTTP trigger templates declare an `AuthorizationLevel` parameter (`Anonymous`, `Function`, or `Admin`; default `Function`) with `--auth-level` and `-a` host aliases. Installs that predate `templateRoot` persistence need a reinstall.
- Test-only local template installation in isolated hives.
- Real-engine discovery tests cover persistent cache reuse, source addition/removal, missing roots, active-version replacement, same-version timestamp refresh, native duplicate precedence, and aggregation with a managed provider. The cache persists across commands; the workload source list is cached for each engine instance.

The discovery foundation, post-action dispatcher, and native `func-stack` constraints are integrated with `func init` only.
`func new` filtering, selected-content integrity checks, and private rendering remain out of scope.
The previous session, catalog projection, and custom constraint helpers are not part of the current foundation.
No separate constraint catalog, resolver, or evaluator is introduced.

### Constraints and project facts

`AddTemplating` registers `FuncStackConstraintFactory` through `AddTemplateComponent`. Its constraint compares the
case-insensitive stack ID and attribute names, with exact attribute values, using the existing engine host.
`Templater.EvaluateConstraintsAsync` calls `TemplateConstraintManager`; the CLI does not read template JSON itself.
Results remain native `Allowed`, `Restricted`, or `NotEvaluated`.
`TemplatedInitHandler` permits only `Allowed`, before preflight, configuration writes, or template overwrites.
After the dry run, it checks each planned output path as written against the project folder (`.` and `..`, either
separator) and rejects any path under `.func/` (any case) or outside the folder, with or without `--force`, before
destination preparation, so before any template or configuration write. The check does not follow links or junctions
or resolve Windows short names such as `FUNC~1`. Limiting where templates can write, for `func init` and `func new`
together, is a follow-up.
A `NotEvaluated` result without its own guidance, such as an unknown constraint type, and `func-stack` argument
errors carry author guidance; unavailable facts carry init guidance. A valid `Restricted` result without guidance,
such as an OS mismatch, shows only its restriction reason. Native loading drops a constraint without `type`,
so it is never evaluated. There is no legacy
fallback after a project template has been selected, and `--force` does not bypass constraints.

The declaration, exact rules, and user-facing result descriptions are in
[Stack constraints and attributes](architecture.md#stack-constraints-and-attributes).
In particular, `programmingModel`/`model2` are valid names and names differing only in case cannot coexist.
`2model`, `programming model`, `programming-model`, and `a:b` are invalid. String values `v4`, `3.11`, and `node-20`
are valid; an empty value, `v 4`, and numeric `4` are invalid. A requirement of `v4` restricts `V4`, showing both.

`IProjectStack.GetProjectAttributesAsync` detects current facts from the target working directory, which may not
exist yet. The default is empty. `TemplatedInitHandler` invokes it for every template run, including explicit
templates and adoption, validates the result, and captures an immutable snapshot before constraints or destination
changes. Configuration-only adoption skips detection. Each future project template action must likewise refresh
attributes; package install/update/uninstall actions have no project context.

`IProjectStackConfiguration` reads and writes stack identity and language, not attributes.
`TemplateEngineProjectContext` snapshots facts; `FuncTemplateEngineHost` adds `func:stack:attribute:<name>` to its
host defaults, whose `func:` names match ignoring case, and templates read them through native `host:` binding.

The Node detector rereads `package.json` on each call and derives `programmingModel` from clear major 3/4
`@azure/functions` declarations. Uncertain or conflicting declarations produce no attribute, rather than a guessed
default. Workload additions require only conservative detection and template declarations; the CLI never interprets
stack IDs or attribute meanings. `--model` is not added.

The Python HTTP trigger template declares `--auth-level` and `-a` host aliases for its `AuthorizationLevel` parameter; these require command integration before they can be used in `func new`.

The Node.js workload also includes `blobtrigger`, `eventgridblobtrigger`, `queuetrigger`, `eventgridtrigger`, `eventhubtrigger`, `servicebusqueuetrigger`, `servicebustopictrigger`, and `cosmosdbtrigger` item templates for both JavaScript and TypeScript. These use the Node.js v4 programming model and extension bundle v4. Projects created with `NoBundle` need the corresponding binding extensions installed separately. Connection settings and binding resource names are template parameters with long aliases declared in `func.host.json`; Blob and Queue Storage default to `AzureWebJobsStorage`. The Event Grid blob template sets the Blob trigger's source to `EventGrid`; it is distinct from the Event Grid trigger. Cosmos DB uses the extension v4 container and connection options. These templates are covered by engine generation tests and an explicit npm-backed TypeScript build test; `func new` integration and actual Functions Host discovery remain unqualified.

The Go workload also packages Blob Storage (polling and Event Grid source), Queue Storage, Event Grid, Event Hubs, Service Bus queue/topic, and Cosmos DB item templates. Binding settings use long aliases such as `--connection`, `--path`, `--queue-name`, and `--container-name`. Like the worker samples, the blob templates receive a `*blob.Client` and import the Azure SDK blob package and the worker's blob trigger module; these modules are not in the project's `go.mod` until `func start` runs `go mod tidy` before building. These templates are covered by real-engine generation tests; `func new` integration remains unqualified.

Microsoft.TemplateEngine accepts an explicitly empty choice value even when it is not a declared choice. For the .NET HTTP trigger template this produces an incomplete `AuthorizationLevel` member, so command integration must reject empty explicit choices before invocation.

### Existing initialization limitations

The template path validates with a dry run before force confirmation, generation, or configuration writes, and refuses planned overwrites unless creation uses `--force`. Forced initialization replaces template-written files and updates stack identity/language in CLI configuration; other readable settings, such as `profiles` and `defaultProfile`, survive. It leaves non-template files, lock files, `.venv`, `node_modules`, and `.git` untouched, including when generation fails. A template can still replace a lock or project file that it explicitly writes. The force warning discloses unreadable-config replacement and possible partial template replacement on failure. The engine error names the failed file, and the recovery hint says to close programs using it, fix the reported problem, and rerun `func init --force` with the original path and options. Private rendering and rollback remain separate work. Post-actions can have their own file effects.

Useful source entry points include `src/Func/Templates/Engine/`, `src/Func/Commands/Init/`, `src/Func/Commands/Templating/`, `src/Func/Commands/NewCommand.cs`, `src/Abstractions/Projects/`, and `src/Workloads/Stacks/`. Recheck the exact implementation branch before treating any type as available: the legacy cleanup and ongoing feature work may have changed the baseline.

## Next implementation steps

`func init` provides one template-driven project initialization route. Remaining work should stay separate from this narrow integration.

The initial command slice includes .NET 10 isolated C# and F# project templates, with HTTP and Timer trigger templates for both languages. F# items declare `.fsproj` extension-package references; their source files must be included in the project before `Program.fs` because source-order updates are not yet handled by post-actions. Item constraint filtering waits for `func new` integration. `func templates install` and `func templates uninstall` are now available. Additional Stack content, advanced post-actions and remote search remain separate increments.

1. **Qualify the init path.** Exercise actual supported Stack templates and verify parameters, generated project resolution, force behavior, and cancellation on supported platforms. Real-folder CLI tests verify template-file replacement and preservation of non-template files and `.git` file or directory contents, including a locked-output generation failure. Actual Git worktree and submodule flows still need cross-platform qualification. CLI tests run the real .NET Stack with the shipped C# and F# `func-dotnet` templates; the remaining routing tests use local fixture templates.

2. **Connect production content.** The .NET, Go, Node.js, and Python workloads already package their templates and emit `templateRoot`; other Stack workloads follow the same pattern. These core templates are versioned and serviced with the workload, so changing one requires a new workload version. The existing store, loader, and provider expose them to the engine without a separate managed-package installation. Verify the actual packaged install/update/uninstall path and advance timestamps on same-version reinstalls. Keep the missing-root diagnostic as explicit follow-up. Discovery must not install packages or force a cache rebuild on every command.

3. **Implement `func new` separately.** Preserve its existing public command surface, resolve the initialized project context, and check for collisions before writing the generated files. Keep the Quickstart route separate.

4. **Check that generated files can be written safely.** The current init route relies on dry-run effects before generation and native selective overwrite for `--force`, without rollback. Before release, review and test staged generation and rollback on each supported platform.

5. **Qualify the release surface.** Run command regressions, actual Functions Host discovery, installed-platform tests, and the approved supported-Stack inventory before enabling public paths.

Steps 3 and 4 form one safe command increment: no integrated route may change a destination until it can check paths and prevent unintended overwrites.

This order is a delivery plan, not a mandate for a large framework or a complete catalog before the first engine proof.

## Stack template selection

The six stacks select the identities below for creation and return null for adoption.
Template metadata, not stack code, determines parameters, defaults, generated files,
and native post-actions.

| Stack | Exact project template identities |
| --- | --- |
| .NET | `Azure.Functions.Cli.DotNet.Project.CSharp`, `Azure.Functions.Cli.DotNet.Project.FSharp` |
| Node.js | `Azure.Functions.Cli.Node.Project.JavaScript`, `Azure.Functions.Cli.Node.Project.TypeScript` |
| Python | `Azure.Functions.Cli.Python.Project.Python` |
| Go | `Azure.Functions.Cli.Go.Project` |
| Java | `Azure.Functions.Cli.Java.Project` |
| PowerShell | `Azure.Functions.Cli.PowerShell.Project` (expected identity; shipped content is still a placeholder) |

Stack/language aliases, interactive language selection, and single-language configuration omission remain CLI-owned. Legacy-only options are not retained unless the selected template authors them. PowerShell creation fails with installation guidance until compatible content is installed; no missing templates are ported here. The archived [Stack inventory](archive/func-init-execution/stack-inventory.md) is historical evidence, not the current contract.

Keep the distinction between the language Stack and the Azure Functions Runtime. Do not interpret a worker alias or a public `--runtime-version` option as a new architecture term.

## Dependencies and open decisions

| Area | Needed before |
| --- | --- |
| Command-facing API, group/variant and alias behavior | Freezing signatures and public selection behavior |
| Microsoft.TemplateEngine parameter and selected-content APIs | Claiming supported evaluation and exact invocation |
| Representative real project and item content | Completing the first useful end-to-end proof |
| Approved workload content and `templateRoot` packaging | Making templates available through installed workloads |
| Supported Stack scope, platform policy, and force behavior | Public activation and release acceptance |

Engine work with isolated representative content does not need to wait for the entire production catalog. A public template-backed journey does need approved content and production packaging.

## Tests and acceptance

These are acceptance criteria for release qualification, not a claim that the complete end-to-end journey has completed.

### First working journey

Use a real project template and a parameterized HTTP-function template for one supported Stack:

1. Stage both under a workload `templateRoot` and expose it through the workload provider using an isolated CLI hive. This fixture is not proof of production packaging.
2. Run `func init` and verify the resulting project with the normal project resolver.
3. Run `func new` against that project, passing a required parameter.
4. Verify the generated function uses the supplied parameter.
5. Start the approved Functions Host and verify actual function discovery and invocation.

A `host.json` file, successful listing, or basic text-file fixture alone does not establish this proof. One representative Stack does not establish GA coverage.

### Focused correctness cases

- **Discovery and selection:** missing content, native duplicate-identity precedence, and ambiguous aliases.
  Project constraints, unknown constraint types, malformed `func-stack` arguments, unavailable facts, and force
  rejection are covered now; item filtering
  and richer variant selection remain follow-ups. Never substitute another template after an exact selection.
- **Parameters:** candidate-specific options before final selection; conditional required/disabled/default values; explicit empty and repeated values; interactive and noninteractive errors.
- **Content integrity:** unsupported engine features fail before destination effects; missing or unreadable selected content fails without substituting another template.
- **`func init`:** template-owned parameters, exact identity selection, nullable adoption/repair, additive adoption templates, safe occupied non-project directories, complete-project refusal, force confirmation, `.git` protection, and required configuration failures.
- **`func new`:** project resolution, existing command grammar, template listing versus invocation, item collisions, guarded modifications, and no unrelated initialization configuration writes. Verify that invoking `func new` outside an initialized Functions project fails with actionable guidance to run `func init`, without initializing a project or modifying the destination.
- **Write generated files:** path/ancestor/case checks, guarded no-replace or replacement on supported operating systems, cancellation, cleanup, and truthful partial-effect reporting.
- **Packaging and cache:** real-engine isolated-hive tests cover added/removed roots, missing directories, active-version replacement, and strictly newer timestamps. Still qualify the actual workload package/install path, multi-owner retention, and supported OS/RIDs. Cache refresh is lazy on discovery, not an eager installer action.

## Qualification and limitations

Static source and tests do not prove the published engine works end to end. Runtime qualification is still required for Microsoft.TemplateEngine parameter and mount behavior, actual Host discovery, filesystem operations across supported OS/RIDs, workload packaging, and supported Stack coverage.

Workloads must rebuild against the new `IProjectStack` contract. Template lifecycle commands use the engine's managed provider in the same hive; known-package-ID installation does not require the remote search index. Producer pipeline expansion, multi-project Quickstart UX, general template actions, and physical engine extraction are not included in this migration.

Earlier investigations are preserved in the [archive](archive/). They do not replace current source, accepted API decisions, or executed qualification evidence.
