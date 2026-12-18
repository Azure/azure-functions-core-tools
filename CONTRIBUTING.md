# Contributing to the Azure Functions CLI

## Contributing to this Repository

### Filing Issues

Filing issues is a great way to contribute to the SDK. Here are some guidelines:

* Include as much detail as you can be about the problem
* Point to a test repository (e.g. hosted on GitHub) that can help reproduce the issue. This works better then trying to describe step by step how to create a repro scenario.
* Github supports markdown, so when filing bugs make sure you check the formatting before clicking submit.

### Submitting Pull Requests

If you don't know what a pull request is read this https://help.github.com/articles/using-pull-requests.

Before we can accept your pull-request you'll need to sign a [Contribution License Agreement (CLA)](http://en.wikipedia.org/wiki/Contributor_License_Agreement). You can sign ours [here](https://cla2.dotnetfoundation.org). However, you don't have to do this up-front. You can simply clone, fork, and submit your pull-request as usual.

When your pull-request is created, we classify it. If the change is trivial, i.e. you just fixed a typo, then the PR is labelled with `cla-not-required`. Otherwise it's classified as `cla-required`. In that case, the system will also also tell you how you can sign the CLA. Once you signed a CLA, the current and all future pull-requests will be labelled as `cla-signed`. Signing the CLA might sound scary but it's actually super simple and can be done in less than a minute.

Before submitting a feature or substantial code contribution please discuss it with the team and ensure it follows the product roadmap. Note that all code submissions will be rigorously reviewed and tested by the Azure Functions Core Tools team, and only those that meet the bar for both quality and design/roadmap appropriateness will be merged into the source.

## AI-Assisted Development

This repo includes agent instructions (`AGENTS.md`) and developer
guides (`docs/`) that work well with GitHub Copilot and other AI coding agents. To scaffold
new workloads or commands, try prompts like:

- *"Scaffold a new Python workload following the workload checklist in the agent instructions"*
- *"Scaffold a new azfunc deploy command following docs/adding-a-command.md"*

The agent instructions include the full project setup checklist — props files, CI pipelines,
test projects, solution updates, and documentation.

## Running the CLI locally

### Dependencies

