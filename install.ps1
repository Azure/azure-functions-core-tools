#!/usr/bin/env pwsh

<#
.SYNOPSIS
    Downloads and installs the Azure Functions CLI for the current platform.

.DESCRIPTION
    Downloads the Azure Functions CLI, extracts it to the install directory,
    and updates PATH so 'azfunc' is available in new terminals.

    Piped usage:
        irm https://aka.ms/func-cli/install.ps1 | iex
        iex "& { $(irm https://aka.ms/func-cli/install.ps1) } -Prerelease"

.PARAMETER InstallPath
    Directory to install the CLI. Defaults to $HOME\.azure-functions.

.PARAMETER Version
    Specific version to install. Defaults to latest 5.x stable release.

.PARAMETER Prerelease
    Include pre-release versions when resolving latest.

.PARAMETER Channel
    Release channel to download from: stable or staging. Defaults to stable.

.PARAMETER Force
    Overwrite an existing installation.

.PARAMETER SkipPath
    Do not update PATH or the shell profile.

.PARAMETER KeepArchive
    Keep the downloaded archive and temp directory after install.

.PARAMETER Help
    Show help text.
#>

[CmdletBinding(SupportsShouldProcess)]
param(
    [Alias('InstallDir')]
    [string] $InstallPath = "",
    [string] $Version = "",
    [switch] $Prerelease,
    [ValidateSet('stable', 'staging')]
    [string] $Channel = 'stable',
    [switch] $Force,
    [switch] $SkipPath,
    [switch] $KeepArchive,
    [switch] $Help
)

$ErrorActionPreference = 'Stop'

# --- Constants ---

$Script:UserAgent = 'func-cli-install.ps1/1.0'
$Script:ArchiveDownloadTimeoutSec = 600
$Script:HeadRequestTimeoutSec = 60
$Script:DefaultInstallDir = Join-Path $HOME '.azure-functions'
$Script:DownloadBaseUrl = switch ($Channel) {
    'staging' { 'https://cdn-staging.functions.azure.com/public' }
    default { 'https://cdn.functions.azure.com/public' }
}
$Script:VersionManifestUrl = "$Script:DownloadBaseUrl/cli/v5/version.json"
$Script:InstallationMetadataFile = 'func.installation.json'
$Script:InstallationMetadataJson = '{"schemaVersion":1,"updatePolicy":"in-place"}'

# True when invoked as a file (pwsh -File ... or .\install.ps1), false when piped
# into iex. We use this so a piped 'exit' doesn't kill the user's pwsh session.
$Script:InvokedFromFile = -not [string]::IsNullOrEmpty($PSCommandPath)

function Exit-Script {
    param([int] $Code = 0)
    if ($Script:InvokedFromFile) { exit $Code } else { return $Code }
}

# --- Logging ---

function Write-Message {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [AllowEmptyString()] [string] $Message,
        [ValidateSet('Verbose', 'Info', 'Success', 'Warning', 'Error')] [string] $Level = 'Info'
    )

    $hasWriteHost = $null -ne (Get-Command Write-Host -ErrorAction SilentlyContinue)

    switch ($Level) {
        'Verbose' { if ($VerbosePreference -ne 'SilentlyContinue') { Write-Verbose $Message } }
        'Info'    { if ($hasWriteHost) { Write-Host $Message } else { Write-Output $Message } }
        'Success' { if ($hasWriteHost) { Write-Host $Message -ForegroundColor Green } else { Write-Output "SUCCESS: $Message" } }
        'Warning' { Write-Warning $Message }
        'Error'   { Write-Error $Message }
    }
}

