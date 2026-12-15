using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private async Task WindowCases()
        {
            foreach (ToolbarPosition position in Enum.GetValues<ToolbarPosition>())
                foreach (int preset in new[] { 0, 1, 2 })
                    await Case($"fold and unfold / {position} / preset {preset}", () => FoldRoundTrip(position, preset, true));
            await Case("animations disabled: fold and unfold", () => FoldRoundTrip(ToolbarPosition.Right, 1, false));
            await Case("instant startup fold and folded placement veto", async () =>
            {
                await Prepare();
                var trace = await Record("instant fold", () => _window.FoldFloatingBar(null, instant: true), () => Bar.Y, () => Idle);
                Travel(trace, trace.First(), trace.Last(), false, "instant fold", 1);
                _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
                _window.ShowFloatingBar(FloatingBarPlacement.PptExpanded);
                await Hold("folded placement veto", () => Folded());
            });
            foreach (bool lastFold in new[] { false, true })
                await Case($"interrupted fold: last request = {(lastFold ? "fold" : "unfold")}", async () =>
                {
                    await Prepare();
                    double start = Bar.Y;
                    var pending = _window.FoldFloatingBar(_window);
                    await Until("fold in flight", () => !pending.IsCompleted && Bar.Y > start + 2);
                    await _window.UnFoldFloatingBar(_window);
                    if (lastFold) await _window.FoldFloatingBar(_window);
                    await pending.WaitAsync(Deadline);
                    await Until("last request settled", () => Idle);
                    await Hold("last request retained", () => { if (lastFold) Folded(); else Expanded(); });
                });
            await Case("thorough hide and restore window", async () =>
            {
                await Prepare();
                MainWindow.Settings.Automation.ThoroughlyHideWhenFolded = true;
                await _window.FoldFloatingBar(null).WaitAsync(Deadline);
                Check(!_window.IsVisible && !_window.FloatingToolbarWindowInstance.IsVisible, "both windows must be hidden");
                await _window.UnFoldFloatingBar(_window).WaitAsync(Deadline);
                await Until("restore windows", () => Idle && _window.IsVisible && _window.FloatingToolbarWindowInstance.IsVisible);
                await Hold("restored", Expanded);
            });
            await Case("PPT disconnect restores desktop toolbar opacity", async () =>
            {
                await Prepare();
                MainWindow.Settings.Appearance.ViewboxFloatingBarOpacityValue = 0.82;
                MainWindow.Settings.Appearance.ViewboxFloatingBarOpacityInPPTValue = 0.31;
                _window.IsInPPTPresentationMode = true;
                _window.ApplyFloatingBarOpacityForCurrentMode();
                Near(0.31, _window.ViewboxFloatingBar.Opacity, "PPT toolbar opacity");

                var pptUi = new PPTUIManager(_window);
                pptUi.UpdateConnectionStatus(false);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Check(!_window.IsInPPTPresentationMode, "PPT mode should be cleared on disconnect");
                Near(0.82, _window.ViewboxFloatingBar.Opacity, "desktop toolbar opacity after PPT disconnect");
            });
            await Case("whiteboard suppresses the PPT navigation layer", async () =>
            {
                await Prepare();
                _window.IsInPPTPresentationMode = true;
                _window.currentMode = 1;
                _window.LeftBottomPanelForPPTNavigation.Visibility = Visibility.Visible;
                _window.RightBottomPanelForPPTNavigation.Visibility = Visibility.Visible;
                _window.LeftSidePanelForPPTNavigation.Visibility = Visibility.Visible;
                _window.RightSidePanelForPPTNavigation.Visibility = Visibility.Visible;

                var pptUi = new PPTUIManager(_window);
                pptUi.UpdateNavigationPanelsVisibility();
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Check(_window.LeftBottomPanelForPPTNavigation.Visibility == Visibility.Collapsed,
                    "left-bottom PPT navigation leaked above the whiteboard");
                Check(_window.RightBottomPanelForPPTNavigation.Visibility == Visibility.Collapsed,
                    "right-bottom PPT navigation leaked above the whiteboard");
                Check(_window.LeftSidePanelForPPTNavigation.Visibility == Visibility.Collapsed,
                    "left-side PPT navigation leaked above the whiteboard");
                Check(_window.RightSidePanelForPPTNavigation.Visibility == Visibility.Collapsed,
                    "right-side PPT navigation leaked above the whiteboard");
            });
            await Case("external presentation session owns presentation UI state", async () =>
            {
                await Prepare();
                int activated = 0;
                int ended = 0;

                bool began = _window.BeginExternalPresentationSession(
                    "pdf:window-cases",
                    2,
                    5,
                    () => activated++);
                Check(began, "external presentation session was rejected");
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Check(_window.PptLifecyclePhase == PptPresentationPhase.Active,
                    "external presentation did not reach Active");
                Check(_window.PptPresentationKind == PptPresentationKind.External,
                    "external presentation used the wrong lifecycle kind");
                Check(_window.IsInPPTPresentationMode, "external presentation did not enter PPT UI mode");
                Check(activated == 1, "external presentation activation callback ran incorrectly");

                await _window.EndExternalPresentationSessionAsync(
                    "pdf:window-cases",
                    () => ended++);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Check(_window.PptLifecyclePhase == PptPresentationPhase.Idle,
                    "external presentation did not return to Idle");
                Check(_window.PptPresentationKind == PptPresentationKind.None,
                    "external presentation kind leaked after exit");
                Check(!_window.IsInPPTPresentationMode,
                    "external presentation left PPT UI mode enabled");
                Check(ended == 1, "external presentation cleanup callback ran incorrectly");
            });
            await Case("cursor recovery restores click-through after stale annotation state", async () =>
            {
                await Prepare();
                _window.SetAnnotationModeFromAutomation(true);
                _window.GridTransparencyFakeBackground.Visibility = Visibility.Visible;
                _window.GridTransparencyFakeBackground.Opacity = 1;
                _window.GridTransparencyFakeBackground.Background = System.Windows.Media.Brushes.White;
                _window.SetTransparentNotHitThrough();

                _window.SetAnnotationModeFromAutomation(false);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Check(_window.TransparentHitTestState.Contains("passThrough=True"),
                    "cursor recovery left the main window non-click-through");
                Check(!_window.inkCanvas.IsHitTestVisible ||
                      _window.inkCanvas.Visibility != Visibility.Visible,
                    "cursor recovery left the ink canvas intercepting pointer input");
                Check(_window.GridTransparencyFakeBackground.Background == System.Windows.Media.Brushes.Transparent,
                    "cursor recovery left the annotation background visible");
            });
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ChromeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ChromeMonitorInfo
        {
            public int Size;
            public ChromeRect Monitor;
            public ChromeRect Work;
            public int Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref ChromeMonitorInfo info);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        private async Task HandySettingsMaximizeAndRestore()
        {
            var settingsWindow = new HandySettingsWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Opacity = 0
            };

            try
            {
                settingsWindow.Show();
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                settingsWindow.WindowState = WindowState.Maximized;
                await Until("settings window maximized",
                    () => settingsWindow.WindowState == WindowState.Maximized && settingsWindow.IsLoaded);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.Loaded);

                var hwnd = new WindowInteropHelper(settingsWindow).Handle;
                Check(hwnd != IntPtr.Zero, "settings window has no HWND");

                await Hold("maximized Handy window geometry", () =>
                {
                    var monitor = MonitorFromWindow(hwnd, 2);
                    Check(monitor != IntPtr.Zero, "MonitorFromWindow failed");
                    var info = new ChromeMonitorInfo { Size = Marshal.SizeOf<ChromeMonitorInfo>() };
                    Check(GetMonitorInfo(monitor, ref info), "GetMonitorInfo failed");
                    var expectedPadding = HandyControl.Tools.WindowHelper.WindowMaximizedPadding;
                    Near(expectedPadding.Left, settingsWindow.Padding.Left, "maximized padding left");
                    Near(expectedPadding.Top, settingsWindow.Padding.Top, "maximized padding top");
                    Near(expectedPadding.Right, settingsWindow.Padding.Right, "maximized padding right");
                    Near(expectedPadding.Bottom, settingsWindow.Padding.Bottom, "maximized padding bottom");

                    var contentOrigin = settingsWindow.PointToScreen(
                        new Point(settingsWindow.Padding.Left, settingsWindow.Padding.Top));
                    var contentEnd = settingsWindow.PointToScreen(new Point(
                        settingsWindow.ActualWidth - settingsWindow.Padding.Right,
                        settingsWindow.ActualHeight - settingsWindow.Padding.Bottom));
                    Near(info.Work.Left, contentOrigin.X, "maximized content left", 1);
                    Near(info.Work.Top, contentOrigin.Y, "maximized content top", 1);
                    Near(info.Work.Right, contentEnd.X, "maximized content right", 1);
                    Near(info.Work.Bottom, contentEnd.Y, "maximized content bottom", 1);
                    Near(56, settingsWindow.NonClientAreaHeight, "maximized caption height");

                    var chrome = WindowChrome.GetWindowChrome(settingsWindow);
                    Check(chrome != null, "settings window lost WindowChrome");
                    Check(!chrome.UseAeroCaptionButtons,
                        "WindowChrome still draws native Aero caption buttons");
                    Check(chrome.NonClientFrameEdges == NonClientFrameEdges.None,
                        "WindowChrome still reserves native frame edges");
                    Near(0, chrome.CornerRadius.TopLeft + chrome.CornerRadius.TopRight +
                        chrome.CornerRadius.BottomLeft + chrome.CornerRadius.BottomRight,
                        "WindowChrome native corner radius");
                    Near(56, chrome.CaptionHeight, "WindowChrome caption height");
                    Near(0, chrome.ResizeBorderThickness.Left + chrome.ResizeBorderThickness.Top +
                        chrome.ResizeBorderThickness.Right + chrome.ResizeBorderThickness.Bottom,
                        "maximized resize border");
                    Check(settingsWindow.WindowStyle == WindowStyle.SingleBorderWindow,
                        "Handy window lost the native style needed by DWM");
                    Check(settingsWindow.ShowNonClientArea,
                        "HandyControls custom title bar was disabled");
                    int style = GetWindowLong(hwnd, -16);
                    Check((style & 0x00C00000) == 0x00C00000,
                        $"native WS_CAPTION missing for DWM animation: 0x{style:X8}");
                    Check((style & 0x00040000) == 0x00040000,
                        $"native WS_THICKFRAME missing for DWM animation: 0x{style:X8}");
                });

                Check(Ink_Canvas.Helpers.WindowBackdropHelper.IsLegacyAccentApplied(settingsWindow),
                    "legacy backdrop was not active before restore");
                settingsWindow.WindowState = WindowState.Normal;
                await Task.Delay(700);
                Check(Ink_Canvas.Helpers.WindowBackdropHelper.IsLegacyAccentApplied(settingsWindow),
                    "legacy backdrop was not restored after leaving maximized state");
            }
            finally
            {
                settingsWindow.Close();
            }
        }

        private void Folded()
        {
            Check(_window.isFloatingBarFolded && !Bar.IntersectsWith(Viewport), $"folded bar {Bar} inside viewport {Viewport}");
            Check(_window.LeftSidePanel.IsVisible && _window.RightSidePanel.IsVisible, "both handles must remain visible");
            Near(-10, _window.LeftSidePanel.Margin.Left, "left peek");
            Near(-10, _window.RightSidePanel.Margin.Right, "right peek");
            Check(CanHit(_window.LeftSidePanel, _window) && CanHit(_window.RightSidePanel, _window), "both peek handles must be clickable");
        }

        private void Expanded()
        {
            Check(!_window.isFloatingBarFolded && _window.ViewboxFloatingBar.IsVisible && Bar.IntersectsWith(Viewport), $"expanded bar {Bar} outside viewport {Viewport}");
            Check(CanHit(_window.BorderFloatingBarMoveControls, Root), "expanded handle cannot be clicked");
            Check(!_window.LeftSidePanel.IsVisible && !_window.RightSidePanel.IsVisible && !_window.LeftUnFoldButtonQuickPanel.IsVisible &&
                !_window.RightUnFoldButtonQuickPanel.IsVisible, "side handles and quick panels must be hidden after unfolding");
        }

        private async Task FoldRoundTrip(ToolbarPosition position, int preset, bool animate)
        {
            await Prepare(position, animate, preset);
            bool vertical = position == ToolbarPosition.Top || position == ToolbarPosition.Bottom;
            double Coordinate() => vertical ? Bar.X : Bar.Y;
            var home = Bar;
            // 侧栏在收起时 Collapsed，实际宽度不可靠；用布局边距加上渲染偏移读两侧距边的视觉距离。
            (double bar, double left, double right) State() => (Coordinate(), VisualEdge(_window.LeftSidePanel, false),
                VisualEdge(_window.RightSidePanel, true));
            foreach (bool fold in new[] { true, false })
            {
                var frames = await Record(fold ? "fold" : "unfold", () => fold ? _window.FoldFloatingBar(_window) : _window.UnFoldFloatingBar(_window), State, () => Idle);
                var from = frames.First();
                var to = frames.Last();
                Travel(frames.Select(f => f.bar), from.bar, to.bar, animate, "bar", 1);
                Travel(frames.Select(f => f.left), from.left, fold ? -10 : -50, animate, "left handle");
                Travel(frames.Select(f => f.right), from.right, fold ? -10 : -50, animate, "right handle");
                await Hold("geometry after completion", () =>
                {
                    if (fold) Folded(); else { Expanded(); Near(home.X, Bar.X, "home X", 1); Near(home.Y, Bar.Y, "home Y", 1); }
                    foreach (var part in new FrameworkElement[] { _window.ViewboxFloatingBar, _window.LeftSidePanel, _window.RightSidePanel })
                        Check(part.RenderTransform.Value.IsIdentity, $"{part.Name}: residual translation {part.RenderTransform.Value}");
                });
            }
        }
    }
}
