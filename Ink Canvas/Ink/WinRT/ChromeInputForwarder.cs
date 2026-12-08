using System;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace Ink_Canvas.Ink.WinRT
{
    /// <summary>
    /// Re-dispatches a pointer press that the input gate blocked, delivering it to the
    /// window actually under the pointer as synthesized mouse input.
    ///
    /// Pointer input that already reached the ink HWND can bypass WM_NCHITTEST.
    /// Resolve its destination on the overlay's owning UI thread, then replay the
    /// entire mouse sequence to the same window without moving the system cursor.
    /// </summary>
    internal sealed class ChromeInputForwarder
    {
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const int MK_LBUTTON = 0x0001;

        // Sticky down-target: moves and the up go to the window the press landed on,
        // not to whatever is under the pointer mid-drag (WPF mouse capture semantics).
        private IntPtr _activeTargetHwnd;
        private Dispatcher _targetDispatcher;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;

            public NativePoint(int x, int y)
            {
                X = x;
                Y = y;
            }
        }

        /// <summary>
        /// Replays a blocked press as a left-button down. The destination is the window
        /// under the pointer on the overlay's UI thread, falling back to
        /// <paramref name="fallbackHwnd"/> when the point resolves to nothing or to the
        /// ink overlay (the overlay must never receive the forwarded input back).
        /// Returns the target.
        /// </summary>
        public IntPtr ForwardDown(double screenX, double screenY, IntPtr fallbackHwnd, WetInkOverlayWindow overlay)
        {
            if (overlay == null)
                return IntPtr.Zero;

            var x = (int)Math.Round(screenX);
            var y = (int)Math.Round(screenY);
            var target = overlay.FindUnderlyingWindow(x, y);
            var excludedHwnd = overlay.OverlayHandle;
            if (target == IntPtr.Zero || target == excludedHwnd)
                target = fallbackHwnd;
            if (target == IntPtr.Zero || target == excludedHwnd)
                return IntPtr.Zero;

            var overlayThreadId = GetWindowThreadProcessId(excludedHwnd, IntPtr.Zero);
            var dispatcher = overlayThreadId != 0 && GetWindowThreadProcessId(target, IntPtr.Zero) == overlayThreadId
                ? overlay.UiDispatcher
                : null;
            if (dispatcher != null)
                DispatchMouseMessage(target, dispatcher, WM_MOUSEMOVE, x, y, 0);
            if (!DispatchMouseMessage(target, dispatcher, WM_LBUTTONDOWN, x, y, MK_LBUTTON))
                return IntPtr.Zero;

            _activeTargetHwnd = target;
            _targetDispatcher = dispatcher;
            return target;
        }

        /// <summary>Replays a move for an already-forwarded pointer (button held).</summary>
        public void ForwardMove(double screenX, double screenY)
        {
            var target = _activeTargetHwnd;
            if (target == IntPtr.Zero)
                return;
            DispatchMouseMessage(target, _targetDispatcher, WM_MOUSEMOVE, (int)Math.Round(screenX), (int)Math.Round(screenY), MK_LBUTTON);
        }

        /// <summary>Replays the button-up for an already-forwarded pointer and clears the target.</summary>
        public void ForwardUp(double screenX, double screenY)
        {
            var target = _activeTargetHwnd;
            var dispatcher = _targetDispatcher;
            _activeTargetHwnd = IntPtr.Zero;
            _targetDispatcher = null;
            if (target == IntPtr.Zero)
                return;
            DispatchMouseMessage(target, dispatcher, WM_LBUTTONUP, (int)Math.Round(screenX), (int)Math.Round(screenY), 0);
        }

        private static bool DispatchMouseMessage(IntPtr hwnd, Dispatcher dispatcher, uint message, int x, int y, int wParam)
        {
            // WM_MOUSE* coordinates are client-area-relative of the receiving window.
            var point = new NativePoint(x, y);
            if (!ScreenToClient(hwnd, ref point))
                return false;
            var lParam = (IntPtr)((point.Y << 16) | (ushort)point.X);
            if (dispatcher == null)
                return PostMessage(hwnd, message, (IntPtr)wParam, lParam);

            // The ink thread must not wait for a WPF control handler to run.
            return dispatcher.InvokeAsync(() => ReplayMouseMessage(hwnd, message, wParam, lParam), DispatcherPriority.Input)
                .Status != DispatcherOperationStatus.Aborted;
        }

        private static void ReplayMouseMessage(IntPtr hwnd, uint message, int wParam, IntPtr lParam)
        {
            if (GetWindowThreadProcessId(hwnd, IntPtr.Zero) != GetCurrentThreadId())
                return;

            const int vkLeftButton = 0x01;
            const byte pressedMask = 0x80;
            var keyboardState = new byte[256];
            if (!GetKeyboardState(keyboardState))
                return;

            // WPF reads GetKeyState, not just the WM_MOUSE message flags. Change only the
            // target UI thread's button state and restore it before returning to the pump.
            var previous = keyboardState[vkLeftButton];
            keyboardState[vkLeftButton] = (byte)((previous & ~pressedMask) | ((wParam & MK_LBUTTON) != 0 ? pressedMask : 0));
            if (!SetKeyboardState(keyboardState))
                return;

            // HwndMouseInputProvider rejects an inactive window's mouse messages unless
            // it owns native capture or the actual cursor is over it. A touch tap can be
            // far from the cursor left behind by a mouse stroke. Don't steal capture from
            // another control, and leave it in place if the target establishes WPF capture.
            var borrowedCapture = GetCapture() == IntPtr.Zero;
            try
            {
                if (borrowedCapture)
                    SetCapture(hwnd);
                SendMessage(hwnd, message, (IntPtr)wParam, lParam);
            }
            finally
            {
                GetKeyboardState(keyboardState);
                keyboardState[vkLeftButton] = previous;
                SetKeyboardState(keyboardState);
                if (borrowedCapture && GetCapture() == hwnd && Mouse.Captured == null)
                    ReleaseCapture();
            }
        }

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hwnd, ref NativePoint point);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool GetKeyboardState([Out] byte[] state);

        [DllImport("user32.dll")]
        private static extern bool SetKeyboardState(byte[] state);

        [DllImport("user32.dll")]
        private static extern IntPtr GetCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SetCapture(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
    }
}
