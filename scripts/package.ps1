[CmdletBinding()]
param(
    [string]$Version = '0.1.0-beta.2',
    [string]$InnoCompiler,
    [switch]$GenerateUpgradeFixture,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $repoRoot '.tools\dotnet\dotnet.exe'
$artifacts = Join-Path $repoRoot 'artifacts'
$publishRoot = Join-Path $artifacts 'publish\win-x64'
$releaseRoot = Join-Path $artifacts 'release'

$versionCore = ($Version -split '[-+]')[0]
$versionSegments = @($versionCore -split '\.')
if ($versionSegments.Count -lt 3 -or $versionSegments.Count -gt 4 -or
    @($versionSegments | Where-Object { $_ -notmatch '^\d+$' }).Count -ne 0) {
    throw "Version '$Version' does not contain a valid numeric core."
}

while ($versionSegments.Count -lt 4) { $versionSegments += '0' }
if ($Version -match '-beta\.(\d+)') { $versionSegments[3] = $Matches[1] }
$numericVersion = $versionSegments -join '.'

& (Join-Path $PSScriptRoot 'build.ps1') -Configuration Release
& (Join-Path $PSScriptRoot 'test.ps1') -Configuration Release -SkipBuild

if (Test-Path $publishRoot) { Remove-Item -LiteralPath $publishRoot -Recurse -Force }
if (Test-Path $releaseRoot) { Remove-Item -LiteralPath $releaseRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $publishRoot,$releaseRoot | Out-Null

& $dotnet publish (Join-Path $repoRoot 'src\InputCompleter.App\InputCompleter.App.csproj') --configuration Release --runtime win-x64 --self-contained true -p:PublishTrimmed=false -p:Version=$Version -p:FileVersion=$numericVersion -p:AssemblyVersion=0.1.0.0 --output $publishRoot
if ($LASTEXITCODE -ne 0) { throw 'App publish failed.' }

$brokerOutput = Join-Path $publishRoot 'UiaBroker'
& $dotnet publish (Join-Path $repoRoot 'src\InputCompleter.UiaBroker\InputCompleter.UiaBroker.csproj') --configuration Release --runtime win-x64 --self-contained true -p:PublishTrimmed=false -p:Version=$Version --output $brokerOutput
if ($LASTEXITCODE -ne 0) { throw 'UIA broker publish failed.' }

$portableName = "InputCompleter-$Version-win-x64-portable.zip"
$portablePath = Join-Path $releaseRoot $portableName
if (Test-Path $portablePath) { Remove-Item -LiteralPath $portablePath -Force }
Compress-Archive -Path (Join-Path $publishRoot '*') -DestinationPath $portablePath -CompressionLevel Optimal

& (Join-Path $PSScriptRoot 'generate-sbom.ps1') -Version $Version
$sbomSource = Join-Path $artifacts 'sbom\InputCompleter.cdx.json'
Copy-Item -LiteralPath $sbomSource -Destination (Join-Path $releaseRoot "InputCompleter-$Version.cdx.json")
Copy-Item -LiteralPath (Join-Path $repoRoot 'docs\THIRD_PARTY_NOTICES.md') -Destination (Join-Path $releaseRoot "InputCompleter-$Version-THIRD_PARTY_NOTICES.md")

if (-not $InnoCompiler -and -not $SkipInstaller) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $InnoCompiler = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if (-not $SkipInstaller -and $InnoCompiler -and (Test-Path $InnoCompiler)) {
    if ($GenerateUpgradeFixture) {
        $fixtureRoot = Join-Path $artifacts 'installer-fixtures'
        New-Item -ItemType Directory -Force -Path $fixtureRoot | Out-Null
        & $InnoCompiler '/DAppVersion=0.1.0-beta.1' '/DAppNumericVersion=0.1.0.1' (Join-Path $repoRoot 'packaging\InputCompleter.iss')
        if ($LASTEXITCODE -ne 0) { throw 'Inno Setup beta.1 upgrade fixture compilation failed.' }
        Move-Item -LiteralPath (Join-Path $releaseRoot 'InputCompleter-0.1.0-beta.1-win-x64-setup.exe') -Destination (Join-Path $fixtureRoot 'InputCompleter-0.1.0-beta.1-win-x64-setup.exe') -Force
    }

    & $InnoCompiler "/DAppVersion=$Version" "/DAppNumericVersion=$numericVersion" (Join-Path $repoRoot 'packaging\InputCompleter.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
} elseif (-not $SkipInstaller) {
    throw 'Inno Setup 6 was not found. Install it, pass -InnoCompiler, or explicitly use -SkipInstaller for a non-release package.'
}

$hashFile = Join-Path $releaseRoot "InputCompleter-$Version-SHA256SUMS.txt"
$lines = Get-ChildItem -LiteralPath $releaseRoot -File | Where-Object { $_.FullName -ne $hashFile } | Sort-Object Name | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($_.Name)"
}
[IO.File]::WriteAllLines($hashFile, $lines, [Text.UTF8Encoding]::new($false))

& (Join-Path $PSScriptRoot 'verify-release.ps1') -Version $Version -NumericVersion $numericVersion -SkipInstaller:$SkipInstaller

Write-Host "Release artifacts: $releaseRoot"
