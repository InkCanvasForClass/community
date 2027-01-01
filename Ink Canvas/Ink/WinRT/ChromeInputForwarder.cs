using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ink_Canvas.Controls;

namespace Ink_Canvas.Ink.WinRT
{
    /// <summary>
    /// Re-dispatches a pointer press that the input gate blocked. Same-thread WPF targets
    /// receive routed mouse events directly (WindowChrome rejects synthetic window messages);
    /// other targets still receive synthesized mouse messages.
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

        // UI-thread-only state for WPF routed-event forwarding. WindowChrome/全玻璃窗口
        // 的 HwndMouseInputProvider 会丢弃前台之外注入的 WM_LBUTTONDOWN，因此必须在
        // 已命中的 WPF 元素上直接补发同一套路由事件。
        private IntPtr _wpfPressTargetHwnd;
        private UIElement _wpfPressSource;
        private FrameworkElement _wpfPressBounds;
        private ButtonBase _wpfPressButton;
        private bool _wpfPressCancelled;
        private bool _wpfUseWin32Fallback;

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
            _activeTargetHwnd = target;
            _targetDispatcher = dispatcher;
            if (dispatcher != null)
            {
                dispatcher.BeginInvoke(
                    new Action(() => ForwardWpfDownOnUiThread(target, x, y)),
                    DispatcherPriority.Input);
                return target;
            }

            if (!DispatchMouseMessage(target, dispatcher, WM_MOUSEMOVE, x, y, 0)
                || !DispatchMouseMessage(target, dispatcher, WM_LBUTTONDOWN, x, y, MK_LBUTTON))
                return IntPtr.Zero;

