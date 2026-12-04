# Implementing the Template Engine

**Status:** Template-driven project initialization in `func init` and item creation in `func new`; not release-qualified

This document describes the existing CLI v5 infrastructure, what remains to be implemented, and how to validate the first `func init` and `func new` integration. The [architecture](architecture.md) describes the proposed behavior and safety boundaries.

## What exists today

The current CLI includes:

- `TemplaterFactory`, `TemplateEngineContext`, `FuncTemplateEngineHost`, and `Templater`: a command-scoped engine
  environment, a persistent CLI template hive, installed-template discovery through
  `TemplatePackageManager.GetTemplatesAsync`, filtered project- and item-template discovery, and native dry-run
  validation and instantiation through `FuncTemplateInfo.InstantiateAsync`, which delegates to `TemplateCreator`.
  Filtered discovery retains native match details. `Templater` does not require a single project template; several can
  coexist. The factory gets engine components from `IFuncTemplateComponentProvider.Get()`, which combines built-in
  components, `ICoreTemplateComponent` registrations, and supported bridges for workload `ITemplateComponent` contracts;
  no separate engine-session abstraction is used.
- `FuncTemplateInfo` and `TemplateResolutionResult`: discovery returns wrappers that forward `ITemplateInfo` metadata, retain the original engine template as `Template`, and expose parsed `func.host.json` metadata through `HostData`. Filtered project-template discovery also retains each candidate's native `ITemplateMatchInfo` in `TemplateResolutionResult.Matches`, keyed by the candidate; the caller still selects among all candidates.
- `IProjectInitializer` and Stack metadata: six existing project initializers and their Stack-specific options. `InitializeAsync` remains the legacy Stack scaffolding path for initializers that support it; the .NET initializer requires a project template and rejects legacy scaffolding. `ConfigureProjectAsync` is the Stack-owned, non-scaffolding setup hook for template-created projects; it defaults to no operation and the .NET initializer does not override it.
- `func init` uses a template when project candidates are found for the resolved language and exactly one has the `func-{stack}` short name. `TemplateLanguage.ToTemplateTag` maps the stack's canonical language ID to the template language tag (for example `csharp` to `C#`); `.func/config.json` keeps the canonical ID. Public parsing is route-neutral for Stack-contributed options: they are shown in help, but their typed validation does not run before routing. The template route binds every alias the selected template authors in `func.host.json` according to its native parameter definitions, including spellings a Stack also registers with a different type or arity, ignores stale host symbols, and leaves omitted values to Template Engine defaults. Stack-only aliases the template does not author are rejected, and a native parameter assigned more than once is rejected. With no candidates, template-only stacks fail before changing the destination; other stacks parse the same tokens against their typed options for legacy scaffolding. When candidates exist without a unique default, it fails.
- `src/Func/Commands/Init/`: `InitCommand` (a `TemplateCommand`) parses the request and calls `InitWorkflow.ResolveAsync`, which validates the stack and language against the installed stack descriptors before any route writes. An unknown stack, a multi-language stack without a language, an unsupported language, an ambiguous or conflicting worker runtime, and an undetectable language on adoption fail without changes. `InitCommand` then routes the resolved initializer and language. `TemplatedInitHandler` owns template creation: `func-{stack}` default selection, host-alias binding, unknown template-option rejection, Template Engine dry-run preflight, destination preparation for `--force`, the `.func/config.json` write, creation, post-action dispatch through `templater.ProcessPostActionsAsync` using the selected template and actual creation result, and then `IProjectInitializer.ConfigureProjectAsync`. It checks for cancellation after post-actions and Stack setup before reporting success. A failed or unsupported post-action status still runs Stack setup, then exits 1 with diagnostics and any manual instructions instead of reporting success; generated files and config remain, and it never calls `InitializeAsync`. If Stack setup also fails, both failures are reported. Post-action cancellation propagates without running Stack setup. Preflight does not execute post-actions. `TemplatedInitHandler` also owns adoption and configuration repair of existing projects, which create no project content and therefore reject template and Stack options, including registered Stack options, before prompting or writing. `LegacyInitCommand` keeps the existing Stack scaffolding path through `InitializeAsync`, after typed validation of the Stack options, and writes the config before it. Adoption, repair, and Stack scaffolding do not dispatch template post-actions. Every route reads and writes `.func/config.json` only through `IProjectStackConfiguration`. If the config can't be saved, `func init` exits 1 before any project file is created. If creation or Stack setup fails, the config stays and the folder may hold a partly created project: `func init` exits 1, names what failed, and says to start over with `--force`, which deletes everything in the folder except `.git`; without `--force`, the same command stops because the folder already holds a project. `InitWorkflow.PrepareDestinationAsync` creates the folder and, with `--force`, clears it; if either step fails, `func init` exits 1 without writing a new config and says to run the same command again. Only file system errors and `GracefulException` from Stack creation or setup are reported as a failed creation or setup. Exceptions that escape CLI-owned operations reach the CLI's unexpected-error handling; Template Engine generation failures come back as a failed result. #6022 tracks keeping the old content until the new project is created. `InitWorkflow` holds the validation and helpers shared by both flows.
- `TemplateCommand` and `TemplateArgumentBinder`: template commands disable treating unmatched tokens as errors; the
  binder receives the leftover tokens, binds recognized template options, and rejects the rest. Diagnostics come from
  System.CommandLine parse results, including invalid Boolean values such as `--no-http=garbage`. Preflight reports
  invalid template values with their option names and available choices. Both `func new` and `func init` pass explicitly
  empty choice values to the Template Engine unchanged, clearing the choice.
  `PathArgument` never consumes a `-`-prefixed token, so other commands still report such tokens as unrecognized. The
  positional `[path]` is transitional: `func init <path> [template options]`. The path must precede template and Stack
  options, and a path that follows any of them is rejected.
