using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows.Media;

namespace CleanC {
// Keep the exact path separate from formatted text, including names with repeated spaces.
public struct SheetLine {
    public readonly string Text, Path;
    public SheetLine(string text, string path = null) { Text = text; Path = path; }
    public static SheetLine File(IndexedFile file, string label = null) {
        string path = file.Full;
        return new SheetLine((label == null ? "" : label + "    ") + file.DisplaySize + "    " + path, path);
    }
}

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
    public string RowType {get{return Compact?Format(MatchedBytes):Type;}}
    public string OwnerLabel;
    public long ManualBytes;
    // Size on a source is matching bytes. Only the files the checkbox
    // actually selects contribute to the cleanup column and branch totals.
    public long SelectableBytes {get{return !PathSelectable?0:ManualPath?ManualBytes:Parts.Sum(p=>p.Size);}}
    public long MatchedBytes;
    public long ListBytes {get{return IsLocation && !CacheMatch?SelectableBytes:Size;}}
    internal bool CacheMatch,TempSource;
    internal void RefreshCacheMatch(){
        Size=Evidence.Sum(f=>f.Size);
        SearchTerms=Type+" "+Note+" "+string.Join(" ",Evidence.Select(f=>f.Name));
    }
    internal string Purpose;
    public string LocationType {get{return CacheMatch?Name:Purpose??Type;}}
    public int SelectableCount {get{return !PathSelectable?0:ManualPath?ManualCount:Parts.Sum(p=>p.Rule.Files.Count);}}
    public bool ManualPath {get{return IsLocation && CanManual && Parts.Count==0;}}
    public bool PathSelectable {get{return Selectable || ManualPath;}}
    public bool ShowBulkSelection {get{return IsBranch && !CacheMatch && Open && Children!=null && Children.Any(x=>x.IsLocation && x.PathSelectable);}}
    public bool HasManual {get{return ShowBulkSelection && Children.Any(x=>x.ManualPath);}}
    public bool HasOptional {get{return ShowBulkSelection && Children.Any(x=>x.HasOptionalParts) && Children.Any(x=>x.ManualPath||x.Parts.Any(p=>p.Rule.Auto));}}
    public bool HasOptionalParts {get{return IsLocation && Selectable && Parts.Any(p=>!p.Rule.Auto);}}
    public bool AllManualMarked {get{return HasManual && Children.All(x=>!x.ManualPath || x.ManualMarked);}}
    public bool AllOptionalMarked {get{return HasOptional && Children.Where(x=>x.HasOptionalParts).All(x=>x.Parts.All(p=>p.Rule.Auto || p.Chosen));}}
    public bool AllMarked {get{return ShowBulkSelection && Children.All(x=>!x.PathSelectable || x.Selection==true);}}
    public string ManualAction {get{return AllManualMarked?"取消待确认":"全选待确认";}}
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
    public bool ManualMarked {get{return ManualPath && Chosen;}}
    public bool HasSelection {get{return ManualMarked||Parts.Any(p=>p.Chosen);}}
    public long CheckedBytes {get{return ManualMarked?ManualBytes:Parts.Where(p=>p.Chosen).Sum(p=>p.Size);}}
    public string PathTitle {get{
        if(!IsLocation || Evidence==null)return Path;
        return Note+"  ·  "+Evidence.Count.ToString("N0")+" 个文件\n"+Path;
    }}
    public string PathAdvice {get{return ManualPath?"待确认":Selectable?Advice:"不可删除";}}
    public string PathSize {get{return CacheMatch?Display:PathSelectable?Format(SelectableBytes):"—";}}
    public string PathHint {get{
        if(!IsLocation)return Path;
        if(CacheMatch)return Name+" · "+Type+" · "+Display+"\n"+PathTitle;
        return Name+" · "+LocationType+"\n"+Path+"\n匹配占用 "+Display+" · 可勾选 "+Format(SelectableBytes)+"\n"+Note;
    }}
    public string NameHint {get{
        if(IsCacheCategory)switch(Name){
            case "网页缓存和缩略图":return "网页图片、脚本和缩略图等。清理推荐项会保留登录状态和原图。";
            case "个人数据":return "包括登录信息、离线内容和存档。删除后会影响对应的账号或个人文件。";
            case "软件和系统缓存":return "包括图形、游戏和软件下载缓存。展开可看每项清理后的影响。";
            case "其他文件":return "包含其余缓存和用途未识别的文件。带锁的文件会保留。";
        }
        if(IsBranch)return Name+"\n"+ActionHint;
        return string.IsNullOrEmpty(Path)?Name:Name+"\n"+Path;
    }}
    public string CacheSelectionHint {get{
        if(!IsCacheCategory)return null;
        int n=Children.Count(e=>e.HasSelection);
        return "本类已选 "+n.ToString("N0")+" 项  ·  "+Format(Children.Sum(e=>e.CheckedBytes));
    }}
    public string SizeHint {get{
        if(IsLocation||IsCacheCategory||MoreFor!=null)return null;
        if(NotRead)return "无法读取这里的文件，大小没有计入统计。";
        if(Size<0)return IsBranch?"展开后查看各项大小。没有可靠数据的项目不计入合计。":
            Installed?"无法核实安装目录大小，软件也没有提供有效的估算值。":"未统计大小。";
        if(Compact)return Name+"  ·  可勾选 "+Display+"\n色条越长，可勾选的文件占用越大。\n本组已选 "+Format(Children.Sum(e=>e.CheckedBytes))+"，只清理勾选的文件。";
        if(EstimatedSize)return "软件登记的估算大小，可能与当前实际占用不同。";
        if(Installed)return "安装目录内的文件大小合计，可能包含共享文件。\n"+Path;
        return Name+"  ·  "+Display+"\n色条越长，占用越大。"+(IsBranch?"展开可查看每项的大小。":"");
    }}
    public string TypeHint {get{
        if(IsCacheCategory)return Type+"，包含可勾选和已锁定的文件。\n一项可以包含多个文件。";
        if(Compact)return "扫描匹配到的文件共占 "+RowType+"。\n本组可勾选 "+Display+"，勾选后才会计入右下角的已选大小。";
        return IsBranch?"本组包含 "+Type+"，点一下查看明细。":RowType;
    }}
    public string ActionHint {get{
        if(IsLocation)return PathHint;
        if(MoreFor!=null)return "继续显示本组的下一批项目。";
        if(IsBranch)return Open?"收起本组，保留已有的勾选。":"展开查看本组内容。";
        if(NotRead)return "没有读取权限，无法查看里面的文件。";
        if(HasSettings)return "未找到可直接启动的卸载程序。打开 Windows 已安装的应用，搜索「"+Name+"」查看卸载选项。";
        if(CanUninstall)return StoreReady?"确认后移除当前用户的商店应用。":ViaSteam?"确认后通过 Steam 卸载此游戏。":"确认后启动原厂卸载程序。\n"+Record.FileName;
        if(IsReview)return "这是残留线索。展开查看原因，软件仍在使用时请保留。";
        if(FileId>=0 && CanClean)return "可手动勾选。确认后会永久删除这个文件。";
        if(Folder && (!IsProtected||WindowsItem))return "单击查看详情，双击进入文件夹。\n"+Path;
        return string.IsNullOrEmpty(Note)?Path:Note;
    }}
    public string CheckHint {get{
        if(!IsLocation)return ActionHint;
        if(!PathSelectable)return "已锁定，只统计占用，清理时会保留。\n"+Note;
        return (ManualPath?"勾选后还需确认文件清单。":PathAdvice+"。")+"这一项包含 "+SelectableCount.ToString("N0")+" 个文件（"+PathSize+"）。\n"+Note;
    }}
    public Entry MoreFor;
    public int Limit=20;
    public string BranchKey;
    public List<Entry> Children,SummaryParts;
    public bool Compact {get;set;}
    public bool IsCacheCategory {get{return CacheMatch && IsBranch;}}
    public string SelectableLabel {get;internal set;}
    public string LockedLabel {get;internal set;}
    public bool ShowSubtitle {get{return !IsCacheCategory && (!Compact||Open);}}
    public System.Windows.TextWrapping NameWrapping {get{return CacheMatch?System.Windows.TextWrapping.Wrap:System.Windows.TextWrapping.NoWrap;}}
    public double RowHeight {get{return IsCacheCategory?68:ShowSubtitle?56:34;}}
    public double IconSize {get{return Compact?22:28;}}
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
    public bool EstimatedSize { get; set; }
    public bool Installed { get; set; }
    public bool IsProtected { get; set; }
    public string[] CheckPaths;
    public InstallRecord Record { get; set; }
    public string PackageId {get;set;}
    public bool StoreReady {get;set;}
    bool CanManage { get { return Installed && !IsReview && !IsProtected && !MapOnly && !NotRead && Type!="程序目录" && Record!=null && !Record.NoRemove; } }
    public bool CanUninstall { get { return CanManage && (StoreReady || !string.IsNullOrEmpty(Record.FileName)); } }
    public bool HasSettings { get { return CanManage && !CanUninstall; } }
    public bool ViaSteam { get { return CanUninstall && Record.Arguments!=null && Record.Arguments.StartsWith("steam://uninstall/",StringComparison.Ordinal); } }
    internal int ManualCount {get;set;}
    public bool CanManual {get{return AuditOnly && !IsProtected && !MapOnly && ManualCount>0;}}
    public bool ManualButton {get{return CanManual && !Selectable;}}
    public bool ShowAdvice { get { return !CanManage && !ManualButton; } }
    public bool AuditOnly { get; set; }
    public bool CanShowContents { get {return AuditOnly || IsReview;} }
    public bool IsReview { get; set; }
    public bool CanReview { get { return Installed || IsReview; } }
    public bool MapOnly { get; set; }
    ImageSource appIcon;
    public ImageSource AppIcon {
        get{return appIcon;}
        set{if(appIcon!=value){appIcon=value;Notify("AppIcon");}}
    }
    public Geometry IconGeometry { get; set; }
    public string Tint { get; set; }
    public string Ink { get; set; }
    public Rule Rule { get; set; }

