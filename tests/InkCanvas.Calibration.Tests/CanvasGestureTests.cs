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
                    WpfCustomBackendUsesSharedRealtimeSmoothing,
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
                    RawContactFullRangeMapsToVirtualScreenPoint,
                    RawMousePhysicalScreenPointMapsToCanvasAtCurrentDpi,
                    RawInputHelperIsPerMonitorV2DpiAware,
                    StaleRawGestureFlagDoesNotSwallowFirstStroke,
                    StaleRawPalmFlagDoesNotSwallowFirstStroke,
                    ExternalGestureHistoryCommitsOnce,
                    RealtimeStrokeModelerPredictsAndSchedulerFlushes,
                    SuppressedStrokeVisualCoalescesInScheduler,
                    RawInputSharedRingRoundTripsTouchAndMouse,
                    RawInputHelperPolicySkipsElevatedParent,
                    RawInputHelperModeStartsAndStops,
                    RawInputToolbarDownSuppressedButCanvasDragContinuesOverToolbar,
                    BoothPenMouseUsesRawInputStack,
                    BoothRawPenWetInkStaysOnWpfLayer,
                    MultiMouseHandBackNotStolenByOtherCanvasMouse,
                    RawInputPenUsesCanvasPipelineAndPressure,
                    RawInputPenTakesPriorityOverTouch,
                    RawInputPenAndTouchTrackersStayIsolated,
                    TabletPenKeepsWpfFallbackUntilRawFrameDecodes,
                    RawInputRepeatedStrokesReleaseTransientState,
                    MouseCursorDefaultsAndCustomOverride,
                    TouchDragMotionFilterAttenuatesTouchJitter,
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
                    BoothZoomUsesGpuPreviewTransform,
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
                    EnteringWhiteboardAfterBoothDesktopExitRestoresBoardToolbar,
                    BoothD3D11CameraRelocatesWpfWetInkIntoExistingChrome,
                    AreaEraserOverlayHitTestAndFeedbackInScreenChrome,
                    HighlighterScalesStretchesAndRotatesWithLassoBox,
                    StylusAndTouchCursorModesAndDotVisual,
                    AdaptiveSettleAndWheelIdleDelaysMatchHardwareAndSceneLoad,
                    LiveGpuAreaEraserCommitsExactVectorTruncationOnRelease,
                    GpuLineEraseDimsInPlaceAndDeletesOnRelease,
                    ApplyToolStatePreservesLineEraseOverlay,
                    ClickThroughCursorWindowAndToolbarZOrderAboveScreenChrome,
                    AreaEraserClipsHighlighterCenterHoleAndEdgeWithoutDeletingSurroundingInk,
                    HighlighterUndoRedoFollowsAcrossSelectionGesturesCompactAffineAndAreaErase,
                    MouseWheelControlsSelectedInkInsteadOfCanvasWithLivePreviewAndUndo,
                    RealtimeLaserPenRendersLiveNeonAndFadesHeadToTailByMenuSettings,
                    BoardAndVideoBoothToolbarPagesExposeComponentAdvancedAndRulesTabsAndApplyRuntimeSettings,
                    AreaEraserKeepsOpenPopupMenusAboveScreenChromeAndPassesThroughHitTest,
                    TouchEraserToGeometryClearsOverlayAndGestureContactsAndCancelsFalseLongPress,
                    LongPressShapeMenuCloseWhileFingerHeldDoesNotDrawPhantomShapeOrCorruptMultiStep,
                    GeometryAutoSelectOptionSelectsDrawnShape,
                    LongPressShapeMenuKeepsPopupAliveUntilTouchLiftAndDrawsOnFirstTap,
                    PopupHideDefersIsOpenFalseWhileTouchHeldOnPopupRootAndCancelsOnReopen,
                    SplitPenAndEraserTemporarilyShowHiddenVariantAndSyncEraserTabsAndMenu,
                    LaserPenVisualsMountInScreenChromeAboveDCompDryInkAndStayClickThrough,
                    WinRTHighlighterWetInkUsesDCompOpacityInsteadOfMultiplyAndPreservesOverlap,
                    HighlighterAndLaserStayFixedWidth,
                    WetHighlighterOpacityAndWetToDryHandoff,
                    WinRtLaserWetBackendAndNativeSmoothingRouting,
                    WinRTAndWpfStrokeThicknessMatchAcrossTouchMouseAndHardwareStylus,
                    WinRTEnabledWpfLaserPenUsesSpringModelerSmoothingForTouchAndMouse })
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

                    TimeSpan adaptiveSettle = host.GetAdaptiveHeldPreviewSettleDelay();
                    int holdProbeMs = Math.Max(80, (int)(adaptiveSettle.TotalMilliseconds * 0.35));
                    int finishSettleMs = Math.Max(180, (int)Math.Ceiling(adaptiveSettle.TotalMilliseconds - holdProbeMs) + 180);
                    var holdSw = Stopwatch.StartNew();
                    PumpFor(TimeSpan.FromMilliseconds(holdProbeMs));
                    holdSw.Stop();
                    if (holdSw.ElapsedMilliseconds + 25 < adaptiveSettle.TotalMilliseconds)
                    {
                        Check(dcomp
                                ? Field<bool>(host, "_heldDcompTexturePreview")
                                : Field<bool>(host, "_heldWorldPreview"),
                            $"Gesture preview did not remain held during the adaptive {adaptiveSettle.TotalMilliseconds:F0} ms settlement window (pumped={holdProbeMs}ms, wall={holdSw.ElapsedMilliseconds}ms)");
                    }
                    PumpFor(TimeSpan.FromMilliseconds(finishSettleMs));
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
                    var firstEndSw = Stopwatch.StartNew();
                    fixture.End();
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        "First zoom did not enter deferred bitmap settlement");
                    PumpFor(TimeSpan.FromMilliseconds(100));
                    firstEndSw.Stop();
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        $"First zoom left the bitmap hold window before a follow-up gesture (wall={firstEndSw.ElapsedMilliseconds}ms, adaptive={host.GetAdaptiveHeldPreviewSettleDelay().TotalMilliseconds:F0}ms, builds={host.Engine.SceneCacheBuildCount}/{buildsBeforeSettlement})");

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
                    TimeSpan adaptiveSettle = host.GetAdaptiveHeldPreviewSettleDelay();
                    int holdProbeMs = Math.Max(80, (int)(adaptiveSettle.TotalMilliseconds * 0.40));
                    int finishSettleMs = Math.Max(180, (int)Math.Ceiling(adaptiveSettle.TotalMilliseconds - holdProbeMs) + 180);
                    var holdSw = Stopwatch.StartNew();
                    PumpFor(TimeSpan.FromMilliseconds(holdProbeMs));
                    holdSw.Stop();
                    Check(Field<bool>(host, "_heldDcompTexturePreview"),
                        $"Continuous zoom refreshed the bitmap before the adaptive {adaptiveSettle.TotalMilliseconds:F0} ms idle deadline (pumped={holdProbeMs}ms, wall={holdSw.ElapsedMilliseconds}ms, builds={host.Engine.SceneCacheBuildCount}/{buildsBeforeSettlement})");
                    PumpFor(TimeSpan.FromMilliseconds(finishSettleMs));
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

                    TimeSpan wheelIdle = (TimeSpan)Call(fixture.Window, "GetBoardWheelGestureIdleDelay");
                    TimeSpan settleDelay = host.GetAdaptiveHeldPreviewSettleDelay();
                    TimeSpan enterHoldPump = wheelIdle + TimeSpan.FromMilliseconds(
                        Math.Clamp(settleDelay.TotalMilliseconds * 0.35, 60, 120));
                    TimeSpan finishSettlePump = settleDelay + TimeSpan.FromMilliseconds(180);

                    PumpFor(enterHoldPump);
                    Check(!Field<bool>(host, "_dcompTexturePreviewActive")
                          && Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement,
                        $"Wheel burst did not enter the adaptive {settleDelay.TotalMilliseconds:F0} ms held-bitmap window after {wheelIdle.TotalMilliseconds:F0} ms wheel idle");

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

                    PumpFor(enterHoldPump);
                    Check(!Field<bool>(host, "_dcompTexturePreviewActive")
                          && Field<bool>(host, "_heldDcompTexturePreview")
                          && host.Engine.SceneCacheBuildCount == buildsBeforeSettlement,
                        "Resumed Ctrl+wheel did not restart the deferred settlement window");

                    PumpFor(finishSettlePump);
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
            settings.Canvas.WetInkBackend = WetInkBackend.WpfInkCanvas;
            settings.Input.InputProvider = InkInputProvider.Wpf;
            settings.Input.UseRawInputStack = false;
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
            settings.Canvas.WetInkBackend = WetInkBackend.WpfCustom;
            settings.Input.InputProvider = InkInputProvider.Wpf;
            settings.Input.UseRawInputStack = false;
            settings.Input.RawInputRealtimeSmoothing = false;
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

        private static void WpfCustomBackendUsesSharedRealtimeSmoothing()
        {
            var settings = TranslationSettings();
            settings.Canvas.WetInkBackend = WetInkBackend.WpfCustom;
            settings.Canvas.PointerBrushTipMode = 0;
            settings.Input.InputProvider = InkInputProvider.Wpf;
            settings.Input.UseRawInputStack = false;
            settings.Input.RawInputRealtimeSmoothing = true;

            using var fixture = new Fixture(settings);
            const int touchId = 706;
            var contact = new Contact(touchId, fixture.Canvas, new Point(14, 18));
            try
            {
                contact.Down();
                Pump();

                var modelers = Field<Dictionary<int, RealtimeStrokeModeler>>(fixture.Window, "_rawModelers");
                Check(modelers.ContainsKey(touchId),
                    "WPF custom wet ink with WPF input did not create a shared RealtimeStrokeModeler");
                Check(Field<HashSet<int>>(fixture.Window, "_activeRealtimeTouchStrokeIds").Contains(touchId),
                    "WPF custom backend did not enter manual realtime collection for WPF input");

                var visual = Call(fixture.Window, "GetStrokeVisual", touchId);
                contact.Move(new Point(64, 58), new[]
                {
                    new Point(24, 28),
                    new Point(38, 40),
                    new Point(54, 52),
                    new Point(64, 58)
                });
                Pump();

                var stroke = (Stroke)visual.GetType().GetProperty("Stroke", Members).GetValue(visual);
                Check(stroke.StylusPoints.Count > 5,
                    "Shared realtime modeler did not resample WPF touch input");

                contact.Up(new Point(64, 58));
                Pump();
                Check(fixture.Canvas.Strokes.Contains(stroke)
                      && stroke.ContainsPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid),
                    "Committed WPF-input stroke was not marked as realtime smoothed");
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

        private static void BoothZoomUsesGpuPreviewTransform()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            try
            {
                var settings = TranslationSettings();
                using var fixture = new Fixture(settings);
                var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive, "GPU host attach failed for booth zoom test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    host.WarmPreviewCache();
                    Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                    Set(fixture.Window, "_boothPreviewScale", 2.0);
                    Set(fixture.Window, "_boothPreviewTranslateX", 10.0);
                    Set(fixture.Window, "_boothPreviewTranslateY", 20.0);
                    var originalPoints = fixture.Ink.StylusPoints.Clone();

                    Check((bool)Call(fixture.Window, "EnsureBoothInkPreview"),
                        "Booth GPU zoom did not enter preview mode");
                    Check(Field<bool>(fixture.Window, "_boothInkPreviewGpuOnly"),
                        "Booth preview did not take the GPU-only path while the GPU host was active");
                    Set(fixture.Window, "_boothPreviewScale", 3.0);
                    Set(fixture.Window, "_boothPreviewTranslateX", 30.0);
                    Set(fixture.Window, "_boothPreviewTranslateY", 10.0);
                    Call(fixture.Window, "UpdateBoothInkPreviewFromState");
                    host.FlushPendingIfNotBatched();

                    Check(host.HasPreviewTransform,
                        "Booth GPU zoom did not transform the GPU ink preview");
                    var previewMatrix = Field<Matrix>(host, "_previewMatrix");
                    Check(Math.Abs(previewMatrix.M11 - 1.5) < 0.001
                          && Math.Abs(previewMatrix.OffsetX - 15) < 0.001
                          && Math.Abs(previewMatrix.OffsetY + 20) < 0.001,
                        $"Booth GPU preview matrix was wrong: {previewMatrix}");
                    var previewTarget = Field<Grid>(fixture.Window, "InkCanvasGridForInkReplay");
                    Check(previewTarget.RenderTransform == null
                          || previewTarget.RenderTransform.Value.IsIdentity,
                        "Booth GPU preview also transformed the WPF root and would double-transform D3DImage ink");
                    var rawPoint = new Point(420, 260);
                    var rawMapped = (Point)Call(fixture.Window,
                        "MapBoothInkPreviewInputPoint", rawPoint);
                    Near(rawMapped, rawPoint,
                        "Booth GPU preview fed its preview transform back into raw pen-gesture coordinates", 0.001);
                    var transformedLocal = (Point)Call(fixture.Window,
                        "MapBoothInkPreviewPointToTransformedLocal", rawPoint);
                    Near(transformedLocal, rawPoint,
                        "Booth GPU preview inverse-mapped already logical raw coordinates", 0.001);
                    Check(fixture.Ink.StylusPoints.SequenceEqual(originalPoints),
                        "Booth GPU preview mutated stroke points before release");
                    Check(fixture.Image.RenderTransform != null
                          && Math.Abs(fixture.Image.RenderTransform.Value.M11 - 1.5) < 0.001,
                        "Booth GPU preview did not move child images with the ink");

                    Call(fixture.Window, "CommitBoothInkPreview");
                    host.FlushPendingIfNotBatched();
                    Check(!host.HasPreviewTransform,
                        "Booth GPU commit left the preview transform active");
                    Near(fixture.Ink.StylusPoints[0].ToPoint(), new Point(315, 205),
                        "Booth GPU commit did not write the previewed transform into strokes");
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

        private static void RawContactFullRangeMapsToVirtualScreenPoint()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            fixture.Window.WindowStyle = WindowStyle.None;
            fixture.Window.Left = 0;
            fixture.Window.Top = 0;
            fixture.Window.Width = 800;
            fixture.Window.Height = 450;
            fixture.Window.UpdateLayout();
            Pump();

            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);

            int virtualLeft = GetSystemMetrics(76);
            int virtualTop = GetSystemMetrics(77);
            int virtualWidth = GetSystemMetrics(78);
            int virtualHeight = GetSystemMetrics(79);
            Check(virtualWidth > 0 && virtualHeight > 0,
                $"Virtual screen metrics unavailable: {virtualWidth}x{virtualHeight}");
            const double nx = 0.8;
            const double ny = 0.7;
            var contact = new RawHidTouch.RawContact(
                0, true, 1, true,
                (int)Math.Round(nx * 10000), (int)Math.Round(ny * 10000), 10000, 10000,
                0, 0, 0.5);
            var method = typeof(MainWindow).GetMethod("TryConvertRawContact", Members);
            var args = new object[] { contact, 0.0, 0.0, 0.0, 0.0 };
            bool ok = (bool)method.Invoke(fixture.Window, args);
            Check(ok, "Raw contact conversion failed");

            Point windowOrigin = fixture.Window.PointToScreen(new Point(0, 0));
            Matrix toDevice = PresentationSource.FromVisual(fixture.Window).CompositionTarget.TransformToDevice;
            double scaleX = toDevice.M11 > 0 ? toDevice.M11 : 1.0;
            double scaleY = toDevice.M22 > 0 ? toDevice.M22 : 1.0;
            double expectedX = (virtualLeft + nx * virtualWidth - windowOrigin.X) / scaleX;
            double expectedY = (virtualTop + ny * virtualHeight - windowOrigin.Y) / scaleY;
            Near(new Point((double)args[1], (double)args[2]),
                new Point(expectedX, expectedY),
                "Raw full-range contact did not map to its virtual-screen position",
                1.0);
        }

        private static void RawMousePhysicalScreenPointMapsToCanvasAtCurrentDpi()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            using var fixture = new Fixture(settings);
            fixture.Window.WindowStyle = WindowStyle.None;
            fixture.Window.Left = 0;
            fixture.Window.Top = 0;
            fixture.Window.Width = 800;
            fixture.Window.Height = 450;
            fixture.Window.UpdateLayout();
            Pump();

            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);

            var expected = new Point(520, 310);
            Point screenPoint = fixture.Canvas.PointToScreen(expected);
            var method = typeof(MainWindow).GetMethod("TryScreenPixelToCanvas", Members);
            var args = new object[]
            {
                (int)Math.Round(screenPoint.X),
                (int)Math.Round(screenPoint.Y),
                null
            };
            bool ok = (bool)method.Invoke(fixture.Window, args);
            Check(ok, "Raw mouse screen-pixel conversion failed");
            Near((Point)args[2], expected,
                "Raw mouse physical screen pixel did not map back to its canvas DIP",
                1.0);
        }

        private static void RawInputHelperIsPerMonitorV2DpiAware()
        {
            string helperPath = Path.Combine(
                AppContext.BaseDirectory, "InkCanvas.RawInputHelper.exe");
            Check(File.Exists(helperPath),
                $"RawInput helper executable was not copied to test output: {helperPath}");
            string manifestBytes = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(helperPath));
            Check(manifestBytes.IndexOf("PerMonitorV2", StringComparison.Ordinal) >= 0,
                "RawInput helper must carry a PerMonitorV2 manifest so absolute mice stay in physical pixels");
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

        private static void SuppressedStrokeVisualCoalescesInScheduler()
        {
            var sv = new StrokeVisual(new DrawingAttributes { Color = Colors.Red, Width = 4, Height = 4 })
            {
                SuppressVisualRendering = true
            };
            var canvas = new VisualCanvas();
            sv.SetVisualCanvas(canvas);
            sv.Stroke = new Stroke(new StylusPointCollection { new StylusPoint(10, 10) });

            int redrawnCount = 0;
            sv.Redrawn += _ => redrawnCount++;

            RealtimeInkFrameScheduler.Clear();
            try
            {
                for (int i = 1; i <= 25; i++)
                {
                    sv.Add(new StylusPoint(10 + i * 3, 10 + i));
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                }

                // Suppressed visual (owned by DComp live overlay) must coalesce instead of
                // executing synchronously per contact move even if InkLiveRender is ready.
                Check(redrawnCount == 0,
                    $"Suppressed StrokeVisual bypassed coalescing during RequestRedraw (redrawnCount={redrawnCount})");

                RealtimeInkFrameScheduler.Flush();
                Check(redrawnCount == 1,
                    $"Expected exactly 1 coalesced Redrawn on Flush, got {redrawnCount}");
            }
            finally
            {
                RealtimeInkFrameScheduler.Cancel(sv);
                RealtimeInkFrameScheduler.Clear();
            }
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

        private static void BoothRawPenWetInkStaysOnWpfLayer()
        {
            bool previousSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = false;
            try
            {
                var settings = TranslationSettings();
                settings.Input.UseRawInputStack = true;
                settings.Input.UseRawInputMouse = false;
                settings.Input.ContinuousCanvasInput = true;
                settings.Input.RawInputRealtimeSmoothing = false;
                settings.Canvas.InkStyle = 2;
                settings.Canvas.DisablePressure = false;
                using var fixture = new Fixture(
                    settings, InkCanvasEditingMode.None, "pen");
                var host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive,
                    "GPU host attach failed for booth wet-ink test");
                Set(fixture.Window, "_gpuInkHost", host);
                try
                {
                    host.FlushNow();
                    host.WarmPreviewCache();
                    if (!host.UsingDirectComposition)
                    {
                        Console.WriteLine("  [SKIP] DirectComposition unavailable");
                        return;
                    }

                    var hwnd = new System.Windows.Interop.WindowInteropHelper(
                        fixture.Window).Handle;
                    Set(fixture.Window, "_rawMainWindowHandle", hwnd);
                    Set(fixture.Window, "_rawInputInitialized", true);
                    Set(fixture.Window, "_isVideoPresenterSpecialMode", true);
                    Set(fixture.Window, "_currentToolMode", "pen");

                    int strokesBefore = fixture.Canvas.Strokes.Count;
                    int dryStrokesBefore = host.CachedStrokeCount;
                    var downPen = typeof(MainWindow).GetMethod(
                        "HandleRawContactDownWithKind", Members);
                    var move = typeof(MainWindow).GetMethod(
                        "HandleRawContactMove", Members);
                    var up = typeof(MainWindow).GetMethod(
                        "HandleRawContactUp", Members);
                    downPen.Invoke(fixture.Window, new[]
                    {
                        RawContactEvent(77, "Down", 300, 220, 0.72f), 0L, true
                    });
                    move.Invoke(fixture.Window, new[]
                    {
                        RawContactEvent(77, "Move", 360, 245, 0.91f), 1L
                    });
                    RealtimeInkFrameScheduler.Flush();
                    var liveVisuals = (System.Collections.ICollection)typeof(MainWindow)
                        .GetProperty("StrokeVisualList", Members).GetValue(fixture.Window);
                    Check(liveVisuals.Count > 0,
                        "Booth RawInput pen did not create a live stroke visual");
                    Check(host.Engine.DirectCompositionTargetHandle == hwnd,
                        "Committed booth dry ink must still use the main-window D3D11 target");
                    var activeVisual = ((System.Collections.IDictionary)liveVisuals)
                        .Values.Cast<StrokeVisual>().FirstOrDefault();
                    Check(activeVisual != null && !activeVisual.SuppressVisualRendering,
                        "Booth wet ink must stay on the WPF/WinRT live layer");
                    Check(!Field<bool>(host, "_dcompLiveOverlayActive")
                          && !Field<bool>(fixture.Window, "_dcompLiveInkWpfSuppressed"),
                        "Booth wet ink must not enter the D3D11 live overlay");

                    up.Invoke(fixture.Window, new[]
                    {
                        RawContactEvent(77, "Up", 360, 245, 0.91f)
                    });
                    RealtimeInkFrameScheduler.Flush();
                    Pump();
                    Check(fixture.Canvas.Strokes.Count == strokesBefore + 1,
                        "Booth RawInput pen did not commit its wet stroke");
                    Check(host.CachedStrokeCount == dryStrokesBefore + 1,
                        "Committed booth stroke did not hand off to the D3D11 dry-ink layer");
                }
                finally
                {
                    host?.Dispose();
                }
            }
            finally
            {
                GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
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

        private static void TabletPenKeepsWpfFallbackUntilRawFrameDecodes()
        {
            var settings = TranslationSettings();
            settings.Input.UseRawInputStack = true;
            settings.Input.ContinuousCanvasInput = true;
            settings.Canvas.InkStyle = 2;
            using var fixture = new Fixture(settings);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(fixture.Window).Handle;
            Set(fixture.Window, "_rawMainWindowHandle", hwnd);
            Set(fixture.Window, "_rawInputInitialized", true);
            Set(fixture.Window, "_rawInputUsesHelper", true);
            Set(fixture.Window, "_rawContactTracker", new ContactTracker(800, 450));
            Set(fixture.Window, "_rawPenContactTracker", new ContactTracker(800, 450));
            Field<HashSet<IntPtr>>(fixture.Window, "_rawPenDeviceHandles").Add(new IntPtr(0x201));

            var canCapture = typeof(MainWindow).GetMethod("CanRawInputCapturePhysicalPen", Members);
            Check(!(bool)canCapture.Invoke(fixture.Window, null),
                "A detected tablet must not suppress WPF pen events before any raw pen frame decodes");

            // Simulate the WPF fallback stroke that is already in progress when RawInput first
            // proves it can decode this tablet. The decoded frame must be ignored for that stroke.
            Set(fixture.Window, "_rawWpfFallbackPenId", 77);
            Set(fixture.Window, "_rawWpfFallbackPenSuppressUntilTick", long.MaxValue);
            var penDown = new RawHidTouch.RawContact(
                0, false, 0, true, 500, 500, 1000, 1000, 0, 0, 0.7);
            typeof(MainWindow).GetMethod("ProcessRawFrame", Members).Invoke(fixture.Window, new object[]
            {
                MakeRawHidFrame("TABLET", 0x0D, 0x02, false, penDown), 10L
            });
            Check(Field<bool>(fixture.Window, "_rawPenInputObserved"),
                "A decoded tablet pen frame did not mark RawInput pen capability as observed");
            Check(Field<System.Collections.IDictionary>(fixture.Window, "_rawContacts").Count == 0,
                "RawInput duplicated the WPF fallback pen stroke while the first raw frame was observed");

            // After the fallback stroke lifts, hold off trailing raw frames until the
            // matching raw lift arrives instead of blocking the next quick stroke.
            Set(fixture.Window, "_rawWpfFallbackPenId", -1);
            Set(fixture.Window, "_rawWpfFallbackPenSuppressUntilTick", Environment.TickCount64 + 5000);
            typeof(MainWindow).GetMethod("ProcessRawFrame", Members).Invoke(fixture.Window, new object[]
            {
                MakeRawHidFrame("TABLET", 0x0D, 0x02, false, penDown), 20L
            });
            Check(Field<System.Collections.IDictionary>(fixture.Window, "_rawContacts").Count == 0,
                "Trailing raw pen frames bypassed the post-WPF grace window");

            var penUp = new RawHidTouch.RawContact(
                0, false, 0, false, 500, 500, 1000, 1000, 0, 0, 0.0);
            typeof(MainWindow).GetMethod("ProcessRawFrame", Members).Invoke(fixture.Window, new object[]
            {
                MakeRawHidFrame("TABLET", 0x0D, 0x02, false, penUp), 30L
            });
            Check(Field<long>(fixture.Window, "_rawWpfFallbackPenSuppressUntilTick") == 0,
                "A raw lift frame did not end the post-WPF grace window");
            Check((bool)canCapture.Invoke(fixture.Window, null),
                "RawInput pen takeover did not activate after a valid pen frame was decoded");

            Set(fixture.Window, "_rawLastPenTick", Environment.TickCount64 - 5000);
            Check(!(bool)canCapture.Invoke(fixture.Window, null),
                "RawInput kept swallowing WPF pen input after the helper stopped delivering pen frames");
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
            var partialOverlapStroke = new Stroke(
                new StylusPointCollection
                {
                    new StylusPoint(310, 160),
                    new StylusPoint(400, 160)
                },
                new DrawingAttributes
                {
                    Color = Colors.Green,
                    Width = 6,
                    Height = 6,
                    IgnorePressure = true
                });
            fixture.Canvas.Strokes.Add(outsideStroke);
            fixture.Canvas.Strokes.Add(partialOverlapStroke);
            System.Windows.Controls.InkCanvas.SetLeft(fixture.Image, 170);
            System.Windows.Controls.InkCanvas.SetTop(fixture.Image, 130);
            var partialImage = new Image { Width = 20, Height = 20, IsHitTestVisible = false };
            fixture.Canvas.Children.Add(partialImage);
            System.Windows.Controls.InkCanvas.SetLeft(partialImage, 330);
            System.Windows.Controls.InkCanvas.SetTop(partialImage, 130);
            fixture.Canvas.UpdateLayout();

            Call(fixture.Window, "CompleteRectangleSelection",
                new Rect(120, 100, 220, 140));
            StrokeCollection selected = fixture.Canvas.GetSelectedStrokes();
            Rect imageBounds = (Rect)Call(
                fixture.Window, "GetUIElementBounds", fixture.Image);
            Check(selected.Contains(fixture.Ink)
                  && selected.Contains(partialOverlapStroke)
                  && !selected.Contains(outsideStroke),
                "Rectangle selection must select fully enclosed and intersecting ink strokes only");
            Check(Field<HashSet<FrameworkElement>>(
                      fixture.Window, "_selectedElements").Contains(fixture.Image)
                  && Field<HashSet<FrameworkElement>>(
                      fixture.Window, "_selectedElements").Contains(partialImage),
                "Rectangle selection must select enclosed and intersecting media elements: " +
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

        private static void TouchDragMotionFilterAttenuatesTouchJitter()
        {
            var filter = new TouchDragMotionFilter();
            long frequency = Stopwatch.Frequency;
            long origin = frequency;
            filter.Reset(new Point(100, 100), origin);

            double min = double.MaxValue;
            double max = double.MinValue;
            for (int i = 1; i <= 16; i++)
            {
                double rawY = i % 2 == 0 ? 103 : 98;
                var filtered = filter.Filter(
                    new Point(100 + i * 2, rawY),
                    origin + (long)(i * frequency / 120.0));
                if (i >= 3)
                {
                    min = Math.Min(min, filtered.Y);
                    max = Math.Max(max, filtered.Y);
                }
            }
            Check(max - min < 2.25,
                $"Touch drag filter preserved high-frequency jitter: range={max - min:F2}px");

            filter.Reset(new Point(100, 100), origin);
            var rawEnd = new Point();
            var smoothEnd = new Point();
            for (int i = 1; i <= 8; i++)
            {
                rawEnd = new Point(100 + i * 20, 100 + i * 10);
                smoothEnd = filter.Filter(rawEnd, origin + (long)(i * frequency / 120.0));
            }
            Check((rawEnd - smoothEnd).Length < 15,
                $"Touch drag filter added excessive latency: raw={rawEnd}, filtered={smoothEnd}");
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
            var restoredBoardPen = fixture.Window.FindView("board.pen") as BoardToolbarButton;
            Check(restoredBoardPen != null
                  && restoredBoardPen.Background != null
                  && !restoredBoardPen.Background.Equals(Brushes.Transparent),
                "Returning to Whiteboard must reapply pen highlight to the rebuilt board toolbar");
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

        private static void BoothD3D11CameraRelocatesWpfWetInkIntoExistingChrome()
        {
            using var fixture = new Fixture(new Settings());
            var mainRoot = (Grid)fixture.Window.Content;
            var realtime = new Grid
            {
                IsHitTestVisible = false,
                Visibility = Visibility.Visible
            };
            var multithreaded = new InkHostElement
            {
                IsHitTestVisible = false,
                Visibility = Visibility.Visible
            };
            mainRoot.Children.Add(realtime);
            mainRoot.Children.Add(multithreaded);
            Set(fixture.Window, "RealtimeInkLayer", realtime);
            Set(fixture.Window, "MultithreadedInkLayer", multithreaded);

            var specialContainer = new Grid { Background = Brushes.Black };
            Set(fixture.Window, "VideoPresenterSpecialModeContainer", specialContainer);
            var cover = Field<Grid>(fixture.Window, "GridBackgroundCover");
            cover.Background = Brushes.DimGray;
            Set(fixture.Window, "_isVideoPresenterSpecialMode", true);

            var chrome = new Ink_Canvas.Windows.ScreenChromeWindow(fixture.Window);
            Set(fixture.Window, "_screenChromeWindow", chrome);
            try
            {
                int windowCount = Application.Current.Windows.Count;
                Call(fixture.Window, "ApplyBoothCameraPresentationSurface", true);
                Check(ReferenceEquals(realtime.Parent, chrome.BoothInkWetOverlayHost)
                      && ReferenceEquals(multithreaded.Parent, chrome.BoothInkWetOverlayHost),
                    "D3D11 camera presentation must move WPF/multithreaded wet ink into the existing ScreenChrome overlay");
                Check(ReferenceEquals(specialContainer.Background, Brushes.Transparent)
                      && ReferenceEquals(cover.Background, Brushes.Transparent),
                    "D3D11 camera presentation must expose transparent WPF regions above the D3D11 video layer");
                Check(Application.Current.Windows.Count == windowCount,
                    "D3D11 camera presentation must not create another window");

                Call(fixture.Window, "ApplyBoothCameraPresentationSurface", false);
                Check(ReferenceEquals(realtime.Parent, mainRoot)
                      && ReferenceEquals(multithreaded.Parent, mainRoot),
                    "Switching back to WPF camera presentation must restore the original wet-ink layers");
                Check(ReferenceEquals(specialContainer.Background, Brushes.Black)
                      && ReferenceEquals(cover.Background, Brushes.DimGray),
                    "Switching back to WPF camera presentation must restore the original WPF backgrounds");
            }
            finally
            {
                chrome.Close();
            }
        }

        private static void AreaEraserOverlayHitTestAndFeedbackInScreenChrome()
        {
            var settings = TranslationSettings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.EraseByPoint, "eraser");

            fixture.Window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/InkCanvasForClass;component/MainWindow_cs/MW_Eraser.xaml", UriKind.Relative)
            });

            var feedbackTranslate = new TranslateTransform();
            var feedback = new Image
            {
                Name = "EraserFeedback",
                Stretch = Stretch.Fill,
                Width = 0,
                Height = 0,
                Visibility = Visibility.Collapsed,
                RenderTransform = feedbackTranslate
            };
            var overlay = new System.Windows.Controls.Canvas
            {
                Name = "EraserOverlayCanvas",
                Background = Brushes.Transparent,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            overlay.Children.Add(feedback);
            ((Grid)fixture.Window.Content).Children.Add(overlay);

            Set(fixture.Window, "EraserOverlayCanvas", overlay);
            Set(fixture.Window, "EraserFeedback", feedback);
            Set(fixture.Window, "EraserFeedbackTranslateTransform", feedbackTranslate);
            Set(fixture.Window, "eraserOverlayCanvas", overlay);
            Set(fixture.Window, "eraserFeedback", feedback);
            Set(fixture.Window, "eraserFeedbackTranslateTransform", feedbackTranslate);
            fixture.Window.UpdateEraserSize();

            // Simulate first Loaded and second Loaded (as happens when adopted into ScreenChromeWindow).
            Call(fixture.Window, "EraserOverlayCanvas_Loaded", overlay, new RoutedEventArgs());
            Call(fixture.Window, "EraserOverlayCanvas_Loaded", overlay, new RoutedEventArgs());
            Check(Field<bool>(fixture.Window, "_eraserOverlayEventsHooked"),
                "EraserOverlayCanvas_Loaded must record event hook guard to prevent duplicate subscriptions");

            // 1. Area eraser overlay must have alpha >= 1 background so WS_EX_LAYERED ScreenChromeWindow captures clicks.
            fixture.Window.EnableEraserOverlay();
            Check(overlay.Visibility == Visibility.Visible && overlay.IsHitTestVisible,
                "EnableEraserOverlay must make EraserOverlayCanvas visible and hit-testable");
            Check(overlay.Background is SolidColorBrush scb && scb.Color.A >= 1,
                $"EnableEraserOverlay must set a non-zero alpha hit-test background for ScreenChromeWindow, got {overlay.Background}");
            Check(overlay.Cursor == Cursors.None,
                "Area eraser overlay must hide system cursor so only EraserFeedback is shown");
            Check(overlay.ForceCursor,
                "Area eraser overlay must force hidden cursor over canvas");
            Check(feedback.Source != null,
                "EnableEraserOverlay must ensure EraserFeedback.Source is resolved from MW_Eraser.xaml");
            Check(!feedback.IsHitTestVisible,
                "EraserFeedback must be non-hit-testable so it never interferes with hover or leave");

            // 1b. Hovering mouse or stylus before pressing down must immediately show & track EraserFeedback,
            // even if cached isUsingStrokesEraser is stale while EditingMode is EraseByPoint.
            fixture.Window.isUsingStrokesEraser = true;
            fixture.Window.UpdateAreaEraserHoverFeedback(new Point(180, 140));
            Check(feedback.Visibility == Visibility.Visible && feedback.Width >= 10 && feedback.Height > 0,
                "Area eraser hover must show EraserFeedback without pressing down");
            double initialHoverWidth = feedback.Width;
            Check(Math.Abs(feedbackTranslate.X - (180 - feedback.Width / 2)) < 0.5
                  && Math.Abs(feedbackTranslate.Y - (140 - feedback.Height / 2)) < 0.5,
                "Area eraser hover must center EraserFeedback on hover point");
            settings.Canvas.EraserSize = settings.Canvas.EraserSize == 0 ? 2 : 0;
            fixture.Window.UpdateEraserSize();
            Check(Math.Abs(feedback.Width - initialHoverWidth) > 0.5 && feedback.Visibility == Visibility.Visible,
                "Changing eraser size while hovering must immediately resize visible hover feedback");
            fixture.Window.HideAreaEraserHoverFeedback();
            Check(feedback.Visibility == Visibility.Collapsed,
                "Leaving area eraser overlay must hide hover EraserFeedback");
            fixture.Window.isUsingStrokesEraser = false;

            // 2. Starting and moving an area eraser pointer must show and position EraserFeedback.
            Call(fixture.Window, "StartEraserPointer", 101L, new Point(220, 160), false);
            Check(feedback.Visibility == Visibility.Visible && feedback.Width >= 10 && feedback.Height > 0,
                $"Area eraser StartEraserPointer did not show EraserFeedback (vis={feedback.Visibility}, size={feedback.Width}x{feedback.Height})");
            Call(fixture.Window, "MoveEraserPointer", 101L, new Point(240, 175));
            Check(feedback.Visibility == Visibility.Visible,
                "Area eraser MoveEraserPointer must keep EraserFeedback visible");
            Call(fixture.Window, "EndEraserPointer", 101L);
            Check(feedback.Visibility == Visibility.Collapsed,
                "Area eraser EndEraserPointer must hide EraserFeedback");

            // 3. Disabling overlay must reset background to Transparent (alpha == 0) so layered window passes clicks through.
            fixture.Window.DisableEraserOverlay();
            Check(overlay.Visibility == Visibility.Collapsed && !overlay.IsHitTestVisible
                  && ReferenceEquals(overlay.Background, Brushes.Transparent),
                "DisableEraserOverlay must collapse overlay and restore Transparent background");

            // 4. Palm eraser must keep background Transparent so touch passes through while feedback renders.
            fixture.Canvas.EditingMode = InkCanvasEditingMode.Ink;
            Call(fixture.Window, "BeginPalmEraser", new Point(210, 155), 80.0, 96.0);
            Check(!overlay.IsHitTestVisible && ReferenceEquals(overlay.Background, Brushes.Transparent)
                  && feedback.Visibility == Visibility.Visible,
                "BeginPalmEraser must keep EraserOverlayCanvas click-through while showing EraserFeedback");
            Call(fixture.Window, "EndPalmEraser", true);
            Check(feedback.Visibility == Visibility.Collapsed,
                "EndPalmEraser must hide EraserFeedback");
        }

        private static void HighlighterScalesStretchesAndRotatesWithLassoBox()
        {
            var settings = TranslationSettings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Select, "select");
            var highlightLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            var selectionOverlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "SelectedInkHighlightLayer", highlightLayer);
            Set(fixture.Window, "ImageSelectionOverlay", selectionOverlay);

            static (double EffectiveW, double EffectiveH, double AngleDeg) MeasureNib(Stroke s)
            {
                var da = s.DrawingAttributes;
                var tip = da.StylusTipTransform;
                double w = da.Width * Math.Sqrt(tip.M11 * tip.M11 + tip.M12 * tip.M12);
                double h = da.Height * Math.Sqrt(tip.M21 * tip.M21 + tip.M22 * tip.M22);
                double angle = Math.Atan2(tip.M12, tip.M11) * (180.0 / Math.PI);
                return (w, h, angle);
            }

            Stroke CreateHighlighter() => new Stroke(
                new StylusPointCollection
                {
                    new StylusPoint(120, 180, 0.5f),
                    new StylusPoint(320, 180, 0.5f)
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

            // 1. Uniform corner resize must scale highlighter nib proportionally.
            var hl1 = CreateHighlighter();
            fixture.Canvas.Strokes.Clear();
            fixture.Canvas.Strokes.Add(hl1);
            fixture.Canvas.Select(new StrokeCollection { hl1 });
            fixture.Window.UpdateCompositeSelectionOverlay();
            double frameW = selectionOverlay.CurrentFrameWidth;
            double frameH = selectionOverlay.CurrentFrameHeight;
            fixture.Window.PrepareCompositeTransformBaseline();
            fixture.Window.ResizeCompositeSelectionByCorner(new Vector(frameW, frameH), ImageResizeCorner.BottomRight, lockAspect: true);
            var scaled = MeasureNib(hl1);
            double expectedScale = selectionOverlay.CurrentFrameWidth / frameW;
            Check(Math.Abs(scaled.EffectiveW - 24.0 * expectedScale) < 1.0
                  && Math.Abs(scaled.EffectiveH - 8.0 * expectedScale) < 1.0,
                $"Uniform corner resize did not scale highlighter nib: expected {24 * expectedScale:F1}x{8 * expectedScale:F1}, got {scaled.EffectiveW:F2}x{scaled.EffectiveH:F2}");

            // 2. Right-edge stretch must widen highlighter X while keeping Y constant.
            var hl2 = CreateHighlighter();
            fixture.Canvas.Strokes.Clear();
            fixture.Canvas.Strokes.Add(hl2);
            fixture.Canvas.Select(new StrokeCollection { hl2 });
            fixture.Window.UpdateCompositeSelectionOverlay();
            double baseW2 = selectionOverlay.CurrentFrameWidth;
            fixture.Window.PrepareCompositeTransformBaseline();
            fixture.Window.ResizeCompositeSelectionByCorner(new Vector(baseW2, 0), ImageResizeCorner.Right, lockAspect: false);
            var stretchedX = MeasureNib(hl2);
            double scaleX2 = selectionOverlay.CurrentFrameWidth / baseW2;
            Check(Math.Abs(stretchedX.EffectiveW - 24.0 * scaleX2) < 1.0
                  && Math.Abs(stretchedX.EffectiveH - 8.0) < 0.5,
                $"Horizontal edge stretch did not stretch highlighter X independently: expected {24 * scaleX2:F1}x8.0, got {stretchedX.EffectiveW:F2}x{stretchedX.EffectiveH:F2}");

            // 3. Bottom-edge stretch must stretch highlighter Y while keeping X constant.
            var hl3 = CreateHighlighter();
            fixture.Canvas.Strokes.Clear();
            fixture.Canvas.Strokes.Add(hl3);
            fixture.Canvas.Select(new StrokeCollection { hl3 });
            fixture.Window.UpdateCompositeSelectionOverlay();
            double baseH3 = selectionOverlay.CurrentFrameHeight;
            fixture.Window.PrepareCompositeTransformBaseline();
            fixture.Window.ResizeCompositeSelectionByCorner(new Vector(0, baseH3), ImageResizeCorner.Bottom, lockAspect: false);
            var stretchedY = MeasureNib(hl3);
            double scaleY3 = selectionOverlay.CurrentFrameHeight / baseH3;
            Check(Math.Abs(stretchedY.EffectiveW - 24.0) < 0.5
                  && Math.Abs(stretchedY.EffectiveH - 8.0 * scaleY3) < 1.0,
                $"Vertical edge stretch did not stretch highlighter Y independently: expected 24.0x{8 * scaleY3:F1}, got {stretchedY.EffectiveW:F2}x{stretchedY.EffectiveH:F2}");

            // 4. Selection rotation must rotate highlighter nib angle while keeping size.
            var hl4 = CreateHighlighter();
            fixture.Canvas.Strokes.Clear();
            fixture.Canvas.Strokes.Add(hl4);
            fixture.Canvas.Select(new StrokeCollection { hl4 });
            fixture.Window.UpdateCompositeSelectionOverlay();
            fixture.Window.PrepareCompositeTransformBaseline();
            fixture.Window.RotateCompositeSelection(45.0);
            var rotated = MeasureNib(hl4);
            Check(Math.Abs(rotated.EffectiveW - 24.0) < 0.5
                  && Math.Abs(rotated.EffectiveH - 8.0) < 0.5
                  && Math.Abs(rotated.AngleDeg - 45.0) < 1.0,
                $"Selection rotation did not rotate highlighter nib: got {rotated.EffectiveW:F2}x{rotated.EffectiveH:F2} @ {rotated.AngleDeg:F2}deg");

            // 5. Deferred GPU selection preview commit must also scale highlighter DrawingAttributes.
            bool savedSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkCanvasHost host = null;
            try
            {
                var hl5 = CreateHighlighter();
                fixture.Canvas.Strokes.Clear();
                fixture.Canvas.Strokes.Add(hl5);
                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive, "Deferred highlighter resize test failed to attach GPU host");
                Set(fixture.Window, "_gpuInkHost", host);
                host.FlushNow();

                fixture.Canvas.Select(new StrokeCollection { hl5 });
                fixture.Window.UpdateCompositeSelectionOverlay();
                double baseW5 = selectionOverlay.CurrentFrameWidth;
                double baseH5 = selectionOverlay.CurrentFrameHeight;
                fixture.Window.PrepareCompositeTransformBaseline();
                fixture.Window.ResizeCompositeSelectionByCorner(new Vector(baseW5 * 0.5, baseH5 * 0.5), ImageResizeCorner.BottomRight, lockAspect: true);
                Call(fixture.Window, "CommitCompositeTransformHistory");
                var deferredScaled = MeasureNib(hl5);
                double expected5 = selectionOverlay.CurrentFrameWidth / baseW5;
                Check(Math.Abs(deferredScaled.EffectiveW - 24.0 * expected5) < 1.0
                      && Math.Abs(deferredScaled.EffectiveH - 8.0 * expected5) < 1.0,
                    $"Deferred GPU selection commit did not scale highlighter nib: expected {24 * expected5:F1}x{8 * expected5:F1}, got {deferredScaled.EffectiveW:F2}x{deferredScaled.EffectiveH:F2}");
            }
            finally
            {
                host?.Dispose();
                GpuInkD3D11Engine.AllowSoftwareRasterizer = savedSoftware;
            }
        }

        private static void StylusAndTouchCursorModesAndDotVisual()
        {
            var settings = TranslationSettings();
            Check(settings.Canvas.StylusCursorType == 0,
                "StylusCursorType must default to 0 (dot)");
            Check(settings.Canvas.TouchCursorType == 0,
                "TouchCursorType must default to 0 (hidden)");

            // Verify mode resolution & clamping.
            settings.Canvas.StylusCursorType = 3;
            settings.Canvas.CustomStylusCursorPath = @"C:\cursors\pen.cur";
            Check(MainWindow.ResolveStylusCursorMode(settings) == 3
                  && MainWindow.ShouldUseCustomStylusCursor(settings, out string penPath)
                  && penPath == @"C:\cursors\pen.cur",
                "Custom stylus cursor mode did not resolve");

            settings.Canvas.StylusCursorType = 99;
            Check(MainWindow.ResolveStylusCursorMode(settings) == 0,
                "Out-of-range StylusCursorType must fall back to 0");

            settings.Canvas.TouchCursorType = 4;
            settings.Canvas.CustomTouchCursorPath = @"C:\cursors\touch.cur";
            Check(MainWindow.ResolveTouchCursorMode(settings) == 4
                  && MainWindow.ShouldUseCustomTouchCursor(settings, out string touchPath)
                  && touchPath == @"C:\cursors\touch.cur",
                "Custom touch cursor mode did not resolve");

            settings.Canvas.TouchCursorType = -3;
            Check(MainWindow.ResolveTouchCursorMode(settings) == 0,
                "Out-of-range TouchCursorType must fall back to 0");

            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            var dotTransform = new TranslateTransform();
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 5,
                Height = 5,
                Visibility = Visibility.Collapsed,
                RenderTransform = dotTransform
            };
            var cursorLayer = new System.Windows.Controls.Canvas { IsHitTestVisible = false };
            cursorLayer.Children.Add(dot);
            ((Grid)fixture.Window.Content).Children.Add(cursorLayer);
            Set(fixture.Window, "DrawingCursorLayer", cursorLayer);
            Set(fixture.Window, "PenCursorDot", dot);
            Set(fixture.Window, "PenCursorDotTransform", dotTransform);

            fixture.Window.MarkCanvasPointerSource(isMouse: false, isPen: true);
            settings.Canvas.StylusCursorType = 0;
            fixture.Window.SetCursorBasedOnEditingMode(fixture.Canvas);
            Point hoverPt = new Point(260, 190);
            fixture.Window.NoteStylusHoverActivity(hoverPt);
            Call(fixture.Window, "UpdatePenHoverCursor", hoverPt, false);
            Check(dot.Visibility == Visibility.Visible && fixture.Canvas.Cursor == Cursors.None,
                "StylusCursorType=0 hover must show PenCursorDot and hide system cursor");
            Check(fixture.Window.ShouldIgnoreMouseMoveForPenCursor(hoverPt),
                "Stationary or promoted mouse move at pen hover position must not flicker pointer back to mouse");
            Check(!fixture.Window.ShouldIgnoreMouseMoveForPenCursor(new Point(hoverPt.X + 40, hoverPt.Y)),
                "Real mouse movement away from stationary pen position must switch back to mouse cursor");

            // Pen cursor modes: 4=Hidden -> Cursors.None, 1=System -> Cursors.Arrow, 2=BuiltIn -> custom cursor
            fixture.Window.MarkCanvasPointerSource(isMouse: false, isPen: true);
            settings.Canvas.StylusCursorType = 4;
            fixture.Window.SetCursorBasedOnEditingMode(fixture.Canvas);
            Check(fixture.Canvas.Cursor == Cursors.None,
                "StylusCursorType=4 (hidden) must set Cursors.None for pen pointer");

            settings.Canvas.StylusCursorType = 1;
            fixture.Window.SetCursorBasedOnEditingMode(fixture.Canvas);
            Check(fixture.Canvas.Cursor == Cursors.Arrow,
                "StylusCursorType=1 (system) must set Cursors.Arrow for pen pointer");

            // Touch cursor modes: 0=Hidden -> Cursors.None, 2=System -> Cursors.Arrow, 1=Dot -> dot visual appears!
            fixture.Window.MarkCanvasPointerSource(isMouse: false, isPen: false);
            settings.Canvas.TouchCursorType = 0;
            fixture.Window.SetCursorBasedOnEditingMode(fixture.Canvas);
            Check(fixture.Canvas.Cursor == Cursors.None,
                "TouchCursorType=0 (hidden) must set Cursors.None for touch pointer");

            settings.Canvas.TouchCursorType = 2;
            fixture.Window.SetCursorBasedOnEditingMode(fixture.Canvas);
            Check(fixture.Canvas.Cursor == Cursors.Arrow,
                "TouchCursorType=2 (system) must set Cursors.Arrow for touch pointer");

            settings.Canvas.TouchCursorType = 1;
            fixture.Window.SetCursorBasedOnEditingMode(fixture.Canvas);
            Check(fixture.Canvas.Cursor == Cursors.None,
                "TouchCursorType=1 (dot) must hide system cursor and draw dot visual");
            fixture.Window.UpdateTouchCursorDot(new Point(240, 180), active: true);
            Check(dot.Visibility == Visibility.Visible && Field<bool>(fixture.Window, "_touchCursorDotVisible"),
                "TouchCursorType=1 must show PenCursorDot during active touch");
            fixture.Window.UpdateTouchCursorDot(new Point(240, 180), active: false);
            Check(dot.Visibility == Visibility.Collapsed && !Field<bool>(fixture.Window, "_touchCursorDotVisible"),
                "Ending touch must collapse touch cursor dot");

            // Verify CanvasPage renders both new expanders below mouse cursor.
            var canvasPage = new Ink_Canvas.Windows.SettingsViews.Pages.CanvasPage();
            Check(canvasPage.FindName("ExpanderStylusCursor") != null
                  && canvasPage.FindName("ComboBoxStylusCursorType") is ComboBox stylusCombo && stylusCombo.Items.Count == 5
                  && canvasPage.FindName("ExpanderTouchCursor") != null
                  && canvasPage.FindName("ComboBoxTouchCursorType") is ComboBox touchCombo && touchCombo.Items.Count == 5,
                "CanvasPage must expose 5-option Stylus and Touch cursor selectors below Mouse cursor");
        }

        private static void AdaptiveSettleAndWheelIdleDelaysMatchHardwareAndSceneLoad()
        {
            // Fast hardware + light scene: significantly faster than 650/950 ms.
            TimeSpan fastSettle = GpuInkCanvasHost.ComputeAdaptiveHeldPreviewSettleDelay(true, 2.0, 1000);
            TimeSpan fastWheel = GpuInkCanvasHost.ComputeAdaptiveWheelGestureIdleDelay(true, 2.0, 1000);
            Check(fastSettle == TimeSpan.FromMilliseconds(380),
                $"Expected fast hardware settle delay 380ms, got {fastSettle.TotalMilliseconds}ms");
            Check(fastWheel == TimeSpan.FromMilliseconds(320),
                $"Expected fast hardware wheel idle delay 320ms, got {fastWheel.TotalMilliseconds}ms");

            // Moderate hardware/scene load: smoothly interpolated between min and max.
            TimeSpan midSettle = GpuInkCanvasHost.ComputeAdaptiveHeldPreviewSettleDelay(true, 27.5, 1000);
            TimeSpan midWheel = GpuInkCanvasHost.ComputeAdaptiveWheelGestureIdleDelay(true, 27.5, 1000);
            Check(midSettle > fastSettle && midSettle < TimeSpan.FromMilliseconds(650),
                $"Expected mid settle delay between 380ms and 650ms, got {midSettle.TotalMilliseconds}ms");
            Check(midWheel > fastWheel && midWheel < TimeSpan.FromMilliseconds(950),
                $"Expected mid wheel delay between 320ms and 950ms, got {midWheel.TotalMilliseconds}ms");

            // Slow hardware OR very dense scene: preserves full 650ms / 950ms continuous-zoom grace window.
            Check(GpuInkCanvasHost.ComputeAdaptiveHeldPreviewSettleDelay(true, 55.0, 1000) == TimeSpan.FromMilliseconds(650)
                  && GpuInkCanvasHost.ComputeAdaptiveWheelGestureIdleDelay(true, 55.0, 1000) == TimeSpan.FromMilliseconds(950),
                "Slow hardware must retain the full 650ms settle / 950ms wheel idle delays");
            Check(GpuInkCanvasHost.ComputeAdaptiveHeldPreviewSettleDelay(true, 4.0, 150_000) == TimeSpan.FromMilliseconds(650)
                  && GpuInkCanvasHost.ComputeAdaptiveWheelGestureIdleDelay(true, 4.0, 150_000) == TimeSpan.FromMilliseconds(950),
                "Very dense scenes must retain the full 650ms settle / 950ms wheel idle delays");

            // Software/WARP renderer: always preserves full 650ms / 950ms delays.
            Check(GpuInkCanvasHost.ComputeAdaptiveHeldPreviewSettleDelay(false, 1.0, 100) == TimeSpan.FromMilliseconds(650)
                  && GpuInkCanvasHost.ComputeAdaptiveWheelGestureIdleDelay(false, 1.0, 100) == TimeSpan.FromMilliseconds(950),
                "Software/WARP renderer must always retain the full 650ms settle / 950ms wheel idle delays");
        }

        private static void LiveGpuAreaEraserCommitsExactVectorTruncationOnRelease()
        {
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = false;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = true;
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByPoint);
            GpuInkCanvasHost gpuHost = null;
            try
            {
                fixture.Canvas.Strokes.Clear();
                var original = new Stroke(
                    new StylusPointCollection { new StylusPoint(60, 160, 0.5f), new StylusPoint(340, 160, 0.5f) },
                    new DrawingAttributes { Color = Colors.Crimson, Width = 8, Height = 8, IgnorePressure = true });
                fixture.Canvas.Strokes.Add(original);

                gpuHost = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(gpuHost != null && gpuHost.IsActive, "Live GPU area eraser test requires active GPU host");
                Set(fixture.Window, "_gpuInkHost", gpuHost);
                Set(fixture.Window, "eraserWidth", 36.0);
                Set(fixture.Window, "isEraserCircleShape", false);
                gpuHost.FlushNow();

                // Drag area eraser vertically across the midpoint (x = 200).
                Call(fixture.Window, "StartEraserPointer", 77L, new Point(200, 120), false);
                Call(fixture.Window, "MoveEraserPointer", 77L, new Point(200, 200));

                // During drag: GPU shows live Destination-Out transparent hole while original stroke stays intact.
                Check(fixture.Canvas.Strokes.Count == 1 && fixture.Canvas.Strokes.Contains(original),
                    "Live GPU area eraser must not fragment inkCanvas.Strokes before pointer release");
                Check(gpuHost.HasActiveLiveOverlay,
                    "Live GPU area eraser must render transparent Destination-Out preview during drag");

                // On lift: exact vector truncation splits the stroke into left & right fragments with 1 undo entry.
                Call(fixture.Window, "EndEraserPointer", 77L);
                Check(!gpuHost.HasActiveLiveOverlay,
                    "Releasing area eraser must clear the live GPU overlay");
                Check(fixture.Canvas.Strokes.Count == 2 && !fixture.Canvas.Strokes.Contains(original),
                    $"Expected 2 truncated fragments after release, got {fixture.Canvas.Strokes.Count}");
                Rect leftBounds = fixture.Canvas.Strokes[0].GetBounds();
                Rect rightBounds = fixture.Canvas.Strokes[1].GetBounds();
                if (leftBounds.Left > rightBounds.Left) (leftBounds, rightBounds) = (rightBounds, leftBounds);
                Check(leftBounds.Right < 190 && rightBounds.Left > 210,
                    $"Truncated fragments must leave an exact gap around x=200: leftRight={leftBounds.Right:F1}, rightLeft={rightBounds.Left:F1}");

                // Undo restores the single uncut original stroke.
                var machine = Field<TimeMachine>(fixture.Window, "timeMachine");
                var history = machine.Undo();
                Check(history != null, "Live GPU area eraser must commit one undo record on release");
                Call(fixture.Window, "ApplyHistoryToCanvas", history, null, null);
                Check(fixture.Canvas.Strokes.Count == 1 && fixture.Canvas.Strokes.Contains(original),
                    "Undo after live GPU area erase must restore the original uncut stroke");
            }
            finally
            {
                Set(fixture.Window, "_gpuInkHost", null);
                gpuHost?.Dispose();
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void GpuLineEraseDimsInPlaceAndDeletesOnRelease()
        {
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            GpuInkD3D11Engine.PreferDirectCompositionPresent = false;
            GpuInkD3D11Engine.PreferWriteableBitmapPresent = true;
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByStroke);
            GpuInkCanvasHost gpuHost = null;
            try
            {
                fixture.Canvas.Strokes.Clear();
                var victim = new Stroke(
                    new StylusPointCollection { new StylusPoint(60, 120, 0.5f), new StylusPoint(300, 120, 0.5f) },
                    new DrawingAttributes { Color = Colors.Red, Width = 16, Height = 16, IgnorePressure = true });
                var survivor = new Stroke(
                    new StylusPointCollection { new StylusPoint(60, 210, 0.5f), new StylusPoint(300, 210, 0.5f) },
                    new DrawingAttributes { Color = Colors.Lime, Width = 16, Height = 16, IgnorePressure = true });
                fixture.Canvas.Strokes.Add(victim);
                fixture.Canvas.Strokes.Add(survivor);

                gpuHost = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(gpuHost != null && gpuHost.IsActive, "GPU line erase test requires active GPU host");
                Set(fixture.Window, "_gpuInkHost", gpuHost);
                gpuHost.FlushNow();

                // Swipe across victim: stays in inkCanvas.Strokes and renders semi-transparent (~42% alpha) in GPU.
                Call(fixture.Window, "MarkStrokesForLineErase", new StrokeCollection { victim });
                Check(fixture.Canvas.Strokes.Contains(victim) && fixture.Canvas.Strokes.Contains(survivor),
                    "GPU line erase preview must keep hit stroke in-place in Z-order until pointer release");

                int w = gpuHost.Engine.PixelWidth;
                int h = gpuHost.Engine.PixelHeight;
                int px = Math.Clamp((int)Math.Round(180.0 * w / fixture.Canvas.Width), 0, w - 1);
                int pyVictim = Math.Clamp((int)Math.Round(120.0 * h / fixture.Canvas.Height), 0, h - 1);
                int pySurvivor = Math.Clamp((int)Math.Round(210.0 * h / fixture.Canvas.Height), 0, h - 1);
                byte[] pixels = gpuHost.ReadBackPixels();
                byte victimAlpha = pixels[(pyVictim * w + px) * 4 + 3];
                byte survivorAlpha = pixels[(pySurvivor * w + px) * 4 + 3];
                Check(victimAlpha >= 90 && victimAlpha <= 125,
                    $"GPU line-erase preview must dim hit stroke to ~42% alpha, got A={victimAlpha}");
                Check(survivorAlpha >= 245,
                    $"Untouched stroke must remain opaque during GPU line-erase preview, got A={survivorAlpha}");

                // Release: deletes victim in one batch and commits one undo record.
                Call(fixture.Window, "FinalizePendingLineErase");
                Check(!fixture.Canvas.Strokes.Contains(victim) && fixture.Canvas.Strokes.Contains(survivor),
                    "Releasing line eraser must delete the dimmed stroke and preserve untouched strokes");
                pixels = gpuHost.ReadBackPixels();
                Check(pixels[(pyVictim * w + px) * 4 + 3] == 0 && pixels[(pySurvivor * w + px) * 4 + 3] >= 245,
                    "After line-erase release, victim pixels must disappear while survivor stays opaque");

                var machine = Field<TimeMachine>(fixture.Window, "timeMachine");
                var history = machine.Undo();
                Check(history != null, "GPU line erase must commit an undo entry on release");
                Call(fixture.Window, "ApplyHistoryToCanvas", history, null, null);
                gpuHost.FlushNow();
                Check(fixture.Canvas.Strokes.Contains(victim),
                    "Undo after GPU line erase must restore the erased stroke");
                pixels = gpuHost.ReadBackPixels();
                Check(pixels[(pyVictim * w + px) * 4 + 3] >= 245,
                    "Undone line-erased stroke must render back at full opacity");
            }
            finally
            {
                Set(fixture.Window, "_gpuInkHost", null);
                gpuHost?.Dispose();
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
            }
        }

        private static void ApplyToolStatePreservesLineEraseOverlay()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByStroke);
            InitializeToolbarState(fixture);
            var (overlay, _) = AttachLineEraseOverlay(fixture);
            Call(fixture.Window, "DisableEraserOverlay");
            Check(!overlay.IsHitTestVisible, "Precondition: overlay disabled before ApplyToolState");

            var stateType = typeof(MainWindow).GetNestedType("ModeToolState", BindingFlags.NonPublic);
            Check(stateType != null, "ModeToolState nested type not found");
            var states = Array.CreateInstance(stateType, 3);
            for (int i = 0; i < 3; i++)
                states.SetValue(Activator.CreateInstance(stateType), i);
            var slot1 = states.GetValue(1);
            stateType.GetField("Valid")?.SetValue(slot1, true);
            stateType.GetField("ToolMode")?.SetValue(slot1, "eraserByStrokes");
            stateType.GetField("EditingMode")?.SetValue(slot1, InkCanvasEditingMode.EraseByStroke);
            Set(fixture.Window, "_modeToolStates", states);

            Call(fixture.Window, "ApplyToolState", 1);
            Check(overlay.IsHitTestVisible && overlay.Visibility == Visibility.Visible,
                "ApplyToolState for eraserByStrokes must keep EraserOverlayCanvas enabled so line-erase preview works");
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

        private static void ClickThroughCursorWindowAndToolbarZOrderAboveScreenChrome()
        {
            var settings = TranslationSettings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.EraseByPoint, "eraser");

            // Replace Fixture's uninitialized FloatingToolbarWindow stub so real HWNDs are created
            // and we can assert actual Win32 Z-order and WM_NCHITTEST behavior.
            Set(fixture.Window, "_floatingToolbarWindow", null);
            Set(fixture.Window, "FloatingbarUIForInkReplay", new Grid { Visibility = Visibility.Visible });
            fixture.Window.EnsureScreenChromeWindow();
            fixture.Window.EnsureFloatingToolbarWindow();
            fixture.Window.ShowScreenChromeWindow();
            fixture.Window.ShowFloatingToolbarWindow();
            PumpFor(TimeSpan.FromMilliseconds(60));

            var screenChrome = fixture.Window.ScreenChromeWindowInstance;
            var cursorWin = fixture.Window.DrawingCursorWindowInstance;
            var toolbarWin = fixture.Window.FloatingToolbarWindowInstance;
            Window underlayWindow = null;
            IntPtr underlayHandle = IntPtr.Zero;
            Check(screenChrome != null && cursorWin != null && toolbarWin != null,
                "Chrome, cursor overlay, and floating toolbar windows must be created");

            try
            {
                // 1. ClickThroughCursorWindow must carry WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                // and respond HTTRANSPARENT (-1) to WM_NCHITTEST so WISP/Win32 never steals stylus focus from MainWindow.
                IntPtr cursorHwnd = new System.Windows.Interop.WindowInteropHelper(cursorWin).Handle;
                Check(cursorHwnd != IntPtr.Zero, "ClickThroughCursorWindow must have a valid HWND");
                int exStyle = GetWindowLongPtr32(cursorHwnd, -20);
                const int wsExTransparent = 0x00000020;
                const int wsExLayered = 0x00080000;
                const int wsExNoActivate = 0x08000000;
                const int wsExToolWindow = 0x00000080;
                Check((exStyle & wsExTransparent) != 0 && (exStyle & wsExLayered) != 0
                      && (exStyle & wsExNoActivate) != 0 && (exStyle & wsExToolWindow) != 0,
                    $"ClickThroughCursorWindow missing click-through styles: exStyle=0x{exStyle:X}");
                IntPtr hitResult = SendMessage(cursorHwnd, 0x0084 /* WM_NCHITTEST */, IntPtr.Zero, IntPtr.Zero);
                Check(hitResult == new IntPtr(-1),
                    $"ClickThroughCursorWindow must return HTTRANSPARENT (-1) on WM_NCHITTEST, got {hitResult}");

                // 2. ScreenChromeWindow must pass through WM_NCHITTEST over non-hit-testable visual elements,
                // while keeping hit-testing active over EraserOverlayCanvas (#01000000).
                var ghostDot = new System.Windows.Shapes.Ellipse
                {
                    Width = 24,
                    Height = 24,
                    Fill = Brushes.Red,
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(60, 60, 0, 0)
                };
                screenChrome.SelectionChromeHost.Children.Add(ghostDot);
                screenChrome.UpdateLayout();
                Point dotScreenPx = screenChrome.PointToScreen(new Point(72, 72));
                Check(screenChrome.ShouldPassThroughNcHitTest(dotScreenPx),
                    "ScreenChromeWindow must pass through WM_NCHITTEST over IsHitTestVisible=false overlays");

                var eraserOverlay = new System.Windows.Controls.Canvas
                {
                    Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                    Visibility = Visibility.Visible,
                    IsHitTestVisible = true
                };
                screenChrome.SelectionChromeHost.Children.Add(eraserOverlay);
                screenChrome.UpdateLayout();
                Check(!screenChrome.ShouldPassThroughNcHitTest(dotScreenPx),
                    "ScreenChromeWindow must NOT pass through WM_NCHITTEST when active EraserOverlayCanvas is hit-testable");

                // 3. Even after SyncScreenChromeWindowGeometry() and EnableEraserOverlay(),
                // FloatingToolbarWindow must remain strictly ABOVE ScreenChromeWindow in real Win32 Z-order.
                Call(fixture.Window, "SyncScreenChromeWindowGeometry");
                Set(fixture.Window, "EraserOverlayCanvas", eraserOverlay);
                Set(fixture.Window, "eraserOverlayCanvas", eraserOverlay);
                fixture.Window.EnableEraserOverlay();
                PumpFor(TimeSpan.FromMilliseconds(40));

                Check(toolbarWin.VerifyZOrderAboveOwner(),
                    "FloatingToolbarWindow must remain strictly above ScreenChromeWindow after SyncScreenChromeWindowGeometry & EnableEraserOverlay");

                // 4. WinRT hosted mode makes the full-screen native underlay input-active.
                // The toolbar must also remain above that registered native underlay, even if
                // the underlay is transiently raised to the top of the topmost band.
                underlayWindow = new Window
                {
                    Width = 120,
                    Height = 90,
                    Left = 720,
                    Top = 480,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Topmost = true,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent
                };
                underlayWindow.Show();
                PumpFor(TimeSpan.FromMilliseconds(40));
                underlayHandle = new System.Windows.Interop.WindowInteropHelper(underlayWindow).Handle;
                Check(underlayHandle != IntPtr.Zero, "Native underlay probe HWND was not created");
                fixture.Window.Topmost = true;
                toolbarWin.Topmost = true;
                WindowTopmostManager.RegisterMainWindowUnderlay(underlayHandle);
                SetWindowPos(
                    underlayHandle,
                    new IntPtr(-1),
                    0, 0, 0, 0,
                    0x0001 | 0x0002 | 0x0010);
                PumpFor(TimeSpan.FromMilliseconds(40));
                toolbarWin.VerifyZOrderAboveOwner();
                Check(IsWindowAbove(
                        new System.Windows.Interop.WindowInteropHelper(toolbarWin).Handle,
                        underlayHandle),
                    "FloatingToolbarWindow must be restored above a native composition underlay");
            }
            finally
            {
                if (underlayHandle != IntPtr.Zero)
                    WindowTopmostManager.UnregisterMainWindowUnderlay(underlayHandle);
                try { underlayWindow?.Close(); } catch { }
                try { toolbarWin?.Close(); } catch { }
                try { cursorWin?.Close(); } catch { }
                try { screenChrome?.Close(); } catch { }
                try { fixture.Window.LeftSidePanelChromeWindowInstance?.Close(); } catch { }
                try { fixture.Window.RightSidePanelChromeWindowInstance?.Close(); } catch { }
            }
        }

        private static void AreaEraserClipsHighlighterCenterHoleAndEdgeWithoutDeletingSurroundingInk()
        {
            using var fixture = new Fixture(TranslationSettings(), InkCanvasEditingMode.EraseByPoint, "eraser");
            fixture.Canvas.Strokes.Clear();

            // 1. Wide horizontal highlighter (W=20, H=40, y=180..220, x=90..410).
            var hl = new Stroke(
                new StylusPointCollection { new StylusPoint(100, 200, 0.5f), new StylusPoint(400, 200, 0.5f) },
                new DrawingAttributes
                {
                    Color = Color.FromArgb(128, 255, 255, 0),
                    Width = 20,
                    Height = 40,
                    StylusTip = StylusTip.Rectangle,
                    IsHighlighter = true,
                    IgnorePressure = true,
                    FitToCurve = false
                });
            fixture.Canvas.Strokes.Add(hl);

            // Erase ONLY a 12x12 spot at center (250, 200) -> surrounding top/bottom bands must remain intact!
            var holeResult = Ink_Canvas.Ink.StrokeEraseHelper.ApplyAreaErase(
                fixture.Canvas.Strokes,
                new[] { new Ink_Canvas.Ink.EraserSample(new Point(250, 200), 12, 12) },
                isCircle: true);
            Check(holeResult.HasChanges && fixture.Canvas.Strokes.Count == 1,
                $"Erasing center of wide highlighter must carve a hole without deleting the segment, got count={fixture.Canvas.Strokes.Count}");
            var clipped = fixture.Canvas.Strokes[0] as FilledGlyphStroke;
            Check(clipped != null && clipped.GlyphGeometry != null,
                "Clipped highlighter must be a FilledGlyphStroke");
            Check(!clipped.GlyphGeometry.FillContains(new Point(250, 200)),
                "Erased center point must be empty");
            Check(clipped.GlyphGeometry.FillContains(new Point(250, 185))
                  && clipped.GlyphGeometry.FillContains(new Point(250, 215)),
                "Untouched highlighter pixels above and below the erased center must stay intact");

            // Line erase passing strictly inside the carved hole must NOT hit; passing over filled band MUST hit.
            Call(fixture.Window, "EraseStrokesAlongSegment", new Point(248, 200), new Point(252, 200));
            Check(Field<List<Stroke>>(fixture.Window, "_pendingLineEraseStrokes").Count == 0,
                "Line erase strictly inside carved hole must not falsely hit the clipped highlighter");
            Call(fixture.Window, "EraseStrokesAlongSegment", new Point(248, 185), new Point(252, 185));
            Check(Field<List<Stroke>>(fixture.Window, "_pendingLineEraseStrokes").Count == 1,
                "Line erase over filled band of clipped highlighter must hit it");
            Call(fixture.Window, "ClearLineErasePreview");
            Field<List<Stroke>>(fixture.Window, "_pendingLineEraseStrokes").Clear();
            Field<HashSet<Stroke>>(fixture.Window, "_pendingLineEraseSet").Clear();
            // WPF fallback MarkStrokesForLineErase detached clipped from inkCanvas.Strokes for preview; restore it for step 2.
            if (!fixture.Canvas.Strokes.Contains(clipped))
                fixture.Canvas.Strokes.Add(clipped);

            // 2. Graze ONLY the top edge (y=175, 24x24 -> y=163..187) -> bottom band y=195..220 must stay intact!
            var edgeResult = Ink_Canvas.Ink.StrokeEraseHelper.ApplyAreaErase(
                fixture.Canvas.Strokes,
                new[]
                {
                    new Ink_Canvas.Ink.EraserSample(new Point(150, 175), 24, 24),
                    new Ink_Canvas.Ink.EraserSample(new Point(350, 175), 24, 24)
                },
                isCircle: false);
            Check(edgeResult.HasChanges && fixture.Canvas.Strokes.Count == 1,
                $"Grazing top edge of highlighter must not delete the whole stroke, got count={fixture.Canvas.Strokes.Count}");
            clipped = fixture.Canvas.Strokes[0] as FilledGlyphStroke;
            Check(clipped != null
                  && !clipped.GlyphGeometry.FillContains(new Point(200, 182))
                  && clipped.GlyphGeometry.FillContains(new Point(200, 210)),
                "Top-edge graze must remove only top edge and keep untouched bottom band");

            // 3. Full cut straight across x=250 (y=150..250) splits into 2 independent selectable islands!
            var cutResult = Ink_Canvas.Ink.StrokeEraseHelper.ApplyAreaErase(
                fixture.Canvas.Strokes,
                new[]
                {
                    new Ink_Canvas.Ink.EraserSample(new Point(250, 150), 30, 30),
                    new Ink_Canvas.Ink.EraserSample(new Point(250, 250), 30, 30)
                },
                isCircle: true);
            Check(cutResult.HasChanges && fixture.Canvas.Strokes.Count == 2,
                $"Full cut across highlighter must split into 2 independent islands, got count={fixture.Canvas.Strokes.Count}");

            // 4. Transform (move + scale + rotate) and Clone must work cleanly on clipped FilledGlyphStroke.
            var piece = fixture.Canvas.Strokes[0] as FilledGlyphStroke;
            Check(piece != null, "Split piece must be FilledGlyphStroke");
            Rect beforeMove = piece.GetBounds();
            var clone = piece.Clone() as FilledGlyphStroke;
            Check(clone != null && clone.GlyphGeometry != null
                  && Math.Abs(clone.GetBounds().Left - beforeMove.Left) < 0.1,
                "Clone() on FilledGlyphStroke must preserve geometry");
            var m = Matrix.Identity;
            m.Translate(40, 25);
            piece.Transform(m, false);
            Rect afterMove = piece.GetBounds();
            Check(Math.Abs((afterMove.Left - beforeMove.Left) - 40) < 0.5
                  && Math.Abs((afterMove.Top - beforeMove.Top) - 25) < 0.5,
                $"Transform() must move FilledGlyphStroke geometry: before={beforeMove}, after={afterMove}");
        }

        private static void HighlighterUndoRedoFollowsAcrossSelectionGesturesCompactAffineAndAreaErase()
        {
            static (double EffectiveW, double EffectiveH, double AngleDeg) MeasureNib(Stroke s)
            {
                var da = s.DrawingAttributes;
                var tip = da.StylusTipTransform;
                double w = da.Width * Math.Sqrt(tip.M11 * tip.M11 + tip.M12 * tip.M12);
                double h = da.Height * Math.Sqrt(tip.M21 * tip.M21 + tip.M22 * tip.M22);
                double angle = Math.Atan2(tip.M12, tip.M11) * (180.0 / Math.PI);
                return (w, h, angle);
            }

            static bool HasInkAt(byte[] pixels, int width, int height, int dipX, int dipY)
            {
                if (pixels == null || dipX < 0 || dipY < 0 || dipX >= width || dipY >= height)
                    return false;
                for (int dy = -2; dy <= 2; dy++)
                {
                    int py = dipY + dy;
                    if (py < 0 || py >= height) continue;
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int px = dipX + dx;
                        if (px < 0 || px >= width) continue;
                        if (pixels[(py * width + px) * 4 + 3] > 20)
                            return true;
                    }
                }
                return false;
            }

            var settings = TranslationSettings();
            bool savedSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkCanvasHost host = null;
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Select, "select");
            var highlightLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            var selectionOverlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
            Set(fixture.Window, "SelectedInkHighlightLayer", highlightLayer);
            Set(fixture.Window, "ImageSelectionOverlay", selectionOverlay);
            var tm = Field<TimeMachine>(fixture.Window, "timeMachine");

            try
            {
                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive, "Highlighter undo/redo test failed to attach GPU host");
                Set(fixture.Window, "_gpuInkHost", host);

                // --- 1. Normal highlighter: stretch + rotate button -> Undo/Redo restores points, nib & GPU pixels ---
                var hl = new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(120, 160, 0.5f),
                        new StylusPoint(280, 160, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Yellow,
                        Width = 24,
                        Height = 12,
                        StylusTip = StylusTip.Rectangle,
                        IsHighlighter = true,
                        IgnorePressure = true
                    });
                fixture.Canvas.Strokes.Clear();
                tm.ClearStrokeHistory();
                fixture.Canvas.Strokes.Add(hl);
                host.FlushNow();

                Point origP0 = hl.StylusPoints[0].ToPoint();
                Point origP1 = hl.StylusPoints[1].ToPoint();
                var origNib = MeasureNib(hl);

                fixture.Canvas.Select(new StrokeCollection { hl });
                fixture.Window.UpdateCompositeSelectionOverlay();
                double baseW = selectionOverlay.CurrentFrameWidth;
                double baseH = selectionOverlay.CurrentFrameHeight;
                fixture.Window.PrepareCompositeTransformBaseline();
                Call(fixture.Window, "BeginCompositeSelectionPreview");
                fixture.Window.ResizeCompositeSelectionByCorner(
                    new Vector(baseW * 0.5, baseH * 0.5),
                    ImageResizeCorner.BottomRight,
                    lockAspect: true);
                Call(fixture.Window, "CommitCompositeTransformHistory");
                var scaledNib = MeasureNib(hl);
                Point scaledP1 = hl.StylusPoints[1].ToPoint();
                Check(scaledNib.EffectiveW > origNib.EffectiveW * 1.3 && scaledNib.EffectiveH > origNib.EffectiveH * 1.3,
                    $"Expected deferred lasso resize to scale highlighter nib, before={origNib}, after={scaledNib}");

                // Undo immediately (even while GPU selection preview is still held!)
                var undoScale = tm.Undo();
                Check(undoScale != null, "Expected undo entry for highlighter lasso resize");
                fixture.Window.ApplyHistoryToCanvas(undoScale);
                var afterUndoNib = MeasureNib(hl);
                Near(hl.StylusPoints[0].ToPoint(), origP0, "Undo did not restore normal highlighter start point", 0.1);
                Near(hl.StylusPoints[1].ToPoint(), origP1, "Undo did not restore normal highlighter end point", 0.1);
                Check(Math.Abs(afterUndoNib.EffectiveW - origNib.EffectiveW) < 0.5
                      && Math.Abs(afterUndoNib.EffectiveH - origNib.EffectiveH) < 0.5,
                    $"Undo did not restore normal highlighter nib size: expected {origNib}, got {afterUndoNib}");

                // Redo must re-apply both points and nib size
                var redoScale = tm.Redo();
                Check(redoScale != null, "Expected redo entry for highlighter lasso resize");
                fixture.Window.ApplyHistoryToCanvas(redoScale);
                var afterRedoNib = MeasureNib(hl);
                Near(hl.StylusPoints[1].ToPoint(), scaledP1, "Redo did not restore scaled highlighter end point", 0.1);
                Check(Math.Abs(afterRedoNib.EffectiveW - scaledNib.EffectiveW) < 0.5
                      && Math.Abs(afterRedoNib.EffectiveH - scaledNib.EffectiveH) < 0.5,
                    $"Redo did not restore scaled highlighter nib size: expected {scaledNib}, got {afterRedoNib}");

                // Rotate 45 button must rotate rectangular highlighter nib and undo/redo in ONE step
                fixture.Canvas.Select(new StrokeCollection { hl });
                Call(fixture.Window, "BtnStrokeSelectionRotate45_Click", fixture.Window, new RoutedEventArgs());
                var rot45Nib = MeasureNib(hl);
                Check(Math.Abs(rot45Nib.AngleDeg - 45.0) < 1.5,
                    $"Rotate45 button did not rotate highlighter nib: angle={rot45Nib.AngleDeg:F2}");
                var undoRot45 = tm.Undo();
                fixture.Window.ApplyHistoryToCanvas(undoRot45);
                var undoRot45Nib = MeasureNib(hl);
                Check(Math.Abs(undoRot45Nib.AngleDeg) < 1.5,
                    $"Undo of Rotate45 did not restore highlighter nib angle: angle={undoRot45Nib.AngleDeg:F2}");
                var redoRot45 = tm.Redo();
                fixture.Window.ApplyHistoryToCanvas(redoRot45);
                Check(Math.Abs(MeasureNib(hl).AngleDeg - 45.0) < 1.5,
                    "Redo of Rotate45 did not re-apply highlighter nib angle");

                // --- 2. Area-erased highlighter (FilledGlyphStroke): selection move/scale/rotate + GPU pixels + Undo/Redo ---
                var hlForClip = new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(120, 260, 0.5f),
                        new StylusPoint(320, 260, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Color.FromArgb(140, 255, 220, 0),
                        Width = 36,
                        Height = 36,
                        StylusTip = StylusTip.Rectangle,
                        IsHighlighter = true,
                        IgnorePressure = true
                    });
                fixture.Canvas.Strokes.Clear();
                tm.ClearStrokeHistory();
                fixture.Canvas.Strokes.Add(hlForClip);

                var eraseSamples = new List<EraserSample>
                {
                    new EraserSample(new Point(220, 260), 22, 22)
                };
                Call(fixture.Window, "CommitLiveGpuAreaEraseBatch",
                    new[] { (eraseSamples, true) });
                Call(fixture.Window, "CommitPendingGeometryEraseHistory");

                Check(fixture.Canvas.Strokes.Count == 1 && fixture.Canvas.Strokes[0] is FilledGlyphStroke,
                    $"Expected single clipped FilledGlyphStroke after center hole erase, got count={fixture.Canvas.Strokes.Count}");
                var clipped = (FilledGlyphStroke)fixture.Canvas.Strokes[0];
                Rect clippedOrigBounds = clipped.GetBounds();
                host.FlushNow();

                // Lasso move + scale on clipped FilledGlyphStroke -> Undo -> Redo
                fixture.Canvas.Select(new StrokeCollection { clipped });
                fixture.Window.UpdateCompositeSelectionOverlay();
                fixture.Window.PrepareCompositeTransformBaseline();
                Call(fixture.Window, "BeginCompositeSelectionPreview");
                fixture.Window.MoveCompositeSelection(new Vector(160, 90));
                Call(fixture.Window, "CommitCompositeTransformHistory");
                Rect clippedMovedBounds = clipped.GetBounds();
                Check(Math.Abs((clippedMovedBounds.Left - clippedOrigBounds.Left) - 160) < 1.5
                      && Math.Abs((clippedMovedBounds.Top - clippedOrigBounds.Top) - 90) < 1.5,
                    $"Clipped highlighter did not move before undo: orig={clippedOrigBounds}, moved={clippedMovedBounds}");

                var undoMove = tm.Undo();
                Check(undoMove != null, "Expected undo entry for clipped highlighter move");
                fixture.Window.ApplyHistoryToCanvas(undoMove);
                Rect clippedAfterUndoMove = clipped.GetBounds();
                Check(Math.Abs(clippedAfterUndoMove.Left - clippedOrigBounds.Left) < 1.0
                      && Math.Abs(clippedAfterUndoMove.Top - clippedOrigBounds.Top) < 1.0,
                    $"Undo did not move clipped highlighter FilledGlyphStroke geometry back! orig={clippedOrigBounds}, afterUndo={clippedAfterUndoMove}");

                // Verify GPU dry ink pixels actually moved back on Undo!
                int pxW = host.Engine.PixelWidth;
                int pxH = host.Engine.PixelHeight;
                byte[] undoPixels = host.ReadBackPixels();
                Check(HasInkAt(undoPixels, pxW, pxH, (int)Math.Round(clippedOrigBounds.Left + 20), (int)Math.Round(clippedOrigBounds.Top + 18)),
                    "GPU dry ink missing clipped highlighter at original position after Undo");
                Check(!HasInkAt(undoPixels, pxW, pxH, (int)Math.Round(clippedMovedBounds.Left + 20), (int)Math.Round(clippedMovedBounds.Top + 18)),
                    "GPU dry ink left stale clipped highlighter at moved position after Undo");

                var redoMove = tm.Redo();
                Check(redoMove != null, "Expected redo entry for clipped highlighter move");
                fixture.Window.ApplyHistoryToCanvas(redoMove);
                Rect clippedAfterRedoMove = clipped.GetBounds();
                Check(Math.Abs(clippedAfterRedoMove.Left - clippedMovedBounds.Left) < 1.0
                      && Math.Abs(clippedAfterRedoMove.Top - clippedMovedBounds.Top) < 1.0,
                    $"Redo did not restore clipped highlighter FilledGlyphStroke geometry! moved={clippedMovedBounds}, afterRedo={clippedAfterRedoMove}");
                byte[] redoPixels = host.ReadBackPixels();
                Check(HasInkAt(redoPixels, pxW, pxH, (int)Math.Round(clippedMovedBounds.Left + 20), (int)Math.Round(clippedMovedBounds.Top + 18)),
                    "GPU dry ink missing clipped highlighter at moved position after Redo");

                // Undo move AND undo area erase -> must restore original un-erased highlighter; then Redo erase!
                fixture.Window.ApplyHistoryToCanvas(tm.Undo());
                fixture.Window.ApplyHistoryToCanvas(tm.Undo());
                Check(fixture.Canvas.Strokes.Count == 1 && ReferenceEquals(fixture.Canvas.Strokes[0], hlForClip),
                    "Undoing area erase did not restore original un-erased highlighter stroke");
                fixture.Window.ApplyHistoryToCanvas(tm.Redo());
                Check(fixture.Canvas.Strokes.Count == 1 && ReferenceEquals(fixture.Canvas.Strokes[0], clipped),
                    "Redoing area erase did not restore clipped FilledGlyphStroke");

                // --- 3. Compact-affine chain (two consecutive wheel/canvas gestures) on FilledGlyphStroke -> Undo x2 -> Redo x2 ---
                fixture.Canvas.Select(new StrokeCollection());
                Rect preChainBounds = clipped.GetBounds();
                var m1 = Matrix.Identity;
                m1.Translate(50, -30);
                var m2 = Matrix.Identity;
                m2.ScaleAt(1.5, 1.5, preChainBounds.Left + 50, preChainBounds.Top - 30);

                Call(fixture.Window, "BeginCanvasGestureHistory", new StrokeCollection());
                clipped.Transform(m1, false);
                var beforeGeoms1 = Field<Dictionary<FilledGlyphStroke, Geometry>>(fixture.Window, "_canvasGestureGeometries");
                Call(fixture.Window, "CommitCompactAffineManipulationHistory",
                    new List<Stroke> { clipped }, m1, null, null, beforeGeoms1);
                Rect afterChain1Bounds = clipped.GetBounds();
                Check(Math.Abs((afterChain1Bounds.Left - preChainBounds.Left) - 50) < 1.0,
                    "Chain gesture 1 did not translate FilledGlyphStroke");

                Call(fixture.Window, "BeginCanvasGestureHistory", new StrokeCollection());
                clipped.Transform(m2, false);
                var beforeGeoms2 = Field<Dictionary<FilledGlyphStroke, Geometry>>(fixture.Window, "_canvasGestureGeometries");
                Call(fixture.Window, "CommitCompactAffineManipulationHistory",
                    new List<Stroke> { clipped }, m2, null, null, beforeGeoms2);
                Rect afterChain2Bounds = clipped.GetBounds();
                Check(afterChain2Bounds.Width > afterChain1Bounds.Width * 1.35,
                    $"Chain gesture 2 did not scale FilledGlyphStroke: before={afterChain1Bounds}, after={afterChain2Bounds}");

                // Snapshot verification (page switch / history replay) before undo
                var snapAtChain2 = new Ink_Canvas.UInk.UInkHistorySnapshot(tm.GetAppliedHistorySnapshot());
                var clonedAtChain2 = snapAtChain2.CloneLegacyStrokes();
                Check(clonedAtChain2.Count == 1 && clonedAtChain2[0] is FilledGlyphStroke snapGlyph2
                      && Math.Abs(snapGlyph2.GetBounds().Width - afterChain2Bounds.Width) < 1.5,
                    "UInkHistorySnapshot did not preserve chained FilledGlyphStroke geometry");

                // Undo chain step 2 -> back to step 1 bounds
                fixture.Window.ApplyHistoryToCanvas(tm.Undo());
                Rect afterUndoChain2 = clipped.GetBounds();
                Check(Math.Abs(afterUndoChain2.Width - afterChain1Bounds.Width) < 1.5
                      && Math.Abs(afterUndoChain2.Left - afterChain1Bounds.Left) < 1.5,
                    $"Undo of affine chain continuation did not restore FilledGlyphStroke geometry: expected={afterChain1Bounds}, got={afterUndoChain2}");

                // Undo chain step 1 -> back to exact pre-chain bounds
                fixture.Window.ApplyHistoryToCanvas(tm.Undo());
                Rect afterUndoChain1 = clipped.GetBounds();
                Check(Math.Abs(afterUndoChain1.Width - preChainBounds.Width) < 0.5
                      && Math.Abs(afterUndoChain1.Left - preChainBounds.Left) < 0.5
                      && Math.Abs(afterUndoChain1.Top - preChainBounds.Top) < 0.5,
                    $"Undo of affine chain root did not restore exact FilledGlyphStroke geometry: expected={preChainBounds}, got={afterUndoChain1}");

                // Redo chain step 1 & step 2 -> back to afterChain2Bounds
                fixture.Window.ApplyHistoryToCanvas(tm.Redo());
                Check(Math.Abs(clipped.GetBounds().Left - afterChain1Bounds.Left) < 1.0,
                    "Redo of affine chain root did not restore FilledGlyphStroke geometry");
                fixture.Window.ApplyHistoryToCanvas(tm.Redo());
                Check(Math.Abs(clipped.GetBounds().Width - afterChain2Bounds.Width) < 1.5,
                    "Redo of affine chain continuation did not restore FilledGlyphStroke geometry");
            }
            finally
            {
                host?.Dispose();
                GpuInkD3D11Engine.AllowSoftwareRasterizer = savedSoftware;
            }
        }

        private static void MouseWheelControlsSelectedInkInsteadOfCanvasWithLivePreviewAndUndo()
        {
            static (double EffectiveW, double EffectiveH, double AngleDeg) MeasureNib(Stroke s)
            {
                var da = s.DrawingAttributes;
                var tip = da.StylusTipTransform;
                double w = da.Width * Math.Sqrt(tip.M11 * tip.M11 + tip.M12 * tip.M12);
                double h = da.Height * Math.Sqrt(tip.M21 * tip.M21 + tip.M22 * tip.M22);
                double angle = Math.Atan2(tip.M12, tip.M11) * (180.0 / Math.PI);
                return (w, h, angle);
            }

            var settings = TranslationSettings();
            bool savedSoftware = GpuInkD3D11Engine.AllowSoftwareRasterizer;
            GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
            GpuInkCanvasHost host = null;
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Select, "select");
            Set(fixture.Window, "_currentMode", 1);
            var highlightLayer = new VisualCanvas { Visibility = Visibility.Collapsed };
            var selectionOverlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
            ((Grid)fixture.Window.Content).Children.Add(selectionOverlay);
            Set(fixture.Window, "SelectedInkHighlightLayer", highlightLayer);
            Set(fixture.Window, "ImageSelectionOverlay", selectionOverlay);
            var tm = Field<TimeMachine>(fixture.Window, "timeMachine");

            try
            {
                host = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(host != null && host.IsActive, "Selection wheel test failed to attach GPU host");
                Set(fixture.Window, "_gpuInkHost", host);

                var unselectedPen = new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(60, 60, 0.5f),
                        new StylusPoint(120, 60, 0.5f)
                    },
                    new DrawingAttributes { Color = Colors.Black, Width = 4, Height = 4 });
                var selectedHl = new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(220, 220, 0.5f),
                        new StylusPoint(360, 220, 0.5f)
                    },
                    new DrawingAttributes
                    {
                        Color = Colors.Yellow,
                        Width = 24,
                        Height = 10,
                        StylusTip = StylusTip.Rectangle,
                        IsHighlighter = true,
                        IgnorePressure = true
                    });

                fixture.Canvas.Strokes.Clear();
                tm.ClearStrokeHistory();
                fixture.Canvas.Strokes.Add(unselectedPen);
                fixture.Canvas.Strokes.Add(selectedHl);
                host.FlushNow();

                Point unselectedStart = unselectedPen.StylusPoints[0].ToPoint();
                Point selectedStart = selectedHl.StylusPoints[0].ToPoint();
                var origNib = MeasureNib(selectedHl);

                fixture.Canvas.Select(new StrokeCollection { selectedHl });
                fixture.Window.UpdateCompositeSelectionOverlay();
                fixture.Window.UpdateLayout();

                // Hit-testing over ImageSelectionOverlay must be recognized as a board wheel target.
                Point overlayCenter = new Point(
                    selectionOverlay.Margin.Left + selectionOverlay.Width * 0.5,
                    selectionOverlay.Margin.Top + selectionOverlay.Height * 0.5);
                Check((bool)Call(fixture.Window, "IsBoardCanvasPoint", overlayCenter),
                    "IsBoardCanvasPoint must include ImageSelectionOverlay so mouse wheel works inside the selection box");

                // 1. Plain wheel -> moves selected stroke vertically; unselected stroke stays fixed.
                double overlayTopBefore = selectionOverlay.Margin.Top;
                Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel", 120, false, false, false, overlayCenter),
                    "Plain wheel while ink is selected must be handled");
                Check(Math.Abs(selectionOverlay.Margin.Top - overlayTopBefore) > 10.0,
                    "Plain wheel while ink is selected must move the selection box vertically");

                // 2. Shift/Horizontal wheel -> moves selected stroke horizontally.
                double overlayLeftBefore = selectionOverlay.Margin.Left;
                Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel", 120, true, false, false, overlayCenter),
                    "Horizontal wheel while ink is selected must be handled");
                Check(Math.Abs(selectionOverlay.Margin.Left - overlayLeftBefore) > 10.0,
                    "Horizontal wheel while ink is selected must move the selection box horizontally");

                // 3. Ctrl+wheel -> scales selected stroke + highlighter nib (even if pointer is outside box).
                double overlayWidthBefore = selectionOverlay.CurrentFrameWidth;
                Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel", 240, false, true, false, new Point(900, 600)),
                    "Ctrl+wheel while ink is selected must be handled");
                Check(selectionOverlay.CurrentFrameWidth > overlayWidthBefore * 1.15,
                    "Ctrl+wheel while ink is selected must scale the selection box");

                // 4. Alt+wheel -> rotates selected stroke around its center.
                Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel", 360, false, false, true, new Point(900, 600)),
                    "Alt+wheel while ink is selected must be handled");
                Check(Math.Abs(selectionOverlay.CurrentAngle - 15.0) < 0.5,
                    $"Alt+wheel while ink is selected must rotate selection by 15deg, got {selectionOverlay.CurrentAngle:F2}");

                // Commit burst -> must apply transforms ONLY to selected stroke & record ONE undo step!
                int historyBefore = tm.HistoryCount;
                fixture.Window.CommitSelectionWheelGesture();
                Check(tm.HistoryCount == historyBefore + 1,
                    $"Selection wheel burst must commit exactly 1 undo step, delta={tm.HistoryCount - historyBefore}");
                Near(unselectedPen.StylusPoints[0].ToPoint(), unselectedStart,
                    "Selection mouse wheel must NOT move unselected canvas strokes", 0.01);
                Check(selectedHl.StylusPoints[0].ToPoint() != selectedStart,
                    "Selection mouse wheel did not transform the selected stroke");
                var afterWheelNib = MeasureNib(selectedHl);
                Check(afterWheelNib.EffectiveW > origNib.EffectiveW * 1.15
                      && Math.Abs(afterWheelNib.AngleDeg - 15.0) < 1.5,
                    $"Selection wheel did not scale/rotate highlighter nib: before={origNib}, after={afterWheelNib}");

                // Undo must restore selected stroke points and highlighter nib in ONE step.
                fixture.Window.ApplyHistoryToCanvas(tm.Undo());
                Near(selectedHl.StylusPoints[0].ToPoint(), selectedStart,
                    "Undo of selection wheel did not restore selected stroke position", 0.1);
                var undoneNib = MeasureNib(selectedHl);
                Check(Math.Abs(undoneNib.EffectiveW - origNib.EffectiveW) < 0.5
                      && Math.Abs(undoneNib.AngleDeg) < 1.5,
                    $"Undo of selection wheel did not restore highlighter nib: expected {origNib}, got {undoneNib}");

                // Precision touchpad delta while ink is selected must also transform only selected strokes.
                var tpDelta = Matrix.Identity;
                tpDelta.Translate(40, -25);
                Check(fixture.Window.TryHandleSelectionTouchpadDelta(tpDelta),
                    "Touchpad delta while ink is selected must target the selection");
                fixture.Window.CommitSelectionWheelGesture();
                Near(unselectedPen.StylusPoints[0].ToPoint(), unselectedStart,
                    "Selection touchpad delta must NOT move unselected strokes", 0.01);
                Near(selectedHl.StylusPoints[0].ToPoint(), new Point(selectedStart.X + 40, selectedStart.Y - 25),
                    "Selection touchpad delta did not translate selected stroke", 0.5);

                // After clearing selection, mouse wheel must return to controlling the whole canvas!
                fixture.Window.ClearAllSelection();
                Check((bool)Call(fixture.Window, "HandleBoardTouchpadWheel", 120, false, false, false, new Point(200, 200)),
                    "Wheel after clearing selection must still be handled by canvas");
                Call(fixture.Window, "EndBoardTouchpadGesture");
                Check(Math.Abs(unselectedPen.StylusPoints[0].Y - unselectedStart.Y) > 10.0,
                    "After clearing selection, mouse wheel must resume controlling the canvas");
            }
            finally
            {
                host?.Dispose();
                GpuInkD3D11Engine.AllowSoftwareRasterizer = savedSoftware;
            }
        }

        private static void RealtimeLaserPenRendersLiveNeonAndFadesHeadToTailByMenuSettings()
        {
            // 1. Pure arc-length trimming math for head-to-tail laser retraction
            var poly = new[]
            {
                new Point(0, 0),
                new Point(100, 0),
                new Point(100, 100)
            };
            var cum = InkFadeManager.ComputeCumulativeArcLengths(poly);
            Check(cum.Length == 3 && Math.Abs(cum[2] - 200.0) < 1e-6,
                $"Expected cumulative arc length 200, got {(cum.Length > 0 ? cum[^1] : -1)}");

            var atQuarter = InkFadeManager.BuildTrimmedPolylineFromDistance(poly, cum, 50.0);
            Check(atQuarter.Length == 3, $"Quarter trim should keep 3 vertices, got {atQuarter.Length}");
            Near(atQuarter[0], new Point(50, 0), "Quarter trim head mismatch", 0.01);
            Near(atQuarter[^1], new Point(100, 100), "Quarter trim tail must stay anchored", 0.01);

            var atThreeQuarters = InkFadeManager.BuildTrimmedPolylineFromDistance(poly, cum, 150.0);
            Check(atThreeQuarters.Length == 2, $"Three-quarter trim should keep 2 vertices, got {atThreeQuarters.Length}");
            Near(atThreeQuarters[0], new Point(100, 50), "Three-quarter trim head mismatch", 0.01);
            Near(atThreeQuarters[^1], new Point(100, 100), "Three-quarter trim tail must stay anchored", 0.01);

            var atEnd = InkFadeManager.BuildTrimmedPolylineFromDistance(poly, cum, 200.0);
            Check(atEnd.Length == 0, "Trimming at full length must return empty polyline");

            // 2. Fade duration obeys laser menu speed multiplier
            int durNormal = InkFadeManager.ComputeLaserFadeDurationMs(1200, 1.0, 2000);
            int durSlow = InkFadeManager.ComputeLaserFadeDurationMs(1200, 0.5, 2000);
            int durFast = InkFadeManager.ComputeLaserFadeDurationMs(1200, 2.0, 2000);
            Check(durSlow > durNormal && durNormal > durFast && durFast >= 120,
                $"Laser fade durations must scale inversely with speed multiplier: slow={durSlow}, normal={durNormal}, fast={durFast}");

            // 3. Live neon rendering, WinRT pen-type routing, seamless commit handoff, and head-to-tail completion
            var settings = TranslationSettings();
            settings.Canvas.EnableInkFade = true;
            settings.Canvas.InkFadeTime = 80;
            settings.Canvas.InkFadeSpeedMultiplier = 4.0;
            settings.Canvas.LaserPenWidth = 6;
            settings.Canvas.LaserPenAlpha = 128;

            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            var fadeManager = new InkFadeManager(fixture.Window)
            {
                IsEnabled = true,
                FadeTime = 80,
                FadeSpeedMultiplier = 4.0
            };
            Set(fixture.Window, "_inkFadeManager", fadeManager);

            // WinRT wet ink applies to writing pen (0) and highlighter (1), while laser pen (2) uses live 3-layer neon.
            Set(fixture.Window, "penType", 0);
            Check(fixture.Window.ShouldRunWinRTInkForCurrentTool(), "WinRT wet ink should apply to writing pen (penType=0)");
            Set(fixture.Window, "penType", 1);
            Check(fixture.Window.ShouldRunWinRTInkForCurrentTool(), "WinRT wet ink should apply to highlighter (penType=1)");
            Set(fixture.Window, "penType", 2);
            Check(!fixture.Window.ShouldRunWinRTInkForCurrentTool(), "Laser pen (penType=2) must bypass WinRT flat wet ink for live neon");
            Check(fixture.Window.ShouldUseManualLaserStrokeCollection(), "Laser pen must enable manual real-time stroke collection");

            // Host panel for InkFadeManager is inkCanvas.Parent
            var hostPanel = fixture.Canvas.Parent as Panel;
            Check(hostPanel != null, "Fixture inkCanvas must have a parent Panel");
            int baselineHostChildren = hostPanel.Children.Count;

            // Draw a live laser stroke via StrokeVisual
            const int laserTouchId = 777;
            var sv = (StrokeVisual)Call(fixture.Window, "GetStrokeVisual", laserTouchId);
            Check(sv.IsLaserStroke, "GetStrokeVisual must mark StrokeVisual.IsLaserStroke=true when laser pen is active");
            sv.Add(new StylusPoint(20, 40, 0.5f));
            sv.Add(new StylusPoint(120, 40, 0.5f));
            sv.Add(new StylusPoint(220, 80, 0.5f));
            sv.Redraw();

            Check(fadeManager.HasLiveLaserStroke(sv.Stroke), "Live neon laser visual must appear BEFORE pointer lift");
            Check(hostPanel.Children.Count == baselineHostChildren + 1,
                $"Expected 1 live laser Canvas attached immediately, got {hostPanel.Children.Count - baselineHostChildren}");
            var liveContainer = hostPanel.Children[hostPanel.Children.Count - 1] as System.Windows.Controls.Canvas;
            Check(liveContainer != null && liveContainer.Children.Count == 3,
                "Live laser visual must render 3 neon layers (glow, body, bright core)");

            // Commit via CommitManualTouchStroke: must reuse the exact same visual container without flickering or adding dry ink
            int strokesBeforeCommit = fixture.Canvas.Strokes.Count;
            Field<HashSet<int>>(fixture.Window, "_activeTouchStrokeIds").Add(laserTouchId);
            Call(fixture.Window, "CommitManualTouchStroke", laserTouchId);

            Check(fixture.Canvas.Strokes.Count == strokesBeforeCommit,
                "Laser stroke must NOT remain in inkCanvas.Strokes after commit");
            Check(fadeManager.LiveLaserStrokeCount == 0,
                "Committed live laser stroke must transfer ownership out of _liveLaserVisuals");
            Check(hostPanel.Children.Contains(liveContainer),
                "Commit handoff must reuse the existing live neon Canvas in place without flicker");

            // Wait for FadeTime (80ms) + head-to-tail animation (~250ms at 4x) to complete and clean up
            PumpFor(TimeSpan.FromMilliseconds(550));
            Check(!hostPanel.Children.Contains(liveContainer),
                "Head-to-tail laser animation must remove the neon Canvas once finished");
            Check(fadeManager.ActiveLaserProgressiveAnimationCount == 0,
                "Active progressive laser animations must clean up completely");

            // Verify canceled live laser strokes clean up cleanly
            const int canceledId = 778;
            var svCancel = (StrokeVisual)Call(fixture.Window, "GetStrokeVisual", canceledId);
            svCancel.Add(new StylusPoint(10, 10, 0.5f));
            svCancel.Add(new StylusPoint(60, 60, 0.5f));
            svCancel.Redraw();
            Check(fadeManager.HasLiveLaserStroke(svCancel.Stroke), "Second live laser stroke should attach");
            typeof(MainWindow).GetMethod("RemoveVisualCanvas", Members, null, new[] { typeof(int) }, null)
                !.Invoke(fixture.Window, new object[] { canceledId });
            Check(!fadeManager.HasLiveLaserStroke(svCancel.Stroke),
                "Canceling a live laser stroke must immediately detach its live neon visual");
            Check(hostPanel.Children.Count == baselineHostChildren,
                "No orphan laser visual may remain in host panel after cancellation");
        }

        private static void BoardAndVideoBoothToolbarPagesExposeComponentAdvancedAndRulesTabsAndApplyRuntimeSettings()
        {
            var previousBoothMode = BoardToolbarRegistry.RenderInBoothMode;
            try
            {
                // 1. Verify BOTH Whiteboard (IsVideoBoothScope=false) and Video Booth (IsVideoBoothScope=true) BoardToolbarPage
                foreach (bool videoBoothScope in new[] { false, true })
                {
                    var page = new Ink_Canvas.Windows.SettingsViews.Pages.BoardToolbarPage
                    {
                        IsVideoBoothScope = videoBoothScope
                    };
                    var hostWin = new Window
                    {
                        Width = 800,
                        Height = 600,
                        ShowInTaskbar = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000,
                        Content = page
                    };
                    hostWin.Show();
                    try
                    {
                        Pump();
                        var componentTab = (TabItem)page.FindName("ComponentSettingsTab");
                        var advancedTab = (TabItem)page.FindName("AdvancedSettingsTab");
                        var rulesTab = (TabItem)page.FindName("HideByRulesTab");
                        Check(componentTab != null && advancedTab != null && rulesTab != null,
                            $"BoardToolbarPage (booth={videoBoothScope}) must define ComponentSettingsTab, AdvancedSettingsTab, and HideByRulesTab");

                        // Initially unselected -> all 3 tabs collapsed
                        Check(page.SelectedEntry == null, $"Initially SelectedEntry must be null (booth={videoBoothScope})");
                        Check(componentTab.Visibility == Visibility.Collapsed
                              && advancedTab.Visibility == Visibility.Collapsed
                              && rulesTab.Visibility == Visibility.Collapsed,
                            $"All 3 tabs must be Collapsed before selecting a component (booth={videoBoothScope})");

                        // Simulate selecting a component inside a group's ListView (the exact bug that previously left SelectedEntry null!)
                        var entryNoCustom = new BoardToolbarComponentEntry { Id = videoBoothScope ? BoardToolbarRegistry.BoothCaptureItemId : "board.select" };
                        var entryWithCustom = new BoardToolbarComponentEntry { Id = "board.eraser" };
                        var group1 = new BoardToolbarGroupEntry { Id = "g1", Components = new List<BoardToolbarComponentEntry> { entryNoCustom } };
                        var group2 = new BoardToolbarGroupEntry { Id = "g2", Components = new List<BoardToolbarComponentEntry> { entryWithCustom } };
                        page.AreaGroups.Clear();
                        page.AreaGroups.Add(group1);
                        page.AreaGroups.Add(group2);

                        // Component WITH custom settings (board.eraser) must show all 3 tabs including 组件设置.
                        var lv2 = new ListView { ItemsSource = group2.Components, SelectedItem = entryWithCustom };
                        Call(page, "GroupChildList_SelectionChanged", lv2,
                            new SelectionChangedEventArgs(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,
                                Array.Empty<object>(), new object[] { entryWithCustom }));
                        Check(ReferenceEquals(page.SelectedEntry, entryWithCustom),
                            $"Selecting item with custom settings must set SelectedEntry (booth={videoBoothScope})");
                        Check(componentTab.Visibility == Visibility.Visible
                              && advancedTab.Visibility == Visibility.Visible
                              && rulesTab.Visibility == Visibility.Visible,
                            $"Selecting a component with custom settings must show 组件设置, 高级设置, 按规则隐藏 (booth={videoBoothScope})");
                        Check(page.FindName("TextBoxFixedWidth") == null && page.FindName("TextBoxMarginLeft") == null,
                            $"BoardToolbarPage ComponentSettingsTab must not contain raw layout textboxes (booth={videoBoothScope})");

                        // Select 组件设置 tab, then switch to a component WITHOUT custom settings -> 组件设置 must hide and switch to 高级设置!
                        var tabControl = (TabControl)page.FindName("SettingsTabControl");
                        tabControl.SelectedItem = componentTab;

                        var lv1 = new ListView { ItemsSource = group1.Components, SelectedItem = entryNoCustom };
                        Call(page, "GroupChildList_SelectionChanged", lv1,
                            new SelectionChangedEventArgs(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,
                                Array.Empty<object>(), new object[] { entryNoCustom }));

                        Check(ReferenceEquals(page.SelectedEntry, entryNoCustom),
                            $"Selecting item in GroupChildList must set SelectedEntry (booth={videoBoothScope})");
                        Check(componentTab.Visibility == Visibility.Collapsed
                              && advancedTab.Visibility == Visibility.Visible
                              && rulesTab.Visibility == Visibility.Visible,
                            $"Selecting a component without custom settings must HIDE 组件设置 and show 高级设置 & 按规则隐藏 (booth={videoBoothScope})");
                        Check(ReferenceEquals(tabControl.SelectedItem, advancedTab),
                            $"Switching from a custom-settings component to a plain component while on 组件设置 must fall back to 高级设置 (booth={videoBoothScope})");

                        // Verify ButtonAddLayoutGroup_Click adds a layout group (not a rule group),
                        // and ButtonAddRuleGroup_Click adds a rule group to SelectedEntry.HidingRuleset (not a layout group!).
                        int groupsBefore = page.AreaGroups.Count;
                        Call(page, "ButtonAddLayoutGroup_Click", page, new RoutedEventArgs());
                        Check(page.AreaGroups.Count == groupsBefore + 1,
                            $"ButtonAddLayoutGroup_Click must add a layout group to AreaGroups (booth={videoBoothScope})");

                        Call(page, "ButtonAddRuleGroup_Click", page, new RoutedEventArgs());
                        Check(page.AreaGroups.Count == groupsBefore + 1,
                            $"ButtonAddRuleGroup_Click must NOT mutate AreaGroups (booth={videoBoothScope})");
                        Check(entryNoCustom.HidingRuleset != null && entryNoCustom.HidingRuleset.Groups.Count == 1,
                            $"ButtonAddRuleGroup_Click must add a rule group to SelectedEntry.HidingRuleset (booth={videoBoothScope})");

                        // Verify Advanced Settings controls persist to SelectedEntry
                        var separateCard = (Ink_Canvas.Controls.LabeledSettingsCard)page.FindName("CardShowSeparateBorder");
                        var redIconCb = (CheckBox)page.FindName("CheckBoxRedStyleIcon");
                        var redTextCb = (CheckBox)page.FindName("CheckBoxRedStyleText");
                        Check(separateCard != null && redIconCb != null && redTextCb != null,
                            $"Advanced settings controls must exist on BoardToolbarPage (booth={videoBoothScope})");

                        separateCard.IsOn = true;
                        Call(page, "CardShowSeparateBorder_Toggled", separateCard, new RoutedEventArgs());
                        redIconCb.IsChecked = true;
                        Call(page, "CheckBoxRedStyleIcon_Changed", redIconCb, new RoutedEventArgs());
                        redTextCb.IsChecked = true;
                        Call(page, "CheckBoxRedStyleText_Changed", redTextCb, new RoutedEventArgs());

                        Check(entryNoCustom.ShowSeparateBorder, $"ShowSeparateBorder must persist to entry (booth={videoBoothScope})");
                        Check(entryNoCustom.GetSettingBool(Ink_Canvas.Controls.Toolbar.FloatingToolbar.ComponentSettingKeys.RedStyleIcon),
                            $"RedStyleIcon must persist to entry (booth={videoBoothScope})");
                        Check(entryNoCustom.GetSettingBool(Ink_Canvas.Controls.Toolbar.FloatingToolbar.ComponentSettingKeys.RedStyleText),
                            $"RedStyleText must persist to entry (booth={videoBoothScope})");
                    }
                    finally
                    {
                        hostWin.Close();
                    }
                }

                // 2. Runtime verification: ShowSeparateBorder splits group pills, RedStyle/FontSize/Margin/FixedSize apply,
                // and HidingRuleset (including hasInk) dynamically toggles visibility!
                var settings = TranslationSettings();
                using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
                var leftPanel = new StackPanel { Orientation = Orientation.Horizontal };
                var centerPanel = new StackPanel { Orientation = Orientation.Horizontal };
                var rightPanel = new StackPanel { Orientation = Orientation.Horizontal };

                var styledPen = new BoardToolbarComponentEntry
                {
                    Id = "board.pen",
                    ShowSeparateBorder = true,
                    Settings = new Dictionary<string, object>
                    {
                        ["fixedWidth"] = 74.0,
                        ["fixedHeight"] = 56.0,
                        ["fontSize"] = 14.0,
                        ["opacity"] = 0.85,
                        ["marginLeft"] = 4.0,
                        ["marginRight"] = 6.0,
                        [Ink_Canvas.Controls.Toolbar.FloatingToolbar.ComponentSettingKeys.RedStyleIcon] = true,
                        [Ink_Canvas.Controls.Toolbar.FloatingToolbar.ComponentSettingKeys.RedStyleText] = true
                    }
                };
                var clearWithRule = new BoardToolbarComponentEntry
                {
                    Id = "board.clear",
                    HidingRuleset = new Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRuleset
                    {
                        Mode = Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarLogicalMode.Or,
                        Groups = new List<Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRuleGroup>
                        {
                            new()
                            {
                                Rules = new List<Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRule>
                                {
                                    new() { ConditionId = "hasInk", IsReversed = true }
                                }
                            }
                        }
                    }
                };
                var testLayout = new BoardToolbarLayoutSettings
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
                                    Id = "tools",
                                    Components = new List<BoardToolbarComponentEntry>
                                    {
                                        new() { Id = "board.select" },
                                        styledPen,
                                        clearWithRule
                                    }
                                }
                            }
                        }
                    }
                };

                fixture.Canvas.Strokes.Clear();
                BoardToolbarRegistry.RebuildToolbar(fixture.Window, leftPanel, centerPanel, rightPanel, testLayout, boothMode: false);

                // 3-item group with middle item ShowSeparateBorder=true must split into 3 separate Border pills!
                Check(centerPanel.Children.Count == 3,
                    $"Middle ShowSeparateBorder must split group into 3 pills, got {centerPanel.Children.Count}");

                var penView = ((IBoardToolbarHost)fixture.Window).FindView("board.pen") as BoardToolbarButton;
                var clearView = ((IBoardToolbarHost)fixture.Window).FindView("board.clear") as BoardToolbarButton;
                Check(penView != null && clearView != null, "Built board.pen and board.clear views must be registered");
                Check(penView.Position == ButtonPosition.Single, "Separate-border component must receive ButtonPosition.Single");
                Check(Math.Abs(penView.ButtonBorderControl.Width - 74.0) < 0.1 && Math.Abs(penView.ButtonBorderControl.Height - 56.0) < 0.1,
                    $"FixedWidth/FixedHeight must apply to ButtonBorderControl, got {penView.ButtonBorderControl.Width}x{penView.ButtonBorderControl.Height}");
                Check(Math.Abs(penView.LabelTextBlockControl.FontSize - 14.0) < 0.1,
                    $"FontSize must apply to LabelTextBlockControl, got {penView.LabelTextBlockControl.FontSize}");
                Check(Math.Abs(penView.Margin.Left - 4.0) < 0.1 && Math.Abs(penView.Margin.Right - 6.0) < 0.1,
                    $"Margin settings must apply to BoardToolbarButton, got {penView.Margin}");
                Check(Math.Abs(penView.Opacity - 0.85) < 0.01, $"Opacity must apply, got {penView.Opacity}");
                Check(BoardToolbarRegistry.GetUseRedStyleIcon(penView) && BoardToolbarRegistry.GetUseRedStyleText(penView),
                    "RedStyleIcon and RedStyleText flags must be set on BoardToolbarButton");

                // Tool switch reset must preserve red style!
                var redBrush = BoardToolbarRegistry.ResolveRedStyleBrush(penView);
                Call(fixture.Window, "HideSubPanels", "cursor", false, false);
                Check(Equals(penView.IconGeometryDrawing.Brush, redBrush) && Equals(penView.Foreground, redBrush),
                    "HideSubPanels tool reset must preserve RedStyleIcon & RedStyleText on BoardToolbarButton");

                // HidingRuleset with !hasInk: hidden while canvas is empty, visible once ink is added!
                Check(clearView.Visibility == Visibility.Collapsed,
                    "board.clear with !hasInk hiding rule must be Collapsed when canvas has no ink");
                fixture.Canvas.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(10, 10), new StylusPoint(30, 30) }));
                BoardToolbarRegistry.UpdateRuleVisibility(fixture.Window, new FrameworkElement[] { clearView });
                Check(clearView.Visibility == Visibility.Visible,
                    "board.clear with !hasInk hiding rule must become Visible once canvas has ink");
            }
            finally
            {
                BoardToolbarRegistry.RenderInBoothMode = previousBoothMode;
            }
        }

        private static bool IsHwndAbove(IntPtr upper, IntPtr lower)
        {
            const uint GW_HWNDPREV = 3;
            IntPtr current = lower;
            for (int i = 0; i < 4096; i++)
            {
                current = GetWindow(current, GW_HWNDPREV);
                if (current == IntPtr.Zero) return false;
                if (current == upper) return true;
            }
            return false;
        }

        private static void AreaEraserKeepsOpenPopupMenusAboveScreenChromeAndPassesThroughHitTest()
        {
            var settings = TranslationSettings();
            settings.Advanced.IsAlwaysOnTop = true;
            using var fixture = new Fixture(settings, InkCanvasEditingMode.EraseByPoint, "eraser");

            fixture.Window.Topmost = true;
            // Place MainWindow on-screen (fully transparent) so WPF does not clamp the Popup
            // outside ScreenChromeWindow's (-10000, -10000) offscreen bounds.
            fixture.Window.Opacity = 0;
            fixture.Window.Left = 60;
            fixture.Window.Top = 60;
            Set(fixture.Window, "_floatingToolbarWindow", null);
            Set(fixture.Window, "FloatingbarUIForInkReplay", new Grid { Visibility = Visibility.Visible });
            fixture.Window.EnsureScreenChromeWindow();
            fixture.Window.EnsureFloatingToolbarWindow();
            fixture.Window.ShowScreenChromeWindow();
            fixture.Window.ShowFloatingToolbarWindow();
            Call(fixture.Window, "SyncScreenChromeWindowGeometry");
            PumpFor(TimeSpan.FromMilliseconds(60));

            var screenChrome = fixture.Window.ScreenChromeWindowInstance;
            var cursorWin = fixture.Window.DrawingCursorWindowInstance;
            var toolbarWin = fixture.Window.FloatingToolbarWindowInstance;
            Check(screenChrome != null && cursorWin != null && toolbarWin != null,
                "Chrome, cursor overlay, and floating toolbar windows must be created");

            var popupManager = new PopupManagerHelper
            {
                ShouldBeTopmost = () => true,
                GetHighestChromeHwnd = () => fixture.Window.GetHighestVisibleChromeWindowHwnd()
            };
            Set(fixture.Window, "_popupManager", popupManager);
            popupManager.Initialize(fixture.Window);

            var popupBorder = new Border
            {
                Width = 180,
                Height = 140,
                Background = Brushes.White
            };
            var popup = new System.Windows.Controls.Primitives.Popup
            {
                PlacementTarget = fixture.Window,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
                HorizontalOffset = 220,
                VerticalOffset = 180,
                StaysOpen = true,
                Child = popupBorder
            };
            popupManager.RegisterPopup(popup);

            try
            {
                var eraserOverlay = new System.Windows.Controls.Canvas
                {
                    Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                    Visibility = Visibility.Visible,
                    IsHitTestVisible = true
                };
                screenChrome.SelectionChromeHost.Children.Add(eraserOverlay);
                Set(fixture.Window, "EraserOverlayCanvas", eraserOverlay);
                Set(fixture.Window, "eraserOverlayCanvas", eraserOverlay);
                screenChrome.UpdateLayout();

                fixture.Window.EnableEraserOverlay();
                popup.IsOpen = true;
                popupManager.BringToFront(popup);
                PumpFor(TimeSpan.FromMilliseconds(80));

                // Re-run chrome stack & eraser overlay sync (the exact sequence that used to slam ScreenChromeWindow above the open Popup).
                Call(fixture.Window, "SyncScreenChromeWindowGeometry");
                fixture.Window.EnsureChromeWindowZOrderStack();
                fixture.Window.EnableEraserOverlay();
                PumpFor(TimeSpan.FromMilliseconds(60));

                var popupSource = PresentationSource.FromVisual(popupBorder) as System.Windows.Interop.HwndSource;
                IntPtr popupHwnd = popupSource?.Handle ?? IntPtr.Zero;
                IntPtr chromeHwnd = new System.Windows.Interop.WindowInteropHelper(screenChrome).Handle;
                IntPtr toolbarHwnd = new System.Windows.Interop.WindowInteropHelper(toolbarWin).Handle;
                Check(popupHwnd != IntPtr.Zero && chromeHwnd != IntPtr.Zero && toolbarHwnd != IntPtr.Zero,
                    "Popup, ScreenChromeWindow, and FloatingToolbarWindow must all have valid HWNDs");
                Check(IsHwndAbove(popupHwnd, chromeHwnd),
                    "Open menu Popup must remain strictly ABOVE ScreenChromeWindow during Area Eraser mode");
                Check(IsHwndAbove(popupHwnd, toolbarHwnd),
                    "Open menu Popup must remain strictly ABOVE FloatingToolbarWindow during Area Eraser mode");

                Check(GetWindowRect(popupHwnd, out NativeRect popupRect), "Must obtain Popup screen rect");
                var popupCenterPx = new Point(
                    (popupRect.Left + popupRect.Right) / 2.0,
                    (popupRect.Top + popupRect.Bottom) / 2.0);
                Check(screenChrome.ShouldPassThroughNcHitTest(popupCenterPx),
                    "ScreenChromeWindow must return HTTRANSPARENT over open Popup menu even while EraserOverlayCanvas is active");

                // Empty canvas point well outside the popup and toolbar must still hit EraserOverlayCanvas (not pass through).
                Point emptyCanvasPx = screenChrome.PointToScreen(new Point(40, 40));
                Check(!screenChrome.ShouldPassThroughNcHitTest(emptyCanvasPx),
                    "ScreenChromeWindow must keep intercepting open canvas area for EraserOverlayCanvas outside open popups");

                // Closing the popup restores normal erasing over that screen region immediately.
                popup.IsOpen = false;
                PumpFor(TimeSpan.FromMilliseconds(40));
                Check(!screenChrome.ShouldPassThroughNcHitTest(popupCenterPx),
                    "Once Popup closes, EraserOverlayCanvas must resume receiving hits over that region");
            }
            finally
            {
                popup.IsOpen = false;
                popupManager.Dispose();
                try { toolbarWin?.Close(); } catch { }
                try { cursorWin?.Close(); } catch { }
                try { screenChrome?.Close(); } catch { }
                try { fixture.Window.LeftSidePanelChromeWindowInstance?.Close(); } catch { }
                try { fixture.Window.RightSidePanelChromeWindowInstance?.Close(); } catch { }
            }
        }

        private static void TouchEraserToGeometryClearsOverlayAndGestureContactsAndCancelsFalseLongPress()
        {
            var settings = TranslationSettings();
            settings.Canvas.ShapeButtonClickEntersShapeMode = true;
            using var fixture = new Fixture(settings, InkCanvasEditingMode.EraseByPoint, "eraser");

            var eraserOverlay = new System.Windows.Controls.Canvas
            {
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                Visibility = Visibility.Visible,
                IsHitTestVisible = true
            };
            Set(fixture.Window, "EraserOverlayCanvas", eraserOverlay);
            Set(fixture.Window, "eraserOverlayCanvas", eraserOverlay);
            Set(fixture.Window, "GridInkCanvasSelectionCover", new Grid { Visibility = Visibility.Collapsed });
            Set(fixture.Window, "_currentMode", 0);
            Set(fixture.Window, "_pluginWhiteboardStateStore", new Ink_Canvas.Plugins.PluginWhiteboardStateStore());

            var shapeContent = new ShapeDrawPopupContent();
            Set(fixture.Window, "ShapeDrawPopupContent", shapeContent);
            var shapePopup = MakePopup();
            shapePopup.Child = shapeContent;
            Set(fixture.Window, "BorderDrawShape", shapePopup);
            var boardShapePopup = MakePopup();
            Set(fixture.Window, "BoardBorderDrawShape", boardShapePopup);

            // 1. Simulate a touch contact registered in _canvasGestureContacts by EraserOverlay_TouchDown,
            // then lost capture / disabled overlay -> leaked contact must be cleaned up.
            var gestureContacts = Field<Dictionary<int, TouchDevice>>(fixture.Window, "_canvasGestureContacts");
            var leakedTouch = new Contact(901, fixture.Canvas, new Point(120, 120));
            gestureContacts[leakedTouch.Id] = leakedTouch;
            fixture.Window.ReleaseCanvasGestureContactFromOverlay(leakedTouch.Id);
            Check(gestureContacts.Count == 0,
                "ReleaseCanvasGestureContactFromOverlay must clean up non-owned touch contact from _canvasGestureContacts");

            // 2. BeginPendingShapeMenuMode from Area Eraser must disable EraserOverlayCanvas & clear leaked gesture contacts.
            fixture.Window.EnableEraserOverlay();
            gestureContacts[leakedTouch.Id] = leakedTouch;
            Check(eraserOverlay.Visibility == Visibility.Visible && eraserOverlay.IsHitTestVisible,
                "EraserOverlayCanvas must be active before switching to geometry");
            Call(fixture.Window, "BeginPendingShapeMenuMode");
            Check(eraserOverlay.Visibility == Visibility.Collapsed && !eraserOverlay.IsHitTestVisible,
                "BeginPendingShapeMenuMode must collapse and disable EraserOverlayCanvas");
            Check(gestureContacts.Count == 0,
                "BeginPendingShapeMenuMode must clear any non-owned leaked gesture contacts");

            // 3. ActivateShapeDrawingMode in pinned mode must clear stale isWaitUntilNextTouchDown and allow immediate touch drawing.
            fixture.Window.EnableEraserOverlay();
            Set(fixture.Window, "isWaitUntilNextTouchDown", true);
            Set(fixture.Window, "isFirstTouchCuboid", false);
            Set(fixture.Window, "drawMultiStepShapeCurrentStep", 1);
            Call(fixture.Window, "ActivateShapeDrawingMode", 1, true);
            Check(eraserOverlay.Visibility == Visibility.Collapsed && !eraserOverlay.IsHitTestVisible,
                "ActivateShapeDrawingMode must disable EraserOverlayCanvas");
            Check(!Field<bool>(fixture.Window, "isWaitUntilNextTouchDown"),
                "ActivateShapeDrawingMode must reset stale isWaitUntilNextTouchDown");
            Check(Field<bool>(fixture.Window, "isFirstTouchCuboid")
                  && Field<int>(fixture.Window, "drawMultiStepShapeCurrentStep") == 0,
                "ActivateShapeDrawingMode must reset multi-step shape state");

            // 4. In pinned shape mode (isLongPressSelected=true), even if isWaitUntilNextTouchDown became true,
            // a new single-finger touch must recover and draw a line stroke instead of getting permanently stuck.
            fixture.Canvas.Strokes.Clear();
            Set(fixture.Window, "isWaitUntilNextTouchDown", true);
            var shapeTouch = new Contact(902, fixture.Canvas, new Point(100, 100));
            shapeTouch.Down();
            Check(!Field<bool>(fixture.Window, "isWaitUntilNextTouchDown"),
                "New single-finger touch in pinned shape mode must reset isWaitUntilNextTouchDown");
            shapeTouch.Move(new Point(260, 180));
            shapeTouch.Up(new Point(260, 180));
            Check(fixture.Canvas.Strokes.Count >= 1,
                $"Pinned shape touch drawing must produce a stroke, got count={fixture.Canvas.Strokes.Count}");

            // 5. Image_MouseDown followed by ButtonPressCanceled must cancel the 500ms long-press timer
            // so canceled taps never hijack tool mode into pinned shape drawing.
            Call(fixture.Window, "BtnPen_Click", fixture.Window, new RoutedEventArgs());
            Check(Field<int>(fixture.Window, "drawingShapeMode") == 0, "Should be back in pen mode before testing cancel");
            shapePopup.IsOpen = true;
            try
            {
                var lineBtn = shapeContent.DrawLineBtn;
                var mouseDownArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseDownEvent,
                    Source = lineBtn
                };
                Call(fixture.Window, "Image_MouseDown", lineBtn, mouseDownArgs);
                Call(fixture.Window, "Image_MousePressCanceled", lineBtn, EventArgs.Empty);
                PumpFor(TimeSpan.FromMilliseconds(600));
                Check(Field<int>(fixture.Window, "drawingShapeMode") == 0
                      && !Field<bool>(fixture.Window, "isLongPressSelected"),
                    "Canceling a GeometryButton press must prevent 500ms Image_MouseDown from hijacking into pinned shape mode");
            }
            finally
            {
                shapePopup.IsOpen = false;
            }
        }

        private static void LongPressShapeMenuCloseWhileFingerHeldDoesNotDrawPhantomShapeOrCorruptMultiStep()
        {
            var settings = TranslationSettings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.EraseByPoint, "eraser");
            Set(fixture.Window, "_currentMode", 0);
            Set(fixture.Window, "GridInkCanvasSelectionCover", new Grid { Visibility = Visibility.Collapsed });
            Set(fixture.Window, "_pluginWhiteboardStateStore", new Ink_Canvas.Plugins.PluginWhiteboardStateStore());

            var eraserOverlay = new System.Windows.Controls.Canvas
            {
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                Visibility = Visibility.Visible,
                IsHitTestVisible = true
            };
            Set(fixture.Window, "EraserOverlayCanvas", eraserOverlay);
            Set(fixture.Window, "eraserOverlayCanvas", eraserOverlay);

            // 1. Long-press activates Dashed Line (mode 8, pinned=true) and closes the menu while the user's
            // finger is STILL held down (so InkCanvas_PreviewTouchDown never ran for this finger, and iniP is (0,0)).
            fixture.Canvas.Strokes.Clear();
            Set(fixture.Window, "iniP", new Point(0, 0));
            Call(fixture.Window, "ActivateShapeDrawingMode", 8, true);

            // Simulate the still-held menu finger (id=950) moving over inkCanvas without having triggered TouchDown on inkCanvas.
            var heldMenuFinger = new Contact(950, fixture.Canvas, new Point(420, 320));
            var fakeMoveArgs = new TouchEventArgs(heldMenuFinger, 100)
            {
                RoutedEvent = UIElement.TouchMoveEvent,
                Source = fixture.Canvas
            };
            Call(fixture.Window, "inkCanvas_TouchMove", fixture.Canvas, fakeMoveArgs);
            Check(fixture.Canvas.Strokes.Count == 0,
                $"Moving an untracked finger held down from the closed shape menu must NOT draw phantom strokes from stale iniP, got {fixture.Canvas.Strokes.Count}");

            // Lifting that untracked held finger must NOT commit strokes or alter shape mode.
            var fakeUpArgs = new TouchEventArgs(heldMenuFinger, 120)
            {
                RoutedEvent = UIElement.PreviewTouchUpEvent,
                Source = fixture.Canvas
            };
            Call(fixture.Window, "InkCanvas_PreviewTouchUp", fixture.Canvas, fakeUpArgs);
            Check(fixture.Canvas.Strokes.Count == 0 && Field<int>(fixture.Window, "drawingShapeMode") == 8,
                "Lifting the untracked held menu finger must not commit strokes or leave pinned shape mode");

            // 2. While finger #1 (id=950) is still resting untracked, a fresh finger #2 (id=951) draws normally
            // and finger #1's moves/lift must NOT hijack or prematurely finish finger #2's shape.
            var activeFinger = new Contact(951, fixture.Canvas, new Point(120, 120));
            activeFinger.Down();
            activeFinger.Move(new Point(280, 180));
            int strokesDuringDrag = fixture.Canvas.Strokes.Count;
            Check(strokesDuringDrag > 0, "Fresh finger #2 must draw dashed line normally");

            // Untracked finger #1 moves and lifts while finger #2 is still dragging.
            heldMenuFinger.Position = new Point(550, 380);
            Call(fixture.Window, "inkCanvas_TouchMove", fixture.Canvas, fakeMoveArgs);
            Call(fixture.Window, "InkCanvas_PreviewTouchUp", fixture.Canvas, fakeUpArgs);
            Check(Field<bool>(fixture.Window, "isTouchDown"),
                "Untracked finger #1 lift must NOT cancel active finger #2's shape drag");
            activeFinger.Up(new Point(280, 180));
            Check(!Field<bool>(fixture.Window, "isTouchDown") && fixture.Canvas.Strokes.Count > 0,
                "Finger #2 lift must finish cleanly and keep the drawn dashed line");

            // 3. Multi-step Cuboid (mode 9, pinned=true): untracked TouchUp or untracked MouseUp after menu close
            // must NOT advance isFirstTouchCuboid from true -> false before the user draws Step 1!
            fixture.Canvas.Strokes.Clear();
            Call(fixture.Window, "ActivateShapeDrawingMode", 9, true);
            Check(Field<bool>(fixture.Window, "isFirstTouchCuboid"), "Cuboid must start at Step 1");

            Call(fixture.Window, "inkCanvas_TouchMove", fixture.Canvas, fakeMoveArgs);
            Call(fixture.Window, "InkCanvas_PreviewTouchUp", fixture.Canvas, fakeUpArgs);
            var strayMouseUp = new MouseButtonEventArgs(Mouse.PrimaryDevice, 200, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseUpEvent,
                Source = fixture.Canvas
            };
            Call(fixture.Window, "inkCanvas_MouseUp", fixture.Canvas, strayMouseUp);
            Check(Field<bool>(fixture.Window, "isFirstTouchCuboid") && fixture.Canvas.Strokes.Count == 0,
                "Untracked TouchUp/MouseUp after menu close must NOT advance Cuboid to Step 2 or add phantom strokes");

            // Now a real Step 1 touch draw advances isFirstTouchCuboid -> false, and Step 2 completes the cuboid cleanly.
            var step1 = new Contact(952, fixture.Canvas, new Point(100, 100));
            step1.Down();
            step1.Move(new Point(220, 200));
            step1.Up(new Point(220, 200));
            Check(!Field<bool>(fixture.Window, "isFirstTouchCuboid"),
                "Real Step 1 touch draw must advance Cuboid to Step 2");

            var step2 = new Contact(953, fixture.Canvas, new Point(220, 200));
            step2.Down();
            step2.Move(new Point(260, 150));
            step2.Up(new Point(260, 150));
            Check(Field<bool>(fixture.Window, "isFirstTouchCuboid") && fixture.Canvas.Strokes.Count >= 4,
                $"Real Step 2 touch draw must complete Cuboid and reset for next pinned draw, got strokes={fixture.Canvas.Strokes.Count}");
        }

        private static void GeometryAutoSelectOptionSelectsDrawnShape()
        {
            var settings = TranslationSettings();
            settings.Canvas.AutoSelectDrawnShape = false;
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            Set(fixture.Window, "_currentMode", 0);
            Set(fixture.Window, "_pluginWhiteboardStateStore", new Ink_Canvas.Plugins.PluginWhiteboardStateStore());

            var popup = new ShapeDrawPopupContent();
            Check(popup.AutoSelectDrawnShapeToggle != null,
                "Shape popup must expose the auto-select toggle");
            Check(!popup.AutoSelectDrawnShapeToggle.IsOn,
                "Auto-select toggle must default to off");

            int nextTouchId = 10000;
            void DrawShape(int mode, bool pinned, Point start, Point end)
            {
                Call(fixture.Window, "ActivateShapeDrawingMode", mode, pinned);
                var contact = new Contact(++nextTouchId, fixture.Canvas, start);
                contact.Down();
                contact.Move(end);
                contact.Up(end);
                Pump();
            }

            DrawShape(3, true, new Point(100, 100), new Point(220, 180));
            Check(fixture.Canvas.Strokes.Count > 1,
                "Default-off geometry draw must add a shape");
            Check(fixture.Canvas.GetSelectedStrokes().Count == 0,
                "Default-off geometry draw must not select the completed shape");

            settings.Canvas.AutoSelectDrawnShape = true;
            var beforeSingle = new HashSet<Stroke>(fixture.Canvas.Strokes);
            DrawShape(3, true, new Point(280, 100), new Point(400, 180));
            var addedSingle = fixture.Canvas.Strokes.Where(stroke => !beforeSingle.Contains(stroke)).ToList();
            var selectedSingle = fixture.Canvas.GetSelectedStrokes();
            Check(addedSingle.Count > 0,
                "Auto-select geometry draw must add a shape");
            Check(selectedSingle.Count == addedSingle.Count
                  && addedSingle.All(selectedSingle.Contains)
                  && beforeSingle.All(stroke => !selectedSingle.Contains(stroke)),
                $"Auto-select must select exactly the newly drawn shape, selected={selectedSingle.Count}, added={addedSingle.Count}");

            var beforeDashed = new HashSet<Stroke>(fixture.Canvas.Strokes);
            DrawShape(8, true, new Point(100, 240), new Point(380, 240));
            var addedDashed = fixture.Canvas.Strokes.Where(stroke => !beforeDashed.Contains(stroke)).ToList();
            var selectedDashed = fixture.Canvas.GetSelectedStrokes();
            Check(addedDashed.Count > 1,
                "Dashed line must be composed of multiple strokes");
            Check(selectedDashed.Count == addedDashed.Count
                  && addedDashed.All(selectedDashed.Contains)
                  && beforeDashed.All(stroke => !selectedDashed.Contains(stroke)),
                $"Auto-select must include every stroke of a multi-stroke shape, selected={selectedDashed.Count}, added={addedDashed.Count}");

            var beforeTransient = new HashSet<Stroke>(fixture.Canvas.Strokes);
            DrawShape(3, false, new Point(460, 240), new Point(580, 320));
            var addedTransient = fixture.Canvas.Strokes.Where(stroke => !beforeTransient.Contains(stroke)).ToList();
            var selectedTransient = fixture.Canvas.GetSelectedStrokes();
            Check(Field<int>(fixture.Window, "drawingShapeMode") == 0,
                "Transient geometry tool must exit shape mode after drawing");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Select
                  && string.Equals(Field<string>(fixture.Window, "_currentToolMode"), "select",
                      StringComparison.OrdinalIgnoreCase),
                $"Auto-selected transient geometry shape must enter selection editing mode (mode={fixture.Canvas.EditingMode}, tool={Field<string>(fixture.Window, "_currentToolMode")}, selected={selectedTransient.Count}, added={addedTransient.Count})");
            Check(selectedTransient.Count == addedTransient.Count
                  && addedTransient.All(selectedTransient.Contains),
                $"Restoring the previous tool must not clear auto-selection, selected={selectedTransient.Count}, added={addedTransient.Count}");
        }

        private static void LongPressShapeMenuKeepsPopupAliveUntilTouchLiftAndDrawsOnFirstTap()
        {
            var settings = TranslationSettings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            fixture.Window.Left = 60;
            fixture.Window.Top = 60;
            fixture.Window.Opacity = 0;
            Pump();

            Set(fixture.Window, "_currentMode", 0);
            Set(fixture.Window, "GridInkCanvasSelectionCover", new Grid { Visibility = Visibility.Collapsed });
            Set(fixture.Window, "_pluginWhiteboardStateStore", new Ink_Canvas.Plugins.PluginWhiteboardStateStore());

            var shapeContent = new ShapeDrawPopupContent();
            var boardShapeContent = new ShapeDrawPopupContent();
            Set(fixture.Window, "ShapeDrawPopupContent", shapeContent);
            Set(fixture.Window, "BoardShapeDrawPopupContent", boardShapeContent);

            var shapePopup = new System.Windows.Controls.Primitives.Popup
            {
                AllowsTransparency = true,
                StaysOpen = true,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
                PlacementTarget = fixture.Window,
                HorizontalOffset = 40,
                VerticalOffset = 40,
                Child = shapeContent
            };
            var boardShapePopup = new System.Windows.Controls.Primitives.Popup
            {
                AllowsTransparency = true,
                StaysOpen = true,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
                PlacementTarget = fixture.Window,
                Child = boardShapeContent
            };
            Set(fixture.Window, "BorderDrawShape", shapePopup);
            Set(fixture.Window, "BoardBorderDrawShape", boardShapePopup);
            shapePopup.Closed += (_, _) => Call(fixture.Window, "OnShapeDrawPopupClosed");

            // Whiteboard BoardShapeDrawPopupContent must resolve coordinates/hyperbola/parabola too.
            Check((int)Call(fixture.Window, "GetShapeDrawingModeForSender", boardShapeContent.DrawCoordinate1Btn) == 11,
                "BoardShapeDrawPopupContent.DrawCoordinate1Btn must resolve to mode 11");
            Check((int)Call(fixture.Window, "GetShapeDrawingModeForSender", boardShapeContent.DrawHyperbolaBtn) == 24,
                "BoardShapeDrawPopupContent.DrawHyperbolaBtn must resolve to mode 24");
            Check((int)Call(fixture.Window, "GetShapeDrawingModeForSender", boardShapeContent.DrawParabola2Btn) == 21,
                "BoardShapeDrawPopupContent.DrawParabola2Btn must resolve to mode 21");

            try
            {
                // Case A: Long-press held past 500ms + close-animation duration keeps Popup open until finger lifts ON button.
                AnimationsHelper.ShowPopupWithSlideAndFade(shapePopup, duration: 0.05);
                PumpFor(TimeSpan.FromMilliseconds(90));
                Check(shapePopup.IsOpen, "BorderDrawShape must open");

                var lineBtn = shapeContent.DrawLineBtn;
                var popupTouchA = new ElementContact(960, lineBtn, new Point(20, 20));
                popupTouchA.Down();
                var mouseDownA = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseDownEvent,
                    Source = lineBtn
                };
                Call(fixture.Window, "Image_MouseDown", lineBtn, mouseDownA);

                // Hold finger down well past the 500ms long-press threshold.
                PumpFor(TimeSpan.FromMilliseconds(700));
                Check(Field<int>(fixture.Window, "drawingShapeMode") == 1
                      && Field<bool>(fixture.Window, "isLongPressSelected"),
                    "500ms long-press must activate pinned Line shape mode");
                Check(lineBtn.Opacity <= 0.35,
                    $"Long-press must dim GeometryButton for confirmation feedback, got Opacity={lineBtn.Opacity}");
                Check(shapePopup.IsOpen && AnimationsHelper.IsPopupTargetingOpen(shapePopup),
                    "BorderDrawShape must stay open while finger is still held down after long-press");

                // Lift finger directly on button: menu closes cleanly after input pass and first canvas touch draws immediately.
                popupTouchA.Up();
                var mouseUpA = new MouseButtonEventArgs(Mouse.PrimaryDevice, 1, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseUpEvent,
                    Source = lineBtn
                };
                Call(fixture.Window, "ShapeButton_ButtonMouseUp", lineBtn, mouseUpA);
                PumpFor(TimeSpan.FromMilliseconds(450));

                Check(!shapePopup.IsOpen,
                    "BorderDrawShape must close after lifting finger from long-pressed GeometryButton");
                Check(lineBtn.Opacity >= 0.99,
                    $"GeometryButton opacity must restore after long-press lift, got {lineBtn.Opacity}");

                fixture.Canvas.Strokes.Clear();
                var firstTap = new Contact(961, fixture.Canvas, new Point(100, 100));
                firstTap.Down();
                firstTap.Move(new Point(280, 180));
                firstTap.Up(new Point(280, 180));
                Check(fixture.Canvas.Strokes.Count >= 1,
                    $"Very first canvas touch after long-press lift must draw shape immediately, got count={fixture.Canvas.Strokes.Count}");

                // Case B: Long-press held past 500ms, finger slides OFF button (ButtonPressCanceled), then lifts anywhere.
                AnimationsHelper.ShowPopupWithSlideAndFade(shapePopup, duration: 0.05);
                PumpFor(TimeSpan.FromMilliseconds(90));
                Check(shapePopup.IsOpen, "BorderDrawShape must reopen for Case B");

                var dashedBtn = shapeContent.DrawDashedLineBtn;
                var popupTouchB = new ElementContact(962, dashedBtn, new Point(20, 20));
                popupTouchB.Down();
                var mouseDownB = new MouseButtonEventArgs(Mouse.PrimaryDevice, 2, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseDownEvent,
                    Source = dashedBtn
                };
                Call(fixture.Window, "Image_MouseDown", dashedBtn, mouseDownB);
                PumpFor(TimeSpan.FromMilliseconds(650));

                Check(Field<int>(fixture.Window, "drawingShapeMode") == 8
                      && Field<bool>(fixture.Window, "isLongPressSelected")
                      && shapePopup.IsOpen,
                    "Long-press must activate pinned Dashed Line while keeping popup open");

                // Sliding off button after 500ms triggers Image_MousePressCanceled but must keep menu armed for lift.
                Call(fixture.Window, "Image_MousePressCanceled", dashedBtn, EventArgs.Empty);
                Check(shapePopup.IsOpen, "Sliding off button before lifting must still keep popup open until touch lift");

                // Lifting touch (without ShapeButton_ButtonMouseUp) must still close the menu via PostProcessInput watcher.
                popupTouchB.Up();
                PumpFor(TimeSpan.FromMilliseconds(450));
                Check(!shapePopup.IsOpen && dashedBtn.Opacity >= 0.99,
                    $"Lifting touch after sliding off long-pressed button must close menu and restore opacity (isOpen={shapePopup.IsOpen}, opacity={dashedBtn.Opacity})");
            }
            finally
            {
                shapePopup.IsOpen = false;
                boardShapePopup.IsOpen = false;
            }
        }

        private static void PopupHideDefersIsOpenFalseWhileTouchHeldOnPopupRootAndCancelsOnReopen()
        {
            var settings = TranslationSettings();
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            fixture.Window.Left = 60;
            fixture.Window.Top = 60;
            fixture.Window.Opacity = 0;
            Pump();

            var content = new Border { Width = 140, Height = 90, Background = Brushes.White };
            var popup = new System.Windows.Controls.Primitives.Popup
            {
                AllowsTransparency = true,
                StaysOpen = true,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
                PlacementTarget = fixture.Window,
                HorizontalOffset = 50,
                VerticalOffset = 50,
                Child = content
            };

            try
            {
                AnimationsHelper.ShowPopupWithSlideAndFade(popup, duration: 0.05);
                PumpFor(TimeSpan.FromMilliseconds(100));
                Check(popup.IsOpen, "Popup must open before testing mid-touch hide deferral");

                var touch1 = new ElementContact(970, content, new Point(30, 30));
                touch1.Down();

                // Trigger close animation while finger is still pressed inside PopupRoot.
                AnimationsHelper.HidePopupWithSlideAndFade(popup, duration: 0.05);
                PumpFor(TimeSpan.FromMilliseconds(220));

                Check(popup.IsOpen,
                    "HidePopupWithSlideAndFade must NOT set popup.IsOpen=false while a touch contact is still active in PopupRoot");
                Check(AnimationsHelper.IsPopupCloseDeferredForActiveTouch(popup),
                    "HidePopupWithSlideAndFade must mark close as deferred for active touch");
                Check(!AnimationsHelper.IsPopupTargetingOpen(popup),
                    "IsPopupTargetingOpen must return false while deferred close is pending");

                // Lifting the touch must complete the deferred close on the next Input dispatcher pass.
                touch1.Up();
                PumpFor(TimeSpan.FromMilliseconds(80));
                Check(!popup.IsOpen && !AnimationsHelper.IsPopupCloseDeferredForActiveTouch(popup),
                    "Deferred popup close must complete immediately after the active touch lifts");

                // Reopening while close is deferred must cancel the deferred close even after the finger lifts.
                AnimationsHelper.ShowPopupWithSlideAndFade(popup, duration: 0.05);
                PumpFor(TimeSpan.FromMilliseconds(100));
                var touch2 = new ElementContact(971, content, new Point(30, 30));
                touch2.Down();
                AnimationsHelper.HidePopupWithSlideAndFade(popup, duration: 0.05);
                PumpFor(TimeSpan.FromMilliseconds(220));
                Check(popup.IsOpen && AnimationsHelper.IsPopupCloseDeferredForActiveTouch(popup),
                    "Second close must also defer while touch2 is held");

                AnimationsHelper.ShowPopupWithSlideAndFade(popup, duration: 0.05);
                touch2.Up();
                PumpFor(TimeSpan.FromMilliseconds(150));
                Check(popup.IsOpen && !AnimationsHelper.IsPopupCloseDeferredForActiveTouch(popup),
                    "Reopening a popup with a deferred close must keep it open after touch lift");
            }
            finally
            {
                popup.IsOpen = false;
            }
        }

        private static void SplitPenAndEraserTemporarilyShowHiddenVariantAndSyncEraserTabsAndMenu()
        {
            var settings = TranslationSettings();
            settings.Appearance.DisableToolbarAnimation = true;
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            InitializeToolbarState(fixture);
            Set(fixture.Window, "_currentMode", 0);
            Set(fixture.Window, "penType", 0);
            Set(fixture.Window, "_currentToolMode", "pen");
            Set(fixture.Window, "GridInkCanvasSelectionCover", new Grid { Visibility = Visibility.Collapsed });
            Set(fixture.Window, "_pluginWhiteboardStateStore", new Ink_Canvas.Plugins.PluginWhiteboardStateStore());

            var eraserOverlay = new System.Windows.Controls.Canvas
            {
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            Set(fixture.Window, "EraserOverlayCanvas", eraserOverlay);
            Set(fixture.Window, "eraserOverlayCanvas", eraserOverlay);

            var penPopup = MakePopup();
            var boardPenPopup = MakePopup();
            var eraserPopup = MakePopup();
            var boardEraserPopup = MakePopup();
            var eraserContent = new EraserPopupContent();
            var boardEraserContent = new EraserPopupContent { IsBoardMode = true };
            Set(fixture.Window, "PenPalette", penPopup);
            Set(fixture.Window, "BoardPenPalette", boardPenPopup);
            Set(fixture.Window, "EraserSizePanel", eraserPopup);
            Set(fixture.Window, "BoardEraserSizePanel", boardEraserPopup);
            Set(fixture.Window, "EraserPopupContent", eraserContent);
            Set(fixture.Window, "BoardEraserPopupContent", boardEraserContent);

            // Build Floating Toolbar with split Pen (Pen+Highlighter ON, LaserPen OFF) and split Eraser (Area ON, Stroke OFF)
            Set(fixture.Window, "_floatingToolbarWindow", null);
            Set(fixture.Window, "FloatingbarUIForInkReplay", new Grid { Visibility = Visibility.Visible });
            fixture.Window.EnsureFloatingToolbarWindow();
            var floatingRoot = fixture.Window.StackPanelFloatingBarRoot;
            Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRegistry.ClearInjected(floatingRoot);
            var toolbarHost = new Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarHost(fixture.Window);
            typeof(MainWindow).GetProperty("ToolbarHost", Members)?.SetValue(fixture.Window, toolbarHost);

            var floatingPenEntry = new Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarComponentEntry
            {
                Id = "builtin.pen",
                HidingRuleset = Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRuleset.AlwaysShow()
            };
            floatingPenEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ModeKey, "grouped");
            floatingPenEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowPrimaryKey, true);
            floatingPenEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowSecondaryKey, true);
            floatingPenEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowTertiaryKey, false);

            var floatingEraserEntry = new Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarComponentEntry
            {
                Id = "builtin.eraser",
                HidingRuleset = Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRuleset.AlwaysShow()
            };
            floatingEraserEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ModeKey, "grouped");
            floatingEraserEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowPrimaryKey, true);
            floatingEraserEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowSecondaryKey, false);

            var floatingLayout = new Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarLayoutSettings
            {
                Components = new List<Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarComponentEntry>
                {
                    floatingPenEntry,
                    floatingEraserEntry
                }
            };
            Call(fixture.Window, "ResetPenAndEraserToolbarRegistrations");
            Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRegistry.SetVisibilityAnimationEnabled(false);
            Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRegistry.Populate(
                toolbarHost, floatingRoot, floatingLayout, Orientation.Horizontal);

            // Build Board Toolbar with the same split Pen & split Eraser config
            var boardLeft = new StackPanel { Orientation = Orientation.Horizontal };
            var boardCenter = new StackPanel { Orientation = Orientation.Horizontal };
            var boardRight = new StackPanel { Orientation = Orientation.Horizontal };
            var boardPenEntry = new BoardToolbarComponentEntry { Id = "board.pen" };
            boardPenEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ModeKey, "grouped");
            boardPenEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowPrimaryKey, true);
            boardPenEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowSecondaryKey, true);
            boardPenEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowTertiaryKey, false);

            var boardEraserEntry = new BoardToolbarComponentEntry { Id = "board.eraser" };
            boardEraserEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ModeKey, "grouped");
            boardEraserEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowPrimaryKey, true);
            boardEraserEntry.SetSetting(Ink_Canvas.Controls.Toolbar.ToolGroupSettings.ShowSecondaryKey, false);

            var boardLayout = new BoardToolbarLayoutSettings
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
                                Id = "pen-group",
                                Components = new List<BoardToolbarComponentEntry> { boardPenEntry }
                            },
                            new()
                            {
                                Id = "eraser-group",
                                Components = new List<BoardToolbarComponentEntry> { boardEraserEntry }
                            }
                        }
                    }
                }
            };
            var previousBooth = BoardToolbarRegistry.RenderInBoothMode;
            try
            {
                BoardToolbarRegistry.RebuildToolbar(fixture.Window, boardLeft, boardCenter, boardRight, boardLayout, boothMode: false);
                fixture.Window.UpdateToolbarComponentVisibility();

                var floatingPen = fixture.Window.GetPenToolbarButton(0);
                var floatingHighlighter = fixture.Window.GetPenToolbarButton(1);
                var floatingLaser = fixture.Window.GetPenToolbarButton(2);
                var boardPen = fixture.Window.GetBoardPenToolbarButton(0);
                var boardHighlighter = fixture.Window.GetBoardPenToolbarButton(1);
                var boardLaser = fixture.Window.GetBoardPenToolbarButton(2);

                Check(floatingPen != null && floatingHighlighter != null && floatingLaser != null,
                    "Split floating pen must build all 3 pen variant views including disabled laser pen");
                Check(boardPen != null && boardHighlighter != null && boardLaser != null,
                    "Split board pen must build all 3 pen variant views including disabled laser pen");

                // 1. Disabled laser pen must start Collapsed while writing pen is active, and board pill corners must be First + Last.
                Check(floatingPen.Visibility == Visibility.Visible
                      && floatingHighlighter.Visibility == Visibility.Visible
                      && floatingLaser.Visibility == Visibility.Collapsed,
                    "Disabled split laser pen must start Collapsed on floating toolbar");
                Check(boardPen.Visibility == Visibility.Visible
                      && boardHighlighter.Visibility == Visibility.Visible
                      && boardLaser.Visibility == Visibility.Collapsed
                      && boardPen.Position == ButtonPosition.First
                      && boardHighlighter.Position == ButtonPosition.Last,
                    "Disabled split laser pen must start Collapsed on board toolbar with First/Last corners on visible buttons");

                // 2. Switching to disabled Laser Pen via menu tab must temporarily show & highlight it on BOTH toolbars!
                Set(fixture.Window, "penType", 2);
                fixture.Window.UpdateToolbarComponentVisibility();
                Call(fixture.Window, "HideSubPanels", "pen", false, false);
                Check(floatingLaser.Visibility == Visibility.Visible
                      && ReferenceEquals(fixture.Window.Pen_Icon, floatingLaser),
                    "Switching to disabled laser pen must temporarily show and target it on floating toolbar");
                Check(boardLaser.Visibility == Visibility.Visible
                      && boardPen.Position == ButtonPosition.First
                      && boardHighlighter.Position == ButtonPosition.Middle
                      && boardLaser.Position == ButtonPosition.Last,
                    "Switching to disabled laser pen must temporarily show it on board toolbar and recompute pill corners");

                // 3. Switching back to Writing Pen must hide the temporary Laser Pen again and restore First/Last corners!
                Set(fixture.Window, "penType", 0);
                fixture.Window.UpdateToolbarComponentVisibility();
                Call(fixture.Window, "HideSubPanels", "pen", false, false);
                Check(floatingLaser.Visibility == Visibility.Collapsed
                      && boardLaser.Visibility == Visibility.Collapsed
                      && boardHighlighter.Position == ButtonPosition.Last,
                    "Switching away from temporary laser pen must hide it again on both toolbars");

                // 4. Split Eraser: Area Eraser ON, Stroke Eraser OFF -> Stroke Eraser starts Collapsed.
                var floatingAreaEraser = fixture.Window.GetEraserToolbarButton(0);
                var floatingStrokeEraser = fixture.Window.GetEraserToolbarButton(1);
                var boardAreaEraser = fixture.Window.GetBoardEraserToolbarButton(0);
                var boardStrokeEraser = fixture.Window.GetBoardEraserToolbarButton(1);
                Check(floatingAreaEraser != null && floatingStrokeEraser != null
                      && boardAreaEraser != null && boardStrokeEraser != null,
                    "Split eraser must build both area and stroke eraser views including disabled stroke eraser");
                Check(floatingAreaEraser.Visibility == Visibility.Visible
                      && floatingStrokeEraser.Visibility == Visibility.Collapsed
                      && boardAreaEraser.Visibility == Visibility.Visible
                      && boardStrokeEraser.Visibility == Visibility.Collapsed,
                    "Disabled split stroke eraser must start Collapsed on both toolbars");

                // Click Area Eraser once -> activates EraseByPoint without opening popup; click again -> opens popup with 2 tabs!
                fixture.Window.EraserVariantIcon_Click(0, floatingAreaEraser, null);
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                      && !AnimationsHelper.IsPopupTargetingOpen(eraserPopup),
                    "First click on split area eraser must activate area eraser without opening menu");

                fixture.Window.EraserVariantIcon_Click(0, floatingAreaEraser, null);
                Check(AnimationsHelper.IsPopupTargetingOpen(eraserPopup)
                      && eraserContent.TabBar.Tabs.Count == 2
                      && eraserContent.SelectedToolIndex == 0,
                    "Second click on split area eraser must open menu showing BOTH Area and Stroke tabs");

                // Switch tab in Eraser popup to Stroke Eraser (index 1) -> enters EraseByStroke AND temporarily shows Stroke Eraser button!
                Call(fixture.Window, "OnIntegratedEraserTabSelectionChanged", eraserContent, 1);
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                      && floatingStrokeEraser.Visibility == Visibility.Visible
                      && boardStrokeEraser.Visibility == Visibility.Visible
                      && ReferenceEquals(eraserPopup.PlacementTarget, floatingStrokeEraser),
                    "Switching to stroke eraser tab in split mode must activate EraseByStroke and temporarily show stroke eraser button");

                // Clicking the active Line Eraser button must toggle the eraser menu closed and open again!
                fixture.Window.EraserVariantIcon_Click(1, floatingStrokeEraser, null);
                Check(!AnimationsHelper.IsPopupTargetingOpen(eraserPopup),
                    "Clicking active split stroke eraser while menu is open must close the menu");

                fixture.Window.EraserVariantIcon_Click(1, floatingStrokeEraser, null);
                Check(AnimationsHelper.IsPopupTargetingOpen(eraserPopup)
                      && eraserContent.TabBar.Tabs.Count == 2
                      && eraserContent.SelectedToolIndex == 1
                      && ReferenceEquals(eraserPopup.PlacementTarget, floatingStrokeEraser),
                    "Clicking active split stroke eraser must open the eraser menu on the Stroke Eraser tab");

                // Switching back to Area Eraser via tab 0 must hide the temporary Stroke Eraser button again!
                Call(fixture.Window, "OnIntegratedEraserTabSelectionChanged", eraserContent, 0);
                Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                      && floatingStrokeEraser.Visibility == Visibility.Collapsed
                      && boardStrokeEraser.Visibility == Visibility.Collapsed,
                    "Switching back to area eraser must collapse the temporary stroke eraser button on both toolbars");
            }
            finally
            {
                BoardToolbarRegistry.RenderInBoothMode = previousBooth;
                penPopup.IsOpen = false;
                boardPenPopup.IsOpen = false;
                eraserPopup.IsOpen = false;
                boardEraserPopup.IsOpen = false;
            }
        }

        private static void LaserPenVisualsMountInScreenChromeAboveDCompDryInkAndStayClickThrough()
        {
            var settings = TranslationSettings();
            settings.Canvas.EnableInkFade = true;
            settings.Canvas.InkFadeTime = 1200;
            settings.Canvas.InkFadeSpeedMultiplier = 1.0;
            using var fixture = new Fixture(settings);

            var chrome = new Ink_Canvas.Windows.ScreenChromeWindow(fixture.Window);
            Set(fixture.Window, "_screenChromeWindow", chrome);
            try
            {
                chrome.Owner = fixture.Window;
                chrome.Show();
                chrome.SyncToOwnerBounds();
                Pump();

                Check(chrome.LaserOverlayHost != null && !chrome.LaserOverlayHost.IsHitTestVisible,
                    "ScreenChromeWindow must expose a click-through LaserOverlayHost canvas");
                var rootGrid = (Grid)chrome.FindName("RootGrid");
                int laserIndex = rootGrid?.Children.IndexOf(chrome.LaserOverlayHost) ?? -1;
                int selectionIndex = rootGrid?.Children.IndexOf(chrome.SelectionChromeHost) ?? -1;
                Check(laserIndex >= 0 && selectionIndex > laserIndex,
                    "LaserOverlayHost must sit beneath SelectionChromeLayer and BoardToolbarOverlayLayer inside ScreenChromeWindow");

                var manager = new InkFadeManager(fixture.Window) { IsEnabled = true };
                Set(fixture.Window, "_inkFadeManager", manager);
                Set(fixture.Window, "penType", 2);

                var stroke = new Stroke(new StylusPointCollection
                {
                    new StylusPoint(120, 140, 0.5f),
                    new StylusPoint(220, 140, 0.5f),
                    new StylusPoint(320, 140, 0.5f)
                })
                {
                    DrawingAttributes = new DrawingAttributes
                    {
                        Color = Colors.Red,
                        Width = 6,
                        Height = 6,
                        IgnorePressure = true
                    }
                };
                stroke.AddPropertyData(InkFadeManager.LaserRenderModeGuid, true);

                // Live laser visual mounts directly into ScreenChromeWindow.LaserOverlayHost (above MainWindow DComp dry ink).
                manager.UpdateLiveLaserStroke(stroke);
                Pump();
                Check(chrome.LaserOverlayHost.Children.Count == 1,
                    $"Live laser stroke must mount in ScreenChromeWindow.LaserOverlayHost (actual={chrome.LaserOverlayHost.Children.Count})");
                var canvasParent = fixture.Canvas.Parent as Panel;
                Check(canvasParent == null || !canvasParent.Children.Contains(chrome.LaserOverlayHost.Children[0]),
                    "Live laser stroke must not remain inside MainWindow behind DComp dry ink");

                // Hit-testing over the rendered laser stroke must pass through (HTTRANSPARENT).
                var screenPointOnLaser = chrome.PointToScreen(new Point(220, 140));
                Check(chrome.ShouldPassThroughNcHitTest(screenPointOnLaser),
                    "Laser visuals inside ScreenChromeWindow must pass through WM_NCHITTEST");

                // Committing the laser stroke preserves its mount in LaserOverlayHost, and cleanup removes it completely.
                manager.AddFadingStroke(stroke, new Point(120, 140), new Point(320, 140), 120);
                Pump();
                Check(chrome.LaserOverlayHost.Children.Count == 1,
                    "Committed fading laser stroke must remain hosted in ScreenChromeWindow.LaserOverlayHost");

                manager.ClearAllFadingStrokes();
                Pump();
                Check(chrome.LaserOverlayHost.Children.Count == 0,
                    "Clearing fading strokes must remove all laser visuals from ScreenChromeWindow.LaserOverlayHost");
            }
            finally
            {
                chrome.Close();
                Set(fixture.Window, "_screenChromeWindow", null);
            }
        }

        private static void WinRTHighlighterWetInkUsesDCompOpacityInsteadOfMultiplyAndPreservesOverlap()
        {
            // 1. Real DirectComposition overlay opacity effect switches cleanly between translucent and opaque.
            using (var owner = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("WinRT highlighter opacity test")
                {
                    Width = 64,
                    Height = 64
                }))
            using (var overlay = new Ink_Canvas.Ink.WinRT.WetInkOverlayWindow(owner.Handle, (_, _) => false))
            {
                overlay.SetBounds(0, 0, 64, 64);
                overlay.SetVisualOpacity(0.5f);
                overlay.EnsureCreated();
                Check(Math.Abs(overlay.VisualOpacity - 0.5f) < 0.01f,
                    $"Pre-create SetVisualOpacity(0.5f) must be preserved (actual={overlay.VisualOpacity})");

                overlay.SetVisualOpacity(0.35f);
                Check(Math.Abs(overlay.VisualOpacity - 0.35f) < 0.01f,
                    $"Live SetVisualOpacity(0.35f) failed (actual={overlay.VisualOpacity})");

                overlay.SetVisualOpacity(1.0f);
                Check(Math.Abs(overlay.VisualOpacity - 1.0f) < 0.01f,
                    $"Restoring opaque SetVisualOpacity(1.0f) failed (actual={overlay.VisualOpacity})");
            }

            // 2. WinRTInkConfig + CaptureWinRTStrokeStyleSnapshot must avoid DrawAsHighlighter multiply
            //    and preserve HighlighterOverlapEnabled semantics on both wet and dry ink.
            var settings = TranslationSettings();
            settings.Canvas.DisablePressure = false;
            settings.Canvas.HighlighterAlpha = 128;
            settings.Canvas.HighlighterWidth = 20;
            using var fixture = new Fixture(settings);
            Set(fixture.Window, "penType", 1);

            foreach (var overlapEnabled in new[] { false, true })
            {
                settings.Canvas.HighlighterOverlapEnabled = overlapEnabled;
                fixture.Canvas.DefaultDrawingAttributes.Color = Color.FromArgb(128, 255, 235, 59);
                fixture.Canvas.DefaultDrawingAttributes.Width = 10;
                fixture.Canvas.DefaultDrawingAttributes.Height = 20;
                fixture.Canvas.DefaultDrawingAttributes.StylusTip = StylusTip.Rectangle;
                fixture.Canvas.DefaultDrawingAttributes.IsHighlighter = !overlapEnabled;
                fixture.Canvas.DefaultDrawingAttributes.IgnorePressure = true;

                var style = fixture.Window.CaptureWinRTStrokeStyleSnapshot();
                Check(style.IsHighlighter == !overlapEnabled,
                    $"WinRT highlighter snapshot must preserve HighlighterOverlapEnabled={overlapEnabled}");
                Check(style.TipRectangle && style.IgnorePressure && !style.UseVelocityBrushTip,
                    "WinRT highlighter snapshot must lock Rectangle tip, IgnorePressure=true, and disable velocity brush tip");

                var config = new Ink_Canvas.Ink.WinRT.WinRTInkConfig(
                    1920, 1080, style, dpiScaleX: 1.5, dpiScaleY: 1.5, new Point(0, 0));
                var wetAttrs = config.ToInkDrawingAttributes();
                Check(!wetAttrs.DrawAsHighlighter,
                    "WinRT wet InkDrawingAttributes must never enable DrawAsHighlighter over transparent overlay");
                Check(wetAttrs.PenTip == global::Windows.UI.Input.Inking.PenTipShape.Rectangle,
                    "WinRT wet highlighter must use Rectangle pen tip");
                Check(wetAttrs.Color.A == 255 && wetAttrs.Color.R == 255 && wetAttrs.Color.G == 235 && wetAttrs.Color.B == 59,
                    "WinRT wet highlighter must pass opaque RGB to InkPresenter while DComp handles alpha");
                Check(wetAttrs.IgnorePressure,
                    "WinRT wet highlighter must ignore pressure");
                Check(Math.Abs(config.WetOverlayOpacity - (128f / 255f)) < 0.01f,
                    $"WinRT wet highlighter overlay opacity must match HighlighterAlpha (actual={config.WetOverlayOpacity:F3})");
                Check(Math.Abs(wetAttrs.Size.Width - 15.0) < 0.01 && Math.Abs(wetAttrs.Size.Height - 30.0) < 0.01,
                    $"WinRT wet highlighter size must scale cleanly by DPI (actual={wetAttrs.Size.Width}x{wetAttrs.Size.Height})");
            }
        }

        private static void HighlighterAndLaserStayFixedWidth()
        {
            var settings = TranslationSettings();
            settings.Canvas.EnableInkFade = false;
            settings.Canvas.DisablePressure = false;
            settings.Canvas.PointerBrushTipMode = 0;
            settings.Canvas.PenPressureWidthMode = 0;
            settings.Canvas.InkStyle = 3;
            settings.InkToShape.IsInkToShapeEnabled = false;
            settings.InkToShape.EnableWinRtHandwritingStrokeBeautify = false;
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");

            Set(fixture.Window, "penType", 1);
            fixture.Canvas.DefaultDrawingAttributes = new DrawingAttributes
            {
                Color = Color.FromArgb(255, 253, 224, 71),
                Width = 10,
                Height = 20,
                StylusTip = StylusTip.Rectangle,
                IsHighlighter = true,
                IgnorePressure = true
            };
            Check(!fixture.Window.ShouldUseRealtimeVelocityBrushTipForMouse()
                  && !(bool)Call(fixture.Window, "ShouldUseRealtimeVelocityBrushTipForTouch"),
                "Highlighter must never enable velocity brush tip");
            var highlighterVisual = (StrokeVisual)Call(fixture.Window, "GetStrokeVisual", 9001);
            Check(highlighterVisual.DrawingAttributes.IgnorePressure,
                "Highlighter wet StrokeVisual must ignore pressure");

            var highlighterStroke = new Stroke(new StylusPointCollection
            {
                new StylusPoint(10, 10, 0.1f),
                new StylusPoint(50, 10, 0.9f)
            })
            {
                DrawingAttributes = new DrawingAttributes
                {
                    Color = Color.FromArgb(255, 253, 224, 71),
                    Width = 10,
                    Height = 20,
                    StylusTip = StylusTip.Rectangle,
                    IsHighlighter = true,
                    IgnorePressure = false
                }
            };
            Call(fixture.Window, "ProcessCommittedStroke", highlighterStroke);
            Check(highlighterStroke.DrawingAttributes.IgnorePressure
                  && highlighterStroke.StylusPoints.All(p => Math.Abs(p.PressureFactor - 0.5f) < 0.001f),
                "Committed highlighter must lock uniform width without pen-tip taper");

            Set(fixture.Window, "penType", 2);
            settings.Canvas.EnableInkFade = true;
            fixture.Canvas.DefaultDrawingAttributes = new DrawingAttributes
            {
                Color = Color.FromArgb(128, 239, 68, 68),
                Width = 6,
                Height = 6,
                StylusTip = StylusTip.Ellipse,
                IsHighlighter = false,
                IgnorePressure = true
            };
            Check(!fixture.Window.ShouldUseRealtimeVelocityBrushTipForMouse()
                  && !(bool)Call(fixture.Window, "ShouldUseRealtimeVelocityBrushTipForTouch"),
                "Laser pen must never enable velocity brush tip");
            var laserVisual = (StrokeVisual)Call(fixture.Window, "GetStrokeVisual", 9002);
            Check(laserVisual.IsLaserStroke && laserVisual.DrawingAttributes.IgnorePressure,
                "Laser wet StrokeVisual must be fixed width");
            settings.Canvas.EnableInkFade = false;

            var laserStroke = new Stroke(new StylusPointCollection
            {
                new StylusPoint(10, 30, 0.15f),
                new StylusPoint(80, 30, 0.85f)
            })
            {
                DrawingAttributes = new DrawingAttributes
                {
                    Color = Color.FromArgb(128, 239, 68, 68),
                    Width = 6,
                    Height = 6,
                    IgnorePressure = false
                }
            };
            laserStroke.AddPropertyData(InkFadeManager.LaserRenderModeGuid, true);
            Call(fixture.Window, "ProcessCommittedStroke", laserStroke);
            Check(laserStroke.DrawingAttributes.IgnorePressure
                  && laserStroke.StylusPoints.All(p => Math.Abs(p.PressureFactor - 0.5f) < 0.001f),
                "Committed laser stroke must lock uniform width without pen-tip taper");

            var snapshot = fixture.Window.CaptureWinRTStrokeStyleSnapshot();
            Check(snapshot.IsLaser && snapshot.IgnorePressure && !snapshot.UseVelocityBrushTip,
                "Laser WinRT style snapshot must stay fixed width even if brush-tip settings are enabled");

            var zeroVaryingPoints = new List<global::Windows.UI.Input.Inking.InkPoint>
            {
                new global::Windows.UI.Input.Inking.InkPoint(new global::Windows.Foundation.Point(10, 10), 0.2f, 0, 0, 1_000_000),
                new global::Windows.UI.Input.Inking.InkPoint(new global::Windows.Foundation.Point(30, 10), 0.8f, 0, 0, 1_008_000),
                new global::Windows.UI.Input.Inking.InkPoint(new global::Windows.Foundation.Point(60, 10), 0.2f, 0, 0, 1_016_000)
            };
            var laserStyle = new Ink_Canvas.Ink.WinRT.WinRTStrokeStyleSnapshot(
                Color.FromArgb(128, 239, 68, 68), 6, 6,
                isHighlighter: false, ignorePressure: false, tipRectangle: false,
                useVelocityBrushTip: true, isLaser: true, penPressureWidthMode: 0);
            var converted = Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.CreateStroke(
                zeroVaryingPoints, laserStyle, 1, 1, new Point(0, 0));
            Check(converted.DrawingAttributes.IgnorePressure
                  && converted.StylusPoints.All(p => Math.Abs(p.PressureFactor - 0.5f) < 0.001f)
                  && converted.ContainsPropertyData(InkFadeManager.LaserRenderModeGuid),
                "WinRT laser dry conversion must not synthesize pressure or taper");
        }

        private static void WetHighlighterOpacityAndWetToDryHandoff()
        {
            var opaqueHighlighter = new DrawingAttributes
            {
                Color = Color.FromArgb(255, 253, 224, 71),
                Width = 10,
                Height = 20,
                StylusTip = StylusTip.Rectangle,
                IsHighlighter = true,
                IgnorePressure = true
            };
            var wetColor = StrokeVisual.ResolveWetInkRenderColor(opaqueHighlighter);
            Check(wetColor.A == 128,
                $"Opaque WPF highlighter wet color must match dry 50% opacity (actual A={wetColor.A})");
            var explicitAlpha = new DrawingAttributes
            {
                Color = Color.FromArgb(96, 59, 130, 246),
                Width = 10,
                Height = 20,
                StylusTip = StylusTip.Rectangle,
                IsHighlighter = true
            };
            Check(StrokeVisual.ResolveWetInkRenderColor(explicitAlpha).A == 96,
                "Configured highlighter alpha must pass through to the wet renderer");
            var overlapHighlighter = new DrawingAttributes
            {
                Color = Color.FromArgb(255, 253, 224, 71),
                Width = 10,
                Height = 20,
                StylusTip = StylusTip.Rectangle,
                IsHighlighter = false
            };
            Check(StrokeVisual.ResolveWetInkRenderColor(overlapHighlighter).A == 255,
                "Overlap-enabled highlighter (IsHighlighter=false) must stay opaque");
            Check(StrokeVisual.ResolveWetInkRenderColor(new DrawingAttributes { Color = Colors.Black }).A == 255,
                "Ordinary opaque pen must keep its color alpha");

            var wetVisualProbe = new StrokeVisual(opaqueHighlighter.Clone());
            wetVisualProbe.Add(new StylusPoint(10, 20, 0.5f));
            wetVisualProbe.Add(new StylusPoint(110, 20, 0.5f));
            var wetDrawing = new DrawingVisual();
            Call(wetVisualProbe, "DrawSegment", wetDrawing, 0, 2);
            var wetBitmap = new RenderTargetBitmap(140, 40, 96, 96, PixelFormats.Pbgra32);
            wetBitmap.Render(wetDrawing);
            var wetPixels = new byte[140 * 40 * 4];
            wetBitmap.CopyPixels(wetPixels, 140 * 4, 0);
            int wetAlpha = wetPixels[(20 * 140 + 60) * 4 + 3];
            Check(Math.Abs(wetAlpha - 128) <= 2,
                $"Rendered WPF custom wet highlighter must be translucent before lift (actual A={wetAlpha})");

            var winrtStyle = new Ink_Canvas.Ink.WinRT.WinRTStrokeStyleSnapshot(
                opaqueHighlighter.Color, 10, 20,
                isHighlighter: true, ignorePressure: true, tipRectangle: true,
                useVelocityBrushTip: false, isLaser: false);
            Check(Math.Abs(Ink_Canvas.Ink.WinRT.WinRTInkConfig.ComputeWetOverlayOpacity(winrtStyle) - 0.5f) < 0.01f,
                "WinRT wet highlighter overlay opacity must match the dry 50% alpha");

            int before = 0, rollback = 0, after = 0;
            var transaction = new GpuDCompHandoffTransaction(
                () => before++,
                () => rollback++,
                () => after++);
            transaction.PrepareForCommit();
            transaction.MarkCommitted();
            transaction.Cancel();
            Check(before == 1 && after == 1 && rollback == 0 && transaction.IsCommitted,
                "Committed DComp handoff must run before/after callbacks exactly once and never roll back");
            var canceled = new GpuDCompHandoffTransaction(
                () => before++,
                () => rollback++,
                () => after++);
            canceled.PrepareForCommit();
            canceled.Cancel();
            canceled.Cancel();
            Check(before == 2 && rollback == 1 && after == 1,
                "Failed DComp handoff must roll back the prepared visual mutation once");

            var settings = TranslationSettings();
            settings.Canvas.WetInkBackend = WetInkBackend.WpfInkCanvas;
            settings.Canvas.UseWinRTInk = false;
            settings.Input.InputProvider = InkInputProvider.Wpf;
            settings.Input.UseRawInputStack = false;
            using var fixture = new Fixture(settings, InkCanvasEditingMode.Ink, "pen");
            Set(fixture.Window, "penType", 1);
            fixture.Canvas.DefaultDrawingAttributes = opaqueHighlighter.Clone();
            var renderer = typeof(WpfInkCanvas)
                .GetProperty("InternalDynamicRenderer", Members)
                ?.GetValue(fixture.Canvas);
            Check(renderer != null, "WPF InkCanvas dynamic renderer must exist");
            var rootVisual = renderer.GetType().GetProperty("RootVisual")?.GetValue(renderer) as ContainerVisual;
            Check(rootVisual != null && Math.Abs(rootVisual.Opacity - 1.0) < 0.001,
                "WPF native dynamic renderer root must start visible");

            var handoffStroke = new Stroke(new StylusPointCollection
            {
                new StylusPoint(20, 20, 0.5f),
                new StylusPoint(120, 20, 0.5f)
            })
            {
                DrawingAttributes = opaqueHighlighter.Clone()
            };
            Call(fixture.Window, "CompleteWpfNativeWetInkHandoff", handoffStroke);
            Check(Math.Abs(rootVisual.Opacity) < 0.001,
                "WPF native highlighter wet renderer must be hidden synchronously on handoff");
            Pump();
            Pump();
            Check(Math.Abs(rootVisual.Opacity - 1.0) < 0.001,
                "WPF native wet renderer must restore after the handoff render frame");

            var opaquePenStroke = new Stroke(new StylusPointCollection
            {
                new StylusPoint(20, 50, 0.5f),
                new StylusPoint(120, 50, 0.5f)
            })
            {
                DrawingAttributes = new DrawingAttributes
                {
                    Color = Colors.Black,
                    Width = 4,
                    Height = 4,
                    IgnorePressure = true
                }
            };
            Call(fixture.Window, "CompleteWpfNativeWetInkHandoff", opaquePenStroke);
            Check(Math.Abs(rootVisual.Opacity - 1.0) < 0.001,
                "Opaque WPF native pen must not trigger translucent wet suppression");

            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            GpuInkCanvasHost gpuHost = null;
            try
            {
                fixture.Canvas.Strokes.Clear();
                fixture.Canvas.Strokes.Add(new Stroke(
                    new StylusPointCollection
                    {
                        new StylusPoint(20, 30, 0.5f),
                        new StylusPoint(120, 30, 0.5f)
                    },
                    new DrawingAttributes { Color = Colors.Black, Width = 4, Height = 4, IgnorePressure = true }));
                GpuInkD3D11Engine.PreferDirectCompositionPresent = true;
                gpuHost = GpuInkCanvasHost.TryAttach(fixture.Canvas);
                Check(gpuHost != null && gpuHost.IsActive && gpuHost.UsingDirectComposition,
                    $"GPU transaction test requires DirectComposition (reason={gpuHost?.FallbackReason ?? GpuInkCanvasHost.LastAttachFailureReason})");
                gpuHost.FlushNow();

                int frameBeforeCommit = 0;
                int frameAfterCommit = 0;
                int rolledBack = 0;
                gpuHost.BeginBatchUpdate();
                fixture.Canvas.Strokes.Add(handoffStroke);
                var commitTransaction = gpuHost.ArmDirectCompositionHandoff(
                    () => frameBeforeCommit++,
                    () => rolledBack++,
                    () => frameAfterCommit++);
                Check(commitTransaction != null, "Hosted DComp must arm a wet-ink handoff transaction");
                gpuHost.EndBatchUpdate(flushImmediately: true);
                Check(commitTransaction.IsCommitted
                      && frameBeforeCommit == 1
                      && frameAfterCommit == 1
                      && rolledBack == 0,
                    "DComp wet-ink handoff must execute before/after callbacks around one committed dry frame");
            }
            finally
            {
                gpuHost?.Dispose();
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
            }
        }

        private static void WinRtLaserWetBackendAndNativeSmoothingRouting()
        {
            var settings = TranslationSettings();
            settings.Canvas.WetInkBackend = WetInkBackend.WinRtInk;
            settings.Canvas.UseWinRTInk = true;
            settings.Canvas.EnableInkFade = true;
            settings.Canvas.WinRtLaserWetBackend = WinRtLaserWetBackend.SelfDrawn;
            settings.Canvas.PointerBrushTipMode = 0;
            settings.Canvas.PenPressureWidthMode = 0;
            settings.RealtimeInk.SmoothingEnabled = true;
            using var fixture = new Fixture(settings);
            Set(fixture.Window, "penType", 2);
            fixture.Canvas.DefaultDrawingAttributes = new DrawingAttributes
            {
                Color = Color.FromArgb(128, 239, 68, 68),
                Width = 6,
                Height = 6,
                IgnorePressure = true
            };

            Check(!fixture.Window.ShouldRunWinRTInkForCurrentTool(),
                "WinRT InkPresenter must never draw the laser pen");
            Check(fixture.Window.ShouldUseManualLaserStrokeCollection(),
                "Self-drawn WinRT laser fallback must use the manual realtime neon collector");
            fixture.Canvas.EditingMode = InkCanvasEditingMode.Ink;
            Call(fixture.Window, "EnsureRealtimeStylusPipelineBinding");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                "Self-drawn laser fallback must keep WPF InkCanvas out of native collection");

            settings.Canvas.WinRtLaserWetBackend = WinRtLaserWetBackend.WpfInkCanvas;
            Check(!fixture.Window.ShouldRunWinRTInkForCurrentTool(),
                "Native WPF InkCanvas laser fallback must still keep WinRT InkPresenter off");
            Check(!fixture.Window.ShouldUseManualLaserStrokeCollection(),
                "Native WPF InkCanvas laser fallback must not start the manual neon collector");
            fixture.Canvas.DefaultDrawingAttributes.FitToCurve = false;
            Call(fixture.Window, "SyncNativeCurveSmoothing");
            Check(fixture.Canvas.DefaultDrawingAttributes.FitToCurve,
                "WPF InkCanvas laser fallback must use native FitToCurve while smoothing is enabled");
            fixture.Canvas.EditingMode = InkCanvasEditingMode.None;
            Call(fixture.Window, "EnsureRealtimeStylusPipelineBinding");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.Ink,
                "WPF InkCanvas native laser fallback must restore WPF Ink collection");

            settings.RealtimeInk.SmoothingEnabled = false;
            Call(fixture.Window, "SyncNativeCurveSmoothing");
            Check(!fixture.Canvas.DefaultDrawingAttributes.FitToCurve,
                "Disabling smoothing must disable WPF InkCanvas laser fallback FitToCurve");

            settings.RealtimeInk.SmoothingEnabled = true;
            settings.Canvas.WinRtLaserWetBackend = WinRtLaserWetBackend.SelfDrawn;
            Call(fixture.Window, "SyncNativeCurveSmoothing");
            Check(!fixture.Canvas.DefaultDrawingAttributes.FitToCurve,
                "Self-drawn laser must leave FitToCurve off because RealtimeStrokeModeler owns smoothing");

            // WinRT 书写笔/荧光笔仍使用 FitToCurve，并与干墨转换保持一致。
            Set(fixture.Window, "penType", 0);
            fixture.Canvas.DefaultDrawingAttributes = new DrawingAttributes
            {
                Color = Colors.Black,
                Width = 4,
                Height = 4,
                IgnorePressure = false
            };
            var snapshot = fixture.Window.CaptureWinRTStrokeStyleSnapshot();
            Check(!snapshot.IsLaser && snapshot.FitToCurve,
                "WinRT pen/highlighter snapshot must follow the smoothing toggle");
            var config = new Ink_Canvas.Ink.WinRT.WinRTInkConfig(
                800, 450, snapshot, 1, 1, new Point(0, 0));
            Check(config.ToInkDrawingAttributes().FitToCurve,
                "WinRT wet attributes must mirror FitToCurve");
            var inkPoints = new List<global::Windows.UI.Input.Inking.InkPoint>
            {
                new global::Windows.UI.Input.Inking.InkPoint(
                    new global::Windows.Foundation.Point(10, 20), 0.5f, 0, 0, 1_000_000),
                new global::Windows.UI.Input.Inking.InkPoint(
                    new global::Windows.Foundation.Point(60, 30), 0.5f, 0, 0, 1_008_000),
                new global::Windows.UI.Input.Inking.InkPoint(
                    new global::Windows.Foundation.Point(110, 20), 0.5f, 0, 0, 1_016_000)
            };
            var dryStroke = Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.CreateStroke(
                inkPoints, snapshot, 1, 1, new Point(0, 0));
            Check(dryStroke.DrawingAttributes.FitToCurve,
                "WinRT dry stroke must keep the same FitToCurve state as the wet stroke");
            settings.RealtimeInk.SmoothingEnabled = false;
            var noSmoothSnapshot = fixture.Window.CaptureWinRTStrokeStyleSnapshot();
            Check(!noSmoothSnapshot.FitToCurve
                  && !new Ink_Canvas.Ink.WinRT.WinRTInkConfig(
                          800, 450, noSmoothSnapshot, 1, 1, new Point(0, 0))
                      .ToInkDrawingAttributes().FitToCurve,
                "WinRT wet/dry style must turn FitToCurve off when smoothing is disabled");

            settings.Canvas.WetInkBackend = WetInkBackend.WpfInkCanvas;
            settings.Canvas.UseWinRTInk = false;
            settings.Input.InputProvider = InkInputProvider.Wpf;
            settings.Input.UseRawInputStack = false;
            settings.Canvas.EnableInkFade = false;
            settings.RealtimeInk.SmoothingEnabled = true;
            Set(fixture.Window, "penType", 0);
            fixture.Canvas.DefaultDrawingAttributes.FitToCurve = false;
            Call(fixture.Window, "SyncNativeCurveSmoothing");
            Check(fixture.Canvas.DefaultDrawingAttributes.FitToCurve,
                "WPF InkCanvas native wet ink must use FitToCurve when smoothing is enabled");

            settings.RealtimeInk.SmoothingEnabled = false;
            Call(fixture.Window, "SyncNativeCurveSmoothing");
            Check(!fixture.Canvas.DefaultDrawingAttributes.FitToCurve,
                "Disabling smoothing must also disable WPF native FitToCurve");

            settings.RealtimeInk.SmoothingEnabled = true;
            settings.Canvas.WetInkBackend = WetInkBackend.WpfCustom;
            Call(fixture.Window, "SyncNativeCurveSmoothing");
            Check(!fixture.Canvas.DefaultDrawingAttributes.FitToCurve,
                "WPF custom wet ink must leave FitToCurve off because RealtimeStrokeModeler owns smoothing");
        }

        private static void WinRTAndWpfStrokeThicknessMatchAcrossTouchMouseAndHardwareStylus()
        {
            var penSimulatedStyle = new Ink_Canvas.Ink.WinRT.WinRTStrokeStyleSnapshot(
                Colors.Black, widthDip: 4.0, heightDip: 4.0,
                isHighlighter: false, ignorePressure: false, tipRectangle: false,
                useVelocityBrushTip: true, isLaser: false, penPressureWidthMode: 0);
            var penConfig = new Ink_Canvas.Ink.WinRT.WinRTInkConfig(
                1920, 1080, penSimulatedStyle, 1.5, 1.5, new Point(0, 0));

            // 1. Wet IgnorePressure rules: zero-pressure touch and mouse stay 1.0x (never 0.25x collapse);
            //    hardware stylus keeps live pressure when PenPressureWidthMode == 0.
            Check(Ink_Canvas.Ink.WinRT.WinRTInkConfig.ResolveWetIgnorePressure(
                    penConfig, global::Windows.Devices.Input.PointerDeviceType.Touch, 0.0f),
                "Zero-pressure touch must set wet IgnorePressure=true so DirectInk does not shrink stroke to 0.25x");
            Check(Ink_Canvas.Ink.WinRT.WinRTInkConfig.ResolveWetIgnorePressure(
                    penConfig, global::Windows.Devices.Input.PointerDeviceType.Touch, 0.5f),
                "Constant 0.5 touch must set wet IgnorePressure=true");
            Check(Ink_Canvas.Ink.WinRT.WinRTInkConfig.ResolveWetIgnorePressure(
                    penConfig, global::Windows.Devices.Input.PointerDeviceType.Mouse, 0.5f),
                "Mouse must set wet IgnorePressure=true");
            Check(!Ink_Canvas.Ink.WinRT.WinRTInkConfig.ResolveWetIgnorePressure(
                    penConfig, global::Windows.Devices.Input.PointerDeviceType.Pen, 0.0f),
                "Hardware stylus with PenPressureWidthMode=0 must keep live wet pressure");

            var penFixedModeConfig = new Ink_Canvas.Ink.WinRT.WinRTInkConfig(
                1920, 1080,
                new Ink_Canvas.Ink.WinRT.WinRTStrokeStyleSnapshot(
                    Colors.Black, 4.0, 4.0, false, false, false, false, false, penPressureWidthMode: 2),
                1.5, 1.5, new Point(0, 0));
            Check(Ink_Canvas.Ink.WinRT.WinRTInkConfig.ResolveWetIgnorePressure(
                    penFixedModeConfig, global::Windows.Devices.Input.PointerDeviceType.Pen, 0.7f),
                "Hardware stylus with PenPressureWidthMode=2 (fixed) must set wet IgnorePressure=true");

            // 2. Dry conversion of zero-pressure touchscreen strokes (the p=0.00~0.00 bug):
            //    a) Simulated brush tip matches InkeysStrokeWidthEstimator using real timestamps (never 0.00!).
            var touchZeroPoints = new List<global::Windows.UI.Input.Inking.InkPoint>();
            for (int i = 0; i < 20; i++)
            {
                touchZeroPoints.Add(new global::Windows.UI.Input.Inking.InkPoint(
                    new global::Windows.Foundation.Point((100 + i * 8) * 1.5, 200 * 1.5),
                    0.0f, 0f, 0f, (ulong)(1_000_000 + i * 8_333)));
            }
            var winrtSimulatedStroke = Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.CreateStroke(
                touchZeroPoints, penSimulatedStyle, 1.5, 1.5, new Point(0, 0));
            var winrtBodyPressures = winrtSimulatedStroke.StylusPoints
                .Take(12).Select(p => p.PressureFactor).ToArray();
            Check(!winrtSimulatedStroke.DrawingAttributes.IgnorePressure
                  && winrtBodyPressures.Min() >= 0.30f
                  && winrtBodyPressures.Max() <= 0.85f
                  && winrtSimulatedStroke.StylusPoints.Last().PressureFactor < winrtBodyPressures[0],
                $"Zero-pressure touch WinRT stroke with simulated brush tip must produce Inkeys width curve (body={winrtBodyPressures.Min():F2}~{winrtBodyPressures.Max():F2}, tail={winrtSimulatedStroke.StylusPoints.Last().PressureFactor:F2})");

            //    b) Single-point zero-pressure touch dot must normalize to 0.5f (1.0x width, not 0.25x).
            var dotStroke = Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.CreateStroke(
                new[] { touchZeroPoints[0] }, penSimulatedStyle, 1.5, 1.5, new Point(0, 0));
            Check(Math.Abs(dotStroke.StylusPoints[0].PressureFactor - 0.5f) < 0.001f,
                $"Single-point zero-pressure touch dot must normalize to 0.5f (actual={dotStroke.StylusPoints[0].PressureFactor})");

            //    c) Fixed-width pen and highlighter with p=0.00 must normalize to 0.5f and IgnorePressure=true.
            var fixedPenStyle = new Ink_Canvas.Ink.WinRT.WinRTStrokeStyleSnapshot(
                Colors.Black, 4.0, 4.0, false, false, false, useVelocityBrushTip: false, isLaser: false);
            var fixedPenStroke = Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.CreateStroke(
                touchZeroPoints, fixedPenStyle, 1.5, 1.5, new Point(0, 0));
            Check(fixedPenStroke.DrawingAttributes.IgnorePressure
                  && fixedPenStroke.StylusPoints.All(p => Math.Abs(p.PressureFactor - 0.5f) < 0.001f),
                "Fixed-width WinRT pen with zero-pressure touch must lock IgnorePressure=true and p=0.5");

            var highlighterStyle = new Ink_Canvas.Ink.WinRT.WinRTStrokeStyleSnapshot(
                Color.FromArgb(128, 255, 255, 0), 10.0, 20.0,
                isHighlighter: true, ignorePressure: true, tipRectangle: true,
                useVelocityBrushTip: false, isLaser: false);
            var highlighterStroke = Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.CreateStroke(
                touchZeroPoints, highlighterStyle, 1.5, 1.5, new Point(0, 0));
            Check(highlighterStroke.DrawingAttributes.IgnorePressure
                  && highlighterStroke.StylusPoints.All(p => Math.Abs(p.PressureFactor - 0.5f) < 0.001f),
                "WinRT highlighter with zero-pressure touch must lock IgnorePressure=true and p=0.5");

            //    d) Real hardware stylus varying pressure is preserved in mode 0 and locked to 1.0x in mode 2.
            var stylusPoints = new List<global::Windows.UI.Input.Inking.InkPoint>();
            for (int i = 0; i < 12; i++)
            {
                float p = 0.2f + i * 0.06f;
                stylusPoints.Add(new global::Windows.UI.Input.Inking.InkPoint(
                    new global::Windows.Foundation.Point((100 + i * 6) * 1.5, 260 * 1.5),
                    p, 0f, 0f, (ulong)(2_000_000 + i * 5_000)));
            }
            var hwStroke = Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.CreateStroke(
                stylusPoints, penSimulatedStyle, 1.5, 1.5, new Point(0, 0));
            Check(!hwStroke.DrawingAttributes.IgnorePressure
                  && !hwStroke.ContainsPropertyData(Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.RealtimeVelocityBrushTipAppliedGuid)
                  && hwStroke.StylusPoints.Min(p => p.PressureFactor) <= 0.21f
                  && hwStroke.StylusPoints.Max(p => p.PressureFactor) >= 0.85f,
                "Hardware stylus varying pressure must be preserved for offline hardware smoothing");

            var hwFixedStroke = Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.CreateStroke(
                stylusPoints,
                new Ink_Canvas.Ink.WinRT.WinRTStrokeStyleSnapshot(
                    Colors.Black, 4.0, 4.0, false, false, false, useVelocityBrushTip: true, isLaser: false, penPressureWidthMode: 2),
                1.5, 1.5, new Point(0, 0));
            Check(hwFixedStroke.DrawingAttributes.IgnorePressure
                  && hwFixedStroke.StylusPoints.All(p => Math.Abs(p.PressureFactor - 0.5f) < 0.001f)
                  && hwFixedStroke.ContainsPropertyData(Ink_Canvas.Ink.WinRT.WinRTStrokeConverter.RealtimeVelocityBrushTipAppliedGuid),
                "Hardware stylus in fixed width mode must lock IgnorePressure=true, p=0.5, and skip simulated tip");
        }

        private static void WinRTEnabledWpfLaserPenUsesSpringModelerSmoothingForTouchAndMouse()
        {
            var settings = TranslationSettings();
            settings.Canvas.UseWinRTInk = true;
            settings.Input.UseRawInputStack = false;
            settings.Input.RawInputSuspendedForWinRTInk = true;
            settings.Input.RawInputRealtimeSmoothing = true;
            settings.Input.RawInputRealtimePrediction = true;
            settings.Canvas.PointerBrushTipMode = 0;
            settings.Canvas.EnableInkFade = true;
            settings.Canvas.InkFadeTime = 1000;
            settings.Canvas.InkFadeSpeedMultiplier = 1.0;

            using var fixture = new Fixture(settings);
            var manager = new InkFadeManager(fixture.Window) { IsEnabled = true };
            Set(fixture.Window, "_inkFadeManager", manager);
            Set(fixture.Window, "penType", 2);
            fixture.Canvas.EditingMode = InkCanvasEditingMode.Ink;

            // Switching to laser pen with WinRT enabled must keep EditingMode=None so manual
            // WPF laser collection (and spring smoothing) owns mouse/stylus/touch input.
            fixture.Window.EnsureRealtimeStylusPipelineBinding();
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                "Laser pen with WinRT enabled must keep InkCanvas.EditingMode=None for manual live laser collection");
            Check(fixture.Window.ShouldUseWpfLaserSpringSmoothing(),
                "WPF laser pen must enable spring smoothing when RawInputRealtimeSmoothing=true even with WinRT enabled");

            // 1. Touch laser stroke: jagged raw samples are resampled and smoothed by RealtimeStrokeModeler.
            var touch = new Contact(701, fixture.Canvas, new Point(100, 200));
            touch.Down();
            Pump();
            var modelers = Field<Dictionary<int, RealtimeStrokeModeler>>(fixture.Window, "_rawModelers");
            Check(modelers.ContainsKey(701),
                "Touch laser stroke must create a RealtimeStrokeModeler when spring smoothing is enabled");

            var rawMoves = new[]
            {
                new Point(130, 212),
                new Point(160, 190),
                new Point(195, 214),
                new Point(230, 196),
                new Point(265, 208)
            };
            foreach (var pt in rawMoves)
            {
                System.Threading.Thread.Sleep(16);
                touch.Move(pt);
                Pump();
            }

            var strokeVisuals = (Dictionary<int, StrokeVisual>)typeof(MainWindow)
                .GetProperty("StrokeVisualList", Members).GetValue(fixture.Window);
            Check(strokeVisuals.TryGetValue(701, out var liveTouchSv) && liveTouchSv.IsLaserStroke,
                "Active touch laser stroke must be tracked as a laser StrokeVisual");
            int countBeforeLift = liveTouchSv.Stroke.StylusPoints.Count;
            Check(countBeforeLift > rawMoves.Length + 2,
                $"Spring modeler must 360Hz-resample touch laser stroke beyond raw sample count (actual={countBeforeLift})");

            touch.Up();
            Pump();

            Check(!modelers.ContainsKey(701),
                "Touch laser stroke must dispose its RealtimeStrokeModeler on lift");
            Check(liveTouchSv.Stroke.ContainsPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid),
                "Committed touch laser stroke must carry RawRealtimeSmoothedGuid");
            Check(fixture.Canvas.EditingMode == InkCanvasEditingMode.None,
                "Committing a laser stroke must keep EditingMode=None for the next mouse/touch laser stroke");

            // 2. Mouse laser stroke (via Begin/Append/Finish helpers & MouseDown/Move/Up path):
            //    verify mouse laser also creates a spring modeler, resamples smoothly, and cleans up.
            var svMouse = (StrokeVisual)Call(fixture.Window, "GetStrokeVisual", -100001);
            Check(svMouse != null && svMouse.IsLaserStroke, "Mouse laser StrokeVisual must be marked IsLaserStroke");
            Call(fixture.Window, "BeginWpfLaserSpringStroke", svMouse, -100001, new Point(300, 300), 0L);
            Check(modelers.ContainsKey(-100001), "Mouse laser stroke must register a RealtimeStrokeModeler");
            for (int i = 1; i <= 5; i++)
            {
                System.Threading.Thread.Sleep(16);
                Call(fixture.Window, "AppendWpfLaserSpringPoint", svMouse, -100001,
                    new Point(300 + i * 28, 300 + (i % 2 == 0 ? 12 : -12)), 0L);
            }
            Check(svMouse.Stroke.StylusPoints.Count > 8,
                $"Mouse laser stroke must be spring-resampled (actual={svMouse.Stroke.StylusPoints.Count})");
            Call(fixture.Window, "FinishWpfLaserSpringStroke", svMouse, -100001);
            Check(!modelers.ContainsKey(-100001)
                  && svMouse.Stroke.ContainsPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid),
                "Mouse laser spring finish must stamp RawRealtimeSmoothedGuid and clean up modeler");

            // 3. Respect RawInputRealtimeSmoothing=false (opt-out cleanly disables spring smoothing).
            settings.Input.RawInputRealtimeSmoothing = false;
            Check(!fixture.Window.ShouldUseWpfLaserSpringSmoothing(),
                "Disabling RawInputRealtimeSmoothing must also disable WPF laser spring smoothing");

            manager.ClearAllFadingStrokes();
        }

        private sealed class ElementContact : TouchDevice
        {
            private readonly UIElement _target;
            private TouchAction _action;
            private bool _active;
            public Point Position { get; set; }
            public ElementContact(int id, UIElement target, Point point) : base(id)
            {
                _target = target;
                Position = point;
            }
            public void Down()
            {
                var source = PresentationSource.FromVisual(_target);
                SetActiveSource(source);
                Activate();
                _active = true;
                _action = TouchAction.Down;
                ReportDown();
            }
            public void Up()
            {
                if (!_active) return;
                _action = TouchAction.Up;
                try { ReportUp(); }
                finally
                {
                    Deactivate();
                    _active = false;
                }
            }
            public override TouchPoint GetTouchPoint(IInputElement relativeTo)
            {
                var root = PresentationSource.FromVisual(_target)?.RootVisual as UIElement ?? _target;
                var point = relativeTo is UIElement element ? root.TranslatePoint(Position, element) : Position;
                return new TouchPoint(this, point, new Rect(point, new Size(8, 8)), _action);
            }
            public override TouchPointCollection GetIntermediateTouchPoints(IInputElement relativeTo) =>
                new TouchPointCollection();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint flags);

        private static bool IsWindowAbove(IntPtr upper, IntPtr lower)
        {
            IntPtr current = lower;
            for (int i = 0; i < 4096; i++)
            {
                current = GetWindow(current, 3);
                if (current == IntPtr.Zero) return false;
                if (current == upper) return true;
            }
            return false;
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        private static extern int GetWindowLongPtr32(IntPtr hWnd, int nIndex);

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
