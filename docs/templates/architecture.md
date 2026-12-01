# Templates Architecture

**Status:** Proposed

## Overview

The Template Engine lets `func init` create a Functions project and `func new` add a function using installed templates.
The current command integrations are not, by themselves, release qualification for the broader proposed design.

The initial goal is a working local journey: `func init` creates a valid project; `func new` adds a parameterized function; the Functions Host discovers that function. A small set of representative templates can establish this integration before the complete template catalog is migrated. This is not, by itself, release qualification.

## Current foundation

The current code provides a command-scoped `Templater` using the persistent CLI template hive under `<CLI home>/templates`. `Templater.ListAsync` returns installed templates in a `TemplateResolutionResult`; `ListProjectTemplatesAsync` uses native type and language filters, and `FuncTemplateInfo.InstantiateAsync` delegates to `TemplateCreator`. Each `FuncTemplateInfo` forwards the engine metadata, keeps the original `ITemplateInfo`, and exposes parsed `func.host.json` metadata through `HostData`.

Host metadata uses the dotnet host JSON shape: `symbolInfo` supplies parameter aliases and presentation flags, with `usageExamples` and template-level `isHidden` alongside it. `HostData.SymbolInfo` exposes a read-only dictionary of `FuncTemplateSymbol` values keyed by symbol name. Loading prefers the engine's cached `ITemplateInfoHostJsonCache.HostData` content and falls back to the selected `HostConfigPlace` through the engine mount when cached content is unavailable. An absent configuration yields empty metadata; malformed metadata or an unreadable declared file fails explicitly.

`func init` uses this discovery API for template-driven project initialization. It filters project candidates by language, selects the unique `func-{stack}` short name, evaluates native constraints, binds host aliases to native parameter definitions, dry-runs validation, and instantiates the result. With no candidates, it falls back to the Stack initializer only when that initializer supports legacy scaffolding; template-only stacks fail before changing the destination. When candidates exist without a unique default, or a constraint is not `Allowed`, it fails rather than silently falling back. `func new` uses the item-template discovery API. A workload can declare a `templateRoot` in `workload.json`. The workload store persists it and hydrates the package root, and a workload template package provider exposes active runtime workloads' roots without installing them in the CLI hive. The current foundation does not verify selected-content integrity, render privately, or perform all the checks described below before writing generated files.

<a id="end-to-end-proof"></a>

The first working journey defines the representative project, item and Functions Host proof.

The Template Engine is part of CLI v5. Moving it into a separate assembly is outside the initial scope.

## Proposed design

The proposed command-facing flow is:

1. The CLI parses the command and identifies the project or requested language stack.
2. The template factory creates a `Templater` with the relevant context and DI-registered engine components.
3. The `Templater` uses Microsoft.TemplateEngine to discover templates from the template roots that the active workloads declare; the engine manages its cache.
4. The CLI presents choices when necessary and supplies template-specific arguments.
5. The Template Engine resolves one exact template, evaluates its parameters, and renders it.
6. The CLI validates and writes the generated files and reports the outcome.

| Component | Responsibility |
| --- | --- |
| CLI commands | Parse public options, identify project and language stack, prompt for input, authorize filesystem changes, persist project configuration, and report results. |
| Template factory and context | Create the command-facing `Templater` with the installed-template scope, required command context, and DI-registered engine components. |
| `Templater` | Expose installed template metadata and the operations needed to list, resolve, and invoke templates. |
| Template catalog entry | Describe an available template, including identity, metadata, and parameters; it is not itself permission to invoke a template. |
| Template group | Present related template variants together when useful for selection. |
| Resolved template | Represent the exact selected template that can be invoked within its command scope. |
| Template Engine internals | Use Microsoft.TemplateEngine facilities for metadata, authored parameter semantics, and rendering. Keep engine resources within the command-scoped templater. |
| Content producers and workload installation | Build and package templates. A workload declares an optional `templateRoot`; installation persists it and extracts the package payload. The engine reads each active workload's root in place, so install, update and uninstall need no template registration step. |

The CLI flow captures command and project context for `func init`. The current `Templater` accepts a context and passes it and the DI-registered engine components to the func host. Template-driven project initialization uses package-manager filtering and `TemplateCreator` dry-run/instantiation; it does not introduce catalog, group, or resolved-template types.

`FuncTemplateInfo` keeps the original engine template available as `Template` and forwards its metadata, including `HostConfigPlace`. Its factory parses host configuration before construction, and the read-only `HostData` remains usable without an open mount. `TemplateResolutionResult` currently holds the discovered candidates; it does not group or select them. Catalogs, groups, and resolved templates remain design concepts for later work, not current types.

For later selection, the proposed design calls for immutable catalog and group views and one canonical representation of parameter metadata. Only an exact selection issued by the `Templater` should be invoked. Selections from another command scope, or selections that are stale or disposed, must fail.

Template invocation is implemented for template-driven project initialization through `TemplateCreator`. It does not yet render to a private staging area, verify the selected content, or perform all the proposed checks before writing generated files.

These are responsibilities and useful object-model concepts, not a requirement to introduce a public class or interface for each row. Reuse existing types where they fit. The proposed group, resolution, request, and result shapes inform the command-facing API; their exact signatures still need agreement against concrete command calls.

**Terminology:** A *Stack* is an Azure Functions language stack, such as Node.js or Python. *Runtime* means the Azure Functions application/Functions Host runtime, not a language worker. A `hive` is the engine's isolated persistent settings, managed-package state, and cache location; it is not necessarily where a provider's template payload lives. Core Tools v4 refers to the legacy CLI; CLI v5 is the new implementation. There is one component named **Template Engine**; the previous unshipped implementation is not the design to reproduce.

## Installed sources, hive, and cache

`Templater.ListAsync` currently lists the templates found in the roots that active workloads declare, plus any packages
installed in the isolated CLI hive. The API does not provide template registration or installation. `func init` and
`func new` use the filtered project- and item-template APIs respectively.

