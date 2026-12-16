using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using CrownUps.Core.Protocol;

namespace CrownUps.Service
{
    /// <summary>
    /// Reading history: every sample for the last 24 hours in memory, plus daily CSV files
    /// (history\yyyy-MM-dd.csv) written every 10 seconds and whenever the status changes.
    /// </summary>
    public sealed class HistoryStore
    {
        public const string CsvHeader = "unix_ms,local_time,status,input_voltage,input_fault_voltage,output_voltage,frequency,load_percent,battery_voltage,battery_charge,temperature";
        private const long DayMs = 24L * 3600 * 1000;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private sealed class Sample
        {
            public long T;
            public double[] V; // inV, outV, freq, charge, battV, load, temp
            public string Status;
        }

        private readonly string _dir;
        private readonly object _lock = new object();
        private readonly List<Sample> _samples = new List<Sample>();
        private long _lastCsvMs;
        private string _lastStatus;
        private readonly Dictionary<int, Tuple<long, string>> _jsonCache = new Dictionary<int, Tuple<long, string>>();
        /// <summary>Longest range the charts can show.</summary>
        public const int MaxRangeDays = 31;
        private readonly object _dayLock = new object();
        private readonly Dictionary<DateTime, List<Sample>> _dayCache = new Dictionary<DateTime, List<Sample>>();
        private readonly LinkedList<DateTime> _dayOrder = new LinkedList<DateTime>();

        public HistoryStore(string dir)
        {
            _dir = dir;
            Directory.CreateDirectory(dir);
            LoadRecent();
        }

        public string CsvPathFor(DateTime localDate) => Path.Combine(_dir, localDate.ToString("yyyy-MM-dd", Inv) + ".csv");

        public void Add(UpsReading r)
        {
            string status = r.StatusText;
            var s = new Sample
            {
                T = r.TimeMs,
                Status = status,
                V = new[] { N(r.InputVoltage), N(r.OutputVoltage), N(r.Frequency), N(r.BatteryCharge), N(r.BatteryVoltage), N(r.LoadPercent), N(r.Temperature) }
            };
            lock (_lock)
            {
                _samples.Add(s);
                int drop = 0;
                while (drop < _samples.Count && _samples[drop].T < r.TimeMs - DayMs) drop++;
                if (drop > 0) _samples.RemoveRange(0, drop);
                _jsonCache.Clear();

                if (status != _lastStatus || r.TimeMs - _lastCsvMs >= 10000)
                {
                    _lastCsvMs = r.TimeMs;
                    _lastStatus = status;
                    AppendCsv(r, status);
                }
            }
        }

        private void AppendCsv(UpsReading r, string status)
        {
            try
            {
                string file = CsvPathFor(DateTime.Now);
                bool isNew = !File.Exists(file);
                string line = string.Join(",",
                    r.TimeMs.ToString(Inv), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv), status,
                    F(r.InputVoltage), F(r.InputFaultVoltage), F(r.OutputVoltage), F(r.Frequency), F(r.LoadPercent),
                    F(r.BatteryVoltage), F(r.BatteryCharge), F(r.Temperature));
                File.AppendAllText(file, (isNew ? CsvHeader + Environment.NewLine : "") + line + Environment.NewLine);
            }
            catch (Exception ex)
            {
                ServiceLog.Write("History write failed: " + ex.Message);
            }
        }

        /// <summary>Deletes daily CSV files older than the retention period.</summary>
        public void Cleanup(int keepDays)
        {
            try
            {
                DateTime cutoff = DateTime.Now.Date.AddDays(-keepDays);
                foreach (string f in Directory.GetFiles(_dir, "*.csv"))
                {
                    if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", Inv, DateTimeStyles.None, out DateTime d) && d < cutoff)
                        File.Delete(f);
                }
            }
            catch (Exception ex)
            {
                ServiceLog.Write("History cleanup failed: " + ex.Message);
            }
        }

        private void LoadRecent()
        {
            long cut = NowMs() - DayMs;
            foreach (DateTime day in new[] { DateTime.Now.Date.AddDays(-1), DateTime.Now.Date })
                _samples.AddRange(ReadCsv(CsvPathFor(day)).Where(s => s.T >= cut));
            _samples.Sort((a, b) => a.T.CompareTo(b.T));
        }

