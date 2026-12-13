# UPS protocol notes

## Identifying the UPS

On Windows the Crown Micro CMUS-1200-M appears as two devices, with no driver needed:

| Device | Hardware ID |
|---|---|
| USB Input Device | `USB\VID_0001&PID_0000` |
| HID-compliant device | `HID\VID_0001&PID_0000`, HID usage page `0x86` |

The USB product string is **`MEC0003`**, a Megatec USB interface chip. Windows' built-in "HID UPS Battery" driver only
matches usage page `0x84` (HID Power Device), so Windows never shows this UPS as a battery and Power Options can't use it.

## Megatec over USB ("Krauler" string descriptors)

The chip does not use HID reports. Each Megatec command is a **USB string-descriptor request with a fixed index**, and
the reply is the descriptor text. On Windows this is `HidD_GetIndexedString(handle, index, ...)` on the HID interface,
which works with the in-box HID driver and needs no special access rights.

| Command | Megatec text | String index | Reply starts with |
|---|---|---|---|
| Status | `Q1` | `0x03` | `(` |
| Rating | `F` | `0x0D` | `#` |
| Info | `I` | `0x0C` | `#` |
| 10-second battery test | `T` | `0x04` | no data |
| Test until battery low | `TL` | `0x05` | no data (not used by this app) |
| Toggle beeper | `Q` | `0x07` | no data |
| Cancel shutdown / cancel test | `C` / `CT` | `0x0B` | no data |

The chip may put a different byte first; the app replaces it with the expected prefix. A reply of `UPS No Ack` is retried.
Action commands are sent exactly once (a retry could toggle twice). These indexes are documented in the Network UPS Tools
`nutdrv_qx` driver ("krauler" subdriver).

## Q1 status reply

```
(MMM.M NNN.N PPP.P QQQ RR.R S.SS TT.T b7b6b5b4b3b2b1b0
(242.0 000.0 244.0 018 50.1 27.1 29.0 00001000        ← CMUS-1200-M on mains
```

| Field | Meaning |
|---|---|
| MMM.M | Input voltage (V) |
| NNN.N | Input voltage at last fault (V) |
| PPP.P | Output voltage (V) |
| QQQ | Load (% of rated) |
| RR.R | Input frequency (Hz) |
| S.SS | Battery voltage: whole battery (27.1 V) or per cell (≈2.2 V) depending on model |
| TT.T | Temperature (°C) |
| b7 | Utility (mains) fail, so running on battery |
| b6 | Battery low |
| b5 | AVR boost/buck or bypass active |
| b4 | UPS failed |
| b3 | 1 = line-interactive / offline type, 0 = online |
| b2 | Battery test in progress |
| b1 | UPS shutdown active |
| b0 | Beeper active. On many units this shows only while the alarm sounds, so a toggle is not visible on mains power. |

## F and I replies

```
#   .   .  24.00   .        F: rated voltage, current, battery voltage, frequency (this unit only fills in 24.00 V)
#                           V3.8        I: manufacturer (15 chars), model (10), firmware (10)
```

## Battery charge estimate

Megatec UPSes don't report charge. The app estimates it the same way NUT does: linear between **10.4 V (empty)** and
**13.0 V (full)** per 12 V block, which is 20.8–26.0 V for this 24 V unit. While charging on mains, the voltage reads above "full",
so 100% is shown. Under load the voltage sags, so the percentage drops quickly and recovers at rest. Treat it as a rough guide.
The shutdown timer is the dependable trigger.

## Battery health

The protocol has no health or "replace battery" field, so the app measures it itself (method 4):

1. While on mains it keeps the battery's charging (float) voltage over the last 10 minutes and uses the **median**. On this unit the
   reading wanders between 27.0 and 27.5 V, so a single reading isn't reliable.
2. During a 10-second test (`T`) or the first 16 seconds of a power cut it takes the **median of the three lowest** battery voltages, and
   the load **of those same readings**. The UPS updates its status flags a few seconds before its voltage and load, so the first readings of
   a test still show mains values; the lowest readings are the settled ones, and using three means one odd reading can't decide the result.
   The app doesn't read faster during a test: the MEC0003 chip stops answering when polled every half second.
3. Index = voltage drop × voltage ÷ load %. This is proportional to the drop per amp of current, so it grows with internal resistance.
   The rated watts cancel out when two measurements are compared.
4. **Only measurements taken after at least 12 hours on mains are compared.** A battery that was used shortly before reacts differently:
   on the CMUS-1200-M two tests an hour apart on a new battery gave 1.9 V and 2.5 V drops, which would look like a 25% loss.
   Such measurements are still shown, marked "Not compared". The same applies when the app has read the charging voltage for less than
   10 minutes (for example a test right after the PC started: 1.2.2 once took a baseline from a single 27.6 V reading while the
   10-minute median was about 27.3 V). The automatic test (every 30 days, 24 hours after a power cut, 10 minutes after the app starts) always qualifies.
5. Health % = median index of the first 3 compared measurements ÷ median of the latest 3, within the same kind (test or power cut).
   80% or more is Good, 60–80% Fair, under 60% Replace soon.
6. If the voltage falls below 10.5 V per 12 V block, or the UPS flags a fault or low battery, the battery is rated Replace now,
   whenever that happens.
7. Age: an install date and an expected life (default 3 years) give a replace-by date. The last 6 months count as Fair, and past it as Replace soon.

Measurements from earlier methods are kept but not used. After an update to a new method, the next test after 12 hours on mains becomes the baseline.

**Not possible with this UPS:** correcting for temperature (internal resistance rises in the cold). The CMUS-1200-M always reports 29 °C.

Example (CMUS-1200-M, new install, 2026-12): 27.5 V float to 25.6 V lowest at 40% load, a 1.9 V drop. During the test the UPS reports
`OB CAL` (bits `10001100`), which the app does not treat as a power cut. That holds for tests started with the UPS's own button
too, for up to 60 seconds after the test bit appears (so a stuck bit can't hide a real power cut), and never during a power cut already in progress.
When the test ends, the UPS clears the test bit a moment before the on-battery bit (`OB` with 242 V still on the input). For 20 seconds
after a test, "on battery" with the input still at least 90% of normal is treated as the end of the test; a real cut (~0 V) or a
brownout (far below normal) is still caught at once.

**Test length:** over USB this chip only has the fixed 10-second test (`T`) and the deep test (`TL`, runs until the battery is low,
never used by this app). A test of a chosen length (`T<n>`) has no known USB string index; Network UPS Tools lists it as not implemented.

**How precise is it?** The UPS reports voltage in 0.1 V steps against a drop of only about 2 V, so a single measurement can still be
off by several percent. The index also assumes the drop grows in proportion to the load, which is only roughly true for lead-acid
batteries, so measurements taken at very different loads compare less well. Read the score as a trend over months rather than an exact number.

## Serial (RS-232)

2400 baud, 8 data bits, no parity, 1 stop bit. Send the command text followed by CR and read until CR.
DTR on, RTS off (Megatec cables draw power from DTR).
