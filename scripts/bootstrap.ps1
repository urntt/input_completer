[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$dependencies = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'eng\dependencies.json') | ConvertFrom-Json
$toolsRoot = Join-Path $repoRoot '.tools'
$dotnetRoot = Join-Path $toolsRoot 'dotnet'
$dotnetExe = Join-Path $dotnetRoot 'dotnet.exe'
$sdkVersion = [string]$dependencies.dotnetSdk.version
$archiveName = "dotnet-sdk-$sdkVersion-win-x64.zip"
$archivePath = Join-Path $toolsRoot $archiveName
$downloadUrl = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$sdkVersion/$archiveName"
$expectedSha512 = [string]$dependencies.dotnetSdk.sha512

$dotnetReady = $false
if (Test-Path $dotnetExe) {
    $installedVersion = & $dotnetExe --version
    if ($installedVersion -eq $sdkVersion) {
        Write-Host ".NET SDK $sdkVersion is ready at $dotnetRoot"
        $dotnetReady = $true
    }
}

New-Item -ItemType Directory -Force -Path $toolsRoot | Out-Null

if (-not $dotnetReady) {
    $needsDownload = $true
    if (Test-Path $archivePath) {
        $actualHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA512).Hash.ToLowerInvariant()
        $needsDownload = $actualHash -ne $expectedSha512
    }

    if ($needsDownload) {
        Write-Host "Downloading .NET SDK $sdkVersion..."
        & curl.exe -L --fail --retry 3 $downloadUrl -o $archivePath
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to download .NET SDK from $downloadUrl"
        }
    }

    $archiveHash = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA512).Hash.ToLowerInvariant()
    if ($archiveHash -ne $expectedSha512) {
        throw "The .NET SDK archive hash is invalid. Expected $expectedSha512, got $archiveHash."
    }

    if (Test-Path $dotnetRoot) {
        Remove-Item -LiteralPath $dotnetRoot -Recurse -Force
    }

    Expand-Archive -LiteralPath $archivePath -DestinationPath $dotnetRoot -Force
    $installedVersion = & $dotnetExe --version
    if ($installedVersion -ne $sdkVersion) {
        throw "Expected .NET SDK $sdkVersion, got $installedVersion."
    }

    Write-Host ".NET SDK $sdkVersion installed at $dotnetRoot"
}

$llamaTag = [string]$dependencies.llamaCpp.tag
$llamaArchiveName = [string]$dependencies.llamaCpp.asset
$llamaArchive = Join-Path $toolsRoot $llamaArchiveName
$llamaRoot = Join-Path $toolsRoot "llama-$llamaTag"
$llamaServer = Join-Path $llamaRoot 'llama-server.exe'
$llamaUrl = "https://github.com/ggml-org/llama.cpp/releases/download/$llamaTag/$llamaArchiveName"
$llamaSha256 = [string]$dependencies.llamaCpp.sha256
$llamaFilesManifest = Join-Path $repoRoot 'eng\llama-b9966-files.sha256'

$llamaRuntimeValid = Test-Path $llamaFilesManifest
if ($llamaRuntimeValid) {
    foreach ($line in Get-Content -LiteralPath $llamaFilesManifest) {
        if ($line -notmatch '^([0-9a-f]{64})  (.+)$') {
            throw "Invalid llama.cpp file manifest line: $line"
        }

        $runtimeFile = Join-Path $llamaRoot $Matches[2]
        if (-not (Test-Path $runtimeFile) -or
            (Get-FileHash -LiteralPath $runtimeFile -Algorithm SHA256).Hash.ToLowerInvariant() -ne $Matches[1]) {
            $llamaRuntimeValid = $false
            break
        }
    }
}

if (-not $llamaRuntimeValid) {
    $downloadLlama = $true
    if (Test-Path $llamaArchive) {
        $downloadLlama = (Get-FileHash -LiteralPath $llamaArchive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $llamaSha256
    }

    if ($downloadLlama) {
        Write-Host "Downloading llama.cpp $llamaTag CPU runtime..."
        & curl.exe -L --fail --retry 3 -C - $llamaUrl -o $llamaArchive
        if ($LASTEXITCODE -ne 0) { throw "Failed to download llama.cpp from $llamaUrl" }
    }

    $actualLlamaHash = (Get-FileHash -LiteralPath $llamaArchive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualLlamaHash -ne $llamaSha256) {
        throw "The llama.cpp archive hash is invalid. Expected $llamaSha256, got $actualLlamaHash."
    }

    if (Test-Path $llamaRoot) { Remove-Item -LiteralPath $llamaRoot -Recurse -Force }
    Expand-Archive -LiteralPath $llamaArchive -DestinationPath $llamaRoot -Force

    foreach ($line in Get-Content -LiteralPath $llamaFilesManifest) {
        if ($line -notmatch '^([0-9a-f]{64})  (.+)$') { throw "Invalid llama.cpp file manifest line: $line" }
        $runtimeFile = Join-Path $llamaRoot $Matches[2]
        if (-not (Test-Path $runtimeFile) -or
            (Get-FileHash -LiteralPath $runtimeFile -Algorithm SHA256).Hash.ToLowerInvariant() -ne $Matches[1]) {
            throw "llama.cpp extracted file verification failed: $($Matches[2])"
        }
    }
}

if (-not (Test-Path $llamaServer)) {
    throw "llama.cpp runtime extraction did not produce $llamaServer"
}

Write-Host "llama.cpp $llamaTag is ready at $llamaRoot"
