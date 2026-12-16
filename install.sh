#!/usr/bin/env bash
# Installs or updates the nightly Azure Functions CLI as a .NET global tool (Linux, macOS, and Git Bash on Windows).
#
# Checks for a .NET SDK that can install the tool, reads the newest nightly version from the nightly feed, then
# installs or updates Azure.Functions.Cli to exactly that version. If that version is already installed, it isn't
# reinstalled, so its workloads and templates are kept. The nightly CLI already uses the nightly feed for workloads
# and allows prerelease workloads, so no FUNC_CLI_* variables are set.
#
# The script runs in bash and never reads or writes your shell startup files. With --add-alias, it prints the line
# that creates 'func5' for the current terminal only, pointing at the installed nightly CLI. 'func' is not changed,
# so Core Tools v4 keeps working. With --python, it also prints export lines that set UV_DEFAULT_INDEX and PIP_INDEX_URL
# to https://packagefeedproxy.microsoft.io/pypi/simple/, except for a variable you already exported (a value left over
# from the old upstream-public feed is replaced).
# Those lines are the only output on stdout; everything else goes to stderr. Run the script inside eval so your
# terminal (bash or zsh) applies them:
#   eval "$(curl -fsSL https://aka.ms/func-cli/nightly/install.sh | bash -s -- --add-alias)"
#   eval "$(curl -fsSL https://aka.ms/func-cli/nightly/install.sh | bash -s -- --add-alias --python)"
#
# The first time the .NET SDK runs, it may add its tools folder to your user PATH; this script doesn't.
# If FUNC_CLI_WORKLOADS_SOURCE is already set, it overrides the nightly feed, so the script warns about it (and
# leaves it set).
#
# Options:
#   --add-alias   Print the line that creates 'func5' for the current terminal only.
#   --python      Also print export lines for UV_DEFAULT_INDEX and PIP_INDEX_URL (the Microsoft package feed proxy), for
#                 testing the Python stack. A variable you already exported is kept, except one set to the old
#                 upstream-public feed, which an earlier run of this script left behind; it is replaced.
#   -h, --help    Show this help.

# Runs in a subshell so strict mode and 'exit' can't affect a shell that sources this file by mistake.
func_nightly_main() (
    set -euo pipefail

    PACKAGE_ID="Azure.Functions.Cli"
    FEED="https://pkgs.dev.azure.com/azfunc/public/_packaging/nightly/nuget/v3/index.json"
    # The tool ships self-contained, per-platform packages (tool format 2), which need the .NET 10 SDK or later.
    MIN_SDK_MAJOR=10
    DOTNET_DOWNLOAD="https://dotnet.microsoft.com/download/dotnet"
    PYTHON_INDEX="https://packagefeedproxy.microsoft.io/pypi/simple/"
    # Earlier versions of this script set this feed; a value equal to it is a leftover, not the user's choice.
    OLD_PYTHON_INDEX="https://pkgs.dev.azure.com/azfunc/public/_packaging/upstream-public/pypi/simple/"

    # stdout carries only the lines for eval; everything else goes to stderr.
    say() {
        printf '%s\n' "$*" >&2
    }

    fail() {
        say "Error: $*"
        exit 1
    }

    add_alias="no"
    python="no"
    while [ $# -gt 0 ]; do
        case "$1" in
            --add-alias) add_alias="yes" ;;
            --python) python="yes" ;;
            -h|--help)
                cat >&2 <<'EOF'
Installs or updates the newest nightly Azure Functions CLI as a .NET global tool. If that version is already
installed, it isn't reinstalled, so its workloads and templates are kept. No FUNC_CLI_* variables are set, and your
shell startup files are never read or written.

Run it inside eval so your terminal (bash or zsh) applies the printed lines:
  eval "$(curl -fsSL https://aka.ms/func-cli/nightly/install.sh | bash -s -- --add-alias)"

