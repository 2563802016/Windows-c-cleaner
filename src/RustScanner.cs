using System;
using System.IO;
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
    void ReadApp(BinaryReader reader){
        string name=ReadText(reader),path=ReadText(reader),type=ReadText(reader),icon=ReadText(reader);
        long size=reader.ReadInt64();
        var record=new InstallRecord{Index=applications.Count,Id=ReadText(reader),Registry=reader.ReadInt32(),
            KeyPath=ReadText(reader),Description=ReadText(reader),FileName=ReadText(reader),Arguments=ReadText(reader),NoRemove=reader.ReadInt32()!=0};
        bool storeReady=reader.ReadInt32()!=0,review=reader.ReadInt32()!=0;
        bool store=type=="商店应用",external=!path.StartsWith(Root,StringComparison.OrdinalIgnoreCase);
        var app=new Entry(name,path,review||store||size==0?-1:size,review?"登记待核对":external?path.Substring(0,2)+" 软件":type,
            review?"存在卸载登记，但安装路径未读到。可能已迁移或权限不足。登记位置 "+record.KeyPath:
            store?"当前用户的商店应用。":"来自安装登记或程序目录，部分应用可能共享文件。",review?8:4,!review&&!external&&!store){
            Installed=!review,PackageId=store?record.Id:null,External=external,Record=record,StoreReady=storeReady,IsReview=review};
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
                yield return new Entry(Path.GetFileName(path),path,size,"关联目录","与 "+app.Name+" 的安装路径或数据目录匹配。可能含配置、存档或共享文件，请先核对。",5){IsReview=true};
        }
    }
    void ReadGroup(BinaryReader reader,string[] paths){
        string path=paths[reader.ReadInt32()],owner=ReadText(reader),kind=ReadText(reader),aliases=ReadText(reader);
        bool locked=reader.ReadInt32()!=0,temp=reader.ReadInt32()!=0;
        int n=reader.ReadInt32();
        var files=new List<IndexedFile>(n);
        for(int i=0;i<n;i++)files.Add(Files[reader.ReadInt32()]);
        string note=locked?"受保护的内容，仅供核对。":temp?"包含全部子目录，不限文件类型和天数。仅过期规则匹配的文件默认勾选，全选前请保存工作并关闭安装程序。":
            kind=="日志待核对"?"日志目录下的非标准文件，仅部分可手动核对。无法确认用途时请保留。":
            kind=="构建缓存"?"Gradle 共享构建缓存，可能被多个项目使用。关闭开发工具和构建进程后核对，删除后可能需要联网重新下载。":
            kind=="诊断日志"?"仅匹配诊断日志文件。请先关闭软件，排查故障时建议保留。":"仅选择通过规则核验的文件，清理前请关闭相关软件并核对文件。";
        var row=new Entry(owner,path,files.Sum(f=>f.Size),kind,note,locked?8:6){
            OwnerLabel=owner,AuditOnly=!locked,IsProtected=locked,Evidence=files};
        string keyword=kind=="诊断日志"?"日志":kind=="应用缓存"?"缓存":kind;
        row.SearchTerms=owner+keyword+" "+aliases+" "+(owner=="微信"?"WeChat Weixin xwechat WeChat"+keyword+" Weixin"+keyword:"");
        if(kind=="诊断日志"||n<128)row.SearchTerms+=" "+string.Join(" ",files.Select(f=>f.Name));
        CacheAudit.Add(row);sources.Add(row);
        if(locked)return;
        foreach(var f in files)if(f.Level!=0)Register(row,f);
        foreach(var batch in files.Where(f=>f.Level>=2).GroupBy(f=>f.Level)){
            var r=new Rule{Owner=owner,Name=owner+" · "+kind,Root=path,Kind=kind,Why=note,Auto=batch.Key==3,Style=1,
                Days=batch.Key==3?7:0,TempTree=temp&&batch.Key==3};
            if(temp&&!r.Auto)r.RecentTemp=true;
            foreach(var file in batch){
                var c=new Candidate{Source=file,Path=file.Full,Bytes=file.Size,Stamp=file.Stamp-DateTime.FromFileTimeUtc(0).Ticks};
                r.Files.Add(c);
            }
            var part=r.Row();part.Note=note;row.Parts.Add(part);Pages[0].Add(part);
        }
    }

    void LoadSnapshot(CancellationToken token,bool system){
        string[] paths=null,names=null;
        int nextDir=0,expected=0;
        var extra=new List<IndexedFile>();
        var missing=new List<string>();
        var sizes=new Dictionary<string,long>(CI);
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
                                paths=new string[r.ReadInt32()];expected=r.ReadInt32();names=new string[expected];
                                if(!system)Files.Capacity=expected;
                                break;
                            case 2:{
                                string path=ReadText(r);long total=r.ReadInt64();
                                paths[nextDir]=path;bool hidden=r.ReadInt32()!=0;
                                int parent=r.ReadInt32(),page=r.ReadInt32();
                                if(system){long orig;Dirs.TryGetValue(path,out orig);if(hidden||total!=orig)sizes[path]=total-orig;}
                                else{
                                    Dirs[path]=total;
                                    if(page!=0)AddDirectorySummary(page,path,paths[parent],total);
                                }
                                nextDir++;break;
                            }
                            case 3:{
                                int dir=r.ReadInt32(),key=r.ReadInt32();
                                if(names[key]==null)names[key]=ReadText(r);
                                var file=new IndexedFile(Files.Count+extra.Count,paths[dir],names[key],r.ReadInt64(),r.ReadInt64(),r.ReadInt64(),(FileAttributes)r.ReadInt32(),system,(byte)r.ReadInt32());
                                bool large=r.ReadInt32()!=0;
                                if(system){extra.Add(file);break;}
                                Files.Add(file);
                                if(large){
                                    var entry=file.Row();entry.Note=Guide(entry.Path,false);Pages[3].Add(entry);
                                }
                                string reason;
                                if(PreviousFailures.Count!=0&&PreviousFailures.TryGetValue(file.Full,out reason))Issue(file.Full,file.Size,"上次跳过 · "+reason);
                                break;
                            }
                            case 4:{
                                string path=ReadText(r),reason=ReadText(r);
                                if(system){missing.Add(path+"    "+reason);break;}
                                Unread.Add(path+"    "+reason);
                                if(reason=="链接或离线文件")Links++;else{Skipped++;Issue(path,-1,reason);}
                                break;
                            }
                            case 5:ReadGroup(r,paths);break;
                            case 6:ReadApp(r);break;
                            case 7:EngineMilliseconds=r.ReadInt64();ScanMethod=(system?ScanMethod+" + 系统区 ":"")+ReadText(r);break;
                            case 8:owners[ReadText(r)]=ReadText(r);break;
                            case 9:{
                                string path=paths[r.ReadInt32()];
                                Review.Add(new Entry(Path.GetFileName(path),path,Dirs[path],"待核对数据","发现缓存、日志或更新目录，没有同名的安装登记。异名软件、便携版及其他盘软件仍可能使用它。不能据此认定已卸载。",6){IsReview=true});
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
        var snapshot=new Snapshot(Native.Scan(system?Snapshot:new Snapshot(IntPtr.Zero),
            n=>{if(!system)Count=n;return token.IsCancellationRequested?0:1;},receive));
        if(token.IsCancellationRequested || failure!=null){
            snapshot.Dispose();
            token.ThrowIfCancellationRequested();
            throw failure;
        }
        if(snapshot.IsInvalid||paths==null||paths.Length!=nextDir||Files.Count+extra.Count!=expected)
            throw new InvalidDataException("Rust 引擎未返回完整索引");
        if(system){
            Files.AddRange(extra);Unread.AddRange(missing);
            foreach(var p in sizes)SystemDirs[p.Key]=p.Value;
            SystemIndexed=true;
        }else Snapshot=snapshot;
        Index=new FileIndex(snapshot,paths,Files);
    }
    public void IncludeSystem(CancellationToken token){
        if(!SystemIndexed)LoadSnapshot(token,true);
    }
    public void Scan(CancellationToken token){
        Current="正在只读分析 C 盘空间";
        LoadSnapshot(token,false);
        Review.Sort((a,b)=>b.Size.CompareTo(a.Size));
        foreach(var batch in CacheAudit.GroupBy(x=>x.Name+"|"+x.Type,CI)){
            var dirs=batch.OrderByDescending(x=>x.Size).ToList();
            var main=dirs[0];
            Groups.Add(new Entry(main.Name,main.Path,dirs.Sum(d=>d.Size),main.Type,main.Note,main.IsProtected?8:6,false){
                IsProtected=main.IsProtected,AuditOnly=!main.IsProtected,Parts=dirs.SelectMany(d=>d.Parts).ToList(),Sources=dirs});
        }
        Groups.AddRange(Pages[0].Where(e=>e.IsProtected));
        IndexManual();
        foreach(var page in Pages)page.Sort((a,b)=>a.IsProtected!=b.IsProtected?(a.IsProtected?1:-1):b.Size.CompareTo(a.Size));
        CacheAudit.Sort((a,b)=>b.Size.CompareTo(a.Size));
    }
    public List<Entry> Browse(string dir){
        return MapChildren(dir).Where(e=>!e.MapOnly && (e.Folder?Directory.Exists(e.Path):File.Exists(e.Path))).OrderByDescending(e=>e.Size).ToList();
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
            item.Name,item.Type,item.IsLocation?item.PathAdvice:item.Advice,item.IsLocation?Entry.Format(item.SelectableBytes):item.Display,item.ListBytes.ToString(),
            item.PathSelectable?(item.Selection==null?"部分勾选":item.Selection==true?"已勾选":"未勾选"):"受保护/只读",item.Path,item.IsLocation?"匹配占用 "+item.Display+" · "+item.Note:item.Note
        }.Select(s=>(s??"").Replace('\0',' ')))+"\0"));
    }
    static readonly string[] Reasons={"","未通过安全复核","Windows 资源保护","链接或目录已变化","文件被占用","权限不足","扫描后文件已变化","无法读取文件信息","硬链接保护","最终路径不一致","文件删除失败"};
    static bool RemoveItem(Scanner scan,IndexedFile file,out string reason){
        reason=Reasons[1];
        if(file==null||file.Level==0||file.SystemArea||file.Id<0||file.Id>=scan.Files.Count||file!=scan.Files[file.Id])return false;
        int result=Native.Remove(scan.Snapshot,file.Id,file.Level);
        reason=Reasons[result];return result==0;
    }
    internal static bool RemoveManual(Scanner scan,Entry row,IndexedFile file,out string reason){
        reason=Reasons[1];
        return scan.Permits(row,file)&&RemoveItem(scan,file,out reason);
    }
    public static bool Remove(Scanner scan,Rule rule,Candidate file,out string reason){
        reason=Reasons[1];
        if(rule==null||file==null||file.Source==null||file.Source.Level!=(rule.Auto?3:2)||
            file.Path!=file.Source.Full||file.Bytes!=file.Source.Size||!Scanner.Under(file.Path,rule.Root))return false;
        return RemoveItem(scan,file.Source,out reason);
    }
}
}
