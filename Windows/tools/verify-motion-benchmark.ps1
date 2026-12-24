$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../artifacts'
$ds = Join-Path $root 'ds-homelander-27s'
python -B "$PSScriptRoot/motion_audit.py" "$root/comic-intro-20261115/reference-opening.mp4" "$ds/DS_Homelander_27s_30fps_smooth.mp4" "$ds/DS_Homelander_27s_60fps.mp4" --plan "$root/bench_v6_decon/deconstruction.json" --out "$root/motion-audit" --flight 207 246
if ($LASTEXITCODE) { throw 'Motion audit failed' }
