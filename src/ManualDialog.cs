using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfPath = System.Windows.Shapes.Path;

namespace CleanC {
public partial class MainWindowController {
    List<IndexedFile> ChooseManual(Entry row){
        var files=scan.ManualList(row);
        if(files.Count==0)return null;
        string title="手动删除 · "+row.Name;
        var dialog=CreateSheet(title,Math.Min(850,Window.ActualWidth-40),Math.Min(590,Window.ActualHeight-36),true);
        dialog.MinWidth=615;dialog.MinHeight=380;

        var root=new DockPanel{Margin=new Thickness(20,16,20,18)};
        var header=new StackPanel();
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);

        var banner=new Border{
            CornerRadius=new CornerRadius(9),Background=Color("#FFF6E5"),BorderBrush=Color("#F4D9AE"),BorderThickness=new Thickness(1),
            Padding=new Thickness(14,11,14,11),
            Child=new TextBlock{Foreground=Color("#92400E"),FontSize=12.5,TextWrapping=TextWrapping.Wrap,LineHeight=19,
                Text="请先关闭相关软件。手动删除可能导致应用无法启动、登录失效或个人数据丢失，确认后将永久删除。\n仅列出可手动选择的文件。点击行即可勾选，变更筛选关键词会重置当前勾选。"}};
        header.Children.Add(banner);

        var tools=new DockPanel{Margin=new Thickness(0,12,0,12)};
        header.Children.Add(tools);
        var clear=new Button{Content="清空选择",Style=(Style)Window.Resources["MiniBtn"],Padding=new Thickness(12,5.5,12,5.5),Margin=new Thickness(8,0,0,0)};
        var all=new Button{Content="全选当前结果",Style=(Style)Window.Resources["SoftGreenBtn"],Padding=new Thickness(12,5.5,12,5.5),Margin=new Thickness(10,0,0,0)};
        DockPanel.SetDock(clear,Dock.Right);tools.Children.Add(clear);
        DockPanel.SetDock(all,Dock.Right);tools.Children.Add(all);

