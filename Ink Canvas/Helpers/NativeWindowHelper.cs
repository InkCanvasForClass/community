using System;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 共享的 Win32 P/Invoke 声明，供窗口置顶管理系统使用。
    /// 避免在多个文件中重复声明相同的 P/Invoke。
    /// </summary>
    internal static class NativeWindowHelper
    {
        #region 常量

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint SWP_NOOWNERZORDER = 0x0200;

        #endregion

        #region P/Invoke

        [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);

        //[DllImport("user32.dll")]
        //public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        //[DllImport("user32.dll")]
        //public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        //[DllImport("user32.dll")]
        //public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        //[DllImport("user32.dll")]
        //public static extern bool IsWindow(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //public static extern bool IsWindowVisible(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //public static extern bool IsIconic(IntPtr hWnd);

        //public delegate bool EnumThreadWindowsProc(IntPtr hWnd, IntPtr lParam);

        //[DllImport("user32.dll")]
        //public static extern bool EnumThreadWindows(uint dwThreadId, EnumThreadWindowsProc lpfn, IntPtr lParam);

        //[DllImport("kernel32.dll")]
        //public static extern uint GetCurrentThreadId();

        //[DllImport("user32.dll")]
        //public static extern IntPtr GetForegroundWindow();

        //[DllImport("user32.dll")]
        //public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        //[DllImport("kernel32.dll")]
        //public static extern uint GetCurrentProcessId();

        //[DllImport("user32.dll")]
        //public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        //[StructLayout(LayoutKind.Sequential)]
        //public struct RECT
        //{
        //    public int Left;
        //    public int Top;
        //    public int Right;
        //    public int Bottom;
        //}

        #endregion

        #region 便捷方法

        /// <summary>
        /// 将窗口设为 TOPMOST（同时设置 SetWindowPos + WS_EX_TOPMOST 样式）
        /// </summary>
        public static void SetTopmost(IntPtr handle)
        {
            PInvoke.SetWindowPos(new HWND(handle), new HWND(HWND_TOPMOST), 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);

            int exStyle = PInvoke.GetWindowLong(new HWND(handle), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOPMOST) == 0)
            {
                PInvoke.SetWindowLong(new HWND(handle), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle | WS_EX_TOPMOST);
            }
        }

        /// <summary>
        /// 将窗口取消 TOPMOST（同时设置 HWND_NOTOPMOST + 清除 WS_EX_TOPMOST 样式）
        /// </summary>
        public static void SetNotTopmost(IntPtr handle)
        {
            PInvoke.SetWindowPos(new HWND(handle), new HWND(HWND_NOTOPMOST), 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);

            int exStyle = PInvoke.GetWindowLong(new HWND(handle), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOPMOST) != 0)
            {
                PInvoke.SetWindowLong(new HWND(handle), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle & ~WS_EX_TOPMOST);
            }
        }

        /// <summary>
        /// 只设置根窗口的 Topmost 带，保留 Win32 对 owned 窗口的联动。
        /// 不能带 SWP_NOOWNERZORDER，否则根窗口会单独越过工具栏等 owned 窗口。
        /// </summary>
        public static bool SetRootWindowBand(IntPtr handle, bool topmost, bool settleOwnerChain)
        {
            if (handle == IntPtr.Zero) return false;

            const SET_WINDOW_POS_FLAGS flags =
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE
                | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
                | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;
            var hwnd = new HWND(handle);
            var insertAfter = new HWND(topmost ? HWND_TOPMOST : HWND_NOTOPMOST);

            bool succeeded = PInvoke.SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, flags);
            if (succeeded && settleOwnerChain)
            {
                // 切换 Topmost 带或 owner 链刚变化时，第一次调用可能只完成带切换，
                // owned 窗口仍暂时落在根窗口下面；同参再补一次，让系统在本次消息内规整。
                succeeded = PInvoke.SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, flags);
            }

            return succeeded;
        }

        internal static bool RootBandChangeNeedsSettle(bool bandChanged, bool ownershipChanged)
            => bandChanged || ownershipChanged;

        /// <summary>
        /// 检查窗口句柄是否有效（存在 + 可见 + 非最小化）
        /// </summary>
        public static bool IsWindowReady(IntPtr handle)
        {
            return handle != IntPtr.Zero && PInvoke.IsWindow(new HWND(handle)) && PInvoke.IsWindowVisible(new HWND(handle)) && !PInvoke.IsIconic(new HWND(handle));
        }

        /// <summary>
        /// 任务栏与目标窗口同处 TOPMOST 带时，仍可能被 Shell 排到目标窗口之上。
        /// 只检查 WS_EX_TOPMOST 无法发现这种带内压制，因此沿 Z 序向上找任务栏。
        /// </summary>
        public static bool IsTaskbarAboveWindow(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return false;
            var taskbar = FindWindowW("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero) return false;

            var current = new HWND(handle);
            for (int i = 0; i < 4096; i++)
            {
                var above = PInvoke.GetWindow(current, GET_WINDOW_CMD.GW_HWNDPREV);
                if (above == IntPtr.Zero) return false;
                if (above == new HWND(taskbar)) return true;
                current = above;
            }

            return false;
        }

        #endregion
    }
}
