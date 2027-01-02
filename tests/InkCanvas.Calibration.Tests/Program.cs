using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar;
using Ink_Canvas.Controls.Toolbar.BoardToolbar;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.SettingsHost;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Ink_Canvas.Windows.SettingsViews.Pages;
using InkCanvasPPTAgent.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InkCanvas.Calibration.Tests
{
    internal static class Program
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [STAThread]
        private static int Main(string[] args)
        {
            if (CameraPipelineBenchmarkTests.TryDispatch(args, out int benchmarkExit))
                return benchmarkExit;

            var app = new Application();
            app.Resources.MergedDictionaries.Add(new HandyControl.Themes.ThemeResources());
            app.Resources.MergedDictionaries.Add(new HandyControl.Themes.Theme());
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(
                    "pack://application:,,,/InkCanvas.Controls;component/Themes/SettingsSwitch.xaml",
                    UriKind.Absolute)
            });
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(
                    "pack://application:,,,/InkCanvasForClass;component/Windows/SettingsViews/Handy/SettingsComponents.xaml",
                    UriKind.Absolute)
            });
            app.Resources[typeof(TextBlock)] = new Style(typeof(TextBlock));
            app.Resources["SettingsSectionHeaderStyle"] = new Style(typeof(TextBlock));
            app.Resources["MonoUIFontFamily"] = new FontFamily("Consolas");
            app.Resources["SecondaryTextBrush"] = Brushes.Gray;
            app.Resources["BorderBrush"] = Brushes.Gray;
            string testInstallRoot = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
            string testRoot = Path.Combine(testInstallRoot, "data");
            Directory.CreateDirectory(testRoot);
            App.InstallRootPath = testInstallRoot;
            App.RootPath = testRoot;
            SettingsManager.Settings = new Settings();
            if (UInk.UInkReaderTests.IsRequested(args)) return UInk.UInkReaderTests.Dispatch(args);
            if (Array.IndexOf(args, "--camera-element-smoke") >= 0)
                return CameraRawElementSmokeTests.Run(args);
            int failed = 0;
            var tests = new Action[] { TouchCalibrationTests.RunAll, PageConstruction, PointRouteSaves, AreaRouteSaves, FailedSaveRetainsDraft,
                SpringSolverTests.RunAll, InkeysMotionMathTests.RunAll, PopupCurveTests.RunAll, PopupTimingTests.RunAll,
                PalmGroupInputTests.RunAll, PalmEraserUsesBatchedEraseHistory, CalibrationPreviewSuppressesRemainingFingers, CalibrationPreviewOwnsTouchInput,
                TemporaryPalmModePreservesAnnotation, PendingPointGroupPreservesAnnotation, TemporaryPalmModeDoesNotNotifyPlugin,
                EraserSizeSelectionAppliesImmediately, PptEndUsesManagedSnapshot, PptEndRequestDoesNotBlockCaller,
                PptOpacityUpdateWaitsForDispatcher,
                AutoStartMigrationPreservesOtherSettings, AutoStartMigrationKeepsExplicitValues,
                AutoStartMigrationRetriesAfterWriteFailure, AutoStartMigrationPreservesInvalidConfig,
                AutoStartMigrationCreatesMissingConfig, AutoStartMigrationReadsCurrentConfig,
                AutoStartMigrationHandlesMissingStartup, BackgroundPatternSettingRoundTrips,
                RandomDrawSettingsTests.RunAll,
                ToolbarHideButtonModeSetting,
                BoardRoamingTests.RunAll, InkWetInkRoutingTests.RunAll, HudDiagnosticsTests.RunAll,
                CanvasGestureTests.RunAll, EdgeExpandHintTests.RunAll,
                ToolbarLibraryDefaults, ToolPenEraserGroupModes, ShapeToolButtonFeedbackMovesAndClears,
                ChickenSoupMigrationDoesNotAddMottosWhenCustomSchemeSelectedOrPresetsEmpty,
                ChickenSoupMigrationPreservesExistingSelectedPresets,
                ChickenSoupMigrationMigratesLegacySourceToNewFormat,
                HandyWindowChromeKeepsNativeAnimationStyles, InstallationPathGuardRejectsTransferFolders,
                HandyChromeWindowDefaults, HandyChromeSurfaceCoverage,
                WindowBackdropOpacityBehavior,
                WindowTopmostZOrderTests.RunAll,
                InkResourceCacheTests.RunAll, HotkeyRegistrationTests.RunAll, FloatingBarEdgeFlip,
                StrokeFileOpenTests.RunAll, CameraProviderRegistryTests.RunAll, CameraPropertyPolicyTests.RunAll,
                InkGeometrySemanticTests.RunAll,
                GpuInkRendererTests.RunAll, DialogInfrastructureTests.RunAll, AutoUpdateSelectionTests.RunAll,
                VersionedUpdateTests.RunAll, UpdatePolicyTests.RunAll };
            if (Array.IndexOf(args, "--gpu-ink-only") >= 0) tests = new Action[] { GpuInkRendererTests.RunAll };
            if (Array.IndexOf(args, "--present-benchmark") >= 0)
                tests = new Action[] { GpuInkRendererTests.RunPresentationBenchmark };
            if (Array.IndexOf(args, "--toolbar-edge-only") >= 0) tests = new Action[] { InkeysMotionMathTests.RunAll, FloatingBarEdgeFlip };
            if (Array.IndexOf(args, "--motion-only") >= 0) tests = new Action[] { SpringSolverTests.RunAll, InkeysMotionMathTests.RunAll, PopupCurveTests.RunAll, PopupTimingTests.RunAll };
            if (Array.IndexOf(args, "--stroke-file-only") >= 0) tests = new Action[] { StrokeFileOpenTests.RunAll };
            if (Array.IndexOf(args, "--pages-only") >= 0) tests = new Action[] { PageConstruction, RandomDrawSettingsTests.RunAll, VideoBoothToolbarDefaults, ToolbarLibraryDefaults, ToolPenEraserGroupModes, ShapeToolButtonFeedbackMovesAndClears, ToolbarGroupLayoutDirection, SettingsWindowNavigationState };
            if (Array.IndexOf(args, "--settings-window-ui") >= 0) return ShowSettingsWindow(app);
            if (Array.IndexOf(args, "--settings-window-ui-light") >= 0)
            {
                SettingsManager.Settings.Appearance.Theme = 0;
                return ShowSettingsWindow(app);
            }
            if (Array.IndexOf(args, "--settings-window-ui-dark") >= 0)
            {
                SettingsManager.Settings.Appearance.Theme = 1;
                return ShowSettingsWindow(app);
            }
            if (Array.IndexOf(args, "--calibration-only") >= 0) tests = new Action[] { TouchCalibrationTests.RunAll };
            if (Array.IndexOf(args, "--palm-only") >= 0) tests = new Action[] { PalmGroupInputTests.RunAll, PalmEraserUsesBatchedEraseHistory };
            if (Array.IndexOf(args, "--camera-provider-only") >= 0) tests = new Action[] { CameraProviderRegistryTests.RunAll };
            if (Array.IndexOf(args, "--camera-property-only") >= 0) tests = new Action[] { CameraPropertyPolicyTests.RunAll };
            if (Array.IndexOf(args, "--geometry-only") >= 0) tests = new Action[] { InkGeometrySemanticTests.RunAll };
            if (Array.IndexOf(args, "--ppt-only") >= 0) tests = new Action[] { PptEndUsesManagedSnapshot, PptEndRequestDoesNotBlockCaller, PptOpacityUpdateWaitsForDispatcher };
            if (Array.IndexOf(args, "--dialogs-only") >= 0) tests = new Action[] { DialogInfrastructureTests.RunAll };
            if (Array.IndexOf(args, "--update-only") >= 0)
                tests = new Action[] { AutoUpdateSelectionTests.RunAll, VersionedUpdateTests.RunAll, UpdatePolicyTests.RunAll };
            if (Array.IndexOf(args, "--roaming-only") >= 0) tests = new Action[] { BoardRoamingTests.RunAll };
            if (Array.IndexOf(args, "--roaming-benchmark") >= 0) tests = new Action[] { BoardRoamingTests.Benchmark };
            if (Array.IndexOf(args, "--blank-one-stroke") >= 0) tests = new Action[] { BoardRoamingTests.BlankOneStrokeRoamBenchmark };
            if (Array.IndexOf(args, "--uink-benchmark") >= 0) tests = new Action[] { BoardRoamingTests.UInkBenchmark };
            if (Array.IndexOf(args, "--uink-one-stroke") >= 0) tests = new Action[] { BoardRoamingTests.UInkOneStrokeRoamBenchmark };
            if (Array.IndexOf(args, "--uink-selection") >= 0) tests = new Action[] { BoardRoamingTests.UInkSelectionTransformBenchmark };
            if (Array.IndexOf(args, "--uink-memory") >= 0) tests = new Action[] { BoardRoamingTests.UInkMemoryAudit };
            if (Array.IndexOf(args, "--gesture-only") >= 0) tests = new Action[] { CanvasGestureTests.RunAll };
            if (Array.IndexOf(args, "--edge-expand-only") >= 0) tests = new Action[] { EdgeExpandHintTests.RunAll };
            if (Array.IndexOf(args, "--ink-routing-only") >= 0) tests = new Action[] { InkWetInkRoutingTests.RunAll };
            if (Array.IndexOf(args, "--hud-only") >= 0) tests = new Action[] { HudDiagnosticsTests.RunAll };
            if (Array.IndexOf(args, "--cache-only") >= 0) tests = new Action[] { InkResourceCacheTests.RunAll };
            if (Array.IndexOf(args, "--hotkey-only") >= 0) tests = new Action[] { HotkeyRegistrationTests.RunAll };
            if (Array.IndexOf(args, "--rollcall-only") >= 0) tests = new Action[] { RandomDrawSettingsTests.RunAll };
            if (Array.IndexOf(args, "--window-chrome-only") >= 0)
                tests = new Action[] {
                    HandyWindowChromeKeepsNativeAnimationStyles,
                    HandyChromeWindowDefaults,
                    HandyChromeSurfaceCoverage,
                    WindowBackdropOpacityBehavior
                };
            if (Array.IndexOf(args, "--window-topmost-only") >= 0)
                tests = new Action[] { WindowTopmostZOrderTests.RunAll };
            if (Array.IndexOf(args, "--path-guard-only") >= 0)
                tests = new Action[] { InstallationPathGuardRejectsTransferFolders };
            if (Array.IndexOf(args, "--winrt-ink-only") >= 0) tests = new Action[] { WinRTInkHostTests.StartSystemPresenter };
            int gestureConfigIndex = Array.IndexOf(args, "--gesture-config");
            if (gestureConfigIndex >= 0)
            {
                if (gestureConfigIndex + 1 >= args.Length)
                {
                    Console.WriteLine("--gesture-config requires a settings file path");
                    return 2;
                }
                string configPath = args[gestureConfigIndex + 1];
                tests = tests.Concat(new Action[] { () => CanvasGestureTests.RunConfiguration(configPath) }).ToArray();
            }
            if (Array.IndexOf(args, "--calibration-preview-only") >= 0)
                tests = new Action[] { CalibrationPreviewSuppressesRemainingFingers, CalibrationPreviewOwnsTouchInput };
            foreach (var test in tests)
            {
                try { test(); Console.WriteLine("PASS " + test.Method.Name); }
                catch (Exception ex) { failed++; Console.WriteLine("FAIL " + test.Method.Name + ": " + ex.GetBaseException()); }
            }
            DeleteDirectoryWithRetry(testInstallRoot);
            Console.WriteLine($"Calibration UI: {failed} failures");
            return failed == 0 ? 0 : 1;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void CheckCategoryOrder(IEnumerable<string> categories, string[] expected, string message)
        {
            var runs = new List<string>();
            foreach (var category in categories)
            {
                if (string.IsNullOrWhiteSpace(category))
                    throw new InvalidOperationException(message + ": empty category");
                if (runs.Count == 0 || !string.Equals(runs[^1], category, StringComparison.Ordinal))
                    runs.Add(category);
            }
            if (!runs.SequenceEqual(expected))
                throw new InvalidOperationException(
                    $"{message}: expected [{string.Join(", ", expected)}], actual [{string.Join(", ", runs)}]");
        }

        private static void PalmEraserUsesBatchedEraseHistory()
        {
            Check(!MainWindow.ShouldBatchStrokeEraseHistory(InkCanvasEditingMode.None, false),
                "ordinary input must not be classified as an erase batch");
            Check(MainWindow.ShouldBatchStrokeEraseHistory(InkCanvasEditingMode.EraseByPoint, false),
                "area/point erasing must retain grouped history");
            Check(MainWindow.ShouldBatchStrokeEraseHistory(InkCanvasEditingMode.None, true),
                "palm erasing must retain grouped history while InkCanvas is temporarily disabled");
        }

        private static void DeleteDirectoryWithRetry(string path)
        {
            if (!Directory.Exists(path)) return;

            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    Directory.Delete(path, true);
                    return;
                }
                catch (IOException) when (attempt < 9)
                {
                    Thread.Sleep(50);
                }
            }
        }

        private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Members).GetValue(target);
        private static void Set(object target, string name, object value) => target.GetType().GetField(name, Members).SetValue(target, value);
        private static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, Members).Invoke(target, args);

        private static void FloatingBarEdgeFlip()
        {
            var previousSettings = SettingsManager.Settings;
            var previousShutdown = Application.Current.ShutdownMode;
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            // Initialize WPF only, without starting the canvas, plugins or background services.
            typeof(Window).GetConstructor(Type.EmptyTypes).Invoke(window, Array.Empty<object>());
            var lifecycleField = typeof(MainWindow).GetField("_pptPresentationLifecycle", Members);
            if (lifecycleField != null && lifecycleField.GetValue(window) == null)
                lifecycleField.SetValue(window, Activator.CreateInstance(lifecycleField.FieldType, true));
            var targetMarginProperty = typeof(MainWindow).GetProperty("FloatingBarTargetMargin", Members);
            Window toolbar = null;
            try
            {
                SettingsManager.Settings = new Settings();
                var appearance = SettingsManager.Settings.Appearance;
                Check(!appearance.AutoFlipBackWhenSpaceSufficient,
                    "AutoFlipBackWhenSpaceSufficient must default to false");
                appearance.DisableToolbarAnimation = true;
                SettingsManager.Settings.Advanced.IsEnableAvoidFullScreenHelper = true;
                SettingsManager.Settings.Advanced.AvoidFullScreenPolicy = AvoidFullScreenPolicy.WorkArea;
                toolbar = (Window)Activator.CreateInstance(typeof(Ink_Canvas.Windows.FloatingToolbarWindow),
                    Members, null, new object[] { window }, null);
                Set(window, "_floatingToolbarWindow", toolbar);
                var springField = typeof(MainWindow).GetField("_floatingBarWindowSpring", Members);
                if (springField != null && springField.GetValue(window) == null)
                    springField.SetValue(window, Activator.CreateInstance(springField.FieldType, true));
                Set(window, "GridForFloatingBarDraging", new Grid());
                foreach (var popup in new[] { "BorderTools", "BoardBorderToolsPopup", "BorderDrawShape", "BoardBorderDrawShape" })
                    Set(window, popup, new Popup());
                var bar = (Viewbox)toolbar.FindName("ViewboxFloatingBar");
                var head = (Border)toolbar.FindName("BorderFloatingBarMoveControls");
                var root = (Panel)toolbar.FindName("StackPanelFloatingBarRoot");
                root.Children.Add(new Border { Width = 150, Height = 150 });
                head.Width = head.Height = 50;
                foreach (ToolbarPosition position in Enum.GetValues(typeof(ToolbarPosition)))
                foreach (bool flipContent in new[] { false, true })
                {
                    bool vertical = position is ToolbarPosition.Top or ToolbarPosition.Bottom;
                    bool preferEnd = position is ToolbarPosition.Left or ToolbarPosition.Top;
                    appearance.ToolbarPosition = position;
                    appearance.FlipContentOnAutoFlip = flipContent;
                    appearance.AutoFlipWhenSpaceInsufficient = true;
                    appearance.AutoFlipBackWhenSpaceSufficient = false;
                    bar.Width = vertical ? 50 : 200;
                    bar.Height = vertical ? 200 : 50;
                    Call(window, "SetToolbarHeadPosition", position);
                    double screen = (double)Call(window, vertical ? "GetFloatingBarScreenHeight" : "GetFloatingBarScreenWidth", true);
                    double edge = preferEnd ? 10 : screen - 60;
                    double oppositeEdge = preferEnd ? screen - 60 : 10;
                    double start = preferEnd ? edge - 150 : edge;
                    var initialMargin = vertical ? new Thickness(100, start, -2000, -200) : new Thickness(start, 100, -2000, -200);
                    bar.Margin = initialMargin;
                    targetMarginProperty.SetValue(window, initialMargin);
                    Set(window, "_floatingBarCenterLineTarget", screen / 2);
                    Set(window, "_floatingBarCenterTopTarget", 600d);
                    Set(window, "_floatingBarCenteredMode", false);
                    void CheckEdge(string stage, double expectedHead)
                    {
                        double extent = Field<double>(window, vertical ? "_cachedFloatingBarHeight" : "_cachedFloatingBarWidth");
                        double headExtent = Field<double>(window, vertical ? "_cachedFloatingBarHeadHeight" : "_cachedFloatingBarHeadWidth");
                        Check((root.Children.IndexOf(head) == 0) == preferEnd,
                            $"{position}/flip={flipContent}/{stage}: flipped outward " +
                            $"(head={expectedHead:F1}, extent={extent:F1}, headExtent={headExtent:F1}, screen={screen:F1})");
                        double actual = (double)Call(window, vertical ? "GetCurrentFloatingBarHeadTop" : "GetCurrentFloatingBarHeadLeft");
                        Check(Math.Abs(actual - expectedHead) < 0.01, $"{position}/{stage}: handle {expectedHead} -> {actual}");
                    }

                    Call(window, "HandleFloatingBarHeadMouseDown", new Point(0, 0), null);
                    Set(window, "downPos", new Point(-10000, -10000)); // drag, not a click
                    Call(window, "HandleFloatingBarHeadPointerMove", new Point(0, 0), null);
                    Check((root.Children.IndexOf(head) == 0) == !preferEnd,
                        $"{position}/move: flipped before release");
                    double movedHead = (double)Call(window, vertical ? "GetCurrentFloatingBarHeadTop" : "GetCurrentFloatingBarHeadLeft");
                    Check(Math.Abs(movedHead - edge) < 0.01, $"{position}/move: handle {edge} -> {movedHead}");
                    Call(window, "HandleFloatingBarHeadPointerUp", new Point(0, 0));
                    CheckEdge("release outside snap target", edge);
                    Call(window, "PlaceFloatingBarAfterHeadToggle", edge, false, true);
                    CheckEdge("collapse", edge);
                    Call(window, "PlaceFloatingBarAfterHeadToggle", edge, true, true);
                    CheckEdge("expand", edge);
                    double threshold = preferEnd ? 155 : screen - 205;
                    Call(window, "PlaceFloatingBarAfterHeadToggle", threshold, true, true);
                    CheckEdge("hysteresis", threshold);

                    // 默认关闭「空间充足时自动翻回」：移到空间充足的屏幕中央仍保持当前翻转方向
                    Call(window, "PlaceFloatingBarAfterHeadToggle", screen / 2, true, true);
                    CheckEdge("stay flipped when flip-back disabled", screen / 2);

                    // 移到另一侧边缘空间不足时，依然会自动翻回（因为当前侧空间不足）
                    Call(window, "PlaceFloatingBarAfterHeadToggle", oppositeEdge, true, true);
                    Check((root.Children.IndexOf(head) != 0) == preferEnd, $"{position}: did not flip when opposite edge lacked space");

                    // 重新翻出后开启「空间充足时自动翻回」：阈值内滞回保持，移回中央后自动翻回预设方向
                    Call(window, "PlaceFloatingBarAfterHeadToggle", edge, true, true);
                    CheckEdge("re-flipped at edge", edge);
                    appearance.AutoFlipBackWhenSpaceSufficient = true;
                    Call(window, "PlaceFloatingBarAfterHeadToggle", threshold, true, true);
                    CheckEdge("flip-back hysteresis", threshold);
                    Call(window, "PlaceFloatingBarAfterHeadToggle", screen / 2, true, true);
                    Check((root.Children.IndexOf(head) != 0) == preferEnd, $"{position}: did not return to preferred side when flip-back enabled");

                    appearance.AutoFlipWhenSpaceInsufficient = false;
                    Call(window, "PlaceFloatingBarAfterHeadToggle", edge, true, true);
                    Check((root.Children.IndexOf(head) != 0) == preferEnd, $"{position}: flipped while disabled");
                }

                // Exercise the live WPF measure/arrange path as the ribbon grows and shrinks at the edge.
                appearance.ToolbarPosition = ToolbarPosition.Right;
                appearance.AutoFlipWhenSpaceInsufficient = true;
                appearance.AutoFlipBackWhenSpaceSufficient = true;
                Call(window, "SetToolbarHeadPosition", ToolbarPosition.Right);
                var segment = root.Children.OfType<Border>().Single(child => child != head);
                segment.Height = 50;
                bar.Width = bar.Height = double.NaN;
                bar.Visibility = Visibility.Visible;
                foreach (var host in new Window[] { window, toolbar })
                {
                    host.WindowStartupLocation = WindowStartupLocation.Manual;
                    host.Left = host.Top = -16000;
                    host.Width = 3200;
                    host.Height = 800;
                    host.ShowActivated = host.ShowInTaskbar = host.Topmost = false;
                    host.Show();
                }
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.Topmost = toolbar.Topmost = true;
                Call(toolbar, "SetFloatingBarShadow", true, 12d);
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Call(toolbar, "EnsureAboveOwner");
                var toolbarWindow = (Ink_Canvas.Windows.FloatingToolbarWindow)toolbar;
                IntPtr toolbarHandle = new System.Windows.Interop.WindowInteropHelper(toolbarWindow).Handle;
                IntPtr shadowHandle = toolbarWindow.FloatingBarShadowHandle;
                Check(toolbarHandle != IntPtr.Zero && shadowHandle != IntPtr.Zero,
                    "Floating toolbar shadow window was not created for Z-order regression");
                Check(GetWindow(shadowHandle, 3) == toolbarHandle,
                    "Floating toolbar shadow ended above the toolbar after owner activation");
                IntPtr shadowPredecessor = GetWindow(shadowHandle, 3);
                Check((bool)Call(toolbarWindow, "VerifyZOrderAboveOwner")
                      && GetWindow(shadowHandle, 3) == shadowPredecessor,
                    "Floating toolbar watchdog kept reordering its own shadow window");
                window.Topmost = toolbar.Topmost = false;

                double screenWidth = (double)Call(window, "GetFloatingBarScreenWidth", true);
                double anchor = screenWidth - 60;
                Call(window, "PlaceFloatingBarAfterHeadToggle", anchor, true, true);
                Call(window, "UpdateFloatingBarWindowGeometry", true, false);
                double RenderedHeadLeft() => window.PointFromScreen(head.PointToScreen(new Point())).X;
                foreach (double width in new[] { 270d, 80d })
                {
                    segment.Width = width;
                    Call(window, "OnFloatingBarExtentFrame");
                    bar.UpdateLayout();
                    double actual = RenderedHeadLeft();
                    Check(Math.Abs(actual - anchor) < 1, $"frame {width}: expected handle {anchor:F2}, got {actual:F2}");
                    Call(window, "OnFloatingBarExtentSettled");
                    Check(Math.Abs(RenderedHeadLeft() - anchor) < 1,
                        "size change moved the handle when committing the final margin");
                }

                Set(window, "_floatingBarCenterLineTarget", screenWidth / 2);
                Set(window, "_floatingBarCenterTopTarget", 600d);
                segment.Width = screenWidth - 100;
                Call(window, "PlaceFloatingBarAfterHeadToggle", anchor, true, true);
                var currentTargetMargin = (Thickness)targetMarginProperty.GetValue(window);
                targetMarginProperty.SetValue(window, new Thickness(currentTargetMargin.Left, 600, -2000, -200));
                Call(window, "TrySnapFloatingBarToCenteredPosition");
                Check(root.Children.IndexOf(head) != 0 && !Field<bool>(window, "_floatingBarCenteredMode"),
                    "a wide ribbon near the bottom must not snap away from the edge");

                segment.Width = 150;
                Call(window, "PlaceFloatingBarAfterHeadToggle", screenWidth / 2 - 100, true, true);
                Call(window, "TrySnapFloatingBarToCenteredPosition");
                bar.UpdateLayout();
                var centeredMargin = (Thickness)targetMarginProperty.GetValue(window);
                Check(root.Children.IndexOf(head) == 0 && Field<bool>(window, "_floatingBarCenteredMode") &&
                    Math.Abs(centeredMargin.Left + bar.ActualWidth / 2 - screenWidth / 2) < 1,
                    "a genuine center snap must still center the ribbon in its preferred direction");
            }
            finally
            {
                toolbar?.Close();
                window.Close();
                SettingsManager.Settings = previousSettings;
                Application.Current.ShutdownMode = previousShutdown;
            }
        }

        private static Button SaveButton(TouchCalibrationPage page) =>
            (page.FindName("SaveButton") ?? page.FindName("NextButton")) as Button;

        private static void WithAutoStartSettings(string json, Action<string> test)
        {
            string previousRoot = App.RootPath;
            var previousSettings = SettingsManager.Settings;
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var cachedJsonProperty = typeof(App).GetProperty("CachedSettingsJson", flags);
            var parsedCacheField = typeof(App).GetField("_cachedParsedSettings", flags);
            object previousJson = cachedJsonProperty.GetValue(null);
            object previousParsed = parsedCacheField.GetValue(null);
            App.RootPath = Path.Combine(previousRoot, "auto-start", Guid.NewGuid().ToString("N"));
            SettingsManager.Settings = new Settings();
            string path = Path.Combine(App.RootPath, SettingsManager.SettingsFileName);
            try
            {
                if (json != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, json);
                }
                test(path);
            }
            finally
            {
                App.RootPath = previousRoot;
                SettingsManager.Settings = previousSettings;
                cachedJsonProperty.SetValue(null, previousJson);
                parsedCacheField.SetValue(null, previousParsed);
            }
        }

        private static JObject ParseRawSettings(string json) =>
            JsonConvert.DeserializeObject<JObject>(json, new JsonSerializerSettings
            {
                DateParseHandling = DateParseHandling.None
            });

        private static string CachedSettingsJson() => (string)typeof(App)
            .GetProperty("CachedSettingsJson", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

        private static void AutoStartMigrationPreservesOtherSettings()
        {
            const string json = "{\"startup\":{\"isAutoUpdate\":false,\"futureStartup\":{\"enabled\":true}},"
                + "\"appearance\":{\"language\":\"en-US\"},\"futureOptions\":{\"names\":[\"one\",\"two\"],"
                + "\"timestamp\":\"2026-11-03T07:55:38.0362429+08:00\"}}";
            WithAutoStartSettings(json, path =>
            {
                SettingsManager.Settings = JsonConvert.DeserializeObject<Settings>(json);
                bool expectedEnabled = AutoStartHelper.HasAnyRegistration();
                // 允许写入但不允许删除，确保迁移没有使用 File.Replace。
                using (var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    Check(SettingsManager.MigrateAutoStartSetting(), "Auto-start migration could not write the existing file");
                }
                var expected = ParseRawSettings(json);
                expected["startup"]["runAtStartup"] = expectedEnabled;
                string saved = File.ReadAllText(path);
                Check(JToken.DeepEquals(expected, ParseRawSettings(saved)), "Auto-start migration changed unrelated settings");
                Check(SettingsManager.Settings.Startup.RunAtStartup == expectedEnabled, "Auto-start migration did not update live settings");
                Check(CachedSettingsJson() == saved, "Auto-start migration did not update the settings cache");
                Check(!File.Exists(path + ".tmp"), "Auto-start migration created a replacement file");
                using (var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Check(!SettingsManager.MigrateAutoStartSetting(), "Auto-start migration ran more than once");
                }
                Check(File.ReadAllText(path) == saved, "Repeated auto-start migration rewrote the file");
            });
        }

        private static void AutoStartMigrationKeepsExplicitValues()
        {
            foreach (bool enabled in new[] { false, true })
            {
                string json = JsonConvert.SerializeObject(new { startup = new { runAtStartup = enabled }, futureOption = 17 });
                WithAutoStartSettings(json, path =>
                {
                    SettingsManager.Settings = JsonConvert.DeserializeObject<Settings>(json);
                    using (var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        Check(!SettingsManager.MigrateAutoStartSetting(), "Auto-start migration ignored an explicit setting");
                    }
                    Check(SettingsManager.Settings.Startup.RunAtStartup == enabled, "Auto-start migration changed an explicit value");
                    Check(File.ReadAllText(path) == json, "Auto-start migration rewrote an explicit setting");
                });
            }
        }

        private static void AutoStartMigrationRetriesAfterWriteFailure()
        {
            const string json = "{\"startup\":{\"isAutoUpdate\":false},\"futureOption\":17}";
            WithAutoStartSettings(json, path =>
            {
                SettingsManager.Settings = JsonConvert.DeserializeObject<Settings>(json);
                bool expectedEnabled = AutoStartHelper.HasAnyRegistration();
                string previousCache = CachedSettingsJson();
                using (var handle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Check(!SettingsManager.MigrateAutoStartSetting(), "Blocked auto-start migration reported success");
                    Check(File.ReadAllText(path) == json, "Blocked auto-start migration changed the original file");
                    Check(SettingsManager.Settings.Startup.RunAtStartup == expectedEnabled, "Failed migration lost the detected auto-start state");
                    Check(CachedSettingsJson() == previousCache, "Failed migration changed the settings cache");
                }
                Check(SettingsManager.MigrateAutoStartSetting(), "Auto-start migration could not retry after a write failure");
            });
        }

        private static void AutoStartMigrationPreservesInvalidConfig()
        {
            foreach (string json in new[] { "{", "null", "{\"startup\":[1,2],\"futureOption\":17}" })
            {
                WithAutoStartSettings(json, path =>
                {
                    Check(!SettingsManager.MigrateAutoStartSetting(), "Auto-start migration replaced an invalid config");
                    Check(File.ReadAllText(path) == json, "Auto-start migration discarded an invalid config");
                    File.WriteAllText(path, "{\"startup\":{}}");
                    Check(SettingsManager.MigrateAutoStartSetting(), "Auto-start migration could not retry after config repair");
                });
            }
        }

        private static void AutoStartMigrationCreatesMissingConfig()
        {
            WithAutoStartSettings(null, path =>
            {
                bool expectedEnabled = AutoStartHelper.HasAnyRegistration();
                Check(SettingsManager.MigrateAutoStartSetting(), "Auto-start migration did not create the missing config");
                var saved = ParseRawSettings(File.ReadAllText(path));
                Check(saved.Count == 1 && saved["startup"] is JObject startup && startup.Count == 1,
                    "Auto-start migration serialized unrelated defaults into the new config");
                Check(saved["startup"]["runAtStartup"].Value<bool>() == expectedEnabled, "The new config has the wrong auto-start state");
            });
        }

        private static void AutoStartMigrationReadsCurrentConfig()
        {
            const string original = "{\"startup\":{\"isAutoUpdate\":false},\"futureOption\":17}";
            const string latest = "{\"startup\":{\"isAutoUpdate\":true},\"futureOption\":42,\"addedOption\":\"keep\"}";
            WithAutoStartSettings(original, path =>
            {
                SettingsManager.Settings = JsonConvert.DeserializeObject<Settings>(original);
                typeof(App).GetMethod("UpdateCachedSettingsJson", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { original });
                File.WriteAllText(path, latest);
                bool expectedEnabled = AutoStartHelper.HasAnyRegistration();
                Check(SettingsManager.MigrateAutoStartSetting(), "Auto-start migration failed with a newer config");
                var expected = ParseRawSettings(latest);
                expected["startup"]["runAtStartup"] = expectedEnabled;
                Check(JToken.DeepEquals(expected, ParseRawSettings(File.ReadAllText(path))), "Auto-start migration overwrote newer file contents");
            });
        }

        private static void AutoStartMigrationHandlesMissingStartup()
        {
            foreach (string json in new[] { "{\"futureOption\":17}", "{\"Startup\":null,\"futureOption\":17}" })
            {
                WithAutoStartSettings(json, path =>
                {
                    SettingsManager.Settings = JsonConvert.DeserializeObject<Settings>(json);
                    Check(SettingsManager.MigrateAutoStartSetting(), "Auto-start migration could not add a missing startup section");
                    var saved = ParseRawSettings(File.ReadAllText(path));
                    Check(saved.Count == 2 && saved["futureOption"].Value<int>() == 17, "Auto-start migration changed unrelated root settings");
                    Check(saved.GetValue("startup", StringComparison.OrdinalIgnoreCase) is JObject startup && startup.Count == 1,
                        "Auto-start migration did not preserve the startup property name");
                });
            }
        }

        private static void BackgroundPatternSettingRoundTrips()
        {
            var settings = new Settings();
            settings.Canvas.CustomBackgroundPattern = 1;
            string json = JsonConvert.SerializeObject(settings);
            var raw = ParseRawSettings(json);
            Check(raw["canvas"]?["customBackgroundPattern"]?.Value<int>() == 1,
                "Background pattern was not saved under customBackgroundPattern");
            var restored = JsonConvert.DeserializeObject<Settings>(json);
            Check(restored?.Canvas?.CustomBackgroundPattern == 1,
                "Background pattern did not round-trip through settings JSON");
        }

        private static void ToolbarHideButtonModeSetting()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings();
                var appearance = SettingsManager.Settings.Appearance;
                Check(appearance.ToolbarHideButtonMode == ToolbarHideButtonMode.HideEntireInterface,
                    "toolbar hide button mode must default to the existing hide-interface behavior");

                var page = new ToolbarAppearancePage();
                var modeCombo = page.FindName("ComboBoxToolbarHideButtonMode") as ComboBox;
                Check(modeCombo != null && modeCombo.Items.Count == 2,
                    "toolbar appearance page is missing the two-option hide button mode selector");

                appearance.ToolbarHideButtonMode = ToolbarHideButtonMode.HideToolbarOnly;
                Call(page, "LoadSettings");
                Check(modeCombo.SelectedIndex == (int)ToolbarHideButtonMode.HideToolbarOnly,
                    "hide button mode selector did not load the persisted toolbar-only option");

                Set(page, "_isLoaded", true);
                modeCombo.SelectedIndex = (int)ToolbarHideButtonMode.HideEntireInterface;
                Check(appearance.ToolbarHideButtonMode == ToolbarHideButtonMode.HideEntireInterface,
                    "changing the hide button mode selector did not update settings");

                appearance.ToolbarHideButtonMode = ToolbarHideButtonMode.HideToolbarOnly;
                string json = JsonConvert.SerializeObject(SettingsManager.Settings);
                var raw = ParseRawSettings(json);
                Check(raw["appearance"]?["toolbarHideButtonMode"]?.Value<int>()
                      == (int)ToolbarHideButtonMode.HideToolbarOnly,
                    "toolbar hide button mode was not saved under appearance.toolbarHideButtonMode");
                var restored = JsonConvert.DeserializeObject<Settings>(json);
                Check(restored?.Appearance?.ToolbarHideButtonMode == ToolbarHideButtonMode.HideToolbarOnly,
                    "toolbar hide button mode did not round-trip through settings JSON");
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void PageConstruction()
        {
            foreach (var controlType in new[]
                     {
                         typeof(Button),
                         typeof(TextBox),
                         typeof(ComboBox),
                         typeof(CheckBox),
                         typeof(RadioButton),
                         typeof(ToggleButton),
                         typeof(Slider),
                         typeof(ScrollViewer),
                         typeof(TabControl)
                     })
            {
                Check(Application.Current.TryFindResource(controlType) is Style,
                    $"{controlType.Name} did not resolve an App-level HandyControls implicit style");
            }

            _ = new TouchCalibrationPage();
            var canvasPage = new CanvasPage();
            var cursorCombo = (System.Windows.Controls.ComboBox)canvasPage.FindName("ComboBoxMouseCursorType");
            Check(cursorCombo != null, "CanvasPage ComboBoxMouseCursorType missing");
            Check(canvasPage.FindName("ExpanderWetInkBackend") != null
                  && canvasPage.FindName("ComboBoxWetInkBackend") is System.Windows.Controls.ComboBox
                  && canvasPage.FindName("ComboBoxWinRtLaserWetBackend") is System.Windows.Controls.ComboBox,
                "CanvasPage wet-ink expander or child backend selectors missing");
            var hcTheme = new HandyControl.Themes.Theme();
            if (hcTheme[typeof(System.Windows.Controls.ComboBox)] is Style hcComboStyle)
                cursorCombo.Style = hcComboStyle;
            cursorCombo.ApplyTemplate();
            Ink_Canvas.Windows.SettingsViews.Handy.SettingsComboBoxDropDown.ApplyBorder(cursorCombo);
            var dropDownBorder = cursorCombo.Template?.FindName("dropDownBorder", cursorCombo) as System.Windows.Controls.Border;
            var dropBrush = dropDownBorder?.Background as System.Windows.Media.SolidColorBrush;
            Check(dropBrush != null && dropBrush.Color.A >= 0xC0,
                $"Settings ComboBox dropDownBorder must have an opaque/high-alpha background before first open (hasTemplate={cursorCombo.Template != null}, hasBorder={dropDownBorder != null}, bg={dropDownBorder?.Background}, alpha={dropBrush?.Color.A}, pageDropBrush={canvasPage.TryFindResource("SettingsComboBoxDropDownBrush")})");
            _ = new PalmEraserPage();
            _ = new PalmEraserAdvancedPage();
            var toolbarPage = new ToolbarPage();
            var boardToolbarPage = new BoardToolbarPage();
            var boothToolbarPage = new BoardToolbarPage { IsVideoBoothScope = true };
            Check(((System.Windows.Data.ListCollectionView)toolbarPage.AvailableItems).Groups.Count > 1,
                "Floating toolbar component library was not grouped by category");
            Check(((System.Windows.Data.ListCollectionView)boardToolbarPage.AvailableItems).Groups.Count > 1,
                "Whiteboard toolbar component library was not grouped by category");
            Check(((System.Windows.Data.ListCollectionView)boothToolbarPage.AvailableItems).Groups.Count > 1,
                "Video booth toolbar component library was not grouped by category");
            var boardNameConverter = (BoardIdToDisplayNameConverter)boardToolbarPage.Resources["IdToNameConverter"];
            var boothNameConverter = (BoardIdToDisplayNameConverter)boothToolbarPage.Resources["IdToNameConverter"];
            var boothPathConverter = (BoardIdToPathDataConverter)boothToolbarPage.Resources["IdToPathDataConverter"];
            Check(!boardNameConverter.VideoBooth && boothNameConverter.VideoBooth && boothPathConverter.VideoBooth,
                "Board toolbar settings converters did not follow their whiteboard/video-booth scope");
            Check((string)boardNameConverter.Convert("board.select", typeof(string), null,
                      System.Globalization.CultureInfo.InvariantCulture)
                  == Ink_Canvas.Properties.FloatingBarStrings.Board_Select
                  && (string)boothNameConverter.Convert("board.roaming", typeof(string), null,
                      System.Globalization.CultureInfo.InvariantCulture)
                  == Ink_Canvas.Properties.BoothStrings.Move
                  && (string)boothNameConverter.Convert("board.select", typeof(string), null,
                      System.Globalization.CultureInfo.InvariantCulture)
                  == Ink_Canvas.Properties.FloatingBarStrings.FloatingBar_LassoSelect,
                "Board toolbar settings display names do not distinguish Select and Move");
        }

        private sealed class ToolbarGroupLayoutSample
        {
            public string Group { get; set; }
            public string Name { get; set; }
        }

        private static void ToolbarGroupLayoutDirection()
        {
            var listView = new ListView { Width = 400, Height = 300 };
            System.Windows.Controls.VirtualizingPanel.SetIsVirtualizing(listView, false);

            var itemPanel = new FrameworkElementFactory(typeof(WrapPanel));
            itemPanel.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
            itemPanel.SetValue(WrapPanel.ItemWidthProperty, 100.0);
            listView.ItemsPanel = new ItemsPanelTemplate(itemPanel);

            var groupStyle = new GroupStyle();
            var groupPanel = new FrameworkElementFactory(typeof(StackPanel));
            groupPanel.SetValue(StackPanel.OrientationProperty, Orientation.Vertical);
            groupStyle.Panel = new ItemsPanelTemplate(groupPanel);
            listView.GroupStyle.Add(groupStyle);

            var samples = new List<ToolbarGroupLayoutSample>
            {
                new() { Group = "A", Name = "A1" },
                new() { Group = "A", Name = "A2" },
                new() { Group = "B", Name = "B1" },
                new() { Group = "B", Name = "B2" }
            };
            var view = new System.Windows.Data.ListCollectionView(samples);
            view.GroupDescriptions.Add(
                new System.Windows.Data.PropertyGroupDescription(nameof(ToolbarGroupLayoutSample.Group)));
            listView.ItemsSource = view;

            IEnumerable<DependencyObject> Descendants(DependencyObject parent)
            {
                var count = VisualTreeHelper.GetChildrenCount(parent);
                for (var i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);
                    yield return child;
                    foreach (var descendant in Descendants(child))
                        yield return descendant;
                }
            }

            var host = new Window
            {
                Content = listView,
                Width = 420,
                Height = 320,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Left = -16000,
                Top = -16000
            };
            var previousShutdownMode = Application.Current.ShutdownMode;
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                host.Show();
                host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                host.UpdateLayout();

                var containers = Descendants(listView).OfType<ListViewItem>()
                    .ToDictionary(item => ((ToolbarGroupLayoutSample)item.DataContext).Name);
                Check(containers.Count == samples.Count,
                    "Component library layout test did not generate all containers");
                Point Position(FrameworkElement element) =>
                    element.TransformToAncestor(listView).Transform(new Point(0, 0));
                var positions = new[] { "A1", "A2", "B1", "B2" }
                    .Select(name => Position(containers[name])).ToList();
                Check(Math.Abs(positions[0].Y - positions[1].Y) < 0.5 && positions[0].X + 50 < positions[1].X,
                    "Components inside a library group must be arranged left-to-right");
                Check(positions[2].Y > positions[0].Y + 10,
                    "Component library groups must be stacked top-to-bottom");
            }
            finally
            {
                host.Close();
                Application.Current.ShutdownMode = previousShutdownMode;
            }
        }

        private static void VideoBoothToolbarDefaults()
        {
            var layout = BoardToolbarLayoutSettings.CreateDefaultVideoBooth();
            var left = layout.Areas.Single(area => area.Id == "left");
            var right = layout.Areas.Single(area => area.Id == "right");

            Check(left.Groups.Any(group => group.Id == "page"
                                           && group.Components.Any(component => component.Id == "board.pageInfo"))
                  && left.Groups.Any(group => group.Id == "videoBooth"
                                              && group.Components.Any(component => component.Id == "board.videoBooth")),
                "Video booth default layout must keep page navigation and return-to-whiteboard groups on the left");
            Check(right.Groups.SelectMany(group => group.Components).Any(component => component.Id == "board.pageInfo"),
                "Video booth default layout must keep page navigation on the right");
            var boothCenter = layout.Areas.Single(area => area.Id == "center");
            var boothComponents = boothCenter.Groups.SelectMany(group => group.Components).ToList();
            Check(boothComponents
                    .Count(component => component.Id is "board.select" or "board.roaming") == 2,
                "Video booth toolbar must include both lasso select and roaming by default");
            Check(boothComponents.Take(3).Select(component => component.Id).SequenceEqual(new[]
                    { "board.roaming", "board.pen", "board.select" }),
                "Video booth toolbar must order mouse/roaming, pen, then lasso select");
            Check(!boothComponents.Any(component =>
                    component.Id is "board.strokeEraser" or "board.clear" or "board.inkFreeze"),
                "Video booth default layout must leave optional line-erase, clear, and freeze off");
            Check(new[] { "board.pen", "board.eraser", "board.undo", "board.redo" }.All(id =>
                    boothComponents.Any(component => component.Id == id)),
                "Video booth toolbar must include the basic writing tools (pen, eraser, undo, redo)");
            Check(boothCenter.Groups.Any(group => group.Id == "tools"
                                                  && group.Components.Any(component => component.Id == "board.pen")),
                "Video booth pen must be part of the default tools group");

            var partialBoothLayout = BoardToolbarLayoutSettings.CreateDefaultVideoBooth();
            var partialToolsGroup = partialBoothLayout.Areas.Single(area => area.Id == "center")
                .Groups.Single(group => group.Id == "tools");
            partialToolsGroup.Components.RemoveAll(component => component.Id is "board.pen" or "board.eraser");
            Check(BoardToolbarRegistry.EnsureVideoBoothAnnotationTools(partialBoothLayout),
                "Video booth writing-tool migration must report missing pen/eraser");
            var migratedCenterIds = partialBoothLayout.Areas.Single(area => area.Id == "center").Groups
                .SelectMany(group => group.Components).Select(component => component.Id).ToList();
            Check(migratedCenterIds.Contains("board.pen") && migratedCenterIds.Contains("board.eraser"),
                "Video booth writing-tool migration did not restore pen/eraser");
            Check(migratedCenterIds.GroupBy(id => id, StringComparer.OrdinalIgnoreCase).All(group => group.Count() == 1),
                "Video booth writing-tool migration duplicated existing components");

            var boardLayout = BoardToolbarLayoutSettings.CreateDefault();
            Check(boardLayout.Areas.SelectMany(area => area.Groups).SelectMany(group => group.Components).All(component =>
                    !BoardToolbarRegistry.IsBoothItem(component.Id)
                    && !component.GetSettingBool(BoardToolbarRegistry.ShowInBoothOnlySettingKey)),
                "Whiteboard default layout must not contain video-booth-only components");
            Check(!boardLayout.Areas.Single(area => area.Id == "center").Groups.Any(group =>
                    string.Equals(group.Id, "videoBooth", StringComparison.OrdinalIgnoreCase)),
                "Whiteboard default layout must not contain a video-booth group in the center area");

            var legacyLayout = BoardToolbarLayoutSettings.CreateDefault();
            var legacyCenter = legacyLayout.Areas.Single(area => area.Id == "center");
            legacyCenter.Groups.Add(new BoardToolbarGroupEntry
            {
                Id = "videoBooth",
                Components = new List<BoardToolbarComponentEntry>
                {
                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothCaptureItemId },
                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothRotateItemId },
                    new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothMenuItemId }
                }
            });
            var legacyOnlyPen = new BoardToolbarComponentEntry { Id = "board.pen" };
            legacyOnlyPen.SetSetting(BoardToolbarRegistry.ShowInBoothOnlySettingKey, true);
            legacyCenter.Groups.Add(new BoardToolbarGroupEntry
            {
                Id = "legacyBoothOnly",
                Components = new List<BoardToolbarComponentEntry> { legacyOnlyPen }
            });
            var legacyPageGroup = legacyLayout.Areas.Single(area => area.Id == "right")
                .Groups.First(group => group.Components.Any(component => component.Id == "board.addNewPage"));
            legacyPageGroup.Components.Insert(0, new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothExpandItemId });

            Check(BoardToolbarRegistry.StripLegacyBoothComponents(legacyLayout),
                "Legacy whiteboard layout cleanup must report changes");
            Check(legacyLayout.Areas.SelectMany(area => area.Groups).SelectMany(group => group.Components).All(component =>
                    !BoardToolbarRegistry.IsBoothItem(component.Id)
                    && !component.GetSettingBool(BoardToolbarRegistry.ShowInBoothOnlySettingKey)),
                "Legacy whiteboard layout cleanup left video-booth components behind");
            Check(!legacyCenter.Groups.Any(group => group.Id is "videoBooth" or "legacyBoothOnly"),
                "Legacy whiteboard layout cleanup must remove groups emptied by booth-only items");
            Check(legacyLayout.Areas.Single(area => area.Id == "left").Groups.SelectMany(group => group.Components)
                    .Any(component => component.Id == "board.videoBooth"),
                "Legacy whiteboard layout cleanup must keep the normal whiteboard video booth entry");
            Check(legacyPageGroup.Components.Any(component => component.Id == "board.addNewPage"),
                "Legacy whiteboard layout cleanup must preserve regular components in mixed groups");

            var previousRoot = App.RootPath;
            var migrationRoot = Path.Combine(previousRoot, "board-toolbar-migration", Guid.NewGuid().ToString("N"));
            App.RootPath = migrationRoot;
            try
            {
                var fileLayout = BoardToolbarLayoutSettings.CreateDefault();
                fileLayout.Areas.Single(area => area.Id == "center").Groups.Add(new BoardToolbarGroupEntry
                {
                    Id = "videoBooth",
                    Components = new List<BoardToolbarComponentEntry>
                    {
                        new BoardToolbarComponentEntry { Id = BoardToolbarRegistry.BoothCaptureItemId }
                    }
                });
                BoardToolbarRegistry.SaveConfigFile("legacy", fileLayout);
                var configPath = BoardToolbarRegistry.GetConfigFilePath("legacy");
                Check(File.ReadAllText(configPath).Contains(BoardToolbarRegistry.BoothCaptureItemId),
                    "Legacy whiteboard config test setup did not persist booth components");

                var loaded = BoardToolbarRegistry.LoadConfigFile("legacy");
                Check(loaded?.Areas != null, "Legacy whiteboard config could not be loaded");
                Check(loaded.Areas.SelectMany(area => area.Groups).SelectMany(group => group.Components).All(component =>
                        !BoardToolbarRegistry.IsBoothItem(component.Id)),
                    "Loading a legacy whiteboard config did not remove booth components");
                var persisted = File.ReadAllText(configPath);
                Check(!persisted.Contains("board.booth") && !persisted.Contains(BoardToolbarRegistry.ShowInBoothOnlySettingKey),
                    "Legacy whiteboard config cleanup was not written back to disk");
            }
            finally
            {
                App.RootPath = previousRoot;
            }

            var previousBoothMigrated = SettingsManager.Settings.VideoBoothAnnotationToolsMigrated;
            var previousBoothConfigName = SettingsManager.Settings.VideoBoothToolbarConfigName;
            var boothMigrationRoot = Path.Combine(previousRoot, "video-booth-toolbar-migration", Guid.NewGuid().ToString("N"));
            App.RootPath = boothMigrationRoot;
            SettingsManager.Settings.VideoBoothAnnotationToolsMigrated = false;
            SettingsManager.Settings.VideoBoothToolbarConfigName = "default";
            try
            {
                var oldBoothLayout = BoardToolbarLayoutSettings.CreateDefaultVideoBooth();
                var oldCenter = oldBoothLayout.Areas.Single(area => area.Id == "center");
                oldCenter.Groups.RemoveAll(group => string.Equals(group.Id, "tools", StringComparison.OrdinalIgnoreCase));
                BoardToolbarRegistry.SaveConfigFile("default", oldBoothLayout, true);

                var loadedBooth = BoardToolbarRegistry.LoadActiveConfig(true);
                var loadedBoothIds = loadedBooth.Areas.SelectMany(area => area.Groups)
                    .SelectMany(group => group.Components).Select(component => component.Id).ToList();
                Check(new[] { "board.select", "board.pen", "board.roaming", "board.eraser", "board.undo", "board.redo" }
                        .All(loadedBoothIds.Contains),
                    "Loading an old video booth config did not migrate its writing tools");
                Check(SettingsManager.Settings.VideoBoothAnnotationToolsMigrated,
                    "Video booth writing-tool migration did not record completion");

                var migratedFromDisk = BoardToolbarRegistry.LoadConfigFile("default", true);
                Check(migratedFromDisk.Areas.SelectMany(area => area.Groups)
                        .SelectMany(group => group.Components).Any(component => component.Id == "board.pen"),
                    "Video booth writing-tool migration was not written back to disk");

                var editedTools = migratedFromDisk.Areas.Single(area => area.Id == "center")
                    .Groups.Single(group => group.Id == "tools");
                editedTools.Components.RemoveAll(component => component.Id == "board.pen");
                BoardToolbarRegistry.SaveConfigFile("default", migratedFromDisk, true);
                BoardToolbarRegistry.EnsureVideoBoothAnnotationToolsMigrated();
                var afterUserRemoval = BoardToolbarRegistry.LoadConfigFile("default", true);
                Check(afterUserRemoval.Areas.SelectMany(area => area.Groups)
                        .SelectMany(group => group.Components).All(component => component.Id != "board.pen"),
                    "Video booth writing-tool migration must not re-add a tool after the one-time migration");
            }
            finally
            {
                SettingsManager.Settings.VideoBoothAnnotationToolsMigrated = previousBoothMigrated;
                SettingsManager.Settings.VideoBoothToolbarConfigName = previousBoothConfigName;
                App.RootPath = previousRoot;
            }

            var floatingItems = Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRegistry.Discover();
            Check(floatingItems.Any(item => item.Id == "builtin.roaming"),
                "Floating toolbar must expose a roaming component");

            var toolbarTarget = SettingsPageNavigationMap.Resolve("VideoBoothPage");
            Check(toolbarTarget.Tag == "ToolbarPage" && toolbarTarget.SectionKey == "booth",
                "Video booth page alias did not resolve to the toolbar workspace");
            var menuTarget = SettingsPageNavigationMap.Resolve("VideoBoothMenuPage");
            Check(menuTarget.Tag == "ToolbarPage" && menuTarget.SectionKey == "booth-menu",
                "Video booth menu alias did not resolve to the toolbar menu tab");
            var appearanceTarget = SettingsPageNavigationMap.Resolve("VideoBoothAppearancePage");
            Check(appearanceTarget.Tag == "ToolbarAppearancePage" && appearanceTarget.SectionKey == "booth",
                "Video booth appearance alias did not resolve to the appearance workspace");
            var themeTarget = SettingsPageNavigationMap.Resolve("FloatingBarThemeMarketPage");
            Check(themeTarget.Tag == "ThemePage" && themeTarget.SectionKey == "market",
                "Theme market alias did not resolve to the standalone theme page");
        }

        private static void ToolbarLibraryDefaults()
        {
            var spriteIconNames = new[]
            {
                "cursor", "lasso", "roaming", "pen", "eraser", "stroke-eraser",
                "gesture-disabled", "gesture", "shapes", "undo", "redo", "clear",
                "freeze", "tools", "insert-image", "save", "open", "replay",
                "screenshot", "timer", "random-draw", "single-draw", "mini-whiteboard",
                "whiteboard", "manual", "settings", "video-booth", "cursor-with-delete",
                "fold", "exit", "group", "palette", "previous-page", "next-page",
                "page-info", "new-page", "background-color", "booth-capture",
                "booth-rotate", "booth-correction", "booth-scan", "booth-import",
                "booth-export", "booth-menu", "booth-expand", "board-exit", "separator",
                "check-badge", "highlight", "laser-pen"
            };
            foreach (var iconName in spriteIconNames)
            {
                var outlineMarkup = ToolbarSvgIcons.Outline(iconName);
                var solidMarkup = ToolbarSvgIcons.Solid(iconName);
                Check(!string.IsNullOrEmpty(outlineMarkup) && !string.IsNullOrEmpty(solidMarkup),
                    $"Toolbar icon [{iconName}] must exist in both outline and solid sprites");
                Check(outlineMarkup != solidMarkup,
                    $"Toolbar icon [{iconName}] must have distinct outline and solid geometry");
                foreach (var style in new[] { "outline", "solid" })
                {
                    var markup = style == "outline" ? outlineMarkup : solidMarkup;
                    var bounds = Geometry.Parse(markup).Bounds;
                    Check(bounds.Width > 0 && bounds.Height > 0
                          && bounds.Left >= -0.01d && bounds.Top >= -0.01d
                          && bounds.Right <= 24.01d && bounds.Bottom <= 24.01d,
                        $"Toolbar icon [{iconName}] [{style}] must fit inside the 24x24 grid");
                    Check(Math.Abs(bounds.Top + bounds.Height / 2d - 12d) < 0.02d,
                        $"Toolbar icon [{iconName}] [{style}] must stay vertically centered");
                }
            }

            var floatingLibrary = ToolbarRegistry.GetAvailableItems();
            var floatingLibraryIds = floatingLibrary.Select(item => item.Id).ToList();
            Check(floatingLibraryIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() == floatingLibraryIds.Count,
                "Floating toolbar component library contains duplicate component IDs");
            Check(new[]
                {
                    "builtin.videoBooth", "builtin.insertImage", "builtin.save", "builtin.open",
                    "builtin.replay", "builtin.manual", "builtin.settings"
                }.All(floatingLibraryIds.Contains),
                "Floating toolbar component library is missing completed built-in actions");
            Check(floatingLibraryIds.IndexOf("builtin.pen") < floatingLibraryIds.IndexOf("builtin.select")
                  && floatingLibraryIds.IndexOf("builtin.select") < floatingLibraryIds.IndexOf("builtin.roaming")
                  && floatingLibraryIds.IndexOf("builtin.eraser") < floatingLibraryIds.IndexOf("builtin.quickColorPalette")
                  && floatingLibraryIds.IndexOf("builtin.quickColorPalette") < floatingLibraryIds.IndexOf("builtin.clear")
                  && floatingLibraryIds.IndexOf("builtin.clear") < floatingLibraryIds.IndexOf("builtin.inkFreeze")
                  && floatingLibraryIds.IndexOf("builtin.insertImage") < floatingLibraryIds.IndexOf("builtin.save")
                  && floatingLibraryIds.IndexOf("builtin.manual") < floatingLibraryIds.IndexOf("builtin.whiteboard")
                  && floatingLibraryIds.IndexOf("builtin.whiteboard") < floatingLibraryIds.IndexOf("builtin.videoBooth")
                  && floatingLibraryIds.IndexOf("builtin.miniWhiteboard") < floatingLibraryIds.IndexOf("builtin.tools"),
                "Floating toolbar component library is not ordered by common tools and global actions");
            CheckCategoryOrder(floatingLibrary.Select(item => item.Category), new[]
                {
                    "书写与选择", "编辑与历史", "内容与文件", "教学辅助", "系统与工具栏", "布局辅助"
                },
                "Floating toolbar component library is not grouped by category");

            var floatingDefault = ToolbarRegistry.CreateDefaultLayout();
            Check(floatingDefault.Components.Select(component => component.Id).SequenceEqual(new[]
                {
                    "builtin.cursor", "builtin.pen", "builtin.quickColorPalette", "builtin.inkFreeze",
                    "builtin.clear", "builtin.group", "builtin.separator", "builtin.whiteboard",
                    "builtin.tools", "builtin.fold", "builtin.gesture", "builtin.exit"
                }),
                "Floating toolbar default layout order is not the expected task-oriented order");
            var floatingClear = floatingDefault.Components.Single(component => component.Id == "builtin.clear");
            Check(floatingClear.HidingRuleset != null
                  && floatingClear.HidingRuleset.Groups.SelectMany(g => g.Rules).Any(r =>
                      string.Equals(r.ConditionId, "hasInk", StringComparison.OrdinalIgnoreCase)),
                "Floating toolbar default clear button must be visibility-driven by the hasInk rule");
            var floatingGroup = floatingDefault.Components.Single(component => component.Id == "builtin.group");
            Check(floatingGroup.Children.Select(component => component.Id).SequenceEqual(new[]
                {
                    "builtin.eraser", "builtin.select", "builtin.roaming",
                    "builtin.shapeDraw", "builtin.undo", "builtin.redo", "builtin.cursorWithDel"
                }),
                "Floating toolbar default group must follow the restored layout order and omit optional line eraser");

            var completedBoardIds = new[]
            {
                "board.clear", "board.save", "board.open", "board.replay",
                "board.manual", "board.settings", "board.miniWhiteboard"
            };
            var whiteboardLibrary = BoardToolbarRegistry.GetAvailableItems(false);
            var whiteboardLibraryIds = whiteboardLibrary
                .Select(item => item.Id).ToList();
            Check(whiteboardLibraryIds.Distinct(StringComparer.OrdinalIgnoreCase).Count() == whiteboardLibraryIds.Count,
                "Whiteboard toolbar component library contains duplicate component IDs");
            Check(completedBoardIds.All(whiteboardLibraryIds.Contains),
                "Whiteboard toolbar component library is missing completed built-in actions");
            Check(whiteboardLibraryIds.All(id => !BoardToolbarRegistry.IsBoothItem(id))
                  && whiteboardLibraryIds.Contains("board.videoBooth"),
                "Whiteboard toolbar library must contain only whiteboard-scope actions");
            Check(whiteboardLibraryIds.IndexOf("board.select") < whiteboardLibraryIds.IndexOf("board.pen")
                  && whiteboardLibraryIds.IndexOf("board.pen") < whiteboardLibraryIds.IndexOf("board.roaming")
                  && whiteboardLibraryIds.IndexOf("board.roaming") < whiteboardLibraryIds.IndexOf("board.eraser")
                  && whiteboardLibraryIds.IndexOf("board.clear") < whiteboardLibraryIds.IndexOf("board.gesture")
                  && whiteboardLibraryIds.IndexOf("board.backgroundColor") < whiteboardLibraryIds.IndexOf("board.gesture")
                  && whiteboardLibraryIds.IndexOf("board.insertImage") < whiteboardLibraryIds.IndexOf("board.save")
                  && !whiteboardLibraryIds.Contains("board.inkFreeze"),
                "Whiteboard toolbar component library ordering is not grouped by task");
            CheckCategoryOrder(whiteboardLibrary.Select(item => item.Category), new[]
                {
                    "书写与选择", "编辑与历史", "内容与文件", "教学辅助", "页面与画布", "系统与工具栏"
                },
                "Whiteboard toolbar component library is not grouped by category");

            var boothLibrary = BoardToolbarRegistry.GetAvailableItems(true);
            var boothLibraryIds = boothLibrary.Select(item => item.Id).ToList();
            Check(completedBoardIds.All(boothLibraryIds.Contains)
                  && new[]
                  {
                      BoardToolbarRegistry.BoothCaptureItemId, BoardToolbarRegistry.BoothRotateItemId,
                      BoardToolbarRegistry.BoothCorrectionItemId, BoardToolbarRegistry.BoothScanItemId,
                      BoardToolbarRegistry.BoothImportItemId, BoardToolbarRegistry.BoothExportItemId,
                      BoardToolbarRegistry.BoothExpandItemId, BoardToolbarRegistry.BoothMenuItemId
                  }.All(boothLibraryIds.Contains),
                "Video booth toolbar component library is missing writing or booth actions");
            Check(boothLibraryIds.IndexOf("board.roaming") < boothLibraryIds.IndexOf("board.pen")
                  && boothLibraryIds.IndexOf("board.pen") < boothLibraryIds.IndexOf("board.select")
                  && boothLibraryIds.IndexOf("board.select") < boothLibraryIds.IndexOf(BoardToolbarRegistry.BoothCaptureItemId)
                  && boothLibraryIds.IndexOf(BoardToolbarRegistry.BoothCaptureItemId) < boothLibraryIds.IndexOf("board.undo")
                  && boothLibraryIds.IndexOf("board.undo") < boothLibraryIds.IndexOf("board.insertImage")
                  && boothLibraryIds.IndexOf("board.manual") < boothLibraryIds.IndexOf("board.previousPage")
                  && boothLibraryIds.IndexOf("board.previousPage") < boothLibraryIds.IndexOf("board.videoBooth")
                  && !boothLibraryIds.Contains("board.inkFreeze"),
                "Video booth toolbar component library ordering is not grouped by semantic priority");
            CheckCategoryOrder(boothLibrary.Select(item => item.Category), new[]
                {
                    "书写与选择", "视频展台", "编辑与历史", "内容与文件", "教学辅助", "页面与画布", "系统与工具栏"
                },
                "Video booth toolbar component library is not grouped by category");

            Check(floatingLibrary.Single(item => item.Id == "builtin.pen").GetType().Name == "SharedFloatingToolItem"
                  && whiteboardLibrary.Single(item => item.Id == "board.pen").GetType().Name == "SharedBoardToolItem",
                "Common toolbar components should be provided by the shared component definitions");
            var cursorOutline = ToolbarSvgIcons.Outline("cursor");
            var lassoOutline = ToolbarSvgIcons.Outline("lasso");
            var roamingOutline = ToolbarSvgIcons.Outline("roaming");
            var cursorSolid = ToolbarSvgIcons.Solid("cursor");
            var lassoSolid = ToolbarSvgIcons.Solid("lasso");
            var roamingSolid = ToolbarSvgIcons.Solid("roaming");
            Check(new[] { cursorOutline, lassoOutline, roamingOutline, cursorSolid, lassoSolid, roamingSolid }
                      .All(geometry => !string.IsNullOrEmpty(geometry))
                  && cursorOutline != lassoOutline
                  && lassoOutline != roamingOutline
                  && cursorOutline != roamingOutline
                  && cursorSolid != lassoSolid
                  && lassoSolid != roamingSolid
                  && cursorSolid != roamingSolid,
                "Mouse, lasso select, and roaming must use distinct regular and filled semantic icons");
            Check(ToolbarSvgIcons.Outline("board-select") == cursorOutline
                  && ToolbarSvgIcons.Solid("board-select") == cursorSolid,
                "Whiteboard selection must use the mouse pointer icon");
            var pointerIcon = ToolbarSvgIcons.Current("board-select");
            var lassoIcon = ToolbarSvgIcons.Current("lasso");
            var roamingIcon = ToolbarSvgIcons.Current("roaming");
            var floatingSelect = floatingLibrary.Single(item => item.Id == "builtin.select");
            var floatingRoaming = floatingLibrary.Single(item => item.Id == "builtin.roaming");
            var boardSelect = whiteboardLibrary.Single(item => item.Id == "board.select");
            var boardRoaming = whiteboardLibrary.Single(item => item.Id == "board.roaming");
            var boothSelect = boothLibrary.Single(item => item.Id == "board.select");
            var boothRoaming = boothLibrary.Single(item => item.Id == "board.roaming");
            var selectLabel = Ink_Canvas.Properties.FloatingBarStrings.Board_Select;
            var lassoLabel = Ink_Canvas.Properties.FloatingBarStrings.FloatingBar_LassoSelect;
            var roamingLabel = Ink_Canvas.Properties.FloatingBarStrings.Board_Roaming;
            var moveLabel = Ink_Canvas.Properties.BoothStrings.Move;
            Check(floatingSelect.IconGeometry == lassoIcon
                  && boardSelect.IconGeometry == pointerIcon
                  && floatingRoaming.IconGeometry == roamingIcon
                  && boardRoaming.IconGeometry == roamingIcon
                  && boothSelect.IconGeometry == lassoIcon
                  && boothRoaming.IconGeometry == pointerIcon
                  && pointerIcon != lassoIcon
                  && lassoIcon != roamingIcon
                  && pointerIcon != roamingIcon,
                "Toolbar items must map pointer, lasso, and roaming icons to the correct scope");
            Check(boardSelect.DisplayName == selectLabel
                  && boardRoaming.DisplayName == roamingLabel
                  && floatingSelect.DisplayName == lassoLabel
                  && boothSelect.DisplayName == lassoLabel
                  && boothRoaming.DisplayName == moveLabel
                  && selectLabel != lassoLabel
                  && moveLabel != roamingLabel,
                "Whiteboard selection must be Select, while video booth roaming must be Move");
            var previousToolbarIconStyle = SettingsManager.Settings.Appearance.ToolbarIconStyle;
            try
            {
                foreach (var style in new[] { 0, 1 })
                {
                    SettingsManager.Settings.Appearance.ToolbarIconStyle = style;
                    var centeredGeometries = floatingLibrary.Select(item => item.IconGeometry)
                        .Concat(whiteboardLibrary.Select(item => item.IconGeometry))
                        .Concat(boothLibrary.Select(item => item.IconGeometry))
                        .Append(ToolbarSvgIcons.Get("check-badge", solid: style == 1))
                        .Where(markup => !string.IsNullOrEmpty(markup))
                        .ToList();
                    foreach (var markup in centeredGeometries)
                    {
                        var bounds = Geometry.Parse(markup).Bounds;
                        var centerY = bounds.Top + bounds.Height / 2d;
                        Check(Math.Abs(centerY - 12d) < 0.02,
                            $"Toolbar SVG icon is not vertically centered: centerY={centerY:F2}");
                    }
                }
            }
            finally
            {
                SettingsManager.Settings.Appearance.ToolbarIconStyle = previousToolbarIconStyle;
            }
            try
            {
                foreach (var style in new[] { 0, 1, 2 })
                {
                    SettingsManager.Settings.Appearance.ToolbarIconStyle = style;
                    var whiteboardSelect = BoardToolbarRegistry.FindItem("board.select", false);
                    var whiteboardRoaming = BoardToolbarRegistry.FindItem("board.roaming", false);
                    var boothSelectItem = BoardToolbarRegistry.FindItem("board.select", true);
                    var boothRoamingItem = BoardToolbarRegistry.FindItem("board.roaming", true);
                    var whiteboardPen = BoardToolbarRegistry.FindItem("board.pen", false);
                    var boothPen = BoardToolbarRegistry.FindItem("board.pen", true);
                    var pointer = ToolbarSvgIcons.Current("board-select");
                    var lasso = ToolbarSvgIcons.Current("lasso");
                    var roaming = ToolbarSvgIcons.Current("roaming");
                    Check(whiteboardSelect.IconGeometry == pointer
                          && whiteboardRoaming.IconGeometry == roaming
                          && boothSelectItem.IconGeometry == lasso
                          && boothRoamingItem.IconGeometry == pointer
                          && whiteboardSelect.DisplayName == selectLabel
                          && whiteboardRoaming.DisplayName == roamingLabel
                          && boothSelectItem.DisplayName == lassoLabel
                          && boothRoamingItem.DisplayName == moveLabel
                          && boothPen.IconGeometry == whiteboardPen.IconGeometry
                          && boothPen.DisplayName == whiteboardPen.DisplayName
                          && pointer != lasso
                          && pointer != roaming,
                        $"Toolbar icon style {style} must preserve whiteboard Select and video booth Move semantics");
                }
            }
            finally
            {
                SettingsManager.Settings.Appearance.ToolbarIconStyle = previousToolbarIconStyle;
            }
            var previousBoothRender = BoardToolbarRegistry.RenderInBoothMode;
            try
            {
                var host = new NullBoardToolbarHost();
                BoardToolbarRegistry.RenderInBoothMode = false;
                var whiteboardViews = BoardToolbarRegistry.BuildGroup(host, "board.select", "board.roaming");
                var whiteboardSelectButton = (BoardToolbarButton)whiteboardViews[0];
                var whiteboardRoamingButton = (BoardToolbarButton)whiteboardViews[1];
                BoardToolbarRegistry.RenderInBoothMode = true;
                var boothViews = BoardToolbarRegistry.BuildGroup(host, "board.roaming", "board.select");
                var boothRoamingButton = (BoardToolbarButton)boothViews[0];
                var boothSelectButton = (BoardToolbarButton)boothViews[1];
                Check(whiteboardSelectButton.Label == selectLabel
                      && whiteboardSelectButton.IconGeometry == ToolbarSvgIcons.Current("board-select")
                      && whiteboardRoamingButton.Label == roamingLabel
                      && boothRoamingButton.Label == moveLabel
                      && boothRoamingButton.IconGeometry == whiteboardSelectButton.IconGeometry
                      && boothSelectButton.Label == lassoLabel
                      && boothSelectButton.IconGeometry == ToolbarSvgIcons.Current("lasso"),
                    "Board toolbar rendering must resolve label and icon from the active scope");
            }
            finally
            {
                BoardToolbarRegistry.RenderInBoothMode = previousBoothRender;
            }
            var originalCursor = ToolbarOriginalIcons.GetGeometry("cursor");
            var originalLasso = ToolbarOriginalIcons.GetGeometry("lasso");
            var originalBoardSelect = ToolbarOriginalIcons.GetGeometry("board-select");
            var originalRoaming = ToolbarOriginalIcons.GetGeometry("roaming");
            const string whiteboardSelectPointer =
                "F1 M24,24z M0,0z M22.7989,10.1653L1.14304,1.14304 10.1653,22.7989 12.8305,14.9518 19.6892,21.8105 21.8105,19.6892 14.9518,12.8305 22.7989,10.1653z";
            Check(originalCursor != originalLasso
                  && originalLasso != originalRoaming
                  && originalCursor != originalRoaming
                  && originalBoardSelect == whiteboardSelectPointer
                  && originalBoardSelect != originalLasso
                  && originalBoardSelect != originalRoaming
                  && originalRoaming == XamlGraphicsIconGeometries.RoamingIcon
                  && originalRoaming.StartsWith("F0 M24,24z M0,0z M8.26625,10.5636", StringComparison.Ordinal),
                "Original icon style must keep the historic whiteboard pointer and roaming hand icons");

            var boardDefault = BoardToolbarLayoutSettings.CreateDefault();
            var boardLeft = boardDefault.Areas.Single(area => area.Id == "left");
            var boardCenter = boardDefault.Areas.Single(area => area.Id == "center");
            var boardRight = boardDefault.Areas.Single(area => area.Id == "right");
            var previousWhiteboardDefault = new BoardToolbarLayoutSettings
            {
                Areas = new List<BoardToolbarAreaEntry>
                {
                    new()
                    {
                        Id = "left",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "workspace",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.videoBooth" }, new() { Id = "board.exit" }
                                }
                            }
                        }
                    },
                    new()
                    {
                        Id = "center",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "view",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.gesture" }, new() { Id = "board.backgroundColor" }
                                }
                            },
                            new()
                            {
                                Id = "tools",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.select" }, new() { Id = "board.roaming" }, new() { Id = "board.pen" },
                                    new() { Id = "board.inkFreeze" }, new() { Id = "board.eraser" },
                                    new() { Id = "board.strokeEraser" }, new() { Id = "board.shape" },
                                    new() { Id = "board.insertImage" }, new() { Id = "board.undo" },
                                    new() { Id = "board.redo" }, new() { Id = "board.clear" }
                                }
                            }
                        }
                    },
                    new()
                    {
                        Id = "right",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "page",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.previousPage" }, new() { Id = "board.pageInfo" },
                                    new() { Id = "board.nextPage" }, new() { Id = "board.addNewPage" }
                                }
                            },
                            new()
                            {
                                Id = "tools",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.tools" }
                                }
                            }
                        }
                    }
                }
            };
            Check(BoardToolbarRegistry.IsLegacyWhiteboardDefaultLayout(previousWhiteboardDefault),
                "Previous untouched whiteboard default must still be recognized and migrated");
            Check(boardLeft.Groups.SelectMany(group => group.Components).Select(component => component.Id)
                    .SequenceEqual(new[] { "board.previousPage", "board.pageInfo", "board.nextPage", "board.videoBooth" }),
                "Whiteboard default left area should keep page navigation and video booth entry");
            Check(boardCenter.Groups.Single(group => group.Id == "tools").Components.Select(component => component.Id)
                    .SequenceEqual(new[]
                    {
                        "board.select", "board.pen", "board.inkFreeze", "board.roaming", "board.eraser",
                        "board.shape", "board.insertImage", "board.undo", "board.redo"
                    }),
                "Whiteboard default tool group must follow the restored layout order without optional line eraser or clear");
            Check(boardCenter.Groups.Single(group => group.Id == "system").Components.Select(component => component.Id)
                    .SequenceEqual(new[] { "board.tools", "board.exit" }),
                "Whiteboard default center area should keep tools and exit actions in the system group");
            Check(boardRight.Groups.Single(group => group.Id == "page").Components.Select(component => component.Id)
                    .SequenceEqual(new[]
                    {
                        "board.addNewPage", "board.previousPage", "board.pageInfo", "board.nextPage"
                    }),
                "Whiteboard default right area should own add-page and page navigation controls");

            var boothDefault = BoardToolbarLayoutSettings.CreateDefaultVideoBooth();
            var boothCenter = boothDefault.Areas.Single(area => area.Id == "center");
            var previousBoothDefault = BoardToolbarLayoutSettings.CreateDefaultVideoBooth();
            previousBoothDefault.Areas.Single(area => area.Id == "left").Groups = new List<BoardToolbarGroupEntry>
            {
                new()
                {
                    Id = "workspace",
                    Components = new List<BoardToolbarComponentEntry>
                    {
                        new() { Id = "board.videoBooth" }, new() { Id = "board.exit" }
                    }
                }
            };
            previousBoothDefault.Areas.Single(area => area.Id == "center").Groups
                .RemoveAll(group => string.Equals(group.Id, "system", StringComparison.OrdinalIgnoreCase));
            previousBoothDefault.Areas.Single(area => area.Id == "center")
                .Groups.Single(group => group.Id == "tools").Components = new List<BoardToolbarComponentEntry>
                {
                    new() { Id = "board.select" }, new() { Id = "board.roaming" }, new() { Id = "board.pen" },
                    new() { Id = "board.eraser" }, new() { Id = "board.strokeEraser" },
                    new() { Id = "board.shape" }, new() { Id = "board.undo" },
                    new() { Id = "board.redo" }, new() { Id = "board.clear" }
                };
            Check(BoardToolbarRegistry.IsLegacyVideoBoothDefaultLayout(previousBoothDefault),
                "Previous untouched video booth default must still be recognized and migrated");
            Check(boothCenter.Groups.Single(group => group.Id == "tools").Components.Select(component => component.Id)
                    .SequenceEqual(new[]
                    {
                        "board.roaming", "board.pen", "board.select", "board.eraser",
                        "board.shape", "board.undo", "board.redo"
                    }),
                "Video booth default tool group must order mouse/roaming, pen, lasso select, then area eraser");
            Check(boothCenter.Groups.Single(group => group.Id == "videoBooth").Components.Select(component => component.Id)
                    .SequenceEqual(new[]
                    {
                        BoardToolbarRegistry.BoothCaptureItemId, BoardToolbarRegistry.BoothRotateItemId,
                        BoardToolbarRegistry.BoothCorrectionItemId, BoardToolbarRegistry.BoothScanItemId,
                        BoardToolbarRegistry.BoothImportItemId, BoardToolbarRegistry.BoothExportItemId,
                        BoardToolbarRegistry.BoothMenuItemId
                    }),
                "Video booth default operations group order is not coherent");
            Check(boothDefault.Areas.Single(area => area.Id == "right").Groups.Single(group => group.Id == "page")
                    .Components.Select(component => component.Id).SequenceEqual(new[]
                    {
                        BoardToolbarRegistry.BoothExpandItemId, "board.previousPage", "board.pageInfo", "board.nextPage"
                    }),
                "Video booth default right area should group album expand and paging together");

            var boardConditionKeys = BoardToolbarRegistry.AvailableConditions.Select(item => item.Key).ToList();
            Check(new[] { "isCurrentPageFrozen", "isBoothPhotoPage", "isVideoBoothMode", "isPPTMode" }
                    .All(boardConditionKeys.Contains),
                "Whiteboard and video booth rule conditions are incomplete");
            var boothPhotoRuleset = new ToolbarRuleset
            {
                Groups = new List<ToolbarRuleGroup>
                {
                    new()
                    {
                        Rules = new List<ToolbarRule>
                        {
                            new() { ConditionId = "isBoothPhotoPage" }
                        }
                    }
                }
            };
            Check(ToolbarRegistry.EvaluateRuleset(boothPhotoRuleset,
                    new Dictionary<string, bool> { ["isBoothPhotoPage"] = true }),
                "Board rule evaluation did not hide when the configured condition was true");
            var rulesetEntry = new BoardToolbarComponentEntry
            {
                Id = "board.pen",
                HidingRuleset = new ToolbarRuleset
                {
                    Groups = new List<ToolbarRuleGroup>
                    {
                        new()
                        {
                            Rules = new List<ToolbarRule>
                            {
                                new() { ConditionId = "isCurrentPageFrozen", IsReversed = true }
                            }
                        }
                    }
                }
            };
            var roundTripEntry = JsonConvert.DeserializeObject<BoardToolbarComponentEntry>(
                JsonConvert.SerializeObject(rulesetEntry));
            Check(roundTripEntry?.HidingRuleset?.Groups?.Single().Rules?.Single().ConditionId == "isCurrentPageFrozen"
                  && roundTripEntry.HidingRuleset.Groups.Single().Rules.Single().IsReversed,
                "Board component hiding ruleset was not serialized and restored");
            var ruleView = new Border();
            var rulePanel = new StackPanel();
            var ruleGroupBorder = new Border { Child = rulePanel };
            rulePanel.Children.Add(ruleView);
            ruleView.SetValue(BoardToolbarRegistry.HidingRulesetProperty, rulesetEntry.HidingRuleset);
            BoardToolbarRegistry.UpdateRuleVisibility(null, new FrameworkElement[] { ruleView });
            Check(ruleView.Visibility == Visibility.Collapsed
                  && ruleGroupBorder.Visibility == Visibility.Collapsed,
                "Board rule visibility update did not hide the component and its emptied group");
            rulesetEntry.HidingRuleset.Groups.Single().Rules.Single().IsReversed = false;
            BoardToolbarRegistry.UpdateRuleVisibility(null, new FrameworkElement[] { ruleView });
            Check(ruleView.Visibility == Visibility.Visible
                  && ruleGroupBorder.Visibility == Visibility.Visible,
                "Board rule visibility update did not restore a component when its condition stopped matching");

            var previousRoot = App.RootPath;
            App.RootPath = Path.Combine(previousRoot, "toolbar-library-migration", Guid.NewGuid().ToString("N"));
            try
            {
                ToolbarRegistry.SaveConfigFile("default", CreateLegacyFloatingLayout());
                var migratedFloating = ToolbarRegistry.LoadConfigFile("default");
                Check(migratedFloating.Components.Select(component => component.Id).SequenceEqual(
                        floatingDefault.Components.Select(component => component.Id)),
                    "Legacy untouched floating default config was not migrated to the new default order");

                var previousSharedFloating = new ToolbarLayoutSettings
                {
                    Components = new List<ToolbarComponentEntry>
                    {
                        new() { Id = "builtin.cursor" }, new() { Id = "builtin.pen" },
                        new() { Id = "builtin.quickColorPalette" }, new() { Id = "builtin.inkFreeze" },
                        new()
                        {
                            Id = "builtin.group",
                            Children = new List<ToolbarComponentEntry>
                            {
                                new() { Id = "builtin.select" }, new() { Id = "builtin.roaming" },
                                new() { Id = "builtin.eraser" }, new() { Id = "builtin.eraserByStrokes" },
                                new() { Id = "builtin.shapeDraw" }, new() { Id = "builtin.undo" },
                                new() { Id = "builtin.redo" }
                            }
                        },
                        new() { Id = "builtin.clear" }, new() { Id = "builtin.separator" },
                        new() { Id = "builtin.whiteboard" }, new() { Id = "builtin.videoBooth" },
                        new() { Id = "builtin.tools" }, new() { Id = "builtin.fold" },
                        new() { Id = "builtin.gesture" }, new() { Id = "builtin.exit" }
                    }
                };
                Check(ToolbarRegistry.IsLegacyDefaultLayout(previousSharedFloating),
                    "Previous untouched floating default must still be recognized and migrated");
                ToolbarRegistry.SaveConfigFile("default", previousSharedFloating);
                var migratedPreviousShared = ToolbarRegistry.LoadConfigFile("default");
                Check(migratedPreviousShared.Components.Select(component => component.Id).SequenceEqual(
                        floatingDefault.Components.Select(component => component.Id)),
                    "Previous untouched floating default config was not migrated to the semantic order");

                var customFloating = ToolbarRegistry.CreateDefaultLayout();
                customFloating.Components.Add(new ToolbarComponentEntry { Id = "builtin.screenshot" });
                ToolbarRegistry.SaveConfigFile("custom", customFloating);
                var loadedCustomFloating = ToolbarRegistry.LoadConfigFile("custom");
                Check(loadedCustomFloating.Components.Any(component => component.Id == "builtin.screenshot"),
                    "Custom floating toolbar config was overwritten by default-layout migration");

                BoardToolbarRegistry.SaveConfigFile("default", CreateLegacyWhiteboardLayout());
                var migratedBoard = BoardToolbarRegistry.LoadConfigFile("default");
                Check(migratedBoard.Areas.Single(area => area.Id == "left").Groups
                        .SelectMany(group => group.Components).Select(component => component.Id)
                        .SequenceEqual(new[] { "board.previousPage", "board.pageInfo", "board.nextPage", "board.videoBooth" }),
                    "Legacy untouched whiteboard default config was not migrated to the new default order");

                BoardToolbarRegistry.SaveConfigFile("default", CreateLegacyVideoBoothLayout(), true);
                var migratedBooth = BoardToolbarRegistry.LoadConfigFile("default", true);
                Check(migratedBooth.Areas.Single(area => area.Id == "center").Groups
                        .Single(group => group.Id == "tools").Components
                        .Select(component => component.Id).SequenceEqual(boothCenter.Groups
                            .Single(group => group.Id == "tools").Components.Select(component => component.Id)),
                    "Legacy untouched video booth default config was not migrated to the new default order");
            }
            finally
            {
                App.RootPath = previousRoot;
            }
        }

        private static ToolbarLayoutSettings CreateLegacyFloatingLayout()
        {
            return new ToolbarLayoutSettings
            {
                Components = new List<ToolbarComponentEntry>
                {
                    new() { Id = "builtin.cursor" },
                    new() { Id = "builtin.pen" },
                    new() { Id = "builtin.quickColorPalette" },
                    new() { Id = "builtin.inkFreeze" },
                    new() { Id = "builtin.clear" },
                    new()
                    {
                        Id = "builtin.group",
                        Children = new List<ToolbarComponentEntry>
                        {
                            new() { Id = "builtin.eraser" },
                            new() { Id = "builtin.eraserByStrokes" },
                            new() { Id = "builtin.select" },
                            new() { Id = "builtin.roaming" },
                            new() { Id = "builtin.shapeDraw" },
                            new() { Id = "builtin.undo" },
                            new() { Id = "builtin.redo" },
                            new() { Id = "builtin.cursorWithDel" }
                        }
                    },
                    new() { Id = "builtin.separator" },
                    new() { Id = "builtin.whiteboard" },
                    new() { Id = "builtin.tools" },
                    new() { Id = "builtin.fold" },
                    new() { Id = "builtin.gesture" },
                    new() { Id = "builtin.exit" }
                }
            };
        }

        private static BoardToolbarLayoutSettings CreateLegacyWhiteboardLayout()
        {
            return new BoardToolbarLayoutSettings
            {
                Areas = new List<BoardToolbarAreaEntry>
                {
                    new()
                    {
                        Id = "left",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "navigation",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.previousPage" },
                                    new() { Id = "board.pageInfo" },
                                    new() { Id = "board.nextPage" }
                                }
                            },
                            new()
                            {
                                Id = "videoBooth",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.videoBooth" }
                                }
                            }
                        }
                    },
                    new()
                    {
                        Id = "center",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "gesture",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.gesture" },
                                    new() { Id = "board.backgroundColor" }
                                }
                            },
                            new()
                            {
                                Id = "tools",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.select" },
                                    new() { Id = "board.pen" },
                                    new() { Id = "board.inkFreeze" },
                                    new() { Id = "board.roaming" },
                                    new() { Id = "board.eraser" },
                                    new() { Id = "board.strokeEraser" },
                                    new() { Id = "board.shape" },
                                    new() { Id = "board.insertImage" },
                                    new() { Id = "board.undo" },
                                    new() { Id = "board.redo" }
                                }
                            },
                            new()
                            {
                                Id = "system",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.tools" },
                                    new() { Id = "board.exit" }
                                }
                            }
                        }
                    },
                    new()
                    {
                        Id = "right",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "addPage",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.addNewPage" }
                                }
                            },
                            new()
                            {
                                Id = "navigation",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.previousPage" },
                                    new() { Id = "board.pageInfo" },
                                    new() { Id = "board.nextPage" }
                                }
                            }
                        }
                    }
                }
            };
        }

        private static BoardToolbarLayoutSettings CreateLegacyVideoBoothLayout()
        {
            return new BoardToolbarLayoutSettings
            {
                Areas = new List<BoardToolbarAreaEntry>
                {
                    new()
                    {
                        Id = "left",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "videoBooth",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.videoBooth" },
                                    new() { Id = "board.exit" }
                                }
                            }
                        }
                    },
                    new()
                    {
                        Id = "center",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "videoBooth",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = BoardToolbarRegistry.BoothCaptureItemId },
                                    new() { Id = BoardToolbarRegistry.BoothRotateItemId },
                                    new() { Id = BoardToolbarRegistry.BoothCorrectionItemId },
                                    new() { Id = BoardToolbarRegistry.BoothScanItemId },
                                    new() { Id = BoardToolbarRegistry.BoothImportItemId },
                                    new() { Id = BoardToolbarRegistry.BoothExportItemId },
                                    new() { Id = BoardToolbarRegistry.BoothMenuItemId }
                                }
                            }
                        }
                    },
                    new()
                    {
                        Id = "right",
                        Groups = new List<BoardToolbarGroupEntry>
                        {
                            new()
                            {
                                Id = "videoBooth",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = BoardToolbarRegistry.BoothExpandItemId }
                                }
                            },
                            new()
                            {
                                Id = "navigation",
                                Components = new List<BoardToolbarComponentEntry>
                                {
                                    new() { Id = "board.previousPage" },
                                    new() { Id = "board.pageInfo" },
                                    new() { Id = "board.nextPage" }
                                }
                            }
                        }
                    }
                }
            };
        }

        private static void ToolPenEraserGroupModes()
        {
            foreach (var name in new[] { "highlight", "laser-pen" })
            {
                var outline = ToolbarSvgIcons.Outline(name);
                var solid = ToolbarSvgIcons.Solid(name);
                Check(!string.IsNullOrEmpty(outline)
                      && !string.IsNullOrEmpty(solid)
                      && outline != solid,
                    $"Toolbar icon [{name}] must have distinct outline and solid variants");
                foreach (var markup in new[] { outline, solid })
                {
                    var bounds = Geometry.Parse(markup).Bounds;
                    Check(Math.Abs(bounds.Top + bounds.Height / 2d - 12d) < 0.02,
                        $"Toolbar icon [{name}] must stay vertically centered");
                }
            }

            var menuOutline = Geometry.Parse(ToolbarSvgIcons.Outline("booth-menu")).Bounds;
            var menuSolid = Geometry.Parse(ToolbarSvgIcons.Solid("booth-menu")).Bounds;
            Check(menuOutline.Height > 10d && menuSolid.Height > 10d,
                "Video booth menu must use a menu icon instead of three dots");

            foreach (var style in new[] { "Outline", "Solid" })
            {
                var gestureMarkup = style == "Outline"
                    ? ToolbarSvgIcons.Outline("gesture")
                    : ToolbarSvgIcons.Solid("gesture");
                var viewportBounds = Geometry.Parse(gestureMarkup).Bounds;
                Check(Math.Abs(viewportBounds.Top + viewportBounds.Height / 2d - 12d) < 0.02
                      && Math.Abs(viewportBounds.Left + viewportBounds.Width / 2d - 12d) < 0.02,
                    $"Gesture icon [{style}] must stay centered in the 24x24 viewport");
                var glyphOnlyMarkup = gestureMarkup
                    .Replace("M0,0z M24,24z ", string.Empty, StringComparison.Ordinal);
                var gestureBounds = Geometry.Parse(glyphOnlyMarkup).Bounds;
                Check(gestureBounds.Height > 18d
                      && gestureBounds.Width < gestureBounds.Height - 2d
                      && Math.Abs(gestureBounds.Top + gestureBounds.Height / 2d - 12d) < 0.02,
                    $"Gesture icon [{style}] must use a centered hand");

                var boothBounds = Geometry.Parse(style == "Outline"
                    ? ToolbarSvgIcons.Outline("video-booth")
                    : ToolbarSvgIcons.Solid("video-booth")).Bounds;
                Check(Math.Abs(boothBounds.Top + boothBounds.Height / 2d - 12d) < 0.02,
                    $"Video booth icon [{style}] must stay vertically centered");
            }

            foreach (var style in new[] { "Outline", "Solid" })
            {
                var eraserBounds = Geometry.Parse(style == "Outline"
                    ? ToolbarSvgIcons.Outline("eraser")
                    : ToolbarSvgIcons.Solid("eraser")).Bounds;
                var strokeEraserBounds = Geometry.Parse(style == "Outline"
                    ? ToolbarSvgIcons.Outline("stroke-eraser")
                    : ToolbarSvgIcons.Solid("stroke-eraser")).Bounds;
                Check(Math.Abs(eraserBounds.Width - strokeEraserBounds.Width) < 2.5d
                      && Math.Abs(eraserBounds.Height - strokeEraserBounds.Height) < 1.5d
                      && Math.Abs(eraserBounds.Top + eraserBounds.Height / 2d - 12d) < 0.02
                      && Math.Abs(strokeEraserBounds.Top + strokeEraserBounds.Height / 2d - 12d) < 0.02,
                    $"Area and stroke eraser icons must share the same eraser body size [{style}]");
            }

            var previousStyle = SettingsManager.Settings.Appearance.ToolbarIconStyle;
            try
            {
                SettingsManager.Settings.Appearance.ToolbarIconStyle = 2;
                Check(new[] { "highlight", "laser-pen" }
                      .All(name => !string.IsNullOrEmpty(ToolbarSvgIcons.Current(name))),
                    "Original icon style must provide the highlighter and laser-pen icons");
                Check(string.IsNullOrEmpty(ToolbarSvgIcons.GetOriginalGlyph("video-booth"))
                      && !string.IsNullOrEmpty(ToolbarSvgIcons.Current("video-booth")),
                    "Original icon style must keep the video booth icon on centered vector geometry");
            }
            finally
            {
                SettingsManager.Settings.Appearance.ToolbarIconStyle = previousStyle;
            }

            var eraserPopup = new EraserPopupContent();
            eraserPopup.ConfigureToolTabs(integrated: false, selectedIndex: 0);
            Check(!eraserPopup.IntegratedMode
                  && eraserPopup.TabBar.Tabs.Count == 2
                  && eraserPopup.SelectedToolIndex == 0,
                "Grouped eraser popup must show both area and stroke eraser tabs like the pen menu");
            eraserPopup.ConfigureToolTabs(integrated: false, selectedIndex: 1);
            Check(!eraserPopup.IntegratedMode
                  && eraserPopup.TabBar.Tabs.Count == 2
                  && eraserPopup.SelectedToolIndex == 1,
                "Grouped eraser popup must honor selecting the stroke eraser tab");
            eraserPopup.ConfigureToolTabs(integrated: true, selectedIndex: 1);
            Check(eraserPopup.IntegratedMode
                  && eraserPopup.TabBar.Tabs.Count == 2
                  && eraserPopup.SelectedToolIndex == 1,
                "Integrated eraser popup must provide area and stroke eraser tabs");

            var floatingSettingsPage = new ToolbarPage
            {
                SelectedEntry = new ToolbarComponentEntry { Id = "builtin.pen" }
            };
            var floatingSettingsHost = floatingSettingsPage.FindName("PanelPluginCustomSettings") as Panel;
            Check(floatingSettingsHost != null && floatingSettingsHost.Children.Count > 0,
                "Floating pen component settings must expose the integrated/grouped panel");

            var boardSettingsPage = new BoardToolbarPage
            {
                SelectedEntry = new BoardToolbarComponentEntry { Id = "board.eraser" }
            };
            var boardSettingsHost = boardSettingsPage.FindName("PanelPluginCustomSettings") as Panel;
            Check(boardSettingsHost != null && boardSettingsHost.Children.Count > 0,
                "Board eraser component settings must expose the integrated/grouped panel");

            IReadOnlyList<ToolGroupMember> Resolve(string id, Dictionary<string, string> values)
                => ToolGroupSettings.GetRenderMembers(
                    id,
                    key => values.TryGetValue(key, out var value) ? value : null);

            var integratedPen = Resolve("board.pen", new Dictionary<string, string>());
            Check(integratedPen.Count == 1
                  && integratedPen[0].Id == "board.pen"
                  && !integratedPen[0].GroupedMember,
                "Pen must default to integrated mode");

            var groupedPen = Resolve("board.pen", new Dictionary<string, string>
            {
                [ToolGroupSettings.ModeKey] = "grouped",
                [ToolGroupSettings.ShowPrimaryKey] = "true",
                [ToolGroupSettings.ShowSecondaryKey] = "true",
                [ToolGroupSettings.ShowTertiaryKey] = "true"
            });
            Check(groupedPen.Select(member => member.Id).SequenceEqual(new[]
                  {
                      "board.pen", "board.highlighter", "board.laserPen"
                  })
                  && groupedPen.Select(member => member.PenVariant).SequenceEqual(new int?[] { 0, 1, 2 })
                  && groupedPen.All(member => member.GroupedMember),
                "Grouped pen mode must resolve all three pen buttons");

            var groupedPenSingle = Resolve("builtin.pen", new Dictionary<string, string>
            {
                [ToolGroupSettings.ModeKey] = "grouped",
                [ToolGroupSettings.ShowPrimaryKey] = "false",
                [ToolGroupSettings.ShowSecondaryKey] = "true",
                [ToolGroupSettings.ShowTertiaryKey] = "false"
            });
            Check(groupedPenSingle.Count == 1
                  && groupedPenSingle[0].Id == "builtin.highlighter"
                  && groupedPenSingle[0].PenVariant == 1,
                "Grouped pen mode must allow showing only the highlighter");

            var groupedPenWithTemp = ToolGroupSettings.GetRenderMembers(
                "builtin.pen",
                key => key switch
                {
                    ToolGroupSettings.ModeKey => "grouped",
                    ToolGroupSettings.ShowPrimaryKey => "true",
                    ToolGroupSettings.ShowSecondaryKey => "true",
                    ToolGroupSettings.ShowTertiaryKey => "false",
                    _ => null
                },
                includeTemporary: true);
            Check(groupedPenWithTemp.Count == 3
                  && !groupedPenWithTemp[0].TemporaryWhenActive
                  && !groupedPenWithTemp[1].TemporaryWhenActive
                  && groupedPenWithTemp[2].Id == "builtin.laserPen"
                  && groupedPenWithTemp[2].TemporaryWhenActive,
                "Grouped pen with temporary variants must mark disabled variants as TemporaryWhenActive");

            var defaultEraser = Resolve("board.eraser", new Dictionary<string, string>());
            Check(defaultEraser.Count == 1
                  && defaultEraser[0].Id == "board.eraser"
                  && !defaultEraser[0].IntegratedEraser,
                "Eraser must default to grouped mode");

            var groupedEraser = Resolve("board.eraser", new Dictionary<string, string>
            {
                [ToolGroupSettings.ModeKey] = "grouped",
                [ToolGroupSettings.ShowPrimaryKey] = "true",
                [ToolGroupSettings.ShowSecondaryKey] = "true"
            });
            Check(groupedEraser.Select(member => member.Id).SequenceEqual(new[]
                  {
                      "board.eraser", "board.strokeEraser"
                  }),
                "Grouped eraser mode must be able to show area and stroke erasers together");

            var integratedEraser = Resolve("board.eraser", new Dictionary<string, string>
            {
                [ToolGroupSettings.ModeKey] = "integrated"
            });
            Check(integratedEraser.Count == 1
                  && integratedEraser[0].Id == "board.eraser"
                  && integratedEraser[0].IntegratedEraser,
                "Integrated eraser mode must merge area and stroke erasers into one button");

            var boardMigrationName = "legacy-eraser-" + Guid.NewGuid().ToString("N");
            BoardToolbarRegistry.SaveConfigFile(
                boardMigrationName,
                new BoardToolbarLayoutSettings
                {
                    Areas = new List<BoardToolbarAreaEntry>
                    {
                        new()
                        {
                            Id = "center",
                            Groups = new List<BoardToolbarGroupEntry>
                            {
                                new()
                                {
                                    Id = "area-eraser",
                                    Components = new List<BoardToolbarComponentEntry>
                                    {
                                        new() { Id = "board.eraser" }
                                    }
                                },
                                new()
                                {
                                    Id = "stroke-eraser",
                                    Components = new List<BoardToolbarComponentEntry>
                                    {
                                        new() { Id = "board.strokeEraser" }
                                    }
                                }
                            }
                        }
                    }
                },
                false);
            var migratedBoard = BoardToolbarRegistry.LoadConfigFile(boardMigrationName, false);
            var migratedBoardErasers = migratedBoard.Areas[0].Groups
                .SelectMany(group => group.Components)
                .ToList();
            Check(migratedBoardErasers.Count == 1
                  && migratedBoardErasers[0].Id == "board.eraser"
                  && migratedBoardErasers[0].GetSettingString(ToolGroupSettings.ModeKey) == "grouped"
                  && migratedBoardErasers[0].GetSettingBool(ToolGroupSettings.ShowPrimaryKey)
                  && migratedBoardErasers[0].GetSettingBool(ToolGroupSettings.ShowSecondaryKey),
                "Legacy split board erasers in separate groups must migrate into one grouped eraser component");

            var floatingMigrationName = "legacy-floating-eraser-" + Guid.NewGuid().ToString("N");
            ToolbarRegistry.SaveConfigFile(
                floatingMigrationName,
                new ToolbarLayoutSettings
                {
                    Components = new List<ToolbarComponentEntry>
                    {
                        new()
                        {
                            Id = "builtin.group",
                            InstanceId = "area-eraser-group",
                            Children = new List<ToolbarComponentEntry>
                            {
                                new() { Id = "builtin.eraser" }
                            }
                        },
                        new()
                        {
                            Id = "builtin.group",
                            InstanceId = "stroke-eraser-group",
                            Children = new List<ToolbarComponentEntry>
                            {
                                new() { Id = "builtin.eraserByStrokes" }
                            }
                        }
                    }
                });
            var migratedFloating = ToolbarRegistry.LoadConfigFile(floatingMigrationName);
            var migratedFloatingErasers = migratedFloating.Components
                .SelectMany(component => component.IsGroup
                    ? (IEnumerable<ToolbarComponentEntry>)(component.Children ?? new List<ToolbarComponentEntry>())
                    : new[] { component })
                .ToList();
            Check(migratedFloatingErasers.Count == 1
                  && migratedFloatingErasers[0].Id == "builtin.eraser"
                  && migratedFloatingErasers[0].GetSettingString(ToolGroupSettings.ModeKey) == "grouped"
                  && migratedFloatingErasers[0].GetSettingBool(ToolGroupSettings.ShowPrimaryKey)
                  && migratedFloatingErasers[0].GetSettingBool(ToolGroupSettings.ShowSecondaryKey),
                "Legacy split floating erasers in separate groups must migrate into one grouped eraser component");

            var host = new NullBoardToolbarHost();
            var previousBoothMode = BoardToolbarRegistry.RenderInBoothMode;
            try
            {
                BoardToolbarRegistry.RenderInBoothMode = false;
                var penEntry = new BoardToolbarComponentEntry { Id = "board.pen" };
                penEntry.SetSetting(ToolGroupSettings.ModeKey, "grouped");
                penEntry.SetSetting(ToolGroupSettings.ShowPrimaryKey, true);
                penEntry.SetSetting(ToolGroupSettings.ShowSecondaryKey, true);
                penEntry.SetSetting(ToolGroupSettings.ShowTertiaryKey, true);
                var penViews = BoardToolbarRegistry.BuildGroup(
                    host,
                    new List<BoardToolbarComponentEntry> { penEntry })
                    .OfType<BoardToolbarButton>()
                    .ToList();
                Check(penViews.Count == 3
                      && penViews[0].Label == Ink_Canvas.Properties.FloatingBarStrings.Board_WritingPen
                      && penViews[1].Label == Ink_Canvas.Properties.FloatingBarStrings.Board_Highlighter
                      && penViews[2].Label == Ink_Canvas.Properties.FloatingBarStrings.Board_LaserPen
                      && ToolGroupViewProperties.GetPenVariant(penViews[0]) == 0
                      && ToolGroupViewProperties.GetPenVariant(penViews[1]) == 1
                      && ToolGroupViewProperties.GetPenVariant(penViews[2]) == 2
                      && host.Views.ContainsKey("board.pen")
                      && host.Views.ContainsKey("board.highlighter")
                      && host.Views.ContainsKey("board.laserPen"),
                    "Board toolbar must render grouped pen buttons from one component");

                host.Views.Clear();
                var groupedEraserEntry = new BoardToolbarComponentEntry { Id = "board.eraser" };
                groupedEraserEntry.SetSetting(ToolGroupSettings.ModeKey, "grouped");
                groupedEraserEntry.SetSetting(ToolGroupSettings.ShowPrimaryKey, true);
                groupedEraserEntry.SetSetting(ToolGroupSettings.ShowSecondaryKey, true);
                var groupedEraserViews = BoardToolbarRegistry.BuildGroup(
                    host,
                    new List<BoardToolbarComponentEntry> { groupedEraserEntry });
                Check(groupedEraserViews.Count == 2
                      && host.Views.ContainsKey("board.eraser")
                      && host.Views.ContainsKey("board.strokeEraser"),
                    "Board toolbar must render both erasers in grouped mode");

                host.Views.Clear();
                var integratedEraserEntry = new BoardToolbarComponentEntry { Id = "board.eraser" };
                integratedEraserEntry.SetSetting(ToolGroupSettings.ModeKey, "integrated");
                var integratedEraserViews = BoardToolbarRegistry.BuildGroup(
                    host,
                    new List<BoardToolbarComponentEntry> { integratedEraserEntry });
                Check(integratedEraserViews.Count == 1
                      && integratedEraserViews[0] is BoardToolbarButton integratedButton
                      && integratedButton.Label == Ink_Canvas.Properties.FloatingBarStrings.Board_Eraser
                      && ToolGroupViewProperties.GetIntegratedEraser(integratedButton)
                      && host.Views.ContainsKey("board.eraser")
                      && !host.Views.ContainsKey("board.strokeEraser"),
                    "Board toolbar must merge erasers into one integrated button");
            }
            finally
            {
                BoardToolbarRegistry.RenderInBoothMode = previousBoothMode;
            }

            var floatingHost = new NullToolbarHost();
            var floatingPen = ToolbarRegistry.Discover()
                .Single(item => item.Id == "builtin.pen") as SharedFloatingToolItem;
            Check(floatingPen != null, "Floating pen item was not found");
            var groupedFloatingPenButton = (ToolbarImageButton)floatingPen
                .WithGroupMode(groupedMember: true, integratedEraser: false)
                .BuildView(floatingHost);
            Check(groupedFloatingPenButton.Label == Ink_Canvas.Properties.FloatingBarStrings.Board_WritingPen
                  && ToolGroupViewProperties.GetPenVariant(groupedFloatingPenButton) == 0,
                "Floating grouped pen must mark its writing-pen member");

            var floatingEraser = ToolbarRegistry.Discover()
                .Single(item => item.Id == "builtin.eraser") as SharedFloatingToolItem;
            var integratedFloatingEraser = (ToolbarImageButton)floatingEraser
                .WithGroupMode(groupedMember: false, integratedEraser: true)
                .BuildView(floatingHost);
            Check(integratedFloatingEraser.Label == Ink_Canvas.Properties.FloatingBarStrings.Board_Eraser
                  && ToolGroupViewProperties.GetIntegratedEraser(integratedFloatingEraser),
                "Floating integrated eraser must share the integrated eraser handler");
        }

        private static void ShapeToolButtonFeedbackMovesAndClears()
        {
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            var first = new GeometryButton();
            var second = new GeometryButton();

            Call(window, "ShowShapeToolButtonPressFeedback", first);
            Check(Math.Abs(first.Opacity - 0.3) < 0.001,
                "Long-press shape feedback did not dim the pressed button");

            Call(window, "ShowShapeToolButtonPressFeedback", second);
            Check(Math.Abs(first.Opacity - 1.0) < 0.001
                  && Math.Abs(second.Opacity - 0.3) < 0.001,
                "Selecting another shape left the previous button dimmed");

            Call(window, "ResetShapeToolButtonFeedback");
            Check(Math.Abs(second.Opacity - 1.0) < 0.001,
                "Resetting shape feedback did not restore the selected button");
        }

        private static int ShowSettingsWindow(Application app)
        {
            var window = CreateSettingsWindow();
            window.ShowInTaskbar = true;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Width = 1180;
            window.Height = 800;
            window.Loaded += (_, _) =>
            {
                window.NavigateToPage("PalmEraserPage");
                window.Dispatcher.BeginInvoke(
                    new Action(() => window.NavigateToPage("PalmEraserAdvancedPage")),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.MainWindow = window;
            window.Closed += (_, _) => app.Shutdown();
            window.Show();
            return app.Run();
        }

        private static HandySettingsWindow CreateSettingsWindow()
        {
            return new HandySettingsWindow
            {
                SuppressInitialNavigation = true,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
        }

        private static void SettingsWindowNavigationState()
        {
            var previousShutdown = Application.Current.ShutdownMode;
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = CreateSettingsWindow();
            window.Left = -16000;
            window.Top = -16000;
            window.ShowActivated = false;
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.NavigateToPage("PalmEraserPage");
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.NavigateToPage("PalmEraserAdvancedPage");
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                var navPanel = (Border)window.FindName("NavPanel");
                var navToggle = (Button)window.FindName("NavToggleButton");
                var navColumn = (ColumnDefinition)window.FindName("NavColumn");
                Check(window.CurrentPageTag == "PalmEraserAdvancedPage",
                    "Advanced page navigation did not update CurrentPageTag");
                Check(window.CompactNavigationEnabled && navPanel.Visibility == Visibility.Collapsed,
                    "Advanced page did not hide the navigation panel");
                Check(navToggle.Visibility == Visibility.Collapsed,
                    "Advanced page left the navigation toggle visible");

                Check(window.TryGoBack(), "Advanced page did not expose a real Frame back entry");
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Check(window.CurrentPageTag == "PalmEraserPage",
                    "Frame back did not restore the palm eraser page tag");
                Check(!window.CompactNavigationEnabled && navPanel.Visibility == Visibility.Visible,
                    "Frame back did not restore the navigation panel");
                Check(navToggle.Visibility == Visibility.Visible && navColumn.Width.Value > 0,
                    "Frame back did not restore the navigation toggle and column");

                var navItems = (System.Collections.IDictionary)typeof(HandySettingsWindow)
                    .GetField("_navItems", Members)
                    .GetValue(window);
                var palmItem = navItems["PalmEraserPage"];
                var isSelected = (bool)palmItem.GetType().GetProperty("IsSelected", Members)
                    .GetValue(palmItem);
                Check(isSelected, "Frame back did not restore the selected navigation item");

            }
            finally
            {
                window.Close();
                Application.Current.ShutdownMode = previousShutdown;
            }
        }

        private static TouchCalibrationPage PointPreviewPage()
        {
            var page = new TouchCalibrationPage();
            Set(page, "_host", new Window());
            Field<TextBox>(page, "OutlineWidth").Text = "100";
            Field<TextBox>(page, "OutlineHeight").Text = "80";
            Field<Button>(page, "SimulateButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var surface = Field<System.Windows.Controls.InkCanvas>(page, "Surface");
            surface.Measure(new Size(500, 500));
            surface.Arrange(new Rect(0, 0, 500, 500));
            return page;
        }

        private static void PreviewDown(TouchCalibrationPage page, long id, double x, double y) =>
            Call(page, "Begin", id, "WPF", new Point(x, y), 1d, 1d);

        private static void CalibrationPreviewSuppressesRemainingFingers()
        {
            foreach (bool pending in new[] { false, true })
            {
                var page = PointPreviewPage();
                var surface = Field<System.Windows.Controls.InkCanvas>(page, "Surface");
                var tracker = Field<object>(page, "_groupTracker");
                var existing = new Stroke(new StylusPointCollection { new StylusPoint(450, 450), new StylusPoint(480, 450) });
                surface.Strokes.Add(existing);
                try
                {
                    for (long id = 1; id <= 3; id++)
                    {
                        PreviewDown(page, id, id * 10, 20);
                        Call(tracker, "Up", id);
                        Call(tracker, "Down", id, id * 10d, 20d, long.MaxValue);
                    }
                    if (pending)
                    {
                        PreviewDown(page, 4, 200, 200);
                        Call(tracker, "Up", 4L);
                        Call(tracker, "Down", 4L, 200d, 200d, long.MaxValue);
                    }
                    long downTime = Environment.TickCount64 - 201;
                    for (long id = 1; id <= 3; id++)
                    {
                        Call(tracker, "Up", id);
                        Call(tracker, "Down", id, id * 10d, 20d, downTime);
                    }
                    Call(page, "EvaluatePointGroup");
                    Check((bool)Call(tracker, "IsPalm", 1L), "Calibration preview did not recognize the palm");
                    if (!pending) PreviewDown(page, 4, 200, 200);
                    Call(page, "Move", 4L, "WPF", new Point(220, 220), 1d, 1d);
                    Check(surface.Strokes.Count == 1 && surface.Strokes[0].StylusPoints.SequenceEqual(existing.StylusPoints),
                        $"Calibration preview leaked {surface.Strokes.Count - 1} finger stroke(s), pending={pending}");
                    for (long id = 1; id <= 3; id++) Call(page, "End", id, false);
                    Call(page, "Move", 4L, "WPF", new Point(240, 240), 1d, 1d);
                    PreviewDown(page, 5, 300, 300);
                    Check(surface.Strokes.Count == 1, "Calibration preview resumed writing before all palm-session contacts lifted");
                    Call(page, "End", 5L, false);
                    Call(page, "End", 4L, false);
                    Check(surface.Strokes.Count == 1 && surface.Strokes[0].StylusPoints.SequenceEqual(existing.StylusPoints), "Calibration preview left ink after lift or removed unrelated ink");
                    PreviewDown(page, 6, 200, 200);
                    Call(page, "Move", 6L, "WPF", new Point(220, 220), 1d, 1d);
                    Call(page, "End", 6L, false);
                    Check(surface.Strokes.Count == 2, "Calibration preview did not restore single-finger drawing after palm erasing");
                }
                finally { Call(page, "CancelPress"); }
            }
        }

        private static void CalibrationPreviewOwnsTouchInput()
        {
            var page = PointPreviewPage();
            var surface = Field<System.Windows.Controls.InkCanvas>(page, "Surface");
            try
            {
                Check(surface.EditingMode == InkCanvasEditingMode.Ink, "Idle calibration preview must allow drawing reference ink");
                PreviewDown(page, 1, 20, 20);
                Check(surface.EditingMode == InkCanvasEditingMode.None,
                    "Calibration preview leaves WPF built-in ink enabled while manually collecting touch strokes");
                Call(page, "End", 1L, false);
                Check(surface.EditingMode == InkCanvasEditingMode.Ink, "Lifting the final touch did not restore reference drawing");
                PreviewDown(page, 2, 20, 20);
                Call(page, "CancelPress");
                Check(surface.EditingMode == InkCanvasEditingMode.Ink, "Canceling calibration input did not restore reference drawing");
            }
            finally { Call(page, "CancelPress"); }
        }

        private static void PointRouteSaves()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings();
                var page = new TouchCalibrationPage();
                Set(page, "_host", new Window());
                Field<TextBox>(page, "OutlineWidth").Text = "100";
                Field<TextBox>(page, "OutlineHeight").Text = "80";
                var canvas = SettingsManager.Settings.Canvas;
                canvas.PalmMultiTouchMinimumContacts = 4;
                canvas.PalmMultiTouchWindowMs = 300;
                canvas.PalmMultiTouchTolerance = 1.5;
                Field<Button>(page, "SimulateButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var save = SaveButton(page);
                Check(save.Visibility == Visibility.Visible && save.IsEnabled, "The position-only calibration route has no usable save button");
                Field<Slider>(page, "SizeAdjustment").Value = 1.5;
                save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var record = SettingsManager.Settings.Advanced.TouchCalibration;
                Check(record?.IsValid() == true, "Position-only calibration was not saved");
                var restored = ReadSaved();
                Check(restored?.IsValid() == true && restored.OutlineWidth == 100 && restored.OutlineHeight == 80,
                    "Position-only calibration was not persisted");
                Check(restored.SizeAdjustment == 1.5, "Size adjustment was not persisted");
                Check((int)restored.GetType().GetProperty("MinimumContacts").GetValue(restored) == 4, "Contact count was not persisted");
                Check((int)restored.GetType().GetProperty("WindowMilliseconds").GetValue(restored) == 300, "Time window was not persisted");
                Check((double)restored.GetType().GetProperty("GroupTolerance").GetValue(restored) == 1.5, "Group tolerance was not persisted");
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void AreaRouteSaves()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings();
                var page = new TouchCalibrationPage();
                Set(page, "_host", new Window());
                Field<TextBox>(page, "OutlineWidth").Text = "60";
                Field<TextBox>(page, "OutlineHeight").Text = "60";
                Set(page, "_environment", new TouchCalibrationEnvironment
                {
                    Source = "WPF", Display = "DISPLAY1", PixelWidth = 1920, PixelHeight = 1080, DpiX = 1, DpiY = 1
                });
                Field<Button>(page, "NextButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AddPresses(Field<TouchCalibrationSampler>(page, "_palm"), 30);
                Field<Button>(page, "NextButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                AddPresses(Field<TouchCalibrationSampler>(page, "_finger"), 10);
                Field<Button>(page, "NextButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Field<Button>(page, "SkipButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var save = SaveButton(page);
                Check(save.Visibility == Visibility.Visible && save.IsEnabled, "Area calibration has no usable save button");
                save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(ReadSaved()?.PalmArea == 900, "Area calibration was not persisted");
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void FailedSaveRetainsDraft()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings();
                var page = new TouchCalibrationPage();
                Set(page, "_step", 4);
                var draft = new TouchCalibrationRecord
                {
                    FingerArea = 100, PalmArea = 900, OutlineWidth = 60, OutlineHeight = 60, AreaMultiplier = 4,
                    Environment = new TouchCalibrationEnvironment
                    { Source = "WPF", Display = "DISPLAY1", PixelWidth = 1920, PixelHeight = 1080, DpiX = 1, DpiY = 1 }
                };
                Set(page, "_draft", draft);
                Call(page, "ShowStep");
                var previous = SettingsManager.Settings.Advanced.TouchCalibration;
                string root = App.RootPath;
                Directory.CreateDirectory(root);
                string blocked = Path.Combine(root, "not-a-directory");
                File.WriteAllText(blocked, "test");
                App.RootPath = blocked;
                try
                {
                    SaveButton(page).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Check(ReferenceEquals(SettingsManager.Settings.Advanced.TouchCalibration, previous), "Failed save changed the live calibration");
                    Check(ReferenceEquals(Field<TouchCalibrationRecord>(page, "_draft"), draft), "Failed save discarded the draft");
                    Check(SaveButton(page).Visibility == Visibility.Visible, "Failed save removed the retry button");
                }
                finally { App.RootPath = root; }
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void AddPresses(TouchCalibrationSampler sampler, double side)
        {
            for (int i = 0; i < 3; i++)
            {
                sampler.BeginPress(true, 1, "WPF");
                sampler.AddSample(side, side, 0, 1, "WPF");
                sampler.EndPress();
            }
        }

        private static TouchCalibrationRecord ReadSaved() => JsonConvert.DeserializeObject<Settings>(
            File.ReadAllText(Path.Combine(App.RootPath, SettingsManager.SettingsFileName))).Advanced.TouchCalibration;

        // Avoid starting the full application's hardware, plugins and background services.
        // These methods only read the fields below and publish the pen-mode event.
        private static MainWindow PalmWindow()
        {
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            Set(window, "inkCanvas", new System.Windows.Controls.InkCanvas { EditingMode = InkCanvasEditingMode.None });
            Set(window, "isPalmEraserActive", true);
            Set(window, "palmEraserPreviousEditingMode", InkCanvasEditingMode.Ink);
            Set(window, "_changingPalmMode", true);
            return window;
        }

        private static void TemporaryPalmModePreservesAnnotation()
        {
            var window = PalmWindow();
            Check((bool)Call(window, "IsAnnotationModeActive"), "Palm activation falsely reports annotation exit");
            Set(window, "isPalmEraserActive", false);
            Set(window, "_changingPalmMode", false);
            Check(!(bool)Call(window, "IsAnnotationModeActive"), "Real annotation exit must still be reported");
        }

        private static void PendingPointGroupPreservesAnnotation()
        {
            var window = PalmWindow();
            Set(window, "isPalmEraserActive", false);
            Set(window, "_changingPalmMode", false);
            Set(window, "_palmGroupSavedMode", (InkCanvasEditingMode?)InkCanvasEditingMode.Ink);
            Check((bool)Call(window, "IsAnnotationModeActive"), "Waiting for the grouping window falsely reports annotation exit");
            Set(window, "_palmGroupSavedMode", null);
            Check(!(bool)Call(window, "IsAnnotationModeActive"), "Ending the group must not hide a real annotation exit");
        }

        private static void EraserSizeSelectionAppliesImmediately()
        {
            SettingsManager.Settings = new Settings();
            SettingsManager.Settings.Canvas.EraserShapeType = 1;
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            Set(window, "inkCanvas", new System.Windows.Controls.InkCanvas());
            Set(window, "isLoaded", true);
            window.eraserWidth = 64;

            var sizeSelector = new ComboBox { Name = "EraserSizeProbe" };
            for (int i = 0; i < 5; i++) sizeSelector.Items.Add(i);

            var eventWidths = new HashSet<double>();
            var savedIndices = new HashSet<int>();
            for (int i = 0; i < 5; i++)
            {
                sizeSelector.SelectedIndex = i;
                Call(window, "ComboBoxEraserSizeFloatingBar_SelectionChanged", sizeSelector, null);
                savedIndices.Add(SettingsManager.Settings.Canvas.EraserSize);
                eventWidths.Add(window.eraserWidth);
            }

            Check(savedIndices.Count == 5, $"Five eraser size choices saved only {savedIndices.Count} distinct index value(s)");
            Check(eventWidths.Count == 5,
                $"Five eraser size choices produced only {eventWidths.Count} actual hit-test width(s): {string.Join(", ", eventWidths)}");
        }

        private static void PptOpacityUpdateWaitsForDispatcher()
        {
            var previousSettings = SettingsManager.Settings;
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            typeof(Window).GetConstructor(Type.EmptyTypes).Invoke(window, Array.Empty<object>());
            Window toolbar = null;

            try
            {
                SettingsManager.Settings = new Settings();
                toolbar = (Window)Activator.CreateInstance(typeof(Ink_Canvas.Windows.FloatingToolbarWindow),
                    Members, null, new object[] { window }, null);
                Set(window, "_floatingToolbarWindow", toolbar);

                var manager = new PPTUIManager(window);
                var viewbox = (Viewbox)toolbar.FindName("ViewboxFloatingBar");
                Check(viewbox != null, "Floating toolbar viewbox was not initialized");

                // 调用来自工作线程，必须等 UI Dispatcher 真正写入后才完成。
                var queued = new ManualResetEventSlim();
                Task update = Task.Run(async () =>
                {
                    Task dispatcherUpdate = manager.SetFloatingBarOpacityAsync(0.37);
                    queued.Set();
                    await dispatcherUpdate;
                });
                Check(queued.Wait(TimeSpan.FromSeconds(2)), "Opacity update was not queued");
                var frame = new System.Windows.Threading.DispatcherFrame();
                window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                Check(update.Wait(TimeSpan.FromSeconds(2)), "Awaited opacity update did not complete");
                Check(Math.Abs(viewbox.Opacity - 0.37) < 0.001,
                    $"Expected opacity 0.37 after awaited update, got {viewbox.Opacity:F3}");
            }
            finally
            {
                toolbar?.Close();
                window.Close();
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void PptEndRequestDoesNotBlockCaller()
        {
            using var manager = new BlockingPptLinkManager();
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            Set(window, "_pptManager", manager);
            Set(window, "_pptEndSlideShowTaskLock", new object());

            var stopwatch = Stopwatch.StartNew();
            Call(window, "QueueEndSlideShow");
            stopwatch.Stop();

            Check(stopwatch.ElapsedMilliseconds < 500,
                $"QueueEndSlideShow blocked its caller for {stopwatch.ElapsedMilliseconds} ms");
            Check(manager.Started.Wait(TimeSpan.FromSeconds(2)),
                "The PPT end request never reached its worker");
            Check(manager.WorkerApartment == ApartmentState.STA,
                $"The PPT end request ran in {manager.WorkerApartment} instead of STA");

            var task = Field<Task<bool>>(window, "_pptEndSlideShowTask");
            manager.Release.Set();
            Check(task.Wait(TimeSpan.FromSeconds(2)) && task.Result,
                "The background PPT end request did not complete");
        }

        private sealed class BlockingPptLinkManager : IPPTLinkManager
        {
            public readonly ManualResetEventSlim Started = new ManualResetEventSlim();
            public readonly ManualResetEventSlim Release = new ManualResetEventSlim();
            public ApartmentState WorkerApartment { get; private set; }

            public event Action<object> SlideShowBegin { add { } remove { } }
            public event Action<object> SlideShowNextSlide { add { } remove { } }
            public event Action<object> SlideShowEnd { add { } remove { } }
            public event Action<object> PresentationOpen { add { } remove { } }
            public event Action<object> PresentationClose { add { } remove { } }
            public event Action<bool> PPTConnectionChanged { add { } remove { } }
            public event Action<bool> SlideShowStateChanged { add { } remove { } }

            public bool IsConnected => true;
            public bool IsInSlideShow => true;
            public bool IsSupportWPS { get; set; }
            public bool SkipAnimationsWhenNavigating { get; set; }
            public int SlidesCount => 1;
            public object PPTApplication => null;

            public void StartMonitoring() { }
            public void StopMonitoring(bool isShutdown = false) { }
            public void ReloadConnection() { }
            public bool TryStartSlideShow() => true;
            public bool TryEndSlideShow()
            {
                WorkerApartment = Thread.CurrentThread.GetApartmentState();
                Started.Set();
                return Release.Wait(TimeSpan.FromSeconds(5));
            }
            public bool TryNavigateToSlide(int slideNumber) => true;
            public bool TryNavigateNext() => true;
            public bool TryNavigatePrevious() => true;
            public int GetCurrentSlideNumber() => 1;
            public string GetPresentationName() => "Regression.pptx";
            public string GetPresentationPath() => @"C:\Presentations\Regression.pptx";
            public bool TryShowSlideNavigation() => true;
            public bool TryShowSlideNavigationState() => false;
            public object GetCurrentActivePresentation() => null;
            public List<PPTSlideThumbnail> ExportSlideThumbnails(
                int width,
                int height,
                IProgress<double> progress = null,
                CancellationToken cancellationToken = default) => new List<PPTSlideThumbnail>();

            public void Dispose()
            {
                Release.Set();
                Started.Dispose();
                Release.Dispose();
            }
        }

        private static void PptEndUsesManagedSnapshot()
        {
            var linkManager = new ComPPTLinkManager();
            try
            {
                var manager = Field<PPTManager>(linkManager, "_inner");
                Set(manager, "_cachedPresentationName", "Regression.pptx");
                Set(manager, "_cachedPresentationPath", @"C:\Presentations\Regression.pptx");
                Set(manager, "_cachedCurrentSlideNumber", 7);
                manager.GetType().GetProperty(nameof(PPTManager.SlidesCount), Members).SetValue(manager, 12);

                object payload = null;
                linkManager.SlideShowEnd += value => payload = value;
                Call(manager, "OnSlideShowEnd", (object)null);

                Check(manager.GetPresentationName() == "Regression.pptx",
                    "Cached presentation name was lost before slideshow-end cleanup");
                Check(manager.GetPresentationPath() == @"C:\Presentations\Regression.pptx",
                    "Cached presentation path was lost before slideshow-end cleanup");
                Check(payload is PPTState state &&
                      state.PresentationName == "Regression.pptx" &&
                      state.PresentationFullName == @"C:\Presentations\Regression.pptx" &&
                      state.SlideIndex == 7 && state.TotalSlides == 12,
                    "COM slideshow-end leaked a live Presentation instead of a managed snapshot");
            }
            finally
            {
                linkManager.Dispose();
            }
        }

        private static void TemporaryPalmModeDoesNotNotifyPlugin()
        {
            var window = PalmWindow();
            var events = new List<bool>();
            typeof(MainWindow).GetEvent("PluginPenModeChanged", Members).GetAddMethod(true).Invoke(window, new object[] { new Action<bool>(events.Add) });
            Set(window, "_lastPluginPenMode", (bool?)true);
            Call(window, "NotifyPluginPenModeChanged", InkCanvasEditingMode.None);
            Check(events.Count == 0, "Temporary palm mode publishes a false pen-mode exit to plugins");
            Set(window, "_changingPalmMode", false);
            Set(window, "isPalmEraserActive", false);
            Call(window, "NotifyPluginPenModeChanged", InkCanvasEditingMode.None);
            Check(events.Count == 1 && !events[0], "Real pen-mode exit must still notify plugins");
        }

        private static void ChickenSoupMigrationDoesNotAddMottosWhenCustomSchemeSelectedOrPresetsEmpty()
        {
            var previous = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings
                {
                    Appearance = new Appearance
                    {
                        ChickenSoupSource = 1,
                        EnabledPresetTipsSources = new List<string>()
                    }
                };

                bool changed = SettingsManager.MigrateChickenSoupSettings();
                Check(changed, "MigrateChickenSoupSettings should return true to persist migrated state");
                Check(SettingsManager.Settings.Appearance.EnabledPresetTipsSources.Count == 0,
                    "MigrateChickenSoupSettings must NOT force-add mottos when presets list is intentionally empty");
                Check(SettingsManager.Settings.Appearance.ChickenSoupSource == -1,
                    "MigrateChickenSoupSettings must mark legacy ChickenSoupSource as -1");
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        private static void ChickenSoupMigrationPreservesExistingSelectedPresets()
        {
            var previous = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings
                {
                    Appearance = new Appearance
                    {
                        ChickenSoupSource = 1,
                        EnabledPresetTipsSources = new List<string> { "hitokoto", "osu" }
                    }
                };

                bool changed = SettingsManager.MigrateChickenSoupSettings();
                Check(changed, "MigrateChickenSoupSettings should mark legacy source as -1");
                Check(SettingsManager.Settings.Appearance.EnabledPresetTipsSources.Count == 2,
                    "MigrateChickenSoupSettings must not change existing enabled presets count");
                Check(SettingsManager.Settings.Appearance.EnabledPresetTipsSources.Contains("hitokoto") &&
                      SettingsManager.Settings.Appearance.EnabledPresetTipsSources.Contains("osu") &&
                      !SettingsManager.Settings.Appearance.EnabledPresetTipsSources.Contains("mottos"),
                    "MigrateChickenSoupSettings must preserve chosen presets and not inject mottos");
                Check(SettingsManager.Settings.Appearance.ChickenSoupSource == -1,
                    "Legacy ChickenSoupSource must be normalized to -1");
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        private static void ChickenSoupMigrationMigratesLegacySourceToNewFormat()
        {
            var previous = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings
                {
                    Appearance = new Appearance
                    {
                        ChickenSoupSource = 3,
                        EnabledPresetTipsSources = null
                    }
                };

                bool changed = SettingsManager.MigrateChickenSoupSettings();
                Check(changed, "MigrateChickenSoupSettings should migrate legacy source");
                Check(SettingsManager.Settings.Appearance.EnabledPresetTipsSources != null &&
                      SettingsManager.Settings.Appearance.EnabledPresetTipsSources.Count == 1 &&
                      SettingsManager.Settings.Appearance.EnabledPresetTipsSources[0] == "hitokoto",
                    "MigrateChickenSoupSettings must migrate legacy ChickenSoupSource 3 to hitokoto");
                Check(SettingsManager.Settings.Appearance.ChickenSoupSource == -1,
                    "MigrateChickenSoupSettings must mark legacy ChickenSoupSource as -1");

                bool secondRun = SettingsManager.MigrateChickenSoupSettings();
                Check(!secondRun, "Subsequent migration runs should be no-ops");
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

        private static void HandyWindowChromeKeepsNativeAnimationStyles()
        {
            const int GWL_STYLE = -16;
            const int WS_SYSMENU = 0x00080000;
            const int WS_MINIMIZEBOX = 0x00020000;
            const int WS_CAPTION = 0x00C00000;

            var window = new Window();
            try
            {
                Ink_Canvas.Windows.HandyWindowChromeHelper.EnableTaskbarAnimation(window);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                Check(hwnd != IntPtr.Zero, "Handy window did not create an HWND");

                int style = GetWindowLong(hwnd, GWL_STYLE);
                Check((style & WS_CAPTION) != 0, "native caption style was removed");
                Check((style & WS_MINIMIZEBOX) != 0, "native minimize style was removed");
                Check((style & WS_SYSMENU) == 0,
                    "native system-menu style must be stripped to avoid duplicate caption buttons");
            }
            finally
            {
                window.Close();
            }
        }

        private static void HandyChromeWindowDefaults()
        {
            var window = new ChromeDefaultsWindow();
            window.InitializeChromeForTest(new Settings());

            Check(window.ShowNonClientArea,
                "HandyChromeWindow defaults must keep the custom title bar enabled");
            Check(Math.Abs(window.NonClientAreaHeight - 48.0) < 0.01,
                $"HandyChromeWindow default title bar height was {window.NonClientAreaHeight}");
            Check(Math.Abs(window.TitleMargin.Left - 10.0) < 0.01,
                $"HandyChromeWindow default title margin was {window.TitleMargin}");
            Check(window.UseLayoutRounding && window.SnapsToDevicePixels,
                "HandyChromeWindow defaults must keep DPI pixel snapping enabled");
            Check(window.Style != null &&
                  ReferenceEquals(window.Style, window.TryFindResource("WindowWin10")),
                "HandyChromeWindow did not apply the shared WindowWin10 title bar style");
            Check(window.HasChromeAppearance && window.HasChromeBackdrop &&
                  window.ChromeBackdropName == "None" && !window.ChromeBackdropActive,
                "HandyChromeWindow shared appearance state was not initialized");
        }

        private sealed class ChromeDefaultsWindow : HandyChromeWindow
        {
            public ChromeDefaultsWindow()
            {
                Resources.MergedDictionaries.Add(new HandyControl.Themes.Theme());
            }

            public void InitializeChromeForTest(Settings settings)
            {
                InitializeChromeForTest(settings, "None");
            }

            public void InitializeChromeForTest(Settings settings, string backdropName)
            {
                ApplyChromeAppearance(settings, backdropName);
            }

            public void RefreshBackdropForTest(double? opacity = null) =>
                RefreshChromeBackdrop(opacity);
        }

        private static void HandyChromeSurfaceCoverage()
        {
            var settings = SettingsManager.Settings;
            string previousBackdrop = settings.Appearance.WindowBackdrop;
            int previousTheme = settings.Appearance.Theme;
            bool previousSurfaceDark = HandyChromeSurfaceResources.CurrentIsDark;
            bool previousSurfaceTranslucent = HandyChromeSurfaceResources.CurrentTranslucent;
            var windows = new List<Window>();

            T Track<T>(T window) where T : Window
            {
                windows.Add(window);
                return window;
            }

            try
            {
                settings.Appearance.WindowBackdrop = "Acrylic10";
                settings.Appearance.Theme = 0;

                var names = Track(new NamesInputWindow());
                AssertChromeSurface(names, "NamesInputWindow");
                CheckEffectPreservingBrush(
                    ((Grid)names.FindName("MainContentSurface")).Background,
                    "NamesInputWindow content surface");
                CheckEffectPreservingBrush(
                    ((TextBox)names.FindName("TextBoxNames")).Background,
                    "NamesInputWindow text surface");

                var history = Track(new RollCallHistoryWindow());
                AssertChromeSurface(history, "RollCallHistoryWindow");
                CheckEffectPreservingBrush(
                    ((Grid)history.FindName("MainContentSurface")).Background,
                    "RollCallHistoryWindow content surface");
                CheckEffectPreservingBrush(
                    ((TextBox)history.FindName("TextBoxHistory")).Background,
                    "RollCallHistoryWindow text surface");

                var guide = Track(new OperatingGuideWindow());
                AssertChromeSurface(guide, "OperatingGuideWindow");
                CheckEffectPreservingBrush(
                    ((Grid)guide.FindName("ContentSurface")).Background,
                    "OperatingGuideWindow content surface");

                var booth = Track(new Ink_Canvas.Controls.Booth.BoothExportWindow(
                    Array.Empty<Ink_Canvas.Models.CapturedImage>()));
                AssertChromeSurface(booth, "BoothExportWindow");
                CheckEffectPreservingBrush(
                    ((Border)booth.FindName("PhotoListSurface")).Background,
                    "BoothExportWindow photo list surface");
                CheckEffectPreservingBrush(
                    ((TextBox)booth.FindName("FolderTextBox")).Background,
                    "BoothExportWindow folder text surface");

                var feedback = Track(new Ink_Canvas.Windows.FeedbackPages.FeedbackWindow());
                AssertChromeSurface(feedback, "FeedbackWindow");
                foreach (var page in new FrameworkElement[]
                         {
                             new Ink_Canvas.Windows.FeedbackPages.FeedbackPage1(),
                             new Ink_Canvas.Windows.FeedbackPages.FeedbackPage2(),
                             new Ink_Canvas.Windows.FeedbackPages.FeedbackPage3()
                         })
                {
                    CheckResolvedTranslucentResource(
                        page,
                        "RegionBrush",
                        $"FeedbackPage {page.GetType().Name} surface");
                    CheckResolvedTranslucentResource(
                        page,
                        "SecondaryRegionBrush",
                        $"FeedbackPage {page.GetType().Name} secondary surface");
                }

                var privacy = Track(new PrivacyAgreementWindow());
                AssertChromeSurface(privacy, "PrivacyAgreementWindow");
                var strokeFile = Track(new StrokeFileOpenWindow("sample.icstk"));
                AssertChromeSurface(strokeFile, "StrokeFileOpenWindow");
                var crash = Track(new CrashWindow());
                AssertChromeSurface(crash, "CrashWindow");
                var announcement = Track(new AnnouncementCenterWindow());
                AssertChromeSurface(announcement, "AnnouncementCenterWindow");
                var timer = Track(new NewStyleTimerWindow());
                AssertChromeSurface(timer, "NewStyleTimerWindow");
                var rollCall = Track(new NewStyleRollCallWindow(settings));
                AssertChromeSurface(rollCall, "NewStyleRollCallWindow");
                var preset = Track(new OobePresetWindow());
                AssertChromeSurface(preset, "OobePresetWindow");
                var rosterPrompt = Track(new RosterNamePromptWindow("Title", "Prompt", "Default"));
                AssertChromeSurface(rosterPrompt, "RosterNamePromptWindow");
                var messageBox = Track(new AppMessageBoxWindow(
                    null,
                    "Message",
                    "Title",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information,
                    MessageBoxResult.OK));
                AssertChromeSurface(messageBox, "AppMessageBoxWindow");

                var appResources = Application.Current.Resources;
                bool hadIconForeground = appResources.Contains("IconForeground");
                bool hadFloatingBarAccent = appResources.Contains("FloatingBarAccentBrush");
                object oldIconForeground = hadIconForeground ? appResources["IconForeground"] : null;
                object oldFloatingBarAccent = hadFloatingBarAccent
                    ? appResources["FloatingBarAccentBrush"]
                    : null;
                try
                {
                    appResources["IconForeground"] = Brushes.White;
                    appResources["FloatingBarAccentBrush"] = Brushes.RoyalBlue;

                    var miniWhiteboard = Track(new MiniWhiteboardWindow());
                    typeof(MiniWhiteboardWindow)
                        .GetMethod("ApplyWindowBackdrop", Members)
                        ?.Invoke(miniWhiteboard, null);
                    CheckEffectPreservingBrush(
                        miniWhiteboard.Background,
                        "MiniWhiteboardWindow window background");
                    CheckEffectPreservingBrush(
                        ((Grid)miniWhiteboard.FindName("RootGrid")).Background,
                        "MiniWhiteboardWindow root surface");
                    CheckEffectPreservingBrush(
                        ((System.Windows.Controls.InkCanvas)
                            miniWhiteboard.FindName("MiniInkCanvas")).Background,
                        "MiniWhiteboardWindow ink surface");
                }
                finally
                {
                    if (hadIconForeground) appResources["IconForeground"] = oldIconForeground;
                    else appResources.Remove("IconForeground");
                    if (hadFloatingBarAccent) appResources["FloatingBarAccentBrush"] = oldFloatingBarAccent;
                    else appResources.Remove("FloatingBarAccentBrush");
                }
            }
            finally
            {
                foreach (var window in windows)
                {
                    try { window.Close(); } catch { }
                }
                settings.Appearance.WindowBackdrop = previousBackdrop;
                settings.Appearance.Theme = previousTheme;
                HandyChromeSurfaceResources.ReapplyAll(
                    previousSurfaceDark,
                    previousSurfaceTranslucent);
            }
        }

        private static void WindowBackdropOpacityBehavior()
        {
            var defaults = new Settings();
            Check(Math.Abs(defaults.Appearance.WindowBackdropOpacity - 0.8) < 0.0001,
                "Window backdrop opacity default was not 0.8");

            defaults.Appearance.WindowBackdropOpacity = 0.35;
            string json = JsonConvert.SerializeObject(defaults);
            var raw = ParseRawSettings(json);
            double? savedOpacity = raw["appearance"]?["windowBackdropOpacity"]?.Value<double>();
            Check(savedOpacity.HasValue && Math.Abs(savedOpacity.Value - 0.35) < 0.0001,
                "Window backdrop opacity was not saved under windowBackdropOpacity");
            var restored = JsonConvert.DeserializeObject<Settings>(json);
            Check(restored != null &&
                  Math.Abs(restored.Appearance.WindowBackdropOpacity - 0.35) < 0.0001,
                "Window backdrop opacity did not round-trip through settings JSON");

            Check(Math.Abs(WindowBackdropHelper.NormalizeBackdropOpacity(double.NaN) - 0.8) < 0.0001,
                "Non-finite window backdrop opacity did not fall back to the default");
            Check(WindowBackdropHelper.NormalizeBackdropOpacity(-1) == 0 &&
                  WindowBackdropHelper.NormalizeBackdropOpacity(2) == 1,
                "Window backdrop opacity was not clamped to the 0..1 range");

            var lightTint = WindowBackdropHelper.GetLegacyAcrylicTint(false, 0.8);
            Check(lightTint.R == 0xFF && lightTint.G == 0xFF && lightTint.B == 0xFF,
                "Light legacy acrylic tint must be pure white instead of neutral gray");
            Check(Math.Abs(lightTint.A - 0xCC) <= 1,
                $"Light legacy acrylic alpha was {lightTint.A}, expected about 204");
            var legacyHalfTint = WindowBackdropHelper.GetLegacyAcrylicTint(false, 0.5);
            Check(Math.Abs(legacyHalfTint.A - 0x80) <= 1,
                $"50% legacy acrylic alpha was {legacyHalfTint.A}, expected about 128");
            Check(WindowBackdropHelper.GetLegacyAcrylicTint(false, 0).A >= 1,
                "Legacy acrylic must keep a non-zero alpha at 0% opacity");
            var darkTint = WindowBackdropHelper.GetLegacyAcrylicTint(true, 0.8);
            Check(darkTint.R == 0x1C && darkTint.G == 0x1C && darkTint.B == 0x1C &&
                  Math.Abs(darkTint.A - 0xCC) <= 1,
                "Dark legacy acrylic tint did not use the 80% standard alpha");

            var nativeBrush = WindowBackdropHelper.GetBackdropSurfaceBrush(
                null,
                "Mica",
                false,
                0.25,
                new WindowBackdropHelper.WindowBackdropResult(true, false)) as SolidColorBrush;
            Check(nativeBrush != null &&
                  nativeBrush.Color.R == 0xFF &&
                  nativeBrush.Color.G == 0xFF &&
                  nativeBrush.Color.B == 0xFF &&
                  Math.Abs(nativeBrush.Color.A - 64) <= 1,
                "Native backdrop tint brush did not follow the configured light opacity");

            var legacyBrush = WindowBackdropHelper.GetBackdropSurfaceBrush(
                null,
                "Acrylic10",
                false,
                0.5,
                new WindowBackdropHelper.WindowBackdropResult(true, true));
            Check(legacyBrush is SolidColorBrush legacySolid && legacySolid.Color.A == 0,
                "Legacy AccentPolicy acrylic should tint through GradientColor instead of a WPF overlay");

            var blurBrush = WindowBackdropHelper.GetBackdropSurfaceBrush(
                null,
                "Blur",
                false,
                0.25,
                new WindowBackdropHelper.WindowBackdropResult(true, true)) as SolidColorBrush;
            Check(blurBrush != null &&
                  blurBrush.Color.R == 0xFF &&
                  Math.Abs(blurBrush.Color.A - 64) <= 1,
                "Legacy blur tint brush did not follow the configured light opacity");

            var previousSettings = SettingsManager.Settings;
            bool previousSurfaceDark = HandyChromeSurfaceResources.CurrentIsDark;
            bool previousSurfaceTranslucent = HandyChromeSurfaceResources.CurrentTranslucent;
            ChromeDefaultsWindow window = null;
            try
            {
                var settings = new Settings();
                settings.Appearance.Theme = 0;
                settings.Appearance.WindowBackdrop = "Blur";
                settings.Appearance.WindowBackdropOpacity = 0.25;
                SettingsManager.Settings = settings;

                window = new ChromeDefaultsWindow();
                window.InitializeChromeForTest(settings, "Blur");
                Check(window.ChromeBackdropActive,
                    "Opacity test window did not activate the blur backdrop");
                var initialBrush = window.Background as SolidColorBrush;
                Check(initialBrush != null &&
                      initialBrush.Color.R == 0xFF &&
                      Math.Abs(initialBrush.Color.A - 64) <= 1,
                    "Window background did not use the initial 25% light tint");
                Check(window.NonClientAreaBackground is SolidColorBrush titleBrush &&
                      titleBrush.Color.A == 0,
                    "Active backdrop title bar must stay transparent to avoid double tinting");

                settings.Appearance.WindowBackdropOpacity = 0.75;
                window.RefreshBackdropForTest();
                var updatedBrush = window.Background as SolidColorBrush;
                Check(updatedBrush != null &&
                      updatedBrush.Color.R == 0xFF &&
                      Math.Abs(updatedBrush.Color.A - 191) <= 1,
                    "Refreshing window backdrop opacity did not update the active tint");
            }
            finally
            {
                try { window?.Close(); } catch { }
                SettingsManager.Settings = previousSettings;
                if (previousSettings != null) HandyThemeHelper.Apply(previousSettings);
                HandyChromeSurfaceResources.ReapplyAll(
                    previousSurfaceDark,
                    previousSurfaceTranslucent);
            }
        }

        private static void AssertChromeSurface(HandyChromeWindow window, string label)
        {
            window.ApplyTemplate();
            CheckEffectPreservingBrush(window.Background, $"{label} window background");
            CheckResolvedTranslucentResource(window, "RegionBrush", $"{label} RegionBrush");
            CheckResolvedTranslucentResource(
                window,
                "SecondaryRegionBrush",
                $"{label} SecondaryRegionBrush");
            Check(window.ChromeBackdropActive,
                $"{label} did not activate the configured Acrylic10 backdrop");
        }

        private static void CheckResolvedTranslucentResource(
            FrameworkElement scope,
            string key,
            string label)
        {
            var value = scope.TryFindResource(key);
            Check(value is Brush,
                $"{label} did not resolve a brush from window resources");
            CheckEffectPreservingBrush(value, label);
        }

        private static void CheckEffectPreservingBrush(object value, string label)
        {
            if (value == null) return;
            if (value is not Brush brush)
                throw new InvalidOperationException($"{label} is not a Brush: {value.GetType().Name}");
            if (brush.Opacity < 0.999) return;
            if (brush is SolidColorBrush solid && solid.Color.A < 255) return;
            if (brush is GradientBrush gradient &&
                gradient.GradientStops.Any(stop => stop.Color.A < 255))
            {
                return;
            }

            throw new InvalidOperationException(
                $"{label} is opaque and hides the window backdrop: {brush}");
        }

        private static void InstallationPathGuardRejectsTransferFolders()
        {
            Check(InstallationPathGuard.FindKnownTransferSegment(
                    @"C:\Users\A\Documents\TencentFiles\123\FileRecv") != null,
                "TencentFiles/FileRecv path was not detected");
            Check(InstallationPathGuard.FindKnownTransferSegment(
                    @"C:\Users\A\Documents\WeChat Files\wxid\FileStorage") != null,
                "WeChat Files path was not detected");
            Check(InstallationPathGuard.FindKnownTransferSegment(
                    @"C:\Users\A\Documents\xwechat_files\wxid\msg\file") != null,
                "xwechat_files path was not detected");
            Check(InstallationPathGuard.FindKnownTransferSegment(
                    @"C:\Users\A\Desktop\InkCanvasForClass") == null,
                "Desktop path was incorrectly rejected");
            Check(InstallationPathGuard.FindKnownTransferSegment(
                    @"C:\Users\A\Documents\TencentFilesBackup") == null,
                "partial segment match was incorrectly rejected");

            string acknowledgementFile = Path.Combine(Path.GetTempPath(),
                $"icc-path-ack-{Guid.NewGuid():N}.txt");
            try
            {
                const string riskyPath =
                    @"C:\Users\A\Documents\TencentFiles\123\FileRecv\ICC";
                Check(!InstallationPathAcknowledgementStore.IsAcknowledged(
                        riskyPath, acknowledgementFile),
                    "path was acknowledged before the user confirmed it");
                InstallationPathAcknowledgementStore.Acknowledge(
                    riskyPath, acknowledgementFile);
                Check(InstallationPathAcknowledgementStore.IsAcknowledged(
                        riskyPath, acknowledgementFile),
                    "confirmed path acknowledgement was not persisted");
                Check(InstallationPathAcknowledgementStore.IsAcknowledged(
                        riskyPath.ToUpperInvariant(), acknowledgementFile),
                    "path acknowledgement should be case-insensitive");
            }
            finally
            {
                try { File.Delete(acknowledgementFile); } catch { }
            }
        }

        private sealed class NullBoardToolbarHost : IBoardToolbarHost
        {
            public Dictionary<string, FrameworkElement> Views { get; } = new();
            public MainWindow Window => null;

            public void RegisterView(string id, FrameworkElement view) => Views[id] = view;
            public FrameworkElement FindView(string id)
                => Views.TryGetValue(id, out var view) ? view : null;
            public void SwitchToPreviousPage() { }
            public void SwitchToNextPage() { }
            public void AddWhiteboardPage() { }
            public void DeleteWhiteboardPage() { }
            public void ToggleGesture() { }
            public void ChangeBackgroundColor() { }
            public void SelectTool() { }
            public void SelectRoaming() { }
            public void SelectPen() { }
            public void SelectEraser() { }
            public void SelectStrokeEraser() { }
            public void SelectShape() { }
            public void InsertImage() { }
            public void Undo() { }
            public void Redo() { }
            public void ToggleInkFreeze() { }
            public void OpenTools() { }
            public void ExitWhiteboard() { }
            public bool CanUndo => false;
            public bool CanRedo => false;
            public bool CanSwitchToPreviousPage => false;
            public bool CanSwitchToNextPage => false;
            public bool CanAddNewPage => false;
            public bool CanDeletePage => false;
            public string CurrentPageInfo => string.Empty;
            public void UpdatePageInfo() { }
        }

        private sealed class NullToolbarHost : IToolbarHost
        {
            public MainWindow Window => null;
            public void RegisterView(string id, FrameworkElement view) { }
            public FrameworkElement FindView(string id) => null;
        }
    }
}
