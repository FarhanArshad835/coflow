# OsmoDive for Windows: plan

Status: approved by Shrey on 2026-12-19 (phases 1 to 3 first). Nothing in this plan changes the Mac app. macOS stays the native, first-class build; Windows is an addition.

## 1. Goal and rules

People on YouTube ask for Windows. This plan adds Windows as a second platform.

- macOS stays the first-class build. It keeps its own code, its own tuning and the smoothest experience.
- The Mac target does not change: `Package.swift`, `Sources/`, `Support/` and the Mac tests stay as they are.
- Windows lives in a new top-level folder, `windows/`. SwiftPM never sees it.
- Windows ships as "early, experimental" until it is tested on real hardware.

## 2. What we have today

| Part | Size | Platform ties |
|---|---|---|
| `Sources/DiveCore` | about 1,500 lines | Foundation only, plus `CGRect` and `CGPoint`. Router, step language, Claude, Codex and server sessions, model escalation, safety rules, system prompt. |
| `Sources/Dive` | about 4,200 lines | All Mac: Accessibility, CGEvent input, ScreenCaptureKit, Apple Speech and Parakeet, right-Option hotkey, SwiftUI windows, Keychain, Vision eye tracking. |

The important fact: the AI never touches the OS. It answers in a small text language (`click 3`, `type 2 "milk"`, `key cmd+s`, `scroll down`, `open "Notes"`, `see`, `done`). The app checks each line with `Safety` and then runs it. So the brain is portable by design. Only the hands, eyes and ears are Mac.

Some parts of DiveCore are Mac-specific in content, not in code:

- The system prompt says "You control a Mac" and teaches Mac habits (Spotlight, Cmd shortcuts, menu bar).
- `Safety` matches Mac bundle IDs (`com.apple.dt.`, iTerm, Raycast) and Mac apps (Keychain Access, Disk Utility).
- `ClaudeSession` looks for `claude` in Mac paths and uses `F_SETNOSIGPIPE`.

## 3. Architecture

```
osmodive/
  Package.swift            Mac, unchanged
  Sources/DiveCore         Mac brain, unchanged
  Sources/Dive             Mac app, unchanged
  windows/
    OsmoDive.Windows.sln
    src/OsmoDive.Core      C# port of DiveCore (no Windows APIs, runs on any .NET)
    src/OsmoDive.App       Windows layer: UI Automation, input, capture, speech, hotkey, overlay
    tests/OsmoDive.Core.Tests   xUnit, same cases as Tests/DiveCoreTests
```

- **DiveCore is ported, not shared.** Swift and C# copies of the brain live side by side. The Mac copy stays the reference.
- **The step language is the contract.** Both platforms speak the same verbs, so prompts, fixes and ideas move across easily.
- **Windows gets its own prompt and safety lists.** Same structure as the Mac ones, Windows content (Ctrl shortcuts, Start menu, PowerShell, `.exe` names).
- **Parity check (optional, see open questions):** a folder of shared JSON test cases (input line, expected step, expected safety verdict). C# tests read them. A Swift test could read them too, which touches only the test target, never the app.

## 4. Language choice

Recommendation: **C# on .NET 10 (LTS, supported to November 2028), WPF for windows, unpackaged desktop app.**

Security: .NET 10 had 23 CVEs fixed on 2026-12-08 (runtime 10.0.16, SDK 10.0.405), including a NuGet client RCE in the SDK and QUIC RCEs. Most are ASP.NET Core server issues that OsmoDive does not use. `windows/global.json` pins SDK 10.0.405 or a later patch, CI builds with that pin, and NuGet audit fails the build on any package with a known vulnerability. Users get the runtime from Microsoft, which patches through Windows Update or the installer.

| | C# / .NET 10 | Swift on Windows | Rust or C++ |
|---|---|---|---|
| UI Automation | First class. FlaUI (MIT) wraps UIA3 cleanly. | Raw COM from Swift. Possible, slow to write, few examples. | Raw COM (`windows-rs` helps in Rust). |
| Input, capture, hotkey | P/Invoke and WinRT projections are routine. | Needs hand-written C headers. | Good, but more code. |
| UI (overlay, settings) | WPF or WinUI 3, both mature. | No SwiftUI. Would need a C# or Win32 UI anyway. | Win32 or a web view. |
| Reuse of DiveCore | Port about 1,500 lines (mostly regex, string and JSON work). | Reuse as is, in theory. Foundation on Windows has gaps (`Process`, pipes, `fcntl`). | Port. |
| Toolchain for contributors | Visual Studio or `dotnet` CLI, one install. | Swift toolchain plus Visual Studio C++ tools. Fragile. | Cargo, fine. |
| Speech libraries | whisper.net, sherpa-onnx, NAudio all ship NuGet packages. | Few. | Some. |
| ARM64 Windows (Parallels, Surface) | Supported, one flag. | Partial. | Supported. |

Swift on Windows would save the 1,500-line port but costs more everywhere else, and the UI could not be Swift anyway. C# is the shortest path to a Windows app that feels native.

## 5. Mac piece to Windows piece

| Mac (today) | Windows (plan) | Notes |
|---|---|---|
| Accessibility (`AXUIElement`) in `Screen.swift` | UI Automation via FlaUI UIA3 | Map control types to our roles: Button to `button`, Edit to `field`, Document to `textarea`, CheckBox with TogglePattern to `checked`. Click with InvokePattern, fall back to a real click at the element centre. Chrome, Edge and Electron apps expose UIA once a client asks. |
| CGEvent input in `Input.swift` | `SendInput` | Unicode typing with `KEYEVENTF_UNICODE`. Windows blocks input into apps that run as administrator (UIPI). We say so plainly and do not try to get around it. |
| ScreenCaptureKit in `Look.swift` | Windows.Graphics.Capture (Windows 10 1903 or later) | One window (`HWND`) or one monitor. Our own windows use `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` so they never appear. Skip known password apps, as on the Mac. |
| Window places (`Place`, "the window on the left") | `EnumWindows`, `DWMWA_EXTENDED_FRAME_BOUNDS`, Z order | Same `Place` data, so the prompt text stays the same. |
| Apple Speech plus local Parakeet | Local Whisper through whisper.net (MIT, wraps whisper.cpp), mic through NAudio (WASAPI) | Speech stays on the PC. Windows' own dictation sends audio online, so it is not the default. Hands-free later with Silero VAD through sherpa-onnx. |
| Right Option hotkey (`NSEvent` monitor) | Low-level keyboard hook (`WH_KEYBOARD_LL`) on Right Ctrl by default | Right Alt is AltGr on many European layouts, so it is a bad default. Configurable. Tap twice for hands-free, as on the Mac. |
| SwiftUI overlay and settings | WPF: a top-most, click-through, no-focus overlay (`WS_EX_TRANSPARENT`, `WS_EX_NOACTIVATE`, `WS_EX_TOOLWINDOW`), a settings window, a tray icon | Same words and states as the Mac window. |
| Keychain (API keys) | Windows Credential Manager (`CredWrite`, per user) | One entry per server, as on the Mac. |
| `open "App"` (Launch Services, `/Applications`) | Start menu shortcuts (`.lnk` in both Start Menu folders) plus Store apps from `shell:AppsFolder` | Launch with `ShellExecute` or the app's AUMID. |
| Screen lock and sleep | `WTSRegisterSessionNotification`, power events | Hands-free switches off, as on the Mac. |
| "Another app is recording" (`OtherMic.swift`) | Later. Windows has no simple public check. | Not in the first release. |
| Notification Center step | Win+N | |
| Eye tracking (Vision) | Not planned | Mac only for now. |

## 6. AI models and the Claude login on Windows

- **Claude plan:** Claude Code runs natively on Windows. The user installs it and signs in once (`claude`, then follow the login). OsmoDive starts the same command with the same flags as on the Mac (`-p`, `stream-json`, `--tools ""`, no settings, no session files). OsmoDive never reads the login. Claude Code keeps it.
- **Where we look for `claude`:** `%USERPROFILE%\.local\bin\claude.exe` (native installer), `%LOCALAPPDATA%\Microsoft\WinGet\Links\claude.exe`, then each `PATH` entry with `%VARS%` expanded. An npm install gives a `claude.cmd` shim; OsmoDive never runs it through `cmd.exe`, but uses a native `claude.exe` inside the npm package when there is one.
- **Prompt length:** the system prompt is written to a per-process UTF-8 file under `%LOCALAPPDATA%\OsmoDive\brain\prompts` and passed with `--system-prompt-file`, so the command line stays short. At most 150 installed app names go in it. The names of the last start are kept in `brain\app-names.txt`, so `claude.exe` starts and warms while the apps are read again; it restarts only when the names change the instructions.
- **Claude Code and Git Bash:** Claude Code on Windows has needed Git for Windows at start. OsmoDive keeps `CLAUDE_CODE_GIT_BASH_PATH` and `CLAUDE_CONFIG_DIR` from the environment and, when the first is unset, passes the first Git Bash it finds in the usual install folders. When Claude Code exits, the pill shows its exit code and last error lines. To verify on Windows.
- **ChatGPT plan (Codex CLI):** Codex on Windows is still experimental. Not in the first release.
- **Local model and API key:** plain HTTP, ports directly. Phase 4.

## 7. How to test

Nothing in `windows/` can run on this Mac. It can only compile here (with `EnableWindowsTargeting`).

| Option | Cost | Notes |
|---|---|---|
| Parallels Desktop with Windows 11 on ARM | Parallels subscription plus a Windows licence | Best on Apple silicon. Mic and screen work. Use a full window, not Coherence mode. Build `win-arm64`. |
| UTM with Windows 11 on ARM | Free (Windows licence still needed for long use) | Slower graphics. Fine for UI Automation and typing tests. |
| A real Windows PC | Hardware | Best for speech speed, hotkeys, multi-monitor and high DPI. Build `win-x64`. |

What runs where:

- **GitHub Actions `windows-latest`** (free for public repos): build, C# unit tests, and a small UI Automation smoke test against Notepad. This proves "it builds" on every push.
- **GitHub Actions `macos` runner:** `swift build` and `swift test`, to prove the Mac side is untouched. Needs a runner image with Swift 6.2.
- **Shrey on Windows:** a short manual checklist per phase (open an app, type, click by name, scroll, a "see" request, stop, safety prompts).

## 8. Phases and size

| Phase | What ships | Rough size |
|---|---|---|
| 0 | This plan, approved | done when approved |
| 1 | `windows/` skeleton, `OsmoDive.Core` (C# port of DiveCore with Windows prompt and safety lists), xUnit tests ported from `Tests/DiveCoreTests`, GitHub Actions for Windows build and Mac `swift test` | 1,700 to 2,200 lines of C#, 1 to 2 sessions |
| 2 | Hands: UI Automation reader, `SendInput`, app launcher, Claude bridge, a typed request box (no voice yet). "Open Notepad and type hello" works end to end. | 1,200 to 1,600 lines, 2 sessions plus a Windows test run |
| 3 | Ears and face: hold Right Ctrl to talk, local Whisper, overlay, settings window, tray icon. README section "Windows (early)". | 900 to 1,300 lines, 1 to 2 sessions plus a test run |
| 4 | Look at pictures (Windows.Graphics.Capture), windows by place, local model and API key with Credential Manager, follow-ups and "go back" | 800 to 1,200 lines, 1 to 2 sessions |
| 5 | Hands-free (VAD, interrupts, "only after its name"), installer or signed zip, SmartScreen notes | 800 to 1,200 lines, 2 sessions |

Proposed first deliverable after approval: **phases 1 to 3**. That is a Windows app that builds in CI, runs hold-to-talk with Claude, and is labelled early.

Out of scope for now: eye tracking, Codex on Windows, auto-update.

## 9. Risks

- **UIA coverage varies.** Some apps (games, some Electron builds, canvas apps) show few names. "Look at pictures" (phase 4) is the fallback, as on the Mac.
- **Admin apps** cannot receive input from a normal app. We tell the user.
- **Whisper speed on ARM VMs** may be slow. Use a small English model by default and let the user pick.
- **Unsigned app** gets a SmartScreen warning. Signing costs money and can wait until there is demand.
- **Two brains drift.** The shared JSON test cases and one rule ("a change to the step language lands on both, or is marked Mac-only") keep them close.

## 10. Open questions for Shrey

1. **Language:** approve C#/.NET 10 with WPF and a ported brain?
2. **Hotkey:** Right Ctrl as the Windows default (Right Alt breaks AltGr layouts)?
3. **Test machine:** Parallels with Windows 11 ARM, UTM, or a Windows PC?
4. **First release scope:** phases 1 to 3, then stop for your test?
5. **CI:** add GitHub Actions to this public repo (Windows build and test, Mac `swift test`)? Today the repo has none.
6. **Parity tests:** add one Swift test that reads the shared JSON cases? It touches the Mac test target only, never the app.
7. **dotnet on this Mac:** install the .NET 10 SDK (Homebrew `dotnet`) so the Windows code can be compiled here before each push?
