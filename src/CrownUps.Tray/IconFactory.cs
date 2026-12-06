using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CrownUps.Tray
{
    internal enum TrayState { Unknown, Mains, Battery, Critical }

    /// <summary>Draws the tray icon: a colored tile with a battery that shows the charge level.</summary>
    internal static class IconFactory
    {
        private static readonly Dictionary<string, Icon> Cache = new Dictionary<string, Icon>();

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        public static Icon AppIcon { get; } = LoadAppIcon();

        private static Icon LoadAppIcon()
        {
            using (var s = typeof(IconFactory).Assembly.GetManifestResourceStream("app.ico"))
                return s != null ? new Icon(s) : SystemIcons.Application;
        }

        public static Icon Get(TrayState state, double? charge)
        {
            int level = charge.HasValue ? (int)Math.Round(Math.Max(0, Math.Min(100, charge.Value)) / 20.0) * 20 : -1;
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            string key = $"{state}:{level}:{size}";
            if (Cache.TryGetValue(key, out Icon cached)) return cached;

            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    float s = size / 16f;
                    Color bg;
                    switch (state)
                    {
                        case TrayState.Mains: bg = Color.FromArgb(10, 160, 40); break;
                        case TrayState.Battery: bg = Color.FromArgb(230, 150, 0); break;
                        case TrayState.Critical: bg = Color.FromArgb(220, 60, 61); break;
                        default: bg = Color.FromArgb(120, 120, 120); break;
                    }
                    using (var path = RoundedRect(new RectangleF(0.5f * s, 0.5f * s, 15f * s, 15f * s), 3.5f * s))
                    using (var brush = new SolidBrush(bg))
                        g.FillPath(brush, path);

                    // Battery outline + terminal
                    var body = new RectangleF(2.5f * s, 5f * s, 9.5f * s, 6f * s);
                    using (var pen = new Pen(Color.White, Math.Max(1f, 1.3f * s)))
                        g.DrawRectangle(pen, body.X, body.Y, body.Width, body.Height);
                    g.FillRectangle(Brushes.White, 12.3f * s, 6.6f * s, 1.5f * s, 2.8f * s);

                    if (level >= 0)
                    {
                        float inner = (body.Width - 2.4f * s) * level / 100f;
                        if (inner > 0) g.FillRectangle(Brushes.White, body.X + 1.2f * s, body.Y + 1.2f * s, inner, body.Height - 2.4f * s);
                    }
                    else
                    {
                        using (var f = new Font("Segoe UI", 5.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString("?", f, Brushes.White, body, sf);
                    }
                }
                IntPtr h = bmp.GetHicon();
                var icon = (Icon)Icon.FromHandle(h).Clone();
                DestroyIcon(h);
                Cache[key] = icon;
                return icon;
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
