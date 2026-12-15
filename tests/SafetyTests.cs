using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using CleanC;

class SafetyTests {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool CreateHardLink(string link, string existing, IntPtr security);

    static void Check(bool ok, string test) {
        if (!ok) throw new Exception("FAILED: " + test);
        Console.WriteLine("PASS  " + test);
    }

    static void CheckDiagnostics() {
        string id=Guid.NewGuid().ToString("N").Substring(0,10);
        string vendor="Vendor"+id, first="Client"+id, second="聊天"+id;
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),vendor);
        var index=new Scanner();
        index.RememberOwner(first,"匿名客户端");
        if(Directory.Exists(root) || !root.StartsWith(Scanner.Root,StringComparison.OrdinalIgnoreCase))throw new Exception("Invalid test folder");
        var created=new System.Collections.Generic.List<string>();
        try {
        Action<string,int> add=(rel,bytes)=>{
            string path=Path.Combine(root,rel), dir=Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(path,new byte[bytes]);
            created.Add(path);
            index.Files.Add(new IndexedFile(dir,new FileInfo(path),false));
            for(string p=dir;Scanner.Under(p,root);p=Scanner.ParentOf(p)){
                long total; index.Dirs.TryGetValue(p,out total); index.Dirs[p]=total+bytes;
            }
        };
        add(first+@"\profile\Cache\entry.bin",3);
        add(first+@"\profile\Cache\mixed.log",2);
        add(first+@"\profile\Cache\Logs\2026\worker.log.2.gz",5);
        add(first+@"\profile\Cache\Logs\settings.ini",17);
        add(first+@"\profile\Cache\Logs\chat.db",19);
        add(first+@"\profile\Cache\Logs\messages\one.log",23);
        add(first+@"\profile\Cache\Logs\leveldb\000129.log",29);
        add(first+@"\profile\Cache\Logs\engine\MANIFEST-000001",31);
        add(first+@"\profile\Cache\Logs\engine\pending.log",37);
        add(second+@"\account\client_logs\main.XLOG",7);
        add(second+@"\account\client_logs\renderer.log.2026-02-01",11);
        add(second+@"\account\client_logs\current.mmap",41);
        add(second+@"\account\client_logs\000123.log",43);
        add(second+@"\account\client_logs\report.docx.log",47);
        add(second+@"\account\login\credentials.ini",53);
        add(second+@"\account\catalog\profile.db",59);
        add(second+@"\account\misc\trace.xlog",13);
        add(second+@"\account\IndexedDB\000122.log.1",61);
        index.IndexCaches();
        foreach(var rule in index.Rules.Values)index.Pages[0].Add(rule.Row());
        index.BuildGroups();index.IndexManual();
        Check(index.Rules.Count==2 && index.Rules.Values.All(x=>!x.Auto && x.Kind=="诊断日志"),"two unrelated dynamic names, explicit log folders optional only");
        var paths=index.Optional;
        Check(paths.Count==5 && paths.All(e=>e.Selection==false),"no config, message, database or login rows selected");
        Check(paths.Single(e=>e.Matches("匿名客户端日志") && e.Selectable).Parts.Single().Size==5,"nested rotated logs separated from cache");
        Check(paths.Single(e=>e.Matches("mixed.log")).ManualBytes==2,"log alongside cache data counted once");
        Check(paths.Single(e=>e.Matches("匿名客户端缓存")).ManualBytes==3,"parent cache excludes all nested log-folder files");
        var other=paths.Single(e=>e.Matches(second+" 日志") && e.Selectable);
        Check(other.OwnerLabel==second && other.Size==18 && index.ManualList(other).Sum(f=>f.Size)==18,"unregistered sibling has its own identity, only exact files offered");
        Check(paths.Single(e=>e.Matches("trace.xlog")).ManualBytes==13,"loose log under arbitrary path requires confirmation");
        Check(index.AppLocations.Single(e=>e.Type=="数据库日志").Locked,"database journal read-only");
        var r=other.Parts.Single().Rule;
        Check(!r.Match(r.Root+@"\new.log",1,DateTime.UtcNow.AddDays(-1).ToFileTimeUtc(),FileAttributes.Normal),"new log absent from scan cannot pass");
        Check(r.Files.All(f=>r.Match(f.Path,f.Bytes,f.Stamp,FileAttributes.Normal)) &&
            !r.Match(r.Root+@"\current.mmap",41,DateTime.UtcNow.ToFileTimeUtc(),FileAttributes.Normal),"only indexed diagnostic files pass revalidation");
        } finally {
            foreach(var path in created)File.Delete(path);
            foreach(var dir in index.Dirs.Keys.OrderByDescending(x=>x.Length))Directory.Delete(dir);
        }
    }

    static void CheckTempContents(string dir){
        string folder=Path.Combine(dir,"CleanC-Fixture-"+Guid.NewGuid().ToString("N"));
        var index=new Scanner();
        index.Configure();
        string[] names={"fresh.exe","module.dll","chunk.0000000001","noextension","new.log","recent.tmp","busy.bin","new.db","changed.bin"};
        Directory.CreateDirectory(folder);
        try{
            foreach(var name in names){
                string path=Path.Combine(folder,name);
                File.WriteAllText(path,"fixture");
                index.Files.Add(new IndexedFile(folder,new FileInfo(path),false));
            }
            index.IndexTempFiles();
            Rule rest=index.Recent[dir];
            Check(!rest.Auto && rest.Files.Count==names.Length,"full Temp snapshot includes recent files of every type");
            Check(!rest.Match(Path.Combine(folder,"not-scanned.exe"),7,DateTime.UtcNow.ToFileTimeUtc(),FileAttributes.Normal),"new files not in Temp snapshot rejected");
            foreach(var file in rest.Files){
                bool busy=file.Path.EndsWith("busy.bin"), changed=file.Path.EndsWith("changed.bin");
                if(changed)File.AppendAllText(file.Path,"changed");
                using(var held=busy?File.Open(file.Path,FileMode.Open,FileAccess.Read,FileShare.None):null){
                    bool removed=Cleaner.Remove(index,rest,file);
                    Check(removed==(!busy && !changed) && removed!=File.Exists(file.Path),"Temp check "+Path.GetFileName(file.Path));
                }
            }
        } finally {
            foreach(string name in names)File.Delete(Path.Combine(folder,name));
            Directory.Delete(folder);
        }
    }

    static void CheckLogRemoval(string dir){
        // Use the test scratch directory for the actual handle check. AppData
        // writes may be redirected by the package hosting the test process.
        string folder=Path.Combine(dir,"CleanC-LogTest-"+Guid.NewGuid().ToString("N"));
        string logs=Path.Combine(folder,"Logs"), path=Path.Combine(logs,"client.xlog");
        Directory.CreateDirectory(logs);
        try{
            File.WriteAllText(path,"fixture");
            var scan=new Scanner();
            scan.Dirs[logs]=7;
            scan.Files.Add(new IndexedFile(logs,new FileInfo(path),false));
            scan.IndexCaches();
            Rule rule=scan.Rules[logs];
            Check(Cleaner.Remove(scan,rule,rule.Files.Single()) && !File.Exists(path),"verified removal of generated diagnostic log");
        } finally {
            File.Delete(path);Directory.Delete(logs);Directory.Delete(folder);
        }
    }

    static void Main() {
        CheckDiagnostics();
        var s = new Scanner();
        s.Configure();
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Temp";
        var rule = s.Rules[dir];
        CheckTempContents(dir);
        CheckLogRemoval(dir);

        foreach (string path in new[] {
            @"C:\Windows\Temp\file.tmp",
            @"C:\Windows\System32\kernel32.dll",
            @"C:\Program Files\app.tmp",
            @"D:\Temp\demo.tmp",
            dir + @"\test.sys",
            dir + @"\test.dll",
            dir + @"\test.exe",
            dir + @"\test.sqlite",
            dir + @"\..\demo.tmp",
            dir + @"\Boot\demo.tmp",
            dir + @"\test.tmp:stream"
        }) {
            Check(!Cleaner.InScope(path), "reject " + Path.GetFileName(path.Replace(':', '_')));
        }

        string home=@"C:\Profiles\"+Guid.NewGuid().ToString("N")+@"\Data";
        string random="示例应用"+Guid.NewGuid().ToString("N");
        string profile=home+@"\发布者\"+random+@"\User Data\Profile 3\Cache";
        var sample=Scanner.Recognize(profile,home);
        Check(sample!=null && sample.Owner==random && sample.Name.Contains(random),"arbitrary Unicode application and account");
        var old=DateTime.UtcNow.AddDays(-40).ToFileTimeUtc();
        Check(sample.Match(profile+@"\Cache_Data\f_abcdef",66,old,FileAttributes.Normal),"recognized cache format");
        Check(!sample.Match(profile+@"\passport.pdf",66,old,FileAttributes.Normal),"document remains protected");
        Check(Scanner.Recognize(home+@"\Programs\"+random+@"\Cache",home)==null,"install tree never recognized");
        Check(Scanner.Recognize(home+@"\Temp\Cache",home)==null,"temp task tree never recognized");
        Check(Scanner.Recognize(home+@"\Other\Data\Documents\Cache",home)==null,"arbitrary nested data not a cache");
        Check(Scanner.Recognize(home+"-other"+@"\App\Cache",home)==null,"account path boundary");
        Check(Scanner.Recognize(@"D:\Profile\Example\Cache",@"D:\Profile")==null,"redirected profile outside C");
        Check(!Cleaner.InScope(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),random,@"cache\file.tmp")),"no vendor exception in shared data");
        s.RememberOwner(random,"First application");
        Check(s.OwnerName(random)=="First application","owner obtained from local metadata");
        s.RememberOwner(random,"Second application");
        Check(s.OwnerName(random)==null,"ambiguous owner stays unassigned");

        Check(rule.Match(Path.Combine(dir,random,"scratch","part.tmp"),42,old,FileAttributes.Normal),"nested old temp");
        foreach(var rel in new[]{@"workspace\part.tmp",@"session\draft.tmp",@"Savegames\one.tmp",@"backup\data.log","letter.docx.tmp","save.db","binary.exe","photo.png","lesson.txt"})
            Check(!rule.Match(Path.Combine(dir,random,rel),42,old,FileAttributes.Normal),"retain personal or program data "+rel);
        Check(!rule.Match(Path.Combine(dir,random,"item.tmp"),42,DateTime.UtcNow.ToFileTimeUtc(),FileAttributes.Normal),"keep new temporary file");
        var nested=new Scanner();
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),random,"Saved","webcache_4567","Default","Cache","Cache_Data");
        string save=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),random,"PlayerProfiles","Public","Savegames");
        nested.Dirs[folder]=100;
        nested.Dirs[save]=200;
        nested.IndexCaches();nested.BuildGroups();
        Check(nested.Groups.Exists(x=>x.Name==random && x.Size==100),"unknown app in nested folders");
        Check(nested.Groups.Exists(x=>x.IsProtected && !x.Selectable && x.Size==200),"game progress protected");

        // Protected entry must never be cleanable
        var protectedEntry = new Entry("MSI 缓存", @"C:\Windows\Installer", 1024, "系统保护目录", "禁止删除", 8, true) {
            IsProtected = true
        };
        Check(!protectedEntry.CanClean && protectedEntry.Locked && protectedEntry.Advice == "勿动保护", "protected entry locked");
        Check(!Cleaner.Remove(s, protectedEntry.Rule, new Candidate { Path = dir + @"\x.tmp", Bytes = 1, Stamp = 1 }), "null rule rejected");

        foreach (string kind in new[] { "new", "changed", "locked", "system", "readonly", "hardlink", "old" }) {
            string path = Path.Combine(dir, "CleanC-Test-" + Guid.NewGuid().ToString("N") + ".tmp");
            string link = path + ".alt";
            using (var fs = File.Open(path, FileMode.CreateNew, FileAccess.Write)) { fs.WriteByte(42); }
            bool linked = false;
            try {
                if (kind != "new") File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-35));
                if (kind != "new") File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-35));
                var f = new Candidate { Path = path, Bytes = 1, Stamp = File.GetLastWriteTimeUtc(path).ToFileTimeUtc() };
                if (kind == "changed") File.AppendAllText(path, "x");
                if (kind == "system") File.SetAttributes(path, FileAttributes.System);
                if (kind == "readonly") File.SetAttributes(path, FileAttributes.ReadOnly);
                if (kind == "hardlink") { linked = CreateHardLink(link, path, IntPtr.Zero); Check(linked, "test hardlink created"); }
                using (var held = kind == "locked" ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null) {
                    bool removed = Cleaner.Remove(s, rule, f);
                    Check(removed == (kind == "old") && removed != File.Exists(path), "remove:" + kind);
                }
            } finally {
                if (linked && File.Exists(link)) File.Delete(link);
                if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); }
            }
        }

        foreach(string area in new[]{@"C:\Windows\Temp",@"C:\Boot\logs",@"C:\ProgramData\Microsoft\Windows\cache",
             @"C:\Program Files\WindowsApps\x\cache",@"C:\a\Drivers\Cache",@"C:\EFI\temp",@"D:\Apps\Cache",@"C:\Users\Default\cache"})
            Check(!Cleaner.ManualDir(area),"manual scope denies "+area);
        foreach(string name in new[]{"x.sys","x.dll","bootmgr","x.exe","a.inf","x.efi","x.tmp:payload"})
            Check(!Cleaner.ManualFile(name,FileAttributes.Normal),"manual denies "+name);
        foreach(string kind in new[]{"ok","protected","different","new","changed","replaced","locked","readonly","system","linked"}){
            string path=Path.Combine(dir,"CleanC-Manual-"+Guid.NewGuid().ToString("N")+".tmp");
            string alt=path+".alt";
            File.WriteAllText(path,"sample");
            try{
                var row=new Entry("sample",dir,6,"test","test",6){AuditOnly=true,IsProtected=kind=="protected"};
                var index=new Scanner();
                var f=new IndexedFile(dir,new FileInfo(path),false);
                index.Files.Add(f); index.CacheAudit.Add(row);index.IndexManual();
                if(kind=="different")row=new Entry("sample",dir,6,"test","test",6){AuditOnly=true};
                if(kind=="new")f=new IndexedFile(dir,new FileInfo(path),false);
                if(kind=="changed")File.AppendAllText(path,"x");
                if(kind=="replaced"){
                    File.Delete(path);File.WriteAllText(path,"sample");
                    File.SetLastWriteTimeUtc(path,new DateTime(f.Stamp,DateTimeKind.Utc));
                    File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-90));
                }
                if(kind=="readonly")File.SetAttributes(path,FileAttributes.ReadOnly);
                if(kind=="system")File.SetAttributes(path,FileAttributes.System);
                if(kind=="linked")Check(CreateHardLink(alt,path,IntPtr.Zero),"manual hardlink created");
                using(var held=kind=="locked"?File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None):null){
                    string why;
                    bool removed=Cleaner.RemoveManual(index,row,f,out why);
                    Check(removed==(kind=="ok") && removed!=File.Exists(path),"manual:"+kind+" "+(removed?"deleted":why));
                }
            }finally{
                if(File.Exists(alt))File.Delete(alt);
                if(File.Exists(path)){File.SetAttributes(path,FileAttributes.Normal);File.Delete(path);}
            }
        }

        // CSV Export test with UTF-8 BOM and comma escaping
        string csvPath = Path.Combine(dir, "CleanC-CsvTest-" + Guid.NewGuid().ToString("N") + ".csv");
        try {
            var testEntry = new Entry("测试,项目", dir, 2048, "临时文件", "包含\"引号\"的说明", 0, false);
            Cleaner.ExportCsv(csvPath, new[] { testEntry });
            byte[] raw = File.ReadAllBytes(csvPath);
            Check(raw.Length > 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, "csv utf8 bom");
            string csvText = File.ReadAllText(csvPath, Encoding.UTF8);
            Check(csvText.Contains("\"测试,项目\"") && csvText.Contains("\"包含\"\"引号\"\"的说明\""), "csv escaping");
        } finally {
            if (File.Exists(csvPath)) File.Delete(csvPath);
        }

        Console.WriteLine("ALL SAFETY TESTS PASSED");
    }
}
