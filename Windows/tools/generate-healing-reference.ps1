$ErrorActionPreference = 'Stop'
$portRoot = Split-Path -Parent $PSScriptRoot
$referenceRoot = Join-Path $portRoot 'artifacts/heal-reference'
$fixturePath = Join-Path $portRoot 'tests/Compositor.Core.Tests/Fixtures/spot-healing-reference.json'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw 'Install Visual Studio C++ build tools to regenerate the optional C reference fixtures.' }
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$installation) { throw 'No Visual Studio x64 C++ toolchain was found.' }
$vcvars = Join-Path $installation 'VC/Auxiliary/Build/vcvars64.bat'
New-Item -ItemType Directory -Path $referenceRoot -Force | Out-Null
$batch = @"
@echo off
call "$vcvars" >nul
if errorlevel 1 exit /b 1
cl /nologo /O2 /fp:precise /utf-8 /D_USE_MATH_DEFINES /LD ../../tools/HealingReference/wrapper.c ../../../Compositor/Rendering/HealPixels.c /Fe:heal-reference.dll /link /NOLOGO
"@
$batch | Set-Content -LiteralPath (Join-Path $referenceRoot 'build-reference.cmd') -Encoding ascii
Push-Location -LiteralPath $referenceRoot
try {
    & cmd.exe /c build-reference.cmd
    if ($LASTEXITCODE -ne 0) { throw 'The original C reference did not compile.' }
} finally { Pop-Location }
& dotnet run --project (Join-Path $PSScriptRoot 'HealingReference/HealingReference.csproj') --verbosity quiet -- (Join-Path $referenceRoot 'heal-reference.dll') $fixturePath
if ($LASTEXITCODE -ne 0) { throw 'Reference fixture generation failed.' }
