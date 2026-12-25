using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 窗口置顶中央管理器。
    /// 所有窗口的置顶状态由此类统一管理，子窗口不再自行调用 Win32 API 置顶。
    /// </summary>
    public static class WindowTopmostManager
    {
        private static readonly List<ManagedWindow> ManagedWindows = new List<ManagedWindow>();
        /// <summary>自己维护层级、不参与自动置顶管理的窗口（如浮动工具栏窗口）。</summary>
        private static readonly HashSet<Window> ExcludedWindows = new HashSet<Window>();
        private static readonly HashSet<IntPtr> ExcludedHandles = new HashSet<IntPtr>();
        private static readonly HashSet<IntPtr> MainWindowOverlayHandles = new HashSet<IntPtr>();
        private static readonly Dictionary<Window, IntPtr> ExcludedWindowHandles = new Dictionary<Window, IntPtr>();
        private static readonly object SyncRoot = new object();
        private static ZOrderWatcher _zOrderWatcher;
        private static Window _mainWindow;
        private static bool _isPaused;
        private static bool _mainWindowTopmostEnabled;
        private static bool _topmostMaintenanceEnabled;
        private static long _zOrderSeed;

        private sealed class ManagedWindow
        {
            public Window Window { get; set; }
            public IntPtr Handle { get; set; }
            public bool IsMainWindow { get; set; }
            public bool InitialTopmost { get; set; }
            public bool AppliedTopmost { get; set; }
            public long ZOrder { get; set; }
        }

        public static void Initialize(Window mainWindow, bool skipScan = false)
        {
            if (mainWindow == null || Application.Current == null) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    _mainWindow = mainWindow;
                    _mainWindowTopmostEnabled = SettingsManager.Settings.Advanced.IsAlwaysOnTop;
                    EnsureZOrderWatcher();
                }

                RegisterWindow(mainWindow, true);
                if (!skipScan)
                {
                    ScanOpenWindows();
                }
                StartWatcher();
                LogHelper.WriteLogToFile(
                    $"[Window] 置顶管理器已初始化: 主窗口置顶={_mainWindowTopmostEnabled}, 扫描现有窗口={!skipScan}",
                    LogHelper.LogType.Info);
            });
        }

        public static void Shutdown()
        {
            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    _zOrderWatcher?.Dispose();
                    _zOrderWatcher = null;
                    _topmostMaintenanceEnabled = false;
                    _mainWindowTopmostEnabled = false;
                    _isPaused = false;

                    foreach (var managedWindow in ManagedWindows.ToList())
                    {
                        DetachWindowEvents(managedWindow.Window);
                    }

                    foreach (var excluded in ExcludedWindows.ToList())
                    {
                        if (excluded != null)
                        {
                            excluded.Closed -= ExcludedWindow_Closed;
                        }
                    }
                    ExcludedWindows.Clear();
                    ExcludedHandles.Clear();
                    MainWindowOverlayHandles.Clear();
                    ExcludedWindowHandles.Clear();

                    ManagedWindows.Clear();
                    _mainWindow = null;
                    LogHelper.WriteLogToFile("[Window] 置顶管理器已关闭，托管窗口已全部解绑", LogHelper.LogType.Info);
                }
            });
        }

        public static void ApplyMainWindowTopmost(Window mainWindow, bool isTopmost)
        {
            if (mainWindow == null) return;

            RunOnDispatcher(() =>
            {
                Initialize(mainWindow);

                lock (SyncRoot)
                {
                    _mainWindow = mainWindow;
                    _mainWindowTopmostEnabled = isTopmost;
                    RegisterWindowCore(mainWindow, true);
                    ApplyZOrderCore();
                }
            });
        }

        public static void StartTopmostMaintenance(Window mainWindow)
        {
            if (mainWindow == null) return;

            RunOnDispatcher(() =>
            {
                Initialize(mainWindow);

                lock (SyncRoot)
                {
                    _topmostMaintenanceEnabled = true;
                    _isPaused = false;
                    StartWatcher();
                    ApplyZOrderCore();
                }
            });
        }

        public static void StopTopmostMaintenance()
        {
            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    _topmostMaintenanceEnabled = false;
                    _isPaused = false;
                    ApplyZOrderCore();
                }
            });
        }

        public static void PauseTopmostMaintenance()
        {
            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    _isPaused = true;
                }
            });
        }

        public static void ResumeTopmostMaintenance(Window mainWindow)
        {
            if (mainWindow == null) return;

            RunOnDispatcher(() =>
            {
                Initialize(mainWindow);

                lock (SyncRoot)
                {
                    _isPaused = false;
                    StartWatcher();
                    ApplyZOrderCore();
                }
            });
        }

        public static void RegisterWindow(Window window, bool isMainWindow = false)
        {
            if (window == null) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    RegisterWindowCore(window, isMainWindow || window == _mainWindow || window == Application.Current?.MainWindow);
                    ApplyZOrderCore();
                }
            });
        }

        public static void UnregisterWindow(Window window)
        {
            if (window == null) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    UnregisterWindowCore(window);
                    ApplyZOrderCore();
                }
            });
        }

        /// <summary>
        /// 把窗口排除在自动置顶管理之外。
        /// 适用于自己跟随所属窗口维护层级的窗口（如浮动工具栏窗口）：
        /// 交给这里管理的话，主窗口每次激活重新置顶都会把它压到下面。
        /// </summary>
        public static void ExcludeWindow(Window window)
        {
            if (window == null) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    var handle = new WindowInteropHelper(window).Handle;
                    TrackExcludedWindowLocked(window, handle);
                    UnregisterWindowCore(window);
                    ApplyZOrderCore();
                }
            });
        }

        public static void ExcludeWindow(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    ExcludedHandles.Add(handle);
                    var managed = ManagedWindows.FirstOrDefault(w => w.Handle == handle);
                    if (managed != null)
                    {
                        UnregisterWindowCore(managed.Window);
                    }
                    ApplyZOrderCore();
                }
            });
        }

        public static void UnexcludeWindow(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    ExcludedHandles.Remove(handle);
                }
            });
        }

        /// <summary>
        /// 注册主窗口上方的原生覆盖层（如白板 GPU 交换链）。
        /// 它必须始终高于主窗口，但不能被当成普通 Popup 最后提升，否则会盖住菜单。
        /// </summary>
        public static void RegisterMainWindowOverlay(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    MainWindowOverlayHandles.Add(handle);
                    ExcludedHandles.Add(handle);
                    ApplyZOrderCore();
                }
            });
        }

        public static void UnregisterMainWindowOverlay(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    MainWindowOverlayHandles.Remove(handle);
                    ExcludedHandles.Remove(handle);
                }
            });
        }

        public static void UnexcludeWindow(Window window)
        {
            if (window == null) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    window.Closed -= ExcludedWindow_Closed;
                    ExcludedWindows.Remove(window);
                    if (ExcludedWindowHandles.TryGetValue(window, out IntPtr handle))
                    {
                        ExcludedHandles.Remove(handle);
                        ExcludedWindowHandles.Remove(window);
                    }
                }
            });
        }

        private static bool IsWindowExcluded(Window window)
        {
            if (window == null) return false;
            if (ExcludedWindows.Contains(window)) return true;
            if (window.Tag is string tag && tag.Contains("ExcludeFromTopmostManager"))
            {
                var h = new WindowInteropHelper(window).Handle;
                TrackExcludedWindowLocked(window, h);
                return true;
            }
            return false;
        }

        private static bool IsHandleExcluded(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return false;
            if (ExcludedHandles.Contains(handle)) return true;
            foreach (var win in ExcludedWindows)
            {
                try
                {
                    if (new WindowInteropHelper(win).Handle == handle)
                    {
                        ExcludedHandles.Add(handle);
                        ExcludedWindowHandles[win] = handle;
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private static void MaintenanceTick()
        {
            try
            {
                lock (SyncRoot)
                {
                    if (_isPaused) return;
                    // 未启用置顶管理时，Z 序事件再密也没有需要维护的窗口。
                    if (!_mainWindowTopmostEnabled && !_topmostMaintenanceEnabled) return;

                    if (_mainWindowTopmostEnabled || _topmostMaintenanceEnabled)
                    {
                        // 仅当有窗口丢失 TOPMOST 状态时才重新应用（避免无意义的 Win32 调用导致 Z 序抖动）
                        if (HasAnyWindowLostTopmost())
                        {
                            ApplyZOrderCore();
                            PopupManagerHelper.NotifyTopmostMaintained();
                        }
                    }
                    else
                    {
                        ReleaseManagedChildTopmostCore();
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"窗口置顶管理出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 检查是否有已注册的窗口丢失了 TOPMOST 状态（被其他应用抢占）
        /// </summary>
        private static bool HasAnyWindowLostTopmost()
        {
            foreach (var w in ManagedWindows)
            {
                if (!NativeWindowHelper.IsWindowReady(w.Handle)) continue;

                if (w.IsMainWindow)
                {
                    if (_mainWindowTopmostEnabled &&
                        (!IsTopmostApplied(w.Handle) || NativeWindowHelper.IsTaskbarAboveWindow(w.Handle)))
                        return true;
                }
                else if (w.AppliedTopmost && !IsTopmostApplied(w.Handle))
                {
                    return true;
                }
            }
            return false;
        }

        private static void Window_SourceInitialized(object sender, EventArgs e)
        {
            if (sender is Window window)
            {
                if (IsWindowExcluded(window)) return;
                RegisterWindow(window, window == _mainWindow || window == Application.Current?.MainWindow);
            }
        }

        private static void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is Window window)
            {
                if (IsWindowExcluded(window)) return;
                RegisterWindow(window, window == _mainWindow || window == Application.Current?.MainWindow);
            }
        }

        private static void Window_Activated(object sender, EventArgs e)
        {
            if (sender is not Window window) return;
            if (IsWindowExcluded(window)) return;

            lock (SyncRoot)
            {
                var managedWindow = ManagedWindows.FirstOrDefault(w => w.Window == window);
                if (managedWindow != null)
                {
                    managedWindow.ZOrder = ++_zOrderSeed;
                    // 用户点击激活的窗口需要强制重新设置 Z 序（即使已处于 TOPMOST 状态）
                    managedWindow.AppliedTopmost = false;

                    // 若该窗口存在 Owned 子属窗口（如弹窗/对话框），一并提升其 ZOrder 保证永远在 Parent 之上
                    foreach (var owned in ManagedWindows.Where(w => w.Window != null && w.Window.Owner == window))
                    {
                        owned.ZOrder = ++_zOrderSeed;
                        owned.AppliedTopmost = false;
                    }
                }

                if (!_isPaused && (_mainWindowTopmostEnabled || _topmostMaintenanceEnabled))
                {
                    ApplyZOrderCore();
                }
            }
        }

        private static void Window_Closed(object sender, EventArgs e)
        {
            if (sender is not Window window) return;

            lock (SyncRoot)
            {
                ExcludedWindows.Remove(window);
                if (ExcludedWindowHandles.TryGetValue(window, out IntPtr handle))
                {
                    ExcludedHandles.Remove(handle);
                    ExcludedWindowHandles.Remove(window);
                }
            }

            UnregisterWindow(window);
        }

        private static void TrackExcludedWindowLocked(Window window, IntPtr handle)
        {
            if (window == null) return;

            ExcludedWindows.Add(window);
            if (handle != IntPtr.Zero)
            {
                ExcludedHandles.Add(handle);
                ExcludedWindowHandles[window] = handle;
            }
            window.Closed -= ExcludedWindow_Closed;
            window.Closed += ExcludedWindow_Closed;
        }

        private static void ExcludedWindow_Closed(object sender, EventArgs e)
        {
            if (sender is not Window window) return;
            window.Closed -= ExcludedWindow_Closed;

            lock (SyncRoot)
            {
                ExcludedWindows.Remove(window);
                if (ExcludedWindowHandles.TryGetValue(window, out IntPtr handle))
                {
                    ExcludedHandles.Remove(handle);
                    ExcludedWindowHandles.Remove(window);
                }
            }
        }

        private static void ScanOpenWindows()
        {
            lock (SyncRoot)
            {
                ScanOpenWindowsCore();
                ApplyZOrderCore();
            }
        }

        private static void ScanOpenWindowsCore()
        {
            if (Application.Current == null) return;

            foreach (Window window in Application.Current.Windows)
            {
                RegisterWindowCore(window, window == _mainWindow || window == Application.Current.MainWindow);
            }
        }

        private static void RegisterWindowCore(Window window, bool isMainWindow)
        {
            if (window == null) return;
            if (IsWindowExcluded(window)) return;

            var helper = new WindowInteropHelper(window);
            var handle = helper.Handle;

            var managedWindow = ManagedWindows.FirstOrDefault(w => w.Window == window);
            if (managedWindow == null && handle != IntPtr.Zero)
            {
                managedWindow = ManagedWindows.FirstOrDefault(w => w.Handle == handle);
            }

            if (managedWindow == null)
            {
                managedWindow = new ManagedWindow
                {
                    Window = window,
                    Handle = handle,
                    InitialTopmost = window.Topmost,
                    ZOrder = ++_zOrderSeed
                };
                ManagedWindows.Add(managedWindow);
            }

            managedWindow.Window = window;
            managedWindow.Handle = handle;
            managedWindow.IsMainWindow = isMainWindow;
            if (isMainWindow)
            {
                _mainWindow = window;
            }

            AttachWindowEvents(window);
        }

        private static void UnregisterWindowCore(Window window)
        {
            var managedWindow = ManagedWindows.FirstOrDefault(w => w.Window == window);
            if (managedWindow == null) return;

            DetachWindowEvents(window);
            ManagedWindows.Remove(managedWindow);

            if (managedWindow.IsMainWindow)
            {
                _mainWindow = null;
                _mainWindowTopmostEnabled = false;
                _topmostMaintenanceEnabled = false;
            }
        }

        private static void ApplyZOrderCore()
        {
            CleanupInvalidWindowsCore();

            var mainWindow = ManagedWindows.FirstOrDefault(w => w.IsMainWindow);

            long GetEffectiveZOrder(ManagedWindow mw)
            {
                long z = mw.ZOrder;
                var curr = mw.Window?.Owner;
                while (curr != null)
                {
                    var parentMw = ManagedWindows.FirstOrDefault(m => m.Window == curr);
                    if (parentMw != null)
                    {
                        z = Math.Max(z, parentMw.ZOrder + 1000000);
                        curr = parentMw.Window?.Owner;
                    }
                    else
                    {
                        break;
                    }
                }
                return z;
            }

            var childWindows = ManagedWindows
                .Where(w => !w.IsMainWindow && NativeWindowHelper.IsWindowReady(w.Handle))
                .OrderBy(GetEffectiveZOrder)
                .ToList();

            // Z序规范：主窗口先置顶，子窗口按打开顺序逐级覆盖（后打开的高于先打开的）
            if (_mainWindowTopmostEnabled || _topmostMaintenanceEnabled)
            {
                // 1) 主窗口先设为 TOPMOST
                if (mainWindow != null && NativeWindowHelper.IsWindowReady(mainWindow.Handle))
                {
                    if (!mainWindow.AppliedTopmost
                        || !IsTopmostApplied(mainWindow.Handle)
                        || NativeWindowHelper.IsTaskbarAboveWindow(mainWindow.Handle))
                    {
                        mainWindow.Window.Topmost = true;
                        NativeWindowHelper.SetTopmost(mainWindow.Handle);
                        mainWindow.AppliedTopmost = true;
                    }
                }

                // 2) 白板等主窗口覆盖层紧随主窗口，保持在画布背景之上、子窗口/Popup 之下
                bool raisedMainOverlays = RaiseMainWindowOverlays(topmost: true);

                // 3) 子窗口按 ZOrder 升序设为 TOPMOST（后打开的 ZOrder 更大，排在 TOPMOST 队列更高位）
                foreach (var childWindow in childWindows)
                {
                    if (raisedMainOverlays
                        || !childWindow.AppliedTopmost
                        || !IsTopmostApplied(childWindow.Handle))
                    {
                        childWindow.Window.Topmost = true;
                        NativeWindowHelper.SetTopmost(childWindow.Handle);
                        childWindow.AppliedTopmost = true;
                    }
                }

                // 4) 最后提升 Popup 窗口（如 ComboBox 下拉），确保它们在所有窗口之上
                BoostPopupWindowsAboveChildren();
            }
            else
            {
                if (mainWindow != null && NativeWindowHelper.IsWindowReady(mainWindow.Handle))
                {
                    if (mainWindow.AppliedTopmost || mainWindow.Window.Topmost)
                    {
                        mainWindow.Window.Topmost = false;
                        NativeWindowHelper.SetNotTopmost(mainWindow.Handle);
                        mainWindow.AppliedTopmost = false;
                    }
                }

                ReleaseManagedChildTopmostCore();
                RaiseMainWindowOverlays(topmost: false);
            }
        }

        private static bool RaiseMainWindowOverlays(bool topmost)
        {
            bool raised = false;
            foreach (IntPtr handle in MainWindowOverlayHandles)
            {
                if (!NativeWindowHelper.IsWindowReady(handle))
                    continue;

                IntPtr owner = PInvoke.GetWindow(new HWND(handle), GET_WINDOW_CMD.GW_OWNER);
                bool overlayTopmost = owner != IntPtr.Zero
                    ? IsTopmostApplied(owner)
                    : topmost;
                if (owner != IntPtr.Zero
                    && IsTopmostApplied(handle) == overlayTopmost
                    && IsWindowAbove(handle, owner))
                {
                    continue;
                }

                PInvoke.SetWindowPos(
                    new HWND(handle),
                    new HWND(overlayTopmost ? NativeWindowHelper.HWND_TOPMOST : IntPtr.Zero),
                    0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
                    SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                    SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                    SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
                raised = true;
            }
            return raised;
        }

        private static bool IsWindowAbove(IntPtr upper, IntPtr lower)
        {
            IntPtr current = lower;
            for (int i = 0; i < 4096; i++)
            {
                current = PInvoke.GetWindow(new HWND(current), GET_WINDOW_CMD.GW_HWNDPREV);
                if (current == IntPtr.Zero)
                    return false;
                if (current == upper)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 检查窗口当前是否已处于 TOPMOST 状态（避免重复调用 Win32 API 导致 Z 序抖动）
        /// </summary>
        private static bool IsTopmostApplied(IntPtr handle)
        {
            int exStyle = PInvoke.GetWindowLong(new HWND(handle), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            return (exStyle & NativeWindowHelper.WS_EX_TOPMOST) != 0;
        }

        /// <summary>
        /// 提升同线程中所有非 managed Window 的 HWND（如 WPF Popup/ComboBox 下拉）到 TOPMOST 最顶层。
        /// </summary>
        private static void BoostPopupWindowsAboveChildren()
        {
            try
            {
                var currentThreadId = PInvoke.GetCurrentThreadId();
                var popupHandles = new List<IntPtr>();

                PInvoke.EnumThreadWindows(currentThreadId, (hWnd, _) =>
                {
                    if (!NativeWindowHelper.IsWindowReady(hWnd)) return true;

                    if (IsHandleExcluded(hWnd)) return true;

                    var isManaged = ManagedWindows.Any(w => w.Handle == hWnd);
                    if (!isManaged)
                    {
                        if (Application.Current != null)
                        {
                            foreach (Window win in Application.Current.Windows)
                            {
                                try
                                {
                                    if (new WindowInteropHelper(win).Handle == hWnd && IsWindowExcluded(win))
                                    {
                                        ExcludedHandles.Add(hWnd);
                                        return true;
                                    }
                                }
                                catch { }
                            }
                        }

                        popupHandles.Add(hWnd);
                    }

                    return true;
                }, IntPtr.Zero);

                foreach (var hwnd in popupHandles)
                {
                    PInvoke.SetWindowPos(new HWND(hwnd), new HWND(NativeWindowHelper.HWND_TOPMOST), 0, 0, 0, 0,
                        SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"提升 Popup Z 序失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 被排除的窗口（如浮动工具栏）不参与 Popup 提升，
        /// 否则它在隐藏状态下会被 SWP_SHOWWINDOW 强行显示出来。
        /// </summary>
        private static bool IsExcludedHandle(IntPtr handle)
        {
            foreach (var window in ExcludedWindows)
            {
                if (window != null && new WindowInteropHelper(window).Handle == handle) return true;
            }

            return false;
        }

        private static void ReleaseManagedChildTopmostCore()
        {
            foreach (var childWindow in ManagedWindows.Where(w => !w.IsMainWindow && w.AppliedTopmost && !w.InitialTopmost).ToList())
            {
                if (NativeWindowHelper.IsWindowReady(childWindow.Handle))
                {
                    childWindow.Window.Topmost = false;
                    NativeWindowHelper.SetNotTopmost(childWindow.Handle);
                }

                childWindow.AppliedTopmost = false;
            }
        }

        private static void CleanupInvalidWindowsCore()
        {
            foreach (var managedWindow in ManagedWindows.Where(w => w.Handle != IntPtr.Zero && !PInvoke.IsWindow(new HWND(w.Handle))).ToList())
            {
                DetachWindowEvents(managedWindow.Window);
                ManagedWindows.Remove(managedWindow);
            }

            foreach (IntPtr handle in MainWindowOverlayHandles
                         .Where(h => h == IntPtr.Zero || !PInvoke.IsWindow(new HWND(h)))
                         .ToList())
            {
                MainWindowOverlayHandles.Remove(handle);
                ExcludedHandles.Remove(handle);
            }
        }

        private static void AttachWindowEvents(Window window)
        {
            window.SourceInitialized -= Window_SourceInitialized;
            window.Loaded -= Window_Loaded;
            window.Activated -= Window_Activated;
            window.Closed -= Window_Closed;

            window.SourceInitialized += Window_SourceInitialized;
            window.Loaded += Window_Loaded;
            window.Activated += Window_Activated;
            window.Closed += Window_Closed;
        }

        private static void DetachWindowEvents(Window window)
        {
            if (window == null) return;

            window.SourceInitialized -= Window_SourceInitialized;
            window.Loaded -= Window_Loaded;
            window.Activated -= Window_Activated;
            window.Closed -= Window_Closed;
        }

        private static void EnsureZOrderWatcher()
        {
            if (_zOrderWatcher != null) return;
            _zOrderWatcher = new ZOrderWatcher(Dispatcher.CurrentDispatcher, MaintenanceTick);
        }

        private static void StartWatcher()
        {
            EnsureZOrderWatcher();
            _zOrderWatcher.Start();
        }

        private static void RunOnDispatcher(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                dispatcher.Invoke(action);
            }
        }
    }
}
