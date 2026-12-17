using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CleanC {
public enum LeftoverKind {
    Category,
    Directory,
    File,
    RegistryKey,
    RegistryValue
}

public sealed class LeftoverNode : INotifyPropertyChanged {
    public event PropertyChangedEventHandler PropertyChanged;
    void Notify(string prop) {
        var h = PropertyChanged;
        if (h != null) h(this, new PropertyChangedEventArgs(prop));
    }

    bool? isChecked;
    bool isExpanded;
    bool suppressCascade;

    public LeftoverKind Kind { get; set; }
    public string Label { get; set; }
    public string Path { get; set; }
    public string Reason { get; set; }
    public string Detail { get; set; }
    public long Bytes { get; set; }
    public int FileCount { get; set; }
    public bool DefaultChecked { get; set; }

    // Registry-specific metadata
    public RegistryHive Hive { get; set; }
    public RegistryView View { get; set; }
    public string SubKeyPath { get; set; }
    public string ValueName { get; set; }
    public string ValuePreview { get; set; }

    public LeftoverNode Parent { get; set; }
    public ObservableCollection<LeftoverNode> Children { get; private set; }

    public LeftoverNode() {
        Children = new ObservableCollection<LeftoverNode>();
        View = RegistryView.Registry64;
        DefaultChecked = true;
        isChecked = true;
    }

    public bool IsCategory { get { return Kind == LeftoverKind.Category; } }
    public bool IsFileSystem { get { return Kind == LeftoverKind.Directory || Kind == LeftoverKind.File; } }
    public bool IsDirectory { get { return Kind == LeftoverKind.Directory; } }
    public bool IsFile { get { return Kind == LeftoverKind.File; } }
    public bool IsRegistryKey { get { return Kind == LeftoverKind.RegistryKey; } }
    public bool IsRegistryValue { get { return Kind == LeftoverKind.RegistryValue; } }
    public bool CanLocate { get { return IsFileSystem && Entry.IsLocalPath(Path); } }
    public bool HasReason { get { return !string.IsNullOrEmpty(Reason); } }
    public bool HasSize { get { return IsFileSystem && Bytes >= 0; } }

    public string DisplaySize {
        get {
            if (Kind == LeftoverKind.Directory) {
                if (FileCount == 0 && Bytes == 0) return "空目录";
                return Entry.Format(Bytes);
            }
            if (Kind == LeftoverKind.File) return Entry.Format(Bytes);
            return "";
        }
    }

    public string ToolTipText {
        get {
            if (Kind == LeftoverKind.Category) return Label;
            var sb = new StringBuilder();
            sb.Append(Path);
            if (Kind == LeftoverKind.RegistryValue && !string.IsNullOrEmpty(ValueName)) {
                sb.Append("\n键名: ").Append(ValueName);
                if (!string.IsNullOrEmpty(ValuePreview)) sb.Append("\n数据: ").Append(ValuePreview);
            }
            if (Kind == LeftoverKind.Directory) {
                sb.Append("\n包含 ").Append(FileCount.ToString("N0")).Append(" 个文件 · ").Append(Entry.Format(Bytes));
            } else if (Kind == LeftoverKind.File) {
                sb.Append("\n大小: ").Append(Entry.Format(Bytes));
            }
            if (!string.IsNullOrEmpty(Reason)) sb.Append("\n判定依据: ").Append(Reason);
            return sb.ToString();
        }
    }

    public bool? IsChecked {
        get { return isChecked; }
        set {
            // When user clicks an indeterminate box, switch cleanly to false or true.
            SetChecked(value, true, true);
        }
    }

    public bool IsExpanded {
        get { return isExpanded; }
        set {
            if (isExpanded != value) {
                isExpanded = value;
                Notify("IsExpanded");
            }
        }
    }

    public void AddChild(LeftoverNode child) {
        child.Parent = this;
        Children.Add(child);
    }

    internal void SetChecked(bool? value, bool updateChildren, bool updateParent) {
        if (isChecked == value && !updateChildren) return;
        if (suppressCascade) return;
        suppressCascade = true;
        try {
            isChecked = value;
            Notify("IsChecked");
            if (updateChildren && value.HasValue && Children.Count > 0) {
                foreach (var child in Children) {
                    child.SetChecked(value.Value, true, false);
                }
            }
            if (updateParent && Parent != null) {
                Parent.RecalculateFromChildren();
            }
        } finally {
            suppressCascade = false;
        }
    }

    internal void RecalculateFromChildren() {
        if (Children.Count == 0) return;
        bool anyTrue = false;
        bool anyFalse = false;
        bool anyNull = false;
        foreach (var child in Children) {
            if (child.IsChecked == true) anyTrue = true;
            else if (child.IsChecked == false) anyFalse = true;
            else anyNull = true;
        }
        bool? next;
        if (anyNull || (anyTrue && anyFalse)) next = null;
        else if (anyTrue) next = true;
        else next = false;
        if (isChecked != next) {
            isChecked = next;
            Notify("IsChecked");
        }
        if (Parent != null) Parent.RecalculateFromChildren();
    }
}

public sealed class UninstallContext {
    public string AppName { get; set; }
    public string InstallPath { get; set; }
    public string UninstallFile { get; set; }
    public string UninstallKeyPath { get; set; }
    public string RecordId { get; set; }
    public int RegistryFlags { get; set; }
    public bool IsStoreApp { get; set; }
    public string PackageId { get; set; }
    public string Publisher { get; set; }
    public string DisplayIcon { get; set; }
    public List<string> KnownRoots { get; private set; }
    public List<string> KnownRegistryHints { get; private set; }
    public List<string> OtherInstalledPaths { get; private set; }
    public HashSet<string> OtherInstalledTokens { get; private set; }

    // Optional overrides for unit testing in isolated roots
    public string[] CustomAppDataBases { get; set; }
    public string[] CustomShortcutBases { get; set; }
    public bool SkipDefaultSystemScan { get; set; }

    public UninstallContext() {
        KnownRoots = new List<string>();
        KnownRegistryHints = new List<string>();
        OtherInstalledPaths = new List<string>();
        OtherInstalledTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public static UninstallContext Capture(Scanner scan, Entry app) {
        var ctx = new UninstallContext {
            AppName = app.Name ?? "",
            InstallPath = CleanPath(app.Path),
            // The Steam client is shared by all games. Never match it or its folder as a leftover.
            UninstallFile = app.Record != null && !app.ViaSteam ? CleanPath(app.Record.FileName) : "",
            UninstallKeyPath = app.Record != null ? (app.Record.KeyPath ?? "") : "",
            RecordId = app.Record != null ? (app.Record.Id ?? "") : "",
            RegistryFlags = app.Record != null ? app.Record.Registry : 0,
            IsStoreApp = app.StoreReady || app.Type == "商店应用",
            PackageId = app.PackageId ?? ""
        };

        // Read rich metadata from the Uninstall registry key BEFORE the native uninstaller deletes it.
        if (app.Record != null && !string.IsNullOrEmpty(app.Record.Id) && app.Record.Registry > 0) {
            ReadUninstallMetadata(ctx);
        }

        if (scan != null) {
            try {
                var rel = scan.Related(app);
                foreach (var p in rel.Paths) AddUniquePath(ctx.KnownRoots, p);
                foreach (var c in rel.Caches) AddUniquePath(ctx.KnownRoots, c.Path);
                foreach (var h in rel.Hints) {
                    if (!string.IsNullOrWhiteSpace(h)) ctx.KnownRegistryHints.Add(h.Trim());
                }
            } catch { }

            if (scan.Pages != null && scan.Pages.Length > 1 && scan.Pages[1] != null) {
                foreach (var other in scan.Pages[1]) {
                    if (ReferenceEquals(other, app)) continue;
                    string op = CleanPath(other.Path);
                    if (!string.IsNullOrEmpty(op)) {
                        ctx.OtherInstalledPaths.Add(op);
                        string leaf = Path.GetFileName(op);
                        string lk = LeftoverScanner.NormalizeToken(leaf);
                        if (!string.IsNullOrEmpty(lk)) ctx.OtherInstalledTokens.Add(lk);
                    }
                    string nk = LeftoverScanner.NormalizeToken(other.Name);
                    if (!string.IsNullOrEmpty(nk)) ctx.OtherInstalledTokens.Add(nk);
                }
            }
        }

        return ctx;
    }

    static void AddUniquePath(List<string> list, string raw) {
        string clean = CleanPath(raw);
        if (string.IsNullOrEmpty(clean)) return;
        if (!list.Any(x => string.Equals(x, clean, StringComparison.OrdinalIgnoreCase))) {
            list.Add(clean);
        }
    }

    static void ReadUninstallMetadata(UninstallContext ctx) {
        try {
            var hive = (ctx.RegistryFlags & 3) == 1 ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
            var view = (ctx.RegistryFlags & 4) != 0 ? RegistryView.Registry32 : RegistryView.Registry64;
            using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + ctx.RecordId, false)) {
                if (key == null) return;
                var pub = key.GetValue("Publisher") as string;
                if (!string.IsNullOrWhiteSpace(pub)) ctx.Publisher = pub.Trim();
                var icon = key.GetValue("DisplayIcon") as string;
                if (!string.IsNullOrWhiteSpace(icon)) ctx.DisplayIcon = ExtractExecutablePath(icon);
                var loc = key.GetValue("InstallLocation") as string;
                if (!string.IsNullOrWhiteSpace(loc)) {
                    string cleanLoc = CleanPath(loc);
                    if (string.IsNullOrEmpty(ctx.InstallPath)) ctx.InstallPath = cleanLoc;
                    else AddUniquePath(ctx.KnownRoots, cleanLoc);
                }
            }
        } catch { }
    }

    internal static string CleanPath(string path) {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string p = path.Trim().Trim('"').Replace('/', '\\').Trim();
        while (p.Length > 3 && p.EndsWith("\\", StringComparison.Ordinal)) {
            p = p.Substring(0, p.Length - 1);
        }
        return p;
    }

    internal static string ExtractExecutablePath(string raw) {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var m = Regex.Match(raw.Trim(), @"^""?([A-Za-z]:\\[^""\r\n]*?\.(?:exe|ico|dll))", RegexOptions.IgnoreCase);
        return m.Success ? CleanPath(m.Groups[1].Value) : "";
    }
}

