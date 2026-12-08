// ============================================================================
//  Anim.cs —— 动效引擎（Phase 4 的底座）
//  * 单个共享 16ms ticker（≈60fps），用 Stopwatch 提供 delta 时间，不每控件开 Timer
//  * 空闲即停，不空转 CPU
//  * 响应系统"减少动态效果"：transform 类动效直接到位，颜色类仍然过渡（Plan §3）
// ============================================================================

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace QuickLaunch
{
    // ------------------------------------------------------------ 缓动曲线 ---
    internal static class Ease
    {
        // Plan §3 全局参数
        public static float Standard(float t) { return Bezier(0.25f, 0.10f, 0.25f, 1.00f, t); }   // ease
        public static float Press(float t) { return Bezier(0.40f, 0.00f, 0.60f, 1.00f, t); }      // 按压
        public static float Pop(float t) { return Bezier(0.00f, 0.00f, 0.20f, 1.00f, t); }        // 弹出
        public static float Linear(float t) { return t; }

        // 三次贝塞尔：给定 x（0-1 进度）反解参数 t，再取 y
        public static float Bezier(float x1, float y1, float x2, float y2, float x)
        {
            if (x <= 0f) return 0f;
            if (x >= 1f) return 1f;
            float lo = 0f, hi = 1f, t = x;
            for (int i = 0; i < 18; i++)
            {
                t = (lo + hi) * 0.5f;
                if (Cubic(x1, x2, t) < x) lo = t; else hi = t;
            }
            return Cubic(y1, y2, t);
        }

        private static float Cubic(float p1, float p2, float t)
        {
            float u = 1f - t;
            return 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t;
        }
    }

    // ------------------------------------------------------------ 动画值 ---
    internal sealed class Anim
    {
        private float _value;
        private float _from, _to;
        private long _start;
        private int _dur;
        private Func<float, float> _ease = Ease.Standard;
        private bool _busy;

        public Anim(float initial) { _value = _from = _to = initial; }

        public float Value { get { return _value; } }
        public bool Busy { get { return _busy; } }

        public void Jump(float v)
        {
            _value = _from = _to = v;
            _busy = false;
        }

        /// <param name="isTransform">true = 位移/缩放类；"减少动态效果"开启时直接到位</param>
        public void To(float target, int durationMs, Func<float, float> ease, bool isTransform)
        {
            if (isTransform && Fx.ReducedMotion) { Jump(target); return; }
            if (Math.Abs(_value - target) < 0.0005f && !_busy) { Jump(target); return; }
            if (Math.Abs(_to - target) < 0.0005f && _busy) return;

            _from = _value;
            _to = target;
            _dur = Math.Max(1, durationMs);
            _start = Fx.NowMs;
            _ease = ease ?? Ease.Standard;
            _busy = true;
            Fx.Request();
        }

        public void To(float target, int durationMs, Func<float, float> ease)
        {
            To(target, durationMs, ease, false);
        }

        /// 推进一帧；返回 true 表示值发生了变化（需要重绘）
        public bool Step(long now)
        {
            if (!_busy) return false;
            float t = (now - _start) / (float)_dur;
            if (t >= 1f)
            {
                _value = _to;
                _busy = false;
                return true;
            }
            if (t < 0f) t = 0f;
            _value = _from + (_to - _from) * _ease(t);
            return true;
        }
    }

    // -------------------------------------------------------- 弹簧物理引擎 ---
    // 对标 Apple CASpringAnimation 二阶阻尼弹簧：天然速度继承、丝滑回弹、不生硬重启
    internal sealed class Spring
    {
        private float _value;
        private float _target;
        private float _vel;
        private float _k;
        private float _d;
        private double _lastMs;
        private bool _busy;

        public Spring(float initial, float stiffness, float damping)
        {
            _value = _target = initial;
            _k = stiffness;
            _d = damping;
        }

        public Spring(float initial) : this(initial, 380f, 26f) { }

        public float Value { get { return _value; } }
        public float Target { get { return _target; } }
        public float Velocity { get { return _vel; } }
        public bool Busy { get { return _busy; } }

        public void Configure(float stiffness, float damping) { _k = stiffness; _d = damping; }

        public void Jump(float v)
        {
            _value = _target = v;
            _vel = 0f;
            _busy = false;
            _lastMs = 0;
        }

        public void To(float target, bool isTransform)
        {
            if (isTransform && Fx.ReducedMotion) { Jump(target); return; }
            _target = target;
            if (!_busy && Math.Abs(_value - _target) < 0.0005f && Math.Abs(_vel) < 0.001f)
            {
                _value = _target;
                _vel = 0f;
                return;
            }
            if (!_busy) _lastMs = Fx.NowMsPrecise;
            _busy = true;
            Fx.Request();
        }

        public void To(float target) { To(target, true); }

        public void Nudge(float deltaValue, float addVel, bool isTransform)
        {
            if (isTransform && Fx.ReducedMotion) { Jump(_target + deltaValue); return; }
            _value += deltaValue;
            _vel += addVel;
            if (!_busy) _lastMs = Fx.NowMsPrecise;
            _busy = true;
            Fx.Request();
        }

        public bool Step(long now)
        {
            if (!_busy) return false;
            double nowP = Fx.NowMsPrecise;
            if (_lastMs <= 0.0) _lastMs = nowP - 8.333;
            float dt = (float)((nowP - _lastMs) * 0.001);
            _lastMs = nowP;
            if (dt < 0.0005f) dt = 0.0005f;
            if (dt > 0.032f) dt = 0.032f;

            // 两步半隐式欧拉积分：高刚度下依然绝对稳定
            float h = dt * 0.5f;
            for (int i = 0; i < 2; i++)
            {
                float force = -_k * (_value - _target) - _d * _vel;
                _vel += force * h;
                _value += _vel * h;
            }

            if (Math.Abs(_vel) < 0.001f && Math.Abs(_value - _target) < 0.0008f)
            {
                _value = _target;
                _vel = 0f;
                _busy = false;
                return true;
            }
            return true;
        }
    }

    // -------------------------------------------------------- 点击玻璃涟漪 ---
    internal sealed class Ripple
    {
        private long _start;
        private int _dur = 420;
        private bool _active;
        public float X, Y;
        public float Progress;

        public bool Active { get { return _active; } }

        public void Trigger(float x, float y, int durationMs)
        {
            if (Fx.ReducedMotion) return;
            X = x;
            Y = y;
            _dur = Math.Max(120, durationMs);
            _start = Fx.NowMs;
            Progress = 0f;
            _active = true;
            Fx.Request();
        }

        public bool Step(long now)
        {
            if (!_active) return false;
            float t = (now - _start) / (float)_dur;
            if (t >= 1f)
            {
                Progress = 1f;
                _active = false;
                return true;
            }
            if (t < 0f) t = 0f;
            Progress = Ease.Pop(t);
            return true;
        }
    }

    // ------------------------------------------------------------ 收帧接口 ---
    internal interface IFxTick
    {
        bool FxStep(long now);
    }

    // ------------------------------------------------------------ 全局 VSync 帧调度器 ---
    // 使用独立后台线程同步 DwmFlush（显示器垂直同步 60/120/144Hz）+ PostMessage 高优先级派发：
    // * 彻底根治 WinForms Timer（最低优先级 WM_TIMER）在移动鼠标时被饿死掉帧到 20fps 的顽疾
    // * Interlocked 单帧合并保证永不堆积消息；全部动画静止后后台线程立即休眠，0% CPU 占用
    internal static class Fx
    {
        public static bool ReducedMotion = false;

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);
        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private const int WM_APP_FRAME = 0x8001;

        private sealed class FrameSink : NativeWindow
        {
            public FrameSink()
            {
                CreateParams cp = new CreateParams();
                cp.Caption = "QLFxFrameSink";
                CreateHandle(cp);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_APP_FRAME)
                {
                    try { OnTick(); }
                    finally
                    {
                        Interlocked.Exchange(ref _lastTickEndTicks, _sw.ElapsedTicks);
                        Interlocked.Exchange(ref _pending, 0);
                    }
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private static bool _periodHeld;
        private static readonly List<IFxTick> _targets = new List<IFxTick>();
        private static readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
        private static readonly double _ticksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        private static bool _force;

        private static FrameSink _sink;
        private static IntPtr _sinkHwnd = IntPtr.Zero;
        private static Thread _pacerThread;
        private static AutoResetEvent _wakeEvent;
        private static volatile int _active;
        private static volatile int _alive;
        private static int _pending;
        private static long _lastTickEndTicks;
        private static System.Windows.Forms.Timer _fallbackTimer;

        public static void FlushDwmOnce()
        {
            try { DwmFlush(); } catch { }
        }

        // 诊断用：累计 tick 数 / 帧率测量
        public static int TickCount;
        public static int FrameMs;
        public static int MinFrameMs = int.MaxValue;
        public static int MaxFrameMs;
        public static long SumFrameMs;
        public static int BeginPeriodRet = -1;

        public static long NowMs { get { return _sw.ElapsedMilliseconds; } }
        public static double NowMsPrecise { get { return _sw.ElapsedTicks * _ticksToMs; } }

        public static void Register(IFxTick t)
        {
            if (!_targets.Contains(t)) _targets.Add(t);
        }

        public static void Unregister(IFxTick t)
        {
            _targets.Remove(t);
        }

        private static void EnsurePacer()
        {
            if (_sink != null && _sinkHwnd != IntPtr.Zero) return;
            try
            {
                _sink = new FrameSink();
                _sinkHwnd = _sink.Handle;
                _wakeEvent = new AutoResetEvent(false);
                _alive = 1;
                _pacerThread = new Thread(PacerLoop);
                _pacerThread.IsBackground = true;
                _pacerThread.Priority = ThreadPriority.AboveNormal;
                _pacerThread.Name = "QL-VSyncPacer";
                _pacerThread.Start();
            }
            catch
            {
                _sink = null;
                _sinkHwnd = IntPtr.Zero;
                if (_fallbackTimer == null)
                {
                    _fallbackTimer = new System.Windows.Forms.Timer();
                    _fallbackTimer.Interval = 8;
                    _fallbackTimer.Tick += delegate { OnTick(); };
                }
            }
        }

        private static void PacerLoop()
        {
            long lastPostTicks = 0;
            while (_alive == 1)
            {
                if (_active == 0)
                {
                    AutoResetEvent ev = _wakeEvent;
                    if (ev != null)
                    {
                        try { ev.WaitOne(250); } catch { break; }
                    }
                    else Thread.Sleep(16);
                    continue;
                }

                long t0 = _sw.ElapsedTicks;
                bool flushed = false;
                try { flushed = (DwmFlush() == 0); } catch { flushed = false; }
                long nowT = _sw.ElapsedTicks;
                double flushMs = (nowT - t0) * _ticksToMs;
                if (!flushed || flushMs < 1.5)
                {
                    Thread.Sleep(8);
                    nowT = _sw.ElapsedTicks;
                }

                // 严格背压保护：若上一帧仍在 UI 线程绘制中，跳过本次 VSync 绝不堆积消息（根治卡死）
                if (Interlocked.CompareExchange(ref _pending, 0, 0) != 0)
                    continue;

                // 240Hz 等超高刷屏按整倍 VSync 节拍稳锁 100-120Hz，避免无意义双倍重绘并保证鼠标输入零阻塞
                double sincePost = lastPostTicks > 0 ? (nowT - lastPostTicks) * _ticksToMs : 100.0;
                if (sincePost < 6.5)
                    continue;

                if (_active == 1 && _alive == 1)
                {
                    IntPtr h = _sinkHwnd;
                    if (h != IntPtr.Zero && Interlocked.CompareExchange(ref _pending, 1, 0) == 0)
                    {
                        lastPostTicks = nowT;
                        if (!PostMessage(h, WM_APP_FRAME, IntPtr.Zero, IntPtr.Zero))
                            Interlocked.Exchange(ref _pending, 0);
                    }
                }
            }
        }

        public static void Request()
        {
            EnsurePacer();
            if (!_periodHeld)
            {
                try { BeginPeriodRet = (int)timeBeginPeriod(1); _periodHeld = true; } catch { }
            }
            if (_sinkHwnd != IntPtr.Zero)
            {
                if (_active == 0)
                {
                    _active = 1;
                    AutoResetEvent ev = _wakeEvent;
                    if (ev != null) { try { ev.Set(); } catch { } }
                    // 仅从休眠唤醒且距上一帧已有余量时才立即抢发首帧，防止高频事件重入堆积
                    long endT = Interlocked.Read(ref _lastTickEndTicks);
                    double sinceEnd = endT > 0 ? (_sw.ElapsedTicks - endT) * _ticksToMs : 100.0;
                    if (sinceEnd >= 5.0 && Interlocked.CompareExchange(ref _pending, 1, 0) == 0)
                    {
                        if (!PostMessage(_sinkHwnd, WM_APP_FRAME, IntPtr.Zero, IntPtr.Zero))
                            Interlocked.Exchange(ref _pending, 0);
                    }
                }
            }
            else if (_fallbackTimer != null && !_fallbackTimer.Enabled)
            {
                _fallbackTimer.Start();
            }
        }

        private static void StopTimer()
        {
            _active = 0;
            if (_fallbackTimer != null) _fallbackTimer.Stop();
            _lastTick = 0;
            if (_periodHeld)
            {
                try { timeEndPeriod(1); } catch { }
                _periodHeld = false;
            }
        }

        public static void Shutdown()
        {
            _force = false;
            _active = 0;
            _alive = 0;
            StopTimer();
            if (_wakeEvent != null)
            {
                try { _wakeEvent.Set(); } catch { }
                try { _wakeEvent.Close(); } catch { }
                _wakeEvent = null;
            }
            if (_fallbackTimer != null)
            {
                try { _fallbackTimer.Dispose(); } catch { }
                _fallbackTimer = null;
            }
            if (_sink != null)
            {
                try { _sink.DestroyHandle(); } catch { }
                _sink = null;
                _sinkHwnd = IntPtr.Zero;
            }
            _targets.Clear();
            LiquidLens.Shutdown();
        }

        public static void ForceRun(bool on)
        {
            _force = on;
            if (on) Request();
        }

        private static long _lastTick;

        private static void OnTick()
        {
            long now = NowMs;
            FrameMs = _lastTick == 0 ? 16 : (int)Math.Max(1L, Math.Min(1000L, now - _lastTick));
            _lastTick = now;
            TickCount++;
            if (FrameMs < MinFrameMs) MinFrameMs = FrameMs;
            if (FrameMs > MaxFrameMs) MaxFrameMs = FrameMs;
            SumFrameMs += FrameMs;

            bool any = false;
            for (int i = _targets.Count - 1; i >= 0; i--)
            {
                if (i >= _targets.Count) continue;
                try { if (_targets[i].FxStep(now)) any = true; }
                catch { }
            }
            if (!any && !_force) StopTimer();
        }

        // 读系统"减少动态效果"（SPI_GETCLIENTAREAANIMATION）
        public static void DetectReducedMotion()
        {
            try
            {
                bool anim = true;
                if (!Native.SystemParametersInfo(0x1042, 0, ref anim, 0)) anim = true;
                ReducedMotion = !anim;
            }
            catch { ReducedMotion = false; }
        }
    }
}
