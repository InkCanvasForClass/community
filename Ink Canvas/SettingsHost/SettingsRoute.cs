using System;
using System.Windows;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews;

namespace Ink_Canvas.SettingsHost
{
    /// <summary>
    /// 设置窗口的唯一入口。所有打开/复用设置窗口的调用点都经过这里，
    /// 使"设置界面由哪个窗口实现"成为可替换的细节（<see cref="HostFactory"/> 可替换为测试或预览实现）。
    /// 两个壳并存期可通过 <see cref="HostFactory"/> 切换新壳，拆除旧壳时只需删掉旧默认工厂。
    /// </summary>
    public static class SettingsRoute
    {
        private static Func<ISettingsPageHost> _hostFactory = () => new HandySettingsWindow();

/// <summary>当前打开中的设置窗口；未打开时为 null。</summary>
        public static ISettingsPageHost Current { get; private set; }

        /// <summary>创建设置窗口的工厂，默认为 HandyControls 新壳。</summary>
        public static Func<ISettingsPageHost> HostFactory
        {
            get => _hostFactory;
            set => _hostFactory = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>取当前打开中的设置窗口；不存在则返回 false。</summary>
        public static bool TryGetOpen(out ISettingsPageHost host)
        {
            var current = Current;
            if (current != null && current.HostWindow != null && current.HostWindow.IsLoaded)
            {
                host = current;
                return true;
            }

            host = FindOpenHost();
            Current = host;
            return host != null;
        }

        /// <summary>把已打开的设置窗口带到前台（最小化时先还原），未打开则不做任何事。</summary>
        public static bool ActivateIfOpen()
        {
            if (!TryGetOpen(out var host)) return false;
            BringToFront(host.HostWindow);
            return true;
        }

        /// <summary>
        /// 打开设置窗口并导航到指定页；已打开时复用现有窗口。
        /// </summary>
        /// <param name="pageTag">目标页面 tag；为 null 时走壳的默认页。</param>
        /// <param name="settingKey">需要高亮的设置项 key。</param>
        /// <param name="owner">新窗口的 Owner（复用时忽略）。</param>
        /// <param name="topmost">新窗口的 Topmost（复用时同样会应用）。</param>
        public static ISettingsPageHost Open(string pageTag = null, string settingKey = null, Window owner = null, bool? topmost = null)
        {
            ISettingsPageHost host;
            var isNew = false;

            if (TryGetOpen(out var existing))
            {
                host = existing;
            }
            else
            {
                host = HostFactory();
                isNew = true;

                if (host.HostWindow == null)
                {
                    throw new InvalidOperationException("设置窗口工厂返回的宿主缺少 HostWindow。");
                }

                if (owner != null) host.HostWindow.Owner = owner;
                if (topmost.HasValue) host.HostWindow.Topmost = topmost.Value;

                // 深链接/指定页打开时必须抑制壳在 Loaded 中的默认导航，避免覆盖目标页。
                if (!string.IsNullOrEmpty(pageTag) || !string.IsNullOrEmpty(settingKey))
                {
                    host.SuppressInitialNavigation = true;
                }

                host.HostWindow.Closed += OnHostWindowClosed;
                Current = host;

                try
                {
                    host.HostWindow.Show();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Settings] 打开设置窗口失败: {ex}", LogHelper.LogType.Error);
                    Current = null;
                    host.HostWindow.Closed -= OnHostWindowClosed;
                    throw;
                }
            }

            if (!isNew)
            {
                if (topmost.HasValue) host.HostWindow.Topmost = topmost.Value;
                BringToFront(host.HostWindow);
            }

            if (!string.IsNullOrEmpty(pageTag))
            {
                host.NavigateToPage(pageTag);
                host.SelectNavigationItem(pageTag);
            }

            if (!string.IsNullOrEmpty(settingKey))
            {
                host.SetPendingHighlightKey(settingKey);
            }

            return host;
        }

        private static ISettingsPageHost FindOpenHost()
        {
            var app = Application.Current;
            if (app == null) return null;

            foreach (Window window in app.Windows)
            {
                if (window is ISettingsPageHost candidate && window.IsLoaded)
                {
                    return candidate;
                }
            }

            return null;
        }

        private static void BringToFront(Window window)
        {
            if (window == null) return;
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            window.Focus();
        }

        private static void OnHostWindowClosed(object sender, EventArgs e)
        {
            if (sender is Window window) window.Closed -= OnHostWindowClosed;

            if (sender is ISettingsPageHost host && ReferenceEquals(Current, host))
            {
                Current = null;
            }
        }
    }
}
