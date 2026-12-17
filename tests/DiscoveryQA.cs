using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CleanC;
class QA {
 static DependencyObject Find(DependencyObject node,Type type,Func<DependencyObject,bool> match){
    if(node==null)return null;
    if(type.IsInstanceOfType(node) && match(node))return node;
    for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
        var hit=Find(VisualTreeHelper.GetChild(node,i),type,match);
        if(hit!=null)return hit;
    }
    return null;
 }
 static void SaveScreen(Window w,string file){
   SaveElement((FrameworkElement)w.Content,file);
 }
 static void SaveElement(FrameworkElement root,string file){
   var img=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
   img.Render(root);
   var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
   using(var fs=File.Create(file))png.Save(fs);
 }
 static void Check(bool success,string what){
  if(!success)throw new Exception(what);
  Console.WriteLine("PASS "+what);
 }
 static void Make(string folder,string rel,int n){
  var full=Path.Combine(folder,rel);
  Directory.CreateDirectory(Path.GetDirectoryName(full));
  File.WriteAllBytes(full,new byte[n]);
 }
 [STAThread] public static void Main(string[] args){
  string id="Sample"+Guid.NewGuid().ToString("N").Substring(0,12);
  string alias="Client"+Guid.NewGuid().ToString("N").Substring(0,10);
  string folder=Path.GetFullPath(Path.Combine("work",id));
  if(!folder.StartsWith(Scanner.Root,StringComparison.OrdinalIgnoreCase)||Directory.Exists(folder))throw new Exception("Run from a new writable, non-system folder on C:");
  Directory.CreateDirectory(folder);
  try{
  Make(folder,alias+".exe",70);
  Make(folder,@"payload\a\b\Cache\entry.bin",11);
  Make(folder,@"payload\a\b\Cache\Cookies",27);
  Make(folder,@"payload\c\opaque\index",13);
  Make(folder,@"payload\c\opaque\data_0",17);
  Make(folder,@"payload\c\opaque\personal.db",73);
  Make(folder,@"payload\misc\scratch.cache",19);
  Make(folder,@"payload\misc\locked.tmp",23);
  Make(folder,@"payload\misc\trace.log",29);
  Make(folder,@"payload\misc\notes.docx",40);
  Make(folder,@"payload\misc\state.db",103);
  Make(folder,@"versions\1.2.3\lib\module.dll",31);
  Make(folder,@"versions\1.2.10\lib\module.dll",37);
  for(int n=0;n<16;n++)Make(folder,@"blobs\"+Guid.NewGuid().ToString("N"),1);
  string locked=Path.Combine(folder,@"payload\misc\locked.tmp");
  using(var stream=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None)){
  var app=new Application();
  var p=new MainWindowController();p.Initialize();
  var w=p.Window; w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-3000;w.ShowActivated=false;w.ShowInTaskbar=false;
  var flags=BindingFlags.Instance|BindingFlags.NonPublic;
  var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
  int count=0;
  tick.Tick+=async (s,eventInfo)=>{
   if(++count>360){Console.WriteLine("timeout: "+((TextBlock)w.FindName("EmptyTitle")).Text);Environment.ExitCode=1;w.Close();return;}
   if(!(bool)p.GetType().GetField("ready",flags).GetValue(p))return;
   tick.Stop();
   try{
   var scan=(Scanner)p.GetType().GetField("scan",flags).GetValue(p);
   Console.WriteLine("cache {0} entries, {1}, normal {2}, direct {3}, store {4}",scan.CacheAudit.Count,Entry.Format(scan.CacheAudit.Sum(x=>x.Size)),Entry.Format(scan.Pages[0].Where(x=>x.CanClean).Sum(x=>x.Size)),scan.Pages[1].Count(x=>x.CanUninstall),scan.Pages[1].Count(x=>x.StoreReady));
   var all=scan.Pages[0].Where(e=>e.CanClean).SelectMany(e=>e.Rule.Files).ToList();
   if(all.Count!=all.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() || scan.Pages[0].Any(e=>e.CanClean && e.Rule.Auto!=e.Chosen)) throw new Exception("overlap");
   Console.WriteLine("unique "+all.Count+" selected "+Entry.Format(scan.Pages[0].Where(e=>e.Chosen).Sum(e=>e.Size)));
   var members=scan.Groups.SelectMany(x=>x.Parts).ToList();
   if(members.Count!=members.Distinct().Count()||members.Sum(x=>x.Size)!=scan.Pages[0].Where(x=>x.CanClean).Sum(x=>x.Size)||scan.Groups.Any(x=>x.IsProtected&&x.Parts.Count>0))throw new Exception("inconsistent");

   var list=(ListBox)w.FindName("Rows");
   var top=list.Items.Cast<Entry>().ToList();
   Check(top.Count>0 && top.Select(e=>e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==top.Count && top.All(x=>x.IsBranch && !x.Open && !x.Selectable && !x.CanManual),"collapsed application groups "+top.Count);
   Check(top.All(b=>b.Children.Any(c=>c.PathSelectable)?b.Size==b.Children.Sum(c=>c.SelectableBytes):b.Size<0),"all parent sizes exclude read-only files");
   Check(((TextBlock)w.FindName("Amount")).Text==Entry.Format(top.Sum(b=>Math.Max(0,b.Size))),"top summary matches selectable group sizes");
   var chips=(StackPanel)w.FindName("FilterChips");
   var box=(TextBox)w.FindName("Search");
   var nav=p.GetType().GetMethod("Navigate",flags);
   Action<int,string> go=(n,path)=>{nav.Invoke(p,new object[]{n,path});w.UpdateLayout();};
   Action<int> filter=n=>{((Button)chips.Children[n]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));w.UpdateLayout();};
   Action<string> save=key=>{w.UpdateLayout();if(args.Length>0)SaveScreen(w,args[0]+"."+key+".png");};
   Check(scan.AppLocations.Where(x=>x.Evidence.Any(f=>f.Full==locked)).All(x=>x.ManualPath&&!x.ManualMarked),"busy sample not preselected");
   Check(scan.Files.Any(x=>x.Full==locked),"locked file still indexed");
   Check(chips.Children.Cast<Button>().Select(x=>x.Content as string).SequenceEqual(new[]{"全部","推荐","可选","缓存分析"}),"cleanup and analysis filters");
   Func<string,string> tipText=key=>((FrameworkElement)w.FindName(key)).ToolTip as string??"";
   Check(chips.Children.Cast<Button>().All(b=>b.ToolTip!=null)&&new[]{"NavGroup1","NavGroup2"}.SelectMany(k=>((Panel)w.FindName(k)).Children.Cast<Button>()).All(b=>b.ToolTip!=null),"navigation and filter hover explanations");
   var disk=(Border)w.FindName("DriveCard");
   var diskTip=(ToolTip)disk.ToolTip;
   diskTip.Measure(new Size(500,500));
   diskTip.Arrange(new Rect(diskTip.DesiredSize));
   diskTip.UpdateLayout();
   if(args.Length>0)SaveElement(diskTip,args[0]+".disk-tip.png");
   foreach(string key in new[]{"Recommended","Amount","Free"}){
       string size=((TextBlock)w.FindName(key)).Text.Replace("可用","").Trim();
       Check(Find(diskTip,typeof(TextBlock),v=>((TextBlock)v).Text.Contains(size))!=null,"disk hover shows "+key);
   }
   foreach(string key in new[]{"UsedStatic","UsedClean","Track","UsedText","Amount","Recommended","Free","Percent"}){
       var part=(FrameworkElement)w.FindName(key);
       if(part.ActualWidth==0)continue;
       var pt=part.TranslatePoint(new Point(part.ActualWidth*(key=="Track"?0.99:0.5),part.ActualHeight/2),disk);
       var hit=disk.InputHitTest(pt) as DependencyObject;
       while(hit!=null&&ToolTipService.GetToolTip(hit)==null)hit=VisualTreeHelper.GetParent(hit);
       Check(hit==disk,"disk hover area includes "+key);
   }
   Check(tipText("SelectAuto").Contains("全盘")&&tipText("TypeHead").Contains("匹配"),"application list hover scope");
   var previewGuide=w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
       var dialog=w.OwnedWindows.Cast<Window>().Single();
       dialog.UpdateLayout();
       if(args.Length>0)SaveScreen(dialog,args[0]+".guide.png");
       dialog.Close();
   }));
   ((Button)w.FindName("GuideBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(previewGuide.Status==DispatcherOperationStatus.Completed,"top left guide opens and closes");
   filter(3);
   Check(tipText("SelectAuto").Contains("当前缓存列表")&&tipText("TypeHead").Contains("带锁")&&tipText("Sort").Contains("总大小"),"cache hover scope");
   var analysis=list.Items.Cast<Entry>().Where(b=>b.IsBranch&&b.MoreFor==null).ToList();
   Check(analysis.All(b=>b.Children.All(c=>!string.IsNullOrEmpty(c.Note))),"cache advice is visible");
   foreach(var branch in analysis)Console.WriteLine("Analysis {0} {1} {2}",branch.Name,branch.Type,branch.Display);
   Check(analysis.Count==4&&new System.Collections.Generic.HashSet<string>(analysis.Select(b=>b.Name)).SetEquals(new[]{"软件和系统缓存","网页缓存和缩略图","个人数据","其他文件"}),"original four cache categories");
   Check(analysis.All(b=>!b.Open&&!b.Locked&&b.Note.Contains("可勾选")&&b.Note.Contains("已锁定")),"categories start collapsed and summarize both kinds of entries");
   Check(analysis.All(b=>b.Size==b.Children.Sum(c=>c.Size)&&b.Children.SequenceEqual(b.Children.OrderBy(c=>!c.PathSelectable).ThenByDescending(c=>c.Size))),"in every category selectable first, locked last, sorted by size");
   Check(analysis.All(b=>{
       long available=b.Children.Sum(c=>c.SelectableBytes);
       long lockedBytes=b.Children.Where(c=>c.Locked).Sum(c=>c.Size);
       return b.Size==available+lockedBytes && b.SelectableLabel.Contains(Entry.Format(available)) && b.LockedLabel.Contains(Entry.Format(lockedBytes))
           && (available==0?b.Bar==0:lockedBytes==0?b.Bar==96:b.Bar>0&&b.Bar<96&&Math.Abs(b.Bar-96.0*available/b.Size)<=2);
   }),"cache bar splits total bytes by eligibility including locked files");
   Check(analysis.All(b=>{
       var item=list.ItemContainerGenerator.ContainerFromItem(b);
       var fill=(Border)Find(item,typeof(Border),v=>((Border)v).Name=="SizeFill");
       var track=(Border)Find(item,typeof(Border),v=>((Border)v).Name=="SizeTrack");
       return fill!=null&&track!=null&&fill.IsVisible&&Math.Abs(fill.ActualWidth-b.Bar)<1&&track.ActualWidth==96
           && fill.Background==w.FindResource("SelectableColor") && track.Background==w.FindResource("LockedColor");
   }),"rendered cache colors and widths match each category");
   Check(analysis.All(b=>b.RowType==b.Children.Sum(c=>c.Evidence.Count).ToString("N0")+" 个文件") &&
       ((TextBlock)w.FindName("Hint")).Text.Contains(Entry.Format(analysis.Sum(b=>b.Size))),"analysis file counts and total bytes");
   var selectable=analysis.SelectMany(b=>b.Children).Where(c=>c.PathSelectable).ToList();
   var lockedItems=analysis.SelectMany(b=>b.Children).Where(c=>!c.PathSelectable).ToList();
   Check(selectable.Count>0&&selectable.All(c=>scan.AppLocations.Contains(c)&&!c.Locked)&&((Button)w.FindName("Clean")).IsVisible,"analysis shares the exact entries, notes and choices with All");
   Check(lockedItems.Count>0&&lockedItems.All(c=>c.Locked&&!c.CanManual&&!c.Note.StartsWith("可以清理")),"locked matches cannot be selected");
   Check(lockedItems.Where(c=>c.Path.Contains("DeliveryOptimization")).All(c=>c.Note.Contains("Windows")),"Windows download cache description");
   var lockedRow=lockedItems.First();
   lockedRow.Selection=true;
   Check(!lockedRow.HasSelection&&!lockedRow.Chosen,"locked entry rejects selection");
   var analyzed=scan.CacheAnalysis.SelectMany(c=>c.Evidence).ToList();
   Check(analyzed.Count==analyzed.Distinct().Count(),"cache matches counted once");
   var sampleCache=scan.CacheAnalysis.Where(x=>x.Path==Path.Combine(folder,@"payload\a\b\Cache")).ToList();
   Check(sampleCache.Any(x=>x.LocationType=="账号和登录信息"&&x.Size==27)&&sampleCache.Any(x=>x.LocationType=="未识别的文件"&&x.Size==11),"mixed directory split by file");
   string exportPath=Path.Combine(folder,"analysis.csv");
   Cleaner.ExportCsv(exportPath,sampleCache);
   string csv=File.ReadAllText(exportPath);
   Check(sampleCache.All(x=>csv.Contains(x.Type)&&csv.Contains(x.Note)&&csv.Contains(","+x.PathAdvice+","+x.Display+","+x.Size+",")),"analysis export includes explanation and actual sizes");
   save("analysis");
   foreach(var branch in analysis){
       var item=list.ItemContainerGenerator.ContainerFromItem(branch);
       var target=(Grid)Find(item,typeof(Grid),v=>((Grid)v).Name=="SizeColumn");
       var tip=target.ToolTip as ToolTip;
       Check(tip!=null && target.Background!=null && target.ActualHeight>=60,"size bar and number share a hover target");
       tip.PlacementTarget=target;
       tip.Measure(new Size(500,500));
       tip.Arrange(new Rect(tip.DesiredSize));
       tip.UpdateLayout();
       if(args.Length>0 && branch==analysis[0])SaveElement(tip,args[0]+".cache-tip.png");
       foreach(var label in new[]{branch.Name,"总占用 "+branch.Display,branch.SelectableLabel,branch.LockedLabel,branch.CacheSelectionHint})
           Check(Find(tip,typeof(TextBlock),v=>((TextBlock)v).Text==label)!=null,"tooltip shows "+label);
       if(branch==analysis[0]){
           var choice=branch.Children.FirstOrDefault(e=>e.PathSelectable);
           if(choice!=null){
               bool? initial=choice.Selection;
               string before=branch.CacheSelectionHint;
               choice.Selection=initial!=true;
               branch.RefreshSelection();
               tip.UpdateLayout();
               Check(before!=branch.CacheSelectionHint && Find(tip,typeof(TextBlock),v=>((TextBlock)v).Text==branch.CacheSelectionHint)!=null,"open hover details follow selection");
               choice.Selection=initial;
               branch.RefreshSelection();
           }
       }
       tip.ClearValue(ToolTip.PlacementTargetProperty);
   }
   var sizeSort=(Button)w.FindName("Sort");
   sizeSort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   var sorted=list.Items.Cast<Entry>().Where(b=>b.IsBranch&&b.MoreFor==null).ToList();
   Check(sorted.All(b=>b.Children.SequenceEqual(b.Children.OrderBy(c=>!c.PathSelectable).ThenBy(c=>c.Size))),"ascending sort keeps locked entries below selectable items per category");
   sizeSort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   analysis=list.Items.Cast<Entry>().Where(b=>b.IsBranch&&b.MoreFor==null).ToList();
   var automatic=analysis.SelectMany(b=>b.Children).FirstOrDefault(e=>e.Selection==true);
   if(automatic!=null){
       automatic.Selection=false;
       filter(0);
       Check(scan.AppLocations.Contains(automatic)&&!automatic.HasSelection,"analysis checkbox changes All");
       filter(3);
       ((Button)w.FindName("SelectAuto")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       Check(automatic.Selection==true&&scan.CacheAnalysis.All(e=>!e.ManualMarked),"recommended restores only safe cache choices");
       analysis=list.Items.Cast<Entry>().Where(b=>b.IsBranch&&b.MoreFor==null).ToList();
   }
   var flip=p.GetType().GetMethod("ToggleBranch",flags);
   var toggleTree=(Button)w.FindName("ToggleTree");
   var mixed=analysis.First(b=>b.Children.Any(c=>c.PathSelectable)&&b.Children.Any(c=>c.Locked));
   flip.Invoke(p,new object[]{mixed});
   w.UpdateLayout();
   Check(mixed.Open&&(string)toggleTree.Content=="全部展开","expand all remains available after opening a single category");
   toggleTree.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   w.UpdateLayout();
   Check(analysis.All(b=>b.Open)&&list.Items.Count==scan.CacheAnalysis.Count+analysis.Count&&list.Items.Cast<Entry>().All(e=>e.MoreFor==null)&&(string)toggleTree.Content=="全部收起","expand all includes all entries beyond the first 20");
   save("analysis-expanded");
   toggleTree.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(list.Items.Count==analysis.Count&&analysis.All(b=>!b.Open)&&(string)toggleTree.Content=="全部展开","collapse all returns to four categories");
   double originalWidth=w.Width;
   w.Width=w.MinWidth;
   save("analysis-narrow");
   var searchWrap=(FrameworkElement)w.FindName("SearchBoxWrap");
   Check(chips.TranslatePoint(new Point(chips.ActualWidth,0),searchWrap).X<=0,"cache analysis tab fits before search at minimum width");
   w.Width=originalWidth;
   box.Text=Path.Combine(folder,@"payload\a\b\Cache");
   w.UpdateLayout();
   Check(list.Items.Cast<Entry>().Count(x=>x.IsLocation)==2,"analysis search shows matching rows");
   Check(list.Items.Cast<Entry>().Where(b=>b.IsBranch).All(b=>b.Bar==96 && b.LockedLabel.Contains("0 项")),"filtered bar uses only the matching files");
   save("analysis-search");
   var here=sampleCache.Single(x=>x.Size==27);
   here.Selection=true;
   p.GetType().GetMethod("UpdateSelectionSummary",flags).Invoke(p,null);
   Check(((Button)w.FindName("Clean")).IsEnabled&&here.ManualMarked&&sampleCache.Single(x=>x.Size==11).Selection==false,"select one analysis item in a mixed folder");
   var cancelConfirm=w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>w.OwnedWindows.Cast<Window>().Single().Close()));
   ((Button)w.FindName("Clean")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(cancelConfirm.Status==DispatcherOperationStatus.Completed&&File.Exists(here.Evidence[0].Full),"analysis routes manual choices through confirmation and supports cancel");
   ((Button)w.FindName("SelectNone")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(!here.ManualMarked&&!((Button)w.FindName("Clean")).IsEnabled&&scan.Recommended.All(c=>c.Selection==true),"clear filtered choices leaves unrelated recommendations unchanged");
   box.Clear();
   filter(0);
   top=list.Items.Cast<Entry>().ToList();
   Check(top.All(b=>b.Children.Count>0&&b.Children.All(c=>c.PathSelectable&&c.Size==c.SelectableBytes&&c.Evidence.Count==c.SelectableCount)),"only actionable locations in cleanup");
   Check(scan.AppLocations.SelectMany(c=>c.Evidence??new System.Collections.Generic.List<IndexedFile>()).Any(f=>f.Full==Path.Combine(folder,@"payload\a\b\Cache\entry.bin")),"unregistered application's nested cache in list");
   var visibleFiles=scan.AppLocations.SelectMany(x=>x.Evidence).ToList();
   var userTemp=scan.AppLocations.Where(x=>x.Parts.Any(t=>t.Rule.TempTree)).ToList();
   Check(userTemp.All(x=>x.Parts.All(t=>t.Chosen==t.Rule.Auto)),"only old temporary files selected by default");
   Console.WriteLine("User Temp "+string.Join(", ",userTemp.Select(x=>x.SelectableCount+" / "+x.PathSize+" of "+Entry.Format(x.MatchedBytes))));
   var reviews=scan.AppLocations.Where(x=>x.ManualPath).ToList();
   var reviewFiles=reviews.SelectMany(x=>x.Evidence).ToList();
   Check(visibleFiles.Count==all.Count+reviewFiles.Count && visibleFiles.Distinct().Count()==visibleFiles.Count && !all.Select(c=>c.Path).Except(visibleFiles.Select(f=>f.Full),StringComparer.OrdinalIgnoreCase).Any(),"every eligible file listed exactly once");
   Check(reviews.All(x=>x.Selection==false&&scan.Optional.Contains(x)&&!scan.Recommended.Contains(x)),"review files start unchecked");
   var personal=reviews.Single(x=>x.Evidence.Any(f=>f.Full==Path.Combine(folder,@"payload\a\b\Cache\Cookies")));
   var other=reviews.Single(x=>x.Evidence.Any(f=>f.Full==Path.Combine(folder,@"payload\a\b\Cache\entry.bin")));
   Check(personal!=other&&personal.CanManual&&personal.Selection==false&&scan.Optional.Contains(personal)&&!scan.Recommended.Contains(personal),"personal data is optional and off by default");
   filter(2);
   save("optional");
   Check(list.Items.Cast<Entry>().SelectMany(x=>x.Children).Contains(personal),"personal data visible under optional");
   personal.Selection=true;
   filter(0);
   Check(personal.ManualMarked&&!other.ManualMarked&&list.Items.Cast<Entry>().SelectMany(x=>x.Children).Contains(personal),"all and optional share the exact selection without selecting neighbouring files");
   ((Button)w.FindName("SelectAuto")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(!personal.ManualMarked,"recommended clears personal selection");
   Check(!personal.Evidence.Intersect(scan.Recommended.SelectMany(x=>x.Evidence)).Any(),"no personal files in recommended");
   Check(personal.Note.Contains("登录")&&personal.Note.Contains("删除"),"personal row explains the consequence");
   filter(1);
   Check(list.Items.Cast<Entry>().All(b=>b.IsBranch&&b.Children.All(x=>!x.ManualPath&&x.Parts.All(t=>t.Rule.Auto))),"recommended contains only automatic files grouped by application");
   var suspicious=scan.Recommended.SelectMany(x=>x.Evidence).Where(f=>System.Text.RegularExpressions.Regex.IsMatch(f.Full,@"(?i)\\(Cookies|Login Data|History|Bookmarks|Sessions|Extensions|Storage|Shared Dictionary|IndexedDB|Service Worker|Local Storage|Local Extension Settings)(\\|$)")).ToList();
   Check(suspicious.Count==0,"sign-in, extensions and offline data excluded from recommended");
   save("recommended");
   filter(0);
   var temp=scan.AppLocations.Where(x=>x.Type=="临时文件").ToList();
   Console.WriteLine("Review rows {0} files {1}, Temp rows {2} files {3}",reviews.Count,reviewFiles.Count,temp.Count,temp.Sum(x=>x.SelectableCount));
   if(userTemp.Count>0){
       box.Text="临时文件";w.UpdateLayout();
       var parent=list.Items.Cast<Entry>().First(x=>x.Children.Contains(userTemp[0]));
       p.GetType().GetMethod("ToggleBranch",flags).Invoke(p,new object[]{parent});
       list.ScrollIntoView(userTemp[0]);w.UpdateLayout();save("temp-default");
       p.GetType().GetMethod("ToggleBranch",flags).Invoke(p,new object[]{parent});
       box.Clear();
   }
   if(reviews.Count>0){
       var manual=reviews[0];
       manual.Selection=true;
       Check(manual.CheckedBytes==manual.Size&&manual.PathAdvice=="待确认"&&manual.CanManual,"select review row");
       ((Button)w.FindName("SelectAuto")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       Check(!manual.ManualMarked,"recommended clears manual selection");
       Check(scan.AppLocations.SelectMany(x=>x.Parts).All(x=>x.Chosen==x.Rule.Auto),"only recommended clears optional Temp");
   }
   for(int n=0;n<40&&!top.Any(b=>b.Name!="Windows"&&b.AppIcon!=null);n++)await System.Threading.Tasks.Task.Delay(200);
   Console.WriteLine("Application icons "+top.Count(b=>b.AppIcon!=null));
   save("compact");
   box.Text="用户缓存";w.UpdateLayout();
   var userCache=list.Items.Cast<Entry>().FirstOrDefault(e=>e.Name=="用户缓存");
   if(userCache!=null){
       p.GetType().GetMethod("ToggleBranch",flags).Invoke(p,new object[]{userCache});
       save("usercache");
       p.GetType().GetMethod("ToggleBranch",flags).Invoke(p,new object[]{userCache});
   }
   box.Clear();
   top=list.Items.Cast<Entry>().ToList();
   var tempRoot=top.SingleOrDefault(x=>x.Name=="临时文件");
   if(tempRoot!=null){
       var toggleTemp=p.GetType().GetMethod("ToggleBranch",flags);
       toggleTemp.Invoke(p,new object[]{tempRoot});
       list.ScrollIntoView(tempRoot.Children[0]);w.UpdateLayout();
       save("temp");
       toggleTemp.Invoke(p,new object[]{tempRoot});
   }
   var win=top.SingleOrDefault(x=>x.Name=="Windows");
   if(win!=null){
       Console.WriteLine("Windows "+win.Display+" "+string.Join(", ",win.Children.Select(c=>c.Type+" "+c.SelectableCount)));
       Check(win.AppIcon!=null&&win.Children.All(x=>x.PathSelectable&&x.Selection==x.Parts.Any(t=>t.Rule.Auto)),"Windows icon and recommended caches");
       list.ScrollIntoView(win);w.UpdateLayout();
       var row=(FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(win);
       Console.WriteLine("Collapsed height "+row.ActualHeight);
       Check(row.ActualHeight<=41&&win.ShowSubtitle==false,"compact collapsed height");
       var toggle=p.GetType().GetMethod("ToggleBranch",flags);
       toggle.Invoke(p,new object[]{win});w.UpdateLayout();
       Check(win.ShowSubtitle&&row.ActualHeight>45,"details only on expansion");
       list.ScrollIntoView(win.Children.Last());w.UpdateLayout();save("windows");
       var sample=win.Children.First(x=>x.PathSelectable);sample.Selection=true;
       Check(sample.CheckedBytes==sample.Size&&sample.Size>0,"Windows cache selection");
       sample.Selection=false;
       var bulk=p.GetType().GetMethod("ToggleBulkSelection",flags);
       foreach(var child in win.Children)child.Selection=false;
       bulk.Invoke(p,new object[]{win,"selectAll"});
       Check(win.AllMarked&&win.Children.Sum(x=>x.CheckedBytes)==win.Size,"select all Windows cache");
       bulk.Invoke(p,new object[]{win,"selectAll"});
       Check(win.Children.Where(x=>x.PathSelectable).All(x=>x.Selection==false),"clear Windows cache selection");
       toggle.Invoke(p,new object[]{win});
       box.Text="Windows";w.UpdateLayout();
       Check(list.Items.Cast<Entry>().Any(x=>x.Name=="Windows"&&x.IsBranch&&!x.ShowSubtitle),"search Windows in all stays compact");
       box.Clear();
   }
   string systemTemp=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"SystemTemp");
   long systemBytes;
   if(scan.Dirs.TryGetValue(systemTemp,out systemBytes)&&systemBytes>0){
       foreach(string query in new[]{"SystemTemp",systemTemp,"系统临时文件"}){
           box.Text=query;w.UpdateLayout();
           var parent=list.Items.Cast<Entry>().Single(x=>x.Name=="Windows");
           var location=parent.Children.Single(x=>x.Path.Equals(systemTemp,StringComparison.OrdinalIgnoreCase));
           Check(location.ManualPath&&location.Selection==false&&location.Type=="系统临时文件"&&scan.Optional.Contains(location)&&!scan.Recommended.Contains(location),"SystemTemp manual only "+query);
           if(query=="系统临时文件"){
               var expand=p.GetType().GetMethod("ToggleBranch",flags);
               expand.Invoke(p,new object[]{parent});w.UpdateLayout();
               save("systemtemp");
               expand.Invoke(p,new object[]{parent});
               Console.WriteLine("SystemTemp "+location.SelectableCount+" files "+location.Display+" of "+Entry.Format(systemBytes));
           }
       }
       box.Clear();
   }
   foreach(var target in new[]{@"C:\Program Files (x86)\Microsoft\Edge\Application",@"C:\Windows\SoftwareDistribution","安装包","Edge旧版","Windows更新包","lghub","Edge"}){
       box.Text=target;w.UpdateLayout();

       if(target=="lghub"||target.Contains("Edge")){
           var appRows=list.Items.Cast<Entry>().Where(x=>x.IsBranch).ToList();
           string path=target=="lghub"?@"C:\ProgramData\LGHUB\cache":@"C:\Program Files (x86)\Microsoft\Edge\Application";
           if(scan.Dirs.ContainsKey(path)&&scan.Dirs[path]>0&&(target=="lghub"||scan.AppLocations.Any(x=>x.Type.EndsWith("旧版")))){
               var hit=appRows.FirstOrDefault(e=>e.Children.Any(c=>Scanner.Under(c.Path,path)));
               Check(hit!=null&&hit.MatchedBytes>0,"visible in cleanup tree "+target);
               Console.WriteLine(target+" "+hit.Name+" matched "+Entry.Format(hit.MatchedBytes)+" selectable "+hit.Display);
               Check(!appRows.Any(e=>e.Name.StartsWith("WinOptimize")),"no unrelated apps");
               if(target=="Edge旧版")Check(hit.Children.All(c=>c.ManualPath&&!c.ManualMarked),"old versions require confirmation");
               if(target=="lghub")Check(hit.Children.Where(c=>c.Path.Equals(path,StringComparison.OrdinalIgnoreCase)).Sum(c=>c.Size)==scan.Dirs[path],"cache bytes match entire folder");
               var expand=p.GetType().GetMethod("ToggleBranch",flags);
               expand.Invoke(p,new object[]{hit});w.UpdateLayout();
               save(target=="lghub"?"lghub":target=="Edge"?"edge":"edge-old");
               expand.Invoke(p,new object[]{hit});
           }
           continue;
       }
       var children=list.Items.Cast<Entry>().SelectMany(x=>x.Children).ToList();
       Console.WriteLine(target+" "+string.Join(", ",children.Take(5).Select(x=>x.Type+" "+x.Display)));
       if(target.Contains("SoftwareDistribution")&&scan.Dirs.ContainsKey(target+@"\Download")){
          var downloads=scan.Files.Where(f=>Scanner.Under(f.Parent,target+@"\Download")).ToList();
          if(downloads.Any(f=>!f.SystemArea&&f.Full.Length<=255))
              Check(children.Any(x=>x.Type=="更新下载包"&&x.ManualPath&&!x.ManualMarked),"update payload requires review");
          else Check(!children.Any(x=>x.Type=="更新下载包"),"protected or overlength update files stay hidden");
       }
       if(target=="安装包"&&scan.Dirs.ContainsKey(@"C:\ProgramData\Package Cache"))Check(children.Any(x=>x.Type=="安装包缓存"&&x.ManualPath&&!x.ManualMarked),"installation packages listed for review");
       save(target=="安装包"?"packages":"update");
   }
   box.Clear();
   filter(2);
   Check(list.Items.Cast<Entry>().Where(b=>b.IsBranch).All(b=>b.Children.All(c=>c.PathSelectable&&c.Parts.All(t=>!t.Rule.Auto))),"optional filter");
   filter(0);
   foreach(int index in new[]{1,2,3,4,5})go(index,Scanner.Root);
   go(6,Scanner.Root);
   await System.Threading.Tasks.Task.Delay(400);
   Check(((Canvas)w.FindName("Map")).Children.Count>1,"map rendered");
   Check(((Canvas)w.FindName("Map")).Children.Cast<FrameworkElement>().All(t=>t.ToolTip!=null)&&tipText("MapDepth").Contains("双层"),"map hover explains tiles and layers");
   save("map");
   go(6,folder);
   box.Text="folder:";
   await System.Threading.Tasks.Task.Delay(70);
   box.Text="ext:exe "+alias;
   for(int wait=0;wait<100&&!(list.Items.Count==1&&((Entry)list.Items[0]).Name==alias+".exe");wait++)
       await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Count==1&&((Entry)list.Items[0]).Name==alias+".exe","latest result");
   box.Text="folder: payload";
   for(int wait=0;wait<100&&!(list.Items.Count==1&&((Entry)list.Items[0]).Name=="payload");wait++)
       await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Count==1&&((Entry)list.Items[0]).Folder&&((Entry)list.Items[0]).Name=="payload","map directory result");
   go(7,Scanner.Root);
   for(int wait=0;wait<100&&list.Items.Count!=250;wait++)await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Count==250 && list.Items.Cast<Entry>().All(x=>x.AppIcon!=null),"paged full disk and icons");
   Check(tipText("FileKind").Contains("筛选") && tipText("Next").Contains("保留") && tipText("Selection").Contains("其他页"),"file search hover explains selection scope");
   save("all");
   ((Button)w.FindName("Next")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(((TextBox)w.FindName("PageInput")).Text=="2","next page");
   if(all.Count>0){
       var kind=(ComboBox)w.FindName("FileKind");kind.SelectedIndex=1;
       for(int i=0;i<120&&(list.Items.Count==0||!list.Items.Cast<Entry>().All(x=>x.CanClean));i++)await System.Threading.Tasks.Task.Delay(50);
       Check(list.Items.Count>0&&list.Items.Cast<Entry>().All(x=>x.CanClean&&!x.Chosen),"cache filter shows only unselected verified caches");
       var first=(Entry)list.Items[0];
       list.ScrollIntoView(first);w.UpdateLayout();
       var mark=(CheckBox)Find(list.ItemContainerGenerator.ContainerFromItem(first),typeof(CheckBox),o=>((CheckBox)o).IsVisible);
       mark.IsChecked=true;mark.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       Check(first.Chosen&&((Button)w.FindName("Clean")).IsEnabled,"single cache selectable");
       kind.SelectedIndex=0;
       Check(!first.Chosen&&!((Button)w.FindName("Clean")).IsEnabled,"new filter clears file selection");
   }
   box.Text=alias+".exe";
   for(int wait=0;wait<100&&list.Items.Count!=1;wait++)await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Count==1&&((Entry)list.Items[0]).Path==Path.Combine(folder,alias+".exe"),"all files lookup");
   Check(((Entry)list.Items[0]).PathSelectable&&!((Entry)list.Items[0]).Chosen,"non-core file can be individually selected");
   box.Text=@"windows\system32\kernel32.dll";
   for(int wait=0;wait<100&&!list.Items.Cast<Entry>().Any(x=>x.Path.Equals(@"C:\Windows\System32\kernel32.dll",StringComparison.OrdinalIgnoreCase));wait++)
       await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Cast<Entry>().Any(x=>x.Path.Equals(@"C:\Windows\System32\kernel32.dll",StringComparison.OrdinalIgnoreCase)&&!x.PathSelectable),"critical file visible and locked");
   // Only pass exact paths inside the disposable fixture to the post-confirmation worker.
   string deleteSample=Path.Combine(folder,@"payload\a\b\Cache\entry.bin");
   var beforeCount=scan.Count;
   var beforeBytes=scan.Dirs[folder];
   var taskType=p.GetType().GetNestedType("DeleteItem",BindingFlags.NonPublic);
   var batch=Array.CreateInstance(taskType,2);
   int pos=0;
   foreach(string path in new[]{deleteSample,locked}){
       var file=scan.Files.Single(f=>f.Full==path);
       var item=Activator.CreateInstance(taskType,true);
       var row=scan.AppLocations.Single(e=>e.Evidence.Contains(file));
       taskType.GetField("Row",flags).SetValue(item,row);
       taskType.GetField("File",flags).SetValue(item,file);
       batch.SetValue(item,pos++);
   }
   box.Text=folder+@"\";
   for(int wait=0;wait<100&&!list.Items.Cast<Entry>().Any(e=>e.Path==deleteSample);wait++)await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Cast<Entry>().Any(e=>e.Path==deleteSample),"fixture visible before delete");
   var job=(System.Threading.Tasks.Task)p.GetType().GetMethod("DeleteConfirmed",flags).Invoke(p,new object[]{batch});
   Check(w.OwnedWindows.Count==1&&w.IsEnabled&&box.IsEnabled,"modeless cleanup progress");
   var progressButton=(Button)w.FindName("Refresh");
   var progressLabel=(TextBlock)w.FindName("RefreshLabel");
   var running=w.OwnedWindows.Cast<Window>().Single();
   Check(progressButton.IsEnabled&&progressLabel.Text=="进行中","toolbar progress available");
   running.Close();
   Check(!running.IsVisible,"close hides progress");
   for(int click=0;click<2;click++)progressButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(running.IsVisible&&w.OwnedWindows.Count==1,"toolbar reopens same progress once");
   running.Close();
   await job;
   Check(running.IsVisible&&progressLabel.Text=="重新扫描"&&progressButton.IsEnabled,"hidden progress becomes report and toolbar resets");
   Check(scan==p.GetType().GetField("scan",flags).GetValue(p)&&scan.Count==beforeCount-1&&scan.Dirs[folder]==beforeBytes-11,"same snapshot and incremental totals");
   Check(!File.Exists(deleteSample)&&File.Exists(locked)&&File.Exists(Path.Combine(folder,alias+".exe")),"deleted only requested unlocked file");
   Check(!scan.CacheAnalysis.Any(x=>x.Evidence.Any(f=>f.Full==deleteSample)),"cache analysis updated after removal");
   Check(box.Text==folder+@"\"&&list.Items.Cast<Entry>().All(e=>e.Path!=deleteSample)&&list.Items.Cast<Entry>().Any(e=>e.Path==locked),"search preserved and results updated");
   Check(!scan.MapChildren(Path.GetDirectoryName(deleteSample)).Any(e=>e.Path==deleteSample)&&!scan.AppLocations.Concat(scan.Optional).Concat(scan.Recommended).Any(e=>e.Evidence.Any(f=>f.Full==deleteSample)),"map and all cleanup filters updated");
   var report=w.OwnedWindows.Cast<Window>().Single();
   report.UpdateLayout();
   var failures=(ListBox)Find(report,typeof(ListBox),o=>true);
   Check(failures!=null&&failures.Items.Count==1&&Find(failures,typeof(TextBlock),o=>((TextBlock)o).Text.Contains(locked))!=null,"one detailed blocker in final summary");
   if(args.Length>0)SaveScreen(report,args[0]+".report.png");
   report.Close();
   stream.Dispose();
   var retry=Array.CreateInstance(taskType,1);
   retry.SetValue(batch.GetValue(1),0);
   await (System.Threading.Tasks.Task)p.GetType().GetMethod("DeleteConfirmed",flags).Invoke(p,new object[]{retry});
   Check(!File.Exists(locked)&&scan.Count==beforeCount-2&&scan.Dirs[folder]==beforeBytes-34,"unlocked file removed on retry without scan");
   report=w.OwnedWindows.Cast<Window>().Single();
   report.UpdateLayout();
   Check(Find(report,typeof(ListBox),o=>true)==null,"no stale failures on retry");
   report.Close();
   box.Text=deleteSample;
   await System.Threading.Tasks.Task.Delay(400);
   Check(!list.Items.Cast<Entry>().Any(e=>e.Path==deleteSample),"new query excludes deleted file");
   }catch(Exception ex){Console.WriteLine("FAIL "+ex);Environment.ExitCode=1;}
   w.Close();
  };
  tick.Start();app.Run(w);
  }
  }finally{Directory.Delete(folder,true);}
 }
}
