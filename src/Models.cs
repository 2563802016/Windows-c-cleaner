using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace CleanC {
public class Entry : INotifyPropertyChanged {
    public event PropertyChangedEventHandler PropertyChanged;
    void Notify(string prop) {
        var h = PropertyChanged;
        if (h != null) h(this, new PropertyChangedEventArgs(prop));
    }

    bool chosen;
    bool open;
    double bar;

    public string Name { get; set; }
    public string Path { get; set; }
    public string Type { get; set; }
    public string Note { get; set; }
    public long Size { get; set; }
    public bool Folder { get; set; }
    public bool Installed { get; set; }
    public bool IsProtected { get; set; }
    public Geometry IconGeometry { get; set; }
    public string Tint { get; set; }
    public string Ink { get; set; }
    public Rule Rule { get; set; }

    public bool Chosen {
        get { return chosen; }
        set { if (chosen != value) { chosen = value; Notify("Chosen"); } }
    }

    public bool Open {
        get { return open; }
        set { if (open != value) { open = value; Notify("Open"); } }
    }

    public double Bar {
        get { return bar; }
        set { if (Math.Abs(bar - value) > 0.01) { bar = value; Notify("Bar"); } }
    }

    public string Display { get { return Size < 0 ? "受保护" : Format(Size); } }
    public bool CanClean { get { return Rule != null && !IsProtected; } }
    public bool HasFolder { get { return Folder; } }
    public bool CanLocate { get { return Type != "商店应用" && !string.IsNullOrEmpty(Path); } }
    public bool HasSettings { get { return Installed; } }
    public bool Locked { get { return !CanClean; } }
    public bool IsFile { get { return !Folder && !CanClean && !Installed && !IsProtected; } }

    public string Advice {
        get {
            if (IsProtected) return "勿动保护";
            if (CanClean) return Rule.Auto ? "推荐清理" : "可选清理";
            if (Installed) {
                return Type == "程序目录" || Regex.IsMatch(Name, @"驱动|Driver|Runtime|Redistributable|Microsoft Edge|Framework|PhysX|Vulkan|SDK|Service|Vanguard|AntiCheat", RegexOptions.IgnoreCase)
                    ? "建议保留"
                    : "按需卸载";
            }
            if (Path.IndexOf(@"\AppData\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                Path.StartsWith(@"C:\Program", StringComparison.OrdinalIgnoreCase) ||
                Path.Contains(@"\.") ||
                !Path.StartsWith(Scanner.User + @"\", StringComparison.OrdinalIgnoreCase)) {
                return "建议保留";
            }
            return "手动核对";
        }
    }

    public string AdviceInk {
        get {
            switch (Advice) {
                case "推荐清理": return "#059669";
                case "可选清理": return "#B45309";
                case "按需卸载": return "#2563EB";
                case "勿动保护": return "#4B5563";
                case "建议保留": return "#475569";
                default: return "#B45309";
            }
        }
    }

    public string AdviceBg {
        get {
            switch (Advice) {
                case "推荐清理": return "#ECFDF5";
                case "可选清理": return "#FEF3C7";
                case "按需卸载": return "#EFF6FF";
                case "勿动保护": return "#F3F4F6";
                case "建议保留": return "#F1F5F9";
                default: return "#FEF3C7";
            }
        }
    }

    public string Caption {
        get {
            if (CanClean) return Rule.Files.Count.ToString("N0") + " 个文件  ·  " + Note;
            return Note;
        }
    }

    public Entry(string name, string path, long size, string type, string note, int style, bool folder = true) {
        Name = name;
        Path = path;
        Size = size;
        Type = type;
        Note = note;
        Folder = folder;
        IconGeometry = Icons.GetEntryIcon(style);
        Tint = Icons.GetTint(style);
        Ink = Icons.GetInk(style);
    }

    public static string Format(long bytes) {
        if (bytes < 0) return "0 B";
        double n = bytes;
        int i = 0;
        while (n >= 1024 && i < 4) { i++; n /= 1024; }
        return n.ToString(i == 0 ? "0" : i >= 3 ? "0.00" : "0.#") + " " + new[] { "B", "KB", "MB", "GB", "TB" }[i];
    }
}

public class Candidate {
    public string Path { get; set; }
    public long Bytes { get; set; }
    public long Stamp { get; set; }
    public string Info { get { return Entry.Format(Bytes) + "    " + Path; } }
}

public class Rule {
    public string Root { get; set; }
    public string Name { get; set; }
    public string Why { get; set; }
    public string Kind { get; set; }
    public string Pattern { get; set; }
    public int Days { get; set; }
    public int Style { get; set; }
    public bool Auto { get; set; }
    public List<Candidate> Files = new List<Candidate>();

    public bool Match(string path, long size, long stamp, FileAttributes attr) {
        if (size <= 0 || stamp <= 0 || stamp > DateTime.UtcNow.AddDays(-Days).ToFileTimeUtc() ||
            (attr & (FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory | FileAttributes.Encrypted)) != 0 ||
            !path.StartsWith(Root + @"\", StringComparison.OrdinalIgnoreCase)) {
            return false;
        }
        string rel = path.Substring(Root.Length + 1);
        return rel.IndexOf(':') < 0 && !rel.Contains(@"..\") && Regex.IsMatch(rel, Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public Entry Row() {
        return new Entry(Name, Root, Files.Sum(f => f.Bytes), Kind, Days + " 天前的" + Kind + "。" + Why, Style, false) {
            Rule = this,
            Chosen = Auto
        };
    }
}

public class CleanResult {
    public int DeletedCount { get; set; }
    public int SkippedCount { get; set; }
    public long DeletedBytes { get; set; }
    public long FreeBefore { get; set; }
    public long FreeAfter { get; set; }
    public long NetChange { get { return FreeAfter - FreeBefore; } }
}
}
