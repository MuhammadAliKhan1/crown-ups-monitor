## ⬇️ Install

1. Download **`CrownUPS-Setup-{{VERSION}}.exe`** below and run it. Click **Yes** when Windows asks for administrator rights (needed for the background service).
2. If SmartScreen shows "Windows protected your PC", click **More info → Run anyway**. The installer is not code-signed yet; see *Verify* below.
3. Connect the UPS's USB cable. The tray icon turns green within a few seconds.

Requirements: Windows 10 (1809+) or 11, 64-bit. The dashboard uses Microsoft Edge WebView2, which comes with Windows 11.

<details>
<summary>Silent install (IT / scripts)</summary>

```powershell
.\CrownUPS-Setup-{{VERSION}}.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
```
</details>

## 🔄 Upgrade

Run the new installer over the old one. Settings, history and battery health data are kept, and the service restarts on its own.

Since 1.2.0, every change in the app (settings, alarm, battery test) asks for Windows administrator approval. Click **Yes** in the prompt to apply it.

## 🗑️ Uninstall

Use any of these:

- **Windows Settings → Apps → Installed apps → Crown UPS Monitor → Uninstall**
- **Start menu → Crown UPS Monitor → Uninstall Crown UPS Monitor**
- Silent: `& "C:\Program Files\Crown UPS Monitor\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES`

The uninstaller removes the service, the app and the startup entry. It then asks whether to delete your history and settings in `C:\ProgramData\CrownUPS` (kept by default; a silent uninstall keeps them).

## 🔐 Verify

```powershell
Get-FileHash .\CrownUPS-Setup-{{VERSION}}.exe -Algorithm SHA256   # compare with SHA256SUMS.txt
gh attestation verify .\CrownUPS-Setup-{{VERSION}}.exe -R MuhammadAliKhan1/crown-ups-monitor
```

Built on GitHub Actions from the tagged commit, with a signed [build provenance attestation](https://github.com/MuhammadAliKhan1/crown-ups-monitor/attestations).
