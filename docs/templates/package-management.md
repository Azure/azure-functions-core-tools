# Template Package Management

**Status:** Install, uninstall, list, and update are implemented in CLI v5. Search is not yet
available; it requires the CDN-backed template index and its client.
Acceptance criteria describe behavior to validate, not a claim of release
qualification on every platform.

`func templates` lists installed templates and manages template NuGet packages
independently of function generation. `func new` remains the command for adding
a function, and `func init` remains the command for initializing a project.
These commands do not require an initialized project, resolve project
compatibility, or acquire workloads automatically.

## Command surface

```text
func templates install <package-id> [--version <version>] [--source <feed>] [--prerelease]
func templates uninstall <package-id>
func templates list [filter] [--format <table|default|json>]
func templates details <template> [--format <table|default|json>]
func templates update [<package-id>] [--check-only|--dry-run]
```

The initial surface excludes folder and local archive installation, batch
install/uninstall operations, package aliases, and advanced search. Package IDs identify
NuGet packages, not individual template identities or short names.

The future `func templates search [query]` command's options and output contracts
will be defined with the CDN manifest; it is not enabled yet.

## Feed configuration

Template installation resolves one feed the same way workload commands do.
The first configured value wins:

1. The command's `--source` option.
2. `FUNC_CLI_TEMPLATES_SOURCE`.
3. The nuget.org V3 service index, `https://api.nuget.org/v3/index.json`.

Version resolution and download use that single feed. They do not read
`NuGet.Config`, apply package source mappings, or aggregate several feeds.
A broader func CLI configuration story, including whether to honor user or machine NuGet
configuration, is out of scope for this feature and would apply to workloads and
templates together. Credentials stored only in `NuGet.Config` are not loaded.

An explicit source must be an absolute HTTP(S) V3 feed URL. Installation rejects
URLs containing userinfo, query parameters, or fragments so credentials cannot
be persisted with the source. Unsupported sources fail with guidance rather than
falling back to nuget.org.

Reuse the existing NuGet transport and source-validation mechanisms, not the
workload catalog's configuration values; the template and workload feed
variables are independent. Do not add an application configuration file or a
layered configuration pipeline.

Search uses the published CDN index, not this NuGet feed. Neither `--source`
nor `FUNC_CLI_TEMPLATES_SOURCE` selects a search endpoint.

Uninstall uses installed package identity and recorded state; it does not
contact or resolve a feed.

## Search

`func templates search` will fetch a JSON manifest published to our CDN. A
separate producer scans NuGet template packages and indexes the individual
templates inside them. Users search by template; matching entries identify the
owning NuGet package so users know what to install.

The CLI does not query a NuGet `SearchQueryService` or scan packages during
search, and does not fall back to NuGet search if the CDN is unavailable.
Installation by known package ID does not depend on the CDN index, and always
validates the acquired package rather than trusting search metadata.

This layer only registers a substitutable `TemplateSearch` stub, separate from
`TemplateCatalog`. It honors cancellation and otherwise fails explicitly with
`NotSupportedException`; it does not contact a CDN or return empty successful
results. Its placeholder method deliberately has no result contract yet.
The CDN URL, manifest schema, template result model, filtering, pagination,
output formatting, and caching/failure policy belong to the search/index
workstream. The stub must be implemented before enabling the search command.

## Install

Without `--version`, resolve the latest listed stable version by default;
`--prerelease` permits listed prerelease versions. An explicit `--version` pins
an exact NuGet version, including unlisted or prerelease versions and
four-component versions such as `1.2.3.4`. Version ranges are not accepted.
Reject invalid package IDs and versions before changing installed state.
`--version` and `--prerelease` are mutually exclusive: choose either an exact
version or prerelease-inclusive latest-version resolution.

Version resolution stays in `TemplateCatalog` over the resolved feed. The CLI
refreshes version metadata rather than using the local NuGet cache. Package
downloads use the cache, but retry once without it if the version is missing.
The custom engine installer downloads that exact version and verifies the
archive in-process before writing its managed package file. NuGet verifies the content
integrity of a signed archive. Unsigned template packages are accepted, and
publisher trust is not evaluated. This requires no .NET SDK. If a package has
no stable release, install fails with an error suggesting
`--prerelease`; there is no warning followed by an implicit preview install. Use
`--prerelease` to select the latest preview, or `--version` to request a
specific preview.

If the download fails, including a stream that breaks partway through, install
reports a download error naming the package, version, and feed. The CLI adds no
retry loop beyond NuGet's HTTP retries. Errors writing the archive locally are
reported separately as local template storage failures.

Before installation, inspect the downloaded archive. Require the resolved
package ID and version, and only the `FuncTemplate` package type; reject any
other package type with the same validation error. A standard `Template`
package type alone is not sufficient for this initial catalog. Do not scan or
validate template content during installation: `func.host.json`, template
identities, and template format are discovery and generation concerns. Even a
package with no discoverable templates can be installed.

