using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Threading;
using CleanC;

// A literal filename oracle on the same scan, plus query-language and delta checks.
class SearchTests {
    static void Check(bool ok,string detail){
        if(!ok)throw new Exception(detail);
    }
    static List<IndexedFile> Reference(Scanner scan,string folder,string q,bool ascending){
        string root=folder.TrimEnd('\\')+@"\";
        const StringComparison ci=StringComparison.OrdinalIgnoreCase;
        var files=scan.Files.ToArray().Where(f=>(root.Length==3 || f.Parent.Equals(folder,ci) || f.Parent.StartsWith(root,ci)) &&
            (q.Length==0 || f.Name.IndexOf(q,ci)>=0));
        return (ascending?files.OrderBy(f=>f.Size):files.OrderByDescending(f=>f.Size)).ToList();
    }
    static void Compare(Scanner scan,string folder,string q,bool ascending){
        var timer=Stopwatch.StartNew();
        var reference=Reference(scan,folder,q,ascending);
        double before=timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        string term=q.Length==0?q:"file: literal:"+q;
        var actual=scan.Index.Search(folder,term,ascending?2:1,false,CancellationToken.None);
        double indexed=timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        var prior=scan.Index.Search(folder,term,ascending?2:1,false,CancellationToken.None);
        double refined=timer.Elapsed.TotalMilliseconds;
        if(!reference.SequenceEqual(actual.Files))Console.WriteLine("DIFF {0} ref={1} got={2} extra={3} missing={4}",q,reference.Count,actual.Files.Count,actual.Files.Except(reference).Count(),reference.Except(actual.Files).Count());
        Check(reference.SequenceEqual(actual.Files) && reference.SequenceEqual(prior.Files) &&
            reference.Sum(f=>f.Size)==actual.Bytes && actual.Bytes==prior.Bytes,"Search mismatch: "+q);
        Console.WriteLine("{0,-20} {1,8} {2,8:F2} {3,8:F2} {4,8:F2}",q,reference.Count,before,indexed,refined);
    }
    static void Main(string[] args){try{Test(args);}catch(Exception ex){Console.WriteLine("FAIL "+ex.Message);Environment.ExitCode=1;}}
    static void Delta(){
        string folder=Path.GetFullPath(Path.Combine("work","Delta-"+Guid.NewGuid().ToString("N")));
        if(!folder.StartsWith(Scanner.Root,StringComparison.OrdinalIgnoreCase)||Directory.Exists(folder))throw new Exception("Test needs a new path on C:");
        Directory.CreateDirectory(folder);
        try{
            string a=Path.Combine(folder,"first"),b=Path.Combine(folder,"second");
            Directory.CreateDirectory(a);
            File.WriteAllBytes(Path.Combine(a,"original.txt"),new byte[121]);
            File.WriteAllBytes(Path.Combine(a,"gone.log"),new byte[90]);
            for(int stage=0;stage<3;stage++){
                using(var scan=new Scanner()){
                    scan.Scan(CancellationToken.None);
                    Console.WriteLine("Delta step {0}: {1} {2}ms",stage,scan.ScanMethod,scan.EngineMilliseconds);
                    var hits=scan.Index.Search(folder,"",1,false,CancellationToken.None);
                    if(stage==0)Check(hits.Files.Count==2&&hits.Bytes==211,"first listing");
                    if(stage==1)Check(hits.Files.Count==2&&hits.Bytes==390&&hits.Files.All(x=>x.Parent==b)
                          &&hits.Files[0].Name=="renamed.txt"&&hits.Files[1].Name=="new.png","rename/delete/resize");
                    if(stage==2)Check(hits.Files.Count==0&&scan.Dirs[folder]==0,"removed folder");
                }
                if(stage==0){
                    Directory.Move(a,b);
                    File.Move(Path.Combine(b,"original.txt"),Path.Combine(b,"renamed.txt"));
                    File.WriteAllBytes(Path.Combine(b,"renamed.txt"),new byte[380]);
                    File.Delete(Path.Combine(b,"gone.log"));
                    File.WriteAllBytes(Path.Combine(b,"new.png"),new byte[10]);
                }else if(stage==1){
                    File.Delete(Path.Combine(b,"renamed.txt"));File.Delete(Path.Combine(b,"new.png"));Directory.Delete(b);
                }
            }
        }finally{
            if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
        }
        Console.WriteLine("PASS create, move, rename, delete, size and folder sums");
    }
    static void Test(string[] args){
        if(args.Contains("--delta")){Delta();return;}
        string csv=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"CleanC-"+Guid.NewGuid().ToString("N")+".csv");
        try {
            var entry=new Entry("=a,b","C:\\sample",123,"示例",new string('x',70000),6);
            Cleaner.ExportCsv(csv,Enumerable.Repeat(entry,3));
            var content=System.IO.File.ReadAllLines(csv);
            Check(content.Length==4 && content.Skip(1).All(line=>line.StartsWith("\"'=a,b\",") && line.EndsWith(entry.Note,StringComparison.Ordinal)),"CSV escaping or batch length");
            Console.WriteLine("PASS native CSV export and oversized records");
        }finally{if(System.IO.File.Exists(csv))System.IO.File.Delete(csv);}
        var scan=new Scanner();
        var sw=Stopwatch.StartNew();
        scan.Scan(CancellationToken.None);
        Console.WriteLine("Scan {0} ms, {1} files, {2} dirs, {3} candidates, peak {4} MiB",
            sw.ElapsedMilliseconds,scan.Files.Count,scan.Dirs.Count,scan.Pages[0].Where(e=>e.CanClean).Sum(e=>e.Rule.Files.Count),
            Process.GetCurrentProcess().PeakWorkingSet64/1048576);
        Check(scan.Files.Where(f=>f.Size>=100L*1024*1024).Select(f=>f.Full).OrderBy(n=>n)
            .SequenceEqual(scan.Pages[3].Select(e=>e.Path).OrderBy(n=>n)),"Large-file flags");
        var eligible=new HashSet<IndexedFile>(scan.Files.Where(f=>f.Level>=2));
        Check(eligible.SetEquals(scan.Pages[0].Where(e=>e.CanClean).SelectMany(e=>e.Rule.Files).Select(f=>f.Source)),"Candidate flags");
        Console.WriteLine("PASS large file and cleanup flags");
        foreach(var app in scan.Pages[1].Where(a=>a.CanUninstall).GroupBy(a=>a.StoreReady).Select(g=>g.First())){
            Check(Scanner.Present(app)==true,"Uninstall registration lookup");
            Check(scan.ProductCaches(app).All(c=>!c.IsProtected),"Protected app cache");
        }
        Console.WriteLine("PASS read-only software checks, {0} entries",scan.Pages[1].Count);
        Console.WriteLine("Method {0}, native {1} ms",scan.ScanMethod,scan.EngineMilliseconds);
        Console.WriteLine("Query                   Hits   Ref ms Index ms Repeat ms");
        foreach(var q in new[]{"","xw","xwechat","cache","nomatchXYZ012","微信","微","a","é",".log","desktop.ini"})
            Compare(scan,Scanner.Root,q,false);
        Compare(scan,Scanner.User,".log",true);
        Compare(scan,Scanner.User,"",true);
        Compare(scan,Scanner.User,"cache",false);
        var logs=scan.Index.Search(Scanner.Root,"*.log size:>0",1,false,CancellationToken.None);
        Check(logs.Files.SequenceEqual(scan.Files.Where(x=>x.Size>0&&x.Name.EndsWith(".log",StringComparison.OrdinalIgnoreCase)).OrderByDescending(x=>x.Size)),"extension+size");
        foreach(var q in new[]{"cache","caches","rprt","bg","baogao","file: ext:pdf","folder:","dm:today","*.log","size:>100mb",@"appdata\cache"}){
            var timer=Stopwatch.StartNew();
            var found=scan.Index.Search(Scanner.Root,q,0,false,CancellationToken.None);
            Console.WriteLine("Ranked {0,-20} {1,8} {2,8:F2} ms",q,found.Files.Count,timer.Elapsed.TotalMilliseconds);
            Check(found.Files.Distinct().Count()==found.Files.Count,"duplicated hits");
        }
        var entries=new List<Entry>{new Entry("微信","C:\\apps\\weixin",300,"应用缓存","",6,true){SearchTerms="WeChat 缓存"},
            new Entry("报告.pdf","C:\\docs\\报告.pdf",400,"PDF","",9,false)};
        Check(Native.Filter("weixin",entries,null).SequenceEqual(new[]{0})&&Native.Filter("WeChat 缓存",entries,null).SequenceEqual(new[]{0})
            &&Native.Filter("bg ext:pdf",entries,null).SequenceEqual(new[]{1}),"view aliases and pinyin");
        Console.WriteLine("PASS query syntax and native row match");
        foreach(string dir in new[]{Scanner.Root,Scanner.User}){
            var old=scan.Dirs.Keys.Where(p=>StringComparer.OrdinalIgnoreCase.Equals(Scanner.ParentOf(p),dir))
                .Concat(scan.Files.Where(f=>StringComparer.OrdinalIgnoreCase.Equals(f.Parent,dir)).Select(f=>f.Full));
            Check(old.SequenceEqual(scan.MapChildren(dir).Select(x=>x.Path)),"Directory lookup mismatch");
        }
        var replacement=new FileIndex(scan.Index.Handle,new string[0],new List<IndexedFile>());
        var detail=scan.InspectFiles(new[]{Scanner.Root,Scanner.User}).ToList();
        Check(detail.Count==scan.Files.Count(f=>!f.SystemArea) && new HashSet<IndexedFile>(detail).SetEquals(scan.Files.Where(f=>!f.SystemArea)),"Repeated or missing details");
        Check(replacement.Search(Scanner.User,"cache",1,false,CancellationToken.None).Files.Count==0,"Stale results");
        try {
            scan.Index.Search(Scanner.Root,"",1,false,new CancellationToken(true));
            throw new Exception("Cancellation ignored");
        }catch(OperationCanceledException){}
        using(var stop=new CancellationTokenSource()){
            stop.CancelAfter(1);
            try{
                scan.Index.Search(Scanner.Root,"folder:",0,false,stop.Token);
                throw new Exception("Active cancellation ignored");
            }catch(OperationCanceledException){}
        }
        FolderStats stats;
        Check(scan.Index.TryStats(Scanner.Root,out stats)&&stats.Files==scan.Files.Count&&stats.Directories==scan.Dirs.Count-1&&stats.Bytes==scan.Files.Sum(f=>f.Size),"whole drive counts");
        Check(scan.Files.Where(f=>f.SystemArea).All(f=>f.Level==0),"System candidates");
        Check(scan.AppLocations.Concat(scan.Optional).Concat(scan.Recommended).All(x=>
            x.CanManual && new HashSet<IndexedFile>(scan.ManualList(x)).SetEquals(x.Evidence)
            && x.Evidence.All(f=>scan.Permits(x,f))),"Individual selection matches displayed files");
        var analyzed=scan.CacheAnalysis.SelectMany(r=>r.Evidence).ToList();
        var report=new HashSet<IndexedFile>(analyzed);
        Check(report.Count==analyzed.Count&&report.SetEquals(scan.Files.Where(f=>f.CacheKind!=null)),"All cache matches displayed exactly once");
        var locations=new HashSet<Entry>(scan.AppLocations);
        Check(scan.CacheAnalysis.All(row=>row.PathSelectable==locations.Contains(row)&&
              row.Evidence.All(f=>row.PathSelectable==(f.Level>0&&!f.SystemArea))),"Shared cache rows and exact permissions");
        Check(scan.CacheAnalysis.Where(x=>x.PathSelectable).All(row=>row.Evidence.All(f=>f.CacheNote!=null&&row.Note.StartsWith(f.CacheNote))),"Consistent per-file advice");
        Console.WriteLine("PASS all {0} cache files exactly once, same notes and permissions",report.Count);
        var review=scan.AppLocations.Where(x=>x.ManualPath).ToList();
        var reviewed=review.SelectMany(x=>scan.ManualList(x)).ToList();
        Check(new HashSet<IndexedFile>(reviewed).SetEquals(scan.Files.Where(f=>f.Level==1)),"Manual scope");
        Check(reviewed.Distinct().Count()==reviewed.Count&&reviewed.All(f=>!f.SystemArea),"Review only once");
        Check(scan.AppLocations.All(x=>x.PathSelectable&&x.Evidence.All(f=>f.Level>0&&!f.SystemArea)),"Only selectable paths");
        Check(scan.Files.Where(f=>f.CacheSelectable).All(f=>f.Level>=1),"Cache scope");
        Console.WriteLine("Cleanup rows {0}, optional {1}, review {2}, reviewed files {3}, Temp files {4}",scan.AppLocations.Count,scan.Optional.Count(x=>!x.ManualPath),review.Count,reviewed.Count,scan.AppLocations.Where(x=>x.Type=="临时文件").Sum(x=>x.SelectableCount));
        Check(scan.Index.Below(Scanner.Root).Distinct().Count()==scan.Files.Count,"System index scope");
        foreach(string path in new[]{@"C:\ProgramData\LGHUB\cache",@"C:\Program Files (x86)\Microsoft\Edge\Application",@"C:\Windows\SoftwareDistribution",@"C:\ProgramData\Package Cache"}){
            if(!scan.Dirs.ContainsKey(path))continue;
            var files=scan.Index.Search(Scanner.Root,"file: "+path,0,false,CancellationToken.None).Files;
            var referenceSet=new HashSet<IndexedFile>(scan.Index.Below(path));
            Check(files.Count==referenceSet.Count&&referenceSet.SetEquals(files),"Full path search "+path);
            if(files.Count==0)continue;
            Console.WriteLine("PASS {0} files {1} {2} denied {3}",path,files.Count,Entry.Format(files.Sum(f=>f.Size)),files.Count(f=>f.Denied));
            var matches=scan.AppLocations.Where(x=>x.Path.Equals(path,StringComparison.OrdinalIgnoreCase)).ToList();
            if(path.Contains("LGHUB")){
                Check(matches.Sum(x=>x.Size)==files.Sum(f=>f.Size)&&matches.SelectMany(x=>x.Evidence).Distinct().Count()==files.Count,"Cache inventory in main list");
            }else if(path.Contains("Package Cache")){
                Check(matches.Count==1&&matches[0].Type=="安装包缓存"&&matches[0].ManualPath&&matches[0].Selection==false,"Package Cache is a review-only installation source");
            }else if(path.Contains("Edge")){
                var old=scan.AppLocations.Where(x=>Scanner.Under(x.Path,path)).ToList();
                Check(old.All(x=>x.Type.EndsWith("旧版")&&x.ManualPath&&x.Selection==false),"Only confirmed obsolete releases");
                Check(files.Where(f=>f.Level>0).All(f=>old.Any(x=>Scanner.Under(f.Full,x.Path))),"Active release excluded");
                Console.WriteLine("Old runtime rows "+old.Count);
            }
        }
        string tempPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"SystemTemp");
        if(scan.Dirs.ContainsKey(tempPath)){
            var tempFiles=scan.Index.Below(tempPath).ToList();
            var tempRows=scan.AppLocations.Where(x=>x.Path.Equals(tempPath,StringComparison.OrdinalIgnoreCase)).ToList();
            Check(tempFiles.All(f=>f.Level==0||f.Level==1),"SystemTemp never recommended");
            Check(new HashSet<IndexedFile>(tempRows.SelectMany(x=>x.Evidence)).SetEquals(tempFiles.Where(f=>f.Level==1)),"SystemTemp coverage");
            Check(tempRows.All(x=>x.ManualPath&&!x.ManualMarked&&x.OwnerLabel=="Windows"),"SystemTemp ownership");
            Check(scan.WindowsAreas.Any(x=>x.Path.Equals(tempPath,StringComparison.OrdinalIgnoreCase)),"SystemTemp map");
            Console.WriteLine("PASS SystemTemp indexed {0}, manual {1}, {2}",tempFiles.Count,tempFiles.Count(f=>f.Level==1),Entry.Format(tempFiles.Sum(f=>f.Size)));
        }
        var oldReleases=scan.AppLocations.Where(x=>x.Type.EndsWith("旧版")).ToList();
        Console.WriteLine("Active versions excluded at cleanup: "+string.Join(", ",scan.ActiveVersions(oldReleases.SelectMany(x=>x.Evidence))));
        Check(oldReleases.All(x=>x.ManualPath&&!x.ManualMarked&&!scan.Recommended.Contains(x)),"Old versions never recommended");
        var system=scan.Index.Search(Scanner.Root,@"windows\system32",0,false,CancellationToken.None);
        Check(system.Files.Any(f=>f.Full.Equals(@"C:\Windows\System32",StringComparison.OrdinalIgnoreCase)),"folder path match");
        Check(scan.WindowsAreas.Count>0&&scan.WindowsAreas.All(row=>!row.PathSelectable&&row.IsProtected),"Windows inventory read only");
        var area=scan.WindowsAreas.First(x=>x.Folder&&scan.Dirs.ContainsKey(x.Path));
        var inside=scan.MapChildren(Scanner.ParentOf(area.Path)).Single(x=>x.Path.Equals(area.Path,StringComparison.OrdinalIgnoreCase));
        Check(inside.WindowsItem&&inside.DirectoryDetail.Contains(area.Name)&&!inside.PathSelectable,"Windows area label on map");
        Console.WriteLine("PASS {0} areas, {1} protected files, {2} unread/links",scan.WindowsAreas.Count,scan.Files.Count(f=>f.SystemArea),scan.Unread.Count);
        var snapshot=scan.Index.Handle;
        scan.Dispose();
        Check(snapshot.IsClosed && scan.Snapshot.IsClosed,"Snapshot not released");
        Console.WriteLine("PASS results, order, bytes, directory lookup, snapshot replacement and cancellation");
    }
}