`TemplaterFactory` uses `<CLI home>/templates` for `EngineEnvironmentSettings`. Microsoft.TemplateEngine stores `templatecache.json` under its host-version settings directory inside that hive. Its managed provider also keeps installed-package state in the hive. Workload payloads remain in the workload store; exposing them through a read-only provider still uses the same engine and hive. There is no second CLI-owned template inventory or cache.

### Cache lifetime and invalidation

The engine manager and its in-memory source/cache state live for the command-scoped `Templater`. The on-disk cache survives process exit. On `GetTemplatesAsync`, the engine compares the supplied mount paths and timestamps with the cache:

- Added or removed mount paths rebuild the cache, including removal of stale entries for sources no longer supplied.
- A `LastChangeTime` strictly newer than the cached timestamp rebuilds it. Equal or older timestamps do not.
- Missing/unreadable cache data, an incompatible cache format, or a changed UI locale also cause a rebuild.
- Otherwise, the engine reuses the cache rather than scanning every template again.

The CLI loads the active workload inventory at startup. `WorkloadTemplateSource` supplies existing declared roots, with `LastChangeTime` equal to the later of the root-directory and `workload.json` write times. After workload install, update, or uninstall, the next CLI process supplies the new inventory; the engine refreshes lazily when discovery next runs. The workload installer does not eagerly rebuild the template cache.

The workload provider does not watch for mutations during an existing command. Its source list is cached by the engine manager. Same-version reinstalls require an advanced timestamp; arbitrary nested-file edits without that signal are not detected. These timestamps are not content hashes or locks. Missing roots are omitted, so a new command drops their cached entries, although the missing-root diagnostic is still pending.

`TemplaterTests` exercises the real engine with isolated persistent hives and the workload provider: source addition/removal, a deleted root, active-version replacement with the old payload retained, unchanged-timestamp reuse, and same-version refresh through a newer manifest timestamp. This qualifies discovery across fresh engine instances, not concurrent filesystem mutation during rendering.

### Delegation to Microsoft.TemplateEngine

| Responsibility | Owner |
| --- | --- |
| Workload acquisition, extraction, ownership, active-version selection, and declared roots | CLI workload infrastructure |
| Mount folders/archives, find template definitions, parse native template metadata, build/reuse the local cache, and normalize duplicate identities | Microsoft.TemplateEngine |
| Native filtering, parameter evaluation, and instantiation APIs | Microsoft.TemplateEngine; `func init` and `func new` use them |
| Project/Stack context, supported command behavior, prompts, errors, destination permissions, and explicitly supported follow-up work | CLI commands and services |
| Standalone NuGet template acquisition, managed-package state, install/uninstall, and archive mounting | Microsoft.TemplateEngine's managed provider, called by `func templates install/uninstall` |
| Constraint eligibility | Native constraint manager and `func-stack` component |

The engine's native scanner validates its template format and filters invalid templates while reporting diagnostics;
cached listing is not a fail-closed package-validation API. `WorkloadTemplateSource` checks declared directories, not
their definitions, and the CLI does not read template JSON itself.

The planned command integration supplies the relevant project or Stack context. The command-facing API should return usable template choices and meaningful reasons when candidates are unavailable. Prefer a straightforward call that accepts context and returns the relevant collection; do not require the CLI to orchestrate multiple discovery passes merely to obtain that list. Whether filtering happens internally during discovery or in a subsequent resolution operation is an API detail for the CLI team to settle.

Template producers can develop project and item content independently. Representative local templates with different Stack metadata should exercise discovery, filtering, and selection. Production content arrives through workload packaging; the .NET workload packages its templates under `content/templates` and declares that directory as `templateRoot`. Test-only installation in an isolated hive does not prove that a packaged workload exposes its templates.

Ordinary listing should exclude hidden items while retaining diagnostics for unavailable candidates, without imposing creation-only bundle gates. Resolve the explicit project target without introducing upward search, and keep selection within the chosen source/channel scope.

### Versioning and duplicate identities

Package versions, template identities, and cache-format versions are separate concepts. Workload activation chooses the highest RID-compatible runtime version of each package ID before the provider supplies its root; the template engine does not make that workload-version decision.

The repository currently pins `Microsoft.TemplateEngine.*` to **11.0.100**. Current behavior is characterized by isolated real-engine tests against that dependency: `ListAsync_DuplicateIdentity_UsesSourceOrderNotPackageVersion` verifies source-order selection rather than package-version selection, and `ListAsync_ManagedTemplates_UseNativePriorityOverWorkloadTemplates` verifies managed templates override workload templates with the same identity. These tests establish observed behavior, not the current engine's implementation details. Distinct templates should have distinct identities; shared identities are intentional overrides. Ambiguous short names among different identities still need command-level selection.

Historical source analysis against Microsoft.TemplateEngine **10.0.301** found that providers were ordered by priority and the last scanned template with a given identity won; the workload provider had default priority 0 and the built-in managed provider priority 1000. It also found that template `precedence` was not used for cache identity deduplication, and that the managed provider normally kept one installed version of a package identifier per installer: changing versions replaced the previous package and could uninstall it before the new install succeeded. These are findings about 10.0.301, not verified implementation details of the current 11.0.100 dependency.

The tests above cover observed duplicate-identity selection and workload/managed-provider aggregation. This foundation does not introduce public standalone-template management commands, finalize package-source or version-selection UX, or add a Core Tools duplicate-identity/version-resolution framework.

