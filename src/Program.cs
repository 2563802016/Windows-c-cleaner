using System;
using System.Windows;

namespace CleanC {
public static class Program {
    [STAThread]
    public static void Main() {
        try {
            var app = new Application();
            var controller = new MainWindowController();
            controller.Initialize();
            app.Run(controller.Window);
        } catch (Exception e) {
            MessageBox.Show(e.GetBaseException().Message, "CleanC · 运行出错", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
}
