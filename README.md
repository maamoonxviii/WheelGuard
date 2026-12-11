# WheelGuard

**Fix a jumpy mouse wheel in software.** WheelGuard is a tiny Windows 10/11 tray app that filters
*scroll-wheel bounce* from a worn mouse encoder: the notches that randomly register the opposite way,
so the page jitters up and down while you scroll (seen on e.g. a Razer DeathAdder V3).

- Blocks ghost reversals and the extra steps that follow them, without slowing clean fast scrolling
- **Calibrates itself:** scroll slowly for a minute and it measures your wheel and picks the settings
- No network access, no telemetry, no installer, no driver
- One small exe, MIT licensed

```powershell
git clone https://github.com/maamoonxviii/WheelGuard
cd WheelGuard
dotnet publish src/WheelGuard/WheelGuard.csproj -c Release -o publish   # -> publish\WheelGuard.exe
```

Then run `publish\WheelGuard.exe` and pick **Calibrate my mouse…** from its tray icon.
Details below; building needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

## What it does

WheelGuard installs a low-level mouse hook (`WH_MOUSE_LL`) on its own thread. For each
**vertical** wheel event (`WM_MOUSEWHEEL`):

- If it goes the **opposite** direction of the last accepted event and arrives within
  **ReverseBlockMs** (default 120 ms), it is **blocked**. A worn encoder's ghost reversals look like this.
- Otherwise it is accepted and passed on, and its direction and timestamp are recorded.
- **Post-bounce filter** (default 60 ms): a worn encoder often bounces *down, UP, down*. After a
  ghost reversal is blocked, same-direction steps within **PostGhostBlockMs** of it are dropped too,
  so one click doesn't become 2–3 steps. It only fires right after a bounce, so clean fast scrolling is
  never slowed.
- Optional, off by default: **double-step filter**. It drops a same-direction notch that arrives
  within **SameDirBlockMs** (default 15 ms) of the last accepted one.

The reverse window is measured from the last notch *seen* in the current direction, including notches
that were dropped, so dropping a step never lets a later ghost slip through.

Direction is the sign of the delta, so high-resolution wheels (deltas other than ±120) work.
Timing uses the event's own timestamp (`MSLLHOOKSTRUCT.time`), and 32-bit wraparound is handled.

WheelGuard never touches the following input:

- horizontal scrolling (`WM_MOUSEHWHEEL`)
- buttons and mouse movement
- **injected** events (`LLMHF_INJECTED`), such as those sent by macro tools or remote-desktop software

The hook callback does no allocation, logging or UI work. A watchdog reinstalls the hook if
Windows silently removes it (`LowLevelHooksTimeout`).

When you switch WheelGuard **off** in the tray menu, the hook is fully **uninstalled**. In that
state WheelGuard has no effect on input at all.

## Usage

Run `WheelGuard.exe`. A round green **W** icon appears in the system tray. It turns grey when WheelGuard is disabled.
You may need to drag it out of the tray overflow (^) area.

Tray menu (right-click):