The historical source analysis above used Microsoft.TemplateEngine **10.0.301**: [cache refresh](https://github.com/dotnet/templating/blob/v10.0.301/src/Microsoft.TemplateEngine.Edge/Settings/TemplatePackageManager.cs), [identity normalization](https://github.com/dotnet/templating/blob/v10.0.301/src/Microsoft.TemplateEngine.Edge/Settings/TemplateCache.cs), [native scanning](https://github.com/dotnet/templating/blob/v10.0.301/src/Microsoft.TemplateEngine.Edge/Settings/Scanner.cs), and [managed-package lifecycle](https://github.com/dotnet/templating/blob/v10.0.301/src/Microsoft.TemplateEngine.Edge/BuiltInManagedProvider/GlobalSettingsTemplatePackageProvider.cs). It is not source-level evidence for the currently pinned 11.0.100. Rerun the focused tests when upgrading the engine.

<a id="parameter-evaluation"></a>
<a id="token-capture"></a>
<a id="exact-id-selection"></a>

## Selection and parameters

Template-driven project initialization selects a unique `func-{stack}` default and binds `func.host.json` aliases
against the selected template's native parameter definitions. The current `func new` flow filters item templates by
effective project language before matching an explicit identity or short name, or presenting an interactive choice.
Broader selection and parameter-evaluation requirements remain proposed; selection must preserve the user's choice:

- A full template ID identifies one specific candidate. If that candidate is unavailable for the effective project
  language and item type, report the problem; never substitute a related variant.
- Short names and aliases may identify groups of related templates. Ambiguity must be resolved explicitly, not by an arbitrary first match.
- Project, Stack, language, template kind, and declared constraints determine eligibility. Invalid or unreadable declarations must not silently become successful selections.
- A catalog entry describes a candidate. Only the exact resolved candidate within its valid command scope may be invoked.

For richer selection, group variants only by explicit GroupIdentity; an ungrouped template is an identity-keyed
singleton. For `func new`, the Template Engine filters by item type, effective language and exact identity.
Only if no identity matches does it query for an exact short name. Both comparisons are ordinal and case-insensitive;
partial matches and display names are not selectors. Duplicate
identities have already been resolved by the native precedence described above; cached listing cannot report every
original declaration. An alias matching one variant does not widen to its siblings, and matching display names do not
establish a family. Preserve established supported IDs and known aliases; changes to alias, case or precedence policy
require agreement. A concrete catalog selection stays pinned to its issued candidate; family selection is explicit.

`func init` evaluates the selected project template against one captured context before preflight or any destination
change. Failed, restricted, unknown, and unevaluated required constraints block creation, including with `--force`.
The native duplicate-identity precedence is unchanged. Item filtering in `func new` remains a separate increment.

### Stack constraints and attributes

A project or item template declares the native `func-stack` constraint in `.template.config/template.json`:

```json
{
  "constraints": {
    "stack": {
      "type": "func-stack",
      "args": {
        "name": "node",
        "attributes": { "programmingModel": "v4" }
      }
    }
  }
}
```

The entry key (`stack` above) is arbitrary. `name` is the CLI stack ID, matched ignoring case, not its worker runtime.
`attributes` is optional. Only required attributes are compared; additional project attributes are allowed.

The Template Engine loads and evaluates the declarations; the CLI adds no separate shape check. A constraint whose
`type` names no registered constraint is `NotEvaluated`. Within a `func-stack` entry, missing or non-object `args`,
unknown arguments such as `version`, non-object `attributes`, non-string attribute values, and invalid or
case-duplicate attribute names are `NotEvaluated`. Init blocks both with **"Report this to the template author."**
Native loading drops an entry that has no `type`, so it is never evaluated; this includes entries in the files listed
in `additionalConfigFiles`, which native loading merges into `template.json`. Validating declarations when a template
package is installed is a follow-up.

Project facts are stored only in `.func/config.json`:

```json
{
  "stack": {
    "runtime": "node",
    "language": "javascript",
    "attributes": { "programmingModel": "v4" }
  }
}
```

#### Attribute rules

- Names contain ASCII letters and digits and start with a letter. They are never trimmed.
- `programmingModel` and `model2` are valid; `2model`, `programming model`, `programming-model`, `model_name`,
  and `a:b` are not.
- Names match ignoring case. `programmingModel` and `ProgrammingModel` are the same name, so a configuration
  cannot contain both. A template asking for `programmingmodel` matches `programmingModel`.
- Values are non-empty strings containing only ASCII letters, digits, `.`, `_`, and `-`.
- `v4`, `3.11`, and `node-20` are valid; an empty value, `v 4`, and the JSON number `4` are not.
- Values match exactly: `v4` does not match `V4`. The template is `Restricted`, with both values in the message:
  `The template requires attribute 'programmingModel' = 'v4'; this project has 'V4'.`

`Allowed` proceeds without a constraint error. A stack or value mismatch is `Restricted` and names the required
and actual values. `NotEvaluated` with **"Run 'func init' first."** means there are neither saved project facts
nor a new-project context. A new `func init` has that context: before its first configuration write, it evaluates
project templates with the selected stack, language, and the attributes the stack's initializer returns, so a matching
constraint is `Allowed` with no `.func/config.json` yet. A missing attribute produces `NotEvaluated` with the guidance
**`If the project uses it, add "<name>": "<value>" to the "attributes" object inside "stack" in .func/config.json.`**
Init prints the template identity, constraint type, native status, reason, and available guidance, then exits 1.
**`--force` never bypasses a constraint.**

`IProjectStackConfiguration` owns attribute reads, validation, and writes. `Read` returns the saved attributes with the
other project stack settings. It decodes `.func/config.json` with byte-order-mark detection, as startup configuration
does, so UTF-8 and UTF-16 files with a BOM work. A malformed attributes section doesn't make `Read` fail: the settings
carry the error, and only commands that use attributes report it. General startup configuration loads
`.func/config.json` through a JSON provider that drops only the attribute subtree. Consequently, malformed attributes
(including exact and case-different duplicate keys or `stack.attributes` sections) fail commands that use attributes,
not every command. `func start` reports the attribute error as a warning and continues without using the attributes.
Their errors identify the file, attribute, violated rule, and correction. Other malformed configuration still fails.

Workloads supply a new project's attributes from `IProjectInitializer.GetNewProjectAttributesAsync`, which receives the
init context, including the chosen language; the default returns none.
These are runtime declarations, not new workload-manifest fields. Init snapshots them and saves them in the same
first configuration write, before either template or legacy creation. Adoption calls the resolved
`FunctionsProject.DetectAttributesAsync` hook, empty by default, and persists only certain facts from existing files.
Init never adds attributes to an existing `.func/config.json`, because it has no option to ask for that. When detection
finds attributes that the saved configuration lacks, init names them and says how to add them by hand. It still refuses
an initialized project, and completing a missing language writes only the language. Saved values are never changed,
and detected values that differ from them are not reported. If creation or stack setup fails after the first write,
the configuration stays and a plain rerun is refused like any initialized project; `--force` starts over.
Configuration updates use the existing temp-file-and-rename writer; there is no new metadata file or cross-process locking.

Templates bind facts using native `host:` binding, for example:

```json
{
  "symbols": {
    "Model": {
      "type": "bind",
      "binding": "host:func:stack:attribute:programmingModel",
      "replaces": "__MODEL__"
    }
  }
}
```

Host parameter names that start with `func:` match ignoring case, so a binding can name an attribute in any case.
Java, Go, or PowerShell can opt in by returning new-project attributes from their initializer, overriding the optional
detection hook, and adding template constraints/bindings. No CLI stack table or new CLI code is required.
Model selection is not introduced here: workload facts use canonical lowercase values such as `v4` and `v2`.
A future workload-owned `--model` option must accept any case and select canonical attributes before init snapshots,
evaluates constraints, or writes configuration; a template parameter alone must not change the saved model.

Template-specific options vary by candidate. After selecting the template, `func new` re-parses the tokens it did not
bind against the options that template authors in `func.host.json` `symbolInfo` (`TemplateArgumentBinder`) and passes
the bound values to the Template Engine. An unrecognized option exits 1 and lists the selected template's options (or
states that it has none). A template option cannot redefine a `func new` option; such a template fails before writing.
The explicit project path belongs before template-specific options. The broader design for candidate-specific
validation before choosing a variant remains proposed work.

