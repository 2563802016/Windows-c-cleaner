using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace CleanC {
public partial class Scanner {
    // These are disjoint directory scopes. No Rule, manual association or uninstall
    // registration is ever attached to a Windows inventory row.
    public readonly List<Entry> WindowsAreas=new List<Entry>();
    readonly Dictionary<string,Entry> windowsByPath=new Dictionary<string,Entry>(CI);
    Entry WithWindowsDetail(Entry row){
        Entry area;
        if(!windowsByPath.TryGetValue(row.Path,out area))return row;
        row.WindowsGroup=area.WindowsGroup;
        row.SearchTerms=area.SearchTerms;
        row.DirectoryDetail=area.Name+" · "+(row.DirectoryDetail??area.Type);
        row.Note=area.Note;
        return row;
    }
    readonly List<Tuple<string,string,bool>> edgeVersions=new List<Tuple<string,string,bool>>();
    void Area(string group,string title,string path,string note,string aliases=""){
        FolderStats stats;
        bool found=Index.TryStats(path,out stats);
        bool unread=Unavailable.Contains(path);
        if(!found&&!unread){
            string parent=ParentOf(path);
            while(parent!=null&&!Unavailable.Contains(parent))parent=ParentOf(parent);
            if(parent==null)return;
            unread=true;
            note="上级目录未读，无法确认此位置是否存在。"+note;
        }
        bool blocked=unread&&stats.Files==0;
        var row=new Entry(title,path,blocked?-1:stats.Bytes,blocked?"未读":stats.Files.ToString("N0")+" 个文件",
            note+"  仅统计可读取的文件，大小不代表可释放空间。",5,!blocked){
            WindowsGroup=group,SearchTerms="Windows 系统 "+group+" "+title+" "+aliases,IsProtected=true,NotRead=blocked,
            DirectoryDetail=stats.Detail,Modified=stats.Modified==0?0:stats.Modified/10000000-11644473600L
        };
        WindowsAreas.Add(row);
    }
    // Index cache directories independently from per-file cleanup permission.
    // Use the physical application folder as an alias even when registry names differ.
    readonly List<Entry> cacheAreas=new List<Entry>();
    void BuildCacheAreas(){
        var sources=CacheAudit.Where(x=>x.Type=="应用缓存").ToLookup(x=>x.Path,CI);
        foreach(var pair in Dirs){
            string path=pair.Key;
            if(pair.Value<=0 || windowsByPath.ContainsKey(path))continue;
            bool named=path.EndsWith(@"\cache",StringComparison.OrdinalIgnoreCase)
                ||path.EndsWith(@"\caches",StringComparison.OrdinalIgnoreCase)
                ||path.EndsWith(@"\.cache",StringComparison.OrdinalIgnoreCase);
            if(!named&&!sources.Contains(path))continue;
            var rows=sources[path];
            if(!named&&rows.All(x=>x.Parts.Count!=0))continue;
            FolderStats info;
            if(!Index.TryStats(path,out info))continue;
            string parent=Path.GetFileName(ParentOf(path));
            string owner=rows.Select(x=>x.Name).FirstOrDefault()??parent;
            string name=named&&Under(path,Shared)?parent:owner;
            bool denied=rows.Any(x=>x.Evidence.Any(f=>f.Denied));
            var area=new Entry(name+" 缓存",path,pair.Value,info.Files.ToString("N0")+" 个文件",
                denied?"当前进程没有删除权限。可用管理员权限重新扫描，逐文件复核后再选择。":
                "包含子目录的完整占用。下方清理列表只统计通过核验的文件。",5){
                IsProtected=true,AccessDenied=denied,WindowsGroup="应用缓存",
                SearchTerms=owner+" "+parent+" cache 缓存 "+Path.GetFileName(path),DirectoryDetail=info.Detail
            };
            cacheAreas.Add(area);
        }
        cacheAreas.Sort((a,b)=>b.Size.CompareTo(a.Size));
    }
    internal List<Entry> ManagedMatches(string q){
        var rows=WindowsAreas.Where(x=>x.Folder&&x.Size>0&&!x.NotRead).ToList();
        if(q.Length==0)return rows.Where(x=>x.Name.Contains("旧版本")||x.Name.Contains("Windows Update")
            ||x.Name=="Windows 更新下载"||x.Name.Contains("安装包缓存")||x.Name=="Windows Installer 缓存"
            ||x.Name=="系统临时目录").Concat(cacheAreas.Where(x=>x.AccessDenied)).ToList();
        string path=q.Trim('"').Replace('/','\\').TrimEnd('\\');
        if(path.Length>=2&&path[1]==':'){
            var hits=rows.Where(x=>Under(x.Path,path)||Under(path,x.Path)).ToList();
            return hits.Count>0?hits:cacheAreas.Where(x=>Under(x.Path,path)||Under(path,x.Path)).ToList();
        }
        string key=q.Replace(" ","");
        return rows.Concat(cacheAreas).Where(x=>x.Name.Replace(" ","").IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0
            ||x.Path.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0
            ||x.SearchTerms.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0).ToList();
    }
    void BuildWindowsAreas(){
        string win=Known(Environment.SpecialFolder.Windows);
        const string update="Windows 更新与交付优化",install="安装与系统组件",security="Windows Defender",
            diag="日志与错误报告",storage="搜索与临时存储",drivers="设备驱动";
        foreach(var v in edgeVersions.OrderByDescending(x=>x.Item3)){
            string product=v.Item2;
            Area("Edge 版本",product+(v.Item3?" 旧版本 ":" 较新版本 ")+Path.GetFileName(v.Item1),v.Item1,
                "按同一产品的版本号比较。文件可能被多个组件通过硬链接共用，不能按目录大小累计释放空间。",
                product+" "+(v.Item3?"Edge旧版 旧版本更新 旧版 残留":""));
        }
        Area(update,"Windows 更新下载",win+@"\SoftwareDistribution\Download","更新安装所需的下载文件。请在系统存储中核对可清理空间。","Win更新包 Windows更新包 Windows更新下载 Windows Update 安装包");
        Area(update,"Windows Update 安装记录",win+@"\SoftwareDistribution\DataStore","Windows Update 的本地状态和更新历史。","Win更新包 Windows更新包 Windows更新记录");
        Area(update,"Windows Update 程序包签名",win+@"\System32\catroot2","系统维护的签名目录和数据库。","Win更新包 Windows更新包 Windows更新签名");
        Area(update,"Windows Update 日志",win+@"\Logs\WindowsUpdate","更新诊断跟踪。");
        Area(update,"交付优化缓存",win+@"\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization","更新和商店下载的交付数据。");
        Area(update,"交付优化下载",win+@"\SoftwareDistribution\DeliveryOptimization","部分系统版本的交付优化目录。");
        Area(install,"Windows Installer 缓存",win+@"\Installer","用于安装、修复和卸载。不能从文件名判断冗余。","安装包 Setup 安装程序");
        Area(install,"WindowsApps 商店应用",Known(Environment.SpecialFolder.ProgramFiles)+@"\WindowsApps","包含在用应用与框架。通过系统设置卸载应用。");
        Area(install,"WinSxS 组件存储",win+@"\WinSxS","组件和硬链接可能共享磁盘空间。");
        Area(install,"系统应用",win+@"\SystemApps","内置应用及系统界面组件。");
        Area(install,"旧版 Windows",Root+"Windows.old","恢复和回退所需的旧系统文件。");
        Area(install,"安装包缓存 · Package Cache",Shared+@"\Package Cache","程序修复和卸载可能依赖这些文件。","Setup 安装程序 安装包");
        Area(drivers,"驱动程序包仓库",win+@"\System32\DriverStore\FileRepository","包含当前和备用驱动，不推断哪些驱动已过期。");
        Area(drivers,"驱动安装信息与日志",win+@"\INF","包含驱动描述和安装记录。");
        string defender=Shared+@"\Microsoft\Windows Defender\";
        Area(security,"安全情报与更新备份",defender+"Definition Updates","包含现用安全情报及更新数据。");
        Area(security,"支持与诊断记录",defender+"Support","Defender 运行和诊断记录。");
        Area(security,"保护历史",defender+@"Scans\History","检测与处理记录。");
        Area(security,"隔离区",defender+"Quarantine","由 Windows 安全中心管理。");
        Area(security,"防护平台",defender+"Platform","防护引擎和平台文件。");
        Area(diag,"Windows 事件日志",win+@"\System32\winevt\Logs","应用、安全及系统事件记录。");
        Area(diag,"组件维护日志",win+@"\Logs\CBS","系统修复和组件维护记录。");
        Area(diag,"映像维护日志",win+@"\Logs\DISM","部署与维护工具运行记录。");
        Area(diag,"系统错误报告",Shared+@"\Microsoft\Windows\WER","Windows 错误报告队列与存档。");
        Area(diag,"用户错误报告",Local+@"\Microsoft\Windows\WER","当前用户的错误报告。");
        Area(diag,"蓝屏转储",win+@"\Minidump","用于排查系统故障。");
        Area(diag,"内核实时报告",win+@"\LiveKernelReports","设备和内核故障转储。");
        Area(diag,"应用崩溃转储",Local+@"\CrashDumps","当前用户的程序故障转储。");
        Area(storage,"DirectX 着色器缓存",Local+@"\D3DSCache","可在垃圾清理的 Windows 组中选择通过检查的着色器缓存。");
        Area(storage,"Windows 搜索索引",Shared+@"\Microsoft\Search\Data","本地搜索的内容索引、属性和数据库。");
        Area(storage,"系统临时目录",win+@"\Temp","系统服务和安装程序的临时工作区。");
        Area(storage,"预读取记录",win+@"\Prefetch","系统管理的程序启动记录。");
        Area(storage,"资源管理器缓存",Local+@"\Microsoft\Windows\Explorer","图标和缩略图缓存。");
        Area(storage,"回收站",Root+"$Recycle.Bin","可能含需要恢复的个人文件。");
        foreach(var f in Index.FilesIn(Root)){
            string label;
            switch(f.Name.ToLowerInvariant()){
                case "pagefile.sys":label="虚拟内存分页文件";break;
                case "hiberfil.sys":label="休眠与快速启动";break;
                case "swapfile.sys":label="应用交换文件";break;
                default:continue;
            }
            WindowsAreas.Add(new Entry(label,f.Full,f.Size,"系统文件","由 Windows 管理，不能直接删除。",9,false){
                WindowsGroup=storage,IsProtected=true,SearchTerms="Windows 系统 "+storage
            });
        }
        foreach(var area in WindowsAreas)windowsByPath[area.Path]=area;
    }
}
}
