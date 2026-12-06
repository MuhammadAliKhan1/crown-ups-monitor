using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using CrownUps.Core.Hid;
using CrownUps.Core.Settings;
using CrownUps.Core.Util;

namespace CrownUps.Service
{
    /// <summary>
    /// Local HTTP API and dashboard host on http://localhost:PORT/ (loopback only).
    /// Reading is open to local programs; changing settings or sending UPS commands needs the token
    /// in %ProgramData%\CrownUPS\api.token (readable by local users, writable only by SYSTEM/Administrators).
    /// </summary>
    public sealed class ApiServer : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        private readonly int _port;
        private readonly string _www;
        private readonly string _token;
        private readonly Engine _engine;
        private readonly SettingsStore _settings;
        private readonly EventStore _events;
        private readonly HistoryStore _history;
        private Thread _thread;

        private const string Csp = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

        public ApiServer(int port, string wwwDir, string token, Engine engine, SettingsStore settings, EventStore events, HistoryStore history)
        {
            _port = port;
            _www = Path.GetFullPath(wwwDir).TrimEnd('\\') + "\\";
            _token = token;
            _engine = engine;
            _settings = settings;
            _events = events;
            _history = history;
        }

        public void Start()
        {
            // "localhost" makes HTTP.sys reject any other Host header (blocks DNS-rebinding) and listen on loopback only.
            _listener.Prefixes.Add($"http://localhost:{_port}/");
            _listener.Start();
            _thread = new Thread(Loop) { IsBackground = true, Name = "API" };
            _thread.Start();
            ServiceLog.Write($"API listening on http://localhost:{_port}/");
        }

        public void Dispose()
        {
            try { _listener.Stop(); _listener.Close(); } catch { }
        }

