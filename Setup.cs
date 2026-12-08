// ============================================================================
//  Setup.cs —— 快捷启动器 单文件安装/卸载向导（Apple Liquid Glass 风格）
//  * 将 快捷启动器.exe 与 使用说明.txt 嵌入为程序集资源，打包成单个 ~250KB 安装包
//  * 默认安装到 %LOCALAPPDATA%\QuickLauncher，无需管理员权限（支持自定义路径）
//  * 自动注册 Windows「应用与功能」卸载入口，自带 --uninstall 干净卸载器
// ============================================================================

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("快捷启动器 安装程序")]
[assembly: AssemblyDescription("QuickLauncher 3.0.0 单文件安装与卸载向导")]
[assembly: AssemblyProduct("QuickLauncher")]
[assembly: AssemblyCompany("QuickLauncher")]
[assembly: AssemblyCopyright("Copyright (C) 2026 QuickLauncher")]
[assembly: AssemblyVersion("3.0.0.0")]
[assembly: AssemblyFileVersion("3.0.0.0")]

namespace QuickLaunchSetup
{
    internal static class Native
    {
        [DllImport("user32.dll")]
        internal static extern bool SetProcessDPIAware();

        [DllImport("dwmapi.dll")]
        internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        internal const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        internal const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        internal const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        internal const int DWMWCP_ROUND = 2;
        internal const int DWMSBT_TRANSIENTWINDOW = 3;
    }

    internal static class Ui
    {
        public static float Dpi = 1f;
        public static bool Dark;
        public static Font FTitle, FSub, FBody, FBodyBold, FCap;

        public static Color TextPrimary { get { return Dark ? H("#EEF2F8") : H("#10141A"); } }
        public static Color TextMuted { get { return Dark ? H("#9AA3B0") : H("#5C6470"); } }
        public static Color Accent { get { return H("#0072F5"); } }
        public static Color AccentText { get { return Dark ? H("#6EB4FF") : H("#0058CC"); } }
        public static Color Danger { get { return Dark ? H("#F25C62") : H("#D4262E"); } }
        public static Color Success { get { return Dark ? H("#35C77E") : H("#00994D"); } }

        public static int Px(int v) { return (int)Math.Round(v * Dpi); }
        public static Color H(string hex) { return ColorTranslator.FromHtml(hex); }
        public static Color Alpha(Color c, float a) { return Color.FromArgb((int)Math.Round(Math.Max(0f, Math.Min(1f, a)) * 255), c); }

        public static void Init()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                    Dpi = Math.Max(1f, Math.Min(3f, g.DpiX / 96f));
            }
            catch { Dpi = 1f; }

            Dark = DetectDark();
            string fam = "Segoe UI";
            try
            {
                foreach (FontFamily f in FontFamily.Families)
                {
                    if (string.Equals(f.Name, "Segoe UI Variable Text", StringComparison.OrdinalIgnoreCase)) { fam = f.Name; break; }
                    if (string.Equals(f.Name, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase)) fam = f.Name;
                }
            }
            catch { }

