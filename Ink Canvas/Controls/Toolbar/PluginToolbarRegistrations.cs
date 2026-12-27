using Ink_Canvas.Helpers;
using Ink_Canvas.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace Ink_Canvas.Controls.Toolbar
{
    /// <summary>每个工具栏独立注册。替换关系以注册时验证过的 ID 为准，不能跟着插件的可变列表变化。</summary>
    internal sealed class PluginToolbarRegistrations
    {
        private readonly List<PluginToolbarItemInfo> _items = new();
        private readonly Dictionary<string, PluginToolbarItemInfo> _replacements = new(StringComparer.OrdinalIgnoreCase);
        private event Action<PluginToolbarItemInfo> Unregistered;

        public IReadOnlyList<PluginToolbarItemInfo> Items { get; }
        public bool HasReplacements => _replacements.Count != 0;

        public PluginToolbarRegistrations() => Items = _items.AsReadOnly();

        public PluginToolbarItemInfo FindReplacement(string id)
            => id != null && _replacements.TryGetValue(id, out var item) ? item : null;

        public bool TryRegister(PluginToolbarItemInfo item, IEnumerable<string> builtinIds, out bool replacesBuiltin)
        {
            replacesBuiltin = false;
            if (string.IsNullOrWhiteSpace(item?.Id)) return false;

            bool Reject(string reason)
            {
                LogHelper.WriteLogToFile($"工具栏插件项 [{item.Id}] 注册失败：{reason}", LogHelper.LogType.Warning);
                return false;
            }

            var builtins = builtinIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (builtins.Contains(item.Id) || _items.Any(other => string.Equals(other.Id, item.Id, StringComparison.OrdinalIgnoreCase)))
                return Reject("组件 ID 已存在");

            if (item.ReplacesBuiltinItemIds is { Count: > 0 })
            {
                if (item.ViewFactory == null) return Reject("替换组件未提供 ViewFactory");
                var targets = item.ReplacesBuiltinItemIds.ToArray();
                // 组合容器必须保留，子项仍可单独替换。
                builtins.Remove("builtin.group");
                foreach (string target in targets)
                {
                    if (!builtins.Contains(target)) return Reject($"[{target}] 不是当前工具栏可替换的内置项");
                    if (_replacements.TryGetValue(target, out var existing))
                        return Reject($"[{target}] 已由 [{existing.Id}] 替换");
                }

                // 所有目标都合法后才写入，避免一个无效 ID 占用其余入口。
                foreach (string target in targets) _replacements[target] = item;
                replacesBuiltin = true;
            }
            _items.Add(item);
            return true;
        }

        public bool Unregister(string id)
        {
            var item = _items.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
            if (item == null) return false;
            _items.Remove(item);
            foreach (string target in _replacements.Where(pair => pair.Value == item).Select(pair => pair.Key).ToArray())
                _replacements.Remove(target);
            Unregistered?.Invoke(item);
            return true;
        }

        public void BindPopup(PluginToolbarItemInfo item, FrameworkElement button, Popup popup,
            Func<FrameworkElement, MainWindow> resolveWindow, Func<MainWindow, Popup> getMenu)
        {
            PopupManagerHelper manager = null;

            void Release()
            {
                Unregistered -= OnUnregistered;
                popup.Closed -= OnClosed;
                manager?.UnregisterPopup(popup);
                manager = null;
            }

            void OnUnregistered(PluginToolbarItemInfo removed)
            {
                if (removed != item) return;
                void Close()
                {
                    Release();
                    // 白板插件可能在 Closed 回调中执行自己的代码，不能让它打断其他视图的清理。
                    try { popup.IsOpen = false; }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"关闭插件弹窗 [{item.Id}] 失败：{ex.Message}", LogHelper.LogType.Warning);
                    }
                }
                if (popup.Dispatcher.CheckAccess()) Close();
                else popup.Dispatcher.BeginInvoke(new Action(Close));
            }

            void OnClosed(object sender, EventArgs args)
            {
                if (!button.IsLoaded) Release();
            }

            button.Loaded += (_, _) =>
            {
                if (manager != null || !_items.Contains(item)) return;
                var window = resolveWindow(button);
                if (window == null) return;
                // 菜单里的按钮随菜单窗口一起销毁，插件弹窗要锚定在仍然存在的工具栏上。
                if (getMenu != null) popup.PlacementTarget = getMenu(window)?.PlacementTarget ?? window;
                manager = window.GetPopupManager();
                if (manager == null) return;
                manager.RegisterPopup(popup);
                popup.Closed += OnClosed;
                Unregistered += OnUnregistered;
            };
            button.Unloaded += (_, _) =>
            {
                // 点击菜单中的插件按钮会先收起菜单。插件弹窗仍需由宿主管理，等它关闭再释放。
                if (!popup.IsOpen) Release();
            };
        }
    }
}
