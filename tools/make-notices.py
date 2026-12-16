"""Collects the licenses of everything shipped inside ShellDeck.exe into THIRD-PARTY-NOTICES.txt.

Reads the license files from the local NuGet cache (restore the solution first).
Run: python tools/make-notices.py
"""
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
NUGET = os.path.join(os.path.expanduser("~"), ".nuget", "packages")

MIT = """Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE."""


def read(*parts):
    with open(os.path.join(*parts), encoding="utf-8-sig") as f:
        return f.read().strip()


def newest(name):
    """The newest downloaded version of a package. The .NET runtime pack's version follows the SDK used."""
    folder = os.path.join(NUGET, name)
    versions = [v for v in os.listdir(folder) if v[:1].isdigit()]
    key = lambda v: [int(p) if p.isdigit() else -1 for p in v.split("-")[0].split(".")]
    return max(versions, key=key)


def pkg(name, version, *file):
    return read(NUGET, name, version, *file)


RUNTIME = newest("microsoft.netcore.app.runtime.win-x64")


SECTIONS = [
    ("SSH.NET 2026.0.1 (SSH, SFTP and SCP engine) - https://github.com/sshnet/SSH.NET",
     "MIT License\n\nCopyright (c) Renci 2010-2026, and the SSH.NET contributors\n\n" + MIT),
    ("BouncyCastle.Cryptography 2.7.0 (used by SSH.NET) - https://www.bouncycastle.org",
     pkg("bouncycastle.cryptography", "2.7.0", "LICENSE.md")),
    ("xterm.js and addon-fit (terminal display) - https://github.com/xtermjs/xterm.js",
     read(ROOT, "src", "ShellDeck.App", "Terminal", "LICENSE")),
    ("Microsoft.Web.WebView2 1.0.4402.50 (hosts the terminal)",
     pkg("microsoft.web.webview2", "1.0.4402.50", "LICENSE.txt") + "\n\n" +
     pkg("microsoft.web.webview2", "1.0.4402.50", "NOTICE.txt")),
    ("Microsoft.Extensions.Logging.Abstractions and DependencyInjection.Abstractions (used by SSH.NET)",
     pkg("microsoft.extensions.logging.abstractions", "8.0.3", "LICENSE.TXT")),
    (f".NET runtime {RUNTIME} and Windows Desktop (WPF) runtime, included in the self-contained .exe",
     pkg("microsoft.netcore.app.runtime.win-x64", RUNTIME, "LICENSE.TXT") + "\n\n" +
     "The .NET runtime includes third-party components under the following notices:\n\n" +
     pkg("microsoft.netcore.app.runtime.win-x64", RUNTIME, "THIRD-PARTY-NOTICES.TXT")),
]


def main():
    out = ["ShellDeck includes the following third-party software.", ""]
    for title, text in SECTIONS:
        out += ["=" * 78, title, "=" * 78, "", text, "", ""]
    path = os.path.join(ROOT, "THIRD-PARTY-NOTICES.txt")
    with open(path, "w", encoding="utf-8", newline="\r\n") as f:
        f.write("\n".join(out))
    print(f"wrote {path} ({os.path.getsize(path)} bytes)")


if __name__ == "__main__":
    main()
