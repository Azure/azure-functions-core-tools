<#
.SYNOPSIS
    Installs or updates the nightly Azure Functions CLI as a .NET global tool.

.DESCRIPTION
    Checks for a .NET SDK that can install the tool, then runs
    'dotnet tool install' (or 'dotnet tool update') for Azure.Functions.Cli from
    the nightly feed. The nightly CLI already uses the nightly feed for workloads
    and allows prerelease workloads, so no FUNC_CLI_* variables are set. With
    -AddAlias or -Python, it sets an alias or Python index variables in the
    current PowerShell session only. Nothing is written to your profile or to
    your user environment. Works in Windows PowerShell 5.1 and PowerShell 7+.

    If FUNC_CLI_WORKLOADS_SOURCE is already set, it overrides the nightly feed,
    so the script warns about it (and leaves it set).

    Run it in the terminal you will use for CLI commands, from a raw GitHub URL
    (not with 'pwsh -File', which would discard the settings when it exits):
        irm https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly-build/install-cli.ps1 | iex
        iex "& { $(irm https://raw.githubusercontent.com/Azure/azure-functions-core-tools/nightly-build/install-cli.ps1) } -AddAlias -Python"

.PARAMETER AddAlias
    Set a 'func' alias for the current session so this build runs even when
    another func (for example Core Tools v4) is earlier on PATH. By default, no
    alias is set.

.PARAMETER Python
    Also set UV_DEFAULT_INDEX and PIP_INDEX_URL for the current session, for
    testing the Python stack.
#>

[CmdletBinding()]
param(
    [switch] $AddAlias,
    [switch] $Python
)

function Get-InstalledToolVersion {
    param([string] $PackageId)

    # 'dotnet tool list --global' prints rows like: azure.functions.cli  5.0.0-rc.1.ci.26610.1  func
    $row = (& dotnet tool list --global 2>$null) -match ('^' + [regex]::Escape($PackageId.ToLowerInvariant()) + '\s') | Select-Object -First 1
    if ($row) { return ($row -split '\s+')[1] }
    return $null
}

function Install-FuncNightly {
    param([bool] $AddAlias, [bool] $Python)

    $ErrorActionPreference = 'Stop'
    $packageId = 'Azure.Functions.Cli'
    $feed = 'https://pkgs.dev.azure.com/azfunc/public/_packaging/nightly/nuget/v3/index.json'
    # The tool ships self-contained, per-platform packages (tool format 2), which need the .NET 10 SDK or later.
    $minSdkMajor = 10
    $dotnetDownload = 'https://dotnet.microsoft.com/download/dotnet'
    $pythonIndex = 'https://pkgs.dev.azure.com/azfunc/public/_packaging/upstream-public/pypi/simple/'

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

    # These apply to this PowerShell session only; nothing is written to a profile or to the user's environment.
    $settings = [ordered]@{}
    if ($Python) {
        $settings['UV_DEFAULT_INDEX'] = $pythonIndex
        $settings['PIP_INDEX_URL'] = $pythonIndex
    }

    if ($settings.Count -gt 0 -or $AddAlias) {
        Write-Host ''
        Write-Host 'Set for this PowerShell session only (nothing was written to your profile):'
        foreach ($name in $settings.Keys) {
            Set-Item -Path "Env:$name" -Value $settings[$name]
            Write-Host "  `$env:$name = '$($settings[$name])'"
        }

        if ($AddAlias) {
            Set-Alias -Name func -Value $shim -Scope Global
            Write-Host "  func = $shim (alias)"
        }
    }

    if ($env:FUNC_CLI_WORKLOADS_SOURCE) {
        Write-Host ''
        Write-Warning "FUNC_CLI_WORKLOADS_SOURCE is set ($env:FUNC_CLI_WORKLOADS_SOURCE), so it overrides the nightly feed and func gets older workloads. Remove it with: Remove-Item Env:FUNC_CLI_WORKLOADS_SOURCE"
    }

    if (-not $AddAlias) {
        Write-Host ''
        Write-Host 'No alias was set. To run this nightly when another func (for example Core Tools v4) is earlier on PATH, run this script again with -AddAlias, or run:'
        Write-Host "  $shim"
    }

    if ($settings.Count -gt 0 -or $AddAlias) {
        Write-Host ''
        Write-Host 'To use the same settings in another terminal, run this script there too.'
    }

    Write-Host ''
    Write-Host 'This is a nightly build. It uses the nightly feed for workloads by default. Each nightly install has its own workloads and templates, so dotnet tool update resets them.'
    Write-Host ''
    Write-Host 'Next steps:'
    Write-Host '  func --version'
    Write-Host '  func setup'
}

Install-FuncNightly -AddAlias $AddAlias.IsPresent -Python $Python.IsPresent
