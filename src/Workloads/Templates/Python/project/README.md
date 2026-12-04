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

By default, the project uses pip: create a Python virtual environment, install
`requirements.txt`, and run `func run`.

To create a uv project instead, use `func init --stack python --package-manager uv`.
This generates `pyproject.toml` and `.python-version` and runs `uv sync`.
The default pin is Python 3.13; on Windows ARM64, add `--python-version 3.15`.
Install [uv](https://docs.astral.sh/uv/getting-started/installation/) first.
Run `func run` or `uv run func run` to sync the uv environment and start the app.
Non-root uv workspace members are not supported; use an independent project or
exclude the app from workspace membership. `func run --offline` stops before
dependency synchronization; `uv run` may access the network before func starts.

Timer triggers require `AzureWebJobsStorage`; the local setting uses
Azurite by default. Keep `local.settings.json` out of source control.
