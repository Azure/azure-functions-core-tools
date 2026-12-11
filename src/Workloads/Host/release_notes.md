### Azure.Functions.Cli.Workloads.Host 4.1055.100-rc.2

- Fix `func run` crashing host logging with a `NullReferenceException` when a function fails, which returned HTTP 500 from the logger and shut the host down on queue and other trigger failures. (#6201)
