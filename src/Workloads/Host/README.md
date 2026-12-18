# Azure Functions CLI - Host workload

Content workload that ships a small Azure Functions host shell and the host
payload consumed by the Azure Functions CLI when running function apps locally.

## Install

```bash
func workload install host
```

The CLI selects the package for the current runtime.

## Status

Preview.

## Bind address

Use `--address` to specify an IPv4 or IPv6 bind address, or set
`Host.LocalHttpAddress` in the app's `local.settings.json`. The command-line
option takes precedence over the setting. `func start` accepts the same option.
The actual bound IP address is preserved in reported URLs, including loopback
and wildcard addresses.

**Limitation:** The host may generate HTTPS extension webhook URLs even though
the local listener uses HTTP when `--port 0` is used, because the authority is
unknown before binding, or when a non-default `--address` is used. Default
fixed-port runs are unaffected. See [#5889](https://github.com/Azure/azure-functions-core-tools/issues/5889).
