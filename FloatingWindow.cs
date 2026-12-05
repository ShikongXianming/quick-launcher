// ============================================================================
//  FloatingWindow.cs —— Apple Liquid Glass 隐藏背景（悬浮桌面）模式
//
//  核心设计（对标 macOS / visionOS Liquid Glass）：
//  * 全窗体采用 Win32 Per-Pixel Alpha Layered Window（UpdateLayeredWindow + 32bppPArgb）
//  * 全程无窗口背景、无图标卡片框：仅将连续圆角（Squircle）大图标与柔和底部投影悬浮于桌面
//  * 悬停时二阶阻尼弹簧抬升放大 + 主色微光 + 图标表面液态玻璃折射扫光，绝无方框
//  * 仅在聚焦启动器并按下空格时，顶部弹簧浮现悬浮液态玻璃 Spotlight 搜索胶囊与右上角 Dock 导航栏
//  * 失去焦点或再次按空格（搜索为空）/ Esc 时，顶栏平滑收起，桌面只留悬浮图标
// ============================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace QuickLaunch
{
    internal sealed class FloatingWindow : Form, IFxTick
    {
        // -------------------------------------------------------- Win32 Layered ---
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        private const int WS_EX_LAYERED = 0x00080000;
        private const int ULW_ALPHA = 0x00000002;
        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;

        private const int WM_NCHITTEST = 0x0084;
        private const int HTCLIENT = 1;
        private const int HTLEFT = 10;
        private const int HTRIGHT = 11;
        private const int HTTOP = 12;
        private const int HTTOPLEFT = 13;
        private const int HTTOPRIGHT = 14;
        private const int HTBOTTOM = 15;
        private const int HTBOTTOMLEFT = 16;
        private const int HTBOTTOMRIGHT = 17;

        // -------------------------------------------------------- 数据结构 ---
        private sealed class CellFx
        {
            public Anim Hover = new Anim(0f);
            public Spring Lift = new Spring(0f, 360f, 23f);
            public Spring IconScale = new Spring(1f, 360f, 22f);
            public Ripple Ripple = new Ripple();
        }

        internal sealed class DockEntry
        {
            public string Glyph = "";
            public string Tip = "";
            public bool Active;
            public EventHandler Click;
            public Spring Scale = new Spring(1f, 460f, 26f);
            public Spring Glow = new Spring(0f, 420f, 25f);
            public Ripple Ripple = new Ripple();
        }

        // 无缝内嵌于液态玻璃 Spotlight 胶囊的原生 IME 文本输入窗
        private sealed class SearchInputHost : Form
        {
            private readonly TextBox _box = new TextBox();
            private readonly FloatingWindow _host;
            private bool _suppressNotify;

            public event EventHandler TextValueChanged;

            public SearchInputHost(FloatingWindow host)
            {
                _host = host;
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                KeyPreview = true;

                _box.BorderStyle = BorderStyle.None;
                _box.Dock = DockStyle.Fill;
                _box.TextChanged += delegate
                {
                    if (_suppressNotify) return;
                    if (TextValueChanged != null) TextValueChanged(this, EventArgs.Empty);
                };
                _box.GotFocus += delegate { _host.OnSearchFocusChanged(true); };
                _box.LostFocus += delegate { _host.OnSearchFocusChanged(false); };
                _box.KeyDown += OnBoxKeyDown;
                Controls.Add(_box);
                ApplyThemeColors();
            }

            public string Value
            {
                get { return _box.Text; }
                set
                {
                    string nv = value ?? "";
                    if (_box.Text == nv) return;
                    _suppressNotify = true;
                    try { _box.Text = nv; _box.SelectionStart = nv.Length; }
                    finally { _suppressNotify = false; }
                }
            }

            public int TextLength { get { return _box.TextLength; } }
            public int PreferredHeight { get { return Math.Max(Tok.Px(18), _box.PreferredHeight); } }

            public void ApplyThemeColors()
            {
                Color bg = FloatingWindow.SearchPillCoreColor();
                BackColor = bg;
                _box.BackColor = bg;
                _box.ForeColor = Tok.P.TextPrimary;
                _box.Font = Tok.FBody;
            }

            public void SetCue(string cue)
            {
                try { Native.SendMessage(_box.Handle, Native.EM_SETCUEBANNER, (IntPtr)1, cue); } catch { }
            }

            public void FocusBox()
            {
                try
                {
                    _box.Focus();
                    _box.SelectionStart = _box.TextLength;
                }
                catch { }
            }

            public void AppendChar(char ch)
            {
                try
                {
                    _box.Focus();
                    _box.SelectedText = ch.ToString();
                }
                catch { }
            }

            public void ClearBox()
            {
                _box.Clear();
                FocusBox();
            }

            private void OnBoxKeyDown(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Space && _box.TextLength == 0 && !e.Control && !e.Alt && !e.Shift)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    _host.SetHudOpen(false, true);
                    return;
                }
                if (_host.HandleKeyCommand(e, _box.TextLength > 0))
                {
                    e.Handled = true;
                    if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Escape)
                        e.SuppressKeyPress = true;
                }
            }

            protected override void OnDeactivate(EventArgs e)
            {
                base.OnDeactivate(e);
                _host.ScheduleFocusCheck();
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.Style = unchecked((int)0x80000000); // WS_POPUP：无系统最小高度限制，精确贴合胶囊内部
                    cp.ExStyle |= 0x00000080;              // WS_EX_TOOLWINDOW：不出现在 Alt+Tab
                    return cp;
                }
            }

            protected override bool ShowWithoutActivation { get { return false; } }
        }

        // -------------------------------------------------------- 字段 ---
        private readonly MainForm _main;
        private readonly Config _cfg;
        private readonly ToolTip _tips = new ToolTip();

        private Bitmap _canvas;
        private bool _fxRegistered;
        private bool _dirty = true;
        private bool _hidingToTray;

        private readonly Anim _winFade = new Anim(1f);

        // HUD（空格呼出：搜索胶囊 + 右上角液态玻璃 Dock）
        private bool _hudOpen;
        private bool _pendingSearchFocus;
        private readonly Anim _hudFade = new Anim(0f);
        private readonly Spring _hudSlide = new Spring(0f, 520f, 46f);
        private readonly Anim _searchHover = new Anim(0f);
        private readonly Anim _searchFocus = new Anim(0f);
        private readonly Anim _clearHover = new Anim(0f);
        private SearchInputHost _searchHost;
        private string _searchText = "";
        private const string CueText = "搜索：中文 / 拼音首字母";

        // 图标透明度与亮度分析缓存（用于自适应 Apple 液态玻璃图标底座，彻底解决复杂壁纸下透明图标难辨识问题）
        private struct IconVisualInfo
        {
            public bool TransparentBg;
            public float AvgLuma;
        }
        private readonly Dictionary<Bitmap, IconVisualInfo> _iconInfoCache = new Dictionary<Bitmap, IconVisualInfo>();
        private Font _labelBoldFont;

        // 悬浮液态玻璃 Dock 状态
        private readonly List<DockEntry> _dockItems = new List<DockEntry>();
        private readonly Spring _lensX = new Spring(0f, 360f, 25f);
        private readonly Spring _lensW = new Spring(34f, 380f, 26f);
        private readonly Anim _dockPresence = new Anim(0f);
        private int _dockHover = -1;
        private int _dockPress = -1;
        private int _lastTipIdx = -1;
        private bool _ptrInDock;

        // 悬浮 Toast 胶囊
        private string _toastText = "";
        private readonly Anim _toastFade = new Anim(0f);
        private System.Windows.Forms.Timer _toastTimer;
        private string _statusCountText = "";

        // 图标网格数据与弹簧动效
        private List<AppItem> _items = new List<AppItem>();
        private readonly List<CellFx> _fx = new List<CellFx>();
        private int _iconSize = Tok.Px(56);
        private bool _showLabels = true;
        private Font _labelFont;
        private int _labelH;
        private int _tw, _th, _pad, _gap, _cols = 1;
        private int _gapLogical = 10;
        private bool _autoCols = true;
        private int _fixedCols = 7;

        private readonly Spring _scroll = new Spring(0f, 260f, 28f);
        private float _scrollTarget;
        private readonly Anim _bar = new Anim(0f);

        private int _hover = -1, _press = -1, _selected = -1;
        private PointF _ptr;
        private bool _hasPtr;
        private bool _kbdNav;

        // 空白处拖动移动窗口
        private bool _draggingWin;
        private Point _dragDownScreen;
        private Point _dragStartLoc;
        private bool _dragMoved;

        // 空状态文案
        public string EmptyTitle = "还没有任何项目";
        public string EmptyHint = "按空格打开工具栏添加，或直接将文件拖到此处";
        public string EmptyGlyph = "\uE71D";

        public event EventHandler<string> SearchTextChanged;
        public event EventHandler ActivateItem;
        public event EventHandler ItemContextMenuRequested;
        public event EventHandler BlankContextMenuRequested;
        public event EventHandler WindowGeometryChanged;

        // -------------------------------------------------------- 构造 ---
        public FloatingWindow(MainForm main, Config cfg)
        {
            _main = main;
            _cfg = cfg;

            Text = "快捷启动器";
            try { Icon = main.Icon; } catch { }
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            AllowDrop = true;
            MinimumSize = new Size(Tok.Px(540), Tok.Px(360));

            _tips.AutoPopDelay = 6000;
            _tips.InitialDelay = 380;

            _searchHost = new SearchInputHost(this);
            _searchHost.TextValueChanged += delegate
            {
                _searchText = _searchHost.Value;
                if (SearchTextChanged != null) SearchTextChanged(this, _searchText);
                MarkDirty();
            };

            DragEnter += delegate(object s, DragEventArgs e)
            {
                e.Effect = e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)
                    ? DragDropEffects.Copy : DragDropEffects.None;
            };
            DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) _main.AddDroppedPaths(files);
            };
            ResizeEnd += delegate
            {
                if (WindowGeometryChanged != null) WindowGeometryChanged(this, EventArgs.Empty);
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED;
                return cp;
            }
        }

        // -------------------------------------------------------- 外部接口 ---
        public bool IsHudOpen { get { return _hudOpen; } }
        public bool IsSearchInputFocused { get { return _searchHost != null && !_searchHost.IsDisposed && _searchHost.Visible && _searchHost.ContainsFocus; } }
        public int SelectedIndex { get { return _selected; } }
        public AppItem SelectedItem { get { return (_selected >= 0 && _selected < _items.Count) ? _items[_selected] : null; } }
        public string SearchText { get { return _searchText; } }

        public int AddDockItem(string glyph, string tip, EventHandler onClick)
        {
            DockEntry e = new DockEntry();
            e.Glyph = glyph ?? "";
            e.Tip = tip ?? "";
            e.Click = onClick;
            _dockItems.Add(e);
            MarkDirty();
            return _dockItems.Count - 1;
        }

        public void UpdateDockItem(int index, string glyph, bool active, string tip)
        {
            if (index < 0 || index >= _dockItems.Count) return;
            DockEntry it = _dockItems[index];
            if (glyph != null) it.Glyph = glyph;
            it.Active = active;
            if (tip != null) it.Tip = tip;
            if (index == _dockHover && _ptrInDock) _tips.SetToolTip(this, it.Tip);
            MarkDirty();
        }

        public Rectangle DockItemScreenRect(int index)
        {
            Rectangle dockR = DockRect();
            Rectangle r = DockItemRect(dockR, index);
            return RectangleToScreen(r);
        }

        public void SetSearchTextSilent(string text)
        {
            _searchText = text ?? "";
            if (_searchHost != null && !_searchHost.IsDisposed) _searchHost.Value = _searchText;
            MarkDirty();
        }

        public void SetStatusCount(string text)
        {
            _statusCountText = text ?? "";
            MarkDirty();
        }

        public void ShowToast(string text)
        {
            _toastText = text ?? "";
            if (_toastText.Length == 0)
            {
                _toastFade.To(0f, 180, Ease.Standard);
                MarkDirty();
                return;
            }
            _toastFade.To(1f, 150, Ease.Pop);
            if (_toastTimer == null)
            {
                _toastTimer = new System.Windows.Forms.Timer();
                _toastTimer.Interval = 2800;
                _toastTimer.Tick += delegate
                {
                    _toastTimer.Stop();
                    _toastFade.To(0f, 220, Ease.Standard);
                    MarkDirty();
                };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
            MarkDirty();
        }

        public void SetItems(List<AppItem> items, int iconSize, bool showLabels, int gapLogical, bool autoColumns, int fixedColumns)
        {
            _items = items ?? new List<AppItem>();
            _iconInfoCache.Clear();
            _fx.Clear();
            for (int i = 0; i < _items.Count; i++) _fx.Add(new CellFx());

            _iconSize = Math.Max(Tok.Px(24), iconSize);
            _showLabels = showLabels;
            _gapLogical = gapLogical;
            _autoCols = autoColumns;
            _fixedCols = fixedColumns;
            _hover = -1;
            _press = -1;

            RecalcGrid();
            RelayoutGrid();
            if (_selected >= _items.Count) _selected = _items.Count - 1;
            MarkDirty();
        }

        public void SetLayout(int gapLogical, bool autoColumns, int fixedColumns, bool showLabels)
        {
            _gapLogical = gapLogical;
            _autoCols = autoColumns;
            _fixedCols = fixedColumns;
            _showLabels = showLabels;
            RecalcGrid();
            RelayoutGrid();
            MarkDirty();
        }

        public void SelectFirst()
        {
            _kbdNav = false;
            SetSelected(_items.Count > 0 ? 0 : -1);
            EnsureVisible(_selected);
        }

        public void SetSelected(int index)
        {
            if (index < -1 || index >= _items.Count) return;
            if (_selected == index) return;
            _selected = index;
            MarkDirty();
        }

        public void MoveSelection(int dx, int dy)
        {
            if (_items.Count == 0) return;
            _kbdNav = true;
            if (_selected < 0) { SetSelected(0); EnsureVisible(0); return; }
            int col = _selected % _cols, row = _selected / _cols;
            col += dx; row += dy;
            if (col < 0) col = 0;
            if (col > _cols - 1) col = _cols - 1;
            if (row < 0) row = 0;
            int idx = row * _cols + col;
            if (idx >= _items.Count) idx = _items.Count - 1;
            SetSelected(idx);
            EnsureVisible(idx);
        }

        public void ApplyTheme()
        {
            if (_searchHost != null && !_searchHost.IsDisposed)
            {
                _searchHost.ApplyThemeColors();
                _searchHost.SetCue(CueText);
            }
            RecalcGrid();
            MarkDirty();
        }

        public void RefreshView()
        {
            MarkDirty();
        }

        // -------------------------------------------------------- 显隐与 HUD ---
        public void ShowFloating(bool fadeIn)
        {
            _hidingToTray = false;
            if (!_fxRegistered) { Fx.Register(this); _fxRegistered = true; }
            // 每次呼出时先保持纯悬浮图标状态（按空格再呼出搜索与导航栏）
            if (!Visible) SetHudOpen(false, false);

            if (!Visible)
            {
                _winFade.Jump(fadeIn && !Fx.ReducedMotion ? 0.12f : 1f);
                Show();
                WindowState = FormWindowState.Normal;
                RenderAndPresent();
                if (fadeIn && !Fx.ReducedMotion) _winFade.To(1f, 150, Ease.Pop);
            }
            else
            {
                WindowState = FormWindowState.Normal;
                _winFade.To(1f, 120, Ease.Pop);
                MarkDirty();
            }
            Native.SetForegroundWindow(Handle);
            Activate();
        }

        public void HideFloating(bool animate)
        {
            SetHudOpen(false, false);
            if (!Visible) return;
            if (!animate || Fx.ReducedMotion)
            {
                _hidingToTray = false;
                Hide();
                return;
            }
            _hidingToTray = true;
            _winFade.To(0f, 110, Ease.Standard);
            MarkDirty();
        }

        public void SetHudOpen(bool open, bool focusTarget)
        {
            if (_hudOpen == open)
            {
                if (open && focusTarget)
                {
                    _pendingSearchFocus = true;
                    if (IsHudSettled()) ActivateSearchHost(true);
                }
                return;
            }
            _hudOpen = open;
            if (open)
            {
                _pendingSearchFocus = focusTarget;
                // 动画过渡期间先由单张分层位图原子绘制搜索框与文字，确保零错位、零闪烁；到位后无缝接管原生 IME 输入框
                HideSearchHost();
                _hudFade.To(1f, 140, Ease.Pop);
                _hudSlide.To(1f, true);
                if (focusTarget) _searchFocus.To(1f, 150, Ease.Pop);
                if (IsHudSettled()) ActivateSearchHost(focusTarget);
            }
            else
            {
                _pendingSearchFocus = false;
                _dockHover = -1;
                _dockPress = -1;
                _ptrInDock = false;
                _dockPresence.To(0f, 120, Ease.Standard);
                UpdateDockTargets();
                _searchFocus.To(0f, 120, Ease.Standard);
                _hudFade.To(0f, 130, Ease.Standard);
                _hudSlide.To(0f, true);
                HideSearchHost();
                if (focusTarget && Visible)
                {
                    try { Native.SetForegroundWindow(Handle); Activate(); } catch { }
                }
            }
            MarkDirty();
        }

        private bool IsHudSettled()
        {
            if (!_hudOpen || !Visible || _hidingToTray || _draggingWin) return false;
            if (_hudFade.Busy || _hudSlide.Busy) return false;
            return _hudFade.Value >= 0.98f && Math.Abs(_hudSlide.Value - 1f) < 0.02f;
        }

        internal void OnSearchFocusChanged(bool focused)
        {
            _searchFocus.To(focused ? 1f : 0f, Tok.DurHover, focused ? (Func<float, float>)Ease.Pop : Ease.Standard);
            MarkDirty();
        }

        internal void ScheduleFocusCheck()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed || !Visible || !_hudOpen) return;
                    if (!_main.IsAppWindowActive())
                        SetHudOpen(false, false);
                });
            }
            catch { }
        }

        private void HideSearchHost()
        {
            if (_searchHost != null && !_searchHost.IsDisposed && _searchHost.Visible)
                _searchHost.Hide();
        }

        private void ActivateSearchHost(bool focusBox)
        {
            if (_searchHost == null || _searchHost.IsDisposed || !IsHudSettled()) return;
            Rectangle pill = SearchPillRect();
            Rectangle hostClient = SearchBoxInnerRect(pill);
            if (hostClient.Width < 16 || hostClient.Height < 10) return;

            Point screenPt = PointToScreen(hostClient.Location);
            Rectangle targetBounds = new Rectangle(screenPt, hostClient.Size);
            if (_searchHost.Bounds != targetBounds) _searchHost.Bounds = targetBounds;

            double targetOp = SearchPillGlassAlpha() * Math.Max(0.05, Math.Min(1.0, _winFade.Value));
            if (Math.Abs(_searchHost.Opacity - targetOp) > 0.01) _searchHost.Opacity = targetOp;

            if (!_searchHost.Visible)
            {
                _searchHost.Owner = this;
                _searchHost.ApplyThemeColors();
                _searchHost.Show(this);
                _searchHost.Bounds = targetBounds;
                _searchHost.SetCue(CueText);
            }
            if (focusBox)
            {
                _pendingSearchFocus = false;
                _searchHost.FocusBox();
            }
        }

        private void SyncSearchHost(bool ensureShown)
        {
            if (_searchHost == null || _searchHost.IsDisposed) return;
            if (!IsHudSettled())
            {
                HideSearchHost();
                return;
            }
            if (ensureShown || _pendingSearchFocus || _searchHost.Visible)
                ActivateSearchHost(_pendingSearchFocus);
        }

        // -------------------------------------------------------- 布局与几何 ---
        private int TopHudH { get { return Tok.Px(62); } }
        private int BottomHudH { get { return Tok.Px(34); } }
        private int BarWidth { get { return Tok.Px(10); } }
        private int GridTop { get { return TopHudH; } }
        private int GridHeight { get { return Math.Max(1, ClientSize.Height - TopHudH - BottomHudH); } }
        private int ViewWidth { get { return Math.Max(1, ClientSize.Width - BarWidth); } }
        private int ScrollOffset { get { return (int)Math.Round(_scroll.Value); } }

        private int HudYOffset()
        {
            float s = _hudSlide.Value;
            return (int)Math.Round((1f - s) * -Tok.Px(14));
        }

        private int PreferredDockWidth()
        {
            int pad = Tok.Px(6);
            int bw = Tok.Px(36);
            int gap = Tok.Px(2);
            return pad * 2 + _dockItems.Count * bw + Math.Max(0, _dockItems.Count - 1) * gap;
        }

        private Rectangle DockRect()
        {
            int pad = Tok.Px(18);
            int dockH = Tok.Px(42);
            int dockW = PreferredDockWidth();
            int x = Math.Max(pad, ClientSize.Width - pad - dockW);
            int y = (TopHudH - dockH) / 2 + HudYOffset();
            return new Rectangle(x, y, dockW, dockH);
        }

        private Rectangle DockItemRect(Rectangle dockR, int idx)
        {
            int padX = Tok.Px(6);
            int padY = Tok.Px(4);
            int bw = Tok.Px(36);
            int gap = Tok.Px(2);
            int bh = Math.Max(Tok.Px(26), dockR.Height - padY * 2);
            return new Rectangle(dockR.X + padX + idx * (bw + gap), dockR.Y + padY, bw, bh);
        }

        private Rectangle SearchPillRect()
        {
            Rectangle dockR = DockRect();
            int pad = Tok.Px(18);
            int searchH = Tok.Px(42);
            int maxRight = dockR.X - Tok.Px(14);
            int avail = Math.Max(Tok.Px(180), maxRight - pad);
            int idealW = Math.Min(Tok.Px(460), avail);
            // 尽量居中（对标 macOS Spotlight），窄屏自动向左让位不与右上角 Dock 碰撞
            int x = (ClientSize.Width - idealW) / 2;
            if (x + idealW > maxRight) x = maxRight - idealW;
            if (x < pad) x = pad;
            int y = (TopHudH - searchH) / 2 + HudYOffset();
            return new Rectangle(x, y, Math.Max(Tok.Px(160), idealW), searchH);
        }

        private Rectangle SearchClearRect(Rectangle pill)
        {
            int cs = Tok.Px(20);
            return new Rectangle(pill.Right - Tok.Px(11) - cs, pill.Y + (pill.Height - cs) / 2, cs, cs);
        }

        private Rectangle SearchBoxInnerRect(Rectangle pill)
        {
            int leftPad = Tok.Px(38);
            int rightPad = _searchText.Length > 0 ? Tok.Px(38) : Tok.Px(18);
            int bh = _searchHost != null ? _searchHost.PreferredHeight : Tok.Px(20);
            int y = pill.Y + (pill.Height - bh) / 2 + Tok.Px(1);
            int w = Math.Max(Tok.Px(40), pill.Width - leftPad - rightPad);
            return new Rectangle(pill.X + leftPad, y, w, bh);
        }

        private void RecalcGrid()
        {
            _labelFont = _iconSize >= Tok.Px(76) ? Tok.FBody : Tok.FCaption;
            if (_labelBoldFont != null) { try { _labelBoldFont.Dispose(); } catch { } _labelBoldFont = null; }
            float labelPt = _iconSize >= Tok.Px(76) ? (13.5f * 72f / 96f) : (12.2f * 72f / 96f);
            _labelBoldFont = new Font(Tok.FamilyName, labelPt, FontStyle.Bold, GraphicsUnit.Point);

            if (_showLabels)
            {
                Size two = TextRenderer.MeasureText("名称\n名称", _labelBoldFont,
                    new Size(Tok.Px(600), Tok.Px(600)),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                _labelH = two.Height + Tok.Px(4);
            }
            else _labelH = 0;

            int padTop = Tok.Px(8);
            int padBot = Tok.Px(6);
            int gapLabel = Tok.Px(6);
            _tw = Math.Max(_iconSize + Tok.Px(26), Tok.Px(90));
            _th = padTop + _iconSize + (_showLabels ? gapLabel + _labelH : Tok.Px(4)) + padBot;
            _pad = Tok.Px(16);
            _gap = Tok.Px(_gapLogical);
        }

        private void RelayoutGrid()
        {
            if (_autoCols)
            {
                int avail = ViewWidth - _pad * 2;
                _cols = Math.Max(1, (avail + _gap) / Math.Max(1, _tw + _gap));
            }
            else _cols = Math.Max(1, _fixedCols);

            _scrollTarget = ClampOffset(_scrollTarget);
            _scroll.Jump(_scrollTarget);
        }

        private int RowCount() { return (_items.Count + Math.Max(1, _cols) - 1) / Math.Max(1, _cols); }

        private int ContentHeight()
        {
            int rows = RowCount();
            if (rows <= 0) return 0;
            return _pad * 2 + rows * _th + (rows - 1) * _gap;
        }

        private int MaxOffset() { return Math.Max(0, ContentHeight() - GridHeight); }

        private float ClampOffset(float v)
        {
            if (v < 0f) return 0f;
            float max = MaxOffset();
            return v > max ? max : v;
        }

        private int GridLeft()
        {
            int contentW = _cols * (_tw + _gap) - _gap;
            int free = ViewWidth - contentW;
            return free > _pad * 2 ? free / 2 : _pad;
        }

        private Rectangle CellRect(int index)
        {
            if (index < 0) return Rectangle.Empty;
            int col = index % _cols, row = index / _cols;
            int left = GridLeft();
            return new Rectangle(left + col * (_tw + _gap), GridTop + _pad + row * (_th + _gap) - ScrollOffset, _tw, _th);
        }

        private Rectangle IconHitRect(int index)
        {
            Rectangle cell = CellRect(index);
            int ix = cell.X + (cell.Width - _iconSize) / 2;
            int iy = cell.Y + Tok.Px(8);
            int hitH = _iconSize + (_showLabels ? Tok.Px(6) + _labelH : 0);
            return new Rectangle(Math.Min(cell.X + Tok.Px(4), ix - Tok.Px(4)), iy - Tok.Px(4),
                Math.Max(cell.Width - Tok.Px(8), _iconSize + Tok.Px(8)), hitH + Tok.Px(8));
        }

        private int HitGridIndex(Point p)
        {
            if (_items.Count == 0 || p.Y < GridTop || p.Y > ClientSize.Height - BottomHudH) return -1;
            int left = GridLeft();
            if (p.X < left || p.X >= left + _cols * (_tw + _gap) - _gap) return -1;
            int relY = p.Y - GridTop - _pad + ScrollOffset;
            if (relY < 0) return -1;
            int col = (p.X - left) / (_tw + _gap);
            int row = relY / Math.Max(1, _th + _gap);
            int idx = row * _cols + col;
            if (idx < 0 || idx >= _items.Count) return -1;
            return IconHitRect(idx).Contains(p) ? idx : -1;
        }

        private int HitDockIndex(Point p)
        {
            if (!_hudOpen && _hudFade.Value < 0.25f) return -1;
            Rectangle dockR = DockRect();
            if (!dockR.Contains(p)) return -1;
            for (int i = 0; i < _dockItems.Count; i++)
                if (DockItemRect(dockR, i).Contains(p)) return i;
            return -1;
        }

        private void EnsureVisible(int index)
        {
            if (index < 0) return;
            int row = index / Math.Max(1, _cols);
            int cardTop = _pad + row * (_th + _gap);
            int cardBot = cardTop + _th;
            float top = cardTop - _pad;
            float bot = cardBot + _pad;
            if (top < _scrollTarget)
            {
                _scrollTarget = ClampOffset(top);
                _scroll.To(_scrollTarget, true);
            }
            else if (bot > _scrollTarget + GridHeight)
            {
                _scrollTarget = ClampOffset(bot - GridHeight);
                _scroll.To(_scrollTarget, true);
            }
            MarkDirty();
        }

        private void UpdateCellSpring(int idx)
        {
            if (idx < 0 || idx >= _fx.Count) return;
            CellFx fx = _fx[idx];
            if (idx == _press)
            {
                fx.Lift.To(1.2f, true);
                fx.IconScale.To(0.92f, true);
            }
            else if (idx == _hover)
            {
                fx.Lift.To(-5.0f, true);
                fx.IconScale.To(1.12f, true);
            }
            else
            {
                fx.Lift.To(0f, true);
                fx.IconScale.To(1f, true);
            }
        }

        private void UpdateDockTargets()
        {
            Rectangle dockR = DockRect();
            float step = Math.Max(1f, Tok.Px(38));
            float refX = _ptrInDock ? _ptr.X : _lensX.Value;
            for (int i = 0; i < _dockItems.Count; i++)
            {
                Rectangle r = DockItemRect(dockR, i);
                float cx = r.X + r.Width * 0.5f;
                float w = 0f;
                if (_ptrInDock)
                {
                    float d = (refX - cx) / step;
                    w = (float)Math.Exp(-d * d * 1.25);
                }
                float targetScale = (i == _dockPress) ? 0.88f : (1f + 0.25f * w);
                float targetGlow = (float)Math.Pow(w, 1.35);
                _dockItems[i].Scale.To(targetScale, true);
                _dockItems[i].Glow.To(targetGlow, true);
            }

            if (_ptrInDock && _dockItems.Count > 0)
            {
                Rectangle first = DockItemRect(dockR, 0);
                Rectangle last = DockItemRect(dockR, _dockItems.Count - 1);
                float minX = first.X + first.Width * 0.5f;
                float maxX = last.X + last.Width * 0.5f;
                float clampedX = Math.Max(minX, Math.Min(maxX, _ptr.X));
                float speedStretch = Math.Min(Tok.Px(8), Math.Abs(clampedX - _lensX.Value) * 0.14f);
                _lensX.To(clampedX, true);
                _lensW.To(first.Width + Tok.Px(4) + speedStretch, true);
            }
        }

        // -------------------------------------------------------- 键盘处理 ---
        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || k == Keys.Space)
                return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            // 若在搜索框弹出动画的 140ms 期间用户抢先打字，立刻结束动画并无缝接管输入，绝不丢字
            if (_hudOpen && !char.IsControl(e.KeyChar) && !(e.KeyChar == ' ' && _searchText.Length == 0))
            {
                _hudFade.Jump(1f);
                _hudSlide.Jump(1f);
                _pendingSearchFocus = true;
                ActivateSearchHost(true);
                if (_searchHost != null && !_searchHost.IsDisposed) _searchHost.AppendChar(e.KeyChar);
                RenderAndPresent();
                e.Handled = true;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space && !e.Control && !e.Alt && !e.Shift)
            {
                // 聚焦在启动器时按空格：呼出 / 收起液态玻璃搜索框与右上角 Dock 导航栏
                SetHudOpen(!_hudOpen, true);
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            if (HandleKeyCommand(e, false))
            {
                e.Handled = true;
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Escape)
                    e.SuppressKeyPress = true;
            }
        }

        internal bool HandleKeyCommand(KeyEventArgs e, bool editingSearch)
        {
            switch (e.KeyCode)
            {
                case Keys.F5:
                    _main.ReloadItems();
                    return true;
                case Keys.Left:
                    if (!editingSearch) { MoveSelection(-1, 0); return true; }
                    return false;
                case Keys.Right:
                    if (!editingSearch) { MoveSelection(1, 0); return true; }
                    return false;
                case Keys.Up:
                    MoveSelection(0, -1);
                    return true;
                case Keys.Down:
                    MoveSelection(0, 1);
                    return true;
                case Keys.Enter:
                    if (ActivateItem != null) ActivateItem(this, EventArgs.Empty);
                    return true;
                case Keys.Escape:
                    if (_searchText.Length > 0)
                    {
                        if (_searchHost != null && !_searchHost.IsDisposed) _searchHost.ClearBox();
                        else SetSearchTextSilent("");
                    }
                    else if (_hudOpen)
                    {
                        SetHudOpen(false, true);
                    }
                    else
                    {
                        _main.HideToTray();
                    }
                    return true;
                case Keys.F1:
                    _main.ToggleSettings();
                    return true;
                case Keys.D:
                    if (e.Control)
                    {
                        _main.ToggleSelectedFavorite();
                        return true;
                    }
                    return false;
            }
            return false;
        }

        // -------------------------------------------------------- 鼠标与拖动 ---
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;

            if (_draggingWin)
            {
                Point cur = Cursor.Position;
                int dx = cur.X - _dragDownScreen.X;
                int dy = cur.Y - _dragDownScreen.Y;
                if (!_dragMoved && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
                {
                    _dragMoved = true;
                    HideSearchHost();
                    MarkDirty();
                }
                if (_dragMoved)
                {
                    Location = new Point(_dragStartLoc.X + dx, _dragStartLoc.Y + dy);
                }
                return;
            }

            // 1) 检查 HUD Dock
            bool hudHitActive = _hudOpen && _hudFade.Value > 0.25f;
            Rectangle dockR = DockRect();
            bool inDock = hudHitActive && dockR.Contains(e.Location);
            if (inDock)
            {
                bool entering = !_ptrInDock;
                _ptrInDock = true;
                if (entering && _dockItems.Count > 0)
                {
                    Rectangle first = DockItemRect(dockR, 0);
                    Rectangle last = DockItemRect(dockR, _dockItems.Count - 1);
                    float minX = first.X + first.Width * 0.5f;
                    float maxX = last.X + last.Width * 0.5f;
                    _lensX.Jump(Math.Max(minX, Math.Min(maxX, e.X)));
                    _lensW.Jump(first.Width + Tok.Px(4));
                    _dockPresence.To(1f, 120, Ease.Pop);
                }
                int di = HitDockIndex(e.Location);
                if (di != _dockHover)
                {
                    _dockHover = di;
                    if (di >= 0 && _lastTipIdx != di)
                    {
                        _lastTipIdx = di;
                        _tips.SetToolTip(this, _dockItems[di].Tip);
                    }
                }
                UpdateDockTargets();
                ClearGridHover();
                Cursor = Cursors.Hand;
                MarkDirty();
                return;
            }
            else if (_ptrInDock)
            {
                _ptrInDock = false;
                _dockHover = -1;
                _lastTipIdx = -1;
                _tips.SetToolTip(this, "");
                _dockPresence.To(0f, 180, Ease.Standard);
                UpdateDockTargets();
                MarkDirty();
            }

            // 2) 检查 Spotlight 搜索胶囊
            if (hudHitActive)
            {
                Rectangle sp = SearchPillRect();
                bool overPill = sp.Contains(e.Location);
                _searchHover.To(overPill ? 1f : 0f, Tok.DurHover, Ease.Standard);
                bool overClear = overPill && _searchText.Length > 0 && SearchClearRect(sp).Contains(e.Location);
                _clearHover.To(overClear ? 1f : 0f, Tok.DurHover, Ease.Standard);
                if (overPill)
                {
                    ClearGridHover();
                    Cursor = overClear ? Cursors.Hand : Cursors.IBeam;
                    MarkDirty();
                    return;
                }
            }

            // 3) 检查悬浮图标网格
            int idx = HitGridIndex(e.Location);
            if (idx != _hover)
            {
                int prev = _hover;
                _hover = idx;
                _kbdNav = false;
                if (prev >= 0 && prev < _fx.Count)
                {
                    _fx[prev].Hover.To(0f, Tok.DurHover, Ease.Standard);
                    UpdateCellSpring(prev);
                }
                if (_hover >= 0)
                {
                    _fx[_hover].Hover.To(1f, Tok.DurHover, Ease.Pop);
                    UpdateCellSpring(_hover);
                    SetSelected(_hover);
                }
                Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                MarkDirty();
            }
            else if (_hover >= 0)
            {
                MarkDirty();
            }
        }

        private void ClearGridHover()
        {
            if (_hover >= 0 && _hover < _fx.Count)
            {
                _fx[_hover].Hover.To(0f, Tok.DurHover, Ease.Standard);
                UpdateCellSpring(_hover);
                _hover = -1;
                MarkDirty();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hasPtr = false;
            ClearGridHover();
            if (_ptrInDock)
            {
                _ptrInDock = false;
                _dockHover = -1;
                _lastTipIdx = -1;
                _dockPresence.To(0f, 180, Ease.Standard);
                UpdateDockTargets();
            }
            _searchHover.To(0f, Tok.DurHover, Ease.Standard);
            _clearHover.To(0f, Tok.DurHover, Ease.Standard);
            _bar.To(0f, 340, Ease.Standard);
            Cursor = Cursors.Default;
            MarkDirty();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Activate();

            bool hudHitActive = _hudOpen && _hudFade.Value > 0.25f;
            if (e.Button == MouseButtons.Right)
            {
                int rIdx = HitGridIndex(e.Location);
                if (rIdx >= 0)
                {
                    SetSelected(rIdx);
                    if (ItemContextMenuRequested != null) ItemContextMenuRequested(this, EventArgs.Empty);
                }
                else
                {
                    if (BlankContextMenuRequested != null) BlankContextMenuRequested(this, EventArgs.Empty);
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;

            if (hudHitActive)
            {
                int di = HitDockIndex(e.Location);
                if (di >= 0)
                {
                    _dockPress = di;
                    _dockItems[di].Ripple.Trigger(e.X, e.Y, 420);
                    UpdateDockTargets();
                    MarkDirty();
                    return;
                }
                Rectangle sp = SearchPillRect();
                if (sp.Contains(e.Location))
                {
                    if (_searchText.Length > 0 && SearchClearRect(sp).Contains(e.Location))
                    {
                        if (_searchHost != null && !_searchHost.IsDisposed) _searchHost.ClearBox();
                        else SetSearchTextSilent("");
                    }
                    else if (_searchHost != null && !_searchHost.IsDisposed)
                    {
                        _hudFade.Jump(1f);
                        _hudSlide.Jump(1f);
                        _pendingSearchFocus = true;
                        ActivateSearchHost(true);
                        RenderAndPresent();
                    }
                    return;
                }
            }

            int idx = HitGridIndex(e.Location);
            if (idx >= 0)
            {
                _press = idx;
                if (_press < _fx.Count)
                {
                    _fx[_press].Ripple.Trigger(e.X, e.Y, 440);
                    UpdateCellSpring(_press);
                }
                MarkDirty();
                return;
            }

            // 点击空白处：可聚焦（便于直接按空格呼出顶栏），拖拽则平滑移动悬浮窗口
            _draggingWin = true;
            _dragMoved = false;
            _dragDownScreen = Cursor.Position;
            _dragStartLoc = Location;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;

            if (_draggingWin)
            {
                _draggingWin = false;
                bool moved = _dragMoved;
                _dragMoved = false;
                if (moved && WindowGeometryChanged != null) WindowGeometryChanged(this, EventArgs.Empty);
                if (moved && _hudOpen)
                {
                    SyncSearchHost(true);
                    MarkDirty();
                }
                return;
            }

            if (_dockPress >= 0)
            {
                int p = _dockPress;
                _dockPress = -1;
                UpdateDockTargets();
                int nowIdx = HitDockIndex(e.Location);
                if (nowIdx >= 0 && nowIdx == p && _dockItems[nowIdx].Click != null)
                    _dockItems[nowIdx].Click(this, EventArgs.Empty);
                MarkDirty();
                return;
            }

            if (_press >= 0)
            {
                int pressedIdx = _press;
                _press = -1;
                if (pressedIdx < _fx.Count) UpdateCellSpring(pressedIdx);
                int idx = HitGridIndex(e.Location);
                if (idx >= 0 && idx == pressedIdx)
                {
                    SetSelected(idx);
                    if (ActivateItem != null) ActivateItem(this, EventArgs.Empty);
                }
                MarkDirty();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollBy(-e.Delta * 0.85f);
        }

        private void ScrollBy(float dy)
        {
            float max = MaxOffset();
            float rawNext = _scrollTarget + dy;
            if (rawNext < 0f)
            {
                _scrollTarget = 0f;
                _scroll.To(0f, true);
                _scroll.Nudge(Math.Max(-Tok.Px(26), dy * 0.22f), dy * 1.4f, true);
            }
            else if (rawNext > max)
            {
                _scrollTarget = max;
                _scroll.To(max, true);
                _scroll.Nudge(Math.Min(Tok.Px(26), dy * 0.22f), dy * 1.4f, true);
            }
            else
            {
                _scrollTarget = rawNext;
                _scroll.To(_scrollTarget, true);
            }
            _bar.To(1f, Tok.DurFast, Ease.Pop);
            MarkDirty();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RelayoutGrid();
            SyncSearchHost(false);
            MarkDirty();
            if (Visible && IsHandleCreated) RenderAndPresent();
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            SyncSearchHost(false);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            ScheduleFocusCheck();
        }

        protected override void WndProc(ref Message m)
        {
            // 允许在未锁定窗口尺寸时拖拽边缘/四角调整悬浮区域大小
            if (m.Msg == WM_NCHITTEST && !_cfg.WinLock && !_draggingWin)
            {
                Point pt = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                int g = Tok.Px(7);
                bool left = pt.X <= g;
                bool right = pt.X >= Width - g;
                bool top = pt.Y <= g;
                bool bot = pt.Y >= Height - g;
                if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
                if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
                if (bot && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
                if (bot && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
                if (left) { m.Result = (IntPtr)HTLEFT; return; }
                if (right) { m.Result = (IntPtr)HTRIGHT; return; }
                if (top) { m.Result = (IntPtr)HTTOP; return; }
                if (bot) { m.Result = (IntPtr)HTBOTTOM; return; }
                m.Result = (IntPtr)HTCLIENT;
                return;
            }
            base.WndProc(ref m);
        }

        // -------------------------------------------------------- 动画帧推进 ---
        private void MarkDirty()
        {
            _dirty = true;
            if (Visible && IsHandleCreated) Fx.Request();
        }

        public bool FxStep(long now)
        {
            if (!Visible || IsDisposed) return false;
            bool changed = false;

            if (_winFade.Step(now))
            {
                changed = true;
                if (_hidingToTray && _winFade.Value <= 0.02f)
                {
                    _hidingToTray = false;
                    HideSearchHost();
                    Hide();
                    return false;
                }
            }
            if (_hudFade.Step(now)) changed = true;
            if (_hudSlide.Step(now)) changed = true;
            if (_searchHover.Step(now)) changed = true;
            if (_searchFocus.Step(now)) changed = true;
            if (_clearHover.Step(now)) changed = true;
            if (_toastFade.Step(now)) changed = true;
            if (_scroll.Step(now)) changed = true;
            if (_bar.Step(now)) changed = true;

            if (_lensX.Step(now)) changed = true;
            if (_lensW.Step(now)) changed = true;
            if (_dockPresence.Step(now)) changed = true;
            for (int i = 0; i < _dockItems.Count; i++)
            {
                if (_dockItems[i].Scale.Step(now)) changed = true;
                if (_dockItems[i].Glow.Step(now)) changed = true;
                if (_dockItems[i].Ripple.Step(now)) changed = true;
            }

            for (int i = 0; i < _fx.Count; i++)
            {
                if (_fx[i].Hover.Step(now)) changed = true;
                if (_fx[i].Lift.Step(now)) changed = true;
                if (_fx[i].IconScale.Step(now)) changed = true;
                if (_fx[i].Ripple.Step(now)) changed = true;
            }

            if (changed || _dirty)
            {
                _dirty = false;
                if (_hudOpen && !_hudFade.Busy && Math.Abs(_hudSlide.Value - 1f) < 0.025f)
                {
                    _hudFade.Jump(1f);
                    _hudSlide.Jump(1f);
                }
                SyncSearchHost(_hudOpen && !_hudFade.Busy && !_hudSlide.Busy);
                RenderAndPresent();
            }
            return changed;
        }

        // -------------------------------------------------------- Per-Pixel Alpha 绘制 ---
        internal static Color SearchPillCoreColor()
        {
            return Tok.P.IsDark ? Tok.H("#141B2B") : Tok.H("#F4F8FE");
        }

        private static float SearchPillGlassAlpha()
        {
            return Tok.P.IsDark ? 0.88f : 0.90f;
        }

        private void EnsureCanvas()
        {
            int w = Math.Max(1, ClientSize.Width);
            int h = Math.Max(1, ClientSize.Height);
            if (_canvas != null && _canvas.Width == w && _canvas.Height == h) return;
            if (_canvas != null) { try { _canvas.Dispose(); } catch { } _canvas = null; }
            _canvas = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        }

        private void RenderAndPresent()
        {
            if (IsDisposed || !IsHandleCreated || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            EnsureCanvas();

            using (Graphics g = Graphics.FromImage(_canvas))
            {
                // 1) 写入 Alpha=1 的不可见命中层（人眼完全透明，同时保证点击空白聚焦、拖拽移动、滚轮与拖放生效）
                g.CompositingMode = CompositingMode.SourceCopy;
                g.Clear(Color.FromArgb(1, 0, 0, 0));

                g.CompositingMode = CompositingMode.SourceOver;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                // 2) 悬浮图标网格（绝无背景、绝无图标框）
                PaintFloatingGrid(g);

                // 3) 仅在按空格展开时绘制悬浮液态玻璃搜索框 + 右上角 Dock 导航栏
                float hudAlpha = Math.Max(0f, Math.Min(1f, _hudFade.Value));
                if (hudAlpha > 0.01f)
                    PaintFloatingHud(g, hudAlpha);

                // 4) 底部迷你悬浮液态玻璃 Toast / 状态胶囊
                PaintFloatingBottomPill(g, hudAlpha);
            }

            CommitLayeredBitmap(_canvas, (byte)Math.Round(Math.Max(0f, Math.Min(1f, _winFade.Value)) * 255f));
        }

        private void CommitLayeredBitmap(Bitmap bmp, byte masterAlpha)
        {
            IntPtr screenDc = IntPtr.Zero;
            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                screenDc = Native.GetDC(IntPtr.Zero);
                memDc = CreateCompatibleDC(screenDc);
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);

                SIZE size = new SIZE { cx = bmp.Width, cy = bmp.Height };
                POINT pointSource = new POINT { X = 0, Y = 0 };
                POINT topPos = new POINT { X = Left, Y = Top };
                BLENDFUNCTION blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = masterAlpha,
                    AlphaFormat = AC_SRC_ALPHA
                };
                UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref pointSource, 0, ref blend, ULW_ALPHA);
            }
            catch { }
            finally
            {
                if (hBitmap != IntPtr.Zero)
                {
                    try { SelectObject(memDc, oldBitmap); } catch { }
                    try { Native.DeleteObject(hBitmap); } catch { }
                }
                if (memDc != IntPtr.Zero) { try { DeleteDC(memDc); } catch { } }
                if (screenDc != IntPtr.Zero) { try { Native.ReleaseDC(IntPtr.Zero, screenDc); } catch { } }
            }
        }

        // ---- 悬浮图标绘制（无卡片框、无大背景）----
        private void PaintFloatingGrid(Graphics g)
        {
            Rectangle gridClip = new Rectangle(0, GridTop - Tok.Px(14), ClientSize.Width, GridHeight + Tok.Px(28));
            GraphicsState st = g.Save();
            try
            {
                g.SetClip(gridClip);

                if (_items.Count == 0)
                {
                    PaintFloatingEmpty(g);
                    return;
                }

                int rowH = Math.Max(1, _th + _gap);
                int off = ScrollOffset;
                int firstRow = Math.Max(0, (off - _pad) / rowH - 1);
                int lastRow = Math.Min(RowCount() - 1, (off + GridHeight - _pad) / rowH + 1);
                int first = Math.Max(0, firstRow * _cols);
                int last = Math.Min(_items.Count - 1, (lastRow + 1) * _cols - 1);

                int deferHover = -1;
                for (int i = first; i <= last; i++)
                {
                    if (i == _hover) { deferHover = i; continue; }
                    PaintFloatingIconCell(g, i);
                }
                if (deferHover >= 0) PaintFloatingIconCell(g, deferHover);

                PaintFloatingScrollbar(g);
            }
            finally { g.Restore(st); }
        }

        private IconVisualInfo AnalyzeIcon(Bitmap bmp)
        {
            if (bmp == null) return new IconVisualInfo { TransparentBg = false, AvgLuma = 0.5f };
            IconVisualInfo cached;
            if (_iconInfoCache.TryGetValue(bmp, out cached)) return cached;

            IconVisualInfo info = new IconVisualInfo { TransparentBg = false, AvgLuma = 0.5f };
            try
            {
                int w = bmp.Width, h = bmp.Height;
                if (w >= 4 && h >= 4)
                {
                    int steps = 14;
                    int total = 0, opaque = 0;
                    int edgeTotal = 0, edgeOpaque = 0;
                    double lumaSum = 0.0, lumaWeight = 0.0;

                    for (int gy = 0; gy < steps; gy++)
                    {
                        int py = Math.Min(h - 1, (int)((gy + 0.5) * h / steps));
                        for (int gx = 0; gx < steps; gx++)
                        {
                            int px = Math.Min(w - 1, (int)((gx + 0.5) * w / steps));
                            Color c = bmp.GetPixel(px, py);
                            // 排除连续圆角最外侧极角（避免原本就是圆角图标被误判成透明底）
                            bool outerCorner = (gx <= 1 || gx >= steps - 2) && (gy <= 1 || gy >= steps - 2);
                            if (!outerCorner)
                            {
                                total++;
                                if (c.A >= 200) opaque++;
                                bool nearEdge = gx == 1 || gx == steps - 2 || gy == 1 || gy == steps - 2;
                                if (nearEdge)
                                {
                                    edgeTotal++;
                                    if (c.A >= 200) edgeOpaque++;
                                }
                            }
                            if (c.A >= 80)
                            {
                                double wgt = c.A / 255.0;
                                double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
                                lumaSum += lum * wgt;
                                lumaWeight += wgt;
                            }
                        }
                    }

                    float opaqueRatio = total > 0 ? opaque / (float)total : 1f;
                    float edgeRatio = edgeTotal > 0 ? edgeOpaque / (float)edgeTotal : 1f;
                    info.TransparentBg = (opaqueRatio < 0.78f || edgeRatio < 0.65f);
                    info.AvgLuma = lumaWeight > 0.001 ? (float)(lumaSum / lumaWeight) : 0.5f;
                }
            }
            catch { }

            _iconInfoCache[bmp] = info;
            return info;
        }

        private static void PaintAdaptiveLiquidIconTile(Graphics g, GraphicsPath sq, Rectangle iconBox, float avgLuma, Color glowTone, float hov)
        {
            Color cTop, cBot;
            if (avgLuma < 0.34f)
            {
                // 深色镂空图标（如 ChatGPT 等黑/深灰标志）：通透珍珠白液态玻璃透镜，高反差晶亮清晰
                cTop = Tok.Alpha(Tok.H("#FAFCFF"), 0.90f + 0.05f * hov);
                cBot = Tok.Alpha(Tok.H("#DCE5F4"), 0.76f + 0.08f * hov);
            }
            else if (avgLuma > 0.74f)
            {
                // 极浅/纯白镂空图标：深邃烟熏黑曜石液态玻璃透镜
                cTop = Tok.Alpha(Tok.H("#1C2436"), 0.84f + 0.06f * hov);
                cBot = Tok.Alpha(Tok.H("#0E1320"), 0.72f + 0.08f * hov);
            }
            else
            {
                // 彩色/中性镂空图标（如 VS Code / Visual Studio / CC Switch / Steam / QQ）：
                // 深透烟熏水晶玻璃底座 + 融入图标自身主色微光，彻底隔绝杂乱壁纸穿透图标本体
                Color baseTop = Tok.Mix(Tok.H("#1A2234"), glowTone, 0.14f);
                Color baseBot = Tok.Mix(Tok.H("#0E1322"), glowTone, 0.10f);
                cTop = Tok.Alpha(baseTop, 0.74f + 0.08f * hov);
                cBot = Tok.Alpha(baseBot, 0.60f + 0.10f * hov);
            }

            using (LinearGradientBrush fill = new LinearGradientBrush(
                new Point(iconBox.X, iconBox.Y), new Point(iconBox.X, iconBox.Bottom), cTop, cBot))
                g.FillPath(fill, sq);
        }

        private void PaintFloatingIconCell(Graphics g, int i)
        {
            AppItem it = _items[i];
            CellFx fx = _fx[i];
            float hov = fx.Hover.Value;
            float isc = fx.IconScale.Value;
            int liftY = (int)Math.Round(Tok.Pf(fx.Lift.Value));

            Rectangle cell = CellRect(i);
            int iconW = Math.Max(8, (int)Math.Round(_iconSize * isc));
            int ix = cell.X + (cell.Width - iconW) / 2;
            int iy = cell.Y + Tok.Px(8) + liftY - (iconW - _iconSize) / 2;
            Rectangle iconBox = new Rectangle(ix, iy, iconW, iconW);
            int iconRad = Math.Max(Tok.Px(6), (int)Math.Round(iconW * 0.23f));

            bool sel = (i == _selected);
            bool showKeySel = sel && _kbdNav && i != _hover;
            Color glowTone = it.GlowColor.IsEmpty ? Color.White : it.GlowColor;

            // 1) 柔和层次浮空投影（让图标在复杂彩色壁纸上依然有明确的悬浮层次）
            DrawFloatingSquircleShadow(g, iconBox, iconRad, 0.92f + 0.35f * hov, Tok.Px(5) + (int)Math.Round(Tok.Px(4) * hov));

            // 2) 悬停 / 键盘选中时的柔和主色环境微光（纯弥散光晕，无边框、无卡片底）
            float haloStrength = 0.16f + 0.64f * hov + (showKeySel ? 0.36f : 0f);
            Tok.DrawHalo(g, iconBox, glowTone, Math.Min(1f, haloStrength));

            // 3) 键盘方向键选中时，仅贴合图标本身的细腻珍珠白液态微光环
            if (showKeySel)
            {
                Rectangle ring = Rectangle.Inflate(iconBox, Tok.Px(3), Tok.Px(3));
                Tok.StrokeSquircle(g, ring, iconRad + Tok.Px(3), Tok.Alpha(Color.White, 0.90f), Math.Max(1.6f, Tok.Pf(2f)));
            }

            // 4) Apple 连续圆角（Squircle）图标 + 透明底图标自适应液态玻璃透镜底座 + 表面光泽
            Bitmap iconBmp = it.Icon;
            bool drewIcon = false;
            using (GraphicsPath sq = Tok.Squircle(iconBox, iconRad))
            {
                if (iconBmp != null)
                {
                    try
                    {
                        int iw = iconBmp.Width, ih = iconBmp.Height;
                        if (iw > 0 && ih > 0)
                        {
                            IconVisualInfo vinfo = AnalyzeIcon(iconBmp);
                            Rectangle drawRect = iconBox;
                            if (vinfo.TransparentBg)
                            {
                                // 透明边缘图标（如 ChatGPT / VS Code / CC Switch）自动衬一层贴合图标本体的 Apple 液态玻璃透镜
                                PaintAdaptiveLiquidIconTile(g, sq, iconBox, vinfo.AvgLuma, glowTone, hov);
                                int inset = Math.Max(Tok.Px(4), (int)Math.Round(iconW * 0.11f));
                                drawRect = Rectangle.Inflate(iconBox, -inset, -inset);
                            }

                            GraphicsState clipSt = g.Save();
                            try
                            {
                                g.SetClip(sq, CombineMode.Intersect);
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.DrawImage(iconBmp, drawRect);
                            }
                            finally { g.Restore(clipSt); }
                            drewIcon = true;
                        }
                    }
                    catch { drewIcon = false; }
                }
                if (!drewIcon)
                    PaintKindGlyph(g, iconBox, iconRad, it.Kind);

                // 图标表面 Apple 液态玻璃顶光与微妙底部纵深
                using (LinearGradientBrush gloss = new LinearGradientBrush(
                    new Point(iconBox.X, iconBox.Y), new Point(iconBox.X, iconBox.Bottom),
                    Tok.Alpha(Color.White, 0.24f), Tok.Alpha(Color.White, 0f)))
                {
                    ColorBlend cb = new ColorBlend(3);
                    cb.Colors = new Color[]
                    {
                        Tok.Alpha(Color.White, 0.24f + 0.10f * hov),
                        Tok.Alpha(Color.White, 0f),
                        Tok.Alpha(Color.Black, 0.10f)
                    };
                    cb.Positions = new float[] { 0f, 0.44f, 1f };
                    gloss.InterpolationColors = cb;
                    g.FillPath(gloss, sq);
                }

                // 悬停时图标表面光标折射高光 + 点击玻璃涟漪（严格裁剪在图标连续圆角内）
                if (_hasPtr && i == _hover && hov > 0.01f)
                    Tok.DrawSpecularOrb(g, sq, iconBox, _ptr, hov, 0.32f);
                if (fx.Ripple.Active)
                    Tok.DrawRipple(g, sq, iconBox, fx.Ripple);

                // Apple 双层边缘分离：外层极细暗描边（白底壁纸防融边）+ 内层结晶白高光边（暗底壁纸显质感）
                using (Pen outerKey = new Pen(Tok.Alpha(Color.Black, 0.24f), Math.Max(1f, Tok.Pf(1f))))
                    g.DrawPath(outerKey, sq);

                Rectangle inner = Rectangle.Inflate(iconBox, -1, -1);
                if (inner.Width > 6 && inner.Height > 6)
                {
                    using (GraphicsPath inSq = Tok.Squircle(inner, Math.Max(2, iconRad - 1)))
                    using (LinearGradientBrush rim = new LinearGradientBrush(
                        new Point(inner.X, inner.Y), new Point(inner.X, inner.Bottom),
                        Tok.Alpha(Color.White, 0.52f + 0.28f * hov), Tok.Alpha(Color.White, 0.10f)))
                    using (Pen rp = new Pen(rim, Math.Max(1f, Tok.Pf(1.1f))))
                        g.DrawPath(rp, inSq);
                }
            }

            // 5) 收藏星标与目标失效徽标（悬浮贴合图标右上角）
            if (it.Fav)
            {
                int d = Tok.Px(16);
                Rectangle sr = new Rectangle(iconBox.Right - d + Tok.Px(3), iconBox.Y - Tok.Px(3), d, d);
                DrawShadowedGlyph(g, "\uE735", Tok.FIcon, sr, Tok.H("#FFD60A"));
            }
            if (!it.Ok)
            {
                int d = Tok.Px(16);
                int dx = it.Fav ? Tok.Px(18) : -Tok.Px(3);
                Rectangle badge = new Rectangle(iconBox.Right - d - dx, iconBox.Y - Tok.Px(3), d, d);
                Tok.FillRound(g, badge, d / 2, Tok.P.Warning);
                DrawCenteredText(g, "!", Tok.FMicro, badge, Color.White, false);
            }

            // 6) Apple 光学可读性无框悬浮文字（无边柔光暗衬 + SemiBold + 多向微轮廓投影，复杂高饱和壁纸下依然一眼清晰）
            if (_showLabels && _labelH > 0)
            {
                int labelTop = cell.Y + Tok.Px(8) + _iconSize + Tok.Px(6) + (int)Math.Round(liftY * 0.45f);
                RectangleF tr = new RectangleF(cell.X - Tok.Px(4), labelTop, cell.Width + Tok.Px(8), _labelH);
                Color fg = it.Ok ? Color.White : Tok.H("#FF9498");
                DrawDesktopShadowedLabel(g, it.Name, _labelBoldFont ?? _labelFont, tr, fg, hov);
            }
        }

        private static void DrawFloatingSquircleShadow(Graphics g, Rectangle rect, int radius, float strength, int offsetY)
        {
            if (rect.Width <= 4 || rect.Height <= 4 || strength <= 0.01f) return;
            int layers = 6;
            for (int k = layers; k >= 1; k--)
            {
                int spread = Tok.Px(k * 2);
                int a = (int)Math.Round((28f / layers) * strength * ((layers - k + 1.6f) / layers));
                if (a < 1) a = 1;
                Rectangle sr = new Rectangle(rect.X - spread / 2, rect.Y + offsetY - spread / 3,
                    rect.Width + spread, rect.Height + spread);
                using (GraphicsPath gp = Tok.Squircle(sr, radius + spread / 2))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(a, 0, 2, 10)))
                    g.FillPath(br, gp);
            }
        }

        // 无框光学增强桌面文字：严格按文字实际排版区铺一层无边羽化暗衬（视觉上绝无方框）+ 8 向微轮廓 + 柔和底投影
        private static void DrawDesktopShadowedLabel(Graphics g, string text, Font font, RectangleF rect, Color color, float hover)
        {
            if (string.IsNullOrEmpty(text)) return;
            using (StringFormat sf = new StringFormat(StringFormatFlags.LineLimit))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Near;
                sf.Trimming = StringTrimming.EllipsisCharacter;

                // 1) 按实际文字占用范围绘制无边羽化柔光暗衬（径向渐变自然衰减至 0，无任何边界线或方框感）
                SizeF measured = g.MeasureString(text, font, new SizeF(rect.Width, rect.Height), sf);
                float mw = Math.Min(rect.Width, Math.Max(Tok.Pf(24f), measured.Width));
                float mh = Math.Min(rect.Height, Math.Max(Tok.Pf(14f), measured.Height));
                float cx = rect.X + rect.Width * 0.5f;
                float cy = rect.Y + mh * 0.52f;
                float rx = mw * 0.72f + Tok.Pf(14f);
                float ry = mh * 0.76f + Tok.Pf(8f);
                using (GraphicsPath aura = new GraphicsPath())
                {
                    aura.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                    using (PathGradientBrush pgb = new PathGradientBrush(aura))
                    {
                        int centerA = (int)Math.Round(132 + 28 * hover);
                        int midA = (int)Math.Round(66 + 18 * hover);
                        pgb.CenterPoint = new PointF(cx, cy);
                        pgb.CenterColor = Color.FromArgb(centerA, 4, 8, 18);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, 4, 8, 18) };
                        ColorBlend cb = new ColorBlend(3);
                        cb.Colors = new Color[]
                        {
                            Color.FromArgb(0, 4, 8, 18),
                            Color.FromArgb(midA, 4, 8, 18),
                            Color.FromArgb(centerA, 4, 8, 18)
                        };
                        cb.Positions = new float[] { 0f, 0.45f, 1f };
                        pgb.InterpolationColors = cb;
                        g.FillPath(pgb, aura);
                    }
                }

                // 2) 柔和深投影 + 细腻 8 向光学微轮廓（在纯白/高亮橙红壁纸上也能清晰勾勒字形）
                float px = Tok.Pf(1f);
                using (SolidBrush drop = new SolidBrush(Color.FromArgb(145, 0, 2, 10)))
                    g.DrawString(text, font, drop, new RectangleF(rect.X, rect.Y + px * 2.1f, rect.Width, rect.Height), sf);

                using (SolidBrush halo = new SolidBrush(Color.FromArgb(150, 0, 2, 10)))
                {
                    float d = px * 0.95f;
                    g.DrawString(text, font, halo, new RectangleF(rect.X - d, rect.Y, rect.Width, rect.Height), sf);
                    g.DrawString(text, font, halo, new RectangleF(rect.X + d, rect.Y, rect.Width, rect.Height), sf);
                    g.DrawString(text, font, halo, new RectangleF(rect.X, rect.Y - d, rect.Width, rect.Height), sf);
                    g.DrawString(text, font, halo, new RectangleF(rect.X, rect.Y + d, rect.Width, rect.Height), sf);
                    g.DrawString(text, font, halo, new RectangleF(rect.X - d, rect.Y + d, rect.Width, rect.Height), sf);
                    g.DrawString(text, font, halo, new RectangleF(rect.X + d, rect.Y + d, rect.Width, rect.Height), sf);
                }

                using (SolidBrush fb = new SolidBrush(color))
                    g.DrawString(text, font, fb, rect, sf);
            }
        }

        private static void DrawShadowedGlyph(Graphics g, string glyph, Font font, Rectangle rect, Color color)
        {
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                float cx = rect.X + rect.Width * 0.5f;
                float cy = rect.Y + rect.Height * 0.5f;
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                    g.DrawString(glyph, font, sb, cx, cy + Tok.Pf(1.2f), sf);
                using (SolidBrush fb = new SolidBrush(color))
                    g.DrawString(glyph, font, fb, cx, cy, sf);
            }
        }

        private static void DrawCenteredText(Graphics g, string text, Font font, Rectangle rect, Color color, bool shadow)
        {
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                float cx = rect.X + rect.Width * 0.5f;
                float cy = rect.Y + rect.Height * 0.5f;
                if (shadow)
                {
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
                        g.DrawString(text, font, sb, cx, cy + Tok.Pf(1f), sf);
                }
                using (SolidBrush fb = new SolidBrush(color))
                    g.DrawString(text, font, fb, cx, cy, sf);
            }
        }

        private void PaintKindGlyph(Graphics g, Rectangle box, int rad, string kind)
        {
            Color c1 = kind == "url" ? Tok.H("#38B4FF") : (kind == "folder" ? Tok.H("#FFB74D") : Tok.H("#7A8FA6"));
            Color c2 = kind == "url" ? Tok.H("#006CEE") : (kind == "folder" ? Tok.H("#E68A00") : Tok.H("#4F647B"));
            using (GraphicsPath sq = Tok.Squircle(box, rad))
            using (LinearGradientBrush br = new LinearGradientBrush(
                new Point(box.X, box.Y), new Point(box.Right, box.Bottom), c1, c2))
                g.FillPath(br, sq);

            string glyph = kind == "url" ? "\uE774" : (kind == "folder" ? "\uE838" : "\uE7C3");
            using (Font f = new Font(Tok.IconFamilyName, Math.Max(8f, box.Height * 0.44f), FontStyle.Regular, GraphicsUnit.Pixel))
                DrawCenteredText(g, glyph, f, box, Color.White, false);
        }

        private void PaintFloatingEmpty(Graphics g)
        {
            int pw = Math.Min(Tok.Px(360), ClientSize.Width - Tok.Px(48));
            int ph = Tok.Px(120);
            Rectangle card = new Rectangle((ClientSize.Width - pw) / 2, GridTop + (GridHeight - ph) / 2, pw, ph);
            int rad = Tok.Px(20);
            PaintLiquidGlassCapsule(g, card, rad, true, 1f, false, PointF.Empty, 0f);

            using (Font big = new Font(Tok.IconFamilyName, Tok.Px(26), FontStyle.Regular, GraphicsUnit.Pixel))
                DrawCenteredText(g, EmptyGlyph, big, new Rectangle(card.X, card.Y + Tok.Px(14), card.Width, Tok.Px(34)),
                    Tok.P.TextMuted, false);
            DrawCenteredText(g, EmptyTitle, Tok.FHeadingM, new Rectangle(card.X + Tok.Px(16), card.Y + Tok.Px(50), card.Width - Tok.Px(32), Tok.Px(26)),
                Tok.P.TextPrimary, false);
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Near;
                using (SolidBrush br = new SolidBrush(Tok.P.TextSecondary))
                    g.DrawString(EmptyHint, Tok.FCaption, br,
                        new RectangleF(card.X + Tok.Px(16), card.Y + Tok.Px(78), card.Width - Tok.Px(32), Tok.Px(34)), sf);
            }
        }

        private void PaintFloatingScrollbar(Graphics g)
        {
            float a = _bar.Value;
            if (a <= 0.02f) return;
            int max = MaxOffset();
            if (max <= 0) return;

            int trackTop = GridTop + Tok.Px(8);
            int trackH = Math.Max(1, GridHeight - Tok.Px(16));
            int thumbH = Math.Max(Tok.Px(28), (int)(trackH * (GridHeight / (float)(GridHeight + max))));
            float ratio = Math.Max(0f, Math.Min(1f, ScrollOffset / (float)max));
            int thumbTop = trackTop + (int)((trackH - thumbH) * ratio);

            Rectangle thumb = new Rectangle(ViewWidth + Tok.Px(2), thumbTop, Tok.Px(5), thumbH);
            Tok.FillRound(g, thumb, Tok.Px(3), Tok.Alpha(Color.White, 0.55f * a));
            Tok.StrokeRound(g, thumb, Tok.Px(3), Tok.Alpha(Color.Black, 0.18f * a), 1f);
        }

        // ---- 悬浮液态玻璃胶囊通用材质（搜索框 / Dock / Toast）----
        private void PaintLiquidGlassCapsule(Graphics g, Rectangle r, int rad, bool squircle, float alpha,
            bool hasPtr, PointF ptr, float ptrStrength)
        {
            if (r.Width <= 4 || r.Height <= 4 || alpha <= 0.01f) return;

            // 1) 柔和环境浮空投影
            int layers = 6;
            for (int k = layers; k >= 1; k--)
            {
                int sp = Tok.Px(k * 2);
                int a = (int)Math.Round((20f / layers) * alpha * ((layers - k + 1.4f) / layers));
                if (a < 1) a = 1;
                Rectangle sr = new Rectangle(r.X - sp / 2, r.Y + Tok.Px(3) - sp / 4, r.Width + sp, r.Height + sp);
                using (GraphicsPath gp = squircle ? Tok.Squircle(sr, rad + sp / 2) : Tok.Round(sr, rad + sp / 2))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(a, 0, 4, 14)))
                    g.FillPath(sb, gp);
            }

            // 2) 半透明 Apple 液态磨砂玻璃主体
            using (GraphicsPath path = squircle ? Tok.Squircle(r, rad) : Tok.Round(r, rad))
            {
                Color cTop = Tok.P.IsDark
                    ? Tok.Alpha(Tok.H("#1C2538"), 0.80f * alpha)
                    : Tok.Alpha(Color.White, 0.86f * alpha);
                Color cBot = Tok.P.IsDark
                    ? Tok.Alpha(Tok.H("#0E1422"), 0.70f * alpha)
                    : Tok.Alpha(Tok.H("#EAF2FC"), 0.72f * alpha);
                using (LinearGradientBrush fill = new LinearGradientBrush(
                    new Point(r.X, r.Y), new Point(r.X, r.Bottom), cTop, cBot))
                    g.FillPath(fill, path);

                if (hasPtr && ptrStrength > 0.01f)
                    Tok.DrawSpecularOrb(g, path, r, ptr, ptrStrength * alpha, Tok.P.IsDark ? 0.24f : 0.56f);

                // 3) 顶部连续内折射高光弧
                Rectangle inner = Rectangle.Inflate(r, -1, -1);
                if (inner.Width > 6 && inner.Height > 6)
                {
                    using (GraphicsPath inP = squircle ? Tok.Squircle(inner, Math.Max(2, rad - 1)) : Tok.Round(inner, Math.Max(2, rad - 1)))
                    using (LinearGradientBrush rim = new LinearGradientBrush(
                        new Point(inner.X, inner.Y), new Point(inner.X, inner.Bottom),
                        Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.42f : 0.96f) * alpha),
                        Tok.Alpha(Color.White, 0f)))
                    {
                        ColorBlend cb = new ColorBlend(3);
                        cb.Colors = new Color[]
                        {
                            Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.42f : 0.96f) * alpha),
                            Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.08f : 0.24f) * alpha),
                            Tok.Alpha(Color.White, 0f)
                        };
                        cb.Positions = new float[] { 0f, 0.36f, 1f };
                        rim.InterpolationColors = cb;
                        using (Pen rp = new Pen(rim, Math.Max(1f, Tok.Pf(1.2f))))
                            g.DrawPath(rp, inP);
                    }
                }

                // 4) 外层结晶细边框
                Color border = Tok.P.IsDark
                    ? Tok.Alpha(Color.White, 0.26f * alpha)
                    : Tok.Alpha(Color.White, 0.88f * alpha);
                using (Pen bp = new Pen(border, Math.Max(1f, Tok.Pf(1.1f))))
                    g.DrawPath(bp, path);
            }
        }

        // ---- 空格呼出的悬浮 HUD（Spotlight 搜索胶囊 + 右上角液态玻璃 Dock）----
        private void PaintFloatingHud(Graphics g, float hudAlpha)
        {
            PaintSpotlightSearchPill(g, hudAlpha);
            PaintFloatingDock(g, hudAlpha);
        }

        private void PaintSpotlightSearchPill(Graphics g, float hudAlpha)
        {
            Rectangle pill = SearchPillRect();
            int rad = pill.Height / 2;
            float h = _searchHover.Value;
            float f = _searchFocus.Value;

            // 1) 柔和环境浮空阴影
            int layers = 6;
            for (int k = layers; k >= 1; k--)
            {
                int sp = Tok.Px(k * 2);
                int a = (int)Math.Round((22f / layers) * hudAlpha * ((layers - k + 1.4f) / layers));
                if (a < 1) a = 1;
                Rectangle sr = new Rectangle(pill.X - sp / 2, pill.Y + Tok.Px(3) - sp / 4, pill.Width + sp, pill.Height + sp);
                using (GraphicsPath gp = Tok.Round(sr, rad + sp / 2))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(a, 0, 4, 14)))
                    g.FillPath(sb, gp);
            }

            // 2) 聚焦柔光环
            if (f > 0.01f)
            {
                Rectangle glow = Rectangle.Inflate(pill, Tok.Px(2), Tok.Px(2));
                Tok.StrokeRound(g, glow, rad + Tok.Px(2), Tok.Alpha(Tok.P.AccentRing, 0.34f * f * hudAlpha), Math.Max(2f, Tok.Pf(2.8f)));
            }

            // 3) 液态玻璃胶囊底色（与内嵌 SearchInputHost 精确同色同透明，无缝融合）
            Color core = SearchPillCoreColor();
            float glassA = SearchPillGlassAlpha() * hudAlpha;
            using (GraphicsPath gp = Tok.Round(pill, rad))
            {
                using (SolidBrush br = new SolidBrush(Tok.Alpha(core, glassA)))
                    g.FillPath(br, gp);

                if (_hasPtr && h > 0.01f)
                    Tok.DrawSpecularOrb(g, gp, pill, _ptr, h * hudAlpha, Tok.P.IsDark ? 0.16f : 0.38f);

                // 顶部折射内高光弧
                Rectangle inner = Rectangle.Inflate(pill, -1, -1);
                if (inner.Width > 6 && inner.Height > 6)
                {
                    using (GraphicsPath inP = Tok.Round(inner, Math.Max(2, rad - 1)))
                    using (LinearGradientBrush rim = new LinearGradientBrush(
                        new Point(inner.X, inner.Y), new Point(inner.X, inner.Bottom),
                        Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.36f : 0.96f) * hudAlpha),
                        Tok.Alpha(Color.White, 0f)))
                    using (Pen rp = new Pen(rim, Math.Max(1f, Tok.Pf(1.2f))))
                        g.DrawPath(rp, inP);
                }

                // 结晶外边框（聚焦时平滑过渡为 Apple 强调光环）
                Color idleB = Tok.P.IsDark
                    ? Tok.Alpha(Color.White, (0.28f + 0.12f * h) * hudAlpha)
                    : Tok.Alpha(Color.White, 0.92f * hudAlpha);
                Color border = Tok.Mix(idleB, Tok.Alpha(Tok.P.AccentRing, 0.85f * hudAlpha), f);
                using (Pen bp = new Pen(border, Math.Max(1f, Tok.Pf(1.2f))))
                    g.DrawPath(bp, gp);
            }

            // 4) 仅在动画完全静止且原生 SearchInputHost 显示时，按真实 OS 窗口 Bounds 精准挖空（零帧差、零缝隙）
            bool hostVisible = IsHudSettled() && _searchHost != null && !_searchHost.IsDisposed && _searchHost.Visible;
            Rectangle boxR = SearchBoxInnerRect(pill);
            if (hostVisible)
            {
                Rectangle actualPunch = RectangleToClient(_searchHost.Bounds);
                actualPunch.Intersect(pill);
                if (actualPunch.Width > 0 && actualPunch.Height > 0)
                {
                    GraphicsState st = g.Save();
                    try
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        using (SolidBrush punch = new SolidBrush(Color.FromArgb(0, 0, 0, 0)))
                            g.FillRectangle(punch, actualPunch);
                    }
                    finally { g.Restore(st); }
                }
            }
            else
            {
                // 弹出/收起/拖拽期间由同一张分层位图原子绘制文字，保证 60fps 完全同步零错位
                string display = _searchText.Length > 0 ? _searchText : CueText;
                Color tc = _searchText.Length > 0 ? Tok.Alpha(Tok.P.TextPrimary, hudAlpha) : Tok.Alpha(Tok.P.TextMuted, hudAlpha);
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Near;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    using (SolidBrush tb = new SolidBrush(tc))
                        g.DrawString(display, Tok.FBody, tb, boxR, sf);
                }
            }

            // 5) Spotlight 放大镜图标
            Rectangle magR = new Rectangle(pill.X + Tok.Px(12), pill.Y, Tok.Px(22), pill.Height);
            Color magC = Tok.Mix(Tok.P.TextMuted, Tok.P.AccentText, f);
            DrawCenteredText(g, "\uE721", Tok.FIcon, magR, Tok.Alpha(magC, hudAlpha), false);

            // 6) 清除按钮
            if (_searchText.Length > 0)
            {
                Rectangle cr = SearchClearRect(pill);
                float ch = _clearHover.Value;
                Color chip = Tok.Mix(Tok.Alpha(Tok.P.TextMuted, 0.22f * hudAlpha), Tok.Alpha(Tok.P.TextMuted, 0.42f * hudAlpha), ch);
                Tok.FillRound(g, cr, cr.Width / 2, chip);
                DrawCenteredText(g, "\uE711", Tok.FIcon, cr, Tok.Alpha(Tok.Mix(Tok.P.TextMuted, Tok.P.TextPrimary, ch), hudAlpha), false);
            }
        }

        private void PaintFloatingDock(Graphics g, float hudAlpha)
        {
            Rectangle dockR = DockRect();
            int rad = dockR.Height / 2;
            float pres = _dockPresence.Value;
            PointF lensPt = new PointF(_lensX.Value, dockR.Y + dockR.Height * 0.5f);

            PaintLiquidGlassCapsule(g, dockR, rad, false, hudAlpha, pres > 0.01f, lensPt, pres * 0.95f);

            // 流动液态玻璃透镜胶囊
            if (pres > 0.01f && _dockItems.Count > 0)
            {
                Rectangle sample = DockItemRect(dockR, 0);
                float lw = _lensW.Value;
                int lh = sample.Height + Tok.Px(2);
                int lx = (int)Math.Round(_lensX.Value - lw * 0.5f);
                int ly = dockR.Y + (dockR.Height - lh) / 2;
                Rectangle pill = new Rectangle(lx, ly, Math.Max(10, (int)Math.Round(lw)), lh);

                using (GraphicsPath clipP = Tok.Round(Rectangle.Inflate(dockR, -1, -1), Math.Max(2, rad - 1)))
                {
                    GraphicsState st = g.Save();
                    try
                    {
                        g.SetClip(clipP, CombineMode.Intersect);
                        int pr = pill.Height / 2;
                        Color cTop = Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.28f : 0.88f) * pres * hudAlpha);
                        Color cBot = Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.10f : 0.46f) * pres * hudAlpha);
                        using (GraphicsPath gp = Tok.Round(pill, pr))
                        using (LinearGradientBrush br = new LinearGradientBrush(
                            new Point(pill.X, pill.Y), new Point(pill.X, pill.Bottom), cTop, cBot))
                        {
                            g.FillPath(br, gp);
                            Tok.DrawSpecularOrb(g, gp, pill, lensPt, pres * hudAlpha, Tok.P.IsDark ? 0.36f : 0.72f);
                            using (Pen pen = new Pen(Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.42f : 0.96f) * pres * hudAlpha), 1f))
                                g.DrawPath(pen, gp);
                        }
                    }
                    finally { g.Restore(st); }
                }
            }

            // 逐个绘制带高斯非线性级联缩放的 Dock 按钮
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;

                for (int i = 0; i < _dockItems.Count; i++)
                {
                    DockEntry it = _dockItems[i];
                    Rectangle r = DockItemRect(dockR, i);
                    float sc = Math.Max(0.82f, Math.Min(1.32f, it.Scale.Value));
                    float gw = Math.Max(0f, Math.Min(1f, it.Glow.Value));
                    float cx = r.X + r.Width * 0.5f;
                    float cy = r.Y + r.Height * 0.5f;

                    float sw = r.Width * (0.92f + 0.14f * (sc - 1f) * 4f);
                    float sh = r.Height * (0.92f + 0.14f * (sc - 1f) * 4f);
                    Rectangle dr = new Rectangle(
                        (int)Math.Round(cx - sw * 0.5f), (int)Math.Round(cy - sh * 0.5f),
                        Math.Max(6, (int)Math.Round(sw)), Math.Max(6, (int)Math.Round(sh)));
                    int irad = dr.Height / 2;

                    if (gw > 0.02f && !it.Active)
                    {
                        float hr = Math.Max(r.Width, r.Height) * (0.58f + 0.22f * gw);
                        using (GraphicsPath haloP = new GraphicsPath())
                        {
                            haloP.AddEllipse(cx - hr, cy - hr, hr * 2f, hr * 2f);
                            using (PathGradientBrush hbr = new PathGradientBrush(haloP))
                            {
                                hbr.CenterPoint = new PointF(cx, cy);
                                hbr.CenterColor = Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.28f : 0.58f) * gw * hudAlpha);
                                hbr.SurroundColors = new Color[] { Color.FromArgb(0, Color.White) };
                                g.FillPath(hbr, haloP);
                            }
                        }
                    }

                    if (it.Active)
                    {
                        using (GraphicsPath gp = Tok.Round(dr, irad))
                        using (LinearGradientBrush br = new LinearGradientBrush(
                            new Point(dr.X, dr.Y), new Point(dr.X, dr.Bottom),
                            Tok.Alpha(Tok.H("#32A0FF"), 0.92f * hudAlpha), Tok.Alpha(Tok.H("#006CEE"), 0.96f * hudAlpha)))
                        {
                            g.FillPath(br, gp);
                            if (gw > 0.02f) Tok.DrawSpecularOrb(g, gp, dr, lensPt, gw * hudAlpha, 0.42f);
                            using (Pen pen = new Pen(Tok.Alpha(Color.White, (0.48f + 0.28f * gw) * hudAlpha), 1f))
                                g.DrawPath(pen, gp);
                            Tok.DrawRipple(g, gp, dr, it.Ripple);
                        }
                    }
                    else if (it.Ripple.Active)
                    {
                        using (GraphicsPath gp = Tok.Round(dr, irad))
                            Tok.DrawRipple(g, gp, dr, it.Ripple);
                    }

                    Color fg = it.Active ? Tok.Alpha(Color.White, hudAlpha)
                        : Tok.Alpha(Tok.Mix(Tok.P.TextSecondary, Tok.P.TextPrimary, Math.Min(1f, gw * 1.4f)), hudAlpha);
                    GraphicsState gs = g.Save();
                    try
                    {
                        g.TranslateTransform(cx, cy);
                        g.ScaleTransform(sc, sc);
                        using (SolidBrush tb = new SolidBrush(fg))
                            g.DrawString(it.Glyph, Tok.FIcon, tb, 0f, Tok.Pf(0.5f), sf);
                    }
                    finally { g.Restore(gs); }
                }
            }
        }

        private void PaintFloatingBottomPill(Graphics g, float hudAlpha)
        {
            float toastA = Math.Max(0f, Math.Min(1f, _toastFade.Value));
            bool showToast = toastA > 0.02f && _toastText.Length > 0;
            float pillA = showToast ? toastA : hudAlpha;
            if (pillA <= 0.02f) return;

            string msg = showToast
                ? _toastText
                : ((string.IsNullOrEmpty(_statusCountText) ? "" : _statusCountText + "  ·  ") + "空格收起顶栏  ·  拖拽空白处移动");
            if (string.IsNullOrEmpty(msg)) return;

            SizeF sz = g.MeasureString(msg, Tok.FCaption);
            int pw = Math.Min(ClientSize.Width - Tok.Px(36), (int)Math.Ceiling(sz.Width) + Tok.Px(28));
            int ph = Tok.Px(26);
            int yOff = showToast ? (int)Math.Round((1f - toastA) * Tok.Px(8)) : (int)Math.Round((1f - _hudSlide.Value) * Tok.Px(10));
            Rectangle pill = new Rectangle((ClientSize.Width - pw) / 2, ClientSize.Height - ph - Tok.Px(6) + yOff, pw, ph);

            PaintLiquidGlassCapsule(g, pill, ph / 2, false, pillA, false, PointF.Empty, 0f);
            Color fg = showToast ? Tok.Alpha(Tok.P.TextPrimary, pillA) : Tok.Alpha(Tok.P.TextSecondary, pillA);
            DrawCenteredText(g, msg, Tok.FCaption, pill, fg, false);
        }

        // -------------------------------------------------------- 生命周期 ---
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_main.IsExiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                _main.RequestCloseOrHideFromFloating();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_fxRegistered) { Fx.Unregister(this); _fxRegistered = false; }
                if (_toastTimer != null) { try { _toastTimer.Stop(); _toastTimer.Dispose(); } catch { } _toastTimer = null; }
                if (_searchHost != null) { try { _searchHost.Close(); _searchHost.Dispose(); } catch { } _searchHost = null; }
                if (_canvas != null) { try { _canvas.Dispose(); } catch { } _canvas = null; }
                if (_labelBoldFont != null) { try { _labelBoldFont.Dispose(); } catch { } _labelBoldFont = null; }
                _iconInfoCache.Clear();
                if (_tips != null) { try { _tips.Dispose(); } catch { } }
            }
            base.Dispose(disposing);
        }
    }
}
