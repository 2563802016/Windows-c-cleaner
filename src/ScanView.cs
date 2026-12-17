using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace CleanC {
public sealed class InstallRecord {
    internal int Index,Registry;
    internal string Id,KeyPath,Description,FileName,Arguments;
    internal bool NoRemove;
}

public sealed class IndexedFile {
    public readonly string Parent,Name;
    public readonly long Size,Stamp,Created;
    public readonly FileAttributes Flags;
    public readonly bool SystemArea;
    public string DisplayName {get{return Name;}}
    public string DisplaySize {get{return Entry.Format(Size);}}
    public string Full {get{return Parent.TrimEnd('\\')+"\\"+Name;}}
    internal readonly int Id;
    internal readonly byte Level;
    internal volatile bool Removed;
    internal string CacheNote,CacheKind;
    internal bool CacheSelectable,Denied,Busy;
    internal IndexedFile(int id,string dir,string name,long size,long created,long stamp,FileAttributes flags,bool system,byte level){
        Id=id;Parent=dir;Name=name;Size=size;Created=DateTime.FromFileTimeUtc(created).Ticks;
        Stamp=DateTime.FromFileTimeUtc(stamp).Ticks;Flags=flags;SystemArea=system||(flags&FileAttributes.System)!=0;Level=level;
    }
    public Entry Row() {
        if((Flags&FileAttributes.Directory)!=0)
            return new Entry(Name,Full,-1,"文件夹","双击进入目录。搜索合计只统计文件。",5){SearchDirectory=true};
        if((int)Flags<0)return new Entry(Name,Full,-1,"属性未读","只能读取名称，无法确认大小和时间。",9,false){MapOnly=true,NotRead=true};
        string ext=Name.Contains(".")?Name.Substring(Name.LastIndexOf('.')+1):"";
        string detail="修改时间  "+new DateTime(Stamp,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+"    ·    "+Size.ToString("N0")+" 字节。";
        return new Entry(Name,Full,Size,ext.Length>0&&ext.Length<12?ext.ToUpperInvariant():"文件",detail+((Flags&FileAttributes.ReparsePoint)!=0?"链接占位，未跟随目标。":(Flags&FileAttributes.Offline)!=0?"离线占位，未下载。":SystemArea?"系统保护范围，仅供查看。":"仅供定位，请核对文件用途。"),9,false){MapOnly=SystemArea,FileId=Id,Modified=(Stamp-621355968000000000L)/10000000L};
    }
}

public partial class Scanner {
    public readonly List<IndexedFile> Files=new List<IndexedFile>();
    public readonly List<SheetLine> Unread=new List<SheetLine>();
    public readonly List<Entry> Review=new List<Entry>();
    public readonly Dictionary<string,long> SystemDirs=new Dictionary<string,long>(CI);
    internal readonly HashSet<string> Unavailable=new HashSet<string>(CI);
    internal FileIndex Index {get;private set;}
    public static string ParentOf(string p) {
        if(p.Length<=3)return null;
        return p.Substring(0,Math.Max(3,p.LastIndexOf('\\')));
    }
    public IEnumerable<Entry> MapChildren(string dir) {
        foreach(string p in Index.Directories(dir)) {
            long a;
            Dirs.TryGetValue(p,out a);bool normal=!SystemDirs.ContainsKey(p);
            FolderStats info;
            Index.TryStats(p,out info);
            bool missing=Unavailable.Contains(p)&&info.Files==0;
            yield return WithWindowsDetail(new Entry(Path.GetFileName(p),p,missing?-1:a,"文件夹",missing?"当前权限无法列出目录内容。":"双击进入下一级。地图仅供查看。",5){
                MapOnly=!normal,NotRead=missing,DirectoryDetail=info.Detail,
                Modified=info.Modified==0?0:info.Modified/10000000-11644473600L
            });
        }
        foreach(var f in Index.FilesIn(dir))yield return WithWindowsDetail(f.Row());
    }
    internal IEnumerable<IndexedFile> InspectFiles(IEnumerable<string> roots){
        return roots.Where(Dirs.ContainsKey).SelectMany(Index.Below).Where(f=>!f.SystemArea).Distinct();
    }
    public static bool Under(string file,string dir) {
        return !string.IsNullOrEmpty(dir) && (CI.Equals(file,dir)||file.StartsWith(dir.TrimEnd('\\')+@"\",StringComparison.OrdinalIgnoreCase));
    }
    readonly Dictionary<string,string> owners=new Dictionary<string,string>(CI);
    internal string OwnerName(string alias){
        string name;
        return owners.TryGetValue(alias,out name)?name:null;
    }
}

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

    public Dictionary<string, long> Dirs = new Dictionary<string, long>(CI);
    public List<Entry>[] Pages = Enumerable.Range(0, 5).Select(x => new List<Entry>()).ToArray();
    internal readonly Dictionary<string,string> RegisteredIcons = new Dictionary<string,string>(CI);
    public volatile string Current = "";
    public int Count, Skipped, Links;
    static string Guide(string path, bool dir) {
        string p = path.ToLowerInvariant();
        if (p.EndsWith(".vhdx") || p.EndsWith(".vmdk")) return "建议保留。请在虚拟机软件里压缩或迁移虚拟磁盘。";
        if (p.EndsWith(".iso") || p.EndsWith(".msi") || p.EndsWith(".exe")) return "运行程序请保留。安装完成且无需重装后，可以删除安装包。";
        if (p.Contains(@"\downloads")) return "只删除不再需要的下载文件，重要资料请先备份。";
        if (p.Contains(@"\program files") || p.Contains(@"\programdata")) return "建议保留。请通过软件设置清理或卸载。";
        if (Under(path,Local) || Under(path,Roam) || p.Contains(@"\appdata\") || p.Contains(@"\.")) return "建议保留设置、存档和登录信息。只清理已识别的缓存。";
        return dir ? "展开目录检查占用，重要文件建议先备份再迁移。" : "请核对文件用途，确认后可手动移到其他盘。";
    }

    void AddDirectorySummary(int page,string dir,string parent,long total){
        if (page==4) {
            string label = Path.GetFileName(dir);
            var alias = new Dictionary<string, string>(CI) {
                { "Desktop", "桌面" }, { "Downloads", "下载" }, { "Documents", "文档" },
                { "Pictures", "图片" }, { "Videos", "视频" }, { "Music", "音乐" }, { "Saved Games", "游戏存档" }
            };
            Pages[4].Add(new Entry(alias.ContainsKey(label) ? alias[label] : label, dir, total, "用户目录", Guide(dir, true), 5));
        }

        if (page==2) {
            string tag = CI.Equals(parent, bases[4]) ? "商店数据" : (CI.Equals(parent, bases[5]) || CI.Equals(parent, bases[6])) ? "Microsoft" : Path.GetFileName(parent);
            string hint = Guide(dir, true);
            string label = Path.GetFileName(dir);
            if (CI.Equals(label, "Temp")) hint = "先保存工作并退出安装程序，再清理临时文件。请勿删除整个目录。";
            Pages[2].Add(new Entry(label, dir, total, tag, hint, 6));
        }
    }

}
}
