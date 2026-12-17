using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanC {
public partial class MainWindowController {
    List<Entry> postRows = new List<Entry>();
    UninstallContext lastUninstallContext;
    int removalExit;

    // Keep native snapshot IDs intact. Only retire rows from the live software list.
    readonly Dictionary<Entry, string> pendingRemovals = new Dictionary<Entry, string>();
    int removalCheck;

    void TrackRemoval(Entry app) {
        string marker = null;
        if (app.ViaSteam) {
            var common = Directory.GetParent(app.Path);
            uint id;
            if (common != null && common.Name.Equals("common", StringComparison.OrdinalIgnoreCase) &&
                common.Parent != null && common.Parent.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(app.Record.Arguments.Substring("steam://uninstall/".Length), out id)) {
                var manifest = Path.Combine(common.Parent.FullName, "appmanifest_" + id + ".acf");
                if (File.Exists(manifest)) marker = manifest;
            }
        }
        pendingRemovals[app] = marker;
    }

    static bool MarkerRemoved(string marker) {
        return marker != null && Missing(marker) && Directory.Exists(Path.GetDirectoryName(marker));
    }

    void RefreshProgramList(IEnumerable<Entry> removed) {
        bool changed = false;
        foreach (var app in removed) {
            pendingRemovals.Remove(app);
            changed |= scan.Pages[1].Remove(app);
        }
        if (!changed) return;
        navCounts[1].Text = scan.Pages[1].Count.ToString();
        navButtons[1].ToolTip = Titles[1] + "  ·  " + navCounts[1].Text + " 项\n" + PageTips[1];
        Drive();
        if (page == 1 && programMode == 0) Render(true);
    }

    // Settings and some launchers publish their uninstall result after returning.
    // Only query entries involved in an uninstall since the last snapshot.
    async void RecheckRemovals() {
        if (!ready || cleaning || pendingRemovals.Count == 0) return;
        var snapshot = scan;
        int request = ++removalCheck;
        Func<bool> current = () => ready && !cleaning && snapshot == scan && request == removalCheck;
        try {
            foreach (int delay in new[] { 0, 1000, 3000, 6000, 10000 }) {
                if (pendingRemovals.Count == 0) break;
                if (delay > 0) await Task.Delay(delay);
                if (!current()) break;
                var targets = pendingRemovals.ToArray();
                var removed = await Task.Run(() => targets.Where(pair =>
                    Scanner.Present(pair.Key) == false || MarkerRemoved(pair.Value)).Select(pair => pair.Key).ToList());
                if (!current()) break;
                RefreshProgramList(removed);
            }
        } catch (Exception ex) {
            Cleaner.WriteLog("更新已装软件列表失败 " + ex.Message);
        }
    }

    void StartRemoval(Entry x) {
        if (!ready || cleaning || !x.CanUninstall) return;
        var info = x.Record;
        var roots = scan.ProductRoots(x).Where(path => path.StartsWith(Scanner.Root, StringComparison.OrdinalIgnoreCase)).ToArray();
        var before = scan.ProductCaches(x);
        var lines = new List<SheetLine> {
            x.StoreReady
                ? new SheetLine("商店包  " + x.PackageId)
                : new SheetLine("卸载程序  " + info.FileName + " " + info.Arguments, info.FileName)
        };
        lines.Add(new SheetLine("安装位置  " + x.Path, x.Path));
        if (roots.Length > 0 || before.Count > 0) {
            lines.Add(new SheetLine("卸载完成后将自动深度扫描相关残留目录、快捷方式和注册表项"));
            lines.AddRange(roots.Select(p => new SheetLine(p, p)));
            lines.AddRange(before.Select(y => new SheetLine(y.Display + "   " + y.Path, y.Path)));
        }
        string note = (x.StoreReady ? "将移除当前用户的应用和本地应用数据。" : "将启动该软件自带的卸载程序，请先保存工作并备份重要资料。") +
            "\n检测到卸载完成后会自动检查残留。如果卸载已完成但窗口仍在等待，可点击「已卸载，检查残留」。";
        if (!ShowListDialog("卸载 " + x.Name, note, lines, true, x.StoreReady ? "确认卸载" : "打开原厂卸载程序")) return;
        x.CheckPaths = roots;
        TrackRemoval(x);
        lastUninstallContext = UninstallContext.Capture(scan, x);
        ReviewRemoval(x, true);
    }

    async void ReviewRemoval(Entry app, bool uninstall) {
        if (!ready || cleaning) return;
        var ctx = (lastReview == app && lastUninstallContext != null)
            ? lastUninstallContext
            : UninstallContext.Capture(scan, app);
        lastUninstallContext = ctx;

        if (!uninstall) {
            await ScanAndPromptLeftovers(app, ctx);
            RecheckRemovals();
            return;
        }

        cleaning = true;
        B("Clean").IsEnabled = false;

        var cts = new CancellationTokenSource();
        var waitState = new UninstallWaitState {
            Status = app.StoreReady
                ? "正在卸载商店应用，请稍候…"
                : "正在启动原厂卸载程序，请在弹出的卸载窗口中完成操作…"
        };
        var snapshot = scan;
        string marker = pendingRemovals[app];
        int exitCode = 0;
        Exception monitorError = null;
        var monitorTask = Task.Run(() => {
            try {
                exitCode = snapshot.Uninstall(app);
                while (!cts.IsCancellationRequested) {
                    bool? present = Scanner.Present(app);
                    if (present == false || MarkerRemoved(marker) || (present == null && exitCode == 0 &&
                        !string.IsNullOrEmpty(ctx.InstallPath) && Missing(ctx.InstallPath))) {
                        LeftoverScanner.WaitForInstallerSettle(ctx, s => waitState.Status = s, cts.Token);
                        return;
                    }
                    waitState.Status = "正在等待卸载完成，尚未检测到安装登记移除…";
                    if (cts.Token.WaitHandle.WaitOne(500)) return;
                }
            } catch (Exception ex) {
                monitorError = ex;
            } finally {
                waitState.AutoCompleted = true;
            }
        });

        try {
            BuildUninstallWaitDialog(app.Name, waitState).ShowDialog();
        } finally {
            cts.Cancel();
            // The native uninstaller may still be running after a manual choice.
            monitorTask.GetAwaiter().OnCompleted(() => cts.Dispose());
            cleaning = false;
            UpdateSelectionSummary();
        }

        bool automatic = waitState.ManualAction == ManualCloseUninstallAction.ContinueWaiting;
        if (automatic && monitorError != null) {
            RecheckRemovals();
            ShowInfoDialog("无法启动或检测卸载程序", monitorError.Message);
            return;
        }

        lastReview = app;
        reviewStatus = "";
        Show("After", true);
        removalExit = automatic ? exitCode : 0;
        if (waitState.ManualAction == ManualCloseUninstallAction.Abort) {
            reviewStatus = app.Name + " · 已停止等待。";
            UpdatePostReviewRows(app, null, new HashSet<string>());
            RecheckRemovals();
            return;
        }
        if (!automatic && marker == null && !app.StoreReady && !string.IsNullOrEmpty(ctx.InstallPath)) {
            // After explicit confirmation a stale registration can outlive the install directory.
            pendingRemovals[app] = ctx.InstallPath;
        }

        // Both completion paths converge here. A late monitor callback cannot start another scan.
        await ScanAndPromptLeftovers(app, ctx);
        RecheckRemovals();
    }

    void CollectRemovedCheckPaths(Entry app, List<IndexedFile> gone, HashSet<string> missingRoots) {
        var roots = app.CheckPaths ?? new string[0];
        foreach (string root in roots) {
            bool missing = Missing(root);
            if (missing) missingRoots.Add(root);
            if (scan.Dirs.ContainsKey(root)) {
                foreach (var file in scan.Index.Below(root)) {
                    if (missing || Missing(file.Full)) gone.Add(file);
                }
            }
        }
    }

    async Task ScanAndPromptLeftovers(Entry app, UninstallContext ctx) {
        if (!ready || cleaning) return;
        var progress = new BatchProgress { Path = "正在深度扫描残留文件、快捷方式和注册表…" };
        System.Windows.Threading.DispatcherTimer pulse;
        var dialog = ProgressSheet("正在扫描残留 · " + app.Name, progress, 0, out pulse);
        cleaning = true;
        B("Clean").IsEnabled = false;
        LeftoverScanResult leftovers = null;
        var gone = new List<IndexedFile>();
        var missingRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool? present = null;
        string marker;
        pendingRemovals.TryGetValue(app, out marker);
        try {
            bool removed = await Task.Run(() => {
                present = Scanner.Present(app);
                return present == false || MarkerRemoved(marker) ||
                    (present == null && removalExit == 0 && !string.IsNullOrEmpty(ctx.InstallPath) &&
                     Missing(ctx.InstallPath) && Directory.Exists(Path.GetPathRoot(ctx.InstallPath)));
            });
            if (removed) RefreshProgramList(new[] { app });
            await Task.Run(() => {
                CollectRemovedCheckPaths(app, gone, missingRoots);
                leftovers = LeftoverScanner.Scan(ctx, p => progress.Path = p);
            });
        } catch (Exception ex) {
            ShowInfoDialog("残留扫描失败", ex.Message);
            return;
        } finally {
            EndProgress(pulse);
            dialog.Close();
            cleaning = false;
            UpdateSelectionSummary();
        }
        if (gone.Count > 0) RefreshAffected(gone);
        UpdatePostReviewRows(app, present, missingRoots);
        await PromptAndCleanLeftovers(app, ctx, leftovers, present != false);
    }

    async Task PromptAndCleanLeftovers(Entry app, UninstallContext ctx, LeftoverScanResult leftovers, bool unverified) {
        if (leftovers == null || !leftovers.HasLeftovers) {
            reviewStatus = app.Name + " · 未发现残留痕迹。";
            ShowInfoDialog("检查完成 · 未发现残留",
                "未在常见目录、快捷方式或注册表中发现 " + app.Name + " 的残留痕迹。");
            return;
        }

        bool confirmed = ShowLeftoverDialog(leftovers, unverified);
        if (!confirmed) {
            reviewStatus = app.Name + " · 已放弃清理 " + leftovers.TotalTopCount + " 处残留（点击「卸载复查」可重新扫描清理）。";
            return;
        }

        var progress = new BatchProgress { Path = "正在删除所选残留文件和注册表项…" };
        System.Windows.Threading.DispatcherTimer pulse;
        var dialog = ProgressSheet("正在清理残留 · " + app.Name, progress, 0, out pulse);
        cleaning = true;
        B("Clean").IsEnabled = false;
        LeftoverCleanResult cleanResult = null;
        var removedIndexed = new List<IndexedFile>();
        var watch = Stopwatch.StartNew();
        try {
            await Task.Run(() => {
                cleanResult = LeftoverScanner.DeleteSelected(leftovers, p => progress.Path = p);
                if (cleanResult.DeletedFilePaths.Count > 0) {
                    progress.Checking = true;
                    progress.Path = "正在更新空间统计…";
                    var deletedSet = new HashSet<string>(cleanResult.DeletedFilePaths, StringComparer.OrdinalIgnoreCase);
                    var seenIds = new HashSet<int>();
                    foreach (var dirPath in CollectDeletedDirs(leftovers, cleanResult.DeletedFilePaths)) {
                        if (!dirPath.StartsWith(Scanner.Root, StringComparison.OrdinalIgnoreCase)) continue;
                        if (scan.Dirs.ContainsKey(dirPath)) {
                            foreach (var file in scan.Index.Below(dirPath)) {
                                if (!file.Removed && deletedSet.Contains(file.Full) && seenIds.Add(file.Id)) {
                                    removedIndexed.Add(file);
                                }
                            }
                        } else {
                            foreach (var file in scan.Index.FilesIn(dirPath)) {
                                if (!file.Removed && deletedSet.Contains(file.Full) && seenIds.Add(file.Id)) {
                                    removedIndexed.Add(file);
                                }
                            }
                        }
                    }
                }
            });
            Cleaner.WriteLog(string.Format(
                "卸载残留清理完成（{0}）：删除 {1} 个文件、{2} 个目录（{3}）、{4} 项注册表，跳过 {5} 项，耗时 {6} ms",
                app.Name, cleanResult.DeletedFiles, cleanResult.DeletedDirectories,
                Entry.Format(cleanResult.DeletedBytes), cleanResult.TotalRegistryDeleted,
                cleanResult.Failures.Count, watch.ElapsedMilliseconds));
        } catch (Exception ex) {
            ShowInfoDialog("残留清理中断", ex.Message);
            return;
        } finally {
            EndProgress(pulse);
            dialog.Close();
            cleaning = false;
            if (removedIndexed.Count > 0) RefreshAffected(removedIndexed);
            else Drive();
            UpdateSelectionSummary();
        }

        reviewStatus = app.Name + " · 已清理残留 " + cleanResult.DeletedFiles + " 个文件、" +
            cleanResult.DeletedDirectories + " 个目录（" + Entry.Format(cleanResult.DeletedBytes) + "）及 " +
            cleanResult.TotalRegistryDeleted + " 项注册表。";
        UpdatePostReviewRows(app, false, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        ShowLeftoverCleanSummary(app.Name, cleanResult);
    }

    static HashSet<string> CollectDeletedDirs(LeftoverScanResult leftovers, List<string> deletedFiles) {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (leftovers.FileSystemCategory != null) {
            foreach (var node in leftovers.FileSystemCategory.Children) {
                if (node.IsChecked == false) continue;
                if (node.Kind == LeftoverKind.Directory && !string.IsNullOrEmpty(node.Path)) {
                    dirs.Add(node.Path);
                } else if (node.Kind == LeftoverKind.File && !string.IsNullOrEmpty(node.Path)) {
                    string parent = Path.GetDirectoryName(node.Path);
                    if (!string.IsNullOrEmpty(parent)) dirs.Add(parent);
                }
            }
        }
        foreach (var f in deletedFiles) {
            string parent = Path.GetDirectoryName(f);
            if (!string.IsNullOrEmpty(parent)) dirs.Add(parent);
        }
        return dirs;
    }

    void UpdatePostReviewRows(Entry app, bool? present, HashSet<string> missingRoots) {
        string status = present == true
            ? "卸载登记仍在，尚未确认卸载成功。"
            : present == false
                ? "原安装登记已移除。"
                : "无法确认卸载状态。";
        if (removalExit != 0) status += " 返回码 " + removalExit + "。";
        var related = scan.ReviewFor(app).Where(e => !missingRoots.Contains(e.Path) && !Missing(e.Path)).ToList();
        var caches = scan.ProductCaches(app);
        postRows = caches.Concat(related.Where(e => !caches.Any(c => c.Path == e.Path))).ToList();
        if (string.IsNullOrEmpty(reviewStatus)) reviewStatus = app.Name + " · " + status;
    }
}
}
