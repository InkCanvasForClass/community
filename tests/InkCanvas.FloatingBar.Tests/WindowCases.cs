using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews.Helpers;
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
                var trace = await Record("instant fold", () => _window.FoldFloatingBar(null, instant: true), () => OwnerBar.Y, () => Idle);
                Travel(trace, trace.First(), trace.Last(), false, "instant fold", 1);
                _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
                _window.ShowFloatingBar(FloatingBarPlacement.PptExpanded);
                await Hold("folded placement veto", () => Folded());
            });
            foreach (bool lastFold in new[] { false, true })
                await Case($"interrupted fold: last request = {(lastFold ? "fold" : "unfold")}", async () =>
                {
                    await Prepare();
                    double start = OwnerBar.Y;
                    var pending = _window.FoldFloatingBar(_window);
                    await Until("fold in flight", () => !pending.IsCompleted && OwnerBar.Y > start + 2);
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
            await Case("hide button: entire interface keeps legacy behavior", HideButtonEntireInterface);
            await Case("hide button: toolbar-only preserves annotation and PPT controls", HideButtonToolbarOnly);
            await Case("floating bar shadow is a separate click-through window", FloatingBarShadowWindow);
            await Case("floating bar shadow follows motion without yielding", FloatingBarShadowMotion);
            await Case("floating bar shadow follows layout changes", FloatingBarShadowLayoutFollow);
            await Case("shadow mask keeps silhouette interior transparent", ShadowMaskKeepsInteriorTransparent);
            await Case("minimized timer keeps layered per-pixel transparency", MinimizedTimerWindowTransparency);
            await Case("opaque rounded window uses native rounded clipping", OpaqueRoundedWindowShape);
            await Case("legacy rounded window falls back to a full-window region", LegacyRoundedWindowRegion);
            await Case("rounded dialogs use native corners without layered windows", RoundedDialogsUseNativeCorners);
            await Case("windows loader critical-error dialogs stay suppressed", WindowsLoaderDialogsSuppressed);
            await Case("screen chrome shadows use separate click-through window", ScreenChromeShadows);
            await Case("side panel shadow follows visibility and transforms", SidePanelShadow);
            await Case("whiteboard popup shadow uses click-through window", WhiteboardPopupShadow);
            await Case("liquid glass bar shadow is external", LiquidGlassBarShadow);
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
            await Case("cursor mode drops unused global mouse hook", async () =>
            {
                await Prepare();
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                string state = _window.TransparentHitTestState;
                Check(state.Contains("passThrough=True"),
                    $"cursor mode did not restore click-through: {state}");
                Check(state.Contains("regions=False") && state.Contains("hook=False"),
                    $"cursor mode kept an unused global mouse hook installed: {state}");

                try
                {
                    _window.SetCursorAwareHitRegionsAvailable(true);
                    state = _window.TransparentHitTestState;
                    Check(state.Contains("regions=True") && state.Contains("hook=True"),
                        $"cursor-aware overlay did not arm the mouse hook: {state}");
                }
                finally
                {
                    _window.SetCursorAwareHitRegionsAvailable(false);
                }
                state = _window.TransparentHitTestState;
                Check(state.Contains("regions=False") && state.Contains("hook=False"),
                    $"hiding the last cursor-aware overlay left the hook installed: {state}");
            });
            await Case("annotation mode keeps main window non-occluding for lower windows", async () =>
            {
                await Prepare();
                IntPtr hwnd = new WindowInteropHelper(_window).Handle;
                Check(hwnd != IntPtr.Zero, "main window handle missing");

                const int WsExTransparent = 0x00000020;
                const int WsExToolWindow = 0x00000080;
                const int WsExLayered = 0x00080000;

                _window.SetTransparentNotHitThrough();
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                int annotationStyle = GetWindowLong(hwnd, -20);
                Check((annotationStyle & WsExTransparent) == 0,
                    "annotation mode should not be click-through");
                Check((annotationStyle & WsExToolWindow) != 0,
                    "annotation mode is missing WS_EX_TOOLWINDOW and can freeze lower windows");
                if (DwmCompositionHelper.IsCompositionEnabled())
                {
                    Check(_window.IsUsingWindowChromeRendering,
                        "main window unexpectedly fell back from WindowChrome rendering");
                    Check(!_window.AllowsTransparency,
                        "WindowChrome main window enabled AllowsTransparency");
                    var chrome = WindowChrome.GetWindowChrome(_window);
                    Check(chrome != null
                          && chrome.GlassFrameThickness == WindowChrome.GlassFrameCompleteThickness,
                        "WindowChrome main window lost its DWM glass frame");
                    Check((annotationStyle & WsExLayered) != 0,
                        "annotation WindowChrome window lost WS_EX_LAYERED");
                }

                _window.SetTransparentHitThrough();
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                int passThroughStyle = GetWindowLong(hwnd, -20);
                Check((passThroughStyle & (WsExTransparent | WsExToolWindow | WsExLayered))
                      == (WsExTransparent | WsExToolWindow | WsExLayered),
                    "click-through state lost layered/tool-window style");
            });
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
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

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLayeredWindowAttributes(
            IntPtr hwnd, out uint colorKey, out byte alpha, out uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hwnd, out ChromeRect rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hwnd, out ChromeRect rect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern int GetRgnBox(IntPtr region, out ChromeRect box);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(
            IntPtr hwnd, int attribute, out int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(
            IntPtr hwnd, int attribute, out ChromeRect value, int size);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(
            IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint SetErrorMode(uint mode);

        private static bool IsWindowAbove(IntPtr upper, IntPtr lower)
        {
            const uint GwHwndPrev = 3;
            IntPtr current = lower;
            for (int i = 0; i < 256; i++)
            {
                current = GetWindow(current, GwHwndPrev);
                if (current == IntPtr.Zero) return false;
                if (current == upper) return true;
            }
            return false;
        }

        private static bool SameWindowRect(ChromeRect a, ChromeRect b)
            => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

        private static bool RectNear(Rect expected, Rect actual, double tolerance)
            => Math.Abs(expected.Left - actual.Left) <= tolerance
               && Math.Abs(expected.Top - actual.Top) <= tolerance
               && Math.Abs(expected.Right - actual.Right) <= tolerance
               && Math.Abs(expected.Bottom - actual.Bottom) <= tolerance;

        private static void CheckClickThroughShadowWindow(
            IntPtr host,
            IntPtr shadow,
            IntPtr owner,
            string label)
        {
            Check(host != IntPtr.Zero && shadow != IntPtr.Zero && owner != IntPtr.Zero,
                $"{label}: missing window handle");
            const int WsExTransparent = 0x00000020;
            const int WsExToolWindow = 0x00000080;
            const int WsExLayered = 0x00080000;
            const int WsExNoActivate = 0x08000000;
            int exStyle = GetWindowLong(shadow, -20);
            Check((exStyle & (WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate))
                  == (WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate),
                $"{label}: shadow window is not layered click-through: 0x{exStyle:X8}");
            // 这几个样式同时决定下层窗口的遮挡判断：缺了它们，透明阴影会被视为不透明块。

            ChromeRect hostRect = default;
            ChromeRect shadowRect = default;
            Check(GetWindowRect(host, out hostRect)
                  && GetWindowRect(shadow, out shadowRect),
                $"{label}: failed to read host/shadow bounds");
            Check(SameWindowRect(hostRect, shadowRect),
                $"{label}: shadow bounds differ from host bounds");
            Check(IsWindowAbove(host, shadow),
                $"{label}: shadow is not directly below the host window");
            Check(IsWindowAbove(shadow, owner),
                $"{label}: shadow is not above the owner window "
                + $"(topmost host/shadow/owner={((GetWindowLong(host, -20) & 8) != 0)}/"
                + $"{((GetWindowLong(shadow, -20) & 8) != 0)}/"
                + $"{((GetWindowLong(owner, -20) & 8) != 0)})");
        }

        private static (FrameworkElement Element, System.Windows.Controls.Panel Parent, int Index)[]
            CaptureElementLocations(IEnumerable<FrameworkElement> elements)
        {
            return elements.Select(element =>
            {
                var parent = element?.Parent as System.Windows.Controls.Panel;
                int index = parent != null && element != null
                    ? parent.Children.IndexOf(element)
                    : -1;
                return (element, parent, index);
            }).ToArray();
        }

        private static void RestoreElementLocations(
            (FrameworkElement Element, System.Windows.Controls.Panel Parent, int Index)[] locations)
        {
            foreach (var location in locations)
            {
                if (location.Element == null || location.Parent == null) continue;
                if (ReferenceEquals(location.Element.Parent, location.Parent)) continue;
                if (location.Element.Parent is System.Windows.Controls.Panel currentParent)
                    currentParent.Children.Remove(location.Element);
                int index = Math.Min(
                    Math.Max(0, location.Index),
                    location.Parent.Children.Count);
                location.Parent.Children.Insert(index, location.Element);
            }
        }

        private static void RestoreWindowVisibility(Window window, bool wasVisible)
        {
            if (window == null) return;
            if (wasVisible)
            {
                if (!window.IsVisible) window.Show();
            }
            else if (window.IsVisible)
            {
                window.Hide();
            }
        }

        private async Task FloatingBarShadowWindow()
        {
            await Prepare();
            var window = _window.FloatingToolbarWindowInstance;

            await Until("separate click-through shadow window", () =>
            {
                var toolbar = new WindowInteropHelper(window).Handle;
                var shadow = window.FloatingBarShadowHandle;
                Check(toolbar != IntPtr.Zero && shadow != IntPtr.Zero, "shadow window has no HWND");
                const int WsExTransparent = 0x00000020;
                const int WsExToolWindow = 0x00000080;
                const int WsExLayered = 0x00080000;
                const int WsExNoActivate = 0x08000000;
                int exStyle = GetWindowLong(shadow, -20);
                Check((exStyle & (WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate))
                      == (WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate),
                    $"shadow window is not layered click-through: 0x{exStyle:X8}");
                Check(window.IsFloatingBarShadowActive, "shadow window is not active");
                Check(window.StackPanelFloatingBarRoot.Effect == null,
                    "bar still draws its own semi-transparent shadow inside the content window");
                ChromeRect toolbarRect = default;
                ChromeRect shadowRect = default;
                Check(GetWindowRect(toolbar, out toolbarRect)
                      && GetWindowRect(shadow, out shadowRect),
                    "failed to read shadow/toolbar window bounds");
                Check(toolbarRect.Left == shadowRect.Left && toolbarRect.Top == shadowRect.Top
                      && toolbarRect.Right == shadowRect.Right && toolbarRect.Bottom == shadowRect.Bottom,
                    $"shadow window is not aligned with the toolbar window: "
                    + $"toolbar=({toolbarRect.Left},{toolbarRect.Top},{toolbarRect.Right},{toolbarRect.Bottom}) "
                    + $"shadow=({shadowRect.Left},{shadowRect.Top},{shadowRect.Right},{shadowRect.Bottom})");
                Check(IsWindowAbove(toolbar, shadow),
                    "click-through shadow window is not directly below the toolbar window");
                var owner = new WindowInteropHelper(_window).Handle;
                Check(owner != IntPtr.Zero && IsWindowAbove(shadow, owner),
                    "shadow window is not above the owner window");
                return true;
            });

            ChromeRect ReadRect(IntPtr handle)
            {
                Check(GetWindowRect(handle, out ChromeRect rect),
                    $"failed to read window bounds: 0x{handle.ToInt64():X}");
                return rect;
            }

            static bool SameRect(ChromeRect a, ChromeRect b)
                => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

            var toolbar = new WindowInteropHelper(window).Handle;
            var shadow = window.FloatingBarShadowHandle;
            var owner = new WindowInteropHelper(_window).Handle;
            ChromeRect initialRect = ReadRect(toolbar);
            double initialWidth = double.IsFinite(window.Width) ? window.Width : window.ActualWidth;
            double initialHeight = double.IsFinite(window.Height) ? window.Height : window.ActualHeight;

            try
            {
                MainWindow.Settings.Appearance.EnableFloatingBarShadow = false;
                _window.ApplyFloatingBarShadow();
                Check(!window.IsFloatingBarShadowActive,
                    "shadow window stayed visible after disabling shadow");

                MainWindow.Settings.Appearance.EnableFloatingBarShadow = true;
                _window.ApplyFloatingBarShadow();
                await Until("shadow restores after re-enable",
                    () => window.IsFloatingBarShadowActive);

                window.Hide();
                await Until("shadow hides with the toolbar",
                    () => !window.IsFloatingBarShadowActive);
                window.Show();
                await Until("shadow returns with the toolbar", () =>
                    window.IsFloatingBarShadowActive
                    && SameRect(ReadRect(toolbar), ReadRect(shadow)));
                Check(IsWindowAbove(toolbar, shadow) && IsWindowAbove(shadow, owner),
                    "shadow lost its window order after hide/show");

                window.SetBarWindowPosition(initialRect.Left + 29, initialRect.Top - 17);
                await Until("shadow follows toolbar movement", () =>
                {
                    var toolbarRect = ReadRect(toolbar);
                    var shadowRect = ReadRect(shadow);
                    return toolbarRect.Left == initialRect.Left + 29
                        && toolbarRect.Top == initialRect.Top - 17
                        && SameRect(toolbarRect, shadowRect);
                });
                Check(IsWindowAbove(toolbar, shadow) && IsWindowAbove(shadow, owner),
                    "shadow lost its window order after movement");

                window.SetBarWindowPosition(initialRect.Left, initialRect.Top);
                await Until("shadow returns after toolbar movement restore", () =>
                {
                    var toolbarRect = ReadRect(toolbar);
                    var shadowRect = ReadRect(shadow);
                    return toolbarRect.Left == initialRect.Left
                        && toolbarRect.Top == initialRect.Top
                        && SameRect(toolbarRect, shadowRect);
                });

                int initialPixelWidth = initialRect.Right - initialRect.Left;
                int initialPixelHeight = initialRect.Bottom - initialRect.Top;
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.SetBarWindowSize(initialWidth + 24, initialHeight + 16);
                await Until("shadow follows toolbar resize", () =>
                {
                    var toolbarRect = ReadRect(toolbar);
                    var shadowRect = ReadRect(shadow);
                    return SameRect(toolbarRect, shadowRect)
                        && toolbarRect.Right - toolbarRect.Left > initialPixelWidth
                        && toolbarRect.Bottom - toolbarRect.Top > initialPixelHeight;
                });
                Check(IsWindowAbove(toolbar, shadow) && IsWindowAbove(shadow, owner),
                    "shadow lost its window order after resize");
                window.SetBarWindowSize(initialWidth, initialHeight);
                await Until("shadow returns after toolbar resize restore", () =>
                {
                    var toolbarRect = ReadRect(toolbar);
                    var shadowRect = ReadRect(shadow);
                    return SameRect(toolbarRect, shadowRect)
                        && toolbarRect.Right - toolbarRect.Left <= initialPixelWidth
                        && toolbarRect.Bottom - toolbarRect.Top <= initialPixelHeight;
                });
            }
            finally
            {
                if (!window.IsVisible) window.Show();
                window.SetBarWindowSize(initialWidth, initialHeight);
                window.SetBarWindowPosition(initialRect.Left, initialRect.Top);
                MainWindow.Settings.Appearance.EnableFloatingBarShadow = true;
                _window.ApplyFloatingBarShadow();
                window.EnsureAboveOwner();
            }
        }

        private async Task ShadowMaskKeepsInteriorTransparent()
        {
            await Prepare();
            var probe = new ClickThroughShadowWindow(_window)
            {
                Left = -10000,
                Top = -10000,
                Width = 2600,
                Height = 180,
                Opacity = 1
            };
            if (DwmCompositionHelper.IsCompositionEnabled())
            {
                Check(probe.IsUsingWindowChromeRendering,
                    "shadow window did not take the WindowChrome rendering path");
                Check(!probe.AllowsTransparency,
                    "WindowChrome shadow path still enabled AllowsTransparency");
                var chrome = WindowChrome.GetWindowChrome(probe);
                Check(chrome != null
                      && chrome.GlassFrameThickness == WindowChrome.GlassFrameCompleteThickness,
                    "shadow window did not configure complete DWM glass frame");
            }
            else
            {
                Check(probe.AllowsTransparency && !probe.IsUsingWindowChromeRendering,
                    "DWM-less fallback did not use AllowsTransparency");
            }
            try
            {
                probe.UpdateShadow(
                    new Geometry[] { new RectangleGeometry(new Rect(2300, 40, 220, 70), 8, 8) },
                    2600,
                    180,
                    16);
                probe.ShowShadow();
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.Render);
                var shadowHandle = probe.ShadowHandle;
                if (DwmCompositionHelper.IsCompositionEnabled())
                {
                    Check(GetLayeredWindowAttributes(
                            shadowHandle, out _, out byte layerAlpha, out uint layerFlags)
                          && (layerFlags & 0x00000002) != 0
                          && layerAlpha == 255,
                        "WindowChrome shadow window layered attributes were not initialized");
                }
                int styleBefore = GetWindowLong(shadowHandle, -20);
                SetWindowLong(shadowHandle, -20, styleBefore & ~0x00080000);
                int styleAfter = GetWindowLong(shadowHandle, -20);
                Check((styleAfter & (0x00000020 | 0x00080000))
                      == (0x00000020 | 0x00080000),
                    "WM_STYLECHANGING hook failed to preserve layered click-through style");
                probe.ShadowVisual.UpdateLayout();

                var bitmap = new RenderTargetBitmap(2600, 180, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(probe.ShadowVisual);

                byte Alpha(int x, int y)
                {
                    var pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                    return pixel[3];
                }

                Check(Alpha(2400, 75) == 0,
                    "shadow mask left the silhouette interior opaque");
                Check(Alpha(2292, 75) > 0,
                    "shadow mask removed the outer blur halo");
                Check(Alpha(2, 2) == 0,
                    "shadow blur leaked to the far window corner");
                Check(Alpha(2528, 75) > 0,
                    "shadow blurred past the WPF layout width cap was clipped");

                probe.UpdateShadows(
                    new[]
                    {
                        new ClickThroughShadowSpec(
                            new RectangleGeometry(new Rect(40, 40, 120, 70), 8, 8),
                            Colors.Black,
                            16,
                            0,
                            315,
                            0.6,
                            1),
                        new ClickThroughShadowSpec(
                            new RectangleGeometry(new Rect(300, 40, 120, 70), 8, 8),
                            Colors.Black,
                            8,
                            4,
                            270,
                            0.3,
                            0.8)
                    },
                    700,
                    180);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.Render);
                probe.ShadowVisual.UpdateLayout();
                Check(probe.LayerCount == 2, "multi-shadow update did not keep both layers");

                var multiBitmap = new RenderTargetBitmap(700, 180, 96, 96, PixelFormats.Pbgra32);
                multiBitmap.Render(probe.ShadowVisual);
                byte MultiAlpha(int x, int y)
                {
                    var pixel = new byte[4];
                    multiBitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                    return pixel[3];
                }

                Check(MultiAlpha(100, 75) == 0 && MultiAlpha(360, 75) == 0,
                    "multi-shadow mask leaked into either silhouette interior");
                Check(MultiAlpha(232, 75) == 0,
                    "multi-shadow masks overlapped in empty space");
                byte multiLeft = MultiAlpha(32, 75);
                byte multiRight = MultiAlpha(424, 75);
                Check(MultiAlpha(32, 75) > 0 && MultiAlpha(424, 75) > 0,
                    $"multi-shadow layers lost part of their outer halo (left={multiLeft}, right={multiRight})");

                probe.UpdateRoundedRectShadow(
                    new[]
                    {
                        new ClickThroughShadowRoundedRect(new Rect(40, 40, 160, 70), 8, 8)
                    },
                    320,
                    180,
                    16);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.Render);
                probe.ShadowVisual.UpdateLayout();

                Visual cachedEffectOwner = probe.RoundedShadowEffectOwner;
                object cachedEffect = probe.RoundedShadowEffect;
                var roundedBitmap = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
                roundedBitmap.Render(probe.ShadowVisual);
                byte[] firstRoundedPixel = new byte[4];
                roundedBitmap.CopyPixels(new Int32Rect(205, 75, 1, 1), firstRoundedPixel, 4, 0);
                Check(firstRoundedPixel[3] > 0, "rounded shadow lost its resize halo");

                probe.ShadowVisual.UpdateLayout();
                probe.UpdateRoundedRectShadow(
                    new[]
                    {
                        new ClickThroughShadowRoundedRect(new Rect(40, 40, 80, 70), 8, 8)
                    },
                    320,
                    180,
                    16);
                Check(!probe.HasPendingLayout,
                    "rounded shadow incremental update pushed the shadow window back into layout");
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.Render);
                probe.ShadowVisual.UpdateLayout();
                Check(ReferenceEquals(cachedEffectOwner, probe.RoundedShadowEffectOwner)
                      && ReferenceEquals(cachedEffect, probe.RoundedShadowEffect),
                    "rounded shadow incremental update rebuilt a cached visual or effect");

                var resizedBitmap = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
                resizedBitmap.Render(probe.ShadowVisual);
                byte[] oldHaloPixel = new byte[4];
                byte[] newHaloPixel = new byte[4];
                byte[] interiorPixel = new byte[4];
                resizedBitmap.CopyPixels(new Int32Rect(205, 75, 1, 1), oldHaloPixel, 4, 0);
                resizedBitmap.CopyPixels(new Int32Rect(125, 75, 1, 1), newHaloPixel, 4, 0);
                resizedBitmap.CopyPixels(new Int32Rect(80, 75, 1, 1), interiorPixel, 4, 0);
                Check(oldHaloPixel[3] == 0, "rounded shadow left stale halo pixels after shrinking");
                Check(newHaloPixel[3] > 0, "rounded shadow did not move its halo after shrinking");
                Check(interiorPixel[3] == 0, "rounded shadow mask leaked into the resized interior");
            }
            finally
            {
                probe.Close();
            }

            var fallback = new ClickThroughShadowWindow(_window, forceLayeredFallback: true);
            try
            {
                Check(fallback.AllowsTransparency && !fallback.IsUsingWindowChromeRendering,
                    "forced fallback did not use the layered AllowsTransparency path");
                Check(WindowChrome.GetWindowChrome(fallback) == null,
                    "forced fallback leaked WindowChrome settings");
            }
            finally
            {
                fallback.Close();
            }
        }

        private async Task ScreenChromeShadows()
        {
            var screen = _window.ScreenChromeWindowInstance;
            var notificationHostWindow = _window.DynamicNotificationHostWindow;
            var quickDrawHostWindow = _window.QuickDrawHostWindow;
            Window[] chromeWindows =
            {
                screen,
                _window.LeftSidePanelChromeWindowInstance,
                _window.RightSidePanelChromeWindowInstance
            };
            bool[] chromeWasVisible = chromeWindows
                .Select(window => window?.IsVisible == true)
                .ToArray();
            var originalLocations = CaptureElementLocations(new FrameworkElement[]
            {
                _window.FloatingbarUIForInkReplay,
                _window.LeftBottomPanelForPPTNavigation,
                _window.RightBottomPanelForPPTNavigation,
                _window.LeftSidePanelForPPTNavigation,
                _window.RightSidePanelForPPTNavigation,
                _window.PPTTimeCapsuleContainer,
                _window.PPTQuickPanelContainer,
                _window.DynamicNotification,
                _window.PPTEnhancedPreviewLoadingOverlay,
                _window.QuickDrawFloatingButton
            });

            _window.ShowScreenChromeWindow();
            _window.AdoptPassThroughChromeElements();
            await System.Windows.Threading.Dispatcher.Yield(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Prepare();
            var host = screen?.ShadowHost;
            var notificationShadowHost = notificationHostWindow?.ShadowHost;
            var quickDrawShadowHost = quickDrawHostWindow?.ShadowHost;
            Check(host != null, "screen chrome has no shadow host");
            Check(notificationHostWindow != null && notificationShadowHost != null,
                "dynamic notification has no independent compact host/shadow layer");
            Check(quickDrawHostWindow != null && quickDrawShadowHost != null,
                "quick-draw button has no independent compact host/shadow layer");
            Check(notificationHostWindow.AllowsTransparency
                  && !notificationHostWindow.IsUsingWindowChromeRendering
                  && quickDrawHostWindow.AllowsTransparency
                  && !quickDrawHostWindow.IsUsingWindowChromeRendering,
                "compact overlay hosts must use the layered per-pixel hit-test path");
            Check(Window.GetWindow(_window.DynamicNotification) == notificationHostWindow
                  && Window.GetWindow(_window.QuickDrawFloatingButton) == quickDrawHostWindow,
                "dynamic notification and quick-draw button must not remain in the main WindowChrome window");

            var bars = new[]
            {
                _window.LeftBottomPanelForPPTNavigation,
                _window.RightBottomPanelForPPTNavigation,
                _window.LeftSidePanelForPPTNavigation,
                _window.RightSidePanelForPPTNavigation
            };
            foreach (var bar in bars)
                Check(bar.ShadowTarget.Effect == null,
                    $"PPT nav bar {bar.Name} still renders its own shadow; "
                    + $"window={Window.GetWindow(bar)?.Title ?? "<none>"}, enabled={bar.IsShadowEnabled}");
            Check(_window.PPTTimeCapsule.MainCapsule.Effect == null,
                "PPT time capsule still renders its own shadow");
            Check(_window.PPTQuickPanel.ContentShellBorder.Effect == null
                  && _window.PPTQuickPanel.ArrowButtonBorder.Effect == null,
                "PPT quick panel still renders its own shadow");
            Check(_window.DynamicNotification.RootBorder.Effect == null,
                "dynamic notification still renders its own shadow");
            Check(_window.QuickDrawFloatingButton.RootBorder.Effect == null,
                "quick-draw button still renders its own shadow");

            var containers = new FrameworkElement[]
            {
                _window.PPTTimeCapsuleContainer,
                _window.PPTQuickPanelContainer
            };
            var savedVisibility = containers.Select(element => element.Visibility).ToArray();
            var savedBarVisibility = bars.Select(bar => bar.Visibility).ToArray();
            Visibility savedNotificationVisibility = _window.DynamicNotification.Visibility;
            Visibility savedQuickDrawVisibility = _window.QuickDrawFloatingButton.Visibility;
            double savedNotificationOpacity = _window.DynamicNotification.Opacity;
            try
            {
                foreach (var bar in bars) bar.Visibility = Visibility.Collapsed;
                foreach (var element in containers) element.Visibility = Visibility.Collapsed;
                _window.DynamicNotification.Visibility = Visibility.Collapsed;
                _window.QuickDrawFloatingButton.Visibility = Visibility.Collapsed;
                await Until("screen chrome shadows clear when targets are hidden",
                    () => !host.IsShadowActive && host.ShadowLayerCount == 0
                          && !notificationShadowHost.IsShadowActive
                          && notificationShadowHost.ShadowLayerCount == 0
                          && !quickDrawShadowHost.IsShadowActive
                          && quickDrawShadowHost.ShadowLayerCount == 0);

                var activeBar = bars[0];
                activeBar.SetBarScale(1.0);
                activeBar.Visibility = Visibility.Visible;
                await Until("single PPT nav bar shadow appears",
                    () => host.IsShadowActive && host.ShadowLayerCount == 1);
                await Until("single PPT nav bar shadow geometry",
                    () => RectNear(
                        Bounds(activeBar.ShadowTarget, screen),
                        host.ShadowGeometryBoundsDip,
                        1));

                CheckClickThroughShadowWindow(
                    new WindowInteropHelper(screen).Handle,
                    host.ShadowHandle,
                    new WindowInteropHelper(_window).Handle,
                    "screen chrome");

                activeBar.SetBarScale(1.25);
                await Until("PPT nav bar shadow follows scale",
                    () => RectNear(
                        Bounds(activeBar.ShadowTarget, screen),
                        host.ShadowGeometryBoundsDip,
                        1));

                activeBar.SetShadow(false, 16);
                await Until("disabled PPT nav bar shadow disappears",
                    () => !host.IsShadowActive && host.ShadowLayerCount == 0);
                activeBar.SetShadow(true, 16);
                await Until("re-enabled PPT nav bar shadow returns",
                    () => host.IsShadowActive && host.ShadowLayerCount == 1);
                Check(activeBar.ShadowTarget.Effect == null,
                    "re-enabling shadow attached the effect back inside the host window");

                activeBar.Visibility = Visibility.Collapsed;
                await Until("screen chrome shadow clears before next target",
                    () => !host.IsShadowActive && host.ShadowLayerCount == 0);

                _window.PPTTimeCapsuleContainer.Visibility = Visibility.Visible;
                await Until("time capsule shadow renders as its own layer", () =>
                    host.IsShadowActive
                    && host.ShadowLayerCount == 1
                    && RectNear(
                        Bounds(_window.PPTTimeCapsule.MainCapsule, screen),
                        host.ShadowGeometryBoundsDip,
                        1));
                _window.PPTTimeCapsuleContainer.Visibility = Visibility.Collapsed;

                _window.PPTQuickPanelContainer.Visibility = Visibility.Visible;
                await Until("PPT quick panel shadow renders as an external layer",
                    () => host.IsShadowActive && host.ShadowLayerCount >= 1);
                _window.PPTQuickPanelContainer.Visibility = Visibility.Collapsed;

                _window.DynamicNotification.Opacity = 1;
                _window.DynamicNotification.Visibility = Visibility.Visible;
                await Until("notification shadow renders as an external layer", () =>
                    notificationShadowHost.IsShadowActive
                    && notificationShadowHost.ShadowLayerCount == 1
                    && RectNear(
                        Bounds(_window.DynamicNotification.RootBorder, notificationHostWindow),
                        notificationShadowHost.ShadowGeometryBoundsDip,
                        1));
                CheckClickThroughShadowWindow(
                    new WindowInteropHelper(notificationHostWindow).Handle,
                    notificationShadowHost.ShadowHandle,
                    new WindowInteropHelper(_window).Handle,
                    "dynamic notification host");
                _window.DynamicNotification.Visibility = Visibility.Collapsed;

                _window.QuickDrawFloatingButton.Visibility = Visibility.Visible;
                await Until("quick-draw button shadow renders as an external layer", () =>
                    quickDrawShadowHost.IsShadowActive
                    && quickDrawShadowHost.ShadowLayerCount == 1
                    && RectNear(
                        Bounds(_window.QuickDrawFloatingButton.RootBorder, quickDrawHostWindow),
                        quickDrawShadowHost.ShadowGeometryBoundsDip,
                        1));
                CheckClickThroughShadowWindow(
                    new WindowInteropHelper(quickDrawHostWindow).Handle,
                    quickDrawShadowHost.ShadowHandle,
                    new WindowInteropHelper(_window).Handle,
                    "quick draw host");
            }
            finally
            {
                bars[0].SetBarScale(1.0);
                for (int i = 0; i < bars.Length; i++)
                    bars[i].Visibility = savedBarVisibility[i];
                for (int i = 0; i < containers.Length; i++)
                    containers[i].Visibility = savedVisibility[i];
                _window.DynamicNotification.Visibility = savedNotificationVisibility;
                _window.QuickDrawFloatingButton.Visibility = savedQuickDrawVisibility;
                _window.DynamicNotification.Opacity = savedNotificationOpacity;
                _window.ApplyPPTNavBarShadow();
                for (int i = 0; i < chromeWindows.Length; i++)
                {
                    if (!chromeWasVisible[i])
                        chromeWindows[i]?.Hide();
                }
                RestoreElementLocations(originalLocations);
                for (int i = 0; i < chromeWindows.Length; i++)
                {
                    if (chromeWasVisible[i])
                        RestoreWindowVisibility(chromeWindows[i], true);
                }
            }
        }

        private async Task SidePanelShadow()
        {
            Window[] chromeWindows =
            {
                _window.ScreenChromeWindowInstance,
                _window.LeftSidePanelChromeWindowInstance,
                _window.RightSidePanelChromeWindowInstance
            };
            bool[] chromeWasVisible = chromeWindows
                .Select(window => window?.IsVisible == true)
                .ToArray();
            _window.ShowScreenChromeWindow();
            await System.Windows.Threading.Dispatcher.Yield(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Prepare();
            var side = _window.LeftSidePanelChromeWindowInstance;
            var host = side?.ShadowHost;
            var panel = _window.LeftUnFoldButtonQuickPanel;
            var target = _window.LeftQuickPanelBorder;
            Check(host != null && panel != null && target != null,
                "left side-panel shadow fixture is incomplete");
            Check(target.Effect == null, "quick panel still renders its shadow inside the chrome window");

            Visibility savedVisibility = panel.Visibility;
            double savedOpacity = panel.Opacity;
            Thickness savedMargin = panel.Margin;
            Transform savedTransform = panel.RenderTransform;
            try
            {
                panel.Visibility = Visibility.Visible;
                panel.Opacity = 1;
                panel.Margin = new Thickness(8, savedMargin.Top, savedMargin.Right, savedMargin.Bottom);
                var offset = new TranslateTransform();
                panel.RenderTransform = offset;

                await Until("side-panel shadow appears",
                    () => host.IsShadowActive && host.ShadowLayerCount == 1);
                await Until("side-panel shadow geometry",
                    () => RectNear(Bounds(target, side), host.ShadowGeometryBoundsDip, 1));
                CheckClickThroughShadowWindow(
                    new WindowInteropHelper(side).Handle,
                    host.ShadowHandle,
                    new WindowInteropHelper(_window).Handle,
                    "side panel");

                offset.X = 21;
                await Until("side-panel shadow follows render transform",
                    () => RectNear(Bounds(target, side), host.ShadowGeometryBoundsDip, 1)
                          && host.ShadowGeometryBoundsDip.Left > 20);

                    offset.BeginAnimation(
                        TranslateTransform.XProperty,
                        new DoubleAnimation(21, 49, TimeSpan.FromMilliseconds(180)));
                    await Until("side-panel shadow follows animated transform", () =>
                        offset.X >= 48.5
                        && RectNear(Bounds(target, side), host.ShadowGeometryBoundsDip, 1));
                    offset.BeginAnimation(TranslateTransform.XProperty, null);
                    offset.X = 21;

                    panel.BeginAnimation(
                        UIElement.OpacityProperty,
                        new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140)));
                    await Until("side-panel shadow follows animated opacity",
                        () => !host.IsShadowActive && host.ShadowLayerCount == 0);
                    panel.BeginAnimation(UIElement.OpacityProperty, null);
                    panel.Opacity = 1;
                    await Until("side-panel shadow restores after opacity animation",
                        () => host.IsShadowActive && host.ShadowLayerCount == 1);

                panel.Visibility = Visibility.Collapsed;
                await Until("side-panel shadow hides with the quick panel",
                    () => !host.IsShadowActive && host.ShadowLayerCount == 0);
            }
            finally
            {
                panel.Visibility = savedVisibility;
                panel.Opacity = savedOpacity;
                panel.Margin = savedMargin;
                if (savedTransform == null)
                    panel.ClearValue(UIElement.RenderTransformProperty);
                else
                    panel.RenderTransform = savedTransform;
                for (int i = 0; i < chromeWindows.Length; i++)
                    RestoreWindowVisibility(chromeWindows[i], chromeWasVisible[i]);
            }
        }

        private async Task WhiteboardPopupShadow()
        {
            await Prepare();
            var popup = _window.WhiteboardModeSelectionPopup;
            var content = _window.WhiteboardModeSelectionContent;
            if (popup.IsOpen) popup.IsOpen = false;

            var placementTarget = new System.Windows.Controls.Border
            {
                Width = 40,
                Height = 40,
                Background = Brushes.Transparent
            };
            if (_window.Content is System.Windows.Controls.Panel rootPanel)
                rootPanel.Children.Add(placementTarget);
            _window.UpdateLayout();

            ClickThroughShadowHost host = null;
            try
            {
                _window.ShowWhiteboardModeSelectionPopup(placementTarget);
                await Until("whiteboard popup opens with a shadow host", () =>
                {
                    host = _window.GetPopupShadowHost(popup);
                    return popup.IsOpen && host != null;
                });
                Check(content.ShadowBorder.Effect == null,
                    "popup still renders its shadow inside the popup HWND");
                await Until("whiteboard popup shadow becomes active",
                    () => host.IsShadowActive && host.ShadowLayerCount == 1);

                var source = PresentationSource.FromVisual(content) as HwndSource;
                Check(source != null && source.RootVisual != null,
                    "popup content has no HwndSource");
                if (DwmCompositionHelper.IsCompositionEnabled())
                {
                    const int WsExLayered = 0x00080000;
                    Check(popup.AllowsTransparency,
                        "animated rounded popup lost layered per-pixel transparency");
                    Check((GetWindowLong(source.Handle, -20) & WsExLayered) != 0,
                        "layered popup HWND lost WS_EX_LAYERED");
                }
                var ownerHandle = new WindowInteropHelper(_window).Handle;
                AnimationsHelper.BringPopupToFrontLight(popup);
                await Until("whiteboard popup raised above owner",
                    () => IsWindowAbove(source.Handle, ownerHandle));
                await Until("whiteboard popup shadow follows z-order",
                    () => IsWindowAbove(source.Handle, host.ShadowHandle)
                          && IsWindowAbove(host.ShadowHandle, ownerHandle));
                CheckClickThroughShadowWindow(
                    source.Handle,
                    host.ShadowHandle,
                    ownerHandle,
                    "whiteboard popup");
                await Until("whiteboard popup shadow geometry", () => RectNear(
                    content.ShadowBorder.TransformToAncestor(source.RootVisual)
                        .TransformBounds(new Rect(content.ShadowBorder.RenderSize)),
                    host.ShadowGeometryBoundsDip,
                    1));

                popup.IsOpen = false;
                await Until("whiteboard popup shadow closes with popup",
                    () => !host.IsShadowActive
                          && _window.GetPopupShadowHost(popup) == null
                          && !AnimationsHelper.IsPopupTargetingOpen(popup));

                _window.ShowWhiteboardModeSelectionPopup(placementTarget);
                await Until("whiteboard popup reopens with a fresh shadow host", () =>
                {
                    host = _window.GetPopupShadowHost(popup);
                    return popup.IsOpen && host != null;
                });
                Check(content.ShadowBorder.Effect == null,
                    "reopened popup attached its shadow back inside the popup HWND");
                await Until("reopened whiteboard popup shadow becomes active",
                    () => host.IsShadowActive && host.ShadowLayerCount == 1);
                popup.IsOpen = false;
                await Until("reopened popup shadow closes", () =>
                    !host.IsShadowActive && _window.GetPopupShadowHost(popup) == null);
            }
            finally
            {
                if (popup.IsOpen) popup.IsOpen = false;
                if (placementTarget.Parent is System.Windows.Controls.Panel panel)
                    panel.Children.Remove(placementTarget);
            }
        }

        private async Task LiquidGlassBarShadow()
        {
            await Prepare();
            var bar = new LiquidGlassBarWindow(_window)
            {
                Left = -10000,
                Top = -10000,
                ShowActivated = false
            };
            try
            {
                var host = bar.ShadowHost;
                Check(host != null, "liquid glass bar has no shadow host");
                Check(bar.ShadowHostGrid.Effect == null,
                    "liquid glass bar still renders its shadow inside the bar window");
                bar.Show();
                await Until("liquid glass bar shadow becomes active",
                    () => host.IsShadowActive && host.ShadowLayerCount == 1);
                CheckClickThroughShadowWindow(
                    new WindowInteropHelper(bar).Handle,
                    host.ShadowHandle,
                    new WindowInteropHelper(_window).Handle,
                    "liquid glass bar");
            }
            finally
            {
                bar.Close();
            }
        }

        private async Task FloatingBarShadowMotion()
        {
            foreach (ToolbarPosition position in new[] { ToolbarPosition.Right, ToolbarPosition.Top })
            {
                await Prepare(position);
                var window = _window.FloatingToolbarWindowInstance;
                await Until($"{position}: initial active shadow", () => window.IsFloatingBarShadowActive);
                int profileGeneration = window.FloatingBarShadowProfileGeneration;
                Check(profileGeneration > 0, $"{position}: initial shadow rendered no profile");
                bool vertical = window.StackPanelFloatingBarRoot.Orientation == System.Windows.Controls.Orientation.Vertical;

                var samples = await Record(
                    $"{position} animated shadow following",
                    () => Do(() => _window.SetAnnotationModeFromAutomation(true)),
                    () => (
                        active: window.IsFloatingBarShadowActive,
                        bar: ExpectedShadowBounds(window.StackPanelFloatingBarRoot, window),
                        shadow: window.FloatingBarShadowBoundsDip),
                    () => Idle);

                for (int i = 0; i < samples.Count; i++)
                {
                    Check(samples[i].active, $"{position}: shadow disappeared on animation frame {i}");
                    CheckShadowFollows(samples[i].bar, samples[i].shadow, $"{position} shadow animation frame {i}");
                }

                Travel(
                    samples.Select(s => vertical ? s.shadow.Height : s.shadow.Width),
                    vertical ? samples[0].shadow.Height : samples[0].shadow.Width,
                    vertical ? samples[^1].shadow.Height : samples[^1].shadow.Width,
                    true,
                    $"{position} shadow extent during toolbar motion",
                    0.25);

                Check(window.FloatingBarShadowProfileGeneration == profileGeneration,
                    $"{position}: shadow animation rebuilt its WPF effect profile");
            }
        }

        private async Task FloatingBarShadowLayoutFollow()
        {
            foreach ((ToolbarPosition position, double scale) in new[]
            {
                (ToolbarPosition.Right, 1.0),
                (ToolbarPosition.Top, 0.8)
            })
            {
                await Prepare(position, animated: false, scale: scale);
                var window = _window.FloatingToolbarWindowInstance;
                string layoutName = $"{position} @ {scale:F1}";

                void CheckShadowBounds(string label)
                {
                    var expected = Bounds(window.StackPanelFloatingBarRoot, window.RootGrid);
                    var actual = window.FloatingBarShadowBoundsDip;
                    Check(!actual.IsEmpty, $"{layoutName} {label}: shadow has no geometry");
                    Near(expected.Left, actual.Left, $"{layoutName} {label} left", 1);
                    Near(expected.Top, actual.Top, $"{layoutName} {label} top", 1);
                    Near(expected.Right, actual.Right, $"{layoutName} {label} right", 1);
                    Near(expected.Bottom, actual.Bottom, $"{layoutName} {label} bottom", 1);
                }

                await Until($"{layoutName} initial shadow geometry", () =>
                {
                    CheckShadowBounds("initial");
                    return true;
                });

                var hwnd = new WindowInteropHelper(window).Handle;
                Check(GetClientRect(hwnd, out ChromeRect clientRect),
                    $"{layoutName}: failed to read toolbar client bounds");
                var dpi = VisualTreeHelper.GetDpi(window);
                var shadowCanvasSize = window.FloatingBarShadowCanvasSizeDip;
                Near(clientRect.Right / dpi.DpiScaleX, shadowCanvasSize.Width,
                    $"{layoutName} shadow canvas client width", 0.5);
                Near(clientRect.Bottom / dpi.DpiScaleY, shadowCanvasSize.Height,
                    $"{layoutName} shadow canvas client height", 0.5);

                Rect before = Bounds(window.StackPanelFloatingBarRoot, window.RootGrid);
                _window.SetAnnotationModeFromAutomation(true);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Rect after = Bounds(window.StackPanelFloatingBarRoot, window.RootGrid);
                Check(Math.Abs(after.Width - before.Width) + Math.Abs(after.Height - before.Height) > 5,
                    $"{layoutName}: fixture did not change the bar layout without animation");

                await Until($"{layoutName} shadow geometry after instant layout change", () =>
                {
                    CheckShadowBounds("instant layout change");
                    return true;
                });
            }
        }

        private async Task MinimizedTimerWindowTransparency()
        {
            bool originalTransparency = SettingsManager.Settings.Timer.IsOpenTransparency;
            SettingsManager.Settings.Timer.IsOpenTransparency = true;
            var window = new NewStyleMinimizedTimerWindow(
                () => TimeSpan.FromMinutes(1),
                () => false,
                null,
                null);
            try
            {
                var chrome = WindowChrome.GetWindowChrome(window);
                Check(window.AllowsTransparency,
                    "minimized timer disabled layered per-pixel transparency");
                Check(chrome == null || chrome.GlassFrameThickness == default(Thickness),
                    "minimized timer still requests a DWM glass backdrop");
                Check(window.Background is SolidColorBrush windowBackground
                      && windowBackground.Color.A == 0,
                    "minimized timer window background is not transparent");

                window.Show();
                await Until("minimized timer shown", () =>
                {
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    return window.IsLoaded && hwnd != IntPtr.Zero;
                });

                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                const int WsExLayered = 0x00080000;
                Check((GetWindowLong(hwnd, -20) & WsExLayered) != 0,
                    "minimized timer HWND lost WS_EX_LAYERED");
            }
            finally
            {
                if (window.IsVisible) window.Close();
                SettingsManager.Settings.Timer.IsOpenTransparency = originalTransparency;
            }
        }

        private async Task OpaqueRoundedWindowShape()
        {
            var content = new System.Windows.Controls.Border
            {
                Margin = new Thickness(0),
                Background = Brushes.Black,
                CornerRadius = new CornerRadius(8)
            };
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                Width = 260,
                Height = 140,
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                Content = content
            };
            RoundedWindowChrome.Apply(window, 8);

            try
            {
                Check(!window.AllowsTransparency,
                    "opaque rounded window fell back to layered rendering");
                var chrome = WindowChrome.GetWindowChrome(window);
                Check(chrome != null
                      && chrome.GlassFrameThickness == default(Thickness)
                      && chrome.CaptionHeight == 0
                      && chrome.ResizeBorderThickness == default(Thickness),
                    "opaque rounded window did not disable DWM glass and native chrome");

                window.Show();
                await Until("opaque rounded window shown", () =>
                {
                    IntPtr handle = new WindowInteropHelper(window).Handle;
                    return window.IsLoaded && handle != IntPtr.Zero && content.IsLoaded;
                });

                Check(window.Background is SolidColorBrush rootBackground
                      && rootBackground.Color == Colors.Black,
                    "rounded window root background did not follow its card background");

                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                const int WsExLayered = 0x00080000;
                Check((GetWindowLong(hwnd, -20) & WsExLayered) == 0,
                    "opaque rounded window kept WS_EX_LAYERED");
                await AssertRoundedWindowShape(window, "initial bounds");
                window.Width = 320;
                window.Height = 180;
                await AssertRoundedWindowShape(window, "resized bounds");
            }
            finally
            {
                if (window.IsVisible) window.Close();
            }
        }

        private async Task LegacyRoundedWindowRegion()
        {
            var content = new System.Windows.Controls.Border
            {
                Margin = new Thickness(0),
                Background = Brushes.Black,
                CornerRadius = new CornerRadius(8)
            };
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                Width = 260,
                Height = 140,
                Left = -10000,
                Top = -10000,
                ShowActivated = false,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                Content = content
            };
            RoundedWindowChrome.ApplyLegacyRegion(window, 8);

            try
            {
                Check(!window.AllowsTransparency,
                    "legacy rounded window fell back to layered rendering");
                window.Show();
                await Until("legacy rounded window shown", () =>
                {
                    IntPtr handle = new WindowInteropHelper(window).Handle;
                    return window.IsLoaded && handle != IntPtr.Zero && content.IsLoaded;
                });

                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                const int WsExLayered = 0x00080000;
                Check((GetWindowLong(hwnd, -20) & WsExLayered) == 0,
                    "legacy rounded window kept WS_EX_LAYERED");
                await AssertLegacyFullWindowRegion(hwnd, "initial bounds");

                window.Width = 320;
                window.Height = 180;
                await AssertLegacyFullWindowRegion(hwnd, "resized bounds");
            }
            finally
            {
                if (window.IsVisible) window.Close();
            }
        }

        private async Task AssertLegacyFullWindowRegion(IntPtr hwnd, string label)
        {
            await Until($"{label}: legacy full-window region applied", () =>
            {
                IntPtr region = CreateRectRgn(0, 0, 0, 0);
                try
                {
                    if (GetWindowRgn(hwnd, region) == 0) return false;
                    if (GetRgnBox(region, out ChromeRect box) == 0) return false;
                    if (!GetClientRect(hwnd, out ChromeRect client)) return false;
                    return box.Left == 0 && box.Top == 0
                           && box.Right == client.Right && box.Bottom == client.Bottom;
                }
                finally
                {
                    if (region != IntPtr.Zero) DeleteObject(region);
                }
            });
        }

        private Task WindowsLoaderDialogsSuppressed()
        {
            Windows7CompatibilityBootstrap.SuppressWindowsLoaderDialogs();
            uint mode = SetErrorMode(0);
            SetErrorMode(mode);
            Check((mode & 0x0001) != 0,
                $"windows loader critical-error dialogs are not suppressed: mode=0x{mode:X}");
            return Task.CompletedTask;
        }

        private async Task RoundedDialogsUseNativeCorners()
        {
            var definitions = new (Func<Window> Create, string Label)[]
            {
                (() => new CountdownTimerWindow(), "countdown timer"),
                (() => new RandWindow(MainWindow.Settings), "roll-call window")
            };

            foreach (var definition in definitions)
            {
                Window window = null;
                try
                {
                    window = definition.Create();
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = -10000;
                    window.Top = -10000;
                    window.ShowActivated = false;
                    window.ShowInTaskbar = false;

                    Check(!window.AllowsTransparency,
                        $"{definition.Label}: dialog fell back to layered rendering");
                    var chrome = WindowChrome.GetWindowChrome(window);
                    Check(chrome != null
                          && chrome.GlassFrameThickness == default(Thickness)
                          && chrome.CaptionHeight == 0,
                        $"{definition.Label}: dialog did not disable DWM glass");

                    window.Show();
                    await Until($"{definition.Label}: dialog shown", () =>
                    {
                        IntPtr handle = new WindowInteropHelper(window).Handle;
                        return window.IsLoaded && handle != IntPtr.Zero
                               && PresentationSource.FromVisual(window) != null;
                    });

                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    const int WsExLayered = 0x00080000;
                    Check((GetWindowLong(hwnd, -20) & WsExLayered) == 0,
                        $"{definition.Label}: dialog kept WS_EX_LAYERED");

                    await AssertRoundedWindowShape(window, definition.Label);
                }
                finally
                {
                    if (window?.IsVisible == true) window.Close();
                }
            }
        }

        private async Task AssertRoundedWindowShape(Window window, string label)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            await Until($"{label}: native DWM corners or full-window region applied", () =>
            {
                bool nativeExpected = DwmCompositionHelper.IsCompositionEnabled()
                                      && Environment.OSVersion.Version >= new Version(10, 0, 22000);
                if (nativeExpected)
                {
                    if (DwmGetWindowAttribute(hwnd, 33, out int preference, sizeof(int)) != 0
                        || preference != 2)
                        return false;

                    IntPtr probeRegion = CreateRectRgn(0, 0, 0, 0);
                    try
                    {
                        return GetWindowRgn(hwnd, probeRegion) == 0;
                    }
                    finally
                    {
                        if (probeRegion != IntPtr.Zero) DeleteObject(probeRegion);
                    }
                }

                IntPtr region = CreateRectRgn(0, 0, 0, 0);
                try
                {
                    if (GetWindowRgn(hwnd, region) == 0) return false;
                    if (GetRgnBox(region, out ChromeRect box) == 0) return false;
                    if (!GetClientRect(hwnd, out ChromeRect client)) return false;
                    return box.Left == 0 && box.Top == 0
                           && box.Right == client.Right && box.Bottom == client.Bottom;
                }
                finally
                {
                    if (region != IntPtr.Zero) DeleteObject(region);
                }
            });
        }

        private static bool GetHandyMicaHelperIsMica()
        {
            var field = typeof(HandyControl.Tools.MicaHelper).GetField(
                "IsMica",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Check(field != null, "HandyControl.Tools.MicaHelper.IsMica field missing");
            return (bool)field.GetValue(null);
        }

        private static IntPtr PackScreenPoint(int x, int y) =>
            new IntPtr(((y & 0xFFFF) << 16) | (x & 0xFFFF));

        private static void AssertExtendedFrameMatchesWork(
            IntPtr hwnd, ChromeRect work, string label)
        {
            if (!DwmCompositionHelper.IsCompositionEnabled()) return;

            Check(DwmGetWindowAttribute(
                      hwnd, 9, out ChromeRect extendedFrame, Marshal.SizeOf<ChromeRect>()) == 0,
                $"{label}: DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS) failed");
            Near(work.Left, extendedFrame.Left, $"{label}: extended frame left", 2);
            Near(work.Top, extendedFrame.Top, $"{label}: extended frame top", 2);
            Near(work.Right, extendedFrame.Right, $"{label}: extended frame right", 2);
            Near(work.Bottom, extendedFrame.Bottom, $"{label}: extended frame bottom", 2);
        }

        private static void AssertHandyChromeMaximized(
            HandyChromeWindow window, IntPtr hwnd, string label, bool isWin11)
        {
            var monitor = MonitorFromWindow(hwnd, 2);
            Check(monitor != IntPtr.Zero, $"{label}: MonitorFromWindow failed");
            var info = new ChromeMonitorInfo { Size = Marshal.SizeOf<ChromeMonitorInfo>() };
            Check(GetMonitorInfo(monitor, ref info), $"{label}: GetMonitorInfo failed");

            Near(0, window.Padding.Left, $"{label}: maximized padding left");
            Near(0, window.Padding.Top, $"{label}: maximized padding top");
            Near(0, window.Padding.Right, $"{label}: maximized padding right");
            Near(0, window.Padding.Bottom, $"{label}: maximized padding bottom");

            AssertExtendedFrameMatchesWork(hwnd, info.Work, label);

            Check(GetClientRect(hwnd, out ChromeRect clientRect), $"{label}: GetClientRect failed");
            var clientOrigin = new NativePoint();
            Check(ClientToScreen(hwnd, ref clientOrigin), $"{label}: ClientToScreen failed");
            Near(info.Work.Left, clientOrigin.X, $"{label}: maximized client left", 2);
            Near(info.Work.Top, clientOrigin.Y, $"{label}: maximized client top", 2);
            Near(info.Work.Right, clientOrigin.X + (clientRect.Right - clientRect.Left),
                $"{label}: maximized client right", 2);
            Near(info.Work.Bottom, clientOrigin.Y + (clientRect.Bottom - clientRect.Top),
                $"{label}: maximized client bottom", 2);

            var rootVisual = VisualTreeHelper.GetChild(window, 0) as FrameworkElement;
            Check(rootVisual != null, $"{label}: missing template root visual");
            var rootOrigin = rootVisual.PointToScreen(new Point(0, 0));
            var rootEnd = rootVisual.PointToScreen(new Point(rootVisual.ActualWidth, rootVisual.ActualHeight));
            Near(info.Work.Left, rootOrigin.X, $"{label}: maximized root visual left", 2);
            Near(info.Work.Top, rootOrigin.Y, $"{label}: maximized root visual top", 2);
            Near(info.Work.Right, rootEnd.X, $"{label}: maximized root visual right", 2);
            Near(info.Work.Bottom, rootEnd.Y, $"{label}: maximized root visual bottom", 2);

            int rightTopHit = SendMessage(
                hwnd, 0x0084, IntPtr.Zero, PackScreenPoint(info.Work.Right - 1, info.Work.Top)).ToInt32();
            Check(rightTopHit == 1,
                $"{label}: maximized top-right WM_NCHITTEST expected HTCLIENT(1), got {rightTopHit}");
            int captionHit = SendMessage(
                hwnd, 0x0084, IntPtr.Zero, PackScreenPoint(info.Work.Left + 360, info.Work.Top + 12)).ToInt32();
            Check(captionHit == 2,
                $"{label}: maximized caption WM_NCHITTEST expected HTCAPTION(2), got {captionHit}");

            Near(48, window.NonClientAreaHeight, $"{label}: maximized caption height");

            var chrome = WindowChrome.GetWindowChrome(window);
            Check(chrome != null, $"{label}: lost WindowChrome");
            Check(!chrome.UseAeroCaptionButtons,
                $"{label}: WindowChrome still enables Aero caption buttons");
            Check(chrome.NonClientFrameEdges == NonClientFrameEdges.None,
                $"{label}: WindowChrome still reserves native frame edges");
            Near(0, chrome.CornerRadius.TopLeft + chrome.CornerRadius.TopRight +
                chrome.CornerRadius.BottomLeft + chrome.CornerRadius.BottomRight,
                $"{label}: WindowChrome native corner radius");
            Near(48, chrome.CaptionHeight, $"{label}: WindowChrome caption height");
            Near(0, chrome.ResizeBorderThickness.Left + chrome.ResizeBorderThickness.Top +
                chrome.ResizeBorderThickness.Right + chrome.ResizeBorderThickness.Bottom,
                $"{label}: maximized resize border");

            Check(window.WindowStyle == WindowStyle.SingleBorderWindow,
                $"{label}: lost SingleBorderWindow style needed by DWM");
            Check(window.ShowNonClientArea,
                $"{label}: HandyControls custom title bar was disabled");

            int style = GetWindowLong(hwnd, -16);
            Check((style & 0x00080000) == 0,
                $"{label}: WS_SYSMENU still set (duplicate native caption buttons!): 0x{style:X8}");
            Check((style & 0x00C70000) == 0x00C70000,
                $"{label}: missing WS_CAPTION|WS_THICKFRAME|WS_MINIMIZEBOX|WS_MAXIMIZEBOX: 0x{style:X8}");

            Check(!GetHandyMicaHelperIsMica(),
                $"{label}: global MicaHelper.IsMica was set (triggers FixCut focus-stealing)");

            if (isWin11)
            {
                Near(0, window.BorderThickness.Left + window.BorderThickness.Top +
                    window.BorderThickness.Right + window.BorderThickness.Bottom,
                    $"{label}: Win11 BorderThickness should be 0");
                if (DwmCompositionHelper.IsCompositionEnabled())
                {
                    Check(DwmGetWindowAttribute(hwnd, 33, out int cornerPref, sizeof(int)) == 0
                          && cornerPref == 2,
                        $"{label}: Win11 DWMWA_WINDOW_CORNER_PREFERENCE should be DWMWCP_ROUND");
                    IntPtr probeRegion = CreateRectRgn(0, 0, 0, 0);
                    try
                    {
                        Check(GetWindowRgn(hwnd, probeRegion) == 0,
                            $"{label}: Win11 HWND should not have a clipping HRGN");
                    }
                    finally
                    {
                        if (probeRegion != IntPtr.Zero) DeleteObject(probeRegion);
                    }
                }
            }
        }

        private async Task HandySettingsMaximizeAndRestore()
        {
            var isWin11 = Environment.OSVersion.Version >= new Version(10, 0, 22000);
            var originalBackdrop = SettingsManager.Settings.Appearance.WindowBackdrop;
            SettingsManager.Settings.Appearance.WindowBackdrop = "Acrylic10";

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

                var hwnd = new WindowInteropHelper(settingsWindow).Handle;
                Check(hwnd != IntPtr.Zero, "settings window has no HWND");

                var normalChrome = WindowChrome.GetWindowChrome(settingsWindow);
                Check(normalChrome != null, "settings window missing normal WindowChrome");
                Near(6, normalChrome.ResizeBorderThickness.Left, "normal resize border left");

                // Exercise None mode first
                settingsWindow.ApplyWindowBackdrop("None");
                await Task.Delay(350);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var noneChrome = WindowChrome.GetWindowChrome(settingsWindow);
                Check(noneChrome != null && noneChrome.GlassFrameThickness == new Thickness(0, 0, 0, 1),
                    $"settings None GlassFrameThickness mismatch: {noneChrome?.GlassFrameThickness}");
                if (isWin11 && DwmCompositionHelper.IsCompositionEnabled())
                {
                    IntPtr probeRegion = CreateRectRgn(0, 0, 0, 0);
                    try
                    {
                        Check(GetWindowRgn(hwnd, probeRegion) == 0,
                            "settings None mode set a window region on Win11");
                    }
                    finally
                    {
                        if (probeRegion != IntPtr.Zero) DeleteObject(probeRegion);
                    }
                }

                // Exercise Mica mode (native on Win11 / legacy fallback on Win10)
                settingsWindow.ApplyWindowBackdrop("Mica");
                await Task.Delay(350);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var micaChrome = WindowChrome.GetWindowChrome(settingsWindow);
                Check(micaChrome != null, "settings Mica missing WindowChrome");
                if (isWin11)
                {
                    Check(micaChrome.GlassFrameThickness == new Thickness(-1),
                        $"settings Win11 Mica GlassFrameThickness mismatch: {micaChrome.GlassFrameThickness}");
                }
                Check(!GetHandyMicaHelperIsMica(),
                    "settings Mica must not call HandyControl.Tools.MicaHelper.Apply");

                // Exercise Acrylic10 (legacy AccentPolicy on both Win10 and Win11)
                settingsWindow.ApplyWindowBackdrop("Acrylic10");
                await Task.Delay(350);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var acrylicChrome = WindowChrome.GetWindowChrome(settingsWindow);
                Check(acrylicChrome != null && acrylicChrome.GlassFrameThickness == default(Thickness),
                    $"settings Acrylic10 GlassFrameThickness mismatch: {acrylicChrome?.GlassFrameThickness}");
                Check(WindowBackdropHelper.IsLegacyAccentApplied(settingsWindow),
                    "legacy backdrop was not active before maximize");

                settingsWindow.WindowState = WindowState.Maximized;
                await Until("settings window maximized",
                    () => settingsWindow.WindowState == WindowState.Maximized && settingsWindow.IsLoaded);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.Loaded);

                await Hold("maximized Handy window geometry", () =>
                    AssertHandyChromeMaximized(settingsWindow, hwnd, "HandySettings", isWin11));

                Check(WindowBackdropHelper.IsLegacyAccentApplied(settingsWindow),
                    "legacy backdrop was not active while maximized");

                // Also verify maximized bounds under Mica (GlassFrameThickness = -1 on Win11).
                settingsWindow.ApplyWindowBackdrop("Mica");
                await Task.Delay(350);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var maxMonitor = MonitorFromWindow(hwnd, 2);
                var maxInfo = new ChromeMonitorInfo { Size = Marshal.SizeOf<ChromeMonitorInfo>() };
                Check(GetMonitorInfo(maxMonitor, ref maxInfo), "HandySettings Mica: GetMonitorInfo failed");
                AssertExtendedFrameMatchesWork(hwnd, maxInfo.Work, "HandySettings Mica");

                settingsWindow.ApplyWindowBackdrop("Acrylic10");
                await Task.Delay(350);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                settingsWindow.WindowState = WindowState.Normal;
                await Until("settings window restored",
                    () => settingsWindow.WindowState == WindowState.Normal);
                await Task.Delay(400);
                Check(WindowBackdropHelper.IsLegacyAccentApplied(settingsWindow),
                    "legacy backdrop was not restored after leaving maximized state");
                Near(6, WindowChrome.GetWindowChrome(settingsWindow).ResizeBorderThickness.Left,
                    "restored resize border left");
            }
            finally
            {
                SettingsManager.Settings.Appearance.WindowBackdrop = originalBackdrop;
                settingsWindow.Close();
            }
        }

        private async Task OobeWindowMaximizeAndChrome()
        {
            var isWin11 = Environment.OSVersion.Version >= new Version(10, 0, 22000);
            var oobeSettings = new Settings();
            oobeSettings.Appearance.WindowBackdrop = "None";

            var oobeWindow = new OobeWindow(oobeSettings)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Opacity = 0
            };

            try
            {
                oobeWindow.Show();
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                var hwnd = new WindowInteropHelper(oobeWindow).Handle;
                Check(hwnd != IntPtr.Zero, "OOBE window has no HWND");

                var normalWidth = oobeWindow.Width;
                var normalHeight = oobeWindow.Height;

                // Test backdrop switching on OOBE
                var noneResult = oobeWindow.ApplyChromeBackdrop("None");
                Check(!noneResult.Applied, "OOBE None backdrop should not report applied");
                Check(WindowChrome.GetWindowChrome(oobeWindow).GlassFrameThickness == new Thickness(0, 0, 0, 1),
                    "OOBE None GlassFrameThickness should be (0,0,0,1)");

                var micaResult = oobeWindow.ApplyChromeBackdrop("Mica");
                if (isWin11)
                {
                    Check(micaResult.Applied && !micaResult.UsesLegacyAccent,
                        "OOBE Win11 Mica should apply native backdrop");
                    Check(WindowChrome.GetWindowChrome(oobeWindow).GlassFrameThickness == new Thickness(-1),
                        "OOBE Win11 Mica GlassFrameThickness should be -1");
                }

                var acrylicResult = oobeWindow.ApplyChromeBackdrop("Acrylic10");
                Check(acrylicResult.Applied && acrylicResult.UsesLegacyAccent,
                    "OOBE Acrylic10 should apply legacy AccentPolicy");
                Check(WindowChrome.GetWindowChrome(oobeWindow).GlassFrameThickness == default(Thickness),
                    "OOBE Acrylic10 GlassFrameThickness should be 0");

                oobeWindow.WindowState = WindowState.Maximized;
                await Until("OOBE window maximized",
                    () => oobeWindow.WindowState == WindowState.Maximized && oobeWindow.IsLoaded);
                await System.Windows.Threading.Dispatcher.Yield(
                    System.Windows.Threading.DispatcherPriority.Loaded);

                await Hold("maximized OOBE window geometry", () =>
                    AssertHandyChromeMaximized(oobeWindow, hwnd, "OobeWindow", isWin11));

                oobeWindow.WindowState = WindowState.Normal;
                await Until("OOBE window restored",
                    () => oobeWindow.WindowState == WindowState.Normal);
                await Task.Delay(300);
                Near(normalWidth, oobeWindow.Width, "OOBE restored width", 2);
                Near(normalHeight, oobeWindow.Height, "OOBE restored height", 2);
                int restoredStyle = GetWindowLong(hwnd, -16);
                Check((restoredStyle & 0x00080000) == 0,
                    $"OOBE restored window regained WS_SYSMENU: 0x{restoredStyle:X8}");
            }
            finally
            {
                oobeWindow.Close();
            }
        }

        private FrameworkElement SidePanelRoot(bool right) =>
            (right ? _window.RightSidePanelChromeWindowInstance : _window.LeftSidePanelChromeWindowInstance).RootGrid;

        private void Folded()
        {
            Check(_window.isFloatingBarFolded && !OwnerBar.IntersectsWith(OwnerViewport), $"folded bar {OwnerBar} inside viewport {OwnerViewport}");
            Check(_window.LeftSidePanel.IsVisible && _window.RightSidePanel.IsVisible, "both handles must remain visible");
            Near(-10, _window.LeftSidePanel.Margin.Left, "left peek");
            Near(-10, _window.RightSidePanel.Margin.Right, "right peek");
            Check(CanHit(_window.LeftSidePanel, SidePanelRoot(false)) && CanHit(_window.RightSidePanel, SidePanelRoot(true)), "both peek handles must be clickable");
        }

        private void Expanded()
        {
            Check(!_window.isFloatingBarFolded && _window.ViewboxFloatingBar.IsVisible && OwnerBar.IntersectsWith(OwnerViewport), $"expanded bar {OwnerBar} outside viewport {OwnerViewport}");
            Check(CanHit(_window.BorderFloatingBarMoveControls, Root), "expanded handle cannot be clicked");
            Check(!_window.LeftSidePanel.IsVisible && !_window.RightSidePanel.IsVisible && !_window.LeftUnFoldButtonQuickPanel.IsVisible &&
                !_window.RightUnFoldButtonQuickPanel.IsVisible, "side handles and quick panels must be hidden after unfolding");
        }

        private async Task HideButtonEntireInterface()
        {
            await Prepare();
            FrameworkElement[] pptPanels =
            {
                _window.LeftBottomPanelForPPTNavigation,
                _window.RightBottomPanelForPPTNavigation,
                _window.LeftSidePanelForPPTNavigation,
                _window.RightSidePanelForPPTNavigation
            };

            try
            {
                MainWindow.Settings.Appearance.ToolbarHideButtonMode = ToolbarHideButtonMode.HideEntireInterface;
                MainWindow.Settings.Automation.ThoroughlyHideWhenFolded = false;
                _window.IsInPPTPresentationMode = true;
                EnterWritableAnnotationForHideButtonTest();
                await Until("annotation active before legacy hide",
                    () => _window.IsAnnotating
                          && _window.GetCurrentSelectedMode() == "pen"
                          && _window.inkCanvas.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink);
                foreach (var panel in pptPanels)
                    panel.Visibility = Visibility.Visible;

                ClickToolbarTool("fold");
                await Until("legacy hide settled",
                    () => _window.isFloatingBarFolded && Idle && !OwnerBar.IntersectsWith(OwnerViewport));

                await Hold("legacy hide exits annotation and collapses PPT controls", () =>
                {
                    Folded();
                    Check(_window.IsVisible, "legacy hide without thorough-hide must keep the main window visible");
                    Check(_window.GetCurrentSelectedMode() == "cursor",
                        "entire-interface mode must leave annotation mode");
                    Check(pptPanels.All(panel => panel.Visibility == Visibility.Collapsed),
                        "entire-interface mode must collapse PPT navigation panels");
                });
            }
            finally
            {
                MainWindow.Settings.Appearance.ToolbarHideButtonMode = ToolbarHideButtonMode.HideEntireInterface;
                MainWindow.Settings.Automation.ThoroughlyHideWhenFolded = false;
                _window.IsInPPTPresentationMode = false;
                foreach (var panel in pptPanels)
                    panel.Visibility = Visibility.Collapsed;
                _window.UpdateToolbarComponentVisibility();
                _window.SetAnnotationModeFromAutomation(false);
                await _window.UnFoldFloatingBar(_window).WaitAsync(Deadline);
                await Until("legacy hide restored",
                    () => _window.IsVisible && _window.FloatingToolbarWindowInstance.IsVisible && !_window.isFloatingBarFolded);
            }
        }

        private async Task HideButtonToolbarOnly()
        {
            await Prepare();
            FrameworkElement[] pptPanels =
            {
                _window.LeftBottomPanelForPPTNavigation,
                _window.RightBottomPanelForPPTNavigation,
                _window.LeftSidePanelForPPTNavigation,
                _window.RightSidePanelForPPTNavigation
            };

            try
            {
                MainWindow.Settings.Appearance.ToolbarHideButtonMode = ToolbarHideButtonMode.HideToolbarOnly;
                MainWindow.Settings.Automation.ThoroughlyHideWhenFolded = true;
                _window.IsInPPTPresentationMode = true;
                EnterWritableAnnotationForHideButtonTest();
                await Until("annotation active before toolbar-only hide",
                    () => _window.IsAnnotating
                          && _window.GetCurrentSelectedMode() == "pen"
                          && _window.inkCanvas.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink
                          && _window.inkCanvas.IsHitTestVisible
                          && _window.inkCanvas.Visibility == Visibility.Visible);
                foreach (var panel in pptPanels)
                    panel.Visibility = Visibility.Visible;

                ClickToolbarTool("fold");
                await Until("toolbar-only hide settled",
                    () => _window.isFloatingBarFolded && Idle && !OwnerBar.IntersectsWith(OwnerViewport));

                await Hold("toolbar-only hide preserves interactive canvas and PPT controls", () =>
                {
                    Folded();
                    Check(_window.IsVisible && _window.FloatingToolbarWindowInstance.IsVisible,
                        "toolbar-only mode must keep both windows visible");
                    Check(_window.IsAnnotating
                          && _window.GetCurrentSelectedMode() == "pen"
                          && _window.inkCanvas.EditingMode == System.Windows.Controls.InkCanvasEditingMode.Ink
                          && _window.inkCanvas.IsHitTestVisible
                          && _window.inkCanvas.Visibility == Visibility.Visible,
                        "toolbar-only mode must keep the annotation canvas writable");
                    Check(pptPanels.All(panel => panel.Visibility == Visibility.Visible),
                        "toolbar-only mode must keep PPT navigation panels visible");
                });

                await _window.UnFoldFloatingBar(_window).WaitAsync(Deadline);
                await Until("toolbar-only unfold settled",
                    () => !_window.isFloatingBarFolded && Idle && OwnerBar.IntersectsWith(OwnerViewport));
                await Hold("annotation tool remains selected after unfolding", () =>
                    Check(_window.GetCurrentSelectedMode() == "pen" && _window.IsAnnotating,
                        "unfolding must keep the active annotation tool"));
            }
            finally
            {
                MainWindow.Settings.Appearance.ToolbarHideButtonMode = ToolbarHideButtonMode.HideEntireInterface;
                MainWindow.Settings.Automation.ThoroughlyHideWhenFolded = false;
                _window.IsInPPTPresentationMode = false;
                foreach (var panel in pptPanels)
                    panel.Visibility = Visibility.Collapsed;
                _window.UpdateToolbarComponentVisibility();
                _window.SetAnnotationModeFromAutomation(false);
                await _window.UnFoldFloatingBar(_window).WaitAsync(Deadline);
                await Until("toolbar-only hide restored",
                    () => _window.IsVisible && !_window.isFloatingBarFolded);
            }
        }

        private void EnterWritableAnnotationForHideButtonTest()
        {
            _window.SetAnnotationModeFromAutomation(true);
            _window.GridTransparencyFakeBackground.Visibility = Visibility.Visible;
            _window.GridTransparencyFakeBackground.Opacity = 1;
            _window.GridTransparencyFakeBackground.Background = Brushes.White;
            _window.SetTransparentNotHitThrough();
            _window.inkCanvas.IsHitTestVisible = true;
            _window.inkCanvas.Visibility = Visibility.Visible;
        }

        private async Task FoldRoundTrip(ToolbarPosition position, int preset, bool animate)
        {
            await Prepare(position, animate, preset);
            bool vertical = position == ToolbarPosition.Top || position == ToolbarPosition.Bottom;
            double Coordinate() => vertical ? OwnerBar.X : OwnerBar.Y;
            var home = OwnerBar;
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
                    if (fold) Folded(); else { Expanded(); Near(home.X, OwnerBar.X, "home X", 1); Near(home.Y, OwnerBar.Y, "home Y", 1); }
                    foreach (var part in new FrameworkElement[] { _window.ViewboxFloatingBar, _window.LeftSidePanel, _window.RightSidePanel })
                        Check(part.RenderTransform.Value.IsIdentity, $"{part.Name}: residual translation {part.RenderTransform.Value}");
                });
            }
        }
    }
}
