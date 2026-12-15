using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CleanC {
public partial class MainWindowController {
    List<IndexedFile> ChooseManual(Entry row){
        var files=scan.ManualList(row);
        if(files.Count==0)return null;
        var dialog=CreateSheet("手动删除 · "+row.Name+" · "+row.Type,Math.Min(850,Window.ActualWidth-40),Math.Min(580,Window.ActualHeight-36),true);
        dialog.MinWidth=615;dialog.MinHeight=360;
        var root=new DockPanel{Margin=new Thickness(20)};
        dialog.Content=root;
        var header=new StackPanel();
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        header.Children.Add(new Border{
            CornerRadius=new CornerRadius(9),Background=Color("#FFF6E5"),Padding=new Thickness(14,11,14,11),
            Child=new TextBlock{Foreground=Color("#92400E"),TextWrapping=TextWrapping.Wrap,LineHeight=20,
                Text="请先关闭相关软件。手动删除可能导致应用无法启动、登录失效或个人数据丢失。确认后永久删除，不经过回收站。\n这里只列出可手动选择的文件。点击一行勾选，修改筛选条件会清空选择。"}});
        var tools=new DockPanel{Margin=new Thickness(0,12,0,12)};
        header.Children.Add(tools);
        var all=new Button{Content="全选当前结果",Margin=new Thickness(10,0,0,0)};
        var clear=new Button{Content="清空选择",Margin=new Thickness(10,0,0,0)};
        DockPanel.SetDock(clear,Dock.Right);tools.Children.Add(clear);
        DockPanel.SetDock(all,Dock.Right);tools.Children.Add(all);
        tools.Children.Add(new TextBlock{Text="筛选路径",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)});
        var query=new TextBox{Padding=new Thickness(7,4,7,4),BorderBrush=Color("#D1D1D6"),VerticalContentAlignment=VerticalAlignment.Center};
        tools.Children.Add(query);
        var footer=new DockPanel{Margin=new Thickness(0,14,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var next=new Button{Content="核对删除清单",IsEnabled=false,Style=(Style)Window.Resources["PrimaryBtn"],Margin=new Thickness(10,0,0,0)};
        DockPanel.SetDock(next,Dock.Right);footer.Children.Add(next);
        var cancel=new Button{Content="取消",IsCancel=true};
        DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);
        var summary=new TextBlock{VerticalAlignment=VerticalAlignment.Center};
        footer.Children.Add(summary);
        var list=new ListBox{ItemsSource=files,SelectionMode=SelectionMode.Multiple,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            ItemTemplate=(DataTemplate)Window.Resources["ManualFileTemplate"],BorderBrush=Color("#E5E5EA")};
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        VirtualizingStackPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        root.Children.Add(list);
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
            list.UnselectAll();
            string term=query.Text.Trim();
            list.ItemsSource=term.Length==0?files:files.Where(f=>f.Full.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            update();
        };
        all.Click+=(s,e)=>list.SelectAll();
        clear.Click+=(s,e)=>list.UnselectAll();
        next.Click+=(s,e)=>dialog.DialogResult=true;
        update();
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
                foreach(var f in picked){
                    string why;
                    if(Cleaner.RemoveManual(scan,row,f,out why)){done++;sum+=f.Size;}
                    else lastSkipped[f.Full]=why;
                }
            });
            string result="已删除 "+done+" 个文件，合计 "+Entry.Format(sum)+"，跳过 "+lastSkipped.Count+" 个。";
            Cleaner.WriteLog("手动删除完成。"+result);
            if(lastSkipped.Count>0)ShowListDialog("手动删除结果",result,lastSkipped.Select(p=>p.Value+"    "+p.Key),false);
            else ShowInfoDialog("手动删除完成",result);
        }catch(Exception ex){ShowInfoDialog("手动删除未完成",ex.Message);}
        finally{
            if(cleaning){cleaning=false;B("Refresh").IsEnabled=true;Run();}
        }
    }
}
}
