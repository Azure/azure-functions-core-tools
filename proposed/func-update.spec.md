# Spec: `azfunc update` (in-place CLI update)

## Goal

Add an `azfunc update` command that updates the installed CLI in place,
mirroring the relevant parts of `aspire update --self`. No `--self` flag, since
the Azure Functions CLI has no separate project-pinning concern: `azfunc update` always means
"update the CLI itself".

## User experience

```text
azfunc update                       # update to latest stable release
azfunc update --prerelease          # update to latest release including prereleases
azfunc update --version 5.1.0       # pin to a specific version
azfunc update -y / --yes            # skip confirmation prompts (required when non-interactive)
```

Output is concise, themed via `IInteractionService` / `ITheme`:

1. Determine release quality (stable only, or include prereleases).
2. Show "Checking for updates…" spinner; print current + latest version.
3. If up to date, exit 0 with a one-liner.
4. If newer, prompt `Update azfunc from X to Y? (Y/n)` (suppressed by `-y` / `--yes`).
5. Spinner: download archive (with progress if practical), extract, swap, verify.
6. Print new version on success, restore backup on any failure.

Exit codes: `0` success / already current, non-zero on failure
(`GracefulException` with a user-facing message for known failure modes).

## Version discovery (CDN version manifest)

Version discovery uses a **version manifest** hosted on the Azure Functions CDN,
replacing the previous GitHub Releases API approach. This avoids GitHub API rate
limits and authentication requirements, making `azfunc update` reliable in CI
environments and for unauthenticated users.

### Manifest URL

```
https://cdn.functions.azure.com/public/cli/v5/version.json
```

### Manifest format

The manifest publishes the latest version at each release quality level:

```json
{
  "stable": "5.3.0",
  "preview": "5.4.0-preview.1"
}
```

| Field | Description |
| --- | --- |
| `stable` | Latest stable release version (no prerelease label) |
| `preview` | Latest prerelease version (any prerelease label: `preview.N`, `rc.N`, `beta.N`, etc.) |

Both fields contain bare SemVer version strings (no `v` prefix).

### Download URL pattern

Artifacts are hosted on the same CDN at a predictable path:

```
https://cdn.functions.azure.com/public/cli/v5/{version}/Azure.Functions.Cli.{rid}.{version}.zip
```

Examples:

- `https://cdn.functions.azure.com/public/cli/v5/5.1.2/Azure.Functions.Cli.win-x64.5.1.2.zip`
- `https://cdn.functions.azure.com/public/cli/v5/5.2.0-preview.1/Azure.Functions.Cli.osx-arm64.5.2.0-preview.1.zip`

### Advantages over GitHub Releases

- **Better rate limits**: anonymous CDN access with far more generous limits
  than GitHub API (60 req/hr unauthenticated).
- **No authentication required**: works in CI, air-gapped proxies, and
  environments where GitHub tokens aren't available.
- **Predictable URLs**: download URLs are deterministic from version + RID,
  no need to enumerate release assets.
- **Faster discovery**: a single small JSON fetch vs paginated GitHub API calls.

## Version selection

The `--prerelease` flag controls which release quality levels are eligible when
determining whether a newer version exists. This is about **release quality**,
not channels — there is no channel subscription or pinning.

| Quality | Manifest field | Selector |
| --- | --- | --- |
| stable | `stable` | default (no flag) |
| prerelease | `preview` | `--prerelease` |

Behaviour:

- **Default** (no flag): reads `stable` from manifest. Only stable releases are
  considered.
- **`--prerelease`**: reads both `stable` and `preview` from manifest, picks
  whichever is higher by SemVer precedence. This means a prerelease is only
  offered if it's actually newer than the current stable.
- **`--version X.Y.Z`** (explicit pin): downloads directly from the CDN at the
  specified version without consulting the manifest. `--prerelease` is still
  allowed alongside for clarity but has no effect.

No per-project version pinning or quality config.

### Version classification (SemVer)