function Write-InstallationMetadata {
    param([Parameter(Mandatory)] [string] $InstallPath)

    $metadataPath = Join-Path $InstallPath $Script:InstallationMetadataFile
    $tempPath = Join-Path $InstallPath ".$Script:InstallationMetadataFile.tmp.$([Guid]::NewGuid().ToString('N'))"
    $backupPath = Join-Path $InstallPath ".$Script:InstallationMetadataFile.backup.$([Guid]::NewGuid().ToString('N'))"
    $metadataCommitted = $false

    try {
        $metadataItem = Get-Item -LiteralPath $metadataPath -Force -ErrorAction SilentlyContinue
        if ($metadataItem -and
            ($metadataItem.LinkType -or
            ($metadataItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint))) {
            throw "Cannot write installation metadata because $metadataPath is a link or reparse point."
        }
        if ($metadataItem -and $metadataItem.PSIsContainer) {
            throw "Cannot write installation metadata because $metadataPath is a directory."
        }

        $utf8WithoutBom = New-Object System.Text.UTF8Encoding($false)
        [System.IO.File]::WriteAllText($tempPath, "$Script:InstallationMetadataJson`n", $utf8WithoutBom)
        if ($os -ne 'win') {
            chmod 0644 $tempPath
            if ($LASTEXITCODE -ne 0) { throw "Failed to set installation metadata permissions (chmod exit $LASTEXITCODE)." }
        }

        if ([System.IO.File]::Exists($metadataPath)) {
            [System.IO.File]::Replace($tempPath, $metadataPath, $backupPath)
        } else {
            [System.IO.File]::Move($tempPath, $metadataPath)
        }
        $metadataCommitted = $true
    } finally {
        if ([System.IO.File]::Exists($tempPath)) {
            try {
                [System.IO.File]::Delete($tempPath)
            } catch {
                # Temporary-file cleanup must not mask the publication result.
            }
        }
        if ([System.IO.File]::Exists($backupPath)) {
            try {
                [System.IO.File]::Delete($backupPath)
            } catch {
                # Once metadata is committed, backup cleanup cannot roll the transaction back.
                if (-not $metadataCommitted) {
                    Write-Message "Could not remove the installation metadata backup at $backupPath." -Level Warning
                }
            }
        }
    }
}

# --- Help ---

# We expose a custom -Help switch because PowerShell's built-in -? and
# Get-Help both need the script to exist as a file PowerShell can resolve
# by path. The documented install flow is `irm <url> | iex`, where the
# script body is piped through Invoke-Expression and never lands on disk,
# so neither built-in works there.
if ($Help) {
    Write-Message @"
Azure Functions CLI installer

DESCRIPTION:
    Downloads and installs azfunc for the current platform.

PARAMETERS:
    -InstallPath <string>       Directory to install the CLI (default: `$HOME\.azure-functions)
    -Version <string>           Specific version to install (default: latest 5.x stable)
    -Prerelease                 Include pre-release versions when resolving latest
    -Channel <string>           Release channel: stable or staging (default: stable)
    -Force                      Overwrite an existing installation
    -SkipPath                   Do not update PATH or shell profile
    -KeepArchive                Keep the downloaded archive after install
    -WhatIf                     Show what would happen without making changes (built-in)
    -Help                       Show this help message

GITHUB ACTIONS:
    When GITHUB_ACTIONS=true, the install dir is also appended to `$env:GITHUB_PATH so
    azfunc is available in subsequent workflow steps.

EXAMPLES:
    irm https://aka.ms/func-cli/install.ps1 | iex
    iex "& { `$(irm https://aka.ms/func-cli/install.ps1) } -Prerelease"
    iex "& { `$(irm https://aka.ms/func-cli/install.ps1) } -InstallPath C:\tools\azfunc"
    iex "& { `$(irm https://aka.ms/func-cli/install.ps1) } -Help"
"@
    Exit-Script 0
    return
}

if (-not $InstallPath) { $InstallPath = $Script:DefaultInstallDir }

# --- HTTP helpers ---

function Invoke-SecureWebRequest {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $Uri,
        [string] $OutFile,
        [string] $Method = 'Get',
        [int] $TimeoutSec = 60
    )

    # PowerShell 5.1 needs explicit TLS configuration.
    if ($PSVersionTable.PSVersion.Major -lt 6) {
        try {
            [Net.ServicePointManager]::SecurityProtocol =
                [Net.SecurityProtocolType]::Tls12 -bor [Net.SecurityProtocolType]::Tls13
        } catch {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        }
    }

    $params = @{
        Uri                = $Uri
        Method             = $Method
        MaximumRedirection = 10
        TimeoutSec         = $TimeoutSec
        UserAgent          = $Script:UserAgent
        UseBasicParsing    = $true
    }

    if ($Method -eq 'Get' -and $OutFile) { $params.OutFile = $OutFile }

    if ($PSVersionTable.PSVersion.Major -ge 6) {
        $params.SslProtocol         = 'Tls12'
        $params.MaximumRetryCount   = 5
        $params.RetryIntervalSec    = 2
    }

    return Invoke-WebRequest @params
}