            return target;
        }

        /// <summary>Replays a move for an already-forwarded pointer (button held).</summary>
        public void ForwardMove(double screenX, double screenY)
        {
            var target = _activeTargetHwnd;
            if (target == IntPtr.Zero)
                return;
            if (_targetDispatcher != null)
            {
                var dispatcher = _targetDispatcher;
                int x = (int)Math.Round(screenX);
                int y = (int)Math.Round(screenY);
                dispatcher.BeginInvoke(
                    new Action(() => ForwardWpfMoveOnUiThread(target, x, y)),
                    DispatcherPriority.Input);
                return;
            }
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
            if (dispatcher != null)
            {
                int x = (int)Math.Round(screenX);
                int y = (int)Math.Round(screenY);
                dispatcher.BeginInvoke(
                    new Action(() => ForwardWpfUpOnUiThread(target, x, y)),
                    DispatcherPriority.Input);
                return;
            }
            DispatchMouseMessage(target, dispatcher, WM_LBUTTONUP, (int)Math.Round(screenX), (int)Math.Round(screenY), 0);
        }

        private void ForwardWpfDownOnUiThread(IntPtr hwnd, int screenX, int screenY)
        {
            ResetWpfPressState();
            _wpfPressTargetHwnd = hwnd;

            if (!TryResolveWpfHit(hwnd, screenX, screenY,
                    out UIElement source, out FrameworkElement bounds))
            {
                _wpfUseWin32Fallback = true;
                ReplayMouseAtScreen(hwnd, WM_MOUSEMOVE, screenX, screenY, 0);
                ReplayMouseAtScreen(hwnd, WM_LBUTTONDOWN, screenX, screenY, MK_LBUTTON);
                return;
            }

            _wpfPressSource = source;
            _wpfPressBounds = bounds;

            int timestamp = Environment.TickCount;
            var previewDown = CreateButtonArgs(Mouse.PreviewMouseDownEvent, source, timestamp);
            source.RaiseEvent(previewDown);
            if (previewDown.Handled)
            {
                _wpfPressCancelled = true;
                return;
            }

            _wpfPressButton = FindAncestor<ButtonBase>(source);
            if (_wpfPressButton != null)
            {
                _wpfPressBounds = _wpfPressButton;
                return;
            }

            var down = CreateButtonArgs(Mouse.MouseDownEvent, source, timestamp);
            source.RaiseEvent(down);
        }

        private void ForwardWpfMoveOnUiThread(IntPtr hwnd, int screenX, int screenY)
        {
            if (hwnd != _wpfPressTargetHwnd)
                return;
            if (_wpfUseWin32Fallback)
            {
                ReplayMouseAtScreen(hwnd, WM_MOUSEMOVE, screenX, screenY, MK_LBUTTON);
                return;
            }
            if (_wpfPressCancelled || _wpfPressBounds == null)
                return;
            if (!IsScreenPointWithin(_wpfPressBounds, screenX, screenY))
                CancelWpfPress();
        }

        private void ForwardWpfUpOnUiThread(IntPtr hwnd, int screenX, int screenY)
        {
            if (hwnd != _wpfPressTargetHwnd)
            {
                ResetWpfPressState();
                return;
            }
            if (_wpfUseWin32Fallback)
            {
                ReplayMouseAtScreen(hwnd, WM_LBUTTONUP, screenX, screenY, 0);
                ResetWpfPressState();
                return;
            }

            bool inside = !_wpfPressCancelled
                && _wpfPressBounds != null
                && IsScreenPointWithin(_wpfPressBounds, screenX, screenY);
            if (!inside)
            {
                CancelWpfPress();
                ResetWpfPressState();
                return;
            }

            int timestamp = Environment.TickCount;
            if (_wpfPressButton != null)
            {
                InvokeButtonBase(_wpfPressButton);
                ResetWpfPressState();
                return;
            }

            if (_wpfPressSource != null)
            {
                var previewUp = CreateButtonArgs(
                    Mouse.PreviewMouseUpEvent, _wpfPressSource, timestamp);
                _wpfPressSource.RaiseEvent(previewUp);
                if (!previewUp.Handled)
                {
                    var up = CreateButtonArgs(
                        Mouse.MouseUpEvent, _wpfPressSource, timestamp);
                    _wpfPressSource.RaiseEvent(up);
                }
            }

            ResetWpfPressState();
        }

        private void CancelWpfPress()
        {
            if (_wpfPressSource != null)
            {
                var leave = new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                {
                    RoutedEvent = Mouse.MouseLeaveEvent,
                    Source = _wpfPressSource
                };
                _wpfPressSource.RaiseEvent(leave);
            }
            _wpfPressCancelled = true;
            _wpfPressSource = null;
            _wpfPressButton = null;
            _wpfPressBounds = null;
        }

        private void ResetWpfPressState()
        {
            _wpfPressTargetHwnd = IntPtr.Zero;
            _wpfPressSource = null;
            _wpfPressBounds = null;
            _wpfPressButton = null;
            _wpfPressCancelled = false;
            _wpfUseWin32Fallback = false;
        }

        private static bool TryResolveWpfHit(
            IntPtr hwnd,
            int screenX,
            int screenY,
            out UIElement source,
            out FrameworkElement bounds)
        {
            source = null;
            bounds = null;
            if (HwndSource.FromHwnd(hwnd)?.RootVisual is not UIElement root)
                return false;
            try
            {
                Point local = root.PointFromScreen(new Point(screenX, screenY));
                DependencyObject hit = root.InputHitTest(local) as DependencyObject;
                source = hit as UIElement ?? FindAncestor<UIElement>(hit);
                if (source == null)
                    return false;
                bounds = FindAncestor<BoardToolbarButton>(source)
                         ?? FindAncestor<ButtonBase>(source)
                         ?? source as FrameworkElement;
                return bounds != null;
            }
            catch
            {
                return false;
            }
        }

        private static MouseButtonEventArgs CreateButtonArgs(
            RoutedEvent routedEvent,
            UIElement source,
            int timestamp)
        {
            return new MouseButtonEventArgs(Mouse.PrimaryDevice, timestamp, MouseButton.Left)
            {
                RoutedEvent = routedEvent,
                Source = source
            };
        }

        private static bool IsScreenPointWithin(FrameworkElement element, int screenX, int screenY)
        {
            if (element == null || !element.IsVisible)
                return false;
            try
            {
                Point local = element.PointFromScreen(new Point(screenX, screenY));
                return local.X >= 0 && local.Y >= 0
                    && local.X <= element.ActualWidth
                    && local.Y <= element.ActualHeight;
            }
            catch
            {
                return false;
            }
        }

        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match)
                    return match;
                if (current is Visual || current is System.Windows.Media.Media3D.Visual3D)
                {
                    DependencyObject visualParent = VisualTreeHelper.GetParent(current);
                    if (visualParent != null)
                    {
                        current = visualParent;
                        continue;
                    }
                }
                current = (current as FrameworkElement)?.Parent as DependencyObject;
            }
            return null;
        }

        private static void InvokeButtonBase(ButtonBase button)
        {
            if (button == null || !button.IsEnabled)
                return;
            if (button is ToggleButton toggle)
            {
                var togglePeer = new ToggleButtonAutomationPeer(toggle);
                if (togglePeer.GetPattern(PatternInterface.Toggle) is IToggleProvider provider)
                    provider.Toggle();
                else
                    toggle.IsChecked = !toggle.IsChecked;
                return;
            }

            AutomationPeer automationPeer = UIElementAutomationPeer.CreatePeerForElement(button);
            if (automationPeer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                invoke.Invoke();
            else if (button is Button standardButton)
                ((IInvokeProvider)new ButtonAutomationPeer(standardButton)).Invoke();
            else
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        }

        private static void ReplayMouseAtScreen(
            IntPtr hwnd,
            uint message,
            int screenX,
            int screenY,
            int wParam)
        {
            var point = new NativePoint(screenX, screenY);
            if (!ScreenToClient(hwnd, ref point))
                return;
            IntPtr lParam = (IntPtr)((point.Y << 16) | (ushort)point.X);
            ReplayMouseMessage(hwnd, message, wParam, lParam);
        }

        private static bool DispatchMouseMessage(IntPtr hwnd, Dispatcher dispatcher, uint message, int x, int y, int wParam)
        {
            // WM_MOUSE* coordinates are client-area-relative of the receiving window.
            if (!TryScreenPointToClientLParam(hwnd, x, y, out IntPtr lParam))
                return false;
            if (dispatcher == null)
                return PostMessage(hwnd, message, (IntPtr)wParam, lParam);

            // The ink thread must not wait for a WPF control handler to run.
            return dispatcher.InvokeAsync(() => ReplayMouseMessage(hwnd, message, wParam, lParam), DispatcherPriority.Input)
                .Status != DispatcherOperationStatus.Aborted;
        }

        private static bool TryScreenPointToClientLParam(
            IntPtr hwnd, int x, int y, out IntPtr lParam)
        {
            var point = new NativePoint(x, y);
            if (!ScreenToClient(hwnd, ref point))
            {
                lParam = IntPtr.Zero;
                return false;
            }
            lParam = (IntPtr)((point.Y << 16) | (ushort)point.X);
            return true;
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
