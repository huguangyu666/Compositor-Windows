param([string]$Baseline = '89ac9aa')
$ErrorActionPreference = 'Stop'
$portDirectory = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$scratchDirectory = [System.IO.Path]::GetFullPath((Join-Path $portDirectory 'artifacts/effects-benchmark'))
if (-not $scratchDirectory.StartsWith($portDirectory + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) { throw 'Scratch path escaped Windows workspace' }
New-Item -ItemType Directory -Path $scratchDirectory -Force | Out-Null
$baselineSource = & git -C $portDirectory show "${Baseline}:Windows/src/Compositor.Core/Compositing/LayerEffectsRenderer.cs"
if ($LASTEXITCODE -ne 0) { throw 'Could not read baseline renderer' }
$sourceText = $baselineSource -join [Environment]::NewLine
if (-not $sourceText.Contains('public static class LayerEffectsRenderer')) { throw 'Unsupported baseline renderer' }
$sourceText.Replace('public static class LayerEffectsRenderer', 'public static class LegacyLayerEffectsRenderer') |
    Set-Content -LiteralPath (Join-Path $scratchDirectory 'LegacyLayerEffectsRenderer.cs') -Encoding UTF8
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0-windows10.0.19041.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
  <ItemGroup><ProjectReference Include="../../src/Compositor.Core/Compositor.Core.csproj" /><Compile Include="../../tools/EffectsPerf/Program.cs" /></ItemGroup>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $scratchDirectory 'EffectsBenchmark.csproj') -Encoding UTF8
& dotnet run --project (Join-Path $scratchDirectory 'EffectsBenchmark.csproj') --configuration Release
if ($LASTEXITCODE -ne 0) { throw 'Effects benchmark failed' }
