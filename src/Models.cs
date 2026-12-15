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

    public bool IsLocation {get;set;}
    public bool StandardRow {get{return !IsLocation;}}
    public string OwnerLabel;
    public long ManualBytes;
    public bool ManualPath {get{return IsLocation && CanManual && Parts.Count==0;}}
    public bool PathSelectable {get{return Selectable || ManualPath;}}
    public bool ShowBulkSelection {get{return IsBranch && Open && Children!=null && Children.Any(x=>x.IsLocation && x.PathSelectable);}}
    public bool HasManual {get{return ShowBulkSelection && Children.Any(x=>x.ManualPath);}}
    public bool HasOptional {get{return ShowBulkSelection && Children.Any(x=>x.HasOptionalParts);}}
    public bool HasOptionalParts {get{return IsLocation && Selectable && Parts.Any(p=>!p.Rule.Auto);}}
    public bool AllManualMarked {get{return HasManual && Children.All(x=>!x.ManualPath || x.ManualMarked);}}
    public bool AllOptionalMarked {get{return HasOptional && Children.Where(x=>x.HasOptionalParts).All(x=>x.Parts.All(p=>p.Rule.Auto || p.Chosen));}}
    public bool AllMarked {get{return ShowBulkSelection && Children.All(x=>!x.PathSelectable || x.Selection==true);}}
    public string ManualAction {get{return AllManualMarked?"取消需确认":"全选需确认";}}
    public string OptionalAction {get{return AllOptionalMarked?"取消可选清理":"全选可选清理";}}
    public string AllAction {get{return AllMarked?"取消全选":"全选";}}
    public string BulkSummary {
        get {
            if(!ShowBulkSelection)return "";
            int hidden=Children.Skip(Limit).Count(e=>e.PathSelectable);
            int partial=Children.Count(e=>e.PathSelectable && e.Selection==null);
            return "已选 "+Children.Count(e=>e.PathSelectable && e.Selection==true)+" / "+Children.Count(e=>e.PathSelectable)+" 项"
                +(partial>0?"   ·   部分选中 "+partial+" 项":"")+"   ·   "+Format(Children.Sum(e=>e.CheckedBytes))
                +(hidden>0?"   ·   含未展开 "+hidden+" 项":"");
        }
    }
    public void RefreshBulkSelection(){
        Notify("ShowBulkSelection");Notify("HasManual");Notify("HasOptional");
        Notify("ManualAction");Notify("OptionalAction");Notify("AllAction");Notify("BulkSummary");
    }
    public bool ManualMarked {get{return ManualPath && Sources[0].Chosen;}}
    public long CheckedBytes {get{return ManualMarked?ManualBytes:Parts.Where(p=>p.Chosen).Sum(p=>p.Size);}}
    public string PathTitle {get{
        if(IsLocation && Parts.Any(p=>p.Rule.TempFiles!=null))
            return Path+(Parts.Any(p=>p.Rule.TempTree)?"   （含全部子目录）":"   （含子目录，不含推荐项）");
        return IsLocation && Sources[0].Evidence!=null?Path+"   （仅 "+Sources[0].Evidence.Count+" 个匹配文件）":Path;
    }}
    public string PathAdvice {get{return ManualPath?"需确认":Selectable?Advice:"只读";}}
    public string PathSize {get{
        if(!PathSelectable)return Display;
        long bytes=ManualPath?ManualBytes:Parts.Sum(p=>p.Size);
        return Format(bytes);
    }}
    public string PathHint {get{
        if(!IsLocation)return Path;
        if(Parts.Any(p=>p.Rule.TempTree || p.Rule.TempFiles!=null))return Path+"\n"+Note;
        string action=ManualPath?"手动项，需另行确认风险。":Selectable?"仅清理符合规则的文件。":"保留此项。";
        return Path+"\n占用 "+Display+" · "+action;
    }}
    public Entry MoreFor;
    public int Limit=20;
    public string BranchKey;
    public List<Entry> Children,SummaryParts;
    public bool IsBranch {get{return BranchKey!=null;}}
    public int TreeLevel {get;set;}
    public System.Windows.Thickness Indent {get{return new System.Windows.Thickness(TreeLevel*22,0,0,0);}}
    public bool DetailsOpen {get{return Open && !IsBranch;}}
    public string Name { get; set; }
    public string Path { get; set; }
    public string Type { get; set; }
    public string Note { get; set; }
    public long Size { get; set; }
    public bool Folder { get; set; }
    public bool External { get; set; }
    public bool Installed { get; set; }
    public bool IsProtected { get; set; }
    public string[] CheckPaths;
    public InstallRecord Record { get; set; }
    public string PackageId {get;set;}
    public bool StoreReady {get;set;}
    public bool CanUninstall { get { return !IsReview && Installed && Advice == "按需卸载" && (StoreReady || (Record != null && Record.StartInfo() != null)); } }
    internal int ManualCount;
    public bool CanManual {get{return AuditOnly && !IsProtected && !MapOnly && ManualCount>0;}}
    public bool ManualButton {get{return CanManual && !Selectable;}}
    public bool ShowAdvice { get { return !CanUninstall && !ManualButton; } }
    public bool AuditOnly { get; set; }
    public bool CanShowContents { get {return AuditOnly || IsReview;} }
    public bool IsReview { get; set; }
    public bool CanReview { get { return Installed || IsReview; } }
    public bool MapOnly { get; set; }
    public ImageSource AppIcon { get; set; }
    public Geometry IconGeometry { get; set; }
    public string Tint { get; set; }
    public string Ink { get; set; }
    public Rule Rule { get; set; }

    public List<IndexedFile> Evidence;
    public string SearchTerms;
    public bool Matches(string query){
        string text=Name+" "+LocationsText+" "+Advice+" "+Type+" "+SearchTerms;
        string normalized=null;
        foreach(var token in Regex.Split(query.Trim(),@"\s+")){
            if(text.IndexOf(token,StringComparison.OrdinalIgnoreCase)>=0)continue;
            string key=Regex.Replace(token,@"[^\p{L}\d]","");
            if(key.Length==0)return false;
            if(normalized==null)normalized=Regex.Replace(text,@"[^\p{L}\d]","");
            if(normalized.IndexOf(key,StringComparison.OrdinalIgnoreCase)<0)return false;
        }
        return true;
    }
    public List<Entry> Parts=new List<Entry>();
    public List<Entry> Sources=new List<Entry>();
    public bool Group {get{return Sources.Count>0;}}
    public bool Selectable {get{return CanClean || (Group && Parts.Count>0 && !IsProtected);}}
    public bool? Selection {
        get {if(ManualPath)return ManualMarked;if(!Group)return Chosen; int n=Parts.Count(x=>x.Chosen);return n==0?false:n==Parts.Count?true:(bool?)null;}
        set {if(!value.HasValue)return; if(ManualPath)Sources[0].Chosen=value.Value;else if(Group){foreach(var p in Parts)p.Chosen=value.Value;}else Chosen=value.Value;RefreshSelection();}
    }
    public void RefreshSelection(){Notify("Selection");Notify("Subtitle");if(IsBranch)RefreshBulkSelection();}
    public string Subtitle {
        get {
            if(IsBranch){
                if(Children!=null && Children.Count>0 && Children[0].IsLocation){
                    int selectable=Children.Count(e=>e.PathSelectable);
                    long bytes=Children.Sum(e=>e.CheckedBytes);
                    int n=Children.Count(e=>e.CheckedBytes>0);
                    return (n>0?"已选 "+n+" 项 "+Format(bytes)+"  ·  ":"")+
                        (selectable>0?selectable+" 项可选":"只读")+"  ·  "+Note;
                }
                if(SummaryParts==null || SummaryParts.Count==0)return Note;
                long selectedSize=SummaryParts.Where(e=>e.Chosen).Sum(e=>e.Size);
                return (selectedSize>0?"已选 "+Format(selectedSize)+"  ·  ":"")+"可勾选 "+Format(SummaryParts.Sum(e=>e.Size))+"  ·  "+Note;
            }
            if(!Group)return Evidence!=null ? Evidence.Count+" 个匹配文件 · "+Path : CanManual?ManualCount.ToString("N0")+" 个文件 · "+Path:Path;
            if(Sources.Count==1 && Parts.Count>0)return "可勾选 "+Format(Parts.Sum(x=>x.Size))+" · "+Path;
            if(IsProtected)return "个人或系统数据 · 仅供查看";
            if(Parts.Count==0)return Sources.Count+" 个位置 · "+(CanManual?ManualCount.ToString("N0")+" 个文件可手动选择":"仅供核对");
            long selected=Parts.Where(x=>x.Chosen).Sum(x=>x.Size);
            return Type+" · "+Sources.Count+" 个位置 · 可清理 "+Format(Parts.Sum(x=>x.Size))+(selected>0?" · 已选 "+Format(selected):"");
        }
    }
    public string LocationsText {get{if(IsBranch)return Subtitle;return Group?string.Join("\n",Sources.Select(x=>x.Display+"    "+x.Path)):Path;}}
    public bool CanInspect {get{return CanShowContents || Group;}}
    public bool Chosen {
        get { return chosen; }
        set { if (chosen != value) { chosen = value; Notify("Chosen"); Notify("Selection"); } }
    }

    public bool Open {
        get { return open; }
        set { if (open != value) { open = value; Notify("Open");Notify("DetailsOpen");if(IsBranch){Notify("Advice");RefreshBulkSelection();} } }
    }

    public double Bar {
        get { return bar; }
        set { if (Math.Abs(bar - value) > 0.01) { bar = value; Notify("Bar"); } }
    }

    public string Display { get { if(MoreFor!=null)return "";if(IsBranch && Size<0)return "—";return External ? (Size<0?"未登记":"约 "+Format(Size)) : Size < 0 ? "受保护" : Format(Size); } }
    public bool CanClean { get { return Rule != null && !IsProtected; } }
    public bool HasFolder { get { return Folder && !MapOnly; } }
    public bool CanLocate { get { return !Group && Type != "商店应用" && !string.IsNullOrEmpty(Path); } }
    public bool HasSettings { get { return Installed; } }
    public bool Locked { get { return !IsBranch && !Selectable && !CanManual; } }
    public bool IsFile { get { return !Folder && !CanClean && !Installed && !IsProtected; } }

    public string Advice {
        get {
            if(MoreFor!=null)return "显示更多";
            if(IsBranch)return Open?"收起":"展开";
            if (Group && Selectable)return Parts.All(x=>x.Rule.Auto)?"推荐清理":"可选清理";
            if (AuditOnly) return CanManual?"手动删除":"仅供核对";
            if (IsReview) return "核对残留";
            if (MapOnly) return "系统只读";
            if (IsProtected) return "勿动保护";
            if (CanClean) return Rule.Auto ? "推荐清理" : "可选清理";
            if (Installed) {
                return Type == "程序目录" || (Record != null && Record.NoRemove) || Regex.IsMatch(Name, @"驱动|Driver|Runtime|Redistributable|Framework|SDK|Service|AntiCheat|运行库|运行时|系统组件|安全组件", RegexOptions.IgnoreCase)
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
                case "展开":case "收起":case "推荐清理":case "显示更多": return "#059669";
                case "可选清理": return "#B45309";
                case "按需卸载": return "#047857";
                case "勿动保护": return "#6E6E73";
                case "建议保留": return "#6E6E73";
                default: return "#B45309";
            }
        }
    }

    public string AdviceBg {
        get {
            switch (Advice) {
                case "展开":case "收起":case "推荐清理":case "显示更多": return "#E8F8F0";
                case "可选清理": return "#FFF6E5";
                case "按需卸载": return "#E8F8F0";
                case "勿动保护": return "#F2F2F7";
                case "建议保留": return "#F2F2F7";
                default: return "#FFF6E5";
            }
        }
    }

    public string Caption {
        get {
            if(ManualButton)return "可手动选择 "+ManualCount.ToString("N0")+" 个文件。请先核对内容，删除后可能需要重新下载数据或修复软件。";
            if (Record != null) return Record.Description + "  " + Note;
            if (Group && Parts.Any(x=>x.Rule.TempFiles!=null || x.Rule.TempTree))return Note;
            if (Group && Selectable)return "右侧为总占用。勾选仅处理通过规则核验的 "+Parts.Sum(x=>x.Rule.Files.Count).ToString("N0")+" 个文件，其他内容保留。";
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
        return n.ToString(i == 0 ? "0" : i >= 3 ? "0.00" : i==2 ? "0.##" : "0.#") + " " + new[] { "B", "KB", "MB", "GB", "TB" }[i];
    }
}

