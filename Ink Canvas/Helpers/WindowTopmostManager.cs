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
        private static readonly HashSet<IntPtr> MainWindowUnderlayHandles = new HashSet<IntPtr>();
        private static readonly Dictionary<Window, IntPtr> ExcludedWindowHandles = new Dictionary<Window, IntPtr>();
        private static readonly object SyncRoot = new object();
        private static ZOrderWatcher _zOrderWatcher;
        private static Window _mainWindow;
        private static Action _companionZOrderSynchronizer;
        private static bool _synchronizingCompanionZOrder;
        private static bool _applyingZOrderCore;
        private static bool _windowAutoRegistrationHandlerInstalled;
        private static bool _managerInitialized;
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
                    _managerInitialized = true;
                    _mainWindowTopmostEnabled = SettingsManager.Settings.Advanced.IsAlwaysOnTop;
                    EnsureZOrderWatcher();
                    EnsureWindowAutoRegistrationHandler();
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
                    _companionZOrderSynchronizer = null;
                    _synchronizingCompanionZOrder = false;
                    _applyingZOrderCore = false;
                    _topmostMaintenanceEnabled = false;
                    _mainWindowTopmostEnabled = false;
                    _isPaused = false;
                    _managerInitialized = false;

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
                    MainWindowUnderlayHandles.Clear();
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

        /// <summary>
        /// 注册主窗口下方的原生合成窗。它必须与主窗同处一个 Topmost 层并紧贴主窗下方，
        /// 不能被当成普通 Popup 抬到主窗上面。
        /// </summary>
        public static void RegisterMainWindowUnderlay(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    MainWindowUnderlayHandles.Add(handle);
                    ExcludedHandles.Add(handle);
                    if (_mainWindowTopmostEnabled || _topmostMaintenanceEnabled)
                        ApplyZOrderCore();
                }
            });
        }

        public static void UnregisterMainWindowUnderlay(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;

            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    MainWindowUnderlayHandles.Remove(handle);
                    ExcludedHandles.Remove(handle);
                }
            });
        }

        internal static IntPtr[] GetMainWindowUnderlayHandles()
        {
            lock (SyncRoot)
            {
                return MainWindowUnderlayHandles.ToArray();
            }
        }

        internal static bool IsAboveAllMainWindowUnderlays(HWND upper)
        {
            if (upper == HWND.Null)
                return true;

            lock (SyncRoot)
            {
                foreach (IntPtr underlay in MainWindowUnderlayHandles)
                {
                    if (!NativeWindowHelper.IsWindowReady(underlay))
                        continue;
                    if (!IsWindowAbove(upper, new HWND(underlay)))
                        return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 排除窗（浮动工具栏、侧栏等）自己负责窗口外观，但重排时机仍由中央管理器统一同步，
        /// 避免管理器刚把主窗抬高、下一帧才由伴随窗的异步看门狗补回来，形成一次 Z 序闪动。
        /// </summary>
        public static void RegisterCompanionZOrderSynchronizer(Action synchronizer)
        {
            if (synchronizer == null) return;
            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    _companionZOrderSynchronizer = synchronizer;
                }
            });
        }

        public static void UnregisterCompanionZOrderSynchronizer(Action synchronizer)
        {
            if (synchronizer == null) return;
            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    if (ReferenceEquals(_companionZOrderSynchronizer, synchronizer))
                        _companionZOrderSynchronizer = null;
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

            if (_mainWindowTopmostEnabled)
            {
                foreach (IntPtr underlay in MainWindowUnderlayHandles)
                {
                    if (NativeWindowHelper.IsWindowReady(underlay)
                        && !IsTopmostApplied(underlay))
                    {
                        return true;
                    }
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

        private static void EnsureWindowAutoRegistrationHandler()
        {
            if (_windowAutoRegistrationHandlerInstalled)
                return;
            _windowAutoRegistrationHandlerInstalled = true;
            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler(Window_AutoLoaded));
        }

        private static void Window_AutoLoaded(object sender, RoutedEventArgs e)
        {
            if (!_managerInitialized)
                return;
            if (sender is not Window window || IsWindowExcluded(window))
                return;

            lock (SyncRoot)
            {
                if (ManagedWindows.Any(w => ReferenceEquals(w.Window, window)))
                    return;
            }
            RegisterWindow(
                window,
                window == _mainWindow || window == Application.Current?.MainWindow);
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
            if (sender is Window window)
                HandleWindowActivated(window);
        }

        internal static void HandleWindowActivated(Window window)
        {
            if (window == null) return;
            if (IsWindowExcluded(window)) return;

            lock (SyncRoot)
            {
                bool activatingMainWindow = ReferenceEquals(window, _mainWindow);
                var managedWindow = ManagedWindows.FirstOrDefault(w => w.Window == window);
                if (managedWindow != null)
                {
                    managedWindow.ZOrder = ++_zOrderSeed;
                    activatingMainWindow |= managedWindow.IsMainWindow;
                    // 主窗激活时不清 AppliedTopmost，避免额外的 WPF Topmost 状态切换；
                    // 但下面仍会对根窗口执行 owner 链联动的 Z 序归位，让工具栏同步回到上方。
                    // 子窗口按激活顺序提升，保证最后点击的弹窗在同类窗口最上面。
                    if (!managedWindow.IsMainWindow)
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
                    // 主窗被系统激活时可能已经暂时抬到 owned 工具栏上方；在同一次 UI
                    // 回调里对根窗口归位，保留 Win32 owner 链联动，不再等下一帧补修。
                    ApplyZOrderCore(
                        forceRaiseChildren: true,
                        forceRaiseMain: activatingMainWindow);
                }
            }
        }

        /// <summary>
        /// 系统激活或窗口消息发现根窗口越过 owned 工具栏时，同步恢复整组层序。
        /// 返回 false 表示当前管理器未启用，由调用方走自己的伴随窗兜底。
        /// </summary>
        internal static bool RestoreMainWindowZOrder(bool ownershipChanged = false)
        {
            bool applied = false;
            RunOnDispatcher(() =>
            {
                lock (SyncRoot)
                {
                    if (_isPaused
                        || (!_mainWindowTopmostEnabled && !_topmostMaintenanceEnabled))
                        return;

                    if (_applyingZOrderCore)
                    {
                        applied = true;
                        return;
                    }

                    ApplyZOrderCore(
                        forceRaiseChildren: true,
                        forceRaiseMain: true,
                        rootOwnershipChanged: ownershipChanged);
                    applied = true;
                }
            });
            return applied;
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
            if (handle != IntPtr.Zero
                && (ExcludedHandles.Contains(handle) || IsHandleExcluded(handle)))
            {
                return;
            }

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

        private static void ApplyZOrderCore(
            bool forceRaiseChildren = false,
            bool forceRaiseMain = false,
            bool rootOwnershipChanged = false)
        {
            if (_applyingZOrderCore)
                return;

            _applyingZOrderCore = true;
            try
            {
                ApplyZOrderCoreImpl(forceRaiseChildren, forceRaiseMain, rootOwnershipChanged);
            }
            finally
            {
                _applyingZOrderCore = false;
            }
        }

        private static void ApplyZOrderCoreImpl(
            bool forceRaiseChildren,
            bool forceRaiseMain,
            bool rootOwnershipChanged)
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
                    bool bandChanged = !IsTopmostApplied(mainWindow.Handle);
                    bool taskbarAbove = NativeWindowHelper.IsTaskbarAboveWindow(mainWindow.Handle);
                    if (forceRaiseMain
                        || !mainWindow.AppliedTopmost
                        || bandChanged
                        || taskbarAbove)
                    {
                        if (!mainWindow.Window.Topmost)
                            mainWindow.Window.Topmost = true;

                        NativeWindowHelper.SetRootWindowBand(
                            mainWindow.Handle,
                            topmost: true,
                            settleOwnerChain: NativeWindowHelper.RootBandChangeNeedsSettle(
                                bandChanged,
                                rootOwnershipChanged));
                        mainWindow.AppliedTopmost = true;
                    }
                }

                // 2) 原生下层窗与主窗保持同一 Topmost 层，并始终紧贴主窗下方
                PositionMainWindowUnderlays(topmost: true);

                // 3) 白板等主窗口覆盖层紧随主窗口，保持在画布背景之上、子窗口/Popup 之下
                bool raisedMainOverlays = RaiseMainWindowOverlays(topmost: true);

                // 4) 子窗口按 ZOrder 升序设为 TOPMOST（后打开的 ZOrder 更大，排在 TOPMOST 队列更高位）
                bool raiseChildren = forceRaiseChildren || raisedMainOverlays;
                foreach (var childWindow in childWindows)
                {
                    if (raiseChildren
                        || !childWindow.AppliedTopmost
                        || !IsTopmostApplied(childWindow.Handle))
                    {
                        childWindow.Window.Topmost = true;
                        NativeWindowHelper.SetTopmost(childWindow.Handle);
                        childWindow.AppliedTopmost = true;
                    }
                }

                // 5) 排除窗（工具栏/侧栏等）紧跟主窗和受管子窗同步重排；仍然在本次调用内完成
                SynchronizeCompanionLayersCore();

                // 6) 最后只提升真正的 WPF Popup（如 ComboBox 下拉）
                BoostPopupWindowsAboveChildren();
            }
            else
            {
                if (mainWindow != null && NativeWindowHelper.IsWindowReady(mainWindow.Handle))
                {
                    bool bandChanged = IsTopmostApplied(mainWindow.Handle);
                    if (mainWindow.AppliedTopmost || mainWindow.Window.Topmost || bandChanged)
                    {
                        if (mainWindow.Window.Topmost)
                            mainWindow.Window.Topmost = false;

                        NativeWindowHelper.SetRootWindowBand(
                            mainWindow.Handle,
                            topmost: false,
                            settleOwnerChain: NativeWindowHelper.RootBandChangeNeedsSettle(
                                bandChanged,
                                rootOwnershipChanged));
                        mainWindow.AppliedTopmost = false;
                    }
                }

                ReleaseManagedChildTopmostCore();
                RaiseMainWindowOverlays(topmost: false);
                PositionMainWindowUnderlays(topmost: false);
                SynchronizeCompanionLayersCore();
            }
        }

        private static void PositionMainWindowUnderlays(bool topmost)
        {
            if (MainWindowUnderlayHandles.Count == 0)
                return;

            IntPtr mainHandle = IntPtr.Zero;
            if (_mainWindow != null)
            {
                IntPtr candidate = new WindowInteropHelper(_mainWindow).Handle;
                if (NativeWindowHelper.IsWindowReady(candidate))
                    mainHandle = candidate;
            }
            foreach (IntPtr underlay in MainWindowUnderlayHandles)
            {
                if (!NativeWindowHelper.IsWindowReady(underlay))
                    continue;

                bool underlayTopmost = IsTopmostApplied(underlay);
                if (topmost && !underlayTopmost)
                {
                    PInvoke.SetWindowPos(
                        new HWND(underlay),
                        new HWND(NativeWindowHelper.HWND_TOPMOST),
                        0, 0, 0, 0,
                        SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                        | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                        | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                        | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
                }
                else if (!topmost && underlayTopmost)
                {
                    PInvoke.SetWindowPos(
                        new HWND(underlay),
                        new HWND(NativeWindowHelper.HWND_NOTOPMOST),
                        0, 0, 0, 0,
                        SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                        | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                        | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                        | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
                }

                if (mainHandle != IntPtr.Zero)
                {
                    // hWndInsertAfter=主窗：原生层插到主窗正下方，而不是被 Popup 提升流程拉到最上面。
                    PInvoke.SetWindowPos(
                        new HWND(underlay),
                        new HWND(mainHandle),
                        0, 0, 0, 0,
                        SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                        | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                        | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
                        | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
                }
            }
        }

        private static void SynchronizeCompanionLayersCore()
        {
            var synchronizer = _companionZOrderSynchronizer;
            if (synchronizer == null || _synchronizingCompanionZOrder)
                return;

            _synchronizingCompanionZOrder = true;
            try
            {
                synchronizer();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Window] 伴随窗 Z 序同步失败: {ex.Message}",
                    LogHelper.LogType.Warning);
            }
            finally
            {
                _synchronizingCompanionZOrder = false;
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
        /// 只提升同线程中真正的 WPF PopupRoot HWND（菜单、ComboBox 下拉等）到 TOPMOST 最顶层。
        /// 原生覆盖层、DComp 下垫层和已排除的伴随窗不能混进来。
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
                    if (!IsWpfPopupWindow(hWnd)) return true;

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
        /// 只有真正的 WPF PopupRoot 才是临时菜单/下拉框。未纳管的原生覆盖窗、
        /// 输入法窗、DComp 下层窗和工具覆盖窗不能被当成 Popup 无条件抬到最上面。
        /// </summary>
        private static bool IsWpfPopupWindow(IntPtr handle)
        {
            try
            {
                HwndSource source = HwndSource.FromHwnd(handle);
                if (source?.RootVisual == null)
                    return false;
                return string.Equals(
                    source.RootVisual.GetType().FullName,
                    "System.Windows.Controls.Primitives.PopupRoot",
                    StringComparison.Ordinal);
            }
            catch
            {
                return false;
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

            foreach (IntPtr handle in MainWindowUnderlayHandles
                         .Where(h => h == IntPtr.Zero || !PInvoke.IsWindow(new HWND(h)))
                         .ToList())
            {
                MainWindowUnderlayHandles.Remove(handle);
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
