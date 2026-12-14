# Workload coordination and CLI/workload compatibility

**Status:** Proposed

**Issue:** [#5413](https://github.com/Azure/azure-functions-core-tools/issues/5413)

**Scope:** Azure Functions CLI v5, the Workload SDK, workload packages, and release coordination

## Summary

The CLI and workloads stay independently versioned. This design lets a
workload say which CLI contract it was built for and which CLI capabilities it
needs, and lets a CLI that can't meet them skip the workload with a clear
message instead of crashing.

**Ships at GA (in RC3):**

- **Contract version.** Workloads already pack as NuGet package type
  `FuncCliWorkload`, and RID implementations as `FuncCliWorkloadRidPackage`.
  The SDK adds version `1.0` to both package types. Authors never set it.
- **Supported list.** The CLI keeps an explicit list of contract versions it
  supports. The GA CLI lists only `1.0`, matched exactly. Any other version is
  incompatible.
- **Required capabilities.** A workload may list CLI capabilities it needs in
  `workload.json`. All must be provided; an unknown ID is unmet. The GA CLI
  provides none.
- **Preview packages.** A package with no contract version was built for a
  preview CLI. If the CLI loads its code, the CLI leaves it out of version
  selection, refuses it at explicit install, and skips it at startup with
  "Run func workload update &lt;id&gt;".
- **Everywhere a version is chosen or loaded.** Install, update, `func setup`,
  host and worker auto-install, RID selection, reuse of an installed copy, and
  startup check the contract version and capabilities. Unpinned requests pick
  the newest compatible version and say when a newer one was skipped.
- **Binary mismatches.** A missing-member or type-load error from workload
  code gets a compatibility message instead of a crash.

There is no minimum CLI version. Compatibility doesn't depend on how a CLI
build's version sorts, so local, CI and release builds behave the same.

**After GA:** capabilities derived by the SDK, capabilities provided by other
workloads, reading only the `.nuspec` before download, a choice between
capabilities and `1.x` contracts for additive changes, and the other items in
[Waits until after GA](#waits-until-after-ga).

Only the [GA scope](#ga-scope) ships at GA. What isn't in RC3 isn't in GA.

## Decisions for review

The last column is the scope of the draft prototype,
[#6245](https://github.com/Azure/azure-functions-core-tools/pull/6245).

| Decision | Question | Recommendation | Why | Other options | What #6245 does |
| --- | --- | --- | --- | --- | --- |
| D1 | How does a workload say which CLI contract it was built for? | A version on its NuGet package type: `FuncCliWorkload` `1.0` and `FuncCliWorkloadRidPackage` `1.0`, written by the SDK. The CLI keeps an explicit list of supported contract versions; GA lists only `1.0`, matched exactly. | The package type already identifies a workload, and a package type version is standard NuGet metadata. Authors can't set it wrong. The CLI reads it from the `.nuspec` at install and from the installed `.nuspec` at startup. It doesn't depend on version ordering, so dev, CI and release builds need no special handling. | A minimum CLI version in `workload.json` (an earlier draft of this design): it depends on how prerelease, dev and CI versions sort, and needs a version step at GA. The Abstractions assembly version: previews can share one assembly version. No declaration: keeps the RC1 crash. | Reads the package type version at install and startup, lists `1.0`, and refuses any other version. The SDK writes `1.0`. |
| D2 | Which paths pick the newest compatible version? | Unpinned install and update, `func setup`, host and worker auto-install, and RID selection. Pinned versions stay exact. Updates never downgrade. Say when a newer version was skipped. | Users get a working version instead of an error. Pinned requests still fail, so nobody gets a version they didn't ask for. | Fail instead of falling back. Fall back only in `func workload install`. | Falls back on all these paths, skips a newer version with an unknown manifest schema, and checks an installed copy before reusing it. |
| D3 | Which errors after load become compatibility errors? | Missing-member and type-load errors raised from workload code (`MissingMethodException`, `MissingFieldException`, `TypeLoadException`). Other errors keep today's behavior. | The RC1 Node failure happens after load. Unrelated failures must keep their meaning. | Reclassify every error after load. Change nothing, which keeps the RC1 crash. | Matches the wider family (`MissingMemberException`, `TypeLoadException`, `ReflectionTypeLoadException`), but reports a compatibility error only when a workload assembly is on the stack. Otherwise it keeps the unexpected-error message and adds a hint. |
| D4 | What does startup read? | The installed `.nuspec` and `workload.json` of each installed version that can run on this machine, before it picks the live version. No package scan, no network. Skip only the workload that fails. Warnings go to stderr. | An installation can outlive the CLI that checked it. The workload store keeps each package's `.nuspec`, including packages installed by earlier CLIs. | Query the package source at startup. Trust the install-time check only. Record the contract version at install (not needed, because the `.nuspec` is kept). | Same. Startup cost is measured against vnext with 20-run medians of `func --version` and `func workload list`. |
| D5 | Keep `requiredCapabilities`? | Yes, as built: optional, all must be provided, and an unknown ID is unmet. The GA CLI provides none. | Additive CLI features can be required without a new contract version. Adding the field after GA would let GA CLIs ignore a safety requirement. | Leave capabilities out and use only contract versions. Add the field later in a new manifest schema. | Implemented. `CliCapabilities.Supported` is empty, so any listed capability is unmet. |
| D6 | What happens to packages with no contract version (preview packages)? | NuGet reads a missing package type version as `0.0`. If the CLI loads the package's code (`kind: workload`), leave it out of version selection, refuse it at explicit install, and skip it at startup with "Run func workload update &lt;id&gt;". `func workload list` shows why; update and uninstall still work on it. Content-only packages keep today's checks. | Packages built before the contract version existed (the RC1 and RC2 stacks) were built for a preview API. Treating them as `1.0` would let them load on a CLI whose API changed, which is the RC1 + #6224 crash. One command replaces them. Content packages, such as the current host and worker packages, load no code into the CLI. | Treat no version as `1.0`. Refuse content packages without a version too, which would strand the current host and worker packages. | Implemented as recommended. |
| D7 | What are the rules for changing the contract? | Contract `1.0` freezes at GA. After GA, a breaking change is a new major version (`2.0`), and a later CLI may list both `1.0` and `2.0`. Dropping a supported version from the CLI is itself breaking: it needs a new CLI major version or a published deprecation window. Additive changes use a capability. Publish a workload that needs contract N or capability X only after a CLI that has it is released. | Exact matching makes every supported version an explicit promise. Workloads built for an older contract keep working on every CLI that still lists it. | Range matching (`1.x` accepts `1.0` through `1.9`): this needs a rule for what a minor version means; it can be added after GA, because the GA CLI's exact list already refuses unknown versions. | Lists only `1.0`. The rules are a release and review process, not code. |

## Current state and motivation

The CLI and workloads are released independently. A newer workload can depend
on an API that an older CLI does not have. An older workload can also depend
on an API that a newer CLI changed. Today nothing tells the CLI either fact
before it loads the workload's code.

### Proof case: RC1 CLI with the #6224 Node workload

[#6224](https://github.com/Azure/azure-functions-core-tools/pull/6224)
adds members to `IFunctionsReporter` in the shared Abstractions assembly, and
the Node workload built from it calls them during npm restore. #6224 is still
open and its API may change; the case shows the failure mode, and nothing in
the GA scope depends on it. With the released RC1 CLI
(`5.0.0-rc.1+693303ea6fd7159b1dcc82e940df8be9a90c4a81`):

| Step | Result |
| --- | --- |
| `func workload install` (Node built from #6224) | Succeeds; nothing says the package needs a newer CLI |
| `func workload list --all-versions --format json` | Exit 0; the new Node version is reported as `"loaded": true` |
| `func init --stack node --language javascript` | Exit 1 after project generation starts: `System.MissingMethodException: Attempted to access a missing method.` in `NodeRestorePostActionProcessor.RestoreAsync` |
| Same `init` with the previous Node workload | Exit 0 |

Workloads share the CLI's copy of the contract assemblies
(`src/Func/Workloads/Loading/WorkloadLoadContext.cs`), so packing a newer
Abstractions into the workload can't fix it. The failure surfaces as an
unexplained crash in the middle of a command, after files were written.

Assembly versions can't carry this information reliably: several previews can
share one Abstractions assembly version despite different APIs. The contract
version is set by the SDK, so it doesn't depend on an assembly version or on
the CLI's own version string.

## Goals and non-goals

**Goals**

- (GA) Let a workload declare the contract version and CLI capabilities it
  needs, and skip it with a clear message on a CLI that can't meet them.
- (GA) Respect explicit version pins. For implicit selections, choose the
  newest compatible version and report incompatible newer versions that were
  skipped.
- (GA) Explain missing-member and type-load failures raised from workload
  code. Leave other errors unchanged.
- (GA) Keep workload inventory, update and uninstall available for workloads
  that can't be loaded.
- (After GA) Warn about differing Abstractions references, let workloads
  advertise optional behavior, and check it per operation.

**Non-goals**

- Updating workloads in the background or downgrading the CLI.
- Treating a metadata declaration as proof that the workload behaves
  correctly.

## Contract version

### Declaration

The contract version is the version of the NuGet package type, in the
package's `.nuspec`:

```xml
<packageTypes>
  <packageType name="FuncCliWorkload" version="1.0" />
</packageTypes>
```

RID implementation packages use `FuncCliWorkloadRidPackage` with the same
version. The SDK writes the version for every package it packs; authors never
set it. A package without a version attribute reads as `0.0` (no contract
version).

The contract covers everything a workload relies on in the CLI: the
Abstractions API, the manifest format, and the CLI behavior the workload
calls. Within one contract version, the CLI changes only compatibly.

### What the CLI accepts

The CLI keeps an explicit list of supported contract versions. The GA CLI
lists only `1.0`. Matching is exact: `1.0` and `1.0.0` are the same version;
`1.1` and `2.0` are not `1.0`.

| Package | Contract version | Result |
| --- | --- | --- |
| Any kind | Listed (`1.0`) | Compatible, if its required capabilities are met |
| Any kind | Not listed, not `0.0` (for example `1.1` or `2.0`) | Incompatible: needs a newer CLI |
| `kind: workload` (code loaded into the CLI) | `0.0` | Preview package (D6) |
| `content`, `meta` or `rid-pointer` | `0.0` | Today's checks; compatible |

A RID pointer and the RID package it selects are each checked. The kind that
decides whether a package is a preview package is the kind of the package
whose code the CLI would load.

### Where it's read

- **Install and update:** from the `.nuspec` of each candidate package, before
  anything is copied. The CLI already reads the package types there to
  recognize workload packages.
- **Startup:** from the installed `.nuspec`. The workload store keeps each
  package's `.nuspec`, including packages installed by earlier CLIs, so no
  install-time record and no network access are needed.

Released RC1 and RC2 match package types by name only and ignore the version
(`src/Func/Workloads/Install/WorkloadPackageInspector.cs`), so they keep
installing versioned content packages such as the host and workers. They
refuse CLI-loaded workloads because those use the v2 manifest
([Manifest](#manifest)).

## Required capabilities

`requiredCapabilities` (optional) lists CLI capabilities the workload needs,
as stable, lowercase, versioned identifiers: dot- or hyphen-separated
lowercase letters and digits ending in a version segment such as `.v1` (for
example, `functions-reporter.raw-writers.v1` if a contract like #6224's
ships). All listed capabilities must be provided; an identifier the CLI
doesn't know is unmet. Malformed or duplicate entries are rejected.

The GA CLI provides no capabilities (`CliCapabilities.Supported` is empty),
so a workload that lists any capability is refused by the GA CLI. A later CLI
that adds a behavior compatibly also adds its capability ID, and workloads
that need the behavior list it (D7).

`requiredCapabilities` is distinct from capabilities a workload *provides*
(after GA): provided capabilities are checked per operation, while an unmet
required capability makes the whole package incompatible.

## Manifest

`workload.json` keeps two schemas:

- **v1** (`https://aka.ms/func-workloads/package/v1/schema.json`): today's
  manifest.
- **v2** (`https://aka.ms/func-workloads/package/v2/schema.json`): v1 plus
  optional `requiredCapabilities`.

The SDK always writes v2 for `kind: workload`, with or without required
capabilities. Released RC1 and RC2 reject the v2 schema at install, so they
can't install a workload built for contract `1.0`. Other kinds stay v1 unless
they list required capabilities.

For illustration, a CLI-loaded workload that needs one capability:

```json
{
  "$schema": "https://aka.ms/func-workloads/package/v2/schema.json",
  "kind": "workload",
  "entryPoint": {
    "assemblyPath": "Example.Workload.dll",
    "type": "Example.Workload"
  },
  "requiredCapabilities": [
    "functions-reporter.raw-writers.v1"
  ]
}
```

The capability name is an example, not a capability any CLI provides.

**This supersedes two statements in
[workload-package-layout.md](workload-package-layout.md)** ("Forward
compatibility" and the note that capability lists are absent from
`workload.json`):

- `workload.json` can list the CLI capabilities a workload *requires*.
  Capabilities a workload *provides* stay out of the manifest until after GA.
- A v1-only CLI rejects a v2 manifest at install. It doesn't re-read the
  manifest at load, so it loads a v2 workload that a newer CLI already put in
  the same store, without checking it.

#6245 updates workload-package-layout.md, [workload-spec.md](workload-spec.md)
and the workload authoring guide in the same change.

`workload.json` and the `.nuspec` package type are authoritative. NuGet tags
may be discovery hints but don't authorize installation. Don't use NuGet
dependencies to install a second copy of an assembly the CLI already supplies,
such as Abstractions.

## Where it's checked

### Version selection

For install, update or setup without an explicit version, enumerate available
versions in descending NuGet version order within any profile, dependency
range or channel constraints. Check candidates until the newest compatible
version is found. Compatible means: a listed contract version (or a content
package without one), required capabilities met, a manifest schema this CLI
supports, and a valid package structure. Preview packages that load code are
never selected. Report the newer version that was skipped and why.

The same rule covers versions the CLI picks itself:

- `func setup`, within the dependency's range and channel.
- Host and worker auto-install during `func run`, within the profile range.
  An explicit `--host-version` stays exact.
- RID selection and RID-pointer updates (never a downgrade).
- An installed copy that is about to be reused is checked again.

An explicit version selects only that version. If it's incompatible, the
request fails with the reason and changes nothing; it never falls back.
`--force` reinstalls but never bypasses the check. Updates never downgrade:
if no compatible version is newer than the installed one, the installation
stays as it is and the command says why. A local package file is checked the
same way as a pinned version.

With `func run --offline`, auto-install downloads nothing. If no compatible
host or worker is installed, the command fails and says `--offline` prevented
the install.

### Startup

Startup reads the installed `.nuspec` and `workload.json` of each installed
version that can run on this machine (the current runtime identifier), before
it picks the live version of each package. It doesn't scan package archives,
contact package sources, or run workload code. If no installed version of a
package is usable, that workload is skipped with a warning on stderr; other
workloads keep working. When an older installed version is compatible, it
loads without a startup warning, and `func workload list` explains the skipped
version.

A manifest or `.nuspec` that can't be read right now (for example, because it
is locked) keeps today's loading behavior rather than being called
incompatible. A damaged one is skipped with reinstall guidance.

### Errors after load

A missing-member or type-load error raised from workload code while loading,
during `Configure`, or later (for example, the #6224 post-action) names the
workload, states the running CLI version, and suggests updating the CLI or
installing a compatible workload version (D3). The original exception stays in
`--verbose` output. This also covers a workload whose contract version matches
but whose code still calls an API the running CLI lacks.

### Inventory

`func workload list` shows skipped workloads in the default and
`--all-versions` views marked `(incompatible)` or `(preview)`, with the reason.
The JSON output adds an `incompatibleReason` field and keeps stdout valid JSON.
Incompatible rows are never reported as loaded. Update and uninstall work on
every installed workload, including skipped ones.

## Preview packages

A package whose CLI-loaded code has no contract version (D6):

- is never chosen by version selection, so an unpinned install or update
  takes the newest version with a listed contract;
- is refused at explicit install, with the newest compatible version named;
- is skipped at startup with "Run func workload update &lt;id&gt;";
- is shown by `func workload list` with the reason;
- can still be updated or uninstalled.

`func workload update <id>` replaces it with the newest compatible version.
After a user updates the CLI, `func workload update` replaces every preview
workload in one step. The release notes say so.

Users switching to an older preview CLI must first delete the CLI workload
store (at its configured location if a custom path is in use), then reinstall
workloads for that CLI. At the transition to stable releases, preview users
should do the same so they start with packages built for the stable contract.
This is a clean reinstall, not an attempt to keep preview workload state
across CLI versions.

## Messages

Examples use Python, a CLI that supports contract `1.0`, version `1.1.0` built
for an unsupported contract or a missing capability, and `1.0.0` as the
newest compatible version.

| Situation | Message |
| --- | --- |
| A newer version was skipped during install, update or setup | Python 1.1.0 needs a newer Azure Functions CLI. Installed 1.0.0, the newest version this CLI supports. Update the CLI to get 1.1.0. |
| An explicit version is refused | Python 1.1.0 needs a newer Azure Functions CLI. Update the CLI, or install 1.0.0, the newest version this CLI supports. |
| An explicit version needs a missing capability | Python 1.1.0 needs the CLI capability 'functions-reporter.raw-writers.v1', which this Azure Functions CLI doesn't provide. Install 1.0.0, the newest version this CLI supports. |
| An explicit version is a preview package | Python 1.0.0-rc.2 was built for a preview CLI. Install 1.0.0, the newest version this CLI supports. |
| No version on the source is compatible | Python 1.1.0 needs a newer Azure Functions CLI, and no version of Python on the package source works with this CLI. Update the CLI. |
| A preview package is installed (startup) | Python 1.0.0-rc.2 was built for a preview CLI. Run func workload update python. |
| An installed version needs a newer CLI (startup) | Python 1.1.0 needs a newer Azure Functions CLI. Update the CLI, or install a version this CLI supports. |

A missing capability never promises that updating the CLI fixes it: no CLI is
known to provide a capability until one ships it. When no version is found at
all, the message says whether only prerelease versions exist (and only then
suggests `--prerelease`) or no workload with that name is on the package
source. When the package source can't be reached, the message says to check
the network or proxy and the `--source` value, then try again.

## Release and change rules

### Publishing rule

Publish a workload that needs contract N or capability X only after a CLI that
has it is released. At GA this is a manual step in each workload's release
checklist; after GA the workload release pipeline can check it.

### Breaking changes

- Contract `1.0` freezes at GA.
- After GA, a breaking change to anything the contract covers is a new major
  version (`2.0`). A CLI may list several versions, such as `1.0` and `2.0`.
- Dropping a supported version from the CLI is itself a breaking change. It
  needs a new CLI major version or a published deprecation window.
- Additive changes use a capability. Whether they may also use a `1.x`
  contract is decided after GA; the GA rule allows both, because the GA CLI
  refuses every version it doesn't list.

Packages packed for RC3 already declare `1.0`, so a change between RC3 and GA
that breaks them must be avoided, or those packages must be republished.

### Merge order

Merge #6256 (post-action outputs as `IDirectory`/`IFile`) before #6245, or
accept that dev and CI builds between the two merges are not protected.
#6256 changes the post-action API that the stacks call. A build with #6245 but
without #6256 lists `1.0` but lacks that API, so it would accept stacks built
after #6256 and fail at the post action. Merging #6256 first means every
build that lists `1.0` has the API that `1.0` ships with.

### Release order

**RC3:**

1. Publish the RC3 CLI.
2. Publish the RC3 stacks: v2 manifests, contract `1.0`.
3. The RC3 release notes tell RC1 and RC2 users to update the CLI before they
   install or update stacks, and tell everyone to run `func workload update`
   after updating the CLI to replace preview workloads.

**GA:** publish the GA CLI, smoke-test it with all six stacks, then publish
the stacks. The workload release owner confirms the publishing rule before
each workload release. No version step is needed: the GA CLI and the GA stacks
agree on contract `1.0`, whatever version a CLI build reports.

**GA sign-off pairs.** Test the shared store with released or
release-candidate builds, and record the versions and results:

| CLI | Stacks | Expected |
| --- | --- | --- |
| RC2 | RC3 stacks (v2, contract `1.0`) | Install and update fail with the unsupported-schema error; a pinned RC2 stack still installs |
| RC3 | RC2 stacks (no contract version) | Explicit install is refused; installed ones are skipped at startup with "Run func workload update"; after the update, `func init`, `func new` and `func run` work |
| RC3 | RC3 stacks | Install, `func init`, `func new` and `func run` work |
| GA | RC3 and GA stacks | Same as RC3 |
| GA | A stack built for contract `2.0` | Refused at install with the update-the-CLI message; an unpinned install takes the newest `1.0` version |
| RC3, then GA, then RC3, one shared store | RC3 stacks | `func workload list` after each switch shows the same entries; nothing is lost |

Stable-to-stable upgrade and downgrade (N, N+1, N) is tested the same way
after the first stable release.

### Known limitation: CLIs released without the check

RC1 and RC2 can't learn a new rule from a package. RC3 has the same
limitation if #6245 misses it, which is why the check must ship in RC3.

- RC1 and RC2 refuse a v2 workload at install, update and auto-install with
  the unsupported-schema error: "The schema
  'https://aka.ms/func-workloads/package/v2/schema.json' declared by manifest
  '...\workload.json' is not supported. ... Check for spelling or try updating
  the CLI to the latest version." They don't fall back to an older version.
  Users update the CLI or pin an older workload version.
- If a newer CLI installed a v2 workload into the same store, RC1 and RC2 list
  and load it without checking it. If it calls an API they lack, it fails at
  runtime with today's missing-method error.
- They install versioned content packages as before, because they ignore the
  package type version.

This design doesn't retrofit the check into a shipped CLI.

## Example: an OS-assigned host port

[#5881](https://github.com/Azure/azure-functions-core-tools/pull/5881)
shipped `func run --port 0`. Starting with host workload `4.1055.100-rc.1`,
the host reports the bound address in a `HostListening` event, and the CLI
uses it in plain, JSON and dashboard output and never advertises `:0`. The
release notes document the minimum host version; the CLI doesn't check host
support before launching.

After GA, the host could advertise a provided capability such as
`host.bound-address-reporting.v1`, and for `--port 0` the CLI would check the
selected host for it before launch, with a clear error for an older host or a
local host build without metadata. As a #5881
follow-up, the CLI should also fail within a bounded time and clean up the
host if the event is invalid or never arrives. Neither is part of the GA
scope.

## GA scope

The RC1 + #6224 case above must not be possible with the GA CLI. #6224's
member names and the `functions-reporter.raw-writers.v1` identifier are
examples; no GA item depends on #6224 merging.

### Ships by GA

1. **Contract version.** The SDK writes `FuncCliWorkload` `1.0` and
   `FuncCliWorkloadRidPackage` `1.0`. The CLI lists `1.0` and reads the
   version from the `.nuspec` (D1).
2. **Required capabilities.** `requiredCapabilities` in the v2 manifest,
   optional, all required, unknown IDs unmet. The SDK writes it from
   `WorkloadRequiredCapability` and always writes v2 for `kind: workload`
   (D5).
3. **Checked wherever a version is chosen or reused.** Install, update,
   `func setup`, host and worker auto-install, RID selection and reuse of an
   installed copy check each package before they copy it, pick the newest
   compatible version for unpinned requests, and say when a newer one was
   skipped (D2).
4. **Checked before load.** Startup reads the installed `.nuspec` and
   manifest locally and skips only the workload that fails (D4).
5. **Preview packages.** CLI-loaded packages with no contract version are
   excluded, refused and skipped with the update command (D6).
6. **Binary mismatches get a compatibility message** (D3).
7. **`func workload list` shows why** a workload was skipped, in text and
   JSON.
8. **Messages** as in [Messages](#messages), including the prerelease and
   unreachable-source messages.
9. **Release steps:** the publishing rule in each workload's release
   checklist, the RC3 release order, and the release notes.
10. **Docs:** [workload-spec.md](workload-spec.md),
    [workload-package-layout.md](workload-package-layout.md) and the
    workload authoring guide describe the package type with its version and
    `requiredCapabilities`.

### Waits until after GA

| Deferred | Why it can wait |
| --- | --- |
| Capabilities derived by the SDK from the APIs a workload uses | Authors list the few capabilities they need; the GA CLI provides none |
| Capabilities provided by other workloads (for example, a host) | The GA check covers the CLI's own capabilities |
| Reading only the `.nuspec` before download | Optimization; the full package is checked today, before anything is copied |
| Whether additive changes may also use a `1.x` contract | The GA CLI's exact list refuses unknown versions, so either rule can be chosen later |
| Abstractions assembly-reference warnings at install, update and prune | Diagnostic only; the contract version and capabilities are the enforcement |
| Verbose detail and recovery guidance for other assembly-loading failures | Missing-member and type-load errors, the RC1 failure mode, already get them at GA |
| Provided capabilities and an up-front `--port 0` host check | #5881 shipped with a documented minimum host version |
| A bounded failure when the host's `HostListening` event is missing or invalid (#5881 follow-up) | The shipped host reports its address |
| Meta-package member selection and per-member checks | No install path installs meta-package members at GA |
| Release-pipeline check of the publishing rule | A manual release-checklist step covers it at GA |
| Lazy per-command loading and transactional `Configure` rollback (#4948) | The startup check keeps known-incompatible code from running |

## Acceptance criteria

"Checked by" names the #6245 test classes, a real run, or a release step.

| Scenario | Expected outcome | When | Checked by |
| --- | --- | --- | --- |
| A workload package declares contract `1.0` | Install and load it | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests`; real run |
| A workload package declares `1.1` or `2.0` | Refuse it at install for any kind; skip it in implicit selection; skip it at startup | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests`, `CliHostFactoryTests`; real run |
| A CLI-loaded workload has no contract version | Leave it out of selection, refuse an explicit install, skip it at startup with "Run func workload update &lt;id&gt;"; list shows why; update replaces it and uninstall removes it | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests`, `CliHostFactoryTests`, `WorkloadListCommandTests`; real run |
| A content, meta or RID-pointer package has no contract version | Install and load as before | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests` |
| The SDK packs a workload | The `.nuspec` declares `FuncCliWorkload` `1.0` (`FuncCliWorkloadRidPackage` `1.0` for RID packages) and a `kind: workload` manifest is v2 | GA | `WriteWorkloadJsonTests`; real run (pack the six stacks) |
| A workload requires a capability this CLI doesn't provide | Refuse an explicit install without promising that a CLI update fixes it; skip it in implicit selection and at startup | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests` |
| A newer version is incompatible but an older one is compatible | Unpinned install, update (including RID pointers), setup and host/worker auto-install pick the newest compatible version and say a newer one was skipped | GA | `WorkloadInstallerCompatibilityTests`, `SetupRunnerTests`, `HostWorkloadResolverTests` |
| A pinned or forced install, or a local file, is incompatible | Refuse it without changing the installation; `--force` doesn't bypass the check | GA | `WorkloadInstallerCompatibilityTests` |
| An installed copy about to be reused is incompatible | Check it before reuse; don't change ownership | GA | `WorkloadInstallerCompatibilityTests` |
| No candidate is compatible for install, update or setup | Fail, or leave the installation unchanged for update, with the newest candidate's reason | GA | `WorkloadInstallerCompatibilityTests`, `SetupRunnerTests` |
| An update's newest compatible candidate is older than the installed version | Don't downgrade; explain why | GA | `WorkloadInstallerCompatibilityTests` |
| The newest candidate has a manifest schema this CLI doesn't support | Skip it in implicit selection; a pinned request fails | GA | `WorkloadInstallerCompatibilityTests` |
| An unrelated command runs | Startup reads installed `.nuspec` and manifest files for this machine; no package scan or network; only the failing workload is skipped | GA | `CliHostFactoryTests` |
| The only installed version is incompatible and `workload list --format json` runs | The warning goes to stderr; stdout parses as JSON with `incompatibleReason` | GA | `WorkloadListCommandTests`; real run |
| An installed newer version is incompatible beside an older compatible one | Load the compatible version; `workload list` explains the skipped one | GA | `CliHostFactoryTests`, `WorkloadListCommandTests` |
| Workload code throws a missing-member or type-load error while loading, during `Configure`, or later (the RC1 + #6224 case) | Report the workload, the running CLI version and how to recover | GA | `UnexpectedErrorReporterTests`, `CliHostFactoryTests` |
| A workload command fails after loading for another reason | Keep existing error behavior | GA | `UnexpectedErrorReporterTests` |
| A malformed or duplicate required capability | Reject it | GA | `WorkloadMetadataReaderTests`, `WriteWorkloadJsonTests` |
| No version is found, or only prereleases exist | Suggest `--prerelease` only when a prerelease exists | GA | `WorkloadInstallerCatalogTests` |
| The package source can't be reached during install | Say what to check and to retry | GA | `WorkloadInstallCommandTests` |
| `func run --offline` and no compatible host or worker is installed | Download nothing; say `--offline` prevented the install | GA | `HostWorkloadResolverTests` |
| RC1 or RC2 meets a v2 stack on the package source | Install and update fail with the unsupported-schema error; release notes tell users to update the CLI first | GA | GA sign-off pairs |
| A workload needs a contract or capability no released CLI has | Hold the workload until that CLI is released | GA | Manual release-checklist step; pipeline check after GA |
| Stable CLI versions share a workload store | Upgrade and downgrade keep the registry usable | GA | GA sign-off pairs |
| A user switches to an older preview CLI | Document clearing the workload store and reinstalling | GA | Release notes |
| Abstractions references differ at install, update or prune | Warn; don't block or remove | After GA | — |
| A command needs a provided capability | Check only the workload the command will use | After GA | — |
| A host lacks bound-address reporting | Allow fixed ports; reject `--port 0` before launch | After GA | — |

## Open decisions

- **After GA:** whether additive changes may also use a `1.x` contract.
- **After GA:** how capabilities are derived by the SDK and provided by other
  workloads, and how local host builds advertise them.
- **After GA:** how Abstractions assembly versions represent prerelease builds
  so install and prune warnings stay useful.

## References

- [Coordination issue #5413](https://github.com/Azure/azure-functions-core-tools/issues/5413)
- [OS-assigned port PR #5881](https://github.com/Azure/azure-functions-core-tools/pull/5881)
- [Reporter writers PR #6224 (RC1 proof case)](https://github.com/Azure/azure-functions-core-tools/pull/6224)
- [Post-action outputs PR #6256](https://github.com/Azure/azure-functions-core-tools/pull/6256)
- [Public package source and CLI mismatch #5624](https://github.com/Azure/azure-functions-core-tools/issues/5624)
- [NuGet package types](https://learn.microsoft.com/nuget/create-packages/set-package-type)
- [Workload specification](workload-spec.md)
- [Package-layout specification](workload-package-layout.md)
