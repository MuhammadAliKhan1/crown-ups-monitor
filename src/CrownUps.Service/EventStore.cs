using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace CrownUps.Service
{
    public sealed class UpsEvent
    {
        public long Id { get; set; }
        public long Time { get; set; }
        /// <summary>power_cut, power_restored, shutdown, shutdown_cancelled, low_battery, overload, overload_cleared,
        /// comm_lost, comm_restored, command, settings, service.</summary>
        public string Kind { get; set; }
        /// <summary>good, info, warning, critical.</summary>
        public string Severity { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
    }

    /// <summary>Power and app events: kept in memory for the dashboard and appended to logs\events.log.</summary>
    public sealed class EventStore
    {
        private const int MaxInMemory = 1000;
        private readonly string _path;
        private readonly object _lock = new object();
        private readonly List<UpsEvent> _events = new List<UpsEvent>();
        private long _nextId = 1;

        public EventStore(string path)
        {
            _path = path;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            LoadTail();
        }

        public UpsEvent Add(string kind, string severity, string title, string message)
        {
            var e = new UpsEvent
            {
                Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Kind = kind, Severity = severity, Title = title, Message = message ?? ""
            };
            lock (_lock)
            {
                e.Id = _nextId++;
                _events.Add(e);
                if (_events.Count > MaxInMemory) _events.RemoveRange(0, _events.Count - MaxInMemory);
                try
                {
                    File.AppendAllText(_path, string.Join("\t",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        e.Time.ToString(CultureInfo.InvariantCulture), kind, severity, Clean(title), Clean(e.Message)) + Environment.NewLine);
                }
                catch { }
            }
            ServiceLog.Write($"EVENT {kind}: {title} {message}");
            return e;
        }

        /// <summary>Events with Id greater than <paramref name="afterId"/>, oldest first (at most <paramref name="max"/>).</summary>
        public List<UpsEvent> Since(long afterId, int max)
        {
            lock (_lock)
            {
                var list = _events.Where(e => e.Id > afterId).ToList();
                return list.Count > max ? list.GetRange(list.Count - max, max) : list;
            }
        }

        public long LastId
        {
            get { lock (_lock) return _nextId - 1; }
        }

        private void LoadTail()
        {
            if (!File.Exists(_path)) return;
            try
            {
                var lines = File.ReadAllLines(_path);
                foreach (string line in lines.Skip(Math.Max(0, lines.Length - 300)))
                {
                    string[] p = line.Split('\t');
                    if (p.Length < 6 || !long.TryParse(p[1], out long t)) continue;
                    _events.Add(new UpsEvent { Id = _nextId++, Time = t, Kind = p[2], Severity = p[3], Title = p[4], Message = p[5] });
                }
            }
            catch { }
        }

        private static string Clean(string s) => (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }
}
