$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$tsOut = Join-Path $repoRoot 'src\FluentYTDL.Frontend\src\contracts\generated.ts'
$schemaOut = Join-Path $repoRoot 'out\dev-build\schema\contracts.schema.json'

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $tsOut) | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $schemaOut) | Out-Null

Write-Host '[gen-contracts] Generating TypeScript contracts & JSON Schema from FluentYTDL.Contracts...'
dotnet run -c Release --project (Join-Path $repoRoot 'src\FluentYTDL.Host\FluentYTDL.Host.csproj') -- --export-contracts $tsOut $schemaOut
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "[gen-contracts] Wrote $tsOut"
Write-Host "[gen-contracts] Wrote $schemaOut"
