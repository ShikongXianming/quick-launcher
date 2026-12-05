// ============================================================================
//  GridView.cs —— Apple Liquid Glass 连续圆角图标网格
//  * Apple 连续圆角（Squircle）卡片 + 抗锯齿连续圆角大占比图标（减少留白）
//  * 二阶阻尼弹簧动效（悬停上浮 / 缩放 / 图标放大 / 点击涟漪 / 光标跟随折射扫光）
//  * 图标主色环境光晕 + 物理惯性平滑滚动 + 顶/底部橡皮筋回弹
// ============================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace QuickLaunch
{
    internal sealed class GridView : PFxControl
    {
        private sealed class CellFx
        {
            public Anim Hover = new Anim(0f);
            public Spring Scale = new Spring(1f, 340f, 23f);
            public Spring Lift = new Spring(0f, 340f, 23f);
            public Spring IconScale = new Spring(1f, 360f, 24f);
            public Ripple Ripple = new Ripple();
        }

        private List<AppItem> _items = new List<AppItem>();
        private List<CellFx> _fx = new List<CellFx>();

        private int _iconSize = Tok.Px(56);
        private bool _showLabels = true;
        private Font _labelFont;
        private int _labelH;

        private int _tw, _th, _pad, _gap, _cols = 1;
        private int _gapLogical = 14;
        private bool _autoCols = true;
        private int _fixedCols = 7;

        // 惯性平滑滚动 + 边界橡皮筋回弹
        private readonly Spring _scroll = new Spring(0f, 260f, 28f);
        private float _scrollTarget;

        private int _hover = -1, _press = -1, _selected = -1;
        private PointF _ptr;
        private bool _hasPtr;
        private bool _gridFocus;
        private bool _kbdNav;

        private readonly Anim _bar = new Anim(0.35f);

        public event EventHandler SelectionChanged;
        public event EventHandler ActivateItem;
        public event EventHandler ContextMenuRequested;

        public string EmptyTitle = "还没有任何项目";
        public string EmptyHint = "把快捷方式放进扫描目录，或点右上角 + 添加文件 / 文件夹 / 网址";
        public string EmptyGlyph = "\uE71D";

        public GridView()
        {
            UseBackdropSlice = true;
            Backdrop = Tok.P.CanvasBg;
            Cursor = Cursors.Default;
            TabStop = true;
            AllowDrop = true;
        }

        public List<AppItem> Items { get { return _items; } }
        public int SelectedIndex { get { return _selected; } }
        public AppItem SelectedItem
        {
            get { return (_selected >= 0 && _selected < _items.Count) ? _items[_selected] : null; }
        }

        private int ScrollOffset { get { return (int)Math.Round(_scroll.Value); } }

        public void SetItems(List<AppItem> items, int iconSize, bool showLabels, int gapLogical, bool autoColumns, int fixedColumns)
        {
            _items = items ?? new List<AppItem>();
            _fx.Clear();
            for (int i = 0; i < _items.Count; i++) _fx.Add(new CellFx());

            _iconSize = Math.Max(Tok.Px(24), iconSize);
            _showLabels = showLabels;
            _gapLogical = gapLogical;
            _autoCols = autoColumns;
            _fixedCols = fixedColumns;
            _hover = -1;
            _press = -1;

            Recalc();
            Relayout();
            if (_selected >= _items.Count) _selected = _items.Count - 1;
            Invalidate(ClientRectangle);
        }

        public void SetLayout(int gapLogical, bool autoColumns, int fixedColumns, bool showLabels)
        {
            _gapLogical = gapLogical;
            _autoCols = autoColumns;
            _fixedCols = fixedColumns;
            _showLabels = showLabels;
            Recalc();
            Relayout();
            Invalidate(ClientRectangle);
        }

        // ------------------------------------------------------------ 尺寸 ---
        // 收紧卡片留白，突出连续圆角大图标的主视觉
        private void Recalc()
        {
            _labelFont = _iconSize >= Tok.Px(76) ? Tok.FBody : Tok.FCaption;
            if (_showLabels)
            {
                Size two = TextRenderer.MeasureText("名称\n名称", _labelFont,
                    new Size(Tok.Px(600), Tok.Px(600)),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                _labelH = two.Height;
            }
            else _labelH = 0;

            int padTop = Tok.Px(8);
            int padBot = Tok.Px(6);
            int gapLabel = Tok.Px(5);
            _tw = Math.Max(_iconSize + Tok.Px(20), Tok.Px(84));
            _th = padTop + _iconSize + (_showLabels ? gapLabel + _labelH : Tok.Px(2)) + padBot;
            _pad = Tok.Px(18);
            _gap = Tok.Px(_gapLogical);
        }

        private int BarWidth { get { return Tok.Px(10); } }
        private int ViewWidth { get { return Math.Max(1, ClientSize.Width - BarWidth); } }

        private void Relayout()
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

        private int RowCount()
        {
            return (_items.Count + Math.Max(1, _cols) - 1) / Math.Max(1, _cols);
        }

        private int ContentHeight()
        {
            int rows = RowCount();
            if (rows <= 0) return 0;
            return _pad * 2 + rows * _th + (rows - 1) * _gap;
        }

        private int MaxOffset()
        {
            return Math.Max(0, ContentHeight() - ClientSize.Height);
        }

        private float ClampOffset(float v)
        {
            if (v < 0f) return 0f;
            float max = MaxOffset();
            return v > max ? max : v;
        }

        // ------------------------------------------------------------ 几何 ---
        private int GridLeft()
        {
            int contentW = _cols * (_tw + _gap) - _gap;
            int free = ViewWidth - contentW;
            return free > _pad * 2 ? free / 2 : _pad;
        }

        private Rectangle CardRect(int index)
        {
            if (index < 0) return Rectangle.Empty;
            int col = index % _cols, row = index / _cols;
            int left = GridLeft();
            return new Rectangle(left + col * (_tw + _gap), _pad + row * (_th + _gap) - ScrollOffset, _tw, _th);
        }

        private Rectangle DispRect(int index)   // 含弹簧放大/阴影/上浮/主色光晕的安全重绘区（彻底防裁切）
        {
            Rectangle r = CardRect(index);
            int m = Tok.Px(26);
            return Rectangle.Inflate(r, m, m);
        }

        private int IndexAt(Point p)
        {
            if (_items.Count == 0) return -1;
            int left = GridLeft();
            if (p.X < left || p.X >= left + _cols * (_tw + _gap) - _gap) return -1;
            int relY = p.Y - _pad + ScrollOffset;
            if (relY < 0) return -1;
            int col = (p.X - left) / (_tw + _gap);
            int row = relY / Math.Max(1, _th + _gap);
            int idx = row * _cols + col;
            if (idx < 0 || idx >= _items.Count) return -1;
            return CardRect(idx).Contains(p) ? idx : -1;
        }

        private void UpdateCellSpring(int idx)
        {
            if (idx < 0 || idx >= _fx.Count) return;
            CellFx fx = _fx[idx];
            if (idx == _press)
            {
                fx.Scale.To(0.95f, true);
                fx.Lift.To(0.5f, true);
                fx.IconScale.To(0.94f, true);
            }
            else if (idx == _hover)
            {
                fx.Scale.To(1.042f, true);
                fx.Lift.To(-3.8f, true);
                fx.IconScale.To(1.075f, true);
            }
            else
            {
                fx.Scale.To(1f, true);
                fx.Lift.To(0f, true);
                fx.IconScale.To(1f, true);
            }
        }

        // ------------------------------------------------------------ 交互 ---
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _ptr = new PointF(e.X, e.Y);
            _hasPtr = true;
            int idx = IndexAt(e.Location);
            if (idx != _hover)
            {
                int prev = _hover;
                _hover = idx;
                _kbdNav = false;
                if (prev >= 0 && prev < _fx.Count)
                {
                    _fx[prev].Hover.To(0f, Tok.DurHover, Ease.Standard);
                    UpdateCellSpring(prev);
                    Invalidate(DispRect(prev));
                }
                if (_hover >= 0)
                {
                    _fx[_hover].Hover.To(1f, Tok.DurHover, Ease.Pop);
                    UpdateCellSpring(_hover);
                    SetSelected(_hover, false);
                    Invalidate(DispRect(_hover));
                }
                Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                ShowBar(true);
            }
            else if (_hover >= 0)
            {
                // 刷新当前悬停卡片的光标折射高光与流光边
                Invalidate(DispRect(_hover));
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            int prev = _hover;
            _hover = -1;
            _hasPtr = false;
            if (prev >= 0 && prev < _fx.Count)
            {
                _fx[prev].Hover.To(0f, Tok.DurHover, Ease.Standard);
                UpdateCellSpring(prev);
            }
            Cursor = Cursors.Default;
            ShowBar(false);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button == MouseButtons.Right)
            {
                int idx = IndexAt(e.Location);
                if (idx >= 0)
                {
                    SetSelected(idx, false);
                    if (ContextMenuRequested != null) ContextMenuRequested(this, EventArgs.Empty);
                }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            _press = IndexAt(e.Location);
            if (_press >= 0 && _press < _fx.Count)
            {
                _fx[_press].Ripple.Trigger(e.X, e.Y, 440);
                UpdateCellSpring(_press);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = IndexAt(e.Location);
            int pressedIdx = _press;
            _press = -1;
            if (pressedIdx >= 0 && pressedIdx < _fx.Count) UpdateCellSpring(pressedIdx);
            if (idx >= 0 && idx == pressedIdx)
            {
                SetSelected(idx, false);
                if (ActivateItem != null) ActivateItem(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ScrollBy(-e.Delta * 0.85f);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Relayout();
            Invalidate(ClientRectangle);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _gridFocus = true; Invalidate(ClientRectangle); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _gridFocus = false; Invalidate(ClientRectangle); }

        public void ScrollBy(float dy)
        {
            float max = MaxOffset();
            float rawNext = _scrollTarget + dy;
            if (rawNext < 0f)
            {
                _scrollTarget = 0f;
                // 顶部橡皮筋弹性拉扯回弹
                _scroll.To(0f, true);
                _scroll.Nudge(Math.Max(-Tok.Px(26), dy * 0.22f), dy * 1.4f, true);
            }
            else if (rawNext > max)
            {
                _scrollTarget = max;
                // 底部橡皮筋弹性拉扯回弹
                _scroll.To(max, true);
                _scroll.Nudge(Math.Min(Tok.Px(26), dy * 0.22f), dy * 1.4f, true);
            }
            else
            {
                _scrollTarget = rawNext;
                _scroll.To(_scrollTarget, true);
            }
            ShowBar(true);
        }

        // ------------------------------------------------------------ 选中 ---
        public void SetSelected(int index, bool notify)
        {
            if (index < -1 || index >= _items.Count) return;
            if (_selected == index) return;
            int old = _selected;
            _selected = index;
            if (old >= 0) Invalidate(DispRect(old));
            if (_selected >= 0) Invalidate(DispRect(_selected));
            if (notify && SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        public void SelectFirst()
        {
            _kbdNav = false;
            SetSelected(_items.Count > 0 ? 0 : -1, true);
            EnsureVisible(_selected);
        }

        public void MoveSelection(int dx, int dy)
        {
            if (_items.Count == 0) return;
            _kbdNav = true;
            if (_selected < 0) { SetSelected(0, true); EnsureVisible(0); return; }
            int col = _selected % _cols, row = _selected / _cols;
            col += dx; row += dy;
            if (col < 0) col = 0;
            if (col > _cols - 1) col = _cols - 1;
            if (row < 0) row = 0;
            int idx = row * _cols + col;
            if (idx >= _items.Count) idx = _items.Count - 1;
            SetSelected(idx, true);
            EnsureVisible(idx);
        }

        public void EnsureVisible(int index)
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
            else if (bot > _scrollTarget + ClientSize.Height)
            {
                _scrollTarget = ClampOffset(bot - ClientSize.Height);
                _scroll.To(_scrollTarget, true);
            }
        }

        private void ShowBar(bool on)
        {
            if (on) _bar.To(1f, Tok.DurFast, Ease.Pop);
            else _bar.To(0f, 340, Ease.Standard);
        }

        // ------------------------------------------------------------ 动画 ---
        public override bool FxStep(long now)
        {
            bool scrolled = false;
            bool changed = false;
            if (_scroll.Step(now))
            {
                Invalidate(ClientRectangle);
                scrolled = true;
                changed = true;
            }
            for (int i = 0; i < _fx.Count; i++)
            {
                bool c = false;
                if (_fx[i].Hover.Step(now)) c = true;
                if (_fx[i].Scale.Step(now)) c = true;
                if (_fx[i].Lift.Step(now)) c = true;
                if (_fx[i].IconScale.Step(now)) c = true;
                if (_fx[i].Ripple.Step(now)) c = true;
                if (c)
                {
                    // 每张正在动效中的卡片都必须独立标记重绘，绝不可因上一张卡片已触发 changed 而跳过！
                    if (!scrolled) Invalidate(DispRect(i));
                    changed = true;
                }
            }
            if (_bar.Step(now))
            {
                Invalidate(new Rectangle(ViewWidth, 0, BarWidth + 2, ClientSize.Height));
                changed = true;
            }
            return changed;
        }

        // ------------------------------------------------------------ 绘制 ---
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (_items.Count == 0)
            {
                PaintEmpty(g);
                PaintBar(g);
                return;
            }

            Rectangle clip = e.ClipRectangle;
            int rowH = Math.Max(1, _th + _gap);
            int off = ScrollOffset;
            int firstRow = Math.Max(0, (off + clip.Top - _pad) / rowH - 1);
            int lastRow = Math.Min(RowCount() - 1, (off + clip.Bottom - _pad) / rowH + 1);
            int first = Math.Max(0, firstRow * _cols);
            int last = Math.Min(_items.Count - 1, (lastRow + 1) * _cols - 1);

            // 先绘普通卡片，最后顶层绘制当前悬停卡片，保证微放大与环境光晕浮于邻卡之上永不被裁
            int deferHover = -1;
            for (int i = first; i <= last; i++)
            {
                Rectangle disp = DispRect(i);
                if (!disp.IntersectsWith(clip)) continue;
                if (i == _hover) { deferHover = i; continue; }
                PaintCell(g, i);
            }
            if (deferHover >= 0) PaintCell(g, deferHover);

            PaintBar(g);
        }

        private void PaintCell(Graphics g, int i)
        {
            AppItem it = _items[i];
            CellFx fx = _fx[i];
            float hov = fx.Hover.Value;
            float sc = fx.Scale.Value;
            int liftY = (int)Math.Round(Tok.Pf(fx.Lift.Value));

            Rectangle baseRect = CardRect(i);
            int dw = (int)Math.Round(baseRect.Width * (sc - 1f) * 0.5f);
            int dh = (int)Math.Round(baseRect.Height * (sc - 1f) * 0.5f);
            Rectangle card = new Rectangle(baseRect.X - dw, baseRect.Y - dh + liftY,
                Math.Max(8, baseRect.Width + dw * 2), Math.Max(8, baseRect.Height + dh * 2));

            bool sel = (i == _selected);
            bool showKeySel = sel && _kbdNav && _gridFocus && i != _hover;
            int cardRad = Tok.Px(16);
            Color glowTone = it.GlowColor.IsEmpty ? Color.White : it.GlowColor;

            // 1) 超透连续圆角（Squircle）液态玻璃卡片：悬停时融入图标主色微光与柔亮抬升，绝无刺眼蓝框
            float elev = Math.Max(hov, showKeySel ? 0.55f : 0f);
            float topA, botA;
            if (Tok.P.IsDark)
            {
                topA = 0.105f + 0.115f * elev;
                botA = 0.024f + 0.055f * elev;
            }
            else
            {
                topA = 0.44f + 0.24f * elev;
                botA = 0.16f + 0.16f * elev;
            }

            Color glassTint = elev > 0.01f
                ? Tok.Mix(Color.White, glowTone, (Tok.P.IsDark ? 0.18f : 0.10f) * elev)
                : Color.White;
            bool ptrIn = _hasPtr && i == _hover;
            Tok.LiquidGlass(g, card, cardRad, true, topA, botA, glassTint,
                Tok.G.ShadowLevel, Tok.G.ShadowAlpha * (0.60f + 0.85f * elev),
                ptrIn, _ptr, hov * 1.15f);

            // 2) 点击玻璃涟漪 + 高级 Apple 液态结晶流光边缘（光标跟随折射高光，彻底取代蓝色条带）
            using (GraphicsPath cardPath = Tok.Squircle(card, cardRad))
            {
                if (fx.Ripple.Active) Tok.DrawRipple(g, cardPath, card, fx.Ripple);
            }

            if (hov > 0.01f)
            {
                PointF rimPt = ptrIn ? _ptr : new PointF(card.X + card.Width * 0.5f, card.Y + card.Height * 0.15f);
                Tok.DrawDirectionalRim(g, card, cardRad, true, rimPt, hov, glowTone);
            }
            else if (showKeySel)
            {
                // 仅键盘方向键导航时显示低调的珍珠白液态细光环
                Color keyRim = Tok.Alpha(Color.White, Tok.P.IsDark ? 0.56f : 0.92f);
                Tok.StrokeSquircle(g, card, cardRad, keyRim, Math.Max(1.25f, Tok.Pf(1.4f)));
            }

            // 3) 连续圆角放大图标 + 主色环境光晕（抗锯齿 TextureBrush 连续圆角裁剪，零锯齿、零切缝）
            float isc = fx.IconScale.Value;
            int iconW = Math.Max(8, (int)Math.Round(_iconSize * isc));
            int ix = card.X + (card.Width - iconW) / 2;
            int iy = card.Y + Tok.Px(8) - (iconW - _iconSize) / 2;
            Rectangle iconBox = new Rectangle(ix, iy, iconW, iconW);
            int iconRad = Math.Max(Tok.Px(6), (int)Math.Round(iconW * 0.23f));

            Color haloColor = it.GlowColor.IsEmpty ? Tok.P.AccentRing : it.GlowColor;
            Tok.DrawHalo(g, iconBox, haloColor, 0.32f + 0.48f * hov);

            Bitmap iconBmp = it.Icon;
            bool drewIcon = false;
            if (iconBmp != null)
            {
                try
                {
                    int iw = iconBmp.Width;
                    int ih = iconBmp.Height;
                    if (iw > 0 && ih > 0)
                    {
                        using (GraphicsPath sq = Tok.Squircle(iconBox, iconRad))
                        using (TextureBrush tb = new TextureBrush(iconBmp, WrapMode.Clamp))
                        {
                            tb.TranslateTransform(iconBox.X, iconBox.Y);
                            tb.ScaleTransform(iconBox.Width / (float)iw, iconBox.Height / (float)ih);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.FillPath(tb, sq);

                            // 图标表面微妙顶光质感
                            if (!Tok.G.Opaque)
                            {
                                using (LinearGradientBrush gloss = new LinearGradientBrush(
                                    new Point(iconBox.X, iconBox.Y), new Point(iconBox.X, iconBox.Bottom),
                                    Tok.Alpha(Color.White, 0.22f), Tok.Alpha(Color.White, 0f)))
                                {
                                    ColorBlend cb = new ColorBlend(3);
                                    cb.Colors = new Color[] { Tok.Alpha(Color.White, 0.20f), Tok.Alpha(Color.White, 0f), Tok.Alpha(Color.Black, 0.08f) };
                                    cb.Positions = new float[] { 0f, 0.45f, 1f };
                                    gloss.InterpolationColors = cb;
                                    g.FillPath(gloss, sq);
                                }
                            }
                        }
                        drewIcon = true;
                    }
                }
                catch { drewIcon = false; }
            }
            if (!drewIcon)
            {
                PaintKindGlyph(g, iconBox, iconRad, it.Kind);
            }

            // 4) 名称（最多两行，居中，紧贴图标减少留白）
            if (_showLabels && _labelH > 0)
            {
                int labelTop = card.Y + Tok.Px(8) + _iconSize + Tok.Px(5);
                Rectangle tr = new Rectangle(card.X + Tok.Px(6), labelTop,
                    Math.Max(4, card.Width - Tok.Px(12)), _labelH);
                Color fg = it.Ok ? Tok.P.TextPrimary : Tok.P.Danger;
                TextRenderer.DrawText(g, it.Name, _labelFont, tr, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top |
                    TextFormatFlags.WordBreak | TextFormatFlags.WordEllipsis | TextFormatFlags.NoPadding);
            }

            // 5) 收藏星标
            if (it.Fav)
            {
                int d = Tok.Px(15);
                TextRenderer.DrawText(g, "\uE735", Tok.FIcon,
                    new Rectangle(card.Right - d - Tok.Px(5), card.Y + Tok.Px(5), d, d),
                    Tok.P.AccentRing,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            // 6) 目标失效徽标
            if (!it.Ok)
            {
                int d = Tok.Px(16);
                int dx = it.Fav ? Tok.Px(24) : Tok.Px(6);
                Rectangle badge = new Rectangle(card.Right - d - dx, card.Y + Tok.Px(6), d, d);
                Tok.FillRound(g, badge, d / 2, Tok.P.Warning);
                TextRenderer.DrawText(g, "!", Tok.FMicro, badge, Tok.P.OnAccent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        // 无真实图标时的连续圆角语义色块（网址 / 文件夹 / 文件）
        private void PaintKindGlyph(Graphics g, Rectangle box, int rad, string kind)
        {
            Color c1 = kind == "url" ? Tok.H("#38B4FF") : (kind == "folder" ? Tok.H("#FFB74D") : Tok.H("#7A8FA6"));
            Color c2 = kind == "url" ? Tok.H("#006CEE") : (kind == "folder" ? Tok.H("#E68A00") : Tok.H("#4F647B"));
            using (GraphicsPath sq = Tok.Squircle(box, rad))
            using (LinearGradientBrush br = new LinearGradientBrush(
                new Point(box.X, box.Y), new Point(box.Right, box.Bottom), c1, c2))
            {
                g.FillPath(br, sq);
            }
            string glyph = kind == "url" ? "\uE774" : (kind == "folder" ? "\uE838" : "\uE7C3");
            using (Font f = new Font(Tok.IconFamilyName, Math.Max(8f, box.Height * 0.44f), FontStyle.Regular, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, glyph, f, box, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        private void PaintEmpty(Graphics g)
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            using (Font big = new Font(Tok.IconFamilyName, Tok.Px(40), FontStyle.Regular, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, EmptyGlyph, big,
                    new Rectangle(0, h / 2 - Tok.Px(96), w, Tok.Px(64)),
                    Tok.Alpha(Tok.P.TextMuted, 0.55f),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            TextRenderer.DrawText(g, EmptyTitle, Tok.FHeadingM,
                new Rectangle(Tok.Px(24), h / 2 - Tok.Px(28), w - Tok.Px(48), Tok.Px(30)),
                Tok.P.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            TextRenderer.DrawText(g, EmptyHint, Tok.FCaption,
                new Rectangle(Tok.Px(24), h / 2 + Tok.Px(6), w - Tok.Px(48), Tok.Px(56)),
                Tok.P.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }

        private void PaintBar(Graphics g)
        {
            float a = _bar.Value;
            if (a <= 0.02f) return;
            int max = MaxOffset();
            if (max <= 0) return;

            int trackTop = Tok.Px(8);
            int trackH = Math.Max(1, ClientSize.Height - Tok.Px(16));
            int thumbH = Math.Max(Tok.Px(28), (int)(trackH * (ClientSize.Height / (float)(ClientSize.Height + max))));
            float ratio = Math.Max(0f, Math.Min(1f, ScrollOffset / (float)max));
            int thumbTop = trackTop + (int)((trackH - thumbH) * ratio);

            Rectangle thumb = new Rectangle(ViewWidth + Tok.Px(2), thumbTop, Tok.Px(5), thumbH);
            Color c = Tok.P.IsDark ? Color.White : Tok.P.TextMuted;
            Tok.FillRound(g, thumb, Tok.Px(3), Tok.Alpha(c, (Tok.P.IsDark ? 0.35f : 0.45f) * a));
        }
    }
}
