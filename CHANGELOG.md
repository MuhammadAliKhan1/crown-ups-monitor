# Changelog

All notable changes to Crown UPS Monitor are listed here, newest first.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/). Each release page on GitHub shows its section from this file.

## [Unreleased]

### Fixed
- Changing the Windows clock during a power cut (by hand, or when Windows corrects the time) no longer delays the automatic
  shutdown. Setting the clock back 20 minutes used to delay it by 20 minutes.
- After the clock was set back while the UPS was disconnected, the app could take that long to reconnect and miss a power
  cut. It now keeps trying every few seconds.
- If Windows accepts the shutdown but is still on a minute after it should have turned off (for example because the shutdown
  was cancelled or blocked), the app now says so and tries again while the power is out. It used to ask only once. If Windows
  accepts hibernation but stays on, the app shuts it down instead.

## [1.2.6] - 2026-12-17

The dashboard was checked against WCAG 2.2 level AA, the accessibility standard also published as ISO/IEC 40500 and used by
EN 301 549, and these problems were fixed.

### Added
- **Zoom In** button on the History page, next to Zoom Out. It zooms around the point you last clicked on a chart, so
  zooming no longer needs a mouse drag.
- Keyboard use: a "Skip to content" link, arrow keys (and Home / End) move between the page tabs, and a clear blue outline
  shows where the keyboard focus is.
- Screen readers announce a change of power status (power cut, power back, UPS disconnected) once. Every switch and box
  is read with its name and description, and each History chart has a text summary (latest, lowest and highest value).
- **Unsaved changes** appears next to Save Settings after you change something.

### Changed
- Grey text and the edges of boxes and switches are brighter, so they meet the contrast WCAG asks for. The red buttons
  turn darker on hover so their white text stays readable.
- The **?** help icons are buttons: click or press Enter to show the extra help under the title. They used to work only
  when hovering with a mouse.
- On the Battery page, the reason a measurement is **Not compared** is a numbered note under the table instead of a
  hover-only tooltip.
- **Battery Installed On** uses a date picker, and number boxes accept any whole number in range. For example, 12 s was
  refused before, because only steps of 5 were allowed.
- In a narrow window or at high zoom the page tabs move to their own row and nothing is cut off. Windows contrast themes
  keep the switches, logo, save bar and chart labels visible. Animations stop when Windows is set to reduce motion.

### Fixed
- Dragging across a History chart to zoom in no longer highlights the chart's labels in blue. Clicking a chart also clears
  any text that is still highlighted.
- The top bar with the page tabs scrolled away on long pages (such as Settings). It now stays at the top.
- Settings showed "Enabled" next to every switch, even when it was off. It now says Enabled or Disabled.
- An emptied number box was saved as 0. For example, it turned the shutdown timer off. Empty boxes are now refused
  before saving, and so is a battery date in the future.
- Keyboard focus was lost when a time range, filter or the Battery Health tile was used, because those parts were
  redrawn. It now stays on the same button. Buttons that open another page move focus to that page's heading.
- The Battery Health tile on the Dashboard could only be clicked with a mouse. It is now a real button.
- The UPS name in the top bar was meant to hide in narrower windows but never did.
- Esc hides the chart tooltip.

## [1.2.5] - 2026-12-16

### Added
- **"Power restored while Windows was off"** in Events: when the app has shut Windows down during a power cut and the power is
  back by the time the PC starts again, the power cut is now closed off. A power cut that is still going on after a restart
  counts as the same one, not a new one.

### Fixed
- After a power cut that ended while Windows was off, the automatic battery test no longer runs before the battery has had
  24 hours to recharge. The last such power cut is closed off once, on first start (noted in Events).
