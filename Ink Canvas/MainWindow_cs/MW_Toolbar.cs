using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Helpers.Motion;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace Ink_Canvas
{
    public partial class MainWindow
    {
        internal ToolbarImageButton SymbolIconDelete { get; private set; }
        internal ToolbarImageButton Eraser_Icon { get; private set; }
        internal ToolbarImageButton EraserByStrokes_Icon { get; private set; }
        internal ToolbarImageButton SymbolIconSelect { get; private set; }
        internal ToolbarImageButton Roaming_Icon { get; private set; }
        internal ToolbarImageButton ShapeDrawFloatingBarBtn { get; private set; }
        internal ToolbarImageButton SymbolIconUndo { get; private set; }
        internal ToolbarImageButton SymbolIconRedo { get; private set; }
        internal ToolbarImageButton CursorWithDelFloatingBarBtn { get; private set; }
        internal ToolbarImageButton WhiteboardFloatingBarBtn { get; private set; }
        internal ToolbarImageButton ToolsFloatingBarBtn { get; private set; }
        internal ToolbarImageButton Fold_Icon { get; private set; }
        internal ToolbarImageButton Freeze_Icon { get; private set; }
        internal ToolbarImageButton Gesture_Icon { get; private set; }
        internal ToolbarImageButton Exit_Icon { get; private set; }
        private readonly Dictionary<int, ToolbarImageButton> _penToolbarButtons = new Dictionary<int, ToolbarImageButton>();

        internal Panel FloatingBarRootPanel => StackPanelFloatingBarRoot;

        internal double FloatingBarSelectionBGLeft => _currentToolMode == "cursor" ? 0 : 28;
        internal bool FloatingBarSelectionBGIsHidden
        {
            get
            {
                var selectionBG = _selectionTrackedButton?.SelectionBackgroundElement;
                return selectionBG == null || selectionBG.Visibility != Visibility.Visible;
            }
        }
        internal bool IsShapeBorderAutoHideEnabled { get; set; } = true;

        internal GeometryButton ImageDrawLine => ShapeDrawPopupContent?.DrawLineBtn;
        internal GeometryButton ImageDrawDashedLine => ShapeDrawPopupContent?.DrawDashedLineBtn;
        internal GeometryButton ImageDrawDotLine => ShapeDrawPopupContent?.DrawDotLineBtn;
        internal GeometryButton ImageDrawArrow => ShapeDrawPopupContent?.DrawArrowBtn;
        internal GeometryButton ImageDrawParallelLine => ShapeDrawPopupContent?.DrawParallelLineBtn;
        internal GeometryButton ImageDrawRectangleCenter => ShapeDrawPopupContent?.DrawRectangleCenterBtn;
        internal GeometryButton ImageDrawCircle => ShapeDrawPopupContent?.DrawCircleBtn;
        internal GeometryButton ImageDrawDashedCircle => ShapeDrawPopupContent?.DrawDashedCircleBtn;
        internal GeometryButton ImageDrawEllipseCenter => ShapeDrawPopupContent?.DrawEllipseCenterBtn;
        internal GeometryButton ImageDrawEllipseCenterWithFocalPoint => ShapeDrawPopupContent?.DrawEllipseCenterWithFocalPointBtn;
        internal GeometryButton ImageDrawCuboid => ShapeDrawPopupContent?.DrawCuboidBtn;
        internal GeometryButton ImageDrawRectangle => ShapeDrawPopupContent?.DrawRectangleBtn;
        internal GeometryButton ImageDrawCylinder => ShapeDrawPopupContent?.DrawCylinderBtn;
        internal GeometryButton ImageDrawCone => ShapeDrawPopupContent?.DrawConeBtn;
        internal GeometryButton ImageDrawCoordinate1 => ShapeDrawPopupContent?.DrawCoordinate1Btn;
        internal GeometryButton ImageDrawCoordinate2 => ShapeDrawPopupContent?.DrawCoordinate2Btn;
        internal GeometryButton ImageDrawCoordinate3 => ShapeDrawPopupContent?.DrawCoordinate3Btn;
        internal GeometryButton ImageDrawCoordinate4 => ShapeDrawPopupContent?.DrawCoordinate4Btn;
        internal GeometryButton ImageDrawCoordinate5 => ShapeDrawPopupContent?.DrawCoordinate5Btn;
        internal GeometryButton ImageDrawHyperbola => ShapeDrawPopupContent?.DrawHyperbolaBtn;
        internal GeometryButton ImageDrawHyperbolaWithFocalPoint => ShapeDrawPopupContent?.DrawHyperbolaWithFocalPointBtn;
        internal GeometryButton ImageDrawParabola1 => ShapeDrawPopupContent?.DrawParabola1Btn;
        internal GeometryButton ImageDrawParabolaWithFocalPoint => ShapeDrawPopupContent?.DrawParabolaWithFocalPointBtn;
        internal GeometryButton ImageDrawParabola2 => ShapeDrawPopupContent?.DrawParabola2Btn;

        internal GeometryButton BoardImageDrawLine => BoardShapeDrawPopupContent?.DrawLineBtn;
        internal GeometryButton BoardImageDrawDashedLine => BoardShapeDrawPopupContent?.DrawDashedLineBtn;
        internal GeometryButton BoardImageDrawDotLine => BoardShapeDrawPopupContent?.DrawDotLineBtn;
        internal GeometryButton BoardImageDrawArrow => BoardShapeDrawPopupContent?.DrawArrowBtn;
        internal GeometryButton BoardImageDrawParallelLine => BoardShapeDrawPopupContent?.DrawParallelLineBtn;
        internal GeometryButton BoardImageDrawRectangleCenter => BoardShapeDrawPopupContent?.DrawRectangleCenterBtn;
        internal GeometryButton BoardImageDrawCircle => BoardShapeDrawPopupContent?.DrawCircleBtn;
        internal GeometryButton BoardImageDrawDashedCircle => BoardShapeDrawPopupContent?.DrawDashedCircleBtn;
        internal GeometryButton BoardImageDrawEllipseCenter => BoardShapeDrawPopupContent?.DrawEllipseCenterBtn;
        internal GeometryButton BoardImageDrawEllipseCenterWithFocalPoint => BoardShapeDrawPopupContent?.DrawEllipseCenterWithFocalPointBtn;
        internal GeometryButton BoardImageDrawCuboid => BoardShapeDrawPopupContent?.DrawCuboidBtn;
        internal GeometryButton BoardImageDrawRectangle => BoardShapeDrawPopupContent?.DrawRectangleBtn;
        internal GeometryButton BoardImageDrawCylinder => BoardShapeDrawPopupContent?.DrawCylinderBtn;
        internal GeometryButton BoardImageDrawCone => BoardShapeDrawPopupContent?.DrawConeBtn;
        internal GeometryButton BoardImageDrawCoordinate1 => BoardShapeDrawPopupContent?.DrawCoordinate1Btn;
        internal GeometryButton BoardImageDrawCoordinate2 => BoardShapeDrawPopupContent?.DrawCoordinate2Btn;
        internal GeometryButton BoardImageDrawCoordinate3 => BoardShapeDrawPopupContent?.DrawCoordinate3Btn;
        internal GeometryButton BoardImageDrawCoordinate4 => BoardShapeDrawPopupContent?.DrawCoordinate4Btn;
        internal GeometryButton BoardImageDrawCoordinate5 => BoardShapeDrawPopupContent?.DrawCoordinate5Btn;
        internal GeometryButton BoardImageDrawHyperbola => BoardShapeDrawPopupContent?.DrawHyperbolaBtn;
        internal GeometryButton BoardImageDrawHyperbolaWithFocalPoint => BoardShapeDrawPopupContent?.DrawHyperbolaWithFocalPointBtn;
        internal GeometryButton BoardImageDrawParabola1 => BoardShapeDrawPopupContent?.DrawParabola1Btn;
        internal GeometryButton BoardImageDrawParabolaWithFocalPoint => BoardShapeDrawPopupContent?.DrawParabolaWithFocalPointBtn;
        internal GeometryButton BoardImageDrawParabola2 => BoardShapeDrawPopupContent?.DrawParabola2Btn;

        internal void AttachCursorIconView(ToolbarImageButton btn) => Cursor_Icon = btn;
        internal void AttachPenIconView(ToolbarImageButton btn)
        {
            if (btn == null) return;
            var variant = ToolGroupViewProperties.TryGetPenVariant(btn) ?? 0;
            _penToolbarButtons[variant] = btn;
            Pen_Icon = GetPenToolbarButton(penType) ?? Pen_Icon ?? btn;
            if (PenPalette != null)
                PenPalette.PlacementTarget = Pen_Icon;
        }
        internal ToolbarImageButton GetPenToolbarButton(int variant)
        {
            if (_penToolbarButtons.TryGetValue(variant, out var button)) return button;
            if (_penToolbarButtons.TryGetValue(0, out var controller)
                && ToolGroupViewProperties.TryGetPenVariant(controller) == null)
            {
                return controller;
            }
            return null;
        }
        internal string GetPenIconType(int variant) => variant switch
        {
            1 => "highlight",
            2 => "laserPen",
            _ => "pen"
        };
        internal string GetPenIconName(int variant) => variant switch
        {
            1 => "highlight",
            2 => "laser-pen",
            _ => "pen"
        };
        private void UpdateActivePenIconReference()
        {
            var active = GetPenToolbarButton(penType);
            if (active == null) return;
            Pen_Icon = active;
            if (PenPalette != null)
                PenPalette.PlacementTarget = active;
        }
        private void ResetPenAndEraserToolbarRegistrations()
        {
            _penToolbarButtons.Clear();
            Pen_Icon = null;
            Eraser_Icon = null;
            EraserByStrokes_Icon = null;
        }
        internal void AttachSymbolIconDelete(ToolbarImageButton btn) => SymbolIconDelete = btn;
        internal void AttachEraserIcon(ToolbarImageButton btn)
        {
            Eraser_Icon = btn;
            if (EraserSizePanel != null)
                EraserSizePanel.PlacementTarget = btn;
        }
        internal void AttachEraserByStrokesIcon(ToolbarImageButton btn)
        {
            EraserByStrokes_Icon = btn;
            if (EraserSizePanel != null
                && (Eraser_Icon == null || ToolGroupViewProperties.GetTemporaryWhenActive(Eraser_Icon)))
            {
                EraserSizePanel.PlacementTarget = btn;
            }
        }
        internal ToolbarImageButton GetEraserToolbarButton(int variant)
        {
            if (Eraser_Icon != null && ToolGroupViewProperties.GetIntegratedEraser(Eraser_Icon))
                return Eraser_Icon;
            if (variant == 1 && EraserByStrokes_Icon != null)
                return EraserByStrokes_Icon;
            if (variant == 0 && Eraser_Icon != null)
                return Eraser_Icon;
            return Eraser_Icon ?? EraserByStrokes_Icon;
        }
        internal void AttachSymbolIconSelect(ToolbarImageButton btn)
        {
            SymbolIconSelect = btn;
            SetSelectionOptionsPopupPlacementTarget(btn);
        }
        internal void AttachRoamingIconView(ToolbarImageButton btn)
        {
            Roaming_Icon = btn;
            SetBoardRoamingPopupPlacementTarget(btn);
        }
        internal void AttachShapeDrawBtn(ToolbarImageButton btn)
        {
            ShapeDrawFloatingBarBtn = btn;
            BorderDrawShape.PlacementTarget = btn;
        }
        internal void AttachSymbolIconUndo(ToolbarImageButton btn)
        {
            SymbolIconUndo = btn;
            AttachUndoLongPressHandlers(btn);
        }
        internal void AttachSymbolIconRedo(ToolbarImageButton btn) => SymbolIconRedo = btn;
        internal void AttachCursorWithDelBtn(ToolbarImageButton btn) => CursorWithDelFloatingBarBtn = btn;
        internal void AttachWhiteboardBtn(ToolbarImageButton btn) => WhiteboardFloatingBarBtn = btn;
        internal void AttachToolsBtn(ToolbarImageButton btn)
        {
            ToolsFloatingBarBtn = btn;
            BorderTools.PlacementTarget = btn;
        }
        internal void AttachFoldIcon(ToolbarImageButton btn) => Fold_Icon = btn;
        internal void AttachGestureBtn(ToolbarImageButton btn) { Gesture_Icon = btn; TwoFingerGestureBorder.PlacementTarget = btn; }
        internal void AttachExitBtn(ToolbarImageButton btn) => Exit_Icon = btn;

        internal void SetBoardRoamingPopupPlacementTarget(FrameworkElement target)
        {
            if (BoardRoamingPopup != null && target != null)
                BoardRoamingPopup.PlacementTarget = target;
        }

        internal void SetSelectionOptionsPopupPlacementTarget(FrameworkElement target)
        {
            if (SelectionOptionsPopup != null && target != null)
                SelectionOptionsPopup.PlacementTarget = target;
        }

        /// <summary>
        /// All toolbar menus use the same placement policy. The policy resolves the
        /// current PlacementTarget at open time, so shared popups (roaming / booth)
        /// follow whichever toolbar button actually opened them.
        /// </summary>
        private void ConfigureToolbarPopupPlacements()
        {
            foreach (var popup in EnumerateSubPanelPopups())
                ToolbarPopupPlacementHelper.Configure(popup);

            ToolbarPopupPlacementHelper.Configure(WhiteboardModeSelectionPopup);
        }

        #region PenPalette property mappings
        internal Ink_Canvas.Controls.SettingsSwitch ToggleSwitchPenStyle => PenPalettePopupContent?.PenStyleToggle ?? BoardPenPalettePopupContent?.PenStyleToggle;
        internal Ink_Canvas.Controls.SettingsSwitch BoardToggleSwitchPenStyle => BoardPenPalettePopupContent?.PenStyleToggle;
        internal Ink_Canvas.Controls.SettingsSwitch ToggleSwitchEnableNibMode => PenPalettePopupContent?.NibModeToggle;
        internal Ink_Canvas.Controls.SettingsSwitch BoardToggleSwitchEnableNibMode => BoardPenPalettePopupContent?.NibModeToggle;
        internal Ink_Canvas.Controls.SettingsSwitch FloatingBarToggleSwitchEnableInkToShape => PenPalettePopupContent?.InkToShapeToggle;
        internal Ink_Canvas.Controls.SettingsSwitch BoardToggleSwitchEnableInkToShape => BoardPenPalettePopupContent?.InkToShapeToggle;
        internal Slider PenWidthSlider => PenPalettePopupContent?.PenWidthSlider;
        internal Slider BoardPenWidthSlider => BoardPenPalettePopupContent?.PenWidthSlider;
        internal Slider PenAlphaSlider => PenPalettePopupContent?.PenAlphaSlider;
        internal Slider BoardPenAlphaSlider => BoardPenPalettePopupContent?.PenAlphaSlider;
        internal Slider LaserPenFadeTimeSlider => PenPalettePopupContent?.LaserPenFadeTimeSlider ?? BoardPenPalettePopupContent?.LaserPenFadeTimeSlider;
        internal Slider BoardLaserPenFadeTimeSlider => BoardPenPalettePopupContent?.LaserPenFadeTimeSlider;
        internal Slider LaserPenFadeSpeedSlider => PenPalettePopupContent?.LaserPenFadeSpeedSlider ?? BoardPenPalettePopupContent?.LaserPenFadeSpeedSlider;
        internal Slider BoardLaserPenFadeSpeedSlider => BoardPenPalettePopupContent?.LaserPenFadeSpeedSlider;
        internal TextBlock PenWidthText => PenPalettePopupContent?.PenWidthText ?? BoardPenPalettePopupContent?.PenWidthText;
        internal TextBlock BoardPenWidthText => BoardPenPalettePopupContent?.PenWidthText;
        internal TextBlock PenAlphaText => PenPalettePopupContent?.PenAlphaText ?? BoardPenPalettePopupContent?.PenAlphaText;
        internal TextBlock BoardPenAlphaText => BoardPenPalettePopupContent?.PenAlphaText;
        internal TextBlock LaserPenFadeTimeText => PenPalettePopupContent?.LaserPenFadeTimeText ?? BoardPenPalettePopupContent?.LaserPenFadeTimeText;
        internal TextBlock BoardLaserPenFadeTimeText => BoardPenPalettePopupContent?.LaserPenFadeTimeText;
        internal TextBlock LaserPenFadeSpeedText => PenPalettePopupContent?.LaserPenFadeSpeedText ?? BoardPenPalettePopupContent?.LaserPenFadeSpeedText;
        internal TextBlock BoardLaserPenFadeSpeedText => BoardPenPalettePopupContent?.LaserPenFadeSpeedText;
        internal Ink_Canvas.Controls.SettingsSwitch HighlighterOverlapToggle => PenPalettePopupContent?.HighlighterOverlapToggle;
        internal Ink_Canvas.Controls.SettingsSwitch BoardHighlighterOverlapToggle => BoardPenPalettePopupContent?.HighlighterOverlapToggle;

        internal PopupTabTitleBar PenTabTitleBar => PenPalettePopupContent?.TabBar ?? BoardPenPalettePopupContent?.TabBar;
        internal PopupTabTitleBar BoardPenTabTitleBar => BoardPenPalettePopupContent?.TabBar;
        internal int PenSelectedTabIndex
        {
            get => PenPalettePopupContent?.SelectedTabIndex ?? BoardPenPalettePopupContent?.SelectedTabIndex ?? 0;
            set
            {
                if (PenPalettePopupContent != null) PenPalettePopupContent.SelectedTabIndex = value;
                if (BoardPenPalettePopupContent != null) BoardPenPalettePopupContent.SelectedTabIndex = value;
            }
        }
        internal int BoardPenSelectedTabIndex
        {
            get => BoardPenPalettePopupContent?.SelectedTabIndex ?? 0;
            set { if (BoardPenPalettePopupContent != null) BoardPenPalettePopupContent.SelectedTabIndex = value; }
        }

        internal FrameworkElement CommonPropsPanel => PenPalettePopupContent?.CommonPropsPanel ?? BoardPenPalettePopupContent?.CommonPropsPanel;
        internal FrameworkElement LaserPenFadePanel => PenPalettePopupContent?.LaserPenFadePanel ?? BoardPenPalettePopupContent?.LaserPenFadePanel;
        internal FrameworkElement LaserPenFadeSpeedPanel => PenPalettePopupContent?.LaserPenFadeSpeedPanel ?? BoardPenPalettePopupContent?.LaserPenFadeSpeedPanel;
        internal FrameworkElement InkToShapePanel => PenPalettePopupContent?.InkToShapePanel ?? BoardPenPalettePopupContent?.InkToShapePanel;
        internal FrameworkElement HighlighterOverlapPanel => PenPalettePopupContent?.HighlighterOverlapPanel ?? BoardPenPalettePopupContent?.HighlighterOverlapPanel;
        internal FrameworkElement DefaultPenColorsPanel => PenPalettePopupContent?.DefaultPenColorsPanel ?? BoardPenPalettePopupContent?.DefaultPenColorsPanel;
        internal FrameworkElement HighlighterPenColorsPanel => PenPalettePopupContent?.HighlighterPenColorsPanel ?? BoardPenPalettePopupContent?.HighlighterPenColorsPanel;
        internal FrameworkElement LaserPenColorsPanel => PenPalettePopupContent?.LaserPenColorsPanel ?? BoardPenPalettePopupContent?.LaserPenColorsPanel;

        internal FrameworkElement BoardCommonPropsPanel => BoardPenPalettePopupContent?.CommonPropsPanel;
        internal FrameworkElement BoardLaserPenFadePanel => BoardPenPalettePopupContent?.LaserPenFadePanel;
        internal FrameworkElement BoardLaserPenFadeSpeedPanel => BoardPenPalettePopupContent?.LaserPenFadeSpeedPanel;
        internal FrameworkElement BoardInkToShapePanel => BoardPenPalettePopupContent?.InkToShapePanel;
        internal FrameworkElement BoardHighlighterOverlapPanel => BoardPenPalettePopupContent?.HighlighterOverlapPanel;
        internal FrameworkElement BoardDefaultPenColorsPanel => BoardPenPalettePopupContent?.DefaultPenColorsPanel;
        internal FrameworkElement BoardHighlighterPenColorsPanel => BoardPenPalettePopupContent?.HighlighterPenColorsPanel;
        internal FrameworkElement BoardLaserPenColorsPanel => BoardPenPalettePopupContent?.LaserPenColorsPanel;



        internal PenColorButton BorderPenColorBlack => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorBlack;
        internal PenColorButton BorderPenColorWhite => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorWhite;
        internal PenColorButton BorderPenColorRed => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorRed;
        internal PenColorButton BorderPenColorYellow => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorYellow;
        internal PenColorButton BorderPenColorGreen => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorGreen;
        internal PenColorButton BorderPenColorBlue => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorBlue;
        internal PenColorButton BorderPenColorPink => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorPink;
        internal PenColorButton BorderPenColorTeal => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorTeal;
        internal PenColorButton BorderPenColorOrange => (PenPalettePopupContent ?? BoardPenPalettePopupContent)?.DefaultPenColorOrange;

        internal PenColorButton BoardBorderPenColorBlack => BoardPenPalettePopupContent?.DefaultPenColorBlack;
        internal PenColorButton BoardBorderPenColorWhite => BoardPenPalettePopupContent?.DefaultPenColorWhite;
        internal PenColorButton BoardBorderPenColorRed => BoardPenPalettePopupContent?.DefaultPenColorRed;
        internal PenColorButton BoardBorderPenColorYellow => BoardPenPalettePopupContent?.DefaultPenColorYellow;
        internal PenColorButton BoardBorderPenColorGreen => BoardPenPalettePopupContent?.DefaultPenColorGreen;
        internal PenColorButton BoardBorderPenColorBlue => BoardPenPalettePopupContent?.DefaultPenColorBlue;
        internal PenColorButton BoardBorderPenColorPink => BoardPenPalettePopupContent?.DefaultPenColorPink;
        internal PenColorButton BoardBorderPenColorTeal => BoardPenPalettePopupContent?.DefaultPenColorTeal;
        internal PenColorButton BoardBorderPenColorOrange => BoardPenPalettePopupContent?.DefaultPenColorOrange;

        internal PenColorButton HighlighterPenColorBlack => PenPalettePopupContent?.HighlighterPenColorBlack ?? BoardPenPalettePopupContent?.HighlighterPenColorBlack;
        internal PenColorButton HighlighterPenColorWhite => PenPalettePopupContent?.HighlighterPenColorWhite ?? BoardPenPalettePopupContent?.HighlighterPenColorWhite;
        internal PenColorButton HighlighterPenColorRed => PenPalettePopupContent?.HighlighterPenColorRed ?? BoardPenPalettePopupContent?.HighlighterPenColorRed;
        internal PenColorButton HighlighterPenColorYellow => PenPalettePopupContent?.HighlighterPenColorYellow ?? BoardPenPalettePopupContent?.HighlighterPenColorYellow;
        internal PenColorButton HighlighterPenColorGreen => PenPalettePopupContent?.HighlighterPenColorGreen ?? BoardPenPalettePopupContent?.HighlighterPenColorGreen;
        internal PenColorButton HighlighterPenColorZinc => PenPalettePopupContent?.HighlighterPenColorZinc ?? BoardPenPalettePopupContent?.HighlighterPenColorZinc;
        internal PenColorButton HighlighterPenColorBlue => PenPalettePopupContent?.HighlighterPenColorBlue ?? BoardPenPalettePopupContent?.HighlighterPenColorBlue;
        internal PenColorButton HighlighterPenPenColorPurple => PenPalettePopupContent?.HighlighterPenColorPurple ?? BoardPenPalettePopupContent?.HighlighterPenColorPurple;
        internal PenColorButton HighlighterPenColorTeal => PenPalettePopupContent?.HighlighterPenColorTeal ?? BoardPenPalettePopupContent?.HighlighterPenColorTeal;
        internal PenColorButton HighlighterPenColorOrange => PenPalettePopupContent?.HighlighterPenColorOrange ?? BoardPenPalettePopupContent?.HighlighterPenColorOrange;

        internal PenColorButton BoardHighlighterPenColorBlack => BoardPenPalettePopupContent?.HighlighterPenColorBlack;
        internal PenColorButton BoardHighlighterPenColorWhite => BoardPenPalettePopupContent?.HighlighterPenColorWhite;
        internal PenColorButton BoardHighlighterPenColorRed => BoardPenPalettePopupContent?.HighlighterPenColorRed;
        internal PenColorButton BoardHighlighterPenColorYellow => BoardPenPalettePopupContent?.HighlighterPenColorYellow;
        internal PenColorButton BoardHighlighterPenColorGreen => BoardPenPalettePopupContent?.HighlighterPenColorGreen;
        internal PenColorButton BoardHighlighterPenColorZinc => BoardPenPalettePopupContent?.HighlighterPenColorZinc;
        internal PenColorButton BoardHighlighterPenColorBlue => BoardPenPalettePopupContent?.HighlighterPenColorBlue;
        internal PenColorButton BoardHighlighterPenPenColorPurple => BoardPenPalettePopupContent?.HighlighterPenColorPurple;
        internal PenColorButton BoardHighlighterPenColorTeal => BoardPenPalettePopupContent?.HighlighterPenColorTeal;
        internal PenColorButton BoardHighlighterPenColorOrange => BoardPenPalettePopupContent?.HighlighterPenColorOrange;

        internal PenColorButton LaserPenColorBlack => PenPalettePopupContent?.LaserPenColorBlack ?? BoardPenPalettePopupContent?.LaserPenColorBlack;
        internal PenColorButton LaserPenColorWhite => PenPalettePopupContent?.LaserPenColorWhite ?? BoardPenPalettePopupContent?.LaserPenColorWhite;
        internal PenColorButton LaserPenColorRed => PenPalettePopupContent?.LaserPenColorRed ?? BoardPenPalettePopupContent?.LaserPenColorRed;
        internal PenColorButton LaserPenColorYellow => PenPalettePopupContent?.LaserPenColorYellow ?? BoardPenPalettePopupContent?.LaserPenColorYellow;
        internal PenColorButton LaserPenColorGreen => PenPalettePopupContent?.LaserPenColorGreen ?? BoardPenPalettePopupContent?.LaserPenColorGreen;
        internal PenColorButton LaserPenColorBlue => PenPalettePopupContent?.LaserPenColorBlue ?? BoardPenPalettePopupContent?.LaserPenColorBlue;
        internal PenColorButton LaserPenColorPink => PenPalettePopupContent?.LaserPenColorPink ?? BoardPenPalettePopupContent?.LaserPenColorPink;
        internal PenColorButton LaserPenColorTeal => PenPalettePopupContent?.LaserPenColorTeal ?? BoardPenPalettePopupContent?.LaserPenColorTeal;
        internal PenColorButton LaserPenColorOrange => PenPalettePopupContent?.LaserPenColorOrange ?? BoardPenPalettePopupContent?.LaserPenColorOrange;

        internal PenColorButton BoardLaserPenColorBlack => BoardPenPalettePopupContent?.LaserPenColorBlack;
        internal PenColorButton BoardLaserPenColorWhite => BoardPenPalettePopupContent?.LaserPenColorWhite;
        internal PenColorButton BoardLaserPenColorRed => BoardPenPalettePopupContent?.LaserPenColorRed;
        internal PenColorButton BoardLaserPenColorYellow => BoardPenPalettePopupContent?.LaserPenColorYellow;
        internal PenColorButton BoardLaserPenColorGreen => BoardPenPalettePopupContent?.LaserPenColorGreen;
        internal PenColorButton BoardLaserPenColorBlue => BoardPenPalettePopupContent?.LaserPenColorBlue;
        internal PenColorButton BoardLaserPenColorPink => BoardPenPalettePopupContent?.LaserPenColorPink;
        internal PenColorButton BoardLaserPenColorTeal => BoardPenPalettePopupContent?.LaserPenColorTeal;
        internal PenColorButton BoardLaserPenColorOrange => BoardPenPalettePopupContent?.LaserPenColorOrange;

        internal Border ColorThemeSwitch => PenPalettePopupContent?.ColorThemeSwitch ?? BoardPenPalettePopupContent?.ColorThemeSwitch;
        internal Image ColorThemeSwitchIcon => PenPalettePopupContent?.ColorThemeSwitchIcon ?? BoardPenPalettePopupContent?.ColorThemeSwitchIcon;
        internal TextBlock ColorThemeSwitchTextBlock => PenPalettePopupContent?.ColorThemeSwitchText ?? BoardPenPalettePopupContent?.ColorThemeSwitchText;
        internal Border BoardColorThemeSwitch => BoardPenPalettePopupContent?.ColorThemeSwitch;
        internal Image BoardColorThemeSwitchIcon => BoardPenPalettePopupContent?.ColorThemeSwitchIcon;
        internal TextBlock BoardColorThemeSwitchTextBlock => BoardPenPalettePopupContent?.ColorThemeSwitchText;
        internal Border LaserPenColorThemeSwitch => PenPalettePopupContent?.LaserPenColorThemeSwitch ?? BoardPenPalettePopupContent?.LaserPenColorThemeSwitch;
        internal Image LaserPenColorThemeSwitchIcon => PenPalettePopupContent?.LaserPenColorThemeSwitchIcon ?? BoardPenPalettePopupContent?.LaserPenColorThemeSwitchIcon;
        internal TextBlock LaserPenColorThemeSwitchTextBlock => PenPalettePopupContent?.LaserPenColorThemeSwitchText ?? BoardPenPalettePopupContent?.LaserPenColorThemeSwitchText;
        internal Border BoardLaserPenColorThemeSwitch => BoardPenPalettePopupContent?.LaserPenColorThemeSwitch;
        internal Image BoardLaserPenColorThemeSwitchIcon => BoardPenPalettePopupContent?.LaserPenColorThemeSwitchIcon;
        internal TextBlock BoardLaserPenColorThemeSwitchTextBlock => BoardPenPalettePopupContent?.LaserPenColorThemeSwitchText;

        internal FrameworkElement NibModeSimpleStackPanel => PenPalettePopupContent?.NibModePanel ?? BoardPenPalettePopupContent?.NibModePanel;
        internal FrameworkElement BoardNibModeSimpleStackPanel => BoardPenPalettePopupContent?.NibModePanel;
        #endregion

        #region Eraser property mappings
        internal ComboBox ComboBoxEraserSizeFloatingBar => EraserPopupContent?.EraserSizeComboBox ?? BoardEraserPopupContent?.EraserSizeComboBox;
        internal ComboBox BoardComboBoxEraserSize => BoardEraserPopupContent?.EraserSizeComboBox;
        internal TabControl EraserTypeTab => EraserPopupContent?.EraserTypeTab ?? BoardEraserPopupContent?.EraserTypeTab;
        internal TabControl BoardEraserTypeTab => BoardEraserPopupContent?.EraserTypeTab;
        #endregion

        #region Gesture property mappings
        internal Ink_Canvas.Controls.SettingsSwitch ToggleSwitchEnableMultiTouchMode => FloatingBarGesturePopupContent?.MultiTouchToggle ?? BoardGesturePopupContent?.MultiTouchToggle;
        internal Ink_Canvas.Controls.SettingsSwitch BoardToggleSwitchEnableMultiTouchMode => BoardGesturePopupContent?.MultiTouchToggle;
        internal Ink_Canvas.Controls.SettingsSwitch ToggleSwitchEnableTwoFingerTranslate => FloatingBarGesturePopupContent?.TwoFingerTranslateToggle ?? BoardGesturePopupContent?.TwoFingerTranslateToggle;
        internal Ink_Canvas.Controls.SettingsSwitch BoardToggleSwitchEnableTwoFingerTranslate => BoardGesturePopupContent?.TwoFingerTranslateToggle;
        internal Ink_Canvas.Controls.SettingsSwitch ToggleSwitchEnableTwoFingerZoom => FloatingBarGesturePopupContent?.TwoFingerZoomToggle ?? BoardGesturePopupContent?.TwoFingerZoomToggle;
        internal Ink_Canvas.Controls.SettingsSwitch BoardToggleSwitchEnableTwoFingerZoom => BoardGesturePopupContent?.TwoFingerZoomToggle;
        internal Ink_Canvas.Controls.SettingsSwitch ToggleSwitchEnableTwoFingerRotation => FloatingBarGesturePopupContent?.TwoFingerRotationToggle ?? BoardGesturePopupContent?.TwoFingerRotationToggle;
        internal Ink_Canvas.Controls.SettingsSwitch BoardToggleSwitchEnableTwoFingerRotation => BoardGesturePopupContent?.TwoFingerRotationToggle;
        internal FrameworkElement TwoFingerGestureSimpleStackPanel => FloatingBarGesturePopupContent?.TwoFingerGestureSimpleStackPanel;
        #endregion

        #region BackgroundPalette property mappings
        internal Slider BackgroundRSlider => BackgroundPalettePopupContent?.RSlider;
        internal Slider BackgroundGSlider => BackgroundPalettePopupContent?.GSlider;
        internal Slider BackgroundBSlider => BackgroundPalettePopupContent?.BSlider;
        internal TextBlock BackgroundRValue => BackgroundPalettePopupContent?.RValue;
        internal TextBlock BackgroundGValue => BackgroundPalettePopupContent?.GValue;
        internal TextBlock BackgroundBValue => BackgroundPalettePopupContent?.BValue;
        internal Border BackgroundColorPreview => BackgroundPalettePopupContent?.ColorPreview;
        internal Button ApplyBackgroundColorBtn => BackgroundPalettePopupContent?.ApplyBtn;
        internal Border WhiteboardModeBtn => BackgroundPalettePopupContent?.WhiteboardBtn;
        internal Border BlackboardModeBtn => BackgroundPalettePopupContent?.BlackboardBtn;
        internal Border DarkModeBtn => BackgroundPalettePopupContent?.DarkModeBtnControl;
        #endregion

        #region QuickColorPalette property mappings
        private QuickColorPaletteControl _quickColorPalette;

        internal QuickColorPaletteControl QuickColorPalette
        {
            get
            {
                if (_quickColorPalette != null) return _quickColorPalette;
                if (ToolbarHost != null)
                {
                    _quickColorPalette = ToolbarHost.FindView("builtin.quickColorPalette") as QuickColorPaletteControl;
                    if (_quickColorPalette != null) return _quickColorPalette;
                }
                if (StackPanelFloatingBarRoot != null)
                {
                    _quickColorPalette = FindDescendant<QuickColorPaletteControl>(StackPanelFloatingBarRoot);
                }
                return _quickColorPalette;
            }
        }

        private static T FindDescendant<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            var childrenCount = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < childrenCount; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T result) return result;
                var descendant = FindDescendant<T>(child);
                if (descendant != null) return descendant;
            }
            return null;
        }
        #endregion

        internal void InitializeToolbarPlugins()
        {
            try
            {
                ConfigureToolbarPopupPlacements();
                ToolbarRegistry.EnsureDefaultConfigExists();
                ToolbarHost = new ToolbarHost(this);

                var layout = ToolbarRegistry.LoadActiveConfig();

                // 根据设置确定工具栏方向
                var position = Settings.Appearance.ToolbarPosition;
                var orientation = (position == ToolbarPosition.Top || position == ToolbarPosition.Bottom)
                    ? Orientation.Vertical
                    : Orientation.Horizontal;

                // 设置根面板的方向和尺寸
                if (StackPanelFloatingBarRoot != null)
                {
                    StackPanelFloatingBarRoot.Orientation = orientation;
                    UpdateToolbarDimensions(orientation);
                }

                // 填充工具栏组件
                ResetPenAndEraserToolbarRegistrations();
                ToolbarRegistry.Populate(ToolbarHost, StackPanelFloatingBarRoot, layout, orientation);

                // 跨度逐帧变化时让整条栏保持居中（幂等，重建工具栏时不会重复挂）
                // 显隐动画收尾后补一次选中高光（动画途中量到的按钮位置是中间态）
                HookFloatingBarHighlightRefresh();

                // 跨度变化（展开/收起/切模式）过程中让整条栏在居中轴上不动
                HookFloatingBarCenterFollow();

                // 补间收尾补一次窗口几何：动画期间窗口尺寸是冻结的，收尾要跟真实落位对齐
                HookFloatingBarWindowGeometryMotion();

                // 根据位置设置拖动图标的位置
                SetToolbarHeadPosition(position);

                ApplyHideFloatingBarBorder(Settings.Appearance.HideFloatingBarBorder);
                ApplyFloatingBarBorderColor();
                ApplyFloatingBarShadow();
                HookFloatingBarShadowMotion();
                ApplyPPTNavBarShadow();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"MW_Toolbar: InitializeToolbarPlugins 异常: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}", LogHelper.LogType.Error);
            }
        }

        private void SetToolbarHeadPosition(ToolbarPosition position)
        {
            if (FloatingBarRootPanel == null) return;

            var rootChildren = FloatingBarRootPanel.Children;
            var rootList = rootChildren.OfType<FrameworkElement>().ToList();
            var dragElement = FindDragHandleInRoot();
            var otherElements = rootList.Where(c => c != dragElement).ToList();

            rootChildren.Clear();

            // 重排把手端点会改变锚定端（右/下 vs 左/上）和轴线，上一段的不动点作废。
            _floatingBarCenterFollowHeadAnchor = double.NaN;

            var reverseContent = Settings.Appearance.ReverseToolbarContent;

            switch (position)
            {
                case ToolbarPosition.Right:
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0);
                        rootChildren.Add(dragElement);
                    }
                    foreach (var elem in otherElements)
                    {
                        rootChildren.Add(elem);
                    }
                    // 根据用户设置决定是否翻转内容面板
                    if (reverseContent)
                        ReverseAllContentPanels();
                    else
                        RestoreAllContentPanels();
                    isFloatingBarHeadOnRight = false;
                    isFloatingBarHeadOnBottom = false;
                    break;

                case ToolbarPosition.Left:
                    foreach (var elem in otherElements.AsEnumerable().Reverse())
                    {
                        rootChildren.Add(elem);
                    }
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(3, 0, 0, 0);
                        rootChildren.Add(dragElement);
                    }
                    // 根据用户设置决定是否翻转内容面板（注意：这里默认是翻转的，所以用户设置要反过来）
                    if (reverseContent)
                        RestoreAllContentPanels();
                    else
                        ReverseAllContentPanels();
                    isFloatingBarHeadOnRight = true;
                    isFloatingBarHeadOnBottom = false;
                    break;

                case ToolbarPosition.Top:
                    foreach (var elem in otherElements.AsEnumerable().Reverse())
                    {
                        rootChildren.Add(elem);
                    }
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0, 3, 0, 0);
                        rootChildren.Add(dragElement);
                    }
                    // 根据用户设置决定是否翻转内容面板（注意：这里默认是翻转的，所以用户设置要反过来）
                    if (reverseContent)
                        RestoreAllContentPanels();
                    else
                        ReverseAllContentPanels();
                    isFloatingBarHeadOnRight = false;
                    isFloatingBarHeadOnBottom = true;
                    break;

                case ToolbarPosition.Bottom:
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0);
                        rootChildren.Add(dragElement);
                    }
                    foreach (var elem in otherElements)
                    {
                        rootChildren.Add(elem);
                    }
                    // 根据用户设置决定是否翻转内容面板
                    if (reverseContent)
                        ReverseAllContentPanels();
                    else
                        RestoreAllContentPanels();
                    isFloatingBarHeadOnRight = false;
                    isFloatingBarHeadOnBottom = false;
                    break;
            }

            bool vertical = position is ToolbarPosition.Top or ToolbarPosition.Bottom;
            NormalizeFloatingBarRootChildMargins(rootChildren, dragElement, vertical);
            if (dragElement != null) Panel.SetZIndex(dragElement, InkeysToolbarAnimator.HeadZIndex);

            SetFloatingBarHighlightPosition(_currentToolMode);
        }

        internal void RebuildToolbar()
        {
            LogHelper.WriteLogToFile("MW_Toolbar: RebuildToolbar 开始", LogHelper.LogType.Info);
            try
            {
                HideAllSelectionHighlights();
                _quickColorPalette = null;
                ToolbarRegistry.SettleExtentAnimations(StackPanelFloatingBarRoot);
                ToolbarRegistry.ClearInjected(StackPanelFloatingBarRoot);
                InitializeToolbarPlugins();
                UpdateToolbarComponentVisibility();
                ApplyFloatingBarIconHighlightImmediate(_currentToolMode);
                RefreshFloatingBarButtonColors();
                RefreshGestureButtonIcon();
                SetFloatingBarHighlightPosition(_currentToolMode);
                ApplyCompactFloatingBarMode(Settings.Appearance.CompactFloatingBar);
                ResetFloatingBarWindowSizeCache();
                ApplyHideFloatingBarBorder(Settings.Appearance.HideFloatingBarBorder);
                ApplyFloatingBarBorderColor();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdateQuickColorPaletteIndicator(inkCanvas.DefaultDrawingAttributes.Color);
                }), System.Windows.Threading.DispatcherPriority.Loaded);

                // 折叠态保护：插件延迟加载会在启动折叠之后触发本方法，
                // 重建浮动栏会让已折叠的位置失效（工具栏被拉回屏幕内，直到启动校验才被纠正，
                // 用户看到的就是"启动后工具栏赖在屏幕上几秒才收起"）。
                // 重建完成后如果仍处于折叠状态，立即重新应用折叠位置（无动画，用户不可见）。
                // 注：ApplyCompactFloatingBarMode → ApplyRawFloatingBarScale 内部也有同样保护。
                if (ReapplyFoldPositionIfFolded())
                {
                    LogHelper.WriteLogToFile("MW_Toolbar: 重建后已恢复折叠位置", LogHelper.LogType.Info);
                }

                LogHelper.WriteLogToFile("MW_Toolbar: RebuildToolbar 完成", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"MW_Toolbar: RebuildToolbar 异常: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 插件注册/注销后重建浮动与白板两套插件工具栏（调用方通常经 Dispatcher 排队调用）。
        /// </summary>
        internal void RebuildPluginToolbars()
        {
            RebuildToolbar();
            RebuildBoardToolbar();
        }

        /// <summary>
        /// 紧凑模式浮动栏整体缩放倍率（相对用户设置的倍率再缩小至此比例，保持纵横比）。
        /// </summary>
        public const double CompactFloatingBarScaleFactor = 0.85;

        /// <summary>
        /// 应用紧凑浮动栏模式：遍历浮动栏中的所有 ToolbarImageButton，
        /// 开启时隐藏常驻文字标签并让图标按纵横比拉伸填满，同时整体等比缩小，关闭时恢复默认外观。
        /// </summary>
        internal void ApplyCompactFloatingBarMode(bool compact)
        {
            if (StackPanelFloatingBarRoot == null) return;
            foreach (var btn in FindVisualChildren<Controls.ToolbarImageButton>(StackPanelFloatingBarRoot))
            {
                btn.ApplyCompactMode(compact);
            }

            // 浮动栏整体等比缩小（保持纵横比）
            double baseScale = Settings.Appearance.ViewboxFloatingBarScaleTransformValue;
            if (Math.Abs(baseScale) < 0.01) baseScale = 1.0;
            double effectiveScale = compact ? baseScale * CompactFloatingBarScaleFactor : baseScale;
            ApplyRawFloatingBarScale(effectiveScale);
        }

        /// <summary>
        /// 直接设置浮动栏 ScaleTransform 的绝对值，不经过 Settings 保存。
        /// </summary>
        private void ApplyRawFloatingBarScale(double scale)
        {
            if (ViewboxFloatingBarScaleTransform == null) return;
            _userHasDraggedFloatingBar = false;
            pointDesktop = new Point(-1, -1);
            pointPPT = new Point(-1, -1);
            // 重新落位即回到居中模式
            _floatingBarCenteredMode = true;
            ViewboxFloatingBarScaleTransform.ScaleX = scale;
            ViewboxFloatingBarScaleTransform.ScaleY = scale;

            // 折叠态下不执行展开居中：本方法在启动/重建流程中会被多次调用，
            // 若无条件居中，会把已折叠的工具栏拉回屏幕内
            // （折叠标志保持 true，但工具栏可见——"自动收纳失效"的直接原因）。
            ApplyFloatingBarPlacementForCurrentMode();
        }

        /// <summary>
        /// 缓存浮动栏各 Border 的原始边框厚度，用于关闭无白边后恢复。
        /// </summary>
        private readonly System.Collections.Generic.Dictionary<System.Windows.Controls.Border, System.Windows.Thickness> _floatingBarBorderThicknessCache
            = new System.Collections.Generic.Dictionary<System.Windows.Controls.Border, System.Windows.Thickness>();

        /// <summary>
        /// 应用隐藏浮动栏边框：开启时只隐藏浮动栏外层容器边框（实现无白边），
        /// 关闭时从缓存恢复各容器 Border 原始厚度。
        /// </summary>
        internal void ApplyHideFloatingBarBorder(bool hide)
        {
            if (StackPanelFloatingBarRoot == null) return;
            foreach (var border in FindVisualChildren<System.Windows.Controls.Border>(StackPanelFloatingBarRoot))
            {
                if (border.Tag as string != Controls.Toolbar.FloatingToolbar.ToolbarRegistry.ContentBorderTag && border != BorderFloatingBarMoveControls) continue;

                if (hide)
                {
                    if (!_floatingBarBorderThicknessCache.ContainsKey(border))
                        _floatingBarBorderThicknessCache[border] = border.BorderThickness;
                    border.BorderThickness = new System.Windows.Thickness(0);
                }
                else if (_floatingBarBorderThicknessCache.TryGetValue(border, out var original))
                {
                    border.BorderThickness = original;
                }
            }
        }

        /// <summary>
        /// 边框颜色模式：0=默认（主题色），1=跟随背景颜色，2=自定义。
        /// </summary>
        private const int BorderColorMode_Default = 0;
        private const int BorderColorMode_FollowBackground = 1;
        private const int BorderColorMode_Custom = 2;

        /// <summary>
        /// 标记是否曾应用过非默认边框颜色，用于判断"默认"模式下是否需要恢复。
        /// 从未修改过时保持 false，"默认"模式完全不动 BorderBrush，与修改前行为完全一致。
        /// </summary>
        private bool _hasAppliedNonDefaultFloatingBarBorderColor = false;

        /// <summary>
        /// 应用浮动栏边框颜色：根据模式设置 BorderBrush。
        /// - 默认：若从未应用过非默认色则完全不操作（与修改前一致），否则恢复主题资源绑定 FloatBarBorderBrush
        /// - 跟随背景颜色：绑定 FloatBarBackground（亮色白/暗色深色），与背景融为一体
        /// - 自定义：直接使用用户保存的 hex 颜色
        /// 仅作用于浮动栏拖动图标 Border 及 ToolbarRegistry 创建的内容 Border，与 ApplyHideFloatingBarBorder 作用域一致。
        /// </summary>
        internal void ApplyFloatingBarBorderColor()
        {
            if (StackPanelFloatingBarRoot == null) return;

            int mode = Settings.Appearance.FloatingBarBorderColorMode;
            if (mode < 0 || mode > 2) mode = BorderColorMode_Default;

            // 默认模式下，若从未应用过非默认色，完全不操作 BorderBrush，保持修改前的原始行为
            if (mode == BorderColorMode_Default && !_hasAppliedNonDefaultFloatingBarBorderColor) return;

            _hasAppliedNonDefaultFloatingBarBorderColor = (mode != BorderColorMode_Default);

            foreach (var border in FindVisualChildren<System.Windows.Controls.Border>(StackPanelFloatingBarRoot))
            {
                if (border.Tag as string != Controls.Toolbar.FloatingToolbar.ToolbarRegistry.ContentBorderTag
                    && border != BorderFloatingBarMoveControls) continue;

                switch (mode)
                {
                    case BorderColorMode_FollowBackground:
                        border.SetResourceReference(
                            System.Windows.Controls.Border.BorderBrushProperty, "FloatingBarBackgroundBrush");
                        break;
                    case BorderColorMode_Custom:
                        var customColor = TryParseFloatingBarBorderColor(Settings.Appearance.FloatingBarBorderColor);
                        if (customColor.HasValue)
                            border.BorderBrush = new System.Windows.Media.SolidColorBrush(customColor.Value);
                        else
                            border.SetResourceReference(
                                System.Windows.Controls.Border.BorderBrushProperty, "FloatingBarBorderBrush");
                        break;
                    default:
                        border.SetResourceReference(
                            System.Windows.Controls.Border.BorderBrushProperty, "FloatingBarBorderBrush");
                        break;
                }
            }
        }

        /// <summary>
        /// 应用/移除浮动工具栏的四边投影阴影（Issue #569）。阴影大小取自设置里的滑块值。
        /// </summary>
        internal void ApplyFloatingBarShadow()
        {
            FloatingToolbarWindowInstance?.SetFloatingBarShadow(
                Settings.Appearance.EnableFloatingBarShadow,
                Settings.Appearance.FloatingBarShadowSize);
        }

        private bool _floatingBarShadowMotionHooked;

        /// <summary>
        /// 居中跟随先订阅落定事件；阴影在它之后同步最终几何，
        /// 既跟随跨度动画，也覆盖落定帧清除 RenderTransform 后不再触发布局的情况。
        /// 动画中间帧由 LayoutUpdated 在同一帧同步，避免逐帧重复计算。
        /// </summary>
        private void HookFloatingBarShadowMotion()
        {
            if (_floatingBarShadowMotionHooked) return;
            _floatingBarShadowMotionHooked = true;
            ToolbarRegistry.ExtentSettled += RefreshFloatingBarShadowAfterMotion;
        }

        private void RefreshFloatingBarShadowAfterMotion()
        {
            FloatingToolbarWindowInstance?.RefreshFloatingBarShadowAfterMotion();
        }

        /// <summary>
        /// 应用/移除 PPT 翻页按钮的四边投影阴影（Issue #569）。与浮动栏阴影相互独立，
        /// 在"翻页按钮的外观与位置"页面单独设置。
        /// </summary>
        internal void ApplyPPTNavBarShadow()
        {
            var ppt = Settings.PowerPointSettings;
            LeftSidePanelForPPTNavigation?.ApplyShadowSettings(ppt);
            RightSidePanelForPPTNavigation?.ApplyShadowSettings(ppt);
            LeftBottomPanelForPPTNavigation?.ApplyShadowSettings(ppt);
            RightBottomPanelForPPTNavigation?.ApplyShadowSettings(ppt);
        }

        /// <summary>
        /// 解析用户保存的浮动栏边框颜色 hex 字符串，失败返回 null。
        /// </summary>
        private static System.Windows.Media.Color? TryParseFloatingBarBorderColor(string saved)
        {
            if (string.IsNullOrWhiteSpace(saved)) return null;
            try
            {
                var text = saved.Trim();
                if (text.StartsWith("#")) text = text.Substring(1);
                if (text.Length == 6)
                    text = "FF" + text;
                return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#" + text);
            }
            catch
            {
                return null;
            }
        }

        internal bool IsAnnotating => _currentToolMode != "cursor";
        internal bool HasCanvasInk => inkCanvas?.Strokes?.Count > 0;
        internal string CurrentToolModeForToolbar => _currentToolMode;
        internal int CurrentPenTypeForToolbar => penType;

        /// <summary>
        /// 模式切换（进出白板/展台）期间临时关闭工具栏组件的显隐动画。
        /// <para>切换时工具会从批注态切到鼠标态，若逐帧播放“组件由显示变隐藏”，
        /// 用户看到的就是一次多余的批注→鼠标过渡动画。模式切换应当直接落到最终布局。</para>
        /// </summary>
        private int _toolbarVisibilityAnimationSuppressDepth;

        internal void BeginToolbarVisibilityAnimationSuppress()
            => _toolbarVisibilityAnimationSuppressDepth++;

        internal void EndToolbarVisibilityAnimationSuppress()
        {
            if (_toolbarVisibilityAnimationSuppressDepth > 0)
                _toolbarVisibilityAnimationSuppressDepth--;
            if (_toolbarVisibilityAnimationSuppressDepth == 0)
            {
                // 恢复用户设置，避免切换结束后一直停在不带动画的状态。
                Controls.Toolbar.FloatingToolbar.ToolbarRegistry.SetVisibilityAnimationEnabled(
                    !Settings.Appearance.DisableToolbarAnimation);
            }
        }

        internal void UpdateToolbarComponentVisibility()
        {
            var isPPT = IsInPPTPresentationMode;

            // 「禁止工具栏动画」在这里一并生效：它是本方法唯一的下游入口，
            // 放在这里就不必在每个调用点各同步一次。
            // 模式切换期间强制关闭，切换完成后直接呈现最终显隐，不播放组件收起动画。
            Controls.Toolbar.FloatingToolbar.ToolbarRegistry.SetVisibilityAnimationEnabled(
                _toolbarVisibilityAnimationSuppressDepth == 0
                && !Settings.Appearance.DisableToolbarAnimation);

            TraceToolbarMode("UpdateToolbarComponentVisibility");
            // 换边态下抓手是锚点，不参与 FLIP 让位（同 ApplyFloatingBarContentCollapsed）。
            ToolbarRegistry.UpdateVisibilityByMode(
                StackPanelFloatingBarRoot,
                IsAnnotating,
                isPPT,
                FloatingBarHeadAtEnd,
                HasCanvasInk,
                _currentToolMode,
                penType);
            RefreshBoardToolbarRuleVisibility();
            RefreshFloatingBarHighlightPosition();
        }

        private void UpdateToolbarDimensions(Orientation orientation)
        {
            if (StackPanelFloatingBarRoot == null) return;

            if (orientation == Orientation.Horizontal)
            {
                // 左右位置：高度固定，宽度自动
                StackPanelFloatingBarRoot.MaxHeight = 58;
                StackPanelFloatingBarRoot.ClearValue(System.Windows.FrameworkElement.MaxWidthProperty);
            }
            else
            {
                // 上下位置：宽度固定，高度自动
                StackPanelFloatingBarRoot.MaxWidth = 58;
                StackPanelFloatingBarRoot.ClearValue(System.Windows.FrameworkElement.MaxHeightProperty);
            }
        }
    }
}
