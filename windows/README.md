# Coflow for Windows (early)

Coflow was called OsmoDive. It is a fork of [OsmoDive](https://github.com/shreyvaughn/osmodive) by Shrey Vaughn (MIT): the Windows app is renamed and changed here. The Mac app was removed in v0.10.5, so this repository is Windows only. On the first start after the rename, the old `OsmoDive` folders in `%APPDATA%` and `%LOCALAPPDATA%` move to `Coflow`.

- `src/Coflow.Core`: the rules, first ported from the original Mac app (steps, the router, safety, prompts, the Claude session). It has its own tests.
- `src/Coflow.App`: the Windows app (WPF). It reads the screen with UI Automation and acts with real mouse and keyboard input.
- `tests/Coflow.WindowsCheck`: a functional check on a real Windows desktop, run in CI after the smoke test (`ci/smoke.ps1`). Through the app's own code it opens Notepad, reads it, types and presses keys (and checks a held modifier never leaks), then installs Parakeet and Whisper and turns a spoken test sentence into text. `--open` checks only opening apps and `--behind <browser.exe> --case page|web|calculator` runs a real request behind another window; both leave Notepad alone. It prints PASS or FAIL per check with timings and exits non-zero on a failure. Output: the `check` folder of the smoke artifact.

## What works

- The first start opens a welcome window: Claude Code, the microphone, the talk key, the typed-box hotkey and speech setup, each with its state and a fix.
- Hold right Ctrl, speak, let go. Settings also offer right Alt, the Copilot key, Caps Lock and an Other key list with F13 to F24. Speech becomes text on this PC with Parakeet (Whisper is optional). Audio never leaves it. A quick right Ctrl shortcut (such as right Ctrl+C) never shows the pill.
- Ctrl+Alt+Space (Ctrl+Space and others in settings), or the tray icon, opens a box to type a request. If another app holds the combo, the next free one is used and settings say which.
- Watch the front window live, and click, drag and draw by what it sees. For many similar moves the AI writes a small program that runs in a sandbox beside the window.
- Open apps from the Start menu and the Microsoft Store, home folders, and websites in the default browser.
- Use your hand as a mouse, with nothing but the laptop's camera. See [The hand mouse](#the-hand-mouse).
- Click controls by number or name, type text, press keys and shortcuts, scroll, read the text in the front window.
- Ask before risky steps (the default), or Never ask. The same question does not come twice: one yes covers the same action in the same window for the whole request, and what your own words already say is not asked. Paying, installing, code apps and most system settings are asked every time. Password fields and dangerous commands are refused in both.
- Works in the background (on by default, switch in settings): it keeps to its own window with window messages and UI Automation, so your mouse, keyboard and front window stay yours. Pages open in a browser window of their own. Click or type in the window it works in to stop it. Drags, shortcuts with Ctrl, Alt or Win, small programs and typing in terminals and code editors need your mouse and keyboard, so it asks first. A new window may come up for a moment before yours goes back in front.
- With background work off, or after you lent it the mouse: any click or key press by you stops it. So does saying stop, locking the PC, or sleep.
- Watch and listen to a video in a window, live: it hears the sound (only that program's, turned into text on this PC) and keeps a picture at each new scene. See [Watching a video](#watching-a-video).
- Work inside web pages in Brave, Chrome or Edge with the Coflow extension: whole pages, forms, lists, keys with modifiers, drag, uploads, console, network, tabs, zoom and scripts. See [The browser extension](#the-browser-extension).
- Record what it does as a GIF in Pictures\Coflow: ask it to record.
- Size, move, maximize, restore and minimize windows directly, without the mouse, also behind your window.
- Claude Code on this PC can hand it tasks: Coflow puts its `coflow` skill in `%USERPROFILE%\.claude\skills` and keeps it up to date (delete the last line of that SKILL.md to keep your own changes). A request from a program never acts in that program's own windows; any other window, in front or behind, it may use. The program sees each step as it happens and can add to the request or stop it while it runs (`ask.ps1 -Tell`, `-Status`, `-Stop`); a question on the pill waits up to 10 minutes for you. While it works in a window, an orange frame goes around it with a "Coflow is working here" badge; your own clicks and keys there do not stop it, only the badge's Take over button does. Pages open in one browser window of Coflow's own, which later requests reuse; it closes that window when it has to open a new one, and leaves it alone once you press Take over or type in it.
- A pill at the bottom of the screen shows what it does. It stays on one screen for a whole request and is left out of screenshots and screen recordings.
- Problems are written to `%LOCALAPPDATA%\Coflow\logs\app.log` (what failed and where, never what you said or typed). The tray menu has Open logs.
- Timings of each request (speech, screen reads, Claude, first action), never your words, are written to `timings.jsonl` in the same folder.
- Anonymous usage data (timings, errors, which features are used) goes to PostHog (the original author's project) only if you turn it on. It is off by default. Never your words, speech, screen, app names or files. The switch is in settings under "Share anonymous usage data"; to block it for good, set `COFLOW_NO_ANALYTICS=1` or `DO_NOT_TRACK=1`. Every event and property is listed in the main README under [Privacy and analytics](../README.md#privacy-and-analytics). The queue and the random install ID live in `%LOCALAPPDATA%\Coflow\analytics`. CI runs set `COFLOW_NO_ANALYTICS=1`.

## Watching a video
Ask about a video in a window, such as "play this video and tell me the code word as soon as you hear it" or "what does this video say about prices", and Coflow watches it with you:

- **It hears the video.** The sound the PC plays (never the microphone) is recorded only while it watches, turned into text sentence by sentence on this PC with the speech model you downloaded, and then dropped.
- **It sees the scenes.** With "Look at pictures" on, it keeps one picture at each new scene, not one per second, so a ticking clock or a button changing its label is not news.
- **It answers as soon as it can.** It reports each new sentence or scene as it comes, or waits for the words you asked about, instead of waiting for the end.
- **It reads first.** When the player has a "Show transcript" button, it opens and reads it before watching, and then watches only for what the words cannot tell.
- **It saves time.** When you want something out of a video, it plays at the fastest speed up to 2x. Say "at normal speed", or ask it to play music, and it does not.
- Your window stays yours: it watches a window behind yours too, and the sound plays as usual.

## The browser extension
With the Coflow extension in Brave, Chrome or Edge, Coflow works inside web pages, behind your window and without your mouse and keyboard:

- **It reads the whole page.** Every control with its value, and the page's text, including what is off screen. Apps that show inside a frame from another site, such as a Shopify app in the Shopify admin, are read and used the same way.
- **It fills forms in one go.** Text fields and drop-down lists, by name, then the button.
- **It reaches more of the page.** Keys with Ctrl, Alt or Shift, drag and drop, file uploads, the page's console and network requests, zoom, and tabs.
- **It runs scripts.** A script in the page when nothing else does it. Coflow asks you first.
- **It can record.** Ask it to record what it does and it saves a GIF in Pictures\Coflow (this works in every app, with or without the extension).

**Set it up once:** in Coflow's tray menu choose **Set up the browser extension**. It opens the extension's folder and copies its path. In your browser open the extensions page (brave://extensions, chrome://extensions or edge://extensions), turn on **Developer mode**, choose **Load unpacked** and paste the path (`%LOCALAPPDATA%\Programs\Coflow\extension`). Coflow registers itself as the extension's helper each time it starts; the extension talks to nothing but Coflow on this PC. When Coflow updates, the extension reloads itself within a minute (from version 0.2.0 of the extension; an older one needs its reload button pressed once on the extensions page).

**What it asks first:** the same as for clicks and typing (send, pay, delete and the like), and always before a script runs in a page or a file is uploaded. It never types into password fields, and it closes only tabs it opened. While it uses the console, keys, drag, uploads or a script, the browser shows a bar saying Coflow is debugging the browser; it goes away when the request ends.

## Browser tools for Claude Code, for many agents at once
The same extension also gives Claude Code tools for your own browser, with your sign-ins. Several agents, and several Claude Code sessions, can work in one window at the same moment, each in tabs of its own. Coflow itself does not have to be running.

**Set it up once:** with the extension in place, run this in PowerShell, then start a new Claude Code session:

`claude mcp add --scope user coflow-browser -- "$env:LOCALAPPDATA\Programs\Coflow\Coflow.exe" --browser-tools`

It uses Brave, or Chrome or Edge when Brave is closed. Add `--browser chrome.exe` for another first choice.

- **Every agent has its own tabs.** They open behind the tab you look at, in a tab group for each agent. An agent can use only the tabs it opened: not yours, and not another agent's. A tab is known by a name such as `1-k7f2` that only its agent was given.
- **Every tab has its own mouse and keyboard.** Clicks and keys go into the tab, so yours stay free and agents do not wait for each other. Steps in one tab run in order; one agent's steps in different tabs run side by side.
- **Links that open a new tab** stay behind, and the new tab goes to the same agent.
- **It is made for debugging pages.** From a page's very first request, everything is recorded:
  - `page_check` says in one look what is wrong: console errors, failed requests, broken images, load times (LCP, CLS), large and slow files, sideways scrolling, missing labels. An app in a frame, such as a Shopify app in the Shopify admin, gets a report of its own: its errors, requests, labels and times, and whose scripts held the page up.
  - For speed, `page_check` with `loads: 3` loads the page three times and gives the middle and each value. Browsers and Windows give a tab nobody sees little processor time, so times of a single look can be several times too high; during these loads the pages get full speed, and everything is put back afterwards.
  - `read_console_messages` gives uncaught errors with file, line and calls, also from an app inside a frame of another site (a Shopify app in the Shopify admin).
  - `read_network_requests` gives every request with its status, time and size, or why it failed (CORS, blocked, nothing answers), and the headers and bodies of one. Keys, tokens, cookies, passwords and card numbers are hidden before they leave the browser.
  - `inspect_element` says which CSS rules hit an element, with file and line, what covers it and what listens to it.
  - `emulate` shows the tab as a phone, on a slow network or processor, in dark colors, in another time zone or as printed.
  - A page that does not load says why, for example that no server runs on that port.
- **It holds on.** When Coflow or the extension updates, a session keeps its tabs. An update waits until no agent has worked for 45 seconds.
- **It cleans up.** When a session ends, its tabs close, except one you are looking at or one it was asked to leave for you.

**What it asks first:** the rules are those of Coflow, and the tools hold to them whatever the agent says. Sending, submitting, paying, deleting, saving and uploading each need your yes in the chat; scripts need it once for each site, except on this PC's own addresses (localhost, 127.0.0.1, names ending in .localhost or .test). A button without a name needs it too. Password, card and one-time-code fields are never filled in, and files that look like keys or passwords are never uploaded. When a page asks a question in a box of the browser's own, the answer is Cancel, and the agent is told. The tools take the agent's word for what you said in the chat, so Claude Code's own permission prompts stay useful.

Two checks run without AI, about 15 seconds each: five agents of three sessions in one window (`Coflow.WindowsCheck.exe --agents <browser.exe>`) and a page full of known faults (`--agents-dev <browser.exe>`). `tests/run` shows how to run them on an invisible desktop.

## What comes later

- Slow scrolling, going back to an earlier request.
- More than one request at a time. For now one runs and up to five wait.
- Plans that start while you are still talking.
- Hands-free listening, room voices, and "only after its name".
- Local models, ChatGPT and API keys. For now only the Claude plan works.

Apps that run as administrator are out of reach: Windows blocks a normal app from controlling them, and Coflow says so.

## The hand mouse

Tick "Hand mouse (uses the camera)" in the tray menu. It is off until you do, and the camera is only on while it is ticked. Everything is worked out on this PC; no picture is saved or sent. "Practice the hand mouse" in the same menu shows the gestures and lets you try them on dots.

Rest your elbow on the desk or on the chair's armrest, 40 to 70 cm from the camera, and show your open hand for a moment.

| Do this | What happens |
|---|---|
| Move your hand, fingers relaxed | The pointer moves. A blue frame shows the button a pinch will click. |
| Touch thumb and index finger, then open | Click. Twice: double-click. |
| Pinch, keep together and move, then open | Drag and drop. |
| Pinch and hold still for 2 seconds | Right-click. |
| Index and middle finger up, the other two folded, move up or down | Scroll. |
| Fist | Lets go, so you can move your hand back. |
| Thumb and little finger out, like a phone | Coflow listens. |

Your real mouse and keyboard always take over. The hand mouse learns how you move and how closely your fingers touch. If the camera stops (lid closed, another app), it comes back by itself.

## Install and update

Open PowerShell and paste this. It picks the right download for the PC, checks it, installs it for you only (no administrator needed), adds it to the Start menu and starts it:

```
irm https://raw.githubusercontent.com/FarhanArshad835/coflow/main/windows/install.ps1 | iex
```

Run the same line again to update or repair. Or by hand: download `Coflow-win-x64.zip` (most PCs) or `Coflow-win-arm64.zip` (Snapdragon and other ARM PCs) from the [releases page](https://github.com/FarhanArshad835/coflow/releases), unpack it into a folder you can write to, such as `%LOCALAPPDATA%\Programs\Coflow`, and run `Coflow.exe`.

Coflow asks GitHub for the newest release when it starts and once a day, with no sign-in and nothing about you. When a newer one is out, the tray menu and settings show "Update available" with an Update button. Update:

1. Downloads the zip for this PC and checks its name, size and the SHA-256 GitHub lists for it.
2. Unpacks it into `%LOCALAPPDATA%\Coflow\update\staging`.
3. Starts `Update.cmd` and quits. The helper waits for Coflow to close, copies the new files over the old ones and starts Coflow again.

If a step fails, or the folder cannot be written (such as under Program Files), the releases page opens instead. Your settings and speech models live in `%APPDATA%` and `%LOCALAPPDATA%`, so an update keeps them. To switch the checks off, untick "Check for updates once a day" in settings.

Copies built before v0.6.0 have no update check: download the zip once by hand.

## Requirements

- Windows 10 version 2004 or later, or Windows 11. x64 or ARM64.
- Nothing else to install for the app itself: .NET is included.
- Claude Code for Windows, signed in. In PowerShell run `irm https://claude.ai/install.ps1 | iex`, then run `claude` once and sign in. Coflow also finds the one inside the VS Code extension, a WinGet install, and an npm install when its package holds the native `claude.exe`. It never runs `claude.cmd`. Claude Code may need Git for Windows; Coflow passes the usual Git Bash path to it.
- For voice only: a microphone that desktop apps may use (Windows Settings, Privacy, Microphone).
- Speech: Parakeet is the default (about 482 MB). It runs on the PC and is set up from the welcome window or settings. Whisper is optional and a smaller download. The talk key never downloads anything.

## Build

Needs the .NET 10 SDK pinned in `global.json`. It runs only on Windows.

```
cd windows
dotnet build -c Release
dotnet test -c Release
dotnet publish src/Coflow.App -c Release -r win-x64 --self-contained true -o out/win-x64
dotnet publish src/Coflow.App -c Release -r win-arm64 --self-contained true -o out/win-arm64
```

Run `Coflow.exe` from the output folder. It lives in the notification area.

The version comes from the `VERSION` file at the top of the repository. CI zips both outputs, runs the update swap for real (`ci/update-swap.ps1`) and, on `main`, publishes a release when `VERSION` has no tag yet.

The functional check runs on Windows only and takes over the keyboard for a minute. It downloads the speech models into `%LOCALAPPDATA%\Coflow\models` (skip them with `--no-speech` or `--no-whisper`):

```
dotnet publish tests/Coflow.WindowsCheck -c Release -r win-x64 --self-contained false -o out/check-bin
out/check-bin/Coflow.WindowsCheck.exe --out out/check
```

To run the checks with the real AI on an invisible desktop (the browser extension, video watching, the shop traps and more), see [tests/run](tests/run/README.md).

## Manual test checklist

Use a Windows PC, or a Windows 11 ARM VM in Parallels or UTM. Check each one:

1. Start Coflow for the first time. The tray icon shows and the dark welcome window opens. It says "Claude Code for Windows, signed in" and finds the microphone.
2. In the welcome window press Set up Parakeet speech. Watch the download, check, unpack and load stages until it says "Parakeet speech is on.", then press Done. Cancel and press it again: the download resumes. Start Coflow again: no welcome window.
3. Hold right Ctrl, say "open notepad", let go. Notepad opens.
4. Say "type hello from Coflow". The text appears in Notepad.
5. Open Settings, then say "click Bluetooth and devices". It clicks the control with that name.
6. In a long web page, say "scroll down". The page moves.
7. In an email or chat, ask it to send a message. It asks first; press No. Nothing is sent.
8. Start a longer request, then click anywhere. It stops and the pill says Stopped. A click on the taskbar does not stop it.
9. Press Ctrl+Alt+Space, type "open calculator", press Enter. Calculator opens. Do the same from the tray menu.
10. Start a request, then lock the PC with Win+L. After unlock nothing is running.
11. Open an app as administrator and ask Coflow to use it. It says Windows blocks it.
12. Take a screenshot while the pill shows. The pill is not in it.
13. With Notepad in front, press right Ctrl+C quickly. No pill shows and nothing is recorded.
14. Hold right Ctrl while a request is typing. Typing waits until you let go and never sends Ctrl+ keys.
15. Start Coflow a second time. The settings of the running one come to the front.
16. Choose right Alt as the talk key, talk with it in Notepad. The menu bar does not open.
17. Open the tray menu, Open logs. The folder with `app.log` opens.
