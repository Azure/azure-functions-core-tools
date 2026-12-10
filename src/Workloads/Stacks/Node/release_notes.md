### Azure.Functions.Cli.Workloads.Node <version>

- Report npm's stderr as warnings when npm succeeds and as errors only when it fails, so `npm warn` lines no longer print as `Error:` during `func init` and `func run`. (#6204)