public class Candidate {
    public string Path { get; set; }
    public long Bytes { get; set; }
    public long Stamp { get; set; }
    public string Info { get { return Entry.Format(Bytes) + "    " + Path; } }
}

public class Rule {
    public string Owner { get; set; }
    public string Root { get; set; }
    public string Name { get; set; }
    public string Why { get; set; }
    public string Kind { get; set; }
    public string Pattern { get; set; }
    public int Days { get; set; }
    public int Style { get; set; }
    public bool TempTree;
    internal Dictionary<string,IndexedFile> TempFiles;
    internal HashSet<string> DiagnosticPaths;
    public bool Auto { get; set; }
    public List<Candidate> Files = new List<Candidate>();

    public bool Match(string path, long size, long stamp, FileAttributes attr) {
        if(TempFiles!=null){
            IndexedFile file;
            return TempFiles.TryGetValue(path,out file) && file.Size==size &&
                new DateTime(file.Stamp,DateTimeKind.Utc).ToFileTimeUtc()==stamp && Cleaner.TempFile(file,attr);
        }
        if (size <= 0 || stamp <= 0 || stamp > DateTime.UtcNow.AddDays(-Days).ToFileTimeUtc() ||
            (attr & (FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory | FileAttributes.Encrypted)) != 0 ||
            !path.StartsWith(Root + @"\", StringComparison.OrdinalIgnoreCase)) {
            return false;
        }
        string rel = path.Substring(Root.Length + 1);
        if(DiagnosticPaths!=null && (!DiagnosticPaths.Contains(path) || (attr & FileAttributes.Hidden)!=0))return false;
        if(TempTree && (Scanner.IsPrivateTemp(rel) || (attr & FileAttributes.Hidden)!=0))return false;
        return rel.IndexOf(':') < 0 && !rel.Contains(@"..\") && Regex.IsMatch(rel, Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public Entry Row() {
        string note=DiagnosticPaths!=null || TempFiles!=null?Why:(Days==0?"近期":Days+" 天前的") + Kind + "。" + Why;
        return new Entry(Name, Root, Files.Sum(f => f.Bytes), Kind, note, Style, false) {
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
