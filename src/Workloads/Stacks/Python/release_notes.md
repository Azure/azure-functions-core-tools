### Azure.Functions.Cli.Workloads.Python 1.0.0-rc.3

- `azfunc run` no longer writes the project's absolute path into requirements.txt in uv projects, so the file stays the same on every machine. Existing projects get a one-time update to the header line. (#6277)
- **Compatibility:** Adapt template post-actions to `IFile` targets and stamp the package with the workload contract version. Requires Azure Functions CLI and Abstractions 5.0.0-rc.3. (#6256, #6350)