Install [.NET SDK](https://www.microsoft.com/net/core) for cross-platform support. The required version is pinned in `global.json`.

### Building the CLI

Build the project from the repository root:

```bash
dotnet build
```

The output will be in `out/bin/Func/debug/`.

The default NuGet v3 feed for workload and template packages is
`https://api.nuget.org/v3/index.json` (named `nuget.org`). To bake a different
feed and optionally set its source name in a special build:

```powershell
dotnet publish .\src\Func\Func.csproj -c Release -r win-x64 -p:DefaultNugetSource=https://packages.example.com/v3/index.json -p:DefaultNugetSourceName=internal-feed
```

The values are embedded in the CLI assembly as an attribute and exposed through
`Constants.DefaultNuGetSource`. `DefaultNugetSourceName` can be empty; the CLI
passes it through as the NuGet source's display name.
Runtime `--source` options and the `FUNC_CLI_WORKLOADS_SOURCE` /
`FUNC_CLI_TEMPLATES_SOURCE` environment variables still take precedence.
This property does not change the feeds used to restore or build the repository.

### Running the CLI

**Running and debugging:**

- **VS Code** - Press `F5` to run and debug. You'll be prompted for the command args (e.g., `new app --output MyApp --language csharp`).
- **Visual Studio** - Press `F5` to run and debug. Configure the launch profile to set command line arguments and working directory.

**Command line:**

Run the CLI from source:

```bash
dotnet run --project src/Func -- <command>
```

**Running against a specific function app:**

Option 1 - Run from the function app directory:

```bash
cd myTestFunctionApp
dotnet run --project PATH_TO_CORE_TOOLS_REPO/src/Func -- <command>
```

Option 2 - Use the path argument:

```bash
dotnet run --project src/Func -- start PATH_TO_TEST_APP
```

Option 3 - Add the built executable to your PATH:

```bash
export PATH=$PATH:/path/to/azure-functions-core-tools/out/bin/Func/debug
azfunc <command>
```

### Publishing a Self-Contained Build

To produce a self-contained executable for local testing:

```bash
dotnet publish src/Func/Func.csproj -c Release -r osx-arm64
```

The output is in `out/pub/Func/release_osx-arm64/`. Common RIDs: `osx-arm64`, `osx-x64`, `linux-x64`, `win-x64`.

```bash
./out/pub/Func/release_osx-arm64/azfunc --version
```

### Running Tests

Tests can be run using:

- **Visual Studio Test Explorer** - Use Test Explorer in Visual Studio
- **VS Code** - Using the `.NET Core Test Explorer` extension to discover and run tests
- **Command line** - Use `dotnet test` commands below

The CLI end-to-end scaffold builds `azfunc` through a project reference and runs its apphost in an isolated test directory. No separately installed or published CLI is needed:

```powershell
dotnet test --project .\test\EndToEnd.Tests\EndToEnd.Tests.csproj -c Release --explicit only --filter-trait Category=E2E
```

#### .NET end-to-end tests

Both scenarios are explicit tests tagged `Category=E2E`. On Windows x64, the command above opts into the CLI version smoke test and a .NET install/init/run journey. When the .NET journey runs, shared fixtures pack the .NET stack and Host workloads once from the same checkout and install them once for the .NET test collection. The fixture opts out of publisher verification only for those private packages and checks their installed versions. The journey scaffolds a project in its own scratch directory, invokes an HTTP function, and verifies the listener closes. On other platforms, the .NET journey is skipped and the opted-in version smoke test still runs.

The generated app requires .NET 10 and its ASP.NET Core runtime. Public CI points `DOTNET_ROOT` at the installation provisioned by the job so subprocesses use that installation instead of the agent's machine-wide SDK. For local runs with a non-default installation, set `DOTNET_ROOT` to a .NET installation with the SDK and runtimes needed by the CLI and the app. Package restore during `azfunc new app` and `azfunc run` uses the repository's `upstream-public` NuGet feed by default; `FUNC_E2E_NUGET_SOURCE` can select an approved feed or absolute local feed path. Other stacks are deferred and do not appear in the results.

The [public build pipeline](eng/ci/public-build.yml) runs both tests in its dedicated **CLI end-to-end tests (Windows x64)** job. The E2E project runs separately from the main solution so the general build job does not run it again. In Azure Pipelines, **Extensions → e2e-summary** shows the test runner command and each scenario's checks and outcome. When the runner produces a TRX, the **Tests** tab shows individual results, and the `e2e_dotnet_windows_x64` artifact retains the TRX, captured CLI output, and Markdown summary. If setup or build fails before a report is generated, check the failing step's logs. The official release pipeline does not run this job yet. The E2E job does not publish workload packages or deploy an app.

#### Unit Tests

```bash
dotnet test test/Func.Tests/Func.Tests.csproj
```

#### Dashboard and terminal checks

The dashboard model and interaction tests do not require a live terminal:

```powershell
dotnet test .\test\Func.Tests\Func.Tests.csproj --filter "FullyQualifiedName~Hosting.Dashboard|FullyQualifiedName~Console.Terminal|FullyQualifiedName~Console.Clipboard|FullyQualifiedName~ConsoleInterruptCoordinatorTests"
```

With the normal host/project workloads installed, use `azfunc run --demo` from
an initialized project in a real terminal to qualify mouse scrolling, selection,
resize, and restoration. The demo replaces the event source, not startup
prerequisites. Verify Ctrl+C copies selected text without terminating
the host, then verify Ctrl+C stops it after selection is cleared. Check plain
and JSON output independently, including redirection.

String-writer tests cannot establish real terminal geometry or native mode
restoration. Native terminal checks must run on the operating system being
qualified; cross-publishing an RID is not a native execution test. Include
Windows Terminal/VS Code, macOS Terminal/iTerm2, Linux terminals, and SSH/tmux
where support is claimed.

On Windows, opt into the isolated ConPTY qualification (also enabled in the
public build's Windows terminal job):

```powershell
$env:FUNC_TERMINAL_NATIVE_TESTS = '1'
dotnet test .\test\Func.Tests\Func.Tests.csproj --filter "FullyQualifiedName~ConPtySmokeTests"
Remove-Item Env:\FUNC_TERMINAL_NATIVE_TESTS
```

The probe checks raw keyboard/mouse input, bracketed paste, Unicode, bottom-row
painting, prompt handoff, and native mode restoration in a test-owned console.
It does not operate on the developer's interactive terminal or clipboard.

On Linux or macOS, use the pinned .NET SDK and Python 3 (standard library only):

```sh
python3 test/Func.Tests/Console/Terminal/Probe/run_unix_probe.py --build --report out/tui-native-results.json
```

The `Native macOS terminal tests` GitHub Actions workflow runs this command
on both ARM64 and Intel hosted Macs, verifies the actual .NET process
architecture, and preserves native JSON and test-result artifacts.

This builds the candidate and runs it in a private PTY with a real foreground
process group. It checks mouse input, Unicode, paste isolation, resize,
suspend/resume, restored terminal attributes, and that Ctrl+C input does not
signal either the probe or its child process. The JSON report identifies the
OS, machine and .NET process architectures, runtime version, kernel, and probe
binary hash. Check the process architecture when qualifying Apple Silicon;
an x64 .NET SDK under Rosetta does not qualify the ARM64 adapter.
Failure exits nonzero and
retains diagnostic output. It never reads or overwrites the desktop clipboard.
Darwin restoration checks exclude only `PENDIN`, the kernel's pending-input
state set when canonical mode is restored; every configurable attribute is
still compared, and pending input is never flushed to make the check pass.

The same probe participates in the opt-in native test suite on Unix:

```sh
FUNC_TERMINAL_NATIVE_TESTS=1 dotnet test test/Func.Tests/Func.Tests.csproj --filter "FullyQualifiedName~UnixPtySmokeTests"
```

In addition, manually qualify the actual terminal emulator: select wrapped
and Unicode log text, copy and paste it into an editor, resize during streaming,
and verify the host remains running after copying. On macOS, check Terminal.app
and iTerm2 when available. Automated PTY results do not prove desktop clipboard
permissions or emulator rendering.

Clipboard unit tests use substitutes. Do not write to a developer's real
clipboard in unattended tests; use an isolated desktop or explicitly initiated
manual checks. A successful OSC 52 write means the request was sent, not that
the terminal accepted it.

The separate `FUNC_CLIPBOARD_NATIVE_TESTS=1` opt-in enables real `pbcopy`/`pbpaste`
round-trip tests on disposable macOS desktops. The macOS CI workflow enables it
only on its hosted VMs. Unlike `FUNC_TERMINAL_NATIVE_TESTS`, this replaces the
desktop clipboard and must not be enabled in ordinary developer test runs.

#### CLI Process Smoke Tests

`WorkloadProgramSmokeTests` and `SetupProgramAdvisoryTests` run bounded CLI processes with isolated user, workload, cache, and temporary state.
`CliProcessTestRunner.RunAsync` retains the test-built CLI as its default. `RunExecutableAsync` requires an absolute executable/apphost path and
launches that target directly, without the test assembly's runtime configuration or dependency file. Invalid targets fail without a default-target fallback.

The empty-inventory test also exercises the normal host-platform product output. Its path comes from the resolved CLI project reference through
test assembly metadata; no artifact download, dependency copying, global CLI installation, or separate publish is required.
Explicit-target diagnostics include the executable SHA-256, available file-version metadata, and a deterministic fingerprint of the provisioned
directory's relative paths and file hashes. These identify the tested inputs; a directory fingerprint is not release authentication.
Explicit apphosts use their own runtime/dependency context and a private `DOTNET_BUNDLE_EXTRACT_BASE_DIR` under the test's `process-state` directory.

##### Optional Preview 3 paired replay (Windows x64)

The empty-inventory contract can also qualify the current product candidate against the independently released **5.0.0-preview.3** baseline
(tag `v5.0.0-preview.3`, RID `win-x64`). This is a bounded real-process check for #5353, not a general differential or cross-platform qualification framework.

Provision `func-win-x64.zip` locally before running the test. Its version-pinned distribution provenance is:

```text
https://cdn.functions.azure.com/public/cli/v5/5.0.0-preview.3/func-win-x64.zip
```

The required archive SHA-256 is:

```text
06fdd97d0e17fff6b7da1e2d2701a01e9fac21f63c6c007cfb79004ec3b5a73b
```

**The test never downloads this archive.** Only this empty-inventory scenario reads `FUNC_CLI_TEST_PREVIEW3_ARCHIVE`.
The value must be an absolute path to an existing, caller-supplied archive. The test verifies the fixed digest before extraction or execution,
requires a Windows x64 OS and test process, and accepts only the release ZIP's single, nonempty root-level `func.exe`.
Links, directories, nested apphosts, duplicate entries, extra files, and paths that could escape extraction storage are rejected before any entry is written.
The exact apphost is extracted into fresh test-owned storage under `process-state`, never installed globally or selected through PATH.

From an already-restored checkout, build and run the ordinary focused check in PowerShell:

```powershell
dotnet build .\test\Func.Tests\Func.Tests.csproj --no-restore
dotnet test .\test\Func.Tests\Func.Tests.csproj --no-build --no-restore `
  --filter "FullyQualifiedName~WorkloadProgramSmokeTests.WorkloadListJson_EmptyIsolatedHome_EmitsEmptyArray"
```

Without the setting, only the existing default test-context control and current-product apphost executions run; that is **not** Preview 3 paired qualification.
To opt in, supply the pre-provisioned archive and repeat the same contract:

```powershell
$env:FUNC_CLI_TEST_PREVIEW3_ARCHIVE = 'C:\preprovisioned\func-win-x64.zip'
dotnet test .\test\Func.Tests\Func.Tests.csproj --no-build --no-restore `
  --filter "FullyQualifiedName~WorkloadProgramSmokeTests.WorkloadListJson_EmptyIsolatedHome_EmitsEmptyArray" `
  --output Detailed
```

The setting adds a separately reported Preview 3 baseline execution, with its release identity, archive path, expected and verified archive hashes,
and the existing executable/layout/process diagnostics. The actual baseline/candidate pair is **Preview 3 apphost versus current-product apphost**;
the default test context remains a control, not a released baseline. Each execution has independent writable homes and project input, with the same
sanitized environment policy, unused endpoints, version-cache policy, 60-second execution limit, and empty-inventory assertions.
The check compares the semantic contract, not stdout bytes. A supplied invalid archive, unsupported platform, extraction/layout failure, apphost launch
failure, timeout, or behavioral failure fails the test; there is no silent skip or substitution with another CLI.
