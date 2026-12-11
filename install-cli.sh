#!/usr/bin/env bash
# Installs or updates the nightly Azure Functions CLI as a .NET global tool (Linux and macOS).
#
# Checks for a .NET SDK that can install the tool, then runs 'dotnet tool install' (or
# 'dotnet tool update') for Azure.Functions.Cli from the nightly feed. The nightly CLI already
# uses the nightly feed for workloads and allows prerelease workloads, so no FUNC_CLI_* variables
# are set. With --add-alias or --python, it sets an alias or Python index variables in the current
# shell only. Nothing is written to your profile or to your user environment.
#
# If FUNC_CLI_WORKLOADS_SOURCE is already set, it overrides the nightly feed, so the script warns
# about it (and leaves it set).
#
# Source it in the terminal you will use for CLI commands, from a raw GitHub URL. A script run
# with 'bash' or 'curl | bash' can't change its parent shell, so it can only print the settings.
#   source <(curl -fsSL https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly-build/install-cli.sh)
#   source <(curl -fsSL https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly-build/install-cli.sh) --add-alias --python
#
# Options:
#   --add-alias   Set a 'func' alias for the current shell so this build runs even when another
#                 func (for example Core Tools v4) is earlier on PATH. By default, no alias is set.
#   --python      Also set UV_DEFAULT_INDEX and PIP_INDEX_URL, for testing the Python stack.
#   -h, --help    Show this help.

# True when this file is sourced, which lets it set variables and an alias in the caller's shell.
if (return 0 2>/dev/null); then func_nightly_sourced=1; else func_nightly_sourced=0; fi

# Runs in a subshell so strict mode and 'exit' can't affect a shell that sourced this file.
func_nightly_install() (
    set -euo pipefail

    PACKAGE_ID="Azure.Functions.Cli"
    FEED="https://pkgs.dev.azure.com/azfunc/public/_packaging/nightly/nuget/v3/index.json"
    # The tool ships self-contained, per-platform packages (tool format 2), which need the .NET 10 SDK or later.
    MIN_SDK_MAJOR=10
    DOTNET_DOWNLOAD="https://dotnet.microsoft.com/download/dotnet"

    fail() {
        echo "Error: $*" >&2
        exit 1
    }

    command -v dotnet >/dev/null 2>&1 \
        || fail "The .NET SDK was not found. Install the .NET ${MIN_SDK_MAJOR} SDK or later from ${DOTNET_DOWNLOAD}, then run this script again."

    # Run dotnet from a neutral folder so a global.json in the current directory can't pin an older SDK.
    work_dir="$(mktemp -d)"
    trap 'rm -rf "$work_dir"' EXIT
    cd "$work_dir"

    sdk_version="$(dotnet --version 2>/dev/null | head -n 1 || true)"
    sdk_major="${sdk_version%%.*}"
    case "$sdk_major" in
        ''|*[!0-9]*) sdk_major=0 ;;
    esac
    if [ "$sdk_major" -lt "$MIN_SDK_MAJOR" ]; then
        fail "The Azure Functions CLI nightly needs the .NET ${MIN_SDK_MAJOR} SDK or later (found: ${sdk_version:-none}). Install it from ${DOTNET_DOWNLOAD}, then run this script again."
    fi
    echo "Using .NET SDK ${sdk_version}."

    package_lower="$(printf '%s' "$PACKAGE_ID" | tr '[:upper:]' '[:lower:]')"

    # 'dotnet tool list --global' prints rows like: azure.functions.cli  5.0.0-rc.1.ci.26610.1  func
    installed_version() {
        dotnet tool list --global 2>/dev/null | tr -d '\r' | awk -v id="$package_lower" 'tolower($1) == id { print $2; exit }'
    }

    before="$(installed_version || true)"
    install_status=0
    if [ -n "$before" ]; then
        dotnet tool update --global "$PACKAGE_ID" --prerelease --source "$FEED" || install_status=$?
    else
        dotnet tool install --global "$PACKAGE_ID" --prerelease --source "$FEED" || install_status=$?
    fi

    after="$(installed_version || true)"
    # dotnet tool update won't move to a lower version, so a newer release (for example from nuget.org) stays installed.
    case "$after" in
        ''|*.ci.*) ;;
        *) fail "A newer release (${after}) is installed. Run 'dotnet tool uninstall -g Azure.Functions.Cli' first to switch to the nightly." ;;
    esac
    if [ "$install_status" -ne 0 ]; then
        if [ -n "$before" ]; then
            fail "dotnet tool update failed."
        fi
        fail "dotnet tool install failed."
    fi

    if [ -n "$before" ] && [ -n "$after" ] && [ "$before" != "$after" ]; then
        echo "Warning: Updated ${PACKAGE_ID} from ${before} to ${after}. Workloads and templates were reset." >&2
    fi
)

