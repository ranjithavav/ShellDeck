# ShellDeck privacy policy

*Last updated: 21 December 2026*

ShellDeck is a free, open-source SSH, SFTP and SCP client for Windows, developed by Ranjith A V.

## What ShellDeck collects

Nothing. ShellDeck has no telemetry, analytics, crash reporting service, advertising, accounts or update
checks, and it sends no information to the developer or to anyone else.

## What ShellDeck stores on your PC

- **Saved sessions, credentials, private keys and scripts** you enter, in an encrypted file
  (AES-256-GCM). The key is protected by your Windows account or by a master password you choose.
- **Server keys you have accepted** (`known_hosts`) and **settings** such as theme, font and window size.
- **Error logs**, only if something goes wrong: the error and where it happened, never passwords or keys.
  They're kept for 30 days.

These files stay on your PC. You can open their folder from the gear menu (**Open data folder**). Uninstalling
the Microsoft Store version removes them.

## Network connections

ShellDeck connects only to the servers you choose, using SSH, to show their terminal and transfer files.
To sign in, it sends the user name and password or key you saved for that server to that server only.
What you type and the files you transfer go only to those servers, encrypted.

ShellDeck displays its terminal with Microsoft Edge WebView2, a component of Windows. ShellDeck turns off
WebView2's optional online features and loads no web content. Windows components may send diagnostic data
to Microsoft according to your Windows privacy settings (**Settings → Privacy & security → Diagnostics &
feedback**); ShellDeck doesn't control or receive that data.

## Children

ShellDeck is a tool for administering computers. It isn't directed at children and collects no data from
anyone.

## Changes and contact

Changes to this policy are published in this file, with its history at
https://github.com/ranjithavav/ShellDeck/commits/main/PRIVACY.md.
Questions: open an issue at https://github.com/ranjithavav/ShellDeck/issues.
