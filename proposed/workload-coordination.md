# Workload coordination and CLI/workload compatibility

**Status:** Proposed

**Issue:** [#5413](https://github.com/Azure/azure-functions-core-tools/issues/5413)

**Scope:** Azure Functions CLI v5, the Workload SDK, workload packages, and release coordination

## Decisions for review

The CLI and workloads stay independently versioned. This design lets a
workload say which CLI contract it was built for, and lets a CLI that can't
run it pick a version it can run, or skip it with a clear message, instead of
crashing.

The last column is the scope of the implementation,
[#6245](https://github.com/Azure/azure-functions-core-tools/pull/6245).

| Decision | Question | Recommendation | Why | Other options | What #6245 does |
| --- | --- | --- | --- | --- | --- |
| D1 | How does a workload say which CLI contract it was built for, and what does the CLI accept? | A version on its NuGet package type: `FuncCliWorkload` and, for RID implementations, `FuncCliWorkloadRidPackage`. The SDK stamps `1.0`; authors never set it. A missing version reads as `0.0`. The GA CLI accepts the range `0.0` to `1.0`, inclusive. | The package type already identifies a workload, and its version is standard NuGet metadata that authors can't set wrong. A range lets the CLI accept the packages it can run, including today's host, worker, extension bundle and template packages (`0.0`), and refuse packages built for a newer contract. It doesn't depend on how CLI versions sort, so dev, CI and release builds behave the same. | An exact list of supported versions (an earlier draft): it refuses today's host and worker packages, which have no version. A minimum CLI version in `workload.json`: it depends on how prerelease, dev and CI versions sort. The Abstractions assembly version: previews can share one assembly version. No declaration: keeps the RC1 crash. | Stamps `1.0` at pack. Reads the version from the `.nuspec` at install, update, `func setup`, host and worker auto-install and RID selection, before anything is copied, and refuses a version outside `0.0`-`1.0`. A workload the CLI loads code from is also checked at run time (D10). |
| D2 | Which paths pick the newest compatible version, and when does the CLI ask first? | Unpinned install and update, `func setup`, host and worker auto-install, and RID selection pick the newest compatible version. Pinned versions stay exact. Updates never downgrade. When the newest version needs a newer CLI and a person is at the console, `func workload install`, `func workload update` and `func setup` ask once, listing every affected workload; Enter means yes. Otherwise the CLI installs the compatible version and says why. See [Messages](#messages). | Users get a working version instead of an error, and a person at the console can choose to update the CLI first. Scripts, CI and auto-install get the same result without a prompt. Pinned requests still fail, so nobody gets a version they didn't ask for. | Never ask. Ask with No as the default (scripts would differ from people). Fail instead of falling back. | Falls back on all these paths, checks the RID package a pointer selects before deciding whether to ask, and checks an installed copy before reusing it. Asks this question once per command, only in an interactive console, and in `func setup` not with `--non-interactive`, `--yes`, `--format json` or `--check`. `func workload install` of an installed workload still asks whether to update instead before this question; merging the two is a follow-up. Host and worker auto-install during `func run` never asks. `func init` and `func new` don't install a missing stack: run `func setup` or `func workload install` first. |
| D3 | Which errors after load become compatibility errors? | Missing-member and type-load errors raised from workload code (`MissingMethodException`, `MissingFieldException`, `TypeLoadException`). Other errors keep today's behavior. | The RC1 Node failure happens after load, and a workload whose contract fits (D1, D10) can still call an API the running CLI lacks, for example one built from a branch between contract changes. Unrelated failures must keep their meaning. | Reclassify every error after load. Change nothing, which keeps the RC1 crash. | Matches the wider family (`MissingMemberException`, `TypeLoadException`, `ReflectionTypeLoadException`), and reports a compatibility error when registration knows which workload failed (while loading or in `Configure`) or a workload assembly is on the stack. Otherwise it keeps the unexpected-error message and adds a hint. |
| D4 | What does startup check? | Only what the recheck marker (D8) asks for. When the marker matches the running CLI and the installed workloads, startup reads no `.nuspec` or `workload.json`; it reads only the contract in each assembly it loads (D10). When it doesn't, startup checks every registered package that can run on this machine, including a meta package and the RID package a pointer selected, before it picks the live version. It reads the installed `.nuspec` first, even when `workload.json` is missing, and reads `workload.json` only when the contract version fits, then, for a workload the CLI loads code from, the contract in its assembly (D10), then reads the contract once more; if that read fails or finds another contract, the CLI decides on it and the check isn't clean. A contract outside the range is skipped with the newer-CLI message. An assembly with no contract is skipped with the older-CLI message, one with a newer contract with the newer-CLI message, and one whose contract differs from its `.nuspec` is damage. A `.nuspec` that can't be read right now (locked, or no read access) is skipped for that command, with a message to release the file or restore access. With a contract in range, a missing package folder, or a missing or damaged `.nuspec` or `workload.json`, is damage: that version is skipped with the command that reinstalls what the user installed (the pointer, for a RID package) from the same source. A package found missing or damaged while another CLI replaces it (`func workload install --force`) is read once more after that replacement finishes; one still being replaced when the wait ends is skipped for that command as being updated by another command, without the reinstall command. Before it warns about damage, the CLI reads `workloads.json` again and, if another CLI changed it during the check, checks once more. None of these writes the marker, but that one extra check can: when it finds the new registry clean and the registry doesn't change again, the CLI writes the marker. No marker is written while a replacement is pending or after one ran in a checked package's folder during the check, and putting a package back after a failed or interrupted replacement deletes it. No package scan, no network. Only the workload that fails is skipped. Warnings go to stderr. See [Startup states](#startup-states). | Install, update and setup already check every package. A store can still outlive the CLI that checked it, and CLIs that predate the marker can change it, so the CLI rechecks once after either change. A package the CLI can't read can't be part of a clean check, and one whose contract can't be read can't be shown to fit, so it doesn't run. | Recheck on every startup (costs every command). Trust the install-time check only (a downgraded CLI would load workloads it can't run). Treat a package without `workload.json` as declaring nothing (an earlier build): it loaded a `1.1` package whose manifest was removed and recorded a deleted package as checked. Load a package whose `.nuspec` can't be read, or skip meta packages (an earlier build): a locked `1.1` package ran while the lock lasted, and a `1.1` meta package was recorded as checked. Read the `.nuspec` twice and keep only the first result (an earlier build): a lock or a `1.1` contract written between the two reads loaded the package, and the `1.1` package was recorded as checked. Write the marker while another CLI's replacement is pending (an earlier build): its rollback put back a copy without `workload.json`, `workloads.json` didn't change, and the marker hid the damage. | Same. Only payload-free records (`metas` entries, which have no package folder) aren't read. Startup cost is measured against vnext with 20-run medians of `func --version`, `func --help`, `func workload list` and the first run after a change. |
| D5 | When do required capabilities ship? | After GA. They're added with a new contract version (`1.1`), so a GA CLI refuses those workloads from the `.nuspec`, before it reads `workload.json`, at install and in the startup recheck, even when `workload.json` is missing. One whose `.nuspec` can't be read doesn't run either. | No GA workload needs one, and the open questions in [Required capabilities (after GA)](#required-capabilities-after-ga) don't need answers for GA. Because the GA CLI accepts only up to `1.0`, adding them later stays safe. | Ship `requiredCapabilities` at GA in a new manifest schema (an earlier draft). | Not included. Removed in a dedicated commit so it can be restored after GA. Every install path and the startup recheck (D4) read the `.nuspec` first. |
| D6 | What happens to packages with no contract version? | They read as `0.0`, which is in range. Host, worker, extension bundle and template packages, which the CLI doesn't load code from, install and run. A workload the CLI loads code from also needs the contract in its assembly (D10): the RC1 and RC2 stacks have none, so they're refused at install with the older-CLI message and skipped at startup with the message to run `func workload update`. A registered package whose `.nuspec` is missing is damaged, not a package with no version: it's skipped with the reinstall command. | Today's host and worker packages have no contract version and work with the GA CLI; refusing them would strand every current user. The GA CLI refuses the RC1 and RC2 stacks and points to updated stacks, instead of loading code that may call an API it changed. Workloads packed with an older SDK are refused, including the previews on the public pre-release source (for example Python 1.0.0-rc.1). They must be rebuilt with this SDK. | Treat every package without a version as a preview package: refuse it and skip it at startup until updated (an earlier draft); that also refuses the host and worker packages. Accept the RC1 and RC2 stacks and rely on D3 (an earlier draft of this design): a stack that calls a changed API fails in the middle of a command. | Accepts them on every path, except a workload whose assembly has no contract (D10). |
| D7 | What are the rules for changing the contract? | Contract `1.0` freezes at GA. After GA, an additive change raises the maximum the CLI accepts (`1.1`), and workloads that need the addition are stamped `1.1`. A breaking change raises the minimum or adds `2.0`. Raising the minimum is itself breaking for users: it needs a new CLI major version or a published deprecation window. The CLI ships before the workloads that need it. | Each version the CLI accepts is a promise that workloads built for it keep working. Older CLIs refuse a workload that needs a newer contract before they load it. | Exact matching with an explicit list (an earlier draft). Capabilities for additive changes, which moves to after GA (D5). | Accepts `0.0`-`1.0`. The rules are a release and review process, not code. |
| D8 | When does the CLI recheck installed workloads? | When the CLI version or the installed workloads change. A marker file in the workload store, `workloads.check`, holds the full version (including build metadata) of the last CLI whose recheck was clean, the runtime identifier whose packages it checked, and a fingerprint of the registry it checked (the SHA-256 of `workloads.json`). The next command rechecks if the full CLI version, the runtime identifier or the bytes of `workloads.json` changed. The recheck skips any workload outside its range, or damaged, with a message, and the CLI writes the marker only when nothing was skipped, the registry still matches what it read, and no replacement is pending or ran in a checked package's folder during the recheck, so the message repeats until it's fixed. Putting a package back after a failed or interrupted replacement deletes the marker, because `workloads.json` doesn't change. | Users update and downgrade CLIs, and several CLIs share one store. Every CLI that adds, removes or updates a workload rewrites `workloads.json`, including RC1 and RC2, which don't know about the marker, so the fingerprint catches their changes unless a write leaves the bytes unchanged. The recheck reads only the packages for the CLI's runtime identifier, so a CLI of the same build on another one (an x64 and an Arm64 CLI sharing a store) checks its own. A command with a current marker compares it with the registry it already reads, so startup cost stays near zero. | Recheck on every startup. Never recheck. The CLI version only (an earlier draft): misses a package that RC1 or RC2 adds after the marker is written. A registry revision number: RC1 and RC2 don't write one. A marker without the runtime identifier (an earlier build): an x64 CLI's clean check vouched for an Arm64-only package it never read. Check every runtime identifier before writing the marker: reads packages this CLI never loads. | Writes and reads the marker as recommended. A write that leaves `workloads.json` byte-identical, or a package folder changed outside the CLI, isn't rechecked (see [Known limitations](#known-limitations)). |
| D9 | Which manifest format do workloads use? | `workload.json` stays v1, and the SDK writes v1 for every kind. v1 can still change before GA. The CLI ignores fields it doesn't know, so a later field that a CLI must understand comes with a contract version (D7). | Released RC1 and RC2 read v1. Nothing at GA needs a new manifest field; the package type version does the refusing. | A new manifest schema for every CLI-loaded workload (an earlier draft): released RC1 and RC2 would refuse the newest stacks with an unsupported-schema error. | The SDK writes v1 for every kind. The CLI reads only v1 and ignores unknown fields; a test keeps it that way. |

**Versioning after GA** (Jacob, 12/16): from GA, `Azure.Functions.Cli.Abstractions` follows strict semver. New APIs raise the minor version (5.1.0.0), and a breaking change raises the major (6.0.0.0). The API is frozen at GA (PublicAPI.Unshipped.txt moved to PublicAPI.Shipped.txt), so the build flags any change. The contract version moves with it: new APIs make it 1.1, and a breaking change makes it 2.0.

**D10. Runtime check** (requested by Jacob and Fabio, 12/16)

Recommendation: add it for GA, in #6245, and make it strict. Workloads packed with an older SDK are refused, including the previews on the public pre-release source (for example Python 1.0.0-rc.1). They must be rebuilt with this SDK.

- The package type version (D1) stays the contract for everything that can't open the payload: listing, search and picking the newest compatible version read it from the `.nuspec`.
- The SDK also writes the same contract into the workload's assembly, from the same property, as assembly metadata named like the package type (for example `[assembly: AssemblyMetadata("FuncCliWorkload", "1.0")]`).
- For every assembly the CLI loads from a workload, the CLI reads that attribute with System.Reflection.Metadata, without loading the assembly: at install, from the downloaded package before it's registered, and right before each load. A newer contract gets the newer-CLI message. No attribute means the workload was built before this SDK: it's refused with the older-CLI message (`func workload update`). An attribute that differs from the package's contract means the package changed after the build: it's treated as damaged, with the reinstall command.
- Packages the CLI doesn't load code from (host, workers, extension bundles, templates) aren't checked; with no package type version they still read as `0.0` (D6).
- Why not the `Azure.Functions.Cli.Abstractions` reference: every build so far references 5.0.0.0, so it can't tell a workload packed with an older SDK from a new one; the stamp can, and it's the same number as the package.
- Cost: one metadata read per workload load. The warm `func workload list` must not get slower.

How #6245 does it is in [Runtime check](#runtime-check).

**D11. Search shows which results need a newer CLI** (requested by Fabio, 12/16)

Recommendation: add it for GA, in its own PR on top of #6245.

- NuGet search returns only the package type name, not its version, so `func workload search` can't see the contract today.
- After search picks the rows to show (the newest version in each channel), it reads each row's `.nuspec` from the flat container (`{id}/{version}/{id}.nuspec`). That's one small request per row and no package download.
- A row whose contract is newer than this CLI supports is marked on the card with the newer-CLI wording, and the JSON output says so for each row.
- If a `.nuspec` can't be read, the row shows as it does today, and search doesn't fail.
- Limit: this catches a newer contract, not a newer `workload.json` schema. Install still checks both (D2).

**Implementation:** #6245 implements D1 to D10. D11 comes in its own PR on top of #6245. This design and #6245 are both ready for review.

### Startup states

What the startup recheck (D4) does with each registered package. The marker
(D8) is written only when no package was skipped, left unread or seen with two
different contracts, `workloads.json` didn't change during the check, and no
replacement is pending or ran in a checked package's folder during it. It
names the runtime identifier whose packages the check read. The load reads
the contract in each workload's assembly on every command, recheck or not
(D10); a refusal there deletes the marker.

| State of a registered package | Load or skip | What the CLI prints (stderr) | Marker written |
| --- | --- | --- | --- |
| Healthy: contract `0.0` to `1.0`, `.nuspec` and `workload.json` read, and for a workload the CLI loads code from, the same contract in its assembly | Load | Nothing | Yes, if the rest of the check is clean |
| Contract above `1.0` | Skip | Version 2.0.0 of the Python workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall python, then func workload install python. | No |
| A workload's assembly declares a contract above `1.0` | Skip | The newer-CLI message in the row above | No |
| A workload's assembly has no contract: built before the runtime check, such as the RC1 and RC2 stacks | Skip | Version 1.0.0-rc.2 of the Python workload was built for an older version of the Azure Functions CLI, so it wasn't loaded. Run func workload update python. | No |
| A workload's assembly declares another contract than its `.nuspec` | Skip | Version 1.4.0 of the Python workload can't be read (its assembly declares workload contract 1.0, but its package declares 0.0), so it wasn't loaded. Reinstall it with the command below.<br>func workload install &lt;package id&gt; --version 1.4.0 --exact --force | No |
| A workload's assembly is missing or isn't a .NET assembly, contract in range | Skip | The reinstall message in the row above | No |
| A workload's assembly can't be read right now, contract in range | Skip for this command | The message for a `.nuspec` that can't be read, in the next row | No |
| Contract can't be read (`.nuspec` locked, or no read access, at either read) | Skip for this command | Version 1.4.0 of the Python workload's package details couldn't be read (&lt;detail&gt;), so it wasn't loaded. Close any program that's using the file or restore read access, then run the command again. | No |
| Contract changes between its two reads | Decided on the second read, as in the rows above | As in the rows above | No |
| `.nuspec` missing or malformed | Skip | Version 1.4.0 of the Python workload can't be read (&lt;detail&gt;), so it wasn't loaded. Reinstall it with the command below.<br>func workload install &lt;package id&gt; --version 1.4.0 --exact --force | No |
| `workload.json` missing or malformed, contract in range | Skip | The reinstall message in the row above. A well-formed `workload.json` whose `$schema` this CLI doesn't support gets the newer-CLI message instead. | No |
| `workload.json` can't be read right now, contract in range | Load | Nothing | No |
| Package folder missing | Skip | The reinstall message | No |
| Package folder still moved aside by another CLI's replacement when the wait ends | Skip for this command | Version 1.4.0 of the Python workload is being updated by another command, so it wasn't loaded. Wait for that command to finish, then run this command again. | No |
| Healthy, while another CLI's replacement is pending or ran in its folder during the check | Load | Nothing | No; the next command rechecks |
| Physical meta package (`kind: meta`, with both files) | Checked like any other package; never activated | As in the rows above | As in the rows above |
| Payload-free record (a `metas` entry with no package folder) | Not read; never activated | Nothing | Doesn't prevent it |
| RID package behind a pointer | Checked like any other package | As in the rows above; the reinstall command names the pointer the user installed, not the RID package | As in the rows above |
| Package for another runtime identifier | Not checked; never activated | Workload '&lt;package id&gt;@1.4.0' targets runtime identifier 'linux-arm64', but this machine uses 'linux-x64'. Run 'func workload update &lt;package id&gt;' to install the matching implementation. | Doesn't prevent it; a CLI on that runtime identifier rechecks the package, because the marker names the one that was checked |
| Any command: the assembly of the workload about to load has no contract or a newer one (for example, it was replaced outside the CLI after a clean recheck) | Skip when it's loaded | The older-CLI or newer-CLI message above | No; the marker is deleted, so the next command rechecks |

- A skipped version warns only when no other installed version of that
  package loads; otherwise `func workload list` explains it.
- The reinstall command uses the source the package came from: `--source`
  for a package source other than the default, or the same file for a local
  package. It's printed alone on the next line, with nothing after it, so it
  can be pasted as printed (except a local path with shell characters; see
  [Known limitations](#known-limitations)). A source URL with credentials or
  a query isn't printed; a separate sentence asks for the same `--source`
  instead. It never suggests bypassing the signature check.
- Before it warns about a missing, damaged or unreadable package, the CLI
  reads `workloads.json` again. If another CLI changed it during the check,
  the CLI checks once more and warns only about what's still wrong (see
  [Known limitations](#known-limitations)).
- A package found missing or damaged while another CLI replaces it with
  `func workload install --force` isn't reported yet: the CLI waits for that
  replacement to finish, or restores one a crash interrupted, and reads the
  package once more. A contract that can't be read isn't read again; it's
  still skipped. If the replacement is still running when the wait ends, a
  package still moved aside is skipped for that command as being updated by
  another command, not with the reinstall command.
- The CLI writes no marker while any replacement is pending, or after one ran
  in a checked package's folder during the check. Putting a package back after
  a failed or interrupted replacement deletes the marker, because
  `workloads.json` doesn't change, and a startup whose own recovery did that
  rechecks.

## Summary

**Ships at GA (in RC3):**

- **Contract version.** Workloads already pack as NuGet package type
  `FuncCliWorkload`, and RID implementations as `FuncCliWorkloadRidPackage`.
  The SDK stamps version `1.0` on both. A package without a version reads as
  `0.0`.
- **Accepted range.** The GA CLI accepts contract versions `0.0` to `1.0`,
  inclusive. Packages with no version, such as today's host and worker
  packages, install and run.
- **Runtime check.** The SDK also writes the contract into the workload's
  assembly. The CLI reads it, without loading the assembly, at install, in the
  recheck and right before each load. Workloads built before this SDK, such as
  the RC1 and RC2 stacks, are refused with the older-CLI message (D10).
- **Everywhere a version is chosen.** Install, update, `func setup`, host and
  worker auto-install, RID selection and reuse of an installed copy check the
  `.nuspec` before anything is copied. Unpinned requests pick the newest
  compatible version, and a person at the console is asked first.
- **Recheck after a change.** A marker file in the workload store records the
  last CLI whose recheck was clean, its runtime identifier and the installed
  workloads it checked. When any of them changes, the next command rechecks
  them once and skips the ones it can't run.
- **Binary mismatches.** A missing-member or type-load error from workload
  code gets a compatibility message instead of a crash.
- **Search marks results that need a newer CLI** (D11), in its own PR on top
  of #6245.
- **`workload.json` stays v1.**

There is no minimum CLI version, and no required capabilities at GA.

**After GA:** required capabilities with contract `1.1`, the SDK stamping the
lowest contract a workload needs, and the other items in
[Waits until after GA](#waits-until-after-ga).

Only the [GA scope](#ga-scope) ships at GA. What isn't in RC3 isn't in GA.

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
version is stamped by the SDK, so it doesn't depend on an assembly version or
on the CLI's own version string. The runtime check (D10) reads the same
contract from assembly metadata the SDK writes, not from an assembly version.

## Goals and non-goals

**Goals**

- (GA) Let a workload declare the contract version it was built for, and keep
  a CLI from installing or loading a workload built for a newer contract.
- (GA) Check the contract in the code the CLI loads, not only in the package
  around it, and refuse workloads built before the contract existed (D10).
- (GA) Keep the host, worker, extension bundle and template packages that
  exist today, which have no contract version, working.
- (GA) Respect explicit version pins. For implicit selections, choose the
  newest compatible version, say why, and let a person at the console decline.
- (GA) Recheck installed workloads after the CLI changes.
- (GA) Explain missing-member and type-load failures raised from workload
  code. Leave other errors unchanged.
- (GA) Keep workload inventory, update and uninstall available for workloads
  that can't be loaded.
- (After GA) Let workloads require CLI capabilities, warn about differing
  Abstractions references, and let workloads advertise optional behavior.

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
version. The SDK stamps the version for every package it packs; authors never
set it. A package without a version attribute reads as `0.0`, as NuGet reads
it.

For a workload the CLI loads code from (`kind: workload`), the SDK also writes
the same version into the workload's assembly, from the same property, as
assembly metadata named like the package type:

```csharp
[assembly: AssemblyMetadata("FuncCliWorkload", "1.0")]
```

A RID implementation package's assembly uses `FuncCliWorkloadRidPackage`.
Packages the CLI doesn't load code from (host, workers, extension bundles,
templates) don't get it.

The contract covers everything a workload relies on in the CLI: the
Abstractions API, the manifest format, and the CLI behavior the workload
calls. Within one contract version, the CLI changes only compatibly.

### What the CLI accepts

The GA CLI accepts the range `0.0` to `1.0`, inclusive, for every package
kind. `1.0` and `1.0.0` are the same version.

| Contract version | Result |
| --- | --- |
| `0.0` (no version: today's host, worker, extension bundle and template packages, and the RC1 and RC2 stacks) | Accepted from the `.nuspec`. A workload the CLI loads code from also needs the same contract in its assembly; the RC1 and RC2 stacks have none, so they're refused (see [Runtime check](#runtime-check)). |
| `1.0` | Accepted |
| Above `1.0` (for example `1.1` or `2.0`) | Refused: needs a newer CLI |

A RID pointer and the RID package it selects are each checked, before the CLI
decides whether to ask (see [Asking first](#asking-first)).

### Where it's read

- **Install, update and setup:** from the `.nuspec` of each candidate package,
  before anything is copied. The CLI already reads the package types there to
  recognize workload packages. For a workload the CLI loads code from, it then
  reads the contract in its assembly from the same downloaded package (see
  [Runtime check](#runtime-check)).
- **Recheck (D8):** from the installed `.nuspec` of every registered
  package, including a meta package and the RID package a pointer selected,
  even when its `workload.json` is missing. The workload store keeps each
  package's `.nuspec`, including packages installed by RC1 and RC2, so no
  install-time record and no network access are needed. A registered package
  whose folder or `.nuspec` is missing is damaged and is skipped with the
  reinstall command; installs made by previews before 5.0.0-preview.7 didn't
  keep the `.nuspec`. A `.nuspec` that can't be read right now isn't loaded
  for that command. For a workload the CLI loads code from, the recheck also
  reads the contract in its installed assembly.
- **Load:** the contract in the assembly, right before the CLI loads it, on
  every command. The `.nuspec` isn't read again there.

In both places the contract version is checked before `workload.json` is read,
so a package built for a newer contract gets the newer-CLI message even when
this CLI can't read its manifest, or it has none.

Released RC1 and RC2 match package types by name only and ignore the version
(`src/Func/Workloads/Install/WorkloadPackageInspector.cs`). They install every
package, whatever its contract version (see
[Known limitations](#known-limitations)).

### Runtime check

D10 checks the code the CLI loads, not only the package around it.

**What's checked.** The CLI loads one assembly from each workload that runs
code in the CLI (`kind: workload`): the entry point named in `workload.json`.
The CLI reads that assembly's `AssemblyMetadata` attribute named like the
package type (`FuncCliWorkload`, or `FuncCliWorkloadRidPackage` for a RID
implementation package) with System.Reflection.Metadata, without loading the
assembly. Assemblies the runtime resolves from the package later, as the
workload's code uses them, aren't checked (see
[Known limitations](#known-limitations)). Host, worker, extension bundle and
template packages don't load code into the CLI and aren't checked.

**Outcomes,** in this order:

| Entry assembly | Install, update, setup and auto-install | Startup |
| --- | --- | --- |
| No attribute: built before this SDK, such as the RC1 and RC2 stacks | Refused as built for an older CLI; an unpinned request tries older versions | Skipped with the message to run `func workload update` |
| A contract above `1.0` | Refused as needing a newer CLI, like a newer `.nuspec`; an unpinned request picks the newest version that passes both checks, and a person at the console is asked first | Skipped with the newer-CLI message |
| A contract in range that differs from its `.nuspec`: the package changed after the build | Refused as damaged | Skipped as damaged, with the reinstall command (recheck) |
| Missing, not a .NET assembly, or an attribute value that isn't a version | Refused as damaged | Skipped as damaged, with the reinstall command (recheck) |
| The same contract as its `.nuspec`, in range | Installed | Loaded |

**Where.**

- **Install, update, setup and auto-install:** from the downloaded package,
  after its `.nuspec` and `workload.json` and before anything is copied or
  registered. A RID pointer has no code; the RID package it selects is
  checked.
- **Recheck (D4, D8):** for every registered workload that loads code,
  including versions that won't be the live one, after its `workload.json`.
  The marker is written only when every check passed, so it also vouches that
  each assembly's contract matched its `.nuspec`.
- **Load, on every command:** right before the CLI loads the assembly, it
  reads the attribute again and checks the range, so code that changed after
  the recheck (for example, an assembly replaced outside the CLI) doesn't run
  if it has no contract or a newer one. The `.nuspec` isn't read on this path;
  the install and the recheck compare the two. A refusal here skips the
  workload for this command, shows it as `(incompatible)` in
  `func workload list`, and deletes the marker, so the next command rechecks.

**Cost.** One metadata read per workload load, of the file the CLI loads
next. A warm `func workload list` must not get slower; #6245 measures it.

**Why not the Abstractions reference.** Every build so far references
`Azure.Functions.Cli.Abstractions` 5.0.0.0, so the reference can't tell a
workload packed with an older SDK from a new one. The stamp can, and it's the
same number as the package. From GA, the contract version moves with the
Abstractions version (see Versioning after GA under
[Decisions for review](#decisions-for-review)).

## Manifest

`workload.json` stays v1 (`https://aka.ms/func-workloads/package/v1/schema.json`),
and the SDK writes v1 for every kind.

v1 can still change before GA. The CLI ignores `workload.json` fields it
doesn't know, and a test keeps it that way. After GA, a new field that a CLI
must understand comes with a new contract version, so an older CLI refuses the
workload from its `.nuspec` before it reads the field.

`workload.json` and the `.nuspec` package type are authoritative. NuGet tags
may be discovery hints but don't authorize installation. Don't use NuGet
dependencies to install a second copy of an assembly the CLI already supplies,
such as Abstractions.

## Where it's checked

### Version selection

For install, update or setup without an explicit version, enumerate available
versions in descending NuGet version order within any profile, dependency
range or channel constraints. Check candidates until the newest compatible
version is found. Compatible means: a contract version in range, a manifest
schema this CLI supports, a valid package structure, and for a workload the
CLI loads code from, the same contract in its assembly (D10).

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

### Asking first

When the newest version needs a newer CLI and an older version works, the CLI
asks before it installs the older version, under these rules:

1. **Only when a person is at the console:** an interactive console, and in
   `func setup` not with `--non-interactive`, `--yes` or `--format json`, or
   with `--check`, which installs nothing. `func workload install` and
   `func workload update` have none of these options.
2. **Enter means yes,** the same result as with no prompt. If the answer can't
   be read, the CLI treats it as yes.
3. **Only in `func workload install`, `func workload update` and `func setup`,**
   once per command, listing every affected workload. Host and worker
   auto-install during `func run` never asks. `func init` and `func new`
   don't install a missing stack: run `func setup` or
   `func workload install` first. `func workload install` of
   a workload that is already installed first asks whether to update instead,
   so that path can show two questions; merging them is a follow-up.
4. **Not when there's nothing to install:** if the newest compatible version
   is already installed, the CLI shows the note only.
5. **On n,** the command installs nothing, shows a message and exits with an
   error.

### Recheck after a change

The marker file `workloads.check`, next to `workloads.json` in the workload
store, has three lines: the full version of the last CLI whose recheck was
clean, build metadata included (for example
`5.0.0-rc.3+693303ea6fd7159b1dcc82e940df8be9a90c4a81`), the runtime identifier
whose packages that recheck read (for example `win-x64`), and a fingerprint of
the registry it read (`sha256:` and the hash of `workloads.json`, or `none`
when there is no registry).

Every CLI that adds, removes or updates a workload rewrites `workloads.json`,
including RC1 and RC2, which don't know about the marker.

At startup:

- **A replacement marker exists** (another CLI's `--force` reinstall is
  running, or a crash interrupted one): take the registry lock, waiting up to
  3 seconds, and restore what a crash left. Then recheck, even if the marker
  matches, when that recovery moved a payload or the wait ended first. A
  package still moved aside after one more wait is skipped for this command
  as being updated by another command, without the reinstall command, and no
  marker is written. With no replacement marker, startup takes no lock.
- **Marker matches the running CLI, its runtime identifier and the registry:**
  no recheck. The command compares the marker with the registry it already
  reads, so it reads no `.nuspec`, no `workload.json` and no other file; the
  load reads the contract in each assembly it loads (D10). Install, update and
  setup checked every package this CLI put in the store.
- **Marker is missing, names another CLI or runtime identifier, or the registry
  changed:** read the installed `.nuspec` of every registered package that can
  run on this machine (the current runtime identifier), including a meta
  package, the RID package a pointer selected and a package whose
  `workload.json` is missing, before picking the live version of each package,
  and read `workload.json` only when the contract version fits, then, for a
  workload the CLI loads code from, the contract in its assembly (D10). A
  package outside the range is skipped, and
  so is one whose `.nuspec` can't be read right now. With a contract in range,
  a missing package folder or `.nuspec`, or a missing or damaged
  `workload.json`, is damage, and the package is skipped with the
  reinstall command. When an older installed version of the
  same package is compatible, it loads instead, and `func workload list`
  explains the skipped version; otherwise the workload is skipped with a
  warning on stderr, and the other workloads keep working. See
  [Startup states](#startup-states).
- **Write the marker** only when nothing was skipped, so the message repeats
  on every command until it's fixed. Before writing, the CLI reads the
  registry again; if another CLI changed it during the recheck, the CLI
  writes nothing and the next command rechecks. It also writes nothing while
  a replacement marker exists, or when a checked package's folder changed
  after the CLI began reading that package (a replacement and its rollback
  both rename a version folder there). The marker records the
  fingerprint the recheck read, so a change after it's written is caught too.
  The marker is written when the store exists, even if it's empty; a missing
  store isn't created, and a failure to write the marker is ignored.

The next command rechecks if the full CLI version, the runtime identifier or
the bytes of `workloads.json` changed, or after a failed or interrupted
replacement put a package back, which deletes the marker. A write that leaves those bytes
unchanged, and a package folder changed outside the CLI, aren't rechecked (see
[Known limitations](#known-limitations)). Two CLIs on different runtime
identifiers that share a store each check only their own packages, so each
rechecks once when they take turns.

A `.nuspec` that can't be read right now (for example, because it is locked
or has no read access) isn't loaded for that command, because its contract
decides whether this CLI may run the package; the message says to close the
program using the file or restore read access, and the check isn't clean. The
contract is read again after `workload.json`: if that read fails, the package
is skipped the same way, and if the contract changed, the CLI decides on the
new one and the check isn't clean. A
`workload.json` that can't be read right now, after the contract fits, keeps
today's loading behavior, and the check isn't clean either. A damaged one, a
missing `.nuspec` or `workload.json`, or a missing package folder is skipped
with the reinstall command, and the check isn't clean. Before it warns about
any of these, the CLI reads `workloads.json` again; if another CLI changed
it during the check, the CLI checks once more and warns only about what's
still wrong. A package that another CLI is replacing at that moment is read
once more after the replacement finishes; one still being replaced when the
wait ends is skipped as being updated. Physical meta packages are checked
like any other package; only payload-free records, which have no package
folder, aren't read.

### Errors after load

A missing-member or type-load error raised from workload code while loading,
during `Configure`, or later (for example, the #6224 post-action) names the
workload and version, states the running CLI version, and says to update the
CLI or the workload (D3). The original exception stays in `--verbose` output.
This also covers a workload whose contract fits, in its package and its
assembly (D10), but whose code still calls an API the running CLI lacks.

### Inventory

`func workload list` shows skipped workloads in the default and
`--all-versions` views marked `(incompatible)`, with the reason. The JSON
output adds an `incompatibleReason` field and keeps stdout valid JSON.
Incompatible rows are never reported as loaded. Update and uninstall work on
every installed workload, including skipped ones.

## Messages

Examples use Python: `2.0.0` needs a newer CLI, and `1.4.0` is the newest
version that works with this CLI. The CLI shows the prompts' `[Y/n]` as
`[y/n] (y)`, its usual confirm style.

| Situation | Message |
| --- | --- |
| Prompt (install, update or setup, a person at the console) | The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI. Would you like to install Python 1.4.0 instead? [Y/n] |
| Prompt, several workloads | The latest versions of the Python (2.0.0) and Node.js (5.0.0) workloads require a newer version of the Azure Functions CLI. Would you like to install Python 1.4.0 and Node.js 4.2.0 instead? [Y/n] |
| Answer n | Nothing was installed. Update the Azure Functions CLI, then run the command again. |
| No prompt (scripts, CI, auto-install, or after yes) | Installed Python 1.4.0. The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI. |
| Already on the newest compatible version | Python 1.4.0 is the latest version that works with this CLI. The latest version of the Python workload (2.0.0) requires a newer version of the Azure Functions CLI. |
| Pinned (`func workload install python --version 2.0.0`), or a local package file | Version 2.0.0 of the Python workload requires a newer version of the Azure Functions CLI. Update the CLI and try again. |
| No version works with this CLI | No version of the Python workload works with this CLI. The latest version (2.0.0) requires a newer version of the Azure Functions CLI. Update the CLI and try again. |
| Recheck skips an installed version | Version 2.0.0 of the Python workload requires a newer version of the Azure Functions CLI, so it wasn't loaded. Update the CLI, or run func workload uninstall python, then func workload install python. |
| Workload built before the runtime check (no contract in its assembly, D10), pinned or a local package file | Version 1.0.0-rc.2 of the Python workload was built for an older version of the Azure Functions CLI. Install a newer version of the workload and try again. |
| The same, unpinned, when no version passes | No version of the Python workload works with this CLI. The latest version (1.0.0-rc.2) was built for an older version of the Azure Functions CLI. |
| The same, installed: the recheck or the load skips it | Version 1.0.0-rc.2 of the Python workload was built for an older version of the Azure Functions CLI, so it wasn't loaded. Run func workload update python. |
| A package whose assembly declares another contract than its `.nuspec`, at install (D10) | Version 1.4.0 of the Python workload can't be installed: its assembly declares workload contract 1.0, but its package declares 0.0. Pack it again with the Workload SDK, or install another version of the workload. |
| Workload code is missing a method or type (D3) | Python 1.4.0 was built for a different version of the Azure Functions CLI than 5.0.0 and can't run (Method not found: ...). Update the CLI, or run func workload update python. |

When no version is found at all, the message says whether only prerelease
versions exist (and only then suggests `--prerelease`) or no workload with
that name is on the package source. When the package source can't be reached,
the message says to check the network or proxy and the `--source` value, then
try again.

## Release and change rules

### Publishing rule

Publish a workload that needs contract N only after a CLI that accepts N is
released. At GA this is a manual step in each workload's release checklist;
after GA the workload release pipeline can check it.

### Changing the contract

- Contract `1.0` freezes at GA.
- After GA, an additive change raises the maximum the CLI accepts (`1.1`).
  Workloads that need the addition are stamped `1.1`; older CLIs refuse them.
- A breaking change raises the minimum or adds `2.0`. Raising the minimum is
  itself a breaking change for users: it needs a new CLI major version or a
  published deprecation window.
- The CLI ships before the workloads that need it (publishing rule).
- From GA, `Azure.Functions.Cli.Abstractions` follows strict semver, and the
  contract version moves with it (see Versioning after GA under
  [Decisions for review](#decisions-for-review)).

Packages packed for RC3 already declare `1.0`, in the package and in the
assembly, so a change between RC3 and GA that breaks them must be avoided, or
those packages must be republished.

### Merge order

#6256 (post-action outputs as `IDirectory`/`IFile`) merged before #6245, as
planned. #6256 changes the post-action API that the stacks call. A build with
#6245 but without #6256 would accept `1.0` but lack that API, so it would
accept stacks built after #6256 and fail at the post action. With #6256 merged
first, every build that accepts `1.0` has the API that `1.0` ships with.

### Release order

**RC3:**

1. Publish the RC3 CLI.
2. Publish the RC3 stacks right after it: contract `1.0` in the package and
   in the assembly, v1 manifests. The RC3 CLI refuses the RC2 stacks (D10),
   so it can't install a stack until the RC3 stacks are published.
3. The RC3 release notes tell RC1 and RC2 users to update the CLI before they
   install or update stacks, and to run `func workload update` for stacks
   they installed with RC1 or RC2.

**GA:** publish the GA CLI, smoke-test it with all six stacks, then publish
the stacks. The workload release owner confirms the publishing rule before
each workload release. No version step is needed: the GA CLI and the GA stacks
agree on contract `1.0`, whatever version a CLI build reports.

**GA sign-off pairs.** Test the shared store with released or
release-candidate builds, and record the versions and results:

| CLI | Stacks | Expected |
| --- | --- | --- |
| RC2 | RC3 stacks (contract `1.0`) | Install. A stack that calls an API RC2 lacks (the #6256 post-action API) fails with today's missing-method error; the release notes tell users to update the CLI first |
| RC3 | RC2 stacks (no contract version, no contract in the assembly) | Refused at install with the older-CLI message; an RC2 stack already installed is skipped at startup with the message to run `func workload update` (D10) |
| RC3 | RC3 stacks | Install, `func init`, `func new` and `func run` work |
| GA | RC3 and GA stacks | Same as RC3 |
| GA | A stack stamped `1.1` | Refused at install with the pinned message; an unpinned install asks (person at the console) or installs the newest `1.0` version with the note |
| A newer CLI that accepts `1.1`, then GA, one shared store | A `1.1` stack installed by the newer CLI | GA's first command rechecks, skips it with the recheck message and keeps showing it until it's fixed; the newer CLI loads it |
| GA, then RC2, then GA, one shared store | A `1.1` stack installed by RC2 after GA's marker was written | GA's next command rechecks, because the registry changed, and skips it with the recheck message |
| RC3, then GA, then RC3, one shared store | RC3 stacks | `func workload list` after each switch shows the same entries; each switch rechecks once; nothing is lost |

Stable-to-stable upgrade and downgrade (N, N+1, N) is tested the same way
after the first stable release.

### Known limitations

- **CLIs released without the check.** RC1 and RC2 can't learn a new rule from
  a package. They ignore the package type version and read v1 manifests, so
  they install every new package, including ones built for a newer contract.
  A package that calls an API they lack fails at runtime with today's
  missing-method error. Users update the CLI or pin an older workload version.
  RC3 has the same limitation if #6245 misses it, which is why the check must
  ship in RC3.
- **Changes the fingerprint can't see.** The fingerprint covers the bytes of
  `workloads.json`. A write that leaves them unchanged isn't rechecked: for
  example, RC2 reinstalling a local package of the same version with
  `--force`, which can replace it with one built for a newer contract. A
  package folder changed outside the CLI (edited, replaced or deleted) isn't
  rechecked either until the CLI version or `workloads.json` changes; the CLI
  finds the problem only when it loads or uses the package. When it loads a
  workload, it reads the contract in the entry assembly first, so an assembly
  replaced with one that has no contract or a newer one doesn't run (D10); an
  assembly whose contract still fits but no longer matches its `.nuspec`
  isn't found until the next recheck. Published package
  versions can't change, so only locally built packages that reuse a version
  can differ; one that calls an API the CLI lacks fails with the D3 message.
  Deleting `workloads.check` makes the next command recheck.
- **The runtime check reads the entry assembly only.** The CLI loads one
  assembly from each workload, the entry point named in `workload.json`; the
  runtime loads the others from the package as the workload's code uses them,
  and they aren't checked. They aren't built with the Workload SDK, so they
  can't carry the contract; the entry assembly carries it, and the install and
  the recheck tie it to the package's `.nuspec` (D10).
- **Installs running at the same time.** Installs, updates and uninstalls
  change the store under a lock on `workloads.json`. A `--force` reinstall of
  an installed version renames its folder aside, moves the new copy in and
  updates `workloads.json` under that lock, and marks the replacement while it
  runs; a crash in between is restored by the next command. A normal startup
  takes no lock: with no replacement marker, the recheck only reads. When a
  marker exists, startup recovery takes the lock, waiting up to 3 seconds.
  Before the recheck warns about a missing or damaged package, it waits up to
  3 seconds more for that package's replacement to finish, or restores one a
  crash interrupted, and reads the package once more; it also reads
  `workloads.json` again and checks once more if it changed. So an install,
  update, uninstall or `--force` reinstall in another CLI doesn't cause a
  false damage warning. If another CLI still holds the lock when a wait ends,
  a package still moved aside is skipped for that command as being updated by
  another command, without the reinstall command, and the CLI writes no
  marker while any replacement is pending. A rollback or recovery that puts a
  package back deletes the marker, so the next command checks the copy that's
  there. One window remains: a `--force` reinstall by RC1 or RC2, which delete
  the folder before they move the new copy in and don't mark the replacement.
  A recheck at that moment warns once that the package is damaged; the next
  command finds it healthy.
- **An x64 and an Arm64 CLI sharing one store.** The store keeps one
  implementation of each pointer version, whatever its runtime identifier.
  When an x64 and an Arm64 CLI share a store, installing a host or worker
  pointer in one (with `func setup`, auto-install or `func workload install`)
  replaces the other's implementation of that version, so the other CLI
  reinstalls its own the next time it needs it. This comes from vnext, not
  from these checks. Give each architecture its own workload store when both
  are used side by side. Per-runtime-identifier ownership comes after GA.
- **Local repair paths with shell characters.** For a package installed from
  a local file, the reinstall command puts the file's path in double quotes.
  PowerShell expands `$` and a backtick inside double quotes, and cmd expands
  `%` (and `!` with delayed expansion), so a path that contains one of these
  characters can't be pasted as printed. Users rerun their original local
  install with `--force`, quoting the path the way their shell needs. The
  signature check is unchanged.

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
local host build without metadata. As a #5881 follow-up, the CLI should also
fail within a bounded time and clean up the host if the event is invalid or
never arrives. Neither is part of the GA scope.

## GA scope

The RC1 + #6224 case above must not be possible with the GA CLI and GA
workloads. #6224's member names are examples; no GA item depends on #6224
merging.

### Ships by GA

1. **Contract version.** The SDK stamps `FuncCliWorkload` `1.0` and
   `FuncCliWorkloadRidPackage` `1.0`. The CLI accepts `0.0` to `1.0` and reads
   the version from the `.nuspec` (D1, D6).
2. **Runtime check.** The SDK writes the same contract into the workload's
   assembly. The CLI reads it at install, in the recheck and right before
   each load, without loading the assembly, and refuses workloads built
   before this SDK (D10).
3. **Checked wherever a version is chosen or reused.** Install, update,
   `func setup`, host and worker auto-install, RID selection and reuse of an
   installed copy check each package before they copy it, pick the newest
   compatible version for unpinned requests, and say why (D2).
4. **Asking first** in `func workload install`, `func workload update` and
   `func setup` when a person is at the console (D2).
5. **Recheck after a CLI or workload change** with the `workloads.check`
   marker, which holds the CLI version, its runtime identifier and a
   fingerprint of the installed workloads (D4, D8).
6. **Binary mismatches get a compatibility message** (D3).
7. **`func workload list` shows why** a workload was skipped, in text and
   JSON.
8. **`func workload search` marks rows that need a newer CLI,** on the card
   and in JSON, from each shown row's `.nuspec` (D11, in its own PR on top of
   #6245).
9. **Messages** as in [Messages](#messages), including the prerelease and
   unreachable-source messages.
10. **`workload.json` stays v1**, and the CLI ignores fields it doesn't know
    (D9).
11. **Release steps:** the publishing rule in each workload's release
    checklist, the RC3 release order, and the release notes.
12. **Docs:** [workload-spec.md](workload-spec.md),
    [workload-package-layout.md](workload-package-layout.md) and the
    workload authoring guide describe the package type with its version and
    the contract in the assembly.

### Waits until after GA

| Deferred | Why it can wait |
| --- | --- |
| Required capabilities, with contract `1.1` (see below) | No GA workload needs one; the GA CLI refuses `1.1` workloads from the `.nuspec` and from the assembly |
| Checking the other assemblies in a workload package | They aren't built with the Workload SDK; the entry assembly carries the contract, and the install and the recheck tie it to the package (D10) |
| The SDK stamping the lowest contract a workload needs | At GA there is one contract, `1.0` |
| Reading only the `.nuspec` before download | Optimization; the full package is checked today, before anything is copied |
| Abstractions assembly-reference warnings at install, update and prune | Diagnostic only; the contract version is the enforcement |
| Verbose detail and recovery guidance for other assembly-loading failures | Missing-member and type-load errors, the RC1 failure mode, already get them at GA |
| Provided capabilities and an up-front `--port 0` host check | #5881 shipped with a documented minimum host version |
| A bounded failure when the host's `HostListening` event is missing or invalid (#5881 follow-up) | The shipped host reports its address |
| Meta-package member selection and per-member checks | No install path installs meta-package members at GA |
| Release-pipeline check of the publishing rule | A manual release-checklist step covers it at GA |
| Lazy per-command loading and transactional `Configure` rollback (#4948) | The checks keep known-incompatible code from running |
| One question when `func workload install` of an installed workload updates it instead | Both questions are clear, and the second appears only when the newest version needs a newer CLI |
| A damaged-package note in `func workload list` that gives the reinstall command, with the path and parser error only in verbose output | The startup warning already gives the reinstall command; the list note gives the uninstall command for a version an older one replaced |
| A reinstall command for a local path with `$`, a backtick, `%` or `!` that pastes as printed in PowerShell and cmd, for example by printing the exact path and asking users to rerun their local install with `--force` | Such paths are rare; users can rerun their original install command (see [Known limitations](#known-limitations)) |
| Per-runtime-identifier ownership, so an x64 and an Arm64 CLI sharing a store each keep their own implementation of a pointer version | Separate stores work side by side; a shared store costs a reinstall when the other architecture runs (see [Known limitations](#known-limitations)) |

### Required capabilities (after GA)

A workload may need a CLI behavior that a later CLI adds compatibly. After GA,
a workload lists the capabilities it needs in `workload.json`
(`requiredCapabilities`), and the SDK stamps contract `1.1`, so a GA CLI
refuses it from the `.nuspec` before it reads the field. A CLI that accepts
`1.1` checks that it provides every listed capability.

Open questions:

- **What a workload needs, and who provides it:** the CLI only, or also other
  workloads (for example, a host workload advertising bound-address
  reporting). Provided capabilities may be checked per operation rather than
  per package.
- **IDs:** naming, versioning and who owns the list. A prototype used
  lowercase, dot- or hyphen-separated identifiers ending in a version segment,
  such as `functions-reporter.raw-writers.v1`.
- **How the SDK stamps the lowest contract a workload needs:** `1.0` when it
  lists no capabilities, `1.1` when it lists any, and whether the SDK derives
  capabilities from the APIs a workload uses.

## Acceptance criteria

"Checked by" names the #6245 test classes, a real run, or a release step.

| Scenario | Expected outcome | When | Checked by |
| --- | --- | --- | --- |
| A package declares contract `1.0` | Install and load it | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests`; real run |
| A host, worker, extension bundle or template package has no contract version (`0.0`) | Install and use it; the runtime check doesn't apply | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests`; real run (the signed host from the public pre-release source) |
| A workload the CLI loads code from has no contract in its assembly (built before this SDK: the RC1 and RC2 stacks) | Refuse it at install with the older-CLI message; skip it at startup with the message to run `func workload update`; don't write the marker | GA | `WorkloadPackageInspectorTests`, `WorkloadInstallerCompatibilityTests`, `CliHostFactoryTests`; real run (an RC2-format stack) |
| A workload's assembly declares a contract above `1.0` | Refuse it at install with the newer-CLI message, as for the `.nuspec`; skip it at startup and at load | GA | `WorkloadPackageInspectorTests`, `CliHostFactoryTests`, `WorkloadLoaderTests` |
| A workload's assembly declares a contract in range that differs from its `.nuspec` | Refuse it at install as damaged; skip it in the recheck as damaged, with the reinstall command | GA | `WorkloadPackageInspectorTests`, `CliHostFactoryTests` |
| A loaded workload's assembly loses its contract or gets a newer one after a clean recheck | Skip it when it's loaded, with the older-CLI or newer-CLI message; `func workload list` shows it as `(incompatible)`; delete the marker | GA | `CliHostFactoryTests` |
| A package declares `1.1` or `2.0` | Refuse it at install, update, setup, auto-install and RID selection before copying; skip it in implicit selection | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCompatibilityTests`, `SetupRunnerTests`, `HostWorkloadResolverTests`; real run |
| The SDK packs a workload | The `.nuspec` declares `FuncCliWorkload` `1.0` (`FuncCliWorkloadRidPackage` `1.0` for RID packages), the workload's assembly carries the same name and version as `AssemblyMetadata`, and `workload.json` is v1 | GA | `WriteWorkloadJsonTests`, `WorkloadAssemblyContractTests`, `WorkloadPackageContractTests`; real run (pack the six stacks) |
| `workload.json` has a field the CLI doesn't know | Read it and ignore the field | GA | `WorkloadMetadataReaderTests` |
| A newer version is incompatible but an older one is compatible | Unpinned install, update (including RID pointers), setup and host/worker auto-install pick the newest compatible version and say why | GA | `WorkloadInstallerCompatibilityTests`, `SetupRunnerTests`, `HostWorkloadResolverTests` |
| The same, with a person at the console | `func workload install`, `func workload update` and `func setup` ask once, listing every affected workload; Enter or an unreadable answer means yes; n installs nothing and fails | GA | `WorkloadInstallCommandTests`, `WorkloadUpdateCommandTests`, `SetupRunnerTests`; real run |
| The same, without a person at the console (redirected, `--non-interactive`, `--yes`, `--format json`, auto-install) | No prompt; install the compatible version with the note | GA | `WorkloadInstallCommandTests`, `SetupRunnerTests`, `HostWorkloadResolverTests`; real run |
| The newest compatible version is already installed | No prompt; show the note | GA | `WorkloadInstallCommandTests`, `WorkloadUpdateCommandTests` |
| A pointer fits but the RID package it selects needs a newer CLI | Treat the workload version as needing a newer CLI: ask at the console, or install the newest version whose pointer and RID package both fit; n installs neither package | GA | `WorkloadInstallerCompatibilityTests`; real run |
| `func workload install` of an installed workload, yes to updating instead, then n | Nothing changes; the decline message and exit 1, without a stack trace | GA | `WorkloadFallbackPromptTests` |
| A pinned or forced install, or a local file, is incompatible | Refuse it without changing the installation; `--force` doesn't bypass the check | GA | `WorkloadInstallerCompatibilityTests`; real run |
| An installed copy about to be reused is incompatible | Check it before reuse; don't change ownership | GA | `WorkloadInstallerCompatibilityTests` |
| No candidate is compatible for install, update or setup | Fail, or leave the installation unchanged for update, with the reason | GA | `WorkloadInstallerCompatibilityTests`, `SetupRunnerTests` |
| An update's newest compatible candidate is older than the installed version | Don't downgrade; explain why | GA | `WorkloadInstallerCompatibilityTests` |
| The first command after a CLI version change | Recheck the installed `.nuspec` files; skip what doesn't fit with the message; write the marker only when nothing was skipped | GA | `CliHostFactoryTests`; real run |
| The first command after another CLI, including RC1 or RC2, adds, removes or updates a workload | Recheck, because the registry fingerprint changed; skip what doesn't fit with the message | GA | `CliHostFactoryTests`; real run |
| The registry changes while a recheck runs | Don't write the marker; the next command rechecks | GA | `CliHostFactoryTests` |
| A command when the marker matches the running CLI and the registry | No recheck; read no `.nuspec`, no `workload.json` and no other file, except the contract in each assembly it loads (D10); a warm `func workload list` doesn't get slower | GA | `CliHostFactoryTests`; startup medians |
| The marker was written by a CLI of the same build on another runtime identifier | Recheck this runtime identifier's packages; skip what doesn't fit; don't write the marker after a skip | GA | `CliHostFactoryTests`, `WorkloadCheckMarkerTests` |
| The store exists but is empty, or doesn't exist | Write the marker in an existing store; never create a missing one | GA | `CliHostFactoryTests` |
| A package declares a newer contract and has a manifest this CLI can't read, or none | Refuse it at install, or skip it at startup, as needing a newer CLI; don't write the marker | GA | `WorkloadInstallerCompatibilityTests`, `CliHostFactoryTests` (including a RID package a pointer selected) |
| A registered package's folder, `.nuspec` or `workload.json` is missing, and its contract fits | Skip it as damaged with the reinstall command alone on the next line, pasteable as printed; don't write the marker | GA | `CliHostFactoryTests`, `WorkloadMetadataReaderTests`; real run |
| A registered package's `.nuspec` can't be read right now (locked, or no read access) | Skip it for that command with the message to release the file or restore access; don't write the marker; the next command checks it again | GA | `CliHostFactoryTests` |
| A registered package's `.nuspec` is locked, or its contract changes to `1.1`, after the first read and before the second | Skip it with the unreadable or newer-CLI message; a contract that changes but still fits loads; don't write the marker | GA | `CliHostFactoryTests` |
| A physical meta package declares `1.1` | Skip it with the newer-CLI message; activate nothing through it; don't write the marker | GA | `CliHostFactoryTests` |
| The RID package behind a pointer is damaged | The reinstall command names the pointer and its source; following it keeps the pointer as the only owner, so uninstalling the pointer removes the worker | GA | `WorkloadCompatibilityCheckerTests`, `WorkloadInstallerCatalogTests`, `CliHostFactoryTests`; real run |
| Another CLI installs, updates or removes a workload while the recheck runs | Read `workloads.json` again before warning about damage; warn only about what's still damaged | GA | `CliHostFactoryTests` |
| Another CLI reinstalls a workload with `--force` while the recheck reads it | Wait for the replacement, or restore one a crash interrupted, and read the package once more; warn only if it's still damaged; a contract that can't be read is still skipped | GA | `CliHostFactoryTests`; real run |
| Another CLI's replacement is still running when startup's wait ends | Skip a package still moved aside as being updated by another command, without the reinstall command; load a new copy already in place; don't write the marker | GA | `CliHostFactoryTests`; real run |
| A replacement rolls back, or recovery puts a package back, and `workloads.json` doesn't change | Delete the marker; the next command checks the restored copy and skips it with the reinstall command if it's damaged | GA | `WorkloadDirectoryReplacerTests`, `WorkloadDeploymentServiceTests`, `CliHostFactoryTests`; real run |
| The only installed version is incompatible and `workload list --format json` runs | The warning goes to stderr; stdout parses as JSON with `incompatibleReason` | GA | `WorkloadListCommandTests`; real run |
| An installed newer version is incompatible beside an older compatible one | Load the compatible version; `workload list` explains the skipped one | GA | `CliHostFactoryTests`, `WorkloadListCommandTests` |
| Workload code throws a missing-member or type-load error while loading, during `Configure`, or later (the RC1 + #6224 case) | Report the workload, its version, the running CLI version and how to recover | GA | `UnexpectedErrorReporterTests`, `CliHostFactoryTests` |
| A workload command fails after loading for another reason | Keep existing error behavior | GA | `UnexpectedErrorReporterTests` |
| `func workload search` shows a version whose contract is newer than this CLI accepts (D11) | Mark the row on the card with the newer-CLI wording, and say so for that row in JSON; a `.nuspec` that can't be read leaves the row as today, and search doesn't fail | GA | Tests in the D11 PR on top of #6245 |
| No version is found, or only prereleases exist | Suggest `--prerelease` only when a prerelease exists | GA | `WorkloadPackageSourceTests` |
| The package source can't be reached during install | Say what to check and to retry | GA | `WorkloadInstallCommandTests` |
| `func run --offline` and no compatible host or worker is installed | Download nothing; say `--offline` prevented the install | GA | `HostWorkloadResolverTests` |
| RC1 or RC2 meets an RC3 stack | Installs; the release notes tell users to update the CLI first | GA | GA sign-off pairs |
| A workload needs a contract no released CLI accepts | Hold the workload until that CLI is released | GA | Manual release-checklist step; pipeline check after GA |
| Stable CLI versions share a workload store | Upgrade and downgrade keep the registry usable and recheck once per switch | GA | GA sign-off pairs |
| A workload requires a CLI capability | Stamped `1.1`; refused by a GA CLI from the `.nuspec` | After GA | — |
| Abstractions references differ at install, update or prune | Warn; don't block or remove | After GA | — |
| A command needs a provided capability | Check only the workload the command will use | After GA | — |
| A host lacks bound-address reporting | Allow fixed ports; reject `--port 0` before launch | After GA | — |

## Open decisions

- **After GA:** the required-capabilities questions above.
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
