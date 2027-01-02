using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Composition;
using Ink_Canvas.Ink.WinRT;
using Ink_Canvas.Models;
using Ink_Canvas.Windows;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private const BindingFlags InstanceMembers =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private async Task WetInkBackendLayerSmoke()
        {
            bool savedAlwaysOnTop = MainWindow.Settings.Advanced.IsAlwaysOnTop;
            WetInkBackend? savedBackend = MainWindow.Settings.Canvas.WetInkBackend;
            InkInputProvider? savedInput = MainWindow.Settings.Input.InputProvider;
            bool savedRawInput = MainWindow.Settings.Input.UseRawInputStack;
            bool savedWinRt = MainWindow.Settings.Canvas.UseWinRTInk;
            int savedMode = _window.currentMode;
            bool savedBooth = GetField<bool>(_window, "_isVideoPresenterSpecialMode");
            string savedTool = GetField<string>(_window, "_currentToolMode");
            int savedPenType = GetField<int>(_window, "penType");
            bool savedQuickDraw = MainWindow.Settings.RandSettings.EnableQuickDraw;
            WindowTopmostManager.Shutdown();

            try
            {
                MainWindow.Settings.Advanced.IsAlwaysOnTop = true;
                Check(GetField<bool>(_window, "_nativeCompositionActive"),
                    "Smoke fixture did not activate the native D3D11 composition window");

                NativeCompositionWindow nativeWindow =
                    GetField<NativeCompositionWindow>(_window, "_nativeCompositionWindow");
                Check(nativeWindow?.IsValid == true,
                    "Native composition window handle is unavailable");
                IntPtr mainHwnd = new WindowInteropHelper(_window).Handle;
                IntPtr nativeHwnd = nativeWindow.Handle;
                Check(mainHwnd != IntPtr.Zero && nativeHwnd != IntPtr.Zero,
                    "Main and native composition windows must have HWNDs");

                WindowTopmostManager.Initialize(_window, skipScan: true);
                InvokePrivate(_window, "InitializeBoardToolbar");
                SetField(_window, "_currentMode", 1);
                _window.GridBackgroundCover.Visibility = Visibility.Visible;
                _window.GridBackgroundCoverHolder.Visibility = Visibility.Visible;
                _window.BlackboardLeftSide.Visibility = Visibility.Visible;
                _window.BlackboardCenterSide.Visibility = Visibility.Visible;
                _window.BlackboardRightSide.Visibility = Visibility.Visible;
                _window.BlackboardUIGridForInkReplay.Visibility = Visibility.Visible;
                _window.BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                _window.ViewboxFloatingBar.Visibility = Visibility.Collapsed;
                _window.UpdateLayout();
                await PumpForAsync(150);
                Check(_window.currentMode == 1,
                    $"Whiteboard transition failed: currentMode={_window.currentMode}");
                await WaitForAsync(
                    () => _window.BlackboardCenterSide.Visibility == Visibility.Visible
                          && _window.BlackboardCenterSide.ActualWidth > 20,
                    "Whiteboard toolbar never became visible");

                var cases = new[]
                {
                    (WetInkBackend.WpfInkCanvas, InkInputProvider.Wpf),
                    (WetInkBackend.WpfCustom, InkInputProvider.RawInput),
                    (WetInkBackend.WinRtInk, InkInputProvider.WmPointer)
                };

                foreach (var (backend, input) in cases)
                {
                    MainWindow.Settings.Canvas.WetInkBackend = backend;
                    MainWindow.Settings.Canvas.UseWinRTInk = backend == WetInkBackend.WinRtInk;
                    MainWindow.Settings.Input.InputProvider = input;
                    MainWindow.Settings.Input.UseRawInputStack =
                        input == InkInputProvider.RawInput;
                    SetField(_window, "_currentToolMode", "pen");
                    SetField(_window, "penType", 0);

                    // 点击/落笔到原生下层窗时 USER32 会尝试把它重新插到最前。
                    // 原生窗必须在 WM_WINDOWPOSCHANGING 内拒绝越过主窗；这里直接模拟
                    // 同一类 HWND_TOPMOST 请求并验证请求返回后层级仍然正确。
                    SetWindowPos(nativeHwnd, HwndTopmost,
                        0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate);
                    AssertLayerOrder(mainHwnd, nativeHwnd, backend);

                    _window.SyncWinRTInkPipelineWithLogicalTool();
                    await PumpForAsync(120);
                    AssertLayerOrder(mainHwnd, nativeHwnd, backend);

                    var route = _window.ResolveCurrentInkWetInkRoute();
                    Check(route.EffectiveBackend == backend,
                        $"Expected effective backend {backend}, got {route.EffectiveBackend} ({route.FallbackReason})");
                    bool winRtActive = GetField<bool>(_window, "_winRTInkStarted");
                    if (backend == WetInkBackend.WinRtInk)
                    {
                        await WaitForAsync(
                            () => GetField<bool>(_window, "_winRTInkStarted"),
                            "WinRT ink pipeline did not start in whiteboard mode");
                        winRtActive = true;
                    }
                    else
                    {
                        Check(!winRtActive, $"{backend} must not keep the WinRT pipeline started");
                    }

                    for (int pass = 0; pass < 4; pass++)
                    {
                        InvokePrivate(_window, "SyncNativeCompositionWindow");
                        WindowTopmostManager.HandleWindowActivated(_window);
                        await Dispatcher.Yield(DispatcherPriority.Render);
                        AssertLayerOrder(mainHwnd, nativeHwnd, backend);
                        AssertWhiteboardToolbarHitTest(backend);
                    }

                    if (!winRtActive) continue;

                    await AssertWinRtToolbarForwardingAsync(mainHwnd);

                    SetField(_window, "_isVideoPresenterSpecialMode", true);
                    InvokePrivate(_window, "RebuildBoardToolbar");
                    await PumpForAsync(80);
                    AssertWhiteboardToolbarHitTest(backend);
                    await AssertWinRtToolbarForwardingAsync(mainHwnd);
                    SetField(_window, "_isVideoPresenterSpecialMode", false);
                    InvokePrivate(_window, "RebuildBoardToolbar");
                    await PumpForAsync(80);
                }

                await AssertQuickDrawNotClickThroughInCursorModeAsync();
            }
            finally
            {
                try
                {
                    MainWindow.Settings.Canvas.WetInkBackend = savedBackend;
                    MainWindow.Settings.Canvas.UseWinRTInk = savedWinRt;
                    MainWindow.Settings.Input.InputProvider = savedInput;
                    MainWindow.Settings.Input.UseRawInputStack = savedRawInput;
                    SetField(_window, "_currentToolMode", savedTool);
                    SetField(_window, "penType", savedPenType);
                    SetField(_window, "_isVideoPresenterSpecialMode", savedBooth);
                    _window.SyncWinRTInkPipelineWithLogicalTool();
                    SetField(_window, "_currentMode", savedMode);
                    MainWindow.Settings.RandSettings.EnableQuickDraw = savedQuickDraw;
                    if (savedMode == 0)
                    {
                        _window.GridBackgroundCover.Visibility = Visibility.Collapsed;
                        _window.BlackboardLeftSide.Visibility = Visibility.Collapsed;
                        _window.BlackboardCenterSide.Visibility = Visibility.Collapsed;
                        _window.BlackboardRightSide.Visibility = Visibility.Collapsed;
                        _window.BlackboardUIGridForInkReplay.Visibility = Visibility.Visible;
                        _window.BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                        _window.ViewboxFloatingBar.Visibility = Visibility.Visible;
                    }
                    _window.ShowQuickDrawFloatingButton();
                    MainWindow.Settings.Advanced.IsAlwaysOnTop = savedAlwaysOnTop;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Wet ink smoke cleanup warning: " + ex.Message);
                }
                WindowTopmostManager.Shutdown();
            }
        }

        private void AssertLayerOrder(IntPtr mainHwnd, IntPtr nativeHwnd, WetInkBackend backend)
        {
            Check(IsWindowAbove(mainHwnd, nativeHwnd),
                $"{backend}: native dry-ink window rose above the main WPF window");
            if (_window.FloatingToolbarWindowInstance is { IsVisible: true } floating)
            {
                IntPtr floatingHwnd = new WindowInteropHelper(floating).Handle;
                Check(IsWindowAbove(floatingHwnd, mainHwnd),
                    $"{backend}: floating toolbar must stay above the main window");
                Check(IsWindowAbove(floatingHwnd, nativeHwnd),
                    $"{backend}: floating toolbar must stay above the native dry-ink window");
            }
        }

        private void AssertWhiteboardToolbarHitTest(WetInkBackend backend)
        {
            var toolbar = _window.BlackboardCenterSide;
            var button = _window.FindView("board.pen") as BoardToolbarButton;
            Check(toolbar.Visibility == Visibility.Visible && toolbar.IsVisible
                  && toolbar.ActualWidth > 20 && toolbar.ActualHeight > 20,
                $"{backend}: whiteboard toolbar is visually collapsed or zero-sized");
            Check(button != null && button.IsVisible && button.ActualWidth > 1 && button.ActualHeight > 1,
                $"{backend}: board.pen button is missing from the visible whiteboard toolbar");

            Point screen = button.PointToScreen(
                new Point(button.ActualWidth / 2.0, button.ActualHeight / 2.0));
            Point windowPoint = _window.PointFromScreen(screen);
            DependencyObject hit = _window.InputHitTest(windowPoint) as DependencyObject;
            Check(IsWithin(hit, button),
                $"{backend}: WPF InputHitTest missed board.pen at ({windowPoint.X:F1},{windowPoint.Y:F1})");

            if (backend != WetInkBackend.WinRtInk) return;

            object zone = InvokePrivate(_window, "ResolveHitZone",
                windowPoint.X, windowPoint.Y, null);
            Check(zone?.ToString() == "UiChrome",
                $"WinRT gate classified whiteboard toolbar as {zone?.ToString() ?? "null"}");
        }

        private async Task AssertWinRtToolbarForwardingAsync(IntPtr mainHwnd)
        {
            var overlay = GetField<WetInkOverlayWindow>(_window, "_winRTInkOverlay");
            Check(overlay != null && overlay.IsHostedInNativeWindow,
                "WinRT ink must be hosted in the native D3D11 composition window");
            var button = new BoardToolbarButton
            {
                Width = 60,
                Height = 50,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var borderProbe = new Border
            {
                Width = 44,
                Height = 44,
                Background = Brushes.White
            };
            var buttonProbe = new Button
            {
                Width = 60,
                Height = 44,
                Content = "probe"
            };
            _window.BlackboardCenterSidePanel.Children.Add(button);
            _window.BlackboardCenterSidePanel.Children.Add(borderProbe);
            _window.BlackboardCenterSidePanel.Children.Add(buttonProbe);
            _window.UpdateLayout();
            await PumpForAsync(40);

            int down = 0;
            int up = 0;
            int borderDown = 0;
            int standardClick = 0;
            MouseButtonEventHandler onDown = (_, _) => down++;
            MouseButtonEventHandler onUp = (_, _) => up++;
            MouseButtonEventHandler onBorderDown = (_, _) => borderDown++;
            RoutedEventHandler onClick = (_, _) => standardClick++;
            button.ButtonMouseDown += onDown;
            button.ButtonMouseUp += onUp;
            borderProbe.MouseLeftButtonDown += onBorderDown;
            buttonProbe.Click += onClick;
            try
            {
                await ForwardProbeClickAsync(button, mainHwnd, overlay,
                    "BoardToolbarButton");
                await ForwardProbeClickAsync(borderProbe, mainHwnd, overlay,
                    "MouseLeftButtonDown Border");
                await ForwardProbeClickAsync(buttonProbe, mainHwnd, overlay,
                    "ButtonBase");
                Check(down == 1 && up == 1,
                    $"WinRT forwarded click did not reach board.pen: down={down}, up={up}");
                Check(borderDown == 1,
                    $"WinRT forwarded click did not reach MouseLeftButtonDown border: {borderDown}");
                Check(standardClick == 1,
                    $"WinRT forwarded click did not invoke standard button: {standardClick}");
            }
            finally
            {
                button.ButtonMouseDown -= onDown;
                button.ButtonMouseUp -= onUp;
                borderProbe.MouseLeftButtonDown -= onBorderDown;
                buttonProbe.Click -= onClick;
                _window.BlackboardCenterSidePanel.Children.Remove(button);
                _window.BlackboardCenterSidePanel.Children.Remove(borderProbe);
                _window.BlackboardCenterSidePanel.Children.Remove(buttonProbe);
                _window.UpdateLayout();
            }
        }

        private async Task ForwardProbeClickAsync(
            FrameworkElement probe,
            IntPtr mainHwnd,
            WetInkOverlayWindow overlay,
            string label)
        {
            Point screen = probe.PointToScreen(
                new Point(probe.ActualWidth / 2.0, probe.ActualHeight / 2.0));
            DependencyObject hit = _window.InputHitTest(
                _window.PointFromScreen(screen)) as DependencyObject;
            Check(IsWithin(hit, probe),
                $"WinRT {label} probe is not the top WPF hit target");
            var forwarder = new ChromeInputForwarder();
            IntPtr target = forwarder.ForwardDown(screen.X, screen.Y, mainHwnd, overlay);
            Check(target == mainHwnd,
                $"WinRT chrome forwarder targeted 0x{target.ToInt64():X}, expected main 0x{mainHwnd.ToInt64():X}");
            await PumpForAsync(50);
            forwarder.ForwardUp(screen.X, screen.Y);
            await PumpForAsync(70);
        }

        private async Task AssertQuickDrawNotClickThroughInCursorModeAsync()
        {
            MainWindow.Settings.Canvas.WetInkBackend = WetInkBackend.WpfInkCanvas;
            MainWindow.Settings.Canvas.UseWinRTInk = false;
            MainWindow.Settings.Input.InputProvider = InkInputProvider.Wpf;
            MainWindow.Settings.Input.UseRawInputStack = false;
            MainWindow.Settings.RandSettings.EnableQuickDraw = true;
            SetField(_window, "_currentMode", 0);
            SetField(_window, "_currentToolMode", "cursor");
            SetField(_window, "penType", 0);
            _window.SyncWinRTInkPipelineWithLogicalTool();
            _window.GridTransparencyFakeBackground.Background = Brushes.Transparent;
            _window.GridTransparencyFakeBackground.Opacity = 0;
            _window.GridBackgroundCover.Visibility = Visibility.Collapsed;
            _window.ViewboxFloatingBar.Visibility = Visibility.Visible;
            _window.ShowQuickDrawFloatingButton();
            _window.SetTransparentHitThrough();
            _window.UpdateLayout();
            await PumpForAsync(120);

            var quickDraw = _window.QuickDrawFloatingButton;
            var quickDrawHost = _window.QuickDrawHostWindow;
            Check(quickDraw != null && quickDraw.Visibility == Visibility.Visible
                  && quickDraw.ActualWidth > 20 && quickDraw.ActualHeight > 20,
                "Quick draw floating button is not visible in cursor mode");
            Check(quickDrawHost != null && quickDrawHost.IsVisible
                  && quickDrawHost.AllowsTransparency
                  && !quickDrawHost.IsUsingWindowChromeRendering,
                "Quick draw must live in its own compact layered host window");
            IntPtr mainHwnd = new WindowInteropHelper(_window).Handle;
            IntPtr quickDrawHostHwnd = new WindowInteropHelper(quickDrawHost).Handle;
            Check(quickDrawHostHwnd != IntPtr.Zero && quickDrawHostHwnd != mainHwnd,
                "Quick draw host must have an independent HWND");
            Check(Window.GetWindow(quickDraw) == quickDrawHost
                  && quickDrawHost.ActualWidth <= _window.ActualWidth / 2
                  && quickDrawHost.ActualHeight <= _window.ActualHeight / 2,
                "Quick draw host must be tightly sized to the overlay instead of full-screen");

            Point screen = quickDraw.PointToScreen(
                new Point(quickDraw.ActualWidth - 12, quickDraw.ActualHeight / 2.0));
            IntPtr hitWindow = WindowFromPoint(new NativePoint
            {
                X = (int)Math.Round(screen.X),
                Y = (int)Math.Round(screen.Y)
            });
            Check(GetAncestor(hitWindow, GaRoot) == quickDrawHostHwnd,
                $"OS hit testing did not select the quick draw host HWND (main=0x{mainHwnd.ToInt64():X}, " +
                $"host=0x{quickDrawHostHwnd.ToInt64():X}, hit=0x{hitWindow.ToInt64():X} " +
                $"{DescribeWindow(hitWindow)}, point=({screen.X:F0},{screen.Y:F0}), " +
                $"hostRect=0x{quickDrawHostHwnd.ToInt64():X}:{WindowRect(quickDrawHostHwnd)}, " +
                $"hostStyle=0x{GetWindowLong(quickDrawHostHwnd, -20):X8}, " +
                $"opacity=(host {quickDrawHost.Opacity:F2}, control {quickDraw.Opacity:F2}), " +
                $"rendered={quickDraw.IsVisible}/{quickDraw.ActualWidth:F0}x{quickDraw.ActualHeight:F0})");

            _window.DynamicNotification.RefreshTheme(false);
            InvokePrivate(_window, "ApplyDynamicNotificationPlacement", new object[] { null });
            _window.DynamicNotification.Show(new NotificationMessage
            {
                Id = "host-hit-test",
                Type = NotificationMessageType.Reminder,
                Level = NotificationMessageLevel.Normal,
                Title = "Host hit test",
                Summary = "Clickable notification",
                DisplaySeconds = 30
            });
            await PumpForAsync(260);

            var notification = _window.DynamicNotification;
            var notificationHost = _window.DynamicNotificationHostWindow;
            Check(notification.Visibility == Visibility.Visible
                  && notification.ActualWidth > 100 && notification.ActualHeight > 20,
                "Dynamic notification did not become visible");
            Check(notificationHost != null && notificationHost.IsVisible
                  && notificationHost.AllowsTransparency
                  && !notificationHost.IsUsingWindowChromeRendering,
                "Dynamic notification must live in its own compact layered host window");
            IntPtr notificationHostHwnd = new WindowInteropHelper(notificationHost).Handle;
            Check(notificationHostHwnd != IntPtr.Zero
                  && notificationHostHwnd != mainHwnd
                  && Window.GetWindow(notification) == notificationHost,
                "Dynamic notification host must have an independent HWND");
            Point notificationPoint = notification.RootBorder.PointToScreen(
                new Point(notification.RootBorder.ActualWidth / 2,
                    notification.RootBorder.ActualHeight / 2));
            IntPtr notificationHit = WindowFromPoint(new NativePoint
            {
                X = (int)Math.Round(notificationPoint.X),
                Y = (int)Math.Round(notificationPoint.Y)
            });
            Check(GetAncestor(notificationHit, GaRoot) == notificationHostHwnd,
                $"OS hit testing did not select the dynamic notification host HWND " +
                $"(host=0x{notificationHostHwnd.ToInt64():X}, hit=0x{notificationHit.ToInt64():X})");
            InvokePrivate(notification, "Close");
            await PumpForAsync(240);
        }

        private static bool IsWithin(DependencyObject hit, DependencyObject ancestor)
        {
            for (DependencyObject current = hit; current != null;
                 current = VisualTreeHelper.GetParent(current)
                           ?? (current as FrameworkElement)?.Parent as DependencyObject)
            {
                if (ReferenceEquals(current, ancestor)) return true;
            }
            return false;
        }

        private static async Task PumpForAsync(int milliseconds)
        {
            await Task.Delay(milliseconds);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }

        private static async Task WaitForAsync(Func<bool> predicate, string message)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow < deadline)
            {
                if (predicate()) return;
                await Task.Delay(50);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            Check(predicate(), message);
        }

        private static T GetField<T>(object instance, string name)
        {
            FieldInfo field = instance.GetType().GetField(name, InstanceMembers);
            Check(field != null, $"Missing field {name}");
            return (T)field.GetValue(instance);
        }

        private static void SetField(object instance, string name, object value)
        {
            FieldInfo field = instance.GetType().GetField(name, InstanceMembers);
            Check(field != null, $"Missing field {name}");
            field.SetValue(instance, value);
        }

        private static object InvokePrivate(object instance, string name, params object[] args)
        {
            MethodInfo method = instance.GetType().GetMethod(name, InstanceMembers);
            Check(method != null, $"Missing method {name}");
            return method.Invoke(instance, args);
        }

        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private const uint GaRoot = 2;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hwnd,
            IntPtr insertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(NativePoint point);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        private static uint GetWindowPid(IntPtr hwnd, out uint threadId)
        {
            uint pid;
            threadId = GetWindowThreadProcessId(hwnd, out pid);
            return pid;
        }

        private static string DescribeWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "<null>";
            var className = new System.Text.StringBuilder(128);
            var title = new System.Text.StringBuilder(128);
            GetClassName(hwnd, className, className.Capacity);
            GetWindowText(hwnd, title, title.Capacity);
            uint pid = GetWindowPid(hwnd, out _);
            return $"pid={pid} class='{className}' title='{title}' style=0x{GetWindowLong(hwnd, -20):X8}";
        }

        private static string WindowRect(IntPtr hwnd)
        {
            return GetWindowRect(hwnd, out RECT rect)
                ? $"({rect.left},{rect.top})-({rect.right},{rect.bottom})"
                : "<failed>";
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder className, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder title, int maxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }
}