        var searchWrap=new Border{Background=Color("#EFEFF4"),CornerRadius=new CornerRadius(14),Padding=new Thickness(11,5,11,5),VerticalAlignment=VerticalAlignment.Center};
        var searchDock=new DockPanel();
        var sIcon=new WpfPath{Width=12,Height=12,Stretch=Stretch.Uniform,Data=Icons.Search,Stroke=Color("#8E8E93"),StrokeThickness=1.8,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(sIcon,Dock.Left);
        var clearQuery=new Button{Content="×",Padding=new Thickness(4,0,4,0),FontSize=13,Background=Brushes.Transparent,BorderThickness=new Thickness(0),Foreground=Color("#8E8E93"),Visibility=Visibility.Collapsed,FocusVisualStyle=null};
        DockPanel.SetDock(clearQuery,Dock.Right);
        var inputGrid=new Grid();
        var placeholder=new TextBlock{Text="筛选文件路径或文件名",Foreground=Color("#8E8E93"),FontSize=12,VerticalAlignment=VerticalAlignment.Center};
        var query=new TextBox{BorderThickness=new Thickness(0),Background=Brushes.Transparent,Padding=new Thickness(0),Foreground=Color("#1D1D1F"),FontSize=12,VerticalContentAlignment=VerticalAlignment.Center,FocusVisualStyle=null};
        inputGrid.Children.Add(placeholder);
        inputGrid.Children.Add(query);
        searchDock.Children.Add(sIcon);
        searchDock.Children.Add(clearQuery);
        searchDock.Children.Add(inputGrid);
        searchWrap.Child=searchDock;
        tools.Children.Add(searchWrap);

        var footer=new DockPanel{Margin=new Thickness(0,14,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var next=new Button{Content="核对删除清单",IsEnabled=false,Style=(Style)Window.Resources["DangerBtn"],Padding=new Thickness(18,6.5,18,6.5),Margin=new Thickness(10,0,0,0)};
        DockPanel.SetDock(next,Dock.Right);footer.Children.Add(next);
        var cancel=new Button{Content="取消",IsCancel=true,Padding=new Thickness(18,6.5,18,6.5)};
        DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);
        var summary=new TextBlock{VerticalAlignment=VerticalAlignment.Center,Foreground=Color("#6E6E73"),FontSize=12.5};
        footer.Children.Add(summary);

        var listBoxWrap=new Border{Background=Color("#FFFFFF"),BorderBrush=Color("#E5E5EA"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),Padding=new Thickness(2)};
        var list=new ListBox{
            ItemsSource=files,SelectionMode=SelectionMode.Multiple,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            ItemTemplate=(DataTemplate)Window.Resources["ManualFileTemplate"],
            ItemContainerStyle=(Style)Window.Resources["CleanListItem"],
            FocusVisualStyle=null,BorderThickness=new Thickness(0),Background=Brushes.Transparent
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        VirtualizingStackPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        listBoxWrap.Child=list;
        root.Children.Add(listBoxWrap);

        long bytes=0;
        Action update=()=>{
            int n=list.SelectedItems.Count;
            next.IsEnabled=n>0;
            summary.Text=list.Items.Count.ToString("N0")+" 个文件   ·   已选 "+n.ToString("N0")+" 个   "+Entry.Format(bytes);
        };
        list.SelectionChanged+=(s,e)=>{
            foreach(IndexedFile f in e.AddedItems)bytes+=f.Size;
            foreach(IndexedFile f in e.RemovedItems)bytes-=f.Size;
            update();
        };
        query.TextChanged+=(s,e)=>{
            bool empty=query.Text.Length==0;
            placeholder.Visibility=empty?Visibility.Visible:Visibility.Collapsed;
            clearQuery.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
            list.UnselectAll();
            string term=query.Text.Trim();
            list.ItemsSource=term.Length==0?files:Native.Filter(term,files.Select(f=>f.Row()).ToList(),null).Select(i=>files[i]).ToList();
            update();
        };
        clearQuery.Click+=(s,e)=>query.Clear();
        all.Click+=(s,e)=>list.SelectAll();
        clear.Click+=(s,e)=>list.UnselectAll();
        next.Click+=(s,e)=>dialog.DialogResult=true;
        update();

        SetSheetContent(dialog,title,root);
        return dialog.ShowDialog()==true?list.SelectedItems.Cast<IndexedFile>().ToList():null;
    }

    async void ManualDelete(Entry row){
        if(!ready || cleaning || !row.CanManual)return;
        try{
            var picked=ChooseManual(row);
            if(picked==null || picked.Count==0)return;
            string msg="即将永久删除 "+picked.Count.ToString("N0")+" 个文件，共 "+Entry.Format(picked.Sum(f=>f.Size))+
                "。此操作不能撤销，可能损坏软件或丢失个人数据。请确认下方路径并自行承担风险。";
            if(!ShowListDialog("手动删除 · 最后确认",msg,picked.Select(f=>f.DisplaySize+"    "+f.Full),true,"我已了解风险，永久删除"))return;
            cleaning=true;Lock(true);B("Refresh").IsEnabled=false;
            T("EmptyTitle").Text="正在逐个复核手动选择的文件";
            T("EmptyHint").Text="跳过受保护、已变化或无法独占打开的文件";
            lastSkipped.Clear();
            int done=0;long sum=0;
            await Task.Run(()=>{
                var active=scan.ActiveVersions(picked);
                foreach(var f in picked){
                    if(active.Any(root=>Scanner.Under(f.Parent,root))){lastSkipped[f.Full]="旧版本仍在使用，请关闭相关软件后重试";continue;}
                    string why;
                    if(Cleaner.RemoveManual(scan,row,f,out why)){done++;sum+=f.Size;}
                    else lastSkipped[f.Full]=why;
                }
            });
            string result="已删除 "+done+" 个文件，合计 "+Entry.Format(sum)+"，跳过 "+lastSkipped.Count+" 个。";
            Cleaner.WriteLog("手动删除完成。"+result);
            if(lastSkipped.Count>0)ShowListDialog("手动删除结果",result,lastSkipped.Select(p=>"已跳过    "+p.Value+"    "+p.Key),false);
            else ShowInfoDialog("手动删除完成",result);
        }catch(Exception ex){ShowInfoDialog("手动删除未完成",ex.Message);}
        finally{
            if(cleaning){cleaning=false;B("Refresh").IsEnabled=true;Run();}
        }
    }
}
}
