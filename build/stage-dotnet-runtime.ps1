[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('x64', 'x86', 'arm64')]
    [string]$Architecture,

    [Parameter(Mandatory = $true)]
    [string]$OutputZip,

    [string]$RuntimeVersion = "",

    [string]$WorkRoot = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

$architecture = $Architecture.ToLowerInvariant()
if ([string]::IsNullOrWhiteSpace($RuntimeVersion)) {
    $versions = @()
    foreach ($line in (& dotnet --list-runtimes)) {
        if ($line -match '^Microsoft\.WindowsDesktop\.App\s+(\d+\.\d+\.\d+)\s') {
            $text = $Matches[1]
            $version = [version]$text
            if ($version.Major -eq 10) {
                $versions += [pscustomobject]@{ Text = $text; Version = $version }
            }
        }
    }
    $selected = $versions | Sort-Object Version -Descending | Select-Object -First 1
    if ($null -eq $selected) {
        throw "No .NET 10 WindowsDesktop runtime was found by 'dotnet --list-runtimes'."
    }
    $RuntimeVersion = $selected.Text
}

$tempRoot = if ([string]::IsNullOrWhiteSpace($WorkRoot)) {
    Join-Path ([IO.Path]::GetTempPath()) ("icc-runtime-" + [Guid]::NewGuid().ToString("N"))
} else {
    [IO.Path]::GetFullPath($WorkRoot)
}
$extractRoot = Join-Path $tempRoot "extract"
New-Item -ItemType Directory -Force -Path $extractRoot | Out-Null

function Invoke-RuntimeDownload {
    param([string]$Uri, [string]$Path)
    & curl.exe --fail --location --silent --show-error --retry 3 --retry-delay 2 --output $Path $Uri
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to download $Uri"
    }
    $file = Get-Item -LiteralPath $Path
    if ($file.Length -lt 1MB) {
        throw "Downloaded file is unexpectedly small: $Path ($($file.Length) bytes)"
    }
}

try {
    $base = "https://builds.dotnet.microsoft.com/dotnet"
    $desktopZip = Join-Path $tempRoot "windowsdesktop-runtime-$RuntimeVersion-win-$architecture.zip"
    $runtimeZip = Join-Path $tempRoot "dotnet-runtime-$RuntimeVersion-win-$architecture.zip"
    Invoke-RuntimeDownload `
        -Uri "$base/WindowsDesktop/$RuntimeVersion/windowsdesktop-runtime-$RuntimeVersion-win-$architecture.zip" `
        -Path $desktopZip
    Invoke-RuntimeDownload `
        -Uri "$base/Runtime/$RuntimeVersion/dotnet-runtime-$RuntimeVersion-win-$architecture.zip" `
        -Path $runtimeZip

    [System.IO.Compression.ZipFile]::ExtractToDirectory($desktopZip, $extractRoot)

    $runtimeArchive = [System.IO.Compression.ZipFile]::OpenRead($runtimeZip)
    try {
        foreach ($entry in $runtimeArchive.Entries) {
            $name = $entry.FullName.Replace('\', '/')
            if ([string]::IsNullOrWhiteSpace($name)) {
                continue
            }
            $target = Join-Path $extractRoot ($name.Replace('/', '\'))
            if ($name.EndsWith('/')) {
                New-Item -ItemType Directory -Force -Path $target | Out-Null
                continue
            }
            $parent = Split-Path -Parent $target
            if ($parent) {
                New-Item -ItemType Directory -Force -Path $parent | Out-Null
            }
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    } finally {
        $runtimeArchive.Dispose()
    }

    $required = @(
        "host\fxr\$RuntimeVersion\hostfxr.dll",
        "shared\Microsoft.NETCore.App\$RuntimeVersion\coreclr.dll",
        "shared\Microsoft.WindowsDesktop.App\$RuntimeVersion\PresentationFramework.dll"
    )
    foreach ($relative in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $extractRoot $relative))) {
            throw "Runtime archive is incomplete: missing $relative"
        }
    }

    $outputFull = [IO.Path]::GetFullPath($OutputZip)
    $outputDirectory = Split-Path -Parent $outputFull
    if ($outputDirectory) {
        New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
    }
    if (Test-Path -LiteralPath $outputFull) {
        Remove-Item -LiteralPath $outputFull -Force
    }
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $extractRoot,
        $outputFull,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)
    $output = Get-Item -LiteralPath $outputFull
    Write-Host "Staged .NET runtime $RuntimeVersion ($architecture): $outputFull ($($output.Length) bytes)"
} finally {
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force
    }
}
