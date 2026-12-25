using Ink_Canvas.Helpers;
using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace InkCanvas.WinRTInk.Tests
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Ink_Canvas.App.RootPath = Path.Combine(AppContext.BaseDirectory, "TestData") + Path.DirectorySeparatorChar;
            LogHelper.LogLevel = LogHelper.LogType.Info;
            LogHelper.SuppressCallerInfo = true;

            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Resources.MergedDictionaries.Add(new HandyControl.Themes.ThemeResources());
            app.Resources.MergedDictionaries.Add(new HandyControl.Themes.Theme());
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(
                    "/InkCanvasForClass;component/Resources/HandyControlOverrides.xaml",
                    UriKind.Relative)
            });
            var window = new InkTestWindow();
            if (Array.IndexOf(args, "--smoke") >= 0)
                ConfigureSmoke(app, window);

            return app.Run(window);
        }

        private static void ConfigureSmoke(Application app, InkTestWindow window)
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = SystemParameters.VirtualScreenLeft - window.Width - 16;
            window.Top = SystemParameters.VirtualScreenTop;

            window.Loaded += (_, _) => window.Dispatcher.InvokeAsync(() =>
            {
                var result = 1;
                try
                {
                    var (overlayHwnd, toolbarHwnd) = window.VerifySmoke();
                    window.Close();
                    if (NativeWindow.IsWindow(overlayHwnd) || NativeWindow.IsWindow(toolbarHwnd))
                        throw new InvalidOperationException(Strings.OverlayStillAlive);

                    Console.WriteLine(Strings.SmokePassed);
                    result = 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(Strings.Format(nameof(Strings.SmokeFailedFormat), ex));
                }
                finally
                {
                    app.Shutdown(result);
                }
            }, DispatcherPriority.ApplicationIdle);
        }
    }
}
