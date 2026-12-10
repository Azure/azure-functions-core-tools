### Azure.Functions.Cli.Workloads.Node <version>

- Write npm's stdout and stderr to the reporter's `Output` and `Error` as they arrive, with no prefix, and decide failure from npm's exit code, so `npm warn` lines no longer print as `Error:` during `func init`. (#6204)