The CLI preserves template-specific arguments as an immutable sequence for each command invocation. It retains their original aliases, token positions, and whether values were explicitly supplied. This information is used for candidate parsing and diagnostics; it must not be reconstructed from normalized parameter names.

Before selecting a final variant, the CLI checks the arguments against each eligible candidate. It retains the reason when a candidate is rejected. Candidates with missing values that can be supplied through prompting remain eligible for interactive selection.

The existing CLI grammar remains unchanged. Unsupported `--path`, `--output`, `--dry-run`, and `-name` options retain their current diagnostics, including existing help and `--` behavior. Template aliases must not reinterpret reserved CLI options.

After selection, Microsoft.TemplateEngine evaluates authored parameter semantics, including conditional requirements, enabled or disabled parameters, and dependent defaults. The CLI owns input provenance and prompting, not a second expression evaluator. Preserve the distinction between omitted, explicitly empty, repeated, and explicitly supplied default-equal values. Reject conflicting explicit assignments. Prompt only for active required inputs that remain unresolved; noninteractive calls fail with actionable missing-input diagnostics.

Bind CLI-owned values, including name, and project-derived values to canonical parameter names without allowing template aliases to shadow built-ins. Preserve each value's origin. Invalid explicit input, including a value supplied to a disabled parameter, fails rather than being replaced by a default. After prompting, re-evaluate in the same command-scoped engine and pass the engine-evaluated canonical inputs to invocation, not values reconstructed from projected metadata.

If the installed engine cannot evaluate a required template feature, reject that candidate before changing the destination. The supported parameter-feature subset and exact API need focused qualification.

<a id="selected-content-and-constraints"></a>

## Selected content and rendering

Rendering and selected-content validation are not implemented. The proposed design requires invocation to use the exact content selected, not a later lookup by name or a different variant.

Before a template can be invoked or its parameters prompted for, validate its configuration, metadata, and assets. Reject unsafe paths, unreadable or unsupported content, and assets that exceed the configured size or expansion limits.

The proposed rendering path uses the installed workload content mounted by Microsoft.TemplateEngine directly. It does not revalidate the original authoring source or create a separate immutable rendering snapshot. Missing or unreadable selected content must fail rather than trigger rediscovery or substitution. Concurrent workload changes during a command are not detected.

The exact Microsoft.TemplateEngine mount and invocation API is still to be qualified. Use the existing engine APIs through the command-scoped `Templater` rather than introducing a second engine or a separate lifecycle framework.

Render into command-scoped private temporary output within defined asset and expansion limits. Return bounded planned file bytes, explicit directories and diagnostics; these are not completed destination effects. Preserve the supported func host bindings, but do not execute unapproved custom bind sources. Reject unsupported effects before touching the destination. Rendering failures must not become empty success, and unexpected internal errors remain distinct from invalid user input.

<a id="post-actions"></a>

## Post actions

`PostActionDispatcher` (`src/Func/Templates/PostActions/`) processes a creation result's post actions in declared order. `func init` invokes it after successful template creation and before Stack setup. `func new` dispatches them after successful creation in plain and JSON output modes; JSON reports the overall result and routes dispatcher diagnostics to stderr.

