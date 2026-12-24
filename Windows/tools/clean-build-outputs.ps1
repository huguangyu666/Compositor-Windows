param([switch]$Apply)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
function Assert-LocalFolder([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unsafe folder: $Path" }
}
Assert-LocalFolder $root
$rows = foreach ($area in 'src','tests','tools') {
    $base = Join-Path $root $area
    Assert-LocalFolder $base
    foreach ($project in Get-ChildItem -LiteralPath $base -Directory) {
        if ($project.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
        if (!(Get-ChildItem -LiteralPath $project.FullName -File -Filter '*.csproj')) { continue }
        foreach ($name in 'bin','obj') {
            if ($name -eq 'bin' -and $project.Name -in 'Compositor.App','Compositor.Mcp') { continue }
            $target = Join-Path $project.FullName $name
            if (!(Test-Path -LiteralPath $target)) { continue }
            Assert-LocalFolder $target
            $full = (Resolve-Path -LiteralPath $target).Path
            if ($full -ne $target -or !$full.StartsWith($root + '\',[StringComparison]::OrdinalIgnoreCase)) { throw $full }
            $items = @(Get-ChildItem -LiteralPath $full -Force -Recurse)
            if ($items.Where({ $_.Attributes -band [IO.FileAttributes]::ReparsePoint },'First')) { throw "Linked content: $full" }
            $tracked = git -C $root ls-files -- "$area/$($project.Name)/$name"
            if ($LASTEXITCODE -or $tracked) { throw "Cannot establish untracked output: $full" }
            $bytes = ($items | Where-Object { !$_.PSIsContainer } | Measure-Object Length -Sum).Sum
            [pscustomobject]@{Path=$full; Bytes=$bytes}
        }
    }
}
$rows | Sort-Object Bytes -Descending | Format-Table -AutoSize
if ($Apply) {
    foreach ($row in $rows) {
        Assert-LocalFolder $row.Path
        Remove-Item -LiteralPath $row.Path -Force -Recurse
    }
}
[pscustomobject]@{Applied=[bool]$Apply; Folders=@($rows).Count; Bytes=($rows | Measure-Object Bytes -Sum).Sum}

