using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Composition;
using Ink_Canvas.Models;
using Ink_Canvas.UInk;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Ink_Canvas.WorkflowAutomation;
using HandyControl.Themes;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Application = System.Windows.Application;
using Brushes = System.Windows.Media.Brushes;
using Cursor = System.Windows.Input.Cursor;
using Cursors = System.Windows.Input.Cursors;
using DpiChangedEventArgs = System.Windows.DpiChangedEventArgs;
using File = System.IO.File;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        // 每一页一个Canvas对象
        private List<System.Windows.Controls.Canvas> whiteboardPages = new List<System.Windows.Controls.Canvas>();
        private int currentPageIndex;
        private System.Windows.Controls.Canvas currentCanvas;
        internal AutoUpdateHelper.UpdateLineGroup AvailableLatestLineGroup;
        private int _criticalUpdateEnforcementScheduled;
        private bool _criticalUpdateWindowOpen;
        private CancellationTokenSource _policyDeadlineCheckCancellation;

        // 全局快捷键管理器
        private GlobalHotkeyManager _globalHotkeyManager;
        internal GlobalHotkeyManager GlobalHotkeyManagerInstance => _globalHotkeyManager;

        // PPT PageUp/PageDown 低级键盘钩子
        private PPTPageKeyHook _pptPageKeyHook;

        // 墨迹渐隐管理器
        private InkFadeManager _inkFadeManager;
        // 暴露给插件墨迹特效服务的入口（未初始化时为 null）
        internal InkFadeManager InkFadeManagerInstance => _inkFadeManager;
        private readonly CancellationTokenSource _notificationProviderCancellation = new CancellationTokenSource();
        private AnnouncementService _announcementService;

        // 悬浮窗拦截管理器
        public FloatingWindowInterceptorManager _floatingWindowInterceptorManager;

        // 窗口概览模型
        private WindowOverviewModel _windowOverviewModel;
        public WindowOverviewModel WindowOverviewModel => _windowOverviewModel ??= new WindowOverviewModel();

        // 设置面板相关状态
        // _isApplyingLanguageFromSettings migrated to AppearancePage
        internal bool _isReloadingForLanguageChange;

        // 全屏处理状态标志
        public bool isFullScreenApplied = false;
        private bool _isPluginFullScreenApplied;

        internal bool IsPluginFullScreenApplied => _isPluginFullScreenApplied;
        private bool IsAnnotationCanvasActive =>
            GridTransparencyFakeBackground?.Background != null &&
            GridTransparencyFakeBackground.Background != Brushes.Transparent;
        private bool IsAvoidFullScreenEnabled =>
            Settings?.Advanced?.AvoidFullScreenPolicy != AvoidFullScreenPolicy.Disabled;
        private bool UseWorkingAreaForFloatingBar =>
            Settings?.Advanced?.AvoidFullScreenPolicy == AvoidFullScreenPolicy.WorkArea;

        private int _boothResolutionWidth = 1920;
        private int _boothResolutionHeight = 1080;
        public int BoothResolutionWidth => _boothResolutionWidth;
        public int BoothResolutionHeight => _boothResolutionHeight;

        private static readonly object _cursorLock = new object();
        private static Cursor _cachedBuiltInPenCursor = null;
        private static readonly Dictionary<string, Cursor> _cachedCustomCursors =
            new Dictionary<string, Cursor>(StringComparer.OrdinalIgnoreCase);

        public static void ClearCustomCursorCache()
        {
            lock (_cursorLock)
            {
                foreach (var cursor in _cachedCustomCursors.Values)
                {
                    try { cursor?.Dispose(); } catch { }
                }
                _cachedCustomCursors.Clear();
            }
        }

        internal static DateTime? TrayTemporaryShowUntilUtc;

        // Phase 1: Cursor_Icon / Pen_Icon 原为 XAML 自动生成字段，迁移到 ToolbarRegistry 动态注入后
        // 由 ToolbarHost 在 Window_Loaded 中回填。外部代码 (MW_AutoTheme / MW_FloatingBarIcons 等)
        // 以原字段名继续访问，无需修改。
        internal ToolbarImageButton Cursor_Icon { get; private set; }
        internal ToolbarImageButton Pen_Icon { get; private set; }

        internal ToolbarHost ToolbarHost { get; private set; }

        // Board-prefixed buttons: originally XAML auto-generated fields, now delegated to BoardToolsPopupContent
        internal ToolMenuButton BoardTimerToolBtn => BoardToolsPopupContent?.TimerBtn;
        internal ToolMenuButton BoardRandomDrawToolBtn => BoardToolsPopupContent?.RandomDrawBtn;
        internal ToolMenuButton BoardSingleDrawToolBtn => BoardToolsPopupContent?.SingleDrawBtn;
        internal ToolMenuButton BoardSaveToolBtn => BoardToolsPopupContent?.SaveBtn;
        internal ToolMenuButton BoardOpenToolBtn => BoardToolsPopupContent?.OpenBtn;
        internal ToolMenuButton BoardReplayToolBtn => BoardToolsPopupContent?.ReplayBtn;
        internal ToolMenuButton BoardScreenshotToolBtn => BoardToolsPopupContent?.ScreenshotBtn;
        internal ToolMenuButton BoardShapeDrawToolBtn => BoardToolsPopupContent?.ShapeDrawBtn;
        internal ToolMenuButton BoardRedoToolBtn => BoardToolsPopupContent?.RedoBtn;
        internal ToolMenuButton BoardManualToolBtn => BoardToolsPopupContent?.ManualBtn;
        internal ToolMenuButton BoardSettingsToolBtn => BoardToolsPopupContent?.SettingsBtn;

        // Non-Board buttons: originally XAML auto-generated fields, now delegated to MainToolsPopupContent
        internal ToolMenuButton TimerToolBtn => MainToolsPopupContent?.TimerBtn;
        internal ToolMenuButton RandomDrawToolBtn => MainToolsPopupContent?.RandomDrawBtn;
        internal ToolMenuButton SingleDrawToolBtn => MainToolsPopupContent?.SingleDrawBtn;
        internal ToolMenuButton SaveToolBtn => MainToolsPopupContent?.SaveBtn;
        internal ToolMenuButton OpenToolBtn => MainToolsPopupContent?.OpenBtn;
        internal ToolMenuButton ReplayToolBtn => MainToolsPopupContent?.ReplayBtn;
        internal ToolMenuButton ScreenshotToolBtn => MainToolsPopupContent?.ScreenshotBtn;
        internal ToolMenuButton ShapeDrawToolBtn => MainToolsPopupContent?.ShapeDrawBtn;
        internal ToolMenuButton RedoToolBtn => MainToolsPopupContent?.RedoBtn;
        internal ToolMenuButton ManualToolBtn => MainToolsPopupContent?.ManualBtn;
        internal ToolMenuButton SettingsToolBtn => MainToolsPopupContent?.SettingsBtn;

        // 视频展台 ComboBox / 按钮由 BoothPopupContent 弹窗菜单提供，
        // 这里通过转发属性保持 MW_VideoPresenter.cs 中所有引用（CameraDevicesComboBox、BtnCapturePhoto 等）不变。
        internal System.Windows.Controls.ComboBox CameraDevicesComboBox => BoothPopupContent?.CameraDevicesComboBoxControl;
        internal System.Windows.Controls.ComboBox BoothResolutionComboBox => BoothPopupContent?.BoothResolutionComboBoxControl;
        internal System.Windows.Controls.Button BtnCapturePhoto => BoothPopupContent?.CapturePhotoButton;
        internal System.Windows.Controls.Button BtnRotateImage => BoothPopupContent?.RotateImageButton;
        internal System.Windows.Controls.Button BtnExitVideoPresenter => BoothPopupContent?.ExitVideoPresenterButton;
        internal System.Windows.Controls.Primitives.ToggleButton ToggleBtnPhotoCorrection => BoothPopupContent?.PhotoCorrectionToggle;
        internal System.Windows.Controls.Primitives.ToggleButton ToggleBtnScan => BoothPopupContent?.ScanToggle;
        internal System.Windows.Controls.ComboBox ScanModeComboBox => BoothPopupContent?.ScanModeComboBox;

        /// <summary>
        /// 设置视频展台弹窗的 PlacementTarget。
        /// CustomPopupPlacementCallback 中的 targetSize 来自 PlacementTarget，
        /// 若不设置会退化为父级 Grid（充满屏幕）尺寸，导致菜单定位到屏幕顶部中心上方（大部分在屏幕外）。
        /// 由视频展台按钮（BoardVideoBoothToolItem / VideoBoothToolItem）在 OnClick 时调用，
        /// 把按钮自身作为 PlacementTarget，让菜单出现在按钮上方。
        /// </summary>
        public void SetBoothPopupPlacementTarget(System.Windows.FrameworkElement target)
        {
            if (BoothPopup != null && target != null)
            {
                BoothPopup.PlacementTarget = target;
            }
        }

        internal Image LeftUnFoldBtnImgChevron => LeftSidePanel?.ChevronIcon;
        internal Image RightUnFoldBtnImgChevron => RightSidePanel?.ChevronIcon;

        internal bool IsInPPTPresentationMode { get; set; }
        internal bool ArePPTControlsVisible { get; set; }

        internal static readonly DependencyProperty IsUndoEnabledProperty =
            DependencyProperty.Register(nameof(IsUndoEnabled), typeof(bool), typeof(MainWindow),
                new PropertyMetadata(false));
        internal bool IsUndoEnabled
        {
            get => (bool)GetValue(IsUndoEnabledProperty);
            set => SetValue(IsUndoEnabledProperty, value);
        }

        internal static readonly DependencyProperty IsRedoEnabledProperty =
            DependencyProperty.Register(nameof(IsRedoEnabled), typeof(bool), typeof(MainWindow),
                new PropertyMetadata(false));
        internal bool IsRedoEnabled
        {
            get => (bool)GetValue(IsRedoEnabledProperty);
            set => SetValue(IsRedoEnabledProperty, value);
        }

        #region Window Initialization

        private bool _toolsPopupEventsWired;
        private bool _backgroundPaletteEventsWired;

        private void WireUpToolsPopupContentEvents()
        {
            if (_toolsPopupEventsWired) return;
            _toolsPopupEventsWired = true;

            WireUpSingleToolsPopupContent(BoardToolsPopupContent);
            WireUpSingleToolsPopupContent(MainToolsPopupContent);
        }

        private void WireUpSingleToolsPopupContent(ToolsPopupContent content)
        {
            if (content == null) return;

            if (content.TimerBtn != null)
                content.TimerBtn.ButtonMouseUp += ImageCountdownTimer_MouseUp;
            if (content.RandomDrawBtn != null)
                content.RandomDrawBtn.ButtonMouseUp += SymbolIconRand_MouseUp;
            if (content.SingleDrawBtn != null)
                content.SingleDrawBtn.ButtonMouseUp += SymbolIconRandOne_MouseUp;
            if (content.SaveBtn != null)
            {
                content.SaveBtn.ButtonMouseDown += Border_MouseDown;
                content.SaveBtn.ButtonMouseUp += SymbolIconSaveStrokes_MouseUp;
            }
            if (content.OpenBtn != null)
            {
                content.OpenBtn.ButtonMouseDown += Border_MouseDown;
                content.OpenBtn.ButtonMouseUp += SymbolIconOpenStrokes_MouseUp;
            }
            if (content.ReplayBtn != null)
                content.ReplayBtn.ButtonMouseUp += GridInkReplayButton_MouseUp;
            if (content.ScreenshotBtn != null)
                content.ScreenshotBtn.ButtonMouseUp += SymbolIconScreenshot_MouseUp;
            if (content.ShapeDrawBtn != null)
                content.ShapeDrawBtn.ButtonMouseUp += ImageDrawShape_MouseUp;
            if (content.RedoBtn != null)
                content.RedoBtn.ButtonMouseUp += SymbolIconRedo_MouseUp;
            if (content.ManualBtn != null)
                content.ManualBtn.ButtonMouseUp += OperatingGuideWindowIcon_MouseUp;
            if (content.SettingsBtn != null)
                content.SettingsBtn.ButtonMouseUp += SymbolIconSettings_Click;
            content.CloseButtonControl.Click += CloseBordertools_Click;
        }

        private void WireUpBackgroundPaletteEvents()
        {
            if (_backgroundPaletteEventsWired) return;
            _backgroundPaletteEventsWired = true;

            if (BackgroundPalettePopupContent == null) return;

            var content = BackgroundPalettePopupContent;
            TapClickHelper.AttachTap(content.WhiteboardBtn, e => WhiteboardModeBtn_MouseUp(content.WhiteboardBtn, e));
            TapClickHelper.AttachTap(content.BlackboardBtn, e => BlackboardModeBtn_MouseUp(content.BlackboardBtn, e));
            TapClickHelper.AttachTap(content.DarkModeBtnControl, e => DarkModeBtn_MouseUp(content.DarkModeBtnControl, e));
            content.RSlider.ValueChanged += BackgroundRSlider_ValueChanged;
            content.GSlider.ValueChanged += BackgroundGSlider_ValueChanged;
            content.BSlider.ValueChanged += BackgroundBSlider_ValueChanged;
            foreach (var preset in content.PresetButtons)
                preset.Click += BackgroundColorPresetBtn_Click;
            content.SolidPatternBtn.Click += BackgroundPatternBtn_Click;
            content.DotsPatternBtn.Click += BackgroundPatternBtn_Click;
            content.GridPatternBtn.Click += BackgroundPatternBtn_Click;
            content.ApplyBtn.Click += ApplyBackgroundColorBtn_Click;
            content.CloseButtonControl.Click += CloseBordertools_Click;
        }

        private void WireUpBoardShapeDrawPopupContentEvents()
        {
            if (_boardShapeDrawPopupEventsWired) return;
            _boardShapeDrawPopupEventsWired = true;

            var content = BoardShapeDrawPopupContent;
            if (content == null) return;

            WireShapeButtonEvents(content.DrawLineBtn, BtnDrawLine_Click);
            WireShapeButtonEvents(content.DrawDashedLineBtn, BtnDrawDashedLine_Click);
            WireShapeButtonEvents(content.DrawDotLineBtn, BtnDrawDotLine_Click);
            WireShapeButtonEvents(content.DrawArrowBtn, BtnDrawArrow_Click);
            WireShapeButtonEvents(content.DrawParallelLineBtn, BtnDrawParallelLine_Click);
            WireShapeButtonEvents(content.DrawRectangleCenterBtn, BtnDrawRectangleCenter_Click);
            WireShapeButtonEvents(content.DrawCircleBtn, BtnDrawCircle_Click);
            WireShapeButtonEvents(content.DrawDashedCircleBtn, BtnDrawDashedCircle_Click);
            WireParametricGeometryButton(content.DrawEllipseCenterBtn, GeometryConstructionKind.Ellipse);
            WireParametricGeometryButton(content.DrawEllipseCenterWithFocalPointBtn, GeometryConstructionKind.Ellipse);
            WireParametricGeometryButton(content.DrawCuboidBtn, GeometryConstructionKind.Box);
            WireShapeButtonEvents(content.DrawRectangleBtn, BtnDrawRectangle_Click);
            WireParametricGeometryButton(content.DrawCylinderBtn, GeometryConstructionKind.Cylinder);
            WireParametricGeometryButton(content.DrawConeBtn, GeometryConstructionKind.Cone);
            WireParametricGeometryButton(content.DrawCoordinate1Btn, GeometryConstructionKind.Coordinate2D, 11);
            WireParametricGeometryButton(content.DrawCoordinate2Btn, GeometryConstructionKind.Coordinate2D, 12);
            WireParametricGeometryButton(content.DrawCoordinate3Btn, GeometryConstructionKind.Coordinate2D, 13);
            WireParametricGeometryButton(content.DrawCoordinate4Btn, GeometryConstructionKind.Coordinate2D, 14);
            WireParametricGeometryButton(content.DrawCoordinate5Btn, GeometryConstructionKind.Coordinate3D, 17);
            WireParametricGeometryButton(content.DrawHyperbolaBtn, GeometryConstructionKind.Hyperbola);
            WireParametricGeometryButton(content.DrawHyperbolaWithFocalPointBtn, GeometryConstructionKind.Hyperbola);
            WireParametricGeometryButton(content.DrawParabola1Btn, GeometryConstructionKind.Parabola, 20);
            WireParametricGeometryButton(content.DrawParabolaWithFocalPointBtn, GeometryConstructionKind.Parabola, 22);
            WireParametricGeometryButton(content.DrawParabola2Btn, GeometryConstructionKind.Parabola, 21);
            WireParametricGeometryButton(content.DrawSineBtn, GeometryConstructionKind.Sine);
            WireParametricGeometryButton(content.DrawCosineBtn, GeometryConstructionKind.Cosine);
            WireParametricGeometryButton(content.DrawTangentBtn, GeometryConstructionKind.Tangent);
            WireParametricGeometryButton(content.DrawSphereBtn, GeometryConstructionKind.Sphere);
            WireParametricGeometryButton(content.DrawFrustumBtn, GeometryConstructionKind.Frustum);
            WireParametricGeometryButton(content.DrawPrismBtn, GeometryConstructionKind.Prism);
            WireParametricGeometryButton(content.DrawPyramidBtn, GeometryConstructionKind.Pyramid);
            content.CloseButtonControl.Click += CloseBordertools_Click;
            content.AutoSelectDrawnShapeToggle.Toggled += ToggleSwitchAutoSelectDrawnShape_Toggled;
            content.ShowCircleCenterToggle.Toggled += ToggleSwitchShowCircleCenter_Toggled;
        }

        private void WireShapeButtonEvents(
            GeometryButton button,
            MouseButtonEventHandler clickHandler)
        {
            if (button == null) return;
            button.ButtonMouseDown += Image_MouseDown;
            button.ButtonPressCanceled += Image_MousePressCanceled;
            button.ButtonMouseUp += ShapeButton_ButtonMouseUp;
        }

        private void WireParametricGeometryButton(
            GeometryButton button, GeometryConstructionKind kind, int variant = 0)
        {
            if (button == null) return;
            RegisterParametricGeometryButton(button, kind, variant);
            WireShapeButtonEvents(button, null);
        }

        private bool _penPaletteEventsWired;
        private bool _eraserPopupEventsWired;
        private bool _gesturePopupEventsWired;
        private bool _isUpdatingSliders;

        private void WireUpPenPaletteEvents()
        {
            if (_penPaletteEventsWired) return;
            _penPaletteEventsWired = true;

            WireUpSinglePenPaletteEvents(PenPalettePopupContent);
            WireUpSinglePenPaletteEvents(BoardPenPalettePopupContent);
        }

        private void WireUpSinglePenPaletteEvents(PenPalettePopupContent content)
        {
            if (content == null) return;

            content.PenStyleToggle.Toggled += ToggleSwitchPenStyle_Toggled;
            content.NibModeToggle.Toggled += ToggleSwitchEnableNibMode_Toggled;
            content.InkToShapeToggle.Toggled += ToggleSwitchEnableInkToShape_Toggled;
            content.PenWidthSlider.ValueChanged += PenWidthSlider_ValueChanged;
            content.PenAlphaSlider.ValueChanged += PenAlphaSlider_ValueChanged;
            content.LaserPenFadeTimeSlider.ValueChanged += LaserPenFadeTimeSlider_ValueChanged;
            content.LaserPenFadeSpeedSlider.ValueChanged += LaserPenFadeSpeedSlider_ValueChanged;
            content.HighlighterOverlapToggle.Toggled += HighlighterOverlapToggle_Toggled;

            content.TabBar.SelectedIndexChanged += (s, idx) =>
            {
                if (idx == 0) SwitchToDefaultPen(s, null);
                else if (idx == 1) SwitchToHighlighterPen(s, null);
                else if (idx == 2) SwitchToLaserPen(s, null);

                if (string.Equals(_currentToolMode, "pen", StringComparison.OrdinalIgnoreCase))
                {
                    SetCurrentToolMode(InkCanvasEditingMode.Ink);
                    UpdateToolbarComponentVisibility();
                    HideSubPanels("pen", autoAlignCenter: false, hidePopups: false);
                }
            };

            content.DefaultPenColorBlack.ButtonMouseUp += BtnColorBlack_Click;
            content.DefaultPenColorWhite.ButtonMouseUp += BtnColorWhite_Click;
            content.DefaultPenColorRed.ButtonMouseUp += BtnColorRed_Click;
            content.DefaultPenColorYellow.ButtonMouseUp += BtnColorYellow_Click;
            content.DefaultPenColorGreen.ButtonMouseUp += BtnColorGreen_Click;
            content.DefaultPenColorBlue.ButtonMouseUp += BtnColorBlue_Click;
            content.DefaultPenColorPink.ButtonMouseUp += BtnColorPink_Click;
            content.DefaultPenColorTeal.ButtonMouseUp += BtnColorTeal_Click;
            content.DefaultPenColorOrange.ButtonMouseUp += BtnColorOrange_Click;

            content.HighlighterPenColorBlack.ButtonMouseUp += BtnHighlighterColorBlack_Click;
            content.HighlighterPenColorWhite.ButtonMouseUp += BtnHighlighterColorWhite_Click;
            content.HighlighterPenColorRed.ButtonMouseUp += BtnHighlighterColorRed_Click;
            content.HighlighterPenColorYellow.ButtonMouseUp += BtnHighlighterColorYellow_Click;
            content.HighlighterPenColorGreen.ButtonMouseUp += BtnHighlighterColorGreen_Click;
            content.HighlighterPenColorZinc.ButtonMouseUp += BtnHighlighterColorZinc_Click;
            content.HighlighterPenColorBlue.ButtonMouseUp += BtnHighlighterColorBlue_Click;
            content.HighlighterPenPenColorPurple.ButtonMouseUp += BtnHighlighterColorPurple_Click;
            content.HighlighterPenColorTeal.ButtonMouseUp += BtnHighlighterColorTeal_Click;
            content.HighlighterPenColorOrange.ButtonMouseUp += BtnHighlighterColorOrange_Click;

            content.LaserPenColorBlack.ButtonMouseUp += BtnLaserPenColorBlack_Click;
            content.LaserPenColorWhite.ButtonMouseUp += BtnLaserPenColorWhite_Click;
            content.LaserPenColorRed.ButtonMouseUp += BtnLaserPenColorRed_Click;
            content.LaserPenColorYellow.ButtonMouseUp += BtnLaserPenColorYellow_Click;
            content.LaserPenColorGreen.ButtonMouseUp += BtnLaserPenColorGreen_Click;
            content.LaserPenColorBlue.ButtonMouseUp += BtnLaserPenColorBlue_Click;
            content.LaserPenColorPink.ButtonMouseUp += BtnLaserPenColorPink_Click;
            content.LaserPenColorTeal.ButtonMouseUp += BtnLaserPenColorTeal_Click;
            content.LaserPenColorOrange.ButtonMouseUp += BtnLaserPenColorOrange_Click;

            TapClickHelper.AttachTap(content.ColorThemeSwitch, e => ColorThemeSwitch_MouseUp(content.ColorThemeSwitch, e));
            TapClickHelper.AttachTap(content.LaserPenColorThemeSwitch, e => ColorThemeSwitch_MouseUp(content.LaserPenColorThemeSwitch, e));
            content.CloseButtonControl.Click += CloseBordertools_Click;
        }

        private void WireUpEraserPopupContentEvents()
        {
            if (_eraserPopupEventsWired) return;
            _eraserPopupEventsWired = true;

            WireUpSingleEraserPopupContentEvents(EraserPopupContent);
            WireUpSingleEraserPopupContentEvents(BoardEraserPopupContent);
        }

        private void WireUpSingleEraserPopupContentEvents(EraserPopupContent content)
        {
            if (content == null) return;

            content.EraserSizeComboBox.SelectionChanged += ComboBoxEraserSizeFloatingBar_SelectionChanged;
            content.EraserTypeTab.SelectionChanged += EraserTypeTab_SelectionChanged;
            content.ToolTabSelectionChanged += (_, index) => OnIntegratedEraserTabSelectionChanged(content, index);
            content.ClearInkBtn.Click += EraserPanelSymbolIconDelete_MouseUp;
            content.ClearInkAndHistoryBtn.Click += BoardSymbolIconDeleteInkAndHistories_MouseUp;
            content.CloseButtonControl.Click += CloseBordertools_Click;
        }

        private void WireUpGesturePopupContentEvents()
        {
            if (_gesturePopupEventsWired) return;
            _gesturePopupEventsWired = true;

            WireUpSingleGesturePopupContentEvents(FloatingBarGesturePopupContent);
            WireUpSingleGesturePopupContentEvents(BoardGesturePopupContent);
        }

        private void WireUpSingleGesturePopupContentEvents(GesturePopupContent content)
        {
            if (content == null) return;

            content.MultiTouchToggle.Toggled += ToggleSwitchEnableMultiTouchMode_Toggled;
            content.TwoFingerTranslateToggle.Toggled += ToggleSwitchEnableTwoFingerTranslate_Toggled;
            content.TwoFingerZoomToggle.Toggled += ToggleSwitchEnableTwoFingerZoom_Toggled;
            content.TwoFingerRotationToggle.Toggled += ToggleSwitchEnableTwoFingerRotation_Toggled;
            content.CloseButtonControl.Click += CloseBordertools_Click;
        }

        private bool _imageOptionsPopupEventsWired;

        private void WireUpImageOptionsPopupContentEvents()
        {
            if (_imageOptionsPopupEventsWired) return;
            _imageOptionsPopupEventsWired = true;

            var content = BoardImageOptionsPopupContent;
            if (content == null) return;

            TapClickHelper.AttachTap(content.ScreenshotOption, e => ImageOptionScreenshot_MouseUp(content.ScreenshotOption, e));
            TapClickHelper.AttachTap(content.SelectFileOption, e => ImageOptionSelectFile_MouseUp(content.SelectFileOption, e));
            content.CloseButtonControl.Click += CloseBordertools_Click;
        }

        private bool _shapeDrawPopupEventsWired;
        private bool _boardShapeDrawPopupEventsWired;

        private void WireUpShapeDrawPopupContentEvents()
        {
            if (_shapeDrawPopupEventsWired) return;
            _shapeDrawPopupEventsWired = true;

            var content = ShapeDrawPopupContent;
            if (content == null) return;

            WireShapeButtonEvents(content.DrawLineBtn, BtnDrawLine_Click);
            WireShapeButtonEvents(content.DrawDashedLineBtn, BtnDrawDashedLine_Click);
            WireShapeButtonEvents(content.DrawDotLineBtn, BtnDrawDotLine_Click);
            WireShapeButtonEvents(content.DrawArrowBtn, BtnDrawArrow_Click);
            WireShapeButtonEvents(content.DrawParallelLineBtn, BtnDrawParallelLine_Click);
            WireShapeButtonEvents(content.DrawRectangleCenterBtn, BtnDrawRectangleCenter_Click);
            WireShapeButtonEvents(content.DrawCircleBtn, BtnDrawCircle_Click);
            WireShapeButtonEvents(content.DrawDashedCircleBtn, BtnDrawDashedCircle_Click);
            WireParametricGeometryButton(content.DrawEllipseCenterBtn, GeometryConstructionKind.Ellipse);
            WireParametricGeometryButton(content.DrawEllipseCenterWithFocalPointBtn, GeometryConstructionKind.Ellipse);
            WireParametricGeometryButton(content.DrawCuboidBtn, GeometryConstructionKind.Box);
            WireShapeButtonEvents(content.DrawRectangleBtn, BtnDrawRectangle_Click);
            WireParametricGeometryButton(content.DrawCylinderBtn, GeometryConstructionKind.Cylinder);
            WireParametricGeometryButton(content.DrawConeBtn, GeometryConstructionKind.Cone);
            WireParametricGeometryButton(content.DrawCoordinate1Btn, GeometryConstructionKind.Coordinate2D, 11);
            WireParametricGeometryButton(content.DrawCoordinate2Btn, GeometryConstructionKind.Coordinate2D, 12);
            WireParametricGeometryButton(content.DrawCoordinate3Btn, GeometryConstructionKind.Coordinate2D, 13);
            WireParametricGeometryButton(content.DrawCoordinate4Btn, GeometryConstructionKind.Coordinate2D, 14);
            WireParametricGeometryButton(content.DrawCoordinate5Btn, GeometryConstructionKind.Coordinate3D, 17);
            WireParametricGeometryButton(content.DrawHyperbolaBtn, GeometryConstructionKind.Hyperbola);
            WireParametricGeometryButton(content.DrawHyperbolaWithFocalPointBtn, GeometryConstructionKind.Hyperbola);
            WireParametricGeometryButton(content.DrawParabola1Btn, GeometryConstructionKind.Parabola, 20);
            WireParametricGeometryButton(content.DrawParabolaWithFocalPointBtn, GeometryConstructionKind.Parabola, 22);
            WireParametricGeometryButton(content.DrawParabola2Btn, GeometryConstructionKind.Parabola, 21);
            WireParametricGeometryButton(content.DrawSineBtn, GeometryConstructionKind.Sine);
            WireParametricGeometryButton(content.DrawCosineBtn, GeometryConstructionKind.Cosine);
            WireParametricGeometryButton(content.DrawTangentBtn, GeometryConstructionKind.Tangent);
            WireParametricGeometryButton(content.DrawSphereBtn, GeometryConstructionKind.Sphere);
            WireParametricGeometryButton(content.DrawFrustumBtn, GeometryConstructionKind.Frustum);
            WireParametricGeometryButton(content.DrawPrismBtn, GeometryConstructionKind.Prism);
            WireParametricGeometryButton(content.DrawPyramidBtn, GeometryConstructionKind.Pyramid);
            content.CloseButtonControl.Click += CloseBordertools_Click;
            content.AutoSelectDrawnShapeToggle.Toggled += ToggleSwitchAutoSelectDrawnShape_Toggled;
            content.ShowCircleCenterToggle.Toggled += ToggleSwitchShowCircleCenter_Toggled;
        }

        private bool _boothPopupEventsWired;

        /// <summary>
        /// 将 BoothPopupContent 中各个控件的事件转发到 MainWindow 中已有的处理方法，
        /// 这些方法原本由 XAML 中的 Click/SelectionChanged 直接绑定，迁移到 BoothPopupContent 后改为代码订阅。
        /// </summary>
        private void WireUpBoothPopupContentEvents()
        {
            if (_boothPopupEventsWired) return;
            _boothPopupEventsWired = true;

            var content = BoothPopupContent;
            if (content == null) return;

            content.CameraDevicesComboBoxControl.SelectionChanged += CameraDevicesComboBox_SelectionChanged;
            content.BoothResolutionComboBoxControl.SelectionChanged += BoothResolutionComboBox_SelectionChanged;
            content.PhotoCorrectionAccelerationComboBox.SelectionChanged += PhotoCorrectionAccelerationComboBox_SelectionChanged;
            content.CapturePhotoButton.Click += BtnCapturePhoto_Click;
            content.RotateImageButton.Click += BtnRotateImage_Click;
            content.ExitVideoPresenterButton.Click += BtnExitVideoPresenter_Click;
            content.PhotoCorrectionToggle.Checked += ToggleBtnPhotoCorrection_Checked;
            content.PhotoCorrectionToggle.Unchecked += ToggleBtnPhotoCorrection_Unchecked;
            content.ScanToggle.Checked += ToggleBtnScan_Checked;
            content.ScanToggle.Unchecked += ToggleBtnScan_Unchecked;
            content.ScanModeComboBox.SelectionChanged += ScanModeComboBox_SelectionChanged;
            content.BrightnessSlider.ValueChanged += BoothBrightnessSlider_ValueChanged;
            content.ContrastSlider.ValueChanged += (s, e) => BoothCameraPropSlider_ValueChanged(BoothCameraProperty.Contrast, e.NewValue, content.ContrastValueText);
            content.SaturationSlider.ValueChanged += (s, e) => BoothCameraPropSlider_ValueChanged(BoothCameraProperty.Saturation, e.NewValue, content.SaturationValueText);
            content.WhiteBalanceSlider.ValueChanged += (s, e) => BoothCameraPropSlider_ValueChanged(BoothCameraProperty.WhiteBalance, e.NewValue, content.WhiteBalanceValueText);
            content.GainSlider.ValueChanged += (s, e) => BoothCameraPropSlider_ValueChanged(BoothCameraProperty.Gain, e.NewValue, content.GainValueText);
            content.FocusSlider.ValueChanged += (s, e) => BoothCameraPropSlider_ValueChanged(BoothCameraProperty.Focus, e.NewValue, content.FocusValueText);
            content.ExposureSlider.ValueChanged += (s, e) => BoothCameraPropSlider_ValueChanged(BoothCameraProperty.Exposure, e.NewValue, content.ExposureValueText);
            // 重置按钮：点击后把对应滑块设回 0（默认值），ValueChanged 会自动写硬件 + 保存设置
            content.BrightnessResetButton.Click += (s, e) => ResetBoothCameraPropSlider(BoothCameraProperty.Brightness);
            content.ContrastResetButton.Click += (s, e) => ResetBoothCameraPropSlider(BoothCameraProperty.Contrast);
            content.SaturationResetButton.Click += (s, e) => ResetBoothCameraPropSlider(BoothCameraProperty.Saturation);
            content.WhiteBalanceResetButton.Click += (s, e) => ResetBoothCameraPropSlider(BoothCameraProperty.WhiteBalance);
            content.GainResetButton.Click += (s, e) => ResetBoothCameraPropSlider(BoothCameraProperty.Gain);
            content.FocusResetButton.Click += (s, e) => ResetBoothCameraPropSlider(BoothCameraProperty.Focus);
            content.ExposureResetButton.Click += (s, e) => ResetBoothCameraPropSlider(BoothCameraProperty.Exposure);
            content.MirrorHorizontalToggle.Checked += (s, e) => SetBoothMirror(true, null);
            content.MirrorHorizontalToggle.Unchecked += (s, e) => SetBoothMirror(false, null);
            content.MirrorVerticalToggle.Checked += (s, e) => SetBoothMirror(null, true);
            content.MirrorVerticalToggle.Unchecked += (s, e) => SetBoothMirror(null, false);
            // X 关闭按钮：只关闭菜单（隐藏 Popup），不退出视频展台模式。
            // 完全退出由菜单内"关闭"按钮（BtnExitVideoPresenter_Click）负责。
            content.CloseButtonControl.Click += (s, e) =>
            {
                if (BoothPopup != null)
                    AnimationsHelper.HidePopupWithSlideAndFade(BoothPopup);

                // 预览从未真正启动过（没摄像头 / 设备打不开）时，只收起菜单会把展台的特殊模式
                // 留在原地：#333333 全屏遮罩 + "未检测到摄像头设备" 占位文字仍在，翻页与常规白板
                // 操作全部失效，用户看到的正是"卡死"，只能退出白板才能恢复。
                // 这种情况下点 X 的意图就是退出展台，直接走完整退出；
                // 预览正常时仍保持"X 只收起菜单"的原语义。
                if (_isVideoPresenterSpecialMode && !_boothMediaOpened)
                {
                    BtnExitVideoPresenter_Click(null, null);
                }
            };
            // 注意：此处不恢复 PhotoCorrectionAccelerationComboBox.SelectedIndex，
            // 因为 WireUpBoothPopupContentEvents 在 LoadSettings 之前调用，Settings 仍为默认值。
            // 改为在 ToggleVideoPresenterSidebar 打开 BoothPopup 时同步，确保读到已加载的设置。
        }

        /// <summary>
        /// 初始化主窗口实例，构建并配置界面元素、初始页面和应用程序运行时状态。
        /// </summary>
        /// <remarks>
        /// 执行 UI 可见性与布局初始设置、浮动栏位置计算与动画、日志文件清理与调试标记、定时器与撤销/重做绑定、输入事件与墨迹管理器初始化、
        /// 首页画布创建、左右侧面板的触摸滑动与点击分页交互绑定、无焦点与置顶模式应用、滑块触摸支持以及延迟的首-run OOBE 检查等启动工作。
        /// </remarks>
        public MainWindow() : this(startApplicationServices: true) { }

        // 隔离的 WPF 测试可装配同一棵视树，不启动更新、全局输入或 Office 联动。
        internal MainWindow(bool startApplicationServices)
        {
            /*
                处于画板模式内：Topmost == false / currentMode != 0
                处于 PPT 放映内：BtnPPTSlideShowEnd.Visibility
            */
            InitializeComponent();
            if (startApplicationServices)
            {
                Ink_Canvas.Ink.Gpu.GpuInkD3D11Engine.ApplyDryInkPresenterPreference(
                    SettingsManager.ReadDryInkPresenterForStartup());
            }
            _nativeCompositionRequested =
                startApplicationServices && NativeCompositionWindow.IsSupported;

            // Quick Draw and dynamic notifications are compact overlays rather than
            // in-window chrome: whole-window WindowChrome pass-through must never decide
            // whether they can receive mouse or first-touch input.
            EnsureFloatingChromeHostWindows();

            // 工具栏视树在独立窗口里，必须在构造阶段就建好：
            // 后续初始化（插件按钮注入、定位、折叠）都会直接访问这些元素。
            EnsureFloatingToolbarWindow();
            // 侧边栏把手/快捷面板同样在独立分层窗里，构造阶段就要建好（后续初始化会直接访问）。
            if (_nativeCompositionRequested)
                EnsureSidePanelChromeWindows();
            else
                EnsureScreenChromeWindow();

            // 白板/桌面切换期间先截断主窗口输入，避免退出后旧 select 捕获又把工具写回来。
            AddHandler(PreviewMouseDownEvent,
                new MouseButtonEventHandler((s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(PreviewMouseMoveEvent,
                new System.Windows.Input.MouseEventHandler(
                    (s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(PreviewMouseUpEvent,
                new MouseButtonEventHandler((s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(PreviewTouchDownEvent,
                new EventHandler<TouchEventArgs>((s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(PreviewTouchMoveEvent,
                new EventHandler<TouchEventArgs>((s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(PreviewTouchUpEvent,
                new EventHandler<TouchEventArgs>((s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(PreviewStylusDownEvent,
                new StylusDownEventHandler((s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(PreviewStylusMoveEvent,
                new StylusEventHandler((s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(PreviewStylusUpEvent,
                new StylusEventHandler((s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(ManipulationStartingEvent,
                new EventHandler<ManipulationStartingEventArgs>(
                    (s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(ManipulationDeltaEvent,
                new EventHandler<ManipulationDeltaEventArgs>(
                    (s, e) => SuppressCanvasInputDuringModeTransition(e)), true);
            AddHandler(ManipulationCompletedEvent,
                new EventHandler<ManipulationCompletedEventArgs>(
                    (s, e) => SuppressCanvasInputDuringModeTransition(e)), true);

            // 物理笔圆点光标：必须在 RawInput 路由之前挂载，接触时由路由继续拦截 WPF 湿墨。
            PreviewStylusDown += MainWindow_PreviewStylusDownForDrawingCursor;
            PreviewStylusMove += MainWindow_PreviewStylusMoveForDrawingCursor;
            PreviewStylusInAirMove += MainWindow_PreviewStylusMoveForDrawingCursor;
            PreviewStylusUp += MainWindow_PreviewStylusUpForDrawingCursor;
            PreviewStylusOutOfRange += MainWindow_StylusLeaveForDrawingCursor;
            StylusLeave += MainWindow_StylusLeaveForDrawingCursor;
            PreviewMouseMove += MainWindow_PreviewMouseMoveForDrawingCursor;
            PreviewMouseDown += MainWindow_PreviewMouseDownForDrawingCursor;
            AddHandler(PreviewTouchDownEvent,
                new EventHandler<TouchEventArgs>(MainWindow_PreviewTouchDownForDrawingCursor), true);
            AddHandler(PreviewTouchMoveEvent,
                new EventHandler<TouchEventArgs>(MainWindow_PreviewTouchMoveForDrawingCursor), true);
            AddHandler(PreviewTouchUpEvent,
                new EventHandler<TouchEventArgs>(MainWindow_PreviewTouchUpForDrawingCursor), true);

            // 菜单/弹层在外部按下的一刻就开始收起，不再等抬起；用 handledEventsToo 保证
            // 画布触摸已被 raw 接管（Handled）时也能触发。
            AddHandler(PreviewMouseDownEvent,
                new MouseButtonEventHandler((s, e) => DismissSubPanelsOnOutsidePress(e.OriginalSource)), true);
            AddHandler(PreviewTouchDownEvent,
                new EventHandler<TouchEventArgs>((s, e) => DismissSubPanelsOnOutsidePress(e.OriginalSource)), true);
            AddHandler(PreviewStylusDownEvent,
                new StylusDownEventHandler((s, e) => DismissSubPanelsOnOutsidePress(e.OriginalSource)), true);

            // 接触结束是原生空闲信号：用它替代“繁忙时挂一个 120ms 重试定时器”。
            Helpers.GlobalTouchInput.ContactsEnded += NotifyCanvasInputIdle;

            if (BorderTools.Child is FrameworkElement btChild) btChild.Visibility = Visibility.Collapsed;
            if (BorderDrawShape.Child is FrameworkElement bdsChild) bdsChild.Visibility = Visibility.Collapsed;
            if (BoardBorderToolsPopup.Child is FrameworkElement bbtpChild) bbtpChild.Visibility = Visibility.Collapsed;
            if (BoardBorderDrawShape.Child is FrameworkElement bbdsChild) bbdsChild.Visibility = Visibility.Collapsed;
            BorderDrawShape.Closed += (_, _) => OnShapeDrawPopupClosed();
            BoardBorderDrawShape.Closed += (_, _) => OnShapeDrawPopupClosed();

            WireUpToolsPopupContentEvents();
            WireUpShapeDrawPopupContentEvents();
            WireUpBoardShapeDrawPopupContentEvents();
            WireUpBackgroundPaletteEvents();
            WireUpPenPaletteEvents();
            WireUpEraserPopupContentEvents();
            WireUpGesturePopupContentEvents();
            WireUpImageOptionsPopupContentEvents();
            WireUpWhiteboardModeSelectionEvents();
            InitializeWhiteboardTipsAutoHide();
            if (startApplicationServices) InitializeBoardTouchpadInput();
            ConfigureToolbarPopupPlacements();
            WireUpBoothPopupContentEvents();

            BlackboardLeftSide.Visibility = Visibility.Collapsed;
            BlackboardCenterSide.Visibility = Visibility.Collapsed;
            BlackboardRightSide.Visibility = Visibility.Collapsed;
            BorderTools.IsOpen = false;
            LeftSidePanelForPPTNavigation.Visibility = Visibility.Collapsed;
            RightSidePanelForPPTNavigation.Visibility = Visibility.Collapsed;
            TwoFingerGestureBorder.IsOpen = false;
            BoardTwoFingerGestureBorder.IsOpen = false;
            BoardRoamingPopup.IsOpen = false;
            SelectionOptionsPopup.IsOpen = false;
            BorderDrawShape.IsOpen = false;
            BoardBorderDrawShape.IsOpen = false;
            GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;

            if (!startApplicationServices)
            {
                Loaded -= Window_Loaded;
                Closing -= Window_Closing;
                Closed -= Window_Closed;
                return;
            }

            InitializeCompanionZOrderSynchronizer();

            var workingArea = Screen.PrimaryScreen.WorkingArea;

            double dpiScaleX = 1, dpiScaleY = 1;
            var source = PresentationSource.FromVisual(this);
            if (source != null)
            {
                dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
            }

            double logicalScreenWidth = workingArea.Width / dpiScaleX;
            double logicalScreenBottom = workingArea.Bottom / dpiScaleY;
            double logicalScreenTop = workingArea.Top / dpiScaleY;

            double floatingBarWidth = 284;
            if (Settings.Appearance.IsShowQuickColorPalette)
            {
                if (Settings.Appearance.QuickColorPaletteDisplayMode == 0)
                {
                    floatingBarWidth = Math.Max(floatingBarWidth, 120);
                }
                else
                {
                    floatingBarWidth = Math.Max(floatingBarWidth, 820);
                }
            }
            // 启动首帧直接定位：先清掉弹簧偏移，避免它与这次布局写入叠加
            FloatingBarSpring.SnapToLayout();
            FloatingBarTargetMargin = new Thickness(
                (logicalScreenWidth - floatingBarWidth) / 2,
                logicalScreenBottom - 60 - logicalScreenTop,
                -2000, -200);

            try
            {
                if (File.Exists("debug.ini")) Label.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(ex.ToString(), LogHelper.LogType.Error);
            }

            try
            {
                if (File.Exists("Log.txt"))
                {
                    var fileInfo = new FileInfo("Log.txt");
                    var fileSizeInKB = fileInfo.Length / 1024;
                    if (fileSizeInKB > 512)
                        try
                        {
                            File.Delete("Log.txt");
                            LogHelper.WriteLogToFile(
                                "The Log.txt file has been successfully deleted. Original file size: " + fileSizeInKB +
                                " KB");
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile(
                                ex + " | Can not delete the Log.txt file. File size: " + fileSizeInKB + " KB",
                                LogHelper.LogType.Error);
                        }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(ex.ToString(), LogHelper.LogType.Error);
            }

            InitTimers();

            WindowSettingsHelper.OnStopKillProcessTimer = () => timerKillProcess.Stop();
            WindowSettingsHelper.OnStartKillProcessTimer = () => timerKillProcess.Start();
            WindowSettingsHelper.OnPPTOnlyModeChanged = (enabled) => CheckMainWindowVisibility();
            timeMachine.OnRedoStateChanged += TimeMachine_OnRedoStateChanged;
            timeMachine.OnUndoStateChanged += TimeMachine_OnUndoStateChanged;
            inkCanvas.Strokes.StrokesChanged += StrokesOnStrokesChanged;

            // SystemEvents 依赖消息泵/桌面窗口，在 UIAccess 降权子进程等特殊上下文下会抛
            // PlatformNotSupportedException；订阅失败降级，不阻断后续初始化。
            try
            {
                SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"MainWindow | 订阅系统主题变化失败，已降级: {ex.Message}", LogHelper.LogType.Warning);
            }
            try
            {
                if (File.Exists("SpecialVersion.ini")) SpecialVersionResetToSuggestion_Click();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(ex.ToString(), LogHelper.LogType.Error);
            }

            CheckColorTheme(true);
            CheckPenTypeUIState();

            // 初始化墨迹平滑管理器
            _inkSmoothingManager = new InkSmoothingManager(Dispatcher);

            // 初始化墨迹渐隐管理器
            _inkFadeManager = new InkFadeManager(this);

            // 注册输入事件
            inkCanvas.PreviewMouseDown += inkCanvas_PreviewMouseDown;
            inkCanvas.PreviewMouseMove += inkCanvas_PreviewMouseMove;
            inkCanvas.PreviewMouseUp += inkCanvas_PreviewMouseUp;
            // 边缘扩展提示使用独立的系统鼠标位置采样计时器驱动，不与画布输入事件强耦合。
            EnsureEdgeExpandPositionTimer();
            inkCanvas.StylusDown += inkCanvas_StylusDown;
            inkCanvas.StylusMove += inkCanvas_StylusMove;
            inkCanvas.MouseRightButtonUp += InkCanvas_MouseRightButtonUp;
            // 注册橡皮擦操作结束事件
            inkCanvas.StylusUp += inkCanvas_StylusUp;
            inkCanvas.MoveEnabled = false;
            inkCanvas.ResizeEnabled = false;
            inkCanvas.SelectionMoving += (s, e) => e.Cancel = true;
            inkCanvas.SelectionResizing += (s, e) => e.Cancel = true;
            inkCanvas.Loaded += (s, e) => SuppressNativeInkCanvasSelectionAdorners();
            inkCanvas.SelectionChanging += (s, e) => SuppressNativeInkCanvasSelectionAdorners();

            // 初始化第一页Canvas
            var firstCanvas = new System.Windows.Controls.Canvas();
            whiteboardPages.Add(firstCanvas);
            InkCanvasGridForInkReplay.Children.Add(firstCanvas);
            currentPageIndex = 0;
            ShowPage(currentPageIndex);

            // 应用无焦点模式设置
            ApplyNoFocusMode();
            // 应用窗口置顶设置
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyAlwaysOnTop();
            }), DispatcherPriority.ApplicationIdle);

            // 添加窗口激活事件处理，确保置顶状态在窗口重新激活时得到保持
            Activated += Window_Activated;
            Deactivated += Window_Deactivated;
            EnsureChromeHitTestCacheHooks();

            Dispatcher.BeginInvoke(new Action(CheckAndShowOobe), DispatcherPriority.Loaded);
        }

        /// <summary>
        /// 在应用启动时检查是否需要展示首次运行引导（OOBE）；如果尚未显示，则延迟触发 OOBE 窗口并在完成后调用 OnOobeCompleted。
        /// </summary>
        /// <remarks>
        /// 在显示 OOBE 时会临时隐藏浮动工具栏（ViewboxFloatingBar）；若显示过程中发生错误，会记录日志并恢复浮动工具栏的可见性。
        /// 该方法捕获内部异常并将错误写入日志，不会向上抛出异常。
        /// </remarks>
        private void CheckAndShowOobe()
        {
            try
            {
                if (Settings?.Startup?.HasShownOobe == false)
                {
                    var oobeTimer = new DispatcherTimer(DispatcherPriority.Loaded, Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(500)
                    };
                    EventHandler oobeTickHandler = null;
                    oobeTickHandler = (s, e) =>
                    {
                        oobeTimer.Tick -= oobeTickHandler;  // 解除订阅，打破循环引用
                        oobeTimer.Stop();
                        oobeTimer = null;
                        try
                        {
                            if (ViewboxFloatingBar != null)
                            {
                                ViewboxFloatingBar.Visibility = Visibility.Collapsed;
                            }

                            var oobeWindow = new OobeWindow(Settings);
                            oobeWindow.Owner = this;
                            oobeWindow.ShowDialog();

                            OnOobeCompleted();
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"显示 OOBE 时出错: {ex.Message}", LogHelper.LogType.Error);
                            if (ViewboxFloatingBar != null)
                            {
                                ViewboxFloatingBar.Visibility = Visibility.Visible;
                            }
                        }
                    };
                    oobeTimer.Tick += oobeTickHandler;
                    oobeTimer.Start();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"检查 OOBE 时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 处理完成首次引导（OOBE）后的状态更新与界面恢复。
        /// </summary>
        /// <remarks>
        /// 将启动配置标记为已显示 OOBE 并持久化；在常规模式（currentMode == 0）下恢复并显示浮动工具栏（并触发边距动画）；记录完成事件或在出错时记录错误信息。
        /// </remarks>
        private void OnOobeCompleted()
        {
            try
            {
                if (Settings?.Startup != null)
                {
                    Settings.Startup.HasShownOobe = true;
                    SaveSettingsToFile();
                }

                LoadSettings(false, skipAutoUpdateCheck: true);

                if (ViewboxFloatingBar != null && currentMode == 0)
                {
                    ViewboxFloatingBar.Visibility = Visibility.Visible;
                    ApplyFloatingBarPlacementForCurrentMode();
                }

                LogHelper.WriteLogToFile("OOBE 已完成", LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"完成 OOBE 时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }
        private void ApplyLanguageFromSettings()
        {
            try
            {
                if (Settings?.Appearance == null) return;

                var preferredLanguage = Settings.Appearance.Language ?? string.Empty;

                if (!string.IsNullOrWhiteSpace(preferredLanguage))
                {
                    LocalizationHelper.TrySetCulture(preferredLanguage);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"初始化语言选项失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }


        #endregion

        #region Ink Canvas Functions

        private Color Ink_DefaultColor = Colors.Red;

        private DrawingAttributes drawingAttributes;
        private InkSmoothingManager _inkSmoothingManager;

        /// <summary>
        /// 墨迹平滑管理器实例（供性能页面读取统计）
        /// </summary>
        public InkSmoothingManager InkSmoothingManagerInstance => _inkSmoothingManager;

        private DispatcherTimer _brushAutoRestoreTimer;

        /// <summary>
        /// 初始化并配置画笔绘制属性并将手势事件处理器附加到 inkCanvas。
        /// </summary>
        /// <remarks>
        /// 根据应用设置（例如高级贝塞尔平滑或 FitToCurve）设置 drawingAttributes 的颜色、宽高及高亮模式；
        /// 最后订阅 inkCanvas 的 Gesture 事件以处理手势交互。
        /// </remarks>
        private void loadPenCanvas()
        {
            try
            {
                //drawingAttributes = new DrawingAttributes();
                drawingAttributes = inkCanvas.DefaultDrawingAttributes;
                drawingAttributes.Color = Ink_DefaultColor;


                drawingAttributes.Height = 2.5;
                drawingAttributes.Width = 2.5;
                drawingAttributes.IsHighlighter = false;
                // 平滑统一由 raw 实时模型器负责（设置 → 画布 → 启用平滑）；
                // WPF 自带的 FitToCurve 会再叠一层曲线拟合，和实时平滑互相打架，固定关闭。
                drawingAttributes.FitToCurve = false;

                inkCanvas.Gesture += InkCanvas_Gesture;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }


        /// <summary>
        /// 将给定的十六进制颜色字符串规范化为一个带指定不透明度的 Color 值。
        /// </summary>
        /// <param name="hex">颜色字符串（支持 "#RRGGBB", "#AARRGGBB", "RRGGBB" 等形式）；为空或无效时会使用默认值。</param>
        /// <param name="alpha">用于输出颜色的 alpha 通道（0-255）。</param>
        /// <returns>`Color`：返回与输入对应的颜色并应用给定的 alpha；对于若干常用调色板色值会做规范化映射；解析失败时返回带指定 alpha 的纯红色。</returns>
        private static Color GetCanonicalPaletteColorFromHex(string hex, byte alpha)
        {
            if (string.IsNullOrWhiteSpace(hex)) return Color.FromArgb(alpha, 255, 0, 0);

            string n = hex.Trim().ToLowerInvariant();
            if (n.StartsWith("#")) n = n.Substring(1);
            if (n.Length == 8) n = n.Substring(2, 6); // 去掉 AA
            else if (n.Length != 6) n = "";

            if (n.Length == 6)
            {
                if (n == "ffffff") return Color.FromArgb(alpha, 255, 255, 255);
                if (n == "fb9650") return Color.FromArgb(alpha, 251, 150, 80);   // 251,150,80 橙
                if (n == "ffff00") return Color.FromArgb(alpha, 255, 255, 0);
                if (n == "000000") return Color.FromArgb(alpha, 0, 0, 0);
                if (n == "2563eb") return Color.FromArgb(alpha, 37, 99, 235);    // 37,99,235 蓝
                if (n == "ff0000") return Color.FromArgb(alpha, 255, 0, 0);
                if (n == "16a34a") return Color.FromArgb(alpha, 22, 163, 74);    // 22,163,74 绿
                if (n == "9333ea") return Color.FromArgb(alpha, 147, 51, 234);    // 147,51,234 紫
            }

            try
            {
                var converted = ColorConverter.ConvertFromString(hex);
                if (converted is Color parsed)
                {
                    byte r = parsed.R, g = parsed.G, b = parsed.B;
                    if (r == 255 && g == 255 && b == 255) return Color.FromArgb(alpha, 255, 255, 255);
                    if (r == 251 && g == 150 && b == 80) return Color.FromArgb(alpha, 251, 150, 80);
                    if (r == 255 && g == 255 && b == 0) return Color.FromArgb(alpha, 255, 255, 0);
                    if (r == 0 && g == 0 && b == 0) return Color.FromArgb(alpha, 0, 0, 0);
                    if (r == 37 && g == 99 && b == 235) return Color.FromArgb(alpha, 37, 99, 235);
                    if (r == 255 && g == 0 && b == 0) return Color.FromArgb(alpha, 255, 0, 0);
                    if (r == 22 && g == 163 && b == 74) return Color.FromArgb(alpha, 22, 163, 74);
                    if (r == 147 && g == 51 && b == 234) return Color.FromArgb(alpha, 147, 51, 234);
                    return Color.FromArgb(alpha, r, g, b);
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            return Color.FromArgb(alpha, 255, 0, 0);
        }

        /// <summary>
        /// 立即应用画笔颜色、粗细与高度到当前画布并同步相关状态与 UI 元素。
        /// </summary>
        /// <param name="color">要设置的画笔颜色（包含 alpha 通道）。</param>
        /// <param name="width">要设置的画笔宽度（绘制时使用的逻辑宽度）。</param>
        /// <param name="height">要设置的画笔高度（绘制时使用的逻辑高度）。</param>
        /// <remarks>
        /// 此方法会：
        /// - 更新当前绘图属性和 inkCanvas 的默认绘图属性的颜色与尺寸（在 penType != 1 时更新宽高）。
        /// - 根据当前模式（桌面或白板）记录最近使用的颜色索引用于后续恢复或 UI 显示。
        /// - 同步 Settings.Canvas 中的 InkWidth 与 InkAlpha 值（如果 Settings 可用）。
        /// - 更新相关的宽度与透明度滑块值（若对应控件已初始化）。
        /// - 调用主题检查以确保颜色主题一致性并更新内部的 Ink_DefaultColor 状态。
        /// </remarks>
        private void SetBrushAttributesDirectly(Color color, double width, double height)
        {
            try
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.Invoke(() => SetBrushAttributesDirectly(color, width, height));
                    return;
                }

                if (drawingAttributes == null)
                {
                    drawingAttributes = inkCanvas.DefaultDrawingAttributes;
                }

                Color rgbColor = Color.FromRgb(color.R, color.G, color.B);
                if (currentMode == 0)
                {
                    if (rgbColor == Colors.White) lastDesktopInkColor = 5;
                    else if (rgbColor == Color.FromRgb(251, 150, 80)) lastDesktopInkColor = 8;
                    else if (rgbColor == Colors.Yellow) lastDesktopInkColor = 4;
                    else if (rgbColor == Colors.Black) lastDesktopInkColor = 0;
                    else if (rgbColor == Color.FromRgb(37, 99, 235)) lastDesktopInkColor = 3;
                    else if (rgbColor == Colors.Red) lastDesktopInkColor = 1;
                    else if (rgbColor == Colors.Green || rgbColor == Color.FromRgb(22, 163, 74)) lastDesktopInkColor = 2;
                    else if (rgbColor == Color.FromRgb(147, 51, 234)) lastDesktopInkColor = 6;
                }
                else
                {
                    if (rgbColor == Colors.White) lastBoardInkColor = 5;
                    else if (rgbColor == Color.FromRgb(251, 150, 80)) lastBoardInkColor = 8;
                    else if (rgbColor == Colors.Yellow) lastBoardInkColor = 4;
                    else if (rgbColor == Colors.Black) lastBoardInkColor = 0;
                    else if (rgbColor == Color.FromRgb(37, 99, 235)) lastBoardInkColor = 3;
                    else if (rgbColor == Colors.Red) lastBoardInkColor = 1;
                    else if (rgbColor == Colors.Green || rgbColor == Color.FromRgb(22, 163, 74)) lastBoardInkColor = 2;
                    else if (rgbColor == Color.FromRgb(147, 51, 234)) lastBoardInkColor = 6;
                }

                var colorWithAlpha = Color.FromArgb(color.A, color.R, color.G, color.B);
                drawingAttributes.Color = colorWithAlpha;
                inkCanvas.DefaultDrawingAttributes.Color = colorWithAlpha;

                CheckColorTheme();

                Ink_DefaultColor = inkCanvas.DefaultDrawingAttributes.Color;

                // 粗细与透明度
                if (penType != 1)
                {
                    drawingAttributes.Width = width;
                    drawingAttributes.Height = height;
                    inkCanvas.DefaultDrawingAttributes.Width = width;
                    inkCanvas.DefaultDrawingAttributes.Height = height;
                }

                if (Settings?.Canvas != null)
                {
                    if (penType == 0)
                    {
                        Settings.Canvas.InkWidth = width;
                        Settings.Canvas.InkAlpha = color.A;
                    }
                    else if (penType == 1)
                    {
                        Settings.Canvas.HighlighterWidth = width;
                        Settings.Canvas.HighlighterAlpha = color.A;
                    }
                    else if (penType == 2)
                    {
                        Settings.Canvas.LaserPenWidth = width;
                        Settings.Canvas.LaserPenAlpha = color.A;
                    }
                }

                _isUpdatingSliders = true;
                if (PenWidthSlider != null) PenWidthSlider.Value = penType == 0 ? width * 2 : width;
                if (PenAlphaSlider != null) PenAlphaSlider.Value = color.A;
                if (BoardPenWidthSlider != null) BoardPenWidthSlider.Value = penType == 0 ? width * 2 : width;
                if (BoardPenAlphaSlider != null) BoardPenAlphaSlider.Value = color.A;
                _isUpdatingSliders = false;

                if (penType != 1)
                {
                    drawingAttributes.Width = width;
                    drawingAttributes.Height = height;
                    inkCanvas.DefaultDrawingAttributes.Width = width;
                    inkCanvas.DefaultDrawingAttributes.Height = height;
                }

            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"SetBrushAttributesDirectly: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void HighlighterOverlapToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded) return;
            var toggle = (Ink_Canvas.Controls.SettingsSwitch)sender;
            Settings.Canvas.HighlighterOverlapEnabled = toggle.IsOn;
            if (penType == 1)
            {
                drawingAttributes.IsHighlighter = !toggle.IsOn;
                inkCanvas.DefaultDrawingAttributes.IsHighlighter = !toggle.IsOn;
            }
            SaveSettingsToFile();
        }

        /// <summary>
        /// 初始化用于自动恢复画笔属性的计时器并应用当前的时间间隔设置。
        /// </summary>
        private void InitBrushAutoRestoreTimer()
        {
            if (_brushAutoRestoreTimer == null)
            {
                _brushAutoRestoreTimer = new DispatcherTimer();
                _brushAutoRestoreTimer.Tick += BrushAutoRestoreTimer_Tick;
            }

            UpdateBrushAutoRestoreTimerInterval();
        }

        /// <summary>
        /// — 根据配置计算并设置画笔自动恢复计时器的下次间隔。
        /// </summary>
        /// <remarks>
        /// 优先尝试从 Settings.Canvas.BrushAutoRestoreTimes 解析一组时间点（支持 ';', '；', ',', '，' 分隔），
        /// 并选择距离当前时间的下一个时间点来计算间隔（若当天无剩余时间点则选择下一天的最早时间点）。
        /// 若未提供有效时间点或解析失败，则使用 Settings.Canvas.BrushAutoRestoreDelaySeconds（最小为 1 秒）作为间隔。
        /// 计算得到的间隔最终赋值给 _brushAutoRestoreTimer.Interval。
        /// </remarks>
        private void UpdateBrushAutoRestoreTimerInterval()
        {
            if (_brushAutoRestoreTimer == null) return;

            TimeSpan? nextInterval = null;
            try
            {
                var timesConfig = Settings?.Canvas?.BrushAutoRestoreTimes;
                if (!string.IsNullOrWhiteSpace(timesConfig))
                {
                    var parts = timesConfig
                        .Split(new[] { ';', '；', ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(p => p.Trim())
                        .ToList();

                    var validTimes = new List<TimeSpan>();
                    foreach (var part in parts)
                    {
                        if (TimeSpan.TryParse(part, out var ts) &&
                            ts >= TimeSpan.Zero &&
                            ts < TimeSpan.FromDays(1))
                        {
                            validTimes.Add(ts);
                        }
                    }

                    if (validTimes.Count > 0)
                    {
                        var now = DateTime.Now;
                        var today = now.Date;
                        var nowTod = now.TimeOfDay;

                        TimeSpan? todayNext = null;
                        foreach (var t in validTimes)
                        {
                            if (t >= nowTod)
                            {
                                if (todayNext == null || t < todayNext.Value)
                                {
                                    todayNext = t;
                                }
                            }
                        }

                        DateTime target;
                        if (todayNext.HasValue)
                        {
                            target = today + todayNext.Value;
                        }
                        else
                        {
                            var firstTime = validTimes.OrderBy(t => t).First();
                            target = today.AddDays(1) + firstTime;
                        }

                        var interval = target - now;
                        if (interval < TimeSpan.FromSeconds(1))
                        {
                            interval = TimeSpan.FromSeconds(1);
                        }
                        nextInterval = interval;
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            if (!nextInterval.HasValue)
            {
                int seconds = Settings?.Canvas?.BrushAutoRestoreDelaySeconds ?? 0;
                if (seconds < 1) seconds = 1;
                nextInterval = TimeSpan.FromSeconds(seconds);
            }

            _brushAutoRestoreTimer.Interval = nextInterval.Value;
        }

        /// <summary>
        /// 安排（初始化并启动或重启）画笔自动恢复计时器，以便在计时器到期时恢复画笔的预设属性。
        /// </summary>
        /// <remarks>
        /// 如果全局设置或画布设置为空，或未启用画笔自动恢复，则不会进行任何操作。
        /// 在需要时会初始化计时器或更新其间隔，然后停止并重新启动计时器以重置计时周期。
        /// 方法内部捕获并记录异常，不会将异常向上传播。
        /// </remarks>
        internal void ScheduleBrushAutoRestore()
        {
            try
            {
                if (Settings == null || Settings.Canvas == null || !Settings.Canvas.EnableBrushAutoRestore)
                {
                    return;
                }

                if (_brushAutoRestoreTimer == null)
                {
                    InitBrushAutoRestoreTimer();
                }
                else
                {
                    UpdateBrushAutoRestoreTimerInterval();
                }

                _brushAutoRestoreTimer.Stop();
                _brushAutoRestoreTimer.Start();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ScheduleBrushAutoRestore: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 在自动还原画笔定时器触发时，将画笔属性恢复为用户设置的颜色、不透明度和宽度，并重置定时器间隔以继续周期性还原。
        /// </summary>
        /// <remarks>
        /// 如果设置未启用或缺失则不会进行任何操作。透明度会限定在 0 到 255 之间；当配置宽度无效时使用当前画笔宽度或默认值作为回退值。
        /// </remarks>
        private void BrushAutoRestoreTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                _brushAutoRestoreTimer.Stop();

                if (Settings == null || Settings.Canvas == null || !Settings.Canvas.EnableBrushAutoRestore)
                {
                    return;
                }

                if (drawingAttributes == null)
                {
                    drawingAttributes = inkCanvas.DefaultDrawingAttributes;
                }

                int alphaConfig = Settings.Canvas.BrushAutoRestoreAlpha;
                if (alphaConfig < 0) alphaConfig = 0;
                if (alphaConfig > 255) alphaConfig = 255;
                byte alpha = (byte)alphaConfig;

                Color targetColor = GetCanonicalPaletteColorFromHex(Settings.Canvas.BrushAutoRestoreColor ?? "", alpha);

                double sliderValue = Settings.Canvas.BrushAutoRestoreWidth;
                double width;
                if (sliderValue <= 0)
                {
                    width = Settings.Canvas.InkWidth > 0 ? Settings.Canvas.InkWidth : 2.5;
                }
                else
                {
                    width = sliderValue / 2.0;
                }

                SetBrushAttributesDirectly(targetColor, width, width);

                UpdateBrushAutoRestoreTimerInterval();
                _brushAutoRestoreTimer.Start();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"BrushAutoRestoreTimer_Tick: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        //ApplicationGesture lastApplicationGesture = ApplicationGesture.AllGestures;
        private DateTime lastGestureTime = DateTime.Now;

        private void InkCanvas_Gesture(object sender, InkCanvasGestureEventArgs e)
        {
            var gestures = e.GetGestureRecognitionResults();
            try
            {
                foreach (var gest in gestures)
                    //Trace.WriteLine(string.Format("Gesture: {0}, Confidence: {1}", gest.ApplicationGesture, gest.RecognitionConfidence));
                    // 只有在PPT放映模式下才响应翻页手势
                    if (ArePPTControlsVisible &&
                        IsInPPTPresentationMode &&
                        PPTManager?.IsInSlideShow == true)
                    {
                        if (gest.ApplicationGesture == ApplicationGesture.Left)
                        {
                            BtnPPTSlidesDown_Click(null, null); // 下一页
                        }
                        if (gest.ApplicationGesture == ApplicationGesture.Right)
                        {
                            BtnPPTSlidesUp_Click(null, null); // 上一页
                        }
                    }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>
        /// 是否处于批注模式（供 Automation 规则/触发器判断）。
        /// 手掌擦的临时输入模式不改变用户当前的批注状态。
        /// </summary>
        internal bool IsAnnotationModeActive()
        {
            try
            {
                return GetPalmLogicalEditingMode() == InkCanvasEditingMode.Ink
                       || ResolveLogicalInkTool() == LogicalInkTool.Pen;
            }
            catch
            {
                return false;
            }
        }

        private void inkCanvas_EditingModeChanged(object sender, RoutedEventArgs e)
        {
            var inkCanvas1 = sender as InkCanvas;
            if (inkCanvas1 == null || _changingPalmMode || _changingCanvasGestureMode) return;
            if (_canvasGestureOwnsTouchInput) ResetCanvasGestureInput(false);

            if (_palmGroupSavedMode.HasValue) CancelPalmGroup(false);
            if (isPalmEraserActive)
                EndPalmEraser(false);

            NotifyPluginPenModeChanged(inkCanvas1.EditingMode);

            if (inkCanvas1.EditingMode != InkCanvasEditingMode.Select)
            {
                ClearAllSelection();
            }
            else
            {
                SuppressNativeInkCanvasSelectionAdorners();
            }

            if (IsCurrentPageFrozen && IsFreezeMutatingMode(inkCanvas1.EditingMode))
            {
                TryBlockFrozenPageMutation("修改冻结页面");
                inkCanvas1.EditingMode = InkCanvasEditingMode.None;
                return;
            }

            // 使用辅助方法设置光标
            SetCursorBasedOnEditingMode(inkCanvas1);

            if (inkCanvas1.EditingMode == InkCanvasEditingMode.Ink) forcePointEraser = !forcePointEraser;

            // 处理橡皮擦覆盖层的启用/禁用（面积擦与线擦都需要接管指针输入）
            var eraserOverlay = eraserOverlayCanvas ?? EraserOverlayCanvas ?? FindName("EraserOverlayCanvas") as System.Windows.Controls.Canvas;
            if (eraserOverlay != null)
            {
                if (inkCanvas1.EditingMode == InkCanvasEditingMode.EraseByPoint
                    || (inkCanvas1.EditingMode == InkCanvasEditingMode.EraseByStroke && !_isVideoPresenterSpecialMode))
                {
                    // 橡皮擦模式下启用覆盖层（展台线擦保留原生触摸路径，避免阻断展台双指手势）
                    EnableEraserOverlay();
                    Trace.WriteLine("Eraser: Overlay enabled in eraser mode");
                }
                else
                {
                    // 其他模式下禁用覆盖层
                    DisableEraserOverlay();
                    Trace.WriteLine("Eraser: Overlay disabled in non-eraser mode");
                }
            }
        }

        #endregion Ink Canvas

        #region Definations and Loading

        public static Settings Settings { get => SettingsManager.Settings; set => SettingsManager.Settings = value; }
        public static string settingsFileName => SettingsManager.SettingsFileName;
        internal FloatingBarThemeService FloatingBarThemeService { get; private set; }

        internal void ApplyFloatingBarTheme()
        {
            FloatingBarThemeService ??= new FloatingBarThemeService(this);
            FloatingBarThemeService.LoadThemes();
            FloatingBarThemeService.ApplySavedTheme();
        }

        /// <summary>
        /// 应用或移除彩色浮动栏背景（蓝绿半透明渐变），供 SettingsActionHub 切换开关时实时调用。
        /// </summary>
        internal void ApplyColorfulFloatingBar()
        {
            FloatingBarThemeService ??= new FloatingBarThemeService(this);
            FloatingBarThemeService.ApplyColorfulOverlay();
        }

        public void UpdateInkSmoothingConfig()
        {
            _inkSmoothingManager?.UpdateConfig();
        }

        public void UpdateInkFadeManager(bool isEnabled, int fadeTime = 0)
        {
            if (_inkFadeManager != null)
            {
                _inkFadeManager.IsEnabled = isEnabled;
                if (fadeTime > 0)
                    _inkFadeManager.UpdateFadeTime(fadeTime);
            }
        }

        /// <summary>
        /// 供插件全屏服务调用的入口：进入/退出全屏（包装 FullScreenHelper，保存/恢复窗口状态）。
        /// </summary>
        internal void SetPluginFullScreen(bool isFullScreen)
        {
            try
            {
                if (isFullScreen == _isPluginFullScreenApplied) return;
                if (isFullScreen) Helpers.FullScreenHelper.StartFullScreen(this);
                else Helpers.FullScreenHelper.EndFullScreen(this);
                _isPluginFullScreenApplied = isFullScreen;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"插件切换全屏失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        public string _lastAppliedProfileName;
        private bool isLoaded;
        private bool forcePointEraser;
        private bool _pendingStartupAutoUpdateCheck;
        private bool _sliderTouchSupportInitialized;
        private bool _deferredPhaseBCompleted;

        /// <summary>
        /// 在窗口加载完成后初始化应用的核心子系统、UI 状态和运行时监控组件。
        /// </summary>
        /// <remarks>
        /// 执行设置加载与修复、主题与背景应用、PPT 与插件相关管理器初始化、全局功能（剪贴板监控、全局快捷键、墨迹渐隐等）初始化，恢复启动参数相关状态（白板/显示模式、崩溃后动作等），注册必要的系统与控件事件，并为计时器、滑块触摸与画笔性能（如 IA 加载、画笔恢复等）做好预热与绑定。该方法为窗口呈现后的完整准备流程，不包含具体 UI 交互逻辑的实现细节描述。
        /// </remarks>
        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            LogHelper.WriteLogToFile($"[Startup] 主窗口加载开始，启动模式={App.CurrentStartupMode}", LogHelper.LogType.Info);
            SuppressNativeInkCanvasSelectionAdorners();
            InitializeGpuInkHost();
            loadPenCanvas();
            // 先呈现 ScreenChromeWindow（位于主窗口正上方），再呈现浮动工具栏窗口，
            // 保证浮动工具栏与侧边栏永远位于 ScreenChromeWindow 之上，开启全屏橡皮覆盖层也不会挡住工具栏。
            ShowScreenChromeWindow();
            ShowFloatingToolbarWindow();
            EnsureChromeWindowZOrderStack();
            // 主窗口保留画布；在穿透态下仍可能可见的独立 chrome 控件搬到透明小窗，
            // 触摸/笔第一下就能命中（与 EasiNote5 的 DesktopBoardToolbarWindow 同构）。
            AdoptPassThroughChromeElements();
            // 工具栏插件化按钮先注入到容器，确保 LoadSettings 内部对 Cursor_Icon / Pen_Icon 等的访问非空。
            // Settings.Toolbar 此时尚为默认值（全部可见），与旧 XAML 行为一致。
            InitializeToolbarPlugins();
            // 初始化 Popup 管理器（置顶 + 拖动跟随）。最快模式下延迟到首帧之后。
            if (!App.IsFastestStartupMode)
            {
                InitializePopupManager();
            }
            // 加载设置
            LoadSettings(true);
            App.ClearCachedSettingsJson();
            LogHelper.WriteLogToFile("[Startup] 设置加载完成", LogHelper.LogType.Info);
            // 设置是在子元素 Loaded 之后才载入的，InkHostElement 首次 Loaded 时读不到真实开关；
            // 这里补一次启动，避免“设置本来是开的，但墨水线程从未启动”。
            try
            {
                if (InkWetInkRouteResolver.ResolveMultithreadedRealtimeRendering(Settings))
                    MultithreadedInkLayer?.StartRenderThread();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Startup] 启动墨水线程失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            // 启动性能监测（如果已启用）。最快模式下延迟到首帧之后。
            // 实时笔迹详细调试日志独立于性能监测，由 Debug 页开关控制，默认关闭。
            if (!App.IsFastestStartupMode)
            {
                PerformanceMonitorHelper.StartIfEnabled();
                RealtimeInkPerformanceMonitor.StartIfEnabled();
            }
            // 启动形态一步到位：读完配置就直接决定显示侧边按钮还是工具栏，
            // 后续流程只做状态收尾，不再"先显示工具栏再收走"或"先露出侧边按钮再隐藏"。
            bool startFolded = Settings.Startup.IsFoldAtStartup && !App.StartWithBoardMode && !App.StartWithShowMode;

            // 根据ToolbarPosition设置更新工具栏结构和位置
            UpdateToolbarPosition();

            // 首帧形态：收纳 → 只显示侧边按钮；不收纳 → 只显示工具栏（直接定位，不播动画）
            if (currentMode == 0)
            {
                if (startFolded)
                {
                    ViewboxFloatingBar.Visibility = Visibility.Collapsed;
                    LeftSidePanel.Visibility = Visibility.Visible;
                    LeftSidePanel.Margin = new Thickness(-10, 0, 0, Settings.Appearance.QuickPanelBottomOffset);
                    RightSidePanel.Margin = new Thickness(0, 0, -10, Settings.Appearance.QuickPanelBottomOffset);
                }
                else
                {
                    LeftSidePanel.Visibility = Visibility.Collapsed;
                    ViewboxFloatingBar.Visibility = Visibility.Visible;
                    // 先完成一次布局拿到真实宽高，再用 skipAnimation 直接定位；
                    // 否则按估算宽度算位置，首帧会偏一段距离再滑回来。
                    ViewboxFloatingBar.UpdateLayout();
                    ApplyFloatingBarPlacementForCurrentMode(skipAnimation: true);
                }
            }

            // 默认模式沿用 1.7.19.4：通知与自动化在 Window_Loaded 中初始化。
            if (App.IsDefaultStartupMode)
            {
                InitializeNotificationAndAutomationForStartup();
            }

            // 启动时根据设置恢复调试控制台显示状态
            if (Settings?.Advanced != null && Settings.Advanced.IsDebugConsoleEnabled)
            {
                Helpers.DebugConsoleManager.Show();
            }

            // 启动时恢复性能诊断状态：刷新率探测先于帧率 HUD（HUD 以它为判读基准），
            // 帧率设置独立于 HUD，不显示 HUD 时也应当生效。
            if (Settings?.Advanced != null)
            {
                // 恢复全局动画速度倍率（调试设置，影响所有经 AnimationSpeed 换算的动画）
                Helpers.AnimationSpeed.Set(Settings.Advanced.AnimationSpeedMultiplier);

                // 菜单动画日志默认关闭，只在调试设置里打开后才写
                Helpers.AnimationLog.SetEnabled(Settings.Advanced.IsPopupAnimationLogEnabled);

                Helpers.RenderPacingController.ProbeDisplayRefreshRate();
                Helpers.RenderPacingController.ApplyUnlimitedFrameRate(
                    Settings.Advanced.IsUnlimitedFrameRateEnabled);

                if (Settings.Advanced.IsRenderFpsOverlayEnabled)
                {
                    ShowRenderFpsOverlay();
                }
            }

            LoadCustomBackgroundColor();
            SetWindowMode();

            // 根据设置应用主题
            switch (Settings.Appearance.Theme)
            {
                case 0: // 浅色主题
                    ThemeManager.Current.ApplicationTheme = ApplicationTheme.Light;
                    SetTheme("Light");
                    break;
                case 1: // 深色主题
                    ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;
                    SetTheme("Dark");
                    break;
                case 2: // 跟随系统
                    _lastFollowedSystemThemeLight = ThemeHelper.IsSystemThemeLight();
                    if (_lastFollowedSystemThemeLight.Value)
                    {
                        ThemeManager.Current.ApplicationTheme = ApplicationTheme.Light;
                        SetTheme("Light");
                    }
                    else
                    {
                        ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;
                        SetTheme("Dark");
                    }
                    break;
            }

            //TextBlockVersion.Text = Assembly.GetExecutingAssembly().GetName().Version.ToString();
            LogHelper.WriteLogToFile("Ink Canvas Loaded", LogHelper.LogType.Event);

            isLoaded = true;

            // 启动共享库 RawInput 输入栈；任何一步失败都会自动回退 WPF 内置触摸。
            InitializeRawInputStack();

            // 应用颜色主题，这将考虑自定义背景色
            CheckColorTheme(true);
            ApplyFloatingBarTheme();

            // 默认模式沿用 1.7.19.4：RealtimeStylus 与画板工具栏在首屏加载阶段完成。
            if (App.IsDefaultStartupMode)
            {
                InitializeRealtimeAndBoardForStartup();
            }

            BtnWhiteBoardSwitchPrevious.IsEnabled = CurrentWhiteboardIndex != 1;
            BorderInkReplayToolBox.Visibility = Visibility.Collapsed;

            // 识别后端预热改为后台低优先级执行，避免启动主线程被 WinRT 初始化拖慢。
            // 最快模式下由第二阶段统一延迟。
            if (!App.IsFastestStartupMode && ShapeRecognitionRouter.ShouldRunShapeRecognition(
                    Settings.InkToShape.IsInkToShapeEnabled,
                    ShapeRecognitionRouter.FromSettingsInt(Settings.InkToShape.ShapeRecognitionEngine)))
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    Task.Run(() =>
                    {
                        InkRecognizeHelper.WarmupShapeRecognition(
                            ShapeRecognitionRouter.FromSettingsInt(Settings.InkToShape.ShapeRecognitionEngine));
                    });
                }), DispatcherPriority.ContextIdle);
            }

            // SystemEvents 在 UIAccess 降权子进程等特殊上下文下会抛 PlatformNotSupportedException，订阅失败降级。
            try
            {
                SystemEvents.DisplaySettingsChanged += SystemEventsOnDisplaySettingsChanged;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"MainWindow | 订阅显示设置变化失败，已降级: {ex.Message}", LogHelper.LogType.Warning);
            }
            // 自动收纳到侧边栏（若通过 --board 进入白板模式或 --show 参数则跳过收纳）
            if (startFolded)
            {
                // 只做状态收尾；工具栏保持隐藏，位置直接落到屏幕外（instant，不播动画）
                _ = FoldFloatingBarByUser(instant: true);
            }
            else
            {
                _ = UnFoldFloatingBarByUser();
            }

            // 显示快抽悬浮按钮
            ShowQuickDrawFloatingButton();

            // 液态玻璃浮动栏：延迟到首帧之后再起，避免启动瞬间截到自己的窗口
            Dispatcher.BeginInvoke(new Action(RestoreLiquidGlassBarOnStartup), DispatcherPriority.ContextIdle);

            // 如果当前不是黑板模式，则切换到黑板模式
            if (currentMode == 0)
            {
                // 延迟执行，确保UI已完全加载
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // 重新加载自定义背景颜色
                    LoadCustomBackgroundColor();

                    // 模拟点击切换按钮进入黑板模式
                    if (GridTransparencyFakeBackground.Background != Brushes.Transparent)
                    {
                        SwitchBackground(null, null);
                    }

                    // 确保背景颜色正确设置为黑板颜色
                    CheckColorTheme(true);
                }), DispatcherPriority.Loaded);
            }

            // 应用无焦点模式设置
            ApplyNoFocusMode();

            // 实验性 WinRT 墨迹管线：加载完成后按当前逻辑工具挂载（默认关闭）。
            SyncWinRTInkPipelineWithLogicalTool();

            // 设置UIA置顶状态
            App.IsUIAccessTopMostEnabled = Settings.Advanced.EnableUIAccessTopMost;
            if (Settings.Advanced.EnableUIAccessTopMost && Settings.Advanced.IsAlwaysOnTop)
            {
                ApplyUIAccessTopMost();
            }

            _ = RunDeferredStartupPhaseBAsync();

            // 处理命令行参数中的文件路径
            HandleCommandLineFileOpen();

            // 检查模式设置并应用
            CheckMainWindowVisibility();
            EnsurePPTOnlyVisibilityProbeTimer();

            // 检查是否通过--board参数启动，如果是则自动切换到白板模式
            if (App.StartWithBoardMode)
            {
                LogHelper.WriteLogToFile("检测到--board参数，自动切换到白板模式", LogHelper.LogType.Event);
                // 延迟执行，确保UI已完全加载
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    SwitchToBoardMode();
                }), DispatcherPriority.Loaded);
            }

            // 检查是否通过--show参数启动，如果是则确保退出收纳模式并恢复浮动栏
            if (App.StartWithShowMode)
            {
                LogHelper.WriteLogToFile("检测到--show参数，退出收纳模式并恢复浮动栏", LogHelper.LogType.Event);
                // 延迟执行，确保UI已完全加载
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    // 如果当前处于收纳模式，则展开浮动栏
                    if (isFloatingBarFolded)
                    {
                        await UnFoldFloatingBar(new object());
                    }
                }), DispatcherPriority.Loaded);
            }

            // WindowChrome hit testing is initialized only after the HWND exists.  The
            // startup path previously set no-focus mode but never initialized the matching
            // transparent hit-through state, so the transparent window could consume input
            // until a tool/settings action called SetTransparentHitThrough().  Re-apply it
            // once all Loaded callbacks and startup mode changes have completed.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyTransparentHitTestForCurrentMode("startup-idle");
            }), DispatcherPriority.ApplicationIdle);

            LogHelper.WriteLogToFile(
                $"[Startup] 主窗口加载流程完成: mode={currentMode}, folded={isFloatingBarFolded}, pptOnly={Settings.ModeSettings.IsPPTOnlyMode}",
                LogHelper.LogType.Info);
        }



        /// <summary>
        /// 响应显示器/分辨率配置变化：在检测启用时显示分辨率变更通知，并在后台检查悬浮工具栏是否位于屏幕之外，若是则在延迟后尝试将其通过动画恢复到可见区域（在演示模式下使用不同的动画偏移）。 
        /// </summary>
        /// <param name="sender">触发事件的源对象（通常由系统事件触发）。</param>
        /// <param name="e">事件参数（未使用）。</param>
        public DelayAction dpiChangedDelayAction = new DelayAction();

        private void SystemEventsOnDisplaySettingsChanged(object sender, EventArgs e)
        {
            if (!Settings.Advanced.IsEnableResolutionChangeDetection) return;
            ShowNotification(string.Format(Properties.MainWindowStrings.Main_DisplayChanged, Screen.PrimaryScreen.Bounds.Width, Screen.PrimaryScreen.Bounds.Height));
            HandleFloatingBarRecovery();
        }

        private void MainWindow_OnDpiChanged(object sender, DpiChangedEventArgs e)
        {
            if (e.OldDpi.DpiScaleX != e.NewDpi.DpiScaleX && e.OldDpi.DpiScaleY != e.NewDpi.DpiScaleY && Settings.Advanced.IsEnableDPIChangeDetection)
            {
                ShowNotification(string.Format(Properties.MainWindowStrings.Main_DPIChanged, e.OldDpi.DpiScaleX, e.OldDpi.DpiScaleY, e.NewDpi.DpiScaleX, e.NewDpi.DpiScaleY));

                HandleFloatingBarRecovery();
            }

            UpdateWinRTInkTarget();
            _gpuInkHost?.NotifyDpiChanged();
        }

        private void HandleFloatingBarRecovery()
        {
            new Thread(() =>
            {
                try
                {
                    var isFloatingBarOutsideScreen = false;
                    var isInPPTPresentationMode = false;
                    // 必须显式传 CancellationToken：Dispatcher 没有 Invoke(Action, DispatcherPriority, TimeSpan) 重载，
                    // 否则 TimeSpan 会被绑定到 legacy Invoke(Delegate, priority, params object[]) 当成委托参数，
                    // UI 线程执行时抛 TargetParameterCountException。
                    Dispatcher.Invoke(() =>
                    {
                        isFloatingBarOutsideScreen = IsOutsideOfScreenHelper.IsOutsideOfScreen(ViewboxFloatingBar);
                        isInPPTPresentationMode = IsInPPTPresentationMode;
                    }, DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(5));
                    if (isFloatingBarOutsideScreen) dpiChangedDelayAction.DebounceAction(3000, null, () =>
                    {
                        if (!isFloatingBarFolded)
                        {
                            // 3 秒防抖期间可能已经进入/退出放映，用 UI 线程刚刷新过的状态挑场景
                            ShowFloatingBar(isInPPTPresentationMode
                                ? FloatingBarPlacement.PptExpanded
                                : FloatingBarPlacement.DesktopExpanded);
                        }
                    });
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"浮动工具栏恢复失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }).Start();
        }

        /// <summary>
        /// 根据 Settings.Advanced.WindowMode 切换窗口显示模式。
        /// </summary>
        /// <remarks>
        /// 如果该设置为 true，将窗口置为普通状态并调整到主屏幕的左上角(0,0)及主屏幕分辨率的宽高，使窗口覆盖整个主屏幕；
        /// 否则将窗口设为最大化状态。
        /// </remarks>
        public void SetWindowMode()
        {
            WindowSettingsHelper.SetWindowMode(this);
        }

        private bool _allowCloseAfterExitVerification;
        private bool _isExitVerificationInProgress;
        // internal：托盘重启（App 分部类）需要以实例方式设置此标记，放行后续 Closing 验证
        internal bool _forceCloseFromExitOrRestartButton;

        /// <summary>
        /// 处理主窗口的关闭流程：记录关闭事件，按需进行退出密码验证或多次确认并据此取消或允许关闭。
        /// </summary>
        /// <remarks>
        /// - 会首先写入关闭日志。 
        /// - 如果启用了退出密码验证，事件会被取消并异步弹出密码验证对话；验证通过后会再次触发关闭。 
        /// - 如果设置了“关闭时二次确认”，会依次弹出最多三个确认对话框，任一对话被取消则终止关闭。 
        /// - 在任何取消关闭的情况下都会写入相应的日志记录。 
        /// </remarks>
        /// <param name="sender">触发关闭事件的源对象（通常为窗口本身）。</param>
        /// <param name="e">关闭事件参数；方法会在需要中止关闭时将 <c>e.Cancel</c> 设为 <c>true</c>。</param>
        private async void Window_Closing(object sender, CancelEventArgs e)
        {
            EndBoardRoaming();
            CancelBoardRoamingPreviewRefresh();
            try
            {
                LogHelper.WriteLogToFile(
                    $"[Exit] 主窗口 Closing: ppt={IsInPPTPresentationMode}, mode={currentMode}, force={_forceCloseFromExitOrRestartButton}, verifyPending={_allowCloseAfterExitVerification}",
                    LogHelper.LogType.Info);
                if (_isReloadingForLanguageChange)
                    return;

                if (_forceCloseFromExitOrRestartButton)
                {
                    _forceCloseFromExitOrRestartButton = false;
                    _allowCloseAfterExitVerification = false;
                    return;
                }

                // 验证成功后只允许紧接着的这一次 Closing 事件通过。
                if (_allowCloseAfterExitVerification)
                {
                    _allowCloseAfterExitVerification = false;
                    return;
                }

                LogHelper.WriteLogToFile("[Exit] 主窗口开始关闭", LogHelper.LogType.Info);

                if (!_forceCloseFromExitOrRestartButton &&
                    IsInPPTPresentationMode)
                {
                    e.Cancel = true;
                    await ExitPPTPresentation();
                    LogHelper.WriteLogToFile("[Exit] 关闭请求转为退出 PPT 放映", LogHelper.LogType.Info);
                    return;
                }
                if (!_forceCloseFromExitOrRestartButton && currentMode != 0)
                {
                    e.Cancel = true;
                    CloseWhiteboardImmediately();
                    LogHelper.WriteLogToFile("[Exit] 关闭请求转为退出白板", LogHelper.LogType.Info);
                    return;
                }

                try
                {
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"关闭快抽悬浮按钮时出错: {ex.Message}", LogHelper.LogType.Error);
                }

                try
                {
                    if (SecurityManager.IsPasswordRequiredForExit(Settings))
                    {
                        e.Cancel = true;
                        if (_isExitVerificationInProgress) return;

                        _isExitVerificationInProgress = true;
                        await Dispatcher.BeginInvoke(new Action(async () =>
                        {
                            try
                            {
                                bool ok = await SecurityManager.PromptAndVerifyPasswordOrTotpAsync(Settings, this, Properties.MainWindowStrings.Main_ExitVerify, Properties.MainWindowStrings.Main_ExitVerifyPasswordOnly);
                                if (!ok)
                                {
                                    _forceCloseFromExitOrRestartButton = false;
                                    LogHelper.WriteLogToFile("[Exit] 退出密码验证未通过，取消关闭", LogHelper.LogType.Info);
                                    return;
                                }

                                _allowCloseAfterExitVerification = true;
                                Close();
                            }
                            catch (Exception ex)
                            {
                                // 走到这里说明验证流程中途失败且未置位放行标志，窗口会表现为"点关闭没反应"
                                LogHelper.WriteLogToFile($"[Exit] 退出密码验证流程异常，本次关闭未放行: {ex.Message}", LogHelper.LogType.Info);
                            }
                            finally
                            {
                                _isExitVerificationInProgress = false;
                            }
                        }), DispatcherPriority.Normal);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Exit] 检查是否需要退出密码验证失败: {ex.Message}", LogHelper.LogType.Info);
                }

                if (!CloseIsFromButton && Settings.Advanced.IsSecondConfirmWhenShutdownApp)
                {
                    var result1 = MessageBoxHelper.Show(this, Properties.MainWindowStrings.Main_CloseConfirm_Level1, "InkCanvasForClass",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning);

                    if (result1 == MessageBoxResult.Cancel)
                    {
                        _forceCloseFromExitOrRestartButton = false;
                        e.Cancel = true;
                        LogHelper.WriteLogToFile("[Exit] 第一次退出确认取消", LogHelper.LogType.Info);
                        return;
                    }

                    var result2 = MessageBoxHelper.Show(this, Properties.MainWindowStrings.Main_CloseConfirm_Level2, "InkCanvasForClass",
                        MessageBoxButton.OKCancel, MessageBoxImage.Error);

                    if (result2 == MessageBoxResult.Cancel)
                    {
                        _forceCloseFromExitOrRestartButton = false;
                        e.Cancel = true;
                        LogHelper.WriteLogToFile("[Exit] 第二次退出确认取消", LogHelper.LogType.Info);
                        return;
                    }

                    var result3 = MessageBoxHelper.Show(this, Properties.MainWindowStrings.Main_CloseConfirm_Level3, "InkCanvasForClass",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question);

                    if (result3 == MessageBoxResult.Cancel)
                    {
                        _forceCloseFromExitOrRestartButton = false;
                        e.Cancel = true;
                        LogHelper.WriteLogToFile("[Exit] 最终退出确认取消", LogHelper.LogType.Info);
                        return;
                    }

                    e.Cancel = false;
                    LogHelper.WriteLogToFile("[Exit] 用户确认关闭主窗口", LogHelper.LogType.Info);
                }

                if (e.Cancel) LogHelper.WriteLogToFile("[Exit] 主窗口关闭已取消", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"关闭异常: {ex}", LogHelper.LogType.Error);
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

        private void MainWindow_OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (Settings.Advanced.IsEnableForceFullScreen)
            {
                if (isLoaded) ShowNotification(
                    $"检测到窗口大小变化，已自动恢复到全屏：{Screen.PrimaryScreen.Bounds.Width}x{Screen.PrimaryScreen.Bounds.Height}（缩放比例为{Screen.PrimaryScreen.Bounds.Width / SystemParameters.PrimaryScreenWidth}x{Screen.PrimaryScreen.Bounds.Height / SystemParameters.PrimaryScreenHeight}）");
                WindowState = WindowState.Maximized;
                MoveWindow(new WindowInteropHelper(this).Handle, 0, 0,
                    Screen.PrimaryScreen.Bounds.Width,
                    Screen.PrimaryScreen.Bounds.Height, true);
            }
        }


        /// <summary>
        /// 在窗口关闭时释放和清理所有相关资源并执行退出流程。
        /// </summary>
        /// <param name="sender">触发关闭事件的对象（通常为主窗口）。</param>
        /// <param name="e">关闭事件的参数（未使用）。</param>
        private void Window_Closed(object sender, EventArgs e)
        {
            LogHelper.WriteLogToFile("[Exit] 主窗口 Closed，开始释放资源", LogHelper.LogType.Info);
            ShutdownCompanionZOrderSynchronizer();

            // 先停输入栈：后续清理会让 inkCanvas/页面陆续失效，输入线程不应再投递新触点。
            DisarmCloseShapeMenuAfterLongPressLift();
            CancelScheduledShapeMenuClose();
            ShutdownRawInputStack();
            ShutdownWinRTInkPipeline(disposeOverlay: true);
            ShutdownGpuInkHost();
            DisposeWpfNativeWetInkHandoff();
            Helpers.InkLiveRender.Shutdown();

            // 重启可直接调用 Application.Shutdown，无法依赖取消 Closing。写入线程不等待 UI 续体。
            // 先等待保存，再启动退出保险丝，避免保险丝提前中断写入。
            if (!_uinkSaves.DrainAsync().Wait(TimeSpan.FromSeconds(30)))
                LogHelper.WriteLogToFile("UInk 退出时等待保存超过 30 秒", LogHelper.LogType.Warning);

            // 进入不可逆的退出清理阶段：启动退出保险丝。
            // 后续清理链（相机/PPT COM/插件卸载等）任一步卡死时，由保险丝超时强制结束进程，
            // 否则会出现"窗口已关、任务管理器里进程仍挂着"的残留。
            // 语言切换重载窗口时新主窗口已接管，不进入退出流程，不能装保险丝。
            if (!_isReloadingForLanguageChange)
            {
                App.ArmExitFuse();
            }

            RealtimeInkFrameScheduler.Clear();
            try
            {
                SystemEvents.DisplaySettingsChanged -= SystemEventsOnDisplaySettingsChanged;
                SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"MainWindow | 取消系统事件订阅失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            try
            {
                Helpers.GlobalTouchInput.ContactsEnded -= NotifyCanvasInputIdle;
                NotificationCenterService.NotificationRequested -= NotificationCenterService_NotificationRequested;
                AnnouncementService.UnreadCountChanged -= OnAnnouncementUnreadCountChanged;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"MainWindow | 取消静态事件订阅失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            try { _notificationProviderCancellation.Cancel(); _notificationProviderCancellation.Dispose(); } catch { }
            try { _policyDeadlineCheckCancellation?.Cancel(); _policyDeadlineCheckCancellation?.Dispose(); _policyDeadlineCheckCancellation = null; } catch { }
            try { _announcementService = null; } catch { }
            try { _chickenSoupAutoRotationTimer?.Stop(); _chickenSoupAutoRotationTimer = null; } catch { }
            try { _inkSmoothingManager?.Dispose(); _inkSmoothingManager = null; } catch { }
            _systemThemeRetryTimer?.Stop();
            // 玻璃浮动栏刻意不设 Owner，必须显式关闭，否则残留窗口会挡住进程退出
            HideLiquidGlassBar();

            try
            {
                PPTTimeCapsule?.Dispose();

                // 清理视频展台资源
                if (_cameraService != null)
                {
                    _cameraService.FrameReceived -= CameraService_FrameReceived;
                    _cameraService.ErrorOccurred -= CameraService_ErrorOccurred;
                    _cameraService.Dispose();
                    _cameraService = null;
                }
                lock (_videoPresenterFrameLock)
                {
                    _lastFrame?.Dispose();
                    _lastFrame = null;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            // 释放PPT管理器资源
            DisposePPTManagers();

            // 清理剪贴板监控
            CleanupClipboardMonitoring();
            ClipboardNotification.Stop();

            // 清理 PPT PageUp/PageDown 低级键盘钩子
            if (_pptPageKeyHook != null)
            {
                _pptPageKeyHook.Dispose();
                _pptPageKeyHook = null;
            }

            // 清理全局快捷键管理器
            if (_globalHotkeyManager != null)
            {
                _globalHotkeyManager.Dispose();
                _globalHotkeyManager = null;
            }

            // 清理墨迹渐隐管理器
            if (_inkFadeManager != null)
            {
                _inkFadeManager.ClearAllFadingStrokes();
                _inkFadeManager = null;
            }

            // 清理悬浮窗拦截管理器
            if (_floatingWindowInterceptorManager != null)
            {
                _floatingWindowInterceptorManager.Dispose();
                _floatingWindowInterceptorManager = null;
            }

            // 清理窗口概览模型
            if (_windowOverviewModel != null)
            {
                _windowOverviewModel.Dispose();
                _windowOverviewModel = null;
            }

            // 停止置顶维护
            StopTopmostMaintenance();

            // 停输入线程并恢复被多鼠标模式隐藏的系统指针
            ShutdownRawInputStack();

            // 清理统一窗口置顶管理器
            WindowTopmostManager.Shutdown();

            LogHelper.WriteLogToFile("[Exit] 主窗口资源释放完成", LogHelper.LogType.Info);

            // 检查是否有待安装的更新
            CheckPendingUpdates();

            // ShutdownMode 为 OnExplicitShutdown，主窗口关闭后必须显式 Shutdown，
            // 否则窗口全部消失但进程（连同看门狗）残留，用户再启动会被互斥体挡回（误判为重启失败）。
            // 语言切换重载窗口时新主窗口已先 Show 并接管，此场景跳过。
            if (Application.Current != null && !_isReloadingForLanguageChange)
            {
                Application.Current.Shutdown();
            }
        }

        private void CheckPendingUpdates()
        {
            try
            {
                UpdatePolicySeverity pendingSeverity = UpdatePolicyEngine.ResolveEffectiveSeverity(
                    AvailableLatestLineGroup?.PolicySeverity ?? UpdatePolicySeverity.Optional,
                    AvailableLatestLineGroup?.PolicyDeadline,
                    DateTimeOffset.UtcNow);
                bool pendingPolicyMandatory =
                    AvailableLatestLineGroup?.IsPolicyControlled == true &&
                    AvailableLatestLineGroup.PolicySeverity.HasValue &&
                    UpdatePolicyEngine.OverridesAutoUpdateOff(pendingSeverity);
                // 如果有可用的更新版本且启用了自动更新，或策略要求必须更新
                if (AvailableLatestVersion != null &&
                    (Settings.Startup.IsAutoUpdate || pendingPolicyMandatory))
                {
                    // 检查更新文件是否已下载
                    if (IsUpdateReadyForInstall(AvailableLatestVersion))
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | Installing pending update v{AvailableLatestVersion} on application close");

                        // 设置为用户主动退出，避免被看门狗判定为崩溃
                        App.IsAppExitByUser = true;

                        // 创建批处理脚本并启动，软件关闭后会执行更新操作
                        AutoUpdateHelper.InstallNewVersionApp(AvailableLatestVersion, true);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | Error checking pending updates: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        // 使用多线路组下载更新
        internal async Task<bool> DownloadUpdateWithFallback(string version, AutoUpdateHelper.UpdateLineGroup primaryGroup, UpdateChannel channel)
        {
            try
            {
                var availableGroups = await AutoUpdateHelper.GetAvailableLineGroupsOrdered(channel);
                var orderedGroups = AutoUpdateHelper.BuildDownloadGroupOrder(primaryGroup, availableGroups);

                if (orderedGroups.Count == 0)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 没有可用的线路组", LogHelper.LogType.Error);
                    return false;
                }

                LogHelper.WriteLogToFile(
                    $"AutoUpdate | 使用 {orderedGroups.Count} 个线路组进行增量与整包下载，优先: {orderedGroups[0].GroupName}");
                return await AutoUpdateHelper.DownloadSetupFileWithFallback(version, orderedGroups);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 下载更新时出错: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        public async void AutoUpdate()
        {
            try
            {
                bool autoUpdatePaused = false;
                if (!string.IsNullOrEmpty(Settings.Startup.AutoUpdatePauseUntilDate))
                {
                    if (DateTime.TryParse(Settings.Startup.AutoUpdatePauseUntilDate, out DateTime pauseUntilDate))
                    {
                        if (DateTime.Now < pauseUntilDate)
                        {
                            autoUpdatePaused = true;
                        }
                        else
                        {
                            LogHelper.WriteLogToFile($"AutoUpdate | 暂停期已过，恢复自动更新检查");
                            Settings.Startup.AutoUpdatePauseUntilDate = "";
                            try { await Dispatcher.InvokeAsync(() => SaveSettingsToFile()); } catch (TaskCanceledException) { } catch (ObjectDisposedException) { }
                        }
                    }
                }

                // 清除之前的更新状态，确保使用新通道重新检查
                AvailableLatestVersion = null;
                AvailableLatestLineGroup = null;
                AvailableLatestReleaseNotes = null;

                // 使用当前选择的更新通道检查更新
                var (remoteVersion, lineGroup, apiReleaseNotes) = await AutoUpdateHelper.CheckForUpdates(Settings.Startup.UpdateChannel);
                await ProcessUpdateCheckResultAsync(
                    remoteVersion,
                    lineGroup,
                    apiReleaseNotes,
                    fromRetry: false,
                    autoUpdatePaused: autoUpdatePaused);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | Error in AutoUpdate: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        internal async Task<bool> ProcessUpdateCheckResultAsync(
            string remoteVersion,
            AutoUpdateHelper.UpdateLineGroup lineGroup,
            string apiReleaseNotes,
            bool fromRetry,
            bool autoUpdatePaused = false)
        {
            AvailableLatestVersion = remoteVersion;
            AvailableLatestLineGroup = lineGroup;
            AvailableLatestReleaseNotes = apiReleaseNotes;

            bool policyControlled = lineGroup?.IsPolicyControlled == true;
            DateTimeOffset policyNow = DateTimeOffset.UtcNow;
            UpdatePolicySeverity policySeverity = UpdatePolicyEngine.ResolveEffectiveSeverity(
                lineGroup?.PolicySeverity ?? UpdatePolicySeverity.Optional,
                lineGroup?.PolicyDeadline,
                policyNow);
            bool policyBlocking =
                policyControlled &&
                UpdatePolicyEngine.BlocksUsage(policySeverity, lineGroup?.PolicyDeadline, policyNow);
            bool mandatoryPolicy =
                policyControlled && UpdatePolicyEngine.OverridesAutoUpdateOff(policySeverity);
            if (policyControlled && lineGroup?.PolicyDeadline is DateTimeOffset deadline)
                SchedulePolicyDeadlineCheck(deadline);
            if (autoUpdatePaused && !mandatoryPolicy)
            {
                LogHelper.WriteLogToFile(
                    $"AutoUpdate | 自动更新已暂停，直到 {Settings.Startup.AutoUpdatePauseUntilDate}");
                return true;
            }

            bool isDownloadSuccessful = false;
            bool hasValidLineGroup = lineGroup != null;

            if (AvailableLatestVersion != null)
            {
                try
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        timerCheckAutoUpdateRetry.Stop();
                        updateCheckRetryCount = 0;
                    });
                }
                catch (TaskCanceledException) { }
                catch (ObjectDisposedException) { }

                if (AutoUpdateHelper.IsRuntimeRepairRequired())
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 检测到 net6/net10 运行时错配，开始自动修复到 {AvailableLatestVersion}");
                    bool repairDownloaded = await DownloadUpdateWithFallback(
                        AvailableLatestVersion,
                        AvailableLatestLineGroup,
                        Settings.Startup.UpdateChannel);
                    if (repairDownloaded)
                    {
                        try
                        {
                            if (AutoUpdateHelper.InstallNewVersionApp(AvailableLatestVersion, true))
                                return true;
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile(
                                $"AutoUpdate | 启动运行时修复安装失败: {ex.Message}",
                                LogHelper.LogType.Error);
                        }
                    }
                    else
                    {
                        LogHelper.WriteLogToFile(
                            "AutoUpdate | 运行时修复包下载失败，保留普通更新提示",
                            LogHelper.LogType.Warning);
                    }
                }

                // 检测到新版本
                LogHelper.WriteLogToFile($"AutoUpdate | New version available: {AvailableLatestVersion}");

                var updateMessage = new NotificationMessage
                {
                    Id = "update-" + AvailableLatestVersion,
                    Type = policyBlocking ? NotificationMessageType.Urgent : NotificationMessageType.Update,
                    Level = policyBlocking
                        ? NotificationMessageLevel.Critical
                        : policySeverity == UpdatePolicySeverity.Recommended
                            ? NotificationMessageLevel.High
                            : NotificationMessageLevel.Normal,
                    Title = NotificationStrings.UpdateTitle,
                    Summary = string.Format(NotificationStrings.NewVersion, AvailableLatestVersion),
                    Content = AvailableLatestReleaseNotes ?? string.Empty,
                    Icon = policyBlocking ? "Warning" : "Update",
                    ActionText = NotificationStrings.ViewDetails,
                    DisplaySeconds = Settings?.Notification?.UpdateDurationSeconds > 0 ? Settings.Notification.UpdateDurationSeconds : 3,
                    Source = "update",
                    Action = () =>
                    {
                        try
                        {
                            Ink_Canvas.SettingsHost.SettingsRoute.Open("UpdatePage");
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"打开更新设置页失败: {ex.Message}", LogHelper.LogType.Warning);
                        }
                    }
                };

                NotificationCenterService.Enqueue(updateMessage);

                // 检查是否是用户选择跳过的版本
                if (!string.IsNullOrEmpty(Settings.Startup.SkippedVersion) &&
                    Settings.Startup.SkippedVersion == AvailableLatestVersion &&
                    (!policyControlled || UpdatePolicyEngine.AllowsSkip(policySeverity)))
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | Version {AvailableLatestVersion} was marked to be skipped by the user");
                    return true; // 跳过此版本，不执行更新操作
                }

                // 如果检测到的版本与跳过的版本不同，则清除跳过版本记录
                // 这确保用户只能跳过当前最新版本，而不是永久跳过所有更新
                if (!string.IsNullOrEmpty(Settings.Startup.SkippedVersion) &&
                    Settings.Startup.SkippedVersion != AvailableLatestVersion)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | Detected new version {AvailableLatestVersion} different from skipped version {Settings.Startup.SkippedVersion}, clearing skip record");
                    Settings.Startup.SkippedVersion = "";
                    try { await Dispatcher.InvokeAsync(() => SaveSettingsToFile()); } catch (TaskCanceledException) { } catch (ObjectDisposedException) { }
                }

                // 如果启用了静默更新，则自动下载更新而不显示提示
                bool shouldProcessAutomatically =
                    mandatoryPolicy ||
                    (Settings.Startup.IsAutoUpdate && Settings.Startup.IsAutoUpdateWithSilence);
                if (shouldProcessAutomatically)
                {
                    LogHelper.WriteLogToFile(
                        mandatoryPolicy
                            ? $"AutoUpdate | Policy severity {policySeverity} requires installation regardless of auto-update setting"
                            : "AutoUpdate | Silent update enabled, downloading update automatically without notification");

                    // 静默下载更新，使用多线路组下载功能
                    isDownloadSuccessful = await DownloadUpdateWithFallback(AvailableLatestVersion, AvailableLatestLineGroup, Settings.Startup.UpdateChannel);

                    if (policyBlocking)
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdate | Policy severity {policySeverity} requires blocking update enforcement");
                        BeginCriticalUpdateEnforcement();
                        return true;
                    }

                    if (isDownloadSuccessful)
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | Update downloaded successfully, will install when conditions are met");

                        // 启动检查定时器，定期检查是否可以安装
                        try { await Dispatcher.InvokeAsync(() => timerCheckAutoUpdateWithSilence.Start()); } catch (TaskCanceledException) { } catch (ObjectDisposedException) { }
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | Silent update download failed", LogHelper.LogType.Error);
                    }

                    return true;
                }

                // 如果没有启用静默更新，则记录日志并依赖 Toast 通知用户。
                // 用户可在 设置 → 更新 中查看版本说明并选择更新方式。
                LogHelper.WriteLogToFile(
                    $"AutoUpdate | New version {AvailableLatestVersion} available; user notified via toast, will act from settings page.");
                return true;
            }
            else if (hasValidLineGroup)
            {
                LogHelper.WriteLogToFile("AutoUpdate | Current version is already the latest, no retry needed");

                try
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        timerCheckAutoUpdateRetry.Stop();
                        updateCheckRetryCount = 0;
                    });
                }
                catch (TaskCanceledException) { }
                catch (ObjectDisposedException) { }
                return true;
            }
            else if (!fromRetry)
            {
                // 检查更新失败，启动重试定时器
                LogHelper.WriteLogToFile("AutoUpdate | Update check failed, starting retry timer");

                // 重置重试计数
                updateCheckRetryCount = 0;

                // 启动重试定时器，10分钟后重新检查
                try { await Dispatcher.InvokeAsync(() => timerCheckAutoUpdateRetry.Start()); } catch (TaskCanceledException) { } catch (ObjectDisposedException) { }

                // 清理更新文件夹
                AutoUpdateHelper.DeleteUpdatesFolder();
            }

            return false;
        }

        private void BeginCriticalUpdateEnforcement()
        {
            if (Interlocked.Exchange(ref _criticalUpdateEnforcementScheduled, 1) != 0)
                return;
            _ = EnforceCriticalUpdateAsync();
        }

        private void SchedulePolicyDeadlineCheck(DateTimeOffset deadline)
        {
            _policyDeadlineCheckCancellation?.Cancel();
            _policyDeadlineCheckCancellation?.Dispose();
            _policyDeadlineCheckCancellation = null;

            DateTimeOffset normalizedDeadline = deadline.ToUniversalTime();
            if (normalizedDeadline <= DateTimeOffset.UtcNow)
                return;

            var cancellation = new CancellationTokenSource();
            _policyDeadlineCheckCancellation = cancellation;
            _ = RunPolicyDeadlineCheckAsync(normalizedDeadline, cancellation.Token);
        }

        private async Task RunPolicyDeadlineCheckAsync(
            DateTimeOffset deadline,
            CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                        break;
                    TimeSpan delay = remaining > TimeSpan.FromDays(1)
                        ? TimeSpan.FromDays(1)
                        : remaining;
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }

                if (cancellationToken.IsCancellationRequested ||
                    Dispatcher.HasShutdownStarted ||
                    Dispatcher.HasShutdownFinished)
                {
                    return;
                }
                _ = Dispatcher.InvokeAsync(() => AutoUpdate());
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"AutoUpdate | 更新截止时间检查调度失败: {ex.Message}",
                    LogHelper.LogType.Error);
            }
        }

        private async Task EnforceCriticalUpdateAsync()
        {
            try
            {
                while (true)
                {
                    if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                        return;

                    bool stillRequired = await Dispatcher.InvokeAsync(IsCurrentUpdateBlocking);
                    if (!stillRequired)
                        return;

                    bool canShow = await Dispatcher.InvokeAsync(CanShowCriticalUpdateWindow);
                    if (canShow)
                        break;

                    await Task.Delay(1500);
                }

                await Dispatcher.InvokeAsync(ShowCriticalUpdateWindow);
            }
            catch (TaskCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"AutoUpdate | 强制更新界面显示失败: {ex.Message}",
                    LogHelper.LogType.Error);
            }
            finally
            {
                Interlocked.Exchange(ref _criticalUpdateEnforcementScheduled, 0);
            }
        }

        private bool IsCurrentUpdateBlocking()
        {
            if (string.IsNullOrWhiteSpace(AvailableLatestVersion) ||
                AvailableLatestLineGroup?.IsPolicyControlled != true ||
                !AvailableLatestLineGroup.PolicySeverity.HasValue)
            {
                return false;
            }

            return UpdatePolicyEngine.BlocksUsage(
                AvailableLatestLineGroup.PolicySeverity.Value,
                AvailableLatestLineGroup.PolicyDeadline,
                DateTimeOffset.UtcNow);
        }

        private bool CanShowCriticalUpdateWindow()
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return false;
            if (!IsLoaded || !IsVisible || inkCanvas == null || _criticalUpdateWindowOpen)
                return false;

            return inkCanvas.EditingMode != InkCanvasEditingMode.Ink &&
                   Topmost &&
                   !isHidingSubPanelsWhenInking;
        }

        private void ShowCriticalUpdateWindow()
        {
            if (_criticalUpdateWindowOpen ||
                !IsCurrentUpdateBlocking() ||
                !CanShowCriticalUpdateWindow())
            {
                return;
            }

            string version = AvailableLatestVersion;
            AutoUpdateHelper.UpdateLineGroup group = AvailableLatestLineGroup;
            _criticalUpdateWindowOpen = true;
            LogHelper.WriteLogToFile(
                $"AutoUpdate | 显示强制更新界面: current={AutoUpdateHelper.GetCurrentReleaseVersion()}, target={version}");
            try
            {
                var window = new CriticalUpdateWindow(
                    this,
                    AutoUpdateHelper.GetCurrentReleaseVersion(),
                    version,
                    group?.PolicyReason,
                    group?.PolicyDeadline,
                    IsUpdateReadyForInstall(version),
                    () => EnsureCriticalUpdateReadyAsync(version, group),
                    () => AutoUpdateHelper.InstallNewVersionApp(version, true),
                    () =>
                    {
                        _forceCloseFromExitOrRestartButton = true;
                        App.IsAppExitByUser = true;
                        Application.Current.Shutdown();
                    });
                window.ShowDialog();
            }
            finally
            {
                _criticalUpdateWindowOpen = false;
            }
        }

        private async Task<bool> EnsureCriticalUpdateReadyAsync(
            string version,
            AutoUpdateHelper.UpdateLineGroup group)
        {
            if (IsUpdateReadyForInstall(version))
                return true;

            bool downloaded = await DownloadUpdateWithFallback(
                version,
                group,
                Settings.Startup.UpdateChannel);
            return downloaded || IsUpdateReadyForInstall(version);
        }

        private static bool IsUpdateReadyForInstall(string version)
        {
            if (string.IsNullOrWhiteSpace(version))
                return false;
            try
            {
                if (VersionedUpdateManager.IsPreparedInstall(version))
                    return true;
                string statusPath = AutoUpdateHelper.GetUpdateDownloadStatusFilePath(version);
                if (!File.Exists(statusPath) ||
                    !string.Equals(
                        File.ReadAllText(statusPath).Trim(),
                        "true",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                return File.Exists(AutoUpdateHelper.GetLocalUpdateZipFilePath(version));
            }
            catch
            {
                return false;
            }
        }

        // 添加一个辅助方法，根据当前编辑模式设置光标
        public void SetCursorBasedOnEditingMode(InkCanvas canvas)
        {
            if (canvas == null) return;

            if (canvas == inkCanvas && !IsPenDrawingCursorEligible())
            {
                _penCursorDotVisible = false;
                _penCursorInContact = false;
                _penSystemCursorHidden = false;
                _touchCursorDotVisible = false;
                HidePenCursorDotVisual();
            }

            // 物理笔在「随笔尖圆点」或「隐藏光标」模式下由软件接管，期间模式刷新不能把系统箭头放回来。
            int activeStylusMode = ResolveStylusCursorMode(Settings);
            if (_penSystemCursorHidden
                && (activeStylusMode == 4 || (activeStylusMode == 0 && (_penCursorDotVisible || _penCursorInContact)))
                && IsPenDrawingCursorEligible())
            {
                canvas.UseCustomCursor = true;
                canvas.ForceCursor = true;
                canvas.Cursor = Cursors.None;
                return;
            }

            // 套索选择模式下光标始终显示，无论用户设置如何
            if (canvas.EditingMode == InkCanvasEditingMode.Select)
            {
                canvas.UseCustomCursor = true;
                canvas.ForceCursor = true;
                canvas.Cursor = Cursors.Cross;
                return;
            }

            if (canvas.EditingMode == InkCanvasEditingMode.EraseByPoint)
            {
                canvas.UseCustomCursor = true;
                canvas.ForceCursor = true;
                canvas.Cursor = Cursors.None;
                return;
            }

            if (canvas == inkCanvas
                && (IsBoardRoamingMode || (_isVideoPresenterSpecialMode && IsRoamingToolSelected)))
            {
                canvas.UseCustomCursor = true;
                canvas.ForceCursor = true;
                canvas.Cursor = (_isBoardRoamingPointerDown || _isBoothMouseDragging)
                    ? Cursors.Hand
                    : Cursors.Arrow;
                return;
            }

            // 普通画笔模式下按设备类型分别解析光标（鼠标 / 数位板笔 / 触摸屏）。
            if (IsPenDrawingCursorEligible())
            {
                if (canvas == inkCanvas && _lastCanvasPointerSource == CanvasPointerCursorSource.Pen)
                {
                    int stylusMode = ResolveStylusCursorMode(Settings);
                    if (stylusMode == 0 || stylusMode == 4)
                    {
                        canvas.UseCustomCursor = true;
                        canvas.ForceCursor = true;
                        canvas.Cursor = Cursors.None;
                        return;
                    }
                    if (stylusMode == 2)
                    {
                        Cursor builtInCursor = LoadBuiltInPenCursor();
                        if (builtInCursor != null)
                        {
                            canvas.UseCustomCursor = true;
                            canvas.ForceCursor = true;
                            canvas.Cursor = builtInCursor;
                            return;
                        }
                    }
                    else if (ShouldUseCustomStylusCursor(Settings, out string customStylusPath))
                    {
                        Cursor customCursor = LoadCustomCursor(customStylusPath);
                        if (customCursor != null)
                        {
                            canvas.UseCustomCursor = true;
                            canvas.ForceCursor = true;
                            canvas.Cursor = customCursor;
                            return;
                        }
                    }
                }
                else if (canvas == inkCanvas && _lastCanvasPointerSource == CanvasPointerCursorSource.Touch)
                {
                    int touchMode = ResolveTouchCursorMode(Settings);
                    if (touchMode == 0 || touchMode == 1)
                    {
                        canvas.UseCustomCursor = true;
                        canvas.ForceCursor = true;
                        canvas.Cursor = Cursors.None;
                        return;
                    }
                    if (touchMode == 3)
                    {
                        Cursor builtInCursor = LoadBuiltInPenCursor();
                        if (builtInCursor != null)
                        {
                            canvas.UseCustomCursor = true;
                            canvas.ForceCursor = true;
                            canvas.Cursor = builtInCursor;
                            return;
                        }
                    }
                    else if (ShouldUseCustomTouchCursor(Settings, out string customTouchPath))
                    {
                        Cursor customCursor = LoadCustomCursor(customTouchPath);
                        if (customCursor != null)
                        {
                            canvas.UseCustomCursor = true;
                            canvas.ForceCursor = true;
                            canvas.Cursor = customCursor;
                            return;
                        }
                    }
                }
                else if (ShouldUseBuiltInPenMouseCursor(Settings))
                {
                    Cursor builtInCursor = LoadBuiltInPenCursor();
                    if (builtInCursor != null)
                    {
                        canvas.UseCustomCursor = true;
                        canvas.ForceCursor = true;
                        canvas.Cursor = builtInCursor;
                        return;
                    }
                }
                else if (ShouldUseCustomMouseCursor(Settings, out string customPath))
                {
                    Cursor customCursor = LoadCustomCursor(customPath);
                    if (customCursor != null)
                    {
                        canvas.UseCustomCursor = true;
                        canvas.ForceCursor = true;
                        canvas.Cursor = customCursor;
                        return;
                    }
                }
            }
            if (IsPenDrawingCursorEligible()
                || canvas.EditingMode == InkCanvasEditingMode.Ink
                || canvas.EditingMode == InkCanvasEditingMode.InkAndGesture
                || canvas.EditingMode == InkCanvasEditingMode.GestureOnly)
            {
                // Avoid WPF InkCanvas's built-in 1px PenCursorManager dot when entering annotation mode.
                canvas.UseCustomCursor = true;
                canvas.ForceCursor = true;
                canvas.Cursor = Cursors.Arrow;
                return;
            }
            canvas.UseCustomCursor = false;
            canvas.ForceCursor = false;
            canvas.Cursor = null;
        }

        private static Cursor LoadBuiltInPenCursor()
        {
            lock (_cursorLock)
            {
                if (_cachedBuiltInPenCursor != null)
                    return _cachedBuiltInPenCursor;

                try
                {
                    var sri = Application.GetResourceStream(new Uri("Resources/Cursors/Pen.cur", UriKind.Relative))
                        ?? Application.GetResourceStream(new Uri("pack://application:,,,/InkCanvasForClass;component/Resources/Cursors/Pen.cur", UriKind.Absolute));
                    if (sri?.Stream != null)
                    {
                        using (sri.Stream)
                        {
                            _cachedBuiltInPenCursor = new Cursor(sri.Stream);
                        }
                        return _cachedBuiltInPenCursor;
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"加载内置画笔光标失败: {ex.Message}", LogHelper.LogType.Error);
                }
                return null;
            }
        }

        private static Cursor LoadCustomCursor(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return null;

            lock (_cursorLock)
            {
                if (_cachedCustomCursors.TryGetValue(path, out var existing) && existing != null)
                    return existing;

                try
                {
                    var cursor = new Cursor(path);
                    _cachedCustomCursors[path] = cursor;
                    return cursor;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"加载自定义光标失败 ({path}): {ex.Message}", LogHelper.LogType.Error);
                    _cachedCustomCursors.Remove(path);
                    return null;
                }
            }
        }

        // 鼠标输入
        private void inkCanvas_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
            {
                if (BeginSecAgentStrokeErase(e.GetPosition(inkCanvas)))
                {
                    e.Handled = true;
                    return;
                }
            }
            // 视频展台特殊模式：非 Ink 模式下，鼠标左键拖动应该移动摄像头预览画面，
            // 而不是触发 InkCanvas 内部框选逻辑。这里拦截事件，启动鼠标拖动。
            if (VideoPresenterSpecialMode_HandleMouseDown(e))
            {
                return;
            }

            if (IsCurrentPageFrozen && IsFreezeMutatingMode(inkCanvas.EditingMode))
            {
                TryBlockFrozenPageMutation("修改冻结页面");
                e.Handled = true;
                return;
            }

            // 使用辅助方法设置光标
            SetCursorBasedOnEditingMode(sender as InkCanvas);

            // 检查是否点击了空白区域或其他非图片元素
            var hitTest = e.OriginalSource;
            var dependencyObject = hitTest as DependencyObject;
            bool clickedMediaControl = false;
            bool clickedSecAgentSceneElement = false;
            while (dependencyObject != null)
            {
                if (dependencyObject is CanvasMediaControl)
                {
                    clickedMediaControl = true;
                    break;
                }
                if (string.Equals(dependencyObject.GetType().FullName, "Ink_Canvas.SecAgent.Plugin.SvgSceneElement", StringComparison.Ordinal)
                    || string.Equals(dependencyObject.GetType().FullName, "Ink_Canvas.SecAgent.Plugin.SvgCanvasElement", StringComparison.Ordinal)
                    || string.Equals(dependencyObject.GetType().FullName, "Ink_Canvas.SecAgent.Plugin.SvgSceneGroup", StringComparison.Ordinal))
                {
                    clickedSecAgentSceneElement = true;
                    break;
                }
                dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
            }
            if (!(hitTest is Image) && !(hitTest is MediaElement) && !(hitTest is CanvasMediaControl) && !clickedMediaControl && !clickedSecAgentSceneElement)
            {
                // 如果当前有选中的元素，取消选中状态
                if (currentSelectedElement != null)
                {
                    // 取消选中元素
                    UnselectElement(currentSelectedElement);
                    currentSelectedElement = null;

                    // 重置为选择模式，确保用户可以继续选择其他元素
                    SetCurrentToolMode(InkCanvasEditingMode.Select);
                    // 更新模式缓存
                    UpdateCurrentToolMode("select");
                    // 刷新浮动栏高光显示
                    SetFloatingBarHighlightPosition("select");
                }
            }

        }

        private void inkCanvas_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (inkCanvas?.EditingMode != InkCanvasEditingMode.EraseByStroke || e.LeftButton != MouseButtonState.Pressed)
                return;

            if (MoveSecAgentStrokeErase(e.GetPosition(inkCanvas)))
            {
                e.Handled = true;
            }
        }

        private void inkCanvas_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (inkCanvas?.EditingMode == InkCanvasEditingMode.EraseByStroke)
                EndSecAgentStrokeErase();
        }

        // 手写笔输入
        private void inkCanvas_StylusDown(object sender, StylusDownEventArgs e)
        {
            if (ShouldSkipRawOwnedPenStylusEvent(e, isUp: false)) return;
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
            {
                if (BeginSecAgentStrokeErase(e.GetPosition(inkCanvas)))
                {
                    e.Handled = true;
                    return;
                }
            }
            _stylusDownTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            if (IsBoardRoamingMode)
            {
                // 触摸提升的 Stylus 事件留给 PreviewTouch，不能阻断触摸事件或重复平移。
                if (IsTouchStylusDevice(e.StylusDevice)) return;
                inkCanvas.CaptureStylus();
                BlackboardUIGridForInkReplay.IsHitTestVisible = false;
                BeginBoardRoamingContact(e.StylusDevice.Id, e.GetPosition(inkCanvas));
                e.Handled = true;
                return;
            }

            if (IsCurrentPageFrozen && IsFreezeMutatingMode(inkCanvas.EditingMode))
            {
                TryBlockFrozenPageMutation("修改冻结页面");
                e.Handled = true;
                return;
            }

            // 使用辅助方法设置光标
            SetCursorBasedOnEditingMode(sender as InkCanvas);
        }

        private void inkCanvas_StylusMove(object sender, StylusEventArgs e)
        {
            if (ShouldSkipRawOwnedPenStylusEvent(e, isUp: false)) return;
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                && MoveSecAgentStrokeErase(e.GetPosition(inkCanvas)))
            {
                e.Handled = true;
                return;
            }
            if (!IsBoardRoamingMode || IsTouchStylusDevice(e.StylusDevice)) return;

            MoveBoardRoamingContact(e.StylusDevice.Id, e.GetPosition(inkCanvas));
            e.Handled = true;
        }

        // 手写笔抬起事件（用于橡皮擦自动切换）
        private void inkCanvas_StylusUp(object sender, StylusEventArgs e)
        {
            if (ShouldSkipRawOwnedPenStylusEvent(e, isUp: true)) return;
            EndSecAgentStrokeErase();
            if (IsBoardRoamingMode && IsTouchStylusDevice(e.StylusDevice)) return;
            if (IsBoardRoamingMode)
            {
                EndBoardRoamingContact(e.StylusDevice.Id);

                if (_boardRoamingContactIds.Count == 0)
                {
                    inkCanvas.ReleaseStylusCapture();
                    ViewboxFloatingBar.IsHitTestVisible = true;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                }
                e.Handled = true;
                return;
            }

            HandleEraserOperationEnded();
        }

        /// <summary>
        /// 处理橡皮擦操作结束事件
        /// </summary>
        private void HandleEraserOperationEnded()
        {
            try
            {
                // 检查是否在橡皮擦模式且启用了自动切换功能
                if ((inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint ||
                     inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke) &&
                    Settings.Canvas.EnableEraserAutoSwitchBack)
                {
                    // 启动或重启计时器
                    StartEraserAutoSwitchBackTimer();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理橡皮擦操作结束事件失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 注册橡皮擦操作监听器（在切换到橡皮擦模式时调用）
        /// </summary>
        private void RegisterEraserOperationListeners()
        {
            // 事件已经在构造函数中注册，这里只需要确保计时器在操作结束时启动
            // 实际的启动逻辑在HandleEraserOperationEnded中处理
        }

        // 触摸结束，恢复光标

        #endregion Definations and Loading


        // 在MainWindow类中添加：
        private void ApplyCurrentEraserShape()
        {
            double k = 1;
            switch (Settings.Canvas.EraserSize)
            {
                case 0:
                    k = Settings.Canvas.EraserShapeType == 0 ? 0.5 : 0.7;
                    break;
                case 1:
                    k = Settings.Canvas.EraserShapeType == 0 ? 0.8 : 0.9;
                    break;
                case 3:
                    k = Settings.Canvas.EraserShapeType == 0 ? 1.25 : 1.2;
                    break;
                case 4:
                    k = Settings.Canvas.EraserShapeType == 0 ? 1.5 : 1.3;
                    break;
            }
            if (Settings.Canvas.EraserShapeType == 0)
            {
                inkCanvas.EraserShape = new EllipseStylusShape(k * 90, k * 90);
            }
            else if (Settings.Canvas.EraserShapeType == 1)
            {
                inkCanvas.EraserShape = new RectangleStylusShape(k * 90 * 0.6, k * 90);
            }
        }

        // 显示指定页
        private void ShowPage(int index)
        {
            if (index < 0 || index >= whiteboardPages.Count) return;
            // 只切换可见性
            for (int i = 0; i < whiteboardPages.Count; i++)
            {
                whiteboardPages[i].Visibility = (i == index) ? Visibility.Visible : Visibility.Collapsed;
            }
            currentCanvas = whiteboardPages[index];
            currentPageIndex = index;
            LogHelper.WriteLogToFile($"[Whiteboard] 已切换到第 {index + 1}/{whiteboardPages.Count} 页", LogHelper.LogType.Info);
        }
        // 新建页面
        private void AddNewPage()
        {
            var newCanvas = new System.Windows.Controls.Canvas();
            whiteboardPages.Add(newCanvas);
            InkCanvasGridForInkReplay.Children.Add(newCanvas);
            ShowPage(whiteboardPages.Count - 1);
            LogHelper.WriteLogToFile($"[Whiteboard] 已新建页面，当前共 {whiteboardPages.Count} 页", LogHelper.LogType.Info);
        }
        // 删除当前页面
        private void DeleteCurrentPage()
        {
            if (whiteboardPages.Count <= 1) return;
            InkCanvasGridForInkReplay.Children.Remove(currentCanvas);
            whiteboardPages.RemoveAt(currentPageIndex);
            if (currentPageIndex >= whiteboardPages.Count)
                currentPageIndex = whiteboardPages.Count - 1;
            ShowPage(currentPageIndex);
            LogHelper.WriteLogToFile($"[Whiteboard] 已删除页面，当前共 {whiteboardPages.Count} 页", LogHelper.LogType.Info);
        }
        // 快速面板退出PPT放映按钮事件
        internal async void ExitPPTSlideShow_MouseUp(object sender, MouseButtonEventArgs e)
        {
            await ExitPPTPresentation();
        }

        private DispatcherTimer autoSaveStrokesTimer;

        public void ApplyNoFocusMode()
        {
            WindowSettingsHelper.ApplyNoFocusMode(this);
        }

        public void ApplyAlwaysOnTop()
        {
            WindowSettingsHelper.ApplyAlwaysOnTop(this);
            _popupManager?.OnTopmostSettingChanged();

            // 通知插件窗口置顶状态变化（以实际应用后的 Topmost 为准）。
            NotifyPluginTopMostChanged(Topmost);
        }

        private void StartTopmostMaintenance()
        {
            WindowSettingsHelper.PauseTopmostMaintenance();
        }

        private void StopTopmostMaintenance()
        {
            WindowSettingsHelper.PauseTopmostMaintenance();
        }

        public void PauseTopmostMaintenance()
        {
            WindowSettingsHelper.PauseTopmostMaintenance();
        }

        public void ResumeTopmostMaintenance()
        {
            WindowSettingsHelper.ResumeTopmostMaintenance(this);
        }



        /// <summary>
        /// 根据窗口置顶设置和当前模式设置窗口的Topmost属性
        /// </summary>
        /// <param name="shouldBeTopmost">当前模式是否需要窗口置顶</param>
        public void SetTopmostBasedOnSettings(bool shouldBeTopmost)
        {
            WindowSettingsHelper.SetTopmostBasedOnSettings(this, shouldBeTopmost);
        }

        private void Window_Activated(object sender, EventArgs e)
        {
            // WindowTopmostManager.Window_Activated 已负责重新强制 Z 序，无需重复调用 ApplyAlwaysOnTop()
            _popupManager?.OnOwnerActivated();
            // 从浮动工具栏/设置窗口回到主窗口：同进程窗口可能把 0x0D 数字化器的 raw input
            // 注册抢走了，重新注册抢回，避免 raw 栈静默后回退 WPF 单指墨迹。
            RequestRawInputReRegister("主窗口激活");
        }

        private void InitializeNotificationAndAutomationForStartup()
        {
            try
            {
                InitializeNotificationProviders();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[MainWindow] 初始化通知提供商时出错: {ex.Message}", LogHelper.LogType.Error);
            }

            try
            {
                AutomationBootstrap.Initialize();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[MainWindow] 初始化自动化系统时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void InitializeRealtimeAndBoardForStartup()
        {
            try
            {
                EnsureRealtimeStylusPipelineBinding();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[MainWindow] RealtimeStylus 管线绑定出错: {ex.Message}", LogHelper.LogType.Error);
            }

            try
            {
                var leftPageListView = FindView("board.pageList.left") as System.Windows.Controls.ListView;
                var rightPageListView = FindView("board.pageList.right") as System.Windows.Controls.ListView;
                if (leftPageListView != null) leftPageListView.ItemsSource = blackBoardSidePageListViewObservableCollection;
                if (rightPageListView != null) rightPageListView.ItemsSource = blackBoardSidePageListViewObservableCollection;
                InitializeBoardToolbar();

                var boardInkFreezeBtn = FindView("board.inkFreeze") as BoardToolbarButton;
                if (boardInkFreezeBtn != null) AttachBoardInkFreezeBtn(boardInkFreezeBtn);

                var leftPreviousBtn = FindView("board.previousPage.left") as BoardToolbarButton;
                var rightPreviousBtn = FindView("board.previousPage.right") as BoardToolbarButton;
                if (leftPreviousBtn != null)
                {
                    leftPreviousBtn.IconGeometryDrawing.Brush =
                        new SolidColorBrush(Color.FromArgb(127, 24, 24, 27));
                    leftPreviousBtn.LabelTextBlockControl.Opacity = 0.5;
                }
                if (rightPreviousBtn != null)
                {
                    rightPreviousBtn.IconGeometryDrawing.Brush =
                        new SolidColorBrush(Color.FromArgb(127, 24, 24, 27));
                    rightPreviousBtn.LabelTextBlockControl.Opacity = 0.5;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[MainWindow] 黑板工具栏初始化出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private async Task RunDeferredStartupPhaseBAsync()
        {
            if (_deferredPhaseBCompleted) return;
            _deferredPhaseBCompleted = true;

            if (!App.IsDefaultStartupMode)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            }
            await Task.Delay(App.IsFastestStartupMode ? 1000 : 600);

            if (App.IsFastestStartupMode)
            {
                try
                {
                    InitializePopupManager();
                    PerformanceMonitorHelper.StartIfEnabled();
                    RealtimeInkPerformanceMonitor.StartIfEnabled();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[MainWindow] 最快启动延迟基础服务初始化出错: {ex.Message}", LogHelper.LogType.Error);
                }
            }

            if (!App.IsDefaultStartupMode)
            {
                InitializeNotificationAndAutomationForStartup();
            }

            // 后移的非首屏初始化
            if (App.IsFastestStartupMode &&
                ShapeRecognitionRouter.ShouldRunShapeRecognition(
                    Settings.InkToShape.IsInkToShapeEnabled,
                    ShapeRecognitionRouter.FromSettingsInt(Settings.InkToShape.ShapeRecognitionEngine)))
            {
                _ = Task.Run(() => InkRecognizeHelper.WarmupShapeRecognition(
                    ShapeRecognitionRouter.FromSettingsInt(Settings.InkToShape.ShapeRecognitionEngine)));
            }

            if (!App.IsDefaultStartupMode)
            {
                InitializeRealtimeAndBoardForStartup();
            }

            try
            {
                AutoBackupManager.Initialize(Settings);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[MainWindow] 初始化自动备份管理器时出错: {ex.Message}", LogHelper.LogType.Error);
            }

            try
            {
                UploadQueueHelper.InitializeAllQueues();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[MainWindow] 初始化上传队列时出错: {ex.Message}", LogHelper.LogType.Error);
            }

            InitializeClipboardMonitoring();
            InitializeFloatingWindowInterceptor();
            InitializeGlobalHotkeyManager();

            _ = TelemetryUploader.UploadTelemetryIfNeededAsync();

            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyAlwaysOnTop();
            }), DispatcherPriority.ApplicationIdle);

            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                LoadInkFadeSettings();
                LoadBrushAutoRestoreSettings();
                InitializeInkFadeManager();
            }), DispatcherPriority.ApplicationIdle);

            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_sliderTouchSupportInitialized) return;
                AddTouchSupportToSliders();
                _sliderTouchSupportInitialized = true;
            }), DispatcherPriority.ApplicationIdle);

            try
            {
                string savePath = Settings.Automation.AutoSavedStrokesLocation;
                bool needFix = false;
                if (string.IsNullOrWhiteSpace(savePath) ||
                    AppPaths.IsLegacyDefaultAutoSavedStrokesLocation(savePath, App.InstallRootPath, App.RootPath) ||
                    !Directory.Exists(savePath))
                {
                    needFix = true;
                }
                else
                {
                    try
                    {
                        string testFile = Path.Combine(savePath, "test.tmp");
                        File.WriteAllText(testFile, "test");
                        File.Delete(testFile);
                    }
                    catch
                    {
                        needFix = true;
                    }
                }

                if (needFix)
                {
                    string newPath = Path.Combine(App.RootPath, "Saves");
                    Settings.Automation.AutoSavedStrokesLocation = newPath;
                    if (!Directory.Exists(newPath))
                        Directory.CreateDirectory(newPath);
                    SaveSettingsToFile();
                    LogHelper.WriteLogToFile($"自动修正保存路径为: {newPath}");
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"检测或修正保存路径时出错: {ex.Message}", LogHelper.LogType.Error);
            }

            InitializePPTManagers();
            if (Settings.PowerPointSettings.PowerPointSupport)
            {
                StartPPTMonitoring();
            }

            try
            {
                _windowOverviewModel ??= new WindowOverviewModel();
                LogHelper.WriteLogToFile("窗口概览模型已初始化", LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"初始化窗口概览模型失败: {ex.Message}", LogHelper.LogType.Error);
            }

            if (Settings.PowerPointSettings.EnablePowerPointEnhancement)
            {
                StartPowerPointProcessMonitoring();
            }

            if (_pendingStartupAutoUpdateCheck &&
                (Settings.Startup?.IsAutoUpdate == true ||
                 AutoUpdateHelper.CurrentBuildUsesPolicyControlledUpdates()))
            {
                _pendingStartupAutoUpdateCheck = false;
                await Task.Delay(8000);
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    LogHelper.WriteLogToFile("AutoUpdate | Running deferred auto-update check at UI idle");
                    _ = Task.Run(() => AutoUpdate());
                }), DispatcherPriority.ApplicationIdle);
            }
        }

        /// <summary>
        /// 窗口失去焦点时的处理
        /// </summary>
        private void Window_Deactivated(object sender, EventArgs e)
        {
            // 500ms 维护计时器会在下一个 tick 重新强制置顶，无需在此重复调用
            ClearActivePenDrawingCursor(restoreSystemCursor: true);

            // 窗口失活时，触点若走 TouchLeave 而非 TouchUp，触摸活动集合会残留，
            // 导致 EndTouchInkInputIfIdle 永远不退出、IsManipulationEnabled 永远不恢复。
            // 调用 AbortAllActiveTouchInputs 兜底。
            //
            // 但 RawInput 栈自己接管画布输入时不能这样清：它的抬起报文由 RawInput 独立送达，
            // 不依赖 WPF 捕获；此时清空 _activeTouchStrokeIds 会让 RawInput 的提交路径
            // 误判为「这一笔不在采集中」而直接丢弃，表现为被其他窗口抢置顶（窗口失活）后，
            // 写完抬笔的墨迹不再提交、凭空消失（要重启才恢复）。
            try
            {
                ResetCanvasGestureInput();
                if (!HasActiveRawInput && !HasActiveCanvasRawMouse())
                    AbortAllActiveTouchInputs();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }



        #region 全局快捷键管理
        /// <summary>
        /// 初始化墨迹渐隐管理器
        /// </summary>
        private void InitializeInkFadeManager()
        {
            try
            {
                // 确保墨迹渐隐管理器已初始化
                if (_inkFadeManager == null)
                {
                    _inkFadeManager = new InkFadeManager(this);
                }

                // 同步设置状态
                _inkFadeManager.IsEnabled = penType == 2 && Settings.Canvas.EnableInkFade;
                _inkFadeManager.UpdateFadeTime(Settings.Canvas.InkFadeTime);

                LogHelper.WriteLogToFile("墨迹渐隐管理器已初始化", LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"初始化墨迹渐隐管理器时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 初始化全局快捷键管理器
        /// </summary>
        private void InitializeGlobalHotkeyManager()
        {
            try
            {
                // 幂等：插件服务（HotkeyService）可能在延迟任务之前按需创建过管理器，
                // 这里只补齐 PPT 翻页钩子，避免重复创建导致热键重复注册。
                _globalHotkeyManager = EnsureGlobalHotkeyManagerCreated();
                if (_globalHotkeyManager == null) return;

                _pptPageKeyHook = new PPTPageKeyHook(
                    Dispatcher,
                    () => BtnPPTSlidesUp_Click(null, null),
                    () => BtnPPTSlidesDown_Click(null, null));
                RefreshPPTPageKeyHook();

                LogHelper.WriteLogToFile("全局快捷键管理器已初始化，启动时默认为鼠标模式并禁用快捷键", LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"初始化全局快捷键管理器时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 确保全局快捷键管理器已创建（幂等）。供插件服务（IHotkeyService）在
        /// 依赖注入注册后按需触发：RegisterPluginServices 在 MainWindow 构造后立即执行，
        /// 早于 RunDeferredStartupPhaseBAsync 里的 InitializeGlobalHotkeyManager，
        /// 若不按需创建，HotkeyService 拿到的 manager 就是 null，插件热键全部静默失败。
        /// </summary>
        internal GlobalHotkeyManager EnsureGlobalHotkeyManagerCreated()
        {
            try
            {
                if (_globalHotkeyManager == null)
                {
                    _globalHotkeyManager = new GlobalHotkeyManager(this);
                    _globalHotkeyManager.RefreshHotkeyRegistrationFromSettings();

                    LogHelper.WriteLogToFile("全局快捷键管理器已按需初始化（插件服务触发）", LogHelper.LogType.Event);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"按需初始化全局快捷键管理器时出错: {ex.Message}", LogHelper.LogType.Error);
            }
            return _globalHotkeyManager;
        }

        /// <summary>
        /// 应用多屏设置到全局热键管理器。
        /// </summary>
        public void ApplyMultiScreenSettings()
        {
            try
            {
                _globalHotkeyManager?.RefreshMultiScreenSettings();
                RefreshFloatingBarScreenFollowState();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"应用多屏设置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        #endregion

        #region 展台/白板分辨率切换

        private void BoothResolutionComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            // 初始化期间（ComboBox 还在填充）不触发同步
            if (_isBoothComboBoxUpdating) return;
            if (BoothResolutionComboBox?.SelectedItem is not Ink_Canvas.Helpers.ResolutionInfo res) return;

            try
            {
                if (_cameraService != null)
                {
                    // 单 ComboBox 直接选中 (W, H, FPS) 组合，用 res.FrameRate 精确找 capability index
                    int capIdx = _cameraService.FindCapabilityIndex(res.Width, res.Height, res.FrameRate);
                    if (capIdx >= 0)
                    {
                        // 特殊模式下 VideoCaptureElement 接管预览，不能用 SelectedResolutionIndex setter
                        // （它会在 _isCapturing=true 时触发 RestartWithNewResolutionAsync，让 _cameraService
                        //  抢占摄像头设备，导致 VideoCaptureElement 无法启动）。
                        // 用 SetSelectedResolutionIndexSilent 只更新索引，不触发重启，
                        // 后续 StartVideoCaptureElementPreviewAsync 会从 SelectedResolutionIndex 读取新值
                        // 并应用到 VideoCaptureElement。
                        if (_isVideoPresenterSpecialMode)
                        {
                            _cameraService.SetSelectedResolutionIndexSilent(capIdx);
                        }
                        else
                        {
                            _cameraService.SelectedResolutionIndex = capIdx;
                        }
                        _boothResolutionWidth = res.Width;
                        _boothResolutionHeight = res.Height;
                    }

                    // 特殊模式下：VideoCaptureElement 也要重新应用新分辨率（重新 BeginInit/EndInit/Play）
                    if (_isVideoPresenterSpecialMode)
                    {
                        int camIdx = FindCurrentCameraIndex();
                        if (camIdx >= 0)
                        {
                            _ = StartVideoCaptureElementPreviewAsync(camIdx);
                        }
                    }

                    // 持久化：保存选中的分辨率 key 到 Settings（格式 "WxH@FPS"），下次启动时自动恢复
                    // 即使切换到不同摄像头，下次切回同款摄像头时也能恢复
                    try
                    {
                        string resKey = $"{res.Width}x{res.Height}@{res.FrameRate}";
                        if (Settings?.Canvas != null && Settings.Canvas.VideoPresenterLastResolutionKey != resKey)
                        {
                            Settings.Canvas.VideoPresenterLastResolutionKey = resKey;
                            SettingsManager.SaveSettingsToFile();
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"保存分辨率 key 到 Settings 失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换 native 分辨率失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>旧的帧率 ComboBox 事件处理器（已废弃）。
        /// XAML 已移除 BoothFramerateComboBox，此方法保留以兼容代码中可能的事件订阅。</summary>
        private void BoothFramerateComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            // 已废弃：单 ComboBox 直接选中 (W, H, FPS) 组合
        }

        /// <summary>在 _cameraService.AvailableCameras 中查找 CurrentCamera 的索引；找不到返回 -1。</summary>
        private int FindCurrentCameraIndex()
        {
            if (_cameraService?.AvailableCameras == null || _cameraService.CurrentCamera == null)
                return -1;
            var cams = _cameraService.AvailableCameras;
            var cur = _cameraService.CurrentCamera;
            for (int i = 0; i < cams.Count; i++)
            {
                if (string.Equals(cams[i].MonikerString, cur.MonikerString, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(cams[i].Name, cur.Name, StringComparison.Ordinal))
                {
                    return i;
                }
            }
            return -1;
        }

        private bool _isBoothComboBoxUpdating;

        #endregion


        private void ToggleSwitchEnableInkToShape_Toggled(object sender, RoutedEventArgs e)
        {
            try
            {
                var toggle = sender as SettingsSwitch;
                if (toggle == null) return;

                if (sender == FloatingBarToggleSwitchEnableInkToShape)
                    BoardToggleSwitchEnableInkToShape.IsOn = FloatingBarToggleSwitchEnableInkToShape.IsOn;
                else
                    FloatingBarToggleSwitchEnableInkToShape.IsOn = BoardToggleSwitchEnableInkToShape.IsOn;

                Settings.InkToShape.IsInkToShapeEnabled = FloatingBarToggleSwitchEnableInkToShape.IsOn;
                SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换墨迹纠正功能时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void ToggleSwitchShowCircleCenter_Toggled(object sender, RoutedEventArgs e)
        {
            try
            {
                var toggle = sender as SettingsSwitch;
                if (toggle == null) return;
                Settings.Canvas.ShowCircleCenter = toggle.IsOn;
                SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换圆心显示时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void ToggleSwitchAutoSelectDrawnShape_Toggled(object sender, RoutedEventArgs e)
        {
            try
            {
                var toggle = sender as SettingsSwitch;
                if (toggle == null) return;
                Settings.Canvas.AutoSelectDrawnShape = toggle.IsOn;
                SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换绘制后自动选中时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void ComboBoxEraserSizeFloatingBar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (!isLoaded) return;
                var comboBox = sender as System.Windows.Controls.ComboBox;
                if (comboBox == null) return;

                Settings.Canvas.EraserSize = comboBox.SelectedIndex;
                SaveSettingsToFile();

                if (comboBox.Name == "ComboBoxEraserSizeFloatingBar" && BoardComboBoxEraserSize != null)
                {
                    BoardComboBoxEraserSize.SelectedIndex = comboBox.SelectedIndex;
                }
                else if (comboBox.Name == "BoardComboBoxEraserSize" && ComboBoxEraserSizeFloatingBar != null)
                {
                    ComboBoxEraserSizeFloatingBar.SelectedIndex = comboBox.SelectedIndex;
                }

                ApplyAdvancedEraserShape();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换橡皮擦大小时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void ToggleSwitchEnablePPTTimeCapsule_Toggled(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!isLoaded) return;
                var toggle = sender as SettingsSwitch;
                Settings.PowerPointSettings.EnablePPTTimeCapsule = toggle != null && toggle.IsOn;
                SaveSettingsToFile();

                // 如果当前在PPT放映模式，需要立即更新时间胶囊和快捷面板的显示状态
                if (IsInPPTPresentationMode)
                {
                    UpdatePPTTimeCapsuleVisibility();
                    UpdatePPTQuickPanelVisibility();
                }

                LogHelper.WriteLogToFile($"PPT时间显示胶囊已{(Settings.PowerPointSettings.EnablePPTTimeCapsule ? "启用" : "禁用")}", LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换PPT时间显示胶囊时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void ComboBoxPPTTimeCapsulePosition_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (!isLoaded) return;
                var comboBox = sender as System.Windows.Controls.ComboBox;
                if (comboBox != null)
                {
                    Settings.PowerPointSettings.PPTTimeCapsulePosition = comboBox.SelectedIndex;
                    SaveSettingsToFile();

                    if (IsInPPTPresentationMode)
                    {
                        UpdatePPTTimeCapsulePosition();
                    }

                    LogHelper.WriteLogToFile($"PPT时间胶囊位置已更改为: {comboBox.SelectedIndex}", LogHelper.LogType.Event);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更改PPT时间胶囊位置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 更新PPT时间胶囊的显示状态
        /// </summary>
        public void UpdatePPTTimeCapsuleVisibility()
        {
            try
            {
                if (PPTTimeCapsuleContainer == null || PPTTimeCapsule == null) return;

                // 外部演示源（插件把自己的文档接入放映模式，如 PDF）不显示时间胶囊：
                // 它没有 PPT 会话，时间胶囊内部依赖 PPTManager 的演示信息，且对 PDF 阅读无意义。
                if (Settings.PowerPointSettings.EnablePPTTimeCapsule &&
                    IsInPPTPresentationMode &&
                    !IsExternalPresentationActive)
                {
                    PPTTimeCapsuleContainer.Visibility = Visibility.Visible;
                    UpdatePPTTimeCapsulePosition();
                    UpdatePPTTimeCapsuleOpacity();
                    UpdatePPTTimeCapsuleScale();
                }
                else
                {
                    PPTTimeCapsuleContainer.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新PPT时间胶囊显示状态时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 更新PPT快捷面板的显示状态
        /// </summary>
        public void UpdatePPTQuickPanelVisibility()
        {
            try
            {
                if (PPTQuickPanelContainer == null || PPTQuickPanel == null) return;

                // 仅在 PPT 模式下且用户开启“PPT 放映时显示快速面板”时显示
                // 外部演示源不显示 PPT 快捷面板，理由同时间胶囊。
                bool inSlideShow = IsInPPTPresentationMode && !IsExternalPresentationActive;
                bool showQuickPanel = Settings.PowerPointSettings.ShowPPTSidebarByDefault;
                if (inSlideShow && showQuickPanel)
                {
                    PPTQuickPanelContainer.Visibility = Visibility.Visible;
                    PPTQuickPanel?.UpdateVisibility(true);
                }
                else
                {
                    PPTQuickPanelContainer.Visibility = Visibility.Collapsed;
                    PPTQuickPanel?.UpdateVisibility(false);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新PPT快捷面板显示状态时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 更新PPT时间胶囊的位置
        /// </summary>
        public void UpdatePPTTimeCapsulePosition()
        {
            try
            {
                if (PPTTimeCapsuleContainer == null) return;

                int position = Settings.PowerPointSettings.PPTTimeCapsulePosition;
                // 0-左上角, 1-右上角, 2-顶部居中
                switch (position)
                {
                    case 0: // 左上角
                        PPTTimeCapsuleContainer.HorizontalAlignment = HorizontalAlignment.Left;
                        PPTTimeCapsuleContainer.VerticalAlignment = VerticalAlignment.Top;
                        PPTTimeCapsuleContainer.Margin = new Thickness(20, 20, 0, 0);
                        PPTTimeCapsuleContainer.RenderTransformOrigin = new Point(0, 0);
                        break;
                    case 1: // 右上角
                        PPTTimeCapsuleContainer.HorizontalAlignment = HorizontalAlignment.Right;
                        PPTTimeCapsuleContainer.VerticalAlignment = VerticalAlignment.Top;
                        PPTTimeCapsuleContainer.Margin = new Thickness(0, 20, 20, 0);
                        PPTTimeCapsuleContainer.RenderTransformOrigin = new Point(1, 0);
                        break;
                    case 2: // 顶部居中
                        PPTTimeCapsuleContainer.HorizontalAlignment = HorizontalAlignment.Center;
                        PPTTimeCapsuleContainer.VerticalAlignment = VerticalAlignment.Top;
                        PPTTimeCapsuleContainer.Margin = new Thickness(0, 20, 0, 0);
                        PPTTimeCapsuleContainer.RenderTransformOrigin = new Point(0.5, 0);
                        break;
                }

                // 应用拖拽偏移
                if (PPTTimeCapsule != null)
                {
                    PPTTimeCapsule.ApplyDragOffset(
                        Settings.PowerPointSettings.PPTTimeCapsuleOffsetX,
                        Settings.PowerPointSettings.PPTTimeCapsuleOffsetY);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新PPT时间胶囊位置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 更新PPT时间胶囊的透明度
        /// </summary>
        public void UpdatePPTTimeCapsuleOpacity()
        {
            try
            {
                if (PPTTimeCapsuleContainer == null) return;
                PPTTimeCapsuleContainer.Opacity = Settings.PowerPointSettings.PPTTimeCapsuleOpacity;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新PPT时间胶囊透明度时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 更新PPT时间胶囊的大小
        /// </summary>
        public void UpdatePPTTimeCapsuleScale()
        {
            try
            {
                if (PPTTimeCapsuleScaleTransform == null) return;
                double scale = Settings.PowerPointSettings.PPTTimeCapsuleScale;
                PPTTimeCapsuleScaleTransform.ScaleX = scale;
                PPTTimeCapsuleScaleTransform.ScaleY = scale;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新PPT时间胶囊大小时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 保存PPT时间胶囊拖拽偏移量
        /// </summary>
        public void SavePPTTimeCapsuleOffset(double offsetX, double offsetY)
        {
            try
            {
                Settings.PowerPointSettings.PPTTimeCapsuleOffsetX = offsetX;
                Settings.PowerPointSettings.PPTTimeCapsuleOffsetY = offsetY;
                SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存PPT时间胶囊位置偏移时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 重置PPT时间胶囊拖拽偏移量
        /// </summary>
        public void ResetPPTTimeCapsuleOffset()
        {
            try
            {
                Settings.PowerPointSettings.PPTTimeCapsuleOffsetX = 0;
                Settings.PowerPointSettings.PPTTimeCapsuleOffsetY = 0;
                PPTTimeCapsule?.ResetDragOffset();
                SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"重置PPT时间胶囊位置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }


        /// <summary>
        /// 处理命令行参数中的文件路径
        /// </summary>
        private void HandleCommandLineFileOpen()
        {
            try
            {
                // 检查启动参数中是否有墨迹文件
                string strokeFile = FileAssociationManager.GetIcstkFileFromArgs(App.StartArgs);

                if (!string.IsNullOrEmpty(strokeFile))
                {
                    LogHelper.WriteLogToFile($"检测到命令行参数中的墨迹文件: {strokeFile}", LogHelper.LogType.Event);

                    // 延迟执行，确保UI已完全加载
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            // 打开文件
                            OpenStrokeFileFromShell(strokeFile);
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"打开命令行参数中的文件失败: {ex.Message}", LogHelper.LogType.Error);
                            ShowNotification(Properties.MainWindowStrings.Main_StrokesFileOpenFailed);
                        }
                    }), DispatcherPriority.Loaded);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理命令行文件打开时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 集中管理工具模式切换和快捷键状态更新
        /// 避免在每个工具按钮点击时重复刷新快捷键状态
        /// </summary>
        /// <param name="newMode">新的编辑模式</param>
        /// <param name="additionalActions">可选的额外操作委托</param>
        internal bool SetCurrentToolMode(InkCanvasEditingMode newMode, Action additionalActions = null)
        {
            TraceToolbarMode("SetCurrentToolMode(" + newMode + ") begin");
            if (IsModeTransitionToolMutationBlocked)
            {
                TraceToolbarMode("SetCurrentToolMode(" + newMode + ") blocked by mode transition");
                return false;
            }
            try
            {
                if (newMode == InkCanvasEditingMode.Select && TryEnterPresentationElementSelection())
                    return true;
                LeavePresentationElementSelection();

                if (newMode == InkCanvasEditingMode.EraseByPoint)
                    isUsingStrokesEraser = false;
                else if (newMode == InkCanvasEditingMode.EraseByStroke)
                    isUsingStrokesEraser = true;

                if (IsCurrentPageFrozen && IsFreezeMutatingMode(newMode))
                {
                    TryBlockFrozenPageMutation("切换到编辑工具");
                    return false;
                }

                // 如果切换到非橡皮擦模式，禁用橡皮擦覆盖层并重置橡皮擦状态
                if (newMode != InkCanvasEditingMode.EraseByPoint && newMode != InkCanvasEditingMode.EraseByStroke)
                {
                    DisableEraserOverlay();
                }

                // 如果切换到非选择模式，清除所有选择状态并隐藏选择框
                if (newMode != InkCanvasEditingMode.Select)
                {
                    ClearAllSelection();
                }

                // 显式工具切换后清空 RawInput 临时保存的 EditingMode 快照，
                // 避免后续抬手恢复把新的工具模式覆盖回旧状态。
                _rawSavedEditingModeValid = false;

                // 执行模式切换
                inkCanvas.EditingMode = IsExternalAnnotationActive ? InkCanvasEditingMode.None : newMode;
                if (newMode == InkCanvasEditingMode.Ink && RawBoothWpfInkMustStayNone)
                {
                    // 展台笔工具由 raw 接管：WPF 侧保持 None，避免 DynamicRenderer
                    // 在触摸线程先起湿墨后与 raw 自绘争用 InkPresenter（跨线程异常会退出进程）。
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                }
                if (_isVideoPresenterSpecialMode)
                {
                    // 用户主动切换工具，清除临时保存的触摸模式，防止后续抬手误覆盖用户的主动选择
                    _boothTouchSavedInkEditingMode = null;
                }
                // 显式工具切换后由当前工具接管 Manipulation；旧的触摸书写快照
                // 不能在后续抬手时把状态又恢复回来（尤其是展台套索切到 Select 后）。
                _hasStoredInkCanvasManipulationStateForTouchInk = false;
                if (newMode == InkCanvasEditingMode.Select)
                {
                    // 单指套索必须由 InkCanvas 原生选择状态机接管；开启 Manipulation 会
                    // 先把触点提升为手势，导致套索既不画路径也选不中墨迹。
                    // 展台双指手势会在第二指落下时再显式打开 Manipulation。
                    inkCanvas.IsManipulationEnabled = false;
                }
                else if (newMode == InkCanvasEditingMode.Ink || _isVideoPresenterSpecialMode)
                {
                    inkCanvas.IsManipulationEnabled = true;
                }
                SyncWinRTInkPipelineWithLogicalTool();
                UpdateRectangleSelectionInputLayerState();

                // 根据模式确定是否为鼠标模式（无工具模式）
                bool isMouseMode = newMode == InkCanvasEditingMode.None;

                // 更新快捷键状态
                if (_globalHotkeyManager != null)
                {
                    _globalHotkeyManager.UpdateHotkeyStateForToolMode(isMouseMode);
                }

                // 在PPT放映模式下，工具模式切换时需要更新工具栏组件的显示状态
                if (IsInPPTPresentationMode)
                {
                    UpdateToolbarComponentVisibility();
                }

                // 执行额外的操作（如果有）
                additionalActions?.Invoke();
                if (IsExternalAnnotationActive)
                {
                    UpdateCurrentToolMode(newMode == InkCanvasEditingMode.Ink ? "pen" :
                        newMode == InkCanvasEditingMode.Select ? "select" :
                        newMode == InkCanvasEditingMode.EraseByPoint ? "eraser" :
                        newMode == InkCanvasEditingMode.EraseByStroke ? "eraserByStrokes" : "cursor");
                    SyncPresentationAnnotation();
                }
                return true;

            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"设置工具模式时出错: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        #region 滑块触摸支持

        /// <summary>
        /// 为所有滑块控件添加触摸和手写笔事件支持
        /// <summary>
        /// 为窗口中预定义的一组滑块控件注册触摸交互支持并记录操作结果。
        /// </summary>
        /// <remarks>
        /// 如果在添加触摸支持过程中发生错误，会捕获异常并将错误信息记录到日志中。
        /// </remarks>
        private void AddTouchSupportToSliders()
        {
            try
            {
                // 获取所有滑块控件并添加触摸支持
                var sliders = new List<Slider>
                {
                    BoardPenWidthSlider,
                    BoardPenAlphaSlider,
                    PenWidthSlider,
                    PenAlphaSlider
                };

                foreach (var slider in sliders)
                {
                    if (slider != null)
                    {
                        Helpers.SliderTouchHelper.AddTouchSupport(slider);
                    }
                }

                LogHelper.WriteLogToFile("已为所有滑块控件添加触摸支持", LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"添加滑块触摸支持时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        #endregion

        #region 模式切换相关



        /// <summary>
        /// 检查是否应该显示主窗口（基于PPT模式和PPT放映状态）
        /// </summary>
        internal void CheckMainWindowVisibility()
        {
            try
            {
                if (!IsLoaded)
                    return;

                if (Settings.ModeSettings.IsPPTOnlyMode)
                {
                    if (TrayTemporaryShowUntilUtc.HasValue && DateTime.UtcNow < TrayTemporaryShowUntilUtc.Value)
                    {
                        if (!IsVisible)
                            Show();
                        return;
                    }

                    // 仅PPT模式：以 COM/UI 状态为主，Win32 检测全屏放映窗口（screenClass）作兜底，避免 COM 异常时无法唤出
                    bool comUiSlideShow = IsInPPTPresentationMode;
                    bool win32SlideShow = IsPowerPointSlideshowSurfacePresentWin32();
                    bool isInSlideShow = comUiSlideShow || win32SlideShow;
                    if (isInSlideShow && !IsVisible)
                    {
                        Show();
                        LogHelper.WriteLogToFile("PPT放映开始，显示主窗口（仅PPT模式）", LogHelper.LogType.Trace);
                    }
                    else if (!isInSlideShow && IsVisible)
                    {
                        Hide();
                    }
                }
                else
                {
                    // 正常模式下，确保主窗口可见
                    if (!IsVisible)
                    {
                        Show();
                    }
                }
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Close") || ex.Message.Contains(NotificationStrings.AnimationOff) || ex.Message.Contains("Show") || ex.Message.Contains("Visibility"))
            {
                // 窗口已关闭，忽略此异常
                LogHelper.WriteLogToFile($"检查主窗口可见性时发现窗口已关闭，忽略异常。", LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"检查主窗口可见性时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 切换到白板模式（用于--board参数和IPC命令）
        /// 调用浮动栏上的白板功能
        /// </summary>
        public void SwitchToBoardMode()
        {
            try
            {
                LogHelper.WriteLogToFile("开始切换到白板模式", LogHelper.LogType.Event);

                // 调用浮动栏上的白板功能
                ImageBlackboard_MouseUp(null, null);

                LogHelper.WriteLogToFile("已成功切换到白板模式", LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"切换到白板模式时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        #endregion

        #region Theme Toggle

        // ComboBoxTheme_SelectionChanged and ComboBoxLanguage_SelectionChanged migrated to AppearancePage


        /// <summary>
        /// 应用指定主题
        /// </summary>
        /// <param name="themeIndex">主题索引：0-浅色，1-深色，2-跟随系统</param>
        internal void ApplyTheme(int themeIndex)
        {
            try
            {
                // 手动切换主题时基线失效，运行时系统深浅色切换需要重新建立
                _lastFollowedSystemThemeLight = null;

                switch (themeIndex)
                {
                    case 0: // 浅色主题
                        ThemeManager.Current.ApplicationTheme = ApplicationTheme.Light;
                        SetTheme("Light", true);
                        // 浅色主题下设置浮动栏为完全不透明
                        ViewboxFloatingBar.Opacity = 1.0;
                        break;
                    case 1: // 深色主题
                        ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;
                        SetTheme("Dark", true);
                        // 深色主题下设置浮动栏为完全不透明
                        ViewboxFloatingBar.Opacity = 1.0;
                        break;
                    case 2: // 跟随系统
                        if (ThemeHelper.IsSystemThemeLight())
                        {
                            ThemeManager.Current.ApplicationTheme = ApplicationTheme.Light;
                            SetTheme("Light", true);
                            ViewboxFloatingBar.Opacity = 1.0;
                        }
                        else
                        {
                            ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;
                            SetTheme("Dark", true);
                            ViewboxFloatingBar.Opacity = 1.0;
                        }
                        break;
                }

                // 强制刷新通知框的颜色资源
                RefreshNotificationColors();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"应用主题时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 刷新通知框的颜色资源
        /// </summary>
        private void RefreshNotificationColors()
        {
            try
            {
                // 强制刷新通知框的背景和前景色
                var border = NotificationInfoBar
                             ?? GridNotifications.Children.OfType<Border>().FirstOrDefault();
                if (border != null)
                {
                    border.SetResourceReference(Border.BackgroundProperty, "SecondaryRegionBrush");
                    border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                }

                TextBlockNotice.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"刷新通知框颜色时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        #endregion

        #region UIA置顶功能

        /// <summary>
        /// 应用UIA置顶功能
        /// </summary>
        public void ApplyUIAccessTopMost()
        {
            WindowSettingsHelper.ApplyUIAccessTopMost(this);
        }

        internal void OpenQuickDrawFromHotkey()
        {
            try
            {
                if (Settings?.RandSettings?.EnableQuickDraw != true)
                    return;

                if (Settings.RandSettings.QuickDrawExternalCaller &&
                    QuickDrawWindow.TryLaunchExternalCaller())
                    return;

                var quickDrawWindow = new QuickDrawWindow();
                quickDrawWindow.Owner = this;
                quickDrawWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"打开快抽窗口失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 显示快抽悬浮按钮
        /// </summary>
        public void ShowQuickDrawFloatingButton()
        {
            try
            {
                var quickDrawButton = QuickDrawFloatingButton;
                if (quickDrawButton == null) return;

                // 检查设置是否启用快抽功能
                if (Settings?.RandSettings?.EnableQuickDraw == true)
                {
                    SyncQuickDrawHostBounds();
                    quickDrawButton.Visibility = Visibility.Visible;
                }
                else
                {
                    quickDrawButton.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"显示快抽悬浮按钮失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }


        #endregion
    }
}
