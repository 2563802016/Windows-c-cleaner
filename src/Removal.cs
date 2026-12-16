using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace CleanC {
public partial class MainWindowController {
    List<Entry> postRows=new List<Entry>();
    int removalExit;
    async void StartRemoval(Entry x){
        if(!ready||!x.CanUninstall)return;
        var info=x.Record;
        var roots=scan.ProductRoots(x).Where(path=>path.StartsWith(Scanner.Root,StringComparison.OrdinalIgnoreCase)).ToArray();
        var before=scan.ProductCaches(x);
        var lines=new List<string>{x.StoreReady?"商店包  "+x.PackageId:"卸载程序  "+info.FileName+" "+info.Arguments};
        lines.Add("安装位置  "+x.Path);
        lines.Add("将复查以下 C 盘位置及新出现的同名缓存");
        lines.AddRange(roots);lines.AddRange(before.Select(y=>y.Display+"   "+y.Path));
        string note=(x.StoreReady?"将移除当前用户的应用和本地应用数据。":"请在原厂向导中完成卸载。向导可能删除软件数据。")+
            "请先保存工作并备份重要资料。结束后自动查找缓存，不自动删除残留。";
        if(!ShowListDialog("卸载 "+x.Name,note,lines,true,x.StoreReady?"确认卸载":"打开原厂卸载程序"))return;
        x.CheckPaths=roots;
        cleaning=true;Lock(true);B("Refresh").IsEnabled=false;
        T("EmptyTitle").Text="正在卸载 "+x.Name;
        T("EmptyHint").Text="如有卸载向导，请先完成操作。随后自动复查 C 盘。";
        try{
            removalExit=await Task.Run(()=>scan.Uninstall(x));
            pendingReview=x;
        }catch(Exception ex){ShowInfoDialog("卸载未完成",ex.Message);}
        finally{cleaning=false;B("Refresh").IsEnabled=true;Run();}
    }
    void FinishReview(){
        lastReview=pendingReview;pendingReview=null;
        var app=lastReview;
        bool? present=Scanner.Present(app);
        string status=present==true?"登记仍在，可能取消或尚未完成。":present==false?"原安装登记已移除。":"无法确认卸载状态。";
        if(removalExit!=0)status+=" 返回码 "+removalExit+"。";
        var related=scan.ReviewFor(app).ToList();
        var caches=scan.ProductCaches(app);
        postRows=caches.Concat(related.Where(e=>!caches.Any(c=>c.Path==e.Path))).ToList();
        var safe=scan.CleanupFor(caches);
        reviewStatus=app.Name+" · "+status;
        programMode=2;Navigate(1,Scanner.Root);
        string note=reviewStatus+"\n关联缓存及日志 "+caches.Count+" 处，共 "+Entry.Format(caches.Sum(x=>x.Size))+
            "。其中符合清理规则 "+Entry.Format(safe.Sum(x=>x.Size))+"。其他关联目录仅供核对。";
        var report=caches.Select(x=>"缓存    "+x.Display+"    "+x.Path).Concat(related.Select(x=>"目录    "+x.Display+"    "+x.Path))
            .Concat(RegistrationHints(app));
        if(ShowListDialog("卸载复查 · "+app.Name,note,report,present==false && removalExit==0 && safe.Count>0,"选择缓存"))
            SelectRemaining(safe);
    }
}
}
