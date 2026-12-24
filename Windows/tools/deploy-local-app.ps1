param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$Subject = 'CN=Compositor Dev Signing',
    [switch]$NoShortcut
)
<#
.SYNOPSIS
Deploys the freshly built editor outside the sandboxed workspace and creates a prompt-free shortcut.

.DESCRIPTION
The DSH workspace carries sandbox file permissions. Windows Explorer treats executables launched
from those folders as untrusted, so it shows the "unknown publisher / file from the Internet"
warning even after the binary is signed. Launching the same build from a normal user folder does
not prompt. This script copies the build to %LOCALAPPDATA%\CompositorApp\app, signs the copy with
the local development certificate and writes a desktop shortcut to it.

This is development tooling for this machine only. Re-run it after every build.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File Windows/tools/deploy-local-app.ps1

.EXAMPLE
powershell -ExecutionPolicy Bypass -File Windows/tools/deploy-local-app.ps1 -Configuration Debug
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root ('src/Compositor.App/bin/x64/' + $Configuration + '/net9.0-windows10.0.19041.0')
if (-not (Test-Path -LiteralPath (Join-Path $source 'Compositor.App.exe'))) {
    throw ('Build ' + $Configuration + ' first: dotnet build Windows/src/Compositor.App/Compositor.App.csproj -c ' + $Configuration + ' -p:Platform=x64')
}
$destination = Join-Path $env:LOCALAPPDATA 'CompositorApp\app'
Write-Output ('source      ' + $source)
Write-Output ('destination ' + $destination)

if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
New-Item -ItemType Directory -Path $destination -Force | Out-Null
Copy-Item -Path (Join-Path $source '*') -Destination $destination -Recurse -Force
Write-Output 'copied build output'

$exe = Join-Path $destination 'Compositor.App.exe'
$cert = Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
    Where-Object { $_.Subject -eq $Subject } | Select-Object -First 1
if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject `
        -KeyUsage DigitalSignature -KeyExportPolicy Exportable -NotAfter (Get-Date).AddYears(3) `
        -CertStoreLocation Cert:\CurrentUser\My
    Write-Output ('created certificate ' + $cert.Thumbprint)
}
$cerPath = Join-Path ([System.IO.Path]::GetTempPath()) ('compositor-dev-' + $cert.Thumbprint + '.cer')
Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
try {
    foreach ($store in @('Root', 'TrustedPublisher')) {
        $present = Get-ChildItem -Path ('Cert:\CurrentUser\' + $store) -ErrorAction SilentlyContinue |
            Where-Object { $_.Thumbprint -eq $cert.Thumbprint }
        if (-not $present) { Import-Certificate -FilePath $cerPath -CertStoreLocation ('Cert:\CurrentUser\' + $store) | Out-Null }
    }
} finally {
    Remove-Item -LiteralPath $cerPath -Force -ErrorAction SilentlyContinue
}
$signature = Set-AuthenticodeSignature -FilePath $exe -Certificate $cert -HashAlgorithm SHA256
Write-Output ('signature   ' + $signature.Status)

if (-not $NoShortcut) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    $link = Join-Path $desktop 'Compositor Dev.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($link)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $destination
    $shortcut.Description = 'Compositor for Windows (local development build)'
    $shortcut.Save()
    Write-Output ('shortcut    ' + $link)
}
Write-Output 'done: launch the shortcut or the copy above; the workspace build path is not launchable without the Windows prompt'
