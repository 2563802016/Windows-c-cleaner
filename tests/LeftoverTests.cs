using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using CleanC;

class LeftoverTests {
    static void Check(bool cond, string message) {
        if (!cond) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS " + message);
    }

    static void SaveWindow(Window w, string file) {
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -3200;
        w.Top = 0;
        w.Show();
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        var img = new RenderTargetBitmap((int)Math.Max(1, root.ActualWidth), (int)Math.Max(1, root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        img.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(img));
        using (var fs = File.Create(file)) png.Save(fs);
    }

    static DependencyObject FindNamed(DependencyObject node, string name) {
        if (node == null) return null;
        var fe = node as FrameworkElement;
        if (fe != null && fe.Name == name) return fe;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) {
            var hit = FindNamed(VisualTreeHelper.GetChild(node, i), name);
            if (hit != null) return hit;
        }
        return null;
    }

    static Button FindButtonByText(DependencyObject node, string text) {
        if (node == null) return null;
        var b = node as Button;
        if (b != null && text.Equals(b.Content as string)) return b;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) {
            var hit = FindButtonByText(VisualTreeHelper.GetChild(node, i), text);
            if (hit != null) return hit;
        }
        return null;
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLinkCom { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    static void CreateShortcut(string lnkPath, string targetPath) {
        object com = new ShellLinkCom();
        try {
            var link = (IShellLinkW)com;
            link.SetPath(targetPath);
            ((IPersistFile)com).Save(lnkPath, true);
        } finally {
            Marshal.FinalReleaseComObject(com);
        }
    }

    static void CheckProgramRefresh(string root) {
        // Keep this window unloaded so the test cannot start a real disk scan.
        var ctrl = new MainWindowController();
        ctrl.Initialize();
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = ctrl.GetType();
        var scan = new Scanner();
        type.GetField("scan", flags).SetValue(ctrl, scan);
        type.GetField("ready", flags).SetValue(ctrl, true);
        var library = Path.Combine(root, "steamapps");
        var gamePath = Path.Combine(library, @"common\SampleGame");
        Directory.CreateDirectory(gamePath);
        var manifest = Path.Combine(library, "appmanifest_42.acf");
        File.WriteAllText(manifest, "test");
        var games = scan.Pages[1];
        for (int i = 0; i < 25; i++) {
            games.Add(new Entry("SampleGame" + i, gamePath, 1000-i, "安装目录", "", 4) {
                Installed = true, Record = new InstallRecord()
            });
        }
        var target = games[5];
        var record = typeof(InstallRecord);
        record.GetField("FileName", flags).SetValue(target.Record, "steam.exe");
        record.GetField("Arguments", flags).SetValue(target.Record, "steam://uninstall/42");
        type.GetMethod("Navigate", flags).Invoke(ctrl, new object[] { 1, Scanner.Root });
        var rows = (ListBox)ctrl.Window.FindName("Rows");
        var toggle = type.GetMethod("ToggleBranch", flags);
        toggle.Invoke(ctrl, new object[] { rows.Items[0] });
        toggle.Invoke(ctrl, new object[] { rows.Items[rows.Items.Count-1] });
        var source = rows.ItemsSource;
        type.GetMethod("TrackRemoval", flags).Invoke(ctrl, new object[] { target });
        ctrl.Window.Dispatcher.BeginInvoke(new Action(() => type.GetMethod("RecheckRemovals", flags).Invoke(ctrl, null)));
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        int ticks = 0;
        timer.Tick += (s, e) => {
            if (++ticks == 3) {
                Check(games.Contains(target), "existing Steam manifest keeps game listed");
                File.Delete(manifest);
            }
            if (!games.Contains(target) || ticks >= 50) { timer.Stop(); frame.Continue = false; }
        };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        var counts = (TextBlock[])type.GetField("navCounts", flags).GetValue(ctrl);
        Check(games.Count == 24 && counts[1].Text == "24" && !rows.Items.Contains(target),
            "delayed Steam removal updates rows and sidebar without a disk scan");
        Check(rows.ItemsSource == source && rows.Items.Count == 25 && ((Entry)rows.Items[0]).Open,
            "expanded group keeps its loaded rows after removal");
        var search = (TextBox)ctrl.Window.FindName("Search");
        search.Text = "SampleGame";
        var desktop = games[0];
        record.GetField("Registry", flags).SetValue(desktop.Record, 1);
        record.GetField("Id", flags).SetValue(desktop.Record, "CleanCAbsent-" + Guid.NewGuid().ToString("N"));
        type.GetMethod("TrackRemoval", flags).Invoke(ctrl, new object[] { desktop });
        ctrl.Window.Dispatcher.BeginInvoke(new Action(() => type.GetMethod("RecheckRemovals", flags).Invoke(ctrl, null)));
        var registryFrame = new System.Windows.Threading.DispatcherFrame();
        var poll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        int checks = 0;
        poll.Tick += (s, e) => {
            if (!games.Contains(desktop) || ++checks >= 60) { poll.Stop(); registryFrame.Continue = false; }
        };
        poll.Start();
        System.Windows.Threading.Dispatcher.PushFrame(registryFrame);
        Check(games.Count == 23 && !rows.Items.Contains(desktop), "missing desktop registration retires only its own row");
        var remove = type.GetMethod("RefreshProgramList", flags);
        remove.Invoke(ctrl, new object[] { new[] { desktop, target } });
        Check(search.Text == "SampleGame" && counts[1].Text == "23" && rows.Items.Count == 24,
            "filter survives targeted refresh and duplicate notifications");
        remove.Invoke(ctrl, new object[] { games.ToArray() });
        Check(rows.Items.Count == 0 && counts[1].Text == "0", "empty software group disappears");
        ctrl.Window.Close();
    }

    [STAThread]
    public static void Main(string[] args) {
        string token = "CleanCQaApp" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string root = Path.GetFullPath(Path.Combine("work", "LeftoverFixture_" + token));
        string installDir = Path.Combine(root, "Install", token);
        string appDataBase = Path.Combine(root, "AppData");
        string appDataDir = Path.Combine(appDataBase, token);
        string updaterDir = Path.Combine(appDataBase, token + "-updater");
        string otherAppDir = Path.Combine(appDataBase, "OtherInstalledApp");
        string shortcutBase = Path.Combine(root, "Desktop");
        string staleLnk = Path.Combine(shortcutBase, token + ".lnk");
        string validLnk = Path.Combine(shortcutBase, "KeepMe.lnk");
        string keepTarget = Path.Combine(otherAppDir, "keep.exe");
        string keepFileInInstall = Path.Combine(installDir, "keep-unchecked.txt");
        string delFileInInstall = Path.Combine(installDir, "leftover.dat");
        string roFileInInstall = Path.Combine(installDir, "readonly.cfg");
        string missingExe = Path.Combine(installDir, token + ".exe");

        string regAppSubKey = @"Software\" + token;
        string regRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        string regRunValue = token + "_AutoRun";
        string regMuiPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
        string regMuiValue = missingExe + ".FriendlyAppName";
        string regCompatPath = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
        string regCompatValue = missingExe;

        try {
            // 1. Safety guardrails checks
            var safetyCtx = new UninstallContext { AppName = "TestApp" };
            safetyCtx.OtherInstalledPaths.Add(@"C:\Apps\SiblingApp");
            Check(!LeftoverScanner.IsSafePathForDeletion(@"C:\", safetyCtx), "rejects drive root");
            Check(!LeftoverScanner.IsSafePathForDeletion(@"C:\Windows", safetyCtx), "rejects Windows dir");
            Check(!LeftoverScanner.IsSafePathForDeletion(@"C:\Windows\System32\drivers", safetyCtx), "rejects inside Windows");
            Check(!LeftoverScanner.IsSafePathForDeletion(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), safetyCtx), "rejects Program Files");
            Check(!LeftoverScanner.IsSafePathForDeletion(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), safetyCtx), "rejects LocalAppData root");
            Check(!LeftoverScanner.IsSafePathForDeletion(@"C:\Apps", safetyCtx), "rejects parent of another installed app");
            Check(!LeftoverScanner.IsSafePathForDeletion(@"C:\Apps\SiblingApp", safetyCtx), "rejects another installed app");
            Check(LeftoverScanner.IsProtectedRegistryKey(RegistryHive.CurrentUser, "Software"), "protects bare Software key");
            Check(LeftoverScanner.IsProtectedRegistryKey(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"), "protects Run container key");
            Check(LeftoverScanner.IsProtectedRegistryKey(RegistryHive.LocalMachine, @"Software\Google"), "protects bare mega-vendor key");
            Check(!LeftoverScanner.IsProtectedRegistryKey(RegistryHive.CurrentUser, regAppSubKey), "allows specific app registry key");
            Check(!LeftoverScanner.IsProtectedRegistryKey(RegistryHive.LocalMachine, @"Software\Google\SpecificProduct"), "allows specific vendor subkey");

            // 2. Create isolated filesystem & shortcut fixture
            Directory.CreateDirectory(Path.Combine(installDir, "sub"));
            File.WriteAllBytes(delFileInInstall, new byte[4096]);
            File.WriteAllBytes(Path.Combine(installDir, "sub", "cache.bin"), new byte[8192]);
            File.WriteAllText(keepFileInInstall, "user unchecked this file");
            File.WriteAllText(roFileInInstall, "readonly leftover");
            File.SetAttributes(roFileInInstall, FileAttributes.ReadOnly);

            Directory.CreateDirectory(appDataDir);
            File.WriteAllBytes(Path.Combine(appDataDir, "settings.db"), new byte[2048]);
            Directory.CreateDirectory(updaterDir);
            File.WriteAllBytes(Path.Combine(updaterDir, "update.log"), new byte[1024]);
            Directory.CreateDirectory(otherAppDir);
            File.WriteAllBytes(keepTarget, new byte[512]);
            Directory.CreateDirectory(shortcutBase);
            CreateShortcut(staleLnk, missingExe);
            CreateShortcut(validLnk, keepTarget);

            Check(string.Equals(LeftoverScanner.TryResolveShortcutTarget(staleLnk), missingExe, StringComparison.OrdinalIgnoreCase),
                "IShellLinkW resolves .lnk target path");

            // 3. Create isolated HKCU registry fixtures
            using (var k = Registry.CurrentUser.CreateSubKey(regAppSubKey + @"\Settings")) {
                k.SetValue("Theme", "Light");
            }
            using (var k = Registry.CurrentUser.CreateSubKey(regRunPath)) {
                k.SetValue(regRunValue, "\"" + missingExe + "\" --minimized");
            }
            using (var k = Registry.CurrentUser.CreateSubKey(regMuiPath)) {
                k.SetValue(regMuiValue, token + " Friendly");
            }
            using (var k = Registry.CurrentUser.CreateSubKey(regCompatPath)) {
                k.SetValue(regCompatValue, new byte[] { 1, 2, 3, 4 });
            }

            // 4. Scan leftovers
            var ctx = new UninstallContext {
                AppName = token + " · 测试应用",
                InstallPath = installDir,
                UninstallFile = Path.Combine(installDir, "unins000.exe"),
                CustomAppDataBases = new[] { appDataBase },
                CustomShortcutBases = new[] { shortcutBase },
                SkipDefaultSystemScan = true
            };
            ctx.OtherInstalledPaths.Add(otherAppDir);
            ctx.OtherInstalledTokens.Add("otherinstalledapp");

            var result = LeftoverScanner.Scan(ctx);
            Check(result.HasLeftovers, "detected leftovers");
            Check(result.FileSystemCategory != null && result.FileSystemTopCount == 4,
                "found 4 filesystem leftovers (install, appData, updater, stale .lnk); actual=" + result.FileSystemTopCount);
            Check(result.FileSystemCategory.Children.Any(n => string.Equals(n.Path, installDir, StringComparison.OrdinalIgnoreCase)), "found install dir");
            Check(result.FileSystemCategory.Children.Any(n => string.Equals(n.Path, appDataDir, StringComparison.OrdinalIgnoreCase)), "found AppData dir");
            Check(result.FileSystemCategory.Children.Any(n => string.Equals(n.Path, updaterDir, StringComparison.OrdinalIgnoreCase)), "found updater dir");
            Check(result.FileSystemCategory.Children.Any(n => string.Equals(n.Path, staleLnk, StringComparison.OrdinalIgnoreCase)), "found stale shortcut");
            Check(!result.FileSystemCategory.Children.Any(n => string.Equals(n.Path, otherAppDir, StringComparison.OrdinalIgnoreCase)), "excluded unrelated app dir");
            Check(!result.FileSystemCategory.Children.Any(n => string.Equals(n.Path, validLnk, StringComparison.OrdinalIgnoreCase)), "excluded valid shortcut");

            Check(result.RegistryCategory != null && result.RegistryCount == 4,
                "found 4 registry leftovers (Software key, Run, MuiCache, AppCompatFlags); actual=" + result.RegistryCount);
            Check(result.RegistryCategory.Children.Any(n => n.Kind == LeftoverKind.RegistryKey && n.SubKeyPath.Equals(regAppSubKey, StringComparison.OrdinalIgnoreCase)), "found Software key");
            Check(result.RegistryCategory.Children.Any(n => n.Kind == LeftoverKind.RegistryValue && n.ValueName == regRunValue), "found Run value");
            Check(result.RegistryCategory.Children.Any(n => n.Kind == LeftoverKind.RegistryValue && n.ValueName.Equals(regMuiValue, StringComparison.OrdinalIgnoreCase)), "found MuiCache value");
            Check(result.RegistryCategory.Children.Any(n => n.Kind == LeftoverKind.RegistryValue && n.ValueName.Equals(regCompatValue, StringComparison.OrdinalIgnoreCase)), "found AppCompatFlags value");

            Check(result.FileSystemCategory.IsChecked == true && result.RegistryCategory.IsChecked == true, "all leftovers checked by default");

            // 5. Test WPF LeftoverDialog UI, rendering & tri-state checkbox cascade
            var app = new Application();
            var ctrl = new MainWindowController();
            ctrl.Initialize();
            CheckProgramRefresh(root);
            ctrl.Window.ShowActivated = false;
            ctrl.Window.ShowInTaskbar = false;
            ctrl.Window.Left = -4000;
            ctrl.Window.Show();

            Action refresh;
            var dlg = ctrl.BuildLeftoverDialog(result, out refresh);
            string shot = args.Length > 0 ? args[0] : Path.Combine("work", "qa.leftover-dialog.png");
            SaveWindow(dlg, shot);

            var delBtn = (Button)FindNamed(dlg, "DeleteLeftoversBtn");
            Check(delBtn != null && delBtn.IsEnabled && delBtn.Content.ToString().Contains("(8)"), "delete button enabled with count 8");

            // Uncheck all -> button disabled
            result.FileSystemCategory.IsChecked = false;
            result.RegistryCategory.IsChecked = false;
            Check(!delBtn.IsEnabled, "delete button disabled when nothing checked");

            // Recheck all -> partial uncheck one file inside installDir
            result.FileSystemCategory.IsChecked = true;
            result.RegistryCategory.IsChecked = true;
            var installNode = result.FileSystemCategory.Children.Single(n => string.Equals(n.Path, installDir, StringComparison.OrdinalIgnoreCase));
            installNode.IsExpanded = true;
            var keepChild = installNode.Children.Single(c => string.Equals(c.Path, keepFileInInstall, StringComparison.OrdinalIgnoreCase));
            keepChild.IsChecked = false;
            Check(installNode.IsChecked == null, "parent directory switches to indeterminate on partial child uncheck");
            Check(result.FileSystemCategory.IsChecked == null, "category switches to indeterminate on partial child uncheck");
            Check(delBtn.IsEnabled, "delete button remains enabled for remaining checked items");

            dlg.UpdateLayout();
            SaveWindow(dlg, Path.Combine("work", "qa.leftover-dialog-expanded.png"));
            dlg.Close();

            var unverified = LeftoverScanner.Scan(ctx);
            var reviewDlg = ctrl.BuildLeftoverDialog(unverified, out refresh, true);
            SaveWindow(reviewDlg, Path.Combine("work", "qa.unverified-leftovers.png"));
            var reviewDelete = (Button)FindNamed(reviewDlg, "DeleteLeftoversBtn");
            Check(unverified.Roots.All(r => r.IsChecked == false) && !reviewDelete.IsEnabled && !reviewDelete.IsDefault,
                "unconfirmed uninstall requires explicit selection before deletion");
            reviewDlg.Close();

            // 5b. Test UninstallWaitDialog & ManualCloseUninstallPrompt behavior + screenshots
            var directState = new UninstallWaitState { Status = "正在等待卸载完成，尚未检测到安装登记移除…" };
            var directDlg = ctrl.BuildUninstallWaitDialog("Stardew Valley", directState, owner => {
                throw new Exception("Direct scan should bypass the stop prompt");
            });
            SaveWindow(directDlg, Path.Combine("work", "qa.uninstall-direct.png"));
            var scanBtn = (Button)FindNamed(directDlg, "WaitScanNowBtn");
            Check(scanBtn != null && scanBtn.IsVisible && scanBtn.IsEnabled && !scanBtn.IsDefault,
                "manual scan is immediately available without being the default action");
            scanBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            directState.AutoCompleted = true;
            Check(!directDlg.IsVisible && directState.ManualAction == ManualCloseUninstallAction.ScanNow,
                "direct scan closes wait dialog without prompt and survives late automatic completion");

            var waitState = new UninstallWaitState { Status = "正在等待原厂卸载程序完成（尚未检测到安装登记移除）…" };
            int promptCalls = 0;
            var waitDlg = ctrl.BuildUninstallWaitDialog("小黑盒", waitState, owner => {
                promptCalls++;
                return promptCalls == 1 ? ManualCloseUninstallAction.ContinueWaiting : ManualCloseUninstallAction.Abort;
            });
            SaveWindow(waitDlg, Path.Combine("work", "qa.uninstall-wait.png"));
            waitDlg.Close(); // 1st close -> prompt returns ContinueWaiting -> dialog must stay open!
            // Pump dispatcher so BeginInvoke runs
            var frame1 = new System.Windows.Threading.DispatcherFrame();
            waitDlg.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => frame1.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame1);
            Check(promptCalls == 1 && waitDlg.IsVisible, "manual close with ContinueWaiting keeps wait dialog open");

            waitDlg.Close(); // 2nd close -> prompt returns Abort -> dialog closes with Abort
            var frame2 = new System.Windows.Threading.DispatcherFrame();
            waitDlg.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => frame2.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame2);
            Check(promptCalls == 2 && !waitDlg.IsVisible && waitState.ManualAction == ManualCloseUninstallAction.Abort,
                "manual close with Abort closes wait dialog cleanly");

            // Render manual-close prompt screenshot
            var manualChoice = ManualCloseUninstallAction.ContinueWaiting;
            var promptDlg = ctrl.BuildManualCloseUninstallPrompt(ctrl.Window, "小黑盒", c => manualChoice = c);
            SaveWindow(promptDlg, Path.Combine("work", "qa.uninstall-manual-close.png"));
            promptDlg.Close();

            // Verify auto-completion closes wait dialog with zero manual prompt
            var autoState = new UninstallWaitState { Status = "正在等待原厂卸载程序完成…" };
            bool unexpectedPrompt = false;
            var autoDlg = ctrl.BuildUninstallWaitDialog("小黑盒", autoState, owner => {
                unexpectedPrompt = true;
                return ManualCloseUninstallAction.Abort;
            });
            autoDlg.ShowActivated = false;
            autoDlg.ShowInTaskbar = false;
            autoDlg.WindowStartupLocation = WindowStartupLocation.Manual;
            autoDlg.Left = -3200;
            var autoTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            autoTimer.Tick += (s, e) => { autoTimer.Stop(); autoState.AutoCompleted = true; };
            autoTimer.Start();
            autoDlg.ShowDialog();
            Check(!unexpectedPrompt && autoState.AutoCompleted, "auto-completion closes wait dialog without manual prompt");

            // Verify clicking 完成 on ShowLeftoverCleanSummary keeps MainWindow alive, visible, and enabled
            var summaryRes = new LeftoverCleanResult { DeletedFiles = 3, DeletedDirectories = 1, DeletedBytes = 4096, DeletedRegistryKeys = 1 };
            summaryRes.Failures.Add(new LeftoverFailure { Path = @"C:\dummy\locked.bin", Reason = "权限不足" });
            var clickDone = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            clickDone.Tick += (s, e) => {
                clickDone.Stop();
                foreach (Window ow in ctrl.Window.OwnedWindows) {
                    var okBtn = FindButtonByText(ow, "完成");
                    if (okBtn != null) okBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            clickDone.Start();
            typeof(MainWindowController)
                .GetMethod("ShowLeftoverCleanSummary", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(ctrl, new object[] { "小黑盒", summaryRes });
            Check(ctrl.Window.IsLoaded && ctrl.Window.IsVisible && ctrl.Window.IsEnabled,
                "closing leftover summary dialog keeps MainWindow loaded, visible, and enabled");

            ctrl.Window.Close();

            // 6. Execute deletion and verify partial + full deletion behavior
            var clean = LeftoverScanner.DeleteSelected(result);
            Check(clean.Failures.Count == 0, "zero deletion failures; failures=" + string.Join("; ", clean.Failures.Select(f => f.Path + ":" + f.Reason)));
            Check(!File.Exists(delFileInInstall), "deleted checked file in install dir");
            Check(!File.Exists(roFileInInstall), "deleted read-only leftover file");
            Check(!Directory.Exists(Path.Combine(installDir, "sub")), "deleted checked subfolder in install dir");
            Check(File.Exists(keepFileInInstall), "preserved unchecked file in install dir");
            Check(!Directory.Exists(appDataDir), "deleted AppData leftover dir");
            Check(!Directory.Exists(updaterDir), "deleted updater leftover dir");
            Check(!File.Exists(staleLnk), "deleted stale shortcut");
            Check(Directory.Exists(otherAppDir) && File.Exists(keepTarget), "preserved unrelated app dir");
            Check(File.Exists(validLnk), "preserved valid shortcut");

            using (var k = Registry.CurrentUser.OpenSubKey(regAppSubKey, false)) {
                Check(k == null, "deleted Software app registry key");
            }
            using (var k = Registry.CurrentUser.OpenSubKey(regRunPath, false)) {
                Check(k == null || k.GetValue(regRunValue) == null, "deleted Run auto-start leftover value");
            }
            using (var k = Registry.CurrentUser.OpenSubKey(regMuiPath, false)) {
                Check(k == null || k.GetValue(regMuiValue) == null, "deleted MuiCache leftover value");
            }
            using (var k = Registry.CurrentUser.OpenSubKey(regCompatPath, false)) {
                Check(k == null || k.GetValue(regCompatValue) == null, "deleted AppCompatFlags leftover value");
            }
            Check(clean.DeletedRegistryKeys == 1 && clean.DeletedRegistryValues == 3,
                "registry delete counts accurate (1 key, 3 values)");

            Console.WriteLine("ALL LEFTOVER TESTS PASSED!");
        } finally {
            // Cleanup any remaining test artifacts
            try {
                if (Directory.Exists(root)) {
                    foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) {
                        try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                    }
                    Directory.Delete(root, true);
                }
            } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(regAppSubKey, false); } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(regRunPath, true)) { if (k != null) k.DeleteValue(regRunValue, false); } } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(regMuiPath, true)) { if (k != null) k.DeleteValue(regMuiValue, false); } } catch { }
            try { using (var k = Registry.CurrentUser.OpenSubKey(regCompatPath, true)) { if (k != null) k.DeleteValue(regCompatValue, false); } } catch { }
        }
    }
}
