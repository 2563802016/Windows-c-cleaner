using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfPath = System.Windows.Shapes.Path;

namespace CleanC {
public sealed class VersionCheckInfo {
    public bool HasUpdate { get; set; }
    public bool ForceUpdate { get; set; }
    public string CurrentVersion { get; set; }
    public string LatestVersion { get; set; }
    public string ReleaseNotes { get; set; }
    public string FileName { get; set; }
    public long FileSize { get; set; }
    public string Sha256 { get; set; }
    public string DownloadUrl { get; set; }
    public string PublishedAt { get; set; }
}

public sealed class StagedUpdate {
    public string Version { get; set; }
    public string ReleaseNotes { get; set; }
    public string StagedDir { get; set; }
    public string ExecutableName { get; set; }
}

public sealed class JustUpdatedInfo {
    public string Version { get; set; }
    public string ReleaseNotes { get; set; }
}

public static class UpdateClient {
    static readonly HttpClient Http = CreateHttpClient();

    static HttpClient CreateHttpClient() {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        return new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    }

    public static string UpdatesRootDir() {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CleanC",
            "Updates"
        );
    }

    public static async Task<VersionCheckInfo> CheckAsync(string apiBase, string currentVersion, CancellationToken token = default(CancellationToken)) {
        string baseUrl = string.IsNullOrWhiteSpace(apiBase) ? AppInfo.ResolveApiBase() : apiBase.Trim().TrimEnd('/');
        string url = baseUrl + "/app/version/check?currentVersion=" + Uri.EscapeDataString(currentVersion ?? AppInfo.Version);
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token)) {
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            using (var resp = await Http.GetAsync(url, cts.Token)) {
                string body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode) {
                    throw new IOException("检查更新失败（HTTP " + (int)resp.StatusCode + "）");
                }
                var map = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                if (map == null) throw new InvalidDataException("服务器返回的版本信息无效");
                return new VersionCheckInfo {
                    HasUpdate = ReadBool(map, "hasUpdate"),
                    ForceUpdate = ReadBool(map, "forceUpdate"),
                    CurrentVersion = ReadString(map, "currentVersion"),
                    LatestVersion = ReadString(map, "latestVersion"),
                    ReleaseNotes = ReadString(map, "releaseNotes"),
                    FileName = ReadString(map, "fileName"),
                    FileSize = ReadLong(map, "fileSize"),
                    Sha256 = ReadString(map, "sha256"),
                    DownloadUrl = ReadString(map, "downloadUrl"),
                    PublishedAt = ReadString(map, "publishedAt")
                };
            }
        }
    }

    public static async Task<StagedUpdate> DownloadAndStageAsync(
        string apiBase,
        VersionCheckInfo info,
        Action<long, long, double> onProgress,
        CancellationToken token
    ) {
        if (info == null || string.IsNullOrWhiteSpace(info.DownloadUrl)) {
            throw new InvalidOperationException("缺少更新包下载地址");
        }
        string url = AppInfo.ResolveApiUrl(apiBase, info.DownloadUrl);
        string workDir = Path.Combine(UpdatesRootDir(), "v" + info.LatestVersion + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string stagedDir = Path.Combine(workDir, "staged");
        string partPath = Path.Combine(workDir, "package.part");
        Directory.CreateDirectory(stagedDir);

        try {
            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)) {
                if (!resp.IsSuccessStatusCode) {
                    throw new IOException("下载更新包失败（HTTP " + (int)resp.StatusCode + "）");
                }
                long total = resp.Content.Headers.ContentLength ?? info.FileSize;
                long received = 0;
                var watch = Stopwatch.StartNew();
                long lastReportMs = -100;

                using (var src = await resp.Content.ReadAsStreamAsync())
                using (var dst = File.Create(partPath)) {
                    byte[] buffer = new byte[65536];
                    int read;
                    while ((read = await src.ReadAsync(buffer, 0, buffer.Length, token)) > 0) {
                        await dst.WriteAsync(buffer, 0, read, token);
                        received += read;
                        long elapsed = watch.ElapsedMilliseconds;
                        if (onProgress != null && elapsed - lastReportMs >= 80) {
                            lastReportMs = elapsed;
                            double speed = elapsed > 0 ? (received * 1000.0 / elapsed) : 0;
                            onProgress(received, total, speed);
                        }
                    }
                    if (onProgress != null) {
                        double speed = watch.ElapsedMilliseconds > 0 ? (received * 1000.0 / watch.ElapsedMilliseconds) : 0;
                        onProgress(received, total > 0 ? total : received, speed);
                    }
                }
            }

            string actualSha = ComputeSha256(partPath);
            if (!string.IsNullOrWhiteSpace(info.Sha256) &&
                !string.Equals(actualSha, info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidDataException("更新包 SHA-256 校验未通过，请重新下载。");
            }

            byte[] magic = new byte[2];
            using (var fs = File.OpenRead(partPath)) {
                if (fs.Read(magic, 0, 2) < 2) {
                    throw new InvalidDataException("下载的更新包内容为空或已损坏。");
                }
            }

            bool isZip = (magic[0] == 'P' && magic[1] == 'K') ||
                (info.FileName ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

            if (isZip) {
                string extractDir = Path.Combine(workDir, "extracted");
                Directory.CreateDirectory(extractDir);
                ZipFile.ExtractToDirectory(partPath, extractDir);
                string exeHit = Directory.EnumerateFiles(extractDir, "CleanC.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (string.IsNullOrEmpty(exeHit)) {
                    exeHit = Directory.EnumerateFiles(extractDir, "*.exe", SearchOption.AllDirectories).FirstOrDefault();
                }
                if (string.IsNullOrEmpty(exeHit)) {
                    throw new InvalidDataException("更新压缩包内未找到可执行程序 CleanC.exe。");
                }
                string sourceRoot = Path.GetDirectoryName(exeHit);
                CopyDirectory(sourceRoot, stagedDir);
                File.Delete(partPath);
                try { Directory.Delete(extractDir, true); } catch { }
                return new StagedUpdate {
                    Version = info.LatestVersion,
                    ReleaseNotes = info.ReleaseNotes ?? "",
                    StagedDir = stagedDir,
                    ExecutableName = Path.GetFileName(exeHit)
                };
            }

            if (magic[0] != 'M' || magic[1] != 'Z') {
                throw new InvalidDataException("下载的文件不是有效的 Windows 程序。");
            }
            string stagedExe = Path.Combine(stagedDir, "CleanC.exe");
            File.Move(partPath, stagedExe);
            return new StagedUpdate {
                Version = info.LatestVersion,
                ReleaseNotes = info.ReleaseNotes ?? "",
                StagedDir = stagedDir,
                ExecutableName = "CleanC.exe"
            };
        } catch {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
            throw;
        }
    }

    public static void LaunchSelfUpdateAndExit(StagedUpdate staged, string targetExePath, int currentPid) {
        if (staged == null || string.IsNullOrWhiteSpace(staged.StagedDir) || !Directory.Exists(staged.StagedDir)) {
            throw new InvalidOperationException("更新包暂存目录不存在");
        }
        string targetDir = Path.GetDirectoryName(targetExePath);
        EnsureWritableDirectory(targetDir);

        string updatesRoot = UpdatesRootDir();
        Directory.CreateDirectory(updatesRoot);

        string markerPath = Path.Combine(updatesRoot, "just-updated.txt");
        File.WriteAllText(markerPath, (staged.Version ?? "") + "\n" + (staged.ReleaseNotes ?? ""), new UTF8Encoding(true));

        string scriptPath = Path.Combine(updatesRoot, "apply-update.ps1");
        string workParent = Path.GetDirectoryName(staged.StagedDir);
        string script = BuildUpdateScript(
            currentPid,
            staged.StagedDir,
            staged.ExecutableName,
            targetExePath,
            targetDir,
            workParent
        );
        File.WriteAllText(scriptPath, script, new UTF8Encoding(true));

        var psi = new ProcessStartInfo {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + scriptPath + "\"",
            WorkingDirectory = updatesRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        Process.Start(psi);
    }

    public static JustUpdatedInfo CompletePostUpdateCleanup(string currentExePath) {
        try {
            string bak = currentExePath + ".bak";
            if (File.Exists(bak)) File.Delete(bak);
        } catch { }

        JustUpdatedInfo info = null;
        string root = UpdatesRootDir();
        try {
            string marker = Path.Combine(root, "just-updated.txt");
            if (File.Exists(marker)) {
                string raw = File.ReadAllText(marker, Encoding.UTF8);
                File.Delete(marker);
                int nl = raw.IndexOf('\n');
                string ver = (nl >= 0 ? raw.Substring(0, nl) : raw).Trim();
                string notes = nl >= 0 ? raw.Substring(nl + 1).Trim() : "";
                if (!string.IsNullOrEmpty(ver)) {
                    info = new JustUpdatedInfo { Version = ver, ReleaseNotes = notes };
                }
            }
        } catch { }

        try {
            if (Directory.Exists(root)) {
                foreach (string dir in Directory.GetDirectories(root)) {
                    try { Directory.Delete(dir, true); } catch { }
                }
                string script = Path.Combine(root, "apply-update.ps1");
                if (File.Exists(script)) File.Delete(script);
            }
        } catch { }

        return info;
    }

    static string BuildUpdateScript(
        int oldPid,
        string stagedDir,
        string stagedExeName,
        string targetExe,
        string targetDir,
        string workParent
    ) {
        return string.Join(Environment.NewLine, new[] {
            "$ErrorActionPreference = 'Stop'",
            "$OldPid = " + oldPid,
            "$StagedDir = " + PsQuote(stagedDir),
            "$StagedExeName = " + PsQuote(stagedExeName),
            "$TargetExe = " + PsQuote(targetExe),
            "$TargetDir = " + PsQuote(targetDir),
            "$WorkParent = " + PsQuote(workParent),
            "$BackupExe = $TargetExe + '.bak'",
            "try { Wait-Process -Id $OldPid -Timeout 20 -ErrorAction SilentlyContinue } catch {}",
            "$replaced = $false",
            "for ($i = 0; $i -lt 30; $i++) {",
            "  try {",
            "    if (Test-Path -LiteralPath $BackupExe) { Remove-Item -LiteralPath $BackupExe -Force -ErrorAction SilentlyContinue }",
            "    if (Test-Path -LiteralPath $TargetExe) { Move-Item -LiteralPath $TargetExe -Destination $BackupExe -Force }",
            "    $newExe = Join-Path $StagedDir $StagedExeName",
            "    Copy-Item -LiteralPath $newExe -Destination $TargetExe -Force",
            "    Get-ChildItem -LiteralPath $StagedDir -Force | Where-Object { $_.Name -ne $StagedExeName } | ForEach-Object {",
            "      $dest = Join-Path $TargetDir $_.Name",
            "      Copy-Item -LiteralPath $_.FullName -Destination $dest -Recurse -Force",
            "    }",
            "    $replaced = $true",
            "    break",
            "  } catch {",
            "    if (-not (Test-Path -LiteralPath $TargetExe) -and (Test-Path -LiteralPath $BackupExe)) {",
            "      try { Move-Item -LiteralPath $BackupExe -Destination $TargetExe -Force } catch {}",
            "    }",
            "    Start-Sleep -Milliseconds 200",
            "  }",
            "}",
            "if ($replaced) {",
            "  Start-Process -FilePath $TargetExe -WorkingDirectory $TargetDir",
            "  try { if (Test-Path -LiteralPath $WorkParent) { Remove-Item -LiteralPath $WorkParent -Recurse -Force -ErrorAction SilentlyContinue } } catch {}",
            "}",
            "try { Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue } catch {}"
        });
    }

    static string PsQuote(string s) {
        return "'" + (s ?? "").Replace("'", "''") + "'";
    }

    static void EnsureWritableDirectory(string dir) {
        string probe = Path.Combine(dir, ".cleanc-update-probe-" + Guid.NewGuid().ToString("N"));
        try {
            using (File.Create(probe)) { }
        } catch (Exception ex) {
            throw new IOException("当前程序所在目录不可写，无法执行局内替换更新（" + dir + "）：" + ex.Message);
        } finally {
            try { if (File.Exists(probe)) File.Delete(probe); } catch { }
        }
    }

    static void CopyDirectory(string sourceDir, string destDir) {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir)) {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
        }
        foreach (string sub in Directory.GetDirectories(sourceDir)) {
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
        }
    }

    static string ComputeSha256(string filePath) {
        using (var sha = SHA256.Create())
        using (var fs = File.OpenRead(filePath)) {
            byte[] hash = sha.ComputeHash(fs);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
    }

    static string ReadString(Dictionary<string, object> map, string key) {
        object val;
        return map.TryGetValue(key, out val) && val != null ? val.ToString() : "";
    }

    static bool ReadBool(Dictionary<string, object> map, string key) {
        object val;
        if (!map.TryGetValue(key, out val) || val == null) return false;
        if (val is bool) return (bool)val;
        bool parsed;
        return bool.TryParse(val.ToString(), out parsed) && parsed;
    }

    static long ReadLong(Dictionary<string, object> map, string key) {
        object val;
        if (!map.TryGetValue(key, out val) || val == null) return 0;
        long parsed;
        return long.TryParse(val.ToString(), out parsed) ? parsed : 0;
    }
}

