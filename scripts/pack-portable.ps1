# Builds the release and packs it: a full package for new users, and an update package without tools\ for the updater.
param(
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$releaseRoot = Join-Path $repoRoot 'out\release'
$appDir = Join-Path $releaseRoot 'FluentYTDL'
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build-release.ps1')
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

if (Test-Path (Join-Path $appDir 'data')) {
    throw "$appDir has been run and contains user data. Build again without -SkipBuild."
}

# The program itself says which version it is, so a package cannot carry the wrong name.
$version = ((Get-Item (Join-Path $appDir 'FluentYTDL.exe')).VersionInfo.ProductVersion -split '\+')[0]
$full = "FluentYTDL-$version-win-x64-full.zip"
$update = "FluentYTDL-$version-win-x64-update.zip"
Get-ChildItem $releaseRoot -File | Remove-Item -Force

function New-Package([string]$Name, [string[]]$Content, [string[]]$MustHave, [string]$MustNotMatch) {
    $path = Join-Path $releaseRoot $Name
    & $tar -a -c -f $path --options 'zip:compression-level=9' @Content
    if ($LASTEXITCODE -ne 0) {
        throw "Packing $Name failed with exit code $LASTEXITCODE"
    }

    $entries = @(& $tar -tf $path)
    if ($LASTEXITCODE -ne 0) {
        throw "$Name cannot be read back."
    }

    $missing = @($MustHave | Where-Object { $entries -notcontains $_ })
    $unwanted = @($entries | Where-Object { $_ -match $MustNotMatch })
    if ($missing.Count -gt 0 -or $unwanted.Count -gt 0) {
        throw "$Name is wrong. Missing: $($missing -join ', '). Unwanted: $($unwanted | Select-Object -First 3)"
    }

    Write-Host "[pack-portable] $Name ($($entries.Count) entries, $([math]::Round((Get-Item $path).Length / 1MB, 1)) MB)"
}

$program = @('FluentYTDL.exe', 'FluentYTDL.Updater.exe', 'wwwroot/index.html', 'app-files.manifest.json', 'LICENSE')
$tools = @('yt-dlp/stable/yt-dlp.exe', 'yt-dlp/sabr/yt-dlp.exe', 'yt-dlp/yt-dlp-plugins/bgutil-ytdlp-pot-provider.zip',
    'ffmpeg/ffmpeg.exe', 'ffmpeg/ffprobe.exe', 'deno/deno.exe', 'atomicparsley/AtomicParsley.exe', 'pot-provider/server/src/main.ts')

New-Package $full @('-C', $releaseRoot, 'FluentYTDL') `
    (@($program | ForEach-Object { "FluentYTDL/$_" }) + @($tools | ForEach-Object { "FluentYTDL/tools/$_" })) '^FluentYTDL/data/'

$listFile = Join-Path $repoRoot 'out\dev-build\update-package-files.txt'
$managed = (Get-Content (Join-Path $appDir 'app-files.manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json).files
[System.IO.File]::WriteAllLines($listFile, [string[]](@($managed) + 'app-files.manifest.json'))
New-Package $update @('-C', $appDir, '-T', $listFile) $program '^(data|tools)/'

# Read by AppReleaseFinder in older versions of the program: only add to it, and see KnownFormat there before changing it.
$updateFile = Get-Item (Join-Path $releaseRoot $update)
$manifest = [ordered]@{
    format = 1
    version = $version
    package = [ordered]@{ file = $update; size = $updateFile.Length; sha256 = (Get-FileHash $updateFile.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
}
[System.IO.File]::WriteAllText((Join-Path $releaseRoot 'update-manifest.json'), ($manifest | ConvertTo-Json) + "`n")

$sums = foreach ($name in $full, $update) {
    "$((Get-FileHash (Join-Path $releaseRoot $name) -Algorithm SHA256).Hash.ToLowerInvariant()) *$name"
}
[System.IO.File]::WriteAllText((Join-Path $releaseRoot 'SHA256SUMS.txt'), ($sums -join "`n") + "`n")
Write-Host "[pack-portable] Output: $releaseRoot"
