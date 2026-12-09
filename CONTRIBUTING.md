# Contributing

Thanks for helping! Bug reports, UPS compatibility reports, docs fixes and code are all welcome.

## Adding a UPS to the compatibility list

1. Install the [latest release](https://github.com/MuhammadAliKhan1/crown-ups-monitor/releases/latest) and connect your UPS.
2. Open the app's **UPS Details** tab and note the connection, USB ID, firmware and raw replies.
3. Test what you safely can:
   - **Readings:** live values appear on the dashboard.
   - **Battery test:** Dashboard → Battery Test → Run Quick Test (10 seconds on battery).
   - **Power cut:** save your work, unplug the UPS from the wall, and confirm Windows shuts down after the set time.
4. [Fork the repo](https://github.com/MuhammadAliKhan1/crown-ups-monitor/fork), add a row to the **Tested** table in
   [`docs/COMPATIBILITY.md`](docs/COMPATIBILITY.md), and open a pull request titled `Compatibility: <brand model>`.

If something did not work, open a [compatibility report](https://github.com/MuhammadAliKhan1/crown-ups-monitor/issues/new?template=compatibility-report.yml)
instead. Those are just as useful.

## Reporting bugs

Open an [issue](https://github.com/MuhammadAliKhan1/crown-ups-monitor/issues/new?template=bug-report.yml) with the app version,
Windows version, UPS model and the relevant lines from `C:\ProgramData\CrownUPS\logs\service.log` and `events.log`.
**Security problems:** follow [SECURITY.md](SECURITY.md) instead. Please don't post them publicly.

## Working on the code

Requirements: Windows, the [.NET SDK](https://dot.net) 10 (pinned in `global.json`), and [Inno Setup 6](https://jrsoftware.org/isinfo.php) for the installer.

```powershell
# Run the unit tests
dotnet test tests\CrownUps.Tests -c Release

# Build everything (app files in build\app, installer in dist\)
powershell -ExecutionPolicy Bypass -File build.ps1 -Version 0.0.0

# Run without installing. --dry-run never shuts the PC down.
src\CrownUps.Service\bin\Release\net48\CrownUpsService.exe --console --dry-run --data devdata --port 47816
src\CrownUps.Tray\bin\Release\net48\CrownUPS.exe --data devdata
```

Please keep these properties when changing things:

- **Safety first.** No code path may switch the UPS output off, and shutdown logic must keep working when the dashboard or tray app is closed.
- **Every change needs administrator approval.** Settings and UPS commands only go through the service's control pipe, which checks
  with Windows that the caller is an approved administrator. Don't add another way to change things (for example an HTTP endpoint).
  In a dev run, saving a setting shows the Windows approval prompt too.
- **No new runtime dependencies** unless really needed. The app targets .NET Framework 4.8, which ships with Windows.
- **The dashboard stays offline.** No CDNs, fonts or scripts from the internet; the Content-Security-Policy blocks them anyway.
- **Shutdown and protocol changes come with a test** in `tests/CrownUps.Tests`. The engine runs there against a pretend UPS,
  a pretend `shutdown.exe` and a test clock, so power cuts, failures and wake-ups can be checked without touching the PC.
- Pull requests run the unit tests, the build and CodeQL checks automatically.

## Releases

Maintainers push a tag such as `v1.2.0`. GitHub Actions builds the installer, writes checksums, attests build provenance,
and publishes the release with install and uninstall notes.