public partial class MainWindowController {
    VersionCheckInfo latestUpdateInfo;

    async void CheckUpdatesOnStartup() {
        try {
            string currentExe = Process.GetCurrentProcess().MainModule.FileName;
            var upgraded = UpdateClient.CompletePostUpdateCleanup(currentExe);
            if (upgraded != null) {
                Cleaner.WriteLog("已完成局内更新，当前版本 v" + AppInfo.Version + "（目标记录 v" + upgraded.Version + "）");
                string msg = "CleanC 已完成局内更新，当前运行版本：v" + AppInfo.Version;
                if (!string.IsNullOrWhiteSpace(upgraded.ReleaseNotes)) {
                    msg += "\n\n本次更新内容：\n" + upgraded.ReleaseNotes;
                }
                ShowInfoDialog("版本更新完成", msg);
            }
        } catch { }

        try {
            await Task.Delay(1200);
            var info = await UpdateClient.CheckAsync(AppInfo.ResolveApiBase(), AppInfo.Version);
            latestUpdateInfo = info;
            ApplySidebarUpdateIndicator(info);
            if (info.HasUpdate && info.ForceUpdate) {
                Cleaner.WriteLog("检测到强制更新版本 v" + info.LatestVersion);
                OpenUpdateDialog(info);
            }
        } catch (Exception ex) {
            Cleaner.WriteLog("自动检查更新跳过: " + ex.GetBaseException().Message);
        }
    }

