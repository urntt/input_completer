[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
& (Join-Path $PSScriptRoot 'verify-dependencies.ps1')
& (Join-Path $PSScriptRoot 'bootstrap.ps1')
$dotnet = Join-Path $repoRoot '.tools\dotnet\dotnet.exe'
$solution = Join-Path $repoRoot 'InputCompleter.slnx'

& $dotnet restore $solution
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed.' }

& $dotnet format $solution --verify-no-changes --no-restore
if ($LASTEXITCODE -ne 0) { throw 'dotnet format verification failed.' }

& $dotnet build $solution --configuration $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }
