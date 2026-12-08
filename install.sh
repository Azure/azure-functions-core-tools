#!/usr/bin/env bash

# install.sh - Download and install the Azure Functions CLI for the current platform from GitHub Releases
# Usage: ./install.sh [OPTIONS]
#        curl -sSL https://aka.ms/func-cli/install.sh | bash
#        curl -sSL https://aka.ms/func-cli/install.sh | bash -s -- [OPTIONS]

set -euo pipefail

# --- Constants ---

readonly USER_AGENT="func-cli-install.sh/1.0"
readonly ARCHIVE_DOWNLOAD_TIMEOUT_SEC=600
readonly HEAD_REQUEST_TIMEOUT_SEC=60
readonly DEFAULT_INSTALL_DIR="$HOME/.azure-functions"
readonly GITHUB_REPOSITORY="Azure/azure-functions-core-tools"
readonly RELEASE_DOWNLOAD_BASE_URL="https://github.com/${GITHUB_REPOSITORY}/releases/download"
# Newest releases first. One page covers current 5.x releases interleaved with 4.x ones.
readonly RELEASES_API_URL="https://api.github.com/repos/${GITHUB_REPOSITORY}/releases?per_page=100"
readonly INSTALLATION_METADATA_FILE="func.installation.json"
readonly INSTALLATION_METADATA_JSON='{"schemaVersion":1,"updatePolicy":"in-place"}'
readonly RED='\033[0;31m'
readonly GREEN='\033[0;32m'
readonly YELLOW='\033[1;33m'
readonly RESET='\033[0m'

# --- Variables (defaults applied after arg parsing) ---

INSTALL_DIR="${INSTALL_DIR:-}"
VERSION="${VERSION:-}"
PRERELEASE="${PRERELEASE:-false}"
FORCE="${FORCE:-false}"
SKIP_PATH=false
KEEP_ARCHIVE=false
DRY_RUN=false
VERBOSE=false
SHOW_HELP=false

# --- Logging ---

say_info() {
    echo -e "$1" >&2
}

say_success() {
    echo -e "${GREEN}$1${RESET}" >&2
}

say_warn() {
    echo -e "${YELLOW}Warning: $1${RESET}" >&2
}

say_error() {
    echo -e "${RED}Error: $1${RESET}" >&2
}

say_verbose() {
    if [[ "$VERBOSE" == true ]]; then
        echo -e "${YELLOW}$1${RESET}" >&2
    fi
}

write_installation_metadata() {
    local metadata_path="${INSTALL_DIR}/${INSTALLATION_METADATA_FILE}"
    local temp_path

    if [[ -L "$metadata_path" ]]; then
        say_error "Cannot write installation metadata because ${metadata_path} is a symbolic link."
        return 1
    fi
    if [[ -d "$metadata_path" ]]; then
        say_error "Cannot write installation metadata because ${metadata_path} is a directory."
        return 1
    fi

    temp_path=$(mktemp "${INSTALL_DIR}/.${INSTALLATION_METADATA_FILE}.tmp.XXXXXX")
    if ! printf '%s\n' "$INSTALLATION_METADATA_JSON" > "$temp_path" || ! chmod 0644 "$temp_path"; then
        rm -f "$temp_path"
        return 1
    fi

    if ! mv -f "$temp_path" "$metadata_path"; then
        rm -f "$temp_path"
        return 1
    fi
}

# --- Help ---

