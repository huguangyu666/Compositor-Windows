param(
    [string]$AppPath,
    [Parameter(Mandatory)][string]$RunDirectory,
    [string[]]$Roles = @('lead', 'maker-a', 'maker-b'),
    [switch]$Visible
)
$ErrorActionPreference = 'Stop'
$portRoot = Split-Path -Parent $PSScriptRoot
$defaultApp = Join-Path $portRoot 'src/Compositor.App/bin/x64/Debug/net9.0-windows10.0.19041.0/Compositor.App.exe'
$app = (Resolve-Path -LiteralPath $(if ($AppPath) { $AppPath } else { $defaultApp })).Path
$appDirectory = Split-Path -Parent $app
foreach ($required in @('Compositor.App.dll', 'Compositor.Core.dll', 'Compositor.Renderer.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $appDirectory $required) -PathType Leaf)) {
        throw "AppPath is not a runnable current build; missing $required in $appDirectory"
    }
}

$sourceCore = Join-Path $portRoot 'src/Compositor.Core/bin/x64/Debug/net9.0-windows10.0.19041.0/Compositor.Core.dll'
if ((Test-Path -LiteralPath $sourceCore -PathType Leaf) -and
    (Get-FileHash -LiteralPath $sourceCore -Algorithm SHA256).Hash -ne
    (Get-FileHash -LiteralPath (Join-Path $appDirectory 'Compositor.Core.dll') -Algorithm SHA256).Hash) {
    throw "AppPath contains a stale Compositor.Core.dll. Rebuild the app with -p:Platform=x64 and launch the outer net9.0 output directory, not its win-x64 subdirectory."
}

if (Get-Process Compositor.App -ErrorAction SilentlyContinue) {
    throw 'Close the existing Compositor.App processes before starting an isolated team run.'
}

$run = [System.IO.Path]::GetFullPath($RunDirectory)
New-Item -ItemType Directory -Path $run -Force | Out-Null
$startScript = Join-Path $PSScriptRoot 'start-unpackaged-app.ps1'
$entries = @()
try {
    foreach ($role in $Roles) {
        $process = & $startScript -FilePath $app -Visible:$Visible
        $entries += [ordered]@{
            role = $role
            pid = $process.Id
            hasExited = $false
        }
    }
    Start-Sleep -Seconds 4
    foreach ($entry in $entries) {
        $entry.hasExited = -not [bool](Get-Process -Id $entry.pid -ErrorAction SilentlyContinue)
    }
    $failed = @($entries | Where-Object { $_.hasExited })
    if ($failed.Count -gt 0) {
        throw "Compositor exited during startup: $($failed | ConvertTo-Json -Compress)"
    }
} catch {
    foreach ($entry in $entries) {
        if (!$entry.hasExited) { Stop-Process -Id $entry.pid -Force -ErrorAction SilentlyContinue }
    }
    throw
}

$entries | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'editors.json') -Encoding utf8
[ordered]@{
    app = $app
    coreSha256 = (Get-FileHash -LiteralPath (Join-Path $appDirectory 'Compositor.Core.dll') -Algorithm SHA256).Hash
    rendererSha256 = (Get-FileHash -LiteralPath (Join-Path $appDirectory 'Compositor.Renderer.dll') -Algorithm SHA256).Hash
    appSha256 = (Get-FileHash -LiteralPath (Join-Path $appDirectory 'Compositor.App.dll') -Algorithm SHA256).Hash
    sourceCommit = ((& git -C $portRoot rev-parse HEAD) | Out-String).Trim()
    productTreeDirty = [bool](((& git -C $portRoot status --porcelain -- src tools) | Out-String).Trim())
    startedAt = [DateTimeOffset]::UtcNow.ToString('o')
    editors = $entries
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $run 'editor-launch.json') -Encoding utf8

$entries | ConvertTo-Json
