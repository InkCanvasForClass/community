param(
    [Parameter(Mandatory = $true)][string]$ExpectedTfm,
    [Parameter(Mandatory = $true)][string]$ExpectedRuntimeTarget,
    [Parameter(Mandatory = $true)][string]$ExpectedVersion,
    [Parameter(Mandatory = $true)][string]$AppDir,
    [switch]$SingleFileBundle
)

$ErrorActionPreference = "Stop"

$exePath = Join-Path $AppDir "InkCanvasForClass.exe"
$dllPath = Join-Path $AppDir "InkCanvasForClass.dll"
$runtimeConfigPath = Join-Path $AppDir "InkCanvasForClass.runtimeconfig.json"
$depsPath = Join-Path $AppDir "InkCanvasForClass.deps.json"

$requiredPaths = if ($SingleFileBundle) {
    @($exePath)
} else {
    @($exePath, $dllPath, $runtimeConfigPath, $depsPath)
}

foreach ($path in $requiredPaths) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Release artifact missing: $path"
    }
}

$actualTfm = "<embedded in single-file bundle>"
if (Test-Path -LiteralPath $runtimeConfigPath) {
    $runtimeConfig = Get-Content -LiteralPath $runtimeConfigPath -Raw | ConvertFrom-Json
    $actualTfm = [string]$runtimeConfig.runtimeOptions.tfm
    if ($actualTfm -ne $ExpectedTfm) {
        throw "Release artifact TFM mismatch: expected '$ExpectedTfm', got '$actualTfm'"
    }
}

$runtimeTarget = "<embedded in single-file bundle>"
if (Test-Path -LiteralPath $depsPath) {
    $deps = Get-Content -LiteralPath $depsPath -Raw | ConvertFrom-Json
    $runtimeTarget = [string]$deps.runtimeTarget.name
    if ($runtimeTarget -notlike "$ExpectedRuntimeTarget*") {
        throw "Release artifact runtimeTarget mismatch: expected prefix '$ExpectedRuntimeTarget', got '$runtimeTarget'"
    }
}

$versionPattern = "^$([regex]::Escape($ExpectedVersion))(\.|[^0-9]|$)"
$versionedPaths = @($exePath)
if (Test-Path -LiteralPath $dllPath) {
    $versionedPaths += $dllPath
}
foreach ($path in $versionedPaths) {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
    if ($info.FileVersion -notmatch $versionPattern) {
        throw "Release artifact version mismatch for ${path}: expected '$ExpectedVersion', got '$($info.FileVersion)'"
    }
    if ($info.ProductVersion -notmatch $versionPattern) {
        throw "Release artifact product version mismatch for ${path}: expected '$ExpectedVersion', got '$($info.ProductVersion)'"
    }
}

Write-Host "Verified release artifacts in $AppDir"
Write-Host "  TFM: $actualTfm"
Write-Host "  runtimeTarget: $runtimeTarget"
Write-Host "  version: $ExpectedVersion"
