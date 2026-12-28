<#
.SYNOPSIS
    Updates everything ShellDeck is built from, tests it and publishes a new release on GitHub, in one go:

      1. updates the NuGet packages, xterm.js and (if it lives in %USERPROFILE%\.dotnet) the .NET SDK
      2. stops if a package has a known vulnerability, the build fails or a test fails (tools\test.ps1)
      3. raises the version (1.0.1 -> 1.0.2), commits and pushes to main
      4. waits for GitHub's build of that commit, then pushes the version tag
      5. waits for GitHub to publish the release, and prints its address

    If there is nothing new, it does nothing. If a step fails before the commit, it puts the files back.
    Packages stay within their major version (6.x), because a new major version can need code changes;
    newer major versions are listed so you can look at them.

      -DryRun           steps 1 and 2 only, then put the files back: nothing is committed or published
      -Force            release even if there is nothing to update (to publish your own changes)
      -Version 1.1.0    use this version instead of raising the last number
      -IncludeMajor     also take new major versions

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File tools\update-and-release.ps1 -DryRun
#>
param(
    [switch]$DryRun,
    [switch]$Force,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [switch]$IncludeMajor
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$repo = 'ranjithavav/ShellDeck'
$app = 'src\ShellDeck.App\ShellDeck.App.csproj'
$projects = $app, 'src\ShellDeck.Core\ShellDeck.Core.csproj', 'src\ShellDeck.Ssh\ShellDeck.Ssh.csproj'
$terminal = 'src\ShellDeck.App\Terminal'
$xtermFile = 'tools\xterm-version.json'
$touched = $projects + @("$terminal\xterm.js", "$terminal\xterm.css", "$terminal\addon-fit.js", "$terminal\LICENSE", $xtermFile, 'THIRD-PARTY-NOTICES.txt')

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Assert-Ok($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed" } }
function Edit-File($path, $old, $new) {
    # Keeps the file's own encoding mark and line endings.
    $bytes = [IO.File]::ReadAllBytes((Join-Path $root $path))
    $bom = $bytes.Length -gt 2 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB
    $text = [IO.File]::ReadAllText((Join-Path $root $path))
    if (-not $text.Contains($old)) { throw "$path does not contain: $old" }
    [IO.File]::WriteAllText((Join-Path $root $path), $text.Replace($old, $new), (New-Object Text.UTF8Encoding $bom))
}
function Wait-Build($ref, $sha) {
    # The run appears a few seconds after the push.
    for ($i = 0; $i -lt 30; $i++) {
        $runs = gh run list -R $repo --workflow release.yml --branch $ref --commit $sha --event push --limit 1 --json databaseId | ConvertFrom-Json
        if ($runs) { break }
        Start-Sleep 4
    }
    if (-not $runs) { throw "GitHub did not start a build for ${ref}: see https://github.com/$repo/actions" }
    $id = @($runs)[0].databaseId
    Write-Host "https://github.com/$repo/actions/runs/$id"
    gh run watch $id -R $repo --exit-status --interval 15 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "GitHub's build failed: https://github.com/$repo/actions/runs/$id" }
}

# ---- Is everything ready?
Step 'Checking the repository'
foreach ($tool in 'git', 'gh', 'node', 'python') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is needed but was not found." }
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { $env:PATH = "$(Join-Path $HOME '.dotnet');$env:PATH" }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'The .NET 10 SDK is needed: https://dotnet.microsoft.com/download' }
if (git status --porcelain) { throw 'There are uncommitted changes. Commit or undo them first, so they are not released by accident.' }
if ((git branch --show-current) -ne 'main') { throw 'Switch to the main branch first.' }
git fetch --quiet --tags origin; Assert-Ok 'git fetch'
if ((git rev-parse HEAD) -ne (git rev-parse origin/main)) { throw 'main differs from GitHub. Push or pull first.' }
if (-not $DryRun) { gh auth status --hostname github.com | Out-Null; Assert-Ok 'GitHub sign-in check (run: gh auth login)' }

[xml]$proj = Get-Content $app
$current = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $Version) { $v = [version]$current; $Version = '{0}.{1}.{2}' -f $v.Major, $v.Minor, ($v.Build + 1) }
if ([version]$Version -le [version]$current) { throw "Version $Version is not newer than $current." }
if (git tag --list "v$Version") { throw "The tag v$Version already exists." }

