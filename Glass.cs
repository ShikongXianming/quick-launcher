// ============================================================================
//  Glass.cs —— 系统背景材质能力层（Phase 2）
//
//  职责：集中所有 DWM / 合成相关的 P/Invoke 与降级判断。
//  * Win11 22H2+  → DWMWA_SYSTEMBACKDROP_TYPE = Mica
//  * Win11 21H2   → DWMWA_MICA_EFFECT（旧开关）
//  * Win10 1809+  → SetWindowCompositionAttribute Acrylic
//  * 其它/失败     → 纯色（solid），绝不让窗口变成透明或黑屏
//
//  ⚠ 重要限制（如实说明）：
//  WinForms 的客户区由 GDI 不透明绘制，DWM 材质只会在"窗口框架/标题栏"区域可见，
//  不会透过我们自己绘制的客户区显示。要让材质穿透客户区需要把整个客户区做成透明合成，
//  那会牺牲文字清晰度并产生黑底/闪烁风险（本 Plan 明确禁止）。
//  因此客户区的"玻璃感"来自 Theme.GlassSurface 的分层半透明 + 细边框 + 缓存阴影，
//  系统材质负责窗口整体质感（标题栏），两者叠加而不互相干扰。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace QuickLaunch
{
    internal static class Glass
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public int GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmIsCompositionEnabled(out bool enabled);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        // 无应用程序清单时 Environment.OSVersion 会谎报 6.2.9200（Win8.1），
        // 必须用 RtlGetVersion 拿真实 build，否则 Win11 的 Mica 判定永远失败。
        [StructLayout(LayoutKind.Sequential)]
        private struct OSVERSIONINFOEX
        {
            public int dwOSVersionInfoSize;
            public int dwMajorVersion;
            public int dwMinorVersion;
            public int dwBuildNumber;
            public int dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public short wServicePackMajor;
            public short wServicePackMinor;
            public short wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        [DllImport("ntdll.dll")]
        private static extern int RtlGetVersion(ref OSVERSIONINFOEX versionInfo);

        private static int RealBuild()
        {
            try
            {
                OSVERSIONINFOEX v = new OSVERSIONINFOEX();
                v.dwOSVersionInfoSize = Marshal.SizeOf(typeof(OSVERSIONINFOEX));
                if (RtlGetVersion(ref v) == 0 && v.dwBuildNumber > 0) return v.dwBuildNumber;
            }
            catch { }
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        object o = k.GetValue("CurrentBuildNumber");
                        int b;
                        if (o != null && int.TryParse(o.ToString(), out b)) return b;
                    }
                }
            }
            catch { }
            return Environment.OSVersion.Version.Build;
        }

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWA_MICA_EFFECT = 1029;
        private const int DWMSBT_MAINWINDOW = 2;        // Mica
        private const int DWMSBT_TRANSIENTWINDOW = 3;   // Acrylic（更高通透度）
        private const int DWMWCP_ROUND = 2;
        private const int SM_REMOTESESSION = 0x1000;
        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        // ------------------------------------------------------------ 能力检测 ---
        public static void Detect()
        {
            GlassCaps.Build = RealBuild();

            try
            {
                bool enabled;
                GlassCaps.Composition = DwmIsCompositionEnabled(out enabled) == 0 && enabled;
            }
            catch { GlassCaps.Composition = false; }

            try { GlassCaps.HighContrast = SystemInformation.HighContrast; }
            catch { GlassCaps.HighContrast = false; }

            try { GlassCaps.RemoteSession = GetSystemMetrics(SM_REMOTESESSION) != 0; }
            catch { GlassCaps.RemoteSession = false; }

            // 以下情况一律降级为纯色：无合成 / 高对比度 / 远程桌面
            Tok.GlassOk = GlassCaps.Composition && !GlassCaps.HighContrast && !GlassCaps.RemoteSession;
            if (!Tok.GlassOk) GlassCaps.Material = "solid";
        }

        // 是否启用系统材质（供关于页/诊断显示）
        public static string Describe()
        {
            if (!Tok.GlassOk)
            {
                if (GlassCaps.HighContrast) return "纯色（高对比度模式）";
                if (GlassCaps.RemoteSession) return "纯色（远程桌面）";
                if (!GlassCaps.Composition) return "纯色（DWM 合成不可用）";
                return "纯色";
            }
            return GlassCaps.Material == "mica" ? "系统 Mica 材质"
                : (GlassCaps.Material == "acrylic" ? "系统 Acrylic 材质" : "纯色");
        }

        // ------------------------------------------------------------ 应用材质 ---
        public static bool Apply(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return false;

            // 标题栏深浅 + 圆角（失败无妨）
            try
            {
                int darkFlag = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));
                int corner = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            }
            catch { }

            if (!Tok.GlassOk) { GlassCaps.Material = "solid"; GlassCaps.MaterialOk = false; return false; }

            // Win11 22H2+：优先系统 Acrylic 材质（更通透），失败回退 Mica
            if (GlassCaps.Build >= 22621)
            {
                try
                {
                    int bt = DWMSBT_TRANSIENTWINDOW;
                    if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref bt, sizeof(int)) == 0)
                    {
                        GlassCaps.Material = "acrylic";
                        GlassCaps.MaterialOk = true;
                        return true;
                    }
                    bt = DWMSBT_MAINWINDOW;
                    if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref bt, sizeof(int)) == 0)
                    {
                        GlassCaps.Material = "mica";
                        GlassCaps.MaterialOk = true;
                        return true;
                    }
                }
                catch { }
            }

            // Win11 21H2：旧开关
            if (GlassCaps.Build >= 22000)
            {
                try
                {
                    int on = 1;
                    if (DwmSetWindowAttribute(hwnd, DWMWA_MICA_EFFECT, ref on, sizeof(int)) == 0)
                    {
                        GlassCaps.Material = "mica";
                        GlassCaps.MaterialOk = true;
                        return true;
                    }
                }
                catch { }
            }

            // Win10 1809+：Acrylic
            if (GlassCaps.Build >= 17763 && TryAcrylic(hwnd, dark))
            {
                GlassCaps.Material = "acrylic";
                GlassCaps.MaterialOk = true;
                return true;
            }

            GlassCaps.Material = "solid";
            GlassCaps.MaterialOk = false;
            return false;
        }

        private static bool TryAcrylic(IntPtr hwnd, bool dark)
        {
            IntPtr mem = IntPtr.Zero;
            try
            {
                AccentPolicy policy = new AccentPolicy();
                policy.AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND;
                policy.AccentFlags = 2;
                // AABBGGRR
                policy.GradientColor = dark ? unchecked((int)0x99000000) : unchecked((int)0x99F4F5F7);
                policy.AnimationId = 0;

                int size = Marshal.SizeOf(typeof(AccentPolicy));
                mem = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(policy, mem, false);

                WindowCompositionAttributeData data = new WindowCompositionAttributeData();
                data.Attribute = WCA_ACCENT_POLICY;
                data.Data = mem;
                data.SizeOfData = size;
                return SetWindowCompositionAttribute(hwnd, ref data);
            }
            catch { return false; }
            finally
            {
                if (mem != IntPtr.Zero) { try { Marshal.FreeHGlobal(mem); } catch { } }
            }
        }

        // 能力摘要（--glassinfo 自检用）
        public static string Report()
        {
            string capability = GlassCaps.Build >= 22000 ? "mica"
                : (GlassCaps.Build >= 17763 ? "acrylic" : "solid");
            return "build=" + GlassCaps.Build
                + "\ncomposition=" + (GlassCaps.Composition ? 1 : 0)
                + "\nhighContrast=" + (GlassCaps.HighContrast ? 1 : 0)
                + "\nremote=" + (GlassCaps.RemoteSession ? 1 : 0)
                + "\nglassOk=" + (Tok.GlassOk ? 1 : 0)
                + "\ncapability=" + (Tok.GlassOk ? capability : "solid")
                + "\nmaterial=" + GlassCaps.Material
                + "\nmaterialOk=" + (GlassCaps.MaterialOk ? 1 : 0)
                + "\nreducedMotion=" + (Fx.ReducedMotion ? 1 : 0)
                + "\nvisualStyle=" + Describe();
        }
    }

    // ========================================================================
    //  LiquidLens —— 原生 C# SDF 光学折射透镜引擎（零外部依赖）
    //
    //  移植自 bilalgursen/liquid-glass 与 Apple Liquid Glass 的核心光学模型：
    //  * 圆角矩形 / 胶囊 SDF 距离场 + 连续曲率凸透镜倒角法线（无中轴接缝）
    //  * 斯涅耳边缘折射位移 + 中心微凸放大（双线性亚像素采样）
    //  * R / G / B 三通道边缘色散（棱镜微虹彩）
    //  * 磨砂 ↔ 晶透液态动态平滑过渡（按压/滑动时融化为晶莹折射水滴）
    //  * 双菲涅耳高光边（左上主光弧 + 右下内反射焦散弧 + 顶部曲面柔光）
    //  * 复用托管缓冲区，60fps 拖拽零 GC 分配
    // ========================================================================
    internal struct LensParams
    {
        public float Refraction;      // 倒角边缘最大折射位移（px）
        public float Dispersion;      // RGB 色散分离比例（0..0.35）
        public float Magnification;   // 中心凸透镜放大倍率（1.0..1.25）
        public float BevelWidth;      // 折射倒角宽度（px，<=0 时自动按短边计算）
        public float Frost;           // 磨砂程度（0 = 全透明晶液，1 = 珠光磨砂玻璃）
        public float RimIntensity;    // 边缘高光与菲涅耳焦散强度
        public float Saturation;      // 透镜内部色彩饱和度增强（如 1.22）
        public float Opacity;         // 整体不透明度（0..1）
        public bool IsDark;           // 深/浅色模式自适应
        public bool WhiteFrost;       // true = Apple 珠光白旋钮（开关/滑块）；false = 主题通透玻璃
        public bool HasSourceAlpha;   // true = 底图含透明通道（如悬浮窗 Dock / 悬浮游走光垫）
        public Color AmbientTone;     // 可选透明玻璃内微光主色（用于游走光垫）
        public float LightX;          // 可选光标高光点 X（透镜所在底图坐标系，NaN 表示关闭）
        public float LightY;          // 可选光标高光点 Y

        public static LensParams Default(bool isDark)
        {
            LensParams p = new LensParams();
            p.Refraction = 6.5f * Tok.Dpi;
            p.Dispersion = 0.20f;
            p.Magnification = 1.12f;
            p.BevelWidth = 0f;
            p.Frost = 0.12f;
            p.RimIntensity = 1.0f;
            p.Saturation = 1.22f;
            p.Opacity = 1.0f;
            p.IsDark = isDark;
            p.WhiteFrost = false;
            p.HasSourceAlpha = false;
            p.AmbientTone = Color.Empty;
            p.LightX = float.NaN;
            p.LightY = float.NaN;
            return p;
        }
    }

    internal static class LiquidLens
    {
        private static byte[] _srcBuf = new byte[0];
        private static byte[] _dstBuf = new byte[0];
        private static Bitmap _outBmp;
        private static int _outW, _outH;

        // 零变形原色液态玻璃图标与柔光阴影缓存（预缓存零 CPU 逐像素开销，满帧 60fps+）
        private struct IconMeta
        {
            public bool TransparentBg;
            public float AvgLuma;
        }
        private static readonly Dictionary<Bitmap, IconMeta> _iconMetaCache = new Dictionary<Bitmap, IconMeta>();
        private static readonly Dictionary<string, Bitmap> _iconTileCache = new Dictionary<string, Bitmap>();
        private static readonly Dictionary<string, Bitmap> _iconTileByBase = new Dictionary<string, Bitmap>();
        private static readonly Dictionary<string, Bitmap> _squircleShadowCache = new Dictionary<string, Bitmap>();
        private const int MaxIconTileCache = 200;
        private const int MaxSquircleShadowCache = 32;
        public static bool FastResizeMode = false;

        public static void ClearIconCache()
        {
            _iconTileByBase.Clear();
            foreach (Bitmap b in _iconTileCache.Values) { try { b.Dispose(); } catch { } }
            _iconTileCache.Clear();
            foreach (Bitmap b in _squircleShadowCache.Values) { try { b.Dispose(); } catch { } }
            _squircleShadowCache.Clear();
        }

        public static void Shutdown()
        {
            ClearIconCache();
            _iconMetaCache.Clear();
            if (_outBmp != null)
            {
                try { _outBmp.Dispose(); } catch { }
                _outBmp = null;
                _outW = _outH = 0;
            }
        }

        public static void Draw(Graphics g, Bitmap backdrop, RectangleF lensRect, float radius, LensParams p)
        {
            Draw(g, backdrop, lensRect, radius, p, 0f, 0f);
        }

        public static void Draw(Graphics g, Bitmap backdrop, RectangleF lensRect, float radius, LensParams p, float dstOffsetX, float dstOffsetY)
        {
            if (g == null || backdrop == null) return;
            if (p.Opacity <= 0.01f || lensRect.Width < 4f || lensRect.Height < 4f) return;

            int bwMax = backdrop.Width;
            int bhMax = backdrop.Height;
            if (bwMax < 2 || bhMax < 2) return;

            int pad = 2;
            int bx0 = (int)Math.Floor(lensRect.X) - pad;
            int by0 = (int)Math.Floor(lensRect.Y) - pad;
            int bx1 = (int)Math.Ceiling(lensRect.Right) + pad;
            int by1 = (int)Math.Ceiling(lensRect.Bottom) + pad;

            int outW = bx1 - bx0;
            int outH = by1 - by0;
            if (outW <= 2 || outH <= 2) return;
            // 安全上限，防止异常尺寸占满内存
            if (outW > 1024 || outH > 1024) return;

            float refraction = Math.Max(0f, p.Refraction);
            float disp = Math.Max(0f, Math.Min(0.40f, p.Dispersion));
            int margin = (int)Math.Ceiling(refraction * (1f + disp)) + 4;

            int sx0 = Math.Max(0, bx0 - margin);
            int sy0 = Math.Max(0, by0 - margin);
            int sx1 = Math.Min(bwMax, bx1 + margin);
            int sy1 = Math.Min(bhMax, by1 + margin);
            int sw = sx1 - sx0;
            int sh = sy1 - sy0;
            if (sw < 2 || sh < 2) return;

            EnsureOutBitmap(outW, outH);

            int srcStride = sw * 4;
            int srcNeed = srcStride * sh;
            if (_srcBuf.Length < srcNeed) _srcBuf = new byte[srcNeed];

            int dstStride = outW * 4;
            int dstNeed = dstStride * outH;
            if (_dstBuf.Length < dstNeed) _dstBuf = new byte[dstNeed];

            // 锁底图裁剪区域到托管缓冲区
            BitmapData sbd = backdrop.LockBits(new Rectangle(sx0, sy0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (sbd.Stride == srcStride)
                {
                    Marshal.Copy(sbd.Scan0, _srcBuf, 0, srcNeed);
                }
                else
                {
                    long basePtr = sbd.Scan0.ToInt64();
                    for (int row = 0; row < sh; row++)
                        Marshal.Copy(new IntPtr(basePtr + (long)row * sbd.Stride), _srcBuf, row * srcStride, srcStride);
                }
            }
            finally
            {
                backdrop.UnlockBits(sbd);
            }

            // 清零输出区域
            Array.Clear(_dstBuf, 0, dstNeed);

            float cx = lensRect.X + lensRect.Width * 0.5f;
            float cy = lensRect.Y + lensRect.Height * 0.5f;
            float hx = lensRect.Width * 0.5f;
            float hy = lensRect.Height * 0.5f;
            float minHalf = hx < hy ? hx : hy;
            float r = radius;
            if (r > minHalf) r = minHalf;
            if (r < 1f) r = 1f;
            float ix = hx - r;
            float iy = hy - r;
            if (ix < 0f) ix = 0f;
            if (iy < 0f) iy = 0f;

            float bevelW = p.BevelWidth > 0f ? p.BevelWidth : Math.Max(4f, Math.Min(minHalf * 0.86f, 13f * Tok.Dpi));
            if (bevelW > minHalf * 0.92f) bevelW = Math.Max(3f, minHalf * 0.92f);
            float invBevel = 1f / Math.Max(1f, bevelW);

            float invMag = 1f / Math.Max(1f, p.Magnification);
            float frost = Math.Max(0f, Math.Min(1f, p.Frost));
            float clearness = 1f - frost;
            float sat = 1f + (Math.Max(1f, p.Saturation) - 1f) * (0.25f + 0.75f * clearness);
            float rimInt = Math.Max(0f, p.RimIntensity);
            float opMul = Math.Max(0f, Math.Min(1f, p.Opacity));
            bool isDark = p.IsDark;
            bool whiteFrost = p.WhiteFrost;
            bool hasSrcAlpha = p.HasSourceAlpha;
            bool hasAmb = !p.AmbientTone.IsEmpty;
            float ambR = hasAmb ? p.AmbientTone.R : (isDark ? 160f : 220f);
            float ambG = hasAmb ? p.AmbientTone.G : (isDark ? 185f : 235f);
            float ambB = hasAmb ? p.AmbientTone.B : (isDark ? 220f : 252f);

            bool hasLight = !float.IsNaN(p.LightX) && !float.IsNaN(p.LightY);
            float lightX = p.LightX;
            float lightY = p.LightY;
            float lightRad = Math.Max(hx, hy) * 1.15f;
            float invLightRadSq = 1f / Math.Max(16f, lightRad * lightRad);

            float rimW = Math.Max(2.2f, 2.8f * Tok.Dpi);
            float invRimW = 1f / rimW;
            float edgeOutlineW = Math.Max(1.1f, 1.35f * Tok.Dpi);

            // 左上主光源单位方向（Apple 顶部工作室光）
            const float lxDir = -0.48f;
            const float lyDir = -0.877f;

            float maxSX = sw - 1.001f;
            float maxSY = sh - 1.001f;

            for (int y = 0; y < outH; y++)
            {
                float py = by0 + y + 0.5f;
                float dy = py - cy;
                float ady = dy >= 0f ? dy : -dy;
                float qy = ady - iy;
                float oy = qy > 0f ? qy : 0f;
                float oy2 = oy * oy;
                float nyNorm = dy / Math.Max(1f, hy);
                float vy01 = (nyNorm + 1f) * 0.5f;
                if (vy01 < 0f) vy01 = 0f;
                else if (vy01 > 1f) vy01 = 1f;

                float topGlowT = (-nyNorm - 0.12f) * 1.18f;
                if (topGlowT < 0f) topGlowT = 0f;
                else if (topGlowT > 1f) topGlowT = 1f;
                float topDome = topGlowT * topGlowT;

                // 预先计算当前行的磨砂与透明底玻璃体色，移出内层 X 循环提速
                float fr, fg, fb;
                if (whiteFrost)
                {
                    fr = 255f - 14f * vy01;
                    fg = 255f - 10f * vy01;
                    fb = 255f - 4f * vy01;
                }
                else if (isDark)
                {
                    fr = 212f - 28f * vy01;
                    fg = 224f - 24f * vy01;
                    fb = 244f - 18f * vy01;
                }
                else
                {
                    fr = 255f - 10f * vy01;
                    fg = 255f - 7f * vy01;
                    fb = 255f - 2f * vy01;
                }
                float fBlend = frost > 0.005f ? (whiteFrost ? frost : (isDark ? frost * 0.42f : frost * 0.68f)) : 0f;
                float domeBoost = topDome * (isDark ? (20f + 16f * clearness) : (12f + 10f * clearness)) * (0.45f + 0.55f * rimInt);
                float baseEmptyR = isDark ? (28f + ambR * 0.14f) : (246f + (ambR - 246f) * 0.10f);
                float baseEmptyG = isDark ? (36f + ambG * 0.14f) : (250f + (ambG - 250f) * 0.10f);
                float baseEmptyB = isDark ? (54f + ambB * 0.14f) : (255f + (ambB - 255f) * 0.10f);

                float baseYCenter = cy + dy * invMag - sy0 - 0.5f;
                int rowOff = y * dstStride;

                for (int x = 0; x < outW; x++)
                {
                    float px = bx0 + x + 0.5f;
                    float dx = px - cx;
                    float adx = dx >= 0f ? dx : -dx;
                    float qx = adx - ix;
                    float ox = qx > 0f ? qx : 0f;

                    float outLen = (ox > 0f || oy > 0f) ? (float)Math.Sqrt(ox * ox + oy2) : 0f;
                    float inMax = qx > qy ? qx : qy;
                    float sdf = outLen + (inMax < 0f ? inMax : 0f) - r;

                    if (sdf >= 0.85f) continue;

                    float cov = 0.5f - sdf;
                    if (cov <= 0f) continue;
                    if (cov > 1f) cov = 1f;
                    else cov = cov * cov * (3f - 2f * cov);

                    float depth = sdf < 0f ? -sdf : 0f;
                    float baseX = cx + dx * invMag;
                    float baseY = cy + dy * invMag;

                    float sr, sg, sb, sa;
                    float t = 0f;
                    float rd = 2f;

                    if (depth >= bevelW)
                    {
                        // 快速中心路径（跳过 65% 面积的法线/色散/倒角高光计算，帧率提升 2.5 倍）
                        SampleBGRA(_srcBuf, sw, srcStride, maxSX, maxSY, baseX - sx0 - 0.5f, baseYCenter, out sb, out sg, out sr, out sa);
                        if (hasSrcAlpha && sa < 254f)
                        {
                            float srcA = sa * (1f / 255f);
                            float invA = 1f - srcA;
                            sr = sr * srcA + baseEmptyR * invA;
                            sg = sg * srcA + baseEmptyG * invA;
                            sb = sb * srcA + baseEmptyB * invA;
                        }
                        if (sat > 1.005f)
                        {
                            float luma = 0.299f * sr + 0.587f * sg + 0.114f * sb;
                            sr = luma + (sr - luma) * sat;
                            sg = luma + (sg - luma) * sat;
                            sb = luma + (sb - luma) * sat;
                        }
                        if (fBlend > 0.001f)
                        {
                            sr += (fr - sr) * fBlend;
                            sg += (fg - sg) * fBlend;
                            sb += (fb - sb) * fBlend;
                        }
                        sr += domeBoost;
                        sg += domeBoost;
                        sb += domeBoost;
                    }
                    else
                    {
                        // 精确倒角折射路径（斯涅耳弯曲 + 强烈棱镜 RGB 色散 + 双菲涅耳高光边）
                        float nx, ny;
                        if (outLen > 0.0001f)
                        {
                            float invL = 1f / outLen;
                            nx = (dx >= 0f ? ox : -ox) * invL;
                            ny = (dy >= 0f ? oy : -oy) * invL;
                        }
                        else if (qx > qy)
                        {
                            nx = dx >= 0f ? 1f : -1f;
                            ny = 0f;
                        }
                        else
                        {
                            nx = 0f;
                            ny = dy >= 0f ? 1f : -1f;
                        }

                        t = 1f - depth * invBevel;
                        float t2 = t * t;
                        float slope = t2 * (0.44f + 0.56f * t);
                        float bend = slope * refraction;

                        if (disp > 0.005f && bend > 0.25f)
                        {
                            float bendR = bend * (1f - disp);
                            float bendB = bend * (1f + disp);
                            sr = SampleChannel(_srcBuf, sw, srcStride, maxSX, maxSY, baseX - nx * bendR - sx0 - 0.5f, baseY - ny * bendR - sy0 - 0.5f, 2);
                            SampleGA(_srcBuf, sw, srcStride, maxSX, maxSY, baseX - nx * bend - sx0 - 0.5f, baseY - ny * bend - sy0 - 0.5f, out sg, out sa);
                            sb = SampleChannel(_srcBuf, sw, srcStride, maxSX, maxSY, baseX - nx * bendB - sx0 - 0.5f, baseY - ny * bendB - sy0 - 0.5f, 0);
                        }
                        else
                        {
                            SampleBGRA(_srcBuf, sw, srcStride, maxSX, maxSY, baseX - nx * bend - sx0 - 0.5f, baseY - ny * bend - sy0 - 0.5f, out sb, out sg, out sr, out sa);
                        }

                        if (hasSrcAlpha && sa < 254f)
                        {
                            float srcA = sa * (1f / 255f);
                            float invA = 1f - srcA;
                            sr = sr * srcA + baseEmptyR * invA;
                            sg = sg * srcA + baseEmptyG * invA;
                            sb = sb * srcA + baseEmptyB * invA;
                        }

                        if (sat > 1.005f)
                        {
                            float luma = 0.299f * sr + 0.587f * sg + 0.114f * sb;
                            sr = luma + (sr - luma) * sat;
                            sg = luma + (sg - luma) * sat;
                            sb = luma + (sb - luma) * sat;
                        }

                        if (fBlend > 0.001f)
                        {
                            sr += (fr - sr) * fBlend;
                            sg += (fg - sg) * fBlend;
                            sb += (fb - sb) * fBlend;
                        }

                        // 倒角厚玻璃肩部明暗层次（复刻参考图晶莹立体水滴厚壁感）
                        float midBevel = t * (1f - t) * 4f;
                        if (!isDark)
                        {
                            float shade = 1f - 0.11f * midBevel * (0.35f + 0.65f * clearness);
                            sr *= shade;
                            sg *= shade;
                            sb *= (shade + 0.018f * midBevel);
                        }
                        else
                        {
                            float lift = 18f * midBevel * (0.4f + 0.6f * clearness);
                            sr += lift * 0.88f;
                            sg += lift * 0.95f;
                            sb += lift * 1.10f;
                        }

                        sr += domeBoost;
                        sg += domeBoost;
                        sb += domeBoost;

                        rd = depth * invRimW;
                        if (rd < 1f)
                        {
                            float rimSharp = (1f - rd) * (1f - rd);
                            float ndl = -(nx * lxDir + ny * lyDir);
                            float keySpec = ndl > 0f ? ndl * ndl : 0f;
                            float bounceSpec = ndl < 0f ? (-ndl) * (-ndl) * 0.68f : 0f;

                            if (!isDark && depth < edgeOutlineW * 1.35f)
                            {
                                float edgeT = 1f - depth / (edgeOutlineW * 1.35f);
                                float neutralMask = 1f - Math.Min(0.85f, keySpec * 0.95f + bounceSpec * 0.85f);
                                float darkEdge = 42f * edgeT * neutralMask * (0.35f + 0.65f * clearness);
                                sr -= darkEdge;
                                sg -= darkEdge * 0.92f;
                                sb -= darkEdge * 0.72f;
                            }

                            float specBase = (0.24f + 0.98f * keySpec + bounceSpec) * rimSharp * rimInt;
                            float specGain = isDark ? 205f : 185f;
                            float add = specBase * specGain;
                            float prism = disp * 42f * rimSharp * clearness;
                            sr += add + prism * (nx * 0.5f + 0.5f);
                            sg += add;
                            sb += add + prism * (-nx * 0.5f + 0.5f);
                        }
                    }

                    if (hasLight)
                    {
                        float ldx = px - lightX;
                        float ldy = py - lightY;
                        float d2 = (ldx * ldx + ldy * ldy) * invLightRadSq;
                        if (d2 < 1f)
                        {
                            float gSpot = (1f - d2) * (1f - d2) * (isDark ? 28f : 16f) * (0.4f + 0.6f * clearness);
                            sr += gSpot;
                            sg += gSpot;
                            sb += gSpot;
                        }
                    }

                    int ir = sr <= 0f ? 0 : (sr >= 255f ? 255 : (int)(sr + 0.5f));
                    int ig = sg <= 0f ? 0 : (sg >= 255f ? 255 : (int)(sg + 0.5f));
                    int ib = sb <= 0f ? 0 : (sb >= 255f ? 255 : (int)(sb + 0.5f));

                    float alphaF = cov * opMul;
                    if (hasSrcAlpha)
                    {
                        float srcA = sa * (1f / 255f);
                        // 透明桌面空白区保留晶莹水滴厚度与明亮菲涅耳高光边，图标经过处平滑叠加 100% 折射实体
                        float rimAlpha = rd < 1f ? (1f - rd) * 0.56f : 0f;
                        float bevelAlpha = t * t * 0.34f;
                        float glassEmpty = Math.Min(0.92f, (isDark ? 0.30f : 0.36f) + frost * 0.45f + bevelAlpha + rimAlpha);
                        float effA = srcA + (1f - srcA) * glassEmpty;
                        alphaF *= effA;
                    }
                    int ia = alphaF <= 0f ? 0 : (alphaF >= 1f ? 255 : (int)(alphaF * 255f + 0.5f));

                    int di = rowOff + x * 4;
                    _dstBuf[di] = (byte)ib;
                    _dstBuf[di + 1] = (byte)ig;
                    _dstBuf[di + 2] = (byte)ir;
                    _dstBuf[di + 3] = (byte)ia;
                }
            }

            BitmapData dbd = _outBmp.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (dbd.Stride == dstStride)
                {
                    Marshal.Copy(_dstBuf, 0, dbd.Scan0, dstNeed);
                }
                else
                {
                    long basePtr = dbd.Scan0.ToInt64();
                    for (int row = 0; row < outH; row++)
                        Marshal.Copy(_dstBuf, row * dstStride, new IntPtr(basePtr + (long)row * dbd.Stride), dstStride);
                }
            }
            finally
            {
                _outBmp.UnlockBits(dbd);
            }

            g.DrawImage(_outBmp,
                new Rectangle((int)Math.Round(bx0 + dstOffsetX), (int)Math.Round(by0 + dstOffsetY), outW, outH),
                0, 0, outW, outH, GraphicsUnit.Pixel);
        }

        private static void EnsureOutBitmap(int w, int h)
        {
            if (_outBmp != null && _outW >= w && _outH >= h) return;
            int nw = Math.Max(w, _outW);
            int nh = Math.Max(h, _outH);
            if (_outBmp != null) { try { _outBmp.Dispose(); } catch { } }
            _outBmp = new Bitmap(nw, nh, PixelFormat.Format32bppArgb);
            _outW = nw;
            _outH = nh;
        }

        private static float SampleChannel(byte[] src, int sw, int stride, float maxX, float maxY, float x, float y, int ch)
        {
            if (x < 0f) x = 0f; else if (x > maxX) x = maxX;
            if (y < 0f) y = 0f; else if (y > maxY) y = maxY;
            int x0 = (int)x;
            int y0 = (int)y;
            float fx = x - x0;
            float fy = y - y0;
            int i00 = y0 * stride + x0 * 4 + ch;
            int i10 = i00 + 4;
            int i01 = i00 + stride;
            int i11 = i01 + 4;
            float top = src[i00] + (src[i10] - src[i00]) * fx;
            float bot = src[i01] + (src[i11] - src[i01]) * fx;
            return top + (bot - top) * fy;
        }

        private static void SampleGA(byte[] src, int sw, int stride, float maxX, float maxY, float x, float y, out float g, out float a)
        {
            if (x < 0f) x = 0f; else if (x > maxX) x = maxX;
            if (y < 0f) y = 0f; else if (y > maxY) y = maxY;
            int x0 = (int)x;
            int y0 = (int)y;
            float fx = x - x0;
            float fy = y - y0;
            int i00 = y0 * stride + x0 * 4;
            int i10 = i00 + 4;
            int i01 = i00 + stride;
            int i11 = i01 + 4;

            float gTop = src[i00 + 1] + (src[i10 + 1] - src[i00 + 1]) * fx;
            float gBot = src[i01 + 1] + (src[i11 + 1] - src[i01 + 1]) * fx;
            g = gTop + (gBot - gTop) * fy;

            float aTop = src[i00 + 3] + (src[i10 + 3] - src[i00 + 3]) * fx;
            float aBot = src[i01 + 3] + (src[i11 + 3] - src[i01 + 3]) * fx;
            a = aTop + (aBot - aTop) * fy;
        }

        private static void SampleBGRA(byte[] src, int sw, int stride, float maxX, float maxY, float x, float y, out float b, out float g, out float r, out float a)
        {
            if (x < 0f) x = 0f; else if (x > maxX) x = maxX;
            if (y < 0f) y = 0f; else if (y > maxY) y = maxY;
            int x0 = (int)x;
            int y0 = (int)y;
            float fx = x - x0;
            float fy = y - y0;
            int i00 = y0 * stride + x0 * 4;
            int i10 = i00 + 4;
            int i01 = i00 + stride;
            int i11 = i01 + 4;

            float bTop = src[i00] + (src[i10] - src[i00]) * fx;
            float bBot = src[i01] + (src[i11] - src[i01]) * fx;
            b = bTop + (bBot - bTop) * fy;

            float gTop = src[i00 + 1] + (src[i10 + 1] - src[i00 + 1]) * fx;
            float gBot = src[i01 + 1] + (src[i11 + 1] - src[i01 + 1]) * fx;
            g = gTop + (gBot - gTop) * fy;

            float rTop = src[i00 + 2] + (src[i10 + 2] - src[i00 + 2]) * fx;
            float rBot = src[i01 + 2] + (src[i11 + 2] - src[i01 + 2]) * fx;
            r = rTop + (rBot - rTop) * fy;

            float aTop = src[i00 + 3] + (src[i10 + 3] - src[i00 + 3]) * fx;
            float aBot = src[i01 + 3] + (src[i11 + 3] - src[i01 + 3]) * fx;
            a = aTop + (aBot - aTop) * fy;
        }

        // ------------------------------------------------ 方案 A+B：零变形原色图标 + 游走液态光垫 ---
        // * 软件图标 100% 保持原图锐度与原色（绝不扭曲变形、绝不色散偏色）
        // * 预缓存连续圆角图标与柔和阴影，悬停时纯 GDI+ 3D 视差微倾 + 分层斜向镜面扫光，轻松满帧 60fps+
        private static IconMeta AnalyzeIconMeta(Bitmap bmp)
        {
            if (bmp == null) return new IconMeta { TransparentBg = false, AvgLuma = 0.5f };
            IconMeta cached;
            if (_iconMetaCache.TryGetValue(bmp, out cached)) return cached;

            IconMeta info = new IconMeta { TransparentBg = false, AvgLuma = 0.5f };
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

            if (_iconMetaCache.Count >= 512) _iconMetaCache.Clear();
            _iconMetaCache[bmp] = info;
            return info;
        }

        // 预缓存的连续圆角柔和悬浮投影（40 个图标共享 1 张位图，彻底消除每帧 240 次 FillPath 卡顿）
        public static void DrawCachedSquircleShadow(Graphics g, RectangleF iconRect, float radius, float alpha, float offsetX, float offsetY)
        {
            if (g == null || alpha <= 0.01f || iconRect.Width < 8f || iconRect.Height < 8f) return;
            int w = Math.Max(8, (int)Math.Round(iconRect.Width));
            int h = Math.Max(8, (int)Math.Round(iconRect.Height));
            int rad = Math.Max(2, (int)Math.Round(radius));
            // 量化尺寸（实时拖拽图标大小时放宽到 16px 粒度，避免每滑动 1px 就重建投影位图）
            int step = FastResizeMode ? 16 : 2;
            int qw = Math.Max(8, ((w + step - 1) / step) * step);
            int qh = Math.Max(8, ((h + step - 1) / step) * step);
            int qrad = Math.Max(2, ((rad + step - 1) / step) * step);
            int pad = Tok.Px(14);
            string key = qw + "|" + qh + "|" + qrad;

            Bitmap sbmp;
            if (!_squircleShadowCache.TryGetValue(key, out sbmp))
            {
                if (_squircleShadowCache.Count >= MaxSquircleShadowCache)
                {
                    foreach (Bitmap b in _squircleShadowCache.Values) { try { b.Dispose(); } catch { } }
                    _squircleShadowCache.Clear();
                }
                sbmp = new Bitmap(qw + pad * 2, qh + pad * 2, PixelFormat.Format32bppPArgb);
                using (Graphics sg = Graphics.FromImage(sbmp))
                {
                    sg.SmoothingMode = SmoothingMode.AntiAlias;
                    sg.Clear(Color.Transparent);
                    int layers = 6;
                    for (int k = layers; k >= 1; k--)
                    {
                        int sp = (int)Math.Round(pad * 1.45f * (k / (float)layers));
                        int a = (int)Math.Round((28f / layers) * ((layers - k + 1.55f) / layers));
                        if (a < 1) a = 1;
                        Rectangle sr = new Rectangle(pad - sp / 2, pad - sp / 3, qw + sp, qh + sp);
                        using (GraphicsPath gp = Tok.Squircle(sr, qrad + sp / 2))
                        using (SolidBrush br = new SolidBrush(Color.FromArgb(a, 0, 4, 14)))
                            sg.FillPath(br, gp);
                    }
                }
                _squircleShadowCache[key] = sbmp;
            }

            float op = Math.Max(0f, Math.Min(1f, alpha));
            RectangleF dest = new RectangleF(iconRect.X - pad + offsetX, iconRect.Y - pad + offsetY, iconRect.Width + pad * 2, iconRect.Height + pad * 2);
            if (op >= 0.98f)
            {
                g.DrawImage(sbmp, dest);
            }
            else
            {
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix33 = op;
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    Rectangle idest = Rectangle.Round(dest);
                    g.DrawImage(sbmp, idest, 0, 0, sbmp.Width, sbmp.Height, GraphicsUnit.Pixel, ia);
                }
            }
        }

        private static Bitmap GetCrispIconTile(Bitmap iconBmp, string kind, int sz, Color tone, bool isDark, bool floatingMode)
        {
            int idHash = iconBmp != null ? RuntimeHelpers.GetHashCode(iconBmp) : 0;
            string baseKey = idHash + "|" + (kind ?? "") + "|" + (isDark ? 1 : 0) + "|" + (floatingMode ? 1 : 0) + "|" + tone.ToArgb();
            string key = baseKey + "|" + sz;
            Bitmap cached;
            if (_iconTileCache.TryGetValue(key, out cached)) return cached;
            // 实时拖动「图标大小」滑块时直接复用已有超采样缓存缩放（0 分配、60fps+ 丝滑）
            if (FastResizeMode && _iconTileByBase.TryGetValue(baseKey, out cached)) return cached;

            Bitmap bmp = new Bitmap(sz, sz, PixelFormat.Format32bppPArgb);
            int rad = Math.Max(Tok.Px(6), (int)Math.Round(sz * 0.235f));
            Rectangle box = new Rectangle(0, 0, sz, sz);

            using (Graphics pg = Graphics.FromImage(bmp))
            {
                pg.SmoothingMode = SmoothingMode.AntiAlias;
                pg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                pg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                pg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                pg.Clear(Color.Transparent);

                using (GraphicsPath sq = Tok.Squircle(box, rad))
                {
                    bool drew = false;
                    if (iconBmp != null)
                    {
                        try
                        {
                            if (iconBmp.Width > 0 && iconBmp.Height > 0)
                            {
                                IconMeta meta = AnalyzeIconMeta(iconBmp);
                                GraphicsState cs = pg.Save();
                                try
                                {
                                    pg.SetClip(sq, CombineMode.Intersect);
                                    if (meta.TransparentBg)
                                    {
                                        PaintCleanGlassTileBase(pg, sz, meta.AvgLuma, tone, isDark, floatingMode);
                                        int inset = Math.Max(3, (int)Math.Round(sz * 0.135f));
                                        Rectangle innerR = new Rectangle(inset, inset, Math.Max(4, sz - inset * 2), Math.Max(4, sz - inset * 2));
                                        // 精致镂空图标微浮雕投影（像真正悬浮在水晶玻璃块内部）
                                        DrawIconLogoShadow(pg, iconBmp, innerR, isDark || floatingMode ? 0.34f : 0.18f);
                                        pg.DrawImage(iconBmp, innerR);
                                    }
                                    else
                                    {
                                        // 100% 原色锐利绘制（零变形、零偏色）
                                        pg.DrawImage(iconBmp, box);
                                    }
                                    // 极克制的上沿弧面抛光微光泽（提升精致珠宝感，绝不发灰偏色）
                                    using (GraphicsPath dome = new GraphicsPath())
                                    {
                                        dome.AddEllipse(-sz * 0.25f, -sz * 0.62f, sz * 1.5f, sz * 1.02f);
                                        using (LinearGradientBrush sheen = new LinearGradientBrush(
                                            new Point(0, 0), new Point(0, Math.Max(4, (int)(sz * 0.44f))),
                                            Tok.Alpha(Color.White, isDark || floatingMode ? 0.18f : 0.22f),
                                            Tok.Alpha(Color.White, 0f)))
                                            pg.FillPath(sheen, dome);
                                    }
                                }
                                finally { pg.Restore(cs); }
                                drew = true;
                            }
                        }
                        catch { drew = false; }
                    }

                    if (!drew)
                    {
                        Color c1 = kind == "url" ? Tok.H("#38B4FF") : (kind == "folder" ? Tok.H("#FFB74D") : Tok.H("#7A8FA6"));
                        Color c2 = kind == "url" ? Tok.H("#006CEE") : (kind == "folder" ? Tok.H("#E68A00") : Tok.H("#4F647B"));
                        using (LinearGradientBrush br = new LinearGradientBrush(new Point(0, 0), new Point(sz, sz), c1, c2))
                            pg.FillPath(br, sq);

                        string glyph = kind == "url" ? "\uE774" : (kind == "folder" ? "\uE838" : "\uE7C3");
                        using (Font f = new Font(Tok.IconFamilyName, Math.Max(10f, sz * 0.44f), FontStyle.Regular, GraphicsUnit.Pixel))
                        using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                        {
                            sf.Alignment = StringAlignment.Center;
                            sf.LineAlignment = StringAlignment.Center;
                            using (SolidBrush sb = new SolidBrush(Tok.Alpha(Color.Black, 0.22f)))
                                pg.DrawString(glyph, f, sb, new RectangleF(0, Math.Max(1f, sz * 0.02f), sz, sz), sf);
                            using (SolidBrush wb = new SolidBrush(Color.White))
                                pg.DrawString(glyph, f, wb, new RectangleF(0, 0, sz, sz), sf);
                        }
                    }

                    // 精致蓝宝石双倒角微边：外层极轻防融边 + 内层上亮下反光晶丝
                    using (Pen outPen = new Pen(Tok.Alpha(Color.Black, floatingMode ? 0.24f : (isDark ? 0.20f : 0.12f)), 1f))
                        pg.DrawPath(outPen, sq);

                    Rectangle inner = Rectangle.Inflate(box, -1, -1);
                    if (inner.Width > 6 && inner.Height > 6)
                    {
                        using (GraphicsPath inSq = Tok.Squircle(inner, Math.Max(2, rad - 1)))
                        using (LinearGradientBrush rim = new LinearGradientBrush(
                            new Point(0, inner.Y), new Point(0, inner.Bottom),
                            Tok.Alpha(Color.White, isDark || floatingMode ? 0.46f : 0.82f),
                            Tok.Alpha(Color.White, isDark || floatingMode ? 0.14f : 0.26f)))
                        {
                            ColorBlend cb = new ColorBlend(4);
                            cb.Colors = new Color[]
                            {
                                Tok.Alpha(Color.White, isDark || floatingMode ? 0.48f : 0.84f),
                                Tok.Alpha(Color.White, 0.08f),
                                Tok.Alpha(Color.White, 0.02f),
                                Tok.Alpha(Color.White, isDark || floatingMode ? 0.18f : 0.30f)
                            };
                            cb.Positions = new float[] { 0f, 0.34f, 0.72f, 1f };
                            rim.InterpolationColors = cb;
                            using (Pen rp = new Pen(rim, 1.1f))
                                pg.DrawPath(rp, inSq);
                        }
                    }
                }
            }

            if (_iconTileCache.Count >= MaxIconTileCache) ClearIconCache();
            _iconTileCache[key] = bmp;
            _iconTileByBase[baseKey] = bmp;
            return bmp;
        }

        private static void DrawIconLogoShadow(Graphics g, Bitmap iconBmp, Rectangle dest, float alpha)
        {
            if (iconBmp == null || alpha <= 0.01f) return;
            try
            {
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix(new float[][]
                    {
                        new float[] { 0, 0, 0, 0, 0 },
                        new float[] { 0, 0, 0, 0, 0 },
                        new float[] { 0, 0, 0, 0, 0 },
                        new float[] { 0, 0, 0, alpha, 0 },
                        new float[] { 0, 0, 0, 0, 1 }
                    });
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    int dy = Math.Max(1, (int)Math.Round(dest.Height * 0.03f));
                    Rectangle shR = new Rectangle(dest.X, dest.Y + dy, dest.Width, dest.Height);
                    g.DrawImage(iconBmp, shR, 0, 0, iconBmp.Width, iconBmp.Height, GraphicsUnit.Pixel, ia);
                }
            }
            catch { }
        }

        private static void PaintCleanGlassTileBase(Graphics g, int sz, float avgLuma, Color glowTone, bool isDark, bool floatingMode)
        {
            Color cTop, cBot;
            if (avgLuma < 0.34f)
            {
                // 深色镂空图标（如 ChatGPT）：精致珍珠白水晶底座
                cTop = Tok.Alpha(Tok.H("#FFFFFF"), 0.94f);
                cBot = Tok.Alpha(Tok.H("#DFE8F5"), 0.86f);
            }
            else if (avgLuma > 0.74f)
            {
                // 纯白镂空图标：精致烟熏黑曜石水晶底座
                cTop = Tok.Alpha(Tok.H("#253046"), 0.90f);
                cBot = Tok.Alpha(Tok.H("#111726"), 0.82f);
            }
            else if (isDark || floatingMode)
            {
                // 彩色/中性镂空图标（悬浮桌面/深色）：低饱和通透主色水晶底座
                cTop = Tok.Alpha(Tok.Mix(Tok.H("#1F2A40"), glowTone, 0.16f), 0.82f);
                cBot = Tok.Alpha(Tok.Mix(Tok.H("#101726"), glowTone, 0.10f), 0.70f);
            }
            else
            {
                // 浅色模式彩色镂空图标：晶亮瓷白水晶底座
                cTop = Tok.Alpha(Tok.Mix(Color.White, glowTone, 0.06f), 0.92f);
                cBot = Tok.Alpha(Tok.Mix(Tok.H("#E6EFFB"), glowTone, 0.10f), 0.82f);
            }

            using (LinearGradientBrush fill = new LinearGradientBrush(new Point(0, 0), new Point(0, sz), cTop, cBot))
                g.FillRectangle(fill, 0, 0, sz, sz);

            // 内部主色柔和环境漫反射光晕
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddEllipse(-sz * 0.1f, -sz * 0.1f, sz * 1.2f, sz * 1.2f);
                using (PathGradientBrush pgb = new PathGradientBrush(gp))
                {
                    pgb.CenterPoint = new PointF(sz * 0.5f, sz * 0.56f);
                    pgb.CenterColor = Tok.Alpha(glowTone, avgLuma < 0.34f ? 0.08f : 0.22f);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, glowTone) };
                    g.FillPath(pgb, gp);
                }
            }
        }

        public static bool IsTransparentIcon(Bitmap bmp, out float avgLuma)
        {
            IconMeta m = AnalyzeIconMeta(bmp);
            avgLuma = m.AvgLuma;
            return m.TransparentBg;
        }

        // 方案 1（visionOS 空间悬浮）专用：为透明镂空图标烘焙「真实桌面像素折射」独立水晶块（预缓存，渲染零逐像素开销）
        public static Bitmap BuildSpatialCrystalIconTile(Bitmap iconBmp, Bitmap desktopBmp, Rectangle desktopSlice,
            int sz, Color tone, bool isDark)
        {
            if (iconBmp == null || desktopBmp == null || sz < 16) return null;
            IconMeta meta = AnalyzeIconMeta(iconBmp);
            if (!meta.TransparentBg) return null;

            int pad = Math.Max(10, (int)Math.Ceiling(sz * 0.18f));
            int patchW = sz + pad * 2;
            int patchH = sz + pad * 2;
            Bitmap bmp = new Bitmap(sz, sz, PixelFormat.Format32bppPArgb);
            int rad = Math.Max(Tok.Px(6), (int)Math.Round(sz * 0.235f));
            Rectangle box = new Rectangle(0, 0, sz, sz);

            try
            {
                using (Bitmap patch = new Bitmap(patchW, patchH, PixelFormat.Format32bppRgb))
                {
                    // 按比例把对应桌面区域（含外扩采样边距）绘入 patch
                    float sxScale = desktopSlice.Width / (float)Math.Max(1, sz);
                    float syScale = desktopSlice.Height / (float)Math.Max(1, sz);
                    int srcPadX = Math.Max(4, (int)Math.Round(pad * sxScale));
                    int srcPadY = Math.Max(4, (int)Math.Round(pad * syScale));
                    Rectangle srcWant = new Rectangle(
                        desktopSlice.X - srcPadX, desktopSlice.Y - srcPadY,
                        desktopSlice.Width + srcPadX * 2, desktopSlice.Height + srcPadY * 2);
                    Rectangle deskBounds = new Rectangle(0, 0, desktopBmp.Width, desktopBmp.Height);
                    Rectangle inter = Rectangle.Intersect(srcWant, deskBounds);
                    if (inter.Width < 4 || inter.Height < 4) { bmp.Dispose(); return null; }

                    using (Graphics pg = Graphics.FromImage(patch))
                    {
                        pg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        pg.Clear(isDark ? Tok.H("#141C2B") : Tok.H("#EAF0F8"));
                        float rx = (inter.X - srcWant.X) * (patchW / (float)Math.Max(1, srcWant.Width));
                        float ry = (inter.Y - srcWant.Y) * (patchH / (float)Math.Max(1, srcWant.Height));
                        float rw = inter.Width * (patchW / (float)Math.Max(1, srcWant.Width));
                        float rh = inter.Height * (patchH / (float)Math.Max(1, srcWant.Height));
                        pg.DrawImage(desktopBmp, new RectangleF(rx, ry, rw, rh), inter, GraphicsUnit.Pixel);
                    }

                    // 轻柔光学散景：柔和抹平底层锐利网页黑字，同时完整保留极光壁纸色彩流动与倒角折射！
                    if (patchW >= 24 && patchH >= 24)
                    {
                        int smW = Math.Max(10, patchW / 4);
                        int smH = Math.Max(10, patchH / 4);
                        using (Bitmap sm = new Bitmap(smW, smH, PixelFormat.Format32bppRgb))
                        {
                            using (Graphics smg = Graphics.FromImage(sm))
                            {
                                smg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                                smg.DrawImage(patch, new Rectangle(0, 0, smW, smH));
                            }
                            using (Graphics pg2 = Graphics.FromImage(patch))
                            {
                                pg2.CompositingMode = CompositingMode.SourceCopy;
                                pg2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                pg2.DrawImage(sm, new Rectangle(0, 0, patchW, patchH));
                            }
                        }
                    }

                    // 采样该图标背后桌面的平均亮度，让水晶壳与当前壁纸/白底网页自然融洽且保证镂空图标 100% 锐利可读
                    float bgLum = 0.45f;
                    try
                    {
                        Color c1 = patch.GetPixel(patchW / 3, patchH / 3);
                        Color c2 = patch.GetPixel(patchW / 2, patchH / 2);
                        Color c3 = patch.GetPixel((patchW * 2) / 3, (patchH * 2) / 3);
                        bgLum = (
                            (0.299f * c1.R + 0.587f * c1.G + 0.114f * c1.B) +
                            (0.299f * c2.R + 0.587f * c2.G + 0.114f * c2.B) +
                            (0.299f * c3.R + 0.587f * c3.G + 0.114f * c3.B)) / (3f * 255f);
                    }
                    catch { }

                    bool brightDesk = bgLum > 0.54f;

                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.Clear(Color.Transparent);

                        // 1) 真·SDF 桌面像素折射水晶壳（无巨型底板，仅这一枚图标拥有通透厚折射水晶底座）
                        LensParams lp = LensParams.Default(!brightDesk);
                        lp.BevelWidth = Math.Max(6f, Math.Min(15f * Tok.Dpi, sz * 0.16f));
                        lp.Refraction = Math.Max(5.5f, Math.Min(11f * Tok.Dpi, sz * 0.11f));
                        lp.Dispersion = 0.24f;
                        lp.Magnification = 1.045f;
                        lp.Frost = meta.AvgLuma < 0.30f ? 0.54f : (meta.AvgLuma > 0.74f ? 0.16f : 0.22f);
                        lp.RimIntensity = 1.22f;
                        lp.Saturation = 1.28f;
                        lp.Opacity = 0.96f;
                        lp.AmbientTone = tone;
                        Draw(g, patch, new RectangleF(pad, pad, sz, sz), rad, lp, -pad, -pad);

                        using (GraphicsPath sq = Tok.Squircle(box, rad))
                        {
                            GraphicsState cs = g.Save();
                            try
                            {
                                g.SetClip(sq, CombineMode.Intersect);

                                // 2) 极克制自适应光学内衬：深黑镂空标志（如 ChatGPT）配轻透珠光衬亮，纯白/极浅镂空配轻透烟熏防在纯白网页隐身
                                if (meta.AvgLuma < 0.30f)
                                {
                                    using (LinearGradientBrush lbr = new LinearGradientBrush(
                                        new Point(0, 0), new Point(0, sz),
                                        Tok.Alpha(Color.White, brightDesk ? 0.42f : 0.62f),
                                        Tok.Alpha(Tok.H("#E4EEF9"), brightDesk ? 0.28f : 0.48f)))
                                        g.FillRectangle(lbr, box);
                                }
                                else if (meta.AvgLuma > 0.74f)
                                {
                                    using (LinearGradientBrush lbr = new LinearGradientBrush(
                                        new Point(0, 0), new Point(0, sz),
                                        Tok.Alpha(Tok.H("#151D2E"), brightDesk ? 0.52f : 0.30f),
                                        Tok.Alpha(Tok.H("#0B101D"), brightDesk ? 0.44f : 0.22f)))
                                        g.FillRectangle(lbr, box);
                                }
                                else
                                {
                                    // 彩色镂空图标（VS Code / 7-Zip 等）：极轻主色漫反射微光，保持水晶高通透
                                    using (GraphicsPath gp = new GraphicsPath())
                                    {
                                        gp.AddEllipse(-sz * 0.12f, -sz * 0.12f, sz * 1.24f, sz * 1.24f);
                                        using (PathGradientBrush pgb = new PathGradientBrush(gp))
                                        {
                                            pgb.CenterPoint = new PointF(sz * 0.5f, sz * 0.54f);
                                            pgb.CenterColor = Tok.Alpha(tone, brightDesk ? 0.10f : 0.18f);
                                            pgb.SurroundColors = new Color[] { Color.FromArgb(0, tone) };
                                            g.FillPath(pgb, gp);
                                        }
                                    }
                                }

                                // 3) 原色镂空标志带微浮雕投影悬浮于水晶块中央
                                int inset = Math.Max(3, (int)Math.Round(sz * 0.135f));
                                Rectangle innerR = new Rectangle(inset, inset, Math.Max(4, sz - inset * 2), Math.Max(4, sz - inset * 2));
                                DrawIconLogoShadow(g, iconBmp, innerR, brightDesk ? 0.20f : 0.34f);
                                g.DrawImage(iconBmp, innerR);

                                // 4) 顶部轻盈曲面玻璃抛光微光泽
                                using (GraphicsPath dome = new GraphicsPath())
                                {
                                    dome.AddEllipse(-sz * 0.25f, -sz * 0.62f, sz * 1.5f, sz * 1.02f);
                                    using (LinearGradientBrush sheen = new LinearGradientBrush(
                                        new Point(0, 0), new Point(0, Math.Max(4, (int)(sz * 0.44f))),
                                        Tok.Alpha(Color.White, 0.22f), Tok.Alpha(Color.White, 0f)))
                                        g.FillPath(sheen, dome);
                                }
                            }
                            finally { g.Restore(cs); }

                            // 5) 精致蓝宝石双微边（确保在纯白网页或漆黑壁纸上轮廓均清晰利落）
                            using (Pen outPen = new Pen(Tok.Alpha(Color.Black, brightDesk ? 0.14f : 0.26f), 1f))
                                g.DrawPath(outPen, sq);

                            Rectangle inner = Rectangle.Inflate(box, -1, -1);
                            if (inner.Width > 6 && inner.Height > 6)
                            {
                                using (GraphicsPath inSq = Tok.Squircle(inner, Math.Max(2, rad - 1)))
                                using (LinearGradientBrush rim = new LinearGradientBrush(
                                    new Point(0, inner.Y), new Point(0, inner.Bottom),
                                    Tok.Alpha(Color.White, brightDesk ? 0.88f : 0.62f),
                                    Tok.Alpha(Color.White, brightDesk ? 0.32f : 0.22f)))
                                using (Pen rp = new Pen(rim, 1.15f))
                                    g.DrawPath(rp, inSq);
                            }
                        }
                    }
                }
                return bmp;
            }
            catch
            {
                try { bmp.Dispose(); } catch { }
                return null;
            }
        }

        // 方案 B：3D 视差微倾 + 3 层深度分离（阴影反向偏移 / 1.25x 超采样原色图标微倾 / 顶部斜向镜面扫光）
        public static void DrawSpatialGlassIcon(Graphics g, Bitmap iconBmp, string kind, Rectangle baseIconBox,
            int cacheSize, Color glowTone, bool isDark, bool floatingMode,
            float scale, float hov, float tiltX, float tiltY, Ripple ripple)
        {
            DrawSpatialGlassIcon(g, iconBmp, null, kind, baseIconBox, cacheSize, glowTone, isDark, floatingMode, scale, hov, tiltX, tiltY, ripple);
        }

        public static void DrawSpatialGlassIcon(Graphics g, Bitmap iconBmp, Bitmap tileOverride, string kind, Rectangle baseIconBox,
            int cacheSize, Color glowTone, bool isDark, bool floatingMode,
            float scale, float hov, float tiltX, float tiltY, Ripple ripple)
        {
            if (g == null || baseIconBox.Width < 8 || baseIconBox.Height < 8) return;
            Color tone = glowTone.IsEmpty ? Color.White : glowTone;
            // 1.25x 超采样缓存，静止与悬停放大微倾都如矢量般锐利精致
            int sz = Math.Max(24, Math.Min(256, (int)Math.Ceiling(cacheSize * 1.25f)));
            Bitmap tile = tileOverride ?? GetCrispIconTile(iconBmp, kind, sz, tone, isDark, floatingMode);

            float hv = Math.Max(0f, Math.Min(1f, hov));
            float w = baseIconBox.Width * scale;
            float h = baseIconBox.Height * scale;
            float cx = baseIconBox.X + baseIconBox.Width * 0.5f;
            float cy = baseIconBox.Y + baseIconBox.Height * 0.5f;
            float rad = Math.Max(Tok.Pf(6f), w * 0.235f);

            // 1) 深度层 1：反向视差柔和悬浮阴影（拖拽缩放图标期间改用轻量单层阴影，保证 60fps+ 丝滑）
            float shOffX = -tiltX * Tok.Pf(6.0f) * hv;
            float shOffY = Tok.Pf(floatingMode ? 5.5f : 4.0f) + Tok.Pf(4.5f) * hv - tiltY * Tok.Pf(5.0f) * hv;
            float shAlpha = (floatingMode ? 0.88f : (isDark ? 0.72f : 0.42f)) + 0.22f * hv;
            RectangleF shBox = new RectangleF(cx - w * 0.5f, cy - h * 0.5f, w, h);
            if (FastResizeMode)
            {
                Rectangle fsh = new Rectangle((int)(shBox.X + shOffX), (int)(shBox.Y + shOffY), (int)w, (int)h);
                Tok.FillSquircle(g, fsh, (int)rad, Tok.Alpha(Color.Black, (floatingMode ? 0.28f : 0.16f)));
            }
            else
            {
                DrawCachedSquircleShadow(g, shBox, rad, Math.Min(1f, shAlpha), shOffX, shOffY);
            }

            // 2) 悬停主色柔和环境微光（贴在图标正后方，不抢原色）
            if (hv > 0.02f)
            {
                Rectangle haloR = Rectangle.Round(shBox);
                Tok.DrawHalo(g, haloR, tone, (floatingMode ? 0.52f : 0.44f) * hv);
            }

            // 3) 深度层 2：100% 原色锐利图标 + 细腻 3D 视差微倾矩阵（绝不弯曲变形、绝不色散偏色）
            bool tilted = hv > 0.015f && (Math.Abs(tiltX) > 0.004f || Math.Abs(tiltY) > 0.004f);
            float paraX = tiltX * Tok.Pf(3.2f) * hv;
            float paraY = tiltY * Tok.Pf(3.2f) * hv;

            GraphicsState st = g.Save();
            try
            {
                g.TranslateTransform(cx + paraX, cy + paraY);
                if (tilted)
                {
                    // 透视缩短 + 微弱空间错切，模拟 Apple TV / visionOS ±6° 物理 3D 玻璃微倾感
                    float fsX = 1f - Math.Abs(tiltX) * 0.052f * hv;
                    float fsY = 1f - Math.Abs(tiltY) * 0.052f * hv;
                    float shX = -tiltY * tiltX * 0.048f * hv;
                    float shY = tiltX * 0.022f * hv;
                    using (Matrix m = new Matrix(fsX, shY, shX, fsY, 0f, 0f))
                        g.MultiplyTransform(m);
                }

                RectangleF localR = new RectangleF(-w * 0.5f, -h * 0.5f, w, h);
                g.InterpolationMode = FastResizeMode ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear;
                g.DrawImage(tile, localR);

                // 4) 深度层 3：前浮斜向镜面扫光 + 蓝宝石流光微边 + 点击涟漪（视差略超前于图标，营造玻璃壳厚度）
                if (hv > 0.015f || (ripple != null && ripple.Active))
                {
                    Rectangle intLocal = new Rectangle((int)Math.Round(-w * 0.5f), (int)Math.Round(-h * 0.5f),
                        Math.Max(6, (int)Math.Round(w)), Math.Max(6, (int)Math.Round(h)));
                    int lrad = Math.Max(2, (int)Math.Round(rad));
                    using (GraphicsPath sq = Tok.Squircle(intLocal, lrad))
                    {
                        if (hv > 0.015f)
                        {
                            // 光斑相对图标中心超前位移，形成 visionOS 级玻璃表层视差扫光
                            PointF sheenPt = new PointF(tiltX * w * 0.78f, tiltY * h * 0.78f);
                            Tok.DrawSpecularOrb(g, sq, intLocal, sheenPt, hv, isDark || floatingMode ? 0.34f : 0.42f);

                            // 朝向光标一侧的细腻蓝宝石晶光边
                            Tok.DrawDirectionalRim(g, intLocal, lrad, true, sheenPt, hv * 0.65f, tone);
                        }
                        if (ripple != null && ripple.Active)
                        {
                            DrawLocalRipple(g, sq, intLocal, ripple.X - cx, ripple.Y - cy, ripple.Progress);
                        }
                    }
                }
            }
            finally { g.Restore(st); }
        }

        private static void DrawLocalRipple(Graphics g, GraphicsPath clipPath, Rectangle bounds, float rx, float ry, float t)
        {
            float maxR = Math.Max(bounds.Width, bounds.Height) * 1.15f;
            float rad = Math.Max(4f, maxR * (0.15f + 0.85f * t));
            float alpha = (1f - t) * (Tok.P.IsDark ? 0.34f : 0.48f);
            if (alpha <= 0.01f) return;
            GraphicsState st = g.Save();
            try
            {
                g.SetClip(clipPath, CombineMode.Intersect);
                using (GraphicsPath orb = new GraphicsPath())
                {
                    orb.AddEllipse(rx - rad, ry - rad, rad * 2f, rad * 2f);
                    using (PathGradientBrush pgb = new PathGradientBrush(orb))
                    {
                        pgb.CenterPoint = new PointF(rx, ry);
                        pgb.CenterColor = Tok.Alpha(Color.White, alpha);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, Color.White) };
                        g.FillPath(pgb, orb);
                    }
                }
            }
            finally { g.Restore(st); }
        }

        // 方案 A 升级：真·光学折射游走液态玻璃光垫（严格复刻用户参考图：厚水晶倒角弯曲 + 虹彩 RGB 色散 + 明亮白菲涅耳边）
        public static void DrawRefractingGlidingPill(Graphics g, Bitmap sceneBmp, RectangleF pillRect, float radius,
            Color ambientTone, float opacity, bool isDark, bool floatingMode, bool hasPtr, PointF ptr)
        {
            DrawRefractingGlidingPill(g, sceneBmp, pillRect, radius, ambientTone, opacity, isDark, floatingMode, hasPtr, ptr, 0f, 0f);
        }

        public static void DrawRefractingGlidingPill(Graphics g, Bitmap sceneBmp, RectangleF pillRect, float radius,
            Color ambientTone, float opacity, bool isDark, bool floatingMode, bool hasPtr, PointF ptr, float dstOffsetX, float dstOffsetY)
        {
            DrawRefractingGlidingPill(g, sceneBmp, pillRect, radius, ambientTone, opacity, isDark, floatingMode, false, hasPtr, ptr, dstOffsetX, dstOffsetY);
        }

        public static void DrawRefractingGlidingPill(Graphics g, Bitmap sceneBmp, RectangleF pillRect, float radius,
            Color ambientTone, float opacity, bool isDark, bool floatingMode, bool hasDesktopBackdrop, bool hasPtr, PointF ptr, float dstOffsetX, float dstOffsetY)
        {
            if (g == null || opacity <= 0.01f || pillRect.Width < 14f || pillRect.Height < 14f) return;
            float op = Math.Max(0f, Math.Min(1f, opacity));
            float rad = Math.Max(Tok.Pf(14f), radius);

            // 1) 轻柔浮空投影
            RectangleF dstPill = new RectangleF(pillRect.X + dstOffsetX, pillRect.Y + dstOffsetY, pillRect.Width, pillRect.Height);
            DrawCachedSquircleShadow(g, dstPill, rad, (isDark || floatingMode ? 0.56f : 0.34f) * op, 0f, Tok.Pf(6f));

            if (sceneBmp != null)
            {
                // 2) 真·SDF 光学折射水滴：外圈 16-20px 厚倒角对滑过的图标与真实桌面背景做弯曲 + 棱镜 RGB 色散
                LensParams lp = LensParams.Default(isDark);
                float minSide = Math.Min(pillRect.Width, pillRect.Height);
                float pillRad = Math.Max(rad, Math.Min(minSide * 0.34f, 44f * Tok.Dpi));
                lp.BevelWidth = Math.Max(13f * Tok.Dpi, Math.Min(minSide * 0.25f, 20f * Tok.Dpi));
                lp.Refraction = 13.5f * Tok.Dpi;
                lp.Dispersion = 0.38f;
                lp.Magnification = 1.06f;
                lp.Frost = isDark ? 0.04f : 0.05f;
                lp.RimIntensity = 1.42f;
                lp.Saturation = 1.38f;
                lp.Opacity = op;
                lp.HasSourceAlpha = floatingMode && !hasDesktopBackdrop;
                lp.AmbientTone = ambientTone;
                if (hasPtr) { lp.LightX = ptr.X; lp.LightY = ptr.Y; }
                Draw(g, sceneBmp, pillRect, pillRad, lp, dstOffsetX, dstOffsetY);
                return;
            }

            DrawGlidingGlassPill(g, dstPill, rad, ambientTone, op, isDark, floatingMode, hasPtr, new PointF(ptr.X + dstOffsetX, ptr.Y + dstOffsetY));
        }

        // bilalgursen/liquid-glass 风格：液态玻璃搜索框 + 粘连水滴清除按钮（支持两体 Smooth-Min 液态桥接与拉断！）
        public static void DrawGooeySearchPill(Graphics g, Bitmap backdrop, RectangleF bodyRect, RectangleF dropletRect,
            float dropletBlend, float bridgeSoftness, LensParams p, float dstOffsetX, float dstOffsetY)
        {
            if (g == null || backdrop == null) return;
            if (p.Opacity <= 0.01f || bodyRect.Width < 8f || bodyRect.Height < 8f) return;
            if (dropletBlend <= 0.01f || dropletRect.Width < 4f)
            {
                Draw(g, backdrop, bodyRect, bodyRect.Height * 0.5f, p, dstOffsetX, dstOffsetY);
                return;
            }

            // 合并主搜索框与右侧水滴的包围盒（单次像素 pass 渲染真实 Smooth-Min 液态颈桥！）
            float minX = Math.Min(bodyRect.X, dropletRect.X);
            float minY = Math.Min(bodyRect.Y, dropletRect.Y);
            float maxX = Math.Max(bodyRect.Right, dropletRect.Right);
            float maxY = Math.Max(bodyRect.Bottom, dropletRect.Bottom);

            int bwMax = backdrop.Width, bhMax = backdrop.Height;
            if (bwMax < 2 || bhMax < 2) return;

            int pad = 3;
            int bx0 = (int)Math.Floor(minX) - pad;
            int by0 = (int)Math.Floor(minY) - pad;
            int bx1 = (int)Math.Ceiling(maxX) + pad;
            int by1 = (int)Math.Ceiling(maxY) + pad;
            int outW = bx1 - bx0, outH = by1 - by0;
            if (outW <= 2 || outH <= 2 || outW > 1200 || outH > 256) return;

            float refraction = Math.Max(0f, p.Refraction);
            float disp = Math.Max(0f, Math.Min(0.40f, p.Dispersion));
            int margin = (int)Math.Ceiling(refraction * (1f + disp)) + 4;

            int sx0 = Math.Max(0, bx0 - margin);
            int sy0 = Math.Max(0, by0 - margin);
            int sx1 = Math.Min(bwMax, bx1 + margin);
            int sy1 = Math.Min(bhMax, by1 + margin);
            int sw = sx1 - sx0, sh = sy1 - sy0;
            if (sw < 2 || sh < 2) return;

            EnsureOutBitmap(outW, outH);
            int srcStride = sw * 4, srcNeed = srcStride * sh;
            if (_srcBuf.Length < srcNeed) _srcBuf = new byte[srcNeed];
            int dstStride = outW * 4, dstNeed = dstStride * outH;
            if (_dstBuf.Length < dstNeed) _dstBuf = new byte[dstNeed];

            BitmapData sbd = backdrop.LockBits(new Rectangle(sx0, sy0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (sbd.Stride == srcStride) Marshal.Copy(sbd.Scan0, _srcBuf, 0, srcNeed);
                else
                {
                    long bp = sbd.Scan0.ToInt64();
                    for (int row = 0; row < sh; row++)
                        Marshal.Copy(new IntPtr(bp + (long)row * sbd.Stride), _srcBuf, row * srcStride, srcStride);
                }
            }
            finally { backdrop.UnlockBits(sbd); }
            Array.Clear(_dstBuf, 0, dstNeed);

            // 主胶囊几何
            float cx1 = bodyRect.X + bodyRect.Width * 0.5f;
            float cy1 = bodyRect.Y + bodyRect.Height * 0.5f;
            float hx1 = bodyRect.Width * 0.5f;
            float hy1 = bodyRect.Height * 0.5f;
            float r1 = Math.Min(hx1, hy1);
            float ix1 = Math.Max(0f, hx1 - r1);

            // 右侧清除水滴几何
            float cx2 = dropletRect.X + dropletRect.Width * 0.5f;
            float cy2 = dropletRect.Y + dropletRect.Height * 0.5f;
            float r2 = Math.Min(dropletRect.Width, dropletRect.Height) * 0.5f;
            float k = Math.Max(0.5f, bridgeSoftness);

            float bevelW = p.BevelWidth > 0f ? p.BevelWidth : Math.Max(4f, Math.Min(r1 * 0.62f, 10f * Tok.Dpi));
            float invBevel = 1f / Math.Max(1f, bevelW);
            float frost = Math.Max(0f, Math.Min(1f, p.Frost));
            float clearness = 1f - frost;
            float sat = 1f + (Math.Max(1f, p.Saturation) - 1f) * (0.25f + 0.75f * clearness);
            float rimInt = Math.Max(0f, p.RimIntensity);
            float opMul = Math.Max(0f, Math.Min(1f, p.Opacity));
            bool isDark = p.IsDark;
            bool hasSrcAlpha = p.HasSourceAlpha;
            float rimW = Math.Max(2.4f, Math.Min(bevelW * 0.72f, 5.2f * Tok.Dpi));
            float invRimW = 1f / rimW;
            float maxSX = sw - 1.001f, maxSY = sh - 1.001f;
            const float lxDir = -0.48f, lyDir = -0.877f;

            float baseEmptyR = isDark ? 28f : 246f;
            float baseEmptyG = isDark ? 36f : 250f;
            float baseEmptyB = isDark ? 54f : 255f;

            for (int y = 0; y < outH; y++)
            {
                float py = by0 + y + 0.5f;
                float dy1 = py - cy1;
                float dy2 = py - cy2;
                float dy1Sq = dy1 * dy1;
                float dy2Sq = dy2 * dy2;
                float nyNorm = dy1 / Math.Max(1f, hy1);
                float vy01 = Math.Max(0f, Math.Min(1f, (nyNorm + 1f) * 0.5f));
                float topGlowT = (-nyNorm - 0.12f) * 1.18f;
                if (topGlowT < 0f) topGlowT = 0f;
                else if (topGlowT > 1f) topGlowT = 1f;
                float domeBoost = topGlowT * topGlowT * (isDark ? (20f + 16f * clearness) : (12f + 10f * clearness)) * (0.45f + 0.55f * rimInt);
                float fr = isDark ? (212f - 28f * vy01) : (255f - 10f * vy01);
                float fg = isDark ? (224f - 24f * vy01) : (255f - 7f * vy01);
                float fb = isDark ? (244f - 18f * vy01) : (255f - 2f * vy01);
                float fBlend = frost > 0.005f ? (isDark ? frost * 0.42f : frost * 0.68f) : 0f;
                int rowOff = y * dstStride;

                for (int x = 0; x < outW; x++)
                {
                    float px = bx0 + x + 0.5f;
                    // SDF 1: 主搜索胶囊
                    float dx1 = px - cx1;
                    float qx1 = (dx1 >= 0f ? dx1 : -dx1) - ix1;
                    float ox1 = qx1 > 0f ? qx1 : 0f;
                    float d1 = (float)Math.Sqrt(ox1 * ox1 + dy1Sq) - r1;

                    // SDF 2: 圆形清除水滴
                    float dx2 = px - cx2;
                    float d2 = (float)Math.Sqrt(dx2 * dx2 + dy2Sq) - r2;

                    // 多项式 Smooth-Min 合并出真实液态颈桥
                    float h = Math.Max(k - Math.Abs(d1 - d2), 0f) / k;
                    float sdf = (d1 < d2 ? d1 : d2) - h * h * k * 0.25f;

                    if (sdf >= 0.85f) continue;
                    float cov = 0.5f - sdf;
                    if (cov <= 0f) continue;
                    if (cov > 1f) cov = 1f;
                    else cov = cov * cov * (3f - 2f * cov);

                    float depth = sdf < 0f ? -sdf : 0f;
                    float sr, sg, sb, sa;
                    float rd = 2f;
                    float t = 0f;

                    if (depth >= bevelW)
                    {
                        SampleBGRA(_srcBuf, sw, srcStride, maxSX, maxSY, px - sx0 - 0.5f, py - sy0 - 0.5f, out sb, out sg, out sr, out sa);
                        if (hasSrcAlpha && sa < 254f)
                        {
                            float srcA = sa * (1f / 255f);
                            float invA = 1f - srcA;
                            sr = sr * srcA + baseEmptyR * invA;
                            sg = sg * srcA + baseEmptyG * invA;
                            sb = sb * srcA + baseEmptyB * invA;
                        }
                        if (sat > 1.005f)
                        {
                            float luma = 0.299f * sr + 0.587f * sg + 0.114f * sb;
                            sr = luma + (sr - luma) * sat;
                            sg = luma + (sg - luma) * sat;
                            sb = luma + (sb - luma) * sat;
                        }
                        sr += (fr - sr) * fBlend + domeBoost;
                        sg += (fg - sg) * fBlend + domeBoost;
                        sb += (fb - sb) * fBlend + domeBoost;
                    }
                    else
                    {
                        // 有限差分法线（保证液态颈桥连接处法线 100% 连续光滑）
                        float eps = 0.75f;
                        float sdfXp = EvalGooeySdf(px + eps, py, cx1, cy1, ix1, r1, cx2, cy2, r2, k);
                        float sdfYp = EvalGooeySdf(px, py + eps, cx1, cy1, ix1, r1, cx2, cy2, r2, k);
                        float gx = sdfXp - sdf;
                        float gy = sdfYp - sdf;
                        float gl = (float)Math.Sqrt(gx * gx + gy * gy);
                        float nx = gl > 0.0001f ? gx / gl : 0f;
                        float ny = gl > 0.0001f ? gy / gl : -1f;

                        t = 1f - depth * invBevel;
                        float t2 = t * t;
                        float bend = t2 * (0.44f + 0.56f * t) * refraction;

                        if (disp > 0.005f && bend > 0.25f)
                        {
                            sr = SampleChannel(_srcBuf, sw, srcStride, maxSX, maxSY, px - nx * bend * (1f - disp) - sx0 - 0.5f, py - ny * bend * (1f - disp) - sy0 - 0.5f, 2);
                            SampleGA(_srcBuf, sw, srcStride, maxSX, maxSY, px - nx * bend - sx0 - 0.5f, py - ny * bend - sy0 - 0.5f, out sg, out sa);
                            sb = SampleChannel(_srcBuf, sw, srcStride, maxSX, maxSY, px - nx * bend * (1f + disp) - sx0 - 0.5f, py - ny * bend * (1f + disp) - sy0 - 0.5f, 0);
                        }
                        else
                        {
                            SampleBGRA(_srcBuf, sw, srcStride, maxSX, maxSY, px - nx * bend - sx0 - 0.5f, py - ny * bend - sy0 - 0.5f, out sb, out sg, out sr, out sa);
                        }
                        if (hasSrcAlpha && sa < 254f)
                        {
                            float srcA = sa * (1f / 255f);
                            float invA = 1f - srcA;
                            sr = sr * srcA + baseEmptyR * invA;
                            sg = sg * srcA + baseEmptyG * invA;
                            sb = sb * srcA + baseEmptyB * invA;
                        }
                        if (sat > 1.005f)
                        {
                            float luma = 0.299f * sr + 0.587f * sg + 0.114f * sb;
                            sr = luma + (sr - luma) * sat;
                            sg = luma + (sg - luma) * sat;
                            sb = luma + (sb - luma) * sat;
                        }
                        sr += (fr - sr) * fBlend + domeBoost;
                        sg += (fg - sg) * fBlend + domeBoost;
                        sb += (fb - sb) * fBlend + domeBoost;

                        rd = depth * invRimW;
                        if (rd < 1f)
                        {
                            float rimSharp = (1f - rd) * (1f - rd);
                            float ndl = -(nx * lxDir + ny * lyDir);
                            float keySpec = ndl > 0f ? ndl * ndl : 0f;
                            float bounceSpec = ndl < 0f ? (-ndl) * (-ndl) * 0.62f : 0f;
                            if (!isDark && depth < 1.35f * Tok.Dpi)
                            {
                                float et = 1f - depth / (1.35f * Tok.Dpi);
                                float darkEdge = 13f * et * (1f - Math.Min(0.85f, keySpec + bounceSpec * 0.7f));
                                sr -= darkEdge; sg -= darkEdge * 0.94f; sb -= darkEdge * 0.80f;
                            }
                            float add = (0.30f + 1.02f * keySpec + bounceSpec * 0.85f) * rimSharp * rimInt * (isDark ? 196f : 192f);
                            float prism = disp * 46f * rimSharp * clearness;
                            sr += add + prism * (nx * 0.5f + 0.5f);
                            sg += add;
                            sb += add + prism * (-nx * 0.5f + 0.5f);
                        }
                    }

                    int ir = sr <= 0f ? 0 : (sr >= 255f ? 255 : (int)(sr + 0.5f));
                    int ig = sg <= 0f ? 0 : (sg >= 255f ? 255 : (int)(sg + 0.5f));
                    int ib = sb <= 0f ? 0 : (sb >= 255f ? 255 : (int)(sb + 0.5f));
                    float alphaF = cov * opMul;
                    if (hasSrcAlpha)
                    {
                        float rimA = rd < 1f ? (1f - rd) * 0.25f : 0f;
                        alphaF *= Math.Min(0.95f, (isDark ? 0.82f : 0.86f) + rimA);
                    }
                    int ia = alphaF <= 0f ? 0 : (alphaF >= 1f ? 255 : (int)(alphaF * 255f + 0.5f));
                    int di = rowOff + x * 4;
                    _dstBuf[di] = (byte)ib;
                    _dstBuf[di + 1] = (byte)ig;
                    _dstBuf[di + 2] = (byte)ir;
                    _dstBuf[di + 3] = (byte)ia;
                }
            }

            BitmapData dbd = _outBmp.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (dbd.Stride == dstStride) Marshal.Copy(_dstBuf, 0, dbd.Scan0, dstNeed);
                else
                {
                    long bp = dbd.Scan0.ToInt64();
                    for (int row = 0; row < outH; row++)
                        Marshal.Copy(_dstBuf, row * dstStride, new IntPtr(bp + (long)row * dbd.Stride), dstStride);
                }
            }
            finally { _outBmp.UnlockBits(dbd); }

            g.DrawImage(_outBmp,
                new Rectangle((int)Math.Round(bx0 + dstOffsetX), (int)Math.Round(by0 + dstOffsetY), outW, outH),
                0, 0, outW, outH, GraphicsUnit.Pixel);
        }

        private static float EvalGooeySdf(float px, float py, float cx1, float cy1, float ix1, float r1, float cx2, float cy2, float r2, float k)
        {
            float dx1 = px - cx1;
            float dy1 = py - cy1;
            float qx1 = (dx1 >= 0f ? dx1 : -dx1) - ix1;
            float ox1 = qx1 > 0f ? qx1 : 0f;
            float d1 = (float)Math.Sqrt(ox1 * ox1 + dy1 * dy1) - r1;
            float dx2 = px - cx2;
            float dy2 = py - cy2;
            float d2 = (float)Math.Sqrt(dx2 * dx2 + dy2 * dy2) - r2;
            float h = Math.Max(k - Math.Abs(d1 - d2), 0f) / k;
            return (d1 < d2 ? d1 : d2) - h * h * k * 0.25f;
        }

        // 华丽小特效：棱镜流光掠边（用于搜索框聚焦、胶囊交互瞬间的 Apple Liquid Glass 虹彩扫光，播完即停 0% CPU）
        public static void DrawPrismaticRingShimmer(Graphics g, RectangleF rect, float radius, bool squircle, float progress, float alpha, bool isDark)
        {
            if (g == null || alpha <= 0.01f || progress <= 0.001f || progress >= 0.999f || rect.Width < 12f || rect.Height < 12f) return;
            float env = (float)Math.Sin(progress * Math.PI); // 0 -> 1 -> 0 柔和包络，绝无硬切突兀感
            float a = env * Math.Max(0f, Math.Min(1f, alpha));
            if (a <= 0.01f) return;

            Rectangle ir = Rectangle.Round(RectangleF.Inflate(rect, -0.8f, -0.8f));
            if (ir.Width < 8 || ir.Height < 8) return;
            int rad = Math.Max(2, Math.Min(Math.Min(ir.Width, ir.Height) / 2, (int)Math.Round(radius)));

            // 光束沿长轴高速扫过，带极克制的青/白/紫三段棱镜色散
            float span = ir.Width + ir.Height * 0.6f;
            float cx = ir.X - ir.Height * 0.3f + span * progress;
            float band = Math.Max(Tok.Pf(56f), ir.Width * 0.34f);
            PointF p0 = new PointF(cx - band, ir.Y);
            PointF p1 = new PointF(cx + band, ir.Bottom);

            using (GraphicsPath path = squircle ? Tok.Squircle(ir, rad) : Tok.Round(ir, rad))
            using (LinearGradientBrush br = new LinearGradientBrush(p0, p1, Color.Transparent, Color.Transparent))
            {
                ColorBlend cb = new ColorBlend(5);
                cb.Colors = new Color[]
                {
                    Color.FromArgb(0, 120, 210, 255),
                    Tok.Alpha(Tok.H("#5AC8FA"), (isDark ? 0.56f : 0.44f) * a),
                    Tok.Alpha(Color.White, (isDark ? 0.95f : 0.98f) * a),
                    Tok.Alpha(Tok.H("#C084FC"), (isDark ? 0.52f : 0.38f) * a),
                    Color.FromArgb(0, 192, 132, 252)
                };
                cb.Positions = new float[] { 0f, 0.32f, 0.50f, 0.68f, 1f };
                br.InterpolationColors = cb;

                using (Pen glowPen = new Pen(br, Math.Max(2.2f, Tok.Pf(3.2f))))
                    g.DrawPath(glowPen, path);
                using (Pen crispPen = new Pen(Tok.Alpha(Color.White, (isDark ? 0.60f : 0.85f) * a * 0.6f), Math.Max(1f, Tok.Pf(1.1f))))
                    g.DrawPath(crispPen, path);
            }
        }

        // 华丽小特效：图标点击/启动瞬间的液态折射爆发光环（按图标主色定制，轻量零卡顿）
        public static void DrawLaunchBurst(Graphics g, RectangleF iconRect, float radius, float progress, Color tone, bool isDark)
        {
            if (g == null || progress <= 0.005f || progress >= 0.995f) return;
            float fade = (1f - progress) * (1f - progress);
            if (fade <= 0.01f) return;
            Color c = tone.IsEmpty ? Tok.H("#38BDF8") : tone;

            float exp1 = Tok.Pf(24f) * progress;
            RectangleF r1 = RectangleF.Inflate(iconRect, exp1, exp1);
            int rad1 = Math.Max(4, (int)Math.Round(radius + exp1 * 0.55f));
            using (GraphicsPath gp1 = Tok.Squircle(Rectangle.Round(r1), rad1))
            using (Pen p1 = new Pen(Tok.Alpha(c, (isDark ? 0.62f : 0.46f) * fade), Math.Max(1.6f, Tok.Pf(2.8f) * (1f - progress * 0.5f))))
                g.DrawPath(p1, gp1);

            float exp2 = Tok.Pf(13f) * progress;
            RectangleF r2 = RectangleF.Inflate(iconRect, exp2, exp2);
            int rad2 = Math.Max(4, (int)Math.Round(radius + exp2 * 0.55f));
            using (GraphicsPath gp2 = Tok.Squircle(Rectangle.Round(r2), rad2))
            using (Pen p2 = new Pen(Tok.Alpha(Color.White, (isDark ? 0.78f : 0.90f) * fade), Math.Max(1f, Tok.Pf(1.5f))))
                g.DrawPath(p2, gp2);
        }

        // 方案 A 降级：矢量液态玻璃光垫（无场景底图时使用）
        public static void DrawGlidingGlassPill(Graphics g, RectangleF pillRect, float radius,
            Color ambientTone, float opacity, bool isDark, bool floatingMode, bool hasPtr, PointF ptr)
        {
            if (g == null || opacity <= 0.01f || pillRect.Width < 12f || pillRect.Height < 12f) return;
            float op = Math.Max(0f, Math.Min(1f, opacity));
            Rectangle r = Rectangle.Round(pillRect);
            int rad = Math.Max(Tok.Px(8), (int)Math.Round(radius));

            // 1) 轻柔浮空投影
            DrawCachedSquircleShadow(g, pillRect, rad, (isDark || floatingMode ? 0.62f : 0.36f) * op, 0f, Tok.Pf(6f));

            using (GraphicsPath path = Tok.Squircle(r, rad))
            {
                // 2) 高通透液态玻璃基底渐变
                Color cTop, cBot;
                if (floatingMode)
                {
                    if (isDark)
                    {
                        cTop = Tok.Alpha(Tok.H("#243046"), 0.56f * op);
                        cBot = Tok.Alpha(Tok.H("#121928"), 0.42f * op);
                    }
                    else
                    {
                        cTop = Tok.Alpha(Color.White, 0.68f * op);
                        cBot = Tok.Alpha(Tok.H("#E6EFFB"), 0.48f * op);
                    }
                }
                else
                {
                    if (isDark)
                    {
                        cTop = Tok.Alpha(Color.White, 0.16f * op);
                        cBot = Tok.Alpha(Color.White, 0.05f * op);
                    }
                    else
                    {
                        cTop = Tok.Alpha(Color.White, 0.80f * op);
                        cBot = Tok.Alpha(Color.White, 0.44f * op);
                    }
                }

                using (LinearGradientBrush fill = new LinearGradientBrush(
                    new Point(r.X, r.Y), new Point(r.X, r.Bottom), cTop, cBot))
                    g.FillPath(fill, path);

                // 3) 随游走目标平滑变色的图标主色柔和弥散内光
                if (!ambientTone.IsEmpty)
                {
                    GraphicsState cs = g.Save();
                    try
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        float cx = r.X + r.Width * 0.5f;
                        float cy = r.Y + r.Height * 0.38f;
                        float rx = r.Width * 0.72f;
                        float ry = r.Height * 0.68f;
                        using (GraphicsPath gp = new GraphicsPath())
                        {
                            gp.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                            using (PathGradientBrush pgb = new PathGradientBrush(gp))
                            {
                                pgb.CenterPoint = new PointF(cx, cy);
                                pgb.CenterColor = Tok.Alpha(ambientTone, (isDark ? 0.22f : 0.14f) * op);
                                pgb.SurroundColors = new Color[] { Color.FromArgb(0, ambientTone) };
                                g.FillPath(pgb, gp);
                            }
                        }
                    }
                    finally { g.Restore(cs); }
                }

                // 4) 光标跟随柔光玻璃反光
                if (hasPtr)
                    Tok.DrawSpecularOrb(g, path, r, ptr, op, isDark ? 0.20f : 0.48f);

                // 5) 双层结晶内高光弧（顶部主亮边 + 底部微妙内焦散反光）
                Rectangle inner = Rectangle.Inflate(r, -1, -1);
                if (inner.Width > 6 && inner.Height > 6)
                {
                    using (GraphicsPath inP = Tok.Squircle(inner, Math.Max(4, rad - 1)))
                    using (LinearGradientBrush rimBr = new LinearGradientBrush(
                        new Point(inner.X, inner.Y), new Point(inner.X, inner.Bottom),
                        Tok.Alpha(Color.White, (isDark ? 0.42f : 0.96f) * op),
                        Tok.Alpha(Color.White, (isDark ? 0.14f : 0.28f) * op)))
                    {
                        ColorBlend cb = new ColorBlend(4);
                        cb.Colors = new Color[]
                        {
                            Tok.Alpha(Color.White, (isDark ? 0.44f : 0.96f) * op),
                            Tok.Alpha(Color.White, (isDark ? 0.06f : 0.14f) * op),
                            Tok.Alpha(Color.White, 0f),
                            Tok.Alpha(Color.White, (isDark ? 0.16f : 0.34f) * op)
                        };
                        cb.Positions = new float[] { 0f, 0.32f, 0.72f, 1f };
                        rimBr.InterpolationColors = cb;
                        using (Pen rp = new Pen(rimBr, Math.Max(1f, Tok.Pf(1.15f))))
                            g.DrawPath(rp, inP);
                    }
                }

                // 6) 结晶外细边框（悬浮桌面模式下叠加极轻外暗防融边）
                if (floatingMode && !isDark)
                {
                    using (Pen sep = new Pen(Tok.Alpha(Color.Black, 0.12f * op), 1f))
                        g.DrawPath(sep, path);
                }
                Color borderC = Tok.Alpha(Color.White, (isDark ? 0.26f : 0.88f) * op);
                using (Pen bp = new Pen(borderC, 1f))
                    g.DrawPath(bp, path);
            }
        }
    }
}
