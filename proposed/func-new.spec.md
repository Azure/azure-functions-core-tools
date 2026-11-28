# `func new`

Navigation gateway, not a competing specification. Start with [Templates Architecture](../docs/templates/README.md), then the [proposed behavior contract](../docs/templates/architecture.md) and [implementation baseline and authorization gates](../docs/templates/implementation.md).

## Current behavior

[NewCommand](../src/Func/Commands/NewCommand.cs) retains one positional `[path]`, `--name` / `-n`, `--template` / `-t`, `--force`, `--non-interactive`, `--list` / `-l`, and `--format`, plus inherited/global options. It has no positional template selector, `--path`, `--output` or public dry-run. It creates functions from installed item templates in an initialized project; `--list` remains unavailable.

`func new` skips first-run setup. Unrecognized projects fail without running setup or modifying the target.

The existing [Templater](../src/Func/Templates/Engine/Templater.cs) lists installed templates, including those exposed from workload `templateRoot` paths. `func new` filters by item type and effective project language before matching identities or short names, binds selected-template options, performs native preflight, creates files, and dispatches merged post actions in plain and JSON modes. Output format is validated before writes. `--list` reports unavailable before the initialization check. Public dry-run, package lifecycle, and grammar changes remain out of scope; historical specifications and checkboxes are evidence only.

JSON stdout is exactly one document with snake_case keys and lowercase status values, matching `func setup`. After creation it includes `success`, `exit_code`, `error` (failures only), `template`, `name`, `language`, `output_path`, `files`, and a single `post_action_status`: `success`, `failure` (any action failed, was unsupported, or threw), or `cancelled`. Anything but `success` returns `success: false` and exit code 1 while retaining the created files. Pre-creation failures contain only `success: false`, `exit_code`, and `error`. Dispatcher diagnostics go to stderr.

Four dependencies remain: workload and child-process output is discarded until #6002's `WorkloadPostActionProcessor` forwards an `IFunctionsReporter` (then JSON mode should send it to stderr); #6002/#6008's post-action stack must expose per-action results before JSON can list them; #5963's dispatcher must implement its allow/deny/prompt TODO before post-action approval is available; and JSON mode should pass `AllowRunScripts.No` once #6011 lands. See the [JSON contract](../docs/templates/architecture.md#func-new-json).
