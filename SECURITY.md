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
| Local API (`http://localhost:47815`) | Bound to loopback via HTTP.sys with a `localhost` prefix, so requests for any other host name are rejected (blocks DNS rebinding) |
| Who can change settings | Every local user can read the token, so that each user's tray app can change settings. This is deliberate: it means any program running on the PC, under any account, can also change settings (for example turn automatic shutdown off) or start a battery test. It cannot do anything else, and cannot reach the UPS output-off commands, which don't exist in the app |
| Changing settings / sending UPS commands | Requires a random 256-bit token from `C:\ProgramData\CrownUPS\api.token`; compared in constant time; browser requests from other origins are refused |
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
