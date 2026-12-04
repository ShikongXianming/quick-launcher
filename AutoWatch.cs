// ============================================================================
//  AutoWatch.cs —— 自动发现本机新装软件 + 扫描目录实时监听 + 一键整合迁移
//  * 实时监听扫描目录（D:\test\quick-launcher\快捷方式），手工增删免按 F5 自动刷新
//  * 实时监听桌面 / 公共桌面 / 开始菜单，发现新装软件后自动过滤垃圾项、去重并收录
//  * 支持「复制保留」与「移走桌面」两种模式（开始菜单始终仅复制，不破坏系统菜单）
//  * 首次运行支持一键整合旧 C:\快捷方式 及本机桌面/开始菜单已有软件
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace QuickLaunch
{
    internal sealed class AutoWatch : IDisposable
    {
        private sealed class PendingFile
        {
            public string Path;
            public bool IsDesktop;
        }

        private static readonly string[] JunkNameKeys =
        {
            "uninstall", "uninst", "卸载", "删除程序", "帮助", "help", "readme", "读我",
            "说明文档", "使用说明", "manual", "documentation", "release notes", "changelog",
            "license", "许可协议", "website", "官网", "官方网站", "主页", "visit ",
            "check for update", "自动更新", "修复程序", "repair", "modify", "setup",
            "快捷启动器"
        };

        private static readonly string[] JunkTargetNames =
        {
            "unins", "uninstall", "uninst", "msiexec.exe", "hh.exe", "winhlp32.exe"
        };

        private static readonly string[] JunkTargetExts =
        {
            ".txt", ".pdf", ".chm", ".html", ".htm", ".doc", ".docx", ".rtf", ".md", ".hlp"
        };

        private static readonly string[] LegacyImportExts =
        {
            ".lnk", ".url", ".exe", ".appref-ms", ".bat", ".cmd", ".msc"
        };

        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private readonly object _lock = new object();
        private readonly List<PendingFile> _pending = new List<PendingFile>();
        private readonly Control _syncControl;
        private Config _cfg;
        private Action<string> _onUpdated;
        private System.Windows.Forms.Timer _dirDebounce;
        private System.Windows.Forms.Timer _importDebounce;
        private bool _disposed;

        public AutoWatch(Control syncControl)
        {
            _syncControl = syncControl;
        }

        public void Start(Config cfg, Action<string> onUpdated)
        {
            Stop();
            _cfg = cfg;
            _onUpdated = onUpdated;
            if (_disposed || cfg == null) return;

            string scanDir = cfg.ResolvedDir;
            EnsureDir(scanDir);

            // 1) 监听扫描目录本身：手工拖入/删除快捷方式自动刷新
            AddWatcher(scanDir, false, false, true);

            // 2) 监听系统桌面与开始菜单：新装软件自动收录
            if (cfg.AutoImportNewApps)
            {
                AddWatcher(SafeSpecial(Environment.SpecialFolder.DesktopDirectory), false, true, false);
                AddWatcher(SafeSpecial(Environment.SpecialFolder.CommonDesktopDirectory), false, true, false);
                AddWatcher(SafeSpecial(Environment.SpecialFolder.Programs), true, false, false);
                AddWatcher(SafeSpecial(Environment.SpecialFolder.CommonPrograms), true, false, false);
            }
        }

        public void Stop()
        {
            for (int i = 0; i < _watchers.Count; i++)
            {
                try
                {
                    _watchers[i].EnableRaisingEvents = false;
                    _watchers[i].Dispose();
                }
                catch { }
            }
            _watchers.Clear();
            lock (_lock) _pending.Clear();
            if (_dirDebounce != null) _dirDebounce.Stop();
            if (_importDebounce != null) _importDebounce.Stop();
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
            if (_dirDebounce != null) { try { _dirDebounce.Dispose(); } catch { } _dirDebounce = null; }
            if (_importDebounce != null) { try { _importDebounce.Dispose(); } catch { } _importDebounce = null; }
        }

        private void AddWatcher(string dir, bool subdirs, bool isDesktop, bool isScanDir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            if (!isScanDir && _cfg != null && SameDir(dir, _cfg.ResolvedDir)) return;
            try
            {
                FileSystemWatcher w = new FileSystemWatcher(dir);
                w.IncludeSubdirectories = subdirs;
                w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime;
                if (isScanDir)
                {
                    FileSystemEventHandler h = delegate { ScheduleDirReload(); };
                    RenamedEventHandler rh = delegate { ScheduleDirReload(); };
                    w.Created += h;
                    w.Deleted += h;
                    w.Renamed += rh;
                }
                else
                {
                    w.Created += delegate(object s, FileSystemEventArgs e) { EnqueueImport(e.FullPath, isDesktop); };
                    w.Renamed += delegate(object s, RenamedEventArgs e) { EnqueueImport(e.FullPath, isDesktop); };
                }
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch { }
        }

        private void ScheduleDirReload()
        {
            if (_disposed || _syncControl == null || _syncControl.IsDisposed || !_syncControl.IsHandleCreated) return;
            try
            {
                _syncControl.BeginInvoke((MethodInvoker)delegate
                {
                    if (_disposed) return;
                    if (_dirDebounce == null)
                    {
                        _dirDebounce = new System.Windows.Forms.Timer();
                        _dirDebounce.Interval = 350;
                        _dirDebounce.Tick += delegate
                        {
                            _dirDebounce.Stop();
                            if (!_disposed && _onUpdated != null) _onUpdated(null);
                        };
                    }
                    _dirDebounce.Stop();
                    _dirDebounce.Start();
                });
            }
            catch { }
        }

        private void EnqueueImport(string fullPath, bool isDesktop)
        {
            if (_disposed || string.IsNullOrEmpty(fullPath)) return;
            string ext = "";
            try { ext = Path.GetExtension(fullPath).ToLowerInvariant(); } catch { return; }
            if (ext != ".lnk" && ext != ".url") return;

            lock (_lock)
            {
                for (int i = 0; i < _pending.Count; i++)
                    if (string.Equals(_pending[i].Path, fullPath, StringComparison.OrdinalIgnoreCase)) return;
                PendingFile pf = new PendingFile();
                pf.Path = fullPath;
                pf.IsDesktop = isDesktop;
                _pending.Add(pf);
            }

            if (_syncControl == null || _syncControl.IsDisposed || !_syncControl.IsHandleCreated) return;
            try
            {
                _syncControl.BeginInvoke((MethodInvoker)delegate
                {
                    if (_disposed) return;
                    if (_importDebounce == null)
                    {
                        _importDebounce = new System.Windows.Forms.Timer();
                        _importDebounce.Interval = 900; // 等安装程序写完 .lnk 再读取
                        _importDebounce.Tick += delegate { _importDebounce.Stop(); ProcessPending(); };
                    }
                    _importDebounce.Stop();
                    _importDebounce.Start();
                });
            }
            catch { }
        }

        private void ProcessPending()
        {
            if (_disposed || _cfg == null || !_cfg.AutoImportNewApps) return;
            List<PendingFile> batch;
            lock (_lock)
            {
                if (_pending.Count == 0) return;
                batch = new List<PendingFile>(_pending);
                _pending.Clear();
            }

            string scanDir = _cfg.ResolvedDir;
            EnsureDir(scanDir);
            HashSet<string> existing = CollectExistingKeys(scanDir);
            List<string> importedNames = new List<string>();

            foreach (PendingFile pf in batch)
            {
                string importedName;
                if (TryImportShortcut(pf.Path, scanDir, pf.IsDesktop && _cfg.AutoImportMoveDesktop, pf.IsDesktop, existing, out importedName))
                    importedNames.Add(importedName);
            }

            if (importedNames.Count > 0 && _onUpdated != null)
            {
                string msg = importedNames.Count == 1
                    ? "已自动收录新软件：" + importedNames[0]
                    : "已自动收录 " + importedNames.Count + " 个新软件";
                _onUpdated(msg);
            }
        }

        // -------------------------------------------------------- 静态整合与一键扫描 ---
        public static int ImportFromLegacyDir(Config cfg, string legacyDir)
        {
            if (cfg == null || string.IsNullOrEmpty(legacyDir) || !Directory.Exists(legacyDir)) return 0;
            string dstDir = cfg.ResolvedDir;
            if (SameDir(legacyDir, dstDir)) return 0;
            EnsureDir(dstDir);

            string selfExe = SafeFullPath(Application.ExecutablePath);
            HashSet<string> existing = CollectExistingKeys(dstDir);
            int count = 0;
            try
            {
                foreach (string src in Directory.GetFiles(legacyDir))
                {
                    string ext = Path.GetExtension(src).ToLowerInvariant();
                    if (Array.IndexOf(LegacyImportExts, ext) < 0) continue;
                    if (selfExe.Length > 0 && string.Equals(SafeFullPath(src), selfExe, StringComparison.OrdinalIgnoreCase)) continue;

                    string clean = Scanner.CleanName(Path.GetFileNameWithoutExtension(src));
                    if (clean.Length == 0 || clean.IndexOf("快捷启动器", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (existing.Contains("name:" + clean)) continue;

                    string dst = UniqueDestPath(dstDir, Path.GetFileName(src));
                    try
                    {
                        File.Copy(src, dst, false);
                        existing.Add("name:" + clean);
                        if (ext == ".lnk")
                        {
                            string t = QuickResolveTarget(dst);
                            if (t.Length > 0) existing.Add("target:" + t);
                        }
                        count++;
                    }
                    catch { }
                }
            }
            catch { }
            return count;
        }

        public static int ScanSystemShortcuts(Config cfg, bool allowMoveDesktop)
        {
            if (cfg == null) return 0;
            string scanDir = cfg.ResolvedDir;
            EnsureDir(scanDir);
            HashSet<string> existing = CollectExistingKeys(scanDir);
            int count = 0;

            // 先扫描桌面（用户桌面 + 公共桌面），再扫描开始菜单（用户 + 公共）
            string[] desktops =
            {
                SafeSpecial(Environment.SpecialFolder.DesktopDirectory),
                SafeSpecial(Environment.SpecialFolder.CommonDesktopDirectory)
            };
            foreach (string d in desktops)
            {
                if (string.IsNullOrEmpty(d) || !Directory.Exists(d) || SameDir(d, scanDir)) continue;
                count += ScanFolderInto(d, false, true, allowMoveDesktop && cfg.AutoImportMoveDesktop, scanDir, existing);
            }

            string[] startMenus =
            {
                SafeSpecial(Environment.SpecialFolder.Programs),
                SafeSpecial(Environment.SpecialFolder.CommonPrograms)
            };
            foreach (string sm in startMenus)
            {
                if (string.IsNullOrEmpty(sm) || !Directory.Exists(sm) || SameDir(sm, scanDir)) continue;
                // 开始菜单始终只复制，绝不删除系统开始菜单快捷方式
                count += ScanFolderInto(sm, true, false, false, scanDir, existing);
            }
            return count;
        }

        public static int RunInitialSync(Config cfg)
        {
            if (cfg == null) return 0;
            int total = 0;
            string legacy = @"C:\快捷方式";
            if (Directory.Exists(legacy) && !SameDir(legacy, cfg.ResolvedDir))
                total += ImportFromLegacyDir(cfg, legacy);
            if (cfg.AutoImportNewApps)
                total += ScanSystemShortcuts(cfg, false);
            cfg.InitialSyncDone = true;
            cfg.Save();
            return total;
        }

        private static int ScanFolderInto(string folder, bool recursive, bool isDesktop, bool moveFile, string scanDir, HashSet<string> existing)
        {
            int count = 0;
            try
            {
                foreach (string f in Directory.GetFiles(folder))
                {
                    string imported;
                    if (TryImportShortcut(f, scanDir, moveFile, isDesktop, existing, out imported))
                        count++;
                }
                if (recursive)
                {
                    foreach (string sub in Directory.GetDirectories(folder))
                    {
                        string subName = Path.GetFileName(sub) ?? "";
                        if (subName.Equals("Startup", StringComparison.OrdinalIgnoreCase) ||
                            subName.Equals("启动", StringComparison.OrdinalIgnoreCase) ||
                            subName.Equals("Administrative Tools", StringComparison.OrdinalIgnoreCase) ||
                            subName.Equals("Windows 管理工具", StringComparison.OrdinalIgnoreCase) ||
                            subName.Equals("Accessibility", StringComparison.OrdinalIgnoreCase) ||
                            subName.Equals("Maintenance", StringComparison.OrdinalIgnoreCase))
                            continue;
                        count += ScanFolderInto(sub, true, false, false, scanDir, existing);
                    }
                }
            }
            catch { }
            return count;
        }

        internal static bool TryImportShortcut(string srcPath, string scanDir, bool moveFile, bool isDesktop,
            HashSet<string> existing, out string cleanName)
        {
            cleanName = "";
            if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath)) return false;
            string ext = Path.GetExtension(srcPath).ToLowerInvariant();
            if (ext != ".lnk" && !(isDesktop && ext == ".url")) return false;

            cleanName = Scanner.CleanName(Path.GetFileNameWithoutExtension(srcPath));
            if (cleanName.Length == 0) return false;
            if (IsJunkName(cleanName)) return false;
            if (Lib.IsIgnored(cleanName)) return false;
            if (existing.Contains("name:" + cleanName)) return false;

            string target = "";
            if (ext == ".lnk")
            {
                target = QuickResolveTarget(srcPath);
                if (IsJunkTarget(target)) return false;
                if (target.Length > 0)
                {
                    string selfExe = SafeFullPath(Application.ExecutablePath);
                    if (selfExe.Length > 0 && string.Equals(target, selfExe, StringComparison.OrdinalIgnoreCase)) return false;
                    if (Lib.IsIgnored(target)) return false;
                    if (existing.Contains("target:" + target)) return false;
                    // 排除失效目标
                    try
                    {
                        string exp = Environment.ExpandEnvironmentVariables(target);
                        if (!File.Exists(exp) && !Directory.Exists(exp)) return false;
                    }
                    catch { return false; }
                }
            }

            string dst = UniqueDestPath(scanDir, Path.GetFileName(srcPath));
            try
            {
                if (moveFile)
                {
                    try { File.Move(srcPath, dst); }
                    catch
                    {
                        // 例如公共桌面无管理员权限无法移动时，安全退化为复制
                        File.Copy(srcPath, dst, false);
                    }
                }
                else
                {
                    File.Copy(srcPath, dst, false);
                }
                existing.Add("name:" + cleanName);
                if (target.Length > 0) existing.Add("target:" + target);
                return true;
            }
            catch { return false; }
        }

        internal static bool IsJunkName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string low = name.ToLowerInvariant();
            for (int i = 0; i < JunkNameKeys.Length; i++)
                if (low.IndexOf(JunkNameKeys[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        internal static bool IsJunkTarget(string target)
        {
            if (string.IsNullOrEmpty(target)) return false; // 空目标可能是 UWP/商店应用（允许）
            try
            {
                string ext = Path.GetExtension(target).ToLowerInvariant();
                if (Array.IndexOf(JunkTargetExts, ext) >= 0) return true;
                string fn = (Path.GetFileName(target) ?? "").ToLowerInvariant();
                for (int i = 0; i < JunkTargetNames.Length; i++)
                    if (fn.IndexOf(JunkTargetNames[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            catch { }
            return false;
        }

        private static HashSet<string> CollectExistingKeys(string scanDir)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(scanDir) || !Directory.Exists(scanDir)) return set;
            try
            {
                foreach (string f in Directory.GetFiles(scanDir))
                {
                    string clean = Scanner.CleanName(Path.GetFileNameWithoutExtension(f));
                    if (clean.Length > 0) set.Add("name:" + clean);
                    if (string.Equals(Path.GetExtension(f), ".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        string t = QuickResolveTarget(f);
                        if (t.Length > 0) set.Add("target:" + t);
                    }
                }
            }
            catch { }
            return set;
        }

        private static string QuickResolveTarget(string lnkPath)
        {
            AppItem tmp = new AppItem();
            tmp.LinkPath = lnkPath;
            Scanner.ResolveLink(tmp);
            if (string.IsNullOrEmpty(tmp.Target)) return "";
            try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(tmp.Target)); }
            catch { return tmp.Target; }
        }

        private static string UniqueDestPath(string dir, string fileName)
        {
            string dst = Path.Combine(dir, fileName);
            if (!File.Exists(dst)) return dst;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int n = 2; n < 100; n++)
            {
                string cand = Path.Combine(dir, stem + " (" + n + ")" + ext);
                if (!File.Exists(cand)) return cand;
            }
            return Path.Combine(dir, stem + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
        }

        private static void EnsureDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); }
            catch { }
        }

        private static string SafeSpecial(Environment.SpecialFolder sf)
        {
            try { return Environment.GetFolderPath(sf); }
            catch { return ""; }
        }

        private static string SafeFullPath(string p)
        {
            try { return string.IsNullOrEmpty(p) ? "" : Path.GetFullPath(p).TrimEnd('\\'); }
            catch { return (p ?? "").TrimEnd('\\'); }
        }

        private static bool SameDir(string a, string b)
        {
            return string.Equals(SafeFullPath(a), SafeFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
    }
}
