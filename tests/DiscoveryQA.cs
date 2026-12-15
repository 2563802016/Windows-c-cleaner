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
  tick.Tick+=(s,eventInfo)=>{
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
   var rows=list.Items.Cast<Entry>().ToList();
   Check(((TextBox)w.FindName("Search")).Text=="" && rows.Count==scan.Groups.Count,"unfiltered WPF list "+rows.Count+" groups, files "+scan.Count);
   Check(rows.All(x=>x.Parts.All(y=>y.CanClean)),"all group actions require rules");
   var sample=rows.Where(x=>x.Sources.Any(y=>Scanner.Under(y.Path,folder))).ToList();
   foreach(var e in sample)Console.WriteLine(e.Name+" "+e.Type+" "+e.Size+" bytes "+e.Advice);
   Check(sample.Count>0 && sample.All(x=>x.Name==id && !x.Selectable),"random unregistered owner, no normal cleanup");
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
   Check(list.Items.Count==sample.Count,"WPF search by executable");
   ((TextBox)w.FindName("Search")).Text="";
   w.UpdateLayout();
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
   Check(dir.CanManual && !dir.Selectable,"unrecognized file in Cache visible under optional manual actions");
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
       Check(actual.ManualButton && available.Count==Directory.GetFiles(actual.Path,"*",SearchOption.AllDirectories).Length && actual.Size==available.Sum(f=>f.Size),"requested path visible, exact size matches and no auto-selection");
       var visual=(FrameworkElement)w.Content;
       var screen=new RenderTargetBitmap((int)visual.ActualWidth,(int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);
       screen.Render(visual);var saved=new PngBitmapEncoder();saved.Frames.Add(BitmapFrame.Create(screen));
       using(var file=File.Create(args[0]+".optional.png"))saved.Save(file);
   }
   ((TextBox)w.FindName("Search")).Text="";
   var last=(Button)chips.Children[5];
   last.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   w.UpdateLayout();
   Check(list.Items.Cast<Entry>().Any(x=>x.Path==locked) && list.Items.Cast<Entry>().All(x=>!x.Selectable),"obstacles filter read-only");
   // Only the isolated, generated sample is ever submitted to the confirmation dialog.
   ((Button)chips.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   ((TextBox)w.FindName("Search")).Text=alias;
   list.ScrollIntoView(dir);w.UpdateLayout();
   var again=(Button)Find((DependencyObject)list.ItemContainerGenerator.ContainerFromItem(dir),typeof(Button),o=>((Button)o).Tag as string=="manual" && ((Button)o).IsVisible);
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
           Check(picker.Items.Count==1 && ((IndexedFile)picker.Items[0]).Full==samplePath,"only generated sample in test selection");
           picker.SelectAll();
           phase=1;
           ((Button)Find(d,typeof(Button),o=>((Button)o).Content as string=="核对删除清单")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       }else if(phase==1){
           var preview=(ListBox)Find(d,typeof(ListBox),o=>true);
           Check(preview.Items.Count==1 && ((string)preview.Items[0]).EndsWith("    "+samplePath),"final confirmation matches generated file");
           phase=2;
           ((Button)Find(d,typeof(Button),o=>((Button)o).Content as string=="我已了解风险，永久删除")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       }else if(phase==2){
           Check(d.Title=="手动删除完成" && !File.Exists(samplePath),"manual result dialog");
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