- `NewCommand` requires `.func/config.json`, resolves a Functions project, filters item templates by effective language,
  takes the template only as a positional argument (`func new httptrigger`; it has no `--template`/`-t` option),
  uses Template Engine filters for exact identity then exact short name (or prompts if neither was supplied, and
  otherwise lists the available templates), evaluates the selected template's native constraints against the project's
  recorded stack facts before prompting for a name or writing project files, and binds template-owned options from its `func.host.json`
  (an unrecognized option exits 1 and lists that template's options; a template option that redefines a `func new`
  option fails), requires a nonblank name, runs native dry-run
  preflight, creates the item, and dispatches merged post actions in plain and JSON modes. It validates `--format`
  before writes. JSON includes `success`, `exit_code`, `error` on failure, template/name/language/output-path metadata,
  `files`, and one overall `post_action_status` (`success`, `failure`, or `cancelled`), using snake_case keys and
  lowercase status values like `func setup`; failed, unsupported, or throwing actions retain the created files in the
  result. `--list` reports unavailable before the initialization check. The first-run coordinator skips `func new`.
- `FirstRunCoordinator`: for eligible commands, setup can complete before the handler and ask the user to rerun. `func new` skips first-run setup.
- Workload template roots: a workload can declare an optional `templateRoot` in `workload.json`. The workload store persists it and hydrates the package root, the loader resolves it for active runtime workloads, and `WorkloadTemplatePackageProviderFactory` exposes the roots to the engine as read-only template packages. The .NET, Go, Node.js, and Python workloads package their project, HTTP trigger, and Timer trigger templates under `content/templates` and declare that directory as `templateRoot`. The .NET workload includes C# and F# project and trigger templates. Both .NET HTTP trigger templates declare an `AuthorizationLevel` parameter (`Anonymous`, `Function`, or `Admin`; default `Function`) with `--auth-level` and `-a` host aliases. Installs that predate `templateRoot` persistence need a reinstall.
- Test-only local template installation in isolated hives.
- Real-engine discovery tests cover persistent cache reuse, source addition/removal, missing roots, active-version replacement, same-version timestamp refresh, native duplicate precedence, and aggregation with a managed provider. The cache persists across commands; the workload source list is cached for each engine instance.

Project- and item-template creation, native constraints, and post-action dispatch are integrated with `func init`
and `func new`. Selected-content integrity checks and private rendering remain out of scope.
The previous session, catalog projection, and custom constraint helpers are not part of the current foundation.
No separate constraint catalog, resolver, or evaluator is introduced.

### Constraints and project facts

