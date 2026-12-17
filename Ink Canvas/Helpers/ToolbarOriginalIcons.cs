using iNKORE.UI.WPF.Modern.Common.IconKeys;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using FluentSystemIcons = iNKORE.UI.WPF.Modern.Common.IconKeys.FluentSystemIcons;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Restores the toolbar icons used before the SVG icon rewrite.
    /// Floating/shared icons come from <see cref="XamlGraphicsIconGeometries"/>;
    /// board-only icons keep the per-button geometry from the original toolbar items;
    /// booth actions use the original Fluent font icons.
    /// </summary>
    internal static class ToolbarOriginalIcons
    {
        private const string BoardSelectPath =
            "F1 M24,24z M0,0z M22.7989,10.1653L1.14304,1.14304 10.1653,22.7989 12.8305,14.9518 19.6892,21.8105 21.8105,19.6892 14.9518,12.8305 22.7989,10.1653z";

        private const string BoardPenPath =
            "F1 M24,24z M0,0z M20.4786,1.42438C19.9985,1.23743 19.4847,1.15194 18.9698,1.17319 18.4549,1.19444 17.9499,1.32197 17.4869,1.54789 17.0368,1.76752 16.6358,2.07554 16.3083,2.45361L3.85516,14.9067 9.08243,20.134 21.5311,7.68529C21.9113,7.36382 22.223,6.96912 22.447,6.52438 22.6786,6.06462 22.8113,5.56167 22.8365,5.04763 22.8616,4.5336 22.7787,4.02012 22.593,3.54002 22.4073,3.05994 22.1232,2.62403 21.759,2.25988 21.3949,1.89574 20.9587,1.61132 20.4786,1.42438z M7.28056,21.1605L2.8286,16.7086 1.15912,22.83 7.28056,21.1605z";

        private const string BoardEraserPath =
            "F1 M24,24z M0,0z M15.6314,20.7262L22.7921,13.5655C24.3494,12.141,24.2819,9.81776,22.8105,8.34633L16.7793,2.31508C15.3547,0.757753,13.0315,0.825236,11.5601,2.29666L4.38099,9.47574 15.6314,20.7262z M14.2172,22.1404L2.96677,10.89 1.20761,12.6491C-0.34971,14.0737,-0.281711,16.3974,1.18971,17.8688L6.15089,22.83 13.5276,22.83 14.2172,22.1404z";

        private const string BoardStrokeEraserPath =
            "F1 M24,24z M0,0z M11.6199,3.61372C12.8916,2.34202,14.8995,2.2837,16.1307,3.62964L21.3433,8.84225C22.615,10.1139,22.6733,12.1218,21.3274,13.353L15.1877,19.4927 5.46434,9.76928 11.6199,3.61372z M7.33167,21.36C7.08919,21.36 6.86831,21.2676 6.70232,21.116 6.69184,21.1064 6.68155,21.0966 6.67147,21.0865L2.65671,17.0718C1.385,15.8001,1.32668,13.7922,2.67262,12.561L4.14394,11.0897 12.5469,19.4927 21.3367,19.4927C21.8523,19.4927 22.2703,19.9107 22.2703,20.4263 22.2703,20.942 21.8523,21.36 21.3367,21.36L7.33167,21.36z";

        private const string BoardShapePath =
            "F1 M24,24z M0,0z M17.8604,10.7597L12.0068,1.17001 6.13961,10.7597 17.8604,10.7597z M10.9345,13.2403L1.34476,13.2403 1.34476,22.83 10.9345,22.83 10.9345,13.2403z M17.8604,13.2403C15.2122,13.2403 13.0655,15.387 13.0655,18.0352 13.0655,20.6833 15.2122,22.83 17.8604,22.83 20.5085,22.83 22.6552,20.6833 22.6552,18.0352 22.6552,15.387 20.5085,13.2403 17.8604,13.2403z";

        private const string BoardUndoPath =
            "F1 M24,24z M0,0z M8.71408,16.8493L0.874451,9.00964 8.71408,1.17001 8.71408,7.42358 15.7239,7.42358C16.7074,7.42358 17.6791,7.62744 18.583,8.02124 19.4866,8.41493 20.3023,8.98966 20.9857,9.70849 21.6689,10.4271 22.2069,11.276 22.5726,12.2047 22.9383,13.1333 23.1256,14.126 23.1256,15.1268 23.1256,16.1276 22.9383,17.1203 22.5726,18.0489 22.2069,18.9776 21.6689,19.8264 20.9857,20.5451 20.3023,21.2639 19.4866,21.8387 18.583,22.2324 17.6791,22.6262 16.7074,22.83 15.7239,22.83L10.437,22.83 10.437,19.6579 15.7239,19.6579C16.2679,19.6579 16.8086,19.5453 17.3159,19.3243 17.8235,19.1031 18.29,18.7767 18.6867,18.3594 19.0835,17.942 19.4023,17.4422 19.6211,16.8866 19.8399,16.3308 19.9534,15.7326 19.9534,15.1268 19.9534,14.5209 19.8399,13.9227 19.6211,13.367 19.4023,12.8114 19.0835,12.3115 18.6867,11.8941 18.29,11.4769 17.8235,11.1505 17.3159,10.9293 16.8086,10.7083 16.2679,10.5957 15.7239,10.5957L8.71408,10.5957 8.71408,16.8493z";

        private const string BoardRedoPath =
            "F1 M24,24z M0,0z M15.2859,16.8493L23.1255,9.00964 15.2859,1.17001 15.2859,7.42358 8.27607,7.42358C7.29262,7.42358 6.32086,7.62744 5.41703,8.02124 4.51341,8.41493 3.69773,8.98966 3.01434,9.70849 2.33111,10.4271 1.79312,11.276 1.42741,12.2047 1.06174,13.1333 0.874422,14.126 0.874422,15.1268 0.874422,16.1276 1.06174,17.1203 1.42741,18.0489 1.79312,18.9776 2.33111,19.8264 3.01434,20.5451 3.69773,21.2639 4.51341,21.8387 5.41703,22.2324 6.32086,22.6262 7.29262,22.83 8.27607,22.83L13.563,22.83 13.563,19.6579 8.27607,19.6579C7.7321,19.6579 7.19139,19.5453 6.68406,19.3243 6.17652,19.1031 5.70999,18.7767 5.31333,18.3594 4.91651,17.942 4.59775,17.4422 4.37894,16.8866 4.1601,16.3308 4.04656,15.7326 4.04656,15.1268 4.04656,14.5209 4.1601,13.9227 4.37894,13.367 4.59775,12.8114 4.91651,12.3115 5.31333,11.8941 5.70999,11.4769 6.17652,11.1505 6.68406,10.9293 7.19139,10.7083 7.7321,10.5957 8.27607,10.5957L15.2859,10.5957 15.2859,16.8493z";

        private const string BoardToolsPath =
            "F1 M24,24z M0,0z M3.336,1.17001C2.13975,1.17001,1.17,2.13976,1.17,3.33601L1.17,8.75101C1.17,9.94726,2.13975,10.917,3.336,10.917L8.751,10.917C9.94725,10.917,10.917,9.94726,10.917,8.75101L10.917,3.33601C10.917,2.13976,9.94725,1.17001,8.751,1.17001L3.336,1.17001z M15.249,1.17001C14.0527,1.17001,13.083,2.13976,13.083,3.33601L13.083,8.75101C13.083,9.94726,14.0527,10.917,15.249,10.917L20.664,10.917C21.8602,10.917,22.83,9.94726,22.83,8.75101L22.83,3.33601C22.83,2.13976,21.8602,1.17001,20.664,1.17001L15.249,1.17001z M3.336,13.083C2.13975,13.083,1.17,14.0528,1.17,15.249L1.17,20.664C1.17,21.8603,2.13975,22.83,3.336,22.83L8.751,22.83C9.94725,22.83,10.917,21.8603,10.917,20.664L10.917,15.249C10.917,14.0528,9.94725,13.083,8.751,13.083L3.336,13.083z M15.249,13.083C14.0527,13.083,13.083,14.0528,13.083,15.249L13.083,20.664C13.083,21.8603,14.0527,22.83,15.249,22.83L20.664,22.83C21.8602,22.83,22.83,21.8603,22.83,20.664L22.83,15.249C22.83,14.0528,21.8602,13.083,20.664,13.083L15.249,13.083z";

        private const string PreviousPagePath =
            "F1 M24,24z M0,0z M7.40091,10.456L14.5033,3.35357 12.3198,1.17001 1.48978,12 12.3198,22.83 14.5033,20.6465 7.40089,13.544 22.5102,13.544 22.5102,10.456 7.40091,10.456z";

        private const string NextPagePath =
            "F1 M24,24z M0,0z M16.5991,10.456L9.49667,3.35357 11.6802,1.17001 22.5102,12 11.6802,22.83 9.49667,20.6465 16.5991,13.544 1.48978,13.544 1.48978,10.456 16.5991,10.456z";

        private const string NewPagePath =
            "F0 M24,24z M0,0z M7.39778,13.723L10.7693,13.723 10.7693,10.3514 13.2307,10.3514 13.2307,13.723 16.6022,13.723 16.6022,16.1843 13.2307,16.1843 13.2307,19.5559 10.7693,19.5559 10.7693,16.1843 7.39778,16.1843 7.39778,13.723z M3.1391,1.17001L3.1391,22.83 20.8609,22.83 20.8609,6.66948 15.3614,1.17002 3.1391,1.17001z M12.9846,3.13911L5.10819,3.1391 5.10819,20.8609 18.8918,20.8609 18.8918,9.04638 12.9846,9.04638 12.9846,3.13911z M18.484,7.07729L14.9536,3.54692 14.9536,7.07729 18.484,7.07729z";

        private const string BackgroundColorPath =
            "F0 M24,24z M0,0z M4.71815,3.98345C6.64142,2.23541 9.19629,1.17001 12,1.17001 17.9812,1.17001 22.83,6.01877 22.83,12 22.83,17.9813 17.9812,22.83 12,22.83 11.6262,22.83 11.2568,22.8111 10.8927,22.7741 5.8167,22.2586 1.77699,18.2377 1.2325,13.1703 1.22536,13.1039 1.21882,13.0373 1.21289,12.9705 1.20871,12.9234 1.20483,12.8762 1.20125,12.8289 1.18054,12.5553 1.17,12.2789 1.17,12 1.17,9.41057 2.07878,7.03339 3.59479,5.17001 3.9391,4.74681 4.31473,4.35011 4.71815,3.98345z M12,20.83C16.8767,20.83 20.83,16.8767 20.83,12 20.83,7.12334 16.8767,3.17001 12,3.17001L12,20.83z";

        private const string BoardExitPath =
            "F0 M24,24z M0,0z M12,23.4102C18.3017,23.4102 23.4102,18.3017 23.4102,12 23.4102,5.69834 18.3017,0.589813 12,0.589813 5.69834,0.589813 0.589813,5.69834 0.589813,12 0.589813,18.3017 5.69834,23.4102 12,23.4102z M8.25212,6.38964C7.73781,5.87533 6.90395,5.87533 6.38964,6.38964 5.87533,6.90395 5.87533,7.73781 6.38964,8.25212L10.1375,12 6.38964,15.7479C5.87533,16.2622 5.87533,17.0961 6.38964,17.6104 6.90395,18.1247 7.73781,18.1247 8.25212,17.6104L12,13.8625 15.7479,17.6104C16.2622,18.1247 17.0961,18.1247 17.6104,17.6104 18.1247,17.0961 18.1247,16.2622 17.6104,15.7479L13.8625,12 17.6104,8.25212C18.1247,7.73781 18.1247,6.90395 17.6104,6.38964 17.0961,5.87533 16.2622,5.87533 15.7479,6.38964L12,10.1375 8.25212,6.38964z";

        public static string GetGeometry(string iconName)
        {
            var normalizedName = (iconName ?? string.Empty).ToLowerInvariant();
            if (normalizedName is "highlight" or "laser-pen" or "booth-menu")
                return ToolbarSvgIconLibrary.GetIconPath(normalizedName, solid: false);

            bool useLegacyFloatingIcons =
                SettingsManager.Settings?.Appearance?.UseLegacyFloatingBarUI == true;

            return normalizedName switch
            {
                "cursor" => useLegacyFloatingIcons
                    ? XamlGraphicsIconGeometries.LegacySolidCursorIcon
                    : XamlGraphicsIconGeometries.SolidCursorIcon,
                "lasso" => useLegacyFloatingIcons
                    ? XamlGraphicsIconGeometries.LegacySolidLassoSelectIcon
                    : XamlGraphicsIconGeometries.SolidLassoSelectIcon,
                "board-select" => BoardSelectPath,
                "pen" => useLegacyFloatingIcons
                    ? XamlGraphicsIconGeometries.LegacySolidPenIcon
                    : XamlGraphicsIconGeometries.SolidPenIcon,
                "board-pen" => BoardPenPath,
                "roaming" => XamlGraphicsIconGeometries.RoamingIcon,
                "eraser" => useLegacyFloatingIcons
                    ? XamlGraphicsIconGeometries.LegacySolidEraserCircleIcon
                    : XamlGraphicsIconGeometries.SolidEraserCircleIcon,
                "board-eraser" => BoardEraserPath,
                "stroke-eraser" => useLegacyFloatingIcons
                    ? XamlGraphicsIconGeometries.LegacySolidEraserStrokeIcon
                    : XamlGraphicsIconGeometries.SolidEraserStrokeIcon,
                "board-stroke-eraser" => BoardStrokeEraserPath,
                "shapes" => XamlGraphicsIconGeometries.ShapesIcon,
                "board-shape" => BoardShapePath,
                "undo" => XamlGraphicsIconGeometries.UndoIcon,
                "board-undo" => BoardUndoPath,
                "redo" => XamlGraphicsIconGeometries.RedoIcon,
                "board-redo" => BoardRedoPath,
                "clear" => XamlGraphicsIconGeometries.ClearInkIconGeometry,
                "freeze" or "board-ink-freeze" => XamlGraphicsIconGeometries.FreezeIconGeometry,
                "gesture" => XamlGraphicsIconGeometries.EnabledGestureIcon,
                "gesture-disabled" => XamlGraphicsIconGeometries.DisabledGestureIcon,
                "check-badge" => XamlGraphicsIconGeometries.EnabledGestureIconBadgeCheck,
                "tools" => XamlGraphicsIconGeometries.ToolsFloatingBarBtnIcon,
                "board-tools" => BoardToolsPath,
                "insert-image" => XamlGraphicsIconGeometries.InsertImageIconGeometry,
                "save" => XamlGraphicsIconGeometries.SaveIconGeometry,
                "open" => XamlGraphicsIconGeometries.OpenIconGeometry,
                "replay" => XamlGraphicsIconGeometries.ReplayIconGeometry,
                "screenshot" => XamlGraphicsIconGeometries.ScreenshotIconGeometry,
                "timer" => XamlGraphicsIconGeometries.TimerIconGeometry,
                "random-draw" => XamlGraphicsIconGeometries.RandomDrawIconGeometry,
                "single-draw" => XamlGraphicsIconGeometries.SingleDrawIconGeometry,
                "mini-whiteboard" or "whiteboard" => XamlGraphicsIconGeometries.WhiteboardFloatingBarBtnIcon,
                "manual" => XamlGraphicsIconGeometries.ManualIconGeometry,
                "settings" => XamlGraphicsIconGeometries.SettingsIconGeometry,
                "cursor-with-delete" => XamlGraphicsIconGeometries.CursorWithDelFloatingBarBtnIcon,
                "fold" => XamlGraphicsIconGeometries.FoldIcon,
                "exit" => XamlGraphicsIconGeometries.ExitPresentationIconGeometry,
                "group" => XamlGraphicsIconGeometries.GroupIconGeometry,
                "palette" => XamlGraphicsIconGeometries.ColorPaletteIconGeometry,
                "separator" => XamlGraphicsIconGeometries.SeparatorIconGeometry,
                "previous-page" => PreviousPagePath,
                "next-page" => NextPagePath,
                "page-info" => XamlGraphicsIconGeometries.PageInfoIconGeometry,
                "new-page" => NewPagePath,
                "background-color" => BackgroundColorPath,
                "board-exit" => BoardExitPath,
                _ => string.Empty
            };
        }

        public static FontIconData? GetFontIcon(string iconName)
        {
            return (iconName ?? string.Empty).ToLowerInvariant() switch
            {
                "video-booth" => FluentSystemIcons.Video_24_Regular,
                "booth-capture" => FluentSystemIcons.Camera_24_Regular,
                "booth-rotate" => FluentSystemIcons.ArrowClockwise_24_Regular,
                "booth-correction" => FluentSystemIcons.Crop_24_Regular,
                "booth-scan" => FluentSystemIcons.DocumentBulletList_24_Regular,
                "booth-import" => FluentSystemIcons.ImageMultiple_24_Regular,
                "booth-export" => FluentSystemIcons.Save_24_Regular,
                "booth-menu" => FluentSystemIcons.Navigation_24_Regular,
                "booth-expand" => FluentSystemIcons.ChevronUp_24_Regular,
                _ => null
            };
        }
    }
}
