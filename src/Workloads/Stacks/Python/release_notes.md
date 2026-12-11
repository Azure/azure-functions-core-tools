### Azure.Functions.Cli.Workloads.Python <version>

- Fix the Python 3.15 worker failing to start on Windows with a missing `python315.dll` error when the base Python folder, such as one managed by uv, is not on `PATH`. `func run` now adds the selected environment's base Python folder to the host's `PATH`. (#6196)
