using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Ink_Canvas;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private async Task MenuCases()
        {
            var menus = new[]
            {
                ("tools", _window.BorderTools), ("pen", _window.PenPalette), ("eraser", _window.EraserSizePanel),
                ("shapeDraw", _window.BorderDrawShape), ("gesture", _window.TwoFingerGestureBorder)
            }.Select(entry => (id: entry.Item1, popup: entry.Item2, content: (FrameworkElement)entry.Item2.Child)).ToArray();
            foreach (var orientation in new[] { ToolbarPosition.Right, ToolbarPosition.Top })
                foreach (var menu in menus)
                    await Case($"{orientation}: {menu.id} popup opens, closes, and reopens", () => MenuRoundTrip(orientation, menu.id, menu.popup, menu.content));
            await Case("menu reverses opening and closing without resetting the current frame", () => ReverseMenu(menus[0].content));
            await Case("toolbar click during motion opens only the latest requested menu", WaitForToolbarBeforeMenu);
            await Case("menu replays its opening animation after immediate dismissal", () => ReopenDismissedMenu(menus[0].content));
            await Case("menu replays its opening animation after dismissal during entry", () => ReopenDismissedMenu(menus[0].content, dismissDuringEntry: true));
            await Case("popup touch configuration disables stylus gestures on PopupRoot", VerifyPopupTouchGesturesDisabled);
            await Case("menu buttons and popup tabs execute on first touch tap despite micro-drift", VerifyMenuControlsFirstTapReliability);
        }

        private async Task PrepareMenu(ToolbarPosition position, string id = "tools")
        {
            // A short toolbar leaves room around each trigger, including tall menus on high-DPI displays.
            const string layout = "animation-menus";
            ToolbarRegistry.SaveConfigFile(layout, new ToolbarLayoutSettings
            {
                Components = new[] { "cursor", "pen", id }.Distinct().Select(item => new ToolbarComponentEntry
                {
                    Id = "builtin." + item, HidingRuleset = ToolbarRuleset.AlwaysShow()
                }).ToList()
            });
            await Prepare(position, scale: 0.8, layout: layout);
            MainWindow.Settings.Appearance.FloatingBarMenuOpacity = 0.85;
            _window.SetAnnotationModeFromAutomation(true);
            await Until("annotation controls visible", () => Idle && View(id).IsVisible);
            // 工具栏视树已搬到紧凑小窗：Viewport/Bar 都是窗口局部坐标，
            // 而落位真值是主窗口客户区的 FloatingBarTargetMargin。
            // 这里按主窗口口径选一个留出菜单空间的位置，再用把手的 owner 坐标喂给 pointDesktop。
            double hostWidth = _window.ActualWidth;
            double hostHeight = _window.ActualHeight;
            double target = Vertical
                ? Math.Max(0, (hostHeight - Bar.Height) / 2)
                : hostHeight * 0.77;
            double headOffsetY = Head.Y - Bar.Y;
            var margin = _window.FloatingBarTargetMargin;
            double ownerHeadX = margin.Left + (Head.X - Bar.X);
            _window.pointDesktop = Vertical
                ? new Point(hostWidth * 0.72, target)
                : new Point(ownerHeadX, target + headOffsetY);
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded, skipAnimation: true);
            double ExpectedHeadY() => target + (Vertical ? 0 : Head.Y - Bar.Y);
            await Until("menu anchors laid out", () =>
            {
                if (!Idle) return false;
                var current = _window.FloatingBarTargetMargin;
                double headY = current.Top + (Head.Y - Bar.Y);
                return Math.Abs(headY - ExpectedHeadY()) < 1.1;
            });
        }

        private readonly record struct MenuFrame(double Opacity, double Scale, double Overflow, bool HasWindow);

        private static MenuFrame SampleMenu(Popup menu, FrameworkElement content)
        {
            if (!menu.IsOpen || !content.IsVisible || PresentationSource.FromVisual(content) is not HwndSource source ||
                source.RootVisual is not FrameworkElement host || host.ActualWidth == 0 || host.ActualHeight == 0)
                return default;
            var visual = Bounds(content, host);
            var overflow = Math.Max(Math.Max(-visual.Left, -visual.Top), Math.Max(visual.Right - host.ActualWidth, visual.Bottom - host.ActualHeight));
            return new MenuFrame(content.Opacity, Scale(content), overflow, true);
        }

        private async Task MenuRoundTrip(ToolbarPosition position, string id, Popup menu, FrameworkElement content)
        {
            await PrepareMenu(position, id);
            var button = View(id);
            Check(ReferenceEquals(button, menu.PlacementTarget), "popup is not anchored on its toolbar button");
            Point? first = null;
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    var open = await Record("open menu", () => Do(() => AnimationsHelper.ShowPopupWithSlideAndFade(menu)),
                        () => SampleMenu(menu, content), () => MenuOpened(menu, content));
                    VerifyMenuFrames(open, "opening");
                    var anchor = PopupPlacement(button, content);
                    if (first.HasValue) AtPoint(first.Value, anchor, "popup reopened at the same screen position");
                    first = anchor;
                    await Hold("open popup state", () =>
                    {
                        Check(MenuOpened(menu, content), "open popup did not stay open at full size");
                        Near(0.85, content.Opacity, "open menu opacity");
                    });

                    var close = await Record("close menu", () => Do(() => AnimationsHelper.HidePopupWithSlideAndFade(menu)),
                        () => SampleMenu(menu, content), () => !menu.IsOpen);
                    VerifyMenuFrames(close, "closing");
                    await Hold("closed popup state", () => Check(!menu.IsOpen && PresentationSource.FromVisual(content) == null,
                        "closed menu still has a presentation source"));
                }
            }
            finally { await CloseMenu(menu); }
        }

        private static async Task CloseMenu(Popup menu)
        {
            if (!menu.IsOpen) return;
            AnimationsHelper.HidePopupWithSlideAndFade(menu);
            try { await Until("clean up popup", () => !menu.IsOpen); }
            finally { menu.IsOpen = false; }
        }

        private static bool MenuOpened(Popup menu, FrameworkElement content)
            => menu.IsOpen && content.IsVisible && content.RenderTransform.Value.IsIdentity && content.Opacity >= 0.84999;

        private static void VerifyMenuFrames(System.Collections.Generic.IEnumerable<MenuFrame> trace, string direction)
        {
            var samples = trace.Where(frame => frame.HasWindow).ToArray();
            Check(samples.Length > 2, $"{direction}: popup rendered only {samples.Length} frames");
            Travel(samples.Select(frame => frame.Opacity), direction == "opening" ? 0 : 0.85,
                direction == "opening" ? 0.85 : 0, true, direction + " opacity", 0.01);
            Check(samples.Any(frame => frame.Scale < 0.9), $"{direction}: never shrank below full size");
            double peak = samples.Max(frame => frame.Scale);
            Check(peak >= 1.025 && peak <= 1.055, $"{direction}: expected a small overshoot, observed {peak:F3}");
            Check(samples.All(frame => double.IsFinite(frame.Overflow) && frame.Overflow <= 1.5),
                $"{direction}: menu content outside its popup window by {samples.Max(frame => frame.Overflow):F2} DIP");
        }

        private Point PopupPlacement(FrameworkElement button, FrameworkElement content)
        {
            var menuOrigin = content.PointToScreen(new Point());
            var menuBottomRight = content.PointToScreen(new Point(content.ActualWidth, content.ActualHeight));
            var trigger = button.PointToScreen(new Point());
            var triggerEnd = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
            if (Vertical)
            {
                Near(8, trigger.X - menuBottomRight.X, "popup gap to button on left (device pixels)", 2);
                Near((trigger.Y + triggerEnd.Y) / 2, (menuOrigin.Y + menuBottomRight.Y) / 2, "popup centered beside button", 2);
            }
            else
            {
                Near(8, trigger.Y - menuBottomRight.Y, "popup gap to button above (device pixels)", 2);
                Near((trigger.X + triggerEnd.X) / 2, (menuOrigin.X + menuBottomRight.X) / 2, "popup centered above button", 2);
            }
            return menuOrigin;
        }

        private async Task ReverseMenu(FrameworkElement content)
        {
            await PrepareMenu(ToolbarPosition.Right);
            var menu = _window.BorderTools;
            try
            {
                AnimationsHelper.ShowPopupWithSlideAndFade(menu);
                await Until("menu opening", () => content.Opacity is > 0.29 and < 0.6);
                var opening = content.RenderTransform.Value;
                var opacity = content.Opacity;
                AnimationsHelper.HidePopupWithSlideAndFade(menu);
                double afterHide = Scale(content);
                // 采样到再次调用之间会推进 1～2 帧：只要求方向连续、没有重置到起点。
                Check(afterHide >= opening.M11 - 0.01 && afterHide <= opening.M11 + 0.08,
                    $"hide continues current scale: opening={opening.M11:F3}, after={afterHide:F3}");
                Near(opacity, content.Opacity, "hide continues current opacity", 0.01);
                await Until("menu reversing", () => menu.IsOpen && content.Opacity < opacity - 0.04);
                var closing = content.RenderTransform.Value;
                AnimationsHelper.ShowPopupWithSlideAndFade(menu);
                double afterShow = Scale(content);
                Check(afterShow <= closing.M11 + 0.01 && afterShow >= closing.M11 - 0.08,
                    $"show continues current scale: closing={closing.M11:F3}, after={afterShow:F3}");
                await Until("menu open after reversal", () => MenuOpened(menu, content));
                await Hold("stale close cannot hide menu", () => Check(MenuOpened(menu, content), "menu closed after reopening"));
            }
            finally { await CloseMenu(menu); }
        }

        private async Task ReopenDismissedMenu(FrameworkElement content, bool dismissDuringEntry = false)
        {
            await PrepareMenu(ToolbarPosition.Right);
            var menu = _window.BorderTools;
            var button = (FrameworkElement)View("tools").FindName("ButtonPanel");
            try
            {
                MouseUp(button);
                var initialOpacity = content.Opacity;
                if (dismissDuringEntry)
                    await Until("menu partway through entry", () => menu.IsOpen && content.Opacity is > 0.32 and < 0.70);
                else
                    await Until("fully open before immediate close", () => MenuOpened(menu, content));
                _window.CloseAllPopups();
                await Hold("dismissed immediately", () => Check(!menu.IsOpen && PresentationSource.FromVisual(content) == null,
                    "immediate dismissal left a popup window"));
                var trace = await Record("reopen after immediate close", () => Do(() =>
                    {
                        MouseUp(button);
                        Near(initialOpacity, content.Opacity, "reopened menu starts at the same opacity as the first opening", 0.01);
                    }), () => SampleMenu(menu, content), () => MenuOpened(menu, content));
                await Hold("reopened menu stays visible", () => Check(MenuOpened(menu, content), "reopened menu does not stay visible"));
                VerifyMenuFrames(trace, "opening");
            }
            finally { await CloseMenu(menu); }
        }

        private async Task WaitForToolbarBeforeMenu()
        {
            await PrepareMenu(ToolbarPosition.Right);
            try
            {
                _window.pointDesktop = new Point(_window.ActualWidth * 0.3, _window.ActualHeight * 0.48);
                _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
                await Until("bar moving before menu clicks", () => !Idle);
                int obsolete = 0;
                _window.RunToolbarUiAction("older-click", () => obsolete++);
                var trigger = (FrameworkElement)View("tools").FindName("ButtonPanel");
                MouseUp(trigger);
                Check(!_window.BorderTools.IsOpen && obsolete == 0, "menu work ran synchronously during motion");
                await Until("latest click opens menu", () => Idle && _window.BorderTools.IsOpen);
                await Hold("only latest action ran", () => Check(obsolete == 0 && _window.BorderTools.IsOpen, "a superseded action ran"));
            }
            finally { await CloseMenu(_window.BorderTools); }
        }

        private async Task VerifyPopupTouchGesturesDisabled()
        {
            await PrepareMenu(ToolbarPosition.Right, "pen");
            var popup = _window.PenPalette;
            var content = (FrameworkElement)popup.Child;
            try
            {
                await Record("open pen palette", () => Do(() => AnimationsHelper.ShowPopupWithSlideAndFade(popup)),
                    () => SampleMenu(popup, content), () => MenuOpened(popup, content));
                Check(!System.Windows.Input.Stylus.GetIsPressAndHoldEnabled(popup), "Popup PressAndHold must be disabled");
                Check(!System.Windows.Input.Stylus.GetIsFlicksEnabled(popup), "Popup Flicks must be disabled");
                var source = PresentationSource.FromVisual(content) as HwndSource;
                Check(source?.RootVisual != null, "PopupRoot source missing");
                Check(!System.Windows.Input.Stylus.GetIsPressAndHoldEnabled(source.RootVisual), "PopupRoot PressAndHold must be disabled");
                Check(!System.Windows.Input.Stylus.GetIsFlicksEnabled(source.RootVisual), "PopupRoot Flicks must be disabled");
            }
            finally { await CloseMenu(popup); }
        }

        private async Task VerifyMenuControlsFirstTapReliability()
        {
            await PrepareMenu(ToolbarPosition.Right, "tools");
            // 1. 验证弹出层中的 Tab 栏与配色切换 Border 在首下微偏移抬起时不丢失也不重复触发。
            var penPopup = _window.PenPalette;
            var penContent = _window.PenPalettePopupContent;
            try
            {
                AnimationsHelper.ShowPopupWithSlideAndFade(penPopup);
                await Until("pen palette open", () => MenuOpened(penPopup, (FrameworkElement)penPopup.Child));

                var tabBar = penContent.TabBar;
                var tabsPanel = (System.Windows.Controls.Panel)tabBar.FindName("TabsPanel");
                Check(tabsPanel != null && tabsPanel.Children.Count >= 2, "tab elements missing");
                // 切换 Tab 会驱动真实的笔刷/荧光笔切换逻辑（隔离夹具里没有那套服务），
                // 这里只校验每个 Tab 已关闭长按手势并拿到了统一轻点处理。
                foreach (FrameworkElement tab in tabsPanel.Children)
                {
                    Check(!System.Windows.Input.Stylus.GetIsPressAndHoldEnabled(tab),
                        "popup tab did not disable PressAndHold");
                    Check(tab.IsHitTestVisible, "popup tab is not hit testable");
                }

                // 独立 PopupTabTitleBar 轻点切换：验证首下触摸/鼠标（含 MouseLeave 抖动）立即切到目标页签。
                var standaloneTabBar = new Ink_Canvas.Controls.PopupTabTitleBar();
                standaloneTabBar.Tabs.Add(new Ink_Canvas.Controls.PopupTabItem { Header = "Tab A" });
                standaloneTabBar.Tabs.Add(new Ink_Canvas.Controls.PopupTabItem { Header = "Tab B" });
                standaloneTabBar.Measure(new Size(260, 40));
                standaloneTabBar.Arrange(new Rect(0, 0, 260, 40));
                var standalonePanel = (System.Windows.Controls.Panel)standaloneTabBar.FindName("TabsPanel");
                Check(standalonePanel != null && standalonePanel.Children.Count == 2, "standalone tab items missing");
                var secondTab = (FrameworkElement)standalonePanel.Children[1];
                secondTab.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = System.Windows.Input.Mouse.MouseDownEvent });
                secondTab.RaiseEvent(new System.Windows.Input.MouseEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
                { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
                MouseUp(secondTab);
                Check(standaloneTabBar.SelectedIndex == 1,
                    $"standalone PopupTabTitleBar expected SelectedIndex=1 on first tap, got {standaloneTabBar.SelectedIndex}");

                // 2. 验证 ToolMenuButton / GeometryButton / PenColorButton / 真实 TouchDevice 在 MouseLeave 抖动后仍首下触发且不重入。
                var toolBtn = _window.SettingsToolBtn;
                if (toolBtn != null)
                {
                    int toolClicks = 0;
                    System.Windows.Input.MouseButtonEventHandler handler = (_, _) => toolClicks++;
                    toolBtn.ButtonMouseUp += handler;
                    try
                    {
                        toolBtn.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                        { RoutedEvent = System.Windows.Input.Mouse.MouseDownEvent });
                        toolBtn.RaiseEvent(new System.Windows.Input.MouseEventArgs(
                            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
                        { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
                        MouseUp(toolBtn);
                        Check(toolClicks == 1, $"ToolMenuButton expected 1 tap after MouseLeave jitter, got {toolClicks}");
                    }
                    finally { toolBtn.ButtonMouseUp -= handler; }
                }

                var geoBtn = _window.ImageDrawLine;
                if (geoBtn != null)
                {
                    int geoDowns = 0, geoUps = 0;
                    System.Windows.Input.MouseButtonEventHandler downHandler = (_, _) => geoDowns++;
                    System.Windows.Input.MouseButtonEventHandler upHandler = (_, _) => geoUps++;
                    geoBtn.ButtonMouseDown += downHandler;
                    geoBtn.ButtonMouseUp += upHandler;
                    try
                    {
                        geoBtn.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                        { RoutedEvent = System.Windows.Input.Mouse.MouseDownEvent });
                        geoBtn.RaiseEvent(new System.Windows.Input.MouseEventArgs(
                            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount)
                        { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
                        MouseUp(geoBtn);
                        Check(geoDowns == 1 && geoUps == 1, $"GeometryButton expected paired 1 down / 1 up, got {geoDowns}/{geoUps}");
                    }
                    finally
                    {
                        geoBtn.ButtonMouseDown -= downHandler;
                        geoBtn.ButtonMouseUp -= upHandler;
                    }
                }
                var colorBtn = penContent.DefaultPenColorRed;
                if (colorBtn != null)
                {
                    int colorTaps = 0;
                    System.Windows.Input.MouseButtonEventHandler handler = (_, _) => colorTaps++;
                    colorBtn.ButtonMouseUp += handler;
                    try
                    {
                        var source = PresentationSource.FromVisual(colorBtn);
                        var touch = new SyntheticMenuTouchDevice(91001, source, colorBtn);
                        touch.SetPosition(new Point(8, 8));
                        colorBtn.RaiseEvent(new System.Windows.Input.TouchEventArgs(touch, Environment.TickCount)
                        { RoutedEvent = UIElement.TouchDownEvent });
                        // 指尖抬起时轻微偏移（仍处于 12 DIP 容差内）
                        touch.SetPosition(new Point(-6, 12));
                        colorBtn.RaiseEvent(new System.Windows.Input.TouchEventArgs(touch, Environment.TickCount)
                        { RoutedEvent = UIElement.TouchUpEvent });
                        Check(colorTaps == 1, $"PenColorButton first touch tap expected 1, got {colorTaps}");

                        // 模拟随后若再滑动超出容差则取消
                        touch.SetPosition(new Point(8, 8));
                        colorBtn.RaiseEvent(new System.Windows.Input.TouchEventArgs(touch, Environment.TickCount)
                        { RoutedEvent = UIElement.TouchDownEvent });
                        touch.SetPosition(new Point(200, 200));
                        colorBtn.RaiseEvent(new System.Windows.Input.TouchEventArgs(touch, Environment.TickCount)
                        { RoutedEvent = UIElement.TouchUpEvent });
                        Check(colorTaps == 1, $"PenColorButton far drag release should cancel, got {colorTaps}");

                        // 模拟弹窗在按下中途被隐藏后重新显示：不能锁死后续首下轻点。
                        touch.SetPosition(new Point(8, 8));
                        colorBtn.RaiseEvent(new System.Windows.Input.TouchEventArgs(touch, Environment.TickCount)
                        { RoutedEvent = UIElement.TouchDownEvent });
                        colorBtn.Visibility = Visibility.Collapsed;
                        colorBtn.Visibility = Visibility.Visible;
                        touch.SetPosition(new Point(10, 10));
                        colorBtn.RaiseEvent(new System.Windows.Input.TouchEventArgs(touch, Environment.TickCount)
                        { RoutedEvent = UIElement.TouchDownEvent });
                        touch.SetPosition(new Point(12, 12));
                        colorBtn.RaiseEvent(new System.Windows.Input.TouchEventArgs(touch, Environment.TickCount)
                        { RoutedEvent = UIElement.TouchUpEvent });
                        Check(colorTaps == 2, $"PenColorButton tap after hide/show recovery expected 2, got {colorTaps}");
                    }
                    finally { colorBtn.ButtonMouseUp -= handler; }
                }
            }
            finally { await CloseMenu(penPopup); }
            await Task.CompletedTask;
        }

        private sealed class SyntheticMenuTouchDevice : System.Windows.Input.TouchDevice
        {
            private readonly IInputElement _target;
            private Point _pos;

            public SyntheticMenuTouchDevice(int id, PresentationSource source, IInputElement target) : base(id)
            {
                _target = target;
                if (source != null) SetActiveSource(source);
            }

            public void SetPosition(Point pos) => _pos = pos;

            public override System.Windows.Input.TouchPoint GetTouchPoint(IInputElement relativeTo)
                => new(this, _pos, new Rect(_pos, new Size(2, 2)), System.Windows.Input.TouchAction.Move);

            public override System.Windows.Input.TouchPointCollection GetIntermediateTouchPoints(IInputElement relativeTo)
                => new() { GetTouchPoint(relativeTo) };
        }
    }
}
