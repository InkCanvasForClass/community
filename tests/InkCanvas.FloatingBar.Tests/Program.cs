using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Ink_Canvas;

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
            if (Environment.GetEnvironmentVariable("ICC_FLOATING_BAR_TRACE") == "1")
                File.WriteAllText(Path.Combine(App.RootPath, "toolbar_motion_trace.flag"), string.Empty);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var result = 1;
            app.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    app.Resources["MonoUIFontFamily"] = new System.Windows.Media.FontFamily("Consolas");
                    app.Resources["GlobalUIFontFamily"] = new System.Windows.Media.FontFamily("Microsoft YaHei UI");
                    app.Resources["ContentControlThemeFontFamily"] = app.Resources["GlobalUIFontFamily"];
                    // Real startup merges Light/Dark.xaml; the headless fixture only merged
                    // fallback dictionaries, leaving Quick Draw's brush keys unresolved.
                    app.Resources["QuickDrawFloatingButtonBackground"] =
                        new System.Windows.Media.SolidColorBrush(
                            System.Windows.Media.Color.FromArgb(0xCC, 255, 255, 255));
                    app.Resources["QuickDrawFloatingButtonBorderBrush"] =
                        new System.Windows.Media.SolidColorBrush(
                            System.Windows.Media.Color.FromArgb(0x33, 0, 0, 0));
                    app.Resources["QuickDrawFloatingButtonIconForeground"] =
                        System.Windows.Media.Brushes.Black;
                    app.Resources.MergedDictionaries.Add(new HandyControl.Themes.ThemeResources());
                    app.Resources.MergedDictionaries.Add(new HandyControl.Themes.Theme());
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri(
                            "/InkCanvasForClass;component/Resources/HandyControlOverrides.xaml",
                            UriKind.Relative)
                    });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("/InkCanvas.Controls;component/Themes/SettingsSwitch.xaml", UriKind.Relative)
                    });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("/InkCanvasForClass;component/Windows/SettingsViews/Handy/SettingsComponents.xaml", UriKind.Relative)
                    });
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
            const string nativeSmokeName =
                "Wet ink backends keep native dry layers below the whiteboard toolbar and forward toolbar clicks";
            bool nativeCompositionSmoke =
                filter != null
                && nativeSmokeName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            // WorkArea 策略下真实 MainWindow 本身就被 AvoidFullScreenHelper 放在 rcWork；
            // 测试夹具必须模拟同一坐标系，否则左右/上侧任务栏会误判为工具栏偏移。
            var viewport = MainWindow.Settings.Advanced.AvoidFullScreenPolicy == AvoidFullScreenPolicy.WorkArea
                ? SystemParameters.WorkArea
                : new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
            var w = new MainWindow(startApplicationServices: false)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = viewport.Left,
                Top = viewport.Top,
                Width = viewport.Width,
                Height = viewport.Height,
                ShowActivated = false, Opacity = 0
            };
            app.MainWindow = w;
            w.Show();
            if (nativeCompositionSmoke)
            {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(MainWindow).GetField("_nativeCompositionRequested", flags)?.SetValue(w, true);
                typeof(MainWindow).GetMethod("InitializeGpuInkHost", flags)?.Invoke(w, null);
            }
            w.ShowScreenChromeWindow();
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