Options:
  --add-alias   Print the line that creates 'func5' for the current terminal only, pointing at the installed
                nightly CLI. 'func' is not changed.
  --python      Also print export lines for UV_DEFAULT_INDEX and PIP_INDEX_URL (the Microsoft package feed proxy), for
                testing the Python stack. A variable you already exported is kept, except one set to the old
                upstream-public feed, which an earlier run of this script left behind; it is replaced.
  -h, --help    Show this help.

The first time the .NET SDK runs, it may add its tools folder to your user PATH; this script doesn't.
EOF
                exit 0
                ;;
            *) fail "Unknown option '$1'. Run with --help for usage." ;;
        esac
        shift
    done

    command -v dotnet >/dev/null 2>&1 \
        || fail "The .NET SDK was not found. Install the .NET ${MIN_SDK_MAJOR} SDK or later from ${DOTNET_DOWNLOAD}, then run this script again."
    command -v curl >/dev/null 2>&1 || fail "curl was not found. Install curl, then run this script again."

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
    say "Using .NET SDK ${sdk_version}."

    package_lower="$(printf '%s' "$PACKAGE_ID" | tr '[:upper:]' '[:lower:]')"

    # Read the feed without a cache, so a build published minutes ago is found.
    index_json="$(curl -fsSL -H 'Cache-Control: no-cache' "$FEED")" || fail "Couldn't read the nightly feed ${FEED}."
    base="$(printf '%s' "$index_json" | tr -d '\r\n' | tr '{}' '\n\n' | grep '"PackageBaseAddress/3.0.0"' \
        | sed -n 's/.*"@id"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' | head -n 1 || true)"
    [ -n "$base" ] || fail "Couldn't find the package address in ${FEED}."
    versions_json="$(curl -fsSL -H 'Cache-Control: no-cache' "${base}${package_lower}/index.json")" \
        || fail "Couldn't read the ${PACKAGE_ID} versions from ${FEED}."
    # Sort by each dot or dash separated part, numbers padded, so rc.2.ci.26612.0 sorts above rc.1.ci.26611.0.
    version="$(printf '%s' "$versions_json" | grep -o '"[^"]*\.ci\.[^"]*"' | tr -d '"' \
        | awk '{ n = split($0, p, /[.-]/); k = ""; for (i = 1; i <= n; i++) k = k (p[i] ~ /^[0-9]+$/ ? sprintf("%012d", p[i]) : p[i]) "."; print k "\t" $0 }' \
        | sort | tail -n 1 | cut -f 2 || true)"
    [ -n "$version" ] || fail "No nightly build of ${PACKAGE_ID} was found in ${FEED}."

    # 'dotnet tool list --global' prints rows like: azure.functions.cli  5.0.0-rc.1.ci.26610.1  func
    installed_version() {
        dotnet tool list --global 2>/dev/null | tr -d '\r' | awk -v id="$package_lower" 'tolower($1) == id { print $2; exit }'
    }

    before="$(installed_version || true)"
    install_status=0
    if [ "$before" = "$version" ]; then
        # Reinstalling would reset the workloads and templates that live inside this install.
        say "${PACKAGE_ID} ${version}, the newest nightly, is already installed. It wasn't reinstalled, so its workloads and templates are kept."
    elif [ -n "$before" ]; then
        # --add-source keeps the user's feeds, so the .NET SDK can still restore packs it needs from nuget.org.
        dotnet tool update --global "$PACKAGE_ID" --version "$version" --add-source "$FEED" --ignore-failed-sources >&2 || install_status=$?
    else
        dotnet tool install --global "$PACKAGE_ID" --version "$version" --add-source "$FEED" --ignore-failed-sources >&2 || install_status=$?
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
        say "Warning: Updated ${PACKAGE_ID} from ${before} to ${after}. Workloads and templates were reset."
    fi

    cli_home="${DOTNET_CLI_HOME:-$HOME}"
    case "$(uname -s)" in
        MINGW*|MSYS*|CYGWIN*)
            # Git Bash and similar shells run the Windows dotnet; DOTNET_CLI_HOME may be a Windows path.
            if command -v cygpath >/dev/null 2>&1; then
                cli_home="$(cygpath -m "$cli_home")"
            fi
            # Point at func.exe in the tool store, not the func.cmd shim, so Ctrl+C doesn't ask "Terminate batch job (Y/N)?".
            alias_target="$(find "${cli_home}/.dotnet/tools/.store/${package_lower}/${after}" -type f -name func.exe 2>/dev/null | head -n 1 || true)"
            if [ -z "$alias_target" ]; then
                alias_target="${cli_home}/.dotnet/tools/func.cmd"
            fi
            ;;
        *)
            alias_target="${cli_home}/.dotnet/tools/func"
            ;;
    esac

    # Bash and zsh re-parse an alias value when it expands, so quote the path as a shell word (spaces, quotes), then
    # escape single quotes for the single-quoted alias line.
    target_word="$(printf '%q' "$alias_target")"
    alias_line="alias func5='$(printf '%s' "$target_word" | sed "s/'/'\\\\''/g")'"

    eval_lines=""
    python_line=""
    if [ "$python" = "yes" ]; then
        # Values the user already exported win; the script fills in the empty ones and replaces the old feed.
        set_names=""
        kept_names=""
        replaced_names=""
        for name in UV_DEFAULT_INDEX PIP_INDEX_URL; do
            current="$(printenv "$name" || true)"
            if [ -n "$current" ] && [ "${current%/}" != "${OLD_PYTHON_INDEX%/}" ]; then
                kept_names="${kept_names:+${kept_names} and }${name}"
            else
                if [ -n "$current" ]; then
                    replaced_names="${replaced_names:+${replaced_names} and }${name}"
                fi
                set_names="${set_names:+${set_names} and }${name}"
                eval_lines="${eval_lines:+${eval_lines}
}export ${name}='${PYTHON_INDEX}'"
            fi
        done
        if [ -n "$set_names" ]; then
            python_line="Python package index: set ${set_names} to ${PYTHON_INDEX}${replaced_names:+; replaced the old feed in ${replaced_names}}${kept_names:+; kept your ${kept_names}}"
        else
            python_line="Python package index: kept your UV_DEFAULT_INDEX and PIP_INDEX_URL; the script set none."
        fi
    fi
    if [ "$add_alias" = "yes" ]; then
        eval_lines="${eval_lines:+${eval_lines}
}${alias_line}"
    fi

    if [ -n "$eval_lines" ]; then
        printf '%s\n' "$eval_lines"
        say ""
        say "For this terminal only (nothing was written to your startup files):"
        printf '%s\n' "$eval_lines" | sed 's/^/  /' >&2
        say "If you didn't run this script inside eval \"\$(...)\", run those lines yourself to apply them."
    fi
    if [ -n "$python_line" ]; then
        say "$python_line"
    fi

    if [ -n "${FUNC_CLI_WORKLOADS_SOURCE:-}" ]; then
        say ""
        say "Warning: FUNC_CLI_WORKLOADS_SOURCE is set (${FUNC_CLI_WORKLOADS_SOURCE}), so it overrides the nightly feed and func gets older workloads. Remove it with: unset FUNC_CLI_WORKLOADS_SOURCE"
    fi

    if [ "$add_alias" != "yes" ]; then
        say ""
        say "No alias was set, and 'func' was not changed. To run this nightly, run this script again with --add-alias inside eval (it creates 'func5'), or run:"
        say "  ${target_word}"
    fi

    say ""
    say "This is a nightly build. It uses the nightly feed for workloads by default. Each nightly install has its own workloads and templates, so dotnet tool update resets them."
    say ""
    say "Next steps:"
    if [ "$add_alias" = "yes" ]; then
        say "  func5 --version"
        say "  func5 setup"
    else
        say "  ${target_word} --version"
        say "  ${target_word} setup"
    fi

    say ""
    say "To set func5 in another terminal without reinstalling, run:"
    say "  ${alias_line}"
    if [ "$python" = "yes" ]; then
        say "For the Python settings there too, run this script again with --python inside eval. If no newer nightly is out, it doesn't reinstall."
    fi
)

func_nightly_main "$@"