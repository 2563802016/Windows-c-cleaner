using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;

namespace CleanC {
public partial class MainWindowController {
    readonly DispatcherTimer mapDelay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(270)};
    const int PageSize=250;
    int mapRequest, offset, programMode;
    bool recursive;
    CancellationTokenSource systemStop;
    List<IndexedFile> matched;
    List<Entry> mapData;
    Entry pendingReview,lastReview;
    string reviewStatus="";
    void WireFeatures(){
        mapDelay.Tick+=(s,e)=>{mapDelay.Stop();if(page==6)Render();};
        B("Level").Click+=(s,e)=>{recursive=false;search.Clear();Render();};
        B("Recursive").Click+=(s,e)=>{recursive=true;Render();};
        B("Prev").Click+=(s,e)=>{offset=Math.Max(0,offset-PageSize);DisplayFiles();};
        B("Next").Click+=(s,e)=>{if(matched!=null && offset+PageSize<matched.Count)offset+=PageSize;DisplayFiles();};
        B("Missing").Click+=(s,e)=>ShowListDialog("未读取的位置", "无法读取、离线或链接项不会自动清理。"+(scan.SystemIndexed?"":"系统区域默认排除，点击「含系统文件」可单独读取。"),scan.Unread,false);
        B("SystemIndex").Click+=(s,e)=>LoadSystem();
        B("Programs").Click+=(s,e)=>{programMode=0;Navigate(1,Scanner.Root);};
        B("Leftovers").Click+=(s,e)=>{programMode=1;Navigate(1,Scanner.Root);};
        B("After").Click+=(s,e)=>{if(lastReview!=null){pendingReview=lastReview;Run();}};
    }
    async void LoadSystem(){
        if(!ready||scan.SystemIndexed)return;
        mapRequest++;
        Lock(true);systemStop=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        T("RefreshLabel").Text="停止";
        T("EmptyTitle").Text="正在读取系统目录的文件名与大小";
        T("EmptyHint").Text="只读取元数据，耗时可能超过一分钟。系统文件不可勾选。";
        try{await Task.Run(()=>scan.IncludeSystem(systemStop.Token));}
        catch(OperationCanceledException){}
        catch(Exception ex){if(!stop.IsCancellationRequested)ShowInfoDialog("读取未完成",ex.Message);}
        finally{
            B("Refresh").IsEnabled=true;
            systemStop.Dispose();systemStop=null;
            T("RefreshLabel").Text="重新扫描";
            if(Window.IsVisible){Lock(false);Drive();Navigate(6,folder);}
        }
    }
    async void RenderMap(string q){
        int request=++mapRequest;
        offset=0; matched=null;
        Show("Rows",true);Show("Map",true);Show("Busy",false);Show("Empty",false);
        bool deep=recursive || q.Length>0;
        StyleSeg(B("Level"), !deep);
        StyleSeg(B("Recursive"), deep);
        B("SystemIndex").IsEnabled=!scan.SystemIndexed;
        B("SystemIndex").Content=scan.SystemIndexed?"已含系统":"含系统文件";
        B("Missing").Content="未读 "+scan.Unread.Count;
        Show("Prev",deep);Show("Next",deep);Show("PageNo",deep);
        B("Prev").IsEnabled=B("Next").IsEnabled=false;
        T("Heading").Text=folder;T("Heading").ToolTip=folder;
        T("CountText").Text="索引中…";
        T("PageNo").Text="";
        mapData=children;
        Draw();
        if(deep){
            string root=folder.TrimEnd('\\')+@"\";
            var index=scan.Files.ToArray(); string selectedFolder=folder;
            bool ascendingOrder=ascending;
            rows.ItemsSource=null;
            B("ExportBtn").IsEnabled=false;
            try {
                var result=await Task.Run(()=>{
                    var files=index.Where(f=>(root.Length==3 || f.Parent.Equals(selectedFolder,StringComparison.OrdinalIgnoreCase) || f.Parent.StartsWith(root,StringComparison.OrdinalIgnoreCase)) &&
                     (q.Length==0 || f.Name.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0 || f.Full.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0));
                    return (ascendingOrder?files.OrderBy(f=>f.Size):files.OrderByDescending(f=>f.Size)).ToList();
                });
                if(request!=mapRequest)return;
                matched=result;
            }catch(Exception ex){if(request==mapRequest)ShowInfoDialog("搜索失败",ex.Message);return;}
            finally {if(ready)B("ExportBtn").IsEnabled=true;}
        }
        DisplayFiles();
    }
    void DisplayFiles(){
        if(!ready||page!=6)return;
        int n=matched==null?children.Count:matched.Count;
        view=matched==null?children:matched.Skip(offset).Take(PageSize).Select(f=>f.Row()).ToList();
        appIcons.ApplyToBrowser(view);
        T("CountText").Text=n.ToString("N0")+(matched==null?" 项":" 个文件");
        T("PageNo").Text=(n==0?0:1+offset/PageSize)+" / "+((n+PageSize-1)/PageSize);
        B("Prev").IsEnabled=offset>0;B("Next").IsEnabled=offset+PageSize<n;
        double max=view.Count==0?1:Math.Max(1,view.Max(x=>x.Size));
        foreach(var x in view)x.Bar=x.Size==0?0:Math.Max(2,96*x.Size/max);
        rows.ItemsSource=view;
        if(view.Count>0)rows.ScrollIntoView(view[0]);
        Show("Empty",n==0);
        T("EmptyTitle").Text=n==0?"未找到文件":"";
        T("EmptyHint").Text="检查关键词，或返回上一级";
        long sum=matched==null?children.Sum(x=>x.Size):matched.Sum(x=>x.Size);
        T("Hint").Text="列表合计 "+Entry.Format(sum)+" · 色块表示本层，双击目录进入，搜索包含子目录。";
        UpdateSelectionSummary();
    }
    void StyleSeg(Button b, bool active){
        b.Background=active?Brushes.White:Brushes.Transparent;
        b.BorderBrush=active?Color("#D8D8DC"):Brushes.Transparent;
        b.BorderThickness=active?new Thickness(0.75):new Thickness(0);
        b.Foreground=Color(active?"#059669":"#6E6E73");
        b.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;
    }
    List<Entry> ProgramView(){
        StyleSeg(B("Programs"), programMode==0);
        StyleSeg(B("Leftovers"), programMode==1);
        StyleSeg(B("After"), programMode==2);
        if(programMode==2 && lastReview!=null) {
            T("Hint").Text=reviewStatus;
            return postRows;
        }
        if(programMode==1) {
            T("Hint").Text="仅为线索。展开查看依据，未匹配安装记录不代表已卸载。";
            return scan.Review;
        }
        return scan.Pages[1];
    }
    static List<string> RegistrationHints(Entry x){
        var hints=new List<string>();
        foreach(var name in new[]{x.Name,Path.GetFileName(x.Path)}.Distinct(StringComparer.OrdinalIgnoreCase)){
            if(name.Length<3||name.IndexOfAny(new[]{'\\','/'})>=0)continue;
            foreach(var root in new[]{Microsoft.Win32.Registry.CurrentUser,Microsoft.Win32.Registry.LocalMachine}){
                try{
                    using(var key=root.OpenSubKey(@"Software\"+name)){
                        if(key!=null)hints.Add("同名软件设置（只读，可能共享）    "+key.Name);
                    }
                }catch(UnauthorizedAccessException){}
            }
        }
        return hints;
    }
    void Inspect(Entry x){
        var rows=x.Group?x.Sources:x.AuditOnly?new List<Entry>{x}:scan.ReviewFor(x).ToList();
        var dirs=rows.Where(d=>d.Evidence==null).Select(d=>d.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var exact=rows.Where(d=>d.Evidence!=null).SelectMany(d=>d.Evidence).ToList();
        var safe=scan.Pages[0].Where(y=>y.CanClean && dirs.Any(p=>Scanner.Under(y.Path,p))).ToList();
        var header=new List<string>();
        if(!x.Group)header.AddRange(RegistrationHints(x));
        if(x.Record!=null)header.Add("卸载登记    "+x.Record.KeyPath);
        header.AddRange(rows.Select(d=>d.Display+"    "+d.Type+"    "+d.Path+(d.Evidence==null?"":"    仅匹配文件")));
        header.AddRange(rows.Select(d=>d.Note).Distinct());
        if(x.Group)safe=x.Parts;
        header.AddRange(safe.Select(y=>"可选缓存    "+y.Display+"    "+y.Path));
        var eligible=new HashSet<string>(safe.SelectMany(y=>y.Rule.Files).Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
        if(x.Group && x.IsProtected && !dirs.Any(p=>scan.Dirs.ContainsKey(p))){
            ShowListDialog(x.Name,x.Note,x.Sources.Select(d=>d.Display+"    "+d.Path),false);return;
        }
        var rootSet=new HashSet<string>(dirs,StringComparer.OrdinalIgnoreCase);
        var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var dir in scan.Dirs.Keys){
            for(var p=dir;p!=null;p=Scanner.ParentOf(p))if(rootSet.Contains(p)){folders.Add(dir);break;}
        }
        var files=scan.Files.Where(f=>!f.SystemArea && folders.Contains(f.Parent)).Concat(exact).OrderByDescending(f=>f.Size).ToList();
        string note=x.Name+"    ·    "+files.Count.ToString("N0")+" 个文件    ·    "+Entry.Format(files.Sum(f=>f.Size))+
            "\n按安装位置和同名目录匹配，可能含其他程序或个人数据。只允许进一步核对符合清理规则的缓存。";
        if(x.Group)note=x.Name+"    ·    总占用 "+x.Display+"    ·    可清理 "+Entry.Format(safe.Sum(y=>y.Size))+"。其余内容保留。";
        if(x.CanManual)note=x.Name+"    ·    "+files.Count+" 个文件    ·    可手动选择 "+x.ManualCount+" 个。请在该项的「手动删除」中单独勾选。";
        if(ShowListDialog(x.Group?"文件明细":"关联文件与残留",note,header.Concat(files.Select(f=>(eligible.Contains(f.Full)?"可清理    ":scan.Permits(x,f)?"手动选择    ":"保留    ")+Entry.Format(f.Size)+"    "+f.Full)),safe.Count>0,"核对可清理文件"))
            SelectRemaining(safe);
    }
    void SelectRemaining(List<Entry> groups){
        var d=CreateSheet("选择需要清理的缓存",Math.Min(760,Window.ActualWidth-40),Math.Min(500,Window.ActualHeight-40),true);
        d.MinWidth=500; d.MinHeight=320;
        var panel=new DockPanel{Margin=new Thickness(20,16,20,18)};
        var note=new Border{
            Background=Color("#F5F5F7"), CornerRadius=new CornerRadius(9),
            Padding=new Thickness(14,10,14,10), Margin=new Thickness(0,0,0,12),
            Child=new TextBlock{Text="只选择已确认不需要的缓存和诊断日志。下一步将列出文件供最终确认。",Foreground=Color("#1D1D1F"),FontSize=12.5,TextWrapping=TextWrapping.Wrap}
        };
        DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
        var foot=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        DockPanel.SetDock(foot,Dock.Bottom);panel.Children.Add(foot);
        var cancel=new Button{Content="取消",IsCancel=true,IsDefault=true,Padding=new Thickness(18,6.5,18,6.5)};
        var next=new Button{Content="核对文件",IsEnabled=false,Style=(Style)Window.Resources["PrimaryBtn"],Padding=new Thickness(18,6.5,18,6.5),Margin=new Thickness(10,0,0,0)};
        foot.Children.Add(cancel);foot.Children.Add(next);
        var box=new Border{Background=Color("#FFFFFF"),BorderBrush=Color("#E5E5EA"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),Padding=new Thickness(4)};
        var options=new StackPanel();
        box.Child=new ScrollViewer{Content=options,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(box);
        var chosen=new List<Entry>();
        foreach(var x in groups){
            var rowBorder=new Border{BorderBrush=Color("#F2F2F7"),BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(10,9,10,9)};
            var row=new DockPanel();
            var sizeTxt=new TextBlock{Text=x.Display,FontFamily=new FontFamily("Segoe UI"),FontWeight=FontWeights.SemiBold,FontSize=12.5,Foreground=Color("#1D1D1F"),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};
            DockPanel.SetDock(sizeTxt,Dock.Right);
            row.Children.Add(sizeTxt);
            var boxCheck=new CheckBox{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
            boxCheck.Click+=(s,e)=>{if(boxCheck.IsChecked==true)chosen.Add(x);else chosen.Remove(x);next.IsEnabled=chosen.Count>0;};
            row.Children.Add(boxCheck);
            var info=new StackPanel();
            info.Children.Add(new TextBlock{Text=x.Name,FontWeight=FontWeights.SemiBold,FontSize=12.5,Foreground=Color("#1D1D1F"),TextTrimming=TextTrimming.CharacterEllipsis});
            info.Children.Add(new TextBlock{Text=x.Path,FontSize=11,Foreground=Color("#86868B"),TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,2,0,0)});
            row.Children.Add(info);
            rowBorder.Child=row;
            options.Children.Add(rowBorder);
        }
        next.Click+=(s,e)=>d.DialogResult=true;
        SetSheetContent(d,"选择需要清理的缓存",panel);
        if(d.ShowDialog()==true)CleanPicked(chosen);
    }
}
}
