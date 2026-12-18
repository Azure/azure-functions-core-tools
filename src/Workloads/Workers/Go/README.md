# Azure Functions CLI – Go worker workload

Content workload that ships the Go worker assets (a static `worker.config.json`
plus any supporting files) consumed by the Azure Functions CLI host. The host
launches a user-built Go executable (`bin/app`) at runtime.

## Install

```bash
azfunc workload install Azure.Functions.Cli.Workloads.Workers.Go
# or by alias
azfunc workload install go-worker
```

Prerelease CLI builds resolve prerelease workload versions automatically. On a
stable CLI build, `azfunc workload install` resolves only stable versions by
default; if the version you need is a prerelease, pass `--prerelease`, pin the
version, or set `FUNC_CLI_WORKLOADS_PRERELEASE=true`.

## Status

Preview.
