using System;
using System.Windows;
using System.Windows.Interop;

namespace InkCanvas.WinRTInk.Tests
{
    public partial class FloatingBarWindow : Window
    {
        private Int32Rect _bounds;
        private Int32Rect _hitBounds;

        public FloatingBarWindow()
        {
            InitializeComponent();
            SourceInitialized += OnSourceInitialized;
        }

        internal event RoutedEventHandler ProbeClicked;
        internal IntPtr Handle => new WindowInteropHelper(this).Handle;

        internal Int32Rect ShowOver(Int32Rect canvas, double dpiX, double dpiY)
        {
            var width = (int)Math.Round(Width * dpiX);
            var height = (int)Math.Round(Height * dpiY);
            var bounds = new Int32Rect(canvas.X + (canvas.Width - width) / 2,
                canvas.Y + canvas.Height - height - (int)Math.Round(12 * dpiY), width, height);
            var showing = !IsVisible;
            if (showing)
            {
                Left = Owner.Left;
                Top = Owner.Top;
                Show();
            }

            if (showing || _bounds != bounds)
            {
                NativeWindow.PlaceAboveWithoutActivation(Handle, bounds);
                _bounds = bounds;
            }

            _hitBounds = NativeWindow.ScreenBounds(BarBody);
            return _hitBounds;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            NativeWindow.MakeNoActivateToolWindow(Handle);
            HwndSource.FromHwnd(Handle).AddHook(WndProc);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != NativeWindow.WmNcHitTest)
                return IntPtr.Zero;

            // The transparent margin is not part of the toolbar's input surface.
            var coordinates = lParam.ToInt64();
            var x = unchecked((short)coordinates);
            var y = unchecked((short)(coordinates >> 16));
            handled = true;
            return new IntPtr(NativeWindow.Contains(_hitBounds, x, y) && IsVisible
                ? NativeWindow.HtClient
                : NativeWindow.HtTransparent);
        }

        private void FloatingBarProbe_Click(object sender, RoutedEventArgs e) => ProbeClicked?.Invoke(this, e);
    }
}
