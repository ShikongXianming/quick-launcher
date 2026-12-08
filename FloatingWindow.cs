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

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UPDATELAYEREDWINDOWINFO
        {
            public int cbSize;
            public IntPtr hdcDst;
            public IntPtr pptDst;
            public IntPtr psize;
            public IntPtr hdcSrc;
            public IntPtr pptSrc;
            public int crKey;
            public IntPtr pblend;
            public int dwFlags;
            public IntPtr prcDirty;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref UPDATELAYEREDWINDOWINFO pULWInfo);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint iUsage,
            out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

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
            public Spring Hover = new Spring(0f, 280f, 26f);
            public Spring Lift = new Spring(0f, 320f, 22f);
            public Spring IconScale = new Spring(1f, 340f, 22f);
            public Spring TiltX = new Spring(0f, 260f, 22f);
            public Spring TiltY = new Spring(0f, 260f, 22f);
            public Ripple Ripple = new Ripple();
            public Anim Burst = new Anim(0f);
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

            public void SetLiveBgColor(Color bg, Color fg)
            {
                Color opaqueBg = Color.FromArgb(255, bg.R, bg.G, bg.B);
                if (BackColor != opaqueBg) BackColor = opaqueBg;
                if (_box.BackColor != opaqueBg) _box.BackColor = opaqueBg;
                if (_box.ForeColor != fg) _box.ForeColor = fg;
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

        // 持久 Win32 DIBSection 分层画布（零逐帧 GetHbitmap 拷贝）+ 静态网格离屏缓存（支持 prcDirty 脏区局部提交，稳定 60-120fps）
        private IntPtr _dibDc = IntPtr.Zero;
        private IntPtr _dibHbm = IntPtr.Zero;
        private IntPtr _dibOldHbm = IntPtr.Zero;
        private IntPtr _dibBits = IntPtr.Zero;
        private int _dibW, _dibH;
        private Bitmap _canvas;
        private Bitmap _gridLayerBmp;
        private Bitmap _desktopScreenBmp;
        private Point _desktopOrigin;
        private Bitmap _pillSceneBmp;
        private Bitmap _searchSceneBmp;
        private Bitmap _dockLensSrc;
        private bool _gridLayerDirty = true;
        private bool _fullDirty = true;
        private Rectangle _lastGridDirty;
        private bool _fxRegistered;
        private bool _dirty = true;
        private bool _hidingToTray;

        private readonly Anim _winFade = new Anim(1f);

        // HUD（空格呼出：bilalgursen/liquid-glass 无字一体搜索胶囊 + 右上角液态玻璃 Dock）
        private bool _hudOpen;
        private bool _pendingSearchFocus;
        private readonly Anim _hudFade = new Anim(0f);
        private readonly Spring _hudSlide = new Spring(0f, 520f, 46f);
        private readonly Anim _searchHover = new Anim(0f);
        private readonly Anim _searchFocus = new Anim(0f);
        private readonly Anim _clearHover = new Anim(0f);
        private readonly Spring _clearDrop = new Spring(0f, 220f, 22f); // 右侧清除水滴分离/融合弹簧（对标 GlassInput dropletOut/In）
        private readonly Spring _magSlide = new Spring(0f, 360f, 26f);  // 放大镜居中(0) ↔ 左侧(1) 弹簧滑移
        private readonly Anim _searchShimmer = new Anim(0f);            // 聚焦/呼出棱镜流光掠边
        private SearchInputHost _searchHost;
        private string _searchText = "";
        private const string CueText = "";

        // 空间级联入场动效（极速轻量，播完即止 0% CPU）
        private long _cascadeStartMs = -1;
        private bool _cascadeActive;

        // 图标透明度与亮度分析缓存 + 方案 1 透明镂空图标的局部真实桌面折射水晶壳缓存
        private struct IconVisualInfo
        {
            public bool TransparentBg;
            public float AvgLuma;
        }
        private readonly Dictionary<Bitmap, IconVisualInfo> _iconInfoCache = new Dictionary<Bitmap, IconVisualInfo>();
        private readonly Dictionary<string, Bitmap> _labelBmpCache = new Dictionary<string, Bitmap>();
        private readonly Dictionary<string, Bitmap> _spatialTileCache = new Dictionary<string, Bitmap>();
        private Font _labelBoldFont;

        // 方案 A：全局唯一游走液态玻璃光垫（内容坐标系，随滚动严丝合缝，带速度拉伸与主色平滑过渡）
        private readonly Spring _pillX = new Spring(0f, 340f, 25f);
        private readonly Spring _pillY = new Spring(0f, 340f, 25f);
        private readonly Spring _pillW = new Spring(96f, 340f, 25f);
        private readonly Spring _pillH = new Spring(110f, 340f, 25f);
        private readonly Spring _pillAlpha = new Spring(0f, 280f, 26f);
        private readonly Spring _pillR = new Spring(255f, 240f, 26f);
        private readonly Spring _pillG = new Spring(255f, 240f, 26f);
        private readonly Spring _pillB = new Spring(255f, 240f, 26f);
        private bool _pillInit;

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
        private int _oneLineH;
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
                _clearDrop.To(_searchText.Length > 0 ? 1f : 0f, true);
                _magSlide.To((IsSearchInputFocused || _searchText.Length > 0) ? 1f : 0f, true);
                if (SearchTextChanged != null) SearchTextChanged(this, _searchText);
                MarkFullDirty();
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
            MarkFullDirty();
        }

        public Rectangle DockItemScreenRect(int index)
        {
            Rectangle dockR = DockRect();
            if (index < 0 || index >= _dockItems.Count) return RectangleToScreen(dockR);
            Rectangle r = DockItemRect(dockR, index);
            return RectangleToScreen(r);
        }

        public void SetSearchTextSilent(string text)
        {
            _searchText = text ?? "";
            _clearDrop.To(_searchText.Length > 0 ? 1f : 0f, true);
            _magSlide.To((IsSearchInputFocused || _searchText.Length > 0) ? 1f : 0f, true);
            if (_searchHost != null && !_searchHost.IsDisposed) _searchHost.Value = _searchText;
            MarkFullDirty();
        }

        public void SetStatusCount(string text)
        {
            _statusCountText = text ?? "";
            MarkFullDirty();
        }

        public void ShowToast(string text)
        {
            _toastText = text ?? "";
            if (_toastText.Length == 0)
            {
                _toastFade.To(0f, 180, Ease.Standard);
                MarkFullDirty();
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
                    MarkFullDirty();
                };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
            MarkFullDirty();
        }

        private void ClearLabelCache()
        {
            foreach (Bitmap b in _labelBmpCache.Values) { try { b.Dispose(); } catch { } }
            _labelBmpCache.Clear();
        }

        private void ClearSpatialTileCache()
        {
            foreach (Bitmap b in _spatialTileCache.Values) { try { b.Dispose(); } catch { } }
            _spatialTileCache.Clear();
        }

        private void TriggerCascade()
        {
            if (Fx.ReducedMotion || _items.Count == 0)
            {
                _cascadeActive = false;
                _cascadeStartMs = -1;
                return;
            }
            _cascadeStartMs = Fx.NowMs;
            _cascadeActive = true;
            MarkFullDirty();
        }

        private float CascadeProgress(int index)
        {
            if (!_cascadeActive || _cascadeStartMs < 0) return 1f;
            int col = index % Math.Max(1, _cols);
            int row = index / Math.Max(1, _cols);
            int wave = Math.Min(10, col + row);
            float delay = wave * 16f;
            float elapsed = (float)(Fx.NowMs - _cascadeStartMs) - delay;
            if (elapsed <= 0f) return 0f;
            const float dur = 210f;
            if (elapsed >= dur) return 1f;
            return Ease.Pop(elapsed / dur);
        }

        public void RefreshDesktopBackdropLive()
        {
            if (!Visible)
            {
                CaptureDesktopBackdrop(false);
                ClearSpatialTileCache();
                ClearLabelCache();
                return;
            }
            bool wasHud = _hudOpen;
            if (wasHud) HideSearchHost();
            Hide();
            CaptureDesktopBackdrop(true);
            ClearSpatialTileCache();
            ClearLabelCache();
            Show();
            RenderAndPresent(true);
            if (wasHud) SyncSearchHost(true);
            Native.SetForegroundWindow(Handle);
            Activate();
        }

        public void SetItems(List<AppItem> items, int iconSize, bool showLabels, int gapLogical, bool autoColumns, int fixedColumns)
        {
            _items = items ?? new List<AppItem>();
            _iconInfoCache.Clear();
            ClearLabelCache();
            ClearSpatialTileCache();
            _fx.Clear();
            for (int i = 0; i < _items.Count; i++) _fx.Add(new CellFx());

            _iconSize = Math.Max(Tok.Px(24), iconSize);
            _showLabels = showLabels;
            _gapLogical = gapLogical;
            _autoCols = autoColumns;
            _fixedCols = fixedColumns;
            _hover = -1;
            _press = -1;
            _pillInit = false;
            _pillAlpha.Jump(0f);
            _gridLayerDirty = true;
            _fullDirty = true;

            RecalcGrid();
            RelayoutGrid();
            if (_selected >= _items.Count) _selected = _items.Count - 1;
            UpdatePillTarget();
            TriggerCascade();
            MarkFullDirty();
        }

        public void SetIconSizeFast(int iconSize)
        {
            int next = Math.Max(Tok.Px(24), iconSize);
            if (_iconSize == next) return;
            _iconSize = next;
            _pillInit = false;
            _gridLayerDirty = true;
            ClearLabelCache();
            if (!LiquidLens.FastResizeMode) ClearSpatialTileCache();
            RecalcGrid();
            RelayoutGrid();
            UpdatePillTarget();
            MarkFullDirty();
        }

        public void CaptureDesktopBackdrop(bool waitDwm)
        {
            if (Visible) return;
            try
            {
                if (waitDwm)
                {
                    Application.DoEvents();
                    Fx.FlushDwmOnce();
                }
                Screen scr = Screen.FromPoint(new Point(
                    Location.X + Math.Max(1, Width) / 2,
                    Location.Y + Math.Max(1, Height) / 2));
                Rectangle sb = scr.Bounds;
                if (sb.Width <= 0 || sb.Height <= 0) return;

                if (_desktopScreenBmp == null || _desktopScreenBmp.Width != sb.Width || _desktopScreenBmp.Height != sb.Height)
                {
                    if (_desktopScreenBmp != null) { try { _desktopScreenBmp.Dispose(); } catch { } }
                    _desktopScreenBmp = new Bitmap(sb.Width, sb.Height, PixelFormat.Format32bppRgb);
                }
                _desktopOrigin = sb.Location;
                using (Graphics cg = Graphics.FromImage(_desktopScreenBmp))
                    cg.CopyFromScreen(sb.X, sb.Y, 0, 0, sb.Size, CopyPixelOperation.SourceCopy);
            }
            catch
            {
                if (_desktopScreenBmp != null) { try { _desktopScreenBmp.Dispose(); } catch { } _desktopScreenBmp = null; }
            }
        }

        private bool BlitDesktopSlice(Graphics dst, Rectangle clientSlice)
        {
            if (_desktopScreenBmp == null) return false;
            int sx = Left + clientSlice.X - _desktopOrigin.X;
            int sy = Top + clientSlice.Y - _desktopOrigin.Y;
            Rectangle src = new Rectangle(sx, sy, clientSlice.Width, clientSlice.Height);
            Rectangle bounds = new Rectangle(0, 0, _desktopScreenBmp.Width, _desktopScreenBmp.Height);
            Rectangle inter = Rectangle.Intersect(src, bounds);
            if (inter.Width <= 0 || inter.Height <= 0) return false;
            dst.CompositingMode = CompositingMode.SourceCopy;
            if (inter != src) dst.Clear(Tok.P.IsDark ? Tok.H("#141926") : Tok.H("#E6EEF8"));
            dst.DrawImage(_desktopScreenBmp,
                new Rectangle(inter.X - src.X, inter.Y - src.Y, inter.Width, inter.Height),
                inter, GraphicsUnit.Pixel);
            return true;
        }

        public void SetLayout(int gapLogical, bool autoColumns, int fixedColumns, bool showLabels)
        {
            _gapLogical = gapLogical;
            _autoCols = autoColumns;
            _fixedCols = fixedColumns;
            _showLabels = showLabels;
            ClearLabelCache();
            _pillInit = false;
            _gridLayerDirty = true;
            RecalcGrid();
            RelayoutGrid();
            UpdatePillTarget();
            MarkFullDirty();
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
            UpdatePillTarget();
            MarkDirty();
        }

        public void MoveSelection(int dx, int dy)
        {
            if (_items.Count == 0) return;
            _kbdNav = true;
            if (_selected < 0) { SetSelected(0); UpdatePillTarget(); EnsureVisible(0); return; }
            int col = _selected % _cols, row = _selected / _cols;
            col += dx; row += dy;
            if (col < 0) col = 0;
            if (col > _cols - 1) col = _cols - 1;
            if (row < 0) row = 0;
            int idx = row * _cols + col;
            if (idx >= _items.Count) idx = _items.Count - 1;
            SetSelected(idx);
            UpdatePillTarget();
            EnsureVisible(idx);
        }

        public void ApplyTheme()
        {
            if (_searchHost != null && !_searchHost.IsDisposed)
            {
                _searchHost.ApplyThemeColors();
                _searchHost.SetCue(CueText);
            }
            ClearLabelCache();
            ClearSpatialTileCache();
            _gridLayerDirty = true;
            RecalcGrid();
            MarkFullDirty();
        }

        public void RefreshView()
        {
            ClearSpatialTileCache();
            _gridLayerDirty = true;
            MarkFullDirty();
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
                CaptureDesktopBackdrop(false);
                ClearSpatialTileCache();
                ClearLabelCache();
                TriggerCascade();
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
                _magSlide.To((focusTarget || _searchText.Length > 0) ? 1f : 0f, true);
                if (!Fx.ReducedMotion)
                {
                    _searchShimmer.Jump(0f);
                    _searchShimmer.To(1f, 520, Ease.Standard);
                }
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
                _magSlide.To(_searchText.Length > 0 ? 1f : 0f, true);
                _hudFade.To(0f, 130, Ease.Standard);
                _hudSlide.To(0f, true);
                HideSearchHost();
                if (focusTarget && Visible)
                {
                    try { Native.SetForegroundWindow(Handle); Activate(); } catch { }
                }
            }
            MarkFullDirty();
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
            _magSlide.To((focused || _searchText.Length > 0) ? 1f : 0f, true);
            if (focused && !Fx.ReducedMotion)
            {
                _searchShimmer.Jump(0f);
                _searchShimmer.To(1f, 500, Ease.Standard);
            }
            MarkFullDirty();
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
        private int TopHudH { get { return Tok.Px(68); } }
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
            int searchH = Tok.Px(44);
            int maxRight = dockR.X - Tok.Px(14);
            int avail = Math.Max(Tok.Px(180), maxRight - pad);
            int idealW = Math.Min(Tok.Px(480), avail);
            // 尽量居中（对标 macOS Spotlight），窄屏自动向左让位不与右上角 Dock 碰撞
            int x = (ClientSize.Width - idealW) / 2;
            if (x + idealW > maxRight) x = maxRight - idealW;
            if (x < pad) x = pad;
            int y = (TopHudH - searchH) / 2 + HudYOffset();
            return new Rectangle(x, y, Math.Max(Tok.Px(160), idealW), searchH);
        }

        private Rectangle SearchClearRect(Rectangle pill)
        {
            // 对标 bilalgursen/liquid-glass GlassInput：清除按钮为右侧独立分离出的 H×H 液态玻璃水滴
            int h = pill.Height;
            return new Rectangle(pill.Right - h, pill.Y, h, h);
        }

        private RectangleF SearchBodyRectF(Rectangle pill)
        {
            float drop = Math.Max(0f, Math.Min(1.12f, _clearDrop.Value));
            float apart = pill.Height + Tok.Pf(8f);
            float shrink = apart * drop;
            float w = Math.Max(Tok.Pf(120f), pill.Width - shrink);
            return new RectangleF(pill.X, pill.Y, w, pill.Height);
        }

        private Rectangle SearchBoxInnerRect(Rectangle pill)
        {
            RectangleF body = SearchBodyRectF(pill);
            int leftPad = Tok.Px(40);
            int rightPad = Tok.Px(16);
            int bh = _searchHost != null ? _searchHost.PreferredHeight : Tok.Px(20);
            int y = pill.Y + (pill.Height - bh) / 2 + Tok.Px(1);
            int w = Math.Max(Tok.Px(40), (int)Math.Floor(body.Width) - leftPad - rightPad);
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
                Size one = TextRenderer.MeasureText("名称", _labelBoldFont,
                    new Size(Tok.Px(600), Tok.Px(600)),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                Size two = TextRenderer.MeasureText("名称\n名称", _labelBoldFont,
                    new Size(Tok.Px(600), Tok.Px(600)),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                _oneLineH = one.Height + Tok.Px(2);
                _labelH = two.Height + Tok.Px(4);
            }
            else { _oneLineH = 0; _labelH = 0; }

            int padTop = Tok.Px(12);
            int padBot = Tok.Px(8);
            int gapLabel = Tok.Px(6);
            _tw = Math.Max(_iconSize + Tok.Px(26), Tok.Px(90));
            _th = padTop + _iconSize + (_showLabels ? gapLabel + _labelH : Tok.Px(6)) + padBot;
            _pad = Tok.Px(28);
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
            int iy = cell.Y + Tok.Px(12);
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
                fx.IconScale.To(0.93f, true);
            }
            else if (idx == _hover)
            {
                fx.Lift.To(-2.5f, true);
                fx.IconScale.To(1.07f, true);
            }
            else
            {
                fx.Lift.To(0f, true);
                fx.IconScale.To(1f, true);
                fx.TiltX.To(0f, true);
                fx.TiltY.To(0f, true);
            }
        }

        private void UpdateCellTilt(int idx, PointF pt)
        {
            if (idx < 0 || idx >= _fx.Count) return;
            Rectangle cell = CellRect(idx);
            float cx = cell.X + cell.Width * 0.5f;
            float cy = cell.Y + Tok.Px(12) + _iconSize * 0.5f;
            float half = Math.Max(16f, _iconSize * 0.58f);
            float tx = (pt.X - cx) / half;
            float ty = (pt.Y - cy) / half;
            if (tx < -0.55f) tx = -0.55f; else if (tx > 0.55f) tx = 0.55f;
            if (ty < -0.55f) ty = -0.55f; else if (ty > 0.55f) ty = 0.55f;
            _fx[idx].TiltX.To(tx, true);
            _fx[idx].TiltY.To(ty, true);
        }

        private int EstimateLabelVisualH(int idx)
        {
            if (!_showLabels || _labelH <= 0 || idx < 0 || idx >= _items.Count) return 0;
            string name = _items[idx].Name;
            if (string.IsNullOrEmpty(name)) return _oneLineH;
            int w = TextRenderer.MeasureText(name, _labelBoldFont ?? _labelFont,
                new Size(Tok.Px(600), Tok.Px(100)), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            return w <= _tw + Tok.Px(2) ? _oneLineH : _labelH;
        }

        private void UpdatePillTarget()
        {
            int target = _hover >= 0 ? _hover : (_kbdNav && _selected >= 0 ? _selected : -1);
            if (target >= 0 && target < _items.Count)
            {
                int col = target % Math.Max(1, _cols);
                int row = target / Math.Max(1, _cols);
                int left = GridLeft();
                float cellX = left + col * (_tw + _gap);
                float cellY = _pad + row * (_th + _gap);
                // 视觉居中：按实际图标顶部与 1/2 行文字底部的精确中点对称包覆，消除上紧下松错觉
                float visTop = cellY + Tok.Px(12);
                int actLabelH = EstimateLabelVisualH(target);
                float visBot = visTop + _iconSize + (_showLabels && actLabelH > 0 ? Tok.Px(6) + actLabelH : 0f);
                float padV = Tok.Px(18);
                float targetW = Math.Max(_tw + Tok.Px(22), _iconSize + Tok.Px(48));
                float targetH = (visBot - visTop) + padV * 2f;
                float cx = cellX + (_tw - targetW) * 0.5f;
                float cy = (visTop + visBot) * 0.5f - targetH * 0.5f;
                Color tone = _items[target].GlowColor.IsEmpty ? Color.White : _items[target].GlowColor;

                if (!_pillInit || _pillAlpha.Value <= 0.04f)
                {
                    _pillX.Jump(cx);
                    _pillY.Jump(cy);
                    _pillW.Jump(targetW);
                    _pillH.Jump(targetH);
                    _pillR.Jump(tone.R);
                    _pillG.Jump(tone.G);
                    _pillB.Jump(tone.B);
                    _pillInit = true;
                }
                else
                {
                    _pillX.To(cx, true);
                    _pillY.To(cy, true);
                    _pillW.To(targetW, true);
                    _pillH.To(targetH, true);
                    _pillR.To(tone.R, false);
                    _pillG.To(tone.G, false);
                    _pillB.To(tone.B, false);
                }
                _pillAlpha.To(1f, false);
            }
            else
            {
                _pillAlpha.To(0f, false);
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
                MarkFullDirty();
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
                MarkFullDirty();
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
                    MarkFullDirty();
                    return;
                }
            }

            // 3) 检查悬浮图标网格（方案 A+B：游走液态光垫 + 3D 视差微倾）
            int idx = HitGridIndex(e.Location);
            if (idx != _hover)
            {
                int prev = _hover;
                _hover = idx;
                _kbdNav = false;
                if (prev >= 0 && prev < _fx.Count)
                {
                    _fx[prev].Hover.To(0f, false);
                    UpdateCellSpring(prev);
                }
                if (_hover >= 0)
                {
                    _fx[_hover].Hover.To(1f, false);
                    UpdateCellSpring(_hover);
                    UpdateCellTilt(_hover, _ptr);
                    SetSelected(_hover);
                }
                UpdatePillTarget();
                Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                MarkDirty();
            }
            else if (_hover >= 0)
            {
                UpdateCellTilt(_hover, _ptr);
                MarkDirty();
            }
        }

        private void ClearGridHover()
        {
            if (_hover >= 0 && _hover < _fx.Count)
            {
                _fx[_hover].Hover.To(0f, false);
                UpdateCellSpring(_hover);
                _hover = -1;
                UpdatePillTarget();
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
                if (moved)
                {
                    _gridLayerDirty = true;
                    ClearLabelCache();
                    ClearSpatialTileCache();
                    if (_hudOpen) SyncSearchHost(true);
                    MarkFullDirty();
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
                if (pressedIdx < _fx.Count)
                {
                    UpdateCellSpring(pressedIdx);
                    _fx[pressedIdx].IconScale.Nudge(0f, 1.8f, true);
                }
                int idx = HitGridIndex(e.Location);
                if (idx >= 0 && idx == pressedIdx)
                {
                    if (pressedIdx < _fx.Count && !Fx.ReducedMotion)
                    {
                        _fx[pressedIdx].Burst.Jump(0f);
                        _fx[pressedIdx].Burst.To(1f, 340, Ease.Pop);
                    }
                    SetSelected(idx);
                    if (ActivateItem != null) ActivateItem(this, EventArgs.Empty);
                }
                MarkDirty();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Control) == Keys.Control)
            {
                _main.NudgeIconSizeByWheel(e.Delta > 0 ? 6 : -6);
                return;
            }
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
            _gridLayerDirty = true;
            _fullDirty = true;
            RelayoutGrid();
            SyncSearchHost(false);
            MarkFullDirty();
            if (Visible && IsHandleCreated) RenderAndPresent(true);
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

        private void MarkFullDirty()
        {
            _fullDirty = true;
            _dirty = true;
            if (Visible && IsHandleCreated) Fx.Request();
        }

        public bool FxStep(long now)
        {
            if (!Visible || IsDisposed) return false;
            bool changed = false;
            bool needFull = _fullDirty;

            if (_winFade.Step(now))
            {
                changed = true; needFull = true;
                if (_hidingToTray && _winFade.Value <= 0.02f)
                {
                    _hidingToTray = false;
                    HideSearchHost();
                    Hide();
                    return false;
                }
            }
            if (_hudFade.Step(now)) { changed = true; needFull = true; }
            if (_hudSlide.Step(now)) { changed = true; needFull = true; }
            if (_searchHover.Step(now)) { changed = true; needFull = true; }
            if (_searchFocus.Step(now)) { changed = true; needFull = true; }
            if (_clearHover.Step(now)) { changed = true; needFull = true; }
            if (_clearDrop.Step(now)) { changed = true; needFull = true; }
            if (_magSlide.Step(now)) { changed = true; needFull = true; }
            if (_searchShimmer.Step(now)) { changed = true; needFull = true; }
            if (_toastFade.Step(now)) { changed = true; needFull = true; }
            if (_scroll.Step(now)) { changed = true; needFull = true; _gridLayerDirty = true; }
            if (_bar.Step(now)) { changed = true; needFull = true; }

            if (_cascadeActive)
            {
                changed = true;
                needFull = true;
                if (now - _cascadeStartMs >= 420)
                    _cascadeActive = false;
            }

            if (_lensX.Step(now)) { changed = true; needFull = true; }
            if (_lensW.Step(now)) { changed = true; needFull = true; }
            if (_dockPresence.Step(now)) { changed = true; needFull = true; }
            for (int i = 0; i < _dockItems.Count; i++)
            {
                if (_dockItems[i].Scale.Step(now)) { changed = true; needFull = true; }
                if (_dockItems[i].Glow.Step(now)) { changed = true; needFull = true; }
                if (_dockItems[i].Ripple.Step(now)) { changed = true; needFull = true; }
            }

            if (_pillX.Step(now)) changed = true;
            if (_pillY.Step(now)) changed = true;
            if (_pillW.Step(now)) changed = true;
            if (_pillH.Step(now)) changed = true;
            if (_pillAlpha.Step(now)) changed = true;
            if (_pillR.Step(now)) changed = true;
            if (_pillG.Step(now)) changed = true;
            if (_pillB.Step(now)) changed = true;

            for (int i = 0; i < _fx.Count; i++)
            {
                if (_fx[i].Hover.Step(now)) changed = true;
                if (_fx[i].Lift.Step(now)) changed = true;
                if (_fx[i].IconScale.Step(now)) changed = true;
                if (_fx[i].TiltX.Step(now)) changed = true;
                if (_fx[i].TiltY.Step(now)) changed = true;
                if (_fx[i].Ripple.Step(now)) changed = true;
                if (_fx[i].Burst.Step(now)) changed = true;
            }

            if (changed || _dirty)
            {
                _dirty = false;
                _fullDirty = false;
                if (_hudOpen && !_hudFade.Busy && Math.Abs(_hudSlide.Value - 1f) < 0.025f)
                {
                    _hudFade.Jump(1f);
                    _hudSlide.Jump(1f);
                }
                SyncSearchHost(_hudOpen && !_hudFade.Busy && !_hudSlide.Busy);
                RenderAndPresent(needFull);
            }
            return changed;
        }

        // -------------------------------------------------------- Per-Pixel Alpha 高速 DIBSection 管线 ---
        internal static Color SearchPillCoreColor()
        {
            return Tok.P.IsDark ? Tok.H("#172033") : Tok.H("#F5F9FF");
        }

        private static float SearchPillGlassAlpha()
        {
            return Tok.P.IsDark ? 0.86f : 0.88f;
        }

        private void DisposeDibSurface()
        {
            if (_canvas != null) { try { _canvas.Dispose(); } catch { } _canvas = null; }
            if (_dibDc != IntPtr.Zero)
            {
                if (_dibOldHbm != IntPtr.Zero) { try { SelectObject(_dibDc, _dibOldHbm); } catch { } _dibOldHbm = IntPtr.Zero; }
                if (_dibHbm != IntPtr.Zero) { try { Native.DeleteObject(_dibHbm); } catch { } _dibHbm = IntPtr.Zero; }
                try { DeleteDC(_dibDc); } catch { }
                _dibDc = IntPtr.Zero;
            }
            _dibBits = IntPtr.Zero;
            _dibW = _dibH = 0;
        }

        private void EnsureCanvas()
        {
            int w = Math.Max(1, ClientSize.Width);
            int h = Math.Max(1, ClientSize.Height);
            if (_canvas != null && _dibDc != IntPtr.Zero && _dibW == w && _dibH == h) return;

            DisposeDibSurface();
            if (_gridLayerBmp != null) { try { _gridLayerBmp.Dispose(); } catch { } _gridLayerBmp = null; }
            _gridLayerDirty = true;
            _fullDirty = true;
            _lastGridDirty = Rectangle.Empty;

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            try
            {
                _dibDc = CreateCompatibleDC(screenDc);
                BITMAPINFOHEADER bmi = new BITMAPINFOHEADER();
                bmi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                bmi.biWidth = w;
                bmi.biHeight = -h; // top-down DIB，与 GDI+ Bitmap 行序 100% 一致
                bmi.biPlanes = 1;
                bmi.biBitCount = 32;
                bmi.biCompression = 0; // BI_RGB
                _dibHbm = CreateDIBSection(_dibDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
                if (_dibHbm != IntPtr.Zero && _dibBits != IntPtr.Zero)
                {
                    _dibOldHbm = SelectObject(_dibDc, _dibHbm);
                    _canvas = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _dibBits);
                    _dibW = w;
                    _dibH = h;
                    return;
                }
            }
            finally
            {
                if (screenDc != IntPtr.Zero) { try { Native.ReleaseDC(IntPtr.Zero, screenDc); } catch { } }
            }

            // 兜底：若 DIBSection 失败则回退普通内存位图
            DisposeDibSurface();
            _canvas = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        }

        // 方案 1（visionOS 空间悬浮）：彻底零大背景板覆盖！
        // _gridLayerBmp 保持视觉 100% 透明（Alpha=1 保留鼠标空白拖拽与滚轮命中），真实桌面完整裸露在每个图标之间。
        private void EnsureGridLayer()
        {
            int w = Math.Max(1, ClientSize.Width);
            int h = Math.Max(1, ClientSize.Height);
            if (_gridLayerBmp == null || _gridLayerBmp.Width != w || _gridLayerBmp.Height != h)
            {
                if (_gridLayerBmp != null) { try { _gridLayerBmp.Dispose(); } catch { } }
                _gridLayerBmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                _gridLayerDirty = true;
            }
            if (!_gridLayerDirty) return;
            _gridLayerDirty = false;

            using (Graphics gg = Graphics.FromImage(_gridLayerBmp))
            {
                gg.CompositingMode = CompositingMode.SourceCopy;
                gg.Clear(Color.FromArgb(1, 0, 0, 0));
            }
        }

        // 逐图标直接采样真实桌面背景亮度（0..1 > 0.54 视为亮底），支持跨左白右黑桌面独立自适应文字与游走透镜！
        private bool IsDesktopBrightAt(Rectangle clientRect)
        {
            if (_desktopScreenBmp == null) return !Tok.P.IsDark;
            try
            {
                int w = _desktopScreenBmp.Width, h = _desktopScreenBmp.Height;
                if (w < 2 || h < 2) return !Tok.P.IsDark;
                int baseX = Left + clientRect.X - _desktopOrigin.X;
                int baseY = Top + clientRect.Y - _desktopOrigin.Y;
                float lumSum = 0f;
                int count = 0;
                for (int gy = 0; gy < 2; gy++)
                {
                    int sy = baseY + (int)((gy + 0.5f) * clientRect.Height * 0.5f);
                    if (sy < 0) sy = 0; else if (sy >= h) sy = h - 1;
                    for (int gx = 0; gx < 3; gx++)
                    {
                        int sx = baseX + (int)((gx + 0.5f) * clientRect.Width / 3f);
                        if (sx < 0) sx = 0; else if (sx >= w) sx = w - 1;
                        Color c = _desktopScreenBmp.GetPixel(sx, sy);
                        lumSum += (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;
                        count++;
                    }
                }
                return count > 0 ? (lumSum / count) > 0.54f : !Tok.P.IsDark;
            }
            catch { return !Tok.P.IsDark; }
        }

        private bool IsCellAnimating(int i)
        {
            if (i < 0 || i >= _fx.Count) return false;
            CellFx fx = _fx[i];
            return i == _hover || i == _press || fx.Hover.Value > 0.015f
                || Math.Abs(fx.Lift.Value) > 0.25f || Math.Abs(fx.IconScale.Value - 1f) > 0.004f
                || Math.Abs(fx.TiltX.Value) > 0.006f || Math.Abs(fx.TiltY.Value) > 0.006f
                || fx.Ripple.Active || fx.Burst.Busy;
        }

        private RectangleF CurrentPillRectF()
        {
            float speedX = Math.Min(Tok.Pf(14f), Math.Abs(_pillX.Velocity) * 0.012f);
            float speedY = Math.Min(Tok.Pf(10f), Math.Abs(_pillY.Velocity) * 0.012f);
            float pw = _pillW.Value + speedX - speedY * 0.20f;
            float ph = _pillH.Value + speedY - speedX * 0.16f;
            float screenY = GridTop + _pillY.Value - ScrollOffset;
            return new RectangleF(
                _pillX.Value - (pw - _pillW.Value) * 0.5f,
                screenY - (ph - _pillH.Value) * 0.5f,
                pw, ph);
        }

        private void RenderAndPresent() { RenderAndPresent(true); }

        private void RenderAndPresent(bool fullRepaint)
        {
            if (IsDisposed || !IsHandleCreated || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            EnsureCanvas();
            bool rebuiltGrid = _gridLayerDirty;
            EnsureGridLayer();
            if (rebuiltGrid || _dibDc == IntPtr.Zero) fullRepaint = true;

            Rectangle gridClip = new Rectangle(0, Math.Max(0, GridTop - Tok.Px(6)), ViewWidth, Math.Min(ClientSize.Height - Math.Max(0, GridTop - Tok.Px(6)), GridHeight + Tok.Px(12)));
            float pillA = Math.Max(0f, Math.Min(1f, _pillAlpha.Value));

            // 计算本帧发生变化的脏区（局部更新时只提交脏区，且按原子方式重绘所有相交图标，绝无残影错位！）
            Rectangle activeDirty = Rectangle.Empty;
            if (pillA > 0.01f)
                activeDirty = Rectangle.Inflate(Rectangle.Round(CurrentPillRectF()), Tok.Px(34), Tok.Px(34));

            for (int i = 0; i < _fx.Count; i++)
            {
                if (!IsCellAnimating(i)) continue;
                Rectangle cr = Rectangle.Inflate(CellRect(i), Tok.Px(32), Tok.Px(32));
                activeDirty = activeDirty.IsEmpty ? cr : Rectangle.Union(activeDirty, cr);
            }

            Rectangle dirty = Rectangle.Empty;
            if (!fullRepaint)
            {
                dirty = _lastGridDirty.IsEmpty ? activeDirty : (activeDirty.IsEmpty ? _lastGridDirty : Rectangle.Union(_lastGridDirty, activeDirty));
                dirty.Intersect(gridClip);
                dirty.Intersect(ClientRectangle);
                if (dirty.Width <= 0 || dirty.Height <= 0)
                {
                    _lastGridDirty = activeDirty;
                    return;
                }
            }
            _lastGridDirty = activeDirty;

            using (Graphics g = Graphics.FromImage(_canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                if (fullRepaint)
                {
                    // 全量帧：保持背景 100% 透明裸露真实桌面，一次性绘出所有悬浮图标、光垫与 HUD
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(_gridLayerBmp, 0, 0);
                    g.CompositingMode = CompositingMode.SourceOver;

                    if (_items.Count == 0)
                        PaintFloatingEmpty(g);
                    else
                        PaintFloatingGridAtomic(g, gridClip);

                    PaintFloatingScrollbar(g);

                    float hudAlpha = Math.Max(0f, Math.Min(1f, _hudFade.Value));
                    if (hudAlpha > 0.01f)
                        PaintFloatingHud(g, hudAlpha);
                    PaintFloatingBottomPill(g, hudAlpha);
                }
                else
                {
                    // 原子局部增量帧：仅清一次 dirty 为透明底层 -> 绘制全部相交图标 -> 叠加光学折射光垫
                    g.SetClip(dirty);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(_gridLayerBmp, dirty, dirty, GraphicsUnit.Pixel);
                    g.CompositingMode = CompositingMode.SourceOver;

                    if (_items.Count > 0)
                        PaintFloatingGridAtomic(g, dirty);
                }
            }

            byte masterA = (byte)Math.Round(Math.Max(0f, Math.Min(1f, _winFade.Value)) * 255f);
            CommitLayeredBitmap(fullRepaint ? Rectangle.Empty : dirty, masterA);
        }

        // 零残影原子网格渲染器（方案 1 · visionOS 空间悬浮）：彻底零大背景板、快速甩动鼠标每个图标 100% 完整无错位！
        private void PaintFloatingGridAtomic(Graphics g, Rectangle dirty)
        {
            if (_items.Count == 0) return;

            GraphicsState st = g.Save();
            try
            {
                g.SetClip(dirty, CombineMode.Intersect);

                int rowH = Math.Max(1, _th + _gap);
                int off = ScrollOffset;
                int firstRow = Math.Max(0, (off + (dirty.Top - GridTop) - _pad - Tok.Px(32)) / rowH - 1);
                int lastRow = Math.Min(RowCount() - 1, (off + (dirty.Bottom - GridTop) - _pad + Tok.Px(32)) / rowH + 1);
                int first = Math.Max(0, firstRow * _cols);
                int last = Math.Min(_items.Count - 1, (lastRow + 1) * _cols - 1);

                // 1) 按标准层级绘制所有与 dirty 相交的图标（悬停项最后绘于最顶层，零相互擦除！）
                int deferHover = -1;
                for (int i = first; i <= last; i++)
                {
                    Rectangle bounds = Rectangle.Inflate(CellRect(i), Tok.Px(32), Tok.Px(32));
                    if (!bounds.IntersectsWith(dirty)) continue;
                    if (i == _hover) { deferHover = i; continue; }
                    PaintFloatingIconCell(g, i, false);
                }
                if (deferHover >= 0) PaintFloatingIconCell(g, deferHover, false);

                // 2) 真·光学折射游走液态玻璃水滴（复用 _desktopScreenBmp + 当前 _canvas，跨透明空间真实折射桌面壁纸与相邻图标！）
                float pillA = Math.Max(0f, Math.Min(1f, _pillAlpha.Value));
                if (pillA > 0.01f && !Tok.G.Opaque)
                {
                    RectangleF pillF = CurrentPillRectF();
                    int margin = Tok.Px(26);
                    Rectangle srcR = Rectangle.Inflate(Rectangle.Round(pillF), margin, margin);
                    srcR.Intersect(ClientRectangle);
                    if (srcR.Width > 8 && srcR.Height > 8)
                    {
                        bool wantOpaque = (_desktopScreenBmp != null);
                        PixelFormat wantFmt = wantOpaque ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppPArgb;
                        if (_pillSceneBmp == null || _pillSceneBmp.Width < srcR.Width || _pillSceneBmp.Height < srcR.Height || _pillSceneBmp.PixelFormat != wantFmt)
                        {
                            if (_pillSceneBmp != null) { try { _pillSceneBmp.Dispose(); } catch { } }
                            _pillSceneBmp = new Bitmap(Math.Max(srcR.Width, 256), Math.Max(srcR.Height, 256), wantFmt);
                        }

                        bool hasDesk = false;
                        using (Graphics pg = Graphics.FromImage(_pillSceneBmp))
                        {
                            pg.InterpolationMode = InterpolationMode.NearestNeighbor;
                            if (wantOpaque) hasDesk = BlitDesktopSlice(pg, srcR);
                            pg.CompositingMode = hasDesk ? CompositingMode.SourceOver : CompositingMode.SourceCopy;
                            pg.DrawImage(_canvas, new Rectangle(0, 0, srcR.Width, srcR.Height), srcR, GraphicsUnit.Pixel);
                        }

                        RectangleF localPillF = new RectangleF(pillF.X - srcR.X, pillF.Y - srcR.Y, pillF.Width, pillF.Height);
                        PointF localPtr = new PointF(_ptr.X - srcR.X, _ptr.Y - srcR.Y);
                        Color amb = Color.FromArgb(255, ClampByte(_pillR.Value), ClampByte(_pillG.Value), ClampByte(_pillB.Value));
                        bool pillDark = hasDesk ? !IsDesktopBrightAt(Rectangle.Round(pillF)) : Tok.P.IsDark;
                        LiquidLens.DrawRefractingGlidingPill(g, _pillSceneBmp, localPillF, Tok.Px(26), amb, pillA, pillDark, true, hasDesk, _hasPtr, localPtr, srcR.X, srcR.Y);
                    }
                }
            }
            finally { g.Restore(st); }
        }

        private void CommitLayeredBitmap(Rectangle dirtyRect, byte masterAlpha)
        {
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            try
            {
                SIZE size = new SIZE { cx = _canvas.Width, cy = _canvas.Height };
                POINT pointSource = new POINT { X = 0, Y = 0 };
                POINT topPos = new POINT { X = Left, Y = Top };
                BLENDFUNCTION blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = masterAlpha,
                    AlphaFormat = AC_SRC_ALPHA
                };

                if (_dibDc != IntPtr.Zero)
                {
                    if (!dirtyRect.IsEmpty && dirtyRect.Width > 0 && dirtyRect.Height > 0)
                    {
                        // 局部脏区提交：DWM 仅上传 ~260x260px 改动区域，性能提升 30 倍
                        GCHandle hDst = GCHandle.Alloc(topPos, GCHandleType.Pinned);
                        GCHandle hSz = GCHandle.Alloc(size, GCHandleType.Pinned);
                        GCHandle hSrc = GCHandle.Alloc(pointSource, GCHandleType.Pinned);
                        GCHandle hBld = GCHandle.Alloc(blend, GCHandleType.Pinned);
                        RECT rc = new RECT { Left = dirtyRect.Left, Top = dirtyRect.Top, Right = dirtyRect.Right, Bottom = dirtyRect.Bottom };
                        GCHandle hRc = GCHandle.Alloc(rc, GCHandleType.Pinned);
                        try
                        {
                            UPDATELAYEREDWINDOWINFO info = new UPDATELAYEREDWINDOWINFO();
                            info.cbSize = Marshal.SizeOf(typeof(UPDATELAYEREDWINDOWINFO));
                            info.hdcDst = screenDc;
                            info.pptDst = hDst.AddrOfPinnedObject();
                            info.psize = hSz.AddrOfPinnedObject();
                            info.hdcSrc = _dibDc;
                            info.pptSrc = hSrc.AddrOfPinnedObject();
                            info.crKey = 0;
                            info.pblend = hBld.AddrOfPinnedObject();
                            info.dwFlags = ULW_ALPHA;
                            info.prcDirty = hRc.AddrOfPinnedObject();
                            if (UpdateLayeredWindowIndirect(Handle, ref info)) return;
                        }
                        finally
                        {
                            hDst.Free(); hSz.Free(); hSrc.Free(); hBld.Free(); hRc.Free();
                        }
                    }
                    UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, _dibDc, ref pointSource, 0, ref blend, ULW_ALPHA);
                    return;
                }

                // 兜底路径（仅 DIBSection 创建失败时执行）
                IntPtr memDc = IntPtr.Zero;
                IntPtr hBitmap = IntPtr.Zero;
                IntPtr oldBitmap = IntPtr.Zero;
                try
                {
                    memDc = CreateCompatibleDC(screenDc);
                    hBitmap = _canvas.GetHbitmap(Color.FromArgb(0));
                    oldBitmap = SelectObject(memDc, hBitmap);
                    UpdateLayeredWindow(Handle, screenDc, ref topPos, ref size, memDc, ref pointSource, 0, ref blend, ULW_ALPHA);
                }
                finally
                {
                    if (hBitmap != IntPtr.Zero)
                    {
                        try { SelectObject(memDc, oldBitmap); } catch { }
                        try { Native.DeleteObject(hBitmap); } catch { }
                    }
                    if (memDc != IntPtr.Zero) { try { DeleteDC(memDc); } catch { } }
                }
            }
            catch { }
            finally
            {
                if (screenDc != IntPtr.Zero) { try { Native.ReleaseDC(IntPtr.Zero, screenDc); } catch { } }
            }
        }

        private static int ClampByte(float v)
        {
            if (v <= 0f) return 0;
            if (v >= 255f) return 255;
            return (int)Math.Round(v);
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

        // 方案 1 透明镂空图标的局部真实桌面折射水晶壳缓存（每个镂空图标仅烘焙一次，渲染 0ms 逐像素开销）
        private Bitmap GetSpatialTileForCell(int index, Bitmap iconBmp, Rectangle baseIconBox, Color glowTone)
        {
            if (iconBmp == null || _desktopScreenBmp == null || LiquidLens.FastResizeMode) return null;
            float avgLuma;
            if (!LiquidLens.IsTransparentIcon(iconBmp, out avgLuma)) return null;

            int sz = Math.Max(24, Math.Min(256, (int)Math.Ceiling(_iconSize * 1.25f)));
            int hash = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(iconBmp);
            string key = index + "|" + hash + "|" + sz;
            Bitmap cached;
            if (_spatialTileCache.TryGetValue(key, out cached)) return cached;
            if (_spatialTileCache.Count >= 160) ClearSpatialTileCache();

            Rectangle deskSlice = new Rectangle(
                Left + baseIconBox.X - _desktopOrigin.X,
                Top + baseIconBox.Y - _desktopOrigin.Y,
                baseIconBox.Width, baseIconBox.Height);
            Bitmap built = LiquidLens.BuildSpatialCrystalIconTile(iconBmp, _desktopScreenBmp, deskSlice, sz, glowTone, Tok.P.IsDark);
            if (built != null) _spatialTileCache[key] = built;
            return built;
        }

        private void PaintFloatingIconCell(Graphics g, int i, bool forceRest)
        {
            AppItem it = _items[i];
            CellFx fx = _fx[i];
            float cas = forceRest ? 1f : CascadeProgress(i);
            if (cas <= 0.01f) return;

            float hov = forceRest ? 0f : Math.Max(0f, Math.Min(1f, fx.Hover.Value));
            float casScale = 0.86f + 0.14f * cas;
            float isc = (forceRest ? 1f : fx.IconScale.Value) * casScale;
            int casDrop = (int)Math.Round((1f - cas) * Tok.Pf(12f));
            int liftY = (forceRest ? 0 : (int)Math.Round(Tok.Pf(fx.Lift.Value))) + casDrop;
            float tiltX = forceRest ? 0f : fx.TiltX.Value;
            float tiltY = forceRest ? 0f : fx.TiltY.Value;
            Ripple rip = forceRest ? null : fx.Ripple;

            Rectangle cell = CellRect(i);
            int baseX = cell.X + (cell.Width - _iconSize) / 2;
            int baseY = cell.Y + Tok.Px(12) + liftY;
            Rectangle baseIconBox = new Rectangle(baseX, baseY, _iconSize, _iconSize);

            int iconW = Math.Max(8, (int)Math.Round(_iconSize * isc));
            int ix = cell.X + (cell.Width - iconW) / 2;
            int iy = baseY - (iconW - _iconSize) / 2;
            Rectangle iconBox = new Rectangle(ix, iy, iconW, iconW);
            int iconRad = Math.Max(Tok.Px(6), (int)Math.Round(iconW * 0.235f));

            Color glowTone = it.GlowColor.IsEmpty ? Color.White : it.GlowColor;

            // 1) 方案 1（visionOS 空间悬浮）：实底图标 100% 原色锐利，镂空图标嵌局部真实桌面折射水晶壳 + 3D 视差微倾
            Bitmap iconBmp = it.Icon;
            if (!Tok.G.Opaque)
            {
                Bitmap spatialTile = GetSpatialTileForCell(i, iconBmp, new Rectangle(baseX, cell.Y + Tok.Px(12), _iconSize, _iconSize), glowTone);
                LiquidLens.DrawSpatialGlassIcon(g, iconBmp, spatialTile, it.Kind, baseIconBox, _iconSize, glowTone,
                    Tok.P.IsDark, true, isc, hov, tiltX, tiltY, rip);

                // 点击启动瞬间的华丽主色 + 晶白双层折射光环爆发
                if (!forceRest && fx.Burst.Busy)
                    LiquidLens.DrawLaunchBurst(g, new RectangleF(iconBox.X, iconBox.Y, iconBox.Width, iconBox.Height), iconRad, fx.Burst.Value, glowTone, Tok.P.IsDark);
            }
            else
            {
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
                    if (fx.Ripple.Active)
                        Tok.DrawRipple(g, sq, iconBox, fx.Ripple);
                }
            }

            // 2) 收藏星标与目标失效徽标（悬浮贴合图标右上角）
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

            // 3) 逐图标采样真实桌面背景亮度的无框极净文字（跨明暗壁纸独立自适应，纯白密字网页也能清澈跳出！）
            if (_showLabels && _labelH > 0)
            {
                int labelTop = cell.Y + Tok.Px(12) + _iconSize + Tok.Px(6) + (int)Math.Round(liftY * 0.35f);
                Rectangle tr = new Rectangle(cell.X - Tok.Px(4), labelTop, cell.Width + Tok.Px(8), _labelH);
                bool brightBg = IsDesktopBrightAt(tr);
                Color fg = !it.Ok ? (brightBg ? Tok.P.Danger : Tok.H("#FF9498"))
                    : (brightBg ? Tok.H("#0B1220") : Tok.H("#F8FAFC"));
                Font lf = (brightBg && _labelBoldFont != null) ? _labelBoldFont : _labelFont;
                if (LiquidLens.FastResizeMode)
                    DrawFastDesktopLabel(g, it.Name, lf, tr, fg, brightBg);
                else
                    DrawCachedDesktopLabel(g, it.Name, lf, tr, fg, brightBg);
            }
        }

        private static void DrawFastDesktopLabel(Graphics g, string text, Font font, Rectangle rect, Color color, bool brightBg)
        {
            if (string.IsNullOrEmpty(text) || rect.Width <= 4 || rect.Height <= 4) return;
            using (StringFormat sf = new StringFormat(StringFormatFlags.LineLimit))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Near;
                sf.Trimming = StringTrimming.EllipsisWord;
                if (!brightBg)
                {
                    RectangleF sh = new RectangleF(rect.X, rect.Y + Tok.Pf(1.2f), rect.Width, rect.Height);
                    using (SolidBrush sb = new SolidBrush(Color.FromArgb(145, 0, 2, 10)))
                        g.DrawString(text, font, sb, sh, sf);
                }
                using (SolidBrush fb = new SolidBrush(color))
                    g.DrawString(text, font, fb, rect, sf);
            }
        }

        private void DrawCachedDesktopLabel(Graphics g, string text, Font font, Rectangle rect, Color color, bool brightBg)
        {
            if (string.IsNullOrEmpty(text) || rect.Width <= 4 || rect.Height <= 4) return;
            int padX = Tok.Px(8);
            int padY = Tok.Px(6);
            string key = text + "|" + rect.Width + "|" + rect.Height + "|" + color.ToArgb() + "|" + (brightBg ? 1 : 0);
            Bitmap bmp;
            if (!_labelBmpCache.TryGetValue(key, out bmp))
            {
                if (_labelBmpCache.Count >= 240) ClearLabelCache();
                int bw = rect.Width + padX * 2;
                int bh = rect.Height + padY * 2;
                bmp = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
                using (Graphics lg = Graphics.FromImage(bmp))
                {
                    lg.SmoothingMode = SmoothingMode.AntiAlias;
                    lg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    lg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    lg.Clear(Color.Transparent);
                    DrawCleanAdaptiveLabel(lg, text, font, new RectangleF(padX, padY, rect.Width, rect.Height), color, brightBg);
                }
                _labelBmpCache[key] = bmp;
            }
            g.DrawImageUnscaled(bmp, rect.X - padX, rect.Y - padY);
        }

        // 零方框极净光学排版文字：浅底用精炼墨黑+轻柔多向白光护字微晕（白底密字网页也不粘连），深底用霜白+双层光学微影！
        private static void DrawCleanAdaptiveLabel(Graphics g, string text, Font font, RectangleF rect, Color color, bool brightBg)
        {
            if (string.IsNullOrEmpty(text)) return;
            using (StringFormat sf = new StringFormat(StringFormatFlags.LineLimit))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Near;
                sf.Trimming = StringTrimming.EllipsisWord;

                float px = Tok.Pf(1f);
                if (brightBg)
                {
                    // 8 方向超柔羽化白光紧贴字形轮廓（彻底无方框，但在白底密集黑字网页上依然一清二楚！）
                    using (SolidBrush haloWide = new SolidBrush(Color.FromArgb(155, 255, 255, 255)))
                    {
                        float d3 = px * 2.6f;
                        float d2 = px * 1.9f;
                        g.DrawString(text, font, haloWide, new RectangleF(rect.X - d3, rect.Y, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloWide, new RectangleF(rect.X + d3, rect.Y, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloWide, new RectangleF(rect.X, rect.Y - d3, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloWide, new RectangleF(rect.X, rect.Y + d3, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloWide, new RectangleF(rect.X - d2, rect.Y - d2, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloWide, new RectangleF(rect.X + d2, rect.Y - d2, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloWide, new RectangleF(rect.X - d2, rect.Y + d2, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloWide, new RectangleF(rect.X + d2, rect.Y + d2, rect.Width, rect.Height), sf);
                    }
                    using (SolidBrush haloInner = new SolidBrush(Color.FromArgb(225, 255, 255, 255)))
                    {
                        float d1 = px * 1.15f;
                        g.DrawString(text, font, haloInner, new RectangleF(rect.X - d1, rect.Y, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloInner, new RectangleF(rect.X + d1, rect.Y, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloInner, new RectangleF(rect.X, rect.Y - d1, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, haloInner, new RectangleF(rect.X, rect.Y + d1, rect.Width, rect.Height), sf);
                    }
                }
                else
                {
                    using (SolidBrush soft = new SolidBrush(Color.FromArgb(88, 0, 4, 14)))
                    {
                        g.DrawString(text, font, soft, new RectangleF(rect.X, rect.Y + px * 2.2f, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, soft, new RectangleF(rect.X - px * 0.8f, rect.Y + px * 1.2f, rect.Width, rect.Height), sf);
                        g.DrawString(text, font, soft, new RectangleF(rect.X + px * 0.8f, rect.Y + px * 1.2f, rect.Width, rect.Height), sf);
                    }
                    using (SolidBrush tight = new SolidBrush(Color.FromArgb(175, 0, 2, 10)))
                        g.DrawString(text, font, tight, new RectangleF(rect.X, rect.Y + px * 1.0f, rect.Width, rect.Height), sf);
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
            RectangleF bodyF = SearchBodyRectF(pill);
            float drop = Math.Max(0f, Math.Min(1.15f, _clearDrop.Value));
            float h = _searchHover.Value;
            float f = _searchFocus.Value;

            // 对标 bilalgursen/liquid-glass GlassInput / GlassSearch：
            // 输入文字时右侧平滑分离出独立圆形液态玻璃清除水滴（×），分离过程带真实 Smooth-Min 液态颈桥！
            float dropSz = pill.Height * (0.48f + 0.52f * Math.Min(1f, drop));
            float dropCx = pill.Right - pill.Height * 0.5f;
            float dropCy = pill.Y + pill.Height * 0.5f;
            RectangleF dropF = new RectangleF(dropCx - dropSz * 0.5f, dropCy - dropSz * 0.5f, dropSz, dropSz);

            // 1) 柔和浮空投影（同步跟随主胶囊与分离水滴）
            LiquidLens.DrawCachedSquircleShadow(g, bodyF, bodyF.Height * 0.5f, 0.72f * hudAlpha, 0f, Tok.Pf(4f));
            if (drop > 0.15f)
                LiquidLens.DrawCachedSquircleShadow(g, dropF, dropF.Height * 0.5f, 0.65f * Math.Min(1f, drop) * hudAlpha, 0f, Tok.Pf(4f));

            // 2) 真·液态玻璃场材质（Field Glass + Smooth-Min 粘连液滴桥接）
            int pad = Tok.Px(14);
            Rectangle srcR = Rectangle.Inflate(pill, pad, pad);
            srcR.Intersect(ClientRectangle);
            if (!Tok.G.Opaque && srcR.Width > 8 && srcR.Height > 8)
            {
                if (_searchSceneBmp == null || _searchSceneBmp.Width < srcR.Width || _searchSceneBmp.Height < srcR.Height)
                {
                    if (_searchSceneBmp != null) { try { _searchSceneBmp.Dispose(); } catch { } }
                    _searchSceneBmp = new Bitmap(Math.Max(srcR.Width, 520), Math.Max(srcR.Height, 84), PixelFormat.Format32bppArgb);
                }
                bool hasDeskS = false;
                using (Graphics sg = Graphics.FromImage(_searchSceneBmp))
                {
                    if (_desktopScreenBmp != null) hasDeskS = BlitDesktopSlice(sg, srcR);
                    sg.CompositingMode = hasDeskS ? CompositingMode.SourceOver : CompositingMode.SourceCopy;
                    sg.DrawImage(_gridLayerBmp, new Rectangle(0, 0, srcR.Width, srcR.Height), srcR, GraphicsUnit.Pixel);
                }
                // 对搜索框后方的桌面背景做柔和液态虚化，防止网页文字直穿干扰搜索输入
                if (hasDeskS && srcR.Width > 24 && srcR.Height > 16)
                {
                    try
                    {
                        int bw = Math.Max(10, srcR.Width / 8);
                        int bh = Math.Max(6, srcR.Height / 6);
                        using (Bitmap sm = new Bitmap(bw, bh, PixelFormat.Format32bppRgb))
                        {
                            using (Graphics smg = Graphics.FromImage(sm))
                            {
                                smg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                                smg.DrawImage(_searchSceneBmp, new Rectangle(0, 0, bw, bh), new Rectangle(0, 0, srcR.Width, srcR.Height), GraphicsUnit.Pixel);
                            }
                            using (Graphics sg2 = Graphics.FromImage(_searchSceneBmp))
                            {
                                sg2.CompositingMode = CompositingMode.SourceCopy;
                                sg2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                sg2.DrawImage(sm, new Rectangle(0, 0, srcR.Width, srcR.Height));
                            }
                        }
                    }
                    catch { }
                }

                bool pillBright = hasDeskS ? IsDesktopBrightAt(pill) : !Tok.P.IsDark;
                LensParams lp = LensParams.Default(!pillBright);
                lp.HasSourceAlpha = !hasDeskS;
                lp.BevelWidth = 8.5f * Tok.Dpi;
                lp.Refraction = 7.4f * Tok.Dpi;
                lp.Dispersion = 0.28f;
                lp.Magnification = 1.045f;
                lp.Frost = hasDeskS ? (pillBright ? 0.50f : 0.28f) : (Tok.P.IsDark ? 0.56f : 0.62f);
                lp.RimIntensity = 1.26f + 0.28f * f + 0.16f * h;
                lp.Saturation = 1.42f;
                lp.Opacity = hudAlpha;
                if (_hasPtr) { lp.LightX = _ptr.X - srcR.X; lp.LightY = _ptr.Y - srcR.Y; }

                RectangleF localBody = new RectangleF(bodyF.X - srcR.X, bodyF.Y - srcR.Y, bodyF.Width, bodyF.Height);
                RectangleF localDrop = new RectangleF(dropF.X - srcR.X, dropF.Y - srcR.Y, dropF.Width, dropF.Height);
                // 颈桥随分离拉细并弹断（0->0.65 拉丝粘连，>0.75 清脆断开成独立水滴）
                float bridgeK = Math.Max(0.8f, (1f - Math.Min(1f, drop * 1.15f)) * 22f * Tok.Dpi);
                LiquidLens.DrawGooeySearchPill(g, _searchSceneBmp, localBody, localDrop, drop, bridgeK, lp, srcR.X, srcR.Y);

                // 浅底极细腻轮廓（确保纯白页面上方胶囊线条晶莹干净、不发灰）
                if (pillBright)
                {
                    Rectangle or = Rectangle.Round(bodyF);
                    Tok.StrokeRound(g, or, or.Height / 2, Tok.Alpha(Tok.H("#0F172A"), 0.07f * hudAlpha), 1f);
                }

                // 聚焦态柔和晶白内光边 + 一次性棱镜流光掠边（无系统蓝框）
                if (f > 0.02f)
                {
                    Rectangle fr = Rectangle.Round(RectangleF.Inflate(bodyF, -1f, -1f));
                    Tok.StrokeRound(g, fr, fr.Height / 2, Tok.Alpha(Color.White, (pillBright ? 0.94f : 0.54f) * f * hudAlpha), 1.3f);
                }
                if (_searchShimmer.Busy)
                    LiquidLens.DrawPrismaticRingShimmer(g, bodyF, bodyF.Height * 0.5f, false, _searchShimmer.Value, hudAlpha, !pillBright);

                // 从已解锁的 _searchSceneBmp 采样中心色并与磨砂层混合，让原生输入框与液态玻璃无缝融合
                bool brightCore = pillBright;
                if (_searchHost != null && !_searchHost.IsDisposed && _searchSceneBmp != null)
                {
                    try
                    {
                        int sx = Math.Max(0, Math.Min(_searchSceneBmp.Width - 1, (int)(localBody.X + localBody.Width * 0.5f)));
                        int sy = Math.Max(0, Math.Min(_searchSceneBmp.Height - 1, (int)(localBody.Y + localBody.Height * 0.5f)));
                        Color sc = _searchSceneBmp.GetPixel(sx, sy);
                        Color frostT = !pillBright ? Color.FromArgb(202, 214, 236) : Color.FromArgb(252, 253, 255);
                        float fb = !pillBright ? lp.Frost * 0.42f : lp.Frost * 0.68f;
                        Color blended = Tok.Mix(sc, frostT, fb);
                        brightCore = (0.299f * blended.R + 0.587f * blended.G + 0.114f * blended.B) > 138f;
                        _searchHost.SetLiveBgColor(blended, brightCore ? Tok.H("#111827") : Tok.H("#F8FAFC"));
                    }
                    catch { }
                }

                // 3) 仅在动画完全静止且原生 SearchInputHost 显示时，按真实 OS 窗口 Bounds 精准挖空（零帧差、零缝隙）
                bool hostVisible2 = IsHudSettled() && _searchHost != null && !_searchHost.IsDisposed && _searchHost.Visible;
                Rectangle boxR2 = SearchBoxInnerRect(pill);
                if (hostVisible2)
                {
                    Rectangle actualPunch = RectangleToClient(_searchHost.Bounds);
                    actualPunch.Intersect(Rectangle.Round(bodyF));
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
                else if (_searchText.Length > 0)
                {
                    Color tc = Tok.Alpha(brightCore ? Tok.H("#111827") : Tok.H("#F8FAFC"), hudAlpha);
                    using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                    {
                        sf.Alignment = StringAlignment.Near;
                        sf.LineAlignment = StringAlignment.Center;
                        sf.Trimming = StringTrimming.EllipsisCharacter;
                        using (SolidBrush tb = new SolidBrush(tc))
                            g.DrawString(_searchText, Tok.FBody, tb, boxR2, sf);
                    }
                }

                // 4) 极简纯净放大镜（空闲无字居中，聚焦/输入时弹簧滑移到左侧；彻底去除占位文字与 Space 框，极致一体感！）
                float slide = Math.Max(0f, Math.Min(1f, _magSlide.Value));
                float leftCx = bodyF.X + Tok.Pf(23f);
                float midCx = bodyF.X + bodyF.Width * 0.5f;
                float magCx = midCx + (leftCx - midCx) * slide;
                float magCy = bodyF.Y + bodyF.Height * 0.5f;
                float magSc = 1.08f - 0.08f * slide + 0.04f * h;
                Color magIdle = brightCore ? Tok.H("#475569") : Tok.H("#CBD5E1");
                Color magHot = brightCore ? Tok.H("#0F172A") : Color.White;
                Color magC = Tok.Mix(magIdle, magHot, Math.Max(f * 0.88f, h * 0.5f));
                GraphicsState mgs = g.Save();
                try
                {
                    g.TranslateTransform(magCx, magCy);
                    g.ScaleTransform(magSc, magSc);
                    DrawCenteredText(g, "\uE721", Tok.FIcon, new Rectangle(-Tok.Px(12), -Tok.Px(12), Tok.Px(24), Tok.Px(24)), Tok.Alpha(magC, hudAlpha), false);
                }
                finally { g.Restore(mgs); }

                // 5) 右侧分离液态水滴内的清除图标（×，随水滴分离缩放浮现）
                if (drop > 0.35f)
                {
                    float iconA = Math.Max(0f, Math.Min(1f, (drop - 0.35f) / 0.55f)) * hudAlpha;
                    float ch = _clearHover.Value;
                    Color xc = Tok.Mix(magIdle, magHot, ch);
                    GraphicsState gs = g.Save();
                    try
                    {
                        float sc = 0.55f + 0.45f * Math.Min(1f, iconA / Math.Max(0.01f, hudAlpha));
                        g.TranslateTransform(dropCx, dropCy);
                        g.ScaleTransform(sc, sc);
                        DrawCenteredText(g, "\uE711", Tok.FIcon, new Rectangle(-Tok.Px(12), -Tok.Px(12), Tok.Px(24), Tok.Px(24)), Tok.Alpha(xc, iconA * (0.76f + 0.24f * ch)), false);
                    }
                    finally { g.Restore(gs); }
                }
                return;
            }
            else
            {
                Tok.FillRound(g, Rectangle.Round(bodyF), pill.Height / 2, Tok.Alpha(SearchPillCoreColor(), SearchPillGlassAlpha() * hudAlpha));
                Tok.StrokeRound(g, Rectangle.Round(bodyF), pill.Height / 2, Tok.Alpha(Color.White, 0.7f * hudAlpha), 1f);
            }

            // 降级路径
            bool hostVisible = IsHudSettled() && _searchHost != null && !_searchHost.IsDisposed && _searchHost.Visible;
            Rectangle boxR = SearchBoxInnerRect(pill);
            if (hostVisible)
            {
                Rectangle actualPunch = RectangleToClient(_searchHost.Bounds);
                actualPunch.Intersect(Rectangle.Round(bodyF));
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
            else if (_searchText.Length > 0)
            {
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Near;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    using (SolidBrush tb = new SolidBrush(Tok.Alpha(Tok.P.TextPrimary, hudAlpha)))
                        g.DrawString(_searchText, Tok.FBody, tb, boxR, sf);
                }
            }
            Rectangle magR = new Rectangle(pill.X + Tok.Px(12), pill.Y, Tok.Px(22), pill.Height);
            DrawCenteredText(g, "\uE721", Tok.FIcon, magR, Tok.Alpha(Tok.P.TextMuted, hudAlpha), false);
            if (drop > 0.35f)
            {
                float iconA = Math.Max(0f, Math.Min(1f, (drop - 0.35f) / 0.55f)) * hudAlpha;
                DrawCenteredText(g, "\uE711", Tok.FIcon, new Rectangle((int)dropCx - Tok.Px(12), (int)dropCy - Tok.Px(12), Tok.Px(24), Tok.Px(24)), Tok.Alpha(Tok.P.TextPrimary, iconA), false);
            }
        }

        private void PaintFloatingDock(Graphics g, float hudAlpha)
        {
            Rectangle dockR = DockRect();
            int rad = dockR.Height / 2;
            float pres = _dockPresence.Value;
            PointF lensPt = new PointF(_lensX.Value, dockR.Y + dockR.Height * 0.5f);
            bool dockBright = _desktopScreenBmp != null ? IsDesktopBrightAt(dockR) : !Tok.P.IsDark;

            // 与顶部 Spotlight 搜索胶囊 100% 同源的真·桌面光学折射液态玻璃材质（彻底消除暗壁纸上发白的割裂感！）
            int pad = Tok.Px(14);
            Rectangle srcR = Rectangle.Inflate(dockR, pad, pad);
            srcR.Intersect(ClientRectangle);
            bool drewOpticalShell = false;
            if (!Tok.G.Opaque && _desktopScreenBmp != null && srcR.Width > 8 && srcR.Height > 8)
            {
                if (_dockLensSrc == null || _dockLensSrc.Width < srcR.Width || _dockLensSrc.Height < srcR.Height)
                {
                    if (_dockLensSrc != null) { try { _dockLensSrc.Dispose(); } catch { } }
                    _dockLensSrc = new Bitmap(Math.Max(srcR.Width, 380), Math.Max(srcR.Height, 84), PixelFormat.Format32bppArgb);
                }

                bool hasDeskD = false;
                using (Graphics dg = Graphics.FromImage(_dockLensSrc))
                {
                    hasDeskD = BlitDesktopSlice(dg, srcR);
                }
                if (hasDeskD && srcR.Width > 20 && srcR.Height > 14)
                {
                    try
                    {
                        int bw = Math.Max(10, srcR.Width / 8);
                        int bh = Math.Max(6, srcR.Height / 6);
                        using (Bitmap sm = new Bitmap(bw, bh, PixelFormat.Format32bppRgb))
                        {
                            using (Graphics smg = Graphics.FromImage(sm))
                            {
                                smg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                                smg.DrawImage(_dockLensSrc, new Rectangle(0, 0, bw, bh), new Rectangle(0, 0, srcR.Width, srcR.Height), GraphicsUnit.Pixel);
                            }
                            using (Graphics dg2 = Graphics.FromImage(_dockLensSrc))
                            {
                                dg2.CompositingMode = CompositingMode.SourceCopy;
                                dg2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                dg2.DrawImage(sm, new Rectangle(0, 0, srcR.Width, srcR.Height));
                            }
                        }
                    }
                    catch { }
                }

                if (hasDeskD)
                {
                    LiquidLens.DrawCachedSquircleShadow(g, new RectangleF(dockR.X, dockR.Y, dockR.Width, dockR.Height), rad, 0.72f * hudAlpha, 0f, Tok.Pf(4f));

                    LensParams lp = LensParams.Default(!dockBright);
                    lp.HasSourceAlpha = false;
                    lp.BevelWidth = 8.5f * Tok.Dpi;
                    lp.Refraction = 7.4f * Tok.Dpi;
                    lp.Dispersion = 0.28f;
                    lp.Magnification = 1.045f;
                    lp.Frost = dockBright ? 0.48f : 0.28f;
                    lp.RimIntensity = 1.26f + 0.16f * pres;
                    lp.Saturation = 1.42f;
                    lp.Opacity = hudAlpha;
                    if (pres > 0.01f) { lp.LightX = lensPt.X - srcR.X; lp.LightY = lensPt.Y - srcR.Y; }

                    RectangleF localDockF = new RectangleF(dockR.X - srcR.X, dockR.Y - srcR.Y, dockR.Width, dockR.Height);
                    LiquidLens.Draw(g, _dockLensSrc, localDockF, rad, lp, srcR.X, srcR.Y);
                    if (dockBright)
                        Tok.StrokeRound(g, dockR, rad, Tok.Alpha(Tok.H("#0F172A"), 0.07f * hudAlpha), 1f);
                    drewOpticalShell = true;
                }
            }

            if (!drewOpticalShell)
                PaintLiquidGlassCapsule(g, dockR, rad, false, hudAlpha, pres > 0.01f, lensPt, pres * 0.95f);

            // 若透镜处于激活，把当前 Dock 内部（含图标）合成后再叠加游走放大折射水滴
            bool useOpticalLens = !Tok.G.Opaque && pres > 0.01f && _dockItems.Count > 0 && dockR.Width > 8 && dockR.Height > 8;
            if (useOpticalLens)
            {
                using (Bitmap lensScene = new Bitmap(dockR.Width, dockR.Height, PixelFormat.Format32bppArgb))
                {
                    PointF localLensPt = new PointF(lensPt.X - dockR.X, lensPt.Y - dockR.Y);
                    using (Graphics dg = Graphics.FromImage(lensScene))
                    {
                        dg.SmoothingMode = SmoothingMode.AntiAlias;
                        dg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        dg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        dg.CompositingMode = CompositingMode.SourceCopy;
                        if (drewOpticalShell && _dockLensSrc != null)
                            dg.DrawImage(_dockLensSrc, new Rectangle(0, 0, dockR.Width, dockR.Height), new Rectangle(dockR.X - srcR.X, dockR.Y - srcR.Y, dockR.Width, dockR.Height), GraphicsUnit.Pixel);
                        else
                            dg.Clear(Color.Transparent);
                        dg.CompositingMode = CompositingMode.SourceOver;
                        PaintFloatingDockIcons(dg, dockR, hudAlpha, lensPt, true, dockBright, -dockR.X, -dockR.Y);
                    }

                    PaintFloatingDockIcons(g, dockR, hudAlpha, lensPt, true, dockBright, 0, 0);

                    Rectangle sample = DockItemRect(dockR, 0);
                    float speedStretch = Math.Min(Tok.Pf(10f), Math.Abs(_lensX.Velocity) * 0.014f);
                    float lw = _lensW.Value + Tok.Pf(4f) + speedStretch;
                    float lh = Math.Min(dockR.Height - Tok.Pf(2f), sample.Height + Tok.Pf(5f) - speedStretch * 0.14f);
                    RectangleF localPillF = new RectangleF(
                        (_lensX.Value - dockR.X) - lw * 0.5f,
                        (dockR.Height - lh) * 0.5f,
                        Math.Max(14f, lw), Math.Max(14f, lh));

                    using (GraphicsPath clipP = Tok.Round(Rectangle.Inflate(dockR, -1, -1), Math.Max(2, rad - 1)))
                    {
                        GraphicsState st = g.Save();
                        try
                        {
                            g.SetClip(clipP, CombineMode.Intersect);
                            LensParams lp = LensParams.Default(!dockBright);
                            lp.HasSourceAlpha = !drewOpticalShell;
                            lp.BevelWidth = 7.5f * Tok.Dpi;
                            lp.Refraction = 6.2f * Tok.Dpi;
                            lp.Dispersion = 0.22f;
                            lp.Magnification = 1.14f;
                            lp.Frost = !dockBright ? 0.05f : 0.04f;
                            lp.RimIntensity = !dockBright ? 1.20f : 0.98f;
                            lp.Saturation = 1.32f;
                            lp.Opacity = pres * hudAlpha;
                            lp.LightX = localLensPt.X;
                            lp.LightY = localLensPt.Y;
                            LiquidLens.Draw(g, lensScene, localPillF, localPillF.Height * 0.5f, lp, dockR.X, dockR.Y);
                        }
                        finally { g.Restore(st); }
                    }
                }
                return;
            }

            PaintFloatingDockIcons(g, dockR, hudAlpha, lensPt, false, dockBright, 0, 0);
        }

        private void PaintFloatingDockIcons(Graphics g, Rectangle dockR, float hudAlpha, PointF lensPt, bool opticalActive, bool dockBright, int offX, int offY)
        {
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;

                Color idleC = dockBright ? Tok.H("#334155") : Tok.H("#CBD5E1");
                Color hotC = dockBright ? Tok.H("#0F172A") : Color.White;

                for (int i = 0; i < _dockItems.Count; i++)
                {
                    DockEntry it = _dockItems[i];
                    Rectangle r = DockItemRect(dockR, i);
                    r.Offset(offX, offY);
                    float rawSc = Math.Max(0.82f, Math.Min(1.32f, it.Scale.Value));
                    float sc = opticalActive ? (1f + (rawSc - 1f) * 0.52f) : rawSc;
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
                                hbr.CenterColor = Tok.Alpha(Color.White, (!dockBright ? 0.24f : 0.48f) * gw * hudAlpha);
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
                            if (gw > 0.02f) Tok.DrawSpecularOrb(g, gp, dr, new PointF(lensPt.X + offX, lensPt.Y + offY), gw * hudAlpha, 0.42f);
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
                        : Tok.Alpha(Tok.Mix(idleC, hotC, Math.Min(1f, gw * 1.4f)), hudAlpha);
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

            string msg = showToast ? _toastText : _statusCountText;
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
                DisposeDibSurface();
                if (_gridLayerBmp != null) { try { _gridLayerBmp.Dispose(); } catch { } _gridLayerBmp = null; }
                if (_desktopScreenBmp != null) { try { _desktopScreenBmp.Dispose(); } catch { } _desktopScreenBmp = null; }
                if (_pillSceneBmp != null) { try { _pillSceneBmp.Dispose(); } catch { } _pillSceneBmp = null; }
                if (_searchSceneBmp != null) { try { _searchSceneBmp.Dispose(); } catch { } _searchSceneBmp = null; }
                if (_dockLensSrc != null) { try { _dockLensSrc.Dispose(); } catch { } _dockLensSrc = null; }
                if (_labelBoldFont != null) { try { _labelBoldFont.Dispose(); } catch { } _labelBoldFont = null; }
                ClearLabelCache();
                ClearSpatialTileCache();
                _iconInfoCache.Clear();
                if (_tips != null) { try { _tips.Dispose(); } catch { } }
            }
            base.Dispose(disposing);
        }
    }
}