    public List<IndexedFile> Evidence;
    public string SearchTerms;
    internal string Keywords;
    internal bool SearchDirectory,NotRead;
    internal string DirectoryDetail,WindowsGroup;
    public bool WindowsItem {get{return WindowsGroup!=null;}}
    internal int FileId=-1;
    internal long Modified;
    public bool Matches(string query){
        return string.IsNullOrWhiteSpace(query)||Native.Filter(query,new List<Entry>{this},null).Length!=0;
    }
    public List<Entry> Parts=new List<Entry>();
    public List<Entry> Sources=new List<Entry>();
    public bool Group {get{return Sources.Count>0;}}
    public bool Selectable {get{return CanClean || (Group && Parts.Count>0 && !IsProtected);}}
    public bool? Selection {
        get {if(ManualPath)return ManualMarked;if(!Group)return Chosen; int n=Parts.Count(x=>x.Chosen);return n==0?false:n==Parts.Count?true:(bool?)null;}
        set {if(!value.HasValue||IsProtected)return; if(ManualPath)Chosen=value.Value;else if(Group){foreach(var p in Parts)p.Chosen=value.Value;}else Chosen=value.Value;RefreshSelection();}
    }
    public void RefreshSelection(){
        Notify("Selection");Notify("Subtitle");
        if(IsCacheCategory)Notify("CacheSelectionHint");
        if(Compact)Notify("SizeHint");
        if(IsBranch)RefreshBulkSelection();
    }
    public string Subtitle {
        get {
            if(IsBranch){
                if(CacheMatch)return Note;
                if(Children!=null && Children.Count>0 && Children[0].IsLocation){
                    int selectable=Children.Count(e=>e.PathSelectable);
                    long bytes=Children.Sum(e=>e.CheckedBytes);
                    int n=Children.Count(e=>e.HasSelection);
                    return (n>0?"已选 "+n+" 项 "+Format(bytes)+"  ·  ":"")+
                        (selectable>0?selectable+" 项可选":"只读")+
                        (MatchedBytes>0 && MatchedBytes!=Size?"  ·  匹配占用 "+Format(MatchedBytes):"")+"  ·  "+Note;
                }
                if(SummaryParts==null || SummaryParts.Count==0)return Note;
                long selectedSize=SummaryParts.Where(e=>e.Chosen).Sum(e=>e.Size);
                return (selectedSize>0?"已选 "+Format(selectedSize)+"  ·  ":"")+"可勾选 "+Format(SummaryParts.Sum(e=>e.Size))+"  ·  "+Note;
            }
            if(NotRead)return "未能读取  ·  "+Path;
            if(DirectoryDetail!=null)return DirectoryDetail+"  ·  "+Path;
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
        set { if (open != value) { open = value; Notify("Open");Notify("DetailsOpen");Notify("RowHeight");Notify("ShowSubtitle");Notify("ActionHint");Notify("NameHint");if(IsBranch){Notify("Advice");RefreshBulkSelection();} } }
    }

    public double Bar {
        get { return bar; }
        set { if (Math.Abs(bar - value) > 0.01) { bar = value; Notify("Bar"); } }
    }

    public string Display { get { if(NotRead)return "未读";if(MoreFor!=null)return "";if(SearchDirectory||(IsBranch && Size<0))return "—";if(Size<0)return Installed?"无法统计":"受保护";return EstimatedSize?"约 "+Format(Size):Format(Size); } }
    public bool CanClean { get { return Rule != null && !IsProtected; } }
    public bool HasFolder { get { return Folder && !NotRead; } }
    internal List<Entry> FolderChoices { get { return Compact && IsBranch ? Children : Group && !IsLocation ? Sources : null; } }
    public bool CanLocate { get { return FolderChoices != null ? FolderChoices.Any(x=>x.CanLocate) : Type!="商店应用" && IsLocalPath(Path); } }
    internal static bool IsLocalPath(string path) {
        return path!=null && path.Length>=3 && char.IsLetter(path[0]) && path[1]==':' && path[2]=='\\';
    }
    public bool Locked { get { return !IsBranch&&!Selectable&&!CanManual; } }
    public bool IsFile { get { return FileId>=0||(!Folder && !CanClean && !Installed && !IsProtected); } }

    public string Advice {
        get {
            if(NotRead)return "权限受限";
            if(WindowsItem)return "系统管理";
            if(SearchDirectory)return "双击进入";
            if(FileId>=0)return CanClean?"手动选择":MapOnly?"受保护":"只读";
            if(MoreFor!=null)return "显示更多";
            if(IsBranch)return Open?"收起":"展开";
            if (Group && Selectable)return Parts.All(x=>x.Rule.Auto)?"推荐清理":"可选清理";
            if (AuditOnly) return CanManual?"手动删除":"仅供核对";
            if (IsReview) return "核对残留";
            if (MapOnly) return "系统只读";
            if (IsProtected) return "禁止清理";
            if (CanClean) return Rule.Auto ? "推荐清理" : "可选清理";
            if (Installed) return CanUninstall?"卸载":HasSettings?"系统设置":"建议保留";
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
                case "禁止清理": return "#6E6E73";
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
                case "禁止清理": return "#F2F2F7";
                case "建议保留": return "#F2F2F7";
                default: return "#FFF6E5";
            }
        }
    }

    public string Caption {
        get {
            if(ManualButton)return "可手动选择 "+ManualCount.ToString("N0")+" 个文件。确认后会永久删除所选文件。";
            if (Record != null) return Record.Description + "  " + (HasSettings?ActionHint:ViaSteam?"此游戏由 Steam 管理。":Note);
            if (Group && Parts.Any(x=>x.Rule.TempTree))return Note;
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
    internal IndexedFile Source {get;set;}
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
    public int Days { get; set; }
    public int Style { get; set; }
    public bool TempTree;
    internal bool Individual;
    public bool Auto { get; set; }
    public List<Candidate> Files = new List<Candidate>();

    public Entry Row() {
        string note=Why;
        return new Entry(Name, Root, Files.Sum(f => f.Bytes), Kind, note, Style, false) {
            Rule = this,
            Chosen = Auto
        };
    }
}

public class CleanResult {
    public int DeletedCount { get; set; }
    public int FailedCount { get; set; }
    public long DeletedBytes { get; set; }
    public long FreeBefore { get; set; }
    public long FreeAfter { get; set; }
    public long NetChange { get { return FreeAfter - FreeBefore; } }
}
}
