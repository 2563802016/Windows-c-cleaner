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
            "\n卸载完成前会一直等待；检测到卸载完成后，CleanC 会自动弹窗扫描残留文件和注册表项，默认勾选供你一键删除或放弃。";
        if (!ShowListDialog("卸载 " + x.Name, note, lines, true, x.StoreReady ? "确认卸载" : "打开原厂卸载程序")) return;
        x.CheckPaths = roots;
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
        var gone = new List<IndexedFile>();
        var missingRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool? present = null;
        bool detectedCompleted = false;
        bool scanFinished = false;
        Exception launchError = null;
        LeftoverScanResult leftovers = null;

        var monitorTask = Task.Run(() => {
            try {
                removalExit = scan.Uninstall(app);
            } catch (Exception ex) {
                launchError = ex;
                waitState.AutoCompleted = true;
                return;
            }

            // Wait indefinitely until uninstall is actually detected as completed,
            // or until the user manually closes the waiting dialog.
            while (!cts.IsCancellationRequested) {
                present = Scanner.Present(app);
                bool installGone = !string.IsNullOrEmpty(ctx.InstallPath) && Missing(ctx.InstallPath);
                if (present == false || (present == null && removalExit == 0 && installGone)) {
                    detectedCompleted = true;
                    break;
                }
                waitState.Status = "正在等待原厂卸载程序完成（尚未检测到安装登记移除）…";
                if (cts.Token.WaitHandle.WaitOne(500)) return;
            }

            if (cts.IsCancellationRequested || !detectedCompleted) return;

            // Give self-copying / child uninstallers (NSIS, Electron, Inno Setup) time to finish removing files.
            LeftoverScanner.WaitForInstallerSettle(ctx, s => waitState.Status = s, cts.Token);
            if (cts.IsCancellationRequested) return;

            waitState.Status = "正在更新文件索引…";
            CollectRemovedCheckPaths(app, gone, missingRoots);
            if (cts.IsCancellationRequested) return;

            waitState.Status = "正在深度扫描残留文件、快捷方式和注册表…";
            leftovers = LeftoverScanner.Scan(ctx, p => waitState.Status = p);
            scanFinished = true;
            waitState.AutoCompleted = true;
        });
        var disposeTask = monitorTask.ContinueWith(_ => {
            try { cts.Dispose(); } catch { }
        });
        if (disposeTask == null) { }

        try {
            var waitDialog = BuildUninstallWaitDialog(app.Name, waitState);
            waitDialog.ShowDialog();
        } finally {
            try { cts.Cancel(); } catch { }
            cleaning = false;
            UpdateSelectionSummary();
        }

        if (launchError != null) {
            ShowInfoDialog("无法启动卸载程序", launchError.Message);
            return;
        }

        lastReview = app;

        if (scanFinished) {
            if (present == false) scan.Pages[1].Remove(app);
            RefreshAffected(gone);
            UpdatePostReviewRows(app, present, missingRoots);
            await PromptAndCleanLeftovers(app, ctx, leftovers);
            return;
        }

        if (present == false) {
            scan.Pages[1].Remove(app);
            if (page == 1) Render();
        }

        if (waitState.ManualAction == ManualCloseUninstallAction.ScanNow) {
            await ScanAndPromptLeftovers(app, ctx);
            return;
        }

        // User manually chose "停止并退出" without detected uninstall completion
        reviewStatus = app.Name + " · " + (detectedCompleted ? "已卸载完成，已取消残留扫描。" : "已手动停止等待，未检测到卸载完成。");
        UpdatePostReviewRows(app, present ?? true, missingRoots);
        if (page == 1) Render();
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
        try {
            await Task.Run(() => {
                present = Scanner.Present(app);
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
        if (present == false) {
            scan.Pages[1].Remove(app);
        }
        if (gone.Count > 0) RefreshAffected(gone);
        else if (present == false && page == 1) Render();
        UpdatePostReviewRows(app, present, missingRoots);
        await PromptAndCleanLeftovers(app, ctx, leftovers);
    }

    async Task PromptAndCleanLeftovers(Entry app, UninstallContext ctx, LeftoverScanResult leftovers) {
        if (leftovers == null || !leftovers.HasLeftovers) {
            reviewStatus = app.Name + " · 已卸载干净，未发现残留痕迹。";
            programMode = 0;
            Navigate(1, Scanner.Root);
            ShowInfoDialog("卸载完成 · 未发现残留",
                app.Name + " 已卸载完成，未在常见目录、快捷方式或注册表中检测到残留痕迹。");
            return;
        }

        bool confirmed = ShowLeftoverDialog(leftovers);
        if (!confirmed) {
            reviewStatus = app.Name + " · 已放弃清理 " + leftovers.TotalTopCount + " 处残留（点击「卸载复查」可重新扫描清理）。";
            if (page == 1) Render();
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
            RefreshAffected(removedIndexed);
            UpdateSelectionSummary();
        }

        reviewStatus = app.Name + " · 已清理残留 " + cleanResult.DeletedFiles + " 个文件、" +
            cleanResult.DeletedDirectories + " 个目录（" + Entry.Format(cleanResult.DeletedBytes) + "）及 " +
            cleanResult.TotalRegistryDeleted + " 项注册表。";
        UpdatePostReviewRows(app, false, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        if (page == 1) Render();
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
