# Azure.Functions.Cli.Workloads.Host

## Unreleased

## 4.1055.100-rc.1

- Report actual bound listening URLs after startup so the Azure Functions CLI can display the OS-assigned port for local runs using `--port 0`. (#5861)
- Emit a structured event when the host stops restarting a failing language worker so the CLI can fail `func run` with a clear error. (#6139)
- Give language workers a NUL standard input on Windows. (#6120)
- The WebHost dependency remains at 4.1055.100.

## 4.1055.100-preview.2

- Retarget the host workload to `net11.0` and rebuild the host executable; the WebHost dependency remains at 4.1055.100. (#5928)

## 4.1055.100-preview.1

- Updated the host payload to `Microsoft.Azure.WebJobs.Script.WebHost` 4.1055.100, matching [Azure/azure-functions-host v4.1055.100](https://github.com/Azure/azure-functions-host/releases/tag/v4.1055.100).

## 4.1054.200-preview.3

- Updated the host payload to `Microsoft.Azure.WebJobs.Script.WebHost` 4.1054.200, matching [Azure/azure-functions-host v4.1054.200](https://github.com/Azure/azure-functions-host/releases/tag/v4.1054.200).

## 4.1048.200-preview.3

- Fixed RID-specific packages to place the host payload under `tools/<rid>` so the CLI can launch the selected implementation.

## 4.1048.200-preview.2

- Updated package layout to RID pointer format for per-OS/arch workload resolution. Compatible with CLI `5.0.0-preview.3`+; not compatible with earlier CLI releases.

## 4.1048.200-preview.1
