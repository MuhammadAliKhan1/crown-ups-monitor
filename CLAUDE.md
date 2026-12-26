# CLAUDE.md: project handoff for Crown UPS Monitor

Read this first. It holds everything a new session needs to keep working on this repo: what the app is, how it works,
decisions already made (don't re-litigate them), how to build / test / release, and the traps we already hit.

Repo: https://github.com/MuhammadAliKhan1/crown-ups-monitor (public, MIT). Owner: GitHub user `MuhammadAliKhan1`.
State at handoff (2026-12-17): **v1.2.6 released** (dashboard accessibility to WCAG 2.2 AA: keyboard, contrast, screen readers, Zoom In button, narrow windows, contrast themes; no highlight when dragging to zoom). 1.2.5: power cuts that end while Windows is off are closed off; time on battery saved throughout; rest data kept across a service restart. 1.2.4: Automatic Test Hours setting. 1.2.3: auto test waits for 10 min of charging readings; a baseline taken right after start-up is set aside. 1.2.2: Battery page fixes (real last-test time, false 1.2.0 power cuts removed, next-test reason); v1.2.0 added (admin approval for every change, battery health method 3, chart zoom). 1.2.1 fixes USB drops during tests (no fast polling), the end-of-test false power cut, and battery method 4.
v1.1.3 was tested end-to-end including a real power cut (2026-12-07). In 1.2.0 the approved-change path was tested on the owner's PC with a dev build.

## What it is

Windows tray app plus a Windows service that monitors a **Crown Micro CMUS-1200-M** UPS (1200 VA / 720 W, line-interactive)
over USB. It shuts Windows down safely during a power cut, shows a live dashboard, and tracks battery health. It replaces the
vendor's CD software, which only supports up to Windows 10. The owner wants it to be a polished, installable open-source project
that anyone with a Crown / Megatec UPS can use. **Windows only** for now.

## Owner preferences and decisions (settled)

- **No code signing.** Owner declined SignPath and paid certificates. Don't push it again; the README/SECURITY.md already explain the SmartScreen warning.
- **No paid services.** Free tooling only (GitHub Actions, CodeQL, Scorecard, Dependabot).
- **No NUT dependency.** The app talks to the UPS directly. NUT was used briefly as an interim setup and has been removed from the PC.
- **UI style = AMD Adrenalin software:** dark charcoal, full width (no side margins), red accent `#e0182d`, a top bar with a red logo
  block, main tabs plus a second tab row, flat panels split by 2px dividers, centered label/value tiles, rows with the control on the right,
  red toggles and buttons. Charts keep the blue/orange data palette (red means critical status).
- **Accessibility = WCAG 2.2 AA** (checked 2026-12-17). Keep: `--ink-3` ≥ 4.5:1 and `--control-edge` ≥ 3:1 on panels; no
  information only on hover (use the `.help` disclosure buttons or visible notes); a button alternative for every drag (Zoom In);
  the tabs pattern with arrow keys; don't re-render focusable controls on the 2 s refresh (use `setText`, keep focus); setting
  rows get their name/description from the row title automatically; `announce()` for status changes; the `forced-colors` block.
- **Safety first:** never add a code path that switches the UPS output off (`S<n>`, `S<n>R<m>`), never expose `TL` (deep test).
  Shutdown must keep working when the tray app is closed or nobody is signed in.
- Owner's chosen setting on their PC: shut down after **15 s** on battery (set 2026-12-16; was 30 s), 10 s warning. Advised against 10 s (short flickers would shut the PC down).
- **No automatic alarm mute** during power cuts (owner decided 2026-12-11). The beep stays a backup warning; the manual Mute / Unmute button remains.
- **No timed (30 s) battery test**: not possible over this USB chip (see Battery health). Don't propose it again.
- Commits use the GitHub no-reply email `41667480+MuhammadAliKhan1@users.noreply.github.com` (set in repo-local git config). Never use a personal email.
- Release = push a `vX.Y.Z` tag; CI builds and publishes. Every release must include install + uninstall instructions (they come from `.github/release-notes.md`).
- Explain things plainly; the owner is not a UPS or electronics specialist.

## Hardware facts (verified on the real device)

- USB device: `USB\VID_0001&PID_0000`, product string **`MEC0003`** (Megatec USB chip), HID usage page **0x86**.
  Windows' "HID UPS Battery" driver only matches page 0x84, so Windows never treats it as a battery.
- Protocol: **Megatec Q1**. Over USB each command is a **string-descriptor request** ("Krauler" style, per NUT `nutdrv_qx`),
  done with `HidD_GetIndexedString` through the in-box HID driver. No driver or admin rights needed.

  | Cmd | Index | Notes |
  |---|---|---|
  | `Q1` status | 0x03 | `(242.0 000.0 244.0 018 50.1 27.1 29.0 00001000` |
  | `F` rating | 0x0D | `#   .   .  24.00   . ` (only the 24 V battery is filled in) |
  | `I` info | 0x0C | `#` + spaces + `V3.8` (firmware only) |
  | `T` 10-s test | 0x04 | During the test the UPS reports bits `10001100` (OB + CAL) |
  | `TL` deep test | 0x05 | **not used** |
  | `Q` beeper toggle | 0x07 | Returns ok but bit0 doesn't change on mains, so the state is unknowable. UI says "Mute / Unmute Alarm" |
  | `C` / `CT` cancel | 0x0B | |
- The UPS's readings **lag about 4 s** after a state change.
- Battery: 24 V (2×12 V). Float voltage on mains 27.2–27.5 V. On battery at ~40% load it settles around 24.6–25.6 V.
  Load reads ~18% on mains and ~40% on battery (inverter losses).
- Mains here: ~240 V / 50 Hz.
- Real power cut (2026-12-07): the app shut Windows down at 60 s, the setting at the time.
- Real power cut (2026-12-16 22:03, ~40 min): shut down at 30 s, Windows off at 22:04:27. Load 32% → ~56% on battery, 27.4 → 23.9 V.
  The UPS kept its outlets on after Windows was off and ran its battery flat (it never switches itself off; we don't send `S`).
  1.2.4 never recorded that cut's end (fixed in 1.2.5).

## Architecture

```
UPS --USB HID--> CrownUpsService.exe (Windows service "CrownUPS", LocalSystem, auto start, restarts on failure)
                   Engine: poll every PollSeconds (2 s) -> evaluate -> shutdown.exe; history; events; battery health
                   ApiServer: HttpListener http://localhost:47815/ (loopback only, READ-ONLY) + serves www/
                   ControlServer: named pipe \\.\pipe\CrownUPS.Control.<port>, the ONLY way to change anything;
                                  accepts only an elevated administrator (Windows identifies the caller)
                        ^ HTTP reads            ^ pipe: one JSON line each way
                 CrownUPS.exe (tray, per user, WinForms + WebView2) -> window shows the dashboard from the service.
                   A change from the page -> postMessage to the tray -> tray starts "CrownUPS.exe --control <base64> --reply <pipe>"
                   with Verb=runas (UAC prompt) -> that elevated copy sends it over the control pipe and returns the answer
                   over a private reply pipe. If the tray itself is elevated it sends directly.
```

### Security model (settled 2026-12-10, owner's choice: every change needs approval)

- Every change (settings, `beeper.toggle`, `test.quick`, `test.cancel`) needs Windows administrator approval. Standard users get a read-only dashboard.
- The service decides, not the client: `ControlServer` reads the request, then `RunAsClient` + `WindowsPrincipal.IsInRole(Administrator)`
  (false for a UAC-filtered token). Refusals → `security` event (max one a minute). Accepted changes → event with account and old → new values.
- No shared secret any more: `api.token` is deleted by the service on start. HTTP POST returns 403.
- The client checks the pipe owner is SYSTEM or Administrators before sending (anti-squatting). A dev run (`--data`) also accepts a pipe
  owned by the current user. All pipe clients use `TokenImpersonationLevel.Identification`.
- Pipe ACL: Authenticated Users read/write (connect), SYSTEM / Administrators / the service account full (only they can add instances).

- **Target .NET Framework 4.8** (ships with Windows, patched by Windows Update; installer ~2.2 MB). Built with the .NET 10 SDK.
  Language: C# `latest` on net48, so no `Math.Clamp`, no `string.Contains(char)`, no records or `init`. JSON uses `JavaScriptSerializer` (System.Web.Extensions); no NuGet JSON package.
- Only NuGet dependency: `Microsoft.Web.WebView2` (tray). x64 only.
- Data: `C:\ProgramData\CrownUPS\` holds `settings.json`, `api.port`, `battery.json`, `logs\events.log`, `logs\service.log`,
  and `history\yyyy-MM-dd.csv`. The service sets the folder ACL to SYSTEM and Administrators full control, Users read
  (the tray reads `api.port`). `api.token` (used up to 1.1.3) is deleted on start.

### Code map

| Path | What |
|---|---|
| `src/CrownUps.Core/Hid/` | P/Invoke (SetupAPI, hid.dll), HID enumeration |
| `src/CrownUps.Core/Transport/` | `UsbHidTransport` (Krauler string indexes, "UPS No Ack" retry, action commands sent **once**), `SerialTransport` (2400 8N1, DTR on / RTS off), `TransportFactory` (never probes COM ports on its own) |
| `src/CrownUps.Core/Protocol/` | `MegatecCommand` (text + USB index), `MegatecParser` (Q1/F/I), `BatteryEstimator` (NUT-style 10.4–13.0 V per 12 V block) |
| `src/CrownUps.Core/Settings/AppSettings.cs` | All settings, defaults, and clamping in `Apply()` |
| `src/CrownUps.Service/Engine.cs` | Poll loop, connect/reconnect (3 failed polls and ≥ 5 s without a reading means comm lost), power-cut timer, shutdown/cancel, overload events, auto battery test, commands (allow-list) |
| `src/CrownUps.Service/BatteryHealth.cs` | Health measurements and verdict (see below) |
| `src/CrownUps.Service/ApiServer.cs` | Read-only routes, CSP and security headers, static files with path-traversal guard; POST → 403 |
| `src/CrownUps.Service/ControlServer.cs` | `ControlServer` (pipe listener, identifies the caller) and `ControlHandler` (admin check, settings/commands, events) |
| `src/CrownUps.Core/Control/ControlChannel.cs` | Pipe name, message framing (one JSON line, max 64 KB), client `Send` with the owner check, server pipe ACL |
| `src/CrownUps.Tray/AdminApproval.cs` | UAC flow: starts the elevated `--control` copy, reply pipe, `RunHelper` |
| `src/CrownUps.Service/HistoryStore.cs` / `EventStore.cs` | 24 h in memory (every poll) + daily CSV (every 10 s). `ToJson(from, to)` serves any range up to 31 days in ≤ 720 time buckets with avg + `...Min`/`...Max` per key; finished days are cached (LRU 32). Event log: Event ids are saved as a 7th column of `events.log` so they keep growing across restarts (the tray detects new events by id); the log rotates to `events.log.1` at 1 MB |
| `src/CrownUps.Service/ServiceSetup.cs` | `--install` / `--uninstall` through `sc.exe` (used by the installer) |
| `src/CrownUps.Tray/` | `TrayContext` (icon, menu, 2 s polling, toasts via `NotifyIcon.ShowBalloonTip`), `DashboardForm` (WebView2, dark title bar via DWM, hide-to-tray, `control` web messages from its own origin go to `AdminApproval`, external links open in the browser), `IconFactory`, `StartupRegistration` (HKCU Run; `CrownUPS.exe --set-startup on` or `off` sets it and exits) |
| `www/index.html` | Whole dashboard (single file, vanilla JS/SVG, no external resources). Pages: Dashboard, History, Battery, Events, Settings, UPS Details. Deep links `#history` etc. |
| `installer/CrownUPS.iss` | Inno Setup: service install, Start menu folder plus Uninstall, start-at-sign-in task (runs `CrownUPS.exe --set-startup on` as the signed-in user, not the elevated account; the uninstaller removes the entry of the account running it), WebView2 check, asks before deleting ProgramData on uninstall |
| `build.ps1` | `dotnet publish` both apps to `build\app`, trims, adds licenses, runs ISCC to `dist\` |
| `tools/make-icon.ps1` | Generates `assets/app.ico` and `assets/logo.png` |
| `.github/workflows/` | `build.yml` (job `build`: unit tests, build, checksums, read-only token; job `release`, tags only: provenance attestation and release, the only job with write access), `codeql.yml`, `scorecard.yml`. All actions **pinned to commit SHAs**; Inno Setup pinned to a Chocolatey version (update by hand) |
| `tests/CrownUps.Tests/` | xUnit tests: parser, charge estimate, settings, event store, the shutdown engine against a fake UPS / `shutdown.exe` / clock, battery health method 4, the control handler (admin check) and the real control pipe (the test process is refused unless elevated; CI runners are elevated, so CI covers the accepted path) |
| `docs/PROTOCOL.md`, `docs/COMPATIBILITY.md` | Protocol notes / tested UPS list (community PRs welcome) |

### API (http://localhost:47815)

GET `/api/status` (everything: reading, rating, info, shutdown state, settings, battery summary, lastEventId) · `/api/history?minutes=` (up to 31 days) or `/api/history?from=&to=` (unix ms, for zoom) ·
`/api/events?after=&max=` · `/api/settings` · `/api/battery` · `/api/serial-ports` · `/api/usb-devices` · `/api/history.csv?date=`.
No changes over HTTP (POST → 403). Changes go over the control pipe: `{"op":"settings","values":{...partial AppSettings...}}` or
`{"op":"command","command":"beeper.toggle"}` (also `test.quick`, `test.cancel`). Reply: `{"ok":true,...}` or `{"ok":false,"error":"...","denied":true}`.
In the page, `post(path, body)` maps onto this via `control()` → `postMessage({type:'control'})` → `controlResult`.

### Shutdown logic (Engine.Evaluate)

On battery (bit7) for `ShutdownAfterSeconds`, or estimated charge ≤ `ShutdownAtBatteryPercent`, or low battery (bit6) → `shutdown.exe /s /f /t <warning>`.
Power back before then → `shutdown /a`. Hibernate option uses its own countdown, then `shutdown /h`. If the USB link drops while on battery,
the timer keeps running.
- **Exit codes are checked.** `/s` failing → `shutdown_failed` event (once) and a retry every 30 s while on battery. 1190 (a shutdown is
  already scheduled) → `/a` and issue ours. `/h` failing (hibernation off) → shut down at once (`/t 0`) for the rest of that power cut.
- **Still on after the shutdown (unreleased, after 1.2.6):** an accepted shutdown or hibernate that leaves Windows running on battery for
  `ShutdownOverdueSeconds` (60 s) past its off time → `shutdown_failed` event (once) and it is issued again (hibernate falls back to
  shutdown), repeating while the power is out. So `shutdown /a` only postpones it; turning automatic shutdown off in Settings stops it.
- **Two clocks (unreleased, after 1.2.6):** every timer and time field in `Engine` uses `_steadyNow` (`SteadyClock`, `GetTickCount64`: never jumps, keeps
  counting during sleep). `_utcNow` is only for dates that are shown, saved or compared with saved ones; `GetStatus` converts the timers.
  Don't mix them. `BatteryHealth` still uses the Windows clock. In tests, `EngineHarness.ChangeWindowsClock` moves only the Windows clock.
- **Wake-up:** a poll gap > max(30 s, 5 polls) means Windows slept or hibernated. A finished hibernate is no longer "issued", and if the
  power is still out the countdown restarts from the wake-up (`_countdownFrom`; `_onBatterySince` keeps the real outage start).
- **Battery tests:** OB + CAL is **not** a power cut, whoever started the test (dashboard, auto test, or the UPS's own button), for up to
  60 s after CAL first appears, and never while a power cut is already running. A test the app didn't start is logged and counted for battery health.
  `test.quick` is refused during a power cut.
- **End of a test:** the UPS clears CAL a moment before OB (real: `OB` with 242 V in at 03:36:30 on 2026-12-10). For 20 s after CAL was
  last seen, OB while the input still reads ≥ 90% of the pre-test mains voltage is not a power cut. A blackout (~0 V) or brownout (far
  below normal) is still caught at once.
- All of this is covered by `tests/CrownUps.Tests/ServiceTests.cs` (engine with a fake UPS, fake `shutdown.exe` and a test clock).

### Battery health (BatteryHealth.cs, Method = 4, settled 2026-12-10)

- Rest (float) voltage = **median of the last 10 min on mains** (it wanders 27.0–27.5 V; not recorded right after a test).
- Between 2 s and 12 s (test) or 16 s (outage) the loaded voltage is the **median of the 3 lowest** readings, and the load is the median
  load **of those same 3 readings**: the UPS updates its status bits before its load/voltage, so early test readings still show mains values
  (Method 3 used all readings' loads and recorded 19% instead of ~40%). Polling stays at `PollSeconds` (see Traps: no fast polling).
- **Comparable** only if the battery had ≥ 12 h on mains since its last use (`LastBatteryUseEnd`; unknown counts as rested). Real data:
  two tests an hour apart on the new battery gave 1.9 V and 2.5 V drops. Since 1.2.3 it also needs ≥ 10 min of unbroken charging-voltage
  readings before the load (`RestDataMinutes`; a gap > 60 s or battery use restarts the count; `RestDataReady`). 1.2.2 ran the auto test
  1 s after the PC started and got a single-reading float of 27.6 V (10-min median ~27.3 V), inflating the baseline drop.
  Non-comparable ones are shown as "Not compared" (tooltip = `NotComparedReason`), but a collapse always counts.
- Index = (rest − loaded) × loaded ÷ load%. Health % = median of the first 3 comparable measurements ÷ median of the latest 3, per source (test / outage).
- The UPS always reports 29 °C, so no temperature correction is possible.
- Verdict:
  - **Replace now:** latest measurement collapsed (< 10.5 V per block, or a fault / low-battery flag).
  - **Replace soon:** health < 60, or age ≥ expected life.
  - **Fair:** health < 80, or within 6 months of expected life.
  - **Good:** otherwise. **Not measured yet:** no comparable measurements.
- Measurements before `BatteryInstalledDate`, or with `Method != 4`, are ignored (kept in `battery.json`). Method 1 (an OCV reference) was
  discarded because float surface charge made the drop look like almost nothing; Method 2 (single lowest reading, single float reading,
  no rest rule) was too noisy; Method 3 (1.2.0) took the load from all readings. When no comparable current-method measurement exists,
  `EnsureTestSchedule` (and `Finish` after each measurement) sets `NextAutoTestDue` (about an hour away); a one-time note is logged when the method changed. `LastTestTime` is always the real last test (1.2.1 and earlier
  back-dated it to schedule tests, which showed a wrong "Last Battery Test" date).
- `RepairOldData` (once, flag `Repaired122`): restores the real `LastTestTime` from test measurements, and removes power cuts that
  1.2.0 recorded at the end of a test (power_cut ≤ 30 s after a "test started" event and restored ≤ 30 s later) from `OutageCount`,
  `OnBatterySeconds` and `LastOutageEnd`, with a "Battery statistics corrected" event. Second repair (flag `Repaired123`): method-4
  measurements saved ≤ 10.5 min after a "service started" event (and with unknown `RestDataMinutes`) become not comparable, with a
  "Battery baseline set aside" event; this hit the owner's 2026-12-12 14:43 baseline (27.6 → 24.8 V at 42%). Third repair (flag
  `Repaired125`): if the last power event is a `power_cut` after `LastOutageEnd` and a "service started" event follows it, the power
  was back by then → `LastOutageEnd`/`LastBatteryUseEnd` = that start, plus a "Power restored while Windows was off" event; with no
  later start, `OutageSince` is set and the first reading settles it.
- Power cuts across a shutdown (1.2.5): `BatteryState.OutageSince` is saved while a cut runs (and `OnBatterySeconds` every poll), so
  when the app has shut Windows down the cut is closed off at the next start: first reading on mains → `LastOutageEnd` = now and the
  engine logs "Power restored while Windows was off"; still on battery → same cut (not counted again; the power_cut event says
  "still going on"). `SeedRestSamples` reuses the last 15 min of saved history rows (OL without CAL/FAULT, gaps ≤ 60 s) at start, so a
  service restart (update) doesn't restart the 10-minute rest-data wait.
- Owner's Method-2 readings (2026-12-07, kept for reference): 27.5 → 25.6 V and, an hour later, 27.3 → 24.8 V, both at ~40% load.
- Auto test every `BatteryAutoTestDays` (30): only on mains, estimated charge 100%, ≥ 24 h after a power cut, ≥ 12 h since the battery was
  last used and ≥ 10 min of charging readings (so the result is always comparable), within the test hours, ≥ 10 min after the last test. `AutoTestDueUtc(s, out reason)` is the
  single rule used by both the engine and the Battery page ("Next Automatic Test" shows the time, moved into the test hours, and why).
- Test hours (1.2.4): `BatteryTestFromHour` / `BatteryTestToHour` (local, end not included, default 10–20, may wrap past midnight,
  equal = any time); `AppSettings.InBatteryTestHours` / `NextBatteryTestTime` / `BatteryTestHoursText()` (a method, so it isn't saved
  in settings.json). Added because the owner's PC is mostly on in the evening (13–16 Dec: never on 10:00–20:00, so no baseline test ran).
  Owner's chosen hours: not set yet as of 2026-12-16 (suggested 18:00–23:00 in Settings → Battery).
- This USB chip has **no timed test**: NUT's krauler driver lists `T<n>` as "not implemented (don't know how to pass the parameter)".
  Only `T` (10 s) and `TL` (until low battery, never used) exist.

## Build, run and test

New PC setup (all free, per-user, no admin needed except Git):
```powershell
# .NET SDK (per-user)
Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile $env:TEMP\dotnet-install.ps1
& $env:TEMP\dotnet-install.ps1 -Channel 10.0 -InstallDir "$env:LOCALAPPDATA\Microsoft\dotnet" -NoPath
# Inno Setup 6 (download from jrsoftware.org, then install per-user)
.\innosetup-6.x.exe /VERYSILENT /CURRENTUSER /SP-
# Git for Windows + an SSH key added to GitHub (ssh-keygen -t ed25519), then:
git clone git@github.com:MuhammadAliKhan1/crown-ups-monitor.git
git config user.name MuhammadAliKhan1
git config user.email 41667480+MuhammadAliKhan1@users.noreply.github.com
```
`build.ps1` finds `dotnet` and `ISCC` in PATH or in those per-user locations.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Version 1.2.0        # build\app + dist\CrownUPS-Setup-1.2.0.exe
# Dev run alongside the installed app. ALWAYS use --dry-run (never shuts down) and a separate port + data dir:
src\CrownUps.Service\bin\Release\net48\CrownUpsService.exe --console --dry-run --data devdata --port 47816
src\CrownUps.Tray\bin\Release\net48\CrownUPS.exe --data devdata
```
- To preview dashboard changes without rebuilding: copy `www\*` into `src\CrownUps.Service\bin\Release\net48\www\`; the dev service serves it live.
- In a plain browser the page is read-only; inside the tray app every change brings up the UAC prompt (in a dev run too: the elevated copy gets `--data`, and the dev service must be started from the same account).
- Screenshots for the README: headless Edge against `http://localhost:47815/#dashboard` (or `#history`, `#battery`) with `--window-size=1600,1000 --virtual-time-budget=8000`.
- Installing a new build locally needs a **UAC prompt** (the owner must click Yes). Upgrades stop the service and tray, replace files, and restart the service.
- Unit tests (xUnit, net48): `dotnet test tests\CrownUps.Tests -c Release`. CI runs them before building. The service project
  exposes internals to the tests (`InternalsVisibleTo`); `Engine` has an internal constructor taking the transport opener, the `shutdown.exe` runner, the Windows clock and the steady clock.
- SDK pinned by `global.json` (10.0.100, roll forward to the latest feature band).

## Release process

1. Bump `<Version>` in `Directory.Build.props` (keep it in sync with the tag), and add a `## [X.Y.Z] - date` section to
   `CHANGELOG.md` in plain words for users. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) with only these headings:
   Added, Changed, Deprecated, Removed, Fixed, Security (owner's wish: like well-known repos). Collect work under `## [Unreleased]`
   while developing, then rename it to the version, add a new empty Unreleased, and update the compare links at the bottom.
   **A tag build fails without that section.**
2. Commit and push to `main`; wait for build + CodeQL to pass.
3. `git tag -a vX.Y.Z -m "Crown UPS Monitor X.Y.Z"` then `git push origin vX.Y.Z`.
4. CI publishes the release: installer, `SHA256SUMS.txt`, provenance attestation, and notes = "What's new in X.Y.Z" (that version's
   `CHANGELOG.md` section) followed by `.github/release-notes.md` (install / upgrade / uninstall / verify; `{{VERSION}}` is replaced).
   Releases before 1.2.2 were published without the changelog section (editing them needs a GitHub token or the web page).
Released so far: v1.1.2, v1.1.3, v1.2.0, v1.2.1, v1.2.2, v1.2.3, v1.2.4, v1.2.5, v1.2.6.

## Traps already hit (Windows PowerShell 5.1)

- **Don't poll the MEC0003 chip faster than every 2 s.** 1.2.0 polled every 0.5 s during battery tests; the chip then stopped answering
  for ~5 s (`ERROR_DEVICE_NOT_CONNECTED`, 1167) in 3 of 4 tests. 1.1.3 at 2 s never dropped. Two programs polling it at once also caused a drop.

- `Start-Process -ArgumentList @(...)` does **not** quote elements containing spaces (this folder used to be `...\Crown UPS`). Pass one string with embedded quotes.
- `Set-Content -Encoding utf8` writes a **BOM**. For git commit messages use `[IO.File]::WriteAllText(path, text, (New-Object Text.UTF8Encoding $false))` then `git commit -F path`.
  (The first commit `42212f1` has a BOM in its subject; left as is to avoid a force-push.)
- Here-strings piped to native exes don't reach stdin the way bash does; use a file.
- Windows' built-in `ssh-keyscan` is too old for GitHub's key exchange. Use Git's `C:\Program Files\Git\usr\bin\ssh-keyscan.exe`, and verify against `https://api.github.com/meta` `ssh_key_fingerprints`.
- Anonymous GitHub API: 60 requests per hour. Use public web pages (`/releases/expanded_assets/<tag>`) when rate-limited.
- `NotifyIcon.Text` max 63 chars on .NET Framework (throws otherwise). Truncated in `TrayContext.SetText`.
- The `HttpListener` prefix `http://localhost:<port>/` works without admin and gives DNS-rebinding protection for free.
- Named pipes: `RunAsClient` (caller identity) only works **after** the server has read data from the pipe. The server must
  `WaitForPipeDrain()` before closing, or the client gets a broken pipe instead of the reply.
- A second server instance of a pipe needs "create instance" rights in the pipe's ACL: the dev service (not SYSTEM) adds its own account.
- No Python on this PC; Git Bash `sed` treats `\)` as a group in basic regex, so prefer the Edit tool for text with brackets.

## Backlog / ideas (not started)

- More unit tests: `BatteryHealth` measurements and verdicts, `HistoryStore`, `ApiServer` (path guard, POST refused), `AdminApproval` reply pipe.
- Runtime-remaining estimate from the voltage slope during an outage (the UPS doesn't report runtime).
- Optional "turn UPS output off after Windows shuts down" (`S<n>R<m>`): only sensible over RS-232; the USB chip's delay is unknown. Owner was told it's risky; don't add without discussion. Raised again 2026-12-16 after the UPS ran flat with Windows off; the owner did not ask for it.
- Test on Windows 10, on other Crown/Megatec models, and the uninstaller; ARM64 build.
- winget manifest; localization; Dependabot PR review cadence.
- Scorecard improvements: branch protection on `main`, required reviews (owner works solo).
- GitHub settings the owner may still need to enable: Private vulnerability reporting, Dependabot alerts, repo description and topics.