show_help() {
    cat << 'EOF'
Azure Functions CLI installer

DESCRIPTION:
    Downloads and installs the func CLI for the current platform from GitHub Releases.
    Automatically updates your shell profile so func is on PATH in new terminals.

USAGE:
    ./install.sh [OPTIONS]

OPTIONS:
    -i, --install-path PATH     Directory to install the CLI (default: $HOME/.azure-functions)
        --version VERSION       Specific version to install (default: latest 5.x stable)
        --prerelease            Include pre-release versions when resolving latest
    -f, --force                 Overwrite an existing installation
        --skip-path             Do not update PATH or shell profile
    -k, --keep-archive          Keep the downloaded archive and temp directory after install
        --dry-run               Show what would happen without making changes
    -v, --verbose               Enable verbose output
    -h, --help                  Show this help message

ENVIRONMENT VARIABLES (back-compat, flags take precedence):
    INSTALL_DIR, VERSION, PRERELEASE=true, FORCE=true

GITHUB ACTIONS:
    When GITHUB_ACTIONS=true, the install dir is also appended to $GITHUB_PATH so
    func is available in subsequent workflow steps.

EXAMPLES:
    ./install.sh
    ./install.sh --install-path ~/bin/func
    ./install.sh --version 5.0.0 --force
    ./install.sh --prerelease

    # Piped execution:
    curl -sSL https://aka.ms/func-cli/install.sh | bash
    curl -sSL https://aka.ms/func-cli/install.sh | bash -s -- --prerelease
    curl -sSL https://aka.ms/func-cli/install.sh | bash -s -- --install-path ~/bin/func
EOF
}

# --- Argument parsing ---

parse_args() {
    while [[ $# -gt 0 ]]; do
        case "$1" in
            -i|--install-path)
                [[ $# -lt 2 || -z "$2" ]] && { say_error "Option '$1' requires a value"; exit 1; }
                INSTALL_DIR="$2"; shift 2 ;;
            --version)
                [[ $# -lt 2 || -z "$2" ]] && { say_error "Option '$1' requires a value"; exit 1; }
                VERSION="$2"; shift 2 ;;
            --prerelease) PRERELEASE=true; shift ;;
            -f|--force)   FORCE=true; shift ;;
            --skip-path)  SKIP_PATH=true; shift ;;
            -k|--keep-archive) KEEP_ARCHIVE=true; shift ;;
            --dry-run)    DRY_RUN=true; shift ;;
            -v|--verbose) VERBOSE=true; shift ;;
            -h|--help)    SHOW_HELP=true; shift ;;
            *)
                say_error "Unknown option: $1"
                say_info "Use --help for usage information."
                exit 1
                ;;
        esac
    done
}

parse_args "$@"

if [[ "$SHOW_HELP" == true ]]; then
    show_help
    exit 0
fi

INSTALL_DIR="${INSTALL_DIR:-$DEFAULT_INSTALL_DIR}"

# --- Platform detection ---

detect_os() {
    local os_name
    os_name="$(uname -s)"

    case "$os_name" in
        Linux*)
            if command -v ldd >/dev/null 2>&1 && ldd --version 2>&1 | grep -q musl; then
                printf "linux-musl"
            else
                printf "linux"
            fi
            ;;
        Darwin*) printf "osx" ;;
        CYGWIN*|MINGW*|MSYS*|Windows_NT)
            say_error "install.sh does not support Windows. Run the PowerShell installer instead: irm https://aka.ms/func-cli/install.ps1 | iex"
            return 1
            ;;
        *)
            say_error "Unsupported OS: $os_name"
            return 1
            ;;
    esac
}

detect_arch() {
    case "$(uname -m)" in
        x86_64|amd64)  printf "x64" ;;
        arm64|aarch64) printf "arm64" ;;
        *) return 1 ;;
    esac
}

OS=$(detect_os)
ARCH=$(detect_arch) || { say_error "Unsupported architecture: $(uname -m)"; exit 1; }

if [[ "$OS" == "linux-musl" ]]; then
    say_warn "Detected musl libc (Alpine and similar). The published Linux assets target glibc; install may fail."
    OS="linux"
fi

RID="${OS}-${ARCH}"
say_verbose "Resolved platform RID: ${RID}"

# --- HTTP helpers ---