        private void Loop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = _listener.GetContext(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
            }
        }

        private void Handle(HttpListenerContext ctx)
        {
            try
            {
                var req = ctx.Request;
                string path = req.Url.AbsolutePath;
                if (req.HttpMethod == "GET")
                {
                    switch (path)
                    {
                        case "/api/status": SendJson(ctx, 200, Json.Serialize(_engine.GetStatus())); return;
                        case "/api/history":
                            int minutes = int.TryParse(req.QueryString["minutes"], out int m) ? Math.Max(5, Math.Min(1440, m)) : 60;
                            SendJson(ctx, 200, _history.ToJson(minutes, _settings.Current.PollSeconds));
                            return;
                        case "/api/events":
                            long after = long.TryParse(req.QueryString["after"], out long a) ? a : 0;
                            int max = int.TryParse(req.QueryString["max"], out int mx) ? Math.Max(1, Math.Min(500, mx)) : 200;
                            SendJson(ctx, 200, Json.Serialize(_events.Since(after, max)));
                            return;
                        case "/api/settings": SendJson(ctx, 200, Json.Serialize(_settings.Current)); return;
                        case "/api/battery": SendJson(ctx, 200, Json.Serialize(_engine.Battery.GetSummary(_settings.Current))); return;
                        case "/api/serial-ports": SendJson(ctx, 200, Json.Serialize(SerialPort.GetPortNames().Distinct().OrderBy(p => p).ToArray())); return;
                        case "/api/usb-devices":
                            SendJson(ctx, 200, Json.Serialize(HidEnumerator.List().Select(d => new { id = d.Id, product = d.Product, manufacturer = d.Manufacturer })
                                .GroupBy(d => d.id + d.product).Select(g => g.First()).OrderBy(d => d.id).ToArray()));
                            return;
                        case "/api/history.csv": SendCsv(ctx, req.QueryString["date"]); return;
                    }
                    if (!path.StartsWith("/api/", StringComparison.Ordinal)) { SendStatic(ctx, path); return; }
                }
                else if (req.HttpMethod == "POST" && (path == "/api/settings" || path == "/api/command"))
                {
                    if (!Authorized(req)) { SendJson(ctx, 403, Error("Not allowed. Use the Crown UPS Monitor app to change settings.")); return; }
                    var body = ReadBody(req);
                    if (path == "/api/settings") PostSettings(ctx, body);
                    else PostCommand(ctx, body);
                    return;
                }
                SendJson(ctx, 404, Error("Not found"));
            }
            catch (Exception ex)
            {
                ServiceLog.Write("API error: " + ex.Message);
                try { SendJson(ctx, 500, Error("Server error")); } catch { }
            }
        }

        private bool Authorized(HttpListenerRequest req)
        {
            string origin = req.Headers["Origin"];
            if (!string.IsNullOrEmpty(origin) && origin != $"http://localhost:{_port}") return false;
            string given = req.Headers["X-CrownUPS-Token"] ?? "";
            byte[] a = Encoding.UTF8.GetBytes(given), b = Encoding.UTF8.GetBytes(_token);
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static IDictionary<string, object> ReadBody(HttpListenerRequest req)
        {
            if (req.ContentLength64 > 65536) throw new InvalidDataException("Request too large");
            using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                return Json.Deserialize(reader.ReadToEnd()) as IDictionary<string, object> ?? new Dictionary<string, object>();
        }

        private void PostSettings(HttpListenerContext ctx, IDictionary<string, object> body)
        {
            var changed = _settings.Update(body);
            if (changed.Contains(nameof(AppSettings.BatteryInstalledDate)))
                _events.Add("battery_health", "info", "Battery install date set", _settings.Current.BatteryInstalledDate + ". Health is now measured against this battery's own first readings.");
            if (changed.Count > 0)
            {
                _events.Add("settings", "info", "Settings changed", string.Join(", ", changed));
                if (changed.Any(k => k == nameof(AppSettings.Connection) || k == nameof(AppSettings.SerialPort) || k == nameof(AppSettings.UsbDeviceIds)))
                    _engine.Reconnect();
            }
            SendJson(ctx, 200, Json.Serialize(new { ok = true, changed, settings = _settings.Current }));
        }

        private void PostCommand(HttpListenerContext ctx, IDictionary<string, object> body)
        {
            string name = body.TryGetValue("command", out object c) ? Convert.ToString(c, CultureInfo.InvariantCulture) : null;
            try
            {
                string result = _engine.ExecuteCommand(name);
                SendJson(ctx, 200, Json.Serialize(new { ok = true, message = result }));
            }
            catch (ArgumentException ex) { SendJson(ctx, 400, Error(ex.Message)); }
            catch (Exception ex) { SendJson(ctx, 503, Error(ex.Message)); }
        }

        private void SendCsv(HttpListenerContext ctx, string date)
        {
            DateTime day = DateTime.TryParseExact(date ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d) ? d : DateTime.Now.Date;
            string file = _history.CsvPathFor(day);
            string csv = File.Exists(file) ? File.ReadAllText(file) : HistoryStore.CsvHeader + Environment.NewLine;
            ctx.Response.AddHeader("Content-Disposition", $"attachment; filename=\"crown-ups-{day:yyyy-MM-dd}.csv\"");
            Send(ctx, 200, "text/csv; charset=utf-8", Encoding.UTF8.GetBytes(csv));
        }

        private void SendStatic(HttpListenerContext ctx, string path)
        {
            if (path == "/") path = "/index.html";
            string rel = Uri.UnescapeDataString(path.TrimStart('/')).Replace('/', '\\');
            string full = Path.GetFullPath(Path.Combine(_www, rel));
            if (!full.StartsWith(_www, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                SendJson(ctx, 404, Error("Not found"));
                return;
            }
            string type;
            switch (Path.GetExtension(full).ToLowerInvariant())
            {
                case ".html": type = "text/html; charset=utf-8"; break;
                case ".js": type = "text/javascript; charset=utf-8"; break;
                case ".css": type = "text/css; charset=utf-8"; break;
                case ".svg": type = "image/svg+xml"; break;
                case ".png": type = "image/png"; break;
                case ".ico": type = "image/x-icon"; break;
                default: type = "application/octet-stream"; break;
            }
            Send(ctx, 200, type, File.ReadAllBytes(full));
        }

        private static string Error(string message) => Json.Serialize(new { ok = false, error = message });

        private static void SendJson(HttpListenerContext ctx, int code, string json) =>
            Send(ctx, code, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));

        private static void Send(HttpListenerContext ctx, int code, string type, byte[] body)
        {
            var r = ctx.Response;
            r.StatusCode = code;
            r.ContentType = type;
            r.Headers["Cache-Control"] = "no-store";
            r.Headers["X-Content-Type-Options"] = "nosniff";
            r.Headers["X-Frame-Options"] = "DENY";
            r.Headers["Referrer-Policy"] = "no-referrer";
            r.Headers["Content-Security-Policy"] = Csp;
            r.ContentLength64 = body.Length;
            r.OutputStream.Write(body, 0, body.Length);
            r.OutputStream.Close();
        }

        /// <summary>Creates a random API token if none exists.</summary>
        public static string EnsureToken(string path)
        {
            if (File.Exists(path))
            {
                string existing = File.ReadAllText(path).Trim();
                if (existing.Length >= 32) return existing;
            }
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            string token = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            File.WriteAllText(path, token);
            return token;
        }
    }
}
