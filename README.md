<div align="center">

<img src="assets/logo.png" width="104" alt="Crown UPS Monitor logo">

# Crown UPS Monitor

**Automatic safe shutdown, a live dashboard and battery health tracking for Crown UPSes on Windows.**<br>
No drivers. No NUT. No old CD software.

[![Build](https://github.com/MuhammadAliKhan1/crown-ups-monitor/actions/workflows/build.yml/badge.svg)](https://github.com/MuhammadAliKhan1/crown-ups-monitor/actions/workflows/build.yml)
[![CodeQL](https://github.com/MuhammadAliKhan1/crown-ups-monitor/actions/workflows/codeql.yml/badge.svg)](https://github.com/MuhammadAliKhan1/crown-ups-monitor/actions/workflows/codeql.yml)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/MuhammadAliKhan1/crown-ups-monitor/badge)](https://scorecard.dev/viewer/?uri=github.com/MuhammadAliKhan1/crown-ups-monitor)
[![Latest release](https://img.shields.io/github/v/release/MuhammadAliKhan1/crown-ups-monitor?logo=github&color=e0182d)](https://github.com/MuhammadAliKhan1/crown-ups-monitor/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/MuhammadAliKhan1/crown-ups-monitor/total?color=338ced)](https://github.com/MuhammadAliKhan1/crown-ups-monitor/releases)
<br>
[![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?logo=windows&logoColor=white)](#-install)
[![.NET Framework 4.8](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/download/dotnet-framework/net48)
[![Installer size](https://img.shields.io/badge/installer-2.2%20MB-555)](https://github.com/MuhammadAliKhan1/crown-ups-monitor/releases/latest)
[![License: MIT](https://img.shields.io/github/license/MuhammadAliKhan1/crown-ups-monitor?color=0aac23)](LICENSE)
[![PRs welcome](https://img.shields.io/badge/PRs-welcome-0aac23)](CONTRIBUTING.md)

<br>

[![Download for Windows](https://img.shields.io/badge/Download%20for%20Windows-e0182d?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/MuhammadAliKhan1/crown-ups-monitor/releases/latest)

[Features](#-features) · [Install](#-install) · [Compatibility](#-compatibility) · [How it works](#-how-it-works) · [Security](#-security) · [Build](#-build-from-source)

<br>

<img src="docs/images/dashboard.png" alt="Crown UPS Monitor dashboard" width="920">

</div>

> [!NOTE]
> Community project. Not affiliated with or endorsed by Crown Micro. "Crown" only describes compatible hardware.

## 💡 Why

Crown's UPS monitoring software came on a CD and only supports up to Windows 10. Plug the USB cable into a Windows 11 PC
and *nothing happens*: the UPS shows up as a generic HID device, not a battery, so Windows can't shut down by itself.
When the power goes out, the PC runs until the battery dies and then loses power with your work still open.

Crown UPS Monitor talks to the UPS's USB chip directly through Windows' **built-in** HID driver. When the power has been out
for the time you choose, it **shuts Windows down cleanly** and cancels if the power comes back first.

## ✨ Features

<table>
<tr>
<td width="50%" valign="top">

**🔌 Automatic safe shutdown**<br>
After *N* seconds on battery, at a battery %, or when the UPS reports low battery. Runs as a Windows service, so it also works at
the login screen. Gives an on-screen warning and cancels itself if power returns.

</td>
<td width="50%" valign="top">

**📊 Live dashboard**<br>
Mains and output voltage, frequency, load in % and watts, battery voltage and charge, temperature and status flags, updated every 2 seconds.
Charts from 15 minutes to 30 days with power cuts shaded: drag to zoom in, and short dips stay visible as a lowest-to-highest band.

</td>
</tr>
<tr>
<td valign="top">

**🔋 Battery health**<br>
Measures how far the battery voltage drops under load during every test and power cut, and tracks it against the battery's first measurements and its age.
Tells you when to **replace the battery**, with an optional automatic test every 30 days.

</td>
<td valign="top">

**🔔 Tray app & notifications**<br>
Starts minimized in the system tray. The icon shows green, amber or red with the battery level. Windows notifications for power cut,
power restored, shutdown, low battery, high load, battery health and UPS disconnected.

</td>
</tr>
<tr>
<td valign="top">

**📝 Events & history**<br>
Every power event in an event log, plus daily CSV files (kept 30 days by default) you can open in Excel.

</td>
<td valign="top">

**🛡️ Safe by design**<br>
Only three harmless UPS commands exist: alarm toggle, 10-second test and cancel test. Every change needs Windows administrator approval,
and the code is scanned by CodeQL. See [Security](#-security).

</td>
</tr>
</table>

<details>
<summary><b>📸 More screenshots</b></summary>
<br>

| History (with a real power cut) | Battery health |
|---|---|
| <img src="docs/images/history.png" alt="History charts"> | <img src="docs/images/battery.png" alt="Battery health"> |

</details>

## ⬇️ Install

1. Download **`CrownUPS-Setup-x.y.z.exe`** from the [latest release](https://github.com/MuhammadAliKhan1/crown-ups-monitor/releases/latest) and run it. It asks for admin rights to install the background service.
2. Connect the UPS's USB cable. The tray icon turns **green** within a few seconds.
3. Click the tray icon to open the dashboard. Defaults: shut down after **60 s** on battery, with a **10 s** warning. Changing a setting asks for administrator approval (the Windows "Yes / No" prompt).

> [!TIP]
> **Test it once:** save your work and unplug the UPS from the wall. The dashboard counts down, and Windows shuts down. Plug the UPS back in and start the PC.

> [!IMPORTANT]
> The installer isn't code-signed yet, so SmartScreen may say "Windows protected your PC". Click **More info → Run anyway**,
> or first [verify the download](SECURITY.md#verifying-a-download).

**Requirements:** Windows 10 1809+ or Windows 11, 64-bit. The dashboard window uses Microsoft Edge WebView2, which comes with Windows 11.
So far tested on Windows 11; a [compatibility report](https://github.com/MuhammadAliKhan1/crown-ups-monitor/issues/new?template=compatibility-report.yml) from Windows 10 is very welcome.

| | How |
|---|---|
| **Upgrade** | Run the newer installer. Settings, history and battery data are kept. |
| **Uninstall** | *Settings → Apps → Installed apps → Crown UPS Monitor*, or *Start menu → Crown UPS Monitor → Uninstall*. You can keep or delete your history. |
| **Silent** | `CrownUPS-Setup-x.y.z.exe /VERYSILENT` · uninstall: `"C:\Program Files\Crown UPS Monitor\unins000.exe" /VERYSILENT` |

## ✅ Compatibility

| UPS | Connection | Status |
|---|---|---|
| Crown Micro **CMUS-1200-M** (1200 VA / 720 W) | USB `0001:0000` (MEC0003) | ✅ Fully tested, including a real power cut |
| Other UPSes with USB ID `0001:0000` / Megatec MEC0003 chip | USB | 🟡 Likely, not yet confirmed |
| Megatec / Q1 protocol UPSes | RS-232 serial | 🟡 Likely, not yet confirmed |
| UPSes Windows already shows as "HID UPS Battery" (APC, CyberPower, Eaton…) | USB | ❌ Use Windows Power Options |

**Tried it on another UPS? 🙌** Add it to [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md) with a pull request ([how](CONTRIBUTING.md#adding-a-ups-to-the-compatibility-list)),
or open a [compatibility report](https://github.com/MuhammadAliKhan1/crown-ups-monitor/issues/new?template=compatibility-report.yml). Reports that it *didn't* work help too.

## ⚙️ How it works

```mermaid
flowchart LR
    UPS["UPS<br/>MEC0003 USB chip"] -- "USB HID<br/>(in-box driver)" --> SVC
    subgraph PC["Your Windows PC"]
        SVC["CrownUpsService.exe<br/>Windows service"] -- "localhost:47815 (read-only)<br/>+ control pipe (admin approval)" --> TRAY["CrownUPS.exe<br/>tray app + dashboard"]
        SVC -- "shutdown.exe" --> WIN["Windows<br/>safe shutdown"]
        SVC --> DATA[("ProgramData\CrownUPS<br/>settings · events · history · battery")]
    end
```

- The **service** (`CrownUPS`, automatic start, restarts itself if it fails) reads the UPS every 2 seconds using the Megatec `Q1` command,
  sent as a USB string-descriptor request. It owns the shutdown logic, so protection never depends on the tray app or on anyone being signed in.
- The **tray app** shows the dashboard (served by the service) in a WebView2 window. Closing it keeps it in the tray, and *Exit* closes only the app.
- Protocol details, status bits and the battery health method are in [docs/PROTOCOL.md](docs/PROTOCOL.md).

<details>
<summary><b>Files and logs</b></summary>

| Path | What |
|---|---|
| `C:\Program Files\Crown UPS Monitor\` | App, service, dashboard page |
| `C:\ProgramData\CrownUPS\settings.json` | Settings (change them in the app) |
| `C:\ProgramData\CrownUPS\battery.json` | Battery health measurements and counters |
| `C:\ProgramData\CrownUPS\logs\events.log` | Power events and app events |
| `C:\ProgramData\CrownUPS\logs\service.log` | Diagnostic log |
| `C:\ProgramData\CrownUPS\history\yyyy-MM-dd.csv` | Readings every 10 s and on every status change |

</details>

<details>
<summary><b>Troubleshooting</b></summary>

- **"UPS not connected"**: check the USB cable and try another port. *Settings → UPS & Connection* shows matching USB devices under "Found now".
- **Serial cable**: choose *RS-232 serial* and the COM port in Settings.
- **No notifications**: check *Windows Settings → System → Notifications* and Do Not Disturb.
- **Service not running**: open `services.msc`, start *Crown UPS Monitor*, then check `service.log`.

</details>

## 🛡️ Security

- **Code scanning:** [CodeQL](https://github.com/MuhammadAliKhan1/crown-ups-monitor/security/code-scanning) (`security-extended` rules) checks the C#, JavaScript and workflow code on every push and weekly.
- **Supply chain:** [OpenSSF Scorecard](https://scorecard.dev/viewer/?uri=github.com/MuhammadAliKhan1/crown-ups-monitor) rates the project's practices, every GitHub Action is pinned to a commit, and Dependabot watches dependencies.
- **Releases:** built by GitHub Actions from the tagged commit, with `SHA256SUMS.txt` and a signed [build provenance attestation](https://github.com/MuhammadAliKhan1/crown-ups-monitor/attestations).
- **Runtime:** every change needs Windows administrator approval (checked by the service itself), read-only loopback API, read-only data folder for standard users, strict CSP, and no internet access needed.

Found a vulnerability? Please report it **privately**. See [SECURITY.md](SECURITY.md).

## 🛠️ Build from source

You need the [.NET SDK](https://dot.net) 10 and [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Version 1.0.0   # → dist\CrownUPS-Setup-1.0.0.exe
```

| Folder | |
|---|---|
| [`src/CrownUps.Core`](src/CrownUps.Core) | USB HID and serial transports, Megatec parser, settings |
| [`src/CrownUps.Service`](src/CrownUps.Service) | Windows service: monitor, shutdown, battery health, history, events, local API |
| [`src/CrownUps.Tray`](src/CrownUps.Tray) | Tray app and dashboard window (WinForms + WebView2) |
| [`www/`](www) | Dashboard (plain HTML/JS/SVG, no external libraries) |
| [`installer/`](installer) | Inno Setup script |

Dev loop, test mode and contribution guidelines: [CONTRIBUTING.md](CONTRIBUTING.md). What changed in each version: [CHANGELOG.md](CHANGELOG.md).

## 🤝 Contributing

Compatibility reports, bug reports, docs and code are all welcome. Start with [CONTRIBUTING.md](CONTRIBUTING.md).
If the app saved your work during a power cut, a ⭐ helps others find it.

## 🙏 Acknowledgements

- [Network UPS Tools](https://networkupstools.org/): its source code and docs were the reference for the Megatec protocol and the MEC0003 USB string indexes. No NUT code is included.
- [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) for the dashboard window ([notices](THIRD-PARTY-NOTICES.md)).

## 📄 License

[MIT](LICENSE) © Crown UPS Monitor contributors
