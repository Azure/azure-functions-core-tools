<#
.SYNOPSIS
    Installs or updates the nightly Azure Functions CLI as a .NET global tool.

.DESCRIPTION
    Checks for a .NET SDK that can install the tool, then runs
    'dotnet tool install' (or 'dotnet tool update') for Azure.Functions.Cli from
    the nightly feed. Optionally adds a 'func' alias to your PowerShell profile
    so this build runs even when another func (for example Core Tools v4) is
    earlier on PATH. Works in Windows PowerShell 5.1 and PowerShell 7+.

    Run from a raw GitHub URL:
        irm https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly/install.ps1 | iex
        iex "& { $(irm https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly/install.ps1) } -AddAlias"

.PARAMETER AddAlias
    Add the 'func' alias to the profile without asking.

.PARAMETER NoAlias
    Don't add the alias and don't ask.

.PARAMETER ProfilePath
    Profile file for the alias. Defaults to $PROFILE.CurrentUserAllHosts.
#>

[CmdletBinding()]
param(
    [switch] $AddAlias,
    [switch] $NoAlias,
    [string] $ProfilePath = ""
)

function Get-InstalledToolVersion {
    param([string] $PackageId)

    # 'dotnet tool list --global' prints rows like: azure.functions.cli  5.0.0-rc.1.ci.26610.1  func
    $row = (& dotnet tool list --global 2>$null) -match ('^' + [regex]::Escape($PackageId.ToLowerInvariant()) + '\s') | Select-Object -First 1
    if ($row) { return ($row -split '\s+')[1] }
    return $null
}

