<#
.SYNOPSIS
    Makes this PC (your Windows account only) trust ShellDeck releases signed with ShellDeck-signing.cer,
    so they show "Ranjith A V" as a verified publisher instead of "Unknown publisher".

    Windows asks you to confirm adding the certificate. Only do this for a certificate you made yourself
    or got directly from its owner: every program signed with it will be trusted on this PC.

    To undo: certmgr.msc -> Trusted Root Certification Authorities and Trusted Publishers -> delete "Ranjith A V".
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\trust-signing-cert.ps1
#>
param([string]$CertificateFile = (Join-Path $PSScriptRoot 'ShellDeck-signing.cer'))
$ErrorActionPreference = 'Stop'

$cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $CertificateFile
Write-Host "Certificate: $($cert.Subject)  thumbprint $($cert.Thumbprint)  valid until $($cert.NotAfter.ToString('d'))"

# Root: so the signature counts as valid. TrustedPublisher: so Windows treats the signer as known.
Import-Certificate -FilePath $CertificateFile -CertStoreLocation Cert:\CurrentUser\Root | Out-Null
Import-Certificate -FilePath $CertificateFile -CertStoreLocation Cert:\CurrentUser\TrustedPublisher | Out-Null
Write-Host 'Done. Programs signed with this certificate now show it as a verified publisher for your account.'
