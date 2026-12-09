using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CrownUps.Core.Util;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CrownUps.Tray
{
    /// <summary>The app window: hosts the dashboard served by the service. Closing or minimizing hides it to the tray.</summary>
    internal sealed class DashboardForm : Form
    {
        private readonly TrayContext _owner;
        private readonly WebView2 _web;
        private bool _exiting;
        private bool _ready;
        private string _pendingTab;
        private string _origin;

        public DashboardForm(TrayContext owner)
        {
            _owner = owner;
            Text = "Crown UPS Monitor";
            Icon = IconFactory.AppIcon;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1220, 860);
            MinimumSize = new Size(720, 520);
            BackColor = Color.FromArgb(28, 28, 28);

            _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(28, 28, 28) };
            Controls.Add(_web);

            Load += async (s, e) => await InitializeAsync();
            Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) HideToTray(); };
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Dark title bar to match the app (Windows 10 20H1+ dark mode; caption colors on Windows 11).</summary>
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int on = 1;
                DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));          // DWMWA_USE_IMMERSIVE_DARK_MODE
                int caption = 0x002A2A2A;                                          // COLORREF 0x00BBGGRR = #2a2a2a
                DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));     // DWMWA_CAPTION_COLOR
                int text = 0x00ECECEC;
                DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));        // DWMWA_TEXT_COLOR
                int border = 0x002A2A2A;
                DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));      // DWMWA_BORDER_COLOR
            }
            catch { }
        }

        public void ShowAndActivate(string tab)
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            if (tab != null)
            {
                if (_ready) PostJson(new Dictionary<string, object> { ["type"] = "showTab", ["tab"] = tab });
                else _pendingTab = tab;
            }
        }

        public void CloseForExit()
        {
            _exiting = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        private void HideToTray()
        {
            Hide();
            _owner.OnWindowHidden();
        }

        private async System.Threading.Tasks.Task InitializeAsync()
        {
            _origin = _owner.Api.Origin;
            try
            {
                string userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrownUPS", "WebView2");
                var env = await CoreWebView2Environment.CreateAsync(null, userData);
                await _web.EnsureCoreWebView2Async(env);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                ShowRuntimeMissing();
                return;
            }
            catch (Exception ex)
            {
                ShowError("The dashboard could not start: " + ex.Message);
                return;
            }

            var core = _web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = _owner.DevTools;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = _owner.DevTools;

            core.NavigationStarting += (s, e) =>
            {
                if (IsOwnOrigin(e.Uri) || e.Uri.StartsWith("data:", StringComparison.Ordinal) || e.Uri == "about:blank") return;
                e.Cancel = true;
                OpenExternal(e.Uri);
            };
            core.NewWindowRequested += (s, e) => { e.Handled = true; OpenExternal(e.Uri); };
            core.NavigationCompleted += (s, e) =>
            {
                if (!e.IsSuccess && IsOwnOrigin(core.Source)) ShowServiceOffline();
                else if (e.IsSuccess && IsOwnOrigin(core.Source))
                {
                    _ready = true;
                    SendPrefs();
                    if (_pendingTab != null) { PostJson(new Dictionary<string, object> { ["type"] = "showTab", ["tab"] = _pendingTab }); _pendingTab = null; }
                }
            };
            core.WebMessageReceived += OnWebMessage;
            core.Navigate(_origin + "/");
        }

        private bool IsOwnOrigin(string uri) =>
            uri != null && (uri == _origin || uri.StartsWith(_origin + "/", StringComparison.OrdinalIgnoreCase));

        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!IsOwnOrigin(e.Source)) return;
            if (!(Json.Deserialize(e.WebMessageAsJson) is IDictionary<string, object> msg)) return;
            switch (msg.Str("type"))
            {
                case "getPrefs":
                    SendPrefs();
                    break;
                case "setStartWithWindows":
                    try { StartupRegistration.Set(msg.Bool("enabled")); } catch { }
                    SendPrefs();
                    break;
                case "testNotification":
                    _owner.Notify("Test notification", "Crown UPS Monitor notifications are working.", ToolTipIcon.Info);
                    break;
                case "control":
                    // A change from the page (settings, alarm, battery test): needs administrator approval.
                    if (msg.Obj("request") is IDictionary<string, object> request)
                        RunControl(Convert.ToInt64(msg.Num("id") ?? 0), Json.Serialize(request));
                    break;
            }
        }

        private async void RunControl(long id, string requestJson)
        {
            string reply = await System.Threading.Tasks.Task.Run(() => AdminApproval.Send(_owner.Api, requestJson));
            object answer;
            try { answer = Json.Deserialize(reply); } catch { answer = null; }
            if (!(answer is IDictionary<string, object>))
                answer = new Dictionary<string, object> { ["ok"] = false, ["error"] = "Unexpected answer from the service." };
            if (!IsDisposed) PostJson(new Dictionary<string, object> { ["type"] = "controlResult", ["id"] = id, ["reply"] = answer });
        }

        public void SendPrefs()
        {
            if (!_ready) return;
            PostJson(new Dictionary<string, object> { ["type"] = "prefs", ["startWithWindows"] = StartupRegistration.IsEnabled });
        }

        private void PostJson(object value)
        {
            try { _web.CoreWebView2?.PostWebMessageAsJson(Json.Serialize(value)); } catch { }
        }

        private void ShowServiceOffline()
        {
            _ready = false;
            string html = $@"<!DOCTYPE html><html><head><meta charset='utf-8'><meta http-equiv='refresh' content='5;url={_origin}/'>
<style>body{{font:15px 'Segoe UI',system-ui,sans-serif;background:#1c1c1c;color:#ececec;display:grid;place-items:center;height:100vh;margin:0}}
div{{max-width:520px;text-align:center}}h1{{font-size:22px}}p{{color:#9c9c9c}}</style></head>
<body><div><h1>The Crown UPS service is not running</h1>
<p>The background service watches the UPS and shuts Windows down during a power cut. Without it the PC is not protected.</p>
<p>Open Windows <b>Services</b> and start <b>Crown UPS Monitor</b>, or reinstall the app. Retrying every 5 seconds…</p></div></body></html>";
            _web.CoreWebView2.NavigateToString(html);
        }

        private void ShowRuntimeMissing()
        {
            var link = new LinkLabel
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.White,
                LinkColor = Color.FromArgb(51, 140, 237),
                Font = new Font("Segoe UI", 11f),
                Text = "The dashboard needs the Microsoft Edge WebView2 Runtime, which is missing on this PC.\n\nClick here to download it from Microsoft, then reopen Crown UPS Monitor.\n\nUPS protection keeps working without it."
            };
            link.LinkArea = new LinkArea(link.Text.IndexOf("Click here", StringComparison.Ordinal), 10);
            link.LinkClicked += (s, e) => OpenExternal("https://developer.microsoft.com/microsoft-edge/webview2/");
            Controls.Remove(_web);
            Controls.Add(link);
        }

        private void ShowError(string message)
        {
            Controls.Remove(_web);
            Controls.Add(new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Segoe UI", 11f), Text = message });
        }

        private static void OpenExternal(string uri)
        {
            if (Uri.TryCreate(uri, UriKind.Absolute, out Uri u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
            {
                try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
            }
        }
    }
}
