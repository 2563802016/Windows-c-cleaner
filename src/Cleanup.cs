using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WpfPath = System.Windows.Shapes.Path;

namespace CleanC {
public partial class MainWindowController {
    sealed class DeleteItem {
        internal Entry Row;
        internal Candidate Candidate;
        internal IndexedFile File;
    }

    sealed class BatchProgress {
        internal volatile int Completed;
        internal volatile string Path="正在核对本次选择";
        internal volatile bool Checking;
        internal volatile int Total;
    }

    Window progressWindow;
    void ShowProgress(){
        if(!progressWindow.IsVisible)progressWindow.Show();
        if(progressWindow.WindowState==WindowState.Minimized)progressWindow.WindowState=WindowState.Normal;
        progressWindow.Activate();
    }

    void EndProgress(DispatcherTimer pulse){
        pulse.Stop();
        progressWindow=null;
        T("RefreshLabel").Text="重新扫描";
        Find<System.Windows.Shapes.Path>("RefreshIcon").Data=Icons.Refresh;
        B("Refresh").ToolTip=RescanHint;
    }

    Window ProgressSheet(string title,BatchProgress progress,int total,out DispatcherTimer pulse){
        progress.Total=total;
        var dialog=CreateSheet(title,560,0,false);
        var body=new StackPanel{Margin=new Thickness(22,18,22,20)};
        var header=new DockPanel{Margin=new Thickness(0,0,0,14),LastChildFill=true};
        var badge=new Border{
            Width=36,Height=36,CornerRadius=new CornerRadius(10),Background=Color("#E8F8F0"),
            Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center,
            Child=new WpfPath{
                Width=17,Height=17,Stretch=Stretch.Uniform,Data=Icons.Sparkle,
                Stroke=Color("#059669"),StrokeThickness=1.8,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round
            }
        };
        DockPanel.SetDock(badge,Dock.Left);
        header.Children.Add(badge);

        var counterText=new TextBlock{FontFamily=new FontFamily("Segoe UI"),FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=Color("#047857")};
        var counterPill=new Border{
            ToolTip="左边是已处理数量，右边是本阶段的总数。",
            Background=Color("#E8F8F0"),BorderBrush=Color("#BEEAD3"),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(6),Padding=new Thickness(9,3,9,3),Margin=new Thickness(12,0,0,0),
            VerticalAlignment=VerticalAlignment.Center,Child=counterText,
            Visibility=total>0?Visibility.Visible:Visibility.Collapsed
        };
        if(total>0)counterText.Text="0 / "+total.ToString("N0");
        DockPanel.SetDock(counterPill,Dock.Right);
        header.Children.Add(counterPill);

        var titles=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var caption=new TextBlock{Text=title,ToolTip=title,FontSize=15.5,FontWeight=FontWeights.Bold,Foreground=Color("#1D1D1F"),TextTrimming=TextTrimming.CharacterEllipsis};
        titles.Children.Add(caption);
        titles.Children.Add(new TextBlock{Text="正在安全处理，可继续浏览主窗口",FontSize=11.5,Foreground=Color("#86868B"),Margin=new Thickness(0,2,0,0)});
        header.Children.Add(titles);
        body.Children.Add(header);

        var bar=new ProgressBar{ToolTip="显示当前阶段的处理进度，完成后会列出实际清理结果。",Maximum=Math.Max(1,total),Height=7,Foreground=Color("#059669"),
            Background=Color("#E6F6EE"),BorderThickness=new Thickness(0),Margin=new Thickness(0,0,0,12)};
        var path=new TextBlock{Text=progress.Path,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12,Foreground=Color("#3A3A3C")};
        var pathBox=new Border{
            Background=Color("#F5F5F7"),BorderBrush=Color("#E5E5EA"),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(8),Padding=new Thickness(11,8,11,8),Child=path
        };
        body.Children.Add(bar);body.Children.Add(pathBox);
        body.Children.Add(new TextBlock{Text="关闭后任务继续，点击主窗口右上角「进行中」可查看进度。",FontSize=11.5,
            Foreground=Color("#86868B"),Margin=new Thickness(0,12,0,0)});
        SetSheetContent(dialog,title,body);
        // Limit progress updates to ten per second even for large batches.
        pulse=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
        pulse.Tick+=(s,e)=>{
            int n=progress.Completed;
            int limit=progress.Total;
            bar.IsIndeterminate=limit==0;
            bar.Maximum=Math.Max(limit,1);
            caption.Text=progress.Checking?"复查本次涉及的路径":title;
            caption.ToolTip=caption.Text;
            if(limit==0){
                counterPill.Visibility=Visibility.Collapsed;
            }else{
                counterPill.Visibility=Visibility.Visible;
                counterText.Text=n.ToString("N0")+" / "+limit.ToString("N0");
            }
            bar.Value=n;
            path.Text=progress.Path;path.ToolTip=progress.Path;
        };
        progressWindow=dialog;
        dialog.Closing+=(s,e)=>{
            if(progressWindow!=dialog)return;
            e.Cancel=true;
            dialog.Hide();
        };
        T("RefreshLabel").Text="进行中";
        Find<System.Windows.Shapes.Path>("RefreshIcon").Data=System.Windows.Media.Geometry.Parse("M12,2 A10,10 0 1 0 22,12 A10,10 0 0 0 12,2 M12,6 V12 L16,14");
        B("Refresh").ToolTip="查看当前进度";
        pulse.Start();
        ShowProgress();
        return dialog;
    }

    static long FreeBytes(long fallback){
        try{return new DriveInfo("C").AvailableFreeSpace;}
        catch(IOException){return fallback;}
        catch(UnauthorizedAccessException){return fallback;}
    }

