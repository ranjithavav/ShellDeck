# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by
[SignPath Foundation](https://signpath.org/).

## What is signed

Only `ShellDeck.exe` releases built from this repository's source by the GitHub Actions workflow
([.github/workflows/release.yml](.github/workflows/release.yml)). Releases are built from a version tag
(`v1.2.3`); every signing request is approved by hand before the signature is applied. Nothing built on a
personal computer is signed with the SignPath Foundation certificate.

ShellDeck is built from this repository's own code plus these open-source libraries, which are included
as their maintainers publish them (see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)):
SSH.NET, BouncyCastle, xterm.js, Microsoft WebView2 and the .NET runtime.

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [Ranjith A V](https://github.com/ranjithavav) |
| Approvers | [Ranjith A V](https://github.com/ranjithavav) |

All team members use multi-factor authentication for GitHub and SignPath.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested
by the user or the person installing or operating it. ShellDeck connects only to the SSH servers the user
chooses. It has no telemetry, analytics, update checks or accounts. The terminal is displayed with
Microsoft's WebView2 runtime, a Windows component; ShellDeck turns off its optional online features, and
whatever Windows itself sends is governed by the Windows privacy settings. See the
[Privacy section of the README](README.md#privacy).

## Reporting a problem

If you believe a signed ShellDeck release is malicious or was signed improperly, open an issue in this
repository or contact SignPath Foundation.