func_nightly_main() {
    local add_alias="no" python="no"
    local python_index="https://pkgs.dev.azure.com/azfunc/public/_packaging/upstream-public/pypi/simple/"

    while [ $# -gt 0 ]; do
        case "$1" in
            --add-alias) add_alias="yes" ;;
            --python) python="yes" ;;
            -h|--help)
                cat <<'EOF'
Installs or updates the nightly Azure Functions CLI as a .NET global tool. The nightly CLI uses
the nightly feed for workloads by default, so no FUNC_CLI_* variables are set. Options set an
alias or Python index variables in the current shell (nothing is written to your profile).

Source it so the settings reach your shell:
  source <(curl -fsSL https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly-build/install-cli.sh) [options]

Options:
  --add-alias   Set a 'func' alias for the current shell so this build runs even when another
                func (for example Core Tools v4) is earlier on PATH. By default, no alias is set.
  --python      Also set UV_DEFAULT_INDEX and PIP_INDEX_URL, for testing the Python stack.
  -h, --help    Show this help.
EOF
                return 0
                ;;
            *)
                echo "Error: Unknown option '$1'. Run with --help for usage." >&2
                return 1
                ;;
        esac
        shift
    done

    func_nightly_install || return 1

    local cli_home="${DOTNET_CLI_HOME:-$HOME}"
    local shim_name="func"
    case "$(uname -s)" in
        MINGW*|MSYS*|CYGWIN*)
            # Git Bash and similar shells run the Windows dotnet, whose shim is func.cmd; DOTNET_CLI_HOME may be a Windows path.
            shim_name="func.cmd"
            if command -v cygpath >/dev/null 2>&1; then
                cli_home="$(cygpath -m "$cli_home")"
            fi
            ;;
    esac
    local shim="${cli_home}/.dotnet/tools/${shim_name}"

    local settings=""
    if [ "$python" = "yes" ]; then
        settings="export UV_DEFAULT_INDEX='${python_index}'
export PIP_INDEX_URL='${python_index}'"
    fi
    if [ "$add_alias" = "yes" ]; then
        # Bash re-parses an alias value when it expands, so quote the path as a shell word (spaces, quotes), then
        # escape single quotes for the single-quoted alias line.
        local shim_word shim_quoted
        shim_word="$(printf '%q' "$shim")"
        shim_quoted="$(printf '%s' "$shim_word" | sed "s/'/'\\\\''/g")"
        settings="${settings:+${settings}
}alias func='${shim_quoted}'"
    fi

    if [ -n "$settings" ]; then
        echo
        if [ "$func_nightly_sourced" = "1" ]; then
            eval "$settings"
            echo "Set for this shell session only (nothing was written to your profile):"
            printf '%s\n' "$settings" | sed 's/^/  /'
        else
            echo "This script ran in its own process, so it can't change your current shell. To apply the settings, run these lines in it,"
            echo "or source this script instead of running it:"
            printf '%s\n' "$settings" | sed 's/^/  /'
        fi
    fi

    if [ -n "${FUNC_CLI_WORKLOADS_SOURCE:-}" ]; then
        echo
        echo "Warning: FUNC_CLI_WORKLOADS_SOURCE is set (${FUNC_CLI_WORKLOADS_SOURCE}), so it overrides the nightly feed and func gets older workloads. Remove it with: unset FUNC_CLI_WORKLOADS_SOURCE" >&2
    fi

    if [ "$add_alias" != "yes" ]; then
        echo
        echo "No alias was set. To run this nightly when another func (for example Core Tools v4) is earlier on PATH, run this script again with --add-alias, or run:"
        echo "  ${shim}"
    fi

    if [ -n "$settings" ]; then
        echo
        echo "To use the same settings in another terminal, run this script there too."
    fi
    echo
    echo "This is a nightly build. It uses the nightly feed for workloads by default. Each nightly install has its own workloads and templates, so dotnet tool update resets them."
    echo
    echo "Next steps:"
    echo "  func --version"
    echo "  func setup"
}

func_nightly_main "$@"
func_nightly_status=$?
unset -f func_nightly_main func_nightly_install

if [ "$func_nightly_sourced" = "1" ]; then
    unset func_nightly_sourced
    return "$func_nightly_status"
fi
exit "$func_nightly_status"
