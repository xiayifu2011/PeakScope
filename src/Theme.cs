using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace PeakScope
{
    internal sealed class Theme
    {
        public bool Dark;
        public Color Window, Chrome, Card, CardAlt, Border, Text, TextDim, TextFaint, Track, Accent;
        public Color Cpu, Gpu, Mem, Disk, Net, Power;
        public Color ChipBg, ChipText, Hover, Selected, BtnBg, Bubble, BubbleText;
        public static Color ChromeColor = Color.FromArgb(15, 19, 27);

        public static Theme Create(bool dark)
        {
            var t = new Theme();
            t.Dark = dark;
            if (dark)
            {
                t.Window = Color.FromArgb(12, 15, 21);
                t.Chrome = Color.FromArgb(15, 19, 27);
                t.Card = Color.FromArgb(20, 25, 35);
                t.CardAlt = Color.FromArgb(17, 21, 30);
                t.Border = Color.FromArgb(38, 46, 61);
                t.Text = Color.FromArgb(232, 238, 247);
                t.TextDim = Color.FromArgb(150, 162, 180);
                t.TextFaint = Color.FromArgb(102, 113, 130);
                t.Track = Color.FromArgb(31, 38, 51);
                t.BtnBg = Color.FromArgb(23, 29, 40);
                t.Hover = Color.FromArgb(28, 35, 47);
                t.Selected = Color.FromArgb(30, 42, 52);
                t.ChipBg = Color.FromArgb(23, 29, 40);
                t.ChipText = Color.FromArgb(166, 177, 193);
                t.Bubble = Color.FromArgb(33, 41, 55);
                t.BubbleText = Color.FromArgb(226, 233, 243);
                t.Cpu = Color.FromArgb(72, 161, 255);
                t.Gpu = Color.FromArgb(166, 124, 255);
                t.Mem = Color.FromArgb(72, 209, 140);
                t.Disk = Color.FromArgb(255, 168, 76);
                t.Net = Color.FromArgb(64, 205, 214);
                t.Power = Color.FromArgb(255, 96, 118);
            }
            else
            {
                t.Window = Color.FromArgb(243, 245, 249);
                t.Chrome = Color.FromArgb(250, 251, 253);
                t.Card = Color.White;
                t.CardAlt = Color.FromArgb(247, 249, 252);
                t.Border = Color.FromArgb(222, 227, 235);
                t.Text = Color.FromArgb(28, 35, 46);
                t.TextDim = Color.FromArgb(99, 110, 126);
                t.TextFaint = Color.FromArgb(140, 150, 164);
                t.Track = Color.FromArgb(233, 237, 243);
                t.BtnBg = Color.FromArgb(238, 241, 246);
                t.Hover = Color.FromArgb(240, 243, 248);
                t.Selected = Color.FromArgb(232, 240, 252);
                t.ChipBg = Color.FromArgb(236, 240, 246);
                t.ChipText = Color.FromArgb(92, 104, 121);
                t.Bubble = Color.White;
                t.BubbleText = Color.FromArgb(30, 38, 50);
                t.Cpu = Color.FromArgb(30, 120, 230);
                t.Gpu = Color.FromArgb(126, 82, 220);
                t.Mem = Color.FromArgb(20, 160, 100);
                t.Disk = Color.FromArgb(222, 130, 25);
                t.Net = Color.FromArgb(20, 150, 160);
                t.Power = Color.FromArgb(225, 62, 86);
            }
            t.Accent = t.Mem;
            ChromeColor = t.Chrome;
            return t;
        }

        public Color ForMetric(string id)
        {
            switch (id)
            {
                case "cpu": return Cpu;
                case "gpu": return Gpu;
                case "mem": return Mem;
                case "disk": return Disk;
                case "net": return Net;
                case "power": return Power;
            }
            return Text;
        }
    }

    internal sealed class FontSet : IDisposable
    {
        public Font H1, H2, H3, Body, Small, Tiny, Num, NumSmall, Mono;
        private readonly List<Font> _all = new List<Font>();

        public FontSet(float s)
        {
            string ui = PickFamily("Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI");
            string num = PickFamily("Segoe UI Semibold", "Segoe UI", "Microsoft YaHei UI");
            H1 = Add(ui, 15.5f * s, FontStyle.Bold);
            H2 = Add(ui, 11.5f * s, FontStyle.Bold);
            H3 = Add(ui, 9.5f * s, FontStyle.Bold);
            Body = Add(ui, 9f * s, FontStyle.Regular);
            Small = Add(ui, 8.25f * s, FontStyle.Regular);
            Tiny = Add(ui, 7.5f * s, FontStyle.Regular);
            Num = Add(num, 21f * s, FontStyle.Bold);
            NumSmall = Add(num, 14f * s, FontStyle.Bold);
            Mono = Add(PickFamily("Consolas", "Cascadia Mono", "Courier New"), 8.25f * s, FontStyle.Regular);
        }

        private Font Add(string family, float size, FontStyle style)
        {
            var f = new Font(family, size, style, GraphicsUnit.Point);
            _all.Add(f);
            return f;
        }

        public static string PickFamily(params string[] families)
        {
            foreach (var f in families)
            {
                try
                {
                    using (var ff = new FontFamily(f)) return f;
                }
                catch { }
            }
            return FontFamily.GenericSansSerif.Name;
        }

        public void Dispose()
        {
            foreach (var f in _all) f.Dispose();
            _all.Clear();
        }
    }

    /// <summary>Allocation-free-ish GDI+ helpers: brushes/pens/string formats are cached per colour.</summary>
    internal static class Draw
    {
        private static readonly Dictionary<int, SolidBrush> BrushCache = new Dictionary<int, SolidBrush>(64);
        private static readonly Dictionary<long, Pen> PenCache = new Dictionary<long, Pen>(32);

        public static SolidBrush Brush(Color c)
        {
            int key = c.ToArgb();
            SolidBrush b;
            if (!BrushCache.TryGetValue(key, out b)) { b = new SolidBrush(c); BrushCache[key] = b; }
            return b;
        }

        public static Pen PenOf(Color c, float width)
        {
            long key = ((long)c.ToArgb() << 8) | (long)(width * 10);
            Pen p;
            if (!PenCache.TryGetValue(key, out p)) { p = new Pen(c, width); PenCache[key] = p; }
            return p;
        }

        public static void ClearCaches()
        {
            foreach (var b in BrushCache.Values) b.Dispose();
            BrushCache.Clear();
            foreach (var p in PenCache.Values) p.Dispose();
            PenCache.Clear();
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            if (radius <= 0) { p.AddRectangle(r); return p; }
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Rectangle r, int radius, Color color)
        {
            using (var path = Round(r, radius))
                g.FillPath(Brush(color), path);
        }

        public static void StrokeRound(Graphics g, Rectangle r, int radius, Color color, float width)
        {
            using (var path = Round(r, radius))
                g.DrawPath(PenOf(color, width), path);
        }

        public static void Text(Graphics g, string text, Font font, Color color, Rectangle r, StringFormat fmt)
        {
            g.DrawString(text, font, Brush(color), r, fmt);
        }

        public static void Text(Graphics g, string text, Font font, Color color, int x, int y)
        {
            g.DrawString(text, font, Brush(color), x, y);
        }

        public static StringFormat Sf(StringAlignment align, StringAlignment line, bool ellipsis, bool noWrap)
        {
            var f = new StringFormat(StringFormat.GenericTypographic);
            f.Alignment = align;
            f.LineAlignment = line;
            if (ellipsis) f.Trimming = StringTrimming.EllipsisCharacter;
            if (noWrap) f.FormatFlags |= StringFormatFlags.NoWrap;
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            return f;
        }

        public static readonly StringFormat LeftMid = Sf(StringAlignment.Near, StringAlignment.Center, true, true);
        public static readonly StringFormat LeftTop = Sf(StringAlignment.Near, StringAlignment.Near, true, true);
        public static readonly StringFormat RightMid = Sf(StringAlignment.Far, StringAlignment.Center, true, true);
        public static readonly StringFormat CenterMid = Sf(StringAlignment.Center, StringAlignment.Center, true, true);
        public static readonly StringFormat CenterTop = Sf(StringAlignment.Center, StringAlignment.Near, true, true);

        public static void Setup(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }
    }

    internal static class Fmt
    {
        public static string Pct(double v, int digits)
        {
            if (v < 0) v = 0;
            return v.ToString(digits == 0 ? "F0" : "F" + digits) + "%";
        }

        public static string Bytes(double v, int digits)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            if (i == 0) return ((long)v) + " B";
            string d = v < 10 ? "F" + Math.Max(1, digits) : "F" + Math.Max(0, digits - 1);
            return v.ToString(d) + " " + u[i];
        }

        public static string BytesPerSec(double v) { return Bytes(v, 1) + "/s"; }

        public static string Speed(double v)
        {
            if (v < 1024) return ((long)v) + " B/s";
            return Bytes(v, 1) + "/s";
        }

        public static string Count(int v) { return v.ToString("N0"); }
        public static string Time(DateTime t) { return t.ToString("HH:mm:ss"); }
    }
}
