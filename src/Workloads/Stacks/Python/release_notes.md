### Azure.Functions.Cli.Workloads.Python 1.0.0-rc.3

- `azfunc run` no longer writes the project's absolute path into requirements.txt in uv projects, so the file stays the same on every machine. Existing projects get a one-time update to the header line. (#6277)
- `azfunc run --offline` now starts pip projects that have a requirements.txt when a working virtual environment already exists, without running pip. Dependencies aren't checked against requirements.txt; run without `--offline` to update them. (#6203)
- **Compatibility:** Adapt template post-actions to `IFile` targets and stamp the package with the workload contract version. Requires Azure Functions CLI and Abstractions 5.0.0-rc.3. (#6256, #6350)
