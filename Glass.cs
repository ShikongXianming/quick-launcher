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
using System.Drawing;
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
}
