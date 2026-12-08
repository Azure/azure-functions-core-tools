## 5.0.0-preview.7

#### Changes

- Show workload post-action status and output during template-based project initialization.
- Add `func templates list [filter]` to show individual installed and workload-provided templates, with name/short-name filtering and `--format table` (default, also available as `default`) or `--format json` output. (#6106)
- Require Python 3.10 or later for local Python projects; Python 3.9 is no longer supported.
- Move the Azure Functions CLI runtime and build toolchain to .NET 11. Workloads must target .NET 11 to use the updated Abstractions contracts; generated .NET applications still default to `net10.0`.
- Discover workload-provided template roots and load template host metadata. (#5902, #5903, #5910, #5952)
- Bundle .NET project and function templates with the .NET stack workload and surface .NET build errors during `func run`. (#5936, #5938, #5954)
- Add `func templates update` to update one or all managed template packages from their recorded NuGet feeds.
- Fix `func workload install --force` failing on Windows with "Access to the path ... is denied" and leaving a partially deleted workload registered. Installing, reinstalling, or updating a workload now places it in a new directory and switches the registry to it in one step, so an install directory is never changed while it's registered. Workloads installed or changed by this version are also not removed while another CLI process, such as a running `func start`, uses them. Directories the CLI created that are no longer registered are removed afterward, or by a later workload change once no process uses them. Concurrent workload changes from separate CLI processes now wait for each other instead of overwriting each other's registry updates. (#5856)
- Add `--check-only` (`--dry-run`) to `func templates update` to report available updates without changing the template hive. (#6114)
- Fail `func run` with a clear error and nonzero exit code when the host stops restarting a failing language worker.

## 5.0.0-preview.6

#### Changes

- Allow `func run` and `func start` to use `--port 0` for an OS-assigned available port and report the selected URL in plain, JSON, and dashboard output. Requires an updated host workload that reports its bound address. (#5861)
- Bind local runs to `127.0.0.1` by default. Support `--address` and `Host.LocalHttpAddress` for selecting another interface, with command-line options taking precedence. Preserve explicit noncanonical addresses in reported URLs. (#5861)
- Make `func --version` display the semantic version without commit metadata or line wrapping, matching the Version field in `func --verbose`. Preserve the full build identity separately in the verbose Build field. (#5840)
- Remove the `func quickstart` command and its template browsing and scaffolding functionality. (#5842)

## 5.0.0-preview.5

# Azure Functions CLI 5.0.0

#### Changes

- Make `func run` full-screen in supported interactive terminals, with mouse scrolling, bounded log history, and log selection/copy. Ctrl+C copies selected text and otherwise stops the host; plain and JSON output remain available. (#5885)
- Fix in-place Azure Functions CLI updates failing during post-install verification on Windows by preloading process-launch dependencies before replacing the running single-file executable. Unexpected errors now fall back to the exception type when the message is empty and include full details with `--verbose`. (#5818)
- Verify publisher trust and signed content before extracting newly acquired workload archives, including RID pointers and implementations. Explicit `workload install` / `update --allow-untrusted` supports unsigned development packages without bypassing workload format checks. Existing installed-content reuse and `FUNC_HOST_CONTENT_ROOT` remain unchanged. (#5759)
- Include Java and PowerShell stacks in `func setup`, and correctly infer Go setup requirements from the `native` worker runtime. (#5801)
- Fix npm networking during project initialization. (#5771)
- Update built-in profiles to host `4.1054.200` and current worker versions. (#5775)
- Rename the `func start` rendering option from `--output` to `--format`. (#5735)

## 5.0.0-preview.4

#### Changes

- Add the public `IProjectStack` Abstractions contract and an installed stack metadata catalog without changing existing `func init` scaffolding. The .NET, Node.js, Python, Go, Java, and PowerShell 1.0.0-preview.2 stack binaries require Azure Functions CLI 5.0.0-preview.4 or later; older CLIs lack this contract and cannot safely load those binaries.  (#5707)
- Enable metadata-gated `func update` for installations that explicitly support in-place updates. Updates default to the latest stable release; use `--prerelease` for previews, `--version` for a specific version (including an explicit downgrade), and `--yes` to skip confirmation. Externally managed installations receive installer/package-manager guidance without contacting the update feed; missing or invalid installation metadata produces reinstall guidance. Update invocations skip first-run setup and version advisories. (#5702)
- Add installer-authored installation metadata and validation for installation channel and update policy. Standalone installers publish metadata atomically and restore payloads and wrappers when publication fails. (#5700, #5701)
- Reject extension bundles that are incompatible with the selected profile in `func new`. (#5580)
- Remove Go worker references from non-Flex built-in profiles and Python worker references from Windows built-in profiles. Reject unsupported stacks before worker resolution or installation; upstream host and worker versions are unchanged. (#5507)
