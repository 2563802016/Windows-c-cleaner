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
    Entry Location(Entry source,List<Entry> parts){
        // Keep shared check states, but expose only the current filter's files.
        var files=parts.SelectMany(x=>x.Rule.Files).Select(x=>x.Source).ToList();
        return new Entry(source.Name,source.Path,parts.Sum(p=>p.Size),source.Type,source.Note,6,false){
            IsLocation=true,Sources=new List<Entry>{source},Parts=parts,AuditOnly=true,Evidence=files,
            SearchTerms=source.Keywords+" "+string.Join(" ",files.Select(f=>f.Name)),
            OwnerLabel=source.OwnerLabel??source.Name
        };
    }
    internal void IndexLocations(){
        foreach(var source in CacheAudit.Where(e=>!e.IsProtected&&e.Parts.Count!=0)){
            var all=Location(source,source.Parts);
            AppLocations.Add(all);
            var recommended=source.Parts.Where(e=>e.Rule.Auto).ToList();
            var optional=source.Parts.Where(e=>!e.Rule.Auto).ToList();
            if(recommended.Count>0)Recommended.Add(optional.Count==0?all:Location(source,recommended));
            if(optional.Count>0)Optional.Add(recommended.Count==0?all:Location(source,optional));
        }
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