$changes = @()
$held = @()
$committed = $false
try {
    # ---- .NET: its runtime is inside ShellDeck.exe, so a .NET security update needs a new release.
    Step 'Looking for updates'
    $net = (Invoke-RestMethod 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json').'releases-index' |
        Where-Object { $_.'channel-version' -eq '10.0' }
    $shipped = [regex]::Match([IO.File]::ReadAllText("$root\THIRD-PARTY-NOTICES.txt"), '\.NET runtime (\d+\.\d+\.\d+)').Groups[1].Value
    if ([version]$net.'latest-runtime' -gt [version]$shipped) {
        $changes += ".NET runtime $shipped -> $($net.'latest-runtime')"
        if (-not ((dotnet --list-sdks) -match "^$([regex]::Escape($net.'latest-sdk')) ")) {
            $dotnetDir = Split-Path (Get-Command dotnet).Source
            if ($dotnetDir -ne (Join-Path $HOME '.dotnet')) { throw "Update the .NET SDK to $($net.'latest-sdk') first: https://dotnet.microsoft.com/download" }
            Write-Host "Installing .NET SDK $($net.'latest-sdk')..."
            $installer = Join-Path ([IO.Path]::GetTempPath()) "dotnet-install-$([Guid]::NewGuid().ToString('N')).ps1"
            try {
                Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer -UseBasicParsing
                $sig = Get-AuthenticodeSignature $installer
                if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw 'The .NET installer script is not signed by Microsoft.' }
                powershell -NoProfile -ExecutionPolicy Bypass -File $installer -Version $net.'latest-sdk' -InstallDir $dotnetDir -NoPath
                Assert-Ok '.NET SDK install'
            } finally { Remove-Item $installer -ErrorAction SilentlyContinue }
        }
    }

    # ---- NuGet packages
    foreach ($p in $projects) {
        dotnet restore $p -v q; Assert-Ok "restoring $p"
        $queries = if ($IncludeMajor) { , @() } else { @('--highest-minor'), @() }
        $first = $true
        foreach ($q in $queries) {
            $json = dotnet list $p package --outdated --format json @q | Out-String; Assert-Ok "looking for updates to $p"
            foreach ($pkg in @(($json | ConvertFrom-Json).projects.frameworks.topLevelPackages | Where-Object { $_ })) {
                if ($pkg.latestVersion -notmatch '^\d') { continue }
                if ($first) {
                    if ($pkg.latestVersion -eq $pkg.requestedVersion) { continue }
                    Edit-File $p "Include=`"$($pkg.id)`" Version=`"$($pkg.requestedVersion)`"" "Include=`"$($pkg.id)`" Version=`"$($pkg.latestVersion)`""
                    $changes += "$($pkg.id) $($pkg.requestedVersion) -> $($pkg.latestVersion)"
                } elseif ($pkg.latestVersion.Split('.')[0] -ne $pkg.requestedVersion.Split('.')[0]) {
                    $held += "$($pkg.id) $($pkg.latestVersion) (using $($pkg.requestedVersion))"
                }
            }
            $first = $false
        }
    }

    # ---- xterm.js (npm checks each download against the registry's checksum)
    $xterm = Get-Content $xtermFile -Raw | ConvertFrom-Json
    $files = @{ '@xterm/xterm' = @{ 'lib/xterm.js' = 'xterm.js'; 'css/xterm.css' = 'xterm.css'; 'LICENSE' = 'LICENSE' }
                '@xterm/addon-fit' = @{ 'lib/addon-fit.js' = 'addon-fit.js' } }
    $latest = @{}
    foreach ($name in $files.Keys) { $latest[$name] = (npm.cmd view $name version | Out-String).Trim(); Assert-Ok "looking up $name" }
    $newMajor = $latest['@xterm/xterm'].Split('.')[0] -ne $xterm.'@xterm/xterm'.Split('.')[0]
    if ($newMajor -and -not $IncludeMajor) {
        $held += "xterm.js $($latest['@xterm/xterm']) (using $($xterm.'@xterm/xterm'))"   # its add-ons go with it
    } else {
        foreach ($name in $files.Keys) {
            $old = $xterm.$name; $new = $latest[$name]
            if ([version]$new -le [version]$old) { continue }
            $temp = Join-Path ([IO.Path]::GetTempPath()) "shelldeck-npm-$([Guid]::NewGuid().ToString('N'))"
            New-Item -ItemType Directory $temp | Out-Null
            try {
                npm.cmd pack "$name@$new" --pack-destination $temp --ignore-scripts --silent | Out-Null; Assert-Ok "downloading $name"
                & "$env:SystemRoot\System32\tar.exe" -xf (Get-ChildItem $temp -Filter *.tgz).FullName -C $temp; Assert-Ok "unpacking $name"
                foreach ($f in $files[$name].GetEnumerator()) { Copy-Item (Join-Path "$temp\package" $f.Key) (Join-Path $terminal $f.Value) }
            } finally { Remove-Item -Recurse -Force $temp }
            Edit-File $xtermFile "`"$name`": `"$old`"" "`"$name`": `"$new`""
            $changes += "$name $old -> $new"
        }
    }

    if ($held) { Write-Host 'New major versions, not taken (-IncludeMajor takes them):'; $held | Select-Object -Unique | ForEach-Object { Write-Host "  $_" } }
    if ($changes) { Write-Host 'Updates:'; $changes | ForEach-Object { Write-Host "  $_" } }
    elseif (-not $Force) { Write-Host 'Everything is up to date: no release needed. (-Force releases anyway.)'; return }
    else { Write-Host 'Nothing to update; releasing anyway (-Force).' }

    # ---- Build and test exactly what will be released
    Step "Building ShellDeck $Version"
    Edit-File $app "<Version>$current</Version>" "<Version>$Version</Version>"
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-release.ps1 -NoPackage -NoLocalSign; Assert-Ok 'The build'

    Step 'Checking for known vulnerabilities'
    $json = dotnet list $app package --vulnerable --include-transitive --format json | Out-String; Assert-Ok 'The vulnerability check'
    $bad = @(($json | ConvertFrom-Json).projects.frameworks | Where-Object { $_ } | ForEach-Object { $_.topLevelPackages; $_.transitivePackages } | Where-Object { $_.vulnerabilities })
    if ($bad) { throw "Known vulnerabilities in: $(($bad | ForEach-Object { "$($_.id) $($_.resolvedVersion)" }) -join ', ')" }
    Write-Host 'None.'

    Step 'Testing'
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\test.ps1 -Exe publish\ShellDeck.exe; Assert-Ok 'The tests'

    if ($DryRun) { Write-Host "`nDry run: ShellDeck $Version builds and passes its tests. Nothing was committed or published." -ForegroundColor Green; return }

    # ---- Commit, push, release
    Step 'Pushing to GitHub'
    $message = Join-Path ([IO.Path]::GetTempPath()) "shelldeck-commit-$([Guid]::NewGuid().ToString('N')).txt"
    $body = if ($changes) { "Updates:`n" + (($changes | ForEach-Object { "- $_" }) -join "`n") } else { 'No package updates.' }
    [IO.File]::WriteAllText($message, "ShellDeck $Version`n`n$body`n")
    try {
        git add -- $touched; Assert-Ok 'git add'
        git commit --quiet -F $message; Assert-Ok 'git commit'
        $committed = $true
    } finally { Remove-Item $message }
    git push --quiet origin main; Assert-Ok 'git push'
    $sha = git rev-parse HEAD
    Step "Waiting for GitHub's build"
    Wait-Build 'main' $sha
    Step "Publishing v$Version"
    git tag -a "v$Version" -m "ShellDeck $Version"; Assert-Ok 'git tag'
    git push --quiet origin "v$Version"; Assert-Ok 'pushing the tag'
    Wait-Build "v$Version" $sha
    $url = gh release view "v$Version" -R $repo --json url -q .url; Assert-Ok 'Finding the release'
    Write-Host "`nReleased ShellDeck ${Version}: $url" -ForegroundColor Green
} catch {
    if ($committed) { Write-Host "`nStopped after the commit for $Version. Fix the problem, then see 'git status' and $("https://github.com/$repo/actions")." -ForegroundColor Yellow }
    throw
} finally {
    # The tree was clean at the start, so this only undoes what this script changed.
    if (-not $committed) { git restore --staged --worktree -- $touched }
}
