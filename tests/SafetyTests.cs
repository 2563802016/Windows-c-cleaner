using System;
using System.IO;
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

    static void Main() {
        var s = new Scanner();
        s.Configure();
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Temp";
        var rule = s.Rules[dir];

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
