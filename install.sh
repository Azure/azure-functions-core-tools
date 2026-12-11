#!/usr/bin/env bash
# Installs or updates the nightly Azure Functions CLI as a .NET global tool (Linux and macOS).
#
# Checks for a .NET SDK that can install the tool, then runs 'dotnet tool install'
# (or 'dotnet tool update') for Azure.Functions.Cli from the nightly feed. Optionally
# adds a 'func' alias to your shell profile so this build runs even when another func
# (for example Core Tools v4) is earlier on PATH.
#
# Run from a raw GitHub URL:
#   curl -sSL https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly/install.sh | bash
#   curl -sSL https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly/install.sh | bash -s -- --add-alias
#
# Options:
#   --add-alias       Add the 'func' alias to the profile without asking.
#   --no-alias        Don't add the alias and don't ask.
#   --profile PATH    Profile file for the alias. Defaults to ~/.zshrc for zsh, ~/.bash_profile for
#                     bash on macOS, and ~/.bashrc otherwise.
#   -h, --help        Show this help.

set -euo pipefail

PACKAGE_ID="Azure.Functions.Cli"
FEED="https://pkgs.dev.azure.com/azfunc/public/_packaging/nightly/nuget/v3/index.json"
# The tool ships self-contained, per-platform packages (tool format 2), which need the .NET 10 SDK or later.
MIN_SDK_MAJOR=10
DOTNET_DOWNLOAD="https://dotnet.microsoft.com/download/dotnet"
ALIAS_MARKER="# Azure Functions CLI nightly"

alias_choice=""
profile_path=""

usage() {
    sed -n '2,19p' "${BASH_SOURCE[0]:-}" 2>/dev/null | sed 's/^# \{0,1\}//' || true
    echo "Usage: install.sh [--add-alias | --no-alias] [--profile PATH]"
}

fail() {
    echo "Error: $*" >&2
    exit 1
}

while [ $# -gt 0 ]; do
    case "$1" in
        --add-alias) alias_choice="yes" ;;
        --no-alias) alias_choice="no" ;;
        --profile)
            [ $# -ge 2 ] || fail "--profile needs a path."
            profile_path="$2"
            shift
            ;;
        -h|--help) usage; exit 0 ;;
        *) fail "Unknown option '$1'. Run with --help for usage." ;;
    esac
    shift
done

command -v dotnet >/dev/null 2>&1 \
    || fail "The .NET SDK was not found. Install the .NET ${MIN_SDK_MAJOR} SDK or later from ${DOTNET_DOWNLOAD}, then run this script again."

