### Azure.Functions.Cli.Workloads.Python 1.0.0-rc.3

- **Compatibility:** Declares `minCliVersion` `5.0.0-rc.2` in a v2 `workload.json`. Released RC1 and RC2 cannot read v2; update the CLI first. Current dev builds with the compatibility gate satisfy this preview minimum. The minimum becomes `5.0.0` at GA. (#6245)
- `func run` no longer writes the project's absolute path into requirements.txt in uv projects, so the file stays the same on every machine. Existing projects get a one-time update to the header line. (#6207)

### Azure.Functions.Cli.Workloads.Python 1.0.0-rc.2

- Fix the Python 3.15 worker failing to start on Windows with a missing `python315.dll` error when the base Python folder, such as one managed by uv, is not on `PATH`. `func run` now adds the selected environment's base Python folder to the host's `PATH`. (#6196)
- Fix the Python 3.15 worker ignoring packages installed in the app's virtual environment. `func run` now adds the environment's `site-packages` folder to the host's `PYTHONPATH`, keeping any `PYTHONPATH` you set.
- On Windows, `func run` now stops before starting the host when the installed Python worker is in a folder too deep to load, instead of the worker failing repeatedly with a misleading import error. The error suggests a shorter `FUNC_CLI_WORKLOADS_HOME`.
- Raise the minimum supported Python version to 3.11. `func run` now rejects Python 3.10 even when the installed worker includes it, and new projects declare `requires-python = ">=3.11"`.
- **Compatibility:** Adapt project contexts to the `IDirectory` filesystem abstraction; requires Azure Functions CLI and Abstractions 5.0.0-rc.2. (#6178)