# HEAD-probe the asset before downloading: give a clear error when the
# requested version/RID is not published (404), and guard against HTML error
# pages served with a 200. Transient HEAD failures fall through to the download.
function Test-DownloadAsset {
    param(
        [Parameter(Mandatory)] [string] $Uri,
        [Parameter(Mandatory)] [string] $Version,
        [Parameter(Mandatory)] [string] $Rid
    )
    try {
        $response = Invoke-SecureWebRequest -Uri $Uri -Method 'Head' -TimeoutSec $Script:HeadRequestTimeoutSec
        $headers = $response.Headers
        if ($headers) {
            $key = $headers.Keys | Where-Object { $_ -ieq 'Content-Type' } | Select-Object -First 1
            if ($key) {
                $value = $headers[$key]
                if ($value -is [array]) { $value = $value -join ', ' }
                if ($value -and $value.ToLowerInvariant().StartsWith('text/html')) {
                    Write-Message "Server returned HTML instead of an archive. URL: $Uri" -Level Error
                    return $false
                }
            }
        }
    } catch {
        $statusCode = $null
        if ($_.Exception.Response) {
            try { $statusCode = [int]$_.Exception.Response.StatusCode } catch { $statusCode = $null }
        }
        if ($statusCode -eq 404) {
            Write-Message "Azure Functions CLI $Version ($Rid) is not available for download." -Level Error
            Write-Message "Verify the version number, or omit -Version to install the latest 5.x release." -Level Error
            return $false
        }
        Write-Message "HEAD request failed, proceeding with download: $($_.Exception.Message)" -Level Verbose
    }
    return $true
}

function Get-VersionManifest {
    $response = Invoke-SecureWebRequest -Uri $Script:VersionManifestUrl -TimeoutSec $Script:HeadRequestTimeoutSec
    return $response.Content | ConvertFrom-Json
}

# Compares two SemVer strings by precedence (SemVer 2.0 §11). Returns -1, 0, or 1.
# A null or empty version sorts below any version.
function Compare-SemVer {
    param([string] $Left, [string] $Right)

    $hasLeft = -not [string]::IsNullOrEmpty($Left)
    $hasRight = -not [string]::IsNullOrEmpty($Right)
    if (-not $hasLeft -or -not $hasRight) { return [int]$hasLeft - [int]$hasRight }

    function Split-SemVer([string] $v) {
        $v = ($v -replace '^[vV]', '') -replace '\+.*$', ''
        $core, $pre = $v -split '-', 2
        $nums = $core -split '\.'
        return [pscustomobject]@{
            Major      = [int]($nums[0]); Minor = [int]($nums[1]); Patch = [int]($nums[2])
            Prerelease = $pre
        }
    }

    $l = Split-SemVer $Left
    $r = Split-SemVer $Right

    foreach ($part in 'Major', 'Minor', 'Patch') {
        if ($l.$part -ne $r.$part) { return [Math]::Sign($l.$part - $r.$part) }
    }

    # A version without a prerelease outranks one that has it.
    if (-not $l.Prerelease -and -not $r.Prerelease) { return 0 }
    if (-not $l.Prerelease) { return 1 }
    if (-not $r.Prerelease) { return -1 }

    $li = $l.Prerelease -split '\.'
    $ri = $r.Prerelease -split '\.'
    for ($i = 0; $i -lt [Math]::Max($li.Count, $ri.Count); $i++) {
        if ($i -ge $li.Count) { return -1 }
        if ($i -ge $ri.Count) { return 1 }
        $a = $li[$i]; $b = $ri[$i]
        $aNum = $a -match '^\d+$'; $bNum = $b -match '^\d+$'
        if ($aNum -and $bNum) {
            if ([int]$a -ne [int]$b) { return [Math]::Sign([int]$a - [int]$b) }
        } elseif ($aNum) { return -1 }
        elseif ($bNum) { return 1 }
        else {
            $cmp = [string]::CompareOrdinal($a, $b)
            if ($cmp -ne 0) { return [Math]::Sign($cmp) }
        }
    }
    return 0
}

