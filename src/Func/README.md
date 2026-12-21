# Azure Functions CLI

Use `azfunc` to create, develop, test, run, and debug Azure Functions locally.

## Usage

```
azfunc <command> [options]
```

## Global Options

| Option | Description |
|--------|-------------|
| `--verbose` | Enable verbose output. |
| `--version` | Show version information. |
| `-h, --help` | Show help and usage information. |

## Commands

### Project Commands

| Command | Description |
|---------|-------------|
| `new app` | Create, adopt, or repair an Azure Functions project. |
| `new <template>` | Create a project or add a function from a template. |
| `run` | Launch the Azure Functions host runtime (alias: `start`). |
| `setup` | Prepare local CLI dependencies (host, worker, stack, templates, extension bundle). |
| `update` | Update the Azure Functions CLI. |
| `version` | Display the current CLI version. |

### Template Management

| Command | Description |
|---------|-------------|
| `new list` | List installed templates. |
| `new search` | Search templates in the template index. |
| `new details` | Show template details, including the package that provides it. |
| `new install` | Install a template package. |
| `new uninstall` | Uninstall a managed template package. |
| `new update` | Update managed template packages. |

### Workload Management

| Command | Description |
|---------|-------------|
| `workload install` | Install a workload. |
| `workload uninstall` | Uninstall a workload. |
| `workload update` | Update an installed workload in place. |
| `workload list` | List installed workloads. |
| `workload search` | Search the workload catalog. |
| `workload prune` | Remove inactive side-by-side workload installs. |

### Profile Management

| Command | Description |
|---------|-------------|
| `profile list` | List available Azure Functions profiles. |
| `profile show` | Show details for an Azure Functions profile. |
| `profile set` | Set the default profile for a Functions project. |

## Examples

```bash
# Initialize a new project
azfunc new app --language csharp

# Create a new function
azfunc new httptrigger --name MyFunction

# Run the Functions host
azfunc run

# Install a workload
azfunc workload install dotnet

# List installed workloads
azfunc workload list

# Set up all dependencies for the current project
azfunc setup
```

### Offline project preparation

`azfunc run --offline` (also available as `azfunc start --offline`) uses installed
workloads and prevents CLI-managed dependency downloads during preparation.
.NET builds use existing restore assets, Go uses local modules and toolchains,
and Maven runs offline. A Maven wrapper is not run offline because it can
download Maven; build first and use `--no-build`. Node.js requires
`node_modules` to exist. Python projects with `requirements.txt` currently
cannot synchronize dependencies offline and must be run without `--offline`.

Offline mode does not sandbox project-controlled build scripts, MSBuild targets
or Maven plugins. Such code can still access the network. `--no-build` skips
optional builds, not dependency installation, and combines independently with
workload-specific preparation options.

## Additional documentation

- [Azure Functions documentation](https://learn.microsoft.com/azure/azure-functions)
- [Azure Functions CLI on GitHub](https://github.com/Azure/azure-functions-core-tools)

## Feedback & contributing

https://github.com/Azure/azure-functions-core-tools