- **Time on battery** lost the seconds after the first few when Windows shut down during a power cut. It is now saved
  throughout. (Time the UPS runs on after Windows is off can't be measured.)
- After the service restarts, for example when you install an update, a battery test or power cut within the next
  10 minutes is no longer marked **Not compared**: the charging-voltage readings saved just before the restart are used.

## [1.2.4] - 2026-12-16

### Added
- **Automatic Test Hours** in Settings → Battery: choose when the automatic battery test may run, for example 18:00 to 23:00
  if your PC is mostly on in the evening. The hours can run past midnight (20:00 to 02:00), and the same start and end time
  means any time. The default stays 10:00 to 20:00.

### Changed
- **Next Automatic Test** on the Battery page uses the chosen hours and shows them.

## [1.2.3] - 2026-12-13

### Changed
- The automatic battery test waits until the app has read the battery's charging voltage for 10 minutes, so it no longer runs
  right after the PC starts.
- A battery test or power cut within 10 minutes of the PC starting is shown on the Battery page but marked **Not compared**.
  Point at **Not compared** to see why.
- If there is no comparable measurement yet, the next automatic test is scheduled soon instead of 30 days later.

### Fixed
- The first battery health baseline could be measured one second after the PC started, from a single charging-voltage
  reading. Its voltage drop came out too large, which would later make the battery look healthier than it is. A baseline taken
  this way is set aside once, on first start (noted in Events), and the next automatic test takes a new one.

## [1.2.2] - 2026-12-11

### Changed
- **Next Automatic Test** on the Battery page now says when the test can run and why, for example "From Dec 11, 10:00 AM" with
  "24 hours after the last power cut, so the battery is fully recharged" below it.

### Fixed
- **Last Battery Test** showed a date about a month too early. It now shows when the last test really ran.
- Power cuts that version 1.2.0 recorded by mistake at the end of a battery test are removed from **Power Cuts** and
  **time on battery** (once, on first start, and noted in Events). Real power cuts are not touched.

## [1.2.1] - 2026-12-10

### Changed
- The automatic battery test waits until the battery has had 12 hours on mains, so its result always counts towards the health score.
- Battery health takes the load from the same readings as the lowest battery voltage. Measurements from 1.2.0 are kept but no
  longer used; the next test takes a new baseline.

### Fixed
- "Lost connection to the UPS" during battery tests.
- The end of a battery test was sometimes logged as a short power cut.
- Battery health could record the wrong load (for example 19% instead of 40%), which made the health score wrong.

### Removed
- Faster reading of the UPS during battery tests (added in 1.2.0). The UPS's USB chip can't keep up with it.

## [1.2.0] - 2026-12-10

### Added
- History charts: drag across a chart to zoom in, with **Zoom Out**, **Reset Zoom** and double-click to go back.
- History charts: **7 Days** and **30 Days** views.
- History charts: a faint band with the lowest and highest reading, so short dips (for example in mains frequency) stay visible.
- Frequency chart: a "50 Hz normal" line; it is labelled as the mains (input) frequency and shows a gap during power cuts.
- Events list every change with the Windows account that made it and the old and new values, and list refused attempts.
- Shield icons on every control that needs administrator approval.
- Automated tests, run on every build.

### Changed
- Battery health: the charging voltage is averaged over 10 minutes, the result uses the three lowest readings, and only tests
  taken after 12 hours on mains are compared. Earlier measurements are kept but no longer used.
- A battery test started with the button on the UPS is recognised as a test, not a power cut.
- "Start when I sign in" from the installer is set for the signed-in user, not for the administrator account that approved the install.
- The event log is trimmed at 1 MB.

### Fixed
- If Windows can't hibernate (for example hibernation is turned off), the PC now shuts down instead of staying on.
- If the shutdown command fails, the app warns you and tries again every 30 seconds while the power is out.
- If the PC is switched on again during the same power cut, it is shut down again after the set time.
- A battery test could be started during a power cut.
- Tray notifications could be missed after the service restarted.
- A setting could take effect even when it could not be saved.

### Removed
- The shared password file (`api.token`) that let any program on the PC change settings. It is deleted on update.
- Changing settings through the local web address (`http://localhost:47815`). It is now read-only.

### Security
- **Every change needs Windows administrator approval** (settings, Mute / Unmute Alarm, battery tests). Click **Yes** in the Windows
  prompt. Other users and programs can no longer change settings or turn the protection off.

## [1.1.3] - 2026-12-07

### Added
- Security scanning (CodeQL, OpenSSF Scorecard), checksums and a build provenance attestation on every release.
- Install and uninstall instructions on every release page.
- A list of tested UPS models, and a new README.

### Changed
- Clearer **Mute / Unmute Alarm** wording: the UPS doesn't report whether its alarm is muted, so the app explains how to check.

## [1.1.2] - 2026-12-07

### Added
- First public release: a Windows service that shuts Windows down during a power cut, a tray app with a live dashboard, battery
  health, history, events, and an installer.

[Unreleased]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.2.6...HEAD
[1.2.6]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.2.5...v1.2.6
[1.2.5]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.2.4...v1.2.5
[1.2.4]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.2.3...v1.2.4
[1.2.3]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.2.2...v1.2.3
[1.2.2]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.2.1...v1.2.2
[1.2.1]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.2.0...v1.2.1
[1.2.0]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.1.3...v1.2.0
[1.1.3]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/compare/v1.1.2...v1.1.3
[1.1.2]: https://github.com/MuhammadAliKhan1/crown-ups-monitor/releases/tag/v1.1.2