`AddTemplating` registers `FuncStackConstraintFactory` through `AddTemplateComponent`. Its constraint compares the
case-insensitive stack ID and attribute names, with exact attribute values, using the existing engine host.
`Templater.EvaluateConstraintsAsync` calls `TemplateConstraintManager`; the CLI does not read template JSON itself.
Results remain native `Allowed`, `Restricted`, or `NotEvaluated`.
`TemplatedInitHandler` and `NewCommand` permit only `Allowed`, before preflight or project writes, including with `--force`.
Init also checks before configuration writes or force cleanup. New passes the persisted `stack.attributes` snapshot
from `.func/config.json`; it does not detect or repair missing facts and reports malformed saved attributes.
The item picker and available-template suggestions use `WellKnownSearchFilters.ConstraintFilters` over
`TemplateConstraintManager.GetConstraintsAsync`, like `dotnet new list`. Initialized constraints that return
`Restricted` or `NotEvaluated` hide the template. An unknown or uninitialized constraint has no filter, so its
template can remain visible; selecting it still fails the invocation check. An explicit identity or short name
is resolved before this listing filter so a refused template reports its constraint reason, not "not found".
The CLI adds no stack-tag fallback, programming-model comparison, or template value rules.
After the dry run, it checks each planned output path as written against the project folder (`.` and `..`, either
separator) and rejects any path under `.func/` (any case) or outside the folder, with or without `--force`, before
destination preparation, so before any cleanup or configuration write. The check does not follow links or junctions
or resolve Windows short names such as `FUNC~1`. Limiting where templates can write, for `func init` and `func new`
together, is a follow-up.
A `NotEvaluated` result without its own guidance, such as an unknown constraint type, and `func-stack` argument
errors carry author guidance; unavailable facts carry init guidance. A valid `Restricted` result without guidance,
such as an OS mismatch, shows only its restriction reason. Native loading drops a constraint without `type`,
so it is never evaluated. There is no legacy
fallback after a project template has been selected, and `--force` does not bypass constraints.

