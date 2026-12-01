using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;

namespace InkCanvas.WinRTInk.Tests
{
    internal static class NativeWindow
    {
        internal const int HtClient = 1;
        internal const int HtTransparent = -1;
        internal const int WmNcHitTest = 0x0084;
        private const int DwmwaCloaked = 14;

        internal static Int32Rect ScreenBounds(FrameworkElement element)
        {
            var origin = element.PointToScreen(default);
            var end = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            var x = (int)Math.Round(origin.X);
            var y = (int)Math.Round(origin.Y);
            return new Int32Rect(x, y, (int)Math.Round(end.X) - x, (int)Math.Round(end.Y) - y);
        }

        internal static bool Contains(Int32Rect rect, double x, double y) =>
            x >= rect.X && y >= rect.Y && x < rect.X + rect.Width && y < rect.Y + rect.Height;

        internal static bool TryGetBounds(IntPtr hwnd, out Int32Rect bounds)
        {
            if (GetWindowRect(hwnd, out var rect))
            {
                bounds = new Int32Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                return true;
            }

            bounds = Int32Rect.Empty;
            return false;
        }

        internal static int HitTest(IntPtr hwnd, int x, int y)
        {
            // WM_NCHITTEST uses signed 16-bit screen coordinates on both axes.
            var coordinates = unchecked((y << 16) | (ushort)x);
            return SendMessage(hwnd, WmNcHitTest, IntPtr.Zero, new IntPtr(coordinates)).ToInt32();
        }

        internal static bool IsCloaked(IntPtr hwnd)
        {
            var hr = DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var value, sizeof(int));
            Marshal.ThrowExceptionForHR(hr);
            return value != 0;
        }

        internal static void MakeNoActivateToolWindow(IntPtr hwnd)
        {
            const int GwlExStyle = -20;
            const int WsExNoActivate = 0x08000000;
            const int WsExToolWindow = 0x00000080;
            var style = GetWindowLong(hwnd, GwlExStyle);
            if (SetWindowLong(hwnd, GwlExStyle, style | WsExNoActivate | WsExToolWindow) == 0)
            {
                var error = Marshal.GetLastWin32Error();
                if (error != 0)
                    throw new Win32Exception(error);
            }
        }

        internal static void PlaceAboveWithoutActivation(IntPtr hwnd, Int32Rect bounds)
        {
            const uint SwpNoActivate = 0x0010;
            const uint SwpNoOwnerZOrder = 0x0200;
            if (!SetWindowPos(hwnd, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                SwpNoActivate | SwpNoOwnerZOrder))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindow(IntPtr hwnd);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    }
}
