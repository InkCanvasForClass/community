using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Newtonsoft.Json;
using TouchSuite.RawInput;
using WpfInkCanvas = System.Windows.Controls.InkCanvas;

namespace InkCanvas.Calibration.Tests
{
    internal static partial class CanvasGestureTests
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static T Field<T>(object target, string name) =>
            (T)target.GetType().GetField(name, Members).GetValue(target);
        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, Members).SetValue(target, value);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethods(Members).Single(method => method.Name == name &&
                method.GetParameters().Length == args.Length).Invoke(target, args);
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        private static void Near(Point actual, Point expected, string message, double tolerance = 0.1)
        {
            Check((actual - expected).Length <= tolerance, $"{message}: expected {expected}, got {actual}");
        }

        public static void RunAll()
        {
            var previousSettings = SettingsManager.Settings;
            var shutdownMode = Application.Current.ShutdownMode;
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int failed = 0;
            try
            {
                foreach (var test in new Action[] { TranslationWithAllPenStyles, TranslationWithoutManipulation,
                    TranslationWithMultiTouchWriting, TranslationInEditingModes, IndependentSceneSwitches,
                    PinchUsesFingerCenter, RotationUsesFingerCenter, SelectedInkDoesNotMoveOtherContent,
                    GestureDiscardsTemporaryInk, RemainingFingerDoesNotResumeWriting,
                    LateManipulationDoesNotTransformAgain, CaptureLossAllowsNextGesture,
                    PointGroupingAllowsNormalTwoFingerGesture, GestureHistoryIncludesInkAndImages,
                    PointGroupingRetainsRealPalmInput, DeactivationCancelsTheGesture,
                    TouchMoveSamplesUseOnlyReportedPoints,
                    RealtimeTouchVelocityPreservesRawCoordinates,
                    WpfTouchFallbackRestoresCoalescedSamples,
                    WpfRealtimeTouchFallbackRestoresCoalescedSamples,
                    AdditionalContactsDoNotJump, NonPenToolsIgnoreTwoFingerGestures,
                    DisabledGesturesPreserveMultiTouchWriting,
                    MultiTouchPalmEraseAndWriteWpf,
                    FrozenAndPresentationPoliciesAreRespected, NextRealtimeStrokeCanStart,
                    CommittedInkLayerFollowsGestureAndDoesNotFlashBack,
                    CommittedInkUsesSingleBatchVisual,
                    CommittedInkVisualCacheReleasesWhenIdle,
                    EditingModeChangeDoesNotInvalidateUnchangedCommittedInk,
                    LineErasePreviewsUntilRelease,
                    AbortRawContactsAllowsNextStroke,
                    StaleRawGestureFlagDoesNotSwallowFirstStroke,
                    StaleRawPalmFlagDoesNotSwallowFirstStroke,
                    ExternalGestureHistoryCommitsOnce,
                    RealtimeStrokeModelerPredictsAndSchedulerFlushes,
                    RawInputSharedRingRoundTripsTouchAndMouse,
                    RawInputHelperPolicySkipsElevatedParent,
                    RawInputHelperModeStartsAndStops,
                    RawInputToolbarDownSuppressedButCanvasDragContinuesOverToolbar,
                    BoothPenMouseUsesRawInputStack,
                    MultiMouseHandBackNotStolenByOtherCanvasMouse,
                    RawInputPenUsesCanvasPipelineAndPressure,
                    RawInputPenTakesPriorityOverTouch,
                    RawInputPenAndTouchTrackersStayIsolated,
                    RawInputRepeatedStrokesReleaseTransientState,
                    MouseCursorDefaultsAndCustomOverride,
                    LegacyCursorAndOriginalIconMigrations,
                    MultiTouchPalmEraseAndWriteRaw,
                    DesktopGestureDefersStrokeMutationUntilRelease,
                    BoothZoomDefersInkMutationUntilRelease,
                    BoothRoamingTouchDoesNotBecomeWpfInk,
                    BoothLassoTouchKeepsNativeSelectMode,
                    BoothToolSwitchUpdatesManipulationState,
                    BoothEditingModeRestoreRespectsCurrentTool,
                    LineEraseRepeatsAcrossTouches,
                    PalmEraseRestoresLineEraseOverlay,
                    ToolSwitchPreservesTimeMachineHistory,
                    EraserComponentTogglesSizePanel,
                    WhiteboardMenuRightClickToggles,
                    LineErasePreviewRemainsVisibleAcrossGestures,
                    LineEraseRecoversPreviewWhenOverlayWasDisabled })
                {
                    try { test(); Console.WriteLine("PASS Gesture " + test.Method.Name); }
                    catch (Exception ex)
                    {
                        failed++;
                        Console.WriteLine("FAIL Gesture " + test.Method.Name + ": " + ex.GetBaseException());
                    }
                }
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
                Application.Current.ShutdownMode = shutdownMode;
            }
            Check(failed == 0, $"Canvas gestures: {failed} failures");
        }

        public static void RunConfiguration(string path)
        {
            var previousSettings = SettingsManager.Settings;
            var shutdownMode = Application.Current.ShutdownMode;
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var settings = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path));
                using var fixture = new Fixture(settings);
                fixture.Translate();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170), "Current configuration cannot translate ink", 1);
                Console.WriteLine("PASS Gesture CurrentConfiguration");
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
                Application.Current.ShutdownMode = shutdownMode;
            }
        }

        private static void TouchMoveSamplesUseOnlyReportedPoints()
        {
            var intermediate = new[]
            {
                new Point(10, 12),
                new Point(20, 25),
                new Point(28, 40)
            };
            var current = new Point(35, 55);
            var method = typeof(MainWindow).GetMethod(
                "EnumerateTouchMovePoints",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Check(method != null, "Touch sample enumeration helper was not found");

            var samples = ((IEnumerable<Point>)method.Invoke(null, new object[] { intermediate, current })).ToArray();
            Check(samples.Length == 4, "Coalesced touch samples were dropped");
            for (var i = 0; i < intermediate.Length; i++)
                Near(samples[i], intermediate[i], $"Intermediate touch sample {i} was reordered or changed");
            Near(samples[samples.Length - 1], current, "Current touch sample was not appended last");

            // The normal multi-touch collector must store exactly these coordinates, without
            // inserting linearly or curve-interpolated points between hardware samples.
            using (var fixture = new Fixture(TranslationSettings()))
            {
                const int strokeId = 701;
                var visual = Call(fixture.Window, "GetStrokeVisual", strokeId);
                foreach (var point in samples)
                    Call(fixture.Window, "AppendTouchSample", visual, strokeId, point);

                var stroke = (Stroke)visual.GetType().GetProperty("Stroke", Members).GetValue(visual);
                Check(stroke.StylusPoints.Count == samples.Length,
                    "Touch collector generated additional points between reported samples");
                for (var i = 0; i < samples.Length; i++)
                    Near(stroke.StylusPoints[i].ToPoint(), samples[i],
                        $"Touch collector changed the coordinates of sample {i}");
            }

            // The realtime velocity-brush path must also keep the actual coordinates. It may
            // derive pressure from speed, but it must not filter or interpolate the path itself.
            var velocitySettings = TranslationSettings();
            velocitySettings.Canvas.InkStyle = 3;
            velocitySettings.Canvas.VelocityBrushTipMix = 1;
            using (var fixture = new Fixture(velocitySettings))
            {
                const int strokeId = 702;
                var visual = Call(fixture.Window, "GetStrokeVisual", strokeId);
                Field<HashSet<int>>(fixture.Window, "_activeRealtimeTouchStrokeIds").Add(strokeId);
                Call(fixture.Window, "InitializeRealtimeBrushTipStateFromPoint", strokeId, samples[0]);

                var timestamp = Stopwatch.GetTimestamp();
                foreach (var point in samples)
                {
                    timestamp += Math.Max(1, Stopwatch.Frequency / 120);
                    Call(fixture.Window, "TryAppendRealtimeVelocityBrushTipSample",
                        visual, strokeId, point, 0.5f, timestamp);
                }

                var stroke = (Stroke)visual.GetType().GetProperty("Stroke", Members).GetValue(visual);
                Check(stroke.StylusPoints.Count == samples.Length,
                    "Realtime touch-velocity collector generated interpolated points");
                for (var i = 0; i < samples.Length; i++)
                    Near(stroke.StylusPoints[i].ToPoint(), samples[i],
                        $"Realtime touch-velocity collector changed sample {i}");
            }

            var currentOnly = ((IEnumerable<Point>)method.Invoke(null, new object[] { null, current })).ToArray();
            Check(currentOnly.Length == 1, "Empty intermediate sample collection should retain the current point");
            Near(currentOnly[0], current, "Current-only touch sample changed");
        }

        private static Settings TranslationSettings()
        {
            var settings = new Settings();
            settings.Gesture.IsEnableTwoFingerZoom = false;
            settings.Gesture.IsEnableTwoFingerZoomBoard = false;
            return settings;
        }

        private static void TranslationWithAllPenStyles()
        {
            foreach (int style in new[] { 0, 1, 2, 3 })
            foreach (bool disablePressure in new[] { false, true })
            foreach (bool nibMode in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Canvas.InkStyle = style;
                settings.Canvas.DisablePressure = disablePressure;
                settings.Startup.IsEnableNibMode = nibMode;
                using var fixture = new Fixture(settings);
                fixture.Translate();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170),
                    $"Translation failed for style={style}, pressureDisabled={disablePressure}, nib={nibMode}");
            }
        }

        private static void TranslationWithoutManipulation()
        {
            using var fixture = new Fixture(TranslationSettings());
            fixture.Canvas.IsManipulationEnabled = false;
            fixture.Translate();
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170),
                "Raw two-finger input depended on IsManipulationEnabled");
        }

        private static void TranslationWithMultiTouchWriting()
        {
            foreach (bool runtimeMultiTouch in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchModeBoard = true;
                using var fixture = new Fixture(settings);
                Set(fixture.Window, "isInMultiTouchMode", runtimeMultiTouch);
                fixture.Translate();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170),
                    $"Multi-touch writing blocked an enabled gesture (runtime={runtimeMultiTouch})");
                Check(fixture.Canvas.Strokes.Count == 1, "Two-finger gesture committed handwriting strokes");
            }
        }

        private static void TranslationInEditingModes()
        {
            foreach (var mode in new[] { InkCanvasEditingMode.Ink, InkCanvasEditingMode.None,
                InkCanvasEditingMode.EraseByPoint, InkCanvasEditingMode.EraseByStroke, InkCanvasEditingMode.Select })
            {
                using var fixture = new Fixture(TranslationSettings(), mode, "pen");
                fixture.Translate();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170), $"Editing mode {mode} blocked translation");
                Check(fixture.Canvas.EditingMode == mode, $"Gesture did not restore {mode}");
            }
        }

        private static void NonPenToolsIgnoreTwoFingerGestures()
        {
            foreach (var (toolMode, editingMode) in new[]
            {
                ("select", InkCanvasEditingMode.Select),
                ("eraser", InkCanvasEditingMode.EraseByPoint),
                ("eraserByStrokes", InkCanvasEditingMode.EraseByStroke),
                ("shape", InkCanvasEditingMode.None),
                ("roaming", InkCanvasEditingMode.None),
                ("cursor", InkCanvasEditingMode.None)
            })
            {
                using var fixture = new Fixture(TranslationSettings(), editingMode, toolMode);
                if (toolMode == "shape")
                    Set(fixture.Window, "drawingShapeMode", 1);
                bool eligible = (bool)Call(fixture.Window, "IsCanvasTwoFingerGestureEligibleForCurrentTool");
                Check(!eligible,
                    $"Tool {toolMode} must not consume two-finger pan/zoom/rotate settings");
            }
        }

        private static void IndependentSceneSwitches()
        {
            foreach (int mode in new[] { 0, 1 })
            foreach (bool enabled in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableTwoFingerTranslate = mode == 0 ? enabled : !enabled;
                settings.Gesture.IsEnableTwoFingerTranslateBoard = mode == 1 ? enabled : !enabled;
                using var fixture = new Fixture(settings);
                Set(fixture.Window, "_currentMode", mode);
                fixture.Translate();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), enabled ? new Point(240, 170) : new Point(200, 150),
                    $"Gesture switches leaked between scenes (mode={mode}, enabled={enabled})");
            }
        }

        private static void PinchUsesFingerCenter()
        {
            var settings = TranslationSettings();
            settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
            settings.Gesture.IsEnableTwoFingerZoomBoard = true;
            using var fixture = new Fixture(settings);
            fixture.Begin(new Point(300, 200), new Point(500, 200));
            fixture.MovePair(new Point(250, 200), new Point(550, 200));
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(100, 125), "Pinch did not use the fingers' center");
            // 手势期间笔宽用笔尖变换做预览（避免逐帧改 Width/Height 导致 InkPresenter 全量重绘），
            // 有效粗细 = Width × 笔尖缩放；抬手后再一次性写回真实笔宽。
            var previewAttributes = fixture.Ink.DrawingAttributes;
            Check(Math.Abs(previewAttributes.Width * previewAttributes.StylusTipTransform.M11 - 6) < 0.01,
                "Pinch did not preview ink thickness");
            fixture.End();
            Check(Math.Abs(fixture.Ink.DrawingAttributes.Width - 6) < 0.01,
                "Pinch did not commit ink thickness");
            Check(fixture.Ink.DrawingAttributes.StylusTipTransform.IsIdentity,
                "Pinch left a temporary tip transform on the stroke");
        }

        private static void RotationUsesFingerCenter()
        {
            var settings = TranslationSettings();
            settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
            settings.Gesture.IsEnableTwoFingerRotationBoard = true;
            using var fixture = new Fixture(settings);
            fixture.Begin(new Point(300, 200), new Point(500, 200));
            fixture.MovePair(new Point(400, 100), new Point(400, 300));
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(450, 0), "Rotation did not use the fingers' center");
        }

        private static void SelectedInkDoesNotMoveOtherContent()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.Select, "pen");
            var other = new Stroke(new StylusPointCollection { new StylusPoint(100, 100), new StylusPoint(120, 120) });
            fixture.Canvas.Strokes.Add(other);
            fixture.Canvas.Select(new StrokeCollection { fixture.Ink });
            fixture.Translate();
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170), "Selected ink did not move");
            Near(other.StylusPoints[0].ToPoint(), new Point(100, 100), "Gesture moved unselected ink");
            Near(fixture.Image.RenderTransform.Value.Transform(new Point(200, 150)), new Point(200, 150),
                "Selection gesture moved an unrelated image");
        }

        private static void GestureDiscardsTemporaryInk()
        {
            var settings = TranslationSettings();
            settings.Canvas.InkStyle = 3;
            using var fixture = new Fixture(settings);
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(340, 240), new Point(540, 240));
            fixture.End();
            Check(fixture.Canvas.Strokes.Count == 1, "Gesture left extra strokes on the canvas");
            Check(Field<HashSet<int>>(fixture.Window, "_activeRealtimeTouchStrokeIds").Count == 0,
                "Gesture retained active realtime touch strokes");
            Check(Field<Dictionary<int, StrokeVisual>>(fixture.Window, "<StrokeVisualList>k__BackingField").Count == 0,
                "Gesture retained drawing previews");
        }

        private static void RemainingFingerDoesNotResumeWriting()
        {
            using var fixture = new Fixture(TranslationSettings());
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(340, 240), new Point(540, 240));
            fixture.Second.Up();
            Pump();
            var before = fixture.Ink.StylusPoints[0].ToPoint();
            fixture.First.Move(new Point(380, 260));
            Pump();
            Near(fixture.Ink.StylusPoints[0].ToPoint(), before, "Remaining finger continued moving content");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None, "Remaining finger resumed writing");
            fixture.First.Up();
            Pump();
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink, "Lifting all fingers did not restore writing");
        }

        private static void LateManipulationDoesNotTransformAgain()
        {
            using var fixture = new Fixture(TranslationSettings());
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(340, 240), new Point(540, 240));
            var before = fixture.Ink.StylusPoints[0].ToPoint();
            var delta = new ManipulationDelta(new Vector(30, 20), 0, new Vector(1, 1), new Vector());
            var args = (ManipulationDeltaEventArgs)typeof(ManipulationDeltaEventArgs)
                .GetConstructors(Members).Single().Invoke(new object[]
                { null, 0, fixture.Canvas, new Point(), delta, delta,
                    new ManipulationVelocities(new Vector(), 0, new Vector()), false });
            args.Source = fixture.Canvas;
            Set(args, "_manipulators", new IManipulator[] { fixture.First, fixture.Second });
            Call(fixture.Window, "Main_Grid_ManipulationDelta", fixture.Canvas, args);
            Near(fixture.Ink.StylusPoints[0].ToPoint(), before, "Legacy Manipulation applied the gesture twice");
        }

        private static void CaptureLossAllowsNextGesture()
        {
            using var fixture = new Fixture(TranslationSettings());
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(320, 230), new Point(520, 230));
            fixture.First.Capture(null);
            fixture.End();
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(320, 230), new Point(520, 230));
            fixture.End();
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170), "Capture loss blocked the next gesture");
        }

        private static void PointGroupingAllowsNormalTwoFingerGesture()
        {
            using var fixture = new Fixture(TranslationSettings());
            var record = new TouchCalibrationRecord
            {
                UsePointGrouping = true, OutlineWidth = 100, OutlineHeight = 80,
                MinimumContacts = 3, WindowMilliseconds = 200,
                Environment = (TouchCalibrationEnvironment)typeof(MainWindow).Assembly
                    .GetType("Ink_Canvas.Ink.TouchCalibrationDisplay").GetMethod("Capture")
                    .Invoke(null, new object[] { fixture.Window, "WPF" })
            };
            SettingsManager.Settings.Advanced.TouchCalibration = record;
            fixture.Translate();
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170), "Pending palm grouping blocked normal two-finger input");
            Check(fixture.Canvas.Strokes.Count == 1, "Grouping committed two-finger gesture previews");
        }

        private static void GestureHistoryIncludesInkAndImages()
        {
            var settings = TranslationSettings();
            settings.Gesture.IsEnableTwoFingerZoomBoard = true;
            using var fixture = new Fixture(settings);
            fixture.TrackHistory();
            // Compare the same canvas point; RenderTransform alone omits the image's layout offset.
            var imagePoint = fixture.Image.TransformToAncestor(fixture.Canvas).Inverse.Transform(new Point(200, 150));
            fixture.Begin(new Point(300, 200), new Point(500, 200));
            fixture.MovePair(new Point(250, 200), new Point(550, 200));
            fixture.End();
            var machine = Field<TimeMachine>(fixture.Window, "timeMachine");
            var after = fixture.Ink.StylusPoints[0].ToPoint();
            fixture.Canvas.UpdateLayout();
            Near(fixture.Image.TransformToAncestor(fixture.Canvas).Transform(imagePoint), after,
                "Gesture did not keep the image aligned with the ink");
            var history = machine.Undo();
            Check(history != null, "Gesture did not commit undo history");
            Call(fixture.Window, "ApplyHistoryToCanvas", history, null, null);
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(200, 150), "Undo did not restore ink points");
            Check(Math.Abs(fixture.Ink.DrawingAttributes.Width - 4) < 0.01, "Undo did not restore ink thickness");
            fixture.Canvas.UpdateLayout();
            Near(fixture.Image.TransformToAncestor(fixture.Canvas).Transform(imagePoint), new Point(200, 150),
                "Undo did not restore the image with the ink");
            Check(!machine.CanUndo, "A single gesture created more than one undo step");
            Call(fixture.Window, "ApplyHistoryToCanvas", machine.Redo(), null, null);
            Near(fixture.Ink.StylusPoints[0].ToPoint(), after, "Redo did not restore the gesture");
            fixture.Canvas.UpdateLayout();
            Near(fixture.Image.TransformToAncestor(fixture.Canvas).Transform(imagePoint), after,
                "Redo did not keep the image aligned with the ink");
        }

        private static void PointGroupingRetainsRealPalmInput()
        {
            var settings = TranslationSettings();
            settings.Canvas.EnablePalmEraser = true;
            settings.Canvas.PalmMultiTouchEnabled = true;
            using var fixture = new Fixture(settings);
            SettingsManager.Settings.Advanced.TouchCalibration = new TouchCalibrationRecord
            {
                UsePointGrouping = true, OutlineWidth = 100, OutlineHeight = 80,
                MinimumContacts = 3, WindowMilliseconds = 200,
                Environment = (TouchCalibrationEnvironment)typeof(MainWindow).Assembly
                    .GetType("Ink_Canvas.Ink.TouchCalibrationDisplay").GetMethod("Capture")
                    .Invoke(null, new object[] { fixture.Window, "WPF" })
            };
            var contacts = new[] { new Contact(201, fixture.Canvas, new Point(340, 220)),
                new Contact(202, fixture.Canvas, new Point(350, 220)), new Contact(203, fixture.Canvas, new Point(360, 220)) };
            try
            {
                foreach (var contact in contacts) { contact.Down(); Pump(); }
                var tracker = typeof(MainWindow).GetField("_palmGroupTracker", Members).GetValue(fixture.Window);
                foreach (var contact in contacts)
                {
                    Call(tracker, "Up", (long)contact.Id);
                    Call(tracker, "Down", (long)contact.Id, contact.Position.X, contact.Position.Y, Environment.TickCount64 - 201);
                }
                Call(fixture.Window, "EvaluatePalmGroup");
                Check(Field<bool>(fixture.Window, "isPalmEraserActive"), "Raw gesture tracking stole a calibrated palm group");
                Check(!Field<bool>(fixture.Window, "_canvasGestureOwnsTouchInput"), "Palm contacts became a canvas gesture");
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(200, 150), "Palm recognition moved unrelated ink");
            }
            finally
            {
                foreach (var contact in contacts) contact.Up();
                Pump();
            }
        }

        private static void DeactivationCancelsTheGesture()
        {
            using var fixture = new Fixture(TranslationSettings());
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(320, 230), new Point(520, 230));
            Call(fixture.Window, "Window_Deactivated", fixture.Window, EventArgs.Empty);
            var before = fixture.Ink.StylusPoints[0].ToPoint();
            fixture.First.Move(new Point(380, 260));
            Pump();
            Near(fixture.Ink.StylusPoints[0].ToPoint(), before, "Canceled input continued transforming ink");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink, "Deactivation left the canvas unable to write");
            fixture.End();
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(320, 230), new Point(520, 230));
            fixture.End();
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170), "Deactivation blocked the next gesture");
        }

        private static void RealtimeTouchVelocityPreservesRawCoordinates()
        {
            var points = new[]
            {
                new Point(10, 12),
                new Point(20, 25),
                new Point(28, 40),
                new Point(35, 55)
            };
            var settings = TranslationSettings();
            settings.Canvas.InkStyle = 3;
            using var fixture = new Fixture(settings);
            const int touchId = 703;
            var visual = Call(fixture.Window, "GetStrokeVisual", touchId);
            Field<HashSet<int>>(fixture.Window, "_activeRealtimeTouchStrokeIds").Add(touchId);
            Call(fixture.Window, "InitializeRealtimeBrushTipStateFromPoint", touchId, points[0]);

            foreach (var point in points)
                Call(fixture.Window, "TryAppendRealtimeVelocityBrushTipInterpolatedPoints",
                    visual, touchId, point, 0.5f, null);

            var stroke = (Stroke)visual.GetType().GetProperty("Stroke", Members).GetValue(visual);
            Check(stroke.StylusPoints.Count == points.Length,
                "Realtime touch-velocity collector generated points beyond the reported samples");
            for (var i = 0; i < points.Length; i++)
                Near(stroke.StylusPoints[i].ToPoint(), points[i],
                    $"Realtime touch-velocity collector changed the coordinates of sample {i}");
        }

        private static void WpfTouchFallbackRestoresCoalescedSamples()
        {
            using var fixture = new Fixture(TranslationSettings());
            const int touchId = 704;
            var start = new Point(10, 12);
            var moveSamples = new[]
            {
                new Point(20, 24),
                new Point(30, 38),
                new Point(40, 52)
            };
            var upSamples = new[]
            {
                new Point(45, 57),
                new Point(50, 62),
                new Point(60, 74)
            };
            var contact = new Contact(touchId, fixture.Canvas, start);
            try
            {
                contact.Down();
                Pump();

                var visual = Call(fixture.Window, "GetStrokeVisual", touchId);
                Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Add(touchId);
                fixture.Canvas.EditingMode = InkCanvasEditingMode.None;
                Call(fixture.Window, "AppendDirectTouchPoint", visual, touchId, start, 0.5f);

                // Include the current point in the fake intermediate collection to verify that
                // the event's current position is not appended twice.
                contact.Move(moveSamples[moveSamples.Length - 1], moveSamples);
                Pump();

                var stroke = (Stroke)visual.GetType().GetProperty("Stroke", Members).GetValue(visual);
                Check(stroke.StylusPoints.Count == 1 + moveSamples.Length,
                    "WPF multi-touch fallback discarded coalesced TouchMove samples or duplicated the current point");
                Near(stroke.StylusPoints[0].ToPoint(), start, "WPF multi-touch fallback changed the down point");
                for (var i = 0; i < moveSamples.Length; i++)
                    Near(stroke.StylusPoints[i + 1].ToPoint(), moveSamples[i],
                        $"WPF multi-touch fallback lost or changed move sample {i}");

                contact.Up(upSamples[upSamples.Length - 1], upSamples);
                Pump();

                Check(stroke.StylusPoints.Count == 1 + moveSamples.Length + upSamples.Length,
                    "WPF multi-touch fallback did not flush the final TouchUp samples before committing");
                for (var i = 0; i < upSamples.Length; i++)
                    Near(stroke.StylusPoints[1 + moveSamples.Length + i].ToPoint(), upSamples[i],
                        $"WPF multi-touch fallback lost or changed TouchUp sample {i}");
                Check(fixture.Canvas.Strokes.Contains(stroke),
                    "WPF multi-touch fallback did not commit the stroke containing intermediate samples");
            }
            finally
            {
                contact.Up();
                Pump();
            }
        }

        private static void WpfRealtimeTouchFallbackRestoresCoalescedSamples()
        {
            var settings = TranslationSettings();
            settings.Canvas.InkStyle = 3;
            using var fixture = new Fixture(settings);
            const int touchId = 705;
            var start = new Point(12, 15);
            var moveSamples = new[]
            {
                new Point(22, 28),
                new Point(32, 43),
                new Point(44, 59)
            };
            var contact = new Contact(touchId, fixture.Canvas, start);
            try
            {
                contact.Down();
                Pump();

                Check(Field<HashSet<int>>(fixture.Window, "_activeRealtimeTouchStrokeIds").Contains(touchId),
                    "WPF realtime touch fallback did not start its manual touch stroke");
                var visual = Call(fixture.Window, "GetStrokeVisual", touchId);

                contact.Move(moveSamples[moveSamples.Length - 1], moveSamples);
                Pump();

                var stroke = (Stroke)visual.GetType().GetProperty("Stroke", Members).GetValue(visual);
                Check(stroke.StylusPoints.Count == 1 + moveSamples.Length,
                    "WPF realtime touch fallback discarded coalesced TouchMove samples or duplicated the current point");
                Near(stroke.StylusPoints[0].ToPoint(), start, "WPF realtime touch fallback changed the down point");
                for (var i = 0; i < moveSamples.Length; i++)
                    Near(stroke.StylusPoints[i + 1].ToPoint(), moveSamples[i],
                        $"WPF realtime touch fallback lost or changed move sample {i}");

                // A stationary TouchUp must not append the same endpoint a second time.
                contact.Up(moveSamples[moveSamples.Length - 1]);
                Pump();
                Check(stroke.StylusPoints.Count == 1 + moveSamples.Length,
                    "WPF realtime touch fallback duplicated a stationary TouchUp endpoint");
                Check(fixture.Canvas.Strokes.Contains(stroke),
                    "WPF realtime touch fallback did not commit the recovered samples");
            }
            finally
            {
                contact.Up();
                Pump();
            }
        }

        private static void AdditionalContactsDoNotJump()
        {
            using var fixture = new Fixture(TranslationSettings());
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(320, 230), new Point(520, 230));
            var before = fixture.Ink.StylusPoints[0].ToPoint();
            var third = new Contact(300, fixture.Canvas, new Point(600, 300));
            try
            {
                third.Down();
                Pump();
                third.Move(new Point(610, 310));
                Pump();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), before, "A third contact changed the gesture baseline");
                fixture.First.Up();
                Pump();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), before, "Replacing the primary contact caused a jump");
                fixture.Second.Position = new Point(540, 240);
                third.Position = new Point(630, 320);
                fixture.Second.ReportPosition();
                third.ReportPosition();
                Pump();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170), "Replacement pair did not resume from a stable baseline");
            }
            finally { third.Up(); fixture.End(); }
        }

        private static void DisabledGesturesPreserveMultiTouchWriting()
        {
            var settings = TranslationSettings();
            settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
            settings.Gesture.IsEnableMultiTouchModeBoard = true;
            using var fixture = new Fixture(settings);
            fixture.Begin(new Point(300, 220), new Point(500, 220));
            fixture.MovePair(new Point(340, 240), new Point(540, 240));
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(200, 150), "Disabled gestures moved existing ink");
            Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 2,
                "Disabling gestures did not preserve two independent handwriting contacts");
        }

        private static void MultiTouchPalmEraseAndWriteWpf()
        {
            foreach (bool fingerFirst in new[] { false, true })
            foreach (bool palmLiftsFirst in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchModeBoard = true;
                settings.Canvas.EnablePalmEraser = true;
                settings.Canvas.PalmAreaDetectionEnabled = true;
                settings.Canvas.PalmMultiTouchEnabled = true;
                using var fixture = new Fixture(settings);
                var finger = new Contact(701, fixture.Canvas, new Point(520, 300))
                {
                    ContactSize = new Size(8, 8)
                };
                var palm = new Contact(702, fixture.Canvas, new Point(220, 160))
                {
                    ContactSize = new Size(260, 260)
                };

                try
                {
                    if (fingerFirst)
                    {
                        finger.Down();
                        Pump();
                        finger.Move(new Point(540, 305));
                        Pump();
                        Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Contains(finger.Id),
                            "Finger did not start writing before palm erasing");
                    }

                    palm.Down();
                    Pump();
                    Check(Field<bool>(fixture.Window, "isPalmEraserActive"),
                        $"Palm did not activate in multi-touch writing (fingerFirst={fingerFirst})");
                    Check(!fixture.Canvas.Strokes.Contains(fixture.Ink),
                        "Palm did not erase the existing stroke while multi-touch writing was enabled");
                    int strokesAfterErase = fixture.Canvas.Strokes.Count;

                    if (!fingerFirst)
                    {
                        finger.Down();
                        Pump();
                        finger.Move(new Point(540, 305));
                        Pump();
                    }
                    else
                    {
                        finger.Move(new Point(550, 310));
                        Pump();
                    }

                    Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Contains(finger.Id),
                        $"Palm activation canceled the writing finger (fingerFirst={fingerFirst})");
                    Check(!Field<InkCanvasEditingMode?>(fixture.Window, "_palmGroupSavedMode").HasValue,
                        "WPF multi-contact palm grouping captured fingers during multi-touch writing");
                    palm.Move(new Point(228, 168));
                    Pump();
                    Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Contains(finger.Id),
                        "Moving the palm canceled the writing finger");

                    if (palmLiftsFirst)
                    {
                        palm.Up();
                        Pump();
                        Check(!Field<bool>(fixture.Window, "isPalmEraserActive"),
                            "Palm eraser remained active after the palm lifted");
                        Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Contains(finger.Id),
                            "Lifting the palm ended the finger stroke");
                        finger.Move(new Point(570, 315));
                        Pump();
                        finger.Up();
                        Pump();
                    }
                    else
                    {
                        finger.Up();
                        Pump();
                        Check(Field<bool>(fixture.Window, "isPalmEraserActive"),
                            "Finger lift ended the still-active palm eraser");
                        Check(fixture.Canvas.Strokes.Count == strokesAfterErase + 1,
                            "Finger stroke did not commit while the palm was still erasing");
                        palm.Up();
                        Pump();
                        Check(!Field<bool>(fixture.Window, "isPalmEraserActive"),
                            "Palm eraser remained active after the palm lifted");
                    }

                    Check(fixture.Canvas.Strokes.Count == strokesAfterErase + 1,
                        "Simultaneous WPF palm erase and finger writing did not keep exactly one new stroke " +
                        $"(fingerFirst={fingerFirst}, palmLiftsFirst={palmLiftsFirst})");
                    Check(!fixture.Canvas.Strokes.Contains(fixture.Ink),
                        "The erased stroke was restored after the finger committed");
                    Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink,
                        "Canvas did not restore writing mode after simultaneous palm/finger lift " +
                        $"(fingerFirst={fingerFirst}, palmLiftsFirst={palmLiftsFirst}, mode={fixture.Canvas.EditingMode})");
                    Check(fixture.Canvas.IsManipulationEnabled,
                        "Canvas manipulation state was not restored after simultaneous palm/finger lift");
                    Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 0,
                        "Active touch stroke bookkeeping leaked after simultaneous palm/finger lift");
                    Check(Field<List<int>>(fixture.Window, "dec").Count == 0,
                        "Touch bookkeeping leaked after simultaneous palm/finger lift");
                }
                finally
                {
                    palm.Up();
                    finger.Up();
                    Pump();
                }
            }
        }

        private static void FrozenAndPresentationPoliciesAreRespected()
        {
            foreach (bool frozen in new[] { false, true })
            {
                using var fixture = new Fixture(TranslationSettings(), frozen ? InkCanvasEditingMode.None : InkCanvasEditingMode.Ink);
                if (frozen)
                {
                    Field<bool[]>(fixture.Window, "frozenPages")[1] = true;
                    Set(fixture.Window, "lastFreezeBlockNotificationUtc", DateTime.UtcNow);
                }
                else
                    typeof(MainWindow).GetProperty("ArePPTControlsVisible", Members).SetValue(fixture.Window, true);
                fixture.Translate();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(200, 150),
                    frozen ? "Gesture bypassed frozen-page protection" : "Gesture bypassed presentation permission");
            }
        }

        private static void NextRealtimeStrokeCanStart()
        {
            var settings = TranslationSettings();
            settings.Canvas.InkStyle = 3;
            using var fixture = new Fixture(settings);
            fixture.Translate();
            var next = new Contact(400, fixture.Canvas, new Point(300, 200));
            try
            {
                next.Down();
                Pump();
                Check(Field<HashSet<int>>(fixture.Window, "_activeRealtimeTouchStrokeIds").Contains(next.Id),
                    "A completed gesture left the next realtime stroke suppressed");
            }
            finally { next.Up(); Pump(); }
        }

        private static void CommittedInkLayerFollowsGestureAndDoesNotFlashBack()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            var committedLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "CommittedInkLayer", committedLayer);
            Set(fixture.Window, "_rawInputInitialized", true);
            Set(fixture.Window, "_committedInkSelfRender", true);
            committedLayer.Visibility = Visibility.Visible;
            Call(fixture.Window, "RebuildCommittedStrokeVisuals");
            Check(committedLayer.Visuals.Count == 1, "CommittedInkLayer did not build initial stroke visual");

            // Drive actual RawInput two-finger contacts through HandleRawContactDown/Move/Up.
            var evType = typeof(TouchSuite.RawInput.ContactTracker.ContactEvent);
            var kindType = typeof(TouchSuite.RawInput.ContactTracker.Kind);
            var kindDown = Enum.Parse(kindType, "Down");
            var kindMove = Enum.Parse(kindType, "Move");
            var kindUp = Enum.Parse(kindType, "Up");
            object MakeContact(int id, object kind, float x, float y) =>
                Activator.CreateInstance(evType, new object[] { id, kind, x, y, 4f, 4f, 0.5f, 4, 4 });

            var downMethod = typeof(MainWindow).GetMethod("HandleRawContactDown", Members);
            var moveMethod = typeof(MainWindow).GetMethod("HandleRawContactMove", Members);
            var upMethod = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);

            downMethod.Invoke(fixture.Window, new[] { MakeContact(1, kindDown, 300, 220), 0L });
            downMethod.Invoke(fixture.Window, new[] { MakeContact(2, kindDown, 500, 220), 0L });
            moveMethod.Invoke(fixture.Window, new[] { MakeContact(1, kindMove, 300, 220), 0L });
            moveMethod.Invoke(fixture.Window, new[] { MakeContact(2, kindMove, 500, 220), 0L });
            moveMethod.Invoke(fixture.Window, new[] { MakeContact(1, kindMove, 340, 240), 0L });
            moveMethod.Invoke(fixture.Window, new[] { MakeContact(2, kindMove, 540, 240), 0L });

            Matrix liveTransform = committedLayer.RenderTransform.Value;
            Check(Math.Abs(liveTransform.OffsetX - 40) < 0.1 && Math.Abs(liveTransform.OffsetY - 20) < 0.1,
                $"CommittedInkLayer RenderTransform did not track gesture delta: {liveTransform}");
            Check(Field<bool>(fixture.Window, "_committedRebuildNeeded"),
                "Gesture did not invalidate CommittedInkLayer for future touch-down rebuild");

            upMethod.Invoke(fixture.Window, new[] { MakeContact(1, kindUp, 340, 240) });
            upMethod.Invoke(fixture.Window, new[] { MakeContact(2, kindUp, 540, 240) });

            Check(committedLayer.Visibility == Visibility.Collapsed,
                "CommittedInkLayer stayed visible after all raw contacts lifted");
            Check(committedLayer.RenderTransform.Value.IsIdentity,
                "CommittedInkLayer RenderTransform did not reset on lift");

            // On the next touch down, CommittedInkLayer must rebuild from updated Ink.StylusPoints instead of flashing back.
            Set(fixture.Window, "_committedInkSelfRender", false);
            var fakeContact = Activator.CreateInstance(typeof(MainWindow).GetNestedType("RawContactState", Members), true);
            Field<System.Collections.IDictionary>(fixture.Window, "_rawContacts")[99] = fakeContact;
            Call(fixture.Window, "UpdateCommittedInkRendering");
            Check(!Field<bool>(fixture.Window, "_committedRebuildNeeded") && committedLayer.Visuals.Count == 1,
                "CommittedInkLayer did not rebuild at new position on next touch");
        }

        private static void CommittedInkUsesSingleBatchVisual()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            var committedLayer = new VisualCanvas { Visibility = Visibility.Visible };
            Set(fixture.Window, "CommittedInkLayer", committedLayer);
            Set(fixture.Window, "_committedInkSelfRender", true);

            for (int i = 0; i < 512; i++)
            {
                fixture.Canvas.Strokes.Add(new Stroke(new StylusPointCollection
                {
                    new StylusPoint(20 + i % 500, 20 + i / 500),
                    new StylusPoint(25 + i % 500, 22 + i / 500)
                }));
            }

            Call(fixture.Window, "RebuildCommittedStrokeVisuals");
            var drawings = Field<Dictionary<Stroke, DrawingGroup>>(
                fixture.Window, "_committedStrokeVisuals");
            Check(committedLayer.Visuals.Count == 1,
                $"Committed ink used {committedLayer.Visuals.Count} visuals instead of one batch visual");
            Check(drawings.Count == fixture.Canvas.Strokes.Count,
                "Committed ink batch did not retain one drawing group per stroke");

            fixture.Ink.StylusPoints.Add(new StylusPoint(260, 190));
            Pump();
            Check(committedLayer.Visuals.Count == 1 && drawings.Count == fixture.Canvas.Strokes.Count,
                "Refreshing a committed stroke broke the single-visual batch");
        }

        private static void CommittedInkVisualCacheReleasesWhenIdle()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            var committedLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "CommittedInkLayer", committedLayer);
            Set(fixture.Window, "_rawInputInitialized", true);
            Set(fixture.Window, "_committedInkSelfRender", true);

            Call(fixture.Window, "RebuildCommittedStrokeVisuals");
            var drawings = Field<Dictionary<Stroke, DrawingGroup>>(
                fixture.Window, "_committedStrokeVisuals");
            Check(drawings.Count == fixture.Canvas.Strokes.Count && committedLayer.Visuals.Count == 1,
                "Committed ink cache was not populated before idle release");

            Set(fixture.Window, "_committedInkSelfRender", false);
            Call(fixture.Window, "UpdateCommittedInkRendering");
            Check(Field<DispatcherTimer>(fixture.Window, "_committedInkVisualIdleTimer") != null,
                "Idle visual-cache release timer was not scheduled");

            Call(fixture.Window, "ReleaseCommittedInkVisualCacheIfIdle");
            Check(drawings.Count == 0 && committedLayer.Visuals.Count == 0,
                "Idle release kept duplicate committed drawing groups");
            Check(Field<bool>(fixture.Window, "_committedRebuildNeeded"),
                "Idle release did not invalidate the released visual cache");

            fixture.Canvas.Strokes.Add(new Stroke(new StylusPointCollection
            {
                new StylusPoint(30, 30),
                new StylusPoint(40, 40)
            }));
            Pump();
            Check(drawings.Count == 0,
                "Hidden committed-ink cache rebuilt drawing groups outside Raw writing");
        }

        private static void EditingModeChangeDoesNotInvalidateUnchangedCommittedInk()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            var committedLayer = new VisualCanvas { Visibility = Visibility.Visible };
            Set(fixture.Window, "CommittedInkLayer", committedLayer);
            Set(fixture.Window, "_committedInkSelfRender", false);
            Set(fixture.Window, "_committedRebuildNeeded", false);
            Call(fixture.Window, "RebuildCommittedStrokeVisuals");
            Set(fixture.Window, "_committedRebuildNeeded", false);

            fixture.Canvas.EditingMode = InkCanvasEditingMode.Select;
            Pump();
            fixture.Canvas.EditingMode = InkCanvasEditingMode.Ink;
            Pump();
            Check(!Field<bool>(fixture.Window, "_committedRebuildNeeded"),
                "Switching tools invalidated an unchanged committed-ink cache");

            fixture.Ink.StylusPoints.Add(new StylusPoint(260, 190));
            Pump();
            Check(Field<bool>(fixture.Window, "_committedRebuildNeeded"),
                "Mutating a stroke while the cache is hidden did not invalidate it");
        }

        private static void DesktopGestureDefersStrokeMutationUntilRelease()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Gesture.IsEnableTwoFingerTranslate = true;
            settings.Gesture.IsEnableTwoFingerZoom = true;
            settings.Gesture.IsEnableTwoFingerRotation = true;
            using var fixture = new Fixture(settings);
            Set(fixture.Window, "_currentMode", 0);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);

            var originalPoints = fixture.Ink.StylusPoints.Clone();
            var originalImageTransform = fixture.Image.RenderTransform;
            int pointChanges = 0;
            fixture.Ink.StylusPointsChanged += (_, _) => pointChanges++;
            var downMethod = typeof(MainWindow).GetMethod("HandleRawContactDown", Members);
            var moveMethod = typeof(MainWindow).GetMethod("HandleRawContactMove", Members);
            var upMethod = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);

            downMethod.Invoke(fixture.Window, new[] { RawContactEvent(61, "Down", 300, 220), 0L });
            downMethod.Invoke(fixture.Window, new[] { RawContactEvent(62, "Down", 500, 220), 0L });
            moveMethod.Invoke(fixture.Window, new[] { RawContactEvent(61, "Move", 320, 230), 0L });
            moveMethod.Invoke(fixture.Window, new[] { RawContactEvent(62, "Move", 560, 260), 0L });

            Check(Field<bool>(fixture.Window, "_canvasGestureDeferredActive"),
                "Desktop annotation gesture did not enter deferred preview mode");
            Check(pointChanges == 0, "Desktop annotation gesture mutated stroke points during movement");
            Check(fixture.Ink.StylusPoints.SequenceEqual(originalPoints),
                "Desktop annotation gesture changed real stroke coordinates before release");
            var previewTarget = Field<Grid>(fixture.Window, "InkCanvasGridForInkReplay");
            Check(previewTarget.CacheMode is BitmapCache,
                "Desktop annotation gesture did not enable the retained bitmap preview");
            Check(!previewTarget.RenderTransform.Value.IsIdentity,
                "Desktop annotation gesture did not apply the visual preview transform");
            var stableTouchPoint = new Point(430, 260);
            var transformedLocal = (Point)Call(fixture.Window,
                "MapCanvasGesturePointToTransformedLocal", stableTouchPoint);
            var stableTouchPointAgain = (Point)Call(fixture.Window,
                "MapCanvasGestureInputPoint", transformedLocal);
            Near(stableTouchPointAgain, stableTouchPoint,
                "Deferred visual transform fed back into the next raw touch coordinate", 0.001);
            var expectedFirstPoint = previewTarget.RenderTransform.Value
                .Transform(originalPoints[0].ToPoint());
            Check(fixture.Image.RenderTransform == originalImageTransform,
                "Desktop annotation gesture eagerly rewrote image transforms during movement");

            upMethod.Invoke(fixture.Window, new[] { RawContactEvent(61, "Up", 320, 230) });
            upMethod.Invoke(fixture.Window, new[] { RawContactEvent(62, "Up", 560, 260) });

            Check(!Field<bool>(fixture.Window, "_canvasGestureDeferredActive"),
                "Desktop annotation gesture left deferred preview mode active after release");
            Check(previewTarget.CacheMode == null,
                "Desktop annotation gesture left the retained bitmap cache enabled");
            Check(previewTarget.RenderTransform == null
                || previewTarget.RenderTransform.Value.IsIdentity,
                "Desktop annotation gesture left its preview transform on the canvas root");
            Check(pointChanges > 0 && !fixture.Ink.StylusPoints.SequenceEqual(originalPoints),
                "Desktop annotation gesture did not commit stroke points on release");
            Near(fixture.Ink.StylusPoints[0].ToPoint(), expectedFirstPoint,
                "Desktop annotation release did not commit the same transform shown by the preview");
            Check(fixture.Image.RenderTransform != null
                && fixture.Image.RenderTransform != originalImageTransform
                && !fixture.Image.RenderTransform.Value.IsIdentity,
                "Desktop annotation gesture did not commit the image transform on release");
        }

        private static void BoothZoomDefersInkMutationUntilRelease()
        {
            var settings = TranslationSettings();
            using var fixture = new Fixture(settings);
            Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
            Set(fixture.Window, "_boothPreviewScale", 2.0);
            Set(fixture.Window, "_boothPreviewTranslateX", 10.0);
            Set(fixture.Window, "_boothPreviewTranslateY", 20.0);

            var originalPoints = fixture.Ink.StylusPoints.Clone();
            double originalWidth = fixture.Ink.DrawingAttributes.Width;
            int pointChanges = 0;
            fixture.Ink.StylusPointsChanged += (_, _) => pointChanges++;

            Check((bool)Call(fixture.Window, "EnsureBoothInkPreview"),
                "Booth zoom did not enter retained ink preview mode");
            Set(fixture.Window, "_boothPreviewScale", 3.0);
            Set(fixture.Window, "_boothPreviewTranslateX", 30.0);
            Set(fixture.Window, "_boothPreviewTranslateY", 10.0);
            Call(fixture.Window, "UpdateBoothInkPreviewFromState");

            var previewTarget = Field<Grid>(fixture.Window, "InkCanvasGridForInkReplay");
            Check(previewTarget.CacheMode is BitmapCache,
                "Booth zoom did not cache the ink layer during pinch");
            Check(pointChanges == 0 && fixture.Ink.StylusPoints.SequenceEqual(originalPoints),
                "Booth zoom mutated real stroke points during pinch");
            var previewMatrix = previewTarget.RenderTransform.Value;
            Check(Math.Abs(previewMatrix.M11 - 1.5) < 0.001
                && Math.Abs(previewMatrix.OffsetX - 15) < 0.001
                && Math.Abs(previewMatrix.OffsetY + 20) < 0.001,
                $"Booth preview matrix did not preserve the pre-gesture camera transform: {previewMatrix}");
            var stableTouchPoint = new Point(420, 260);
            var transformedLocal = (Point)Call(fixture.Window,
                "MapBoothInkPreviewPointToTransformedLocal", stableTouchPoint);
            var stableTouchPointAgain = (Point)Call(fixture.Window,
                "MapBoothInkPreviewInputPoint", transformedLocal);
            Near(stableTouchPointAgain, stableTouchPoint,
                "Booth retained preview fed back into raw touch coordinates", 0.001);
            var expectedPoint = previewMatrix.Transform(originalPoints[0].ToPoint());

            Call(fixture.Window, "CommitBoothInkPreview");

            Check(!Field<bool>(fixture.Window, "_boothInkPreviewActive"),
                "Booth zoom left retained preview mode active after release");
            Check(previewTarget.CacheMode == null,
                "Booth zoom left the retained bitmap cache enabled");
            Check(previewTarget.RenderTransform == null
                || previewTarget.RenderTransform.Value.IsIdentity,
                "Booth zoom left a preview transform on the canvas root");
            Check(pointChanges > 0, "Booth zoom did not commit stroke points on release");
            Near(fixture.Ink.StylusPoints[0].ToPoint(), expectedPoint,
                "Booth zoom commit did not match the retained preview transform");
            Check(Math.Abs(fixture.Ink.DrawingAttributes.Width - originalWidth * 1.5) < 0.01,
                "Booth zoom did not commit the previewed stroke width");
        }

        private static void BoothRoamingTouchDoesNotBecomeWpfInk()
        {
            foreach (bool rawStack in new[] { false, true })
            foreach (bool multiTouchWriting in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Input.UseRawInputStack = rawStack;
                settings.Canvas.InkStyle = multiTouchWriting ? 0 : 3;
                if (!multiTouchWriting)
                {
                    settings.Canvas.VelocityBrushTipMix = 1;
                    settings.Canvas.DisablePressure = false;
                }

                using var fixture = new Fixture(settings, InkCanvasEditingMode.None, "roaming");
                Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                if (multiTouchWriting)
                    Set(fixture.Window, "isInMultiTouchMode", true);
                if (rawStack)
                {
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
                    Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                    Set(fixture.Window, "_rawInputInitialized", true);
                }

                Check(!(bool)Call(fixture.Window, "CanRawStackOwnTouchInput"),
                    $"Booth roaming was claimed by the RawInput handwriting path (raw={rawStack})");
                Call(fixture.Window, "EnsureRealtimeStylusPipelineBinding");
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                    $"Booth roaming was restored to WPF ink before touch (raw={rawStack}, multiTouch={multiTouchWriting})");

                int strokesBefore = fixture.Canvas.Strokes.Count;
                var touch = new Contact(900 + (rawStack ? 10 : 0) + (multiTouchWriting ? 1 : 0),
                    fixture.Canvas, new Point(320, 210));
                touch.Down();
                Pump();
                touch.Move(new Point(360, 230));
                Pump();
                touch.Up();
                Pump();

                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                    $"Booth roaming fell back to WPF editing mode after touch (raw={rawStack}, multiTouch={multiTouchWriting})");
                Check(fixture.Canvas.Strokes.Count == strokesBefore,
                    $"Booth roaming wrote a WPF stroke (raw={rawStack}, multiTouch={multiTouchWriting})");
            }
        }

        private static void BoothLassoTouchKeepsNativeSelectMode()
        {
            foreach (bool rawStack in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Input.UseRawInputStack = rawStack;
                using var fixture = new Fixture(settings, InkCanvasEditingMode.Select, "select");
                Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                fixture.Canvas.IsManipulationEnabled = false;
                if (rawStack)
                {
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
                    Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                    Set(fixture.Window, "_rawInputInitialized", true);
                }
                int strokesBefore = fixture.Canvas.Strokes.Count;

                var touch = new Contact(rawStack ? 1202 : 1201,
                    fixture.Canvas, new Point(160, 110));
                touch.Down();
                Pump();
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Select,
                    $"First booth lasso contact left Select mode (raw={rawStack})");
                Check(!fixture.Canvas.IsManipulationEnabled,
                    $"Single-finger booth lasso left manipulation enabled (raw={rawStack})");
                Check(!Field<InkCanvasEditingMode?>(fixture.Window, "_boothTouchSavedInkEditingMode").HasValue,
                    $"First booth lasso contact was misclassified as a preview gesture (raw={rawStack})");
                Check(!Field<HashSet<int>>(fixture.Window, "_rawSuppressedWpfTouches").Contains(touch.Id),
                    $"Raw input stack suppressed a booth lasso touch (raw={rawStack})");

                touch.Move(new Point(270, 110));
                Pump();
                touch.Move(new Point(270, 205));
                Pump();
                touch.Move(new Point(160, 205));
                Pump();
                touch.Up();
                Pump();

                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Select,
                    $"Booth lasso touch did not keep the canvas in Select mode (raw={rawStack})");
                Check(fixture.Canvas.Strokes.Count == strokesBefore,
                    $"Booth lasso touch wrote ink instead of remaining a selection gesture (raw={rawStack})");
                Check(Field<HashSet<int>>(fixture.Window, "_boothDownTouchIds").Count == 0,
                    $"Booth lasso touch left stale booth contacts (raw={rawStack})");
                Check(Field<List<int>>(fixture.Window, "dec").Count == 0,
                    $"Booth lasso touch left stale canvas contacts (raw={rawStack})");
            }
        }

        private static void BoothToolSwitchUpdatesManipulationState()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.None, "roaming");
            Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
            fixture.Canvas.IsManipulationEnabled = true;

            Check((bool)Call(fixture.Window, "SetCurrentToolMode", InkCanvasEditingMode.Select, null),
                "Booth lasso tool switch was rejected");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Select && !fixture.Canvas.IsManipulationEnabled,
                "Booth lasso tool switch left single-finger Manipulation enabled");

            Check((bool)Call(fixture.Window, "SetCurrentToolMode", InkCanvasEditingMode.None, null),
                "Booth roaming tool switch was rejected");
            Check(fixture.Canvas.IsManipulationEnabled,
                "Booth roaming tool switch did not restore two-finger Manipulation");
        }

        private static void BoothEditingModeRestoreRespectsCurrentTool()
        {
            foreach (var (tool, mode) in new[]
                     {
                         ("roaming", InkCanvasEditingMode.None),
                         ("cursor", InkCanvasEditingMode.None),
                         ("select", InkCanvasEditingMode.Select)
                     })
            {
                using var fixture = new Fixture(TranslationSettings(), mode, tool);
                Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                if (tool == "roaming")
                {
                    Call(fixture.Window, "EnsureRealtimeStylusPipelineBinding");
                    Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                        "Realtime stylus binding restored WPF Ink while booth roaming was selected");
                }
                Call(fixture.Window, "RestoreBoothInkEditingMode", "test");
                Check(fixture.Canvas.EditingMode == mode,
                    $"Booth mode restore changed {tool} from {mode} to {fixture.Canvas.EditingMode}");
            }

            using (var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.None, "roaming"))
            {
                Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                Set(fixture.Window, "_boothTouchSavedInkEditingMode", (InkCanvasEditingMode?)InkCanvasEditingMode.Ink);
                Call(fixture.Window, "RestoreBoothInkEditingMode", "stale-snapshot");
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                    "A stale Ink gesture snapshot restored WPF writing in booth roaming mode");
            }

            using (var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.None, "pen"))
            {
                Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                Call(fixture.Window, "RestoreBoothInkEditingMode", "wpf-pen");
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink,
                    "The booth WPF pen fallback stopped restoring Ink mode");
            }

            var rawSettings = TranslationSettings();
            rawSettings.Input.UseRawInputStack = true;
            using (var fixture = new Fixture(rawSettings, InkCanvasEditingMode.None, "pen"))
            {
                Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
                Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                Set(fixture.Window, "_rawInputInitialized", true);
                Call(fixture.Window, "RestoreBoothInkEditingMode", "raw-pen");
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                    "The booth RawInput pen fallback re-enabled WPF InkCanvas writing");
            }
        }

        private static object RawContactEvent(int id, string kind, float x, float y)
            => RawContactEvent(id, kind, x, y, 4f, 4f);

        private static object RawContactEvent(int id, string kind, float x, float y, float pressure)
        {
            var evType = typeof(TouchSuite.RawInput.ContactTracker.ContactEvent);
            var kindType = typeof(TouchSuite.RawInput.ContactTracker.Kind);
            return Activator.CreateInstance(evType, new object[]
            {
                id, Enum.Parse(kindType, kind), x, y, 4f, 4f, pressure, 4, 4
            });
        }

        private static object RawContactEvent(int id, string kind, float x, float y,
            float width, float height)
        {
            var evType = typeof(TouchSuite.RawInput.ContactTracker.ContactEvent);
            var kindType = typeof(TouchSuite.RawInput.ContactTracker.Kind);
            return Activator.CreateInstance(evType, new object[]
            {
                id, Enum.Parse(kindType, kind), x, y, width, height, 0.5f, 4, 4
            });
        }

        private static void StaleRawGestureFlagDoesNotSwallowFirstStroke()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);
            // 模拟任何漏清理路径留下的过期“手势已完成”抑制标记。
            Set(fixture.Window, "_rawGestureCompleted", true);

            var downMethod = typeof(MainWindow).GetMethod("HandleRawContactDown", Members);
            var upMethod = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);
            var before = fixture.Canvas.Strokes.Count;
            downMethod.Invoke(fixture.Window, new[] { RawContactEvent(31, "Down", 300, 220), 0L });
            upMethod.Invoke(fixture.Window, new[] { RawContactEvent(31, "Up", 300, 220) });
            Check(fixture.Canvas.Strokes.Count == before + 1,
                "A stale completed-gesture flag swallowed the first stroke");
        }

        private static void StaleRawPalmFlagDoesNotSwallowFirstStroke()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);
            // 手掌触点已经不在了，但状态仍标记为手掌擦进行中。
            Set(fixture.Window, "_rawPalmActive", true);
            Set(fixture.Window, "_rawPalmStableId", 99);

            var downMethod = typeof(MainWindow).GetMethod("HandleRawContactDown", Members);
            var upMethod = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);
            var before = fixture.Canvas.Strokes.Count;
            downMethod.Invoke(fixture.Window, new[] { RawContactEvent(41, "Down", 300, 220), 0L });
            upMethod.Invoke(fixture.Window, new[] { RawContactEvent(41, "Up", 300, 220) });
            Check(fixture.Canvas.Strokes.Count == before + 1,
                "A stale palm flag swallowed the first stroke");
        }

        private static void MultiTouchPalmEraseAndWriteRaw()
        {
            foreach (bool fingerFirst in new[] { false, true })
            foreach (bool palmLiftsFirst in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Input.UseRawInputStack = true;
                settings.Input.RawInputRealtimeSmoothing = false;
                settings.Gesture.IsEnableMultiTouchModeBoard = true;
                settings.Canvas.EnablePalmEraser = true;
                settings.Canvas.PalmAreaDetectionEnabled = true;
                settings.Canvas.PalmMultiTouchEnabled = true;
                using var fixture = new Fixture(settings);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
                Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                Set(fixture.Window, "_rawInputInitialized", true);

                var downMethod = typeof(MainWindow).GetMethod("HandleRawContactDown", Members);
                var moveMethod = typeof(MainWindow).GetMethod("HandleRawContactMove", Members);
                var upMethod = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);
                const int fingerId = 811;
                const int palmId = 812;

                try
                {
                    if (fingerFirst)
                    {
                        downMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Down", 520, 300), 0L });
                        moveMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Move", 540, 305), 0L });
                        Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 1,
                            "Finger did not start Raw multi-touch writing before palm erasing");
                    }

                    downMethod.Invoke(fixture.Window, new[]
                    {
                        RawContactEvent(palmId, "Down", 220, 160, 300f, 300f), 0L
                    });
                    Pump();
                    Check(Field<bool>(fixture.Window, "_rawPalmActive")
                          && Field<bool>(fixture.Window, "isPalmEraserActive"),
                        $"Palm did not activate in Raw multi-touch writing (fingerFirst={fingerFirst})");
                    Check(!fixture.Canvas.Strokes.Contains(fixture.Ink),
                        "Raw palm did not erase the existing stroke while multi-touch writing was enabled");
                    int strokesAfterErase = fixture.Canvas.Strokes.Count;

                    if (!fingerFirst)
                    {
                        downMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Down", 520, 300), 0L });
                        moveMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Move", 540, 305), 0L });
                    }
                    else
                    {
                        moveMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Move", 550, 310), 0L });
                    }

                    Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 1,
                        $"Palm activation canceled or duplicated the Raw writing stroke (fingerFirst={fingerFirst})");
                    moveMethod.Invoke(fixture.Window, new[]
                    {
                        RawContactEvent(palmId, "Move", 228, 168, 300f, 300f), 0L
                    });
                    Check(Field<bool>(fixture.Window, "_rawPalmActive")
                          && Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 1,
                        "Moving the Raw palm canceled the writing finger");
                    Check(!Field<bool>(fixture.Window, "_rawPalmGroupTracking"),
                        "Raw multi-contact palm grouping ran during multi-touch writing");

                    if (palmLiftsFirst)
                    {
                        upMethod.Invoke(fixture.Window, new[] { RawContactEvent(palmId, "Up", 228, 168) });
                        Pump();
                        Check(!Field<bool>(fixture.Window, "_rawPalmActive")
                              && !Field<bool>(fixture.Window, "isPalmEraserActive"),
                            "Raw palm eraser remained active after the palm lifted");
                        Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 1,
                            "Lifting the Raw palm ended the finger stroke");
                        moveMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Move", 570, 315), 0L });
                        upMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Up", 570, 315) });
                        Pump();
                    }
                    else
                    {
                        upMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Up", 550, 310) });
                        Pump();
                        Check(Field<bool>(fixture.Window, "_rawPalmActive")
                              && Field<bool>(fixture.Window, "isPalmEraserActive"),
                            "Raw finger lift ended the still-active palm eraser");
                        Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 0,
                            "Raw finger stroke stayed active after lift");
                        Check(fixture.Canvas.Strokes.Count == strokesAfterErase + 1,
                            "Raw finger stroke did not commit while the palm was still erasing");
                        upMethod.Invoke(fixture.Window, new[] { RawContactEvent(palmId, "Up", 228, 168) });
                        Pump();
                    }

                    Check(fixture.Canvas.Strokes.Count == strokesAfterErase + 1,
                        "Simultaneous Raw palm erase and finger writing did not keep exactly one new stroke " +
                        $"(fingerFirst={fingerFirst}, palmLiftsFirst={palmLiftsFirst})");
                    Check(!fixture.Canvas.Strokes.Contains(fixture.Ink),
                        "The raw-erased stroke was restored after the finger committed");
                    Check(!Field<bool>(fixture.Window, "_rawPalmActive")
                          && !Field<bool>(fixture.Window, "isPalmEraserActive"),
                        "Raw palm state leaked after simultaneous palm/finger lift");
                    Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 0,
                        "Raw active stroke bookkeeping leaked after simultaneous palm/finger lift");
                    Check(Field<System.Collections.ICollection>(fixture.Window, "_rawContacts").Count == 0,
                        "Raw contact bookkeeping leaked after simultaneous palm/finger lift");
                    Check(!Field<bool>(fixture.Window, "_rawPalmGroupTracking"),
                        "Raw multi-contact palm grouping ran during multi-touch writing");
                    Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink,
                        "Canvas did not restore Raw writing mode after simultaneous palm/finger lift " +
                        $"(fingerFirst={fingerFirst}, palmLiftsFirst={palmLiftsFirst}, mode={fixture.Canvas.EditingMode})");
                    Check(fixture.Canvas.IsManipulationEnabled,
                        "Canvas manipulation state was not restored after simultaneous Raw palm/finger lift");
                }
                finally
                {
                    upMethod.Invoke(fixture.Window, new[] { RawContactEvent(palmId, "Up", 228, 168) });
                    upMethod.Invoke(fixture.Window, new[] { RawContactEvent(fingerId, "Up", 550, 310) });
                    Pump();
                }
            }
        }

        private static void AbortRawContactsAllowsNextStroke()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);

            var evType = typeof(TouchSuite.RawInput.ContactTracker.ContactEvent);
            var kindType = typeof(TouchSuite.RawInput.ContactTracker.Kind);
            object Contact(int id, string kind, float x, float y) => Activator.CreateInstance(evType, new object[]
            {
                id, Enum.Parse(kindType, kind), x, y, 4f, 4f, 0.5f, 4, 4
            });
            var downMethod = typeof(MainWindow).GetMethod("HandleRawContactDown", Members);
            var upMethod = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);

            // 工具切换/失活会调用 AbortAllActiveTouchInputs；之后第一笔必须能正常落墨。
            Call(fixture.Window, "AbortAllActiveTouchInputs");
            var before = fixture.Canvas.Strokes.Count;
            downMethod.Invoke(fixture.Window, new[] { Contact(21, "Down", 300, 220), 0L });
            upMethod.Invoke(fixture.Window, new[] { Contact(21, "Up", 300, 220) });
            Check(fixture.Canvas.Strokes.Count == before + 1,
                "Aborting raw contacts swallowed the next stroke");
        }

        private static void LineErasePreviewsUntilRelease()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByStroke);
            var previewLayer = new VisualCanvas { Opacity = 0.42, Visibility = Visibility.Collapsed };
            Set(fixture.Window, "StrokeErasePreviewLayer", previewLayer);
            var realtimeLayer = new Grid();
            var multithreadedLayer = new InkHostElement();
            Set(fixture.Window, "RealtimeInkLayer", realtimeLayer);
            Set(fixture.Window, "MultithreadedInkLayer", multithreadedLayer);
            Call(fixture.Window, "EraserOverlayCanvas_Loaded",
                new System.Windows.Controls.Canvas(), new RoutedEventArgs());
            var victim = new Stroke(new StylusPointCollection
            {
                new StylusPoint(300, 300), new StylusPoint(340, 300)
            });
            var untouched = new Stroke(new StylusPointCollection
            {
                new StylusPoint(300, 360), new StylusPoint(340, 360)
            });
            fixture.Canvas.Strokes.Add(victim);
            fixture.Canvas.Strokes.Add(untouched);

            Call(fixture.Window, "MarkStrokesForLineErase", new StrokeCollection { victim });
            Check(!fixture.Canvas.Strokes.Contains(victim),
                "Line erase left the hit stroke on the canvas instead of removing it immediately");
            Check(fixture.Canvas.Strokes.Contains(untouched),
                "Line erase removed an unrelated stroke");
            Check(Field<List<Stroke>>(fixture.Window, "_pendingLineEraseStrokes").Contains(victim),
                "Line erase did not queue the hit stroke for release");
            Check(Field<List<DrawingVisual>>(fixture.Window, "_pendingLineEraseVisuals").Count == 1,
                "Line erase did not build a semi-transparent preview visual");
            Check(previewLayer.Visuals.Count == 1 && previewLayer.Visibility == Visibility.Visible,
                "Line erase did not show the preview layer");
            Check(realtimeLayer.Visibility == Visibility.Collapsed
                  && multithreadedLayer.Visibility == Visibility.Collapsed,
                "Live ink layers could occlude the line-erase translucent preview");

            Call(fixture.Window, "FinalizePendingLineErase");
            Check(Field<List<Stroke>>(fixture.Window, "_pendingLineEraseStrokes").Count == 0,
                "Line erase preview was not finalized on release");
            Check(previewLayer.Visuals.Count == 0 && previewLayer.Visibility == Visibility.Collapsed,
                "Line erase left preview visuals after release");
            Check(realtimeLayer.Visibility == Visibility.Visible
                  && multithreadedLayer.Visibility == Visibility.Visible,
                "Line erase did not restore live ink layer visibility after release");

            var machine = Field<TimeMachine>(fixture.Window, "timeMachine");
            var history = machine.Undo();
            Check(history != null, "Line erase did not commit an undo entry");
            Call(fixture.Window, "ApplyHistoryToCanvas", history, null, null);
            Check(fixture.Canvas.Strokes.Contains(victim),
                "Undo did not restore the line-erased stroke");
        }

        private static void LineEraseRepeatsAcrossTouches()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByStroke);
            var previewLayer = new VisualCanvas { Opacity = 0.42, Visibility = Visibility.Collapsed };
            Set(fixture.Window, "StrokeErasePreviewLayer", previewLayer);

            var overlay = new System.Windows.Controls.Canvas
            {
                Width = fixture.Canvas.Width,
                Height = fixture.Canvas.Height,
                Background = Brushes.Transparent
            };
            ((Grid)fixture.Window.Content).Children.Add(overlay);
            Call(fixture.Window, "EraserOverlayCanvas_Loaded", overlay,
                new RoutedEventArgs(FrameworkElement.LoadedEvent, overlay));
            Set(fixture.Window, "isUsingStrokesEraser", true);
            Call(fixture.Window, "EnableEraserOverlay");
            fixture.Window.UpdateLayout();
            Pump();

            var victims = new List<Stroke>();
            for (int i = 0; i < 5; i++)
            {
                var stroke = new Stroke(new StylusPointCollection
                {
                    new StylusPoint(80, 90 + i * 40),
                    new StylusPoint(150, 90 + i * 40)
                });
                victims.Add(stroke);
                fixture.Canvas.Strokes.Add(stroke);
            }

            var machine = Field<TimeMachine>(fixture.Window, "timeMachine");
            for (int i = 0; i < victims.Count; i++)
            {
                double y = 90 + i * 40;
                var touch = new Contact(1301 + i, fixture.Canvas, new Point(100, y));
                touch.Down();
                Pump();
                touch.Move(new Point(140, y));
                Pump();

                Check(!fixture.Canvas.Strokes.Contains(victims[i]),
                    $"Line erase round {i + 1} did not remove the touched stroke immediately");
                Check(Field<List<Stroke>>(fixture.Window, "_pendingLineEraseStrokes").Contains(victims[i]),
                    $"Line erase round {i + 1} did not queue the erased stroke for history");
                Check(previewLayer.Visuals.Count > 0 && previewLayer.Visibility == Visibility.Visible,
                    $"Line erase round {i + 1} did not show the preview layer");

                touch.Up();
                Pump();
                Check(Field<List<Stroke>>(fixture.Window, "_pendingLineEraseStrokes").Count == 0,
                    $"Line erase round {i + 1} did not finalize history on release");
                Check(previewLayer.Visuals.Count == 0 && previewLayer.Visibility == Visibility.Collapsed,
                    $"Line erase round {i + 1} left preview visuals after release");
                Check(machine.Undo() != null,
                    $"Line erase round {i + 1} did not commit an undo entry");
            }
        }

        private static void PalmEraseRestoresLineEraseOverlay()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByStroke);
            var (overlay, previewLayer) = AttachLineEraseOverlay(fixture);

            // Simulate BeginPalmEraser's temporary mode switch and EndPalmEraser's restore.
            Set(fixture.Window, "palmEraserPreviousEditingMode", InkCanvasEditingMode.EraseByStroke);
            Set(fixture.Window, "_palmPreviousStrokeEraser", true);
            Set(fixture.Window, "_palmPreviousWidth", Field<double>(fixture.Window, "eraserWidth"));
            Set(fixture.Window, "_palmPreviousManipulation", fixture.Canvas.IsManipulationEnabled);
            Set(fixture.Window, "_changingPalmMode", true);
            try
            {
                Set(fixture.Window, "isPalmEraserActive", true);
                fixture.Canvas.EditingMode = InkCanvasEditingMode.None;
            }
            finally
            {
                Set(fixture.Window, "_changingPalmMode", false);
            }
            Set(fixture.Window, "isUsingStrokesEraser", false);
            Call(fixture.Window, "EndPalmEraser", true);

            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.EraseByStroke,
                "Palm erase did not restore line eraser mode");
            Check(Field<bool>(fixture.Window, "isUsingStrokesEraser"),
                "Palm erase did not restore the line eraser state");
            Check(overlay.IsHitTestVisible && overlay.Visibility == Visibility.Visible,
                "Palm erase left the eraser overlay disabled after restoring line eraser");

            var victim = new Stroke(new StylusPointCollection
            {
                new StylusPoint(80, 120),
                new StylusPoint(150, 120)
            });
            fixture.Canvas.Strokes.Add(victim);
            fixture.Window.UpdateLayout();
            Pump();

            var touch = new Contact(1501, fixture.Canvas, new Point(100, 120));
            touch.Down();
            Pump();
            touch.Move(new Point(140, 120));
            Pump();
            Check(!fixture.Canvas.Strokes.Contains(victim),
                "Line eraser stopped working after a palm erase session");
            Check(previewLayer.Visuals.Count > 0 && previewLayer.Visibility == Visibility.Visible,
                "Line eraser lost its translucent preview after a palm erase session");
            touch.Up();
            Pump();
            Check(Field<TimeMachine>(fixture.Window, "timeMachine").CanUndo,
                "Line erase after palm erase did not commit history");

            using var groupFixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByStroke);
            var (groupOverlay, groupPreviewLayer) = AttachLineEraseOverlay(groupFixture);
            Set(groupFixture.Window, "_palmGroupSavedMode", (InkCanvasEditingMode?)InkCanvasEditingMode.EraseByStroke);
            Set(groupFixture.Window, "_palmGroupSavedManipulation", true);
            Set(groupFixture.Window, "_changingPalmMode", true);
            try
            {
                Set(groupFixture.Window, "_palmGroupErasing", true);
                groupFixture.Canvas.EditingMode = InkCanvasEditingMode.None;
            }
            finally
            {
                Set(groupFixture.Window, "_changingPalmMode", false);
            }
            Call(groupFixture.Window, "CancelPalmGroup", true);

            Check(groupFixture.Canvas.EditingMode == InkCanvasEditingMode.EraseByStroke,
                "Palm group cancel did not restore line eraser mode");
            Check(groupOverlay.IsHitTestVisible && groupOverlay.Visibility == Visibility.Visible,
                "Palm group cancel left the line eraser overlay disabled");

            var groupVictim = new Stroke(new StylusPointCollection
            {
                new StylusPoint(80, 160),
                new StylusPoint(150, 160)
            });
            groupFixture.Canvas.Strokes.Add(groupVictim);
            groupFixture.Window.UpdateLayout();
            Pump();
            var groupTouch = new Contact(1502, groupFixture.Canvas, new Point(100, 160));
            groupTouch.Down();
            Pump();
            groupTouch.Move(new Point(140, 160));
            Pump();
            Check(groupPreviewLayer.Visuals.Count > 0
                  && groupPreviewLayer.Visibility == Visibility.Visible,
                "Palm group cancel broke the line eraser translucent preview");
            groupTouch.Up();
            Pump();
        }

        private static (System.Windows.Controls.Canvas Overlay, VisualCanvas Preview)
            AttachLineEraseOverlay(Fixture fixture)
        {
            var previewLayer = new VisualCanvas
            {
                Opacity = 0.42,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            Set(fixture.Window, "StrokeErasePreviewLayer", previewLayer);
            var overlay = new System.Windows.Controls.Canvas
            {
                Width = fixture.Canvas.Width,
                Height = fixture.Canvas.Height,
                Background = Brushes.Transparent
            };
            ((Grid)fixture.Window.Content).Children.Add(overlay);
            Call(fixture.Window, "EraserOverlayCanvas_Loaded", overlay,
                new RoutedEventArgs(FrameworkElement.LoadedEvent, overlay));
            Set(fixture.Window, "isUsingStrokesEraser", true);
            Call(fixture.Window, "EnableEraserOverlay");
            fixture.Window.UpdateLayout();
            Pump();
            return (overlay, previewLayer);
        }

        private static void ToolSwitchPreservesTimeMachineHistory()
        {
            foreach (var intermediate in new[]
                     {
                         (InkCanvasEditingMode.Select, "select"),
                         (InkCanvasEditingMode.EraseByPoint, "eraser")
                     })
            {
                using var fixture = new Fixture(TranslationSettings(),
                    intermediate.Item1, intermediate.Item2);
                InitializeToolbarState(fixture);
                var machine = Field<TimeMachine>(fixture.Window, "timeMachine");
                machine.CommitStrokeUserInputHistory(new StrokeCollection { fixture.Ink });
                Check(machine.CanUndo,
                    $"Tool switch fixture did not seed undo history ({intermediate.Item2})");

                Call(fixture.Window, "PenIcon_Click", null, null);
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink,
                    $"PenIcon_Click did not return to pen from {intermediate.Item2}");
                Check(machine.CanUndo,
                    $"Switching from {intermediate.Item2} back to pen cleared undo history");

                if (intermediate.Item2 == "eraser")
                {
                    Call(fixture.Window, "EraserIcon_Click", null, null);
                    Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.EraseByPoint,
                        "EraserIcon_Click did not enter area eraser mode");
                    Check(machine.CanUndo,
                        "Switching from pen to area eraser cleared undo history");
                }
            }
        }

        private static void EraserComponentTogglesSizePanel()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.Ink, "pen");
            InitializeToolbarState(fixture);
            var boardEraserPanel = MakePopup();
            var eraserPanel = MakePopup();
            Set(fixture.Window, "BoardEraserSizePanel", boardEraserPanel);
            Set(fixture.Window, "EraserSizePanel", eraserPanel);

            Call(fixture.Window, "EraserIcon_Click", null, null);
            Check(!AnimationsHelper.IsPopupTargetingOpen(boardEraserPanel)
                  && !AnimationsHelper.IsPopupTargetingOpen(eraserPanel),
                "Selecting the eraser opened its size panel before a second click");

            Call(fixture.Window, "EraserIcon_Click", null, null);
            Check(AnimationsHelper.IsPopupTargetingOpen(boardEraserPanel),
                "Second eraser click did not open the size panel");

            Call(fixture.Window, "EraserIcon_Click", null, null);
            Check(!AnimationsHelper.IsPopupTargetingOpen(boardEraserPanel),
                "Clicking the selected eraser again did not close its size panel");
        }

        private static void WhiteboardMenuRightClickToggles()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.Ink, "pen");
            InitializeToolbarState(fixture);
            var popup = MakePopup();
            Set(fixture.Window, "WhiteboardModeSelectionPopup", popup);
            var target = new Border { Width = 40, Height = 40, Background = Brushes.Transparent };
            ((Grid)fixture.Window.Content).Children.Add(target);
            fixture.Window.UpdateLayout();
            Pump();

            Call(fixture.Window, "ShowWhiteboardModeSelectionPopup", target);
            Check(AnimationsHelper.IsPopupTargetingOpen(popup),
                "Whiteboard context menu did not open");

            Call(fixture.Window, "ShowWhiteboardModeSelectionPopup", target);
            Check(!AnimationsHelper.IsPopupTargetingOpen(popup),
                "Second whiteboard context-menu click did not close it");
        }

        private static void LineErasePreviewRemainsVisibleAcrossGestures()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByStroke);
            var previewLayer = new VisualCanvas
            {
                Width = fixture.Canvas.Width,
                Height = fixture.Canvas.Height,
                Opacity = 0.42,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            ((Grid)fixture.Window.Content).Children.Add(previewLayer);
            Set(fixture.Window, "StrokeErasePreviewLayer", previewLayer);
            Call(fixture.Window, "EraserOverlayCanvas_Loaded",
                new System.Windows.Controls.Canvas(), new RoutedEventArgs());
            fixture.Window.UpdateLayout();
            Pump();

            for (int round = 0; round < 10; round++)
            {
                double y = 60 + round * 28;
                var first = MakeLineEraseStroke(y);
                var second = MakeLineEraseStroke(y + 10);
                fixture.Canvas.Strokes.Add(first);
                fixture.Canvas.Strokes.Add(second);

                Call(fixture.Window, "MarkStrokesForLineErase", new StrokeCollection { first });
                fixture.Window.UpdateLayout();
                Pump();
                Check(previewLayer.Visibility == Visibility.Visible,
                    $"Line erase preview layer stayed collapsed in round {round + 1}");
                Check(PreviewPixelHasInk(previewLayer, new Point(120, y)),
                    $"Line erase preview did not render the first stroke in round {round + 1}");

                Call(fixture.Window, "MarkStrokesForLineErase", new StrokeCollection { second });
                fixture.Window.UpdateLayout();
                Pump();
                Check(PreviewPixelHasInk(previewLayer, new Point(120, y + 10)),
                    $"Line erase preview did not render an additional stroke in round {round + 1}");

                Call(fixture.Window, "FinalizePendingLineErase");
                Check(previewLayer.Visibility == Visibility.Collapsed && previewLayer.Visuals.Count == 0,
                    $"Line erase preview did not clear after round {round + 1}");
            }
        }

        private static void LineEraseRecoversPreviewWhenOverlayWasDisabled()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByStroke);
            var (overlay, previewLayer) = AttachLineEraseOverlay(fixture);
            Call(fixture.Window, "DisableEraserOverlay");

            var victim = MakeLineEraseStroke(140);
            fixture.Canvas.Strokes.Add(victim);
            fixture.Window.UpdateLayout();
            Pump();

            var touch = new Contact(1601, fixture.Canvas, new Point(100, 140));
            touch.Down();
            Pump();
            Check(overlay.IsHitTestVisible && overlay.Visibility == Visibility.Visible,
                "InkCanvas touch fallback did not restore the eraser overlay");
            Check(!fixture.Canvas.Strokes.Contains(victim),
                "InkCanvas touch fallback left the stroke for native WPF erasure");
            Check(previewLayer.Visuals.Count > 0 && previewLayer.Visibility == Visibility.Visible,
                "InkCanvas touch fallback bypassed the translucent line-erase preview");

            touch.Move(new Point(140, 140));
            Pump();
            touch.Up();
            Pump();
            Check(previewLayer.Visuals.Count == 0 && previewLayer.Visibility == Visibility.Collapsed,
                "InkCanvas touch fallback left preview visuals after release");
            Check(Field<TimeMachine>(fixture.Window, "timeMachine").CanUndo,
                "InkCanvas touch fallback did not commit erase history");
        }

        private static Stroke MakeLineEraseStroke(double y) =>
            new Stroke(new StylusPointCollection
            {
                new StylusPoint(80, y),
                new StylusPoint(160, y)
            }, new DrawingAttributes
            {
                Width = 8,
                Height = 8,
                Color = Colors.Black,
                FitToCurve = false
            });

        private static bool PreviewPixelHasInk(Visual visual, Point point)
        {
            const int width = 800;
            const int height = 450;
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            int index = ((int)Math.Round(point.Y) * width + (int)Math.Round(point.X)) * 4;
            return pixels[index + 3] > 0;
        }

        private static void InitializeToolbarState(Fixture fixture)
        {
            Set(fixture.Window, "drawingAttributes", fixture.Canvas.DefaultDrawingAttributes);
            Set(fixture.Window, "GridTransparencyFakeBackground",
                new Grid { Background = Brushes.Transparent });
            Set(fixture.Window, "GridBackgroundCoverHolder", new Grid());
            Set(fixture.Window, "<ToggleSwitchDrawShapeBorderAutoHide>k__BackingField",
                new iNKORE.UI.WPF.Modern.Controls.ToggleSwitch { IsOn = false });
            Set(fixture.Window, "PenPalettePopupContent",
                new Ink_Canvas.Controls.PenPalettePopupContent());
            Set(fixture.Window, "BoardPenPalettePopupContent",
                new Ink_Canvas.Controls.PenPalettePopupContent());
            var stateType = typeof(MainWindow).GetNestedType("ModeToolState", Members);
            var states = Array.CreateInstance(stateType, 3);
            for (int i = 0; i < states.Length; i++)
                states.SetValue(Activator.CreateInstance(stateType, true), i);
            Set(fixture.Window, "_modeToolStates", states);
            var penIcon = new ToolbarImageButton { Background = Brushes.Transparent };
            typeof(MainWindow).GetProperty("Pen_Icon", Members).SetValue(fixture.Window, penIcon);
        }

        private static System.Windows.Controls.Primitives.Popup MakePopup()
        {
            var popup = new System.Windows.Controls.Primitives.Popup
            {
                AllowsTransparency = true,
                StaysOpen = true,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Custom,
                Child = new Border { Width = 120, Height = 80 }
            };
            return popup;
        }

        private static void ExternalGestureHistoryCommitsOnce()
        {
            var settings = TranslationSettings();
            settings.Gesture.IsEnableTwoFingerZoomBoard = true;
            using var fixture = new Fixture(settings);
            fixture.TrackHistory();

            Call(fixture.Window, "BeginExternalCanvasGestureHistory");
            var matrix = Matrix.Identity;
            matrix.ScaleAt(1.5, 1.5, 200, 150);
            // RawInput/WinRT 手势在应用矩阵期间会屏蔽逐帧历史记录。
            Set(fixture.Window, "_isApplyingCanvasGesture", true);
            try
            {
                Call(fixture.Window, "ApplyCanvasGestureTransformation", matrix, new Vector(1.5, 1.5), true, null);
            }
            finally
            {
                Set(fixture.Window, "_isApplyingCanvasGesture", false);
            }

            Check(Math.Abs(fixture.Ink.DrawingAttributes.Width * fixture.Ink.DrawingAttributes.StylusTipTransform.M11 - 6) < 0.01,
                "Raw/WinRT gesture did not preview the scaled ink thickness");

            Call(fixture.Window, "CommitExternalCanvasGestureHistory");
            Check(Math.Abs(fixture.Ink.DrawingAttributes.Width - 6) < 0.01,
                "Raw/WinRT gesture did not commit the scaled ink thickness");
            Check(fixture.Ink.DrawingAttributes.StylusTipTransform.IsIdentity,
                "Raw/WinRT gesture left a temporary tip transform on the stroke");

            var machine = Field<TimeMachine>(fixture.Window, "timeMachine");
            var history = machine.Undo();
            Check(history != null, "Raw/WinRT gesture did not commit an undo entry");
            Call(fixture.Window, "ApplyHistoryToCanvas", history, null, null);
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(200, 150),
                "Raw/WinRT gesture undo did not restore ink points");
            Check(Math.Abs(fixture.Ink.DrawingAttributes.Width - 4) < 0.01,
                "Raw/WinRT gesture undo did not restore ink thickness");
            Check(!machine.CanUndo, "Raw/WinRT gesture created more than one undo step");
        }

        private static void RealtimeStrokeModelerPredictsAndSchedulerFlushes()
        {
            var modeler = new RealtimeStrokeModeler();
            var modelerOut = new List<Point>();
            var predOut = new List<Point>();
            long freq = Stopwatch.Frequency;
            long step = Math.Max(1, freq / 120);
            long t0 = Stopwatch.GetTimestamp();
            modeler.Reset(100, 100, t0);
            for (int i = 1; i <= 6; i++)
            {
                modelerOut.Clear();
                modeler.Update(100 + i * 24, 100 + i * 6, t0 + step * i, modelerOut);
            }
            Check(modelerOut.Count > 0, "RealtimeStrokeModeler produced no smoothed points");
            int predCount = modeler.BuildPrediction(0.0, predOut);
            Check(predCount >= 2 && predOut[predOut.Count - 1].X > modelerOut[modelerOut.Count - 1].X,
                $"Prediction tail did not lead ahead of smoothed tip (predCount={predCount})");

            var sv = new StrokeVisual(new DrawingAttributes { Color = Colors.Red, Width = 4, Height = 4 });
            var canvas = new VisualCanvas();
            sv.SetVisualCanvas(canvas);
            sv.Stroke = new Stroke(new StylusPointCollection { new StylusPoint(100, 100), new StylusPoint(140, 110) });
            sv.SetPredictionPoints(predOut);
            RealtimeInkFrameScheduler.RequestRedraw(sv);
            RealtimeInkFrameScheduler.Flush();
            Check(canvas.Visuals.Count >= 2,
                $"RealtimeInkFrameScheduler.Flush did not immediately render stroke+prediction visuals (count={canvas.Visuals.Count})");
            sv.ClearPrediction();
            Check(sv.Stroke.StylusPoints.Count == 2,
                "Prediction visualization polluted committed Stroke.StylusPoints");
        }

        private static void RawInputToolbarDownSuppressedButCanvasDragContinuesOverToolbar()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.UseRawInputMouse = true;
            settings.Input.RawInputRealtimeSmoothing = false;
            settings.Input.ContinuousCanvasInput = false;
            using var fixture = new Fixture(settings);
            var bar = ((Ink_Canvas.Windows.FloatingToolbarWindow)Field<object>(fixture.Window, "_floatingToolbarWindow")).ViewboxFloatingBar;
            bar.Child = new Border { Width = 20, Height = 20, Background = Brushes.Black };
            fixture.Window.UpdateLayout();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);

            Point barScreen = fixture.Window.PointToScreen(new Point(790, 440));
            Point canvasScreen = fixture.Window.PointToScreen(new Point(150, 150));
            var evType = typeof(TouchSuite.RawInput.RawMouseInput.Event);
            var handleMouse = typeof(MainWindow).GetMethod("HandleRawMouseEvent", Members);

            object MakeEv(int pointerId, int x, int y, bool down, bool up, bool move, bool leftDown) =>
                Activator.CreateInstance(evType, new object[]
                {
                    IntPtr.Zero, pointerId, x, y, down, up, move, (ushort)0, 0u, leftDown, (ushort)0, 0, 0, false, false
                });

            // 1. Pressing on non-canvas toolbar area must be suppressed and not write even if dragged onto canvas,
            //    nor switch CommittedInkLayer into self-render mode while interacting with toolbar chrome.
            handleMouse.Invoke(fixture.Window, new[] { MakeEv(0, (int)Math.Round(barScreen.X), (int)Math.Round(barScreen.Y), true, false, false, true), 0L });
            Call(fixture.Window, "UpdateCommittedInkRendering");
            Check(!Field<bool>(fixture.Window, "_committedInkSelfRender"),
                "Toolbar-suppressed mouse press erroneously activated CommittedInkLayer self-render");
            handleMouse.Invoke(fixture.Window, new[] { MakeEv(0, (int)Math.Round(canvasScreen.X), (int)Math.Round(canvasScreen.Y), false, false, true, true), 0L });
            handleMouse.Invoke(fixture.Window, new[] { MakeEv(0, (int)Math.Round(canvasScreen.X), (int)Math.Round(canvasScreen.Y), false, true, false, false), 0L });
            Check(fixture.Canvas.Strokes.Count == 1,
                "Mouse press over toolbar started a stroke when dragging onto canvas");

            // 2. Pressing on canvas and dragging right onto/over toolbar area must continue writing through Up.
            Point overBarEnd = fixture.Window.PointToScreen(new Point(795, 445));
            handleMouse.Invoke(fixture.Window, new[] { MakeEv(0, (int)Math.Round(canvasScreen.X), (int)Math.Round(canvasScreen.Y), true, false, false, true), 0L });
            handleMouse.Invoke(fixture.Window, new[] { MakeEv(0, (int)Math.Round(barScreen.X), (int)Math.Round(barScreen.Y), false, false, true, true), 0L });
            handleMouse.Invoke(fixture.Window, new[] { MakeEv(0, (int)Math.Round(overBarEnd.X), (int)Math.Round(overBarEnd.Y), false, false, true, true), 0L });
            handleMouse.Invoke(fixture.Window, new[] { MakeEv(0, (int)Math.Round(overBarEnd.X), (int)Math.Round(overBarEnd.Y), false, true, false, false), 0L });
            Check(fixture.Canvas.Strokes.Count == 2,
                $"Canvas-initiated stroke did not commit after dragging over toolbar (count={fixture.Canvas.Strokes.Count})");
            var lastPoint = fixture.Canvas.Strokes[1].StylusPoints[fixture.Canvas.Strokes[1].StylusPoints.Count - 1];
            Check(lastPoint.X > 700,
                $"Canvas stroke stopped updating while dragging over toolbar (lastX={lastPoint.X:F1})");
        }

        private static void MultiMouseHandBackNotStolenByOtherCanvasMouse()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.UseRawInputMouse = true;
            settings.Input.MultiMouseWriting = true;
            using var fixture = new Fixture(settings);
            var bar = ((Ink_Canvas.Windows.FloatingToolbarWindow)Field<object>(fixture.Window, "_floatingToolbarWindow")).ViewboxFloatingBar;
            bar.Child = new Border { Width = 20, Height = 20, Background = Brushes.Black };
            fixture.Window.UpdateLayout();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);
            Set(fixture.Window, "_rawMultiMouseActive", true);
            Set(fixture.Window, "_rawMultiMouseLatched", true);
            Set(fixture.Window, "_rawSystemCursorHandedBack", true);
            Set(fixture.Window, "_rawHandBackPointerId", -1);
            Set(fixture.Window, "_rawLastMouseModeTick", Environment.TickCount64);

            Point canvasScreen = fixture.Window.PointToScreen(new Point(200, 200));
            var ev = new TouchSuite.RawInput.RawMouseInput.Event(
                IntPtr.Zero, 0, (int)Math.Round(canvasScreen.X), (int)Math.Round(canvasScreen.Y),
                Down: false, Up: false, Move: true, ButtonFlags: 0, Extra: 0, LeftDown: false);
            Call(fixture.Window, "HandleRawMouseEvent", ev, 0L);

            Check(Field<bool>(fixture.Window, "_rawSystemCursorHandedBack"),
                "Canvas mouse jitter stole the handed-back OS cursor away from the toolbar mouse");
            Check(Equals(Field<int?>(fixture.Window, "_rawHandBackPointerId"), -1),
                "Handed-back pointer ownership changed unexpectedly when another canvas mouse moved");
        }

        private static void BoothPenMouseUsesRawInputStack()
        {
            foreach (bool rawMouse in new[] { true, false })
            {
                var settings = TranslationSettings();
                settings.Input.UseRawInputStack = true;
                settings.Input.UseRawInputMouse = rawMouse;
                settings.Input.ContinuousCanvasInput = true;
                settings.Input.RawInputRealtimeSmoothing = false;

                using var fixture = new Fixture(settings, InkCanvasEditingMode.None, "pen");
                Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
                Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                Set(fixture.Window, "_rawInputInitialized", true);

                int strokesBefore = fixture.Canvas.Strokes.Count;
                Point downPoint = fixture.Window.PointToScreen(new Point(220, 180));
                Point movePoint = fixture.Window.PointToScreen(new Point(260, 200));
                Point upPoint = fixture.Window.PointToScreen(new Point(300, 220));
                var handleMouse = typeof(MainWindow).GetMethod("HandleRawMouseEvent", Members);

                object MakeEv(bool down, bool up, bool move, bool leftDown) =>
                    new TouchSuite.RawInput.RawMouseInput.Event(
                        IntPtr.Zero, 0,
                        (int)Math.Round((down ? downPoint : up ? upPoint : movePoint).X),
                        (int)Math.Round((down ? downPoint : up ? upPoint : movePoint).Y),
                        down, up, move, 0, 0u, leftDown, 0, 0, 0, false, false);

                handleMouse.Invoke(fixture.Window, new[] { MakeEv(true, false, false, true), 0L });
                handleMouse.Invoke(fixture.Window, new[] { MakeEv(false, false, true, true), 0L });
                handleMouse.Invoke(fixture.Window, new[] { MakeEv(false, true, false, false), 0L });
                Pump();

                Check(fixture.Canvas.Strokes.Count == strokesBefore + 1,
                    $"Video booth pen tool ignored RawInput mouse writing (rawMouse={rawMouse})");
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                    $"Video booth RawInput mouse writing re-enabled WPF InkCanvas (rawMouse={rawMouse})");
            }
        }

        private static void RawInputPenUsesCanvasPipelineAndPressure()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.UseRawInputMouse = false;
            settings.Input.RawInputRealtimeSmoothing = false;
            settings.Input.ContinuousCanvasInput = true;
            settings.Canvas.InkStyle = 2;
            settings.Canvas.DisablePressure = false;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);

            var downPen = typeof(MainWindow).GetMethod("HandleRawContactDownWithKind", Members);
            var move = typeof(MainWindow).GetMethod("HandleRawContactMove", Members);
            var up = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);
            int before = fixture.Canvas.Strokes.Count;

            downPen.Invoke(fixture.Window, new[] { RawContactEvent(71, "Down", 300, 220, 0.72f), 0L, true });
            move.Invoke(fixture.Window, new[] { RawContactEvent(71, "Move", 330, 232, 0.91f), 0L });
            move.Invoke(fixture.Window, new[] { RawContactEvent(71, "Move", 360, 245, 0.64f), 0L });

            var contacts = Field<System.Collections.IDictionary>(fixture.Window, "_rawContacts");
            var panState = contacts[71];
            Check(panState != null && Field<bool>(panState, "IsPen"),
                "RawInput pen down was not classified as a pen contact");
            Check(Field<bool>(fixture.Window, "_rawStackHasWriting")
                  && Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Contains(1000071),
                "RawInput pen did not enter the Raw canvas stroke pipeline");

            up.Invoke(fixture.Window, new[] { RawContactEvent(71, "Up", 360, 245, 0.64f) });
            Pump();

            Check(fixture.Canvas.Strokes.Count == before + 1,
                "RawInput pen did not commit exactly one canvas stroke");
            var committed = fixture.Canvas.Strokes[fixture.Canvas.Strokes.Count - 1];
            float min = committed.StylusPoints.Min(p => p.PressureFactor);
            float max = committed.StylusPoints.Max(p => p.PressureFactor);
            Check(min <= 0.65f && max >= 0.90f,
                $"RawInput pen pressure was not preserved ({min:F2}..{max:F2})");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink,
                "RawInput pen did not restore Ink editing mode after lift");
        }

        private static void RawInputPenTakesPriorityOverTouch()
        {
            foreach (bool fingerFirst in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Input.UseRawInputStack = true;
                settings.Input.RawInputRealtimeSmoothing = false;
                settings.Input.ContinuousCanvasInput = true;
                settings.Canvas.InkStyle = 2;
                settings.Gesture.IsEnableMultiTouchModeBoard = true;
                using var fixture = new Fixture(settings);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
                Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                Set(fixture.Window, "_rawInputInitialized", true);

                var downPen = typeof(MainWindow).GetMethod("HandleRawContactDownWithKind", Members);
                var downTouch = typeof(MainWindow).GetMethod("HandleRawContactDown", Members);
                var move = typeof(MainWindow).GetMethod("HandleRawContactMove", Members);
                var up = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);
                int before = fixture.Canvas.Strokes.Count;

                if (fingerFirst)
                {
                    downTouch.Invoke(fixture.Window, new[] { RawContactEvent(81, "Down", 500, 300), 0L });
                    move.Invoke(fixture.Window, new[] { RawContactEvent(81, "Move", 520, 310), 0L });
                }

                downPen.Invoke(fixture.Window, new[] { RawContactEvent(82, "Down", 300, 220, 0.8f), 0L, true });
                move.Invoke(fixture.Window, new[] { RawContactEvent(82, "Move", 340, 235, 0.75f), 0L });
                downTouch.Invoke(fixture.Window, new[] { RawContactEvent(81, "Down", 500, 300), 0L });
                move.Invoke(fixture.Window, new[] { RawContactEvent(81, "Move", 530, 320), 0L });

                var active = Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds");
                Check(active.Count == 1 && active.Contains(1000082),
                    $"RawInput pen did not exclusively own active stroke (fingerFirst={fingerFirst})");
                Check(!Field<bool>(fixture.Window, "_rawGestureActive"),
                    $"Touch contact started a gesture during RawInput pen writing (fingerFirst={fingerFirst})");

                up.Invoke(fixture.Window, new[] { RawContactEvent(82, "Up", 340, 235, 0.75f) });
                up.Invoke(fixture.Window, new[] { RawContactEvent(81, "Up", 530, 320) });
                Pump();

                Check(fixture.Canvas.Strokes.Count == before + 1,
                    $"RawInput pen/touch overlap committed the wrong stroke count (fingerFirst={fingerFirst})");
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink,
                    $"RawInput pen/touch overlap failed to restore Ink mode (fingerFirst={fingerFirst})");
            }
        }

        private static void RawInputPenAndTouchTrackersStayIsolated()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.RawInputRealtimeSmoothing = false;
            settings.Input.ContinuousCanvasInput = true;
            settings.Canvas.InkStyle = 2;
            settings.Canvas.DisablePressure = false;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);
            Set(fixture.Window, "_rawInputUsesHelper", true);
            Set(fixture.Window, "_rawContactTracker", new ContactTracker(800, 450));
            Set(fixture.Window, "_rawPenContactTracker", new ContactTracker(800, 450));

            var process = typeof(MainWindow).GetMethod("ProcessRawFrame", Members);
            int strokesBefore = fixture.Canvas.Strokes.Count;

            var penDown = new RawHidTouch.RawContact(
                0, false, 0, true, 500, 500, 1000, 1000, 0, 0, 0.72);
            process.Invoke(fixture.Window, new object[]
            {
                MakeRawHidFrame("PEN", 0x0D, 0x20, false, penDown),
                10L
            });

            var contacts = Field<System.Collections.IDictionary>(fixture.Window, "_rawContacts");
            object penState = contacts[500001];
            Check(penState != null && Field<bool>(penState, "IsPen"),
                "Raw pen frame did not allocate a pen-namespaced stable id");

            var touchDown = new RawHidTouch.RawContact(
                0, false, 0, true, 650, 500, 1000, 1000, 20, 20, 0.5);
            process.Invoke(fixture.Window, new object[]
            {
                MakeRawHidFrame("TOUCH", 0x0D, 0x04, false, touchDown),
                20L
            });

            // 触摸设备明确报 0 接触时，只能结束触摸轨迹，绝不能连带结束正在书写的笔。
            process.Invoke(fixture.Window, new object[]
            {
                MakeRawHidFrame("TOUCH", 0x0D, 0x04, true),
                30L
            });

            Check(contacts.Count == 1 && contacts.Contains(500001) && Field<bool>(penState, "StrokeActive"),
                "Touch count-zero frame terminated the active RawInput pen stroke");

            var penUp = new RawHidTouch.RawContact(
                0, false, 0, false, 500, 500, 1000, 1000, 0, 0, 0.72);
            process.Invoke(fixture.Window, new object[]
            {
                MakeRawHidFrame("PEN", 0x0D, 0x20, false, penUp),
                40L
            });
            Pump();

            Check(fixture.Canvas.Strokes.Count == strokesBefore + 1,
                "Isolated RawInput pen failed to commit exactly one stroke");
            Check(contacts.Count == 0,
                "RawInput contacts remained after both pen and touch lifted");

            // Verify 0x0D:0x01 (Digitizer) and 0x0D:0x02 (Pen) tablet frames also commit with pressure.
            foreach (ushort penUsage in new ushort[] { 0x01, 0x02 })
            {
                int tabletBefore = fixture.Canvas.Strokes.Count;
                var tabDown = new RawHidTouch.RawContact(
                    1, false, 0, true, 400, 400, 1000, 1000, 0, 0, 0.35);
                var tabMove = new RawHidTouch.RawContact(
                    1, false, 0, true, 460, 420, 1000, 1000, 0, 0, 0.85);
                var tabUp = new RawHidTouch.RawContact(
                    1, false, 0, false, 460, 420, 1000, 1000, 0, 0, 0.85);
                process.Invoke(fixture.Window, new object[]
                {
                    MakeRawHidFrame($"TAB_{penUsage:X2}", 0x0D, penUsage, false, tabDown),
                    50L
                });
                process.Invoke(fixture.Window, new object[]
                {
                    MakeRawHidFrame($"TAB_{penUsage:X2}", 0x0D, penUsage, false, tabMove),
                    60L
                });
                process.Invoke(fixture.Window, new object[]
                {
                    MakeRawHidFrame($"TAB_{penUsage:X2}", 0x0D, penUsage, false, tabUp),
                    70L
                });
                Pump();
                Check(fixture.Canvas.Strokes.Count == tabletBefore + 1,
                    $"RawInput tablet usage 0x0D:0x{penUsage:X2} failed to commit stroke");
                var tabStroke = fixture.Canvas.Strokes[fixture.Canvas.Strokes.Count - 1];
                Check(tabStroke.StylusPoints.Min(p => p.PressureFactor) <= 0.36f
                      && tabStroke.StylusPoints.Max(p => p.PressureFactor) >= 0.84f,
                    $"RawInput tablet usage 0x0D:0x{penUsage:X2} did not preserve pressure");
            }

            // Helper mode with zero pen devices must not swallow WPF stylus events.
            var canCapture = typeof(MainWindow).GetMethod("CanRawInputCapturePhysicalPen", Members);
            var penHandles = Field<HashSet<IntPtr>>(fixture.Window, "_rawPenDeviceHandles");
            penHandles.Clear();
            Set(fixture.Window, "_rawInputHelperClient", null);
            Check(!(bool)canCapture.Invoke(fixture.Window, null),
                "CanRawInputCapturePhysicalPen must be false in helper mode when no pen device exists");
            penHandles.Add(new IntPtr(0x201));
            Check((bool)canCapture.Invoke(fixture.Window, null),
                "CanRawInputCapturePhysicalPen must be true once a tablet pen handle is seen");
        }

        private static void RawInputRepeatedStrokesReleaseTransientState()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.RawInputRealtimeSmoothing = false;
            settings.Input.ContinuousCanvasInput = true;
            settings.Canvas.InkStyle = 2;
            settings.Canvas.DisablePressure = false;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            var committedLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "CommittedInkLayer", committedLayer);
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);

            var downPen = typeof(MainWindow).GetMethod("HandleRawContactDownWithKind", Members);
            var move = typeof(MainWindow).GetMethod("HandleRawContactMove", Members);
            var up = typeof(MainWindow).GetMethod("HandleRawContactUp", Members);
            int strokesBefore = fixture.Canvas.Strokes.Count;

            for (int i = 0; i < 250; i++)
            {
                int stableId = 10_000 + i;
                downPen.Invoke(fixture.Window, new[]
                {
                    RawContactEvent(stableId, "Down", 300, 220, 0.55f), 0L, true
                });
                move.Invoke(fixture.Window, new[]
                {
                    RawContactEvent(stableId, "Move", 320, 228, 0.7f), 0L
                });
                up.Invoke(fixture.Window, new[]
                {
                    RawContactEvent(stableId, "Up", 320, 228, 0.7f)
                });
            }
            Pump();
            Call(fixture.Window, "ReleaseCommittedInkVisualCacheIfIdle");

            Check(fixture.Canvas.Strokes.Count == strokesBefore + 250,
                "Repeated RawInput strokes did not all commit");
            Check(Field<System.Collections.ICollection>(fixture.Window, "_rawContacts").Count == 0,
                "Repeated RawInput strokes retained contact states");
            Check(Field<System.Collections.ICollection>(fixture.Window, "_rawModelers").Count == 0,
                "Repeated RawInput strokes retained smoothing modelers");
            var strokeVisuals = (System.Collections.ICollection)typeof(MainWindow)
                .GetProperty("StrokeVisualList", Members).GetValue(fixture.Window);
            var visualCanvases = (System.Collections.ICollection)typeof(MainWindow)
                .GetProperty("VisualCanvasList", Members).GetValue(fixture.Window);
            Check(strokeVisuals.Count == 0 && visualCanvases.Count == 0,
                "Repeated RawInput strokes retained live stroke visuals");
            Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 0
                  && Field<HashSet<int>>(fixture.Window, "_activeRealtimeTouchStrokeIds").Count == 0,
                "Repeated RawInput strokes retained active stroke ids");
            Check(Field<Dictionary<Stroke, DrawingGroup>>(
                    fixture.Window, "_committedStrokeVisuals").Count == 0
                  && committedLayer.Visuals.Count == 0,
                "Repeated RawInput strokes retained committed drawing visuals after idle release");
        }

        private static RawHidTouch.RawFrame MakeRawHidFrame(
            string tag, ushort usagePage, ushort usage, bool countZero,
            params RawHidTouch.RawContact[] contacts)
        {
            return new RawHidTouch.RawFrame(
                0, 1, countZero, contacts, 0, tag, contacts.Length,
                new IntPtr(usage == 0x20 ? 0x101 : 0x102),
                RawInputDeviceUsage.Encode(tag, usagePage, usage));
        }

        private static void MouseCursorDefaultsAndCustomOverride()
        {
            var settings = new Settings();
            Check(settings.Canvas.MouseCursorType == 0,
                "Mouse cursor must default to the system pointer");
            Check(!MainWindow.ShouldUseCustomMouseCursor(settings, out _),
                "Default mouse cursor was unexpectedly treated as custom");

            settings.Canvas.MouseCursorType = 1;
            settings.Canvas.CustomMouseCursorPath = @"C:\cursors\custom.cur";
            Check(MainWindow.ShouldUseCustomMouseCursor(settings, out string path)
                  && path == settings.Canvas.CustomMouseCursorPath,
                "Custom mouse cursor setting was not selected");

            var dotAttributes = new DrawingAttributes { Width = 2.5, Height = 2.5 };
            Check(Math.Abs(MainWindow.ResolvePenCursorDotDiameter(dotAttributes) - 5.0) < 0.001,
                "Thin pen cursor dot must keep the 5 DIP minimum diameter");
            dotAttributes.Width = 24;
            dotAttributes.Height = 24;
            Check(Math.Abs(MainWindow.ResolvePenCursorDotDiameter(dotAttributes) - 24.0) < 0.001,
                "Pen cursor dot diameter must follow the brush width");

            string encoded = RawInputDeviceUsage.Encode(@"\\?\HID#PEN", 0x0D, 0x20);
            Check(RawInputDeviceUsage.TryDecode(encoded, out ushort page, out ushort usage, out string plain)
                  && page == 0x0D && usage == 0x20 && plain == @"\\?\HID#PEN"
                  && RawInputDeviceUsage.Strip(encoded) == @"\\?\HID#PEN",
                "RawInput helper usage annotation did not round-trip");

            Check(RawInputDeviceUsage.IsPenUsage(0x0D, 0x01)
                  && RawInputDeviceUsage.IsPenUsage(0x0D, 0x02)
                  && RawInputDeviceUsage.IsPenUsage(0x0D, 0x20)
                  && !RawInputDeviceUsage.IsPenUsage(0x0D, 0x04),
                "RawInputDeviceUsage.IsPenUsage must match 0x01/0x02/0x20 and exclude touch");

            var cursorSettings = TranslationSettings();
            cursorSettings.Canvas.MouseCursorType = 0;
            using var cursorFixture = new Fixture(cursorSettings);
            cursorFixture.Canvas.EditingMode = InkCanvasEditingMode.Ink;
            cursorFixture.Window.SetCursorBasedOnEditingMode(cursorFixture.Canvas);
            Check(cursorFixture.Canvas.UseCustomCursor
                  && cursorFixture.Canvas.ForceCursor
                  && cursorFixture.Canvas.Cursor == Cursors.Arrow,
                "Default pen mode cursor must explicitly use Arrow to prevent WPF's 1px dot cursor");

            int packedCounts = RawInputDeviceUsage.PackHelperDeviceCounts(3, 2);
            Check(RawInputDeviceUsage.UnpackHelperTouchDeviceCount(packedCounts) == 3
                  && RawInputDeviceUsage.UnpackHelperPenDeviceCount(packedCounts) == 2,
                "RawInput helper touch/pen counts did not round-trip");
        }

        private static void LegacyCursorAndOriginalIconMigrations()
        {
            var previous = SettingsManager.Settings;
            try
            {
                var settings = new Settings
                {
                    CursorSettingsMigrated = false,
                    ToolbarOriginalIconDefaultMigrated = false
                };
                settings.Canvas.IsShowCursor = true;
                settings.Canvas.PenCursorType = 2;
                settings.Canvas.CustomPenCursorPath = @"C:\cursors\legacy.cur";
                settings.Appearance.ToolbarIconStyle = 0;
                SettingsManager.Settings = settings;

                Check(SettingsManager.MigrateCursorSettings()
                      && settings.Canvas.MouseCursorType == 1
                      && settings.Canvas.CustomMouseCursorPath == @"C:\cursors\legacy.cur",
                    "Legacy custom pen cursor was not migrated to custom mouse cursor");
                Check(SettingsManager.MigrateToolbarOriginalIconDefault()
                      && settings.Appearance.ToolbarIconStyle == 2
                      && settings.ToolbarOriginalIconDefaultMigrated,
                    "Legacy default outline toolbar icons were not migrated to original icons");
                Check(!SettingsManager.MigrateCursorSettings()
                      && !SettingsManager.MigrateToolbarOriginalIconDefault(),
                    "Cursor/toolbar default migrations were not one-shot");

                var fresh = new Settings();
                Check(fresh.Appearance.ToolbarIconStyle == 2,
                    "Fresh settings must default to original toolbar icons");
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        // Initialize the WPF base only, without starting the app's hardware, plugins or background services.
        private sealed class Fixture : IDisposable
        {
            public MainWindow Window { get; }
            public WpfInkCanvas Canvas { get; }
            public Stroke Ink { get; }
            public Image Image { get; }
            public Contact First { get; private set; }
            public Contact Second { get; private set; }
            private int _nextContactId = 100;

            public Fixture(Settings settings, InkCanvasEditingMode editingMode = InkCanvasEditingMode.Ink,
                string toolMode = null)
            {
                SettingsManager.Settings = settings;
                Window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
                var initialize = new DynamicMethod("InitializeGestureWindow", typeof(void), new[] { typeof(MainWindow) },
                    typeof(CanvasGestureTests).Module, true);
                var il = initialize.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, typeof(Window).GetConstructor(Type.EmptyTypes));
                il.Emit(OpCodes.Ret);
                ((Action<MainWindow>)initialize.CreateDelegate(typeof(Action<MainWindow>)))(Window);
                foreach (var field in typeof(MainWindow).GetFields(Members))
                {
                    var type = field.FieldType;
                    if (field.GetValue(Window) == null && type.IsGenericType &&
                        new[] { typeof(Dictionary<,>), typeof(List<>), typeof(HashSet<>) }.Contains(type.GetGenericTypeDefinition()))
                        field.SetValue(Window, Activator.CreateInstance(type));
                }
                var tracker = typeof(MainWindow).GetField("_palmGroupTracker", Members);
                tracker.SetValue(Window, Activator.CreateInstance(tracker.FieldType, true));
                var rawTracker = typeof(MainWindow).GetField("_rawPalmGroupTracker", Members);
                rawTracker.SetValue(Window, Activator.CreateInstance(rawTracker.FieldType, true));
                var root = new Grid();
                Canvas = new WpfInkCanvas { Width = 800, Height = 450, Background = Brushes.Transparent,
                    EditingMode = editingMode, IsManipulationEnabled = true, ClipToBounds = false };
                var bar = new Viewbox { Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom };
                root.Children.Add(Canvas);
                root.Children.Add(bar);
                Window.Width = 800;
                Window.Height = 450;
                Window.Left = -10000;
                Window.Top = -10000;
                Window.WindowStyle = WindowStyle.None;
                Window.ShowInTaskbar = false;
                Window.ShowActivated = false;
                Window.Content = root;
                Set(Window, "inkCanvas", Canvas);
                var springField = typeof(MainWindow).GetField("_floatingBarWindowSpring", Members);
                springField.SetValue(Window, Activator.CreateInstance(springField.FieldType, true));
                var floatingToolbarWindow = FormatterServices.GetUninitializedObject(
                    typeof(Ink_Canvas.Windows.FloatingToolbarWindow));
                Set(floatingToolbarWindow, "ViewboxFloatingBar", bar);
                Set(Window, "_floatingToolbarWindow", floatingToolbarWindow);
                typeof(MainWindow).GetProperty("FloatingBarTargetMargin", Members)
                    .SetValue(Window, new Thickness(780, 430, 0, 0));
                Set(Window, "BlackboardUIGridForInkReplay", new Grid());
                Set(Window, "InkCanvasGridForInkReplay", root);
                Set(Window, "GridInkCanvasSelectionCover", new Grid { Visibility = Visibility.Collapsed });
                Set(Window, "GridBackgroundCover", new Grid());
                Set(Window, "_currentMode", 1);
                Set(Window, "_currentToolMode",
                    toolMode ?? (editingMode == InkCanvasEditingMode.Select ? "select" : "pen"));
                Set(Window, "_currentWhiteboardIndex", 1);
                Set(Window, "frozenPages", new bool[101]);
                Set(Window, "pageLastUserInkMutationUtc", new DateTime[101]);
                Set(Window, "lastTouchDownStrokeCollection", new StrokeCollection());
                Set(Window, "lastInkCanvasEditingMode", editingMode);
                Set(Window, "BoundsWidth", settings.Startup.IsEnableNibMode ? 10 : 30);
                Set(Window, "timeMachine", new TimeMachine());
                foreach (var entry in new[]
                {
                    (UIElement.PreviewTouchDownEvent, "InkCanvas_PreviewTouchDown"),
                    (UIElement.PreviewTouchMoveEvent, "InkCanvas_PreviewTouchMove"),
                    (UIElement.PreviewTouchUpEvent, "InkCanvas_PreviewTouchUp"),
                    (UIElement.TouchDownEvent, "Main_Grid_TouchDown"),
                    (UIElement.TouchMoveEvent, "inkCanvas_TouchMove")
                }) Bind(entry.Item1, entry.Item2, typeof(EventHandler<TouchEventArgs>));
                Bind(UIElement.ManipulationStartingEvent, "InkCanvas_ManipulationStarting", typeof(EventHandler<ManipulationStartingEventArgs>));
                Bind(UIElement.ManipulationDeltaEvent, "Main_Grid_ManipulationDelta", typeof(EventHandler<ManipulationDeltaEventArgs>));
                Bind(UIElement.ManipulationCompletedEvent, "Main_Grid_ManipulationCompleted", typeof(EventHandler<ManipulationCompletedEventArgs>));
                Ink = new Stroke(new StylusPointCollection { new StylusPoint(200, 150), new StylusPoint(240, 170) },
                    new DrawingAttributes { Width = 4, Height = 4 });
                Canvas.Strokes.Add(Ink);
                Image = new Image { Width = 20, Height = 20, IsHitTestVisible = false };
                Canvas.Children.Add(Image);
                Window.Show();
                root.UpdateLayout();
                Pump();
            }

            private void Bind(RoutedEvent routedEvent, string method, Type handlerType) =>
                Canvas.AddHandler(routedEvent, Delegate.CreateDelegate(handlerType, Window,
                    typeof(MainWindow).GetMethod(method, Members)));

            public void Begin(Point first, Point second)
            {
                First = new Contact(++_nextContactId, Canvas, first);
                Second = new Contact(++_nextContactId, Canvas, second);
                First.Down();
                Pump();
                Second.Down();
                Pump();
            }

            public void MovePair(Point first, Point second)
            {
                First.Position = first;
                Second.Position = second;
                First.ReportPosition();
                Second.ReportPosition();
                Pump();
            }

            public void Translate()
            {
                Begin(new Point(300, 220), new Point(500, 220));
                for (int i = 1; i <= 4; i++)
                    MovePair(new Point(300 + 10 * i, 220 + 5 * i), new Point(500 + 10 * i, 220 + 5 * i));
                End();
            }

            public void End()
            {
                First?.Up();
                Second?.Up();
                Pump();
            }

            public void TrackHistory()
            {
                Field<Dictionary<Stroke, StylusPointCollection>>(Window, "StrokeInitialHistory")[Ink] = Ink.StylusPoints.Clone();
                var flags = Field<Dictionary<Guid, List<Stroke>>>(Window, "DrawingAttributesHistoryFlag");
                foreach (var id in new[] { DrawingAttributeIds.Color, DrawingAttributeIds.DrawingFlags,
                    DrawingAttributeIds.IsHighlighter, DrawingAttributeIds.StylusHeight, DrawingAttributeIds.StylusTip,
                    DrawingAttributeIds.StylusTipTransform, DrawingAttributeIds.StylusWidth })
                    flags[id] = new List<Stroke>();
                Ink.StylusPointsChanged += (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), Window,
                    typeof(MainWindow).GetMethod("Stroke_StylusPointsChanged", Members));
                Ink.DrawingAttributesChanged += (PropertyDataChangedEventHandler)Delegate.CreateDelegate(
                    typeof(PropertyDataChangedEventHandler), Window,
                    typeof(MainWindow).GetMethod("Stroke_DrawingAttributesChanged", Members));
            }

            public void Dispose()
            {
                End();
                Call(Window, "CancelPalmGroup", true);
                Window.Close();
            }
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        private sealed class Contact : TouchDevice
        {
            private readonly WpfInkCanvas _canvas;
            private TouchAction _action;
            private bool _active;
            private Point[] _intermediatePoints = Array.Empty<Point>();
            public Point Position { get; set; }
            public Size ContactSize { get; set; } = new Size(8, 8);
            public Contact(int id, WpfInkCanvas canvas, Point point) : base(id) { _canvas = canvas; Position = point; }
            public void Down()
            {
                SetActiveSource(PresentationSource.FromVisual(_canvas));
                Activate();
                _active = true;
                _action = TouchAction.Down;
                ReportDown();
            }
            public void Move(Point point, params Point[] intermediatePoints)
            {
                Position = point;
                _intermediatePoints = intermediatePoints ?? Array.Empty<Point>();
                try { ReportPosition(); }
                finally { _intermediatePoints = Array.Empty<Point>(); }
            }
            public void ReportPosition() { _action = TouchAction.Move; ReportMove(); }
            public void Up() => Up(Position);
            public void Up(Point finalPoint, params Point[] intermediatePoints)
            {
                if (!_active) return;
                Position = finalPoint;
                _intermediatePoints = intermediatePoints ?? Array.Empty<Point>();
                _action = TouchAction.Up;
                try { ReportUp(); }
                finally
                {
                    _intermediatePoints = Array.Empty<Point>();
                    Deactivate();
                    _active = false;
                }
            }
            private TouchPoint CreateTouchPoint(IInputElement relativeTo, Point position)
            {
                var root = PresentationSource.FromVisual(_canvas)?.RootVisual as UIElement ?? _canvas;
                var point = relativeTo is UIElement element ? root.TranslatePoint(position, element) : position;
                return new TouchPoint(this, point, new Rect(point, ContactSize), _action);
            }
            public override TouchPoint GetTouchPoint(IInputElement relativeTo) =>
                CreateTouchPoint(relativeTo, Position);
            public override TouchPointCollection GetIntermediateTouchPoints(IInputElement relativeTo)
            {
                var points = new TouchPointCollection();
                foreach (var sample in _intermediatePoints)
                    points.Add(CreateTouchPoint(relativeTo, sample));
                return points;
            }
        }
    }
}