public sealed class LeftoverScanResult {
    public UninstallContext Context { get; set; }
    public LeftoverNode FileSystemCategory { get; set; }
    public LeftoverNode RegistryCategory { get; set; }
    public ObservableCollection<LeftoverNode> Roots { get; private set; }

    public LeftoverScanResult() {
        Roots = new ObservableCollection<LeftoverNode>();
    }

    public int FileSystemTopCount { get { return FileSystemCategory != null ? FileSystemCategory.Children.Count : 0; } }
    public int RegistryCount { get { return RegistryCategory != null ? RegistryCategory.Children.Count : 0; } }
    public int TotalTopCount { get { return FileSystemTopCount + RegistryCount; } }
    public long TotalBytes { get { return FileSystemCategory != null ? FileSystemCategory.Bytes : 0; } }
    public bool HasLeftovers { get { return TotalTopCount > 0; } }
}

public sealed class LeftoverFailure {
    public string Path { get; set; }
    public string Reason { get; set; }
    public bool IsRegistry { get; set; }
}

public sealed class LeftoverCleanResult {
    public int DeletedFiles { get; set; }
    public int DeletedDirectories { get; set; }
    public int DeletedRegistryKeys { get; set; }
    public int DeletedRegistryValues { get; set; }
    public long DeletedBytes { get; set; }
    public List<string> DeletedFilePaths { get; private set; }
    public List<LeftoverFailure> Failures { get; private set; }

    public LeftoverCleanResult() {
        DeletedFilePaths = new List<string>();
        Failures = new List<LeftoverFailure>();
    }

    public int TotalRegistryDeleted { get { return DeletedRegistryKeys + DeletedRegistryValues; } }
}

public static class LeftoverScanner {
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;

    static readonly Regex VersionTail = new Regex(
        @"(?:\s*[\(\[（【](?:x64|x86|64-?bit|32-?bit|user|system|machine|zh-?cn|en-?us)[\)\]）】]|\s+(?:版本|v|ver\.?)?\s*\d+(?:\.\d+)+.*$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly HashSet<string> GenericTokens = new HashSet<string>(CI) {
        "app", "apps", "application", "applications", "bin", "binaries", "build", "cache", "caches",
        "client", "common", "commonfiles", "config", "core", "data", "default", "desktop", "dev",
        "docs", "document", "documents", "download", "downloads", "driver", "drivers", "engine",
        "file", "files", "framework", "game", "games", "helper", "icon", "icons", "install",
        "installer", "launcher", "lib", "libs", "local", "locallow", "log", "logs", "main",
        "media", "microsoft", "module", "modules", "music", "net", "office", "package", "packages",
        "pictures", "plugin", "plugins", "program", "programdata", "programfiles", "programfilesx86",
        "programs", "public", "release", "resources", "roaming", "runtime", "sdk", "server",
        "service", "services", "setup", "shared", "software", "startmenu", "startup", "store",
        "support", "sys", "system", "system32", "syswow64", "temp", "tmp", "tool", "tools",
        "unins", "unins000", "unins001", "uninstall", "uninstaller", "update", "updater", "user",
        "userdata", "users", "util", "utils", "video", "videos", "win", "win32", "win64", "windows",
        "windowsapps", "wow6432node"
    };

    // Mega-vendors whose top-level folder or HKCU/HKLM\Software\<Vendor> key may host many apps.
    static readonly HashSet<string> MegaVendors = new HashSet<string>(CI) {
        "microsoft", "microsoftcorporation", "google", "googlellc", "tencent", "tencenttechnology",
        "alibaba", "alibabagroup", "baidu", "netease", "adobe", "adobesystems", "apple", "appleinc",
        "intel", "intelcorporation", "nvidia", "nvidiacorporation", "amd", "advancedmicrodevices",
        "oracle", "oraclecorporation", "mozilla", "valve", "steam", "jetbrains", "kingsoft",
        "bytedance", "meta", "facebook", "amazon", "huawei", "xiaomi", "lenovo", "asus", "dell",
        "hp", "logitech", "razer", "corsair", "steelseries", "vmware", "virtualbox", "python",
        "nodejs", "git", "github", "openai", "anthropic", "epicgames", "blizzard", "riotgames",
        "electronicarts", "ubisoft", "autodesk", "wondershare", "iobit", "360", "qihoo", "sogou",
        "qq", "wps", "feishu", "lark"
    };