# --- Platform detection ---

if ($env:OS -eq 'Windows_NT' -or $IsWindows) {
    $os = 'win'
} elseif ($IsMacOS) {
    $os = 'osx'
} else {
    $os = 'linux'
}

$archEnum = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
switch ($archEnum) {
    'X64'   { $archStr = 'x64' }
    'Arm64' { $archStr = 'arm64' }
    default { Write-Message "Unsupported architecture: $archEnum" -Level Error; Exit-Script 1; return }
}

$rid = "$os-$archStr"
Write-Verbose "Resolved platform RID: $rid"

# --- Resolve version ---

if ($Version) {
    # Release artifacts are named with a bare SemVer (no leading 'v').
    $Version = $Version -replace '^[vV]', ''
    if ($Version -notmatch '^5\.') {
        Write-Message "Only Azure Functions CLI 5.x versions are supported by this installer. Requested: $Version" -Level Error
        Exit-Script 1; return
    }
} else {
    $label = if ($Prerelease) { 'latest 5.x release, including pre-releases' } else { 'latest 5.x stable release' }
    Write-Message "Resolving $label..."

    $manifest = Get-VersionManifest
    if ($Prerelease -and $manifest.preview -and
        (Compare-SemVer $manifest.preview $manifest.stable) -gt 0) {
        $Version = $manifest.preview
    } else {
        $Version = $manifest.stable
    }

    if (-not $Version) {
        Write-Message 'Could not resolve a 5.x version from the version manifest.' -Level Error
        Exit-Script 1; return
    }
}

$assetExt = if ($os -eq 'win') { 'zip' } else { 'tar.gz' }
$assetName = "func-$rid.$assetExt"
$downloadUrl = "$Script:DownloadBaseUrl/cli/v5/$Version/$assetName"

# Probe availability up front so an unavailable version fails with a clear message
# instead of a raw download error. Skipped under -WhatIf (no network side effect).
if (-not $WhatIfPreference) {
    if (-not (Test-DownloadAsset -Uri $downloadUrl -Version $Version -Rid $rid)) {
        Exit-Script 1; return
    }
}

Write-Message "Installing Azure Functions CLI $Version ($rid)..."

# --- Check existing install ---

$cliExe = if ($os -eq 'win') { 'azfunc.exe' } else { 'azfunc' }
$cliPath = Join-Path $InstallPath $cliExe
if ((Test-Path -LiteralPath $cliPath) -and -not $Force) {
    Write-Message "Azure Functions CLI is already installed at $cliPath." -Level Error
    Write-Message 'To overwrite, re-run with -Force.' -Level Error
    Exit-Script 0; return
}

# --- Download and extract ---

$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) "func-cli-install-$([Guid]::NewGuid().ToString('N'))"
if ($os -eq 'win') {
    New-Item -ItemType Directory -Path $tempDir | Out-Null
} else {
    & /bin/mkdir -m 0700 $tempDir
    if ($LASTEXITCODE -ne 0) { throw "Failed to create the temporary installation directory (mkdir exit $LASTEXITCODE)." }
}
$retainTempDir = [bool] $KeepArchive

