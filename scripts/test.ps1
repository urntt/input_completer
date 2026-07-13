[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $repoRoot '.tools\dotnet\dotnet.exe'
$solution = Join-Path $repoRoot 'InputCompleter.slnx'

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build.ps1') -Configuration $Configuration
}

$results = Join-Path $repoRoot 'artifacts\test-results'
if (Test-Path $results) {
    $resolvedResults = [IO.Path]::GetFullPath($results)
    $resolvedArtifacts = [IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts'))
    if (-not $resolvedResults.StartsWith($resolvedArtifacts, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to clean a test results path outside artifacts.'
    }

    Remove-Item -LiteralPath $results -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $results | Out-Null

& $dotnet test $solution --configuration $Configuration --no-build --results-directory $results --collect 'XPlat Code Coverage' --logger 'trx'
if ($LASTEXITCODE -ne 0) { throw 'dotnet test failed.' }

$coreCoverage = Get-ChildItem -LiteralPath $results -Recurse -Filter 'coverage.cobertura.xml' -File | ForEach-Object {
    [xml]$report = Get-Content -LiteralPath $_.FullName
    foreach ($package in $report.coverage.packages.package) {
        if ($package.name -eq 'InputCompleter.Core') {
            [pscustomobject]@{
                File = $_.FullName
                LineRate = [double]::Parse([string]$package.'line-rate', [Globalization.CultureInfo]::InvariantCulture)
                BranchRate = [double]::Parse([string]$package.'branch-rate', [Globalization.CultureInfo]::InvariantCulture)
            }
        }
    }
} | Sort-Object LineRate,BranchRate -Descending | Select-Object -First 1

if (-not $coreCoverage) { throw 'Core coverage data was not produced.' }
if ($coreCoverage.LineRate -lt 0.80) {
    throw "Core line coverage $($coreCoverage.LineRate.ToString('P2')) is below the 80% release gate."
}
if ($coreCoverage.BranchRate -lt 0.75) {
    throw "Core branch coverage $($coreCoverage.BranchRate.ToString('P2')) is below the 75% release gate."
}

Write-Host "Core coverage: line $($coreCoverage.LineRate.ToString('P2')), branch $($coreCoverage.BranchRate.ToString('P2'))"
