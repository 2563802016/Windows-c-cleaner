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
