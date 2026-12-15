using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace CleanC {
public sealed class InstallRecord {
    public const string Base = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\";
    public string Name,Dir,Description,Id,Target,RegisteredDir;
    public readonly bool NoRemove;
    readonly RegistryHive hive;
    readonly RegistryView view;
    readonly bool msi;
    public InstallRecord(RegistryKey k, RegistryHive h, RegistryView v, string id, string name) {
        NoRemove=Convert.ToString(k.GetValue("NoRemove"))=="1";
        hive=h; view=v; Name=name; Id=id;
        Description=string.Join("  ·  ", new[]{"Publisher","DisplayVersion","InstallDate"}.Select(p=>Convert.ToString(k.GetValue(p))).Where(x=>x.Length>0));
        RegisteredDir=Convert.ToString(k.GetValue("InstallLocation")).Trim(' ','"','\\');
        Target=Convert.ToString(k.GetValue("UninstallString")).Trim();
        Guid product;
        msi=Convert.ToString(k.GetValue("WindowsInstaller"))=="1" && Guid.TryParseExact(id,"B",out product);
    }
    public string KeyPath {get {return hive+" ("+view+")\\"+Base+Id;}}
    public bool? Registered() {
        try {
            using(var h=RegistryKey.OpenBaseKey(hive,view))
            using(var k=h.OpenSubKey(Base+Id)) {
                if(k==null)return false;
                return Convert.ToString(k.GetValue("DisplayName"))==Name && Convert.ToString(k.GetValue("UninstallString")).Trim()==Target ? true : (bool?)null;
            }
        } catch {return null;}
    }
    public ProcessStartInfo StartInfo() {
        if(NoRemove || string.IsNullOrEmpty(Dir) || string.IsNullOrWhiteSpace(Target)) return null;
        if(msi) return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),"/x "+Id){UseShellExecute=true};
        // Keep the registered executable and its arguments separate. Never invoke a command shell.
        var m=Regex.Match(Target,@"^(?:""(?<file>[A-Za-z]:\\[^""\r\n]+?\.exe)""|(?<file>[A-Za-z]:\\[^""\r\n]+?\.exe))(?:\s+(?<args>[^\r\n]*))?$",RegexOptions.IgnoreCase);
        if(!m.Success)return null;
        try {
            string file=m.Groups["file"].Value;
            if(new DriveInfo(Path.GetPathRoot(file)).DriveType!=DriveType.Fixed || Dir.Length<=3)return null;
            string args=m.Groups["args"].Value;
            string exe=Path.GetFileNameWithoutExtension(file);
            bool dedicated=Regex.IsMatch(exe,@"^(?:unins\d*|uninst.*|.*uninstall(?:er)?(?:[ ._-].*)?|.+_software_manager)$",RegexOptions.IgnoreCase);
            bool setup=Regex.IsMatch(exe,@"(?:setup|installer|update)$",RegexOptions.IgnoreCase)
                && Regex.IsMatch(args,@"(?:^|\s)(?:--?|/)(?:uninstall|remove)(?:$|\s|=)",RegexOptions.IgnoreCase);
            if(!dedicated && !setup)return null;
            if(Regex.IsMatch(args,@"[&|<>]|(?:^|\s)(?:--?|/)(?:s|silent|verysilent|quiet|force|purge|delete-profile|delete-data)(?:$|\s|=)",RegexOptions.IgnoreCase))return null;
            if(!file.StartsWith(Dir.TrimEnd('\\')+@"\",StringComparison.OrdinalIgnoreCase) || Path.GetFullPath(file)!=file ||
               !File.Exists(file) || (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0 ||
               file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+@"\",StringComparison.OrdinalIgnoreCase))return null;
            for(var p=Directory.GetParent(file);p!=null;p=p.Parent)if((p.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            return new ProcessStartInfo(file,args){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(file)};
        }catch{return null;}
    }
}

public sealed class IndexedFile {
    public readonly string Parent,Name;
    public readonly long Size,Stamp,Created;
    public readonly FileAttributes Flags;
    public readonly bool SystemArea;
    public string DisplayName {get{return Name;}}
    public string DisplaySize {get{return Entry.Format(Size);}}
    public string Full {get{return Parent.TrimEnd('\\')+"\\"+Name;}}
    public IndexedFile(string dir,FileInfo f,bool system){
        Parent=dir; Created=f.CreationTimeUtc.Ticks; Name=f.Name; Size=f.Length; Stamp=f.LastWriteTimeUtc.Ticks;
        Flags=f.Attributes;
        SystemArea=system || (f.Attributes&FileAttributes.System)!=0;
    }
    public Entry Row() {
        string ext=Name.Contains(".")?Name.Substring(Name.LastIndexOf('.')+1):"";
        string detail="修改时间  "+new DateTime(Stamp,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+"    ·    "+Size.ToString("N0")+" 字节。";
        return new Entry(Name,Full,Size,ext.Length>0&&ext.Length<12?ext.ToUpperInvariant():"文件",detail+(SystemArea?"系统保护范围，仅供查看。":"仅供定位，请核对文件用途。"),9,false){MapOnly=SystemArea};
    }
}

public partial class Scanner {
    public readonly List<IndexedFile> Files=new List<IndexedFile>();
    public readonly List<string> Unread=new List<string>();
    readonly List<FileSystemInfo> HiddenRoots=new List<FileSystemInfo>();
    public readonly List<InstallRecord> Records=new List<InstallRecord>();
    public readonly List<Entry> Review=new List<Entry>();
    public readonly Dictionary<string,long> SystemDirs=new Dictionary<string,long>(CI);
    public bool SystemIndexed;
    public static string ParentOf(string p) {
        if(p.Length<=3)return null;
        return p.Substring(0,Math.Max(3,p.LastIndexOf('\\')));
    }
    // Optional second pass is isolated from deletion rules and normal scan results.
    public void IncludeSystem(CancellationToken token) {
        if(SystemIndexed)return;
        var extra=new List<IndexedFile>();
        var missing=new List<string>();
        var pending=new Stack<FileSystemInfo>(HiddenRoots);
        var sizes=new Dictionary<string,long>(CI);
        while(pending.Count>0) {
            token.ThrowIfCancellationRequested();
            var info=pending.Pop();
            try {
                if((info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0){missing.Add("链接或离线  "+info.FullName);continue;}
                var folder=info as DirectoryInfo;
                if(folder!=null) {
                    sizes[folder.FullName]=0;
                    foreach(var child in folder.EnumerateFileSystemInfos()) {
                        var f=child as FileInfo;
                        if(f!=null && (f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))==0)
                            extra.Add(new IndexedFile(folder.FullName,f,true));
                        else pending.Push(child);
                    }
                } else {
                    var file=(FileInfo)info;
                    extra.Add(new IndexedFile(ParentOf(file.FullName),file,true));
                }
            } catch(Exception e){missing.Add(info.FullName+"  "+e.Message);}
        }
        foreach(var f in extra) {
            long bytes;
            sizes.TryGetValue(f.Parent,out bytes);
            sizes[f.Parent]=bytes+f.Size;
        }
        foreach(string dir in sizes.Keys.ToList()) {
            string p=ParentOf(dir);
            while(p!=null && !sizes.ContainsKey(p)){sizes[p]=0;p=ParentOf(p);}
        }
        foreach(string dir in sizes.Keys.OrderByDescending(x=>x.Length).ToArray()){
            string parent=ParentOf(dir);
            if(parent!=null)sizes[parent]+=sizes[dir];
            SystemDirs[dir]=sizes[dir];
        }
        Files.AddRange(extra);Unread.AddRange(missing);SystemIndexed=true;
    }
    public IEnumerable<Entry> MapChildren(string dir) {
        foreach(string p in Dirs.Keys.Concat(SystemDirs.Keys).Distinct(CI)) {
            if(p.Length<=dir.Length || !p.StartsWith(dir,StringComparison.OrdinalIgnoreCase)||!CI.Equals(ParentOf(p),dir))continue;
            long a,b;
            bool normal=Dirs.TryGetValue(p,out a);
            SystemDirs.TryGetValue(p,out b);
            yield return new Entry(p.Substring(p.LastIndexOf('\\')+1),p,a+b,"文件夹","双击进入下一级。地图仅供查看。",5){MapOnly=!normal};
        }
        foreach(var f in Files)if(CI.Equals(f.Parent,dir))yield return f.Row();
    }
    public static bool Under(string file,string dir) {
        return !string.IsNullOrEmpty(dir) && (CI.Equals(file,dir)||file.StartsWith(dir.TrimEnd('\\')+@"\",StringComparison.OrdinalIgnoreCase));
    }
    static string Key(string value) {
        return Regex.Replace(Regex.Replace(value??"", @"\s+(?:版本\s*)?\d+\..*$",""),@"[^\p{L}\d]","").ToLowerInvariant();
    }
    public IEnumerable<string> Locations(Entry x) {
        yield return x.Path;
        if(x.CheckPaths!=null)foreach(var old in x.CheckPaths)yield return old;
        if(x.IsReview || x.AuditOnly)yield break;
        string stem=Key(Path.GetFileName(x.Path));
        string name=Key(x.Name);
        foreach(var data in Pages[2]) {
            string label=Key(data.Name);
            if(CI.Equals(OwnerName(data.Name),x.Name) && !CI.Equals(x.Path,data.Path)) {yield return data.Path; continue;}
            if(label.Length>=3 && (label==name || label==stem) && !CI.Equals(data.Path,x.Path))
                yield return data.Path;
        }
        if(x.Type=="商店应用"){
            var parts=Path.GetFileName(x.Path).Split('_');
            if(parts.Length>=2)yield return Local+@"\Packages\"+parts[0]+"_"+parts.Last();
        }
    }
    public IEnumerable<Entry> ReviewFor(Entry x) {
        foreach(string path in Locations(x).Distinct(CI)) {
            long size;
            if(Dirs.TryGetValue(path,out size))
                yield return new Entry(Path.GetFileName(path),path,size,"关联目录","与 "+x.Name+" 的安装路径或数据目录匹配。可能含配置、存档或共享文件，请先核对。",5){IsReview=true};
        }
    }
    // Build an identity index from this scan only. A shared key is never assigned to either owner.
    readonly Dictionary<string,string> owners=new Dictionary<string,string>(CI);
    internal void RememberOwner(string alias, string display) {
        string key=Key(alias);
        if(key.Length<3 || string.IsNullOrWhiteSpace(display) ||
           Regex.IsMatch(key,@"^(?:app|apps|application|bin|client|common|data|default|desktop|download|downloads|game|games|icons?|launcher|local|logs|main|programs|runtime|setup|shared|temp|tools|unins\d*|uninstall.*|update|updater|user|userdata|windows|cache|packages|programfiles.*|system32)$"))return;
        string prior;
        if(!owners.TryGetValue(key,out prior)) owners.Add(key,display);
        else if(!CI.Equals(prior,display)) owners[key]=null;
    }
    internal string OwnerName(string alias) {
        string name;
        return owners.TryGetValue(Key(alias),out name) ? name : null;
    }
    void IndexOwner(InstallRecord reg, string icon) {
        RememberOwner(reg.Name,reg.Name);
        try {
            if(Regex.IsMatch(reg.RegisteredDir,@"^[A-Za-z]:\\"))
                RememberOwner(Path.GetFileName(reg.RegisteredDir),reg.Name);
            string file=(icon??"").Trim().TrimStart('"').Replace('/','\\');
            var match=Regex.Match(file,@"^[A-Za-z]:\\.+?\.exe(?=""|,|$)",RegexOptions.IgnoreCase);
            if(match.Success){
                RememberOwner(Path.GetFileNameWithoutExtension(match.Value),reg.Name);
                RememberOwner(Path.GetFileName(Path.GetDirectoryName(match.Value)),reg.Name);
            }
        } catch(ArgumentException){} catch(IOException){}
    }
    public void BuildReview() {
        var registered=new HashSet<string>(CI);
        foreach(var r in Records) {
            registered.Add(Key(r.Name));
            if(!string.IsNullOrEmpty(r.Dir))registered.Add(Key(Path.GetFileName(r.Dir)));
            string p=r.RegisteredDir;
            if(!p.StartsWith(Root,StringComparison.OrdinalIgnoreCase)||p.Length<6||Dirs.ContainsKey(p)||Hidden(p,true)||
               p.StartsWith(@"C:\Windows\",StringComparison.OrdinalIgnoreCase)||Directory.Exists(p))continue;
            try {
                if(!Dirs.ContainsKey(ParentOf(p)))continue;
                Review.Add(new Entry(r.Name,p,-1,"登记待核对","存在卸载登记，但安装路径未读到。可能已迁移或权限不足。登记位置 "+r.KeyPath,8,false){IsReview=true,Record=r});
            }catch(ArgumentException){}
        }
        foreach(var app in Pages[1])registered.Add(Key(app.Name));
        foreach(var data in Pages[2]){
            string candidate=Key(Regex.Replace(data.Name,"-updater$","",RegexOptions.IgnoreCase));
            if(registered.Contains(candidate)||OwnerName(candidate)!=null||data.Type=="Microsoft"||data.Type=="商店数据"||
               Regex.IsMatch(data.Name,@"^(?:Windows|Temp|Packages|Common|Package Cache|Programs|LocalLow|Cache|AppData|VirtualStore|System)$",RegexOptions.IgnoreCase))continue;
            bool cache=Dirs.ContainsKey(data.Path+@"\Cache") || Dirs.ContainsKey(data.Path+@"\GPUCache") ||
                Dirs.ContainsKey(data.Path+@"\logs") || Dirs.ContainsKey(data.Path+@"\Code Cache");
            if(!cache && !data.Name.EndsWith("-updater",StringComparison.OrdinalIgnoreCase))continue;
            Review.Add(new Entry(data.Name,data.Path,data.Size,"待核对数据","发现缓存、日志或更新目录，没有同名的安装登记。异名软件、便携版及其他盘软件仍可能使用它。不能据此认定已卸载。",6){IsReview=true});
        }
        Review.Sort((a,b)=>b.Size.CompareTo(a.Size));
    }
}
}
