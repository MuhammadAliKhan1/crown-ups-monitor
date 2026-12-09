using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using CrownUps.Core.Control;
using CrownUps.Core.Settings;
using CrownUps.Core.Util;

namespace CrownUps.Service
{
    /// <summary>Who sent a control request, as reported by Windows.</summary>
    public sealed class Caller
    {
        public string Name { get; set; }
        /// <summary>An administrator with approval (elevated), or SYSTEM.</summary>
        public bool IsAdmin { get; set; }
    }

    /// <summary>
    /// Carries out control requests (settings changes and UPS commands). Every request must come from an administrator with
    /// approval; anything else is refused and logged. Kept apart from the pipe so it can be tested directly.
    /// </summary>
    public sealed class ControlHandler
    {
        public const string DeniedMessage = "Administrator approval is needed to change Crown UPS Monitor.";
        private readonly Engine _engine;
        private readonly SettingsStore _settings;
        private readonly EventStore _events;
        private readonly object _refusedLock = new object();
        private DateTime _lastRefusedEventUtc = DateTime.MinValue;

        public ControlHandler(Engine engine, SettingsStore settings, EventStore events)
        {
            _engine = engine;
            _settings = settings;
            _events = events;
        }

        public object Handle(IDictionary<string, object> request, Caller caller)
        {
            string op = request != null && request.TryGetValue("op", out object o) ? Convert.ToString(o, CultureInfo.InvariantCulture) : null;
            if (caller == null || !caller.IsAdmin)
            {
                string who = caller?.Name ?? "An unknown program";
                string what = op == "command" ? "send a UPS command" : "change settings";
                // At most one event a minute, so a misbehaving program can't flood the event list.
                bool logEvent;
                lock (_refusedLock)
                {
                    logEvent = (DateTime.UtcNow - _lastRefusedEventUtc).TotalSeconds >= 60;
                    if (logEvent) _lastRefusedEventUtc = DateTime.UtcNow;
                }
                if (logEvent) _events.Add("security", "warning", "Change refused: no administrator approval", $"{who} tried to {what} without administrator approval.");
                else ServiceLog.Write($"Refused: {who} tried to {what} without administrator approval");
                return Error(DeniedMessage, denied: true);
            }
            switch (op)
            {
                case "settings":
                    return ChangeSettings(request.TryGetValue("values", out object v) ? v as IDictionary<string, object> : null, caller);
                case "command":
                    string name = request.TryGetValue("command", out object c) ? Convert.ToString(c, CultureInfo.InvariantCulture) : null;
                    try { return new Dictionary<string, object> { ["ok"] = true, ["message"] = _engine.ExecuteCommand(name, caller.Name) }; }
                    catch (ArgumentException ex) { return Error(ex.Message); }
                    catch (InvalidOperationException ex) { return Error(ex.Message); }
                default:
                    return Error("Unknown request.");
            }
        }

        private object ChangeSettings(IDictionary<string, object> values, Caller caller)
        {
            if (values == null) return Error("No settings were sent.");
            AppSettings before = _settings.Current;
            List<string> changed;
            try { changed = _settings.Update(values); }
            catch (Exception ex) { return Error("Settings could not be saved: " + ex.Message); }
            AppSettings after = _settings.Current;

            if (changed.Count > 0)
            {
                string details = string.Join(", ", changed.Select(k => $"{k} {Show(before.Describe(k))} → {Show(after.Describe(k))}"));
                _events.Add("settings", "info", "Settings changed by " + caller.Name, details);
                if (changed.Contains(nameof(AppSettings.BatteryInstalledDate)))
                    _events.Add("battery_health", "info", "Battery install date set", after.BatteryInstalledDate + ". Health is now measured against this battery's own first readings.");
                if (changed.Any(k => k == nameof(AppSettings.Connection) || k == nameof(AppSettings.SerialPort) || k == nameof(AppSettings.UsbDeviceIds)))
                    _engine.Reconnect();
            }
            return new Dictionary<string, object> { ["ok"] = true, ["changed"] = changed, ["settings"] = after };
        }

        private static string Show(string value) => string.IsNullOrEmpty(value) ? "(empty)" : value;

        private static Dictionary<string, object> Error(string message, bool denied = false) =>
            new Dictionary<string, object> { ["ok"] = false, ["error"] = message, ["denied"] = denied };
    }

    /// <summary>Listens on the control pipe and asks Windows who each caller is.</summary>
    public sealed class ControlServer : IDisposable
    {
        private readonly string _pipeName;
        private readonly ControlHandler _handler;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private Thread _thread;

        public ControlServer(string pipeName, ControlHandler handler)
        {
            _pipeName = pipeName;
            _handler = handler;
        }

        public void Start()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Control pipe" };
            _thread.Start();
            ServiceLog.Write($"Control channel listening on \\\\.\\pipe\\{_pipeName}");
        }

        public void Dispose()
        {
            _stop.Set();
            _thread?.Join(3000);
        }

        private void Loop()
        {
            while (!_stop.WaitOne(0))
            {
                NamedPipeServerStream server = null;
                try
                {
                    server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, ControlChannel.ServerSecurity());
                    var wait = server.BeginWaitForConnection(null, null);
                    if (WaitHandle.WaitAny(new[] { wait.AsyncWaitHandle, _stop }) == 1) break;
                    server.EndWaitForConnection(wait);
                    var connected = server;
                    server = null;
                    ThreadPool.QueueUserWorkItem(_ => Serve(connected));
                }
                catch (Exception ex)
                {
                    ServiceLog.Write("Control channel error: " + ex.Message);
                    _stop.WaitOne(1000);
                }
                finally
                {
                    server?.Dispose();
                }
            }
        }

        private void Serve(NamedPipeServerStream pipe)
        {
            // A caller that connects and then says nothing is dropped after 15 seconds.
            using (pipe)
            using (new Timer(_ => { try { pipe.Dispose(); } catch { } }, null, 15000, Timeout.Infinite))
            {
                try
                {
                    string text = ControlChannel.ReadMessage(pipe);
                    if (text == null) return;
                    Caller caller = Identify(pipe);   // Windows only tells who the caller is after data has been read
                    object reply;
                    try { reply = _handler.Handle(Json.Deserialize(text) as IDictionary<string, object>, caller); }
                    catch (Exception ex) { reply = new Dictionary<string, object> { ["ok"] = false, ["error"] = "Bad request: " + ex.Message }; }
                    ControlChannel.WriteMessage(pipe, Json.Serialize(reply));
                    pipe.WaitForPipeDrain();
                }
                catch (Exception ex)
                {
                    ServiceLog.Write("Control request failed: " + ex.Message);
                }
            }
        }

        private static Caller Identify(NamedPipeServerStream pipe)
        {
            var caller = new Caller();
            try
            {
                pipe.RunAsClient(() =>
                {
                    using (var id = WindowsIdentity.GetCurrent(TokenAccessLevels.Query))
                    {
                        caller.Name = id.Name;
                        // A UAC-filtered administrator (not approved) has the Administrators group only for "deny", so this is false.
                        caller.IsAdmin = id.IsSystem || new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                });
            }
            catch (Exception ex)
            {
                ServiceLog.Write("Could not identify a control caller: " + ex.Message);
            }
            return caller;
        }
    }
}
