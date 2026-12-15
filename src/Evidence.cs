using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CleanC {
public partial class Scanner {
    // All evidence below is for display only. It never creates a Rule or Candidate.
    readonly Dictionary<string,string> installedAt=new Dictionary<string,string>(CI);
    readonly Dictionary<string,string> portableAt=new Dictionary<string,string>(CI);
    readonly Dictionary<string,string> signals=new Dictionary<string,string>(CI);
    readonly HashSet<string> uncertain=new HashSet<string>(CI);
    readonly HashSet<string> older=new HashSet<string>(CI);
    readonly List<Entry> loose=new List<Entry>();
    public readonly List<Entry> Obstacles=new List<Entry>();
    static readonly Regex VersionName=new Regex(@"^(?:app[-_ ]?|v)?(\d+(?:\.\d+){1,3})$",RegexOptions.IgnoreCase);
    static readonly Regex CacheName=new Regex(@"(?:cache(?:s|d|data|files|store|storage|dir|folder)?(?:$|[ ._-]|\d)|缓存|^临时文件$|^\.?tmp$|[._-](?:tmp|temp|dumps?)$)",RegexOptions.IgnoreCase);
    static readonly Regex LooseName=new Regex(@"\.(cache|tmp|temp|dmp|mdmp|hdmp|crdownload|part|partial)$",RegexOptions.IgnoreCase);
    static readonly Regex LogFolder=new Regex(@"(?:^|[ ._-])(?:x?logs?|log[ _-]?files?|日志|运行日志|诊断日志)(?:[._-]\d+)*$|^(?:app|client|debug|error|trace|crash|diagnostic|runtime|sdk|user|web|network)logs?$|(?-i:[a-z\d]Logs?)$",RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    const string DiagnosticType="诊断日志";
    const string DiagnosticNote="仅匹配诊断日志文件。请先关闭软件，排查故障时建议保留。";
    const string LogSuffix=@"\.(?:xlog|log)(?:[._-]\d+)*(?:\.(?:old|bak|gz|bz2|xz|zst|txt))?$";
    static readonly Regex LogName=new Regex(LogSuffix,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex DatabasePath=new Regex(@"(?:^|\\)(?:[^\\]*(?:leveldb|rocksdb)|indexeddb|session storage|local storage|databases?|db|db_storage|wal|journal|transactions?)(?:\\|$)",RegexOptions.IgnoreCase);
    static readonly Regex DatabaseName=new Regex(@"^(?:\d{6}|(?:ib_)?logfile\d*|(?:.*[._-])?(?:db|sqlite\d*|ldb|wal|journal|binlog|transaction))\.log(?:$|[._-])",RegexOptions.IgnoreCase);
    static readonly Regex PrivateLog=new Regex(@"(?:^|\\)(?:chats?|chat[ _-]?(?:logs?|history)|messages?|msg|attachments?|filestorage|file[ _-]?recv|history|backups?|sessions?|login|credentials|wallet|vault|saved games|savegames?|saves?|存档|聊天记录|聊天日志)(?:\\|$)",RegexOptions.IgnoreCase);
    readonly HashSet<string> databases=new HashSet<string>(CI);
    static readonly Regex HashName=new Regex(@"^[a-f0-9]{16,64}(?:\.\w{1,5})?$",RegexOptions.IgnoreCase);
    static readonly Regex ExeSkip=new Regex(@"^(?:unins|uninst|setup|install|update|crash|helper)",RegexOptions.IgnoreCase);
    static bool Anchor(string p) {
        return !string.IsNullOrEmpty(p) && p.Length>3 && !CI.Equals(p,User) && !programs.Contains(p,CI)
            && !bases.Contains(p,CI) && !CI.Equals(ParentOf(p),User) && !CI.Equals(p,ParentOf(User));
    }
    string OwnerAt(string path) {
        string fallback=null;
        for(string p=path; p!=null; p=ParentOf(p)) {
            string label;
            if(installedAt.TryGetValue(p,out label))return label;
            if(fallback==null && portableAt.TryGetValue(p,out label))fallback=label;
        }
        return fallback;
    }
    sealed class PatternStats {
        public int Data,Hashes;
        public bool Index;
    }
    readonly Dictionary<string,List<string>> appAliases=new Dictionary<string,List<string>>(CI);
    void FindSignals() {
        foreach(var group in Pages[1].Where(e=>e.Installed && e.Type!="程序目录" && Anchor(e.Path) && Dirs.ContainsKey(e.Path)).GroupBy(e=>e.Path,CI)){
            if(group.Select(e=>e.Name).Distinct(CI).Count()==1)installedAt[group.Key]=group.First().Name;
        }
        var stats=new Dictionary<string,PatternStats>(CI);
        var binaries=new Dictionary<string,List<string>>(CI);
        foreach(var f in Files){
            cancel.ThrowIfCancellationRequested();
            string name=f.Name,dir=f.Parent;
            if(name.StartsWith("MANIFEST-",StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ldb",StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".sst",StringComparison.OrdinalIgnoreCase) || CI.Equals(name,"CURRENT"))databases.Add(dir);
            if(f.SystemArea || f.Size==0)continue;
            bool exe=name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase);
            if(exe || name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)){
                // Compare binaries at the same relative location across sibling versions.
                for(string p=dir;p!=null;p=ParentOf(p)){
                    var m=VersionName.Match(Path.GetFileName(p));
                    Version v;
                    if(!m.Success || !Version.TryParse(m.Groups[1].Value,out v))continue;
                    string key=ParentOf(p)+"|"+f.Full.Substring(p.Length);
                    List<string> list;
                    if(!binaries.TryGetValue(key,out list))binaries[key]=list=new List<string>();
                    list.Add(p);
                    break;
                }
                if(exe && !ExeSkip.IsMatch(name) && Anchor(dir)){
                    string baseName=Path.GetFileName(dir);
                    if(CI.Equals(baseName,"bin")){dir=ParentOf(dir);baseName=Path.GetFileName(dir);}
                    if(Anchor(dir) && !Unhelpful.IsMatch(baseName) && !Bucket.IsMatch(baseName)){
                        string stem=Path.GetFileNameWithoutExtension(name);
                        List<string> aliases;
                        if(!appAliases.TryGetValue(dir,out aliases))appAliases[dir]=aliases=new List<string>();
                        aliases.Add(stem);
                        string old;
                        if(!portableAt.TryGetValue(dir,out old))portableAt[dir]=OwnerName(stem)??baseName;
                        else if(!CI.Equals(old,OwnerName(stem)))portableAt[dir]=baseName;
                    }
                }
            }
            bool index=CI.Equals(name,"index")||CI.Equals(name,"index.dat")||CI.Equals(name,"index.db");
            bool data=DataFile.IsMatch(name);
            bool hash=name.Length>=16 && HashName.IsMatch(name);
            if(!index&&!data&&!hash)continue;
            PatternStats s;
            if(!stats.TryGetValue(dir,out s))stats[dir]=s=new PatternStats();
            if(index)s.Index=true;
            if(data)s.Data++;
            if(hash)s.Hashes++;
        }
        var counts=new Dictionary<string,int>(CI);
        foreach(var f in Files){
            PatternStats st;
            if(!stats.TryGetValue(f.Parent,out st) || st.Hashes<16)continue;
            int n;counts.TryGetValue(f.Parent,out n);counts[f.Parent]=n+1;
        }
        foreach(var pair in stats){
            var s=pair.Value;
            if(s.Index && (s.Data>0 || s.Hashes>=4))signals[pair.Key]="索引与缓存数据块";
            else if(s.Data>=8)signals[pair.Key]="成组缓存数据块";
            else if(s.Hashes>=16 && s.Hashes>=counts[pair.Key]*0.9 && OwnerAt(pair.Key)!=null)
            {
                uncertain.Add(pair.Key);
                signals[pair.Key]="大量散列命名文件，也可能是资源或用户数据";
            }
        }
        foreach(var list in binaries.Values.Where(l=>l.Count>1)){
            var ordered=list.OrderByDescending(p=>new Version(VersionName.Match(Path.GetFileName(p)).Groups[1].Value)).ToArray();
            foreach(var p in ordered.Skip(1)){
                older.Add(p);
                signals[p]="存在更高版本的同名程序或组件，可能仍被使用";
            }
        }
    }

    static string LooseType(string name) {
        if(LogName.IsMatch(name))return DiagnosticType;
        var m=LooseName.Match(name);
        if(!m.Success)return null;
        string ext=m.Groups[1].Value.ToLowerInvariant();
        if(ext=="cache")return "应用缓存";
        if(ext=="tmp"||ext=="temp")return "临时文件";
        if(ext.EndsWith("dmp"))return "崩溃转储";
        return "未完成下载";
    }
    bool DatabaseLog(IndexedFile file){
        return databases.Contains(file.Parent) || DatabasePath.IsMatch(file.Parent) || DatabaseName.IsMatch(file.Name);
    }
    bool ProtectedLog(IndexedFile file){
        return DatabaseLog(file) || PrivateLog.IsMatch(file.Parent) || IsPrivateTemp(file.Name);
    }
    void FindLooseFiles(Dictionary<string,Entry> coverage){
        var byDir=new Dictionary<string,Entry>(CI);
        var separated=new HashSet<IndexedFile>();
        foreach(var file in Files){
            cancel.ThrowIfCancellationRequested();
            if(file.SystemArea || file.Size<=0)continue;
            string dir=file.Parent;
            Entry parent;
            if(coverage.TryGetValue(dir,out parent)){
                if(parent.Type==DiagnosticType){
                    if(!LogName.IsMatch(file.Name) || ProtectedLog(file))continue;
                    parent.Size+=file.Size;
                    parent.Evidence.Add(file);
                    continue;
                }
                if(parent.IsProtected || UserTemps.Contains(parent.Path) || !LogName.IsMatch(file.Name))continue;
                // Logs beside cache blocks are distinct manual matches. Never offer them twice.
                parent.Size-=file.Size;
                if(parent.Evidence==null)parent.Evidence=new List<IndexedFile>();
                separated.Add(file);
            }
            string kind=LooseType(file.Name), note=null;
            string signal;
            if(kind!=DiagnosticType && signals.TryGetValue(dir,out signal) && !older.Contains(dir)){
                if(uncertain.Contains(dir)){
                    if(HashName.IsMatch(file.Name)) {kind="待核对数据";note=signal;}
                }else if(CI.Equals(file.Name,"index")||CI.Equals(file.Name,"index.dat")||CI.Equals(file.Name,"index.db")||
                    HashName.IsMatch(file.Name)||DataFile.IsMatch(file.Name)){
                    kind="应用缓存";note=signal;
                }
            }
            if(kind==null)continue;
            // A database journal can contain uncommitted records, even with a .log extension.
            if(kind==DiagnosticType && DatabaseLog(file)){
                kind="数据库日志";
                note="可能含未写入数据库的记录，删除可能导致数据丢失。";
            }
            string key=dir+"|"+kind;
            Entry row;
            if(!byDir.TryGetValue(key,out row)){
                string label=parent==null?AppLabel(dir+@"\_"):parent.OwnerLabel;
                row=new Entry(label,dir,0,kind,note??"只统计匹配文件后缀的项目。可能仍在使用，保留目录中的其他内容。",6){
                    AuditOnly=true, Evidence=new List<IndexedFile>()};
                byDir.Add(key,row);
            }
            row.Size+=file.Size;
            row.Evidence.Add(file);
        }
        foreach(var file in Files){
            Entry parent;
            if(!file.SystemArea && coverage.TryGetValue(file.Parent,out parent) && parent.Evidence!=null &&
               parent.Type!=DiagnosticType && !separated.Contains(file))parent.Evidence.Add(file);
        }
        loose.AddRange(byDir.Values);
        foreach(var f in loose.SelectMany(e=>e.Evidence).OrderByDescending(f=>f.Stamp).Take(160))
            Blocked(f.Full,f.Size);
    }
    internal readonly Dictionary<string,string> PreviousFailures=new Dictionary<string,string>(CI);
    readonly HashSet<string> reported=new HashSet<string>(CI);
    void Issue(string path,long size,string reason){
        if(!reported.Add(path))return;
        Obstacles.Add(new Entry(reason+" · "+Path.GetFileName(path),path,size,"跳过",reason+"。保留原文件，可关闭相关程序后重新扫描。",8,false){IsProtected=true});
    }
    bool Blocked(string path,long bytes) {
        cancel.ThrowIfCancellationRequested();
        string reason=Cleaner.ReadIssue(path);
        if(reason==null)return false;
        Issue(path,bytes,reason);
        return true;
    }
    void CheckCandidates(){
        // Avoid opening every cold cache file. Deletion always rechecks every chosen file.
        var rules=Rules.Values.Concat(Recent.Values).ToList();
        var probes=rules.SelectMany(r=>r.Files).OrderByDescending(f=>f.Stamp).Take(192);
        var blocked=new HashSet<string>(probes.Where(f=>Blocked(f.Path,f.Bytes)).Select(f=>f.Path),CI);
        foreach(var rule in rules)rule.Files.RemoveAll(f=>blocked.Contains(f.Path));
        foreach(var line in Unread){
            int pos=line.IndexOf("    ",StringComparison.Ordinal);
            if(pos>0 && line.StartsWith(Root,StringComparison.OrdinalIgnoreCase))
                Issue(line.Substring(0,pos),-1,"目录未完整读取");
        }
        if(PreviousFailures.Count>0)foreach(var f in Files){
            string reason;
            if(PreviousFailures.TryGetValue(f.Full,out reason))Issue(f.Full,f.Size,"上次跳过 · "+reason);
        }
    }
    string Keywords(Entry row) {
        string extra="";
        for(string p=row.Path;p!=null;p=ParentOf(p)){
            List<string> stems;
            if(appAliases.TryGetValue(p,out stems)) {extra=string.Join(" ",stems);break;}
        }
        string owner=row.OwnerLabel??row.Name;
        var names=DisplayAliases.Where(p=>CI.Equals(p.Value,owner)).Select(p=>p.Key).Concat(new[]{owner});
        string category=row.Type==DiagnosticType?"日志":row.Type=="应用缓存"?"缓存":row.Type;
        string labels=string.Join(" ",names.Select(n=>n+" "+n+category));
        bool includeFiles=row.Evidence!=null && (row.Type==DiagnosticType || loose.Contains(row));
        return row.Type+" "+labels+" "+extra+" "+(includeFiles?string.Join(" ",row.Evidence.Select(f=>f.Name)):"");
    }
}
}
