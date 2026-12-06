# Crown UPS Monitor

Open-source monitoring and **automatic safe shutdown** for Crown UPSes on Windows: a desktop dashboard that lives in
the system tray, plus a background service that shuts Windows down cleanly during a power cut.

Built for the **Crown Micro CMUS-1200-M** (1200 VA / 720 W, line-interactive) and should work with other UPSes that
speak the **Megatec (Q1) protocol** through a Megatec USB chip (USB ID `0001:0000`, product name `MEC0003`) or an RS-232 cable.

> Not affiliated with or endorsed by Crown Micro. "Crown" is used only to describe compatible hardware.

## Why

The UPS ships with monitoring software on a CD that only supports up to Windows 10. Plug in its USB cable on Windows 11
and nothing happens: the UPS shows up as a generic HID device, not as a battery, so Windows can't shut down on its own.
This app talks to the UPS directly using Windows' built-in HID driver. You don't need any extra driver or NUT.

## Features

- **Automatic shutdown** after a set time on battery (default 60 s), at a battery %, or when the UPS reports low battery.
  It also works when nobody is signed in, and cancels itself if the power returns during the warning.
- **Dashboard**: live mains/output voltage, frequency, load (% and watts), battery voltage and estimated charge,
  temperature, and status flags, plus 24-hour charts with power cuts shaded.
- **Battery health**: measures how far the battery voltage drops under load during every battery test and power cut,
  compares it with the battery's first measurements, and combines that with the battery's age. The result is a health score with
  Good / Fair / Replace soon / Replace now, a "replace by" date, and an optional automatic 10-second test every 30 days.
- **Tray icon** that shows the state at a glance (green: mains, amber: on battery, red: problem) with a battery level.
- **Windows notifications** for power cut, power restored, shutdown, low battery, high load, UPS disconnected.
- **Event log** and **daily CSV history** (kept 30 days by default) in `C:\ProgramData\CrownUPS`.
- **Safe controls**: mute/unmute the alarm, 10-second battery test. Commands that could cut power to the PC are not exposed.
- **Settings** in the app: timers, action (shut down / hibernate), warning time, notifications, USB or serial connection, rated watts.
- Small (about 2 MB). Uses .NET Framework 4.8, which is already part of Windows 10/11 and updated by Windows Update.

## Install

1. Download `CrownUPS-Setup-x.y.z.exe` from [Releases](../../releases) and run it (it asks for administrator rights to install the service).
2. Connect the UPS's USB cable. The tray icon turns green within a few seconds.
3. Open the app from the tray icon to see the dashboard or change settings.

Requirements: Windows 10 (1809 or later) or Windows 11, 64-bit. The dashboard window uses the Microsoft Edge WebView2
Runtime, which is included with Windows 11. UPS protection works even without it.

**Test it once:** save your work, then unplug the UPS from the wall. The tray shows a countdown, and Windows shuts down
after the configured time plus the warning. Plug the UPS back in and start the PC.

## How it works

```
 UPS ──USB (HID, no driver)──▶ CrownUpsService.exe  (Windows service, LocalSystem)
                                 • reads the UPS every 2 s (Megatec Q1)
                                 • shutdown logic, events, history CSV
                                 • local API + dashboard on http://localhost:47815 (loopback only)
                                        ▲
                                        │ HTTP + token
                                 CrownUPS.exe  (tray app, per user)
                                 • tray icon, notifications, dashboard window (WebView2)
```

- **Service** (`CrownUPS`, automatic start, restarts itself if it fails): owns the UPS connection and does the shutdown
  (`shutdown.exe /s /f /t <warning>`), so protection does not depend on the tray app or on anyone being signed in.
- **Tray app**: starts minimized at sign-in. Closing or minimizing the window keeps it in the tray. "Exit" closes only the app; protection keeps running.
- **Protocol**: see [docs/PROTOCOL.md](docs/PROTOCOL.md).

### Security

- The API listens on `localhost` only, and HTTP.sys rejects other host names (blocks DNS rebinding).
- Reading status is open to local programs. Changing settings or sending a command needs the random token in
  `C:\ProgramData\CrownUPS\api.token`. That folder is writable only by SYSTEM and Administrators, and local users can read it.
- Only three UPS commands exist in the app: alarm toggle, quick test, cancel test. There is no code path to switch the UPS output off.
- The dashboard page has a strict Content-Security-Policy and loads nothing from the internet.

## Files and logs

| Path | What |
|---|---|
| `C:\Program Files\Crown UPS Monitor\` | App, service, dashboard page |
| `C:\ProgramData\CrownUPS\settings.json` | Settings (edit in the app) |
| `C:\ProgramData\CrownUPS\logs\events.log` | Power events and app events |
| `C:\ProgramData\CrownUPS\battery.json` | Battery health measurements and counters |
| `C:\ProgramData\CrownUPS\logs\service.log` | Diagnostic log |
| `C:\ProgramData\CrownUPS\history\yyyy-MM-dd.csv` | Readings every 10 s and on every status change |

## Troubleshooting

- **"UPS not connected"**: check the USB cable, and try another USB port. In the app, go to Settings → UPS and connection,
  where "Found now" lists matching USB devices. Other Megatec UPSes may use a different VID:PID, which you can add there.
- **Serial cable**: choose "RS-232 serial" and the COM port in Settings.
- **No notifications**: check Windows Settings → System → Notifications, and Focus / Do not disturb.
- **Service not running**: open `services.msc`, start "Crown UPS Monitor", and check `service.log`.

## Build from source

Requirements: [.NET SDK](https://dot.net) 8 or newer (builds the .NET Framework 4.8 targets) and
[Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Version 1.0.0
# Output: dist\CrownUPS-Setup-1.0.0.exe   (app files in build\app)
```

Run without installing (no admin needed, test mode never shuts down):

```powershell
src\CrownUps.Service\bin\Release\net48\CrownUpsService.exe --console --dry-run --data devdata --port 47816
src\CrownUps.Tray\bin\Release\net48\CrownUPS.exe --data devdata
```

Service options: `--console`, `--dry-run`, `--data <dir>`, `--port <n>`, `--install`, `--uninstall`.
Tray options: `--minimized`, `--data <dir>`, `--devtools`.

### Project layout

| Folder | |
|---|---|
| `src/CrownUps.Core` | USB HID and serial transports, Megatec parser, settings |
| `src/CrownUps.Service` | Windows service: monitor engine, shutdown, history, events, local API |
| `src/CrownUps.Tray` | Tray app and dashboard window (WinForms + WebView2) |
| `www/` | Dashboard page (plain HTML/JS/SVG, no external libraries) |
| `installer/` | Inno Setup script |
| `tools/make-icon.ps1` | Generates `assets/app.ico` |

Releases are built by GitHub Actions when a tag like `v1.0.0` is pushed ([.github/workflows/build.yml](.github/workflows/build.yml)).

## License

[MIT](LICENSE). Third-party components: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
