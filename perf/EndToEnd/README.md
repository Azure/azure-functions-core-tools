# End-to-end CLI performance

Crank runs a BenchmarkDotNet harness that launches the **published,
runtime-specific, self-contained, single-file `func` executable** once per
operation. The initial command is `func version`, on Linux x64.

## Run locally

Install the SDK selected by the repository's `global.json`, PowerShell 7, and
Git. Run on an x64 machine matching the target OS. The runner separately
publishes the CLI and harness, then uses Crank to execute the staged harness;
no globally installed `func` is used.

```powershell
pwsh ./perf/EndToEnd/run.ps1

# Quick end-to-end qualification, not a useful performance sample:
pwsh ./perf/EndToEnd/run.ps1 -Job dry -OutputDirectory ./out/perf-smoke

# Select a command:
pwsh ./perf/EndToEnd/run.ps1 -Command version -OutputDirectory ./out/perf-version

# Rerun into an existing output directory, deleting its previous inputs and results:
pwsh ./perf/EndToEnd/run.ps1 -Force
```

Each run needs a fresh output directory; pass `-Force` to delete the previous
`input` and `results` directories instead. The default is `out/perf`. The runtime
defaults to the current OS (`win-x64` or `linux-x64`); pass `-Runtime` to set it
explicitly. Only `linux-x64` is part of the initial CI matrix. Use `-Port` if the
default loopback agent port 5010 is occupied. The agent runs only for the invocation and is terminated
in cleanup; do not expose it to other machines. Its temporary workspace is also
removed in cleanup.

## Measurement contract

Each operation includes process creation, startup, command execution, output
draining/validation, and process shutdown. Setup and unmeasured smoke execution
precede BenchmarkDotNet warmup. Each child has a ten-second timeout; failures,
invalid output, and missing timing results fail the run.

The CLI uses an isolated home and empty workload/project directories,
noninteractive redirected I/O, and disabled telemetry. Its update cache is
seeded with `0.0.0`, preventing an unrelated GitHub update check from dominating
the measurement. These are **fresh-process, warm-filesystem-cache** timings,
not cold-cache or first-run measurements. They do not represent installations
with workloads. Crank's in-process setting applies to the harness, not `func`.

`results/results.json` contains Crank's combined BenchmarkDotNet results.
The downloaded Markdown report shows mean, error, and standard deviation;
JSON timing values use BenchmarkDotNet's nanosecond units.
The `Invocation` column shows `func` and the actual arguments for each case;
arguments requiring quoting use JSON string escaping. The `Command` column
continues to show the case ID used by `-Command`.
`results/provenance.json` records the commit, executable hash and size, RID,
SDK/tool versions, selected commands, and measurement settings. Agent,
benchmark, and controller logs are retained for diagnosis.

Do not interpret harness allocation or process counters as CLI memory usage.
Shared CI machines introduce noise: the pipeline collects observations and
does not enforce regression thresholds or compare against a historical baseline.

## Add a command

Add one `CommandCase` to `CommandCase.All` in `CommandCase.cs`, with a unique
name, an argument array, a stdout validation regex, and optionally an expected
exit code. The shared launcher and pipeline discover every case automatically;
`-Command` restricts a run to one case. Add fixture/setup support before adding
commands that need an initialized project or workloads: the initial environment
is intentionally empty. Long-running commands such as `start` require a
different measurement contract and should not be added as finite command cases.

The harness inherits the repository's root build targets, central package
versions, and NuGet configuration. Local build outputs go under `out/bin` and
`out/obj`, just like other repository projects. `run.ps1` publishes the
self-contained harness and single-file `func` independently, placing `func`
under `cli` beside the harness. Crank receives the published output.
The agent runs both staged applications; it does not build either one or
install an SDK/runtime for the benchmark job.

The published CLI is staged beside the harness, uploaded without rebuilding,
and launched by the harness from its exact path. Linux executable permissions
are restored in unmeasured setup before the benchmark.

## ReadyToRun comparison

CLI publishes enable `PublishReadyToRun` by default while retaining the
self-contained, single-file distribution. Pass `-p:PublishReadyToRun=false`
to opt out. Workload publishing is unchanged.

Run this separate paired comparison with PowerShell 7 on Windows, Linux, or
macOS x64/arm64:

```powershell
pwsh ./perf/EndToEnd/compare-ready-to-run.ps1 -Iterations 40 -OutputDirectory ./out/r2r
```

