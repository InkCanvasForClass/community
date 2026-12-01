using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.SystemServices;
using Windows.Win32.UI.Input.Touch;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class PluginPage
    {
        private HwndSource _panSource;
        private GESTURECONFIG? _previousPanConfig;
        private double? _panStartY;
        private double _panStartOffset;

        // 新设置页的滚动容器在 SettingsPage 模板里，这里转成旧代码使用的名字。
        private ScrollViewer PluginScrollViewer => PageScrollViewer;

        private void AttachTouchPanning()
        {
            if (_panSource != null || PresentationSource.FromVisual(this) is not HwndSource source) return;
            _panSource = source;
            source.AddHook(PluginPanWndProc);
        }

        private void PluginPage_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_panSource == null) return;
            if (!_panSource.IsDisposed)
            {
                RestorePanConfig(new HWND(_panSource.Handle));
                _panSource.RemoveHook(PluginPanWndProc);
            }
            _panSource = null;
            _previousPanConfig = null;
            _panStartY = null;
        }

        private bool IsPluginContentAt(Point screenPoint)
        {
            if (!PluginScrollViewer.IsVisible || PluginScrollViewer.ScrollableHeight <= 0 ||
                _panSource.RootVisual is not UIElement root ||
                root.InputHitTest(root.PointFromScreen(screenPoint)) is not Visual hit) return false;

            // 空白处命中的是模板外层 Grid；滚动条本身则保留原生的拖动行为。
            for (DependencyObject current = hit; current != null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is ScrollBar) return false;
                if (current == PluginScrollViewer) return true;
            }
            return false;
        }

        private unsafe void EnablePanConfig(HWND hwnd)
        {
            if (_previousPanConfig.HasValue) return;
            var config = new GESTURECONFIG { dwID = GESTURECONFIG_ID.GID_PAN };
            uint count = 1;
            uint size = (uint)sizeof(GESTURECONFIG);
            if (!PInvoke.GetGestureConfig(hwnd, 0, 0, &count, &config, size)) return;
            var previous = config;
            const uint verticalPan = (uint)(GESTURECONFIG_FLAGS.GC_PAN | GESTURECONFIG_FLAGS.GC_PAN_WITH_SINGLE_FINGER_VERTICALLY);
            config.dwWant |= verticalPan;
            config.dwBlock &= ~verticalPan;
            if (PInvoke.SetGestureConfig(hwnd, 0, 1, &config, size)) _previousPanConfig = previous;
        }

        private unsafe void RestorePanConfig(HWND hwnd)
        {
            if (_previousPanConfig is not GESTURECONFIG previous) return;
            PInvoke.SetGestureConfig(hwnd, 0, 1, &previous, (uint)sizeof(GESTURECONFIG));
            _previousPanConfig = null;
        }

        private unsafe IntPtr PluginPanWndProc(IntPtr handle, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // 部分触摸设备只向窗口发送系统手势，不会触发 WPF ScrollViewer 的 Manipulation。
            if (msg == PInvoke.WM_GESTURENOTIFY && lParam != IntPtr.Zero)
            {
                _panStartY = null;
                var location = ((GESTURENOTIFYSTRUCT*)lParam)->ptsLocation;
                if (IsPluginContentAt(new Point(location.x, location.y))) EnablePanConfig(new HWND(handle));
                else RestorePanConfig(new HWND(handle));
                return IntPtr.Zero;
            }
            if (msg != PInvoke.WM_GESTURE || !_previousPanConfig.HasValue ||
                PresentationSource.FromVisual(PluginScrollViewer) != _panSource) return IntPtr.Zero;

            var gesture = new HGESTUREINFO(lParam);
            var info = new GESTUREINFO { cbSize = (uint)sizeof(GESTUREINFO) };
            if (!PInvoke.GetGestureInfo(gesture, &info) || info.dwID != (uint)GESTURECONFIG_ID.GID_PAN) return IntPtr.Zero;
            if (Manipulation.IsManipulationActive(PluginScrollViewer))
            {
                _panStartY = null;
                return IntPtr.Zero;
            }

            double y = PluginScrollViewer.PointFromScreen(new Point(info.ptsLocation.x, info.ptsLocation.y)).Y;
            if ((info.dwFlags & PInvoke.GF_BEGIN) != 0)
            {
                _panStartY = y;
                _panStartOffset = PluginScrollViewer.VerticalOffset;
            }
            if (_panStartY is not double startY) return IntPtr.Zero;

            PluginScrollViewer.ScrollToVerticalOffset(_panStartOffset + startY - y);
            if ((info.dwFlags & PInvoke.GF_END) != 0) _panStartY = null;
            PInvoke.CloseGestureInfoHandle(gesture);
            handled = true;
            return IntPtr.Zero;
        }
    }
}
