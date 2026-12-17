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
    readonly DispatcherTimer mapDelay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(60)};
    CancellationTokenSource activeSearch;
    FileIndex.Result previousSearch;
    void CancelMapSearch(){
        mapDelay.Stop();
        mapRequest++;
        if(activeSearch!=null)activeSearch.Cancel();
    }
    const int PageSize=250;
    int mapRequest, offset, programMode;
    int mapSort;
    bool recursive,showSimilar;

    readonly Dictionary<int,Entry> selectedFiles=new Dictionary<int,Entry>();
    void ResetCacheSelection(){
        foreach(var item in selectedFiles.Values)item.Selection=false;
        selectedFiles.Clear();
    }
    void EnableFiles(IEnumerable<Entry> items){
        foreach(var row in items){
            if(row.FileId<0||row.NotRead||row.MapOnly)continue;
            var f=scan.Files[row.FileId];
            if(f.SystemArea)continue;
            row.Rule=new Rule{Owner="文件检索",Root=f.Parent,Auto=false,Individual=true,Kind=f.CacheSelectable?"应用缓存":"手动选择",Days=f.Level==3?7:0};
            row.Rule.Files.Add(new Candidate{Source=f,Path=f.Full,Bytes=f.Size,Stamp=f.Stamp-DateTime.FromFileTimeUtc(0).Ticks});
            row.Note=f.CacheNote??"手动删除无法撤销。请先核对文件路径和用途。";
            row.Selection=selectedFiles.ContainsKey(f.Id);
        }
    }
    List<IndexedFile> matched;
    List<Entry> mapData;
    Entry lastReview;
    string reviewStatus="";
    void WireFeatures(){
        mapDelay.Tick+=(s,e)=>{mapDelay.Stop();if(page>=6)Render();};
        B("Level").Click+=(s,e)=>{recursive=false;search.Clear();Render();};
        B("Recursive").Click+=(s,e)=>{recursive=true;Render();};
        B("MapOrder").Click+=(s,e)=>{mapSort=search.Text.Trim().Length==0&&Find<ComboBox>("FileKind").SelectedIndex==0?(mapSort==2?1:2):(mapSort+1)%3;Render();};
        B("Similar").Click+=(s,e)=>{showSimilar=!showSimilar;Render();};
        B("Prev").Click+=(s,e)=>{offset=Math.Max(0,offset-PageSize);DisplayFiles();};
        B("Next").Click+=(s,e)=>{if(matched!=null && offset+PageSize<matched.Count)offset+=PageSize;DisplayFiles();};
        B("Missing").Click+=(s,e)=>ShowListDialog("索引范围与未读明细","已列出系统及隐藏文件。链接只记录自身，离线文件不下载。未读目录无法统计内部文件。硬链接按路径分别统计，同一份数据会重复计入。",scan.Unread,false);
        B("MapDepth").Click+=(s,e)=>{nested=!nested;Draw();};
        Find<ComboBox>("FileKind").SelectionChanged+=(s,e)=>{if(page==7&&ready)Render();};
        Find<TextBox>("PageInput").KeyDown+=(s,e)=>{
            if(e.Key!=System.Windows.Input.Key.Enter||matched==null)return;
            int n;
            if(int.TryParse(Find<TextBox>("PageInput").Text,out n))offset=(Math.Max(1,Math.Min(n,(matched.Count+PageSize-1)/PageSize))-1)*PageSize;
            DisplayFiles();e.Handled=true;
        };
        B("Programs").Click+=(s,e)=>{programMode=0;Navigate(1,Scanner.Root);};
        B("Leftovers").Click+=(s,e)=>{programMode=1;Navigate(1,Scanner.Root);};
        B("After").Click+=(s,e)=>{if(lastReview!=null&&!cleaning)ReviewRemoval(lastReview,false);};
    }
    async void RenderMap(string q){
        CancelMapSearch();
        int request=mapRequest;
        offset=0; matched=null;
        Show("Rows",true);Show("Map",page==6);Show("Busy",false);Show("Empty",false);
        bool all=page==7,cacheOnly=false;
        ResetCacheSelection();
        B("Clean").IsEnabled=false;
        Show("MapLevel",!all);Show("MapDepth",!all);Show("FileKind",all);
        if(all){
            var kind=(ComboBoxItem)Find<ComboBox>("FileKind").SelectedItem;
            string filter=kind==null?"":(string)kind.Tag;
            cacheOnly=filter=="eligible";
            if(!cacheOnly)q=(q+" "+filter).Trim();
            if(q.Length>0)q="file: "+q;
        }
        bool deep=all||recursive||q.Length>0;
        FolderStats stats;scan.Index.TryStats(folder,out stats);
        T("ScopeTitle").Text=all?"C 盘全部文件  ·  "+stats.Files.ToString("N0")+" 项  ·  "+Entry.Format(stats.Bytes):folder;
        T("ScopeTitle").ToolTip=folder;
        T("ScopeNote").Text=all?"已含系统与隐藏文件  ·  支持 *.log、size:>100mb、dm:今天 和拼音":Entry.Format(stats.Bytes)+"  ·  "+stats.Detail;
        T("ScopeNote").ToolTip=T("ScopeNote").Text;

        StyleSeg(B("Level"), !deep);
        StyleSeg(B("Recursive"), deep);
        B("Missing").Content="未读 "+scan.Skipped+" · 链接/离线 "+scan.Links;
        Show("MapOrder",deep);Show("Similar",q.Length>0);
        B("MapOrder").Content=q.Length==0?(mapSort==2?"大小 ↑":"大小 ↓"):new[]{"相关性","大小 ↓","大小 ↑"}[mapSort];
        var sim=B("Similar");
        sim.Content=showSimilar?"相似 ✓":"含相似";
        var simStyle=sim.TryFindResource(showSimilar?"SoftGreenBtn":"MiniBtn") as Style;
        if(simStyle!=null)sim.Style=simStyle;
        Show("Prev",deep);Show("Next",deep);Show("PageNo",deep);Show("PageInput",deep);
        B("Prev").IsEnabled=B("Next").IsEnabled=false;
        T("Heading").Text=all?"C 盘文件":"空间地图";T("Heading").ToolTip=folder;
        T("CountText").Text="索引中…";
        T("PageNo").Text="";
        if(page==6&&mapData!=children){
            mapLevels.Clear();mapData=children;
            Draw();
        }
        if(deep){
            var index=scan.Index;
            int sort=mapSort;bool similar=showSimilar;
            string selectedFolder=folder;
            var source=activeSearch=new CancellationTokenSource();
            rows.ItemsSource=null;
            B("ExportBtn").IsEnabled=false;
            try {
                var result=await Task.Run(()=>{
                    var found=index.Search(selectedFolder,q,sort,similar,source.Token);
                    if(cacheOnly){
                        found.Files.RemoveAll(f=>!f.CacheSelectable||f.SystemArea);
                        found.Bytes=found.Files.Sum(f=>f.Size);
                    }
                    return found;
                });
                if(request!=mapRequest)return;
                previousSearch=result;
                matched=result.Files;
            }catch(OperationCanceledException){return;}
            catch(Exception ex){if(request==mapRequest)ShowInfoDialog("搜索失败",ex.Message);return;}
            finally {
                if(activeSearch==source)activeSearch=null;
                source.Dispose();
                if(ready && request==mapRequest)B("ExportBtn").IsEnabled=true;
            }
        }
        B("ExportBtn").IsEnabled=true;
        DisplayFiles();
    }
    void DisplayFiles(){
        if(!ready||page<6)return;
        int n=matched==null?children.Count:matched.Count;
        view=matched==null?children:matched.Skip(offset).Take(PageSize).Select(f=>f.Row()).ToList();
        EnableFiles(view);
        appIcons.ApplyToBrowser(view);
        T("CountText").Text=n.ToString("N0")+" 项";
        T("CountText").ToolTip=matched==null?"当前文件夹里的文件和子文件夹总数。":"所有页的匹配结果总数。";
        Find<TextBox>("PageInput").Text=(n==0?0:1+offset/PageSize).ToString();T("PageNo").Text="/ "+((n+PageSize-1)/PageSize);
        B("Prev").IsEnabled=offset>0;B("Next").IsEnabled=offset+PageSize<n;
        double max=view.Count==0?1:Math.Max(1,view.Max(x=>x.Size));
        foreach(var x in view)x.Bar=x.Size<=0?0:Math.Max(2,96*x.Size/max);
        rows.ItemsSource=view;
        if(view.Count>0)rows.ScrollIntoView(view[0]);
        Show("Empty",n==0);
        T("EmptyTitle").Text=n==0?"未找到文件":"";
        T("EmptyHint").Text="检查关键词，或返回上一级";
        long sum=matched==null?children.Sum(x=>Math.Max(0,x.Size)):previousSearch.Bytes;
        T("Hint").Text=page==7?"匹配 "+Entry.Format(sum)+" · 每页 250 项，输入页码后按 Enter 跳转。":(matched==null?"本层合计 ":"文件合计 ")+Entry.Format(sum)+" · 逻辑大小，硬链接按路径计。点击色块进入。";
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
    IEnumerable<SheetLine> RegistrationHints(Entry x){
        return scan.Related(x).Hints.Select(h=>new SheetLine("同名软件设置（只读）    "+h));
    }
    void Inspect(Entry x){
        if(x.ManualPath){
            if(ShowListDialog("待确认文件",x.Name+"  ·  "+x.LocationType+"  ·  "+x.SelectableCount+" 个文件  ·  "+x.PathSize+"\n"+x.Note,
                scan.ManualList(x).Select(f=>SheetLine.File(f,"需确认")),true,"选文件"))ManualDelete(x);
            return;
        }
        if(x.IsLocation){
            var filesForCleanup=x.Evidence.OrderByDescending(f=>f.Size);
            if(x.CacheMatch){
                ShowListDialog(x.Name+" · 缓存明细",x.Note+"\n"+x.Evidence.Count.ToString("N0")+" 个文件  ·  "+x.Display+"  ·  此项不可删除",
                    filesForCleanup.Select(f=>SheetLine.File(f,"只读")),false);
                return;
            }
            if(ShowListDialog("文件明细",x.Name+"  ·  "+x.Type+"  ·  "+x.SelectableCount+" 个文件  ·  "+x.PathSize+"\n"+x.Note,
                filesForCleanup.Select(f=>SheetLine.File(f,"可清理")),true,"选择清理项"))SelectRemaining(x.Parts);
            return;
        }
        var rows=x.Group?x.Sources:x.AuditOnly?new List<Entry>{x}:scan.ReviewFor(x).ToList();
        var dirs=rows.Where(d=>d.Evidence==null).Select(d=>d.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var exact=rows.Where(d=>d.Evidence!=null).SelectMany(d=>d.Evidence).ToList();
        var safe=scan.Pages[0].Where(y=>y.CanClean && dirs.Any(p=>Scanner.Under(y.Path,p))).ToList();
        var header=new List<SheetLine>();
        if(!x.Group)header.AddRange(RegistrationHints(x));
        if(x.Record!=null)header.Add(new SheetLine("卸载登记    "+x.Record.KeyPath));
        header.AddRange(rows.Select(d=>new SheetLine(d.Display+"    "+d.Type+"    "+d.Path+(d.Evidence==null?"":"    仅匹配文件"),d.Path)));
        header.AddRange(rows.Select(d=>d.Note).Distinct().Select(noteText=>new SheetLine(noteText)));
        if(x.Group)safe=x.Parts;
        header.AddRange(safe.Select(y=>new SheetLine("可选缓存    "+y.Display+"    "+y.Path,y.Path)));
        var eligible=new HashSet<string>(safe.SelectMany(y=>y.Rule.Files).Select(f=>f.Path),StringComparer.OrdinalIgnoreCase);
        if(x.Group && x.IsProtected && !dirs.Any(p=>scan.Dirs.ContainsKey(p))){
            ShowListDialog(x.Name,x.Note,x.Sources.Select(d=>new SheetLine(d.Display+"    "+d.Path,d.Path)),false);return;
        }
        var files=scan.InspectFiles(dirs).Concat(exact).OrderByDescending(f=>f.Size).ToList();
        string note=x.Name+"    ·    "+files.Count.ToString("N0")+" 个文件    ·    "+Entry.Format(files.Sum(f=>f.Size))+
            "\n请保留共享文件和个人数据。只勾选单独列出的清理项。";
        if(x.Group)note=x.Name+"    ·    总占用 "+x.Display+"    ·    可清理 "+Entry.Format(safe.Sum(y=>y.Size))+"。其余内容保留。";
        if(x.CanManual)note=x.Name+"    ·    "+files.Count+" 个文件    ·    可手动选择 "+x.ManualCount+" 个。请在该项的「手动删除」中单独勾选。";
        if(ShowListDialog(x.Group?"文件明细":"关联文件与残留",note,header.Concat(files.Select(f=>SheetLine.File(f,eligible.Contains(f.Full)?"可清理":scan.Permits(x,f)?"手动选择":"保留"))),safe.Count>0,"选择清理项"))
            SelectRemaining(safe);
    }
    void SelectRemaining(List<Entry> groups){
        var d=CreateSheet("选择需要清理的缓存",Math.Min(760,Window.ActualWidth-40),Math.Min(500,Window.ActualHeight-40),true);
        d.MinWidth=500; d.MinHeight=320;
        var panel=new DockPanel{Margin=new Thickness(20,16,20,18)};
        var note=new Border{
            Background=Color("#F5F5F7"), CornerRadius=new CornerRadius(9),
            Padding=new Thickness(14,10,14,10), Margin=new Thickness(0,0,0,12),
            Child=new TextBlock{Text="勾选要清理的文件。排查故障时请保留诊断日志。",Foreground=Color("#1D1D1F"),FontSize=12.5,TextWrapping=TextWrapping.Wrap}
        };
        DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
        var foot=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        DockPanel.SetDock(foot,Dock.Bottom);panel.Children.Add(foot);
        var cancel=new Button{Content="取消",IsCancel=true,IsDefault=true,Height=32,Padding=new Thickness(18,0,18,0)};
        var next=new Button{Content="继续",IsEnabled=false,Style=(Style)Window.Resources["PrimaryBtn"],Height=32,Padding=new Thickness(18,0,18,0),Margin=new Thickness(10,0,0,0)};
        foot.Children.Add(cancel);foot.Children.Add(next);
        var box=new Border{Background=Color("#FFFFFF"),BorderBrush=Color("#E5E5EA"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(4)};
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
        SetSheetContent(d,"选择需要清理的项目",panel);
        if(d.ShowDialog()==true)CleanPicked(chosen);
    }
}
}
