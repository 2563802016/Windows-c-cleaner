using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using IOPath = System.IO.Path;
using WpfPath = System.Windows.Shapes.Path;

namespace CleanC {
public partial class MainWindowController {
    public Window Window { get; private set; }
    Scanner scan;
    AppIcons appIcons;
    ListBox rows;
    TextBox search;
    Canvas map;

    Button[] navButtons = new Button[8];
    TextBlock[] navCounts = new TextBlock[8];
    WpfPath[] navIcons = new WpfPath[8];
    Button[] chipButtons = new Button[FilterLabels.Length];

    static readonly string[] Titles = { "垃圾清理", "已装软件", "应用数据", "大文件", "个人目录", "目录浏览", "空间地图", "C 盘文件" };
    static readonly string[] FilterLabels = { "全部", "推荐", "可选", "缓存分析" };
    const string RescanHint="重新读取 C 盘文件，刷新占用大小并恢复默认勾选。扫描不会删除文件。";
    static readonly string[] PageTips = {
        "按软件查看可以清理的文件。先看推荐项，勾选后再确认删除。",
        "查看已安装的软件、安装位置和卸载入口。",
        "查看各软件的设置、存档和其他本地数据占了多少空间。",
        "查找单个达到 100 MB 的文件。按大小排序，先看最占空间的文件。",
        "查看桌面、下载、文档等个人文件夹的占用。",
        "按文件夹逐层查看占用。双击文件夹进入下一级。",
        "色块越大，占用越多。点击文件夹色块查看里面的内容。",
        "搜索已扫描到的 C 盘文件，包含系统文件和隐藏文件。受保护的文件不能勾选。"
    };
    static readonly string[] FilterTips = {
        "按软件列出所有能勾选的项目，包括推荐项和可选项。",
        "默认勾选这些文件，清理会保留登录状态、插件和个人文件。",
        "默认不勾选。这里包含个人数据，删除登录信息会退出登录，删除存档会丢失进度。",
        "按用途查看缓存。每类先列能勾选的文件，再列带锁的文件。鼠标停在色条上可看详情。"
    };
    static readonly string[] Hints = {
        "默认只选推荐项，保留登录、插件和个人文件。",
        "点击「卸载」并确认后启动卸载。「系统设置」打开 Windows 应用列表。带「约」的大小为软件登记值。",
        "聊天记录、设置和存档请在软件里管理。",
        "仅列出 100 MB 及以上单文件，虚拟磁盘或镜像请核对后再处理。",
        "个人用户目录仅供容量分析，请在备份后自行整理。",
        "仅显示可读文件与目录，点击展开详情，双击文件夹下钻。",
        "面积代表已统计的文件大小，点击色块下钻。", "查询已索引的所有 C 盘文件。"
    };

    int page;
    int trashFilter;
    bool ascending, ready, cleaning,rankRows=true;
    long cleanableBytes;
    string folder = Scanner.Root;
    List<Entry> view, children;
    CancellationTokenSource stop;
    DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };

    T Find<T>(string name) where T : class { return (T)Window.FindName(name); }
    TextBlock T(string n) { return Find<TextBlock>(n); }
    Button B(string n) { return Find<Button>(n); }
    static Brush Color(string s) { return (Brush)new BrushConverter().ConvertFromString(s); }
    void Show(string n, bool show) { Find<FrameworkElement>(n).Visibility = show ? Visibility.Visible : Visibility.Collapsed; }

    public void Initialize() {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml")) {
            Window = (Window)XamlReader.Load(stream);
        }
        Window.Height = Math.Min(Window.Height, SystemParameters.WorkArea.Height - 24);
        Window.Width = Math.Min(Window.Width, SystemParameters.WorkArea.Width - 24);

        SetupAppleChrome();

        rows = Find<ListBox>("Rows");
        map = Find<Canvas>("Map");
        search = Find<TextBox>("Search");
        search.ToolTip="输入名字、拼音、首字母或路径来查找。\n输入 *.log 查日志，size:>10mb 查大于 10 MB 的文件，dm:今天 查今天改过的文件。\n可用空格组合多个条件。开头加单引号可关闭模糊匹配。";

