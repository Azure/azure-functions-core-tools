### Azure.Functions.Cli.Workloads.Host 4.1055.100-rc.2

- Make `func run --functions` load only the named functions, accepting several names and taking precedence over the `functions` list in `host.json`. (#6096)
- Fix `func run` crashing host logging with a `NullReferenceException` when a function fails, which returned HTTP 500 from the logger and shut the host down on queue and other trigger failures. (#6201)
