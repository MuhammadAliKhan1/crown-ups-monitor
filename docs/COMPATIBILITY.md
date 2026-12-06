# Compatibility

Crown UPS Monitor talks the **Megatec (Q1) protocol** over:

- **USB**, through a Megatec USB chip that answers commands as USB string descriptors (USB ID `0001:0000`, product name `MEC0003`). It uses Windows' in-box HID driver, so no extra driver is needed.
- **RS-232 serial** at 2400 baud (Settings → UPS & Connection → RS-232 serial).

## ✅ Tested

| UPS | Connection | USB ID / chip | Firmware | Windows | Tested | Reported by |
|---|---|---|---|---|---|---|
| Crown Micro **CMUS-1200-M** (1200 VA / 720 W, line-interactive) | USB | `0001:0000` MEC0003 | V3.8 | 11 Pro (26300), x64 | Readings, real power cut → automatic shutdown, 10 s battery test, battery health | [@MuhammadAliKhan1](https://github.com/MuhammadAliKhan1) |

**Status key:** readings = live values on the dashboard; power cut = unplugged from the wall and Windows shut down automatically;
battery test = the 10-second test ran and was measured.

## 🟡 Likely to work (not yet tested with this app)

These use the same chip or protocol according to the [Network UPS Tools hardware list](https://networkupstools.org/stable-hcl.html),
but nobody has confirmed them with Crown UPS Monitor yet:

- Other **Crown Micro** line-interactive models with a USB port that appear in Device Manager as `USB\VID_0001&PID_0000`
- UPSes that NUT drives with `nutdrv_qx` using the **krauler** sub-driver over USB ID `0001:0000` (for example Digitus DN-170076)
- Any **Megatec / Q1** UPS on an RS-232 cable

## ❌ Not supported

- UPSes that Windows already shows as **"HID UPS Battery"** (APC, CyberPower, Eaton and most big brands). Use Windows Power Options or the vendor's own software.
- Voltronic / Axpert protocol (`QPIGS`) inverters, and network (SNMP) UPS cards.

## How to check your UPS

1. Connect the USB cable and open **Device Manager → View → Devices by connection** (or install the app and look at **Settings → UPS & Connection → USB IDs → "Found now"**).
2. If you see `VID_0001&PID_0000`, the app will very likely work.
3. Install the app and open **UPS Details**. If you see live values and the raw `Q1` reply, it works.

## Add your UPS to this list 🙌

Tested it on another UPS? Please share the result, even if it **didn't** work. Either way helps the next person.

- **Pull request (preferred):** add a row to the *Tested* table above. See [CONTRIBUTING.md](../CONTRIBUTING.md#adding-a-ups-to-the-compatibility-list).
- **No GitHub experience?** Open a [UPS compatibility report](https://github.com/MuhammadAliKhan1/crown-ups-monitor/issues/new?template=compatibility-report.yml) and fill in the form; a maintainer will add it.

From the app's **UPS Details** tab, please include the model, connection, USB ID, firmware, raw `Q1` / `F` / `I` replies, and what you tested.
