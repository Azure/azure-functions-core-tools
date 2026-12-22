# Template Package Management

**Status:** Search, install, uninstall, list, and update are implemented in CLI v5. Search
uses a temporary repository-hosted index until the Functions template index is
published. Acceptance criteria describe behavior to validate, not a claim of
release qualification on every platform.

Management subcommands under `azfunc new` search a remote index, list installed templates, and manage packages
independently of creation. They don't require an initialized project or acquire workloads automatically. Use
`azfunc new app` for default project initialization and `azfunc new <template>` to invoke a named project or item template.

## Command surface

```text
azfunc new search <name> [--format <table|default|json>] [--force-refresh]
azfunc new install <package-id> [--version <version>] [--source <feed>] [--prerelease]
azfunc new uninstall <package-id>
azfunc new list [filter] [--format <table|default|json>]
azfunc new details <template> [--format <table|default|json>]
azfunc new update [<package-id>] [--check-only|--dry-run]
```

The initial surface excludes folder and local archive installation, batch
install/uninstall operations, package aliases, and advanced search. Package IDs identify
NuGet packages, not individual template identities or short names.

## Feed configuration

Template installation resolves one feed the same way workload commands do.
The first configured value wins:

1. The command's `--source` option.
2. `FUNC_CLI_TEMPLATES_SOURCE`.
3. The nuget.org V3 service index, `https://api.nuget.org/v3/index.json`.

Version resolution and download use that single feed. They do not read
`NuGet.Config`, apply package source mappings, or aggregate several feeds.
A broader Azure Functions CLI configuration story, including whether to honor user or machine NuGet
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

Uninstall uses installed package identity and recorded state; it does not
contact or resolve a feed.

## Search

`azfunc new search` reads a remotely hosted JSON index. A separate
producer scans NuGet template packages and indexes the individual templates
inside them. Users search individual templates; each result names the owning
NuGet package ID and indexed version so users know what to install.

The CLI does not query a NuGet `SearchQueryService` or scan packages during
index lookup, and does not fall back to NuGet search if the index is unavailable.
Installation by known package ID does not depend on the index, and always
validates the acquired package rather than trusting search metadata.

### Index endpoint

Until the Functions template index is published to the CDN, search defaults to a
temporary index checked into this repository,
`https://raw.githubusercontent.com/Azure/azure-functions-core-tools/vnext/eng/templates/search-index.json`.
Set `FUNC_CLI_TEMPLATES_SEARCH_INDEX_URL` to an absolute HTTP(S) URL to use a
different index; this variable is independent of the install feed. A blank
value uses the default. URLs with userinfo or a fragment are rejected without
echoing the value. Query strings, such as SAS tokens, are sent but omitted from
messages.

The temporary index is a copy of the manifest produced by the CDN index
producer; replace it with their latest output rather than editing it by hand.
It lists the FuncTemplate packages on the public pre-release feed,
`https://pkgs.dev.azure.com/azfunc/public/_packaging/pre-release/nuget/v3/index.json`,
which is not the default install feed. Install them with
`--source <feed>` or `FUNC_CLI_TEMPLATES_SOURCE`. The producer fills `Stacks`
from each template's `tags.stack`, because search does not read stacks from tags.

The CLI stores the original UTF-8 index bytes and `ETag` and/or `Last-Modified`
validators under the CLI home directory. It hashes URLs so query credentials
are not written to disk. Redirects are followed by the HTTP handler, which keeps
the validators; a `304` counts only when its final URL is the one that supplied
the cached body, otherwise the CLI retries without validators. Searches use a validated local
index for up to one hour without making a network request. After that, a
conditional request revalidates the entry; `304 Not Modified` reuses the body
and starts another freshness window without rewriting the index file.
Responses without validators are also cached for an hour, then downloaded
again. Conditional-request savings depend on the index host honoring ETag or
Last-Modified validators; without them, searches download the index again after
the freshness window. Server `no-cache` and shorter `max-age` directives reduce
the freshness window; `no-store` responses are not retained. Cached
content is hash-checked and parsed before use. If a `304` points to invalid
cached content, the CLI discards it and retries without validators. Cache
read/write failures do not fail a successful network search. A fresh `200`
invalidates the prior entry and is cached only after the new index validates;
network failures do not silently fall back to stale results.

To bypass the local cache and validators and request a full download, run:

```text
azfunc new search timer --force-refresh
```

This sends `Cache-Control: no-cache` to require intermediary revalidation and
updates the local cache after the new index validates. It does not purge the CDN.

### Index format

The index is a JSON object containing a `TemplatePackages` array. Package
entries identify their NuGet package and contain its templates; template entries
contain searchable names and optional metadata, including a Functions-specific
`Stacks` list. No top-level schema or version is currently defined. The CLI
reads the index with `System.Text.Json`. The expected shape is based on the
current manifest sample and may evolve with the index producer:

```json
{
  "TemplatePackages": [
    {
      "Name": "Azure.Functions.Templates.Core",
      "Version": "2.0.1",
      "Templates": [
        {
          "Identity": "Azure.Functions.Template.Timer",
          "Name": "Timer trigger",
          "ShortNameList": ["timer"],
          "Author": "Microsoft",
          "Description": "A function that runs on a schedule."
        }
      ]
    },
    {
      "Name": "Contoso.Templates.Web",
      "Version": "1.2.0",
      "Description": "Web templates for Contoso",
      "Templates": [
        {
          "Identity": "Azure.Functions.Template.Http",
          "Name": "HTTP trigger",
          "ShortNameList": ["http", "http-trigger"],
          "GroupIdentity": "Azure.Functions.Template.Http.Group",
          "Precedence": 100,
          "Author": "Microsoft",
          "Description": "A function that runs when it receives an HTTP request.",
          "Classifications": ["Azure Functions", "HTTP"],
          "TagsCollection": { "language": "C#", "type": "item" },
          "Parameters": [
            {
              "Name": "authLevel",
              "DataType": "choice",
              "Description": "The authorization level.",
              "Choices": {
                "anonymous": { "Description": "No key required", "DisplayName": "Anonymous" },
                "function": { "Description": "Function key required", "DisplayName": "Function" }
              }
            }
          ],
          "Stacks": ["dotnet"]
        }
      ]
    }
  ]
}
```

- Property names are case-insensitive, so properties whose names differ only
  by case are duplicates and reject the index. Property order does not matter.
  Unknown properties are ignored.
- A non-object root, invalid JSON, or a missing `TemplatePackages` array is
  rejected.
- A package needs `Name` (its NuGet package ID) and a `Templates` array;
  `Version` and `Description` are optional. A template needs `Identity`,
  `Name`, and at least one nonblank `ShortNameList` entry. `ShortNameList`
  must be an array, as in the repository's published index; the CLI does not
  accept the string shorthand from `template.json`. Required names and identities
  must be nonblank. A malformed package, template, or parameter rejects the
  entire index rather than silently dropping entries.
- Optional template properties are `GroupIdentity`, `Precedence` (an integer,
  default `0`), `Author`, `Description`, `Classifications` (string array),
  `TagsCollection` (object of string values), `Parameters`, and `Stacks`
  (string array of Functions stack IDs). A parameter needs `Name`, and may have
  `DataType`, `Description`, and `Choices` (an object keyed by choice value,
  each with optional `DisplayName` and `Description`). Optional values with the
  wrong JSON type reject the index. Omitted collections default to empty; explicit
  null collections or null entries are invalid. Optional strings may be null.

### Matching and output

The required name is trimmed and matched as a case-insensitive substring of
the template name or any short name. Missing, empty, or whitespace-only names
are rejected before downloading the index. Matching does not consider package
IDs, classifications, languages, stacks, authors, or other metadata; additional
filters are deferred. Deserialization builds and validates the complete typed
index, including duplicate properties in unknown metadata, before any query is
run. The acquisition catalog owns HTTP requests, caching, and revalidation;
searching the returned index performs no I/O and does not change it.
Results are one row per template, sorted by template name and then package ID,
and show the template, short names, language, stacks, package ID, and version
with an install hint. No matches produce a warning and exit code 0.
`--format json` writes an array of objects with `name`, `identity`,
`precedence`, `shortNames`, `classifications`, `tags`, `stacks`, `parameters`
(each with `name` and `choices`, plus `dataType` and `description`), and
`packageId`, plus `groupIdentity`, `author`, `description`, `packageVersion`,
and `packageDescription` when the index provides them (null values are
omitted); it is `[]` when nothing matches. `--format table` (also available as
`--format default`) is the default. JSON output suppresses the CLI version
advisory. Search does not check project compatibility, filter by stack,
or install packages.

Missing or invalid configuration, HTTP failures, network failures, timeouts,
and unsupported index content are user errors with guidance. URLs in the error
and its inner diagnostics, including redirect targets, drop user information,
query strings, and fragments. Ctrl+C cancels
the download without being reported as an index failure.

## Install

Without `--version`, resolve the latest listed stable version by default;
`--prerelease` resolves the latest listed version across stable and prerelease
versions. An explicit `--version` pins an exact NuGet version, including
unlisted or prerelease versions and four-component versions such as
`1.2.3.4`. Version ranges are not accepted.
Reject invalid package IDs and versions before changing installed state.
`--version` and `--prerelease` are mutually exclusive: choose either an exact
version or prerelease-inclusive latest-version resolution.

