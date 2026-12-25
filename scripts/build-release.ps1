$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$frontendDir = Join-Path $repoRoot 'src\FluentYTDL.Frontend'
$frontendDist = Join-Path $repoRoot 'out\dev-build\frontend-dist'
$releaseDir = Join-Path $repoRoot 'out\release\FluentYTDL'
$releaseWwwRoot = Join-Path $releaseDir 'wwwroot'
$releaseToolsDir = Join-Path $releaseDir 'tools'

& (Join-Path $PSScriptRoot 'gen-contracts.ps1')
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host '[build-release] Building React 19 frontend (tsc --noEmit + vite build)...'
npm --prefix $frontendDir run build
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "[build-release] Publishing FluentYTDL.Host -> $releaseDir..."
dotnet publish (Join-Path $repoRoot 'src\FluentYTDL.Host\FluentYTDL.Host.csproj') `
    -c Release `
    -r win-x64 `
    --self-contained `
    -p:PublishSingleFile=false `
    -o $releaseDir
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "[build-release] Publishing FluentYTDL.Updater -> $releaseDir..."
dotnet publish (Join-Path $repoRoot 'src\FluentYTDL.Updater\FluentYTDL.Updater.csproj') `
    -c Release `
    -r win-x64 `
    --self-contained `
    -p:PublishSingleFile=false `
    -o $releaseDir
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

if (Test-Path $releaseWwwRoot) {
    Remove-Item -Recurse -Force $releaseWwwRoot
}
New-Item -ItemType Directory -Force -Path $releaseWwwRoot | Out-Null
Copy-Item -Recurse -Force (Join-Path $frontendDist '*') $releaseWwwRoot

# Ensure pristine release layout (never ship runtime data inside portable release staging).
$strayDataDir = Join-Path $releaseDir 'data'
if (Test-Path $strayDataDir) {
    Remove-Item -Recurse -Force $strayDataDir
}

# Sync bundled external tools read-only if source directory exists.
$toolsSource = if ($env:FLUENTYTDL_TOOLS_SOURCE) { $env:FLUENTYTDL_TOOLS_SOURCE } else { 'D:\ALL Projects\YouTube\FluentYTDL\assets\bin' }
if (Test-Path $toolsSource) {
    Write-Host "[build-release] Syncing external tools from $toolsSource -> $releaseToolsDir..."
    New-Item -ItemType Directory -Force -Path $releaseToolsDir | Out-Null
    & robocopy $toolsSource $releaseToolsDir /MIR /NFL /NDL /NJH /NJS /NP /MT:8 | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "robocopy failed syncing tools with exit code $LASTEXITCODE"
    }
    $global:LASTEXITCODE = 0
}
else {
    Write-Warning "[build-release] Tools source '$toolsSource' not found; tools directory left unchanged."
}

# Write portable README & manifest covering managed app + wwwroot files (strictly excluding data/ and tools/).
$readmeContent = @"
FluentYTDL 4.0 Portable Edition (.NET 11 + WebView2)
====================================================
1. Double-click FluentYTDL.exe to launch directly.
2. All user configuration, SQLite history, DPAPI account cookies, logs and temp files live strictly inside the local 'data\' directory beside FluentYTDL.exe.
3. All bundled external binaries (yt-dlp, ffmpeg, ffprobe, deno, AtomicParsley, bgutil POT provider) live inside 'tools\'.
4. Optional Desktop shortcut, Start Menu shortcut, and User PATH toggles are built into Settings -> Portable Windows Integration.
"@
[System.IO.File]::WriteAllText((Join-Path $releaseDir 'README-PORTABLE.txt'), $readmeContent, (New-Object System.Text.UTF8Encoding($false)))

$managedFiles = [System.Collections.Generic.List[string]]::new()
$prefixLen = $releaseDir.TrimEnd('\', '/').Length + 1
Get-ChildItem -Path $releaseDir -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($prefixLen).Replace('\', '/')
    $firstSeg = $rel.Split('/')[0].ToLowerInvariant()
    if ($firstSeg -ne 'data' -and $firstSeg -ne 'tools' -and $rel -ne 'app-files.manifest.json') {
        $managedFiles.Add($rel)
    }
}
$manifestObj = [ordered]@{
    generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
    files = $managedFiles
} | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText((Join-Path $releaseDir 'app-files.manifest.json'), $manifestObj, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[build-release] Formal release published at: $releaseDir (manifest entries: $($managedFiles.Count))"
