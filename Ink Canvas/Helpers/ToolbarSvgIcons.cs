using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using iNKORE.UI.WPF.Modern.Common.IconKeys;

namespace Ink_Canvas
{
    /// <summary>
    /// Toolbar-only icon catalog backed by the embedded outline/solid SVG sprites.
    /// Non-toolbar navigation icons remain in <see cref="XamlGraphicsIconGeometries"/>.
    /// </summary>
    public static class ToolbarSvgIcons
    {
        public static string Get(string name, bool solid = false)
            => ToolbarSvgIconLibrary.GetIconPath(NormalizeSvgIconName(name), solid);

        public static string Outline(string name) => Get(name, false);
        public static string Solid(string name) => Get(name, true);

        public static bool IsSolidStyleEnabled
            => (SettingsManager.Settings?.Appearance?.ToolbarIconStyle ?? 2) == 1;

        public static bool IsOriginalStyleEnabled
            => (SettingsManager.Settings?.Appearance?.ToolbarIconStyle ?? 2) == 2;

        /// <summary>Returns the icon in the style selected by the global toolbar icon setting.</summary>
        public static string Current(string name)
        {
            if (IsOriginalStyleEnabled)
            {
                string original = ToolbarOriginalIcons.GetGeometry(name);
                if (!string.IsNullOrEmpty(original)) return original;
            }
            return Get(name, IsSolidStyleEnabled);
        }

        public static FontIconData? GetOriginalFontIcon(string name)
            => IsOriginalStyleEnabled ? ToolbarOriginalIcons.GetFontIcon(name) : null;

        private static string NormalizeSvgIconName(string name)
        {
            return (name ?? string.Empty).ToLowerInvariant() switch
            {
                "board-select" => "cursor",
                "board-pen" => "pen",
                "board-eraser" => "eraser",
                "board-stroke-eraser" => "stroke-eraser",
                "board-shape" => "shapes",
                "board-undo" => "undo",
                "board-redo" => "redo",
                "board-ink-freeze" => "freeze",
                "board-tools" => "tools",
                _ => name
            };
        }

        public static string LinedCursorIcon => Outline("cursor");
        public static string SolidCursorIcon => Solid("cursor");
        public static string LinedPenIcon => Outline("pen");
        public static string SolidPenIcon => Solid("pen");
        public static string LinedEraserStrokeIcon => Outline("stroke-eraser");
        public static string SolidEraserStrokeIcon => Solid("stroke-eraser");
        public static string LinedEraserCircleIcon => Outline("eraser");
        public static string SolidEraserCircleIcon => Solid("eraser");
        public static string LinedLassoSelectIcon => Outline("lasso");
        public static string SolidLassoSelectIcon => Solid("lasso");
        public static string LinedRoamingIcon => Outline("roaming");
        public static string SolidRoamingIcon => Solid("roaming");
        public static string RoamingIcon => Current("roaming");

        public static string LegacyLinedCursorIcon => LinedCursorIcon;
        public static string LegacySolidCursorIcon => SolidCursorIcon;
        public static string LegacyLinedPenIcon => LinedPenIcon;
        public static string LegacySolidPenIcon => SolidPenIcon;
        public static string LegacyLinedEraserStrokeIcon => LinedEraserStrokeIcon;
        public static string LegacySolidEraserStrokeIcon => SolidEraserStrokeIcon;
        public static string LegacyLinedEraserCircleIcon => LinedEraserCircleIcon;
        public static string LegacySolidEraserCircleIcon => SolidEraserCircleIcon;
        public static string LegacyLinedLassoSelectIcon => LinedLassoSelectIcon;
        public static string LegacySolidLassoSelectIcon => SolidLassoSelectIcon;

        public static string DisabledGestureIcon => Current("gesture-disabled");
        public static string EnabledGestureIcon => Current("gesture");
        public static string EnabledGestureIconBadgeCheck => Current("check-badge");

        public static string FoldIcon => Current("fold");
        public static string FreezeIconGeometry => Current("freeze");
        public static string UnfreezeIconGeometry => Current("freeze");
        public static string DeleteIcon => Current("clear");
        public static string ClearInkIconGeometry => Current("clear");
        public static string ShapesIcon => Current("shapes");
        public static string UndoIcon => Current("undo");
        public static string RedoIcon => Current("redo");
        public static string CursorWithDelFloatingBarBtnIcon => Current("cursor-with-delete");
        public static string WhiteboardFloatingBarBtnIcon => Current("whiteboard");
        public static string ToolsFloatingBarBtnIcon => Current("tools");
        public static string ExitPresentationIconGeometry => Current("exit");
        public static string TimerIconGeometry => Current("timer");
        public static string RandomDrawIconGeometry => Current("random-draw");
        public static string SingleDrawIconGeometry => Current("single-draw");
        public static string SaveIconGeometry => Current("save");
        public static string OpenIconGeometry => Current("open");
        public static string ReplayIconGeometry => Current("replay");
        public static string ScreenshotIconGeometry => Current("screenshot");
        public static string ManualIconGeometry => Current("manual");
        public static string SettingsIconGeometry => Current("settings");
        public static string InsertImageIconGeometry => Current("insert-image");
        public static string MiniWhiteboardIconGeometry => Current("mini-whiteboard");
        public static string GroupIconGeometry => Current("group");
        public static string ColorPaletteIconGeometry => Current("palette");
        public static string SeparatorIconGeometry => Current("separator");
        public static string PageInfoIconGeometry => Current("page-info");
        public static string PreviousPageIconGeometry => Current("previous-page");
        public static string NextPageIconGeometry => Current("next-page");
        public static string AddNewPageIconGeometry => Current("new-page");
        public static string BackgroundColorIconGeometry => Current("background-color");
        public static string VideoBoothIconGeometry => Current("video-booth");
        public static string BoardExitIconGeometry => Current("board-exit");

        public static string BoothCaptureIconGeometry => Current("booth-capture");
        public static string BoothRotateIconGeometry => Current("booth-rotate");
        public static string BoothCorrectionIconGeometry => Current("booth-correction");
        public static string BoothScanIconGeometry => Current("booth-scan");
        public static string BoothImportIconGeometry => Current("booth-import");
        public static string BoothExportIconGeometry => Current("booth-export");
        public static string BoothMenuIconGeometry => Current("booth-menu");
        public static string BoothExpandIconGeometry => Current("booth-expand");
    }
}
