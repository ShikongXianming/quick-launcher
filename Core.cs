// ============================================================================
//  快捷启动器 (QuickLaunch)
//  作用：整合 C:\快捷方式 下的全部快捷方式 / 程序，用图标网格 + 拼音搜索快速精准启动。
//
//  编译（Windows 自带 .NET Framework 编译器，无需安装任何环境）：
//    csc /target:winexe /codepage:65001 /win32icon:app.ico /out:快捷启动器.exe ^
//        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll ^
//        /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll Launcher.cs
//
//  命令行：
//    --scan            只扫描不显示界面，把解析结果写入 %TEMP%\qlaunch-scan.txt
//    --open <关键词>   直接启动匹配到的程序（如 --open 微信），可用于把热键绑到单个程序
//    --dir <路径>      临时指定要扫描的文件夹
//    --hidden          启动后隐藏到托盘（用于开机自启）
// ============================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("快捷启动器")]
[assembly: AssemblyDescription("QuickLauncher 桌面快捷方式液态玻璃启动面板")]
[assembly: AssemblyProduct("QuickLauncher")]
[assembly: AssemblyCompany("QuickLauncher")]
[assembly: AssemblyCopyright("Copyright (C) 2026 QuickLauncher")]
[assembly: AssemblyVersion("3.0.0.0")]
[assembly: AssemblyFileVersion("3.0.0.0")]

namespace QuickLaunch
{
    // ---------------------------------------------------------------- Win32 ---
    internal static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint PrivateExtractIcons(string szFileName, int nIconIndex, int cxIcon, int cyIcon,
            IntPtr[] phicon, int[] piconid, uint nIcons, uint flags);

        [DllImport("user32.dll")]
        internal static extern bool DestroyIcon(IntPtr hIcon);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", EntryPoint = "#727")]
        internal static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

