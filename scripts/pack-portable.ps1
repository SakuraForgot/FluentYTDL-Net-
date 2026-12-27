param(
    [switch]$SkipBuild,
    [switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$releaseRoot = Join-Path $repoRoot 'out\release'
$appDir = Join-Path $releaseRoot 'FluentYTDL'
$archivePath = Join-Path $releaseRoot 'FluentYTDL-win-x64-portable.7z'
$shaPath = Join-Path $releaseRoot 'FluentYTDL-win-x64-portable.7z.sha256'

if (-not $VerifyOnly) {
    if (-not $SkipBuild) {
        & (Join-Path $PSScriptRoot 'build-release.ps1')
        if ($LASTEXITCODE -ne 0) {
            exit $LASTEXITCODE
        }
    }

    if (-not (Test-Path (Join-Path $appDir 'FluentYTDL.exe'))) {
        throw "Release binary not found at $appDir\FluentYTDL.exe"
    }

    $strayData = Join-Path $appDir 'data'
    if (Test-Path $strayData) {
        Remove-Item -Recurse -Force $strayData
    }

    if (Test-Path $archivePath) {
        Remove-Item -Force $archivePath
    }

    $sevenZipExe = @(
        'C:\Program Files\7-Zip\7z.exe',
        'C:\Program Files (x86)\7-Zip\7z.exe',
        "$env:LOCALAPPDATA\Programs\7-Zip\7z.exe",
        "$env:USERPROFILE\scoop\apps\7zip\current\7z.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1

    if ($sevenZipExe) {
        Write-Host "[pack-portable] Packing with 7-Zip ($sevenZipExe) -> $archivePath..."
        & $sevenZipExe a -t7z -mx=5 -m0=lzma2 -mmt=on $archivePath "$appDir\*" '-xr!data' | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "7z.exe failed with exit code $LASTEXITCODE"
        }
    }
    else {
        Write-Host "[pack-portable] Packing with Windows bsdtar (--format 7zip LZMA2) -> $archivePath..."
        & "C:\Windows\System32\tar.exe" -a -c -f $archivePath --format 7zip --options "7zip:compression=lzma2,7zip:compression-level=5" --exclude "^FluentYTDL/data" -C $releaseRoot "FluentYTDL"
        if ($LASTEXITCODE -ne 0) {
            throw "tar.exe 7zip packing failed with exit code $LASTEXITCODE"
        }
    }
}

$entries = & "C:\Windows\System32\tar.exe" -tf $archivePath
if ($LASTEXITCODE -ne 0) {
    throw "Archive verification (tar -tf) failed with exit code $LASTEXITCODE"
}

$hasExe = $entries | Where-Object { $_ -match '(^|/)FluentYTDL\.exe$' }
$hasUpdater = $entries | Where-Object { $_ -match '(^|/)FluentYTDL\.Updater\.exe$' }
$hasWww = $entries | Where-Object { $_ -match '(^|/)wwwroot/index\.html$' }
$hasYtDlp = $entries | Where-Object { $_ -match '(^|/)tools/yt-dlp/([^/]+/)?yt-dlp\.exe$' }
$hasStrayData = $entries | Where-Object { $_ -match '^(?:\./)?FluentYTDL/data(/|$)' }

if (-not $hasExe -or -not $hasUpdater -or -not $hasWww -or -not $hasYtDlp) {
    throw "Archive completeness check failed: exe=$([bool]$hasExe), updater=$([bool]$hasUpdater), wwwroot=$([bool]$hasWww), ytdlp=$([bool]$hasYtDlp)"
}
if ($hasStrayData) {
    throw "Portable archive leaked runtime data/ entries!"
}

$hash = (Get-FileHash -Path $archivePath -Algorithm SHA256).Hash.ToLowerInvariant()
$archiveName = [System.IO.Path]::GetFileName($archivePath)
[System.IO.File]::WriteAllText($shaPath, "$hash *$archiveName`n", (New-Object System.Text.UTF8Encoding($false)))

$sizeMb = [math]::Round((Get-Item $archivePath).Length / 1MB, 2)
Write-Host "[pack-portable] Archive verified cleanly ($($entries.Count) entries, $sizeMb MB)"
Write-Host "[pack-portable] SHA-256: $hash"
Write-Host "[pack-portable] Output: $archivePath"
