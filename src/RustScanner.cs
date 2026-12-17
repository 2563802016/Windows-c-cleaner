using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace CleanC {
public partial class Scanner : IDisposable {
    public void Dispose(){
        if(Index!=null && Index.Handle!=Snapshot)Index.Handle.Dispose();
        if(Snapshot!=null)Snapshot.Dispose();
    }
    internal Snapshot Snapshot;
    public readonly List<Entry> Groups=new List<Entry>(),Obstacles=new List<Entry>();
    internal readonly Dictionary<string,string> PreviousFailures=new Dictionary<string,string>(CI);
    internal long EngineMilliseconds;
    public string ScanMethod;
    static string ReadText(BinaryReader reader){
        int count=reader.ReadInt32();
        return Encoding.UTF8.GetString(reader.ReadBytes(count));
    }
    void Issue(string path,long size,string reason){
        Obstacles.Add(new Entry(reason+" · "+Path.GetFileName(path),path,size,"跳过",reason+"。保留原文件，可关闭相关程序后重新扫描。",8,false){IsProtected=true});
    }
    readonly List<Entry> applications=new List<Entry>(),sources=new List<Entry>();
    public readonly List<Entry> CacheAudit=new List<Entry>();
    public readonly List<Entry> CacheAnalysis=new List<Entry>();

    // Read every analysis match. IndexLocations later links the exact selectable files.
    void ReadCacheAnalysis(BinaryReader reader,string[] paths){
        string path=paths[reader.ReadInt32()],owner=ReadText(reader),category=ReadText(reader),reason=ReadText(reader);
        int n=reader.ReadInt32();
        if(n==0)return;
        var files=new List<IndexedFile>(n);
        for(int i=0;i<n;i++)files.Add(Files[reader.ReadInt32()]);
        if(path.EndsWith(@"\Microsoft\Windows\DeliveryOptimization\Cache",StringComparison.OrdinalIgnoreCase)){
            owner="交付优化";
            category="Windows 下载缓存";
            reason="Windows 更新和应用下载的缓存，由系统管理。";
        }
        foreach(var file in files){
            file.CacheKind=category;
            file.CacheNote=reason;
        }
        // A report match never grants permission. Only files with no cleanup rule stay locked.
        files.RemoveAll(f=>f.Level>0&&!f.SystemArea);
        if(files.Count==0)return;
        if(reason.StartsWith("可以清理。",StringComparison.Ordinal)){
            reason=category+"。此处受保护，CleanC 无法删除。";
            foreach(var file in files)file.CacheNote=reason;
        }
        var row=new Entry(owner,path,0,category,reason,8,false){
            IsLocation=true,IsProtected=true,CacheMatch=true,OwnerLabel=owner,Evidence=files
        };
        row.RefreshCacheMatch();
        CacheAnalysis.Add(row);
    }
    void ReadApp(BinaryReader reader){
        string name=ReadText(reader),path=ReadText(reader),type=ReadText(reader),icon=ReadText(reader);
        long size=reader.ReadInt64();
        var record=new InstallRecord{Index=applications.Count,Id=ReadText(reader),Registry=reader.ReadInt32(),
            KeyPath=ReadText(reader),Description=ReadText(reader),FileName=ReadText(reader),Arguments=ReadText(reader),NoRemove=reader.ReadInt32()!=0};
        bool storeReady=reader.ReadInt32()!=0;
        int flags=reader.ReadInt32();
        bool review=(flags&1)!=0;
        bool store=type=="商店应用",external=!path.StartsWith(Root,StringComparison.OrdinalIgnoreCase);
        var app=new Entry(name,path,review||size==0?-1:size,review?"登记待核对":external?path.Substring(0,2)+" 软件":type,
            review?"未读到安装路径。请保留卸载登记。登记位置 "+record.KeyPath:
            store?"当前用户的商店应用。":"请通过卸载程序移除软件，保留共享文件。",review?8:4,!review&&!external&&!store){
            Installed=!review,PackageId=store?record.Id:null,EstimatedSize=(flags&2)!=0,Record=record,StoreReady=storeReady,IsReview=review};
        if(icon.Length>0)RegisteredIcons[name]=icon;
        applications.Add(app);
        (review?Review:Pages[1]).Add(app);
    }
    internal static bool? Present(Entry app){
        var r=app.Record;
        var request=r.Id+"\0"+app.Name;
        int result=Native.Present(r.Registry,request,(UIntPtr)request.Length);
        return result<0?(bool?)null:result==1;
    }
    static Native.Emit Receive(Action<BinaryReader> consume){
        return (ptr,size)=>{
            try{
                var buffer=new byte[size];Marshal.Copy(ptr,buffer,0,size);
                using(var r=new BinaryReader(new MemoryStream(buffer,false)))consume(r);
                return 1;
            }catch{return 0;}
        };
    }
    internal int Uninstall(Entry app){
        int code=-1;
        string error=null;
        if(!app.CanUninstall || applications[app.Record.Index]!=app ||
            Native.Uninstall(Snapshot,app.Record.Index,Receive(r=>{code=r.ReadInt32();error=ReadText(r);}))==0)
            throw new InvalidOperationException("应用登记已变化，请重新扫描。");
        if(!string.IsNullOrEmpty(error))throw new InvalidOperationException(error);
        return code;
    }
    internal sealed class Relation {
        internal readonly List<string> Paths=new List<string>(),Hints=new List<string>();
        internal readonly List<Entry> Caches=new List<Entry>();
    }
    internal Relation Related(Entry app){
        var result=new Relation();
        string fields=string.Join("\0",new[]{app.Name,app.Path,app.IsReview||app.AuditOnly?"review":app.Type}.Concat(app.CheckPaths??new string[0]));
        if(Native.Related(Snapshot,fields,(UIntPtr)fields.Length,Receive(r=>{
            while(r.BaseStream.Position<r.BaseStream.Length){
                switch(r.ReadInt32()){
                    case 1:result.Paths.Add(ReadText(r));break;
                    case 2:result.Caches.Add(sources[r.ReadInt32()]);break;
                    case 3:result.Hints.Add(ReadText(r));break;
                    default:throw new InvalidDataException();
                }
            }
        }))==0)throw new InvalidDataException("无法读取软件关联信息");
        result.Caches.RemoveAll(e=>e.Evidence.Count==0);
        return result;
    }
    public string[] ProductRoots(Entry app){return Related(app).Paths.ToArray();}
    public List<Entry> ProductCaches(Entry app){return Related(app).Caches.OrderByDescending(e=>e.Size).ToList();}
    public List<Entry> CleanupFor(IEnumerable<Entry> matches){
        return matches.SelectMany(e=>e.Parts).Where(e=>e.CanClean).Distinct().ToList();
    }
    public IEnumerable<Entry> ReviewFor(Entry app){
        foreach(var path in Related(app).Paths){
            long size;
            if(Dirs.TryGetValue(path,out size))
                yield return new Entry(Path.GetFileName(path),path,size,"关联目录","与 "+app.Name+" 的安装路径或数据目录匹配。请保留配置、存档和共享文件。",5){IsReview=true};
        }
    }
    void ReadGroup(BinaryReader reader,string[] paths){
        string path=paths[reader.ReadInt32()],owner=ReadText(reader),kind=ReadText(reader),aliases=ReadText(reader);
        bool locked=reader.ReadInt32()!=0,temp=reader.ReadInt32()!=0;
        int n=reader.ReadInt32();
        var files=new List<IndexedFile>(n);
        for(int i=0;i<n;i++)files.Add(Files[reader.ReadInt32()]);
        string note=locked?"受保护，不能清理。":CleanupNote(kind,temp);
        var row=new Entry(owner,path,files.Sum(f=>f.Size),kind,note,locked?8:6){
            OwnerLabel=owner,AuditOnly=!locked,IsProtected=locked,Evidence=files,TempSource=temp};
        string keyword=kind=="诊断日志"?"日志":kind=="应用缓存"?"缓存":kind;
        row.SearchTerms=row.Keywords=owner+keyword+" "+aliases+" "+(owner=="微信"?"WeChat Weixin xwechat WeChat"+keyword+" Weixin"+keyword:"");
        if(kind=="诊断日志"||n<128)row.SearchTerms+=" "+string.Join(" ",files.Select(f=>f.Name));
        CacheAudit.Add(row);sources.Add(row);
    }
    // Wait for both the permission list and the analysis labels. Never select files
    // from another purpose or permission level merely because the path matches.
    void BuildParts(Entry row){
        var eligible=row.Evidence.Where(f=>f.Level>=2&&!f.SystemArea);
        foreach(var batch in eligible.GroupBy(f=>new {f.Level,f.CacheKind,f.CacheNote})){
            bool auto=batch.Key.Level==3;
            var note=batch.Key.CacheNote??row.Note;
            var r=new Rule{Owner=row.Name,Name=row.Name+" · "+(batch.Key.CacheKind??row.Type),Root=row.Path,Kind=row.Type,
                Why=note,Auto=auto,Style=1,Days=auto?7:0,TempTree=row.TempSource};
            foreach(var file in batch){
                file.CacheSelectable=row.Type.EndsWith("缓存",StringComparison.Ordinal);
                r.Files.Add(new Candidate{Source=file,Path=file.Full,Bytes=file.Size,Stamp=file.Stamp-DateTime.FromFileTimeUtc(0).Ticks});
            }
            var part=r.Row();row.Parts.Add(part);Pages[0].Add(part);
        }
    }

    void LoadSnapshot(CancellationToken token){
        string[] paths=null,names=null;
        FolderStats[] totals=null;
        var missed=new HashSet<string>(CI);
        int nextDir=0,expected=0;
        Exception failure=null;
        Native.Emit receive=(ptr,length)=>{
            try{
                token.ThrowIfCancellationRequested();
                byte[] buffer=new byte[length];Marshal.Copy(ptr,buffer,0,length);
                using(var r=new BinaryReader(new MemoryStream(buffer,false))){
                    while(r.BaseStream.Position<length){
                        int tag=r.ReadInt32();
                        switch(tag){
                            case 1:
                                paths=new string[r.ReadInt32()];totals=new FolderStats[paths.Length];expected=r.ReadInt32();names=new string[expected];
                                Files.Capacity=expected;
                                break;
                            case 2:{
                                string path=ReadText(r);long total=r.ReadInt64();
                                paths[nextDir]=path;bool hidden=r.ReadInt32()!=0;
                                int parent=r.ReadInt32();
                                totals[nextDir]=new FolderStats{Files=r.ReadInt32(),Directories=r.ReadInt32(),Bytes=total,Modified=r.ReadInt64()};
                                int page=r.ReadInt32();
                                Dirs[path]=total;
                                if(hidden)SystemDirs[path]=total;
                                if(page!=0)AddDirectorySummary(page,path,paths[parent],total);
                                nextDir++;break;
                            }
                            case 3:{
                                int dir=r.ReadInt32(),key=r.ReadInt32();
                                if(names[key]==null)names[key]=ReadText(r);
                                long bytes=r.ReadInt64(),created=r.ReadInt64(),stamp=r.ReadInt64();
                                var flags=(FileAttributes)r.ReadInt32();
                                byte level=(byte)r.ReadInt32();
                                bool locked=r.ReadInt32()!=0;
                                var file=new IndexedFile(Files.Count,paths[dir],names[key],bytes,created,stamp,flags,locked,level);
                                bool large=r.ReadInt32()!=0;
                                Files.Add(file);
                                if(large){
                                    var entry=file.Row();entry.Note=Guide(entry.Path,false);Pages[3].Add(entry);
                                }
                                string reason;
                                if(PreviousFailures.Count!=0&&PreviousFailures.TryGetValue(file.Full,out reason))Issue(file.Full,file.Size,"上次未删除 · "+reason);
                                break;
                            }
                            case 4:{
                                string path=ReadText(r),reason=ReadText(r);
                                missed.Add(path);
                                Unread.Add(new SheetLine(path+"    "+reason,path));
                                if(reason=="链接或离线文件")Links++;else{Skipped++;Issue(path,-1,reason);}
                                break;
                            }
                            case 5:ReadGroup(r,paths);break;
                            case 6:ReadApp(r);break;
                            case 7:EngineMilliseconds=r.ReadInt64();ScanMethod=ReadText(r);break;
                            case 8:owners[ReadText(r)]=ReadText(r);break;
                            case 9:{
                                string path=paths[r.ReadInt32()];
                                Review.Add(new Entry(Path.GetFileName(path),path,Dirs[path],"待核对数据","建议保留。未找到同名安装记录，无法确认软件已卸载。",6){IsReview=true});
                                break;
                            }
                            case 13:Files[r.ReadInt32()].Busy=true;break;
                            case 14:ReadCacheAnalysis(r,paths);break;
                            case 12:Files[r.ReadInt32()].Denied=true;break;
                            case 11:{
                                string path=paths[r.ReadInt32()],product=ReadText(r);
                                edgeVersions.Add(Tuple.Create(path,product,r.ReadInt32()!=0));
                                break;
                            }
                            case 10:{
                                string path=ReadText(r),name=ReadText(r),kind=ReadText(r),note=ReadText(r);
                                long size;if(!Dirs.TryGetValue(path,out size))size=-1;
                                Pages[0].Add(new Entry(name,path,size,kind,note,8,size>=0){IsProtected=true});
                                break;
                            }
                            default:throw new InvalidDataException("未知索引记录");
                        }
                    }
                }
                return 1;
            }catch(Exception ex){failure=ex;return 0;}
        };
        var snapshot=new Snapshot(Native.Scan(
            n=>{Count=n;return token.IsCancellationRequested?0:1;},receive));
        if(token.IsCancellationRequested || failure!=null){
            snapshot.Dispose();
            token.ThrowIfCancellationRequested();
            throw failure;
        }
        if(snapshot.IsInvalid||paths==null||paths.Length!=nextDir||Files.Count!=expected)
            throw new InvalidDataException("Rust 引擎未返回完整索引");
        Snapshot=snapshot;
        Count=Files.Count;
        Index=new FileIndex(snapshot,paths,Files){Totals=totals};
        Unavailable.UnionWith(missed);
        BuildWindowsAreas();
    }
    // A previous WebView runtime can remain live after an update. Recheck
    // immediately before a batch and skip the entire affected version.
    internal HashSet<string> ActiveVersions(IEnumerable<IndexedFile> selection){
        var roots=edgeVersions.Where(v=>v.Item3).Select(v=>v.Item1).ToList();
        var blocked=new HashSet<string>(CI);
        if(roots.Count==0||!selection.Any(f=>roots.Any(r=>Under(f.Parent,r))))return blocked;
        foreach(string name in new[]{"msedge","msedgewebview2"}){
            foreach(var proc in Process.GetProcessesByName(name)){
                using(proc){
                    try{
                        foreach(ProcessModule module in proc.Modules){
                            if(!CI.Equals(module.ModuleName,"msedge.dll")&&!CI.Equals(module.ModuleName,name+".exe"))continue;
                            string dir=Path.GetDirectoryName(module.FileName);
                            foreach(var root in roots){
                                if(Under(dir,root)||(root.IndexOf(@"\EdgeCore\",StringComparison.OrdinalIgnoreCase)>=0&&CI.Equals(Path.GetFileName(dir),Path.GetFileName(root))))blocked.Add(root);
                            }
                        }
                    }catch(InvalidOperationException){/* Process has exited. */}
                    catch(System.ComponentModel.Win32Exception){blocked.UnionWith(roots);}
                }
            }
        }
        return blocked;
    }
    public void Scan(CancellationToken token){
        Current="正在只读分析 C 盘空间";
        LoadSnapshot(token);
        Review.Sort((a,b)=>b.Size.CompareTo(a.Size));
        foreach(var source in CacheAudit.Where(e=>!e.IsProtected))BuildParts(source);
        foreach(var batch in CacheAudit.GroupBy(x=>x.Name+"|"+x.Type+"|"+x.IsProtected,CI)){
            var dirs=batch.OrderByDescending(x=>x.Size).ToList();
            var main=dirs[0];
            Groups.Add(new Entry(main.Name,main.Path,dirs.Sum(d=>d.Size),main.Type,main.Note,main.IsProtected?8:6,false){
                IsProtected=main.IsProtected,AuditOnly=!main.IsProtected,Parts=dirs.SelectMany(d=>d.Parts).ToList(),Sources=dirs});
        }
        Groups.AddRange(Pages[0].Where(e=>e.IsProtected));
        IndexLocations();
        foreach(var page in Pages)page.Sort((a,b)=>a.IsProtected!=b.IsProtected?(a.IsProtected?1:-1):b.Size.CompareTo(a.Size));
        CacheAudit.Sort((a,b)=>b.Size.CompareTo(a.Size));
    }
    public List<Entry> Browse(string dir){
        return MapChildren(dir).OrderByDescending(e=>e.Size).ToList();
    }
}

public static partial class Cleaner {
    static void WriteReport(string path,bool log,IEnumerable<string> records){
        using(var rows=records.GetEnumerator()){
            Exception failure=null;
            char[] batch=null;
            int error=Native.Report(path,(UIntPtr)path.Length,log?1:0,(ptr,capacity)=>{
                try{
                    if(batch==null){
                        var fields=new StringBuilder();
                        while(fields.Length<32768 && rows.MoveNext())fields.Append(rows.Current);
                        if(fields.Length==0)return 0;
                        batch=fields.ToString().ToCharArray();
                    }
                    int length=batch.Length;
                    if(length>capacity)return length;
                    Marshal.Copy(batch,0,ptr,length);
                    batch=null;
                    return length;
                }catch(Exception e){failure=e;return -1;}
            });
            if(failure!=null)throw failure;
            if(error!=0)throw new System.ComponentModel.Win32Exception(error);
        }
    }
    public static void WriteLog(string message){
        var line=new[]{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"  "+message};
        try{WriteReport(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"CleanC.log"),true,line);}
        catch{
            try{
                var dir=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CleanC"));
                WriteReport(Path.Combine(dir.FullName,"CleanC.log"),true,line);
            }catch{}
        }
    }
    public static void ExportCsv(string filePath,IEnumerable<Entry> items){
        WriteReport(filePath,false,items.Select(item=>string.Join("\0",new[]{
            item.Name,item.Type,item.IsLocation?item.PathAdvice:item.Advice,item.IsLocation?item.PathSize:item.Display,item.ListBytes.ToString(),
            item.PathSelectable?(item.Selection==null?"部分勾选":item.Selection==true?"已勾选":"未勾选"):"受保护/只读",item.Path,item.IsLocation?"匹配占用 "+item.Display+" · "+item.Note:item.Note
        }.Select(s=>(s??"").Replace('\0',' ')))+"\0"));
    }
    static readonly string[] Reasons={"","未通过安全复核","Windows 资源保护","链接或目录已变化","文件被占用","权限不足","扫描后文件已变化","无法读取文件信息","硬链接保护","最终路径不一致","文件删除失败"};
    static bool RemoveItem(Scanner scan,IndexedFile file,out string reason,bool explicitFile=false){
        reason=Reasons[1];
        if(file==null||file.Removed||(!explicitFile&&file.Level==0)||file.SystemArea||file.Id<0||file.Id>=scan.Files.Count||file!=scan.Files[file.Id])return false;
        int result=Native.Remove(scan.Snapshot,file.Id,file.Level==0?(byte)4:file.Level);
        reason=Reasons[result];return result==0;
    }
    internal static bool RemoveManual(Scanner scan,Entry row,IndexedFile file,out string reason){
        reason=Reasons[1];
        return file!=null&&scan.Permits(row,file)&&(row.ManualPath?file.Level==1:file.Level>=2)
            &&RemoveItem(scan,file,out reason);
    }
    public static bool Remove(Scanner scan,Rule rule,Candidate file,out string reason){
        reason=Reasons[1];
        if(rule==null||file==null||file.Source==null||(!rule.Individual&&file.Source.Level!=(rule.Auto?3:2))||
            file.Path!=file.Source.Full||file.Bytes!=file.Source.Size||!Scanner.Under(file.Path,rule.Root))return false;
        return RemoveItem(scan,file.Source,out reason,rule.Individual);
    }
}
}
