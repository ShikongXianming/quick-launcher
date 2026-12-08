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
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace QuickLaunch
{
    internal sealed class GridView : PFxControl
    {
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

        private List<AppItem> _items = new List<AppItem>();
        private List<CellFx> _fx = new List<CellFx>();

        private int _iconSize = Tok.Px(56);
        private bool _showLabels = true;
        private Font _labelFont;
        private int _labelH;
        private int _oneLineH;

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

        // 方案 A：全局唯一游走液态玻璃光垫（内容坐标系，带速度拉伸与主色平滑过渡）
        private readonly Spring _pillX = new Spring(0f, 340f, 25f);
        private readonly Spring _pillY = new Spring(0f, 340f, 25f);
        private readonly Spring _pillW = new Spring(92f, 340f, 25f);
        private readonly Spring _pillH = new Spring(104f, 340f, 25f);
        private readonly Spring _pillAlpha = new Spring(0f, 280f, 26f);
        private readonly Spring _pillR = new Spring(255f, 240f, 26f);
        private readonly Spring _pillG = new Spring(255f, 240f, 26f);
        private readonly Spring _pillB = new Spring(255f, 240f, 26f);
        private bool _pillInit;
        private Rectangle _lastPillDirty;
        private Bitmap _pillSceneBmp;

        private readonly Anim _bar = new Anim(0.35f);
        private long _cascadeStartMs = -1;
        private bool _cascadeActive;

        public event EventHandler SelectionChanged;
        public event EventHandler ActivateItem;
        public event EventHandler ContextMenuRequested;
        public event EventHandler<int> CtrlWheelDelta;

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
            _pillInit = false;
            _pillAlpha.Jump(0f);
            _lastPillDirty = Rectangle.Empty;

            Recalc();
            Relayout();
            if (_selected >= _items.Count) _selected = _items.Count - 1;
            UpdatePillTarget();
            Invalidate(ClientRectangle);
        }

        public void TriggerCascade()
        {
            if (Fx.ReducedMotion || _items.Count == 0)
            {
                _cascadeActive = false;
                _cascadeStartMs = -1;
                return;
            }
            _cascadeStartMs = Fx.NowMs;
            _cascadeActive = true;
            Fx.Request();
            Invalidate(ClientRectangle);
        }

        private float CascadeProgress(int index)
        {
            if (!_cascadeActive || _cascadeStartMs < 0) return 1f;
            int col = index % Math.Max(1, _cols);
            int row = index / Math.Max(1, _cols);
            int wave = Math.Min(10, col + row);
            float elapsed = (float)(Fx.NowMs - _cascadeStartMs) - wave * 15f;
            if (elapsed <= 0f) return 0f;
            const float dur = 200f;
            if (elapsed >= dur) return 1f;
            return Ease.Pop(elapsed / dur);
        }

        public void SetLayout(int gapLogical, bool autoColumns, int fixedColumns, bool showLabels)
        {
            _gapLogical = gapLogical;
            _autoCols = autoColumns;
            _fixedCols = fixedColumns;
            _showLabels = showLabels;
            _pillInit = false;
            Recalc();
            Relayout();
            UpdatePillTarget();
            Invalidate(ClientRectangle);
        }

        public void SetIconSizeFast(int iconSize)
        {
            int next = Math.Max(Tok.Px(24), iconSize);
            if (_iconSize == next) return;
            _iconSize = next;
            _pillInit = false;
            _lastPillDirty = Rectangle.Empty;
            Recalc();
            Relayout();
            UpdatePillTarget();
            Invalidate(ClientRectangle);
        }

        // ------------------------------------------------------------ 尺寸 ---
        // 收紧卡片留白，突出连续圆角大图标的主视觉
        private void Recalc()
        {
            _labelFont = _iconSize >= Tok.Px(76) ? Tok.FBody : Tok.FCaption;
            if (_showLabels)
            {
                Size one = TextRenderer.MeasureText("名称", _labelFont,
                    new Size(Tok.Px(600), Tok.Px(600)),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                Size two = TextRenderer.MeasureText("名称\n名称", _labelFont,
                    new Size(Tok.Px(600), Tok.Px(600)),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                _oneLineH = one.Height + Tok.Px(2);
                _labelH = two.Height + Tok.Px(2);
            }
            else { _oneLineH = 0; _labelH = 0; }

            int padTop = Tok.Px(12);
            int padBot = Tok.Px(8);
            int gapLabel = Tok.Px(6);
            _tw = Math.Max(_iconSize + Tok.Px(22), Tok.Px(86));
            _th = padTop + _iconSize + (_showLabels ? gapLabel + _labelH : Tok.Px(6)) + padBot;
            _pad = Tok.Px(26);
            _gap = Tok.Px(_gapLogical);
        }

        private Rectangle StageRect()
        {
            int mx = Tok.Px(16);
            int mt = Tok.Px(4);
            int mb = Tok.Px(8);
            return new Rectangle(mx, mt, Math.Max(Tok.Px(80), ClientSize.Width - mx * 2), Math.Max(Tok.Px(60), ClientSize.Height - mt - mb));
        }

        private void PaintGridStageBase(Graphics g)
        {
            if (Tok.G.Opaque) return;
            Rectangle sr = StageRect();
            if (sr.Width < 32 || sr.Height < 32) return;
            int rad = Tok.Px(26);
            bool dark = Tok.P.IsDark;

            // 1) 轻盈浮空环境影，将图标舞台托离背景画布
            LiquidLens.DrawCachedSquircleShadow(g, new RectangleF(sr.X, sr.Y, sr.Width, sr.Height), rad, dark ? 0.44f : 0.16f, 0f, Tok.Pf(5f));

            using (GraphicsPath gp = Tok.Squircle(sr, rad))
            {
                Color cTop = dark ? Tok.Alpha(Color.White, 0.075f) : Tok.Alpha(Color.White, 0.56f);
                Color cBot = dark ? Tok.Alpha(Color.White, 0.032f) : Tok.Alpha(Tok.H("#F3F7FD"), 0.34f);
                using (LinearGradientBrush fill = new LinearGradientBrush(
                    new Point(sr.X, sr.Y), new Point(sr.X, sr.Bottom), cTop, cBot))
                    g.FillPath(fill, gp);

                // 顶部柔和曲面玻璃穹顶反光
                GraphicsState st = g.Save();
                try
                {
                    g.SetClip(gp, CombineMode.Intersect);
                    Rectangle topR = new Rectangle(sr.X, sr.Y, sr.Width, Math.Max(Tok.Px(34), sr.Height / 5));
                    using (LinearGradientBrush sheen = new LinearGradientBrush(
                        new Point(topR.X, topR.Y), new Point(topR.X, topR.Bottom),
                        Tok.Alpha(Color.White, dark ? 0.085f : 0.36f), Tok.Alpha(Color.White, 0f)))
                        g.FillRectangle(sheen, topR);
                }
                finally { g.Restore(st); }
            }
        }

        private void PaintGridStageRim(Graphics g)
        {
            if (Tok.G.Opaque) return;
            Rectangle sr = StageRect();
            if (sr.Width < 32 || sr.Height < 32) return;
            int rad = Tok.Px(26);
            bool dark = Tok.P.IsDark;

            Rectangle inner = Rectangle.Inflate(sr, -1, -1);
            if (inner.Width > 8 && inner.Height > 8)
            {
                using (GraphicsPath ip = Tok.Squircle(inner, Math.Max(4, rad - 1)))
                using (LinearGradientBrush rim = new LinearGradientBrush(
                    new Point(inner.X, inner.Y), new Point(inner.Right, inner.Bottom),
                    Tok.Alpha(Color.White, dark ? 0.28f : 0.92f),
                    Tok.Alpha(Color.White, dark ? 0.08f : 0.28f)))
                using (Pen rp = new Pen(rim, 1.15f))
                    g.DrawPath(rp, ip);
            }

            using (GraphicsPath op = Tok.Squircle(sr, rad))
            using (Pen pen = new Pen(dark ? Tok.Alpha(Color.White, 0.16f) : Tok.Alpha(Tok.H("#0F172A"), 0.075f), 1f))
                g.DrawPath(pen, op);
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
                fx.Lift.To(1.0f, true);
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
            Rectangle card = CardRect(idx);
            float cx = card.X + card.Width * 0.5f;
            float cy = card.Y + Tok.Px(12) + _iconSize * 0.5f;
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
            int w = TextRenderer.MeasureText(name, _labelFont,
                new Size(Tok.Px(600), Tok.Px(100)), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            return w <= Math.Max(8, _tw - Tok.Px(8)) ? _oneLineH : _labelH;
        }

        private void UpdatePillTarget()
        {
            int target = _hover >= 0 ? _hover : (_kbdNav && _gridFocus && _selected >= 0 ? _selected : -1);
            if (target >= 0 && target < _items.Count)
            {
                int col = target % Math.Max(1, _cols);
                int row = target / Math.Max(1, _cols);
                int left = GridLeft();
                float cellX = left + col * (_tw + _gap);
                float cellY = _pad + row * (_th + _gap);
                // 按图标顶部至实际 1/2 行名称底部的精确中点对称包覆，让图标与文字在游走光垫内视觉完全居中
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

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_pillSceneBmp != null) { try { _pillSceneBmp.Dispose(); } catch { } _pillSceneBmp = null; }
            }
            base.Dispose(disposing);
        }

        private RectangleF CurrentPillRectF()
        {
            float speedX = Math.Min(Tok.Pf(14f), Math.Abs(_pillX.Velocity) * 0.012f);
            float speedY = Math.Min(Tok.Pf(10f), Math.Abs(_pillY.Velocity) * 0.012f);
            float pw = _pillW.Value + speedX - speedY * 0.20f;
            float ph = _pillH.Value + speedY - speedX * 0.16f;
            float screenY = _pillY.Value - ScrollOffset;
            return new RectangleF(
                _pillX.Value - (pw - _pillW.Value) * 0.5f,
                screenY - (ph - _pillH.Value) * 0.5f,
                pw, ph);
        }

        private Rectangle PillDirtyRect()
        {
            Rectangle r = Rectangle.Round(CurrentPillRectF());
            int m = Tok.Px(30);
            return Rectangle.Inflate(r, m, m);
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
                    _fx[prev].Hover.To(0f, false);
                    UpdateCellSpring(prev);
                    Invalidate(DispRect(prev));
                }
                if (_hover >= 0)
                {
                    _fx[_hover].Hover.To(1f, false);
                    UpdateCellSpring(_hover);
                    UpdateCellTilt(_hover, _ptr);
                    SetSelected(_hover, false);
                    Invalidate(DispRect(_hover));
                }
                UpdatePillTarget();
                InvalidatePillRegion();
                Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
                ShowBar(true);
            }
            else if (_hover >= 0)
            {
                UpdateCellTilt(_hover, _ptr);
                Invalidate(DispRect(_hover));
            }
        }

        private void InvalidatePillRegion()
        {
            Rectangle cur = PillDirtyRect();
            Rectangle dirty = _lastPillDirty.IsEmpty ? cur : Rectangle.Union(_lastPillDirty, cur);
            _lastPillDirty = cur;
            Invalidate(dirty);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            int prev = _hover;
            _hover = -1;
            _hasPtr = false;
            if (prev >= 0 && prev < _fx.Count)
            {
                _fx[prev].Hover.To(0f, false);
                UpdateCellSpring(prev);
            }
            UpdatePillTarget();
            InvalidatePillRegion();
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
            if (pressedIdx >= 0 && pressedIdx < _fx.Count)
            {
                UpdateCellSpring(pressedIdx);
                _fx[pressedIdx].IconScale.Nudge(0f, 1.8f, true);
            }
            if (idx >= 0 && idx == pressedIdx)
            {
                if (pressedIdx < _fx.Count && !Fx.ReducedMotion)
                {
                    _fx[pressedIdx].Burst.Jump(0f);
                    _fx[pressedIdx].Burst.To(1f, 340, Ease.Pop);
                    Invalidate(DispRect(pressedIdx));
                }
                SetSelected(idx, false);
                if (ActivateItem != null) ActivateItem(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if ((ModifierKeys & Keys.Control) == Keys.Control)
            {
                if (CtrlWheelDelta != null) CtrlWheelDelta(this, e.Delta > 0 ? 6 : -6);
                return;
            }
            ScrollBy(-e.Delta * 0.85f);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _pillInit = false;
            Relayout();
            UpdatePillTarget();
            Invalidate(ClientRectangle);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); _gridFocus = true; UpdatePillTarget(); Invalidate(ClientRectangle); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); _gridFocus = false; UpdatePillTarget(); Invalidate(ClientRectangle); }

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
            UpdatePillTarget();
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
            if (_selected < 0) { SetSelected(0, true); UpdatePillTarget(); EnsureVisible(0); return; }
            int col = _selected % _cols, row = _selected / _cols;
            col += dx; row += dy;
            if (col < 0) col = 0;
            if (col > _cols - 1) col = _cols - 1;
            if (row < 0) row = 0;
            int idx = row * _cols + col;
            if (idx >= _items.Count) idx = _items.Count - 1;
            SetSelected(idx, true);
            UpdatePillTarget();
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

            bool pillMoved = false;
            if (_pillX.Step(now)) pillMoved = true;
            if (_pillY.Step(now)) pillMoved = true;
            if (_pillW.Step(now)) pillMoved = true;
            if (_pillH.Step(now)) pillMoved = true;
            if (_pillAlpha.Step(now)) pillMoved = true;
            if (_pillR.Step(now)) pillMoved = true;
            if (_pillG.Step(now)) pillMoved = true;
            if (_pillB.Step(now)) pillMoved = true;
            if (pillMoved)
            {
                if (!scrolled) InvalidatePillRegion();
                changed = true;
            }

            if (_cascadeActive)
            {
                Invalidate(ClientRectangle);
                scrolled = true;
                changed = true;
                if (now - _cascadeStartMs >= 400)
                    _cascadeActive = false;
            }

            for (int i = 0; i < _fx.Count; i++)
            {
                bool c = false;
                if (_fx[i].Hover.Step(now)) c = true;
                if (_fx[i].Lift.Step(now)) c = true;
                if (_fx[i].IconScale.Step(now)) c = true;
                if (_fx[i].TiltX.Step(now)) c = true;
                if (_fx[i].TiltY.Step(now)) c = true;
                if (_fx[i].Ripple.Step(now)) c = true;
                if (_fx[i].Burst.Step(now)) c = true;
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

        private static int ClampByte(float v)
        {
            if (v <= 0f) return 0;
            if (v >= 255f) return 255;
            return (int)Math.Round(v);
        }

        // ------------------------------------------------------------ 绘制 ---
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            PaintGridStageBase(g);

            if (_items.Count == 0)
            {
                PaintEmpty(g);
                PaintGridStageRim(g);
                PaintBar(g);
                return;
            }

            Rectangle sr = StageRect();
            GraphicsState stageSt = g.Save();
            try
            {
                if (!Tok.G.Opaque && sr.Width > 32 && sr.Height > 32)
                {
                    using (GraphicsPath sc = Tok.Squircle(Rectangle.Inflate(sr, -2, -2), Tok.Px(24)))
                        g.SetClip(sc, CombineMode.Intersect);
                }

                Rectangle clip = e.ClipRectangle;
                int rowH = Math.Max(1, _th + _gap);
                int off = ScrollOffset;
                int firstRow = Math.Max(0, (off + clip.Top - _pad) / rowH - 1);
                int lastRow = Math.Min(RowCount() - 1, (off + clip.Bottom - _pad) / rowH + 1);
                int first = Math.Max(0, firstRow * _cols);
                int last = Math.Min(_items.Count - 1, (lastRow + 1) * _cols - 1);

                // 1) 绘制可见软件图标（悬停图标最后绘于顶层，保留 100% 原色与 3D 视差微倾）
                int deferHover = -1;
                for (int i = first; i <= last; i++)
                {
                    Rectangle disp = DispRect(i);
                    if (!disp.IntersectsWith(clip)) continue;
                    if (i == _hover) { deferHover = i; continue; }
                    PaintCell(g, i);
                }
                if (deferHover >= 0) PaintCell(g, deferHover);

                // 2) 真·光学折射游走液态玻璃光垫（严格复刻参考图：滑过相邻图标边缘时实时折射弯曲 + 虹彩 RGB 色散，落定后居中图标保持锐利）
                float pillA = Math.Max(0f, Math.Min(1f, _pillAlpha.Value));
                if (pillA > 0.01f && !Tok.G.Opaque)
                {
                    RectangleF pillF = CurrentPillRectF();
                    _lastPillDirty = Rectangle.Inflate(Rectangle.Round(pillF), Tok.Px(30), Tok.Px(30));
                    int margin = Tok.Px(26);
                    Rectangle srcR = Rectangle.Inflate(Rectangle.Round(pillF), margin, margin);
                    srcR.Intersect(ClientRectangle);
                    if (srcR.Width > 8 && srcR.Height > 8)
                    {
                        if (_pillSceneBmp == null || _pillSceneBmp.Width < srcR.Width || _pillSceneBmp.Height < srcR.Height)
                        {
                            if (_pillSceneBmp != null) { try { _pillSceneBmp.Dispose(); } catch { } }
                            _pillSceneBmp = new Bitmap(Math.Max(srcR.Width, 240), Math.Max(srcR.Height, 240), PixelFormat.Format32bppRgb);
                        }

                        using (Graphics pg = Graphics.FromImage(_pillSceneBmp))
                        {
                            pg.SmoothingMode = SmoothingMode.AntiAlias;
                            pg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            pg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                            pg.TranslateTransform(-srcR.X, -srcR.Y);
                            PaintControlBg(pg);
                            PaintGridStageBase(pg);

                            int pFirstRow = Math.Max(0, (off + srcR.Top - _pad) / rowH - 1);
                            int pLastRow = Math.Min(RowCount() - 1, (off + srcR.Bottom - _pad) / rowH + 1);
                            int pFirst = Math.Max(0, pFirstRow * _cols);
                            int pLast = Math.Min(_items.Count - 1, (pLastRow + 1) * _cols - 1);
                            int pHover = -1;
                            for (int i = pFirst; i <= pLast; i++)
                            {
                                if (!DispRect(i).IntersectsWith(srcR)) continue;
                                if (i == _hover) { pHover = i; continue; }
                                PaintCell(pg, i);
                            }
                            if (pHover >= 0) PaintCell(pg, pHover);
                        }

                        RectangleF localPillF = new RectangleF(pillF.X - srcR.X, pillF.Y - srcR.Y, pillF.Width, pillF.Height);
                        PointF localPtr = new PointF(_ptr.X - srcR.X, _ptr.Y - srcR.Y);
                        Color amb = Color.FromArgb(255, ClampByte(_pillR.Value), ClampByte(_pillG.Value), ClampByte(_pillB.Value));
                        LiquidLens.DrawRefractingGlidingPill(g, _pillSceneBmp, localPillF, Tok.Px(26), amb, pillA, Tok.P.IsDark, false, _hasPtr, localPtr, srcR.X, srcR.Y);
                    }
                }
            }
            finally { g.Restore(stageSt); }

            PaintGridStageRim(g);
            PaintBar(g);
        }

        private void PaintCell(Graphics g, int i)
        {
            AppItem it = _items[i];
            CellFx fx = _fx[i];
            float cas = CascadeProgress(i);
            if (cas <= 0.01f) return;

            float hov = Math.Max(0f, Math.Min(1f, fx.Hover.Value));
            float isc = fx.IconScale.Value * (0.86f + 0.14f * cas);
            int liftY = (int)Math.Round(Tok.Pf(fx.Lift.Value) + (1f - cas) * Tok.Pf(12f));

            Rectangle card = CardRect(i);
            int baseX = card.X + (card.Width - _iconSize) / 2;
            int baseY = card.Y + Tok.Px(12) + liftY;
            Rectangle baseIconBox = new Rectangle(baseX, baseY, _iconSize, _iconSize);

            int iconW = Math.Max(8, (int)Math.Round(_iconSize * isc));
            int ix = card.X + (card.Width - iconW) / 2;
            int iy = baseY - (iconW - _iconSize) / 2;
            Rectangle iconBox = new Rectangle(ix, iy, iconW, iconW);
            int iconRad = Math.Max(Tok.Px(6), (int)Math.Round(iconW * 0.235f));

            Color glowTone = it.GlowColor.IsEmpty ? Color.White : it.GlowColor;

            // 1) 方案 B：100% 零变形原色连续圆角图标 + 预缓存柔光阴影 + 悬停 3D 视差微倾与斜向镜面扫光
            Bitmap iconBmp = it.Icon;
            if (!Tok.G.Opaque)
            {
                LiquidLens.DrawSpatialGlassIcon(g, iconBmp, it.Kind, baseIconBox, _iconSize, glowTone,
                    Tok.P.IsDark, false, isc, hov, fx.TiltX.Value, fx.TiltY.Value, fx.Ripple);
                if (fx.Burst.Busy)
                    LiquidLens.DrawLaunchBurst(g, new RectangleF(iconBox.X, iconBox.Y, iconBox.Width, iconBox.Height), iconRad, fx.Burst.Value, glowTone, Tok.P.IsDark);
            }
            else
            {
                if (i == _hover || (i == _selected && _kbdNav && _gridFocus))
                {
                    Tok.FillSquircle(g, card, Tok.Px(14), Tok.P.Sunken);
                    Tok.StrokeSquircle(g, card, Tok.Px(14), Tok.P.Divider, 1f);
                }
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
            }

            // 2) 名称（GDI+ 抗锯齿绘制，严格响应 TranslateTransform，确保光学游走光垫经过时完整折射且绝不吞字！）
            if (_showLabels && _labelH > 0)
            {
                int labelTop = card.Y + Tok.Px(12) + _iconSize + Tok.Px(6) + (int)Math.Round(liftY * 0.30f);
                RectangleF tr = new RectangleF(card.X + Tok.Px(2), labelTop,
                    Math.Max(4, card.Width - Tok.Px(4)), _labelH);
                Color fg = it.Ok ? Tok.P.TextPrimary : Tok.P.Danger;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using (StringFormat sf = new StringFormat(StringFormatFlags.LineLimit))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Near;
                    sf.Trimming = StringTrimming.EllipsisWord;
                    using (SolidBrush br = new SolidBrush(fg))
                        g.DrawString(it.Name, _labelFont, br, tr, sf);
                }
            }

            // 3) 收藏星标（GDI+ 绘制，同步进折射层）
            if (it.Fav)
            {
                int d = Tok.Px(15);
                RectangleF sr = new RectangleF(iconBox.Right - d + Tok.Px(3), iconBox.Y - Tok.Px(3), d, d);
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    using (SolidBrush br = new SolidBrush(Tok.H("#FFD60A")))
                        g.DrawString("\uE735", Tok.FIcon, br, sr, sf);
                }
            }

            // 4) 目标失效徽标
            if (!it.Ok)
            {
                int d = Tok.Px(16);
                int dx = it.Fav ? Tok.Px(18) : -Tok.Px(3);
                Rectangle badge = new Rectangle(iconBox.Right - d - dx, iconBox.Y - Tok.Px(3), d, d);
                Tok.FillRound(g, badge, d / 2, Tok.P.Warning);
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    using (SolidBrush br = new SolidBrush(Tok.P.OnAccent))
                        g.DrawString("!", Tok.FMicro, br, new RectangleF(badge.X, badge.Y, badge.Width, badge.Height), sf);
                }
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