Register `TemplateNuGetInstallerFactory` instead of the built-in
`NuGetInstallerFactory`. Its installer implements `IInstaller` and
`ISerializableInstaller`, downloads through `TemplateCatalog`, and writes the
verified archive under the managed provider's packages directory. The engine
owns registration, mounting, discovery, and persistence; the CLI does not
snapshot or rewrite its hive. Temporary staging files are removed after the
verified archive is moved into place, with orphaned files replaceable after an
interrupted install. Archives use the readable `<package ID>.<version>.nupkg`
format used by `dotnet new`. Distinct package identities can produce the same
filename, including through filesystem normalization, so installing one can
replace another's archive. Reopening the hive trusts and retains the engine's
serialized mount path, as `dotnet new` does.

The engine uninstalls an existing version before installing its replacement.
Version and feed validation happen before invoking the managed provider, but
download, integrity, or package-type failures can leave the old version removed.
There is no backup, restore, forced reinstall, isolated template scan, or
post-install template validation. Report failures and retry installation to
recover; do not promise rollback.

Installation does not execute authored post-actions or load package-supplied
code components. A valid installed template is not necessarily compatible with
the current project; compatibility remains a selection and generation concern.

Compare installed identity and version; a feed change is not a conflict.
The installer records `PackageId`, `Version`, and `NuGetSource` in the engine's
`TemplatePackageData.Details` and deserializes a remote managed package from
them. There is no separate provenance registry. Vulnerability checks remain
out of scope.

| Existing installation | Result |
| --- | --- |
| No managed package with this ID | Install the resolved version. |
| Same ID and version, archive present | Report already installed without replacing it, regardless of the feed. |
| Same ID and version, archive missing | Remove the stale registration and reinstall from the requested feed. |
| Same ID, different version | Replace with the requested version; explicit downgrades are allowed. |

## Uninstall

Resolve the installed managed NuGet package by package ID and remove that
package's registration and owned content through Microsoft.TemplateEngine.
The engine invalidates discovery when registration changes; subsequent listing
uses the updated package set without a forced rebuild. An unknown package ID
is a user error rather than an idempotent success. The command only recognizes
packages installed in the managed template hive.

Uninstalling a managed package may reveal a template previously shadowed by
that package. This command does not introduce a new duplicate-template or
precedence policy.

## List

`func templates list` shows non-hidden templates from managed
packages and active workload roots, including both project and item templates.
It sorts by template name and identity. The optional `filter` matches a
case-insensitive substring of the template name or any short name; it does not
match package IDs. Templates are listed without checking compatibility with a
particular project. A package with no discovered templates contributes no rows.

Discovery uses the local template engine and its cache; it may scan installed
template contents but does not contact a template package feed or check for
updates. The normal CLI version advisory is separate: for table output it may
contact GitHub when the cached check is absent or expired. `--format json`
suppresses that advisory to keep standard output valid JSON.

The default format shows a table of template name, short names, language, and
type, using the same table presentation as `func workload list`. Templates that
share an explicit `groupIdentity` collapse into one row named after the
group's highest-`precedence` template (ties use the listing order), sorted by
that name, and listing the deduplicated union of their short names and
languages; templates without a
group identity are never merged, even when their names match. Long cells wrap
onto additional lines rather than being truncated. Pass
`--format table` or `--format default` to select this output explicitly;
`default` is an alias for `table`. An empty list or unmatched filter prints
guidance. `--format json` emits one entry per template, without grouping, as
an array with `name`, `identity`, and `shortNames`; `language`, `stack`,
and `type` appear when present in the template metadata. An empty result is
`[]`. `--format` accepts `table`, `default`, or `json`:

```json
[
  {
    "name": "Azure Functions HTTP trigger",
    "identity": "Azure.Functions.Cli.DotNet.HttpTrigger.CSharp",
    "shortNames": ["httptrigger"],
    "language": "C#",
    "stack": "dotnet",
    "type": "item"
  }
]
```

## Details

`func templates details <template>` shows the template metadata and which
package provides it.
The reference matches a template identity first, case-insensitively, including
hidden templates. Otherwise it matches the exact name or any short name of
visible templates. When several templates match, each is shown and a hint
suggests passing an identity. No match is a user error that points to
`func templates list`. Details reads `func.host.json` only for templates that
match the reference, so malformed host metadata on unrelated templates does not
block lookup. Like list, details uses local discovery only and does not contact
a template package feed.

The default output is a definition list (name, identity, short names,
description, author, language, stack, type, group identity, precedence, hidden
state, and provider) followed by a table of the template's visible `func new`
options with type, choices, defaults, and requirements. The table shows the
conditions for required or enabled options without evaluating them and marks
options that are always disabled. Defaults distinguish an omitted option from
one passed without a value. The provider is a managed template package (package
ID, version, and recorded feed), a workload (package ID and version), or unknown.

`--format` accepts `table`, `default` (an alias for `table`), or `json`,
case-insensitively. JSON output emits an array, one entry per match, and
suppresses the CLI version advisory. Absent values are omitted:

