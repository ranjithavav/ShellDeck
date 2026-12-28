<#
.SYNOPSIS
    Tests ShellDeck: SSH logins, shell, SFTP, SCP and the vault (tests\SmokeTests, against a throwaway SSH
    server on this PC), and that the terminal page shows text (in a hidden Microsoft Edge).
    Needs Node.js for the test server.

      -Exe <path>   also start this ShellDeck.exe for a few seconds, with an empty data folder of its own
#>
param([string]$Exe)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { $env:PATH = "$(Join-Path $HOME '.dotnet');$env:PATH" }
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw 'Node.js is needed to run the tests: https://nodejs.org' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

# Install scripts are off: the server needs only ssh2's plain JavaScript.
npm.cmd ci --prefix tests\ssh-server --ignore-scripts --no-audit --no-fund --loglevel=error
if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' }
dotnet run --project tests\SmokeTests -- tests\ssh-server\server.js
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }

node tests\terminal-page.js
if ($LASTEXITCODE -ne 0) { throw 'The terminal page test failed' }

if ($Exe) {
    $temp = Join-Path ([IO.Path]::GetTempPath()) ('shelldeck-check-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory "$temp\data" | Out-Null   # portable: never touches your own sessions
    $app = $null
    try {
        Copy-Item $Exe "$temp\ShellDeck.exe"
        $app = Start-Process "$temp\ShellDeck.exe" -PassThru
        $deadline = (Get-Date).AddSeconds(45)
        do { Start-Sleep -Milliseconds 500; $app.Refresh() } until ($app.HasExited -or $app.MainWindowTitle -or (Get-Date) -gt $deadline)
        if (-not $app.HasExited) { Start-Sleep 2; $app.Refresh() }
        if ($app.HasExited -or -not $app.MainWindowTitle -or (Test-Path "$temp\data\logs")) { throw 'FAIL  ShellDeck.exe does not start properly' }
        Write-Host 'PASS  ShellDeck.exe starts'
    } finally {
        if ($app -and -not $app.HasExited) { $app.Kill(); $app.WaitForExit() }
        Start-Sleep -Milliseconds 500
        Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
    }
}
exit 0
