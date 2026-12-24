param(
    [ValidateSet('Release', 'Debug')]
    [string[]]$Configuration = @('Release', 'Debug'),
    [string]$Subject = 'CN=Compositor Dev Signing',
    [switch]$Remove
)
<#
.SYNOPSIS
Signs the locally built Compositor.App.exe with a development certificate this machine trusts.

.DESCRIPTION
A freshly built Windows executable is unsigned, so Windows may greet the first launch with an
"unknown publisher" warning and wait for a click before the editor starts. This script creates a
self-signed code-signing certificate, marks it trusted for the current user, and signs the app so
local launches go straight through. It is development tooling for this machine only: nothing here
touches version control or CI, and no private key leaves the user's certificate store.

Run it again after every rebuild, because a new executable gets a new signature-less binary.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File Windows/tools/sign-local-build.ps1

.EXAMPLE
powershell -ExecutionPolicy Bypass -File Windows/tools/sign-local-build.ps1 -Configuration Debug

.EXAMPLE
powershell -ExecutionPolicy Bypass -File Windows/tools/sign-local-build.ps1 -Remove
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$thumbprints = @(Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
    Where-Object { $_.Subject -eq $Subject } | ForEach-Object { $_.Thumbprint })

if ($Remove) {
    foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
        foreach ($thumbprint in $thumbprints) {
            $path = 'Cert:\CurrentUser\' + $store + '\' + $thumbprint
            if (Test-Path -LiteralPath $path) {
                Remove-Item -LiteralPath $path -Force
                'removed ' + $store + ' ' + $thumbprint
            }
        }
    }
    if ($thumbprints.Count -eq 0) { 'no development certificate found for ' + $Subject }
    return
}

$cert = Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert -ErrorAction SilentlyContinue |
    Where-Object { $_.Subject -eq $Subject } | Select-Object -First 1
if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject `
        -KeyUsage DigitalSignature -KeyExportPolicy Exportable -NotAfter (Get-Date).AddYears(3) `
        -CertStoreLocation Cert:\CurrentUser\My
    'created certificate ' + $cert.Thumbprint
} else {
    'reusing certificate ' + $cert.Thumbprint
}

$cerPath = Join-Path ([System.IO.Path]::GetTempPath()) ('compositor-dev-signing-' + $cert.Thumbprint + '.cer')
Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
try {
    foreach ($store in @('Root', 'TrustedPublisher')) {
        $installed = Get-ChildItem -Path ('Cert:\CurrentUser\' + $store) -ErrorAction SilentlyContinue |
            Where-Object { $_.Thumbprint -eq $cert.Thumbprint }
        if (-not $installed) {
            Import-Certificate -FilePath $cerPath -CertStoreLocation ('Cert:\CurrentUser\' + $store) | Out-Null
            'trusted in CurrentUser\' + $store
        }
    }
} finally {
    Remove-Item -LiteralPath $cerPath -Force -ErrorAction SilentlyContinue
}

$signedAny = $false
foreach ($name in $Configuration) {
    # A plain `dotnet build -p:Platform=x64` writes under the framework folder; a
    # `-p:RuntimeIdentifier=win-x64` build adds another copy under win-x64. Sign both, otherwise the
    # unsigned twin is the one a shortcut or probe launcher picks up and Windows prompts on it.
    $base = 'src/Compositor.App/bin/x64/' + $name + '/net9.0-windows10.0.19041.0'
    foreach ($suffix in @('/win-x64/Compositor.App.exe', '/Compositor.App.exe')) {
        $exe = Join-Path $root ($base + $suffix)
        if (-not (Test-Path -LiteralPath $exe)) {
            'skip ' + $name + ': build it first (dotnet build Windows/src/Compositor.App/Compositor.App.csproj -c ' + $name + ' -p:Platform=x64)'
            continue
        }
        $signedAny = $true
        try {
            $result = Set-AuthenticodeSignature -FilePath $exe -Certificate $cert -HashAlgorithm SHA256
            $name + ' ' + $exe + ': ' + $result.Status
        } catch [System.IO.IOException] {
            $name + ' ' + $exe + ': file is in use; close the running editor and rerun'
        }
    }
}
if (-not $signedAny) { throw 'nothing to sign; build the app first' }
