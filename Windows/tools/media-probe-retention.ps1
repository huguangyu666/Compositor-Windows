# Only manage completed, built-in probes. External bundles and old unmarked runs are permanent.
function Get-ProbeDigest([string]$Directory) {
    $base = (Get-Item -LiteralPath $Directory -Force)
    if ($base.Attributes -band [IO.FileAttributes]::ReparsePoint) { return }
    $items = @(Get-ChildItem -LiteralPath $base.FullName -Force -Recurse)
    if ($items.Where({ ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $_.Name -eq '.keep' }, 'First')) { return }
    $lines = foreach ($item in $items | Sort-Object FullName) {
        $relative = $item.FullName.Substring($base.FullName.Length + 1)
        if ($relative -eq '.probe-retention.json') { continue }
        $hash = if ($item.PSIsContainer) { 'dir' } else { (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash }
        "$hash $relative"
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [Convert]::ToBase64String($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))) }
    finally { $sha.Dispose() }
}

function Complete-MediaProbe([string]$Directory, [ValidateSet('media','python')]$Kind, [bool]$Passed) {
    $root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../artifacts/agent-media'))
    foreach ($folder in @((Split-Path $root -Parent), $root, $Directory)) {
        if ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return }
    }
    if ((Split-Path $Directory -Parent) -ne $root -or (Split-Path $Directory -Leaf) -notmatch '^[0-9a-f]{32}$') { return }
    if ($Kind -eq 'python') {
        foreach ($name in 'python-bundle','python-bundle-edit') {
            $bundle = Join-Path $Directory $name
            if (!(Test-Path -LiteralPath $bundle -PathType Container)) { continue }
            if ((Get-Item -LiteralPath $bundle -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
            foreach ($file in Get-ChildItem -LiteralPath $bundle -File -Filter '*.rgba') {
                if ($file.Name -match '^0000(?:[0-3][0-9]|4[0-7])\.rgba$' -and $file.Length -eq 921600 -and
                    !($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { Remove-Item -LiteralPath $file.FullName }
            }
        }
    }
    $digest = Get-ProbeDigest $Directory
    if (!$digest) { return }
    $category = "$Kind-$Passed"
    $marker = '.probe-retention.json'
    @{ category=$category; digest=$digest; run=(Split-Path $Directory -Leaf) } | ConvertTo-Json |
        Out-File -LiteralPath (Join-Path $Directory $marker) -Encoding utf8 -NoClobber
    $previous = foreach ($dir in Get-ChildItem -LiteralPath $root -Directory) {
        if ($dir.Name -notmatch '^[0-9a-f]{32}$' -or $dir.FullName -eq $Directory -or
            ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $file = Join-Path $dir.FullName $marker
        if (!(Test-Path -LiteralPath $file -PathType Leaf) -or ((Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $meta = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        if ($meta.category -eq $category -and $meta.run -eq $dir.Name -and $meta.digest) {
            [pscustomobject]@{ Path=$dir.FullName; Digest=$meta.digest; Time=(Get-Item -LiteralPath $file).LastWriteTimeUtc }
        }
    }
    # Keep the current and previous run in each category. Never prune edited evidence.
    foreach ($old in $previous | Sort-Object Time -Descending | Select-Object -Skip 1) {
        $path = (Resolve-Path -LiteralPath $old.Path).Path
        if ($path -eq $old.Path -and (Split-Path $path -Parent) -eq $root -and
            (Get-ProbeDigest $path) -ceq $old.Digest) {
            Remove-Item -LiteralPath $path -Recurse -Force
        }
    }
}


