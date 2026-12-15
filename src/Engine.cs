using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanC {
public partial class Scanner {
    public const string Root = @"C:\";
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    public static readonly string User = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string Known(Environment.SpecialFolder id) {
        return Environment.GetFolderPath(id, Environment.SpecialFolderOption.DoNotVerify);
    }
    static readonly string Local = Known(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Roam = Known(Environment.SpecialFolder.ApplicationData);
    static readonly string Shared = Known(Environment.SpecialFolder.CommonApplicationData);
    static readonly string[] bases = { Local, Roam, User + @"\AppData\LocalLow", Shared, Local + @"\Packages", Local + @"\Microsoft", Roam + @"\Microsoft" };
    static readonly string[] programs = { Known(Environment.SpecialFolder.ProgramFiles), Known(Environment.SpecialFolder.ProgramFilesX86), Local + @"\Programs" };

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
    internal readonly Dictionary<string,string> RegisteredIcons = new Dictionary<string,string>(CI);
    public volatile string Current = "";
    public int Count, Skipped, Links;
    CancellationToken cancel;

    const string CachePattern = @"^(?:Cache_Data\\)?(?:[0-9a-f]{16}_[0-9s]|f_[0-9a-f]{6}|data_[0-3]|index|index-dir\\the-real-index)$";

    public void Add(string path, string name, string kind, string why, int style, int days, string pattern, bool auto = false) {
        if (!path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(path)) return;
        Rules[path] = new Rule { Root = path, Name = name, Why = why, Kind = kind, Days = days, Pattern = pattern, Auto = auto, Style = style };
    }

    public void Configure() {
        foreach(var root in TemporaryRoots()) {
            Add(root,"临时文件","临时文件","包含子目录。保留最近七天、程序、个人资料、项目和占用中的文件。",0,7,
                @"^(?:[^\\]+\\)*[^\\]+\.(?:tmp|temp|etl|log|dmp|cache|blob)$",true);
            if(Rules.ContainsKey(root))Rules[root].TempTree=true;
        }
        Add(Local + @"\CrashDumps", "应用崩溃转储", "错误转储", "排查崩溃时可能需要保留。", 7, 14, @"^[^\\]+\.dmp$");
        Add(Local + @"\D3DSCache", "系统显示数据", "着色器缓存", "重新生成时可能短暂卡顿。", 6, 14, @"^(?:[a-f0-9-]+\\)?[a-f0-9-]+\.dxcache$");
    }

    // Recognize a format and a bounded location, never a vendor or an arbitrary folder named Cache.
    static readonly Regex CacheLeaf = new Regex(@"\\(?:Cache|Code Cache|GPUCache|ShaderCache|GrShaderCache|GraphiteDawnCache|DawnCache|DXCache|GLCache|VkCache|Logs?|entries|content-v2|http-v2)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static Rule Recognize(string dir, string home) {
        if (string.IsNullOrEmpty(home) || !home.StartsWith(Root,StringComparison.OrdinalIgnoreCase) ||
            !dir.StartsWith(home + @"\",StringComparison.OrdinalIgnoreCase)) return null;
        string[] parts = dir.Substring(home.Length+1).Split('\\');
        if (parts.Length < 2 || parts.Length > 6 || parts.Any(x=>x.Length==0 || x=="." || x=="..")) return null;
        if (Regex.IsMatch(parts[0],@"^(?:Windows|Packages|Temp|Programs|VirtualStore|System|Package Cache|Microsoft\.Windows.*)$", RegexOptions.IgnoreCase)) return null;
        int n = parts.Length;
        string leaf = parts[n-1].ToLowerInvariant();
        bool profile = n>=4 && CI.Equals(parts[n-3],"User Data") && Regex.IsMatch(parts[n-2],@"^(Default|Profile \d+)$",RegexOptions.IgnoreCase);
        int owner = profile ? n-4 : n-2;
        if (!profile && CI.Equals(parts[owner],"User Data")) owner--;
        string kind, pattern, why;
        int style=1, days=14;
        bool auto=false;
        if (leaf=="entries" && n>=5 && CI.Equals(parts[n-2],"cache2") && CI.Equals(parts[n-4],"Profiles")) {
            owner=n-5; kind="网页缓存"; pattern=@"^[a-f0-9]{40}$"; why="页面资源会按需重新下载。";
        } else if (leaf=="content-v2" && n==3 && CI.Equals(parts[1],"_cacache")) {
            owner=0; kind="依赖下载缓存"; days=30; style=2;
            pattern=@"^sha(?:256|512)\\[a-f0-9]{2}\\[a-f0-9]{2}\\[a-f0-9]{60,124}$"; why="重新安装依赖时可能需要联网。";
        } else if (leaf=="http-v2" && n==3 && CI.Equals(parts[1],"cache")) {
            owner=0; kind="依赖下载缓存"; days=30; style=2;
            pattern=@"^(?:[a-f0-9]\\){5}[a-f0-9]{56}(?:\.body)?$"; why="重新安装依赖时可能需要联网。";
        } else if (owner<0 || owner>1 || (owner==1 && !profile && !CI.Equals(parts[n-2],"User Data"))) {
            return null;
        } else if (leaf=="log" || leaf=="logs") {
            kind="诊断日志"; days=30; style=3; why="排查故障时请保留。";
            pattern=@"^(?:debug|error|main|renderer|trace|app|crash|update)[-_.0-9]*\.log(?:\.\d+)?$";
        } else if (leaf=="dxcache" || leaf=="glcache" || leaf=="vkcache") {
            kind="着色器缓存"; style=6; why="下次运行时可能短暂卡顿。";
            pattern=@"^[a-f0-9]{8,64}\.(?:nvph|dxcache|glcache|bin|toc)$";
        } else if (leaf=="cache" || leaf=="code cache" || Regex.IsMatch(leaf,@"^(?:gpu|shader|grshader|graphitedawn|dawn)cache$")) {
            style=leaf=="cache"?1:leaf=="code cache"?2:6;
            kind="应用缓存";
            pattern=style==2?@"^(?:js|wasm)\\"+CachePattern.Substring(1):CachePattern;
            why="仅限符合磁盘缓存文件命名规则的旧文件，建议先关闭相关程序。";
            auto=profile && style!=6;
            if(auto)days=7;
        } else return null;
        if (owner<0 || owner>1) return null;
        string label=parts[owner];
        string suffix=(profile && !CI.Equals(parts[n-2],"Default") ? " "+parts[n-2] : "")+" · "+kind;

        return new Rule{Root=dir,Owner=label,Name=label+suffix,Kind=kind,Pattern=pattern,Days=days,Auto=auto,Style=style,Why=why};
    }

    Rule Discover(string dir) {
        if(!CacheLeaf.IsMatch(dir) || Sensitive(dir))return null;
        var rule=Recognize(dir,Local) ?? Recognize(dir,Roam);
        if(rule==null)return null;
        if(rule.Pattern==CachePattern && !Directory.Exists(Path.Combine(dir,"Cache_Data")) &&
           !File.Exists(Path.Combine(dir,"data_0")) && !Directory.Exists(Path.Combine(dir,"index-dir")))return null;
        if(rule.Auto) {
            // Require profile metadata in addition to the cache layout for preselection.
            string profile=ParentOf(dir);
            rule.Auto=File.Exists(Path.Combine(profile,"Preferences")) &&
                      File.Exists(Path.Combine(ParentOf(profile),"Local State"));
        }
        Rules[dir]=rule;
        return rule;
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
        Inventory();
        DiscoverFormats();
        Current="核对缓存文件的读取状态";
        CheckCandidates();
        foreach (var rule in Rules.Values.Concat(Recent.Values)) {
            if (rule.Files.Count == 0) continue;
            var display = string.IsNullOrEmpty(rule.Owner) ? null : OwnerName(rule.Owner);
            if (display != null) rule.Name = display + rule.Name.Substring(rule.Owner.Length);
            Pages[0].Add(rule.Row());
        }
        AddProtectedEntries();
        BuildReview();
        IndexCaches();
        BuildGroups();
        IndexManual();
        foreach (var page in Pages) {
            page.Sort((a, b) => {
                if (a.IsProtected != b.IsProtected) return a.IsProtected ? 1 : -1;
                return b.Size.CompareTo(a.Size);
            });
        }
    }

    void AddProtectedEntries() {
        var guards = new[] {
            new { Name = "系统安装维护文件", Path = Known(Environment.SpecialFolder.Windows) + @"\Installer", Kind = "系统保护目录", Note = "用于软件修复、更新与卸载，禁止清理。" },
            new { Name = "当前用户的应用数据", Path = Roam, Kind = "用户数据保护", Note = "可能包含账号、聊天记录和偏好。仅单独列出的缓存可以选择清理。" },
            new { Name = "共享应用数据", Path = Shared, Kind = "共享目录保护", Note = "可能包含共享配置、硬件数据和安装资源，仅展示占用。" }
        };
        foreach (var g in guards) {
            if (!g.Path.StartsWith(Root,StringComparison.OrdinalIgnoreCase) || !Directory.Exists(g.Path)) continue;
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
        if (p.Contains(@"\program files") || p.Contains(@"\programdata")) return "可能属于已装软件或共享组件，请优先使用应用自带管理工具。";
        if (Under(path,Local) || Under(path,Roam) || p.Contains(@"\appdata\") || p.Contains(@"\.")) return "可能包含配置、存档或登录信息。只清理能确认用途的缓存。";
        return dir ? "展开目录检查占用，重要文件建议先备份再迁移。" : "请核对文件用途，确认后可手动移到其他盘。";
    }

    long Walk(string dir, Rule active) {
        cancel.ThrowIfCancellationRequested();
        Current = dir;
        Rule here;
        if (Rules.TryGetValue(dir, out here)) active = here;
        else if (active == null) active = Discover(dir);
        long total = 0;
        try {
            foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos()) {
                var attr = info.Attributes;
                if ((attr & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) { Links++; Unread.Add("链接或离线  " + info.FullName); continue; }
                string path = info.FullName;
                bool folder = info is DirectoryInfo;
                if (Hidden(path, folder)) { HiddenRoots.Add(info); continue; }
                if (folder) {
                    total += Walk(path, active);
                } else {
                    if ((++Count % 512) == 0) cancel.ThrowIfCancellationRequested();
                    var f = (FileInfo)info;
                    long size = f.Length;
                    total += size;
                    Files.Add(new IndexedFile(dir, f, false));
                    if (size >= 100L * 1024 * 1024) Pages[3].Add(FileRow(f));
                    if (active != null && (!active.TempTree || f.CreationTimeUtc<=DateTime.UtcNow.AddDays(-active.Days))) TrackCandidate(active,path,size,f.LastWriteTimeUtc.ToFileTimeUtc(),attr);
                }
            }
        } catch (Exception ex) {
            if (!(ex is UnauthorizedAccessException || ex is IOException || ex is System.Security.SecurityException)) throw;
            Skipped++; Unread.Add(dir + "    " + ex.Message);
        }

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
                                var icon = k.GetValue("DisplayIcon") as string;
                                if (!string.IsNullOrWhiteSpace(icon)) RegisteredIcons[name] = icon;
                                var record = new InstallRecord(k,hive,view,id,name);
                                Records.Add(record);
                                IndexOwner(record,icon);
                                string dir = Target(k.GetValue("InstallLocation") as string, false);
                                bool explicitPath = dir.Length > 2;
                                if (!explicitPath) dir = Target(k.GetValue("DisplayIcon") as string, true);
                                if (dir.Length < 3) dir = Target(k.GetValue("UninstallString") as string, true);
                                if (!Regex.IsMatch(dir,@"^[A-Za-z]:\\.+") || dir.IndexOf(@"\Package Cache\", StringComparison.OrdinalIgnoreCase)>=0 ||
                                    programs.Contains(dir,CI) || bases.Contains(dir,CI))continue;
                                if (!dir.StartsWith(Root, StringComparison.OrdinalIgnoreCase)){
                                    if(new DriveInfo(Path.GetPathRoot(dir)).DriveType!=DriveType.Fixed || !Directory.Exists(dir) ||
                                       !names.Add(name+"\n"+dir))continue;
                                    record.Dir=dir;
                                    long kb;
                                    long estimate=long.TryParse(Convert.ToString(k.GetValue("EstimatedSize")),out kb) && kb>0 && kb<long.MaxValue/1024?kb*1024:-1;
                                    Pages[1].Add(new Entry(name,dir,estimate,Path.GetPathRoot(dir).Substring(0,2)+" 软件",
                                        "大小来自安装登记。确认后启动原厂卸载程序，退出后复查 C 盘关联缓存。",4,false) {Installed=true,Record=record,External=true});
                                    continue;
                                }
                                if(!Dirs.ContainsKey(dir) || !names.Add(name+"\n"+dir))continue;
                                found.Add(dir);
                                record.Dir = dir;
                                Pages[1].Add(new Entry(name, dir, Dirs[dir], explicitPath ? "安装目录" : "推测位置",
                                    (explicitPath ? "来自卸载登记。" : "根据程序图标或卸载程序推测，可能只覆盖部分文件。") + "显示目录大小，共享目录可能重复。卸载前请保存工作。", 4) { Installed = true, Record = record });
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
                            Pages[1].Add(new Entry(label, rootPath, -1, "商店应用", "已登记在 C 盘。应用安装目录受系统保护，不读取其大小。仅支持移除当前用户可管理的独立应用。", 4, false) { Installed = true, PackageId=id });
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
