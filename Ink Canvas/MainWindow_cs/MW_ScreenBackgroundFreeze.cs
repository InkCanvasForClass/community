using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Forms;

namespace Ink_Canvas
{
    /// <summary>
    /// Captures the current display as a static background while leaving the InkCanvas
    /// and its input pipeline untouched, so teachers can continue annotating the image.
    /// </summary>
    public partial class MainWindow : PerformanceTransparentWin
    {
        private ToolbarImageButton ScreenBackgroundFreezeIcon;
        private bool _screenFreezeCaptureInProgress;
        private int _screenFreezeCaptureGeneration;

        private bool IsScreenBackgroundFrozen =>
            ImageScreenFreezeBackground?.Source != null &&
            ImageScreenFreezeBackground.Visibility == Visibility.Visible;

        internal void AttachScreenBackgroundFreezeButton(ToolbarImageButton button)
        {
            ScreenBackgroundFreezeIcon = button;
            UpdateScreenBackgroundFreezeButtonState();
        }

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
            UpdateScreenBackgroundFreezeButtonState();
        }

        internal async void ToggleScreenBackgroundFreeze_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (IsScreenBackgroundFrozen)
            {
                ImageScreenFreezeBackground.Source = null;
                ImageScreenFreezeBackground.Visibility = Visibility.Collapsed;
                UpdateScreenBackgroundFreezeButtonState();
                ShowNotification(FloatingBarStrings.FloatingBar_UnfreezeBackground);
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
                UpdateScreenBackgroundFreezeButtonState();
                ShowNotification(FloatingBarStrings.FloatingBar_FreezeBackground);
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
                    UpdateScreenBackgroundFreezeButtonState();
                }
            }
        }

        private Bitmap CaptureCurrentDisplay()
        {
            var handle = new WindowInteropHelper(this).Handle;
            var bounds = Screen.FromHandle(handle).Bounds;
            var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            try
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(
                        bounds.Left,
                        bounds.Top,
                        0,
                        0,
                        bounds.Size,
                        CopyPixelOperation.SourceCopy);
                }

                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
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

        private void UpdateScreenBackgroundFreezeButtonState()
        {
            if (ScreenBackgroundFreezeIcon == null) return;

            bool frozen = IsScreenBackgroundFrozen;
            ScreenBackgroundFreezeIcon.Label = frozen
                ? FloatingBarStrings.FloatingBar_UnfreezeBackground
                : FloatingBarStrings.FloatingBar_FreezeBackground;
            InkResourceCache.SetGeometry(
                ScreenBackgroundFreezeIcon.Icon,
                frozen
                    ? XamlGraphicsIconGeometries.UnfreezeIconGeometry
                    : XamlGraphicsIconGeometries.FreezeIconGeometry);
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
