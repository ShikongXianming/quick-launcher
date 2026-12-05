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
using System.Windows.Forms;

namespace QuickLaunch
{
    // ---------------------------------------------------------------- 基类 ---
    internal abstract class PFxControl : Control, IFxTick
    {
        public Color Backdrop = Color.Empty;   // 独立弹窗/非切片模式下的父容器底色
        public bool UseBackdropSlice = false;  // true = 直接切片绘制主窗体流动液态玻璃背景
        public Func<Graphics, Control, bool> CustomBg; // 自定义背景切片回调（供液态玻璃设置卡片使用）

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

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (CustomBg != null && CustomBg(e.Graphics, this)) return;
            if (UseBackdropSlice && Tok.PaintBackdropSlice(e.Graphics, this)) return;
            e.Graphics.Clear(Back);
        }

        public virtual bool FxStep(long now) { return false; }
        public virtual void ApplyTheme() { Font = Tok.FBody; Invalidate(ClientRectangle); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Fx.Unregister(this);
            base.Dispose(disposing);
        }

        protected void PaintFocusRing(Graphics g, Rectangle r, int radius, bool squircle, float alpha)
        {
            if (alpha <= 0.01f || r.Width <= 0 || r.Height <= 0) return;
            Rectangle ring = Rectangle.Inflate(r, Tok.Px(2), Tok.Px(2));
            Color c = Tok.Alpha(Tok.P.AccentRing, 0.55f * alpha);
            float w = Math.Max(1.5f, Tok.Pf(2f));
            if (squircle) Tok.StrokeSquircle(g, ring, radius + Tok.Px(2), c, w);
            else Tok.StrokeRound(g, ring, radius + Tok.Px(2), c, w);
        }
    }

    // ---------------------------------------------------------------- 按钮 ---
    internal enum BtnKind { Primary, Secondary, Ghost }

    internal sealed class PButton : PFxControl
    {
        private readonly Anim _hover = new Anim(0f);
        private readonly Spring _scale = new Spring(1f, 430f, 25f);
        private readonly Spring _lift = new Spring(0f, 360f, 24f);
        private readonly Anim _focus = new Anim(0f);
        private readonly Ripple _ripple = new Ripple();
        private PointF _ptr;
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
                _scale.To(0.945f, true);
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
            Invalidate(ClientRectangle);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _isHover = false;
            _isPress = false;
            _hasPtr = false;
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

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float h = _hover.Value, f = _focus.Value;
            int ring = Tok.Px(3);
            Rectangle baseR = Rectangle.Inflate(ClientRectangle, -ring, -ring);
            if (baseR.Width <= 2 || baseR.Height <= 2) return;

            float sc = _scale.Value;
            int dw = (int)Math.Round(baseR.Width * (sc - 1f) * 0.5f);
            int dh = (int)Math.Round(baseR.Height * (sc - 1f) * 0.5f);
            int dy = (int)Math.Round(Tok.Pf(_lift.Value));
            Rectangle r = new Rectangle(baseR.X - dw, baseR.Y - dh + dy,
                Math.Max(4, baseR.Width + dw * 2), Math.Max(4, baseR.Height + dh * 2));
            int rad = r.Height / 2;

            Color fg;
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

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            // 先叠加与顶栏完全一致的超透玻璃底膜，融合无接缝
            if (!Tok.G.Opaque)
            {
                using (SolidBrush br = new SolidBrush(Tok.Alpha(Color.White, Tok.G.BarAlpha * (Tok.P.IsDark ? 0.55f : 0.72f))))
                    g.FillRectangle(br, ClientRectangle);
            }

            Rectangle outer = new Rectangle(1, 2, Width - 3, Height - 5);
            int rad = outer.Height / 2;
            float pres = _presence.Value;
            float topA = Tok.P.IsDark ? (0.12f + 0.04f * pres) : (0.46f + 0.10f * pres);
            float botA = Tok.P.IsDark ? (0.04f + 0.02f * pres) : (0.20f + 0.06f * pres);
            PointF lensPt = new PointF(_lensX.Value, Height * 0.5f);
            Tok.LiquidGlass(g, outer, rad, false, topA, botA, Color.White, 0, 0f, pres > 0.01f, lensPt, pres * 0.95f);

            // 流动液态玻璃透镜胶囊（随光标位置弹簧滑移 + 速度弹性拉伸 + 局部结晶反光边）
            if (pres > 0.01f && _items.Count > 0)
            {
                Rectangle sample = ItemRect(0);
                float lw = _lensW.Value;
                int lh = sample.Height + Tok.Px(2);
                int lx = (int)Math.Round(_lensX.Value - lw * 0.5f);
                int ly = (Height - lh) / 2;
                Rectangle pill = new Rectangle(lx, ly, Math.Max(10, (int)Math.Round(lw)), lh);
                // 裁剪在 Dock 外壳圆角内，防止边界溢出
                using (GraphicsPath clipP = Tok.Round(Rectangle.Inflate(outer, -1, -1), Math.Max(2, rad - 1)))
                {
                    GraphicsState st = g.Save();
                    try
                    {
                        g.SetClip(clipP, CombineMode.Intersect);
                        int pr = pill.Height / 2;
                        Color cTop = Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.24f : 0.84f) * pres);
                        Color cBot = Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.08f : 0.42f) * pres);
                        using (GraphicsPath gp = Tok.Round(pill, pr))
                        using (LinearGradientBrush br = new LinearGradientBrush(
                            new Point(pill.X, pill.Y), new Point(pill.X, pill.Bottom), cTop, cBot))
                        {
                            g.FillPath(br, gp);
                            Tok.DrawSpecularOrb(g, gp, pill, lensPt, pres, Tok.P.IsDark ? 0.36f : 0.72f);
                            using (Pen pen = new Pen(Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.38f : 0.96f) * pres), 1f))
                                g.DrawPath(pen, gp);
                        }
                    }
                    finally { g.Restore(st); }
                }
            }

            // 逐个绘制带非线性缩放与非线性光晕的按钮
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;

                for (int i = 0; i < _items.Count; i++)
                {
                    DockItem it = _items[i];
                    Rectangle r = ItemRect(i);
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
                                hbr.CenterColor = Tok.Alpha(Color.White, (Tok.P.IsDark ? 0.26f : 0.55f) * gw);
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
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        g.TranslateTransform(cx, cy);
                        g.ScaleTransform(sc, sc);
                        using (SolidBrush tb = new SolidBrush(fg))
                            g.DrawString(it.Glyph, Tok.FIcon, tb, 0f, Tok.Pf(0.5f), sf);
                    }
                    finally { g.Restore(gs); }
                }
            }
        }
    }

    // ------------------------------------------------------------ 输入框 ---
    internal sealed class PInput : PFxControl
    {
        private readonly TextBox _box = new TextBox();
        private readonly Anim _hover = new Anim(0f);
        private readonly Anim _focus = new Anim(0f);
        private readonly Anim _clearHover = new Anim(0f);
        private Rectangle _clearRect;
        private PointF _ptr;
        private bool _hasPtr;

        public bool IsSearch = false;   // true = Spotlight 胶囊搜索框（左侧带放大镜）
        public event EventHandler ValueChanged;

        public PInput()
        {
            Cursor = Cursors.IBeam;
            _box.BorderStyle = BorderStyle.None;
            _box.TextChanged += delegate
            {
                LayoutBox();
                Invalidate(ClientRectangle);
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            };
            _box.GotFocus += delegate { _focus.To(1f, Tok.DurHover, Ease.Pop); };
            _box.LostFocus += delegate { _focus.To(0f, Tok.DurHover, Ease.Standard); };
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
        private int ClearSize { get { return Tok.Px(18); } }

        public void SetCue(string cue)
        {
            try { Native.SendMessage(_box.Handle, Native.EM_SETCUEBANNER, (IntPtr)1, cue); } catch { }
        }

        public new void Focus()
        {
            try { _box.Focus(); } catch { }
        }

        public void ClearText()
        {
            _box.Clear();
            Focus();
        }

        private Color InnerFillColor()
        {
            if (Tok.G.Opaque) return Tok.P.Surface;
            return Tok.P.IsDark
                ? Tok.Mix(Tok.H("#121927"), Color.White, 0.08f)
                : Tok.Mix(Tok.H("#EAF2FC"), Color.White, 0.72f);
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
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (HasText && _clearRect.Contains(e.Location))
            {
                _box.Clear();
                Focus();
                return;
            }
            Focus();
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutBox(); }

        private void LayoutBox()
        {
            int ring = Tok.Px(4);
            int leftPad = IsSearch ? Tok.Px(34) : Tok.Px(12);
            int rightPad = Tok.Px(12);
            int boxH = Math.Max(Tok.Px(16), _box.PreferredHeight);
            int rightRoom = HasText ? ClearSize + Tok.Px(8) : 0;
            _box.SetBounds(ring + leftPad, ring + (ClientSize.Height - 2 * ring - boxH) / 2,
                Math.Max(Tok.Px(20), ClientSize.Width - ring * 2 - leftPad - rightPad - rightRoom), boxH);

            int cs = ClearSize;
            _clearRect = new Rectangle(ClientSize.Width - ring - Tok.Px(8) - cs, (ClientSize.Height - cs) / 2, cs, cs);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = _hover.Value, f = _focus.Value;

            if (UseBackdropSlice && !Tok.G.Opaque)
            {
                using (SolidBrush br = new SolidBrush(Tok.Alpha(Color.White, Tok.G.BarAlpha * (Tok.P.IsDark ? 0.55f : 0.72f))))
                    g.FillRectangle(br, ClientRectangle);
            }

            int ring = Tok.Px(4);
            Rectangle r = Rectangle.Inflate(ClientRectangle, -ring, -ring);
            if (r.Width <= 4 || r.Height <= 4) return;
            int rad = IsSearch ? r.Height / 2 : Tok.Px(10);

            // 焦点柔光环
            if (f > 0.01f)
            {
                Rectangle glow = Rectangle.Inflate(r, Tok.Px(2), Tok.Px(2));
                if (IsSearch) Tok.StrokeRound(g, glow, rad + Tok.Px(2), Tok.Alpha(Tok.P.AccentRing, 0.28f * f), Math.Max(2f, Tok.Pf(3f)));
                else Tok.StrokeSquircle(g, glow, rad + Tok.Px(2), Tok.Alpha(Tok.P.AccentRing, 0.28f * f), Math.Max(2f, Tok.Pf(3f)));
            }

            // 与内部 TextBox 协调的柔和玻璃底
            Color innerFill = InnerFillColor();
            using (GraphicsPath gp = IsSearch ? Tok.Round(r, rad) : Tok.Squircle(r, rad))
            {
                using (SolidBrush br = new SolidBrush(innerFill))
                    g.FillPath(br, gp);
                if (_hasPtr && h > 0.01f)
                    Tok.DrawSpecularOrb(g, gp, r, _ptr, h, Tok.P.IsDark ? 0.14f : 0.35f);

                // 顶部微妙内高光
                Rectangle inner = Rectangle.Inflate(r, -1, -1);
                if (!Tok.G.Opaque && inner.Width > 4 && inner.Height > 4)
                {
                    using (GraphicsPath inP = IsSearch ? Tok.Round(inner, Math.Max(1, rad - 1)) : Tok.Squircle(inner, Math.Max(1, rad - 1)))
                    using (LinearGradientBrush rim = new LinearGradientBrush(
                        new Point(inner.X, inner.Y), new Point(inner.X, inner.Bottom),
                        Tok.Alpha(Color.White, Tok.P.IsDark ? 0.22f : 0.85f), Tok.Alpha(Color.White, 0f)))
                    using (Pen pen = new Pen(rim, 1f))
                        g.DrawPath(pen, inP);
                }

                Color idleBorder = Tok.P.IsDark
                    ? Tok.Alpha(Color.White, 0.18f + 0.10f * h)
                    : Tok.Mix(Tok.Alpha(Color.White, 0.85f), Tok.P.StrokeStrong, 0.35f + 0.2f * h);
                if (Tok.G.Opaque) idleBorder = Tok.P.StrokeStrong;
                Color border = Tok.Mix(idleBorder, Tok.P.AccentRing, f);
                using (Pen pen = new Pen(border, Math.Max(1f, Tok.Pf(1f))))
                    g.DrawPath(pen, gp);
            }

            // Spotlight 放大镜图标
            if (IsSearch)
            {
                Rectangle iconR = new Rectangle(r.X + Tok.Px(10), r.Y, Tok.Px(20), r.Height);
                TextRenderer.DrawText(g, "\uE721", Tok.FIcon, iconR,
                    Tok.Mix(Tok.P.TextMuted, Tok.P.AccentText, f),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            // 清除按钮
            if (HasText)
            {
                float ch = _clearHover.Value;
                Color chip = Tok.Mix(Tok.Alpha(Tok.P.TextMuted, 0.18f), Tok.Alpha(Tok.P.TextMuted, 0.34f), ch);
                Tok.FillRound(g, _clearRect, _clearRect.Width / 2, chip);
                TextRenderer.DrawText(g, "\uE711", Tok.FIcon, _clearRect,
                    Tok.Mix(Tok.P.TextMuted, Tok.P.TextPrimary, ch),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }

    // -------------------------------------------------------- Apple 弹性开关 ---
    // 对标 iOS / macOS 液态玻璃 Toggle Switch：按住时白色圆钮横向拉长（Thumb Stretch），松手弹簧滑移
    internal sealed class PCheck : PFxControl
    {
        private readonly Anim _hover = new Anim(0f);
        private readonly Spring _pos = new Spring(0f, 400f, 26f);
        private readonly Spring _stretch = new Spring(0f, 480f, 28f);
        private readonly Anim _focus = new Anim(0f);
        private bool _checked;
        private bool _pressing;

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
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
                Invalidate(ClientRectangle);
            }
        }

        public void SetCheckedSilent(bool value)
        {
            _checked = value;
            _pos.Jump(value ? 1f : 0f);
            Invalidate(ClientRectangle);
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_hover.Step(now)) c = true;
            if (_pos.Step(now)) c = true;
            if (_stretch.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(1f, Tok.DurHover, Ease.Standard); }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover.To(0f, Tok.DurHover, Ease.Standard);
            if (_pressing) { _pressing = false; _stretch.To(0f, true); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _pressing = true;
                _stretch.To(1f, true);
            }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                bool wasPress = _pressing;
                _pressing = false;
                _stretch.To(0f, true);
                if (wasPress && ClientRectangle.Contains(e.Location))
                {
                    Checked = !Checked;
                    Focus();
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

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float p = Math.Max(0f, Math.Min(1f, _pos.Value));
            float st = Math.Max(0f, Math.Min(1.2f, _stretch.Value));
            float f = _focus.Value;

            int tw = Tok.Px(42);
            int th = Tok.Px(22);
            Rectangle track = new Rectangle(ClientSize.Width - tw - Tok.Px(2), (ClientSize.Height - th) / 2, tw, th);
            int tr = th / 2;

            // 左侧文字标签
            Rectangle textR = new Rectangle(0, 0, Math.Max(0, track.X - Tok.Px(10)), ClientSize.Height);
            TextRenderer.DrawText(g, Text, Font, textR, Tok.P.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            // 开关槽：关闭为半透灰玻璃，开启为 Apple 翠绿液态玻璃
            Color offTrack = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.16f) : Tok.Alpha(Tok.H("#101828"), 0.16f);
            Color onTrack = Tok.P.IsDark ? Tok.H("#2ED158") : Tok.H("#24C852");
            Color trackFill = Tok.Mix(offTrack, onTrack, p);
            Tok.FillRound(g, track, tr, trackFill);

            Color trackBorder = Tok.Mix(
                Tok.P.IsDark ? Tok.Alpha(Color.White, 0.22f) : Tok.Alpha(Color.White, 0.65f),
                Tok.Alpha(Color.White, 0.42f), p);
            Tok.StrokeRound(g, track, tr, trackBorder, 1f);

            // 白色玻璃圆钮（按住时横向弹性拉长 Thumb Stretch）
            int pad = Tok.Px(2);
            int knobH = th - pad * 2;
            int extraW = (int)Math.Round(Tok.Px(6) * st);
            int knobW = knobH + extraW;
            int travel = tw - pad * 2 - knobW;
            int kx = track.X + pad + (int)Math.Round(travel * p);
            Rectangle knob = new Rectangle(kx, track.Y + pad, knobW, knobH);

            Tok.DrawShadow(g, knob, knobH / 2, 1, 0.65f);
            using (GraphicsPath kp = Tok.Round(knob, knobH / 2))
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

    // -------------------------------------------------------- Apple 分段控制器 ---
    // macOS Segmented Control：胶囊凹槽内一块亮玻璃滑块带弹簧平滑动效
    internal sealed class PSegmented : PFxControl
    {
        private readonly string[] _labels;
        private readonly Spring _thumbX = new Spring(0f, 440f, 28f);
        private readonly Spring _thumbW = new Spring(60f, 440f, 28f);
        private readonly Anim _focus = new Anim(0f);
        private int _selected;
        private int _hover = -1;
        private bool _initialized;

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
            if (_focus.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = -1;
            for (int i = 0; i < _labels.Length; i++)
                if (SegRect(i).Contains(e.Location)) { h = i; break; }
            if (h != _hover) { _hover = h; Invalidate(ClientRectangle); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            Invalidate(ClientRectangle);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            for (int i = 0; i < _labels.Length; i++)
            {
                if (SegRect(i).Contains(e.Location)) { SelectedIndex = i; break; }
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

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_labels.Length == 0 || ClientSize.Width <= 4 || ClientSize.Height <= 4) return;
            if (!_initialized) MoveThumb(true);

            Rectangle outer = new Rectangle(1, 1, ClientSize.Width - 3, ClientSize.Height - 3);
            int rad = outer.Height / 2;

            // 玻璃凹槽底
            Color trackBg = Tok.P.IsDark ? Tok.Alpha(Color.Black, 0.30f) : Tok.Alpha(Tok.H("#101828"), 0.08f);
            Color trackBorder = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.14f) : Tok.Alpha(Color.White, 0.65f);
            Tok.FillRound(g, outer, rad, trackBg);
            Tok.StrokeRound(g, outer, rad, trackBorder, 1f);

            // 弹簧滑动高亮玻璃滑块
            int pad = Tok.Px(3);
            Rectangle thumb = new Rectangle((int)Math.Round(_thumbX.Value), pad,
                Math.Max(8, (int)Math.Round(_thumbW.Value)), Math.Max(4, ClientSize.Height - pad * 2));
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

            // 分段文案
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

    // -------------------------------------------------------------- 滑块 ---
    internal sealed class PSlider : PFxControl
    {
        private readonly Spring _thumbScale = new Spring(1f, 420f, 24f);
        private readonly Anim _focus = new Anim(0f);
        private int _min = 24, _max = 128, _value = 56;
        private bool _dragging, _hover;

        public event EventHandler ValueChanged;

        public PSlider() { Cursor = Cursors.Hand; TabStop = true; }

        public int Minimum { get { return _min; } set { _min = value; Invalidate(ClientRectangle); } }
        public int Maximum { get { return _max; } set { _max = value; Invalidate(ClientRectangle); } }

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

        private void UpdateScale()
        {
            _thumbScale.To(_dragging ? 1.24f : (_hover ? 1.14f : 1f), true);
        }

        public override bool FxStep(long now)
        {
            bool c = false;
            if (_thumbScale.Step(now)) c = true;
            if (_focus.Step(now)) c = true;
            if (c) Invalidate(ClientRectangle);
            return c;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; UpdateScale(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; UpdateScale(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _focus.To(1f, Tok.DurHover, Ease.Pop); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _focus.To(0f, Tok.DurHover, Ease.Standard); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            UpdateScale();
            Focus();
            SetFromX(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) SetFromX(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;
            _dragging = false;
            UpdateScale();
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
            int pad = Tok.Px(14);
            int w = Math.Max(1, ClientSize.Width - pad * 2);
            float t = (x - pad) / (float)w;
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            Value = _min + (int)Math.Round(t * (_max - _min));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int pad = Tok.Px(14);
            int cy = ClientSize.Height / 2;
            int trackH = Math.Max(3, Tok.Px(5));
            Rectangle track = new Rectangle(pad, cy - trackH / 2, Math.Max(1, ClientSize.Width - pad * 2), trackH);

            Color emptyC = Tok.P.IsDark ? Tok.Alpha(Color.White, 0.14f) : Tok.Alpha(Tok.H("#101828"), 0.12f);
            Tok.FillRound(g, track, trackH, emptyC);

            float t = (_value - _min) / (float)Math.Max(1, _max - _min);
            int fillW = (int)Math.Round(track.Width * t);
            if (fillW > 0)
            {
                Rectangle fill = new Rectangle(track.X, track.Y, fillW, track.Height);
                using (GraphicsPath fp = Tok.Round(fill, trackH))
                using (LinearGradientBrush fb = new LinearGradientBrush(
                    new Point(track.X, track.Y), new Point(track.Right, track.Y),
                    Tok.H("#2D9AFF"), Tok.H("#006CEE")))
                    g.FillPath(fb, fp);
            }

            int r = (int)Math.Round(Tok.Px(9) * _thumbScale.Value);
            int cx = track.X + fillW;
            Rectangle thumb = new Rectangle(cx - r, cy - r, r * 2, r * 2);
            Tok.DrawShadow(g, thumb, r, 1, 0.85f);
            using (LinearGradientBrush tb = new LinearGradientBrush(
                new Point(thumb.X, thumb.Y), new Point(thumb.X, thumb.Bottom),
                Color.White, Tok.H("#EBF0F7")))
            using (Pen pen = new Pen(Tok.Alpha(Color.White, 0.90f), Math.Max(1f, Tok.Pf(1f))))
            {
                g.FillEllipse(tb, thumb);
                g.DrawEllipse(pen, thumb);
            }

            PaintFocusRing(g, Rectangle.Inflate(new Rectangle(cx - Tok.Px(9), cy - Tok.Px(9), Tok.Px(18), Tok.Px(18)), Tok.Px(2), Tok.Px(2)), 9, false, _focus.Value);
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

            if (!Tok.G.Opaque)
            {
                Color tint = Color.White;
                float a = Tok.G.BarAlpha * (Tok.P.IsDark ? 0.55f : 0.72f);
                using (SolidBrush br = new SolidBrush(Tok.Alpha(tint, a)))
                    g.FillRectangle(br, ClientRectangle);

                if (Tok.G.HighlightAlpha > 0.01f)
                {
                    int y = Math.Max(1, Tok.Px(1));
                    using (Pen pen = new Pen(Tok.Alpha(Color.White, Tok.G.HighlightAlpha * (Tok.P.IsDark ? 0.55f : 0.80f)), 1f))
                        g.DrawLine(pen, 0, y, Width, y);
                }
            }
            else
            {
                using (SolidBrush br = new SolidBrush(Tok.P.Surface))
                    g.FillRectangle(br, ClientRectangle);
            }

            if (IconImage != null)
            {
                int sz = Tok.Px(24);
                Rectangle ir = new Rectangle(Tok.Px(16), (Height - sz) / 2, sz, sz);
                using (GraphicsPath sq = Tok.Squircle(ir, Tok.Px(6)))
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
                int tx = Tok.Px(16) + Tok.Px(24) + Tok.Px(10);
                Rectangle tr = new Rectangle(tx, 0, Tok.Px(160), Height);
                TextRenderer.DrawText(g, TitleText, Tok.FHeadingM, tr, Tok.P.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            if (!EdgeAtBottom)
            {
                int sp = Tok.Px(16);
                if (!string.IsNullOrEmpty(LeftStatus))
                {
                    TextRenderer.DrawText(g, LeftStatus, Tok.FCaption,
                        new Rectangle(sp, 0, Tok.Px(260), Height), Tok.P.TextMuted,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                if (!string.IsNullOrEmpty(RightStatus))
                {
                    TextRenderer.DrawText(g, RightStatus, Tok.FCaption,
                        new Rectangle(sp + Tok.Px(268), 0, Math.Max(Tok.Px(80), Width - sp * 2 - Tok.Px(268)), Height),
                        Tok.P.TextSecondary,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                }
            }

            if (EdgeAtBottom) Tok.Hairline(g, 0, Height - 1, Width, Height - 1);
            else Tok.Hairline(g, 0, 0, Width, 0);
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

        private void CloseNow()
        {
            if (_closing) return;
            _closing = true;
            Action act = _pendingAction;
            _pendingAction = null;
            Form own = Owner;
            try { Hide(); Close(); } catch { }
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
            if (e.KeyCode == Keys.Escape) { CloseNow(); e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { MoveHover(1); e.Handled = true; }
            else if (e.KeyCode == Keys.Up) { MoveHover(-1); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { ExecuteHover(); e.Handled = true; }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!_closing) CloseNow();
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
