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
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.SettingsHost;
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
            var app = new Application();
            app.Resources.MergedDictionaries.Add(new HandyControl.Themes.ThemeResources());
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
            string testRoot = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
            App.RootPath = testRoot;
            SettingsManager.Settings = new Settings();
            if (UInk.UInkReaderTests.IsRequested(args)) return UInk.UInkReaderTests.Dispatch(args);
            int failed = 0;
            var tests = new Action[] { TouchCalibrationTests.RunAll, PageConstruction, PointRouteSaves, AreaRouteSaves, FailedSaveRetainsDraft,
                SpringSolverTests.RunAll, InkeysMotionMathTests.RunAll, PopupCurveTests.RunAll, PopupTimingTests.RunAll,
                PalmGroupInputTests.RunAll, CalibrationPreviewSuppressesRemainingFingers, CalibrationPreviewOwnsTouchInput,
                TemporaryPalmModePreservesAnnotation, PendingPointGroupPreservesAnnotation, TemporaryPalmModeDoesNotNotifyPlugin,
                EraserSizeSelectionAppliesImmediately, PptEndUsesManagedSnapshot, PptEndRequestDoesNotBlockCaller,
                AutoStartMigrationPreservesOtherSettings, AutoStartMigrationKeepsExplicitValues,
                AutoStartMigrationRetriesAfterWriteFailure, AutoStartMigrationPreservesInvalidConfig,
                AutoStartMigrationCreatesMissingConfig, AutoStartMigrationReadsCurrentConfig,
                AutoStartMigrationHandlesMissingStartup, BoardRoamingTests.RunAll, CanvasGestureTests.RunAll,
                ChickenSoupMigrationDoesNotAddMottosWhenCustomSchemeSelectedOrPresetsEmpty,
                ChickenSoupMigrationPreservesExistingSelectedPresets,
                ChickenSoupMigrationMigratesLegacySourceToNewFormat,
                HandyWindowChromeKeepsNativeAnimationStyles, InstallationPathGuardRejectsTransferFolders,
                InkResourceCacheTests.RunAll, FloatingBarEdgeFlip, StrokeFileOpenTests.RunAll };
            if (Array.IndexOf(args, "--toolbar-edge-only") >= 0) tests = new Action[] { InkeysMotionMathTests.RunAll, FloatingBarEdgeFlip };
            if (Array.IndexOf(args, "--motion-only") >= 0) tests = new Action[] { SpringSolverTests.RunAll, InkeysMotionMathTests.RunAll, PopupCurveTests.RunAll, PopupTimingTests.RunAll };
            if (Array.IndexOf(args, "--stroke-file-only") >= 0) tests = new Action[] { StrokeFileOpenTests.RunAll };
            if (Array.IndexOf(args, "--pages-only") >= 0) tests = new Action[] { PageConstruction, SettingsWindowNavigationState };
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
            if (Array.IndexOf(args, "--palm-only") >= 0) tests = new Action[] { PalmGroupInputTests.RunAll };
            if (Array.IndexOf(args, "--ppt-only") >= 0) tests = new Action[] { PptEndUsesManagedSnapshot, PptEndRequestDoesNotBlockCaller };
            if (Array.IndexOf(args, "--roaming-only") >= 0) tests = new Action[] { BoardRoamingTests.RunAll };
            if (Array.IndexOf(args, "--roaming-benchmark") >= 0) tests = new Action[] { BoardRoamingTests.Benchmark };
            if (Array.IndexOf(args, "--gesture-only") >= 0) tests = new Action[] { CanvasGestureTests.RunAll };
            if (Array.IndexOf(args, "--cache-only") >= 0) tests = new Action[] { InkResourceCacheTests.RunAll };
            if (Array.IndexOf(args, "--window-chrome-only") >= 0)
                tests = new Action[] { HandyWindowChromeKeepsNativeAnimationStyles };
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
            DeleteDirectoryWithRetry(testRoot);
            Console.WriteLine($"Calibration UI: {failed} failures");
            return failed == 0 ? 0 : 1;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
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
            Window toolbar = null;
            try
            {
                SettingsManager.Settings = new Settings();
                var appearance = SettingsManager.Settings.Appearance;
                Check(!appearance.AutoFlipBackWhenSpaceSufficient,
                    "AutoFlipBackWhenSpaceSufficient must default to false");
                appearance.DisableToolbarAnimation = true;
                SettingsManager.Settings.Advanced.IsEnableAvoidFullScreenHelper = true;
                toolbar = (Window)Activator.CreateInstance(typeof(Ink_Canvas.Windows.FloatingToolbarWindow),
                    Members, null, new object[] { window }, null);
                Set(window, "_floatingToolbarWindow", toolbar);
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
                    bar.Margin = vertical ? new Thickness(100, start, -2000, -200) : new Thickness(start, 100, -2000, -200);
                    Set(window, "_floatingBarCenterLineTarget", screen / 2);
                    Set(window, "_floatingBarCenterTopTarget", 600d);
                    Set(window, "_floatingBarCenteredMode", false);
                    void CheckEdge(string stage, double expectedHead)
                    {
                        Check((root.Children.IndexOf(head) == 0) == preferEnd, $"{position}/{stage}: flipped outward");
                        double actual = (double)Call(window, vertical ? "GetCurrentFloatingBarHeadTop" : "GetCurrentFloatingBarHeadLeft");
                        Check(Math.Abs(actual - expectedHead) < 0.01, $"{position}/{stage}: handle {expectedHead} -> {actual}");
                    }

                    var button = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left);
                    Call(window, "SymbolIconEmoji_MouseDown", null, button);
                    Set(window, "downPos", new Point(-10000, -10000)); // drag, not a click
                    Call(window, "SymbolIconEmoji_MouseMove", null, new MouseEventArgs(Mouse.PrimaryDevice, 0));
                    CheckEdge("move", edge);
                    Call(window, "SymbolIconEmoji_MouseUp", null, button);
                    CheckEdge("release outside snap target", edge);
                    Call(window, "PlaceFloatingBarAfterHeadToggle", edge, false);
                    CheckEdge("collapse", edge);
                    Call(window, "PlaceFloatingBarAfterHeadToggle", edge, true);
                    CheckEdge("expand", edge);
                    double threshold = preferEnd ? 155 : screen - 205;
                    Call(window, "PlaceFloatingBarAfterHeadToggle", threshold, true);
                    CheckEdge("hysteresis", threshold);

                    // 默认关闭「空间充足时自动翻回」：移到空间充足的屏幕中央仍保持当前翻转方向
                    Call(window, "PlaceFloatingBarAfterHeadToggle", screen / 2, true);
                    CheckEdge("stay flipped when flip-back disabled", screen / 2);

                    // 移到另一侧边缘空间不足时，依然会自动翻回（因为当前侧空间不足）
                    Call(window, "PlaceFloatingBarAfterHeadToggle", oppositeEdge, true);
                    Check((root.Children.IndexOf(head) != 0) == preferEnd, $"{position}: did not flip when opposite edge lacked space");

                    // 重新翻出后开启「空间充足时自动翻回」：阈值内滞回保持，移回中央后自动翻回预设方向
                    Call(window, "PlaceFloatingBarAfterHeadToggle", edge, true);
                    CheckEdge("re-flipped at edge", edge);
                    appearance.AutoFlipBackWhenSpaceSufficient = true;
                    Call(window, "PlaceFloatingBarAfterHeadToggle", threshold, true);
                    CheckEdge("flip-back hysteresis", threshold);
                    Call(window, "PlaceFloatingBarAfterHeadToggle", screen / 2, true);
                    Check((root.Children.IndexOf(head) != 0) == preferEnd, $"{position}: did not return to preferred side when flip-back enabled");

                    appearance.AutoFlipWhenSpaceInsufficient = false;
                    Call(window, "PlaceFloatingBarAfterHeadToggle", edge, true);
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
                var viewport = (UIElement)toolbar.Content;
                double screenWidth = (double)Call(window, "GetFloatingBarScreenWidth", true);
                double anchor = screenWidth - 60;
                Call(window, "PlaceFloatingBarAfterHeadToggle", anchor, true);
                foreach (double width in new[] { 270d, 80d })
                {
                    segment.Width = width;
                    Call(window, "OnFloatingBarExtentFrame");
                    bar.UpdateLayout();
                    double actual = head.TranslatePoint(new Point(), viewport).X;
                    Check(Math.Abs(actual - anchor) < 1, $"frame {width}: expected handle {anchor:F2}, got {actual:F2}");
                    Call(window, "OnFloatingBarExtentSettled");
                    Check(Math.Abs(head.TranslatePoint(new Point(), viewport).X - anchor) < 1,
                        "size change moved the handle when committing the final margin");
                }

                Set(window, "_floatingBarCenterLineTarget", screenWidth / 2);
                Set(window, "_floatingBarCenterTopTarget", 600d);
                segment.Width = screenWidth - 100;
                Call(window, "PlaceFloatingBarAfterHeadToggle", anchor, true);
                bar.Margin = new Thickness(bar.Margin.Left, 600, 0, 0);
                Call(window, "TrySnapFloatingBarToCenteredPosition");
                Check(root.Children.IndexOf(head) != 0 && !Field<bool>(window, "_floatingBarCenteredMode"),
                    "a wide ribbon near the bottom must not snap away from the edge");

                segment.Width = 150;
                Call(window, "PlaceFloatingBarAfterHeadToggle", screenWidth / 2 - 100, true);
                Call(window, "TrySnapFloatingBarToCenteredPosition");
                bar.UpdateLayout();
                Check(root.Children.IndexOf(head) == 0 && Field<bool>(window, "_floatingBarCenteredMode") &&
                    Math.Abs(bar.Margin.Left + bar.ActualWidth / 2 - screenWidth / 2) < 1,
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

        private static void PageConstruction()
        {
            _ = new TouchCalibrationPage();
            _ = new PalmEraserPage();
            _ = new PalmEraserAdvancedPage();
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
            var page = new TouchCalibrationPage();
            Set(page, "_host", new Window());
            Field<TextBox>(page, "OutlineWidth").Text = "100";
            Field<TextBox>(page, "OutlineHeight").Text = "80";
            Field<Button>(page, "SimulateButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var save = SaveButton(page);
            Check(save.Visibility == Visibility.Visible && save.IsEnabled, "The position-only calibration route has no usable save button");
            Field<ComboBox>(page, "GroupCount").SelectedIndex = 2;
            Field<Slider>(page, "GroupWindow").Value = 300;
            Field<Slider>(page, "GroupTolerance").Value = 1.5;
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
        }

        private static void AreaRouteSaves()
        {
            var page = new TouchCalibrationPage();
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

        private static void FailedSaveRetainsDraft()
        {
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
                Check((style & WS_SYSMENU) != 0, "native system-menu style was removed");
            }
            finally
            {
                window.Close();
            }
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
    }
}
