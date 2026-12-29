# Practises updates on a copy of the built program in out\release\FluentYTDL: a good version, a broken one, and one that
# is cut off at many different moments. After every cut the program is started the way a user does it and has to be whole.
param([int]$Cuts = 6)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$release = Join-Path $repoRoot 'out\release\FluentYTDL'
$testDir = Join-Path $repoRoot "out\test-runs\update-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$app = Join-Path $testDir 'app'
$next = Join-Path $testDir 'next'
$stage = Join-Path $app 'data\temp\stage'
$exe = Join-Path $app 'FluentYTDL.exe'
$ready = Join-Path $app 'data\.update_ready'
$work = Join-Path $app '.update'
$manifestName = 'app-files.manifest.json'

function Copy-Tree([string]$From, [string]$To, [string[]]$More = @()) {
    & robocopy $From $To /E /NFL /NDL /NJH /NJS /NP /MT:8 @More | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copying $From failed ($LASTEXITCODE)." }
    $global:LASTEXITCODE = 0
}

function Get-State {
    # Names and contents of all program files, without data and tools.
    $lines = Get-ChildItem $app -Recurse -File | Where-Object { $_.FullName -notmatch '\\app\\(data|tools)\\' } |
        Get-FileHash -Algorithm SHA256 | ForEach-Object { "$($_.Path) $($_.Hash)" }
    ($lines | Sort-Object) -join "`n"
}

function Get-OwnProcesses {
    # A program that is just starting or ending has no path for a moment, and it may be ours.
    $limit = [Diagnostics.Stopwatch]::StartNew()
    do {
        $all = @(Get-Process -Name 'FluentYTDL', 'FluentYTDL.Updater' -ErrorAction SilentlyContinue)
        $unknown = @($all | Where-Object { -not $_.Path -and -not $_.HasExited })
        if ($unknown.Count -gt 0) { Start-Sleep -Milliseconds 20 }
    } while ($unknown.Count -gt 0 -and $limit.Elapsed.TotalSeconds -lt 5)
    $all | Where-Object { $_.Path -and $_.Path.StartsWith($testDir + '\') }
}

function Stop-App {
    # An updater may have started its copy while it was being stopped, so look again until nothing is left.
    Wait-Until {
        $running = @(Get-OwnProcesses)
        foreach ($process in $running) { cmd.exe /c "taskkill /PID $($process.Id) /T /F >nul 2>&1" }
        $running.Count -eq 0
    } 'The program did not close'
}

function Wait-Until([scriptblock]$Condition, [string]$Problem, [int]$Seconds = 60) {
    $limit = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $Condition)) {
        if ($limit.Elapsed.TotalSeconds -gt $Seconds) { throw "$Problem within $Seconds seconds." }
        Start-Sleep -Milliseconds 50
    }
}

