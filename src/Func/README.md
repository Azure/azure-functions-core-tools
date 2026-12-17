# Azure Functions CLI

The func CLI is used to create, develop, test, run, and debug Azure Functions locally.

## Usage

```
func <command> [options]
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
| `init` | Initialize a new Azure Functions project. |
| `new` | Create a new function from a template. |
| `run` | Launch the Azure Functions host runtime (alias: `start`). |
| `setup` | Prepare local CLI dependencies (host, worker, stack, templates, extension bundle). |
| `update` | Update the Azure Functions CLI. |
| `version` | Display the current CLI version. |

### Template Management

| Command | Description |
|---------|-------------|
| `templates list` | List installed templates. |
| `templates search` | Search templates in the template index. |
| `templates details` | Show template details, including the package that provides it. |
| `templates install` | Install a template package. |
| `templates uninstall` | Uninstall a managed template package. |
| `templates update` | Update managed template packages. |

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
func new app --language csharp

# Create a new function
func new httptrigger --name MyFunction

# Run the Functions host
func run

# Install a workload
func workload install dotnet

# List installed workloads
func workload list

# Set up all dependencies for the current project
func setup
```

### Offline project preparation

`func run --offline` (also available as `func start --offline`) uses installed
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
