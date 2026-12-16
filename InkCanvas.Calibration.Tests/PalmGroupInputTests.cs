using System;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Ink_Canvas;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.PalmEraserPreview;

namespace InkCanvas.Calibration.Tests
{
    internal static class PalmGroupInputTests
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static FieldInfo Field(string name) => typeof(MainWindow).GetField(name, Members);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Members).Invoke(target, args);
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private sealed class Contact : TouchDevice
        {
            public Point Position { get; set; }
            public Contact(int id, double x, double y) : base(id) => Position = new Point(x, y);
            public override TouchPoint GetTouchPoint(IInputElement relativeTo) =>
                new TouchPoint(this, Position, new Rect(Position, new Size(1, 1)), TouchAction.Move);
            public override TouchPointCollection GetIntermediateTouchPoints(IInputElement relativeTo) =>
                new TouchPointCollection { GetTouchPoint(relativeTo) };
        }

        public static void RunAll()
        {
            CheckPalmSession(false);
            CheckPalmSession(true);
            CheckPreviewMatchesSharedPalmSizePolicy();
            CheckCalibrationSourceSwitchKeepsAreaThresholdAligned();
            CheckRawSizeOverrideModes();
            CheckPalmAllowedInMultiTouchWriting();
        }

        private static void CheckCalibrationSourceSwitchKeepsAreaThresholdAligned()
        {
            const double dpiScale = 2.5;
            const double wpfPalmDip2 = 126233.80930306776;
            const double wpfFingerDip2 = 12.623380930306777;
            const double rawPalmDip2 = 14288.592629055609;
            const double rawFingerDip2 = 1.4288591793074943;
            double factor = dpiScale * dpiScale;
            double wpfPalm = wpfPalmDip2 * factor;
            double wpfFinger = wpfFingerDip2 * factor;
            double rawPalm = rawPalmDip2 * factor;
            double rawFinger = rawFingerDip2 * factor;
            double wpfMedian = (wpfPalm + wpfFinger) / 2;
            double rawMedian = (rawPalm + rawFinger) / 2;

            var page = new EraserPreviewPage();
            page.Setup(
                dpiScale, dpiScale, 0, 0,
                wpfPalm, wpfFinger, rawPalm, rawFinger,
                0.5, 0.5, 3840, 2160);
            var engine = page.Engine;
            var slider = page.FindName("AreaThresholdSlider") as Slider;
            Check(slider != null, "Area threshold slider was not created");
            CheckNear(rawMedian, 44656.3171507341, 0.01,
                "Regression fixture did not reproduce the reported Raw median");

            Check(engine.CalibrationSource == ContactSource.RawHid,
                "Auto calibration did not start with the higher-priority Raw source");
            CheckNear(engine.AutoThresholdAreaPx2, rawMedian, 0.01,
                "Raw auto median did not use Raw calibration");
            CheckNear(engine.AreaThresholdPx2, rawMedian, 0.01,
                "Area threshold retained the WPF value after Raw calibration was loaded");
            CheckNear(slider.Value, rawMedian, 0.01,
                "Threshold slider retained the WPF value after Raw calibration was loaded");
            CheckNear(slider.Maximum, rawPalm, 0.01,
                "Threshold slider range retained the WPF palm area");

            engine.Submit(ContactSource.Wpf, 1, new Rect(0, 0, 100, 100), true, "");
            Check(engine.CalibrationSource == ContactSource.Wpf,
                "A WPF sample did not switch calibration to WPF");
            CheckNear(engine.AreaThresholdPx2, wpfMedian, 0.01,
                "Untouched threshold did not follow the active WPF calibration");
            CheckNear(slider.Value, wpfMedian, 0.01,
                "Untouched slider did not follow the active WPF calibration");
            CheckNear(slider.Maximum, wpfPalm, 0.01,
                "Threshold slider range did not switch to WPF");

            engine.Submit(ContactSource.RawHid, 2, new Rect(0, 0, 100, 100), true, "");
            Check(engine.CalibrationSource == ContactSource.RawHid,
                "A Raw sample did not switch calibration back to Raw");
            CheckNear(engine.AreaThresholdPx2, rawMedian, 0.01,
                "Auto threshold did not return to the Raw median");
            CheckNear(slider.Value, rawMedian, 0.01,
                "Slider did not return to the Raw median");
            CheckNear(slider.Maximum, rawPalm, 0.01,
                "Slider range did not return to Raw");

            const double customRatio = 0.8;
            slider.Value = rawFinger + (rawPalm - rawFinger) * customRatio;
            CheckNear(engine.AreaThresholdRatio, customRatio, 0.000001,
                "Custom threshold ratio was not recorded");

            engine.SetMode(SourceMode.SoftwareWpf);
            double expectedWpfCustom = wpfFinger + (wpfPalm - wpfFinger) * customRatio;
            CheckNear(engine.AreaThresholdPx2, expectedWpfCustom, 0.01,
                "Custom threshold did not map onto the WPF area range");
            CheckNear(slider.Value, expectedWpfCustom, 0.01,
                "Custom slider value did not map onto the WPF area range");
            CheckNear(engine.AreaThresholdRatio, customRatio, 0.000001,
                "WPF switch changed the custom threshold ratio");

            engine.SetMode(SourceMode.RawHid);
            double expectedRawCustom = rawFinger + (rawPalm - rawFinger) * customRatio;
            CheckNear(engine.AreaThresholdPx2, expectedRawCustom, 0.01,
                "Custom threshold did not map back onto the Raw area range");
            CheckNear(engine.AreaThresholdRatio, customRatio, 0.000001,
                "Raw switch changed the custom threshold ratio");

            var restored = new EraserPreviewPage();
            restored.Setup(
                dpiScale, dpiScale, 0, 0,
                wpfPalm, wpfFinger, rawPalm, rawFinger,
                0.5, 0.5, 3840, 2160);
            const double savedRatio = 0.7;
            restored.ApplySettings(new CalibrationResult
            {
                ThresholdAreaPx2 = restored.Engine.MapAreaThresholdRatio(savedRatio)
            });
            restored.Engine.SetMode(SourceMode.SoftwareWpf);
            CheckNear(restored.Engine.AreaThresholdRatio, savedRatio, 0.000001,
                "Saved threshold ratio was not preserved across a source switch");
            var restoredSlider = restored.FindName("AreaThresholdSlider") as Slider;
            Check(restoredSlider != null, "Restored area threshold slider was not created");
            CheckNear(restoredSlider.Value, wpfFinger + (wpfPalm - wpfFinger) * savedRatio, 0.01,
                "Saved threshold ratio did not map to the active WPF range");

            var wpfOnly = new EraserPreviewPage();
            wpfOnly.Setup(
                dpiScale, dpiScale, 0, 0,
                wpfPalm, wpfFinger, 0, 0,
                0.5, 0.5, 3840, 2160);
            Check(wpfOnly.Engine.CalibrationSource == ContactSource.Wpf,
                "WPF-only calibration did not select WPF");
            CheckNear(wpfOnly.Engine.AreaThresholdPx2, wpfMedian, 0.01,
                "WPF-only calibration produced the wrong threshold");

            Console.WriteLine(
                $"PASS CalibrationSourceSwitch (raw={rawMedian:0.00}, wpf={wpfMedian:0.00}, ratio={restored.Engine.AreaThresholdRatio:0.00})");
        }

        private static void CheckNear(double actual, double expected, double tolerance, string message)
        {
            if (!double.IsFinite(actual) || Math.Abs(actual - expected) > tolerance)
                throw new InvalidOperationException(
                    $"{message}: expected {expected:0.####}, actual {actual:0.####}");
        }

        private static void CheckRawSizeOverrideModes()
        {
            bool previousEnabled = RawSizeOverride.Enabled;
            RawSizeOverrideMode previousMode = RawSizeOverride.Mode;
            double previousWidth = RawSizeOverride.Width;
            double previousHeight = RawSizeOverride.Height;
            try
            {
                RawSizeOverride.Enabled = true;
                RawSizeOverride.Mode = RawSizeOverrideMode.Raw;
                RawSizeOverride.Width = 321;
                RawSizeOverride.Height = 654;
                Check(RawSizeOverride.TryGetRaw(out int rawWidth, out int rawHeight)
                      && rawWidth == 321 && rawHeight == 654,
                    "Raw size override did not expose raw counts");

                RawSizeOverride.Mode = RawSizeOverrideMode.Dip;
                RawSizeOverride.Width = 120;
                RawSizeOverride.Height = 80;
                double width = 1, height = 1;
                Check(RawSizeOverride.TryApplyDip(ref width, ref height)
                      && Math.Abs(width - 120) < 0.01 && Math.Abs(height - 80) < 0.01,
                    "DIP size override was not applied");
            }
            finally
            {
                RawSizeOverride.Enabled = previousEnabled;
                RawSizeOverride.Mode = previousMode;
                RawSizeOverride.Width = previousWidth;
                RawSizeOverride.Height = previousHeight;
            }
        }

        private static void CheckPalmAllowedInMultiTouchWriting()
        {
            var previous = SettingsManager.Settings;
            SettingsManager.Settings = new Settings();
            SettingsManager.Settings.Canvas.EnablePalmEraser = true;
            SettingsManager.Settings.Canvas.PalmAreaDetectionEnabled = true;
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            Field("inkCanvas").SetValue(window, new System.Windows.Controls.InkCanvas
            {
                EditingMode = InkCanvasEditingMode.Ink
            });
            Field("_currentToolMode").SetValue(window, "pen");
            Field("frozenPages").SetValue(window, new bool[101]);
            Field("isInMultiTouchMode").SetValue(window, true);
            try
            {
                string allowed = (string)Call(window, "GetPalmEraserRuntimeBlockReason", true);
                Check(allowed == null,
                    "Area-based palm erasing should be allowed while multi-touch writing is active");

                SettingsManager.Settings.Canvas.PalmAreaDetectionEnabled = false;
                SettingsManager.Settings.Canvas.PalmMultiTouchEnabled = true;
                string groupOnlyBlocked = (string)Call(window, "GetPalmEraserRuntimeBlockReason", true);
                Check(groupOnlyBlocked != null && groupOnlyBlocked.Contains("面积判定"),
                    "Multi-touch writing should require area detection for simultaneous palm erasing");
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        private static void CheckPreviewMatchesSharedPalmSizePolicy()
        {
            const double contactWidth = 300;
            const double contactHeight = 300;
            const double palmWidth = 1080;
            const double palmHeight = 1680;
            const double palmContactArea = 400000;
            const double trim = 1.25;
            const double aspect = 0.7;

            var engine = new EraserEngine
            {
                PxPerDiuX = 1,
                PxPerDiuY = 1,
                PalmWidthPx = palmWidth,
                PalmHeightPx = palmHeight,
                FollowSize = true,
                SizeLimit = PalmLimit.Floor,
                Aspect = AspectSource.Custom,
                CustomAspect = aspect,
                Shape = EraserShape.Rectangle,
                KTrim = trim,
                PalmPressureEnabled = false,
                SmoothJitter = false
            };
            engine.SetCalibrationAreas(ContactSource.Wpf, palmContactArea, 40000);

            double expectedArea = PalmEraserSizePolicy.ResolveArea(
                contactWidth, contactHeight,
                palmWidth, palmHeight,
                palmContactArea,
                true, 1, 1, trim);
            (double expectedWidth, double expectedHeight) =
                PalmEraserSizePolicy.ResolveDimensions(expectedArea, aspect, false);
            (double actualWidth, double actualHeight) =
                engine.SizePx(0, new Rect(0, 0, contactWidth, contactHeight));

            Check(Math.Abs(actualWidth - expectedWidth) < 0.01
                  && Math.Abs(actualHeight - expectedHeight) < 0.01,
                $"Preview green box {actualWidth:0.##}×{actualHeight:0.##} diverged from runtime policy " +
                $"{expectedWidth:0.##}×{expectedHeight:0.##}");

            double groupArea = PalmEraserSizePolicy.ResolveArea(
                1, 1, palmWidth, palmHeight, palmContactArea,
                followSize: false, sizeLimit: 0, pressureGain: 1, sizeMultiplier: trim);
            (double groupExpectedWidth, double groupExpectedHeight) =
                PalmEraserSizePolicy.ResolveDimensions(groupArea, aspect, false);
            (double groupActualWidth, double groupActualHeight) = engine.PalmSizeDiu();
            Check(Math.Abs(groupActualWidth - groupExpectedWidth) < 0.01
                  && Math.Abs(groupActualHeight - groupExpectedHeight) < 0.01,
                "Multi-touch palm eraser did not use the calibrated palm-size policy");

            engine.SetCalibrationAreas(ContactSource.RawHid, 160000, 20000);
            engine.SetMode(SourceMode.RawHid);
            Check(Math.Abs(engine.PalmContactAreaPx2 - 160000) < 0.01,
                "Preview did not switch to the Raw source calibration area");

            var rawOnly = new EraserEngine();
            rawOnly.SetCalibrationAreas(ContactSource.Wpf, 0, 0);
            rawOnly.SetCalibrationAreas(ContactSource.RawHid, 160000, 20000);
            Check(Math.Abs(rawOnly.PalmContactAreaPx2 - 160000) < 0.01,
                "Raw-only calibration was ignored by the preview");
        }

        private static void CheckPalmSession(bool fingerAlreadyPending)
        {
            var previous = SettingsManager.Settings;
            SettingsManager.Settings = new Settings();
            SettingsManager.Settings.Canvas.EnablePalmEraser = true;
            SettingsManager.Settings.Canvas.PalmMultiTouchEnabled = true;
            SettingsManager.Settings.Canvas.IsShowCursor = false;
            SettingsManager.Settings.Gesture.IsEnableMultiTouchMode = false;
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            var canvas = new System.Windows.Controls.InkCanvas { EditingMode = InkCanvasEditingMode.Ink };
            Field("inkCanvas").SetValue(window, canvas);
            Field("_currentToolMode").SetValue(window, "pen");
            Field("frozenPages").SetValue(window, new bool[101]);
            Field("_palmGroupTimer").SetValue(window, new DispatcherTimer());
            foreach (string name in new[] { "_palmGroupTracker", "_palmGroupStrokes", "_palmGroupDevices",
                "_palmContacts", "_palmSuppressedTouches", "_activeRealtimeTouchStrokeIds", "_activeRealtimeStylusStrokeIds",
                "_activeTouchStrokeIds", "_realtimeBrushTipStates", "_pauseStraightenTimers", "dec",
                "_secAgentEraseInitialStates",
                "<StrokeVisualList>k__BackingField", "<VisualCanvasList>k__BackingField", "<TouchDownPointsList>k__BackingField" })
            {
                var field = Field(name);
                field.SetValue(window, Activator.CreateInstance(field.FieldType));
            }
            var tracker = Field("_palmGroupTracker").GetValue(window);
            SettingsManager.Settings.Advanced.TouchCalibration = new TouchCalibrationRecord
            {
                UsePointGrouping = true, OutlineWidth = 100, OutlineHeight = 80,
                MinimumContacts = 3, WindowMilliseconds = 200,
                Environment = (TouchCalibrationEnvironment)typeof(MainWindow).Assembly
                    .GetType("Ink_Canvas.Ink.TouchCalibrationDisplay").GetMethod("Capture")
                    .Invoke(null, new object[] { window, "WPF" })
            };
            try
            {
                for (int id = 1; id <= 3; id++)
                {
                    var contact = new Contact(id, id * 10, 20);
                    Check((bool)Call(window, "TryHandlePalmTouch", new TouchEventArgs(contact, 0) { RoutedEvent = UIElement.PreviewTouchDownEvent }, true), "Grouping did not take the contact");
                    // Keep the group pending without sleeping; advance all contact timestamps together below.
                    Call(tracker, "Up", (long)id);
                    Call(tracker, "Down", (long)id, contact.Position.X, contact.Position.Y, long.MaxValue);
                }
                var remainingFinger = new Contact(4, 40, 20);
                if (fingerAlreadyPending)
                {
                    Call(window, "TryHandlePalmTouch", new TouchEventArgs(remainingFinger, 0) { RoutedEvent = UIElement.PreviewTouchDownEvent }, true);
                    Call(tracker, "Up", 4L);
                    Call(tracker, "Down", 4L, 40d, 20d, long.MaxValue);
                }
                long downTime = Environment.TickCount64 - 201;
                for (int id = 1; id <= 3; id++)
                {
                    Call(tracker, "Up", (long)id);
                    Call(tracker, "Down", (long)id, id * 10d, 20d, downTime);
                }
                Call(window, "EvaluatePalmGroup");
                Check((bool)Field("isPalmEraserActive").GetValue(window), "Three nearby contacts did not activate palm erasing");
                Check(canvas.Children.Count == 0, "Recognized palm contacts retained ink previews");

                if (!fingerAlreadyPending)
                    Call(window, "TryHandlePalmTouch", new TouchEventArgs(remainingFinger, 0) { RoutedEvent = UIElement.PreviewTouchDownEvent }, true);
                remainingFinger.Position = new Point(60, 30);
                Call(window, "TryHandlePalmTouch", new TouchEventArgs(remainingFinger, 0) { RoutedEvent = UIElement.PreviewTouchMoveEvent }, false);
                Check(canvas.Children.Count == 0,
                    $"Palm erasing leaked {canvas.Children.Count} finger ink preview(s) after another contact arrived");
                for (int id = 1; id <= 3; id++)
                    Call(window, "FinishPalmTouch", new TouchEventArgs(new Contact(id, id * 10, 20), 0)
                        { RoutedEvent = UIElement.PreviewTouchUpEvent });
                Check(!(bool)Field("isPalmEraserActive").GetValue(window), "Palm eraser remained active after its group lifted");
                Call(window, "TryHandlePalmTouch", new TouchEventArgs(remainingFinger, 0) { RoutedEvent = UIElement.PreviewTouchMoveEvent }, false);
                var laterFinger = new Contact(5, 50, 20);
                Call(window, "TryHandlePalmTouch", new TouchEventArgs(laterFinger, 0) { RoutedEvent = UIElement.PreviewTouchDownEvent }, true);
                Check(canvas.Children.Count == 0, "A remaining contact resumed writing before the entire session lifted");
                Call(window, "FinishPalmTouch", new TouchEventArgs(laterFinger, 0) { RoutedEvent = UIElement.PreviewTouchUpEvent });
                Call(window, "FinishPalmTouch", new TouchEventArgs(remainingFinger, 0) { RoutedEvent = UIElement.PreviewTouchUpEvent });
                Check(canvas.Strokes.Count == 0, "The remaining finger committed ink on lift");
                Check(canvas.EditingMode == InkCanvasEditingMode.Ink, "Lifting all contacts did not restore writing mode");
                var nextFinger = new Contact(6, 60, 20);
                Call(window, "TryHandlePalmTouch", new TouchEventArgs(nextFinger, 0) { RoutedEvent = UIElement.PreviewTouchDownEvent }, true);
                Check(canvas.Children.Count == 1, "A new single-finger stroke was still suppressed after the palm session ended");
                Console.WriteLine($"PASS PalmGroupInput (pending={fingerAlreadyPending}, no leaked ink, lift order, next stroke)");
            }
            finally
            {
                Call(window, "CancelPalmGroup", true);
                SettingsManager.Settings = previous;
            }
        }
    }
}
