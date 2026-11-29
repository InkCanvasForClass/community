using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Ink_Canvas;
using iNKORE.UI.WPF.Modern;
using iNKORE.UI.WPF.Modern.Controls;

namespace InkCanvas.FloatingBar.Tests
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string filter = null;
            if (args.Length == 2 && args[0] == "--filter" && !string.IsNullOrWhiteSpace(args[1])) filter = args[1];
            else if (args.Length != 0)
            {
                Console.Error.WriteLine("Usage: InkCanvas.FloatingBar.Tests [--filter <case name fragment>]");
                return 2;
            }
            // 启动真正的视图，但不启动 ICC 的单例、热键、自动更新、PPT 联动或用户配置加载。
            var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "runs", Guid.NewGuid().ToString("N")));
            Directory.SetCurrentDirectory(directory.FullName);
            App.RootPath = directory.FullName + Path.DirectorySeparatorChar;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var result = 1;
            app.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    app.Resources["MonoUIFontFamily"] = new System.Windows.Media.FontFamily("Consolas");
                    app.Resources["GlobalUIFontFamily"] = new System.Windows.Media.FontFamily("Microsoft YaHei UI");
                    app.Resources["ContentControlThemeFontFamily"] = app.Resources["GlobalUIFontFamily"];
                    app.Resources.MergedDictionaries.Add(new ThemeResources());
                    app.Resources.MergedDictionaries.Add(new XamlControlsResources());
                    foreach (var name in new[] { "FloatingBarThemeFallback", "SeewoImageDictionary", "DrawShapeImageDictionary", "IconImageDictionary" })
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/InkCanvasForClass;component/Resources/{name}.xaml", UriKind.Relative) });
                    result = await RunAsync(app, filter);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"FAIL fixture: {ex}");
                }
                finally { app.Shutdown(); }
            }));
            app.Run();
            return result;
        }

        private static async Task<int> RunAsync(Application app, string filter)
        {
            var w = new MainWindow(startApplicationServices: false)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0,
                Width = SystemParameters.PrimaryScreenWidth, Height = SystemParameters.PrimaryScreenHeight,
                ShowActivated = false, Opacity = 0
            };
            app.MainWindow = w;
            w.Show();
            w.FloatingToolbarWindowInstance.Opacity = 0;
            w.ShowFloatingToolbarWindow();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
            Console.WriteLine($"Viewport: {w.ActualWidth:F0} x {w.ActualHeight:F0} DIP at {dpi.DpiScaleX:P0} DPI; logs: {App.RootPath}");
            try { return await new Scenarios(w, filter).Run(); }
            finally { w.Close(); }
        }
    }
}
