using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;

namespace Ink_Canvas.Windows
{
    internal enum ChromeGlassMode
    {
        None,
        ShadowOnly,
        Complete
    }

    /// <summary>
    /// Central Win32/DWM window-chrome helper for HandyControls windows.
    /// Keeps WS_CAPTION / WS_THICKFRAME / WS_MINIMIZEBOX / WS_MAXIMIZEBOX for
    /// DWM minimize/restore animations and Aero Snap while stripping WS_SYSMENU
    /// and disabling non-client theme drawing so native caption buttons never
    /// appear alongside the custom WPF buttons on Windows 10 or Windows 11.
    /// </summary>
    internal static class HandyWindowChromeHelper
    {
        internal const int GWL_STYLE = -16;
        internal const int WS_SYSMENU = 0x00080000;
        internal const int WS_MINIMIZEBOX = 0x00020000;
        internal const int WS_MAXIMIZEBOX = 0x00010000;
        internal const int WS_CAPTION = 0x00C00000;
        internal const int WS_THICKFRAME = 0x00040000;

        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);
        private const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);
        private const int DWMWCP_ROUND = 2;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;

        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

        private const int WTA_NONCLIENT = 1;
        private const uint WTNCA_NODRAWCAPTION = 0x00000001;
        private const uint WTNCA_NODRAWICON = 0x00000002;
        private const uint WTNCA_NOSYSMENU = 0x00000004;
        private const uint WTNCA_NOMIRRORHELP = 0x00000008;
        private const uint WTNCA_ALL =
            WTNCA_NODRAWCAPTION | WTNCA_NODRAWICON | WTNCA_NOSYSMENU | WTNCA_NOMIRRORHELP;

        private const uint ABM_GETSTATE = 4;
        private const uint ABM_GETTASKBARPOS = 5;
        private const uint ABS_AUTOHIDE = 1;
        private const uint ABE_LEFT = 0;
        private const uint ABE_TOP = 1;
        private const uint ABE_RIGHT = 2;
        private const uint ABE_BOTTOM = 3;

        private static readonly Version Windows11MinVersion = new Version(10, 0, 22000);

        public static bool IsWindows11OrGreater =>
            Environment.OSVersion.Version >= Windows11MinVersion;

        [StructLayout(LayoutKind.Sequential)]
        private struct WTA_OPTIONS
        {
            public uint dwFlags;
            public uint dwMask;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public NativePoint Reserved;
            public NativePoint MaxSize;
            public NativePoint MaxPosition;
            public NativePoint MinTrackSize;
            public NativePoint MaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public int Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AppBarData
        {
            public int CbSize;
            public IntPtr HWnd;
            public uint UCallbackMessage;
            public uint UEdge;
            public NativeRect Rc;
            public IntPtr LParam;
        }

        private sealed class ChromeState
        {
            public bool Hooked;
            public bool ReapplyQueued;
            public EventHandler StateChangedHandler;
            public RoutedEventHandler LoadedHandler;
        }

        private static readonly ConditionalWeakTable<Window, ChromeState> States =
            new ConditionalWeakTable<Window, ChromeState>();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", ExactSpelling = true)]
        private static extern int SetWindowThemeAttribute(
            IntPtr hwnd, int attribute, ref WTA_OPTIONS options, uint size);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref NativeRect rect, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(
            IntPtr parentHandle, IntPtr childAfter, string className, string windowTitle);

        [DllImport("shell32.dll", CallingConvention = CallingConvention.StdCall)]
        private static extern UIntPtr SHAppBarMessage(uint message, ref AppBarData data);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowRgn(IntPtr hWnd, IntPtr hRgn);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowRgn(
            IntPtr hWnd, IntPtr hRgn, [MarshalAs(UnmanagedType.Bool)] bool bRedraw);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        public static int ComputeTargetWindowStyle(int currentStyle, ResizeMode resizeMode)
        {
            int target = currentStyle | WS_CAPTION;
            target &= ~WS_SYSMENU;

            switch (resizeMode)
            {
                case ResizeMode.CanResize:
                case ResizeMode.CanResizeWithGrip:
                    target |= WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
                    break;
                case ResizeMode.CanMinimize:
                    target |= WS_MINIMIZEBOX;
                    target &= ~(WS_THICKFRAME | WS_MAXIMIZEBOX);
                    break;
                case ResizeMode.NoResize:
                    target &= ~(WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
                    break;
            }

            return target;
        }

        public static ChromeGlassMode GetChromeGlassMode(bool backdropApplied, bool usesLegacyAccent)
        {
            if (backdropApplied && !usesLegacyAccent)
            {
                return ChromeGlassMode.Complete;
            }

            if (backdropApplied && usesLegacyAccent)
            {
                return ChromeGlassMode.None;
            }

            return ChromeGlassMode.ShadowOnly;
        }

        public static Thickness ToGlassFrameThickness(ChromeGlassMode mode)
        {
            return mode switch
            {
                ChromeGlassMode.Complete => new Thickness(-1),
                ChromeGlassMode.ShadowOnly => new Thickness(0, 0, 0, 1),
                _ => default(Thickness)
            };
        }

        public static void ApplyNativeChromeAttributes(
            IntPtr hwnd, ResizeMode resizeMode, bool triggerFrameChanged = true)
        {
            if (hwnd == IntPtr.Zero) return;

            try
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                int target = ComputeTargetWindowStyle(style, resizeMode);
                if (target != style)
                {
                    SetWindowLong(hwnd, GWL_STYLE, target);
                    if (triggerFrameChanged)
                    {
                        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                    }
                }
            }
            catch
            {
                // Ignore style update failures during teardown.
            }

            try
            {
                var wtaOptions = new WTA_OPTIONS
                {
                    dwFlags = WTNCA_ALL,
                    dwMask = WTNCA_ALL
                };
                SetWindowThemeAttribute(
                    hwnd, WTA_NONCLIENT, ref wtaOptions, (uint)Marshal.SizeOf<WTA_OPTIONS>());
            }
            catch
            {
                // Older or themed environments may reject WTA_NONCLIENT.
            }

            try
            {
                int transitionsEnabled = 0;
                DwmSetWindowAttribute(
                    hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref transitionsEnabled, sizeof(int));

                if (IsWindows11OrGreater)
                {
                    int none = DWMWA_COLOR_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref none, sizeof(int));

                    int defaultBorder = DWMWA_COLOR_DEFAULT;
                    DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref defaultBorder, sizeof(int));

                    int round = DWMWCP_ROUND;
                    DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                }
            }
            catch
            {
                // Older Windows versions still use the WindowChrome fallback.
            }
        }

        public static void Attach(Window window)
        {
            if (window == null) return;

            window.WindowStyle = WindowStyle.SingleBorderWindow;
            if (window is HandyControl.Controls.Window handyWindow)
            {
                handyWindow.ShowNonClientArea = true;
            }

            if (window is HandyChromeWindow chromeWindow)
            {
                chromeWindow.EnsureChromeSynced();
                var hwnd = new WindowInteropHelper(chromeWindow).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    ApplyNativeChromeAttributes(hwnd, chromeWindow.ResizeMode, triggerFrameChanged: false);
                }
                return;
            }

            var state = States.GetValue(window, _ => new ChromeState());
            if (!state.Hooked)
            {
                state.Hooked = true;
                state.LoadedHandler = (_, __) => Apply(window);
                state.StateChangedHandler = (_, __) =>
                {
                    Apply(window);

                    // HandyControls rebuilds WindowChrome inside OnStateChanged after
                    // raising StateChanged. Reapply once the base transition has finished.
                    if (state.ReapplyQueued) return;
                    state.ReapplyQueued = true;
                    window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        state.ReapplyQueued = false;
                        Apply(window);
                    }), System.Windows.Threading.DispatcherPriority.Send);
                };
                window.Loaded += state.LoadedHandler;
                window.StateChanged += state.StateChangedHandler;
            }

            Apply(window);
        }

        public static void EnableTaskbarAnimation(Window window)
        {
            if (window == null) return;

            IntPtr hwnd;
            try
            {
                hwnd = new WindowInteropHelper(window).EnsureHandle();
            }
            catch
            {
                return;
            }
            if (hwnd == IntPtr.Zero) return;

            ApplyNativeChromeAttributes(hwnd, window.ResizeMode, triggerFrameChanged: true);
        }

        public static void ApplyWindowChromeFlags(WindowChrome chrome)
        {
            if (chrome == null) return;
            chrome.UseAeroCaptionButtons = false;
            chrome.NonClientFrameEdges = NonClientFrameEdges.None;
            chrome.CornerRadius = default(CornerRadius);
        }

        public static bool IsWindowMaximized(IntPtr hwnd) =>
            hwnd != IntPtr.Zero && IsZoomed(hwnd);

        public static bool TryApplyMaximizedNcCalcSize(IntPtr hwnd, IntPtr lParam)
        {
            if (hwnd == IntPtr.Zero || lParam == IntPtr.Zero || !IsZoomed(hwnd))
            {
                return false;
            }

            try
            {
                var proposed = Marshal.PtrToStructure<NativeRect>(lParam);
                var monitor = MonitorFromRect(ref proposed, MONITOR_DEFAULTTONEAREST);
                if (monitor == IntPtr.Zero) return false;

                var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfo(monitor, ref monitorInfo)) return false;

                var work = GetEffectiveMaximizedWorkArea(monitor, monitorInfo);
                if (proposed.Width < work.Width || proposed.Height < work.Height)
                {
                    return false;
                }

                Marshal.StructureToPtr(work, lParam, false);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void ApplyAutoHideWorkAreaMinMaxInfo(IntPtr hwnd, IntPtr lParam)
        {
            if (hwnd == IntPtr.Zero || lParam == IntPtr.Zero) return;

            try
            {
                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor == IntPtr.Zero) return;

                if (!TryGetAutoHideTaskbarEdge(monitor, out _)) return;

                var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfo(monitor, ref monitorInfo)) return;

                var work = GetEffectiveMaximizedWorkArea(monitor, monitorInfo);
                var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                mmi.MaxPosition.X = work.Left - monitorInfo.Monitor.Left;
                mmi.MaxPosition.Y = work.Top - monitorInfo.Monitor.Top;
                mmi.MaxSize.X = Math.Max(0, work.Width);
                mmi.MaxSize.Y = Math.Max(0, work.Height);
                mmi.MaxTrackSize.X = Math.Max(mmi.MaxTrackSize.X, mmi.MaxSize.X);
                mmi.MaxTrackSize.Y = Math.Max(mmi.MaxTrackSize.Y, mmi.MaxSize.Y);
                Marshal.StructureToPtr(mmi, lParam, false);
            }
            catch
            {
                // Ignore transient Win32 errors while the window is closing.
            }
        }

        public static void ClearWindowRegionOnWin11(IntPtr hwnd)
        {
            if (!IsWindows11OrGreater || hwnd == IntPtr.Zero) return;

            IntPtr probeRegion = CreateRectRgn(0, 0, 0, 0);
            if (probeRegion == IntPtr.Zero) return;

            try
            {
                if (GetWindowRgn(hwnd, probeRegion) != 0)
                {
                    SetWindowRgn(hwnd, IntPtr.Zero, true);
                }
            }
            catch
            {
                // Ignore invalid handles during shutdown.
            }
            finally
            {
                DeleteObject(probeRegion);
            }
        }

        private static NativeRect GetEffectiveMaximizedWorkArea(IntPtr monitor, MonitorInfo monitorInfo)
        {
            var work = monitorInfo.Work;
            try
            {
                if (!TryGetAutoHideTaskbarEdge(monitor, out uint edge))
                {
                    return work;
                }

                var bounds = monitorInfo.Monitor;
                switch (edge)
                {
                    case ABE_LEFT when work.Left <= bounds.Left:
                        work.Left += 2;
                        break;
                    case ABE_TOP when work.Top <= bounds.Top:
                        work.Top += 2;
                        break;
                    case ABE_RIGHT when work.Right >= bounds.Right:
                        work.Right -= 2;
                        break;
                    case ABE_BOTTOM when work.Bottom >= bounds.Bottom:
                        work.Bottom -= 2;
                        break;
                }
            }
            catch
            {
                // Fall back to the unmodified monitor work area.
            }

            return work;
        }

        private static bool TryGetAutoHideTaskbarEdge(IntPtr monitor, out uint edge)
        {
            edge = ABE_BOTTOM;
            var stateData = new AppBarData { CbSize = Marshal.SizeOf<AppBarData>() };
            if ((SHAppBarMessage(ABM_GETSTATE, ref stateData).ToUInt64() & ABS_AUTOHIDE) == 0)
            {
                return false;
            }

            var primaryTray = FindWindow("Shell_TrayWnd", null);
            if (primaryTray != IntPtr.Zero &&
                MonitorFromWindow(primaryTray, MONITOR_DEFAULTTONEAREST) == monitor)
            {
                var posData = new AppBarData
                {
                    CbSize = Marshal.SizeOf<AppBarData>(),
                    HWnd = primaryTray
                };
                if (SHAppBarMessage(ABM_GETTASKBARPOS, ref posData) != UIntPtr.Zero)
                {
                    edge = posData.UEdge;
                    return true;
                }

                return false;
            }

            IntPtr secondaryTray = IntPtr.Zero;
            while ((secondaryTray = FindWindowEx(
                IntPtr.Zero, secondaryTray, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            {
                if (MonitorFromWindow(secondaryTray, MONITOR_DEFAULTTONEAREST) != monitor)
                {
                    continue;
                }

                var posData = new AppBarData
                {
                    CbSize = Marshal.SizeOf<AppBarData>(),
                    HWnd = secondaryTray
                };
                if (SHAppBarMessage(ABM_GETTASKBARPOS, ref posData) != UIntPtr.Zero)
                {
                    edge = posData.UEdge;
                    return true;
                }

                return false;
            }

            return false;
        }

        private static void Apply(Window window)
        {
            EnableTaskbarAnimation(window);

            var chrome = WindowChrome.GetWindowChrome(window);
            if (chrome == null) return;

            ApplyWindowChromeFlags(chrome);
            chrome.CaptionHeight = window is HandyControl.Controls.Window handy
                ? handy.NonClientAreaHeight
                : 48.0;
            chrome.ResizeBorderThickness =
                window.WindowState == WindowState.Maximized ||
                window.ResizeMode == ResizeMode.NoResize ||
                window.ResizeMode == ResizeMode.CanMinimize
                    ? default(Thickness)
                    : new Thickness(6.0);

            if (window is HandyControl.Controls.Window handyWindow)
            {
                handyWindow.ShowNonClientArea = true;
            }
        }
    }
}
