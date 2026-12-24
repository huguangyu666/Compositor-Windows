param(
    [switch]$PythonLayer,
    [switch]$KeepEvidence,
    [switch]$ReleaseHealthCheck,
    [string]$RenderedBundle,
    [string]$AppPath = "$PSScriptRoot/../src/Compositor.App/bin/x64/Debug/net9.0-windows10.0.19041.0/win-x64/Compositor.App.exe",
    [string]$ServerPath = "$PSScriptRoot/Compositor.Mcp/bin/Debug/net9.0-windows10.0.19041.0/Compositor.Mcp.exe",
    [string]$FFmpeg = $env:FRAMESTAGE_FFMPEG
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $AppPath).Path
$server = (Resolve-Path -LiteralPath $ServerPath).Path
$client = (Resolve-Path -LiteralPath "$PSScriptRoot/verify-agent-media.mjs").Path
$node = (Get-Command node.exe).Source
if (!$FFmpeg) {
    $FFmpeg = @((Join-Path (Split-Path $app) 'MediaTools/ffmpeg.exe'), "$HOME/.vcut/bin/ffmpeg.exe") |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$FFmpeg) { $FFmpeg = (Get-Command ffmpeg.exe).Source }
}
$FFmpeg = (Resolve-Path -LiteralPath $FFmpeg).Path
$out = Join-Path (Split-Path $PSScriptRoot) ("artifacts/agent-media/" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
Write-Output "Evidence: $out"
$oldLog = $env:COMPOSITOR_LOG_DIRECTORY
$oldPrefs = $env:COMPOSITOR_PREFERENCES_DIRECTORY
$oldFFmpeg = $env:FRAMESTAGE_FFMPEG
$oldProject = $env:COMPOSITOR_UI_PROJECT
$oldSnapshot = $env:COMPOSITOR_UI_SNAPSHOT
$process = $null
$passed = $false
try {
    $env:COMPOSITOR_LOG_DIRECTORY = $out
    $env:COMPOSITOR_PREFERENCES_DIRECTORY = $out
    $env:FRAMESTAGE_FFMPEG = $FFmpeg
    $env:COMPOSITOR_UI_PROJECT = $null
    $env:COMPOSITOR_UI_SNAPSHOT = $null
    $probeArgument = if ($ReleaseHealthCheck) { '--health-check' } else { '--agent-media-probe' }
    $process = & "$PSScriptRoot/start-unpackaged-app.ps1" -FilePath $app -Argument $probeArgument
    $ready = Join-Path $out 'ready.json'
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $ready)) {
        if ($process.HasExited -or $timer.Elapsed.TotalSeconds -gt 45) { throw "No isolated editor ready signal. Check $out." }
        Start-Sleep -Milliseconds 150
    }
    $state = Get-Content -LiteralPath $ready -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($state.appPid -ne $process.Id -or !$state.documentToken -or $state.path) { throw 'Unexpected editor identity.' }
    $video = Join-Path $out 'external.mp4'
    if ($PythonLayer) { $video = Join-Path $out 'python-bundle' }
    if ($RenderedBundle) { $video = (Resolve-Path -LiteralPath $RenderedBundle).Path }
    & $node $client $server $process.Id $video $out $state.documentToken
    if ($LASTEXITCODE) { throw "External MCP verification failed. Check $out." }
    $passed = $true
} finally {
    $env:COMPOSITOR_LOG_DIRECTORY = $oldLog
    $env:COMPOSITOR_PREFERENCES_DIRECTORY = $oldPrefs
    $env:FRAMESTAGE_FFMPEG = $oldFFmpeg
    $env:COMPOSITOR_UI_PROJECT = $oldProject
    $env:COMPOSITOR_UI_SNAPSHOT = $oldSnapshot
    if ($process -and !$process.HasExited) {
        New-Item -ItemType File -Path (Join-Path $out 'done') | Out-Null
        if (!$process.WaitForExit(10000)) { Write-Warning "Probe PID $($process.Id) has not exited yet." }
    }
    if (!$KeepEvidence -and !$RenderedBundle -and (!$process -or $process.HasExited)) {
        try {
            . "$PSScriptRoot/media-probe-retention.ps1"
            $kind = if ($PythonLayer) { 'python' } else { 'media' }
            Complete-MediaProbe -Directory $out -Kind $kind -Passed $passed
        } catch { Write-Warning "Could not rotate media probe evidence. $($_.Exception.Message)" }
    }
}