Version resolution stays in `TemplateCatalog` over the resolved feed. The CLI
refreshes version metadata rather than using the local NuGet cache. Package
downloads use the cache, but retry once without it if the version is missing.
The custom engine installer downloads that exact version and verifies the
archive in-process before writing its managed package file. Template packages
must have a valid primary author signature from a signing certificate whose
SHA-256 fingerprint is on the [same publisher allowlist as workloads](../workload-publisher-trust.md).
Unsigned packages and repository-only signatures are rejected. The workload
package ID prefix and `--allow-untrusted` option do not apply to template
packages. This check also applies to newly downloaded updates and repairs, but
does not reverify archives already installed. No .NET SDK is required. If a package has
no stable release, install fails with an error suggesting
`--prerelease`; there is no warning followed by an implicit preview install.
Use `--version` to request a specific prerelease.

Publisher verification errors include the reason for rejection. If the signer
isn't approved, use a package signed by an approved publisher. If the certificate
chain isn't trusted, check the system certificate trust store. If certificate
status can't be verified, check that your network or proxy allows access to
certificate-status endpoints.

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

Before invoking the managed provider for a new install or update, the CLI
downloads the exact replacement archive into temporary storage and verifies its
identity, package type, signature, and publisher. Download and verification
failures leave the installed version untouched. The provider still uninstalls
the old version before storing and registering the verified replacement, so a
storage or registration failure can leave the old version removed. There is no
backup, restore, forced reinstall, isolated template scan, or post-install
template validation.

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

`azfunc new list` shows non-hidden templates from managed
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

The default format shows one table with columns for template name, short names,
language, and type. Templates of the same type that share an explicit
`groupIdentity` collapse into one row named after the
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

`azfunc new details <template>` shows the template metadata and which
package provides it.
The reference matches a template identity first, case-insensitively, including
hidden templates. Otherwise it matches the exact name or any short name of
visible templates. When several templates match, each is shown and a hint
suggests passing an identity. No match is a user error that points to
`azfunc new list`. Details reads `func.host.json` only for templates that
match the reference, so malformed host metadata on unrelated templates does not
block lookup. Like list, details uses local discovery only and does not contact
a template package feed.

The default output is a definition list (name, identity, short names,
description, author, language, stack, type, group identity, precedence, hidden
state, and provider) followed by a table of the template's visible `azfunc new`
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

`azfunc new update [<package-id>]` updates one installed managed NuGet
package. Omit the ID to update all managed template packages; workload-provided
templates are not targets. IDs are matched case-insensitively. An unknown ID is
a user error; an empty managed inventory reports that no packages are installed.
No initialized project or workload setup is required.

Each package is checked against its recorded `NuGetSource`, not the current
`FUNC_CLI_TEMPLATES_SOURCE`. The engine's installer chooses the latest listed
stable version for an installed stable package, and includes prereleases when
the installed version is a prerelease. It never downgrades a newer installed
version. There is no `--prerelease` override or `--source` option.
Use `install --prerelease` to resolve the latest listed version including
prereleases, or `install --version` for an exact version.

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
Updates verify the exact replacement archive before asking the managed
provider to replace the installed version. If acquisition or verification
fails, the current installation remains available. A later storage or
registration failure may still remove it; check the installed templates and
restore the previous version only from a source that provides a package signed
by an approved publisher.

## Engine boundary and failure safety

Use the same CLI hive and DI-registered engine components as installed-template
discovery. `TemplateCatalog.ResolvePackageAsync` validates the package ID and
feed and resolves an exact version. The command-scoped `Templater` then handles
same-version no-ops and delegates to the managed provider. The installer owns
archive acquisition and verification. Keep managed providers, installers, and engine package objects
internal. Do not maintain a second package registry or directly rewrite
Microsoft.TemplateEngine's private persistence schema.

Qualify the pinned engine's install, replacement, uninstall, and cache behavior
with focused integration tests. The CLI acquires and verifies the exact
replacement archive before invoking the managed provider; the provider removes
the prior package before storing and registering that archive. Feed,
version-resolution, download, and verification failures occur before
replacement. Template
operations do not coordinate concurrent CLI processes that share a CLI home,
matching workload package operations. Avoid running template installs,
uninstalls, or updates concurrently against the same home.

If replacement or cancellation fails after provider mutation begins, the
previous package may already be removed. Report the failure; there is no
recovery transaction. Never report success after a failed registration.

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
- Template search over a representative `2.0` index: package-ID mapping,
  matching, empty results, missing or invalid endpoint configuration,
  unsupported or malformed indexes, HTTP and network failures, credential
  redaction, and cancellation, without NuGet fallback.
- Exact-version and latest-version resolution, invalid package rejection, and
  same-version no-op behavior.
- Install visibility through the existing discovery path and removal after
  uninstall.
- Package identity and package-type checks without a pre-install template scan;
  engine-managed package storage and fresh
  discovery after temporary download cleanup; unsigned and unapproved publisher
  rejection without invoking an external SDK.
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
