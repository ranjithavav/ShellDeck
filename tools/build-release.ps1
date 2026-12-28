<#
.SYNOPSIS
    Builds the ShellDeck release into dist\:
      ShellDeck-<version>-portable.zip   ShellDeck.exe + a "data" folder (portable mode) + notices
      ShellDeck.exe                      the same program on its own, keeping data in %APPDATA%
      SHA256SUMS.txt                     checksums of both
      ShellDeck-signing.cer              the public certificate the .exe is signed with (if signed)

    Signs ShellDeck.exe when tools\make-signing-cert.ps1 has created a signing certificate on this PC.
    Options:
      -NoPackage          build (and sign locally, if possible) into publish\ only
      -Exe <path>         skip building: package this exe (the GitHub release workflow passes the one it built)
      -NoLocalSign        don't sign with this PC's self-made certificate
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
#>
param(
    [switch]$NoPackage,
    [string]$Exe,
    [switch]$NoLocalSign
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

[xml]$proj = Get-Content 'src\ShellDeck.App\ShellDeck.App.csproj'
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$publisher = ($proj.Project.PropertyGroup | Where-Object { $_.Company } | Select-Object -First 1).Company
Write-Host "ShellDeck $version"

$publish = Join-Path $root 'publish'
$cert = $null

if ($Exe) {
    $exe = (Resolve-Path $Exe).Path
} else {
    # The .NET SDK may be installed per-user without being on PATH.
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        $local = Join-Path $HOME '.dotnet'
        if (Test-Path (Join-Path $local 'dotnet.exe')) { $env:PATH = "$local;$env:PATH" }
        else { throw 'The .NET 10 SDK is needed: https://dotnet.microsoft.com/download' }
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'

    # Restore first: the notices are read from the downloaded packages' own licence files.
    dotnet restore src\ShellDeck.App -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed' }
    Write-Host 'Collecting third-party notices...'
    python -I tools\make-notices.py
    if ($LASTEXITCODE -ne 0) { throw 'make-notices.py failed' }

    if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
    Write-Host 'Publishing...'
    dotnet publish src\ShellDeck.App -c Release -o $publish -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    $exe = Join-Path $publish 'ShellDeck.exe'

    # Sign with the certificate from tools\make-signing-cert.ps1, if this PC has one.
    if (-not $NoLocalSign) {
        $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
            Where-Object { $_.Subject -eq "CN=$publisher" -and $_.NotAfter -gt (Get-Date) -and $_.HasPrivateKey } |
            Sort-Object NotAfter -Descending | Select-Object -First 1
    }
    if ($cert) {
        Write-Host "Signing as $($cert.Subject)..."
        $sig = Set-AuthenticodeSignature -FilePath $exe -Certificate $cert -HashAlgorithm SHA256
        if (-not $sig.SignerCertificate) { throw "Signing failed: $($sig.StatusMessage)" }
    } elseif (-not $NoLocalSign) {
        Write-Warning 'No signing certificate on this PC (run tools\make-signing-cert.ps1): ShellDeck.exe is not signed.'
    }
    if ($NoPackage) { Write-Host "Built $exe"; return }
}

$dist = Join-Path $root 'dist'
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
$stage = Join-Path $dist "ShellDeck-$version"
New-Item -ItemType Directory -Force (Join-Path $stage 'data') | Out-Null

Copy-Item $exe (Join-Path $stage 'ShellDeck.exe')
Copy-Item 'THIRD-PARTY-NOTICES.txt' $stage
@"
ShellDeck $version - SSH, SFTP and SCP client for Windows

Run ShellDeck.exe. Nothing needs installing.

Portable mode: because a folder named "data" sits next to ShellDeck.exe, your saved
sessions, credentials and settings are kept in it, so the whole folder can be carried
on a USB stick. Set a master password when asked, so the sessions open on any PC.
Delete the "data" folder to keep them in %APPDATA%\ShellDeck instead.

Terminals need the Microsoft Edge WebView2 Runtime, which comes with Windows 11 and
most Windows 10 PCs. ShellDeck offers the download page if it's missing.
"@ | Set-Content -Encoding UTF8 (Join-Path $stage 'README.txt')
"ShellDeck keeps its saved sessions (encrypted), settings and known server keys here." |
    Set-Content -Encoding UTF8 (Join-Path $stage 'data\About this folder.txt')

$zip = Join-Path $dist "ShellDeck-$version-portable.zip"
Compress-Archive -Path $stage -DestinationPath $zip
Copy-Item $exe (Join-Path $dist 'ShellDeck.exe')
if ($cert) { Export-Certificate -Cert $cert -FilePath (Join-Path $dist 'ShellDeck-signing.cer') -Type CERT | Out-Null }
Remove-Item -Recurse -Force $stage

$sums = Get-ChildItem $dist -File | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
}
$sums | Set-Content -Encoding ASCII (Join-Path $dist 'SHA256SUMS.txt')

Write-Host ''
Get-ChildItem $dist | ForEach-Object { '{0,-36} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
