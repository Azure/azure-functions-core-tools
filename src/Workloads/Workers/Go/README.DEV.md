# Azure Functions CLI – Go worker workload (dev notes)

Repo-only notes for contributors. Not packaged into the nupkg.

## Version scheme

Mirrors the Node and Python worker workloads: a single `$(WorkerVersion)`
(three-part SemVer) drives `$(VersionPrefix)`. Go has no upstream worker
NuGet, so `$(WorkerVersion)` is maintained manually in
`Directory.Version.props` alongside any change to the static
`worker.config.json` payload.

A non-empty `$(VersionSuffix)` makes the package a NuGet prerelease. Prerelease
CLI builds resolve prerelease workload versions automatically; stable CLI builds
resolve them only with `--prerelease`, an explicit version pin, or
`FUNC_CLI_WORKLOADS_PRERELEASE=true`.

## Pack details

Go has no upstream worker NuGet; the workload ships a static native
`worker.config.json` under `tools/any/` that points the host at a user-built Go
executable (`bin/app`).
