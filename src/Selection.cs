using System;
using System.Collections.Generic;
using System.Linq;

namespace CleanC {
public partial class Scanner {
    // Keep an immutable association between the actual scan result and exact files.
    // A name, a folder passed by a dialog or a new file under that folder grants no access.
    readonly Dictionary<Entry,HashSet<IndexedFile>> manualFiles=new Dictionary<Entry,HashSet<IndexedFile>>();
    public readonly List<Entry> Optional=new List<Entry>();
    public readonly List<Entry> AppLocations=new List<Entry>();
    public readonly List<Entry> Recommended=new List<Entry>();
    static string CleanupNote(string type,bool oldTemp=false){
        if(type.EndsWith("旧版",StringComparison.Ordinal))return "可以清理旧版本。仍在使用的版本会跳过。";
        switch(type){
            case "诊断日志":case "崩溃转储":return "可以清理。不影响软件使用，删除后会失去排错记录。";
            case "临时文件":return oldTemp?"可以清理。只删除 7 天以上的旧临时文件。":"保存工作、完成安装后再清理，避免中断任务。";
            case "系统临时文件":return "系统更新和软件安装完成后再清理。";
            case "更新下载包":return "Windows 更新完成后可以清理，系统会按需重新下载。";
            case "安装包缓存":return "建议保留。软件更新、修复和卸载时要用。";
            case "下载的安装包":return "安装完成后可以删除，不影响已安装的软件。重装时需要安装包。";
            case "未完成下载":return "删除后不能继续下载，需从头重下。";
            case "更新与安装":return "建议保留。安装和更新时要用。";
            case "并存旧版本":return "建议保留。删除仍在使用的版本会影响软件启动。";
            case "构建缓存":return "删除后要重新下载项目依赖，离线构建时请保留。";
            case "日志待核对":return "建议保留。无法确认这些文件只用于排错。";
            default:return "建议保留。仅凭文件名和路径无法确认用途。";
        }
    }
    Entry Location(Entry source,List<Entry> parts,List<IndexedFile> review=null){
        // Keep shared check states, but expose only this row's files.
        var files=review??parts.SelectMany(x=>x.Rule.Files).Select(x=>x.Source).ToList();
        var row=new Entry(source.Name,source.Path,files.Sum(f=>f.Size),source.Type,source.Note,6,false){
            IsLocation=true,Sources=new List<Entry>{source},Parts=parts,AuditOnly=true,Evidence=files,
            SearchTerms=source.Keywords+" "+string.Join(" ",files.Select(f=>f.Name)),
            OwnerLabel=source.OwnerLabel??source.Name
        };
        if(parts.Any(p=>p.Rule.TempTree)){
            long occupied;
            row.MatchedBytes=Dirs.TryGetValue(row.Path,out occupied)?occupied:source.Size;
            row.Note=CleanupNote(source.Type,true);
        }
        var first=files[0];
        if(first.CacheKind!=null&&files.All(f=>f.CacheKind==first.CacheKind))row.Purpose=first.CacheKind;
        if(first.CacheNote!=null&&files.All(f=>f.CacheNote==first.CacheNote))row.Note=first.CacheNote;
        else if(parts.Count>0&&parts.All(p=>p.Rule.Auto)&&source.Type.EndsWith("缓存",StringComparison.Ordinal))
            row.Note="可以清理。只删除可重新生成的缓存，不影响登录、插件和个人文件。";
        row.SearchTerms+=" "+row.Purpose;
        manualFiles[row]=new HashSet<IndexedFile>(files);
        row.ManualCount=files.Count;
        if(review!=null){
            row.ManualBytes=row.Size;
            row.SearchTerms+=" 待确认 需确认";
            if(source.Type=="临时文件")row.Note=first.CacheNote??CleanupNote(source.Type);
            int busy=files.Count(f=>f.Busy),denied=files.Count(f=>f.Denied);
            if(busy+denied>0)row.Note+=" "+(busy+denied)+" 个需重试。";
            foreach(var file in review)file.CacheSelectable=source.Type=="应用缓存"||source.Type=="缩略图缓存"||source.Type=="图标缓存"||source.Type=="DirectX 缓存";
        }
        return row;
    }
    internal void IndexLocations(){
        foreach(var source in CacheAudit.Where(e=>!e.IsProtected)){
            if(source.Parts.Count!=0){
                foreach(var part in source.Parts){
                    var messages=part.Rule.Files.Select(c=>c.Source.CacheNote).Distinct().Take(2).ToList();
                    if(messages.Count==1&&messages[0]!=null)part.Note=messages[0];
                    else if(part.Rule.Auto&&source.Type.EndsWith("缓存",StringComparison.Ordinal))
                        part.Note="可以清理。不影响登录、插件和个人文件。";
                }
                var all=Location(source,source.Parts);
                AppLocations.Add(all);
                var recommended=source.Parts.Where(e=>e.Rule.Auto).ToList();
                var optional=source.Parts.Where(e=>!e.Rule.Auto).ToList();
                if(recommended.Count>0)Recommended.Add(optional.Count==0?all:Location(source,recommended));
                if(optional.Count>0)Optional.Add(recommended.Count==0?all:Location(source,optional));
            }
            // One directory can contain both standard and review-only files.
            // Never let a regular checkbox include files requiring confirmation.
            // Keep each optional data type independent even when it shares a path.
            foreach(var batch in source.Evidence.Where(f=>f.Level==1&&!f.SystemArea).GroupBy(f=>new {f.CacheKind,f.CacheNote})){
                var manual=Location(source,new List<Entry>(),batch.ToList());
                AppLocations.Add(manual);
                Optional.Add(manual);
            }
        }
    }
    // Update the live view only. Never renumber files or grant new delete permissions.
    internal void ApplyRemoved(IEnumerable<IndexedFile> removed){
        var changed=new HashSet<string>(CI);
        foreach(var group in removed.Where(f=>!f.Removed).Distinct().GroupBy(f=>f.Parent,CI)){
            int count=0;long bytes=0;
            foreach(var file in group){
                file.Removed=true;
                count++;bytes+=file.Size;
            }
            Count-=count;
            for(string p=group.Key;p!=null;p=ParentOf(p)){
                changed.Add(p);
                Index.Deduct(p,count,bytes);
                if(Dirs.ContainsKey(p))Dirs[p]=Math.Max(0,Dirs[p]-bytes);
                if(SystemDirs.ContainsKey(p))SystemDirs[p]=Dirs[p];
            }
        }
        if(changed.Count==0)return;
        Pages[3].RemoveAll(e=>e.FileId>=0&&Files[e.FileId].Removed);
        foreach(var row in Pages[1].Concat(Pages[2]).Concat(Pages[4]).Concat(Review).Concat(WindowsAreas).Concat(Pages[0].Where(e=>e.IsProtected))){
            if(row.Size<0||!changed.Contains(row.Path)||!Dirs.ContainsKey(row.Path))continue;
            row.Size=Dirs[row.Path];
            FolderStats stats;
            if(row.WindowsItem&&Index.TryStats(row.Path,out stats)){
                row.Type=stats.Files.ToString("N0")+" 个文件";
                row.DirectoryDetail=stats.Detail;
            }
        }
        foreach(var part in Pages[0].Where(e=>e.CanClean&&changed.Contains(e.Path))){
            if(part.Rule.Files.RemoveAll(c=>c.Source.Removed)==0)continue;
            part.Size=part.Rule.Files.Sum(c=>c.Bytes);
            part.Chosen=false;
        }
        Pages[0].RemoveAll(EmptyPart);
        foreach(var source in CacheAudit.Where(e=>changed.Contains(e.Path))){
            if(source.Evidence.RemoveAll(f=>f.Removed)==0)continue;
            source.Size=source.Evidence.Sum(f=>f.Size);
            source.Parts.RemoveAll(EmptyPart);
        }
        foreach(var row in AppLocations.Concat(Optional).Concat(Recommended).Distinct().Where(e=>changed.Contains(e.Path))){
            if(row.Parts.Any(p=>p.Rule.TempTree))row.MatchedBytes=Dirs[row.Path];
            if(row.Evidence.RemoveAll(f=>f.Removed)==0)continue;
            bool manual=row.ManualPath;
            row.Parts.RemoveAll(EmptyPart);
            row.Size=row.Evidence.Sum(f=>f.Size);
            row.ManualCount=row.Evidence.Count;
            if(manual){row.ManualBytes=row.Size;row.Chosen=false;}
            if(row.ManualCount==0)manualFiles.Remove(row);
            else manualFiles[row].RemoveWhere(f=>f.Removed);
            row.SearchTerms=row.Sources[0].Keywords+" "+row.Purpose+" "+string.Join(" ",row.Evidence.Select(f=>f.Name))+(manual?" 待确认 需确认":"");
        }
        foreach(var list in new[]{CacheAudit,AppLocations,Recommended,Optional})
            list.RemoveAll(e=>e.Evidence.Count==0);
        foreach(var row in CacheAnalysis.Where(e=>changed.Contains(e.Path))){
            if(row.Evidence.RemoveAll(f=>f.Removed)==0)continue;
            row.RefreshCacheMatch();
        }
        CacheAnalysis.RemoveAll(e=>e.Evidence.Count==0);
        foreach(var group in Groups.Where(e=>e.Group&&e.Sources.Any(s=>changed.Contains(s.Path)))){
            group.Parts.RemoveAll(EmptyPart);
            group.Sources.RemoveAll(e=>e.Evidence.Count==0);
            if(group.Sources.Count>0)group.Path=group.Sources[0].Path;
            group.Size=group.Sources.Sum(e=>e.Size);
        }
        Groups.RemoveAll(e=>!e.Group&&(e.AuditOnly||!Pages[0].Contains(e)));
    }
    static bool EmptyPart(Entry e){return e.CanClean&&e.Rule.Files.Count==0;}

    internal bool Permits(Entry row,IndexedFile file){
        HashSet<IndexedFile> files;
        return row!=null && row.CanManual && manualFiles.TryGetValue(row,out files) && files.Contains(file);
    }
    internal List<IndexedFile> ManualList(Entry row){
        HashSet<IndexedFile> files;
        if(row==null || !row.CanManual || !manualFiles.TryGetValue(row,out files))return new List<IndexedFile>();
        return files.OrderByDescending(f=>f.Size).ThenBy(f=>f.Full,CI).ToList();
    }
}

}
