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
            row.Note="已包含子目录。占用中、只读或未通过核验的文件不参与勾选。";
        }
        manualFiles[row]=new HashSet<IndexedFile>(files);
        row.ManualCount=files.Count;
        if(review!=null){
            row.ManualBytes=row.Size;
            row.SearchTerms+=" 待确认 需确认";
            if(source.Type.EndsWith("旧版",StringComparison.Ordinal))row.Note="旧版本可能仍在使用，关闭相关软件后再确认。共享文件不一定能释放对应大小。";
            else if(source.Type=="系统临时文件")row.Note="包含子目录中的临时文件。请确认系统更新和软件安装已完成。";
            else if(source.Type=="安装包缓存")row.Note="删除可能影响软件修复、更新和卸载，请确认原始安装包可用。";
            else if(source.Type=="更新下载包")row.Note="仅在 Windows 更新完成后清理。系统可能会重新下载。";
            else if(source.Type!="下载的安装包")row.Note="请确认文件不再需要。";
            int busy=files.Count(f=>f.Busy),denied=files.Count(f=>f.Denied);
            if(busy+denied>0)row.Note+=" 扫描时占用 "+busy+" 个，权限受限 "+denied+" 个。清理时重试。";
            foreach(var file in review)file.CacheSelectable=source.Type=="应用缓存"||source.Type=="缩略图缓存"||source.Type=="图标缓存"||source.Type=="DirectX 缓存";
        }
        return row;
    }
    internal void IndexLocations(){
        foreach(var source in CacheAudit.Where(e=>!e.IsProtected)){
            if(source.Parts.Count!=0){
                var all=Location(source,source.Parts);
                AppLocations.Add(all);
                var recommended=source.Parts.Where(e=>e.Rule.Auto).ToList();
                var optional=source.Parts.Where(e=>!e.Rule.Auto).ToList();
                if(recommended.Count>0)Recommended.Add(optional.Count==0?all:Location(source,recommended));
                if(optional.Count>0)Optional.Add(recommended.Count==0?all:Location(source,optional));
            }
            // One directory can contain both standard and review-only files.
            // Never let a regular checkbox include files requiring confirmation.
            var review=source.Evidence.Where(f=>f.Level==1&&!f.SystemArea).ToList();
            if(review.Count==0)continue;
            var manual=Location(source,new List<Entry>(),review);
            AppLocations.Add(manual);
            Optional.Add(manual);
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
            if(manual){row.ManualBytes=row.Size;row.Sources[0].Chosen=false;}
            if(row.ManualCount==0)manualFiles.Remove(row);
            else manualFiles[row].RemoveWhere(f=>f.Removed);
            row.SearchTerms=row.Sources[0].Keywords+" "+string.Join(" ",row.Evidence.Select(f=>f.Name))+(manual?" 待确认 需确认":"");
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
