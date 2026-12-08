// ============================================================================
//  Controls.cs —— Apple Liquid Glass 自绘控件库
//  * 全控件共享窗体氛围底图切片绘制（PaintBackdropSlice），消除不透明补丁
//  * 二阶阻尼弹簧 Spring + 点击玻璃涟漪 Ripple + 光标跟随折射扫光
//  * 包含：PButton / PDock（滑动高光胶囊）/ PInput（Spotlight 胶囊搜索）/
//          PCheck（Apple 弹性拉伸开关）/ PSegmented（弹簧分段控制器）/
//          PRadio / PRadioGroup / PSlider / PStepper / GlassBar
// ============================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace QuickLaunch
{
    // ---------------------------------------------------------------- 基类 ---
    internal abstract class PFxControl : Control, IFxTick
    {
        public Color Backdrop = Color.Empty;   // 独立弹窗/非切片模式下的父容器底色
        public bool UseBackdropSlice = false;  // true = 直接切片绘制主窗体流动液态玻璃背景
        public Func<Graphics, Control, bool> CustomBg; // 自定义背景切片回调（供液态玻璃设置卡片使用）
        private Bitmap _sceneBmp;

        protected PFxControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Tok.FBody;
            Fx.Register(this);
        }

        protected Color Back
        {
            get { return Backdrop.IsEmpty ? Tok.P.Surface : Backdrop; }
        }

        protected void PaintControlBg(Graphics g)
        {
            if (CustomBg != null && CustomBg(g, this)) return;
            if (UseBackdropSlice && Tok.PaintBackdropSlice(g, this)) return;
            g.Clear(Back);
        }

        protected Bitmap EnsureSceneBmp(int w, int h)
        {
            if (w <= 0 || h <= 0) return null;
            if (_sceneBmp != null && _sceneBmp.Width == w && _sceneBmp.Height == h) return _sceneBmp;
            if (_sceneBmp != null) { try { _sceneBmp.Dispose(); } catch { } }
            _sceneBmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            return _sceneBmp;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            PaintControlBg(e.Graphics);
        }

        public virtual bool FxStep(long now) { return false; }
        public virtual void ApplyTheme() { Font = Tok.FBody; Invalidate(ClientRectangle); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Fx.Unregister(this);
                if (_sceneBmp != null) { try { _sceneBmp.Dispose(); } catch { } _sceneBmp = null; }
            }
            base.Dispose(disposing);
        }

        protected void PaintFocusRing(Graphics g, Rectangle r, int radius, bool squircle, float alpha)
        {
            // 已按需求移除按钮/控件周围的蓝色焦点选中框，保持液态玻璃纯粹通透外观
        }
    }

    // ---------------------------------------------------------------- 按钮 ---
    internal enum BtnKind { Primary, Secondary, Ghost }

    internal sealed class PButton : PFxControl
    {
        private readonly Anim _hover = new Anim(0f);
        private readonly Spring _scale = new Spring(1f, 430f, 25f);
        private readonly Spring _lift = new Spring(0f, 360f, 24f);
        private readonly Spring _pullX = new Spring(0f, 340f, 22f);
        private readonly Spring _pullY = new Spring(0f, 340f, 22f);
        private readonly Anim _focus = new Anim(0f);
        private readonly Ripple _ripple = new Ripple();
        private PointF _ptr;
        private PointF _pressOrigin;
        private bool _hasPtr;
        private bool _isHover, _isPress;

        public BtnKind Kind = BtnKind.Secondary;
        public bool Compact;
        public Font FontOverride { get; set; }

        public PButton(string text, BtnKind kind)
        {
            Kind = kind;
            Text = text;
            Cursor = Cursors.Hand;
            TabStop = true;
            ApplyTheme();
        }

        public override void ApplyTheme()
        {
            Font = FontOverride != null ? FontOverride
                : (Compact ? Tok.FCaption : (Kind == BtnKind.Primary ? Tok.FBodyStrong : Tok.FBody));
            Invalidate(ClientRectangle);
        }

        private void UpdateSpring()
        {
            if (_isPress)
            {
                _scale.To(0.955f, true);
                _lift.To(0.5f, true);
            }
            else if (_isHover)
            {
                _scale.To(1.032f, true);
                _lift.To(-1.0f, true);
            }
            else
            {
                _scale.To(1f, true);
                _lift.To(0f, true);
            }
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_hover.Step(now)) c = true;
            if (_scale.Step(now)) c = true;
            if (_lift.Step(now)) c = true;
            if (_pullX.Step(now)) c = true;
            if (_pullY.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (_ripple.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _isHover = true;
            _hasPtr = true;
            _hover.To(1f, Tok.DurHover, Ease.Standard);
            UpdateSpring();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;
            if (_isPress)
            {
                float maxPull = Tok.Pf(3.5f);
                float dx = (e.X - _pressOrigin.X) * 0.22f;
                float dy = (e.Y - _pressOrigin.Y) * 0.22f;
                if (dx > maxPull) dx = maxPull; else if (dx < -maxPull) dx = -maxPull;
                if (dy > maxPull) dy = maxPull; else if (dy < -maxPull) dy = -maxPull;
                _pullX.To(dx, true);
                _pullY.To(dy, true);
            }
            Invalidate(ClientRectangle);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _isHover = false;
            _isPress = false;
            _hasPtr = false;
            _pullX.To(0f, true);
            _pullY.To(0f, true);
            _hover.To(0f, Tok.DurHover, Ease.Standard);
            UpdateSpring();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _isPress = true;
                _ptr = new PointF(e.X, e.Y);
                _pressOrigin = _ptr;
                _ripple.Trigger(e.X, e.Y, 420);
                UpdateSpring();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                _isPress = false;
                _pullX.To(0f, true);
                _pullY.To(0f, true);
                UpdateSpring();
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _focus.To(1f, Tok.DurHover, Ease.Pop); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _focus.To(0f, Tok.DurHover, Ease.Standard); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                _scale.Jump(0.94f);
                _scale.To(1f, true);
                _ripple.Trigger(Width * 0.5f, Height * 0.5f, 400);
                OnClick(EventArgs.Empty);
                e.Handled = true;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width > 0 && ClientSize.Height > 0 && !Tok.G.Opaque && Kind != BtnKind.Primary)
                return;
            base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float h = _hover.Value, f = _focus.Value;
            int ring = Tok.Px(3);
            Rectangle baseR = Rectangle.Inflate(ClientRectangle, -ring, -ring);
            if (baseR.Width <= 2 || baseR.Height <= 2) return;

            float sc = _scale.Value;
            float pxOff = _pullX.Value;
            float pyOff = _pullY.Value;
            float stretchX = Math.Abs(pxOff) * 0.35f;
            float stretchY = Math.Abs(pyOff) * 0.35f;
            int dw = (int)Math.Round(baseR.Width * (sc - 1f) * 0.5f + stretchX);
            int dh = (int)Math.Round(baseR.Height * (sc - 1f) * 0.5f + stretchY);
            int dx = (int)Math.Round(pxOff);
            int dy = (int)Math.Round(Tok.Pf(_lift.Value) + pyOff);
            Rectangle r = new Rectangle(baseR.X - dw + dx, baseR.Y - dh + dy,
                Math.Max(4, baseR.Width + dw * 2), Math.Max(4, baseR.Height + dh * 2));
            int rad = r.Height / 2;

            Color fg;
            if (!Tok.G.Opaque && Kind != BtnKind.Primary)
            {
                Bitmap scene = EnsureSceneBmp(ClientSize.Width, ClientSize.Height);
                if (scene != null)
                {
                    using (Graphics sg = Graphics.FromImage(scene))
                        PaintControlBg(sg);
                    g.DrawImageUnscaled(scene, 0, 0);

                    if (Kind == BtnKind.Secondary)
                    {
                        Tok.DrawShadow(g, r, rad, Tok.G.ShadowLevel, Tok.G.ShadowAlpha * (0.48f + 0.36f * h));
                        LensParams lp = LensParams.Default(Tok.P.IsDark);
                        lp.Refraction = (5.5f + 1.8f * h) * Tok.Dpi;
                        lp.Dispersion = 0.18f + 0.05f * h;
                        lp.Magnification = 1.05f + 0.04f * h;
                        lp.Frost = Tok.P.IsDark ? (0.30f - 0.10f * h) : (0.42f - 0.16f * h);
                        lp.RimIntensity = 0.96f + 0.22f * h;
                        lp.Saturation = 1.24f;
                        if (_hasPtr) { lp.LightX = _ptr.X; lp.LightY = _ptr.Y; }
                        LiquidLens.Draw(g, scene, r, rad, lp);

                        using (GraphicsPath path = Tok.Round(r, rad))
                            Tok.DrawRipple(g, path, r, _ripple);
                        fg = Tok.Mix(Tok.P.TextSecondary, Tok.P.TextPrimary, h);
                    }
                    else
                    {
                        if (h > 0.01f)
                        {
                            LensParams lp = LensParams.Default(Tok.P.IsDark);
                            lp.Refraction = 5.5f * Tok.Dpi;
                            lp.Dispersion = 0.18f;
                            lp.Magnification = 1.06f;
                            lp.Frost = Tok.P.IsDark ? 0.18f : 0.28f;
                            lp.Opacity = h;
                            if (_hasPtr) { lp.LightX = _ptr.X; lp.LightY = _ptr.Y; }
                            LiquidLens.Draw(g, scene, r, rad, lp);
                        }
                        using (GraphicsPath path = Tok.Round(r, rad))
                            Tok.DrawRipple(g, path, r, _ripple);
                        fg = Tok.Mix(Tok.P.TextSecondary, Tok.P.AccentText, h);
                    }

                    TextRenderer.DrawText(g, Text, Font, r, fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                    PaintFocusRing(g, r, rad, false, f);
                    return;
                }
            }

            using (GraphicsPath path = Tok.Round(r, rad))
            {
                if (Kind == BtnKind.Primary)
                {
                    if (!Tok.G.Opaque)
                        Tok.DrawShadow(g, r, rad, 1, 0.55f + 0.40f * h);

                    Color topC = Tok.Mix(Tok.Alpha(Tok.H("#2C9AFF"), 0.88f), Tok.Alpha(Tok.H("#48ACFF"), 0.94f), h);
                    Color botC = Tok.Mix(Tok.Alpha(Tok.H("#006CEE"), 0.92f), Tok.Alpha(Tok.H("#0A7BFF"), 0.96f), h);
                    using (LinearGradientBrush br = new LinearGradientBrush(
                        new Point(r.X, r.Y), new Point(r.X, r.Bottom), topC, botC))
                        g.FillPath(br, path);

                    if (_hasPtr && h > 0.01f)
                        Tok.DrawSpecularOrb(g, path, r, _ptr, h, 0.38f);
                    Tok.DrawRipple(g, path, r, _ripple);

                    // 顶部玻璃折射高光
                    Rectangle inner = Rectangle.Inflate(r, -1, -1);
                    if (inner.Width > 4 && inner.Height > 4)
                    {
                        using (GraphicsPath inP = Tok.Round(inner, inner.Height / 2))
                        using (LinearGradientBrush rim = new LinearGradientBrush(
                            new Point(inner.X, inner.Y), new Point(inner.X, inner.Bottom),
                            Tok.Alpha(Color.White, 0.58f), Tok.Alpha(Color.White, 0f)))
                        using (Pen pen = new Pen(rim, Math.Max(1f, Tok.Pf(1f))))
                            g.DrawPath(pen, inP);
                    }
                    using (Pen pen = new Pen(Tok.Alpha(Color.White, 0.42f), Math.Max(1f, Tok.Pf(1f))))
                        g.DrawPath(pen, path);

                    fg = Tok.P.OnAccent;
                }
                else if (Kind == BtnKind.Secondary)
                {
                    float topA = Tok.P.IsDark ? (0.14f + 0.08f * h) : (0.50f + 0.20f * h);
                    float botA = Tok.P.IsDark ? (0.04f + 0.04f * h) : (0.20f + 0.14f * h);
                    Tok.LiquidGlass(g, r, rad, false, topA, botA, Color.White,
                        Tok.G.ShadowLevel, Tok.G.ShadowAlpha * (0.45f + 0.35f * h),
                        _hasPtr, _ptr, h);
                    Tok.DrawRipple(g, path, r, _ripple);
                    fg = Tok.Mix(Tok.P.TextSecondary, Tok.P.TextPrimary, h);
                }
                else
                {
                    if (h > 0.01f)
                    {
                        float topA = Tok.P.IsDark ? 0.16f * h : 0.46f * h;
                        float botA = Tok.P.IsDark ? 0.06f * h : 0.22f * h;
                        Tok.LiquidGlass(g, r, rad, false, topA, botA, Color.White, 0, 0f, _hasPtr, _ptr, h);
                    }
                    Tok.DrawRipple(g, path, r, _ripple);
                    fg = Tok.Mix(Tok.P.TextSecondary, Tok.P.AccentText, h);
                }
            }

            TextRenderer.DrawText(g, Text, Font, r, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            PaintFocusRing(g, r, rad, false, f);
        }
    }

    // -------------------------------------------------------- 悬浮玻璃 Dock ---
    // Apple macOS 级顶栏液态玻璃 Dock：光标划过时基于高斯距离曲线驱动非线性级联缩放与流动光效
    internal sealed class PDock : PFxControl
    {
        internal sealed class DockItem
        {
            public string Glyph = "";
            public string Tip = "";
            public bool Active;
            public EventHandler Click;
            public Spring Scale = new Spring(1f, 460f, 26f);
            public Spring Glow = new Spring(0f, 420f, 25f);
            public Ripple Ripple = new Ripple();
        }

        private readonly List<DockItem> _items = new List<DockItem>();
        private readonly Spring _lensX = new Spring(0f, 360f, 25f);
        private readonly Spring _lensW = new Spring(34f, 380f, 26f);
        private readonly Anim _presence = new Anim(0f);
        private int _hover = -1;
        private int _press = -1;
        private PointF _ptr;
        private bool _hasPtr;
        private ToolTip _tip;
        private int _lastTipIdx = -1;

        public PDock(ToolTip tip)
        {
            _tip = tip;
            UseBackdropSlice = true;
            Cursor = Cursors.Hand;
            // 禁止 WinForms 将连续两次点击吞为 DoubleClick，确保快速点击右上角按钮每次都精确响应
            SetStyle(ControlStyles.StandardDoubleClick, false);
        }

        public int AddItem(string glyph, string tip, EventHandler onClick)
        {
            DockItem it = new DockItem();
            it.Glyph = glyph;
            it.Tip = tip;
            it.Click = onClick;
            _items.Add(it);
            return _items.Count - 1;
        }

        public void UpdateItem(int index, string glyph, bool active, string tip)
        {
            if (index < 0 || index >= _items.Count) return;
            DockItem it = _items[index];
            if (glyph != null) it.Glyph = glyph;
            it.Active = active;
            if (tip != null) it.Tip = tip;
            if (index == _hover && _tip != null) _tip.SetToolTip(this, it.Tip);
            Invalidate(ClientRectangle);
        }

        public int PreferredWidth()
        {
            int pad = Tok.Px(6);
            int bw = Tok.Px(36);
            int gap = Tok.Px(2);
            return pad * 2 + _items.Count * bw + Math.Max(0, _items.Count - 1) * gap;
        }

        private Rectangle ItemRect(int index)
        {
            int padX = Tok.Px(6);
            int padY = Tok.Px(4);
            int bw = Tok.Px(36);
            int gap = Tok.Px(2);
            int bh = Math.Max(Tok.Px(26), ClientSize.Height - padY * 2);
            return new Rectangle(padX + index * (bw + gap), padY, bw, bh);
        }

        public Rectangle ItemScreenRect(int index)
        {
            if (index < 0 || index >= _items.Count) return RectangleToScreen(ClientRectangle);
            return RectangleToScreen(ItemRect(index));
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < _items.Count; i++)
                if (ItemRect(i).Contains(p)) return i;
            return -1;
        }

        // 高斯核非线性距离权重：光标越近放大与光效越强，相邻按钮自然联动起伏
        private void UpdateNonlinearTargets()
        {
            float step = Math.Max(1f, Tok.Px(38));
            float refX = _hasPtr ? _ptr.X : _lensX.Value;
            for (int i = 0; i < _items.Count; i++)
            {
                Rectangle r = ItemRect(i);
                float cx = r.X + r.Width * 0.5f;
                float w = 0f;
                if (_hasPtr)
                {
                    float d = (refX - cx) / step;
                    // 非线性钟形曲线：中心 1.0，紧邻约 0.30，再远平滑归零
                    w = (float)Math.Exp(-d * d * 1.25);
                }

                float targetScale;
                if (i == _press) targetScale = 0.88f;
                else targetScale = 1f + 0.25f * w;

                // 非线性光效响应（幂次曲线让主悬停按钮光晕聚焦、邻近按钮柔和泛光）
                float targetGlow = (float)Math.Pow(w, 1.35);
                _items[i].Scale.To(targetScale, true);
                _items[i].Glow.To(targetGlow, true);
            }

            if (_hasPtr && _items.Count > 0)
            {
                Rectangle first = ItemRect(0);
                Rectangle last = ItemRect(_items.Count - 1);
                float minX = first.X + first.Width * 0.5f;
                float maxX = last.X + last.Width * 0.5f;
                float clampedX = Math.Max(minX, Math.Min(maxX, _ptr.X));
                // 移动越快/越居中，液态透镜胶囊轻微弹性舒展
                float speedStretch = Math.Min(Tok.Px(8), Math.Abs(clampedX - _lensX.Value) * 0.14f);
                _lensX.To(clampedX, true);
                _lensW.To(first.Width + Tok.Px(4) + speedStretch, true);
            }
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_lensX.Step(now)) c = true;
            if (_lensW.Step(now)) c = true;
            if (_presence.Step(now)) c = true;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Scale.Step(now)) c = true;
                if (_items[i].Glow.Step(now)) c = true;
                if (_items[i].Ripple.Step(now)) c = true;
            }
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool entering = !_hasPtr;
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;

            int idx = HitTest(e.Location);
            if (entering && _items.Count > 0)
            {
                Rectangle first = ItemRect(0);
                Rectangle last = ItemRect(_items.Count - 1);
                float minX = first.X + first.Width * 0.5f;
                float maxX = last.X + last.Width * 0.5f;
                _lensX.Jump(Math.Max(minX, Math.Min(maxX, e.X)));
                _lensW.Jump(first.Width + Tok.Px(4));
                _presence.To(1f, 120, Ease.Pop);
            }

            if (idx != _hover)
            {
                _hover = idx;
                if (_hover >= 0 && _tip != null && _lastTipIdx != _hover)
                {
                    _lastTipIdx = _hover;
                    _tip.SetToolTip(this, _items[_hover].Tip);
                }
            }
            UpdateNonlinearTargets();
            Invalidate(ClientRectangle);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            _press = -1;
            _hasPtr = false;
            _lastTipIdx = -1;
            _presence.To(0f, 180, Ease.Standard);
            UpdateNonlinearTargets();
            Invalidate(ClientRectangle);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = HitTest(e.Location);
            _press = idx;
            if (idx >= 0)
            {
                _items[idx].Ripple.Trigger(e.X, e.Y, 420);
                UpdateNonlinearTargets();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = HitTest(e.Location);
            int p = _press;
            _press = -1;
            UpdateNonlinearTargets();
            if (idx >= 0 && idx == p && _items[idx].Click != null)
            {
                _items[idx].Click(this, EventArgs.Empty);
                Invalidate(ClientRectangle);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width > 0 && ClientSize.Height > 0 && !Tok.G.Opaque) return;
            base.OnPaintBackground(e);
        }

        private void PaintDockScene(Graphics g, Rectangle outer, int rad, float pres, PointF lensPt)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            PaintControlBg(g);

            float topA = Tok.P.IsDark ? (0.14f + 0.05f * pres) : (0.58f + 0.12f * pres);
            float botA = Tok.P.IsDark ? (0.06f + 0.02f * pres) : (0.34f + 0.08f * pres);
            Tok.LiquidGlass(g, outer, rad, false, topA, botA, Color.White, 0, 0f, pres > 0.01f, lensPt, pres * 0.95f);

            // 逐个绘制带非线性缩放与非线性光晕的按钮（当启用光学透镜时由透镜提供真实放大折射）
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;

                for (int i = 0; i < _items.Count; i++)
                {
                    DockItem it = _items[i];
                    Rectangle r = ItemRect(i);
                    float rawSc = Math.Max(0.82f, Math.Min(1.32f, it.Scale.Value));
                    float sc = !Tok.G.Opaque ? (1f + (rawSc - 1f) * 0.52f) : rawSc;
                    float gw = Math.Max(0f, Math.Min(1f, it.Glow.Value));
                    float cx = r.X + r.Width * 0.5f;
                    float cy = r.Y + r.Height * 0.5f;

                    float sw = r.Width * (0.92f + 0.14f * (sc - 1f) * 4f);
                    float sh = r.Height * (0.92f + 0.14f * (sc - 1f) * 4f);
                    Rectangle dr = new Rectangle(
                        (int)Math.Round(cx - sw * 0.5f), (int)Math.Round(cy - sh * 0.5f),
                        Math.Max(6, (int)Math.Round(sw)), Math.Max(6, (int)Math.Round(sh)));
                    int irad = dr.Height / 2;

                    // 非线性柔光背晕（随距离呈幂次发光）
                    if (gw > 0.02f && !it.Active && !Tok.G.Opaque)
                    {
                        float hr = Math.Max(r.Width, r.Height) * (0.58f + 0.22f * gw);
                        using (GraphicsPath haloP = new GraphicsPath())
                        {
                            haloP.AddEllipse(cx - hr, cy - hr, hr * 2f, hr * 2f);
                            using (PathGradientBrush hbr = new PathGradientBrush(haloP))
                            {
                                hbr.CenterPoint = new PointF(cx, cy);
                                hbr.CenterColor = Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.24f : 0.48f) * gw);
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
                            Tok.Alpha(Tok.H("#32A0FF"), 0.92f), Tok.Alpha(Tok.H("#006CEE"), 0.96f)))
                        {
                            g.FillPath(br, gp);
                            if (gw > 0.02f) Tok.DrawSpecularOrb(g, gp, dr, lensPt, gw, 0.42f);
                            using (Pen pen = new Pen(Tok.Alpha(Color.White, 0.48f + 0.28f * gw), 1f))
                                g.DrawPath(pen, gp);
                            Tok.DrawRipple(g, gp, dr, it.Ripple);
                        }
                    }
                    else if (it.Ripple.Active)
                    {
                        using (GraphicsPath gp = Tok.Round(dr, irad))
                            Tok.DrawRipple(g, gp, dr, it.Ripple);
                    }

                    // 亚像素连续矢量缩放绘制图标字形（彻底消除字号跳变感，丝滑连续放大）
                    Color fg = it.Active ? Color.White
                        : Tok.Mix(Tok.P.TextSecondary, Tok.P.TextPrimary, Math.Min(1f, gw * 1.4f));
                    GraphicsState gs = g.Save();
                    try
                    {
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        g.TranslateTransform(cx, cy);
                        g.ScaleTransform(sc, sc);
                        using (SolidBrush tb = new SolidBrush(fg))
                            g.DrawString(it.Glyph, Tok.FIcon, tb, 0f, Tok.Pf(0.5f), sf);
                    }
                    finally { g.Restore(gs); }
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Rectangle outer = new Rectangle(1, 2, Width - 3, Height - 5);
            int rad = outer.Height / 2;
            float pres = _presence.Value;
            PointF lensPt = new PointF(_lensX.Value, Height * 0.5f);

            if (!Tok.G.Opaque)
            {
                Bitmap scene = EnsureSceneBmp(ClientSize.Width, ClientSize.Height);
                if (scene != null)
                {
                    using (Graphics sg = Graphics.FromImage(scene))
                        PaintDockScene(sg, outer, rad, pres, lensPt);

                    g.DrawImageUnscaled(scene, 0, 0);

                    // 真实光学折射液态玻璃透镜胶囊（随光标位置弹簧滑移 + 速度拉伸 + 图标凸透镜弯曲与色散）
                    if (pres > 0.01f && _items.Count > 0)
                    {
                        Rectangle sample = ItemRect(0);
                        float speedStretch = Math.Min(Tok.Pf(10f), Math.Abs(_lensX.Velocity) * 0.014f);
                        float lw = _lensW.Value + Tok.Pf(4f) + speedStretch;
                        float lh = Math.Min(outer.Height - Tok.Pf(2f), sample.Height + Tok.Pf(5f) - speedStretch * 0.14f);
                        RectangleF pillF = new RectangleF(_lensX.Value - lw * 0.5f, (Height - lh) * 0.5f, Math.Max(14f, lw), Math.Max(14f, lh));

                        using (GraphicsPath clipP = Tok.Round(Rectangle.Inflate(outer, -1, -1), Math.Max(2, rad - 1)))
                        {
                            GraphicsState st = g.Save();
                            try
                            {
                                g.SetClip(clipP, CombineMode.Intersect);
                                Rectangle shR = Rectangle.Round(pillF);
                                Tok.DrawShadow(g, shR, shR.Height / 2, 1, (Tok.P.IsDark ? 0.55f : 0.42f) * pres);

                                LensParams lp = LensParams.Default(Tok.P.IsDark);
                                lp.BevelWidth = 7.5f * Tok.Dpi;
                                lp.Refraction = 6.2f * Tok.Dpi;
                                lp.Dispersion = 0.20f;
                                lp.Magnification = 1.14f;
                                lp.Frost = Tok.P.IsDark ? 0.05f : 0.04f;
                                lp.RimIntensity = Tok.P.IsDark ? 1.15f : 0.95f;
                                lp.Saturation = 1.28f;
                                lp.Opacity = pres;
                                lp.LightX = lensPt.X;
                                lp.LightY = lensPt.Y;
                                LiquidLens.Draw(g, scene, pillF, pillF.Height * 0.5f, lp);
                            }
                            finally { g.Restore(st); }
                        }
                    }
                    return;
                }
            }

            PaintDockScene(g, outer, rad, pres, lensPt);
        }
    }

    // -------------------------------------------------------- 液态灵动时钟与日夜胶囊 ---
    // 取代旧版左上角应用图标与黑字标题，与中间无字搜索胶囊、右侧 Dock 形成三联等高 Liquid Glass 悬浮顶栏：
    // * 左区：太阳/新月图标，点击一键切换浅色/深色液态外观（带弹簧弹跳 + 棱镜流光掠边）
    // * 右区：极简时钟 HH:mm，悬停丝滑切换显示日期与星期，点击一键切换「最近常用置顶」排序
    // * 仅 10 秒轮询一次分钟变化，平时 0% CPU；全部动效均在交互后 300-520ms 内自动休眠
    internal sealed class PLivePill : PFxControl
    {
        private readonly Anim _hoverLeft = new Anim(0f);
        private readonly Anim _hoverRight = new Anim(0f);
        private readonly Anim _dateReveal = new Anim(0f);
        private readonly Spring _themePop = new Spring(1f, 440f, 22f);
        private readonly Spring _clockPop = new Spring(1f, 440f, 22f);
        private readonly Anim _shimmer = new Anim(0f);
        private readonly Ripple _ripple = new Ripple();
        private readonly System.Windows.Forms.Timer _clockTimer;
        private readonly ToolTip _tips;
        private string _timeText = "";
        private string _dateText = "";
        private int _hoverZone; // 0 none, 1 left(theme), 2 right(clock/recent)
        private int _pressZone;
        private PointF _ptr;
        private bool _hasPtr;
        private bool _recentActive;

        public event EventHandler ThemeToggleRequested;
        public event EventHandler RecentSortToggled;

        public PLivePill(ToolTip tips)
        {
            _tips = tips;
            UseBackdropSlice = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.StandardDoubleClick, false);
            RefreshClockStrings();
            _clockTimer = new System.Windows.Forms.Timer();
            _clockTimer.Interval = 10000;
            _clockTimer.Tick += delegate
            {
                if (RefreshClockStrings()) Invalidate(ClientRectangle);
            };
            _clockTimer.Start();
        }

        public bool RecentActive
        {
            get { return _recentActive; }
            set
            {
                if (_recentActive == value) return;
                _recentActive = value;
                Invalidate(ClientRectangle);
            }
        }

        public int PreferredWidth()
        {
            return Tok.Px(148);
        }

        private bool RefreshClockStrings()
        {
            DateTime now = DateTime.Now;
            string t = now.ToString("HH:mm");
            string[] wdays = new string[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
            string d = now.ToString("MM/dd") + " " + wdays[(int)now.DayOfWeek];
            if (t == _timeText && d == _dateText) return false;
            _timeText = t;
            _dateText = d;
            return true;
        }

        private Rectangle OuterRect()
        {
            return new Rectangle(1, 2, Math.Max(8, Width - 3), Math.Max(8, Height - 5));
        }

        private int SplitX(Rectangle outer)
        {
            return outer.X + Tok.Px(40);
        }

        private int HitZone(Point p)
        {
            Rectangle o = OuterRect();
            if (!o.Contains(p)) return 0;
            return p.X < SplitX(o) ? 1 : 2;
        }

        public void TriggerShimmer()
        {
            if (Fx.ReducedMotion) return;
            _shimmer.Jump(0f);
            _shimmer.To(1f, 520, Ease.Standard);
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_hoverLeft.Step(now)) c = true;
            if (_hoverRight.Step(now)) c = true;
            if (_dateReveal.Step(now)) c = true;
            if (_themePop.Step(now)) c = true;
            if (_clockPop.Step(now)) c = true;
            if (_shimmer.Step(now)) c = true;
            if (_ripple.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;
            int z = HitZone(e.Location);
            if (z != _hoverZone)
            {
                _hoverZone = z;
                _hoverLeft.To(z == 1 ? 1f : 0f, Tok.DurHover, Ease.Standard);
                _hoverRight.To(z == 2 ? 1f : 0f, Tok.DurHover, Ease.Standard);
                _dateReveal.To(z == 2 ? 1f : 0f, 170, Ease.Pop);
                if (_tips != null)
                {
                    if (z == 1)
                        _tips.SetToolTip(this, Tok.P.IsDark ? "切换浅色液态玻璃外观" : "切换深色液态玻璃外观");
                    else if (z == 2)
                        _tips.SetToolTip(this, _recentActive ? "已开启：最近常用优先（点击恢复默认排序）" : "点击切换「最近常用优先」排序");
                    else
                        _tips.SetToolTip(this, "");
                }
            }
            Invalidate(ClientRectangle);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hasPtr = false;
            _hoverZone = 0;
            _pressZone = 0;
            _hoverLeft.To(0f, Tok.DurHover, Ease.Standard);
            _hoverRight.To(0f, Tok.DurHover, Ease.Standard);
            _dateReveal.To(0f, 180, Ease.Standard);
            _themePop.To(1f, true);
            _clockPop.To(1f, true);
            Invalidate(ClientRectangle);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int z = HitZone(e.Location);
            _pressZone = z;
            if (z > 0)
            {
                _ripple.Trigger(e.X, e.Y, 420);
                if (z == 1) _themePop.To(0.84f, true);
                else _clockPop.To(0.92f, true);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int p = _pressZone;
            _pressZone = 0;
            _themePop.To(1f, true);
            _clockPop.To(1f, true);
            int z = HitZone(e.Location);
            if (p > 0 && z == p)
            {
                TriggerShimmer();
                if (z == 1)
                {
                    _themePop.Nudge(0f, 4.5f, true);
                    if (ThemeToggleRequested != null) ThemeToggleRequested(this, EventArgs.Empty);
                }
                else
                {
                    _clockPop.Nudge(0f, 2.8f, true);
                    if (RecentSortToggled != null) RecentSortToggled(this, EventArgs.Empty);
                }
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width > 0 && ClientSize.Height > 0 && !Tok.G.Opaque) return;
            base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            Rectangle outer = OuterRect();
            int rad = outer.Height / 2;
            float hl = _hoverLeft.Value;
            float hr = _hoverRight.Value;
            float hov = Math.Max(hl, hr);

            if (!Tok.G.Opaque)
            {
                Bitmap scene = EnsureSceneBmp(ClientSize.Width, ClientSize.Height);
                if (scene != null)
                {
                    using (Graphics sg = Graphics.FromImage(scene))
                        PaintControlBg(sg);
                    g.DrawImageUnscaled(scene, 0, 0);

                    LiquidLens.DrawCachedSquircleShadow(g, new RectangleF(outer.X, outer.Y, outer.Width, outer.Height), rad,
                        Tok.P.IsDark ? 0.56f : 0.28f, 0f, Tok.Pf(3f));

                    LensParams lp = LensParams.Default(Tok.P.IsDark);
                    lp.BevelWidth = 8.0f * Tok.Dpi;
                    lp.Refraction = (6.6f + 1.4f * hov) * Tok.Dpi;
                    lp.Dispersion = 0.24f + 0.06f * hov;
                    lp.Magnification = 1.045f;
                    lp.Frost = Tok.P.IsDark ? 0.26f : 0.34f;
                    lp.RimIntensity = 1.18f + 0.24f * hov;
                    lp.Saturation = 1.38f;
                    if (_hasPtr) { lp.LightX = _ptr.X; lp.LightY = _ptr.Y; }
                    LiquidLens.Draw(g, scene, new RectangleF(outer.X, outer.Y, outer.Width, outer.Height), rad, lp);

                    if (!Tok.P.IsDark)
                        Tok.StrokeRound(g, outer, rad, Tok.Alpha(Tok.H("#0F172A"), 0.06f), 1f);
                    if (_shimmer.Busy)
                        LiquidLens.DrawPrismaticRingShimmer(g, new RectangleF(outer.X, outer.Y, outer.Width, outer.Height), rad, false, _shimmer.Value, 1f, Tok.P.IsDark);
                }
            }
            else
            {
                PaintControlBg(g);
                Tok.FillRound(g, outer, rad, Tok.P.Surface);
                Tok.StrokeRound(g, outer, rad, Tok.P.Stroke, 1f);
            }

            using (GraphicsPath clipPath = Tok.Round(outer, rad))
                Tok.DrawRipple(g, clipPath, outer, _ripple);

            int sx = SplitX(outer);
            Rectangle leftR = new Rectangle(outer.X + Tok.Px(4), outer.Y + Tok.Px(3), sx - outer.X - Tok.Px(6), outer.Height - Tok.Px(6));
            Rectangle rightR = new Rectangle(sx + Tok.Px(3), outer.Y + Tok.Px(3), outer.Right - sx - Tok.Px(7), outer.Height - Tok.Px(6));

            // 1) 左区：日/夜液态光曜快切徽标（带柔和光晕）
            if (hl > 0.02f)
            {
                Tok.FillRound(g, leftR, leftR.Height / 2,
                    Tok.P.IsDark ? Tok.Alpha(Color.White, 0.14f * hl) : Tok.Alpha(Color.White, 0.58f * hl));
            }
            float lcx = leftR.X + leftR.Width * 0.5f;
            float lcy = leftR.Y + leftR.Height * 0.5f;
            Color glyphColor = Tok.P.IsDark
                ? Tok.Mix(Tok.H("#93C5FD"), Tok.H("#E0F2FE"), hl)
                : Tok.Mix(Tok.H("#D97706"), Tok.H("#F59E0B"), hl);
            float orbR = Tok.Pf(11f);
            using (GraphicsPath orbP = new GraphicsPath())
            {
                orbP.AddEllipse(lcx - orbR, lcy - orbR, orbR * 2f, orbR * 2f);
                using (PathGradientBrush obr = new PathGradientBrush(orbP))
                {
                    obr.CenterPoint = new PointF(lcx, lcy);
                    obr.CenterColor = Tok.Alpha(Tok.P.IsDark ? Tok.H("#60A5FA") : Tok.H("#F59E0B"), (Tok.P.IsDark ? 0.24f : 0.20f) + 0.18f * hl);
                    obr.SurroundColors = new Color[] { Color.FromArgb(0, glyphColor) };
                    g.FillPath(obr, orbP);
                }
            }
            GraphicsState lgs = g.Save();
            try
            {
                g.TranslateTransform(lcx, lcy);
                float lsc = _themePop.Value * (1f + 0.10f * hl);
                g.ScaleTransform(lsc, lsc);
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                using (SolidBrush br = new SolidBrush(glyphColor))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(Tok.P.IsDark ? "\uE708" : "\uE706", Tok.FIcon, br, 0f, Tok.Pf(0.5f), sf);
                }
            }
            finally { g.Restore(lgs); }

            // 极细水晶分割丝线
            using (Pen sep = new Pen(Tok.P.IsDark ? Tok.Alpha(Color.White, 0.16f) : Tok.Alpha(Tok.H("#0F172A"), 0.10f), 1f))
                g.DrawLine(sep, sx, outer.Y + Tok.Px(10), sx, outer.Bottom - Tok.Px(10));

            // 2) 右区：灵动极简时钟（悬停优雅切换日期；开启「最近常用」时左侧点亮晶蓝微星点）
            if (hr > 0.02f || _recentActive)
            {
                Color pillFill = _recentActive
                    ? (Tok.P.IsDark ? Tok.Alpha(Tok.H("#38BDF8"), 0.22f + 0.10f * hr) : Tok.Alpha(Tok.H("#006CEE"), 0.14f + 0.08f * hr))
                    : (Tok.P.IsDark ? Tok.Alpha(Color.White, 0.12f * hr) : Tok.Alpha(Color.White, 0.54f * hr));
                Tok.FillRound(g, rightR, rightR.Height / 2, pillFill);
            }

            float dr = Math.Max(0f, Math.Min(1f, _dateReveal.Value));
            float rcx = rightR.X + rightR.Width * 0.5f;
            float rcy = rightR.Y + rightR.Height * 0.5f;
            Color txtBase = _recentActive ? (Tok.P.IsDark ? Tok.H("#7DD3FC") : Tok.H("#0055C4")) : Tok.P.TextPrimary;

            GraphicsState rgs = g.Save();
            try
            {
                g.TranslateTransform(rcx, rcy);
                float rsc = _clockPop.Value;
                g.ScaleTransform(rsc, rsc);
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;

                    // 默认时间（向微上滑淡出）
                    if (dr < 0.98f)
                    {
                        float ta = 1f - dr;
                        float ty = -dr * Tok.Pf(5f);
                        float dotX = -Tok.Pf(28f);
                        if (_recentActive)
                        {
                            float dotR = Tok.Pf(2.6f);
                            using (SolidBrush db = new SolidBrush(Tok.Alpha(Tok.P.IsDark ? Tok.H("#38BDF8") : Tok.H("#006CEE"), ta)))
                                g.FillEllipse(db, dotX - dotR, ty - dotR, dotR * 2f, dotR * 2f);
                        }
                        using (SolidBrush tb = new SolidBrush(Tok.Alpha(txtBase, ta)))
                            g.DrawString(_timeText, Tok.FBodyStrong, tb, _recentActive ? Tok.Pf(4f) : 0f, ty, sf);
                    }

                    // 悬停揭示日期与星期（从微下弹性浮入）
                    if (dr > 0.02f)
                    {
                        float dy = (1f - dr) * Tok.Pf(5f);
                        using (SolidBrush db = new SolidBrush(Tok.Alpha(txtBase, dr)))
                            g.DrawString(_dateText, Tok.FCaption, db, 0f, dy, sf);
                    }
                }
            }
            finally { g.Restore(rgs); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_clockTimer != null) { try { _clockTimer.Stop(); _clockTimer.Dispose(); } catch { } }
            }
            base.Dispose(disposing);
        }
    }

    // ------------------------------------------------------------ 液态玻璃搜索框 / 输入框 ---
    // 对标 bilalgursen/liquid-glass GlassInput & GlassSearch：
    // * 搜索模式下彻底去占位文字与冗余键帽，未聚焦时呈现极致纯净晶透液态胶囊 + 居中微光放大镜
    // * 聚焦/输入瞬间：放大镜弹簧滑移至左侧 + 棱镜流光掠边 + 右侧 Smooth-Min 液态颈桥拉断清除水滴（×）
    internal sealed class PInput : PFxControl
    {
        private readonly TextBox _box = new TextBox();
        private readonly Anim _hover = new Anim(0f);
        private readonly Anim _focus = new Anim(0f);
        private readonly Anim _clearHover = new Anim(0f);
        private readonly Spring _clearDrop = new Spring(0f, 220f, 22f);
        private readonly Spring _magSlide = new Spring(0f, 360f, 26f);
        private readonly Spring _swell = new Spring(0f, 400f, 24f);
        private readonly Anim _shimmer = new Anim(0f);
        private readonly Ripple _ripple = new Ripple();
        private Rectangle _clearRect;
        private PointF _ptr;
        private bool _hasPtr;
        private string _cueText = "";

        public bool IsSearch = false;   // true = 极简无字液态搜索胶囊（放大镜居中↔左侧滑移 + 棱镜流光 + 捏断清除水滴）
        public event EventHandler ValueChanged;

        public PInput()
        {
            Cursor = Cursors.IBeam;
            _box.BorderStyle = BorderStyle.None;
            _box.TextChanged += delegate
            {
                _clearDrop.To(HasText ? 1f : 0f, true);
                _magSlide.To((_box.Focused || HasText) ? 1f : 0f, true);
                LayoutBox();
                Invalidate(ClientRectangle);
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            };
            _box.GotFocus += delegate
            {
                if (!_box.Visible) _box.Visible = true;
                _focus.To(1f, Tok.DurHover, Ease.Pop);
                _magSlide.To(1f, true);
                _swell.To(1f, true);
                if (IsSearch && !Fx.ReducedMotion)
                {
                    _shimmer.Jump(0f);
                    _shimmer.To(1f, 520, Ease.Standard);
                }
                Invalidate(ClientRectangle);
            };
            _box.LostFocus += delegate
            {
                _focus.To(0f, Tok.DurHover, Ease.Standard);
                _magSlide.To(HasText ? 1f : 0f, true);
                _swell.To(0f, true);
                SyncIdleBoxVisibility();
                Invalidate(ClientRectangle);
            };
            _box.MouseEnter += delegate { _hover.To(1f, Tok.DurHover, Ease.Standard); };
            _box.MouseLeave += delegate { _hover.To(0f, Tok.DurHover, Ease.Standard); };
            Controls.Add(_box);
            ApplyTheme();
        }

        public string Value { get { return _box.Text; } set { _box.Text = value; } }
        public bool Focused2 { get { return _box.Focused; } }
        public int SelectionStart { get { return _box.SelectionStart; } }
        public int TextLength { get { return _box.TextLength; } }

        private bool HasText { get { return _box.TextLength > 0; } }

        public void SetCue(string cue)
        {
            _cueText = IsSearch ? "" : (cue ?? "");
            try { Native.SendMessage(_box.Handle, Native.EM_SETCUEBANNER, (IntPtr)1, _cueText); } catch { }
            SyncIdleBoxVisibility();
            Invalidate(ClientRectangle);
        }

        public new void Focus()
        {
            try
            {
                if (!_box.Visible) _box.Visible = true;
                _box.Focus();
            }
            catch { }
        }

        private void SyncIdleBoxVisibility()
        {
            // 搜索框未聚焦且为空时隐藏原生不透明 TextBox，让整条搜索栏展现 100% 纯净晶透液态玻璃！
            if (!IsSearch || Tok.G.Opaque)
            {
                if (!_box.Visible) _box.Visible = true;
                return;
            }
            bool wantVisible = _box.Focused || HasText;
            if (_box.Visible != wantVisible) _box.Visible = wantVisible;
        }

        public void ClearText()
        {
            _box.Clear();
            _ripple.Trigger(Width - Height * 0.5f, Height * 0.5f, 440);
            Focus();
        }

        public void AppendChar(char ch)
        {
            try
            {
                if (!_box.Visible) _box.Visible = true;
                _box.Focus();
                _box.SelectionStart = _box.TextLength;
                _box.SelectedText = ch.ToString();
            }
            catch { }
        }

        private Color InnerFillColor()
        {
            if (Tok.G.Opaque) return Tok.P.Surface;
            return Tok.P.IsDark
                ? Tok.H("#192234")
                : Tok.H("#F4F8FD");
        }

        public override void ApplyTheme()
        {
            BackColor = Back;
            _box.Font = Tok.FBody;
            _box.BackColor = InnerFillColor();
            _box.ForeColor = Tok.P.TextPrimary;
            LayoutBox();
            Invalidate(ClientRectangle);
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_hover.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (_clearHover.Step(now)) c = true;
            if (_magSlide.Step(now)) c = true;
            if (_swell.Step(now)) c = true;
            if (_shimmer.Step(now)) c = true;
            if (_ripple.Step(now)) c = true;
            if (_clearDrop.Step(now))
            {
                LayoutBox();
                c = true;
            }
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hasPtr = true; _hover.To(1f, Tok.DurHover, Ease.Standard); }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hasPtr = false;
            _hover.To(0f, Tok.DurHover, Ease.Standard);
            _clearHover.To(0f, Tok.DurHover, Ease.Standard);
            Cursor = Cursors.IBeam;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;
            bool over = HasText && _clearRect.Contains(e.Location);
            _clearHover.To(over ? 1f : 0f, Tok.DurHover, Ease.Standard);
            Cursor = over ? Cursors.Hand : Cursors.IBeam;
            if (!Tok.G.Opaque) Invalidate(ClientRectangle);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (HasText && _clearRect.Contains(e.Location))
            {
                _box.Clear();
                _ripple.Trigger(e.X, e.Y, 440);
                Focus();
                return;
            }
            _ripple.Trigger(e.X, e.Y, 400);
            Focus();
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutBox(); }

        private Rectangle OuterPillRect()
        {
            int ring = Tok.Px(4);
            return Rectangle.Inflate(ClientRectangle, -ring, -ring);
        }

        private RectangleF BodyRectF(Rectangle outer)
        {
            float drop = Math.Max(0f, Math.Min(1.12f, _clearDrop.Value));
            float apart = outer.Height + Tok.Pf(7f);
            float shrink = apart * drop;
            float swell = Math.Max(0f, Math.Min(1.15f, _swell.Value)) * Tok.Pf(1.2f);
            float w = Math.Max(Tok.Pf(80f), outer.Width - shrink);
            return new RectangleF(outer.X - swell * 0.5f, outer.Y - swell * 0.5f, w + swell, outer.Height + swell);
        }

        private void LayoutBox()
        {
            Rectangle outer = OuterPillRect();
            if (outer.Width <= 8 || outer.Height <= 8) return;
            RectangleF body = BodyRectF(outer);
            int leftPad = IsSearch ? Tok.Px(38) : Tok.Px(14);
            int rightPad = Tok.Px(16);
            int boxH = Math.Max(Tok.Px(16), _box.PreferredHeight);
            _box.SetBounds(
                (int)Math.Round(body.X) + leftPad,
                outer.Y + (outer.Height - boxH) / 2,
                Math.Max(Tok.Px(20), (int)Math.Floor(body.Width) - leftPad - rightPad),
                boxH);

            _clearRect = new Rectangle(outer.Right - outer.Height, outer.Y, outer.Height, outer.Height);
            SyncIdleBoxVisibility();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width > 0 && ClientSize.Height > 0 && !Tok.G.Opaque) return;
            base.OnPaintBackground(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float h = _hover.Value, f = _focus.Value;
            float drop = Math.Max(0f, Math.Min(1.15f, _clearDrop.Value));

            Rectangle outer = OuterPillRect();
            if (outer.Width <= 4 || outer.Height <= 4) return;
            RectangleF bodyF = BodyRectF(outer);

            if (!Tok.G.Opaque)
            {
                Bitmap scene = EnsureSceneBmp(ClientSize.Width, ClientSize.Height);
                if (scene != null)
                {
                    using (Graphics sg = Graphics.FromImage(scene))
                    {
                        PaintControlBg(sg);
                    }
                    g.DrawImageUnscaled(scene, 0, 0);

                    float dropSz = outer.Height * (0.48f + 0.52f * Math.Min(1f, drop));
                    float dropCx = outer.Right - outer.Height * 0.5f;
                    float dropCy = outer.Y + outer.Height * 0.5f;
                    RectangleF dropF = new RectangleF(dropCx - dropSz * 0.5f, dropCy - dropSz * 0.5f, dropSz, dropSz);

                    // 柔和贴边投影（主胶囊 + 分离水滴同步投影）
                    LiquidLens.DrawCachedSquircleShadow(g, bodyF, bodyF.Height * 0.5f, Tok.P.IsDark ? 0.56f : 0.28f, 0f, Tok.Pf(3f));
                    if (drop > 0.15f)
                        LiquidLens.DrawCachedSquircleShadow(g, dropF, dropF.Height * 0.5f, (Tok.P.IsDark ? 0.50f : 0.26f) * Math.Min(1f, drop), 0f, Tok.Pf(3f));

                    // 真·高通透液态玻璃场材质（更晶莹清透、彻底消除浅底发灰边，复刻 bilalgursen/liquid-glass）
                    LensParams lp = LensParams.Default(Tok.P.IsDark);
                    lp.BevelWidth = 8.2f * Tok.Dpi;
                    lp.Refraction = (7.2f + 1.0f * f) * Tok.Dpi;
                    lp.Dispersion = 0.28f + 0.04f * f;
                    lp.Magnification = 1.045f;
                    lp.Frost = Tok.P.IsDark ? 0.28f : 0.34f;
                    lp.RimIntensity = 1.24f + 0.28f * f + 0.16f * h;
                    lp.Saturation = 1.42f;
                    if (_hasPtr) { lp.LightX = _ptr.X; lp.LightY = _ptr.Y; }

                    float bridgeK = Math.Max(0.8f, (1f - Math.Min(1f, drop * 1.15f)) * 22f * Tok.Dpi);
                    LiquidLens.DrawGooeySearchPill(g, scene, bodyF, dropF, drop, bridgeK, lp, 0f, 0f);

                    // 点击 / 清空玻璃水波涟漪
                    if (_ripple.Active)
                    {
                        Rectangle br = Rectangle.Round(bodyF);
                        using (GraphicsPath bp = Tok.Round(br, br.Height / 2))
                            Tok.DrawRipple(g, bp, br, _ripple);
                    }

                    // 极轻浅底微轮廓 + 聚焦柔亮内边 + 一次性棱镜流光掠边
                    if (!Tok.P.IsDark)
                    {
                        Rectangle or = Rectangle.Round(bodyF);
                        Tok.StrokeRound(g, or, or.Height / 2, Tok.Alpha(Tok.H("#0F172A"), 0.06f), 1f);
                    }
                    if (f > 0.02f)
                    {
                        Rectangle fr = Rectangle.Round(RectangleF.Inflate(bodyF, -1f, -1f));
                        Tok.StrokeRound(g, fr, fr.Height / 2, Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.50f : 0.94f) * f), 1.3f);
                    }
                    if (_shimmer.Busy)
                        LiquidLens.DrawPrismaticRingShimmer(g, bodyF, bodyF.Height * 0.5f, false, _shimmer.Value, 1f, Tok.P.IsDark);

                    // 将实时玻璃中心混合色同步给原生 TextBox，彻底消除矩形补丁
                    try
                    {
                        int sx = Math.Max(0, Math.Min(scene.Width - 1, (int)(bodyF.X + bodyF.Width * 0.5f)));
                        int sy = Math.Max(0, Math.Min(scene.Height - 1, (int)(bodyF.Y + bodyF.Height * 0.5f)));
                        Color sc = scene.GetPixel(sx, sy);
                        Color frostT = Tok.P.IsDark ? Color.FromArgb(202, 214, 236) : Color.FromArgb(252, 253, 255);
                        float fb = Tok.P.IsDark ? lp.Frost * 0.42f : lp.Frost * 0.68f;
                        Color blended = Color.FromArgb(255, Tok.Mix(sc, frostT, fb));
                        if (_box.BackColor != blended) _box.BackColor = blended;
                    }
                    catch { }

                    // 极简纯净放大镜（空闲无字优雅居中，聚焦/输入时弹簧滑移至左侧；彻底移除占位字与 Esc 框！）
                    if (IsSearch)
                    {
                        float slide = Math.Max(0f, Math.Min(1f, _magSlide.Value));
                        float leftCx = bodyF.X + Tok.Pf(23f);
                        float midCx = bodyF.X + bodyF.Width * 0.5f;
                        float magCx = midCx + (leftCx - midCx) * slide;
                        float magCy = bodyF.Y + bodyF.Height * 0.5f;
                        float magSc = 1.08f - 0.08f * slide + 0.04f * h;
                        Color ic = Tok.Mix(Tok.P.TextMuted, Tok.P.TextPrimary, Math.Max(f * 0.88f, h * 0.52f));
                        GraphicsState mgs = g.Save();
                        try
                        {
                            g.TranslateTransform(magCx, magCy);
                            g.ScaleTransform(magSc, magSc);
                            using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                            using (SolidBrush ib = new SolidBrush(ic))
                            {
                                sf.Alignment = StringAlignment.Center;
                                sf.LineAlignment = StringAlignment.Center;
                                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                                g.DrawString("\uE721", Tok.FIcon, ib, 0f, 0f, sf);
                            }
                        }
                        finally { g.Restore(mgs); }
                    }

                    // 右侧分离水滴内的清除图标（×）
                    if (drop > 0.35f)
                    {
                        float iconA = Math.Max(0f, Math.Min(1f, (drop - 0.35f) / 0.55f));
                        float ch = _clearHover.Value;
                        Color xc = Tok.Mix(Tok.P.TextSecondary, Tok.P.TextPrimary, ch);
                        GraphicsState gs = g.Save();
                        try
                        {
                            float sc = 0.55f + 0.45f * iconA;
                            g.TranslateTransform(dropCx, dropCy);
                            g.ScaleTransform(sc, sc);
                            using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                            using (SolidBrush tb = new SolidBrush(Tok.Alpha(xc, iconA * (0.76f + 0.24f * ch))))
                            {
                                sf.Alignment = StringAlignment.Center;
                                sf.LineAlignment = StringAlignment.Center;
                                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                                g.DrawString("\uE711", Tok.FIcon, tb, 0f, 0f, sf);
                            }
                        }
                        finally { g.Restore(gs); }
                    }
                    return;
                }
            }

            // 降级纯色绘制
            int rad = IsSearch ? outer.Height / 2 : Tok.Px(10);
            Tok.FillRound(g, outer, rad, Tok.P.Surface);
            Tok.StrokeRound(g, outer, rad, Tok.P.StrokeStrong, 1f);
            if (IsSearch)
            {
                Rectangle iconR = new Rectangle(outer.X + Tok.Px(10), outer.Y, Tok.Px(20), outer.Height);
                TextRenderer.DrawText(g, "\uE721", Tok.FIcon, iconR, Tok.P.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            if (HasText)
            {
                TextRenderer.DrawText(g, "\uE711", Tok.FIcon, _clearRect, Tok.P.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    // -------------------------------------------------------- Apple 液态玻璃开关 ---
    // 对标 iOS 26 / bilalgursen/liquid-glass Switch：
    // 静止为珠光磨砂玻璃圆钮，按住/拖动/切换飞行中膨胀为晶莹透明的光学折射水滴透镜
    internal sealed class PCheck : PFxControl
    {
        private readonly Anim _hover = new Anim(0f);
        private readonly Spring _pos = new Spring(0f, 360f, 24f);
        private readonly Spring _open = new Spring(0f, 400f, 21f);
        private readonly Spring _stretch = new Spring(0f, 440f, 24f);
        private readonly Anim _focus = new Anim(0f);
        private bool _checked;
        private bool _pressing;
        private bool _dragged;
        private int _dragStartX;
        private PointF _ptr;
        private bool _hasPtr;

        public event EventHandler CheckedChanged;

        public PCheck()
        {
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                _pos.To(value ? 1f : 0f, true);
                if (!Fx.ReducedMotion)
                {
                    _open.To(1f, true);
                    _stretch.Nudge(0.35f, 3.5f, true);
                }
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
                Invalidate(ClientRectangle);
            }
        }

        public void SetCheckedSilent(bool value)
        {
            _checked = value;
            _pos.Jump(value ? 1f : 0f);
            _open.Jump(0f);
            _stretch.Jump(0f);
            Invalidate(ClientRectangle);
        }

        private Rectangle TrackRect()
        {
            int tw = Tok.Px(46);
            int th = Tok.Px(22);
            return new Rectangle(ClientSize.Width - tw - Tok.Px(4), (ClientSize.Height - th) / 2, tw, th);
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_hover.Step(now)) c = true;
            if (_pos.Step(now)) c = true;
            // 飞行途中自动保持晶透水滴张开，落地后平滑回弹恢复珠光磨砂
            bool inFlight = Math.Abs(_pos.Value - _pos.Target) > 0.045f || Math.Abs(_pos.Velocity) > 0.55f;
            float wantOpen = (_pressing || inFlight) ? 1f : (_hover.Value > 0.5f ? 0.16f : 0f);
            if (Math.Abs(_open.Target - wantOpen) > 0.01f) _open.To(wantOpen, true);
            if (_open.Step(now)) c = true;
            if (_stretch.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hasPtr = true;
            _hover.To(1f, Tok.DurHover, Ease.Standard);
            if (!_pressing) _open.To(0.16f, true);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hasPtr = false;
            _hover.To(0f, Tok.DurHover, Ease.Standard);
            if (!_pressing) _open.To(0f, true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _pressing = true;
                _dragged = false;
                _dragStartX = e.X;
                _ptr = new PointF(e.X, e.Y);
                _hasPtr = true;
                _open.To(1f, true);
                _stretch.To(1f, true);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;
            if (_pressing)
            {
                if (!_dragged && Math.Abs(e.X - _dragStartX) >= Tok.Px(4))
                    _dragged = true;
                if (_dragged)
                {
                    Rectangle tr = TrackRect();
                    float span = Math.Max(1f, tr.Width - tr.Height);
                    float t = (e.X - (tr.X + tr.Height * 0.5f)) / span;
                    if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
                    _pos.To(t, true);
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                bool wasPress = _pressing;
                bool wasDrag = _dragged;
                _pressing = false;
                _dragged = false;
                _stretch.To(0f, true);
                if (wasPress)
                {
                    if (wasDrag)
                    {
                        bool next = _pos.Target >= 0.5f;
                        if (next != _checked) Checked = next;
                        else _pos.To(_checked ? 1f : 0f, true);
                        Focus();
                    }
                    else if (ClientRectangle.Contains(e.Location))
                    {
                        Checked = !Checked;
                        Focus();
                    }
                    else
                    {
                        _pos.To(_checked ? 1f : 0f, true);
                    }
                    _open.To(_hover.Value > 0.5f ? 0.16f : 0f, true);
                }
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _focus.To(1f, Tok.DurHover, Ease.Pop); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _focus.To(0f, Tok.DurHover, Ease.Standard); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width > 0 && ClientSize.Height > 0 && !Tok.G.Opaque) return;
            base.OnPaintBackground(e);
        }

        private void PaintTrackInto(Graphics g, Rectangle track, int tr, float p)
        {
            // 开关槽：关闭为半透灰玻璃，开启为 Apple 翠绿液态玻璃
            Color offTrack = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.16f) : Tok.Alpha(Tok.H("#101828"), 0.18f);
            Color onTrack = Tok.P.IsDark ? Tok.H("#30D158") : Tok.H("#24C852");
            Color trackFill = Tok.Mix(offTrack, onTrack, p);
            Tok.FillRound(g, track, tr, trackFill);

            // 槽内顶部轻柔内阴影，增强玻璃轨道纵深
            using (GraphicsPath gp = Tok.Round(track, tr))
            using (LinearGradientBrush ig = new LinearGradientBrush(
                new Point(track.X, track.Y), new Point(track.X, track.Bottom),
                Tok.Alpha(Color.Black, Tok.P.IsDark ? 0.22f : 0.12f),
                Tok.Alpha(Color.White, Tok.P.IsDark ? 0.04f : 0.18f)))
            {
                g.FillPath(ig, gp);
            }

            // 精致的 iOS 轨道微标（| / ○），水滴透镜滑过时会产生清晰的折射弯曲
            float cy = track.Y + track.Height * 0.5f;
            if (p > 0.08f)
            {
                float ix = track.X + Tok.Pf(10.5f);
                float ih = Tok.Pf(4.2f);
                using (Pen pen = new Pen(Tok.Alpha(Color.White, 0.72f * p), Math.Max(1.3f, Tok.Pf(1.6f))))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, ix, cy - ih, ix, cy + ih);
                }
            }
            if (p < 0.92f)
            {
                float rO = Tok.Pf(3.6f);
                float ox = track.Right - Tok.Pf(11.5f);
                Color oc = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.42f * (1f - p)) : Tok.Alpha(Tok.H("#1E293B"), 0.34f * (1f - p));
                using (Pen pen = new Pen(oc, Math.Max(1.2f, Tok.Pf(1.4f))))
                    g.DrawEllipse(pen, ox - rO, cy - rO, rO * 2f, rO * 2f);
            }

            Color trackBorder = Tok.Mix(
                Tok.P.IsDark ? Tok.Alpha(Color.White, 0.22f) : Tok.Alpha(Color.White, 0.72f),
                Tok.Alpha(Color.White, 0.46f), p);
            Tok.StrokeRound(g, track, tr, trackBorder, 1f);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float p = Math.Max(0f, Math.Min(1f, _pos.Value));
            float op = Math.Max(0f, Math.Min(1.25f, _open.Value));
            float st = Math.Max(0f, Math.Min(1.25f, _stretch.Value));
            float f = _focus.Value;

            Rectangle track = TrackRect();
            int tr = track.Height / 2;

            // 速度驱动弹性拉伸（来回甩动时水滴产生自然形变）
            float velStretch = Math.Min(Tok.Pf(4.5f), Math.Abs(_pos.Velocity) * Tok.Pf(0.55f));
            float pad = Tok.Pf(2f);
            float baseH = track.Height - pad * 2f;
            float baseW = baseH + Tok.Pf(2.5f);

            // 展开为液态透镜时，圆钮膨胀并轻微溢出轨道上下边缘（经典 Apple Liquid Glass 轮廓）
            float maxLensH = Math.Max(baseH, ClientSize.Height - Tok.Pf(5f));
            float knobH = Math.Min(maxLensH, baseH + Tok.Pf(6.5f) * op - velStretch * 0.22f);
            float knobW = baseW + Tok.Pf(8.5f) * Math.Max(op, st * 0.85f) + velStretch;

            float minCx = track.X + pad + baseW * 0.5f;
            float maxCx = track.Right - pad - baseW * 0.5f;
            float cx = minCx + (maxCx - minCx) * p;
            float cy = track.Y + track.Height * 0.5f;
            // 确保透镜完整落在控件客户区内不裁切
            float halfW = knobW * 0.5f;
            if (cx + halfW > ClientSize.Width - Tok.Pf(2f)) cx = ClientSize.Width - Tok.Pf(2f) - halfW;
            RectangleF knobF = new RectangleF(cx - halfW, cy - knobH * 0.5f, knobW, knobH);

            if (!Tok.G.Opaque)
            {
                Bitmap scene = EnsureSceneBmp(ClientSize.Width, ClientSize.Height);
                if (scene != null)
                {
                    using (Graphics sg = Graphics.FromImage(scene))
                    {
                        sg.SmoothingMode = SmoothingMode.AntiAlias;
                        sg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        PaintControlBg(sg);
                        PaintTrackInto(sg, track, tr, p);
                    }
                    g.DrawImageUnscaled(scene, 0, 0);

                    // 左侧文字保持原生 ClearType 锐利清晰
                    Rectangle textR = new Rectangle(0, 0, Math.Max(0, track.X - Tok.Px(10)), ClientSize.Height);
                    TextRenderer.DrawText(g, Text, Font, textR, Tok.P.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                    // 悬浮液态水滴投影 + 光学折射透镜
                    Rectangle shR = Rectangle.Round(knobF);
                    Tok.DrawShadow(g, shR, shR.Height / 2, 1, 0.55f + 0.35f * Math.Min(1f, op));

                    LensParams lp = LensParams.Default(Tok.P.IsDark);
                    lp.WhiteFrost = true;
                    lp.Frost = Math.Max(0.03f, Math.Min(0.95f, 0.94f - 0.91f * op));
                    lp.Refraction = (4.5f + 6.0f * op) * Tok.Dpi;
                    lp.Dispersion = 0.08f + 0.20f * op;
                    lp.Magnification = 1.04f + 0.16f * op;
                    lp.RimIntensity = 0.88f + 0.38f * op;
                    lp.Saturation = 1.38f;
                    if (_hasPtr) { lp.LightX = _ptr.X; lp.LightY = _ptr.Y; }
                    LiquidLens.Draw(g, scene, knobF, knobF.Height * 0.5f, lp);

                    PaintFocusRing(g, track, tr, false, f);
                    return;
                }
            }

            // 降级纯色绘制
            Rectangle textR2 = new Rectangle(0, 0, Math.Max(0, track.X - Tok.Px(10)), ClientSize.Height);
            TextRenderer.DrawText(g, Text, Font, textR2, Tok.P.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            PaintTrackInto(g, track, tr, p);
            Rectangle knob = Rectangle.Round(knobF);
            Tok.DrawShadow(g, knob, knob.Height / 2, 1, 0.65f);
            using (GraphicsPath kp = Tok.Round(knob, knob.Height / 2))
            using (LinearGradientBrush kb = new LinearGradientBrush(
                new Point(knob.X, knob.Y), new Point(knob.X, knob.Bottom),
                Color.White, Tok.H("#EDF2F8")))
            {
                g.FillPath(kb, kp);
                using (Pen pen = new Pen(Tok.Alpha(Color.White, 0.90f), 1f))
                    g.DrawPath(pen, kp);
            }
            PaintFocusRing(g, track, tr, false, f);
        }
    }

    // -------------------------------------------------------- Apple 液态玻璃分段器 ---
    // 对标 bilalgursen/liquid-glass GlassTabs：
    // 弹簧游走透明放大镜胶囊，支持点击与按住左右拖拽，划过文字时真实折射放大与棱镜色散
    internal sealed class PSegmented : PFxControl
    {
        private readonly string[] _labels;
        private readonly Spring _thumbX = new Spring(0f, 390f, 26f);
        private readonly Spring _thumbW = new Spring(60f, 390f, 26f);
        private readonly Spring _open = new Spring(0f, 420f, 23f);
        private readonly Anim _focus = new Anim(0f);
        private int _selected;
        private int _hover = -1;
        private bool _initialized;
        private bool _pressing;
        private bool _dragging;
        private int _dragStartX;
        private float _dragGrabOffset;
        private PointF _ptr;
        private bool _hasPtr;

        public event EventHandler SelectedIndexChanged;

        public PSegmented(params string[] labels)
        {
            _labels = labels ?? new string[0];
            Cursor = Cursors.Hand;
            TabStop = true;
            Font = Tok.FCaption;
        }

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                if (_labels.Length == 0) return;
                int v = Math.Max(0, Math.Min(_labels.Length - 1, value));
                bool changed = (v != _selected);
                _selected = v;
                MoveThumb(false);
                if (changed && !Fx.ReducedMotion) _open.To(1f, true);
                if (changed && SelectedIndexChanged != null)
                    SelectedIndexChanged(this, EventArgs.Empty);
                Invalidate(ClientRectangle);
            }
        }

        public void SetIndexSilent(int value)
        {
            if (_labels.Length == 0) return;
            _selected = Math.Max(0, Math.Min(_labels.Length - 1, value));
            MoveThumb(true);
            _open.Jump(0f);
            Invalidate(ClientRectangle);
        }

        private Rectangle SegRect(int idx)
        {
            int pad = Tok.Px(3);
            int n = Math.Max(1, _labels.Length);
            float segW = (ClientSize.Width - pad * 2) / (float)n;
            int x = pad + (int)Math.Round(idx * segW);
            int nextX = pad + (int)Math.Round((idx + 1) * segW);
            return new Rectangle(x, pad, Math.Max(4, nextX - x), Math.Max(4, ClientSize.Height - pad * 2));
        }

        private void MoveThumb(bool instant)
        {
            if (_labels.Length == 0 || ClientSize.Width <= 4) return;
            Rectangle r = SegRect(_selected);
            if (instant || !_initialized)
            {
                _thumbX.Jump(r.X);
                _thumbW.Jump(r.Width);
                _initialized = true;
            }
            else
            {
                _thumbX.To(r.X, true);
                _thumbW.To(r.Width, true);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            MoveThumb(true);
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_thumbX.Step(now)) c = true;
            if (_thumbW.Step(now)) c = true;
            bool inFlight = Math.Abs(_thumbX.Velocity) > 22f || Math.Abs(_thumbX.Value - _thumbX.Target) > 2f;
            float wantOpen = (_pressing || inFlight) ? 1f : 0f;
            if (Math.Abs(_open.Target - wantOpen) > 0.01f) _open.To(wantOpen, true);
            if (_open.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;

            int h = -1;
            for (int i = 0; i < _labels.Length; i++)
                if (SegRect(i).Contains(e.Location)) { h = i; break; }

            if (_pressing && _labels.Length > 0)
            {
                if (!_dragging && Math.Abs(e.X - _dragStartX) >= Tok.Px(4))
                    _dragging = true;
                if (_dragging)
                {
                    int pad = Tok.Px(3);
                    float w = _thumbW.Value;
                    float minX = pad;
                    float maxX = Math.Max(minX, ClientSize.Width - pad - w);
                    float tx = e.X - _dragGrabOffset;
                    if (tx < minX) tx = minX; else if (tx > maxX) tx = maxX;
                    _thumbX.To(tx, true);
                    Invalidate(ClientRectangle);
                }
            }

            if (h != _hover) { _hover = h; Invalidate(ClientRectangle); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            _hasPtr = false;
            Invalidate(ClientRectangle);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _labels.Length == 0) return;
            Focus();
            _pressing = true;
            _dragging = false;
            _dragStartX = e.X;
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;
            _open.To(1f, true);

            Rectangle cur = SegRect(_selected);
            if (e.X >= _thumbX.Value && e.X <= _thumbX.Value + _thumbW.Value)
                _dragGrabOffset = e.X - _thumbX.Value;
            else
                _dragGrabOffset = cur.Width * 0.5f;

            for (int i = 0; i < _labels.Length; i++)
            {
                if (SegRect(i).Contains(e.Location))
                {
                    if (i != _selected) SelectedIndex = i;
                    break;
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (_pressing)
            {
                bool wasDrag = _dragging;
                _pressing = false;
                _dragging = false;
                if (wasDrag && _labels.Length > 0)
                {
                    float center = _thumbX.Target + _thumbW.Value * 0.5f;
                    int best = _selected;
                    float bestDist = float.MaxValue;
                    for (int i = 0; i < _labels.Length; i++)
                    {
                        Rectangle sr = SegRect(i);
                        float d = Math.Abs(center - (sr.X + sr.Width * 0.5f));
                        if (d < bestDist) { bestDist = d; best = i; }
                    }
                    if (best != _selected) SelectedIndex = best;
                    else MoveThumb(false);
                }
                _open.To(0f, true);
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _focus.To(1f, Tok.DurHover, Ease.Pop); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _focus.To(0f, Tok.DurHover, Ease.Standard); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left && _selected > 0) { SelectedIndex = _selected - 1; e.Handled = true; }
            else if (e.KeyCode == Keys.Right && _selected < _labels.Length - 1) { SelectedIndex = _selected + 1; e.Handled = true; }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width > 0 && ClientSize.Height > 0 && !Tok.G.Opaque) return;
            base.OnPaintBackground(e);
        }

        private void PaintSegmentedScene(Graphics g, Rectangle outer, int rad, RectangleF thumbF, float op)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            PaintControlBg(g);

            // 玻璃凹槽底
            Color trackBg = Tok.P.IsDark ? Tok.Alpha(Color.Black, 0.32f) : Tok.Alpha(Tok.H("#101828"), 0.09f);
            Color trackBorder = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.14f) : Tok.Alpha(Color.White, 0.68f);
            Tok.FillRound(g, outer, rad, trackBg);
            Tok.StrokeRound(g, outer, rad, trackBorder, 1f);

            // 在文字下方铺一层跟随透镜游走的轻柔柔光背衬，让透明透镜下的文字对比度始终极高
            if (!Tok.G.Opaque)
            {
                Rectangle glowR = Rectangle.Round(thumbF);
                int gr = Math.Max(2, glowR.Height / 2);
                Color backGlow = Tok.P.IsDark
                    ? Tok.Alpha(Color.White, 0.14f - 0.04f * Math.Min(1f, op))
                    : Tok.Alpha(Color.White, 0.78f - 0.22f * Math.Min(1f, op));
                Tok.FillRound(g, glowR, gr, backGlow);
            }

            // 分段文案（用 GDI+ 抗锯齿绘制，供光学透镜平滑放大与折射弯曲）
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;

                for (int i = 0; i < _labels.Length; i++)
                {
                    Rectangle sr = SegRect(i);
                    bool sel = (i == _selected);
                    Color fg = sel ? Tok.P.TextPrimary : (i == _hover ? Tok.P.TextPrimary : Tok.P.TextMuted);
                    Font font = sel ? Tok.FBodyStrong : Tok.FCaption;
                    using (SolidBrush br = new SolidBrush(fg))
                        g.DrawString(_labels[i], font, br, new RectangleF(sr.X, sr.Y, sr.Width, sr.Height), sf);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (_labels.Length == 0 || ClientSize.Width <= 4 || ClientSize.Height <= 4) return;
            if (!_initialized) MoveThumb(true);

            Rectangle outer = new Rectangle(1, 1, ClientSize.Width - 3, ClientSize.Height - 3);
            int rad = outer.Height / 2;

            float op = Math.Max(0f, Math.Min(1.2f, _open.Value));
            float velStretch = Math.Min(Tok.Pf(10f), Math.Abs(_thumbX.Velocity) * 0.015f);
            float pad = Tok.Pf(3f);
            float baseH = Math.Max(4f, ClientSize.Height - pad * 2f);
            float maxH = Math.Max(baseH, ClientSize.Height - Tok.Pf(2f));
            float th = Math.Min(maxH, baseH + Tok.Pf(2.4f) * op - velStretch * 0.10f);
            float tw = Math.Max(12f, _thumbW.Value + Tok.Pf(3.5f) * op + velStretch);
            float cx = _thumbX.Value + _thumbW.Value * 0.5f;
            float minCx = Tok.Pf(2f) + tw * 0.5f;
            float maxCx = ClientSize.Width - Tok.Pf(2f) - tw * 0.5f;
            if (maxCx > minCx)
            {
                if (cx < minCx) cx = minCx; else if (cx > maxCx) cx = maxCx;
            }
            RectangleF thumbF = new RectangleF(cx - tw * 0.5f, (ClientSize.Height - th) * 0.5f, tw, th);

            if (!Tok.G.Opaque)
            {
                Bitmap scene = EnsureSceneBmp(ClientSize.Width, ClientSize.Height);
                if (scene != null)
                {
                    using (Graphics sg = Graphics.FromImage(scene))
                        PaintSegmentedScene(sg, outer, rad, thumbF, op);

                    g.DrawImageUnscaled(scene, 0, 0);

                    // 悬浮投影 + 真实光学放大折射玻璃胶囊
                    Rectangle shR = Rectangle.Round(thumbF);
                    Tok.DrawShadow(g, shR, shR.Height / 2, 1, (Tok.P.IsDark ? 0.65f : 0.45f) + 0.25f * op);

                    LensParams lp = LensParams.Default(Tok.P.IsDark);
                    lp.WhiteFrost = false;
                    // 窄倒角：确保胶囊中心文字 100% 清晰锐利，仅在胶囊外圈与文字穿过边缘时产生真实折射弯曲与微色散
                    lp.BevelWidth = (4.6f + 2.2f * op) * Tok.Dpi;
                    lp.Frost = Tok.P.IsDark ? Math.Max(0.03f, 0.12f - 0.09f * op) : Math.Max(0.03f, 0.12f - 0.09f * op);
                    lp.Refraction = (2.6f + 3.4f * op) * Tok.Dpi;
                    lp.Dispersion = 0.06f + 0.10f * op;
                    lp.Magnification = 1.03f + 0.09f * op;
                    lp.RimIntensity = 0.96f + 0.26f * op;
                    lp.Saturation = 1.20f;
                    if (_hasPtr) { lp.LightX = _ptr.X; lp.LightY = _ptr.Y; }
                    LiquidLens.Draw(g, scene, thumbF, thumbF.Height * 0.5f, lp);

                    PaintFocusRing(g, outer, rad, false, _focus.Value);
                    return;
                }
            }

            // 降级纯色绘制
            Color trackBg2 = Tok.P.IsDark ? Tok.Alpha(Color.Black, 0.30f) : Tok.Alpha(Tok.H("#101828"), 0.08f);
            Color trackBorder2 = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.14f) : Tok.Alpha(Color.White, 0.65f);
            Tok.FillRound(g, outer, rad, trackBg2);
            Tok.StrokeRound(g, outer, rad, trackBorder2, 1f);
            Rectangle thumb = Rectangle.Round(thumbF);
            int tr = thumb.Height / 2;
            Tok.DrawShadow(g, thumb, tr, 1, Tok.P.IsDark ? 0.65f : 0.45f);
            using (GraphicsPath tp = Tok.Round(thumb, tr))
            using (LinearGradientBrush tb = new LinearGradientBrush(
                new Point(thumb.X, thumb.Y), new Point(thumb.X, thumb.Bottom),
                Tok.P.IsDark ? Tok.Alpha(Color.White, 0.24f) : Tok.Alpha(Color.White, 0.92f),
                Tok.P.IsDark ? Tok.Alpha(Color.White, 0.12f) : Tok.Alpha(Color.White, 0.68f)))
            {
                g.FillPath(tb, tp);
                using (Pen pen = new Pen(Tok.Alpha(Color.White, Tok.P.IsDark ? 0.30f : 0.96f), 1f))
                    g.DrawPath(pen, tp);
            }
            for (int i = 0; i < _labels.Length; i++)
            {
                Rectangle sr = SegRect(i);
                bool sel = (i == _selected);
                Color fg = sel ? Tok.P.TextPrimary : (i == _hover ? Tok.P.TextPrimary : Tok.P.TextMuted);
                TextRenderer.DrawText(g, _labels[i], sel ? Tok.FBodyStrong : Tok.FCaption, sr, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
            PaintFocusRing(g, outer, rad, false, _focus.Value);
        }
    }

    // ------------------------------------------------------------ 单选框（兼容保留） ---
    internal sealed class PRadio : PFxControl
    {
        private readonly Anim _hover = new Anim(0f);
        private readonly Anim _mark = new Anim(0f);
        private readonly Anim _focus = new Anim(0f);
        private bool _checked;
        private PRadioGroup _group;

        public PRadio() { Cursor = Cursors.Hand; TabStop = true; }
        public PRadioGroup Group { get { return _group; } set { _group = value; } }

        public bool Checked
        {
            get { return _checked; }
            set { SetChecked(value, false); }
        }

        private void SetChecked(bool value, bool fromUser)
        {
            if (_checked == value) return;
            _checked = value;
            _mark.To(value ? 1f : 0f, 200, Ease.Pop);
            if (value && _group != null) _group.OnChecked(this, fromUser);
            Invalidate(ClientRectangle);
            if (fromUser) RaiseChanged();
        }

        public event EventHandler CheckedChanged;
        internal void RaiseChanged() { if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_hover.Step(now)) c = true;
            if (_mark.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(1f, Tok.DurHover, Ease.Standard); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.To(0f, Tok.DurHover, Ease.Standard); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location)) { Focus(); SetChecked(true, true); }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _focus.To(1f, Tok.DurHover, Ease.Pop); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _focus.To(0f, Tok.DurHover, Ease.Standard); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space) { SetChecked(true, true); e.Handled = true; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = _hover.Value, m = _mark.Value, f = _focus.Value;

            int box = Tok.Px(18);
            int rad = box / 2;
            Rectangle b = new Rectangle(Tok.Px(4), (ClientSize.Height - box) / 2, box, box);
            Color fill = m > 0.01f ? Tok.P.AccentRing : Tok.Mix(Color.Transparent, Tok.P.Sunken, h);
            if (fill.A > 0) Tok.FillRound(g, b, rad, fill);
            Tok.StrokeRound(g, b, rad, m > 0.01f ? Tok.P.AccentRing : Tok.Mix(Tok.P.StrokeStrong, Tok.P.TextMuted, h),
                Math.Max(1f, Tok.Pf(1.5f)));

            if (m > 0.01f)
            {
                int dot = (int)Math.Round(Tok.Px(7) * (0.4f + 0.6f * m));
                Rectangle dr = new Rectangle(b.X + (b.Width - dot) / 2, b.Y + (b.Height - dot) / 2, dot, dot);
                Tok.FillRound(g, dr, dot / 2, Color.FromArgb((int)(255 * m), Tok.P.OnAccent));
            }

            int tx = b.Right + Tok.Px(10);
            Rectangle tr = new Rectangle(tx, 0, Math.Max(0, ClientSize.Width - tx - Tok.Px(4)), ClientSize.Height);
            TextRenderer.DrawText(g, Text, Font, tr, Tok.P.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            PaintFocusRing(g, Rectangle.Inflate(b, Tok.Px(2), Tok.Px(2)), rad + Tok.Px(2), false, f);
        }
    }

    internal sealed class PRadioGroup
    {
        private readonly List<PRadio> _items = new List<PRadio>();
        public event EventHandler Changed;
        public void Add(PRadio r) { if (r == null) return; r.Group = this; _items.Add(r); }
        public IList<PRadio> Items { get { return _items; } }
        public PRadio Selected { get { foreach (PRadio r in _items) if (r.Checked) return r; return null; } }
        public int SelectedIndex
        {
            get { for (int i = 0; i < _items.Count; i++) if (_items[i].Checked) return i; return -1; }
            set
            {
                for (int i = 0; i < _items.Count; i++) _items[i].Checked = (i == value);
                if (Changed != null) Changed(this, EventArgs.Empty);
            }
        }
        internal void OnChecked(PRadio r, bool raiseChanged)
        {
            foreach (PRadio o in _items) if (o != r && o.Checked) o.Checked = false;
            if (raiseChanged && Changed != null) Changed(this, EventArgs.Empty);
        }
    }

    // -------------------------------------------------------------- 液态玻璃滑块 ---
    // 对标 bilalgursen/liquid-glass RangeSlider：
    // 静止为珠光玻璃胶囊，按住拖拽时膨胀为晶透宽透镜，实时折射弯曲下方蓝色滑轨与刻度并带速度拉伸
    internal sealed class PSlider : PFxControl
    {
        private readonly Spring _valSpring = new Spring(0f, 380f, 26f);
        private readonly Spring _open = new Spring(0f, 400f, 21f);
        private readonly Spring _velStretch = new Spring(0f, 320f, 20f);
        private readonly Anim _focus = new Anim(0f);
        private int _min = 24, _max = 128, _value = 56;
        private bool _dragging, _hover, _initialized;
        private PointF _ptr;
        private bool _hasPtr;

        public event EventHandler ValueChanged;

        public PSlider() { Cursor = Cursors.Hand; TabStop = true; }

        public int Minimum
        {
            get { return _min; }
            set { _min = value; SyncValSpring(true); Invalidate(ClientRectangle); }
        }
        public int Maximum
        {
            get { return _max; }
            set { _max = value; SyncValSpring(true); Invalidate(ClientRectangle); }
        }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                bool changed = (v != _value);
                _value = v;
                SyncValSpring(!_initialized);
                if (changed && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
                Invalidate(ClientRectangle);
            }
        }

        private float NormalizedVal()
        {
            return (_value - _min) / (float)Math.Max(1, _max - _min);
        }

        private void SyncValSpring(bool instant)
        {
            float t = NormalizedVal();
            if (instant || !_initialized)
            {
                _valSpring.Jump(t);
                _initialized = true;
            }
            else
            {
                _valSpring.To(t, true);
            }
        }

        private void UpdateOpen()
        {
            _open.To(_dragging ? 1f : (_hover ? 0.36f : 0f), true);
            if (!_dragging) _velStretch.To(0f, true);
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_valSpring.Step(now)) c = true;
            float speedStretch = Math.Min(1f, Math.Abs(_valSpring.Velocity) * 0.24f);
            float wantStretch = _dragging ? speedStretch : 0f;
            if (Math.Abs(_velStretch.Target - wantStretch) > 0.01f) _velStretch.To(wantStretch, true);
            if (_velStretch.Step(now)) c = true;
            if (_open.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true;
            _hasPtr = true;
            UpdateOpen();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            _hasPtr = false;
            UpdateOpen();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _focus.To(1f, Tok.DurHover, Ease.Pop); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _focus.To(0f, Tok.DurHover, Ease.Standard); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;
            UpdateOpen();
            Focus();
            SetFromX(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;
            if (_dragging) SetFromX(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;
            _dragging = false;
            UpdateOpen();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Left) { Value--; e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { Value++; e.Handled = true; }
            else if (e.KeyCode == Keys.PageDown) { Value -= 8; e.Handled = true; }
            else if (e.KeyCode == Keys.PageUp) { Value += 8; e.Handled = true; }
        }

        private void SetFromX(int x)
        {
            int pad = Tok.Px(22);
            int w = Math.Max(1, ClientSize.Width - pad * 2);
            float t = (x - pad) / (float)w;
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            Value = _min + (int)Math.Round(t * (_max - _min));
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width > 0 && ClientSize.Height > 0 && !Tok.G.Opaque) return;
            base.OnPaintBackground(e);
        }

        private void PaintTrackScene(Graphics g, Rectangle track, int trackH, float t)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            PaintControlBg(g);

            Color emptyC = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.16f) : Tok.Alpha(Tok.H("#101828"), 0.14f);
            Tok.FillRound(g, track, trackH, emptyC);

            // 精致轨道刻度微点（透镜滑过时呈现极清晰的光学弯曲与放大）
            int ticks = 9;
            float tickW = Math.Max(1f, Tok.Pf(1.2f));
            Color tickC = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.22f) : Tok.Alpha(Tok.H("#1E293B"), 0.18f);
            using (Pen tp = new Pen(tickC, tickW))
            {
                for (int i = 1; i < ticks; i++)
                {
                    float tx = track.X + track.Width * (i / (float)ticks);
                    g.DrawLine(tp, tx, track.Y - Tok.Pf(3.2f), tx, track.Bottom + Tok.Pf(3.2f));
                }
            }

            int fillW = (int)Math.Round(track.Width * t);
            if (fillW > 1)
            {
                Rectangle fill = new Rectangle(track.X, track.Y, fillW, track.Height);
                using (GraphicsPath fp = Tok.Round(fill, trackH))
                using (LinearGradientBrush fb = new LinearGradientBrush(
                    new Point(track.X, track.Y), new Point(track.Right, track.Y),
                    Tok.H("#38A6FF"), Tok.H("#0066EE")))
                {
                    g.FillPath(fb, fp);
                    // 轨道上部微妙亮线，增强玻璃透镜折射时的光感层次
                    using (Pen hl = new Pen(Tok.Alpha(Color.White, 0.35f), 1f))
                        g.DrawLine(hl, fill.X + trackH * 0.5f, fill.Y + 1f, Math.Max(fill.X + trackH * 0.5f, fill.Right - 1f), fill.Y + 1f);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (!_initialized) SyncValSpring(true);

            int pad = Tok.Px(22);
            int cy = ClientSize.Height / 2;
            int trackH = Math.Max(5, Tok.Px(6));
            Rectangle track = new Rectangle(pad, cy - trackH / 2, Math.Max(1, ClientSize.Width - pad * 2), trackH);

            float t = Math.Max(0f, Math.Min(1f, _valSpring.Value));
            float op = Math.Max(0f, Math.Min(1.25f, _open.Value));
            float vs = Math.Max(0f, Math.Min(1.1f, _velStretch.Value));
            float cx = track.X + track.Width * t;

            // 静止 24×16 珠光胶囊 → 拖拽 40×24 晶透光学折射透镜 + 速度挤压拉伸
            float baseW = Tok.Pf(24f);
            float baseH = Tok.Pf(16f);
            float maxH = Math.Max(baseH, ClientSize.Height - Tok.Pf(4f));
            float thumbW = baseW + Tok.Pf(16f) * op + Tok.Pf(6f) * vs;
            float thumbH = Math.Min(maxH, baseH + Tok.Pf(8f) * op - Tok.Pf(2.2f) * vs);
            float halfW = thumbW * 0.5f;
            if (cx - halfW < Tok.Pf(2f)) cx = Tok.Pf(2f) + halfW;
            if (cx + halfW > ClientSize.Width - Tok.Pf(2f)) cx = ClientSize.Width - Tok.Pf(2f) - halfW;
            RectangleF thumbF = new RectangleF(cx - halfW, cy - thumbH * 0.5f, thumbW, thumbH);

            if (!Tok.G.Opaque)
            {
                Bitmap scene = EnsureSceneBmp(ClientSize.Width, ClientSize.Height);
                if (scene != null)
                {
                    using (Graphics sg = Graphics.FromImage(scene))
                        PaintTrackScene(sg, track, trackH, t);

                    g.DrawImageUnscaled(scene, 0, 0);

                    Rectangle shR = Rectangle.Round(thumbF);
                    Tok.DrawShadow(g, shR, shR.Height / 2, 1, 0.58f + 0.34f * Math.Min(1f, op));

                    LensParams lp = LensParams.Default(Tok.P.IsDark);
                    lp.WhiteFrost = true;
                    lp.Frost = Math.Max(0.03f, Math.Min(0.95f, 0.94f - 0.91f * op));
                    lp.Refraction = (4.2f + 4.8f * op) * Tok.Dpi;
                    lp.Dispersion = 0.08f + 0.17f * op;
                    lp.Magnification = 1.04f + 0.16f * op;
                    lp.RimIntensity = 0.88f + 0.38f * op;
                    lp.Saturation = 1.32f;
                    if (_hasPtr) { lp.LightX = _ptr.X; lp.LightY = _ptr.Y; }
                    LiquidLens.Draw(g, scene, thumbF, thumbF.Height * 0.5f, lp);

                    PaintFocusRing(g, Rectangle.Inflate(shR, Tok.Px(2), Tok.Px(2)), shR.Height / 2, false, _focus.Value);
                    return;
                }
            }

            // 降级纯色绘制
            PaintTrackScene(g, track, trackH, t);
            Rectangle thumb = Rectangle.Round(thumbF);
            Tok.DrawShadow(g, thumb, thumb.Height / 2, 1, 0.85f);
            using (GraphicsPath tp = Tok.Round(thumb, thumb.Height / 2))
            using (LinearGradientBrush tb = new LinearGradientBrush(
                new Point(thumb.X, thumb.Y), new Point(thumb.X, thumb.Bottom),
                Color.White, Tok.H("#EBF0F7")))
            using (Pen pen = new Pen(Tok.Alpha(Color.White, 0.90f), Math.Max(1f, Tok.Pf(1f))))
            {
                g.FillPath(tb, tp);
                g.DrawPath(pen, tp);
            }
            PaintFocusRing(g, Rectangle.Inflate(thumb, Tok.Px(2), Tok.Px(2)), thumb.Height / 2, false, _focus.Value);
        }
    }

    // -------------------------------------------------------- 数字步进器 ---
    internal sealed class PStepper : PFxControl
    {
        private readonly Anim _hoverMinus = new Anim(0f);
        private readonly Anim _hoverPlus = new Anim(0f);
        private readonly Anim _focus = new Anim(0f);
        private int _min = 1, _max = 20, _value = 7;
        public int Step = 1;
        private int _hot = -1;

        public event EventHandler ValueChanged;

        public PStepper() { TabStop = true; }

        public int Minimum { get { return _min; } set { _min = value; } }
        public int Maximum { get { return _max; } set { _max = value; } }

        public int Value
        {
            get { return _value; }
            set
            {
                int v = Math.Max(_min, Math.Min(_max, value));
                if (v == _value) return;
                _value = v;
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
                Invalidate(ClientRectangle);
            }
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_hoverMinus.Step(now)) c = true;
            if (_hoverPlus.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        private Rectangle MinusRect()
        {
            int w = Tok.Px(26);
            return new Rectangle(Tok.Px(2), Tok.Px(2), w, ClientSize.Height - Tok.Px(4));
        }

        private Rectangle PlusRect()
        {
            int w = Tok.Px(26);
            return new Rectangle(ClientSize.Width - w - Tok.Px(2), Tok.Px(2), w, ClientSize.Height - Tok.Px(4));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hot = MinusRect().Contains(e.Location) ? 0 : (PlusRect().Contains(e.Location) ? 1 : -1);
            if (hot != _hot)
            {
                _hot = hot;
                _hoverMinus.To(hot == 0 ? 1f : 0f, Tok.DurHover, Ease.Standard);
                _hoverPlus.To(hot == 1 ? 1f : 0f, Tok.DurHover, Ease.Standard);
                Cursor = hot >= 0 ? Cursors.Hand : Cursors.Default;
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hot = -1;
            _hoverMinus.To(0f, Tok.DurHover, Ease.Standard);
            _hoverPlus.To(0f, Tok.DurHover, Ease.Standard);
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            int st = Math.Max(1, Step);
            if (MinusRect().Contains(e.Location)) Value -= st;
            else if (PlusRect().Contains(e.Location)) Value += st;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int st = Math.Max(1, Step);
            if (e.Delta > 0) Value += st;
            else if (e.Delta < 0) Value -= st;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _focus.To(1f, Tok.DurHover, Ease.Pop); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _focus.To(0f, Tok.DurHover, Ease.Standard); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int st = Math.Max(1, Step);
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Right) { Value += st; e.Handled = true; }
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Left) { Value -= st; e.Handled = true; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(1, 1, ClientSize.Width - 3, ClientSize.Height - 3);
            int rad = r.Height / 2;

            Color bg = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.10f) : Tok.Alpha(Color.White, 0.56f);
            Color border = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.22f) : Tok.Alpha(Color.White, 0.85f);
            if (Tok.G.Opaque) { bg = Tok.P.Sunken; border = Tok.P.StrokeStrong; }
            Tok.FillRound(g, r, rad, bg);
            Tok.StrokeRound(g, r, rad, border, 1f);

            Rectangle mr = MinusRect(), pr = PlusRect();
            Color hl = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.18f) : Tok.Alpha(Tok.H("#101828"), 0.08f);
            if (_hoverMinus.Value > 0.01f) Tok.FillRound(g, mr, mr.Height / 2, Tok.Alpha(hl, _hoverMinus.Value));
            if (_hoverPlus.Value > 0.01f) Tok.FillRound(g, pr, pr.Height / 2, Tok.Alpha(hl, _hoverPlus.Value));

            int cy = ClientSize.Height / 2;
            float s = Tok.Pf(4.5f);
            using (Pen pen = new Pen(Tok.P.TextPrimary, Math.Max(1.5f, Tok.Pf(1.6f))))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                int mx = mr.X + mr.Width / 2, px = pr.X + pr.Width / 2;
                g.DrawLine(pen, mx - s, cy, mx + s, cy);
                g.DrawLine(pen, px - s, cy, px + s, cy);
                g.DrawLine(pen, px, cy - s, px, cy + s);
            }

            Rectangle tr = new Rectangle(mr.Right, 0, Math.Max(1, pr.Left - mr.Right), ClientSize.Height);
            TextRenderer.DrawText(g, _value.ToString(), Tok.FBodyStrong, tr, Tok.P.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            PaintFocusRing(g, r, rad, false, _focus.Value);
        }
    }

    // ------------------------------------------------------------ 液态玻璃条 ---
    // 顶部工具栏 / 底部状态栏：共享主窗体氛围底图 + 超透玻璃表面 + 自绘文字（零不透明 Label 补丁）
    internal sealed class GlassBar : PFxControl
    {
        public bool EdgeAtBottom = true;   // true = 顶栏；false = 状态栏
        public Image IconImage;
        public string TitleText = "";      // 顶栏标题（直接自绘，彻底透明无色块）
        public string LeftStatus = "";     // 状态栏左侧文字
        public string RightStatus = "";    // 状态栏右侧提示

        public GlassBar()
        {
            UseBackdropSlice = true;
            Backdrop = Tok.P.CanvasBg;
        }

        public override void ApplyTheme()
        {
            Backdrop = Tok.P.CanvasBg;
            Invalidate(ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            if (Tok.G.Opaque)
            {
                using (SolidBrush br = new SolidBrush(Tok.P.Surface))
                    g.FillRectangle(br, ClientRectangle);
            }

            if (IconImage != null)
            {
                int sz = Tok.Px(26);
                Rectangle ir = new Rectangle(Tok.Px(18), (Height - sz) / 2, sz, sz);
                using (GraphicsPath sq = Tok.Squircle(ir, Tok.Px(7)))
                using (TextureBrush tb = new TextureBrush(IconImage, WrapMode.Clamp))
                {
                    tb.TranslateTransform(ir.X, ir.Y);
                    tb.ScaleTransform(ir.Width / (float)Math.Max(1, IconImage.Width),
                                      ir.Height / (float)Math.Max(1, IconImage.Height));
                    g.FillPath(tb, sq);
                }
            }

            if (!string.IsNullOrEmpty(TitleText))
            {
                int tx = Tok.Px(18) + Tok.Px(26) + Tok.Px(10);
                Rectangle tr = new Rectangle(tx, 0, Tok.Px(160), Height);
                TextRenderer.DrawText(g, TitleText, Tok.FHeadingM, tr, Tok.P.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            if (!EdgeAtBottom)
            {
                // 底部改为居左轻盈状态玻璃微胶囊 + 居右 Toast 胶囊，告别呆板老旧状态条
                int sp = Tok.Px(18);
                int ph = Tok.Px(22);
                int py = (Height - ph) / 2;
                if (!string.IsNullOrEmpty(LeftStatus))
                {
                    int lw = Math.Min(Tok.Px(260), TextRenderer.MeasureText(LeftStatus, Tok.FCaption).Width + Tok.Px(20));
                    Rectangle lp = new Rectangle(sp, py, lw, ph);
                    if (!Tok.G.Opaque)
                    {
                        Tok.FillRound(g, lp, ph / 2, Tok.P.IsDark ? Tok.Alpha(Color.White, 0.08f) : Tok.Alpha(Color.White, 0.56f));
                        Tok.StrokeRound(g, lp, ph / 2, Tok.P.IsDark ? Tok.Alpha(Color.White, 0.16f) : Tok.Alpha(Color.White, 0.82f), 1f);
                    }
                    TextRenderer.DrawText(g, LeftStatus, Tok.FCaption, lp, Tok.P.TextMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                if (!string.IsNullOrEmpty(RightStatus))
                {
                    int rw = Math.Min(Math.Max(Tok.Px(80), Width - sp * 2 - Tok.Px(276)),
                        TextRenderer.MeasureText(RightStatus, Tok.FCaption).Width + Tok.Px(24));
                    Rectangle rp = new Rectangle(Width - sp - rw, py, rw, ph);
                    if (!Tok.G.Opaque)
                    {
                        Tok.FillRound(g, rp, ph / 2, Tok.P.IsDark ? Tok.Alpha(Color.White, 0.11f) : Tok.Alpha(Color.White, 0.72f));
                        Tok.StrokeRound(g, rp, ph / 2, Tok.P.IsDark ? Tok.Alpha(Color.White, 0.22f) : Tok.Alpha(Color.White, 0.90f), 1f);
                    }
                    TextRenderer.DrawText(g, RightStatus, Tok.FCaption, rp, Tok.P.TextPrimary,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                }
            }

            if (Tok.G.Opaque)
            {
                if (EdgeAtBottom) Tok.Hairline(g, 0, Height - 1, Width, Height - 1);
                else Tok.Hairline(g, 0, 0, Width, 0);
            }
        }
    }

    // ---------------------------------------------------- Apple 液态玻璃菜单 ---
    // 替代丑陋的原生白底 ContextMenuStrip：连续圆角 + 弹簧滑动高亮胶囊 + 图标 + 危险项红底
    internal sealed class PContextMenu : Form, IFxTick
    {
        private sealed class Entry
        {
            public bool IsSep;
            public bool Enabled = true;
            public bool Danger;
            public bool Checked;
            public string Glyph = "";
            public string Text = "";
            public string Shortcut = "";
            public Action OnClick;
            public Rectangle Rect;
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Anim _fade = new Anim(0f);
        private readonly Spring _slide = new Spring(0f, 420f, 28f);
        private readonly Spring _pillY = new Spring(0f, 520f, 32f);
        private readonly Anim _pillAlpha = new Anim(0f);

        private Bitmap _bgBmp;
        private int _hover = -1;
        private int _anchorTop;
        private double _targetOpacity = 0.96;
        private bool _closing;
        private bool _fxRegistered;
        private Action _pendingAction;

        public string MenuTag = "";
        public event EventHandler MenuDismissed;

        public PContextMenu()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void Add(string glyph, string text, string shortcut, Action onClick)
        {
            Entry e = new Entry();
            e.Glyph = glyph ?? "";
            e.Text = text ?? "";
            e.Shortcut = shortcut ?? "";
            e.OnClick = onClick;
            _entries.Add(e);
        }

        public void AddDanger(string glyph, string text, Action onClick)
        {
            Entry e = new Entry();
            e.Glyph = glyph ?? "";
            e.Text = text ?? "";
            e.Danger = true;
            e.OnClick = onClick;
            _entries.Add(e);
        }

        public void AddCheck(string text, bool isChecked, Action onClick)
        {
            Entry e = new Entry();
            e.Glyph = isChecked ? "\uE73E" : "";
            e.Text = text ?? "";
            e.Checked = isChecked;
            e.OnClick = onClick;
            _entries.Add(e);
        }

        public void AddHint(string text)
        {
            Entry e = new Entry();
            e.Text = text ?? "";
            e.Enabled = false;
            _entries.Add(e);
        }

        public void AddSeparator()
        {
            Entry e = new Entry();
            e.IsSep = true;
            e.Enabled = false;
            _entries.Add(e);
        }

        public void ShowAt(Form owner, Point screenPoint, int windowOpacityPct)
        {
            Owner = owner;
            _targetOpacity = Tok.G.Opaque ? 1.0 : Math.Max(0.86, Math.Min(0.98, (windowOpacityPct + 3) / 100.0));
            LayoutEntries();
            ApplyRegion();
            BuildBg();

            Rectangle wa = Screen.FromPoint(screenPoint).WorkingArea;
            int x = screenPoint.X;
            int y = screenPoint.Y;
            if (x + Width > wa.Right - Tok.Px(6)) x = Math.Max(wa.Left + Tok.Px(6), screenPoint.X - Width);
            if (y + Height > wa.Bottom - Tok.Px(6)) y = Math.Max(wa.Top + Tok.Px(6), screenPoint.Y - Height);
            if (x < wa.Left + Tok.Px(6)) x = wa.Left + Tok.Px(6);
            if (y < wa.Top + Tok.Px(6)) y = wa.Top + Tok.Px(6);

            _anchorTop = y;
            Location = new Point(x, y + (Fx.ReducedMotion ? 0 : Tok.Px(8)));
            Opacity = Fx.ReducedMotion ? _targetOpacity : 0.0;

            Show();
            Native.SetForegroundWindow(Handle);
            Activate();

            if (!_fxRegistered) { Fx.Register(this); _fxRegistered = true; }
            _fade.Jump(Fx.ReducedMotion ? 1f : 0f);
            _slide.Jump(Fx.ReducedMotion ? 1f : 0f);
            _fade.To(1f, 130, Ease.Pop);
            _slide.To(1f, true);
        }

        private void LayoutEntries()
        {
            int padX = Tok.Px(6);
            int padY = Tok.Px(6);
            int rowH = Tok.Px(34);
            int hintH = Tok.Px(26);
            int sepH = Tok.Px(9);
            int maxW = Tok.Px(212);

            for (int i = 0; i < _entries.Count; i++)
            {
                Entry en = _entries[i];
                if (en.IsSep) continue;
                int tw = TextRenderer.MeasureText(en.Text, en.Enabled ? Tok.FBody : Tok.FCaption).Width;
                int sw = en.Shortcut.Length > 0 ? TextRenderer.MeasureText(en.Shortcut, Tok.FMicro).Width + Tok.Px(16) : 0;
                int need = padX * 2 + Tok.Px(36) + tw + sw + Tok.Px(18);
                if (need > maxW) maxW = need;
            }
            int w = Math.Min(Tok.Px(310), maxW);

            int y = padY;
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry en = _entries[i];
                int h = en.IsSep ? sepH : (en.Enabled ? rowH : hintH);
                en.Rect = new Rectangle(padX, y, w - padX * 2, h);
                y += h;
            }
            ClientSize = new Size(w, y + padY);
        }

        private void ApplyRegion()
        {
            try
            {
                Region old = Region;
                using (GraphicsPath p = Tok.Squircle(new Rectangle(0, 0, Width, Height), Tok.Px(14)))
                    Region = new Region(p);
                if (old != null) { try { old.Dispose(); } catch { } }
            }
            catch { }
        }

        private void BuildBg()
        {
            if (_bgBmp != null) { try { _bgBmp.Dispose(); } catch { } _bgBmp = null; }
            int w = ClientSize.Width, h = ClientSize.Height;
            if (w <= 0 || h <= 0) return;

            Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Bitmap backdrop = Tok.EnsureBackdrop(Math.Max(w, 320), Math.Max(h, 320));
                if (backdrop != null && !Tok.G.Opaque)
                {
                    g.DrawImageUnscaled(backdrop, 0, 0);
                    using (SolidBrush veil = new SolidBrush(Tok.Alpha(
                        Tok.P.IsDark ? Tok.H("#121724") : Color.White,
                        Tok.P.IsDark ? 0.72f : 0.76f)))
                        g.FillRectangle(veil, 0, 0, w, h);
                }
                else
                {
                    g.Clear(Tok.P.Surface);
                }

                // 顶部折射高光 + 外层结晶连续圆角边框
                int rad = Tok.Px(14);
                Rectangle inner = new Rectangle(1, 1, w - 3, h - 3);
                if (!Tok.G.Opaque && inner.Width > 6 && inner.Height > 6)
                {
                    using (GraphicsPath ip = Tok.Squircle(inner, Math.Max(2, rad - 1)))
                    using (LinearGradientBrush rim = new LinearGradientBrush(
                        new Point(0, 0), new Point(0, Math.Max(8, h / 3)),
                        Tok.Alpha(Color.White, Tok.P.IsDark ? 0.28f : 0.95f), Tok.Alpha(Color.White, 0f)))
                    using (Pen pen = new Pen(rim, 1f))
                        g.DrawPath(pen, ip);
                }

                using (GraphicsPath op = Tok.Squircle(new Rectangle(0, 0, w - 1, h - 1), rad))
                using (Pen pen = new Pen(Tok.Alpha(Tok.P.IsDark ? Color.White : Tok.H("#9BA6B8"), Tok.P.IsDark ? 0.26f : 0.55f), 1f))
                    g.DrawPath(pen, op);
            }
            _bgBmp = bmp;
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].Enabled && !_entries[i].IsSep && _entries[i].Rect.Contains(p)) return i;
            return -1;
        }

        private void SetHover(int idx)
        {
            if (idx == _hover) return;
            bool wasNone = (_hover < 0);
            _hover = idx;
            if (_hover >= 0)
            {
                Rectangle r = _entries[_hover].Rect;
                if (wasNone) _pillY.Jump(r.Y);
                else _pillY.To(r.Y, true);
                _pillAlpha.To(1f, 90, Ease.Pop);
                Cursor = Cursors.Hand;
            }
            else
            {
                _pillAlpha.To(0f, 120, Ease.Standard);
                Cursor = Cursors.Default;
            }
            Invalidate(ClientRectangle);
        }

        private void MoveHover(int dir)
        {
            int n = _entries.Count;
            if (n == 0) return;
            int cur = _hover;
            for (int step = 0; step < n; step++)
            {
                cur = (cur + dir + n) % n;
                if (_entries[cur].Enabled && !_entries[cur].IsSep) { SetHover(cur); return; }
            }
        }

        private void ExecuteHover()
        {
            if (_hover < 0 || _hover >= _entries.Count) return;
            Entry en = _entries[_hover];
            if (!en.Enabled || en.IsSep) return;
            _pendingAction = en.OnClick;
            CloseNow();
        }

        public void CloseSafe() { CloseNow(false); }

        private void CloseNow() { CloseNow(false); }

        private void CloseNow(bool restoreOwnerFocus)
        {
            if (_closing) return;
            _closing = true;
            Action act = _pendingAction;
            _pendingAction = null;
            Form own = Owner;
            if (MenuDismissed != null)
            {
                try { MenuDismissed(this, EventArgs.Empty); } catch { }
            }
            // 关键修复：先解除 Owner 再隐藏并延迟 Close，彻底避免 Win32 DestroyWindow 同步销毁 owned 窗口把主窗口打落到桌面底层（看起来像窗口被关闭！）
            try
            {
                Owner = null;
                Hide();
            }
            catch { }

            if (restoreOwnerFocus && own != null && !own.IsDisposed && own.Visible)
            {
                try { Native.SetForegroundWindow(own.Handle); own.Activate(); } catch { }
            }

            if (IsHandleCreated && !IsDisposed)
            {
                try { BeginInvoke((MethodInvoker)delegate { try { if (!IsDisposed) { Close(); Dispose(); } } catch { } }); }
                catch { }
            }

            if (act != null)
            {
                if (own != null && !own.IsDisposed && own.IsHandleCreated)
                    own.BeginInvoke((MethodInvoker)delegate { act(); });
                else
                    act();
            }
        }

        public bool FxStep(long now)
        {
            if (_closing) return false;
            bool c = false;
            if (_fade.Step(now))
            {
                Opacity = Math.Max(0.0, Math.Min(1.0, _fade.Value)) * _targetOpacity;
                c = true;
            }
            if (_slide.Step(now))
            {
                Top = _anchorTop + (int)Math.Round((1f - _slide.Value) * Tok.Px(8));
                c = true;
            }
            if (_pillY.Step(now)) c = true;
            if (_pillAlpha.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHover(HitTest(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(-1); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = HitTest(e.Location);
            if (idx >= 0) { _hover = idx; ExecuteHover(); }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) { CloseNow(true); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { MoveHover(1); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { MoveHover(-1); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { ExecuteHover(); e.Handled = true; }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!_closing) CloseNow(false);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (_bgBmp != null) g.DrawImageUnscaled(_bgBmp, 0, 0);

            // 弹簧滑动高亮胶囊（普通项为 Apple 液态蓝，危险删除项为 Apple 警示红）
            if (_hover >= 0 && _hover < _entries.Count && _pillAlpha.Value > 0.01f)
            {
                Entry he = _entries[_hover];
                Rectangle pill = new Rectangle(he.Rect.X, (int)Math.Round(_pillY.Value), he.Rect.Width, he.Rect.Height);
                int pr = Tok.Px(9);
                float a = _pillAlpha.Value;
                Color topC = he.Danger
                    ? Tok.Alpha(Tok.H("#F05259"), 0.90f * a)
                    : Tok.Alpha(Tok.H("#2D9AFF"), 0.88f * a);
                Color botC = he.Danger
                    ? Tok.Alpha(Tok.H("#D4262E"), 0.92f * a)
                    : Tok.Alpha(Tok.H("#006CEE"), 0.92f * a);
                using (GraphicsPath gp = Tok.Squircle(pill, pr))
                using (LinearGradientBrush br = new LinearGradientBrush(
                    new Point(pill.X, pill.Y), new Point(pill.X, pill.Bottom), topC, botC))
                {
                    g.FillPath(br, gp);
                    using (Pen pen = new Pen(Tok.Alpha(Color.White, 0.36f * a), 1f))
                        g.DrawPath(pen, gp);
                }
            }

            // 绘制每个菜单项与分割线
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry en = _entries[i];
                if (en.IsSep)
                {
                    int sy = en.Rect.Y + en.Rect.Height / 2;
                    Tok.Hairline(g, en.Rect.X + Tok.Px(8), sy, en.Rect.Right - Tok.Px(8), sy);
                    continue;
                }

                bool hot = (i == _hover);
                Color fg = !en.Enabled ? Tok.P.TextMuted
                    : (hot ? Color.White : (en.Danger ? Tok.P.Danger : Tok.P.TextPrimary));
                Color scFg = hot ? Tok.Alpha(Color.White, 0.85f) : Tok.P.TextMuted;

                if (en.Glyph.Length > 0)
                {
                    Rectangle gr = new Rectangle(en.Rect.X + Tok.Px(8), en.Rect.Y, Tok.Px(20), en.Rect.Height);
                    TextRenderer.DrawText(g, en.Glyph, Tok.FIcon, gr, fg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }

                int leftPad = en.Enabled ? Tok.Px(34) : Tok.Px(10);
                int rightRoom = en.Shortcut.Length > 0 ? Tok.Px(58) : Tok.Px(10);
                Rectangle tr = new Rectangle(en.Rect.X + leftPad, en.Rect.Y,
                    Math.Max(10, en.Rect.Width - leftPad - rightRoom), en.Rect.Height);
                TextRenderer.DrawText(g, en.Text, en.Enabled ? Tok.FBody : Tok.FCaption, tr, fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

                if (en.Shortcut.Length > 0)
                {
                    Rectangle sr = new Rectangle(en.Rect.Right - Tok.Px(64), en.Rect.Y, Tok.Px(56), en.Rect.Height);
                    TextRenderer.DrawText(g, en.Shortcut, Tok.FMicro, sr, scFg,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_fxRegistered) { Fx.Unregister(this); _fxRegistered = false; }
            if (_bgBmp != null) { try { _bgBmp.Dispose(); } catch { } _bgBmp = null; }
            if (Region != null) { try { Region old = Region; Region = null; old.Dispose(); } catch { } }
            base.OnFormClosed(e);
        }
    }
}
