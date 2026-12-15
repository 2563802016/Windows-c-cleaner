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
using System.Windows.Threading;
using Microsoft.Win32;
using IOPath = System.IO.Path;
using WpfPath = System.Windows.Shapes.Path;

namespace CleanC {
public class MainWindowController {
    public Window Window { get; private set; }
    Scanner scan;
    ListBox rows;
    TextBox search;
    Canvas map;

    Button[] navButtons = new Button[7];
    TextBlock[] navCounts = new TextBlock[7];
    WpfPath[] navIcons = new WpfPath[7];
    Button[] chipButtons = new Button[4];

    static readonly string[] Titles = { "垃圾清理", "已装软件", "应用数据", "大文件", "个人目录", "目录浏览", "空间地图" };
    static readonly string[] FilterLabels = { "全部", "推荐清理", "可选清理", "勿动保护" };
    static readonly string[] Hints = {
        "仅清理规则内的过期缓存，点击行可展开影响说明与文件清单；锁定的保护项绝不删除。",
        "安装目录来自卸载登记。推测位置和程序目录仅供参考，共享目录可能重复。",
        "按应用数据目录展示，可能包含聊天记录、配置与存档，建议在应用内管理。",
        "仅列出 100 MB 及以上文件。大型镜像或虚拟磁盘可能仍在使用，请先核对。",
        "个人用户目录仅供查看容量分布，请在备份后自行整理。",
        "仅显示已扫描的可读文件与目录。点击行展开详情，双击文件夹进入下一级。",
        "色块面积代表当前目录内已统计的文件大小，点击目录色块可下钻查看。"
    };

    int page;
    int trashFilter; // 0: All, 1: Recommended, 2: Optional, 3: Protected
    bool ascending, ready, cleaning;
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

        rows = Find<ListBox>("Rows");
        map = Find<Canvas>("Map");
        search = Find<TextBox>("Search");

        AssignChromeIcons();
        BuildNavRail();
        BuildFilterChips();
        WireEvents();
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
        Find<WpfPath>("RailShieldIcon").Data = Icons.Shield;
        Find<WpfPath>("FootShieldIcon").Data = Icons.Shield;
        Find<WpfPath>("SearchIcon").Data = Icons.Search;
        Find<WpfPath>("UpIcon").Data = Icons.ArrowUp;
        Find<WpfPath>("EmptyIcon").Data = Icons.Sparkle;
    }

