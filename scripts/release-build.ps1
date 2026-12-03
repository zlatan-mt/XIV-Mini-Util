[CmdletBinding()]
param(
    [string]$DalamudHome = $env:DALAMUD_HOME
)

$ErrorActionPreference = 'Stop'

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $root 'projects\XIV-Mini-Util\XivMiniUtil.csproj'
$releaseRoot = Join-Path $root 'projects\XIV-Mini-Util\bin\Release'
$packageDirectory = Join-Path $releaseRoot 'XivMiniUtil'
$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$stage = [System.IO.Path]::GetFullPath((Join-Path $tempRoot ("xmu-release-" + [guid]::NewGuid().ToString('N'))))
if ([System.IO.Path]::GetDirectoryName($stage).TrimEnd('\', '/') -ne $tempRoot.TrimEnd('\', '/')) {
    throw "Release staging path escaped the temporary directory: $stage"
}
$null = New-Item -ItemType Directory -Path $stage

$previousDalamudHome = $env:DALAMUD_HOME
try {
    if (-not [string]::IsNullOrWhiteSpace($DalamudHome)) {
        $env:DALAMUD_HOME = $DalamudHome
    }

    & dotnet build $project -c Release -o $stage -p:DevPluginOutputDir=
    if ($LASTEXITCODE -ne 0) {
        throw "Release build failed with exit code $LASTEXITCODE"
    }

    $manifest = Join-Path $stage 'XivMiniUtil.json'
    $package = Join-Path $stage 'XivMiniUtil\latest.zip'
    foreach ($artifact in @($manifest, $package)) {
        if (-not (Test-Path -LiteralPath $artifact -PathType Leaf)) {
            throw "Release artifact was not generated: $artifact"
        }
    }

    $null = New-Item -ItemType Directory -Path $packageDirectory -Force
    Copy-Item -LiteralPath $manifest -Destination (Join-Path $releaseRoot 'XivMiniUtil.json')
    Copy-Item -LiteralPath $package -Destination (Join-Path $packageDirectory 'latest.zip')
    $distributionZipPath = Join-Path $root 'XivMiniUtil.zip'
    Copy-Item -LiteralPath $package -Destination $distributionZipPath
    Write-Host "Created: $distributionZipPath"
}
finally {
    $env:DALAMUD_HOME = $previousDalamudHome
    Remove-Item -LiteralPath $stage -Force -Recurse
}
