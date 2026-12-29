# Checks that a tag belongs to this version and writes the text of its release to out\release-notes.md: the section of
# CHANGELOG.md, then what people who download it by hand need to know. The program shows only the first part.
param([Parameter(Mandatory)][string]$Tag)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$version = ([xml](Get-Content (Join-Path $repoRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ($Tag -ne "v$version") {
    throw "The tag is $Tag, but the version in Directory.Build.props is $version. The tag has to be v$version."
}

$changelog = [System.IO.File]::ReadAllText((Join-Path $repoRoot 'CHANGELOG.md')).Replace("`r`n", "`n")
$section = [regex]::Match($changelog, "(?ms)^## $([regex]::Escape($version))[^\n]*\n(.*?)(?=^## |\z)").Groups[1].Value.Trim()
if (-not $section) {
    throw "CHANGELOG.md says nothing about $version."
}

$download = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'release-download-notes.md')).Replace("`r`n", "`n").Replace('{version}', $version).Trim()
$file = Join-Path $repoRoot 'out\release-notes.md'
New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
# AppReleaseFinder looks for this mark.
[System.IO.File]::WriteAllText($file, "$section`n`n<!-- download -->`n`n$download`n")
Write-Host "[write-release-notes] $file"
