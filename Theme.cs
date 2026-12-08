// ============================================================================
//  Theme.cs —— 设计 Token 层（Phase 1）
//  Plan 要求：颜色 Token 化、组件层禁止字面量；OKLCH 定义、sRGB 落地。
//  这里的十六进制值由 tools/oklch-tokens.ps1 从 Plan 的 OKLCH 精确换算而来
//  （OKLCH -> OKLab -> linear sRGB -> sRGB，含 gamut 钳制）。
//  两处按"对比度优先"对 Plan 原文做了修正，均在注释里标注。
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
    internal enum Appearance { Auto = 0, Light = 1, Dark = 2 }

    // ------------------------------------------------ 玻璃材质 Token（统一管理）---
    // 所有透明度、阴影强度都从这里取，控件里不允许再写死 alpha。
    internal sealed class GlassTok
    {
        public float BarAlpha;        // 顶部工具栏 / 底部状态栏
        public float CardAlpha;       // 快捷方式格子表面
        public float PopupAlpha;      // 设置浮层 / 弹出面板
        public float BorderAlpha;     // 玻璃细边框
        public float HighlightAlpha;  // 顶部内高光（模拟玻璃边缘）
        public float ShadowAlpha;     // 阴影强度
        public int ShadowLevel;       // 0 无 / 1 卡片 / 2 浮层
        public bool Opaque;           // 降级：完全纯色
    }

    internal static class GlassCaps
    {
        public static bool Composition;       // DWM 合成是否开启
        public static bool HighContrast;      // 高对比度
        public static bool RemoteSession;     // 远程桌面
        public static bool MaterialOk;        // 是否成功启用系统材质
        public static string Material = "solid";   // mica / acrylic / solid
        public static int Build;
    }

    // ---------------------------------------------------------------- 调色板 ---
    internal sealed class Palette
    {
        public bool IsDark;

        // 文字
        public Color TextPrimary, TextSecondary, TextMuted, TextDisabled;
        // 面积
        public Color CanvasBg, Surface, Sunken, Pressed;
        // 线
        public Color Divider, Stroke, StrokeStrong;
        // 强调
        public Color Accent, AccentHover, AccentPress, AccentTint, AccentSoft, AccentRing, AccentText, OnAccent;
        // 语义
        public Color Danger, Warning, Success, Info;
        // 其它
        public Color FocusRing, TrackEmpty, ShadowBase;
    }

    // -------------------------------------------------------------- Token 集 ---
    internal static class Tok
    {
        // Plan §1.1 的 OKLCH 值换算结果（sRGB 十六进制为主，OKLCH 记在注释里）
        // neutral-950 oklch(13% .005 255) = #060709
        // neutral-900 oklch(18% .006 255) = #101214
        // neutral-700 oklch(38% .008 255) = #404347
        // neutral-500 oklch(56% .008 255) = #717579
        // neutral-300 oklch(78% .006 255) = #B5B8BB
        // neutral-200 oklch(88% .005 255) = #D5D8DB
        // neutral-100 oklch(94% .004 255) = #E9EBEE
        // neutral-050 oklch(97% .003 255) = #F4F5F7
        // neutral-020 oklch(99% .002 255) = #FBFCFD
        // accent-700 oklch(45% .19 255)  = #004EBA   （Plan 未定义；为满足"强调文字 4.5:1"新增）
        // accent-600 oklch(52% .21 255)  = #0062DD   （主按钮底色：白字 5.54:1）
        // accent-550 oklch(56% .215 255) = #006EED   （主按钮 hover：白字 4.72:1）
        // accent-500 oklch(60% .22 255)  = #007BFE   （Plan 原值：焦点环/选中环；作文字仅 3.88:1，故不承载文字）
        // accent-400 oklch(68% .20 255)  = #2C97FF
        // accent-200 oklch(84% .12 255)  = #94CEFF
        // accent-100 oklch(93% .07 255)  = #C9EBFF
        // danger  oklch(55% .22 28) = #D40E14 / warning oklch(70% .18 70) = #E38500
        // success oklch(62% .18 155) = #00A452 / info oklch(65% .12 220) = #009FC1

        private static readonly Color N950 = H("#060709");
        private static readonly Color N900 = H("#101214");
        private static readonly Color N700 = H("#404347");
        private static readonly Color N500 = H("#717579");
        private static readonly Color N400 = H("#95989D");
        private static readonly Color N300 = H("#B5B8BB");
        private static readonly Color N200 = H("#D5D8DB");
        private static readonly Color N100 = H("#E9EBEE");
        private static readonly Color N050 = H("#F4F5F7");
        private static readonly Color N020 = H("#FBFCFD");

        private static readonly Color A700 = H("#004EBA");
        private static readonly Color A600 = H("#0062DD");
        private static readonly Color A550 = H("#006EED");
        private static readonly Color A500 = H("#007BFE");
        private static readonly Color A400 = H("#2C97FF");
        private static readonly Color A200 = H("#94CEFF");
        private static readonly Color A100 = H("#C9EBFF");

        private static readonly Color DangerC = H("#D40E14");
        private static readonly Color WarningC = H("#E38500");
        private static readonly Color SuccessC = H("#00A452");
        private static readonly Color InfoC = H("#009FC1");

        // 深色独立 Token 集（Plan §1.1）
        private static readonly Color DBase = H("#08090B");
        private static readonly Color DRaised = H("#111315");
        private static readonly Color DOverlay = H("#1A1C1F");
        private static readonly Color DBorder = H("#2B2E32");
        private static readonly Color DText = H("#E9EBED");
        // 深色强调：chroma -15%、L +8%（Plan 要求），主按钮用偏暗一档以满足白字 AA
        private static readonly Color DAccent = H("#0F73DA");
        private static readonly Color DAccentHover = H("#1F86F2");
        private static readonly Color DAccentPress = H("#0B5FB3");
        private static readonly Color DAccentRing = H("#2D8EFD");
        private static readonly Color DAccentTint = H("#132946");
        private static readonly Color DAccentSoft = H("#10243F");

        // ------------------------------------------------------------ 间距/圆角 ---
        // 4pt 基准，Plan §1.3
        public const int S4 = 4, S8 = 8, S12 = 12, S16 = 16, S24 = 24, S32 = 32, S48 = 48;
        // 圆角三档，Plan §1.3
        public const int RSmall = 4, RMedium = 8, RLarge = 12;
        // 动效时长，Plan §3
        public const int DurHover = 160, DurPress = 80, DurRelease = 200, DurPanel = 200, DurFast = 120;

        // ------------------------------------------------------------ 运行时状态 ---
        public static Palette P;
        public static GlassTok G;
        public static bool GlassOk = true;     // 由能力检测决定：false 时全部走不透明降级
        public static float Dpi = 1f;
        public static Font FDisplay, FHeadingL, FHeadingM, FBody, FBodyStrong, FCaption, FMicro;
        public static Font FIcon;              // Segoe MDL2 Assets：图标按钮与徽标符号
        public static string FamilyName = "Segoe UI";

        public static int Px(int logical) { return (int)Math.Round(logical * Dpi); }
        public static float Pf(float logical) { return logical * Dpi; }

        public static void Init(float dpi, Appearance app)
        {
            Dpi = dpi;
            BuildFonts();
            Use(app);
        }

        public static bool SystemPrefersDark()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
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

        public static bool IsDarkEffective(Appearance app)
        {
            if (app == Appearance.Dark) return true;
            if (app == Appearance.Light) return false;
            return SystemPrefersDark();
        }

        public static void Use(Appearance app)
        {
            bool dark = IsDarkEffective(app);
            P = dark ? MakeDark() : MakeLight();
            G = MakeGlass(P.IsDark);
            ClearShadowCache();
            ClearBackdropCache();
        }

        private static GlassTok MakeGlass(bool dark)
        {
            GlassTok g = new GlassTok();
            if (!GlassOk)
            {
                // 降级：纯色 + 细边框 + 无阴影/无高光
                g.BarAlpha = 1f; g.CardAlpha = 1f; g.PopupAlpha = 1f;
                g.BorderAlpha = 0.55f; g.HighlightAlpha = 0f;
                g.ShadowAlpha = 0f; g.ShadowLevel = 0; g.Opaque = true;
                return g;
            }
            g.Opaque = false;
            if (dark)
            {
                // 高通透深色液态玻璃
                g.BarAlpha = 0.14f; g.CardAlpha = 0.11f; g.PopupAlpha = 0.88f;
                g.BorderAlpha = 0.24f; g.HighlightAlpha = 0.30f;
                g.ShadowAlpha = 0.90f; g.ShadowLevel = 1;
            }
            else
            {
                // 高通透浅色水晶玻璃
                g.BarAlpha = 0.44f; g.CardAlpha = 0.38f; g.PopupAlpha = 0.88f;
                g.BorderAlpha = 0.78f; g.HighlightAlpha = 0.88f;
                g.ShadowAlpha = 0.55f; g.ShadowLevel = 1;
            }
            return g;
        }

        private static Palette MakeLight()
        {
            Palette p = new Palette();
            p.IsDark = false;
            p.TextPrimary = N900;
            p.TextSecondary = N700;
            p.TextMuted = N500;
            p.TextDisabled = N300;
            p.CanvasBg = N050;
            p.Surface = N020;
            p.Sunken = N100;
            p.Pressed = N200;
            p.Divider = N200;
            p.Stroke = N300;
            p.StrokeStrong = H("#8A8D92");     // 交互描边（≥3:1）
            p.Accent = A600;                   // 按钮底色（白字 5.54:1）
            p.AccentHover = A550;              // 5.72→4.72:1
            p.AccentPress = H("#0052BB");
            p.AccentTint = A100;               // 选中格子底
            p.AccentSoft = H("#E4F2FF");
            p.AccentRing = A500;               // 焦点环 / 选中描边
            p.AccentText = A700;               // 强调文字（6.01:1）
            p.OnAccent = H("#F5F9FF");         // 近白（不用纯白，Plan 拒绝项）
            p.Danger = DangerC;
            p.Warning = WarningC;
            p.Success = SuccessC;
            p.Info = InfoC;
            p.FocusRing = Color.FromArgb(56, A500);
            p.TrackEmpty = N200;
            p.ShadowBase = H("#060709");
            return p;
        }

        private static Palette MakeDark()
        {
            Palette p = new Palette();
            p.IsDark = true;
            p.TextPrimary = DText;
            p.TextSecondary = H("#B9BDC2");
            p.TextMuted = H("#8A8E93");
            p.TextDisabled = H("#5A5E64");
            p.CanvasBg = DBase;
            p.Surface = DRaised;
            p.Sunken = DOverlay;
            p.Pressed = DBorder;
            p.Divider = DBorder;
            p.Stroke = H("#33373C");
            p.StrokeStrong = H("#60656B");     // 深色下交互描边（≥3:1）
            p.Accent = DAccent;
            p.AccentHover = DAccentHover;
            p.AccentPress = DAccentPress;
            p.AccentTint = DAccentTint;
            p.AccentSoft = DAccentSoft;
            p.AccentRing = DAccentRing;
            p.AccentText = H("#7FB6FF");
            p.OnAccent = H("#F2F7FF");
            p.Danger = H("#E8545A");
            p.Warning = H("#F0A63C");
            p.Success = H("#35C77E");
            p.Info = H("#3CBEDD");
            p.FocusRing = Color.FromArgb(64, DAccentRing);
            p.TrackEmpty = H("#33373C");
            p.ShadowBase = H("#000206");
            return p;
        }

        // ---------------------------------------------------------------- 字体 ---
        // Plan §1.2：Segoe UI Variable -> Segoe UI -> 系统 sans-serif；不引入第三方字体
        private static void BuildFonts()
        {
            DisposeFonts();
            FamilyName = PickFamily();
            FDisplay = F(28F, FontStyle.Regular);       // display 28px / lh36
            FHeadingL = F(22F, FontStyle.Bold);         // heading-l 22px / lh30
            FHeadingM = F(17F, FontStyle.Bold);         // heading-m 17px / lh24
            FBody = F(14F, FontStyle.Regular);          // body 14px / lh22
            FBodyStrong = F(14F, FontStyle.Bold);       // body 强调词
            FCaption = F(12F, FontStyle.Regular);       // caption 12px / lh18
            FMicro = F(11F, FontStyle.Regular);         // micro 11px / lh16
            FIcon = IconFont(14F);
        }

        public static void DisposeFonts()
        {
            Font[] list = { FDisplay, FHeadingL, FHeadingM, FBody, FBodyStrong, FCaption, FMicro, FIcon };
            foreach (Font f in list) { if (f != null) { try { f.Dispose(); } catch { } } }
            FDisplay = FHeadingL = FHeadingM = FBody = FBodyStrong = FCaption = FMicro = FIcon = null;
        }

        // 图标字体（优先 Win11 Segoe Fluent Icons，其次 Segoe MDL2 Assets）；缺失时退回主字体
        public static string IconFamilyName = "Segoe MDL2 Assets";

        private static Font IconFont(float px)
        {
            string[] prefer = { "Segoe Fluent Icons", "Segoe MDL2 Assets" };
            foreach (string want in prefer)
            {
                try
                {
                    using (FontFamily ff = new FontFamily(want))
                    {
                        IconFamilyName = ff.Name;
                        return new Font(ff.Name, px * 72F / 96F, FontStyle.Regular, GraphicsUnit.Point);
                    }
                }
                catch { }
            }
            return F(px, FontStyle.Regular);
        }

        private static Font F(float px, FontStyle style)
        {
            // CSS px -> pt：px * 72 / 96；WinForms 按系统 DPI 渲染，这里不再乘缩放系数
            return new Font(FamilyName, px * 72F / 96F, style, GraphicsUnit.Point);
        }

        private static string PickFamily()
        {
            string[] prefer = { "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI" };
            foreach (string want in prefer)
            {
                try
                {
                    using (FontFamily ff = new FontFamily(want))
                        return ff.Name;
                }
                catch { }
            }
            try { return SystemFonts.MessageBoxFont.FontFamily.Name; } catch { }
            return "Segoe UI";
        }

        // ---------------------------------------------------------------- 阴影 ---
        // Plan §1.4：level-0 无阴影 / level-1 0 1px 3px 8% + 1px 5% 描边
        //              level-2 0 4px 12px 12% / level-3 0 12px 32px 18%
        private static readonly Dictionary<string, Bitmap> _shadowCache = new Dictionary<string, Bitmap>();
        private const int MaxShadowCache = 64;

        public static void ClearShadowCache()
        {
            foreach (Bitmap b in _shadowCache.Values) { try { b.Dispose(); } catch { } }
            _shadowCache.Clear();
            ClearBackdropCache();
            LiquidLens.ClearIconCache();
        }

        // -------------------------------------------------------- 氛围玻璃底图 ---
        // 按尺寸缓存（主窗体与设置窗各自独立缓存，互不覆盖），所有子控件按坐标切片绘制
        private static readonly Dictionary<string, Bitmap> _backdropMap = new Dictionary<string, Bitmap>();

        // 自定义背景配置（0=默认液态渐变 / 1=自定义颜色 / 2=自定义图片）
        public static int BgMode = 0;
        public static string BgColorHex = "#1B2E4B";
        public static Color BgColorValue = Color.FromArgb(27, 46, 75);
        public static string BgImagePath = "";
        public static bool BgBlur = false;
        public static int BgBlurLevel = 1; // 0=柔和 1=标准 2=浓雾

        private static string _loadedImagePath = "";
        private static Bitmap _loadedImage;

        public static Color ParseHexColor(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex)) return fallback;
            string s = hex.Trim();
            if (!s.StartsWith("#")) s = "#" + s;
            try
            {
                Color c = ColorTranslator.FromHtml(s);
                return Color.FromArgb(255, c.R, c.G, c.B);
            }
            catch { return fallback; }
        }

        public static string FormatHexColor(Color c)
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
        }

        public static Bitmap CurrentBgImage
        {
            get { EnsureBgImageLoaded(); return _loadedImage; }
        }

        public static void SetBackdrop(int mode, string colorHex, string imagePath, bool blur, int blurLevel)
        {
            int nm = mode < 0 ? 0 : (mode > 2 ? 2 : mode);
            Color nc = ParseHexColor(colorHex, Color.FromArgb(27, 46, 75));
            string nh = FormatHexColor(nc);
            string np = (imagePath ?? "").Trim();
            int nl = blurLevel < 0 ? 0 : (blurLevel > 2 ? 2 : blurLevel);

            bool imgChanged = !string.Equals(np, BgImagePath, StringComparison.OrdinalIgnoreCase);
            bool anyChanged = nm != BgMode || !string.Equals(nh, BgColorHex, StringComparison.OrdinalIgnoreCase)
                || imgChanged || blur != BgBlur || nl != BgBlurLevel;

            BgMode = nm;
            BgColorHex = nh;
            BgColorValue = nc;
            BgImagePath = np;
            BgBlur = blur;
            BgBlurLevel = nl;

            if (imgChanged)
            {
                DisposeLoadedBgImage();
                _loadedImagePath = "";
            }
            if (anyChanged) ClearBackdropCache();
        }

        private static void DisposeLoadedBgImage()
        {
            if (_loadedImage != null)
            {
                try { _loadedImage.Dispose(); } catch { }
                _loadedImage = null;
            }
        }

        private static void EnsureBgImageLoaded()
        {
            string p = BgImagePath;
            if (string.IsNullOrEmpty(p))
            {
                DisposeLoadedBgImage();
                _loadedImagePath = "";
                return;
            }
            string resolved = p;
            try
            {
                if (!Path.IsPathRooted(resolved))
                    resolved = Path.GetFullPath(Path.Combine(Config.ExeDir, resolved));
            }
            catch { }

            if (string.Equals(_loadedImagePath, resolved, StringComparison.OrdinalIgnoreCase) && _loadedImage != null)
                return;

            DisposeLoadedBgImage();
            _loadedImagePath = resolved;
            if (!File.Exists(resolved)) return;

            try
            {
                // 通过内存流读取并克隆为独立位图，不占用磁盘文件句柄
                byte[] raw = File.ReadAllBytes(resolved);
                using (MemoryStream ms = new MemoryStream(raw))
                using (Image img = Image.FromStream(ms, true, true))
                {
                    int sw = img.Width, sh = img.Height;
                    if (sw <= 0 || sh <= 0) return;
                    int maxSide = 2560;
                    int dw = sw, dh = sh;
                    if (sw > maxSide || sh > maxSide)
                    {
                        double ratio = Math.Min(maxSide / (double)sw, maxSide / (double)sh);
                        dw = Math.Max(1, (int)Math.Round(sw * ratio));
                        dh = Math.Max(1, (int)Math.Round(sh * ratio));
                    }
                    Bitmap copy = new Bitmap(dw, dh, PixelFormat.Format32bppRgb);
                    using (Graphics g = Graphics.FromImage(copy))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(img, new Rectangle(0, 0, dw, dh));
                    }
                    _loadedImage = copy;
                }
            }
            catch
            {
                DisposeLoadedBgImage();
            }
        }

        public static void ClearBackdropCache()
        {
            foreach (Bitmap b in _backdropMap.Values) { try { b.Dispose(); } catch { } }
            _backdropMap.Clear();
        }

        public static Bitmap EnsureBackdrop(int w, int h)
        {
            if (w <= 0 || h <= 0) return null;
            string key = w + "|" + h + "|" + (P.IsDark ? 1 : 0) + "|" + (GlassOk ? 1 : 0)
                + "|" + BgMode + "|" + BgColorHex + "|" + (BgBlur ? 1 : 0) + "|" + BgBlurLevel + "|" + BgImagePath;
            Bitmap cached;
            if (_backdropMap.TryGetValue(key, out cached)) return cached;

            if (_backdropMap.Count >= 4) ClearBackdropCache();
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            bool renderedCustom = false;

            if (BgMode == 2)
            {
                EnsureBgImageLoaded();
                if (_loadedImage != null)
                {
                    RenderImageBackdrop(bmp, _loadedImage, w, h, BgBlur, BgBlurLevel, P.IsDark);
                    renderedCustom = true;
                }
            }
            else if (BgMode == 1)
            {
                RenderColorBackdrop(bmp, BgColorValue, w, h, BgBlur, BgBlurLevel, P.IsDark);
                renderedCustom = true;
            }

            if (!renderedCustom)
            {
                RenderDefaultBackdrop(bmp, w, h, BgBlur, BgBlurLevel);
            }

            _backdropMap[key] = bmp;
            return bmp;
        }

        private static void RenderDefaultBackdrop(Bitmap bmp, int w, int h, bool blur, int blurLevel)
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (!GlassOk)
                {
                    g.Clear(P.CanvasBg);
                }
                else if (P.IsDark)
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        new Rectangle(0, 0, w, h), H("#090D15"), H("#0B101B"), 142f))
                    {
                        ColorBlend cb = new ColorBlend(3);
                        cb.Colors = new Color[] { H("#090D15"), H("#101726"), H("#0A0F1A") };
                        cb.Positions = new float[] { 0f, 0.52f, 1f };
                        bg.InterpolationColors = cb;
                        g.FillRectangle(bg, 0, 0, w, h);
                    }
                    PaintSoftBloom(g, w * 0.14f, h * 0.16f, w * 0.62f, h * 0.68f, Color.FromArgb(95, 24, 130, 255));
                    PaintSoftBloom(g, w * 0.86f, h * 0.18f, w * 0.58f, h * 0.66f, Color.FromArgb(84, 148, 76, 255));
                    PaintSoftBloom(g, w * 0.50f, h * 0.94f, w * 0.64f, h * 0.60f, Color.FromArgb(66, 20, 196, 212));
                    PaintSoftBloom(g, w * 0.76f, h * 0.72f, w * 0.44f, h * 0.48f, Color.FromArgb(46, 242, 96, 148));
                }
                else
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        new Rectangle(0, 0, w, h), H("#E4EDF9"), H("#E3ECF8"), 142f))
                    {
                        ColorBlend cb = new ColorBlend(3);
                        cb.Colors = new Color[] { H("#E4EDF9"), H("#F2F6FC"), H("#E4EEF9") };
                        cb.Positions = new float[] { 0f, 0.50f, 1f };
                        bg.InterpolationColors = cb;
                        g.FillRectangle(bg, 0, 0, w, h);
                    }
                    PaintSoftBloom(g, w * 0.13f, h * 0.16f, w * 0.64f, h * 0.70f, Color.FromArgb(118, 98, 182, 255));
                    PaintSoftBloom(g, w * 0.87f, h * 0.18f, w * 0.60f, h * 0.66f, Color.FromArgb(102, 186, 144, 255));
                    PaintSoftBloom(g, w * 0.50f, h * 0.95f, w * 0.62f, h * 0.60f, Color.FromArgb(94, 88, 218, 232));
                    PaintSoftBloom(g, w * 0.75f, h * 0.70f, w * 0.44f, h * 0.48f, Color.FromArgb(66, 255, 178, 138));
                }
            }
            if (blur && GlassOk)
            {
                int rad = blurLevel == 0 ? 10 : (blurLevel == 2 ? 32 : 20);
                ApplyFastGaussianBlur(bmp, rad, blurLevel == 2 ? 420 : 540);
                using (Graphics g = Graphics.FromImage(bmp))
                using (SolidBrush veil = new SolidBrush(Alpha(P.IsDark ? Color.Black : Color.White, P.IsDark ? 0.10f : 0.14f)))
                    g.FillRectangle(veil, 0, 0, w, h);
            }
        }

        private static void RenderColorBackdrop(Bitmap bmp, Color baseColor, int w, int h, bool blur, int blurLevel, bool isDark)
        {
            Color lighter = Mix(baseColor, Color.White, isDark ? 0.14f : 0.24f);
            Color deeper = Mix(baseColor, Color.Black, isDark ? 0.26f : 0.12f);

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (LinearGradientBrush bg = new LinearGradientBrush(
                    new Rectangle(0, 0, w, h), lighter, deeper, 138f))
                {
                    ColorBlend cb = new ColorBlend(3);
                    cb.Colors = new Color[] { lighter, baseColor, deeper };
                    cb.Positions = new float[] { 0f, 0.48f, 1f };
                    bg.InterpolationColors = cb;
                    g.FillRectangle(bg, 0, 0, w, h);
                }

                // 轻柔玻璃高光弥散，让纯色背景依然具备 Apple 液态质感层次
                if (blur)
                {
                    PaintSoftBloom(g, w * 0.18f, h * 0.18f, w * 0.58f, h * 0.62f, Alpha(Color.White, isDark ? 0.20f : 0.42f));
                    PaintSoftBloom(g, w * 0.84f, h * 0.24f, w * 0.52f, h * 0.58f, Alpha(Mix(baseColor, Color.White, 0.55f), isDark ? 0.22f : 0.36f));
                    PaintSoftBloom(g, w * 0.48f, h * 0.92f, w * 0.64f, h * 0.56f, Alpha(deeper, isDark ? 0.30f : 0.18f));
                }
                else
                {
                    PaintSoftBloom(g, w * 0.16f, h * 0.14f, w * 0.52f, h * 0.54f, Alpha(Color.White, isDark ? 0.10f : 0.24f));
                }
            }

            if (blur)
            {
                int rad = blurLevel == 0 ? 10 : (blurLevel == 2 ? 32 : 20);
                ApplyFastGaussianBlur(bmp, rad, blurLevel == 2 ? 420 : 540);
                using (Graphics g = Graphics.FromImage(bmp))
                using (SolidBrush veil = new SolidBrush(Alpha(isDark ? Color.Black : Color.White, isDark ? 0.08f : 0.12f)))
                    g.FillRectangle(veil, 0, 0, w, h);
            }
        }

        private static void ApplyFastGaussianBlur(Bitmap bmp, int targetRad, int maxWork)
        {
            if (bmp == null || targetRad <= 0) return;
            int w = bmp.Width, h = bmp.Height;
            double workScale = Math.Min(1.0, maxWork / (double)Math.Max(w, h));
            if (workScale >= 0.95)
            {
                ApplyGaussianBlurInPlace(bmp, targetRad);
                return;
            }
            int ww = Math.Max(32, (int)Math.Round(w * workScale));
            int wh = Math.Max(32, (int)Math.Round(h * workScale));
            int workRad = Math.Max(2, (int)Math.Round(targetRad * workScale));
            using (Bitmap work = new Bitmap(ww, wh, PixelFormat.Format32bppRgb))
            {
                using (Graphics wg = Graphics.FromImage(work))
                {
                    wg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    wg.DrawImage(bmp, new Rectangle(0, 0, ww, wh));
                }
                ApplyGaussianBlurInPlace(work, workRad);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(work, new Rectangle(0, 0, w, h));
                }
            }
        }

        private static void RenderImageBackdrop(Bitmap bmp, Bitmap src, int w, int h, bool blur, int blurLevel, bool isDark)
        {
            if (blur)
            {
                // 先按 Cover 裁切缩放到高效工作尺寸执行 3 遍可分离高斯模糊，再高质量还原至目标分辨率
                int targetRad = blurLevel == 0 ? 8 : (blurLevel == 2 ? 32 : 18);
                int maxWork = blurLevel == 2 ? 420 : 540;
                double workScale = Math.Min(1.0, maxWork / (double)Math.Max(w, h));
                int ww = Math.Max(32, (int)Math.Round(w * workScale));
                int wh = Math.Max(32, (int)Math.Round(h * workScale));
                int workRad = Math.Max(2, (int)Math.Round(targetRad * workScale));

                using (Bitmap work = new Bitmap(ww, wh, PixelFormat.Format32bppRgb))
                {
                    using (Graphics wg = Graphics.FromImage(work))
                        DrawImageCover(wg, src, new Rectangle(0, 0, ww, wh));
                    ApplyGaussianBlurInPlace(work, workRad);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(work, new Rectangle(0, 0, w, h));
                    }
                }
            }
            else
            {
                using (Graphics g = Graphics.FromImage(bmp))
                    DrawImageCover(g, src, new Rectangle(0, 0, w, h));
            }

            // 轻微自适应玻璃薄纱，保证任意壁纸上图标与文字清晰易读
            using (Graphics g = Graphics.FromImage(bmp))
            {
                float veilAlpha = isDark ? (blur ? 0.28f : 0.24f) : (blur ? 0.34f : 0.24f);
                using (SolidBrush veil = new SolidBrush(Alpha(isDark ? H("#070B14") : Color.White, veilAlpha)))
                    g.FillRectangle(veil, 0, 0, w, h);
            }
        }

        public static void DrawImageCover(Graphics g, Image img, Rectangle dest)
        {
            if (img == null || dest.Width <= 0 || dest.Height <= 0) return;
            float srcRatio = img.Width / (float)img.Height;
            float dstRatio = dest.Width / (float)dest.Height;
            RectangleF srcRect;
            if (srcRatio > dstRatio)
            {
                float cw = img.Height * dstRatio;
                srcRect = new RectangleF((img.Width - cw) * 0.5f, 0f, cw, img.Height);
            }
            else
            {
                float ch = img.Width / dstRatio;
                srcRect = new RectangleF(0f, (img.Height - ch) * 0.5f, img.Width, ch);
            }
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.DrawImage(img, dest, srcRect, GraphicsUnit.Pixel);
        }

        // 3 遍可分离滑动窗口均值模糊（按中心极限定理精确逼近高斯模糊，O(W*H) 与半径无关，纯安全托管代码）
        private static void ApplyGaussianBlurInPlace(Bitmap bmp, int radius)
        {
            if (bmp == null || radius <= 0) return;
            int w = bmp.Width, h = bmp.Height;
            if (w < 4 || h < 4) return;
            int r = Math.Min(radius, Math.Min(w, h) / 2 - 1);
            if (r < 1) return;

            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
            try
            {
                int stride = Math.Abs(bd.Stride);
                int len = stride * h;
                byte[] src = new byte[len];
                byte[] tmp = new byte[len];
                Marshal.Copy(bd.Scan0, src, 0, len);

                // 3 遍 H+V 通道叠加，等效标准差 σ ≈ radius / 1.732 的平滑高斯核
                int[] boxes = BoxesForGauss(r, 3);
                for (int pass = 0; pass < boxes.Length; pass++)
                {
                    int br = Math.Max(1, (boxes[pass] - 1) / 2);
                    BoxBlurH(src, tmp, w, h, stride, br);
                    BoxBlurV(tmp, src, w, h, stride, br);
                }

                Marshal.Copy(src, 0, bd.Scan0, len);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        private static int[] BoxesForGauss(int sigma, int n)
        {
            double wIdeal = Math.Sqrt((12.0 * sigma * sigma / n) + 1.0);
            int wl = (int)Math.Floor(wIdeal);
            if (wl % 2 == 0) wl--;
            int wu = wl + 2;
            double mIdeal = (12.0 * sigma * sigma - n * wl * wl - 4 * n * wl - 3 * n) / (-4.0 * wl - 4.0);
            int m = (int)Math.Round(mIdeal);
            int[] sizes = new int[n];
            for (int i = 0; i < n; i++) sizes[i] = i < m ? wl : wu;
            return sizes;
        }

        private static void BoxBlurH(byte[] src, byte[] dst, int w, int h, int stride, int r)
        {
            int diam = r + r + 1;
            int wm = w - 1;
            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                int rb = src[row], rg = src[row + 1], rr = src[row + 2];
                int sumB = rb * (r + 1), sumG = rg * (r + 1), sumR = rr * (r + 1);
                for (int i = 1; i <= r; i++)
                {
                    int ix = i < w ? i : wm;
                    int p = row + ix * 4;
                    sumB += src[p]; sumG += src[p + 1]; sumR += src[p + 2];
                }
                for (int x = 0; x < w; x++)
                {
                    int dp = row + x * 4;
                    dst[dp] = (byte)(sumB / diam);
                    dst[dp + 1] = (byte)(sumG / diam);
                    dst[dp + 2] = (byte)(sumR / diam);
                    dst[dp + 3] = 255;

                    int addX = x + r + 1; if (addX > wm) addX = wm;
                    int subX = x - r; if (subX < 0) subX = 0;
                    int ap = row + addX * 4;
                    int sp = row + subX * 4;
                    sumB += src[ap] - src[sp];
                    sumG += src[ap + 1] - src[sp + 1];
                    sumR += src[ap + 2] - src[sp + 2];
                }
            }
        }

        private static void BoxBlurV(byte[] src, byte[] dst, int w, int h, int stride, int r)
        {
            int diam = r + r + 1;
            int hm = h - 1;
            for (int x = 0; x < w; x++)
            {
                int col = x * 4;
                int rb = src[col], rg = src[col + 1], rr = src[col + 2];
                int sumB = rb * (r + 1), sumG = rg * (r + 1), sumR = rr * (r + 1);
                for (int i = 1; i <= r; i++)
                {
                    int iy = i < h ? i : hm;
                    int p = iy * stride + col;
                    sumB += src[p]; sumG += src[p + 1]; sumR += src[p + 2];
                }
                for (int y = 0; y < h; y++)
                {
                    int dp = y * stride + col;
                    dst[dp] = (byte)(sumB / diam);
                    dst[dp + 1] = (byte)(sumG / diam);
                    dst[dp + 2] = (byte)(sumR / diam);
                    dst[dp + 3] = 255;

                    int addY = y + r + 1; if (addY > hm) addY = hm;
                    int subY = y - r; if (subY < 0) subY = 0;
                    int ap = addY * stride + col;
                    int sp = subY * stride + col;
                    sumB += src[ap] - src[sp];
                    sumG += src[ap + 1] - src[sp + 1];
                    sumR += src[ap + 2] - src[sp + 2];
                }
            }
        }

        private static void PaintSoftBloom(Graphics g, float cx, float cy, float rx, float ry, Color centerColor)
        {
            if (rx <= 1f || ry <= 1f || centerColor.A <= 0) return;
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                using (PathGradientBrush pgb = new PathGradientBrush(gp))
                {
                    pgb.CenterPoint = new PointF(cx, cy);
                    pgb.CenterColor = centerColor;
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, centerColor) };
                    ColorBlend cb = new ColorBlend(3);
                    cb.Colors = new Color[]
                    {
                        Color.FromArgb(0, centerColor),
                        Color.FromArgb(centerColor.A / 2, centerColor),
                        centerColor
                    };
                    cb.Positions = new float[] { 0f, 0.52f, 1f };
                    pgb.InterpolationColors = cb;
                    g.FillPath(pgb, gp);
                }
            }
        }

        public static bool PaintBackdropSlice(Graphics g, Control ctrl)
        {
            if (ctrl == null || !GlassOk) return false;
            Form f = ctrl.FindForm();
            if (f == null || f.ClientSize.Width <= 0 || f.ClientSize.Height <= 0) return false;
            Bitmap bmp = EnsureBackdrop(f.ClientSize.Width, f.ClientSize.Height);
            if (bmp == null) return false;
            try
            {
                // 直接沿控件父链累加客户区偏移，100% 像素对齐，彻底消除跨控件 1px 接缝线
                int ox = 0, oy = 0;
                Control cur = ctrl;
                while (cur != null && cur != f)
                {
                    ox += cur.Left;
                    oy += cur.Top;
                    cur = cur.Parent;
                }
                g.DrawImageUnscaled(bmp, -ox, -oy);
                return true;
            }
            catch { return false; }
        }

        public static void DrawShadow(Graphics g, Rectangle rect, int radius, int level, float opacity)
        {
            DrawShadowPx(g, rect, Px(radius), level, opacity);
        }

        private static void DrawShadowPx(Graphics g, Rectangle rect, int radiusPx, int level, float opacity)
        {
            if (level <= 0 || opacity <= 0.01f || rect.Width <= 0 || rect.Height <= 0) return;
            float op = Math.Min(1f, opacity);
            int blur, offY, alpha;
            switch (level)
            {
                case 1: blur = Px(3); offY = Px(1); alpha = 22; break;
                case 2: blur = Px(12); offY = Px(4); alpha = 31; break;
                default: blur = Px(32); offY = Px(12); alpha = 46; break;
            }
            if ((int)Math.Round(alpha * op) < 2) return;

            // 缓存只按几何与层级键入，不再把每帧动画的 alpha 拼进 key，避免悬停/缩放时无限分配 Bitmap
            string key = rect.Width + "|" + rect.Height + "|" + radiusPx + "|" + level + "|" + (P.IsDark ? 1 : 0);
            Bitmap bmp;
            if (!_shadowCache.TryGetValue(key, out bmp))
            {
                if (_shadowCache.Count >= MaxShadowCache) ClearShadowCache();
                bmp = MakeShadow(rect.Width, rect.Height, radiusPx, blur, offY, alpha);
                _shadowCache[key] = bmp;
            }
            int pad = blur + offY + 2;
            if (op >= 0.99f)
            {
                g.DrawImage(bmp, rect.X - pad, rect.Y - pad, bmp.Width, bmp.Height);
            }
            else
            {
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix();
                    cm.Matrix33 = op;
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    g.DrawImage(bmp, new Rectangle(rect.X - pad, rect.Y - pad, bmp.Width, bmp.Height),
                        0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
                }
            }
        }

        private static Bitmap MakeShadow(int w, int h, int radius, int blur, int offY, int alpha)
        {
            int pad = blur + offY + 2;
            Bitmap bmp = new Bitmap(Math.Max(1, w + pad * 2), Math.Max(1, h + pad * 2), PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                int layers = Math.Max(4, blur);
                for (int i = layers; i >= 1; i--)
                {
                    int spread = (int)Math.Round(blur * (i / (float)layers));
                    int a = Math.Max(1, alpha / layers);
                    Rectangle rr = new Rectangle(pad - spread, pad - spread + offY, w + spread * 2, h + spread * 2);
                    using (GraphicsPath gp = Round(rr, radius + spread))
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(a, P.ShadowBase)))
                        g.FillPath(br, gp);
                }
            }
            return bmp;
        }

        // ---------------------------------------------------------------- 工具 ---
        public static Color H(string hex) { return ColorTranslator.FromHtml(hex); }

        public static Color Mix(Color a, Color b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static Color Alpha(Color c, float a)
        {
            return Color.FromArgb((int)Math.Round(Math.Max(0f, Math.Min(1f, a)) * 255), c);
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (r.Width <= 0 || r.Height <= 0) return p;
            int d = Math.Max(0, radius * 2);
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0) { p.AddRectangle(r); p.CloseFigure(); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Rectangle r, int radius, Color c)
        {
            if (c.A <= 0 || r.Width <= 0 || r.Height <= 0) return;
            using (GraphicsPath p = Round(r, radius))
            using (SolidBrush b = new SolidBrush(c))
                g.FillPath(b, p);
        }

        public static void StrokeRound(Graphics g, Rectangle r, int radius, Color c, float width)
        {
            if (c.A <= 0 || width <= 0 || r.Width <= 0 || r.Height <= 0) return;
            using (GraphicsPath p = Round(r, radius))
            using (Pen pen = new Pen(c, width))
                g.DrawPath(pen, p);
        }

        // Apple 连续圆角（Squircle）：三次贝塞尔平滑曲率过渡，消除普通圆弧的生硬接点
        public static GraphicsPath Squircle(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (r.Width <= 0 || r.Height <= 0) return p;
            float maxHalf = Math.Min(r.Width, r.Height) * 0.5f;
            float rad = Math.Max(0f, radius);
            if (rad <= 0.5f) { p.AddRectangle(r); p.CloseFigure(); return p; }
            if (rad >= maxHalf - 0.5f) return Round(r, (int)Math.Round(maxHalf));

            // Apple 经典连续圆角肩长约 1.48*r，控制点约 0.56*肩长
            float s = Math.Min(rad * 1.48f, maxHalf);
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

        public static void FillSquircle(Graphics g, Rectangle r, int radius, Color c)
        {
            if (c.A <= 0 || r.Width <= 0 || r.Height <= 0) return;
            using (GraphicsPath p = Squircle(r, radius))
            using (SolidBrush b = new SolidBrush(c))
                g.FillPath(b, p);
        }

        public static void StrokeSquircle(Graphics g, Rectangle r, int radius, Color c, float width)
        {
            if (c.A <= 0 || width <= 0 || r.Width <= 0 || r.Height <= 0) return;
            using (GraphicsPath p = Squircle(r, radius))
            using (Pen pen = new Pen(c, width))
                g.DrawPath(pen, p);
        }

        // -------------------------------------------------------- 液态玻璃材质 ---
        // 多层高通透液态玻璃：垂直折射渐变 + 顶部连续高光边 + 光标跟随镜面光斑 + 结晶细边框
        public static void LiquidGlass(Graphics g, Rectangle r, int radius, bool squircle,
            float topAlpha, float botAlpha, Color tint, int shadowLevel, float shadowAlpha,
            bool hasPointer, PointF pointer, float pointerStrength)
        {
            if (r.Width <= 1 || r.Height <= 1) return;

            if (shadowLevel > 0 && shadowAlpha > 0.01f)
                DrawShadowPx(g, r, radius, shadowLevel, shadowAlpha);

            using (GraphicsPath path = squircle ? Squircle(r, radius) : Round(r, radius))
            {
                if (G.Opaque)
                {
                    using (SolidBrush br = new SolidBrush(P.Surface)) g.FillPath(br, path);
                    using (Pen pen = new Pen(Alpha(P.Divider, G.BorderAlpha), Math.Max(1f, Pf(1f)))) g.DrawPath(pen, path);
                    return;
                }

                // 1) 垂直折射通透底色渐变
                Color cTop = Alpha(tint, topAlpha);
                Color cBot = Alpha(tint, botAlpha);
                using (LinearGradientBrush fill = new LinearGradientBrush(
                    new Point(r.X, r.Y), new Point(r.X, r.Bottom), cTop, cBot))
                {
                    g.FillPath(fill, path);
                }

                // 2) 光标跟随折射镜面光斑（零切缝裁剪绘制）
                if (hasPointer && pointerStrength > 0.01f)
                {
                    DrawSpecularOrb(g, path, r, pointer, pointerStrength, P.IsDark ? 0.24f : 0.62f);
                }

                // 3) 顶部内折射高光边（沿连续圆角内缩 1px，带左右渐隐）
                Rectangle inner = Rectangle.Inflate(r, -1, -1);
                if (inner.Width > 4 && inner.Height > 4 && G.HighlightAlpha > 0.01f)
                {
                    using (GraphicsPath inPath = squircle ? Squircle(inner, Math.Max(1, radius - 1)) : Round(inner, Math.Max(1, radius - 1)))
                    {
                        float hlA = Math.Min(1f, G.HighlightAlpha * (P.IsDark ? 1.0f : 1.0f));
                        using (LinearGradientBrush rimBr = new LinearGradientBrush(
                            new Point(inner.X, inner.Y), new Point(inner.X, inner.Y + Math.Max(4, inner.Height)),
                            Alpha(Color.White, hlA), Alpha(Color.White, 0f)))
                        {
                            ColorBlend cb = new ColorBlend(3);
                            cb.Colors = new Color[]
                            {
                                Alpha(Color.White, hlA),
                                Alpha(Color.White, hlA * 0.16f),
                                Alpha(Color.White, 0f)
                            };
                            cb.Positions = new float[] { 0f, 0.35f, 1f };
                            rimBr.InterpolationColors = cb;
                            using (Pen rimPen = new Pen(rimBr, Math.Max(1f, Pf(1.1f))))
                                g.DrawPath(rimPen, inPath);
                        }
                    }
                }

                // 4) 外层结晶玻璃细边框
                Color borderBase = P.IsDark ? Alpha(Color.White, G.BorderAlpha) : Alpha(Color.White, G.BorderAlpha);
                using (Pen bPen = new Pen(borderBase, Math.Max(1f, Pf(1f))))
                    g.DrawPath(bPen, path);
            }
        }

        // 光标跟随液态玻璃结晶高光边（靠近光标处晶亮折射，远端自然渐隐，替代生硬蓝框）
        public static void DrawDirectionalRim(Graphics g, Rectangle r, int radius, bool squircle, PointF pt, float strength, Color accentTint)
        {
            if (strength <= 0.01f || r.Width <= 4 || r.Height <= 4 || G.Opaque) return;
            float rad = Math.Max(r.Width, r.Height) * 0.92f;
            if (rad < 24f) rad = 24f;
            using (GraphicsPath rimPath = squircle ? Squircle(r, radius) : Round(r, radius))
            using (GraphicsPath orb = new GraphicsPath())
            {
                orb.AddEllipse(pt.X - rad, pt.Y - rad, rad * 2f, rad * 2f);
                using (PathGradientBrush pgb = new PathGradientBrush(orb))
                {
                    Color peak = accentTint.IsEmpty
                        ? Color.White
                        : Mix(Color.White, accentTint, P.IsDark ? 0.22f : 0.14f);
                    float maxA = P.IsDark ? 0.88f : 0.96f;
                    float edgeA = P.IsDark ? 0.22f : 0.42f;
                    pgb.CenterPoint = pt;
                    pgb.CenterColor = Alpha(peak, maxA * strength);
                    pgb.SurroundColors = new Color[] { Alpha(Color.White, edgeA * strength) };
                    using (Pen pen = new Pen(pgb, Math.Max(1.25f, Pf(1.45f))))
                        g.DrawPath(pen, rimPath);
                }
            }
        }

        public static void DrawSpecularOrb(Graphics g, GraphicsPath clipPath, Rectangle bounds, PointF pt, float strength, float maxAlpha)
        {
            if (strength <= 0.01f || bounds.Width <= 0 || bounds.Height <= 0) return;
            float rad = Math.Max(bounds.Width, bounds.Height) * 0.85f;
            if (rad < 20f) rad = 20f;
            GraphicsState st = g.Save();
            try
            {
                g.SetClip(clipPath, CombineMode.Intersect);
                using (GraphicsPath orb = new GraphicsPath())
                {
                    orb.AddEllipse(pt.X - rad, pt.Y - rad, rad * 2f, rad * 2f);
                    using (PathGradientBrush pgb = new PathGradientBrush(orb))
                    {
                        int a = (int)Math.Round(Math.Max(0f, Math.Min(1f, strength * maxAlpha)) * 255);
                        pgb.CenterPoint = pt;
                        pgb.CenterColor = Color.FromArgb(a, Color.White);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, Color.White) };
                        g.FillPath(pgb, orb);
                    }
                }
            }
            finally { g.Restore(st); }
        }

        public static void DrawRipple(Graphics g, GraphicsPath clipPath, Rectangle bounds, Ripple rip)
        {
            if (rip == null || !rip.Active || bounds.Width <= 0 || bounds.Height <= 0) return;
            float t = rip.Progress;
            float maxR = Math.Max(bounds.Width, bounds.Height) * 1.15f;
            float rad = Math.Max(4f, maxR * (0.15f + 0.85f * t));
            float alpha = (1f - t) * (P.IsDark ? 0.34f : 0.50f);
            if (alpha <= 0.01f) return;

            GraphicsState st = g.Save();
            try
            {
                g.SetClip(clipPath, CombineMode.Intersect);
                using (GraphicsPath orb = new GraphicsPath())
                {
                    orb.AddEllipse(rip.X - rad, rip.Y - rad, rad * 2f, rad * 2f);
                    using (PathGradientBrush pgb = new PathGradientBrush(orb))
                    {
                        pgb.CenterPoint = new PointF(rip.X, rip.Y);
                        pgb.CenterColor = Alpha(Color.White, alpha);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, Color.White) };
                        g.FillPath(pgb, orb);
                    }
                }
            }
            finally { g.Restore(st); }
        }

        public static void DrawHalo(Graphics g, Rectangle iconBox, Color dominant, float intensity)
        {
            if (dominant.A <= 0 || intensity <= 0.01f || G.Opaque) return;
            float cx = iconBox.X + iconBox.Width * 0.5f;
            float cy = iconBox.Y + iconBox.Height * 0.52f;
            float rx = iconBox.Width * 0.78f;
            float ry = iconBox.Height * 0.78f;
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                using (PathGradientBrush pgb = new PathGradientBrush(gp))
                {
                    int a = (int)Math.Round(Math.Max(0f, Math.Min(1f, intensity)) * (P.IsDark ? 145 : 115));
                    pgb.CenterPoint = new PointF(cx, cy);
                    pgb.CenterColor = Color.FromArgb(a, dominant);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, dominant) };
                    g.FillPath(pgb, gp);
                }
            }
        }

        // ---------------------------------------------------------- 玻璃表面 ---
        public static void GlassSurface(Graphics g, Rectangle r, int radius, float alpha, int shadowLevel, float shadowAlpha)
        {
            LiquidGlass(g, r, radius, true, alpha, Math.Max(0.02f, alpha * 0.78f),
                P.IsDark ? Color.FromArgb(255, 22, 26, 36) : Color.White,
                shadowLevel, shadowAlpha, false, PointF.Empty, 0f);
        }

        // 玻璃上的分割线（顶栏底边、状态栏顶边、浮层左边界）
        public static void Hairline(Graphics g, int x1, int y1, int x2, int y2)
        {
            Color lineC = P.IsDark ? Alpha(Color.White, 0.14f) : Alpha(Color.White, 0.65f);
            if (G.Opaque) lineC = Alpha(P.Divider, 0.55f);
            using (Pen pen = new Pen(lineC, Math.Max(1f, Pf(1f))))
                g.DrawLine(pen, x1, y1, x2, y2);
        }

        // 玻璃条的"等效纯色"：给原生子控件（TextBox / Label）用
        public static Color BarSolid { get { return Mix(P.CanvasBg, P.Surface, G.Opaque ? 1f : (P.IsDark ? 0.35f : 0.70f)); } }
        public static Color PopupSolid { get { return Mix(P.CanvasBg, P.Surface, G.Opaque ? 1f : G.PopupAlpha); } }
    }
}
