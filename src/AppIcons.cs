using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CleanC {
// Scan-local cache. Only read registered resources, never run an app or its uninstall command.
internal sealed class AppIcons {
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    readonly Dictionary<string,string> sources = new Dictionary<string,string>(CI);
    readonly Dictionary<string,string> apps = new Dictionary<string,string>(CI);
    readonly Dictionary<string,ImageSource> cache = new Dictionary<string,ImageSource>(CI);
    readonly Dictionary<string,ImageSource> locations = new Dictionary<string,ImageSource>(CI);
    readonly HashSet<string> fixedDrives = new HashSet<string>(CI);

    [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
    static extern uint ExtractIconEx(string path, int index, out IntPtr large, IntPtr small, uint count);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
    static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr id, uint mask, IntPtr attrs);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct ShellInfo {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=80)] public string Type;
    }
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(IntPtr id, uint attrs, out ShellInfo info, uint size, uint flags);

    [DllImport("shell32.dll",CharSet=CharSet.Unicode,EntryPoint="SHGetFileInfoW",ExactSpelling=true)]
    static extern IntPtr ShellFile(string path,uint attrs,out ShellInfo info,uint size,uint flags);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct StockIcon {
        public uint Size;
        public IntPtr Icon;
        public int Index,Resource;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Path;
    }
    [DllImport("shell32.dll")]
    static extern int SHGetStockIconInfo(int id,uint flags,ref StockIcon info);
    // Shell icons are shared by category or extension. USEFILEATTRIBUTES avoids
    // opening the original file, including offline files and shortcuts.
    readonly Dictionary<string,ImageSource> shellCache=new Dictionary<string,ImageSource>(CI);
    static readonly ImageSource Win11Logo=CreateWindowsLogo();
    static ImageSource CreateWindowsLogo(){
        var grad=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,1)};
        grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x54,0xCE,0xFF),0.0));
        grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x1A,0x96,0xEE),0.5));
        grad.GradientStops.Add(new GradientStop(Color.FromRgb(0x00,0x56,0xB8),1.0));
        grad.Freeze();
        var panes=new GeometryGroup();
        panes.Children.Add(new RectangleGeometry(new Rect(1.5,1.5,9.75,9.75),0.45,0.45));
        panes.Children.Add(new RectangleGeometry(new Rect(12.75,1.5,9.75,9.75),0.45,0.45));
        panes.Children.Add(new RectangleGeometry(new Rect(1.5,12.75,9.75,9.75),0.45,0.45));
        panes.Children.Add(new RectangleGeometry(new Rect(12.75,12.75,9.75,9.75),0.45,0.45));
        panes.Freeze();
        var bg=new RectangleGeometry(new Rect(0,0,24,24));
        bg.Freeze();
        var group=new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent,null,bg));
        group.Children.Add(new GeometryDrawing(grad,null,panes));
        group.Freeze();
        var img=new DrawingImage(group);
        img.Freeze();
        return img;
    }
    ImageSource WindowsIcon(){return Win11Logo;}
    internal ImageSource ShellIcon(Entry item){
        string ext=item.Folder?"":Path.GetExtension(item.Name);
        if(ext.Length>24||ext.IndexOfAny(Path.GetInvalidFileNameChars())>=0)ext="";
        string key=item.WindowsGroup??(item.Folder?"<dir>":ext);
        ImageSource image;
        if(shellCache.TryGetValue(key,out image))return image;
        IntPtr h=IntPtr.Zero;
        try{
            if(item.WindowsItem){
                int stock;
                switch(item.WindowsGroup){
                    case "应用缓存":stock=3;break;
                    case "Edge 版本":
                        var edge=Lookup("Microsoft Edge");
                        if(edge!=null)return shellCache[key]=edge;
                        stock=2;break;
                    case "Windows Defender":stock=77;break;
                    case "Windows 更新与交付优化":stock=79;break;
                    case "安装与系统组件":stock=2;break;
                    case "设备驱动":stock=8;break;
                    case "日志与错误报告":stock=83;break;
                    default:stock=22;break;
                }
                var si=new StockIcon{Size=(uint)Marshal.SizeOf(typeof(StockIcon))};
                if(SHGetStockIconInfo(stock,0x100,ref si)==0)h=si.Icon;
            }
            if(h==IntPtr.Zero){
                ShellInfo info;
                if(ShellFile("item"+ext,item.Folder?16u:128u,out info,(uint)Marshal.SizeOf(typeof(ShellInfo)),0x110)!=IntPtr.Zero)h=info.Icon;
            }
            if(h==IntPtr.Zero)return null;
            var bitmap=Imaging.CreateBitmapSourceFromHIcon(h,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            if(shellCache.Count<512)shellCache[key]=bitmap;
            return bitmap;
        }catch{return null;}
        finally{if(h!=IntPtr.Zero)DestroyIcon(h);}
    }

    static string Key(string value) {
        return Regex.Replace(value ?? "", @"[\s._\-]+", "").ToLowerInvariant();
    }

    static void Release(object obj) {
        if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }

    // AppsFolder also includes packaged apps that don't expose a normal executable icon.
    void ReadApps() {
        dynamic shell = null, folder = null, items = null;
        try {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            folder = shell.NameSpace("shell:AppsFolder");
            items = folder.Items();
            int count = items.Count;
            for (int i=0; i<count; i++) {
                dynamic item = null;
                try {
                    item = items.Item(i);
                    string name = item.Name, id = item.Path;
                    if (string.IsNullOrEmpty(id)) continue;
                    if (Regex.IsMatch(id, @"^[A-Za-z]:\\.+\.exe$", RegexOptions.IgnoreCase)) {
                        apps[Key(name)] = id;
                        string exeKey = Key(Path.GetFileNameWithoutExtension(id));
                        if (exeKey.Length >= 3 && !apps.ContainsKey(exeKey) && !Regex.IsMatch(exeKey,@"^(?:setup|update|launcher|app|main|client|uninstall)$"))
                            apps[exeKey] = id;
                    } else if (Regex.IsMatch(id, @"^[\w.{}!\-]+$")) {
                        apps[Key(name)] = "app:" + id;
                        if (id.Contains("!")) {
                            string family = id.Split('!')[0];
                            apps[Key(family)] = "app:" + id;
                            apps[Key(family.Split('_')[0])] = "app:" + id;
                        }
                    }
                } catch (Exception) { /* Stale shortcut. */ }
                finally { Release((object)item); }
            }
        } finally { Release((object)items); Release((object)folder); Release((object)shell); }
    }

    ImageSource ReadIcon(string value) {
        if (string.IsNullOrWhiteSpace(value)) return null;
        ImageSource image;
        if (cache.TryGetValue(value, out image)) return image;
        cache[value] = null;
        IntPtr icon = IntPtr.Zero, pidl = IntPtr.Zero;
        try {
            if (value.StartsWith("app:", StringComparison.Ordinal)) {
                if (SHParseDisplayName(@"shell:AppsFolder\" + value.Substring(4), IntPtr.Zero, out pidl, 0, IntPtr.Zero) != 0) return null;
                ShellInfo info;
                if (SHGetFileInfo(pidl, 0, out info, (uint)Marshal.SizeOf(typeof(ShellInfo)), 0x108) == IntPtr.Zero) return null;
                icon = info.Icon;
            } else {
                string raw = Environment.ExpandEnvironmentVariables(value.Trim()).Replace('/','\\');
                var match = Regex.Match(raw, "^\"?([A-Za-z]:\\\\[^\":]+\\.(?:exe|ico|dll))\"?\\s*(?:,\\s*(-?\\d+))?$", RegexOptions.IgnoreCase);
                if (!match.Success) return null;
                string file = match.Groups[1].Value;
                if (!fixedDrives.Contains(Path.GetPathRoot(file)) || !File.Exists(file)) return null;
                int index;
                int.TryParse(match.Groups[2].Value, out index);
                if (index == -1) index = 0;
                ExtractIconEx(file, index, out icon, IntPtr.Zero, 1);
                if (icon == IntPtr.Zero && index != 0) ExtractIconEx(file, 0, out icon, IntPtr.Zero, 1);
            }
            if (icon == IntPtr.Zero) return null;
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return cache[value] = bitmap;
        } catch (Exception) { return null; }
        finally {
            if (icon != IntPtr.Zero) DestroyIcon(icon);
            if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
        }
    }

    ImageSource Lookup(string name) {
        string key = Key(name);
        string source;
        ImageSource icon = null;
        if (sources.TryGetValue(key, out source)) icon = ReadIcon(source);
        if (icon == null && apps.TryGetValue(key, out source)) icon = ReadIcon(source);
        return icon;
    }

    ImageSource Resolve(Scanner scan, Entry entry, int page) {
        string name = entry.Name;
        if (page == 0) {
            if (entry.Rule==null || string.IsNullOrEmpty(entry.Rule.Owner))return null;
            name = entry.Rule.Owner;
            if (string.Equals(name,"Windows",StringComparison.OrdinalIgnoreCase))return WindowsIcon();
        }
        if (entry.Type == "商店应用") {
            string package = Path.GetFileName(entry.Path).Split('_')[0];
            return Lookup(package) ?? Lookup(name);
        }
        if (page == 2 && entry.Path.IndexOf(@"\Local\Packages\",StringComparison.OrdinalIgnoreCase)>=0)
            return Lookup(name) ?? Lookup(name.Split('_')[0]);
        if (page == 3) {
            var exe = entry.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? ReadIcon(entry.Path) : null;
            if (exe != null) return exe;
            for (var dir = Path.GetDirectoryName(entry.Path); dir != null; dir = Path.GetDirectoryName(dir)) {
                ImageSource owner;
                if (locations.TryGetValue(dir, out owner)) return owner;
            }
            return null;
        }
        var display = scan.OwnerName(name);
        var image = display==null ? Lookup(name) : Lookup(display) ?? Lookup(name);
        if (image == null && entry.Installed && entry.Folder) {
            foreach (var file in scan.Index.FilesIn(entry.Path).Where(f=>f.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)).Take(32).Select(f=>f.Full)) {
                if (Key(Path.GetFileNameWithoutExtension(file)) == Key(name)) return ReadIcon(file);
            }
        }
        return image;
    }

    public void ApplyToBrowser(IEnumerable<Entry> items) {
        foreach (var item in items) {
            ImageSource image;
            if (!item.WindowsItem && locations.TryGetValue(item.Path, out image)) item.AppIcon = image;
            else if(item.AppIcon==null)item.AppIcon=ShellIcon(item);
        }
    }

    // Resolve cleanup rows first, without waiting for AppsFolder or large files.
    public Dictionary<Entry,ImageSource> CleanupIcons(Scanner scan,CancellationToken token) {
        var images=new Dictionary<Entry,ImageSource>();
        try { Index(scan); }
        catch (Exception) { /* Icon discovery must not interrupt the disk scan. */ }
        foreach(var row in scan.AppLocations.Concat(scan.Optional).Concat(scan.Recommended).Distinct()){
            token.ThrowIfCancellationRequested();
            string owner=row.OwnerLabel;
            var image=owner=="Windows"?WindowsIcon():Lookup(scan.OwnerName(owner)??owner)??Lookup(owner);
            if(image!=null)images[row]=image;
        }
        return images;
    }

    public Dictionary<Entry,ImageSource> Populate(Scanner scan, CancellationToken token) {
        var images=new Dictionary<Entry,ImageSource>();
        try { ReadApps(); } catch (Exception) { /* Shell unavailable: keep file icons. */ }
        for (int page=0; page<=3; page++) {
            foreach (Entry entry in scan.Pages[page].ToArray()) {
                token.ThrowIfCancellationRequested();
                try {
                    var image=Resolve(scan,entry,page);
                    if(image!=null)images[entry]=locations[entry.Path]=image;
                } catch (Exception) { /* Keep the fallback icon. */ }
            }
        }
        foreach(var group in scan.Groups){
            token.ThrowIfCancellationRequested();
            var image=group.Parts.Where(images.ContainsKey).Select(e=>images[e]).FirstOrDefault() ?? Lookup(group.Name.Split('·')[0].Trim());
            if(image==null)continue;
            images[group]=image;
            foreach(var item in group.Sources)images[item]=image;
        }
        foreach(var row in scan.AppLocations.Concat(scan.Optional).Concat(scan.Recommended)){
            ImageSource image;
            if(row.OwnerLabel=="Windows")continue;
            if(row.Sources.Count==0||!images.TryGetValue(row.Sources[0],out image))image=Lookup(row.OwnerLabel);
            if(image!=null)images[row]=image;
        }
        sources.Clear();
        apps.Clear();
        cache.Clear();
        return images;
    }

    void Index(Scanner scan) {
        foreach (var drive in DriveInfo.GetDrives()) {
            try { if (drive.DriveType == DriveType.Fixed) fixedDrives.Add(drive.Name); } catch (IOException) {}
        }
        foreach (var pair in scan.RegisteredIcons) {
            sources[Key(pair.Key)] = pair.Value;
            string baseName = Regex.Replace(pair.Key, @"\s+(?:\(?\d+\..*|版本.*)$", "");
            if (!sources.ContainsKey(Key(baseName))) sources[Key(baseName)] = pair.Value;
        }
    }
}
}
