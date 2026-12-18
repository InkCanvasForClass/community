using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// Same window-chrome model used by HandyControls and iNKORE.UI.WPF.Modern:
    /// keep the native caption style for DWM minimize/restore animation, while
    /// WindowChrome suppresses native Aero buttons and native frame edges.
    /// </summary>
    internal static class HandyWindowChromeHelper
    {
        private const int GWL_STYLE = -16;
        private const int WS_SYSMENU = 0x00080000;
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WS_MAXIMIZEBOX = 0x00010000;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;

        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;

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

        public static void Attach(Window window)
        {
            if (window == null) return;

            window.WindowStyle = WindowStyle.SingleBorderWindow;
            if (window is HandyControl.Controls.Window handyWindow)
            {
                handyWindow.ShowNonClientArea = true;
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

            try
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                int required = WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_CAPTION | WS_THICKFRAME;
                int target = style | required;
                if (target != style)
                {
                    SetWindowLong(hwnd, GWL_STYLE, target);
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                }

                int none = DWMWA_COLOR_NONE;
                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref none, sizeof(int));
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref none, sizeof(int));

                int transitionsEnabled = 0;
                DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED,
                    ref transitionsEnabled, sizeof(int));
            }
            catch
            {
                // Older Windows versions still use the WindowChrome fallback.
            }
        }

        public static void ApplyWindowChromeFlags(WindowChrome chrome)
        {
            if (chrome == null) return;
            chrome.UseAeroCaptionButtons = false;
            chrome.NonClientFrameEdges = NonClientFrameEdges.None;
            chrome.CornerRadius = default(CornerRadius);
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
            chrome.ResizeBorderThickness = window.WindowState == WindowState.Maximized
                ? default(Thickness)
                : new Thickness(6.0);

            if (window is HandyControl.Controls.Window handyWindow)
            {
                handyWindow.ShowNonClientArea = true;
            }
        }
    }
}
