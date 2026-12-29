# Puts the packages in out\release on GitHub as a draft, which only the owner can see. Needs the GitHub CLI and GH_TOKEN.
# Running it again replaces the draft. A release that is already published is never touched.
param([Parameter(Mandatory)][string]$Tag)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$releaseRoot = Join-Path $repoRoot 'out\release'
& (Join-Path $PSScriptRoot 'write-release-notes.ps1') -Tag $Tag

$version = $Tag.Substring(1)
$full = Join-Path $releaseRoot "FluentYTDL-$version-win-x64-full.zip"
$update = Join-Path $releaseRoot "FluentYTDL-$version-win-x64-update.zip"
$sums = Join-Path $releaseRoot 'SHA256SUMS.txt'
$manifest = Join-Path $releaseRoot 'update-manifest.json'
foreach ($line in Get-Content $sums) {
    $hash, $name = $line -split ' \*', 2
    if ((Get-FileHash (Join-Path $releaseRoot $name) -Algorithm SHA256).Hash -ne $hash) {
        throw "$name is not the file that was packed."
    }
}

$packed = Get-Content $manifest -Raw | ConvertFrom-Json
if ($packed.version -ne $version -or $packed.package.sha256 -ne (Get-FileHash $update -Algorithm SHA256).Hash) {
    throw 'The update manifest does not belong to these packages.'
}

$releases = gh release list --limit 100 --json tagName,isDraft
if ($LASTEXITCODE -ne 0) { throw 'The releases cannot be listed.' }
# Windows PowerShell hands on a JSON list as one object; the brackets take it apart.
$existing = @(($releases | ConvertFrom-Json) | Where-Object { $_.tagName -eq $Tag })
if ($existing | Where-Object { -not $_.isDraft }) {
    throw "$Tag is already published. Raise the version for another release."
}

foreach ($draft in $existing) {
    gh release delete $Tag --yes
    if ($LASTEXITCODE -ne 0) { throw 'The earlier draft cannot be deleted.' }
}

$options = @('--draft', '--verify-tag', '--title', "FluentYTDL $version", '--notes-file', (Join-Path $repoRoot 'out\release-notes.md'))
if ($version.Contains('-')) { $options += '--prerelease' }
gh release create $Tag $full $update $sums $manifest @options
if ($LASTEXITCODE -ne 0) { throw 'The draft was not created.' }
Write-Host "[create-release-draft] The draft of $Tag is ready. Publish it on GitHub."
