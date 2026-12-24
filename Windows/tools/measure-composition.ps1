param([string]$BaselineCommit = '4c9582f')
$ErrorActionPreference = 'Stop'
$portRoot = Split-Path -Parent $PSScriptRoot
$repoRoot = Split-Path -Parent $portRoot
$baselineRoot = Join-Path $portRoot 'artifacts/composition-baseline'
New-Item -ItemType Directory -Path $baselineRoot -Force | Out-Null
foreach ($name in @('Resampler', 'SourceWindow')) {
    $revisionPath = $BaselineCommit + ':Windows/src/Compositor.Core/Compositing/' + $name + '.cs'
    $lines = git -C $repoRoot show $revisionPath
    if ($LASTEXITCODE -ne 0) { throw "Cannot read $revisionPath." }
    $source = "using Compositor.Core;`n" + ($lines -join "`n")
    $source = $source.Replace('namespace Compositor.Core;', 'namespace CompositionBaseline;')
    Set-Content -LiteralPath (Join-Path $baselineRoot ($name + '.cs')) -Value $source -Encoding utf8
}
$lines = git -C $repoRoot show ($BaselineCommit + ':Windows/src/Compositor.Core/Compositing/CanvasCompositor.cs')
if ($LASTEXITCODE -ne 0) { throw 'Cannot read baseline compositor.' }
$source = $lines -join "`n"
$methodStart = $source.IndexOf('    private void Composite(')
if ($methodStart -lt 0) { throw 'Missing baseline Composite method.' }
$method = $source.Substring($methodStart).Replace('    private void Composite(', '    public void Composite(')
$kernel = "using Compositor.Core;`nnamespace CompositionBaseline;`npublic sealed class CompositeKernel {`n" +
    "    private readonly Surface canvas;`n    public CompositeKernel(Surface canvas) { this.canvas = canvas; }`n" + $method
Set-Content -LiteralPath (Join-Path $baselineRoot 'CompositeKernel.cs') -Value $kernel -Encoding utf8
$project = Join-Path $PSScriptRoot 'CompositionPerf/CompositionPerf.csproj'
$report = Join-Path $portRoot 'artifacts/composition-ab.json'
$previousTiering = $env:DOTNET_TieredCompilation
try {
    # Compare both kernels after full optimization, rather than at different tier transitions.
    $env:DOTNET_TieredCompilation = '0'
    dotnet run --project $project -c Release --no-launch-profile -p:UseSharedCompilation=false --verbosity quiet -- $BaselineCommit |
        Set-Content -LiteralPath $report -Encoding utf8
    if ($LASTEXITCODE -ne 0) { throw 'Composition comparison failed.' }
} finally { $env:DOTNET_TieredCompilation = $previousTiering }
$data = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
if ($data.placementRows.Count -ne 9 -or $data.compositeRows.Count -ne 9 -or
    ($data.placementRows | Where-Object { !$_.byteEqual }) -or ($data.compositeRows | Where-Object { !$_.byteEqual })) {
    throw 'Missing pixel comparisons.'
}
Write-Output "Eighteen same-process placement and blending comparisons passed: $report"
