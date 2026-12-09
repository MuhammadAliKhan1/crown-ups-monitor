# Security policy

Crown UPS Monitor runs a Windows service as LocalSystem and can shut the PC down, so security issues are taken seriously.

## Supported versions

Only the [latest release](https://github.com/MuhammadAliKhan1/crown-ups-monitor/releases/latest) gets security fixes.
Upgrade by running the newer installer over the old one; settings and history are kept.

## Reporting a vulnerability

**Please do not open a public issue.** Report it privately through
[GitHub's private vulnerability reporting](https://github.com/MuhammadAliKhan1/crown-ups-monitor/security/advisories/new)
(**Security** tab → **Report a vulnerability**).

Include the version, what an attacker can do, and steps to reproduce. You can expect an acknowledgement within 7 days.
A fix is released as soon as it is ready, and you are credited in the advisory unless you prefer not to be.

## Security design

| Area | How it is protected |
|---|---|
| Local API (`http://localhost:47815`) | **Read-only.** Bound to loopback via HTTP.sys with a `localhost` prefix, so requests for any other host name are rejected (blocks DNS rebinding). It cannot change anything |
| Changing settings / sending UPS commands | **Needs Windows administrator approval (UAC), every time.** Changes go over a local named pipe owned by the service. Windows tells the service which account is calling, and the service accepts only an administrator with approval (an elevated process). Standard users and programs running without approval, including in an administrator's own session, are refused. There is no shared password to steal |
| Refused attempts | Logged in the event list with the Windows account that tried (at most one event a minute). Every accepted change is logged with the account and the old → new values |
| Impersonating the service | Before sending a change, the app checks that the pipe is owned by SYSTEM or Administrators, so a program that grabbed the pipe name while the service was stopped never receives it. Pipes are opened at identification level, so the other end can't act as the approved process |
| Stopping or removing protection | The service, its files and its data folder can only be stopped or changed by administrators (standard users can only read) |
| Data folder | `C:\ProgramData\CrownUPS` is writable only by SYSTEM and Administrators; standard users can read |
| UPS commands | Allow-list of three safe commands (alarm toggle, 10-second test, cancel test). No code path can switch the UPS output off |
| Dashboard page | Strict Content-Security-Policy, no third-party scripts or network requests; all values HTML-escaped |
| Desktop window | WebView2 navigation restricted to the local dashboard; other links open in the default browser; dev tools off |
| Settings input | Every value validated and clamped to a safe range before it is saved |
| Dependencies | One NuGet package (Microsoft WebView2). Watched by Dependabot |
| Code | Scanned by [CodeQL](https://github.com/MuhammadAliKhan1/crown-ups-monitor/security/code-scanning) on every push and weekly |
| Releases | Built on GitHub Actions from the tagged commit, with SHA-256 checksums and a signed build provenance attestation |

## Verifying a download

```powershell
# Compare with SHA256SUMS.txt from the release
Get-FileHash .\CrownUPS-Setup-1.1.3.exe -Algorithm SHA256

# Check it was built by this repository's workflow (needs the GitHub CLI)
gh attestation verify .\CrownUPS-Setup-1.1.3.exe -R MuhammadAliKhan1/crown-ups-monitor
```

The installer is not code-signed yet, so Windows SmartScreen may warn on first run ("More info" → "Run anyway").
