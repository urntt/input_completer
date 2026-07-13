[CmdletBinding()]
param(
    [string]$SetupPath,
    [string]$PreviousSetupPath,
    [string]$InstallDirectory,
    [switch]$AllowPurgeCurrentUserData
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$artifacts = [IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts'))
if (-not $SetupPath) {
    $SetupPath = Join-Path $artifacts 'release\InputCompleter-0.1.0-beta.2-win-x64-setup.exe'
}
if (-not $InstallDirectory) {
    $InstallDirectory = Join-Path $artifacts 'install-smoke'
}

$setup = [IO.Path]::GetFullPath($SetupPath)
$previousSetup = if ($PreviousSetupPath) { [IO.Path]::GetFullPath($PreviousSetupPath) } else { $null }
$install = [IO.Path]::GetFullPath($InstallDirectory)
if (-not (Test-Path -LiteralPath $setup)) { throw "Setup executable not found: $setup" }
if ($previousSetup -and -not (Test-Path -LiteralPath $previousSetup)) { throw "Previous setup executable not found: $previousSetup" }
if (-not $install.StartsWith("$($artifacts.TrimEnd('\'))\", [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The smoke install directory must be inside artifacts.'
}

function Invoke-CheckedProcess([string]$FilePath, [string[]]$Arguments) {
    $process = Start-Process -FilePath $FilePath -ArgumentList $Arguments -Wait -PassThru -WindowStyle Hidden
    if ($process.ExitCode -ne 0) {
        throw "Process failed with exit code $($process.ExitCode): $FilePath"
    }
}

function Install-SmokeCopy([string]$Installer, [bool]$RequireBeta2) {
    Invoke-CheckedProcess $Installer @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=$install")
    $app = Join-Path $install 'InputCompleter.App.exe'
    $uninstaller = Join-Path $install 'unins000.exe'
    if (-not (Test-Path -LiteralPath $app)) { throw 'The installed application executable is missing.' }
    if (-not (Test-Path -LiteralPath $uninstaller)) { throw 'The uninstaller is missing.' }
    if ($RequireBeta2 -and (Get-Item -LiteralPath $app).VersionInfo.ProductVersion -notlike '0.1.0-beta.2*') {
        throw 'The installed application version is not 0.1.0-beta.2.'
    }
    return $uninstaller
}

$sentinel = Join-Path $env:LOCALAPPDATA 'InputCompleter\installer-smoke-sentinel.txt'
if ($previousSetup) {
    $null = Install-SmokeCopy $previousSetup $false
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $sentinel) | Out-Null
    Set-Content -LiteralPath $sentinel -Value 'preserve-across-upgrade-and-ordinary-uninstall' -Encoding utf8
    $uninstaller = Install-SmokeCopy $setup $true
    if (-not (Test-Path -LiteralPath $sentinel)) { throw 'The beta.1 to beta.2 upgrade removed user data.' }
} else {
    $uninstaller = Install-SmokeCopy $setup $true
}

Invoke-CheckedProcess $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
if (Test-Path -LiteralPath (Join-Path $install 'InputCompleter.App.exe')) {
    throw 'Ordinary uninstall left the application executable behind.'
}
if ($previousSetup -and -not (Test-Path -LiteralPath $sentinel)) {
    throw 'Ordinary uninstall removed user data.'
}

if ($AllowPurgeCurrentUserData) {
    $uninstaller = Install-SmokeCopy $setup $true
    Invoke-CheckedProcess $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/PURGEUSERDATA')
    if (Test-Path -LiteralPath $sentinel) { throw 'Purge uninstall left user data behind.' }
}

Write-Host 'Installer smoke test passed.'
