# Running the checks on this PC

`check.ps1` builds `tools/hid` and `tests/Coflow.WindowsCheck`, then runs a check with the real AI on an invisible desktop
of its own, so nothing happens on your screen and your mouse and keyboard stay yours. Results go to `windows/out/run`.

| Check | What it does |
|---|---|
| `bridge` | The Coflow extension in a fresh Brave profile: every page operation directly, then six requests with the AI |
| `video` | Watching a video: `-Case live,whole`, or `-Case edges` for the 16 edge cases. Plays sound |
| `traps` | The shop traps (`-Traps abcdefghijkl`), each twice, graded by `score.py` (needs Python) |
| `edges` | Typing, lists, menus, frames and windows in a test page, without the AI |
| `serve` | The ask channel the Claude Code skill uses |
| `shop` | One random shop task chain (`-Case 3`) |

It needs Claude Code signed in, Brave (or `-Browser` for Chrome or Edge), the .NET 10 SDK, and for `video` the speech
models (set up speech in Coflow first). Run checks that play sound one at a time.
