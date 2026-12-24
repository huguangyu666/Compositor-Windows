param(
    [string]$BaselineRef = '3bdf264',
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_-]*$')][string]$EvidenceName = 'blur-sample-perf',
    [ValidateRange(0.1, 2.0)][double]$MaximumRatio = 0.85
)
$ErrorActionPreference = 'Stop'
$portRoot = Split-Path -Parent $PSScriptRoot
Push-Location (Join-Path $portRoot 'ci')
try {
    $commit = (& git rev-parse --verify "$BaselineRef^{commit}").Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Baseline must resolve to a local commit.' }
    $source = & git show "${commit}:Windows/src/Compositor.Core/Editing/GaussianBlurSample.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Baseline GaussianBlurSample source is missing.' }
    $baseline = Join-Path $portRoot 'artifacts/blur-sample-baseline'
    New-Item -ItemType Directory -Path $baseline -Force | Out-Null
    $file = Join-Path $baseline 'LegacyGaussianBlurSample.cs'
    ($source -join "`n").Replace('GaussianBlurSample', 'LegacyGaussianBlurSample') |
        Set-Content -LiteralPath $file -Encoding utf8
    $logs = Join-Path $portRoot "artifacts/$EvidenceName"
    New-Item -ItemType Directory -Path $logs -Force | Out-Null
    [ordered]@{
        baselineCommit = $commit
        sourceCommit = (& git rev-parse HEAD).Trim()
        productTreeDirty = [bool](((& git status --porcelain -- ../src ../tools) | Out-String).Trim())
        baselineSourceSha256 = (Get-FileHash -LiteralPath $file).Hash
        currentSourceSha256 = (Get-FileHash -LiteralPath (Join-Path $portRoot 'src/Compositor.Core/Editing/GaussianBlurSample.cs')).Hash
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $logs 'identity.json') -Encoding utf8
    & dotnet build (Join-Path $PSScriptRoot 'BlurSamplePerf/BlurSamplePerf.csproj') -c Release *> (Join-Path $logs 'build.log')
    if ($LASTEXITCODE -ne 0) { throw "Blur sample benchmark build failed; see $logs/build.log." }
    $program = Join-Path $PSScriptRoot 'BlurSamplePerf/bin/Release/net9.0-windows10.0.19041.0/BlurSamplePerf.dll'
    & dotnet $program $commit $MaximumRatio.ToString([Globalization.CultureInfo]::InvariantCulture) *> (Join-Path $logs 'result.json')
    $code = $LASTEXITCODE
    Get-Content -LiteralPath (Join-Path $logs 'result.json')
    if ($code -ne 0) { throw "Blur sample benchmark did not meet ratio $MaximumRatio; exit=$code." }
} finally { Pop-Location }
