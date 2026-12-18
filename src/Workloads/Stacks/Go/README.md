# Azure Functions CLI – Go workload

This workload extends the Azure Functions CLI (`azfunc`) with Go project
support: `azfunc new app --stack go` scaffolding, `azfunc new` trigger templates,
language-specific options, and (via the workload model) any future Go-only
commands.

## Install

```bash
azfunc workload install Azure.Functions.Cli.Workloads.Go
# or by alias
azfunc workload install go
```

## Templates

The workload includes TemplateEngine templates for a Go project (`func-proj` or `go`)
and these triggers: `blobtrigger`, `cosmosdbtrigger`, `eventgridblobtrigger`,
`eventgridtrigger`, `eventhubtrigger`, `httptrigger`, `queuetrigger`,
`servicebusqueuetrigger`, `servicebustopictrigger`, and `timertrigger`. The
project targets Go 1.25 or later and pins the Go worker SDK. Generated trigger
files register with the project's shared `app` during package initialization;
use a unique name for each function.

`azfunc new app` creates the project, and `azfunc new` adds a function; its first
argument is the item template's short name:

```shell
azfunc new app --output MyApp --stack go
cd MyApp
azfunc new httptrigger --name Hello
azfunc new timertrigger --name Tick
```

## Status

Preview.

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
