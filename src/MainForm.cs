using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PeakScope
{
    internal sealed class MainForm : Form
    {
        // ---------- DPI / geometry ----------
        private float _scale = 1f;
        private int _pad, _gap, _titleH, _toolbarH, _cardsH, _procHeadH, _procRowH, _chipGap;
        private int _scroll, _contentH, _chromeButtonsRight;

        // ---------- chrome controls ----------
        private TextButton _pauseBtn;
        private Segmented _topN, _interval;
        private GlyphButton _pinBtn, _miniBtn, _minBtn, _closeBtn;
        private readonly List<PillButton> _pills = new List<PillButton>();
        private readonly ToolTip _tips = new ToolTip();

        // ---------- data ----------
        private SystemSampler _sampler;
        private SystemSample _sample = new SystemSample();
        private long _seenGeneration = -1;
        private readonly Dictionary<string, Sparkline> _history = new Dictionary<string, Sparkline>();
        private readonly Dictionary<string, double> _anim = new Dictionary<string, double>();
        private readonly Dictionary<string, double> _animTarget = new Dictionary<string, double>();
        private readonly System.Windows.Forms.Timer _uiTimer;
        private bool _dirty = true;
        private bool _paused;
        private bool _miniMode;
        private long _lastPaintAt;
        private Rectangle _restoreBounds;

        // ---------- settings ----------
        private readonly AppSettings _settings;
        private Theme _theme;
        private FontSet _fonts;
        private readonly List<string> _selected = new List<string>();
        private int _topNValue = 5;
        private int _intervalMs = 1000;
        private bool _explainOpen;
        private string _explainId;
        private readonly List<HitRegion> _hits = new List<HitRegion>();
        private string _hoverRowKey, _selectedRowKey, _hoverCard, _hoverChip;
        private string _hint = "";
        private DateTime _hintUntil;

        public MainForm()
        {
            _settings = AppSettings.Load();
            _theme = Theme.Create(_settings.Dark);
            _selected.AddRange(_settings.SelectedMetrics);
            _topNValue = Math.Max(3, Math.Min(5, _settings.TopN));
            _intervalMs = Math.Max(500, Math.Min(3000, _settings.IntervalMs));

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Text = "PeakScope";
            DoubleBuffered = true;
            KeyPreview = true;
            BackColor = _theme.Window;

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 120;
            _uiTimer.Tick += OnUiTick;

            UpdateGeometry();
            _fonts = new FontSet(_scale);
            CreateChrome();
            ApplyTheme();
            ApplyBounds(_settings.WindowX, _settings.WindowY, _settings.WindowW, _settings.WindowH);

            _sampler = new SystemSampler();
            _sampler.IntervalMs = _intervalMs;
            _sampler.Start();
            _uiTimer.Start();
            Diag.Log("MainForm constructed");
        }

        // =================================================================== layout scale
        private void UpdateGeometry()
        {
            _pad = S(16);
            _gap = S(12);
            _titleH = S(46);
            _toolbarH = S(44);
            _cardsH = S(196);
            _procHeadH = S(86);
            _procRowH = S(30);
            _chipGap = S(8);
        }

        private int S(int v) { return (int)Math.Round(v * _scale); }
        private int S(double v) { return (int)Math.Round(v * _scale); }

        private int ContentTop { get { return _titleH + _toolbarH + _cardsH; } }

        // =================================================================== chrome controls
        private void CreateChrome()
        {
            _pauseBtn = new TextButton(_theme, _fonts) { Text = "暂停", Width = S(50) };
            _pauseBtn.Click += delegate { TogglePause(); };
            _tips.SetToolTip(_pauseBtn, "暂停采样（Ctrl+P）");

            _topN = new Segmented(_theme, _fonts) { Options = new[] { "3", "4", "5" }, Selected = _topNValue - 3, SegmentWidth = S(30), Width = S(94) };
            _topN.Click += delegate
            {
                int idx = Math.Max(0, Math.Min(2, _topN.PointToClient(Cursor.Position).X / Math.Max(1, _topN.SegmentWidth)));
                SetTopN(idx + 3);
            };
            _tips.SetToolTip(_topN, "每个指标显示前几个进程（3/4/5 键）");

            _interval = new Segmented(_theme, _fonts) { Options = new[] { "0.5s", "1s", "2s" }, SegmentWidth = S(38), Width = S(118) };
            _interval.Selected = IntervalToIndex(_intervalMs);
            _interval.Click += delegate
            {
                int idx = Math.Max(0, Math.Min(2, _interval.PointToClient(Cursor.Position).X / Math.Max(1, _interval.SegmentWidth)));
                SetInterval(idx);
            };
            _tips.SetToolTip(_interval, "刷新间隔（越慢越省电）");

            _pinBtn = new GlyphButton(_theme) { Glyph = "pin", Width = S(30), Height = S(28) };
            _pinBtn.Click += delegate
            {
                TopMost = !TopMost;
                _pinBtn.Active = TopMost;
                _settings.AlwaysOnTop = TopMost;
                _pinBtn.Invalidate();
                SaveSettingsSoon();
            };
            _tips.SetToolTip(_pinBtn, "窗口置顶");

            _miniBtn = new GlyphButton(_theme) { Glyph = "mini", Width = S(30), Height = S(28) };
            _miniBtn.Click += delegate { ToggleMini(); };
            _tips.SetToolTip(_miniBtn, "迷你模式：只留一个指标（Ctrl+M）");

            _minBtn = new GlyphButton(_theme) { Glyph = "min", Width = S(28), Height = S(28) };
            _minBtn.Click += delegate { WindowState = FormWindowState.Minimized; };
            _tips.SetToolTip(_minBtn, "最小化");

            _closeBtn = new GlyphButton(_theme) { Glyph = "close", Width = S(28), Height = S(28) };
            _closeBtn.Click += delegate { Close(); };
            _tips.SetToolTip(_closeBtn, "退出");

            Controls.Add(_pauseBtn);
            Controls.Add(_topN);
            Controls.Add(_interval);
            Controls.Add(_pinBtn);
            Controls.Add(_miniBtn);
            Controls.Add(_minBtn);
            Controls.Add(_closeBtn);

            BuildPills();
        }

        private void BuildPills()
        {
            foreach (var p in _pills) { Controls.Remove(p); p.Dispose(); }
            _pills.Clear();
            foreach (var id in _selected)
            {
                var def = Metrics.Get(id);
                if (def == null) continue;
                string captured = id;
                var pill = new PillButton(_theme, _fonts) { Text = def.Title, Tag = id, Active = true, Width = S(84) };
                pill.Click += delegate { RemoveMetric(captured); };
                pill.MouseEnter += delegate { _hoverChip = captured; _dirty = true; };
                pill.MouseLeave += delegate { if (_hoverChip == captured) _hoverChip = null; _dirty = true; };
                _pills.Add(pill);
                Controls.Add(pill);
            }
            foreach (var m in Metrics.All)
            {
                if (_selected.Contains(m.Id)) continue;
                string captured = m.Id;
                var pill = new PillButton(_theme, _fonts) { Text = "+ " + m.Title, Tag = m.Id, Active = false, Width = S(86) };
                pill.Click += delegate { AddMetric(captured); };
                _pills.Add(pill);
                Controls.Add(pill);
            }
        }

        private void LayoutChrome()
        {
            int right = ClientSize.Width - _pad;
            int y = S(9);
            int btnH = S(28);

            _closeBtn.SetBounds(right - _closeBtn.Width, y, _closeBtn.Width, btnH);
            right -= _closeBtn.Width;
            _minBtn.SetBounds(right - _minBtn.Width, y, _minBtn.Width, btnH);
            right -= _minBtn.Width + S(6);
            _miniBtn.SetBounds(right - _miniBtn.Width, y, _miniBtn.Width, btnH);
            right -= _miniBtn.Width + S(4);
            _pinBtn.SetBounds(right - _pinBtn.Width, y, _pinBtn.Width, btnH);
            right -= _pinBtn.Width + S(10);

            int ty = _titleH + S(9);
            int rowRight = right;
            _pauseBtn.Width = S(50);
            _pauseBtn.SetBounds(rowRight - _pauseBtn.Width, ty, _pauseBtn.Width, btnH);
            rowRight -= _pauseBtn.Width + S(8);
            _interval.SetBounds(rowRight - _interval.Width, ty, _interval.Width, btnH);
            rowRight -= _interval.Width + S(8);
            _topN.SetBounds(rowRight - _topN.Width, ty, _topN.Width, btnH);
            right = rowRight - _topN.Width - S(8);
            _chromeButtonsRight = right;

            int x = _pad;
            int avail = Math.Max(S(180), _chromeButtonsRight - x - S(10));
            int used = 0;
            foreach (var p in _pills)
            {
                int w = p.Width;
                if (used + w > avail) w = Math.Max(S(46), avail - used);
                if (used + w > avail)
                {
                    p.Visible = false;
                    continue;
                }
                p.Visible = !_miniMode;
                p.SetBounds(x + used, ty, w, btnH);
                used += w + _chipGap;
            }

            _topN.Visible = !_miniMode;
            _interval.Visible = !_miniMode;
            _pauseBtn.Visible = !_miniMode;
        }

        private void ApplyTheme()
        {
            BackColor = _theme.Window;
            if (_fonts != null) _fonts.Dispose();
            _fonts = new FontSet(_scale);
            foreach (var c in Controls)
            {
                var tb = c as TextButton; if (tb != null) { tb.T = _theme; tb.F = _fonts; }
                var pb = c as PillButton; if (pb != null) { pb.T = _theme; pb.F = _fonts; }
                var sb = c as Segmented; if (sb != null) { sb.T = _theme; sb.F = _fonts; }
                var gb = c as GlyphButton; if (gb != null) gb.T = _theme;
            }
            _pinBtn.Active = TopMost;
            _dirty = true;
        }

        // =================================================================== settings helpers
        private static int IntervalToIndex(int ms)
        {
            if (ms <= 500) return 0;
            if (ms <= 1000) return 1;
            return 2;
        }

        private static int IndexToInterval(int idx)
        {
            if (idx == 0) return 500;
            if (idx == 1) return 1000;
            return 2000;
        }

        private void SetTopN(int n)
        {
            n = Math.Max(3, Math.Min(5, n));
            _topNValue = n;
            _topN.Selected = n - 3;
            _topN.Invalidate();
            _settings.TopN = n;
            SaveSettingsSoon();
            LayoutContent();
            _dirty = true;
        }

        private void SetInterval(int idx)
        {
            _interval.Selected = idx;
            _interval.Invalidate();
            int ms = IndexToInterval(idx);
            if (ms == _intervalMs) return;
            _intervalMs = ms;
            if (_sampler != null) _sampler.IntervalMs = ms;
            _settings.IntervalMs = ms;
            SaveSettingsSoon();
            _dirty = true;
        }

        private void TogglePause()
        {
            _paused = !_paused;
            if (_paused) _sampler.Pause(); else _sampler.Resume();
            _pauseBtn.Text = _paused ? "继续" : "暂停";
            _pauseBtn.Active = _paused;
            _pauseBtn.Invalidate();
            _dirty = true;
        }

        private void AddMetric(string id)
        {
            if (_selected.Contains(id)) return;
            _selected.Add(id);
            _settings.SelectedMetrics = new List<string>(_selected);
            SaveSettingsSoon();
            BuildPills();
            LayoutChrome();
            LayoutContent();
            _dirty = true;
        }

        private void RemoveMetric(string id)
        {
            if (_selected.Count <= 1) { FlashHint("至少保留一个指标"); return; }
            _selected.Remove(id);
            _settings.SelectedMetrics = new List<string>(_selected);
            SaveSettingsSoon();
            BuildPills();
            LayoutChrome();
            LayoutContent();
            ClampScroll();
            _dirty = true;
        }

        private void FlashHint(string text)
        {
            _hint = text;
            _hintUntil = DateTime.Now.AddSeconds(2.2);
            _dirty = true;
        }

        private void ToggleMini()
        {
            if (!_miniMode)
            {
                _restoreBounds = Bounds;
                _miniMode = true;
                _settings.MiniMode = true;
                TopMost = true;
                _pinBtn.Active = true;
                int w = S(400);
                int h = S(26) + _procHeadH + _procRowH * _topNValue + S(40);
                SetBounds(Bounds.X, Bounds.Y, w, h);
            }
            else
            {
                _miniMode = false;
                _settings.MiniMode = false;
                Bounds = _restoreBounds.Width > S(400) ? _restoreBounds : new Rectangle(Bounds.X, Bounds.Y, S(1120), S(720));
                TopMost = _settings.AlwaysOnTop;
                _pinBtn.Active = TopMost;
            }
            _pinBtn.Invalidate();
            LayoutChrome();
            LayoutContent();
            ClampScroll();
            _dirty = true;
        }

        // =================================================================== bounds / DPI
        private void ApplyBounds(int x, int y, int w, int h)
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            if (w < S(900) || h < S(560)) { w = S(1120); h = S(730); }
            w = Math.Min(w, wa.Width);
            h = Math.Min(h, wa.Height);
            if (x == int.MinValue || x < wa.Left - 40 || x + w > wa.Right + 40) x = wa.Left + (wa.Width - w) / 2;
            if (y == int.MinValue || y < wa.Top - 40 || y + h > wa.Bottom + 40) y = wa.Top + Math.Max(0, (wa.Height - h) / 3);
            SetBounds(x, y, w, h);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                float dpi;
                using (var g = CreateGraphics()) dpi = g.DpiX;
                _scale = Math.Max(0.85f, Math.Min(3f, dpi / 96f));
                UpdateGeometry();
                ApplyTheme();
                LayoutChrome();
                Diag.Log("handle created scale=" + _scale);
            }
            catch (Exception ex) { Diag.Log(ex, "OnHandleCreated"); }
        }

        // =================================================================== window chrome
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_DPICHANGED = 0x02E0;
        private const int WM_GETMINMAXINFO = 0x0024;

        protected override void WndProc(ref Message m)
        {

            if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_GETMINMAXINFO)
            {
                try
                {
                    var mmi = (MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(MINMAXINFO));
                    mmi.ptMinTrackSize.X = S(760);
                    mmi.ptMinTrackSize.Y = S(520);
                    Marshal.StructureToPtr(mmi, m.LParam, true);
                }
                catch { }
            }
            if (m.Msg == WM_DPICHANGED)
            {
                try
                {
                    float dpi = m.WParam.ToInt64() & 0xFFFF;
                    _scale = Math.Max(0.85f, Math.Min(3f, dpi / 96f));
                    UpdateGeometry();
                    ApplyTheme();
                    LayoutChrome();
                    LayoutContent();
                    ClampScroll();
                    _dirty = true;
                }
                catch (Exception ex) { Diag.Log(ex, "WM_DPICHANGED"); }
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChrome();
            LayoutContent();
            ClampScroll();
            _dirty = true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_explainOpen) { _explainOpen = false; _dirty = true; }
            if (e.Button != MouseButtons.Left) return;
            if (_miniMode)
            {
                if (e.Y < S(26) && e.X < ClientSize.Width - S(70)) NativeWindowMethods.StartDrag(this);
                return;
            }
            if (e.Y < _titleH && e.X < ClientSize.Width - S(160))
            {
                NativeWindowMethods.StartDrag(this);
                return;
            }
            var hit = HitTest(e.Location);
            if (hit == null) return;
            switch (hit.Kind)
            {
                case HitKind.Row:
                    {
                        string key = hit.Id + "#" + hit.Index;
                        _selectedRowKey = _selectedRowKey == key ? null : key;
                        _dirty = true;
                        break;
                    }
                case HitKind.Explain:
                    _explainOpen = !_explainOpen || _explainId != hit.Id;
                    _explainId = hit.Id;
                    _dirty = true;
                    break;
                case HitKind.Summary:
                    if (!_selected.Contains(hit.Id)) AddMetric(hit.Id);
                    break;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var hit = HitTest(e.Location);
            string rowKey = hit != null && hit.Kind == HitKind.Row ? hit.Id + "#" + hit.Index : null;
            bool overResize = InResizeZone(e.Location);
            Cursor desired = overResize
                ? ResizeCursor(e.Location)
                : (hit != null && (hit.Kind == HitKind.Row || hit.Kind == HitKind.Explain || hit.Kind == HitKind.Summary) ? Cursors.Hand : Cursors.Default);
            if (Cursor != desired) Cursor = desired;
            if (rowKey != _hoverRowKey) { _hoverRowKey = rowKey; _dirty = true; }
            string card = hit != null && hit.Kind == HitKind.Summary ? hit.Id : null;
            if (card != _hoverCard) { _hoverCard = card; _dirty = true; }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverRowKey = null; _hoverCard = null; _dirty = true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollBy(-e.Delta / 3);
        }

        private void ScrollBy(int delta)
        {
            if (_miniMode) return;
            int max = Math.Max(0, _contentH - (ClientSize.Height - ContentTop - _pad));
            int v = Math.Max(0, Math.Min(max, _scroll + delta));
            if (v != _scroll) { _scroll = v; _dirty = true; }
        }

        private void ClampScroll()
        {
            if (_miniMode) { _scroll = 0; return; }
            int max = Math.Max(0, _contentH - (ClientSize.Height - ContentTop - _pad));
            if (_scroll > max) _scroll = max;
            if (_scroll < 0) _scroll = 0;
        }

        private bool InResizeZone(Point p)
        {
            int b = S(6);
            return p.X < b || p.Y < b || p.X > ClientSize.Width - b || p.Y > ClientSize.Height - b;
        }

        private Cursor ResizeCursor(Point p)
        {
            int b = S(6);
            bool left = p.X < b, right = p.X > ClientSize.Width - b;
            bool top = p.Y < b, bottom = p.Y > ClientSize.Height - b;
            if ((left && top) || (right && bottom)) return Cursors.SizeNWSE;
            if ((right && top) || (left && bottom)) return Cursors.SizeNESW;
            if (left || right) return Cursors.SizeWE;
            if (top || bottom) return Cursors.SizeNS;
            return Cursors.Default;
        }

        // =================================================================== paint
        protected override void OnPaint(PaintEventArgs e)
        {
            long _paintStart = Stopwatch.GetTimestamp();
            try
            {
                var g = e.Graphics;
                Draw.Setup(g);
                g.Clear(_miniMode ? _theme.Card : _theme.Window);
                _hits.Clear();

                if (_miniMode) DrawMiniChrome(g);
                else DrawTitle(g);

                _scrollRect = new Rectangle(0, ContentTop, ClientSize.Width, ClientSize.Height - ContentTop);
                if (!_miniMode) DrawToolbar(g);
                if (!_miniMode) DrawSummaryCards(g);
                DrawProcessCards(g);
                DrawHint(g);
            }
            catch (Exception ex)
            {
                Diag.Log(ex, "OnPaint");
            }
        }

        private Rectangle _scrollRect;
        private Rectangle _miniCardRect;

        private void DrawTitle(Graphics g)
        {
            using (var b = new SolidBrush(_theme.Chrome)) g.FillRectangle(b, 0, 0, ClientSize.Width, _titleH);

            int logo = S(24);
            var lr = new Rectangle(_pad, (_titleH - logo) / 2, logo, logo);
            using (var path = Draw.Round(lr, logo / 2))
            using (var b = new LinearGradientBrush(lr, Color.FromArgb(255, 36, 52, 74), Color.FromArgb(255, 16, 22, 32), LinearGradientMode.ForwardDiagonal))
                g.FillPath(b, path);
            using (var pen = new Pen(_theme.Accent, Math.Max(1.6f, S(2))))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                var pts = new[]
                {
                    new PointF(lr.X + logo * 0.18f, lr.Y + logo * 0.60f),
                    new PointF(lr.X + logo * 0.38f, lr.Y + logo * 0.60f),
                    new PointF(lr.X + logo * 0.48f, lr.Y + logo * 0.30f),
                    new PointF(lr.X + logo * 0.60f, lr.Y + logo * 0.74f),
                    new PointF(lr.X + logo * 0.72f, lr.Y + logo * 0.48f),
                    new PointF(lr.X + logo * 0.84f, lr.Y + logo * 0.48f)
                };
                g.DrawLines(pen, pts);
            }

            int tx = _pad + logo + S(9);
            var titleSize = g.MeasureString("PeakScope", _fonts.H1);
            Draw.Text(g, "PeakScope", _fonts.H1, _theme.Text, tx, (_titleH - (int)titleSize.Height) / 2);
            Draw.Text(g, "实时资源排行", _fonts.Small, _theme.TextFaint, tx + (int)titleSize.Width + S(8), (_titleH - S(16)) / 2 + S(2));

            if (_sample != null && _seenGeneration >= 0)
            {
                string t = (_paused ? "已暂停 · " : "") + _sample.Time.ToString("HH:mm:ss") + "   " + _sample.ProcessCount + " 进程";
                Draw.Text(g, t, _fonts.Small, _theme.TextFaint,
                    new Rectangle(_pad, 0, ClientSize.Width - _pad * 2 - S(170), _titleH), Draw.RightMid);
            }

            using (var pen = new Pen(_theme.Border, 1f))
                g.DrawLine(pen, 0, _titleH - 1, ClientSize.Width, _titleH - 1);
        }

        private void DrawMiniChrome(Graphics g)
        {
            using (var b = new SolidBrush(_theme.Card)) g.FillRectangle(b, ClientRectangle);
            using (var pen = new Pen(_theme.Border, 1f))
                g.DrawLine(pen, 0, S(26), ClientSize.Width, S(26));
            int logo = S(13);
            var lr = new Rectangle(_pad, (S(26) - logo) / 2 + 1, logo, logo);
            using (var b = new SolidBrush(_theme.Accent)) g.FillEllipse(b, lr);
            Draw.Text(g, "PeakScope", _fonts.H3, _theme.Text, lr.Right + S(6), (S(26) - S(16)) / 2);
        }

        private void DrawToolbar(Graphics g)
        {
            using (var b = new SolidBrush(_theme.Chrome)) g.FillRectangle(b, 0, _titleH, ClientSize.Width, _toolbarH);
            using (var pen = new Pen(_theme.Border, 1f))
                g.DrawLine(pen, 0, _titleH + _toolbarH - 1, ClientSize.Width, _titleH + _toolbarH - 1);
        }

        // =================================================================== content layout
        private int SummaryColumns
        {
            get
            {
                int avail = ClientSize.Width - _pad * 2;
                int cols = (avail + _gap) / (S(250) + _gap);
                return Math.Max(2, Math.Min(3, cols));
            }
        }

        private int ProcColumns
        {
            get
            {
                if (_miniMode) return 1;
                int avail = ClientSize.Width - _pad * 2;
                return avail >= S(960) ? 2 : 1;
            }
        }

        private void LayoutContent()
        {
            if (_miniMode) { _contentH = 0; return; }
            int cols = ProcColumns;
            int cardW = (ClientSize.Width - _pad * 2 - _gap * (cols - 1)) / cols;
            int rows = (int)Math.Ceiling(_selected.Count / (double)cols);
            int rowH = _procHeadH + _procRowH * _topNValue + S(24);
            int contentW = _pad * 2 + cols * cardW + (cols - 1) * _gap;
            _contentH = _pad / 2 + rows * rowH + Math.Max(0, rows - 1) * _gap + _pad;
        }

        private bool NeedsScrollbar { get { return !_miniMode && _contentH > ClientSize.Height - ContentTop; } }

        // =================================================================== summary cards
        private void DrawSummaryCards(Graphics g)
        {
            int cols = SummaryColumns;
            int totalW = ClientSize.Width - _pad * 2;
            int cardW = (totalW - _gap * (cols - 1)) / cols;
            int cardH = (_cardsH - S(14) - S(8)) / 2;
            int y0 = _titleH + _toolbarH + S(8);

            for (int i = 0; i < Metrics.All.Count; i++)
            {
                var def = Metrics.All[i];
                int col = i % cols;
                int row = i / cols;
                var r = new Rectangle(_pad + col * (cardW + _gap), y0 + row * (cardH + S(8)), cardW, cardH);
                bool selected = _selected.Contains(def.Id);
                DrawSummaryCard(g, def, r, selected);
                _hits.Add(new HitRegion { Kind = HitKind.Summary, Id = def.Id, Bounds = r });
            }
        }

        private void DrawSummaryCard(Graphics g, MetricDef def, Rectangle r, bool selected)
        {
            bool hover = _hoverCard == def.Id;
            Color accent = _theme.ForMetric(def.Id);
            using (var path = Draw.Round(r, S(10)))
            {
                using (var b = new SolidBrush(hover ? _theme.Hover : _theme.Card)) g.FillPath(b, path);
                using (var p = new Pen(hover ? Color.FromArgb(120, accent) : _theme.Border, 1f)) g.DrawPath(p, path);
            }
            using (var b = new SolidBrush(accent))
                g.FillRectangle(b, r.X + S(10), r.Y + S(11), S(3), r.Height - S(22));

            int x = r.X + S(20);
            int w = r.Width - S(30);
            Draw.Text(g, def.Title, _fonts.H3, accent, new Rectangle(x, r.Y + S(7), w, S(16)), Draw.LeftMid);
            if (!selected)
                Draw.Text(g, "已隐藏 · 点击显示", _fonts.Tiny, _theme.TextFaint, new Rectangle(x, r.Y + S(7), w, S(16)), Draw.RightMid);

            string val = SummaryValue(def);
            Draw.Text(g, val, _fonts.Num, selected ? _theme.Text : _theme.TextDim, new Rectangle(x, r.Y + S(20), w, S(32)), Draw.LeftMid);
            Draw.Text(g, def.SystemSub(_sample), _fonts.Tiny, _theme.TextFaint, new Rectangle(x, r.Y + r.Height - S(21), w, S(15)), Draw.LeftMid);

            Sparkline sp;
            if (selected && _history.TryGetValue(def.Id, out sp) && sp.Count > 1)
            {
                int sw = Math.Min(S(92), (int)(r.Width * 0.34));
                int sh = r.Height - S(30);
                if (sh > S(14) && sw > S(20))
                {
                    var sr = new Rectangle(r.Right - sw - S(14), r.Y + S(18), sw, sh);
                    DrawSparkline(g, sr, sp, accent, 0.0);
                }
            }
        }

        private static void DrawSparkline(Graphics g, Rectangle r, Sparkline sp, Color accent, double minScale)
        {
            int n = sp.Count;
            if (n < 2 || r.Width < 8 || r.Height < 8) return;
            double max = Math.Max(sp.Max, minScale);
            if (max <= 0) max = 1;
            var pts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                float px = r.X + (float)i / (n - 1) * (r.Width - 1);
                float py = r.Bottom - (float)(sp[i] / max) * (r.Height - 2) - 1;
                pts[i] = new PointF(px, py);
            }
            var area = new PointF[n + 2];
            Array.Copy(pts, area, n);
            area[n] = new PointF(r.Right - 1, r.Bottom);
            area[n + 1] = new PointF(r.X, r.Bottom);
            using (var path = new GraphicsPath())
            {
                path.AddPolygon(area);
                using (var b = new LinearGradientBrush(new Rectangle(r.X, r.Y, Math.Max(2, r.Width), Math.Max(2, r.Height)),
                    Color.FromArgb(64, accent), Color.FromArgb(0, accent), LinearGradientMode.Vertical))
                    g.FillPath(b, path);
            }
            using (var pen = new Pen(Color.FromArgb(215, accent), Math.Max(1.1f, 1.4f)))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, pts);
            }
        }

        /// <summary>Big number with eased animation so values glide instead of jumping.</summary>
        private string SummaryValue(MetricDef def)
        {
            if (_sample == null || _selected == null) return def.SystemText(_sample);
            switch (def.Id)
            {
                case "cpu": return Fmt.Pct(_sample.Cpu, 0);
                case "gpu":
                    if (!_sample.GpuReady) return "—";
                    return Fmt.Pct(_sample.Gpu, 0);
                case "mem": return Fmt.Pct(_sample.MemoryPct, 0);
                case "disk":
                    return Fmt.BytesPerSec(_sample.Disk);
                case "net":
                    if (_sample.NetCountersReady) return Fmt.Speed(_sample.NetDown + _sample.NetUp);
                    return def.SystemText(_sample);
                case "power":
                    return Fmt.Pct(_sample.Power, 0);
            }
            return def.SystemText(_sample);
        }

        private string RowValueText(MetricDef def, ProcSample p)
        {
            switch (def.Id)
            {
                case "cpu": return Fmt.Pct(p.Cpu, 1);
                case "gpu":
                    {
                        double v = p.Gpu;
                        return v > 0 ? Fmt.Pct(v, 1) : "—";
                    }
                case "mem": return Fmt.Bytes(p.Memory, 1);
                case "disk":
                    {
                        double v = p.Disk;
                        return v >= 1024 ? Fmt.Speed(v) : (v > 0 ? ((long)v) + " B/s" : "—");
                    }
                case "net": return Metrics.NetText(p);
                case "power":
                    {
                        double v = p.Power;
                        return v >= 0.05 ? Fmt.Pct(v, 1) : "—";
                    }
            }
            return def.ProcText(p);
        }

        private double RowWeight(MetricDef def, ProcSample p)
        {
            switch (def.Id)
            {
                case "cpu": return p.Cpu;
                case "gpu": return p.Gpu;
                case "mem": return p.Memory;
                case "disk": return p.Disk;
                case "net": return p.Net;
                case "power": return p.Power;
            }
            return def.ProcValue(p);
        }

        // =================================================================== process cards
        private void DrawProcessCards(Graphics g)
        {
            if (_miniMode)
            {
                _miniCardRect = new Rectangle(_pad / 2, S(26), ClientSize.Width - _pad, ClientSize.Height - S(26) - _pad / 2);
                string id = _selected.Count > 0 ? _selected[0] : "cpu";
                var md = Metrics.Get(id);
                if (md != null) DrawProcessCard(g, md, _miniCardRect);
                return;
            }

            var clip = new Rectangle(0, ContentTop, ClientSize.Width, ClientSize.Height - ContentTop);
            var old = g.Clip;
            g.SetClip(clip);
            try
            {
                int cols = ProcColumns;
                int totalW = ClientSize.Width - _pad * 2 - (NeedsScrollbar ? S(6) : 0);
                int cardW = (totalW - _gap * (cols - 1)) / cols;
                int cardH = _procHeadH + _procRowH * _topNValue + S(24);
                int top = ContentTop + _pad / 2 - _scroll;

                for (int i = 0; i < _selected.Count; i++)
                {
                    var def = Metrics.Get(_selected[i]);
                    if (def == null) continue;
                    int col = i % cols;
                    int row = i / cols;
                    var r = new Rectangle(_pad + col * (cardW + _gap), top + row * (cardH + _gap), cardW, cardH);
                    if (r.Bottom < clip.Top - S(30) || r.Top > clip.Bottom + S(30)) continue;
                    DrawProcessCard(g, def, r);
                }
            }
            finally { g.Clip = old; }

            DrawScrollbar(g, clip);
        }

        private void DrawScrollbar(Graphics g, Rectangle clip)
        {
            if (!NeedsScrollbar) return;
            int barW = S(5);
            int trackTop = clip.Top + S(6);
            int trackH = clip.Height - S(12);
            if (trackH <= 20) return;
            int maxScroll = Math.Max(1, _contentH - clip.Height);
            int thumbH = Math.Max(S(30), (int)((double)clip.Height / _contentH * trackH));
            int thumbY = trackTop + (int)((double)_scroll / maxScroll * (trackH - thumbH));
            var track = new Rectangle(ClientSize.Width - _pad / 2 - barW, thumbY, barW, thumbH);
            Draw.FillRound(g, track, barW / 2, Color.FromArgb(95, _theme.TextFaint));
        }

        private void DrawProcessCard(Graphics g, MetricDef def, Rectangle r)
        {
            Color accent = _theme.ForMetric(def.Id);
            using (var b = new SolidBrush(_theme.Card)) g.FillRectangle(b, r);
            using (var pen = new Pen(_theme.Border, 1f)) g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            using (var b = new SolidBrush(accent)) g.FillRectangle(b, r.X, r.Y + S(10), S(3), S(22));

            int x = r.X + S(14);
            int top = r.Y + S(8);
            int rightW = Math.Min(S(150), (int)(r.Width * 0.38));

            var titleRect = new Rectangle(x, top, Math.Max(S(60), r.Width - S(76) - rightW), S(17));
            Draw.Text(g, def.Title, _fonts.H3, accent, titleRect, Draw.LeftMid);
            Draw.Text(g, def.Hint, _fonts.Tiny, _theme.TextFaint,
                new Rectangle(titleRect.Right + S(6), top, S(130), S(17)), Draw.LeftMid);

            var info = new Rectangle(r.Right - S(24), top + S(1), S(16), S(16));
            using (var p = new Pen(_theme.TextFaint, 1f)) g.DrawEllipse(p, info);
            Draw.Text(g, "?", _fonts.Tiny, _theme.TextFaint, info, Draw.CenterMid);
            _hits.Add(new HitRegion { Kind = HitKind.Explain, Id = def.Id, Bounds = info });

            string big = SummaryValue(def);
            Draw.Text(g, big, _fonts.NumSmall, _theme.Text,
                new Rectangle(x, top + S(15), Math.Max(S(80), r.Width - S(30) - rightW), S(32)), Draw.LeftMid);
            Draw.Text(g, def.SystemSub(_sample), _fonts.Tiny, _theme.TextFaint,
                new Rectangle(x, top + S(46), Math.Max(S(80), r.Width - S(30) - rightW), S(14)), Draw.LeftMid);

            Sparkline sp;
            if (rightW > S(50) && _history.TryGetValue(def.Id, out sp) && sp.Count > 1)
            {
                var sr = new Rectangle(r.Right - rightW - S(12), top + S(8), rightW, S(50));
                DrawSparkline(g, sr, sp, accent, def.Id == "disk" || def.Id == "net" ? 16 * 1024.0 : 0.0);
            }

            int rowTop = r.Y + _procHeadH;
            var list = TopProcesses(def, _topNValue);
            for (int i = 0; i < list.Count; i++)
            {
                var rowRect = new Rectangle(r.X + S(6), rowTop + i * _procRowH, r.Width - S(12), _procRowH - 2);
                DrawRow(g, def, list[i], i, rowRect, list);
            }
            if (list.Count == 0)
            {
                string empty = def.Id == "gpu" && !_sample.GpuReady ? "此系统未提供 GPU 计数器" : (def.Id == "net" ? "当前离线，暂无网络活动" : "暂无活跃进程，等待下次采样…");
                Draw.Text(g, empty, _fonts.Small, _theme.TextFaint,
                    new Rectangle(x, rowTop, r.Width - S(28), _procRowH * 2), Draw.LeftMid);
            }

            string foot = "";
            if (def.Id == "disk") foot = "合计 " + Fmt.BytesPerSec(_sample.Disk);
            else if (def.Id == "net") foot = _sample.NetCountersReady ? ("↓ " + Fmt.Speed(_sample.NetDown) + "  ↑ " + Fmt.Speed(_sample.NetUp)) : "系统网络计数器不可用";
            else if (def.Id == "power") foot = "按 CPU / GPU / 内存 / 磁盘加权估算";
            else if (def.Id == "mem") foot = "已用 " + Fmt.Bytes(_sample.MemoryUsed, 1) + " / " + Fmt.Bytes(_sample.MemoryTotal, 1);
            else if (def.Id == "cpu") foot = "100% = 占满全部 " + Environment.ProcessorCount + " 个逻辑核心";
            else if (def.Id == "gpu") foot = _sample.GpuReady ? ("GPU 引擎 " + _sample.EngineCount + " 个 · 按引擎类型归一") : "GPU 计数器不可用";
            if (foot.Length > 0)
                Draw.Text(g, foot, _fonts.Tiny, _theme.TextFaint, new Rectangle(x, r.Bottom - S(18), r.Width - S(28), S(13)), Draw.LeftMid);
        }

        private void DrawRow(Graphics g, MetricDef def, ProcSample p, int rank, Rectangle r, List<ProcSample> siblings)
        {
            if (p == null) return;
            Color accent = _theme.ForMetric(def.Id);
            string key = def.Id + "#" + rank;
            bool hover = _hoverRowKey == key;
            bool selected = _selectedRowKey == key;
            if (selected)
            {
                Draw.FillRound(g, r, S(5), Color.FromArgb(34, accent));
                Draw.StrokeRound(g, r, S(5), Color.FromArgb(90, accent), 1f);
            }
            else if (hover)
            {
                Draw.FillRound(g, r, S(5), _theme.Hover);
            }

            Draw.Text(g, (rank + 1).ToString(CultureInfo.InvariantCulture), _fonts.Tiny,
                selected ? accent : _theme.TextFaint, new Rectangle(r.X + S(4), r.Y, S(14), r.Height), Draw.CenterMid);

            string text = RowValueText(def, p);
            var size = g.MeasureString(text, _fonts.H3);
            int valW = (int)size.Width + S(4);
            var valRect = new Rectangle(r.Right - valW - S(4), r.Y, valW, r.Height);
            Draw.Text(g, text, _fonts.H3, _theme.Text, valRect, Draw.RightMid);

            string label = p.DisplayName;
            if (p.Instances > 1) label += " ×" + p.Instances;
            string tag = " #" + p.Pid;
            var nameRect = new Rectangle(r.X + S(20), r.Y, r.Width - S(20) - valW - S(10), r.Height);
            Draw.Text(g, label + tag, _fonts.Small, _theme.Text, nameRect, Draw.LeftMid);

            double weight = RowWeight(def, p);
            double max = 0;
            for (int i = 0; i < siblings.Count; i++)
            {
                double wv = RowWeight(def, siblings[i]);
                if (wv > max) max = wv;
            }
            if (max <= 0) max = 1;
            double frac = Math.Max(0, Math.Min(1, weight / max));
            int barY = r.Bottom - S(4);
            int barX = r.X + S(20);
            int barW = r.Width - S(26);
            using (var b = new SolidBrush(Color.FromArgb(34, accent)))
                g.FillRectangle(b, barX, barY, barW, Math.Max(1, S(2)));
            using (var b = new SolidBrush(Color.FromArgb(selected ? 245 : 195, accent)))
                g.FillRectangle(b, barX, barY, (int)(barW * frac), Math.Max(1, S(2)));
        }

        // =================================================================== ranking
        private readonly Dictionary<string, List<ProcSample>> _topCache = new Dictionary<string, List<ProcSample>>();
        private long _topCacheGeneration = -1;

        private List<ProcSample> TopProcesses(MetricDef def, int count)
        {
            if (_topCacheGeneration != _seenGeneration)
            {
                _topCache.Clear();
                _topCacheGeneration = _seenGeneration;
                foreach (var m in Metrics.All)
                {
                    var arr = new List<ProcSample>(_sample.Processes);
                    var md = m;
                    arr.Sort(delegate (ProcSample a, ProcSample b)
                    {
                        int c = md.ProcValue(b).CompareTo(md.ProcValue(a));
                        return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    });
                    _topCache[m.Id] = arr;
                }
            }
            List<ProcSample> src;
            if (!_topCache.TryGetValue(def.Id, out src)) return new List<ProcSample>();
            var result = new List<ProcSample>(count);
            foreach (var p in src)
            {
                if (def.ProcValue(p) > 0.0001)
                {
                    result.Add(p);
                    if (result.Count >= count) break;
                }
            }
            return result;
        }

        // =================================================================== hint / explain
        private void DrawHint(Graphics g)
        {
            if (_hint.Length > 0 && DateTime.Now < _hintUntil)
            {
                var size = g.MeasureString(_hint, _fonts.Small);
                var hr = new Rectangle(ClientSize.Width - (int)size.Width - S(40), ClientSize.Height - S(38), (int)size.Width + S(26), S(24));
                Draw.FillRound(g, hr, S(12), _theme.Bubble);
                Draw.StrokeRound(g, hr, S(12), _theme.Border, 1f);
                Draw.Text(g, _hint, _fonts.Small, _theme.BubbleText, hr, Draw.CenterMid);
            }

            if (!_explainOpen || _explainId == null) return;
            var def = Metrics.Get(_explainId);
            if (def == null) return;
            string title = def.Title + " · 统计口径";
            string body = def.Explain;
            int w = Math.Min(S(430), ClientSize.Width - S(30));
            int textW = w - S(28);
            var measured = TextRenderer.MeasureText(body, _fonts.Small, new Size(textW, 2000), TextFormatFlags.WordBreak);
            int h = measured.Height + S(54);
            int x = Math.Max(S(10), Math.Min(ClientSize.Width - w - S(10), _pad));
            int y = Math.Min(ClientSize.Height - h - S(10), ContentTop + S(6));
            var r = new Rectangle(x, y, w, h);
            using (var b = new SolidBrush(Color.FromArgb(55, 0, 0, 0))) g.FillRectangle(b, r.X + 3, r.Y + 4, r.Width, r.Height);
            Draw.FillRound(g, r, S(10), _theme.Bubble);
            Draw.StrokeRound(g, r, S(10), Color.FromArgb(160, _theme.ForMetric(def.Id)), 1f);
            Draw.Text(g, title, _fonts.H3, _theme.ForMetric(def.Id), new Rectangle(r.X + S(14), r.Y + S(10), r.Width - S(28), S(18)), Draw.LeftMid);
            using (var sf = new StringFormat(StringFormat.GenericTypographic))
            {
                sf.Trimming = StringTrimming.EllipsisWord;
                using (var b = new SolidBrush(_theme.BubbleText))
                    g.DrawString(body, _fonts.Small, b, new RectangleF(r.X + S(14), r.Y + S(32), textW, h - S(42)), sf);
            }
        }

        // =================================================================== hit testing
        private HitRegion HitTest(Point p)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
                if (_hits[i].Bounds.Contains(p)) return _hits[i];
            return null;
        }

        // =================================================================== timers
        // =================================================================== animation
        private void PushHistory(SystemSample s)
        {
            PushHistoryCore(s);
        }

        private void PushHistoryCore(SystemSample s)
        {
            AddHistory("cpu", s.Cpu);
            AddHistory("gpu", s.Gpu);
            AddHistory("mem", s.MemoryPct);
            AddHistory("disk", s.Disk);
            AddHistory("net", s.NetCountersReady ? s.NetDown + s.NetUp : s.NetProcSum);
            AddHistory("power", s.Power);
            Metrics.NetText = s.NetExact
                ? (Func<ProcSample, string>)(p => p.Net >= 512 ? Fmt.Speed(p.Net) : (p.Net > 0 ? ((long)p.Net) + " B/s" : "—"))
                : (Func<ProcSample, string>)(p => p.NetConns > 0 ? (p.NetConns + " 连接") : "—");
        }

        private void AddHistory(string id, double v)
        {
            Sparkline sp;
            if (!_history.TryGetValue(id, out sp)) { sp = new Sparkline(60); _history[id] = sp; }
            sp.Add(v);
        }

        private void OnUiTick(object sender, EventArgs e)
        {
            long gen = _sampler.Generation;
            if (gen != _seenGeneration)
            {
                _seenGeneration = gen;
                var next = _sampler.Latest;
                if (next != null)
                {
                    _sample = next;
                    PushHistory(next);
                    PushAnimTargets(next);
                }
                _dirty = true;
            }
            if (_hintUntil > DateTime.MinValue && DateTime.Now > _hintUntil && _hint.Length > 0) { _hint = ""; _dirty = true; }
            // Data-driven refresh only: repaint when a new snapshot arrives (keeps idle CPU near zero).
            // Repaint at most ~4 fps even if a child control pokes the parent.
            if (_dirty && (Stopwatch.GetTimestamp() - _lastPaintAt) * 1000 / Stopwatch.Frequency >= 240)
            {
                _dirty = false;
                Invalidate();
                _lastPaintAt = Stopwatch.GetTimestamp();
            }
        }

        private void PushAnimTargets(SystemSample s)
        {
            SetTarget("cpu", s.Cpu);
            SetTarget("gpu", s.Gpu);
            SetTarget("mem", s.MemoryPct);
            SetTarget("disk", s.Disk);
            SetTarget("net", s.NetCountersReady ? s.NetDown + s.NetUp : s.NetProcSum);
            SetTarget("power", s.Power);
            foreach (var ps in s.Processes)
            {
                SetTarget("r:cpu:" + ps.Name, ps.Cpu);
                SetTarget("r:gpu:" + ps.Name, ps.Gpu);
                SetTarget("r:mem:" + ps.Name, ps.Memory);
                SetTarget("r:disk:" + ps.Name, ps.Disk);
                SetTarget("r:net:" + ps.Name, ps.Net);
                SetTarget("r:power:" + ps.Name, ps.Power);
            }
            if (_anim.Count > 4000)
            {
                var keep = new HashSet<string>(StringComparer.Ordinal);
                foreach (var ps in s.Processes)
                    foreach (var m in Metrics.All) keep.Add("r:" + m.Id + ":" + ps.Name);
                foreach (var k in new List<string>(_anim.Keys)) if (!keep.Contains(k)) _anim.Remove(k);
                foreach (var k in new List<string>(_animTarget.Keys)) if (!keep.Contains(k)) _animTarget.Remove(k);
            }
        }

        private void SetTarget(string key, double v)
        {
            _animTarget[key] = v;
            if (!_anim.ContainsKey(key)) _anim[key] = v;
        }

        private bool AnimateStep()
        {
            if (_animTarget.Count == 0) return false;
            bool changed = false;
            foreach (var kv in _animTarget)
            {
                double cur;
                if (!_anim.TryGetValue(kv.Key, out cur)) { _anim[kv.Key] = kv.Value; changed = true; continue; }
                double d = kv.Value - cur;
                if (Math.Abs(d) <= 0.0015 * Math.Max(1.0, Math.Abs(kv.Value)))
                {
                    if (cur != kv.Value) { _anim[kv.Key] = kv.Value; changed = true; }
                    continue;
                }
                _anim[kv.Key] = cur + d * 0.30;
                changed = true;
            }
            return changed;
        }

        private double AnimValue(string key, double fallback)
        {
            double v;
            return _anim.TryGetValue(key, out v) ? v : fallback;
        }
        // =================================================================== persistence
        private System.Windows.Forms.Timer _saveTimer;

        private void SaveSettingsSoon()
        {
            if (_saveTimer == null)
            {
                _saveTimer = new System.Windows.Forms.Timer();
                _saveTimer.Interval = 700;
                _saveTimer.Tick += delegate
                {
                    _saveTimer.Stop();
                    PersistSettings();
                };
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void PersistSettings()
        {
            try
            {
                _settings.SelectedMetrics = new List<string>(_selected);
                _settings.TopN = _topNValue;
                _settings.IntervalMs = _intervalMs;
                _settings.AlwaysOnTop = TopMost;
                _settings.Dark = _theme.Dark;
                if (!_miniMode)
                {
                    _settings.WindowX = Bounds.X;
                    _settings.WindowY = Bounds.Y;
                    _settings.WindowW = Bounds.Width;
                    _settings.WindowH = Bounds.Height;
                }
                _settings.Save();
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            try { PersistSettings(); } catch { }
            try { _uiTimer.Stop(); } catch { }
            try { if (_saveTimer != null) _saveTimer.Stop(); } catch { }
            try { if (_sampler != null) _sampler.Dispose(); } catch { }
            if (_fonts != null) _fonts.Dispose();
            base.OnFormClosing(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Control && e.KeyCode == Keys.P) { TogglePause(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.M) { ToggleMini(); e.Handled = true; }
            else if (e.KeyCode == Keys.Escape)
            {
                if (_explainOpen) { _explainOpen = false; _dirty = true; }
                else if (_miniMode) ToggleMini();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.D3) SetTopN(3);
            else if (e.KeyCode == Keys.D4) SetTopN(4);
            else if (e.KeyCode == Keys.D5) SetTopN(5);
            else if (e.KeyCode == Keys.PageDown) ScrollBy(S(120));
            else if (e.KeyCode == Keys.PageUp) ScrollBy(-S(120));
        }
    }

    internal static class NativeWindowMethods
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public static void StartDrag(Form f)
        {
            try
            {
                ReleaseCapture();
                SendMessage(f.Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
            }
            catch { }
        }
    }
}
