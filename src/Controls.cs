using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PeakScope
{
    internal enum HitKind
    {
        None,
        TitleBar,
        Pause,
        Settings,
        TopN,
        Interval,
        Pin,
        Mini,
        Minimize,
        Close,
        Chip,
        Summary,
        Row,
        Explain,
        CompactSwitch,
        CompactDrag
    }

    internal sealed class HitRegion
    {
        public HitKind Kind;
        public Rectangle Bounds;
        public string Id;
        public int Index = -1;
    }

    /// <summary>Small flat text button used in the title bar.</summary>
    internal sealed class TextButton : Control
    {
        public Theme T;
        public FontSet F;
        public bool Active;
        private bool _hover;

        public TextButton(Theme t, FontSet f)
        {
            T = t; F = f;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.ChromeColor;
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Setup(g);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color bg = Active ? Color.FromArgb(38, T.Accent) : (_hover ? T.Hover : T.BtnBg);
            Draw.FillRound(g, r, 7, bg);
            if (Active) Draw.StrokeRound(g, r, 7, Color.FromArgb(120, T.Accent), 1f);
            var fg = Active ? T.Text : T.TextDim;
            Draw.Text(g, Text, F.Small, fg, r, Draw.CenterMid);
        }
    }

    /// <summary>Pill toggle for a metric.</summary>
    internal sealed class PillButton : Control
    {
        public Theme T;
        public FontSet F;
        public bool Active = true;
        private bool _hover;

        public PillButton(Theme t, FontSet f)
        {
            T = t; F = f;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.ChromeColor;
            Cursor = Cursors.Hand;
            TabStop = false;
            Height = 26;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Setup(g);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color accent = T.ForMetric(Tag as string);
            if (Active)
            {
                Draw.FillRound(g, r, 13, Color.FromArgb(34, accent));
                Draw.StrokeRound(g, r, 13, Color.FromArgb(150, accent), 1f);
            }
            else
            {
                Draw.FillRound(g, r, 13, _hover ? T.Hover : T.ChipBg);
                Draw.StrokeRound(g, r, 13, T.Border, 1f);
            }
            Color fg = Active ? T.Text : T.ChipText;
            Color dot = Active ? accent : Color.FromArgb(120, T.TextFaint);
            int tx = 10;
            using (var b = new SolidBrush(dot))
                g.FillEllipse(b, 10, Height / 2 - 3, 6, 6);
            tx = 24;
            Draw.Text(g, Text, Active ? F.H3 : F.Body, fg, new Rectangle(tx, 0, Width - tx - 8, Height), Draw.LeftMid);
        }
    }

    /// <summary>Segmented selector (Top N / interval).</summary>
    internal sealed class Segmented : Control
    {
        public Theme T;
        public FontSet F;
        public string[] Options = new string[0];
        public int Selected;
        public int SegmentWidth = 34;
        private int _hoverIndex = -1;

        public Segmented(Theme t, FontSet f)
        {
            T = t; F = f;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.ChromeColor;
            Cursor = Cursors.Hand;
            TabStop = false;
            Height = 26;
        }

        private Rectangle SegmentRect(int i)
        {
            return new Rectangle(i * SegmentWidth, 1, SegmentWidth - 2, Height - 3);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int idx = e.X / Math.Max(1, SegmentWidth);
            if (e.X >= Options.Length * SegmentWidth) idx = -1;
            if (idx != _hoverIndex) { _hoverIndex = idx; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hoverIndex = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Setup(g);
            var outer = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.FillRound(g, outer, 8, T.ChipBg);
            Draw.StrokeRound(g, outer, 8, T.Border, 1f);
            for (int i = 0; i < Options.Length; i++)
            {
                var sr = SegmentRect(i);
                bool sel = i == Selected;
                if (sel) Draw.FillRound(g, sr, 6, Color.FromArgb(46, T.Accent));
                else if (i == _hoverIndex) Draw.FillRound(g, sr, 6, T.Hover);
                Draw.Text(g, Options[i], sel ? F.H3 : F.Small, sel ? T.Text : T.TextDim, sr, Draw.CenterMid);
            }
        }
    }

    /// <summary>Vector-drawn window control (minimize / close / pin / compact).</summary>
    internal sealed class GlyphButton : Control
    {
        public Theme T;
        public string Glyph;       // "min", "close", "pin", "mini"
        public bool Active;
        private bool _hover;

        public GlyphButton(Theme t)
        {
            T = t;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.ChromeColor;
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Draw.Setup(g);
            bool isClose = Glyph == "close";
            if (_hover)
            {
                using (var b = new SolidBrush(isClose ? Color.FromArgb(220, 60, 70) : T.Hover))
                    g.FillRectangle(b, ClientRectangle);
            }
            Color fg = _hover ? (isClose ? Color.White : T.Text) : (Active ? T.Accent : T.TextDim);
            using (var p = new Pen(fg, 1.4f))
            {
                int cx = Width / 2, cy = Height / 2;
                if (Glyph == "min")
                    g.DrawLine(p, cx - 5, cy, cx + 5, cy);
                else if (Glyph == "close")
                {
                    g.DrawLine(p, cx - 4, cy - 4, cx + 4, cy + 4);
                    g.DrawLine(p, cx + 4, cy - 4, cx - 4, cy + 4);
                }
                else if (Glyph == "pin")
                {
                    g.DrawRectangle(p, cx - 5, cy - 5, 10, 10);
                    using (var b = new SolidBrush(Active ? T.Accent : Color.Transparent))
                        if (Active) g.FillRectangle(b, cx - 2, cy - 2, 4, 4);
                }
                else if (Glyph == "mini")
                {
                    g.DrawRectangle(p, cx - 5, cy - 4, 10, 8);
                    g.DrawLine(p, cx - 2, cy + 6, cx + 2, cy + 6);
                }
            }
        }
    }
}
