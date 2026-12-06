using System;
using System.Globalization;

namespace CrownUps.Core.Protocol
{
    public static class MegatecParser
    {
        private static readonly char[] Space = { ' ' };

        private static double? Num(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null;
        }

        /// <summary>
        /// Parses a Q1 reply: "(MMM.M NNN.N PPP.P QQQ RR.R S.SS TT.T b7b6b5b4b3b2b1b0".
        /// Example from a CMUS-1200-M: "(242.0 000.0 244.0 018 50.1 27.1 29.0 00001000".
        /// </summary>
        public static UpsReading ParseStatus(string reply, double nominalBatteryVoltage, long timeMs)
        {
            if (string.IsNullOrEmpty(reply) || reply[0] != '(') throw new FormatException("Status reply does not start with '(': " + reply);
            string[] t = reply.Substring(1).Trim().Split(Space, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length < 8) throw new FormatException("Status reply has " + t.Length + " fields, expected 8: " + reply);
            string bits = t[7];
            if (bits.Length < 8) throw new FormatException("Status bits malformed: " + reply);

            var r = new UpsReading
            {
                TimeMs = timeMs,
                Raw = reply,
                InputVoltage = Num(t[0]),
                InputFaultVoltage = Num(t[1]),
                OutputVoltage = Num(t[2]),
                LoadPercent = Num(t[3]),
                Frequency = Num(t[4]),
                BatteryVoltage = Num(t[5]),
                Temperature = Num(t[6]),
                StatusBits = bits.Substring(0, 8),
                UtilityFail = bits[0] == '1',
                BatteryLow = bits[1] == '1',
                AvrActive = bits[2] == '1',
                UpsFailed = bits[3] == '1',
                StandbyType = bits[4] == '1',
                TestInProgress = bits[5] == '1',
                ShutdownActive = bits[6] == '1',
                BeeperOn = bits[7] == '1'
            };
            BatteryEstimator.Apply(r, nominalBatteryVoltage);
            return r;
        }

        /// <summary>Parses an F reply: "#MMM.M QQQ SS.SS RR.R". Blank fields become null.</summary>
        public static UpsRating ParseRating(string reply)
        {
            if (string.IsNullOrEmpty(reply) || reply[0] != '#') throw new FormatException("Rating reply does not start with '#': " + reply);
            string[] t = reply.Substring(1).Trim().Split(Space, StringSplitOptions.RemoveEmptyEntries);
            var r = new UpsRating { Raw = reply };
            if (t.Length > 0) r.Voltage = Num(t[0]);
            if (t.Length > 1) r.Current = Num(t[1]);
            if (t.Length > 2) r.BatteryVoltage = Num(t[2]);
            if (t.Length > 3) r.Frequency = Num(t[3]);
            return r;
        }

        /// <summary>Parses an I reply: "#" + manufacturer (15 chars) + " " + model (10) + " " + firmware (10).</summary>
        public static UpsInfo ParseInfo(string reply)
        {
            if (string.IsNullOrEmpty(reply) || reply[0] != '#') throw new FormatException("Info reply does not start with '#': " + reply);
            string body = reply.Substring(1);
            return new UpsInfo
            {
                Raw = reply,
                Manufacturer = Slice(body, 0, 15),
                Model = Slice(body, 16, 10),
                Firmware = Slice(body, 27, 10)
            };
        }

        private static string Slice(string s, int start, int length)
        {
            if (start >= s.Length) return "";
            return s.Substring(start, Math.Min(length, s.Length - start)).Trim();
        }
    }

    /// <summary>
    /// Battery charge is not reported by Megatec UPSes, so it is estimated from battery voltage,
    /// using the same thresholds as Network UPS Tools: 10.4 V (empty) to 13.0 V (full) per 12 V block.
    /// </summary>
    public static class BatteryEstimator
    {
        public static void Apply(UpsReading r, double nominal)
        {
            if (r.BatteryVoltage == null) return;
            double v = r.BatteryVoltage.Value;
            if (nominal <= 0) nominal = GuessNominal(v);
            // Some units report volts per cell (about 2.2 V); scale to the whole battery.
            if (v > 0 && v < 3) v *= nominal / 2.0;
            r.BatteryVoltageTotal = Math.Round(v, 2);
            r.NominalBatteryVoltage = nominal;
            double blocks = nominal / 12.0;
            r.BatteryVoltageLow = Math.Round(10.4 * blocks, 2);
            r.BatteryVoltageHigh = Math.Round(13.0 * blocks, 2);
            double pct = (v - r.BatteryVoltageLow) / (r.BatteryVoltageHigh - r.BatteryVoltageLow) * 100.0;
            r.BatteryCharge = Math.Round(Math.Max(0, Math.Min(100, pct)), 0);
        }

        public static double GuessNominal(double volts)
        {
            if (volts < 3) return 12;
            if (volts <= 16) return 12;
            if (volts <= 32) return 24;
            if (volts <= 45) return 36;
            if (volts <= 60) return 48;
            return 72;
        }
    }
}
