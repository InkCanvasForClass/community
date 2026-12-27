using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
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
using Ink_Canvas.Controls.Toolbar.BoardToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.Ink.Gpu;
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
                    PenGestureMenuSelectsMultiTouchWritingOrTwoFingerGesture, TranslationInEditingModes,
                    IndependentSceneSwitches, GestureMenuPoliciesAgreeAcrossInputStacks,
                    GpuPenModeHonorsGestureMenuWithoutRebuildingScene,
                    GpuZoomSettlesCrispSurfaceAndKeepsPreviewWarm,
                    GpuContinuousZoomDefersBitmapRefresh,
                    GpuContinuousWheelZoomDefersBitmapRefresh,
                    DcompBitmapGenerationsRefreshAfterScaleSettle,
                    GpuDcompZoomInUnloadsOldTileLevel,
                    GpuLongZoomRebasesPreviewBitmap,
                    GpuExtremeWheelZoomRoundTripPreservesHighlighter,
                    GpuPurePanKeepsBitmapWithoutVectorRefresh,
                    GpuSmallSceneKeepsExactVectorPreview,
                    AnnotationGestureToMultiTouchWritingSettlesDryInk,
                    GpuUndoThenMultiTouchWritingUsesUndoSurface,
                    SelectionToolbarTracksDeferredGpuPreview,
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
                    RawInputUiTouchDoesNotCreateCanvasContact,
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
                    FloatingBarPointerDragTracksWithoutOvershootAndIsolatesSuppression,
                    SelectedInkHighlightAndTwoFingerGesturePolicies,
                    SelectionSupportsLassoAndRectangleModes,
                    SelectionBoxObbRotationUniformCornersEdgeStretchAndDeviceHandles,
                    SelectionTwoFingerZoomFollowedBySingleFingerMoveDoesNotSnapBack,
                    RawInputGestureResumesAfterSingleFingerLift,
                    RawInputTwoFingerPanStaysTranslationOnly,
                    RawInputPenStylusUpSkipsBothHandlersAndClearsState,
                    PenWetToDryHandoffStabilityRules,
                    InkeysBrushTipAndDeviceWidthModes,
                    StylusScrollPanningRules,
                    LegacyCursorAndOriginalIconMigrations,
                    MultiTouchPalmEraseAndWriteRaw,
                    RawPenGestureMenuSelectsMultiTouchWritingOrTwoFingerGesture,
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
                    LineEraseRecoversPreviewWhenOverlayWasDisabled,
                    WhiteboardExitAfterLassoPreservesDesktopAnnotationRoutingAndVisibility,
                    CursorModeSelectionClearRefreshesHitThrough,
                    BoardChromeIsHostedInOverlayWindowWithoutDCompExclusion,
                    WhiteboardUsesMainWindowDCompAndNativeLasso,
                    VideoBoothExitAfterLassoAndEraserRestoresCleanWhiteboardAndDesktopState,
                    EnteringWhiteboardAfterBoothDesktopExitRestoresBoardToolbar })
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

        private static void PenGestureMenuSelectsMultiTouchWritingOrTwoFingerGesture()
        {
            foreach (bool runtimeMultiTouch in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchModeBoard = true;
                settings.Gesture.IsEnableTwoFingerTranslateBoard = true;
                settings.Gesture.IsEnableTwoFingerZoomBoard = true;
                settings.Gesture.IsEnableTwoFingerRotationBoard = true;
                using var fixture = new Fixture(settings);
                Set(fixture.Window, "isInMultiTouchMode", runtimeMultiTouch);
                Check(!(bool)Call(fixture.Window, "CanUseCanvasTwoFingerGesture"),
                    $"Multi-touch writing menu must suppress two-finger gestures (runtime={runtimeMultiTouch})");
                var before = fixture.Ink.StylusPoints[0].ToPoint();
                fixture.Begin(new Point(300, 220), new Point(500, 220));
                fixture.MovePair(new Point(320, 230), new Point(520, 230));
                Check(fixture.Canvas.Strokes.Count == 1 && !Field<bool>(fixture.Window, "_canvasGestureOwnsTouchInput"),
                    "Multi-touch writing must not enter the canvas gesture state");
                Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 2,
                    $"Multi-touch writing must keep both touch strokes active (runtime={runtimeMultiTouch})");
                fixture.End();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), before,
                    "Multi-touch writing unexpectedly transformed existing ink");
                Check(fixture.Canvas.Strokes.Count == 3,
                    $"Multi-touch writing must commit two independent strokes, got {fixture.Canvas.Strokes.Count - 1}");
            }

            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchModeBoard = false;
                settings.Gesture.IsEnableTwoFingerTranslateBoard = true;
                settings.Gesture.IsEnableTwoFingerZoomBoard = false;
                settings.Gesture.IsEnableTwoFingerRotationBoard = false;
                using var fixture = new Fixture(settings);
                Check((bool)Call(fixture.Window, "CanUseCanvasTwoFingerGesture"),
                    "Two-finger gesture menu must remain available in pen mode");
                fixture.Translate();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170),
                    "Two-finger gesture menu did not transform existing ink");
                Check(fixture.Canvas.Strokes.Count == 1,
                    "Two-finger gesture committed temporary handwriting strokes");
            }
        }

        private static void GestureMenuPoliciesAgreeAcrossInputStacks()
        {
            var settings = new Settings();
            settings.Gesture.IsEnableMultiTouchModeBoard = false;
            settings.Gesture.IsEnableTwoFingerTranslateBoard = true;
            settings.Gesture.IsEnableTwoFingerZoomBoard = false;
            settings.Gesture.IsEnableTwoFingerRotationBoard = false;
            settings.Gesture.IsEnableTwoFingerTranslate = false;
            settings.Gesture.IsEnableTwoFingerZoom = false;
            settings.Gesture.IsEnableTwoFingerRotation = false;
            using var fixture = new Fixture(settings);

            Check((bool)Call(fixture.Window, "CanUseCanvasTwoFingerGesture")
                  && (bool)Call(fixture.Window, "ResolveTwoFingerGestureAllowed"),
                "WPF and WinRT must both allow the selected board two-finger gesture in pen mode");

            settings.Gesture.IsEnableMultiTouchModeBoard = true;
            Check(!(bool)Call(fixture.Window, "CanUseCanvasTwoFingerGesture")
                  && !(bool)Call(fixture.Window, "ResolveTwoFingerGestureAllowed"),
                "WPF and WinRT must both suppress two-finger gestures on the multi-touch writing tab");

            settings.Gesture.IsEnableMultiTouchModeBoard = false;
            settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
            settings.Gesture.IsEnableTwoFingerTranslate = true;
            Check(!(bool)Call(fixture.Window, "CanUseCanvasTwoFingerGesture")
                  && !(bool)Call(fixture.Window, "ResolveTwoFingerGestureAllowed"),
                "Desktop two-finger switches must not leak into board pen mode");

            settings.Gesture.IsEnableTwoFingerTranslate = false;
            settings.Gesture.IsEnableTwoFingerTranslateBoard = true;
            Set(fixture.Window, "isInMultiTouchMode", true);
            Check(!(bool)Call(fixture.Window, "CanUseCanvasTwoFingerGesture")
                  && !(bool)Call(fixture.Window, "ResolveTwoFingerGestureAllowed"),
                "Runtime multi-touch state must suppress two-finger gestures even before settings sync");
        }

        private static void GpuPenModeHonorsGestureMenuWithoutRebuildingScene()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            try
            {
                var gestureSettings = TranslationSettings();
                gestureSettings.Gesture.IsEnableMultiTouchModeBoard = false;
                gestureSettings.Gesture.IsEnableTwoFingerTranslateBoard = true;
                gestureSettings.Gesture.IsEnableTwoFingerZoomBoard = true;
                gestureSettings.Gesture.IsEnableTwoFingerRotationBoard = false;
                using (var fixture = new Fixture(gestureSettings))
                {
                    var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                    Check(host != null && host.IsActive, "GPU host attach failed for pen gesture test");
                    Set(fixture.Window, "_gpuInkHost", host);
                    try
                    {
                        host.FlushNow();
                        host.WarmPreviewCache();
                        long sceneBuilds = host.Engine.SceneCacheBuildCount;
                        var original = fixture.Ink.StylusPoints[0].ToPoint();
                        fixture.Begin(new Point(300, 220), new Point(500, 220));
                        Check(Field<bool>(fixture.Window, "_canvasGestureOwnsTouchInput"),
                            "Pen mode two-finger menu did not enter the canvas gesture");
                        for (int i = 1; i <= 8; i++)
                        {
                            fixture.MovePair(new Point(300 + i * 10, 220 + i * 5),
                                new Point(500 + i * 10, 220 + i * 5));
                            host.FlushPendingIfNotBatched();
                        }
                        Check(host.HasPreviewTransform,
                            "Pen mode two-finger gesture did not use the GPU preview transform");
                        Check(host.Engine.SceneCacheBuildCount == sceneBuilds,
                            "Pen mode two-finger gesture frames rebuilt the GPU scene cache");
                        Near(fixture.Ink.StylusPoints[0].ToPoint(), original,
                            "Pen mode gesture mutated stroke points before release");
                        fixture.End();
                        host.FlushPendingIfNotBatched();
                        Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(280, 190),
                            "Pen mode two-finger gesture did not commit its transform");
                        Check(!host.HasPreviewTransform,
                            "Pen mode gesture left the GPU preview transform active after release");
                    }
                    finally
                    {
                        host?.Dispose();
                    }
                }

                var multiSettings = TranslationSettings();
                multiSettings.Gesture.IsEnableMultiTouchModeBoard = true;
                multiSettings.Gesture.IsEnableTwoFingerTranslateBoard = true;
                multiSettings.Gesture.IsEnableTwoFingerZoomBoard = true;
                using (var fixture = new Fixture(multiSettings))
                {
                    var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                    Check(host != null && host.IsActive, "GPU host attach failed for multi-touch writing test");
                    Set(fixture.Window, "_gpuInkHost", host);
                    try
                    {
                        host.FlushNow();
                        host.WarmPreviewCache();
                        fixture.Begin(new Point(300, 220), new Point(500, 220));
                        fixture.MovePair(new Point(320, 230), new Point(520, 230));
                        Check(!Field<bool>(fixture.Window, "_canvasGestureOwnsTouchInput")
                              && !host.HasPreviewTransform,
                            "Multi-touch writing tab incorrectly started a canvas gesture preview");
                        Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 2,
                            "Multi-touch writing tab did not keep two independent GPU writing strokes");
                        if (host.UsingDirectComposition)
                        {
                            Check(Field<bool>(host, "_dcompLiveOverlayActive")
                                  && Field<bool>(fixture.Window, "_dcompLiveInkWpfSuppressed"),
                                "Multi-touch writing did not hand wet ink to the DComp live overlay");
                        }
                        fixture.End();
                        Check(fixture.Canvas.Strokes.Count == 3,
                            "Multi-touch writing tab did not commit both strokes on the GPU path");
                        if (host.UsingDirectComposition)
                        {
                            Check(!Field<bool>(host, "_dcompLiveOverlayActive")
                                  && !Field<bool>(fixture.Window, "_dcompLiveInkWpfSuppressed"),
                                "DComp live wet ink did not release after both strokes committed");
                        }
                    }
                    finally
                    {
                        host?.Dispose();
                    }
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
            }
        }

        private static void GpuZoomSettlesCrispSurfaceAndKeepsPreviewWarm()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            try
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchModeBoard = false;
                settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
                settings.Gesture.IsEnableTwoFingerZoomBoard = true;
                settings.Gesture.IsEnableTwoFingerRotationBoard = false;
                using var fixture = new Fixture(settings);
                for (int i = 0; i < 5000; i++)
                {
                    fixture.Ink.StylusPoints.Add(new StylusPoint(
                        200 + i % 200,
                        150 + i % 100));
                }
                var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive, "GPU host attach failed for crisp zoom test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    host.WarmPreviewCache();
                    long sceneBuildsBefore = host.Engine.SceneCacheBuildCount;

                    fixture.Begin(new Point(300, 220), new Point(500, 220));
                    fixture.MovePair(new Point(280, 220), new Point(520, 220));
                    host.FlushPendingIfNotBatched();
                    bool dcomp = host.UsingDirectComposition;
                    if (dcomp)
                    {
                        Check(host.HasPreviewTransform
                              && Field<bool>(host, "_dcompTexturePreviewActive")
                              && !Field<bool>(host, "_dcompVisualPreviewActive")
                              && host.Engine.DirectCompositionVisualTransform == System.Numerics.Matrix3x2.Identity
                              && host.VisualTransform == null,
                            "DComp zoom gesture did not use app-GPU texture resampling");
                    }
                    else
                    {
                        Check(host.HasPreviewTransform
                              && (Field<bool>(host, "_showingWorldPreview")
                                  || Field<bool>(host, "_showingViewportPreview")),
                            "Zoom gesture did not use a cached visual preview");
                    }
                    Check(host.Engine.SceneCacheBuildCount == sceneBuildsBefore,
                        "Zoom gesture frames rebuilt the exact GPU scene");

                    fixture.End();
                    Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(160, 136),
                        "Zoom gesture did not commit scaled stroke coordinates");
                    if (dcomp)
                    {
                        Check(!Field<bool>(host, "_dcompTexturePreviewActive")
                              && Field<bool>(host, "_heldDcompTexturePreview")
                              && !Field<bool>(host, "_dcompVisualPreviewActive")
                              && host.VisualTransform == null,
                            "DComp zoom release must hold the preview bitmap until the vector refresh completes");
                    }
                    else
                    {
                        Check(Field<bool>(host, "_heldWorldPreview")
                              && (Field<bool>(host, "_showingWorldPreview")
                                  || Field<bool>(host, "_showingViewportPreview")),
                            "Zoom release should briefly hold the warm preview to avoid a frame hitch");
                    }

                    PumpFor(TimeSpan.FromMilliseconds(320));
                    Check(dcomp
                            ? Field<bool>(host, "_heldDcompTexturePreview")
                            : Field<bool>(host, "_heldWorldPreview"),
                        "Gesture preview did not remain held for the 650 ms settlement window");
                    PumpFor(TimeSpan.FromMilliseconds(400));
                    Check(!Field<bool>(host, "_heldWorldPreview")
                          && !Field<bool>(host, "_heldDcompTexturePreview")
                          && !Field<bool>(host, "_showingWorldPreview")
                          && !Field<bool>(host, "_showingViewportPreview"),
                        "Idle settlement left dry ink on the upscaled preview bitmap");
                    System.Windows.Media.Imaging.BitmapSource firstViewportBitmap = null;
                    if (!dcomp)
                    {
                        firstViewportBitmap =
                            Field<System.Windows.Media.Imaging.BitmapSource>(host, "_viewportPreviewBitmap");
                        Check(firstViewportBitmap != null
                              && !Field<bool>(host, "_worldPreviewValid")
                              && Field<Matrix>(host, "_worldPreviewBaseMatrix").IsIdentity,
                            "Idle settlement retained a stale whole-scene bitmap instead of the current viewport snapshot");
                    }
                    else
                    {
                        Check(!Field<bool>(host, "_worldPreviewValid")
                              && Field<Matrix>(host, "_worldPreviewBaseMatrix").IsIdentity,
                            "DComp settlement retained a stale WPF world preview generation");
                    }
                    Check(host.VisualTransform == null,
                        "Exact dry-ink surface remained transformed after settlement");
                    Check(host.Engine.SceneCacheBuildCount > sceneBuildsBefore,
                        "Idle settlement did not render the exact full-resolution surface");
                    if (!dcomp)
                    {
                        Check(host.LastSettleKeptHeldPreview,
                            "Idle settlement cleared the held preview before swapping in the exact surface");
                    }

                    long buildsAfterSettle = host.Engine.SceneCacheBuildCount;
                    fixture.Begin(new Point(300, 220), new Point(500, 220));
                    fixture.MovePair(new Point(290, 225), new Point(530, 225));
                    host.FlushPendingIfNotBatched();
                    if (dcomp)
                    {
                        Check(host.HasPreviewTransform
                              && Field<bool>(host, "_dcompTexturePreviewActive")
                              && !Field<bool>(host, "_dcompVisualPreviewActive")
                              && host.Engine.SceneCacheBuildCount == buildsAfterSettle,
                            "The next DComp gesture did not reuse the exact scene without rebuilding it: " +
                            $"transform={host.HasPreviewTransform} " +
                            $"dcompTexture={Field<bool>(host, "_dcompTexturePreviewActive")} " +
                            $"builds={host.Engine.SceneCacheBuildCount}/{buildsAfterSettle}");
                    }
                    else
                    {
                        Check(host.HasPreviewTransform
                              && (Field<bool>(host, "_showingWorldPreview")
                                  || Field<bool>(host, "_showingViewportPreview"))
                              && host.Engine.SceneCacheBuildCount == buildsAfterSettle,
                            "The next gesture did not reuse the warm preview without rebuilding the scene: " +
                            $"transform={host.HasPreviewTransform} " +
                            $"showingWorld={Field<bool>(host, "_showingWorldPreview")} " +
                            $"showingViewport={Field<bool>(host, "_showingViewportPreview")} " +
                            $"valid={Field<bool>(host, "_worldPreviewValid")} " +
                            $"builds={host.Engine.SceneCacheBuildCount}/{buildsAfterSettle} " +
                            $"full={Field<bool>(host, "_fullRedrawNeeded")} " +
                            $"dirty={Field<HashSet<Stroke>>(host, "_dirtyStrokes").Count} " +
                            $"owns={Field<bool>(fixture.Window, "_canvasGestureOwnsTouchInput")} " +
                            $"contacts={Field<Dictionary<int, TouchDevice>>(fixture.Window, "_canvasGestureContacts").Count} " +
                            $"dec={Field<System.Collections.ICollection>(fixture.Window, "dec").Count} " +
                            $"mode={fixture.Canvas.EditingMode} " +
                            $"can={Call(fixture.Window, "CanUseCanvasTwoFingerGesture")}");
                    }
                    fixture.End();
                    PumpFor(TimeSpan.FromMilliseconds(720));
                    if (dcomp)
                    {
                        Check(!Field<bool>(host, "_dcompTexturePreviewActive")
                              && !Field<bool>(host, "_dcompVisualPreviewActive")
                              && host.VisualTransform == null,
                            "Second DComp zoom did not settle onto the exact composition frame");
                    }
                    else
                    {
                        var refreshedViewportBitmap =
                            Field<System.Windows.Media.Imaging.BitmapSource>(host, "_viewportPreviewBitmap");
                        Check(refreshedViewportBitmap != null
                              && !ReferenceEquals(firstViewportBitmap, refreshedViewportBitmap),
                            "Settlement reused the previous zoom generation's viewport bitmap");
                    }
                }
                finally
                {
                    host?.Dispose();
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
            }
        }

        private static void GpuContinuousZoomDefersBitmapRefresh()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            GpuInkCanvasHost host = null;
            try
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchModeBoard = false;
                settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
                settings.Gesture.IsEnableTwoFingerZoomBoard = true;
                settings.Gesture.IsEnableTwoFingerRotationBoard = false;
                using var fixture = new Fixture(settings);
                for (int i = 0; i < 5000; i++)
                {
                    fixture.Ink.StylusPoints.Add(new StylusPoint(
                        200 + i % 200,
                        150 + i % 100));
                }
                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for continuous zoom test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    host.WarmPreviewCache();

                    fixture.Begin(new Point(300, 220), new Point(500, 220));
                    fixture.MovePair(new Point(280, 220), new Point(520, 220));
                    host.FlushPendingIfNotBatched();
                    Check(host.UsingDirectComposition
                          && Field<bool>(host, "_dcompTexturePreviewActive"),
                        "Dense continuous zoom did not start on GPU bitmap preview");
                    long buildsBeforeSettlement = host.Engine.SceneCacheBuildCount;
                    fixture.End();
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        "First zoom did not enter deferred bitmap settlement");
                    PumpFor(TimeSpan.FromMilliseconds(100));
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        "First zoom left the bitmap hold window before a follow-up gesture");

                    long presentsBeforeSecond = host.Engine.DirectCompositionPresentCount;
                    fixture.Begin(new Point(300, 220), new Point(500, 220));
                    fixture.MovePair(new Point(310, 220), new Point(530, 220));
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && Field<bool>(host, "_dcompTexturePreviewResumedFromHeld")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement,
                        "Continuous zoom move did not resume the held bitmap: " +
                        $"texture={Field<bool>(host, "_dcompTexturePreviewActive")} " +
                        $"held={Field<bool>(host, "_heldDcompTexturePreview")} " +
                        $"resumed={Field<bool>(host, "_dcompTexturePreviewResumedFromHeld")} " +
                        $"builds={host.Engine.SceneCacheBuildCount}/{buildsBeforeSettlement} " +
                        $"deferred={Field<bool>(fixture.Window, "_canvasGestureDeferredActive")} " +
                        $"owns={Field<bool>(fixture.Window, "_canvasGestureOwnsTouchInput")} " +
                        $"canvasContacts={Field<Dictionary<int, TouchDevice>>(fixture.Window, "_canvasGestureContacts").Count} " +
                        $"history={Field<Dictionary<Stroke, StylusPointCollection>>(fixture.Window, "_canvasGestureStrokePoints") != null} " +
                        $"gpu={host.IsActive} mode={Field<int>(fixture.Window, "_currentMode")} " +
                        $"hasPreview={host.HasPreviewTransform}");
                    host.FlushPendingIfNotBatched();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && !Field<bool>(host, "_heldDcompTexturePreview")
                          && Field<bool>(host, "_dcompTexturePreviewResumedFromHeld")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement
                          && (host.Engine.DirectCompositionPresentCount > presentsBeforeSecond
                              || host.Engine.LastDirectCompositionPreviewMetrics.PresentSkipped > 0),
                        "A second zoom inside the 650 ms window rebuilt vectors instead of reusing the bitmap: " +
                        $"texture={Field<bool>(host, "_dcompTexturePreviewActive")} " +
                        $"held={Field<bool>(host, "_heldDcompTexturePreview")} " +
                        $"resumed={Field<bool>(host, "_dcompTexturePreviewResumedFromHeld")} " +
                        $"builds={host.Engine.SceneCacheBuildCount}/{buildsBeforeSettlement} " +
                        $"presents={presentsBeforeSecond}->{host.Engine.DirectCompositionPresentCount}");

                    fixture.End();
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        "Continuous zoom did not restart the deferred settlement window");
                    PumpFor(TimeSpan.FromMilliseconds(320));
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        "Continuous zoom refreshed the bitmap before the 650 ms idle deadline");
                    PumpFor(TimeSpan.FromMilliseconds(400));
                    Check(!Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.SceneCacheBuildCount > buildsBeforeSettlement,
                        "Idle settlement did not recalculate a fresh bitmap from the current vector model");
                }
                finally
                {
                    host?.Dispose();
                    host = null;
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void GpuContinuousWheelZoomDefersBitmapRefresh()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            GpuInkCanvasHost host = null;
            try
            {
                using var fixture = new Fixture(TranslationSettings());
                for (int i = 0; i < 5000; i++)
                {
                    fixture.Ink.StylusPoints.Add(new StylusPoint(
                        200 + i % 200,
                        150 + i % 100));
                }
                Set(fixture.Window, "_currentMode", 1);
                Set(fixture.Window, "_currentToolMode", "roaming");

                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for continuous wheel zoom test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    Check(host.UsingDirectComposition && host.Engine.HasSceneCache,
                        "Continuous wheel zoom test did not start on the DComp exact scene");
                    long buildsBeforeSettlement = host.Engine.SceneCacheBuildCount;
                    var center = new Point(400, 225);

                    Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel",
                              120, false, true, center),
                        "Ctrl+wheel was not consumed by the canvas zoom path");
                    host.FlushPendingIfNotBatched();
                    Check(host.HasPreviewTransform
                          && Field<bool>(host, "_dcompTexturePreviewActive")
                          && !Field<bool>(host, "_dcompVisualPreviewActive")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement,
                        "First Ctrl+wheel did not use the DComp bitmap preview without rebuilding vectors");

                    long presentsBeforeSecond = host.Engine.DirectCompositionPresentCount;
                    Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel",
                              120, false, true, center),
                        "Second Ctrl+wheel was not consumed");
                    host.FlushPendingIfNotBatched();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement
                          && (host.Engine.DirectCompositionPresentCount > presentsBeforeSecond
                              || host.Engine.LastDirectCompositionPreviewMetrics.PresentSkipped > 0),
                        "Continuous Ctrl+wheel rebuilt vectors instead of resampling the same bitmap");

                    PumpFor(TimeSpan.FromMilliseconds(1000));
                    Check(!Field<bool>(host, "_dcompTexturePreviewActive")
                          && Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement,
                        "Wheel burst did not enter the 650 ms held-bitmap window");

                    long presentsBeforeResume = host.Engine.DirectCompositionPresentCount;
                    Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel",
                              120, false, true, center),
                        "Ctrl+wheel did not resume after the previous burst");
                    host.FlushPendingIfNotBatched();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && Field<bool>(host, "_dcompTexturePreviewResumedFromHeld")
                          && !Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement
                          && (host.Engine.DirectCompositionPresentCount > presentsBeforeResume
                              || host.Engine.LastDirectCompositionPreviewMetrics.PresentSkipped > 0),
                        "A later Ctrl+wheel inside the hold window rebuilt vectors instead of resuming the bitmap");

                    PumpFor(TimeSpan.FromMilliseconds(1000));
                    Check(!Field<bool>(host, "_dcompTexturePreviewActive")
                          && Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement,
                        "Resumed Ctrl+wheel did not restart the deferred settlement window");

                    PumpFor(TimeSpan.FromMilliseconds(700));
                    Check(!Field<bool>(host, "_heldDcompTexturePreview")
                          && !Field<bool>(host, "_dcompTexturePreviewActive")
                          && host.VisualTransform == null
                          && host.Engine.SceneCacheBuildCount > buildsBeforeSettlement,
                        "Idle wheel settlement did not rebuild the exact surface from the current vector model");
                }
                finally
                {
                    host?.Dispose();
                    host = null;
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void DcompBitmapGenerationsRefreshAfterScaleSettle()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            GpuInkCanvasHost host = null;
            try
            {
                using var fixture = new Fixture(TranslationSettings());
                for (int i = 0; i < 5000; i++)
                {
                    fixture.Ink.StylusPoints.Add(new StylusPoint(
                        200 + i % 200,
                        150 + i % 100));
                }
                fixture.Canvas.Strokes.Add(new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(-180, 100, 0.5f),
                        new StylusPoint(-100, 100, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Blue,
                        Width = 16,
                        Height = 16,
                        IgnorePressure = true
                    }));

                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for bitmap generation test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    long generation0 = host.Engine.ExactFullRenderGeneration;
                    long sceneBuilds = host.Engine.SceneCacheBuildCount;
                    long worldBuilds = host.Engine.DirectCompositionWorldPreviewBuildCount;

                    var zoomIn = Matrix.Identity;
                    zoomIn.ScaleAt(1.2, 1.2, 400, 225);
                    host.SetPreviewTransform(zoomIn);
                    host.FlushNow();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && !Field<bool>(host, "_dcompTexturePreviewUsesWorld")
                          && host.Engine.ExactFullRenderGeneration == generation0,
                        "Zoom-in did not keep sampling the current viewport bitmap");
                    Check(host.Engine.SceneCacheBuildCount == sceneBuilds
                          && host.Engine.PreviewSceneSegmentCount == 0
                          && host.Engine.DirectCompositionWorldPreviewBuildCount == worldBuilds,
                        "Zoom-in built preview vectors instead of reusing the cached bitmap");

                    host.BeginBatchUpdate();
                    foreach (Stroke stroke in new List<Stroke>(fixture.Canvas.Strokes))
                        stroke.Transform(zoomIn, false);
                    host.ClearPreviewTransform();
                    host.EndBatchUpdate(flushImmediately: true);
                    Check(Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.ExactFullRenderGeneration == generation0,
                        "Zoom completion refreshed vectors before the deferred bitmap window");
                    PumpFor(TimeSpan.FromMilliseconds(800));
                    long generation1 = host.Engine.ExactFullRenderGeneration;
                    Check(!Field<bool>(host, "_heldDcompTexturePreview")
                          && generation1 > generation0,
                        "Idle settlement did not generate the next crisp viewport bitmap");

                    var slightShrink = Matrix.Identity;
                    slightShrink.ScaleAt(0.99, 0.99, 400, 225);
                    host.SetPreviewTransform(slightShrink);
                    host.FlushNow();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && !Field<bool>(host, "_dcompTexturePreviewUsesWorld")
                          && host.Engine.ExactFullRenderGeneration == generation1,
                        "The new viewport bitmap was not the starting source for zoom-out");

                    long buildsBeforeWorld = host.Engine.SceneCacheBuildCount;
                    byte[] viewportBeforeWorld = host.ReadBackPixels();
                    var shrink = Matrix.Identity;
                    shrink.ScaleAt(0.5, 0.5, 400, 225);
                    host.SetPreviewTransform(shrink);
                    host.FlushNow();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && !Field<bool>(host, "_dcompTexturePreviewUsesWorld")
                          && host.Engine.ExactFullRenderGeneration == generation1
                          && host.Engine.DirectCompositionPendingTileCount > 0,
                        "Large zoom-out did not schedule exterior tiles from the active bitmap generation");
                    PumpFor(TimeSpan.FromMilliseconds(260));
                    Check(host.Engine.SceneCacheBuildCount == buildsBeforeWorld
                          && host.Engine.PreviewSceneSegmentCount == 0
                          && host.Engine.DirectCompositionTileBuildCount > 0
                          && host.Engine.DirectCompositionResidentTileCount > 0
                          && !host.Engine.HasDirectCompositionWorldPreview,
                        "Zoom-out did not stay on cached LOD0 plus exterior GPU tiles");
                    byte[] viewportAfterWorld = host.ReadBackPixels();
                    Check(viewportBeforeWorld != null
                          && viewportAfterWorld != null
                          && viewportBeforeWorld.AsSpan().SequenceEqual(viewportAfterWorld),
                        "Zoom-out tile loading overwrote the current viewport bitmap generation");

                    host.BeginBatchUpdate();
                    foreach (Stroke stroke in new List<Stroke>(fixture.Canvas.Strokes))
                        stroke.Transform(shrink, false);
                    host.ClearPreviewTransform();
                    host.EndBatchUpdate(flushImmediately: true);
                    Check(Field<bool>(host, "_heldDcompTexturePreview")
                          && !Field<bool>(host, "_heldDcompPreviewUsesWorld")
                          && Field<bool>(host, "_heldDcompPreviewNeedsSettlement")
                          && host.Engine.ExactFullRenderGeneration == generation1,
                        "Zoom-out did not hold its bitmap until the idle refresh delay");
                    PumpFor(TimeSpan.FromMilliseconds(800));
                    Check(!Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.ExactFullRenderGeneration > generation1
                          && !host.Engine.HasDirectCompositionWorldPreview,
                        "Zoom-out settlement did not generate and install the next viewport bitmap");
                }
                finally
                {
                    host?.Dispose();
                    host = null;
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void GpuDcompZoomInUnloadsOldTileLevel()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            GpuInkCanvasHost host = null;
            try
            {
                using var fixture = new Fixture(TranslationSettings());
                fixture.Window.Width = 1600;
                fixture.Window.Height = 900;
                fixture.Canvas.Width = 1600;
                fixture.Canvas.Height = 900;
                fixture.Window.UpdateLayout();
                PumpFor(TimeSpan.FromMilliseconds(20));
                for (int i = 0; i < 5000; i++)
                {
                    fixture.Ink.StylusPoints.Add(new StylusPoint(
                        200 + i % 200,
                        150 + i % 100));
                }
                fixture.Canvas.Strokes.Add(new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(-200, 100),
                        new StylusPoint(1800, 100)
                    },
                    new DrawingAttributes { Width = 8, Height = 8 }));
                fixture.Canvas.Strokes.Add(new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(-200, 500),
                        new StylusPoint(1800, 500)
                    },
                    new DrawingAttributes { Width = 8, Height = 8 }));
                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for tile unload test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    var center = new Point(400, 225);
                    Matrix Zoom(double scale)
                    {
                        var matrix = Matrix.Identity;
                        matrix.ScaleAt(scale, scale, center.X, center.Y);
                        return matrix;
                    }

                    long generation = host.Engine.ExactFullRenderGeneration;
                    long sceneBuilds = host.Engine.SceneCacheBuildCount;
                    host.SetPreviewTransform(Zoom(0.5));
                    host.FlushNow();
                    Check(host.Engine.DirectCompositionCoveredTileSkipCount > 0
                          && host.Engine.DirectCompositionPendingTileCount > 0,
                        "Zoom-out did not skip the viewport bitmap interior while scheduling only exposed tiles");
                    for (int attempt = 0;
                         attempt < 200
                         && host.Engine.DirectCompositionPendingTileCount > 0;
                         attempt++)
                        PumpFor(TimeSpan.FromMilliseconds(40));
                    var shrinkMetrics =
                        host.Engine.LastDirectCompositionPreviewMetrics;
                    long tileBuildsAfterShrink = host.Engine.DirectCompositionTileBuildCount;
                    long tileUnloadsAfterShrink = host.Engine.DirectCompositionTileUnloadCount;
                    Check(tileBuildsAfterShrink > 0
                          && host.Engine.DirectCompositionResidentTileCount > 0
                          && host.Engine.DirectCompositionPendingTileCount == 0
                          && host.Engine.DirectCompositionTilePlanCount
                              == host.Engine.DirectCompositionResidentTileCount
                          && host.Engine.SceneCacheBuildCount == sceneBuilds
                          && host.Engine.ExactFullRenderGeneration == generation
                          && host.Engine.PreviewSceneSegmentCount == 0
                          && shrinkMetrics.Frame > 0
                          && shrinkMetrics.RequestedTiles > 0
                          && shrinkMetrics.PrepareMs >= shrinkMetrics.LoadMs
                          && shrinkMetrics.LoadMs >= shrinkMetrics.PlanMs,
                        "Zoom-out did not load only the exposed GPU tiles from cached vectors");
                    string zoomSummary =
                        host.FormatZoomDiagSessionSummary("gesture-probe");
                    Check(zoomSummary.Contains("frames=", StringComparison.Ordinal)
                          && zoomSummary.Contains("loaded=", StringComparison.Ordinal)
                          && zoomSummary.Contains("prepareMs=", StringComparison.Ordinal)
                          && zoomSummary.Contains("planMs=", StringComparison.Ordinal)
                          && zoomSummary.Contains("maxPresentMs=", StringComparison.Ordinal),
                        "Zoom diagnostics summary omitted per-stage performance fields");

                    var shrinkKeys = new HashSet<(int Level, int X, int Y)>(
                        host.Engine.GetDirectCompositionResidentTileKeys());
                    int residentsAfterFirstShrink =
                        host.Engine.DirectCompositionResidentTileCount;

                    // Continue shrinking across another raster level. The screen now
                    // contains every world cell that was already visible, so all old
                    // tiles must stay resident; only the new outer cells are allowed to
                    // load.
                    host.SetPreviewTransform(Zoom(0.3));
                    host.FlushNow();
                    for (int attempt = 0;
                         attempt < 200
                         && host.Engine.DirectCompositionPendingTileCount > 0;
                         attempt++)
                        PumpFor(TimeSpan.FromMilliseconds(40));
                    var deeperShrinkKeys = new HashSet<(int Level, int X, int Y)>(
                        host.Engine.GetDirectCompositionResidentTileKeys());
                    long tileBuildsAfterDeeperShrink =
                        host.Engine.DirectCompositionTileBuildCount;
                    Check(host.Engine.DirectCompositionPendingTileCount == 0
                          && shrinkKeys.IsSubsetOf(deeperShrinkKeys)
                          && host.Engine.DirectCompositionResidentTileCount
                              >= residentsAfterFirstShrink
                          && host.Engine.DirectCompositionTileUnloadCount
                              == tileUnloadsAfterShrink
                          && tileBuildsAfterDeeperShrink - tileBuildsAfterShrink
                              <= deeperShrinkKeys.Count - shrinkKeys.Count,
                        "Continuing zoom-out rebuilt or discarded already-visible tiles");

                    int residentsAfterDeeperShrink =
                        host.Engine.DirectCompositionResidentTileCount;
                    long tileBuildsBeforeZoomIn = tileBuildsAfterDeeperShrink;

                    // Zooming in must evict exactly the cells that leave the screen.
                    // Cells that remain visible stay resident and are never rebuilt.
                    Matrix rotatedZoomIn = Zoom(0.75);
                    rotatedZoomIn.RotateAt(12, center.X, center.Y);
                    host.SetPreviewTransform(rotatedZoomIn);
                    host.FlushNow();
                    PumpFor(TimeSpan.FromMilliseconds(120));
                    var partialZoomInKeys = new HashSet<(int Level, int X, int Y)>(
                        host.Engine.GetDirectCompositionResidentTileKeys());
                    Check(host.Engine.DirectCompositionResidentTileCount
                              < residentsAfterDeeperShrink
                          && host.Engine.DirectCompositionResidentTileCount > 0
                          && host.Engine.DirectCompositionTileUnloadCount
                              > tileUnloadsAfterShrink
                          && host.Engine.DirectCompositionTileBuildCount
                              == tileBuildsBeforeZoomIn
                          && !partialZoomInKeys.SetEquals(deeperShrinkKeys),
                        "Partial zoom-in did not unload only the tiles that overflowed the screen");

                    long unloadsBeforeZoomIn = host.Engine.DirectCompositionTileUnloadCount;
                    host.SetPreviewTransform(Zoom(2.0));
                    host.FlushNow();
                    var zoomInMetrics =
                        host.Engine.LastDirectCompositionPreviewMetrics;
                    Check(host.Engine.DirectCompositionTileUnloadCount > unloadsBeforeZoomIn
                          && host.Engine.DirectCompositionResidentTileCount == 0
                          && host.Engine.DirectCompositionPendingTileCount == 0
                          && host.Engine.DirectCompositionCoveredTileSkipCount > 0
                          && host.Engine.DirectCompositionTileBuildCount == tileBuildsBeforeZoomIn
                          && host.Engine.DirectCompositionTilePlanCount == 0
                          && zoomInMetrics.UnloadedTiles > 0
                          && zoomInMetrics.ResidentAfter == 0
                          && zoomInMetrics.PrepareMs >= zoomInMetrics.UnloadMs,
                        "Zoom-in did not unload all overflow tiles and keep using the covered viewport bitmap");
                    PumpFor(TimeSpan.FromMilliseconds(240));
                    Check(host.Engine.DirectCompositionResidentTileCount == 0
                          && host.Engine.DirectCompositionTileBuildCount == tileBuildsBeforeZoomIn
                          && host.Engine.SceneCacheBuildCount == sceneBuilds
                          && host.Engine.ExactFullRenderGeneration == generation,
                        "Covered zoom-in region reloaded tiles or vectors unnecessarily");
                }
                finally
                {
                    host?.Dispose();
                    host = null;
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void GpuLongZoomRebasesPreviewBitmap()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            GpuInkCanvasHost host = null;
            try
            {
                using var fixture = new Fixture(TranslationSettings());
                for (int i = 0; i < 5000; i++)
                {
                    fixture.Ink.StylusPoints.Add(new StylusPoint(
                        200 + i % 200,
                        150 + i % 100));
                }
                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for long zoom raster test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    var center = new Point(400, 225);
                    Matrix Zoom(double scale)
                    {
                        var matrix = Matrix.Identity;
                        matrix.ScaleAt(scale, scale, center.X, center.Y);
                        return matrix;
                    }

                    host.SetPreviewTransform(Zoom(1.1));
                    host.FlushNow();
                    Check(host.UsingDirectComposition
                          && Field<bool>(host, "_dcompTexturePreviewActive")
                          && !Field<bool>(host, "_dcompTexturePreviewUsesWorld")
                          && Field<Matrix>(host, "_dcompTexturePreviewBaseMatrix").IsIdentity,
                        "Long zoom did not start from the full-resolution viewport bitmap");
                    long buildsBeforeContinuous = host.Engine.SceneCacheBuildCount;

                    host.SetPreviewTransform(Zoom(1.4));
                    host.FlushNow();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && !Field<bool>(host, "_dcompTexturePreviewUsesWorld")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeContinuous,
                        "Continuous zoom rebuilt the vector scene instead of reusing the bitmap");

                    host.BeginBatchUpdate();
                    fixture.Ink.Transform(Zoom(1.4), false);
                    host.ClearPreviewTransform();
                    host.EndBatchUpdate(flushImmediately: true);
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        "Zoom completion did not enter the held-bitmap window");

                    long buildsBeforeRefresh = host.Engine.SceneCacheBuildCount;
                    long presentsBeforeRefresh = host.Engine.DirectCompositionPresentCount;
                    host.SetPreviewTransform(Zoom(1.1));
                    host.FlushNow();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && Field<bool>(host, "_dcompTexturePreviewResumedFromHeld")
                          && !Field<bool>(host, "_dcompTexturePreviewUsesWorld")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeRefresh
                          && (host.Engine.DirectCompositionPresentCount > presentsBeforeRefresh
                              || host.Engine.LastDirectCompositionPreviewMetrics.PresentSkipped > 0),
                        "Quick follow-up zoom rebuilt vectors instead of reusing the held bitmap until idle");

                    long generationBeforeSettle = host.Engine.ExactFullRenderGeneration;
                    host.BeginBatchUpdate();
                    fixture.Ink.Transform(Zoom(1.1), false);
                    host.ClearPreviewTransform();
                    host.EndBatchUpdate(flushImmediately: true);
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        "Rapid zoom chain did not restart the deferred bitmap refresh window");
                    PumpFor(TimeSpan.FromMilliseconds(800));
                    Check(!Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.ExactFullRenderGeneration > generationBeforeSettle,
                        "Idle settlement did not replace the reused bitmap with the next viewport generation");

                    int boundedWidth = host.Engine.PixelWidth;
                    int boundedHeight = host.Engine.PixelHeight;
                    host.SetPreviewTransform(Zoom(64));
                    host.FlushNow();
                    byte[] boundedPixels = host.ReadBackPixels();
                    Check(host.Engine.PixelWidth == boundedWidth
                          && host.Engine.PixelHeight == boundedHeight
                          && boundedPixels != null
                          && boundedPixels.Length == boundedWidth * boundedHeight * 4,
                        "Large zoom multiplied bitmap dimensions instead of keeping the viewport pixel budget");
                }
                finally
                {
                    host?.Dispose();
                    host = null;
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void GpuExtremeWheelZoomRoundTripPreservesHighlighter()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            GpuInkCanvasHost host = null;
            try
            {
                using var fixture = new Fixture(TranslationSettings());
                var highlighter = new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(120, 180, 0.5f),
                        new StylusPoint(360, 180, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Yellow,
                        Width = 24,
                        Height = 8,
                        StylusTip = StylusTip.Rectangle,
                        IsHighlighter = true,
                        IgnorePressure = true
                    });
                fixture.Canvas.Strokes.Add(highlighter);
                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for extreme wheel zoom test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    byte[] before = host.ReadBackPixels();
                    Point start = highlighter.StylusPoints[0].ToPoint();
                    Point end = highlighter.StylusPoints[1].ToPoint();
                    var center = new Point(240, 180);

                    for (int i = 0; i < 120; i++)
                    {
                        Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel",
                                  120, false, true, center),
                            "Extreme zoom-in wheel was rejected");
                    }
                    Call(fixture.Window, "EndBoardTouchpadGesture");

                    for (int i = 0; i < 120; i++)
                    {
                        Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel",
                                  -120, false, true, center),
                            "Extreme zoom-out wheel was rejected");
                    }
                    Call(fixture.Window, "EndBoardTouchpadGesture");
                    host.SettleHeldPreviewNow();
                    host.FlushNow();

                    DrawingAttributes da = highlighter.DrawingAttributes;
                    Matrix tip = da.StylusTipTransform;
                    double effectiveWidth =
                        da.Width * Math.Sqrt(tip.M11 * tip.M11 + tip.M12 * tip.M12);
                    double effectiveHeight =
                        da.Height * Math.Sqrt(tip.M21 * tip.M21 + tip.M22 * tip.M22);
                    Near(highlighter.StylusPoints[0].ToPoint(), start,
                        "Extreme wheel zoom corrupted highlighter start", 0.01);
                    Near(highlighter.StylusPoints[1].ToPoint(), end,
                        "Extreme wheel zoom corrupted highlighter end", 0.01);
                    Check(Math.Abs(effectiveWidth - 24) < 1e-3
                          && Math.Abs(effectiveHeight - 8) < 1e-3,
                        "Extreme wheel zoom corrupted highlighter size: " +
                        $"effective={effectiveWidth}x{effectiveHeight} " +
                        $"width={da.Width} height={da.Height} " +
                        $"tip=[{tip.M11:F6},{tip.M12:F6},{tip.M21:F6},{tip.M22:F6}]");
                    GpuStrokeCacheEntry entry = GpuStrokeCacheEntry.Build(highlighter);
                    Check(entry.Kind == GpuStrokeKind.RectNib
                          && Math.Abs(entry.Points[0].R1 - 12) < 1e-3
                          && Math.Abs(entry.Points[0].R2 - 4) < 1e-3,
                        "Extreme wheel zoom corrupted highlighter GPU nib");

                    byte[] after = host.ReadBackPixels();
                    Check(before != null && after != null && before.Length == after.Length,
                        "Extreme wheel zoom readback failed");
                    int mismatches = 0;
                    for (int i = 3; i < before.Length; i += 4)
                        if (Math.Abs(before[i] - after[i]) > 12) mismatches++;
                    Check(mismatches <= 32,
                        $"Extreme wheel zoom left {mismatches} stale GPU alpha pixels");
                }
                finally
                {
                    host?.Dispose();
                    host = null;
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void GpuPurePanKeepsBitmapWithoutVectorRefresh()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            GpuInkCanvasHost host = null;
            try
            {
                using var fixture = new Fixture(TranslationSettings());
                for (int i = 0; i < 5000; i++)
                {
                    fixture.Ink.StylusPoints.Add(new StylusPoint(
                        200 + i % 200,
                        150 + i % 100));
                }
                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for pan bitmap reuse test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    var pan = Matrix.Identity;
                    pan.Translate(40, -20);
                    host.SetPreviewTransform(pan);
                    host.FlushNow();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive"),
                        "Dense pan did not start on the DComp bitmap preview");

                    host.BeginBatchUpdate();
                    fixture.Ink.Transform(pan, false);
                    host.ClearPreviewTransform();
                    host.EndBatchUpdate(flushImmediately: true);
                    Check(Field<bool>(host, "_heldDcompTexturePreview")
                          && !Field<bool>(host, "_heldDcompPreviewNeedsSettlement"),
                        "Pure pan did not keep a persistent translation-only bitmap");
                    long buildsBeforeIdle = host.Engine.SceneCacheBuildCount;
                    PumpFor(TimeSpan.FromMilliseconds(800));
                    Check(Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeIdle,
                        "Pure pan rasterized vectors again after the idle timeout");

                    var secondPan = Matrix.Identity;
                    secondPan.Translate(12, 7);
                    host.SetPreviewTransform(secondPan);
                    host.FlushNow();
                    Check(Field<bool>(host, "_dcompTexturePreviewActive")
                          && Field<bool>(host, "_dcompTexturePreviewResumedFromHeld")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeIdle,
                        "Subsequent pan did not continue from the persisted bitmap");
                    host.BeginBatchUpdate();
                    fixture.Ink.Transform(secondPan, false);
                    host.ClearPreviewTransform();
                    host.EndBatchUpdate(flushImmediately: true);
                    Check(!Field<bool>(host, "_heldDcompPreviewNeedsSettlement"),
                        "Second pure pan incorrectly requested vector settlement");

                    var rotation = Matrix.Identity;
                    rotation.RotateAt(5, 400, 225);
                    host.SetPreviewTransform(rotation);
                    host.FlushNow();
                    host.BeginBatchUpdate();
                    fixture.Ink.Transform(rotation, false);
                    host.ClearPreviewTransform();
                    host.EndBatchUpdate(flushImmediately: true);
                    Check(Field<bool>(host, "_heldDcompTexturePreview")
                          && Field<bool>(host, "_heldDcompPreviewNeedsSettlement"),
                        "Rotation did not request deferred bitmap recalculation");
                    long buildsBeforeRotationSettle = host.Engine.SceneCacheBuildCount;
                    PumpFor(TimeSpan.FromMilliseconds(800));
                    Check(!Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.SceneCacheBuildCount > buildsBeforeRotationSettle,
                        "Rotation settlement did not replace the resampled bitmap from vectors");
                }
                finally
                {
                    host?.Dispose();
                    host = null;
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void GpuSmallSceneKeepsExactVectorPreview()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            try
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchModeBoard = false;
                settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
                settings.Gesture.IsEnableTwoFingerZoomBoard = true;
                settings.Gesture.IsEnableTwoFingerRotationBoard = false;
                using var fixture = new Fixture(settings);
                var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive, "GPU host attach failed for small-scene zoom test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    host.WarmPreviewCache();
                    Check(Field<System.Windows.Media.Imaging.BitmapSource>(host, "_worldPreviewBitmap") == null
                          && Field<System.Windows.Media.Imaging.BitmapSource>(host, "_viewportPreviewBitmap") == null,
                        "A small ink scene allocated bitmap preview caches");
                    long sceneBuildsBefore = host.Engine.SceneCacheBuildCount;

                    fixture.Begin(new Point(300, 220), new Point(500, 220));
                    fixture.MovePair(new Point(280, 220), new Point(520, 220));
                    host.FlushPendingIfNotBatched();
                    Check(host.HasPreviewTransform
                          && !Field<bool>(host, "_visualPreviewActive")
                          && host.VisualTransform == null,
                        "Small ink zoom did not stay on the exact vector GPU preview path");
                    Check(Field<System.Windows.Media.Imaging.BitmapSource>(host, "_worldPreviewBitmap") == null
                          && Field<System.Windows.Media.Imaging.BitmapSource>(host, "_viewportPreviewBitmap") == null,
                        "Small ink zoom switched to a low-resolution bitmap");
                    Check(host.Engine.SceneCacheBuildCount == sceneBuildsBefore,
                        "Small ink exact preview rebuilt the GPU scene cache");

                    fixture.End();
                    host.FlushNow();
                    Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(160, 136),
                        "Small ink exact preview did not commit scaled stroke coordinates");
                    Check(Field<System.Windows.Media.Imaging.BitmapSource>(host, "_worldPreviewBitmap") == null
                          && Field<System.Windows.Media.Imaging.BitmapSource>(host, "_viewportPreviewBitmap") == null,
                        "Small ink settlement retained bitmap preview caches");
                }
                finally
                {
                    host?.Dispose();
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
            }
        }

        private static void AnnotationGestureToMultiTouchWritingSettlesDryInk()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            try
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchMode = false;
                settings.Gesture.IsEnableTwoFingerTranslate = false;
                settings.Gesture.IsEnableTwoFingerZoom = true;
                settings.Gesture.IsEnableTwoFingerRotation = false;
                using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
                for (int i = 0; i < 5000; i++)
                {
                    fixture.Ink.StylusPoints.Add(new StylusPoint(
                        200 + i % 200,
                        150 + i % 100));
                }
                Set(fixture.Window, "_currentMode", 0);
                var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive, "GPU host attach failed for annotation mode test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    host.WarmPreviewCache();

                    fixture.Begin(new Point(300, 220), new Point(500, 220));
                    fixture.MovePair(new Point(280, 220), new Point(520, 220));
                    fixture.End();
                    Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(160, 136),
                        "Annotation two-finger zoom did not commit");
                    bool dcomp = host.UsingDirectComposition;
                    if (dcomp)
                    {
                        Check(!Field<bool>(host, "_dcompTexturePreviewActive")
                              && Field<bool>(host, "_heldDcompTexturePreview")
                              && !Field<bool>(host, "_dcompVisualPreviewActive")
                              && host.VisualTransform == null,
                            "Annotation DComp zoom must briefly hold the preview bitmap");
                    }
                    else
                    {
                        Check(Field<bool>(host, "_heldWorldPreview")
                              && (Field<bool>(host, "_showingWorldPreview")
                                  || Field<bool>(host, "_showingViewportPreview")),
                            "Annotation zoom should hold its preview until the next input mode starts");
                    }

                    settings.Gesture.IsEnableMultiTouchMode = true;
                    Call(fixture.Window, "ApplyMultiTouchModeRuntime", true);
                    Check(!Field<bool>(host, "_heldWorldPreview")
                          && !Field<bool>(host, "_heldDcompTexturePreview")
                          && !Field<bool>(host, "_showingWorldPreview")
                          && !Field<bool>(host, "_showingViewportPreview")
                          && host.VisualTransform == null,
                        "Switching to multi-touch writing left annotation dry ink on the gesture preview");

                    long exactBuilds = host.Engine.SceneCacheBuildCount;
                    var dryPoint = fixture.Ink.StylusPoints[0].ToPoint();
                    fixture.Begin(new Point(300, 220), new Point(500, 220));
                    fixture.MovePair(new Point(320, 230), new Point(520, 230));
                    Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 2,
                        "Multi-touch writing did not start two independent wet strokes");
                    Check(!Field<bool>(host, "_heldWorldPreview")
                          && !Field<bool>(host, "_showingWorldPreview")
                          && !Field<bool>(host, "_showingViewportPreview")
                          && host.VisualTransform == null,
                        "Multi-touch writing re-entered the old gesture preview while drawing");
                    Check(host.Engine.SceneCacheBuildCount == exactBuilds,
                        "Live wet strokes triggered unnecessary dry-ink GPU scene rebuilds");
                    Near(fixture.Ink.StylusPoints[0].ToPoint(), dryPoint,
                        "Live wet strokes moved existing annotation dry ink");

                    fixture.End();
                    Check(fixture.Canvas.Strokes.Count == 3,
                        "Multi-touch writing after annotation gesture did not commit both strokes");
                    Check(!Field<bool>(host, "_heldWorldPreview")
                          && !Field<bool>(host, "_showingWorldPreview")
                          && !Field<bool>(host, "_showingViewportPreview")
                          && host.VisualTransform == null,
                        "Committed annotation strokes re-enabled the stale gesture preview");
                }
                finally
                {
                    host?.Dispose();
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
            }
        }

        private static void GpuUndoThenMultiTouchWritingUsesUndoSurface()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            try
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableMultiTouchModeBoard = true;
                using var fixture = new Fixture(settings);
                var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive, "GPU host attach failed for undo/write test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    host.WarmPreviewCache();
                    Call(fixture.Window, "BeginExternalCanvasGestureHistory");
                    var transform = Matrix.Identity;
                    transform.RotateAt(25, 220, 160);
                    transform.Translate(140, 90);
                    Call(fixture.Window, "ApplyCanvasGestureTransformation",
                        transform, new Vector(1, 1), false, null);
                    Call(fixture.Window, "CommitExternalCanvasGestureHistory");
                    var transformedPoint = fixture.Ink.StylusPoints[0].ToPoint();
                    host.FlushNow();

                    var undo = Field<TimeMachine>(fixture.Window, "timeMachine").Undo();
                    fixture.Window.ApplyHistoryToCanvas(undo);
                    Pump();
                    host.FlushNow();

                    Call(fixture.Window, "ApplyMultiTouchModeRuntime", true);
                    fixture.Begin(new Point(300, 250), new Point(500, 250));
                    fixture.MovePair(new Point(340, 260), new Point(540, 260));
                    Check(Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 2,
                        "Undo/write test did not activate two manual touch strokes");
                    Check(!Field<bool>(host, "_showingWorldPreview")
                          && !Field<bool>(host, "_showingViewportPreview")
                          && !Field<bool>(host, "_heldWorldPreview"),
                        "Multi-touch writing after undo re-entered the stale gesture preview");
                    fixture.End();
                    host.FlushNow();

                    byte[] pixels = host.ReadBackPixels();
                    int width = host.Engine.PixelWidth;
                    int height = host.Engine.PixelHeight;
                    double scaleX = width / Math.Max(1.0, fixture.Canvas.ActualWidth);
                    double scaleY = height / Math.Max(1.0, fixture.Canvas.ActualHeight);
                    byte AlphaAt(Point p)
                    {
                        int x = Math.Clamp((int)Math.Round(p.X * scaleX), 0, width - 1);
                        int y = Math.Clamp((int)Math.Round(p.Y * scaleY), 0, height - 1);
                        return pixels[(y * width + x) * 4 + 3];
                    }
                    Check(AlphaAt(transformedPoint) == 0,
                        $"Undo/write left rotated ink at {transformedPoint}");
                    Check(AlphaAt(new Point(220, 160)) > 0,
                        "Undo/write did not restore the original dry ink");
                    Check(AlphaAt(new Point(320, 255)) > 0,
                        "Manual multi-touch writing after undo did not commit visible ink");
                }
                finally
                {
                    host?.Dispose();
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
            }
        }

        private static void SelectionToolbarTracksDeferredGpuPreview()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            try
            {
                var settings = TranslationSettings();
                settings.Gesture.IsEnableTwoFingerZoomOnSelection = true;
                settings.Gesture.IsEnableTwoFingerRotationOnSelection = true;
                using var fixture = new Fixture(settings, InkCanvasEditingMode.Select, "select");
                var overlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
                var highlight = new VisualCanvas { Visibility = Visibility.Collapsed };
                var toolbar = new Border { Width = 290, Height = 48, Visibility = Visibility.Collapsed };
                Set(fixture.Window, "ImageSelectionOverlay", overlay);
                Set(fixture.Window, "SelectedInkHighlightLayer", highlight);
                Set(fixture.Window, "BorderStrokeSelectionControl", toolbar);
                Set(fixture.Window, "_selectedElements", new HashSet<FrameworkElement>());
                Set(fixture.Window, "_strokeTransformInitialPoints", new Dictionary<Stroke, StylusPointCollection>());
                Set(fixture.Window, "_strokeTransformInitialAttributes", new Dictionary<Stroke, DrawingAttributes>());
                Set(fixture.Window, "_elementInitialStates",
                    new Dictionary<FrameworkElement, MainWindow.ElementTransformSnapshot>());

                var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for selection toolbar tracking test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    fixture.Canvas.Select(new StrokeCollection { fixture.Ink });
                    fixture.Window.UpdateCompositeSelectionOverlay();

                    void CheckToolbarAligned(string stage)
                    {
                        var bounds = (Rect)Call(fixture.Window, "GetOrientedSelectionScreenBounds");
                        Check(!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0,
                            $"{stage}: oriented selection bounds are empty");
                        double expectedLeft = (bounds.Left + bounds.Right - 290.0) * 0.5;
                        double expectedTop = bounds.Bottom + 10.0;
                        expectedLeft = Math.Clamp(expectedLeft, 0, fixture.Window.Width - 290.0);
                        expectedTop = Math.Clamp(expectedTop, 0, fixture.Window.Height - 48.0);
                        var margin = toolbar.Margin;
                        Check(Math.Abs(margin.Left - expectedLeft) < 0.25
                              && Math.Abs(margin.Top - expectedTop) < 0.25,
                            $"{stage}: toolbar margin=({margin.Left:F1},{margin.Top:F1}) " +
                            $"expected=({expectedLeft:F1},{expectedTop:F1}), obb={bounds}");
                    }

                    CheckToolbarAligned("initial selection");

                    Call(fixture.Window, "PrepareCompositeTransformBaseline");
                    Call(fixture.Window, "BeginCompositeSelectionPreview");
                    Check(Field<bool>(fixture.Window, "_selectionPreviewSessionActive")
                          && host.IsSelectionPreviewActive,
                        "Selection drag did not activate the deferred GPU preview");
                    fixture.Window.MoveCompositeSelection(new Vector(60, -35));
                    CheckToolbarAligned("first deferred drag");

                    Call(fixture.Window, "CommitCompositeTransformHistory");
                    Call(fixture.Window, "RefreshStrokeSelectionChrome");
                    CheckToolbarAligned("first drag commit");

                    Call(fixture.Window, "PrepareCompositeTransformBaseline");
                    Call(fixture.Window, "BeginCompositeSelectionPreview");
                    fixture.Window.MoveCompositeSelection(new Vector(20, 15));
                    CheckToolbarAligned("repeated deferred drag");
                    Call(fixture.Window, "CommitCompositeTransformHistory");
                    Call(fixture.Window, "RefreshStrokeSelectionChrome");
                    CheckToolbarAligned("repeated drag commit");

                    Call(fixture.Window, "PrepareCompositeTransformBaseline");
                    Call(fixture.Window, "BeginCompositeSelectionPreview");
                    var center = Field<Point>(fixture.Window, "_selectionBoxCenter");
                    fixture.Window.ApplySelectionTwoFingerTransform(
                        new Vector(10, 5), 1.3, 25.0, center);
                    CheckToolbarAligned("deferred rotate and scale");

                    Call(fixture.Window, "CommitCompositeTransformHistory");
                    Call(fixture.Window, "RefreshStrokeSelectionChrome");
                    CheckToolbarAligned("rotate and scale commit");
                    var warmSelectionBitmap =
                        Field<System.Windows.Media.Imaging.BitmapSource>(host, "_selectionPreviewBitmap");
                    long buildsBeforeSettle = host.Engine.SceneCacheBuildCount;
                    PumpFor(TimeSpan.FromMilliseconds(720));
                    Check(!host.IsSelectionPreviewHeld
                          && !Field<bool>(host, "_selectionPreviewDisplayed")
                          && host.VisualTransform == null,
                        "Selection transform stayed on the scaled preview bitmap while idle");
                    Check(ReferenceEquals(
                              Field<System.Windows.Media.Imaging.BitmapSource>(host, "_selectionPreviewBitmap"),
                              warmSelectionBitmap),
                        "Selection idle settlement discarded the warm bitmap");
                    Check(host.Engine.SceneCacheBuildCount > buildsBeforeSettle,
                        "Selection idle settlement did not refresh the exact surface");

                    Call(fixture.Window, "PrepareCompositeTransformBaseline");
                    Call(fixture.Window, "BeginCompositeSelectionPreview");
                    Check(host.IsSelectionPreviewActive
                          && !host.IsSelectionPreviewHeld
                          && Field<bool>(host, "_selectionPreviewDisplayed")
                          && ReferenceEquals(
                              Field<System.Windows.Media.Imaging.BitmapSource>(host, "_selectionPreviewBitmap"),
                              warmSelectionBitmap),
                        "A selection gesture after idle settlement did not reuse the warm bitmap");
                    Call(fixture.Window, "CancelSelectionGesturePreview");
                }
                finally
                {
                    host?.Dispose();
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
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
            var settings = TranslationSettings();
            settings.Canvas.PointerBrushTipMode = 1;
            using var fixture = new Fixture(settings);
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

        private static void RawPenGestureMenuSelectsMultiTouchWritingOrTwoFingerGesture()
        {
            foreach (bool runtimeMultiTouch in new[] { false, true })
            {
                var settings = TranslationSettings();
                settings.Input.UseRawInputStack = true;
                settings.Input.RawInputRealtimeSmoothing = false;
                settings.Input.ContinuousCanvasInput = true;
                settings.Gesture.IsEnableMultiTouchModeBoard = true;
                settings.Gesture.IsEnableTwoFingerTranslateBoard = true;
                settings.Gesture.IsEnableTwoFingerZoomBoard = true;
                settings.Gesture.IsEnableTwoFingerRotationBoard = true;
                using var fixture = new Fixture(settings);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
                Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                Set(fixture.Window, "_rawInputInitialized", true);
                Set(fixture.Window, "isInMultiTouchMode", runtimeMultiTouch);

                var beforePoint = fixture.Ink.StylusPoints[0].ToPoint();
                var beforeCount = fixture.Canvas.Strokes.Count;
                Check(!(bool)Call(fixture.Window, "CanStartRawCanvasGesture"),
                    $"RawInput pen mode must suppress two-finger gestures on the multi-touch writing tab (runtime={runtimeMultiTouch})");
                Call(fixture.Window, "HandleRawContactDown", RawContactEvent(901, "Down", 300, 220), 0L);
                Call(fixture.Window, "HandleRawContactDown", RawContactEvent(902, "Down", 500, 220), 0L);
                Call(fixture.Window, "HandleRawContactMove", RawContactEvent(901, "Move", 320, 230), 0L);
                Call(fixture.Window, "HandleRawContactMove", RawContactEvent(902, "Move", 520, 230), 0L);
                Check(!Field<bool>(fixture.Window, "_rawGestureActive")
                      && Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Count == 2,
                    $"RawInput multi-touch writing did not keep both strokes active (runtime={runtimeMultiTouch})");
                Near(fixture.Ink.StylusPoints[0].ToPoint(), beforePoint,
                    "RawInput multi-touch writing transformed existing ink");
                Call(fixture.Window, "HandleRawContactUp", RawContactEvent(901, "Up", 320, 230));
                Call(fixture.Window, "HandleRawContactUp", RawContactEvent(902, "Up", 520, 230));
                Pump();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), beforePoint,
                    "RawInput multi-touch writing moved existing ink after release");
                Check(fixture.Canvas.Strokes.Count == beforeCount + 2,
                    $"RawInput multi-touch writing committed the wrong stroke count (runtime={runtimeMultiTouch})");
            }

            {
                var settings = TranslationSettings();
                settings.Input.UseRawInputStack = true;
                settings.Input.RawInputRealtimeSmoothing = false;
                settings.Input.ContinuousCanvasInput = true;
                settings.Gesture.IsEnableMultiTouchModeBoard = false;
                settings.Gesture.IsEnableTwoFingerTranslateBoard = true;
                settings.Gesture.IsEnableTwoFingerZoomBoard = false;
                settings.Gesture.IsEnableTwoFingerRotationBoard = false;
                using var fixture = new Fixture(settings);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
                Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                Set(fixture.Window, "_rawInputInitialized", true);

                var beforeCount = fixture.Canvas.Strokes.Count;
                Call(fixture.Window, "HandleRawContactDown", RawContactEvent(911, "Down", 300, 220), 0L);
                Call(fixture.Window, "HandleRawContactDown", RawContactEvent(912, "Down", 500, 220), 0L);
                Check(Field<bool>(fixture.Window, "_rawGestureActive"),
                    "RawInput two-finger gesture menu did not enter the gesture state in pen mode");
                Call(fixture.Window, "HandleRawContactMove", RawContactEvent(911, "Move", 300, 220), 0L);
                Call(fixture.Window, "HandleRawContactMove", RawContactEvent(912, "Move", 500, 220), 0L);
                for (int i = 1; i <= 4; i++)
                {
                    Call(fixture.Window, "HandleRawContactMove",
                        RawContactEvent(911, "Move", 300 + i * 10, 220 + i * 5), 0L);
                    Call(fixture.Window, "HandleRawContactMove",
                        RawContactEvent(912, "Move", 500 + i * 10, 220 + i * 5), 0L);
                }
                Call(fixture.Window, "HandleRawContactUp", RawContactEvent(911, "Up", 340, 240));
                Call(fixture.Window, "HandleRawContactUp", RawContactEvent(912, "Up", 540, 240));
                Pump();
                Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(240, 170),
                    "RawInput two-finger gesture menu did not transform existing ink");
                Check(fixture.Canvas.Strokes.Count == beforeCount,
                    "RawInput two-finger gesture committed temporary handwriting strokes");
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

        private static void RawInputUiTouchDoesNotCreateCanvasContact()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.ContinuousCanvasInput = false;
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

            // 触摸落在画布外（工具栏/弹出层）时只应抑制本次书写，不能把 UI 触点放进 raw 会话；
            // 否则主窗口失活时的 AbortAllActiveTouchInputs 会连带取消正在进行的工具栏点击。
            downMethod.Invoke(fixture.Window, new[] { Contact(37, "Down", -40, -40), 0L });
            var contacts = Field<System.Collections.IDictionary>(fixture.Window, "_rawContacts");
            Check(contacts.Count == 0,
                $"UI-suppressed touch polluted raw canvas contacts (count={contacts.Count})");
            Check(!Field<bool>(fixture.Window, "_rawStackHasWriting"),
                "UI-suppressed touch switched the raw canvas into writing mode");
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
                Check(Field<string>(fixture.Window, "_currentToolMode") == "pen"
                      && (fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink
                          || fixture.Canvas.EditingMode == InkCanvasEditingMode.None),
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
            Set(fixture.Window, "<IsShapeBorderAutoHideEnabled>k__BackingField", false);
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
            long sampleTicks = Stopwatch.Frequency;
            long sampleStep = Math.Max(1L, Stopwatch.Frequency / 20_000);

            downPen.Invoke(fixture.Window, new[]
            {
                RawContactEvent(71, "Down", 300, 220, 0.72f), sampleTicks, true
            });
            move.Invoke(fixture.Window, new[]
            {
                RawContactEvent(71, "Move", 330, 232, 0.91f), sampleTicks + sampleStep
            });
            move.Invoke(fixture.Window, new[]
            {
                RawContactEvent(71, "Move", 360, 245, 0.64f), sampleTicks + sampleStep * 2
            });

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
            Check(settings.Canvas.MouseCursorType == 2,
                "Mouse cursor must default to the built-in preset pen icon (2)");
            Check(MainWindow.ShouldUseBuiltInPenMouseCursor(settings)
                  && !MainWindow.ShouldUseCustomMouseCursor(settings, out _),
                "Default mouse cursor must select the built-in pen cursor, not custom");

            settings.Canvas.MouseCursorType = 1;
            settings.Canvas.CustomMouseCursorPath = @"C:\cursors\custom.cur";
            Check(MainWindow.ShouldUseCustomMouseCursor(settings, out string path)
                  && path == settings.Canvas.CustomMouseCursorPath
                  && !MainWindow.ShouldUseBuiltInPenMouseCursor(settings),
                "Custom mouse cursor setting was not selected");

            settings.Canvas.MouseCursorType = 2;
            Check(MainWindow.ShouldUseBuiltInPenMouseCursor(settings)
                  && !MainWindow.ShouldUseCustomMouseCursor(settings, out _),
                "Built-in preset pen cursor setting (MouseCursorType == 2) was not recognized");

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
                "System pen mode cursor must explicitly use Arrow to prevent WPF's 1px dot cursor");

            // Touch hides mouse cursor immediately
            cursorFixture.Window.MarkCanvasPointerSource(isMouse: false, isPen: false);
            Check(cursorFixture.Canvas.Cursor == Cursors.None,
                "Touch input must hide the mouse drawing cursor");

            // Pen keeps mouse cursor hidden even after leaving hover/contact
            cursorFixture.Window.MarkCanvasPointerSource(isMouse: false, isPen: true);
            Call(cursorFixture.Window, "ClearActivePenDrawingCursor", true);
            Check(cursorFixture.Canvas.Cursor == Cursors.None,
                "Physical pen leaving hover must NOT show the mouse drawing cursor");

            // Real mouse restores the configured mouse cursor
            cursorFixture.Window.MarkCanvasPointerSource(isMouse: true);
            Check(cursorFixture.Canvas.Cursor == Cursors.Arrow,
                "Real mouse input must restore the configured mouse drawing cursor");

            int packedCounts = RawInputDeviceUsage.PackHelperDeviceCounts(3, 2);
            Check(RawInputDeviceUsage.UnpackHelperTouchDeviceCount(packedCounts) == 3
                  && RawInputDeviceUsage.UnpackHelperPenDeviceCount(packedCounts) == 2,
                "RawInput helper touch/pen counts did not round-trip");
        }

        private static void SelectedInkHighlightAndTwoFingerGesturePolicies()
        {
            var settings = TranslationSettings();
            settings.Gesture.IsEnableMultiTouchMode = true;
            settings.Gesture.IsEnableTwoFingerTranslate = false;
            settings.Gesture.IsEnableTwoFingerZoom = false;
            settings.Gesture.IsEnableTwoFingerRotation = false;
            settings.Gesture.IsEnableTwoFingerRotationOnSelection = false;
            Check(settings.Gesture.IsEnableTwoFingerTranslateOnSelection
                  && settings.Gesture.IsEnableTwoFingerZoomOnSelection
                  && !settings.Gesture.IsEnableTwoFingerRotationOnSelection,
                "Selection two-finger defaults must enable translate+zoom and keep rotation off");

            using var fixture = new Fixture(settings);
            var highlightLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            var selectionOverlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "SelectedInkHighlightLayer", highlightLayer);
            Set(fixture.Window, "ImageSelectionOverlay", selectionOverlay);
            var stroke = new Stroke(new StylusPointCollection(new[]
            {
                new StylusPoint(100, 100),
                new StylusPoint(200, 100)
            }))
            {
                DrawingAttributes = new DrawingAttributes { Width = 4, Height = 4, Color = Colors.Red }
            };
            fixture.Canvas.Strokes.Add(stroke);
            fixture.Canvas.Select(new StrokeCollection(new[] { stroke }));
            fixture.Window.UpdateCompositeSelectionOverlay();
            Check(highlightLayer.Visibility == Visibility.Visible && highlightLayer.Visuals.Count == 1,
                "Selecting ink strokes must display SelectedInkHighlightLayer");

            // Translation must always remain forced ON even if IsEnableTwoFingerTranslateOnSelection is false
            settings.Gesture.IsEnableTwoFingerTranslateOnSelection = false;
            var beforeBounds = stroke.GetBounds();
            Call(fixture.Window, "ApplySelectionTwoFingerTransform",
                new Vector(50, 20), 1.5, 90.0, new Point(150, 100));
            var afterBounds = stroke.GetBounds();
            Check(Math.Abs(afterBounds.Width - beforeBounds.Width * 1.5) < 5.0
                  && afterBounds.Left > beforeBounds.Left + 10.0,
                $"Expected selection translate+zoom without rotation (even when translate setting=false), before={beforeBounds}, after={afterBounds}");
            Check(afterBounds.Height < 25.0,
                $"Rotation must remain disabled when IsEnableTwoFingerRotationOnSelection is false, got bounds={afterBounds}");

            var popupContent = new SelectionOptionsPopupContent();
            Check(popupContent.SelectAllButton != null
                  && popupContent.LassoModeButton != null
                  && popupContent.RectangleModeButton != null
                  && popupContent.TwoFingerZoomToggle != null
                  && popupContent.TwoFingerRotationToggle != null
                  && popupContent.FindName("ToggleSwitchSelectionTwoFingerTranslate") == null,
                "SelectionOptionsPopupContent must expose lasso/rectangle modes and keep select-all, zoom, and rotation");

            // Rotation enabled: 90 deg rotation rotates horizontal stroke into vertical
            settings.Gesture.IsEnableTwoFingerRotationOnSelection = true;
            Call(fixture.Window, "ApplySelectionTwoFingerTransform",
                new Vector(0, 0), 1.0, 90.0, new Point(afterBounds.Left + afterBounds.Width / 2, afterBounds.Top + afterBounds.Height / 2));
            var rotatedBounds = stroke.GetBounds();
            Check(rotatedBounds.Height > rotatedBounds.Width,
                $"Expected 90-degree rotation on selection when enabled, got bounds={rotatedBounds}");

            fixture.Window.ClearAllSelection();
            Check(highlightLayer.Visibility == Visibility.Collapsed,
                "Clearing selection must hide SelectedInkHighlightLayer");
        }

        private static void SelectionSupportsLassoAndRectangleModes()
        {
            var settings = TranslationSettings();
            settings.Gesture.UseRectangleSelection = true;
            using var fixture = new Fixture(
                settings, InkCanvasEditingMode.Select, "select");
            var root = (Grid)fixture.Window.Content;
            var inputLayer = new System.Windows.Controls.Canvas
            {
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))
            };
            var marquee = new System.Windows.Shapes.Rectangle
            {
                Visibility = Visibility.Collapsed
            };
            inputLayer.Children.Add(marquee);
            root.Children.Add(inputLayer);
            Set(fixture.Window, "RectangleSelectionInputLayer", inputLayer);
            Set(fixture.Window, "RectangleSelectionMarquee", marquee);
            var overlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "ImageSelectionOverlay", overlay);

            Call(fixture.Window, "UpdateRectangleSelectionInputLayerState");
            Check(inputLayer.Visibility == Visibility.Visible
                  && inputLayer.IsHitTestVisible,
                "Rectangle selection mode did not enable its dedicated input layer");

            var outsideStroke = new Stroke(
                new StylusPointCollection
                {
                    new StylusPoint(420, 140),
                    new StylusPoint(520, 140)
                },
                new DrawingAttributes
                {
                    Color = Colors.Blue,
                    Width = 6,
                    Height = 6,
                    IgnorePressure = true
                });
            fixture.Canvas.Strokes.Add(outsideStroke);
            System.Windows.Controls.InkCanvas.SetLeft(fixture.Image, 170);
            System.Windows.Controls.InkCanvas.SetTop(fixture.Image, 130);
            fixture.Canvas.UpdateLayout();

            Call(fixture.Window, "CompleteRectangleSelection",
                new Rect(120, 100, 220, 140));
            StrokeCollection selected = fixture.Canvas.GetSelectedStrokes();
            Rect imageBounds = (Rect)Call(
                fixture.Window, "GetUIElementBounds", fixture.Image);
            Check(selected.Contains(fixture.Ink)
                  && !selected.Contains(outsideStroke),
                "Rectangle selection did not select exactly the fully enclosed ink strokes");
            Check(Field<HashSet<FrameworkElement>>(
                      fixture.Window, "_selectedElements").Contains(fixture.Image),
                "Rectangle selection omitted an enclosed media element: " +
                $"bounds={imageBounds} visibility={fixture.Image.Visibility} " +
                $"actual={fixture.Image.ActualWidth}x{fixture.Image.ActualHeight}");
            Check(overlay.Visibility == Visibility.Visible,
                "Rectangle selection did not expose the shared selection frame");

            settings.Gesture.UseRectangleSelection = false;
            Call(fixture.Window, "UpdateRectangleSelectionInputLayerState");
            Check(inputLayer.Visibility == Visibility.Collapsed
                  && !inputLayer.IsHitTestVisible,
                "Lasso mode did not release the rectangle selection input layer");

            var popup = new SelectionOptionsPopupContent();
            Check(popup.LassoModeButton != null
                  && popup.RectangleModeButton != null,
                "Selection menu does not expose both lasso and rectangle modes");
        }

        private static void SelectionBoxObbRotationUniformCornersEdgeStretchAndDeviceHandles()
        {
            var settings = TranslationSettings();
            settings.Gesture.IsEnableTwoFingerZoomOnSelection = true;
            settings.Gesture.IsEnableTwoFingerRotationOnSelection = false;
            using var fixture = new Fixture(settings);
            var highlightLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            var selectionOverlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "SelectedInkHighlightLayer", highlightLayer);
            Set(fixture.Window, "ImageSelectionOverlay", selectionOverlay);

            var stroke = new Stroke(new StylusPointCollection(new[]
            {
                new StylusPoint(100, 100),
                new StylusPoint(260, 140)
            }))
            {
                DrawingAttributes = new DrawingAttributes { Width = 4, Height = 4, Color = Colors.Blue }
            };
            fixture.Canvas.Strokes.Add(stroke);
            fixture.Canvas.Select(new StrokeCollection(new[] { stroke }));
            fixture.Window.UpdateCompositeSelectionOverlay();

            // 1. Native InkCanvas move/resize must stay suppressed
            Call(fixture.Window, "SuppressNativeInkCanvasSelectionAdorners");
            Check(!fixture.Canvas.MoveEnabled && !fixture.Canvas.ResizeEnabled,
                $"Expected native InkCanvas MoveEnabled=false and ResizeEnabled=false, got Move={fixture.Canvas.MoveEnabled}, Resize={fixture.Canvas.ResizeEnabled}");

            // 2. OBB rotation keeps frame width/height constant and rotates angle
            double initW = selectionOverlay.CurrentFrameWidth;
            double initH = selectionOverlay.CurrentFrameHeight;
            Check(initW > initH && Math.Abs(selectionOverlay.CurrentAngle) < 0.01,
                $"Expected horizontal initial OBB at angle 0, got w={initW}, h={initH}, angle={selectionOverlay.CurrentAngle}");

            fixture.Window.PrepareCompositeTransformBaseline();
            fixture.Window.RotateCompositeSelection(45.0);
            Check(Math.Abs(selectionOverlay.CurrentFrameWidth - initW) < 1.0
                  && Math.Abs(selectionOverlay.CurrentFrameHeight - initH) < 1.0
                  && Math.Abs(selectionOverlay.CurrentAngle - 45.0) < 0.5,
                $"OBB rotation must preserve frame size and rotate angle to 45, got w={selectionOverlay.CurrentFrameWidth} (init {initW}), h={selectionOverlay.CurrentFrameHeight} (init {initH}), angle={selectionOverlay.CurrentAngle}");

            // 3. Corner drag scales uniformly (aspect ratio preserved) and keeps angle
            double initAspect = initW / initH;
            fixture.Window.PrepareCompositeTransformBaseline();
            fixture.Window.ResizeCompositeSelectionByCorner(new Vector(40, 10), ImageResizeCorner.BottomRight, lockAspect: true);
            double scaledAspect = selectionOverlay.CurrentFrameWidth / selectionOverlay.CurrentFrameHeight;
            Check(Math.Abs(scaledAspect - initAspect) < 0.01
                  && Math.Abs(selectionOverlay.CurrentAngle - 45.0) < 0.5,
                $"Corner drag must scale uniformly keeping aspect {initAspect:F3} and angle 45, got w={selectionOverlay.CurrentFrameWidth:F2}, h={selectionOverlay.CurrentFrameHeight:F2}, aspect={scaledAspect:F3}, angle={selectionOverlay.CurrentAngle:F2}");

            // 4. Edge drag stretches 1 axis only (at angle 0)
            fixture.Window.ClearAllSelection();
            fixture.Canvas.Select(new StrokeCollection(new[] { stroke }));
            fixture.Window.UpdateCompositeSelectionOverlay();
            double baseW = selectionOverlay.CurrentFrameWidth;
            double baseH = selectionOverlay.CurrentFrameHeight;
            fixture.Window.PrepareCompositeTransformBaseline();
            fixture.Window.ResizeCompositeSelectionByCorner(new Vector(30, 0), ImageResizeCorner.Right, lockAspect: false);
            Check(Math.Abs((selectionOverlay.CurrentFrameWidth - baseW) - 30.0) < 0.5
                  && Math.Abs(selectionOverlay.CurrentFrameHeight - baseH) < 0.5,
                $"Right edge drag must stretch width by ~30 and keep height constant, before=({baseW:F2},{baseH:F2}), after=({selectionOverlay.CurrentFrameWidth:F2},{selectionOverlay.CurrentFrameHeight:F2})");

            // 5. Device-adaptive handle visibility
            fixture.Window.MarkCanvasPointerSource(isMouse: true);
            Check(selectionOverlay.AreCornerHandlesVisible
                  && selectionOverlay.AreEdgeHandlesVisible
                  && selectionOverlay.IsRotationHandleVisible,
                "Mouse mode must show corner, edge, and rotation handles");

            fixture.Window.MarkCanvasPointerSource(isMouse: false, isPen: true);
            Check(selectionOverlay.AreCornerHandlesVisible
                  && selectionOverlay.AreEdgeHandlesVisible
                  && selectionOverlay.IsRotationHandleVisible,
                "Pen mode must show corner, edge, and rotation handles");

            fixture.Window.MarkCanvasPointerSource(isMouse: false, isPen: false);
            Check(!selectionOverlay.AreCornerHandlesVisible
                  && selectionOverlay.AreEdgeHandlesVisible
                  && selectionOverlay.IsRotationHandleVisible,
                "Touch mode with Zoom=true, Rotation=false must hide corners, keep edges and rotation visible");

            settings.Gesture.IsEnableTwoFingerRotationOnSelection = true;
            fixture.Window.UpdateSelectionOverlayHandleVisibility();
            Check(!selectionOverlay.AreCornerHandlesVisible
                  && selectionOverlay.AreEdgeHandlesVisible
                  && !selectionOverlay.IsRotationHandleVisible,
                "Touch mode with Zoom=true, Rotation=true must hide corners and rotation, keep edges visible");

            settings.Gesture.IsEnableTwoFingerZoomOnSelection = false;
            fixture.Window.UpdateSelectionOverlayHandleVisibility();
            Check(selectionOverlay.AreCornerHandlesVisible
                  && selectionOverlay.AreEdgeHandlesVisible
                  && !selectionOverlay.IsRotationHandleVisible,
                "Touch mode with Zoom=false, Rotation=true must show corners and edges, hide rotation");

            settings.Gesture.IsEnableTwoFingerRotationOnSelection = false;
            fixture.Window.UpdateSelectionOverlayHandleVisibility();
            Check(selectionOverlay.AreCornerHandlesVisible
                  && selectionOverlay.AreEdgeHandlesVisible
                  && selectionOverlay.IsRotationHandleVisible,
                "Touch mode with Zoom=false, Rotation=false must show all handles");
        }

        private static void SelectionTwoFingerZoomFollowedBySingleFingerMoveDoesNotSnapBack()
        {
            var settings = TranslationSettings();
            settings.Gesture.IsEnableTwoFingerZoomOnSelection = true;
            settings.Gesture.IsEnableTwoFingerRotationOnSelection = true;
            using var fixture = new Fixture(settings);
            var highlightLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            var selectionOverlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "SelectedInkHighlightLayer", highlightLayer);
            Set(fixture.Window, "ImageSelectionOverlay", selectionOverlay);

            var stroke = new Stroke(new StylusPointCollection(new[]
            {
                new StylusPoint(100, 100),
                new StylusPoint(200, 100)
            }))
            {
                DrawingAttributes = new DrawingAttributes { Width = 4, Height = 4, Color = Colors.Red }
            };
            var originalPoints = stroke.StylusPoints.Clone();
            fixture.Canvas.Strokes.Add(stroke);
            fixture.Canvas.Select(new StrokeCollection(new[] { stroke }));
            fixture.Window.UpdateCompositeSelectionOverlay();

            var highlightVisual = Field<DrawingVisual>(fixture.Window, "_selectedInkHighlightVisual");
            Check(highlightVisual != null, "Expected _selectedInkHighlightVisual to be created");
            var highlightBounds = highlightVisual.ContentBounds;
            double originalWidth = stroke.GetBounds().Width;
            double originalHeight = stroke.GetBounds().Height;
            Check(!highlightBounds.IsEmpty && highlightBounds.Height <= originalHeight + 3.0,
                $"Expected thin selection highlight (<= da.Width+3), strokeBounds={stroke.GetBounds()}, highlightBounds={highlightBounds}");

            fixture.Window.PrepareCompositeTransformBaseline();
            Call(fixture.Window, "ApplySelectionTwoFingerTransform",
                new Vector(20, 10), 2.0, 30.0, new Point(150, 100));

            var zoomedBounds = stroke.GetBounds();
            double zoomedDaWidth = stroke.DrawingAttributes.Width;
            double zoomedFrameW = selectionOverlay.CurrentFrameWidth;
            double zoomedFrameH = selectionOverlay.CurrentFrameHeight;
            double zoomedAngle = selectionOverlay.CurrentAngle;
            Check(zoomedBounds.Width > originalWidth * 1.5 && zoomedDaWidth > 6.0,
                $"Expected stroke to zoom ~2x and thicken, beforeW={originalWidth}, after={zoomedBounds}, daW={zoomedDaWidth}");

            // Simulate lifting 1 finger and moving the remaining finger slightly
            fixture.Window.MoveCompositeSelection(new Vector(15, -5));
            var movedBounds = stroke.GetBounds();
            Check(Math.Abs(movedBounds.Width - zoomedBounds.Width) < 1.0
                  && Math.Abs(movedBounds.Height - zoomedBounds.Height) < 1.0
                  && Math.Abs((movedBounds.Left - zoomedBounds.Left) - 15.0) < 1.0
                  && Math.Abs((movedBounds.Top - zoomedBounds.Top) - (-5.0)) < 1.0,
                $"Single-finger move after two-finger zoom must NOT snap back, zoomed={zoomedBounds}, moved={movedBounds}");
            Check(Math.Abs(selectionOverlay.CurrentFrameWidth - zoomedFrameW) < 0.5
                  && Math.Abs(selectionOverlay.CurrentFrameHeight - zoomedFrameH) < 0.5
                  && Math.Abs(selectionOverlay.CurrentAngle - zoomedAngle) < 0.5,
                $"OBB must stay zoomed & rotated after single-finger move, zoomed=({zoomedFrameW:F2},{zoomedFrameH:F2},{zoomedAngle:F2}), moved=({selectionOverlay.CurrentFrameWidth:F2},{selectionOverlay.CurrentFrameHeight:F2},{selectionOverlay.CurrentAngle:F2})");
            Check(highlightVisual.Transform != null && !highlightVisual.Transform.Value.IsIdentity,
                "Highlight visual must track transform via MatrixTransform during interactive gesture");

            var committedPoint0 = stroke.StylusPoints[0];
            Call(fixture.Window, "CommitCompositeTransformHistory");
            Check(highlightVisual.Transform == null || highlightVisual.Transform.Value.IsIdentity,
                "Highlight visual transform must reset to Identity after CommitCompositeTransformHistory rebake");
            Check(Math.Abs(stroke.StylusPoints[0].X - committedPoint0.X) < 0.01
                  && Math.Abs(stroke.StylusPoints[0].Y - committedPoint0.Y) < 0.01
                  && Math.Abs(stroke.StylusPoints[0].Y - originalPoints[0].Y) > 20.0,
                $"Stroke must retain final zoomed/moved position after commit, orig={originalPoints[0]}, expected={committedPoint0}, actual={stroke.StylusPoints[0]}");

            // Undo must restore original pre-zoom points and DrawingAttributes
            var tm = Field<TimeMachine>(fixture.Window, "timeMachine");
            Check(tm != null && tm.CanUndo, "CommitCompositeTransformHistory must record an Undo entry");
        }

        private static void RawInputGestureResumesAfterSingleFingerLift()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.ContinuousCanvasInput = true;
            settings.Gesture.IsEnableTwoFingerTranslate = true;
            settings.Gesture.IsEnableTwoFingerZoom = true;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);
            Set(fixture.Window, "_currentToolMode", "pen");
            fixture.Canvas.EditingMode = InkCanvasEditingMode.Ink;

            Call(fixture.Window, "HandleRawContactDown",
                new ContactTracker.ContactEvent(1, ContactTracker.Kind.Down, 100, 100, 4f, 4f, 0.5f, 4, 4), 1000L);
            Call(fixture.Window, "HandleRawContactDown",
                new ContactTracker.ContactEvent(2, ContactTracker.Kind.Down, 200, 100, 4f, 4f, 0.5f, 4, 4), 1001L);
            Check(Field<bool>(fixture.Window, "_rawGestureActive"),
                "Two raw contacts must activate raw two-finger gesture");

            // Lift finger 2 while keeping finger 1 down
            Call(fixture.Window, "HandleRawContactUp",
                new ContactTracker.ContactEvent(2, ContactTracker.Kind.Up, 200, 100, 4f, 4f, 0.5f, 4, 4));
            Check(!Field<bool>(fixture.Window, "_rawGestureActive")
                  && Field<bool>(fixture.Window, "_rawGestureCompleted"),
                "Lifting one of two raw contacts must pause gesture and suppress stray ink on remaining finger");

            // Re-place a second finger while finger 1 is still held: must immediately resume gesture
            Call(fixture.Window, "HandleRawContactDown",
                new ContactTracker.ContactEvent(3, ContactTracker.Kind.Down, 220, 100, 4f, 4f, 0.5f, 4, 4), 2000L);
            Check(Field<bool>(fixture.Window, "_rawGestureActive")
                  && !Field<bool>(fixture.Window, "_rawGestureCompleted"),
                "Re-placing a second raw contact while one finger remains held must immediately resume the gesture");

            Call(fixture.Window, "HandleRawContactUp",
                new ContactTracker.ContactEvent(1, ContactTracker.Kind.Up, 100, 100, 4f, 4f, 0.5f, 4, 4));
            Call(fixture.Window, "HandleRawContactUp",
                new ContactTracker.ContactEvent(3, ContactTracker.Kind.Up, 220, 100, 4f, 4f, 0.5f, 4, 4));
        }

        private static void RawInputTwoFingerPanStaysTranslationOnly()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.ContinuousCanvasInput = true;
            settings.Gesture.IsEnableTwoFingerTranslate = true;
            settings.Gesture.IsEnableTwoFingerZoom = true;
            settings.Gesture.IsEnableTwoFingerRotation = true;
            settings.Gesture.IsEnableTwoFingerTranslateBoard = true;
            settings.Gesture.IsEnableTwoFingerZoomBoard = true;
            settings.Gesture.IsEnableTwoFingerRotationBoard = true;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);
            Set(fixture.Window, "_currentMode", 0);
            Set(fixture.Window, "_currentToolMode", "pen");

            Call(fixture.Window, "HandleRawContactDown",
                RawContactEvent(401, "Down", 100, 200), 0L);
            Call(fixture.Window, "HandleRawContactDown",
                RawContactEvent(402, "Down", 300, 200), 0L);
            Check(Field<bool>(fixture.Window, "_rawGestureActive"),
                "Two raw contacts did not enter the gesture path");

            // Establish the baseline while both contacts are still at their down positions.
            Call(fixture.Window, "HandleRawContactMove",
                RawContactEvent(401, "Move", 100, 200), 0L);
            Call(fixture.Window, "HandleRawContactMove",
                RawContactEvent(402, "Move", 300, 200), 0L);

            // Both fingers move along the same vector, but the second touch controller reports
            // one frame later. Per-contact deltas must not turn that transient span change into
            // rotation or zoom while the gesture is only panning.
            static Matrix ExpectedFrame(Point a, Point b, Point nextA, Point nextB)
            {
                var previousCenter = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                var currentCenter = new Point((nextA.X + nextB.X) / 2, (nextA.Y + nextB.Y) / 2);
                double previousLength = (b - a).Length;
                double currentLength = (nextB - nextA).Length;
                double scale = currentLength / previousLength;
                double angle = Math.Atan2(nextB.Y - nextA.Y, nextB.X - nextA.X)
                               - Math.Atan2(b.Y - a.Y, b.X - a.X);
                var expected = Matrix.Identity;
                expected.Translate(currentCenter.X - previousCenter.X,
                    currentCenter.Y - previousCenter.Y);
                expected.RotateAt(angle * 180.0 / Math.PI, currentCenter.X, currentCenter.Y);
                expected.ScaleAt(scale, scale, currentCenter.X, currentCenter.Y);
                return expected;
            }

            var originalPoint = fixture.Ink.StylusPoints[0].ToPoint();
            var firstMove = new Point(130, 160);
            Call(fixture.Window, "HandleRawContactMove",
                RawContactEvent(401, "Move", (float)firstMove.X, (float)firstMove.Y), 0L);
            var expectedFirst = ExpectedFrame(new Point(100, 200), new Point(300, 200),
                firstMove, new Point(300, 200));
            var actualFirst = Field<Matrix>(fixture.Window, "_canvasGestureDeferredMatrix")
                .Transform(originalPoint);
            Near(actualFirst, expectedFirst.Transform(originalPoint),
                "One-contact raw update used the wrong rotation/zoom pivot");

            Call(fixture.Window, "HandleRawContactMove",
                RawContactEvent(402, "Move", 330, 160), 0L);
            var translated = Field<Matrix>(fixture.Window, "_canvasGestureDeferredMatrix")
                .Transform(originalPoint);
            Near(translated, new Point(originalPoint.X + 30, originalPoint.Y - 40),
                "Catching up the second raw contact did not cancel the transient transform");

            Call(fixture.Window, "HandleRawContactUp",
                RawContactEvent(401, "Up", 130, 160));
            Call(fixture.Window, "HandleRawContactUp",
                RawContactEvent(402, "Up", 330, 160));
            Pump();
            Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(230, 110),
                "Asynchronous two-finger pan introduced rotation or zoom drift");
            Check(Math.Abs(fixture.Ink.StylusPoints[1].X - 270) < 0.05
                  && Math.Abs(fixture.Ink.StylusPoints[1].Y - 130) < 0.05,
                "Asynchronous two-finger pan distorted the second ink point");
        }

        private static void FloatingBarPointerDragTracksWithoutOvershootAndIsolatesSuppression()
        {
            Check(Ink_Canvas.Windows.FloatingToolbarWindow.HeadPointerMoveCoalescePriority < DispatcherPriority.Input,
                $"Floating bar move coalescing priority ({Ink_Canvas.Windows.FloatingToolbarWindow.HeadPointerMoveCoalescePriority}) " +
                "must stay below DispatcherPriority.Input so SetWindowPos does not preempt queued touch packets");

            // 1. Fast swipe + sudden stop: exact 1:1 tracking anchored at Down, zero overshoot and zero oscillation.
            var tracker = new FloatingBarPointerDragTracker();
            long t = 1000;
            var downScreen = new Point(200, 300);
            var downOwner = new Point(100, 150);
            Check(tracker.TryBegin(FloatingBarDirectDragSource.Win32Pointer, 11, downScreen, downOwner, t),
                "Win32Pointer drag session should begin");
            Check(!tracker.TryBegin(FloatingBarDirectDragSource.Win32Pointer, 12, new Point(210, 300), new Point(105, 150), t),
                "Second concurrent pointer must not steal active drag session");

            double windowAnchorX = 500;
            double windowAnchorY = 600;
            double windowX = windowAnchorX;
            double windowY = windowAnchorY;
            Point? dragAnchorScreen = null;

            // Fast swipe: first update already jumps +60px (30 DIP) past threshold, then +220px, then sudden stop.
            var swipePoints = new[]
            {
                new Point(260, 300),
                new Point(360, 310),
                new Point(480, 320),
                new Point(480, 320),
                new Point(480, 320),
                new Point(480, 320)
            };

            for (int i = 0; i < swipePoints.Length; i++)
            {
                t += 8;
                var px = swipePoints[i];
                var owner = new Point(px.X / 2.0, px.Y / 2.0);
                Check(tracker.TryUpdate(
                    FloatingBarDirectDragSource.Win32Pointer, 11, px, owner,
                    minHorizontalDragDip: 4, minVerticalDragDip: 4, nowTick: t,
                    out bool startedNow, out Point beginOwner, out Point beginScreen, out bool shouldMove),
                    $"Active pointer update {i} should be accepted");
                Check(shouldMove, $"Fast swipe update {i} should move");
                if (i == 0)
                {
                    Check(startedNow, "First update past threshold should start drag");
                    Check(beginScreen == downScreen && beginOwner == downOwner,
                        $"Drag must anchor to Down ({downScreen}) instead of slipping to first Move ({px})");
                    dragAnchorScreen = beginScreen;
                }
                else
                {
                    Check(!startedNow, "Subsequent updates must not re-fire drag start");
                }

                windowX = windowAnchorX + (px.X - dragAnchorScreen.Value.X);
                windowY = windowAnchorY + (px.Y - dragAnchorScreen.Value.Y);
                double expectedX = windowAnchorX + (px.X - downScreen.X);
                double expectedY = windowAnchorY + (px.Y - downScreen.Y);
                Check(Math.Abs(windowX - expectedX) < 0.001 && Math.Abs(windowY - expectedY) < 0.001,
                    $"Step {i}: expected exact 1:1 position ({expectedX},{expectedY}), got ({windowX},{windowY})");
                Check(windowX <= windowAnchorX + 280.001,
                    $"Fast swipe overshot target: windowX={windowX}");
            }

            // Long drag (>500ms) keeps promoted mouse & WISP touch suppressed until lift + cooldown.
            t += 400;
            Check(tracker.TryUpdate(
                FloatingBarDirectDragSource.Win32Pointer, 11, new Point(482, 320), new Point(241, 160),
                4, 4, t, out _, out _, out _, out _),
                "Long drag update should succeed");
            Check(tracker.ShouldSuppressPromotedMouse(t + 400),
                "Promoted mouse suppression must refresh during drags longer than 500ms");

            // WISP touch device suppression is isolated to the suppressed device ID only.
            Check(tracker.ShouldSuppressWpfTouchDown(t), "Concurrent WISP TouchDown must be suppressed");
            tracker.MarkSuppressedWpfTouchDevice(7);
            Check(tracker.ConsumeSuppressedWpfTouchMoveOrUp(7, isUp: false),
                "Suppressed WISP touch device Move must be swallowed");
            Check(!tracker.ConsumeSuppressedWpfTouchMoveOrUp(8, isUp: false),
                "Other touch device Move must not be swallowed");

            // Wrong pointer ID or wrong source must not end the active drag.
            Check(!tracker.TryEnd(
                FloatingBarDirectDragSource.Win32Pointer, 99, new Point(10, 10), new Point(5, 5),
                canceled: false, nowTick: t + 10, out _, out _, out _),
                "Unrelated pointer ID must not end active drag");
            Check(!tracker.TryEnd(
                FloatingBarDirectDragSource.RawInput, 11, new Point(10, 10), new Point(5, 5),
                canceled: false, nowTick: t + 10, out _, out _, out _),
                "Mismatched source must not end active drag");

            // Final Up delivers exact lift-off coordinates.
            var liftScreen = new Point(485, 324);
            var liftOwner = new Point(242.5, 162);
            t += 20;
            Check(tracker.TryEnd(
                FloatingBarDirectDragSource.Win32Pointer, 11, liftScreen, liftOwner,
                canceled: false, nowTick: t,
                out bool wasDragStarted, out Point finalOwner, out Point finalScreen),
                "Active pointer Up should finish drag");
            Check(wasDragStarted, "Swipe must finish as drag, not click");
            Check(finalScreen == liftScreen && finalOwner == liftOwner,
                $"Lift-off coordinates must be applied: got {finalScreen} / {finalOwner}");
            Check(!tracker.IsActive, "Tracker must be inactive after Up");
            Check(tracker.ConsumeSuppressedWpfTouchMoveOrUp(7, isUp: true),
                "Trailing WISP TouchUp for suppressed device must still be swallowed after WM_POINTERUP");
            Check(!tracker.ConsumeSuppressedWpfTouchMoveOrUp(7, isUp: true),
                "Suppressed WISP touch device ID must clear after Up");
            Check(!tracker.ShouldSuppressPromotedMouse(t + FloatingBarPointerDragTracker.SuppressionWindowMs + 1),
                "Suppression window should expire after cooldown");

            // 2. Tap within drag threshold finishes as click (wasDragStarted == false).
            t += 1000;
            Check(tracker.TryBegin(FloatingBarDirectDragSource.RawInput, 5, new Point(100, 100), new Point(50, 50), t),
                "Win7 RawInput source should start session");
            Check(tracker.TryUpdate(
                FloatingBarDirectDragSource.RawInput, 5, new Point(103, 102), new Point(51.5, 51),
                4, 4, t + 10, out bool tapStarted, out _, out _, out bool tapShouldMove),
                "Sub-threshold update should succeed");
            Check(!tapStarted && !tapShouldMove, "Sub-threshold jitter must not start drag or move window");
            Check(tracker.TryEnd(
                FloatingBarDirectDragSource.RawInput, 5, new Point(102, 101), new Point(51, 50.5),
                canceled: false, nowTick: t + 20, out bool tapWasDrag, out _, out _),
                "Tap Up should end session");
            Check(!tapWasDrag, "Sub-threshold tap must complete as click");

            // 3. Cancellation after drag starts reports wasDragStarted == true and clears active session.
            t += 1000;
            Check(tracker.TryBegin(FloatingBarDirectDragSource.RawInput, 6, new Point(100, 100), new Point(50, 50), t),
                "RawInput drag session should begin");
            Check(tracker.TryUpdate(
                FloatingBarDirectDragSource.RawInput, 6, new Point(140, 100), new Point(70, 50),
                4, 4, t + 10, out bool rawDragStarted, out _, out _, out _),
                "RawInput drag past threshold should start");
            Check(rawDragStarted, "RawInput update past threshold should start drag");
            Check(tracker.Cancel(t + 20, out bool canceledWasDrag) && canceledWasDrag && !tracker.IsActive,
                "Cancel must report drag-in-progress and reset tracker");

            // 4. Raw vs predicted pointer resolution and signed negative multi-monitor lParam decoding.
            Point rawPreferred = FloatingBarPointerDragTracker.ResolvePointerScreenPoint(
                rawX: 500, rawY: 300, predictedX: 545, predictedY: 315, lParam: IntPtr.Zero, hasPointerInfo: true);
            Check(rawPreferred == new Point(500, 300),
                $"Expected unpredicted ptPixelLocationRaw (500,300), got {rawPreferred}");

            Point missingRawFallback = FloatingBarPointerDragTracker.ResolvePointerScreenPoint(
                rawX: 0, rawY: 0, predictedX: 600, predictedY: 400, lParam: IntPtr.Zero, hasPointerInfo: true);
            Check(missingRawFallback == new Point(600, 400),
                $"Expected fallback to ptPixelLocation when raw is missing, got {missingRawFallback}");

            Point genuineCornerTouch = FloatingBarPointerDragTracker.ResolvePointerScreenPoint(
                rawX: 0, rawY: 0, predictedX: 2, predictedY: 1, lParam: IntPtr.Zero, hasPointerInfo: true);
            Check(genuineCornerTouch == new Point(0, 0),
                $"Genuine (0,0) corner touch should keep raw coordinate, got {genuineCornerTouch}");

            IntPtr negativeLParam = new IntPtr(((unchecked((ushort)(short)-120)) << 16) | unchecked((ushort)(short)-320));
            Point multiMonNegative = FloatingBarPointerDragTracker.ResolvePointerScreenPoint(
                0, 0, 0, 0, negativeLParam, hasPointerInfo: false);
            Check(multiMonNegative == new Point(-320, -120),
                $"Negative multi-monitor lParam must sign-extend, got {multiMonNegative}");
        }

        private static void RawInputPenStylusUpSkipsBothHandlersAndClearsState()
        {
            var settings = TranslationSettings();
            settings.Canvas.MouseCursorType = 0;
            using var fixture = new Fixture(settings);
            var suppressed = Field<HashSet<int>>(fixture.Window, "_rawSuppressedWpfPenIds");
            var finishing = Field<Dictionary<int, int>>(fixture.Window, "_rawFinishingWpfPenUpTimestamps");

            suppressed.Add(42);
            Check(fixture.Window.ShouldSkipRawOwnedPenStylusId(42, 1000, isUp: false),
                "Active raw-owned pen stylus ID must be skipped on Move/Down");

            fixture.Window.MarkRawOwnedPenStylusUp(42, 1234);
            Check(!suppressed.Contains(42),
                "MarkRawOwnedPenStylusUp must remove stylus ID from active suppressed set");
            Check(fixture.Window.ShouldSkipRawOwnedPenStylusId(42, 1234, isUp: true),
                "First StylusUp handler (inkCanvas_StylusUp) must skip the finishing raw-owned pen up");
            Check(fixture.Window.ShouldSkipRawOwnedPenStylusId(42, 1234, isUp: true),
                "Second StylusUp handler (MainWindow_StylusUp) must also skip the same finishing pen up");
            Check(!fixture.Window.ShouldSkipRawOwnedPenStylusId(42, 9999, isUp: true),
                "A subsequent StylusUp with a different timestamp must not be skipped");

            suppressed.Add(42);
            Check(fixture.Window.ShouldSkipRawOwnedPenStylusId(42, 5678, isUp: true),
                "Direct StylusUp skip without PreviewStylusUp must still skip the first handler");
            Check(fixture.Window.ShouldSkipRawOwnedPenStylusId(42, 5678, isUp: true),
                "Direct StylusUp skip without PreviewStylusUp must also skip the second handler");
            Check(!fixture.Window.ShouldSkipRawOwnedPenStylusId(42, 5678, isUp: false),
                "Finishing pen up must not keep active suppression for subsequent non-up events");

            suppressed.Add(7);
            fixture.Window.MarkRawOwnedPenStylusUp(42, 7777);
            Call(fixture.Window, "AbortRawContacts");
            Check(suppressed.Count == 0 && finishing.Count == 0,
                "AbortRawContacts must clear both active and finishing raw-owned pen tracking sets");

            Set(fixture.Window, "_penSystemCursorHidden", true);
            Set(fixture.Window, "_penCursorInContact", true);
            fixture.Canvas.EditingMode = InkCanvasEditingMode.Ink;
            fixture.Canvas.Cursor = Cursors.None;
            Call(fixture.Window, "ClearActivePenDrawingCursor", true);
            Check(!Field<bool>(fixture.Window, "_penSystemCursorHidden")
                  && !Field<bool>(fixture.Window, "_penCursorInContact")
                  && fixture.Canvas.UseCustomCursor
                  && fixture.Canvas.ForceCursor
                  && fixture.Canvas.Cursor == Cursors.Arrow,
                "ClearActivePenDrawingCursor must restore Cursors.Arrow when leaving hover/contact");
        }

        private static void PenWetToDryHandoffStabilityRules()
        {
            Check(Math.Abs(StrokeVisual.PressureToVisualScale(0f, false) - 0.25) < 0.0001
                  && Math.Abs(StrokeVisual.PressureToVisualScale(0.5f, false) - 1.0) < 0.0001
                  && Math.Abs(StrokeVisual.PressureToVisualScale(1f, false) - 1.75) < 0.0001
                  && Math.Abs(StrokeVisual.PressureToVisualScale(-0.2f, false) - 0.25) < 0.0001
                  && Math.Abs(StrokeVisual.PressureToVisualScale(1.4f, false) - 1.75) < 0.0001
                  && Math.Abs(StrokeVisual.PressureToVisualScale(0.2f, true) - 1.0) < 0.0001,
                "StrokeVisual.PressureToVisualScale must match WPF/GPU dry-ink formula 0.25 + 1.5 * clamp(p, 0, 1)");

            long freq = Stopwatch.Frequency;
            long start = 1000;
            TimeSpan lastRt = TimeSpan.MinValue;
            int frames = 0;
            TimeSpan frame0 = TimeSpan.FromMilliseconds(16);
            for (int i = 0; i < 5; i++)
            {
                Check(!InkLiveRender.ShouldCompleteDeferredClear(
                    frame0, ref lastRt, ref frames, 3, start, start + freq / 10, 40.0),
                    "Duplicate RenderingTime callbacks in the same frame must not complete deferred wet-ink clear");
            }
            Check(frames == 1, $"Expected 1 unique frame after duplicate ticks, got {frames}");

            TimeSpan frame1 = TimeSpan.FromMilliseconds(32);
            TimeSpan frame2 = TimeSpan.FromMilliseconds(48);
            TimeSpan frame3 = TimeSpan.FromMilliseconds(64);
            Check(!InkLiveRender.ShouldCompleteDeferredClear(
                frame1, ref lastRt, ref frames, 3, start, start + freq / 100, 40.0),
                "Second unique frame must not complete opaque deferred clear");
            Check(!InkLiveRender.ShouldCompleteDeferredClear(
                frame2, ref lastRt, ref frames, 3, start, start + (long)(freq * 0.030), 40.0),
                "Third unique frame before minElapsedMs must wait for scanout floor");
            Check(InkLiveRender.ShouldCompleteDeferredClear(
                frame3, ref lastRt, ref frames, 3, start, start + (long)(freq * 0.048), 40.0),
                "Deferred clear must complete once both unique frame count and elapsed floor are met");

            TimeSpan transLast = TimeSpan.MinValue;
            int transFrames = 0;
            Check(InkLiveRender.ShouldCompleteDeferredClear(
                frame0, ref transLast, ref transFrames, 1, start, start, 0.0),
                "Translucent deferred clear must complete on 1 unique frame with 0ms floor");

            var previous = SettingsManager.Settings;
            try
            {
                var settings = TranslationSettings();
                settings.Canvas.EnableInkFade = false;
                settings.Canvas.DisablePressure = false;
                settings.Canvas.EnablePressureTouchMode = false;
                settings.Canvas.InkStyle = 3;
                settings.Canvas.VelocityBrushTipMix = 0.45;
                settings.InkToShape.IsInkToShapeEnabled = false;
                settings.InkToShape.EnableWinRtHandwritingStrokeBeautify = false;
                using var fixture = new Fixture(settings);
                Set(fixture.Window, "penType", 0);

                var penPoints = new StylusPointCollection
                {
                    new StylusPoint(10, 10, 0.15f),
                    new StylusPoint(20, 10, 0.35f),
                    new StylusPoint(40, 10, 0.60f),
                    new StylusPoint(90, 10, 0.85f)
                };
                var penStroke = new Stroke(penPoints)
                {
                    DrawingAttributes = new DrawingAttributes { Width = 6, Height = 6, IgnorePressure = false }
                };
                Call(fixture.Window, "ProcessCommittedStroke", penStroke);
                // HardwarePressure preserves real varying pressure cleanly (smoothly within original range, not overwritten by speed simulation).
                Check(penStroke.StylusPoints[0].PressureFactor < penStroke.StylusPoints[3].PressureFactor
                      && Math.Abs(penStroke.StylusPoints[0].PressureFactor - 0.15f) < 0.01f
                      && Math.Abs(penStroke.StylusPoints[3].PressureFactor - 0.85f) < 0.05f,
                    "ProcessCommittedStroke must preserve real hardware pen pressure instead of rewriting it with simulated speed pressure");

                var touchPoints = new StylusPointCollection
                {
                    new StylusPoint(10, 50, 0.5f),
                    new StylusPoint(12, 50, 0.5f),
                    new StylusPoint(60, 50, 0.5f),
                    new StylusPoint(140, 50, 0.5f)
                };
                var touchStroke = new Stroke(touchPoints)
                {
                    DrawingAttributes = new DrawingAttributes { Width = 6, Height = 6, IgnorePressure = false }
                };
                Call(fixture.Window, "ProcessCommittedStroke", touchStroke);
                bool modified = touchStroke.StylusPoints.Any(p => Math.Abs(p.PressureFactor - 0.5f) > 0.01f);
                Check(modified,
                    "Constant-pressure touch/mouse strokes must still receive Inkeys simulated brush tip");
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        private static void InkeysBrushTipAndDeviceWidthModes()
        {
            var settings = new Settings();
            settings.Canvas.DisablePressure = false;
            settings.Canvas.PointerBrushTipMode = 0;
            settings.Canvas.PenPressureWidthMode = 0;
            settings.Canvas.InkStyle = 3;

            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Mouse, 0.5f, false)
                  == InkStrokeWidthMode.SimulatedPressure,
                "Mouse must use SimulatedPressure when PointerBrushTipMode=0");
            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Touch, 0.5f, false)
                  == InkStrokeWidthMode.SimulatedPressure,
                "Normal touch must use SimulatedPressure when PointerBrushTipMode=0");
            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Touch, 0.72f, false)
                  == InkStrokeWidthMode.HardwarePressure,
                "Pressure-sensitive touch must upgrade to HardwarePressure when PenPressureWidthMode=0");
            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Pen, 0.35f, false)
                  == InkStrokeWidthMode.HardwarePressure,
                "Pen must use HardwarePressure when PenPressureWidthMode=0");
            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Pen, 0.35f, true)
                  == InkStrokeWidthMode.Fixed,
                "Highlighter must always use Fixed width");

            settings.Canvas.PointerBrushTipMode = 1;
            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Mouse, 0.5f, false)
                  == InkStrokeWidthMode.Fixed,
                "Mouse must use Fixed when PointerBrushTipMode=1");
            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Pen, 0.4f, false)
                  == InkStrokeWidthMode.HardwarePressure,
                "Pen must still use HardwarePressure when only PointerBrushTipMode=1");

            settings.Canvas.PenPressureWidthMode = 1;
            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Pen, 0.4f, false)
                  == InkStrokeWidthMode.SimulatedPressure,
                "Pen must use SimulatedPressure when PenPressureWidthMode=1");
            settings.Canvas.PenPressureWidthMode = 2;
            Check(InkeysStrokeWidthEstimator.ResolveMode(settings, StrokeInputSourceKind.Pen, 0.4f, false)
                  == InkStrokeWidthMode.Fixed,
                "Pen must use Fixed when PenPressureWidthMode=2");

            // Simulated pressure + taper + tangency
            var simStroke = new Stroke(new StylusPointCollection(
                Enumerable.Range(0, 20).Select(i => new StylusPoint(10 + i * 6.0, 20, 0.5f))))
            {
                DrawingAttributes = new DrawingAttributes { Width = 8, Height = 8, IgnorePressure = false }
            };
            InkeysStrokeWidthEstimator.ApplyOfflineSimulatedPressure(simStroke);
            Check(simStroke.StylusPoints[simStroke.StylusPoints.Count - 1].PressureFactor
                  < simStroke.StylusPoints[simStroke.StylusPoints.Count / 2].PressureFactor,
                "Inkeys simulated brush tip must taper the stroke tail cleanly");
            for (int i = 1; i < simStroke.StylusPoints.Count; i++)
            {
                double dist = (simStroke.StylusPoints[i].ToPoint() - simStroke.StylusPoints[i - 1].ToPoint()).Length;
                double r0 = 4.0 * InkeysStrokeWidthEstimator.PressureFactorToScale(simStroke.StylusPoints[i - 1].PressureFactor);
                double r1 = 4.0 * InkeysStrokeWidthEstimator.PressureFactorToScale(simStroke.StylusPoints[i].PressureFactor);
                Check(Math.Abs(r1 - r0) <= dist * 0.96 + 0.05,
                    $"Inkeys capsule tangency violated at segment {i}: |dr|={Math.Abs(r1 - r0):F3}, dist={dist:F3}");
            }

            // One-shot migration from legacy settings
            var previous = SettingsManager.Settings;
            try
            {
                var legacyOff = new Settings { BrushTipModesMigrated = false };
                legacyOff.Canvas.InkStyle = 2;
                SettingsManager.Settings = legacyOff;
                Check(SettingsManager.MigrateBrushTipSettings()
                      && legacyOff.Canvas.PointerBrushTipMode == 1
                      && legacyOff.Canvas.PenPressureWidthMode == 0
                      && !SettingsManager.MigrateBrushTipSettings(),
                    "Legacy InkStyle=2 must migrate once to PointerBrushTipMode=1 while keeping pen hardware pressure");

                var legacyNoPressure = new Settings { BrushTipModesMigrated = false };
                legacyNoPressure.Canvas.DisablePressure = true;
                SettingsManager.Settings = legacyNoPressure;
                Check(SettingsManager.MigrateBrushTipSettings()
                      && legacyNoPressure.Canvas.PointerBrushTipMode == 1
                      && legacyNoPressure.Canvas.PenPressureWidthMode == 2,
                    "Legacy DisablePressure=true must migrate to Fixed for both pointer and pen");

                var legacyPointSet = new Settings { BrushTipModesMigrated = false };
                legacyPointSet.Canvas.InkStyle = 0;
                SettingsManager.Settings = legacyPointSet;
                Check(SettingsManager.MigrateBrushTipSettings()
                      && legacyPointSet.Canvas.PointerBrushTipMode == 0
                      && legacyPointSet.Canvas.PenPressureWidthMode == 0
                      && legacyPointSet.Canvas.InkStyle == 3,
                    "Legacy InkStyle=0 must migrate to unified Inkeys SimulatedPressure");

                // ProcessCommittedStroke respects PenPressureWidthMode=1 and =2
                var runSettings = TranslationSettings();
                runSettings.Canvas.EnableInkFade = false;
                runSettings.Canvas.DisablePressure = false;
                runSettings.InkToShape.IsInkToShapeEnabled = false;
                runSettings.InkToShape.EnableWinRtHandwritingStrokeBeautify = false;
                runSettings.Canvas.PenPressureWidthMode = 2;
                using (var fixture = new Fixture(runSettings))
                {
                    Set(fixture.Window, "penType", 0);
                    var fixedStroke = new Stroke(new StylusPointCollection
                    {
                        new StylusPoint(10, 10, 0.2f),
                        new StylusPoint(40, 10, 0.8f),
                        new StylusPoint(80, 10, 0.4f)
                    })
                    {
                        DrawingAttributes = new DrawingAttributes { Width = 6, Height = 6, IgnorePressure = false }
                    };
                    Call(fixture.Window, "ProcessCommittedStroke", fixedStroke);
                    Check(fixedStroke.DrawingAttributes.IgnorePressure
                          && fixedStroke.StylusPoints.All(p => Math.Abs(p.PressureFactor - 0.5f) < 0.001f),
                        "PenPressureWidthMode=2 must flatten hardware pressure strokes to Fixed width");
                }
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        private static void StylusScrollPanningRules()
        {
            Check(StylusScrollPanningHelper.ResolveAllowedPanAxes(
                PanningMode.VerticalOnly, ScrollBarVisibility.Auto, ScrollBarVisibility.Auto, 400, 300,
                out bool allowV, out bool allowH) && allowV && !allowH,
                "VerticalOnly must allow vertical panning only");
            Check(StylusScrollPanningHelper.ResolveAllowedPanAxes(
                PanningMode.HorizontalOnly, ScrollBarVisibility.Auto, ScrollBarVisibility.Auto, 400, 300,
                out allowV, out allowH) && !allowV && allowH,
                "HorizontalOnly must allow horizontal panning only");
            Check(StylusScrollPanningHelper.ResolveAllowedPanAxes(
                PanningMode.Both, ScrollBarVisibility.Auto, ScrollBarVisibility.Auto, 400, 300,
                out allowV, out allowH) && allowV && allowH,
                "Both must allow vertical and horizontal panning when scrollable");
            Check(StylusScrollPanningHelper.ResolveAllowedPanAxes(
                PanningMode.None, ScrollBarVisibility.Auto, ScrollBarVisibility.Disabled, 400, 300,
                out allowV, out allowH) && allowV && !allowH,
                "None panning mode should fall back to enabled scrollable axes for pen drag-to-scroll");
            Check(!StylusScrollPanningHelper.ResolveAllowedPanAxes(
                PanningMode.Both, ScrollBarVisibility.Disabled, ScrollBarVisibility.Auto, 400, 0,
                out allowV, out allowH) && !allowV && !allowH,
                "Disabled or non-scrollable axes must not start pen panning");

            Check(!StylusScrollPanningHelper.ShouldStartPenPan(4, 5, true, true),
                "Small jitter below threshold must stay a tap");
            Check(!StylusScrollPanningHelper.ShouldStartPenPan(20, 3, true, false),
                "Horizontal movement must not start vertical-only pen panning");
            Check(StylusScrollPanningHelper.ShouldStartPenPan(0, -10, true, false),
                "Vertical movement past threshold must start vertical pen panning");
            Check(StylusScrollPanningHelper.ShouldStartPenPan(10, 0, false, true),
                "Horizontal movement past threshold must start horizontal pen panning");

            Check(Math.Abs(StylusScrollPanningHelper.ComputeNextScrollOffset(100, -40, 500, false, 300, 300) - 140) < 0.001,
                "Dragging up in pixel-scroll mode must scroll content down by drag delta");
            Check(Math.Abs(StylusScrollPanningHelper.ComputeNextScrollOffset(10, 50, 500, false, 300, 300) - 0) < 0.001,
                "Scroll offset must clamp at 0");
            Check(Math.Abs(StylusScrollPanningHelper.ComputeNextScrollOffset(480, -80, 500, false, 300, 300) - 500) < 0.001,
                "Scroll offset must clamp at scrollable extent");
            double itemOffset = StylusScrollPanningHelper.ComputeNextScrollOffset(2, -100, 50, true, 10, 400);
            Check(Math.Abs(itemOffset - 4.5) < 0.001,
                $"Item-scroll offset mismatch: expected 4.5, got {itemOffset}");

            var grip = new Border();
            TouchAwareDragDropHelper.SetIsGripHandle(grip, true);
            Check(StylusScrollPanningHelper.IsExcludedInteractiveControl(new Slider())
                  && StylusScrollPanningHelper.IsExcludedInteractiveControl(new System.Windows.Controls.Primitives.ScrollBar())
                  && StylusScrollPanningHelper.IsExcludedInteractiveControl(new TextBox())
                  && StylusScrollPanningHelper.IsExcludedInteractiveControl(new PasswordBox())
                  && StylusScrollPanningHelper.IsExcludedInteractiveControl(new WpfInkCanvas())
                  && StylusScrollPanningHelper.IsExcludedInteractiveControl(grip),
                "Sliders, scrollbars, text inputs, InkCanvas and grip handles must be excluded from pen panning");
            Check(!StylusScrollPanningHelper.IsExcludedInteractiveControl(new Button())
                  && !StylusScrollPanningHelper.IsExcludedInteractiveControl(new Border())
                  && !StylusScrollPanningHelper.IsExcludedInteractiveControl(new StackPanel()),
                "Buttons, borders and panels must allow pen drag-to-scroll");

            double v = 1000.0;
            double prev = v;
            for (int i = 0; i < 60; i++)
            {
                v = StylusScrollPanningHelper.DecayInertiaVelocity(v, 1.0 / 60.0);
                Check(v <= prev && v >= 0.0, "Inertia velocity must decay monotonically toward zero");
                prev = v;
            }
            Check(v == 0.0, $"Inertia velocity must snap to 0 after stopping threshold, got {v}");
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

        private static void WhiteboardExitAfterLassoPreservesDesktopAnnotationRoutingAndVisibility()
        {
            var settings = new Settings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.None, "pen");
            InitializeToolbarState(fixture);
            Set(fixture.Window, "_currentMode", 0);

            // 1. ResolveDesktopToolModeAfterBoardExit keeps logical pen/color when EditingMode == None
            Set(fixture.Window, "_currentToolMode", "pen");
            fixture.Canvas.EditingMode = InkCanvasEditingMode.None;
            Check((string)Call(fixture.Window, "ResolveDesktopToolModeAfterBoardExit") == "pen",
                "Realtime pen (EditingMode=None, logical=pen) must resolve to pen after whiteboard exit");

            Set(fixture.Window, "_currentToolMode", "color");
            fixture.Canvas.EditingMode = InkCanvasEditingMode.None;
            Check((string)Call(fixture.Window, "ResolveDesktopToolModeAfterBoardExit") == "color",
                "Highlighter (EditingMode=None, logical=color) must resolve to color after whiteboard exit");

            Set(fixture.Window, "_currentToolMode", "cursor");
            fixture.Canvas.EditingMode = InkCanvasEditingMode.None;
            Check((string)Call(fixture.Window, "ResolveDesktopToolModeAfterBoardExit") == "cursor",
                "Cursor (EditingMode=None, logical=cursor) must resolve to cursor after whiteboard exit");

            var fakeBg = Field<Grid>(fixture.Window, "GridTransparencyFakeBackground");
            var coverHolder = Field<Grid>(fixture.Window, "GridBackgroundCoverHolder");
            var isHitThroughProp = typeof(MainWindow).GetProperty("IsTransparentHitThrough", Members);
            var isAnnotationActiveProp = typeof(MainWindow).GetProperty("IsAnnotationCanvasActive", Members);

            // 2. Switching from cursor back to pen/eraser/select restores full desktop annotation routing
            //    for both HideStrokeWhenSelecting=true (Win7 default) and HideStrokeWhenSelecting=false (Win11).
            foreach (bool hideOnSelect in new[] { true, false })
            {
                settings.Canvas.HideStrokeWhenSelecting = hideOnSelect;
                foreach (string tool in new[] { "pen", "eraser", "select" })
                {
                    Call(fixture.Window, "UpdateCurrentToolMode", "cursor");
                    Check(fakeBg.Background == Brushes.Transparent && fakeBg.Opacity == 0,
                        $"Cursor mode must clear fake background (hideOnSelect={hideOnSelect})");
                    Check(coverHolder.Visibility == Visibility.Collapsed,
                        $"Cursor mode must collapse GridBackgroundCoverHolder (hideOnSelect={hideOnSelect})");
                    Check((bool)isHitThroughProp.GetValue(fixture.Window),
                        $"Cursor mode must enable hit-through (hideOnSelect={hideOnSelect})");
                    if (hideOnSelect)
                        Check(fixture.Canvas.Visibility == Visibility.Collapsed,
                            "Win7 default HideStrokeWhenSelecting=true should collapse InkCanvas in cursor mode");
                    else
                        Check(fixture.Canvas.Visibility == Visibility.Visible && !fixture.Canvas.IsHitTestVisible,
                            "Win11 HideStrokeWhenSelecting=false should keep InkCanvas visible but un-hittable in cursor mode");

                    Call(fixture.Window, "UpdateCurrentToolMode", tool);
                    Check(fixture.Canvas.Visibility == Visibility.Visible,
                        $"Switching to {tool} must restore InkCanvas Visibility=Visible (hideOnSelect={hideOnSelect})");
                    Check(fixture.Canvas.IsHitTestVisible,
                        $"Switching to {tool} must restore InkCanvas IsHitTestVisible=true (hideOnSelect={hideOnSelect})");
                    Check((bool)isAnnotationActiveProp.GetValue(fixture.Window),
                        $"Switching to {tool} must restore IsAnnotationCanvasActive=true (hideOnSelect={hideOnSelect})");
                    Check(coverHolder.Visibility == Visibility.Visible,
                        $"Switching to {tool} must restore GridBackgroundCoverHolder=Visible (hideOnSelect={hideOnSelect})");
                    Check(!(bool)isHitThroughProp.GetValue(fixture.Window),
                        $"Switching to {tool} must clear hit-through even without WindowChrome (hideOnSelect={hideOnSelect})");
                }
            }

            // 3. Presentation element selection must NOT be overridden back into annotation routing.
            Call(fixture.Window, "UpdateCurrentToolMode", "cursor");
            Set(fixture.Window, "_presentationElementSelection", true);
            try
            {
                Call(fixture.Window, "UpdateCurrentToolMode", "select");
                Check(!fixture.Canvas.IsHitTestVisible,
                    "Presentation element selection must keep InkCanvas un-hittable");
                Check((bool)isHitThroughProp.GetValue(fixture.Window),
                    "Presentation element selection must keep hit-through enabled");
            }
            finally
            {
                Set(fixture.Window, "_presentationElementSelection", false);
            }

            // 4. ClearAllSelection must preserve InkCanvas.EditingMode instead of flipping it to Select.
            foreach (var mode in new[] { InkCanvasEditingMode.None, InkCanvasEditingMode.Ink })
            {
                fixture.Canvas.Select(new StrokeCollection { fixture.Ink });
                fixture.Canvas.EditingMode = mode;
                fixture.Window.ClearAllSelection();
                Check(fixture.Canvas.GetSelectedStrokes().Count == 0,
                    $"ClearAllSelection must clear selected strokes for EditingMode={mode}");
                Check(fixture.Canvas.EditingMode == mode,
                    $"ClearAllSelection must preserve EditingMode={mode}, got {fixture.Canvas.EditingMode}");
            }
        }

        private static void CursorModeSelectionClearRefreshesHitThrough()
        {
            var settings = new Settings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Select, "select");
            InitializeToolbarState(fixture);
            Set(fixture.Window, "_currentMode", 0);
            Set(fixture.Window, "_currentToolMode", "cursor");
            Set(fixture.Window, "_presentationElementSelection", false);
            Set(fixture.Window, "_isVideoPresenterSpecialMode", false);
            fixture.Canvas.Select(new StrokeCollection { fixture.Ink });
            var cursorOverContent = typeof(PerformanceTransparentWin)
                .GetField("_cursorOverContent", Members);
            Check(cursorOverContent != null, "PerformanceTransparentWin._cursorOverContent was not found");
            cursorOverContent.SetValue(fixture.Window, true);

            fixture.Window.ClearAllSelection();

            var hitThroughProp = typeof(MainWindow).GetProperty("IsTransparentHitThrough", Members);
            Check((bool)hitThroughProp.GetValue(fixture.Window),
                "Clearing selection in cursor mode did not restore hit-through");
            Check(!(bool)cursorOverContent.GetValue(fixture.Window),
                "Clearing selection left the stale cursor-over-content hit-test state active");
        }

        private static void BoardChromeIsHostedInOverlayWindowWithoutDCompExclusion()
        {
            var settings = new Settings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            InitializeToolbarState(fixture);

            var boardRoot = new Grid { Visibility = Visibility.Visible, IsHitTestVisible = true };
            var boardContainer = new Grid();
            var leftView = new Viewbox();
            var centerView = new Viewbox();
            var rightView = new Viewbox();
            boardContainer.Children.Add(leftView);
            boardContainer.Children.Add(centerView);
            boardContainer.Children.Add(rightView);
            boardRoot.Children.Add(boardContainer);

            var selectionRoot = new Grid();
            var strokeToolbar = new Border();
            var strokeFlyout = new Border();
            var imageToolbar = new Border();
            var pdfSidebar = new Border();
            selectionRoot.Children.Add(strokeToolbar);
            selectionRoot.Children.Add(strokeFlyout);
            selectionRoot.Children.Add(imageToolbar);
            selectionRoot.Children.Add(pdfSidebar);

            var hostRoot = (Grid)fixture.Window.Content;
            hostRoot.Children.Add(boardRoot);
            hostRoot.Children.Add(selectionRoot);
            Set(fixture.Window, "BlackboardUIGridForInkReplay", boardRoot);
            Set(fixture.Window, "GridBackgroundCoverHolder", new Grid { Visibility = Visibility.Visible });
            Set(fixture.Window, "ViewboxBlackboardLeftSide", leftView);
            Set(fixture.Window, "ViewboxBlackboardCenterSide", centerView);
            Set(fixture.Window, "ViewboxBlackboardRightSide", rightView);
            Set(fixture.Window, "BorderStrokeSelectionControl", strokeToolbar);
            Set(fixture.Window, "BorderStrokeSelectionPropertiesFlyout", strokeFlyout);
            Set(fixture.Window, "BorderImageSelectionControl", imageToolbar);
            Set(fixture.Window, "BorderPdfPageSidebar", pdfSidebar);

            var chrome = new Ink_Canvas.Windows.ScreenChromeWindow(fixture.Window);
            Set(fixture.Window, "_screenChromeWindow", chrome);
            fixture.Window.AdoptPassThroughChromeElements();
            Pump();

            Check(ReferenceEquals(Window.GetWindow(leftView), chrome)
                  && ReferenceEquals(Window.GetWindow(centerView), chrome)
                  && ReferenceEquals(Window.GetWindow(rightView), chrome),
                "Whiteboard/booth toolbars were not moved into the layered chrome window");
            Check(chrome.BoardToolbarOverlayContentHost.Children.Contains(leftView)
                  && chrome.BoardToolbarOverlayContentHost.Children.Contains(centerView)
                  && chrome.BoardToolbarOverlayContentHost.Children.Contains(rightView),
                "Board toolbars did not land in the board overlay content layer");
            Check(chrome.SelectionChromeHost.Children.Contains(strokeToolbar)
                  && chrome.SelectionChromeHost.Children.Contains(strokeFlyout)
                  && chrome.SelectionChromeHost.Children.Contains(imageToolbar)
                  && chrome.SelectionChromeHost.Children.Contains(pdfSidebar),
                "Selection toolbars were not moved into the layered chrome window");
            Check(chrome.BoardToolbarOverlayHost.Visibility == Visibility.Visible
                  && chrome.BoardToolbarOverlayHost.IsHitTestVisible,
                "Board overlay layer did not inherit the main board chrome visibility state");

            boardRoot.IsHitTestVisible = false;
            fixture.Window.UpdateLayout();
            Pump();
            Check(!chrome.BoardToolbarOverlayHost.IsHitTestVisible,
                "Board overlay layer did not follow main board chrome hit-test suppression");
            boardRoot.IsHitTestVisible = true;
            fixture.Window.UpdateLayout();
            Pump();
            Check(chrome.BoardToolbarOverlayHost.IsHitTestVisible,
                "Board overlay layer did not restore hit-testing after gesture completion");
        }

        private static void WhiteboardUsesMainWindowDCompAndNativeLasso()
        {
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            GpuInkCanvasHost host = null;
            try
            {
                using var fixture = new Fixture(
                    new Settings(), InkCanvasEditingMode.Select, "select");
                var highlight = new VisualCanvas { Visibility = Visibility.Collapsed };
                var root = (Grid)fixture.Window.Content;
                root.Children.Add(highlight);
                Set(fixture.Window, "SelectedInkHighlightLayer", highlight);

                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "Whiteboard could not attach the GPU host");
                Set(fixture.Window, "_gpuInkHost", host);
                host.FlushNow();
                Pump();
                fixture.Canvas.IsManipulationEnabled = false;

                IntPtr mainHwnd = new System.Windows.Interop.WindowInteropHelper(
                    fixture.Window).Handle;
                Check(host.UsingDirectComposition
                      && host.Engine.DirectCompositionTargetHandle == mainHwnd,
                    "Whiteboard did not use DirectComposition directly on the main HWND");

                int strokeCount = fixture.Canvas.Strokes.Count;
                var presenter = Field<System.Windows.Controls.InkPresenter>(
                    fixture.Canvas, "_inkPresenter");
                var renderer = Field<object>(presenter, "_renderer");
                var incrementalVisuals = Field<ContainerVisual>(
                    renderer, "_incrementalRenderingVisuals");
                int visualCountBefore = incrementalVisuals.Children.Count;
                var lassoVisual = new DrawingVisual();
                using (DrawingContext dc = lassoVisual.RenderOpen())
                {
                    dc.DrawEllipse(Brushes.Orange, new Pen(Brushes.White, 0.5),
                        new Point(160, 140), 2.5, 2.5);
                }
                presenter.AttachVisuals(lassoVisual, new DrawingAttributes());
                Check(incrementalVisuals.Children.Count > visualCountBefore,
                    "WPF lasso incremental visual was blocked on the whiteboard DComp path");
                presenter.DetachVisuals(lassoVisual);
                Check(incrementalVisuals.Children.Count == visualCountBefore
                      && fixture.Canvas.Strokes.Count == strokeCount
                      && fixture.Canvas.EditingMode == InkCanvasEditingMode.Select,
                    "Whiteboard lasso visual attachment polluted ink or editing state");

                fixture.Canvas.Select(new StrokeCollection { fixture.Ink });
                Call(fixture.Window, "UpdateSelectedInkHighlight");
                Check(highlight.Visibility == Visibility.Collapsed,
                    "GPU whiteboard selection still redrew a WPF ink highlight layer");
            }
            finally
            {
                host?.Dispose();
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }
        private static void VideoBoothExitAfterLassoAndEraserRestoresCleanWhiteboardAndDesktopState()
        {
            var settings = new Settings();
            settings.Canvas.UsingWhiteboard = true;
            settings.Canvas.HideStrokeWhenSelecting = true;

            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            InitializeToolbarState(fixture);

            var specialContainer = new Grid { Visibility = Visibility.Collapsed };
            var eraserOverlay = new System.Windows.Controls.Canvas { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            Set(fixture.Window, "VideoPresenterSpecialModeContainer", specialContainer);
            Set(fixture.Window, "eraserOverlayCanvas", eraserOverlay);
            Set(fixture.Window, "TimeMachineHistories", new TimeMachineHistory[101][]);
            Set(fixture.Window, "savedMultiTouchModeStates", new bool[101]);
            Set(fixture.Window, "_liveStrokesSnapshot", new StrokeCollection());
            var pageListField = typeof(MainWindow).GetField("blackBoardSidePageListViewObservableCollection", Members);
            pageListField.SetValue(fixture.Window, Activator.CreateInstance(pageListField.FieldType));
            Set(fixture.Window, "BlackboardLeftSidePanel", new Ink_Canvas.Controls.SpacingStackPanel());
            Set(fixture.Window, "BlackboardCenterSidePanel", new Ink_Canvas.Controls.SpacingStackPanel());
            Set(fixture.Window, "BlackboardRightSidePanel", new Ink_Canvas.Controls.SpacingStackPanel());

            var boardCover = Field<Grid>(fixture.Window, "GridBackgroundCover");
            var fakeBg = Field<Grid>(fixture.Window, "GridTransparencyFakeBackground");
            var isHitThroughProp = typeof(MainWindow).GetProperty("IsTransparentHitThrough", Members);
            var isAnnotationActiveProp = typeof(MainWindow).GetProperty("IsAnnotationCanvasActive", Members);
            var boothDownIds = Field<HashSet<int>>(fixture.Window, "_boothDownTouchIds");
            var states = (Array)typeof(MainWindow).GetField("_modeToolStates", Members).GetValue(fixture.Window);
            var toolModeField = states.GetType().GetElementType().GetField("ToolMode", Members);
            var validField = states.GetType().GetElementType().GetField("Valid", Members);
            var editingField = states.GetType().GetElementType().GetField("EditingMode", Members);

            // Seed whiteboard slot 1 as pen and verify capturePreviousSlot:false does not overwrite it.
            var wbSlot = states.GetValue(1);
            validField.SetValue(wbSlot, true);
            toolModeField.SetValue(wbSlot, "pen");
            editingField.SetValue(wbSlot, InkCanvasEditingMode.Ink);
            Set(fixture.Window, "_currentMode", 1);
            Set(fixture.Window, "_currentToolMode", "cursor");
            fixture.Canvas.EditingMode = InkCanvasEditingMode.None;
            boardCover.Visibility = Visibility.Visible;

            // 1. Entering Booth during active 300ms transition guard must still activate roaming
            //    and leave whiteboard slot 1 untouched when capturePreviousSlot == false.
            Set(fixture.Window, "_modeTransitionInputGuardActive", true);
            try
            {
                Call(fixture.Window, "EnterVideoPresenterSpecialMode", false);
                Check(Field<bool>(fixture.Window, "_isVideoPresenterSpecialMode"),
                    "Booth special mode must become active even during transition guard");
                Check(Field<string>(fixture.Window, "_currentToolMode") == "roaming",
                    "Booth entry during transition guard must still enter roaming mode");
                Check(fixture.Canvas.IsManipulationEnabled,
                    "Booth entry must enable manipulation");
                Check((string)toolModeField.GetValue(wbSlot) == "pen",
                    "capturePreviousSlot=false must preserve whiteboard slot 1 tool");
            }
            finally
            {
                Set(fixture.Window, "_modeTransitionInputGuardActive", false);
            }

            // 2. Dirty Booth state: Lasso Select with selected stroke, IsManipulationEnabled=false,
            //    active eraser overlay, stale touch/raw snapshots, forceEraser=true.
            Call(fixture.Window, "SetCurrentToolMode", InkCanvasEditingMode.Select, null);
            Call(fixture.Window, "UpdateCurrentToolMode", "select");
            fixture.Canvas.Strokes.Add(fixture.Ink);
            fixture.Canvas.Select(new StrokeCollection { fixture.Ink });
            Check(!fixture.Canvas.IsManipulationEnabled, "Lasso select should disable manipulation while active");
            eraserOverlay.Visibility = Visibility.Visible;
            eraserOverlay.IsHitTestVisible = true;
            boothDownIds.Add(99);
            Set(fixture.Window, "_boothTouchSavedInkEditingMode", InkCanvasEditingMode.Select);
            Set(fixture.Window, "_rawSavedEditingModeValid", true);
            Set(fixture.Window, "forceEraser", true);
            Set(fixture.Window, "forcePointEraser", true);

            // Exit Booth returning to Whiteboard.
            Call(fixture.Window, "ExitVideoPresenterSpecialMode", false);

            Check(!Field<bool>(fixture.Window, "_isVideoPresenterSpecialMode"),
                "Exiting Booth must clear _isVideoPresenterSpecialMode");
            Check(specialContainer.Visibility == Visibility.Collapsed,
                "Exiting Booth must hide VideoPresenterSpecialModeContainer");
            Check(boardCover.Visibility == Visibility.Visible,
                "Returning to Whiteboard (UsingWhiteboard=true) must keep GridBackgroundCover visible");
            Check(fixture.Canvas.GetSelectedStrokes().Count == 0,
                "Exiting Booth must clear selected strokes");
            Check(eraserOverlay.Visibility == Visibility.Collapsed && !eraserOverlay.IsHitTestVisible,
                "Exiting Booth must collapse and disable EraserOverlayCanvas");
            Check(Field<string>(fixture.Window, "_currentToolMode") == "pen",
                "Returning to Whiteboard must converge on pen tool, never select/roaming/cursor");
            Check(fixture.Canvas.EditingMode != InkCanvasEditingMode.Select,
                "Returning to Whiteboard must never stay in InkCanvasEditingMode.Select");
            Check(fixture.Canvas.IsManipulationEnabled,
                "Returning to Whiteboard must restore IsManipulationEnabled=true");
            Check(boothDownIds.Count == 0, "Exiting Booth must clear _boothDownTouchIds");
            Check(Field<InkCanvasEditingMode?>(fixture.Window, "_boothTouchSavedInkEditingMode") == null,
                "Exiting Booth must clear _boothTouchSavedInkEditingMode");
            Check(!Field<bool>(fixture.Window, "_rawSavedEditingModeValid"),
                "Exiting Booth must clear _rawSavedEditingModeValid");
            Check(!Field<bool>(fixture.Window, "forceEraser") && !Field<bool>(fixture.Window, "forcePointEraser"),
                "Exiting Booth must clear eraser flags");

            // 3. Booth Lasso Select -> Exit directly to Desktop (exitingToDesktop=true) + ApplyToolState(0)
            var desktopSlot = states.GetValue(0);
            validField.SetValue(desktopSlot, true);

            void EnterDirtyBoothSelect()
            {
                Set(fixture.Window, "_currentMode", 1);
                Call(fixture.Window, "EnterVideoPresenterSpecialMode", true);
                Call(fixture.Window, "SetCurrentToolMode", InkCanvasEditingMode.Select, null);
                Call(fixture.Window, "UpdateCurrentToolMode", "select");
                fixture.Canvas.IsManipulationEnabled = false;
                eraserOverlay.Visibility = Visibility.Visible;
                eraserOverlay.IsHitTestVisible = true;
            }

            // 3a. Desktop slot = cursor
            EnterDirtyBoothSelect();
            toolModeField.SetValue(desktopSlot, "cursor");
            editingField.SetValue(desktopSlot, InkCanvasEditingMode.Select); // stale Select must be ignored for cursor
            Call(fixture.Window, "ExitVideoPresenterSpecialMode", true);
            Set(fixture.Window, "_currentMode", 0);
            Call(fixture.Window, "ApplyToolState", 0);
            Check(Field<string>(fixture.Window, "_currentToolMode") == "cursor",
                "Desktop cursor restore must stay cursor");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                "Desktop cursor restore must force EditingMode=None even if saved slot was stale Select");
            Check((bool)isHitThroughProp.GetValue(fixture.Window),
                "Desktop cursor restore must enable hit-through");
            Check(boardCover.Visibility == Visibility.Collapsed,
                "Exiting Booth to desktop must collapse GridBackgroundCover");

            // 3b. Desktop slot = pen (with HideStrokeWhenSelecting=true Win7 default)
            EnterDirtyBoothSelect();
            toolModeField.SetValue(desktopSlot, "pen");
            editingField.SetValue(desktopSlot, InkCanvasEditingMode.Ink);
            Call(fixture.Window, "ExitVideoPresenterSpecialMode", true);
            Set(fixture.Window, "_currentMode", 0);
            Call(fixture.Window, "ApplyToolState", 0);
            Check(Field<string>(fixture.Window, "_currentToolMode") == "pen",
                "Desktop pen restore must be pen");
            Check(fixture.Canvas.Visibility == Visibility.Visible && fixture.Canvas.IsHitTestVisible,
                "Desktop pen restore must keep InkCanvas visible and hit-testable");
            Check(fixture.Canvas.IsManipulationEnabled,
                "Desktop pen restore must keep IsManipulationEnabled=true");
            Check((bool)isAnnotationActiveProp.GetValue(fixture.Window),
                "Desktop pen restore must activate annotation canvas");
            Check(!(bool)isHitThroughProp.GetValue(fixture.Window),
                "Desktop pen restore must disable hit-through");
            Check(fakeBg.Background != Brushes.Transparent,
                "Desktop pen restore must restore non-transparent fake background");

            // 3c. Desktop slot = eraser
            EnterDirtyBoothSelect();
            toolModeField.SetValue(desktopSlot, "eraser");
            editingField.SetValue(desktopSlot, InkCanvasEditingMode.EraseByPoint);
            Call(fixture.Window, "ExitVideoPresenterSpecialMode", true);
            Set(fixture.Window, "_currentMode", 0);
            Call(fixture.Window, "ApplyToolState", 0);
            Check(Field<string>(fixture.Window, "_currentToolMode") == "eraser",
                "Desktop eraser restore must be eraser");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.EraseByPoint,
                "Desktop eraser restore must set EditingMode=EraseByPoint");
            Check(eraserOverlay.IsHitTestVisible && eraserOverlay.Visibility == Visibility.Visible,
                "Desktop eraser restore must re-enable EraserOverlayCanvas");
            Check(fixture.Canvas.Visibility == Visibility.Visible && fixture.Canvas.IsHitTestVisible,
                "Desktop eraser restore must keep InkCanvas visible and hit-testable");
            Check(!(bool)isHitThroughProp.GetValue(fixture.Window),
                "Desktop eraser restore must disable hit-through");

            // 4. Explicit SetCurrentToolMode clears stale _rawSavedEditingModeValid.
            Set(fixture.Window, "_rawSavedEditingModeValid", true);
            Call(fixture.Window, "SetCurrentToolMode", InkCanvasEditingMode.EraseByPoint, null);
            Check(!Field<bool>(fixture.Window, "_rawSavedEditingModeValid"),
                "SetCurrentToolMode must clear stale _rawSavedEditingModeValid");
        }

        private static void EnteringWhiteboardAfterBoothDesktopExitRestoresBoardToolbar()
        {
            var settings = new Settings();
            settings.Canvas.UsingWhiteboard = true;
            using var fixture = new Fixture(settings);
            InitializeToolbarState(fixture);

            Set(fixture.Window, "BlackboardLeftSidePanel", new Ink_Canvas.Controls.SpacingStackPanel());
            Set(fixture.Window, "BlackboardCenterSidePanel", new Ink_Canvas.Controls.SpacingStackPanel());
            Set(fixture.Window, "BlackboardRightSidePanel", new Ink_Canvas.Controls.SpacingStackPanel());
            var pageListField = typeof(MainWindow).GetField("blackBoardSidePageListViewObservableCollection", Members);
            pageListField.SetValue(fixture.Window, Activator.CreateInstance(pageListField.FieldType));

            var previousRoot = App.RootPath;
            var previousBoardConfigName = SettingsManager.Settings.BoardToolbarConfigName;
            var previousRenderInBoothMode = BoardToolbarRegistry.RenderInBoothMode;
            App.RootPath = Path.Combine(previousRoot, "booth-desktop-exit-toolbar", Guid.NewGuid().ToString("N"));
            try
            {
                SettingsManager.Settings.BoardToolbarConfigName = "default";
                BoardToolbarRegistry.SaveConfigFile("default", BoardToolbarLayoutSettings.CreateDefault());
                BoardToolbarRegistry.SaveConfigFile("default", BoardToolbarLayoutSettings.CreateDefaultVideoBooth(), true);

                // Repro: exiting the booth directly to desktop leaves the last render in Booth mode.
                BoardToolbarRegistry.RenderInBoothMode = true;
                Set(fixture.Window, "_isVideoPresenterSpecialMode", false);

                Call(fixture.Window, "EnsureBoardToolbarMatchesCurrentMode");

                Check(!BoardToolbarRegistry.RenderInBoothMode,
                    "Entering Whiteboard must finish resetting the toolbar out of Booth mode");
                var views = Field<Dictionary<string, FrameworkElement>>(fixture.Window, "_boardToolbarViews");
                Check(views.ContainsKey("board.pen") && views.ContainsKey("board.videoBooth"),
                    "Entering Whiteboard after a Booth desktop exit must rebuild normal whiteboard controls");
                Check(!views.ContainsKey("board.boothCapture") && !views.ContainsKey("board.boothRotate"),
                    "Stale Video Booth-only controls remained after re-entering Whiteboard");
            }
            finally
            {
                BoardToolbarRegistry.RenderInBoothMode = previousRenderInBoothMode;
                SettingsManager.Settings.BoardToolbarConfigName = previousBoardConfigName;
                App.RootPath = previousRoot;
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

        private static void PumpFor(TimeSpan duration)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(
            IntPtr hwnd,
            uint message,
            IntPtr wParam,
            IntPtr lParam);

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
