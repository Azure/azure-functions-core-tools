### Azure.Functions.Cli.Workloads.Node 1.0.0-rc.2

- Adapt project and template post-action contexts to the `IDirectory` filesystem abstraction. Requires Azure Functions CLI and Abstractions 5.0.0-rc.2. (#6175, #6178)
- Node item templates no longer add `src/functions` to the output folder when a function is created outside the project root, such as with `--output <folder>` or from a project subfolder. Functions created at the project root still go to `src/functions`. (#6330)
