// ============================================================================
//  SettingsPopup.cs —— macOS 风格液态玻璃设置面板（双栏分组卡片，零原生滚动条）
//  * 左侧半透明液态玻璃导航栏（带弹簧滑动高亮胶囊）+ 右侧分组 Squircle 玻璃卡片
//  * 全部分页均精算布局，彻底消除丑陋的 Win32 白底滚动条与滑块裁切
//  * 静态底图 + 玻璃卡片预渲染到离屏缓存，所有子控件按坐标切片合成，零色块补丁
//  * 归属主窗体（Owner = MainForm），调窗口尺寸/锁定/主题时绝不意外闪退关闭
// ============================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace QuickLaunch
{
    internal sealed class SettingsPopup : Form, IFxTick
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        private struct CardSpec
        {
            public Rectangle Rect;
            public string Title;
            public int[] Hairlines;
            public CardSpec(Rectangle r, string title, params int[] lines)
            {
                Rect = r; Title = title; Hairlines = lines;
            }
        }

        private struct StaticText
        {
            public Rectangle Rect;
            public string Text;
            public Font Font;
            public bool Muted;
            public TextFormatFlags Flags;
            public StaticText(Rectangle r, string text, Font font, bool muted, TextFormatFlags flags)
            {
                Rect = r; Text = text; Font = font; Muted = muted; Flags = flags;
            }
        }

        private static readonly string[] NavTitles = { "常规与热键", "外观与背景", "图标与网格", "窗口尺寸", "自动收录", "目录与数据" };
        private static readonly string[] NavGlyphs = { "\uE713", "\uE790", "\uE80A", "\uE737", "\uE896", "\uE838" };
        private static readonly string[] BgSwatches = {
            "#0F172A", "#1E3A5F", "#2D1F4B", "#153B34",
            "#3A2328", "#DCEBFF", "#EAE2F8", "#F5EFE6"
        };

        private readonly Config _cfg;
        private readonly MainForm _main;

        private readonly Anim _fade = new Anim(0f);
        private readonly Spring _slide = new Spring(0f, 380f, 26f);
        private readonly Spring _navPillY = new Spring(0f, 460f, 30f);

        private int _anchorTop;
        private bool _closing;
        private bool _fxRegistered;
        private bool _syncing;

        private int _activeTab = 0;
        private int _hoverTab = -1;
        private int _hoverSwatch = -1;
        private bool _hoverClose;
        private Rectangle _closeRect;

        // 离屏预渲染层（背景氛围 + 侧栏玻璃 + 当前页分组卡片）
        private Bitmap _layerBmp;
        private readonly List<CardSpec> _cards = new List<CardSpec>();
        private readonly List<StaticText> _texts = new List<StaticText>();
        private readonly List<Control> _pageControls = new List<Control>();

        // 控件引用（按当前页创建，切页时干净释放）
        private PCheck _ckExit, _ckExitAfterLaunch, _ckAutoStart, _ckWinLock, _ckLabels, _ckHistory, _ckAutoImport, _ckBgBlur, _ckHideBg;
        private PSegmented _segApp, _segBgMode, _segBlurLevel, _segLayout, _segGap, _segPreset, _segImportMode;
        private PSlider _sliderOpacity, _sliderIcon;
        private PStepper _stepW, _stepH, _stepCols;
        private PInput _hotkey, _dir, _groups;

        // 动态反馈文本（直接自绘在对应位置，避免不透明 Label 补丁）
        private string _hotkeyMsg = "例：Ctrl+Alt+Space，冲突时自动保留原热键";
        private Color _hotkeyMsgColor = Color.Empty;
        private string _importMsg = "";
        private Color _importMsgColor = Color.Empty;
        private string _dirMsg = "";
        private Color _dirMsgColor = Color.Empty;
        private string _dataMsg = "";
        private Color _dataMsgColor = Color.Empty;

        private int SideW { get { return Tok.Px(168); } }
        private int HeaderH { get { return Tok.Px(48); } }

        public SettingsPopup(Config cfg, MainForm main)
        {
            _cfg = cfg;
            _main = main;
            Owner = main;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            base.Text = "快捷启动器 · 设置";
            StartPosition = FormStartPosition.Manual;
            BackColor = Tok.P.CanvasBg;
            Font = Tok.FBody;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            ClientSize = new Size(Tok.Px(650), Tok.Px(520));
            _closeRect = new Rectangle(ClientSize.Width - Tok.Px(42), Tok.Px(11), Tok.Px(28), Tok.Px(28));
            _navPillY.Jump(NavItemRect(0).Y);

            ApplyRoundedRegion();
            BuildActivePage();

            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { CloseAnimated(); e.Handled = true; }
            };
        }

        // ------------------------------------------------------------ 几何 ---
        private Rectangle NavItemRect(int idx)
        {
            int pad = Tok.Px(12);
            int top = Tok.Px(74);
            int ih = Tok.Px(38);
            int gap = Tok.Px(4);
            return new Rectangle(pad, top + idx * (ih + gap), SideW - pad * 2, ih);
        }

        private int HitNav(Point p)
        {
            if (p.X >= SideW) return -1;
            for (int i = 0; i < NavTitles.Length; i++)
                if (NavItemRect(i).Contains(p)) return i;
            return -1;
        }

        private void ApplyRoundedRegion()
        {
            try
            {
                Region old = Region;
                using (GraphicsPath p = Tok.Squircle(new Rectangle(0, 0, Width, Height), Tok.Px(18)))
                    Region = new Region(p);
                if (old != null) { try { old.Dispose(); } catch { } }
            }
            catch { }
        }

        private double TargetPopupOpacity()
        {
            if (Tok.G.Opaque) return 1.0;
            return Math.Max(0.84, Math.Min(0.98, (_cfg.WindowOpacity + 2) / 100.0));
        }

        // -------------------------------------------------------- 离屏底图缓存 ---
        private void DisposeLayer()
        {
            if (_layerBmp != null) { try { _layerBmp.Dispose(); } catch { } _layerBmp = null; }
        }

        private void RebuildLayer()
        {
            DisposeLayer();
            int w = ClientSize.Width, h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                // 1) 主氛围底图
                Bitmap bg = Tok.EnsureBackdrop(w, h);
                if (bg != null) g.DrawImageUnscaled(bg, 0, 0);
                else g.Clear(Tok.P.CanvasBg);

                // 2) 左侧导航栏液态玻璃底膜
                Rectangle sideR = new Rectangle(0, 0, SideW, h);
                if (!Tok.G.Opaque)
                {
                    using (SolidBrush sb = new SolidBrush(Tok.Alpha(
                        Tok.P.IsDark ? Color.Black : Color.White,
                        Tok.P.IsDark ? 0.28f : 0.42f)))
                        g.FillRectangle(sb, sideR);
                }
                else
                {
                    using (SolidBrush sb = new SolidBrush(Tok.P.Sunken))
                        g.FillRectangle(sb, sideR);
                }
                Tok.Hairline(g, SideW, 0, SideW, h);

                // 3) 右侧顶部标题栏底线
                Tok.Hairline(g, SideW + 1, HeaderH, w - 1, HeaderH);

                // 4) 分组 Squircle 液态玻璃卡片（纯图形缓存，文字放在 OnPaint 实时绘制以保证浅色 ClearType 零黑边）
                int cardRad = Tok.Px(14);
                bool customImgLight = !Tok.P.IsDark && Tok.BgMode == 2;
                float topA = Tok.P.IsDark ? 0.14f : (customImgLight ? 0.72f : 0.58f);
                float botA = Tok.P.IsDark ? 0.06f : (customImgLight ? 0.50f : 0.32f);
                for (int i = 0; i < _cards.Count; i++)
                {
                    CardSpec c = _cards[i];
                    Tok.LiquidGlass(g, c.Rect, cardRad, true, topA, botA, Color.White,
                        Tok.G.ShadowLevel, Tok.G.ShadowAlpha * 0.45f, false, PointF.Empty, 0f);

                    if (c.Hairlines != null)
                    {
                        foreach (int ly in c.Hairlines)
                            Tok.Hairline(g, c.Rect.X + Tok.Px(14), ly, c.Rect.Right - Tok.Px(14), ly);
                    }
                }

                // 5) 顶部全局高光与外层结晶边框
                Rectangle outer = new Rectangle(0, 0, w - 1, h - 1);
                using (GraphicsPath op = Tok.Squircle(outer, Tok.Px(18)))
                using (Pen pen = new Pen(Tok.Alpha(Color.White, Tok.P.IsDark ? 0.26f : 0.88f), Math.Max(1f, Tok.Pf(1.2f))))
                    g.DrawPath(pen, op);
            }
            _layerBmp = bmp;
        }

        private bool SliceControlBg(Graphics g, Control c)
        {
            if (_layerBmp == null) return false;
            g.DrawImageUnscaled(_layerBmp, -c.Left, -c.Top);
            return true;
        }

        // -------------------------------------------------------- 构建当前页 ---
        private void ClearPageControls()
        {
            for (int i = 0; i < _pageControls.Count; i++)
            {
                Control c = _pageControls[i];
                Controls.Remove(c);
                try { c.Dispose(); } catch { }
            }
            _pageControls.Clear();
            _cards.Clear();
            _texts.Clear();
            _ckExit = _ckExitAfterLaunch = _ckAutoStart = _ckWinLock = _ckLabels = _ckHistory = _ckAutoImport = _ckBgBlur = _ckHideBg = null;
            _segApp = _segBgMode = _segBlurLevel = _segLayout = _segGap = _segPreset = _segImportMode = null;
            _sliderOpacity = _sliderIcon = null;
            _stepW = _stepH = _stepCols = null;
            _hotkey = _dir = _groups = null;
            _hoverSwatch = -1;
        }

        private void AddCtrl(PFxControl c)
        {
            c.CustomBg = SliceControlBg;
            c.Backdrop = Tok.PopupSolid;
            _pageControls.Add(c);
            Controls.Add(c);
        }

        private void AddLabel(string text, Font font, Color color, Rectangle rect, TextFormatFlags flags)
        {
            bool muted = (color == Tok.P.TextMuted || color == Tok.P.TextSecondary);
            _texts.Add(new StaticText(rect, text, font, muted, flags));
        }

        private PCheck MakeToggle(string text, bool val, int x, int y, int w)
        {
            PCheck c = new PCheck();
            c.Text = text;
            c.SetCheckedSilent(val);
            c.SetBounds(x, y, w, Tok.Px(34));
            AddCtrl(c);
            return c;
        }

        private PButton MakeBtn(string text, BtnKind kind, int x, int y, int w, int h)
        {
            PButton b = new PButton(text, kind);
            b.Compact = true;
            b.ApplyTheme();
            b.SetBounds(x, y, w, h);
            AddCtrl(b);
            return b;
        }

        private PInput MakeInput(string val, int x, int y, int w)
        {
            PInput p = new PInput();
            p.ApplyTheme();
            p.Value = val ?? "";
            p.SetBounds(x, y, w, Tok.Px(38));
            AddCtrl(p);
            return p;
        }

        private void SwitchTab(int tab)
        {
            if (tab < 0 || tab >= NavTitles.Length || tab == _activeTab) return;
            _activeTab = tab;
            _navPillY.To(NavItemRect(tab).Y, true);
            BuildActivePage();
            Invalidate(ClientRectangle);
        }

        private void BuildActivePage()
        {
            _syncing = true;
            SuspendLayout();
            try
            {
                ClearPageControls();
                int x = SideW + Tok.Px(22);
                int w = ClientSize.Width - SideW - Tok.Px(44);
                int inPad = Tok.Px(16);
                int iw = w - inPad * 2;

                if (_activeTab == 0) BuildTabGeneral(x, w, inPad, iw);
                else if (_activeTab == 1) BuildTabAppearance(x, w, inPad, iw);
                else if (_activeTab == 2) BuildTabGrid(x, w, inPad, iw);
                else if (_activeTab == 3) BuildTabWindow(x, w, inPad, iw);
                else if (_activeTab == 4) BuildTabAutoImport(x, w, inPad, iw);
                else BuildTabData(x, w, inPad, iw);

                RebuildLayer();
            }
            finally
            {
                ResumeLayout(true);
                _syncing = false;
            }
            Invalidate(true);
        }

        // ---- Tab 0：常规与热键 ----
        private void BuildTabGeneral(int x, int w, int inPad, int iw)
        {
            int c1Y = HeaderH + Tok.Px(32);
            int rH = Tok.Px(44);
            Rectangle c1 = new Rectangle(x, c1Y, w, rH * 3 + Tok.Px(4));
            _cards.Add(new CardSpec(c1, "启动与退出行为", c1Y + rH, c1Y + rH * 2));

            _ckExitAfterLaunch = MakeToggle("成功启动软件后自动退出程序", _cfg.ExitAfterLaunch, x + inPad, c1Y + Tok.Px(5), iw);
            _ckExitAfterLaunch.CheckedChanged += delegate
            {
                if (_syncing) return;
                _main.SetExitAfterLaunch(_ckExitAfterLaunch.Checked, false);
            };

            _ckExit = MakeToggle("关闭主窗口时直接退出程序", _cfg.CloseToExit, x + inPad, c1Y + rH + Tok.Px(5), iw);
            _ckExit.CheckedChanged += delegate
            {
                if (_syncing) return;
                _cfg.CloseToExit = _ckExit.Checked;
                _main.SaveNow();
            };

            _ckAutoStart = MakeToggle("开机自动启动（启动后静默驻留托盘）", MainForm.AutostartEnabled(), x + inPad, c1Y + rH * 2 + Tok.Px(5), iw);
            _ckAutoStart.CheckedChanged += delegate
            {
                if (_syncing) return;
                bool now = MainForm.ToggleAutostart();
                _syncing = true;
                try { _ckAutoStart.Checked = now; }
                finally { _syncing = false; }
            };

            int c2Y = c1.Bottom + Tok.Px(36);
            Rectangle c2 = new Rectangle(x, c2Y, w, Tok.Px(112));
            _cards.Add(new CardSpec(c2, "全局呼出快捷键"));

            AddLabel("在任何窗口下按此组合键即可呼出或收起面板", Tok.FCaption, Tok.P.TextMuted,
                new Rectangle(x + inPad, c2Y + Tok.Px(12), iw, Tok.Px(20)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int btnW = Tok.Px(74);
            _hotkey = MakeInput(_cfg.Hotkey, x + inPad, c2Y + Tok.Px(38), iw - btnW - Tok.Px(8));
            PButton applyHk = MakeBtn("应用", BtnKind.Primary, x + inPad + iw - btnW, c2Y + Tok.Px(40), btnW, Tok.Px(34));
            applyHk.Click += delegate
            {
                string err;
                if (_main.ApplyHotkey(_hotkey.Value.Trim(), out err))
                {
                    _hotkeyMsg = "热键已生效：" + _cfg.Hotkey;
                    _hotkeyMsgColor = Tok.P.Success;
                }
                else
                {
                    _hotkeyMsg = err;
                    _hotkeyMsgColor = Tok.P.Danger;
                }
                Invalidate(new Rectangle(x, c2Y + Tok.Px(80), w, Tok.Px(26)));
            };
        }

        // ---- Tab 1：外观与背景 ----
        private void BuildTabAppearance(int x, int w, int inPad, int iw)
        {
            int c1Y = HeaderH + Tok.Px(26);
            Rectangle c1 = new Rectangle(x, c1Y, w, Tok.Px(158));
            _cards.Add(new CardSpec(c1, "主题与通透度", c1Y + Tok.Px(46), c1Y + Tok.Px(112)));

            AddLabel("主题外观", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c1Y + Tok.Px(8), Tok.Px(120), Tok.Px(30)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int segW = Tok.Px(240);
            _segApp = new PSegmented("跟随系统", "浅色", "深色");
            _segApp.SetBounds(x + w - inPad - segW, c1Y + Tok.Px(8), segW, Tok.Px(30));
            _segApp.SetIndexSilent((int)_cfg.Appearance);
            _segApp.SelectedIndexChanged += delegate
            {
                if (_syncing) return;
                _cfg.Appearance = (Appearance)_segApp.SelectedIndex;
                _main.ScheduleSave();
                _main.ApplyThemeFromConfigSmooth();
                // 原地无损换肤：绝不销毁重建 _segApp，让弹簧滑块保持 60fps 丝滑连贯！
                RebuildAfterTheme();
            };
            AddCtrl(_segApp);

            AddLabel("窗口不透明度", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c1Y + Tok.Px(54), Tok.Px(140), Tok.Px(22)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            _sliderOpacity = new PSlider();
            _sliderOpacity.Minimum = 75;
            _sliderOpacity.Maximum = 100;
            _sliderOpacity.Value = Math.Max(75, Math.Min(100, _cfg.WindowOpacity));
            _sliderOpacity.SetBounds(x + inPad, c1Y + Tok.Px(78), iw, Tok.Px(28));
            _sliderOpacity.ValueChanged += delegate
            {
                if (_syncing) return;
                _cfg.WindowOpacity = _sliderOpacity.Value;
                _main.ApplyWindowOpacity();
                if (!_closing && Visible) Opacity = TargetPopupOpacity();
                _main.ScheduleSave();
                Invalidate(new Rectangle(x + w - inPad - Tok.Px(80), c1Y + Tok.Px(52), Tok.Px(80), Tok.Px(24)));
            };
            AddCtrl(_sliderOpacity);

            _ckHideBg = MakeToggle("隐藏背景（图标悬浮桌面 · 聚焦按空格呼出顶栏）", _cfg.HideBackground, x + inPad, c1Y + Tok.Px(118), iw);
            _ckHideBg.CheckedChanged += delegate
            {
                if (_syncing) return;
                _main.SetHideBackground(_ckHideBg.Checked, true);
            };

            int c2Y = c1.Bottom + Tok.Px(28);
            Rectangle c2 = new Rectangle(x, c2Y, w, Tok.Px(232));
            _cards.Add(new CardSpec(c2, "自定义背景与高斯模糊",
                c2Y + Tok.Px(50), c2Y + Tok.Px(132), c2Y + Tok.Px(180)));

            AddLabel("背景样式", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c2Y + Tok.Px(10), Tok.Px(100), Tok.Px(30)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int bgSegW = Tok.Px(276);
            _segBgMode = new PSegmented("默认玻璃", "自定义颜色", "自定义图片");
            _segBgMode.SetBounds(x + w - inPad - bgSegW, c2Y + Tok.Px(10), bgSegW, Tok.Px(30));
            _segBgMode.SetIndexSilent(_cfg.BgMode);
            _segBgMode.SelectedIndexChanged += delegate
            {
                if (_syncing) return;
                _cfg.BgMode = _segBgMode.SelectedIndex;
                ApplyBgChanged(true);
            };
            AddCtrl(_segBgMode);

            if (_cfg.BgMode == 0)
            {
                AddLabel("当前使用 Apple 多点环境光液态玻璃渐变，自动随浅色 / 深色模式适配。", Tok.FCaption, Tok.P.TextMuted,
                    new Rectangle(x + inPad, c2Y + Tok.Px(60), iw, Tok.Px(22)),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                int qbW = Tok.Px(112);
                PButton quickColor = MakeBtn("选择纯色背景…", BtnKind.Secondary, x + inPad, c2Y + Tok.Px(90), qbW, Tok.Px(30));
                quickColor.Click += delegate { PickBgColorDialog(); };

                PButton quickImg = MakeBtn("选择背景图片…", BtnKind.Secondary, x + inPad + qbW + Tok.Px(10), c2Y + Tok.Px(90), qbW, Tok.Px(30));
                quickImg.Click += delegate { PickBgImageDialog(); };
            }
            else if (_cfg.BgMode == 1)
            {
                AddLabel("精选色板（点击即刻应用，或打开调色盘自由选色）", Tok.FCaption, Tok.P.TextMuted,
                    new Rectangle(x + inPad, c2Y + Tok.Px(58), iw - Tok.Px(84), Tok.Px(20)),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                int palW = Tok.Px(88);
                PButton pickColor = MakeBtn("调色盘…", BtnKind.Secondary, x + w - inPad - palW, c2Y + Tok.Px(84), palW, Tok.Px(32));
                pickColor.Click += delegate { PickBgColorDialog(); };
            }
            else
            {
                int clrW = Tok.Px(56);
                int picW = Tok.Px(92);
                PButton clearImg = MakeBtn("清除", BtnKind.Secondary, x + w - inPad - clrW, c2Y + Tok.Px(76), clrW, Tok.Px(32));
                clearImg.Click += delegate
                {
                    _cfg.BgImagePath = "";
                    ApplyBgChanged(true);
                };

                PButton pickImg = MakeBtn("选择图片…", BtnKind.Primary, x + w - inPad - clrW - Tok.Px(8) - picW, c2Y + Tok.Px(76), picW, Tok.Px(32));
                pickImg.Click += delegate { PickBgImageDialog(); };
            }

            _ckBgBlur = MakeToggle("背景高斯模糊（一键液态磨砂虚化）", _cfg.BgBlur, x + inPad, c2Y + Tok.Px(140), iw);
            _ckBgBlur.CheckedChanged += delegate
            {
                if (_syncing) return;
                _cfg.BgBlur = _ckBgBlur.Checked;
                ApplyBgChanged(false);
            };

            AddLabel("模糊强度", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c2Y + Tok.Px(190), Tok.Px(100), Tok.Px(30)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int blW = Tok.Px(220);
            _segBlurLevel = new PSegmented("柔和", "标准", "浓雾");
            _segBlurLevel.SetBounds(x + w - inPad - blW, c2Y + Tok.Px(190), blW, Tok.Px(30));
            _segBlurLevel.SetIndexSilent(_cfg.BgBlurLevel);
            _segBlurLevel.SelectedIndexChanged += delegate
            {
                if (_syncing) return;
                _cfg.BgBlurLevel = _segBlurLevel.SelectedIndex;
                if (!_cfg.BgBlur)
                {
                    _cfg.BgBlur = true;
                    if (_ckBgBlur != null) _ckBgBlur.SetCheckedSilent(true);
                }
                ApplyBgChanged(false);
            };
            AddCtrl(_segBlurLevel);
        }

        // ---- Tab 2：图标与网格 ----
        private void BuildTabGrid(int x, int w, int inPad, int iw)
        {
            int c1Y = HeaderH + Tok.Px(32);
            Rectangle c1 = new Rectangle(x, c1Y, w, Tok.Px(224));
            _cards.Add(new CardSpec(c1, "图标网格排版",
                c1Y + Tok.Px(70), c1Y + Tok.Px(120), c1Y + Tok.Px(170)));

            AddLabel("图标大小", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c1Y + Tok.Px(12), Tok.Px(120), Tok.Px(22)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            _sliderIcon = new PSlider();
            _sliderIcon.Minimum = Config.IconSizeMin;
            _sliderIcon.Maximum = Config.IconSizeMax;
            _sliderIcon.Value = Math.Max(Config.IconSizeMin, Math.Min(Config.IconSizeMax, _cfg.IconSize));
            _sliderIcon.SetBounds(x + inPad, c1Y + Tok.Px(36), iw, Tok.Px(30));
            _sliderIcon.ValueChanged += delegate
            {
                if (_syncing) return;
                _cfg.IconSize = _sliderIcon.Value;
                _main.ApplyIconSizeFromConfig();
                _main.ScheduleSave();
                Invalidate(new Rectangle(x + w - inPad - Tok.Px(80), c1Y + Tok.Px(10), Tok.Px(80), Tok.Px(24)));
            };
            AddCtrl(_sliderIcon);

            AddLabel("排列方式", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c1Y + Tok.Px(80), Tok.Px(100), Tok.Px(30)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int colW = Tok.Px(82);
            int layW = Tok.Px(176);
            _segLayout = new PSegmented("自动排列", "固定列数");
            _segLayout.SetBounds(x + w - inPad - colW - Tok.Px(8) - layW, c1Y + Tok.Px(80), layW, Tok.Px(30));
            _segLayout.SetIndexSilent(_cfg.LayoutAuto ? 0 : 1);
            _segLayout.SelectedIndexChanged += delegate
            {
                if (_syncing) return;
                _cfg.LayoutAuto = (_segLayout.SelectedIndex == 0);
                _main.ApplyLayoutFromConfig();
            };
            AddCtrl(_segLayout);

            _stepCols = new PStepper();
            _stepCols.Minimum = 1;
            _stepCols.Maximum = 20;
            _stepCols.Step = 1;
            _stepCols.Value = Math.Max(1, Math.Min(20, _cfg.Columns));
            _stepCols.SetBounds(x + w - inPad - colW, c1Y + Tok.Px(81), colW, Tok.Px(28));
            _stepCols.ValueChanged += delegate
            {
                if (_syncing) return;
                _cfg.Columns = _stepCols.Value;
                _main.ApplyLayoutFromConfig();
            };
            AddCtrl(_stepCols);

            AddLabel("网格间距", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c1Y + Tok.Px(130), Tok.Px(100), Tok.Px(30)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int gapW = Tok.Px(220);
            _segGap = new PSegmented("紧凑", "标准", "宽松");
            _segGap.SetBounds(x + w - inPad - gapW, c1Y + Tok.Px(130), gapW, Tok.Px(30));
            _segGap.SetIndexSilent(_cfg.Gap <= 10 ? 0 : (_cfg.Gap <= 18 ? 1 : 2));
            _segGap.SelectedIndexChanged += delegate
            {
                if (_syncing) return;
                _cfg.Gap = _segGap.SelectedIndex == 0 ? 8 : (_segGap.SelectedIndex == 1 ? 14 : 22);
                _main.ApplyLayoutFromConfig();
            };
            AddCtrl(_segGap);

            _ckLabels = MakeToggle("在图标下方显示名称", _cfg.ShowLabels, x + inPad, c1Y + Tok.Px(180), iw);
            _ckLabels.CheckedChanged += delegate
            {
                if (_syncing) return;
                _cfg.ShowLabels = _ckLabels.Checked;
                _main.ApplyLayoutFromConfig();
            };

            AddLabel("提示：图标采用 Apple 连续圆角（Squircle）并自动提取图标主色生成环境光晕。", Tok.FCaption, Tok.P.TextMuted,
                new Rectangle(x + Tok.Px(4), c1.Bottom + Tok.Px(16), w - Tok.Px(8), Tok.Px(22)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        // ---- Tab 2：窗口尺寸 ----
        private void BuildTabWindow(int x, int w, int inPad, int iw)
        {
            int c1Y = HeaderH + Tok.Px(32);
            Rectangle c1 = new Rectangle(x, c1Y, w, Tok.Px(82));
            _cards.Add(new CardSpec(c1, "一键尺寸预设"));

            AddLabel("选择常用比例并立即预览主窗口效果", Tok.FCaption, Tok.P.TextMuted,
                new Rectangle(x + inPad, c1Y + Tok.Px(12), iw, Tok.Px(18)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            _segPreset = new PSegmented("小巧 800×560", "标准 980×720", "宽屏 1180×760");
            _segPreset.SetBounds(x + inPad, c1Y + Tok.Px(38), iw, Tok.Px(32));
            SyncPresetSelection();
            _segPreset.SelectedIndexChanged += delegate
            {
                if (_syncing) return;
                int pw = _segPreset.SelectedIndex == 0 ? 800 : (_segPreset.SelectedIndex == 1 ? 980 : 1180);
                int ph = _segPreset.SelectedIndex == 0 ? 560 : (_segPreset.SelectedIndex == 1 ? 720 : 760);
                _syncing = true;
                try { _stepW.Value = pw; _stepH.Value = ph; }
                finally { _syncing = false; }
                ApplyWinSize();
            };
            AddCtrl(_segPreset);

            int c2Y = c1.Bottom + Tok.Px(36);
            int rH = Tok.Px(48);
            Rectangle c2 = new Rectangle(x, c2Y, w, rH * 3 + Tok.Px(4));
            _cards.Add(new CardSpec(c2, "精细微调与锁定", c2Y + rH, c2Y + rH * 2));

            int stW = Tok.Px(116);
            AddLabel("窗口宽度（支持滚轮微调）", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c2Y + Tok.Px(9), iw - stW - Tok.Px(12), Tok.Px(30)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            _stepW = new PStepper();
            _stepW.Minimum = 680;
            _stepW.Maximum = 2400;
            _stepW.Step = 20;
            _stepW.Value = Math.Max(680, Math.Min(2400, (int)Math.Round(_main.CurrentClientSize.Width / Tok.Dpi)));
            _stepW.SetBounds(x + w - inPad - stW, c2Y + Tok.Px(10), stW, Tok.Px(28));
            _stepW.ValueChanged += delegate { if (!_syncing) ApplyWinSize(); };
            AddCtrl(_stepW);

            AddLabel("窗口高度（支持滚轮微调）", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c2Y + rH + Tok.Px(9), iw - stW - Tok.Px(12), Tok.Px(30)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            _stepH = new PStepper();
            _stepH.Minimum = 480;
            _stepH.Maximum = 1600;
            _stepH.Step = 20;
            _stepH.Value = Math.Max(480, Math.Min(1600, (int)Math.Round(_main.CurrentClientSize.Height / Tok.Dpi)));
            _stepH.SetBounds(x + w - inPad - stW, c2Y + rH + Tok.Px(10), stW, Tok.Px(28));
            _stepH.ValueChanged += delegate { if (!_syncing) ApplyWinSize(); };
            AddCtrl(_stepH);

            _ckWinLock = MakeToggle("固定窗口大小（不可拖动边框改变）", _cfg.WinLock, x + inPad, c2Y + rH * 2 + Tok.Px(7), iw);
            _ckWinLock.CheckedChanged += delegate
            {
                if (_syncing) return;
                _main.SetWindowLocked(_ckWinLock.Checked);
                SyncWinSize();
            };

            AddLabel("关闭程序时会自动保存上次使用的窗口尺寸与屏幕位置。", Tok.FCaption, Tok.P.TextMuted,
                new Rectangle(x + Tok.Px(4), c2.Bottom + Tok.Px(14), w - Tok.Px(8), Tok.Px(22)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        // ---- Tab 3：自动收录 ----
        private void BuildTabAutoImport(int x, int w, int inPad, int iw)
        {
            int c1Y = HeaderH + Tok.Px(30);
            Rectangle c1 = new Rectangle(x, c1Y, w, Tok.Px(140));
            _cards.Add(new CardSpec(c1, "自动识别新装软件", c1Y + Tok.Px(48)));

            _ckAutoImport = MakeToggle("实时监听桌面与开始菜单，新装软件自动收录", _cfg.AutoImportNewApps, x + inPad, c1Y + Tok.Px(7), iw);
            _ckAutoImport.CheckedChanged += delegate
            {
                if (_syncing) return;
                _cfg.AutoImportNewApps = _ckAutoImport.Checked;
                _main.SaveNow();
                _main.RestartWatcher();
            };

            AddLabel("桌面快捷方式处理", Tok.FBody, Tok.P.TextPrimary,
                new Rectangle(x + inPad, c1Y + Tok.Px(58), Tok.Px(140), Tok.Px(30)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int segW = Tok.Px(220);
            _segImportMode = new PSegmented("复制保留", "移走整理桌面");
            _segImportMode.SetBounds(x + w - inPad - segW, c1Y + Tok.Px(58), segW, Tok.Px(30));
            _segImportMode.SetIndexSilent(_cfg.AutoImportMoveDesktop ? 1 : 0);
            _segImportMode.SelectedIndexChanged += delegate
            {
                if (_syncing) return;
                _cfg.AutoImportMoveDesktop = (_segImportMode.SelectedIndex == 1);
                _main.SaveNow();
                _main.RestartWatcher();
            };
            AddCtrl(_segImportMode);

            AddLabel("开始菜单快捷方式始终仅复制，不会删除系统开始菜单项。", Tok.FCaption, Tok.P.TextMuted,
                new Rectangle(x + inPad, c1Y + Tok.Px(100), iw, Tok.Px(26)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int c2Y = c1.Bottom + Tok.Px(32);
            Rectangle c2 = new Rectangle(x, c2Y, w, Tok.Px(176));
            _cards.Add(new CardSpec(c2, "一键整合本机已有软件", c2Y + Tok.Px(120)));

            AddLabel("自动过滤卸载项与帮助文档，按真实目标去重，隐藏项不会重复收录。", Tok.FCaption, Tok.P.TextMuted,
                new Rectangle(x + inPad, c2Y + Tok.Px(14), iw, Tok.Px(22)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            int gap = Tok.Px(10);
            int bw = (iw - gap) / 2;
            PButton scanNow = MakeBtn("立即扫描整合本机软件", BtnKind.Primary, x + inPad, c2Y + Tok.Px(48), bw, Tok.Px(36));
            scanNow.Click += delegate
            {
                int added = AutoWatch.ScanSystemShortcuts(_cfg, true);
                if (added > 0) _main.ReloadItems();
                _importMsg = added > 0
                    ? "已整合 " + added + " 个新软件到 " + _cfg.ResolvedDir
                    : "本机桌面与开始菜单暂无新的未收录软件";
                _importMsgColor = added > 0 ? Tok.P.Success : Tok.P.TextMuted;
                Invalidate(new Rectangle(x, c2Y + Tok.Px(88), w, Tok.Px(30)));
            };

            PButton migLegacy = MakeBtn("从 C:\\快捷方式 迁移", BtnKind.Secondary, x + inPad + bw + gap, c2Y + Tok.Px(48), iw - bw - gap, Tok.Px(36));
            migLegacy.Click += delegate
            {
                if (!Directory.Exists(@"C:\快捷方式"))
                {
                    _importMsg = "未检测到旧目录 C:\\快捷方式";
                    _importMsgColor = Tok.P.TextMuted;
                }
                else
                {
                    int added = AutoWatch.ImportFromLegacyDir(_cfg, @"C:\快捷方式");
                    if (added > 0) _main.ReloadItems();
                    _importMsg = added > 0 ? "已从 C:\\快捷方式 迁移 " + added + " 项（原文件保留）" : "C:\\快捷方式 中的项目已全部收录";
                    _importMsgColor = added > 0 ? Tok.P.Success : Tok.P.TextMuted;
                }
                Invalidate(new Rectangle(x, c2Y + Tok.Px(88), w, Tok.Px(30)));
            };

            int resetW = Tok.Px(112);
            PButton resetIg = MakeBtn("重置忽略列表", BtnKind.Secondary, x + w - inPad - resetW, c2Y + Tok.Px(131), resetW, Tok.Px(32));
            resetIg.Click += delegate
            {
                Lib.ClearIgnored();
                _importMsg = "已清空自动收录忽略列表";
                _importMsgColor = Tok.P.Success;
                Invalidate(new Rectangle(x, c2Y + Tok.Px(88), w, Tok.Px(84)));
            };
        }

        // ---- Tab 4：目录与数据 ----
        private void BuildTabData(int x, int w, int inPad, int iw)
        {
            int c1Y = HeaderH + Tok.Px(30);
            Rectangle c1 = new Rectangle(x, c1Y, w, Tok.Px(96));
            _cards.Add(new CardSpec(c1, "扫描目录（已集成到程序目录）"));

            int b1W = Tok.Px(68), b2W = Tok.Px(64);
            _dir = MakeInput(_cfg.Dir, x + inPad, c1Y + Tok.Px(14), iw - b1W - b2W - Tok.Px(12));
            PButton browse = MakeBtn("浏览…", BtnKind.Secondary, x + inPad + iw - b1W - b2W - Tok.Px(6), c1Y + Tok.Px(16), b1W, Tok.Px(34));
            browse.Click += delegate { BrowseDir(); };
            PButton applyDir = MakeBtn("应用", BtnKind.Primary, x + inPad + iw - b2W, c1Y + Tok.Px(16), b2W, Tok.Px(34));
            applyDir.Click += delegate
            {
                string raw = _dir.Value.Trim();
                if (raw.Length == 0) raw = @".\快捷方式";
                string prev = _cfg.Dir;
                _cfg.Dir = raw;
                string resolved = _cfg.ResolvedDir;
                if (!Path.IsPathRooted(raw))
                {
                    try { if (!Directory.Exists(resolved)) Directory.CreateDirectory(resolved); } catch { }
                }
                if (Directory.Exists(resolved))
                {
                    _main.SaveNow();
                    _main.ReloadItems();
                    _main.RestartWatcher();
                    _dirMsg = "已切换为：" + resolved;
                    _dirMsgColor = Tok.P.Success;
                }
                else
                {
                    _cfg.Dir = prev;
                    _dirMsg = "目录不存在：" + resolved;
                    _dirMsgColor = Tok.P.Danger;
                }
                Invalidate(new Rectangle(x, c1Y + Tok.Px(58), w, Tok.Px(28)));
            };

            int c2Y = c1.Bottom + Tok.Px(32);
            Rectangle c2 = new Rectangle(x, c2Y, w, Tok.Px(116));
            _cards.Add(new CardSpec(c2, "自定义分组与历史", c2Y + Tok.Px(64)));

            int agW = Tok.Px(68);
            _groups = MakeInput(string.Join(",", Lib.Groups.ToArray()), x + inPad, c2Y + Tok.Px(14), iw - agW - Tok.Px(8));
            PButton applyGrp = MakeBtn("保存", BtnKind.Secondary, x + inPad + iw - agW, c2Y + Tok.Px(16), agW, Tok.Px(34));
            applyGrp.Click += delegate
            {
                List<string> g = new List<string>();
                foreach (string s in _groups.Value.Split(',', '，'))
                {
                    string t = s.Trim();
                    if (t.Length > 0 && !g.Contains(t)) g.Add(t);
                }
                if (g.Count == 0) g.Add("默认");
                Lib.SetGroups(g);
                _main.ReloadItems();
                _dataMsg = "分组已更新（共 " + g.Count + " 组）";
                _dataMsgColor = Tok.P.Success;
                Invalidate(new Rectangle(x, c2.Bottom, w, ClientSize.Height - c2.Bottom));
            };

            _ckHistory = MakeToggle("记录使用历史，用于搜索智能加权排序", Lib.UseHistory, x + inPad, c2Y + Tok.Px(73), iw);
            _ckHistory.CheckedChanged += delegate
            {
                if (_syncing) return;
                Lib.SetUseHistory(_ckHistory.Checked);
                _main.ReloadItems();
                Invalidate(new Rectangle(x, c2.Bottom, w, ClientSize.Height - c2.Bottom));
            };

            int c3Y = c2.Bottom + Tok.Px(32);
            Rectangle c3 = new Rectangle(x, c3Y, w, Tok.Px(96));
            _cards.Add(new CardSpec(c3, "备份与清理"));

            int gap = Tok.Px(8);
            int bw3 = (iw - gap * 2) / 3;
            PButton clearH = MakeBtn("清空使用历史", BtnKind.Secondary, x + inPad, c3Y + Tok.Px(46), bw3, Tok.Px(34));
            clearH.Click += delegate
            {
                Lib.ClearHistory();
                _main.ReloadItems();
                _dataMsg = "使用历史已清空";
                _dataMsgColor = Tok.P.Success;
                Invalidate(new Rectangle(x, c3Y, w, c3.Height));
            };

            PButton exp = MakeBtn("导出项目库…", BtnKind.Secondary, x + inPad + bw3 + gap, c3Y + Tok.Px(46), bw3, Tok.Px(34));
            exp.Click += delegate { ExportLib(); };

            PButton imp = MakeBtn("导入项目库…", BtnKind.Secondary, x + inPad + (bw3 + gap) * 2, c3Y + Tok.Px(46), iw - (bw3 + gap) * 2, Tok.Px(34));
            imp.Click += delegate { ImportLib(); };
        }

        // ------------------------------------------------------------ 绘制 ---
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (_layerBmp == null) RebuildLayer();
            if (_layerBmp != null) g.DrawImageUnscaled(_layerBmp, 0, 0);

            // 0) 侧栏标题、页标题、卡片分组标题与静态文字（在屏幕双缓冲 DC 上直接 ClearType 绘制，浅/深色均锐利无黑边）
            TextRenderer.DrawText(g, "设置", Tok.FHeadingM,
                new Rectangle(Tok.Px(20), Tok.Px(18), SideW - Tok.Px(30), Tok.Px(26)),
                Tok.P.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "改动即时生效", Tok.FMicro,
                new Rectangle(Tok.Px(20), Tok.Px(44), SideW - Tok.Px(30), Tok.Px(18)),
                Tok.P.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "QuickLaunch · 本地存储", Tok.FMicro,
                new Rectangle(Tok.Px(18), ClientSize.Height - Tok.Px(30), SideW - Tok.Px(26), Tok.Px(18)),
                Tok.P.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, NavTitles[_activeTab], Tok.FHeadingM,
                new Rectangle(SideW + Tok.Px(22), Tok.Px(12), Tok.Px(260), Tok.Px(28)),
                Tok.P.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            for (int i = 0; i < _cards.Count; i++)
            {
                CardSpec c = _cards[i];
                if (!string.IsNullOrEmpty(c.Title))
                    TextRenderer.DrawText(g, c.Title, Tok.FCaption,
                        new Rectangle(c.Rect.X + Tok.Px(14), c.Rect.Y - Tok.Px(22), c.Rect.Width - Tok.Px(14), Tok.Px(18)),
                        Tok.P.AccentText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            for (int i = 0; i < _texts.Count; i++)
            {
                StaticText st = _texts[i];
                Color c = st.Muted ? Tok.P.TextMuted : Tok.P.TextPrimary;
                TextRenderer.DrawText(g, st.Text, st.Font, st.Rect, c, st.Flags);
            }

            // 1) 左侧导航弹簧高亮胶囊 + 导航项
            Rectangle sample = NavItemRect(0);
            Rectangle pill = new Rectangle(sample.X, (int)Math.Round(_navPillY.Value), sample.Width, sample.Height);
            int pr = Tok.Px(10);
            using (GraphicsPath gp = Tok.Squircle(pill, pr))
            using (LinearGradientBrush br = new LinearGradientBrush(
                new Point(pill.X, pill.Y), new Point(pill.X, pill.Bottom),
                Tok.Alpha(Tok.H("#2D9AFF"), Tok.P.IsDark ? 0.86f : 0.90f),
                Tok.Alpha(Tok.H("#006CEE"), Tok.P.IsDark ? 0.90f : 0.94f)))
            {
                g.FillPath(br, gp);
                using (Pen pen = new Pen(Tok.Alpha(Color.White, 0.42f), 1f))
                    g.DrawPath(pen, gp);
            }

            for (int i = 0; i < NavTitles.Length; i++)
            {
                Rectangle nr = NavItemRect(i);
                bool active = (i == _activeTab);
                if (!active && i == _hoverTab)
                {
                    Tok.FillSquircle(g, nr, pr, Tok.Alpha(Tok.P.IsDark ? Color.White : Tok.H("#101828"), Tok.P.IsDark ? 0.08f : 0.06f));
                }
                Color fg = active ? Color.White : (i == _hoverTab ? Tok.P.TextPrimary : Tok.P.TextSecondary);
                TextRenderer.DrawText(g, NavGlyphs[i], Tok.FIcon,
                    new Rectangle(nr.X + Tok.Px(10), nr.Y, Tok.Px(20), nr.Height), fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, NavTitles[i], active ? Tok.FBodyStrong : Tok.FBody,
                    new Rectangle(nr.X + Tok.Px(36), nr.Y, nr.Width - Tok.Px(40), nr.Height), fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            // 2) 右上角 macOS 圆形关闭按钮
            Color closeBg = _hoverClose
                ? Tok.Alpha(Tok.P.Danger, 0.85f)
                : Tok.Alpha(Tok.P.IsDark ? Color.White : Tok.H("#101828"), Tok.P.IsDark ? 0.10f : 0.08f);
            Tok.FillRound(g, _closeRect, _closeRect.Width / 2, closeBg);
            TextRenderer.DrawText(g, "\uE711", Tok.FIcon, _closeRect,
                _hoverClose ? Color.White : Tok.P.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // 3) 当前页的动态文本（实时滑块数值、提示状态）
            int x = SideW + Tok.Px(22);
            int w = ClientSize.Width - SideW - Tok.Px(44);
            int inPad = Tok.Px(16);
            int iw = w - inPad * 2;

            if (_activeTab == 0 && _cards.Count >= 2)
            {
                Rectangle c2 = _cards[1].Rect;
                Color mc = _hotkeyMsgColor.IsEmpty ? Tok.P.TextMuted : _hotkeyMsgColor;
                TextRenderer.DrawText(g, _hotkeyMsg, Tok.FCaption,
                    new Rectangle(x + inPad, c2.Y + Tok.Px(82), iw, Tok.Px(22)), mc,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            else if (_activeTab == 1 && _cards.Count >= 2)
            {
                Rectangle c1 = _cards[0].Rect;
                Rectangle c2 = _cards[1].Rect;
                TextRenderer.DrawText(g, _cfg.WindowOpacity + "%", Tok.FBodyStrong,
                    new Rectangle(x + w - inPad - Tok.Px(76), c1.Y + Tok.Px(54), Tok.Px(76), Tok.Px(22)),
                    Tok.P.AccentText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                if (_cfg.BgMode == 1)
                {
                    Color curC = Tok.ParseHexColor(_cfg.BgColor, Tok.BgColorValue);
                    string curHex = Tok.FormatHexColor(curC);
                    TextRenderer.DrawText(g, curHex, Tok.FCaption,
                        new Rectangle(x + w - inPad - Tok.Px(78), c2.Y + Tok.Px(58), Tok.Px(78), Tok.Px(20)),
                        Tok.P.AccentText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                    for (int i = 0; i < BgSwatches.Length; i++)
                    {
                        Rectangle sr = SwatchRect(i);
                        Color sc = Tok.ParseHexColor(BgSwatches[i], Color.Gray);
                        bool sel = string.Equals(BgSwatches[i], curHex, StringComparison.OrdinalIgnoreCase);
                        bool hov = (i == _hoverSwatch);
                        if (hov || sel)
                        {
                            Rectangle ring = Rectangle.Inflate(sr, Tok.Px(2), Tok.Px(2));
                            using (Pen rp = new Pen(sel ? Tok.P.AccentRing : Tok.Alpha(Tok.P.IsDark ? Color.White : Tok.H("#101828"), 0.45f), Math.Max(1.5f, Tok.Pf(2f))))
                                g.DrawEllipse(rp, ring);
                        }
                        using (SolidBrush sb = new SolidBrush(sc))
                            g.FillEllipse(sb, sr);
                        using (Pen bp = new Pen(Tok.Alpha(Tok.P.IsDark ? Color.White : Color.Black, Tok.P.IsDark ? 0.30f : 0.16f), 1f))
                            g.DrawEllipse(bp, sr);
                    }
                }
                else if (_cfg.BgMode == 2)
                {
                    Rectangle thumbR = new Rectangle(x + inPad, c2.Y + Tok.Px(64), Tok.Px(66), Tok.Px(54));
                    using (GraphicsPath tp = Tok.Squircle(thumbR, Tok.Px(10)))
                    {
                        Bitmap img = Tok.CurrentBgImage;
                        if (img != null)
                        {
                            GraphicsState st = g.Save();
                            try
                            {
                                g.SetClip(tp);
                                Tok.DrawImageCover(g, img, thumbR);
                            }
                            finally { g.Restore(st); }
                        }
                        else
                        {
                            using (SolidBrush sb = new SolidBrush(Tok.Alpha(Tok.P.IsDark ? Color.White : Tok.H("#101828"), 0.08f)))
                                g.FillPath(sb, tp);
                            TextRenderer.DrawText(g, "\uEB9F", Tok.FIcon, thumbR, Tok.P.TextMuted,
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        }
                        using (Pen bp = new Pen(Tok.Alpha(Color.White, Tok.P.IsDark ? 0.28f : 0.85f), 1f))
                            g.DrawPath(bp, tp);
                    }

                    int tx = thumbR.Right + Tok.Px(12);
                    int tw = x + w - inPad - Tok.Px(56 + 8 + 92 + 10) - tx;
                    bool hasImg = !string.IsNullOrEmpty(_cfg.BgImagePath);
                    string name = hasImg ? Path.GetFileName(_cfg.BgImagePath) : "尚未选择背景图片";
                    string hint = hasImg
                        ? (Tok.CurrentBgImage != null ? "居中裁切铺满 · 已生效" : "文件不存在或无法读取，请重新选择")
                        : "支持 PNG / JPG / BMP 格式";
                    Color hintC = hasImg && Tok.CurrentBgImage == null ? Tok.P.Danger : Tok.P.TextMuted;

                    TextRenderer.DrawText(g, name, Tok.FBodyStrong,
                        new Rectangle(tx, c2.Y + Tok.Px(69), Math.Max(40, tw), Tok.Px(22)), Tok.P.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(g, hint, Tok.FCaption,
                        new Rectangle(tx, c2.Y + Tok.Px(93), Math.Max(40, tw), Tok.Px(20)), hintC,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
            }
            else if (_activeTab == 2 && _cards.Count >= 1)
            {
                Rectangle c1 = _cards[0].Rect;
                TextRenderer.DrawText(g, _cfg.IconSize + " px", Tok.FBodyStrong,
                    new Rectangle(x + w - inPad - Tok.Px(76), c1.Y + Tok.Px(12), Tok.Px(76), Tok.Px(22)),
                    Tok.P.AccentText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            else if (_activeTab == 4 && _cards.Count >= 2)
            {
                Rectangle c2 = _cards[1].Rect;
                string im = string.IsNullOrEmpty(_importMsg) ? "目标目录：" + _cfg.ResolvedDir : _importMsg;
                Color ic = _importMsgColor.IsEmpty ? Tok.P.TextMuted : _importMsgColor;
                TextRenderer.DrawText(g, im, Tok.FCaption,
                    new Rectangle(x + inPad, c2.Y + Tok.Px(92), iw, Tok.Px(22)), ic,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                TextRenderer.DrawText(g, "自动收录忽略列表：当前已忽略 " + Lib.IgnoredCount + " 项", Tok.FCaption,
                    new Rectangle(x + inPad, c2.Y + Tok.Px(134), iw - Tok.Px(120), Tok.Px(26)), Tok.P.TextSecondary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            else if (_activeTab == 5 && _cards.Count >= 3)
            {
                Rectangle c1 = _cards[0].Rect;
                Rectangle c3 = _cards[2].Rect;
                string dm = string.IsNullOrEmpty(_dirMsg) ? "实际路径：" + _cfg.ResolvedDir + "（变动自动刷新）" : _dirMsg;
                Color dc = _dirMsgColor.IsEmpty ? Tok.P.TextMuted : _dirMsgColor;
                TextRenderer.DrawText(g, dm, Tok.FCaption,
                    new Rectangle(x + inPad, c1.Y + Tok.Px(60), iw, Tok.Px(22)), dc,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                string info = !string.IsNullOrEmpty(_dataMsg) ? _dataMsg
                    : (Lib.UseHistory
                        ? "已记录 " + Lib.RecentCount + " 条本地使用历史 · 保存在 快捷启动器.库.txt"
                        : "使用历史已关闭 · 数据仅保存在本地 快捷启动器.库.txt");
                Color ic = !string.IsNullOrEmpty(_dataMsg) && !_dataMsgColor.IsEmpty ? _dataMsgColor : Tok.P.TextMuted;
                TextRenderer.DrawText(g, info, Tok.FCaption,
                    new Rectangle(x + inPad, c3.Y + Tok.Px(14), iw, Tok.Px(22)), ic,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }

        private Rectangle SwatchRect(int idx)
        {
            if (_cards.Count < 2) return Rectangle.Empty;
            Rectangle c2 = _cards[1].Rect;
            int d = Tok.Px(26);
            int gap = Tok.Px(8);
            int sx = c2.X + Tok.Px(16) + idx * (d + gap);
            int sy = c2.Y + Tok.Px(87);
            return new Rectangle(sx, sy, d, d);
        }

        private int HitSwatch(Point p)
        {
            if (_activeTab != 1 || _cfg.BgMode != 1 || _cards.Count < 2) return -1;
            for (int i = 0; i < BgSwatches.Length; i++)
            {
                if (Rectangle.Inflate(SwatchRect(i), Tok.Px(3), Tok.Px(3)).Contains(p)) return i;
            }
            return -1;
        }

        private void ApplyBgChanged(bool rebuildControls)
        {
            _main.SaveNow();
            _main.ApplyBackdropFromConfig();
            if (rebuildControls)
            {
                BuildActivePage();
            }
            else
            {
                RebuildLayer();
                Invalidate(true);
            }
        }

        private void PickBgColorDialog()
        {
            using (ColorDialog d = new ColorDialog())
            {
                d.FullOpen = true;
                d.AnyColor = true;
                d.Color = Tok.ParseHexColor(_cfg.BgColor, Tok.BgColorValue);
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    _cfg.BgMode = 1;
                    _cfg.BgColor = Tok.FormatHexColor(d.Color);
                    ApplyBgChanged(true);
                }
            }
        }

        private void PickBgImageDialog()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "选择背景图片";
                d.Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|所有文件 (*.*)|*.*";
                if (!string.IsNullOrEmpty(_cfg.BgImagePath))
                {
                    try
                    {
                        string dir = Path.GetDirectoryName(_cfg.BgImagePath);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) d.InitialDirectory = dir;
                    }
                    catch { }
                }
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    _cfg.BgMode = 2;
                    _cfg.BgImagePath = d.FileName;
                    ApplyBgChanged(true);
                }
            }
        }

        // ------------------------------------------------------------ 交互 ---
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hc = _closeRect.Contains(e.Location);
            int ht = HitNav(e.Location);
            int hs = HitSwatch(e.Location);
            if (hc != _hoverClose || ht != _hoverTab || hs != _hoverSwatch)
            {
                _hoverClose = hc;
                _hoverTab = ht;
                _hoverSwatch = hs;
                Cursor = (hc || ht >= 0 || hs >= 0) ? Cursors.Hand : Cursors.Default;
                Invalidate(new Rectangle(0, 0, SideW, Height));
                Invalidate(_closeRect);
                if (_activeTab == 1 && _cards.Count >= 2) Invalidate(_cards[1].Rect);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverClose || _hoverTab >= 0 || _hoverSwatch >= 0)
            {
                _hoverClose = false;
                _hoverTab = -1;
                _hoverSwatch = -1;
                Cursor = Cursors.Default;
                Invalidate(new Rectangle(0, 0, SideW, Height));
                Invalidate(_closeRect);
                if (_activeTab == 1 && _cards.Count >= 2) Invalidate(_cards[1].Rect);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (_closeRect.Contains(e.Location)) { CloseAnimated(); return; }
            int ht = HitNav(e.Location);
            if (ht >= 0) { SwitchTab(ht); return; }
            int hs = HitSwatch(e.Location);
            if (hs >= 0)
            {
                _cfg.BgMode = 1;
                _cfg.BgColor = BgSwatches[hs];
                ApplyBgChanged(false);
                return;
            }
            // 点击顶部标题区或侧栏空白区支持拖动设置窗
            if (e.Y <= HeaderH || e.X < SideW)
            {
                try { ReleaseCapture(); SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero); }
                catch { }
            }
        }

        // ------------------------------------------------------------ 同步与动作 ---
        public void SyncHideBackground()
        {
            if (_ckHideBg == null || _ckHideBg.IsDisposed) return;
            _ckHideBg.SetCheckedSilent(_cfg.HideBackground);
        }

        // 原地无损切换浅色/深色：保留所有活动控件与其正在运行的弹簧动画，彻底消除切换外观时的卡顿断层
        public void RebuildAfterTheme()
        {
            try
            {
                BackColor = Tok.P.CanvasBg;
                RebuildLayer();
                for (int i = 0; i < _pageControls.Count; i++)
                {
                    PFxControl c = _pageControls[i] as PFxControl;
                    if (c != null)
                    {
                        c.Backdrop = Tok.PopupSolid;
                        c.ApplyTheme();
                    }
                }
                if (!_closing && Visible) Opacity = TargetPopupOpacity();
                Invalidate(true);
            }
            catch { }
        }

        private void SyncPresetSelection()
        {
            if (_segPreset == null) return;
            int w = (int)Math.Round(_main.CurrentClientSize.Width / Tok.Dpi);
            int h = (int)Math.Round(_main.CurrentClientSize.Height / Tok.Dpi);
            if (Math.Abs(w - 800) <= 24 && Math.Abs(h - 560) <= 24) _segPreset.SetIndexSilent(0);
            else if (Math.Abs(w - 1180) <= 24 && Math.Abs(h - 760) <= 24) _segPreset.SetIndexSilent(2);
            else _segPreset.SetIndexSilent(1);
        }

        private void ApplyWinSize()
        {
            if (_stepW == null || _stepH == null) return;
            _main.ApplyWindowSize(Tok.Px(_stepW.Value), Tok.Px(_stepH.Value));
            SyncPresetSelection();
        }

        private void SyncWinSize()
        {
            if (_stepW == null || _stepH == null) return;
            bool prev = _syncing;
            _syncing = true;
            try
            {
                _stepW.Value = Math.Max(_stepW.Minimum, Math.Min(_stepW.Maximum, (int)Math.Round(_main.CurrentClientSize.Width / Tok.Dpi)));
                _stepH.Value = Math.Max(_stepH.Minimum, Math.Min(_stepH.Maximum, (int)Math.Round(_main.CurrentClientSize.Height / Tok.Dpi)));
                SyncPresetSelection();
            }
            finally { _syncing = prev; }
        }

        private void BrowseDir()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "选择要整合的快捷方式目录";
                string cur = _dir.Value.Trim();
                d.SelectedPath = Directory.Exists(cur) ? cur : _cfg.ResolvedDir;
                if (d.ShowDialog(this) == DialogResult.OK) _dir.Value = d.SelectedPath;
            }
        }

        private void ExportLib()
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = "启动器库|*.txt|所有文件|*.*";
                d.FileName = "快捷启动器.库.txt";
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    if (Lib.ExportTo(d.FileName))
                    {
                        _dataMsg = "已导出到：" + Path.GetFileName(d.FileName);
                        _dataMsgColor = Tok.P.Success;
                        Invalidate(ClientRectangle);
                    }
                }
            }
        }

        private void ImportLib()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "启动器库|*.txt|所有文件|*.*";
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    if (Lib.ImportFrom(d.FileName))
                    {
                        _main.ReloadItems();
                        _dataMsg = "导入成功，列表已刷新";
                        _dataMsgColor = Tok.P.Success;
                        Invalidate(ClientRectangle);
                    }
                }
            }
        }

        // ------------------------------------------------------------ 显隐 ---
        public void ShowNear(Rectangle screenAnchor)
        {
            _importMsg = "";
            _dirMsg = "";
            _dataMsg = "";
            BuildActivePage();

            // 居中浮于当前激活主窗体上方（若窗体靠边则自动钳制在当前屏幕工作区内）
            Rectangle mainR = _main.ActiveHostForm.Bounds;
            Rectangle wa = Screen.FromRectangle(mainR.Width > 0 ? mainR : screenAnchor).WorkingArea;
            int x = mainR.Left + (mainR.Width - Width) / 2;
            int y = mainR.Top + (mainR.Height - Height) / 2;
            if (x < wa.Left + Tok.Px(8)) x = wa.Left + Tok.Px(8);
            if (x + Width > wa.Right - Tok.Px(8)) x = wa.Right - Width - Tok.Px(8);
            if (y < wa.Top + Tok.Px(8)) y = wa.Top + Tok.Px(8);
            if (y + Height > wa.Bottom - Tok.Px(8)) y = wa.Bottom - Height - Tok.Px(8);

            _anchorTop = y;
            Location = new Point(x, y + (Fx.ReducedMotion ? 0 : Tok.Px(14)));
            Opacity = Fx.ReducedMotion ? TargetPopupOpacity() : 0.0;

            _closing = false;
            Show();
            Native.SetForegroundWindow(Handle);
            Activate();

            if (!_fxRegistered) { Fx.Register(this); _fxRegistered = true; }
            _fade.Jump(Fx.ReducedMotion ? 1f : 0f);
            _slide.Jump(Fx.ReducedMotion ? 1f : 0f);
            _fade.To(1f, Tok.DurPanel, Ease.Pop);
            _slide.To(1f, true);
        }

        public void CloseAnimated()
        {
            if (_closing) return;
            _closing = true;
            if (Fx.ReducedMotion)
            {
                Hide();
                return;
            }
            _fade.To(0f, 130, Ease.Standard);
            _slide.To(0f, true);
        }

        public bool FxStep(long now)
        {
            bool changed = false;
            if (_fade.Step(now))
            {
                double v = Math.Max(0.0, Math.Min(1.0, _fade.Value)) * TargetPopupOpacity();
                Opacity = v <= 0.01 ? 0.0 : v;
                if (_closing && _fade.Value <= 0.02f) { Hide(); return false; }
                changed = true;
            }
            if (_slide.Step(now))
            {
                Top = _anchorTop + (int)Math.Round((1f - _slide.Value) * Tok.Px(14));
                changed = true;
            }
            if (_navPillY.Step(now))
            {
                Invalidate(new Rectangle(0, Tok.Px(60), SideW, Height - Tok.Px(60)));
                changed = true;
            }
            return changed;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_fxRegistered) { Fx.Unregister(this); _fxRegistered = false; }
            ClearPageControls();
            DisposeLayer();
            if (Region != null) { try { Region old = Region; Region = null; old.Dispose(); } catch { } }
            base.OnFormClosed(e);
        }
    }
}
