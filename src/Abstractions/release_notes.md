# Azure Functions CLI Abstractions

## Unreleased

## 5.0.0-rc.1

#### Changes

- **Compatibility:** Project initialization now runs through installed workload templates selected via project stacks; the legacy stack-owned project initialization contracts were removed. Stack workloads must be rebuilt against this version. (#5942, #6111, #6126, #6135)
- Added contracts for workload-owned stack metadata, shared Functions reporting, template post-actions (restore and add reference), `func-stack` template constraints and project attributes, and stack start options with an offline policy for project preparation. (#5987, #5988, #5998, #6001, #6002, #6008, #6031, #6105)
- Track the public API surface with analyzer baselines. (#6125, #6134)
- **Compatibility:** `FunctionsProjectHostRunContext` now takes the selected `IFunctionsWorker` instead of a worker runtime string and exposes it as `Worker`. The `WorkerRuntime` property was removed; read `context.Worker.WorkerRuntime` instead. Workloads built against earlier previews that read `WorkerRuntime` must be rebuilt. (#5973)
- **Compatibility:** Updated `System.CommandLine` from 2.0.6 to 3.0.0. Workloads built against 2.0.6 continue to load. Workloads rebuilt against this version that use `System.CommandLine` directly, such as `IStartHostOptionContributor` implementations, fail to load in CLI builds that still ship 2.0.6.

## 5.0.0-preview.7

#### Changes

- **Compatibility:** Abstractions now targets `net11.0`. Workload authors must retarget their workloads to `net11.0` and rebuild against the updated contracts for the .NET 11-based Azure Functions CLI.
- Removed the `Microsoft.Extensions.DependencyInjection.Abstractions` package reference because it is now part of the `net11.0` shared framework.
- Added the `IProjectStack` contract for stack and language metadata. (#5707)
- Added `FunctionsProject.Language` virtual property so workloads can report the detected project language to the CLI (used by `func init` adopt mode). (#5300)
- Made the bundle, project, and worker result record hierarchies closed. (#5957)
