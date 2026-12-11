[CmdletBinding()]
param(
    [ValidateRange(5, 1000)]
    [int] $Iterations = 30,
    [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$runtime = if ($IsWindows) { 'win' } elseif ($IsLinux) { 'linux' } elseif ($IsMacOS) { 'osx' } else {
    throw 'Unsupported OS.'
}
$architecture = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
if ($architecture -notin 'x64', 'arm64') {
    throw "Unsupported architecture '$architecture'."
}
$runtime += "-$architecture"
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $repo 'out/r2r-comparison'
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $OutputDirectory) {
    throw "Choose a new output directory; '$OutputDirectory' already exists."
}
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$workloads = Join-Path $OutputDirectory 'workloads'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("func-r2r-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$variants = [ordered]@{}

function Invoke-Cli([string] $Executable, [string[]] $CliArguments, [string] $Command) {
    $sampleRoot = Join-Path $scratch ([Guid]::NewGuid().ToString('N'))
    $cliHome = Join-Path $sampleRoot 'home'
    $project = Join-Path $sampleRoot 'project'
    New-Item -ItemType Directory -Path $cliHome, $project | Out-Null
    Set-Content -LiteralPath (Join-Path $cliHome '.version-check') -Value '0.0.0'
    $startInfo = [Diagnostics.ProcessStartInfo]::new($Executable)
    $startInfo.WorkingDirectory = $project
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardInput = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    foreach ($argument in $CliArguments) {
        $startInfo.ArgumentList.Add($argument)
    }
    $startInfo.Environment['FUNC_CLI_HOME'] = $cliHome
    $startInfo.Environment['FUNC_CLI_WORKLOADS_HOME'] = $workloads
    $startInfo.Environment['FUNC_CLI_TELEMETRY_OPTOUT'] = '1'
    $startInfo.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $startInfo.Environment['NO_COLOR'] = '1'
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    $started = $false
    try {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        if (-not $process.Start()) {
            throw "Could not launch '$Executable'."
        }
        $started = $true
        $process.StandardInput.Close()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw "Command '$Command' exceeded 30 seconds."
        }
        $output = $stdout.GetAwaiter().GetResult()
        $errorOutput = $stderr.GetAwaiter().GetResult()
        $watch.Stop()
        if ($process.ExitCode -ne 0) {
            throw "Command '$Command' exited with $($process.ExitCode).`n$output`n$errorOutput"
        }
        if ($Command -eq 'version' -and $output.Trim() -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$') {
            throw "Unexpected version output: $output"
        }
        if ($Command -eq 'init') {
            foreach ($file in 'host.json', 'function_app.py', 'requirements.txt', '.func/config.json') {
                if (-not (Test-Path -LiteralPath (Join-Path $project $file) -PathType Leaf)) {
                    throw "Init did not create '$file'.`n$output`n$errorOutput"
                }
            }
            $config = Get-Content -LiteralPath (Join-Path $project '.func/config.json') -Raw | ConvertFrom-Json
            if ($config.stack.runtime -ne 'python') {
                throw 'Init did not persist the expected Python stack.'
            }
        }
        return [pscustomobject]@{ milliseconds = $watch.Elapsed.TotalMilliseconds; output = $output.Trim() }
    }
    finally {
        if ($started -and -not $process.HasExited) {
            $process.Kill($true)
            $process.WaitForExit()
        }
        $process.Dispose()
        Remove-Item -LiteralPath $sampleRoot -Recurse -Force
    }
}

Push-Location $repo
try {
    foreach ($variant in 'baseline', 'ready-to-run') {
        $directory = Join-Path $OutputDirectory $variant
        $enabled = ($variant -eq 'ready-to-run').ToString().ToLowerInvariant()
        dotnet publish src/Func/Func.csproj -c Release -r $runtime --self-contained true `
            -p:PublishSingleFile=true "-p:PublishReadyToRun=$enabled" -p:CI=true -o $directory -v minimal
        $executable = Join-Path $directory $(if ($IsWindows) { 'func.exe' } else { 'func' })
        $archivePath = Join-Path $OutputDirectory "$variant.zip"
        $archive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
        try {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, $executable, [IO.Path]::GetFileName($executable), [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
        finally {
            $archive.Dispose()
        }
        $variants[$variant] = [ordered]@{
            executable = $executable
            readyToRun = ($variant -eq 'ready-to-run')
            executableBytes = (Get-Item -LiteralPath $executable).Length
            zipBytes = (Get-Item -LiteralPath $archivePath).Length
            sha256 = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
        }
    }

    $packages = Join-Path $OutputDirectory 'packages'
    dotnet pack src/Workloads/Stacks/Python/Workloads.Python.csproj -c Release -p:CI=true -o $packages -v minimal
    $package = @(Get-ChildItem -LiteralPath $packages -Filter '*.nupkg')
    if ($package.Count -ne 1) {
        throw 'Expected exactly one Python workload package.'
    }
    Invoke-Cli $variants.baseline.executable @('workload', 'install', $package[0].FullName, '--allow-untrusted') 'install' | Out-Null

    $cases = [ordered]@{
        version = @('version')
        init = @('init', '--stack', 'python', '--language', 'python', '--name', 'PerfProject',
            '--allow-scripts', 'no', '--package-manager', 'pip')
    }
    $samples = [Collections.Generic.List[object]]::new()
    $firstRuns = [Collections.Generic.List[object]]::new()
    foreach ($command in $cases.Keys) {
        foreach ($variant in $variants.Keys) {
            $first = Invoke-Cli $variants[$variant].executable $cases[$command] $command
            $firstRuns.Add([pscustomobject]@{ command = $command; variant = $variant; milliseconds = $first.milliseconds })
            for ($warmup = 0; $warmup -lt 5; $warmup++) {
                Invoke-Cli $variants[$variant].executable $cases[$command] $command | Out-Null
            }
        }
        for ($iteration = 0; $iteration -lt $Iterations; $iteration++) {
            # Alternate the first variant to limit drift and ordering bias.
            $order = if ($iteration % 2 -eq 0) { @('baseline', 'ready-to-run') } else { @('ready-to-run', 'baseline') }
            foreach ($variant in $order) {
                $sample = Invoke-Cli $variants[$variant].executable $cases[$command] $command
                $samples.Add([pscustomobject]@{
                    command = $command; variant = $variant; iteration = $iteration
                    milliseconds = $sample.milliseconds; output = $sample.output
                })
            }
        }
    }
    $versions = @($samples | Where-Object command -EQ 'version' | ForEach-Object output | Sort-Object -Unique)
    if ($versions.Count -ne 1) {
        throw 'Baseline and ReadyToRun must report the same CLI version.'
    }
    $summary = foreach ($command in $cases.Keys) {
        foreach ($variant in $variants.Keys) {
            $values = @($samples | Where-Object { $_.command -eq $command -and $_.variant -eq $variant } |
                ForEach-Object milliseconds | Sort-Object)
            $mean = ($values | Measure-Object -Average).Average
            $squaredDeviations = ($values | ForEach-Object { [Math]::Pow($_ - $mean, 2) } | Measure-Object -Sum).Sum
            $middle = [int][Math]::Floor($values.Count / 2)
            $median = if ($values.Count % 2) { $values[$middle] } else { ($values[$middle - 1] + $values[$middle]) / 2 }
            [pscustomobject]@{
                command = $command; variant = $variant; count = $values.Count; meanMs = $mean
                medianMs = $median; standardDeviationMs = [Math]::Sqrt($squaredDeviations / ($values.Count - 1))
                p95Ms = $values[[int][Math]::Ceiling($values.Count * 0.95) - 1]
            }
        }
    }
    $result = [ordered]@{
        timestampUtc = [DateTime]::UtcNow.ToString('o')
        commit = (git rev-parse HEAD)
        workingTreeDiff = (git --no-pager diff HEAD | Out-String)
        runtime = $runtime
        configuration = 'Release'
        selfContained = $true
        singleFile = $true
        sdk = (dotnet --version)
        scriptSha256 = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash
        os = [Runtime.InteropServices.RuntimeInformation]::OSDescription
        processor = $env:PROCESSOR_IDENTIFIER
        measurement = 'Fresh process and CLI home per invocation; warm OS filesystem cache; redirected I/O; telemetry off; seeded update cache; shared Python workload; pip template without restore; 5 warmups; alternating pairs.'
        commands = $cases
        workloadSha256 = (Get-FileHash -LiteralPath $package[0].FullName -Algorithm SHA256).Hash
        variants = $variants
        firstRuns = $firstRuns
        summary = @($summary)
        samples = $samples
    }
    $result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'comparison.json')
    $summary | Format-Table command, variant, count, meanMs, medianMs, standardDeviationMs, p95Ms
    Write-Host "Sizes and raw samples: $(Join-Path $OutputDirectory 'comparison.json')"
}
finally {
    Pop-Location
    Remove-Item -LiteralPath $scratch -Recurse -Force
}
