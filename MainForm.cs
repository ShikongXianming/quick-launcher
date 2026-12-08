// ============================================================================
//  MainForm.cs —— 应用外壳（Phase 2 三段式布局 + Phase 3/4 控件与动效）
//
//    ┌────────────────────────────────────────────┐
//    │ 顶栏 48px  Surface + 1px 分隔线             │
//    ├────────────────────────────────────────────┤
//    │ 主内容 GridView  CanvasBg（卡片 Surface）    │
//    ├────────────────────────────────────────────┤
//    │ 状态栏 28px Surface + 1px 分隔线            │
//    └────────────────────────────────────────────┘
//    设置面板：右侧 320px 抽屉，随窗口显隐
//
//  搜索交互（已与需求方确认）：实时过滤同一份网格，不切换到列表视图，
//  保持"扫视 + 打字"作用在同一空间记忆上。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace QuickLaunch
{
    internal sealed class MainForm : Form, IFxTick
    {
        private readonly Config _cfg;
        private List<AppItem> _all = new List<AppItem>();

        private GlassBar _topBar, _statusBar;
        private GridView _grid;
        private PLivePill _livePill;
        private PInput _search;
        private PDock _dock;
        private int _idxFav, _idxGroup, _idxRefresh, _idxFolder, _idxAdd, _idxAutoExit, _idxHideBg, _idxSettings;
        private ToolTip _tips;
        private SettingsPopup _popup;
        private GlassSettingsMenu _settingsMenu;
        private FloatingWindow _floating;
        private bool _favOnly;
        private bool _recentFirst;
        private string _groupFilter = "";
        private bool _syncingSearch;

        private NotifyIcon _tray;
        private PContextMenu _glassMenu;
        private string _lastGlassMenuTag = "";
        private int _lastGlassMenuClosedTick;
        private System.Windows.Forms.Timer _saveTimer;
        private System.Windows.Forms.Timer _dwmTimer;
        private System.Windows.Forms.Timer _iconSettleTimer;
        private AutoWatch _watcher;
        private Dictionary<string, CachedFileStamp> _cachedStamps;
        private bool _cacheHitOnStart;
        private int _scanGen;

        private readonly Anim _winFade = new Anim(1f);
        private bool _hidingToTray;
        private bool _fxRegistered;
        private bool _exiting, _hotkeyOk, _bornHidden, _shownOnce;
        private int _iconSizePx;
        private int _iconGen;
        private const int HotkeyId = 0x51A7;
        private const string CueText = "";

        public bool ShowSettingsOnStart = false;
        public string FpsProbePath = null;

        // ------------------------------------------------------------- 构造 ---
        public MainForm(Config cfg, bool startHidden)
        {
            _cfg = cfg;
            _bornHidden = startHidden;

            Fx.DetectReducedMotion();
            Glass.Detect();                    // 先判能力（合成/高对比度/远程桌面），再生成 Token
            Tok.Init(DpiScale(), cfg.Appearance);
            Tok.SetBackdrop(cfg.BgMode, cfg.BgColor, cfg.BgImagePath, cfg.BgBlur, cfg.BgBlurLevel);
            _iconSizePx = Tok.Px(cfg.IconSize);

            Text = "快捷启动器";
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }
            FormBorderStyle = FormBorderStyle.Sizable;
            BackColor = Tok.P.CanvasBg;
            Font = Tok.FBody;
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            // 冷启动直显（零淡入等待），追求最快首屏呈现速度；隐藏背景模式由悬浮窗承接，避免主窗体闪烁
            bool startFloating = !_bornHidden && cfg.HideBackground;
            if (startFloating) ShowInTaskbar = false;
            Opacity = (_bornHidden || startFloating) ? 0.0 : TargetWindowOpacity();
            _winFade.Jump((_bornHidden || startFloating) ? 0f : 1f);
            MinimumSize = new Size(Tok.Px(680), Tok.Px(480));
            // WinW/WinH 存的是客户区尺寸：旧版存的是外框尺寸，这里当作客户区用是安全的，
            // 关键是保存端也改存客户区，否则每次启动都会"长大"一圈（外框→客户区的尺寸漂移）。
            ClientSize = ClampToWork(cfg.WinW >= Tok.Px(600) && cfg.WinH >= Tok.Px(420)
                ? new Size(cfg.WinW, cfg.WinH)
                : new Size(Tok.Px(980), Tok.Px(720)));
            if (cfg.WinLock) SetWindowLocked(true, false);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            if (cfg.WinX != int.MinValue && cfg.WinY != int.MinValue)
            {
                StartPosition = FormStartPosition.Manual;
                Location = new Point(cfg.WinX, cfg.WinY);
                bool visible = false;
                foreach (Screen s in Screen.AllScreens)
                    if (s.WorkingArea.IntersectsWith(new Rectangle(Location, Size))) visible = true;
                if (!visible) StartPosition = FormStartPosition.CenterScreen;
            }

            BuildTopBar();
            BuildGrid();
            BuildStatusBar();
            LoadItemsFast();

            KeyDown += OnFormKeyDown;
            KeyPress += OnFormKeyPress;
            FormClosing += OnClosing;
            Resize += delegate { LayoutShell(); };
            Shown += delegate
            {
                _shownOnce = true;
                if (!_fxRegistered) { Fx.Register(this); _fxRegistered = true; }
                LayoutShell();
                RegisterHotkey();
                if (_bornHidden)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        Hide();
                        Opacity = TargetWindowOpacity();
                    });
                }
                else if (_cfg.HideBackground && FpsProbePath == null)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        Hide();
                        Opacity = TargetWindowOpacity();
                        EnterFloatingVisual(false);
                        if (ShowSettingsOnStart) ToggleSettings();
                    });
                }
                else
                {
                    if (!ShowSettingsOnStart) _grid.Focus();
                    if (ShowSettingsOnStart) ToggleSettings();
                }
                if (FpsProbePath != null) StartFpsProbe();

                // 后台轻量校验缓存与目录变化（零阻塞主线程，有变动才增量刷新并更新缓存）
                if (FpsProbePath == null)
                {
                    StartStartupBackgroundTasks();
                }
                else
                {
                    LoadIconsChunked();
                }
            };
            BuildTray();
        }

        private double TargetWindowOpacity()
        {
            if (Tok.G.Opaque) return 1.0;
            return Math.Max(0.75, Math.Min(1.0, _cfg.WindowOpacity / 100.0));
        }

        public void ApplyWindowOpacity()
        {
            if (!_hidingToTray && Visible) Opacity = TargetWindowOpacity();
        }

        private void FadeInWindow()
        {
            _hidingToTray = false;
            double target = TargetWindowOpacity();
            if (Fx.ReducedMotion) { Opacity = target; _winFade.Jump(1f); return; }
            _winFade.Jump(0.15f);
            Opacity = target * 0.15;
            _winFade.To(1f, 150, Ease.Pop);
        }

        public bool FxStep(long now)
        {
            if (_winFade.Step(now))
            {
                double v = Math.Max(0.0, Math.Min(1.0, _winFade.Value)) * TargetWindowOpacity();
                Opacity = v <= 0.01 ? 0.0 : v;
                if (_hidingToTray && _winFade.Value <= 0.02f)
                {
                    _hidingToTray = false;
                    Hide();
                    return false;
                }
                return true;
            }
            return false;
        }

        private static float DpiScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float d = g.DpiX / 96f;
                    if (d < 1f) d = 1f;
                    if (d > 3f) d = 3f;
                    return d;
                }
            }
            catch { return 1f; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Glass.Apply(Handle, Tok.P.IsDark);
            // 边框样式切换（如固定窗口大小）会重建句柄，必须重新注册全局热键
            if (_shownOnce) RegisterHotkey();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (_hotkeyOk && Handle != IntPtr.Zero)
            {
                try { Native.UnregisterHotKey(Handle, HotkeyId); } catch { }
                _hotkeyOk = false;
            }
            base.OnHandleDestroyed(e);
        }

        // ---------------------------------------------------------- 顶栏 ---
        private void BuildTopBar()
        {
            _topBar = new GlassBar();
            _topBar.EdgeAtBottom = true;
            _topBar.IconImage = null;
            _topBar.TitleText = "";
            _topBar.Backdrop = Tok.P.CanvasBg;
            Controls.Add(_topBar);

            _tips = new ToolTip();
            _tips.AutoPopDelay = 8000;
            _tips.InitialDelay = 450;

            _livePill = new PLivePill(_tips);
            _livePill.ThemeToggleRequested += delegate { ToggleDayNightTheme(); };
            _livePill.RecentSortToggled += delegate { ToggleRecentSort(); };
            _topBar.Controls.Add(_livePill);

            _search = new PInput();
            _search.IsSearch = true;
            _search.UseBackdropSlice = true;
            _search.Backdrop = Tok.BarSolid;
            _search.ApplyTheme();
            _search.ValueChanged += delegate
            {
                if (_syncingSearch) return;
                if (_floating != null && !_floating.IsDisposed) _floating.SetSearchTextSilent(_search.Value);
                ApplyFilter();
            };
            _search.SetCue(CueText);
            _topBar.Controls.Add(_search);

            _dock = new PDock(_tips);
            _idxFav = _dock.AddItem("\uE734", "只看收藏（Ctrl+D 收藏选中项）", delegate { ToggleFavFilter(); });
            _idxGroup = _dock.AddItem("\uE71C", "按分组筛选", delegate { ShowGroupMenu(); });
            _idxRefresh = _dock.AddItem("\uE72C", "重新扫描（F5）", delegate { LoadItems(); });
            _idxFolder = _dock.AddItem("\uE838", "打开扫描目录", delegate { OpenFolder(); });
            _idxAdd = _dock.AddItem("\uE710", "添加文件 / 文件夹 / 网址", delegate { ShowAddMenu(); });
            _idxAutoExit = _dock.AddItem("\uE7E8", "", delegate { SetExitAfterLaunch(!_cfg.ExitAfterLaunch, true); });
            _idxHideBg = _dock.AddItem("\uE81E", "", delegate { SetHideBackground(!_cfg.HideBackground, true); });
            _idxSettings = _dock.AddItem("\uE713", "设置（F1）", delegate { ToggleSettings(); });
            UpdateAutoExitButton();
            UpdateHideBgButton();
            _topBar.Controls.Add(_dock);
        }

        private void ToggleDayNightTheme()
        {
            _cfg.Appearance = Tok.P.IsDark ? Appearance.Light : Appearance.Dark;
            ApplyThemeFromConfigSmooth();
            ScheduleSave();
            Toast(_cfg.Appearance == Appearance.Dark ? "已切换深色液态玻璃外观" : "已切换浅色液态玻璃外观");
        }

        private void ToggleRecentSort()
        {
            _recentFirst = !_recentFirst;
            if (_livePill != null) _livePill.RecentActive = _recentFirst;
            ApplyFilter(true);
            Toast(_recentFirst ? "已切换：最近常用优先排序" : "已恢复默认排序");
        }

        public void NudgeIconSizeByWheel(int delta)
        {
            int next = Math.Max(40, Math.Min(128, _cfg.IconSize + delta));
            if (next == _cfg.IconSize) return;
            _cfg.IconSize = next;
            ApplyIconSizeFromConfigFast();
            ScheduleSave();
            Toast("图标大小 · " + next + " px");
        }

        private void ToggleFavFilter()
        {
            _favOnly = !_favOnly;
            UpdateFavButton();
            ApplyFilter(true);
        }

        private void UpdateFavButton()
        {
            string glyph = _favOnly ? "\uE735" : "\uE734";
            string tip = _favOnly ? "只看收藏：已开启（点击显示全部）" : "只看收藏（Ctrl+D 收藏选中项）";
            if (_dock != null) _dock.UpdateItem(_idxFav, glyph, _favOnly, tip);
            if (_floating != null && !_floating.IsDisposed) _floating.UpdateDockItem(_idxFav, glyph, _favOnly, tip);
        }

        public void SetExitAfterLaunch(bool enabled, bool showToast)
        {
            _cfg.ExitAfterLaunch = enabled;
            SaveConfig();
            UpdateAutoExitButton();
            if (showToast)
                Toast(enabled ? "已开启：启动软件后自动退出启动器" : "已关闭：启动软件后隐藏到托盘");
        }

        private void UpdateAutoExitButton()
        {
            string tip = _cfg.ExitAfterLaunch
                ? "启动软件后自动退出：已开启（点击一键关闭）"
                : "启动软件后自动退出：已关闭（点击一键开启）";
            if (_dock != null) _dock.UpdateItem(_idxAutoExit, "\uE7E8", _cfg.ExitAfterLaunch, tip);
            if (_floating != null && !_floating.IsDisposed) _floating.UpdateDockItem(_idxAutoExit, "\uE7E8", _cfg.ExitAfterLaunch, tip);
        }

        public void SetHideBackground(bool enabled, bool showToast)
        {
            bool changed = (_cfg.HideBackground != enabled);
            _cfg.HideBackground = enabled;
            UpdateHideBgButton();

            bool popupOpen = _popup != null && !_popup.IsDisposed && _popup.Visible;
            if (popupOpen) _popup.Owner = null;

            if (enabled)
            {
                if (Visible)
                {
                    // 在隐藏主窗体前记录当前屏幕位置与尺寸，让悬浮图标原地无缝衔接
                    if (WindowState == FormWindowState.Normal)
                    {
                        Point pt = PointToScreen(Point.Empty);
                        _cfg.WinX = pt.X;
                        _cfg.WinY = pt.Y;
                        _cfg.WinW = ClientSize.Width;
                        _cfg.WinH = ClientSize.Height;
                    }
                    Hide();
                }
                EnterFloatingVisual(false, true);
                if (showToast) Toast("已开启隐藏背景 · 聚焦后按空格呼出搜索与导航栏");
            }
            else
            {
                if (_floating != null && !_floating.IsDisposed && _floating.Visible)
                {
                    _cfg.WinX = _floating.Left;
                    _cfg.WinY = _floating.Top;
                    _cfg.WinW = _floating.ClientSize.Width;
                    _cfg.WinH = _floating.ClientSize.Height;
                    _floating.HideFloating(false);
                }
                Size targetSz = ClampToWork(new Size(
                    _cfg.WinW >= Tok.Px(600) ? _cfg.WinW : ClientSize.Width,
                    _cfg.WinH >= Tok.Px(420) ? _cfg.WinH : ClientSize.Height));
                if (!_cfg.WinLock) ClientSize = targetSz;
                if (_cfg.WinX != int.MinValue && _cfg.WinY != int.MinValue)
                    Location = new Point(_cfg.WinX, _cfg.WinY);
                ShowInTaskbar = true;
                Opacity = TargetWindowOpacity();
                _winFade.Jump(1f);
                Show();
                WindowState = FormWindowState.Normal;
                LayoutShell();
                Native.SetForegroundWindow(Handle);
                Activate();
                if (_grid != null) { _grid.TriggerCascade(); _grid.Focus(); }
                if (showToast) Toast("已关闭隐藏背景，恢复完整液态玻璃窗口");
            }

            if (popupOpen && _popup != null && !_popup.IsDisposed)
            {
                _popup.Owner = ActiveHostForm;
                _popup.SyncHideBackground();
                _popup.Show();
                _popup.Activate();
            }
            else if (_popup != null && !_popup.IsDisposed)
            {
                _popup.SyncHideBackground();
            }

            if (changed) SaveConfig();
        }

        private void UpdateHideBgButton()
        {
            string tip = _cfg.HideBackground
                ? "隐藏背景（图标悬浮桌面）：已开启（点击一键关闭 · 按空格显隐顶栏）"
                : "隐藏背景（图标悬浮桌面）：已关闭（点击一键开启）";
            if (_dock != null) _dock.UpdateItem(_idxHideBg, "\uE81E", _cfg.HideBackground, tip);
            if (_floating != null && !_floating.IsDisposed) _floating.UpdateDockItem(_idxHideBg, "\uE81E", _cfg.HideBackground, tip);
        }

        private void EnsureFloating()
        {
            if (_floating != null && !_floating.IsDisposed) return;
            _floating = new FloatingWindow(this, _cfg);
            _floating.AddDockItem("\uE734", "只看收藏（Ctrl+D 收藏选中项）", delegate { ToggleFavFilter(); });
            _floating.AddDockItem("\uE71C", "按分组筛选", delegate { ShowGroupMenu(); });
            _floating.AddDockItem("\uE72C", "重新扫描（F5）", delegate { LoadItems(); });
            _floating.AddDockItem("\uE838", "打开扫描目录", delegate { OpenFolder(); });
            _floating.AddDockItem("\uE710", "添加文件 / 文件夹 / 网址", delegate { ShowAddMenu(); });
            _floating.AddDockItem("\uE7E8", "", delegate { SetExitAfterLaunch(!_cfg.ExitAfterLaunch, true); });
            _floating.AddDockItem("\uE81E", "", delegate { SetHideBackground(!_cfg.HideBackground, true); });
            _floating.AddDockItem("\uE713", "设置（F1）", delegate { ToggleSettings(); });

            _floating.SearchTextChanged += delegate(object s, string text)
            {
                _syncingSearch = true;
                try { if (_search != null) _search.Value = text ?? ""; }
                finally { _syncingSearch = false; }
                ApplyFilter();
            };
            _floating.ActivateItem += delegate { Launch(false); };
            _floating.ItemContextMenuRequested += delegate { ShowItemMenu(); };
            _floating.BlankContextMenuRequested += delegate { ShowFloatingBlankMenu(); };
            _floating.WindowGeometryChanged += delegate { ScheduleSave(); };

            UpdateFavButton();
            UpdateGroupButton();
            UpdateAutoExitButton();
            UpdateHideBgButton();
            if (_search != null) _floating.SetSearchTextSilent(_search.Value);
            ApplyFilter();
        }

        private void EnterFloatingVisual(bool fadeIn) { EnterFloatingVisual(fadeIn, false); }

        private void EnterFloatingVisual(bool fadeIn, bool waitDwmForDesktopCapture)
        {
            EnsureFloating();
            Size sz = ClampToWork(new Size(
                _cfg.WinW >= Tok.Px(600) ? _cfg.WinW : ClientSize.Width,
                _cfg.WinH >= Tok.Px(420) ? _cfg.WinH : ClientSize.Height));
            _floating.Size = sz;

            Point loc;
            if (_cfg.WinX != int.MinValue && _cfg.WinY != int.MinValue)
            {
                loc = new Point(_cfg.WinX, _cfg.WinY);
                bool onScreen = false;
                foreach (Screen s in Screen.AllScreens)
                    if (s.WorkingArea.IntersectsWith(new Rectangle(loc, sz))) onScreen = true;
                if (!onScreen)
                {
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    loc = new Point(wa.Left + (wa.Width - sz.Width) / 2, wa.Top + (wa.Height - sz.Height) / 2);
                }
            }
            else
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                loc = new Point(wa.Left + (wa.Width - sz.Width) / 2, wa.Top + (wa.Height - sz.Height) / 2);
            }
            _floating.Location = loc;
            if (waitDwmForDesktopCapture) _floating.CaptureDesktopBackdrop(true);
            _floating.ShowFloating(fadeIn);
        }

        public Form ActiveHostForm
        {
            get
            {
                if (_cfg.HideBackground && _floating != null && !_floating.IsDisposed && _floating.Visible)
                    return _floating;
                return this;
            }
        }

        public bool IsExiting { get { return _exiting; } }

        public bool IsAppWindowActive()
        {
            if (Form.ActiveForm != null) return true;
            if (ContainsFocus) return true;
            if (_floating != null && !_floating.IsDisposed && (_floating.ContainsFocus || _floating.IsSearchInputFocused)) return true;
            if (_settingsMenu != null && _settingsMenu.IsOpen && _settingsMenu.ContainsWindowFocus()) return true;
            if (_popup != null && !_popup.IsDisposed && _popup.Visible && _popup.ContainsFocus) return true;
            if (_glassMenu != null && !_glassMenu.IsDisposed && _glassMenu.Visible && _glassMenu.ContainsFocus) return true;
            if (unchecked(Environment.TickCount - _lastGlassMenuClosedTick) < 280) return true;
            return false;
        }

        public void AddDroppedPaths(string[] paths) { AddPaths(paths); }

        public void ToggleSelectedFavorite()
        {
            AppItem cur = CurrentSelectedItem();
            if (cur != null) ToggleFav(cur);
        }

        public void RequestCloseOrHideFromFloating()
        {
            if (_cfg.CloseToExit)
            {
                _exiting = true;
                Close();
            }
            else
            {
                HideToTray();
                if (_tray != null)
                    _tray.ShowBalloonTip(1200, "快捷启动器", "已缩到托盘，按热键可随时呼出。", ToolTipIcon.Info);
            }
        }

        private AppItem CurrentSelectedItem()
        {
            if (_cfg.HideBackground && _floating != null && !_floating.IsDisposed)
                return _floating.SelectedItem;
            return _grid != null ? _grid.SelectedItem : null;
        }

        private Rectangle ActiveDockItemScreenRect(int index)
        {
            if (_cfg.HideBackground && _floating != null && !_floating.IsDisposed && _floating.Visible)
                return _floating.DockItemScreenRect(index);
            return _dock.ItemScreenRect(index);
        }

        private void ShowFloatingBlankMenu()
        {
            if (_floating == null || _floating.IsDisposed) return;
            PContextMenu m = NewGlassMenu();
            m.Add(_floating.IsHudOpen ? "\uE70E" : "\uE70D",
                _floating.IsHudOpen ? "收起搜索与导航栏" : "展开搜索与导航栏", "Space",
                delegate { _floating.SetHudOpen(!_floating.IsHudOpen, true); });
            m.Add("\uE72C", "刷新桌面折射背景", "", delegate { _floating.RefreshDesktopBackdropLive(); Toast("已刷新桌面光学折射背景"); });
            m.Add("\uE81E", "关闭隐藏背景（恢复完整窗口）", "", delegate { SetHideBackground(false, true); });
            m.AddSeparator();
            m.Add("\uE710", "添加文件…", "", delegate { AddFiles(); });
            m.Add("\uE838", "打开扫描目录", "", delegate { OpenFolder(); });
            m.Add("\uE72C", "刷新列表", "F5", delegate { LoadItems(); });
            m.AddSeparator();
            m.Add("\uE713", "设置…", "F1", delegate { ToggleSettings(); });
            m.Add("\uE711", "隐藏到托盘", "Esc", delegate { HideToTray(); });
            m.ShowAt(ActiveHostForm, Cursor.Position, _cfg.WindowOpacity);
        }

        // ---------------------------------------------------------- 网格 ---
        private void BuildGrid()
        {
            _grid = new GridView();
            _grid.Backdrop = Tok.P.CanvasBg;
            _grid.SelectionChanged += delegate { UpdateHint(); };
            _grid.ActivateItem += delegate { Launch(false); };
            _grid.ContextMenuRequested += delegate(object s, EventArgs e) { ShowItemMenu(); };
            _grid.CtrlWheelDelta += delegate(object s, int d) { NudgeIconSizeByWheel(d); };
            _grid.AllowDrop = true;
            _grid.DragEnter += delegate(object s, DragEventArgs e)
            {
                e.Effect = e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)
                    ? DragDropEffects.Copy : DragDropEffects.None;
            };
            _grid.DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length == 0) return;
                AddPaths(files);      // 拖进来的文件/文件夹/快捷方式 = 添加为启动器项目
            };
            Controls.Add(_grid);
        }

        // -------------------------------------------------------- 状态栏 ---
        private void BuildStatusBar()
        {
            _statusBar = new GlassBar();
            _statusBar.EdgeAtBottom = false;   // 状态栏：顶边分割线
            _statusBar.Backdrop = Tok.P.CanvasBg;
            Controls.Add(_statusBar);
        }

        // ---------------------------------------------------------- 帧率自检 ---
        // Plan §5.2 要求动效帧率 ≥60fps。让 ticker 连续跑 2 秒，记录 tick 次数与帧间隔后退出。
        private void StartFpsProbe()
        {
            int startTick = Fx.TickCount;
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            Fx.ForceRun(true);

            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 2000;
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                sw.Stop();
                Fx.ForceRun(false);
                int ticks = Fx.TickCount - startTick;
                double fps = ticks / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("frames=" + ticks);
                sb.AppendLine("seconds=" + sw.Elapsed.TotalSeconds.ToString("0.00"));
                sb.AppendLine("fps=" + fps.ToString("0.0"));
                sb.AppendLine("frameAvg=" + (ticks > 0 ? (Fx.SumFrameMs / (double)ticks).ToString("0.0") : "0"));
                sb.AppendLine("frameMin=" + (ticks > 0 ? Fx.MinFrameMs : 0));
                sb.AppendLine("frameMax=" + Fx.MaxFrameMs);
                sb.AppendLine("timeBeginPeriodRet=" + Fx.BeginPeriodRet);
                sb.AppendLine("reducedMotion=" + (Fx.ReducedMotion ? "1" : "0"));
                sb.AppendLine("build=" + GlassCaps.Build);
                sb.AppendLine("material=" + GlassCaps.Material);
                sb.AppendLine("materialOk=" + (GlassCaps.MaterialOk ? "1" : "0"));
                sb.AppendLine("glassOk=" + (Tok.GlassOk ? "1" : "0"));
                try { File.WriteAllText(FpsProbePath, sb.ToString(), Encoding.UTF8); } catch { }
                _exiting = true;
                Close();
            };
            t.Start();
        }

        // ---------------------------------------------------------- 布局 ---
        private void LayoutShell()
        {
            if (_topBar == null || _grid == null || _statusBar == null) return;
            int topH = Tok.Px(64), statusH = Tok.Px(34);

            _topBar.SetBounds(0, 0, ClientSize.Width, topH);
            _statusBar.SetBounds(0, ClientSize.Height - statusH, ClientSize.Width, statusH);
            _grid.SetBounds(0, topH, Math.Max(1, ClientSize.Width), ClientSize.Height - topH - statusH);

            // 顶栏三联等高 Liquid Glass 胶囊布局：左·灵动时钟/日夜胶囊 / 中·无字晶透搜索胶囊 / 右·功能 Dock 胶囊
            int pad = Tok.Px(18);
            int pillH = Tok.Px(42);
            int gap = Tok.Px(14);

            int liveW = _livePill != null ? _livePill.PreferredWidth() : 0;
            if (_livePill != null) _livePill.SetBounds(pad, (topH - pillH) / 2, liveW, pillH);

            int dockW = _dock.PreferredWidth();
            int dockX = ClientSize.Width - pad - dockW;
            _dock.SetBounds(dockX, (topH - pillH) / 2, dockW, pillH);

            int searchH = Tok.Px(44);
            int minLeft = pad + (liveW > 0 ? liveW + gap : 0);
            int maxRight = dockX - gap;
            int avail = Math.Max(Tok.Px(140), maxRight - minLeft);
            int idealW = Math.Min(Tok.Px(460), avail);
            // 优先全窗体水平居中（极致对称一体感），窄屏自动避让左右胶囊
            int searchX = (ClientSize.Width - idealW) / 2;
            if (searchX + idealW > maxRight) searchX = maxRight - idealW;
            if (searchX < minLeft) searchX = minLeft;
            _search.SetBounds(searchX, (topH - searchH) / 2, Math.Max(Tok.Px(140), Math.Min(idealW, maxRight - searchX)), searchH);

            _topBar.Invalidate();
            _statusBar.Invalidate();
        }

        // ---------------------------------------------------------- 数据 ---
        // 启动零阻塞秒开：直接加载本地二进制快照 + 已解码图标（< 10ms）
        private void LoadItemsFast()
        {
            List<AppItem> cached;
            Dictionary<string, CachedFileStamp> stamps;
            if (QuickCache.TryLoad(_cfg, _iconSizePx, out cached, out stamps) && cached != null)
            {
                _all = cached;
                _cachedStamps = stamps;
                _cacheHitOnStart = true;
                ApplyFilter();
                return;
            }
            _cacheHitOnStart = false;
            _cachedStamps = null;
            _all = new List<AppItem>();
            ApplyFilter();
        }

        private void StartStartupBackgroundTasks()
        {
            _watcher = new AutoWatch(this);
            RestartWatcher();

            bool needInitialSync = !_cfg.InitialSyncDone;
            bool cacheHit = _cacheHitOnStart;
            Dictionary<string, CachedFileStamp> stamps = _cachedStamps;
            int size = _iconSizePx;

            Thread bg = new Thread(delegate()
            {
                try
                {
                    int synced = 0;
                    if (needInitialSync)
                        synced = AutoWatch.RunInitialSync(_cfg);

                    bool dirty = !cacheHit || synced > 0 || QuickCache.HasDirectoryChanged(_cfg, stamps);
                    if (!dirty)
                    {
                        // 目录与缓存完全一致：检查是否还有自定义项缺图标即可
                        if (!IsDisposed && IsHandleCreated)
                        {
                            try { BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) LoadIconsChunked(); }); }
                            catch { }
                        }
                        return;
                    }

                    // 后台 STA 线程执行扫描 + 增量图标提取，不卡顿主窗口一毫秒
                    ScanAndApplyOnBackgroundSta(stamps, size, synced > 0 ? "已自动整合 " + synced + " 个本机软件快捷方式" : null);
                }
                catch { }
            });
            bg.SetApartmentState(ApartmentState.STA);
            bg.IsBackground = true;
            bg.Start();
        }

        private void ScanAndApplyOnBackgroundSta(Dictionary<string, CachedFileStamp> reusableStamps, int size, string toastAfter)
        {
            int gen = Interlocked.Increment(ref _scanGen);
            List<AppItem> fresh = Scanner.Scan(_cfg);

            // 复用未变动文件的已缓存图标，只对新增/修改项提取图标
            for (int i = 0; i < fresh.Count; i++)
            {
                if (gen != _scanGen || IsDisposed) return;
                AppItem it = fresh[i];
                if (!it.IsCustom && reusableStamps != null && !string.IsNullOrEmpty(it.LinkPath))
                {
                    CachedFileStamp st;
                    if (reusableStamps.TryGetValue(it.LinkPath, out st) && st.Item != null && st.Item.Icon != null)
                    {
                        try
                        {
                            FileInfo fi = new FileInfo(it.LinkPath);
                            if (fi.Exists && fi.LastWriteTimeUtc.Ticks == st.WriteTicks && fi.Length == st.Length)
                            {
                                it.Icon = st.Item.Icon;
                                it.GlowColor = st.Item.GlowColor;
                                continue;
                            }
                        }
                        catch { }
                    }
                }
                try
                {
                    it.Icon = Icons.For(it, size);
                    if (it.Icon != null && it.GlowColor.IsEmpty)
                        it.GlowColor = Icons.DominantColor(it.Icon);
                }
                catch { }
            }

            if (gen != _scanGen || IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (gen != _scanGen || IsDisposed) return;
                    _all = fresh;
                    _cachedStamps = null;
                    ApplyFilter();
                    QuickCache.SaveAsync(_cfg, _iconSizePx, _all);
                    if (!string.IsNullOrEmpty(toastAfter)) Toast(toastAfter);
                });
            }
            catch { }
        }

        private void LoadItems()
        {
            Icons.ClearCache();
            int size = _iconSizePx;
            Thread bg = new Thread(delegate()
            {
                try { ScanAndApplyOnBackgroundSta(null, size, null); }
                catch { }
            });
            bg.SetApartmentState(ApartmentState.STA);
            bg.IsBackground = true;
            bg.Start();
        }

        private void ApplyFilter() { ApplyFilter(false); }

        private void ApplyFilter(bool animateCascade)
        {
            string q = _search == null ? "" : _search.Value;

            // 先按"收藏 / 分组"筛选，再做搜索（搜索排序里已经带收藏与最近使用加权）
            List<AppItem> pool = new List<AppItem>();
            foreach (AppItem it in _all)
            {
                if (_favOnly && !it.Fav) continue;
                if (_groupFilter.Length > 0 && !string.Equals(it.Group, _groupFilter, StringComparison.OrdinalIgnoreCase)) continue;
                pool.Add(it);
            }
            List<AppItem> shown = Scanner.Filter(pool, q);
            if (_recentFirst && q.Trim().Length == 0 && shown.Count > 1)
            {
                shown.Sort(delegate(AppItem a, AppItem b)
                {
                    int c = b.LastUsed.CompareTo(a.LastUsed);
                    if (c != 0) return c;
                    c = b.UseCount.CompareTo(a.UseCount);
                    if (c != 0) return c;
                    if (a.Fav != b.Fav) return a.Fav ? -1 : 1;
                    return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                });
            }

            _grid.SetItems(shown, _iconSizePx, _cfg.ShowLabels, _cfg.Gap, _cfg.LayoutAuto, _cfg.Columns);
            if (animateCascade) _grid.TriggerCascade();
            _grid.SelectFirst();

            // 空状态：分"完全没有项目"和"筛选/搜索没有结果"两种
            string emptyGlyph = _grid.EmptyGlyph;
            string emptyTitle = _grid.EmptyTitle;
            string emptyHint = _grid.EmptyHint;
            if (_all.Count == 0)
            {
                emptyGlyph = "\uE71D";
                emptyTitle = "还没有任何项目";
                emptyHint = "把快捷方式放进 " + _cfg.ResolvedDir + "，或在设置「自动收录」中一键整合本机软件";
            }
            else if (shown.Count == 0)
            {
                emptyGlyph = "\uE721";
                emptyTitle = "没有匹配的项目";
                emptyHint = _favOnly ? "当前只看收藏，点顶栏星标退出收藏筛选"
                    : (_groupFilter.Length > 0 ? "当前分组「" + _groupFilter + "」下没有项目，点分组按钮切回全部" : "换个关键词再试");
            }
            _grid.EmptyGlyph = emptyGlyph;
            _grid.EmptyTitle = emptyTitle;
            _grid.EmptyHint = emptyHint;
            _grid.Invalidate();

            bool filtering = _favOnly || _groupFilter.Length > 0;
            string statusText = "共 " + _all.Count + " 项" + (filtering || q.Trim().Length > 0 ? " · 显示 " + shown.Count : "");
            if (_floating != null && !_floating.IsDisposed)
            {
                _floating.EmptyGlyph = emptyGlyph;
                _floating.EmptyTitle = emptyTitle;
                _floating.EmptyHint = emptyHint;
                _floating.SetItems(shown, _iconSizePx, _cfg.ShowLabels, _cfg.Gap, _cfg.LayoutAuto, _cfg.Columns);
                _floating.SelectFirst();
                _floating.SetStatusCount(statusText);
            }
            if (_statusBar != null)
            {
                _statusBar.LeftStatus = statusText;
                _statusBar.Invalidate();
            }
            UpdateHint();
        }

        private void ApplyLayoutSettings()
        {
            if (_grid == null) return;
            _grid.SetLayout(_cfg.Gap, _cfg.LayoutAuto, _cfg.Columns, _cfg.ShowLabels);
            if (_floating != null && !_floating.IsDisposed)
                _floating.SetLayout(_cfg.Gap, _cfg.LayoutAuto, _cfg.Columns, _cfg.ShowLabels);
            ScheduleSave();
            UpdateHint();
            _grid.SelectFirst();
            if (_floating != null && !_floating.IsDisposed) _floating.SelectFirst();
        }

        // 实时拖动「图标大小」滑块：60fps+ 零 IO 即时缩放预览（不清空图标、不重抽 Shell 图标）
        public void ApplyIconSizeFromConfigFast()
        {
            int nextPx = Tok.Px(_cfg.IconSize);
            if (_iconSizePx == nextPx) return;
            _iconSizePx = nextPx;
            LiquidLens.FastResizeMode = true;

            if (_grid != null && !_grid.IsDisposed) _grid.SetIconSizeFast(_iconSizePx);
            if (_floating != null && !_floating.IsDisposed) _floating.SetIconSizeFast(_iconSizePx);

            if (_iconSettleTimer == null)
            {
                _iconSettleTimer = new System.Windows.Forms.Timer();
                _iconSettleTimer.Interval = 220;
                _iconSettleTimer.Tick += delegate
                {
                    _iconSettleTimer.Stop();
                    OnIconSizeSettled();
                };
            }
            _iconSettleTimer.Stop();
            _iconSettleTimer.Start();
        }

        private void OnIconSizeSettled()
        {
            LiquidLens.FastResizeMode = false;
            LiquidLens.ClearIconCache();

            // 仅当目标尺寸超出已有位图分辨率时，才在后台静默补采高清源图（期间保持旧图可见，绝不闪白！）
            bool needUpgrade = false;
            for (int i = 0; i < _all.Count; i++)
            {
                Bitmap b = _all[i].Icon;
                if (b == null || b.Width < _iconSizePx) { needUpgrade = true; break; }
            }

            if (_grid != null && !_grid.IsDisposed) _grid.Invalidate();
            if (_floating != null && !_floating.IsDisposed) _floating.RefreshView();

            if (needUpgrade) UpgradeIconsInBackground(_iconSizePx);
            else QuickCache.SaveAsync(_cfg, _iconSizePx, _all);
        }

        private void UpgradeIconsInBackground(int targetSize)
        {
            if (IsDisposed || !IsHandleCreated) return;
            int gen = ++_iconGen;
            List<AppItem> list = new List<AppItem>(_all);
            Thread bg = new Thread(delegate()
            {
                try
                {
                    Icons.ClearCache();
                    List<KeyValuePair<AppItem, Bitmap>> upgraded = new List<KeyValuePair<AppItem, Bitmap>>();
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (gen != _iconGen || IsDisposed) return;
                        AppItem it = list[i];
                        if (it.Icon != null && it.Icon.Width >= targetSize) continue;
                        try
                        {
                            Bitmap fresh = Icons.For(it, targetSize);
                            if (fresh != null) upgraded.Add(new KeyValuePair<AppItem, Bitmap>(it, fresh));
                        }
                        catch { }
                    }
                    if (gen != _iconGen || IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (gen != _iconGen || IsDisposed) return;
                        for (int i = 0; i < upgraded.Count; i++)
                        {
                            upgraded[i].Key.Icon = upgraded[i].Value;
                            if (upgraded[i].Key.GlowColor.IsEmpty)
                                upgraded[i].Key.GlowColor = Icons.DominantColor(upgraded[i].Value);
                        }
                        LiquidLens.ClearIconCache();
                        if (_grid != null && !_grid.IsDisposed) _grid.Invalidate();
                        if (_floating != null && !_floating.IsDisposed) _floating.RefreshView();
                        QuickCache.SaveAsync(_cfg, targetSize, _all);
                    });
                }
                catch { }
            });
            bg.SetApartmentState(ApartmentState.STA);
            bg.IsBackground = true;
            bg.Start();
        }

        private void ApplyIconSize()
        {
            ApplyIconSizeFromConfigFast();
        }

        // 图标分批提取：不阻塞 UI，逐批刷新（带代际号防止并发刷新互相覆盖）
        private void LoadIconsChunked()
        {
            if (IsDisposed || !IsHandleCreated) return;   // 构造阶段还没有句柄，等 Shown 里再补
            int gen = ++_iconGen;
            List<AppItem> list = _all;
            int size = _iconSizePx;
            int index = 0;
            MethodInvoker step = null;
            step = delegate
            {
                if (gen != _iconGen || IsDisposed || !IsHandleCreated) return;
                int budget = 4;
                while (index < list.Count && budget-- > 0)
                {
                    AppItem it = list[index++];
                    if (it.Icon != null) continue;
                    try
                    {
                        it.Icon = Icons.For(it, size);
                        if (it.Icon != null && it.GlowColor.IsEmpty)
                            it.GlowColor = Icons.DominantColor(it.Icon);
                    }
                    catch { }
                }
                if (_grid != null && !_grid.IsDisposed) _grid.Invalidate();
                if (_floating != null && !_floating.IsDisposed) _floating.RefreshView();
                if (index < list.Count && gen == _iconGen && !IsDisposed && IsHandleCreated)
                    BeginInvoke(step);
                else if (gen == _iconGen && !IsDisposed)
                    QuickCache.SaveAsync(_cfg, size, list);
            };
            BeginInvoke(step);
        }

        // 状态栏右侧不再常驻显示目标路径（按要求移除），只保留短暂操作反馈
        private void UpdateHint() { }

        private System.Windows.Forms.Timer _toastTimer;

        public void ShowToastMessage(string text) { Toast(text); }

        private void Toast(string text)
        {
            if (_cfg.HideBackground && _floating != null && !_floating.IsDisposed && _floating.Visible)
            {
                _floating.ShowToast(text);
                return;
            }
            if (_statusBar == null) return;
            _statusBar.RightStatus = text;
            _statusBar.Invalidate();
            if (_toastTimer == null)
            {
                _toastTimer = new System.Windows.Forms.Timer();
                _toastTimer.Interval = 2600;
                _toastTimer.Tick += delegate
                {
                    _toastTimer.Stop();
                    if (_statusBar != null) { _statusBar.RightStatus = ""; _statusBar.Invalidate(); }
                };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        // ---------------------------------------------------------- 启动 ---
        private void Launch(bool asAdmin)
        {
            AppItem it = CurrentSelectedItem();
            if (it == null) return;
            string err = Launcher.Open(it, asAdmin);
            if (err == Launcher.CancelledResult) return;
            if (err != null)
            {
                MessageBox.Show(ActiveHostForm, "无法启动 “" + it.Name + "”\r\n\r\n" + err, "快捷启动器",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Lib.RecordUse(it.Id);      // 记录最近使用与频率（仅本地，不上传）
            if (_cfg.ExitAfterLaunch)
            {
                _exiting = true;
                Close();
            }
            else
            {
                HideToTray();
            }
        }

        private PContextMenu NewGlassMenu() { return NewGlassMenu(""); }

        private PContextMenu NewGlassMenu(string tag)
        {
            if (_glassMenu != null && !_glassMenu.IsDisposed)
                _glassMenu.CloseSafe();
            PContextMenu m = new PContextMenu();
            m.MenuTag = tag ?? "";
            m.MenuDismissed += delegate
            {
                _lastGlassMenuTag = m.MenuTag;
                _lastGlassMenuClosedTick = Environment.TickCount;
            };
            _glassMenu = m;
            return m;
        }

        private bool TryToggleExistingGlassMenu(string tag)
        {
            if (_glassMenu != null && !_glassMenu.IsDisposed && _glassMenu.Visible && _glassMenu.MenuTag == tag)
            {
                _glassMenu.CloseSafe();
                return true;
            }
            if (_lastGlassMenuTag == tag && unchecked(Environment.TickCount - _lastGlassMenuClosedTick) < 280)
                return true;
            return false;
        }

        private void ShowItemMenu()
        {
            AppItem it = CurrentSelectedItem();
            if (it == null) return;

            PContextMenu m = NewGlassMenu();
            bool isWebUrl = it.IsCustom && it.Kind == "url";
            m.Add("\uE768", "打开", "Enter", delegate { Launch(false); });
            if (!isWebUrl)
                m.Add("\uEA18", "以管理员身份运行", "", delegate { Launch(true); });
            m.AddSeparator();
            m.Add(it.Fav ? "\uE734" : "\uE735", it.Fav ? "取消收藏" : "收藏", "Ctrl+D", delegate { ToggleFav(it); });
            m.Add("\uE70F", "编辑项目…", "", delegate { EditItem(it); });
            m.AddSeparator();
            if (!isWebUrl)
                m.Add("\uE838", "打开文件所在位置", "", delegate { Launcher.RevealInExplorer(it); });
            m.Add("\uE8C8", "复制目标路径", "", delegate
            {
                try
                {
                    string txt = it.Target.Length > 0 ? it.Target : it.LinkPath;
                    if (!string.IsNullOrEmpty(txt))
                    {
                        Clipboard.SetText(txt);
                        Toast("已复制目标路径");
                    }
                }
                catch { }
            });
            m.Add("\uE72C", "刷新列表", "F5", delegate { LoadItems(); });
            m.AddSeparator();
            if (it.IsCustom)
            {
                m.AddDanger("\uE74D", "一键移除", delegate { RemoveItemInstant(it); });
            }
            else
            {
                m.Add("\uED1A", "仅在启动器中隐藏", "", delegate { HideItem(it); });
                string delLabel = (it.Ext == ".lnk" || it.Ext == ".url" || it.Ext == ".appref-ms")
                    ? "一键删除快捷方式" : "一键删除该文件";
                m.AddDanger("\uE74D", delLabel, delegate { DeleteShortcutItem(it); });
            }
            m.ShowAt(ActiveHostForm, Cursor.Position, _cfg.WindowOpacity);
        }

        public void OpenFolder()
        {
            try
            {
                string dir = _cfg.ResolvedDir;
                if (string.IsNullOrEmpty(dir)) return;
                if (!Directory.Exists(dir))
                {
                    if (!Path.IsPathRooted((_cfg.Dir ?? "").Trim()))
                    {
                        try { Directory.CreateDirectory(dir); } catch { }
                    }
                    if (!Directory.Exists(dir))
                    {
                        Toast("扫描目录不存在：" + dir);
                        return;
                    }
                }
                string full = Path.GetFullPath(dir);
                if (full.IndexOf('"') >= 0) return;
                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
            }
            catch { }
        }

        public void RestartWatcher()
        {
            if (_watcher == null) return;
            _watcher.Start(_cfg, delegate(string toastMsg)
            {
                if (IsDisposed) return;
                LoadItems();
                if (!string.IsNullOrEmpty(toastMsg)) Toast(toastMsg);
            });
        }

        // -------------------------------------------------------- 设置浮层 ---
        // 默认弹出仿 bilalgursen/liquid-glass 的向下倾泻二级液态玻璃设置菜单；
        // 高级配置（热键 / 路径 / 导入导出）可通过菜单内入口打开完整设置窗。
        public void ToggleSettings()
        {
            if (_settingsMenu != null && _settingsMenu.IsOpen)
            {
                _settingsMenu.CloseAnimated();
                return;
            }
            if (_settingsMenu != null && _settingsMenu.WasJustClosed)
                return;
            if (_popup != null && !_popup.IsDisposed && _popup.Visible)
            {
                _popup.CloseAnimated();
                return;
            }
            bool anyVisible = _cfg.HideBackground
                ? (_floating != null && !_floating.IsDisposed && _floating.Visible)
                : Visible;
            if (!anyVisible) ShowFromTray();
            if (_cfg.HideBackground && _floating != null && !_floating.IsDisposed && !_floating.IsHudOpen)
                _floating.SetHudOpen(true, false);

            if (_settingsMenu == null) _settingsMenu = new GlassSettingsMenu(_cfg, this);
            _settingsMenu.ShowUnder(ActiveDockItemScreenRect(_idxSettings));
        }

        public void ShowFullSettings()
        {
            if (_settingsMenu != null && _settingsMenu.IsOpen)
                _settingsMenu.CloseImmediate();
            bool anyVisible = _cfg.HideBackground
                ? (_floating != null && !_floating.IsDisposed && _floating.Visible)
                : Visible;
            if (!anyVisible) ShowFromTray();
            if (_popup == null || _popup.IsDisposed) _popup = new SettingsPopup(_cfg, this);
            _popup.Owner = ActiveHostForm;
            _popup.ShowNear(ActiveDockItemScreenRect(_idxSettings));
        }

        public void SaveNow() { SaveConfig(); }
        public void ReloadItems() { LoadItems(); }
        public void ApplyThemeFromConfig() { ApplyTheme(false); }
        public void ApplyThemeFromConfigSmooth() { ApplyTheme(true); }
        public void ApplyBackdropFromConfig()
        {
            Tok.SetBackdrop(_cfg.BgMode, _cfg.BgColor, _cfg.BgImagePath, _cfg.BgBlur, _cfg.BgBlurLevel);
            if (_topBar != null) _topBar.Invalidate(true);
            if (_statusBar != null) _statusBar.Invalidate(true);
            if (_grid != null) _grid.Invalidate();
            Invalidate(true);
        }
        public void ApplyLayoutFromConfig() { ApplyLayoutSettings(); }
        public void ApplyIconSizeFromConfig() { ApplyIconSize(); }

        // 应用新快捷键：成功返回 true 并写盘；失败给出原因（原快捷键会回退，保证仍可用）
        public bool ApplyHotkey(string spec, out string error)
        {
            error = "";
            uint mods, vk;
            if (!ParseHotkey(spec, out mods, out vk))
            {
                error = "格式不正确，例：Ctrl+Alt+Space 或 Ctrl+Shift+F9";
                return false;
            }
            Native.UnregisterHotKey(Handle, HotkeyId);
            _hotkeyOk = Native.RegisterHotKey(Handle, HotkeyId, mods, vk);
            if (!_hotkeyOk)
            {
                uint m2, v2;
                if (ParseHotkey(_cfg.Hotkey, out m2, out v2)) _hotkeyOk = Native.RegisterHotKey(Handle, HotkeyId, m2, v2);
                error = "该组合已被其它程序占用：" + spec;
                return false;
            }
            _cfg.Hotkey = spec;
            SaveConfig();
            SetTrayText("快捷启动器（" + spec + " 呼出）");
            return true;
        }

        private void SetTrayText(string text)
        {
            if (_tray == null) return;
            if (string.IsNullOrEmpty(text)) text = "快捷启动器";
            // WinForms NotifyIcon.Text 上限 63 字符，超出直接抛 ArgumentOutOfRangeException
            if (text.Length > 63) text = text.Substring(0, 62) + "…";
            try { _tray.Text = text; } catch { }
        }

        // -------------------------------------------------------- 收藏 / 添加 ---
        private void ToggleFav(AppItem it)
        {
            Lib.Meta m = Lib.Ensure(it.Id);
            m.Fav = !m.Fav;
            Lib.Save();
            LoadItems();
            Toast(m.Fav ? "已收藏：" + it.Name : "已取消收藏：" + it.Name);
        }

        private void EditItem(AppItem it)
        {
            using (EditDialog d = new EditDialog(it, _cfg))
            {
                d.ShowDialog(ActiveHostForm);
                if (d.Saved) LoadItems();
            }
        }

        private void RemoveItemInstant(AppItem it)
        {
            Lib.Remove(it.Id);
            Lib.AddIgnored(it.Name);
            if (!string.IsNullOrEmpty(it.Target)) Lib.AddIgnored(it.Target);
            Lib.Save();
            LoadItems();
            Toast("已从启动器移除（未删除原始文件）：" + it.Name);
        }

        private void DeleteShortcutItem(AppItem it)
        {
            if (it == null || it.IsCustom || string.IsNullOrEmpty(it.LinkPath)) return;
            try
            {
                string fullLink = Path.GetFullPath(it.LinkPath);
                string fullSelf = Path.GetFullPath(Application.ExecutablePath);
                if (string.Equals(fullLink, fullSelf, StringComparison.OrdinalIgnoreCase)) return;

                bool toBin;
                if (!Native.RecycleOrDeleteFile(fullLink, out toBin))
                {
                    Toast("删除失败（文件可能被占用或无权限）：" + it.Name);
                    return;
                }
                Lib.Remove(it.Id);
                Lib.AddIgnored(it.Name);
                if (!string.IsNullOrEmpty(it.Target)) Lib.AddIgnored(it.Target);
                Lib.Save();
                LoadItems();
                Toast(toBin ? "已删除快捷方式（可从回收站恢复）：" + it.Name : "已删除快捷方式：" + it.Name);
            }
            catch
            {
                Toast("删除失败：" + it.Name);
            }
        }

        private void HideItem(AppItem it)
        {
            Lib.Meta m = Lib.Ensure(it.Id);
            m.Hidden = true;
            Lib.AddIgnored(it.Name);
            if (!string.IsNullOrEmpty(it.Target)) Lib.AddIgnored(it.Target);
            Lib.Save();
            LoadItems();
            Toast("已在启动器中隐藏，后续不会再自动收录");
        }

        private void ShowAddMenu()
        {
            if (TryToggleExistingGlassMenu("add")) return;
            PContextMenu m = NewGlassMenu("add");
            m.Add("\uE7C3", "添加文件…", "", delegate { AddFiles(); });
            m.Add("\uE838", "添加文件夹…", "", delegate { AddFolder(); });
            m.Add("\uE774", "添加网址…", "", delegate { AddUrlDialog(); });
            m.AddSeparator();
            m.AddHint("也可将文件/文件夹直接拖进窗口");
            Rectangle ar = ActiveDockItemScreenRect(_idxAdd);
            m.ShowAt(ActiveHostForm, new Point(ar.Left, ar.Bottom + Tok.Px(6)), _cfg.WindowOpacity);
        }

        private void AddFiles()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "所有文件|*.*";
                d.Multiselect = true;
                if (d.ShowDialog(ActiveHostForm) == DialogResult.OK) AddPaths(d.FileNames);
            }
        }

        private void AddFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "选择要添加的文件夹";
                if (d.ShowDialog(ActiveHostForm) == DialogResult.OK) AddPaths(new string[] { d.SelectedPath });
            }
        }

        private void AddUrlDialog()
        {
            using (Form f = new Form())
            {
                f.Text = "添加网址";
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.BackColor = Tok.P.Surface;
                f.Font = Tok.FBody;
                f.KeyPreview = true;
                f.ClientSize = new Size(Tok.Px(420), Tok.Px(136));
                f.HandleCreated += delegate { Glass.Apply(f.Handle, Tok.P.IsDark); };

                PInput box = new PInput();
                box.Backdrop = Tok.P.Surface;
                box.ApplyTheme();
                box.Value = "https://";
                box.SetBounds(Tok.Px(20), Tok.Px(20), Tok.Px(380), Tok.Px(42));
                f.Controls.Add(box);

                Label err = new Label();
                err.ForeColor = Tok.P.Danger;
                err.Font = Tok.FCaption;
                err.AutoSize = false;
                err.SetBounds(Tok.Px(20), Tok.Px(66), Tok.Px(284), Tok.Px(20));
                f.Controls.Add(err);

                PButton ok = new PButton("添加", BtnKind.Primary);
                ok.Backdrop = Tok.P.Surface;
                ok.ApplyTheme();
                ok.SetBounds(Tok.Px(312), Tok.Px(88), Tok.Px(88), Tok.Px(30));
                string url = null;
                MethodInvoker submit = delegate
                {
                    string v = box.Value.Trim();
                    if (v.Length == 0 || v == "https://" || v == "http://")
                    {
                        err.Text = "请输入完整网址";
                        return;
                    }
                    if (v.IndexOf("://", StringComparison.Ordinal) < 0) v = "https://" + v;
                    if (!Lib.IsSafeUrl(v))
                    {
                        err.Text = "网址格式无效（仅支持 http:// 或 https://）";
                        return;
                    }
                    url = v;
                    f.DialogResult = DialogResult.OK;
                    f.Close();
                };
                ok.Click += delegate { submit(); };
                f.Controls.Add(ok);
                f.KeyDown += delegate(object s, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Escape) { f.DialogResult = DialogResult.Cancel; f.Close(); e.Handled = true; }
                    else if (e.KeyCode == Keys.Enter) { submit(); e.Handled = true; e.SuppressKeyPress = true; }
                };
                if (f.ShowDialog(ActiveHostForm) == DialogResult.OK && url != null) AddPaths(new string[] { url });
            }
        }

        // 统一入口：文件 / 文件夹 / 网址（拖拽也走这里）
        private void AddPaths(string[] paths)
        {
            int added = 0;
            foreach (string raw in paths)
            {
                string p = (raw ?? "").Trim();
                if (p.Length == 0) continue;
                string kind;
                if (Lib.IsSafeUrl(p)) kind = "url";
                else if (Directory.Exists(p)) kind = "folder";
                else if (File.Exists(p)) kind = "file";
                else continue;
                Lib.AddCustom(kind, p, null);
                added++;
            }
            if (added > 0)
            {
                LoadItems();
                Toast("已添加 " + added + " 项");
            }
        }

        private void ShowGroupMenu()
        {
            if (TryToggleExistingGlassMenu("group")) return;
            PContextMenu m = NewGlassMenu("group");
            m.AddCheck("全部项目", _groupFilter.Length == 0, delegate
            {
                _groupFilter = "";
                UpdateGroupButton();
                ApplyFilter();
            });
            m.AddSeparator();
            foreach (string g in Lib.Groups)
            {
                string gg = g;
                int n = 0;
                foreach (AppItem it in _all)
                    if (string.Equals(it.Group, gg, StringComparison.OrdinalIgnoreCase)) n++;
                bool sel = string.Equals(_groupFilter, gg, StringComparison.OrdinalIgnoreCase);
                m.AddCheck(gg + (n > 0 ? "（" + n + "）" : "（空）"), sel, delegate
                {
                    _groupFilter = gg;
                    UpdateGroupButton();
                    ApplyFilter();
                });
            }
            Rectangle gr = ActiveDockItemScreenRect(_idxGroup);
            m.ShowAt(ActiveHostForm, new Point(gr.Left, gr.Bottom + Tok.Px(6)), _cfg.WindowOpacity);
        }

        private void UpdateGroupButton()
        {
            bool active = _groupFilter.Length > 0;
            string tip = active ? "当前分组：" + _groupFilter + "（点击切换）" : "按分组筛选";
            if (_dock != null) _dock.UpdateItem(_idxGroup, "\uE71C", active, tip);
            if (_floating != null && !_floating.IsDisposed) _floating.UpdateDockItem(_idxGroup, "\uE71C", active, tip);
        }

        // -------------------------------------------------------- 主题 ---
        private void ApplyTheme() { ApplyTheme(false); }

        private void ApplyTheme(bool deferDwm)
        {
            Tok.Use(_cfg.Appearance);
            Tok.SetBackdrop(_cfg.BgMode, _cfg.BgColor, _cfg.BgImagePath, _cfg.BgBlur, _cfg.BgBlurLevel);
            BackColor = Tok.P.CanvasBg;
            Font = Tok.FBody;

            _topBar.ApplyTheme();
            _statusBar.ApplyTheme();
            _grid.Backdrop = Tok.P.CanvasBg;

            if (_livePill != null) _livePill.ApplyTheme();
            _search.Backdrop = Tok.BarSolid;
            _search.ApplyTheme();
            _search.SetCue(CueText);

            if (_dock != null)
            {
                _dock.ApplyTheme();
                UpdateFavButton();
                UpdateGroupButton();
                UpdateAutoExitButton();
                UpdateHideBgButton();
            }
            if (_floating != null && !_floating.IsDisposed)
                _floating.ApplyTheme();

            ApplyWindowOpacity();
            Invalidate(true);
            _grid.Invalidate();

            // 切外观时把较重的 DWM 标题栏材质重设延后 180ms，确保设置面板的弹簧滑块 60fps 丝滑无卡顿
            if (deferDwm)
            {
                if (_dwmTimer == null)
                {
                    _dwmTimer = new System.Windows.Forms.Timer();
                    _dwmTimer.Interval = 180;
                    _dwmTimer.Tick += delegate
                    {
                        _dwmTimer.Stop();
                        if (!IsDisposed && IsHandleCreated) Glass.Apply(Handle, Tok.P.IsDark);
                    };
                }
                _dwmTimer.Stop();
                _dwmTimer.Start();
            }
            else
            {
                Glass.Apply(Handle, Tok.P.IsDark);
            }
        }

        // -------------------------------------------------------- 保存 ---
        public void ScheduleSave()
        {
            if (_saveTimer == null)
            {
                _saveTimer = new System.Windows.Forms.Timer();
                _saveTimer.Interval = 400;
                _saveTimer.Tick += delegate { _saveTimer.Stop(); SaveConfig(); };
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void SaveConfig()
        {
            try
            {
                // 只记"正常"窗口状态下的客户区尺寸；最大化/最小化时不覆盖
                if (_cfg.HideBackground && _floating != null && !_floating.IsDisposed && _floating.Visible && _floating.WindowState == FormWindowState.Normal)
                {
                    _cfg.WinW = _floating.ClientSize.Width;
                    _cfg.WinH = _floating.ClientSize.Height;
                    _cfg.WinX = _floating.Location.X;
                    _cfg.WinY = _floating.Location.Y;
                }
                else if (Visible && WindowState == FormWindowState.Normal)
                {
                    _cfg.WinW = ClientSize.Width;
                    _cfg.WinH = ClientSize.Height;
                    _cfg.WinX = Location.X;
                    _cfg.WinY = Location.Y;
                }
                _cfg.Save();
            }
            catch { }
        }

        // -------------------------------------------------------- 窗口尺寸 ---
        // 允许的最大尺寸：当前屏幕工作区减去一点余量，避免把窗口设到屏幕外
        private Size ClampToWork(Size s)
        {
            Screen scr = IsHandleCreated ? Screen.FromControl(this) : Screen.PrimaryScreen;
            Rectangle wa = scr.WorkingArea;
            int maxW = Math.Max(Tok.Px(680), wa.Width - Tok.Px(24));
            int maxH = Math.Max(Tok.Px(480), wa.Height - Tok.Px(24));
            return new Size(Math.Max(Tok.Px(680), Math.Min(s.Width, maxW)),
                            Math.Max(Tok.Px(480), Math.Min(s.Height, maxH)));
        }

        public Size CurrentClientSize
        {
            get
            {
                if (_cfg.HideBackground && _floating != null && !_floating.IsDisposed)
                    return _floating.ClientSize;
                return ClientSize;
            }
        }
        public bool WindowLocked { get { return _cfg.WinLock; } }

        public void SetWindowLocked(bool locked) { SetWindowLocked(locked, true); }

        private void SetWindowLocked(bool locked, bool persist)
        {
            bool popupOpen = _popup != null && !_popup.IsDisposed && _popup.Visible;
            if (popupOpen) _popup.Owner = null;
            _cfg.WinLock = locked;
            FormBorderStyle = locked ? FormBorderStyle.FixedSingle : FormBorderStyle.Sizable;
            MaximizeBox = !locked;
            if (locked)
            {
                MinimumSize = Size;          // 固定：拖边框改不了尺寸
                MaximumSize = Size;
            }
            else
            {
                MaximumSize = new Size(0, 0);
                MinimumSize = new Size(Tok.Px(680), Tok.Px(480));
            }
            if (persist) SaveNow();
            if (_grid != null) ApplyTheme();   // 边框样式变化会重建句柄，材质/主题要重新应用
            if (popupOpen && _popup != null && !_popup.IsDisposed)
            {
                _popup.Owner = ActiveHostForm;
                _popup.Show();
                _popup.Activate();
            }
        }

        // 设置里点步进时调用：参数是客户区物理像素
        public void ApplyWindowSize(int clientW, int clientH)
        {
            Size target = ClampToWork(new Size(clientW, clientH));
            bool locked = _cfg.WinLock;
            if (locked) MaximumSize = new Size(0, 0);   // 先松开上限，否则改不动
            MinimumSize = new Size(0, 0);
            ClientSize = target;
            MinimumSize = new Size(Tok.Px(680), Tok.Px(480));
            if (locked) { MinimumSize = Size; MaximumSize = Size; }
            if (_floating != null && !_floating.IsDisposed) _floating.Size = target;
            _cfg.WinW = target.Width;
            _cfg.WinH = target.Height;
            ScheduleSave();
        }

        private void OnFormKeyPress(object sender, KeyPressEventArgs e)
        {
            if (_search == null || _search.Focused2 || char.IsControl(e.KeyChar)) return;
            if ((ModifierKeys & (Keys.Control | Keys.Alt)) != Keys.None) return;
            _search.AppendChar(e.KeyChar);
            e.Handled = true;
        }

        // -------------------------------------------------------- 键盘 ---
        // 对标 macOS Spotlight：有搜索词时 ←/→ 正常编辑文本、Esc 先清空再收起；搜索为空时方向键直控网格
        private void OnFormKeyDown(object sender, KeyEventArgs e)
        {
            bool editingSearch = _search != null && _search.Focused2 && _search.TextLength > 0;
            switch (e.KeyCode)
            {
                case Keys.F5: LoadItems(); e.Handled = true; break;
                case Keys.Left:
                    if (!editingSearch) { _grid.MoveSelection(-1, 0); e.Handled = true; }
                    break;
                case Keys.Right:
                    if (!editingSearch) { _grid.MoveSelection(1, 0); e.Handled = true; }
                    break;
                case Keys.Up: _grid.MoveSelection(0, -1); e.Handled = true; break;
                case Keys.Down: _grid.MoveSelection(0, 1); e.Handled = true; break;
                case Keys.Enter: Launch(false); e.Handled = true; e.SuppressKeyPress = true; break;
                case Keys.Escape:
                    if (_search != null && _search.TextLength > 0)
                    {
                        _search.ClearText();
                        if (_grid != null) _grid.Focus();
                    }
                    else if (_search != null && _search.Focused2)
                    {
                        if (_grid != null) _grid.Focus();
                    }
                    else HideToTray();
                    e.Handled = true;
                    break;
                case Keys.F1: ToggleSettings(); e.Handled = true; break;
                case Keys.D:
                    if (e.Control)
                    {
                        AppItem cur = _grid.SelectedItem;
                        if (cur != null) ToggleFav(cur);
                        e.Handled = true;
                    }
                    break;
            }
        }

        // -------------------------------------------------------- 托盘/热键 ---
        private void BuildTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = Icon != null ? Icon : SystemIcons.Application;
            SetTrayText(string.IsNullOrEmpty(_cfg.Hotkey) ? "快捷启动器" : "快捷启动器（" + _cfg.Hotkey + " 呼出）");
            _tray.Visible = true;
            _tray.DoubleClick += delegate { ShowFromTray(); };

            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add("显示 / 隐藏", null, delegate { ToggleWindow(); });
            m.Items.Add("刷新列表 (F5)", null, delegate { LoadItems(); });
            m.Items.Add("设置…", null, delegate { ToggleSettings(); });
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem autoExit = new ToolStripMenuItem("启动软件后自动退出");
            autoExit.Checked = _cfg.ExitAfterLaunch;
            autoExit.Click += delegate
            {
                SetExitAfterLaunch(!_cfg.ExitAfterLaunch, true);
                autoExit.Checked = _cfg.ExitAfterLaunch;
            };
            m.Items.Add(autoExit);
            ToolStripMenuItem hideBg = new ToolStripMenuItem("隐藏背景（图标悬浮桌面）");
            hideBg.Checked = _cfg.HideBackground;
            hideBg.Click += delegate
            {
                SetHideBackground(!_cfg.HideBackground, true);
                hideBg.Checked = _cfg.HideBackground;
            };
            m.Items.Add(hideBg);
            ToolStripMenuItem auto = new ToolStripMenuItem("开机自动启动");
            auto.Checked = AutostartEnabled();
            m.Opening += delegate
            {
                auto.Checked = AutostartEnabled();
                autoExit.Checked = _cfg.ExitAfterLaunch;
                hideBg.Checked = _cfg.HideBackground;
            };
            auto.Click += delegate
            {
                bool now = ToggleAutostart();
                auto.Checked = now;
                _tray.ShowBalloonTip(1500, "快捷启动器", now ? "已设置为开机自动启动" : "已取消开机自动启动", ToolTipIcon.Info);
            };
            m.Items.Add(auto);
            m.Items.Add("打开配置文件", null, delegate
            {
                try { Process.Start(new ProcessStartInfo(Config.IniPath) { UseShellExecute = true }); } catch { }
            });
            m.Items.Add("打开快捷方式文件夹", null, delegate { OpenFolder(); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("退出", null, delegate { _exiting = true; Close(); });
            _tray.ContextMenuStrip = m;
        }

        private void RegisterHotkey()
        {
            if (IsDisposed || !IsHandleCreated) return;
            uint mods, vk;
            if (!ParseHotkey(_cfg.Hotkey, out mods, out vk)) return;
            Native.UnregisterHotKey(Handle, HotkeyId);
            _hotkeyOk = Native.RegisterHotKey(Handle, HotkeyId, mods, vk);
        }

        internal static bool ParseHotkey(string s, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrEmpty(s)) return false;
            string[] parts = s.Split('+');
            foreach (string raw in parts)
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                string low = p.ToLowerInvariant();
                if (low == "ctrl" || low == "control") { mods |= Native.HOTKEY_MOD_CONTROL; continue; }
                if (low == "alt") { mods |= Native.HOTKEY_MOD_ALT; continue; }
                if (low == "shift") { mods |= Native.HOTKEY_MOD_SHIFT; continue; }
                if (low == "win") { mods |= Native.HOTKEY_MOD_WIN; continue; }
                if (vk != 0) return false;
                if (low == "space") { vk = 0x20; continue; }
                if (p.Length == 1)
                {
                    char c = char.ToUpperInvariant(p[0]);
                    if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) { vk = c; continue; }
                    return false;
                }
                if (low.Length >= 2 && low[0] == 'f')
                {
                    int n;
                    if (int.TryParse(low.Substring(1), out n) && n >= 1 && n <= 24) { vk = (uint)(0x70 + n - 1); continue; }
                }
                return false;
            }
            return vk != 0 && mods != 0;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId) ToggleWindow();
            // 系统设置变化（深浅色 / 高对比度 / 减少动态效果）：仅在状态确实变化时刷新
            if (m.Msg == 0x001A)
            {
                bool prevDark = Tok.P != null && Tok.P.IsDark;
                bool prevGlass = Tok.GlassOk;
                Fx.DetectReducedMotion();
                Glass.Detect();
                bool nextDark = Tok.IsDarkEffective(_cfg.Appearance);
                if ((_cfg.Appearance == Appearance.Auto && nextDark != prevDark) || Tok.GlassOk != prevGlass)
                {
                    ApplyTheme();
                    if (_settingsMenu != null && _settingsMenu.IsOpen)
                        _settingsMenu.OnThemeChanged();
                    if (_popup != null && !_popup.IsDisposed && _popup.Visible)
                        _popup.RebuildAfterTheme();
                }
            }
            base.WndProc(ref m);
        }

        // -------------------------------------------------------- 开机自启 ---
        private static string StartupLnk
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "快捷启动器.lnk"); }
        }

        internal static bool AutostartEnabled()
        {
            try { return File.Exists(StartupLnk); } catch { return false; }
        }

        internal static bool ToggleAutostart()
        {
            try
            {
                if (File.Exists(StartupLnk)) { File.Delete(StartupLnk); return false; }
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return false;
                object sh = Activator.CreateInstance(t);
                object lk = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { StartupLnk });
                Type lt = lk.GetType();
                lt.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, lk, new object[] { Application.ExecutablePath });
                lt.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, lk, new object[] { "--hidden" });
                lt.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, lk, new object[] { Config.ExeDir });
                lt.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, lk, null);
                Marshal.ReleaseComObject(lk);
                Marshal.ReleaseComObject(sh);
                return true;
            }
            catch { return AutostartEnabled(); }
        }

        // -------------------------------------------------------- 显隐 ---
        public void ShowFromTray()
        {
            if (_cfg.HideBackground)
            {
                _hidingToTray = false;
                if (Visible) Hide();
                EnterFloatingVisual(true);
                return;
            }
            _hidingToTray = false;
            if (!ShowInTaskbar) ShowInTaskbar = true;
            if (!Visible)
            {
                Opacity = Fx.ReducedMotion ? TargetWindowOpacity() : 0.0;
                Show();
                WindowState = FormWindowState.Normal;
                FadeInWindow();
            }
            else
            {
                WindowState = FormWindowState.Normal;
                _winFade.To(1f, 120, Ease.Pop);
            }
            Native.SetForegroundWindow(Handle);
            Activate();
            if (_grid != null)
            {
                _grid.TriggerCascade();
                _grid.Focus();
            }
        }

        public void HideToTray()
        {
            if (_glassMenu != null && !_glassMenu.IsDisposed && _glassMenu.Visible) _glassMenu.CloseSafe();
            if (_settingsMenu != null && _settingsMenu.IsOpen) _settingsMenu.CloseImmediate();
            if (_popup != null && !_popup.IsDisposed && _popup.Visible) _popup.Hide();
            if (_cfg.HideBackground)
            {
                if (_floating != null && !_floating.IsDisposed && _floating.Visible)
                    _floating.HideFloating(true);
                return;
            }
            if (!Visible) return;
            if (Fx.ReducedMotion || !_shownOnce)
            {
                _hidingToTray = false;
                Hide();
                return;
            }
            _hidingToTray = true;
            _winFade.To(0f, 110, Ease.Standard);
        }

        public void ToggleWindow()
        {
            bool popupFocused = (_popup != null && !_popup.IsDisposed && _popup.Visible && _popup.ContainsFocus)
                || (_settingsMenu != null && _settingsMenu.IsOpen && _settingsMenu.ContainsWindowFocus());
            if (_cfg.HideBackground)
            {
                bool floatFocused = _floating != null && !_floating.IsDisposed && _floating.Visible
                    && (_floating.ContainsFocus || _floating.IsSearchInputFocused || popupFocused);
                if (floatFocused) HideToTray();
                else ShowFromTray();
                return;
            }
            if (Visible && !_hidingToTray && (ContainsFocus || popupFocused)) HideToTray();
            else ShowFromTray();
        }

        // -------------------------------------------------------- 关闭 ---
        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            bool forceExit = _exiting
                || e.CloseReason == CloseReason.WindowsShutDown
                || e.CloseReason == CloseReason.TaskManagerClosing
                || e.CloseReason == CloseReason.ApplicationExitCall;

            if (!forceExit && !_cfg.CloseToExit)
            {
                e.Cancel = true;
                HideToTray();
                _tray.ShowBalloonTip(1200, "快捷启动器", "已缩到托盘，按热键可随时呼出。", ToolTipIcon.Info);
                return;
            }

            try
            {
                if (_watcher != null) { _watcher.Dispose(); _watcher = null; }
                if (_fxRegistered) { Fx.Unregister(this); _fxRegistered = false; }
                if (_saveTimer != null) { _saveTimer.Stop(); _saveTimer.Dispose(); _saveTimer = null; }
                if (_dwmTimer != null) { _dwmTimer.Stop(); _dwmTimer.Dispose(); _dwmTimer = null; }
                if (_iconSettleTimer != null) { _iconSettleTimer.Stop(); _iconSettleTimer.Dispose(); _iconSettleTimer = null; }
                if (_toastTimer != null) { _toastTimer.Stop(); _toastTimer.Dispose(); _toastTimer = null; }
                SaveConfig();
                if (_hotkeyOk && IsHandleCreated) { Native.UnregisterHotKey(Handle, HotkeyId); _hotkeyOk = false; }
            }
            catch { }
            if (_settingsMenu != null) { try { _settingsMenu.Dispose(); } catch { } _settingsMenu = null; }
            if (_popup != null && !_popup.IsDisposed) { try { _popup.Close(); _popup.Dispose(); } catch { } _popup = null; }
            if (_floating != null && !_floating.IsDisposed) { try { _floating.Close(); _floating.Dispose(); } catch { } _floating = null; }
            if (_glassMenu != null && !_glassMenu.IsDisposed) { try { _glassMenu.Close(); _glassMenu.Dispose(); } catch { } _glassMenu = null; }
            if (_tips != null) { try { _tips.Dispose(); } catch { } _tips = null; }
            if (_tray != null)
            {
                try
                {
                    _tray.Visible = false;
                    if (_tray.ContextMenuStrip != null) _tray.ContextMenuStrip.Dispose();
                    _tray.Dispose();
                }
                catch { }
                _tray = null;
            }
            Fx.Shutdown();
        }
    }
}
