using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using CrownUps.Core.Hid;
using CrownUps.Core.Settings;
using CrownUps.Core.Util;

namespace CrownUps.Service
{
    /// <summary>
    /// Local HTTP API and dashboard host on http://localhost:PORT/ (loopback only). Read-only: changing settings or sending
    /// UPS commands goes through the control pipe (<see cref="ControlServer"/>), which needs administrator approval.
    /// </summary>
    public sealed class ApiServer : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        private readonly int _port;
        private readonly string _www;
        private readonly Engine _engine;
        private readonly SettingsStore _settings;
        private readonly EventStore _events;
        private readonly HistoryStore _history;
        private Thread _thread;

        private const string Csp = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

        public ApiServer(int port, string wwwDir, Engine engine, SettingsStore settings, EventStore events, HistoryStore history)
        {
            _port = port;
            _www = Path.GetFullPath(wwwDir).TrimEnd('\\') + "\\";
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
                            int poll = _settings.Current.PollSeconds;
                            if (long.TryParse(req.QueryString["from"], out long from) && long.TryParse(req.QueryString["to"], out long to) && to > from)
                                SendJson(ctx, 200, _history.ToJson(from, to, poll));   // a zoomed-in or past range
                            else
                            {
                                int minutes = int.TryParse(req.QueryString["minutes"], out int m) ? Math.Max(5, Math.Min(HistoryStore.MaxRangeDays * 1440, m)) : 60;
                                SendJson(ctx, 200, _history.ToJson(minutes, poll));
                            }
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
                    SendJson(ctx, 403, Error("Not allowed. Changes are made in the Crown UPS Monitor app and need administrator approval."));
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
    }
}
