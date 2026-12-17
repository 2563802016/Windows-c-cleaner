using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using WpfPath = System.Windows.Shapes.Path;

namespace CleanC {
public sealed class FeedbackPayload {
    public string category { get; set; }
    public string title { get; set; }
    public string content { get; set; }
    public string contact { get; set; }
    public string appVersion { get; set; }
    public string osVersion { get; set; }
    public string machineArch { get; set; }
    public string source { get; set; }
    public string diagnostics { get; set; }
}

public sealed class FeedbackResult {
    public bool Ok { get; set; }
    public string TicketNo { get; set; }
    public string Status { get; set; }
    public string CreatedAt { get; set; }
    public string Message { get; set; }
}

public sealed class TicketRecord {
    public string ticketNo { get; set; }
    public string category { get; set; }
    public string categoryLabel { get; set; }
    public string status { get; set; }
    public string statusLabel { get; set; }
    public string priority { get; set; }
    public string priorityLabel { get; set; }
    public string title { get; set; }
    public string content { get; set; }
    public string contact { get; set; }
    public string appVersion { get; set; }
    public string adminNote { get; set; }
    public string createdAt { get; set; }
    public string updatedAt { get; set; }
    public string resolvedAt { get; set; }
}

public sealed class TicketLookupResult {
    public bool Ok { get; set; }
    public string Message { get; set; }
    public List<TicketRecord> Items { get; set; }
}

internal static class LocalTicketStore {
    const int MaxSaved = 50;

    static string StorePath() {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CleanC",
            "feedback-tickets.json"
        );
    }

    internal static List<TicketRecord> Load() {
        try {
            string path = StorePath();
            if (!File.Exists(path)) return new List<TicketRecord>();
            string json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json)) return new List<TicketRecord>();
            var list = new JavaScriptSerializer().Deserialize<List<TicketRecord>>(json);
            return list ?? new List<TicketRecord>();
        } catch {
            return new List<TicketRecord>();
        }
    }

    internal static void SaveAll(List<TicketRecord> items) {
        try {
            string path = StorePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var trimmed = (items ?? new List<TicketRecord>()).Take(MaxSaved).ToList();
            string json = new JavaScriptSerializer().Serialize(trimmed);
            File.WriteAllText(path, json, Encoding.UTF8);
        } catch { }
    }

    internal static void Upsert(TicketRecord record) {
        if (record == null || string.IsNullOrWhiteSpace(record.ticketNo)) return;
        var list = Load();
        list.RemoveAll(x => string.Equals(x.ticketNo, record.ticketNo, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, record);
        SaveAll(list);
    }

    internal static void MergeRemote(IEnumerable<TicketRecord> remoteItems) {
        if (remoteItems == null) return;
        var remoteMap = new Dictionary<string, TicketRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in remoteItems) {
            if (item != null && !string.IsNullOrWhiteSpace(item.ticketNo)) remoteMap[item.ticketNo] = item;
        }
        if (remoteMap.Count == 0) return;

        var list = Load();
        bool changed = false;
        for (int i = 0; i < list.Count; i++) {
            TicketRecord updated;
            if (list[i] != null && !string.IsNullOrWhiteSpace(list[i].ticketNo) && remoteMap.TryGetValue(list[i].ticketNo, out updated)) {
                list[i] = updated;
                changed = true;
            }
        }
        if (changed) SaveAll(list);
    }

    internal static void Clear() {
        try {
            string path = StorePath();
            if (File.Exists(path)) File.Delete(path);
        } catch { }
    }
}

public static class FeedbackClient {
    public static string ApiBase { get { return AppInfo.ResolveApiBase(); } }
    public const string AppVersion = AppInfo.Version;
    static readonly HttpClient Http = CreateHttpClient();