        private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        /// <summary>Saved readings of the last few minutes (unix ms, status, battery volts), oldest first. Used at service start.</summary>
        public List<Tuple<long, string, double>> RecentBatteryReadings(int minutes)
        {
            long from = NowMs() - minutes * 60000L;
            lock (_lock)
                return _samples.Where(s => s.T >= from).Select(s => Tuple.Create(s.T, s.Status, double.IsNaN(s.V[4]) ? 0 : s.V[4])).ToList();
        }

        /// <summary>Reads one daily CSV file (an empty list if it is missing or unreadable).</summary>
        private static List<Sample> ReadCsv(string file)
        {
            var list = new List<Sample>();
            if (!File.Exists(file)) return list;
            try
            {
                foreach (string line in File.ReadLines(file))
                {
                    if (line.Length < 14 || !char.IsDigit(line[0])) continue;
                    string[] p = line.Split(',');
                    if (p.Length < 11 || !long.TryParse(p[0], NumberStyles.Integer, Inv, out long t)) continue;
                    list.Add(new Sample { T = t, Status = p[2], V = new[] { P(p[3]), P(p[5]), P(p[6]), P(p[9]), P(p[8]), P(p[7]), P(p[10]) } });
                }
            }
            catch (Exception ex)
            {
                ServiceLog.Write("History load failed: " + ex.Message);
            }
            list.Sort((a, b) => a.T.CompareTo(b.T));
            return list;
        }

        /// <summary>A finished day's samples, cached (finished days don't change). Today is never cached.</summary>
        private List<Sample> Day(DateTime localDate)
        {
            if (localDate >= DateTime.Now.Date) return ReadCsv(CsvPathFor(localDate));
            lock (_dayLock)
            {
                if (_dayCache.TryGetValue(localDate, out var cached))
                {
                    _dayOrder.Remove(localDate);
                    _dayOrder.AddLast(localDate);
                    return cached;
                }
            }
            var samples = ReadCsv(CsvPathFor(localDate));
            lock (_dayLock)
            {
                _dayCache[localDate] = samples;
                _dayOrder.AddLast(localDate);
                while (_dayOrder.Count > MaxRangeDays + 1)
                {
                    _dayCache.Remove(_dayOrder.First.Value);
                    _dayOrder.RemoveFirst();
                }
            }
            return samples;
        }

        /// <summary>The last <paramref name="minutes"/> (live views), cached until the next reading.</summary>
        public string ToJson(int minutes, int pollSeconds)
        {
            long latest;
            lock (_lock)
            {
                latest = _samples.Count > 0 ? _samples[_samples.Count - 1].T : 0;
                if (_jsonCache.TryGetValue(minutes, out var cached) && cached.Item1 == latest) return cached.Item2;
            }
            long now = NowMs();
            string json = ToJson(now - minutes * 60000L, now, pollSeconds);
            lock (_lock) _jsonCache[minutes] = Tuple.Create(latest, json);
            return json;
        }

        /// <summary>
        /// Readings between two times (unix ms) as column arrays, grouped into at most 720 time buckets. Each point is the
        /// bucket's average, with the bucket's lowest and highest value in "...Min" / "...Max" so short dips stay visible.
        /// The last 24 hours come from memory (every poll); older days from the daily CSV files (every 10 s). At most 31 days.
        /// </summary>
        public string ToJson(long from, long to, int pollSeconds)
        {
            long now = NowMs();
            to = Math.Min(to, now);
            from = Math.Max(from, now - MaxRangeDays * DayMs);
            if (to - from < 60000) from = to - 60000;

            var picked = new List<Sample>();
            long oldestInMemory;
            lock (_lock) oldestInMemory = _samples.Count > 0 ? _samples[0].T : now;
            if (from < oldestInMemory)
            {
                long olderTo = Math.Min(to, oldestInMemory - 1);
                DateTime firstDay = DateTimeOffset.FromUnixTimeMilliseconds(from).LocalDateTime.Date;
                DateTime lastDay = DateTimeOffset.FromUnixTimeMilliseconds(olderTo).LocalDateTime.Date;
                for (DateTime d = firstDay; d <= lastDay; d = d.AddDays(1))
                    picked.AddRange(Day(d).Where(s => s.T >= from && s.T <= olderTo));
            }
            lock (_lock)
            {
                int i = LowerBound(_samples, Math.Max(from, oldestInMemory));
                for (; i < _samples.Count && _samples[i].T <= to; i++) picked.Add(_samples[i]);
            }
            return BuildJson(picked, from, to, pollSeconds);
        }

