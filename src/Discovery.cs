using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CleanC {
public partial class Scanner {
    internal static bool IsPrivateTemp(string rel){
        return PrivateArea.IsMatch(rel) || Regex.IsMatch(rel,@"(?:^|\\)(?:recovery|autosave|unsaved|backup|workspace|workspaces|work|tasks?|output|exports?|\.git|archives?|[.][.])(?:\\|$)|\.(?:docx?|xlsx?|pptx?|pdf|zip|7z|jpg|png|mp4|db|sqlite|exe|dll)\.",RegexOptions.IgnoreCase);
    }
    static IEnumerable<string> TemporaryRoots(){
        if(string.IsNullOrEmpty(Local) || !Local.StartsWith(Root,StringComparison.OrdinalIgnoreCase))yield break;
        var roots=new HashSet<string>(CI){Path.Combine(Local,"Temp")};
        foreach(var value in new[]{Environment.GetEnvironmentVariable("TEMP"),Environment.GetEnvironmentVariable("TMP")}){
            if(string.IsNullOrWhiteSpace(value))continue;
            try {
                string dir=Path.GetFullPath(value).TrimEnd('\\');
                if(CI.Equals(ParentOf(dir),Local) && Regex.IsMatch(Path.GetFileName(dir),@"^(temp|tmp)$",RegexOptions.IgnoreCase))roots.Add(dir);
            }catch(ArgumentException){}catch(IOException){}catch(NotSupportedException){}
        }
        foreach(string dir in roots)yield return dir;
    }
    public readonly List<Entry> Groups=new List<Entry>();
    static readonly Regex PrivateArea=new Regex(@"(?:^|\\)(?:savegames?|saved games|saves|backups?|history|profiles? backups|sessions?|documents|pictures|videos|downloads|attachments?|messages|userdata|vault|wallet|mods|projects|\.git|node_modules|\.venv|packages|programs|virtualstore|windows|system32|drivers|installer|recovery)(?:\\|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex SavedData=new Regex(@"^(?:savegames?|saved games|saves|存档|游戏存档)$",RegexOptions.IgnoreCase);
    static readonly Regex WebContainer=new Regex(@"^(?:(?:html|cef|web|browser|disk|media|image|file|shader|net|resource|app|video|audio|thumbnail)[ _-]?)?cache(?:[_.-](?:old|[0-9]+))?$",RegexOptions.IgnoreCase);
    static readonly Regex DataFile=new Regex(@"^(?:[0-9a-f]{16}_[0-9s]|f_[0-9a-f]{6}|data_[0-3])$",RegexOptions.IgnoreCase);
    static readonly Regex Unhelpful=new Regex(@"^(?:app|apps|data|default|settings|saved|local|user data|profile \d+|service worker|userdata|profiles|public|user|appdata|resources|temp|storage|bin|client|programs|logs?|v?[\d.]+|[a-f0-9-]{20,})$",RegexOptions.IgnoreCase);
    static bool IsUserData(string p){return Under(p,Local)||Under(p,Roam);}
    static string BaseOf(string path) {
        if(Under(path,bases[4]))return bases[4];
        foreach(var b in new[]{Local,Roam,Shared,bases[2]})if(Under(path,b))return b;
        return User;
    }
    static bool Sensitive(string path) {
        string home=BaseOf(path);
        return path.Length<=home.Length || Under(path,bases[4]) || PrivateArea.IsMatch(path.Substring(home.Length));
    }
    string AppLabel(string path) {
        string found=OwnerAt(ParentOf(path));
        if(found!=null)return found;
        var home=BaseOf(path);
        if(!Under(path,home) || CI.Equals(home,User)){
            for(string p=ParentOf(path);Anchor(p);p=ParentOf(p)){
                string label=Path.GetFileName(p);
                if(!Unhelpful.IsMatch(label)&&!Bucket.IsMatch(label))return OwnerName(label)??label;
            }
            return "其他位置";
        }
        if(path.Length<=home.Length)return "系统数据";
        string[] names=path.Substring(home.Length+1).Split('\\');
        if(CI.Equals(home,bases[4]))return names[0].Split('_')[0];
        if(CI.Equals(home,User))return "当前用户";
        string first=names[0];
        for(int i=0;i<Math.Min(2,names.Length-1);i++){
            if(Unhelpful.IsMatch(names[i]) || Bucket.IsMatch(names[i]))continue;
            string owner=OwnerName(names[i]);
            if(!string.IsNullOrEmpty(owner))return owner;
        }
        if(names.Length>=3 && !Unhelpful.IsMatch(names[1]) && !Bucket.IsMatch(names[1]) &&
          !names[1].StartsWith(".",StringComparison.Ordinal) && !SavedData.IsMatch(names[1]) &&
          (names[1].Contains(" ") || CI.Equals(first,"Microsoft")))return names[1];
        return first;
    }

    // Probe the complete read-only index. A directory label alone cannot authorize deletion.
    internal void DiscoverFormats(){
        var evidence=new Dictionary<string,int>(CI);
        var secondary=new Dictionary<string,Rule>(CI);
        foreach(var f in Files){
            if(f.SystemArea || f.Size==0 || !IsUserData(f.Parent))continue;
            int bit=CI.Equals(f.Name,"index")?1:DataFile.IsMatch(f.Name)?2:0;
            if(bit==0)continue;
            int prev;evidence.TryGetValue(f.Parent,out prev);evidence[f.Parent]=prev|bit;
        }
        foreach(var kv in evidence){
            if(kv.Value!=3 || Sensitive(kv.Key) || Under(kv.Key,Local+@"\Temp") || Under(kv.Key,Local+@"\Tmp"))continue;
            string p=kv.Key, end=Path.GetFileName(p);
            if(CI.Equals(end,"Cache_Data"))p=ParentOf(p);
            else if(CI.Equals(end,"js")||CI.Equals(end,"wasm")){
                p=ParentOf(p);if(!CI.Equals(Path.GetFileName(p),"Code Cache"))continue;
            }
            if(Rules.ContainsKey(p) || secondary.ContainsKey(p))continue;
            string leaf=Path.GetFileName(p);
            if(!WebContainer.IsMatch(leaf)&&!CacheLeaf.IsMatch(p))continue;
            bool covered=false;
            for(var parent=ParentOf(p);parent!=null;parent=ParentOf(parent)){
                if(Rules.ContainsKey(parent)){covered=true;break;}
            }
            if(covered)continue;
            bool script=CI.Equals(leaf,"Code Cache");
            string label=AppLabel(p);
            secondary[p]=new Rule{Root=p,Name=label,Owner=label,Kind="应用缓存",Auto=false,Style=1,Days=14,
                Pattern=script?@"^(?:js|wasm)\\"+CachePattern.Substring(1):CachePattern,
                Why="检测到磁盘缓存索引和对应的数据文件。仅选择匹配格式的文件，请先关闭应用。"};
        }
        foreach(var f in Files){
            if(f.SystemArea||f.Size==0||!IsUserData(f.Parent))continue;
            Rule rule;
            if(secondary.TryGetValue(f.Parent,out rule) || secondary.TryGetValue(ParentOf(f.Parent),out rule))
                TrackCandidate(rule,f.Full,f.Size,new DateTime(f.Stamp,DateTimeKind.Utc).ToFileTimeUtc(),f.Flags);
        }
        foreach(var pair in secondary) Rules[pair.Key]=pair.Value;
    }

    void AddSystemOverview(string path,string title) {
        if(!path.StartsWith(Root,StringComparison.OrdinalIgnoreCase)||!Directory.Exists(path))return;
        try {
            for(var p=new DirectoryInfo(path);p!=null;p=p.Parent)
                if((p.Attributes&FileAttributes.ReparsePoint)!=0)return;
            long size=0;
            foreach(var file in new DirectoryInfo(path).EnumerateFiles()) {
                if((file.Attributes&(FileAttributes.Offline|FileAttributes.ReparsePoint))==0)size+=file.Length;
            }
            if(size>0)CacheAudit.Add(new Entry(title,path,size,"系统数据","仅查看当前目录文件的占用，不修改系统数据。",8,false){IsProtected=true});
        } catch(UnauthorizedAccessException){} catch(IOException){}
    }

    public void IndexCaches(){
        FindSignals();
        var roots=new HashSet<string>(CI);
        var temps=new HashSet<string>(TemporaryRoots(),CI);
        var active=new HashSet<string>(Pages[0].Where(e=>e.CanClean).Select(e=>e.Path),CI);
        foreach(var dir in Dirs.Keys.Where(d=>Dirs[d]>0).OrderBy(d=>d.Length)){
            if(dir.Length<=3)continue;
            string signal;
            signals.TryGetValue(dir,out signal);
            string leaf=Path.GetFileName(dir);
            bool save=SavedData.IsMatch(leaf);
            bool history=CI.Equals(leaf,"History");
            if(!older.Contains(dir) && !CacheName.IsMatch(leaf) && !Bucket.IsMatch(leaf) && !save && !history && !active.Contains(dir) && !CI.Equals(dir,User+@"\.cache"))continue;
            bool child=false;
            for(var p=ParentOf(dir);p!=null;p=ParentOf(p))if(roots.Contains(p)){child=true;break;}
            if(child)continue;
            roots.Add(dir);
            string owner=AppLabel(dir);
            string type=save?"游戏存档":history?"历史记录":Regex.IsMatch(leaf,"update|crx_",RegexOptions.IgnoreCase)?"更新与安装":
                Regex.IsMatch(leaf,"log|dump|crash",RegexOptions.IgnoreCase)?"日志与转储":Regex.IsMatch(leaf,"temp|tmp",RegexOptions.IgnoreCase)?"临时文件":"应用缓存";
            if(older.Contains(dir))type="并存旧版本";
            if(CI.Equals(dir,Local+@"\Temp")||CI.Equals(dir,Roam+@"\Temp"))owner="临时文件";
            if(CI.Equals(dir,Local+@"\CrashDumps"))owner="应用崩溃与内存转储";
            if(CI.Equals(dir,Local+@"\D3DSCache"))owner="DirectX 着色器缓存";
            if(CI.Equals(dir,User+@"\.cache"))owner="用户缓存";
            if(save)owner+=" · 游戏存档";
            if(history)owner+=" · 历史记录";
            if(type=="更新与安装" && !CI.Equals(owner,leaf))owner+=" · 更新";
            if(CI.Equals(owner,leaf)&&Bucket.IsMatch(leaf)){
                string label=Regex.Replace(leaf,@"[-_]updater$","",RegexOptions.IgnoreCase);
                owner=CI.Equals(label,leaf)?type+" · "+Path.GetFileName(ParentOf(dir)):label+" · 更新";
            }
            if(temps.Contains(dir))owner="临时文件";
            string note=save?"包含游戏进度，禁止清理。":history?"可能包含历史版本或恢复数据，仅供查看。":"显示完整目录占用，只有通过规则核验的文件可以选择。";
            if(signal!=null)note=signal+"。"+note;
            CacheAudit.Add(new Entry(owner,dir,Dirs[dir],type,note,save||history?8:6){AuditOnly=!save&&!history,IsProtected=save||history});
        }
        AddSystemOverview(Local+@"\Microsoft\Windows\History","系统历史记录");
        AddSystemOverview(Local+@"\Microsoft\Windows\Recent","最近访问");
        AddSystemOverview(Roam+@"\Microsoft\Windows\Recent","最近访问");
        foreach(var item in HiddenRoots) {
            if(item is DirectoryInfo && CI.Equals(ParentOf(item.FullName),bases[4]) &&
               item.Name.StartsWith("Microsoft.Windows.ContentDeliveryManager_",StringComparison.OrdinalIgnoreCase))
                AddSystemOverview(item.FullName+@"\LocalState\Assets","Windows 聚焦壁纸");
        }
        FindLooseFiles(roots);
        CacheAudit.AddRange(loose);
        foreach(var row in CacheAudit)row.SearchTerms=Keywords(row);
        CacheAudit.Sort((a,b)=>b.Size.CompareTo(a.Size));
    }

    public void BuildGroups(){
        var buckets=CacheAudit.Where(x=>x.Evidence==null).ToDictionary(e=>e.Path,CI);
        foreach(var row in Pages[0].Where(x=>x.CanClean)){
            string p=row.Path;
            while(p!=null&&!buckets.ContainsKey(p))p=ParentOf(p);
            if(p==null){
                p=row.Path;
                buckets[p]=new Entry(row.Name,p,Dirs[p],row.Type,row.Note,1){AuditOnly=true};
            }
            buckets[p].Parts.Add(row);
        }
        foreach(var batch in buckets.Values.Concat(loose).GroupBy(x=>x.Name+"|"+x.Type,CI)){
            var dirs=batch.OrderByDescending(x=>x.Size).ToList();
            var main=dirs[0];
            var parts=dirs.SelectMany(d=>d.Parts).Distinct().ToList();
            var group=new Entry(main.Name,main.Path,dirs.Sum(d=>d.Size),main.Type,main.Note,main.IsProtected?8:6,false){
                IsProtected=main.IsProtected,AuditOnly=!main.IsProtected,Parts=parts,Sources=dirs};
            group.SearchTerms=string.Join(" ",dirs.Select(x=>x.SearchTerms));
            Groups.Add(group);
        }
        Groups.AddRange(Pages[0].Where(e=>e.IsProtected));
    }
}
}
