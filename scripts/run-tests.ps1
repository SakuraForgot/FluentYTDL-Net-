$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$trxDir = Join-Path $repoRoot 'out\test-runs\trx'
$sandboxDir = Join-Path $repoRoot 'out\test-runs\sandbox'
$frontendDir = Join-Path $repoRoot 'src\FluentYTDL.Frontend'

New-Item -ItemType Directory -Force -Path $trxDir | Out-Null
New-Item -ItemType Directory -Force -Path $sandboxDir | Out-Null

$env:FLUENTYTDL_TEST_SANDBOX = $sandboxDir

Write-Host "[run-tests] Running .NET solution tests (results -> $trxDir)..."
dotnet test (Join-Path $repoRoot 'FluentYTDL.slnx') `
    --configuration Release `
    --results-directory $trxDir `
    --logger "trx;LogFileName=core-tests.trx"
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host '[run-tests] Running frontend strict typecheck (tsc --noEmit)...'
npm --prefix $frontendDir run typecheck
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host '[run-tests] Running frontend lint (lint-frontend.mjs, find-unused-frontend.mjs)...'
npm --prefix $frontendDir run lint
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host '[run-tests] All .NET unit tests, frontend typechecks, and UI lint passed.'
