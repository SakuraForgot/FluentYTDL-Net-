# Unpacks the full package from out\release into a new folder and lets the program check itself there.
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$package = @(Get-ChildItem (Join-Path $repoRoot 'out\release') -Filter 'FluentYTDL-*-full.zip')
if ($package.Count -ne 1) {
    throw "Expected one full package in out\release, found $($package.Count). Run pack-portable.ps1 first."
}

$testDir = Join-Path $repoRoot "out\test-runs\package-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$reportPath = Join-Path $testDir 'report.json'
New-Item -ItemType Directory -Force -Path $testDir | Out-Null

try {
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -xf $package[0].FullName -C $testDir
    if ($LASTEXITCODE -ne 0) {
        throw "$($package[0].Name) cannot be unpacked."
    }

    $process = Start-Process -FilePath (Join-Path $testDir 'FluentYTDL\FluentYTDL.exe') `
        -ArgumentList '--headless-selfcheck', "`"$reportPath`"" -PassThru
    if (-not $process.WaitForExit(180000)) {
        # Its WebView2 and tool processes would keep the folder in use.
        & taskkill.exe /PID $process.Id /T /F | Out-Null
        throw 'The program did not finish its self-check within 3 minutes.'
    }

    if (-not (Test-Path $reportPath)) {
        throw "The program wrote no report (exit code $($process.ExitCode))."
    }

    $text = Get-Content $reportPath -Raw -Encoding UTF8
    Write-Host $text
    $report = $text | ConvertFrom-Json
    # Two of the four yt-dlp cores are not part of the package; whatever is there has to run.
    $broken = @($report.tools | Where-Object { $_.exists -and -not $_.compatible })
    $present = @($report.tools | Where-Object { $_.exists }).Count
    if (-not $report.passed -or $broken.Count -gt 0 -or $present -lt 7) {
        throw "The self-check failed: passed=$($report.passed), tools=$present, broken=$($broken.kind -join ', ')."
    }

    Write-Host "[test-package] $($package[0].Name) starts, and all $present tools in it run."
}
finally {
    Remove-Item -Recurse -Force $testDir -ErrorAction SilentlyContinue
}
