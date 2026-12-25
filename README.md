# ShellDeck

A portable SSH, SFTP and SCP client for Windows, in the spirit of Solar-PuTTY.
It uses its own SSH engine ([SSH.NET](https://github.com/sshnet/SSH.NET)), not PuTTY,
with an [xterm.js](https://xtermjs.org) terminal hosted in WebView2.

Open source under the [MIT licence](LICENSE). Developed by Ranjith A V.

![ShellDeck: saved sessions in folders, and a terminal where a saved health-check script ran after connecting](docs/screenshots/terminal-dark.png)

## Features

- **Tabs**: one connection per tab, automatic reconnect, keyboard shortcuts.
- **Saved sessions** in folders, with search, and reusable credentials and private keys, all kept in an
  encrypted vault (your Windows account or a master password).
- **Scripts** that type commands for you after connecting, or whenever you pick them; a **command palette**
  (Ctrl+Shift+P) to find and run them, or send a command to every open terminal.
- **SFTP and SCP** file browser: two panes, drag and drop, a transfer queue, and editing server files in place.
- **Windows Search** and taskbar jump list find saved sessions.
- **Light and dark themes**, eight terminal colour schemes, your choice of font.
- **Portable**: one `.exe`, nothing to install; keep it on a USB stick with its `data` folder.
- **Private**: no telemetry, accounts or update checks. It connects only to your servers.

| File browser | Command palette | Light theme |
|---|---|---|
| ![Two-pane SFTP file browser](docs/screenshots/files.png) | ![Command palette finding a saved script](docs/screenshots/palette.png) | ![Light theme](docs/screenshots/terminal-light.png) |

## Download

Get the latest version from [**Releases**](https://github.com/ranjithavav/ShellDeck/releases/latest):

- `ShellDeck-<version>-portable.zip`: unzip anywhere and run `ShellDeck.exe`. Sessions are kept in the
  `data` folder next to it, so the whole folder can travel on a USB stick.
- `ShellDeck.exe`: the program on its own; sessions are kept in `%APPDATA%\ShellDeck`.

Needs 64-bit Windows 10 or 11. Terminals use the Microsoft Edge WebView2 Runtime, which Windows 11 and
most Windows 10 PCs already have. `SHA256SUMS.txt` lists checksums to verify a download
(`Get-FileHash ShellDeck.exe`).

Releases aren't code-signed yet (signing through SignPath Foundation is planned), so Windows SmartScreen may
warn that the publisher is unknown: choose **More info → Run anyway**. To update, close ShellDeck and replace
`ShellDeck.exe` with the new one; your sessions and settings are kept.

## How it was built

- [x] **1. Basic terminal**: connect with a password or private key, full xterm terminal, host key checks
- [x] **2. Saved sessions and credentials**: sidebar with folders and search, reusable credentials, encrypted vault, master password
- [x] **3. Tabs**: one connection per tab, automatic reconnect, keyboard shortcuts, drag to reorder
- [x] **4. SFTP and SCP**: two-pane file browser, transfer queue, edit server files in place
- [x] **5. Scripts**: commands typed in automatically after connecting, or run from the toolbar
- [x] **6. Windows integration and more**: Windows Search and jump list, light/dark themes and terminal colours, command palette, security review
- [x] **7. Polish and packaging**: icon, About box with licences, remembered window layout, crash log, release zip

## Build and run

Users need nothing installed: `ShellDeck.exe` is self-contained. Terminals use the Microsoft Edge
WebView2 Runtime, which comes with Windows 11 and most Windows 10 PCs; if it's missing, ShellDeck says
so at start and offers the download page (file transfers work without it).

Building needs the .NET 10 SDK (and Python for the notices file):

```powershell
dotnet run --project src/ShellDeck.App
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
```

The release script writes `dist\`:

| File | What it is |
|---|---|
| `ShellDeck-<version>-portable.zip` | `ShellDeck.exe`, a `data` folder (portable mode), README and licences |
| `ShellDeck.exe` | the program on its own; keeps data in `%APPDATA%\ShellDeck` |
| `SHA256SUMS.txt` | checksums of the files |

| `ShellDeck-signing.cer` | the public certificate the `.exe` is signed with |

## Releases and signing

Official releases are built by GitHub Actions ([release.yml](.github/workflows/release.yml)), not on a
personal PC. Every push and pull request is built; pushing a version tag publishes a release:

1. Set `<Version>` in `src/ShellDeck.App/ShellDeck.App.csproj` (the workflow refuses a tag that doesn't match).
2. Commit, then `git tag v1.1.0` and `git push origin main v1.1.0`.
3. The release appears under **Releases** with the zip, the exe and their checksums.

### Updating packages and releasing in one go

`tools\update-and-release.ps1` does all of the above by itself: it updates the NuGet packages, xterm.js and the
.NET SDK, checks for known vulnerabilities, builds, runs the tests, raises the version, pushes to `main`, and
once GitHub's build passes, pushes the tag that publishes the release. It needs Git, Node.js, Python and a
signed-in [GitHub CLI](https://cli.github.com). If nothing is new it does nothing; if a check fails, nothing is
published.

```powershell
powershell -ExecutionPolicy Bypass -File tools\update-and-release.ps1 -DryRun   # try it: publishes nothing
powershell -ExecutionPolicy Bypass -File tools\update-and-release.ps1           # update and publish
```

`-Force` releases your own changes when no package is new, `-Version 1.1.0` picks the version, and
`-IncludeMajor` takes new major versions, which are otherwise only listed. Run it after each monthly .NET
update (the second Tuesday), since the .NET runtime is built into `ShellDeck.exe`. The Microsoft Store and
winget versions are submitted separately.

`tools\test.ps1` runs just the tests (`tests/`): logins, shell, SFTP and SCP against a throwaway SSH server on
this PC, the vault, and the terminal page.

### Signing

Releases are signed through [SignPath Foundation](https://signpath.org/) (free for open-source projects),
under the [code signing policy](CODE_SIGNING_POLICY.md). Until the project is approved, releases are
published unsigned. Once it is, add these under **Settings → Secrets and variables → Actions**:

| Name | Kind | Value |
|---|---|---|
| `SIGNPATH_API_TOKEN` | secret | API token of a SignPath CI user with submitter rights |
| `SIGNPATH_ORGANIZATION_ID` | variable | your SignPath organization ID |
| `SIGNPATH_PROJECT_SLUG` | variable | the SignPath project slug, such as `ShellDeck` |
| `SIGNPATH_POLICY_SLUG` | variable | the signing policy slug, usually `release-signing` |

In SignPath, the project's artifact configuration must describe a zip containing one PE file,
`ShellDeck.exe` (GitHub wraps uploaded build files in a zip). Each signing request then waits for an
approver to accept it in SignPath (up to an hour).

### Signing on your own PC

**Signing.** The release script signs `ShellDeck.exe` with a free, self-made certificate
("Ranjith A V"), created once per PC with `tools\make-signing-cert.ps1`. Its private key can't be
exported, so it never leaves this PC. Windows doesn't trust a self-made certificate on its own, so each PC
where ShellDeck should show **Ranjith A V** as publisher (instead of "Unknown publisher") needs this once:

```powershell
powershell -ExecutionPolicy Bypass -File tools\trust-signing-cert.ps1   # Windows asks you to confirm
```

On a PC that has only the release files, use `-CertificateFile path\to\ShellDeck-signing.cer`. Only trust
a certificate you made or got from its owner. To undo, open `certmgr.msc` and delete "Ranjith A V" from
*Trusted Root Certification Authorities* and *Trusted Publishers*. On other people's PCs, a download still
gets the SmartScreen warning (**More info → Run anyway**); only a certificate from a trusted
certificate authority removes it.

`tools\make-icon.py` redraws the icon and `tools\make-notices.py` rebuilds `THIRD-PARTY-NOTICES.txt`
from the packages' own licence files (the release script runs it).

Command line (pre-fills the quick connect dialog):

```powershell
ShellDeck.exe user@host[:port] [-p port] [-i C:\path\to\key]
```

## Microsoft Store package

`tools/make-msix.ps1` packages `publish/ShellDeck.exe` (from `tools/build-release.ps1 -NoPackage`) as an MSIX,
using `packaging/AppxManifest.xml` and the logos in `packaging/Images` (made by `tools/make-icon.py`).
Microsoft's packaging tools come from the `Microsoft.Windows.SDK.BuildTools` NuGet package, downloaded once.

- **For the Store**, pass the identity from Partner Center (your app → Product management → Product identity):
  `tools\make-msix.ps1 -IdentityName <Package/Identity/Name> -Publisher "<Package/Identity/Publisher>" -PublisherDisplayName "Ranjith A V" -DisplayName "<reserved name>"`.
  The result, `dist/ShellDeck-<version>-store.msix`, is unsigned; the Store signs it.
- **Without them**, it makes `dist/ShellDeck-<version>-test.msix`, signed with your own certificate, for
  installing on a PC that trusts that certificate.

Installed from the Store, ShellDeck keeps its data in the package's own folder (Windows removes it on
uninstall), ignores a `data` folder, and doesn't write Start menu shortcuts (the Store adds its own entry);
the taskbar jump list still lists recent sessions. Listing text, age-rating answers and certification notes
are in [docs/store-listing.md](docs/store-listing.md); the privacy policy is [PRIVACY.md](PRIVACY.md).

## Contributing

Bug reports and pull requests are welcome. Please keep changes small and focused, explain the user-visible
effect, and don't add network connections, telemetry or new dependencies without discussing them first in
an issue. By contributing you agree that your contribution is released under the MIT licence.

## Using it

| Action | How |
|---|---|
| Connect to a saved session | Double-click it, or select it and press Enter. Each connection opens in its own tab. |
| New session / folder | **New session** and the folder button in the sidebar, or right-click the tree |
| Edit, duplicate, delete | Right-click a session (F2 edits, Del deletes) |
| Move a session | Edit it and change its folder (use `/` for subfolders, such as `Production/Web`) |
| Search | Type in the sidebar's search box (Ctrl+F); matches names, hosts and folders |
| Credentials and keys | The key button in the sidebar |
| Quick connect without saving | **Quick connect**, the **+** after the tabs, or Ctrl+Shift+T |
| Copy / paste | Select text and right-click to copy; right-click with no selection pastes. Ctrl+Shift+C / Ctrl+Shift+V also work. Plain Ctrl+C goes to the server. Pasting several lines asks first, since each line runs as it arrives. |
| Run a saved command | Ctrl+Shift+P opens the command palette (see below) |
| Theme, terminal colours, font | Gear button → **Settings…** |
| Reconnect | Press Enter after a session ends, or the **Reconnect** button |

### Tabs

| Action | How |
|---|---|
| New tab (quick connect) | Ctrl+Shift+T (or Ctrl+Shift+N) |
| Close tab | Ctrl+Shift+W, the × on the tab, or middle-click it |
| Duplicate tab | Ctrl+Shift+D |
| Terminal ⇄ files | Ctrl+Shift+F |
| Command palette | Ctrl+Shift+P |
| Next / previous tab | Ctrl+Tab / Ctrl+Shift+Tab |
| Go to tab 1–8 / last tab | Alt+1…Alt+8 / Alt+9 |
| Reorder | Drag a tab |
| More | Right-click a tab: rename, reconnect, disconnect, edit saved session, close others, close to the right |

Plain Ctrl+letter keys (Ctrl+C, Ctrl+W, Ctrl+D…) always go to the server; ShellDeck's shortcuts use Ctrl+Shift or Alt.

The dot on each tab shows its state: green connected, amber connecting, red failed, gray disconnected.
A tab whose title turns blue has new output you haven't seen.

**Dropped connections** reconnect by themselves: ShellDeck retries after 2, 5 and 10 seconds
(press Enter to retry at once, Esc to stop). It doesn't retry after a failed login or when you typed
`exit`; press Enter in that tab to reconnect. Closing the window asks first if any tab is still connected.

### Scripts

A script is a list of commands that ShellDeck types into the terminal for you. Write them under
**Scripts → Manage scripts…** in the toolbar. To run scripts every time a saved session connects (and
reconnects), tick them under **Run after connecting** when editing the session; they run in the order
listed. To run one now, pick it from the **Scripts** menu. While a script runs, the status bar shows the
line it's on and the Scripts menu offers **Stop**.

Each line is typed and followed by Enter. Before typing the next line, ShellDeck waits for the previous
command to finish (the shell prompt comes back), so slow commands don't get overtaken. Lines starting
with `#` are notes. A few `#!` lines do more:

| Line | Does |
|---|---|
| `#!wait 2` | Pause 2 seconds |
| `#!expect text` | Wait until the server prints the text, such as `#!expect password for` (use quotes to keep spaces at the ends) |
| `#!timeout 60` | How long later `#!expect` lines wait (default 30 seconds) |
| `#!password` | Type the session's password, without showing it. Must come right after an `#!expect` for the password prompt, so a password is never typed onto a command line by mistake. |
| `#!key ctrl+c` | Press a key: ctrl+a…ctrl+z, enter, tab, esc, up, down, left, right |

```
cd /var/www/app
sudo -s
#!expect password for
#!password
tail -f /var/log/nginx/error.log
```

If an `#!expect` text doesn't appear in time, the script stops and the terminal says which line. Scripts
are kept in the encrypted vault with your sessions.

### Command palette

Press **Ctrl+Shift+P** (or **Scripts → Command palette…**) and start typing:

- Saved scripts whose name (or commands) match are listed first. **Enter** runs the selected one in this
  terminal; **Shift+Enter** runs it in every connected terminal at once.
- Anything else you type can be sent once (**Send “…”**) or kept for later (**Save “…” as a script**).
  Saved commands show up in the palette and under Scripts, where you can rename or edit them.
- With nothing typed, the palette also lists the commands you sent recently. That list is kept in
  memory only, since commands can contain secrets.

### Windows Search and the taskbar

With **Settings → Find saved sessions in Windows Search** on, ShellDeck keeps a Start menu folder
(`Start Menu\Programs\ShellDeck`) with a shortcut for itself and one per saved session. Type a session's
name in Windows Search to open it. Right-click ShellDeck in the taskbar for recent sessions and Quick
connect. If ShellDeck is already open, the session opens as a new tab in that window. The shortcuts
hold the session's name and host only, never usernames or passwords.

This is on by default for an installed copy and off in portable mode, so a USB copy doesn't put your
session names on the PCs it runs on. Turning it off removes the folder.

Command line: `ShellDeck.exe --session <id> [--files]` opens a saved session, `ShellDeck.exe --quick` shows
quick connect, and `ShellDeck.exe user@host[:port] [-i keyfile]` pre-fills quick connect.

### Appearance

**Settings…** (gear button) offers a light or dark app, or one that follows Windows. Terminal colours can
match the app or use a scheme of their own (ShellDeck Dark/Light, Classic, Solarized Dark/Light, Dracula,
Nord, Gruvbox Dark), and the terminal font and size can be changed. Changes show at once, open terminals
included. Settings are kept in `settings.json` next to the vault (not encrypted; nothing secret is in it).

### Files (SFTP and SCP)

Click **Files** in the toolbar (or press Ctrl+Shift+F) to switch a tab to its file browser, or right-click a
saved session and choose **Open files (SFTP)**. This PC is on the left, the server on the right, and the
transfers are listed underneath.

| Action | How |
|---|---|
| Upload / download | Select files and click **Upload** or **Download**, or drag them to the other side. Drag onto a folder to copy into it. |
| Upload from Explorer | Drag files from Windows Explorer onto the server side. Dragging from the left side into Explorer copies too. |
| Open a folder | Double-click or Enter; Backspace goes up; type a path in the box and press Enter (`~` is your home on the server) |
| Edit a server file | Double-click it: it opens in its usual app, and every save is uploaded back. Programs and scripts open in Notepad instead of running. |
| Rename, delete, new folder | Right-click, or F2 / Del. Local deletes go to the Recycle Bin; server deletes can't be undone. |
| Permissions | Right-click a server file → **Permissions…** (checkboxes or an octal number such as 644) |
| Sort | Click a column header |

Folders are copied with everything inside. When a file already exists you can replace it, skip it, or
cancel, and apply the choice to the rest of that transfer. Downloads are written to a temporary
`.shelldeck-part` file first, so an interrupted download never replaces a good file with half of one.
Modification times are kept in both directions. **Retry failed** re-queues failed or cancelled transfers,
for example after reconnecting.

The file browser uses its own SSH connection, so it keeps working while the terminal is busy. It uses
SFTP, and switches to SCP automatically on servers that have no SFTP (it then browses with `ls`, `mkdir`,
`mv`, `rm` and `chmod`, so it needs a Unix shell on the server). The status bar shows which is in use.

**Credentials** hold a username plus a password, a private key, or both, and can be attached to any
number of sessions. Keys are imported into the vault (from a file or the clipboard), so the original
file isn't needed afterwards. **Copy public key** gives the line to add to a server's
`~/.ssh/authorized_keys`. A session without a credential asks for its password when connecting.

**Login methods:** password, keyboard-interactive (including one-time codes after a key), and private
keys: RSA, ECDSA and Ed25519 in OpenSSH, PEM or PuTTY `.ppk` format, with or without a passphrase.

**Host keys:** the first connection to a server shows its SHA256 fingerprint and asks you to trust it.
If a saved key later changes, ShellDeck warns you before connecting.

## Security

Sessions and credentials are stored in one encrypted file, `shelldeck.vault`:

- The contents are encrypted with AES-256-GCM using a random key, so any change to the file is detected.
- That key is protected either by **your Windows account** (DPAPI; the default, no password to type)
  or by a **master password** (PBKDF2-SHA256, 600,000 rounds), set from the gear button in the sidebar.
- Use a master password for a portable copy: a Windows-account vault only opens for the same user on the same PC.
- There's no way to recover a forgotten master password.
- The previous version of the vault is kept as `shelldeck.vault.bak`. After changing or removing the master
  password, the backup is rewritten too, so an old password can't open it.

Connections and files:

- **Server keys** are checked on every connection (terminal and file browser). A changed key gets a warning
  that defaults to *No*.
- **Encryption**: outdated algorithms are off, as in current OpenSSH: 1024-bit and SHA-1 key exchange,
  CBC and 3DES ciphers, SHA-1 `ssh-rsa` host keys. For an old router or appliance that needs them, tick
  **Allow older encryption** in that session (or in quick connect).
- **Pasting** several lines into a terminal asks first, unless the program on the server turned on
  bracketed paste.
- **Scripts** type `#!password` only after the `#!expect` line before it has matched the password prompt.
- **Server file names** are cleaned before they touch the disk: no path separators, `..`, alternate data
  streams, device names (`CON`, `NUL`…) or invisible direction marks that can disguise an extension.
- **Opening a server file** (double-click in Files): programs and scripts open in Notepad instead of
  running (ShellDeck's list plus Windows' own list of dangerous types). The copy is marked as downloaded
  from the internet, so Office opens it in Protected View. Copies are deleted when ShellDeck closes, or a
  day later after a crash.
- **SCP mode** passes every file name to the server's shell in single quotes with `--`, so names
  containing quotes, `$(…)` or a leading `-` are treated as plain names.
- **The terminal page** (WebView2) can't navigate, open windows or download, accepts messages only from
  itself, and may read the clipboard only for pasting.
- **Another copy** of ShellDeck hands over its command line through a pipe that only your Windows account
  can open.

## Privacy

ShellDeck has no telemetry, analytics, update checks, accounts or ads. The only network connections it
makes are the SSH connections to the servers you choose. It never opens a web page by itself; the one
link it offers is Microsoft's WebView2 download page, if that runtime is missing and you say yes.

The terminal is drawn by Microsoft's WebView2 engine (part of Windows). ShellDeck starts it with its
background features off: SmartScreen look-ups, component updates, sync, crash uploads, background
networking. It also points the engine at a dead proxy, so the terminal page can't fetch anything. The
engine still loads two Windows components, the Microsoft account helper and the Windows diagnostic-data
client. These use Windows' own networking and contact Microsoft servers as other Windows apps do. They're
governed by **Windows Settings → Privacy & security → Diagnostics & feedback**, not by ShellDeck.

## Where files are kept

By default in `%APPDATA%\ShellDeck`. For a portable copy, create a folder named `data` next to
`ShellDeck.exe` (the release zip has one); everything is then kept there, and ShellDeck offers to set a
master password on first start.

| File | Holds |
|---|---|
| `shelldeck.vault` (+ `.bak`) | saved sessions, credentials and scripts, encrypted |
| `known_hosts` | server keys you've accepted |
| `settings.json` | theme, font, window size and position, Windows Search choice |
| `logs\crash-<date>.txt` | details of unexpected errors, if any (no passwords or keys); kept 30 days |

Always on the PC itself, even in portable mode: the terminal's WebView2 cache in
`%LOCALAPPDATA%\ShellDeck\WebView2` (no sessions or passwords), and copies of server files opened for
editing, in `%TEMP%`, deleted when ShellDeck closes.

**About ShellDeck** (gear button) shows the version, the data folder, the WebView2 version and the
licences of the software ShellDeck is built on.

## Layout

```
src/ShellDeck.Core/  Saved sessions, credentials and the encrypted vault: SessionStore, VaultFile
src/ShellDeck.Ssh/   SSH engine wrapper: SshTerminalSession, KnownHostsStore, SshKeyInspector,
                     RemoteFiles (SftpFileSystem, ScpFileSystem), TransferQueue,
                     ScriptParser and ScriptRunner
src/ShellDeck.App/   WPF app: MainWindow (sidebar; tabs in MainWindow.Tabs.cs), TerminalTab (one
                     connection with reconnect), TerminalView (WebView2 + xterm.js), SessionDialog,
                     CredentialsWindow, MasterPasswordDialog, FileBrowserView (two FilePanes and
                     the transfer list), FileSources (this PC / the server), FileDialogs, ScriptsWindow,
                     CommandPalette, SettingsWindow + AppSettings, Theme + TerminalThemes,
                     SearchIntegration (Start menu, jump list), SingleInstance (one window, --session),
                     AboutWindow, CrashReporter, WebViewCheck
  Assets/            ShellDeck.ico
docs/screenshots/    pictures used in this README
tests/               SmokeTests and the throwaway ssh-server they use
tools/               update-and-release.ps1, test.ps1, build-release.ps1, make-icon.py, make-notices.py,
                     make-signing-cert.ps1, trust-signing-cert.ps1, ShellDeck-signing.cer
  Terminal/          terminal.html and xterm.js assets, embedded in the .exe
```
