<#
.SYNOPSIS
    Installs or updates the nightly Azure Functions CLI as a .NET global tool.

.DESCRIPTION
    Checks for a .NET SDK that can install the tool, reads the newest nightly
    version from the nightly feed, then installs or updates Azure.Functions.Cli
    to exactly that version. If that version is already installed, it isn't
    reinstalled, so its workloads and templates are kept. The nightly CLI
    already uses the nightly feed for workloads and allows prerelease workloads,
    so no FUNC_CLI_* variables are set.

    With -AddAlias, it creates a 'func5' alias for the current PowerShell
    session only, pointing at the installed nightly CLI. 'func' is not changed,
    so Core Tools v4 keeps working. With -Python, it sets UV_DEFAULT_INDEX and
    PIP_INDEX_URL to https://packagefeedproxy.microsoft.io/pypi/simple/ for the
    current session, unless you already set them (a value left over from the old
    upstream-public feed is replaced). The script never reads or writes your
    PowerShell profile. The first time the .NET SDK runs, it may add its tools
    folder to your user PATH; this script doesn't. Works in Windows PowerShell
    5.1 and PowerShell 7+.

    If FUNC_CLI_WORKLOADS_SOURCE is already set, it overrides the nightly feed,
    so the script warns about it (and leaves it set).

    Run it in the terminal you will use for CLI commands (not with 'pwsh -File',
    which would discard the alias when it exits):
        iex "& { $(irm https://aka.ms/func-cli/nightly/install.ps1) } -AddAlias"
        iex "& { $(irm https://aka.ms/func-cli/nightly/install.ps1) } -AddAlias -Python"

.PARAMETER AddAlias
    Create a 'func5' alias for this PowerShell session only, pointing at the
    installed nightly CLI. 'func' is not changed. The alias is gone when the
    terminal closes; to set it in another terminal without reinstalling, run the
    Set-Alias line the script prints at the end.