    static readonly string WinDir = UninstallContext.CleanPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
    static readonly string UserProfile = UninstallContext.CleanPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    static readonly string LocalAppData = UninstallContext.CleanPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    static readonly string RoamingAppData = UninstallContext.CleanPath(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
    static readonly string LocalLowAppData = Path.Combine(UserProfile, @"AppData\LocalLow");
    static readonly string ProgramDataDir = UninstallContext.CleanPath(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
    static readonly string ProgramFilesDir = UninstallContext.CleanPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
    static readonly string ProgramFilesX86Dir = UninstallContext.CleanPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
    static readonly string SelfBaseDir = UninstallContext.CleanPath(AppDomain.CurrentDomain.BaseDirectory);

    static readonly HashSet<string> ReservedFsPaths = BuildReservedFsPaths();

    static HashSet<string> BuildReservedFsPaths() {
        var set = new HashSet<string>(CI);
        Action<string> add = p => {
            string c = UninstallContext.CleanPath(p);
            if (!string.IsNullOrEmpty(c)) set.Add(c);
        };
        add(WinDir);
        add(UserProfile);
        add(Path.GetDirectoryName(UserProfile)); // C:\Users
        add(Path.Combine(UserProfile, "AppData"));
        add(LocalAppData);
        add(RoamingAppData);
        add(LocalLowAppData);
        add(Path.Combine(LocalAppData, "Programs"));
        add(Path.Combine(LocalAppData, "Programs", "Common"));
        add(Path.Combine(LocalAppData, "Packages"));
        add(Path.Combine(LocalAppData, "Temp"));
        add(Path.Combine(LocalAppData, "Microsoft"));
        add(Path.Combine(RoamingAppData, "Microsoft"));
        add(Path.Combine(UserProfile, ".cache"));
        add(Path.Combine(UserProfile, "Desktop"));
        add(Path.Combine(UserProfile, "Documents"));
        add(Path.Combine(UserProfile, "Downloads"));
        add(Path.Combine(UserProfile, "Pictures"));
        add(Path.Combine(UserProfile, "Music"));
        add(Path.Combine(UserProfile, "Videos"));
        add(Path.Combine(UserProfile, "OneDrive"));
        add(ProgramDataDir);
        add(Path.Combine(ProgramDataDir, "Package Cache"));
        add(Path.Combine(ProgramDataDir, "Microsoft"));
        add(ProgramFilesDir);
        add(Path.Combine(ProgramFilesDir, "Common Files"));
        add(Path.Combine(ProgramFilesDir, "WindowsApps"));
        add(ProgramFilesX86Dir);
        add(Path.Combine(ProgramFilesX86Dir, "Common Files"));
        add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        add(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu));
        add(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));
        add(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu));
        add(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
        add(Environment.GetFolderPath(Environment.SpecialFolder.Startup));
        add(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
        return set;
    }

    public static string NormalizeToken(string text) {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string stripped = VersionTail.Replace(text.Trim(), "");
        var sb = new StringBuilder(stripped.Length);
        foreach (char c in stripped) {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    static bool IsSpecificToken(string token) {
        if (string.IsNullOrEmpty(token)) return false;
        if (GenericTokens.Contains(token) || MegaVendors.Contains(token)) return false;
        bool hasCjk = false;
        foreach (char c in token) {
            if (c >= 0x4E00 && c <= 0x9FFF) { hasCjk = true; break; }
        }
        return hasCjk ? token.Length >= 2 : token.Length >= 3;
    }

    static HashSet<string> BuildMatchTokens(UninstallContext ctx) {
        var raw = new List<string>();
        if (!string.IsNullOrWhiteSpace(ctx.AppName)) {
            raw.Add(ctx.AppName);
            // Handle brand titles like "CleanC · C 盘空间助手" or "Foo - Bar"
            int sep = ctx.AppName.IndexOfAny(new[] { '·', '—', '-', '|', '：', ':' });
            if (sep > 0) {
                string head = ctx.AppName.Substring(0, sep).Trim();
                if (head.Length >= 2) raw.Add(head);
            }
        }
        if (!string.IsNullOrEmpty(ctx.InstallPath)) {
            string leaf = Path.GetFileName(ctx.InstallPath);
            if (!string.IsNullOrWhiteSpace(leaf)) raw.Add(leaf);
        }
        if (!string.IsNullOrEmpty(ctx.DisplayIcon)) {
            string stem = Path.GetFileNameWithoutExtension(ctx.DisplayIcon);
            if (!string.IsNullOrWhiteSpace(stem)) raw.Add(stem);
        }
        if (!string.IsNullOrEmpty(ctx.RecordId) && !ctx.RecordId.StartsWith("{", StringComparison.Ordinal)) {
            raw.Add(ctx.RecordId);
        }

        var tokens = new HashSet<string>(CI);
        foreach (var item in raw) {
            string t = NormalizeToken(item);
            if (IsSpecificToken(t) && !ctx.OtherInstalledTokens.Contains(t)) {
                tokens.Add(t);
            }
        }
        return tokens;
    }

    static List<string> BuildInstallPrefixes(UninstallContext ctx) {
        var prefixes = new List<string>();
        Action<string> add = p => {
            string c = UninstallContext.CleanPath(p);
            if (string.IsNullOrEmpty(c) || !IsSafeDirectoryPath(c, ctx)) return;
            if (!prefixes.Any(x => CI.Equals(x, c))) prefixes.Add(c);
        };
        add(ctx.InstallPath);
        if (!string.IsNullOrEmpty(ctx.UninstallFile)) {
            string dir = Path.GetDirectoryName(ctx.UninstallFile);
            // Avoid adding Windows\Installer or Package Cache as an install prefix
            if (!string.IsNullOrEmpty(dir) &&
                dir.IndexOf(@"\Package Cache", StringComparison.OrdinalIgnoreCase) < 0 &&
                dir.IndexOf(@"\Windows\Installer", StringComparison.OrdinalIgnoreCase) < 0) {
                add(dir);
            }
        }
        return prefixes;
    }

    public static bool IsSafePathForDeletion(string path, UninstallContext ctx) {
        string clean = UninstallContext.CleanPath(path);
        if (string.IsNullOrEmpty(clean) || !Entry.IsLocalPath(clean)) return false;
        if (clean.Length <= 3) return false; // Drive root like C:\
        if (clean.IndexOf("..", StringComparison.Ordinal) >= 0) return false;

        // Never touch anything under Windows directory
        if (!string.IsNullOrEmpty(WinDir) && Scanner.Under(clean, WinDir)) return false;

        // Never delete reserved base roots or any ancestor of a reserved root
        foreach (var r in ReservedFsPaths) {
            if (CI.Equals(clean, r) || Scanner.Under(r, clean)) return false;
        }

        // Never delete CleanC's own running directory or its loaded native engine directory
        if (!string.IsNullOrEmpty(SelfBaseDir) &&
            (CI.Equals(clean, SelfBaseDir) || Scanner.Under(SelfBaseDir, clean))) {
            return false;
        }
        string engineDir = Path.Combine(LocalAppData, "CleanC", "Engine");
        if (CI.Equals(clean, engineDir) || Scanner.Under(engineDir, clean)) {
            return false;
        }

        // Never delete a folder that contains or equals another still-installed application
        if (ctx != null && ctx.OtherInstalledPaths != null) {
            foreach (var other in ctx.OtherInstalledPaths) {
                if (string.IsNullOrEmpty(other)) continue;
                if (CI.Equals(clean, other) || Scanner.Under(other, clean)) return false;
            }
        }
        return true;
    }

    static bool IsSafeDirectoryPath(string path, UninstallContext ctx) {
        if (!IsSafePathForDeletion(path, ctx)) return false;
        // Also prevent deleting bare mega-vendor root folders like AppData\Local\Google or Program Files\Microsoft
        string leaf = NormalizeToken(Path.GetFileName(path));
        string parent = UninstallContext.CleanPath(Path.GetDirectoryName(path));
        if (MegaVendors.Contains(leaf) && ReservedFsPaths.Contains(parent)) return false;
        return true;
    }

    public static bool IsProtectedRegistryKey(RegistryHive hive, string subKeyPath) {
        if (string.IsNullOrWhiteSpace(subKeyPath)) return true;
        string norm = subKeyPath.Trim('\\').Replace('/', '\\');
        var parts = norm.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return true; // Never delete top-level hive or bare "Software"

        string lower = norm.ToLowerInvariant();
        if (lower.StartsWith(@"system\") || lower == "system") return true;
        if (lower.StartsWith(@"sam\") || lower == "sam") return true;
        if (lower.StartsWith(@"security\") || lower == "security") return true;
        if (lower.StartsWith(@"hardware\") || lower == "hardware") return true;

        // Strip WOW6432Node when checking protected Windows paths
        string logical = lower;
        if (logical.StartsWith(@"software\wow6432node\")) {
            logical = "software\\" + logical.Substring(@"software\wow6432node\".Length);
        }

        if (logical == "software" || logical == @"software\wow6432node") return true;
        if (logical == @"software\classes" || logical == @"software\policies") return true;
        if (logical.StartsWith(@"software\microsoft\windows\") || logical == @"software\microsoft\windows" ||
            logical.StartsWith(@"software\microsoft\windows nt\") || logical == @"software\microsoft\windows nt") {
            // Only specific leaf keys under App Paths or Uninstall are allowed to be deleted as keys
            if (logical.StartsWith(@"software\microsoft\windows\currentversion\app paths\") &&
                parts.Length >= 6) return false;
            if (logical.StartsWith(@"software\microsoft\windows\currentversion\uninstall\") &&
                parts.Length >= 6) return false;
            return true;
        }
        if (logical.StartsWith(@"software\classes\")) {
            // Only allow specific Applications\<exe> keys
            if (logical.StartsWith(@"software\classes\applications\") && parts.Length >= 4) return false;
            return true;
        }

        // Prevent deleting bare Software\<MegaVendor>
        var logParts = logical.Split('\\');
        if (logParts.Length == 2 && logParts[0] == "software" && MegaVendors.Contains(NormalizeToken(logParts[1]))) {
            return true;
        }
        return false;
    }

    static bool IsProtectedRegistryValueContainer(string subKeyPath) {
        if (string.IsNullOrWhiteSpace(subKeyPath)) return true;
        string norm = subKeyPath.Trim('\\').Replace('/', '\\').ToLowerInvariant();
        if (norm.StartsWith(@"system\") || norm == "system") return true;
        if (norm.StartsWith(@"sam\") || norm.StartsWith(@"security\") || norm.StartsWith(@"hardware\")) return true;
        return false;
    }

    public static LeftoverScanResult Scan(UninstallContext ctx, Action<string> progress = null) {
        if (ctx == null) throw new ArgumentNullException("ctx");
        var result = new LeftoverScanResult { Context = ctx };
        var tokens = BuildMatchTokens(ctx);
        var prefixes = BuildInstallPrefixes(ctx);

        var fsNodes = ScanFileSystem(ctx, tokens, prefixes, progress);
        var regNodes = ScanRegistry(ctx, tokens, prefixes, progress);

        if (fsNodes.Count > 0) {
            long totalBytes = fsNodes.Sum(n => Math.Max(0, n.Bytes));
            var fsCat = new LeftoverNode {
                Kind = LeftoverKind.Category,
                Label = "文件系统（" + fsNodes.Count + " 个项目 · " + Entry.Format(totalBytes) + "）",
                Bytes = totalBytes,
                IsExpanded = true,
                DefaultChecked = true
            };
            foreach (var node in fsNodes) fsCat.AddChild(node);
            fsCat.RecalculateFromChildren();
            result.FileSystemCategory = fsCat;
            result.Roots.Add(fsCat);
        }

        if (regNodes.Count > 0) {
            var regCat = new LeftoverNode {
                Kind = LeftoverKind.Category,
                Label = "注册表（" + regNodes.Count + " 个项目）",
                IsExpanded = true,
                DefaultChecked = true
            };
            foreach (var node in regNodes) regCat.AddChild(node);
            regCat.RecalculateFromChildren();
            result.RegistryCategory = regCat;
            result.Roots.Add(regCat);
        }

        return result;
    }

    // ---- File System Deep Scanner ----

    static List<LeftoverNode> ScanFileSystem(UninstallContext ctx, HashSet<string> tokens, List<string> prefixes, Action<string> progress) {
        var candidates = new List<Tuple<string, string, bool>>(); // path, reason, isDir
        var seenDirs = new HashSet<string>(CI);
        var seenFiles = new HashSet<string>(CI);

        Action<string, string> addDir = (dirPath, reason) => {
            string clean = UninstallContext.CleanPath(dirPath);
            if (string.IsNullOrEmpty(clean) || !Directory.Exists(clean)) return;
            if (!IsSafeDirectoryPath(clean, ctx)) return;
            if (IsReparsePoint(clean)) return;
            if (seenDirs.Add(clean)) candidates.Add(Tuple.Create(clean, reason, true));
        };

        Action<string, string> addFile = (filePath, reason) => {
            string clean = UninstallContext.CleanPath(filePath);
            if (string.IsNullOrEmpty(clean) || !File.Exists(clean)) return;
            if (!IsSafePathForDeletion(clean, ctx)) return;
            if (seenFiles.Add(clean)) candidates.Add(Tuple.Create(clean, reason, false));
        };

        // 1. Original install path (supports C:, D:, E:, etc.)
        if (!string.IsNullOrEmpty(ctx.InstallPath)) {
            Report(progress, "检查安装目录: " + ctx.InstallPath);
            addDir(ctx.InstallPath, "原安装目录");
        }

        // 2. Known product roots gathered by CleanC engine before uninstall
        foreach (var root in ctx.KnownRoots) {
            Report(progress, "检查关联目录: " + root);
            addDir(root, "应用关联目录");
        }

        // 3. Scan standard AppData / ProgramData / Cache locations
        var bases = new List<Tuple<string, string>>();
        if (ctx.CustomAppDataBases != null) {
            foreach (var b in ctx.CustomAppDataBases) {
                if (!string.IsNullOrWhiteSpace(b)) bases.Add(Tuple.Create(UninstallContext.CleanPath(b), "应用数据残留"));
            }
        }
        if (!ctx.SkipDefaultSystemScan) {
            bases.Add(Tuple.Create(LocalAppData, "本地应用数据"));
            bases.Add(Tuple.Create(RoamingAppData, "漫游应用数据"));
            bases.Add(Tuple.Create(LocalLowAppData, "应用数据"));
            bases.Add(Tuple.Create(ProgramDataDir, "公共应用数据"));
            bases.Add(Tuple.Create(Path.Combine(LocalAppData, "Programs"), "用户程序目录"));
            bases.Add(Tuple.Create(Path.Combine(UserProfile, ".cache"), "用户缓存"));
            bases.Add(Tuple.Create(Path.Combine(LocalAppData, "Temp"), "临时目录残留"));
        }

        string pubToken = NormalizeToken(ctx.Publisher);
        foreach (var entry in bases) {
            string baseDir = entry.Item1;
            string reason = entry.Item2;
            if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir)) continue;
            Report(progress, "扫描目录: " + baseDir);
            string[] subDirs;
            try { subDirs = Directory.GetDirectories(baseDir); }
            catch { continue; }

            foreach (var sub in subDirs) {
                string name = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(name)) continue;
                if (MatchesAppDirectoryName(name, tokens)) {
                    addDir(sub, reason);
                    continue;
                }
                // Check depth 2 under Publisher folder (e.g. AppData\Local\<Publisher>\<App>)
                bool checkDepth2 = (!string.IsNullOrEmpty(pubToken) && CI.Equals(NormalizeToken(name), pubToken)) ||
                                   CI.Equals(name, "Microsoft") || CI.Equals(name, "Google") || CI.Equals(name, "Tencent");
                if (checkDepth2 && !IsReparsePoint(sub)) {
                    string[] nested;
                    try { nested = Directory.GetDirectories(sub); }
                    catch { continue; }
                    foreach (var child in nested) {
                        string childName = Path.GetFileName(child);
                        if (!string.IsNullOrEmpty(childName) && MatchesAppDirectoryName(childName, tokens)) {
                            addDir(child, reason);
                        }
                    }
                }
            }
        }

        // 4. Store app package data folder
        if (ctx.IsStoreApp && !string.IsNullOrEmpty(ctx.PackageId) && !ctx.SkipDefaultSystemScan) {
            var parts = ctx.PackageId.Split('_');
            if (parts.Length >= 2) {
                string family = parts[0] + "_" + parts[parts.Length - 1];
                addDir(Path.Combine(LocalAppData, "Packages", family), "商店应用数据");
            }
        }

        // 5. Scan Desktop & Start Menu shortcuts (.lnk)
        var shortcutBases = new List<Tuple<string, string, bool>>(); // dir, reason, allowSubfolderDelete
        if (ctx.CustomShortcutBases != null) {
            foreach (var sb in ctx.CustomShortcutBases) {
                if (!string.IsNullOrWhiteSpace(sb)) shortcutBases.Add(Tuple.Create(UninstallContext.CleanPath(sb), "快捷方式残留", true));
            }
        }
        if (!ctx.SkipDefaultSystemScan) {
            shortcutBases.Add(Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "桌面快捷方式残留", false));
            shortcutBases.Add(Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "公共桌面快捷方式残留", false));
            shortcutBases.Add(Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "开始菜单残留", true));
            shortcutBases.Add(Tuple.Create(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "公共开始菜单残留", true));
        }

        foreach (var sb in shortcutBases) {
            ScanShortcuts(sb.Item1, sb.Item2, sb.Item3, ctx, tokens, prefixes, addDir, addFile, progress);
        }

        // Collapse nested matches: if both A and A\B are matched directories, keep A; drop files inside matched dirs.
        var dirCandidates = candidates.Where(c => c.Item3)
            .OrderBy(c => c.Item1.Length)
            .ToList();
        var topDirs = new List<Tuple<string, string>>();
        foreach (var d in dirCandidates) {
            if (!topDirs.Any(parent => Scanner.Under(d.Item1, parent.Item1))) {
                topDirs.Add(Tuple.Create(d.Item1, d.Item2));
            }
        }

        var topFiles = candidates.Where(c => !c.Item3)
            .Where(f => !topDirs.Any(parent => Scanner.Under(f.Item1, parent.Item1)))
            .ToList();

        var nodes = new List<LeftoverNode>();
        foreach (var d in topDirs) {
            Report(progress, "统计残留大小: " + d.Item1);
            nodes.Add(BuildDirectoryNode(d.Item1, d.Item2));
        }
        foreach (var f in topFiles) {
            long len = 0;
            try { len = new FileInfo(f.Item1).Length; } catch { }
            nodes.Add(new LeftoverNode {
                Kind = LeftoverKind.File,
                Label = f.Item1,
                Path = f.Item1,
                Reason = f.Item2,
                Bytes = len,
                FileCount = 1,
                DefaultChecked = true
            });
        }

        nodes.Sort((a, b) => {
            int cmp = b.IsDirectory.CompareTo(a.IsDirectory);
            if (cmp != 0) return cmp;
            cmp = b.Bytes.CompareTo(a.Bytes);
            if (cmp != 0) return cmp;
            return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        });
        return nodes;
    }

    static bool MatchesAppDirectoryName(string folderName, HashSet<string> tokens) {
        if (tokens.Count == 0 || string.IsNullOrWhiteSpace(folderName)) return false;
        string lower = folderName.Trim().ToLowerInvariant();
        string norm = NormalizeToken(lower);
        if (tokens.Contains(norm)) return true;

        // Match common suffixes like "MyApp-updater", "MyApp Updater", "MyAppCache"
        string[] suffixes = { "-updater", "_updater", " updater", "updater", "-cache", "_cache" };
        foreach (var suf in suffixes) {
            if (lower.EndsWith(suf, StringComparison.Ordinal)) {
                string stem = NormalizeToken(lower.Substring(0, lower.Length - suf.Length));
                if (tokens.Contains(stem)) return true;
            }
        }
        return false;
    }

    static void ScanShortcuts(
        string baseDir, string reason, bool allowSubfolderDelete,
        UninstallContext ctx, HashSet<string> tokens, List<string> prefixes,
        Action<string, string> addDir, Action<string, string> addFile, Action<string> progress) {

        if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir)) return;
        Report(progress, "检查快捷方式: " + baseDir);

        try {
            foreach (var lnk in Directory.GetFiles(baseDir, "*.lnk")) {
                if (IsStaleAppShortcut(lnk, ctx, tokens, prefixes)) {
                    addFile(lnk, reason);
                }
            }
        } catch { }

        if (!allowSubfolderDelete) return;
        string[] subDirs;
        try { subDirs = Directory.GetDirectories(baseDir); }
        catch { return; }

        foreach (var sub in subDirs) {
            if (IsReparsePoint(sub)) continue;
            string name = Path.GetFileName(sub);
            string[] lnks;
            try { lnks = Directory.GetFiles(sub, "*.lnk", SearchOption.AllDirectories); }
            catch { continue; }

            if (MatchesAppDirectoryName(name, tokens)) {
                // Only remove the Start Menu folder if all shortcuts inside belong to this uninstalled app (or it is empty)
                if (lnks.Length == 0 || lnks.All(l => IsStaleAppShortcut(l, ctx, tokens, prefixes))) {
                    addDir(sub, reason);
                    continue;
                }
            }
            foreach (var lnk in lnks) {
                if (IsStaleAppShortcut(lnk, ctx, tokens, prefixes)) {
                    addFile(lnk, reason);
                }
            }
        }
    }

    static bool IsStaleAppShortcut(string lnkPath, UninstallContext ctx, HashSet<string> tokens, List<string> prefixes) {
        string target = TryResolveShortcutTarget(lnkPath);
        if (!string.IsNullOrEmpty(target)) {
            string cleanTarget = UninstallContext.CleanPath(target);
            bool pointsToApp = prefixes.Any(p => Scanner.Under(cleanTarget, p)) ||
                               (!string.IsNullOrEmpty(ctx.UninstallFile) && CI.Equals(cleanTarget, ctx.UninstallFile)) ||
                               (!string.IsNullOrEmpty(ctx.DisplayIcon) && CI.Equals(cleanTarget, ctx.DisplayIcon));
            if (pointsToApp) {
                // Target points to uninstalled app's directory (and either file is gone or its install dir is being removed)
                return !File.Exists(cleanTarget) || prefixes.Any(p => Scanner.Under(cleanTarget, p));
            }
            return false;
        }
        return false;
    }

    static LeftoverNode BuildDirectoryNode(string dirPath, string reason) {
        long totalBytes;
        int totalFiles;
        MeasureDirectory(dirPath, out totalBytes, out totalFiles);

        var node = new LeftoverNode {
            Kind = LeftoverKind.Directory,
            Label = dirPath + "\\",
            Path = dirPath,
            Reason = reason,
            Bytes = totalBytes,
            FileCount = totalFiles,
            DefaultChecked = true
        };

        // Populate direct children for tree inspection & granular unchecking when count is manageable
        try {
            var childDirs = Directory.GetDirectories(dirPath);
            var childFiles = Directory.GetFiles(dirPath);
            if (childDirs.Length + childFiles.Length > 0 && childDirs.Length + childFiles.Length <= 80) {
                var subNodes = new List<LeftoverNode>();
                foreach (var sub in childDirs) {
                    if (IsReparsePoint(sub)) continue;
                    long sb;
                    int sf;
                    MeasureDirectory(sub, out sb, out sf);
                    subNodes.Add(new LeftoverNode {
                        Kind = LeftoverKind.Directory,
                        Label = Path.GetFileName(sub) + "\\",
                        Path = sub,
                        Bytes = sb,
                        FileCount = sf,
                        DefaultChecked = true
                    });
                }
                foreach (var file in childFiles) {
                    long fl = 0;
                    try { fl = new FileInfo(file).Length; } catch { }
                    subNodes.Add(new LeftoverNode {
                        Kind = LeftoverKind.File,
                        Label = Path.GetFileName(file),
                        Path = file,
                        Bytes = fl,
                        FileCount = 1,
                        DefaultChecked = true
                    });
                }
                subNodes.Sort((a, b) => {
                    int cmp = b.IsDirectory.CompareTo(a.IsDirectory);
                    if (cmp != 0) return cmp;
                    cmp = b.Bytes.CompareTo(a.Bytes);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
                });
                foreach (var child in subNodes) node.AddChild(child);
            }
        } catch { }

        return node;
    }

    static void MeasureDirectory(string dir, out long bytes, out int files) {
        bytes = 0;
        files = 0;
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0) {
            string current = stack.Pop();
            if (IsReparsePoint(current)) continue;
            try {
                foreach (var file in Directory.EnumerateFiles(current)) {
                    files++;
                    try { bytes += new FileInfo(file).Length; } catch { }
                }
            } catch { }
            try {
                foreach (var sub in Directory.EnumerateDirectories(current)) {
                    if (!IsReparsePoint(sub)) stack.Push(sub);
                }
            } catch { }
        }
    }

    // ---- Registry Deep Scanner ----

    static List<LeftoverNode> ScanRegistry(UninstallContext ctx, HashSet<string> tokens, List<string> prefixes, Action<string> progress) {
        var nodes = new List<LeftoverNode>();
        var seen = new HashSet<string>(CI);

        Action<RegistryHive, RegistryView, string, string> addKey = (hive, view, subKey, reason) => {
            string cleanSub = subKey.Trim('\\');
            if (IsProtectedRegistryKey(hive, cleanSub)) return;
            string displayPath = FormatRegistryPath(hive, view, cleanSub);
            if (!seen.Add("K|" + displayPath)) return;
            if (!RegistryKeyExists(hive, view, cleanSub)) return;
            nodes.Add(new LeftoverNode {
                Kind = LeftoverKind.RegistryKey,
                Label = displayPath,
                Path = displayPath,
                Hive = hive,
                View = view,
                SubKeyPath = cleanSub,
                Reason = reason,
                DefaultChecked = true
            });
        };

        Action<RegistryHive, RegistryView, string, string, string, string> addValue = (hive, view, subKey, valName, valPreview, reason) => {
            string cleanSub = subKey.Trim('\\');
            if (IsProtectedRegistryValueContainer(cleanSub)) return;
            string displayPath = FormatRegistryPath(hive, view, cleanSub);
            if (!seen.Add("V|" + displayPath + "|" + valName)) return;
            string shortVal = string.IsNullOrEmpty(valName) ? "(默认)" : valName;
            nodes.Add(new LeftoverNode {
                Kind = LeftoverKind.RegistryValue,
                Label = displayPath + "  [" + shortVal + "]",
                Path = displayPath,
                Hive = hive,
                View = view,
                SubKeyPath = cleanSub,
                ValueName = valName,
                ValuePreview = valPreview ?? "",
                Reason = reason,
                DefaultChecked = true
            });
        };

        // 1. Scan HKCU\Software and HKLM\SOFTWARE (64 + 32 bit) for matching app keys
        var softwareTargets = new[] {
            Tuple.Create(RegistryHive.CurrentUser, RegistryView.Registry64),
            Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64),
            Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32)
        };
        string pubToken = NormalizeToken(ctx.Publisher);

        foreach (var target in softwareTargets) {
            Report(progress, "扫描注册表: " + FormatRegistryPath(target.Item1, target.Item2, "Software"));
            ScanSoftwareKey(target.Item1, target.Item2, tokens, pubToken, addKey);
        }

        // 2. Include hints found by CleanC engine if still present and safe
        foreach (var hint in ctx.KnownRegistryHints) {
            RegistryHive hive;
            string subKey;
            if (TryParseRegistryPath(hint, out hive, out subKey)) {
                addKey(hive, RegistryView.Registry64, subKey, "软件配置项");
            }
        }

        // 3. Scan path-referenced values (Run, RunOnce, MuiCache, AppCompatFlags, FeatureUsage)
        if (prefixes.Count > 0 || !string.IsNullOrEmpty(ctx.UninstallFile)) {
            Report(progress, "扫描自启动与路径关联注册表项…");

            // Auto-start Run / RunOnce (value data references install path)
            string[] runPaths = {
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                @"Software\Microsoft\Windows\CurrentVersion\RunOnce"
            };
            var matchedRunNames = new HashSet<string>(CI);
            foreach (var target in softwareTargets) {
                foreach (var rp in runPaths) {
                    ScanValuesByData(target.Item1, target.Item2, rp, prefixes, ctx, "自启动残留", (h, v, s, vn, vp, r) => {
                        matchedRunNames.Add(vn);
                        addValue(h, v, s, vn, vp, r);
                    });
                }
            }

            // StartupApproved\Run entries matching removed Run value names
            if (matchedRunNames.Count > 0) {
                string approvedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
                foreach (var target in softwareTargets) {
                    try {
                        using (var baseKey = RegistryKey.OpenBaseKey(target.Item1, target.Item2))
                        using (var key = baseKey.OpenSubKey(approvedPath, false)) {
                            if (key == null) continue;
                            foreach (var vn in key.GetValueNames()) {
                                if (matchedRunNames.Contains(vn)) {
                                    addValue(target.Item1, target.Item2, approvedPath, vn, "", "自启动状态残留");
                                }
                            }
                        }
                    } catch { }
                }
            }

            // Value-name-contains-path containers (exact Geek Uninstaller behavior!)
            var pathNameKeys = new[] {
                Tuple.Create(@"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", "程序名称缓存"),
                Tuple.Create(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", "兼容性记录残留"),
                Tuple.Create(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", "兼容性设置残留"),
                Tuple.Create(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\AppSwitched", "使用记录残留"),
                Tuple.Create(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FeatureUsage\ShowJumpView", "跳转列表残留")
            };
            foreach (var pk in pathNameKeys) {
                ScanValuesByName(RegistryHive.CurrentUser, RegistryView.Registry64, pk.Item1, prefixes, ctx, pk.Item2, addValue);
            }

            // App Paths\<exe> pointing to install path
            string appPathsRoot = @"Software\Microsoft\Windows\CurrentVersion\App Paths";
            foreach (var target in softwareTargets) {
                ScanAppPaths(target.Item1, target.Item2, appPathsRoot, prefixes, ctx, addKey);
            }

            // Classes\Applications\<exe> pointing to install path
            ScanClassesApplications(RegistryHive.CurrentUser, RegistryView.Registry64, prefixes, ctx, addKey);
            ScanClassesApplications(RegistryHive.LocalMachine, RegistryView.Registry64, prefixes, ctx, addKey);

            // Stale duplicate Uninstall keys pointing to the exact same install path (if original key was removed)
            foreach (var target in softwareTargets) {
                ScanStaleUninstallKeys(target.Item1, target.Item2, prefixes, ctx, addKey);
            }
        }

        // Collapse child keys if their parent key is already listed
        var keyNodes = nodes.Where(n => n.Kind == LeftoverKind.RegistryKey)
            .OrderBy(n => n.Path.Length)
            .ToList();
        var finalKeys = new List<LeftoverNode>();
        foreach (var k in keyNodes) {
            if (!finalKeys.Any(p => Scanner.Under(k.Path, p.Path))) {
                finalKeys.Add(k);
            }
        }
        var finalValues = nodes.Where(n => n.Kind == LeftoverKind.RegistryValue)
            .Where(v => !finalKeys.Any(p => Scanner.Under(v.Path, p.Path)))
            .ToList();

        var combined = new List<LeftoverNode>();
        combined.AddRange(finalKeys);
        combined.AddRange(finalValues);
        return combined;
    }

    static void ScanSoftwareKey(
        RegistryHive hive, RegistryView view, HashSet<string> tokens, string pubToken,
        Action<RegistryHive, RegistryView, string, string> addKey) {
        if (tokens.Count == 0) return;
        try {
            using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (var sw = baseKey.OpenSubKey("Software", false)) {
                if (sw == null) return;
                foreach (var name in sw.GetSubKeyNames()) {
                    if (MatchesAppDirectoryName(name, tokens)) {
                        addKey(hive, view, @"Software\" + name, "软件配置项");
                        continue;
                    }
                    bool checkDepth2 = (!string.IsNullOrEmpty(pubToken) && CI.Equals(NormalizeToken(name), pubToken)) ||
                                       CI.Equals(name, "Microsoft") || CI.Equals(name, "Google") || CI.Equals(name, "Tencent");
                    if (checkDepth2) {
                        try {
                            using (var vendorKey = sw.OpenSubKey(name, false)) {
                                if (vendorKey == null) continue;
                                foreach (var sub in vendorKey.GetSubKeyNames()) {
                                    if (MatchesAppDirectoryName(sub, tokens)) {
                                        addKey(hive, view, @"Software\" + name + @"\" + sub, "软件配置项");
                                    }
                                }
                            }
                        } catch { }
                    }
                }
            }
        } catch { }
    }

    static void ScanValuesByData(
        RegistryHive hive, RegistryView view, string subKey, List<string> prefixes, UninstallContext ctx, string reason,
        Action<RegistryHive, RegistryView, string, string, string, string> addValue) {
        try {
            using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (var key = baseKey.OpenSubKey(subKey, false)) {
                if (key == null) return;
                foreach (var vn in key.GetValueNames()) {
                    var data = key.GetValue(vn) as string;
                    if (string.IsNullOrWhiteSpace(data)) continue;
                    if (TextReferencesAppPath(data, prefixes, ctx)) {
                        addValue(hive, view, subKey, vn, data, reason);
                    }
                }
            }
        } catch { }
    }

    static void ScanValuesByName(
        RegistryHive hive, RegistryView view, string subKey, List<string> prefixes, UninstallContext ctx, string reason,
        Action<RegistryHive, RegistryView, string, string, string, string> addValue) {
        try {
            using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (var key = baseKey.OpenSubKey(subKey, false)) {
                if (key == null) return;
                foreach (var vn in key.GetValueNames()) {
                    if (string.IsNullOrWhiteSpace(vn)) continue;
                    if (TextReferencesAppPath(vn, prefixes, ctx)) {
                        var raw = key.GetValue(vn);
                        string preview = raw != null ? raw.ToString() : "";
                        if (preview.Length > 160) preview = preview.Substring(0, 160) + "…";
                        addValue(hive, view, subKey, vn, preview, reason);
                    }
                }
            }
        } catch { }
    }

    static void ScanAppPaths(
        RegistryHive hive, RegistryView view, string appPathsRoot, List<string> prefixes, UninstallContext ctx,
        Action<RegistryHive, RegistryView, string, string> addKey) {
        try {
            using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (var root = baseKey.OpenSubKey(appPathsRoot, false)) {
                if (root == null) return;
                foreach (var exeKeyName in root.GetSubKeyNames()) {
                    try {
                        using (var sub = root.OpenSubKey(exeKeyName, false)) {
                            if (sub == null) continue;
                            string defVal = sub.GetValue("") as string;
                            string pathVal = sub.GetValue("Path") as string;
                            if (TextReferencesAppPath(defVal, prefixes, ctx) || TextReferencesAppPath(pathVal, prefixes, ctx)) {
                                addKey(hive, view, appPathsRoot + @"\" + exeKeyName, "程序路径登记");
                            }
                        }
                    } catch { }
                }
            }
        } catch { }
    }

    static void ScanClassesApplications(
        RegistryHive hive, RegistryView view, List<string> prefixes, UninstallContext ctx,
        Action<RegistryHive, RegistryView, string, string> addKey) {
        string rootPath = @"Software\Classes\Applications";
        try {
            using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (var root = baseKey.OpenSubKey(rootPath, false)) {
                if (root == null) return;
                foreach (var exeKeyName in root.GetSubKeyNames()) {
                    try {
                        using (var cmd = root.OpenSubKey(exeKeyName + @"\shell\open\command", false)) {
                            if (cmd == null) continue;
                            string defVal = cmd.GetValue("") as string;
                            if (TextReferencesAppPath(defVal, prefixes, ctx)) {
                                addKey(hive, view, rootPath + @"\" + exeKeyName, "文件关联残留");
                            }
                        }
                    } catch { }
                }
            }
        } catch { }
    }

    static void ScanStaleUninstallKeys(
        RegistryHive hive, RegistryView view, List<string> prefixes, UninstallContext ctx,
        Action<RegistryHive, RegistryView, string, string> addKey) {
        if (string.IsNullOrEmpty(ctx.RecordId)) return;
        string rootPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        try {
            using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (var key = baseKey.OpenSubKey(rootPath + @"\" + ctx.RecordId, false)) {
                if (key == null) return;
                string dn = key.GetValue("DisplayName") as string;
                string loc = key.GetValue("InstallLocation") as string;
                string unins = key.GetValue("UninstallString") as string;
                // Only flag as stale if name matches AND install directory no longer exists or is empty
                bool matches = (!string.IsNullOrEmpty(dn) && CI.Equals(dn.Trim(), ctx.AppName.Trim())) ||
                               TextReferencesAppPath(loc, prefixes, ctx) ||
                               TextReferencesAppPath(unins, prefixes, ctx);
                if (matches && (string.IsNullOrEmpty(ctx.InstallPath) || !Directory.Exists(ctx.InstallPath) ||
                    (!string.IsNullOrEmpty(ctx.UninstallFile) && !File.Exists(ctx.UninstallFile)))) {
                    addKey(hive, view, rootPath + @"\" + ctx.RecordId, "残留卸载登记");
                }
            }
        } catch { }
    }

    static bool TextReferencesAppPath(string text, List<string> prefixes, UninstallContext ctx) {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string normalized = text.Replace('/', '\\');
        foreach (var prefix in prefixes) {
            int idx = normalized.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            // Ensure boundary before and after prefix (so C:\Apps\Foo doesn't match C:\Apps\FooBar)
            bool startOk = idx == 0 || normalized[idx - 1] == '"' || normalized[idx - 1] == ' ' || normalized[idx - 1] == '=' || normalized[idx - 1] == ';';
            int end = idx + prefix.Length;
            bool endOk = end == normalized.Length || normalized[end] == '\\' || normalized[end] == '"' || normalized[end] == ' ' || normalized[end] == ';' || normalized[end] == ',';
            if (startOk && endOk) return true;
        }
        if (!string.IsNullOrEmpty(ctx.DisplayIcon) &&
            normalized.IndexOf(ctx.DisplayIcon, StringComparison.OrdinalIgnoreCase) >= 0) {
            return true;
        }
        if (!string.IsNullOrEmpty(ctx.UninstallFile) &&
            ctx.UninstallFile.IndexOf(@"\System32\", StringComparison.OrdinalIgnoreCase) < 0 &&
            ctx.UninstallFile.IndexOf(@"\SysWOW64\", StringComparison.OrdinalIgnoreCase) < 0 &&
            normalized.IndexOf(ctx.UninstallFile, StringComparison.OrdinalIgnoreCase) >= 0) {
            return true;
        }
        return false;
    }

    static bool RegistryKeyExists(RegistryHive hive, RegistryView view, string subKey) {
        try {
            using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (var k = baseKey.OpenSubKey(subKey, false)) {
                return k != null;
            }
        } catch { return false; }
    }

    static string FormatRegistryPath(RegistryHive hive, RegistryView view, string subKey) {
        string hiveName = hive == RegistryHive.CurrentUser ? "HKEY_CURRENT_USER" : "HKEY_LOCAL_MACHINE";
        string clean = subKey.Trim('\\');
        if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32 &&
            clean.StartsWith(@"Software\", StringComparison.OrdinalIgnoreCase) &&
            !clean.StartsWith(@"Software\WOW6432Node\", StringComparison.OrdinalIgnoreCase)) {
            clean = @"Software\WOW6432Node\" + clean.Substring(@"Software\".Length);
        }
        return hiveName + @"\" + clean;
    }

    static bool TryParseRegistryPath(string fullPath, out RegistryHive hive, out string subKey) {
        hive = RegistryHive.CurrentUser;
        subKey = "";
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string p = fullPath.Trim();
        if (p.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase)) {
            hive = RegistryHive.CurrentUser;
            subKey = p.Substring(@"HKEY_CURRENT_USER\".Length);
            return true;
        }
        if (p.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)) {
            hive = RegistryHive.CurrentUser;
            subKey = p.Substring(@"HKCU\".Length);
            return true;
        }
        if (p.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase)) {
            hive = RegistryHive.LocalMachine;
            subKey = p.Substring(@"HKEY_LOCAL_MACHINE\".Length);
            return true;
        }
        if (p.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase)) {
            hive = RegistryHive.LocalMachine;
            subKey = p.Substring(@"HKLM\".Length);
            return true;
        }
        return false;
    }

    static bool IsReparsePoint(string path) {
        try {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        } catch { return true; }
    }

    static void Report(Action<string> progress, string message) {
        if (progress != null) progress(message);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    static bool HasProcessUnder(string dirPath) {
        if (string.IsNullOrEmpty(dirPath)) return false;
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        var sb = new StringBuilder(1024);
        foreach (var proc in System.Diagnostics.Process.GetProcesses()) {
            using (proc) {
                IntPtr h = IntPtr.Zero;
                try {
                    h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                    if (h == IntPtr.Zero) continue;
                    int size = sb.Capacity;
                    if (QueryFullProcessImageName(h, 0, sb, ref size)) {
                        string exe = UninstallContext.CleanPath(sb.ToString(0, size));
                        if (Scanner.Under(exe, dirPath)) return true;
                    }
                } catch { } finally {
                    if (h != IntPtr.Zero) CloseHandle(h);
                }
            }
        }
        return false;
    }

    public static void WaitForInstallerSettle(UninstallContext ctx, Action<string> progress, System.Threading.CancellationToken token) {
        if (ctx == null) return;
        Report(progress, "已检测到卸载完成，正在等待原卸载程序清理收尾…");
        if (token.WaitHandle.WaitOne(1000)) return;
        if (string.IsNullOrEmpty(ctx.InstallPath) || !Directory.Exists(ctx.InstallPath)) return;

        int prevFiles = -1;
        long prevBytes = -1;
        int stableTicks = 0;
        for (int i = 0; i < 20 && !token.IsCancellationRequested; i++) {
            if (!Directory.Exists(ctx.InstallPath)) return;
            bool procAlive = HasProcessUnder(ctx.InstallPath);
            long bytes;
            int files;
            MeasureDirectory(ctx.InstallPath, out bytes, out files);
            if (!procAlive && files == prevFiles && bytes == prevBytes) {
                stableTicks++;
                if (stableTicks >= 2) return;
            } else {
                stableTicks = 0;
                prevFiles = files;
                prevBytes = bytes;
            }
            if (token.WaitHandle.WaitOne(600)) return;
        }
    }

    // ---- Shell Link (.lnk) COM Resolver ----

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLinkCom { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    public static string TryResolveShortcutTarget(string lnkPath) {
        object com = null;
        try {
            com = new ShellLinkCom();
            var link = (IShellLinkW)com;
            var file = (IPersistFile)com;
            file.Load(lnkPath, 0); // STGM_READ
            var sb = new StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            string target = sb.ToString();
            if (!string.IsNullOrWhiteSpace(target)) return Environment.ExpandEnvironmentVariables(target);
        } catch { } finally {
            if (com != null) {
                try { Marshal.FinalReleaseComObject(com); } catch { }
            }
        }
        return "";
    }

    // ---- Deletion Engine ----

    public static LeftoverCleanResult DeleteSelected(LeftoverScanResult scanResult, Action<string> progress = null) {
        var clean = new LeftoverCleanResult();
        if (scanResult == null) return clean;
        var ctx = scanResult.Context;

        if (scanResult.FileSystemCategory != null) {
            foreach (var node in scanResult.FileSystemCategory.Children) {
                DeleteFileSystemNode(node, ctx, clean, progress);
            }
        }

        if (scanResult.RegistryCategory != null) {
            foreach (var node in scanResult.RegistryCategory.Children) {
                if (node.IsChecked != true) continue;
                DeleteRegistryNode(node, clean, progress);
            }
        }

        return clean;
    }

    static void DeleteFileSystemNode(LeftoverNode node, UninstallContext ctx, LeftoverCleanResult clean, Action<string> progress) {
        if (node.IsChecked == false) return;

        if (node.Kind == LeftoverKind.File) {
            if (node.IsChecked != true) return;
            DeleteSingleFile(node.Path, ctx, clean, progress);
            return;
        }

        if (node.Kind == LeftoverKind.Directory) {
            if (!IsSafeDirectoryPath(node.Path, ctx)) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Path, Reason = "受保护路径，已跳过" });
                return;
            }
            if (node.IsChecked == null && node.Children.Count > 0) {
                // Partial selection: only remove checked children, then remove directory if now empty
                foreach (var child in node.Children) {
                    DeleteFileSystemNode(child, ctx, clean, progress);
                }
                TryRemoveEmptyDirectory(node.Path, clean);
            } else if (node.IsChecked == true) {
                DeleteDirectoryTreeSafe(node.Path, ctx, clean, progress);
            }
        }
    }

    static void DeleteSingleFile(string filePath, UninstallContext ctx, LeftoverCleanResult clean, Action<string> progress) {
        Report(progress, filePath);
        if (!IsSafePathForDeletion(filePath, ctx)) {
            clean.Failures.Add(new LeftoverFailure { Path = filePath, Reason = "受保护路径，已跳过" });
            return;
        }
        if (!File.Exists(filePath)) return;
        try {
            var info = new FileInfo(filePath);
            long size = info.Length;
            if ((info.Attributes & FileAttributes.ReadOnly) != 0) {
                info.Attributes = info.Attributes & ~FileAttributes.ReadOnly;
            }
            File.Delete(filePath);
            clean.DeletedFiles++;
            clean.DeletedBytes += size;
            clean.DeletedFilePaths.Add(filePath);
        } catch (UnauthorizedAccessException) {
            clean.Failures.Add(new LeftoverFailure { Path = filePath, Reason = "权限不足或文件被占用" });
        } catch (IOException) {
            clean.Failures.Add(new LeftoverFailure { Path = filePath, Reason = "文件正被占用" });
        } catch (Exception ex) {
            clean.Failures.Add(new LeftoverFailure { Path = filePath, Reason = ex.Message });
        }
    }

    static void DeleteDirectoryTreeSafe(string dirPath, UninstallContext ctx, LeftoverCleanResult clean, Action<string> progress) {
        if (!Directory.Exists(dirPath)) return;
        if (!IsSafeDirectoryPath(dirPath, ctx)) {
            clean.Failures.Add(new LeftoverFailure { Path = dirPath, Reason = "受保护路径，已跳过" });
            return;
        }
        // Never traverse into a junction / symlink; delete the link node itself only.
        if (IsReparsePoint(dirPath)) {
            try {
                Directory.Delete(dirPath, false);
                clean.DeletedDirectories++;
            } catch (Exception ex) {
                clean.Failures.Add(new LeftoverFailure { Path = dirPath, Reason = ex.Message });
            }
            return;
        }

        string[] files = null;
        try { files = Directory.GetFiles(dirPath); }
        catch (UnauthorizedAccessException) {
            clean.Failures.Add(new LeftoverFailure { Path = dirPath, Reason = "无权限读取目录" });
            return;
        } catch (Exception ex) {
            clean.Failures.Add(new LeftoverFailure { Path = dirPath, Reason = ex.Message });
            return;
        }

        foreach (var file in files) {
            DeleteSingleFile(file, ctx, clean, progress);
        }

        string[] subDirs = null;
        try { subDirs = Directory.GetDirectories(dirPath); }
        catch { subDirs = new string[0]; }

        foreach (var sub in subDirs) {
            DeleteDirectoryTreeSafe(sub, ctx, clean, progress);
        }

        Report(progress, dirPath);
        try {
            var attrs = File.GetAttributes(dirPath);
            if ((attrs & FileAttributes.ReadOnly) != 0) {
                File.SetAttributes(dirPath, attrs & ~FileAttributes.ReadOnly);
            }
            Directory.Delete(dirPath, false);
            clean.DeletedDirectories++;
        } catch (IOException) {
            // Directory not empty because an inner file was locked (already recorded) or dir itself locked
            if (!clean.Failures.Any(f => Scanner.Under(f.Path, dirPath))) {
                clean.Failures.Add(new LeftoverFailure { Path = dirPath, Reason = "目录被占用或非空" });
            }
        } catch (UnauthorizedAccessException) {
            clean.Failures.Add(new LeftoverFailure { Path = dirPath, Reason = "权限不足，无法删除目录" });
        } catch (Exception ex) {
            clean.Failures.Add(new LeftoverFailure { Path = dirPath, Reason = ex.Message });
        }
    }

    static void TryRemoveEmptyDirectory(string dirPath, LeftoverCleanResult clean) {
        try {
            if (Directory.Exists(dirPath) && !IsReparsePoint(dirPath) && !Directory.EnumerateFileSystemEntries(dirPath).Any()) {
                Directory.Delete(dirPath, false);
                clean.DeletedDirectories++;
            }
        } catch { }
    }

    static void DeleteRegistryNode(LeftoverNode node, LeftoverCleanResult clean, Action<string> progress) {
        Report(progress, node.Label);
        if (node.Kind == LeftoverKind.RegistryKey) {
            if (IsProtectedRegistryKey(node.Hive, node.SubKeyPath)) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Path, Reason = "受保护注册表项，已跳过", IsRegistry = true });
                return;
            }
            try {
                int slash = node.SubKeyPath.LastIndexOf('\\');
                string parentPath = slash > 0 ? node.SubKeyPath.Substring(0, slash) : "";
                string leafName = slash > 0 ? node.SubKeyPath.Substring(slash + 1) : node.SubKeyPath;
                using (var baseKey = RegistryKey.OpenBaseKey(node.Hive, node.View))
                using (var parent = string.IsNullOrEmpty(parentPath) ? baseKey : baseKey.OpenSubKey(parentPath, true)) {
                    if (parent == null) return;
                    parent.DeleteSubKeyTree(leafName, false);
                    clean.DeletedRegistryKeys++;
                }
            } catch (UnauthorizedAccessException) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Path, Reason = "权限不足（可能需要管理员权限）", IsRegistry = true });
            } catch (System.Security.SecurityException) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Path, Reason = "权限不足", IsRegistry = true });
            } catch (Exception ex) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Path, Reason = ex.Message, IsRegistry = true });
            }
            return;
        }

        if (node.Kind == LeftoverKind.RegistryValue) {
            if (IsProtectedRegistryValueContainer(node.SubKeyPath)) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Label, Reason = "受保护注册表位置，已跳过", IsRegistry = true });
                return;
            }
            try {
                using (var baseKey = RegistryKey.OpenBaseKey(node.Hive, node.View))
                using (var key = baseKey.OpenSubKey(node.SubKeyPath, true)) {
                    if (key == null) return;
                    key.DeleteValue(node.ValueName, false);
                    clean.DeletedRegistryValues++;
                }
            } catch (UnauthorizedAccessException) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Label, Reason = "权限不足（可能需要管理员权限）", IsRegistry = true });
            } catch (System.Security.SecurityException) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Label, Reason = "权限不足", IsRegistry = true });
            } catch (Exception ex) {
                clean.Failures.Add(new LeftoverFailure { Path = node.Label, Reason = ex.Message, IsRegistry = true });
            }
        }
    }
}
}
