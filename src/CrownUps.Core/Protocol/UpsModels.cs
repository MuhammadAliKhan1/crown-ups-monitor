using System;
using System.Collections.Generic;

namespace CrownUps.Core.Protocol
{
    /// <summary>One status reading (Megatec Q1 reply), plus values derived from it.</summary>
    public sealed class UpsReading
    {
        public long TimeMs { get; set; }
        public string Raw { get; set; }
        public double? InputVoltage { get; set; }
        public double? InputFaultVoltage { get; set; }
        public double? OutputVoltage { get; set; }
        public double? LoadPercent { get; set; }
        public double? Frequency { get; set; }
        public double? BatteryVoltage { get; set; }
        public double? Temperature { get; set; }
        public string StatusBits { get; set; }

        // Status bits b7..b0 of the Q1 reply
        public bool UtilityFail { get; set; }      // b7: mains failed, running on battery
        public bool BatteryLow { get; set; }       // b6
        public bool AvrActive { get; set; }        // b5: bypass / boost / buck active
        public bool UpsFailed { get; set; }        // b4
        public bool StandbyType { get; set; }      // b3: 1 = line-interactive / offline, 0 = online
        public bool TestInProgress { get; set; }   // b2
        public bool ShutdownActive { get; set; }   // b1
        public bool BeeperOn { get; set; }         // b0

        // Derived
        public double? BatteryCharge { get; set; }
        /// <summary>Whole-battery voltage (scaled up if the UPS reports volts per cell).</summary>
        public double? BatteryVoltageTotal { get; set; }
        public double NominalBatteryVoltage { get; set; }
        public double BatteryVoltageLow { get; set; }
        public double BatteryVoltageHigh { get; set; }

        public bool OnBattery => UtilityFail;

        /// <summary>Short NUT-style status text, e.g. "OL", "OB", "OB LB", "OL CAL".</summary>
        public string StatusText
        {
            get
            {
                var parts = new List<string> { UtilityFail ? "OB" : "OL" };
                if (BatteryLow) parts.Add("LB");
                if (AvrActive) parts.Add(UtilityFail ? "BYPASS" : "AVR");
                if (TestInProgress) parts.Add("CAL");
                if (UpsFailed) parts.Add("FAULT");
                if (ShutdownActive) parts.Add("SD");
                return string.Join(" ", parts);
            }
        }
    }

    /// <summary>Megatec F reply. Many units leave fields blank; blanks are null.</summary>
    public sealed class UpsRating
    {
        public string Raw { get; set; }
        public double? Voltage { get; set; }
        public double? Current { get; set; }
        public double? BatteryVoltage { get; set; }
        public double? Frequency { get; set; }
    }

    /// <summary>Megatec I reply.</summary>
    public sealed class UpsInfo
    {
        public string Raw { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string Firmware { get; set; }
    }
}
