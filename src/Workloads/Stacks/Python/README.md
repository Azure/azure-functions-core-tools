# Azure Functions CLI – Python workload

This workload extends the Azure Functions CLI (`azfunc`) with Python project
support: `azfunc new app --stack python` template selection, template-owned options,
and (via the workload model) any future Python-only commands.

## Install

```bash
azfunc workload install Azure.Functions.Cli.Workloads.Python
# or by alias
azfunc workload install python
```

## Status

Preview. Creation selects `Azure.Functions.Cli.Python.Project.Python` from
installed project templates. Adoption only persists CLI configuration.

## Item templates

Item templates name functions the way Core Tools v4 does. A valid `--name` is
the function name and, for HTTP triggers, the route. A valid name starts with a
letter, ends with a letter or digit, and has 2-128 letters, digits, or
underscores. Any other name uses the template's default name (for example
`http_trigger`) and prints "Function Name is not valid.". Like v4, the host
rejects the name `host` when it starts. The `function_` prefix belongs only to
the blueprint module filename (`functions/function_<name>.py`) used by project
discovery, not to function names or HTTP routes.

## Package managers

When creating a project, `azfunc new app --stack python` gives an explicit
`--package-manager pip` or `--package-manager uv` choice precedence over
project detection. It then preserves the package manager detected from an
existing uv- or pip-managed project. When there is no existing project choice
and no explicit choice, the fresh-project default is uv.
uv projects generate `pyproject.toml` and `.python-version` and restore dependencies with `uv sync`.
uv must already be installed.
If uv restore finds the app is a non-root workspace member, initialization fails
before `uv sync`; use an independent project or exclude the app from workspace
membership. Scaffolded files remain in the destination if restore fails.
The template pins Python 3.15 by default, which is supported on all platforms.
These are template-owned options, not initializer options.
Initialization refuses to overwrite existing files. To scaffold a fresh app,
use `--output` with a new or empty directory. Existing lock files can affect
restoration and later package-manager detection; reconcile them when switching
managers.

`azfunc run` (or `azfunc start`) detects uv projects from `uv.lock` or uv project
configuration and syncs them with `uv sync --project <project-directory>`
before starting the host. `[tool.uv] managed = false` opts out. uv project
settings take precedence over `poetry.lock`; `[tool.uv.pip]` and
`[[tool.uv.index]]` alone do not select uv. A requirements-only directory is
pip-managed even if it has a stale `uv.lock`. When both `uv.lock` and
`poetry.lock` exist, unambiguous project settings determine the manager;
otherwise, remove the unused lockfile.
`uv run azfunc run` is also supported.
uv configuration and `UV_*` environment variables are honored, including
`UV_PROJECT_ENVIRONMENT`; an unrelated activated environment is not used.

After sync, azfunc exports `requirements.txt` for pip-based builds without
overwriting user-authored files, including files created while export is
running. Exported dependency hashes are retained. If uv is unavailable, pip
fallback requires a fully hashed `requirements.txt` and runs pip with
`--require-hashes`; failed installs stop host startup. A failed uv sync or
export also stops startup. Missing pip can be bootstrapped only in a verified,
non-symlink project-local `.venv`.

Python 3.11 or later is required. Python versions are checked against the
installed worker payload for the current platform, with a built-in fallback
when the payload is unavailable; older versions in the payload are ignored.
Non-root uv workspace members and unreadable manifests fail before host
startup; use an independent project or exclude the app from workspace
membership.

On Windows, the Python 3.15 worker needs the base interpreter's
`python315.dll`. For each run, azfunc adds the selected environment's base Python
folder (`sys.base_prefix`) to the front of the host's `PATH`, moving it there if
it's already listed later, so another Python's `python315.dll` can't be loaded
instead. uv-managed Python or Python installed without "Add to PATH" works
without manual `PATH` changes. Your shell
`PATH` is unchanged. If azfunc warns that it could not find `python315.dll`,
check that `<environment>\Scripts\python.exe -c "import sys; print(sys.base_prefix)"`
prints a folder that contains `python315.dll`, or recreate the environment.

The Python 3.15 worker restarts itself as a native executable that doesn't see
the selected virtual environment. For each run, azfunc adds the environment's
`site-packages` folder to the host's `PYTHONPATH`, ahead of any `PYTHONPATH`
set in `local.settings.json` or your shell, so packages installed with uv or
pip can be imported. Your shell `PYTHONPATH` is unchanged. Until the Python
worker supports virtual environments directly, two differences from earlier
Python versions remain on 3.15:

- Packages bundled with the worker, such as `azure-functions`, take precedence
  over the versions installed in your environment.
- `.pth` files in the environment, such as those created by editable installs,
  aren't processed.

On Windows, the Python worker can't load its files from a path longer than 259
characters. Before starting the host, azfunc checks the installed worker for the
selected Python version: Python, extension module, and DLL files for 3.15.
Earlier versions can open long Python file paths only when Windows long paths
are enabled (`LongPathsEnabled`, off by default), so azfunc checks their Python
files only when it's off, and always checks extension modules and DLLs. If one
is too long, azfunc stops with an error naming the file and its length. Set
`FUNC_CLI_WORKLOADS_HOME` to a shorter folder, such as `C:\fwh`, reinstall the
workloads there, and try again. Deep project or virtual environment folders can
hit the same limit and aren't checked.

The stack's `IProjectStack.ReadProjectAttributesAsync` reports `packageManager` as `pip` or `uv`
when project manifests or lock files establish the manager, `uvWorkspace` as
`member` for a non-root workspace app, and `programmingModel` as `v2` when
the project has an unambiguous v2 entry point. Empty or nonexistent directories
have no detected attributes; template creation defaults to uv for a fresh
project, while runtime preparation defaults to pip when no manager is detected.
Template restore and host startup use the internal typed `GetProjectAttributesAsync`
method. `PythonProjectAttributes.ToEnumerable()` supplies
the template-facing attribute pairs through `IProjectStack`.

`azfunc run --offline` stops before uv sync or pip dependency installation.
`azfunc new app --offline` controls workload resolution, not uv networking.
Full pip template restore is tracked in [#6074](https://github.com/Azure/azure-functions-core-tools/issues/6074).

## Links

- [Azure Functions CLI](https://github.com/Azure/azure-functions-core-tools)
- [Workload spec](https://github.com/Azure/azure-functions-core-tools/blob/docs/proposed/workload-spec.md)
