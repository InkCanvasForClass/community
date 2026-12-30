using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ink_Canvas;
using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using WpfInkCanvas = System.Windows.Controls.InkCanvas;

namespace InkCanvas.Calibration.Tests
{
    internal static class BoardRoamingTests
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static T Field<T>(object target, string name) =>
            (T)target.GetType().GetField(name, Members).GetValue(target);
        private static T Property<T>(object target, string name) =>
            (T)target.GetType().GetProperty(name, Members).GetValue(target);
        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, Members).SetValue(target, value);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethods(Members).Single(method => method.Name == name &&
                method.GetParameters().Length == args.Length).Invoke(target, args);
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        private static void Near(Point actual, Point expected, string message)
        {
            if ((actual - expected).Length > 0.05)
                throw new InvalidOperationException($"{message}: expected {expected}, got {actual}");
        }
        private static void PumpDispatcherFor(TimeSpan duration)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var stop = new System.Windows.Threading.DispatcherTimer(
                System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = duration
            };
            stop.Tick += (_, __) =>
            {
                stop.Stop();
                frame.Continue = false;
            };
            stop.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        private sealed class Contact : TouchDevice
        {
            public Point Position { get; set; }
            public WpfInkCanvas Canvas { get; set; }
            public Contact(int id, Point position) : base(id) => Position = position;
            public override TouchPoint GetTouchPoint(IInputElement relativeTo)
            {
                var point = ReferenceEquals(relativeTo, Canvas) ? InputPoint(Canvas, Position) : Position;
                return new TouchPoint(this, point, new Rect(point, new Size(1, 1)), TouchAction.Move);
            }
            public override TouchPointCollection GetIntermediateTouchPoints(IInputElement relativeTo) =>
                new TouchPointCollection { GetTouchPoint(relativeTo) };
        }

        private static ManipulationDeltaEventArgs ManipulationDeltaFor(WpfInkCanvas canvas, Vector translation)
        {
            var delta = new ManipulationDelta(translation, 0, new Vector(1, 1), new Vector());
            var velocities = new ManipulationVelocities(new Vector(), 0, new Vector());
            var args = (ManipulationDeltaEventArgs)typeof(ManipulationDeltaEventArgs)
                .GetConstructors(Members).Single().Invoke(new object[]
                { null, 0, canvas, new Point(), delta, delta, velocities, false });
            Set(args, "_manipulators", new IManipulator[] { new Contact(1, new Point(100, 100)) });
            return args;
        }

        public static void RunAll()
        {
            int failed = 0;
            foreach (var test in new Action[] { PreviewWithNegativeInk, PreviewWithEmptyVisual, PreviewWithPendingLayout,
                PreviewAfterImmediatePan, PreviewRejectsInvalidBounds, PreviewRetainsTransformedImages,
                PanDefersPointMutation, PanCommitsOneHistory, PanPreservesOriginalTransform,
                PanWithoutMovementHasNoHistory, PanCompletesOnCaptureLoss, PopupJumpBelongsToPan,
                TouchpadMovesInkWithoutChangingTool, TouchpadZoomKeepsAnchor, TouchpadRespectsFrozenPage,
                TouchpadCompletionCommitsHistory, TouchpadHistoryIncludesImagesAndAttributes,
                TouchpadPageSwitchCommitsHistory, TouchpadPanKeepsNavigationVisible, WheelCompatibilityHandlesBothAxes,
                NativeTouchpadInitializesAndDisposes, NativeTouchpadCumulativeTransformBecomesDelta,
                TouchpadPreservesPreviouslyPannedImage, WheelModifiersMapNavigation,
                GpuWheelRefreshUpdatesDryInkSurface,
                TouchpadZoomRefreshesOpenNavigation, SharedMediaTransformPreservesCanvasCoordinates,
                SharedMediaTransformPreservesOtherElements, RoamingContinuesAfterImageTransformFailure,
                RepeatedCanvasTransformsKeepImagesEditable,
                PopupRepeatedPanKeepsInkVisible, PopupNearEdgeExpandsPreview,
                LateManipulationDoesNotStartRoaming, PipelineRebindPreservesRoamingMode,
                DesktopRoamingIsActiveWithoutDisablingBooth, BoothRoamingHighlightIsExclusive,
                BoothRoamingSecondClickOpensMenuAndMovesPreview,
                BoothSelectionSecondClickOpensOptionsMenu,
                BoothGestureMenuReflectsRoamingAndPenModes,
                BoothAnnotationGestureUsesGestureMenu,
                RoamingZoomResumesAfterSingleFingerDropAndCancel,
                BoothDirectTouchZoomResumesAndIgnoresMultiTouchSetting,
                BoothPalmGestureUsesRobustClustersAndClampsJumps,
                BoothRoamingGestureAddsInertiaAfterRelease,
                ShapeAndPenToolbarHighlightsStayInSync, VideoBoothComponentUsesEntryLabelWithoutHighlight,
                GpuPreviewRoamingPanCommitsCompactHistory, GpuPreviewTwoFingerRoamingZoomsAndCommitsHistory,
                GpuPreviewSelectionUsesAndCommitsDeferredTransform,
                BackgroundPaletteLayout, UInkBoardBackgroundAndRestoredInk, UInkBackgroundPatternsRoundTrip,
                UInkTransformUndoThenWriteClearsOldSurface, UInkLargeZoomPreviewSettlesAligned })
            {
                try { test(); Console.WriteLine("PASS Roaming " + test.Method.Name); }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine("FAIL Roaming " + test.Method.Name + ": " + ex.GetBaseException());
                }
            }
            Check(failed == 0, $"Roaming: {failed} failures");
        }

        // Avoid the application's hardware, plugins and background services, but run its actual methods.
        private static MainWindow CreateWindow(bool popupOpen = true)
        {
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            var canvas = new WpfInkCanvas
            {
                Width = 800, Height = 450, Background = Brushes.Transparent,
                EditingMode = InkCanvasEditingMode.None, ClipToBounds = false
            };
            Set(window, "inkCanvas", canvas);
            Set(window, "GridBackgroundCover", new Grid { Background = Brushes.White });
            Set(window, "BoardRoamingPopupContent", new BoardRoamingPopupContent());
            Set(window, "BoardRoamingPopup", new Popup { IsOpen = popupOpen });
            Set(window, "_currentMode", 1);
            Set(window, "_currentToolMode", "roaming");
            Set(window, "_penToolbarButtons", new Dictionary<int, ToolbarImageButton>());
            Set(window, "_currentWhiteboardIndex", 1);
            Set(window, "frozenPages", new bool[101]);
            Set(window, "pageLastUserInkMutationUtc", new DateTime[101]);
            Set(window, "StrokeInitialHistory", new Dictionary<Stroke, StylusPointCollection>());
            Set(window, "timeMachine", new TimeMachine());
            foreach (string name in new[]
                     {
                         "dec", "_boardRoamingContacts", "_boardRoamingContactIds", "_boothTouchContacts", "circles",
                         "_activeTouchStrokeIds", "_activeRealtimeTouchStrokeIds", "_activeRealtimeStylusStrokeIds",
                         "_realtimeBrushTipStates", "_pauseStraightenTimers", "_shapeDrawSessions", "_activeErasers",
                         "_pendingLineEraseStrokes", "_canvasGestureContacts", "_palmContacts", "_rawContacts",
                         "_boothDownTouchIds"
                     })
            {
                var field = typeof(MainWindow).GetField(name, Members);
                field.SetValue(window, Activator.CreateInstance(field.FieldType));
            }
            foreach (var field in typeof(MainWindow).GetFields(Members))
            {
                if (field.GetValue(window) != null || !field.FieldType.IsGenericType) continue;
                var genericType = field.FieldType.GetGenericTypeDefinition();
                if (genericType != typeof(Dictionary<,>)
                    && genericType != typeof(List<>)
                    && genericType != typeof(HashSet<>)) continue;
                field.SetValue(window, Activator.CreateInstance(field.FieldType));
            }
            Set(window, "_boardRoamingPrimaryContactId", -1);
            Set(window, "_boardRoamingWorldBounds", Rect.Empty);
            canvas.Measure(new Size(800, 450));
            canvas.Arrange(new Rect(0, 0, 800, 450));
            canvas.UpdateLayout();
            return window;
        }

        private static void DesktopRoamingIsActiveWithoutDisablingBooth()
        {
            var window = CreateWindow(false);
            Set(window, "_currentMode", 0);
            Set(window, "_currentToolMode", "roaming");
            var property = typeof(MainWindow).GetProperty("IsBoardRoamingMode", Members);
            Check((bool)property.GetValue(window),
                "Desktop annotation roaming mode was rejected by the whiteboard-only guard");

            Set(window, "_isVideoPresenterSpecialMode", true);
            Check(!(bool)property.GetValue(window),
                "Video booth roaming was treated as the whiteboard content-roaming state machine");
        }

        private static void BoothRoamingHighlightIsExclusive()
        {
            var window = CreateWindow(false);
            Set(window, "_isVideoPresenterSpecialMode", true);
            var views = new Dictionary<string, FrameworkElement>();
            Set(window, "_boardToolbarViews", views);

            BoardToolbarButton MakeButton(string id)
            {
                var button = new BoardToolbarButton();
                button.Background = Brushes.Blue;
                button.Foreground = Brushes.Black;
                views[id] = button;
                return button;
            }

            var pen = MakeButton("board.pen");
            var select = MakeButton("board.select");
            var eraser = MakeButton("board.eraser");
            var strokeEraser = MakeButton("board.strokeEraser");
            var shape = MakeButton("board.shape");
            var roaming = MakeButton("board.roaming");

            Call(window, "UpdateBoardRoamingButtonState");
            foreach (var pair in new[]
                     {
                         ("board.pen", pen), ("board.select", select), ("board.eraser", eraser),
                         ("board.strokeEraser", strokeEraser), ("board.shape", shape)
                     })
            {
                Check(ReferenceEquals(pair.Item2.Background, Brushes.Transparent),
                    $"Video booth roaming left the previous {pair.Item1} button highlight active");
            }
            Check(!ReferenceEquals(roaming.Background, Brushes.Transparent),
                "Video booth roaming button did not receive the active highlight");
            Check(ReferenceEquals(roaming.Foreground, Brushes.White)
                  && ReferenceEquals(roaming.IconGeometryDrawing.Brush, Brushes.White),
                "Video booth roaming highlight did not apply the active foreground");

            Set(window, "_currentToolMode", "pen");
            Call(window, "UpdateBoardRoamingButtonState");
            Check(ReferenceEquals(roaming.Background, Brushes.Transparent),
                "Leaving video booth roaming did not clear its highlight");
        }

        private static void BoothRoamingSecondClickOpensMenuAndMovesPreview()
        {
            var window = CreateWindow(false);
            Set(window, "_isVideoPresenterSpecialMode", true);
            Set(window, "_boardToolbarViews", new Dictionary<string, FrameworkElement>());
            AddInk(window, StrokeAt(200, 150));
            var popup = Field<BoardRoamingPopupContent>(window, "BoardRoamingPopupContent");
            var popupHost = Field<Popup>(window, "BoardRoamingPopup");
            popupHost.Child = popup;
            popup.UpdateLayout();
            var inputDevice = Enum.Parse(typeof(BoardRoamingPopupContent)
                .GetNestedType("DragInputDevice", BindingFlags.NonPublic), "Mouse");
            try
            {
                Call(window, "ActivateBoardRoamingMode", true, true);
                Check(popupHost.IsOpen,
                    "Second click on video booth roaming did not open the roaming menu");
                Check(popup.PreviewImageControl.Source is BitmapSource,
                    "Video booth roaming menu opened without a preview bitmap");
                Check(popup.GestureOptionsPanelControl.Visibility == Visibility.Collapsed,
                    "Video booth roaming menu should keep only the overview map and hide gesture toggles");

                double startTranslateX = Field<double>(window, "_boothPreviewTranslateX");
                double startTranslateY = Field<double>(window, "_boothPreviewTranslateY");
                var viewport = Field<Rect>(window, "_boardRoamingViewportInPreview");
                var start = new Point(viewport.X + viewport.Width / 2, viewport.Y + viewport.Height / 2);
                Call(popup, "BeginDrag", start, inputDevice);
                Check(Field<bool>(window, "_isBoardRoamingPopupDragActive"),
                    "Video booth roaming menu viewport drag did not start");
                Call(popup, "MoveDrag", start + new Vector(30, 20));
                Check(Math.Abs(Field<double>(window, "_boothPreviewTranslateX") - startTranslateX) > 0.1
                      && Math.Abs(Field<double>(window, "_boothPreviewTranslateY") - startTranslateY) > 0.1,
                    "Dragging the video booth roaming viewport did not move the preview and ink");
                Call(popup, "EndDrag");
                Check(!Field<bool>(window, "_isBoardRoamingPopupDragActive"),
                    "Video booth roaming viewport drag did not finish on release");
            }
            finally
            {
                Call(popup, "EndDrag");
                popupHost.IsOpen = false;
            }
        }

        private static void BoothAnnotationGestureUsesGestureMenu()
        {
            var previous = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Gesture.IsEnableMultiTouchModeBooth = false;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerTranslateBooth = false;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomBooth = false;
                var window = CreateWindow(false);
                AddInk(window, StrokeAt(200, 150));
                Set(window, "_isVideoPresenterSpecialMode", true);
                Set(window, "_boothCurrentPhotoIndex", -1);
                Set(window, "_currentToolMode", "pen");
                Set(window, "_boothPreviewScale", 1.0);
                Set(window, "VideoPresenterFullCanvasScale", new ScaleTransform(1, 1));
                Set(window, "VideoPresenterFullCanvasTranslate", new TranslateTransform(0, 0));

                Check(!(bool)Call(window, "BeginBoothDirectTouchContact", 1, new Point(100, 100)),
                    "Booth annotation with gestures disabled should not start preview manipulation");

                SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomBooth = true;
                Check(!(bool)Call(window, "BeginBoothDirectTouchContact", 1, new Point(100, 100)),
                    "Booth annotation first finger should not start preview manipulation before the second finger");
                Check((bool)Call(window, "BeginBoothDirectTouchContact", 2, new Point(200, 100)),
                    "Booth annotation did not enable preview pinch when the gesture menu enabled zoom");
                Call(window, "MoveBoothDirectTouchContact", 2, new Point(300, 100));
                double zoomAfterStep = Field<double>(window, "_boothPreviewScale");
                Check(zoomAfterStep > 1.05 && zoomAfterStep < 1.2,
                    $"Booth annotation zoom did not follow the gesture menu with a damped first step: {zoomAfterStep}");
                Call(window, "EndBoothDirectTouchContact", 1);
                Call(window, "EndBoothDirectTouchContact", 2);

                SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomBooth = false;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerTranslateBooth = true;
                Set(window, "_boothPreviewScale", 1.0);
                Set(window, "_boothPreviewTranslateX", 0.0);
                Set(window, "_boothPreviewTranslateY", 0.0);
                Call(window, "ApplyBoothPreviewTransform");
                Call(window, "BeginBoothDirectTouchContact", 3, new Point(100, 100));
                Check((bool)Call(window, "BeginBoothDirectTouchContact", 4, new Point(200, 100)),
                    "Booth annotation did not enable preview pan when the gesture menu enabled translation");
                Call(window, "MoveBoothDirectTouchContact", 4, new Point(250, 100));
                double panAfterStep = Field<double>(window, "_boothPreviewTranslateX");
                Check(Math.Abs(Field<double>(window, "_boothPreviewScale") - 1.0) < 0.001
                      && panAfterStep > 2.0 && panAfterStep < 25.0,
                    $"Booth annotation pan/zoom switches did not follow the gesture menu independently: pan={panAfterStep}");
                Call(window, "EndBoothDirectTouchContact", 3);
                Call(window, "EndBoothDirectTouchContact", 4);
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        private static void BoothSelectionSecondClickOpensOptionsMenu()
        {
            var previous = SettingsManager.Settings;
            Popup selectionPopup = null;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Gesture.UseRectangleSelection = true;
                var window = CreateWindow(false);
                Set(window, "_isVideoPresenterSpecialMode", true);
                Set(window, "_currentToolMode", "select");
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                canvas.EditingMode = InkCanvasEditingMode.Select;
                var selectButton = new BoardToolbarButton();
                Set(window, "_boardToolbarViews",
                    new Dictionary<string, FrameworkElement> { ["board.select"] = selectButton });
                var content = new SelectionOptionsPopupContent();
                var popup = new Popup { Child = content };
                selectionPopup = popup;
                Set(window, "SelectionOptionsPopupContent", content);
                Set(window, "SelectionOptionsPopup", popup);
                Set(window, "RectangleSelectionInputLayer", new System.Windows.Controls.Canvas());
                Set(window, "RectangleSelectionMarquee", new System.Windows.Shapes.Rectangle());

                Call(window, "BoardLassoIcon_Click", null, new RoutedEventArgs());
                Check(popup.IsOpen,
                    "Second click on video booth lasso select did not open the selection options menu");
                Check(content.GestureOptionsPanelControl.Visibility == Visibility.Visible,
                    "Video booth selection menu should match whiteboard and keep selection gesture toggles");
                Check(content.RectangleModeButton.IsEnabled && content.RectangleModeButton.IsChecked == true
                      && content.LassoModeButton.IsChecked != true,
                    "Video booth selection menu did not preserve the configured rectangle selection mode");
                Check((bool)Call(window, "CanUseRectangleSelectionInput"),
                    "Video booth rectangle selection input was still blocked");
            }
            finally
            {
                if (selectionPopup != null) selectionPopup.IsOpen = false;
                SettingsManager.Settings = previous;
            }
        }

        private static void BoothGestureMenuReflectsRoamingAndPenModes()
        {
            var previous = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Gesture.IsEnableMultiTouchModeBooth = false;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerTranslateBooth = true;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomBooth = true;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerRotationBooth = false;
                var window = CreateWindow(false);
                Set(window, "_isVideoPresenterSpecialMode", true);
                var content = new Ink_Canvas.Controls.GesturePopupContent();
                Set(window, "BoardGesturePopupContent", content);
                Set(window, "FloatingBarGesturePopupContent", new Ink_Canvas.Controls.GesturePopupContent());
                Set(window, "_currentToolMode", "roaming");

                Call(window, "RefreshGestureTogglesForCurrentContext");
                Check(content.TwoFingerMoveRowControl.Visibility == Visibility.Collapsed,
                    "Booth roaming should not expose a separate two-finger move switch");
                Check(content.TwoFingerZoomToggle.IsOn && !content.TwoFingerZoomRowControl.IsEnabled,
                    "Booth roaming should force zoom on and disable its switch");
                Check(!content.TwoFingerRotationToggle.IsOn && !content.TwoFingerRotationRow.IsEnabled,
                    "Booth roaming should force rotation off");

                SettingsManager.Settings.Gesture.IsEnableTwoFingerTranslateBooth = false;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomBooth = false;
                Set(window, "_currentToolMode", "pen");
                Call(window, "RefreshGestureTogglesForCurrentContext");
                Check(content.TwoFingerMoveRowControl.Visibility == Visibility.Visible
                      && content.TwoFingerMoveRowControl.IsEnabled,
                    "Booth pen mode did not restore the gesture menu move switch");
                Check(!content.TwoFingerTranslateToggle.IsOn && !content.TwoFingerZoomToggle.IsOn
                      && content.TwoFingerZoomRowControl.IsEnabled,
                    "Booth pen mode did not follow the gesture menu translate/zoom settings");
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        private static void ShapeAndPenToolbarHighlightsStayInSync()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Appearance.Theme = 0;
                var window = CreateWindow(false);
                Set(window, "_isVideoPresenterSpecialMode", false);
                Set(window, "FloatBarForegroundColor", Color.FromRgb(24, 24, 27));
                var views = new Dictionary<string, FrameworkElement>();
                Set(window, "_boardToolbarViews", views);

                BoardToolbarButton MakeButton(string id)
                {
                    var button = new BoardToolbarButton();
                    button.Background = Brushes.Blue;
                    button.Foreground = Brushes.Black;
                    views[id] = button;
                    return button;
                }

                var pen = MakeButton("board.pen");
                var select = MakeButton("board.select");
                var eraser = MakeButton("board.eraser");
                var shape = MakeButton("board.shape");
                var floatingShape = new ToolbarImageButton();
                Set(window, "<ShapeDrawFloatingBarBtn>k__BackingField", floatingShape);

                Set(window, "_currentToolMode", "shape");
                Call(window, "HideSubPanels", "shape", false, false);
                Check(!ReferenceEquals(shape.Background, Brushes.Transparent)
                      && ReferenceEquals(pen.Background, Brushes.Transparent)
                      && ReferenceEquals(select.Background, Brushes.Transparent)
                      && ReferenceEquals(eraser.Background, Brushes.Transparent),
                    "Shape mode did not move the board toolbar highlight to the shape button");
                Color? floatingShapeColor = (floatingShape.Icon.Brush as SolidColorBrush)?.Color;
                Check(floatingShapeColor == Color.FromRgb(37, 99, 235),
                    "Shape mode did not highlight the floating toolbar shape icon: "
                    + $"color={floatingShapeColor}, redStyle={Ink_Canvas.Controls.Toolbar.FloatingToolbar.ToolbarRegistry.GetUseRedStyle(floatingShape)}, "
                    + $"theme={SettingsManager.Settings.Appearance.Theme}");

                Set(window, "_currentToolMode", "pen");
                Call(window, "HideSubPanels", "pen", false, false);
                Check(!ReferenceEquals(pen.Background, Brushes.Transparent)
                      && ReferenceEquals(shape.Background, Brushes.Transparent),
                    "Restoring pen mode did not move the board toolbar highlight away from shape");
                Check((floatingShape.Icon.Brush as SolidColorBrush)?.Color == Color.FromRgb(24, 24, 27),
                    "Restoring pen mode left the floating toolbar shape icon highlighted");
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void VideoBoothComponentUsesEntryLabelWithoutHighlight()
        {
            var window = CreateWindow(false);
            var button = new BoardToolbarButton();
            var videoBoothLabel = Ink_Canvas.Properties.Strings.GetStringOrFallback("Board_VideoBooth", "视频展台");
            var backLabel = Ink_Canvas.Properties.Strings.GetStringOrFallback("Booth_BackToWhiteboard", "回到白板");

            Set(window, "_isVideoPresenterSpecialMode", true);
            Set(window, "_boothOpenedFromWhiteboardToolbar", false);
            Ink_Canvas.Controls.Toolbar.BoardToolbar.Items.BoardVideoBoothToolItem.UpdateState(button, window);
            Check(button.Label == backLabel
                  && ReferenceEquals(button.Background, Brushes.Transparent),
                "Active video booth entry must show Back to Whiteboard without an active highlight");

            Set(window, "_boothOpenedFromWhiteboardToolbar", true);
            Ink_Canvas.Controls.Toolbar.BoardToolbar.Items.BoardVideoBoothToolItem.UpdateState(button, window);
            Check(button.Label == backLabel
                  && ReferenceEquals(button.Background, Brushes.Transparent),
                "Whiteboard video booth entry must show Back to Whiteboard without an active highlight");

            Set(window, "_isVideoPresenterSpecialMode", false);
            Set(window, "_boothOpenedFromWhiteboardToolbar", false);
            Ink_Canvas.Controls.Toolbar.BoardToolbar.Items.BoardVideoBoothToolItem.UpdateState(button, window);
            Check(button.Label == videoBoothLabel
                  && ReferenceEquals(button.Background, Brushes.Transparent),
                "Inactive video booth component must keep its normal label and transparent background");
        }

        private static void GpuPreviewRoamingPanCommitsCompactHistory()
        {
            var previousSettings = SettingsManager.Settings;
            bool previousSoftware = Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer;
            try
            {
                SettingsManager.Settings = new Settings();
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                var window = CreateWindow(false);
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                var stroke = StrokeAt(100, 100);
                canvas.Strokes.Add(stroke);
                using var host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
                Check(host != null && host.IsActive, "GPU host failed to attach to roaming test canvas");
                Set(window, "_gpuInkHost", host);
                host.FlushNow();

                Call(window, "BeginBoardRoaming", InputPoint(canvas, new Point(100, 100)));
                Check(Field<bool>(window, "_boardRoamingGpuPreviewActive"),
                    "GPU roaming should use deferred preview");
                Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(130, 120)));
                host.FlushPendingIfNotBatched();
                Near(stroke.StylusPoints[0].ToPoint(), new Point(100, 100),
                    "Roaming preview mutated stroke points before release");
                Call(window, "EndBoardRoaming");
                Near(stroke.StylusPoints[0].ToPoint(), new Point(130, 120),
                    "Roaming release did not commit translated stroke");

                var tm = Field<TimeMachine>(window, "timeMachine");
                var history = tm.ExportTimeMachineHistory();
                Check(history.Length == 1 && history[0].HasAffineTransform,
                    "Roaming pan must create one compact affine undo entry");
                Call(window, "ApplyHistoryToCanvas", tm.Undo(), null, null);
                Near(stroke.StylusPoints[0].ToPoint(), new Point(100, 100),
                    "Roaming pan undo did not restore original position");
                Call(window, "ApplyHistoryToCanvas", tm.Redo(), null, null);
                Near(stroke.StylusPoints[0].ToPoint(), new Point(130, 120),
                    "Roaming pan redo did not restore translated position");
            }
            finally
            {
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void GpuPreviewTwoFingerRoamingZoomsAndCommitsHistory()
        {
            var previousSettings = SettingsManager.Settings;
            bool previousSoftware = Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomRoaming = true;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerRotationRoaming = false;
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                var window = CreateWindow(false);
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                var stroke = new Stroke(
                    new StylusPointCollection { new StylusPoint(300, 300, 0.5f), new StylusPoint(340, 300, 0.5f) },
                    new DrawingAttributes { Color = Colors.Black, Width = 4, Height = 4, IgnorePressure = true });
                canvas.Strokes.Add(stroke);
                using var host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
                Check(host != null && host.IsActive, "GPU host failed to attach to two-finger roaming test canvas");
                Set(window, "_gpuInkHost", host);
                host.FlushNow();

                Call(window, "BeginBoardRoamingTwoFingerGesture");
                Check(Field<bool>(window, "_boardRoamingGpuPreviewTwoFinger"),
                    "Two-finger GPU roaming should use deferred preview");
                Call(window, "ApplyBoardRoamingTwoFingerGesture",
                    new Point(300, 300), new Point(500, 300), new Point(260, 310), new Point(560, 310));
                host.FlushPendingIfNotBatched();
                Near(stroke.StylusPoints[0].ToPoint(), new Point(300, 300),
                    "Two-finger roaming preview mutated stroke points before release");
                Check(Math.Abs(stroke.DrawingAttributes.Width - 4) < 0.01,
                    "Two-finger roaming preview mutated stroke width before release");

                Call(window, "EndBoardRoamingTwoFingerGesture");
                Near(stroke.StylusPoints[0].ToPoint(), new Point(260, 310),
                    "Two-finger roaming release did not commit zoom and translation");
                Near(stroke.StylusPoints[1].ToPoint(), new Point(320, 310),
                    "Two-finger roaming release did not scale second point");
                Check(Math.Abs(stroke.DrawingAttributes.Width - 6) < 0.01,
                    $"Two-finger roaming release did not scale stroke width, width={stroke.DrawingAttributes.Width}");

                var tm = Field<TimeMachine>(window, "timeMachine");
                var history = tm.ExportTimeMachineHistory();
                Check(history.Length == 1 && history[0].HasAffineTransform && history[0].AffineAfterPoints != null,
                    "Two-finger roaming gesture must create one compact affine undo entry");
                Call(window, "ApplyHistoryToCanvas", tm.Undo(), null, null);
                Near(stroke.StylusPoints[0].ToPoint(), new Point(300, 300),
                    "Two-finger roaming undo did not restore ink points");
                Check(Math.Abs(stroke.DrawingAttributes.Width - 4) < 0.01,
                    "Two-finger roaming undo did not restore ink width");
                Call(window, "ApplyHistoryToCanvas", tm.Redo(), null, null);
                Near(stroke.StylusPoints[0].ToPoint(), new Point(260, 310),
                    "Two-finger roaming redo did not restore ink points");
                Check(Math.Abs(stroke.DrawingAttributes.Width - 6) < 0.01,
                    "Two-finger roaming redo did not restore ink width");
            }
            finally
            {
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void GpuPreviewSelectionUsesAndCommitsDeferredTransform()
        {
            var previousSettings = SettingsManager.Settings;
            bool previousSoftware = Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomOnSelection = true;
                SettingsManager.Settings.Gesture.IsEnableTwoFingerRotationOnSelection = true;
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                var window = CreateWindow(false);
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                canvas.Width = 1280;
                canvas.Height = 720;
                canvas.Measure(new Size(1280, 720));
                canvas.Arrange(new Rect(0, 0, 1280, 720));
                Set(window, "ImageSelectionOverlay", new ImageSelectionOverlay { Visibility = Visibility.Collapsed });
                Set(window, "SelectedInkHighlightLayer", new VisualCanvas { Visibility = Visibility.Collapsed });
                Set(window, "_selectedElements", new HashSet<FrameworkElement>());
                Set(window, "_strokeTransformInitialPoints", new Dictionary<Stroke, StylusPointCollection>());
                Set(window, "_strokeTransformInitialAttributes", new Dictionary<Stroke, DrawingAttributes>());
                Set(window, "_elementInitialStates",
                    new Dictionary<FrameworkElement, MainWindow.ElementTransformSnapshot>());

                var stroke = new Stroke(new StylusPointCollection
                {
                    new StylusPoint(100, 100, 0.4f),
                    new StylusPoint(260, 140, 0.4f)
                }, new DrawingAttributes { Color = Colors.Blue, Width = 4, Height = 4, IgnorePressure = true });
                canvas.Strokes.Add(stroke);
                canvas.Select(new StrokeCollection { stroke });
                using var host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
                Check(host != null && host.IsActive, "GPU host failed to attach to selection test canvas");
                Set(window, "_gpuInkHost", host);
                host.FlushNow();
                window.UpdateCompositeSelectionOverlay();

                var initialPoints = stroke.StylusPoints.Clone();
                double initialWidth = stroke.DrawingAttributes.Width;
                window.PrepareCompositeTransformBaseline();
                Call(window, "BeginCompositeSelectionPreview");
                Check(Field<bool>(window, "_selectionPreviewSessionActive") && host.IsSelectionPreviewActive,
                    "Selection gesture did not switch to deferred GPU preview");

                Call(window, "ApplySelectionTwoFingerTransform",
                    new Vector(20, 10), 2.0, 30.0, new Point(180, 120));
                window.MoveCompositeSelection(new Vector(6, -3));
                Near(stroke.StylusPoints[0].ToPoint(), initialPoints[0].ToPoint(),
                    "Deferred selection preview mutated points before commit");
                Check(Math.Abs(stroke.DrawingAttributes.Width - initialWidth) < 0.01,
                    "Deferred selection preview mutated stroke width before commit");

                Call(window, "CommitCompositeTransformHistory");
                Check(host.IsSelectionPreviewHeld,
                    "Selection commit must keep the cached preview visible");
                Check(Math.Abs(stroke.StylusPoints[0].X - initialPoints[0].X) > 10
                      || Math.Abs(stroke.StylusPoints[0].Y - initialPoints[0].Y) > 10,
                    "Selection commit did not write the accumulated transform to the stroke");
                Check(stroke.DrawingAttributes.Width > initialWidth + 1,
                    $"Selection commit did not scale stroke width: {initialWidth}->{stroke.DrawingAttributes.Width}");

                var tm = Field<TimeMachine>(window, "timeMachine");
                var history = tm.ExportTimeMachineHistory();
                Check(history.Length == 1 && history[0].CommitType == TimeMachineHistoryType.Manipulation,
                    "Deferred selection gesture must commit one manipulation history entry");
                Call(window, "ApplyHistoryToCanvas", tm.Undo(), null, null);
                Near(stroke.StylusPoints[0].ToPoint(), initialPoints[0].ToPoint(),
                    "Selection undo did not restore the original point");
                Check(Math.Abs(stroke.DrawingAttributes.Width - initialWidth) < 0.01,
                    "Selection undo did not restore the original stroke width");
                var highlightVisual = Field<DrawingVisual>(window, "_selectedInkHighlightVisual");
                Check(highlightVisual == null || highlightVisual.Transform == null
                      || highlightVisual.Transform.Value.IsIdentity,
                    "Selection undo left the highlight visual at the transformed position");
                var restoredBox = (Rect)Call(window, "GetOrientedSelectionScreenBounds");
                var restoredStrokeBounds = stroke.GetBounds();
                Check(Math.Abs(restoredBox.Left - restoredStrokeBounds.Left) < 1.5
                      && Math.Abs(restoredBox.Top - restoredStrokeBounds.Top) < 1.5
                      && Math.Abs(restoredBox.Width - restoredStrokeBounds.Width) < 1.5
                      && Math.Abs(restoredBox.Height - restoredStrokeBounds.Height) < 1.5,
                    $"Selection undo left a stale oriented box: box={restoredBox}, stroke={restoredStrokeBounds}");
            }
            finally
            {
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void UInkBoardBackgroundAndRestoredInk()
        {
            var previousSettings = SettingsManager.Settings;
            bool previousSoftware = Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Canvas.UsingWhiteboard = true;
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                var scenario = CreateEmptyMemoryScenario();
                var blue = Color.FromRgb(24, 92, 210);
                var green = Color.FromRgb(22, 41, 36);
                var strokes = new StrokeCollection
                {
                    StrokeAt(240, 220),
                    StrokeAt(500, 360)
                };
                scenario.Canvas.Strokes.Add(strokes);
                scenario.History.CommitStrokeUserInputHistory(strokes);
                var history = scenario.History.ExportTimeMachineHistory();
                var board = Field<Array>(scenario.Window, "_uinkBoard");
                var slot = Activator.CreateInstance(board.GetType().GetElementType(), true);
                var slotType = slot.GetType();
                slotType.GetField("Imported", Members).SetValue(slot, true);
                slotType.GetField("Pending", Members).SetValue(slot, null);
                slotType.GetField("SavedHistory", Members).SetValue(slot, history);
                slotType.GetField("Background", Members).SetValue(slot,
                    new Ink_Canvas.UInk.UInkBackground
                    {
                        Color = new Ink_Canvas.UInk.UInkColor { Fallback = 0x162924 }
                    });
                board.SetValue(slot, 1);
                Field<TimeMachineHistory[][]>(scenario.Window, "TimeMachineHistories")[1] = history;
                Set(scenario.Window, "_boardResources", null);
                Set(scenario.Window, "_boardToolbarViews", new Dictionary<string, FrameworkElement>());
                Field<Grid>(scenario.Window, "GridBackgroundCover").Background =
                    new SolidColorBrush(blue);
                scenario.Host.FlushNow();
                scenario.Host.WarmPreviewCache();

                Call(scenario.Window, "SaveStrokes", false);
                var savedBackground = slotType.GetField("Background", Members).GetValue(slot);
                var savedBackgroundColor = savedBackground.GetType().GetField("Color", Members)
                    .GetValue(savedBackground);
                uint savedColor = (uint)savedBackgroundColor.GetType().GetField("Fallback", Members)
                    .GetValue(savedBackgroundColor);
                Check(savedColor == (uint)(blue.R << 16 | blue.G << 8 | blue.B),
                    $"UInk page save did not retain the live blue background, got #{savedColor:X6}");

                Call(scenario.Window, "ClearStrokes", true);
                Field<Grid>(scenario.Window, "GridBackgroundCover").Background =
                    new SolidColorBrush(green);
                Call(scenario.Window, "RestoreStrokes", false, true);

                var restoredBrush = Field<Grid>(scenario.Window, "GridBackgroundCover").Background as SolidColorBrush;
                Check(restoredBrush != null && restoredBrush.Color == blue,
                    $"Restoring the UInk whiteboard page reverted the background to {restoredBrush?.Color}");
                Check(scenario.Canvas.Strokes.Count == 2,
                    "Restoring the UInk whiteboard page did not restore its strokes");
                byte[] pixels = scenario.Host.ReadBackPixels();
                Check(pixels != null && pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 0),
                    "Restored UInk ink stayed invisible until a later gesture");
                byte[] snapshot = scenario.Host.RenderPreviewSnapshotPixels(
                    scenario.Canvas.ActualWidth, scenario.Canvas.ActualHeight);
                Check(snapshot != null
                      && snapshot.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 0),
                    "Restored UInk ink was rendered in the engine but missing from the WPF visual");
                scenario.Host.Dispose();

                string sample = Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Downloads", "132600507_25454c3f.uink");
                if (File.Exists(sample))
                {
                    var imported = CreateEmptyMemoryScenario();
                    LoadMemoryScenario(imported, sample);
                    var importedBoard = Field<Array>(imported.Window, "_uinkBoard");
                    var importedSlot = importedBoard.GetValue(1);
                    var importedSlotType = importedSlot.GetType();
                    importedSlotType.GetField("Background", Members).SetValue(importedSlot,
                        new Ink_Canvas.UInk.UInkBackground
                        {
                            Color = new Ink_Canvas.UInk.UInkColor { Fallback = 0x162924 }
                        });
                    Set(imported.Window, "_boardToolbarViews", new Dictionary<string, FrameworkElement>());
                    Field<Grid>(imported.Window, "GridBackgroundCover").Background =
                        new SolidColorBrush(blue);
                    Call(imported.Window, "SaveStrokes", false);
                    Call(imported.Window, "ClearStrokes", true);
                    Field<Grid>(imported.Window, "GridBackgroundCover").Background =
                        new SolidColorBrush(green);
                    Call(imported.Window, "RestoreStrokes", false, true);
                    var importedBrush =
                        Field<Grid>(imported.Window, "GridBackgroundCover").Background as SolidColorBrush;
                    Check(importedBrush?.Color == blue,
                        "Imported UInk page lost its blue background after whiteboard exit/re-entry");
                    byte[] importedPixels = imported.Host.ReadBackPixels();
                    Check(importedPixels != null
                          && importedPixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 0),
                        "Imported UInk strokes were blank after whiteboard exit/re-entry");
                    byte[] importedSnapshot = imported.Host.RenderPreviewSnapshotPixels(
                        imported.Canvas.ActualWidth, imported.Canvas.ActualHeight);
                    Check(importedSnapshot != null
                          && importedSnapshot.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 0),
                        "Imported UInk strokes stayed hidden on the WPF visual until a gesture");
                    imported.Host.Dispose();
                }
            }
            finally
            {
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void UInkTransformUndoThenWriteClearsOldSurface()
        {
            var previousSettings = SettingsManager.Settings;
            bool previousSoftware = Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer;
            try
            {
                SettingsManager.Settings = new Settings();
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                var scenario = CreateEmptyMemoryScenario();
                var original = new Stroke(new StylusPointCollection
                {
                    new StylusPoint(180, 180, 0.5f),
                    new StylusPoint(320, 220, 0.5f)
                }, new DrawingAttributes { Color = Colors.Red, Width = 12, Height = 12, IgnorePressure = true });
                scenario.Canvas.Strokes.Add(original);
                scenario.History.CommitStrokeUserInputHistory(new StrokeCollection { original });
                scenario.Host.FlushNow();

                Call(scenario.Window, "BeginExternalCanvasGestureHistory");
                var matrix = Matrix.Identity;
                matrix.ScaleAt(1.4, 1.4, 250, 200);
                matrix.RotateAt(35, 250, 200);
                matrix.Translate(620, 260);
                Call(scenario.Window, "ApplyCanvasGestureTransformation",
                    matrix, new Vector(1.4, 1.4), true, null);
                Call(scenario.Window, "CommitExternalCanvasGestureHistory");
                var transformedStart = original.StylusPoints[0].ToPoint();
                scenario.Host.FlushNow();

                var undo = scenario.History.Undo();
                scenario.Window.ApplyHistoryToCanvas(undo);
                scenario.Canvas.Dispatcher.Invoke(
                    new Action(() => { }),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                var added = new Stroke(new StylusPointCollection
                {
                    new StylusPoint(720, 520, 0.5f),
                    new StylusPoint(900, 580, 0.5f)
                }, new DrawingAttributes { Color = Colors.Blue, Width = 10, Height = 10, IgnorePressure = true });
                scenario.Canvas.Strokes.Add(added);
                scenario.History.CommitStrokeUserInputHistory(new StrokeCollection { added });
                scenario.Canvas.Dispatcher.Invoke(
                    new Action(() => { }),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                scenario.Host.FlushNow();

                byte[] pixels = scenario.Host.ReadBackPixels();
                int width = scenario.Host.Engine.PixelWidth;
                int height = scenario.Host.Engine.PixelHeight;
                Check(pixels != null && width > 0 && height > 0, "GPU readback failed after undo and write");
                double scaleX = width / Math.Max(1.0, scenario.Canvas.ActualWidth);
                double scaleY = height / Math.Max(1.0, scenario.Canvas.ActualHeight);
                byte AlphaAt(Point p)
                {
                    int x = Math.Clamp((int)Math.Round(p.X * scaleX), 0, width - 1);
                    int y = Math.Clamp((int)Math.Round(p.Y * scaleY), 0, height - 1);
                    return pixels[(y * width + x) * 4 + 3];
                }
                Check(AlphaAt(transformedStart) == 0,
                    $"Undo left stale transformed ink at {transformedStart}");
                Check(AlphaAt(new Point(250, 200)) > 0,
                    "Undo did not restore the original stroke on the GPU surface");
                Check(AlphaAt(new Point(810, 550)) > 0,
                    "The post-undo stroke was not painted on the exact GPU surface");
                scenario.Host.Dispose();

                string sample = Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Downloads", "132600507_25454c3f.uink");
                if (File.Exists(sample))
                {
                    var imported = CreateEmptyMemoryScenario();
                    LoadMemoryScenario(imported, sample);
                    byte[] beforeTransform = imported.Host.ReadBackPixels();
                    Call(imported.Window, "BeginExternalCanvasGestureHistory");
                    var importedMatrix = Matrix.Identity;
                    importedMatrix.ScaleAt(1.12, 1.12, 960, 540);
                    importedMatrix.RotateAt(8, 960, 540);
                    importedMatrix.Translate(90, -45);
                    Call(imported.Window, "ApplyCanvasGestureTransformation",
                        importedMatrix, new Vector(1.12, 1.12), true, null);
                    Call(imported.Window, "CommitExternalCanvasGestureHistory");
                    imported.Host.FlushNow();
                    var importedUndo = imported.History.Undo();
                    imported.Window.ApplyHistoryToCanvas(importedUndo);
                    imported.Canvas.Dispatcher.Invoke(
                        new Action(() => { }),
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    imported.Host.FlushNow();
                    byte[] afterUndo = imported.Host.ReadBackPixels();
                    int mismatch = 0;
                    for (int i = 0; i < beforeTransform.Length; i++)
                    {
                        int channel = i % 4;
                        if (channel == 3 && Math.Abs(beforeTransform[i] - afterUndo[i]) > 12)
                            mismatch++;
                    }
                    Check(mismatch <= 64,
                        $"UInk transform undo left {mismatch} stale surface pixels");
                    var postUndo = new Stroke(new StylusPointCollection
                    {
                        new StylusPoint(1100, 700, 0.5f),
                        new StylusPoint(1250, 740, 0.5f)
                    }, new DrawingAttributes
                    {
                        Color = Colors.Blue, Width = 14, Height = 14, IgnorePressure = true
                    });
                    imported.Canvas.Strokes.Add(postUndo);
                    imported.History.CommitStrokeUserInputHistory(new StrokeCollection { postUndo });
                    imported.Host.FlushNow();
                    byte[] afterWrite = imported.Host.ReadBackPixels();
                    int afterMismatch = 0;
                    for (int i = 0; i < beforeTransform.Length; i++)
                        if (Math.Abs(beforeTransform[i] - afterWrite[i]) > 12)
                            afterMismatch++;
                    Check(afterMismatch > 0,
                        "Writing after imported-page undo did not update the GPU surface");
                    imported.Host.Dispose();
                }
            }
            finally
            {
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void UInkBackgroundPatternsRoundTrip()
        {
            var previousSettings = SettingsManager.Settings;
            bool previousSoftware = Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer;
            UInkMemoryScenario scenario = null;
            string tempDirectory = null;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Canvas.UsingWhiteboard = true;
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                scenario = CreateEmptyMemoryScenario();
                var content = new BackgroundPalettePopupContent();
                Set(scenario.Window, "BackgroundPalettePopupContent", content);
                Set(scenario.Window, "_boardToolbarViews", new Dictionary<string, FrameworkElement>());
                Set(scenario.Window, "_boardResources", null);

                string fixture = Path.Combine(AppContext.BaseDirectory,
                    "TestData", "UInk", "v11", "basic-appearance.uink");
                var read = Ink_Canvas.UInk.UInkReader.Read(fixture,
                    new Ink_Canvas.UInk.UInkReadOptions { MaterializeContent = false });
                var projection = Ink_Canvas.UInk.UInkPageProjection.Build(read, 1, 1, null,
                    Ink_Canvas.UInk.UInkConversion.BlockToStroke);
                int pageCount = projection.Pages.Count;
                Set(scenario.Window, "_whiteboardTotalCount", pageCount);
                Call(scenario.Window, "IndexUInkWhiteboard", projection, pageCount, new DpiScale(1, 1));
                Call(scenario.Window, "RestoreStrokes", false, true);

                var board = Field<Array>(scenario.Window, "_uinkBoard");
                var slot = board.GetValue(1);
                var slotType = slot.GetType();
                var importedBackground = slotType.GetField("Background", Members).GetValue(slot);
                int importedPattern = (int)importedBackground.GetType().GetField("Pattern", Members)
                    .GetValue(importedBackground);
                var importedColor = importedBackground.GetType().GetField("Color", Members)
                    .GetValue(importedBackground);
                uint importedRgb = (uint)importedColor.GetType().GetField("Fallback", Members)
                    .GetValue(importedColor);
                Check(importedPattern == 1 && importedRgb == 16447472,
                    $"Imported dotted UInk background was not retained: pattern={importedPattern}, rgb=#{importedRgb:X6}");
                Check(Field<Grid>(scenario.Window, "GridBackgroundCover").Background is DrawingBrush,
                    "Imported dotted UInk background was rendered as a solid color");
                Check(scenario.Canvas.Strokes.Count > 0,
                    "Imported appearance fixture did not install its strokes");

                Call(scenario.Window, "LoadCustomBackgroundColor", false);
                Check(content.DotsPatternBtn.IsChecked == true,
                    "Opening the background menu did not select the imported dotted style");
                Check(content.ColorPreview.Background is DrawingBrush,
                    "Background palette preview did not show the dotted style");
                Check(content.PresetButtons.Count == 6,
                    $"Background palette exposed {content.PresetButtons.Count} preset colors instead of 6");
                var navyPreset = content.PresetButtons.Single(button => Equals(button.Tag, "#172A46"));
                var ivoryPreset = content.PresetButtons.Single(button => Equals(button.Tag, "#F5F1E6"));
                Check(content.PresetButtons.All(button => button.IsChecked != true),
                    "Imported custom RGB background incorrectly selected a quick preset");
                Check(content.SolidPatternPreview.Background is SolidColorBrush solidPreview
                      && solidPreview.Color == BackgroundPatternVisual.ColorFromRgb(importedRgb),
                    "Background style previews did not use the imported background color");
                var dotsPreview = content.DotsPatternPreview.Background as DrawingBrush;
                var gridPreview = content.GridPatternPreview.Background as DrawingBrush;
                Check(dotsPreview?.Viewport.Width == BackgroundPatternVisual.PatternStep
                      && dotsPreview.Viewport.Height == BackgroundPatternVisual.PatternStep
                      && gridPreview?.Viewport.Width == BackgroundPatternVisual.PatternStep
                      && gridPreview.Viewport.Height == BackgroundPatternVisual.PatternStep,
                    "Background style previews did not use the shared 24 DIP tile size");
                var detailBrush = (dotsPreview.Drawing as DrawingGroup)?.Children
                    .OfType<GeometryDrawing>().LastOrDefault()?.Brush as SolidColorBrush;
                Check(detailBrush?.Color.A == BackgroundPatternVisual.PatternDetailAlpha,
                    $"Dotted preview detail alpha was {detailBrush?.Color.A}, expected {BackgroundPatternVisual.PatternDetailAlpha}");
                Check(Field<Grid>(scenario.Window, "GridBackgroundCover").Background is DrawingBrush,
                    "Opening the background menu overwrote the imported dotted page with a solid color");

                Call(scenario.Window, "BackgroundColorPresetBtn_Click", ivoryPreset,
                    new RoutedEventArgs());
                Check(SettingsManager.Settings.Canvas.CustomBackgroundColor == "#F5F1E6"
                      && SettingsManager.Settings.Canvas.CustomBackgroundPattern == 1
                      && ivoryPreset.IsChecked == true,
                    "Quick background preset did not apply immediately while preserving the pattern: " +
                    $"color={SettingsManager.Settings.Canvas.CustomBackgroundColor}, " +
                    $"pattern={SettingsManager.Settings.Canvas.CustomBackgroundPattern}, " +
                    $"checked={ivoryPreset.IsChecked}");
                Call(scenario.Window, "BackgroundColorPresetBtn_Click", navyPreset,
                    new RoutedEventArgs());
                Check(SettingsManager.Settings.Canvas.CustomBackgroundColor == "#172A46"
                      && navyPreset.IsChecked == true,
                    "Quick background preset did not update the selected swatch");

                content.SetBackgroundPattern(99);
                Check(content.SolidPatternBtn.IsChecked == true
                      && content.DotsPatternBtn.IsChecked != true
                      && content.GridPatternBtn.IsChecked != true,
                    "Unknown UInk background patterns must select solid instead of clamping to grid");

                Call(scenario.Window, "BackgroundPatternBtn_Click", content.GridPatternBtn,
                    new RoutedEventArgs());
                Check(Property<int>(scenario.Window, "CustomBackgroundPattern") == 2
                      && content.GridPatternBtn.IsChecked == true,
                    "Selecting the grid style did not update the background palette state");
                Check(SettingsManager.Settings.Canvas.CustomBackgroundPattern == 2
                      && Field<Grid>(scenario.Window, "GridBackgroundCover").Background is DrawingBrush,
                    "Selecting a previewed style did not apply immediately");
                Check(content.ColorPreview.Background is DrawingBrush,
                    "Background palette preview did not update to the grid style");
                Call(scenario.Window, "ApplyBackgroundColorBtn_Click", content.ApplyBtn,
                    new RoutedEventArgs());
                Check(SettingsManager.Settings.Canvas.CustomBackgroundPattern == 2,
                    "Applying a patterned background did not persist the selected pattern");
                Check(Field<Grid>(scenario.Window, "GridBackgroundCover").Background is DrawingBrush,
                    "Applying the grid style did not render a patterned background");

                Call(scenario.Window, "SaveStrokes", false);
                var savedBackground = slotType.GetField("Background", Members).GetValue(slot);
                int savedPattern = (int)savedBackground.GetType().GetField("Pattern", Members)
                    .GetValue(savedBackground);
                Check(savedPattern == 2,
                    $"Saving the UInk page did not retain its grid pattern: {savedPattern}");

                Call(scenario.Window, "ClearStrokes", true);
                Field<Grid>(scenario.Window, "GridBackgroundCover").Background = Brushes.Green;
                Call(scenario.Window, "RestoreStrokes", false, true);
                Check(Field<Grid>(scenario.Window, "GridBackgroundCover").Background is DrawingBrush,
                    "Restoring the UInk page lost its patterned background");

                tempDirectory = Path.Combine(Path.GetTempPath(),
                    "InkCanvas-background-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDirectory);
                string savedPath = Path.Combine(tempDirectory, "roundtrip.uink");
                Set(scenario.Window, "_boardResources", null);
                Call(scenario.Window, "SaveStrokes", false);
                var captured = (Ink_Canvas.UInk.UInkCaptureContext)Call(scenario.Window, "CaptureUInk");
                try { captured.Save(savedPath, false); }
                finally { captured.ReleaseResources(); }
                var roundtrip = Ink_Canvas.UInk.UInkReader.Read(savedPath);
                var roundtripBackground = roundtrip.Document.Canvases
                    .Single(record => record.Canvas.PageIndex == 0).Canvas.Background;
                Check(roundtripBackground?.Pattern == 2 && roundtripBackground.Color?.Fallback == 0x172A46,
                    $"UInk save/read changed the grid background: pattern={roundtripBackground?.Pattern}, " +
                    $"rgb=#{roundtripBackground?.Color?.Fallback ?? 0:X6}");

                var unknownColor = Color.FromRgb(7, 8, 9);
                Call(scenario.Window, "ApplyBackgroundPresentation", unknownColor, 99);
                var fallbackBrush = Field<Grid>(scenario.Window, "GridBackgroundCover").Background
                    as SolidColorBrush;
                Check(fallbackBrush?.Color == unknownColor,
                    "An unknown pattern was not presented as a solid fallback background");
                Call(scenario.Window, "SaveStrokes", false);
                var fallbackBackground = slotType.GetField("Background", Members).GetValue(slot);
                var normalizedPattern = fallbackBackground.GetType().GetField("Pattern", Members)
                    .GetValue(fallbackBackground);
                Check(normalizedPattern == null,
                    "An unknown pattern was serialized instead of falling back to omitted Blank");
            }
            finally
            {
                scenario?.Host?.Dispose();
                if (tempDirectory != null && Directory.Exists(tempDirectory))
                    Directory.Delete(tempDirectory, true);
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void BackgroundPaletteLayout()
        {
            var content = new BackgroundPalettePopupContent();
            content.RSlider.Value = 0x17;
            content.GSlider.Value = 0x2A;
            content.BSlider.Value = 0x46;
            content.RValue.Text = "23";
            content.GValue.Text = "42";
            content.BValue.Text = "70";
            content.SetPreviewAppearance(Color.FromRgb(0x17, 0x2A, 0x46), 2);
            content.Measure(new Size(320, 600));
            var size = content.DesiredSize;
            Check(size.Width >= 220 && size.Width <= 320,
                $"Expanded background palette width is out of range: {size.Width:F1}");
            Check(size.Height >= 300 && size.Height <= 560,
                $"Expanded background palette height is out of range: {size.Height:F1}");

            content.Arrange(new Rect(new Point(), size));
            content.UpdateLayout();
            int width = Math.Max(1, (int)Math.Ceiling(size.Width));
            int height = Math.Max(1, (int)Math.Ceiling(size.Height));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            byte[] pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            Check(pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 0),
                "Expanded background palette rendered blank");

            string screenshot = Environment.GetEnvironmentVariable("INKCANVAS_BACKGROUND_PALETTE_SHOT");
            if (!string.IsNullOrEmpty(screenshot))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(screenshot)));
                var host = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(245, 246, 248)),
                    Child = content
                };
                host.Measure(size);
                host.Arrange(new Rect(new Point(), size));
                host.UpdateLayout();
                bitmap.Render(host);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(screenshot);
                encoder.Save(stream);
            }
        }

        private static void UInkLargeZoomPreviewSettlesAligned()
        {
            var previousSettings = SettingsManager.Settings;
            bool previousSoftware = Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer;
            UInkMemoryScenario scenario = null;
            try
            {
                SettingsManager.Settings = new Settings();
                SettingsManager.Settings.Canvas.UsingWhiteboard = true;
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                string sample = Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Downloads", "132600507_25454c3f.uink");
                if (File.Exists(sample))
                {
                    scenario = CreateEmptyMemoryScenario();
                    LoadMemoryScenario(scenario, sample);
                    var cached = Field<BitmapSource>(scenario.Host, "_worldPreviewBitmap");
                    Check(cached?.PixelWidth == 2048,
                        $"Dense gesture preview cache width was {cached?.PixelWidth}, expected 2048");
                    Set(scenario.Window, "_boardToolbarViews", new Dictionary<string, FrameworkElement>());
                    Set(scenario.Window, "_currentToolMode", "pen");
                    Set(scenario.Window, "InkCanvasGridForInkReplay", new Grid());

                    for (int step = 0; step < 7; step++)
                    {
                        var matrix = Matrix.Identity;
                        matrix.ScaleAt(2, 2, 960, 540);
                        Call(scenario.Window, "BeginExternalCanvasGestureHistory");
                        Call(scenario.Window, "ApplyCanvasGestureTransformation",
                            matrix, new Vector(2, 2), true, null);
                        bool pureZoomWorld = Field<bool>(scenario.Host, "_showingWorldPreview");
                        bool pureZoomViewport = Field<bool>(scenario.Host, "_showingViewportPreview");
                        Check(pureZoomWorld ^ pureZoomViewport,
                            $"Pure zoom step {step} mixed preview bitmaps " +
                            $"(world={pureZoomWorld}, viewport={pureZoomViewport})");
                        if (step > 0)
                            Check(pureZoomViewport,
                                $"Pure zoom step {step} did not keep the crisp viewport snapshot");
                        Call(scenario.Window, "CommitExternalCanvasGestureHistory");
                        Check(Field<bool>(scenario.Host, "_heldWorldPreview"),
                            $"Zoom step {step} did not keep the cached preview visible after commit");
                        scenario.Host.SettleHeldPreviewNow();
                    }
                    Check(Field<BitmapSource>(scenario.Host, "_viewportPreviewBitmap") != null,
                        "Deep zoom did not retain a refreshed viewport preview bitmap");

                    // One final gesture mixes zoom, translation and rotation while crossing the
                    // old viewport-coverage boundary repeatedly. The visual source must stay fixed.
                    var previousTarget = Matrix.Identity;
                    double previousScale = 1;
                    long stablePreviewDraws = -1;
                    long buildsBeforeCombined = scenario.Host.Engine.SceneCacheBuildCount;
                    Call(scenario.Window, "BeginExternalCanvasGestureHistory");
                    for (int frame = 1; frame <= 20; frame++)
                    {
                        double t = frame / 20.0;
                        double scale = 1 + t;
                        double rotation = 28 * Math.Sin(t * Math.PI * 2);
                        double panX = 360 * Math.Sin(t * Math.PI * 2);
                        double panY = 180 * Math.Sin(t * Math.PI * 4);
                        var target = Matrix.Identity;
                        target.ScaleAt(scale, scale, 960, 540);
                        target.RotateAt(rotation, 960, 540);
                        target.Translate(panX, panY);
                        var frameDelta = previousTarget;
                        frameDelta.Invert();
                        frameDelta.Append(target);
                        Call(scenario.Window, "ApplyCanvasGestureTransformation",
                            frameDelta, new Vector(scale / previousScale, scale / previousScale), true, null);
                        previousTarget = target;
                        previousScale = scale;
                        long previewDraws = scenario.Host.VisualPreviewDrawCount;
                        Check(previewDraws > 0, $"Combined gesture frame {frame} drew no preview");
                        if (stablePreviewDraws < 0) stablePreviewDraws = previewDraws;
                        Check(previewDraws == stablePreviewDraws,
                            $"Combined gesture frame {frame} switched its preview image source");
                        bool showingWorld = Field<bool>(scenario.Host, "_showingWorldPreview");
                        bool showingViewport = Field<bool>(scenario.Host, "_showingViewportPreview");
                        Check(showingWorld ^ showingViewport,
                            $"Combined gesture frame {frame} mixed preview bitmaps " +
                            $"(world={showingWorld}, viewport={showingViewport})");
                        Check(scenario.Host.Engine.SceneCacheBuildCount == buildsBeforeCombined,
                            $"Combined gesture frame {frame} rebuilt the exact GPU scene");
                    }
                    Call(scenario.Window, "CommitExternalCanvasGestureHistory");
                    Check(Field<bool>(scenario.Host, "_heldWorldPreview"),
                        "Combined 256x zoom did not hold the cached preview after commit");
                    byte[] preview = scenario.Host.RenderPreviewSnapshotPixels(1920, 1080);
                    scenario.Host.SettleHeldPreviewNow();
                    byte[] exact = scenario.Host.ReadBackPixels();
                    var shift = BestBlurredShift(preview, exact, 1920, 1080);
                    double delta = MeanAlphaDelta(preview, exact);
                    Check(delta < 0.5,
                        $"Combined 256x gesture preview and settled ink diverged by alpha {delta:F3}");
                    Check(shift.Error < 0.5
                          && (delta < 0.01 || (Math.Abs(shift.X) <= 8 && Math.Abs(shift.Y) <= 8)),
                        $"Settling combined 256x gesture moved dense ink by ({shift.X},{shift.Y}) pixels, " +
                        $"shiftError={shift.Error:F4}, alphaDelta={delta:F4}");
                    scenario.Canvas.Strokes.Clear();
                    scenario.History.ClearStrokeHistory();
                    scenario.Host.ReleaseEmptySurfaceNow();
                    Check(Field<BitmapSource>(scenario.Host, "_worldPreviewBitmap") == null
                          && Field<BitmapSource>(scenario.Host, "_viewportPreviewBitmap") == null,
                        "Clearing the zoomed page retained gesture preview bitmaps");
                    return;
                }

                var window = CreateWindow(false);
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                canvas.Width = 1920;
                canvas.Height = 1080;
                canvas.Measure(new Size(1920, 1080));
                canvas.Arrange(new Rect(0, 0, 1920, 1080));
                canvas.Strokes.Add(new Stroke(new StylusPointCollection
                {
                    new StylusPoint(-400, 500),
                    new StylusPoint(2500, 500)
                }, new DrawingAttributes { Color = Colors.Black, Width = 4, Height = 4 }));
                var host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
                host.FlushNow();
                host.WarmPreviewCache();
                var fallbackCache = Field<BitmapSource>(host, "_worldPreviewBitmap");
                Check(fallbackCache?.PixelWidth == 2048,
                    $"Wide gesture preview cache width was {fallbackCache?.PixelWidth}, expected 2048");
                host.Dispose();
            }
            finally
            {
                scenario?.Host?.Dispose();
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void AddInk(MainWindow window, Stroke stroke, bool trackHistory = false)
        {
            Field<WpfInkCanvas>(window, "inkCanvas").Strokes.Add(stroke);
            Field<Dictionary<Stroke, StylusPointCollection>>(window, "StrokeInitialHistory")[stroke] = stroke.StylusPoints.Clone();
            if (trackHistory)
            {
                var handler = (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), window,
                    typeof(MainWindow).GetMethod("Stroke_StylusPointsChanged", Members));
                stroke.StylusPointsChanged += handler;
            }
        }

        private static Stroke StrokeAt(double x, double y) => new Stroke(new StylusPointCollection
        {
            new StylusPoint(x, y), new StylusPoint(x + 40, y + 20)
        }, new DrawingAttributes { Color = Colors.Black, Width = 16, Height = 16 });

        private static BitmapSource Refresh(MainWindow window, bool updateBounds = true)
        {
            Exception renderException = null;
            EventHandler<FirstChanceExceptionEventArgs> handler = (sender, e) =>
            {
                if (e.Exception.StackTrace?.Contains("RenderBoardRoamingPreview", StringComparison.Ordinal) == true)
                    renderException = e.Exception;
            };
            AppDomain.CurrentDomain.FirstChanceException += handler;
            try
            {
                Call(window, "RefreshBoardRoamingPopup", updateBounds);
                var bitmap = Field<BoardRoamingPopupContent>(window, "BoardRoamingPopupContent")
                    .PreviewImageControl.Source as BitmapSource;
                if (bitmap == null && renderException != null)
                    Console.WriteLine("Roaming render exception: " + renderException);
                Check(bitmap != null, "Roaming preview was cleared or could not be generated");
                Check(bitmap.PixelWidth == 352 && bitmap.PixelHeight == 198, "Roaming preview has unexpected dimensions");
                return bitmap;
            }
            finally { AppDomain.CurrentDomain.FirstChanceException -= handler; }
        }

        private static bool HasDarkPixel(BitmapSource bitmap, Point position)
        {
            int stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            int x = (int)Math.Round(position.X);
            int y = (int)Math.Round(position.Y);
            for (int py = Math.Max(0, y - 3); py <= Math.Min(bitmap.PixelHeight - 1, y + 3); py++)
            for (int px = Math.Max(0, x - 3); px <= Math.Min(bitmap.PixelWidth - 1, x + 3); px++)
            {
                int index = py * stride + px * 4;
                if (pixels[index + 3] > 128 && pixels[index] < 160 && pixels[index + 1] < 160 && pixels[index + 2] < 160)
                    return true;
            }
            return false;
        }

        private static Point PreviewPoint(MainWindow window, Point canvasPoint)
        {
            var world = Field<Rect>(window, "_boardRoamingWorldBounds");
            var viewport = Field<Point>(window, "_boardRoamingViewportWorldPosition");
            var offset = Field<Point>(window, "_boardRoamingPreviewOffset");
            double scale = Field<double>(window, "_boardRoamingPreviewScale");
            return new Point(offset.X + (canvasPoint.X + viewport.X - world.X) * scale,
                offset.Y + (canvasPoint.Y + viewport.Y - world.Y) * scale);
        }

        private static void PreviewWithNegativeInk()
        {
            foreach (var position in new[] { new Point(200, 150), new Point(-600, -400),
                new Point(-2000, -1500), new Point(1200, 900) })
            {
                var window = CreateWindow();
                var stroke = StrokeAt(position.X, position.Y);
                AddInk(window, stroke);
                var bitmap = Refresh(window);
                Check(HasDarkPixel(bitmap, PreviewPoint(window, position)),
                    $"Preview lost ink at {position}, world={Field<Rect>(window, "_boardRoamingWorldBounds")}");
                Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
            }
        }

        private static void PreviewWithEmptyVisual()
        {
            foreach (var visibility in new[] { Visibility.Visible, Visibility.Hidden, Visibility.Collapsed })
            foreach (bool clipEmpty in new[] { false, true })
            {
                var window = CreateWindow();
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                Refresh(window);
                canvas.Background = null;
                canvas.Visibility = visibility;
                if (clipEmpty) canvas.Clip = new RectangleGeometry(Rect.Empty);
                Refresh(window);
                Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
            }
        }

        private static void PreviewWithPendingLayout()
        {
            foreach (double x in new[] { -2000d, 2000d, double.NaN, double.PositiveInfinity })
            {
                var window = CreateWindow();
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                AddInk(window, StrokeAt(200, 150));
                var child = new Border { Width = 80, Height = 40, Background = Brushes.Red,
                    RenderTransform = new TranslateTransform(x, -100) };
                canvas.Children.Add(child);
                canvas.InvalidateMeasure();
                Refresh(window);
                canvas.UpdateLayout();
                Refresh(window);
                Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
            }
        }

        private static void PreviewAfterImmediatePan()
        {
            var window = CreateWindow();
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke);
            Refresh(window);
            Call(window, "BeginBoardRoaming", new Point(100, 100));
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            for (int i = 1; i <= 12; i++)
            {
                Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(100 - i * 100, 100 - i * 80)));
                var bitmap = Refresh(window, false);
                Check(HasDarkPixel(bitmap, PreviewPoint(window, canvas.RenderTransform.Value.Transform(stroke.StylusPoints[0].ToPoint()))),
                    $"Preview lost ink during immediate pan step {i}");
            }
            Call(window, "EndBoardRoaming");
            Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
        }

        private static Point InputPoint(WpfInkCanvas canvas, Point hostPoint)
        {
            var matrix = VisualTreeHelper.GetTransform(canvas)?.Value ?? Matrix.Identity;
            var offset = VisualTreeHelper.GetOffset(canvas);
            matrix.Translate(offset.X, offset.Y);
            matrix.Invert();
            return matrix.Transform(hostPoint);
        }

        private static void PanDefersPointMutation()
        {
            var window = CreateWindow(false);
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke);
            int changed = 0;
            stroke.StylusPointsChanged += (sender, e) => changed++;
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            Call(window, "BeginBoardRoaming", InputPoint(canvas, new Point(100, 100)));
            for (int i = 1; i <= 30; i++)
            {
                Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(100 + i * 2, 100 + i)));
                if (i % 3 == 0) canvas.UpdateLayout();
            }
            Check(changed == 0, $"Move rewrote stroke points {changed} times instead of translating only the display layer");
            Check(stroke.StylusPoints[0].X == 200 && stroke.StylusPoints[0].Y == 150, "Move changed persisted ink before commit");
            Call(window, "EndBoardRoaming");
            Check(stroke.StylusPoints[0].X == 260 && stroke.StylusPoints[0].Y == 180, "Pan did not commit the final accumulated delta");
            Check(canvas.RenderTransform.Value.IsIdentity, "Pan left a temporary display transform behind");
        }

        private static void PanCommitsOneHistory()
        {
            var window = CreateWindow(false);
            AddInk(window, StrokeAt(200, 150), true);
            AddInk(window, StrokeAt(400, 250), true);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            Call(window, "BeginBoardRoaming", InputPoint(canvas, new Point(100, 100)));
            for (int i = 1; i <= 3; i++)
                Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(100 + i * 20, 100 + i * 10)));
            Call(window, "EndBoardRoaming");
            var history = Field<TimeMachine>(window, "timeMachine").ExportTimeMachineHistory();
            Check(history.Length == 1, $"A single pan produced {history.Length} undo records");
            Check(history[0].StylusPointDictionary.Count == 2, "Pan history omitted strokes");
            var machine = Field<TimeMachine>(window, "timeMachine");
            Call(window, "ApplyHistoryToCanvas", machine.Undo(), null, null);
            Check(canvas.Strokes[0].StylusPoints[0].X == 200 && canvas.Strokes[0].StylusPoints[0].Y == 150,
                "One undo did not restore the entire pan");
            Call(window, "ApplyHistoryToCanvas", machine.Redo(), null, null);
            Check(canvas.Strokes[0].StylusPoints[0].X == 260 && canvas.Strokes[0].StylusPoints[0].Y == 180,
                "One redo did not restore the entire pan");
        }

        private static void PreviewRejectsInvalidBounds()
        {
            var window = CreateWindow();
            var previous = Refresh(window);
            foreach (var bounds in new[] { Rect.Empty, new Rect(), new Rect(double.NaN, 0, 100, 100),
                new Rect(0, 0, double.PositiveInfinity, 100) })
                Check(Call(window, "RenderBoardRoamingPreview", bounds, 352d, 198d) == null,
                    "Invalid world bounds were passed into the WPF renderer");
            foreach (double width in new[] { 0d, -1d, double.NaN, double.PositiveInfinity })
                Check(Call(window, "RenderBoardRoamingPreview", new Rect(0, 0, 800, 450), width, 198d) == null,
                    "Invalid preview dimensions were passed into the WPF renderer");
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            canvas.Visibility = Visibility.Collapsed;
            Call(window, "RefreshBoardRoamingPopup", true);
            Check(ReferenceEquals(previous, Field<BoardRoamingPopupContent>(window, "BoardRoamingPopupContent")
                .PreviewImageControl.Source), "Unavailable layout cleared the last valid preview");
            Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
        }

        private static void PreviewRetainsTransformedImages()
        {
            var window = CreateWindow();
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            var image = new Image
            {
                Width = 160, Height = 80,
                Source = new DrawingImage(new GeometryDrawing(Brushes.Black, null,
                    new RectangleGeometry(new Rect(0, 0, 160, 80)))),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new TransformGroup
                {
                    Children = new TransformCollection { new ScaleTransform(1.4, 0.8),
                        new RotateTransform(30), new TranslateTransform(-600, -200) }
                }
            };
            WpfInkCanvas.SetLeft(image, 100);
            WpfInkCanvas.SetTop(image, 80);
            canvas.Children.Add(image);
            canvas.UpdateLayout();
            var matrix = image.RenderTransform.Value;
            var center = image.TransformToAncestor(canvas).Transform(new Point(80, 40));
            Check(HasDarkPixel(Refresh(window), PreviewPoint(window, center)),
                "Preview lost or double-transformed an offscreen rotated image");
            Check(image.RenderTransform.Value == matrix, "Preview rewrote the image transform");
            Call(window, "BeginBoardRoaming", new Point(100, 100));
            Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(160, 130)));
            Call(window, "EndBoardRoaming");
            canvas.UpdateLayout();
            var movedCenter = image.TransformToAncestor(canvas).Transform(new Point(80, 40));
            Check((movedCenter - center - new Vector(60, 30)).Length < 0.001, "Pan lost the image's original transform");
            Check(HasDarkPixel(Refresh(window), PreviewPoint(window, movedCenter)), "Preview lost the image after pan commit");
            Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
        }

        private static void PanPreservesOriginalTransform()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            var original = new ScaleTransform(1.5, 1.5);
            canvas.RenderTransform = original;
            canvas.UpdateLayout();
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke);
            Call(window, "BeginBoardRoaming", InputPoint(canvas, new Point(150, 150)));
            for (int i = 1; i <= 3; i++)
                Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(150 + i * 20, 150 + i * 10)));
            Call(window, "EndBoardRoaming");
            Check(Math.Abs(stroke.StylusPoints[0].X - 240) < 0.001 && Math.Abs(stroke.StylusPoints[0].Y - 170) < 0.001,
                "A pre-existing display transform caused coordinate feedback during pan");
            Check(ReferenceEquals(canvas.RenderTransform, original), "Pan did not restore the original display transform");
        }

        private static void PanWithoutMovementHasNoHistory()
        {
            var window = CreateWindow(false);
            AddInk(window, StrokeAt(200, 150), true);
            Call(window, "BeginBoardRoaming", new Point(100, 100));
            Call(window, "EndBoardRoaming");
            Check(Field<TimeMachine>(window, "timeMachine").ExportTimeMachineHistory().Length == 0,
                "A click without movement created undo history");
            Check(Field<WpfInkCanvas>(window, "inkCanvas").RenderTransform.Value.IsIdentity,
                "A click without movement retained a temporary transform");
        }

        private static void PanCompletesOnCaptureLoss()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke, true);
            Call(window, "BeginBoardRoaming", new Point(100, 100));
            Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(160, 130)));
            canvas.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
                { RoutedEvent = Mouse.LostMouseCaptureEvent, Source = canvas });
            Check(!Field<bool>(window, "_isBoardRoamingPointerDown") && canvas.RenderTransform.Value.IsIdentity,
                "Capture loss left an active pan or temporary display transform");
            Check(stroke.StylusPoints[0].X == 260 && stroke.StylusPoints[0].Y == 180, "Capture loss discarded the visible pan");
        }

        private static void PopupJumpBelongsToPan()
        {
            var window = CreateWindow();
            AddInk(window, StrokeAt(200, 150), true);
            Refresh(window);
            Call(window, "AttachBoardRoamingPopupEvents");
            var popup = Field<BoardRoamingPopupContent>(window, "BoardRoamingPopupContent");
            var inputDevice = Enum.Parse(typeof(BoardRoamingPopupContent).GetNestedType("DragInputDevice", BindingFlags.NonPublic), "Mouse");
            Call(popup, "BeginDrag", new Point(5, 5), inputDevice);
            Call(popup, "EndDrag");
            Check(Field<TimeMachine>(window, "timeMachine").ExportTimeMachineHistory().Length == 1,
                "Clicking outside the viewport was omitted from the pan's undo history");
            Check(Field<WpfInkCanvas>(window, "inkCanvas").RenderTransform.Value.IsIdentity,
                "Popup pan left a display transform behind");
            Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
        }

        private static void TouchpadMovesInkWithoutChangingTool()
        {
            var window = CreateWindow(false);
            Set(window, "_currentToolMode", "pen");
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke, true);
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(1, 0, 0, 1, 30, -20));
            Check(stroke.StylusPoints[0].X == 230 && stroke.StylusPoints[0].Y == 130,
                "Touchpad must pan both axes while the pen tool is selected");
            Check(Field<string>(window, "_currentToolMode") == "pen", "Touchpad changed the selected tool");
            Call(window, "EndBoardTouchpadGesture");
        }

        private static void NativeTouchpadInitializesAndDisposes()
        {
            using var source = new HwndSource(new HwndSourceParameters("ICC touchpad regression")
                { Width = 800, Height = 450, WindowStyle = 0 });
            var options = (Translate: true, Zoom: true);
            var type = typeof(MainWindow).Assembly.GetType("Ink_Canvas.Helpers.TouchpadManipulation");
            using var input = (IDisposable)Activator.CreateInstance(type, Members, null,
                new object[] { source, (Func<bool>)(() => false), (Func<(bool, bool)>)(() => options),
                    (Action<Matrix>)(delta => throw new InvalidOperationException("Idle viewport emitted a gesture")),
                    (Action)(() => { }) }, null);
            foreach (var enabled in new[] { (true, false), (false, true), (true, true), (false, false) })
            {
                options = enabled;
                Check((bool)Call(input, "ConfigureGestures") == (enabled.Item1 || enabled.Item2),
                    "Native viewport failed to configure enabled gestures or accepted all-disabled input");
            }
            Call(input, "Stop");
            Call(input, "Stop");
        }

        private static void NativeTouchpadCumulativeTransformBecomesDelta()
        {
            var type = typeof(MainWindow).Assembly.GetType("Ink_Canvas.Helpers.TouchpadManipulation");
            var delta = (Matrix)type.GetMethod("GetDelta", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null,
                new object[] { new Matrix(2, 0, 0, 2, -100, -100), new Matrix(4, 0, 0, 4, -300, -300) });
            var result = delta.Transform(new Point(300, 200));
            Check(result == new Point(500, 300), "Native cumulative transform was applied twice");
        }

        private static void TouchpadPreservesPreviouslyPannedImage()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            var image = new Image { Width = 100, Height = 80,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(20) };
            WpfInkCanvas.SetLeft(image, 200);
            WpfInkCanvas.SetTop(image, 100);
            canvas.Children.Add(image);
            canvas.UpdateLayout();
            Call(window, "BeginBoardRoaming", new Point(100, 100));
            Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(160, 130)));
            Call(window, "EndBoardRoaming");
            canvas.UpdateLayout();
            var before = image.TransformToAncestor(canvas).Transform(new Point(50, 40));
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(2, 0, 0, 2, -100, -100));
            canvas.UpdateLayout();
            var after = image.TransformToAncestor(canvas).Transform(new Point(50, 40));
            Check((after - new Point(before.X * 2 - 100, before.Y * 2 - 100)).Length < 0.001,
                "Touchpad discarded the image's prior pan/rotation or scaled around the wrong origin");
            Call(window, "EndBoardTouchpadGesture");
        }

        private static void SharedMediaTransformPreservesCanvasCoordinates()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            foreach (var element in new FrameworkElement[] { new Image(), new MediaElement(), new CanvasMediaControl() })
            {
                element.Width = 100;
                element.Height = 80;
                element.RenderTransformOrigin = new Point(0.5, 0.5);
                element.RenderTransform = new RotateTransform(20);
                WpfInkCanvas.SetLeft(element, 200);
                WpfInkCanvas.SetTop(element, 100);
                canvas.Children.Add(element);
                canvas.UpdateLayout();
                var points = new[] { new Point(), new Point(50, 40), new Point(100, 80) };
                var before = points.Select(p => element.TransformToAncestor(canvas).Transform(p)).ToArray();

                // In canvas coordinates: translate (30,-20), scale 2x at (100,100), then rotate 90 degrees there.
                Call(window, "TransformCanvasImages", new Matrix(1, 0, 0, 1, 30, -20));
                Call(window, "TransformCanvasImages", new Matrix(2, 0, 0, 2, -100, -100));
                Call(window, "TransformCanvasImages", new Matrix(0, 1, -1, 0, 200, 0));
                canvas.UpdateLayout();
                for (int i = 0; i < points.Length; i++)
                {
                    var after = element.TransformToAncestor(canvas).Transform(points[i]);
                    Check((after - new Point(340 - 2 * before[i].Y, 2 * before[i].X - 40)).Length < 0.001,
                        $"{element.GetType().Name} lost its previous transform or used the wrong canvas origin");
                }
                canvas.Children.Remove(element);
            }
        }

        private static void SharedMediaTransformPreservesOtherElements()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            var shared = new TransformGroup();
            shared.Children.Add(new RotateTransform(20));
            shared.Children.Add(new TranslateTransform(10, 5));
            var image = new Image { RenderTransform = shared };
            var unrelated = new Border { RenderTransform = shared };
            canvas.Children.Add(image);
            canvas.Children.Add(unrelated);
            var original = shared.Value;
            Call(window, "TransformCanvasImages", new Matrix(1, 0, 0, 1, 30, -20));
            Check(unrelated.RenderTransform.Value == original,
                "Transforming a media element mutated a transform shared with another element");
            Check(image.RenderTransform.Value.OffsetX == original.OffsetX + 30
                && image.RenderTransform.Value.OffsetY == original.OffsetY - 20,
                "Shared transform prevented the image from moving");
        }

        private static void RepeatedCanvasTransformsKeepImagesEditable()
        {
            foreach (bool roaming in new[] { false, true })
            {
                var window = CreateWindow(false);
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                var group = new TransformGroup();
                group.Children.Add(new ScaleTransform());
                group.Children.Add(new TranslateTransform());
                group.Children.Add(new RotateTransform());
                var image = new Image { Width = 100, Height = 80, RenderTransform = group };
                canvas.Children.Add(image);
                canvas.UpdateLayout();
                for (int i = 0; i < 100; i++)
                {
                    var delta = new Matrix(1, 0, 0, 1, 1, -1);
                    if (roaming) Call(window, "ApplyBoardTouchpadDelta", delta);
                    else Call(window, "TransformCanvasImages", delta);
                }
                Call(window, "ApplyTranslateTransform", image, 10.0, 5.0);
                Check(image.RenderTransform.Value.OffsetX == 110 && image.RenderTransform.Value.OffsetY == -95,
                    "Canvas navigation prevented subsequent image editing");
                Check(image.RenderTransform is TransformGroup result && result.Children.Count <= 4,
                    "Repeated canvas navigation grew the transform list per input frame");
            }
        }

        private sealed class RejectingTransformImage : Image
        {
            public bool RejectTransform { get; set; }
            public int Rejections { get; private set; }

            static RejectingTransformImage()
            {
                RenderTransformProperty.OverrideMetadata(typeof(RejectingTransformImage),
                    new FrameworkPropertyMetadata(Transform.Identity, null, (target, value) =>
                    {
                        var image = (RejectingTransformImage)target;
                        if (image.RejectTransform)
                        {
                            image.Rejections++;
                            throw new InvalidOperationException("Simulated image transform failure");
                        }
                        return value;
                    }));
            }
        }

        private static void RoamingContinuesAfterImageTransformFailure()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            var first = new Image { Width = 100, Height = 80 };
            var broken = new RejectingTransformImage { Width = 100, Height = 80 };
            var last = new Image { Width = 100, Height = 80 };
            canvas.Children.Add(first);
            canvas.Children.Add(broken);
            canvas.Children.Add(last);
            canvas.UpdateLayout();
            broken.RejectTransform = true;
            try
            {
                Call(window, "ApplyBoardTouchpadDelta", new Matrix(1, 0, 0, 1, 30, -20));
                Check(broken.Rejections == 1, "Test did not exercise a failed element transform");
                foreach (var image in new[] { first, last })
                    Check(image.RenderTransform.Value.OffsetX == 30 && image.RenderTransform.Value.OffsetY == -20,
                        "A failing image prevented another image from moving");
                Call(window, "EndBoardTouchpadGesture");
                Check(!Field<bool>(window, "_isBoardTouchpadGesture"),
                    "A failing image interrupted viewport bookkeeping");
            }
            finally { broken.RejectTransform = false; }
        }

        private static void TouchpadZoomKeepsAnchor()
        {
            var window = CreateWindow(false);
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke);
            // Two successive 2x deltas around (100, 100): (200,150) -> (300,200) -> (500,300).
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(2, 0, 0, 2, -100, -100));
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(2, 0, 0, 2, -100, -100));
            Check(stroke.StylusPoints[0].X == 500 && stroke.StylusPoints[0].Y == 300,
                "Successive pinch deltas drifted from the zoom anchor");
            Call(window, "EndBoardTouchpadGesture");
        }

        private static void TouchpadRespectsFrozenPage()
        {
            var window = CreateWindow(false);
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke);
            Field<bool[]>(window, "frozenPages")[1] = true;
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(2, 0, 0, 2, 30, 20));
            Check(stroke.StylusPoints[0].X == 200 && stroke.StylusPoints[0].Y == 150,
                "Touchpad mutated a frozen page");
            Check(Field<TimeMachine>(window, "timeMachine").ExportTimeMachineHistory().Length == 0,
                "Frozen-page gesture created history");
        }

        private static void TouchpadCompletionCommitsHistory()
        {
            var window = CreateWindow(false);
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke, true);
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(1, 0, 0, 1, 10, 0));
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(1, 0, 0, 1, 20, 0));
            Call(window, "EndBoardTouchpadGesture");
            var machine = Field<TimeMachine>(window, "timeMachine");
            Check(machine.ExportTimeMachineHistory().Length == 1, "One touchpad gesture must commit one pan history");
            Call(window, "ApplyHistoryToCanvas", machine.Undo(), null, null);
            Check(stroke.StylusPoints[0].X == 200, "Undo did not restore the start of the gesture");
        }

        private static void TouchpadHistoryIncludesImagesAndAttributes()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke, true);
            var image = new Image { Width = 100, Height = 80, RenderTransformOrigin = new Point(0.5, 0.5) };
            WpfInkCanvas.SetLeft(image, 200);
            WpfInkCanvas.SetTop(image, 150);
            canvas.Children.Add(image);
            canvas.UpdateLayout();
            var before = image.TransformToAncestor(canvas).Transform(new Point());
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(2, 0, 0, 2, -100, -100));
            Call(window, "EndBoardTouchpadGesture");
            var machine = Field<TimeMachine>(window, "timeMachine");
            Check(machine.ExportTimeMachineHistory().Length == 1, "Pinch must commit one combined history");
            Call(window, "ApplyHistoryToCanvas", machine.Undo(), null, null);
            canvas.UpdateLayout();
            Check(stroke.StylusPoints[0].ToPoint() == new Point(200, 150) && stroke.DrawingAttributes.Width == 16,
                "Undo did not restore ink geometry and width");
            Check((image.TransformToAncestor(canvas).Transform(new Point()) - before).Length < 0.001,
                "Undo did not restore the image");
            Call(window, "ApplyHistoryToCanvas", machine.Redo(), null, null);
            canvas.UpdateLayout();
            Check(stroke.StylusPoints[0].ToPoint() == new Point(300, 200) && stroke.DrawingAttributes.Width == 32,
                $"Redo did not restore the pinch: point={stroke.StylusPoints[0].ToPoint()} " +
                $"width={stroke.DrawingAttributes.Width}");
            Check((image.TransformToAncestor(canvas).Transform(new Point())
                - new Point(before.X * 2 - 100, before.Y * 2 - 100)).Length < 0.001,
                "Redo did not keep the image aligned");
        }

        private static void TouchpadPageSwitchCommitsHistory()
        {
            var window = CreateWindow(false);
            AddInk(window, StrokeAt(200, 150), true);
            Call(window, "ApplyBoardTouchpadDelta", new Matrix(1, 0, 0, 1, 30, 20));
            typeof(MainWindow).GetProperty("CurrentWhiteboardIndex", Members).SetValue(window, 2);
            Check(!Field<bool>(window, "_isBoardTouchpadGesture"), "Page switch left touchpad history pending");
            Check(Field<TimeMachine>(window, "timeMachine").ExportTimeMachineHistory().Length == 1,
                "Page switch failed to commit touchpad history");
        }

        private static void TouchpadPanKeepsNavigationVisible()
        {
            var window = CreateWindow();
            AddInk(window, StrokeAt(200, 150));
            Refresh(window);
            try
            {
                Call(window, "ApplyBoardTouchpadDelta", new Matrix(1, 0, 0, 1, 1600, 900));
                CheckInkInPreview(window, "Touchpad long pan");
                Check(Field<Point>(window, "_boardRoamingViewportWorldPosition") == new Point(-1600, -900),
                    "Touchpad did not move the navigation viewport");
                Call(window, "EndBoardTouchpadGesture");
                Call(window, "RefreshBoardRoamingPopup", false);
                CheckInkInPreview(window, "Touchpad long pan after release");
                Check(Field<Point>(window, "_boardRoamingViewportWorldPosition") == new Point(),
                    "Completed touchpad gesture retained temporary viewport coordinates");
            }
            finally { Field<Popup>(window, "BoardRoamingPopup").IsOpen = false; }
        }

        private static void WheelCompatibilityHandlesBothAxes()
        {
            var window = CreateWindow(false);
            Set(window, "_currentToolMode", "pen");
            var stroke = StrokeAt(200, 150);
            AddInk(window, stroke);
            Check((bool)Call(window, "HandleBoardTouchpadWheel", 120, false, false, new Point(100, 100)),
                "Whiteboard vertical wheel was not consumed");
            Check(stroke.StylusPoints[0].Y > 150, "Positive vertical wheel must move content down");
            Check((bool)Call(window, "HandleBoardTouchpadWheel", 120, true, false, new Point(100, 100)),
                "Whiteboard horizontal wheel was not consumed");
            Check(stroke.StylusPoints[0].X < 200, "Positive horizontal wheel must move content left");
            Call(window, "EndBoardTouchpadGesture");
            Set(window, "_currentMode", 0);
            Set(window, "_currentToolMode", "pen");
            var desktopBefore = stroke.StylusPoints[0].ToPoint();
            var desktopCenter = new Point(300, 200);
            Check((bool)Call(window, "HandleBoardTouchpadWheel",
                      120, false, true, desktopCenter),
                "Desktop floating-toolbar annotation did not consume Ctrl+wheel");
            Call(window, "EndBoardTouchpadGesture");
            var desktopExpected = Matrix.Identity;
            desktopExpected.ScaleAt(1.1, 1.1, desktopCenter.X, desktopCenter.Y);
            Near(stroke.StylusPoints[0].ToPoint(),
                desktopExpected.Transform(desktopBefore),
                "Desktop floating-toolbar Ctrl+wheel did not zoom around the pointer");
        }

        private static void WheelModifiersMapNavigation()
        {
            var previous = MainWindow.Settings;
            try
            {
                MainWindow.Settings = new Settings();
                // Mouse wheel shortcuts stay available even when two-finger gestures are disabled.
                MainWindow.Settings.Gesture.IsEnableTwoFingerTranslateBoard = false;
                MainWindow.Settings.Gesture.IsEnableTwoFingerZoomBoard = false;
                MainWindow.Settings.Gesture.IsEnableTwoFingerRotationBoard = false;
                double lines = SystemParameters.WheelScrollLines;
                double distance = lines < 0 ? 450 : lines * 16;
                var decode = typeof(MainWindow).GetMethod("DecodeBoardWheelMessage",
                    BindingFlags.Static | BindingFlags.NonPublic);
                Check(decode != null, "Mouse wheel modifier decoder was not found");
                (int Delta, bool Horizontal, bool Control, bool Alt, bool Shift) Decode(
                    int message, long keyState, ModifierKeys modifiers) =>
                    ((int, bool, bool, bool, bool))decode.Invoke(null,
                        new object[] { message, new IntPtr(keyState), modifiers });
                var shiftDecoded = Decode(0x020a, (120L << 16) | 0x0004, ModifierKeys.None);
                Check(shiftDecoded.Delta == 120 && shiftDecoded.Shift && shiftDecoded.Horizontal,
                    "Shift+vertical wheel was not decoded as horizontal pan");
                var controlDecoded = Decode(0x020a, (120L << 16) | 0x0008, ModifierKeys.None);
                Check(controlDecoded.Delta == 120 && controlDecoded.Control,
                    "Ctrl+wheel state was not decoded");
                var altDecoded = Decode(0x020a, (120L << 16) | 0x0001, ModifierKeys.None);
                Check(altDecoded.Delta == 120 && altDecoded.Alt,
                    "Alt+wheel state was not decoded");
                var tiltDecoded = Decode(0x020e, 120L << 16, ModifierKeys.None);
                Check(tiltDecoded.Horizontal, "Native horizontal wheel was not decoded");

                var vertical = CreateWindow(false);
                Set(vertical, "_currentToolMode", "pen");
                var verticalStroke = StrokeAt(200, 150);
                AddInk(vertical, verticalStroke, true);
                var verticalStart = verticalStroke.StylusPoints[0].ToPoint();
                Check((bool)Call(vertical, "HandleBoardTouchpadWheel", 120, false, false, new Point(300, 200)),
                    "Plain mouse wheel was not consumed");
                Call(vertical, "EndBoardTouchpadGesture");
                Near(verticalStroke.StylusPoints[0].ToPoint(),
                    new Point(verticalStart.X, verticalStart.Y + distance),
                    "Plain wheel must pan vertically");

                var horizontal = CreateWindow(false);
                Set(horizontal, "_currentToolMode", "pen");
                var horizontalStroke = StrokeAt(200, 150);
                AddInk(horizontal, horizontalStroke, true);
                var horizontalStart = horizontalStroke.StylusPoints[0].ToPoint();
                Call(horizontal, "HandleBoardTouchpadWheel", 120, true, false, new Point(300, 200));
                Call(horizontal, "EndBoardTouchpadGesture");
                Near(horizontalStroke.StylusPoints[0].ToPoint(),
                    new Point(horizontalStart.X - distance, horizontalStart.Y),
                    "Shift/horizontal wheel must pan horizontally");

                var zoom = CreateWindow(false);
                Set(zoom, "_currentToolMode", "pen");
                var zoomStroke = StrokeAt(200, 150);
                AddInk(zoom, zoomStroke, true);
                var zoomCenter = new Point(300, 200);
                var zoomStart = zoomStroke.StylusPoints[0].ToPoint();
                Call(zoom, "HandleBoardTouchpadWheel", 120, false, true, zoomCenter);
                Call(zoom, "EndBoardTouchpadGesture");
                var expectedZoom = Matrix.Identity;
                expectedZoom.ScaleAt(1.1, 1.1, zoomCenter.X, zoomCenter.Y);
                Near(zoomStroke.StylusPoints[0].ToPoint(), expectedZoom.Transform(zoomStart),
                    "Ctrl+wheel must zoom around the pointer");

                var rotate = CreateWindow(false);
                Set(rotate, "_currentToolMode", "pen");
                var rotateStroke = StrokeAt(200, 150);
                AddInk(rotate, rotateStroke, true);
                var rotateCenter = new Point(300, 200);
                var rotateStart = rotateStroke.StylusPoints[0].ToPoint();
                Check((bool)Call(rotate, "HandleBoardTouchpadWheel",
                        120, false, false, true, rotateCenter),
                    "Alt+wheel was not consumed");
                Call(rotate, "EndBoardTouchpadGesture");
                var expectedRotate = Matrix.Identity;
                expectedRotate.RotateAt(5, rotateCenter.X, rotateCenter.Y);
                Near(rotateStroke.StylusPoints[0].ToPoint(), expectedRotate.Transform(rotateStart),
                    "Alt+wheel must rotate around the pointer");

                var frozen = CreateWindow(false);
                Set(frozen, "_currentToolMode", "pen");
                Field<bool[]>(frozen, "frozenPages")[1] = true;
                var frozenStroke = StrokeAt(200, 150);
                AddInk(frozen, frozenStroke, true);
                Check((bool)Call(frozen, "HandleBoardTouchpadWheel",
                        120, false, false, new Point(300, 200)),
                    "Frozen page wheel must still be consumed");
                Call(frozen, "EndBoardTouchpadGesture");
                Near(frozenStroke.StylusPoints[0].ToPoint(), new Point(200, 150),
                    "Frozen page must not move under mouse wheel");
            }
            finally { MainWindow.Settings = previous; }
        }

        private static void GpuWheelRefreshUpdatesDryInkSurface()
        {
            var previousSettings = SettingsManager.Settings;
            bool previousSoftware = Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer;
            Ink_Canvas.Ink.Gpu.GpuInkCanvasHost host = null;
            try
            {
                SettingsManager.Settings = new Settings();
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = true;
                var window = CreateWindow(false);
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                canvas.Width = 800;
                canvas.Height = 450;
                canvas.Measure(new Size(800, 450));
                canvas.Arrange(new Rect(0, 0, 800, 450));
                Set(window, "_currentToolMode", "pen");
                Set(window, "InkCanvasGridForInkReplay", new Grid());
                var stroke = new Stroke(new StylusPointCollection
                {
                    new StylusPoint(300, 220),
                    new StylusPoint(340, 240)
                }, new DrawingAttributes
                {
                    Color = Colors.Black, Width = 16, Height = 16, IgnorePressure = true
                });
                canvas.Strokes.Add(stroke);
                host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
                Set(window, "_gpuInkHost", host);
                host.FlushNow();
                host.WarmPreviewCache();

                Call(window, "HandleBoardTouchpadWheel", 120, false, false, new Point(400, 225));
                Check(host.HasPreviewTransform
                      && stroke.StylusPoints[0].ToPoint() == new Point(300, 220),
                    "Wheel pan did not keep the model intact while previewing");
                PumpDispatcherFor(TimeSpan.FromMilliseconds(1800));
                var movedStart = stroke.StylusPoints[0].ToPoint();
                Check(movedStart.X == 300 && movedStart.Y > 220,
                    $"Wheel pan committed the wrong dry-ink position: {movedStart}");
                Check(!Field<bool>(host, "_heldWorldPreview")
                      && host.VisualTransform == null,
                    "Wheel did not settle dry ink after the scroll burst ended");

                byte[] pixels = host.ReadBackPixels();
                int width = host.Engine.PixelWidth;
                int height = host.Engine.PixelHeight;
                Check(pixels != null && width > 0 && height > 0,
                    $"Wheel GPU readback failed: {width}x{height}");
                byte AlphaAt(double x, double y)
                {
                    double scaleX = width / Math.Max(1.0, canvas.ActualWidth);
                    double scaleY = height / Math.Max(1.0, canvas.ActualHeight);
                    int px = Math.Clamp((int)Math.Round(x * scaleX), 0, width - 1);
                    int py = Math.Clamp((int)Math.Round(y * scaleY), 0, height - 1);
                    return pixels[(py * width + px) * 4 + 3];
                }
                Check(AlphaAt(300, 220) <= 4,
                    "Wheel left stale dry ink on the old GPU surface position");
                Check(AlphaAt(movedStart.X, movedStart.Y) > 128,
                    "Wheel did not redraw dry ink at its new GPU surface position");
                Check(host.VisualTransform == null,
                    "Wheel settlement left the dry-ink surface transformed");

                string sample = Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Downloads", "132600507_25454c3f.uink");
                if (File.Exists(sample))
                {
                    var dense = CreateEmptyMemoryScenario();
                    try
                    {
                        dense.Canvas.Width = 800;
                        dense.Canvas.Height = 450;
                        dense.Canvas.Measure(new Size(800, 450));
                        dense.Canvas.Arrange(new Rect(0, 0, 800, 450));
                        LoadMemoryScenario(dense, sample);
                        Set(dense.Window, "_currentToolMode", "roaming");
                        Set(dense.Window, "InkCanvasGridForInkReplay", new Grid());
                        Call(dense.Window, "HandleBoardTouchpadWheel",
                            120, false, true, new Point(400, 225));
                        PumpDispatcherFor(TimeSpan.FromMilliseconds(1800));
                        byte[] beforePan = dense.Host.ReadBackPixels();
                        int denseWidth = dense.Host.Engine.PixelWidth;
                        int denseHeight = dense.Host.Engine.PixelHeight;
                        Check(beforePan != null && denseWidth > 0 && denseHeight > 0,
                            "Dense UInk wheel baseline readback failed");
                        long buildsBeforePan = dense.Host.Engine.SceneCacheBuildCount;

                        Call(dense.Window, "HandleBoardTouchpadWheel",
                            120, false, false, new Point(400, 225));
                        PumpDispatcherFor(TimeSpan.FromMilliseconds(1800));
                        byte[] afterPan = dense.Host.ReadBackPixels();
                        Check(!Field<bool>(dense.Host, "_heldWorldPreview")
                              && dense.Host.VisualTransform == null,
                            "Dense UInk wheel did not settle back to the exact surface");
                        Check(dense.Host.Engine.SceneCacheBuildCount > buildsBeforePan,
                            "Dense UInk wheel did not rebuild the exact GPU scene");
                        int changedAlpha = 0;
                        for (int i = 3; i < beforePan.Length; i += 4)
                            if (Math.Abs(beforePan[i] - afterPan[i]) > 12)
                                changedAlpha++;
                        Check(changedAlpha > denseWidth * denseHeight / 20,
                            $"Dense UInk wheel only refreshed {changedAlpha} alpha samples");
                    }
                    finally { dense.Host.Dispose(); }
                }
            }
            finally
            {
                host?.Dispose();
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.AllowSoftwareRasterizer = previousSoftware;
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void TouchpadZoomRefreshesOpenNavigation()
        {
            var window = CreateWindow();
            AddInk(window, StrokeAt(1200, 150));
            Refresh(window);
            var popup = Field<BoardRoamingPopupContent>(window, "BoardRoamingPopupContent");
            var hint = Field<TextBlock>(popup, "ScaleHintText");
            var before = hint.Text;
            try
            {
                Call(window, "ApplyBoardTouchpadDelta", new Matrix(2, 0, 0, 2, 0, 0));
                var liveHint = hint.Text;
                Check(liveHint != before, "Open navigation scale did not update during pinch");
                Refresh(window);
                Check(hint.Text == liveHint, "Navigation scale only becomes correct after reopening/rebuilding bounds");
            }
            finally
            {
                Call(window, "EndBoardTouchpadGesture");
                Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
            }
        }

        private static void CheckInkInPreview(MainWindow window, string step)
        {
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            var popup = Field<BoardRoamingPopupContent>(window, "BoardRoamingPopupContent");
            var world = Field<Rect>(window, "_boardRoamingWorldBounds");
            var viewport = Field<Point>(window, "_boardRoamingViewportWorldPosition");
            var pending = Field<Vector>(window, "_boardRoamingPendingTranslation");
            var bitmap = (BitmapSource)popup.PreviewImageControl.Source;
            foreach (var stroke in canvas.Strokes)
            {
                var bounds = stroke.GetBounds();
                bounds.Offset(viewport.X + pending.X, viewport.Y + pending.Y);
                Check(world.Contains(bounds), $"{step}: ink left the popup preview bounds; ink={bounds}, world={world}");
                var point = stroke.StylusPoints[0].ToPoint() + pending;
                Check(HasDarkPixel(bitmap, PreviewPoint(window, point)), $"{step}: popup preview lost ink pixels");
            }
        }

        private static void PopupRepeatedPanKeepsInkVisible()
        {
            var window = CreateWindow();
            AddInk(window, StrokeAt(200, 150), true);
            Refresh(window);
            Call(window, "AttachBoardRoamingPopupEvents");
            var popup = Field<BoardRoamingPopupContent>(window, "BoardRoamingPopupContent");
            var popupHost = Field<Popup>(window, "BoardRoamingPopup");
            popupHost.Child = popup;
            popup.UpdateLayout();
            var inputDevice = Enum.Parse(typeof(BoardRoamingPopupContent)
                .GetNestedType("DragInputDevice", BindingFlags.NonPublic), "Mouse");
            try
            {
                for (int round = 1; round <= 3; round++)
                {
                    var viewport = Field<Rect>(window, "_boardRoamingViewportInPreview");
                    var point = new Point(viewport.X + viewport.Width / 2, viewport.Y + viewport.Height / 2);
                    Call(popup, "BeginDrag", point, inputDevice);
                    Check(Field<bool>(popup, "_isDragging"), "Popup test could not capture the mouse for a real drag");
                    Call(popup, "MoveDrag", point + new Vector(352, 198));
                    CheckInkInPreview(window, $"Popup drag {round} before release");
                    Call(popup, "EndDrag");
                    // Run the same refresh as the queued post-drag callback, without timing dependencies.
                    Call(window, "RefreshBoardRoamingPopup", false, true);
                    CheckInkInPreview(window, $"Popup drag {round} after release");
                }
            }
            finally
            {
                Call(popup, "EndDrag");
                popupHost.IsOpen = false;
            }
        }

        private static void PopupNearEdgeExpandsPreview()
        {
            var window = CreateWindow();
            AddInk(window, StrokeAt(200, 150));
            Refresh(window);
            Call(window, "AttachBoardRoamingPopupEvents");
            var popup = Field<BoardRoamingPopupContent>(window, "BoardRoamingPopupContent");
            var popupHost = Field<Popup>(window, "BoardRoamingPopup");
            popupHost.Child = popup;
            popup.UpdateLayout();
            var inputDevice = Enum.Parse(typeof(BoardRoamingPopupContent)
                .GetNestedType("DragInputDevice", BindingFlags.NonPublic), "Mouse");
            var world = Field<Rect>(window, "_boardRoamingWorldBounds");
            var viewport = Field<Rect>(window, "_boardRoamingViewportInPreview");
            var movement = Field<Rect>(window, "_boardRoamingPreviewMovementBounds");
            try
            {
                Call(popup, "BeginDrag", new Point(viewport.X + viewport.Width / 2,
                    viewport.Y + viewport.Height / 2), inputDevice);
                Check(Field<bool>(popup, "_isDragging"), "Popup expansion test could not start a drag");
                Call(popup, "SetViewportPosition", movement.Right - viewport.Width * 1.05, viewport.Y);
                Call(window, "RefreshBoardRoamingPopup", false, true);
                var expanded = Field<Rect>(window, "_boardRoamingWorldBounds");
                Check(expanded.Right > world.Right && expanded.Width > world.Width,
                    $"Dragging near the popup edge did not expand its display area: before={world}, after={expanded}");
                Check(Field<bool>(popup, "_isDragging"), "Expanding the preview ended the drag");
                CheckInkInPreview(window, "Popup edge expansion");
            }
            finally
            {
                Call(popup, "EndDrag");
                popupHost.IsOpen = false;
            }
        }

        private static void LateManipulationDoesNotStartRoaming()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            AddInk(window, StrokeAt(200, 150));
            Set(window, "isInMultiTouchMode", true);
            var args = ManipulationDeltaFor(canvas, new Vector(800, 450));
            try
            {
                Call(window, "Main_Grid_ManipulationDelta", canvas, args);
                Check(!Field<bool>(window, "_isBoardRoamingPointerDown") && canvas.RenderTransform.Value.IsIdentity,
                    $"A remaining multi-touch manipulation started an unowned pan: {canvas.RenderTransform.Value}");
                Check(canvas.Strokes[0].StylusPoints[0].X == 200, "A late manipulation rewrote committed ink");
            }
            finally { Call(window, "EndBoardRoaming"); }
        }

        private static void PipelineRebindPreservesRoamingMode()
        {
            var previous = SettingsManager.Settings;
            SettingsManager.Settings = new Settings();
            SettingsManager.Settings.Canvas.InkStyle = 0;
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            try
            {
                foreach (bool multiTouch in new[] { true, false })
                {
                    Set(window, "isInMultiTouchMode", multiTouch);
                    Call(window, "EnsureRealtimeStylusPipelineBinding");
                    Check(canvas.EditingMode == InkCanvasEditingMode.None,
                        $"Rebinding the multi-touch pipeline changed roaming to {canvas.EditingMode}, multiTouch={multiTouch}");
                }
            }
            finally { SettingsManager.Settings = previous; }
        }

        private static void RoamingZoomResumesAfterSingleFingerDropAndCancel()
        {
            var previous = SettingsManager.Settings;
            SettingsManager.Settings = new Settings();
            SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomRoaming = true;
            var window = CreateWindow(false);
            try
            {
                var stroke = new Stroke(new StylusPointCollection(new[]
                {
                    new StylusPoint(100, 100),
                    new StylusPoint(200, 100)
                }));
                AddInk(window, stroke, true);

                // Two fingers down -> zoom in
                Call(window, "BeginBoardRoamingContact", 1, new Point(100, 100));
                Call(window, "BeginBoardRoamingContact", 2, new Point(200, 100));
                Check(Field<bool>(window, "_isBoardRoamingTwoFingerGesture"),
                    "Two contacts must activate board roaming two-finger gesture");
                Call(window, "MoveBoardRoamingContact", 2, new Point(300, 100));
                double widthAfterFirstZoom = stroke.GetBounds().Width;
                Check(widthAfterFirstZoom > 150,
                    $"Expected first roaming zoom to expand stroke width, got {widthAfterFirstZoom}");

                // Simulate hardware drop / LostTouchCapture on finger 2 while finger 1 stays down
                Call(window, "CancelBoardRoamingContact", 2);
                Check(Field<bool>(window, "_isBoardRoamingTwoFingerGesture"),
                    "Dropping one finger during roaming zoom must preserve the remaining finger gesture state");
                Check(Field<List<KeyValuePair<int, Point>>>(window, "_boardRoamingContacts").Count == 1,
                    "Only the dropped contact should be removed");

                // Re-place finger 2 and zoom again without jumping
                Call(window, "BeginBoardRoamingContact", 3, new Point(250, 100));
                Call(window, "MoveBoardRoamingContact", 3, new Point(400, 100));
                double widthAfterSecondZoom = stroke.GetBounds().Width;
                Check(widthAfterSecondZoom > widthAfterFirstZoom * 1.4,
                    $"Expected resumed roaming zoom to continue scaling: first={widthAfterFirstZoom}, second={widthAfterSecondZoom}");

                // End remaining contacts cleanly
                Call(window, "EndBoardRoamingContact", 1);
                Call(window, "EndBoardRoamingContact", 3);
                Check(!Field<bool>(window, "_isBoardRoamingTwoFingerGesture"),
                    "Lifting all contacts must end board roaming two-finger gesture");
            }
            finally { SettingsManager.Settings = previous; }
        }

        private static void BoothDirectTouchZoomResumesAndIgnoresMultiTouchSetting()
        {
            var previous = SettingsManager.Settings;
            SettingsManager.Settings = new Settings();
            SettingsManager.Settings.Gesture.IsEnableMultiTouchModeBooth = true;
            SettingsManager.Settings.Gesture.IsEnableTwoFingerTranslateBooth = false;
            SettingsManager.Settings.Gesture.IsEnableTwoFingerZoomBooth = false;
            var window = CreateWindow(false);
            try
            {
                Set(window, "_isVideoPresenterSpecialMode", true);
                Set(window, "_boothCurrentPhotoIndex", -1);
                Set(window, "_currentToolMode", "roaming");
                Set(window, "_boothPreviewScale", 1.0);
                Set(window, "VideoPresenterFullCanvasScale", new ScaleTransform(1, 1));
                Set(window, "VideoPresenterFullCanvasTranslate", new TranslateTransform(0, 0));

                var began1 = (bool)Call(window, "BeginBoothDirectTouchContact", 1, new Point(100, 100));
                var began2 = (bool)Call(window, "BeginBoothDirectTouchContact", 2, new Point(200, 100));
                Check(began1 && began2,
                    "Video booth roaming must accept direct touch pan/zoom even when booth multi-touch is on and gesture switches are off");

                for (int step = 1; step <= 12; step++)
                    Call(window, "MoveBoothDirectTouchContact", 2, new Point(200 + step * 100.0 / 12, 100));
                double scaleAfterFirstZoom = Field<double>(window, "_boothPreviewScale");
                Check(scaleAfterFirstZoom > 1.7,
                    $"Expected first booth zoom to scale near 2x after smoothing, got {scaleAfterFirstZoom}");

                // Lift finger 2 while keeping finger 1 down, then re-place finger 3
                Call(window, "EndBoothDirectTouchContact", 2);
                Check(Field<bool>(window, "_isBoothDirectTouchGestureActive"),
                    "Lifting one finger in video booth must keep direct touch zoom session alive");

                Call(window, "BeginBoothDirectTouchContact", 3, new Point(200, 100));
                for (int step = 1; step <= 12; step++)
                    Call(window, "MoveBoothDirectTouchContact", 3, new Point(200 + step * 100.0 / 12, 100));
                double scaleAfterSecondZoom = Field<double>(window, "_boothPreviewScale");
                Check(scaleAfterSecondZoom > scaleAfterFirstZoom * 1.6,
                    $"Expected resumed booth zoom to continue scaling: first={scaleAfterFirstZoom}, second={scaleAfterSecondZoom}");

                Call(window, "EndBoothDirectTouchContact", 1);
                Call(window, "EndBoothDirectTouchContact", 3);
                Check(!Field<bool>(window, "_isBoothDirectTouchGestureActive"),
                    "Lifting all contacts in video booth must end the direct touch gesture session");
            }
            finally { SettingsManager.Settings = previous; }
        }

        private static void BoothPalmGestureUsesRobustClustersAndClampsJumps()
        {
            var previous = SettingsManager.Settings;
            MainWindow window = null;
            try
            {
                SettingsManager.Settings = new Settings();
                window = CreateWindow(false);
                AddInk(window, StrokeAt(200, 150));
                Set(window, "InkCanvasGridForInkReplay", new Grid());
                Set(window, "_isVideoPresenterSpecialMode", true);
                Set(window, "_boothCurrentPhotoIndex", -1);
                Set(window, "_currentToolMode", "roaming");
                Set(window, "_boothPreviewScale", 1.0);
                Set(window, "VideoPresenterFullCanvasScale", new ScaleTransform(1, 1));
                Set(window, "VideoPresenterFullCanvasTranslate", new TranslateTransform(0, 0));
                var container = new Grid { Width = 800, Height = 450 };
                container.Measure(new Size(800, 450));
                container.Arrange(new Rect(0, 0, 800, 450));
                Set(window, "VideoPresenterSpecialModeContainer", container);

                var palmContacts = new Dictionary<int, Point>
                {
                    [1] = new Point(100, 100),
                    [2] = new Point(112, 96),
                    [3] = new Point(104, 110),
                    [4] = new Point(320, 100),
                    [5] = new Point(334, 96),
                    [6] = new Point(322, 110)
                };
                foreach (var pair in palmContacts)
                    Check((bool)Call(window, "BeginBoothDirectTouchContact", pair.Key, pair.Value),
                        "Booth roaming did not accept palm contact " + pair.Key);

                for (int step = 1; step <= 8; step++)
                {
                    foreach (int id in new[] { 4, 5, 6 })
                    {
                        Point basePoint = palmContacts[id];
                        Point current = new Point(basePoint.X + step * 60.0 / 8, basePoint.Y);
                        palmContacts[id] = basePoint;
                        Call(window, "MoveBoothDirectTouchContact", id, current);
                    }
                }
                double scaleAfterPalmMove = Field<double>(window, "_boothPreviewScale");
                Check(scaleAfterPalmMove > 1.15 && scaleAfterPalmMove < 1.6,
                    $"Two-palm cluster zoom was not smooth and bounded: {scaleAfterPalmMove}");

                double beforeOutlierScale = Field<double>(window, "_boothPreviewScale");
                Call(window, "MoveBoothDirectTouchContact", 4, new Point(3000, -2000));
                double afterOneOutlierScale = Field<double>(window, "_boothPreviewScale");
                Check(afterOneOutlierScale <= beforeOutlierScale * 1.1,
                    $"A single noisy palm contact caused an unbounded zoom jump: {beforeOutlierScale}->{afterOneOutlierScale}");
                for (int i = 0; i < 30; i++)
                    Call(window, "MoveBoothDirectTouchContact", 4, new Point(3000, -2000));
                double afterOutlierTranslate = Field<double>(window, "_boothPreviewTranslateX");
                double afterOutlierTranslateY = Field<double>(window, "_boothPreviewTranslateY");
                double finalScale = Field<double>(window, "_boothPreviewScale");
                double visible = Math.Min(Math.Max(64, 450 * 0.25), 800 * finalScale);
                double minX = visible - 800 * finalScale;
                double maxX = 800 - visible;
                double visibleY = Math.Min(Math.Max(64, 450 * 0.25), 450 * finalScale);
                double minY = visibleY - 450 * finalScale;
                double maxY = 450 - visibleY;
                Check(afterOutlierTranslate >= minX - 1 && afterOutlierTranslate <= maxX + 1
                      && afterOutlierTranslateY >= minY - 1 && afterOutlierTranslateY <= maxY + 1,
                    $"A noisy palm contact pushed the preview off screen: ({afterOutlierTranslate}, {Field<double>(window, "_boothPreviewTranslateY")})");
            }
            finally
            {
                if (window != null) Call(window, "ResetBoothDirectTouchContacts");
                SettingsManager.Settings = previous;
            }
        }

        private static void BoothRoamingGestureAddsInertiaAfterRelease()
        {
            var previous = SettingsManager.Settings;
            MainWindow window = null;
            try
            {
                SettingsManager.Settings = new Settings();
                window = CreateWindow(false);
                AddInk(window, StrokeAt(200, 150));
                Set(window, "InkCanvasGridForInkReplay", new Grid());
                Set(window, "_isVideoPresenterSpecialMode", true);
                Set(window, "_boothCurrentPhotoIndex", -1);
                Set(window, "_currentToolMode", "roaming");
                Set(window, "_boothPreviewScale", 1.0);
                Set(window, "VideoPresenterFullCanvasScale", new ScaleTransform(1, 1));
                Set(window, "VideoPresenterFullCanvasTranslate", new TranslateTransform(0, 0));
                var container = new Grid { Width = 800, Height = 450 };
                container.Measure(new Size(800, 450));
                container.Arrange(new Rect(0, 0, 800, 450));
                Set(window, "VideoPresenterSpecialModeContainer", container);

                Call(window, "BeginBoothDirectTouchContact", 1, new Point(100, 100));
                System.Threading.Thread.Sleep(25);
                Call(window, "MoveBoothDirectTouchContact", 1, new Point(150, 100));
                System.Threading.Thread.Sleep(25);
                Call(window, "MoveBoothDirectTouchContact", 1, new Point(220, 100));
                System.Threading.Thread.Sleep(25);
                Call(window, "MoveBoothDirectTouchContact", 1, new Point(300, 100));
                double beforeRelease = Field<double>(window, "_boothPreviewTranslateX");
                Call(window, "EndBoothDirectTouchContact", 1);
                Check(Field<bool>(window, "_boothRoamInertiaActive"),
                    "Fast booth roaming release did not start inertia");
                Check(Field<bool>(window, "_boothInkPreviewActive"),
                    "Booth roaming inertia did not keep the ink preview active");
                Call(window, "StepBoothRoamInertia", 0.05);
                double afterStep = Field<double>(window, "_boothPreviewTranslateX");
                Check(afterStep > beforeRelease + 0.5,
                    $"Booth roaming inertia did not continue moving: before={beforeRelease}, after={afterStep}");
                Call(window, "ResetBoothDirectTouchContacts");
                Check(!Field<bool>(window, "_boothRoamInertiaActive"),
                    "Resetting booth touches did not stop roaming inertia");
                Check(!Field<bool>(window, "_boothInkPreviewActive"),
                    "Stopping booth roaming inertia did not commit the ink preview");
            }
            finally
            {
                if (window != null) Call(window, "ResetBoothDirectTouchContacts");
                SettingsManager.Settings = previous;
            }
        }

        public static void BlankOneStrokeRoamBenchmark()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            canvas.Width = 1920;
            canvas.Height = 1080;
            canvas.Measure(new Size(1920, 1080));
            canvas.Arrange(new Rect(0, 0, 1920, 1080));

            var points = new StylusPointCollection();
            for (int i = 0; i < 32; i++)
                points.Add(new StylusPoint(500 + i * 8, 420 + Math.Sin(i * 0.3) * 30, 0.25f + i * 0.015f));
            var stroke = new Stroke(points, new DrawingAttributes
            {
                Color = Colors.Red,
                Width = 4,
                Height = 4,
                IgnorePressure = false
            });
            var host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
            Set(window, "_gpuInkHost", host);
            host.FlushNow();
            canvas.Strokes.Add(stroke);
            host.FlushNow();

            var sw = Stopwatch.StartNew();
            Call(window, "BeginBoardRoaming", InputPoint(canvas, new Point(100, 100)));
            double beginMs = sw.Elapsed.TotalMilliseconds;
            var frames = new double[60];
            for (int i = 1; i <= frames.Length; i++)
            {
                sw.Restart();
                Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(100 + i * 4, 100 + i * 2)));
                host.FlushPendingIfNotBatched();
                frames[i - 1] = sw.Elapsed.TotalMilliseconds;
            }
            bool transformDuring = host.HasPreviewTransform;
            bool previewDuring = Field<bool>(host, "_visualPreviewActive");
            bool worldDuring = Field<bool>(host, "_worldPreviewValid");
            sw.Restart();
            Call(window, "EndBoardRoaming");
            host.FlushPendingIfNotBatched();
            double endMs = sw.Elapsed.TotalMilliseconds;
            Array.Sort(frames);
            Console.WriteLine(
                $"BLANK-ONE-STROKE begin={beginMs:F2}ms p50={frames[30]:F2}ms p95={frames[57]:F2}ms max={frames[59]:F2}ms " +
                $"end={endMs:F2}ms preview={previewDuring} world={worldDuring} segments={host.Engine.SceneSegmentCount} " +
                $"present={(host.UsingD3DImage ? "d3dimage" : "bitmap")}");
            Check(transformDuring && !previewDuring && !worldDuring,
                "Roaming a single freshly drawn stroke must stay on the exact vector GPU preview");
            Check(frames[57] < 24, $"Single-stroke exact roaming p95 too slow: {frames[57]:F2}ms");
            Check(endMs < 40, $"Single-stroke roaming release too slow: {endMs:F2}ms");
            host.Dispose();
        }

        public static void UInkBenchmark()
        {
            string path = Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
                ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads", "132600507_25454c3f.uink");
            if (!System.IO.File.Exists(path)) { Console.WriteLine("SKIP UInkBenchmark"); return; }
            foreach (bool popupOpen in new[] { false, true })
            {
                var sw = Stopwatch.StartNew();
                var read = Ink_Canvas.UInk.UInkReader.Read(path, new Ink_Canvas.UInk.UInkReadOptions { MaterializeContent = false });
                var proj = Ink_Canvas.UInk.UInkPageProjection.Build(read, 1.0, 1.0, null, Ink_Canvas.UInk.UInkConversion.BlockToStroke);
                var page = proj.Pages[proj.CurrentPageDisplayIndex];
                page.EnsureMaterialized();
                double tRead = sw.Elapsed.TotalMilliseconds;

                var window = CreateWindow(popupOpen);
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                canvas.Width = 1920; canvas.Height = 1080;
                canvas.Measure(new Size(1920, 1080));
                canvas.Arrange(new Rect(0, 0, 1920, 1080));
                var host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
                Set(window, "_gpuInkHost", host);

                sw.Restart();
                canvas.Strokes.Add(page.FinalStrokes);
                var tm = Field<TimeMachine>(window, "timeMachine");
                tm.ImportTimeMachineHistory(page.History);
                host?.FlushNow();
                double tInstall = sw.Elapsed.TotalMilliseconds;
                canvas.UpdateLayout();
                if (popupOpen) Refresh(window);
                sw.Restart();
                host?.WarmPreviewCache();
                double tWarm = sw.Elapsed.TotalMilliseconds;
                if (!popupOpen)
                {
                    foreach (float previewScale in new[] { 1.0f, 0.8f, 0.6f, 0.4f, 0.3f, 0.2f })
                    {
                        var preview = Matrix.Identity;
                        preview.ScaleAt(previewScale, previewScale, 800, 450);
                        sw.Restart();
                        host?.SetPreviewTransform(preview);
                        host?.FlushNow();
                        Console.WriteLine($"PREVIEW scale={previewScale:F1} {sw.Elapsed.TotalMilliseconds:F1}ms " +
                            $"visual={host?.VisualTransform != null}");
                    }
                    host?.ClearPreviewTransform(flushIfNeeded: true);
                }

                // Four consecutive two-finger gestures must chain one compact point baseline.
                Set(window, "_currentToolMode", "pen");
                Set(window, "InkCanvasGridForInkReplay", new Grid());
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long managedBeforeGesture = GC.GetTotalMemory(false);
                var gestureBegins = new double[4];
                var gestureEnds = new double[4];
                var gestureFrames = new List<double>(4 * 20);
                for (int gesture = 0; gesture < gestureBegins.Length; gesture++)
                {
                    sw.Restart();
                    Call(window, "BeginExternalCanvasGestureHistory");
                    gestureBegins[gesture] = sw.Elapsed.TotalMilliseconds;
                    for (int i = 0; i < 20; i++)
                    {
                        var delta = Matrix.Identity;
                        double frameScale = 1.002 + i * 0.0001;
                        delta.ScaleAt(frameScale, frameScale, 800, 450);
                        delta.Translate(0.25, 0.15);
                        sw.Restart();
                        Call(window, "ApplyCanvasGestureTransformation", delta, new Vector(frameScale, frameScale), true, null);
                        host?.FlushPendingIfNotBatched();
                        gestureFrames.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    sw.Restart();
                    Call(window, "CommitExternalCanvasGestureHistory");
                    gestureEnds[gesture] = sw.Elapsed.TotalMilliseconds;
                }
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long managedAfterGesture = GC.GetTotalMemory(false);
                var gestureHistory = tm.ExportTimeMachineHistory();
                int chainStart = page.History.Length;
                Check(gestureHistory.Length >= chainStart + gestureBegins.Length
                      && gestureHistory[chainStart].HasAffineTransform
                      && gestureHistory[chainStart].AffineAfterPoints != null
                      && gestureHistory.Skip(chainStart + 1).Take(gestureBegins.Length - 1)
                          .All(entry => entry.HasAffineTransform && entry.AffineAfterPoints == null),
                    "Consecutive affine canvas gestures must chain a single point snapshot");
                Set(window, "_currentToolMode", "roaming");

                // Commit 30 user strokes (exercises TimeMachine compaction + GPU incremental append).
                var commits = new double[30];
                for (int i = 0; i < commits.Length; i++)
                {
                    var pts = new StylusPointCollection();
                    for (int j = 0; j < 40; j++) pts.Add(new StylusPoint(200 + i * 10 + j, 300 + Math.Sin(j * 0.3) * 20));
                    var s = new Stroke(pts);
                    sw.Restart();
                    canvas.Strokes.Add(s);
                    tm.CommitStrokeUserInputHistory(new StrokeCollection { s });
                    host?.FlushPendingIfNotBatched();
                    commits[i] = sw.Elapsed.TotalMilliseconds;
                }

                // Real input dispatches between edits and gestures; rebuild the gesture cache
                // before measuring the next roaming interaction rather than on its first frame.
                host?.WarmPreviewCache();
                sw.Restart();
                Call(window, "BeginBoardRoaming", InputPoint(canvas, new Point(100, 100)));
                host?.FlushPendingIfNotBatched();
                double beginMs = sw.Elapsed.TotalMilliseconds;
                var samples = new double[30];
                for (int i = 1; i <= samples.Length; i++)
                {
                    sw.Restart();
                    Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(100 + i * 2, 100 + i)));
                    host?.FlushPendingIfNotBatched();
                    samples[i - 1] = sw.Elapsed.TotalMilliseconds;
                }
                sw.Restart();
                Call(window, "EndBoardRoaming");
                double endMs = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                Call(window, "BeginBoardRoamingTwoFingerGesture");
                double twoFingerBeginMs = sw.Elapsed.TotalMilliseconds;
                var twoFingerFrames = new double[20];
                for (int i = 1; i <= twoFingerFrames.Length; i++)
                {
                    sw.Restart();
                    Call(window, "ApplyBoardRoamingTwoFingerGesture",
                        new Point(300, 300), new Point(500, 300),
                        new Point(300 - i, 300 + i * 0.5), new Point(500 + i, 300 + i * 0.5));
                    Call(window, "RefreshBoardRoamingPopup", false);
                    host?.FlushPendingIfNotBatched();
                    twoFingerFrames[i - 1] = sw.Elapsed.TotalMilliseconds;
                }
                sw.Restart();
                Call(window, "EndBoardRoamingTwoFingerGesture");
                double twoFingerEndMs = sw.Elapsed.TotalMilliseconds;
                Array.Sort(twoFingerFrames);
                double commitMax = commits.Max(), commitAvg = commits.Average();
                Array.Sort(samples);
                Console.WriteLine($"BENCH UInk strokes={canvas.Strokes.Count} history={page.History.Length} popup={popupOpen} gpu={host?.IsActive} " +
                    $"sceneSeg={host?.Engine.SceneSegmentCount} previewSeg={host?.Engine.PreviewSceneSegmentCount} " +
                    $"device=[{host?.Engine.DeviceSummary}] present={(host?.UsingD3DImage == true ? "d3dimage" : "bitmap")} " +
                    $"read={tRead:F0}ms install={tInstall:F0}ms commit-avg={commitAvg:F2}ms commit-max={commitMax:F2}ms " +
                    $"warm={tWarm:F0}ms " +
                    $"gesture4(begin=[{string.Join(",", gestureBegins.Select(x => x.ToString("F1")))}] avg={gestureFrames.Average():F2} " +
                    $"end=[{string.Join(",", gestureEnds.Select(x => x.ToString("F1")))}] retained={(managedAfterGesture - managedBeforeGesture) / 1048576.0:F1}MB) " +
                    $"begin={beginMs:F2}ms move-p50={samples[15]:F2}ms move-p95={samples[28]:F2}ms move-max={samples[29]:F2}ms end={endMs:F2}ms " +
                    $"roam2f(begin={twoFingerBeginMs:F1}ms avg={twoFingerFrames.Average():F2}ms p95={twoFingerFrames[17]:F2}ms max={twoFingerFrames[19]:F2}ms end={twoFingerEndMs:F1}ms) " +
                    $"tmHistory={tm.ExportTimeMachineHistory().Length}");
                Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
                host?.Dispose();
            }
        }

        private static double MeanAlphaDelta(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length || a.Length == 0) return double.NaN;
            long total = 0;
            int count = a.Length / 4;
            for (int i = 3; i < a.Length; i += 4)
                total += Math.Abs(a[i] - b[i]);
            return total / (double)count;
        }

        private static (int X, int Y, double Error) BestBlurredShift(
            byte[] preview, byte[] exact, int width, int height)
        {
            const int block = 8;
            int bw = width / block, bh = height / block;
            if (preview == null || exact == null || preview.Length != exact.Length)
                return (0, 0, double.NaN);
            var a = new double[bw * bh];
            var b = new double[bw * bh];
            for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                long sumA = 0, sumB = 0;
                for (int y = 0; y < block; y++)
                for (int x = 0; x < block; x++)
                {
                    int px = bx * block + x, py = by * block + y;
                    sumA += preview[(py * width + px) * 4 + 3];
                    sumB += exact[(py * width + px) * 4 + 3];
                }
                a[by * bw + bx] = sumA / (double)(block * block);
                b[by * bw + bx] = sumB / (double)(block * block);
            }
            double best = double.PositiveInfinity;
            int bestX = 0, bestY = 0;
            for (int dy = -12; dy <= 12; dy++)
            for (int dx = -12; dx <= 12; dx++)
            {
                double sum = 0;
                int count = 0;
                for (int y = 12; y < bh - 12; y++)
                for (int x = 12; x < bw - 12; x++)
                {
                    sum += Math.Abs(a[y * bw + x] - b[(y - dy) * bw + x - dx]);
                    count++;
                }
                double error = sum / Math.Max(1, count);
                if (error >= best) continue;
                best = error;
                bestX = dx * block;
                bestY = dy * block;
            }
            return (bestX, bestY, best);
        }

        public static void UInkMemoryAudit()
        {
            string path = Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
                ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads", "132600507_25454c3f.uink");
            if (!System.IO.File.Exists(path)) { Console.WriteLine("SKIP UInkMemoryAudit"); return; }

            var scenario = CreateEmptyMemoryScenario();
            var process = Process.GetCurrentProcess();
            ForceGc();
            process.Refresh();
            long beforeOpen = GC.GetTotalMemory(true);
            long privateBeforeOpen = process.PrivateMemorySize64;
            LoadMemoryScenario(scenario, path);
            ForceGc();
            process.Refresh();
            long afterOpen = GC.GetTotalMemory(true);
            long privateAfterOpen = process.PrivateMemorySize64;
            int openSegments = scenario.Host.Engine.SceneSegmentCount;
            int openPixels = scenario.Host.Engine.PixelWidth * scenario.Host.Engine.PixelHeight;
            bool previewCached = Field<System.Windows.Media.Imaging.BitmapSource>(scenario.Host, "_worldPreviewBitmap") != null;

            ClearMemoryScenario(scenario);
            ForceGc();
            long afterClear = GC.GetTotalMemory(true);
            ForceGc();
            long afterClearCompact = GC.GetTotalMemory(true);
            process.Refresh();
            long privateAfterClear = process.PrivateMemorySize64;
            Console.WriteLine(
                $"MEMORY UInk before={beforeOpen / 1048576.0:F1}MiB afterOpen={afterOpen / 1048576.0:F1}MiB " +
                $"afterClear={afterClear / 1048576.0:F1}MiB compact={afterClearCompact / 1048576.0:F1}MiB " +
                $"deltaOpen={(afterOpen - beforeOpen) / 1048576.0:F1}MiB deltaClear={(afterClearCompact - beforeOpen) / 1048576.0:F1}MiB " +
                $"privateBefore={privateBeforeOpen / 1048576.0:F1}MiB privateOpen={privateAfterOpen / 1048576.0:F1}MiB " +
                $"privateClear={privateAfterClear / 1048576.0:F1}MiB privateDelta={(privateAfterClear - privateBeforeOpen) / 1048576.0:F1}MiB " +
                $"rawAlive={scenario.RawPoints.IsAlive} strokeAlive={scenario.FirstStroke.IsAlive} " +
                $"segments={openSegments}->{scenario.Host.Engine.SceneSegmentCount} pixels={openPixels}->{scenario.Host.Engine.PixelWidth * scenario.Host.Engine.PixelHeight} " +
                $"preview={previewCached}->{Field<System.Windows.Media.Imaging.BitmapSource>(scenario.Host, "_worldPreviewBitmap") != null}");
            Check(!scenario.RawPoints.IsAlive, "UInk raw point array should be released after explicit clear");
            Check(!scenario.FirstStroke.IsAlive, "WPF stroke should be released after explicit clear");
            Check(scenario.Host.Engine.SceneSegmentCount == 0, "GPU scene cache should be released after explicit clear");
            Check(scenario.Host.Engine.PixelWidth == 0 && scenario.Host.Engine.PixelHeight == 0, "GPU surfaces should be released after explicit clear");
            var board = Field<Array>(scenario.Window, "_uinkBoard");
            var histories = Field<TimeMachineHistory[][]>(scenario.Window, "TimeMachineHistories");
            Check(histories[1] == null, "Stored whiteboard history must be cleared");
            var slot = board.GetValue(1);
            Check(slot == null || slot.GetType().GetField("SavedHistory", Members)?.GetValue(slot) == null,
                "UInk board slot must not keep saved history alive");
            Check(afterClearCompact - beforeOpen < 24L * 1024 * 1024,
                $"Managed memory should return close to the pre-open state, delta={(afterClearCompact - beforeOpen) / 1048576.0:F1}MiB");
            Check(privateAfterClear - privateBeforeOpen < 64L * 1024 * 1024,
                $"Committed memory should return close to the pre-open state, delta={(privateAfterClear - privateBeforeOpen) / 1048576.0:F1}MiB " +
                $"(open={(privateAfterOpen - privateBeforeOpen) / 1048576.0:F1}MiB)");
        }

        public static void UInkOneStrokeRoamBenchmark()
        {
            string path = Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
                ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads", "132600507_25454c3f.uink");
            if (!System.IO.File.Exists(path)) { Console.WriteLine("SKIP UInkOneStrokeRoamBenchmark"); return; }

            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            canvas.Width = 1920;
            canvas.Height = 1080;
            canvas.Measure(new Size(1920, 1080));
            canvas.Arrange(new Rect(0, 0, 1920, 1080));

            var read = Ink_Canvas.UInk.UInkReader.Read(path, new Ink_Canvas.UInk.UInkReadOptions { MaterializeContent = false });
            var projection = Ink_Canvas.UInk.UInkPageProjection.Build(read, 1, 1, null, Ink_Canvas.UInk.UInkConversion.BlockToStroke);
            var page = projection.Pages[0];
            page.EnsureMaterialized();
            var tm = Field<TimeMachine>(window, "timeMachine");
            canvas.Strokes.Add(page.FinalStrokes);
            tm.ImportTimeMachineHistory(page.History);
            var host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
            Set(window, "_gpuInkHost", host);
            host.FlushNow();
            host.WarmPreviewCache();
            Set(window, "_currentToolMode", "roaming");
            Set(window, "InkCanvasGridForInkReplay", new Grid());

            var added = new Stroke(new StylusPointCollection
            {
                new StylusPoint(600, 420, 0.2f),
                new StylusPoint(720, 460, 0.6f),
                new StylusPoint(840, 430, 0.8f)
            }, new DrawingAttributes { Color = Colors.Red, Width = 4, Height = 4, IgnorePressure = false });
            canvas.Strokes.Add(added);
            tm.CommitStrokeUserInputHistory(new StrokeCollection { added });
            host.FlushPendingIfNotBatched();
            long sceneBuildsBeforeMutation = host.Engine.SceneCacheBuildCount;
            var changedPoints = added.StylusPoints.Clone();
            changedPoints.Add(new StylusPoint(900, 450, 0.5f));
            added.StylusPoints = changedPoints;
            host.FlushPendingIfNotBatched();

            bool previewBefore = Field<bool>(host, "_visualPreviewActive");
            bool worldBefore = Field<bool>(host, "_worldPreviewValid");
            var process = Process.GetCurrentProcess();
            long wsBefore = process.WorkingSet64;
            long privateBefore = process.PrivateMemorySize64;
            long managedBefore = GC.GetTotalMemory(false);
            var sw = Stopwatch.StartNew();
            Call(window, "BeginBoardRoaming", InputPoint(canvas, new Point(100, 100)));
            double beginMs = sw.Elapsed.TotalMilliseconds;
            var frames = new double[30];
            for (int i = 1; i <= frames.Length; i++)
            {
                sw.Restart();
                Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(100 + i * 4, 100 + i * 2)));
                host.FlushPendingIfNotBatched();
                frames[i - 1] = sw.Elapsed.TotalMilliseconds;
            }
            bool previewDuring = Field<bool>(host, "_visualPreviewActive");
            bool worldDuring = Field<bool>(host, "_worldPreviewValid");
            bool heldDuring = Field<bool>(host, "_heldWorldPreview");
            double endMs;
            sw.Restart();
            Call(window, "EndBoardRoaming");
            endMs = sw.Elapsed.TotalMilliseconds;
            host.FlushPendingIfNotBatched();
            canvas.Dispatcher.Invoke(new Action(() => { }),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            double commitMs = sw.Elapsed.TotalMilliseconds - endMs;
            bool heldAfter = Field<bool>(host, "_heldWorldPreview");
            bool worldAfterPump = Field<bool>(host, "_worldPreviewValid");
            bool previewAfterPump = Field<bool>(host, "_visualPreviewActive");
            long sceneBuildsAfter = host.Engine.SceneCacheBuildCount;
            process.Refresh();
            long wsAfter = process.WorkingSet64;
            long privateAfter = process.PrivateMemorySize64;
            long managedAfter = GC.GetTotalMemory(false);
            int surfacePixels = host.Engine.PixelWidth * host.Engine.PixelHeight;
            var overlay = Field<List<Stroke>>(host, "_worldPreviewOverlaySources");
            int overlayCount = overlay.Count;
            Stroke overlaySource = overlayCount > 0 ? overlay[0] : null;
            Point overlayPoint = overlaySource?.StylusPoints[0].ToPoint() ?? default;

            canvas.Strokes.Clear();
            tm.ClearStrokeHistory();
            host.ReleaseEmptySurfaceNow();
            ForceGc();
            process.Refresh();
            long wsReleased = process.WorkingSet64;
            long privateReleased = process.PrivateMemorySize64;
            long managedReleased = GC.GetTotalMemory(true);
            Array.Sort(frames);
            Check(previewDuring && worldDuring && heldAfter,
                "Extending a dense page with one stroke must keep the prepared world preview active");
            Check(worldBefore && worldAfterPump && !previewAfterPump
                  && sceneBuildsAfter == sceneBuildsBeforeMutation,
                "Per-point stroke invalidation and queued dispatcher flushes must not rebuild the dense scene");
            Check(overlayCount == 1 && ReferenceEquals(overlaySource, added),
                $"Expected one live preview overlay source, got {overlayCount}");
            Near(overlayPoint, added.StylusPoints[0].ToPoint(),
                "Incremental overlay source must follow the committed roaming transform");
            Check(commitMs < 150, $"One-stroke roaming settlement should not rebuild the full scene: {commitMs:F1}ms");
            Check(frames[28] < 50, $"One-stroke roaming p95 too slow: {frames[28]:F2}ms");
            Check(host.Engine.PixelWidth == 0 && host.Engine.PixelHeight == 0,
                "Explicit release after the one-stroke test must free GPU surfaces");
            Check(wsAfter - wsReleased > surfacePixels && privateAfter - privateReleased > surfacePixels,
                $"Releasing surfaces must return committed memory: WS={wsAfter - wsReleased}, private={privateAfter - privateReleased}");
            Console.WriteLine(
                $"ONE-STROKE begin={beginMs:F1}ms p50={frames[15]:F2}ms p95={frames[28]:F2}ms max={frames[29]:F2}ms " +
                $"end={endMs:F1}ms commitSettle={commitMs:F1}ms preview={previewBefore}->{previewDuring} world={worldBefore}->{worldDuring} held={heldDuring}->{heldAfter} " +
                $"managed={(managedAfter - managedBefore) / 1048576.0:F1}MiB WS={(wsAfter - wsBefore) / 1048576.0:F1}MiB private={(privateAfter - privateBefore) / 1048576.0:F1}MiB " +
                $"releasedWS={(wsAfter - wsReleased) / 1048576.0:F1}MiB releasedPrivate={(privateAfter - privateReleased) / 1048576.0:F1}MiB " +
                $"managedReleased={(managedReleased - managedBefore) / 1048576.0:F1}MiB " +
                $"surface={host.Engine.PixelWidth}x{host.Engine.PixelHeight} present={(host.UsingD3DImage ? "d3dimage" : "bitmap")}");
            host.Dispose();
        }

        public static void UInkSelectionTransformBenchmark()
        {
            string path = Environment.GetEnvironmentVariable("INKCANVAS_UINK_SAMPLE")
                ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Downloads", "132600507_25454c3f.uink");
            if (!System.IO.File.Exists(path)) { Console.WriteLine("SKIP UInkSelectionTransformBenchmark"); return; }

            var scenario = CreateEmptyMemoryScenario();
            LoadMemoryScenario(scenario, path);
            var window = scenario.Window;
            var canvas = scenario.Canvas;
            var host = scenario.Host;
            var overlay = new ImageSelectionOverlay { Visibility = Visibility.Collapsed };
            var highlight = new VisualCanvas { Visibility = Visibility.Collapsed };
            Set(window, "ImageSelectionOverlay", overlay);
            Set(window, "SelectedInkHighlightLayer", highlight);
            Set(window, "_selectedElements", new HashSet<FrameworkElement>());
            Set(window, "_strokeTransformInitialPoints", new Dictionary<Stroke, StylusPointCollection>());
            Set(window, "_strokeTransformInitialAttributes", new Dictionary<Stroke, DrawingAttributes>());
            Set(window, "_elementInitialStates",
                new Dictionary<FrameworkElement, MainWindow.ElementTransformSnapshot>());
            ForceGc();
            var process = Process.GetCurrentProcess();
            process.Refresh();
            long privateBefore = process.PrivateMemorySize64;
            long managedBefore = GC.GetTotalMemory(false);

            var selected = new StrokeCollection();
            selected.Add(canvas.Strokes);
            canvas.Select(selected);
            var sw = Stopwatch.StartNew();
            window.UpdateCompositeSelectionOverlay();
            double highlightMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            Call(window, "PrepareCompositeTransformBaseline");
            Call(window, "BeginCompositeSelectionPreview");
            double previewBuildMs = sw.Elapsed.TotalMilliseconds;
            Check(Field<bool>(window, "_selectionPreviewSessionActive")
                  && host.IsSelectionPreviewActive,
                "Selection must use the GPU selection preview");

            long sceneBuilds = host.Engine.SceneCacheBuildCount;
            var pointsBefore = canvas.Strokes[0].StylusPoints.Clone();
            var frames = new double[40];
            for (int i = 1; i <= frames.Length; i++)
            {
                sw.Restart();
                Call(window, "ApplySelectionTwoFingerTransform",
                    new Vector(i == 1 ? 0.5 : 0.25, 0.1),
                    1.0 + 0.0005, i == 1 ? 0.25 : 0.1, new Point(800, 450));
                frames[i - 1] = sw.Elapsed.TotalMilliseconds;
            }
            Check(NearPoints(canvas.Strokes[0].StylusPoints[0].ToPoint(), pointsBefore[0].ToPoint(), 0.01),
                "Selection preview must not mutate stroke points while dragging");
            Check(host.Engine.SceneCacheBuildCount == sceneBuilds,
                "Selection gesture frames must not rebuild the GPU scene cache");

            sw.Restart();
            Call(window, "CommitCompositeTransformHistory");
            double commitMs = sw.Elapsed.TotalMilliseconds;
            Check(!NearPoints(canvas.Strokes[0].StylusPoints[0].ToPoint(), pointsBefore[0].ToPoint(), 0.5),
                "Selection commit must write the accumulated transform to stroke points");
            Check(host.IsSelectionPreviewHeld,
                "Selection commit must keep the already-correct preview visible while GPU redraw is deferred");

            long buildsAfterCommit = host.Engine.SceneCacheBuildCount;
            Call(window, "PrepareCompositeTransformBaseline");
            Call(window, "BeginCompositeSelectionPreview");
            Check(host.IsSelectionPreviewActive && host.IsSelectionPreviewHeld == false,
                "A repeated selection gesture must reuse the held preview");
            var secondFrames = new double[15];
            for (int i = 0; i < secondFrames.Length; i++)
            {
                sw.Restart();
                window.MoveCompositeSelection(new Vector(0.2, -0.1));
                secondFrames[i] = sw.Elapsed.TotalMilliseconds;
            }
            Check(host.Engine.SceneCacheBuildCount == buildsAfterCommit,
                "Repeated selection gestures must not rebuild the GPU scene cache");
            sw.Restart();
            Call(window, "CommitCompositeTransformHistory");
            double secondCommitMs = sw.Elapsed.TotalMilliseconds;
            Array.Sort(secondFrames);
            process.Refresh();
            long privateAfter = process.PrivateMemorySize64;
            long managedAfter = GC.GetTotalMemory(false);

            canvas.Select(new StrokeCollection());
            Call(window, "ClearAllSelection");
            canvas.Strokes.Clear();
            scenario.History.ClearStrokeHistory();
            Call(window, "ReleaseWhiteboardPageMemory", 1);
            host.ReleaseEmptySurfaceNow();
            ForceGc();
            process.Refresh();
            long privateReleased = process.PrivateMemorySize64;
            Array.Sort(frames);
            Console.WriteLine(
                $"SELECTION-UINK highlight={highlightMs:F1}ms previewBuild={previewBuildMs:F1}ms " +
                $"p50={frames[20]:F2}ms p95={frames[38]:F2}ms max={frames[39]:F2}ms commit={commitMs:F1}ms " +
                $"repeatP95={secondFrames[13]:F2}ms repeatCommit={secondCommitMs:F1}ms " +
                $"private=+{(privateAfter - privateBefore) / 1048576.0:F1}MiB " +
                $"released={(privateAfter - privateReleased) / 1048576.0:F1}MiB " +
                $"managed=+{(managedAfter - managedBefore) / 1048576.0:F1}MiB " +
                $"surface={host.Engine.PixelWidth}x{host.Engine.PixelHeight}");
            Check(frames[38] < 20, $"Selection transform p95 too slow: {frames[38]:F2}ms");
            Check(commitMs < 500, $"Selection commit too slow: {commitMs:F1}ms");
            Check(secondFrames[13] < 10, $"Repeated selection move p95 too slow: {secondFrames[13]:F2}ms");
            Check(host.Engine.PixelWidth == 0 && host.Engine.PixelHeight == 0,
                "Selection benchmark must release GPU surfaces after clearing the page");
            Check(Field<System.Windows.Media.Imaging.BitmapSource>(host, "_selectionPreviewBitmap") == null
                  && Field<System.Windows.Media.Imaging.BitmapSource>(host, "_selectionBaseBitmap") == null,
                "Selection preview bitmaps must be released with the cleared page");
            host.Dispose();
        }

        private static bool NearPoints(Point a, Point b, double tolerance)
            => Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;

        private sealed class UInkMemoryScenario
        {
            internal MainWindow Window;
            internal WpfInkCanvas Canvas;
            internal Ink_Canvas.Ink.Gpu.GpuInkCanvasHost Host;
            internal TimeMachine History;
            internal WeakReference RawPoints;
            internal WeakReference FirstStroke;
        }

        private static UInkMemoryScenario CreateEmptyMemoryScenario()
        {
            var window = CreateWindow(false);
            var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
            canvas.Width = 1920;
            canvas.Height = 1080;
            canvas.Measure(new Size(1920, 1080));
            canvas.Arrange(new Rect(0, 0, 1920, 1080));
            Set(window, "TimeMachineHistories", new TimeMachineHistory[101][]);
            Set(window, "savedMultiTouchModeStates", new bool[101]);
            Set(window, "_whiteboardTotalCount", 1);
            Set(window, "_uinkWorkspaceIds", new string[3]);
            var boardField = typeof(MainWindow).GetField("_uinkBoard", Members);
            boardField.SetValue(window, Array.CreateInstance(boardField.FieldType.GetElementType(), 101));
            var sessionsField = typeof(MainWindow).GetField("_uinkSessions", Members);
            sessionsField.SetValue(window, Array.CreateInstance(sessionsField.FieldType.GetElementType(), 3));
            var host = Ink_Canvas.Ink.Gpu.GpuInkCanvasHost.TryAttach(canvas);
            Set(window, "_gpuInkHost", host);
            return new UInkMemoryScenario
            {
                Window = window,
                Canvas = canvas,
                Host = host,
                History = Field<TimeMachine>(window, "timeMachine")
            };
        }

        private static void LoadMemoryScenario(UInkMemoryScenario scenario, string path)
        {
            var read = Ink_Canvas.UInk.UInkReader.Read(path, new Ink_Canvas.UInk.UInkReadOptions { MaterializeContent = false });
            var projection = Ink_Canvas.UInk.UInkPageProjection.Build(read, 1, 1, null, Ink_Canvas.UInk.UInkConversion.BlockToStroke);
            var page = projection.Pages[0];
            page.EnsureMaterialized();
            Set(scenario.Window, "_whiteboardTotalCount", projection.Pages.Count);
            scenario.Window.IndexUInkWhiteboard(projection, projection.Pages.Count, new DpiScale(1, 1));
            var histories = Field<TimeMachineHistory[][]>(scenario.Window, "TimeMachineHistories");
            histories[1] = page.History;
            var board = Field<Array>(scenario.Window, "_uinkBoard");
            var slot = board.GetValue(1);
            var slotType = slot.GetType();
            slotType.GetField("Pending", Members).SetValue(slot, null);
            slotType.GetField("SavedHistory", Members).SetValue(slot, page.History);

            var sessions = Field<Array>(scenario.Window, "_uinkSessions");
            sessions.SetValue(new MainWindow.UInkSession(path, projection), (int)Ink_Canvas.UInk.UInkWorkspaceType.Whiteboard);
            projection.ReleasePages();

            var rawPoints = page.Items.Select(item => item.Block).OfType<Ink_Canvas.UInk.UInkInk>()
                .Select(ink => ink.Points).FirstOrDefault();
            scenario.RawPoints = new WeakReference(rawPoints);
            scenario.Canvas.Strokes.Add(page.FinalStrokes);
            scenario.History.ImportTimeMachineHistory(page.History);
            scenario.FirstStroke = new WeakReference(scenario.Canvas.Strokes[0]);
            scenario.Host.FlushNow();
            scenario.Host.WarmPreviewCache();
        }

        private static void ClearMemoryScenario(UInkMemoryScenario scenario)
        {
            scenario.Canvas.Strokes.Clear();
            scenario.History.ClearStrokeHistory();
            Call(scenario.Window, "ReleaseWhiteboardPageMemory", 1);
            scenario.Host.ReleaseEmptySurfaceNow();
        }

        private static void ForceGc()
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        }

        public static void Benchmark()
        {
            foreach (int count in new[] { 1000, 5000, 10000 })
            foreach (bool popupOpen in new[] { false, true })
            {
                var window = CreateWindow(popupOpen);
                var canvas = Field<WpfInkCanvas>(window, "inkCanvas");
                int changes = 0;
                for (int i = 0; i < count; i++)
                {
                    var points = new StylusPointCollection();
                    double x = i % 100 * 6;
                    double y = i / 100 % 50 * 6;
                    for (int j = 0; j < 64; j++)
                        points.Add(new StylusPoint(x + j * 0.3, y + Math.Sin(j * 0.2) * 2));
                    var stroke = new Stroke(points);
                    AddInk(window, stroke, true);
                    stroke.StylusPointsChanged += (sender, e) => changes++;
                }
                canvas.UpdateLayout();
                if (popupOpen) Refresh(window);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                var stopwatch = Stopwatch.StartNew();
                Call(window, "BeginBoardRoaming", InputPoint(canvas, new Point(100, 100)));
                double beginMs = stopwatch.Elapsed.TotalMilliseconds;
                var samples = new double[30];
                for (int i = 1; i <= samples.Length; i++)
                {
                    stopwatch.Restart();
                    Call(window, "MoveBoardRoaming", InputPoint(canvas, new Point(100 + i * 2, 100 + i)));
                    samples[i - 1] = stopwatch.Elapsed.TotalMilliseconds;
                }
                long moveAllocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                int moveChanges = changes;
                stopwatch.Restart();
                Call(window, "EndBoardRoaming");
                double endMs = stopwatch.Elapsed.TotalMilliseconds;
                int histories = Field<TimeMachine>(window, "timeMachine").ExportTimeMachineHistory().Length;
                Array.Sort(samples);
                Console.WriteLine($"BENCH Roaming strokes={count} popup={popupOpen} begin={beginMs:F2}ms " +
                    $"move-p50={samples[15]:F2}ms move-p95={samples[28]:F2}ms move-max={samples[29]:F2}ms " +
                    $"begin+move-alloc={moveAllocated / 1024.0 / 1024.0:F2}MiB move-changes={moveChanges} " +
                    $"total-changes={changes} end={endMs:F2}ms histories={histories}");
                Field<Popup>(window, "BoardRoamingPopup").IsOpen = false;
            }
        }

    }
}
