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
            if(source.Type!="下载的安装包")row.Note="需逐项核对，可能包含软件资源或个人数据。";
        }
        return row;
    }
    // All rows use the same tree. Only AppLocations can contribute to
    // selection totals. Split partial caches by file id, never by subtraction.
    public readonly List<Entry> CleanupRows=new List<Entry>();
    void AddInventoryRows(){
        CleanupRows.AddRange(AppLocations);
        var versions=WindowsAreas.Where(x=>x.WindowsGroup=="Edge 版本"&&x.Size>0).ToList();
        foreach(var v in versions){
            string versionType=v.Name.Split(' ')[0];
            if(v.Name.StartsWith("Edge WebView2 "))versionType="WebView2";
            versionType+=v.Name.Contains("旧版本")?" 旧版":" 较新版";
            var row=new Entry(v.Name,v.Path,v.Size,versionType,v.Note,5){
                IsLocation=true,IsProtected=true,MapOnly=true,OwnerLabel="Microsoft Edge",
                SearchTerms=v.SearchTerms+" "+v.Name.Replace(" ",""),DirectoryDetail=v.Type,
                WindowsGroup=v.WindowsGroup,Modified=v.Modified
            };
            CleanupRows.Add(row);
        }
        foreach(var group in CacheAudit.Where(x=>x.Type=="应用缓存").GroupBy(x=>x.Path,CI)){
            var source=group.First();
            if(versions.Any(v=>Under(source.Path,v.Path)))continue;
            var files=group.SelectMany(x=>x.Evidence).Where(f=>f.Level==0).Distinct().ToList();
            if(files.Count==0)continue;
            string name=source.OwnerLabel??source.Name;
            bool denied=files.Any(f=>f.Denied);
            string note=denied?"系统拒绝了删除权限请求。文件仍计入占用，未加入清理范围。":"包括被占用、受保护或用途未确认的缓存文件。";
            var row=new Entry(name,group.Key,files.Sum(f=>f.Size),"应用缓存",note,6){
                IsLocation=true,IsProtected=true,MapOnly=true,Evidence=files,OwnerLabel=name,
                SearchTerms=source.Keywords+" Cache 缓存 "+string.Join(" ",files.Select(f=>f.Name)),
                AccessDenied=denied,DirectoryDetail=files.Count.ToString("N0")+" 个文件"
            };
            CleanupRows.Add(row);
        }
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
        AddInventoryRows();
    }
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