| Item | |
|---|---|
| **Enabled** | Turns filtering on or off. Off removes the hook completely. |
| **Calibrate my mouse…** | About a minute: scroll slowly down, then up. WheelGuard measures your wheel's bounces and recommends settings. Click **Apply** to use them. |
| **Last test results…** | Reopens your most recent mouse test: the summary, whether it was applied, and every event. |
| **Settings…** | Opens the settings dialog. Double-clicking the icon also opens it. |
| **Start with Windows** | Adds or removes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WheelGuard`. No admin rights needed. |
| **Quit** | Exits WheelGuard. |

Settings are saved to `%APPDATA%\WheelGuard\settings.json`, written atomically (temp file, then rename).
Only one instance can run at a time.

**Requirement:** the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64),
because the exe is framework-dependent.

## How to tune it

**Easiest:** use **Calibrate my mouse…** in the tray menu. You scroll slowly one notch at a time,
first down, then up. WheelGuard knows which direction you meant, so it can classify every event
your mouse sends: wrong-direction bounces, extra steps after a bounce, or plain double-steps.
It then sets the windows just wide enough to catch them, with margin. Raw events are recorded
before filtering, so the test sees what the mouse really sends, even while WheelGuard is on.
Re-run it if the mouse gets worse.

While you scroll, the test window lists every event live:
**notch** (green), **bounce** (red, the wrong way shortly after a notch), **extra step** (orange,
the right way again right after a bounce), **double-step** (orange), and **stray tick** (purple,
the wrong way, long after a notch). Only green notches move the counter.

**If you turn the wheel and no green notch appears, press Space (or "Didn't register").** WheelGuard
looks at what arrived just before your press (up to 2.5 s back):
- a lone wrong-way tick: the click **came the wrong way**. The reverse window is widened to block
  it, as long as that stays reasonable (up to 500 ms).
- nothing: the mouse **sent nothing**. That click is counted and reported, but no software can
  recover a click that was never sent. If many clicks are lost, the wheel sensor needs cleaning or
  replacing.

Marked clicks count toward the 25 per step. "Undo last mark" removes a mistaken press.

Every test is saved as JSON in `%APPDATA%\WheelGuard\calibrations\`. The newest 20 are kept.
Each file holds the raw events, how each was classified, the result and whether you applied it.

**By hand:** open **Settings…** and scroll in a long web page. The counter **"Events blocked this session"**
shows how often WheelGuard steps in.

- **Still seeing jumps?** Raise *ReverseBlockMs*. Try 150, then 200 ms.
- **A quick deliberate change of direction feels sluggish?** Lower *ReverseBlockMs*. After a
  direction change, notches are ignored until this much time has passed since the last notch in
  the old direction. At 120 ms that delay is barely noticeable.
- **One click scrolls 2–3 steps the same way?** Raise *"Ignore the extra step after a bounce"*
  (try 80–100 ms).
- **Single notches still scroll two lines with no bounce involved?** Enable the same-direction filter
  with 10–20 ms. Don't set it too high: fast flick-scrolling sends notches only ~5–10 ms apart.

Changes apply immediately. They are saved when you close the dialog.

## Building

You need the .NET 8 SDK.

```powershell
dotnet test                                                    # run unit tests
dotnet publish src/WheelGuard/WheelGuard.csproj -c Release -o publish
```

The output is a single file: `publish\WheelGuard.exe`.

Project layout:

- `src/WheelGuard.Core`: pure filter logic (`WheelFilter`), calibration analysis
  (`CalibrationAnalyzer`) and settings. No Win32 code.
- `src/WheelGuard`: WinForms tray app, hook, settings dialog.
- `tests/WheelGuard.Tests`: xUnit tests. They cover normal scrolling, fast real reversals,
  ghost reversals, the post-bounce and double-step filters, timer wraparound, calibration analysis
  (including replaying recommendations through the filter) and settings persistence.

## Known limitations

- **Elevated (administrator) windows:** the hook does not filter windows running as administrator,
  unless WheelGuard itself is also run elevated.
- **Games that use Raw Input are not filtered.** Many games read the mouse through Raw Input
  (`WM_INPUT`), DirectInput or HID. Blocking an event in a low-level hook removes the
  `WM_MOUSEWHEEL` message, but the Raw Input copy of the event is still delivered. This was
  verified by experiment on Windows 11 with injected wheel events: with the hook blocking,
  5 of 5 events still arrived as `WM_INPUT`. So in those games, WheelGuard neither helps nor
  interferes. Browsers, Explorer, Office, editors and most normal apps use `WM_MOUSEWHEEL`,
  and are filtered.
- The watchdog cannot tell keyboard input from mouse input. While you only type, it may
  reinstall the hook every few seconds. This is harmless and takes microseconds.

## Anti-cheat

WheelGuard does **not** inject input, read or write any other process's memory, inject DLLs, or
install a driver. It uses the same documented Windows hook API as many common utilities, such as
mouse-vendor software, AutoHotkey and accessibility tools.

Even so, **nobody but the anti-cheat vendor can guarantee you won't be flagged.** If you want zero
risk, use the tray menu to switch WheelGuard **off** (or Quit it) before you launch a game with
kernel anti-cheat (Vanguard, FACEIT, EAC, BattlEye, …).

## License

MIT. See [LICENSE](LICENSE).
