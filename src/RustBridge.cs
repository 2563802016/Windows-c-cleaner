using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Reflection;
using Microsoft.Win32.SafeHandles;

namespace CleanC {
internal sealed class Snapshot:SafeHandleZeroOrMinusOneIsInvalid {
    internal Snapshot(IntPtr p):base(true){SetHandle(p);}
    protected override bool ReleaseHandle(){Native.Free(handle);return true;}
}

internal static class Native {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr LoadLibraryEx(string path,IntPtr file,uint flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
    static extern IntPtr GetProcAddress(IntPtr module,string name);
    internal delegate int Emit(IntPtr data,int size);
    internal delegate int ReportFn([MarshalAs(UnmanagedType.LPWStr)]string path,UIntPtr length,int log,Emit next);
    internal delegate int RelatedFn(Snapshot snapshot,[MarshalAs(UnmanagedType.LPWStr)]string request,UIntPtr length,Emit receive);
    internal delegate int PresentFn(int registry,[MarshalAs(UnmanagedType.LPWStr)]string request,UIntPtr length);
    internal delegate int UninstallFn(Snapshot snapshot,int id,Emit receive);
    internal delegate int Tick(int count);
    internal delegate IntPtr ScanFn(Tick progress,Emit receive);
    internal delegate void FreeFn(IntPtr snapshot);
    internal delegate void VisitFn(Snapshot snapshot,int id);
    internal delegate int RemoveFn(Snapshot snapshot,int id,byte level);
    internal delegate int ChildrenFn(Snapshot snapshot,UIntPtr dir,int mode,Emit receive);
    internal delegate int FindFn(Snapshot snapshot,UIntPtr dir,[MarshalAs(UnmanagedType.LPWStr)]string text,UIntPtr length,
        int sort,int similar,[Out]int[] output,UIntPtr capacity,IntPtr cancel);
    internal delegate IntPtr NewCancelFn();
    internal delegate void CancelFn(IntPtr cancel);
    internal delegate int FilterFn([MarshalAs(UnmanagedType.LPWStr)]string query,int length,
        [MarshalAs(UnmanagedType.LPWStr)]string data,int chars,int count,[Out]int[] output);
    internal static int[] Filter(string text,List<Entry> items,Func<Entry,string> category){
        var b=new System.Text.StringBuilder();
        foreach(var x in items){
            b.Append(x.Name).Append('\0').Append(x.Path).Append('\0');
            b.Append(x.Advice).Append(' ').Append(x.Type).Append(' ').Append(x.SearchTerms);
            if(category!=null)b.Append(' ').Append(category(x));
            b.Append('\0').Append(x.Size).Append('\0').Append(x.Modified).Append('\0').Append(x.Folder||x.IsLocation?'1':'0').Append('\0');
        }
        var ids=new int[items.Count];
        int n=FilterNative(text,text.Length,b.ToString(),b.Length,items.Count,ids);
        if(n<0)throw new IOException("检索视图失败");
        Array.Resize(ref ids,n);
        return ids;
    }
    static readonly IntPtr module=Load();
    internal static readonly RelatedFn Related=(RelatedFn)Export("cc_related",typeof(RelatedFn));
    internal static readonly PresentFn Present=(PresentFn)Export("cc_present",typeof(PresentFn));
    internal static readonly UninstallFn Uninstall=(UninstallFn)Export("cc_uninstall",typeof(UninstallFn));
    internal static readonly ReportFn Report=(ReportFn)Export("cc_report",typeof(ReportFn));
    internal static readonly ScanFn Scan=(ScanFn)Export("cc_scan",typeof(ScanFn));
    internal static readonly FreeFn Free=(FreeFn)Export("cc_free",typeof(FreeFn));
    internal static readonly VisitFn Visit=(VisitFn)Export("cc_visit",typeof(VisitFn));
    internal static readonly RemoveFn Remove=(RemoveFn)Export("cc_remove",typeof(RemoveFn));
    internal static readonly ChildrenFn Children=(ChildrenFn)Export("cc_children",typeof(ChildrenFn));
    internal static readonly FindFn Find=(FindFn)Export("cc_find",typeof(FindFn));
    internal static readonly NewCancelFn NewCancel=(NewCancelFn)Export("cc_new_cancel",typeof(NewCancelFn));
    internal static readonly CancelFn Cancel=(CancelFn)Export("cc_cancel",typeof(CancelFn)),FreeCancel=(CancelFn)Export("cc_free_cancel",typeof(CancelFn));
    static readonly FilterFn FilterNative=(FilterFn)Export("cc_filter",typeof(FilterFn));
    static Delegate Export(string name,Type type){
        return Marshal.GetDelegateForFunctionPointer(GetProcAddress(module,name),type);
    }
    // Load only the embedded engine. Keep a read lock across verification and
    // loading, and resolve its Windows imports exclusively from System32.
    static IntPtr Load(){
        using(var bytes=Assembly.GetExecutingAssembly().GetManifestResourceStream("cleanc_engine.dll"))
        using(var sha=SHA256.Create()){
            var hash=sha.ComputeHash(bytes);
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CleanC","Engine");
            Directory.CreateDirectory(dir);
            string path=Path.Combine(dir,BitConverter.ToString(hash).Replace("-","")+".dll");
            if(!File.Exists(path)){
                string tmp=path+"."+Guid.NewGuid().ToString("N");
                try{
                    using(var output=File.Open(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        bytes.Position=0;bytes.CopyTo(output);
                    }
                    try{File.Move(tmp,path);}catch(IOException){if(!File.Exists(path))throw;}
                }finally{if(File.Exists(tmp))File.Delete(tmp);}
            }
            using(var disk=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(!sha.ComputeHash(disk).SequenceEqual(hash))throw new InvalidDataException("Rust 引擎校验失败");
                var module=LoadLibraryEx(path,IntPtr.Zero,0x800);
                if(module==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return module;
            }
        }
    }
}

internal struct FolderStats {
    internal int Files,Directories;
    internal long Bytes,Modified;
    internal string Detail { get {return Files.ToString("N0")+" 个文件  ·  "+Directories.ToString("N0")+" 个子目录";} }
}
internal sealed class FileIndex {
    internal FolderStats[] Totals;
    internal bool TryStats(string path,out FolderStats stats){
        int id;stats=new FolderStats();
        if(Totals==null||!ids.TryGetValue(path,out id))return false;
        stats=Totals[id];return true;
    }
    internal readonly Snapshot Handle;
    readonly string[] dirs;
    readonly Dictionary<string,int> ids;
    readonly IndexedFile[] files;
    internal FileIndex(Snapshot handle,string[] paths,List<IndexedFile> items){
        Handle=handle;dirs=paths;files=items.ToArray();
        ids=new Dictionary<string,int>(dirs.Length,StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<dirs.Length;i++)ids[dirs[i]]=i;
    }
    int[] Children(string folder,int mode){
        int id;if(!ids.TryGetValue(folder,out id))return new int[0];
        int[] result=null;
        if(Native.Children(Handle,(UIntPtr)id,mode,(p,n)=>{
            try{result=new int[n/4];if(n>0)Marshal.Copy(p,result,0,result.Length);return 1;}catch{return 0;}
        })==0)throw new IOException("无法获取目录索引");
        return result;
    }
    public IEnumerable<string> Directories(string folder){return Children(folder,0).Select(i=>dirs[i]);}
    public IEnumerable<IndexedFile> FilesIn(string folder){return Children(folder,1).Select(i=>files[i]).Where(f=>!f.Removed);}
    public IEnumerable<IndexedFile> Below(string folder){return Children(folder,2).Select(i=>files[i]).Where(f=>!f.Removed);}
    // Keep Rust IDs stable for the lifetime of the snapshot.
    internal void Deduct(string path,int count,long bytes){
        int id;
        if(!ids.TryGetValue(path,out id))return;
        Totals[id].Files=Math.Max(0,Totals[id].Files-count);
        Totals[id].Bytes=Math.Max(0,Totals[id].Bytes-bytes);
    }
    internal void Visit(Entry x){
        if(x.FileId>=0)Native.Visit(Handle,x.FileId);
        else if(x.Folder){int d;if(ids.TryGetValue(x.Path,out d))Native.Visit(Handle,files.Length+d);}
    }
    internal sealed class Result{
        internal FileIndex Index;
        internal string Folder,Text;
        internal int Sort;
        internal bool Similar;
        internal List<IndexedFile> Files;
        internal long Bytes;
    }
    internal Result Search(string folder,string text,int sort,bool similar,CancellationToken token){
        token.ThrowIfCancellationRequested();
        int id;
        var result=new Result{Index=this,Folder=folder,Text=text,Sort=sort,Similar=similar,Files=new List<IndexedFile>()};
        if(!ids.TryGetValue(folder,out id))return result;
        var output=new int[files.Length+dirs.Length];
        int n;
        var cancel=Native.NewCancel();
        try{
            using(token.Register(()=>Native.Cancel(cancel))){
                n=Native.Find(Handle,(UIntPtr)id,text,(UIntPtr)text.Length,sort,similar?1:0,output,(UIntPtr)output.Length,cancel);
            }
        }finally{Native.FreeCancel(cancel);}
        token.ThrowIfCancellationRequested();
        if(n<0)throw new IOException("检索失败");
        result.Files.Capacity=n;
        for(int i=0;i<n;i++){
            if((i&2047)==0)token.ThrowIfCancellationRequested();
            int key=output[i];
            if(key>=files.Length){
                string path=dirs[key-files.Length];
                result.Files.Add(new IndexedFile(-1,Scanner.ParentOf(path),Path.GetFileName(path),0,0,0,FileAttributes.Directory,true,0));
            }else{
                var f=files[key];if(f.Removed)continue;
                result.Files.Add(f);result.Bytes+=f.Size;
            }
        }
        return result;
    }
}
}
