# Workload coordination and CLI/workload compatibility

**Status:** Proposed

**Issue:** [#5413](https://github.com/Azure/azure-functions-core-tools/issues/5413)

**Scope:** Azure Functions CLI v5, the Workload SDK, workload packages, and release coordination

## Summary

The CLI and workloads stay independently versioned. This design lets a
workload say which CLI it needs, and lets a CLI that can't meet it skip the
workload with a clear message instead of crashing.

**Ships at GA (in RC3):**

- Every workload that loads into the CLI (`kind: workload`) declares
  `minCliVersion`, in any manifest format. Without it, the CLI refuses it at
  install and update, skips it at startup with the reason, and packing fails.
  It may also list CLI capabilities it needs.
- Install, update, `func setup`, host and worker auto-install, and RID-pointer
  updates pick the newest compatible version. Pinned versions stay exact.
- At startup the CLI reads installed manifests locally and skips a workload it
  can't run, with a clear message. `func workload list` shows why.
- A missing-member or type-load error from workload code gets a compatibility
  message instead of a crash.
- Our six stacks declare `minCliVersion` `5.0.0-rc.2` for release candidates
  and `5.0.0` at GA.

**After GA:** SDK-generated minimums, Abstractions reference warnings,
workload-provided capabilities, a `--port 0` host check, the release-pipeline
check, meta-package members, and the other items in
[Waits until after GA](#waits-until-after-ga).

Only the [GA scope](#ga-scope) ships at GA. What isn't in RC3 isn't in GA.

## Decisions for review

The last column is the RC3 scope of the draft prototype,
[#6245](https://github.com/Azure/azure-functions-core-tools/pull/6245).

| Decision | Question | Recommendation | Why | Other options | What #6245 does (RC3 scope) |
| --- | --- | --- | --- | --- | --- |
| D1 | Must every workload that loads into the CLI declare `minCliVersion`? | Yes, from GA, in any manifest format. Without one, it's refused at install and update, skipped at startup with the reason, and packing fails. Only v2 can carry the property, so a v1 `kind: workload` manifest is refused. `content`, `meta` and `rid-pointer` packages stay optional. Our six stacks set it starting in RC3 (#6245). The SDK can generate it after GA. | Without it, a workload can call an API the CLI lacks and crash mid-command (the RC1 + #6224 case). A v1 workload carries the same risk: nothing says which CLI it needs. Requiring it now means SDK generation later needs no schema change. | Keep loading old-format (v1) workloads with no minimum. Optional minimum. Required only after GA, which would need schema v3. | Rejects a `kind: workload` package without a minimum, in either format, at pack, install, update, `func setup` and auto-install, and skips an installed one at startup. The six stacks set `5.0.0-rc.2` now, with `5.0.0` at GA (D7). |
| D2 | Which paths pick the newest compatible version? | Unpinned install and update, `func setup`, host and worker auto-install, and RID-pointer updates, at GA. Pinned versions stay exact. Updates never downgrade. | Users get a working version instead of an error. Pinned requests still fail, so nobody gets a version they didn't ask for. | Fail instead of falling back. Fall back only in `func workload install`. | Falls back on all these paths. Also skips a newer version with an unknown schema or without a minimum, and checks an installed copy before reusing it. |
| D3 | Which errors after load become compatibility errors? | Missing-member and type-load errors raised from workload code (`MissingMethodException`, `MissingFieldException`, `TypeLoadException`). Other errors keep today's behavior. | The RC1 Node failure happens after load. Unrelated failures must keep their meaning. | Reclassify every error after load. Change nothing, which keeps the RC1 crash. | Matches the wider family (`MissingMemberException`, `TypeLoadException`, `ReflectionTypeLoadException`), but reports a compatibility error only when a workload assembly is on the stack. Otherwise it keeps the unexpected-error message and adds a hint. This is fine for GA. |
| D4 | What does startup read? | The manifests of installed versions that can run on this machine, before it picks the live version. No package scan, no network. Warnings go to stderr. | An installation can outlive the CLI that checked it. | Query the package source at startup. Trust the install-time check only. | Same. 20-run medians, vnext vs #6245: `func --version` 557.9 vs 569.2 ms (+2.0%), `func workload list` 569.0 vs 579.0 ms (+1.8%). |
| D5 | Ship `requiredCapabilities` before the CLI provides any? | Yes. The field is optional. Every listed capability must be present. | Adding it later would need schema v3, because CLIs that read v2 could ignore a safety requirement. | Add it in schema v3 later. Leave capabilities out. | Implemented. `CliCapabilities.Supported` is empty, so any listed capability is unmet. |
| D6 (open for the CLI owner) | How do local builds work with a workload whose minimum is newer than the CLI? | Same check as release builds. `--force` never bypasses it. At GA, bump the version prefix the same day, before the next scheduled CI build. | A dev build or a forced reinstall doesn't prove the API exists. | A development-only override switch. Let `--force` bypass the check. | Same check. `--force` doesn't bypass it. A CLI whose own version can't be parsed refuses a workload that sets a minimum. See [local development](#local-development-d6). |
| D7 | Which minimum do our six stacks declare? | `5.0.0-rc.2` for the release candidates; `5.0.0` at GA. | Any minimum makes the manifest v2, which RC1 and RC2 reject with update guidance before the #6256 post-action can crash. RC3 and current `5.0.0-rc.2.*` builds satisfy this floor. At GA, the stable floor excludes release candidates, a pair we do not qualify. | `5.0.0-rc.3` now: testing and merging would wait for its version bump. `5.0.0` now: RC3 would refuse its own stacks. Keep `5.0.0-rc.2` at GA: previews keep installing untested GA stacks. No minimum: contradicts D1 and leaves the RC2 post-action crash. | One shared props file under `src/Workloads/Stacks` sets `5.0.0-rc.2` for all six stacks. The GA floor changes there in one line, together with the CLI's GA version. No rc.3 build override is needed. |

**What D7 means for RC1 and RC2.** Once v2 stacks are on the package source,
RC1 and RC2 can't install or update to the newest stacks. They fail with an
unsupported-schema error and don't fall back to an older version. Users update
the CLI first, or pin an older stack version. The RC3 release notes say so.
Without D1 the RC3 stacks would stay v1. An RC2 CLI would install them and fail
at the post action with a missing-method error, which is the RC1 + #6224
failure. See [Release order](#release-order) and
[Known limitation](#known-limitation-clis-released-without-the-gate).

**Why this floor works for previews.** A released RC2 CLI does not understand
v2, even though its version meets the declared minimum. It refuses the schema
with update guidance. A current local or CI build includes the gate and can
read v2; its `5.0.0-rc.2.*` version meets the preview floor. This is acceptable
for release candidates and lets the change be tested and merged now.

**At GA and after.** The six GA stacks require CLI `5.0.0` or later.
Gate-aware release candidates fall back to an older compatible stack, or tell
the user to update the CLI. Earlier stacks they already installed keep working.
After GA, compatibility changes must not strand an older CLI: it skips schemas
it cannot read and selects the newest compatible version (D1, D2). Raise a
stack's minimum only when it starts using a newer CLI API, and only to a CLI
version that is already released. Older CLIs keep the newest stack they can run.

## Current state and motivation

The CLI and workloads are released independently. A newer workload can depend
on an API that an older CLI does not have. An older workload can also depend
on an API that a newer CLI no longer supports. This design blocks only the
first case up front: a newer CLI does not refuse an older workload in advance,
because Abstractions stays additive within a major version, and if an older
workload does hit a removed API, GA scope item 4 reports it as a workload
compatibility error rather than a crash.

Workload packages have a `workload.json` manifest, but it does not currently
declare these compatibility requirements. The CLI checks the manifest schema
at installation, then loads installed workloads from the registry without
re-reading the manifest.

### Proof case: RC1 CLI with the #6224 Node workload

This already happens. [#6224](https://github.com/Azure/azure-functions-core-tools/pull/6224)
adds `Output` and `Error` members to `IFunctionsReporter` in the shared
Abstractions assembly, and the Node workload built from it calls them during
npm restore. #6224 is still open: its API may be renamed (for example, to
`WriteProcessOutputLine` and `WriteProcessErrorLine`) or wait until after GA.
The member names here describe the build that was tested; the case shows the
failure mode, and nothing in the GA scope depends on #6224. With the released
RC1 CLI
(`5.0.0-rc.1+693303ea6fd7159b1dcc82e940df8be9a90c4a81`):

| Step | Result |
| --- | --- |
| `func workload install` (Node built from #6224) | Succeeds; nothing declares that the package needs a newer CLI |
| `func workload list --all-versions --format json` | Exit 0; the new Node version is reported as `"loaded": true` |
| `func init --stack node --language javascript` | Exit 1 after project generation starts: `System.MissingMethodException: Attempted to access a missing method.` in `NodeRestorePostActionProcessor.RestoreAsync` |
| Same `init` with the previous Node workload | Exit 0 |

Workloads share the CLI's copy of the contract assemblies
(`src/Func/Workloads/Loading/WorkloadLoadContext.cs`), so packing a newer
Abstractions into the workload cannot fix it. Nothing in `workload.json`
(`src/Workloads/Sdk/Tasks/WriteWorkloadJson.cs`,
`src/Func/Workloads/Discovery/WorkloadMetadataReader.cs`) lets the package say
which CLI it needs, so the CLI cannot refuse it at install, cannot pick an
older compatible version, and cannot skip it before loading. The failure
surfaces as an unexplained crash in the middle of a command, after files were
written.

## Goals and non-goals

**Goals**

- (GA) Let a workload declare the CLI version and CLI capabilities it needs,
  and skip it with a clear message on a CLI that can't meet them.
- (GA) Respect explicit version pins. For implicit selections, choose the
  newest compatible version and report incompatible newer candidates that were
  skipped.
- (GA) Explain missing-member and type-load failures raised from workload
  code, during loading, activation or later. Leave other errors during
  workload command execution unchanged.
- (GA) Explain incompatibilities and keep workload inventory and repair
  available.
- (After GA) Explain other recognized assembly-loading failures during loading
  or activation, with the original error in verbose output.
- (After GA) Warn during install or update when the workload references a
  different Abstractions version. The warning alone does not block
  installation.
- (After GA) Warn during prune about all installed workloads with a different
  Abstractions reference. Do not remove them for that reason.
- (After GA) Let workloads advertise optional behavior. When a command needs a
  capability, check only the individual workload it will use.

**Non-goals**

- Updating workloads in the background or downgrading the CLI.
- Treating a metadata declaration as proof that the workload behaves correctly.

## Compatibility requirements

### Abstractions version and minimum CLI

Some workloads load into the CLI process and use its shared
`Azure.Functions.Cli.Abstractions` assembly. A version difference can be a
useful diagnostic, but assembly versions do not reliably prove compatibility:
prerelease details may be omitted, so multiple previews can have the same
assembly version despite different APIs. At GA, every workload that loads
into the CLI (`kind: workload`) sets `minCliVersion`, in any manifest format;
our six stacks set it
starting in RC3 (#6245). Reject a missing or malformed minimum and
refuse a workload whose minimum exceeds the running CLI version. After GA,
the SDK can generate the same field from the full, resolved Abstractions
package version; the manifest contract need not change.

After GA, install and update inspect the workload DLL's assembly reference and
report it alongside the CLI's Abstractions version when they differ. This is a
supplemental warning and does not replace the minimum-version check. Prune
inspects every installed workload and does not remove a workload for an
Abstractions-version warning.

At startup the CLI reads the manifests of installed versions that can run on
this machine, before load, without scanning packages or contacting a package
source. A missing-member or type-load error during loading or activation names
the workload and the running CLI version, keeps the original exception for
verbose output, and suggests updating the CLI or the workload (GA scope
item 4). Other recognized assembly-loading failures keep today's warning
(`Workload '<id>@<version>' could not be loaded: <message>`) at GA; verbose
detail and recovery guidance for them wait until after GA. Errors raised later
while running the workload's command code keep their existing behavior, except
missing-member and type-load errors from workload code (GA scope item 4).

Different assembly versions don't necessarily mean the workload will fail.
Warnings should show the versions found without claiming incompatibility.
`minCliVersion` is a CLI version, not an assembly version; NuGet prerelease
ordering applies, so `5.2.0-preview.1` is older than `5.2.0`. A workload that
needs additional CLI behavior beyond its Abstractions dependency may raise the
author-set minimum at GA or the SDK-generated minimum after GA.

### Package shape

The CLI continues to validate the existing package types and layouts.
Recognizing the manifest schema alone does not make an invalid package usable.
This design does not change package layouts.

## Package metadata

Introduce a v2 package-manifest schema. Safety-critical requirements must not
be added only as optional v1 properties: older CLIs can ignore unknown JSON
properties. The current preview CLI, which only understands v1 manifests,
rejects an unknown schema during installation, but may still encounter v2
packages already registered by a newer preview CLI. The preview downgrade
reset/reinstall procedure below covers that case. Before stable v2 workloads
are published, every stable CLI release that consumes workloads must understand
the schema.

**This supersedes two statements in
[workload-package-layout.md](workload-package-layout.md)** ("Forward
compatibility" and the note that capability lists are absent from
`workload.json`):

- `workload.json` can now list the CLI capabilities a workload *requires*.
  Capabilities a workload *provides* stay out of the manifest until after GA.
- A v1 CLI rejects a v2 manifest at install. It does not re-read the manifest
  at load, so it loads a v2 workload that a newer CLI already put in the same
  store, without checking it.

#6245 updates workload-package-layout.md and
[workload-spec.md](workload-spec.md) in the same change. The spec text is:
"`minCliVersion` is required for `kind: workload`; `requiredCapabilities` is
optional."

For illustration, a CLI-loaded workload could declare:

```json
{
  "$schema": "https://aka.ms/func-workloads/package/v2/schema.json",
  "kind": "workload",
  "entryPoint": {
    "assemblyPath": "Example.Workload.dll",
    "type": "Example.Workload"
  },
  "minCliVersion": "5.2.0"
}
```

A host workload could advertise a capability in its manifest. This excerpt
omits the other manifest fields:

```json
{
  "capabilities": [
    "host.bound-address-reporting.v1"
  ]
}
```

The schema URL, version numbers, and capability name are proposed examples,
not metadata already present in published packages.

At GA, `minCliVersion` is required for `kind: workload` (code loaded into the
CLI), in any manifest format. Only v2 can carry it, so a v1 `kind: workload`
manifest is refused. It is optional for `content`, `meta` and `rid-pointer`, which
have no CLI entry point. A `rid-pointer` package and the RID package it selects
are each checked. When both set a minimum, both must be met, so the higher one
applies. Our host and worker packages are content behind RID pointers and don't
set a minimum at GA. Reject a malformed value for any kind. `minCliVersion` is
SemVer 2.0: three numeric parts and an optional prerelease label, with no build
metadata. The SDK and the CLI use the same rule. Ordering follows NuGet
prerelease rules. The SDK can generate the minimum after GA without changing
v2. Authors may raise that generated floor for additional CLI behavior but must
not lower it.
The manifest does not declare an Abstractions version; proposed supplemental
install and prune warnings read the assembly reference after GA.

Not every new manifest property requires a schema-version bump. An optional
field can be added compatibly when older CLIs may safely ignore it and the
schema allows that evolution. Use a new schema version when older CLIs must
understand a field to behave safely, or when the package structure or meaning
changes incompatibly.

`workload.json` is authoritative. NuGet tags may be discovery hints but do not
authorize installation. A package-level `minCliVersion` may be published as a
search prefilter so the CLI can skip downloading candidates that require a
newer CLI. The SDK must generate it from the same value as the manifest; the
manifest remains authoritative and every selected package is validated against
it. Do not use NuGet dependencies to install a second copy of an assembly the
CLI already supplies, such as Abstractions.

### Provided capabilities

`capabilities` lists optional behaviors the workload provides as stable,
lowercase, versioned identifiers: dot- or hyphen-separated lowercase letters
and digits ending in a version segment such as `.v1`. Provided and required
capabilities (see GA scope) use the same rule. Each operation checks for the
exact identifier it needs.
If a capability is missing, the CLI cannot rely on that behavior, even if the
executable happens to support it. Unknown provided capabilities can be ignored;
malformed or duplicate entries are rejected. Give an incompatible change in
behavior a new version segment (for example, `.v2`).

Check capabilities on the selected workload implementation. The SDK writes
the workload author's declarations to the manifest and regenerates it when
they change. Workload owners test that each advertised capability works.

### Installed state

Keep enough package metadata for prune to inspect installed workloads,
including after a CLI upgrade. During preview, users switching to an older
CLI must clear the workload store and reinstall workloads before using it. A
differing Abstractions reference produces a warning only; it is not grounds
for deleting or changing an individual workload.

After GA, when meta-package member installation ships, inspect each member
independently during installation and inspect all installed members during
prune. At GA no install path installs meta-package members. For a
capability-gated command, check only the individual workload being used. Do
not let one owner's requirements block a separately owned workload. If a
declared requirement is malformed or the manifest is corrupt, report how to
repair the installation rather than assuming it has no requirements. A
readable manifest of `kind: workload` missing `minCliVersion` is invalid, in
either format. A v1 manifest can't carry the property, so every v1
`kind: workload` manifest is invalid. v1 manifests of other kinds stay valid.

### Preview upgrades and downgrades

Preview CLI versions may not agree on the workload manifest or registry
format. An older preview CLI can load entries written by a newer one or discard
registry fields it does not recognize. We will not build separate workload
storage for this preview transition.

When switching to an older preview CLI, users must first delete the CLI
workload store (at its configured location if a custom path is in use),
then reinstall workloads for that CLI. This is a clean reinstall, not an
attempt to preserve preview workload state across CLI versions.

Every stable public CLI release that consumes workloads will support this
manifest schema before stable workloads using it are published. That release
requirement removes the need for separate storage to handle the preview
transition. Stable upgrades and downgrades must still be tested against the
shared registry format.

## Example: an OS-assigned host port

[#5881](https://github.com/Azure/azure-functions-core-tools/pull/5881)
(merged 2026-11-30) shipped `func run --port 0` without capability metadata.
The host binds directly to an OS-assigned port and, starting with host workload
`4.1055.100-rc.1`, reports the bound address in the `host.listen_uri`
attribute of a `HostListening` event after startup. The CLI waits for that
event and uses the reported URL in plain, JSON, and dashboard output, and does
not advertise `:0` as a listening URL. The minimum host version is documented
in the release notes ("Requires an updated host workload"); the CLI does not
check host support before launching.

An up-front check is an optional follow-up after GA, not part of the GA gate.
The host would advertise `host.bound-address-reporting.v1`, and for
`--port 0` the CLI would check the selected host for it before launch. A host
without it (older than `4.1055.100-rc.1`, or a local build without metadata)
would get a clear error that tells the user to update the host, change an
explicit version pin, or use a fixed port, instead of a run whose address is
never reported. Fixed-port runs would not need the capability.

The shipped CLI uses the address the host reports. After GA, as a #5881
follow-up, the CLI should also fail within a bounded time and clean up the host
if the event is invalid or never arrives, rather than waiting. It must never
report `:0` as a usable address. If `func run` installed the host first, that
installation may remain, but the command must report that startup failed.

`FUNC_HOST_CONTENT_ROOT` can point to a local host build without a manifest.
Such a host does not advertise any capabilities unless it has associated,
validated metadata. Document how developers can use this feature with local
builds instead of inferring support from the executable path or version.

## Enforcement and selection

### Default version resolution

For install, update, or setup without an explicit version, enumerate available
versions from the configured package sources in descending NuGet version order,
across major versions when the request allows it and within any profile,
dependency range, or channel constraints. Validate candidates until the newest
compatible version is found. Compatibility includes a manifest schema this CLI
supports, valid package structure, and the CLI's satisfaction of any declared
`minCliVersion` and `requiredCapabilities`. A newer candidate with a schema this
CLI doesn't support is skipped like any other incompatible candidate. A version
that is already installed is checked again before it is reused. Provided
capabilities are checked later by the operation that needs them after GA, and
Abstractions-version warnings alone do not make a candidate incompatible.
Report the newer candidate skipped and why it was skipped.

After GA, a package-level `minCliVersion` may prefilter candidates that require a newer
CLI. If the hint is absent, download and inspect the candidate manifest. Always
validate the selected package's manifest and structure; do not treat the
package-level hint as proof of compatibility.

If no candidate is compatible, fail with an actionable explanation, including
the newest candidate and its required CLI version when available. For update,
never downgrade an installed workload: update only to a compatible version
that is not lower than the installed version. If no such version exists, leave
the installation unchanged and report why.

An explicit install version pin selects only that version. Reject it if
incompatible; do not fall back to another version. Updates never choose a
lower replacement version: `update --version` selects an already-installed
version to update, not a lower replacement version to install. If the installed
version is already the newest compatible version, report that it is up to date.
`--force` does not bypass compatibility checks.

With `func run --offline`, host and worker auto-install don't download
anything, including a fallback version. If no compatible host or worker is
installed, the command fails and says that `--offline` prevented the install.
If an installed version was skipped as incompatible, the startup warning names
its requirement.

### Compatibility enforcement

1. At GA, validate requirements during install/update and before load.
   Reject a missing minimum in a `kind: workload` manifest of either format,
   a malformed minimum, or a package that requires a newer CLI or an
   unavailable CLI capability. SDK generation after GA supplies the same
   required field.
2. After GA, during download/install or update, inspect the selected workload DLL's
   Abstractions reference. If it differs from the CLI's, warn and continue;
   this warning is supplemental to `minCliVersion`. Apply the same behavior to
   local and reused packages.
3. After GA, during prune, inspect every installed workload and warn about differing
   Abstractions references. Do not remove or change workloads because of these
   warnings.
4. After GA, when a command needs a provided capability, check it on the individual
   workload it will use before relying on the behavior.
5. When loading or activating a workload fails with a missing-member or
   type-load error, report the workload identity and the running CLI version,
   with the original error in verbose output (GA scope item 4). After GA,
   give other recognized assembly-loading failures the same treatment. Do not
   reclassify errors from later command execution as compatibility failures,
   except missing-member and type-load errors from workload code (GA scope
   item 4).

Continue to enforce declared minimum CLI requirements at the appropriate
install/use boundary. Abstractions version differences alone produce warnings,
not compatibility rejections. Inventory, uninstall, and update must remain
available even if a workload cannot be loaded.

Startup reads the manifests of installed versions that can run on this machine
(the current runtime identifier), before it picks the live version of each
package. It doesn't read entries for other runtime identifiers, `meta` entries,
or registry entries without a manifest on disk. There is no package scan or
network access for this check, even for an unrelated command. Activation is
eager, not lazy per-command loading. After GA, prune checks all installed
workloads from metadata without loading their code, and a
provided-capability-gated command checks only the workload whose capability it
needs.

## Migration and release coordination

### Existing v1 packages

Here, v1 and v2 refer to the **manifest schema**, not the CLI or workload
version. A v1 manifest can't declare the requirements or capabilities in this
design.

From GA, a v1 `kind: workload` manifest is treated like any workload without a
minimum. Install and update refuse it before copying anything, and startup
skips an installed one with the reason. An unpinned request skips that version
and takes the newest one that declares a compatible minimum; a pinned request
fails with the reason. v1 `content`, `meta` and `rid-pointer` packages, such as
the host and worker packages, keep loading as before. Template packages are
not workloads and don't change.

The RC1 and RC2 stacks are v1. After a user moves to RC3, those installed
stacks are skipped, and the message says to install a newer version or run
`func setup`. Do not assume v1 packages provide new capabilities. At the
transition to stable releases, tell
preview users to delete the workload store and reinstall so they start with
packages using the stable manifest schema. Keep inventory and repair available
for workloads that cannot be loaded.

### Release order

**Release rule:** no workload package may set `minCliVersion` above the newest
released CLI. If a workload needs an unreleased CLI, release the CLI first
or hold the workload; do not lower its declared minimum to publish it.
Our six stacks set their minimum starting in RC3 (#6245): `5.0.0-rc.2` for
release candidates, then `5.0.0` at GA (D7).

**How the rule is checked.** At GA it is a manual step in each workload's
release checklist. The workload's release owner confirms that the required CLI
is already published and that no packed `workload.json` sets `minCliVersion`
above the newest released CLI. After GA, the workload release pipeline
(`eng/ci/templates/pipelines/release-packages.yml`, Validate stage) reads every
packed `workload.json` and fails the release if the rule is broken.

**RC3 order:**

1. Publish the RC3 CLI.
2. Publish the RC3 stacks. They are v2 manifests with `minCliVersion`
   `5.0.0-rc.2`.
3. The RC3 release notes tell RC1 and RC2 users to update the CLI before they
   install or update stacks, and tell RC3 users that installed RC1 and RC2
   stacks are skipped until they install the RC3 stacks.

**Manual GA release checklist (G10):**

1. In one change, set the CLI version to `5.0.0` with no prerelease label
   and set the shared stack minimum to `5.0.0`. Never change the minimum
   first: intermediate builds would refuse their own stacks.

   This change must pass its own CI. Its PR checks, and every vnext CI or
   local build until step 3, report `5.0.0-pr.<n>`, `5.0.0-ci.<n>` or
   `5.0.0-dev`. All sort below `5.0.0`, so the end-to-end job refuses the
   stacks it just built.

   - **Recommended:** the same change makes the end-to-end job
     (`eng/ci/templates/jobs/e2e-dotnet-windows.yml`) build with release
     versioning by adding `-p:PublicRelease=true` to its `dotnet test`
     arguments. The official release uses this mode for release tags and
     `release/*` branches (see [`Release.props`](../eng/build/Release.props)),
     so the job builds exactly `5.0.0`. Step 3 removes the setting. Checked
     against #6245 with the GA settings applied: without the setting, the
     job's CLI reports `5.0.0-pr.<n>.0` and the .NET journey refuses the
     stack; with it, the CLI reports `5.0.0` and both end-to-end tests pass.
   - **Other option:** build the GA release from a `release/*` branch, where
     release versioning applies on its own. On vnext, land the `5.0.1`
     `VersionPrefix` bump in the same change that sets the `5.0.0` minimum,
     so vnext never builds `5.0.0-ci.<n>`. No CI setting is needed, but GA
     ships from a branch instead of vnext.
2. Publish the GA CLI. Smoke-test it with all six GA stacks, then publish
   the stacks. The workload release owner verifies the published CLI and
   each packed minimum before publishing.
3. The same day, before the next scheduled CI build, bump vnext's
   `VersionPrefix` to the next version, such as `5.0.1`, and remove the
   end-to-end job's `-p:PublicRelease=true`. Until then, local builds report
   `5.0.0-dev` and refuse the GA stacks; to test them locally, build with
   `-p:CI=true -p:PublicRelease=true`. `5.0.1-dev` and `5.0.1-ci.<n>`
   satisfy their minimum. With the other option, the bump already landed in
   step 1, so this step only confirms that vnext builds report `5.0.1`.

After later CLI releases, advance the development version before the next
scheduled build for the same reason. Automating this checklist is after GA.

Before publishing stable workloads that use v2 metadata, ensure every stable
public CLI release that consumes workloads understands the schema. If a
workload needs a newer Abstractions version, release a CLI that includes it
first. Workloads that do not need a new CLI can continue to release
independently.

For preview users switching to an older CLI, document the required workload
store reset and reinstall.

**GA sign-off pairs.** Test the shared store with released or release-candidate
builds, and record the versions and results:

| CLI | Stacks | Expected |
| --- | --- | --- |
| RC2 | RC3 stacks (v2) | Install and update fail with the unsupported-schema error; a pinned RC2 stack still installs |
| RC3 | RC2 stacks (v1) | Install refuses them with the reason, and installed ones are skipped at startup; after installing the RC3 stacks, `func init`, `func new` and `func run` work |
| RC3 | RC3 stacks | Install, `func init`, `func new` and `func run` work |
| GA | RC3 stacks | Same as RC3 |
| GA `5.0.0` | Six GA stacks, minimum `5.0.0` | Install and load all six; smoke-test `func init`, `func new` and `func run` |
| Gate-aware RC3 | GA stacks beside older preview stacks | Fall back to the newest compatible preview; exact GA installs say to update the CLI; installed preview stacks keep working |
| `5.0.0-dev`, then `5.0.1-dev` | GA stacks | First refuses the minimum; the next-prefix build installs and loads them |
| RC3, then GA, then RC3, one shared store | RC3 stacks | `func workload list` after each switch shows the same entries; nothing is lost |

Stable-to-stable upgrade and downgrade (N, N+1, N) is tested the same way after
the first stable release.

### Local development (D6)

A normal non-CI build appends `dev` to the configured prerelease label.
For example, `func --version` on a local build from the RC2 sources prints
`5.0.0-rc.2.dev`; the informational version also includes `+<commit>`.
The CLI compares the NuGet version *before* `+`. Neither the commit nor
the local file version (`42.42.42.4242`) raises the minimum it can satisfy.
See [`Version.targets`](../eng/build/Version.targets) and
[`Release.props`](../eng/build/Release.props).

How local and CI builds compare (checked with NuGet.Versioning):

| Running CLI | Minimum | Result |
| --- | --- | --- |
| `5.0.0-rc.2.dev`, `5.0.0-rc.2.ci.<n>` | `5.0.0-rc.2` | Met |
| `5.0.0-rc.3` | `5.0.0-rc.2` | Met |
| `5.0.0-rc.3` | `5.0.0` | Not met |
| `5.0.0` | `5.0.0` | Met |
| `5.0.0-dev`, `5.0.0-ci.<n>` | `5.0.0` | Not met |
| `5.0.1-dev` | `5.0.0` | Met |

A minimum is a release-level check, not proof that a specific API is present.
The preview schema transition protects released RC1 and RC2 from the newer
post-action API. Merge #6256 before #6245, or accept that dev and CI builds
between the two merges are not protected: they meet the `5.0.0-rc.2` floor
but lack the newer post-action API. If a CLI can't parse its own version, it
refuses any workload that sets a minimum and says it can't establish its
version.

**Open for the CLI owner:** keep the same check for development
(recommended). Use a local build from CLI sources that include the required
API and have the matching version label, or test with the newest compatible
workload. This exercises the rule users will get. The alternative is a
separate, explicit development-only override for unpublished testing. It would
need to define both install and startup behavior and could reintroduce the
RC1 crash. #6245 has no such switch. In both options `--force` means
reinstall; it never ignores a minimum or a missing capability.

## GA scope

The RC1 + #6224 case above must not be possible with the GA CLI. GA ships the
smallest part of this design that makes a workload say what it needs and makes
a CLI that cannot meet it skip the workload with a clear message instead of
failing. #6224's member names and the `functions-reporter.raw-writers.v1`
identifier below are examples; no GA item depends on #6224 merging.

### Ships by GA

1. **Declaration in `workload.json`.** Two top-level properties, allowed
   only under the v2 package schema
   (`https://aka.ms/func-workloads/package/v2/schema.json`):
   - `minCliVersion`: lowest CLI version that can use the package. SemVer 2.0:
     three numeric parts and an optional prerelease label, no build metadata.
     NuGet prerelease ordering applies. Required for `kind: workload` from GA,
     even if it declares no capabilities, so a CLI-loaded workload must use
     v2. Optional for other kinds.
   - `requiredCapabilities` (optional): CLI capabilities the workload needs, using the
     same versioned identifier rule as provided `capabilities` (for example,
     `functions-reporter.raw-writers.v1` if a contract like #6224's ships).
     All are required; an identifier the CLI does not know is unmet.

   [workload-spec.md](workload-spec.md) and
   [workload-package-layout.md](workload-package-layout.md) get the v2 schema
   and both properties in the same change: "`minCliVersion` is required for
   `kind: workload`; `requiredCapabilities` is optional."

   `requiredCapabilities` ships at GA even though `CliCapabilities.Supported`
   is empty: adding this safety-critical field later would need schema v3,
   because CLIs that had already shipped with v2 could ignore it.

   `requiredCapabilities` is distinct from `capabilities` above:
   `capabilities` are behaviors a workload *provides* and the CLI checks per
   operation; `requiredCapabilities` are CLI behaviors a workload *needs*, and
   an unmet one makes the whole package incompatible. The SDK writes both
   properties from `WorkloadMinCliVersion` and `WorkloadRequiredCapability`.
   Our six stacks set `WorkloadMinCliVersion` to `5.0.0-rc.2` starting in RC3
   (#6245, D7), in one shared props file, then `5.0.0` at GA in the same
   change as the CLI's GA version. Packing a `kind: workload` package
   without `WorkloadMinCliVersion` is a build error. Independently,
   the CLI validates the manifest even if the SDK didn't produce it. Reject
   either property in v1, a `kind: workload` manifest without a minimum in
   either format (a v1 manifest can't carry one), a malformed version, or
   malformed or duplicate capability IDs. v1 packages of other kinds still
   load.
2. **Checked at install and update.** Install and update check each package
   before they copy it: a local file, a catalog package, a RID pointer and the
   RID package it selects, and an installed copy that is about to be reused.
   If a package doesn't fit this CLI, an unpinned request skips it and takes
   the newest version that fits. A pinned version or a local file stops with
   the reason and changes nothing. A newer version whose manifest schema this
   CLI doesn't know is skipped the same way. `--force` doesn't bypass the
   check. The same rule covers versions the CLI picks itself: `func setup`
   (within the dependency's range and channel), host and worker auto-install
   during `func run` (within the profile range), and RID-pointer updates
   (never a downgrade). An explicit `--host-version` stays exact. With
   `--offline`, auto-install downloads nothing; if no compatible host or
   worker is installed, `func run` fails and says `--offline` prevented the
   install.
3. **Checked before load.** At startup the CLI reads the manifests of
   installed versions that can run on this machine, before it picks the live
   version. It doesn't scan package archives, contact package sources or run
   workload code. If no installed version of a package is usable, the warning
   looks like this:

   ```text
   Warning: Skipped workload 'Azure.Functions.Cli.Workloads.Node@1.1.0':
   requires Azure Functions CLI 5.1.0 or later (running 5.0.0).
   Update the CLI, or install a workload version compatible with this CLI.
   ```

   Warnings go to **stderr**. With `--format json`, stdout stays valid JSON,
   and `func workload list --format json` gives the reason in
   `incompatibleReason`. When an older installed version is compatible, it
   loads instead without a startup warning, and `func workload list` explains
   the skipped version (item 5). Other workloads keep working, and inventory,
   uninstall, and update stay available.
   A manifest with a missing or malformed requirement is skipped with the
   reason; reinstalling the same version can't fix it, so the message says to
   install a different version. Other damaged manifests are skipped with
   reinstall guidance. A manifest that can't be read right now (for example,
   because it is locked) keeps today's loading behavior rather than being
   called incompatible.

   Measured on Windows x64 before v1 `kind: workload` manifests were refused,
   with the same three v1 workloads (Node stack, host
   and Node worker), 20 interleaved runs per command per binary after the RC2
   sync:

   | Command | vnext median (ms) | #6245 median (ms) | Change |
   | --- | --- | --- | --- |
   | `func --version` | 557.9 | 569.2 | +2.0% |
   | `func workload list` | 569.0 | 579.0 | +1.8% |

   These are whole-process medians, not an isolated manifest-read cost or a
   performance guarantee.
4. **Binary mismatches get the same message.** A missing-member or type-load
   error (`MissingMethodException`, `MissingFieldException`,
   `TypeLoadException`) raised from a workload while loading, during
   `Configure`, or later from workload code (for example, the #6224
   post-action) names the workload, states the running CLI version, and
   suggests updating the CLI or installing a compatible workload version. The
   CLI recognizes the wider family (`MissingMemberException`,
   `TypeLoadException`, `ReflectionTypeLoadException`) but reports it as a
   compatibility error only when a workload assembly is on the stack. If no
   workload can be identified, it keeps the unexpected-error message and adds
   a hint to check `func workload list --all-versions`. The original exception
   stays in `--verbose` output, and a `func run` initialization step that fails
   this way says so instead of printing the raw `Method not found` text. This
   also covers a workload whose minimum is met but whose code still calls an
   API the running CLI lacks.
5. **`func workload list` shows it.** Skipped workloads appear in the default
   and `--all-versions` views marked `(incompatible)`; the startup warning
   above gives the reason, and the JSON output adds an `incompatibleReason`
   field. When another version of the package is in use, the list adds:

   ```text
   Azure.Functions.Cli.Workloads.Node 1.1.0 is not used: requires Azure Functions CLI 5.1.0 or later (running 5.0.0).
   Using 1.0.0 instead. Run 'func workload uninstall Azure.Functions.Cli.Workloads.Node --version 1.1.0' to remove it.
   ```

   The summary counts workloads and versions separately (`1 workload,
   2 versions installed.`). Incompatible rows are never reported as loaded.

### Waits until after GA

| Deferred | Why it can wait |
| --- | --- |
| SDK generation of `minCliVersion` from the resolved Abstractions package version | Authors already set the required floor on `kind: workload` packages at GA. Automating the value later needs no schema change |
| Abstractions assembly-reference warnings at install, update, and prune | Diagnostic only; `minCliVersion` and `requiredCapabilities` are the enforcement |
| Verbose detail and recovery guidance for other recognized assembly-loading failures | Missing-member and type-load errors, the RC1 failure mode, already get them at GA (item 4) |
| Provided `capabilities` and an up-front `--port 0` host check (optional) | #5881 shipped `--port 0` with a minimum host version (`4.1055.100-rc.1`) and the `HostListening` event; the check would only turn an older host's missing event into a clear error before launch |
| A bounded failure when the host's `HostListening` event is missing or invalid (#5881 follow-up) | The shipped host reports its address; this covers a host that doesn't |
| Meta-package member selection and per-member checks | No install path installs meta-package members at GA |
| Release-pipeline check of the release rule | A manual release-checklist step covers it at GA ([Release order](#release-order)) |
| Package-level `minCliVersion` search prefilter | Optimization; the manifest stays authoritative |
| Lazy per-command loading and transactional `Configure` rollback (#4948) | The pre-load gate keeps known-incompatible code from running |

### Known limitation: CLIs released without the gate

RC1 and RC2 can't learn a new rule from a package. RC3 has the same limitation
if #6245 misses it. That's why the gate must ship in RC3.

What RC1 and RC2 users see once a v2 package is the newest on the package
source (checked with a 5.0.0-rc.2 build):

- An unpinned install, update, or host or worker auto-install fails with the
  unsupported-schema error: "The schema
  'https://aka.ms/func-workloads/package/v2/schema.json' declared by manifest
  '...\workload.json' is not supported. ... Check for spelling or try updating
  the CLI to the latest version." They don't fall back to an older version.
  Users pin an older workload version or update the CLI.
- If a newer CLI installed a v2 workload into the same store, RC1 and RC2 list
  and load it without checking its minimum. If it calls a newer API, it fails
  at runtime with today's missing-method error (the RC1 + #6224 proof case).

RC3 publishes the six stacks as v2 (D7), after the RC3 CLI. From then on, RC1
and RC2 users hit the first case when they install or update a stack. The RC3
release notes tell them to update the CLI first. This design does not retrofit
the gate into a shipped CLI.

## Implementation outline

1. Agree on the v2 schema, Abstractions versioning policy, and the preview
   reset/reinstall guidance for existing workloads.
2. (GA) Require `minCliVersion` for `kind: workload` in any manifest format,
   in the SDK and the CLI, with one SemVer rule. Set `5.0.0-rc.2` for the six
   preview stacks and `5.0.0` at GA, together with the CLI's GA version.
3. (GA) Resolve implicit install/update/setup requests to the newest
   compatible version, while keeping explicit pins exact and updates
   non-downgrading. Check reused installed copies and skip unknown-schema
   candidates.
4. (GA) Report missing-member and type-load errors from workload code as
   compatibility errors, during loading, activation and later command
   execution. After GA, add the same diagnostics for other recognized
   assembly-loading failures.
5. (GA) Add the release-checklist step and the RC3 release order. After GA,
   automate the check in the workload release pipeline.
6. After GA, add non-blocking Abstractions mismatch warnings during
   install/update and prune. Keep prune from removing workloads for these
   warnings.
7. After GA, update the SDK to generate `minCliVersion` from the resolved
   Abstractions package version and write provided capabilities to the
   manifest. Generation fills the same field already required by v2 at GA.
8. Verify stable CLI schema support before publishing stable v2 workloads.
   Optionally, after GA, add the up-front host capability check for
   `--port 0` described in the #5881 example.

## Acceptance criteria

"Checked by" names the #6245 test classes, a real run, or a release step.

| Scenario | Expected outcome | When | Checked by |
| --- | --- | --- | --- |
| A downloaded, local, or reused workload references a different Abstractions version | Warn during install/update; independently enforce the manifest requirements | After GA | — |
| A CLI-loaded workload is built against a newer Abstractions package | The SDK generates its minimum from the full resolved version; no schema change | After GA | — |
| A `kind: workload` manifest omits `minCliVersion`, in either format (every v1 `kind: workload` manifest) | Refuse it at install and update before copying anything, and skip it before load with the reason. An unpinned request takes the newest version that declares a compatible minimum; a pinned request fails with the reason. SDK packing fails | GA | `WorkloadMetadataReaderTests`, `WriteWorkloadJsonTests`, `WorkloadInstallerCompatibilityTests`, `CliHostFactoryTests`; real run |
| A workload declares a malformed `minCliVersion` (for example `1.0`, four parts, or build metadata) | Reject it instead of treating it as absent; the SDK and the CLI use the same rule | GA | `WorkloadMetadataReaderTests`, `WriteWorkloadJsonTests` |
| A `content`, `meta` or `rid-pointer` package, or a template package, has no minimum | Install and load as before | GA | `WorkloadMetadataReaderTests`, `WorkloadInstallerCompatibilityTests`, `TemplateCatalogTests` |
| Two CLI previews have the same Abstractions assembly version but different package versions | Use the author-set full-SemVer minimum to reject the older CLI; automatic generation follows later | GA | `WorkloadCompatibilityCheckerTests` |
| Our six stacks are packed for release candidates | Each manifest is v2 with `minCliVersion` `5.0.0-rc.2`; the normal gate-aware dev build installs all six, and Node and .NET `func init` and `func new` work; released RC1 and RC2 refuse the schema | GA | Pack and real runs in #6245 |
| A Node stack requires `5.1.0` | The current dev CLI refuses installation and skips an already installed copy with update guidance | GA | Real runs in #6245 |
| Our six stacks are packed for GA | The release build reports exactly `5.0.0`; the GA change's end-to-end job builds with release versioning and passes; all six stacks with minimum `5.0.0` install; Node and .NET `func init` and `func new` work; `5.0.0-dev` refuses them and `5.0.1-dev` loads them | GA | GA rehearsal in #6245; manual release-checklist step |
| Prune is called | Warn for every installed workload with a different Abstractions reference; do not remove it for that reason | After GA | — |
| A command needs a provided capability | Check that capability on only the individual workload the command will use | After GA | — |
| An unrelated command is called | Startup reads the manifests of installed versions for this machine; it neither scans packages nor uses the network | GA | `CliHostFactoryTests` |
| The only installed version is incompatible and `workload list --format json` runs | Write the startup warning to stderr; stdout parses as JSON and gives the skipped version's `incompatibleReason` | GA | `WorkloadListCommandTests`; real run |
| Loading or activation fails with another recognized assembly-loading error | Name the workload, keep the original error for verbose output, and suggest recovery | After GA | — |
| A workload command fails after loading | Preserve existing error behavior, except missing-member and type-load errors from workload code (GA item 4) | GA | `UnexpectedErrorReporterTests` |
| Workload code throws `MissingMethodException`, `MissingFieldException`, or `TypeLoadException` while loading, during `Configure`, or later (the RC1 + #6224 case) | Report the workload, the running CLI version, and how to recover instead of an unexplained crash | GA | `UnexpectedErrorReporterTests`, `CliHostFactoryTests`; RC1 real run |
| A workload requires a CLI capability this CLI does not provide | As with an unmet minimum, reject an exact install, skip that candidate in implicit resolution, and skip it before load | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests` |
| The CLI can't parse its own version and a workload sets a minimum | Refuse the workload and say the CLI can't establish its version | GA | `WorkloadCompatibilityCheckerTests` |
| A user switches to an older preview CLI | Document clearing the workload store and reinstalling before use | GA | Release notes |
| A stable CLI consumes v2 workloads | Every stable public CLI release that consumes workloads supports the schema | GA | GA sign-off pairs |
| RC1 or RC2 meets a v2 stack on the package source | Install and update fail with the unsupported-schema error and don't fall back; release notes tell users to update the CLI first | GA | GA sign-off pairs; real run with a 5.0.0-rc.2 build |
| A workload is ready to publish but its minimum is above the newest released CLI | Hold the workload until the required CLI is released | GA | Manual release-checklist step; pipeline check after GA |
| Stable CLI versions share a workload store | Upgrade and downgrade paths preserve registry usability | GA | GA sign-off pairs; stable N, N+1, N after the first stable release, running `func workload list` each time |
| A package has an invalid requirement or layout | Reject it | GA | `WorkloadMetadataReaderTests`, `WorkloadPackageInspectorTests` |
| A prerelease CLI does not satisfy a stable minimum | Reject the package with guidance to upgrade | GA | `WorkloadCompatibilityCheckerTests` |
| A package advertises an unknown provided capability | Ignore it; it does not satisfy a capability the CLI needs | After GA | — |
| A pinned or forced install violates a declared minimum CLI requirement | Reject it without changing the selection or existing installation; `--force` doesn't bypass the check | GA | `WorkloadInstallerCompatibilityTests` |
| A newer candidate is incompatible but an older candidate is compatible | Unpinned install, update (including RID pointers), setup and host/worker auto-install select the newest compatible candidate within constraints and explain the skip | GA | `WorkloadInstallerCompatibilityTests`, `SetupRunnerTests`, `HostWorkloadResolverTests` |
| The newest candidate has a manifest schema this CLI doesn't support | Skip it like an incompatible candidate in implicit selection; a pinned request fails | GA | `WorkloadInstallerCompatibilityTests` |
| An installed newer version is incompatible beside an older compatible version | Load the compatible version; `workload list` explains the skipped version without a startup warning on every command | GA | `CliHostFactoryTests`, `WorkloadListCommandTests` |
| The only compatible candidate is in an older major version | Select it for an unpinned install; updates and setup retain their major/range/channel constraints | GA | `WorkloadInstallerCompatibilityTests` |
| No available candidate is compatible for install or setup | Fail with the newest candidate's incompatibility reason when available | GA | `WorkloadInstallerCompatibilityTests`, `SetupRunnerTests` |
| No newer compatible update candidate is available | Leave the installed version unchanged and report the newest candidate's incompatibility reason | GA | `WorkloadInstallerCompatibilityTests` |
| An update's newest compatible candidate is older than the installed version | Do not downgrade; leave the installation unchanged and explain why | GA | `WorkloadInstallerCompatibilityTests` |
| An update requests a downgrade | Do not downgrade; explicit install requests remain exact and may install side-by-side | GA | `WorkloadInstallerUpdateTests`, `WorkloadStoreTests` |
| A local file or an installed copy about to be reused is selected | Check it before deploying or reusing it; an incompatible copy doesn't change ownership | GA | `WorkloadInstallerCompatibilityTests` |
| A meta-package member is selected | Apply the same version and compatibility rules to each member without changing unrelated ownership | After GA | — |
| `func run --offline` and no compatible host or worker is installed | Download nothing; fail and say `--offline` prevented the install | GA | `HostWorkloadResolverTests` (host); worker message is unchanged vnext behavior |
| A host lacks bound-address reporting (optional post-GA check) | Allow fixed-port runs; reject `--port 0` before launch with guidance | After GA | — |
| A host reports its bound address (shipped in #5881, host `4.1055.100-rc.1` or later) | Report a valid nonzero address | GA | `HostListeningOutputTests` |
| A host's `HostListening` event is missing or invalid | Fail within a bounded time, clean up the host, and never report `:0` (#5881 follow-up) | After GA | — |
| A local host or v1 manifest has no provided-capability metadata | Do not assume it provides the capability | After GA | — |

Test the metadata and compatibility rules, package installation paths, and
stable upgrade/downgrade scenarios. Verify the preview reset/reinstall
instructions. For the host example, verify both a successful request to the
reported port and a fixed-port run with an older host.

## Open decisions

- **GA:** the CLI owner decides the
  [local development policy (D6)](#local-development-d6).
- **After GA:** How should Abstractions assembly versions represent prerelease builds so
  install and prune warnings remain useful?
- **After GA:** How will local host builds advertise capabilities, and how long should the CLI
  wait for a required host event?

## References

- [Coordination issue #5413](https://github.com/Azure/azure-functions-core-tools/issues/5413)
- [OS-assigned port PR #5881](https://github.com/Azure/azure-functions-core-tools/pull/5881)
- [Reporter writers PR #6224 (RC1 proof case)](https://github.com/Azure/azure-functions-core-tools/pull/6224)
- [Public package source and CLI mismatch #5624](https://github.com/Azure/azure-functions-core-tools/issues/5624)
- [Workload specification](workload-spec.md)
- [Package-layout specification](workload-package-layout.md)
