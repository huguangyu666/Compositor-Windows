param([string]$BaselineCommit = '29c4b02')
$ErrorActionPreference = 'Stop'
$portRoot = Split-Path -Parent $PSScriptRoot
$repoRoot = Split-Path -Parent $portRoot
$baselineRoot = Join-Path $portRoot 'artifacts/effect-cold-baseline'
New-Item -ItemType Directory -Path $baselineRoot -Force | Out-Null
foreach ($name in @('EffectGaussian', 'EffectScratch', 'LayerEffectsRenderer')) {
    $revisionPath = $BaselineCommit + ':Windows/src/Compositor.Core/Compositing/' + $name + '.cs'
    $lines = git -C $repoRoot show $revisionPath
    if ($LASTEXITCODE -ne 0) { throw "Cannot read $revisionPath." }
    $source = "using Compositor.Core;`n" + ($lines -join "`n")
    $source = $source.Replace('namespace Compositor.Core;', 'namespace ColdBaseline;')
    Set-Content -LiteralPath (Join-Path $baselineRoot ($name + '.cs')) -Value $source -Encoding utf8
}
$project = Join-Path $PSScriptRoot 'EffectColdPerf/EffectColdPerf.csproj'
$report = Join-Path $portRoot 'artifacts/effect-cold-ab.json'
dotnet run --project $project -c Release --no-launch-profile -p:UseSharedCompilation=false --verbosity quiet -- $BaselineCommit |
    Set-Content -LiteralPath $report -Encoding utf8
if ($LASTEXITCODE -ne 0) { throw 'Cold effect comparison failed.' }
$data = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
if ($data.rows.Count -ne 6 -or ($data.rows | Where-Object { !$_.byteEqual })) { throw 'Missing pixel comparisons.' }
Write-Output "Six same-process full-effect comparisons passed: $report"
