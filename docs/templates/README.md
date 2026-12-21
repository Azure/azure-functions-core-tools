# Templates Architecture

CLI v5 Templates Architecture describes the Template Engine for creating Functions projects with `azfunc new app` and adding functions with `azfunc new`.

Use `azfunc new app --language <language> --output my-app` for a default project template, adoption, or missing-language repair. `app` takes no template name. To choose a named project template, use `azfunc new <template> --output my-app`. In an initialized project, `azfunc new <template>` creates an item instead; it does not initialize a project for an item request. Use `azfunc new create <template>` when the template name collides with a subcommand. Dry runs validate parameters and conflicts before writes.

Template-driven project initialization and function generation are implemented but not release-qualified.
Run `azfunc new` (with or without `--output <dir>`) for an overview and examples from installed templates, without creating any files. Bare `azfunc new create` shows its command help.
The named-project example shows how to select a language and direct output to a new or empty directory outside an existing Functions project. Run function-template examples from an initialized project that uses the indicated language.
Use `azfunc new list` to browse all visible installed templates. For a named project template, look for rows with Type `project` and pass a value
from the **Short names** column to `azfunc new`. Creation reserves `--force` and does not offer a JSON format.

Use `--allow-scripts yes|no|prompt` to control template script post-actions. `yes` runs them without confirmation, `no` skips them and shows manual instructions, and `prompt` asks before each script. When omitted, the CLI prompts on interactive consoles and skips otherwise. `--non-interactive` prevents prompting. Allowed scripts run with your full permissions; this is consent, not a sandbox. Skipping a script does not fail creation or delete generated files.

The .NET, Go, Java, Node.js, PowerShell, and Python workloads provide project and item templates. Microsoft.TemplateEngine owns discovery and the persistent cache in the CLI hive. `azfunc new` lists installed templates and manages standalone packages independently of generation. Search uses a separate index; until the Functions index is published to the CDN, it defaults to a temporary index checked into this repository, and `FUNC_CLI_TEMPLATES_SEARCH_INDEX_URL` overrides it.

- [Architecture](architecture.md) — current foundation, proposed design, and component responsibilities.
- [Implementation](implementation.md) — existing infrastructure, remaining work, and validation.
- [Template package management](package-management.md) — `azfunc new`
  search, list, install, update, and uninstall behavior, including the dedicated template
  feed and the search index format.

Earlier designs and investigations are preserved in the [archive](archive/). Their old command names, source-registration plans, helper inventories, and first-slice constraints are historical; use the current architecture and implementation pages rather than treating archived task lists as requirements.
