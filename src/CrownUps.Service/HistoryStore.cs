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
            long cut = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - DayMs;
            foreach (DateTime day in new[] { DateTime.Now.Date.AddDays(-1), DateTime.Now.Date })
            {
                string file = CsvPathFor(day);
                if (!File.Exists(file)) continue;
                try
                {
                    foreach (string line in File.ReadLines(file))
                    {
                        if (line.Length < 14 || !char.IsDigit(line[0])) continue;
                        string[] p = line.Split(',');
                        if (p.Length < 11 || !long.TryParse(p[0], out long t) || t < cut) continue;
                        _samples.Add(new Sample
                        {
                            T = t,
                            Status = p[2],
                            V = new[] { P(p[3]), P(p[5]), P(p[6]), P(p[9]), P(p[8]), P(p[7]), P(p[10]) }
                        });
                    }
                }
                catch (Exception ex)
                {
                    ServiceLog.Write("History load failed: " + ex.Message);
                }
            }
            _samples.Sort((a, b) => a.T.CompareTo(b.T));
        }

        /// <summary>The last <paramref name="minutes"/> as column arrays, averaged into at most 720 points.</summary>
        public string ToJson(int minutes, int pollSeconds)
        {
            lock (_lock)
            {
                long latest = _samples.Count > 0 ? _samples[_samples.Count - 1].T : 0;
                if (_jsonCache.TryGetValue(minutes, out var cached) && cached.Item1 == latest) return cached.Item2;

                long cut = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - minutes * 60000L;
                int start = _samples.Count;
                while (start > 0 && _samples[start - 1].T >= cut) start--;
                int n = _samples.Count - start;
                int bucket = Math.Max(1, (int)Math.Ceiling(n / 720.0));

                string[] keys = { "inputVoltage", "outputVoltage", "frequency", "batteryCharge", "batteryVoltage", "loadPercent", "temperature" };
                var cols = Enumerable.Range(0, 7).Select(_ => new StringBuilder()).ToArray();
                var t = new StringBuilder();
                var st = new StringBuilder();
                bool first = true;
                for (int b = start; b < _samples.Count; b += bucket)
                {
                    int end = Math.Min(b + bucket, _samples.Count);
                    var sum = new double[7];
                    var cnt = new int[7];
                    string bs = _samples[end - 1].Status;
                    for (int j = b; j < end; j++)
                    {
                        var s = _samples[j];
                        for (int k = 0; k < 7; k++) if (!double.IsNaN(s.V[k])) { sum[k] += s.V[k]; cnt[k]++; }
                        if (s.Status.StartsWith("OB", StringComparison.Ordinal)) bs = s.Status;
                    }
                    string sep = first ? "" : ",";
                    t.Append(sep).Append(_samples[end - 1].T.ToString(Inv));
                    for (int k = 0; k < 7; k++) cols[k].Append(sep).Append(cnt[k] > 0 ? Math.Round(sum[k] / cnt[k], 2).ToString(Inv) : "null");
                    st.Append(sep).Append('"').Append(bs.Replace("\"", "")).Append('"');
                    first = false;
                }

                var o = new StringBuilder();
                o.Append("{\"bucketSeconds\":").Append(bucket * pollSeconds);
                o.Append(",\"time\":[").Append(t).Append(']');
                for (int k = 0; k < 7; k++) o.Append(",\"").Append(keys[k]).Append("\":[").Append(cols[k]).Append(']');
                o.Append(",\"status\":[").Append(st).Append("]}");
                string json = o.ToString();
                _jsonCache[minutes] = Tuple.Create(latest, json);
                return json;
            }
        }

        private static double N(double? v) => v ?? double.NaN;
        private static string F(double? v) => v.HasValue ? v.Value.ToString("0.##", Inv) : "";
        private static double P(string s) => double.TryParse(s, NumberStyles.Float, Inv, out double d) ? d : double.NaN;
    }
}
