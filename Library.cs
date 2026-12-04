// ============================================================================
//  Library.cs —— 项目库（收藏 / 别名 / 分组 / 自定义名与图标 / 最近使用 / 自定义项目）
//
//  设计（与需求方确认）：**目录扫描仍是主来源**，本库只做"外挂元数据"：
//    * 扫描出来的条目按 Id（link:<路径>）挂上收藏/别名/分组/自定义名；
//    * 用户额外添加的文件、文件夹、网址（Id 形如 t:<kind>:<目标>）存在这里；
//    * 删掉本库只会丢失这些信息，不会动 C:\快捷方式 或用户文件；
//    * 旧配置（ini / 别名.txt）完全兼容，不需要迁移。
//
//  文件格式：UTF-8 行文本，[item] / [recent] / [meta] 三段，键值对，便于手改与 diff。
// ============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace QuickLaunch
{
    internal static class Lib
    {
        internal sealed class Meta
        {
            public string Id = "";
            public string Kind = "";      // url / folder / file / exe（扫描项为空 = link）
            public string Target = "";    // 非空 = 用户添加的项目
            public string Name = "";
            public string Alias = "";
            public string Icon = "";
            public string Group = "";
            public bool Fav;
            public bool Hidden;
        }

        private static readonly Dictionary<string, Meta> _items =
            new Dictionary<string, Meta>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> _useCount =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> _lastUsed =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _ignored =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static List<string> _groups = new List<string> { "工作", "开发", "设计", "娱乐", "网站", "系统工具" };

        public static bool UseHistory = true;

        public static string FilePath { get { return Path.Combine(Config.ExeDir, "快捷启动器.库.txt"); } }
        public static List<string> Groups { get { return _groups; } }
        public static int RecentCount { get { return _lastUsed.Count; } }
        public static Dictionary<string, int>.KeyCollection UseKeys { get { return _useCount.Keys; } }

        // ------------------------------------------------------------ 读写 ---
        public static void Load()
        {
            _items.Clear();
            _useCount.Clear();
            _lastUsed.Clear();
            _ignored.Clear();
            try
            {
                if (!File.Exists(FilePath)) return;
                Meta cur = null;
                string section = "";
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;

                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        FlushItem(cur);
                        cur = null;
                        section = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant();
                        if (section == "item") cur = new Meta();
                        continue;
                    }

                    if (section == "ignored")
                    {
                        if (line.Length > 0) _ignored.Add(line);
                        continue;
                    }

                    int eq = section == "recent" ? line.LastIndexOf('=') : line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();

                    if (section == "item" && cur != null)
                    {
                        switch (k)
                        {
                            case "id": cur.Id = v; break;
                            case "kind": cur.Kind = v; break;
                            case "target": cur.Target = v; break;
                            case "name": cur.Name = v; break;
                            case "alias": cur.Alias = v; break;
                            case "icon": cur.Icon = v; break;
                            case "group": cur.Group = v; break;
                            case "fav": cur.Fav = v == "1"; break;
                            case "hidden": cur.Hidden = v == "1"; break;
                        }
                    }
                    else if (section == "recent")
                    {
                        string id = line.Substring(0, eq).Trim();
                        string[] parts = v.Split('|');
                        int cnt;
                        if (int.TryParse(parts[0], out cnt)) _useCount[id] = cnt;
                        DateTime dt;
                        if (parts.Length > 1 && DateTime.TryParse(parts[1], out dt)) _lastUsed[id] = dt;
                    }
                    else if (section == "meta")
                    {
                        if (k == "groups")
                        {
                            List<string> g = new List<string>();
                            foreach (string s in v.Split(','))
                            {
                                string t = s.Trim();
                                if (t.Length > 0) g.Add(t);
                            }
                            if (g.Count > 0) _groups = g;
                        }
                        else if (k == "usehistory") UseHistory = v == "1";
                    }
                }
                FlushItem(cur);
            }
            catch { }
        }

        private static void FlushItem(Meta m)
        {
            if (m != null && m.Id.Length > 0) _items[m.Id] = m;
        }

        private static string CleanLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        public static bool IsSafeUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            string s = url.Trim();
            if (s.IndexOf('\r') >= 0 || s.IndexOf('\n') >= 0) return false;
            Uri u;
            if (!Uri.TryCreate(s, UriKind.Absolute, out u)) return false;
            if (!string.Equals(u.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;
            return !string.IsNullOrEmpty(u.Host);
        }

        public static void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# 快捷启动器 项目库（收藏 / 别名 / 分组 / 自定义名与图标 / 最近使用）");
                sb.AppendLine("# 删除本文件只会丢失这些信息，不会影响 C:\\快捷方式 里的原始文件。");
                foreach (Meta m in _items.Values)
                {
                    if (m.Target.Length == 0 && m.Name.Length == 0 && m.Alias.Length == 0 &&
                        m.Group.Length == 0 && m.Icon.Length == 0 && !m.Fav && !m.Hidden) continue;
                    sb.AppendLine();
                    sb.AppendLine("[item]");
                    sb.AppendLine("Id=" + CleanLine(m.Id));
                    if (m.Kind.Length > 0) sb.AppendLine("Kind=" + CleanLine(m.Kind));
                    if (m.Target.Length > 0) sb.AppendLine("Target=" + CleanLine(m.Target));
                    if (m.Name.Length > 0) sb.AppendLine("Name=" + CleanLine(m.Name));
                    if (m.Alias.Length > 0) sb.AppendLine("Alias=" + CleanLine(m.Alias));
                    if (m.Group.Length > 0) sb.AppendLine("Group=" + CleanLine(m.Group));
                    if (m.Icon.Length > 0) sb.AppendLine("Icon=" + CleanLine(m.Icon));
                    sb.AppendLine("Fav=" + (m.Fav ? "1" : "0"));
                    if (m.Hidden) sb.AppendLine("Hidden=1");
                }

                sb.AppendLine();
                sb.AppendLine("[recent]");
                foreach (KeyValuePair<string, DateTime> kv in _lastUsed)
                {
                    int c;
                    _useCount.TryGetValue(kv.Key, out c);
                    sb.AppendLine(CleanLine(kv.Key) + "=" + c + "|" + kv.Value.ToString("yyyy-MM-dd HH:mm:ss"));
                }
                foreach (KeyValuePair<string, int> kv in _useCount)
                    if (!_lastUsed.ContainsKey(kv.Key)) sb.AppendLine(CleanLine(kv.Key) + "=" + kv.Value + "|");

                sb.AppendLine();
                sb.AppendLine("[meta]");
                List<string> cleanGroups = new List<string>();
                foreach (string g in _groups)
                {
                    string cg = CleanLine(g).Replace(",", "");
                    if (cg.Length > 0) cleanGroups.Add(cg);
                }
                sb.AppendLine("Groups=" + string.Join(",", cleanGroups.ToArray()));
                sb.AppendLine("UseHistory=" + (UseHistory ? "1" : "0"));

                if (_ignored.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("[ignored]");
                    foreach (string ig in _ignored)
                    {
                        string ci = CleanLine(ig);
                        if (ci.Length > 0) sb.AppendLine(ci);
                    }
                }

                WriteAllTextAtomic(FilePath, sb.ToString());
            }
            catch { }
        }

        internal static void WriteAllTextAtomic(string path, string content)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, content, Encoding.UTF8);
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); return; }
                catch { }
            }
            File.Copy(tmp, path, true);
            try { File.Delete(tmp); } catch { }
        }

        // ------------------------------------------------------------ 元数据 ---
        public static Meta Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            Meta m;
            return _items.TryGetValue(id, out m) ? m : null;
        }

        public static Meta Ensure(string id)
        {
            Meta m = Get(id);
            if (m == null)
            {
                m = new Meta();
                m.Id = id;
                _items[id] = m;
            }
            return m;
        }

        public static void Remove(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _items.Remove(id);
            _useCount.Remove(id);
            _lastUsed.Remove(id);
        }

        public static void MigrateHistory(string oldId, string newId)
        {
            if (string.IsNullOrEmpty(oldId) || string.IsNullOrEmpty(newId) ||
                string.Equals(oldId, newId, StringComparison.OrdinalIgnoreCase)) return;
            int c;
            if (_useCount.TryGetValue(oldId, out c))
            {
                int cur;
                _useCount.TryGetValue(newId, out cur);
                _useCount[newId] = cur + c;
                _useCount.Remove(oldId);
            }
            DateTime d;
            if (_lastUsed.TryGetValue(oldId, out d))
            {
                DateTime cur;
                if (!_lastUsed.TryGetValue(newId, out cur) || d > cur) _lastUsed[newId] = d;
                _lastUsed.Remove(oldId);
            }
        }

        public static string IdOf(AppItem it)
        {
            if (it.IsCustom) return "t:" + it.Kind + ":" + it.Target;
            return "link:" + it.LinkPath;
        }

        public static void Apply(AppItem it)
        {
            Meta m = Get(it.Id);
            if (m != null)
            {
                it.Fav = m.Fav;
                it.Hidden = m.Hidden;
                it.Group = m.Group ?? "";
                it.CustomName = m.Name ?? "";
                it.CustomAlias = m.Alias ?? "";
                it.CustomIcon = m.Icon ?? "";
                if (!string.IsNullOrEmpty(m.Name)) it.Name = m.Name;
                if (!string.IsNullOrEmpty(m.Kind)) it.Kind = m.Kind;
            }
            else
            {
                it.Group = "";
                it.CustomName = "";
                it.CustomAlias = "";
                it.CustomIcon = "";
                it.Fav = false;
                it.Hidden = false;
            }
            it.UseCount = UseCountOf(it.Id);
            it.LastUsed = LastUsedOf(it.Id);
        }

        public static int UseCountOf(string id)
        {
            int c;
            return _useCount.TryGetValue(id, out c) ? c : 0;
        }

        public static DateTime LastUsedOf(string id)
        {
            DateTime d;
            return _lastUsed.TryGetValue(id, out d) ? d : DateTime.MinValue;
        }

        // -------------------------------------------------------- 自定义项目 ---
        public static List<AppItem> CustomItems()
        {
            List<AppItem> list = new List<AppItem>();
            foreach (Meta m in _items.Values)
            {
                if (m.Target.Length == 0) continue;          // 只挂元数据的扫描项
                string kind = m.Kind.Length > 0 ? m.Kind : "file";
                if (kind == "link") continue;                // 扫描项不算自定义

                AppItem it = new AppItem();
                it.IsCustom = true;
                it.Id = m.Id;
                it.Kind = kind;
                it.Target = m.Target;
                it.LinkPath = m.Target;
                it.Name = m.Name.Length > 0 ? m.Name : NameFromTarget(m.Target, kind);
                if (kind == "url")
                {
                    it.Ext = ".url";
                    if (!IsSafeUrl(m.Target)) it.Problem = "网址无效（仅支持 http:// 或 https://）";
                }
                else
                {
                    string ext = "";
                    try { ext = Directory.Exists(m.Target) ? "" : Path.GetExtension(m.Target).ToLowerInvariant(); }
                    catch { }
                    it.Ext = ext;
                    bool exists = false;
                    try { exists = File.Exists(m.Target) || Directory.Exists(m.Target); }
                    catch { }
                    if (!exists) it.Problem = "目标不存在（可能已被移动或删除）";
                }
                list.Add(it);
            }
            return list;
        }

        public static void AddCustom(string kind, string target, string name)
        {
            string id = "t:" + kind + ":" + target;
            Meta m = Ensure(id);
            m.Kind = kind;
            m.Target = target;
            if (m.Name.Length == 0) m.Name = string.IsNullOrEmpty(name) ? NameFromTarget(target, kind) : name;
            Save();
        }

        public static string NameFromTarget(string target, string kind)
        {
            try
            {
                if (kind == "url")
                {
                    Uri u;
                    if (Uri.TryCreate(target, UriKind.Absolute, out u)) return u.Host.Length > 0 ? u.Host : target;
                    return target;
                }
                if (kind == "folder")
                {
                    string n = new DirectoryInfo(target).Name;
                    return n.Length > 0 ? n : target;
                }
                string f = Path.GetFileNameWithoutExtension(target);
                return f.Length > 0 ? f : target;
            }
            catch { return target; }
        }

        // -------------------------------------------------------- 使用记录 ---
        public static void RecordUse(string id)
        {
            if (!UseHistory || string.IsNullOrEmpty(id)) return;
            int c;
            _useCount.TryGetValue(id, out c);
            _useCount[id] = c + 1;
            _lastUsed[id] = DateTime.Now;
            Save();
        }

        public static void ClearHistory()
        {
            _useCount.Clear();
            _lastUsed.Clear();
            Save();
        }

        public static void SetUseHistory(bool on)
        {
            UseHistory = on;
            if (!on) { _useCount.Clear(); _lastUsed.Clear(); }
            Save();
        }

        public static void SetGroups(List<string> groups)
        {
            _groups = groups;
            Save();
        }

        // -------------------------------------------------------- 自动发现忽略表 ---
        public static void AddIgnored(string key)
        {
            string k = CleanLine(key);
            if (k.Length == 0) return;
            _ignored.Add(k);
        }

        public static bool IsIgnored(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            return _ignored.Contains(key.Trim());
        }

        public static int IgnoredCount { get { return _ignored.Count; } }

        public static void ClearIgnored()
        {
            _ignored.Clear();
            Save();
        }

        // -------------------------------------------------------- 导入导出 ---
        public static bool ExportTo(string path)
        {
            try
            {
                Save();
                if (!File.Exists(FilePath)) return false;
                if (string.Equals(Path.GetFullPath(FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                    return true;
                File.Copy(FilePath, path, true);
                return true;
            }
            catch { return false; }
        }

        public static bool ImportFrom(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                if (!string.Equals(Path.GetFullPath(FilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                    File.Copy(path, FilePath, true);
                Load();
                return true;
            }
            catch { return false; }
        }
    }
}
