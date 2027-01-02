# OLEDilema

A small Windows tray app that protects OLED monitors from burn-in.

Windows does not turn the screen off while a movie or a game is running, and a connected controller can keep it on for
good. OLEDilema blacks out the monitors you choose anyway, and leaves the others alone.

<img src="docs/settings.png" width="400" alt="OLEDilema settings: General tab"> <img src="docs/settings-dimming.png" width="400" alt="OLEDilema settings: Behavior tab">

## What it does

1. **Dims, then goes black** after 5 minutes without input (10 during a movie or game). On an OLED, black means the pixels
   are off. The dimming lasts 10 seconds and is a warning: move the mouse, click or press a key on that monitor
   to cancel it.
2. **Dims to about 40% of the light after 2 minutes** while you work on another monitor (5 minutes if a video
   or game plays on it in a window, never while it plays full screen). It comes back when you use it or rest the mouse on it for
   half a second. This is a see-through dark window; the monitor's own brightness setting is not touched.
   Optionally, the other monitors are dimmed too, while a movie or a game fills a protected one and you do not use them. They
   never go black, and a monitor that plays its own video stays lit. Off by default; it is for comfort and does not protect them.
3. **Goes black when you only work on another monitor**: 5 minutes (10 during a movie or game) without a click, scroll, key,
   controller button or clear mouse movement on the protected one. A small bump, or a mouse that only crosses it or lies
   still on it, does not count. When a movie, video or game closes, ends or is paused, the normal times start from that moment.
   A pause is noticed within about a minute.
4. **Real standby after 15 more minutes**, for that monitor only. Your windows stay where they are, and the monitor gets a
   chance to run its own maintenance (pixel refresh). If something stays visible above the black, such as Task Manager set
   to "Always on top", standby comes after 10 seconds.
5. **While the PC is locked**, asks all monitors for standby; if something wakes them right away, lowers the brightness of
   the protected ones until you unlock.

All of these times can be changed in the settings, except the 10 seconds before the early standby.

## Waking the monitor

| Action | Wakes it |
|---|---|
| Click on the black screen | Always |
| Clear mouse movement over it, not a small bump | Optional, off by default |
| A key, when the active window is on it | Always |
| Shift, Ctrl or Alt alone, right after moving the mouse onto it | Always |
| Controller button, when the game is on it | On by default |
| Typing, playing or moving the mouse on another monitor | Never |

If every monitor is protected, any key or controller button wakes them all.

## All monitors to standby

Press **Ctrl+Alt+Shift+End**, or choose **All monitors > Standby** from the tray menu. The screens go black at once and enter
standby after you release the keys. The PC keeps running: music and downloads go on.

- **Any key, click or controller button wakes them all.** So does the same combination.
- A small bump of the mouse lights the monitors, but they stay black and go back to standby after about 10 seconds.
- The combination can be changed or turned off in the settings. It also works in games and while protection is paused, but not
  on the lock screen.

## Wear map (optional)

Off by default. Turn on **Keep a wear map** in the settings to see which areas of the protected monitors show the most light,
such as a taskbar or a game's interface. **Show** opens the map in your browser; **Wear map > Start over** in the tray menu
begins a new one and keeps the previous file.

While on, it reads the picture once a minute (every 5 minutes during a full-screen movie or game), adds the light of each
small square to a total and forgets the picture. The totals stay in a `wear-….dat` file next to the program. While off, it
uses no processor time.

It is an estimate, not a measurement of the panel: it starts from zero, and HDR, protected movies and some full-screen games
may be read wrongly.

## Dark title bars for old programs (optional)

Off by default. Old programs keep a white title bar even when Windows is in dark mode. With **Dark title bars for old
programs** on, it becomes dark too, which also means less bright, static light on an OLED. Only the title bar changes: menus
and toolbars belong to the program.

A window turns dark when it becomes active. After you exit OLEDilema, the windows already changed stay dark until they are
closed, and new ones are light. Turning the option off undoes it. Programs run as administrator may stay light.

## Install

Requires Windows 10 or 11 (64-bit). There is nothing else to install.

1. Download `OLEDilema.exe` from [Releases](../../releases) and put it in a folder of its own.
2. Run it. The app is not signed, so Windows may show a SmartScreen warning.
3. Right-click the moon icon near the clock, open **Settings…**, check which monitors are protected and turn on
   **Start with Windows**.

Double-click the tray icon to black out the monitor right away. The right-click menu also has a pause; "Until I resume" ends
by itself after 4 hours without activity.

**Update:** choose **Exit OLEDilema** from the menu, replace `OLEDilema.exe` and start it again. Your settings are kept.

**Uninstall:** turn off **Start with Windows**, choose **Exit OLEDilema** from the menu, then delete the folder and the
desktop shortcut, if you made one.

## Good to know

- **Standby needs DDC/CI**, which most monitors support (check the monitor's own menu). Without it, the screen just stays
  black. Only OLEDilema can end this standby; if a monitor ever stays off, press its power button.
- **Two monitors of the same model** are protected together and only go black: standby and brightness commands cannot tell
  them apart.
- **If a protected monitor is not found** for a minute, a message above the clock tells you. It stays until you close it, or
  for ten minutes in which you use the PC. This can happen when you move the monitor to another cable or port, or duplicate the
  picture on two monitors.
- **After a crash**, Windows starts OLEDilema again if it had been running for at least a minute.
- **Controllers** can undo the standby if another program listens to them all the time. If the monitors keep waking, unplug
  the controller.
- **A video or game in a window** is noticed if it has sound, keeps the screen on (as video players do) and covers at least
  about a tenth of the monitor. A muted video, or a game that does not ask to keep the screen on, gets the normal times.
- **Watching long movies?** Turn on **Full-screen movie with sound** in the settings: while one plays, the screen goes black after
  60 minutes instead of 10. Off by default. It does not apply to a paused movie, nor to games that Windows recognises,
  because their sound goes on in a menu too.
- **Games in exclusive full-screen mode** have not been tested.
- **Tested on one PC** (Windows 11, Alienware AW3426DW). Reports from other monitors are welcome.
- No admin rights, no keyboard hooks, no network access. It only checks that a key was pressed and never stores
  which one. It reads the picture on the screen only while the wear map is on, or a few thin lines of it about twice
  a minute to see whether a movie or video is paused; those are only compared and then forgotten. It never records sound: it only
  checks which programs are playing some.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Uses the C# compiler that ships with Windows; Visual Studio is not needed. Close OLEDilema first if it runs from the same
folder. Settings are kept in `settings.ini`, next to the program.

| File in `src` | What it does |
|---|---|
| `TrayApp.cs` | The main logic: when to dim, go black and wake; tray menu; locked PC |
| `InputReader.cs`, `PadReader.cs` | Keyboard and mouse activity (Raw Input), controller buttons (HID) |
| `Overlay.cs`, `UnusedDimmer.cs` | The black window over a monitor; the dimming while you use another one |
| `VideoWatch.cs` | Notices a video or a game playing in a window |
| `WearMap.cs` | The optional map of the most used areas |
| `DarkTitles.cs` | The optional dark title bars |
| `Shortcut.cs` | The key combination for all monitors, and its field in the settings |
| `MonitorControl.cs` | Standby and brightness (DDC/CI, Windows HDR) |
| `Monitors.cs`, `Native.cs` | Monitor list, Windows API calls |
| `Recovery.cs`, `Notice.cs` | Going on after an error; the messages above the clock |
| `Settings.cs`, `SettingsForm.cs`, `Theme.cs`, `IconArt.cs` | Settings file, startup, log, settings window, look |

## License

[MIT](LICENSE)
