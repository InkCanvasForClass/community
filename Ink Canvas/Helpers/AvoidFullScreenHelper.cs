using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 防止窗口进入全屏状态的辅助类
    /// </summary>
    public static class AvoidFullScreenHelper
    {
        private static readonly DependencyProperty IsAvoidFullScreenEnabledProperty =
            DependencyProperty.RegisterAttached(
                "IsAvoidFullScreenEnabled",
                typeof(bool),
                typeof(AvoidFullScreenHelper));

        private static bool _isBoardMode;

        public static void SetBoardMode(bool isBoardMode)
        {
            _isBoardMode = isBoardMode;
        }

        public static void StartAvoidFullScreen(Window window)
        {
            if (window == null)
                throw new ArgumentNullException(nameof(window));

            if (!(bool)window.GetValue(IsAvoidFullScreenEnabledProperty))
            {
                var hwndSource = PresentationSource.FromVisual(window) as HwndSource;
                if (hwndSource != null)
                {
                    hwndSource.AddHook(KeepInWorkingAreaHook);
                    window.SetValue(IsAvoidFullScreenEnabledProperty, true);
                    ApplyIdleBounds(window);
                }
            }
        }

        public static void StopAvoidFullScreen(Window window)
        {
            if (window == null)
                throw new ArgumentNullException(nameof(window));

            if ((bool)window.GetValue(IsAvoidFullScreenEnabledProperty))
            {
                var hwndSource = PresentationSource.FromVisual(window) as HwndSource;
                if (hwndSource != null)
                {
                    hwndSource.RemoveHook(KeepInWorkingAreaHook);
                    window.ClearValue(IsAvoidFullScreenEnabledProperty);
                }
            }
        }

        public static void ApplyIdleBounds(Window window)
        {
            if (!IsAvoidFullScreenEnabled(window)) return;
            ApplyBounds(window, GetIdleBounds(window), shellFullscreen: false);
        }

        public static void ApplyBoardBounds(Window window)
        {
            if (!IsAvoidFullScreenEnabled(window)) return;
            var policy = GetPolicy();
            ApplyBounds(window, GetBoardBounds(window), shellFullscreen: policy == AvoidFullScreenPolicy.WorkArea);
        }

        private static bool IsAvoidFullScreenEnabled(DependencyObject window)
        {
            return SettingsManager.Settings?.Advanced?.AvoidFullScreenPolicy != AvoidFullScreenPolicy.Disabled;
        }

        private static Rect GetIdleBounds(Window window)
        {
            var screen = GetScreenFromWindow(window);
            var policy = GetPolicy();
            return policy == AvoidFullScreenPolicy.WorkArea
                ? ToRect(screen.WorkingArea)
                : GetPixelEdgeBounds(screen, policy);
        }

        private static Rect GetBoardBounds(Window window)
        {
            var screen = GetScreenFromWindow(window);
            var policy = GetPolicy();
            return policy == AvoidFullScreenPolicy.WorkArea
                ? ToRect(screen.Bounds)
                : GetPixelEdgeBounds(screen, policy);
        }

        private static Screen GetScreenFromWindow(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero)
            {
                var screen = Screen.FromHandle(handle);
                if (screen != null) return screen;
            }
            return Screen.PrimaryScreen;
        }

        private static Rect GetPixelEdgeBounds(Screen screen, AvoidFullScreenPolicy policy)
        {
            var bounds = ToRect(screen.Bounds);
            switch (policy)
            {
                case AvoidFullScreenPolicy.TopGap:
                    bounds.Y += 1;
                    bounds.Height -= 1;
                    break;
                case AvoidFullScreenPolicy.LeftGap:
                    bounds.Width -= 1;
                    break;
                case AvoidFullScreenPolicy.RightGap:
                    bounds.X += 1;
                    bounds.Width -= 1;
                    break;
                case AvoidFullScreenPolicy.BottomGap:
                    bounds.Height -= 1;
                    break;
                default:
                    return ToRect(screen.WorkingArea);
            }
            return bounds;
        }

        private static AvoidFullScreenPolicy GetPolicy()
        {
            return SettingsManager.Settings?.Advanced?.AvoidFullScreenPolicy ?? AvoidFullScreenPolicy.WorkArea;
        }

        private static void ApplyBounds(Window window, Rect bounds, bool shellFullscreen)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            bool topmost = SettingsManager.Settings?.Advanced?.IsAlwaysOnTop ?? window.Topmost;
            window.Topmost = topmost;

            var insertAfter = topmost
                ? new HWND(NativeWindowHelper.HWND_TOPMOST)
                : new HWND(NativeWindowHelper.HWND_NOTOPMOST);
            var succeeded = PInvoke.SetWindowPos(new HWND(handle), insertAfter,
                (int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height,
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
            if (!succeeded)
            {
                var error = new System.ComponentModel.Win32Exception().NativeErrorCode;
                LogHelper.WriteLogToFile(
                    $"[AvoidFullScreen] 应用窗口边界失败: bounds=({bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}), error={error}",
                    LogHelper.LogType.Warning);
            }

            if (SettingsManager.Settings?.Advanced?.IsEnableFullScreenHelper == true)
                FullScreenHelper.MarkFullscreenWindowTaskbarList(handle, shellFullscreen);
        }

        public static bool GetIsAvoidFullScreenEnabled(DependencyObject obj) => (bool)obj.GetValue(IsAvoidFullScreenEnabledProperty);
        public static void SetIsAvoidFullScreenEnabled(DependencyObject obj, bool value) => obj.SetValue(IsAvoidFullScreenEnabledProperty, value);

        private static IntPtr KeepInWorkingAreaHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // 只拦截主画布窗口的全屏（最大化）操作
            var window = HwndSource.FromHwnd(hwnd)?.RootVisual as Window;
            if (window == null) return IntPtr.Zero;
            // 这里假设主画布窗口类名为MainWindow（如有不同请调整）
            if (window.GetType().Name != "MainWindow") return IntPtr.Zero;
            if (!IsAvoidFullScreenEnabled(window)) return IntPtr.Zero;

            if (_isBoardMode && GetPolicy() == AvoidFullScreenPolicy.WorkArea)
            {
                // 画板模式下允许全屏/最大化，不拦截
                return IntPtr.Zero;
            }
            const int WM_WINDOWPOSCHANGING = 0x0046;
            const int WM_SYSCOMMAND = 0x0112;
            const int SC_MAXIMIZE = 0xF030;
            if (msg == WM_SYSCOMMAND && wParam.ToInt32() == SC_MAXIMIZE)
            {
                // 拦截最大化命令，强制还原窗口并调整到工作区
                window.WindowState = WindowState.Normal;
                var workingArea = GetWorkingArea(new Rect(window.Left, window.Top, window.Width, window.Height));
                window.Left = workingArea.Left;
                window.Top = workingArea.Top;
                window.Width = workingArea.Width;
                window.Height = workingArea.Height;
                handled = true;
                return IntPtr.Zero;
            }
            if (msg != WM_WINDOWPOSCHANGING)
                return IntPtr.Zero;

            try
            {
                var pos = (WindowPosition)Marshal.PtrToStructure(lParam, typeof(WindowPosition));
                if ((pos.Flags & (WindowPositionFlags.SWP_NOMOVE | WindowPositionFlags.SWP_NOSIZE)) != 0)
                    return IntPtr.Zero;
                // 只处理主画布窗口
                // 计算目标矩形
                var targetRect = new Rect(
                    (pos.Flags & WindowPositionFlags.SWP_NOMOVE) == 0 ? pos.X : window.Left,
                    (pos.Flags & WindowPositionFlags.SWP_NOMOVE) == 0 ? pos.Y : window.Top,
                    (pos.Flags & WindowPositionFlags.SWP_NOSIZE) == 0 ? pos.Width : window.Width,
                    (pos.Flags & WindowPositionFlags.SWP_NOSIZE) == 0 ? pos.Height : window.Height);
                var policy = GetPolicy();
                var allowedBounds = policy == AvoidFullScreenPolicy.WorkArea
                    ? GetWorkingArea(targetRect)
                    : GetPixelEdgeBounds(SelectScreen(targetRect), policy);
                var adjustedRect = AdjustRectToWorkingArea(targetRect, allowedBounds);
                pos.X = (int)adjustedRect.Left;
                pos.Y = (int)adjustedRect.Top;
                pos.Width = (int)adjustedRect.Width;
                pos.Height = (int)adjustedRect.Height;
                pos.Flags &= ~(WindowPositionFlags.SWP_NOSIZE | WindowPositionFlags.SWP_NOMOVE | WindowPositionFlags.SWP_NOREDRAW);
                pos.Flags |= WindowPositionFlags.SWP_NOCOPYBITS;
                Marshal.StructureToPtr(pos, lParam, false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"窗口位置调整失败: {ex.Message}");
            }
            return IntPtr.Zero;
        }

        private static Rect GetWorkingArea(Rect windowRect)
        {
            try
            {
                // 上下分布（多屏垂直堆叠，X 重叠、Y 接缝）时，仅看 WorkingArea 重叠面积并列时易在两屏之间反复切换，
                // 导致 AvoidFullScreen 钩子把窗口在两屏间来回拉。先交给 Win32 MonitorFromRect/MonitorFromWindow
                // （System.Windows.Forms.Screen 内部即用此 API），让系统决定真正"该归哪个显示器"。
                if (windowRect.Width > 0 && windowRect.Height > 0)
                {
                    var bounds = new System.Drawing.Rectangle(
                        (int)windowRect.X, (int)windowRect.Y,
                        (int)windowRect.Width, (int)windowRect.Height);
                    var byRect = Screen.FromRectangle(bounds);
                    if (byRect != null)
                    {
                        return ToRect(byRect.WorkingArea);
                    }
                }

                // 退化路径：仅依据工作区重叠面积挑选候选屏幕。
                // 在并列情况下按"中心点距离 + WorkingArea 包含性"做 tie-break，避免上下分布时抖动翻屏。
                var screens = Screen.AllScreens;
                Screen targetScreen = null;
                double maxIntersection = 0;

                foreach (var screen in screens)
                {
                    var screenRect = new Rect(
                        screen.WorkingArea.X,
                        screen.WorkingArea.Y,
                        screen.WorkingArea.Width,
                        screen.WorkingArea.Height);

                    var intersection = Rect.Intersect(windowRect, screenRect);
                    var area = intersection.Width * intersection.Height;
                    if (area > maxIntersection)
                    {
                        maxIntersection = area;
                        targetScreen = screen;
                    }
                    else if (area == maxIntersection && area > 0 && targetScreen != null)
                    {
                        // 并列时选更"贴近"目标矩形的屏幕：中心点距窗口中心更近者优先。
                        if (IsBetterCandidate(screen, targetScreen, windowRect))
                        {
                            targetScreen = screen;
                        }
                    }
                }

                if (targetScreen == null)
                    targetScreen = Screen.PrimaryScreen;

                return ToRect(targetScreen.WorkingArea);
            }
            catch
            {
                return ToRect(Screen.PrimaryScreen.WorkingArea);
            }
        }

        private static Rect ToRect(System.Drawing.Rectangle r)
        {
            return new Rect(r.X, r.Y, r.Width, r.Height);
        }

        private static Screen SelectScreen(Rect windowRect)
        {
            if (windowRect.Width > 0 && windowRect.Height > 0)
            {
                var bounds = new System.Drawing.Rectangle(
                    (int)windowRect.X, (int)windowRect.Y,
                    (int)windowRect.Width, (int)windowRect.Height);
                var screen = Screen.FromRectangle(bounds);
                if (screen != null) return screen;
            }
            return Screen.PrimaryScreen;
        }

        private static bool IsBetterCandidate(Screen candidate, Screen current, Rect windowRect)
        {
            // WorkingArea 完全包含目标矩形的中心 => 显然更合适。
            bool candidateContains = ContainsCenter(candidate, windowRect);
            bool currentContains = ContainsCenter(current, windowRect);
            if (candidateContains != currentContains) return candidateContains;

            // 否则按中心点距离比较。
            double candDist = DistanceFromCenter(candidate, windowRect);
            double curDist = DistanceFromCenter(current, windowRect);
            return candDist < curDist;
        }

        private static bool ContainsCenter(Screen screen, Rect windowRect)
        {
            double cx = windowRect.X + windowRect.Width / 2.0;
            double cy = windowRect.Y + windowRect.Height / 2.0;
            var wa = screen.WorkingArea;
            return cx >= wa.X && cx < wa.X + wa.Width
                && cy >= wa.Y && cy < wa.Y + wa.Height;
        }

        private static double DistanceFromCenter(Screen screen, Rect windowRect)
        {
            double cx = windowRect.X + windowRect.Width / 2.0;
            double cy = windowRect.Y + windowRect.Height / 2.0;
            var wa = screen.WorkingArea;
            double sx = wa.X + wa.Width / 2.0;
            double sy = wa.Y + wa.Height / 2.0;
            double dx = cx - sx;
            double dy = cy - sy;
            return dx * dx + dy * dy;
        }

        private static Rect AdjustRectToWorkingArea(Rect windowRect, Rect workingArea)
        {
            // 调整尺寸以适应工作区域
            if (windowRect.Width > workingArea.Width)
                windowRect.Width = workingArea.Width;

            if (windowRect.Height > workingArea.Height)
                windowRect.Height = workingArea.Height;

            // 调整位置以确保窗口完全在工作区域内
            if (windowRect.Left < workingArea.Left)
                windowRect.X = workingArea.Left;
            else if (windowRect.Right > workingArea.Right)
                windowRect.X = workingArea.Right - windowRect.Width;

            if (windowRect.Top < workingArea.Top)
                windowRect.Y = workingArea.Top;
            else if (windowRect.Bottom > workingArea.Bottom)
                windowRect.Y = workingArea.Bottom - windowRect.Height;

            return windowRect;
        }
    }

    // 使用WPF原生类型替代Win32结构
    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowPosition
    {
        public IntPtr Hwnd;
        public IntPtr HwndInsertAfter;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public WindowPositionFlags Flags;
    }

    [Flags]
    internal enum WindowPositionFlags : uint
    {
        SWP_NOSIZE = 0x0001,
        SWP_NOMOVE = 0x0002,
        SWP_NOZORDER = 0x0004,
        SWP_NOREDRAW = 0x0008,
        SWP_NOACTIVATE = 0x0010,
        SWP_FRAMECHANGED = 0x0020,
        SWP_SHOWWINDOW = 0x0040,
        SWP_HIDEWINDOW = 0x0080,
        SWP_NOCOPYBITS = 0x0100,
        SWP_NOOWNERZORDER = 0x0200,
        SWP_NOSENDCHANGING = 0x0400,
    }
}
