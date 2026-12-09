using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using CrownUps.Core.Util;

namespace CrownUps.Tray
{
    /// <summary>Talks to the Crown UPS service on http://localhost:PORT/.</summary>
    internal sealed class ApiClient
    {
        private readonly AppPaths _paths;

        /// <param name="dataDir">Data folder of a development run (--data), or null for the installed service.</param>
        public ApiClient(string dataDir)
        {
            DataDir = string.IsNullOrWhiteSpace(dataDir) ? null : dataDir;
            _paths = new AppPaths(DataDir);
        }

        /// <summary>Set for a development run; null for the installed service.</summary>
        public string DataDir { get; }

        public int Port
        {
            get
            {
                try
                {
                    if (File.Exists(_paths.PortFile) &&
                        int.TryParse(File.ReadAllText(_paths.PortFile).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) && p > 0)
                        return p;
                }
                catch { }
                return AppPaths.DefaultPort;
            }
        }

        public string Origin => "http://localhost:" + Port.ToString(CultureInfo.InvariantCulture);

        public IDictionary<string, object> GetStatus() => Get("/api/status") as IDictionary<string, object>;

        public object[] GetEvents(long afterId) => Get("/api/events?after=" + afterId.ToString(CultureInfo.InvariantCulture) + "&max=20") as object[];

        private object Get(string path)
        {
            var req = (HttpWebRequest)WebRequest.Create(Origin + path);
            req.Timeout = 2500;
            req.ReadWriteTimeout = 2500;
            req.Proxy = null;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var reader = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return Json.Deserialize(reader.ReadToEnd());
        }
    }

    internal static class Dict
    {
        public static object Get(this IDictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out object v) ? v : null;

        public static IDictionary<string, object> Obj(this IDictionary<string, object> d, string key) => d.Get(key) as IDictionary<string, object>;

        public static double? Num(this IDictionary<string, object> d, string key)
        {
            object v = d.Get(key);
            if (v == null) return null;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); } catch { return null; }
        }

        public static bool Bool(this IDictionary<string, object> d, string key) => d.Get(key) is bool b && b;

        public static string Str(this IDictionary<string, object> d, string key) => Convert.ToString(d.Get(key), CultureInfo.InvariantCulture);
    }
}
