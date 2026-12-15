using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CleanC {
public partial class Scanner {
    // Keep an immutable association between the actual scan result and exact files.
    // A name, a folder passed by a dialog or a new file under that folder grants no access.
    readonly Dictionary<Entry,HashSet<IndexedFile>> manualFiles=new Dictionary<Entry,HashSet<IndexedFile>>();
    public readonly List<Entry> Optional=new List<Entry>();
    internal void IndexManual(){
        var byDir=new Dictionary<string,Entry>(CI);
        var allowed=new Dictionary<string,bool>(CI);
        foreach(var row in CacheAudit){
            if(!row.AuditOnly || row.IsProtected || row.Type=="数据库日志")continue;
            if(row.Evidence==null)byDir[row.Path]=row;
            else foreach(var f in row.Evidence)Offer(row,f,allowed);
        }
        foreach(var dir in Dirs.Keys.OrderBy(p=>p.Length)){
            Entry parent;
            var up=ParentOf(dir);
            if(up!=null && !byDir.ContainsKey(dir) && byDir.TryGetValue(up,out parent))byDir.Add(dir,parent);
        }
        foreach(var file in Files){
            Entry row;
            if(byDir.TryGetValue(file.Parent,out row))Offer(row,file,allowed);
        }
        // The optional view must account for source directories, including unknown formats.
        var represented=new HashSet<Entry>();
        foreach(var source in CacheAudit.Where(e=>!e.IsProtected)){
            var parts=source.Parts.Where(e=>!e.Rule.Auto).ToList();
            foreach(var e in parts)represented.Add(e);
            if(source.Parts.Count==0){
                if(source.CanManual)Optional.Add(source);
                continue;
            }
            if(parts.Count==0 && source.ManualCount<=source.Parts.Sum(e=>e.Rule.Files.Count))continue;
            var option=new Entry(source.Name,source.Path,source.Size,source.Type,source.Note,6,false){
                Sources=new List<Entry>{source},Parts=parts,AuditOnly=true,SearchTerms=source.SearchTerms,ManualCount=source.ManualCount
            };
            if(source.CanManual)manualFiles[option]=manualFiles[source];
            Optional.Add(option);
        }
        Optional.AddRange(Pages[0].Where(e=>e.CanClean && !e.Rule.Auto && !represented.Contains(e)));
        foreach(var group in Groups){
            if(!group.AuditOnly || group.IsProtected)continue;
            foreach(var source in group.Sources){
                HashSet<IndexedFile> files;
                if(!manualFiles.TryGetValue(source,out files))continue;
                foreach(var file in files)Register(group,file);
            }
        }
    }
    void Offer(Entry row,IndexedFile file,Dictionary<string,bool> allowed){
        if(file.SystemArea || !Cleaner.ManualFile(file.Name,file.Flags))return;
        bool ok;
        if(!allowed.TryGetValue(file.Parent,out ok))
            allowed[file.Parent]=ok=Cleaner.ManualDir(file.Parent);
        if(ok && file.Full.Length<=255)Register(row,file);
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

public static partial class Cleaner {
    [DllImport("sfc.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool SfcIsFileProtected(IntPtr unused,string path);

    const FileAttributes ManualBlock=FileAttributes.System|FileAttributes.ReadOnly|FileAttributes.Directory|
        FileAttributes.Offline|FileAttributes.ReparsePoint|FileAttributes.Encrypted|FileAttributes.Device;
    static readonly Regex NoFolder=new Regex(
        @"(?:^|\\)(?:windows(?:\.old)?|system32|syswow64|winsxs|drivers?|driverstore|boot|efi|recovery|installer|config\.msi|system volume information|windowsapps|systemapps|windows defender|microsoft defender|package cache|microsoft shared|common files|systemresources|servicing|catroot2?|cryptneturlcache|ngc|protect|credentials|vault|history|[^\\]*leveldb|indexeddb|session storage|local storage|saves?|savegames?|saved games|游戏存档|存档|\$[^\\]*)(?:\\|$)|\\Microsoft\\(?:Windows[^\\]*|Crypto|SystemCertificates|Protect|Network|Boot|Provisioning|AppRepository)(?:\\|$)|\\Packages\\(?:MicrosoftWindows\.|MicrosoftCorporationII\.|Microsoft\.(?:WinAppRuntime|Windows|SecHealthUI|AAD|VCLibs|NET\.|UI\.Xaml))",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex NoFile=new Regex(
        @"^(?:ntuser\..*|usrclass\.dat.*|desktop\.ini|bootmgr|bootnxt|bcd(?:\..*)?|ntldr|pagefile\.sys|hiberfil\.sys|swapfile\.sys)$|\.(?:sys|exe|dll|ocx|drv|com|bat|cmd|ps1|cpl|msi|msp|msu|inf|cat|mui|vxd|efi|scr|reg|hiv|vhdx?|wim|esd|ax|tsp|pyd|node|manifest|lnk|url|vbs|js|wsf|sdi|rom|firmware)$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static bool ManualDir(string dir){
        if(string.IsNullOrEmpty(dir) || dir.Length<=3 || dir.Length>253 ||
            !dir.StartsWith(Scanner.Root,StringComparison.OrdinalIgnoreCase) || dir.IndexOf(':',2)>=0 ||
            dir.Contains("/") || NoFolder.IsMatch(dir))return false;
        if(Scanner.Under(dir,Environment.GetFolderPath(Environment.SpecialFolder.Windows)))return false;
        string profiles=Scanner.ParentOf(Scanner.User);
        if(profiles!=null && profiles.Length>3 && Scanner.Under(dir,profiles) && !Scanner.Under(dir,Scanner.User))return false;
        foreach(var part in dir.Substring(3).Split('\\'))
            if(part.Length==0 || part.EndsWith(".") || part.EndsWith(" "))return false;
        return true;
    }
    internal static bool ManualFile(string name,FileAttributes flags){
        return !string.IsNullOrEmpty(name) && (flags&ManualBlock)==0 &&
            name.IndexOfAny(new[]{':','/','\\'})<0 && !name.EndsWith(".") && !name.EndsWith(" ") && !NoFile.IsMatch(name);
    }
    internal static bool RemoveManual(Scanner scan,Entry row,IndexedFile file,out string reason){
        reason="受保护或不在当前清单中";
        if(scan==null || file==null || !scan.Permits(row,file) || file.SystemArea ||
           !ManualDir(file.Parent) || !ManualFile(file.Name,file.Flags) || file.Full.Length>255)return false;
        var target=new Candidate { Path=file.Full,Bytes=file.Size,Stamp=new DateTime(file.Stamp,DateTimeKind.Utc).ToFileTimeUtc() };
        return RemoveVerified(target,null,file,out reason);
    }
}
}
