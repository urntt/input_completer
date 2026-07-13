[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$dependencies = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'eng\dependencies.json') | ConvertFrom-Json
$globalJson = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'global.json') | ConvertFrom-Json
$modelManifest = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'src\InputCompleter.Providers\Models\model-manifest.json') | ConvertFrom-Json
$defaultModel = @($modelManifest.models) | Where-Object { $_.repository -eq $dependencies.defaultModel.id } | Select-Object -First 1

if ($globalJson.sdk.version -ne $dependencies.dotnetSdk.version) {
    throw 'global.json and eng/dependencies.json disagree on the .NET SDK version.'
}
if (-not $defaultModel) { throw 'The default model is missing from the embedded model manifest.' }

$modelChecks = [ordered]@{
    revision = $dependencies.defaultModel.revision
    fileName = $dependencies.defaultModel.fileName
    length = $dependencies.defaultModel.size
    sha256 = $dependencies.defaultModel.sha256
    license = $dependencies.defaultModel.license
}
foreach ($check in $modelChecks.GetEnumerator()) {
    if ([string]$defaultModel.($check.Key) -ne [string]$check.Value) {
        throw "Model manifest field '$($check.Key)' disagrees with eng/dependencies.json."
    }
}

$workerSource = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'src\InputCompleter.Providers\Workers\LlamaCppWorker.cs')
if ($workerSource -notmatch 'SupportedLlamaCppBuild\s*=\s*"([^"]+)"' -or $Matches[1] -ne $dependencies.llamaCpp.tag) {
    throw 'LlamaCppWorker.SupportedLlamaCppBuild disagrees with eng/dependencies.json.'
}

$appProject = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'src\InputCompleter.App\InputCompleter.App.csproj')
if ($appProject.IndexOf("llama-$($dependencies.llamaCpp.tag)", [StringComparison]::Ordinal) -lt 0) {
    throw 'The App runtime content path disagrees with eng/dependencies.json.'
}

$innoInstaller = Join-Path $repoRoot ".tools\innosetup-$($dependencies.innoSetup.version).exe"
if (Test-Path -LiteralPath $innoInstaller) {
    $actualHash = (Get-FileHash -LiteralPath $innoInstaller -Algorithm SHA256).Hash
    if ($actualHash -ne $dependencies.innoSetup.installerSha256) {
        throw 'The Inno Setup installer SHA-256 does not match eng/dependencies.json.'
    }

    $signature = Get-AuthenticodeSignature -FilePath $innoInstaller
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -ne $dependencies.innoSetup.signerSubject) {
        throw 'The Inno Setup installer Authenticode signature is not the pinned valid signer.'
    }
}

Write-Host 'Dependency manifests are consistent.'
