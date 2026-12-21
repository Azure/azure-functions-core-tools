param(
    [Parameter(Mandatory)]
    [string] $BaseRef,

    [Parameter(Mandatory)]
    [string] $HeadRef
)

$ErrorActionPreference = 'Stop'

function Get-GitFileContent([string] $Ref, [string] $Path) {
    $content = & git show "${Ref}:$Path" 2>$null
    if ($LASTEXITCODE -ne 0) {
        throw "Could not read '$Path' from Git ref '$Ref'."
    }

    return $content -join "`n"
}

function Get-ApiEntries([string] $Ref, [string] $Path) {
    $content = Get-GitFileContent $Ref $Path
    return @($content -split "\r?\n" | Where-Object { $_ -and $_ -notmatch '^\s*#' })
}

function Get-ContractVersion([string] $Ref) {
    $content = Get-GitFileContent $Ref 'src/Abstractions/Directory.Version.props'
    if ($content -notmatch '<VersionPrefix>(?<version>\d+\.\d+\.\d+)</VersionPrefix>') {
        throw "Could not find a three-part Abstractions VersionPrefix in '$Ref'."
    }

    return [version] $Matches.version
}

$baseShipped = @(Get-ApiEntries $BaseRef 'src/Abstractions/PublicAPI.Shipped.txt')
if ($baseShipped.Count -eq 0) {
    Write-Host 'Skipping contract-version validation: the base revision has no shipped public API yet.'
    exit 0
}

$baseUnshipped = @(Get-ApiEntries $BaseRef 'src/Abstractions/PublicAPI.Unshipped.txt')
$currentShipped = @(Get-ApiEntries $HeadRef 'src/Abstractions/PublicAPI.Shipped.txt')
$currentUnshipped = @(Get-ApiEntries $HeadRef 'src/Abstractions/PublicAPI.Unshipped.txt')
$baseActiveShipped = @($baseShipped | Where-Object { -not $_.StartsWith('*REMOVED*', [StringComparison]::Ordinal) })
$currentActive = @(
    $currentShipped | Where-Object { -not $_.StartsWith('*REMOVED*', [StringComparison]::Ordinal) }
    $currentUnshipped | Where-Object { -not $_.StartsWith('*REMOVED*', [StringComparison]::Ordinal) }
)
$baseActiveSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$currentActiveSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$baseActiveShipped | ForEach-Object { $null = $baseActiveSet.Add($_) }
$baseUnshipped |
    Where-Object { -not $_.StartsWith('*REMOVED*', [StringComparison]::Ordinal) } |
    ForEach-Object { $null = $baseActiveSet.Add($_) }
$currentActive | ForEach-Object { $null = $currentActiveSet.Add($_) }

$baseVersion = Get-ContractVersion $BaseRef
$currentVersion = Get-ContractVersion $HeadRef
if ($currentVersion -lt $baseVersion) {
    throw "The Abstractions contract version must not decrease ($baseVersion -> $currentVersion)."
}

$added = @($currentActive | Where-Object { -not $baseActiveSet.Contains($_) })
$removedShipped = @($baseActiveShipped | Where-Object { -not $currentActiveSet.Contains($_) })
if ($added.Count -eq 0 -and $removedShipped.Count -eq 0) {
    Write-Host 'No public API surface changes detected.'
    exit 0
}

$isBreaking = $removedShipped.Count -gt 0
$versionIsValid = if ($isBreaking) {
    $currentVersion.Major -gt $baseVersion.Major
}
else {
    $currentVersion.Major -gt $baseVersion.Major -or
        ($currentVersion.Major -eq $baseVersion.Major -and $currentVersion.Minor -gt $baseVersion.Minor)
}

if (-not $versionIsValid) {
    $changeType = if ($isBreaking) { 'breaking public API changes' } else { 'additive public API changes' }
    $requiredBump = if ($isBreaking) { 'a major' } else { 'a major or minor' }
    throw "Detected $changeType, but the Abstractions contract version did not receive $requiredBump version bump ($baseVersion -> $currentVersion)."
}

Write-Host "Validated public API change against contract version $baseVersion -> $currentVersion."
