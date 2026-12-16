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
    Entry Location(Entry source,List<Entry> parts,bool manual){
        var row=new Entry(source.Name,source.Path,source.Size,source.Type,source.Note,6,false){
            IsLocation=true, Sources=new List<Entry>{source},Parts=parts,AuditOnly=!source.IsProtected,
            IsProtected=source.IsProtected,SearchTerms=source.SearchTerms,ManualCount=manual?source.ManualCount:0,
            OwnerLabel=source.OwnerLabel??source.Name
        };
        if(manual && source.CanManual){
            manualFiles[row]=manualFiles[source];
            row.ManualBytes=manualFiles[source].Sum(f=>f.Size);
        }
        return row;
    }
    internal void IndexManual(){
        // Keep one location per physical source. Rule instances share selection across views.
        foreach(var source in Groups.SelectMany(g=>g.Group?g.Sources.AsEnumerable():new[]{g}).Distinct()){
            var all=Location(source,source.Parts,true);
            AppLocations.Add(all);
            if(source.IsProtected)continue;
            var recommended=source.Parts.Where(e=>e.Rule.Auto).ToList();
            var optional=source.Parts.Where(e=>!e.Rule.Auto).ToList();
            if(recommended.Count>0)Recommended.Add(Location(source,recommended,false));
            if(optional.Count>0 || (source.Parts.Count==0 && source.CanManual))
                Optional.Add(recommended.Count==0?all:Location(source,optional,true));
        }
        foreach(var group in Groups){
            if(!group.AuditOnly || group.IsProtected)continue;
            foreach(var source in group.Sources){
                HashSet<IndexedFile> files;
                if(!manualFiles.TryGetValue(source,out files))continue;
                foreach(var file in files)Register(group,file);
            }
        }
    }
    void Register(Entry row,IndexedFile file){
        HashSet<IndexedFile> files;
        if(!manualFiles.TryGetValue(row,out files))manualFiles[row]=files=new HashSet<IndexedFile>();
        files.Add(file);
        row.ManualCount=files.Count;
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
