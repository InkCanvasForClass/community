using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar;
using Ink_Canvas.Controls.Toolbar.BoardToolbar;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Plugins;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private static bool RegisterTestItem(PluginToolbarItemInfo item) => item.Surface == PluginToolbarSurface.Whiteboard
            ? BoardToolbarRegistry.RegisterPluginItem(item, autoAddToActiveConfig: false)
            : ToolbarRegistry.RegisterPluginItem(item, autoAddToActiveConfig: false);

        private static void UnregisterTestItem(PluginToolbarItemInfo item)
        {
            if (item.Surface == PluginToolbarSurface.Whiteboard) BoardToolbarRegistry.UnregisterPluginItem(item.Id);
            else ToolbarRegistry.UnregisterPluginItem(item.Id);
        }

        private Task ReplacementBoardRules()
        {
            var panel = new StackPanel();
            var draw = new BoardToolbarComponentEntry { Id = "board.randomDraw", HidingRuleset = ToolbarRuleset.PPTOnly() };
            var timer = new BoardToolbarComponentEntry { Id = "board.timer", HidingRuleset = ToolbarRuleset.PPTOnly() };
            var group = new BoardToolbarGroupEntry { Id = "tools", Components = { draw, timer } };
            var layout = new BoardToolbarLayoutSettings
            {
                Areas = { new BoardToolbarAreaEntry { Id = "center", Groups = { group } } }
            };
            var item = new PluginToolbarItemInfo
            {
                Id = "test.board.draw", Surface = PluginToolbarSurface.Whiteboard,
                ViewFactory = () => new Button(), ReplacesBuiltinItemIds = { draw.Id }
            };
            bool originalMode = _window.IsInPPTPresentationMode;
            try
            {
                _window.IsInPPTPresentationMode = false;
                Check(RegisterTestItem(item), "could not replace board draw");
                BoardToolbarRegistry.RebuildToolbar(_window, null, panel, null, layout);
                var views = new[] { _window.FindView(item.Id), _window.FindView(timer.Id) };
                Check(views.All(view => view != null && panel.IsAncestorOf(view)), "missing board buttons");
                Check(views.All(view => view.Visibility == Visibility.Collapsed), "PPT-only buttons visible outside PPT");
                Check(!ReferenceEquals(views[0].GetValue(BoardToolbarRegistry.HidingRulesetProperty), draw.HidingRuleset)
                    && !ReferenceEquals(views[1].GetValue(BoardToolbarRegistry.HidingRulesetProperty), timer.HidingRuleset),
                    "rendered buttons share mutable rules with the original layout");
                foreach (bool presenting in new[] { true, false })
                {
                    _window.IsInPPTPresentationMode = presenting;
                    BoardToolbarRegistry.UpdateRuleVisibility(_window, views);
                    var expected = presenting ? Visibility.Visible : Visibility.Collapsed;
                    Check(views.All(view => view.Visibility == expected) && panel.Children[0].Visibility == expected,
                        "board buttons or group ignored PPT mode change");
                }
                Check(draw.Id == "board.randomDraw" && draw.HidingRuleset != null && timer.HidingRuleset != null,
                    "replacement modified board layout");
            }
            finally
            {
                _window.IsInPPTPresentationMode = originalMode;
                UnregisterTestItem(item);
                _window.RebuildBoardToolbar();
            }
            return Task.CompletedTask;
        }

        private static Task ReplacementTargets()
        {
            foreach (var surface in new[] { PluginToolbarSurface.Floating, PluginToolbarSurface.Whiteboard })
            {
                bool board = surface == PluginToolbarSurface.Whiteboard;
                string prefix = board ? "board." : "builtin.";
                string Lookup(string id) => board ? BoardToolbarRegistry.GetPluginReplacementItemId(id)
                    : ToolbarRegistry.GetPluginReplacementItemId(id);
                var other = new PluginToolbarItemInfo { Id = prefix + "test.other", Surface = surface, ViewFactory = () => new Button() };
                var item = new PluginToolbarItemInfo { Id = "test.replace", Surface = surface, ViewFactory = () => new Button() };
                try
                {
                    Check(RegisterTestItem(other), "could not register ordinary item");
                    foreach (string invalid in new[] { other.Id, prefix + "missing", board ? "builtin.timer" : "board.timer",
                                 board ? "builtin.quickDrawFloatingButton" : "builtin.group" })
                    {
                        item.ReplacesBuiltinItemIds = new() { prefix + "timer", invalid };
                        Check(!RegisterTestItem(item) && Lookup(prefix + "timer") == null && Lookup(invalid) == null,
                            $"accepted invalid target {invalid}");
                    }
                    item.ReplacesBuiltinItemIds = new() { prefix + "TIMER" };
                    if (!board) item.ReplacesBuiltinItemIds.Add("builtin.quickDrawFloatingButton");
                    Check(RegisterTestItem(item), "rejected valid targets");
                    item.ReplacesBuiltinItemIds.Clear();
                    item.ReplacesBuiltinItemIds.Add(other.Id);
                    other.ReplacesBuiltinItemIds.Add(prefix + "save");
                    Check(Lookup(prefix + "timer") == item.Id && Lookup(other.Id) == null && Lookup(prefix + "save") == null,
                        "registered targets changed with caller-owned list");
                    if (!board) Check(Lookup("builtin.quickDrawFloatingButton") == item.Id, "missing floating quick draw");
                    UnregisterTestItem(item);
                    item.ReplacesBuiltinItemIds = new() { prefix + "timer" };
                    Check(RegisterTestItem(item), "could not reuse target after unregister");
                }
                finally
                {
                    UnregisterTestItem(item);
                    UnregisterTestItem(other);
                }
            }
            return Task.CompletedTask;
        }

        private Task ReplacementMenus()
        {
            var floating = ToolsMenuRegistry.LoadFloatingBarConfig();
            var board = ToolsMenuRegistry.LoadBoardConfig();
            var ids = ToolsMenuRegistry.AllItems.Select(item => item.Id).ToList();
            var layout = new ToolsMenuLayoutSettings { FloatingBarItems = ids, BoardItems = ids };
            var items = new List<PluginToolbarItemInfo>();
            try
            {
                ToolsMenuRegistry.SaveFloatingBarConfig(layout);
                ToolsMenuRegistry.SaveBoardConfig(layout);
                foreach (bool whiteboard in new[] { false, true })
                {
                    var created = new List<Button>();
                    foreach (string id in ids.Where(id => id != "singleDraw"))
                    {
                        string prefix = whiteboard ? "board." : "builtin.";
                        var item = new PluginToolbarItemInfo
                        {
                            Id = "test." + prefix + id,
                            Surface = whiteboard ? PluginToolbarSurface.Whiteboard : PluginToolbarSurface.Floating,
                            ReplacesBuiltinItemIds = { whiteboard && id == "shapeDraw" ? "board.shape" : prefix + id },
                            ViewFactory = () => new Button(),
                            ReplacementViewFactory = surface =>
                            {
                                Check(surface == PluginToolbarReplacementSurface.ToolsMenu, "wrong replacement surface");
                                var button = new Button { Content = id };
                                created.Add(button);
                                return button;
                            }
                        };
                        if (id == "randomDraw") item.ReplacesBuiltinItemIds.Add(prefix + "singleDraw");
                        items.Add(item);
                        Check(RegisterTestItem(item), $"could not register {item.Id}");
                    }
                    ToolsPopupContent menu = whiteboard ? _window.BoardToolsPopupContent : _window.MainToolsPopupContent;
                    if (whiteboard) _window.BoardToolsPopupContent.ApplyMenuLayout();
                    else _window.MainToolsPopupContent.ApplyMenuLayout();
                    Check(created.Select(button => (string)button.Content).SequenceEqual(ids.Where(id => id != "singleDraw"))
                        && created.All(button => button.Parent is Panel), $"{menu.GetType().Name} skipped or duplicated a replacement");
                    Check(ids.All(id => menu.GetButtonByItemId(id).Visibility == Visibility.Collapsed), "native button still visible");
                }
            }
            finally
            {
                foreach (var item in items) UnregisterTestItem(item);
                ToolsMenuRegistry.SaveFloatingBarConfig(floating);
                ToolsMenuRegistry.SaveBoardConfig(board);
                _window.MainToolsPopupContent.ApplyMenuLayout();
                _window.BoardToolsPopupContent.ApplyMenuLayout();
            }
            Check(_window.MainToolsPopupContent.TimerBtn.Visibility == Visibility.Visible &&
                _window.BoardToolsPopupContent.TimerBtn.Visibility == Visibility.Visible, "native timer did not return");
            return Task.CompletedTask;
        }

        private async Task ReplacementPopups()
        {
            if (_window.GetPopupManager() == null) _window.InitializePopupManager();
            var manager = _window.GetPopupManager();
            var registered = (List<Popup>)typeof(PopupManagerHelper)
                .GetField("_registeredPopups", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manager);
            foreach (bool board in new[] { false, true })
            {
                FrameworkElement trigger = null;
                var item = new PluginToolbarItemInfo
                {
                    Id = "test.popup", Surface = board ? PluginToolbarSurface.Whiteboard : PluginToolbarSurface.Floating,
                    ViewFactory = () => trigger = board ? new BoardToolbarButton() : new ToolbarImageButton(),
                    PopupContentFactory = () => new Button { Content = "plugin" },
                    ReplacesBuiltinItemIds = { board ? "board.randomDraw" : "builtin.randomDraw" }
                };
                string name = board ? "BoardPluginPopup_test_popup" : "PluginPopup_test_popup";
                var menu = board ? _window.BoardBorderToolsPopup : _window.BorderTools;
                void ApplyLayout()
                {
                    if (board) _window.BoardToolsPopupContent.ApplyMenuLayout();
                    else _window.MainToolsPopupContent.ApplyMenuLayout();
                }
                try
                {
                    Check(RegisterTestItem(item), "could not register popup item");
                    foreach (string action in new[] { "close", "reopen", "dismiss", "unregister" })
                    {
                        if (action != "reopen") ApplyLayout();
                        AnimationsHelper.ShowPopupWithSlideAndFade(menu);
                        await Until($"{name} menu ready for {action}", () => menu.IsOpen && trigger?.IsVisible == true);
                        var active = registered.Where(candidate => candidate.Name == name).ToArray();
                        Check(active.Length == 1, $"{name} has {active.Length} registrations on {action}, expected one");
                        var popup = active[0];
                        bool openPlugin = action is "dismiss" or "unregister";
                        if (openPlugin) MouseUp(trigger);
                        else _window.CloseAllPopups();
                        await Until($"{name} menu closed on {action}", () => !menu.IsOpen && !trigger.IsLoaded);
                        if (openPlugin)
                        {
                            Check(popup.IsOpen && registered.Contains(popup), $"closing menu lost {name}");
                            if (action == "dismiss") manager.CloseAllRegisteredPopups(animate: false);
                            else UnregisterTestItem(item);
                            Check(!popup.IsOpen, "host failed to dismiss plugin popup");
                        }
                        await Until($"{name} released after {action}", () => !registered.Contains(popup));
                        // IsOpen 先于 WPF 的 Closed 事件改变，等旧窗口销毁后再复用同一个菜单。
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    }
                }
                finally
                {
                    menu.IsOpen = false;
                    manager.CloseAllRegisteredPopups(animate: false);
                    UnregisterTestItem(item);
                    ApplyLayout();
                }
            }
        }
    }
}