Choose a new output directory. The script publishes Release builds with R2R
disabled and enabled, packs and installs the repository's Python stack into an
isolated workload home, and measures:

- `func version`, with the same installed Python workload for both variants.
- `func init --stack python --language python --name PerfProject --allow-scripts no --package-manager pip`,
  creating a new project every time. This template needs neither Python execution
  nor a dependency restore, keeping package-manager and network costs out of the
  measurement. Generated project files and the persisted stack are validated.

Each invocation has a fresh process, CLI home, and project directory. Telemetry
is disabled, the update cache is seeded to keep the update advisory offline,
and I/O is redirected and drained. Preparation, validation, and cleanup are
outside the measured interval. Five unmeasured warmups precede each variant's
samples, and paired samples alternate which variant runs first.

These are **process-cold, warm-filesystem-cache** timings, not reboot-cold,
OS-cache-cold, or interactive-terminal measurements. The script never clears
shared OS caches. Fresh homes include rebuilding the template cache on every
`init`, unlike the existing Crank harness's reused home. The single first
observation per case/variant is recorded separately, is order-dependent, and
is not evidence of a cold-cache improvement.

`comparison.json` preserves all samples, mean/median/sample standard deviation/
p95, commands, build properties, binary hashes, SDK/OS information, commit and
working-tree diff. It also records executable and ZIP sizes. ZIPs contain only
the shipped executable, excluding PDBs and workload packages; they are unsigned,
so final signed distribution sizes may differ. Published binaries, archives,
and the workload fixture remain in the output directory for inspection.

### Initial observations

Measured on Windows x64 with SDK 11.0.101, 40 samples per variant, using the
command above. Lower times are better; results are observations on one shared
machine, not regression thresholds or guarantees for other platforms.

| Command | Baseline mean | R2R mean | Reduction |
| --- | ---: | ---: | ---: |
| `version` | 521.66 ms | 270.73 ms | 48.10% |
| `init` (Python, pip) | 1138.68 ms | 446.62 ms | 60.78% |

All six supported RIDs were published on Windows using `PublishAllRids` with
R2R both disabled and enabled. Only Windows x64 was executed. Sizes below are
MiB (1,048,576 bytes), measured from the single executable and an
optimal-compression ZIP containing that executable.

| RID | Baseline | R2R | Increase | Baseline ZIP | R2R ZIP | ZIP increase |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| win-x64 | 88.31 | 129.36 | 46.48% | 38.43 | 54.47 | 41.73% |
| win-arm64 | 96.76 | 147.69 | 52.63% | 36.83 | 51.37 | 39.51% |
| linux-x64 | 85.19 | 126.69 | 48.72% | 37.78 | 54.06 | 43.12% |
| linux-arm64 | 92.06 | 142.78 | 55.09% | 35.75 | 50.19 | 40.37% |
| osx-x64 | 85.58 | 127.39 | 48.85% | 38.01 | 54.61 | 43.66% |
| osx-arm64 | 91.56 | 142.35 | 55.48% | 35.33 | 49.85 | 41.09% |

To reproduce all-RID publishing, use absolute output roots so MSBuild does not
resolve them relative to the CLI project:

```powershell
$baseline = Join-Path (Get-Location) 'out/r2r-baseline-all'
$readyToRun = Join-Path (Get-Location) 'out/r2r-enabled-all'
dotnet build ./src/Func/Func.csproj -c Release -t:PublishAllRids -p:CI=true `
    -p:PublishReadyToRun=false "-p:AllRuntimesPublishRoot=$baseline"
dotnet build ./src/Func/Func.csproj -c Release -t:PublishAllRids -p:CI=true `
    -p:PublishReadyToRun=true "-p:AllRuntimesPublishRoot=$readyToRun"
```

Cross-publishing depends on the SDK's host/target crossgen support. Successful
publishing alone does not validate startup performance on the target OS.

## CI registration

Create an Azure DevOps pipeline pointing to `eng/ci/performance.yml` on `vnext`,
using the same repository and 1ES resource/pool permissions as `public-build.yml`.
Adding YAML alone does not register or enable a pipeline.

The pipeline runs nightly at 08:00 UTC on `vnext` and can be queued manually.
There are no push or PR triggers. It publishes `perf_linux_x64` with the
results and logs, including diagnostics on failure. A manual run measures the
selected source revision. No external result database is required.
