using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CrownUps.Core.Util;

namespace CrownUps.Tray
{
    /// <summary>The tray icon: status at a glance, notifications for power events, and the dashboard window.</summary>
    internal sealed class TrayContext : ApplicationContext
    {
        private static readonly HashSet<string> PowerKinds = new HashSet<string> { "power_cut", "power_restored", "shutdown", "shutdown_failed", "shutdown_cancelled", "low_battery", "overload", "battery_test", "battery_health" };
        private static readonly HashSet<string> ConnectionKinds = new HashSet<string> { "comm_lost", "comm_restored" };

        private readonly ApiClient _api;
        private readonly bool _devTools;
        private readonly NotifyIcon _icon;
        private readonly ToolStripMenuItem _statusItem;
        private readonly ToolStripMenuItem _detailItem;
        private readonly ToolStripMenuItem _startupItem;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly SynchronizationContext _ui;
        private DashboardForm _form;
        private long _lastEventId = -1;
        private long _lastEventTime;
        private bool _polling;
        private int _serviceFailures;
        private bool _serviceDownNotified;
        private bool _hideHintShown;
        private IDictionary<string, object> _settings;

        public TrayContext(bool startMinimized, string dataDir, bool devTools, EventWaitHandle showEvent)
        {
            _api = new ApiClient(new AppPaths(dataDir));
            _devTools = devTools;
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            _statusItem = new ToolStripMenuItem("Connecting…") { Enabled = false };
            _detailItem = new ToolStripMenuItem("") { Enabled = false, Visible = false };
            _startupItem = new ToolStripMenuItem("Start when I sign in", null, (s, e) => ToggleStartup()) { Checked = StartupRegistration.IsEnabled };
            var menu = new ContextMenuStrip();
            menu.Items.Add(_statusItem);
            menu.Items.Add(_detailItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Open dashboard", null, (s, e) => ShowDashboard()) { Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold) });
            menu.Items.Add(new ToolStripMenuItem("Settings", null, (s, e) => ShowDashboard("settings")));
            menu.Items.Add(new ToolStripMenuItem("Events", null, (s, e) => ShowDashboard("events")));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit (UPS protection keeps running)", null, (s, e) => ExitApp()));
            menu.Opening += (s, e) => _startupItem.Checked = StartupRegistration.IsEnabled;

            _icon = new NotifyIcon
            {
                Icon = IconFactory.Get(TrayState.Unknown, null),
                Text = "Crown UPS Monitor",
                ContextMenuStrip = menu,
                Visible = true
            };
            _icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowDashboard(); };
            _icon.BalloonTipClicked += (s, e) => ShowDashboard();

            // A second launch (Start menu, desktop shortcut) signals this event to bring the window forward.
            ThreadPool.RegisterWaitForSingleObject(showEvent, (st, timedOut) => _ui.Post(_ => ShowDashboard(), null), null, Timeout.Infinite, false);

            _timer = new System.Windows.Forms.Timer { Interval = 2000 };
            _timer.Tick += (s, e) => Poll();
            _timer.Start();
            Poll();

            if (!startMinimized) ShowDashboard();
        }

        public ApiClient Api => _api;
        public bool DevTools => _devTools;

        public void ShowDashboard(string tab = null)
        {
            if (_form == null || _form.IsDisposed) _form = new DashboardForm(this);
            _form.ShowAndActivate(tab);
        }

        /// <summary>Called by the window the first time it is hidden to the tray.</summary>
        public void OnWindowHidden()
        {
            if (_hideHintShown) return;
            _hideHintShown = true;
            Notify("Crown UPS Monitor is still running", "It stays in the system tray and keeps watching the UPS. Right-click the tray icon to exit.", ToolTipIcon.Info);
        }

        public void Notify(string title, string text, ToolTipIcon icon)
        {
            _icon.ShowBalloonTip(8000, title, string.IsNullOrEmpty(text) ? " " : text, icon);
        }

