# Coflow

A computer-use agent for Windows. Say or type what you want done, and Coflow reads the screen through UI Automation and the Coflow browser extension. It then acts in your apps and web pages behind your window, so your mouse, keyboard and front window stay yours. It runs on the Claude plan you already have, through Claude Code.

Install it on any Windows 10 or 11 PC by pasting this into PowerShell:

```
irm https://raw.githubusercontent.com/FarhanArshad835/coflow/main/windows/install.ps1 | iex
```

You need Claude Code, signed in. Or download the zip for your PC (x64 or ARM64) from [Releases](https://github.com/FarhanArshad835/coflow/releases), unpack it and run Coflow.exe. Update in the tray menu installs new versions.

What it does, how it keeps you in control, and how to build it: [windows/README.md](windows/README.md).

Coflow is a fork of [OsmoDive](https://github.com/shreyvaughn/osmodive) by Shrey Vaughn (MIT), where it was called OsmoDive. This repository holds only the Windows app; the Mac app was removed in v0.10.5. Licenses: [LICENSE](LICENSE), and the projects it builds on in [NOTICES.md](NOTICES.md).
