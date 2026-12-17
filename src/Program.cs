using System;
using System.Windows;
using System.Security.Principal;

namespace CleanC {
public static class Program {
    internal static bool IsAdministrator(){
        using(var user=WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
    }
    [STAThread]
    public static void Main() {
        try {
            if(!IsAdministrator()){
                MessageBox.Show("CleanC 需要管理员权限。请重新打开并允许 Windows 授权请求。","CleanC",MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var controller = new MainWindowController();
            controller.Initialize();
            app.MainWindow = controller.Window;
            controller.Window.Title+=" · 管理员";
            Cleaner.WriteLog("已验证管理员权限，开始扫描");
            app.Run(controller.Window);
        } catch (Exception e) {
            MessageBox.Show(e.GetBaseException().Message, "CleanC · 运行出错", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
}