# Resolve a relative --profile path now, before changing folders.
case "$profile_path" in
    ''|/*|[A-Za-z]:[\\/]*) ;;
    *) profile_path="${PWD}/${profile_path}" ;;
esac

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
status=0
if [ -n "$before" ]; then
    dotnet tool update --global "$PACKAGE_ID" --prerelease --source "$FEED" || status=$?
else
    dotnet tool install --global "$PACKAGE_ID" --prerelease --source "$FEED" || status=$?
fi

after="$(installed_version || true)"
# dotnet tool update won't move to a lower version, so a newer release (for example from nuget.org) stays installed.
case "$after" in
    ''|*.ci.*) ;;
    *) fail "A newer release (${after}) is installed. Run 'dotnet tool uninstall -g Azure.Functions.Cli' first to switch to the nightly." ;;
esac
if [ "$status" -ne 0 ]; then
    if [ -n "$before" ]; then
        fail "dotnet tool update failed."
    fi
    fail "dotnet tool install failed."
fi

if [ -n "$before" ] && [ -n "$after" ] && [ "$before" != "$after" ]; then
    echo "Warning: Updated ${PACKAGE_ID} from ${before} to ${after}. Workloads and templates were reset." >&2
fi

cli_home="${DOTNET_CLI_HOME:-$HOME}"
shim_name="func"
on_windows=""
case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*)
        # Git Bash and similar shells run the Windows dotnet, whose shim is func.cmd; DOTNET_CLI_HOME may be a Windows path.
        on_windows="yes"
        shim_name="func.cmd"
        if command -v cygpath >/dev/null 2>&1; then
            cli_home="$(cygpath -m "$cli_home")"
        fi
        ;;
esac
shim="${cli_home}/.dotnet/tools/${shim_name}"

if [ -z "$profile_path" ]; then
    case "$(basename "${SHELL:-bash}")" in
        zsh) profile_path="$HOME/.zshrc" ;;
        *)
            if [ "$(uname -s)" = "Darwin" ]; then
                profile_path="$HOME/.bash_profile"
            else
                profile_path="$HOME/.bashrc"
            fi
            ;;
    esac
fi

# Bash re-parses an alias value when it expands, so quote the path as a shell word (spaces, quotes), then escape
# single quotes for the single-quoted alias line.
shim_word="$(printf '%q' "$shim")"
shim_quoted="$(printf '%s' "$shim_word" | sed "s/'/'\\\\''/g")"
alias_line="alias func='${shim_quoted}'"

# When piped from curl, stdin is the script, so ask on the terminal instead.
if [ -z "$alias_choice" ]; then
    alias_choice="no"
    if [ -r /dev/tty ] && { : < /dev/tty; } 2>/dev/null; then
        echo
        echo "To run this nightly even when another func is earlier on PATH, this line can be added to ${profile_path}:"
        echo "  ${alias_line}"
        printf 'Add it? [y/N] ' > /dev/tty
        read -r answer < /dev/tty || answer=""
        case "$answer" in
            y|Y|yes|YES|Yes) alias_choice="yes" ;;
        esac
    fi
fi

echo
if [ "$alias_choice" = "yes" ]; then
    if [ -f "$profile_path" ] && grep -qxF "$ALIAS_MARKER" "$profile_path"; then
        current="$(awk -v m="$ALIAS_MARKER" 'found { print; exit } $0 == m { found = 1 }' "$profile_path" | tr -d '\r')"
        if [ "$current" = "$alias_line" ]; then
            echo "${profile_path} already has this nightly func alias; left it unchanged."
        else
            # Replace a stale alias (for example from another DOTNET_CLI_HOME) on the line after the marker.
            updated="$(ALIAS_LINE="$alias_line" awk -v m="$ALIAS_MARKER" '
                skip { skip = 0; if ($0 ~ /^alias func=/) next }
                { print }
                $0 == m { print ENVIRON["ALIAS_LINE"]; skip = 1 }' "$profile_path")"
            printf '%s\n' "$updated" > "$profile_path"
            echo "Replaced the nightly func alias in ${profile_path}:"
            echo "  ${ALIAS_MARKER}"
            echo "  ${alias_line}"
            echo "Open a new terminal or run: source ${profile_path}"
        fi
    else
        mkdir -p "$(dirname "$profile_path")"
        printf '\n%s\n%s\n' "$ALIAS_MARKER" "$alias_line" >> "$profile_path"
        echo "Added to ${profile_path}:"
        echo "  ${ALIAS_MARKER}"
        echo "  ${alias_line}"
        echo "Open a new terminal or run: source ${profile_path}"
    fi
else
    echo "No profile was changed. To run this nightly when another func is earlier on PATH, run it as:"
    echo "  ${shim}"
    echo "or add this line to your shell profile (${profile_path}):"
    echo "  ${alias_line}"
fi

if [ -n "$on_windows" ]; then
    if [ -n "${DOTNET_CLI_HOME:-}" ] && command -v cygpath >/dev/null 2>&1; then
        cmd_tools_dir="$(cygpath -w "$cli_home")\\.dotnet\\tools"
    else
        cmd_tools_dir='%USERPROFILE%\.dotnet\tools'
    fi
    echo "cmd.exe doesn't use the alias: run ${cmd_tools_dir}\\func.cmd, or put ${cmd_tools_dir} first on PATH."
fi

echo
echo "This is a nightly build. It uses the nightly feed by default. Each nightly install has its own workloads and templates, so dotnet tool update resets them."
echo
echo "Next steps:"
echo "  func --version"
echo "  func setup"