The declaration, configuration example, exact rules, and user-facing result descriptions are in
[Stack constraints and attributes](architecture.md#stack-constraints-and-attributes).
In particular, `programmingModel`/`model2` are valid names and names differing only in case cannot coexist.
`2model`, `programming model`, `programming-model`, and `a:b` are invalid. String values `v4`, `3.11`, and `node-20`
are valid; an empty value, `v 4`, and numeric `4` are invalid. A requirement of `v4` restricts `V4`, showing both.

`IProjectInitializer.GetNewProjectAttributesAsync` takes the init context, including the chosen language, and returns
a new project's attributes; its default is empty. `FunctionsProject.DetectAttributesAsync`
is an optional workload hook for certain existing-project facts; its default is empty. Both routes capture an
immutable attribute snapshot. The first configuration write includes the new project's attributes before any project
content. Adoption writes detected facts, not new-project attributes. Init never adds attributes to an existing
configuration: when detection finds attributes the saved configuration lacks, it names them and says how to add them
by hand, and still refuses an initialized project. Completing a missing language writes only the language. If creation
or setup fails after the first write, the configuration stays and a plain rerun is refused; `--force` starts over.

`IProjectStackConfiguration` owns attribute I/O: `Read` returns saved attributes in `ProjectStackSettings`, with a
read error instead of an exception when they're malformed, and the `CreateAsync` overload that takes attributes writes
them; the overload without attributes writes none.
`ProjectConfigurationJsonProvider` drops only attributes from general startup configuration, so the standard
JSON provider cannot reject duplicate attribute keys before an attribute-consuming command reports the rule.
Exact and case-different duplicate `stack.attributes` sections are deferred attribute errors too. Init reports them
without changing the project; start reports a warning and continues because it does not use template attributes.
`TemplateEngineProjectContext` snapshots facts; `FuncTemplateEngineHost` adds `func:stack:attribute:<name>` to its
host defaults, whose `func:` names match ignoring case, and templates read them through native `host:` binding.

Workload additions, including Java, Go, and PowerShell, require only defaults, conservative detection, and template
declarations; the CLI never interprets stack IDs or attribute meanings. `--model` is not added. A future workload
option must canonicalize any-case input to lowercase facts before the snapshot and constraint evaluation.

The Node initializer returns `programmingModel: "v4"` for new JavaScript and TypeScript projects from
`GetNewProjectAttributesAsync`.
Detection recognizes `@azure/functions` major 4 in `dependencies` or `devDependencies`: exact numeric versions,
simple caret/tilde ranges, and `4`, `4.x`, or `4.*`. Other ranges, prereleases, conflicting declarations, and
missing dependencies stay unknown rather than guessing. Invalid JSON reports the package path and a correction.
Both shipped Node Timer item templates require this attribute. Other Node items' declarations are unchanged;
adding model requirements to those templates is separate content work.

The Python initializer returns `programmingModel: "v2"` for new projects from `GetNewProjectAttributesAsync`.
Detection requires `function_app.py` and no `function.json` anywhere in the project; a linked entry keeps the result
unknown instead of following it.
I/O failures remain visible, and directory traversal honors cancellation.
The existing shipped Python Timer item requires only `programmingModel: "v2"` in addition to the Python stack ID.
It does not constrain the interpreter version.

The Python HTTP trigger template declares `--auth-level` and `-a` host aliases for its `AuthorizationLevel` parameter;
`func new` binds them like any other template-owned option, but Python item creation is not yet qualified.

Microsoft.TemplateEngine accepts an explicitly empty choice value even when it is not a declared choice. Both
`func new` and `func init` preserve that behavior; required and non-empty values belong to the engine or the template.
Non-empty values the template does not offer still fail dry-run preflight before files are written. For the .NET HTTP
trigger template, an empty authorization level produces an incomplete `AuthorizationLevel` member, not valid C#.

### Existing initialization limitations

The existing Stack initializer path retains its safety limitations: after the shared stack and language validation, it can create the destination before Stack-specific checks and perform force cleanup before them. The template path validates with Template Engine dry-run before force confirmation, cleanup, generation, or configuration writes, and refuses planned overwrites unless `--force` is used.

Both paths share the `--force` cleanup, which preserves `.git` files and directories, including Git worktree and submodule pointer files, without reading or following that entry. The remaining pre-validation mutations belong to the existing Stack scaffolding path.

Useful source entry points include `src/Func/Templates/Engine/`, `src/Func/Commands/Init/`, `src/Func/Commands/Templating/`, `src/Func/Commands/NewCommand.cs`, `src/Abstractions/Projects/`, and `src/Workloads/Stacks/`. Recheck the exact implementation branch before treating any type as available: the legacy cleanup and ongoing feature work may have changed the baseline.

## Next implementation steps

`func init` creates projects and `func new` adds items. The next steps qualify those flows rather than adding another
creation path.

The initial command slice includes .NET 10 isolated C# and F# project templates, with HTTP and Timer trigger templates for both languages. F# items declare `.fsproj` extension-package references; their source files must be included in the project before `Program.fs` because source-order updates are not yet handled by post-actions. Item constraint filtering and invocation checks use the engine's native support. `func templates install` and `func templates uninstall` are now available. Additional Stack content, advanced post-actions and remote search remain separate increments.

1. **Qualify the init path.** Exercise actual supported Stack templates and verify parameters, generated project resolution, force behavior, and cancellation on supported platforms. Directory cleanup and CLI tests verify that `--force` preserves `.git` file contents or directory contents while removing other entries; actual Git worktree and submodule flows still need cross-platform qualification. CLI tests run the real .NET Stack with the shipped C# and F# `func-dotnet` templates; the remaining routing tests use local fixture templates.

2. **Connect production content.** The .NET, Go, Node.js, and Python workloads already package their templates and emit `templateRoot`; other Stack workloads follow the same pattern. These core templates are versioned and serviced with the workload, so changing one requires a new workload version. The existing store, loader, and provider expose them to the engine without a separate managed-package installation. Verify the actual packaged install/update/uninstall path and advance timestamps on same-version reinstalls. Keep the missing-root diagnostic as explicit follow-up. Discovery must not install packages or force a cache rebuild on every command.

3. **Qualify item creation.** Run `func new` against a project initialized by `func init` and verify the generated
   function with the Functions Host. With #6009's .NET processor registered, HTTP and Timer creation must add their
   package references and exit zero. Check for collisions before writing the generated files, and verify that
   item-scoped `--force` preserves unrelated files. A failed action or one
   with no registered processor leaves the file intact, reports the failure, and exits nonzero. In JSON mode, verify
   that dispatcher diagnostics and workload reporter output go to stderr and that stdout contains one [JSON
   result](architecture.md#func-new-json), including created files and the overall post-action status on failure.

4. **Check that generated files can be written safely.** The current init route relies on dry-run effects before generation and retains the existing directory-clearing policy for `--force`. Before release, review and test the proposed checks for writing privately rendered files on each supported platform.

5. **Qualify the release surface.** Run command regressions, actual Functions Host discovery, installed-platform tests, and the approved supported-Stack inventory before enabling public paths.

Steps 3 and 4 form one safe command increment: no integrated route may change a destination until it can check paths and prevent unintended overwrites.

This order is a delivery plan, not a mandate for a large framework or a complete catalog before the first engine proof.

### `func new` post-action follow-ups

- **Per-action results (#6002/#6008):** once the dispatcher returns individual results, include each action's outcome
  in JSON and identify the action that failed or threw.
- **Run-script opt-in (#6054/#6088):** ordinary interactive `func new` uses the dispatcher's prompt policy, defaulting to no. JSON mode, `--non-interactive`, and unavailable interactive consoles use `AllowRunScripts.No`. A public `--allow-scripts` opt-in remains future work.

## Stack behavior to preserve

The six existing initializers provide the compatibility baseline. The exact supported combinations and defaults must be checked against current source and tests before replacing an initializer.

| Stack | Current project languages and important options |
| --- | --- |
| .NET | C# and F# project templates; `--target-framework` defaults to `net10.0`. The bundled C# template also supports `net11.0`; there is no legacy scaffolding fallback. |
| Node.js | JavaScript and TypeScript; bundle options and `--skip-npm-install` (default false). |
| Python | Python (`py` alias); bundle options and the current Python project scaffold. |
| Go | Go (`golang` alias; existing worker identifier `native`); bundle options and `--skip-go-mod-tidy` (default false). |
| Java | Java; bundle options and Maven-based scaffolding. |
| PowerShell | PowerShell (`pwsh`, `ps` aliases); bundle options, `--managed-dependencies` (default false), and `--runtime-version` (documented default 7.4, with 7.4/7.6 options). |

Common bundle options include `--no-bundles` and `--bundles-channel`. Preserve Stack/language alias handling, contributed defaults, interactive language selection for multi-language Stacks, and single-language configuration omission. The archived [Stack inventory](archive/func-init-execution/stack-inventory.md) provides detailed historical evidence; current source determines implemented behavior.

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
  Project and item constraints, unknown constraint types, malformed `func-stack` arguments, unavailable facts, and force
  rejection are covered now; richer variant selection remains a follow-up. Never substitute another template after an exact selection.
- **Parameters:** candidate-specific options before final selection; conditional required/disabled/default values; explicit empty and repeated values; interactive and noninteractive errors.
- **Content integrity:** unsupported engine features fail before destination effects; missing or unreadable selected content fails without substituting another template.
- **`func init`:** all existing Stack options, adoption/repair, safe occupied non-project directories, write-if-missing behavior, complete-project refusal, force confirmation, `.git` protection, and required configuration failures.
- **`func new`:** project resolution, existing command grammar, template listing versus invocation, item collisions, guarded modifications, and no unrelated initialization configuration writes. Verify that invoking `func new` outside an initialized Functions project fails with actionable guidance to run `func init`, without initializing a project or modifying the destination.
- **Write generated files:** path/ancestor/case checks, guarded no-replace or replacement on supported operating systems, cancellation, cleanup, and truthful partial-effect reporting.
- **Packaging and cache:** real-engine isolated-hive tests cover added/removed roots, missing directories, active-version replacement, and strictly newer timestamps. Still qualify the actual workload package/install path, multi-owner retention, and supported OS/RIDs. Cache refresh is lazy on discovery, not an eager installer action.

## Qualification and limitations

Static source and tests do not prove the published engine works end to end. Runtime qualification is still required for Microsoft.TemplateEngine parameter and mount behavior, actual Host discovery, filesystem operations across supported OS/RIDs, workload packaging, and supported Stack coverage.

Keep current initializers until their replacement or migration is explicitly in scope and validated. Future `func templates` lifecycle commands use the engine's managed provider in the same hive; known-package-ID installation does not require the remote search index. No such commands, producer pipeline expansion, template-first or multi-project Quickstart UX, general template actions, or physical engine extraction are included in this increment.

Earlier investigations are preserved in the [archive](archive/). They do not replace current source, accepted API decisions, or executed qualification evidence.