try {
    $downloadPath = Join-Path $tempDir $assetName

    if ($PSCmdlet.ShouldProcess($InstallPath, "Download $assetName and install $cliExe")) {
        Write-Message "Downloading $assetName..."
        Invoke-SecureWebRequest -Uri $downloadUrl -OutFile $downloadPath -TimeoutSec $Script:ArchiveDownloadTimeoutSec | Out-Null
        $payloadPath = Join-Path $tempDir 'payload'
        New-Item -ItemType Directory -Path $payloadPath | Out-Null

        if ($os -eq 'win') {
            Expand-Archive -Path $downloadPath -DestinationPath $payloadPath -Force
        } else {
            tar --no-same-owner -xzf $downloadPath -C $payloadPath
            if ($LASTEXITCODE -ne 0) { throw "Failed to extract $assetName (tar exit $LASTEXITCODE)." }
        }

        $payloadExePath = Join-Path $payloadPath $cliExe
        if (-not (Test-Path -LiteralPath $payloadExePath -PathType Leaf)) {
            throw "The downloaded archive does not contain $cliExe. Use the installer for the requested CLI version."
        }
        if (Test-Path -LiteralPath (Join-Path $payloadPath $Script:InstallationMetadataFile)) {
            throw "The downloaded archive must not contain installation metadata."
        }

        if ($os -ne 'win') {
            $payloadExe = Get-Item -LiteralPath $payloadExePath -Force
            if ($payloadExe.LinkType) {
                throw "The downloaded archive does not contain a regular $cliExe executable."
            }

            & /usr/bin/env test -x $payloadExePath
            if ($LASTEXITCODE -ne 0) {
                throw "The downloaded $cliExe file is not executable."
            }
        }

        New-Item -ItemType Directory -Path $InstallPath -Force | Out-Null
        $publicationBackupPath = Join-Path $tempDir 'publication-backup'
        New-Item -ItemType Directory -Path $publicationBackupPath | Out-Null
        $publicationNames = Get-ChildItem -LiteralPath $payloadPath -Force -Name

        Get-ChildItem -LiteralPath $payloadPath -Force -Recurse | ForEach-Object {
            $relativePath = $_.FullName.Substring($payloadPath.Length).TrimStart(
                [System.IO.Path]::DirectorySeparatorChar,
                [System.IO.Path]::AltDirectorySeparatorChar)
            $destinationPath = Join-Path $InstallPath $relativePath
            $destinationItem = Get-Item -LiteralPath $destinationPath -Force -ErrorAction SilentlyContinue
            if ($destinationItem -and
                ($destinationItem.LinkType -or
                ($destinationItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint))) {
                throw "Cannot install because $destinationPath is a link or reparse point."
            }
        }

        $backedUpNames = [System.Collections.Generic.HashSet[string]]::new(
            [System.StringComparer]::OrdinalIgnoreCase)
        foreach ($name in $publicationNames) {
            $destinationPath = Join-Path $InstallPath $name
            $destinationItem = Get-Item -LiteralPath $destinationPath -Force -ErrorAction SilentlyContinue
            if ($destinationItem -and
                ($destinationItem.LinkType -or
                ($destinationItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint))) {
                throw "Cannot install because $destinationPath is a link or reparse point."
            }
            if ($destinationItem) {
                if ($os -eq 'win') {
                    Copy-Item -LiteralPath $destinationPath -Destination $publicationBackupPath -Recurse -Force
                } else {
                    & /bin/cp -pR $destinationPath $publicationBackupPath
                    if ($LASTEXITCODE -ne 0) { throw "Failed to back up $destinationPath (cp exit $LASTEXITCODE)." }
                }
                [void] $backedUpNames.Add($name)
            }
        }

        try {
            foreach ($name in $publicationNames) {
                $destinationPath = Join-Path $InstallPath $name
                if (Get-Item -LiteralPath $destinationPath -Force -ErrorAction SilentlyContinue) {
                    Remove-Item -LiteralPath $destinationPath -Recurse -Force
                }
            }

            if ($os -eq 'win') {
                Get-ChildItem -LiteralPath $payloadPath -Force | Copy-Item -Destination $InstallPath -Recurse -Force
            } else {
                & /bin/cp -pR (Join-Path $payloadPath '.') $InstallPath
                if ($LASTEXITCODE -ne 0) { throw "Failed to publish the Azure Functions CLI payload (cp exit $LASTEXITCODE)." }
            }

            if ($os -eq 'osx') {
                xattr -d com.apple.quarantine $cliPath 2>$null
            }

            Write-InstallationMetadata -InstallPath $InstallPath
        } catch {
            $originalError = $_
            $rollbackFailed = $false
            foreach ($name in $publicationNames) {
                $destinationPath = Join-Path $InstallPath $name
                if (Test-Path -LiteralPath $destinationPath) {
                    try {
                        Remove-Item -LiteralPath $destinationPath -Recurse -Force
                    } catch {
                        $rollbackFailed = $true
                    }
                }
            }
            foreach ($name in $backedUpNames) {
                $backupPath = Join-Path $publicationBackupPath $name
                try {
                    if ($os -eq 'win') {
                        Copy-Item -LiteralPath $backupPath -Destination $InstallPath -Recurse -Force
                    } else {
                        & /bin/cp -pR $backupPath $InstallPath
                        if ($LASTEXITCODE -ne 0) { throw "Failed to restore $name (cp exit $LASTEXITCODE)." }
                    }
                } catch {
                    $rollbackFailed = $true
                }
            }
            if ($rollbackFailed) {
                $retainTempDir = $true
                throw [System.InvalidOperationException]::new(
                    "Installation failed and the previous installation could not be fully restored. " +
                    "Recovery files are available at '$publicationBackupPath'. " +
                    "Original error: $($originalError.Exception.Message)",
                    $originalError.Exception)
            }
            throw $originalError
        }
    }
} finally {
    if (-not $retainTempDir) {
        Remove-Item -Path $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        Write-Message "Keeping temp dir: $tempDir"
    }
}