- Call `templater.ProcessPostActionsAsync(selectedTemplate, creationResult, isDryRun, [allowRunScripts,] cancellationToken)` to resolve the dispatcher from the template engine components and run it. Supply the exact selected template, not a rediscovered sibling or ambient project context. `AddTemplating()` registers the dispatcher with dependency injection and the engine.
- Core actions resolve through the engine by `actionId`. Core processors implement the internal `ICorePostActionProcessor` and use `services.AddTemplateComponent<ICorePostActionProcessor, T>()`. `AddTemplating()` registers the run-script processor described below.
- `ChmodPostActionProcessor` (`cb9a6cf3-4f5c-4860-b9d2-03a574959774`) ports the `dotnet new` chmod action. Each argument name is a chmod mode; each value is a file expression, or a JSON array of them, relative to the output directory. It succeeds without changes on Windows. On Unix, like `dotnet new`, each entry runs as `/bin/sh -c "chmod {mode} {file}"` from the output directory, so the shell handles word splitting and wildcards. Template values are not escaped, so templates are trusted as much as the workload that ships them. A nonzero exit or start failure reports an error and fails the action after the remaining entries run.
- `InstructionDisplayPostActionProcessor` (`AC1156F7-BB77-4DB8-B28F-24EEBCCA1E5C`) ports the `dotnet new` instruction display action. It prints the action's description and manual instructions and, when the `executable` argument is set, `Actual command: <executable> <args>`. It always succeeds, so the dispatcher's failure fallback never prints the instructions twice.
- `IFuncTemplateComponentProvider.Get()` assembles the engine's full component list. Its DI implementation, `FuncTemplateComponentsProvider`, combines built-in engine components, `ICoreTemplateComponent` registrations, and supported workload bridges. `TemplaterFactory` consumes the provider rather than assembling components itself. Workload registrations retain a CLI-owned `ITemplateComponent`; unsupported contracts are ignored when building bridges.
- Workloads implement the public `IPostActionProcessor : ITemplateComponent` from `Abstractions` and call `builder.AddTemplateComponent<T>()` or the instance overload. The generic overload uses singleton activation through DI; the instance overload leaves disposal with the caller. The CLI adapter projects immutable CLI-owned context types, with no engine types crossing workload assembly load contexts.
- `PostActionContext.FileMatcher` resolves source-relative template globs to generated target paths, using a snapshot of engine file changes. It is null when source paths are unavailable.
- `PostActionContext` extension methods provide reusable argument parsing, source matching, and output-relative path resolution.
- `RestorePostAction` provides the standard restore action ID, configured target selection, overridable fallback when `files` is absent or blank, and per-target execution. Configured patterns with no matches fail; workloads implement applicability and restoration.
- `AddReferencePostAction<TReference>` provides the standard add-reference action ID, argument validation,
  `targetFiles` selection, a virtual discovery fallback only when `targetFiles` is absent or blank, and
  stop-on-first-failure processing. Explicit patterns that match no generated files fail rather than discovering
  another target, and duplicate target paths are processed once. Workloads derive their own `PostActionReference`
  subtype to receive additional post-action arguments as typed properties, then register reference-type/handler
  pairs during construction using `RegisterReferenceHandlers`. The base class defines no reference types. Matching
  is case-insensitive, and unregistered types report an unsupported-reference error. Type-specific reporting and
  project-reference rename resolution belong to the workload handlers.
- `PostActionContext.Reporter` uses the shared `IFunctionsReporter` contract and `FunctionsReportSeverity` enum, also used for project host-run reporting. The CLI writes workload post-action status as a hint and log lines at Info, Warning, or Error severity through the interaction service; Info lines are written as plain text.
- Workload processors retain their registering workload's identity for diagnostics, but do not need to register or
  own an `IProjectStack`. Each implements synchronous, side-effect-free `CanProcess(PostActionSelectionContext)`.
  The CLI-owned immutable context exposes the selected template's trimmed `Stack` and `Language` tags, preserving
  casing. Processors explicitly choose supported values and aliases; installed stack services are not consulted.
  Processors that own an `IProjectStack` can use `context.IsCompatibleWith(stack)` to match its stack ID, languages,
  and aliases.
- Core processors always take precedence, regardless of registration order, without evaluating workload predicates for a shadowed ID. Workload processors sharing an otherwise-unclaimed ID are grouped behind one engine adapter. The adapter evaluates every candidate's predicate before executing any processor.
- Exactly one workload registration must accept the context. Missing/blank tags are passed as empty strings for workload predicates to reject; no eligible processor and ambiguous matches fail with a diagnostic and manual instructions rather than a registration-order fallback. Conflicts identify the contributing workloads and processor types; repeated registration of the same eligible instance also conflicts. Predicate overlap is detected at dispatch, not registration. A heterogeneous template without one matching stack/language pair does not select an arbitrary workload. This precedence policy is not a security sandbox against workloads modifying the shared service collection.
- A `false` execution result reports failure without trying another processor after potential side effects. Unexpected predicate and execution exceptions propagate, as does cancellation.
- When no processor is found, or a processor returns `false`, the dispatcher reports the failure with the action's description and manual instructions, if any. A failure remains in the aggregate status; `continueOnError` controls whether later actions run.
- Dry runs list the actions that would run without evaluating predicates or executing processors.
- `ProcessStartPostActionProcessor` handles the 'Run script' action (`3A7C4B45-1F5D-4A30-959A-51B88E82B5D2`), ported from the .NET SDK. It supports the `executable`, `args`, `redirectStandardOutput` and `redirectStandardError` arguments. The executable resolves from the output directory first, then `PATH`, and runs with the output directory as its working directory. Output streams are redirected unless set to `"false"`, and are shown only when the command fails. A nonzero exit fails the action.
  On Windows, as with `dotnet new`, a bare name such as `npm` does not find `npm.cmd`. Even `npm.cmd` on `PATH` can run with incorrect script-relative paths, so use its full path or set `executable` to `cmd.exe` and `args` to `/d /c npm ...`. A `.cmd` file in the output directory resolves by its exact filename, including the extension.
- The dispatcher authorizes every 'Run script' action, whichever processor handles it, using `AllowRunScripts`: `Yes` runs it, `No` declines it, and `Prompt` shows the description and exact command before asking. `Prompt` also declines safely when no interactive console is available. Without an explicit policy, it prompts on interactive consoles and declines otherwise. A declined action shows its manual instructions and command, and contributes `Cancelled` rather than `Failure`. This consent check is not a sandbox.

