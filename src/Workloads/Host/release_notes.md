### Azure.Functions.Cli.Workloads.Host 4.1055.100-rc.3

- Store file-based host secrets in the per-app folder that `azfunc run` provides instead of a shared temporary folder. Requires Azure Functions CLI 5.0.0-rc.3. Existing keys are not migrated. (#6341)