.PARAMETER Python
    Also set UV_DEFAULT_INDEX and PIP_INDEX_URL to
    https://packagefeedproxy.microsoft.io/pypi/simple/ for the current session,
    for testing the Python stack. A variable you already set is kept, except one
    set to the old feed
    (https://pkgs.dev.azure.com/azfunc/public/_packaging/upstream-public/pypi/simple/),
    which an earlier run of this script left in the session; it is replaced. The
    script prints one line saying which index it set.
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

function Get-NewestNightlyVersion {
    param([string] $Feed, [string] $PackageId)

    # Read the feed without a cache, so a build published minutes ago is found.
    $noCache = @{ 'Cache-Control' = 'no-cache' }
    $index = Invoke-RestMethod -Uri $Feed -Headers $noCache -UseBasicParsing -ErrorAction Stop
    $base = ($index.resources | Where-Object { $_.'@type' -eq 'PackageBaseAddress/3.0.0' } | Select-Object -First 1).'@id'
    $versions = (Invoke-RestMethod -Uri ($base + $PackageId.ToLowerInvariant() + '/index.json') -Headers $noCache -UseBasicParsing -ErrorAction Stop).versions
    # Sort by each dot or dash separated part, numbers padded, so rc.2.ci.26612.0 sorts above rc.1.ci.26611.0.
    $sortKey = { (($_ -split '[.-]') | ForEach-Object { if ($_ -match '^\d+$') { $_.PadLeft(12, '0') } else { $_ } }) -join '.' }
    return $versions | Where-Object { $_.Contains('.ci.') } | Sort-Object -Property $sortKey | Select-Object -Last 1
}

function Install-FuncNightly {
    param([bool] $AddAlias, [bool] $Python)

    $ErrorActionPreference = 'Stop'
    $packageId = 'Azure.Functions.Cli'
    $feed = 'https://pkgs.dev.azure.com/azfunc/public/_packaging/nightly/nuget/v3/index.json'
    # The tool ships self-contained, per-platform packages (tool format 2), which need the .NET 10 SDK or later.
    $minSdkMajor = 10
    $dotnetDownload = 'https://dotnet.microsoft.com/download/dotnet'
    $pythonIndex = 'https://packagefeedproxy.microsoft.io/pypi/simple/'
    # Earlier versions of this script set this feed; a value equal to it is a leftover, not the user's choice.
    $oldPythonIndex = 'https://pkgs.dev.azure.com/azfunc/public/_packaging/upstream-public/pypi/simple/'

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

        try {
            $version = Get-NewestNightlyVersion $feed $packageId
        }
        catch {
            throw "Couldn't read the newest nightly version from $feed. $($_.Exception.Message)"
        }

        if (-not $version) {
            throw "No nightly build of $packageId was found in $feed."
        }

        $before = Get-InstalledToolVersion $packageId
        if ($before -eq $version) {
            # Reinstalling would reset the workloads and templates that live inside this install.
            Write-Host "$packageId $version, the newest nightly, is already installed. It wasn't reinstalled, so its workloads and templates are kept."
            $exitCode = 0
        }
        else {
            # --add-source keeps the user's feeds, so the .NET SDK can still restore packs it needs from nuget.org.
            $toolArgs = @('--global', $packageId, '--version', $version, '--add-source', $feed, '--ignore-failed-sources')
            if ($before) {
                & dotnet tool update @toolArgs
            }
            else {
                & dotnet tool install @toolArgs
            }

            $exitCode = $LASTEXITCODE
        }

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
    if ($onWindows) {
        # Point at func.exe in the tool store, not the func.cmd shim, so Ctrl+C doesn't ask "Terminate batch job (Y/N)?".
        $storeDir = Join-Path (Join-Path (Join-Path $toolsDir '.store') $packageId.ToLowerInvariant()) $after
        $aliasTarget = Get-ChildItem -Path $storeDir -Recurse -Filter 'func.exe' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
        if (-not $aliasTarget) { $aliasTarget = Join-Path $toolsDir 'func.cmd' }
    }
    else {
        $aliasTarget = Join-Path $toolsDir 'func'
    }

    $aliasLine = "Set-Alias -Name func5 -Value '$($aliasTarget -replace "'", "''")' -Scope Global"

    # These apply to this PowerShell session only; nothing is written to a profile.
    $settings = [ordered]@{}
    $pythonLine = $null
    if ($Python) {
        # Values the user already set win; the script fills in the empty ones and replaces the old feed.
        $kept = @()
        $replaced = @()
        foreach ($name in 'UV_DEFAULT_INDEX', 'PIP_INDEX_URL') {
            $current = [Environment]::GetEnvironmentVariable($name)
            if ($current -and $current.TrimEnd('/') -eq $oldPythonIndex.TrimEnd('/')) { $replaced += $name; $settings[$name] = $pythonIndex }
            elseif ($current) { $kept += $name }
            else { $settings[$name] = $pythonIndex }
        }

        if ($settings.Count -gt 0) {
            $pythonLine = "Python package index: set $(@($settings.Keys) -join ' and ') to $pythonIndex"
            if ($replaced) { $pythonLine += "; replaced the old feed in $($replaced -join ' and ')" }
            if ($kept) { $pythonLine += "; kept your $($kept -join ' and ')" }
        }
        else {
            $pythonLine = 'Python package index: kept your UV_DEFAULT_INDEX and PIP_INDEX_URL; the script set none.'
        }
    }

    if ($settings.Count -gt 0 -or $AddAlias) {
        Write-Host ''
        Write-Host 'Set for this PowerShell session only (nothing was written to your profile):'
        foreach ($name in $settings.Keys) {
            Set-Item -Path "Env:$name" -Value $settings[$name]
        }

        if ($pythonLine) {
            Write-Host "  $pythonLine"
        }

        if ($AddAlias) {
            Set-Alias -Name func5 -Value $aliasTarget -Scope Global
            Write-Host "  func5 = $aliasTarget (alias; 'func' is not changed)"
        }
    }
    elseif ($pythonLine) {
        Write-Host ''
        Write-Host $pythonLine
    }

    if ($env:FUNC_CLI_WORKLOADS_SOURCE) {
        Write-Host ''
        Write-Warning "FUNC_CLI_WORKLOADS_SOURCE is set ($env:FUNC_CLI_WORKLOADS_SOURCE), so it overrides the nightly feed and func gets older workloads. Remove it with: Remove-Item Env:FUNC_CLI_WORKLOADS_SOURCE"
    }

    if (-not $AddAlias) {
        Write-Host ''
        Write-Host "No alias was set, and 'func' was not changed. To run this nightly, run this script again with -AddAlias (it creates 'func5'), or run:"
        Write-Host "  & '$($aliasTarget -replace "'", "''")'"
    }

    Write-Host ''
    Write-Host 'This is a nightly build. It uses the nightly feed for workloads by default. Each nightly install has its own workloads and templates, so dotnet tool update resets them.'
    Write-Host ''
    Write-Host 'Next steps:'
    if ($AddAlias) {
        Write-Host '  func5 --version'
        Write-Host '  func5 setup'
    }
    else {
        Write-Host "  & '$($aliasTarget -replace "'", "''")' --version"
        Write-Host "  & '$($aliasTarget -replace "'", "''")' setup"
    }

    Write-Host ''
    Write-Host 'To set func5 in another terminal without reinstalling, run:'
    Write-Host "  $aliasLine"
    if ($Python) {
        Write-Host 'For the Python settings there too, run this script again with -Python. If no newer nightly is out, it doesn''t reinstall.'
    }
}

Install-FuncNightly -AddAlias $AddAlias.IsPresent -Python $Python.IsPresent
