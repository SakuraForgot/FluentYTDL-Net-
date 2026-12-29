$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$frontendDir = Join-Path $repoRoot 'src\FluentYTDL.Frontend'
$frontendDist = Join-Path $repoRoot 'out\dev-build\frontend-dist'
$releaseDir = Join-Path $repoRoot 'out\release\FluentYTDL'
$releaseWwwRoot = Join-Path $releaseDir 'wwwroot'
$releaseToolsDir = Join-Path $releaseDir 'tools'

# The only place the version is written.
$version = ([xml](Get-Content (Join-Path $repoRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version

& (Join-Path $PSScriptRoot 'get-tools.ps1')
if ($LASTEXITCODE -ne 0) {
    throw 'The external tools could not be collected.'
}

# Files of an earlier build must not end up in this one.
if (Test-Path $releaseDir) {
    Remove-Item -Recurse -Force $releaseDir
}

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

# Not straight into the release: publishing a single file deletes the .NET files it contains from the target folder,
# and the main program needs its own.
$updaterDir = Join-Path $repoRoot 'out\dev-build\updater'
Write-Host "[build-release] Publishing FluentYTDL.Updater -> $updaterDir..."
dotnet publish (Join-Path $repoRoot 'src\FluentYTDL.Updater\FluentYTDL.Updater.csproj') `
    -c Release `
    -r win-x64 `
    --self-contained `
    -o $updaterDir
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
Copy-Item (Join-Path $updaterDir 'FluentYTDL.Updater.exe') $releaseDir

if (Test-Path $releaseWwwRoot) {
    Remove-Item -Recurse -Force $releaseWwwRoot
}
New-Item -ItemType Directory -Force -Path $releaseWwwRoot | Out-Null
Copy-Item -Recurse -Force (Join-Path $frontendDist '*') $releaseWwwRoot

Write-Host "[build-release] Copying external tools -> $releaseToolsDir..."
& robocopy (Join-Path $repoRoot 'out\bundled-tools\tools') $releaseToolsDir /E /NFL /NDL /NJH /NJS /NP /MT:8 | Out-Null
if ($LASTEXITCODE -ge 8) {
    throw "robocopy failed copying tools with exit code $LASTEXITCODE"
}
$global:LASTEXITCODE = 0

Copy-Item (Join-Path $repoRoot 'LICENSE') $releaseDir
Copy-Item -Recurse (Join-Path $repoRoot 'licenses') (Join-Path $releaseDir 'licenses')

# Write portable README & manifest covering managed app + wwwroot files (strictly excluding data/ and tools/).
$readmeContent = @"
FluentYTDL $version Portable Edition (.NET 11 + WebView2)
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
    version = $version
    generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
    files = $managedFiles
} | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText((Join-Path $releaseDir 'app-files.manifest.json'), $manifestObj, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "[build-release] Formal release published at: $releaseDir (manifest entries: $($managedFiles.Count))"