function Start-Update {
    if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
    Copy-Tree $next $stage
    Remove-Item $ready -ErrorAction SilentlyContinue
    Start-Process (Join-Path $app 'FluentYTDL.Updater.exe') -ArgumentList '--app-root', "`"$app`"", '--stage-dir', "`"$stage`"",
        '--launch-exe', "`"$exe`"", '--quiet'
}

function Wait-Settled {
    Wait-Until { Test-Path $ready } 'The program did not start'
    Wait-Until { -not (Test-Path (Join-Path $work 'journal.json')) } 'The program started, but the update was not settled' 20
}

function Assert-State([string]$Expected, [string]$What) {
    Stop-App
    if (Test-Path $work) { Remove-Item -Recurse -Force $work }
    if ((Get-State) -ne $Expected) { throw "${What}: the program files are not what they should be." }
    if (-not (Test-Path (Join-Path $app 'tools\kept.txt'))) { throw "${What}: the tools folder was changed." }
    Write-Host "[test-update] OK: $What"
}

function Assert-New([string]$What) {
    Stop-App
    $wrong = @($manifest.files | Where-Object {
        (Get-FileHash (Join-Path $app $_)).Hash -ne (Get-FileHash (Join-Path $next $_)).Hash })
    if ($wrong.Count -gt 0 -or (Test-Path (Join-Path $app 'README-PORTABLE.txt')) -or (Test-Path $work)) {
        throw "${What}: the update is not complete. $($wrong | Select-Object -First 3)"
    }
    Write-Host "[test-update] OK: $What"
}

function Reset-App {
    # Tools are not needed to start, and one file is enough to see that they are left alone.
    if (Test-Path $app) { Remove-Item -Recurse -Force $app }
    Copy-Tree $release $app @('/XD', (Join-Path $release 'tools'), (Join-Path $release 'data'))
    New-Item -ItemType Directory -Force (Join-Path $app 'tools') | Out-Null
    Set-Content (Join-Path $app 'tools\kept.txt') 'mine'
}

try {
    Reset-App
    Copy-Tree $app $next @('/XD', (Join-Path $app 'tools'))

    # The next version differs in every file, has one file more and one less. Programs may have bytes after their end.
    $manifestPath = Join-Path $next $manifestName
    $manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($file in $manifest.files) { [IO.File]::AppendAllText((Join-Path $next $file), "`n") }
    New-Item -ItemType Directory (Join-Path $next 'added') | Out-Null
    Set-Content (Join-Path $next 'added\new.txt') 'new'
    Remove-Item (Join-Path $next 'README-PORTABLE.txt')
    $manifest.files = @($manifest.files | Where-Object { $_ -ne 'README-PORTABLE.txt' }) + 'added/new.txt'
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 4))
    $old = Get-State

    # 1. Cut off at different moments, from the preparation to the first start of the new version.
    $phases = @()
    for ($i = 0; $i -lt $Cuts; $i++) {
        Start-Update
        # In turn: anywhere in the preparation, while files are moved, and while the first start is being watched.
        if ($i % 3 -eq 2) {
            Wait-Until { Test-Path (Join-Path $work 'journal.json') } 'The update did not begin'
            Wait-Until { -not (Test-Path (Join-Path $work 'new\FluentYTDL.exe')) } 'The files were not replaced'
            Start-Sleep -Milliseconds 100
        }
        elseif ($i % 3 -eq 1) {
            Wait-Until { Test-Path (Join-Path $work 'journal.json') } 'The update did not begin'
            Start-Sleep -Milliseconds (Get-Random -Minimum 0 -Maximum 150)
        }
        else {
            Start-Sleep -Milliseconds (Get-Random -Minimum 300 -Maximum 1500)
        }

        foreach ($process in @(Get-OwnProcesses)) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
        Stop-App
        $journalPath = Join-Path $work 'journal.json'
        $phase = if (-not (Test-Path $journalPath)) { 'preparing' }
            elseif ((Get-Content $journalPath -Raw | ConvertFrom-Json).allReplaced -and -not (Test-Path (Join-Path $work 'new\FluentYTDL.exe'))) { 'complete' }
            else { 'replacing' }
        $phases += $phase
        Remove-Item $ready -ErrorAction SilentlyContinue
        Start-Process $exe
        Wait-Settled
        if ($phase -eq 'complete') {
            # The new version was in place and has now started well, so it stays. Continue with a fresh old one.
            Assert-New "cut $($i + 1) of $Cuts ($phase): the new version stays"
            Reset-App
        }
        else {
            Assert-State $old "cut $($i + 1) of $Cuts ($phase): the old version is back"
        }
    }

    # 2. A version that cannot run.
    $program = Join-Path $next 'FluentYTDL.dll'
    $good = [IO.File]::ReadAllBytes($program)
    [IO.File]::WriteAllBytes($program, $good[0..4095])
    $report = Join-Path $app 'data\logs\update_rollback_report.json'
    Remove-Item $report -ErrorAction SilentlyContinue
    Start-Update
    Wait-Until { Test-Path $report } 'The broken version was not taken back'
    Write-Host "[test-update] Reported reason: $((Get-Content $report -Raw | ConvertFrom-Json).reason)"
    Wait-Settled
    Assert-State $old 'a version that does not start is taken back'
    [IO.File]::WriteAllBytes($program, $good)

    # 3. A good version.
    Start-Update
    Wait-Until { -not (Test-Path $stage) } 'The update was not finished'
    Wait-Settled
    Assert-New 'a good version is installed'
    Write-Host "[test-update] Cuts hit: $($phases -join ', ')"
}
finally {
    foreach ($process in @(Get-OwnProcesses)) { cmd.exe /c "taskkill /PID $($process.Id) /T /F >nul 2>&1" }
    Start-Sleep -Milliseconds 500
    Remove-Item -Recurse -Force $testDir -ErrorAction SilentlyContinue
}

# Only reached when everything went well. taskkill leaves an error code behind when a program had just ended by itself.
exit 0
