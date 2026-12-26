using Ink_Canvas.Controls.Toolbar.BoardToolbar;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Plugins;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Controls
{
    public abstract class ToolsPopupContent : UserControl
    {
        protected abstract PluginToolbarSurface ToolbarSurface { get; }

        public abstract ToolMenuButton TimerBtn { get; }
        public abstract ToolMenuButton RandomDrawBtn { get; }
        public abstract ToolMenuButton SingleDrawBtn { get; }
        public abstract ToolMenuButton SaveBtn { get; }
        public abstract ToolMenuButton OpenBtn { get; }
        public abstract ToolMenuButton ReplayBtn { get; }
        public abstract ToolMenuButton ScreenshotBtn { get; }
        public abstract ToolMenuButton ShapeDrawBtn { get; }
        public abstract ToolMenuButton RedoBtn { get; }
        public abstract ToolMenuButton ManualBtn { get; }
        public abstract ToolMenuButton SettingsBtn { get; }

        public abstract Button CloseButtonControl { get; }

        public ToolMenuButton GetButtonByItemId(string itemId)
        {
            return itemId switch
            {
                "timer" => TimerBtn,
                "randomDraw" => RandomDrawBtn,
                "singleDraw" => SingleDrawBtn,
                "save" => SaveBtn,
                "open" => OpenBtn,
                "replay" => ReplayBtn,
                "screenshot" => ScreenshotBtn,
                "shapeDraw" => ShapeDrawBtn,
                "redo" => RedoBtn,
                "manual" => ManualBtn,
                "settings" => SettingsBtn,
                _ => null
            };
        }

        protected bool TryCreatePluginReplacementView(
            string menuItemId,
            HashSet<string> renderedPluginReplacementIds,
            out FrameworkElement replacementView)
        {
            string builtinItemId = menuItemId switch
            {
                "randomDraw" => ToolbarSurface == PluginToolbarSurface.Floating
                    ? "builtin.randomDraw"
                    : "board.randomDraw",
                "singleDraw" => ToolbarSurface == PluginToolbarSurface.Floating
                    ? "builtin.singleDraw"
                    : "board.singleDraw",
                _ => null
            };
            if (builtinItemId == null)
            {
                replacementView = null;
                return false;
            }

            var replacementId = ToolbarSurface == PluginToolbarSurface.Floating
                ? ToolbarRegistry.GetPluginReplacementItemId(builtinItemId)
                : BoardToolbarRegistry.GetPluginReplacementItemId(builtinItemId);
            if (string.IsNullOrWhiteSpace(replacementId))
            {
                replacementView = null;
                return false;
            }

            if (renderedPluginReplacementIds.Contains(replacementId))
            {
                replacementView = null;
                return true;
            }

            replacementView = ToolbarSurface == PluginToolbarSurface.Floating
                ? ToolbarRegistry.CreatePluginReplacementView(builtinItemId, PluginToolbarReplacementSurface.ToolsMenu)
                : BoardToolbarRegistry.CreatePluginReplacementView(builtinItemId);
            if (replacementView == null)
                return false;

            renderedPluginReplacementIds.Add(replacementId);
            return true;
        }
    }
}
