using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// Keeps the native styles DWM needs for taskbar minimize/restore animation while
    /// HandyControls draws the visible caption and border itself.
    /// </summary>
    internal static class HandyWindowChromeHelper
    {
        private const int GWL_STYLE = -16;
        private const int WS_SYSMENU = 0x00080000;
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WS_CAPTION = 0x00C00000;

        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;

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

        public static void EnableTaskbarAnimation(Window window)
        {
            if (window == null) return;

            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            if (hwnd == IntPtr.Zero) return;

            try
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                int required = WS_SYSMENU | WS_MINIMIZEBOX | WS_CAPTION;
                if ((style & required) != required)
                {
                    int newStyle = style | required;
                    SetWindowLong(hwnd, GWL_STYLE, newStyle);
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                }

                HideDwmChrome(hwnd);
            }
            catch
            {
                // Older Windows versions can still use the HandyControls-drawn chrome.
            }
        }

        private static void HideDwmChrome(IntPtr hwnd)
        {
            int none = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref none, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref none, sizeof(int));

            int transitionsEnabled = 0;
            DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED,
                ref transitionsEnabled, sizeof(int));
        }
    }
}
