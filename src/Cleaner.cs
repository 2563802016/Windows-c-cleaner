using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CleanC {
public static partial class Cleaner {
    [StructLayout(LayoutKind.Sequential)]
    struct FileMeta {
        public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder name, uint size, uint flags);

    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out FileMeta info);

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h, int kind, ref int value, uint size);

    static bool Within(string root, string path) {
        return root.Length > 3 && path.StartsWith(root.TrimEnd('\\') + @"\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool InScope(string path) {
        if (string.IsNullOrEmpty(path) || !path.StartsWith(Scanner.Root, StringComparison.OrdinalIgnoreCase) || path.Length > 255 ||
            path.IndexOf(':', 2) >= 0 || path.Contains("/") || path.Contains(@"..\") ||
            System.Text.RegularExpressions.Regex.IsMatch(path, @"(?i)(?:^|\\)(?:windows|windows\.old|winsxs|system32|syswow64|drivers|driverstore|boot|efi|recovery|installer|system volume information|\$recycle\.bin|windowsapps)(?:\\|$)|\.(?:sys|exe|dll|ini|ocx|scr|efi|com|bat|cmd|ps1|cpl|msi|msu|inf|cat|mui|vxd|lnk|reg|drv|dat|vhdx?|db|sqlite|docx?|xlsx?|pptx?|pdf|zip|7z|jpg|png|mp4|txt)$")) {
            return false;
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (Within(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path) ||
            Within(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), path) ||
            Within(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), path)) {
            return false;
        }
        if (Within(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),path) ||
            Within(Path.Combine(local,"Programs"),path)) return false;
        return Within(local, path) || Within(roaming, path);
    }

    internal static string ReadIssue(string path) {
        // OPEN_EXISTING, all share modes, do not follow a final link. No write/delete access.
        using(var h=CreateFile(path,0x80000000,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero)){
            if(!h.IsInvalid)return null;
            int err=Marshal.GetLastWin32Error();
            if(err==32||err==33)return "文件被占用";
            if(err==5)return "读取权限不足";
            if(err==2||err==3)return "文件已变化";
            return "读取失败 "+err;
        }
    }

    // Only delete the exact file that passed every check, holding an exclusive handle.
    public static bool Remove(Scanner scan, Rule rule, Candidate file) {
        string reason;
        return Remove(scan,rule,file,out reason);
    }
    public static bool Remove(Scanner scan, Rule rule, Candidate file,out string reason) {
        reason="未通过安全复核";
        if (scan == null || rule == null || file == null || string.IsNullOrEmpty(file.Path)) return false;
        Rule valid;
        if (!scan.Rules.TryGetValue(rule.Root, out valid) || !file.Path.StartsWith(Scanner.Root, StringComparison.OrdinalIgnoreCase)) return false;
        if(valid != rule && (!scan.Recent.TryGetValue(rule.Root,out valid) || valid!=rule)) {
            return false;
        }
        if(rule.TempFiles!=null){
            IndexedFile indexed;
            if(!rule.TempFiles.TryGetValue(file.Path,out indexed) || !TempFile(indexed,indexed.Flags))return false;
            return RemoveVerified(file,rule,indexed,out reason);
        }
        if(!InScope(file.Path))return false;
        return RemoveVerified(file,rule,null,out reason);
    }
    static bool RemoveVerified(Candidate file,Rule rule,IndexedFile manual,out string reason) {
        reason="未通过安全复核";
        try {
            if (Path.GetFullPath(file.Path) != file.Path) return false;
            if(manual!=null && SfcIsFileProtected(IntPtr.Zero,file.Path)){reason="Windows 资源保护";return false;}
            for (var parent = Directory.GetParent(file.Path); parent != null; parent = parent.Parent) {
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            }
            using (var h = CreateFile(file.Path, 0x10080, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero)) {
                FileMeta info;
                if(h.IsInvalid){
                    int err=Marshal.GetLastWin32Error();
                    reason=err==32||err==33?"文件被占用":err==5?"权限不足":"打开失败 "+err;
                    return false;
                }
                if(!GetFileInformationByHandle(h,out info))return false;
                if(info.Links!=1){reason="硬链接保护";return false;}
                var final = new StringBuilder(512);
                uint n = GetFinalPathNameByHandle(h, final, 512, 0);
                if (n == 0 || n >= 512 || !string.Equals(final.ToString(), @"\\?\" + file.Path, StringComparison.OrdinalIgnoreCase)) return false;
                long created=((long)info.CreatedHigh<<32)|info.CreatedLow;
                if(rule!=null && rule.TempTree && created>DateTime.UtcNow.AddDays(-rule.Days).ToFileTimeUtc())return false;
                long bytes = ((long)info.SizeHigh << 32) | info.SizeLow;
                long time = ((long)info.WriteHigh << 32) | info.WriteLow;
                if(bytes!=file.Bytes || time!=file.Stamp){reason="扫描后文件已变化";return false;}
                if(manual!=null){
                    if((!ManualFile(manual.Name,(FileAttributes)info.Attributes) && !TempFile(manual,(FileAttributes)info.Attributes)) ||
                        created!=new DateTime(manual.Created,DateTimeKind.Utc).ToFileTimeUtc()){
                        reason="文件属性或创建时间变化";return false;
                    }
                }
                if(rule==null ? manual==null : !rule.Match(file.Path,bytes,time,(FileAttributes)info.Attributes))return false;
                int delete = 1;
                if(SetFileInformationByHandle(h,4,ref delete,4))return true;
                reason="删除失败 "+Marshal.GetLastWin32Error();
                return false;
            }
        } catch (Exception) {
            return false;
        }
    }

    public static void WriteLog(string message) {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message;
        try {
            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            File.AppendAllLines(Path.Combine(appDir, "CleanC.log"), new[] { line }, new UTF8Encoding(true));
        } catch {
            try {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CleanC");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.AppendAllLines(Path.Combine(dir, "CleanC.log"), new[] { line }, new UTF8Encoding(true));
            } catch { }
        }
    }

    static string CsvEscape(string s) {
        if (string.IsNullOrEmpty(s)) return "";
        if ("=+-@\t\r".IndexOf(s[0]) >= 0) s = "\'" + s;
        if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0) {
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        return s;
    }

    public static void ExportCsv(string filePath, IEnumerable<Entry> items) {
        using(var lines = new StreamWriter(filePath, false, new UTF8Encoding(true))) {
        lines.WriteLine("项目名称,分类,处理建议,大小,字节,状态,路径,说明");
        foreach (var item in items) {
            string state = item.CanClean ? (item.Chosen ? "已勾选" : "未勾选") : "受保护/只读";
            lines.WriteLine(string.Join(",", new[] {
                CsvEscape(item.Name),
                CsvEscape(item.Type),
                CsvEscape(item.Advice),
                CsvEscape(item.Display),
                item.Size.ToString(),
                CsvEscape(state),
                CsvEscape(item.Path),
                CsvEscape(item.Note)
            }));
        }
        }
    }
}
}