        private static int LowerBound(List<Sample> list, long t)
        {
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (list[mid].T < t) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        private static readonly string[] Keys = { "inputVoltage", "outputVoltage", "frequency", "batteryCharge", "batteryVoltage", "loadPercent", "temperature" };

        private static string BuildJson(List<Sample> samples, long from, long to, int pollSeconds)
        {
            long bucketMs = Math.Max(Math.Max(1, pollSeconds) * 1000L, (long)Math.Ceiling((to - from) / 720.0));
            var t = new StringBuilder();
            var st = new StringBuilder();
            var avg = Enumerable.Range(0, 7).Select(_ => new StringBuilder()).ToArray();
            var min = Enumerable.Range(0, 7).Select(_ => new StringBuilder()).ToArray();
            var max = Enumerable.Range(0, 7).Select(_ => new StringBuilder()).ToArray();
            bool first = true;

            int i = 0;
            while (i < samples.Count)
            {
                long bucket = (samples[i].T - from) / bucketMs;
                var sum = new double[7];
                var cnt = new int[7];
                var lo = Enumerable.Repeat(double.MaxValue, 7).ToArray();
                var hi = Enumerable.Repeat(double.MinValue, 7).ToArray();
                string status = null;
                long lastT = samples[i].T;
                for (; i < samples.Count && (samples[i].T - from) / bucketMs == bucket; i++)
                {
                    var s = samples[i];
                    lastT = s.T;
                    for (int k = 0; k < 7; k++)
                    {
                        double v = s.V[k];
                        if (double.IsNaN(v)) continue;
                        sum[k] += v; cnt[k]++;
                        if (v < lo[k]) lo[k] = v;
                        if (v > hi[k]) hi[k] = v;
                    }
                    if (status == null || s.Status.StartsWith("OB", StringComparison.Ordinal)) status = s.Status;
                }
                string sep = first ? "" : ",";
                t.Append(sep).Append(lastT.ToString(Inv));
                for (int k = 0; k < 7; k++)
                {
                    bool has = cnt[k] > 0;
                    avg[k].Append(sep).Append(has ? Math.Round(sum[k] / cnt[k], 2).ToString(Inv) : "null");
                    min[k].Append(sep).Append(has ? Math.Round(lo[k], 2).ToString(Inv) : "null");
                    max[k].Append(sep).Append(has ? Math.Round(hi[k], 2).ToString(Inv) : "null");
                }
                st.Append(sep).Append('"').Append((status ?? "").Replace("\"", "")).Append('"');
                first = false;
            }

            var o = new StringBuilder();
            o.Append("{\"bucketSeconds\":").Append((bucketMs / 1000.0).ToString(Inv));
            o.Append(",\"pollSeconds\":").Append(pollSeconds.ToString(Inv));
            o.Append(",\"from\":").Append(from.ToString(Inv)).Append(",\"to\":").Append(to.ToString(Inv));
            o.Append(",\"time\":[").Append(t).Append(']');
            for (int k = 0; k < 7; k++)
            {
                o.Append(",\"").Append(Keys[k]).Append("\":[").Append(avg[k]).Append(']');
                o.Append(",\"").Append(Keys[k]).Append("Min\":[").Append(min[k]).Append(']');
                o.Append(",\"").Append(Keys[k]).Append("Max\":[").Append(max[k]).Append(']');
            }
            o.Append(",\"status\":[").Append(st).Append("]}");
            return o.ToString();
        }

        private static double N(double? v) => v ?? double.NaN;
        private static string F(double? v) => v.HasValue ? v.Value.ToString("0.##", Inv) : "";
        private static double P(string s) => double.TryParse(s, NumberStyles.Float, Inv, out double d) ? d : double.NaN;
    }
}
