param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$Hmr,
    [switch]$Fast,
    [switch]$Restart,
    [switch]$ResetTools,
    [switch]$CleanData,
    [switch]$SelfCheck,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$ForwardArgs
)

$ErrorActionPreference = 'Stop'

function Format-CmdLineArgs([string[]]$ArgList) {
    $parts = foreach ($a in $ArgList) {
        if ($null -eq $a -or $a -eq '') { '""'; continue }
        if ($a -notmatch '[\s"]') { $a; continue }
        $escaped = $a -replace '(\\*)"', '$1$1\"'
        $escaped = $escaped -replace '(\\+)$', '$1$1'
        "`"$escaped`""
    }
    return ($parts -join ' ')
}

function Get-FreeTcpPort([int]$PreferredPort = 5173) {
    foreach ($candidate in @($PreferredPort, 0)) {
        $listener = $null
        try {
            $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $candidate)
            $listener.Start()
            return ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
        }
        catch {
            if ($candidate -eq 0) { throw }
        }
        finally {
            if ($null -ne $listener) { $listener.Stop() }
        }
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$frontendDir = Join-Path $repoRoot 'src\FluentYTDL.Frontend'
$frontendDist = Join-Path $repoRoot 'out\dev-build\frontend-dist'
$devHostBuildRoot = (Join-Path $repoRoot 'out\dev-build\bin\FluentYTDL.Host').TrimEnd('\') + '\'
$sandboxDir = Join-Path $repoRoot 'out\dev-sandbox'
$sandboxData = Join-Path $sandboxDir 'data'
$sandboxTools = Join-Path $sandboxDir 'tools'
$sandboxWwwRoot = Join-Path $sandboxDir 'wwwroot'
$configSlug = $Configuration.ToLowerInvariant()
$hostProj = Join-Path $repoRoot 'src\FluentYTDL.Host\FluentYTDL.Host.csproj'
$hostExe = Join-Path $repoRoot "out\dev-build\bin\FluentYTDL.Host\$configSlug\FluentYTDL.exe"
$extraArgs = @($ForwardArgs | Where-Object { $_ -ne $null -and $_ -ne '' })

# Inspect running FluentYTDL dev instances scoped to out\dev-build (never touch out\release\ instances).
$runningDev = @(
    Get-CimInstance Win32_Process -Filter "Name='FluentYTDL.exe'" -ErrorAction SilentlyContinue |
    Where-Object {
        $_.ExecutablePath -and
        $_.ExecutablePath.StartsWith($devHostBuildRoot, [System.StringComparison]::OrdinalIgnoreCase) -and
        (-not $_.CommandLine -or $_.CommandLine -notmatch '--headless-selfcheck')
    }
)

if ($runningDev.Count -gt 0) {
    if (($CleanData -or $ResetTools) -and -not $Restart) {
        throw "Dev instance is running (pid=$($runningDev[0].ProcessId)). Re-run with -Restart to reset data or tools safely."
    }

    if (-not $Restart -and -not $SelfCheck -and -not $Hmr) {
        $runningExe = $runningDev[0].ExecutablePath
        $wakeArgs = @('--app-root', $sandboxDir) + $extraArgs
        Write-Host "[run-dev] Waking running FluentYTDL dev instance (pid=$($runningDev[0].ProcessId))..."
        $wakeProc = Start-Process -FilePath $runningExe -ArgumentList (Format-CmdLineArgs $wakeArgs) -PassThru
        $null = $wakeProc.WaitForExit(5000)
        Write-Host "[run-dev] Dev sandbox: $sandboxDir"
        exit 0
    }

    if ($Restart) {
        foreach ($procInfo in $runningDev) {
            Write-Host "[run-dev] Stopping running FluentYTDL dev instance (pid=$($procInfo.ProcessId))..."
            $p = Get-Process -Id $procInfo.ProcessId -ErrorAction SilentlyContinue
            if ($null -ne $p) {
                $null = $p.CloseMainWindow()
                if (-not $p.WaitForExit(2000)) {
                    Stop-Process -Id $procInfo.ProcessId -Force -ErrorAction SilentlyContinue
                    $null = $p.WaitForExit(3000)
                }
            }
        }
        Start-Sleep -Milliseconds 250
    }
}

New-Item -ItemType Directory -Force -Path $sandboxDir | Out-Null

if ($CleanData -and (Test-Path $sandboxData)) {
    Write-Host "[run-dev] Cleaning dev sandbox data: $sandboxData"
    Remove-Item -Recurse -Force $sandboxData
}

$toolsSource = if ($env:FLUENTYTDL_TOOLS_SOURCE) { $env:FLUENTYTDL_TOOLS_SOURCE } else { 'D:\ALL Projects\YouTube\FluentYTDL\assets\bin' }
$ytDlpInSandbox = Join-Path $sandboxTools 'yt-dlp\yt-dlp.exe'
if (($ResetTools -or -not (Test-Path $ytDlpInSandbox)) -and (Test-Path $toolsSource)) {
    Write-Host "[run-dev] Syncing tools from $toolsSource -> $sandboxTools..."
    New-Item -ItemType Directory -Force -Path $sandboxTools | Out-Null
    & robocopy $toolsSource $sandboxTools /MIR /NFL /NDL /NJH /NJS /NP /MT:8 | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "robocopy failed syncing tools with exit code $LASTEXITCODE"
    }
    $global:LASTEXITCODE = 0
}
elseif (-not (Test-Path $ytDlpInSandbox)) {
    Write-Warning "[run-dev] No tools found at '$toolsSource'; launching without bundled tools (can repair or import in Settings)."
}

if (-not $Fast -or -not (Test-Path $hostExe)) {
    Write-Host "[run-dev] Building FluentYTDL.Host ($Configuration)..."
    dotnet build $hostProj --configuration $Configuration --nologo
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

if (-not (Test-Path $hostExe)) {
    throw "Dev host executable not found: $hostExe"
}

$env:FLUENTYTDL_DEVTOOLS = '1'

if ($Hmr) {
    $env:FLUENTYTDL_DEV_SERVER_URL = $null
    $port = Get-FreeTcpPort -PreferredPort 5173
    $viteCli = Join-Path $frontendDir 'node_modules\vite\bin\vite.js'
    if (-not (Test-Path $viteCli)) {
        throw "Vite CLI not found at $viteCli. Run npm install in $frontendDir."
    }

    $nodeExe = (Get-Command node -ErrorAction Stop).Source
    $viteArgs = Format-CmdLineArgs @($viteCli, '--host', '127.0.0.1', '--port', "$port", '--strictPort')
    Write-Host "[run-dev] Starting Vite HMR server on http://127.0.0.1:$port ..."
    $viteProc = Start-Process -FilePath $nodeExe -ArgumentList $viteArgs -WorkingDirectory $frontendDir -PassThru -NoNewWindow
    try {
        $devUrl = "http://127.0.0.1:$port"
        $ready = $false
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline) {
            if ($viteProc.HasExited) {
                throw "Vite HMR server exited prematurely (code=$($viteProc.ExitCode))."
            }
            try {
                $resp = Invoke-WebRequest -Uri $devUrl -UseBasicParsing -TimeoutSec 1
                if ($resp.StatusCode -ge 200 -and $resp.StatusCode -lt 500) {
                    $ready = $true
                    break
                }
            }
            catch {
                Start-Sleep -Milliseconds 250
            }
        }
        if (-not $ready) {
            throw "Timed out waiting for Vite HMR server at $devUrl."
        }

        $env:FLUENTYTDL_DEV_SERVER_URL = $devUrl
        $launchArgs = @('--app-root', $sandboxDir) + $extraArgs
        Write-Host "[run-dev] Launching FluentYTDL ($Configuration + HMR) -> $sandboxDir"
        $appProc = Start-Process -FilePath $hostExe -ArgumentList (Format-CmdLineArgs $launchArgs) -Wait -PassThru
        exit $appProc.ExitCode
    }
    finally {
        Remove-Item Env:\FLUENTYTDL_DEV_SERVER_URL -ErrorAction SilentlyContinue
        if ($null -ne $viteProc -and -not $viteProc.HasExited) {
            & cmd.exe /c "taskkill /PID $($viteProc.Id) /T /F >NUL 2>&1"
        }
    }
}

Remove-Item Env:\FLUENTYTDL_DEV_SERVER_URL -ErrorAction SilentlyContinue
$sandboxIndex = Join-Path $sandboxWwwRoot 'index.html'
if (-not $Fast -or -not (Test-Path $sandboxIndex) -or -not (Test-Path (Join-Path $frontendDist 'index.html'))) {
    Write-Host '[run-dev] Building React 19 frontend (tsc + vite build)...'
    npm --prefix $frontendDir run build
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    if (Test-Path $sandboxWwwRoot) {
        Remove-Item -Recurse -Force $sandboxWwwRoot
    }
    New-Item -ItemType Directory -Force -Path $sandboxWwwRoot | Out-Null
    Copy-Item -Recurse -Force (Join-Path $frontendDist '*') $sandboxWwwRoot
}

if ($SelfCheck) {
    $selfCheckReport = Join-Path $repoRoot 'out\test-runs\dev-selfcheck\report.json'
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $selfCheckReport) | Out-Null
    $scArgs = @('--app-root', $sandboxDir, '--headless-selfcheck', $selfCheckReport) + $extraArgs
    Write-Host "[run-dev] Running headless WebView2 self-check -> $selfCheckReport"
    $scProc = Start-Process -FilePath $hostExe -ArgumentList (Format-CmdLineArgs $scArgs) -Wait -PassThru
    if (Test-Path $selfCheckReport) {
        Get-Content $selfCheckReport -Raw -Encoding UTF8 | Write-Host
        $parsed = Get-Content $selfCheckReport -Raw -Encoding UTF8 | ConvertFrom-Json
        if (-not $parsed.passed -or $scProc.ExitCode -ne 0) {
            throw "Dev headless self-check failed (exit=$($scProc.ExitCode), passed=$($parsed.passed))."
        }
    }
    else {
        throw "Dev headless self-check did not produce report (exit=$($scProc.ExitCode))."
    }
    exit 0
}

$guiArgs = @('--app-root', $sandboxDir) + $extraArgs
$guiProc = Start-Process -FilePath $hostExe -ArgumentList (Format-CmdLineArgs $guiArgs) -PassThru
Write-Host "[run-dev] Launched FluentYTDL ($Configuration, pid=$($guiProc.Id)) -> $sandboxDir (DevTools: F12)"
