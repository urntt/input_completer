[CmdletBinding()]
param(
    [ValidateSet('Hook', 'Models', 'Report')]
    [string]$Mode = 'Hook',
    [ValidateRange(100000, 100000000)]
    [int]$Events = 100000,
    [string]$ModelConfig,
    [string]$CasesPath,
    [string]$RunDirectory,
    [string]$RatingsPath,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $repoRoot '.tools\dotnet\dotnet.exe'
$project = Join-Path $repoRoot 'tools\InputCompleter.Benchmarks\InputCompleter.Benchmarks.csproj'

if (-not (Test-Path $dotnet)) {
    & (Join-Path $PSScriptRoot 'bootstrap.ps1')
}

$benchmarkArguments = @('run', '--project', $project, '--configuration', 'Release', '--no-restore', '--')
switch ($Mode) {
    'Hook' {
        $benchmarkArguments += @('hook', '--events', $Events.ToString([Globalization.CultureInfo]::InvariantCulture))
        if ($OutputDirectory) { $benchmarkArguments += @('--output', $OutputDirectory) }
    }
    'Models' {
        if (-not $ModelConfig) { throw '-ModelConfig is required for Models mode.' }
        $benchmarkArguments += @('models', '--config', $ModelConfig)
        if ($CasesPath) { $benchmarkArguments += @('--cases', $CasesPath) }
        if ($OutputDirectory) { $benchmarkArguments += @('--output', $OutputDirectory) }
    }
    'Report' {
        if (-not $RunDirectory) { throw '-RunDirectory is required for Report mode.' }
        if (-not $RatingsPath) { throw '-RatingsPath is required for Report mode.' }
        $benchmarkArguments += @('report', '--run', $RunDirectory, '--ratings', $RatingsPath)
    }
}

& $dotnet @benchmarkArguments
exit $LASTEXITCODE