```json
[
  {
    "name": "Azure Functions HTTP trigger",
    "identity": "Azure.Functions.Cli.DotNet.HttpTrigger.CSharp",
    "shortNames": ["httptrigger"],
    "language": "C#",
    "stack": "dotnet",
    "type": "item",
    "precedence": 0,
    "hidden": false,
    "package": {
      "kind": "workload",
      "id": "Azure.Functions.Cli.Workloads.DotNet",
      "version": "1.0.0",
      "location": "<template root>"
    },
    "options": [
      {
        "option": "--auth-level",
        "shortOption": "-a",
        "parameter": "AuthorizationLevel",
        "type": "choice",
        "defaultValue": "Function",
        "required": false,
        "choices": ["Anonymous", "Function", "Admin"]
      }
    ]
  }
]
```

`package.kind` is `templatePackage`, `workload`, or `unknown`; `feed` appears
for managed template packages.

Each option's `required` flag indicates that it is mandatory whenever it is
enabled. When present, `requiredCondition` and `enabledCondition` contain the
template's expressions, and `disabled: true` identifies an option that is never
enabled. `defaultValue` applies when the option is omitted;
`defaultIfOptionWithoutValue` applies when it is passed without a value.
Literal string defaults, including empty strings and whitespace, are preserved.

## Update

`func templates update [<package-id>]` updates one installed managed NuGet
package. Omit the ID to update all managed template packages; workload-provided
templates are not targets. IDs are matched case-insensitively. An unknown ID is
a user error; an empty managed inventory reports that no packages are installed.
No initialized project or workload setup is required.

Each package is checked against its recorded `NuGetSource`, not the current
`FUNC_CLI_TEMPLATES_SOURCE`. The engine's installer chooses the latest listed
stable version for an installed stable package, and includes prereleases when
the installed version is a prerelease. It never downgrades a newer installed
version. There is no `--prerelease` override or `--source` option.
Use `install --prerelease` to opt a stable package into previews, or
`install --version` for an exact version.

With `--check-only` (or `--dry-run`), report available updates without changing
the template hive or repairing missing archives. The check reads existing
package registrations and uses an in-memory version-specific engine settings
directory, so it does not create or rewrite hive files. Each check reports the
current and available version, an up-to-date package, or a failure. Any check
failure produces exit code 1, but other packages are still checked.

The command reports updated, repaired, up-to-date, or failed as each package
finishes. If an installed archive is missing, it first attempts to restore the
recorded version from its recorded feed, then checks for updates. A failed repair,
check, or update does not stop the remaining packages; any failure produces exit
code 1. Cancellation stops processing, preserving results already reported.
Updates use the engine's managed-provider update path. As with install
replacement, a failed update can leave the prior version removed; no rollback
is attempted. The failure message includes an install command pinned to the
previously installed version and recorded `--source` so recovery does not
resolve the same invalid replacement again.

## Engine boundary and failure safety

Use the same func hive and DI-registered engine components as installed-template
discovery. `TemplateCatalog.ResolvePackageAsync` validates the package ID and
feed and resolves an exact version. The command-scoped `Templater` then handles
same-version no-ops and delegates to the managed provider. The installer owns
archive acquisition and verification. Keep managed providers, installers, and engine package objects
internal. Do not maintain a second package registry or directly rewrite
Microsoft.TemplateEngine's private persistence schema.

Qualify the pinned engine's install, replacement, uninstall, and cache behavior
with focused integration tests. Replacement removes the prior package before
acquisition and verification, matching the engine's managed-provider semantics.
Feed and version-resolution failures occur before replacement. Template
operations do not coordinate concurrent CLI processes that share a func home,
matching workload package operations. Avoid running template installs,
uninstalls, or updates concurrently against the same home.

If replacement or cancellation fails after mutation begins, the previous
package may already be removed. Report the failure; there is no recovery
transaction. Never report success after a failed registration.

Commands remain thin: parse a typed request, delegate to a service, and render
through `IInteractionService`. Use narrow command-boundary catches for
documented user failures, preserve inner exceptions in `GracefulException`,
and leave unexpected runtime failures distinguishable from user errors.

## Acceptance

Focused coverage must establish:

- Command registration, help, input validation, and operation without a project.
- Local template listing from managed packages and workloads, visibility,
  name/short-name filtering, stable ordering, and table and JSON output
  (including an empty array).
- Dedicated template feed precedence and unchanged workload configuration.
- Explicit unavailable-search and cancellation behavior for the CDN stub.
  The search/index workstream must separately qualify CDN manifest retrieval,
  template-level matching and package-ID mapping, its finalized output contract,
  empty results, and failures without NuGet fallback.
- Exact-version and latest-version resolution, invalid package rejection, and
  same-version no-op behavior.
- Install visibility through the existing discovery path and removal after
  uninstall.
- Package identity and package-type checks without a pre-install template scan;
  engine-managed package storage and fresh
  discovery after temporary download cleanup; signed and unsigned installs
  without invoking an external SDK.
- Single-feed resolution without `NuGet.Config` and source-independent no-op
  installs.
- Serialized identity/version/source round trips, credential URL rejection,
  orphaned-file replacement, cancellation, and failed replacement without
  restoration of the prior package.
- Readable package archive names and hive path aliases across Windows, Linux,
  and macOS.

For the implementation layers, run relevant tests and a strict Release build
before publishing. Failed or
unavailable validation must be reported accurately; it is not release evidence.
