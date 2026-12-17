using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace CleanC {
public partial class MainWindowController {
    // Compile alongside the UI so this exercises the actual scheduler and native bridge.
    static void Main(string[] args){
        try{RunBatchTest(int.Parse(args[0]),int.Parse(args[1]));}
        catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}
    }

    static void RunBatchTest(int count,int folders){
        string root=Path.Combine(Path.GetTempPath(),"CleanC-batch-"+Guid.NewGuid().ToString("N"));
        if(!root.StartsWith(Scanner.Root,StringComparison.OrdinalIgnoreCase)||Directory.Exists(root))
            throw new Exception("Test requires a new directory on C:");
        var dirs=Enumerable.Range(0,folders).Select(i=>Path.Combine(root,"cache-"+i)).ToList();
        var paths=new List<string>();
        try{
            foreach(var dir in dirs)Directory.CreateDirectory(dir);
            // Two selected exceptions and one unselected neighbour.
            for(int i=0;i<count+3;i++){
                string path=Path.Combine(dirs[i%folders],"sample-"+i+".tmp");
                using(var file=File.Open(path,FileMode.CreateNew,FileAccess.Write))file.WriteByte(42);
                paths.Add(path);
            }
            using(var scan=new Scanner()){
                scan.Scan(CancellationToken.None);
                var byPath=scan.Index.Below(root).ToDictionary(f=>f.Full,StringComparer.Ordinal);
                var items=paths.Take(count+2).Select(path=>{
                    var file=byPath[path];
                    var row=file.Row();
                    row.Rule=new Rule{Root=file.Parent,Individual=true};
                    return new DeleteItem{File=file,Row=row,Candidate=new Candidate{Source=file,Path=path,Bytes=file.Size}};
                }).ToList();
                var progress=new BatchProgress();
                var removed=new List<IndexedFile>();
                var failures=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                var result=new CleanResult();
                File.WriteAllText(paths[1],"changed after scan");
                using(File.Open(paths[0],FileMode.Open,FileAccess.Read,FileShare.None)){
                    var timer=Stopwatch.StartNew();
                    DeleteFiles(scan,items,progress,result,removed,failures);
                    Console.WriteLine("Deleted {0} files across {1} folders in {2} ms, skipped {3}",
                        result.DeletedCount,folders,timer.ElapsedMilliseconds,failures.Count);
                }
                if(result.DeletedCount!=count||result.DeletedBytes!=count||progress.Completed!=items.Count||
                    failures.Count!=2||failures[paths[0]]!="文件被占用"||failures[paths[1]]!="扫描后文件已变化"||
                    !new HashSet<string>(removed.Select(f=>f.Full)).SetEquals(paths.Skip(2).Take(count)))
                    throw new Exception("Wrong progress, failure reasons or deleted files");
                scan.ApplyRemoved(removed);
                var keep=new HashSet<string>{paths[0],paths[1],paths.Last()};
                if(!keep.SetEquals(scan.Index.Below(root).Select(f=>f.Full))||
                    !keep.SetEquals(dirs.SelectMany(dir=>Directory.GetFiles(dir))))
                    throw new Exception("Unexpected remaining files on disk or in index");
                Console.WriteLine("PASS locked, changed and unselected files retained");
            }
        }finally{
            foreach(string path in paths)if(File.Exists(path))File.Delete(path);
            foreach(string dir in dirs)if(Directory.Exists(dir))Directory.Delete(dir);
            if(Directory.Exists(root))Directory.Delete(root);
        }
    }
}
}