# --- PATH ---

$pathUpdated = $false
$pathProfilePath = $null

if ($SkipPath) {
    Write-Message 'Skipping PATH update (-SkipPath).'
} elseif ($os -eq 'win') {
    $userPath = [Environment]::GetEnvironmentVariable('PATH', 'User')
    if ($userPath -notlike "*$InstallPath*") {
        if ($PSCmdlet.ShouldProcess('User PATH environment variable', "Add $InstallPath")) {
            $newPath = "$InstallPath;$userPath"
            $env:PATH = "$InstallPath;$env:PATH"
            [Environment]::SetEnvironmentVariable('PATH', $newPath, 'User')
            $pathUpdated = $true
        }
    }
} else {
    if ($env:PATH -notlike "*$InstallPath*") {
        $pathProfilePath = if ($env:SHELL -like '*zsh*') { "$HOME/.zshrc" } else { "$HOME/.bashrc" }
        $exportLine = "export PATH=`"$InstallPath`:`$PATH`""
        if ($PSCmdlet.ShouldProcess($pathProfilePath, "Append PATH export for $InstallPath")) {
            Add-Content -Path $pathProfilePath -Value "`n# Added by Azure Functions CLI installer`n$exportLine"
            $pathUpdated = $true
        }
    }
}

# GitHub Actions: make azfunc available in subsequent workflow steps.
if ($env:GITHUB_ACTIONS -eq 'true' -and $env:GITHUB_PATH) {
    if ($PSCmdlet.ShouldProcess('$env:GITHUB_PATH', "Append $InstallPath")) {
        Add-Content -Path $env:GITHUB_PATH -Value $InstallPath
        Write-Message "Appended $InstallPath to `$env:GITHUB_PATH for subsequent workflow steps."
    }
}

if ($WhatIfPreference) {
    Exit-Script 0; return
}

Write-Message "Azure Functions CLI $Version successfully installed to: $cliPath" -Level Success

if ($pathUpdated) {
    if ($os -eq 'win') {
        Write-Message "Added $InstallPath to PATH for current session"
        Write-Message "Added $InstallPath to user PATH environment variable"
    } else {
        Write-Message "Successfully added azfunc to `$PATH in $pathProfilePath" -Level Success
    }
}

# --- Telemetry notice ---

Write-Message ''
Write-Message 'Telemetry'
Write-Message '---------'
Write-Message ''
Write-Message "The Azure Functions CLI collects usage data. It is collected by Microsoft and is used to help us improve your experience. You can opt out of telemetry by setting the FUNC_CLI_TELEMETRY_OPTOUT environment variable to '1' or 'true' using your preferred shell."

# --- Reload shell reminder ---

if (-not $SkipPath -and -not $WhatIfPreference) {
    if ($os -eq 'win') {
        Write-Message ''
        Write-Message 'Reload shell'
        Write-Message '------------'
        Write-Message ''
        Write-Message 'Run azfunc in this session or a new terminal.'
    } elseif ($pathProfilePath) {
        Write-Message ''
        Write-Message 'Reload shell'
        Write-Message '------------'
        Write-Message ''
        Write-Message 'To use azfunc, restart your terminal or run:'
        Write-Message "  source $pathProfilePath"
    }
}
