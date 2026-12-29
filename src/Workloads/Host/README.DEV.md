# Azure Functions CLI - Host workload (dev notes)

Repo-only notes for contributors. Not packaged into the nupkg.

## Pack details

Release packaging creates RID-specific, self-contained packages by passing `-p:PackAllRids=true -p:SelfContained=true`. Each self-contained payload is placed
under `tools/<rid>/`, and its package id is suffixed with that RID. For example, the Windows x64 package contains
`tools/win-x64/Azure.Functions.Cli.Workloads.Host.exe`.

## Local CLI/host iteration

For local CLI/host iteration, set `FUNC_HOST_CONTENT_ROOT` to a built host
content root that contains `Azure.Functions.Cli.Workloads.Host(.exe)` and
`workers/workers.txt`. The CLI then skips workload resolution/installation and
launches that local content root through the normal start pipeline.

## Launch contract

The workload executable bootstraps the packaged Azure Functions Host. The CLI
resolves the RID-specific package, sets the process working directory and
prepared environment, and builds the host arguments. The working directory and
`AzureWebJobsScriptRoot` both point to the prepared app's startup directory.

The CLI-to-host stdin pipe is used to request shutdown. On Windows, the host
retains the pipe for shutdown monitoring and gives language workers NUL stdin.

For dynamic ports, the CLI passes port `0` and reads the bound address after
startup. The shell emits `host.listen_uri` in a structured log record.
Scoped IPv6 zone identifiers are URI-encoded.

The host event stream is newline-delimited JSON with
`source: "azure-functions-cli-host"` and `schema_version: 1`. The CLI parses
these records before falling back to plain line output. To capture raw host
`ILogger` records for diagnostics, set `FUNC_HOST_RAW_LOG_CAPTURE_PATH` to an
absolute file path.

The shell consumes `--enable-auth` and forwards `--urls <value>` and other
host-supported arguments unchanged. For HTTPS, the CLI checks for
`host-https-v1.txt` in the host payload before sending `--https-endpoint`,
`--https-cert`, and optionally `--https-password-file`. The latter two carry
absolute file paths; only the host reads the password. The shell consumes
these arguments and configures a single Kestrel HTTPS endpoint. It preserves
endpoint defaults but rejects configured `Kestrel:Endpoints` to avoid silently
discarding endpoint-specific TLS policy. HTTPS links keep the reported bind
address.

Private CLI options such as `--script-root`, `--port`, `--address`, `--cors`,
`--cors-credentials`, and `--functions` are resolved by the CLI before the
host process is launched; they are not shell options.