The .NET stack workload supplies the standard NuGet restore processor (`210D431B-A78B-4D2F-B762-4ED3E3EA9025`),
declared by its bundled project template. Its `files` argument matches source paths with `dotnet new` semantics;
primary outputs are used only when `files` is absent or blank. It also supplies the add-reference processor
(`B17581D1-C5C9-4489-8F0A-004BE667B814`), declared by its bundled trigger templates, which runs `dotnet add` with
`dotnet new` target discovery. The dispatcher runs during `func init` and, after creating the item, during `func new`.
See [workload authoring](../building-a-workload.md#template-post-actions) for registration, context, reporting, and lifetime details. No `--allow-scripts` option exists yet.

<a id="non-force-init"></a>

## `func init`

`func init` uses the Template Engine when applicable project templates are discovered. The existing Stack initializer continues to serve when no applicable template exists. `InitCommand` parses the request, validates the stack and language against the installed stack descriptors before any route writes, and routes it; `TemplatedInitHandler` owns template creation and the adoption and repair of existing projects; `LegacyInitCommand` owns the existing Stack scaffolding. Template selection uses the template language tag that `TemplateLanguage` maps from the stack's canonical language ID. Initialization fails when candidates exist but no unique `func-{stack}` default is available.

The transitional grammar is `func init <path> [template options]`: an explicit path precedes template and Stack options, based on the original token order. A path after any such option is rejected, whether the option is template-only, Stack-registered, Boolean, or value-taking.

Public parsing is route-neutral for Stack-contributed syntax. Stack options appear in help, but their typed validation runs only on the route that consumes them, so a Stack option cannot reject syntax that the selected template authors differently:

- The template route binds every alias the selected template authors in `func.host.json` according to that template's native parameter definitions, including spellings a Stack also registers. Stack-only aliases the template does not author, and a native parameter assigned more than once, are rejected.
- The existing Stack route parses the same tokens against the Stack's typed options before any change.
- Adoption and repair create no project content; they reject template and Stack options, including registered Stack options, before prompting or writing.

On the template route, creation proceeds in this order: constraint evaluation, Template Engine dry run, destination preparation, the `.func/config.json` write (including attributes), native Template Engine creation, post-action dispatch using the same templater and selected template, a cancellation check, Stack setup through `IProjectInitializer.ConfigureProjectAsync`, another cancellation check, then success. The CLI owns `.func/`. After the dry run, `func init` checks each planned output path as written against the project folder (`.` and `..` segments, with either path separator); if a path is under `.func/` (in any letter case) or outside the folder, `func init` exits 1 and asks the user to report this to the template author, even with `--force`, before destination preparation, cleanup, or the `.func/config.json` write. The check does not follow links or junctions or resolve Windows short names such as `FUNC~1`; limiting where templates can write, for `func init` and `func new` together, is a follow-up. Preflight never executes post-actions. Adoption, configuration repair, and Stack scaffolding do not dispatch template post-actions. A declined run-script action does not fail initialization. A failed or unsupported post-action status still runs Stack setup, then exits 1 without reporting initialization success; generated files and config remain, and diagnostics direct the user to any manual instructions rather than destructive reinitialization. If Stack setup also fails, both failures are reported. Unexpected processor exceptions and cancellation propagate without running Stack setup or falling back to Stack scaffolding. If Stack setup fails or is cancelled, completed post-action effects remain.

The Stack scaffolding route also writes the config before `InitializeAsync`, and both routes write it only through `IProjectStackConfiguration`. Writing the config first marks the folder as a project, so another `func init` there stops unless it passes `--force`. If the config can't be saved, `func init` exits 1 before any project file is created. If creation or Stack setup fails, the config stays and the folder may hold a partly created project: `func init` exits 1, names what failed, and says to start over with `--force`, which deletes everything in the folder except `.git`. If the project folder can't be created or cleared, `func init` exits 1 without writing a new config. Exceptions that escape CLI-owned operations reach the CLI's unexpected-error handling; Template Engine generation failures come back as a failed result. #6022 tracks keeping the old content until the new project is created. Cancellation after creation does not remove created files or fall back to Stack scaffolding. Without `--force`, if a file the template would write appears after the dry run, creation stops before writing any template file; the config stays, so a retry needs `--force`. With `--force`, the template overwrites that file. An unrelated new file does not cause this conflict.

The proposed template-based path for creating a project for a selected Stack and language is:

1. Parse the existing `func init` options and inspect the destination.
2. Preserve existing project adoption and configuration-repair behavior without running a project template.
3. For new scaffolding, resolve the Stack, language, and contributed options before any destructive change.
4. Find the default installed project template; validate parameters and selected content.
5. Render privately and combine the output with required Stack and CLI configuration.
6. Validate the complete intended project and authorized file effects, then write the generated files and save the required configuration last.
7. Report actual changes and failures, including any partial effects.

Without `--force`, an occupied directory that is **not** already a Functions project may retain safe existing scaffold files. Write missing files without overwriting preserved content, and fail if the combined result cannot form a valid project. A complete existing Functions project is not silently reinitialized. Adoption and repair preserve unrelated configuration keys and the existing single-language omission behavior.

Diagnose readable malformed CLI configuration without force. Explicit force may authorize regeneration only after the remaining validation succeeds. Unreadable or unsafe configuration is not treated as replaceable malformed content, and force does not bypass that distinction.

`--force` authorizes only the specified operation after validation and the existing confirmation policy. Cleanup preserves the `.git` entry by name, whether it is a directory or a pointer file for a Git worktree or submodule, without reading or following that entry. A failed required configuration write must return failure rather than report success.

## `func new`

`func new` skips first-run setup. It resolves the target as an initialized Functions project and fails without
initializing or modifying an unrecognized project. `--list` remains temporarily unavailable.

The implemented `func new` path adds a function to an existing, initialized Functions project. It uses
`project.Language`, or the stack's language when the project language is null and that stack declares exactly one
supported language. If no effective language is known, it fails without selecting a template.

The command surface is `func new [template] [path]` with `--template`/`-t`, `--name`, `--force`, `--non-interactive`,
`--list`, and `--format`; it has no `--path`, `--output`, or public dry-run. The positional template and `--template`
are equivalent; when both are given they must name the same template. A token that looks like a path (`.`, `..`,
rooted, or containing a separator) or starts with `-` is never read as the template, so `func new ./app` still sets
only the path; a bare project name must follow a template (`func new httptrigger app`). It validates `--format` before
discovery or writes. Supported formats are `plain` and `json`; listing remains unavailable.

Creation proceeds as follows:

1. Resolve the project and effective language, then discover installed item templates using native item-type and
   language filters.
2. Match the template reference against eligible identities before short names; otherwise prompt with stable, unique
   display labels when interactive prompting is available. Without a template and without prompting (`--non-interactive`,
   JSON output, or no terminal), fail and list the available templates with an example such as `func new httptrigger`.
3. Bind template-owned options with `TemplateArgumentBinder`, reject unrecognized tokens (an unrecognized option lists
   the selected template's options), and require a nonblank
   function name. Blank interactive input is prompted again. The binder rejects an empty or whitespace value for a
   choice parameter unless the template lists that choice, because the Template Engine would accept it; when preflight
   rejects a choice value, the error lists the template's valid values.
4. Run native template dry-run preflight before creation. Without `--force`, any existing item-template output blocks
   creation. With `--force`, only files the item template changes may be overwritten; the project directory is never
   cleared.
5. Write the generated files using the selected template, dispatch post actions, and report generated files. A failed,
   unsupported, or throwing action leaves those files intact and returns exit code 1 in either output mode; cancellation
   still stops the command.

An exact-identity failure cannot fall back to a sibling. Malformed template host metadata is reported as a discovery
failure. `func new` does not write `func init` configuration or acquire packages during discovery.

<a id="func-new-json"></a>
### `func new` JSON output

`--format json` writes exactly one JSON document to stdout, using the snake_case keys and lowercase status values of
`func setup` and `func start` JSON. After file creation it contains `success`, `exit_code`, `error` (failures only),
`template` (identity), `name`, `language`, `output_path`, `files` (template-relative paths), and `post_action_status`.
`post_action_status` is a single value: `success` when every action succeeds or there are none; `failure` when any
action fails, is unsupported, or throws, even if others were declined; otherwise `cancelled`. Any status other than
`success` produces `success: false`, exit code 1, `error`, and the created-file list. A failure before creation instead
returns only `success: false`, `exit_code`, and `error`. `error` is the one-line diagnostic also written to stderr.

Dispatcher progress, descriptions, manual instructions, and diagnostics go to stderr in JSON mode. Workload processors'
reporter output, including subprocess output such as `dotnet add package`, is currently **discarded**, not redirected.
Four post-action dependencies remain:

- **Output visibility (#6002):** `WorkloadPostActionProcessor` must accept and forward an `IFunctionsReporter`; `func
  new` can then route that output to stderr in JSON mode.
- **Per-action results (#6002/#6008):** the stack currently returns only a combined status; JSON cannot yet describe
  each action's outcome or name the action that threw.
- **Allow/deny/prompt (#5963):** the dispatcher still has a policy TODO. This command adds no confirmation policy; JSON
  disables template/name prompts, but does not implement post-action approval.
- **Run-script policy (#6011):** once the dispatcher accepts `AllowRunScripts`, JSON mode should pass
  `AllowRunScripts.No` so run-script actions never prompt.

## Filesystem and failure behavior

The following describes the proposed template-based flow, not guarantees of the current discovery foundation or existing initializers.

The CLI owns destination safety. Before writing generated files, it validates relative paths, path aliases, ancestor links, collisions, originals, and the exact authorized force-deletion scope. A replace or append operation must check that its original has not changed, even when force was requested. Verify these write and overwrite checks on each supported operating system; an ordinary move operation is not automatically a safe guarded replacement.

Parsing and validation do not create the destination or perform force cleanup. Immediately before each filesystem effect, recheck the relevant permissions, protected ancestry and expected originals; changed originals fail even with force. Run required Stack follow-up only after its prerequisites succeed, and include follow-up failures in the command outcome and actual-effect report.

Check cancellation before irreversible work and between effects. If writing generated files, saving configuration, running setup, or cleaning up fails after some changes, report the completed and remaining or uncertain effects. Do not claim all-or-nothing rollback. Distinguish cleanup failures from successful generation.

Report files created, modified, deleted, skipped, and
preserved. When non-force initialization retains existing
scaffold files, identify those files in the command result.
Do not report planned output as completed changes.

<a id="workload-registration"></a>

## Content and workload ownership

Workloads are the delivery mechanism for templates. A workload declares an optional `templateRoot` in `workload.json`, a path relative to its package root. Installation persists it and extracts the package payload. The loader resolves the root for each active runtime workload, and the workload template package provider hands those roots to Microsoft.TemplateEngine on every command. Microsoft.TemplateEngine keeps mounting, scanning and caching; func adds no parallel implementation.

One declared root can contain multiple project and item templates. The engine discovers them recursively; the CLI does not prescribe per-template subdirectory names or register each definition separately. The .NET workload packages its project, HTTP, and Timer templates under `content/templates` and declares that path as `templateRoot`; installed-workload discovery resolves and supplies that root to the engine.

Workload templates require no CLI-hive installation or removal step. Install, update and uninstall change the workload inventory, and the next command uses the resulting active roots. Because the roots come from the resolved workload store, they do not depend on `FUNC_CLI_HOME` matching `FUNC_CLI_WORKLOADS_HOME`.

A package can have several owners. Removing or updating one owner must not delete the payload while another owner retains it; final-owner removal allows the physical package and its templates to be removed together. Retention and discovery are separate: only the highest RID-compatible runtime version of each package ID is selected for loading, and only successfully loaded workloads contribute roots. Older versions retained for rollback do not contribute templates while inactive.

`func init` creates a `Templater` and uses these roots without registering content itself; `func new` is intended to do the same. Do not force a full cache rebuild on every command; keep that for repair or troubleshooting.

`templateRoot` is optional, and workloads installed before it was persisted do not expose templates until they are reinstalled or updated. A declared root whose directory is missing is currently skipped silently. The planned integration should report that the templates are unavailable and explain how to repair the workload; it should not show an empty list as success. Discovery should not scan arbitrary folders or download content.

The existing .NET project-template workflow uses its own `dotnet new` hive, which is separate from workload template roots. Keep current Stack initialization working while package producers migrate content to the format expected by the new engine.

### Standalone template packages

[`func templates install/uninstall/update`](package-management.md)
manages independently packaged templates rather than using the historical
`func new` package-management commands.

`TemplateCatalog.ResolvePackageAsync` validates the package ID and feed and
resolves an exact version. `Templater.InstallPackageAsync` takes that resolved
package, calls the managed provider, and returns an explicit
installed/already-installed result; `Templater.UninstallPackageAsync` removes an
installed package by ID. `Templater.UpdatePackagesAsync` selects one or all
managed NuGet packages, repairs missing archives using the recorded version and
source, and checks each package through its managed provider. It uses the
provider's update path only when a newer version is available. The command
renders each result as it arrives, preserving earlier output on cancellation,
and returns a nonzero exit code if any fail; other packages are still processed.
Workload template roots are not updated.
`TemplateNuGetInstallerFactory` replaces the built-in `NuGetInstallerFactory`;
its `IInstaller` / `ISerializableInstaller` implementation downloads through
`TemplateCatalog`, verifies signed archive integrity and package identity/type,
and writes the archive into the managed packages directory. Unsigned archives
are accepted; only the `FuncTemplate` package type is allowed. No .NET SDK,
template-content pre-scan, or separate provenance registry is needed.

Acquisition resolves one feed: `--source`, then `FUNC_CLI_TEMPLATES_SOURCE`,
then nuget.org, without reading `NuGet.Config`, even if it exists. Feed URLs containing userinfo,
query parameters, or fragments are rejected to avoid persisting credentials.
The installer saves `PackageId`, `Version`, and `NuGetSource` in the engine's
`TemplatePackageData.Details`. Deserialization restores remote package identity
and source. Update checks and replacements use this recorded source, regardless
of current feed configuration. Stable packages select stable updates;
prerelease packages include prerelease candidates. This follows the installer's
existing policy, without a command-level prerelease override or check-only mode.

The engine owns registration, storage, and discovery. Replacement follows the
same behavior as `dotnet new install`: it uninstalls the old version before
invoking the installer for its replacement. Version-resolution failures occur
before replacement, but acquisition, verification, or package-type failures
can leave the old package removed. There is no
backup/restore, forced reinstall workaround, or isolated validation engine.
Do not run concurrent template mutations against the same CLI home.

Standalone packages use the func template hive and discovery path. Focused
integration tests qualify cache refresh during install, replacement, and
uninstall without a separate forced rebuild.

For a known NuGet package ID, the CLI command delegates acquisition and lifecycle operations to the engine's built-in managed provider in the same CLI hive. The engine retains and mounts the package archive and discovers its templates. The CLI does not extract package contents into a separate store or require a fixed internal template layout.

Managed-provider changes raise `TemplatePackagesChanged`; the engine refreshes its source list and checks/rebuilds the cache on subsequent discovery. A package can contain multiple templates; one package per authoring repository is the default publishing model, not an engine restriction.

The package-management documentation describes Functions package-type validation, allowed install feeds, source/version UX, and failure handling implemented by the catalog, lifecycle, and command layers.

<a id="normative-authority"></a>

## Scope and compatibility

This document defines the proposed initial contract. Archived task lists are not implementation instructions; the dispositions below describe design targets, not a list of implemented features.

| Historical area | Proposed disposition |
| --- | --- |
| `func new` | Retain item-only scope, explicit `--template`, candidate-specific validation and noninteractive failure; the positional template is supported alongside `--template`. `--path`, `--output`, upward project search and bundle-gated listing are superseded. Public dry-run, lifecycle commands and fallback parameter aliases are deferred. |
| `func init` | Retain existing Stack selection, adoption/repair and configuration behavior. Occupied non-project targets preserve safe files. Public template selection, new noninteractive/dry-run options, template-first UX, a general action framework and removal of working initializers are deferred. |
| Engine integration | Retain host context, engine metadata, native duplicate precedence, func-host aliases and exact invocation. Blanket duplicate-ID rejection, projection-driven conditional evaluation and full-ID widening are superseded. Richer grouping/selection frameworks and authored action plumbing are deferred. |
| Constraints | Native `func-stack` evaluation and shape validation protect init; item filtering is separate. |
| Package lifecycle | `Templater` package operations acquire packages over one feed through a source-aware custom engine installer, with identity/type and archive-integrity checks but no template pre-scan or rollback. The managed provider owns replacement and persistence in the existing hive. Public `func templates install/uninstall/update` commands are shipped. |
| Quickstarts | The `func quickstart` command has been removed. Template-first, multi-project, topology/action and browse proposals are deferred. |
| Umbrella and producer pipeline | Preserve program and producer history, not a requirement to complete all historical changes before the first engine proof. Producer automation remains deferred. |

The historical research reports `docs/research/historical-design-reconciliation.md` and `docs/research/v4-command-behavior-baseline.md` are unavailable in this checkout, as are historical package bytes and artifact-exact parity evidence. Their citations do not establish parity or executed qualification.

## Decisions to finish with the team

- **CLI team:** the smallest command-facing API and object shapes; template group/variant selection and alias policy; supported parameter semantics and token handoff.
- **Template content owners:** approved project/item content for additional Stacks and independently published package-type/feed policy. Let the engine discover definitions within each root/archive rather than prescribing their internal layout.
- **CLI team and release owners:** public activation, force-policy changes, release qualification, and Stack expansion beyond the initial .NET/HTTP slice.

Beyond the initial slice, the CLI team and release owners must settle explicit hidden-ID access, profile/no-bundle policy and additional item-Stack scope, including Go, Java and PowerShell. Until approved, these decisions do not change current public behavior or activate unavailable generation.

Additional Stack support can proceed with representative installed content while those production-content decisions are resolved. Public availability requires the appropriate real content, workload packaging, and qualification.
