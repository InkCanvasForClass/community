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
            var y = Vertical ? (Viewport.Height - Bar.Height) / 2 : Viewport.Height * 0.77;
            _window.pointDesktop = new Point(Vertical ? Viewport.Width * 0.72 : Bar.X, y + Head.Y - Bar.Y);
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded, skipAnimation: true);
            await Until("menu anchors laid out", () => Idle && Math.Abs(Bar.Y - y) < 1.1);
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
                Near(opening.M11, Scale(content), "hide continues current scale", 0.01);
                Near(opacity, content.Opacity, "hide continues current opacity", 0.01);
                await Until("menu reversing", () => menu.IsOpen && content.Opacity < opacity - 0.04);
                var closing = content.RenderTransform.Value;
                AnimationsHelper.ShowPopupWithSlideAndFade(menu);
                Near(closing.M11, Scale(content), "show continues current scale", 0.01);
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
                _window.pointDesktop = new Point(100, Viewport.Height * 0.48);
                _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded);
                await Until("bar moving before menu clicks", () => !Idle && !_window.ViewboxFloatingBar.RenderTransform.Value.IsIdentity);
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
    }
}