        AssignChromeIcons();
        BuildNavRail();
        BuildFilterChips();
        Window.SizeChanged+=(s,e)=>{
            bool small=e.NewSize.Width<1000, narrow=e.NewSize.Width<1100;
            Find<Border>("SearchBoxWrap").Width=small?104:narrow?125:188;
            T("CountText").Margin=small?new Thickness(4,1,6,0):new Thickness(8,1,14,0);
            double pad=small?4:narrow?6:11;
            foreach(var chip in chipButtons)chip.Padding=new Thickness(pad,4,pad,4);
        };
        WireEvents();
        WireFeatures();
    }

    void SetupAppleChrome() {
        var chrome = new WindowChrome {
            CaptionHeight = 52,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            UseAeroCaptionButtons = false
        };
        WindowChrome.SetWindowChrome(Window, chrome);

        // Allow clicking interactive controls inside the top 52px caption zone
        foreach (string name in new[] { "GuideBtn", "WindowButtons", "SearchBoxWrap", "ExportBtn", "Refresh", "Up", "SegWrap", "AppToolsWrap" }) {
            var el = Find<UIElement>(name);
            if (el != null) WindowChrome.SetIsHitTestVisibleInChrome(el, true);
        }

        foreach(string name in new[]{"Heading","CountText"}){
            var label=T(name);
            WindowChrome.SetIsHitTestVisibleInChrome(label,true);
            label.MouseLeftButtonDown+=(s,e)=>{
                if(e.ClickCount==2)B("BtnMax").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else if(e.LeftButton==MouseButtonState.Pressed)Window.DragMove();
            };
        }
        B("BtnClose").Click += (s, e) => Window.Close();
        B("BtnMin").Click += (s, e) => { Window.WindowState = WindowState.Minimized; };
        B("BtnMax").Click += (s, e) => {
            Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        };

        Window.StateChanged += (s, e) => {
            bool maximized = Window.WindowState == WindowState.Maximized;
            Find<Grid>("RootGrid").Margin = maximized ? new Thickness(7) : new Thickness(0);
            B("BtnMax").Tag = maximized ? "max" : null;
        };
    }

    void AssignChromeIcons() {
        try {
            using (var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AppIcon.png")) {
                if (iconStream != null) {
                    var decoder = BitmapDecoder.Create(iconStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var frame = decoder.Frames[0];
                    Find<Image>("BrandImg").Source = frame;
                    Window.Icon = frame;
                }
            }
        } catch { }
        Find<WpfPath>("ExportIcon").Data = Icons.ExportCsv;
        Find<WpfPath>("RefreshIcon").Data = Icons.Refresh;
        Find<WpfPath>("SearchIcon").Data = Icons.Search;
        Find<WpfPath>("UpIcon").Data = Icons.ArrowUp;
        Find<WpfPath>("EmptyIcon").Data = Icons.Sparkle;
        Find<WpfPath>("UpdateIcon").Data = Icons.UpdateArrow;
        Find<WpfPath>("FeedbackIcon").Data = Icons.Feedback;
    }

    void BuildNavRail() {
        var g1 = Find<StackPanel>("NavGroup1");
        var g2 = Find<StackPanel>("NavGroup2");
        var iconGeoms = new[] {
            Icons.NavTrash, Icons.NavApps, Icons.NavData, Icons.NavLarge,
            Icons.NavUser, Icons.NavTree, Icons.NavMap, Icons.Search
        };

        var navStyle = (Style)Window.Resources["NavBtn"];
        for (int i = 0; i < Titles.Length; i++) {
            int index = i;
            var icon = new WpfPath {
                Width = 14, Height = 14, Stretch = Stretch.Uniform,
                Data = iconGeoms[i],
                Stroke = Color("#6E6E73"),
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center
            };
            var label = new TextBlock {
                Text = Titles[i], VerticalAlignment = VerticalAlignment.Center, FontSize = 13
            };
            var count = new TextBlock {
                Text = "", FontSize = 11, Foreground = Color("#86868B"),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(count, Dock.Right);

            var dock = new DockPanel { LastChildFill = true };
            dock.Children.Add(count);
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(icon);
            left.Children.Add(label);
            dock.Children.Add(left);

            var b = new Button { Content = dock, Style = navStyle, ToolTip = PageTips[i] };
            b.Click += (s, e) => Navigate(index, Scanner.Root);
            navButtons[i] = b;
            navIcons[i] = icon;
            navCounts[i] = count;

            if (i < 4) g1.Children.Add(b);
            else g2.Children.Add(b);
        }
    }

    void BuildFilterChips() {
        var panel = Find<StackPanel>("FilterChips");
        var segStyle = (Style)Window.Resources["SegBtn"];
        for (int i = 0; i < FilterLabels.Length; i++) {
            int idx = i;
            var chip = new Button { Content = FilterLabels[i], Style = segStyle, ToolTip = FilterTips[i] };
            chip.Click += (s, e) => {
                trashFilter = idx;
                StyleFilterChips();
                Render();
            };
            chipButtons[i] = chip;
            panel.Children.Add(chip);
        }
        StyleFilterChips();
    }

    void StyleFilterChips() {
        for (int i = 0; i < chipButtons.Length; i++) {
            bool active = (i == trashFilter);
            chipButtons[i].Background = active ? Brushes.White : Brushes.Transparent;
            chipButtons[i].BorderBrush = active ? Color("#D8D8DC") : Brushes.Transparent;
            chipButtons[i].BorderThickness = active ? new Thickness(0.75) : new Thickness(0);
            chipButtons[i].Foreground = active ? Color("#059669") : Color("#6E6E73");
            chipButtons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    void WireEvents() {
        B("Refresh").Click += (s, e) => { if (progressWindow != null) ShowProgress(); else if (timer.IsEnabled && stop != null) stop.Cancel(); else Run(); };
        B("ExportBtn").Click += (s, e) => ExportCurrent();
        B("Up").Click += (s, e) => Navigate(page, Scanner.ParentOf(folder) ?? Scanner.Root);
        rows.PreviewKeyDown+=KeyOnTree;
        B("ToggleTree").Click+=(s,e)=>ToggleAll();
        B("Sort").Click += (s, e) => {
            if(cacheAnalysis)cacheAscending=!cacheAscending;
            else if(search.Text.Trim().Length==0)ascending=!ascending;
            else if(rankRows){rankRows=false;ascending=false;}
            else if(!ascending)ascending=true;
            else{rankRows=true;ascending=false;}
            Render();
        };
        B("GuideBtn").Click += (s,e)=>ShowGuide();
        B("SelectAuto").Click += (s, e) => Choose(true);
        B("SelectNone").Click += (s, e) => Choose(false);
        B("Clean").Click += (s, e) => Clean();
        B("ClearSearch").Click += (s, e) => search.Clear();
        B("UpdateBtn").Click += (s, e) => OpenUpdateDialog();
        B("FeedbackBtn").Click += (s, e) => OpenFeedbackDialog();

        search.TextChanged += (s, e) => {
            bool empty = search.Text.Length == 0;
            if(empty){rankRows=true;mapSort=0;showSimilar=false;}
            Show("Placeholder", empty);
            Show("ClearSearch", !empty);
            if(page>=6 && ready) { ResetCacheSelection();B("Clean").IsEnabled=false; CancelMapSearch(); B("ExportBtn").IsEnabled=false; mapDelay.Start(); } else Render();
        };

        rows.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RowAction));
        rows.MouseLeftButtonUp += (s, e) => {
            var obj = e.OriginalSource as DependencyObject;
            while (obj != null && obj != rows) {
                if (obj is ButtonBase) return;
                var g = obj as Grid;
                if (g != null && (string)g.Tag == "expand") {
                    var item = g.DataContext as Entry;
                    if(item!=null && item.IsBranch)ToggleBranch(item);
                    else if (item != null)item.Open=!item.Open;
                    return;
                }
                obj = VisualTreeHelper.GetParent(obj);
            }
        };
        rows.MouseDoubleClick += (s, e) => {
            for(var p=e.OriginalSource as DependencyObject;p!=null && p!=rows;p=VisualTreeHelper.GetParent(p))
                if(p is ButtonBase)return;
            var row = ItemsControl.ContainerFromElement(rows, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (row != null) {
                var item = row.DataContext as Entry;
                if (item != null && item.Folder && !item.NotRead && (!item.IsProtected || item.WindowsItem) && !e.Handled) {
                    if(page>=6)scan.Index.Visit(item);
                    Navigate(page>=6 || item.WindowsItem ? 6 : 5, item.Path);
                    e.Handled = true;
                }
            }
        };

        Window.SizeChanged+=(s,e)=>{map.Height=Math.Max(130, Math.Min(328,Window.ActualHeight*0.37-36));};
        map.SizeChanged += (s, e) => Draw();
        Find<Grid>("Track").SizeChanged += (s, e) => Drive();

        timer.Tick += (s, e) => {
            if (scan != null) {
                T("Status").Text = "已读取 " + scan.Count.ToString("N0") + " 个文件";
                T("EmptyHint").Text = scan.Current;
            }
        };

        Window.Closing += (s, e) => {
            if (cleaning) e.Cancel = true;
            else if (stop != null) stop.Cancel();
        };
        Window.Closed += (s, e) => { removalCheck++; pendingRemovals.Clear(); };
        Window.Activated += (s, e) => RecheckRemovals();
        Window.Loaded += (s, e) => { Run(); CheckUpdatesOnStartup(); };
    }

    void Drive() {
        try {
            var disk = new DriveInfo("C");
            long space = disk.AvailableFreeSpace;
            long total = disk.TotalSize;
            long used = Math.Max(0, total - space);
            double percent = total > 0 ? (double)used / total : 0;

            T("Free").Text = "可用  " + Entry.Format(space);
            T("Percent").Text = Entry.Format(used) + " / " + Entry.Format(total) + "  (" + percent.ToString("P1") + ")";
            T("UsedText").Text = "已占用 " + Entry.Format(used);

            var badge = Find<Border>("DriveBadge");
            var health = T("DriveHealth");
            var usedStatic = Find<Border>("UsedStatic");
            var usedClean = Find<Border>("UsedClean");

            if (percent >= 0.90) {
                T("Free").Foreground = Color("#D70015");
                badge.Background = Color("#FFECEB");
                health.Foreground = Color("#D70015");
                health.Text = "空间紧张";
                usedStatic.Background = Color("#FF3B30");
            } else if (percent >= 0.78) {
                T("Free").Foreground = Color("#B45309");
                badge.Background = Color("#FFF6E5");
                health.Foreground = Color("#B45309");
                health.Text = "建议释放";
                usedStatic.Background = Color("#059669");
            } else {
                T("Free").Foreground = Color("#059669");
                badge.Background = Color("#E8F8F0");
                health.Foreground = Color("#059669");
                health.Text = "空间充裕";
                usedStatic.Background = Color("#059669");
            }

            var track=Find<Grid>("Track");
            double trackW = track.ActualWidth;
            long cleanSlice = Math.Min(used, Math.Max(0, cleanableBytes));
            long staticSlice = Math.Max(0, used - cleanSlice);
            double wTotal = total > 0 ? trackW * ((double)used / total) : 0;
            double wClean = total > 0 ? Math.Max(cleanSlice > 0 ? 4 : 0, trackW * ((double)cleanSlice / total)) : 0;
            double wStatic = Math.Max(0, wTotal - wClean);

            var driveTip=(ToolTip)Find<Border>("DriveCard").ToolTip;
            driveTip.Content=new {
                Total=Entry.Format(total), Used="已用 "+Entry.Format(used)+"，占总容量的 "+percent.ToString("P1"),
                UsedColor=usedStatic.Background, OtherLabel=ready?"其他已用空间（含系统和锁定文件）":"已用空间",
                Other=Entry.Format(staticSlice), Available=ready?Entry.Format(cleanableBytes):"待统计", Free=Entry.Format(space),
                Explanation=ready?"浅绿色包含推荐项和可选项。默认勾选的推荐项共 "+T("Recommended").Text+"。本次已选大小见「垃圾清理」右下角。":
                    "扫描完成后，这里会显示全盘可清理和推荐项的大小。"
            };
            badge.ToolTip="C 盘已用 "+percent.ToString("P1")+"，剩余 "+Entry.Format(space)+"。"+
                (percent>=0.78?"可先清理推荐项。":"当前空间充足。");
            usedStatic.Width = wStatic;
            usedClean.Width = Math.Min(wTotal, wClean);
            usedStatic.CornerRadius = wClean > 0 ? new CornerRadius(5, 0, 0, 5) : new CornerRadius(5);
            usedClean.CornerRadius = new CornerRadius(0, 5, 5, 0);
        } catch { }
    }

    void Lock(bool busy) {
        ready = !busy;
        Find<StackPanel>("NavGroup1").IsEnabled = !busy;
        Find<StackPanel>("NavGroup2").IsEnabled = !busy;
        search.IsEnabled = !busy;
        B("Sort").IsEnabled = !busy;
        B("SelectAuto").IsEnabled = !busy;
        B("SelectNone").IsEnabled = !busy;
        B("ExportBtn").IsEnabled = !busy;
        Find<StackPanel>("FilterChips").IsEnabled = !busy;

        if (!busy) return;
        cleanableBytes = 0;
        Show("TableHeader", false);
        Show("ScopeBar",false);Show("MapTools", false); Show("AppToolsWrap", false); CancelMapSearch();
        Show("Rows", false);
        Show("Map", false);
        Show("Empty", true);
        Show("Busy", true);
        Show("Up", false);
        B("Clean").IsEnabled = false;
        T("Selection").Text = "";
        T("Selection").ToolTip=null;
        T("Status").ToolTip="正在统计已读到的文件和目录。扫描不会删除文件。";
        B("Clean").ToolTip="扫描完成后可以选择要清理的文件。";
        T("EmptyHint").Text = "";
        T("Heading").Text = "正在扫描";
        T("Heading").ToolTip=null;
        T("CountText").ToolTip=null;
        T("CountText").Text = "";
        T("Amount").Text = "—";
        T("Recommended").Text = "—";
        T("SidebarShieldText").Text = Program.IsAdministrator()?"管理员扫描中":"正在扫描 C 盘";
        Find<Ellipse>("StatusDot").Fill = Color("#F59E0B");
    }

    readonly Dictionary<string,string> lastFailures=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    async void Run() {
        if (cleaning || timer.IsEnabled) return;
        pendingRemovals.Clear();
        ResetCacheSelection();mapLevels.Clear();
        Lock(true);
        Drive();
        rows.ItemsSource = null;
        view = children = null;
        roots.Clear();visible=null;rows.ItemsSource=null;
        map.Children.Clear();
        for (int i = 0; i < navCounts.Length; i++) {
            navCounts[i].Text = "";
            navButtons[i].ToolTip=PageTips[i];
        }

        if(stop!=null)stop.Cancel();
        if(scan!=null)scan.Dispose();
        scan = new Scanner();
        appIcons=new AppIcons();
        foreach(var pair in lastFailures)scan.PreviousFailures[pair.Key]=pair.Value;
        matched = null; mapData = null; previousSearch=null;
        stop = new CancellationTokenSource();
        T("EmptyTitle").Text = "正在只读分析 C 盘空间";
        T("Hint").Text = "全盘只读索引  ·  系统文件与未核验内容锁定";
        T("RefreshLabel").Text = "停止";
        B("Refresh").ToolTip="停止本次扫描。文件会保留。";
        timer.Start();

        try {
            await Task.Run(() => {
                scan.Scan(stop.Token);
            });
            stop.Token.ThrowIfCancellationRequested();
            timer.Stop();
            Lock(false);

            UpdateTotals();
            Cleaner.WriteLog("扫描完成：读取 " + scan.Count + " 个文件，可勾选位置 " + scan.AppLocations.Count + " 个，其中待确认 " + scan.AppLocations.Count(x=>x.ManualPath) + " 个");
            LoadIcons(scan,stop.Token);
            lastReview=null;postRows.Clear();
            Navigate(0, Scanner.Root);
        } catch (Exception ex) {
            Lock(true);
            Show("Busy", false);
            Find<Ellipse>("StatusDot").Fill = Color("#8E8E93");
            T("SidebarShieldText").Text = "扫描已中断";
            T("Status").ToolTip="本次扫描没有完成。点「重新扫描」重新统计。";
            T("EmptyHint").Text = "点击右上方「重新扫描」开始";
            T("EmptyTitle").Text = ex is OperationCanceledException ? "扫描已停止" : ex.Message;
        } finally {
            timer.Stop();
            T("RefreshLabel").Text = "重新扫描";
            B("Refresh").ToolTip=RescanHint;
        }
    }

    void UpdateTotals(){
        var cleanable = scan.Pages[0].Where(x => x.CanClean).ToList();
        cleanableBytes = scan.AppLocations.Sum(x=>x.SelectableBytes);

        T("Amount").Text = Entry.Format(cleanableBytes);
        T("Recommended").Text = Entry.Format(cleanable.Where(x => x.Rule.Auto).Sum(x => x.Size));
        Drive();

        for (int i = 0; i < 5; i++) {
            navCounts[i].Text = (i==0?scan.AppLocations.Select(r=>r.OwnerLabel).Distinct(StringComparer.OrdinalIgnoreCase).Count():scan.Pages[i].Count).ToString();
        }

        Find<Ellipse>("StatusDot").Fill = Color("#10B981");
        T("SidebarShieldText").Text = Program.IsAdministrator()?"管理员扫描完成":"扫描完成";
        T("Status").ToolTip = scan.ScanMethod+" · 已扫描可读目录合计 " + Entry.Format(scan.Dirs.ContainsKey(Scanner.Root) ? scan.Dirs[Scanner.Root] : 0);
        navCounts[7].Text=scan.Count.ToString("N0");
        for(int i=0;i<navCounts.Length;i++){
            string count=navCounts[i].Text;
            string unit=i==0?" 组":i==7?" 个文件":" 项";
            navButtons[i].ToolTip=Titles[i]+(count.Length>0?"  ·  "+count+unit:"")+"\n"+PageTips[i];
        }
        T("Status").Text = string.Format("{0:N0} 文件 · {1:N0} 目录",scan.Count,scan.Dirs.Count);
    }

    void ApplyIcons(Dictionary<Entry,ImageSource> images){
        foreach(var pair in images)pair.Key.AppIcon=pair.Value;
        if(appTree)foreach(var node in roots)
            node.AppIcon=node.Children.Select(e=>e.AppIcon).FirstOrDefault(i=>i!=null);
    }

    async void LoadIcons(Scanner snapshot,CancellationToken token){
        // Shell calls may be slow. Publish only completed, frozen images on the UI thread.
        var icons=new AppIcons();
        try {
            var quick=await Task.Run(()=>icons.CleanupIcons(snapshot,token),token);
            if(token.IsCancellationRequested || snapshot!=scan)return;
            ApplyIcons(quick);
            var images=await Task.Run(()=>icons.Populate(snapshot,token),token);
            if(token.IsCancellationRequested || snapshot!=scan)return;
            appIcons=icons;
            ApplyIcons(images);
            if(page>=5 && children!=null)icons.ApplyToBrowser(children);
            if(page>=6 && view!=null)icons.ApplyToBrowser(view);
            var active=new HashSet<string>(snapshot.Pages[2].Where(x=>x.AppIcon!=null).Select(x=>x.Path),StringComparer.OrdinalIgnoreCase);
            if(snapshot.Review.RemoveAll(x=>active.Contains(x.Path))>0 && ready){
                B("Leftovers").Content="残留排查 "+snapshot.Review.Count;
                if(page==1 && programMode==1)Render();
            }
        }catch(OperationCanceledException){}
        catch(Exception ex){Cleaner.WriteLog("图标加载失败 "+ex.GetType().Name);}
    }

    void Navigate(int index, string path) {
        if (!ready) return;
        if (index >= 5) {
            try { children = index==7?new List<Entry>():index == 6 ? scan.MapChildren(path).OrderByDescending(x=>x.Size).ToList() : scan.Browse(path); appIcons.ApplyToBrowser(children); }
            catch (Exception ex) { ShowInfoDialog("无法读取目录", ex.Message); return; }
        }
        CancelMapSearch();
        B("ExportBtn").IsEnabled=true;
        previousSearch=null;
        matched=null;
        if(index!=1) programMode=0;
        ResetCacheSelection();
        page = index;
        if (page == 1) RecheckRemovals();
        Show("DriveCard",index<6);Show("ScopeBar",index>=6);
        Show("MapTools", index >= 6); Show("AppToolsWrap", index == 1);
        Show("After", lastReview != null);
        B("Leftovers").Content="残留排查 "+scan.Review.Count;
        T("Heading").MaxWidth=index>=5?190:320;
        folder = path;
        T("Placeholder").Text=index==7?"搜索全部 C 盘文件":"搜索";
        if(index==7){recursive=false;Find<ComboBox>("FileKind").SelectedIndex=0;}
        ascending = false;rankRows=true;mapSort=0;showSimilar=false;

        for (int i = 0; i < navButtons.Length; i++) {
            bool active = (i == page);
            navButtons[i].Background = active ? Color("#E6F6EE") : Brushes.Transparent;
            navButtons[i].Foreground = Color(active ? "#065F46" : "#1D1D1F");
            navButtons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            navIcons[i].Stroke = Color(active ? "#059669" : "#6E6E73");
            navCounts[i].Foreground = Color(active ? "#059669" : "#86868B");
        }

        Show("SegWrap", page == 0);
        Show("Up", page >= 5 && folder != Scanner.Root);
        Show("TableHeader", page < 6);
        Show("Sort", page != 6);
        Show("TypeHead", page != 6);
        Show("AdviceHead", page != 6);
        T("Hint").Text = Hints[page];

        search.Clear();
        Render();
        UpdateSelectionSummary();
    }

    void Render(bool keepProgramRows = false) {
        if (!ready) return;
        string q = search.Text.Trim();
        T("TypeHead").Text=cacheAnalysis?"文件数":page==0?"匹配占用":"类型";
        if(page>=6) { RenderMap(q); return; }
        var src = page >= 5 ? children : scan.Pages[page];
        if(page==1) src=ProgramView();
        IEnumerable<Entry> filtered = src;

        if (page == 0) {
            if (trashFilter == 0) filtered = scan.AppLocations;
            else if (trashFilter == 1) filtered = scan.Recommended;
            else if (trashFilter == 2) filtered = scan.Optional;
            else if (cacheAnalysis) filtered = scan.CacheAnalysis;
        }

        if (q.Length > 0) {
            var entries=filtered.ToList();
            string path=q.Trim('"').Replace('/','\\').TrimEnd('\\');
            if(page==0 && path.Length>=2 && path[1]==':')
                filtered=entries.Where(x=>Scanner.Under(x.Path,path)||
                    (x.Evidence!=null&&x.Evidence.Any(f=>Scanner.Under(f.Full,path))));
            else{
                var ids=Native.Filter(q,entries,useTree?(Func<Entry,string>)Category:null);
                filtered=ids.Select(i=>entries[i]);
                if(appTree&&q.Length>1&&!q.Any(c=>"*?!:".Contains(c))){
                    string key=q.Replace(" ","");
                    var direct=entries.Where(x=>x.Path.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0
                        ||x.Name.Replace(" ","").IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0
                        ||x.OwnerLabel.Replace(" ","").IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0
                        ||x.Type.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0
                        ||x.Type.EndsWith("旧版")&&x.SearchTerms.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0
                        ||x.Type=="更新下载包"&&x.SearchTerms.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0).ToList();
                    if(direct.Count>0)filtered=direct.OrderByDescending(x=>x.Type.EndsWith("旧版"))
                        .ThenByDescending(x=>x.Size);
                }
            }
        }

        if(cacheAnalysis)view=filtered.OrderBy(e=>!e.PathSelectable).ThenBy(e=>cacheAscending?e.Size:-e.Size).ToList();
        else if(q.Length>0 && rankRows)view=filtered.ToList();
        else if (page == 0) {
            view = (ascending
                ? filtered.OrderBy(x => x.IsProtected ? 1 : 0).ThenBy(x => x.ListBytes)
                : filtered.OrderBy(x => x.IsProtected ? 1 : 0).ThenByDescending(x => x.ListBytes)).ToList();
        } else {
            view = (ascending ? filtered.OrderBy(x => x.Size) : filtered.OrderByDescending(x => x.Size)).ToList();
        }

        double max = view.Count == 0 ? 1 : Math.Max(1, view.Max(x => x.ListBytes));
        foreach (var x in view) {
            x.Bar = x.ListBytes <= 0 ? 0 : Math.Max(3, 96.0 * x.ListBytes / max);
        }

        string titleText = page >= 5 ? folder : Titles[page];
        T("Heading").Text = titleText;
        T("Heading").ToolTip = page>=5?folder:PageTips[page];
        T("CountText").ToolTip=cacheAnalysis?"当前结果的分类数。展开分类可看每项的文件数和大小。":
            appTree?"按软件分组，搜索后只统计匹配的组。":"当前列表中匹配的"+(useTree?"分类数。":"项目数。");
        T("TypeHead").ToolTip=cacheAnalysis?"统计这类文件的总个数，带锁的文件也算在内。一项可以包含多个文件。":
            appTree?"当前列表中匹配到的文件共占多少空间。右侧显示其中能勾选的大小。":"显示项目类型或这个分类包含的项目数。";
        T("AdviceHead").ToolTip=page==0?"点击展开查看明细。只有勾选并确认的文件才会被清理。":"查看操作建议，点击项目展开详情。";
        B("Sort").ToolTip=cacheAnalysis?"点击切换总大小的排序。每类里可勾选项始终在前，已锁定项在后。":
            q.Length>0?"点击切换相关性、从大到小、从小到大。":appTree?"按可勾选的大小排序，再点一次反向排列。":"点击切换从大到小或从小到大。";
        T("CountText").Text = view.Count + " 项";

        rows.Tag=cacheAnalysis?"analysis":null;
        if(page==6)T("Hint").Text="已展示 "+Entry.Format(view.Sum(x=>Math.Max(0,x.Size)))+"（不含 Windows 与未读区），点击色块下钻。";
        B("Sort").Content = cacheAnalysis?"总大小"+(cacheAscending?"  ↑":"  ↓"):q.Length>0 && rankRows?(appTree?"可勾选":"相关性"):(appTree?"可勾选":"大小")+(ascending?"  ↑":"  ↓");
        BindRows(q, keepProgramRows && page == 1 && programMode == 0);

        Show("Rows", page != 6);
        Show("Map", page == 6);
        Show("Busy", false);
        Show("Empty", view.Count == 0 || (page == 6 && view.All(x => x.Size <= 0)));
        T("EmptyTitle").Text = q.Length > 0 ? "没有匹配的项目" : "暂无可显示内容";
        T("EmptyHint").Text = q.Length > 0 ? "试试更换搜索关键词或筛选标签" : "可切换左侧视图或重新扫描";
        Draw();
        UpdateSelectionSummary();
    }

    List<Entry> Picked(){
        return (page==0?view:scan.Pages[0]).SelectMany(e=>e.Group?e.Parts.AsEnumerable():new[]{e})
            .Where(e=>e.CanClean && e.Chosen).Distinct().ToList();
    }

    void UpdateSelectionSummary() {
        if (!ready) return;
        if(useTree && visible!=null)foreach(var e in visible.Where(n=>n.IsBranch))e.RefreshSelection();
        int checkedCount=page==0?view.Count(x=>x.HasSelection):0;
        long checkedSize=page==0?view.Sum(x=>x.CheckedBytes):0;
        T("Selection").Text = page == 0
            ? "已选 " + checkedCount + " 项  ·  " + Entry.Format(checkedSize)
            : page==1 ? "展开查看操作" : page>=6 ? "只读" : "当前视图仅用于空间分析";
        if(cacheAnalysis){
            T("Hint").Text="已分析 "+Entry.Format(view.Sum(x=>x.Size))+(view.Any(e=>e.ManualMarked)?"，已选待确认项，删除后无法恢复。":"，带锁的文件不会删除。");
        }else if(appTree){
            if(view.Any(e=>e.ManualMarked))T("Hint").Text="已选待确认项。点「仅选推荐」可取消这些选择。";
            else if(search.Text.Trim().Length>0)T("Hint").Text="只清理搜索结果里已勾选的文件。";
            else if(trashFilter==2)T("Hint").Text="默认不选。勾选个人数据后会永久删除所选内容。";
            else if(view.Any(x=>x.Parts.Any(p=>p.Chosen&&!p.Rule.Auto)))T("Hint").Text="已勾选可选项。点「仅选推荐」恢复默认选择。";
            else T("Hint").Text=Hints[0];
        }
        Show("Clean", true);
        B("Clean").Content = page == 0 ? (search.Text.Trim().Length > 0 ? "清理筛选所选" : "清理所选") : "前往垃圾清理";
        B("Clean").IsEnabled = page != 0 || checkedCount > 0;
        Show("SelectAuto", page==0);
        Show("SelectNone", page==0);
        if(page>=6){
            int n=selectedFiles.Count;
            T("Selection").Text=n==0?"非核心文件可手动选择":"已选 "+n+" 个文件 · "+Entry.Format(selectedFiles.Values.Sum(x=>x.Size));
            B("Clean").Content="删除所选文件";
            B("Clean").IsEnabled=n>0;
        }
        if(page==0){
            B("SelectAuto").ToolTip=cacheAnalysis?"只勾选当前缓存列表中的推荐项，取消列表里其他勾选。":
                "恢复全盘默认勾选，取消可选项和待确认项的选择，并清空搜索。";
            B("SelectNone").ToolTip=cacheAnalysis?"只取消当前缓存列表中的勾选，保留其他选择。":"取消全部清理项的勾选，并清空搜索。";
        }
        bool picking=page==0||page>=6;
        T("Selection").ToolTip=page==0?"只统计当前列表中已勾选的项目，收起的也算。\n正在使用的文件会跳过，实际腾出的空间以清理结果为准。":
            page>=6?"统计本次勾选的文件，包含其他页的选择。更改搜索条件会清空选择。":"这里用于查看空间占用。";
        B("Clean").ToolTip=!picking?"打开「全部」，查看可以勾选的清理项。":
            !B("Clean").IsEnabled?"先勾选要清理的文件。":"先显示本次选中的文件。确认后永久删除，不进回收站。";
        if(cleaning)B("Clean").IsEnabled=false;
    }

    void Choose(bool auto) {
        if (!ready) return;
        if(cacheAnalysis){
            foreach(var row in view.Where(e=>e.PathSelectable))row.Selection=auto&&!row.ManualPath&&row.Parts.All(p=>p.Rule.Auto);
            UpdateSelectionSummary();
            return;
        }
        foreach (var x in scan.Pages[0]) {
            if (x.CanClean) x.Chosen = auto && x.Rule.Auto;
        }
        foreach(var row in scan.AppLocations.Where(e=>e.ManualPath))row.Selection=false;
        foreach(var group in scan.AppLocations.Concat(scan.Optional).Concat(scan.Recommended))group.RefreshSelection();
        search.Clear();
        UpdateSelectionSummary();
    }

    void RowAction(object sender, RoutedEventArgs e) {
        var b = e.OriginalSource as FrameworkElement;
        if (b == null) return;
        var x = b.DataContext as Entry;
        if (x == null) return;

        if (b is CheckBox) {
            x.Selection = ((CheckBox)b).IsChecked;
            if(page>=6&&x.FileId>=0&&x.CanClean){
                if(x.Chosen)selectedFiles[x.FileId]=x;else selectedFiles.Remove(x.FileId);
            }
            x.RefreshSelection();
            UpdateSelectionSummary();
            return;
        }

        try {
            switch ((string)b.Tag) {
                case "browse": Navigate(x.WindowsItem||page>=6||x.MapOnly?6:5, x.Path); break;
                case "locate": Locate(x); break;
                case "contents": Inspect(x); break;
                case "manual": ManualDelete(x); break;
                case "selectManual": case "selectOptional": case "selectAll": ToggleBulkSelection(x,(string)b.Tag); break;
                case "uninstall": StartRemoval(x); break;
                case "settings":
                    if (ready && !cleaning && x.HasSettings) {
                        TrackRemoval(x);
                        Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
                    }
                    break;
                case "review": Inspect(x); break;
                case "details": ShowListDialog(x.Name, x.Caption, x.Rule.Files.Select(f => new SheetLine(f.Info, f.Path)), false); break;
            }
        } catch (Exception ex) {
            ShowInfoDialog("提示", ex.Message);
        }
    }

    void Locate(Entry x) {
        if (x.FolderChoices != null) {
            var paths = x.FolderChoices.Where(item => item.CanLocate)
                .Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count == 1) OpenFolder(paths[0]);
            else ShowListDialog(x.Name, "点击右侧文件夹图标，在资源管理器中打开对应位置。",
                paths.Select(path => new SheetLine(path, path)), false);
            return;
        }
        OpenFolder(x.Path, x);
    }

    void OpenFolder(string path, Entry entry = null) {
        try {
            bool folder = Directory.Exists(path);
            if (!folder && !File.Exists(path)) {
                ShowInfoDialog("无法打开文件夹", "该位置已不存在或无法访问，请重新扫描。");
                return;
            }
            Process.Start(IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                (folder ? "" : "/select,") + "\"" + path + "\"");
            if (page >= 6 && entry != null) scan.Index.Visit(entry);
        } catch (Exception ex) {
            ShowInfoDialog("无法打开文件夹", ex.Message);
        }
    }

    void SheetAction(object sender, RoutedEventArgs e) {
        var button = e.OriginalSource as Button;
        if (button == null || (string)button.Tag != "locate") return;
        e.Handled = true;
        OpenFolder(button.CommandParameter as string);
    }

    async void ExportCurrent() {
        if (!ready || view == null || view.Count == 0) {
            ShowInfoDialog("导出提示", "当前视图暂无可导出内容。");
            return;
        }
        var dlg = new SaveFileDialog {
            Title = "导出当前清单为 CSV",
            Filter = "CSV 表格 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            FileName = "CleanC-" + Titles[page] + "-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".csv",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(Window) != true) return;
        try {
            var export=view.AsEnumerable();
            int count=view.Count;
            if(page>=6 && matched!=null){count=matched.Count; export=matched.Select(f=>f.Row());}
            B("ExportBtn").IsEnabled=false;
            await Task.Run(()=>Cleaner.ExportCsv(dlg.FileName,export));
            Cleaner.WriteLog("导出 CSV (" + count + " 项): " + dlg.FileName);
            ShowInfoDialog("导出完成", "已保存 " + count + " 条记录（UTF-8 BOM）：\n" + dlg.FileName);
        } catch (Exception ex) {
            ShowInfoDialog("导出失败", ex.Message);
        }finally{ B("ExportBtn").IsEnabled=ready; }
    }

    class SheetLineConverter : System.Windows.Data.IValueConverter {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
            if (!(value is SheetLine)) return null;
            var line = (SheetLine)value;
            var row = SheetRow.Parse(line.Text);
            row.Path = line.Path;
            return row;
        }
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
            throw new NotSupportedException();
        }
    }

    void AppendFolderButton(FrameworkElementFactory grid, int column) {
        var col = new FrameworkElementFactory(typeof(ColumnDefinition));
        col.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        grid.AppendChild(col);
        var button = new FrameworkElementFactory(typeof(Button));
        button.SetValue(FrameworkElement.StyleProperty, Window.Resources["FolderBtn"]);
        button.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
        button.SetValue(Grid.ColumnProperty, column);
        button.SetBinding(Button.CommandParameterProperty, new System.Windows.Data.Binding("Path"));
        button.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("CanLocate") {
            Converter = (System.Windows.Data.IValueConverter)Window.Resources["vis"]
        });
        grid.AppendChild(button);
    }

    DataTemplate BuildSheetRowTemplate() {
        var visConv = (System.Windows.Data.IValueConverter)Window.Resources["vis"];
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BorderBrushProperty, Color("#F2F2F7"));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
        border.SetValue(Border.PaddingProperty, new Thickness(10, 8, 10, 8));
        border.SetBinding(FrameworkElement.DataContextProperty, new System.Windows.Data.Binding { Converter = new SheetLineConverter() });

        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Raw"));
        var c0 = new FrameworkElementFactory(typeof(ColumnDefinition)); c0.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        var c1 = new FrameworkElementFactory(typeof(ColumnDefinition)); c1.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        var c2 = new FrameworkElementFactory(typeof(ColumnDefinition)); c2.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        grid.AppendChild(c0); grid.AppendChild(c1); grid.AppendChild(c2);

        var badgeBorder = new FrameworkElementFactory(typeof(Border));
        badgeBorder.SetValue(Grid.ColumnProperty, 0);
        badgeBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        badgeBorder.SetValue(Border.PaddingProperty, new Thickness(7, 2.5, 7, 2.5));
        badgeBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
        badgeBorder.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        badgeBorder.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("HasBadge") { Converter = visConv });
        badgeBorder.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("BadgeBg"));
        var badgeTxt = new FrameworkElementFactory(typeof(TextBlock));
        badgeTxt.SetValue(TextBlock.FontSizeProperty, 11.0);
        badgeTxt.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        badgeTxt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Badge"));
        badgeTxt.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("BadgeInk"));
        badgeBorder.AppendChild(badgeTxt);
        grid.AppendChild(badgeBorder);

        var bodyTxt = new FrameworkElementFactory(typeof(TextBlock));
        bodyTxt.SetValue(Grid.ColumnProperty, 1);
        bodyTxt.SetValue(TextBlock.FontSizeProperty, 12.0);
        bodyTxt.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        bodyTxt.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bodyTxt.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
        bodyTxt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text"));
        bodyTxt.SetBinding(TextBlock.FontWeightProperty, new System.Windows.Data.Binding("TextWeight"));
        bodyTxt.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("TextInk"));
        grid.AppendChild(bodyTxt);

        var sizeTxt = new FrameworkElementFactory(typeof(TextBlock));
        sizeTxt.SetValue(Grid.ColumnProperty, 2);
        sizeTxt.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe UI"));
        sizeTxt.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        sizeTxt.SetValue(TextBlock.FontSizeProperty, 12.0);
        sizeTxt.SetValue(TextBlock.ForegroundProperty, Color("#1D1D1F"));
        sizeTxt.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        sizeTxt.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        sizeTxt.SetValue(FrameworkElement.MinWidthProperty, 72.0);
        sizeTxt.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
        sizeTxt.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("HasSize") { Converter = visConv });
        sizeTxt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Size"));
        grid.AppendChild(sizeTxt);
        AppendFolderButton(grid, 3);

        border.AppendChild(grid);
        var dt = new DataTemplate { VisualTree = border };
        return dt;
    }

    class SheetRow {
        public string Path { get; set; }
        public bool CanLocate { get { return Entry.IsLocalPath(Path); } }
        public string Badge { get; set; }
        public string BadgeBg { get; set; }
        public string BadgeInk { get; set; }
        public string Text { get; set; }
        public string TextInk { get; set; }
        public FontWeight TextWeight { get; set; }
        public string Size { get; set; }
        public string Raw { get; set; }
        public bool HasBadge { get { return !string.IsNullOrEmpty(Badge); } }
        public bool HasSize { get { return !string.IsNullOrEmpty(Size); } }

        public static SheetRow Parse(string raw) {
            if (string.IsNullOrEmpty(raw)) return new SheetRow { Text = "", TextInk = "#1D1D1F", TextWeight = FontWeights.Normal, Raw = "" };
            string trimmed = raw.TrimStart();
            var row = new SheetRow {
                Raw = raw,
                TextInk = "#1D1D1F",
                TextWeight = FontWeights.Normal,
                BadgeBg = "#F2F2F7",
                BadgeInk = "#6E6E73"
            };
            if (trimmed.StartsWith("▶ ")) {
                row.Badge = "清理项";
                row.BadgeBg = "#E8F8F0";
                row.BadgeInk = "#059669";
                row.TextWeight = FontWeights.SemiBold;
                var hParts = trimmed.Substring(2).Split(new[] { "    " }, StringSplitOptions.RemoveEmptyEntries);
                row.Text = string.Join("  ·  ", hParts).Trim();
                return row;
            }
            var tagMatch = System.Text.RegularExpressions.Regex.Match(trimmed,
                @"^(可清理|可选缓存|手动选择|需确认|保留|缓存|目录|卸载程序|安装位置|商店包|卸载登记|只读|已跳过|同名软件设置（只读）)\s{2,}(.+)$");
            if (tagMatch.Success) {
                string tag = tagMatch.Groups[1].Value;
                string rest = tagMatch.Groups[2].Value.TrimStart();
                row.Badge = tag == "同名软件设置（只读）" ? "注册表" : tag;
                ApplyBadgeStyle(row, row.Badge);
                var szMatch = System.Text.RegularExpressions.Regex.Match(rest,
                    @"^((?:约\s*)?\d+(?:\.\d+)?\s*(?:B|KB|MB|GB|TB))\s{2,}(.+)$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (szMatch.Success) {
                    row.Size = szMatch.Groups[1].Value.Trim();
                    row.Text = (tag == "同名软件设置（只读）" ? "同名软件设置（只读） · " : "") + szMatch.Groups[2].Value.Trim();
                } else {
                    row.Text = (tag == "同名软件设置（只读）" ? "同名软件设置（只读） · " : "") + rest;
                }
                return row;
            }
            var leadSizeMatch = System.Text.RegularExpressions.Regex.Match(trimmed,
                @"^((?:约\s*)?\d+(?:\.\d+)?\s*(?:B|KB|MB|GB|TB))\s{2,}(.+)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (leadSizeMatch.Success) {
                row.Size = leadSizeMatch.Groups[1].Value.Trim();
                var rem = leadSizeMatch.Groups[2].Value.Split(new[] { "    " }, StringSplitOptions.RemoveEmptyEntries);
                row.Text = string.Join("  ·  ", rem.Select(p => p.Trim()));
                return row;
            }
            row.Text = trimmed;
            return row;
        }

        static void ApplyBadgeStyle(SheetRow row, string tag) {
            if (tag == "可清理" || tag == "可选缓存" || tag == "缓存") {
                row.BadgeBg = "#E8F8F0"; row.BadgeInk = "#059669";
            } else if (tag == "手动选择" || tag == "需确认" || tag == "已跳过") {
                row.BadgeBg = "#FFF6E5"; row.BadgeInk = "#B45309";
            } else if (tag == "卸载程序" || tag == "商店包") {
                row.BadgeBg = "#E8F8F0"; row.BadgeInk = "#047857";
            } else {
                row.BadgeBg = "#F2F2F7"; row.BadgeInk = "#6E6E73";
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool BringWindowToTop(IntPtr hWnd);

    void RestoreOwnerFocus(Window owner, Window closingSheet) {
        if (owner == null || !owner.IsLoaded || !owner.IsVisible) return;
        // If another visible owned dialog is still open on top of owner, focus that instead of bypassing it.
        foreach (Window ow in owner.OwnedWindows) {
            if (ow != closingSheet && ow.IsLoaded && ow.IsVisible) {
                try { ow.Activate(); } catch { }
                return;
            }
        }
        try {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
            if (hwnd != IntPtr.Zero) {
                EnableWindow(hwnd, true);
                if (owner.WindowState == WindowState.Minimized) {
                    owner.WindowState = WindowState.Normal;
                }
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            owner.Activate();
        } catch { }
    }

    void CloseSheet(Window sheet, bool? dialogResult = null) {
        if (sheet == null || !sheet.IsLoaded) return;
        var owner = sheet.Owner;
        // Re-enable and prepare owner BEFORE closing/destroying the modal HWND so Win32 never drops MainWindow behind other apps.
        if (owner != null && owner.IsLoaded && owner.IsVisible) {
            bool hasOtherVisibleOwned = false;
            foreach (Window ow in owner.OwnedWindows) {
                if (ow != sheet && ow.IsLoaded && ow.IsVisible) { hasOtherVisibleOwned = true; break; }
            }
            if (!hasOtherVisibleOwned) {
                try {
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                    if (hwnd != IntPtr.Zero) EnableWindow(hwnd, true);
                } catch { }
            }
        }
        if (dialogResult.HasValue) {
            try {
                sheet.DialogResult = dialogResult;
                return;
            } catch (InvalidOperationException) {
                // Modeless sheet: fall through to Close().
            }
        }
        try { sheet.Close(); } catch { }
        if (owner != null) RestoreOwnerFocus(owner, sheet);
    }

    Window CreateSheet(string title, double width, double height, bool resizable) {
        var d = new Window {
            Owner = Window,
            ShowInTaskbar = false,
            Width = width,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize,
            WindowStyle = WindowStyle.SingleBorderWindow,
            Title = title,
            Background = Color("#FFFFFF"),
            FontFamily = Window.FontFamily,
            FontSize = 13,
            Foreground = Color("#1D1D1F"),
            Resources = Window.Resources
        };
        if (height > 0) d.Height = height;
        else d.SizeToContent = SizeToContent.Height;

        var chrome = new WindowChrome {
            CaptionHeight = 42,
            ResizeBorderThickness = new Thickness(resizable ? 5 : 0),
            GlassFrameThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            UseAeroCaptionButtons = false
        };
        WindowChrome.SetWindowChrome(d, chrome);

        // Prevent Win32/WPF owned-dialog teardown from leaving MainWindow disabled or dropping it behind other apps.
        Window trackedOwner = Window;
        d.Loaded += (s, e) => { if (d.Owner != null) trackedOwner = d.Owner; };
        d.IsVisibleChanged += (s, e) => {
            if (!d.IsVisible) RestoreOwnerFocus(d.Owner ?? trackedOwner, d);
        };
        d.Closed += (s, e) => {
            var owner = trackedOwner ?? Window;
            RestoreOwnerFocus(owner, d);
            if (owner != null && owner.IsLoaded) {
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => RestoreOwnerFocus(owner, d)));
            }
        };
        return d;
    }

    void SetSheetContent(Window d, string title, UIElement body) {
        var outer = new DockPanel { Background = Color("#FFFFFF") };
        var bar = new Border {
            Background = Color("#FBFBFD"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Height = 40,
            Padding = new Thickness(16, 0, 0, 0)
        };
        var barGrid = new Grid();
        var closeBtn = new Button {
            Width = 44, Height = 32, Padding = new Thickness(0),
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "关闭", FocusVisualStyle = null, Cursor = Cursors.Arrow
        };
        var tpl = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.Name = "bg";
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var xPath = new FrameworkElementFactory(typeof(WpfPath));
        xPath.Name = "gx";
        xPath.SetValue(WpfPath.DataProperty, Geometry.Parse("M0,0 L9,9 M9,0 L0,9"));
        xPath.SetValue(Shape.StrokeProperty, Color("#1D1D1F"));
        xPath.SetValue(Shape.StrokeThicknessProperty, 1.1);
        xPath.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        xPath.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(xPath);
        tpl.VisualTree = bd;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Color("#E81123"), "bg"));
        hover.Setters.Add(new Setter(Shape.StrokeProperty, Brushes.White, "gx"));
        var press = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(Border.BackgroundProperty, Color("#C50F1F"), "bg"));
        press.Setters.Add(new Setter(Shape.StrokeProperty, Brushes.White, "gx"));
        tpl.Triggers.Add(hover);
        tpl.Triggers.Add(press);
        closeBtn.Template = tpl;
        closeBtn.Click += (s, e) => d.Close();
        WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);

        var titleText = new TextBlock {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Color("#1D1D1F"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 50, 0)
        };

        barGrid.Children.Add(titleText);
        barGrid.Children.Add(closeBtn);
        bar.Child = barGrid;

        DockPanel.SetDock(bar, Dock.Top);
        outer.Children.Add(bar);
        outer.Children.Add(body);
        d.Content = outer;
    }

    bool ShowListDialog(string title, string note, IEnumerable<SheetLine> lines, bool confirm, string confirmLabel = "确认永久删除") {
        var d = CreateSheet(title, Math.Min(820, Window.ActualWidth - 48), Math.Min(560, Window.ActualHeight - 32), true);
        d.MinWidth = 520; d.MinHeight = 320;

        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 18) };

        var header = new Border {
            Background = Color("#F5F5F7"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 12)
        };
        header.Child = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Foreground = Color("#1D1D1F"), FontSize = 12.5, LineHeight = 19 };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);

        var cancelBtn = new Button {
            Content = confirm ? "取消" : "完成",
            IsDefault = !confirm,
            Height = 32,
            Padding = new Thickness(18, 0, 18, 0)
        };
        if (!confirm) cancelBtn.Style = (Style)Window.Resources["PrimaryBtn"];
        cancelBtn.Click += (s, e) => CloseSheet(d, false);
        foot.Children.Add(cancelBtn);

        if (confirm) {
            bool isGreenNext = confirmLabel == "选择清理项" || confirmLabel == "选择缓存";
            var okBtn = new Button {
                Content = confirmLabel,
                Style = (Style)Window.Resources[isGreenNext ? "PrimaryBtn" : "DangerBtn"],
                Height = 32,
                Padding = new Thickness(18, 0, 18, 0),
                Margin = new Thickness(10, 0, 0, 0),
                IsDefault = true
            };
            okBtn.Click += (s, e) => CloseSheet(d, true);
            foot.Children.Add(okBtn);
        }

        var box = new Border {
            Background = Color("#FFFFFF"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3)
        };
        var lb = new ListBox {
            ItemsSource = lines.ToList(),
            ItemTemplate = BuildSheetRowTemplate(),
            ItemContainerStyle = (Style)Window.Resources["ReadOnlySheetItem"],
            FocusVisualStyle = null,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        lb.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(SheetAction));
        ScrollViewer.SetHorizontalScrollBarVisibility(lb, ScrollBarVisibility.Disabled);
        VirtualizingStackPanel.SetVirtualizationMode(lb, VirtualizationMode.Recycling);
        box.Child = lb;
        root.Children.Add(box);

        d.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { CloseSheet(d, false); e.Handled = true; } };
        SetSheetContent(d, title, root);
        return d.ShowDialog() == true;
    }

    void ShowGuide(){
        var dialog=CreateSheet("CleanC 使用说明",Math.Min(604,Window.ActualWidth-48),Math.Min(650,Window.ActualHeight-40),true);
        dialog.MinWidth=390;dialog.MinHeight=320;
        var body=new StackPanel{Margin=new Thickness(24,18,24,18)};
        string guide;
        using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Guide.txt")))
            guide=reader.ReadToEnd().Replace("\r","");
        foreach(var section in guide.Split(new[]{"\n\n"},StringSplitOptions.RemoveEmptyEntries).Skip(1)){
            var lines=section.Trim().Split('\n');
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock{Text=lines[0],FontWeight=FontWeights.SemiBold,FontSize=14,
                Foreground=Color("#047857"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,5)});
            foreach(var line in lines.Skip(1))
                panel.Children.Add(new TextBlock{Text=line,TextWrapping=TextWrapping.Wrap,FontSize=13,LineHeight=21,
                    Foreground=Color("#36363D"),Margin=new Thickness(0,0,0,4)});
            bool lead=body.Children.Count==0;
            body.Children.Add(new Border{Child=panel,Padding=lead?new Thickness(15,13,15,10):new Thickness(1,0,1,0),
                Background=lead?Color("#E8F8F0"):Brushes.Transparent,CornerRadius=new CornerRadius(10),Margin=new Thickness(0,0,0,15)});
        }
        SetSheetContent(dialog,"CleanC 使用说明",new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        dialog.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape)dialog.Close();};
        dialog.ShowDialog();
    }

    void ShowInfoDialog(string title, string message) {
        var d = CreateSheet(title, 440, 0, false);
        var stack = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };
        stack.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Color("#3A3A3C"), FontSize = 13, LineHeight = 20, Margin = new Thickness(0, 0, 0, 18) });
        var ok = new Button {
            Content = "好",
            Style = (Style)Window.Resources["PrimaryBtn"],
            HorizontalAlignment = HorizontalAlignment.Right,
            Height = 32,
            Padding = new Thickness(22, 0, 22, 0),
            IsDefault = true
        };
        ok.Click += (s, e) => CloseSheet(d, true);
        d.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { CloseSheet(d, false); e.Handled = true; } };
        stack.Children.Add(ok);
        SetSheetContent(d, title, stack);
        d.ShowDialog();
    }

    sealed class FailureRow {
        public string Reason { get; set; }
        public string Path { get; set; }
        public bool CanLocate { get { return Entry.IsLocalPath(Path); } }
    }

    DataTemplate BuildFailureRowTemplate() {
        var rowGrid = new FrameworkElementFactory(typeof(Grid));
        rowGrid.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 5, 6, 5));
        var c0 = new FrameworkElementFactory(typeof(ColumnDefinition)); c0.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        var c1 = new FrameworkElementFactory(typeof(ColumnDefinition)); c1.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        rowGrid.AppendChild(c0); rowGrid.AppendChild(c1);

        var pill = new FrameworkElementFactory(typeof(Border));
        pill.SetValue(Grid.ColumnProperty, 0);
        pill.SetValue(Border.BackgroundProperty, Color("#FFF6E5"));
        pill.SetValue(Border.BorderBrushProperty, Color("#F4D9AE"));
        pill.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        pill.SetValue(Border.PaddingProperty, new Thickness(7, 2, 7, 2));
        pill.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
        pill.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
        var reasonTxt = new FrameworkElementFactory(typeof(TextBlock));
        reasonTxt.SetValue(TextBlock.FontSizeProperty, 11.0);
        reasonTxt.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        reasonTxt.SetValue(TextBlock.ForegroundProperty, Color("#B45309"));
        reasonTxt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Reason"));
        pill.AppendChild(reasonTxt);
        rowGrid.AppendChild(pill);

        var pathTxt = new FrameworkElementFactory(typeof(TextBlock));
        pathTxt.SetValue(Grid.ColumnProperty, 1);
        pathTxt.SetValue(TextBlock.FontSizeProperty, 12.0);
        pathTxt.SetValue(TextBlock.ForegroundProperty, Color("#1D1D1F"));
        pathTxt.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        pathTxt.SetValue(TextBlock.LineHeightProperty, 17.0);
        pathTxt.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        pathTxt.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Path"));
        pathTxt.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Path"));
        rowGrid.AppendChild(pathTxt);
        AppendFolderButton(rowGrid, 2);

        return new DataTemplate { VisualTree = rowGrid };
    }

    void ShowReportDialog(Window d,CleanResult res,List<SheetLine> related) {
        d.Title="清理完成";
        d.Width = 560;
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        var badge = new Border {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Background = Color("#E8F8F0"),
            Child = new WpfPath {
                Width = 18, Height = 18, Stretch = Stretch.Uniform, Data = Icons.Shield,
                Stroke = Color("#059669"), StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            }
        };
        head.Children.Add(badge);
        var titles = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "本轮清理已完成", FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Color("#1D1D1F") });
        titles.Children.Add(new TextBlock { Text = "本次涉及的目录和可用空间已更新", FontSize = 12, Foreground = Color("#86868B"), Margin = new Thickness(0, 2, 0, 0) });
        head.Children.Add(titles);
        root.Children.Add(head);

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        AddReportCard(grid, 0, "已删除文件", res.DeletedCount.ToString("N0") + " 个", res.FailedCount==0?"全部处理完成":"未删除 "+res.FailedCount+" 个", "#1D1D1F");
        AddReportCard(grid, 1, "文件大小合计", Entry.Format(res.DeletedBytes), "仅统计已删除的文件", "#059669");
        string deltaText = res.NetChange >= 0 ? ("+" + Entry.Format(res.NetChange)) : ("-" + Entry.Format(-res.NetChange));
        AddReportCard(grid, 2, "C 盘净变化", deltaText, "可用 " + Entry.Format(res.FreeAfter), "#059669");
        root.Children.Add(grid);

        root.Children.Add(new TextBlock {
            Text = "实际释放空间以磁盘可用空间的变化为准，后台写入也会影响结果。",
            TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Foreground = Color("#86868B"), Margin = new Thickness(0, 0, 0, 16)
        });

        if(lastFailures.Count>0){
            root.Children.Add(new TextBlock{
                Text=string.Join("    ·    ",lastFailures.Values.GroupBy(reason=>reason).Select(g=>g.Key+" "+g.Count()+" 个")),
                TextWrapping=TextWrapping.Wrap,FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=Color("#B45309"),Margin=new Thickness(0,0,0,8)
            });
            var detailsWrap = new Border {
                Background = Color("#F5F5F7"),
                BorderBrush = Color("#E5E5EA"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 0, 16)
            };
            var details=new ListBox{
                MaxHeight=165,BorderThickness=new Thickness(0),Background=Brushes.Transparent,
                ItemContainerStyle=(Style)Window.Resources["ReadOnlySheetItem"],
                ItemTemplate=BuildFailureRowTemplate(),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,
                FocusVisualStyle=null,
                ItemsSource=lastFailures.Select(p=>new FailureRow{Reason=p.Value,Path=p.Key}).ToList()
            };
            details.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(SheetAction));
            ScrollViewer.SetHorizontalScrollBarVisibility(details,ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(details,ScrollBarVisibility.Auto);
            detailsWrap.Child = details;
            root.Children.Add(detailsWrap);
        }
        var foot=new DockPanel{LastChildFill=false};
        if(related.Count>0){
            var inspect=new Button{
                ToolTip="查看同一文件夹里本次没有选择的文件。这些文件已保留。",
                Content="同目录其他清理项 ("+related.Count.ToString("N0")+")",
                Style=(Style)Window.Resources["SoftSlateBtn"],
                Height=32, Padding=new Thickness(14,0,14,0),
                VerticalAlignment=VerticalAlignment.Center
            };
            DockPanel.SetDock(inspect, Dock.Left);
            inspect.Click+=(s,e)=>ShowListDialog("关联文件","仅列出同目录中已索引、未选入本轮的清理项。这些文件已保留。",related,false);
            foot.Children.Add(inspect);
        }
        var ok = new Button {
            Content = "完成",
            Style = (Style)Window.Resources["PrimaryBtn"],
            Height = 32,
            Padding = new Thickness(24, 0, 24, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsDefault = true
        };
        DockPanel.SetDock(ok, Dock.Right);
        ok.Click += (s, e) => CloseSheet(d);
        d.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { CloseSheet(d); e.Handled = true; } };
        foot.Children.Add(ok);
        root.Children.Add(foot);
        SetSheetContent(d, "清理完成", root);
        if(!d.IsVisible)d.Show();
    }

    void AddReportCard(Grid grid, int col, string label, string val, string sub, string valHex) {
        var b = new Border {
            Background = Color("#F5F5F7"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            ToolTip = col==0?"成功删除的文件个数。没删掉的文件会单独列出原因。":col==1?"把本次成功删除的文件大小相加。磁盘实际腾出的空间请看「C 盘净变化」。":"清理后和清理前相比，C 盘可用空间增加或减少了多少。其他软件同时写入文件也会影响结果。",
            Margin = new Thickness(col == 0 ? 0 : 5, 0, col == 2 ? 0 : 5, 0)
        };
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = Color("#6E6E73") });
        s.Children.Add(new TextBlock { Text = val, FontSize = 16.5, FontWeight = FontWeights.Bold, Foreground = Color(valHex), Margin = new Thickness(0, 3, 0, 2) });
        s.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Color("#86868B") });
        b.Child = s;
        Grid.SetColumn(b, col);
        grid.Children.Add(b);
    }

    void Clean() {
        if (!ready || cleaning) return;
        if(page>=6){
            if(activeSearch==null&&selectedFiles.Count>0)CleanPicked(selectedFiles.Values.ToList());
            return;
        }
        if (page != 0) { trashFilter=0; StyleFilterChips(); Navigate(0, Scanner.Root); return; }

        var picked = Picked();
        CleanPicked(picked,view.Where(x=>x.ManualMarked).ToList(),view.Count(e=>e.HasSelection));
    }
    async void CleanPicked(List<Entry> picked,List<Entry> explicitPaths=null,int locationCount=0) {
        if(cleaning||!ready)return;
        if(explicitPaths==null)explicitPaths=new List<Entry>();
        if (picked.Count == 0 && explicitPaths.Count==0) return;
        var extra=explicitPaths.Where(x=>x.ManualMarked).SelectMany(x=>scan.ManualList(x).Select(f=>new{Row=x,File=f})).ToList();
        if(picked.Any(x=>x.Rule.Individual)){
            if(!ShowListDialog("核对所选文件","文件将永久删除。误删个人文件会丢失数据，误删运行文件会影响软件启动。",
                picked.Select(x=>new SheetLine(x.Display+"    "+x.Path,x.Path)),true,"已核对，继续"))return;
        }
        if(extra.Count>0){
            string warning="你勾选了 "+explicitPaths.Count+" 个需确认的位置，共 "+extra.Count+" 个文件（"+Entry.Format(extra.Sum(i=>i.File.Size))+"）。"+
                "删除个人数据会丢失对应内容，删除登录信息后需要重新登录。请先关闭相关软件。";
            if(!ShowListDialog("核对手动选择的路径",warning,explicitPaths.Select(x=>new SheetLine(x.OwnerLabel+" · "+x.LocationType+"    "+x.Path+"    "+x.PathSize+"    "+x.Note,x.Path)),true,"已了解风险，核对文件"))return;
        }

        var list = picked.SelectMany(x => new[] { new SheetLine("▶ " + x.Name + "    (" + x.Display + ")    " + x.Caption) }
            .Concat(x.Rule.Files.Select(f => new SheetLine("    " + f.Info, f.Path))));
        list=extra.Select(i=>SheetLine.File(i.File,"需确认")).Concat(list);
        string msg = "共选中 " + (locationCount>0?locationCount:picked.Count) + " 项，" + (picked.Sum(x => x.Rule.Files.Count)+extra.Count).ToString("N0") +
            " 个文件，所选逻辑大小 " + Entry.Format(picked.Sum(x => x.Size)+extra.Sum(i=>i.File.Size)) +
            "。\n文件将永久删除，不进回收站。正在使用的文件会跳过。";
        if(explicitPaths.Any(e=>e.Type.EndsWith("旧版")))msg="仍在使用的旧版本会保留。\n"+msg;
        if(extra.Count==0&&picked.All(e=>e.Rule.Auto))msg="仅清理推荐项，保留登录、插件和个人文件。\n"+msg;
        if(explicitPaths.Any(e=>e.Type=="临时文件"))msg="已选近期临时文件。请保存工作并退出安装程序。\n"+msg;
        if (!ShowListDialog("确认永久删除", msg, list, true)) return;

        var tasks=extra.Select(i=>new DeleteItem{Row=i.Row,File=i.File})
            .Concat(picked.SelectMany(item=>item.Rule.Files.Select(f=>new DeleteItem{Row=item,File=f.Source,Candidate=f})));
        await DeleteConfirmed(tasks);
    }
}
}
