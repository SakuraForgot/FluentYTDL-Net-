# Puts the external tools of a release into out\bundled-tools\tools, as listed in bundled-tools.json.
# What is already there and matches is kept. -Update first sets the list to the newest releases.
param([switch]$Update)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repoRoot 'src\FluentYTDL.ToolBundler\FluentYTDL.ToolBundler.csproj'
$bundlerArgs = @((Join-Path $PSScriptRoot 'bundled-tools.json'), (Join-Path $repoRoot 'out\bundled-tools'))
if ($Update) { $bundlerArgs += '--update' }

dotnet run --project $project --configuration Release -- @bundlerArgs
exit $LASTEXITCODE
