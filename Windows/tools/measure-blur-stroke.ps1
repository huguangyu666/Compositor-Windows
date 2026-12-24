param([string]$BaselineCommit = 'b5a1615')
$ErrorActionPreference = 'Stop'
$portRoot = Split-Path -Parent $PSScriptRoot
$repoRoot = Split-Path -Parent $portRoot
$baselineRoot = Join-Path $portRoot 'artifacts/blur-baseline'
New-Item -ItemType Directory -Path $baselineRoot -Force | Out-Null
$lines = git -C $repoRoot show ($BaselineCommit + ':Windows/src/Compositor.Core/Compositing/AdjustmentEngine.cs')
if ($LASTEXITCODE -ne 0) { throw 'Cannot read baseline Gaussian.' }
$source = $lines -join "`n"
$start = $source.IndexOf('    internal static void ApplyGaussianBlur(')
$end = $source.IndexOf('    // --- Motion blur:', $start)
if ($start -lt 0 -or $end -lt 0) { throw 'Missing baseline Gaussian methods.' }
$gaussian = "using Compositor.Core;`nnamespace BlurBaseline;`npublic static class Gaussian {`n" +
    $source.Substring($start,$end-$start).Replace('internal static void ApplyGaussianBlur(', 'public static void ApplyGaussianBlur(') + "`n}"
Set-Content -LiteralPath (Join-Path $baselineRoot 'Gaussian.cs') -Value $gaussian -Encoding utf8
$lines = git -C $repoRoot show ($BaselineCommit + ':Windows/src/Compositor.Core/Editing/EditorDocument.cs')
if ($LASTEXITCODE -ne 0) { throw 'Cannot read baseline stroke.' }
$source = $lines -join "`n"
$start = $source.IndexOf('    public bool BlurStampApply(')
$end = $source.IndexOf('    /// <summary>Blur stroke end:', $start)
if ($start -lt 0 -or $end -lt 0) { throw 'Missing baseline stamp method.' }
$stamp = $source.Substring($start,$end-$start)
$stamp = $stamp.Replace('public bool BlurStampApply(Guid layerId, PointD target, double radius, double hardness)', 'public bool Stamp(PointD target, double radius, double hardness)')
$stamp = $stamp.Replace('if (blurSample is not { } sample || blurWorking is not { } stamped || blurLayerId != layerId) return false;', 'var sample = blurSample; var stamped = Working;')
$stamp = $stamp.Replace('        PixelsChanged?.Invoke();', '')
$classic = @'
using Compositor.Core;
namespace BlurBaseline;
public sealed class Stroke {
    private readonly Surface blurSample;
    public Surface Working { get; }
    public Stroke(Surface source, double sigma) {
        blurSample = source.Clone();
        Gaussian.ApplyGaussianBlur(sigma, blurSample, 0, 0, source.Width, source.Height);
        Working = source.Clone();
    }
'@ + "`n" + $stamp + "`n}"
Set-Content -LiteralPath (Join-Path $baselineRoot 'Stroke.cs') -Value $classic -Encoding utf8
$report = Join-Path $portRoot 'artifacts/blur-stroke-ab.json'
$previousTiering = $env:DOTNET_TieredCompilation
$previousNodeReuse = $env:MSBUILDDISABLENODEREUSE
try {
    $env:DOTNET_TieredCompilation = '0'; $env:MSBUILDDISABLENODEREUSE = '1'
    dotnet run --project (Join-Path $PSScriptRoot 'BlurStrokePerf/BlurStrokePerf.csproj') -c Release --no-launch-profile -p:UseSharedCompilation=false --verbosity quiet -- --compare $BaselineCommit |
        Set-Content -LiteralPath $report -Encoding utf8
    if ($LASTEXITCODE -ne 0) { throw 'Blur comparison failed.' }
} finally { $env:DOTNET_TieredCompilation = $previousTiering; $env:MSBUILDDISABLENODEREUSE = $previousNodeReuse }
$data = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
if ($data.rows.Count -ne 6 -or ($data.rows | Where-Object { !$_.byteEqual })) { throw 'Missing blur pixel comparisons.' }
Write-Output "Six same-process blur-stroke comparisons passed: $report"
