<div align="center">

<img src="assets/icon.png" width="88" alt="">

# CallStrip

**In several calls at once? See which ones can hear you, and mute the right one with a click.**

A small always-on-top bar for Windows that shows your microphone, camera and speaker for each running Zoom and Google Meet call.

English · [简体中文](README.zh-CN.md)

![Demo: a section appears for each call, the microphone of one Zoom call is switched on and off, another Zoom call is silenced on this PC](docs/demo.gif)

</div>

## Why

Mute tools usually switch your microphone off for the whole system. That does not help when you sit in two or more calls at the same time and want to talk in only one of them. CallStrip reads and clicks the mute button of each call separately, so the bar always shows what each call really sees.

## What it does

The bar appears by itself when you join a call and goes away when you leave. Every call gets its own section, however many are open. Two calls in the same app are numbered (**Zoom 1**, **Zoom 2**); hover the name to see when you joined, or which Meet it is.

| Button | What it shows | Click |
|---|---|---|
| **Microphone** | Green: people in that call can hear you. Red with a slash: muted. Grey with `?`: cannot be read, hover to see why | Mutes or unmutes you in that call |
| **Camera** | Same colours: green means people can see you | Turns your camera on or off in that call |
| **Speaker** | White: playing. Red: muted on this PC. Grey: no sound yet | Silences that call on this PC only. People still hear you. A countdown badge reminds you, and the sound comes back after 10 minutes |
| **×** | | Hides the bar until your current calls end |

- **Never takes focus.** You can click it while typing in another window, and your mouse pointer stays where it is.
- **Invisible to others.** Screen sharing, recordings and screenshots do not include it.
- **Honest about failures.** A click only counts once the app's own button has changed. If it does not, the button gets a red outline and the tooltip says what was tried.
- **Nothing leaves your PC.** No network access, no account, no browser extension.
- Drag the bar by any empty spot. It remembers where you put it.
- English and Simplified Chinese interface.

## Install

You need Windows 11 (or Windows 10 version 2004 and later), the Zoom desktop client, and Chrome for Google Meet. There is nothing to build and no runtime to install: it runs on the Windows PowerShell 5.1 that comes with Windows.

```powershell
git clone https://github.com/jeffyqwang/callstrip
cd callstrip
powershell -ExecutionPolicy Bypass -File install.ps1
```

Then join a call. `install.ps1` registers one scheduled task for your user that starts the bar at logon and brings it back within a minute if it ever stops. It needs no administrator rights and copies nothing, so keep the folder. Run it again if you move the folder.

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1 -Status      # task state and recent log
powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall   # stop and remove
```

## Commands

Bind these to a hotkey or launcher (Raycast, PowerToys, AutoHotkey, …) if you like:

| Script | Does |
|---|---|
| `src\callstrip-ctl.ps1` | Shows or hides the bar. Starts it if it is not running. `-Status` only reports |
| `audio\app-mute.ps1` | Silences all Zoom calls on this PC, or brings the sound back. `-App Meet` for Meet, `-On`, `-Off`, `-Status` |

## Tested with

| | Status |
|---|---|
| Windows 11, Zoom and Chrome in Simplified Chinese, one call in each | Used in real calls |
| Several calls in the same app | Tested with simulated meeting windows, **not yet with real ones** |
| Zoom and Chrome in English, Japanese or Traditional Chinese | Button labels are included but **not yet confirmed in a real call** |
| Windows 10 | Should work from version 2004 on, not tested |

The buttons are recognised by their labels. If a label is new to CallStrip you get a grey `?`, not a wrong state, and Zoom's label is written to the log. If that happens, please open an issue with the output of `tests\probe-readonly.ps1` (it only reads, and clicks nothing) and your app language.

## Known limits

- **A Meet call needs a visible tab.** Its buttons can be read when its tab is selected or its picture-in-picture window is open. Otherwise you see `?`. With several Meet calls, give each its own Chrome window.
- **Clicks on Meet sometimes do not register.** The button then gets a red outline and you have to click again. The cause is not found yet.
- **Silencing Meet silences all of Chrome.** Windows can only mute whole programs. A Chrome started with its own `--user-data-dir` is left alone.
- Google Meet works in Chrome only, not in Edge or other browsers yet.
- Joining several Zoom meetings at once has to be allowed by your Zoom account and settings.

## How it works

| | Reading the state | Clicking |
|---|---|---|
| **Zoom** | MSAA (`IAccessible`). The label says what a click would do, so "Unmute" means you are muted now. The buttons live in Zoom's floating window or in the `ZPControlPanelClass` toolbar window, which stays readable even while the toolbar is hidden | The MSAA default action, which Zoom sometimes rejects with `E_NOTIMPL`. Then a mouse click posted to the toolbar window, then to the floating window, then a posted Alt+A / Alt+V. Each step waits for the state to change |
| **Google Meet** | UI Automation on Chrome's accessibility tree | `InvokePattern.Invoke()` |

Posting messages to the window instead of simulating key presses keeps your focus, and it still works when another program owns the Alt+A hotkey. Zoom runs one process per meeting, which is what tells its calls apart and lets each be silenced on its own. Meet calls are told apart by the name in the tab title. The speaker button uses the same per-program mute as the Windows Volume Mixer (Core Audio, `ISimpleAudioVolume`).

Polling runs on its own thread every 0.7 seconds. If another program makes it hang, the bar stays responsive, exits after 60 seconds, and the scheduled task starts a fresh one.

<details>
<summary><b>Files, settings and tests</b></summary>

```
install.ps1               scheduled task: install, status, uninstall
src/callstrip.ps1         main loop: when to show the bar, what a click does
src/callstrip.cs          reading and clicking Zoom / Meet, drawing the bar (C# 5)
src/callstrip-ctl.ps1     show / hide / status
audio/app-audio-lib.ps1   per-program mute
audio/app-mute.ps1        the same from the command line
audio/mute-badge.ps1      countdown badge while a call is silenced
```

Everything it writes is in `%USERPROFILE%\.config\callstrip`: the log, the current state and the bar position. Put your own `zoom.png` or `meet.png` there to replace the letter tiles. Set the environment variable `CALLSTRIP_LANG` to `en` or `zh` to choose the interface language.

```powershell
powershell -STA -ExecutionPolicy Bypass -File tests\render-test.ps1      # no call needed: draws every state, fails on paint errors
powershell -STA -ExecutionPolicy Bypass -File tests\multi-call-test.ps1  # no call needed: several simulated calls, a click must change only one
powershell -STA -ExecutionPolicy Bypass -File tests\probe-readonly.ps1   # during a call: what can be read? clicks nothing
```

The `.ps1` and `.cs` files must stay UTF-8 with BOM: Windows PowerShell 5.1 reads files without one in the system code page.

</details>

## Ideas for later

Teams, Slack huddles, Discord and others (each needs its own way to read and click the buttons), Edge support, and a Chrome extension that could read Meet in a background tab and silence just that tab. Help is welcome.

## License

[MIT](LICENSE). CallStrip is an independent project and is not affiliated with or endorsed by Zoom or Google. Zoom and Google Meet are trademarks of their owners.
