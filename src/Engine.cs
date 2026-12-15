using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanC {
public class Scanner {
    public const string Root = @"C:\";
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    public static readonly string User = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string Local = User + @"\AppData\Local";
    static readonly string Roam = User + @"\AppData\Roaming";
    static readonly string[] bases = { Local, Roam, User + @"\AppData\LocalLow", @"C:\ProgramData", Local + @"\Packages", Local + @"\Microsoft", Roam + @"\Microsoft" };
    static readonly string[] programs = { @"C:\Program Files", @"C:\Program Files (x86)", Local + @"\Programs" };

    static readonly HashSet<string> excluded = new HashSet<string>(new[] {
        @"C:\Windows", @"C:\Windows.old", @"C:\Boot", @"C:\ESD", @"C:\Recovery", @"C:\System Volume Information",
        @"C:\PerfLogs", @"C:\Config.Msi", @"C:\Documents and Settings", @"C:\ProgramData\Microsoft\Windows",
        @"C:\ProgramData\Microsoft\Windows Defender", @"C:\ProgramData\Microsoft\Windows Defender Advanced Threat Protection",
        Local + @"\Microsoft\Windows", Roam + @"\Microsoft\Windows", Local + @"\Microsoft\WindowsApps",
        @"C:\Program Files\WindowsApps", @"C:\Program Files (x86)\WindowsApps",
        Environment.GetFolderPath(Environment.SpecialFolder.Windows)
    }, CI);

    public Dictionary<string, long> Dirs = new Dictionary<string, long>(CI);
    public List<Entry>[] Pages = Enumerable.Range(0, 5).Select(x => new List<Entry>()).ToArray();
    public Dictionary<string, Rule> Rules = new Dictionary<string, Rule>(CI);
    public volatile string Current = "";
    public int Count, Skipped, Links;
    CancellationToken cancel;

    const string CachePattern = @"^(?:Cache_Data\\)?(?:[0-9a-f]{16}_[0-9s]|f_[0-9a-f]{6}|data_[0-3]|index|index-dir\\the-real-index)$";

    public void Add(string path, string name, string kind, string why, int style, int days, string pattern, bool auto = false) {
        if (!path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(path)) return;
        Rules[path] = new Rule { Root = path, Name = name, Why = why, Kind = kind, Days = days, Pattern = pattern, Auto = auto, Style = style };
    }

    void Web(string path, string name, bool browser) {
        Add(path + @"\Cache", name + " · 网页缓存", "网页资源", "可能需要重新下载图片和网页资源。", 1, 7, CachePattern, browser);
        Add(path + @"\Code Cache", name + " · 代码缓存", "编译缓存", "下次加载时会重新编译。", 2, 7, @"^(?:js|wasm)\\" + CachePattern.Substring(1), browser);
        foreach (var sub in new[] { "GPUCache", "ShaderCache", "GrShaderCache", "GraphiteDawnCache", "DawnCache" }) {
            Add(path + @"\" + sub, name + " · " + sub, "图形缓存", "下次启动应用时会重建。", 6, 7, CachePattern);
        }
    }

    public void Configure() {
        Add(Local + @"\Temp", "用户临时文件", "临时文件", "只处理临时目录第一层的 .tmp 文件，跳过运行中任务子目录。", 0, 14, @"^[^\\]+\.tmp$", true);
        Add(Local + @"\CrashDumps", "应用崩溃转储", "错误转储", "排查程序崩溃时可能需要保留。", 7, 14, @"^[^\\]+\.dmp$");

        foreach (var v in new[] { @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"NVIDIA Corporation\NV_Cache", "D3DSCache", @"AMD\DxCache", @"AMD\GLCache", @"AMD\VkCache", @"Intel\ShaderCache" }) {
            Add(Local + @"\" + v, v.Replace(@"\", " · "), "着色器缓存", "游戏下次启动时可能短暂卡顿。", 6, 7, @"^.+\.(?:nvph|dxcache|bin|toc|parc|cache|dx[0-9]+|glcache|d3dscache|amd)$");
        }

        foreach (var v in new[] { @"pip\Cache\http-v2", @"pip\Cache\http", @"npm-cache\_cacache\content-v2", @"uv\cache\wheels-v5" }) {
            string pat = v.StartsWith("npm")
                ? @"^[a-z0-9]+\\[a-f0-9]{2}\\[a-f0-9]{2}\\[a-f0-9]{32,}$"
                : v.StartsWith("pip")
                    ? @"^(?:[a-f0-9]\\){5}[a-f0-9]{48,}(?:\.body)?$"
                    : @"^.+\.whl$";
            Add(Local + @"\" + v, v.Split('\\')[0] + " · 下载缓存", "依赖缓存", "下次安装可能需要联网下载。", 2, 30, pat);
        }

        Add(@"C:\ProgramData\LGHUB\cache", "罗技 G HUB · 下载缓存", "下载缓存", "设备更新时可能需要重新下载资源。", 6, 30, @"^[a-f0-9]{64}$");

        foreach (string log in new[] { @"Tencent\Logs", @"Tencent\WeMeet\Logs", @"Code\logs", @"webcast_mate\loki", @"DingTalk\logs", @"BaiduNetdisk\logs", @"Tencent\QQ\logs", @"Tencent\WeChat\log", @"lghub\logs", @"Feishu\logs", @"Claude\logs", @"Codex\logs" }) {
            Add(Roam + @"\" + log, log.Split('\\')[0] + " · 日志", "诊断日志", "如需排查故障请保留。", 3, 14, @"^.+\.log(?:\.\d+)?$");
        }

        foreach (string app in new[] { "Code", "Cursor", "Discord", "Slack", "Claude", "Codex", "Notion", "Teams", "Obsidian", "Typora", "Antigravity", "Feishu", "webcast_mate", "DingTalk", "heybox-chat-electron", "quark-cloud-drive", "BaiduNetdisk", "bilibili", "youku-electron", "WeChat", "QQ", "Doubao", "G HUB" }) {
            Web(Roam + @"\" + app, app, false);
        }

        foreach (string app in new[] { @"Google\Chrome", @"Microsoft\Edge", @"BraveSoftware\Brave-Browser", @"Vivaldi", @"Chromium", @"Google\Chrome Beta", @"Microsoft\Edge Beta", @"Quark\Quark" }) {
            string root = Local + @"\" + app + @"\User Data";
            string name = app.Split('\\').Last();
            Web(root, name, true);
            foreach (string d in Children(root)) {
                string profile = Path.GetFileName(d);
                if (Regex.IsMatch(profile, @"^(?:Default|Profile \d+)$")) {
                    Web(d, name + (profile == "Default" ? "" : " " + profile), true);
                }
            }
        }

        foreach (string d in Children(Local + @"\Mozilla\Firefox\Profiles")) {
            Add(d + @"\cache2\entries", "Firefox · " + Path.GetFileName(d), "网页缓存", "页面资源会按需重新下载。", 1, 7, @"^[0-9A-F]{40}$", true);
        }

        foreach (string d in Children(Local + @"\Temp")) {
            string n = Path.GetFileName(d);
            if (Regex.IsMatch(n, @"^scoped_dir\d+_\d+$")) {
                Add(d, "浏览器临时目录 · " + n, "临时文件", "仅处理 .tmp 文件。", 0, 30, @"^[^\\]+\.tmp$");
            }
        }
    }

    static string[] Children(string dir) {
        try { return Directory.GetDirectories(dir); } catch { return new string[0]; }
    }

    public static bool Hidden(string path, bool folder) {
        if (excluded.Contains(path)) return true;
        string parent = Path.GetDirectoryName(path), name = Path.GetFileName(path);
        if (CI.Equals(parent, Root)) {
            if (name.StartsWith("$") || Regex.IsMatch(name, @"^(?:pagefile\.sys|hiberfil\.sys|swapfile\.sys|bootmgr|bootnxt|dumpstack\.log(?:\.tmp)?|ntldr|boot\.ini|msdos\.sys|io\.sys|bootsect\.bak)$", RegexOptions.IgnoreCase)) {
                return true;
            }
        }
        if (programs.Contains(parent, CI) && (name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) || CI.Equals(name, "Internet Explorer") || CI.Equals(name, "Microsoft Update Health Tools"))) {
            return true;
        }
        if (CI.Equals(parent, bases[4]) && Regex.IsMatch(name, @"^(?:MicrosoftWindows\.|MicrosoftCorporationII\.WinAppRuntime|Microsoft\.(?:WinAppRuntime|LanguageExperience|Ink\.|WidgetsPlatform|ApplicationCompatibility|AsyncText|Winget\.Source)|Microsoft\.Windows|Windows\.|Microsoft\.SecHealthUI|Microsoft\.AAD\.|Microsoft\.LockApp|Microsoft\.Win32WebViewHost|Microsoft\.UI\.Xaml|Microsoft\.VCLibs|Microsoft\.NET\.Native|Microsoft\.DesktopAppInstaller|cr\.sb\.)|_cw5n1h2txyewy$", RegexOptions.IgnoreCase)) {
            return true;
        }
        return CI.Equals(name, "desktop.ini") || CI.Equals(name, "ntuser.dat") || name.StartsWith("NTUSER.DAT.", StringComparison.OrdinalIgnoreCase);
    }

    public void Scan(CancellationToken token) {
        cancel = token;
        Configure();
        Walk(Root, null);
        foreach (var rule in Rules.Values) {
            if (rule.Files.Count > 0) Pages[0].Add(rule.Row());
        }
        AddProtectedEntries();
        Inventory();
        foreach (var page in Pages) {
            page.Sort((a, b) => {
                if (a.IsProtected != b.IsProtected) return a.IsProtected ? 1 : -1;
                return b.Size.CompareTo(a.Size);
            });
        }
    }

    void AddProtectedEntries() {
        var guards = new[] {
            new { Name = "MSI 安装缓存", Path = @"C:\Windows\Installer", Kind = "系统保护目录", Note = "禁止删除。删除后已安装软件的修复、更新与卸载将失败。" },
            new { Name = "Windows Defender 定义库", Path = @"C:\ProgramData\Microsoft\Windows Defender", Kind = "系统安全组件", Note = "禁止删除。Windows 安全中心与病毒特征库核心目录，由系统自动维护。" },
            new { Name = "Codex 配置与会话", Path = User + @"\.codex", Kind = "AI 工具状态库", Note = "禁止删除。保存了 agent 配置、会话数据库与插件状态，并非临时缓存。" },
            new { Name = "Codex 插件运行时", Path = User + @"\.cache\codex-runtimes", Kind = "运行时依赖", Note = "禁止删除。插件市场运行时目录，删除后已安装插件将失效。" },
            new { Name = "Codex 本地运行时", Path = Local + @"\OpenAI\Codex", Kind = "运行时依赖", Note = "禁止删除。包含 MCP 服务与本地执行节点。" },
            new { Name = "Antigravity 配置与状态", Path = User + @"\.gemini", Kind = "AI 工具状态库", Note = "禁止删除。包含插件、工作流、历史对话与认证状态，并非缓存。" },
            new { Name = "百度网盘程序模块", Path = Roam + @"\baidu\BaiduNetdisk\module", Kind = "软件核心模块", Note = "禁止删除。此目录为百度网盘运行模块本体，请使用应用内设置管理。" },
            new { Name = "微信本地数据与聊天记录", Path = Roam + @"\Tencent\WeChat", Kind = "个人重要数据", Note = "禁止删除。包含账号配置与本地数据，如需瘦身请使用微信自带存储空间管理。" }
        };

        foreach (var g in guards) {
            if (!Directory.Exists(g.Path)) continue;
            long size;
            if (!Dirs.TryGetValue(g.Path, out size)) {
                size = -1; // Excluded system dir, shown as protected without reading system area
            }
            Pages[0].Add(new Entry(g.Name, g.Path, size, g.Kind, g.Note, 8, size >= 0) {
                IsProtected = true,
                Chosen = false
            });
        }
    }

    static string Guide(string path, bool dir) {
        string p = path.ToLowerInvariant();
        if (p.EndsWith(".vhdx") || p.EndsWith(".vmdk")) return "虚拟磁盘可能保存整个运行环境，请在对应软件内压缩或迁移。";
        if (p.EndsWith(".iso") || p.EndsWith(".msi") || p.EndsWith(".exe")) return "可能是安装包或运行程序，请先确认用途和来源。";
        if (p.Contains(@"\downloads")) return "下载内容可能包含个人资料，请确认后手动整理或移到其他盘。";
        if (p.Contains("wechat") || p.Contains("weixin") || p.Contains("tencent") || p.Contains("xwechat")) return "可能包含聊天记录和附件，请用软件自带的存储管理功能整理。";
        if (p.Contains(@"\program files") || p.Contains(@"\programdata")) return "可能属于已装软件或共享组件，请优先使用应用自带管理工具。";
        if (p.Contains(@"\appdata\") || p.Contains(@"\.")) return "可能包含配置、存档或登录信息。只清理能确认用途的缓存。";
        return dir ? "展开目录检查占用，重要文件建议先备份再迁移。" : "请核对文件用途，确认后可手动移到其他盘。";
    }

    long Walk(string dir, Rule active) {
        cancel.ThrowIfCancellationRequested();
        Current = dir;
        Rule here;
        if (Rules.TryGetValue(dir, out here)) active = here;
        long total = 0;
        try {
            foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos()) {
                var attr = info.Attributes;
                if ((attr & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) { Links++; continue; }
                string path = info.FullName;
                bool folder = info is DirectoryInfo;
                if (Hidden(path, folder)) continue;
                if (folder) {
                    total += Walk(path, active);
                } else {
                    if ((++Count % 512) == 0) cancel.ThrowIfCancellationRequested();
                    var f = (FileInfo)info;
                    long size = f.Length;
                    total += size;
                    if (size >= 100L * 1024 * 1024) Pages[3].Add(FileRow(f));
                    if (active != null && active.Match(path, size, f.LastWriteTimeUtc.ToFileTimeUtc(), attr) && Cleaner.InScope(path)) {
                        active.Files.Add(new Candidate { Path = path, Bytes = size, Stamp = f.LastWriteTimeUtc.ToFileTimeUtc() });
                    }
                }
            }
        } catch (UnauthorizedAccessException) { Skipped++; } catch (IOException) { Skipped++; } catch (System.Security.SecurityException) { Skipped++; }

        Dirs[dir] = total;
        string parent = Path.GetDirectoryName(dir);
        if (total > 0 && CI.Equals(parent, User) && !CI.Equals(Path.GetFileName(dir), "AppData")) {
            string label = Path.GetFileName(dir);
            var alias = new Dictionary<string, string>(CI) {
                { "Desktop", "桌面" }, { "Downloads", "下载" }, { "Documents", "文档" },
                { "Pictures", "图片" }, { "Videos", "视频" }, { "Music", "音乐" }, { "Saved Games", "游戏存档" }
            };
            Pages[4].Add(new Entry(alias.ContainsKey(label) ? alias[label] : label, dir, total, "用户目录", Guide(dir, true), 5));
        }

        if (total > 0 && bases.Contains(parent, CI) && !bases.Contains(dir, CI) && !programs.Contains(dir, CI)) {
            string tag = CI.Equals(parent, bases[4]) ? "商店数据" : (CI.Equals(parent, bases[5]) || CI.Equals(parent, bases[6])) ? "Microsoft" : Path.GetFileName(parent);
            string hint = Guide(dir, true);
            string label = Path.GetFileName(dir);
            if (CI.Equals(label, "Temp")) hint = "临时目录可能包含正在运行的任务，勿整目录删除。";
            if (CI.Equals(label, "NVIDIA") || CI.Equals(label, "LGHUB")) hint = "包含硬件配置或驱动数据，请保留程序配置，只考虑单独列出的缓存。";
            if (CI.Equals(label, "Codex") || label.StartsWith("OpenAI.", StringComparison.OrdinalIgnoreCase)) hint = "可能包含会话记录、插件和运行环境，请保留。";
            if (CI.Equals(label, "OneDrive")) hint = "同步目录中的操作可能同步到云端，请通过 OneDrive 管理。";
            Pages[2].Add(new Entry(label, dir, total, tag, hint, 6));
        }
        return total;
    }

    static Entry FileRow(FileInfo f) {
        string ext = f.Extension.TrimStart('.').ToUpperInvariant();
        return new Entry(f.Name, f.FullName, f.Length, ext.Length > 0 && ext.Length < 12 ? ext : "文件", Guide(f.FullName, false), 9, false);
    }

    public List<Entry> Browse(string dir) {
        var list = new List<Entry>();
        if (!Dirs.ContainsKey(dir)) return list;
        foreach (var f in new DirectoryInfo(dir).EnumerateFileSystemInfos()) {
            if ((f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 || Hidden(f.FullName, f is DirectoryInfo)) continue;
            long bytes;
            if (f is DirectoryInfo) {
                if (Dirs.TryGetValue(f.FullName, out bytes)) {
                    list.Add(new Entry(f.Name, f.FullName, bytes, "文件夹", Guide(f.FullName, true), 5));
                }
            } else {
                list.Add(FileRow((FileInfo)f));
            }
        }
        return list.OrderByDescending(x => x.Size).ToList();
    }

    static string Target(string raw, bool file) {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        raw = Environment.ExpandEnvironmentVariables(raw.Trim()).Replace('/', '\\');
        if (file) {
            var m = Regex.Match(raw, "^\"?([a-z]:\\\\[^\"\\r\\n]*?\\.(?:exe|ico|dll))(?=[\", ]|$)", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            raw = Path.GetDirectoryName(m.Groups[1].Value);
        }
        return raw.Trim('"', ' ', '\\');
    }

    void Inventory() {
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var found = new HashSet<string>(CI);
        var names = new HashSet<string>(CI);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) {
            try {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var root = baseKey.OpenSubKey(key)) {
                    if (root == null) continue;
                    foreach (string id in root.GetSubKeyNames()) {
                        try {
                            using (var k = root.OpenSubKey(id)) {
                                if (k == null) continue;
                                string name = k.GetValue("DisplayName") as string;
                                if (string.IsNullOrWhiteSpace(name) || Convert.ToString(k.GetValue("SystemComponent")) == "1" || k.GetValue("ParentKeyName") != null ||
                                    Regex.IsMatch(name, @"^(?:Security Update for |Update for |Windows (?:Update|Setup)|Microsoft Update Health Tools|KB\d+)", RegexOptions.IgnoreCase)) continue;
                                string dir = Target(k.GetValue("InstallLocation") as string, false);
                                bool explicitPath = dir.Length > 2;
                                if (!explicitPath) dir = Target(k.GetValue("DisplayIcon") as string, true);
                                if (dir.Length < 3) dir = Target(k.GetValue("UninstallString") as string, true);
                                if (!dir.StartsWith(Root, StringComparison.OrdinalIgnoreCase) || dir.IndexOf(@"\Package Cache\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    !Dirs.ContainsKey(dir) || programs.Contains(dir, CI) || bases.Contains(dir, CI) || !names.Add(name + "\n" + dir)) continue;
                                found.Add(dir);
                                Pages[1].Add(new Entry(name, dir, Dirs[dir], explicitPath ? "安装目录" : "推测位置",
                                    (explicitPath ? "来自卸载登记。" : "根据程序图标或卸载程序推测，可能只覆盖部分文件。") + "显示目录大小，共享目录可能重复。卸载请前往系统设置。", 4) { Installed = true });
                            }
                        } catch (Exception) { Skipped++; }
                    }
                }
            } catch (Exception) { Skipped++; }
        }

        // Store apps listed safely without touching protected WindowsApps ACLs.
        try {
            using (var packs = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages")) {
                if (packs != null) {
                    foreach (string id in packs.GetSubKeyNames()) {
                        if (Regex.IsMatch(id, @"_cw5n1h2txyewy$|^(?:MicrosoftWindows\.|MicrosoftCorporationII\.WinAppRuntime|Microsoft\.(?:AccountsControl|ApplicationCompatibility|AsyncText|BioEnrollment|CredDialog|ECApp|Ink\.|LanguageExperience|LockApp|MPEG2Video|AVCEncoder|StartExperiences|WidgetsPlatform|WinAppRuntime|Winget\.Source|Windows|UI\.|NET\.|VCLibs|Services\.Store|StorePurchase|SecHealth|DesktopAppInstaller|Win32|AAD|HEIF|HEVC|WebMedia|VP9|AV1|Webp|RawImage|DirectX)|Windows\.|cr\.sb\.)", RegexOptions.IgnoreCase)) continue;
                        using (var keyItem = packs.OpenSubKey(id)) {
                            if (keyItem == null) continue;
                            string rootPath = keyItem.GetValue("PackageRootFolder") as string;
                            if (rootPath == null || !rootPath.StartsWith(@"C:\Program Files\WindowsApps\", StringComparison.OrdinalIgnoreCase)) continue;
                            string label = keyItem.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(label) || label.StartsWith("@") || label.StartsWith("ms-resource:")) label = id.Split('_')[0];
                            if (!names.Add("store:" + label)) continue;
                            Pages[1].Add(new Entry(label, rootPath, -1, "商店应用", "已登记在 C 盘。应用安装目录受系统保护，不读取其大小。请在系统设置中管理。", 4, false) { Installed = true });
                        }
                    }
                }
            }
        } catch (Exception) { Skipped++; }

        foreach (var dir in Dirs.Keys) {
            string parent = Path.GetDirectoryName(dir);
            if (!programs.Contains(parent, CI) || found.Contains(dir) || Dirs[dir] == 0) continue;
            Pages[1].Add(new Entry(Path.GetFileName(dir), dir, Dirs[dir], "程序目录", "补充发现的目录，可能包含多个组件或软件残留，不能据此判断已安装。", 8) { Installed = true });
        }
    }
}
}