        private void ToggleStartup()
        {
            try
            {
                StartupRegistration.Set(!StartupRegistration.IsEnabled);
                _startupItem.Checked = StartupRegistration.IsEnabled;
                _form?.SendPrefs();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not change the startup setting: " + ex.Message, "Crown UPS Monitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void Poll()
        {
            if (_polling) return;
            _polling = true;
            long after = _lastEventId;
            Task.Run(() =>
            {
                var status = _api.GetStatus();
                object[] events = null;
                long last = Convert.ToInt64(status.Get("lastEventId") ?? 0L, CultureInfo.InvariantCulture);
                if (after >= 0 && last > after) events = _api.GetEvents(after);
                // Ids went backwards: the service restarted with a different numbering (older versions did this).
                // Fetch the latest events; OnStatus picks the new ones by time instead.
                else if (after >= 0 && last < after) events = _api.GetEvents(0);
                return Tuple.Create(status, events, last);
            }).ContinueWith(t =>
            {
                _ui.Post(_ =>
                {
                    _polling = false;
                    if (t.IsFaulted || t.Result.Item1 == null) OnServiceUnreachable();
                    else OnStatus(t.Result.Item1, t.Result.Item2, t.Result.Item3);
                }, null);
            });
        }

        private void OnServiceUnreachable()
        {
            _serviceFailures++;
            _icon.Icon = IconFactory.Get(TrayState.Critical, null);
            SetText("Crown UPS: service not running");
            _statusItem.Text = "Service not running";
            _detailItem.Visible = false;
            if (_serviceFailures >= 3 && !_serviceDownNotified)
            {
                _serviceDownNotified = true;
                Notify("Crown UPS service is not running", "The PC is not protected. Reinstall the app or start the \"Crown UPS Monitor\" service.", ToolTipIcon.Error);
            }
        }

        private void OnStatus(IDictionary<string, object> s, object[] events, long lastEventId)
        {
            if (_serviceDownNotified) Notify("Crown UPS service is running again", "", ToolTipIcon.Info);
            _serviceFailures = 0;
            _serviceDownNotified = false;
            _settings = s.Obj("settings");

            var r = s.Obj("reading");
            var sd = s.Obj("shutdown");
            TrayState state;
            string line1, line2 = null;
            if (r == null)
            {
                state = TrayState.Critical;
                line1 = "UPS not connected";
                line2 = s.Str("error");
            }
            else
            {
                double? charge = r.Num("BatteryCharge"), load = r.Num("LoadPercent"), inV = r.Num("InputVoltage");
                bool onBattery = r.Bool("OnBattery"), low = r.Bool("BatteryLow");
                string loadText = load.HasValue ? $"load {load:0}%" : "";
                if (onBattery)
                {
                    state = low ? TrayState.Critical : TrayState.Battery;
                    line1 = low ? "LOW BATTERY" : "On battery (power cut)";
                    double? due = sd.Num("dueAt"), now = s.Num("serverTime");
                    if (sd.Bool("issued")) line2 = "Windows is shutting down";
                    else if (due.HasValue && now.HasValue && !s.Bool("dryRun")) line2 = $"Shutdown in {Math.Max(0, Math.Ceiling((due.Value - now.Value) / 1000)):0} s · battery {charge:0}%";
                    else line2 = $"Battery {charge:0}% · {loadText}";
                }
                else
                {
                    state = TrayState.Mains;
                    line1 = "On mains power";
                    line2 = $"{inV:0} V · battery {charge:0}% · {loadText}";
                }
                _icon.Icon = IconFactory.Get(state, charge);
            }
            if (r == null) _icon.Icon = IconFactory.Get(state, null);
            SetText("Crown UPS: " + line1 + (line2 != null ? "\n" + line2 : ""));
            _statusItem.Text = line1;
            _detailItem.Text = line2 ?? "";
            _detailItem.Visible = !string.IsNullOrEmpty(line2);

            if (_lastEventId < 0)
            {
                // Don't replay old events at startup.
                _lastEventId = lastEventId;
                _lastEventTime = (long)(s.Num("serverTime") ?? 0);
            }
            else if (events != null)
            {
                bool renumbered = lastEventId < _lastEventId;
                int shown = 0;
                foreach (var o in events)
                {
                    if (!(o is IDictionary<string, object> e)) continue;
                    long id = Convert.ToInt64(e.Get("Id") ?? 0L, CultureInfo.InvariantCulture);
                    long time = Convert.ToInt64(e.Get("Time") ?? 0L, CultureInfo.InvariantCulture);
                    bool isNew = renumbered ? time > _lastEventTime : id > _lastEventId;
                    if (!isNew) continue;
                    if (!renumbered && id > _lastEventId) _lastEventId = id;
                    if (time > _lastEventTime) _lastEventTime = time;
                    if (ShouldNotify(e.Str("Kind")) && shown++ < 3)
                        Notify(e.Str("Title"), e.Str("Message"), SeverityIcon(e.Str("Severity")));
                }
                if (renumbered) _lastEventId = lastEventId;
            }
        }

        private bool ShouldNotify(string kind)
        {
            if (PowerKinds.Contains(kind)) return _settings == null || _settings.Bool("NotifyPowerEvents");
            if (ConnectionKinds.Contains(kind)) return _settings == null || _settings.Bool("NotifyConnectionEvents");
            return false;
        }

        private static ToolTipIcon SeverityIcon(string severity)
        {
            switch (severity)
            {
                case "critical": return ToolTipIcon.Error;
                case "warning": return ToolTipIcon.Warning;
                default: return ToolTipIcon.Info;
            }
        }

        private void SetText(string text)
        {
            // NotifyIcon tooltips are limited to 63 characters on .NET Framework.
            _icon.Text = text.Length > 63 ? text.Substring(0, 62) + "…" : text;
        }

        private void ExitApp()
        {
            _timer.Stop();
            _icon.Visible = false;
            if (_form != null && !_form.IsDisposed) _form.CloseForExit();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _icon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
