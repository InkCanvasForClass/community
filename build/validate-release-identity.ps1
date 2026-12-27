param(
    [Parameter(Mandatory = $true)][string]$ExpectedTfm,
    [Parameter(Mandatory = $true)][string]$TagName,
    [Parameter(Mandatory = $true)][string]$ExpectedCommit,
    [string]$ProjectPath = "Ink Canvas/InkCanvasForClass.csproj",
    [string]$Repository = "origin"
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $ProjectPath)) {
    throw "Project file not found: $ProjectPath"
}

$projectContent = Get-Content -LiteralPath $ProjectPath -Raw
$tfmMatch = [regex]::Match($projectContent, "<TargetFramework>\s*([^<]+?)\s*</TargetFramework>")
if (-not $tfmMatch.Success) {
    throw "Cannot determine TargetFramework from $ProjectPath"
}

$actualTfm = $tfmMatch.Groups[1].Value
if ($actualTfm -ne $ExpectedTfm) {
    throw "Release identity mismatch: workflow expects '$ExpectedTfm' but $ProjectPath targets '$actualTfm'"
}

$tagRefs = & git ls-remote --tags $Repository "refs/tags/$TagName"
if ($LASTEXITCODE -ne 0) {
    throw "Failed to inspect remote tag '$TagName'"
}

if (-not [string]::IsNullOrWhiteSpace(($tagRefs -join ""))) {
    $peeledRefs = & git ls-remote --tags $Repository "refs/tags/$TagName^{}"
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to inspect peeled remote tag '$TagName'"
    }

    $selectedRef = if (-not [string]::IsNullOrWhiteSpace(($peeledRefs -join ""))) {
        ($peeledRefs | Select-Object -First 1)
    } else {
        ($tagRefs | Select-Object -First 1)
    }
    $remoteCommit = (($selectedRef.Trim() -split "\s+")[0]).ToLowerInvariant()
    $expected = $ExpectedCommit.Trim().ToLowerInvariant()

    if ($remoteCommit -ne $expected) {
        throw "Refusing release: tag '$TagName' points to $remoteCommit, but this build is $expected. Move or delete the stale tag before publishing."
    }

    Write-Host "Verified tag '$TagName' already points to build commit $remoteCommit"
}
else {
    Write-Host "Tag '$TagName' does not exist yet; publication will create it at $ExpectedCommit"
}

Write-Host "Release identity verified: $ProjectPath targets $actualTfm"
