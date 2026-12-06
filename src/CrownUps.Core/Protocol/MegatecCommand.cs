namespace CrownUps.Core.Protocol
{
    /// <summary>
    /// The Megatec ("Q1") protocol commands this app uses.
    /// Over USB, Megatec-chip UPSes (MEC0003 and similar, USB ID 0001:0000) answer each command
    /// as a USB string descriptor with a fixed index ("Krauler" style, as documented by Network UPS Tools).
    /// Over RS-232 the command text is sent at 2400 baud and the reply ends with a carriage return.
    /// </summary>
    public enum MegatecCommand
    {
        /// <summary>Q1: status (voltages, load, frequency, battery, temperature, status bits).</summary>
        Status,
        /// <summary>F: rating information (nominal voltage, current, battery voltage, frequency).</summary>
        Rating,
        /// <summary>I: manufacturer, model and firmware.</summary>
        Info,
        /// <summary>T: 10-second battery test.</summary>
        TestQuick,
        /// <summary>Q: toggle the beeper.</summary>
        BeeperToggle,
        /// <summary>CT: cancel a battery test.</summary>
        CancelTest
    }

    public static class MegatecCommands
    {
        public static string Text(MegatecCommand c)
        {
            switch (c)
            {
                case MegatecCommand.Status: return "Q1";
                case MegatecCommand.Rating: return "F";
                case MegatecCommand.Info: return "I";
                case MegatecCommand.TestQuick: return "T";
                case MegatecCommand.BeeperToggle: return "Q";
                case MegatecCommand.CancelTest: return "CT";
                default: return "";
            }
        }

        /// <summary>USB string-descriptor index for the command (Krauler/MEC0003 USB chips).</summary>
        public static int UsbStringIndex(MegatecCommand c)
        {
            switch (c)
            {
                case MegatecCommand.Status: return 0x03;
                case MegatecCommand.Rating: return 0x0D;
                case MegatecCommand.Info: return 0x0C;
                case MegatecCommand.TestQuick: return 0x04;
                case MegatecCommand.BeeperToggle: return 0x07;
                case MegatecCommand.CancelTest: return 0x0B;
                default: return 0;
            }
        }

        /// <summary>The first character of a valid reply ('(' for Q1, '#' for F and I), or '\0' for commands with no data reply.</summary>
        public static char ReplyPrefix(MegatecCommand c)
        {
            switch (c)
            {
                case MegatecCommand.Status: return '(';
                case MegatecCommand.Rating:
                case MegatecCommand.Info: return '#';
                default: return '\0';
            }
        }

        public static bool ExpectsReply(MegatecCommand c) => ReplyPrefix(c) != '\0';
    }
}
