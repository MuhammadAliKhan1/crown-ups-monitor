# Changelog

What changed in each release of Crown UPS Monitor, in plain words.
Each release page on GitHub shows its section from this file.

## [1.2.2] - 2026-12-11

### Fixed
- **Battery page: "Last Battery Test" showed the wrong date** (about a month too early). It now shows when the last test really ran.
- **Power cuts counted by mistake.** Version 1.2.0 sometimes logged the end of a battery test as a short power cut. On first start,
  1.2.2 removes those from "Power Cuts" and "time on battery" (once, and noted in the event list). Real power cuts are not touched.

### Improved
- **"Next Automatic Test" says when and why**: for example "From Dec 11, 10:00 AM", with the reason below it, such as waiting 24 hours
  after a power cut so the battery is fully recharged. It always runs on mains with a full battery, between 10:00 and 20:00.

## [1.2.1] - 2026-12-10

### Fixed
- **"Lost connection to the UPS" during battery tests.** Version 1.2.0 read the UPS every half second during a test, which its USB chip
  can't keep up with. It now reads every 2 seconds at all times, as before.
- **The end of a battery test was sometimes logged as a short power cut.** The UPS clears its "test" signal a moment before its
  "on battery" signal; that moment is now recognised. Real power cuts and voltage dips are still caught at once.
- **Battery health could record the wrong load** (for example 19% instead of 40%), which would make the health score wrong. The
  measurement now takes the load from the same readings as the lowest battery voltage. Earlier measurements are kept but no longer
  used; the next test takes a new baseline.

### Changed
- The automatic battery test waits until the battery has had 12 hours on mains, so its result always counts.

## [1.2.0] - 2026-12-10

### Security
- **Every change needs Windows administrator approval** (settings, Mute / Unmute Alarm, battery tests). Click **Yes** in the Windows
  prompt to apply a change. Other users and programs can no longer change settings or turn the protection off.
- Every change is listed in Events with the Windows account that made it and the old and new values. Refused attempts are listed too.

### Shutdown
- If Windows can't hibernate (for example hibernation is turned off), the PC now shuts down instead of staying on.
- If the shutdown command fails, the app warns you and tries again every 30 seconds while the power is out.
- If the PC is switched on again during the same power cut, it is shut down again after the set time.
- A battery test started with the button on the UPS is no longer treated as a power cut.
- A battery test can't be started during a power cut.

### Battery health
- Steadier measurement: the charging voltage is averaged over 10 minutes, the result uses the three lowest readings, and only tests
  taken after 12 hours on mains are compared. Earlier measurements are kept but no longer used.

### History charts
- Drag across a chart to zoom in; Zoom Out, Reset Zoom or a double-click to go back.
- New 7 Days and 30 Days views.
- A faint band shows the lowest and highest reading, so short dips (for example in mains frequency) stay visible.
- The frequency chart is labelled as the mains (input) frequency, with a "50 Hz normal" line and gaps during power cuts.

### Other
- Tray notifications are no longer missed after the service restarts. The event log is trimmed at 1 MB.
- "Start when I sign in" from the installer now goes to the signed-in user, not to the administrator account that approved the install.
- A setting is only applied once it has been saved.
- Automated tests and safer release builds.

## [1.1.3] - 2026-12-07

### Changed
- Clearer "Mute / Unmute Alarm" wording: the UPS doesn't report whether its alarm is muted, so the app explains how to check.
- Security scanning (CodeQL, OpenSSF Scorecard), install and uninstall instructions on every release, a compatibility list and a new README.

## [1.1.2] - 2026-12-07

First public release: Windows service that shuts Windows down during a power cut, tray app with a live dashboard, battery health,
history, events, and an installer.
