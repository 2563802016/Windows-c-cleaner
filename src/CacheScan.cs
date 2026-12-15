using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CleanC {
public partial class Scanner {
    internal readonly Dictionary<string,Rule> Recent = new Dictionary<string,Rule>(CI);
    void TrackCandidate(Rule source,string path,long size,long stamp,FileAttributes flags) {
        Rule rule=source;
        if(!source.Match(path,size,stamp,flags)) {
            if(source.Owner==null || !source.Kind.EndsWith("缓存") || stamp<=DateTime.UtcNow.AddDays(-source.Days).ToFileTimeUtc())return;
            if(!Recent.TryGetValue(source.Root,out rule)){
                rule=new Rule{Root=source.Root,Owner=source.Owner,Kind=source.Kind,Days=0,Style=source.Style,
                    Name=source.Name+" · 近期",Auto=false,Pattern=source.Pattern,
                    Why="近期缓存可能仍在使用。请先关闭应用，再决定是否删除。"};
                Recent.Add(source.Root,rule);
            }
            if(!rule.Match(path,size,stamp,flags))return;
        }
        if(Cleaner.InScope(path))rule.Files.Add(new Candidate{Path=path,Bytes=size,Stamp=stamp});
    }
    public readonly List<Entry> CacheAudit=new List<Entry>();
    static readonly Regex Bucket=new Regex(@"^(?:cache(?:s|2|_data)?|(?:html|cef|level|web|media|blob|image|file|disk|shader|asset|net|resource|app|video|audio|thumbnail)[ _-]?cache(?:[_.-](?:old|[0-9]+))?|code cache|gpuCache|shadercache|dxcache|glcache|grshadercache|dawncache|graphitedawncache|vkcache|localcache|cacheddata|cachestorage|httpcache|webcache(?:_\d+)?|temp|tempstate|tmp|logs?|crash(?:es|pad|dumps)|dumps|squirreltemp|updates?|updatepackages|updater|downloadcache|crx_cache|component_crx_cache|_cacache|[^\s\\]+[-_]updater)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    // Display evidence independently of permission to delete. Collapse nested directories only in the summary.
    // Remember the identity and locations before the uninstaller removes its registration.
    public string[] ProductRoots(Entry app) {
        var roots=new HashSet<string>(Locations(app),CI);
        var names=new HashSet<string>(CI);
        foreach(var pair in owners)if(CI.Equals(pair.Value,app.Name))names.Add(pair.Key);
        names.Add(Key(app.Name));
        string leaf=Key(Path.GetFileName(app.Path));
        if(!Regex.IsMatch(leaf,@"^(?:application|bin|client|installer|update|uninstall|app|common|programs|program files|setup|shared|data|default|desktop|packages|cache)$"))names.Add(leaf);
        names.RemoveWhere(n=>n.Length<3);
        foreach(var dir in Dirs.Keys) {
            if(dir.Length<5||!(Under(dir,Local)||Under(dir,Roam)||Under(dir,bases[2])||Under(dir,Shared)||Under(dir,User+@"\.cache")))continue;
            string parent=ParentOf(dir);
            if(!bases.Contains(parent,CI) && !bases.Contains(ParentOf(parent),CI) && !CI.Equals(parent,User+@"\.cache"))continue;
            var name=Path.GetFileName(dir);
            if(names.Contains(Key(name))||names.Contains(Key(Regex.Replace(name,"[-_]updater$","",RegexOptions.IgnoreCase))))roots.Add(dir);
        }
        return roots.Where(p=>!string.IsNullOrEmpty(p) && p.Length>3 && !bases.Contains(p,CI) && !programs.Contains(p,CI)).ToArray();
    }
    public List<Entry> ProductCaches(Entry app) {
        var roots=ProductRoots(app);
        return CacheAudit.Where(e=>!e.IsProtected && roots.Any(r=>Under(e.Path,r)))
            .OrderByDescending(e=>e.Size).ToList();
    }
    public List<Entry> CleanupFor(IEnumerable<Entry> matches) {
        var roots=matches.Where(e=>e.Evidence==null).Select(e=>e.Path).ToArray();
        return Pages[0].Where(e=>e.CanClean && roots.Any(p=>Under(e.Path,p))).ToList();
    }
}
}
