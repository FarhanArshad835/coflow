# OsmoDive for Windows (early)

OsmoDive is a Mac app first. This folder holds the Windows version, which is newer and does less.

- `src/OsmoDive.Core`: the shared rules ported from the Mac (steps, the router, safety, prompts, the Claude session). It has its own tests.
- `src/OsmoDive.App`: the Windows app (WPF). It reads the screen with UI Automation and acts with real mouse and keyboard input.

## What works

- Hold right Ctrl (or right Alt, in settings), speak, let go. Speech becomes text on this PC with Whisper. Audio never leaves it.
- Ctrl+Space, or the tray icon, opens a box to type a request.
- Open apps from the Start menu and the Microsoft Store, home folders, and websites in the default browser.
- Click controls by number or name, type text, press keys and shortcuts, scroll, read the text in the front window.
- Ask before risky steps (the default), or Never ask. Password fields and dangerous commands are refused in both.
- Any click or key press by you stops it. So does saying stop, locking the PC, or sleep.
- A pill at the bottom of the screen shows what it does. OsmoDive's windows are left out of screenshots and screen recordings.

## What comes later

- Pictures of the screen (see, point), the window list, moving between windows, slow scrolling, going back to an earlier request.
- More than one request at a time. For now one runs and up to five wait.
- Plans that start while you are still talking.
- Hands-free listening, room voices, and "only after its name".
- Local models, ChatGPT and API keys. For now only the Claude plan works.

Apps that run as administrator are out of reach: Windows blocks a normal app from controlling them, and OsmoDive says so.

## Requirements

- Windows 10 version 2004 or later, or Windows 11. x64 or ARM64.
- .NET 10 Desktop Runtime, 10.0.16 or later: https://dotnet.microsoft.com/download/dotnet/10.0
- Claude Code for Windows, signed in. In PowerShell run `irm https://claude.ai/install.ps1 | iex`, then run `claude` once and sign in.
- A microphone that desktop apps may use (Windows Settings, Privacy, Microphone).
- About 150 MB for the speech model, downloaded on first use (about 490 MB for the more accurate one).

## Build

Needs the .NET 10 SDK pinned in `global.json`. It builds on a Mac too, but only runs on Windows.

```
cd windows
dotnet build -c Release
dotnet test -c Release
dotnet publish src/OsmoDive.App -c Release -r win-x64 --self-contained false -o out/win-x64
dotnet publish src/OsmoDive.App -c Release -r win-arm64 --self-contained false -o out/win-arm64
```

Run `OsmoDive.exe` from the output folder. It lives in the notification area.

## Manual test checklist

Use a Windows PC, or a Windows 11 ARM VM in Parallels or UTM. Check each one:

1. Start OsmoDive. The tray icon shows. Open settings: it says "Claude Code for Windows, signed in".
2. Hold right Ctrl for the first time: the pill shows the speech model download. Wait for "Speech is ready".
3. Hold right Ctrl, say "open notepad", let go. Notepad opens.
4. Say "type hello from OsmoDive". The text appears in Notepad.
5. Open Settings, then say "click Bluetooth and devices". It clicks the control with that name.
6. In a long web page, say "scroll down". The page moves.
7. In an email or chat, ask it to send a message. It asks first; press No. Nothing is sent.
8. Start a longer request, then click anywhere. It stops and the pill says Stopped.
9. Press Ctrl+Space, type "open calculator", press Enter. Calculator opens.
10. Start a request, then lock the PC with Win+L. After unlock nothing is running.
11. Open an app as administrator and ask OsmoDive to use it. It says Windows blocks it.
12. Take a screenshot while the pill shows. The pill is not in it.
