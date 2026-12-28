<#
.SYNOPSIS
    Creates a free, self-signed code-signing certificate for ShellDeck releases (once per PC).

    The certificate and its private key go into your personal certificate store (Current User\Personal).
    The private key can't be exported, so it never leaves this PC. The public part is saved as
    tools\ShellDeck-signing.cer, which is what other PCs need in order to trust your signature.

    Windows doesn't trust a self-made certificate by itself. On each PC where ShellDeck should show
    "Ranjith A V" as a verified publisher, run tools\trust-signing-cert.ps1 once.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\make-signing-cert.ps1
#>
param([string]$Publisher = 'Ranjith A V')
$ErrorActionPreference = 'Stop'
$subject = "CN=$Publisher"
$cerPath = Join-Path $PSScriptRoot 'ShellDeck-signing.cer'

$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -eq $subject -and $_.NotAfter -gt (Get-Date).AddDays(30) } |
    Sort-Object NotAfter -Descending | Select-Object -First 1

if ($cert) {
    Write-Host "Using the existing certificate $($cert.Thumbprint) (valid until $($cert.NotAfter.ToString('d')))."
} else {
    $cert = New-SelfSignedCertificate -Subject $subject -FriendlyName "ShellDeck code signing ($Publisher)" `
        -Type CodeSigningCert -CertStoreLocation Cert:\CurrentUser\My `
        -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 `
        -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(5)
    Write-Host "Created certificate $($cert.Thumbprint) for '$Publisher', valid until $($cert.NotAfter.ToString('d'))."
}

Export-Certificate -Cert $cert -FilePath $cerPath -Type CERT | Out-Null
Write-Host "Public certificate saved to $cerPath"