Release classification uses [SemVer 2.0](https://semver.org/) on the version
string:

| Version | SemVer parse | Quality |
| --- | --- | --- |
| `5.0.0` | no prerelease label | stable |
| `5.1.2` | no prerelease label | stable |
| `5.0.0-preview.1` | prerelease label | prerelease |
| `5.0.0-rc.1` | prerelease label | prerelease |

Rules:

- A version is **stable** iff `SemVersion.Prerelease` is empty.
- A version is **prerelease** iff `SemVersion.Prerelease` is non-empty.
- The running CLI's own version (from `AssemblyCliVersionProvider`) is parsed
  the same way, so "newer than current" comparisons use SemVer precedence.

We pick up [Semver](https://www.nuget.org/packages/Semver) (the library Aspire
uses) rather than `NuGet.Versioning`. It's a single small dependency that
implements SemVer 2.0 cleanly.

### Release quality vs deployment method (future)

The `--prerelease` flag controls which **release quality** is eligible (stable
only, or include prereleases). It is intentionally distinct from the
**deployment method** — i.e. how the user originally installed `azfunc` (install
script, npm, Homebrew, Chocolatey, winget, MSI).

When we later support installing via npm / Homebrew / etc., `azfunc update` MUST
keep the user on their original deployment method:

- A user who installed via `npm i -g` should be told to run `npm i -g …` and
  never have their npm-owned files overwritten by an in-process binary swap.
- A Homebrew user should be told to run `brew upgrade`, and so on.
- Only the install-script deployment method (`~/.azure-functions/azfunc`) ever
  performs an in-process update.

The install-method detector (see below) is the mechanism that enforces this.
The `--prerelease` flag still applies regardless of deployment method (e.g.
`npm i -g @azure/functions-core-tools@next` for prerelease on npm), so the
user-facing flag stays consistent across all install methods.

## Update flow

```
GET https://cdn.functions.azure.com/public/cli/v5/version.json
  → parse manifest, select version based on release quality (stable or include prerelease)
  → compare with current version (SemVer precedence)
  → if newer: download zip from CDN at public/cli/v5/{version}/Azure.Functions.Cli.{rid}.{version}.zip
  → extract, swap, verify
```

## Install-method detection (must do, copy from Aspire)

`azfunc update` MUST detect package-manager installs and **defer** to them instead
of overwriting their files.

Installation source is baked into the global state directory at
`~/.azure-functions/`. Only global installs are in scope; project-local installs
are out of scope for v1.

| Detected install | Behaviour |
| --- | --- |
| npm (`@azure/functions-core-tools` global) | Print `npm i -g @azure/functions-core-tools@<tag>` and exit 0 |
| Homebrew (`brew list azure-functions-core-tools`) | Print `brew upgrade azure-functions-core-tools` and exit 0 |
| Chocolatey (`choco`) | Print `choco upgrade azure-functions-core-tools` and exit 0 |
| MSI / winget | Print `winget upgrade …` and exit 0 |
| Install script (`~/.azure-functions/azfunc`) | Perform in-place update (this spec) |

Detection signals:

- npm: env vars set by the npm launcher (Aspire pattern) and/or process path under `node_modules`.
- brew: process path under `Cellar/`/`opt/`.
- choco: process path under `chocolatey/lib/`.
- winget: WindowsApps path or registry marker.
- Fallback: in-place update if `Environment.ProcessPath` is under the install-script target dir (`~/.azure-functions` by default, configurable via env).

If the binary is in an unrecognised location and not under `~/.azure-functions`,
fail with a `GracefulException` pointing the user to re-run the install script.

## In-place update flow (mirrors `ExtractAndUpdateAsync` in Aspire)

1. Resolve `currentExePath = Environment.ProcessPath`; derive `installDir`.
2. Resolve target version from CDN manifest (or `--version` directly).
3. Build download URL: `https://cdn.functions.azure.com/public/cli/v5/{version}/Azure.Functions.Cli.{rid}.{version}.zip`
4. Download the archive to a temp dir.
5. Extract to a temp dir.
6. Locate the new `azfunc` / `azfunc.exe` in the extracted payload.
7. Rename current binary to `azfunc.old.<unixTimestamp>` (backup).
8. Copy new binary into `installDir`; on Unix set executable bit.
9. Probe `azfunc --version` on the new binary; if it fails or returns garbage, roll back from backup.
10. On success, sweep old `.old.*` siblings (Aspire's `FileDeleteHelper.TryCleanupOldItems`).
11. If `installDir` is not on `PATH`, print the same "add to PATH" hint the install script prints.

Important deltas from Aspire:

- None substantive. `azfunc` ships as a single self-contained binary
  (`azfunc` / `azfunc.exe`), so the swap is the same single-file rename Aspire
  performs: extract → backup current as `.old.<timestamp>` → copy new in place
  → `chmod +x` on Unix → verify `azfunc --version` → sweep old backups
  (rollback on failure).
- Sibling state (e.g. `~/.azure-functions/workloads`) MUST NOT be touched;
  workloads are managed by `azfunc workload install/update` and survive a CLI
  update. The swap only ever writes the `azfunc` binary itself.

## Pipeline requirements (CDN publishing)

The release pipeline must publish artifacts to the CDN and update the version
manifest. The process uses a multi-phase approach for atomicity:

### Phase 1: Upload versioned artifacts

Upload the platform-specific zip archives to the CDN:

```
public/cli/v5/{version}/Azure.Functions.Cli.{rid}.{version}.zip
```

For all supported RIDs:

- `win-x64`
- `win-arm64`
- `osx-x64`
- `osx-arm64`
- `linux-x64`
- `linux-arm64`

All artifacts for a version MUST be uploaded and verified before proceeding to
Phase 2. This ensures that when a client reads a version from the manifest, the
corresponding artifact is guaranteed to be available.

### Phase 2: Upload install scripts

The install scripts (`install.ps1`, `install.sh`) are hosted on the CDN at:

```
public/cli/v5/install.ps1
public/cli/v5/install.sh
```

Install scripts MUST be **code-signed** before upload to CDN. The signing step
is part of the release pipeline and must complete before the scripts are
published.

### Phase 3: Update version manifest

After all artifacts are confirmed available, update:

```
public/cli/v5/version.json
```

Update rules:

- If the published version has no prerelease label → update the `stable` field.
- If the published version has a prerelease label → update the `preview` field.
- Both fields are always present in the manifest (even if unchanged).

### Atomicity guarantees

- **Artifacts before manifest**: clients will never see a version in the manifest
  that doesn't have downloadable artifacts. The manifest is updated last.
- **Manifest update is a single blob write**: CDN blob overwrites are atomic from
  the client's perspective (readers get either the old or new content, never a
  partial write).
- **Rollback**: to roll back a bad release, revert the manifest to the previous
  version. The old artifacts remain on CDN and can be re-promoted by updating
  the manifest again.

### CDN caching considerations

- The version manifest should have a short TTL (e.g. 5 minutes) so clients pick
  up new versions quickly.
- Versioned artifact blobs are immutable and can be cached aggressively
  (long TTL / indefinite).
- Cache drop strategy: purge all files under `public/cli/v5/` **except** for
  `{version}/` folders (which are immutable). The manifest and install scripts
  need cache invalidation on publish.
- Investigate: CDN API to programmatically drop cache for specific files, to
  integrate into release CI pipeline.

## Cancellation / errors

- All async paths take a `CancellationToken`; Ctrl+C cancels cleanly.
- HTTP errors (manifest fetch or artifact download) are caught at the command
  boundary and wrapped in `GracefulException(message, isUserError: true)` with
  actionable text (e.g. "Check network connectivity" on timeout, "Version not
  found" on 404).
- Filesystem errors are caught similarly (e.g. "Run with sudo" on
  `UnauthorizedAccessException`, "Re-run the install script" if `installDir`
  is not writable).
- Unrecognised exceptions surface as runtime bugs (stack trace), per repo
  conventions.

## Work items

### Remaining (CLI implementation)

Proposed issue titles for remaining work under parent issue: https://github.com/Azure/azure-functions-core-tools/issues/5333

- `wire UpdateCommand handler (version compare → download → swap → verify)`
- `add IInstallMethodDetector to detect npm/brew/choco/winget installs`
- `add confirmation prompt + --yes enforcement for non-interactive`
- `add download progress reporting via IInteractionService`
- `integration tests with fake HTTP server + binary swap verification`

### Remaining (pipeline / infrastructure)

Existing issues:

- #5422 — Release pipeline: push v5 CLI artifacts to CDN
- #5416 — Release pipeline: CLI archive signing + macOS notarization
- #5423 — Per-channel rollback playbook and tooling

New work items (proposed):

- `Update v5 install scripts (install.ps1 / install.sh) to fetch from CDN`
- `Release pipeline: publish version.json manifest after artifact upload`
- `Release pipeline: implement CDN cache invalidation for non-versioned files`
- `Release pipeline: sign and upload v5 install scripts to CDN`

### Future (not blocking v1 of `azfunc update`)

- `azfunc update: background update notifier on CLI startup`
- `azfunc update: deployment-method-aware upgrade hints for npm/brew/choco/winget`
- `azfunc update: SHA-256 verification of downloaded artifacts`
