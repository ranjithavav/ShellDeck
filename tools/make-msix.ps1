<#
.SYNOPSIS
    Packages ShellDeck as an MSIX for the Microsoft Store, into dist\.

    For the Store, pass the three values from Partner Center (your app -> Product management ->
    Product identity). The Store signs the package itself, so the Store package is left unsigned:

        tools\make-msix.ps1 -IdentityName 12345RanjithAV.ShellDeck -Publisher "CN=1A2B3C4D-..." -PublisherDisplayName "Ranjith A V" -DisplayName Shell-Deck

    Without them it builds a test package with the publisher "CN=Ranjith A V" and signs it with the
    certificate from tools\make-signing-cert.ps1, for installing on this PC (see the README).

    Uses publish\ShellDeck.exe (run tools\build-release.ps1 first) and Microsoft's packaging tools from the
    Microsoft.Windows.SDK.BuildTools NuGet package, which it downloads once.
#>
param(
    [string]$IdentityName = 'RanjithAV.ShellDeck',
    [string]$Publisher = 'CN=Ranjith A V',
    [string]$PublisherDisplayName = 'Ranjith A V',
    # The app's name in the Store, Start menu and Settings: it must be a name reserved in Partner Center.
    [string]$DisplayName = 'ShellDeck',
    [string]$Exe = 'publish\ShellDeck.exe'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$forStore = $PSBoundParameters.ContainsKey('Publisher')

# Store versions have four parts and the last must be 0: 1.0.1 -> 1.0.1.0
[xml]$proj = Get-Content 'src\ShellDeck.App\ShellDeck.App.csproj'
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$parts = @($version.Split('.')) + @('0', '0', '0')
$packageVersion = ($parts[0..2] -join '.') + '.0'
if (-not (Test-Path $Exe)) { throw "$Exe not found: run tools\build-release.ps1 -NoPackage first." }

# Microsoft's packaging tools (makeappx, makepri, signtool), from NuGet.
$toolsVersion = '10.0.28000.3231'
$nuget = Join-Path $HOME ".nuget\packages\microsoft.windows.sdk.buildtools\$toolsVersion"
if (-not (Test-Path $nuget)) {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) 'shelldeck-sdk-tools'
    New-Item -ItemType Directory -Force $tmp | Out-Null
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageDownload Include="Microsoft.Windows.SDK.BuildTools" Version="[$toolsVersion]" /></ItemGroup>
</Project>
"@ | Set-Content (Join-Path $tmp 'Tools.csproj')
    dotnet restore (Join-Path $tmp 'Tools.csproj') -v q
    if ($LASTEXITCODE -ne 0) { throw 'Could not download Microsoft.Windows.SDK.BuildTools' }
}
$bin = Get-ChildItem (Join-Path $nuget 'bin') -Directory | Sort-Object Name -Descending | Select-Object -First 1
$bin = Join-Path $bin.FullName 'x64'
$makeappx = Join-Path $bin 'makeappx.exe'; $makepri = Join-Path $bin 'makepri.exe'; $signtool = Join-Path $bin 'signtool.exe'

# Lay out the package: the program, the logos, the manifest and the resource index for the logos.
$stage = Join-Path $root 'obj\msix'
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force (Join-Path $stage 'Images') | Out-Null
Copy-Item $Exe (Join-Path $stage 'ShellDeck.exe')
Copy-Item 'packaging\Images\*.png' (Join-Path $stage 'Images')
Copy-Item 'THIRD-PARTY-NOTICES.txt', 'LICENSE' $stage

$manifest = (Get-Content 'packaging\AppxManifest.xml' -Raw).
    Replace('$IdentityName$', $IdentityName).
    Replace('$Publisher$', [Security.SecurityElement]::Escape($Publisher)).
    Replace('$PublisherDisplayName$', [Security.SecurityElement]::Escape($PublisherDisplayName)).
    Replace('$DisplayName$', [Security.SecurityElement]::Escape($DisplayName)).
    Replace('$Version$', $packageVersion)
[IO.File]::WriteAllText((Join-Path $stage 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding $false))

$priConfig = Join-Path $root 'obj\priconfig.xml'
& $makepri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'makepri createconfig failed' }
& $makepri new /pr $stage /cf $priConfig /mn (Join-Path $stage 'AppxManifest.xml') /of (Join-Path $stage 'resources.pri') /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'makepri new failed' }

New-Item -ItemType Directory -Force 'dist' | Out-Null
$kind = if ($forStore) { 'store' } else { 'test' }
$msix = Join-Path $root "dist\ShellDeck-$version-$kind.msix"
& $makeappx pack /d $stage /p $msix /o | Select-String 'error|succeeded' | ForEach-Object { $_.Line }
if ($LASTEXITCODE -ne 0) { throw 'makeappx failed' }

if (-not $forStore) {
    $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
        Where-Object { $_.Subject -eq $Publisher -and $_.NotAfter -gt (Get-Date) -and $_.HasPrivateKey } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $cert) { throw "No certificate for $Publisher on this PC: run tools\make-signing-cert.ps1." }
    & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint /s My $msix | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'signtool failed' }
    Write-Host "Signed test package for this PC (publisher $Publisher)."
} else {
    Write-Host 'Store package (unsigned: the Store signs it). Upload it in Partner Center -> Packages.'
}
Write-Host "Package: $msix ($([math]::Round((Get-Item $msix).Length / 1MB, 1)) MB), version $packageVersion"
