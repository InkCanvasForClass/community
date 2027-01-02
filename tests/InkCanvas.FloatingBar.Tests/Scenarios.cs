using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Ink_Canvas;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private readonly MainWindow _window;
        private readonly string _filter;
        private int passed, failed;

        internal Scenarios(MainWindow window, string filter)
        {
            _window = window;
            _filter = filter;
        }
        private FrameworkElement Root => _window.FloatingToolbarWindowInstance.RootGrid;
        private Rect Bar => Bounds(_window.GridFloatingBarContainer, Root);
        private Rect Viewport => new Rect(Root.RenderSize);
        private bool Idle => !_window.IsFloatingBarMotionActive;

        internal async Task<int> Run()
        {
            await FlickerAuditCases();
            await WindowCases();
            await ComponentCases();
            await InteractionCases();
            await PptAutoFoldCases();
            await DockingCases();
            await SelectionCases();
            await SelectionDisplayCases();
            await MenuCases();
            if (_window.IsNativeCompositionActive)
            {
                await Case("Wet ink backends keep native dry layers below the whiteboard toolbar and forward toolbar clicks",
                    WetInkBackendLayerSmoke);
            }
            await Case("Handy settings maximize keeps content in the work area and restores backdrop",
                HandySettingsMaximizeAndRestore);
            await Case("OOBE window maximize clamps to work area and strips native caption buttons",
                OobeWindowMaximizeAndChrome);
            if (passed + failed == 0)
            {
                Console.Error.WriteLine($"No test matches '{_filter}'.");
                return 2;
            }
            Console.WriteLine($"Floating bar: {passed} passed, {failed} failed.");
            return failed == 0 ? 0 : 1;
        }

        private async Task Case(string name, Func<Task> test)
        {
            if (_filter != null && !name.Contains(_filter, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                await test();
                passed++;
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                failed++;
                Console.Error.WriteLine($"FAIL {name}: {ex}");
            }
        }

        private async Task Prepare(ToolbarPosition position = ToolbarPosition.Right, bool animated = true, int preset = 1,
            double scale = 1, string layout = "default")
        {
            MainWindow.Settings.ToolbarConfigName = layout;
            var appearance = MainWindow.Settings.Appearance;
            appearance.DisableToolbarAnimation = true;
            appearance.EnableIdleMiniBar = false;
            appearance.IdleMiniBarAutoRestoreSeconds = 0;
            appearance.IsAutoCollapseQuickPanel = false;
            appearance.IsShowQuickPanel = true;
            appearance.ToolbarPosition = position;
            appearance.HorizontalToolbarDockEdge = HorizontalToolbarDockEdge.Bottom;
            appearance.VerticalToolbarDockEdge = VerticalToolbarDockEdge.Right;
            appearance.ToolbarMotionPreset = preset;
            appearance.ViewboxFloatingBarScaleTransformValue = scale;
            appearance.EnableFloatingBarShadow = true;
            appearance.CompactFloatingBar = false;
            MainWindow.Settings.Automation.ThoroughlyHideWhenFolded = false;
            appearance.ToolbarHideButtonMode = ToolbarHideButtonMode.HideEntireInterface;
            MainWindow.Settings.Automation.IsAutoEnterAnnotationModeWhenExitFoldMode = false;
            MainWindow.Settings.Advanced.FollowMouseForScreenSelection = false;
            MainWindow.Settings.Advanced.IsEnableAvoidFullScreenHelper = false;
            AnimationSpeed.Set(1);
            _window.currentMode = 0;
            _window.IsInPPTPresentationMode = false;
            _window.StopAutoCollapseQuickPanelTimer();
            _window.ApplyIdleMiniBarEnabled(false);
            ToolbarRegistry.IsContentCollapsedByUser = false;
            _window.SetAnnotationModeFromAutomation(false);
            await _window.UnFoldFloatingBar(null).WaitAsync(Deadline);
            _window.RebuildToolbar();
            _window.ShowFloatingBar(FloatingBarPlacement.DesktopExpanded, skipAnimation: true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Until("expanded fixture", () => Idle && _window.ViewboxFloatingBar.IsVisible && Bar.IntersectsWith(Viewport));
            Check(_window.ToolbarHost.FindView("builtin.pen") is FrameworkElement, "fixture has no pen component");
            appearance.DisableToolbarAnimation = !animated;
            _window.UpdateToolbarComponentVisibility();
        }

        private static Task Do(Action action) { action(); return Task.CompletedTask; }

        private static void CheckShadowFollows(Rect expected, Rect actual, string label, double tolerance = 1)
        {
            Check(!actual.IsEmpty, $"{label}: shadow has no geometry");
            Near(expected.Left, actual.Left, $"{label} left", tolerance);
            Near(expected.Top, actual.Top, $"{label} top", tolerance);
            Near(expected.Right, actual.Right, $"{label} right", tolerance);
            Near(expected.Bottom, actual.Bottom, $"{label} bottom", tolerance);
        }

        private static Rect ExpectedShadowBounds(Panel panel, Visual ancestor)
        {
            Rect result = Rect.Empty;
            foreach (UIElement element in panel.Children.OfType<UIElement>())
            {
                if (element is not FrameworkElement child
                    || !child.IsVisible || child.Visibility != Visibility.Visible
                    || child.Opacity <= 0.001
                    || child.ActualWidth <= 0.1 || child.ActualHeight <= 0.1)
                    continue;

                Rect bounds = child.TransformToAncestor(ancestor)
                    .TransformBounds(new Rect(child.RenderSize));
                if (bounds.Width > 0.1 && bounds.Height > 0.1)
                    result.Union(bounds);
            }
            return result;
        }
    }
}