    static void DeleteFiles(Scanner scan,List<DeleteItem> items,BatchProgress progress,
        CleanResult result,List<IndexedFile> removed,Dictionary<string,string> failures){
        var active=scan.ActiveVersions(items.Select(i=>i.File));
        // The snapshot and selection stay read-only until all workers have joined.
        // Limit outstanding disk operations even on machines with many cores.
        int workers=items.Count<32?1:Math.Min(8,Environment.ProcessorCount);
        Parallel.ForEach(items,new ParallelOptions{MaxDegreeOfParallelism=workers},item=>{
            var f=item.File;
            string path=f.Full;
            progress.Path=path;
            string reason;
            bool ok;
            if(active.Any(root=>Scanner.Under(f.Parent,root))){
                ok=false;reason="旧版组件仍在使用或无法核实状态";
            }else if(item.Candidate==null){
                ok=Cleaner.RemoveManual(scan,item.Row,f,out reason);
            }else{
                ok=Cleaner.Remove(scan,item.Row.Rule,item.Candidate,out reason);
            }
            // Record completed deletions even if another worker throws.
            lock(progress){
                if(ok){
                    removed.Add(f);
                    result.DeletedCount++;
                    result.DeletedBytes+=f.Size;
                }else failures[path]=reason;
                progress.Completed++;
            }
        });
    }

    async Task DeleteConfirmed(IEnumerable<DeleteItem> selection){
        if(!ready||cleaning)return;
        var items=selection.GroupBy(i=>i.File.Id).Select(g=>g.First()).ToList();
        if(items.Count==0)return;
        var progress=new BatchProgress();
        DispatcherTimer pulse;
        var dialog=ProgressSheet("正在删除所选文件",progress,items.Count,out pulse);
        cleaning=true;
        B("Clean").IsEnabled=false;
        var result=new CleanResult();
        var removed=new List<IndexedFile>();
        var related=new List<SheetLine>();
        var watch=Stopwatch.StartNew();
        lastFailures.Clear();
        try{
            await Task.Run(()=>{
                result.FreeBefore=FreeBytes(0);
                DeleteFiles(scan,items,progress,result,removed,lastFailures);
                // Recheck only failed paths. Find other known cleanup candidates
                // in the same folders from the index, without opening those files.
                var folders=items.GroupBy(i=>i.File.Parent,StringComparer.OrdinalIgnoreCase).ToList();
                progress.Completed=0;
                progress.Total=folders.Count;
                progress.Checking=true;
                var selected=new HashSet<int>(items.Select(i=>i.File.Id));
                foreach(var group in folders){
                    progress.Path=group.Key;
                    foreach(var item in group){
                        if(lastFailures.Count==0)break;
                        string path=item.File.Full;
                        if(lastFailures.ContainsKey(path)&&Missing(path)){
                            removed.Add(item.File);
                            lastFailures[path]="文件已不存在";
                        }
                    }
                    foreach(var file in scan.Index.FilesIn(group.Key)){
                        if(file.Level>0&&!file.SystemArea&&!selected.Contains(file.Id))
                            related.Add(SheetLine.File(file));
                    }
                    progress.Completed++;
                }
                result.FailedCount=lastFailures.Count;
                result.FreeAfter=FreeBytes(result.FreeBefore);
            });
            Cleaner.WriteLog(string.Format("清理完成：删除 {0} 个文件（{1}），未删除 {2} 个，处理耗时 {3} ms，仅更新本次涉及的路径",
                result.DeletedCount,Entry.Format(result.DeletedBytes),result.FailedCount,watch.ElapsedMilliseconds));
        }catch(Exception ex){
            progressWindow=null;
            dialog.Close();
            ShowInfoDialog("清理中断","已删除 "+result.DeletedCount+" 个文件。"+ex.GetBaseException().Message);
            return;
        }finally{
            EndProgress(pulse);
            cleaning=false;
            RefreshAffected(removed);
        }
        ShowReportDialog(dialog,result,related);
    }

    static bool Missing(string path){
        try{File.GetAttributes(path);}
        catch(FileNotFoundException){return true;}
        catch(DirectoryNotFoundException){return true;}
        catch(IOException){}
        catch(UnauthorizedAccessException){}
        return false;
    }

    void RefreshAffected(List<IndexedFile> removed){
        ResetCacheSelection();
        scan.ApplyRemoved(removed);
        UpdateTotals();
        postRows.RemoveAll(e=>e.Evidence!=null&&e.Evidence.Count==0);
        mapLevels.Clear();mapData=null;
        if(page==5||page==6){
            children=scan.Browse(folder);
            appIcons.ApplyToBrowser(children);
        }
        if(page>=6&&activeSearch==null&&!mapDelay.IsEnabled){
            // Preserve the current search and page without running the query again.
            if(matched!=null){
                matched.RemoveAll(f=>{
                    if(!f.Removed)return false;
                    previousSearch.Bytes-=f.Size;
                    return true;
                });
                offset=Math.Min(offset,Math.Max(0,matched.Count-1)/PageSize*PageSize);
            }
            FolderStats stats;
            if(scan.Index.TryStats(folder,out stats)){
                if(page==7)T("ScopeTitle").Text="C 盘全部文件  ·  "+stats.Files.ToString("N0")+" 项  ·  "+Entry.Format(stats.Bytes);
                else T("ScopeNote").Text=Entry.Format(stats.Bytes)+"  ·  "+stats.Detail;
                T("ScopeNote").ToolTip=T("ScopeNote").Text;
            }
            if(page==6){mapData=children;Draw();}
            DisplayFiles();
        }else Render(true);
    }
}
}