            FTitle = new Font(fam, 18f * 72f / 96f, FontStyle.Bold, GraphicsUnit.Point);
            FSub = new Font(fam, 12f * 72f / 96f, FontStyle.Regular, GraphicsUnit.Point);
            FBody = new Font(fam, 13.5f * 72f / 96f, FontStyle.Regular, GraphicsUnit.Point);
            FBodyBold = new Font(fam, 13.5f * 72f / 96f, FontStyle.Bold, GraphicsUnit.Point);
            FCap = new Font(fam, 11.5f * 72f / 96f, FontStyle.Regular, GraphicsUnit.Point);
        }

        private static bool DetectDark()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v is int) return (int)v == 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public static GraphicsPath Squircle(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (r.Width <= 0 || r.Height <= 0) return p;
            float maxHalf = Math.Min(r.Width, r.Height) * 0.5f;
            float s = Math.Min(radius * 1.48f, maxHalf);
            float k = s * 0.44f;
            float x1 = r.X, y1 = r.Y, x2 = r.Right, y2 = r.Bottom;
            p.StartFigure();
            p.AddLine(x1 + s, y1, x2 - s, y1);
            p.AddBezier(x2 - s, y1, x2 - k, y1, x2, y1 + k, x2, y1 + s);
            p.AddLine(x2, y1 + s, x2, y2 - s);
            p.AddBezier(x2, y2 - s, x2, y2 - k, x2 - k, y2, x2 - s, y2);
            p.AddLine(x2 - s, y2, x1 + s, y2);
            p.AddBezier(x1 + s, y2, x1 + k, y2, x1, y2 - k, x1, y2 - s);
            p.AddLine(x1, y2 - s, x1, y1 + s);
            p.AddBezier(x1, y1 + s, x1, y1 + k, x1 + k, y1, x1 + s, y1);
            p.CloseFigure();
            return p;
        }

        public static GraphicsPath Pill(Rectangle r)
        {
            GraphicsPath p = new GraphicsPath();
            if (r.Width <= 0 || r.Height <= 0) return p;
            int d = Math.Min(r.Width, r.Height);
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void PaintBackdrop(Graphics g, int w, int h)
        {
            if (Dark)
            {
                using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), H("#090D15"), H("#0C111D"), 142f))
                    g.FillRectangle(bg, 0, 0, w, h);
                Bloom(g, w * 0.16f, h * 0.16f, w * 0.65f, h * 0.68f, Color.FromArgb(95, 24, 130, 255));
                Bloom(g, w * 0.86f, h * 0.22f, w * 0.56f, h * 0.64f, Color.FromArgb(80, 148, 76, 255));
                Bloom(g, w * 0.50f, h * 0.94f, w * 0.62f, h * 0.56f, Color.FromArgb(62, 20, 196, 212));
            }
            else
            {
                using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), H("#E5EEF9"), H("#E3ECF8"), 142f))
                    g.FillRectangle(bg, 0, 0, w, h);
                Bloom(g, w * 0.14f, h * 0.16f, w * 0.64f, h * 0.68f, Color.FromArgb(115, 98, 182, 255));
                Bloom(g, w * 0.86f, h * 0.20f, w * 0.58f, h * 0.64f, Color.FromArgb(96, 186, 144, 255));
                Bloom(g, w * 0.50f, h * 0.95f, w * 0.62f, h * 0.56f, Color.FromArgb(88, 88, 218, 232));
            }
        }

        private static void Bloom(Graphics g, float cx, float cy, float rx, float ry, Color c)
        {
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                using (PathGradientBrush pgb = new PathGradientBrush(gp))
                {
                    pgb.CenterPoint = new PointF(cx, cy);
                    pgb.CenterColor = c;
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, c) };
                    g.FillPath(pgb, gp);
                }
            }
        }

        public static void PaintGlassCard(Graphics g, Rectangle r, int rad)
        {
            using (GraphicsPath gp = Squircle(r, rad))
            {
                Color cTop = Dark ? Alpha(Color.White, 0.12f) : Alpha(Color.White, 0.62f);
                Color cBot = Dark ? Alpha(Color.White, 0.04f) : Alpha(Color.White, 0.34f);
                using (LinearGradientBrush br = new LinearGradientBrush(new Point(r.X, r.Y), new Point(r.X, r.Bottom), cTop, cBot))
                    g.FillPath(br, gp);
                using (Pen pen = new Pen(Alpha(Color.White, Dark ? 0.24f : 0.86f), 1f))
                    g.DrawPath(pen, gp);
            }
        }
    }

    internal sealed class GlassToggle : Control
    {
        public bool Checked;
        private bool _hover;
        public Func<Graphics, Control, bool> PaintBg;

        public GlassToggle(string text, bool initial)
        {
            Text = text;
            Checked = initial;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (PaintBg != null && PaintBg(e.Graphics, this)) return;
            base.OnPaintBackground(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            {
                Checked = !Checked;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int tw = Ui.Px(40), th = Ui.Px(22);
            Rectangle tr = new Rectangle(Width - tw - Ui.Px(2), (Height - th) / 2, tw, th);

            TextRenderer.DrawText(g, Text, Ui.FBody,
                new Rectangle(0, 0, tr.X - Ui.Px(8), Height), Ui.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            Color trackC = Checked
                ? (Ui.Dark ? Ui.H("#2ED158") : Ui.H("#24C852"))
                : (Ui.Dark ? Ui.Alpha(Color.White, _hover ? 0.24f : 0.16f) : Ui.Alpha(Ui.H("#101828"), _hover ? 0.22f : 0.16f));
            using (GraphicsPath tp = Ui.Pill(tr))
            using (SolidBrush br = new SolidBrush(trackC))
                g.FillPath(br, tp);

            int pad = Ui.Px(2);
            int kd = th - pad * 2;
            int kx = Checked ? (tr.Right - pad - kd) : (tr.X + pad);
            Rectangle kr = new Rectangle(kx, tr.Y + pad, kd, kd);
            using (SolidBrush kb = new SolidBrush(Color.White))
                g.FillEllipse(kb, kr);
        }
    }

    internal sealed class GlassBtn : Control
    {
        public bool Primary;
        private bool _hover, _press;
        public Func<Graphics, Control, bool> PaintBg;

        public GlassBtn(string text, bool primary)
        {
            Text = text;
            Primary = primary;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (PaintBg != null && PaintBg(e.Graphics, this)) return;
            base.OnPaintBackground(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _press = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _press = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { _press = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int ins = _press ? Ui.Px(2) : Ui.Px(1);
            Rectangle r = new Rectangle(ins, ins, Math.Max(4, Width - ins * 2 - 1), Math.Max(4, Height - ins * 2 - 1));
            using (GraphicsPath gp = Ui.Pill(r))
            {
                if (Primary)
                {
                    Color c1 = _hover ? Ui.H("#45AAFF") : Ui.H("#2D9AFF");
                    Color c2 = _hover ? Ui.H("#0B79F8") : Ui.H("#006CEE");
                    using (LinearGradientBrush br = new LinearGradientBrush(new Point(r.X, r.Y), new Point(r.X, r.Bottom), c1, c2))
                        g.FillPath(br, gp);
                    using (Pen pen = new Pen(Ui.Alpha(Color.White, 0.45f), 1f))
                        g.DrawPath(pen, gp);
                }
                else
                {
                    Color c1 = Ui.Dark ? Ui.Alpha(Color.White, _hover ? 0.22f : 0.14f) : Ui.Alpha(Color.White, _hover ? 0.80f : 0.56f);
                    Color c2 = Ui.Dark ? Ui.Alpha(Color.White, _hover ? 0.10f : 0.05f) : Ui.Alpha(Color.White, _hover ? 0.48f : 0.28f);
                    using (LinearGradientBrush br = new LinearGradientBrush(new Point(r.X, r.Y), new Point(r.X, r.Bottom), c1, c2))
                        g.FillPath(br, gp);
                    using (Pen pen = new Pen(Ui.Alpha(Color.White, Ui.Dark ? 0.28f : 0.88f), 1f))
                        g.DrawPath(pen, gp);
                }
            }
            TextRenderer.DrawText(g, Text, Primary ? Ui.FBodyBold : Ui.FBody, r,
                Primary ? Color.White : Ui.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    internal static class InstallerCore
    {
        public const string AppExeName = "快捷启动器.exe";
        public const string UninstallExeName = "卸载快捷启动器.exe";
        public const string ReadmeName = "使用说明.txt";
        public const string RegKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\QuickLauncher";
        public const string Version = "3.0.0";

        public static string DefaultInstallDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickLauncher");
        }

        public static bool ExtractResource(string resName, string outPath)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
            {
                if (s == null) return false;
                using (FileStream fs = File.Create(outPath))
                {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) fs.Write(buf, 0, n);
                }
                return true;
            }
        }

        public static void StopRunningExe(string targetExe)
        {
            string full;
            try { full = Path.GetFullPath(targetExe); } catch { return; }
            string procName = Path.GetFileNameWithoutExtension(full);
            try
            {
                foreach (Process p in Process.GetProcessesByName(procName))
                {
                    using (p)
                    {
                        try
                        {
                            string mod = Path.GetFullPath(p.MainModule.FileName);
                            if (string.Equals(mod, full, StringComparison.OrdinalIgnoreCase))
                            {
                                try { p.CloseMainWindow(); p.WaitForExit(1200); } catch { }
                                if (!p.HasExited) { try { p.Kill(); p.WaitForExit(1500); } catch { } }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        public static void CreateShortcut(string lnkPath, string target, string args, string workDir, string desc)
        {
            object sh = null, lk = null;
            try
            {
                string dir = Path.GetDirectoryName(lnkPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return;
                sh = Activator.CreateInstance(t);
                lk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnkPath });
                Type lt = lk.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lk, new object[] { target });
                if (!string.IsNullOrEmpty(args))
                    lt.InvokeMember("Arguments", BindingFlags.SetProperty, null, lk, new object[] { args });
                if (!string.IsNullOrEmpty(workDir))
                    lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lk, new object[] { workDir });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lk, new object[] { target + ",0" });
                if (!string.IsNullOrEmpty(desc))
                    lt.InvokeMember("Description", BindingFlags.SetProperty, null, lk, new object[] { desc });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lk, null);
            }
            finally
            {
                if (lk != null) { try { Marshal.ReleaseComObject(lk); } catch { } }
                if (sh != null) { try { Marshal.ReleaseComObject(sh); } catch { } }
            }
        }

        public static string Install(string targetDir, bool desktopLnk, bool startMenuLnk, bool autoStart, bool registerUninstall)
        {
            if (string.IsNullOrEmpty(targetDir)) return "安装目录不能为空";
            string fullDir = Path.GetFullPath(targetDir.Trim());
            Directory.CreateDirectory(fullDir);
            Directory.CreateDirectory(Path.Combine(fullDir, "快捷方式"));

            string appExe = Path.Combine(fullDir, AppExeName);
            StopRunningExe(appExe);
            Thread.Sleep(150);

            if (!ExtractResource("QuickLaunch.AppExe", appExe))
                return "安装包内部资源缺失（QuickLaunch.AppExe）";

            ExtractResource("QuickLaunch.ReadmeTxt", Path.Combine(fullDir, ReadmeName));

            // 复制自身为卸载程序
            string uninstExe = Path.Combine(fullDir, UninstallExeName);
            string selfExe = Path.GetFullPath(Application.ExecutablePath);
            if (!string.Equals(selfExe, uninstExe, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Copy(selfExe, uninstExe, true); } catch { }
            }

            if (desktopLnk)
            {
                string desk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "快捷启动器.lnk");
                CreateShortcut(desk, appExe, "", fullDir, "快捷启动器 · 一键整合与快速启动应用");
            }

            if (startMenuLnk)
            {
                string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "快捷启动器");
                CreateShortcut(Path.Combine(smDir, "快捷启动器.lnk"), appExe, "", fullDir, "快捷启动器");
                if (File.Exists(uninstExe))
                    CreateShortcut(Path.Combine(smDir, "卸载快捷启动器.lnk"), uninstExe, "--uninstall \"" + fullDir + "\"", fullDir, "卸载快捷启动器");
            }

            if (autoStart)
            {
                string startup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "快捷启动器.lnk");
                CreateShortcut(startup, appExe, "--hidden", fullDir, "快捷启动器（开机静默驻留托盘）");
            }

            if (registerUninstall)
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKeyPath))
                    {
                        if (k != null)
                        {
                            long kb = 0;
                            try { kb = Math.Max(300, (new FileInfo(appExe).Length + 1023) / 1024); } catch { kb = 500; }
                            k.SetValue("DisplayName", "快捷启动器 (QuickLauncher)");
                            k.SetValue("DisplayVersion", Version);
                            k.SetValue("Publisher", "QuickLauncher");
                            k.SetValue("InstallLocation", fullDir);
                            k.SetValue("DisplayIcon", appExe + ",0");
                            k.SetValue("UninstallString", "\"" + uninstExe + "\" --uninstall \"" + fullDir + "\"");
                            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                            k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        public static void Uninstall(string installDir, bool removeUserData, bool removeRegistry)
        {
            string fullDir = Path.GetFullPath(installDir);
            string appExe = Path.Combine(fullDir, AppExeName);
            StopRunningExe(appExe);
            Thread.Sleep(200);

            TryDelFile(appExe);
            TryDelFile(Path.Combine(fullDir, ReadmeName));
            if (removeUserData)
            {
                TryDelFile(Path.Combine(fullDir, "快捷启动器.ini"));
                TryDelFile(Path.Combine(fullDir, "快捷启动器.库.txt"));
                TryDelFile(Path.Combine(fullDir, "快捷启动器.别名.txt"));
                string scDir = Path.Combine(fullDir, "快捷方式");
                try { if (Directory.Exists(scDir)) Directory.Delete(scDir, true); } catch { }
            }

            TryDelFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "快捷启动器.lnk"));
            TryDelFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "快捷启动器.lnk"));
            string smDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "快捷启动器");
            try { if (Directory.Exists(smDir)) Directory.Delete(smDir, true); } catch { }
            TryDelFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "快捷启动器.lnk"));

            if (removeRegistry)
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(RegKeyPath, false); } catch { }
            }

            // 延时自删卸载程序及空目录
            string selfExe = Path.GetFullPath(Application.ExecutablePath);
            string uninstExe = Path.Combine(fullDir, UninstallExeName);
            if (string.Equals(selfExe, uninstExe, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string cmd = "/c ping 127.0.0.1 -n 2 >nul & del /f /q \"" + selfExe + "\" & rd \"" + fullDir + "\" 2>nul";
                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", cmd);
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                    psi.CreateNoWindow = true;
                    Process.Start(psi);
                }
                catch { }
            }
            else
            {
                TryDelFile(uninstExe);
                try { if (Directory.Exists(fullDir) && Directory.GetFileSystemEntries(fullDir).Length == 0) Directory.Delete(fullDir); } catch { }
            }
        }

        private static void TryDelFile(string p)
        {
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
    }

    internal sealed class SetupForm : Form
    {
        private Bitmap _bgBmp;
        private Image _iconBmp;
        private TextBox _pathBox;
        private GlassToggle _tgDesktop, _tgStartMenu, _tgAutoStart, _tgLaunchNow;
        private GlassBtn _btnBrowse, _btnCancel, _btnInstall;
        private string _status = "安装到用户目录，无需管理员权限，支持在 Windows 应用列表中随时卸载。";
        private Color _statusColor;
        private bool _installed;

        private Rectangle _c1, _c2;

        public SetupForm()
        {
            Text = "安装 快捷启动器";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ui.Px(520), Ui.Px(464));
            Font = Ui.FBody;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            _statusColor = Ui.TextMuted;

            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (Icon != null) _iconBmp = Icon.ToBitmap();
            }
            catch { }

            int pad = Ui.Px(24);
            int w = ClientSize.Width - pad * 2;
            _c1 = new Rectangle(pad, Ui.Px(94), w, Ui.Px(86));
            _c2 = new Rectangle(pad, _c1.Bottom + Ui.Px(18), w, Ui.Px(160));

            BuildBackground();

            // 路径输入框（无边框嵌入液态玻璃圆角胶囊）+ 浏览按钮
            int bw = Ui.Px(74);
            _pathBox = new TextBox();
            _pathBox.BorderStyle = BorderStyle.None;
            _pathBox.Font = Ui.FSub;
            _pathBox.BackColor = Ui.Dark ? Ui.H("#182133") : Ui.H("#F6FAFF");
            _pathBox.ForeColor = Ui.TextPrimary;
            _pathBox.Text = InstallerCore.DefaultInstallDir();
            _pathBox.TabStop = false;
            _pathBox.SetBounds(_c1.X + Ui.Px(24), _c1.Y + Ui.Px(45), _c1.Width - Ui.Px(48) - bw - Ui.Px(10), Ui.Px(20));
            Controls.Add(_pathBox);

            _btnBrowse = new GlassBtn("浏览…", false);
            _btnBrowse.PaintBg = SliceBg;
            _btnBrowse.SetBounds(_c1.Right - Ui.Px(14) - bw, _c1.Y + Ui.Px(38), bw, Ui.Px(32));
            _btnBrowse.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = "选择快捷启动器安装目录";
                    if (Directory.Exists(_pathBox.Text.Trim())) d.SelectedPath = _pathBox.Text.Trim();
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        string p = d.SelectedPath;
                        if (!p.EndsWith("QuickLauncher", StringComparison.OrdinalIgnoreCase) &&
                            !p.EndsWith("快捷启动器", StringComparison.OrdinalIgnoreCase))
                            p = Path.Combine(p, "QuickLauncher");
                        _pathBox.Text = p;
                    }
                }
            };
            Controls.Add(_btnBrowse);

            int tx = _c2.X + Ui.Px(14);
            int tw = _c2.Width - Ui.Px(28);
            int rh = Ui.Px(38);
            _tgDesktop = AddToggle("创建桌面快捷方式", true, tx, _c2.Y + Ui.Px(4), tw, rh);
            _tgStartMenu = AddToggle("创建开始菜单快捷方式与卸载入口", true, tx, _c2.Y + Ui.Px(4) + rh, tw, rh);
            _tgAutoStart = AddToggle("开机自动启动（静默进托盘）", false, tx, _c2.Y + Ui.Px(4) + rh * 2, tw, rh);
            _tgLaunchNow = AddToggle("安装完成后立即启动", true, tx, _c2.Y + Ui.Px(4) + rh * 3, tw, rh);

            int by = ClientSize.Height - Ui.Px(52);
            _btnCancel = new GlassBtn("取消", false);
            _btnCancel.PaintBg = SliceBg;
            _btnCancel.SetBounds(ClientSize.Width - pad - Ui.Px(116) - Ui.Px(10) - Ui.Px(84), by, Ui.Px(84), Ui.Px(36));
            _btnCancel.Click += delegate { Close(); };
            Controls.Add(_btnCancel);

            _btnInstall = new GlassBtn("立即安装", true);
            _btnInstall.PaintBg = SliceBg;
            _btnInstall.SetBounds(ClientSize.Width - pad - Ui.Px(116), by, Ui.Px(116), Ui.Px(36));
            _btnInstall.Click += delegate { DoInstall(); };
            Controls.Add(_btnInstall);
            ActiveControl = _btnInstall;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            _pathBox.SelectionStart = _pathBox.TextLength;
            _pathBox.SelectionLength = 0;
            ActiveControl = _btnInstall;
        }

        private GlassToggle AddToggle(string text, bool val, int x, int y, int w, int h)
        {
            GlassToggle t = new GlassToggle(text, val);
            t.PaintBg = SliceBg;
            t.SetBounds(x, y, w, h);
            Controls.Add(t);
            return t;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dk = Ui.Dark ? 1 : 0;
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dk, sizeof(int));
                int cp = Native.DWMWCP_ROUND;
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref cp, sizeof(int));
                int bt = Native.DWMSBT_TRANSIENTWINDOW;
                Native.DwmSetWindowAttribute(Handle, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref bt, sizeof(int));
            }
            catch { }
        }

        private void BuildBackground()
        {
            if (_bgBmp != null) _bgBmp.Dispose();
            Bitmap bmp = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Ui.PaintBackdrop(g, ClientSize.Width, ClientSize.Height);
                Ui.PaintGlassCard(g, _c1, Ui.Px(14));
                Ui.PaintGlassCard(g, _c2, Ui.Px(14));

                // 路径输入框的液态玻璃圆角胶囊外壳
                int bw = Ui.Px(74);
                Rectangle pr = new Rectangle(_c1.X + Ui.Px(14), _c1.Y + Ui.Px(38), _c1.Width - Ui.Px(28) - bw - Ui.Px(10), Ui.Px(32));
                using (GraphicsPath pp = Ui.Squircle(pr, Ui.Px(9)))
                using (SolidBrush pb = new SolidBrush(Ui.Dark ? Ui.H("#182133") : Ui.H("#F6FAFF")))
                using (Pen ppen = new Pen(Ui.Alpha(Ui.Dark ? Color.White : Ui.H("#102038"), Ui.Dark ? 0.16f : 0.14f), 1f))
                {
                    g.FillPath(pb, pp);
                    g.DrawPath(ppen, pp);
                }

                // 卡片行分隔线
                int rh = Ui.Px(38);
                Color lineC = Ui.Alpha(Ui.Dark ? Color.White : Color.White, Ui.Dark ? 0.12f : 0.65f);
                using (Pen pen = new Pen(lineC, 1f))
                {
                    for (int i = 1; i <= 3; i++)
                        g.DrawLine(pen, _c2.X + Ui.Px(14), _c2.Y + Ui.Px(4) + rh * i, _c2.Right - Ui.Px(14), _c2.Y + Ui.Px(4) + rh * i);
                }
            }
            _bgBmp = bmp;
        }

        private bool SliceBg(Graphics g, Control c)
        {
            if (_bgBmp == null) return false;
            g.DrawImageUnscaled(_bgBmp, -c.Left, -c.Top);
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (_bgBmp != null) g.DrawImageUnscaled(_bgBmp, 0, 0);

            int pad = Ui.Px(24);
            int isz = Ui.Px(48);
            Rectangle ir = new Rectangle(pad, Ui.Px(22), isz, isz);
            if (_iconBmp != null)
            {
                using (GraphicsPath sq = Ui.Squircle(ir, Ui.Px(12)))
                using (TextureBrush tb = new TextureBrush(_iconBmp, WrapMode.Clamp))
                {
                    tb.TranslateTransform(ir.X, ir.Y);
                    tb.ScaleTransform(ir.Width / (float)_iconBmp.Width, ir.Height / (float)_iconBmp.Height);
                    g.FillPath(tb, sq);
                }
            }

            TextRenderer.DrawText(g, "快捷启动器", Ui.FTitle,
                new Rectangle(ir.Right + Ui.Px(14), Ui.Px(20), ClientSize.Width - ir.Right - pad, Ui.Px(30)),
                Ui.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "版本 " + InstallerCore.Version + " · Apple 液态玻璃风格快捷方式整合面板", Ui.FSub,
                new Rectangle(ir.Right + Ui.Px(14), Ui.Px(50), ClientSize.Width - ir.Right - pad, Ui.Px(20)),
                Ui.TextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

            TextRenderer.DrawText(g, "安装位置", Ui.FCap,
                new Rectangle(_c1.X + Ui.Px(14), _c1.Y + Ui.Px(11), _c1.Width - Ui.Px(28), Ui.Px(20)),
                Ui.AccentText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

            TextRenderer.DrawText(g, _status, Ui.FCap,
                new Rectangle(pad, _c2.Bottom + Ui.Px(14), ClientSize.Width - pad * 2, Ui.Px(22)),
                _statusColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        private void DoInstall()
        {
            if (_installed) { Close(); return; }
            string dir = _pathBox.Text.Trim();
            _btnInstall.Enabled = false;
            _status = "正在安装，请稍候…";
            _statusColor = Ui.AccentText;
            Invalidate();
            Application.DoEvents();

            try
            {
                string err = InstallerCore.Install(dir, _tgDesktop.Checked, _tgStartMenu.Checked, _tgAutoStart.Checked, true);
                if (err != null)
                {
                    _status = "安装失败：" + err;
                    _statusColor = Ui.Danger;
                    _btnInstall.Enabled = true;
                    Invalidate();
                    return;
                }
                _installed = true;
                _status = "安装完成！已部署到 " + Path.GetFullPath(dir);
                _statusColor = Ui.Success;
                _btnInstall.Text = "完成";
                _btnInstall.Enabled = true;
                _btnCancel.Visible = false;
                Invalidate();

                if (_tgLaunchNow.Checked)
                {
                    string exe = Path.Combine(Path.GetFullPath(dir), InstallerCore.AppExeName);
                    try { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = Path.GetFullPath(dir), UseShellExecute = true }); }
                    catch { }
                    Close();
                }
            }
            catch (Exception ex)
            {
                _status = "安装失败：" + ex.Message;
                _statusColor = Ui.Danger;
                _btnInstall.Enabled = true;
                Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_bgBmp != null) { _bgBmp.Dispose(); _bgBmp = null; }
                if (_iconBmp != null) { _iconBmp.Dispose(); _iconBmp = null; }
            }
            base.Dispose(disposing);
        }
    }

    internal static class SetupProgram
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try { Native.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 静默安装测试参数：--silent-install "<dir>" [--no-shortcuts] [--no-reg]
            string silentDir = null;
            bool noShortcuts = false, noReg = false;
            string uninstallDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--uninstall")
                {
                    uninstallDir = (i + 1 < args.Length) ? args[++i] : Path.GetDirectoryName(Application.ExecutablePath);
                }
                else if (args[i] == "--silent-install" && i + 1 < args.Length)
                {
                    silentDir = args[++i];
                }
                else if (args[i] == "--no-shortcuts") noShortcuts = true;
                else if (args[i] == "--no-reg") noReg = true;
            }

            if (silentDir != null)
            {
                string err = InstallerCore.Install(silentDir, !noShortcuts, !noShortcuts, false, !noReg);
                return err == null ? 0 : 1;
            }

            if (uninstallDir != null)
            {
                DialogResult r = MessageBox.Show(
                    "确定要卸载「快捷启动器」吗？\r\n\r\n" +
                    "• 点「是」：仅卸载程序与快捷方式，保留你的个人配置与已整理的快捷方式文件夹。\r\n" +
                    "• 点「否」：彻底卸载并一并清除配置、收藏库及程序目录内的快捷方式。\r\n" +
                    "• 点「取消」：不执行卸载。",
                    "卸载 快捷启动器",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return 0;
                bool wipeData = (r == DialogResult.No);
                InstallerCore.Uninstall(uninstallDir, wipeData, true);
                MessageBox.Show("快捷启动器已卸载完成。", "卸载 快捷启动器", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            Ui.Init();
            Application.Run(new SetupForm());
            return 0;
        }
    }
}
