# Microsoft Store listing for ShellDeck

Text to paste into Partner Center (your app → Store listings → English). Lengths are within the Store's limits.

## Product name

Shell-Deck (the name reserved in Partner Center; "ShellDeck" was taken). Pass it to the package script as
`-DisplayName Shell-Deck`. Inside the app and on GitHub it's still called ShellDeck.

## Short description (shown at the top of the listing)

Portable SSH, SFTP and SCP client for Windows with tabs, saved sessions and scripts.

## Description

ShellDeck is a free, open-source SSH client for Windows. Connect to Linux servers, routers, Raspberry Pis
and anything else that speaks SSH, in tabs, with your sessions organised and your logins kept safe.

TERMINAL
• One connection per tab, with automatic reconnect and keyboard shortcuts
• A full terminal: colours, Unicode, mouse support, copy and paste, eight colour schemes
• Light and dark themes that follow Windows, and your choice of font

SAVED SESSIONS
• Sessions in folders, with search
• Reusable credentials: passwords and private keys (OpenSSH and PuTTY formats)
• Everything stored in an encrypted vault, protected by your Windows account or a master password

SCRIPTS
• Commands typed for you after connecting: change folder, become root, start a log tail
• A command palette (Ctrl+Shift+P) to find and run saved commands, or send one to every open terminal

FILES
• SFTP and SCP file browser with two panes, drag and drop and a transfer queue
• Edit a server file in your own editor; saving uploads it again

SECURITY AND PRIVACY
• Server keys are checked on every connection, with a clear warning if one changes
• Modern encryption by default, with an opt-in for old devices
• No telemetry, accounts or ads: ShellDeck connects only to your servers

ShellDeck is open source (MIT licence): https://github.com/ranjithavav/ShellDeck

## Product features (one per line, up to 20)

Tabbed SSH terminal with automatic reconnect
Saved sessions in folders, with search
Password and private key login (OpenSSH and PuTTY keys)
Encrypted vault for sessions and credentials
Scripts that run after connecting
Command palette for saved commands
SFTP and SCP file browser with transfer queue
Edit server files in your own editor
Light and dark themes, eight terminal colour schemes
Taskbar jump list with recent sessions
No telemetry or accounts
Free and open source

## Keywords (up to 7)

ssh, sftp, scp, terminal, putty, server, linux

## What's new in this version

1.0.1: The file browser shows files again, with compact rows. The terminal's web engine runs with its online
features off.

## Other fields

| Field | Value |
|---|---|
| Category | Developer tools (subcategory if offered: Utilities & tools also fits) |
| Privacy policy URL | https://github.com/ranjithavav/ShellDeck/blob/main/PRIVACY.md |
| Website | https://github.com/ranjithavav/ShellDeck |
| Support contact | https://github.com/ranjithavav/ShellDeck/issues |
| Copyright | Copyright © 2026 Ranjith A V |
| Pricing | Free |
| Markets | All markets |
| Screenshots | `docs/screenshots/*.png` (desktop; each is larger than the 1366 × 768 minimum) |
| Store logo (1:1, 300 × 300) | `docs/store/logo-300.png` |

## Age rating questionnaire (IARC)

ShellDeck is a utility. Answer **No** to the questions about violence, sexual content, gambling, purchases,
and sharing location or personal information. For "Does the app allow users to interact or exchange
content?", answer **No**: it connects to the user's own servers and has no chat, social or sharing features.
Expected rating: **3+ / Everyone**.

## Notes for certification (Submission options → Notes for certification)

ShellDeck is an SSH client. To try it, connect to any SSH server (for example a Linux PC or a Raspberry Pi
on your network) with the "Quick connect" button. No account or test login is needed for the app itself.
The app uses the runFullTrust capability because it is a WPF desktop application.
