# Templates Architecture

CLI v5 Templates Architecture describes the Template Engine for creating Functions projects with `func init` and adding functions with `func new`.

`func init` asks the selected `IProjectStack` for an exact template identity, resolves it among installed project templates for the language, and binds `func.host.json` options to native parameters. Dry runs validate parameters and conflicts before writes. Creation requires a template with no legacy fallback. Adoption and missing-language completion may select no template for configuration-only work, or run an adoption template that adds files without overwriting existing ones. Explicit init template selection is deferred. PowerShell creation requires a compatible template that is not yet shipped.

Template-driven project initialization is not release-qualified, and `func new` still reports that function generation and template listing are temporarily unavailable.

The first generation command slice targets .NET 10 isolated/C# with the workload-provided project, HTTP trigger, and Timer trigger templates. Microsoft.TemplateEngine owns discovery and the persistent cache in the CLI hive. Custom constraints remain a separate increment. Standalone package install and uninstall are available through `func templates`, independently of generation. Search awaits the separate CDN-backed index and client.

- [Architecture](architecture.md) — current foundation, proposed design, and component responsibilities.
- [Implementation](implementation.md) — existing infrastructure, remaining work, and validation.
- [Template package management](package-management.md) — `func templates`
  install and uninstall behavior, including the dedicated template feed, and the
  future CDN-backed search design.

Earlier designs and investigations are preserved in the [archive](archive/). Their old command names, source-registration plans, helper inventories, and first-slice constraints are historical; use the current architecture and implementation pages rather than treating archived task lists as requirements.
