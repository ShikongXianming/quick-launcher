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
using System.Drawing.Text;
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
                _main.ApplyIconSizeFromConfigFast();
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

    // ========================================================================
    //  GlassSettingsMenu —— 仿 bilalgursen/liquid-glass 向下液态倾泻二级设置菜单
    //
    //  对标 GlassDropdownMenu / GlassMenu / GlassMenuSubContent：
    //  * 一级菜单紧贴设置按钮正下方，以「竖轴领跑、横轴跟随、圆角由水滴收束至 22px」的
    //    向下倾泻弹簧动效丝滑展开（带顶部微液滴牵引弧）
    //  * 悬停或点击分类项，在侧边弹出独立悬浮的二级磨砂液态玻璃菜单（自动左右避让屏幕边缘）
    //  * 二级菜单内嵌弹簧开关、液态折射滑块、单选勾选、精选色板与列数步进器，所调即生效
    //  * 双层均使用 Per-Pixel Alpha Layered Window + 持久 DIBSection + 真实背景采样磨砂折射，
    //    60fps+ 零锯齿、零黑边、零焦点蓝框
    // ========================================================================
    internal enum GlassMenuItemKind
    {
        Header,
        Separator,
        SubMenu,
        Action,
        Radio,
        Toggle,
        Slider,
        Stepper,
        Swatches
    }

    internal sealed class GlassMenuItem
    {
        public GlassMenuItemKind Kind;
        public string Glyph = "";
        public string Label = "";
        public string Hint = "";
        public string SubKey = "";
        public bool CloseOnClick = true;

        public Func<bool> GetBool;
        public Action<bool> SetBool;

        public Func<int> GetInt;
        public Action<int> SetInt;
        public Func<int, string> FormatInt;
        public int MinVal;
        public int MaxVal;
        public int StepVal = 1;

        public Action OnClick;
        public Func<List<GlassMenuItem>> BuildSubItems;

        public string[] Swatches;
        public Func<string> GetActiveSwatch;
        public Action<string> OnSwatchClick;

        // 布局与实时物理动效状态
        public Rectangle Rect;
        public readonly Spring ToggleSpring = new Spring(0f, 440f, 28f);
        public readonly Spring SliderOpen = new Spring(0f, 420f, 25f);
        public bool AnimInit;
        public int HoverSubPart; // Stepper: -1 无 / 1 减 / 2 加；Swatches: 0..N-1
    }

    internal sealed class GlassMenuSheet : Form, IFxTick
    {
        // ---- Win32 Per-Pixel Alpha Layered Window ----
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

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint iUsage,
            out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;
        private const int ULW_ALPHA = 0x00000002;
        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;

        private readonly GlassSettingsMenu _ownerMenu;
        private readonly bool _isSub;
        private List<GlassMenuItem> _items = new List<GlassMenuItem>();

        // 持久 DIBSection 合成缓冲
        private IntPtr _dibDc;
        private IntPtr _dibBmp;
        private IntPtr _dibOld;
        private IntPtr _dibBits;
        private int _dibW, _dibH;
        private Bitmap _frameBmp;

        // 捕获的真实屏幕模糊背板与静态完整卡片缓存（零逐帧重算磨砂，保证 60fps+）
        private Bitmap _blurredBg;
        private Bitmap _settledCardBmp;

        private Rectangle _cardRect;
        private float _anchorRelX;
        private bool _subOnLeft;
        private int _hoverIdx = -1;
        private int _activeSubIdx = -1;
        private int _dragSliderIdx = -1;
        private bool _closing;
        private bool _fxRegistered;
        private bool _dirty = true;
        private float _cardOpacity = 1f;

        // 动画物理：一级菜单向下液态倾泻，二级菜单侧向弹出
        private readonly Spring _open;
        private readonly Spring _pillY = new Spring(0f, 540f, 32f);
        private readonly Spring _pillH = new Spring(38f, 540f, 32f);
        private readonly Anim _pillAlpha = new Anim(0f);
        private bool _pillInit;

        // 悬停防误触（移向二级菜单时斜向容错）
        private System.Windows.Forms.Timer _hoverIntentTimer;
        private int _pendingSubIdx = -1;

        public GlassMenuSheet(GlassSettingsMenu ownerMenu, bool isSub)
        {
            _ownerMenu = ownerMenu;
            _isSub = isSub;
            _open = isSub ? new Spring(0f, 480f, 30f) : new Spring(0f, 350f, 25f);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = false;
            KeyPreview = true;
        }

        protected override bool ShowWithoutActivation { get { return _isSub; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
                if (_isSub) cp.ExStyle |= WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_isSub && m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)MA_NOACTIVATE;
                return;
            }
            base.WndProc(ref m);
        }

        public bool IsClosing { get { return _closing; } }
        public Rectangle CardScreenRect { get { return new Rectangle(Left + _cardRect.X, Top + _cardRect.Y, _cardRect.Width, _cardRect.Height); } }
        public int ActiveSubIndex { get { return _activeSubIdx; } set { if (_activeSubIdx != value) { _activeSubIdx = value; _dirty = true; RenderAndPush(); } } }
        public bool SubOpenedOnLeft { get { return _subOnLeft; } }

        public Rectangle ItemScreenRect(int idx)
        {
            if (idx < 0 || idx >= _items.Count) return CardScreenRect;
            Rectangle r = _items[idx].Rect;
            return new Rectangle(Left + r.X, Top + r.Y, r.Width, r.Height);
        }

        public void SetItems(List<GlassMenuItem> items, int cardWidth)
        {
            _items = items ?? new List<GlassMenuItem>();
            _hoverIdx = -1;
            _dragSliderIdx = -1;
            _pillInit = false;
            _pillAlpha.Jump(0f);

            int padL = Tok.Px(22);
            int padR = Tok.Px(22);
            int padT = _isSub ? Tok.Px(16) : Tok.Px(14);
            int padB = Tok.Px(28);
            int innerPad = Tok.Px(6);

            int y = padT + innerPad;
            for (int i = 0; i < _items.Count; i++)
            {
                GlassMenuItem it = _items[i];
                int h = MeasureRowHeight(it);
                it.Rect = new Rectangle(padL + innerPad, y, cardWidth - innerPad * 2, h);
                y += h;
                if (it.Kind == GlassMenuItemKind.Toggle && it.GetBool != null)
                {
                    it.ToggleSpring.Jump(it.GetBool() ? 1f : 0f);
                    it.AnimInit = true;
                }
                else if (it.Kind == GlassMenuItemKind.Slider)
                {
                    it.SliderOpen.Jump(0f);
                    it.AnimInit = true;
                }
            }

            int cardH = (y + innerPad) - padT;
            _cardRect = new Rectangle(padL, padT, cardWidth, cardH);
            Size = new Size(padL + cardWidth + padR, padT + cardH + padB);
            EnsureDibSurface(Width, Height);
            DisposeCardCache();
        }

        private static int MeasureRowHeight(GlassMenuItem it)
        {
            switch (it.Kind)
            {
                case GlassMenuItemKind.Header: return Tok.Px(26);
                case GlassMenuItemKind.Separator: return Tok.Px(11);
                case GlassMenuItemKind.Slider: return Tok.Px(56);
                case GlassMenuItemKind.Swatches: return Tok.Px(42);
                case GlassMenuItemKind.Stepper: return Tok.Px(40);
                case GlassMenuItemKind.Toggle: return Tok.Px(38);
                default: return Tok.Px(38);
            }
        }

        public void ShowDownFromAnchor(Form owner, Rectangle screenAnchor, float targetOpacity)
        {
            _cardOpacity = Math.Max(0.78f, Math.Min(1f, targetOpacity));
            Rectangle wa = Screen.FromRectangle(screenAnchor.Width > 0 ? screenAnchor : owner.Bounds).WorkingArea;
            int sideOffset = Tok.Px(10);

            // 默认右对齐于 ⚙ 按钮右缘（略微向右留 4px 视觉平衡），并确保落在屏幕工作区内
            int cardRight = screenAnchor.Right + Tok.Px(4);
            int cardX = cardRight - _cardRect.Width;
            int cardY = screenAnchor.Bottom + sideOffset;

            if (cardX < wa.Left + Tok.Px(10)) cardX = wa.Left + Tok.Px(10);
            if (cardX + _cardRect.Width > wa.Right - Tok.Px(10)) cardX = wa.Right - Tok.Px(10) - _cardRect.Width;
            if (cardY + _cardRect.Height > wa.Bottom - Tok.Px(10))
                cardY = Math.Max(wa.Top + Tok.Px(10), screenAnchor.Top - sideOffset - _cardRect.Height);

            int winX = cardX - _cardRect.X;
            int winY = cardY - _cardRect.Y;
            float anchorCx = (screenAnchor.Left + screenAnchor.Width * 0.5f) - winX;
            _anchorRelX = Math.Max(_cardRect.Left + Tok.Px(28), Math.Min(_cardRect.Right - Tok.Px(28), anchorCx));

            Location = new Point(winX, winY);
            CaptureBackdropBehind();

            _closing = false;
            Owner = owner;
            _open.Configure(350f, 25f);
            _open.Jump(Fx.ReducedMotion ? 1f : 0.01f);
            _open.To(1f, !Fx.ReducedMotion);
            _dirty = true;

            if (!Visible) Show();
            Native.SetForegroundWindow(Handle);
            Activate();

            RenderAndPush();
            if (!_fxRegistered) { Fx.Register(this); _fxRegistered = true; }
        }

        public void ShowBesideParentRow(Form owner, Rectangle parentCardScreen, Rectangle rowScreen, float targetOpacity)
        {
            _cardOpacity = Math.Max(0.78f, Math.Min(1f, targetOpacity));
            Rectangle wa = Screen.FromRectangle(parentCardScreen).WorkingArea;
            int gap = Tok.Px(8);
            int innerPad = Tok.Px(6);

            bool openRight = (parentCardScreen.Right + gap + _cardRect.Width <= wa.Right - Tok.Px(8));
            _subOnLeft = !openRight;
            int cardX = openRight
                ? parentCardScreen.Right + gap
                : Math.Max(wa.Left + Tok.Px(8), parentCardScreen.Left - gap - _cardRect.Width);

            // 让二级菜单首行与父级触发行水平齐平（bilalgursen/liquid-glass alignOffset = -6）
            int cardY = rowScreen.Top - innerPad;
            if (cardY + _cardRect.Height > wa.Bottom - Tok.Px(10))
                cardY = wa.Bottom - Tok.Px(10) - _cardRect.Height;
            if (cardY < wa.Top + Tok.Px(10))
                cardY = wa.Top + Tok.Px(10);

            Location = new Point(cardX - _cardRect.X, cardY - _cardRect.Y);
            CaptureBackdropBehind();

            _closing = false;
            Owner = owner;
            _open.Configure(480f, 30f);
            _open.Jump(Fx.ReducedMotion ? 1f : 0.01f);
            _open.To(1f, !Fx.ReducedMotion);
            _dirty = true;

            if (!Visible) Show();
            RenderAndPush();
            if (!_fxRegistered) { Fx.Register(this); _fxRegistered = true; }
        }

        public void CloseAnimated()
        {
            if (_closing) return;
            _closing = true;
            StopHoverIntent();
            if (Fx.ReducedMotion || !Visible)
            {
                try { Owner = null; Hide(); } catch { }
                return;
            }
            _open.Configure(560f, 34f);
            _open.To(0f, true);
            _dirty = true;
            if (!_fxRegistered) { Fx.Register(this); _fxRegistered = true; }
        }

        public void CloseImmediate()
        {
            _closing = true;
            StopHoverIntent();
            if (Visible)
            {
                try { Owner = null; Hide(); } catch { }
            }
        }

        public void RefreshTheme(bool recaptureBackdrop)
        {
            DisposeCardCache();
            if (recaptureBackdrop) CaptureBackdropFallback();
            _dirty = true;
            if (Visible && !_closing) RenderAndPush();
        }

        public void SyncValuesFromConfig()
        {
            bool anyAnim = false;
            for (int i = 0; i < _items.Count; i++)
            {
                GlassMenuItem it = _items[i];
                if (it.Kind == GlassMenuItemKind.Toggle && it.GetBool != null)
                {
                    float want = it.GetBool() ? 1f : 0f;
                    if (!it.AnimInit) { it.ToggleSpring.Jump(want); it.AnimInit = true; }
                    else if (Math.Abs(it.ToggleSpring.Target - want) > 0.01f) { it.ToggleSpring.To(want, true); anyAnim = true; }
                }
            }
            _dirty = true;
            if (Visible && !_closing) RenderAndPush();
            if (anyAnim && !_fxRegistered) { Fx.Register(this); _fxRegistered = true; }
        }

        // ---- 屏幕真实背景捕获 + 柔和快速液态模糊（仅打开瞬间执行一次，< 2ms） ----
        private void CaptureBackdropBehind()
        {
            DisposeBackdrop();
            int w = Width, h = Height;
            if (w <= 2 || h <= 2) return;
            try
            {
                using (Bitmap raw = new Bitmap(w, h, PixelFormat.Format32bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(raw))
                        g.CopyFromScreen(Left, Top, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                    _blurredBg = BuildBlurredSurface(raw);
                    return;
                }
            }
            catch { }
            CaptureBackdropFallback();
        }

        private void CaptureBackdropFallback()
        {
            DisposeBackdrop();
            int w = Width, h = Height;
            if (w <= 2 || h <= 2) return;
            try
            {
                Bitmap bd = Tok.EnsureBackdrop(Math.Max(w, 420), Math.Max(h, 420));
                if (bd != null)
                {
                    using (Bitmap raw = new Bitmap(w, h, PixelFormat.Format32bppRgb))
                    {
                        using (Graphics g = Graphics.FromImage(raw))
                            g.DrawImage(bd, new Rectangle(0, 0, w, h), new Rectangle(0, 0, Math.Min(w, bd.Width), Math.Min(h, bd.Height)), GraphicsUnit.Pixel);
                        _blurredBg = BuildBlurredSurface(raw);
                    }
                }
            }
            catch { }
        }

        private static Bitmap BuildBlurredSurface(Bitmap src)
        {
            int w = src.Width, h = src.Height;
            int w1 = Math.Max(8, w / 4);
            int h1 = Math.Max(8, h / 4);
            int w2 = Math.Max(6, w / 7);
            int h2 = Math.Max(6, h / 7);
            Bitmap dst = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (Bitmap b1 = new Bitmap(w1, h1, PixelFormat.Format32bppRgb))
            using (Bitmap b2 = new Bitmap(w2, h2, PixelFormat.Format32bppRgb))
            {
                using (Graphics g1 = Graphics.FromImage(b1))
                {
                    g1.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g1.DrawImage(src, new Rectangle(0, 0, w1, h1));
                }
                using (Graphics g2 = Graphics.FromImage(b2))
                {
                    g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g2.DrawImage(b1, new Rectangle(0, 0, w2, h2));
                }
                using (Graphics g3 = Graphics.FromImage(dst))
                {
                    g3.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g3.DrawImage(b2, new Rectangle(0, 0, w, h));
                }
            }
            return dst;
        }

        // ---- 离屏预览导出接口（用于离线高保真截图校验） ----
        public Bitmap RenderOfflineSnapshot(Bitmap backdropScene)
        {
            if (backdropScene != null)
            {
                DisposeBackdrop();
                _blurredBg = BuildBlurredSurface(backdropScene);
            }
            else if (_blurredBg == null)
            {
                CaptureBackdropFallback();
            }
            _open.Jump(1f);
            _closing = false;
            DisposeCardCache();
            Bitmap bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
                PaintSheet(g);
            return bmp;
        }

        // ---- 物理动画步进（60fps+） ----
        public bool FxStep(long now)
        {
            if (!Visible && !_closing) return false;
            bool changed = false;
            if (_open.Step(now))
            {
                changed = true;
                if (_closing && _open.Value <= 0.02f)
                {
                    try { Owner = null; Hide(); } catch { }
                    return false;
                }
            }
            if (_pillY.Step(now)) changed = true;
            if (_pillH.Step(now)) changed = true;
            if (_pillAlpha.Step(now)) changed = true;
            for (int i = 0; i < _items.Count; i++)
            {
                GlassMenuItem it = _items[i];
                if (it.Kind == GlassMenuItemKind.Toggle && it.ToggleSpring.Step(now)) changed = true;
                if (it.Kind == GlassMenuItemKind.Slider && it.SliderOpen.Step(now)) changed = true;
            }
            if (changed || _dirty)
            {
                _dirty = false;
                RenderAndPush();
            }
            return changed;
        }

        // ---- 渲染与推送 ----
        private void EnsureDibSurface(int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            if (_dibDc != IntPtr.Zero && _dibW == w && _dibH == h) return;
            DisposeDibSurface();

            _dibDc = CreateCompatibleDC(IntPtr.Zero);
            BITMAPINFOHEADER bmi = new BITMAPINFOHEADER();
            bmi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bmi.biWidth = w;
            bmi.biHeight = -h; // top-down
            bmi.biPlanes = 1;
            bmi.biBitCount = 32;
            bmi.biCompression = 0; // BI_RGB

            _dibBmp = CreateDIBSection(_dibDc, ref bmi, 0, out _dibBits, IntPtr.Zero, 0);
            if (_dibBmp == IntPtr.Zero || _dibBits == IntPtr.Zero)
            {
                DisposeDibSurface();
                return;
            }
            _dibOld = SelectObject(_dibDc, _dibBmp);
            _dibW = w;
            _dibH = h;
            _frameBmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _dibBits);
        }

        private void RenderAndPush()
        {
            if (IsDisposed || !IsHandleCreated || !Visible) return;
            int w = Width, h = Height;
            if (w <= 0 || h <= 0) return;
            EnsureDibSurface(w, h);
            if (_frameBmp == null || _dibDc == IntPtr.Zero) return;

            using (Graphics g = Graphics.FromImage(_frameBmp))
                PaintSheet(g);

            byte masterAlpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(255f * _cardOpacity)));
            POINT ptDst = new POINT { X = Left, Y = Top };
            SIZE sz = new SIZE { cx = w, cy = h };
            POINT ptSrc = new POINT { X = 0, Y = 0 };
            BLENDFUNCTION blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = masterAlpha,
                AlphaFormat = AC_SRC_ALPHA
            };
            UpdateLayeredWindow(Handle, IntPtr.Zero, ref ptDst, ref sz, _dibDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
        }

        private void PaintSheet(Graphics g)
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            float pRaw = Math.Max(0f, Math.Min(1.05f, _open.Value));
            float p = Math.Min(1f, pRaw);
            if (p <= 0.005f) return;

            bool dark = Tok.P.IsDark;
            float baseRad = Tok.Pf(22f);

            // 1) 计算当前帧玻璃容器几何（一级菜单向下液态倾泻；二级菜单侧向弹出）
            RectangleF curCard;
            float curRad;
            float sheetAlpha;

            if (!_isSub)
            {
                // 向下倾泻：纵轴 1-(1-p)^1.65 领跑，横轴 0.24+0.76*p^1.32 随后舒展，圆角从水滴态收束至 22px
                float hFrac = 1f - (float)Math.Pow(1f - p, 1.65);
                float wFrac = 0.24f + 0.76f * (float)Math.Pow(p, 1.32);
                if (pRaw > 1f)
                {
                    float over = pRaw - 1f;
                    hFrac += over * 0.45f;
                    wFrac += over * 0.28f;
                }
                float cw = Math.Max(Tok.Pf(44f), _cardRect.Width * wFrac);
                float ch = Math.Max(Tok.Pf(32f), _cardRect.Height * hFrac);

                float tCenter = 1f - (float)Math.Pow(1f - p, 2.0);
                float targetCx = _cardRect.Left + _cardRect.Width * 0.5f;
                float cx = _anchorRelX + (targetCx - _anchorRelX) * tCenter;
                float left = cx - cw * 0.5f;
                float minL = _cardRect.Left - Tok.Pf(3f);
                float maxL = _cardRect.Right + Tok.Pf(3f) - cw;
                if (maxL >= minL)
                {
                    if (left < minL) left = minL;
                    if (left > maxL) left = maxL;
                }
                float top = _cardRect.Top - Tok.Pf(8f) * (1f - p);
                curCard = new RectangleF(left, top, cw, ch);

                float pillRad = Math.Min(cw, ch) * 0.44f;
                curRad = baseRad + (pillRad - baseRad) * (float)Math.Pow(1f - p, 1.75);
                sheetAlpha = Math.Min(1f, p / 0.22f);

                // 倾泻初段（p < 0.42）顶部柔光水滴颈桥，呼应设置按钮向下的液态流出感
                if (p > 0.04f && p < 0.44f)
                {
                    float neckA = (1f - Math.Abs(p - 0.18f) / 0.26f);
                    if (neckA > 0f)
                    {
                        float nw = Tok.Pf(20f) * (0.65f + 0.45f * neckA);
                        float nh = Tok.Pf(14f) * neckA;
                        RectangleF neckR = new RectangleF(_anchorRelX - nw * 0.5f, Math.Max(2f, top - nh * 0.65f), nw, nh + Tok.Pf(4f));
                        using (GraphicsPath np = new GraphicsPath())
                        {
                            np.AddEllipse(neckR);
                            using (SolidBrush nb = new SolidBrush(Tok.Alpha(dark ? Color.FromArgb(200, 222, 255) : Color.White, (dark ? 0.22f : 0.65f) * neckA)))
                                g.FillPath(nb, np);
                        }
                    }
                }
            }
            else
            {
                // 二级菜单：从父级边缘侧向弹出（scale 0.93 -> 1.0 + 轻微平移）
                float sc = 0.93f + 0.07f * pRaw;
                float cw = _cardRect.Width * sc;
                float ch = _cardRect.Height * sc;
                float slideX = (_subOnLeft ? Tok.Pf(10f) : -Tok.Pf(10f)) * (1f - p);
                float left = _subOnLeft
                    ? (_cardRect.Right - cw) + slideX
                    : _cardRect.Left + slideX;
                float top = _cardRect.Top + (_cardRect.Height - ch) * 0.15f;
                curCard = new RectangleF(left, top, cw, ch);
                curRad = baseRad;
                sheetAlpha = Math.Min(1f, p / 0.28f);
            }

            // 2) 绘制磨砂液态玻璃主卡片（静止态直接复用缓存位图，< 0.15ms；动效态实时绘制）
            bool settled = (pRaw >= 0.996f && pRaw <= 1.004f && !_closing);
            if (settled)
            {
                if (_settledCardBmp == null) _settledCardBmp = BuildSettledCardBitmap();
                if (_settledCardBmp != null) g.DrawImageUnscaled(_settledCardBmp, 0, 0);
            }
            else
            {
                PaintGlassCardSurface(g, curCard, curRad, sheetAlpha, dark);
            }

            // 3) 裁剪到卡片圆角内部绘制菜单项、滑动高亮胶囊与内嵌液态玻璃控件
            float contentAlpha = Math.Max(0f, Math.Min(1f, (p - 0.16f) / 0.45f));
            if (contentAlpha <= 0.01f) return;

            GraphicsState st = g.Save();
            using (GraphicsPath clipPath = Tok.Squircle(Rectangle.Round(curCard), Math.Max(4, (int)Math.Round(curRad))))
                g.SetClip(clipPath, CombineMode.Intersect);

            // 3a) 父级已展开子菜单的行保持静谧高亮底色（对标 bilalgursen/liquid-glass）
            if (!_isSub && _activeSubIdx >= 0 && _activeSubIdx < _items.Count && _activeSubIdx != _hoverIdx)
            {
                Rectangle ar = _items[_activeSubIdx].Rect;
                PaintHighlightPill(g, new RectangleF(ar.X, ar.Y, ar.Width, ar.Height), contentAlpha * 0.72f, true, dark);
            }

            // 3b) 弹簧滑动同心圆角（16px）悬停胶囊
            if (_pillAlpha.Value > 0.01f && _hoverIdx >= 0 && _hoverIdx < _items.Count)
            {
                GlassMenuItem hi = _items[_hoverIdx];
                if (IsHighlightable(hi))
                {
                    RectangleF pillR = new RectangleF(hi.Rect.X, _pillY.Value, hi.Rect.Width, _pillH.Value);
                    PaintHighlightPill(g, pillR, _pillAlpha.Value * contentAlpha, false, dark);
                }
            }

            // 3c) 逐行渲染（带轻微级联淡入与下移）
            for (int i = 0; i < _items.Count; i++)
            {
                GlassMenuItem it = _items[i];
                float rowP = settled ? 1f : Clamp01((p - 0.14f - i * 0.028f) / 0.42f);
                if (rowP <= 0.01f) continue;
                float easeP = 1f - (1f - rowP) * (1f - rowP) * (1f - rowP);
                float dy = settled ? 0f : (1f - easeP) * Tok.Pf(6f);
                PaintMenuItem(g, it, i, easeP, dy, dark);
            }

            g.Restore(st);
        }

        private Bitmap BuildSettledCardBitmap()
        {
            Bitmap bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                PaintGlassCardSurface(g, new RectangleF(_cardRect.X, _cardRect.Y, _cardRect.Width, _cardRect.Height), Tok.Pf(22f), 1f, Tok.P.IsDark);
            }
            return bmp;
        }

        private void PaintGlassCardSurface(Graphics g, RectangleF cardF, float rad, float alpha, bool dark)
        {
            if (cardF.Width < 8f || cardF.Height < 8f || alpha <= 0.01f) return;
            Rectangle cr = Rectangle.Round(cardF);
            int radI = Math.Max(4, (int)Math.Round(rad));

            // 1) 多层柔和环境漂浮阴影（对标 0 20px 48px rgba(0,0,0,0.12 / 0.36)）
            float shBase = (dark ? 0.36f : 0.14f) * alpha;
            for (int layer = 4; layer >= 1; layer--)
            {
                int exp = Tok.Px(layer * 4);
                int offY = Tok.Px(layer * 2 + 2);
                Rectangle sr = new Rectangle(cr.X - exp / 2, cr.Y - exp / 4 + offY, cr.Width + exp, cr.Height + exp / 2);
                int sRad = Math.Min(Math.Min(sr.Width, sr.Height) / 2, radI + exp / 2);
                float la = shBase * (0.14f + 0.10f * (5 - layer));
                using (GraphicsPath sp = Tok.Squircle(sr, sRad))
                using (SolidBrush sb = new SolidBrush(Tok.Alpha(Color.Black, la)))
                    g.FillPath(sb, sp);
            }
            // 贴地接触影（0 4px 12px）
            Rectangle contactR = new Rectangle(cr.X, cr.Y + Tok.Px(3), cr.Width, cr.Height);
            using (GraphicsPath cp = Tok.Squircle(contactR, radI))
            using (SolidBrush cb = new SolidBrush(Tok.Alpha(Color.Black, (dark ? 0.24f : 0.08f) * alpha)))
                g.FillPath(cb, cp);

            // 2) 真实光学磨砂折射玻璃体（LiquidLens SURFACE_CARD）
            if (_blurredBg != null && !Tok.G.Opaque && cardF.Width >= 28f && cardF.Height >= 28f)
            {
                LensParams lp = LensParams.Default(dark);
                lp.BevelWidth = Tok.Pf(10.5f);
                lp.Refraction = (dark ? 6.8f : 6.2f) * Tok.Dpi;
                lp.Dispersion = dark ? 0.16f : 0.14f;
                lp.Magnification = 1.016f;
                lp.Frost = dark ? 0.60f : 0.64f;
                lp.Saturation = dark ? 1.38f : 1.44f;
                lp.RimIntensity = dark ? 1.04f : 0.96f;
                lp.Opacity = alpha;
                lp.WhiteFrost = false;
                LiquidLens.Draw(g, _blurredBg, cardF, rad, lp);

                // 轻柔玻璃半透明面纱（确保文字在极高对比桌面下也始终清晰锐利）
                using (GraphicsPath gp = Tok.Squircle(cr, radI))
                using (LinearGradientBrush veil = new LinearGradientBrush(
                    new Point(cr.X, cr.Y), new Point(cr.X, cr.Bottom),
                    Tok.Alpha(dark ? Tok.H("#1B2130") : Color.White, (dark ? 0.68f : 0.60f) * alpha),
                    Tok.Alpha(dark ? Tok.H("#111622") : Tok.H("#F4F7FC"), (dark ? 0.78f : 0.48f) * alpha)))
                {
                    g.FillPath(veil, gp);
                }
            }
            else
            {
                using (GraphicsPath gp = Tok.Squircle(cr, radI))
                using (SolidBrush fb = new SolidBrush(Tok.Alpha(dark ? Tok.H("#1B202C") : Tok.H("#FAFBFD"), 0.94f * alpha)))
                    g.FillPath(fb, gp);
            }

            // 3) 顶部柔光镜面穹顶 + 双菲涅耳高光边
            using (GraphicsPath gp = Tok.Squircle(cr, radI))
            {
                Rectangle topGlint = new Rectangle(cr.X + 1, cr.Y + 1, Math.Max(4, cr.Width - 2), Math.Max(14, cr.Height / 4));
                GraphicsState st = g.Save();
                g.SetClip(gp, CombineMode.Intersect);
                using (LinearGradientBrush sheen = new LinearGradientBrush(
                    new Point(topGlint.X, topGlint.Y), new Point(topGlint.X, topGlint.Bottom),
                    Tok.Alpha(Color.White, (dark ? 0.14f : 0.48f) * alpha),
                    Tok.Alpha(Color.White, 0f)))
                {
                    g.FillRectangle(sheen, topGlint);
                }
                g.Restore(st);

                // 内侧高光边（左上亮 → 右下微回光）
                Rectangle innerR = new Rectangle(cr.X + 1, cr.Y + 1, Math.Max(4, cr.Width - 3), Math.Max(4, cr.Height - 3));
                using (GraphicsPath ip = Tok.Squircle(innerR, Math.Max(3, radI - 1)))
                using (LinearGradientBrush rimBr = new LinearGradientBrush(
                    new Point(innerR.X, innerR.Y), new Point(innerR.Right, innerR.Bottom),
                    Tok.Alpha(Color.White, (dark ? 0.36f : 0.92f) * alpha),
                    Tok.Alpha(Color.White, (dark ? 0.12f : 0.35f) * alpha)))
                using (Pen rimPen = new Pen(rimBr, 1f))
                    g.DrawPath(rimPen, ip);

                // 外侧精细发丝轮廓
                Color outerC = dark ? Tok.Alpha(Color.White, 0.24f * alpha) : Tok.Alpha(Tok.H("#0F172A"), 0.10f * alpha);
                using (Pen outPen = new Pen(outerC, 1f))
                    g.DrawPath(outPen, gp);
            }
        }

        private static void PaintHighlightPill(Graphics g, RectangleF r, float alpha, bool subtle, bool dark)
        {
            if (alpha <= 0.01f || r.Width < 8f || r.Height < 8f) return;
            Rectangle rr = Rectangle.Round(r);
            int rad = Math.Min(Tok.Px(16), rr.Height / 2);

            Color fillTop = dark
                ? Tok.Alpha(Color.White, (subtle ? 0.09f : 0.15f) * alpha)
                : Tok.Alpha(Tok.H("#0F172A"), (subtle ? 0.045f : 0.072f) * alpha);
            Color fillBot = dark
                ? Tok.Alpha(Color.White, (subtle ? 0.05f : 0.09f) * alpha)
                : Tok.Alpha(Tok.H("#0F172A"), (subtle ? 0.030f : 0.052f) * alpha);

            using (GraphicsPath gp = Tok.Squircle(rr, rad))
            {
                using (LinearGradientBrush br = new LinearGradientBrush(
                    new Point(rr.X, rr.Y), new Point(rr.X, rr.Bottom), fillTop, fillBot))
                    g.FillPath(br, gp);

                Color edgeC = dark
                    ? Tok.Alpha(Color.White, (subtle ? 0.12f : 0.22f) * alpha)
                    : Tok.Alpha(Color.White, (subtle ? 0.45f : 0.78f) * alpha);
                using (Pen pen = new Pen(edgeC, 1f))
                    g.DrawPath(pen, gp);
            }
        }

        private void PaintMenuItem(Graphics g, GlassMenuItem it, int idx, float alpha, float dy, bool dark)
        {
            RectangleF r = new RectangleF(it.Rect.X, it.Rect.Y + dy, it.Rect.Width, it.Rect.Height);
            int a255 = Math.Max(0, Math.Min(255, (int)Math.Round(255f * alpha)));

            if (it.Kind == GlassMenuItemKind.Separator)
            {
                float sy = r.Y + r.Height * 0.5f;
                float inset = Tok.Pf(14f);
                Color sepC = dark ? Color.FromArgb((int)(34 * alpha), 255, 255, 255) : Color.FromArgb((int)(24 * alpha), 15, 23, 42);
                using (Pen p = new Pen(sepC, 1f))
                    g.DrawLine(p, r.X + inset, sy, r.Right - inset, sy);
                return;
            }

            if (it.Kind == GlassMenuItemKind.Header)
            {
                Color hdrC = dark
                    ? Color.FromArgb((int)(205 * alpha), 186, 196, 214)
                    : Color.FromArgb((int)(210 * alpha), Tok.P.TextMuted);
                using (StringFormat sf = MakeSf(StringAlignment.Near))
                using (SolidBrush br = new SolidBrush(hdrC))
                    g.DrawString(it.Label, Tok.FMicro, br, new RectangleF(r.X + Tok.Pf(14f), r.Y + Tok.Pf(2f), r.Width - Tok.Pf(24f), r.Height - Tok.Pf(2f)), sf);
                return;
            }

            if (it.Kind == GlassMenuItemKind.Swatches)
            {
                PaintSwatchRow(g, it, r, alpha, dark);
                return;
            }

            if (it.Kind == GlassMenuItemKind.Slider)
            {
                PaintSliderRow(g, it, idx, r, alpha, dark);
                return;
            }

            if (it.Kind == GlassMenuItemKind.Stepper)
            {
                PaintStepperRow(g, it, r, alpha, dark);
                return;
            }

            bool isActiveSub = (!_isSub && idx == _activeSubIdx);
            Color fg = Color.FromArgb(a255, Tok.P.TextPrimary);
            Color mutedFg = Color.FromArgb((int)(210 * alpha), Tok.P.TextMuted);
            Color accentFg = Color.FromArgb(a255, Tok.P.AccentRing);

            // 左侧图标 / 单选勾选
            float textLeft = r.X + Tok.Pf(14f);
            if (it.Kind == GlassMenuItemKind.Radio)
            {
                bool sel = it.GetBool != null && it.GetBool();
                RectangleF chkR = new RectangleF(r.X + Tok.Pf(11f), r.Y, Tok.Pf(20f), r.Height);
                if (sel)
                {
                    using (StringFormat sfC = MakeSf(StringAlignment.Center))
                    using (SolidBrush br = new SolidBrush(accentFg))
                        g.DrawString("\uE73E", Tok.FIcon, br, chkR, sfC);
                }
                textLeft = r.X + Tok.Pf(35f);
            }
            else if (it.Glyph.Length > 0)
            {
                RectangleF icoR = new RectangleF(r.X + Tok.Pf(12f), r.Y, Tok.Pf(20f), r.Height);
                using (StringFormat sfC = MakeSf(StringAlignment.Center))
                using (SolidBrush br = new SolidBrush(isActiveSub ? accentFg : Color.FromArgb((int)(225 * alpha), Tok.P.TextPrimary)))
                    g.DrawString(it.Glyph, Tok.FIcon, br, icoR, sfC);
                textLeft = r.X + Tok.Pf(38f);
            }

            // 右侧饰件（子菜单箭头 / 液态开关 / 快捷键或状态文案）
            float rightReserve = Tok.Pf(14f);
            if (it.Kind == GlassMenuItemKind.SubMenu)
            {
                rightReserve = Tok.Pf(30f);
                // 矢量圆头右箭头（替代字体字形，跨字号 100% 锐利且绝不缺字错码）
                float chX = r.Right - Tok.Pf(18f);
                float chY = r.Y + r.Height * 0.5f;
                float chS = Tok.Pf(3.6f);
                using (Pen chPen = new Pen(isActiveSub ? accentFg : mutedFg, Math.Max(1.3f, Tok.Pf(1.5f))))
                {
                    chPen.StartCap = LineCap.Round;
                    chPen.EndCap = LineCap.Round;
                    chPen.LineJoin = LineJoin.Round;
                    g.DrawLines(chPen, new PointF[]
                    {
                        new PointF(chX - chS * 0.55f, chY - chS),
                        new PointF(chX + chS * 0.55f, chY),
                        new PointF(chX - chS * 0.55f, chY + chS)
                    });
                }
                if (it.Hint.Length > 0)
                {
                    float hintW = Tok.Pf(64f);
                    rightReserve += hintW;
                    RectangleF hintR = new RectangleF(r.Right - Tok.Pf(28f) - hintW, r.Y, hintW, r.Height);
                    using (StringFormat sfR = MakeSf(StringAlignment.Far))
                    using (SolidBrush br = new SolidBrush(mutedFg))
                        g.DrawString(it.Hint, Tok.FCaption, br, hintR, sfR);
                }
            }
            else if (it.Kind == GlassMenuItemKind.Toggle)
            {
                float swW = Tok.Pf(36f);
                float swH = Tok.Pf(20f);
                rightReserve = swW + Tok.Pf(18f);
                RectangleF swR = new RectangleF(r.Right - Tok.Pf(14f) - swW, r.Y + (r.Height - swH) * 0.5f, swW, swH);
                PaintMiniGlassSwitch(g, swR, it.ToggleSpring.Value, alpha, dark);
            }
            else if (it.Hint.Length > 0)
            {
                float hintW = Tok.Pf(58f);
                rightReserve = hintW + Tok.Pf(16f);
                RectangleF hintR = new RectangleF(r.Right - Tok.Pf(14f) - hintW, r.Y, hintW, r.Height);
                using (StringFormat sfR = MakeSf(StringAlignment.Far))
                using (SolidBrush br = new SolidBrush(mutedFg))
                    g.DrawString(it.Hint, Tok.FMicro, br, hintR, sfR);
            }

            // 主标题
            RectangleF txtR = new RectangleF(textLeft, r.Y, Math.Max(12f, r.Right - rightReserve - textLeft), r.Height);
            Font fnt = (it.Kind == GlassMenuItemKind.Radio && it.GetBool != null && it.GetBool()) || isActiveSub
                ? Tok.FBodyStrong : Tok.FBody;
            using (StringFormat sfL = MakeSf(StringAlignment.Near))
            using (SolidBrush br = new SolidBrush(fg))
                g.DrawString(it.Label, fnt, br, txtR, sfL);
        }

        private static void PaintMiniGlassSwitch(Graphics g, RectangleF r, float pos, float alpha, bool dark)
        {
            float p = Clamp01(pos);
            Rectangle tr = Rectangle.Round(r);
            int rad = Math.Max(2, tr.Height / 2);

            Color offC = dark ? Tok.Alpha(Color.White, 0.20f * alpha) : Tok.Alpha(Tok.H("#0F172A"), 0.16f * alpha);
            Color onC = Tok.Alpha(Tok.H("#34C759"), 0.94f * alpha);
            Color trackC = Tok.Mix(offC, onC, p);
            Tok.FillRound(g, tr, rad, trackC);

            Color rimC = dark ? Tok.Alpha(Color.White, 0.22f * alpha) : Tok.Alpha(Color.White, (0.55f + 0.25f * p) * alpha);
            Tok.StrokeRound(g, tr, rad, rimC, 1f);

            // 珠光水滴滑块
            float pad = Tok.Pf(2f);
            float d = Math.Max(6f, r.Height - pad * 2f);
            float stretch = (float)Math.Sin(p * Math.PI) * Tok.Pf(3.2f);
            float kw = d + stretch;
            float minX = r.X + pad;
            float maxX = r.Right - pad - kw;
            float kx = minX + (maxX - minX) * p;
            RectangleF kr = new RectangleF(kx, r.Y + pad, kw, d);

            // 柔影
            RectangleF kSh = new RectangleF(kr.X, kr.Y + Tok.Pf(1.2f), kr.Width, kr.Height);
            using (GraphicsPath sp = Tok.Round(Rectangle.Round(kSh), Math.Max(2, (int)(d * 0.5f))))
            using (SolidBrush sb = new SolidBrush(Tok.Alpha(Color.Black, (dark ? 0.32f : 0.22f) * alpha)))
                g.FillPath(sb, sp);

            using (GraphicsPath kp = Tok.Round(Rectangle.Round(kr), Math.Max(2, (int)(d * 0.5f))))
            using (LinearGradientBrush kb = new LinearGradientBrush(
                new PointF(kr.X, kr.Y), new PointF(kr.X, kr.Bottom),
                Tok.Alpha(Color.White, alpha),
                Tok.Alpha(Tok.H("#EAF0F8"), alpha)))
            {
                g.FillPath(kb, kp);
                using (Pen kpPen = new Pen(Tok.Alpha(Color.White, 0.95f * alpha), 1f))
                    g.DrawPath(kpPen, kp);
            }
        }

        private void PaintSliderRow(Graphics g, GlassMenuItem it, int idx, RectangleF r, float alpha, bool dark)
        {
            int curVal = it.GetInt != null ? it.GetInt() : it.MinVal;
            string valStr = it.FormatInt != null ? it.FormatInt(curVal) : curVal.ToString();
            float t = (it.MaxVal > it.MinVal) ? Clamp01((curVal - it.MinVal) / (float)(it.MaxVal - it.MinVal)) : 0f;
            float op = Clamp01(it.SliderOpen.Value);

            // 上半：标题 + 数值徽标
            float padX = Tok.Pf(14f);
            RectangleF topL = new RectangleF(r.X + padX, r.Y + Tok.Pf(5f), r.Width - padX * 2f - Tok.Pf(54f), Tok.Pf(20f));
            RectangleF topR = new RectangleF(r.Right - padX - Tok.Pf(54f), r.Y + Tok.Pf(5f), Tok.Pf(54f), Tok.Pf(20f));
            using (StringFormat sfL = MakeSf(StringAlignment.Near))
            using (SolidBrush br = new SolidBrush(Color.FromArgb((int)(255 * alpha), Tok.P.TextPrimary)))
                g.DrawString(it.Label, Tok.FBody, br, topL, sfL);

            using (StringFormat sfR = MakeSf(StringAlignment.Far))
            using (SolidBrush br = new SolidBrush(Color.FromArgb((int)(230 * alpha), _dragSliderIdx == idx ? Tok.P.AccentRing : Tok.P.TextMuted)))
                g.DrawString(valStr, Tok.FCaption, br, topR, sfR);

            // 下半：液态玻璃滑轨 + 晶莹水滴滑块
            RectangleF trF = SliderTrackRect(it);
            trF.Y += (r.Y - it.Rect.Y);
            Rectangle tr = Rectangle.Round(trF);
            int trRad = Math.Max(2, tr.Height / 2);

            Color trackEmpty = dark ? Tok.Alpha(Color.White, 0.16f * alpha) : Tok.Alpha(Tok.H("#0F172A"), 0.12f * alpha);
            Tok.FillRound(g, tr, trRad, trackEmpty);

            int fillW = Math.Max(tr.Height, (int)Math.Round(tr.Width * t));
            if (t > 0.005f)
            {
                Rectangle fillR = new Rectangle(tr.X, tr.Y, Math.Min(tr.Width, fillW), tr.Height);
                using (GraphicsPath fp = Tok.Round(fillR, trRad))
                using (LinearGradientBrush fb = new LinearGradientBrush(
                    new Point(fillR.X, fillR.Y), new Point(fillR.Right + 1, fillR.Y),
                    Tok.Alpha(Tok.H("#32A0FF"), 0.92f * alpha),
                    Tok.Alpha(Tok.H("#0074F0"), 0.96f * alpha)))
                    g.FillPath(fb, fp);
            }
            Tok.StrokeRound(g, tr, trRad, dark ? Tok.Alpha(Color.White, 0.14f * alpha) : Tok.Alpha(Color.White, 0.65f * alpha), 1f);

            // 液态玻璃水滴 Thumb（拖动时膨大并呈晶莹透亮水滴态）
            float thumbW = Tok.Pf(24f + 6f * op);
            float thumbH = Tok.Pf(15f + 3.5f * op);
            float cx = trF.X + trF.Width * t;
            RectangleF thF = new RectangleF(cx - thumbW * 0.5f, trF.Y + trF.Height * 0.5f - thumbH * 0.5f, thumbW, thumbH);
            Rectangle thR = Rectangle.Round(thF);
            int thRad = Math.Max(3, thR.Height / 2);

            // 悬空阴影
            Rectangle thSh = new Rectangle(thR.X, thR.Y + Tok.Px(2), thR.Width, thR.Height);
            Tok.FillRound(g, thSh, thRad, Tok.Alpha(Color.Black, (dark ? 0.34f : 0.20f) * alpha));

            using (GraphicsPath tp = Tok.Round(thR, thRad))
            {
                float fillOpacity = (0.94f - 0.52f * op) * alpha;
                using (LinearGradientBrush tb = new LinearGradientBrush(
                    new Point(thR.X, thR.Y), new Point(thR.X, thR.Bottom),
                    Tok.Alpha(Color.White, Math.Min(1f, fillOpacity + 0.08f)),
                    Tok.Alpha(dark ? Tok.H("#DCE8F8") : Tok.H("#EEF4FC"), fillOpacity)))
                    g.FillPath(tb, tp);

                // 拖动时亮起棱镜菲涅耳晶透边
                if (op > 0.05f)
                {
                    using (Pen prism = new Pen(Tok.Alpha(Tok.H("#66C2FF"), 0.42f * op * alpha), 1.5f))
                        g.DrawPath(prism, tp);
                }
                using (Pen rim = new Pen(Tok.Alpha(Color.White, (0.96f) * alpha), 1.15f))
                    g.DrawPath(rim, tp);
            }
        }

        private void PaintStepperRow(Graphics g, GlassMenuItem it, RectangleF r, float alpha, bool dark)
        {
            int curVal = it.GetInt != null ? it.GetInt() : it.MinVal;
            float padX = Tok.Pf(14f);

            float pillW = Tok.Pf(92f);
            float pillH = Tok.Pf(26f);
            RectangleF pillF = new RectangleF(r.Right - padX - pillW, r.Y + (r.Height - pillH) * 0.5f, pillW, pillH);

            RectangleF lblR = new RectangleF(r.X + padX, r.Y, Math.Max(12f, pillF.X - r.X - padX - Tok.Pf(8f)), r.Height);
            using (StringFormat sfL = MakeSf(StringAlignment.Near))
            using (SolidBrush br = new SolidBrush(Color.FromArgb((int)(255 * alpha), Tok.P.TextPrimary)))
                g.DrawString(it.Label, Tok.FBody, br, lblR, sfL);

            Rectangle pr = Rectangle.Round(pillF);
            int pRad = pr.Height / 2;
            Tok.FillRound(g, pr, pRad, dark ? Tok.Alpha(Color.White, 0.10f * alpha) : Tok.Alpha(Tok.H("#0F172A"), 0.06f * alpha));
            Tok.StrokeRound(g, pr, pRad, dark ? Tok.Alpha(Color.White, 0.20f * alpha) : Tok.Alpha(Color.White, 0.72f * alpha), 1f);

            float btnW = pillW / 3f;
            RectangleF minusR = new RectangleF(pillF.X, pillF.Y, btnW, pillF.Height);
            RectangleF valR = new RectangleF(pillF.X + btnW, pillF.Y, btnW, pillF.Height);
            RectangleF plusR = new RectangleF(pillF.X + btnW * 2f, pillF.Y, btnW, pillF.Height);

            if (it.HoverSubPart == 1)
                Tok.FillRound(g, Rectangle.Round(minusR), pRad, dark ? Tok.Alpha(Color.White, 0.16f * alpha) : Tok.Alpha(Tok.H("#0F172A"), 0.08f * alpha));
            else if (it.HoverSubPart == 2)
                Tok.FillRound(g, Rectangle.Round(plusR), pRad, dark ? Tok.Alpha(Color.White, 0.16f * alpha) : Tok.Alpha(Tok.H("#0F172A"), 0.08f * alpha));

            using (StringFormat sfC = MakeSf(StringAlignment.Center))
            {
                using (SolidBrush b1 = new SolidBrush(Color.FromArgb((int)((curVal > it.MinVal ? 245 : 95) * alpha), Tok.P.TextPrimary)))
                    g.DrawString("−", Tok.FBodyStrong, b1, minusR, sfC);
                using (SolidBrush b2 = new SolidBrush(Color.FromArgb((int)(255 * alpha), Tok.P.TextPrimary)))
                    g.DrawString(curVal.ToString(), Tok.FBodyStrong, b2, valR, sfC);
                using (SolidBrush b3 = new SolidBrush(Color.FromArgb((int)((curVal < it.MaxVal ? 245 : 95) * alpha), Tok.P.TextPrimary)))
                    g.DrawString("+", Tok.FBodyStrong, b3, plusR, sfC);
            }
        }

        private void PaintSwatchRow(Graphics g, GlassMenuItem it, RectangleF r, float alpha, bool dark)
        {
            if (it.Swatches == null || it.Swatches.Length == 0) return;
            string activeHex = it.GetActiveSwatch != null ? (it.GetActiveSwatch() ?? "") : "";
            int n = it.Swatches.Length;
            float padX = Tok.Pf(14f);
            float availW = r.Width - padX * 2f;
            float cellW = availW / n;
            float dotD = Math.Min(Tok.Pf(22f), cellW - Tok.Pf(5f));

            for (int i = 0; i < n; i++)
            {
                float cx = r.X + padX + cellW * (i + 0.5f);
                float cy = r.Y + r.Height * 0.5f;
                bool active = string.Equals(it.Swatches[i], activeHex, StringComparison.OrdinalIgnoreCase);
                bool hot = (it.HoverSubPart == i);
                float d = dotD + (hot ? Tok.Pf(2.5f) : 0f);
                RectangleF dr = new RectangleF(cx - d * 0.5f, cy - d * 0.5f, d, d);
                Color col = Tok.ParseHexColor(it.Swatches[i], Tok.H("#1E3A5F"));

                // 柔影
                using (SolidBrush sh = new SolidBrush(Tok.Alpha(Color.Black, (dark ? 0.35f : 0.16f) * alpha)))
                    g.FillEllipse(sh, dr.X, dr.Y + Tok.Pf(1.5f), dr.Width, dr.Height);

                // 色珠本体
                using (SolidBrush br = new SolidBrush(Tok.Alpha(col, alpha)))
                    g.FillEllipse(br, dr);

                // 玻璃球面高光弧
                RectangleF glint = new RectangleF(dr.X + dr.Width * 0.16f, dr.Y + dr.Height * 0.10f, dr.Width * 0.68f, dr.Height * 0.42f);
                using (LinearGradientBrush gb = new LinearGradientBrush(
                    new PointF(glint.X, glint.Y), new PointF(glint.X, glint.Bottom),
                    Tok.Alpha(Color.White, 0.52f * alpha), Tok.Alpha(Color.White, 0f)))
                    g.FillEllipse(gb, glint);

                // 外圈描边与选中光环
                using (Pen border = new Pen(Tok.Alpha(Color.White, (dark ? 0.38f : 0.80f) * alpha), 1f))
                    g.DrawEllipse(border, dr);

                if (active)
                {
                    RectangleF ringR = RectangleF.Inflate(dr, Tok.Pf(3f), Tok.Pf(3f));
                    using (Pen ap = new Pen(Tok.Alpha(Tok.P.AccentRing, 0.95f * alpha), Tok.Pf(1.8f)))
                        g.DrawEllipse(ap, ringR);
                }
            }
        }

        private RectangleF SliderTrackRect(GlassMenuItem it)
        {
            float padX = Tok.Pf(18f);
            float trH = Tok.Pf(6f);
            return new RectangleF(it.Rect.X + padX, it.Rect.Bottom - Tok.Pf(16f), Math.Max(20f, it.Rect.Width - padX * 2f), trH);
        }

        private static bool IsHighlightable(GlassMenuItem it)
        {
            return it.Kind == GlassMenuItemKind.SubMenu
                || it.Kind == GlassMenuItemKind.Action
                || it.Kind == GlassMenuItemKind.Radio
                || it.Kind == GlassMenuItemKind.Toggle;
        }

        private static StringFormat MakeSf(StringAlignment align)
        {
            StringFormat sf = new StringFormat(StringFormatFlags.NoWrap);
            sf.Alignment = align;
            sf.LineAlignment = StringAlignment.Center;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            return sf;
        }

        private static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }

        // ---- 鼠标与键盘交互 ----
        private int HitRow(Point pt)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                GlassMenuItem it = _items[i];
                if (it.Kind == GlassMenuItemKind.Header || it.Kind == GlassMenuItemKind.Separator) continue;
                if (it.Rect.Contains(pt)) return i;
            }
            return -1;
        }

        private int HitStepperPart(GlassMenuItem it, Point pt)
        {
            float padX = Tok.Pf(14f);
            float pillW = Tok.Pf(92f);
            float pillH = Tok.Pf(26f);
            RectangleF pillF = new RectangleF(it.Rect.Right - padX - pillW, it.Rect.Y + (it.Rect.Height - pillH) * 0.5f, pillW, pillH);
            if (!pillF.Contains(pt)) return 0;
            float btnW = pillW / 3f;
            if (pt.X < pillF.X + btnW) return 1;
            if (pt.X >= pillF.X + btnW * 2f) return 2;
            return 0;
        }

        private int HitSwatchIndex(GlassMenuItem it, Point pt)
        {
            if (it.Swatches == null || it.Swatches.Length == 0 || !it.Rect.Contains(pt)) return -1;
            float padX = Tok.Pf(14f);
            float cellW = (it.Rect.Width - padX * 2f) / it.Swatches.Length;
            int idx = (int)((pt.X - (it.Rect.X + padX)) / cellW);
            return (idx >= 0 && idx < it.Swatches.Length) ? idx : -1;
        }

        private void UpdateSliderFromX(GlassMenuItem it, int mouseX)
        {
            RectangleF tr = SliderTrackRect(it);
            float t = Clamp01((mouseX - tr.X) / Math.Max(1f, tr.Width));
            int v = it.MinVal + (int)Math.Round(t * (it.MaxVal - it.MinVal));
            if (v < it.MinVal) v = it.MinVal;
            if (v > it.MaxVal) v = it.MaxVal;
            if (it.GetInt == null || it.GetInt() != v)
            {
                if (it.SetInt != null) it.SetInt(v);
                _dirty = true;
                RenderAndPush();
            }
        }

        private void SetHover(int idx)
        {
            if (idx != _hoverIdx)
            {
                bool wasNone = (_hoverIdx < 0 || !IsHighlightable(_items[_hoverIdx]));
                _hoverIdx = idx;
                if (_hoverIdx >= 0 && IsHighlightable(_items[_hoverIdx]))
                {
                    Rectangle r = _items[_hoverIdx].Rect;
                    if (!_pillInit || wasNone)
                    {
                        _pillY.Jump(r.Y);
                        _pillH.Jump(r.Height);
                        _pillInit = true;
                    }
                    else
                    {
                        _pillY.To(r.Y, true);
                        _pillH.To(r.Height, true);
                    }
                    _pillAlpha.To(1f, 95, Ease.Pop);
                }
                else
                {
                    _pillAlpha.To(0f, 120, Ease.Standard);
                }

                // 一级菜单悬停分类项时：延迟 85ms 展开对应二级菜单（避免斜向移入时闪切）
                if (!_isSub)
                {
                    if (_hoverIdx >= 0 && _items[_hoverIdx].Kind == GlassMenuItemKind.SubMenu)
                    {
                        if (_hoverIdx != _activeSubIdx) StartHoverIntent(_hoverIdx);
                        else StopHoverIntent();
                    }
                    else
                    {
                        StopHoverIntent();
                        if (_hoverIdx >= 0 && _items[_hoverIdx].Kind != GlassMenuItemKind.SubMenu && _activeSubIdx >= 0)
                            _ownerMenu.CloseSubMenu();
                    }
                }
                _dirty = true;
                RenderAndPush();
            }
        }

        private void StartHoverIntent(int idx)
        {
            _pendingSubIdx = idx;
            if (_hoverIntentTimer == null)
            {
                _hoverIntentTimer = new System.Windows.Forms.Timer();
                _hoverIntentTimer.Interval = 85;
                _hoverIntentTimer.Tick += delegate
                {
                    _hoverIntentTimer.Stop();
                    if (!_closing && Visible && _pendingSubIdx >= 0 && _pendingSubIdx == _hoverIdx)
                        _ownerMenu.OpenSubMenuFor(_pendingSubIdx);
                };
            }
            _hoverIntentTimer.Stop();
            _hoverIntentTimer.Start();
        }

        private void StopHoverIntent()
        {
            _pendingSubIdx = -1;
            if (_hoverIntentTimer != null) _hoverIntentTimer.Stop();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_closing) return;

            if (_dragSliderIdx >= 0 && _dragSliderIdx < _items.Count)
            {
                UpdateSliderFromX(_items[_dragSliderIdx], e.X);
                return;
            }

            int idx = HitRow(e.Location);
            bool needPaint = false;
            for (int i = 0; i < _items.Count; i++)
            {
                GlassMenuItem it = _items[i];
                if (it.Kind == GlassMenuItemKind.Stepper)
                {
                    int sp = (i == idx) ? HitStepperPart(it, e.Location) : 0;
                    if (it.HoverSubPart != sp) { it.HoverSubPart = sp; needPaint = true; }
                }
                else if (it.Kind == GlassMenuItemKind.Swatches)
                {
                    int sw = (i == idx) ? HitSwatchIndex(it, e.Location) : -1;
                    if (it.HoverSubPart != sw) { it.HoverSubPart = sw; needPaint = true; }
                }
            }
            SetHover(idx);
            Cursor = (idx >= 0) ? Cursors.Hand : Cursors.Default;
            if (needPaint) { _dirty = true; RenderAndPush(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_dragSliderIdx >= 0) return;
            StopHoverIntent();
            for (int i = 0; i < _items.Count; i++) _items[i].HoverSubPart = -1;
            SetHover(-1);
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _closing) return;
            int idx = HitRow(e.Location);
            if (idx < 0) return;
            GlassMenuItem it = _items[idx];

            if (it.Kind == GlassMenuItemKind.Slider)
            {
                _dragSliderIdx = idx;
                Capture = true;
                it.SliderOpen.To(1f, true);
                UpdateSliderFromX(it, e.X);
                return;
            }

            if (it.Kind == GlassMenuItemKind.SubMenu)
            {
                StopHoverIntent();
                _ownerMenu.OpenSubMenuFor(idx);
                return;
            }

            if (it.Kind == GlassMenuItemKind.Toggle)
            {
                bool next = !(it.GetBool != null && it.GetBool());
                it.ToggleSpring.To(next ? 1f : 0f, true);
                if (it.SetBool != null) it.SetBool(next);
                _dirty = true;
                RenderAndPush();
                return;
            }

            if (it.Kind == GlassMenuItemKind.Radio)
            {
                if (it.OnClick != null) it.OnClick();
                _dirty = true;
                RenderAndPush();
                return;
            }

            if (it.Kind == GlassMenuItemKind.Stepper)
            {
                int part = HitStepperPart(it, e.Location);
                if (part == 1 || part == 2)
                {
                    int cur = it.GetInt != null ? it.GetInt() : it.MinVal;
                    int next = part == 1 ? Math.Max(it.MinVal, cur - it.StepVal) : Math.Min(it.MaxVal, cur + it.StepVal);
                    if (next != cur && it.SetInt != null) it.SetInt(next);
                    _dirty = true;
                    RenderAndPush();
                }
                return;
            }

            if (it.Kind == GlassMenuItemKind.Swatches)
            {
                int sw = HitSwatchIndex(it, e.Location);
                if (sw >= 0 && it.Swatches != null && sw < it.Swatches.Length && it.OnSwatchClick != null)
                {
                    it.OnSwatchClick(it.Swatches[sw]);
                    _dirty = true;
                    RenderAndPush();
                }
                return;
            }

            if (it.Kind == GlassMenuItemKind.Action)
            {
                Action act = it.OnClick;
                if (it.CloseOnClick)
                    _ownerMenu.CloseAndInvoke(act);
                else if (act != null)
                {
                    act();
                    _dirty = true;
                    RenderAndPush();
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragSliderIdx >= 0 && _dragSliderIdx < _items.Count)
            {
                _items[_dragSliderIdx].SliderOpen.To(0f, true);
                _dragSliderIdx = -1;
                Capture = false;
                _dirty = true;
                RenderAndPush();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_closing) return;
            if (e.KeyCode == Keys.Escape)
            {
                _ownerMenu.CloseAnimated();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Down)
            {
                MoveKeyboardHover(1);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Up)
            {
                MoveKeyboardHover(-1);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Right && !_isSub && _hoverIdx >= 0 && _items[_hoverIdx].Kind == GlassMenuItemKind.SubMenu)
            {
                _ownerMenu.OpenSubMenuFor(_hoverIdx);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Left && !_isSub && _activeSubIdx >= 0)
            {
                _ownerMenu.CloseSubMenu();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter && _hoverIdx >= 0 && _hoverIdx < _items.Count)
            {
                GlassMenuItem it = _items[_hoverIdx];
                if (it.Kind == GlassMenuItemKind.SubMenu) _ownerMenu.OpenSubMenuFor(_hoverIdx);
                else if (it.Kind == GlassMenuItemKind.Action)
                {
                    if (it.CloseOnClick) _ownerMenu.CloseAndInvoke(it.OnClick);
                    else if (it.OnClick != null) it.OnClick();
                }
                e.Handled = true;
            }
        }

        private void MoveKeyboardHover(int dir)
        {
            int n = _items.Count;
            if (n == 0) return;
            int cur = _hoverIdx;
            for (int step = 0; step < n; step++)
            {
                cur = (cur + dir + n) % n;
                if (IsHighlightable(_items[cur])) { SetHover(cur); return; }
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!_closing) _ownerMenu.OnSheetDeactivated();
        }

        private void DisposeCardCache()
        {
            if (_settledCardBmp != null) { try { _settledCardBmp.Dispose(); } catch { } _settledCardBmp = null; }
        }

        private void DisposeBackdrop()
        {
            if (_blurredBg != null) { try { _blurredBg.Dispose(); } catch { } _blurredBg = null; }
        }

        private void DisposeDibSurface()
        {
            if (_frameBmp != null) { try { _frameBmp.Dispose(); } catch { } _frameBmp = null; }
            if (_dibDc != IntPtr.Zero)
            {
                if (_dibOld != IntPtr.Zero) { try { SelectObject(_dibDc, _dibOld); } catch { } _dibOld = IntPtr.Zero; }
                if (_dibBmp != IntPtr.Zero) { try { DeleteObject(_dibBmp); } catch { } _dibBmp = IntPtr.Zero; }
                try { DeleteDC(_dibDc); } catch { }
                _dibDc = IntPtr.Zero;
            }
            _dibBits = IntPtr.Zero;
            _dibW = 0;
            _dibH = 0;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_fxRegistered) { Fx.Unregister(this); _fxRegistered = false; }
            if (_hoverIntentTimer != null) { try { _hoverIntentTimer.Stop(); _hoverIntentTimer.Dispose(); } catch { } _hoverIntentTimer = null; }
            DisposeCardCache();
            DisposeBackdrop();
            DisposeDibSurface();
            base.OnFormClosed(e);
        }
    }

    // --------------------------------------------------------- 二级液态设置菜单控制器 ---
    internal sealed class GlassSettingsMenu : IDisposable
    {
        private static readonly string[] BgSwatches = {
            "#0F172A", "#1E3A5F", "#2D1F4B", "#153B34",
            "#3A2328", "#DCEBFF", "#EAE2F8", "#F5EFE6"
        };

        private readonly Config _cfg;
        private readonly MainForm _main;
        private GlassMenuSheet _level1;
        private GlassMenuSheet _level2;
        private List<GlassMenuItem> _rootItems;
        private bool _modalDialogOpen;
        private bool _suppressDeactivate;
        private int _lastClosedTick;

        public GlassSettingsMenu(Config cfg, MainForm main)
        {
            _cfg = cfg;
            _main = main;
        }

        public bool IsOpen
        {
            get { return _level1 != null && !_level1.IsDisposed && _level1.Visible && !_level1.IsClosing; }
        }

        public bool WasJustClosed
        {
            get { return unchecked(Environment.TickCount - _lastClosedTick) < 220; }
        }

        public bool ContainsWindowFocus()
        {
            if (_modalDialogOpen) return true;
            if (_level1 != null && !_level1.IsDisposed && _level1.Visible && _level1.ContainsFocus) return true;
            if (_level2 != null && !_level2.IsDisposed && _level2.Visible && _level2.ContainsFocus) return true;
            return false;
        }

        public void ShowUnder(Rectangle screenAnchor)
        {
            EnsureSheets();
            _rootItems = BuildLevel1Items();
            _level1.SetItems(_rootItems, Tok.Px(232));
            _level1.ActiveSubIndex = -1;
            if (_level2 != null && !_level2.IsDisposed && _level2.Visible) _level2.CloseImmediate();

            float op = Tok.G.Opaque ? 1f : (float)Math.Max(0.84, Math.Min(1.0, _cfg.WindowOpacity / 100.0));
            _level1.ShowDownFromAnchor(_main.ActiveHostForm, screenAnchor, op);
        }

        public void CloseAnimated()
        {
            _lastClosedTick = Environment.TickCount;
            if (_level2 != null && !_level2.IsDisposed && _level2.Visible) _level2.CloseAnimated();
            if (_level1 != null && !_level1.IsDisposed && _level1.Visible)
            {
                _level1.ActiveSubIndex = -1;
                _level1.CloseAnimated();
            }
        }

        public void CloseImmediate()
        {
            _lastClosedTick = Environment.TickCount;
            if (_level2 != null && !_level2.IsDisposed && _level2.Visible) _level2.CloseImmediate();
            if (_level1 != null && !_level1.IsDisposed && _level1.Visible)
            {
                _level1.ActiveSubIndex = -1;
                _level1.CloseImmediate();
            }
        }

        public void CloseSubMenu()
        {
            if (_level1 != null && !_level1.IsDisposed) _level1.ActiveSubIndex = -1;
            if (_level2 != null && !_level2.IsDisposed && _level2.Visible) _level2.CloseAnimated();
        }

        public void OpenSubMenuFor(int rootIdx)
        {
            if (_rootItems == null || rootIdx < 0 || rootIdx >= _rootItems.Count) return;
            GlassMenuItem cat = _rootItems[rootIdx];
            if (cat.Kind != GlassMenuItemKind.SubMenu || cat.BuildSubItems == null) return;
            EnsureSheets();
            if (_level1 == null || _level1.IsDisposed || !_level1.Visible) return;

            _level1.ActiveSubIndex = rootIdx;
            List<GlassMenuItem> subItems = cat.BuildSubItems();
            int subW = (cat.SubKey == "bg" || cat.SubKey == "grid" || cat.SubKey == "appearance") ? Tok.Px(264) : Tok.Px(252);
            _level2.SetItems(subItems, subW);
            float op = Tok.G.Opaque ? 1f : (float)Math.Max(0.84, Math.Min(1.0, _cfg.WindowOpacity / 100.0));
            _level2.ShowBesideParentRow(_main.ActiveHostForm, _level1.CardScreenRect, _level1.ItemScreenRect(rootIdx), op);
        }

        public void CloseAndInvoke(Action act)
        {
            CloseAnimated();
            if (act == null) return;
            Form host = _main.ActiveHostForm;
            if (host != null && !host.IsDisposed && host.IsHandleCreated)
                host.BeginInvoke((MethodInvoker)delegate { act(); });
            else
                act();
        }

        public void OnSheetDeactivated()
        {
            if (_modalDialogOpen || _suppressDeactivate) return;
            if (_level1 == null || _level1.IsDisposed || !_level1.IsHandleCreated) return;
            try
            {
                _level1.BeginInvoke((MethodInvoker)delegate
                {
                    if (_modalDialogOpen || _suppressDeactivate) return;
                    if (!ContainsWindowFocus()) CloseAnimated();
                });
            }
            catch { }
        }

        public void OnThemeChanged()
        {
            if (_level1 != null && !_level1.IsDisposed) _level1.RefreshTheme(true);
            if (_level2 != null && !_level2.IsDisposed) _level2.RefreshTheme(true);
        }

        public void SyncAllValues()
        {
            if (_level1 != null && !_level1.IsDisposed) _level1.SyncValuesFromConfig();
            if (_level2 != null && !_level2.IsDisposed) _level2.SyncValuesFromConfig();
        }

        // ---- 离线渲染接口（用于预览截图校验） ----
        public Bitmap RenderPreviewComposite(Bitmap sceneBg, int openSubIdx)
        {
            EnsureSheets();
            _rootItems = BuildLevel1Items();
            int w1 = Tok.Px(232);
            _level1.SetItems(_rootItems, w1);
            _level1.ActiveSubIndex = openSubIdx;

            List<GlassMenuItem> subItems = (openSubIdx >= 0 && openSubIdx < _rootItems.Count && _rootItems[openSubIdx].BuildSubItems != null)
                ? _rootItems[openSubIdx].BuildSubItems() : null;
            int w2 = Tok.Px(264);
            if (subItems != null) _level2.SetItems(subItems, w2);

            int totalW = sceneBg != null ? sceneBg.Width : Tok.Px(640);
            int totalH = sceneBg != null ? sceneBg.Height : Tok.Px(480);
            Bitmap outBmp = new Bitmap(totalW, totalH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(outBmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (sceneBg != null) g.DrawImageUnscaled(sceneBg, 0, 0);
                else g.Clear(Tok.P.CanvasBg);

                int p1X = Tok.Px(24);
                int p1Y = Tok.Px(24);
                using (Bitmap crop1 = CropSafe(sceneBg, p1X, p1Y, _level1.Width, _level1.Height))
                using (Bitmap snap1 = _level1.RenderOfflineSnapshot(crop1))
                    g.DrawImageUnscaled(snap1, p1X, p1Y);

                if (subItems != null)
                {
                    int p2X = p1X + _level1.Width - Tok.Px(34);
                    int p2Y = p1Y + Tok.Px(4) + openSubIdx * Tok.Px(38);
                    using (Bitmap crop2 = CropSafe(sceneBg, p2X, p2Y, _level2.Width, _level2.Height))
                    using (Bitmap snap2 = _level2.RenderOfflineSnapshot(crop2))
                        g.DrawImageUnscaled(snap2, p2X, p2Y);
                }
            }
            return outBmp;
        }

        private static Bitmap CropSafe(Bitmap src, int x, int y, int w, int h)
        {
            if (src == null || w <= 0 || h <= 0) return null;
            Bitmap dst = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.Clear(Tok.P.CanvasBg);
                g.DrawImage(src, new Rectangle(0, 0, w, h), new Rectangle(x, y, w, h), GraphicsUnit.Pixel);
            }
            return dst;
        }

        private void EnsureSheets()
        {
            if (_level1 == null || _level1.IsDisposed) _level1 = new GlassMenuSheet(this, false);
            if (_level2 == null || _level2.IsDisposed) _level2 = new GlassMenuSheet(this, true);
        }

        // ---- 菜单内容定义（一级 5 大分类 + 快捷入口；二级完整液态玻璃控件） ----
        private List<GlassMenuItem> BuildLevel1Items()
        {
            List<GlassMenuItem> list = new List<GlassMenuItem>();
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.SubMenu,
                SubKey = "appearance",
                Glyph = "\uE790",
                Label = "外观与主题",
                BuildSubItems = BuildSubAppearance
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.SubMenu,
                SubKey = "bg",
                Glyph = "\uEB9F",
                Label = "背景与模糊",
                BuildSubItems = BuildSubBackground
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.SubMenu,
                SubKey = "grid",
                Glyph = "\uE80A",
                Label = "图标与网格",
                BuildSubItems = BuildSubGrid
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.SubMenu,
                SubKey = "general",
                Glyph = "\uE7E8",
                Label = "启动与窗口",
                BuildSubItems = BuildSubGeneral
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.SubMenu,
                SubKey = "data",
                Glyph = "\uE838",
                Label = "目录与数据",
                BuildSubItems = BuildSubData
            });
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Separator });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Action,
                Glyph = "\uE713",
                Label = "完整设置窗口…",
                CloseOnClick = true,
                OnClick = delegate { _main.ShowFullSettings(); }
            });
            return list;
        }

        private List<GlassMenuItem> BuildSubAppearance()
        {
            List<GlassMenuItem> list = new List<GlassMenuItem>();
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Header, Label = "主题模式" });
            list.Add(MakeRadio("跟随系统", delegate { return _cfg.Appearance == Appearance.Auto; }, delegate { SetAppearance(Appearance.Auto); }));
            list.Add(MakeRadio("浅色模式", delegate { return _cfg.Appearance == Appearance.Light; }, delegate { SetAppearance(Appearance.Light); }));
            list.Add(MakeRadio("深色模式", delegate { return _cfg.Appearance == Appearance.Dark; }, delegate { SetAppearance(Appearance.Dark); }));
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Separator });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Slider,
                Label = "窗口不透明度",
                MinVal = 75,
                MaxVal = 100,
                GetInt = delegate { return Math.Max(75, Math.Min(100, _cfg.WindowOpacity)); },
                FormatInt = delegate(int v) { return v + "%"; },
                SetInt = delegate(int v)
                {
                    _cfg.WindowOpacity = v;
                    _main.ApplyWindowOpacity();
                    _main.ScheduleSave();
                }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Glyph = "\uE81E",
                Label = "隐藏背景（桌面悬浮）",
                GetBool = delegate { return _cfg.HideBackground; },
                SetBool = delegate(bool v)
                {
                    _suppressDeactivate = true;
                    try { _main.SetHideBackground(v, true); }
                    finally { _suppressDeactivate = false; }
                    if (_level1 != null && !_level1.IsDisposed && _level1.Visible)
                    {
                        _level1.Owner = _main.ActiveHostForm;
                        if (_level2 != null && !_level2.IsDisposed && _level2.Visible) _level2.Owner = _main.ActiveHostForm;
                        Native.SetForegroundWindow(_level1.Handle);
                        _level1.Activate();
                    }
                }
            });
            return list;
        }

        private List<GlassMenuItem> BuildSubBackground()
        {
            List<GlassMenuItem> list = new List<GlassMenuItem>();
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Header, Label = "背景样式" });
            list.Add(MakeRadio("默认液态渐变", delegate { return _cfg.BgMode == 0; }, delegate { _cfg.BgMode = 0; ApplyBgLive(); }));
            list.Add(MakeRadio("自定义纯色", delegate { return _cfg.BgMode == 1; }, delegate { _cfg.BgMode = 1; ApplyBgLive(); }));
            list.Add(MakeRadio("自定义图片", delegate { return _cfg.BgMode == 2; }, delegate { _cfg.BgMode = 2; ApplyBgLive(); }));
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Swatches,
                Swatches = BgSwatches,
                GetActiveSwatch = delegate { return _cfg.BgMode == 1 ? _cfg.BgColor : ""; },
                OnSwatchClick = delegate(string hex)
                {
                    _cfg.BgMode = 1;
                    _cfg.BgColor = hex;
                    ApplyBgLive();
                }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Action,
                Glyph = "\uE790",
                Label = "调色盘选色…",
                CloseOnClick = false,
                OnClick = PickColorFromMenu
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Action,
                Glyph = "\uEB9F",
                Label = "选择背景图片…",
                CloseOnClick = false,
                OnClick = PickImageFromMenu
            });
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Separator });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Label = "背景高斯模糊",
                GetBool = delegate { return _cfg.BgBlur; },
                SetBool = delegate(bool v) { _cfg.BgBlur = v; ApplyBgLive(); }
            });
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Header, Label = "模糊强度" });
            list.Add(MakeRadio("柔和", delegate { return _cfg.BgBlurLevel == 0; }, delegate { _cfg.BgBlurLevel = 0; _cfg.BgBlur = true; ApplyBgLive(); }));
            list.Add(MakeRadio("标准", delegate { return _cfg.BgBlurLevel == 1; }, delegate { _cfg.BgBlurLevel = 1; _cfg.BgBlur = true; ApplyBgLive(); }));
            list.Add(MakeRadio("浓雾", delegate { return _cfg.BgBlurLevel == 2; }, delegate { _cfg.BgBlurLevel = 2; _cfg.BgBlur = true; ApplyBgLive(); }));
            return list;
        }

        private List<GlassMenuItem> BuildSubGrid()
        {
            List<GlassMenuItem> list = new List<GlassMenuItem>();
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Slider,
                Label = "图标大小",
                MinVal = Config.IconSizeMin,
                MaxVal = Config.IconSizeMax,
                GetInt = delegate { return Math.Max(Config.IconSizeMin, Math.Min(Config.IconSizeMax, _cfg.IconSize)); },
                FormatInt = delegate(int v) { return v + " px"; },
                SetInt = delegate(int v)
                {
                    _cfg.IconSize = v;
                    _main.ApplyIconSizeFromConfigFast();
                    _main.ScheduleSave();
                }
            });
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Header, Label = "网格间距" });
            list.Add(MakeRadio("紧凑", delegate { return _cfg.Gap <= 10; }, delegate { _cfg.Gap = 8; _main.ApplyLayoutFromConfig(); }));
            list.Add(MakeRadio("标准", delegate { return _cfg.Gap > 10 && _cfg.Gap <= 18; }, delegate { _cfg.Gap = 14; _main.ApplyLayoutFromConfig(); }));
            list.Add(MakeRadio("宽松", delegate { return _cfg.Gap > 18; }, delegate { _cfg.Gap = 22; _main.ApplyLayoutFromConfig(); }));
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Separator });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Label = "固定每行列数",
                GetBool = delegate { return !_cfg.LayoutAuto; },
                SetBool = delegate(bool v) { _cfg.LayoutAuto = !v; _main.ApplyLayoutFromConfig(); }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Stepper,
                Label = "固定列数",
                MinVal = 1,
                MaxVal = 20,
                StepVal = 1,
                GetInt = delegate { return Math.Max(1, Math.Min(20, _cfg.Columns)); },
                SetInt = delegate(int v) { _cfg.Columns = v; _cfg.LayoutAuto = false; _main.ApplyLayoutFromConfig(); SyncAllValues(); }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Label = "显示图标名称",
                GetBool = delegate { return _cfg.ShowLabels; },
                SetBool = delegate(bool v) { _cfg.ShowLabels = v; _main.ApplyLayoutFromConfig(); }
            });
            return list;
        }

        private List<GlassMenuItem> BuildSubGeneral()
        {
            List<GlassMenuItem> list = new List<GlassMenuItem>();
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Label = "启动后自动退出",
                GetBool = delegate { return _cfg.ExitAfterLaunch; },
                SetBool = delegate(bool v) { _main.SetExitAfterLaunch(v, false); }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Label = "关闭窗口直接退出",
                GetBool = delegate { return _cfg.CloseToExit; },
                SetBool = delegate(bool v) { _cfg.CloseToExit = v; _main.SaveNow(); }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Label = "开机静默自启",
                GetBool = delegate { return MainForm.AutostartEnabled(); },
                SetBool = delegate(bool v) { MainForm.ToggleAutostart(); SyncAllValues(); }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Label = "自动收录新装软件",
                GetBool = delegate { return _cfg.AutoImportNewApps; },
                SetBool = delegate(bool v) { _cfg.AutoImportNewApps = v; _main.SaveNow(); _main.RestartWatcher(); }
            });
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Separator });
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Header, Label = "窗口尺寸预设" });
            list.Add(MakeRadio("小巧 800×560", delegate { return IsPresetSize(800, 560); }, delegate { _main.ApplyWindowSize(Tok.Px(800), Tok.Px(560)); }));
            list.Add(MakeRadio("标准 980×720", delegate { return IsPresetSize(980, 720); }, delegate { _main.ApplyWindowSize(Tok.Px(980), Tok.Px(720)); }));
            list.Add(MakeRadio("宽屏 1180×760", delegate { return IsPresetSize(1180, 760); }, delegate { _main.ApplyWindowSize(Tok.Px(1180), Tok.Px(760)); }));
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Toggle,
                Label = "固定窗口大小",
                GetBool = delegate { return _cfg.WinLock; },
                SetBool = delegate(bool v) { _main.SetWindowLocked(v); }
            });
            return list;
        }

        private List<GlassMenuItem> BuildSubData()
        {
            List<GlassMenuItem> list = new List<GlassMenuItem>();
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Action,
                Glyph = "\uE838",
                Label = "打开扫描目录",
                CloseOnClick = true,
                OnClick = delegate { _main.OpenFolder(); }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Action,
                Glyph = "\uE72C",
                Label = "重新扫描列表",
                Hint = "F5",
                CloseOnClick = true,
                OnClick = delegate { _main.ReloadItems(); }
            });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Action,
                Glyph = "\uE896",
                Label = "立即整合本机软件",
                CloseOnClick = true,
                OnClick = delegate
                {
                    int added = AutoWatch.ScanSystemShortcuts(_cfg, true);
                    if (added > 0) _main.ReloadItems();
                    _main.ShowToastMessage(added > 0 ? "已整合 " + added + " 个本机软件" : "本机桌面与开始菜单暂无新软件");
                }
            });
            list.Add(new GlassMenuItem { Kind = GlassMenuItemKind.Separator });
            list.Add(new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Action,
                Glyph = "\uE713",
                Label = "热键 / 路径 / 导入导出…",
                CloseOnClick = true,
                OnClick = delegate { _main.ShowFullSettings(); }
            });
            return list;
        }

        private static GlassMenuItem MakeRadio(string label, Func<bool> getSel, Action onClick)
        {
            return new GlassMenuItem
            {
                Kind = GlassMenuItemKind.Radio,
                Label = label,
                GetBool = getSel,
                OnClick = onClick,
                CloseOnClick = false
            };
        }

        private bool IsPresetSize(int w, int h)
        {
            int cw = (int)Math.Round(_main.CurrentClientSize.Width / Tok.Dpi);
            int ch = (int)Math.Round(_main.CurrentClientSize.Height / Tok.Dpi);
            return Math.Abs(cw - w) <= 28 && Math.Abs(ch - h) <= 28;
        }

        private void SetAppearance(Appearance app)
        {
            _cfg.Appearance = app;
            _main.ScheduleSave();
            _main.ApplyThemeFromConfigSmooth();
            OnThemeChanged();
        }

        private void ApplyBgLive()
        {
            _main.SaveNow();
            _main.ApplyBackdropFromConfig();
            OnThemeChanged();
            SyncAllValues();
        }

        private void PickColorFromMenu()
        {
            _modalDialogOpen = true;
            try
            {
                using (ColorDialog d = new ColorDialog())
                {
                    d.FullOpen = true;
                    d.AnyColor = true;
                    d.Color = Tok.ParseHexColor(_cfg.BgColor, Tok.BgColorValue);
                    if (d.ShowDialog(_level1 != null && !_level1.IsDisposed ? (IWin32Window)_level1 : _main.ActiveHostForm) == DialogResult.OK)
                    {
                        _cfg.BgMode = 1;
                        _cfg.BgColor = Tok.FormatHexColor(d.Color);
                        ApplyBgLive();
                    }
                }
            }
            finally
            {
                _modalDialogOpen = false;
                if (_level1 != null && !_level1.IsDisposed && _level1.Visible)
                {
                    Native.SetForegroundWindow(_level1.Handle);
                    _level1.Activate();
                }
            }
        }

        private void PickImageFromMenu()
        {
            _modalDialogOpen = true;
            try
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Title = "选择背景图片";
                    d.Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|所有文件 (*.*)|*.*";
                    if (d.ShowDialog(_level1 != null && !_level1.IsDisposed ? (IWin32Window)_level1 : _main.ActiveHostForm) == DialogResult.OK)
                    {
                        _cfg.BgMode = 2;
                        _cfg.BgImagePath = d.FileName;
                        ApplyBgLive();
                    }
                }
            }
            finally
            {
                _modalDialogOpen = false;
                if (_level1 != null && !_level1.IsDisposed && _level1.Visible)
                {
                    Native.SetForegroundWindow(_level1.Handle);
                    _level1.Activate();
                }
            }
        }

        public void Dispose()
        {
            if (_level2 != null && !_level2.IsDisposed) { try { _level2.Close(); _level2.Dispose(); } catch { } }
            if (_level1 != null && !_level1.IsDisposed) { try { _level1.Close(); _level1.Dispose(); } catch { } }
            _level2 = null;
            _level1 = null;
        }
    }
}
