[CmdletBinding()]
param(
    [string]$Version = '0.1.0-beta.2',
    [string]$NumericVersion = '0.1.0.2',
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$releaseRoot = Join-Path $repoRoot 'artifacts\release'
$publishRoot = Join-Path $repoRoot 'artifacts\publish\win-x64'
$app = Join-Path $publishRoot 'InputCompleter.App.exe'
$portable = Join-Path $releaseRoot "InputCompleter-$Version-win-x64-portable.zip"
$setup = Join-Path $releaseRoot "InputCompleter-$Version-win-x64-setup.exe"
$sbom = Join-Path $releaseRoot "InputCompleter-$Version.cdx.json"
$hashFile = Join-Path $releaseRoot "InputCompleter-$Version-SHA256SUMS.txt"
$rootIcon = Join-Path $repoRoot 'icon.ico'
$wizardImage = Join-Path $repoRoot 'icon-256.png'
$appProject = Join-Path $repoRoot 'src\InputCompleter.App\InputCompleter.App.csproj'
$installerScript = Join-Path $repoRoot 'packaging\InputCompleter.iss'

foreach ($required in @($app, $portable, $sbom, $hashFile)) {
    if (-not (Test-Path -LiteralPath $required)) { throw "Missing release artifact: $required" }
}
if (-not $SkipInstaller -and -not (Test-Path -LiteralPath $setup)) { throw "Missing release installer: $setup" }

$iconBytes = [IO.File]::ReadAllBytes($rootIcon)
if ($iconBytes.Length -lt 6 -or [BitConverter]::ToUInt16($iconBytes, 0) -ne 0 -or [BitConverter]::ToUInt16($iconBytes, 2) -ne 1) {
    throw 'Root icon is not a valid ICO container.'
}
$iconCount = [BitConverter]::ToUInt16($iconBytes, 4)
$iconSizes = for ($index = 0; $index -lt $iconCount; $index++) {
    $offset = 6 + (16 * $index)
    $width = if ($iconBytes[$offset] -eq 0) { 256 } else { [int]$iconBytes[$offset] }
    $height = if ($iconBytes[$offset + 1] -eq 0) { 256 } else { [int]$iconBytes[$offset + 1] }
    "$width`x$height"
}
$requiredIconSizes = @('16x16', '24x24', '32x32', '48x48', '64x64', '128x128', '256x256')
if (@(Compare-Object $requiredIconSizes $iconSizes).Count -ne 0) {
    throw "Root icon sizes do not match the release contract: $($iconSizes -join ', ')"
}

Add-Type -AssemblyName System.Drawing
$decodedIcon = [Drawing.Icon]::new($rootIcon, 32, 32)
try {
    $decodedBitmap = $decodedIcon.ToBitmap()
    try {
        $opaquePixels = 0
        for ($y = 0; $y -lt $decodedBitmap.Height; $y++) {
            for ($x = 0; $x -lt $decodedBitmap.Width; $x++) {
                if ($decodedBitmap.GetPixel($x, $y).A -gt 0) { $opaquePixels++ }
            }
        }
        if ($opaquePixels -lt 64) { throw 'Windows decoded the 32px root icon as empty or corrupt.' }
    } finally { $decodedBitmap.Dispose() }
} finally { $decodedIcon.Dispose() }

$appProjectText = Get-Content -LiteralPath $appProject -Raw -Encoding utf8
$installerScriptText = Get-Content -LiteralPath $installerScript -Raw -Encoding utf8
if ($appProjectText -notmatch '<ApplicationIcon>\.\.\\\.\.\\icon\.ico</ApplicationIcon>') {
    throw 'The app executable is not bound to the root icon.'
}
if ($installerScriptText -notmatch 'SetupIconFile=\.\.\\icon\.ico' -or
    $installerScriptText -notmatch 'WizardSmallImageFile=\.\.\\icon-256\.png' -or
    $installerScriptText -notmatch 'UninstallDisplayIcon=\{app\}\\InputCompleter\.App\.exe') {
    throw 'Installer icon bindings do not match the release contract.'
}
if (-not (Test-Path -LiteralPath $wizardImage)) { throw 'Missing installer wizard image.' }

$appIcon = [Drawing.Icon]::ExtractAssociatedIcon($app)
if ($null -eq $appIcon) { throw 'Published app executable has no decodable icon resource.' }
$appIcon.Dispose()

$versionInfo = (Get-Item -LiteralPath $app).VersionInfo
if ($versionInfo.ProductVersion -notlike "$Version*") { throw "Unexpected app ProductVersion: $($versionInfo.ProductVersion)" }
if ($versionInfo.FileVersion -ne $NumericVersion) { throw "Unexpected app FileVersion: $($versionInfo.FileVersion)" }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($portable)
try {
    $entries = @($archive.Entries.FullName | ForEach-Object { $_.Replace('\', '/') })
    foreach ($requiredEntry in @('InputCompleter.App.exe', 'UiaBroker/InputCompleter.UiaBroker.exe', 'Runtime/llama-server.exe', 'docs/PRIVACY.md')) {
        if ($entries -notcontains $requiredEntry) { throw "Portable ZIP is missing $requiredEntry" }
    }
} finally {
    $archive.Dispose()
}

$bom = Get-Content -LiteralPath $sbom -Raw -Encoding utf8 | ConvertFrom-Json
if ($bom.bomFormat -ne 'CycloneDX' -or -not $bom.components -or $bom.components.Count -eq 0) {
    throw 'CycloneDX SBOM is invalid or empty.'
}

$expected = @{}
foreach ($line in Get-Content -LiteralPath $hashFile -Encoding utf8) {
    if ($line -notmatch '^([0-9a-f]{64})  (.+)$') { throw "Invalid SHA-256 manifest line: $line" }
    $expected[$Matches[2]] = $Matches[1]
}
$releaseFiles = @(Get-ChildItem -LiteralPath $releaseRoot -File | Where-Object FullName -ne $hashFile)
if ($expected.Count -ne $releaseFiles.Count) { throw 'SHA-256 manifest does not cover every release file exactly once.' }
foreach ($file in $releaseFiles) {
    $actual = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expected[$file.Name] -ne $actual) { throw "SHA-256 mismatch: $($file.Name)" }
}

if (-not $SkipInstaller) {
    $setupIcon = [Drawing.Icon]::ExtractAssociatedIcon($setup)
    if ($null -eq $setupIcon) { throw 'Installer executable has no decodable icon resource.' }
    $setupIcon.Dispose()
    $signature = Get-AuthenticodeSignature -FilePath $setup
    if ($signature.Status -ne 'NotSigned') { throw "Unsigned beta installer has unexpected signature status: $($signature.Status)" }
}

Write-Host 'Release verification passed.'