    static HttpClient CreateHttpClient() {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        return new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public static async Task<FeedbackResult> SubmitAsync(FeedbackPayload payload) {
        var json = new JavaScriptSerializer().Serialize(payload);
        using (var content = new StringContent(json, Encoding.UTF8, "application/json")) {
            HttpResponseMessage resp = await Http.PostAsync(ApiBase + "/feedbacks", content);
            string body = await resp.Content.ReadAsStringAsync();
            var parsed = TryParseMap(body);
            string serverMsg = ReadString(parsed, "message");

            if (resp.IsSuccessStatusCode) {
                return new FeedbackResult {
                    Ok = true,
                    TicketNo = ReadString(parsed, "ticketNo"),
                    Status = ReadString(parsed, "status"),
                    CreatedAt = ReadString(parsed, "createdAt"),
                    Message = string.IsNullOrEmpty(serverMsg) ? "感谢您的反馈，我们已收到。" : serverMsg
                };
            }

            if ((int)resp.StatusCode == 400 || (int)resp.StatusCode == 429) {
                return new FeedbackResult {
                    Ok = false,
                    Message = !string.IsNullOrEmpty(serverMsg) ? serverMsg : "输入内容不符合要求，请检查后重试。"
                };
            }

            return new FeedbackResult {
                Ok = false,
                Message = "提交暂时未成功（状态码 " + (int)resp.StatusCode + "），请稍后重试。"
            };
        }
    }

    public static async Task<TicketLookupResult> LookupAsync(string query) {
        string url = ApiBase + "/feedbacks/lookup?q=" + Uri.EscapeDataString((query ?? "").Trim());
        HttpResponseMessage resp = await Http.GetAsync(url);
        return await ParseLookupResponse(resp);
    }

    public static async Task<TicketLookupResult> LookupBatchAsync(IEnumerable<string> ticketNos) {
        var list = (ticketNos ?? Enumerable.Empty<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();
        if (list.Count == 0) {
            return new TicketLookupResult { Ok = true, Items = new List<TicketRecord>() };
        }
        var json = new JavaScriptSerializer().Serialize(new { ticketNos = list });
        using (var content = new StringContent(json, Encoding.UTF8, "application/json")) {
            HttpResponseMessage resp = await Http.PostAsync(ApiBase + "/feedbacks/lookup", content);
            return await ParseLookupResponse(resp);
        }
    }

    static async Task<TicketLookupResult> ParseLookupResponse(HttpResponseMessage resp) {
        string body = await resp.Content.ReadAsStringAsync();
        if (resp.IsSuccessStatusCode) {
            try {
                var parsed = new JavaScriptSerializer().Deserialize<TicketLookupPayload>(body);
                return new TicketLookupResult {
                    Ok = true,
                    Items = (parsed != null && parsed.items != null) ? parsed.items : new List<TicketRecord>()
                };
            } catch {
                return new TicketLookupResult { Ok = false, Message = "解析查询结果失败，请稍后重试。", Items = new List<TicketRecord>() };
            }
        }
        int code = (int)resp.StatusCode;
        if (code == 400 || code == 429) {
            var map = TryParseMap(body);
            string msg = ReadString(map, "message");
            return new TicketLookupResult {
                Ok = false,
                Message = !string.IsNullOrEmpty(msg) ? msg : "请输入有效的工单号或联系方式后重试。",
                Items = new List<TicketRecord>()
            };
        }
        if (code == 401 || code == 403 || code == 404) {
            return new TicketLookupResult {
                Ok = false,
                Message = "云端工单查询服务暂未启用，当前仅展示本机已保存的记录。",
                Items = new List<TicketRecord>()
            };
        }
        return new TicketLookupResult {
            Ok = false,
            Message = "查询服务暂时繁忙（状态码 " + code + "），请稍后再试。",
            Items = new List<TicketRecord>()
        };
    }

    sealed class TicketLookupPayload {
        public List<TicketRecord> items { get; set; }
    }

    static Dictionary<string, object> TryParseMap(string json) {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try {
            return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        } catch {
            return null;
        }
    }

    static string ReadString(Dictionary<string, object> map, string key) {
        object val;
        if (map != null && map.TryGetValue(key, out val) && val != null) {
            return val.ToString();
        }
        return "";
    }
}

public partial class MainWindowController {
    static readonly Tuple<string, string>[] FeedbackCategories = {
        Tuple.Create("BUG", "问题反馈"),
        Tuple.Create("FALSE_POSITIVE", "误报规则"),
        Tuple.Create("FEATURE", "功能建议"),
        Tuple.Create("PERFORMANCE", "性能卡顿"),
        Tuple.Create("UI", "界面体验"),
        Tuple.Create("OTHER", "其他建议")
    };

    Window BuildFeedbackSheet(int initialTab = 0) {
        double sheetHeight = Window != null && Window.ActualHeight > 120
            ? Math.Min(650, Window.ActualHeight - 36)
            : 650;
        var dialog = CreateSheet("意见反馈与工单", 592, sheetHeight, true);
        dialog.MinWidth = 540;
        dialog.MinHeight = 520;

        var outerDock = new DockPanel { Margin = new Thickness(22, 16, 22, 18) };

        // Top Header + 2-Tab Apple Segmented Switch
        var topDock = new DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = true };
        var tabWrap = new Border {
            Background = Color("#EFEFF4"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(3),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        var tabStack = new StackPanel { Orientation = Orientation.Horizontal };
        var segStyle = (Style)Window.Resources["SegBtn"];
        var submitTabBtn = new Button { Content = "提交反馈", Style = segStyle, Height = 26, Padding = new Thickness(12, 0, 12, 0), FontSize = 12 };
        var queryTabBtn = new Button { Content = "工单进度", Style = segStyle, Height = 26, Padding = new Thickness(12, 0, 12, 0), FontSize = 12 };
        tabStack.Children.Add(submitTabBtn);
        tabStack.Children.Add(queryTabBtn);
        tabWrap.Child = tabStack;
        DockPanel.SetDock(tabWrap, Dock.Right);
        topDock.Children.Add(tabWrap);

        var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var badge = new Border {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(10),
            Background = Color("#E8F8F0"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new WpfPath {
                Width = 17,
                Height = 17,
                Stretch = Stretch.Uniform,
                Data = Icons.Feedback,
                Stroke = Color("#059669"),
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        header.Children.Add(badge);
        var titles = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var headTitle = new TextBlock { Text = "告诉我们你的想法", FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = Color("#1D1D1F") };
        var headSub = new TextBlock { Text = "提交问题或建议，并随时追踪处理进度", FontSize = 11.5, Foreground = Color("#86868B"), Margin = new Thickness(0, 2, 0, 0) };
        titles.Children.Add(headTitle);
        titles.Children.Add(headSub);
        header.Children.Add(titles);
        topDock.Children.Add(header);

        DockPanel.SetDock(topDock, Dock.Top);
        outerDock.Children.Add(topDock);

        // ===========================
        // TAB 1: SUBMIT FEEDBACK VIEW
        // ===========================
        var submitView = new DockPanel { LastChildFill = true };

        var submitFooter = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        var hintTxt = new TextBlock {
            Text = "提交后将自动保存单号到本机「工单进度」",
            FontSize = 11.5,
            Foreground = Color("#86868B"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(hintTxt, Dock.Left);
        submitFooter.Children.Add(hintTxt);

        var submitBtn = new Button {
            ToolTip = "发送反馈，提交后会在这台电脑上保存工单号。",
            Content = "提交反馈",
            Style = (Style)Window.Resources["PrimaryBtn"],
            Height = 32,
            Padding = new Thickness(20, 0, 20, 0),
            Margin = new Thickness(10, 0, 0, 0)
        };
        var cancelBtn = new Button {
            Content = "关闭",
            Style = (Style)Window.Resources["SoftSlateBtn"],
            IsCancel = true,
            Height = 32,
            Padding = new Thickness(16, 0, 16, 0)
        };
        DockPanel.SetDock(submitBtn, Dock.Right);
        DockPanel.SetDock(cancelBtn, Dock.Right);
        submitFooter.Children.Add(submitBtn);
        submitFooter.Children.Add(cancelBtn);
        DockPanel.SetDock(submitFooter, Dock.Bottom);
        submitView.Children.Add(submitFooter);

        var formStack = new StackPanel();
        var formScroll = new ScrollViewer {
            Content = formStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        submitView.Children.Add(formScroll);

        // Category segmented picker
        formStack.Children.Add(FieldLabel("反馈类型"));
        string selectedCategory = FeedbackCategories[0].Item1;
        var catWrap = new Border {
            Background = Color("#EFEFF4"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(3),
            Margin = new Thickness(0, 0, 0, 13)
        };
        var catGrid = new UniformGrid { Columns = FeedbackCategories.Length };
        var catButtons = new List<Button>();
        Action syncCategories = () => {
            for (int i = 0; i < catButtons.Count; i++) {
                StyleSeg(catButtons[i], FeedbackCategories[i].Item1 == selectedCategory);
            }
        };
        foreach (var item in FeedbackCategories) {
            string key = item.Item1;
            var btn = new Button {
                Content = item.Item2,
                Style = segStyle,
                Height = 26,
                Padding = new Thickness(4, 0, 4, 0),
                FontSize = 12
            };
            btn.Click += (s, e) => { selectedCategory = key; syncCategories(); };
            catButtons.Add(btn);
            catGrid.Children.Add(btn);
        }
        syncCategories();
        catWrap.Child = catGrid;
        formStack.Children.Add(catWrap);

        // Title
        formStack.Children.Add(FieldLabel("反馈标题"));
        TextBox titleInput;
        formStack.Children.Add(BuildInputBox("一句话概括问题或建议（2 - 150 字）", false, 0, out titleInput));

        // Content
        formStack.Children.Add(FieldLabel("详细描述"));
        TextBox contentInput;
        formStack.Children.Add(BuildInputBox("请描述具体情况、相关软件或路径，方便我们定位与改进…", true, 96, out contentInput));

        // Contact with clear Ticket-Lookup reminder
        var contactHead = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var contactBadge = new TextBlock {
            Text = "建议填写，凭此可查进度",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Color("#059669"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(contactBadge, Dock.Right);
        contactHead.Children.Add(contactBadge);
        contactHead.Children.Add(new TextBlock {
            Text = "联系方式",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Color("#3A3A3C"),
            VerticalAlignment = VerticalAlignment.Center
        });
        formStack.Children.Add(contactHead);

        TextBox contactInput;
        var contactBox = BuildInputBox("邮箱 / QQ / 微信（填写后换电脑也能按联系方式找回工单）", false, 0, out contactInput);
        contactBox.Margin = new Thickness(0, 0, 0, 6);
        formStack.Children.Add(contactBox);
        formStack.Children.Add(new TextBlock {
            Text = "提示：不填联系方式也可提交，本机将自动记住工单号；若需跨设备查询进度，建议留下邮箱或 QQ。",
            FontSize = 11,
            Foreground = Color("#86868B"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 0, 12)
        });

        // Diagnostics opt-in card
        var diagCheck = new CheckBox {
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0)
        };
        var diagLabel = new TextBlock {
            Text = "附带系统环境与 CleanC 运行日志摘要（不含任何个人文件清单）",
            FontSize = 12,
            Foreground = Color("#3A3A3C"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var diagRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(diagCheck, Dock.Left);
        diagRow.Children.Add(diagCheck);
        diagRow.Children.Add(diagLabel);
        var diagCard = new Border {
            Background = Color("#F5F5F7"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 12),
            Cursor = Cursors.Hand,
            Child = diagRow
        };
        diagCard.MouseLeftButtonUp += (s, e) => {
            if (e.OriginalSource is CheckBox) return;
            diagCheck.IsChecked = diagCheck.IsChecked != true;
        };
        formStack.Children.Add(diagCard);

        // Inline Submit Error Banner
        var submitErrorBorder = new Border {
            Visibility = Visibility.Collapsed,
            Background = Color("#FFECEB"),
            BorderBrush = Color("#FECACA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 4)
        };
        var submitErrorText = new TextBlock {
            Foreground = Color("#D70015"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17
        };
        submitErrorBorder.Child = submitErrorText;
        formStack.Children.Add(submitErrorBorder);

        // ===========================
        // TAB 2: TICKET QUERY VIEW
        // ===========================
        var queryView = new DockPanel { LastChildFill = true, Visibility = Visibility.Collapsed };

        // Top Search Controls
        var queryControls = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var searchBarDock = new DockPanel { LastChildFill = true };

        var refreshBtn = new Button {
            Content = "刷新",
            Style = (Style)Window.Resources["SoftGreenBtn"],
            Height = 32,
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "同步最新工单处理进度"
        };
        var searchBtn = new Button {
            ToolTip = "输入工单号或提交时的联系方式，查询处理进度。",
            Content = "查询",
            Style = (Style)Window.Resources["PrimaryBtn"],
            Height = 32,
            Padding = new Thickness(15, 0, 15, 0),
            Margin = new Thickness(8, 0, 0, 0)
        };
        DockPanel.SetDock(refreshBtn, Dock.Right);
        DockPanel.SetDock(searchBtn, Dock.Right);
        searchBarDock.Children.Add(refreshBtn);
        searchBarDock.Children.Add(searchBtn);

        TextBox queryInput;
        var queryInputBox = BuildInputBox("输入工单号（如 FB-...）或提交时的联系方式", false, 0, out queryInput);
        queryInputBox.Margin = new Thickness(0);
        queryInputBox.Height = 32;
        searchBarDock.Children.Add(queryInputBox);
        queryControls.Children.Add(searchBarDock);

        // Sub-bar: mode status + clear/back button
        var subBar = new DockPanel { Margin = new Thickness(0, 9, 0, 0), LastChildFill = true };
        var clearLocalBtn = new Button {
            ToolTip = "只清空这台电脑上保存的工单记录，已提交的反馈会保留。",
            Content = "清空本机记录",
            Style = (Style)Window.Resources["GhostBtn"],
            Padding = new Thickness(6, 2, 6, 2),
            FontSize = 11.5,
            Visibility = Visibility.Collapsed
        };
        var backLocalBtn = new Button {
            ToolTip = "回到这台电脑上保存的工单列表。",
            Content = "返回本机记录",
            Style = (Style)Window.Resources["SoftGreenBtn"],
            Padding = new Thickness(9, 2.5, 9, 2.5),
            FontSize = 11.5,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 6, 0)
        };
        DockPanel.SetDock(clearLocalBtn, Dock.Right);
        DockPanel.SetDock(backLocalBtn, Dock.Right);
        subBar.Children.Add(clearLocalBtn);
        subBar.Children.Add(backLocalBtn);

        var queryStatusText = new TextBlock {
            FontSize = 11.5,
            Foreground = Color("#6E6E73"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        subBar.Children.Add(queryStatusText);
        queryControls.Children.Add(subBar);

        // Success / Notice Banner in Query View
        var queryNoticeBorder = new Border {
            Visibility = Visibility.Collapsed,
            Background = Color("#E8F8F0"),
            BorderBrush = Color("#BEEAD3"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 9, 0, 0)
        };
        var queryNoticeText = new TextBlock {
            Foreground = Color("#065F46"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17
        };
        queryNoticeBorder.Child = queryNoticeText;
        queryControls.Children.Add(queryNoticeBorder);

        // Error Banner in Query View
        var queryErrorBorder = new Border {
            Visibility = Visibility.Collapsed,
            Background = Color("#FFECEB"),
            BorderBrush = Color("#FECACA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 9, 0, 0)
        };
        var queryErrorText = new TextBlock {
            Foreground = Color("#D70015"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17
        };
        queryErrorBorder.Child = queryErrorText;
        queryControls.Children.Add(queryErrorBorder);

        DockPanel.SetDock(queryControls, Dock.Top);
        queryView.Children.Add(queryControls);

        // Bottom bar on Query View
        var queryFooter = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 12, 0, 0) };
        var goSubmitBtn = new Button {
            Content = "继续提交新反馈",
            Style = (Style)Window.Resources["SoftGreenBtn"],
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0)
        };
        var queryCloseBtn = new Button {
            Content = "关闭",
            Style = (Style)Window.Resources["SoftSlateBtn"],
            Height = 32,
            Padding = new Thickness(18, 0, 18, 0)
        };
        queryCloseBtn.Click += (s, e) => dialog.Close();
        DockPanel.SetDock(goSubmitBtn, Dock.Left);
        DockPanel.SetDock(queryCloseBtn, Dock.Right);
        queryFooter.Children.Add(goSubmitBtn);
        queryFooter.Children.Add(queryCloseBtn);
        DockPanel.SetDock(queryFooter, Dock.Bottom);
        queryView.Children.Add(queryFooter);

        // Scrollable Ticket Cards Area
        var cardsPanel = new StackPanel();
        var cardsScroll = new ScrollViewer {
            Content = cardsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        queryView.Children.Add(cardsScroll);

        // Content container hosting both views
        var contentHost = new Grid();
        contentHost.Children.Add(submitView);
        contentHost.Children.Add(queryView);
        outerDock.Children.Add(contentHost);

        // State + Helpers
        int currentTab = initialTab;
        bool showingSearchResults = false;
        bool queryBusy = false;

        Action updateTabBadges = () => {
            int savedCount = LocalTicketStore.Load().Count;
            queryTabBtn.Content = savedCount > 0 ? "工单进度 (" + savedCount + ")" : "工单进度";
            StyleSeg(submitTabBtn, currentTab == 0);
            StyleSeg(queryTabBtn, currentTab == 1);
        };

        Action<List<TicketRecord>, bool> renderCards = null;
        Func<Task> syncLocalTickets = null;
        Func<string, Task> runSearch = null;

        renderCards = (items, isSearchMode) => {
            cardsPanel.Children.Clear();
            var localNos = new HashSet<string>(
                LocalTicketStore.Load().Where(x => !string.IsNullOrEmpty(x.ticketNo)).Select(x => x.ticketNo),
                StringComparer.OrdinalIgnoreCase
            );
            clearLocalBtn.Visibility = (!isSearchMode && localNos.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
            backLocalBtn.Visibility = isSearchMode ? Visibility.Visible : Visibility.Collapsed;

            if (items == null || items.Count == 0) {
                var emptyBox = new Border {
                    Background = Color("#F8F9FB"),
                    BorderBrush = Color("#E5E5EA"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(20, 28, 20, 28),
                    Margin = new Thickness(0, 6, 0, 0),
                    Child = new StackPanel {
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children = {
                            new TextBlock {
                                Text = isSearchMode ? "未找到匹配的工单" : "本机暂无已提交的工单记录",
                                FontSize = 13.5,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = Color("#1D1D1F"),
                                HorizontalAlignment = HorizontalAlignment.Center
                            },
                            new TextBlock {
                                Text = isSearchMode
                                    ? "请检查工单号（FB- 开头）或联系方式是否与提交时一致。"
                                    : "提交反馈后会自动保存单号到本机；也可以在上方输入单号或联系方式查询。",
                                FontSize = 12,
                                Foreground = Color("#86868B"),
                                TextWrapping = TextWrapping.Wrap,
                                TextAlignment = TextAlignment.Center,
                                Margin = new Thickness(0, 6, 0, 0),
                                MaxWidth = 420
                            }
                        }
                    }
                };
                cardsPanel.Children.Add(emptyBox);
                return;
            }

            foreach (var ticket in items) {
                cardsPanel.Children.Add(BuildTicketCard(ticket, localNos.Contains(ticket.ticketNo ?? ""), isSearchMode, () => {
                    LocalTicketStore.Upsert(ticket);
                    updateTabBadges();
                    renderCards(items, isSearchMode);
                }));
            }
        };

        syncLocalTickets = async () => {
            if (queryBusy) return;
            var local = LocalTicketStore.Load();
            showingSearchResults = false;
            queryErrorBorder.Visibility = Visibility.Collapsed;
            renderCards(local, false);

            if (local.Count == 0) {
                queryStatusText.Text = "可输入单号或联系方式查询历史反馈";
                return;
            }

            queryBusy = true;
            refreshBtn.IsEnabled = false;
            queryStatusText.Text = "正在同步 " + local.Count + " 条本机记录的最新处理进度…";
            try {
                var res = await FeedbackClient.LookupBatchAsync(local.Select(x => x.ticketNo));
                if (res.Ok) {
                    LocalTicketStore.MergeRemote(res.Items);
                    var refreshed = LocalTicketStore.Load();
                    updateTabBadges();
                    renderCards(refreshed, false);
                    queryStatusText.Text = "本机已存 " + refreshed.Count + " 条记录 · 已同步最新进度";
                } else {
                    queryStatusText.Text = "显示本机缓存（" + local.Count + " 条）";
                    queryErrorText.Text = res.Message;
                    queryErrorBorder.Visibility = Visibility.Visible;
                }
            } catch (Exception ex) {
                queryStatusText.Text = "显示本机缓存（" + local.Count + " 条，离线）";
                queryErrorText.Text = "同步进度失败：" + ex.GetBaseException().Message;
                queryErrorBorder.Visibility = Visibility.Visible;
            } finally {
                queryBusy = false;
                refreshBtn.IsEnabled = true;
            }
        };

        runSearch = async rawQ => {
            if (queryBusy) return;
            string q = (rawQ ?? "").Trim();
            queryNoticeBorder.Visibility = Visibility.Collapsed;
            queryErrorBorder.Visibility = Visibility.Collapsed;
            if (q.Length == 0) {
                await syncLocalTickets();
                return;
            }
            if (q.Length < 3) {
                queryErrorText.Text = "请输入至少 3 个字符的工单号或联系方式。";
                queryErrorBorder.Visibility = Visibility.Visible;
                return;
            }

            queryBusy = true;
            searchBtn.IsEnabled = false;
            refreshBtn.IsEnabled = false;
            showingSearchResults = true;
            queryStatusText.Text = "正在查询「" + q + "」…";
            try {
                var res = await FeedbackClient.LookupAsync(q);
                if (res.Ok) {
                    LocalTicketStore.MergeRemote(res.Items);
                    updateTabBadges();
                    renderCards(res.Items, true);
                    queryStatusText.Text = "查询「" + q + "」共找到 " + res.Items.Count + " 条工单";
                } else {
                    queryStatusText.Text = "查询未完成";
                    queryErrorText.Text = res.Message;
                    queryErrorBorder.Visibility = Visibility.Visible;
                }
            } catch (Exception ex) {
                queryStatusText.Text = "查询失败";
                Cleaner.WriteLog("工单查询失败: " + ex.GetBaseException().Message);
                queryErrorText.Text = "暂时无法连接服务，请检查网络后重试。";
                queryErrorBorder.Visibility = Visibility.Visible;
            } finally {
                queryBusy = false;
                searchBtn.IsEnabled = true;
                refreshBtn.IsEnabled = true;
            }
        };

        Action<int, bool> switchTab = (tabIndex, shouldSync) => {
            currentTab = tabIndex;
            submitView.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            queryView.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (tabIndex == 0) {
                headTitle.Text = "告诉我们你的想法";
                headSub.Text = "问题反馈、误报路径或改进建议将直接发送至 CleanC 团队";
            } else {
                headTitle.Text = "反馈工单进度查询";
                headSub.Text = "自动读取本机提交记录，也可按工单号或联系方式检索";
            }
            updateTabBadges();
            if (tabIndex == 1 && shouldSync) {
                if (showingSearchResults && !string.IsNullOrWhiteSpace(queryInput.Text)) {
                    var _ = runSearch(queryInput.Text);
                } else {
                    var _ = syncLocalTickets();
                }
            }
        };

        submitTabBtn.Click += (s, e) => switchTab(0, false);
        queryTabBtn.Click += (s, e) => switchTab(1, true);
        goSubmitBtn.Click += (s, e) => switchTab(0, false);

        searchBtn.Click += async (s, e) => await runSearch(queryInput.Text);
        refreshBtn.Click += async (s, e) => {
            if (showingSearchResults && !string.IsNullOrWhiteSpace(queryInput.Text)) {
                await runSearch(queryInput.Text);
            } else {
                await syncLocalTickets();
            }
        };
        queryInput.KeyDown += async (s, e) => {
            if (e.Key == Key.Enter) {
                e.Handled = true;
                await runSearch(queryInput.Text);
            }
        };
        backLocalBtn.Click += async (s, e) => {
            queryInput.Clear();
            queryNoticeBorder.Visibility = Visibility.Collapsed;
            await syncLocalTickets();
        };
        clearLocalBtn.Click += (s, e) => {
            LocalTicketStore.Clear();
            queryNoticeBorder.Visibility = Visibility.Collapsed;
            updateTabBadges();
            renderCards(new List<TicketRecord>(), false);
            queryStatusText.Text = "已清空本机缓存记录（不影响服务器端工单）";
        };

        submitBtn.Click += async (s, e) => {
            submitErrorBorder.Visibility = Visibility.Collapsed;
            string title = titleInput.Text.Trim();
            string bodyText = contentInput.Text.Trim();
            if (title.Length < 2 || title.Length > 150) {
                submitErrorText.Text = "请填写 2 到 150 个字符的反馈标题。";
                submitErrorBorder.Visibility = Visibility.Visible;
                titleInput.Focus();
                return;
            }
            if (bodyText.Length < 5 || bodyText.Length > 5000) {
                submitErrorText.Text = "请填写 5 到 5000 个字符的详细描述，方便我们定位问题。";
                submitErrorBorder.Visibility = Visibility.Visible;
                contentInput.Focus();
                return;
            }

            string contactVal = contactInput.Text.Trim();
            string catLabel = FeedbackCategories.First(x => x.Item1 == selectedCategory).Item2;
            submitBtn.IsEnabled = false;
            cancelBtn.IsEnabled = false;
            submitBtn.Content = "正在提交…";
            try {
                var payload = new FeedbackPayload {
                    category = selectedCategory,
                    title = title,
                    content = bodyText,
                    contact = contactVal,
                    appVersion = FeedbackClient.AppVersion,
                    osVersion = ReadOsDescription(),
                    machineArch = Environment.Is64BitOperatingSystem ? "x64" : "x86",
                    source = "desktop",
                    diagnostics = diagCheck.IsChecked == true ? CollectDiagnosticsSummary() : null
                };
                var res = await FeedbackClient.SubmitAsync(payload);
                if (res.Ok) {
                    Cleaner.WriteLog("意见反馈已提交: " + res.TicketNo + " (" + selectedCategory + ")");
                    LocalTicketStore.Upsert(new TicketRecord {
                        ticketNo = res.TicketNo,
                        category = selectedCategory,
                        categoryLabel = catLabel,
                        status = string.IsNullOrEmpty(res.Status) ? "PENDING" : res.Status,
                        statusLabel = "待处理",
                        title = title,
                        content = bodyText,
                        contact = contactVal,
                        appVersion = FeedbackClient.AppVersion,
                        createdAt = string.IsNullOrEmpty(res.CreatedAt) ? DateTime.UtcNow.ToString("o") : res.CreatedAt
                    });
                    titleInput.Clear();
                    contentInput.Clear();
                    showingSearchResults = false;
                    queryInput.Clear();
                    queryNoticeText.Text = "反馈已送达！单号 " + res.TicketNo + " 已自动保存到本机，可随时在此查看处理进度。";
                    queryNoticeBorder.Visibility = Visibility.Visible;
                    switchTab(1, true);
                    return;
                }
                submitErrorText.Text = res.Message;
                submitErrorBorder.Visibility = Visibility.Visible;
            } catch (Exception ex) {
                Cleaner.WriteLog("意见反馈提交失败: " + ex.GetBaseException().Message);
                submitErrorText.Text = "网络连接失败，请确认网络畅通后重试：" + ex.GetBaseException().Message;
                submitErrorBorder.Visibility = Visibility.Visible;
            } finally {
                submitBtn.IsEnabled = true;
                cancelBtn.IsEnabled = true;
                submitBtn.Content = "提交反馈";
            }
        };

        switchTab(initialTab, initialTab == 1);
        SetSheetContent(dialog, "意见反馈与工单", outerDock);
        return dialog;
    }

    Border BuildTicketCard(TicketRecord ticket, bool savedLocally, bool isSearchMode, Action onSaveLocal) {
        string statusCode = (ticket.status ?? "PENDING").ToUpperInvariant();
        string statusBg = "#FFF6E5";
        string statusInk = "#B45309";
        string statusText = string.IsNullOrEmpty(ticket.statusLabel) ? "待处理" : ticket.statusLabel;
        if (statusCode == "IN_PROGRESS") {
            statusBg = "#E0F2FE"; statusInk = "#0369A1";
            if (string.IsNullOrEmpty(ticket.statusLabel)) statusText = "处理中";
        } else if (statusCode == "RESOLVED") {
            statusBg = "#E8F8F0"; statusInk = "#059669";
            if (string.IsNullOrEmpty(ticket.statusLabel)) statusText = "已解决";
        } else if (statusCode == "CLOSED") {
            statusBg = "#F2F2F7"; statusInk = "#6E6E73";
            if (string.IsNullOrEmpty(ticket.statusLabel)) statusText = "已关闭";
        }

        var stack = new StackPanel();

        // Top row: ticketNo + category + local pill | status pill
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var statusPill = new Border {
            Background = Color(statusBg),
            CornerRadius = new CornerRadius(5.5),
            Padding = new Thickness(8, 2.5, 8, 2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = statusText, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Color(statusInk) }
        };
        DockPanel.SetDock(statusPill, Dock.Right);
        top.Children.Add(statusPill);

        var leftMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftMeta.Children.Add(new TextBlock {
            Text = ticket.ticketNo ?? "—",
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Color("#3A3A3C"),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrEmpty(ticket.categoryLabel)) {
            leftMeta.Children.Add(new Border {
                Background = Color("#F2F2F7"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = ticket.categoryLabel, FontSize = 11, Foreground = Color("#6E6E73") }
            });
        }
        if (savedLocally) {
            leftMeta.Children.Add(new Border {
                Background = Color("#E8F8F0"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "本机已存", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Color("#059669") }
            });
        }
        top.Children.Add(leftMeta);
        stack.Children.Add(top);

        // Title + content
        stack.Children.Add(new TextBlock {
            Text = ticket.title ?? "",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Color("#1D1D1F"),
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrEmpty(ticket.content)) {
            stack.Children.Add(new TextBlock {
                Text = ticket.content,
                FontSize = 12,
                Foreground = Color("#52525B"),
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 62,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 4, 0, 0),
                LineHeight = 17.5
            });
        }

        // Official admin reply box
        if (!string.IsNullOrWhiteSpace(ticket.adminNote)) {
            var replyGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            var replyBg = new Border {
                Background = Color("#F6FAF8"),
                BorderBrush = Color("#BEEAD3"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7)
            };
            var accent = new Border {
                Width = 3,
                Background = Color("#10B981"),
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(7, 0, 0, 7)
            };
            var replyStack = new StackPanel { Margin = new Thickness(12, 8, 11, 8) };
            replyStack.Children.Add(new TextBlock {
                Text = "处理进度 / 官方回复",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Color("#059669")
            });
            replyStack.Children.Add(new TextBlock {
                Text = ticket.adminNote,
                FontSize = 12,
                Foreground = Color("#1D1D1F"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 17.5,
                Margin = new Thickness(0, 3, 0, 0)
            });
            replyGrid.Children.Add(replyBg);
            replyGrid.Children.Add(accent);
            replyGrid.Children.Add(replyStack);
            stack.Children.Add(replyGrid);
        }

        // Bottom meta + actions
        var bottom = new DockPanel { Margin = new Thickness(0, 9, 0, 0), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (isSearchMode && !savedLocally && onSaveLocal != null) {
            var saveBtn = new Button {
                Content = "保存到本机",
                Style = (Style)Window.Resources["SoftGreenBtn"],
                Padding = new Thickness(8, 2.5, 8, 2.5),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 0)
            };
            saveBtn.Click += (s, e) => onSaveLocal();
            actions.Children.Add(saveBtn);
        }
        if (!string.IsNullOrEmpty(ticket.ticketNo)) {
            var copyBtn = new Button {
                Content = "复制单号",
                Style = (Style)Window.Resources["MiniBtn"],
                Padding = new Thickness(8, 2.5, 8, 2.5),
                FontSize = 11
            };
            copyBtn.Click += (s, e) => {
                try {
                    Clipboard.SetText(ticket.ticketNo);
                    copyBtn.Content = "已复制 ✓";
                } catch { }
            };
            actions.Children.Add(copyBtn);
        }
        DockPanel.SetDock(actions, Dock.Right);
        bottom.Children.Add(actions);

        var metaParts = new List<string>();
        metaParts.Add("提交于 " + FormatTicketTime(ticket.createdAt));
        if (!string.IsNullOrEmpty(ticket.contact)) metaParts.Add("联系方式：" + ticket.contact);
        if (!string.IsNullOrEmpty(ticket.resolvedAt)) metaParts.Add("解决于 " + FormatTicketTime(ticket.resolvedAt));
        bottom.Children.Add(new TextBlock {
            Text = string.Join("  ·  ", metaParts),
            FontSize = 11,
            Foreground = Color("#86868B"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 10, 0)
        });
        stack.Children.Add(bottom);

        return new Border {
            Background = Color("#FFFFFF"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 9),
            Child = stack
        };
    }

    static string FormatTicketTime(string iso) {
        if (string.IsNullOrWhiteSpace(iso)) return "—";
        DateTime dt;
        if (DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dt)) {
            return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        }
        return iso;
    }

    void OpenFeedbackDialog() {
        var dialog = BuildFeedbackSheet(0);
        dialog.ShowDialog();
    }

    TextBlock FieldLabel(string text) {
        return new TextBlock {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Color("#3A3A3C"),
            Margin = new Thickness(0, 0, 0, 5)
        };
    }

    Border BuildInputBox(string placeholderText, bool multiline, double height, out TextBox box) {
        var grid = new Grid();
        var placeholder = new TextBlock {
            Text = placeholderText,
            Foreground = Color("#8E8E93"),
            FontSize = 12.5,
            Margin = new Thickness(2, multiline ? 1 : 0, 2, 0),
            VerticalAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            IsHitTestVisible = false,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
        var input = new TextBox {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Color("#1D1D1F"),
            CaretBrush = Color("#059669"),
            SelectionBrush = Color("#A7F3D0"),
            FontSize = 12.5,
            Padding = new Thickness(0),
            FocusVisualStyle = null,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center
        };
        input.TextChanged += (s, e) => {
            placeholder.Visibility = string.IsNullOrEmpty(input.Text) ? Visibility.Visible : Visibility.Collapsed;
        };
        grid.Children.Add(placeholder);
        grid.Children.Add(input);
        box = input;

        var border = new Border {
            Background = Color("#FFFFFF"),
            BorderBrush = Color("#DFDFE4"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(11, multiline ? 8 : 6.5, 11, multiline ? 8 : 6.5),
            Margin = new Thickness(0, 0, 0, 12),
            Child = grid
        };
        if (multiline && height > 0) border.Height = height;

        border.MouseEnter += (s, e) => {
            if (!input.IsKeyboardFocused) border.BorderBrush = Color("#C7C7CC");
        };
        border.MouseLeave += (s, e) => {
            if (!input.IsKeyboardFocused) border.BorderBrush = Color("#DFDFE4");
        };
        input.GotKeyboardFocus += (s, e) => { border.BorderBrush = Color("#10B981"); };
        input.LostKeyboardFocus += (s, e) => {
            border.BorderBrush = border.IsMouseOver ? Color("#C7C7CC") : Color("#DFDFE4");
        };
        border.MouseLeftButtonDown += (s, e) => {
            if (!input.IsKeyboardFocused) input.Focus();
        };
        return border;
    }

    static string ReadOsDescription() {
        try {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")) {
                if (key != null) {
                    string name = Convert.ToString(key.GetValue("ProductName") ?? "Windows");
                    string ver = Convert.ToString(key.GetValue("DisplayVersion") ?? key.GetValue("ReleaseId") ?? "");
                    string build = Convert.ToString(key.GetValue("CurrentBuild") ?? "");
                    if (name.Contains("Windows 10")) {
                        int b;
                        if (int.TryParse(build, out b) && b >= 22000) name = name.Replace("Windows 10", "Windows 11");
                    }
                    return (name + " " + ver + (string.IsNullOrEmpty(build) ? "" : " (Build " + build + ")")).Trim();
                }
            }
        } catch { }
        return Environment.OSVersion.VersionString;
    }

    string CollectDiagnosticsSummary() {
        var sb = new StringBuilder();
        sb.AppendLine("AppVersion: " + FeedbackClient.AppVersion);
        sb.AppendLine("OS: " + ReadOsDescription() + " [" + (Environment.Is64BitOperatingSystem ? "x64" : "x86") + "]");
        sb.AppendLine("CLR: " + Environment.Version);
        sb.AppendLine("Admin: " + Program.IsAdministrator());
        try {
            var drive = new DriveInfo("C");
            sb.AppendLine("DriveC: Free " + Entry.Format(drive.AvailableFreeSpace) + " / Total " + Entry.Format(drive.TotalSize));
        } catch { }
        if (scan != null) {
            sb.AppendLine("ScanReady: " + ready + ", Method: " + (scan.ScanMethod ?? "unknown") +
                ", Files: " + scan.Count + ", Dirs: " + scan.Dirs.Count + ", Skipped: " + scan.Skipped);
        }
        string logTail = ReadRecentLogLines(35);
        if (!string.IsNullOrEmpty(logTail)) {
            sb.AppendLine("--- CleanC.log (recent) ---");
            sb.Append(logTail);
        }
        string result = sb.ToString();
        return result.Length > 12000 ? result.Substring(0, 12000) : result;
    }

    static string ReadRecentLogLines(int maxLines) {
        string[] candidates = {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CleanC.log"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CleanC", "CleanC.log")
        };
        foreach (string path in candidates) {
            try {
                if (!File.Exists(path)) continue;
                var lines = File.ReadAllLines(path, Encoding.UTF8);
                if (lines.Length == 0) continue;
                int skip = Math.Max(0, lines.Length - maxLines);
                return string.Join(Environment.NewLine, lines.Skip(skip));
            } catch { }
        }
        return "";
    }
}
}