    void ApplySidebarUpdateIndicator(VersionCheckInfo info) {
        var badge = Find<Border>("UpdateBadge");
        var badgeText = Find<TextBlock>("UpdateBadgeText");
        var label = Find<TextBlock>("UpdateBtnLabel");
        if (badge == null || badgeText == null || label == null) return;
        badge.ToolTip="当前使用 v"+AppInfo.Version+(info!=null&&info.HasUpdate?"，可更新到 v"+info.LatestVersion:"。");

        if (info != null && info.HasUpdate) {
            badge.Visibility = Visibility.Visible;
            badge.Background = Color(info.ForceUpdate ? "#FFECEB" : "#E8F8F0");
            badgeText.Foreground = Color(info.ForceUpdate ? "#D70015" : "#059669");
            badgeText.Text = "新版本 v" + info.LatestVersion;
            label.Text = info.ForceUpdate ? "必须更新" : "检查更新";
        } else {
            badge.Visibility = Visibility.Visible;
            badge.Background = Color("#EFEFF4");
            badgeText.Foreground = Color("#6E6E73");
            badgeText.Text = "v" + AppInfo.Version;
            label.Text = "检查更新";
        }
    }

    void OpenUpdateDialog(VersionCheckInfo preloaded = null) {
        var dialog = CreateSheet("版本更新 · 局内升级", 528, 0, false);
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };

        // Header
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = true };
        var badge = new Border {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(10),
            Background = Color("#E8F8F0"),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new WpfPath {
                Width = 17,
                Height = 17,
                Stretch = Stretch.Uniform,
                Data = Icons.UpdateArrow,
                Stroke = Color("#059669"),
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        DockPanel.SetDock(badge, Dock.Left);
        header.Children.Add(badge);

        var statusPillText = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Color("#047857") };
        var statusPill = new Border {
            Background = Color("#E8F8F0"),
            BorderBrush = Color("#BEEAD3"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 3, 9, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = statusPillText
        };
        DockPanel.SetDock(statusPill, Dock.Right);
        header.Children.Add(statusPill);

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleMain = new TextBlock { Text = "CleanC 局内版本更新", FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = Color("#1D1D1F") };
        var titleSub = new TextBlock { Text = "当前版本 v" + AppInfo.Version + " · 无需安装包，软件内直接下载并更新", FontSize = 11.5, Foreground = Color("#86868B"), Margin = new Thickness(0, 2, 0, 0) };
        titles.Children.Add(titleMain);
        titles.Children.Add(titleSub);
        header.Children.Add(titles);
        root.Children.Add(header);

        // Version Comparison Card
        var metaCard = new Border {
            Background = Color("#F5F5F7"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var metaGrid = new Grid();
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition());
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition());
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition());

        var col0 = new StackPanel{ToolTip="这台电脑正在使用的 CleanC 版本。"};
        col0.Children.Add(new TextBlock { Text = "当前版本", FontSize = 11, Foreground = Color("#86868B") });
        col0.Children.Add(new TextBlock { Text = "v" + AppInfo.Version, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Color("#1D1D1F"), Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(col0, 0);

        var col1 = new StackPanel{ToolTip="上次检查时可下载的最新版本。"};
        col1.Children.Add(new TextBlock { Text = "线上版本", FontSize = 11, Foreground = Color("#86868B") });
        var latestTxt = new TextBlock { Text = "检查中…", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Color("#059669"), Margin = new Thickness(0, 2, 0, 0) };
        col1.Children.Add(latestTxt);
        Grid.SetColumn(col1, 1);

        var col2 = new StackPanel{ToolTip="升级到新版需要下载的文件大小。"};
        col2.Children.Add(new TextBlock { Text = "更新包大小", FontSize = 11, Foreground = Color("#86868B") });
        var sizeTxt = new TextBlock { Text = "—", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Color("#1D1D1F"), Margin = new Thickness(0, 2, 0, 0) };
        col2.Children.Add(sizeTxt);
        Grid.SetColumn(col2, 2);

        metaGrid.Children.Add(col0);
        metaGrid.Children.Add(col1);
        metaGrid.Children.Add(col2);
        metaCard.Child = metaGrid;
        root.Children.Add(metaCard);

        // Release notes box
        root.Children.Add(FieldLabel("更新内容"));
        var notesBox = new TextBlock {
            Text = "正在向服务器获取最新版本说明…",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            LineHeight = 19,
            Foreground = Color("#1D1D1F")
        };
        var notesCard = new Border {
            Background = Color("#FFFFFF"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(13, 11, 13, 11),
            Margin = new Thickness(0, 0, 0, 12),
            MaxHeight = 180,
            Child = new ScrollViewer { Content = notesBox, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        root.Children.Add(notesCard);

        // Progress box (shown during in-app download & verify)
        var progressPanel = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 12) };
        var progressHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var progressLabel = new TextBlock { Text = "准备下载更新包…", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Color("#1D1D1F") };
        var progressPct = new TextBlock { Text = "0%", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Color("#059669"), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(progressPct, Dock.Right);
        progressHeader.Children.Add(progressPct);
        progressHeader.Children.Add(progressLabel);
        var progressBar = new ProgressBar {
            ToolTip="显示更新包下载进度，下载完成后会先校验文件。",
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Height = 7,
            BorderThickness = new Thickness(0),
            Background = Color("#E6F6EE"),
            Foreground = Color("#059669")
        };
        progressPanel.Children.Add(progressHeader);
        progressPanel.Children.Add(progressBar);
        root.Children.Add(progressPanel);

        // Error banner
        var errorBorder = new Border {
            Visibility = Visibility.Collapsed,
            Background = Color("#FFECEB"),
            BorderBrush = Color("#FECACA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var errorText = new TextBlock {
            Foreground = Color("#D70015"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17
        };
        errorBorder.Child = errorText;
        root.Children.Add(errorBorder);

        // Footer actions
        var footer = new DockPanel { LastChildFill = false };
        var recheckBtn = new Button {
            ToolTip = "重新查询有没有新版本。",
            Content = "重新检查",
            Style = (Style)Window.Resources["MiniBtn"],
            Height = 32,
            Padding = new Thickness(13, 0, 13, 0)
        };
        DockPanel.SetDock(recheckBtn, Dock.Left);
        footer.Children.Add(recheckBtn);

        var updateBtn = new Button {
            ToolTip = "下载新版 CleanC，完成后会关闭当前程序并更新。",
            Content = "局内下载并更新",
            Style = (Style)Window.Resources["PrimaryBtn"],
            Height = 32,
            Padding = new Thickness(18, 0, 18, 0),
            Margin = new Thickness(10, 0, 0, 0),
            IsEnabled = false
        };
        var closeBtn = new Button {
            Content = "关闭",
            Style = (Style)Window.Resources["SoftSlateBtn"],
            IsCancel = true,
            Height = 32,
            Padding = new Thickness(16, 0, 16, 0)
        };
        DockPanel.SetDock(updateBtn, Dock.Right);
        DockPanel.SetDock(closeBtn, Dock.Right);
        footer.Children.Add(updateBtn);
        footer.Children.Add(closeBtn);
        root.Children.Add(footer);

        VersionCheckInfo activeInfo = preloaded ?? latestUpdateInfo;
        CancellationTokenSource downloadCts = null;
        bool downloading = false;

        Action<VersionCheckInfo> renderInfo = info => {
            activeInfo = info;
            latestUpdateInfo = info;
            ApplySidebarUpdateIndicator(info);
            if (info == null) return;

            if (info.HasUpdate) {
                statusPill.Background = Color(info.ForceUpdate ? "#FFECEB" : "#E8F8F0");
                statusPill.BorderBrush = Color(info.ForceUpdate ? "#FECACA" : "#BEEAD3");
                statusPillText.Foreground = Color(info.ForceUpdate ? "#D70015" : "#047857");
                statusPillText.Text = info.ForceUpdate ? "重要更新" : "有新版本";
                latestTxt.Text = "v" + info.LatestVersion;
                latestTxt.Foreground = Color("#059669");
                sizeTxt.Text = info.FileSize > 0 ? Entry.Format(info.FileSize) : "—";
                notesBox.Text = string.IsNullOrWhiteSpace(info.ReleaseNotes) ? "常规性能优化与体验改进。" : info.ReleaseNotes;
                updateBtn.IsEnabled = true;
                updateBtn.Visibility = Visibility.Visible;
                closeBtn.Content = "暂不更新";
            } else {
                statusPill.Background = Color("#E8F8F0");
                statusPill.BorderBrush = Color("#BEEAD3");
                statusPillText.Foreground = Color("#047857");
                statusPillText.Text = "已是最新";
                latestTxt.Text = string.IsNullOrWhiteSpace(info.LatestVersion) ? ("v" + AppInfo.Version) : ("v" + info.LatestVersion);
                latestTxt.Foreground = Color("#1D1D1F");
                sizeTxt.Text = "—";
                notesBox.Text = "当前使用的 CleanC v" + AppInfo.Version + " 已是最新版本，无需更新。";
                updateBtn.IsEnabled = false;
                updateBtn.Visibility = Visibility.Collapsed;
                closeBtn.Content = "完成";
            }
        };

        Func<Task> runCheck = async () => {
            errorBorder.Visibility = Visibility.Collapsed;
            recheckBtn.IsEnabled = false;
            updateBtn.IsEnabled = false;
            statusPillText.Text = "检查中…";
            latestTxt.Text = "检查中…";
            try {
                var fetched = await UpdateClient.CheckAsync(AppInfo.ResolveApiBase(), AppInfo.Version);
                renderInfo(fetched);
            } catch (Exception ex) {
                statusPill.Background = Color("#FFF6E5");
                statusPill.BorderBrush = Color("#F4D9AE");
                statusPillText.Foreground = Color("#B45309");
                statusPillText.Text = "检查失败";
                latestTxt.Text = "—";
                notesBox.Text = "暂时无法获取服务器版本信息，请确认网络连接或后台服务已启动。";
                errorText.Text = ex.GetBaseException().Message;
                errorBorder.Visibility = Visibility.Visible;
            } finally {
                recheckBtn.IsEnabled = !downloading;
            }
        };

        recheckBtn.Click += async (s, e) => { await runCheck(); };

        dialog.Closing += (s, e) => {
            if (downloadCts != null) {
                try { downloadCts.Cancel(); } catch { }
            }
        };

        updateBtn.Click += async (s, e) => {
            if (activeInfo == null || !activeInfo.HasUpdate || downloading) return;
            if (cleaning) {
                errorText.Text = "当前正在执行文件清理或卸载复查，请等待完成后再执行局内更新。";
                errorBorder.Visibility = Visibility.Visible;
                return;
            }

            errorBorder.Visibility = Visibility.Collapsed;
            downloading = true;
            downloadCts = new CancellationTokenSource();
            recheckBtn.IsEnabled = false;
            updateBtn.IsEnabled = false;
            updateBtn.Content = "下载中…";
            closeBtn.Content = "取消下载";
            progressPanel.Visibility = Visibility.Visible;
            progressBar.IsIndeterminate = activeInfo.FileSize <= 0;
            progressBar.Value = 0;
            progressPct.Text = "0%";
            progressLabel.Text = "正在从服务器下载 v" + activeInfo.LatestVersion + "…";

            try {
                var staged = await UpdateClient.DownloadAndStageAsync(
                    AppInfo.ResolveApiBase(),
                    activeInfo,
                    (received, total, speed) => {
                        Window.Dispatcher.BeginInvoke(new Action(() => {
                            if (total > 0) {
                                progressBar.IsIndeterminate = false;
                                double pct = Math.Min(100, received * 100.0 / total);
                                progressBar.Value = pct;
                                progressPct.Text = Math.Round(pct) + "%";
                                progressLabel.Text = "已下载 " + Entry.Format(received) + " / " + Entry.Format(total) +
                                    (speed > 0 ? "  ·  " + Entry.Format((long)speed) + "/s" : "");
                            } else {
                                progressBar.IsIndeterminate = true;
                                progressPct.Text = Entry.Format(received);
                                progressLabel.Text = "正在下载更新包…";
                            }
                        }));
                    },
                    downloadCts.Token
                );

                progressBar.IsIndeterminate = false;
                progressBar.Value = 100;
                progressPct.Text = "100%";
                progressLabel.Text = "SHA-256 校验通过，正在准备替换主程序并重启…";
                updateBtn.Content = "正在更新…";

                if (stop != null) stop.Cancel();
                string currentExe = Process.GetCurrentProcess().MainModule.FileName;
                int pid = Process.GetCurrentProcess().Id;
                Cleaner.WriteLog("准备执行局内更新至 v" + staged.Version);
                UpdateClient.LaunchSelfUpdateAndExit(staged, currentExe, pid);

                await Task.Delay(350);
                dialog.Close();
                Application.Current.Shutdown();
            } catch (OperationCanceledException) {
                progressPanel.Visibility = Visibility.Collapsed;
                errorText.Text = "已取消本次局内下载。";
                errorBorder.Visibility = Visibility.Visible;
            } catch (Exception ex) {
                progressPanel.Visibility = Visibility.Collapsed;
                Cleaner.WriteLog("局内更新失败: " + ex.GetBaseException().Message);
                errorText.Text = ex.GetBaseException().Message;
                errorBorder.Visibility = Visibility.Visible;
            } finally {
                downloading = false;
                if (downloadCts != null) { downloadCts.Dispose(); downloadCts = null; }
                recheckBtn.IsEnabled = true;
                updateBtn.IsEnabled = activeInfo != null && activeInfo.HasUpdate;
                updateBtn.Content = "局内下载并更新";
                closeBtn.Content = activeInfo != null && activeInfo.HasUpdate ? "暂不更新" : "关闭";
            }
        };

        SetSheetContent(dialog, "版本更新", root);
        dialog.Loaded += async (s, e) => {
            if (activeInfo != null) {
                renderInfo(activeInfo);
            } else {
                await runCheck();
            }
        };
        dialog.ShowDialog();
    }
}
}