        [ComImport]
        [Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IImageList
        {
            int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
            int ReplaceIcon(int i, IntPtr hicon, ref int pi);
            int SetOverlayImage(int iImage, int iOverlay);
            int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
            int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
            int Draw(IntPtr pimldp);
            int Remove(int i);
            int GetIcon(int i, int flags, out IntPtr picon);
        }

        internal static readonly Guid IID_IImageList = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
        internal static readonly Guid IID_IShellItemImageFactory = new Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B");
        internal static readonly Guid IID_IShellItem2 = new Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93");

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        internal static PROPERTYKEY PKEY_AppUserModel_ID = new PROPERTYKEY
        {
            fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
            pid = 5
        };

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93")]
        internal interface IShellItem2
        {
            void _BindToHandler(); void _GetParent(); void _GetDisplayName(); void _GetAttributes(); void _Compare();
            void _GetPropertyStore(); void _GetPropertyStoreWithCreateObject(); void _GetPropertyStoreForKeys(); void _GetPropertyDescriptionList();
            void _Update(); void _GetProperty(); void _GetCLSID(); void _GetFileTime(); void _GetInt32();
            [PreserveSig] int GetString(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        }

        [DllImport("shell32.dll", EntryPoint = "SHCreateItemFromIDList")]
        internal static extern int SHCreateItem2FromIDList(IntPtr pidl, ref Guid riid, out IShellItem2 ppv);

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        internal class ShellLinkCoClass { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        internal interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
        internal interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SHELL_SIZE { public int cx, cy; }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
        internal interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SHELL_SIZE size, int flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll")]
        internal static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid riid, out IShellItemImageFactory ppv);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")]
        internal static extern bool DeleteObject(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        internal struct GDI_BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")]
        internal static extern int GetObject(IntPtr hObject, int nCount, out GDI_BITMAP lpObject);

        [DllImport("gdi32.dll")]
        internal static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint uUsage);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll")]
        internal static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        internal static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll")]
        internal static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        internal static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("kernel32.dll")]
        internal static extern bool AttachConsole(int dwProcessId);

        [DllImport("user32.dll")]
        internal static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        internal static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

        private const uint FO_DELETE = 0x0003;
        private const ushort FOF_SILENT = 0x0004;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOERRORUI = 0x0400;

        // 一键删除文件到回收站（支持撤销恢复；若外壳失败则回退直接删除）
        internal static bool RecycleOrDeleteFile(string path, out bool toRecycleBin)
        {
            toRecycleBin = false;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                SHFILEOPSTRUCT op = new SHFILEOPSTRUCT();
                op.wFunc = FO_DELETE;
                op.pFrom = path + "\0\0";
                op.fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI);
                int rc = SHFileOperation(ref op);
                if (rc == 0 && !File.Exists(path))
                {
                    toRecycleBin = true;
                    return true;
                }
            }
            catch { }
            try
            {
                File.Delete(path);
                return !File.Exists(path);
            }
            catch { return false; }
        }

        internal const int WM_HOTKEY = 0x0312;
        internal const int EM_SETCUEBANNER = 0x1501;
        internal const uint SHGFI_ICON = 0x000000100;
        internal const uint SHGFI_LARGEICON = 0x000000000;
        internal const uint SHGFI_SYSICONINDEX = 0x000004000;
        internal const int SHIL_LARGE = 0x0;
        internal const int SHIL_EXTRALARGE = 0x2;
        internal const int SHIL_JUMBO = 0x4;
        internal const int ILD_TRANSPARENT = 0x00000001;
        internal const uint HOTKEY_MOD_ALT = 0x0001;
        internal const uint HOTKEY_MOD_CONTROL = 0x0002;
        internal const uint HOTKEY_MOD_SHIFT = 0x0004;
        internal const uint HOTKEY_MOD_WIN = 0x0008;
    }

    // -------------------------------------------------------- 拼音首字母表 ---
    // 只需覆盖常见软件名用字；表里没有的字自动退化为“名字直接匹配”，不影响启动。
    internal static class Py
    {
        private static Dictionary<char, string> _map;

        private const string Raw =
            "阿:a 埃:ai 爱:ai 安:an 按:an 案:an 暗:an 奥:ao 八:ba 巴:ba 吧:ba 白:bai 百:bai 版:ban 半:ban 帮:bang " +
            "包:bao 宝:bao 保:bao 报:bao 暴:bao 北:bei 备:bei 背:bei 本:ben 比:bi 笔:bi 必:bi 边:bian 变:bian 便:bian " +
            "标:biao 表:biao 别:bie 病:bing 并:bing 播:bo 波:bo 博:bo 补:bu 不:bu 部:bu 步:bu 板:ban 才:cai 材:cai 财:cai " +
            "采:cai 菜:cai 参:can 餐:can 仓:cang 藏:cang 操:cao 草:cao 测:ce 层:ceng 插:cha 查:cha 差:cha 产:chan " +
            "长:chang 常:chang 场:chang 厂:chang 唱:chang 超:chao 潮:chao 车:che 城:cheng 成:cheng 程:cheng 承:cheng " +
            "持:chi 池:chi 冲:chong 充:chong 虫:chong 抽:chou 出:chu 初:chu 除:chu 厨:chu 处:chu 传:chuan 船:chuan " +
            "串:chuan 创:chuang 窗:chuang 吹:chui 春:chun 词:ci 磁:ci 此:ci 次:ci 从:cong 粗:cu 促:cu 存:cun 错:cuo " +
            "搭:da 达:da 打:da 大:da 代:dai 带:dai 待:dai 单:dan 但:dan 弹:dan 当:dang 党:dang 刀:dao 导:dao 到:dao " +
            "道:dao 德:de 得:de 灯:deng 等:deng 低:di 底:di 地:di 第:di 弟:di 点:dian 电:dian 店:dian 调:diao 掉:diao " +
            "定:ding 丢:diu 东:dong 动:dong 都:dou 豆:dou 抖:dou 读:du 独:du 度:du 端:duan 短:duan 段:duan 断:duan " +
            "队:dui 对:dui 顿:dun 多:duo 夺:duo 额:e 恶:e 饿:e 儿:er 而:er 二:er 发:fa 法:fa 翻:fan 反:fan 返:fan " +
            "方:fang 房:fang 防:fang 访:fang 放:fang 飞:fei 非:fei 费:fei 分:fen 粉:fen 份:fen 丰:feng 风:feng 封:feng " +
            "否:fou 夫:fu 服:fu 福:fu 府:fu 辅:fu 副:fu 复:fu 付:fu 附:fu 该:gai 改:gai 概:gai 干:gan 感:gan 刚:gang " +
            "钢:gang 高:gao 告:gao 歌:ge 格:ge 个:ge 各:ge 给:gei 根:gen 跟:gen 更:geng 工:gong 公:gong 功:gong " +
            "共:gong 沟:gou 狗:gou 构:gou 购:gou 够:gou 估:gu 古:gu 谷:gu 骨:gu 故:gu 顾:gu 关:guan 观:guan 官:guan " +
            "管:guan 光:guang 广:guang 归:gui 规:gui 贵:gui 滚:gun 国:guo 果:guo 过:guo 哈:ha 还:hai 海:hai 害:hai " +
            "含:han 韩:han 汉:han 行:xing 好:hao 号:hao 合:he 和:he 河:he 核:he 黑:hei 很:hen 红:hong 宏:hong 后:hou " +
            "候:hou 湖:hu 互:hu 户:hu 花:hua 华:hua 滑:hua 化:hua 画:hua 话:hua 怀:huai 坏:huai 欢:huan 环:huan " +
            "换:huan 黄:huang 回:hui 会:hui 绘:hui 汇:hui 婚:hun 混:hun 活:huo 火:huo 或:huo 货:huo 击:ji 机:ji " +
            "鸡:ji 积:ji 基:ji 及:ji 极:ji 即:ji 级:ji 几:ji 计:ji 记:ji 技:ji 际:ji 剂:ji 季:ji 既:ji 继:ji 加:jia " +
            "家:jia 嘉:jia 甲:jia 价:jia 架:jia 假:jia 尖:jian 间:jian 检:jian 简:jian 见:jian 件:jian 建:jian " +
            "健:jian 键:jian 江:jiang 将:jiang 讲:jiang 交:jiao 角:jiao 脚:jiao 叫:jiao 教:jiao 接:jie 街:jie " +
            "节:jie 结:jie 解:jie 介:jie 界:jie 借:jie 捷:jie 今:jin 金:jin 紧:jin 进:jin 近:jin 京:jing 经:jing " +
            "精:jing 警:jing 静:jing 镜:jing 究:jiu 九:jiu 酒:jiu 旧:jiu 就:jiu 居:ju 局:ju 举:ju 巨:ju 具:ju 剧:ju " +
            "据:ju 聚:ju 卷:juan 决:jue 绝:jue 觉:jue 军:jun 均:jun 卡:ka 开:kai 看:kan 康:kang 抗:kang 考:kao " +
            "靠:kao 科:ke 可:ke 克:ke 刻:ke 客:ke 课:ke 肯:ken 空:kong 孔:kong 控:kong 口:kou 扣:kou 库:ku 苦:ku " +
            "酷:ku 快:kuai 宽:kuan 款:kuan 狂:kuang 况:kuang 亏:kui 困:kun 扩:kuo 拉:la 啦:la 来:lai 蓝:lan 览:lan " +
            "懒:lan 烂:lan 郎:lang 朗:lang 浪:lang 劳:lao 老:lao 乐:yue 了:le 雷:lei 类:lei 冷:leng 离:li 李:li " +
            "里:li 理:li 力:li 历:li 立:li 利:li 例:li 连:lian 联:lian 脸:lian 练:lian 链:lian 良:liang 两:liang " +
            "量:liang 亮:liang 料:liao 列:lie 烈:lie 林:lin 临:lin 灵:ling 铃:ling 零:ling 领:ling 另:ling 令:ling " +
            "留:liu 流:liu 六:liu 龙:long 楼:lou 漏:lou 路:lu 录:lu 露:lu 旅:lv 律:lv 绿:lv 乱:luan 略:lve 论:lun " +
            "轮:lun 罗:luo 落:luo 妈:ma 麻:ma 马:ma 码:ma 埋:mai 买:mai 卖:mai 满:man 慢:man 忙:mang 猫:mao 毛:mao " +
            "贸:mao 么:me 没:mei 美:mei 妹:mei 门:men 们:men 梦:meng 迷:mi 米:mi 密:mi 免:mian 面:mian 描:miao " +
            "秒:miao 民:min 敏:min 名:ming 明:ming 命:ming 模:mo 摩:mo 磨:mo 末:mo 墨:mo 某:mou 母:mu 木:mu 目:mu " +
            "拿:na 哪:na 那:na 纳:na 乃:nai 奶:nai 耐:nai 男:nan 南:nan 难:nan 脑:nao 闹:nao 呢:ne 内:nei 能:neng " +
            "你:ni 尼:ni 拟:ni 年:nian 念:nian 娘:niang 鸟:niao 您:nin 宁:ning 牛:niu 农:nong 弄:nong 女:nv 暖:nuan " +
            "哦:o 欧:ou 怕:pa 排:pai 派:pai 盘:pan 判:pan 旁:pang 胖:pang 跑:pao 陪:pei 配:pei 喷:pen 朋:peng " +
            "批:pi 皮:pi 篇:pian 片:pian 票:piao 拼:pin 品:pin 频:pin 平:ping 评:ping 屏:ping 破:po 普:pu 七:qi " +
            "妻:qi 期:qi 其:qi 奇:qi 骑:qi 起:qi 气:qi 汽:qi 器:qi 启:qi 企:qi 千:qian 前:qian 钱:qian 浅:qian " +
            "强:qiang 抢:qiang 桥:qiao 巧:qiao 切:qie 且:qie 亲:qin 轻:qing 清:qing 情:qing 请:qing 庆:qing " +
            "穷:qiong 求:qiu 球:qiu 区:qu 曲:qu 取:qu 去:qu 全:quan 权:quan 确:que 却:que 群:qun 然:ran 染:ran " +
            "让:rang 绕:rao 热:re 人:ren 认:ren 任:ren 日:ri 容:rong 荣:rong 肉:rou 如:ru 入:ru 软:ruan 锐:rui " +
            "若:ruo 弱:ruo 撒:sa 赛:sai 三:san 散:san 色:se 森:sen 杀:sha 沙:sha 山:shan 删:shan 闪:shan 商:shang " +
            "上:shang 少:shao 绍:shao 蛇:she 设:she 社:she 射:she 深:shen 神:shen 审:shen 生:sheng 声:sheng " +
            "省:sheng 圣:sheng 师:shi 十:shi 时:shi 识:shi 实:shi 使:shi 世:shi 事:shi 视:shi 试:shi 式:shi " +
            "收:shou 手:shou 首:shou 受:shou 售:shou 书:shu 术:shu 输:shu 熟:shu 数:shu 树:shu 刷:shua 双:shuang " +
            "谁:shui 水:shui 睡:shui 顺:shun 说:shuo 硕:shuo 丝:si 思:si 四:si 似:si 松:song 送:song 搜:sou 苏:su " +
            "速:su 算:suan 虽:sui 随:sui 岁:sui 孙:sun 损:sun 所:suo 索:suo 他:ta 它:ta 她:ta 塔:ta 台:tai 太:tai " +
            "态:tai 谈:tan 探:tan 堂:tang 糖:tang 躺:tang 讨:tao 套:tao 淘:tao 特:te 疼:teng 腾:teng 提:ti 题:ti " +
            "体:ti 天:tian 田:tian 条:tiao 跳:tiao 贴:tie 铁:tie 听:ting 停:ting 挺:ting 厅:ting 通:tong 同:tong " +
            "统:tong 头:tou 投:tou 透:tou 图:tu 土:tu 团:tuan 推:tui 退:tui 吞:tun 托:tuo 挖:wa 外:wai 完:wan " +
            "玩:wan 晚:wan 万:wan 王:wang 网:wang 往:wang 忘:wang 危:wei 微:wei 为:wei 围:wei 维:wei 伟:wei " +
            "未:wei 位:wei 味:wei 文:wen 闻:wen 问:wen 我:wo 卧:wo 握:wo 无:wu 五:wu 午:wu 武:wu 舞:wu 务:wu " +
            "物:wu 误:wu 西:xi 吸:xi 希:xi 息:xi 习:xi 洗:xi 喜:xi 系:xi 细:xi 下:xia 夏:xia 先:xian 显:xian " +
            "现:xian 线:xian 限:xian 相:xiang 香:xiang 想:xiang 响:xiang 向:xiang 项:xiang 象:xiang 像:xiang " +
            "消:xiao 小:xiao 晓:xiao 效:xiao 笑:xiao 些:xie 写:xie 谢:xie 携:xie 心:xin 新:xin 信:xin 星:xing " +
            "形:xing 兴:xing 性:xing 姓:xing 兄:xiong 熊:xiong 休:xiu 修:xiu 秀:xiu 需:xu 许:xu 序:xu 续:xu " +
            "宣:xuan 选:xuan 学:xue 雪:xue 寻:xun 迅:xun 训:xun 讯:xun 压:ya 呀:ya 亚:ya 烟:yan 严:yan 言:yan " +
            "研:yan 颜:yan 眼:yan 演:yan 验:yan 央:yang 羊:yang 阳:yang 样:yang 要:yao 药:yao 也:ye 业:ye 叶:ye " +
            "页:ye 夜:ye 一:yi 衣:yi 医:yi 依:yi 仪:yi 已:yi 以:yi 义:yi 艺:yi 议:yi 亦:yi 易:yi 意:yi 因:yin " +
            "音:yin 银:yin 引:yin 印:yin 应:ying 英:ying 鹰:ying 迎:ying 影:ying 硬:ying 用:yong 永:yong 优:you " +
            "由:you 油:you 游:you 有:you 友:you 右:you 又:you 于:yu 鱼:yu 娱:yu 语:yu 与:yu 雨:yu 育:yu 域:yu " +
            "预:yu 遇:yu 元:yuan 员:yuan 园:yuan 原:yuan 源:yuan 远:yuan 院:yuan 愿:yuan 约:yue 月:yue 越:yue " +
            "云:yun 允:yun 运:yun 杂:za 灾:zai 再:zai 在:zai 咱:zan 赞:zan 早:zao 造:zao 噪:zao 则:ze 责:ze " +
            "怎:zen 增:zeng 赠:zeng 扎:zha 摘:zhai 窄:zhai 粘:zhan 展:zhan 站:zhan 张:zhang 章:zhang 掌:zhang " +
            "丈:zhang 招:zhao 找:zhao 照:zhao 者:zhe 这:zhe 真:zhen 针:zhen 阵:zhen 整:zheng 正:zheng 政:zheng " +
            "之:zhi 支:zhi 只:zhi 知:zhi 直:zhi 值:zhi 职:zhi 止:zhi 制:zhi 质:zhi 治:zhi 致:zhi 智:zhi 置:zhi " +
            "中:zhong 终:zhong 钟:zhong 种:zhong 重:zhong 众:zhong 州:zhou 周:zhou 舟:zhou 轴:zhou 猪:zhu 主:zhu " +
            "住:zhu 注:zhu 助:zhu 专:zhuan 转:zhuan 装:zhuang 状:zhuang 追:zhui 准:zhun 桌:zhuo 着:zhuo 资:zi " +
            "子:zi 字:zi 自:zi 总:zong 走:zou 租:zu 足:zu 族:zu 组:zu 最:zui 尊:zun 昨:zuo 左:zuo 作:zuo 坐:zuo 做:zuo ";

        private static Dictionary<char, string> Map()
        {
            if (_map != null) return _map;
            Dictionary<char, string> d = new Dictionary<char, string>();
            string[] toks = Raw.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string t in toks)
            {
                int i = t.IndexOf(':');
                if (i > 0 && i < t.Length - 1) d[t[0]] = t.Substring(i + 1);
            }
            _map = d;
            return d;
        }

        public static string Full(char c)
        {
            string v;
            if (Map().TryGetValue(c, out v)) return v;
            return null;
        }

        public static string Initial(char c)
        {
            string v = Full(c);
            return v == null ? null : v.Substring(0, 1);
        }
    }

    // ------------------------------------------------------------- 应用条目 ---
    internal sealed class AppItem
    {
        public string Name = "";
        public string LinkPath = "";
        public string Ext = "";
        public string Target = "";
        public string Arguments = "";
        public string WorkingDir = "";
        public string IconLocation = "";
        public Bitmap Icon;
        public Color GlowColor = Color.Empty;

        public string LowerName = "";
        public string LowerTarget = "";
        public string Pinyin = "";
        public string Initials = "";
        public string Aliases = "";
        public string Problem = "";      // 空 = 正常

        // ---- 库元数据（收藏 / 别名 / 分组 / 自定义名 / 最近使用）----
        public string Id = "";           // 稳定标识：link:<路径> 或 t:<kind>:<目标>
        public string Kind = "link";     // link / exe / url / folder / file
        public bool Fav;
        public string Group = "";
        public string CustomName = "";
        public string CustomAlias = "";
        public string CustomIcon = "";
        public bool Hidden;
        public bool IsCustom;            // true = 用户添加的项目（来自库，不是扫描出来的）
        public int UseCount;
        public DateTime LastUsed = DateTime.MinValue;

        public bool Ok { get { return Problem.Length == 0; } }

        // 系统特殊位置（回收站 / 控制面板 / 此电脑 …）没有 TargetPath
        public bool IsShellPlace { get { return Target.Length == 0; } }

        public string Tooltip
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine(Name);
                if (IsShellPlace) sb.AppendLine("系统位置（由外壳打开）");
                else if (Target.Length > 0) sb.AppendLine(Target + (Arguments.Length > 0 ? " " + Arguments : ""));
                if (WorkingDir.Length > 0) sb.AppendLine("起始位置: " + WorkingDir);
                if (Problem.Length > 0) sb.AppendLine("⚠ " + Problem);
                sb.Append("来源: " + LinkPath);
                return sb.ToString();
            }
        }
    }

    // ------------------------------------------------------------- 配置 ---
    internal sealed class Config
    {
        // ---- 基本 ----
        public string Dir = @".\快捷方式";
        public string Hotkey = "Ctrl+Alt+Space";
        public bool StartHidden = false;
        public bool IncludeSubdirs = false;
        public int WinX = int.MinValue, WinY = int.MinValue, WinW = 0, WinH = 0;
        public bool WinLock = false;          // true = 固定窗口大小（不可拖动改变）

        // ---- 自动发现与整合 ----
        public bool AutoImportNewApps = true;      // true = 自动识别桌面/开始菜单新装软件并加入扫描目录
        public bool AutoImportMoveDesktop = false; // false = 复制保留桌面原件；true = 移走桌面快捷方式（开始菜单始终复制）
        public bool InitialSyncDone = false;       // 首次整合是否已完成

        public string ResolvedDir
        {
            get
            {
                string d = string.IsNullOrEmpty(Dir) ? @".\快捷方式" : Dir.Trim();
                try
                {
                    if (!Path.IsPathRooted(d))
                        return Path.GetFullPath(Path.Combine(ExeDir, d));
                    return Path.GetFullPath(d);
                }
                catch { return d; }
            }
        }

        // ---- 设置项 1：关闭与启动后策略 ----
        public bool CloseToExit = false;      // true = 关闭主窗口就直接退出程序；false = 缩到托盘常驻
        public bool ExitAfterLaunch = false;  // true = 成功启动软件后自动退出启动器进程；false = 隐藏到托盘

        // ---- 设置项 2：页面排版布局 ----
        public bool LayoutAuto = true;        // true = 按窗口宽度自动算列数
        public int Columns = 7;               // LayoutAuto=false 时使用固定列数
        public int Gap = 10;                  // 网格间距（紧凑 6 / 标准 10 / 宽松 18）
        public bool ShowLabels = true;        // 图标下方是否显示名称

        // ---- 外观：0=跟随系统 1=浅色 2=深色 ----
        public Appearance Appearance = Appearance.Auto;
        public int WindowOpacity = 94;        // 75 - 100（窗口玻璃通透度百分比）

        // ---- 背景自定义：0=默认液态渐变 1=自定义颜色 2=自定义图片 ----
        public int BgMode = 0;
        public string BgColor = "#1B2E4B";    // 自定义背景色（#RRGGBB）
        public string BgImagePath = "";       // 自定义背景图片路径
        public bool BgBlur = false;           // 一键高斯模糊开关
        public int BgBlurLevel = 1;           // 模糊强度：0=柔和 1=标准 2=浓雾
        public bool HideBackground = false;   // 一键隐藏背景（图标悬浮桌面，聚焦按空格显隐搜索与导航栏）

        // ---- 设置项 3：图标大小 ----
        public int IconSize = 56;             // 24 - 128（默认放大图标减少留白）
        public int TileWidth = 0;             // 高级：手动固定格子尺寸，0 = 跟随图标大小自动算
        public int TileHeight = 0;

        // 界面上给的三档快捷值 + 滑块范围
        public const int IconSizeMin = 24;
        public const int IconSizeMax = 128;

        public static string ExeDir
        {
            get { return Path.GetDirectoryName(Application.ExecutablePath); }
        }

        public static string IniPath { get { return Path.Combine(ExeDir, "快捷启动器.ini"); } }
        public static string AliasPath { get { return Path.Combine(ExeDir, "快捷启动器.别名.txt"); } }

        public static Config Load()
        {
            Config c = new Config();
            try
            {
                if (File.Exists(IniPath))
                {
                    foreach (string line in File.ReadAllLines(IniPath, Encoding.UTF8))
                    {
                        string s = line.Trim();
                        if (s.Length == 0 || s.StartsWith("#") || s.StartsWith(";")) continue;
                        int i = s.IndexOf('=');
                        if (i <= 0) continue;
                        string k = s.Substring(0, i).Trim().ToLowerInvariant();
                        string v = s.Substring(i + 1).Trim();
                        switch (k)
                        {
                            case "dir": if (v.Length > 0) c.Dir = v; break;
                            case "hotkey": c.Hotkey = v; break;
                            case "iconsize": c.IconSize = Clamp(Int(v, c.IconSize), IconSizeMin, IconSizeMax); break;
                            case "tilewidth": c.TileWidth = Clamp(Int(v, c.TileWidth), 0, 400); break;
                            case "tileheight": c.TileHeight = Clamp(Int(v, c.TileHeight), 0, 400); break;
                            case "starthidden": c.StartHidden = Bool(v); break;
                            case "includesubdirs": c.IncludeSubdirs = Bool(v); break;
                            case "closetoexit": c.CloseToExit = Bool(v); break;
                            case "exitafterlaunch": c.ExitAfterLaunch = Bool(v); break;
                            case "layoutauto": c.LayoutAuto = Bool(v); break;
                            case "columns": c.Columns = Clamp(Int(v, c.Columns), 1, 20); break;
                            case "gap": c.Gap = Clamp(Int(v, c.Gap), 0, 48); break;
                            case "showlabels": c.ShowLabels = Bool(v); break;
                            case "appearance": c.Appearance = (Appearance)Clamp(Int(v, (int)c.Appearance), 0, 2); break;
                            case "windowopacity": c.WindowOpacity = Clamp(Int(v, c.WindowOpacity), 75, 100); break;
                            case "bgmode": c.BgMode = Clamp(Int(v, c.BgMode), 0, 2); break;
                            case "bgcolor": if (v.Length > 0) c.BgColor = v; break;
                            case "bgimagepath": c.BgImagePath = v; break;
                            case "bgblur": c.BgBlur = Bool(v); break;
                            case "bgblurlevel": c.BgBlurLevel = Clamp(Int(v, c.BgBlurLevel), 0, 2); break;
                            case "hidebackground": c.HideBackground = Bool(v); break;
                            case "winx": c.WinX = Int(v, c.WinX); break;
                            case "winy": c.WinY = Int(v, c.WinY); break;
                            case "winw": c.WinW = Int(v, c.WinW); break;
                            case "winh": c.WinH = Int(v, c.WinH); break;
                            case "winlock": c.WinLock = Bool(v); break;
                            case "autoimportnewapps": c.AutoImportNewApps = Bool(v); break;
                            case "autoimportmovedesktop": c.AutoImportMoveDesktop = Bool(v); break;
                            case "initialsyncdone": c.InitialSyncDone = Bool(v); break;
                        }
                    }
                    // 老版本 ini 里写死的格子尺寸（108/116）迁成“跟随图标大小自动算”，
                    // 否则用户在新设置面板里调图标大小，格子不会跟着变
                    if (c.TileWidth == 108 && c.TileHeight == 116) { c.TileWidth = 0; c.TileHeight = 0; }
                }
                else
                {
                    c.Save();
                }
            }
            catch { }
            return c;
        }

        public void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# 快捷启动器配置文件（用界面上的“设置”面板改也一样，改完即时生效）");
                sb.AppendLine("# Dir           要整合的快捷方式文件夹");
                sb.AppendLine("# Hotkey        全局呼出热键，Ctrl / Alt / Shift / Win 组合，如 Ctrl+Alt+Space");
                sb.AppendLine("# IconSize      图标像素大小 24-128");
                sb.AppendLine("# CloseToExit   1 = 关闭主窗口直接退出程序，0 = 缩到托盘常驻");
                sb.AppendLine("# ExitAfterLaunch 1 = 成功启动应用后自动退出启动器进程，0 = 隐藏到托盘");
                sb.AppendLine("# LayoutAuto    1 = 按窗口宽度自动排列，0 = 用下面 Columns 的固定列数");
                sb.AppendLine("# Columns       固定列数时的每行列数");
                sb.AppendLine("# Gap           网格间距（6 紧凑 / 10 标准 / 18 宽松）");
                sb.AppendLine("# ShowLabels    1 = 图标下方显示名称");
                sb.AppendLine("# TileWidth/Height  高级项：手动固定格子尺寸，0 = 跟随图标大小自动算");
                sb.AppendLine("# StartHidden   1 = 启动后只待在托盘（开机自启用）");
                sb.AppendLine("# IncludeSubdirs 1 = 同时扫描子文件夹（一层）");
                sb.AppendLine("Dir=" + (Dir ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim());
                sb.AppendLine("Hotkey=" + (Hotkey ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim());
                sb.AppendLine("IconSize=" + IconSize);
                sb.AppendLine("CloseToExit=" + (CloseToExit ? "1" : "0"));
                sb.AppendLine("ExitAfterLaunch=" + (ExitAfterLaunch ? "1" : "0"));
                sb.AppendLine("LayoutAuto=" + (LayoutAuto ? "1" : "0"));
                sb.AppendLine("Columns=" + Columns);
                sb.AppendLine("Gap=" + Gap);
                sb.AppendLine("ShowLabels=" + (ShowLabels ? "1" : "0"));
                sb.AppendLine("Appearance=" + (int)Appearance);
                sb.AppendLine("WindowOpacity=" + WindowOpacity);
                sb.AppendLine("BgMode=" + BgMode);
                sb.AppendLine("BgColor=" + (BgColor ?? "#1B2E4B").Replace('\r', ' ').Replace('\n', ' ').Trim());
                sb.AppendLine("BgImagePath=" + (BgImagePath ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim());
                sb.AppendLine("BgBlur=" + (BgBlur ? "1" : "0"));
                sb.AppendLine("BgBlurLevel=" + BgBlurLevel);
                sb.AppendLine("HideBackground=" + (HideBackground ? "1" : "0"));
                sb.AppendLine("TileWidth=" + TileWidth);
                sb.AppendLine("TileHeight=" + TileHeight);
                sb.AppendLine("StartHidden=" + (StartHidden ? "1" : "0"));
                sb.AppendLine("IncludeSubdirs=" + (IncludeSubdirs ? "1" : "0"));
                sb.AppendLine("WinX=" + WinX);
                sb.AppendLine("WinY=" + WinY);
                sb.AppendLine("WinW=" + WinW);
                sb.AppendLine("WinH=" + WinH);
                sb.AppendLine("WinLock=" + (WinLock ? "1" : "0"));
                sb.AppendLine("AutoImportNewApps=" + (AutoImportNewApps ? "1" : "0"));
                sb.AppendLine("AutoImportMoveDesktop=" + (AutoImportMoveDesktop ? "1" : "0"));
                sb.AppendLine("InitialSyncDone=" + (InitialSyncDone ? "1" : "0"));
                Lib.WriteAllTextAtomic(IniPath, sb.ToString());
            }
            catch { }
        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        private static int Int(string s, int def)
        {
            int v;
            return int.TryParse(s, out v) ? v : def;
        }

        private static bool Bool(string s)
        {
            return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s.Equals("yes", StringComparison.OrdinalIgnoreCase);
        }
    }

    // ------------------------------------------------------------- 扫描器 ---
    internal static class Scanner
    {
        private static readonly string[] Exts = { ".lnk", ".url", ".exe", ".appref-ms", ".bat", ".cmd", ".msc", ".ps1" };

        internal static bool IsSupportedExt(string ext)
        {
            return Array.IndexOf(Exts, ext) >= 0;
        }

        public static List<AppItem> Scan(Config cfg)
        {
            List<AppItem> list = new List<AppItem>();
            if (cfg == null) return list;
            string self = "";
            try { self = Path.GetFullPath(Application.ExecutablePath); }
            catch { }

            List<string> files = new List<string>();
            try
            {
                string scanDir = cfg.ResolvedDir;
                if (!string.IsNullOrEmpty(scanDir))
                {
                    if (!Directory.Exists(scanDir) && !Path.IsPathRooted((cfg.Dir ?? "").Trim()))
                    {
                        try { Directory.CreateDirectory(scanDir); } catch { }
                    }
                    if (Directory.Exists(scanDir))
                    {
                        files.AddRange(Directory.GetFiles(scanDir));
                        if (cfg.IncludeSubdirs)
                        {
                            foreach (string sub in Directory.GetDirectories(scanDir))
                            {
                                try { files.AddRange(Directory.GetFiles(sub)); }
                                catch { }
                            }
                        }
                    }
                }
            }
            catch { }

            Dictionary<string, string> aliases = LoadAliases();
            // 复用同一个 WScript.Shell COM 对象，冷扫描速度提升 5 倍以上
            Type shType = null;
            object shObj = null;
            try
            {
                shType = Type.GetTypeFromProgID("WScript.Shell");
                if (shType != null) shObj = Activator.CreateInstance(shType);
            }
            catch { shType = null; shObj = null; }

            try
            {
                foreach (string f in files)
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (Array.IndexOf(Exts, ext) < 0) continue;
                    try { if (self.Length > 0 && string.Equals(Path.GetFullPath(f), self, StringComparison.OrdinalIgnoreCase)) continue; }
                    catch { }

                    AppItem it = new AppItem();
                    it.LinkPath = f;
                    it.Ext = ext;
                    it.Kind = ext == ".lnk" ? "link" : ext.TrimStart('.');
                    it.Name = CleanName(Path.GetFileNameWithoutExtension(f));
                    if (it.Name.Length == 0) continue;

                    if (ext == ".lnk") ResolveLinkFast(it, shType, shObj);
                    else if (ext == ".url") { it.Target = f; ResolveUrlFile(it); }
                    else it.Target = f;

                    if (!it.IsShellPlace && it.Target.Length > 0)
                    {
                        bool exists = false;
                        try
                        {
                            string expanded = Environment.ExpandEnvironmentVariables(it.Target);
                            exists = File.Exists(expanded) || Directory.Exists(expanded);
                        }
                        catch { }
                        if (!exists) it.Problem = "目标不存在（可能已卸载或盘符变动）";
                    }
                    else if (it.IsShellPlace && ext == ".lnk")
                    {
                        // 回收站 / 控制面板 / 此电脑 / MSIX 商店应用这类 .lnk 没有 TargetPath，属于正常情况
                        it.Problem = "";
                    }

                    list.Add(it);
                }
            }
            finally
            {
                if (shObj != null) { try { Marshal.ReleaseComObject(shObj); } catch { } }
            }

            // 追加用户添加的项目（文件 / 文件夹 / 网址）
            list.AddRange(Lib.CustomItems());

            return FinalizeList(list, aliases);
        }

        internal static List<AppItem> FinalizeList(List<AppItem> list, Dictionary<string, string> aliases)
        {
            if (aliases == null) aliases = LoadAliases();
            // 统一套用库里的元数据，并剔除被隐藏的项目
            List<AppItem> visible = new List<AppItem>();
            foreach (AppItem it in list)
            {
                if (it.Id.Length == 0) it.Id = Lib.IdOf(it);
                Lib.Apply(it);
                if (it.Hidden) continue;
                BuildKeywords(it, aliases);
                visible.Add(it);
            }

            // 默认顺序：收藏优先，其次名称
            visible.Sort(delegate(AppItem a, AppItem b)
            {
                if (a.Fav != b.Fav) return a.Fav ? -1 : 1;
                int c = string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
                if (c != 0) return c;
                return string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
            });
            return visible;
        }

        internal static void ResolveLinkFast(AppItem it, Type shType, object shObj)
        {
            if (shType == null || shObj == null) { ResolveLink(it); return; }
            object lk = null;
            try
            {
                lk = shType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shObj, new object[] { it.LinkPath });
                Type lt = lk.GetType();
                it.Target = Str(lt, lk, "TargetPath");
                it.Arguments = Str(lt, lk, "Arguments");
                it.WorkingDir = Str(lt, lk, "WorkingDirectory");
                it.IconLocation = Str(lt, lk, "IconLocation");
            }
            catch (Exception ex)
            {
                it.Problem = "解析快捷方式失败: " + ex.Message;
            }
            finally
            {
                if (lk != null) { try { Marshal.ReleaseComObject(lk); } catch { } }
            }
        }

        // "回收站 - 快捷方式" -> "回收站"
        internal static string CleanName(string n)
        {
            string s = n.Trim();
            string[] tails = { " - 快捷方式", " - Shortcut", " 的快捷方式" };
            foreach (string t in tails)
            {
                if (s.EndsWith(t, StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(0, s.Length - t.Length).Trim();
                    break;
                }
            }
            return s;
        }

        internal static void ResolveLink(AppItem it)
        {
            object sh = null, lk = null;
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) { it.Problem = "无法创建 WScript.Shell，快捷方式无法解析"; return; }
                sh = Activator.CreateInstance(t);
                lk = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { it.LinkPath });
                Type lt = lk.GetType();
                it.Target = Str(lt, lk, "TargetPath");
                it.Arguments = Str(lt, lk, "Arguments");
                it.WorkingDir = Str(lt, lk, "WorkingDirectory");
                it.IconLocation = Str(lt, lk, "IconLocation");
            }
            catch (Exception ex)
            {
                it.Problem = "解析快捷方式失败: " + ex.Message;
            }
            finally
            {
                if (lk != null) { try { Marshal.ReleaseComObject(lk); } catch { } }
                if (sh != null) { try { Marshal.ReleaseComObject(sh); } catch { } }
            }
        }

        private static void ResolveUrlFile(AppItem it)
        {
            try
            {
                string iconFile = "";
                string iconIdx = "0";
                foreach (string raw in File.ReadAllLines(it.LinkPath))
                {
                    string s = raw.Trim();
                    int eq = s.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = s.Substring(0, eq).Trim();
                    string v = s.Substring(eq + 1).Trim();
                    if (string.Equals(k, "IconFile", StringComparison.OrdinalIgnoreCase)) iconFile = v;
                    else if (string.Equals(k, "IconIndex", StringComparison.OrdinalIgnoreCase)) iconIdx = v;
                }
                if (iconFile.Length > 0) it.IconLocation = iconFile + "," + iconIdx;
            }
            catch { }
        }

        private static string Str(Type t, object o, string prop)
        {
            try
            {
                object v = t.InvokeMember(prop, System.Reflection.BindingFlags.GetProperty, null, o, null);
                return v == null ? "" : v.ToString();
            }
            catch { return ""; }
        }

        private static Dictionary<string, string> LoadAliases()
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            try
            {
                string[] lines;
                if (!File.Exists(Config.AliasPath))
                {
                    try { File.WriteAllText(Config.AliasPath, DefaultAliases, Encoding.UTF8); } catch { }
                    lines = DefaultAliases.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                }
                else
                {
                    lines = File.ReadAllLines(Config.AliasPath, Encoding.UTF8);
                }
                foreach (string line in lines)
                {
                    string s = line.Trim();
                    if (s.Length == 0 || s.StartsWith("#")) continue;
                    int i = s.IndexOf('=');
                    if (i <= 0) continue;
                    string key = s.Substring(0, i).Trim().ToLowerInvariant();
                    string val = s.Substring(i + 1).Trim().ToLowerInvariant();
                    if (key.Length > 0) d[key] = val;
                }
            }
            catch { }
            return d;
        }

        private const string DefaultAliases =
            "# 别名表：左边写应用名里的关键词，右边写你想要的其他搜索词（逗号分隔）\n" +
            "# 拼音首字母是自动支持的，这里只补特殊叫法，例如：\n" +
            "微信=wx,weixin,wechat\n" +
            "原神=ys,genshin,yuanshen\n" +
            "明日方舟=mrfz,arknights\n" +
            "米哈游启动器=mhy,mihoyo\n" +
            "鹰角启动器=yj,hypergryph\n" +
            "腾讯会议=txhy,wemeet\n" +
            "华硕大厅=hsdt,asus\n" +
            "嘉立创=eda,lceda,jlc\n" +
            "回收站=recycle,rb\n" +
            "控制面板=control,panel\n" +
            "此电脑=computer,pc,thispc\n";

        private static void BuildKeywords(AppItem it, Dictionary<string, string> aliases)
        {
            it.LowerName = it.Name.ToLowerInvariant();
            string targetFile = "";
            if (it.Kind != "url" && !string.IsNullOrEmpty(it.Target))
            {
                try { targetFile = Path.GetFileNameWithoutExtension(it.Target) ?? ""; }
                catch { }
            }
            it.LowerTarget = (it.Target + (targetFile.Length > 0 ? " " + targetFile : "")).ToLowerInvariant();

            StringBuilder full = new StringBuilder();
            StringBuilder ini = new StringBuilder();
            foreach (char c in it.Name)
            {
                string p = Py.Full(c);
                if (p != null)
                {
                    full.Append(p);
                    ini.Append(p.Substring(0, 1));
                }
                else if (char.IsLetterOrDigit(c))
                {
                    full.Append(char.ToLowerInvariant(c));
                    ini.Append(char.ToLowerInvariant(c));
                }
            }
            it.Pinyin = full.ToString();
            it.Initials = ini.ToString();

            StringBuilder al = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in aliases)
            {
                if (it.LowerName.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    it.LowerTarget.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    al.Append(' ').Append(kv.Value);
                }
            }
            it.Aliases = al.ToString().Trim();
            // 自定义别名（库里的 Alias）同样参与搜索
            if (it.CustomAlias.Length > 0)
                it.Aliases = (it.Aliases + " " + it.CustomAlias.ToLowerInvariant()).Trim();
        }

        // ------------------------------------------------------------ 搜索 ---
        public static List<AppItem> Filter(List<AppItem> all, string query)
        {
            List<AppItem> res = new List<AppItem>();
            string q = (query ?? "").Trim().ToLowerInvariant();
            if (q.Length == 0)
            {
                res.AddRange(all);
                return res;
            }
            string[] toks = q.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            List<int> scores = new List<int>();
            foreach (AppItem it in all)
            {
                int total = 0;
                bool bad = false;
                foreach (string t in toks)
                {
                    int s = Score(it, t);
                    if (s < 0) { bad = true; break; }
                    total += s;
                }
                if (bad) continue;
                res.Add(it);
                scores.Add(total);
            }
            // 稳定排序：分数高的在前
            for (int i = 1; i < res.Count; i++)
            {
                AppItem ai = res[i]; int si = scores[i]; int j = i - 1;
                while (j >= 0 && scores[j] < si)
                {
                    res[j + 1] = res[j]; scores[j + 1] = scores[j]; j--;
                }
                res[j + 1] = ai; scores[j + 1] = si;
            }
            return res;
        }

        // Plan §P0.2 的排序优先级：完整名称 > 别名 > 名称开头 > 拼音/首字母开头
        // > 名称包含 > 别名包含 > 首字母包含 > 拼音包含 > 路径包含；
        // 收藏 / 最近使用 / 使用频率只作为同一档位内的加权（不会让弱匹配压过强匹配）。
        private static int Score(AppItem it, string t)
        {
            int tier;
            if (it.LowerName == t) tier = 10;
            else if (ExactAlias(it, t)) tier = 9;
            else if (it.LowerName.StartsWith(t, StringComparison.Ordinal)) tier = 8;
            else if (it.Initials.StartsWith(t, StringComparison.Ordinal)) tier = 7;
            else if (it.LowerName.IndexOf(t, StringComparison.Ordinal) >= 0) tier = 6;
            else if (it.Aliases.IndexOf(t, StringComparison.Ordinal) >= 0) tier = 5;
            else if (it.Initials.IndexOf(t, StringComparison.Ordinal) >= 0) tier = 4;
            else if (it.Pinyin.IndexOf(t, StringComparison.Ordinal) >= 0) tier = 3;
            else if (it.LowerTarget.IndexOf(t, StringComparison.Ordinal) >= 0) tier = 2;
            else return -1;

            int score = tier * 1000;
            if (it.Fav) score += 120;
            if (Lib.UseHistory)
            {
                if (it.LastUsed != DateTime.MinValue)
                {
                    double days = (DateTime.Now - it.LastUsed).TotalDays;
                    if (days < 1) score += 60;
                    else if (days < 7) score += 30;
                    else if (days < 30) score += 15;
                }
                score += Math.Min(40, it.UseCount * 4);
            }
            return score;
        }

        private static readonly char[] AliasSeps = { ' ', ',', '，', ';', '；', '\t' };

        private static bool ExactAlias(AppItem it, string t)
        {
            if (it.Aliases.Length == 0) return false;
            foreach (string a in it.Aliases.Split(AliasSeps, StringSplitOptions.RemoveEmptyEntries))
                if (a == t) return true;
            return false;
        }
    }

    // --------------------------------------------------------------- 图标 ---
    internal static class Icons
    {
        private static readonly object _lock = new object();
        private static readonly Dictionary<string, Bitmap> _cache = new Dictionary<string, Bitmap>();

        // 运行时清缓存仅解除字典引用，不强行 Dispose 正在屏幕绘制中的 Bitmap（彻底避免 TextureBrush 参数无效崩溃）
        public static void ClearCache()
        {
            lock (_lock)
            {
                _cache.Clear();
            }
        }

        // 仅程序完全退出后统一释放残留句柄
        public static void DisposeAllOnExit()
        {
            lock (_lock)
            {
                foreach (Bitmap bmp in _cache.Values)
                {
                    if (bmp != null) { try { bmp.Dispose(); } catch { } }
                }
                _cache.Clear();
            }
        }

        public static Bitmap For(AppItem it, int size)
        {
            if (size <= 0) size = 32;
            string key = (it.IconLocation ?? "") + "|" + (it.Target ?? "") + "|" + it.LinkPath + "|" + (it.CustomIcon ?? "") + "|" + size;
            Bitmap b;
            lock (_lock)
            {
                if (_cache.TryGetValue(key, out b)) return b;
            }

            bool isWebUrl = it.IsCustom && it.Kind == "url";
            IntPtr h = IntPtr.Zero;

            // 0) 用户指定的自定义图标
            if (!string.IsNullOrEmpty(it.CustomIcon) && File.Exists(it.CustomIcon)) h = Extract(it.CustomIcon, 0, size);

            // 1) 快捷方式自带的图标位置（含 .lnk 和 .url 的 IconFile，可带索引与环境变量）
            if (h == IntPtr.Zero && !string.IsNullOrEmpty(it.IconLocation))
            {
                string file = it.IconLocation;
                int idx = 0;
                int comma = file.LastIndexOf(',');
                if (comma > 1)
                {
                    int parsed;
                    if (int.TryParse(file.Substring(comma + 1).Trim(), out parsed)) { idx = parsed; file = file.Substring(0, comma).Trim(); }
                }
                file = file.Trim().Trim('"');
                if (file.Length > 0)
                {
                    try { file = Environment.ExpandEnvironmentVariables(file); } catch { }
                    if (File.Exists(file)) h = Extract(file, idx, size);
                }
            }

            // 2) 目标程序自身的图标
            if (h == IntPtr.Zero && it.Target.Length > 0 && !isWebUrl)
            {
                string target = it.Target;
                try { target = Environment.ExpandEnvironmentVariables(target); } catch { }
                if (File.Exists(target)) h = Extract(target, 0, size);
            }

            if (h != IntPtr.Zero)
            {
                try
                {
                    using (Icon ico = Icon.FromHandle(h))
                    using (Bitmap raw = ico.ToBitmap())
                    {
                        b = Resize(raw, size);
                    }
                }
                catch { b = null; }
                finally { Native.DestroyIcon(h); }
                if (b != null)
                {
                    lock (_lock) { _cache[key] = b; }
                    return b;
                }
            }

            // 3) 优先通过 IShellLinkW.GetIDList -> AUMID (shell:AppsFolder\<AUMID>) / IShellItemImageFactory
            //    完美解决 MSIX/商店应用（ChatGPT、Claude、Watt Toolkit 等）更新重启后旧版本路径失效变白纸的问题，
            //    且直接针对目标项提取，天然无左下角小箭头！
            if (!isWebUrl)
            {
                if (string.Equals(it.Ext, ".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(it.LinkPath))
                    b = ShellLinkTargetImage(it.LinkPath, size);
                if (b == null && !string.IsNullOrEmpty(it.Target))
                    b = ShellPathImage(it.Target, size);
                if (b == null) b = ShellBitmapNoOverlay(it.Target, size);
                if (b == null) b = ShellBitmapNoOverlay(it.LinkPath, size);
            }

            if (b == null)
            {
                if (isWebUrl)
                {
                    // 自定义网址项交由 GridView 的 PaintKindGlyph 绘制语义图标
                    return null;
                }
                b = DefaultFallback(size);
            }
            lock (_lock) { _cache[key] = b; }
            return b;
        }

        private static Bitmap DefaultFallback(int size)
        {
            using (Bitmap raw = SystemIcons.Application.ToBitmap())
                return Resize(raw, size);
        }

        private static IntPtr Extract(string file, int index, int size)
        {
            if (string.IsNullOrEmpty(file)) return IntPtr.Zero;
            try
            {
                IntPtr[] hs = new IntPtr[1];
                int[] ids = new int[1];
                uint n = Native.PrivateExtractIcons(file, index, size, size, hs, ids, 1, 0);
                if (n > 0 && hs[0] != IntPtr.Zero) return hs[0];
            }
            catch { }
            return IntPtr.Zero;
        }

        // 通过 IShellLinkW.GetIDList 提取目标项的高清原生透明图标：
        // 若存在 AppUserModelID（MSIX/商店应用），一律走 shell:AppsFolder\<AUMID> 实时解析最新已安装版本，
        // 彻底杜绝应用更新/系统重启后旧版 PIDL 失效导致的白纸图标！
        private static Bitmap ShellLinkTargetImage(string lnkPath, int size)
        {
            if (string.IsNullOrEmpty(lnkPath) || !File.Exists(lnkPath)) return null;
            Native.IShellLinkW sl = null;
            IntPtr pidl = IntPtr.Zero;
            Native.IShellItem2 si2 = null;
            Native.IShellItemImageFactory fac = null;
            try
            {
                sl = (Native.IShellLinkW)new Native.ShellLinkCoClass();
                ((Native.IPersistFile)sl).Load(lnkPath, 0);
                sl.GetIDList(out pidl);
                if (pidl == IntPtr.Zero) return null;

                Guid iidFac = Native.IID_IShellItemImageFactory;

                // 1) 优先读取 PKEY_AppUserModel_ID，用实时 shell:AppsFolder\<AUMID> 绕开过期的旧版本包路径
                string aumid = null;
                try
                {
                    Guid iid2 = Native.IID_IShellItem2;
                    if (Native.SHCreateItem2FromIDList(pidl, ref iid2, out si2) == 0 && si2 != null)
                    {
                        Native.PROPERTYKEY pk = Native.PKEY_AppUserModel_ID;
                        string val;
                        if (si2.GetString(ref pk, out val) == 0 && !string.IsNullOrEmpty(val))
                            aumid = val.Trim();
                    }
                }
                catch { }

                if (!string.IsNullOrEmpty(aumid))
                {
                    if (Native.SHCreateItemFromParsingName("shell:AppsFolder\\" + aumid, IntPtr.Zero, ref iidFac, out fac) != 0)
                        fac = null;
                }

                // 2) 非 MSIX 项（此电脑 / 回收站 / 控制面板 / 文件夹等）直接用目标 PIDL
                if (fac == null)
                {
                    if (Native.SHCreateItemFromIDList(pidl, ref iidFac, out fac) != 0 || fac == null)
                        return null;
                }

                int ask = Math.Max(size, 96);
                Native.SHELL_SIZE sz = new Native.SHELL_SIZE { cx = ask, cy = ask };
                IntPtr hbm;
                // 0x05 = SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY
                int hr = fac.GetImage(sz, 0x05, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) hr = fac.GetImage(sz, 0x01, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                try
                {
                    using (Bitmap raw = HBitmapToAlphaBitmap(hbm))
                        return raw != null ? Resize(raw, size) : null;
                }
                finally { Native.DeleteObject(hbm); }
            }
            catch { return null; }
            finally
            {
                if (fac != null) { try { Marshal.ReleaseComObject(fac); } catch { } }
                if (si2 != null) { try { Marshal.ReleaseComObject(si2); } catch { } }
                if (pidl != IntPtr.Zero) { try { Marshal.FreeCoTaskMem(pidl); } catch { } }
                if (sl != null) { try { Marshal.ReleaseComObject(sl); } catch { } }
            }
        }

        private static Bitmap ShellPathImage(string path, int size)
        {
            if (string.IsNullOrEmpty(path)) return null;
            Native.IShellItemImageFactory fac = null;
            try
            {
                string expanded = path;
                try { expanded = Environment.ExpandEnvironmentVariables(path); } catch { }
                if (!File.Exists(expanded) && !Directory.Exists(expanded)) return null;

                Guid iid = Native.IID_IShellItemImageFactory;
                if (Native.SHCreateItemFromParsingName(expanded, IntPtr.Zero, ref iid, out fac) != 0 || fac == null) return null;

                int ask = Math.Max(size, 96);
                Native.SHELL_SIZE sz = new Native.SHELL_SIZE { cx = ask, cy = ask };
                IntPtr hbm;
                int hr = fac.GetImage(sz, 0x05, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                try
                {
                    using (Bitmap raw = HBitmapToAlphaBitmap(hbm))
                        return raw != null ? Resize(raw, size) : null;
                }
                finally { Native.DeleteObject(hbm); }
            }
            catch { return null; }
            finally
            {
                if (fac != null) { try { Marshal.ReleaseComObject(fac); } catch { } }
            }
        }

        private static Bitmap HBitmapToAlphaBitmap(IntPtr hbm)
        {
            Native.GDI_BITMAP bm;
            if (Native.GetObject(hbm, Marshal.SizeOf(typeof(Native.GDI_BITMAP)), out bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0)
                return null;
            int w = bm.bmWidth, h = bm.bmHeight;
            Native.BITMAPINFOHEADER bih = new Native.BITMAPINFOHEADER();
            bih.biSize = Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bih.biWidth = w;
            bih.biHeight = -h; // top-down DIB
            bih.biPlanes = 1;
            bih.biBitCount = 32;
            bih.biCompression = 0; // BI_RGB

            byte[] bits = new byte[w * h * 4];
            IntPtr dc = Native.GetDC(IntPtr.Zero);
            try
            {
                if (Native.GetDIBits(dc, hbm, 0, (uint)h, bits, ref bih, 0) == 0) return null;
            }
            finally { Native.ReleaseDC(IntPtr.Zero, dc); }

            bool hasAlpha = false;
            for (int i = 3; i < bits.Length; i += 4) if (bits[i] != 0) { hasAlpha = true; break; }
            if (!hasAlpha) for (int i = 3; i < bits.Length; i += 4) bits[i] = 255;

            Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            System.Drawing.Imaging.BitmapData bd = bmp.LockBits(
                new Rectangle(0, 0, w, h),
                System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try { Marshal.Copy(bits, 0, bd.Scan0, bits.Length); }
            finally { bmp.UnlockBits(bd); }
            return bmp;
        }

        // 通过 SHGFI_SYSICONINDEX + SHGetImageList + IImageList.GetIcon(ILD_TRANSPARENT)
        // 获取不带快捷方式小箭头叠加层的纯净高分辨率图标
        private static Bitmap ShellBitmapNoOverlay(string path, int size)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                string expanded = path;
                try { expanded = Environment.ExpandEnvironmentVariables(path); } catch { }
                if (!File.Exists(expanded) && !Directory.Exists(expanded)) return null;

                Native.SHFILEINFO shi = new Native.SHFILEINFO();
                IntPtr r = Native.SHGetFileInfo(expanded, 0, ref shi,
                    (uint)Marshal.SizeOf(typeof(Native.SHFILEINFO)), Native.SHGFI_SYSICONINDEX);
                if (r != IntPtr.Zero)
                {
                    // 大尺寸优先取 256px (SHIL_JUMBO)；若系统仅把小图标放在左上角则退回 48px (SHIL_EXTRALARGE)
                    if (size > 48)
                    {
                        Bitmap jumbo = ExtractFromSysImageList(shi.iIcon, Native.SHIL_JUMBO);
                        if (jumbo != null)
                        {
                            bool smallInCorner = IsTopLeftSmallIcon(jumbo);
                            if (!smallInCorner)
                            {
                                Bitmap resized = Resize(jumbo, size);
                                jumbo.Dispose();
                                return resized;
                            }
                            jumbo.Dispose();
                        }
                    }

                    Bitmap xl = ExtractFromSysImageList(shi.iIcon, Native.SHIL_EXTRALARGE);
                    if (xl == null) xl = ExtractFromSysImageList(shi.iIcon, Native.SHIL_LARGE);
                    if (xl != null)
                    {
                        Bitmap resized = Resize(xl, size);
                        xl.Dispose();
                        return resized;
                    }
                }

                // 兜底：极端环境 SHGetImageList 不可用时回退旧接口
                shi = new Native.SHFILEINFO();
                r = Native.SHGetFileInfo(expanded, 0, ref shi,
                    (uint)Marshal.SizeOf(typeof(Native.SHFILEINFO)), Native.SHGFI_ICON | Native.SHGFI_LARGEICON);
                if (r != IntPtr.Zero && shi.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        using (Icon ico = Icon.FromHandle(shi.hIcon))
                        using (Bitmap raw = ico.ToBitmap())
                            return Resize(raw, size);
                    }
                    finally { Native.DestroyIcon(shi.hIcon); }
                }
            }
            catch { }
            return null;
        }

        private static Bitmap ExtractFromSysImageList(int iconIndex, int shil)
        {
            Native.IImageList iml = null;
            try
            {
                Guid iid = Native.IID_IImageList;
                if (Native.SHGetImageList(shil, ref iid, out iml) != 0 || iml == null) return null;
                IntPtr hIcon;
                if (iml.GetIcon(iconIndex, Native.ILD_TRANSPARENT, out hIcon) == 0 && hIcon != IntPtr.Zero)
                {
                    try
                    {
                        using (Icon ico = Icon.FromHandle(hIcon))
                            return ico.ToBitmap();
                    }
                    finally { Native.DestroyIcon(hIcon); }
                }
            }
            catch { }
            finally
            {
                if (iml != null) { try { Marshal.ReleaseComObject(iml); } catch { } }
            }
            return null;
        }

        // 检测 SHIL_JUMBO (256x256) 是否只是把 32/48px 旧图标贴在左上角而其余区域全透明
        private static bool IsTopLeftSmallIcon(Bitmap bmp)
        {
            if (bmp == null || bmp.Width < 128 || bmp.Height < 128) return false;
            try
            {
                System.Drawing.Imaging.BitmapData bd = bmp.LockBits(
                    new Rectangle(0, 0, bmp.Width, bmp.Height),
                    System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    int w = bmp.Width, h = bmp.Height;
                    int stride = bd.Stride;
                    byte[] buf = new byte[Math.Abs(stride) * h];
                    Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                    int cutoffX = 72, cutoffY = 72;
                    for (int y = 0; y < h; y += 2)
                    {
                        int row = y * Math.Abs(stride);
                        int startX = y < cutoffY ? cutoffX : 0;
                        for (int x = startX; x < w; x += 2)
                        {
                            if (buf[row + x * 4 + 3] > 12) return false;
                        }
                    }
                    return true;
                }
                finally { bmp.UnlockBits(bd); }
            }
            catch { return false; }
        }

        public static Bitmap Resize(Bitmap src, int size)
        {
            Bitmap dst = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dst))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.Clear(Color.Transparent);
                g.DrawImage(src, new Rectangle(0, 0, size, size));
            }
            return dst;
        }

        // 采样图标主色（偏饱和像素优先），用于卡片背后的 Apple 环境光晕
        public static Color DominantColor(Bitmap bmp)
        {
            if (bmp == null) return Color.Empty;
            try
            {
                System.Drawing.Imaging.BitmapData bd = bmp.LockBits(
                    new Rectangle(0, 0, bmp.Width, bmp.Height),
                    System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    int w = bmp.Width, h = bmp.Height;
                    int stride = Math.Abs(bd.Stride);
                    byte[] buf = new byte[stride * h];
                    Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                    double sr = 0, sg = 0, sb = 0, sw = 0;
                    int step = Math.Max(1, Math.Min(w, h) / 16);
                    for (int y = 0; y < h; y += step)
                    {
                        int row = y * stride;
                        for (int x = 0; x < w; x += step)
                        {
                            int off = row + x * 4;
                            byte b = buf[off], g = buf[off + 1], r = buf[off + 2], a = buf[off + 3];
                            if (a < 100) continue;
                            int max = Math.Max(r, Math.Max(g, b));
                            int min = Math.Min(r, Math.Min(g, b));
                            int sat = max - min;
                            // 过滤纯白/纯黑中性背景，突出图标品牌色
                            double weight = (sat > 24 ? (sat / 255.0) * 3.0 + 0.4 : 0.08) * (a / 255.0);
                            sr += r * weight; sg += g * weight; sb += b * weight; sw += weight;
                        }
                    }
                    if (sw <= 0.01) return Color.Empty;
                    int ar = Math.Max(0, Math.Min(255, (int)Math.Round(sr / sw)));
                    int ag = Math.Max(0, Math.Min(255, (int)Math.Round(sg / sw)));
                    int ab = Math.Max(0, Math.Min(255, (int)Math.Round(sb / sw)));
                    return Color.FromArgb(255, ar, ag, ab);
                }
                finally { bmp.UnlockBits(bd); }
            }
            catch { return Color.Empty; }
        }
    }

    // --------------------------------------------------- 极速本地缓存（秒开） ---
    internal sealed class CachedFileStamp
    {
        public long WriteTicks;
        public long Length;
        public AppItem Item;
    }

    internal static class QuickCache
    {
        private const int Magic = 0x33434C51; // "QLC3"（升级版本号以自动淘汰旧白纸缓存）
        private static readonly object _saveLock = new object();

        public static string CachePath { get { return Path.Combine(Config.ExeDir, "快捷启动器.cache"); } }

        public static bool TryLoad(Config cfg, int iconSize, out List<AppItem> visible, out Dictionary<string, CachedFileStamp> stamps)
        {
            visible = null;
            stamps = null;
            if (cfg == null) return false;
            string p = CachePath;
            if (!File.Exists(p)) return false;

            try
            {
                using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (BinaryReader br = new BinaryReader(fs, Encoding.UTF8))
                {
                    if (br.ReadInt32() != Magic) return false;
                    string savedDir = br.ReadString();
                    bool savedSub = br.ReadBoolean();
                    int savedIconSize = br.ReadInt32();
                    if (!string.Equals(savedDir, cfg.ResolvedDir, StringComparison.OrdinalIgnoreCase) || savedSub != cfg.IncludeSubdirs)
                        return false;

                    int count = br.ReadInt32();
                    if (count < 0 || count > 5000) return false;

                    bool sizeMatch = (savedIconSize == iconSize);
                    List<AppItem> list = new List<AppItem>(count);
                    Dictionary<string, CachedFileStamp> map = new Dictionary<string, CachedFileStamp>(StringComparer.OrdinalIgnoreCase);

                    for (int i = 0; i < count; i++)
                    {
                        AppItem it = new AppItem();
                        it.LinkPath = br.ReadString();
                        long ticks = br.ReadInt64();
                        long len = br.ReadInt64();
                        it.Ext = br.ReadString();
                        it.Kind = br.ReadString();
                        it.Name = br.ReadString();
                        it.Target = br.ReadString();
                        it.Arguments = br.ReadString();
                        it.WorkingDir = br.ReadString();
                        it.IconLocation = br.ReadString();
                        it.Problem = br.ReadString();
                        int glowArgb = br.ReadInt32();
                        if (glowArgb != 0) it.GlowColor = Color.FromArgb(glowArgb);
                        int pngLen = br.ReadInt32();
                        if (pngLen > 0 && pngLen < 2 * 1024 * 1024)
                        {
                            byte[] png = br.ReadBytes(pngLen);
                            if (sizeMatch && png.Length == pngLen)
                            {
                                it.Icon = DecodePng(png);
                            }
                        }
                        else if (pngLen > 0)
                        {
                            fs.Seek(pngLen, SeekOrigin.Current);
                        }

                        list.Add(it);
                        if (!string.IsNullOrEmpty(it.LinkPath))
                        {
                            CachedFileStamp st = new CachedFileStamp();
                            st.WriteTicks = ticks;
                            st.Length = len;
                            st.Item = it;
                            map[it.LinkPath] = st;
                        }
                    }

                    list.AddRange(Lib.CustomItems());
                    visible = Scanner.FinalizeList(list, null);
                    stamps = map;
                    return true;
                }
            }
            catch
            {
                visible = null;
                stamps = null;
                return false;
            }
        }

        public static bool HasDirectoryChanged(Config cfg, Dictionary<string, CachedFileStamp> stamps)
        {
            if (cfg == null || stamps == null) return true;
            try
            {
                string scanDir = cfg.ResolvedDir;
                if (string.IsNullOrEmpty(scanDir) || !Directory.Exists(scanDir)) return stamps.Count > 0;
                string self = "";
                try { self = Path.GetFullPath(Application.ExecutablePath); } catch { }

                int matched = 0;
                DirectoryInfo root = new DirectoryInfo(scanDir);
                List<FileInfo> files = new List<FileInfo>(root.GetFiles());
                if (cfg.IncludeSubdirs)
                {
                    foreach (DirectoryInfo sub in root.GetDirectories())
                    {
                        try { files.AddRange(sub.GetFiles()); } catch { }
                    }
                }

                for (int i = 0; i < files.Count; i++)
                {
                    FileInfo fi = files[i];
                    string ext = fi.Extension.ToLowerInvariant();
                    if (!Scanner.IsSupportedExt(ext)) continue;
                    if (self.Length > 0 && string.Equals(fi.FullName, self, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Scanner.CleanName(Path.GetFileNameWithoutExtension(fi.Name)).Length == 0) continue;

                    CachedFileStamp st;
                    if (!stamps.TryGetValue(fi.FullName, out st)) return true;
                    if (st.WriteTicks != fi.LastWriteTimeUtc.Ticks || st.Length != fi.Length) return true;
                    if (st.Item == null || st.Item.Icon == null) return true;
                    matched++;
                }
                return matched != stamps.Count;
            }
            catch { return true; }
        }

        public static void SaveAsync(Config cfg, int iconSize, List<AppItem> items)
        {
            if (cfg == null || items == null) return;
            string dir = cfg.ResolvedDir;
            bool sub = cfg.IncludeSubdirs;
            // 在 UI 线程快速快照待序列化的数据（复制轻量字段与图标 PNG 字节），避免跨线程访问 Bitmap
            List<byte[]> pngList = new List<byte[]>(items.Count);
            List<AppItem> snap = new List<AppItem>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                AppItem it = items[i];
                if (it.IsCustom || string.IsNullOrEmpty(it.LinkPath)) continue;
                snap.Add(it);
                pngList.Add(EncodePng(it.Icon));
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                lock (_saveLock)
                {
                    try
                    {
                        string tmp = CachePath + ".tmp";
                        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                        using (BinaryWriter bw = new BinaryWriter(fs, Encoding.UTF8))
                        {
                            bw.Write(Magic);
                            bw.Write(dir ?? "");
                            bw.Write(sub);
                            bw.Write(iconSize);
                            bw.Write(snap.Count);

                            for (int i = 0; i < snap.Count; i++)
                            {
                                AppItem it = snap[i];
                                long ticks = 0, len = 0;
                                try
                                {
                                    FileInfo fi = new FileInfo(it.LinkPath);
                                    if (fi.Exists) { ticks = fi.LastWriteTimeUtc.Ticks; len = fi.Length; }
                                }
                                catch { }

                                bw.Write(it.LinkPath ?? "");
                                bw.Write(ticks);
                                bw.Write(len);
                                bw.Write(it.Ext ?? "");
                                bw.Write(it.Kind ?? "");
                                bw.Write(it.Name ?? "");
                                bw.Write(it.Target ?? "");
                                bw.Write(it.Arguments ?? "");
                                bw.Write(it.WorkingDir ?? "");
                                bw.Write(it.IconLocation ?? "");
                                bw.Write(it.Problem ?? "");
                                bw.Write(it.GlowColor.IsEmpty ? 0 : it.GlowColor.ToArgb());
                                byte[] png = pngList[i];
                                if (png != null && png.Length > 0)
                                {
                                    bw.Write(png.Length);
                                    bw.Write(png);
                                }
                                else bw.Write(0);
                            }
                        }
                        if (File.Exists(CachePath)) File.Delete(CachePath);
                        File.Move(tmp, CachePath);
                    }
                    catch { }
                }
            });
        }

        private static byte[] EncodePng(Bitmap bmp)
        {
            if (bmp == null) return null;
            try
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }

        private static Bitmap DecodePng(byte[] data)
        {
            if (data == null || data.Length == 0) return null;
            try
            {
                using (MemoryStream ms = new MemoryStream(data))
                using (Image img = Image.FromStream(ms, false, false))
                {
                    Bitmap dst = new Bitmap(img.Width, img.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(dst))
                    {
                        g.Clear(Color.Transparent);
                        g.DrawImageUnscaled(img, 0, 0);
                    }
                    return dst;
                }
            }
            catch { return null; }
        }
    }

    // ------------------------------------------------------------- 启动器 ---
    internal static class Launcher
    {
        public const string CancelledResult = "__USER_CANCELLED__";

        private static readonly Dictionary<string, string> ShellPlaces = new Dictionary<string, string>
        {
            { "回收站", "shell:RecycleBinFolder" },
            { "控制面板", "shell:ControlPanelFolder" },
            { "此电脑", "shell:MyComputerFolder" },
            { "计算机", "shell:MyComputerFolder" },
            { "网络", "shell:NetworkPlacesFolder" },
            { "用户", "shell:UserProfilesFolder" },
        };

        private static bool IsUserCancelled(Exception ex)
        {
            System.ComponentModel.Win32Exception wex = ex as System.ComponentModel.Win32Exception;
            return wex != null && wex.NativeErrorCode == 1223;
        }

        // 成功返回 null，用户取消 UAC 返回 CancelledResult，失败返回给用户看的原因
        public static string Open(AppItem it, bool asAdmin)
        {
            List<string> errors = new List<string>();

            // 自定义网址项：严格限制为 http:// 或 https://，防止导入库或手改目标注入危险协议/命令
            if (it.IsCustom && it.Kind == "url")
            {
                if (!Lib.IsSafeUrl(it.Target))
                    return "网址无效（出于安全考虑，仅支持 http:// 或 https:// 链接）。";
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(it.Target.Trim());
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return null;
                }
                catch (Exception ex)
                {
                    if (IsUserCancelled(ex)) return CancelledResult;
                    return "打开网址失败：" + ex.Message;
                }
            }

            if (it.Problem.Length == 0 || !it.Problem.StartsWith("目标不存在"))
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(it.LinkPath);
                    psi.UseShellExecute = true;
                    string wd = it.WorkingDir.Length > 0 && Directory.Exists(it.WorkingDir) ? it.WorkingDir : SafeDir(it.LinkPath);
                    if (wd != null) psi.WorkingDirectory = wd;
                    if (asAdmin) psi.Verb = "runas";
                    Process.Start(psi);
                    return null;
                }
                catch (Exception ex)
                {
                    if (IsUserCancelled(ex)) return CancelledResult;
                    errors.Add("外壳打开失败：" + ex.Message);
                }
            }

            string expandedTarget = it.Target;
            if (!string.IsNullOrEmpty(expandedTarget))
            {
                try { expandedTarget = Environment.ExpandEnvironmentVariables(expandedTarget); } catch { }
            }
            if (expandedTarget.Length > 0 && (File.Exists(expandedTarget) || Directory.Exists(expandedTarget)))
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(expandedTarget);
                    psi.Arguments = it.Arguments;
                    psi.UseShellExecute = true;
                    string wd = it.WorkingDir.Length > 0 && Directory.Exists(it.WorkingDir) ? it.WorkingDir : SafeDir(expandedTarget);
                    if (wd != null) psi.WorkingDirectory = wd;
                    if (asAdmin) psi.Verb = "runas";
                    Process.Start(psi);
                    return null;
                }
                catch (Exception ex)
                {
                    if (IsUserCancelled(ex)) return CancelledResult;
                    errors.Add("直接启动目标失败：" + ex.Message);
                }
            }

            if (it.IsShellPlace && !it.IsCustom)
            {
                string place = ShellPlaceFor(it.Name);
                if (place != null)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", place) { UseShellExecute = true });
                        return null;
                    }
                    catch (Exception ex) { errors.Add("打开系统位置失败：" + ex.Message); }
                }
            }

            if (it.Problem.Length > 0) errors.Insert(0, it.Problem);
            if (errors.Count == 0) errors.Add("没有可用的启动方式。");
            return string.Join("\r\n", errors.ToArray());
        }

        public static string ShellPlaceFor(string name)
        {
            foreach (KeyValuePair<string, string> kv in ShellPlaces)
                if (name.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0) return kv.Value;
            return null;
        }

        private static string SafeDir(string file)
        {
            try
            {
                string d = Path.GetDirectoryName(file);
                return Directory.Exists(d) ? d : null;
            }
            catch { return null; }
        }

        public static void RevealInExplorer(AppItem it)
        {
            if (it == null || (it.IsCustom && it.Kind == "url")) return;
            try
            {
                string path = null;
                if (it.Target.Length > 0)
                {
                    string expanded = Environment.ExpandEnvironmentVariables(it.Target);
                    if (File.Exists(expanded) || Directory.Exists(expanded)) path = expanded;
                }
                if (path == null && it.LinkPath.Length > 0 && (File.Exists(it.LinkPath) || Directory.Exists(it.LinkPath)))
                    path = it.LinkPath;
                if (string.IsNullOrEmpty(path) || path.IndexOf('"') >= 0) return;

                string full = Path.GetFullPath(path);
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + full + "\"") { UseShellExecute = true });
            }
            catch { }
        }
    }


    // --------------------------------------------------------------- 入口 ---
    internal static class Program
    {
        private const string MutexName = "Local\\QuickLauncher_v2_9F2C1A57";
        private const string ShowEventName = "Local\\QuickLauncher_v2_Show_9F2C1A57";

        // 这两个必须是静态字段：互斥体一旦被 GC 回收，单实例保护就失效了
        private static Mutex _singleInstance;
        private static EventWaitHandle _showEvent;

        // 屏幕缩放（125% / 150% 等），保证在高 DPI 屏幕上清晰、尺寸合适
        internal static float UiScale = 1f;

        internal static int S(int v)
        {
            return (int)Math.Round(v * UiScale);
        }

        private static float ComputeScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float d = g.DpiX / 96f;
                    if (d < 1f) d = 1f;
                    if (d > 3f) d = 3f;
                    return d;
                }
            }
            catch { return 1f; }
        }

        [STAThread]
        internal static void Main(string[] args)
        {
            try { Run(args); }
            catch (Exception ex) { Fatal(ex); }
        }

        private static void Run(string[] args)
        {
            // 先把命令行参数全部解析完，再决定跑哪种模式
            Config cfg0 = null;
            bool scanMode = false, hiddenMode = false, settingsMode = false;
            string openKey = null;
            string fpsProbe = null;
            string glassInfo = null;
            bool noMotionMode = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--dir" && i + 1 < args.Length)
                {
                    if (cfg0 == null) cfg0 = Config.Load();
                    cfg0.Dir = args[i + 1];
                    i++;
                }
                else if (a == "--scan") scanMode = true;
                else if (a == "--open" && i + 1 < args.Length) { openKey = args[i + 1]; i++; }
                else if (a == "--hidden") hiddenMode = true;
                else if (a == "--settings") settingsMode = true;
                else if (a == "--no-motion") noMotionMode = true;
                else if (a == "--fps" && i + 1 < args.Length) { fpsProbe = args[i + 1]; i++; }
                else if (a == "--glassinfo" && i + 1 < args.Length) { glassInfo = args[i + 1]; i++; }
            }

            // 材质能力自检：不需要窗口，直接输出能力报告后退出
            if (glassInfo != null)
            {
                Glass.Detect();
                try { File.WriteAllText(glassInfo, Glass.Report() + "\r\n", Encoding.UTF8); } catch { }
                return;
            }

            if (scanMode) { ScanReport(cfg0 ?? Config.Load()); return; }
            if (openKey != null) { OpenByName(cfg0 ?? Config.Load(), openKey); return; }

            bool created = false;
            // 注意：互斥体必须用静态字段长期持有。如果只赋给局部变量，JIT/GC 会认为它在后面
            // 已经没用了而提前回收，句柄一关单实例保护就失效，于是又能开出第二个进程。
            // 另外创建本身也可能抛（残留对象的安全描述符拒绝访问），这里一律降级处理。
            try { _singleInstance = new Mutex(true, MutexName, out created); }
            catch { _singleInstance = null; created = true; }   // 建不出来就当作"没有别人"，靠进程判重兜底
            if (!created)
            {
                // 名字已存在 ≠ 真有实例在跑：别的进程可能还留着这个内核对象（被继承的句柄等），
                // 以前就出现过"对象残留 → 每次启动都被误判成重复启动 → 直接退出"。
                // 所以名字只是快速路径，真正的判据是"同一路径的进程是否存在"。
                if (AnotherInstanceRunning())
                {
                    ActivateExistingInstance();
                    return;
                }
                // 残留对象：尽量接管，接管不了也不影响本次启动
                TryTakeOverMutex();
            }

            // 必须在创建任何窗口/设备上下文之前声明 DPI 感知，否则 150% 屏上会被系统拉伸放大
            try { Native.SetProcessDPIAware(); }
            catch { }
            UiScale = ComputeScale();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                Fatal(e.Exception);
                MessageBox.Show("快捷启动器发生异常：\r\n" + e.Exception.Message + "\r\n\r\n详细信息已写入日志。",
                    "快捷启动器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Fatal(e.ExceptionObject as Exception);
            };

            Config cfg = cfg0 ?? Config.Load();
            Lib.Load();
            bool startHidden = cfg.StartHidden || hiddenMode;

            MainForm form = new MainForm(cfg, startHidden);
            form.ShowSettingsOnStart = settingsMode;
            form.FpsProbePath = fpsProbe;
            if (noMotionMode) Fx.ReducedMotion = true;   // --no-motion：强制关闭位移/缩放动效

            // 命名内核对象在这个环境里可能被残留对象的安全描述符挡住（Access denied），
            // 所以一律"尽力而为"：建不出来就不建，绝不能因此让程序起不来。
            try { _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName); }
            catch { _showEvent = null; }

            if (_showEvent != null)
            {
                EventWaitHandle ev = _showEvent;
                Thread th = new Thread(delegate()
                {
                    while (true)
                    {
                        try { ev.WaitOne(); } catch { break; }
                        if (form.IsDisposed) break;
                        // 若句柄尚未建好，短等一下避免启动竞态丢失呼出信号
                        for (int w = 0; w < 20 && !form.IsHandleCreated && !form.IsDisposed; w++) Thread.Sleep(25);
                        if (form.IsDisposed || !form.IsHandleCreated) continue;
                        try { form.BeginInvoke((MethodInvoker)delegate { if (!form.IsDisposed) form.ShowFromTray(); }); }
                        catch { }
                    }
                });
                th.IsBackground = true;
                th.Start();
            }

            try
            {
                Application.Run(form);
            }
            finally
            {
                Fx.Shutdown();
                Icons.DisposeAllOnExit();
                Tok.ClearShadowCache();
                Tok.DisposeFonts();
                if (_showEvent != null) { try { _showEvent.Close(); } catch { } _showEvent = null; }
                if (_singleInstance != null) { try { _singleInstance.Close(); } catch { } _singleInstance = null; }
            }
        }

        // 第二个实例要做的事：让已经在运行的那个实例把窗口显示到最前面
        private static void ActivateExistingInstance()
        {
            // 首选通知事件（第一个实例可能正缩在托盘里，这样能把它叫出来）
            for (int i = 0; i < 8; i++)
            {
                try
                {
                    EventWaitHandle ev = EventWaitHandle.OpenExisting(ShowEventName);
                    ev.Set();
                    ev.Close();
                    return;
                }
                catch
                {
                    // 第一个实例可能还在启动过程中，事件还没建好 —— 等一下再试
                    Thread.Sleep(50);
                }
            }
            // 兜底：事件始终没等到，就直接按窗口标题找到它并拉到前台
            try
            {
                IntPtr h = Native.FindWindow(null, "快捷启动器");
                if (h != IntPtr.Zero)
                {
                    if (Native.IsIconic(h)) Native.ShowWindow(h, 9);   // SW_RESTORE
                    Native.ShowWindow(h, 5);                          // SW_SHOW
                    Native.SetForegroundWindow(h);
                }
            }
            catch { }
        }

        // 判重：找同可执行文件路径的活进程（免疫"内核对象残留"）
        private static bool AnotherInstanceRunning()
        {
            string self;
            string selfName;
            try
            {
                self = Path.GetFullPath(Application.ExecutablePath);
                selfName = Path.GetFileNameWithoutExtension(self);
            }
            catch { return false; }

            int selfPid = 0;
            try { selfPid = Process.GetCurrentProcess().Id; } catch { }

            try
            {
                foreach (Process p in Process.GetProcesses())
                {
                    using (p)
                    {
                        try
                        {
                            if (p.Id == selfPid) continue;
                            if (!string.Equals(p.ProcessName, selfName, StringComparison.OrdinalIgnoreCase)) continue;
                            try
                            {
                                string path = Path.GetFullPath(p.MainModule.FileName);
                                if (string.Equals(path, self, StringComparison.OrdinalIgnoreCase)) return true;
                            }
                            catch
                            {
                                // 拿不到模块路径但同名：保守认为就是另一个实例
                                return true;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return false;
        }

        // 残留对象尽量接管（失败也无所谓，不影响启动）
        private static void TryTakeOverMutex()
        {
            try
            {
                Mutex probe = Mutex.OpenExisting(MutexName);
                bool owned;
                try { owned = probe.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; }
                if (owned) _singleInstance = probe;   // 继续持有，不关句柄
                else probe.Close();
            }
            catch { }
        }
        private static void OpenByName(Config cfg, string keyword)
        {
            Lib.Load();
            List<AppItem> all = Scanner.Scan(cfg);
            List<AppItem> hit = Scanner.Filter(all, keyword);
            if (hit.Count == 0)
            {
                Fail("没有找到匹配 “" + keyword + "” 的条目。");
                return;
            }
            AppItem it = hit[0];
            string err = Launcher.Open(it, false);
            if (err != null && err != Launcher.CancelledResult) Fail("无法启动 “" + it.Name + "”\r\n\r\n" + err);
            else if (err == null) Lib.RecordUse(it.Id);
        }

        private static void Fail(string msg)
        {
            Environment.ExitCode = 1;
            try { MessageBox.Show(msg, "快捷启动器", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            catch { }
        }

        internal static void Fatal(Exception ex)
        {
            try
            {
                string p = Path.Combine(Path.GetTempPath(), "qlaunch-error.log");
                File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" +
                    (ex == null ? "(null)" : ex.ToString()) + "\r\n\r\n", Encoding.UTF8);
            }
            catch { }
        }

        // 自检模式：不开界面，把解析结果写到文件，便于验证
        private static void ScanReport(Config cfg)
        {
            Lib.Load();
            List<AppItem> list = Scanner.Scan(cfg);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("目录: " + cfg.ResolvedDir);
            sb.AppendLine("条目: " + list.Count + "（收藏 " + CountFav(list) + "，自定义 " + CountCustom(list) + "）");
            sb.AppendLine("库: " + Lib.FilePath + "（使用记录 " + Lib.RecentCount + " 条，分组: " + string.Join("/", Lib.Groups.ToArray()) + "）");
            sb.AppendLine(new string('-', 90));
            int bad = 0;
            foreach (AppItem it in list)
            {
                Bitmap bmp = null;
                string icon = "无图标";
                try
                {
                    bmp = Icons.For(it, 32);
                    icon = bmp != null ? "图标OK" : "无图标";
                }
                catch { icon = "图标失败"; }
                if (!it.Ok) bad++;
                sb.AppendLine(string.Format("[{0}] {1}  <{2}>{3}{4}{5}",
                    it.Ok ? "OK  " : "失效", it.Name, it.Ext,
                    it.Fav ? "  ★收藏" : "",
                    it.Group.Length > 0 ? "  [" + it.Group + "]" : "",
                    it.UseCount > 0 ? "  用过" + it.UseCount + "次" + (it.LastUsed != DateTime.MinValue ? "，最近 " + it.LastUsed.ToString("MM-dd HH:mm") : "") : ""));
                sb.AppendLine("        目标: " + (it.Target.Length > 0 ? it.Target + (it.Arguments.Length > 0 ? " " + it.Arguments : "") : "(系统位置)"));
                sb.AppendLine("        标识: " + it.Id + (it.IsCustom ? "（用户添加）" : ""));
                sb.AppendLine("        搜索: 拼音=" + it.Pinyin + "  首字母=" + it.Initials + (it.Aliases.Length > 0 ? "  别名=" + it.Aliases : "") + "  " + icon);
                if (it.Problem.Length > 0) sb.AppendLine("        问题: " + it.Problem);
            }
            sb.AppendLine(new string('-', 90));
            sb.AppendLine("失效条目: " + bad);

            string outFile = Path.Combine(Path.GetTempPath(), "qlaunch-scan.txt");
            try { File.WriteAllText(outFile, sb.ToString(), Encoding.UTF8); }
            catch { }
        }

        private static int CountFav(List<AppItem> list)
        {
            int n = 0;
            foreach (AppItem it in list) if (it.Fav) n++;
            return n;
        }

        private static int CountCustom(List<AppItem> list)
        {
            int n = 0;
            foreach (AppItem it in list) if (it.IsCustom) n++;
            return n;
        }
    }
}
