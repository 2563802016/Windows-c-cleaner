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
   var root=(FrameworkElement)w.Content;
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
   var scan=(Scanner)p.GetType().GetField("scan",flags).GetValue(p);
   Console.WriteLine("cache {0} entries, {1}, normal {2}, direct {3}, store {4}",scan.CacheAudit.Count,Entry.Format(scan.CacheAudit.Sum(x=>x.Size)),Entry.Format(scan.Pages[0].Where(x=>x.CanClean).Sum(x=>x.Size)),scan.Pages[1].Count(x=>x.CanUninstall),scan.Pages[1].Count(x=>x.StoreReady));
   var all=scan.Pages[0].Where(e=>e.CanClean).SelectMany(e=>e.Rule.Files).ToList();
   if(all.Count!=all.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() || scan.Pages[0].Any(e=>e.CanClean && e.Rule.Days==0 && e.Chosen)) throw new Exception("overlap");
   Console.WriteLine("unique "+all.Count+" recommended "+Entry.Format(scan.Pages[0].Where(e=>e.Chosen).Sum(e=>e.Size)));
   var members=scan.Groups.SelectMany(x=>x.Parts).ToList();
   if(members.Count!=members.Distinct().Count()||members.Sum(x=>x.Size)!=scan.Pages[0].Where(x=>x.CanClean).Sum(x=>x.Size)||scan.Groups.Any(x=>x.IsProtected&&x.Parts.Count>0))throw new Exception("inconsistent");

   var list=(ListBox)w.FindName("Rows");
   var top=list.Items.Cast<Entry>().ToList();
   Check(top.Count>0 && top.Select(e=>e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==top.Count && top.All(x=>x.IsBranch && !x.Open && !x.Selectable && !x.CanManual),"collapsed application groups "+top.Count);
   Check(top.All(b=>b.Children.Any(c=>c.PathSelectable)?b.Size==b.Children.Sum(c=>c.SelectableBytes):b.Size<0),"all parent sizes exclude read-only files");
   Check(((TextBlock)w.FindName("Amount")).Text==Entry.Format(top.Sum(b=>Math.Max(0,b.Size))),"top summary matches selectable group sizes");
   Action<Entry,string> clickAction=(node,tag)=>{
       list.ScrollIntoView(node);w.UpdateLayout();
       var action=(Button)Find((DependencyObject)list.ItemContainerGenerator.ContainerFromItem(node),typeof(Button),o=>((Button)o).Tag as string==tag && ((Button)o).IsVisible);
       string caption=tag=="selectManual"?node.ManualAction:tag=="selectOptional"?node.OptionalAction:node.AllAction;
       Check(action!=null && action.IsEnabled && (string)action.Content==caption,"bulk action rendered: "+caption);
       action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));w.UpdateLayout();
   };
   Action<Entry> clickBulk=node=>clickAction(node,"selectManual");
   var picked=p.GetType().GetMethod("Picked",flags);
   var chosen=((System.Collections.Generic.List<Entry>)picked.Invoke(p,null)).ToList();
   var largest=top.OrderByDescending(x=>x.Children.Count).First();
   var toggle=p.GetType().GetMethod("ToggleBranch",flags);
   string temp=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp");
   var userTemp=top.FirstOrDefault(e=>e.Children.Any(x=>x.Path==temp && x.HasOptionalParts));
   if(userTemp!=null){
       var item=userTemp.Children.Single(x=>x.Path==temp);
       Console.WriteLine("Temp total "+item.Display+" selectable "+item.PathSize+" default "+Entry.Format(item.CheckedBytes));
       toggle.Invoke(p,new object[]{userTemp});
       clickAction(userTemp,"selectAll");
       Check(item.Selection==true && item.CheckedBytes==item.Parts.Sum(y=>y.Size) && item.CheckedBytes<=item.Size,"Temp all selects full snapshot once");
       if(args.Length>0)SaveScreen(w,args[0]+".temp.png");
       ((Button)w.FindName("SelectAuto")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       toggle.Invoke(p,new object[]{userTemp});
   }
   toggle.Invoke(p,new object[]{largest});
   var mixed=top.First(e=>e.Children.Any(x=>x.ManualPath) && e.Children.Any(x=>x.HasOptionalParts));
   toggle.Invoke(p,new object[]{mixed});
   var original=mixed.Children.SelectMany(x=>x.Parts).Distinct().ToDictionary(x=>x,x=>x.Chosen);
   clickAction(mixed,"selectOptional");
   Check(mixed.AllOptionalMarked && mixed.Children.All(e=>!e.ManualMarked) && original.Where(x=>x.Key.Rule.Auto).All(x=>x.Key.Chosen==x.Value),"optional toggle preserves recommended and manual");
   clickAction(mixed,"selectOptional");
   Check(original.All(x=>x.Key.Chosen==x.Value),"second optional click restores initial state");
   clickBulk(mixed);
   clickAction(mixed,"selectAll");
   Check(mixed.AllMarked && mixed.Children.All(x=>x.PathSelectable?x.Selection==true:x.CheckedBytes==0),"select all includes every eligible path and skips read-only items");
   Check(mixed.Size==mixed.Children.Sum(x=>x.CheckedBytes) && mixed.Children.Sum(x=>x.CheckedBytes)==mixed.Children.Sum(x=>x.ManualPath?x.ManualBytes:x.Parts.Sum(y=>y.Size)),"exact bytes after select all");
   clickAction(mixed,"selectAll");
   Check(mixed.Children.All(x=>x.CheckedBytes==0 && !x.ManualMarked),"clear all three categories");
   ((Button)w.FindName("SelectAuto")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   toggle.Invoke(p,new object[]{mixed});
   w.UpdateLayout();
   Check(list.Items.Count==top.Count+Math.Min(largest.Children.Count,21) && !largest.DetailsOpen,"single category expanded without details panel");
   if(args.Length>0)SaveScreen(w,args[0]+".expanded.png");
   if(largest.Children.Count>20){
       var more=list.Items.Cast<Entry>().Single(x=>x.MoreFor==largest);
       toggle.Invoke(p,new object[]{more});
       Check(list.Items.Cast<Entry>().Count(x=>!x.IsBranch)==Math.Min(40,largest.Children.Count),"second batch without duplicate entries");
   }
   toggle.Invoke(p,new object[]{largest});
   var many=top.FirstOrDefault(e=>e.Children.Skip(20).Any(x=>x.ManualPath) && e.Children.Any(x=>x.Selectable));
   if(many!=null){
       var normal=many.Children.Where(e=>!e.ManualPath).ToDictionary(e=>e,e=>e.Selection);
       toggle.Invoke(p,new object[]{many});
       clickBulk(many);
       Check(many.AllManualMarked && many.Children.Skip(20).Any(x=>x.ManualMarked) && normal.All(pair=>pair.Key.Selection==pair.Value),"includes hidden matches and preserves regular/locked items");
       Check(top.Where(e=>e!=many).SelectMany(e=>e.Children).All(x=>!x.ManualMarked),"other applications untouched");
       if(args.Length>0)SaveScreen(w,args[0]+".marked.png");
       clickBulk(many);
       Check(!many.Children.Any(x=>x.ManualMarked) && normal.All(pair=>pair.Key.Selection==pair.Value),"bulk clear preserves non-manual state");
       toggle.Invoke(p,new object[]{many});
   }
   var expandAll=(Button)w.FindName("ToggleTree");
   expandAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   var rows=list.Items.Cast<Entry>().Where(x=>!x.IsBranch).ToList();
   Check(rows.Distinct().Count()==rows.Count && !scan.AppLocations.Except(rows).Any(),"expanded list contains every original item once");
   expandAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(list.Items.Count==top.Count && chosen.SequenceEqual((System.Collections.Generic.List<Entry>)picked.Invoke(p,null)),"collapse preserves selection");
   w.UpdateLayout();
   Check(((TextBox)w.FindName("Search")).Text=="" && rows.Count==scan.AppLocations.Count,"unfiltered WPF list "+rows.Count+" groups, files "+scan.Count);
   Check(rows.All(x=>x.Parts.All(y=>y.CanClean)),"all group actions require rules");
   var nav=p.GetType().GetMethod("Navigate",flags);
   nav.Invoke(p,new object[]{6,folder});
   var box=(TextBox)w.FindName("Search");
   box.Text="folder:";
   await System.Threading.Tasks.Task.Delay(70);
   box.Text="ext:exe "+alias;
   for(int wait=0;wait<100&&!(list.Items.Count==1&&((Entry)list.Items[0]).Name==alias+".exe");wait++)
       await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Count==1&&((Entry)list.Items[0]).Name==alias+".exe","map keeps latest request, native file filter");
   box.Text="folder: payload";
   for(int wait=0;wait<100&&!(list.Items.Count==1&&((Entry)list.Items[0]).Name=="payload");wait++)
       await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Count==1&&((Entry)list.Items[0]).Folder&&((Entry)list.Items[0]).Name=="payload","map directory result");
   foreach(int index in new[]{1,2,3}){
       nav.Invoke(p,new object[]{index,Scanner.Root});
       Check(list.Items.Cast<Entry>().All(x=>x.IsBranch),"collapsed view "+index);
       expandAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       Check(list.Items.Cast<Entry>().Count(x=>!x.IsBranch)==scan.Pages[index].Count,"all entries shown for "+index);
       expandAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   }
   nav.Invoke(p,new object[]{0,Scanner.Root});
   var sample=rows.Where(x=>x.Sources.Any(y=>Scanner.Under(y.Path,folder))).ToList();
   foreach(var e in sample)Console.WriteLine(e.Name+" "+e.Type+" "+e.Size+" bytes "+e.Advice);
   Check(sample.Count>0 && sample.All(x=>x.Name==id && !x.Selectable),"random unregistered owner, no normal cleanup");
   Check(rows.SelectMany(e=>e.Parts).Distinct().Count()==members.Count,"no standard rules lost");
   var product=top.Single(x=>x.Name==id);
   Check(product.Children.Count==sample.Count && !product.PathSelectable && product.MatchedBytes==sample.Sum(e=>e.Size) && product.Size==sample.Sum(e=>e.SelectableBytes),"all types in one application with no parent checkbox");
   Check(sample.Sum(x=>x.Size)==11+13+17+19+23+29+31+16,"exact total, no adjacent files or overlaps");
   Check(sample.Any(x=>x.Type=="并存旧版本" && x.Size==31),"older binary among two versions");
   Check(sample.Any(x=>x.Type=="待核对数据" && x.Size==16),"opaque hashed cluster");
   Check(sample.Any(x=>x.Matches(alias+" 缓存")),"executable alias");
   Check(!all.Any(x=>Scanner.Under(x.Path,folder)),"no candidates from simulated app");
   Check(scan.Obstacles.Any(x=>x.Path==locked && x.Name.Contains("占用")),"lock recognized");
   var simulated=new Entry(id,folder,0,"程序目录","",1){Installed=true};
   Check(scan.ProductCaches(simulated).Sum(x=>x.Size)==sample.Sum(x=>x.Size),"same evidence for uninstall review");
   Console.WriteLine("C drive, sizes above zero, source locations "+scan.CacheAudit.Count+", obstacles "+scan.Obstacles.Count);
   ((TextBox)w.FindName("Search")).Text=alias;
   w.UpdateLayout();
   Check(list.Items.Cast<Entry>().Count(x=>!x.IsBranch)==sample.Count,"WPF search by executable");
   ((TextBox)w.FindName("Search")).Text="";
   w.UpdateLayout();
   Check(list.Items.Count==top.Count,"clear search restores collapsed tree");
   if(args.Length>0){
   var root=(FrameworkElement)w.Content;
    var img=new RenderTargetBitmap((int)w.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
    img.Render(root);
    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
    using(var fs=File.Create(args[0]))png.Save(fs);
   }
   w.Width=940;w.UpdateLayout();
   var chips=(StackPanel)w.FindName("FilterChips");
   ((Button)chips.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   ((TextBox)w.FindName("Search")).Text=alias;
   w.UpdateLayout();
   var dir=list.Items.Cast<Entry>().Single(x=>x.Path==Path.Combine(folder,@"payload\a\b\Cache"));
   Check(dir.CanManual && !dir.Selectable && dir.PathSelectable,"unrecognized file in Cache visible under optional manual actions");
   list.ScrollIntoView(dir);w.UpdateLayout();
   var cb=(CheckBox)Find((DependencyObject)list.ItemContainerGenerator.ContainerFromItem(dir),typeof(CheckBox),o=>((CheckBox)o).IsVisible);
   Check(cb!=null && cb.IsChecked==false && !dir.ManualMarked,"path checkbox off initially");
   cb.IsChecked=true;cb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(dir.ManualMarked && dir.CheckedBytes==11 && list.Items.Cast<Entry>().Where(e=>e!=dir).All(e=>e.CheckedBytes==0),"check only one path");
   var parent=list.Items.Cast<Entry>().Single(e=>e.IsBranch);
   clickBulk(parent);
   Check(parent.AllManualMarked && parent.Children.Count(e=>e.ManualMarked)>1 && parent.ManualAction=="取消需确认","partial state to all manual paths");
   clickBulk(parent);
   Check(parent.Children.All(e=>!e.ManualMarked),"clear all manual paths");
   ((TextBox)w.FindName("Search")).Text=dir.Path;w.UpdateLayout();
   var oneApp=list.Items.Cast<Entry>().Single(x=>x.IsBranch);
   clickBulk(oneApp);
   Check(scan.AppLocations.Count(e=>e.ManualMarked)==1 && dir.ManualMarked,"path filter affects only its match");
   ((TextBox)w.FindName("Search")).Text=alias;w.UpdateLayout();
   parent=list.Items.Cast<Entry>().Single(e=>e.IsBranch);
   toggle.Invoke(p,new object[]{parent});toggle.Invoke(p,new object[]{parent});w.UpdateLayout();
   Check(dir.ManualMarked && ((TextBlock)w.FindName("Selection")).Text.Contains("11 B"),"selection and bytes preserved after collapse");
   dir.Selection=false;
   list.ScrollIntoView(dir);w.UpdateLayout();
   var manual=(Button)Find((DependencyObject)list.ItemContainerGenerator.ContainerFromItem(dir),typeof(Button),o=>((Button)o).Tag as string=="manual" && ((Button)o).IsVisible);
   Check(manual!=null,"manual action rendered");
   bool opened=false;
   w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
       var d=w.OwnedWindows.Cast<Window>().Single();
       var picker=(ListBox)Find(d,typeof(ListBox),o=>true);
       var filter=(TextBox)Find(d,typeof(TextBox),o=>true);
       Check(picker.Items.Count==1 && picker.SelectedItems.Count==0 && ((IndexedFile)picker.Items[0]).Full==Path.Combine(dir.Path,"entry.bin"),"exact list and empty manual selection");
       picker.SelectAll();filter.Text="entry";
       Check(picker.SelectedItems.Count==0,"filter resets selection");
       d.DialogResult=false;opened=true;
   }));
   manual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(opened && File.Exists(Path.Combine(dir.Path,"entry.bin")),"cancel preserves file");
   if(args.Length>2){
       w.Width=1160;
       ((TextBox)w.FindName("Search")).Text=args[1];w.UpdateLayout();
       var actual=list.Items.Cast<Entry>().Single(e=>e.Path==args[2]);
       var getList=typeof(Scanner).GetMethod("ManualList",flags);
       var available=(System.Collections.Generic.List<IndexedFile>)getList.Invoke(scan,new object[]{actual});
       Console.WriteLine("Optional UI: "+actual.Name+" "+actual.Type+" "+actual.Advice+" "+actual.Display+" / "+available.Count+" files / "+available.Sum(f=>f.Size)+" bytes");
       var files=actual.Sources[0].Evidence;
       Check(actual.PathSelectable && actual.Selection==false && available.Count==(files==null?Directory.GetFiles(actual.Path,"*",SearchOption.AllDirectories).Length:files.Count) && actual.Size==available.Sum(f=>f.Size),"requested path visible, exact size matches and no auto-selection");
       if(actual.Type=="诊断日志"){
           Check(actual.HasOptionalParts && available.All(f=>f.Name.EndsWith(".xlog",StringComparison.OrdinalIgnoreCase)) && actual.Parts.Sum(e=>e.Size)==actual.Size,"application log probe excludes sidecars, accurate optional size");
       }
       Check(list.Items.Cast<Entry>().Single(e=>e.IsBranch && e.Children.Contains(actual)).Children.Count>=1,"location grouped with its software");
       var visual=(FrameworkElement)w.Content;
       var screen=new RenderTargetBitmap((int)visual.ActualWidth,(int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);
       screen.Render(visual);var saved=new PngBitmapEncoder();saved.Frames.Add(BitmapFrame.Create(screen));
       using(var file=File.Create(args[0]+".optional.png"))saved.Save(file);
   }
   ((TextBox)w.FindName("Search")).Text="";
   var last=(Button)chips.Children[5];
   last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   w.UpdateLayout();
   expandAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(list.Items.Cast<Entry>().Any(x=>x.Path==locked) && list.Items.Cast<Entry>().All(x=>!x.Selectable),"obstacles filter read-only");
   // Only the isolated, generated sample is ever submitted to the confirmation dialog.
   ((Button)chips.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   ((TextBox)w.FindName("Search")).Text=alias;
   list.ScrollIntoView(dir);w.UpdateLayout();
   var rowCheck=(CheckBox)Find((DependencyObject)list.ItemContainerGenerator.ContainerFromItem(dir),typeof(CheckBox),o=>((CheckBox)o).IsVisible);
   rowCheck.IsChecked=true;rowCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(dir.ManualMarked && list.Items.Cast<Entry>().Where(e=>e.CheckedBytes>0).Single()==dir,"only the generated path marked for deletion");
   var again=(Button)w.FindName("Clean");
   var samplePath=Path.Combine(folder,@"payload\a\b\Cache\entry.bin");
   var testStep=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};
   int phase=0,attempt=0;
   testStep.Tick+=(sender,ev)=>{
       if(++attempt>600)throw new Exception("confirmation timeout");
       var d=w.OwnedWindows.Cast<Window>().FirstOrDefault(t=>t.IsVisible);
       if(d==null){
           if(phase==3 && (bool)p.GetType().GetField("ready",flags).GetValue(p)){
               Check(!File.Exists(samplePath) && File.Exists(Path.Combine(folder,@"payload\misc\notes.docx")),"confirmed deletion of one generated file and rescan");
               testStep.Stop();w.Close();
           }
           return;
       }
       if(phase==0){
           var picker=(ListBox)Find(d,typeof(ListBox),o=>true);
           Check(d.Title=="核对手动选择的路径" && picker.Items.Count==1 && ((string)picker.Items[0]).Contains(dir.Path),"path confirmation restricted to generated folder");
           phase=1;
           ((Button)Find(d,typeof(Button),o=>((Button)o).Content as string=="已了解风险，核对文件")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       }else if(phase==1){
           var preview=(ListBox)Find(d,typeof(ListBox),o=>true);
           Check(preview.Items.Count==1 && ((string)preview.Items[0]).EndsWith("    "+samplePath),"final confirmation matches generated file");
           phase=2;
           ((Button)Find(d,typeof(Button),o=>((Button)o).Content as string=="确认永久删除")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       }else if(phase==2){
           Check(d.Title=="清理完成" && !File.Exists(samplePath),"manual result dialog");
           phase=3;d.Close();
       }
   };
   testStep.Start();
   again.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  };
  tick.Start();app.Run(w);
  }
  }finally{Directory.Delete(folder,true);}
 }
}
