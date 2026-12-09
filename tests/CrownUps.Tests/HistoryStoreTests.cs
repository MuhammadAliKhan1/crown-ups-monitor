using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CrownUps.Core.Protocol;
using CrownUps.Core.Util;
using CrownUps.Service;
using Xunit;

namespace CrownUps.Tests
{
    public class HistoryStoreTests
    {
        private static long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private static UpsReading Reading(long t, double hz) =>
            MegatecParser.ParseStatus(string.Format(CultureInfo.InvariantCulture, "(242.0 000.0 244.0 018 {0:0.0} 27.3 29.0 00001000", hz), 24, t);

        private static IDictionary<string, object> Parse(string json) => (IDictionary<string, object>)Json.Deserialize(json);
        private static double[] Numbers(IDictionary<string, object> j, string key) =>
            ((object[])j[key]).Select(v => v == null ? double.NaN : Convert.ToDouble(v, CultureInfo.InvariantCulture)).ToArray();

        [Fact]
        public void ZoomedRangeReturnsEveryReadingInIt()
        {
            using (var d = new TempDir())
            {
                var store = new HistoryStore(d.Path);
                long now = NowMs;
                for (long t = now - 10 * 60000; t <= now; t += 2000) store.Add(Reading(t, 50.0));
                var j = Parse(store.ToJson(now - 5 * 60000, now, 2));
                var times = Numbers(j, "time");
                Assert.Equal(2.0, Convert.ToDouble(j["bucketSeconds"], CultureInfo.InvariantCulture));
                Assert.InRange(times.Length, 149, 151);                 // 5 minutes at one reading every 2 s
                Assert.All(times, t => Assert.InRange(t, now - 5 * 60000, now));
            }
        }

        [Fact]
        public void LongRangesKeepShortDipsInTheMinimum()
        {
            using (var d = new TempDir())
            {
                var store = new HistoryStore(d.Path);
                long now = NowMs;
                for (long t = now - 6 * 3600000L; t <= now; t += 2000)
                    store.Add(Reading(t, t == now - 3 * 3600000L ? 49.0 : 50.0));   // one 2-second dip
                var j = Parse(store.ToJson(360, 2));
                Assert.True(Numbers(j, "time").Length <= 720);
                Assert.True(Convert.ToDouble(j["bucketSeconds"], CultureInfo.InvariantCulture) >= 30);
                Assert.Equal(49.0, Numbers(j, "frequencyMin").Min());   // the dip survives
                Assert.True(Numbers(j, "frequency").Min() > 49.9);      // the average alone would hide it
                Assert.Equal(50.0, Numbers(j, "frequencyMax").Max());
            }
        }

        [Fact]
        public void OlderDaysComeFromTheDailyFiles()
        {
            using (var d = new TempDir())
            {
                DateTime day = DateTime.Now.Date.AddDays(-5);
                long start = new DateTimeOffset(day.AddHours(12)).ToUnixTimeMilliseconds();
                var lines = new List<string> { HistoryStore.CsvHeader };
                for (int i = 0; i < 360; i++)
                    lines.Add(string.Format(CultureInfo.InvariantCulture, "{0},{1:yyyy-MM-dd HH:mm:ss},OL,241,0,243,{2},18,27.3,100,29",
                        start + i * 10000L, day.AddHours(12).AddSeconds(i * 10), i == 100 ? "49.2" : "50.0"));
                File.WriteAllLines(Path.Combine(d.Path, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv"), lines);

                var store = new HistoryStore(d.Path);
                var j = Parse(store.ToJson(start - 3600000L, start + 2 * 3600000L, 2));
                var times = Numbers(j, "time");
                Assert.NotEmpty(times);
                Assert.All(times, t => Assert.InRange(t, start, start + 3600000L));
                Assert.Equal(49.2, Numbers(j, "frequencyMin").Min());
                // A second request is served from the cached day.
                Assert.Equal(times.Length, Numbers(Parse(store.ToJson(start - 3600000L, start + 2 * 3600000L, 2)), "time").Length);
            }
        }

        [Fact]
        public void RangesAreLimitedTo31Days()
        {
            using (var d = new TempDir())
            {
                var store = new HistoryStore(d.Path);
                long now = NowMs;
                var j = Parse(store.ToJson(now - 400L * 86400000, now, 2));
                Assert.True(Convert.ToInt64(j["from"], CultureInfo.InvariantCulture) >= now - HistoryStore.MaxRangeDays * 86400000L - 1000);
            }
        }
    }
}