function Install-FuncNightly {
    param([bool] $AddAlias, [bool] $NoAlias, [string] $ProfilePath)

    $ErrorActionPreference = 'Stop'
    $packageId = 'Azure.Functions.Cli'
    $feed = 'https://pkgs.dev.azure.com/azfunc/public/_packaging/nightly/nuget/v3/index.json'
    # The tool ships self-contained, per-platform packages (tool format 2), which need the .NET 10 SDK or later.
    $minSdkMajor = 10
    $dotnetDownload = 'https://dotnet.microsoft.com/download/dotnet'
    $aliasMarker = '# Azure Functions CLI nightly'

    $onWindows = ($PSVersionTable.PSVersion.Major -lt 6) -or $IsWindows

    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw "The .NET SDK was not found. Install the .NET $minSdkMajor SDK or later from $dotnetDownload, then run this script again."
    }

    # Run dotnet from a neutral folder so a global.json in the current directory can't pin an older SDK.
    $workDir = Join-Path ([IO.Path]::GetTempPath()) ('func-nightly-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null
    Push-Location $workDir
    # Native stderr (for example dotnet's first-run notice) must not become a terminating error in Windows PowerShell.
    $ErrorActionPreference = 'Continue'
    try {
        $sdkVersion = (& dotnet --version 2>$null | Select-Object -First 1)
        $sdkMajor = 0
        if ($sdkVersion -match '^(\d+)\.') { $sdkMajor = [int]$Matches[1] }
        if ($sdkMajor -lt $minSdkMajor) {
            if (-not $sdkVersion) { $sdkVersion = 'none' }
            throw "The Azure Functions CLI nightly needs the .NET $minSdkMajor SDK or later (found: $sdkVersion). Install it from $dotnetDownload, then run this script again."
        }
        Write-Host "Using .NET SDK $sdkVersion."

        $toolArgs = @('--global', $packageId, '--prerelease', '--source', $feed)
        $before = Get-InstalledToolVersion $packageId
        if ($before) {
            & dotnet tool update @toolArgs
        }
        else {
            & dotnet tool install @toolArgs
        }

        $exitCode = $LASTEXITCODE
        $after = Get-InstalledToolVersion $packageId
        # dotnet tool update won't move to a lower version, so a newer release (for example from nuget.org) stays installed.
        if ($after -and -not $after.Contains('.ci.')) {
            throw "A newer release ($after) is installed. Run 'dotnet tool uninstall -g Azure.Functions.Cli' first to switch to the nightly."
        }

        if ($exitCode -ne 0) {
            throw "dotnet tool $(if ($before) { 'update' } else { 'install' }) failed with exit code $exitCode."
        }

        if ($before -and $after -and $before -ne $after) {
            Write-Warning "Updated Azure.Functions.Cli from $before to $after. Workloads and templates were reset."
        }
    }
    finally {
        $ErrorActionPreference = 'Stop'
        Pop-Location
        Remove-Item $workDir -Recurse -Force -ErrorAction SilentlyContinue
    }

    $cliHome = $env:DOTNET_CLI_HOME
    if (-not $cliHome) { $cliHome = $HOME }
    $toolsDir = Join-Path (Join-Path $cliHome '.dotnet') 'tools'
    $shimName = 'func'
    if ($onWindows) { $shimName = 'func.cmd' }
    $shim = Join-Path $toolsDir $shimName

    if (-not $ProfilePath) { $ProfilePath = $PROFILE.CurrentUserAllHosts }
    $ProfilePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ProfilePath)
    $aliasLine = "Set-Alias -Name func -Value '$($shim -replace "'", "''")'"

    $addIt = $false
    if ($NoAlias) {
        $addIt = $false
    }
    elseif ($AddAlias) {
        $addIt = $true
    }
    elseif ([Environment]::UserInteractive -and -not [Console]::IsInputRedirected) {
        Write-Host ''
        Write-Host "To run this nightly even when another func is earlier on PATH, this line can be added to $ProfilePath"
        Write-Host "  $aliasLine"
        $answer = Read-Host 'Add it? [y/N]'
        $addIt = $answer -match '^(y|yes)$'
    }

    Write-Host ''
    if ($addIt) {
        $existing = ''
        if (Test-Path $ProfilePath) { $existing = [IO.File]::ReadAllText($ProfilePath) }
        $markerPattern = '(?m)^' + [regex]::Escape($aliasMarker) + '[ \t]*\r?\n(?<line>Set-Alias -Name func -Value [^\r\n]*(?:\r?\n|$))?'
        $markerMatch = [regex]::Match($existing, $markerPattern)
        $block = $aliasMarker + [Environment]::NewLine + $aliasLine + [Environment]::NewLine
        if ($markerMatch.Success -and $markerMatch.Groups['line'].Value.TrimEnd() -eq $aliasLine) {
            Write-Host "$ProfilePath already has this nightly func alias; left it unchanged."
        }
        elseif ($markerMatch.Success) {
            # Replace a stale alias (for example from another DOTNET_CLI_HOME) and keep the file's byte order mark, if any.
            $bytes = [IO.File]::ReadAllBytes($ProfilePath)
            $hasBom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
            $updated = $existing.Substring(0, $markerMatch.Index) + $block + $existing.Substring($markerMatch.Index + $markerMatch.Length)
            [IO.File]::WriteAllText($ProfilePath, $updated, (New-Object Text.UTF8Encoding($hasBom)))
            Write-Host "Replaced the nightly func alias in ${ProfilePath}:"
            Write-Host "  $aliasMarker"
            Write-Host "  $aliasLine"
        }
        else {
            $profileDir = Split-Path $ProfilePath -Parent
            if ($profileDir -and -not (Test-Path $profileDir)) { New-Item -ItemType Directory -Path $profileDir -Force | Out-Null }
            Add-Content -Path $ProfilePath -Value ([Environment]::NewLine + $block) -NoNewline
            Write-Host "Added to ${ProfilePath}:"
            Write-Host "  $aliasMarker"
            Write-Host "  $aliasLine"
        }

        Set-Alias -Name func -Value $shim -Scope Global
    }
    else {
        Write-Host 'No profile was changed. To run this nightly when another func is earlier on PATH, run it as:'
        Write-Host "  $shim"
        Write-Host "or add this line to your PowerShell profile ($ProfilePath):"
        Write-Host "  $aliasLine"
    }

    if ($onWindows) {
        $cmdToolsDir = $toolsDir
        if (-not $env:DOTNET_CLI_HOME) { $cmdToolsDir = '%USERPROFILE%\.dotnet\tools' }
        Write-Host "cmd.exe doesn't use the alias: run $cmdToolsDir\func.cmd, or put $cmdToolsDir first on PATH."
    }

    Write-Host ''
    Write-Host 'This is a nightly build. It uses the nightly feed by default. Each nightly install has its own workloads and templates, so dotnet tool update resets them.'
    Write-Host ''
    Write-Host 'Next steps:'
    Write-Host '  func --version'
    Write-Host '  func setup'
}

Install-FuncNightly -AddAlias $AddAlias.IsPresent -NoAlias $NoAlias.IsPresent -ProfilePath $ProfilePath
