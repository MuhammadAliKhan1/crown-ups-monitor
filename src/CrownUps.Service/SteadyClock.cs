using System;
using System.Runtime.InteropServices;

namespace CrownUps.Service
{
    /// <summary>
    /// A clock for measuring how long something took. Unlike the Windows clock it never jumps when the time is corrected or
    /// changed by hand, so a shutdown countdown can't be stretched or cut short. It does keep counting during sleep and
    /// hibernation, which is how the engine notices that Windows was away.
    /// </summary>
    internal static class SteadyClock
    {
        // Deliberately not today's date: only the difference between two values means anything.
        private static readonly DateTime Origin = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

        /// <summary>Time since Windows started, as a DateTime so it can be compared and subtracted. Not a real date.</summary>
        public static DateTime Now => Origin.AddMilliseconds(GetTickCount64());

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();
    }
}
