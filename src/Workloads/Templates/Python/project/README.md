# Python Functions project

This project uses the Python v2 programming model. Files named `function_*.py`
in the `functions` directory are imported at startup, and their `bp` blueprints
are registered with the app. Add functions directly to `function_app.py` or
add blueprint modules to that directory.

To use an item template in an existing project without this discovery setup,
import its `bp` from the generated module and call `app.register_functions(bp)`
in `function_app.py`. Register each blueprint separately.

See the [Python developer reference](https://learn.microsoft.com/en-us/azure/azure-functions/functions-reference-python?pivots=python-mode-decorators)
for more information.

When creating a project, `azfunc new app --stack python` gives an explicit
`--package-manager pip` or `--package-manager uv` choice precedence.
Existing uv- or pip-managed projects retain their detected package manager.
For a fresh project with no explicit choice, the default is uv.
Existing lock files can still affect restoration and later package-manager
detection.

For pip, create a Python virtual environment, install `requirements.txt`, and run
`azfunc run`. With `requirements.txt` present, `azfunc run --offline` requires a
working virtual environment, such as a project-local `.venv` or an activated
environment. It skips dependency synchronization and does not check whether
installed packages match `requirements.txt`. Run `azfunc run` without `--offline`
to prepare or update the environment. `--python-version` is only supported with
uv; omit it when using pip and activate an environment with the Python version
you want.

For uv, the template generates `pyproject.toml` and `.python-version` and runs `uv sync`.
The default pin is Python 3.15, supported by the worker on all platforms.
Install [uv](https://docs.astral.sh/uv/getting-started/installation/) first.
Run `azfunc run` or `uv run azfunc run` to sync the uv environment and start the app.
Non-root uv workspace members are not supported; use an independent project or
exclude the app from workspace membership. `azfunc new app` also rejects a non-root
workspace member before running `uv sync`; if restore fails, the scaffolded
files remain in place. `azfunc run --offline` stops before dependency
synchronization; `uv run` may access the network before azfunc starts.

Timer triggers require `AzureWebJobsStorage`; the local setting uses
Azurite by default. Keep `local.settings.json` out of source control.
