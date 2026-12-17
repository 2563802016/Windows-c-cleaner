using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace CleanC {
public partial class MainWindowController {
    List<Entry> postRows=new List<Entry>();
    int removalExit;
    void StartRemoval(Entry x){
        if(!ready||cleaning||!x.CanUninstall)return;
        var info=x.Record;
        var roots=scan.ProductRoots(x).Where(path=>path.StartsWith(Scanner.Root,StringComparison.OrdinalIgnoreCase)).ToArray();
        var before=scan.ProductCaches(x);
        var lines=new List<SheetLine>{x.StoreReady?new SheetLine("商店包  "+x.PackageId):new SheetLine("卸载程序  "+info.FileName+" "+info.Arguments,info.FileName)};
        lines.Add(new SheetLine("安装位置  "+x.Path,x.Path));
        lines.Add(new SheetLine("将复查以下 C 盘位置中已索引的文件"));
        lines.AddRange(roots.Select(p=>new SheetLine(p,p)));
        lines.AddRange(before.Select(y=>new SheetLine(y.Display+"   "+y.Path,y.Path)));
        string note=(x.StoreReady?"将移除当前用户的应用和本地应用数据。":"请在原厂向导中完成卸载。向导可能删除软件数据。")+
            "请先保存工作并备份重要资料。结束后自动复查已知缓存，不自动删除残留。";
        if(!ShowListDialog("卸载 "+x.Name,note,lines,true,x.StoreReady?"确认卸载":"打开原厂卸载程序"))return;
        x.CheckPaths=roots;
        ReviewRemoval(x,true);
    }
    async void ReviewRemoval(Entry app,bool uninstall){
        if(!ready||cleaning)return;
        var progress=new BatchProgress{Path=uninstall?"如有卸载向导，请先完成操作。":"正在读取关联目录"};
        System.Windows.Threading.DispatcherTimer pulse;
        var dialog=ProgressSheet((uninstall?"正在卸载 ":"正在复查 ")+app.Name,progress,0,out pulse);
        cleaning=true;
        B("Clean").IsEnabled=false;
        var gone=new List<IndexedFile>();
        var missingRoots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool? present=null;
        try{
            await Task.Run(()=>{
                if(uninstall)removalExit=scan.Uninstall(app);
                progress.Checking=true;
                present=Scanner.Present(app);
                var roots=app.CheckPaths??new string[0];
                progress.Total=roots.Length;
                foreach(string root in roots){
                    progress.Path=root;
                    bool missing=Missing(root);
                    if(missing)missingRoots.Add(root);
                    if(scan.Dirs.ContainsKey(root)){
                        foreach(var file in scan.Index.Below(root)){
                            if(missing||Missing(file.Full))gone.Add(file);
                        }
                    }
                    progress.Completed++;
                }
            });
        }catch(Exception ex){ShowInfoDialog("卸载或复查未完成",ex.Message);return;}
        finally{
            EndProgress(pulse);
            dialog.Close();
            cleaning=false;
            UpdateSelectionSummary();
        }
        lastReview=app;
        if(present==false)scan.Pages[1].Remove(app);
        RefreshAffected(gone);
        FinishReview(app,present,missingRoots);
    }
    void FinishReview(Entry app,bool? present,HashSet<string> missingRoots){
        string status=present==true?"登记仍在，可能取消或尚未完成。":present==false?"原安装登记已移除。":"无法确认卸载状态。";
        if(removalExit!=0)status+=" 返回码 "+removalExit+"。";
        var related=scan.ReviewFor(app).Where(e=>!missingRoots.Contains(e.Path)).ToList();
        var caches=scan.ProductCaches(app);
        postRows=caches.Concat(related.Where(e=>!caches.Any(c=>c.Path==e.Path))).ToList();
        var safe=scan.CleanupFor(caches);
        reviewStatus=app.Name+" · "+status;
        programMode=2;Navigate(1,Scanner.Root);
        string note=reviewStatus+"\n关联缓存及日志 "+caches.Count+" 处，共 "+Entry.Format(caches.Sum(x=>x.Size))+
            "。其中符合清理规则 "+Entry.Format(safe.Sum(x=>x.Size))+"。其他关联目录仅供核对。新增文件可通过「重新扫描」发现。";
        var report=caches.Select(x=>new SheetLine("缓存    "+x.Display+"    "+x.Path,x.Path)).Concat(related.Select(x=>new SheetLine("目录    "+x.Display+"    "+x.Path,x.Path)))
            .Concat(RegistrationHints(app));
        if(ShowListDialog("卸载复查 · "+app.Name,note,report,present==false && removalExit==0 && safe.Count>0,"选择缓存"))
            SelectRemaining(safe);
    }
}
}
