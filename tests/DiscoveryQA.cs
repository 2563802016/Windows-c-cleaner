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
   try{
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
   var chips=(StackPanel)w.FindName("FilterChips");
   var box=(TextBox)w.FindName("Search");
   var nav=p.GetType().GetMethod("Navigate",flags);
   Action<int,string> go=(n,path)=>{nav.Invoke(p,new object[]{n,path});w.UpdateLayout();};
   Action<int> filter=n=>{((Button)chips.Children[n]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));w.UpdateLayout();};
   Action<string> save=key=>{w.UpdateLayout();if(args.Length>0)SaveScreen(w,args[0]+"."+key+".png");};
   Check(scan.AppLocations.All(x=>!x.CanManual)&&!all.Any(x=>Scanner.Under(x.Path,folder)),"locked sample cannot be deleted");
   Check(scan.Files.Any(x=>x.Full==locked),"locked file still indexed");
   Check(chips.Children.Cast<Button>().All(x=>(string)x.Content!="受阻"),"obsolete filter removed");
   filter(5);
   Check(list.Items.Cast<Entry>().All(x=>x.IsBranch&&x.AppIcon!=null)&&list.Items.Count>0,"Windows native icons");
   ((Button)w.FindName("ToggleTree")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Check(list.Items.Cast<Entry>().Any(x=>x.Name.Contains("Installer"))&&list.Items.Cast<Entry>().All(x=>!x.PathSelectable),"Windows groups locked");
   save("windows");
   box.Text="Windows 更新";w.UpdateLayout();
   Check(list.Items.Count>0,"system area query");
   box.Clear();filter(0);
   foreach(int index in new[]{1,2,3,4,5})go(index,Scanner.Root);
   go(6,Scanner.Root);
   await System.Threading.Tasks.Task.Delay(400);
   Check(((Canvas)w.FindName("Map")).Children.Count>1,"map rendered");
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
   box.Text=@"windows\system32\kernel32.dll";
   for(int wait=0;wait<100&&!list.Items.Cast<Entry>().Any(x=>x.Path.Equals(@"C:\Windows\System32\kernel32.dll",StringComparison.OrdinalIgnoreCase));wait++)
       await System.Threading.Tasks.Task.Delay(50);
   Check(list.Items.Cast<Entry>().Any(x=>x.Path.Equals(@"C:\Windows\System32\kernel32.dll",StringComparison.OrdinalIgnoreCase)&&!x.PathSelectable),"critical file visible and locked");
   }catch(Exception ex){Console.WriteLine("FAIL "+ex);Environment.ExitCode=1;}
   w.Close();
  };
  tick.Start();app.Run(w);
  }
  }finally{Directory.Delete(folder,true);}
 }
}
