[CmdletBinding()]
param([Parameter(Mandatory)][string]$Version)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$dependencies = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'eng\dependencies.json') | ConvertFrom-Json
$sbomRoot = Join-Path $repoRoot 'artifacts\sbom'
New-Item -ItemType Directory -Force -Path $sbomRoot | Out-Null

$packages = Get-ChildItem -Path $repoRoot -Recurse -Filter packages.lock.json -File -ErrorAction SilentlyContinue | ForEach-Object {
    $lock = Get-Content -Raw -LiteralPath $_.FullName | ConvertFrom-Json
    foreach ($framework in $lock.dependencies.PSObject.Properties) {
        foreach ($dependency in $framework.Value.PSObject.Properties) {
            if ($dependency.Value.type -eq 'Project' -or
                -not $dependency.Value.PSObject.Properties['resolved']) {
                continue
            }

            [ordered]@{
                type = 'library'
                name = $dependency.Name
                version = [string]$dependency.Value.resolved
                scope = if ($dependency.Value.type -eq 'Direct') { 'required' } else { 'optional' }
            }
        }
    }
} | Group-Object { "$($_.name)|$($_.version)" } | ForEach-Object { $_.Group[0] }

$bom = [ordered]@{
    bomFormat = 'CycloneDX'
    specVersion = '1.6'
    serialNumber = "urn:uuid:$([guid]::NewGuid())"
    version = 1
    metadata = [ordered]@{
        timestamp = [DateTime]::UtcNow.ToString('o')
        component = [ordered]@{ type = 'application'; name = 'Input Completer'; version = $Version }
    }
    components = @($packages) + @(
        [ordered]@{ type = 'framework'; name = '.NET'; version = [string]$dependencies.dotnetSdk.runtimeVersion; licenses = @([ordered]@{ license = [ordered]@{ name = 'MIT' } }) },
        [ordered]@{ type = 'application'; name = 'llama.cpp'; version = [string]$dependencies.llamaCpp.tag; licenses = @([ordered]@{ license = [ordered]@{ name = [string]$dependencies.llamaCpp.license } }) },
        [ordered]@{ type = 'machine-learning-model'; name = [string]$dependencies.defaultModel.id; version = [string]$dependencies.defaultModel.revision; licenses = @([ordered]@{ license = [ordered]@{ name = [string]$dependencies.defaultModel.license } }) }
    )
}

$json = $bom | ConvertTo-Json -Depth 12
[IO.File]::WriteAllText((Join-Path $sbomRoot 'InputCompleter.cdx.json'), $json, [Text.UTF8Encoding]::new($false))