# Hardened curl: TLS-pinned, retries, timeouts, capped redirects.
secure_curl() {
    local url="$1"
    local output_file="$2"
    local timeout="${3:-$ARCHIVE_DOWNLOAD_TIMEOUT_SEC}"
    local method="${4:-GET}"

    local args=(
        --show-error
        --location
        --tlsv1.2
        --max-time "$timeout"
        --user-agent "$USER_AGENT"
        --max-redirs 10
        --retry 5
        --retry-delay 1
        --retry-max-time 60
        --request "$method"
    )

    if [[ "$method" == "HEAD" ]]; then
        # No --fail: the caller inspects the status code (e.g. 404) to report a
        # clear "version not available" message rather than a raw curl error.
        args+=(--silent --head)
    else
        args+=(--fail)
        if [[ "$VERBOSE" == true ]]; then
            args+=(--progress-bar)
        else
            args+=(--silent)
        fi
    fi

    if [[ "$method" == "GET" ]]; then
        args+=(--output "$output_file")
    fi

    say_verbose "curl ${args[*]} $url"
    curl "${args[@]}" "$url"
}

# HEAD-probe the asset before downloading: fail clearly when the requested
# version/RID is not published (404), and guard against HTML error pages.
validate_content_type() {
    local url="$1"
    local headers

    say_verbose "Validating asset availability for $url"

    if ! headers=$(secure_curl "$url" /dev/null "$HEAD_REQUEST_TIMEOUT_SEC" "HEAD" 2>&1); then
        say_verbose "HEAD request failed; proceeding with download anyway."
        return 0
    fi

    # Take the status code from the final response (after any 3xx redirects).
    local status
    status=$(printf "%s\n" "$headers" | awk 'toupper($1) ~ /^HTTP/ { code = $2 } END { gsub(/\r/, "", code); print code }')

    if [[ "$status" == "404" ]]; then
        say_error "Azure Functions CLI ${VERSION} (${RID}) is not available for download from ${url}."
        say_error "Verify the version number, or omit --version to install the latest 5.x release."
        return 1
    fi

    # Asset URLs may return one or more 3xx redirects followed by a final 2xx.
    # Look only at the final response block.
    local final_headers
    final_headers=$(printf "%s\n" "$headers" | awk '
        /^HTTP(\/| )[0-9]/ { block = $0 "\n"; next }
        { block = block $0 "\n" }
        END { printf "%s", block }')

    if echo "$final_headers" | grep -qi "content-type:.*text/html"; then
        say_error "Server returned HTML instead of an archive. URL: $url"
        return 1
    fi
    return 0
}

# --- Resolve version ---

# Prints the tags of non-draft GitHub releases (stable-only unless $1 is "true")
# from releases API JSON on stdin, without requiring jq. Keys inside escaped
# strings (e.g. release notes) cannot match because their quotes are escaped.
list_release_tags() {
    local include_prerelease="$1"
    { grep -oE '"(tag_name|draft|prerelease)"[[:space:]]*:[[:space:]]*("[^"]*"|true|false)' || true; } \
        | awk -v include_prerelease="$include_prerelease" '
            {
                key = $0; sub(/^"/, "", key); sub(/".*/, "", key)
                value = $0; sub(/^[^:]*:/, "", value); gsub(/[ \t"]/, "", value)
                fields[key] = value; seen[key] = 1
                if (("tag_name" in seen) && ("draft" in seen) && ("prerelease" in seen)) {
                    if (fields["draft"] == "false" && (include_prerelease == "true" || fields["prerelease"] == "false")) {
                        print fields["tag_name"]
                    }
                    split("", seen)
                }
            }'
}

# Returns 0 (true) if the first SemVer is strictly greater than the second by
# precedence (SemVer 2.0 §11), 1 otherwise.
semver_gt() {
    local a="${1#[vV]}" b="${2#[vV]}"
    a="${a%%+*}"; b="${b%%+*}"

    local a_core="${a%%-*}" b_core="${b%%-*}"
    local a_pre="" b_pre=""
    [[ "$a" == *-* ]] && a_pre="${a#*-}"
    [[ "$b" == *-* ]] && b_pre="${b#*-}"

    local IFS=.
    local -a an=($a_core) bn=($b_core)
    local i
    for i in 0 1 2; do
        local av="${an[i]:-0}" bv="${bn[i]:-0}"
        ((10#$av > 10#$bv)) && return 0
        ((10#$av < 10#$bv)) && return 1
    done

    # Cores are equal: a build without a prerelease outranks one with it.
    [[ -z "$a_pre" && -z "$b_pre" ]] && return 1
    [[ -z "$a_pre" ]] && return 0
    [[ -z "$b_pre" ]] && return 1

    local -a ai=($a_pre) bi=($b_pre)
    local n=${#ai[@]}
    (( ${#bi[@]} > n )) && n=${#bi[@]}
    for ((i = 0; i < n; i++)); do
        (( i >= ${#ai[@]} )) && return 1
        (( i >= ${#bi[@]} )) && return 0
        local x="${ai[i]}" y="${bi[i]}"
        if [[ "$x" =~ ^[0-9]+$ && "$y" =~ ^[0-9]+$ ]]; then
            ((10#$x > 10#$y)) && return 0
            ((10#$x < 10#$y)) && return 1
        elif [[ "$x" =~ ^[0-9]+$ ]]; then
            return 1
        elif [[ "$y" =~ ^[0-9]+$ ]]; then
            return 0
        else
            [[ "$x" > "$y" ]] && return 0
            [[ "$x" < "$y" ]] && return 1
        fi
    done
    return 1
}

resolve_version() {
    if [[ -n "$VERSION" ]]; then
        # Normalize to a bare SemVer; the release tag adds the leading 'v'.
        VERSION="${VERSION#v}"
        VERSION="${VERSION#V}"
        if [[ "$VERSION" != 5.* ]]; then
            say_error "Only Azure Functions CLI 5.x versions are supported by this installer. Requested: ${VERSION}"
            exit 1
        fi
        return 0
    fi

    if [[ "$PRERELEASE" == true ]]; then
        say_info "Resolving latest 5.x pre-release..."
    else
        say_info "Resolving latest stable 5.x release..."
    fi

    local releases_json
    releases_json=$(secure_curl "$RELEASES_API_URL" - "$HEAD_REQUEST_TIMEOUT_SEC") || {
        say_error "Could not query GitHub releases at ${RELEASES_API_URL}. GitHub may be rate limiting requests; try again later or pass --version to install a specific version."
        exit 1
    }

    # GitHub's own "latest" release can be a 4.x release, so filter 5.x tags explicitly.
    # Releases flagged as pre-release on GitHub are excluded from stable resolution.
    local tag_pattern='^v(5\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?)$'
    local tag candidate latest=""
    while IFS= read -r tag; do
        [[ "$tag" =~ $tag_pattern ]] || continue
        candidate="${BASH_REMATCH[1]}"
        [[ "$PRERELEASE" != true && "$candidate" == *-* ]] && continue
        if [[ -z "$latest" ]] || semver_gt "$candidate" "$latest"; then
            latest="$candidate"
        fi
    done < <(printf '%s' "$releases_json" | list_release_tags "$PRERELEASE")

    VERSION="$latest"
    if [[ -z "$VERSION" ]]; then
        if [[ "$PRERELEASE" == true ]]; then
            say_error "Could not resolve a 5.x version from GitHub releases."
        else
            say_error "Could not resolve a 5.x version from GitHub releases. Pass --prerelease to include pre-release versions."
        fi
        exit 1
    fi
}

resolve_version

ASSET_NAME="func-${RID}.tar.gz"
DOWNLOAD_URL="${RELEASE_DOWNLOAD_BASE_URL}/v${VERSION}/${ASSET_NAME}"

say_info "Installing func CLI ${VERSION} (${RID})..."

# --- Check existing install ---

if [[ -f "${INSTALL_DIR}/func" && "$FORCE" != true ]]; then
    say_error "func CLI is already installed at ${INSTALL_DIR}."
    say_error "To overwrite, re-run with --force."
    exit 0
fi

# --- Download and extract ---

TEMP_DIR=$(mktemp -d "${TMPDIR:-/tmp}/func-cli-install.XXXXXXXXXX")
REMOVE_TEMP_DIR_ON_EXIT=true
if [[ "$KEEP_ARCHIVE" == true ]]; then
    REMOVE_TEMP_DIR_ON_EXIT=false
    say_info "Keeping temp dir: $TEMP_DIR"
fi
cleanup_temp_dir() {
    if [[ "$REMOVE_TEMP_DIR_ON_EXIT" == true ]]; then
        rm -rf "$TEMP_DIR"
    fi
}
trap cleanup_temp_dir EXIT

if [[ "$DRY_RUN" == true ]]; then
    say_info "[DRY RUN] Would download ${DOWNLOAD_URL} to ${TEMP_DIR}/${ASSET_NAME}"
    say_info "[DRY RUN] Would extract to ${INSTALL_DIR}"
else
    validate_content_type "$DOWNLOAD_URL" || exit 1
    say_info "Downloading ${ASSET_NAME}..."
    secure_curl "$DOWNLOAD_URL" "${TEMP_DIR}/${ASSET_NAME}"
    PAYLOAD_DIR="${TEMP_DIR}/payload"
    mkdir -p "$PAYLOAD_DIR"
    tar --no-same-owner -xzf "${TEMP_DIR}/${ASSET_NAME}" -C "$PAYLOAD_DIR"

    if [[ -L "${PAYLOAD_DIR}/func" || ! -f "${PAYLOAD_DIR}/func" || ! -x "${PAYLOAD_DIR}/func" ]]; then
        say_error "The downloaded archive does not contain an executable func CLI."
        exit 1
    fi
    if [[ -e "${PAYLOAD_DIR}/${INSTALLATION_METADATA_FILE}" || -L "${PAYLOAD_DIR}/${INSTALLATION_METADATA_FILE}" ]]; then
        say_error "The downloaded archive must not contain installation metadata."
        exit 1
    fi

    mkdir -p "$INSTALL_DIR"
    PUBLICATION_BACKUP_DIR="${TEMP_DIR}/publication-backup"
    mkdir "$PUBLICATION_BACKUP_DIR"
    PUBLICATION_NAMES=("func5")
    while IFS= read -r -d '' payload_entry; do
        payload_name="${payload_entry#"${PAYLOAD_DIR}/"}"
        if [[ "$payload_name" != "func5" ]]; then
            PUBLICATION_NAMES+=("$payload_name")
        fi
    done < <(find "$PAYLOAD_DIR" -mindepth 1 -maxdepth 1 -print0)

    while IFS= read -r -d '' payload_entry; do
        payload_name="${payload_entry#"${PAYLOAD_DIR}/"}"
        destination_path="${INSTALL_DIR}/${payload_name}"
        if [[ -L "$destination_path" ]]; then
            say_error "Cannot install because ${destination_path} is a symbolic link."
            exit 1
        fi
    done < <(find "$PAYLOAD_DIR" -mindepth 1 -print0)

    BACKED_UP_NAMES=()
    for publication_name in "${PUBLICATION_NAMES[@]}"; do
        destination_path="${INSTALL_DIR}/${publication_name}"
        if [[ -L "$destination_path" ]]; then
            say_error "Cannot install because ${destination_path} is a symbolic link."
            exit 1
        fi
        if [[ -e "$destination_path" || -L "$destination_path" ]]; then
            cp -pR "$destination_path" "$PUBLICATION_BACKUP_DIR/"
            BACKED_UP_NAMES+=("$publication_name")
        fi
    done

    publish_installation() {
        local publication_name
        for publication_name in "${PUBLICATION_NAMES[@]}"; do
            rm -rf -- "${INSTALL_DIR:?}/${publication_name}" || return 1
        done

        cp -pR "${PAYLOAD_DIR}/." "$INSTALL_DIR/" || return 1

        if [[ "$OS" == "osx" ]]; then
            xattr -d com.apple.quarantine "${INSTALL_DIR}/func" 2>/dev/null || true
        fi

        # Drop a func5 wrapper so v5 can be invoked side-by-side with a v4 `func` on PATH.
        if ! cat > "${INSTALL_DIR}/func5" <<'EOF'
#!/usr/bin/env bash
exec "$(dirname "$0")/func" "$@"
EOF
        then
            return 1
        fi
        chmod 0755 "${INSTALL_DIR}/func5" || return 1
        write_installation_metadata || return 1
    }

    rollback_installation() {
        local publication_name
        local rollback_failed=false
        for publication_name in "${PUBLICATION_NAMES[@]}"; do
            if ! rm -rf -- "${INSTALL_DIR:?}/${publication_name}"; then
                rollback_failed=true
            fi
        done
        for publication_name in ${BACKED_UP_NAMES[@]+"${BACKED_UP_NAMES[@]}"}; do
            if ! cp -pR "${PUBLICATION_BACKUP_DIR}/${publication_name}" "$INSTALL_DIR/"; then
                rollback_failed=true
            fi
        done
        [[ "$rollback_failed" == false ]]
    }

    if ! publish_installation; then
        if ! rollback_installation; then
            REMOVE_TEMP_DIR_ON_EXIT=false
            say_error "Installation failed and the previous installation could not be fully restored. Recovery files are available at ${PUBLICATION_BACKUP_DIR}."
            exit 1
        fi
        say_error "Installation failed; the previous installation was restored."
        exit 1
    fi
fi

# --- PATH / shell profile ---

# Resolve a shell config file. Walk a list per shell and pick the first that exists;
# if none exist, fall back to the canonical default for that shell.
detect_shell_config() {
    local shell_name="${1:-bash}"
    local xdg_config_home="${XDG_CONFIG_HOME:-$HOME/.config}"
    local candidates default_file

    case "$shell_name" in
        zsh)
            candidates=("$HOME/.zshrc" "$HOME/.zshenv" "$xdg_config_home/zsh/.zshrc")
            default_file="$HOME/.zshrc"
            ;;
        fish)
            candidates=("$xdg_config_home/fish/config.fish")
            default_file="$xdg_config_home/fish/config.fish"
            ;;
        sh|dash|ash)
            candidates=("$HOME/.profile")
            default_file="$HOME/.profile"
            ;;
        bash|*)
            candidates=("$HOME/.bashrc" "$HOME/.bash_profile" "$HOME/.profile")
            default_file="$HOME/.bashrc"
            ;;
    esac

    for f in "${candidates[@]}"; do
        if [[ -f "$f" ]]; then
            printf "%s" "$f"
            return 0
        fi
    done
    printf "%s" "$default_file"
}

build_path_export() {
    local shell_name="$1"
    local dir="$2"
    local prepend="$3"
    case "$shell_name" in
        fish)
            if [[ "$prepend" == true ]]; then
                printf "set -gx PATH %s \$PATH" "$dir"
            else
                printf "set -gx PATH \$PATH %s" "$dir"
            fi
            ;;
        *)
            if [[ "$prepend" == true ]]; then
                printf "export PATH=\"%s:\$PATH\"" "$dir"
            else
                printf "export PATH=\"\$PATH:%s\"" "$dir"
            fi
            ;;
    esac
}

# Detect a pre-existing 'func' outside our install dir (e.g. Core Tools v4).
# If present: APPEND so v4 keeps winning and only 'func5' resolves to v5.
# Otherwise: PREPEND so new users get 'func' = v5 by default.
EXISTING_FUNC=""
if command -v func >/dev/null 2>&1; then
    RESOLVED=$(command -v func)
    case "$RESOLVED" in
        "${INSTALL_DIR}/"*) ;;
        *) EXISTING_FUNC="$RESOLVED" ;;
    esac
fi

UPDATED_PROFILE=""
if [[ "$SKIP_PATH" == true ]]; then
    say_info "Skipping PATH update (--skip-path)."
elif [[ ":$PATH:" != *":${INSTALL_DIR}:"* ]]; then
    SHELL_NAME=$(basename "${SHELL:-bash}")
    PROFILE=$(detect_shell_config "$SHELL_NAME")
    PREPEND=true
    [[ -n "$EXISTING_FUNC" ]] && PREPEND=false
    EXPORT_LINE=$(build_path_export "$SHELL_NAME" "$INSTALL_DIR" "$PREPEND")

    if [[ "$DRY_RUN" == true ]]; then
        say_info "[DRY RUN] Would append to ${PROFILE}: ${EXPORT_LINE}"
    else
        mkdir -p "$(dirname "$PROFILE")"
        if [[ -f "$PROFILE" ]] && grep -Fxq "$EXPORT_LINE" "$PROFILE"; then
            say_verbose "Export already present in $PROFILE"
        else
            printf "\n# Added by Azure Functions CLI installer\n%s\n" "$EXPORT_LINE" >> "$PROFILE"
        fi
        if [[ "$PREPEND" == true ]]; then
            export PATH="${INSTALL_DIR}:${PATH}"
        else
            export PATH="${PATH}:${INSTALL_DIR}"
        fi
        UPDATED_PROFILE="$PROFILE"
    fi
fi

# GitHub Actions: make func available in subsequent workflow steps.
if [[ "${GITHUB_ACTIONS:-}" == "true" && -n "${GITHUB_PATH:-}" ]]; then
    if [[ "$DRY_RUN" == true ]]; then
        say_info "[DRY RUN] Would append ${INSTALL_DIR} to \$GITHUB_PATH"
    else
        echo "$INSTALL_DIR" >> "$GITHUB_PATH"
        say_info "Appended ${INSTALL_DIR} to \$GITHUB_PATH for subsequent workflow steps."
    fi
fi

if [[ "$DRY_RUN" == true ]]; then
    say_success "[DRY RUN] func CLI ${VERSION} would be installed to ${INSTALL_DIR}"
    exit 0
fi

say_success "func CLI ${VERSION} successfully installed to: ${INSTALL_DIR}/func"

if [[ -n "$UPDATED_PROFILE" ]]; then
    say_success "Successfully added func to \$PATH in ${UPDATED_PROFILE}"
fi

# --- Telemetry notice ---

say_info ""
say_info "Telemetry"
say_info "---------"
say_info ""
say_info "The Azure Functions CLI collects usage data. It is collected by Microsoft and is used to help us improve your experience. You can opt out of telemetry by setting the FUNC_CLI_TELEMETRY_OPTOUT environment variable to '1' or 'true' using your preferred shell."

# --- Side-by-side notice ---

if [[ -n "$EXISTING_FUNC" ]]; then
    say_info ""
    say_info "Side-by-side notice"
    say_info "-------------------"
    say_info ""
    say_info "Detected an existing 'func' at ${EXISTING_FUNC}, leaving it as the default."
    say_info "Use 'func5' to invoke v5."
fi

# --- Reload shell reminder ---

if [[ "$SKIP_PATH" != true && -n "$UPDATED_PROFILE" ]]; then
    say_info ""
    say_info "Reload shell"
    say_info "------------"
    say_info ""
    say_info "To use the func CLI in new terminal sessions, restart your terminal or run:"
    say_info "  source ${UPDATED_PROFILE}"
fi