    void BuildNavRail() {
        var rail = Find<StackPanel>("NavRail");
        var iconGeoms = new[] {
            Icons.NavTrash, Icons.NavApps, Icons.NavData, Icons.NavLarge,
            Icons.NavUser, Icons.NavTree, Icons.NavMap
        };

        var navStyle = (Style)Window.Resources["NavBtn"];
        for (int i = 0; i < Titles.Length; i++) {
            int index = i;
            var icon = new WpfPath {
                Width = 15, Height = 15, Stretch = Stretch.Uniform,
                Data = iconGeoms[i],
                Stroke = Color("#6B7280"),
                StrokeThickness = 1.75,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
            };
            var label = new TextBlock {
                Text = Titles[i], VerticalAlignment = VerticalAlignment.Center, FontSize = 13
            };
            var count = new TextBlock {
                Text = "", FontSize = 11, Foreground = Color("#9CA3AF"),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(count, Dock.Right);

            var dock = new DockPanel { LastChildFill = true };
            dock.Children.Add(count);
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(icon);
            left.Children.Add(label);
            dock.Children.Add(left);

            var b = new Button {
                Content = dock,
                Style = navStyle
            };
            b.Click += (s, e) => Navigate(index, Scanner.Root);
            navButtons[i] = b;
            navIcons[i] = icon;
            navCounts[i] = count;
            rail.Children.Add(b);
        }
    }

    void BuildFilterChips() {
        var panel = Find<StackPanel>("FilterChips");
        for (int i = 0; i < FilterLabels.Length; i++) {
            int idx = i;
            var chip = new Button {
                Content = FilterLabels[i],
                Padding = new Thickness(11, 4, 11, 4),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11.5,
                Cursor = Cursors.Hand
            };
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
            chipButtons[i].Background = active ? Color("#059669") : Color("#F3F4F6");
            chipButtons[i].BorderBrush = active ? Color("#059669") : Color("#E5E7EB");
            chipButtons[i].Foreground = active ? Brushes.White : Color("#4B5563");
            chipButtons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    void WireEvents() {
        B("Refresh").Click += (s, e) => { if (timer.IsEnabled && stop != null) stop.Cancel(); else Run(); };
        B("ExportBtn").Click += (s, e) => ExportCurrent();
        B("Up").Click += (s, e) => Navigate(page, IOPath.GetDirectoryName(folder) ?? Scanner.Root);
        B("Sort").Click += (s, e) => { ascending = !ascending; Render(); };
        B("SelectAuto").Click += (s, e) => Choose(true);
        B("SelectNone").Click += (s, e) => Choose(false);
        B("Clean").Click += (s, e) => Clean();
        B("ClearSearch").Click += (s, e) => search.Clear();

        search.TextChanged += (s, e) => {
            bool empty = search.Text.Length == 0;
            Show("Placeholder", empty);
            Show("ClearSearch", !empty);
            Render();
        };

        rows.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RowAction));
        rows.MouseLeftButtonUp += (s, e) => {
            var obj = e.OriginalSource as DependencyObject;
            while (obj != null && obj != rows) {
                if (obj is ButtonBase) return;
                var g = obj as Grid;
                if (g != null && (string)g.Tag == "expand") {
                    var item = g.DataContext as Entry;
                    if (item != null) item.Open = !item.Open;
                    return;
                }
                obj = VisualTreeHelper.GetParent(obj);
            }
        };
        rows.MouseDoubleClick += (s, e) => {
            var row = ItemsControl.ContainerFromElement(rows, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (row != null) {
                var item = row.DataContext as Entry;
                if (item != null && item.Folder && !item.IsProtected) {
                    Navigate(5, item.Path);
                    e.Handled = true;
                }
            }
        };

        map.SizeChanged += (s, e) => Draw();
        Find<Grid>("Track").SizeChanged += (s, e) => Drive();

        timer.Tick += (s, e) => {
            if (scan != null) {
                T("Status").Text = "正在扫描  ·  已读取 " + scan.Count.ToString("N0") + " 个文件";
                T("EmptyHint").Text = scan.Current;
            }
        };

        Window.Closing += (s, e) => {
            if (cleaning) e.Cancel = true;
            else if (stop != null) stop.Cancel();
        };
        Window.Loaded += (s, e) => Run();
    }

    void Drive() {
        try {
            var disk = new DriveInfo("C");
            long space = disk.AvailableFreeSpace;
            long total = disk.TotalSize;
            double percent = total > 0 ? (double)(total - space) / total : 0;

            T("Free").Text = "可用  " + Entry.Format(space);
            T("Percent").Text = "已使用 " + percent.ToString("P1");
            T("UsedText").Text = Entry.Format(total - space) + "  /  " + Entry.Format(total);

            var badge = Find<Border>("DriveBadge");
            var health = T("DriveHealth");
            var usedBar = Find<Border>("Used");

            if (percent >= 0.90) {
                T("Free").Foreground = Color("#DC2626");
                badge.Background = Color("#FEE2E2");
                health.Foreground = Color("#B91C1C");
                health.Text = "空间紧张";
                usedBar.Background = new LinearGradientBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#EF4444"),
                    (System.Windows.Media.Color)ColorConverter.ConvertFromString("#F97316"), 0);
            } else if (percent >= 0.78) {
                T("Free").Foreground = Color("#B45309");
                badge.Background = Color("#FEF3C7");
                health.Foreground = Color("#B45309");
                health.Text = "建议释放";
                usedBar.Background = new LinearGradientBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#D97706"),
                    (System.Windows.Media.Color)ColorConverter.ConvertFromString("#F59E0B"), 0);
            } else {
                T("Free").Foreground = Color("#059669");
                badge.Background = Color("#DCFCE7");
                health.Foreground = Color("#047857");
                health.Text = "空间充裕";
                usedBar.Background = new LinearGradientBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#059669"),
                    (System.Windows.Media.Color)ColorConverter.ConvertFromString("#34D399"), 0);
            }

            usedBar.Width = Math.Max(0, Find<Grid>("Track").ActualWidth * percent);
        } catch { }
    }

    void Lock(bool busy) {
        ready = !busy;
        Find<StackPanel>("NavRail").IsEnabled = !busy;
        search.IsEnabled = !busy;
        B("Sort").IsEnabled = !busy;
        B("SelectAuto").IsEnabled = !busy;
        B("SelectNone").IsEnabled = !busy;
        B("ExportBtn").IsEnabled = !busy;
        Find<StackPanel>("FilterChips").IsEnabled = !busy;

        if (!busy) return;
        Show("Rows", false);
        Show("Map", false);
        Show("Empty", true);
        Show("Busy", true);
        Show("Up", false);
        B("Clean").IsEnabled = false;
        T("Selection").Text = "";
        T("EmptyHint").Text = "";
        T("Heading").Text = "正在扫描";
        T("CountText").Text = "...";
        T("Amount").Text = "—";
        T("Recommended").Text = "—";
        T("SelectedHero").Text = "—";
        T("SelectedCountHero").Text = "扫描中";
        Find<Ellipse>("StatusDot").Fill = Color("#F59E0B");
    }

    async void Run() {
        if (cleaning || timer.IsEnabled) return;
        Lock(true);
        Drive();
        rows.ItemsSource = null;
        view = children = null;
        map.Children.Clear();
        for (int i = 0; i < navCounts.Length; i++) navCounts[i].Text = "";

        scan = new Scanner();
        stop = new CancellationTokenSource();
        T("EmptyTitle").Text = "正在只读分析 C 盘空间";
        T("Hint").Text = "只读扫描  ·  自动跳过 Windows 系统目录、硬链接与无权限路径";
        T("RefreshLabel").Text = "停止扫描";
        Find<WpfPath>("RefreshIcon").Data = Icons.Lock;
        timer.Start();

        try {
            await Task.Run(() => scan.Scan(stop.Token));
            stop.Token.ThrowIfCancellationRequested();
            timer.Stop();
            Lock(false);
            Drive();

            var cleanable = scan.Pages[0].Where(x => x.CanClean).ToList();
            T("Amount").Text = Entry.Format(cleanable.Sum(x => x.Size));
            T("Recommended").Text = Entry.Format(cleanable.Where(x => x.Rule.Auto).Sum(x => x.Size));

            for (int i = 0; i < 5; i++) {
                navCounts[i].Text = scan.Pages[i].Count.ToString();
            }

            Find<Ellipse>("StatusDot").Fill = Color("#10B981");
            T("Status").ToolTip = "已扫描可读目录合计 " + Entry.Format(scan.Dirs.ContainsKey(Scanner.Root) ? scan.Dirs[Scanner.Root] : 0) + "（不含 Windows 系统目录与无权路径）。";
            T("Status").Text = string.Format("已扫描 {0:N0} 个文件  ·  跳过受限 {1} 处  ·  链接 {2} 处", scan.Count, scan.Skipped, scan.Links);
            Cleaner.WriteLog("扫描完成：读取 " + scan.Count + " 个文件，发现可清理项 " + cleanable.Count + " 个");
            Navigate(0, Scanner.Root);
        } catch (Exception ex) {
            Lock(true);
            Show("Busy", false);
            Find<Ellipse>("StatusDot").Fill = Color("#94A3B8");
            T("EmptyHint").Text = "点击右上角「重新扫描」再次开始";
            T("EmptyTitle").Text = ex is OperationCanceledException ? "扫描已停止" : ex.Message;
        } finally {
            timer.Stop();
            T("RefreshLabel").Text = "重新扫描";
            Find<WpfPath>("RefreshIcon").Data = Icons.Refresh;
        }
    }

    void Navigate(int index, string path) {
        if (!ready) return;
        if (index >= 5) {
            try { children = scan.Browse(path); }
            catch (Exception ex) { ShowInfoDialog("无法读取目录", ex.Message); return; }
        }
        page = index;
        folder = path;
        ascending = false;

        for (int i = 0; i < navButtons.Length; i++) {
            bool active = (i == page);
            navButtons[i].Background = active ? Color("#ECFDF5") : Brushes.Transparent;
            navButtons[i].Foreground = Color(active ? "#065F46" : "#4B5563");
            navButtons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            navIcons[i].Stroke = Color(active ? "#059669" : "#6B7280");
            navCounts[i].Foreground = Color(active ? "#059669" : "#9CA3AF");
        }

        Show("FilterChips", page == 0);
        Show("Up", page >= 5 && folder != Scanner.Root);
        Show("TableHeader", page != 6);
        Show("Sort", page != 6);
        Show("TypeHead", page != 6);
        Show("AdviceHead", page != 6);
        T("Hint").Text = Hints[page];

        search.Clear();
        Render();
        UpdateSelectionSummary();
    }

    void Render() {
        if (!ready) return;
        string q = search.Text.Trim();
        var src = page >= 5 ? children : scan.Pages[page];
        IEnumerable<Entry> filtered = src;

        if (page == 0) {
            if (trashFilter == 1) filtered = filtered.Where(x => x.CanClean && x.Rule.Auto);
            else if (trashFilter == 2) filtered = filtered.Where(x => x.CanClean && !x.Rule.Auto);
            else if (trashFilter == 3) filtered = filtered.Where(x => x.IsProtected);
        }

        if (q.Length > 0) {
            filtered = filtered.Where(x => new[] { x.Name, x.Path, x.Advice, x.Type }.Any(y => y != null && y.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        if (page == 0) {
            view = (ascending
                ? filtered.OrderBy(x => x.IsProtected ? 1 : 0).ThenBy(x => x.Size)
                : filtered.OrderBy(x => x.IsProtected ? 1 : 0).ThenByDescending(x => x.Size)).ToList();
        } else {
            view = (ascending ? filtered.OrderBy(x => x.Size) : filtered.OrderByDescending(x => x.Size)).ToList();
        }

        double max = view.Count == 0 ? 1 : Math.Max(1, view.Max(x => x.Size));
        foreach (var x in view) {
            x.Bar = x.Size <= 0 ? 0 : Math.Max(3, 96.0 * x.Size / max);
        }

        string titleText = page >= 5 ? folder : Titles[page];
        T("Heading").Text = titleText;
        T("Heading").ToolTip = titleText;
        T("CountText").Text = view.Count + " 项";

        if (page == 0) {
            T("Hint").Text = q.Length == 0 ? Hints[0] : "筛选期间仅统计与清理当前匹配到的已勾选项，清空搜索可恢复全部视图。";
        } else if (page == 6) {
            T("Hint").Text = "当前展示 " + Entry.Format(view.Sum(x => Math.Max(0, x.Size))) + "（不含 Windows 系统及未读区域），点击色块可进入下一级。";
        }

        B("Sort").Content = ascending ? "占用大小  ↑" : "占用大小  ↓";
        rows.ItemsSource = view;
        if (page != 6 && view.Count > 0) rows.ScrollIntoView(view[0]);

        Show("Rows", page != 6);
        Show("Map", page == 6);
        Show("Busy", false);
        Show("Empty", view.Count == 0 || (page == 6 && view.All(x => x.Size <= 0)));
        T("EmptyTitle").Text = q.Length > 0 ? "没有匹配的项目" : "当前分类暂无可显示内容";
        T("EmptyHint").Text = q.Length > 0 ? "可以尝试修改搜索关键词或切换筛选标签" : "可切换左侧视图或点击重新扫描";

        Draw();
        UpdateSelectionSummary();
    }

    void UpdateSelectionSummary() {
        if (!ready) return;
        var allChosen = scan.Pages[0].Where(x => x.CanClean && x.Chosen).ToList();
        long allBytes = allChosen.Sum(x => x.Size);
        T("SelectedHero").Text = Entry.Format(allBytes);
        T("SelectedCountHero").Text = allChosen.Count > 0 ? ("已选 " + allChosen.Count + " 项缓存") : "暂未勾选";

        var activeChosen = (page == 0 ? view : scan.Pages[0]).Where(x => x.CanClean && x.Chosen).ToList();
        T("Selection").Text = page == 0
            ? "已选 " + activeChosen.Count + " 项  ·  预计释放 " + Entry.Format(activeChosen.Sum(x => x.Size))
            : "当前视图仅供空间分析与浏览";
        B("Clean").Content = page == 0 ? (search.Text.Trim().Length > 0 ? "清理筛选所选" : "清理所选") : "前往垃圾清理";
        B("Clean").IsEnabled = page != 0 || activeChosen.Count > 0;
        Show("SelectAuto", page == 0);
        Show("SelectNone", page == 0);
    }

    void Choose(bool auto) {
        if (!ready) return;
        foreach (var x in scan.Pages[0]) {
            if (x.CanClean) x.Chosen = auto && x.Rule.Auto;
        }
        search.Clear();
        UpdateSelectionSummary();
    }

    void RowAction(object sender, RoutedEventArgs e) {
        var b = e.OriginalSource as FrameworkElement;
        if (b == null) return;
        var x = b.DataContext as Entry;
        if (x == null) return;

        if (b is CheckBox) {
            x.Chosen = ((CheckBox)b).IsChecked == true;
            UpdateSelectionSummary();
            return;
        }

        try {
            switch ((string)b.Tag) {
                case "browse":
                    Navigate(5, x.Path);
                    break;
                case "locate":
                    Locate(x);
                    break;
                case "settings":
                    Process.Start("ms-settings:appsfeatures");
                    break;
                case "details":
                    ShowListDialog(x.Name, x.Caption, x.Rule.Files.Select(f => f.Info), false);
                    break;
            }
        } catch (Exception ex) {
            ShowInfoDialog("操作提示", ex.Message);
        }
    }

    void Locate(Entry x) {
        if (!File.Exists(x.Path) && !Directory.Exists(x.Path)) {
            ShowInfoDialog("路径不存在", "该文件或目录位置已变化，建议重新扫描。");
            return;
        }
        Process.Start(IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            (x.IsFile ? "/select," : "") + "\"" + x.Path + "\"");
    }

    void ExportCurrent() {
        if (!ready || view == null || view.Count == 0) {
            ShowInfoDialog("导出提示", "当前视图暂无可导出的项目。");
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
            Cleaner.ExportCsv(dlg.FileName, view);
            Cleaner.WriteLog("导出 CSV (" + view.Count + " 项): " + dlg.FileName);
            ShowInfoDialog("导出成功", "已导出 " + view.Count + " 条记录（UTF-8 BOM 编码，Excel 可直接打开）：\n" + dlg.FileName);
        } catch (Exception ex) {
            ShowInfoDialog("导出失败", ex.Message);
        }
    }

    bool ShowListDialog(string title, string note, IEnumerable<string> lines, bool confirm) {
        var d = new Window {
            Owner = Window,
            Width = Math.Min(860, Window.ActualWidth - 40),
            Height = Math.Min(560, Window.ActualHeight - 24),
            MinWidth = 520,
            MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = title,
            Background = Color("#F6F8FA"),
            FontFamily = Window.FontFamily,
            FontSize = 13,
            Foreground = Color("#0F172A"),
            Resources = Window.Resources
        };

        var root = new DockPanel { Margin = new Thickness(22) };
        d.Content = root;

        var header = new Border {
            Background = Color("#FFFFFF"),
            BorderBrush = Color(confirm ? "#FDE68A" : "#E5E7EB"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 14)
        };
        header.Child = new TextBlock {
            Text = note,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Color("#334155"),
            LineHeight = 20
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var foot = new StackPanel {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);

        var cancelBtn = new Button { Content = confirm ? "取消" : "关闭", IsCancel = true, IsDefault = true, Padding = new Thickness(18, 8, 18, 8) };
        cancelBtn.Click += (s, e) => d.DialogResult = false;
        foot.Children.Add(cancelBtn);

        if (confirm) {
            var okBtn = new Button {
                Content = "确认永久删除",
                Background = Color("#DC2626"),
                BorderBrush = Color("#DC2626"),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(20, 8, 20, 8),
                Margin = new Thickness(10, 0, 0, 0)
            };
            okBtn.Click += (s, e) => d.DialogResult = true;
            foot.Children.Add(okBtn);
        }

        var box = new Border {
            Background = Color("#FFFFFF"),
            BorderBrush = Color("#E5E7EB"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4)
        };
        box.Child = new ListBox {
            ItemsSource = lines.ToList(),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
            FontSize = 12.5
        };
        root.Children.Add(box);

        return d.ShowDialog() == true;
    }

    void ShowInfoDialog(string title, string message) {
        var d = new Window {
            Owner = Window,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Title = title,
            Background = Color("#F6F8FA"),
            FontFamily = Window.FontFamily,
            FontSize = 13,
            Foreground = Color("#0F172A"),
            Resources = Window.Resources
        };
        var stack = new StackPanel { Margin = new Thickness(22) };
        stack.Children.Add(new TextBlock {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Color("#334155"),
            LineHeight = 20,
            Margin = new Thickness(0, 0, 0, 18)
        });
        var ok = new Button {
            Content = "知道了",
            Style = (Style)Window.Resources["PrimaryBtn"],
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(20, 8, 20, 8),
            IsDefault = true,
            IsCancel = true
        };
        ok.Click += (s, e) => d.Close();
        stack.Children.Add(ok);
        d.Content = stack;
        d.ShowDialog();
    }

    void ShowReportDialog(CleanResult res) {
        var d = new Window {
            Owner = Window,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Title = "清理完成",
            Background = Color("#F6F8FA"),
            FontFamily = Window.FontFamily,
            FontSize = 13,
            Foreground = Color("#0F172A"),
            Resources = Window.Resources
        };
        var root = new StackPanel { Margin = new Thickness(24) };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        var badge = new Border {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(11), Background = Color("#ECFDF5"),
            Child = new WpfPath {
                Width = 19, Height = 19, Stretch = Stretch.Uniform, Data = Icons.Shield,
                Stroke = Color("#059669"), StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            }
        };
        head.Children.Add(badge);
        var titles = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "本轮清理已完成", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Color("#0F172A") });
        titles.Children.Add(new TextBlock { Text = "即将自动重新扫描 C 盘最新空间状态", FontSize = 12, Foreground = Color("#64748B"), Margin = new Thickness(0, 2, 0, 0) });
        head.Children.Add(titles);
        root.Children.Add(head);

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        AddReportCard(grid, 0, "已删除文件", res.DeletedCount.ToString("N0") + " 个", "跳过 " + res.SkippedCount + " 个", "#0F172A");
        AddReportCard(grid, 1, "文件大小合计", Entry.Format(res.DeletedBytes), "已通过句柄校验", "#059669");
        string deltaText = res.NetChange >= 0 ? ("+" + Entry.Format(res.NetChange)) : ("-" + Entry.Format(-res.NetChange));
        AddReportCard(grid, 2, "C 盘净变化", deltaText, "可用 " + Entry.Format(res.FreeAfter), "#0D9488");
        root.Children.Add(grid);

        root.Children.Add(new TextBlock {
            Text = "注：若清理期间系统或浏览器仍在后台写入，磁盘净变化与文件大小合计可能略有差异。",
            TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Foreground = Color("#64748B"), Margin = new Thickness(0, 0, 0, 18)
        });

        var ok = new Button {
            Content = "完成并刷新",
            Style = (Style)Window.Resources["PrimaryBtn"],
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true
        };
        ok.Click += (s, e) => d.Close();
        root.Children.Add(ok);
        d.Content = root;
        d.ShowDialog();
    }

    void AddReportCard(Grid grid, int col, string label, string val, string sub, string valHex) {
        var b = new Border {
            Background = Color("#FFFFFF"),
            BorderBrush = Color("#E5E7EB"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(col == 0 ? 0 : 6, 0, col == 2 ? 0 : 6, 0)
        };
        var s = new StackPanel();
        s.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = Color("#64748B") });
        s.Children.Add(new TextBlock { Text = val, FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Color(valHex), Margin = new Thickness(0, 4, 0, 2) });
        s.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Color("#94A3B8") });
        b.Child = s;
        Grid.SetColumn(b, col);
        grid.Children.Add(b);
    }

    async void Clean() {
        if (!ready) return;
        if (page != 0) { Navigate(0, Scanner.Root); return; }

        var picked = view.Where(x => x.CanClean && x.Chosen).ToList();
        if (picked.Count == 0) return;

        var list = picked.SelectMany(x => new[] { "▶ " + x.Name + "    (" + x.Display + ")    " + x.Caption }
            .Concat(x.Rule.Files.Select(f => "    " + f.Info)));
        string msg = "共选中 " + picked.Count + " 项，" + picked.Sum(x => x.Rule.Files.Count).ToString("N0") +
            " 个文件，预计释放 " + Entry.Format(picked.Sum(x => x.Size)) +
            "。\n文件将永久删除（不进入回收站），且每份文件都会重新核验路径锁与修改时间。请关闭相关应用后核对以下清单：";
        if (!ShowListDialog("核对清理清单", msg, list, true)) return;

        Lock(true);
        cleaning = true;
        B("Refresh").IsEnabled = false;
        T("EmptyTitle").Text = "正在逐文件安全核验并清理";
        T("EmptyHint").Text = "正在验证独占句柄与白名单边界...";

        long freeBefore = 0;
        try { freeBefore = new DriveInfo("C").AvailableFreeSpace; } catch { }

        int done = 0, skip = 0;
        long sum = 0;
        try {
            await Task.Run(() => {
                foreach (var item in picked) {
                    foreach (var file in item.Rule.Files) {
                        if (Cleaner.Remove(scan, item.Rule, file)) {
                            done++;
                            sum += file.Bytes;
                        } else {
                            skip++;
                        }
                    }
                }
            });

            long freeAfter = freeBefore;
            try { freeAfter = new DriveInfo("C").AvailableFreeSpace; } catch { }

            var result = new CleanResult {
                DeletedCount = done,
                SkippedCount = skip,
                DeletedBytes = sum,
                FreeBefore = freeBefore,
                FreeAfter = freeAfter
            };
            Cleaner.WriteLog(string.Format("清理完成：删除 {0} 个文件（{1}），跳过 {2} 个，C 盘净变化 {3}",
                done, Entry.Format(sum), skip, Entry.Format(Math.Max(0, result.NetChange))));
            ShowReportDialog(result);
        } finally {
            cleaning = false;
            B("Refresh").IsEnabled = true;
            Run();
        }
    }

    void Draw() {
        if (!ready || page != 6 || view == null) return;
        map.Children.Clear();
        var data = view.Where(x => x.Size > 0).ToList();
        if (data.Count > 120) {
            var other = new Entry("其余 " + (data.Count - 119) + " 项", folder, data.Skip(119).Sum(x => x.Size), "合计", "", 8);
            data = data.Take(119).ToList();
            data.Add(other);
        }
        Tile(data, 0, data.Count, 0, 0, map.ActualWidth, map.ActualHeight);
    }

    void Tile(List<Entry> a, int lo, int hi, double left, double top, double width, double height) {
        if (hi <= lo || width < 4 || height < 4) return;
        if (hi - lo == 1) {
            var entry = a[lo];
            // Restrained, minimalist Emerald + Deep Slate + Teal luxury spectrum
            var colors = new[] {
                "#059669", "#1E293B", "#0F766E", "#047857",
                "#334155", "#10B981", "#0D9488", "#475569"
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 6, 10, 6) };
            if (width > 42 && height > 24) {
                stack.Children.Add(new TextBlock {
                    Text = entry.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    FontSize = width > 170 ? 15.5 : 12.5
                });
            }
            if (width > 68 && height > 52) {
                stack.Children.Add(new TextBlock {
                    Text = entry.Display,
                    Foreground = Color("#F8FAFC"),
                    Opacity = 0.9,
                    FontSize = 12,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
            var baseBrush = Color(colors[lo % colors.Length]);
            var tile = new Border {
                Child = stack,
                Width = Math.Max(1, width - 4),
                Height = Math.Max(1, height - 4),
                CornerRadius = new CornerRadius(9),
                Background = baseBrush,
                ToolTip = entry.Path + "\n" + entry.Display,
                Cursor = Cursors.Hand
            };
            tile.MouseEnter += (s, e) => tile.Opacity = 0.88;
            tile.MouseLeave += (s, e) => tile.Opacity = 1.0;
            tile.MouseLeftButtonUp += (s, e) => {
                if (entry.Type == "合计") Navigate(5, folder);
                else if (entry.Folder) Navigate(6, entry.Path);
                else { Navigate(5, folder); search.Text = entry.Name; }
            };
            Canvas.SetLeft(tile, left);
            Canvas.SetTop(tile, top);
            map.Children.Add(tile);
            return;
        }

        double sum = 0;
        for (int j = lo; j < hi; j++) sum += a[j].Size;
        if (sum <= 0) return;

        int split = lo + 1;
        double part = a[lo].Size;
        while (split < hi - 1 && part + a[split].Size / 2.0 < sum / 2.0) part += a[split++].Size;
        double frac = part / sum;

        if (width >= height) {
            Tile(a, lo, split, left, top, width * frac, height);
            Tile(a, split, hi, left + width * frac, top, width * (1 - frac), height);
        } else {
            Tile(a, lo, split, left, top, width, height * frac);
            Tile(a, split, hi, left, top + height * frac, width, height * (1 - frac));
        }
    }
}
}
