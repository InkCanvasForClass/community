using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Ink_Canvas
{
    /// <summary>
    /// Captures the current display as a static background while leaving the InkCanvas
    /// and its input pipeline untouched, so teachers can continue annotating the image.
    /// </summary>
    public partial class MainWindow : PerformanceTransparentWin
    {
        private const uint Srccopy = 0x00CC0020;
        private const uint CaptureBlt = 0x40000000;

        private bool _screenFreezeCaptureInProgress;
        private int _screenFreezeCaptureGeneration;

        private bool IsScreenBackgroundFrozen =>
            ImageScreenFreezeBackground?.Source != null &&
            ImageScreenFreezeBackground.Visibility == Visibility.Visible;

        /// <summary>
        /// A frozen desktop frame is meaningful only in desktop annotation mode.
        /// Clear it before the shared background switch enters whiteboard mode.
        /// </summary>
        internal void ClearScreenBackgroundFreeze()
        {
            // Invalidate a capture that is suspended while the user enters whiteboard mode.
            _screenFreezeCaptureGeneration++;

            if (ImageScreenFreezeBackground == null) return;

            ImageScreenFreezeBackground.Source = null;
            ImageScreenFreezeBackground.Visibility = Visibility.Collapsed;
            UpdateInkFreezeButtonState();
        }

        internal async void ToggleScreenBackgroundFreeze_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (IsScreenBackgroundFrozen)
            {
                ImageScreenFreezeBackground.Source = null;
                ImageScreenFreezeBackground.Visibility = Visibility.Collapsed;
                UpdateInkFreezeButtonState();
                ShowNotification(FloatingBarStrings.FloatingBar_Unfreeze);
                return;
            }

            // This is a desktop-annotation feature, not a whiteboard-page operation.
            if (currentMode != 0 || ImageScreenFreezeBackground == null || _screenFreezeCaptureInProgress)
                return;

            _screenFreezeCaptureInProgress = true;
            int captureGeneration = ++_screenFreezeCaptureGeneration;
            var previousVisibility = Visibility;
            var liquidGlassBar = _liquidGlassBar;
            bool wasLiquidGlassBarVisible = liquidGlassBar?.IsVisible == true;
            try
            {
                // The liquid-glass toolbar is intentionally unowned, so hiding this window
                // does not hide it. Hide it explicitly to keep it out of the frozen snapshot.
                if (wasLiquidGlassBarVisible)
                    liquidGlassBar.Hide();

                // Hide the owner window (and its owned floating toolbar) before capture.
                // Otherwise the screenshot would bake ICC's toolbar/ink into the background
                // and the live ink would appear twice after the window is restored.
                Visibility = Visibility.Hidden;
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(80);

                // A global hotkey or automation may have entered whiteboard mode during
                // the await above. Never publish a stale desktop frame into that mode.
                if (captureGeneration != _screenFreezeCaptureGeneration || currentMode != 0)
                    return;

                BitmapSource frozenFrame;
                using (var bitmap = CaptureCurrentDisplay())
                {
                    frozenFrame = CreateFrozenFrame(bitmap);
                }

                if (captureGeneration != _screenFreezeCaptureGeneration || currentMode != 0)
                    return;

                ImageScreenFreezeBackground.Source = frozenFrame;
                ImageScreenFreezeBackground.Visibility = Visibility.Visible;
                UpdateInkFreezeButtonState();
                ShowNotification(FloatingBarStrings.FloatingBar_Freeze);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"冻结屏幕背景失败: {ex}", LogHelper.LogType.Error);
                ShowNotification("冻结屏幕背景失败");
            }
            finally
            {
                Visibility = previousVisibility;
                try
                {
                    if (wasLiquidGlassBarVisible && liquidGlassBar != null)
                        liquidGlassBar.Show();
                }
                catch (Exception restoreException)
                {
                    LogHelper.WriteLogToFile(
                        "恢复液态玻璃浮动栏失败: " + restoreException.Message,
                        LogHelper.LogType.Warning);
                }
                finally
                {
                    _screenFreezeCaptureInProgress = false;
                    UpdateInkFreezeButtonState();
                }
            }
        }

        private Bitmap CaptureCurrentDisplay()
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (!GetScreenFreezeWindowRect(handle, out var nativeBounds))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法获取冻结背景窗口的屏幕范围。");

            // Capture exactly the visible overlay bounds. In the Windows 11
            // avoid-full-screen path the overlay may occupy only the working area;
            // capturing the full monitor would include the taskbar and stretch it.
            var bounds = Rectangle.FromLTRB(
                nativeBounds.Left,
                nativeBounds.Top,
                nativeBounds.Right,
                nativeBounds.Bottom);
            if (bounds.Width <= 0 || bounds.Height <= 0)
                throw new InvalidOperationException("冻结背景窗口范围无效。");

            var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            IntPtr screenDc = IntPtr.Zero;
            IntPtr bitmapDc = IntPtr.Zero;
            bool captureSucceeded = false;
            try
            {
                // CopyFromScreen validates CopyPixelOperation with Enum.IsDefined and
                // rejects the SourceCopy | CaptureBlt combination. BitBlt accepts the
                // native raster-operation flags directly, including CAPTUREBLT.
                screenDc = GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法获取桌面设备上下文。");

                using (var bitmapGraphics = Graphics.FromImage(bitmap))
                {
                    bitmapDc = bitmapGraphics.GetHdc();
                    try
                    {
                        if (!BitBlt(
                            bitmapDc,
                            0,
                            0,
                            bounds.Width,
                            bounds.Height,
                            screenDc,
                            bounds.Left,
                            bounds.Top,
                            Srccopy | CaptureBlt))
                        {
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "复制屏幕背景失败。");
                        }
                    }
                    finally
                    {
                        if (bitmapDc != IntPtr.Zero)
                        {
                            bitmapGraphics.ReleaseHdc(bitmapDc);
                            bitmapDc = IntPtr.Zero;
                        }
                    }
                }

                captureSucceeded = true;
                return bitmap;
            }
            finally
            {
                if (bitmapDc != IntPtr.Zero)
                    throw new InvalidOperationException("释放位图设备上下文失败。");
                if (screenDc != IntPtr.Zero)
                    ReleaseDC(IntPtr.Zero, screenDc);
                if (!captureSucceeded)
                    bitmap.Dispose();
            }
        }

        private static BitmapSource CreateFrozenFrame(Bitmap bitmap)
        {
            IntPtr hBitmap = bitmap.GetHbitmap();
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowRect", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetScreenFreezeWindowRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BitBlt(
            IntPtr hdcDest,
            int xDest,
            int yDest,
            int width,
            int height,
            IntPtr hdcSource,
            int xSource,
            int ySource,
            uint rasterOperation);

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
