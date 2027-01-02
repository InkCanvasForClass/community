using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private const double QuickDrawDefaultBottomOffset = 200;

        private ChromeElementHostWindow _dynamicNotificationHostWindow;
        private ChromeElementHostWindow _quickDrawHostWindow;

        internal ChromeElementHostWindow DynamicNotificationHostWindow =>
            _dynamicNotificationHostWindow;

        internal ChromeElementHostWindow QuickDrawHostWindow =>
            _quickDrawHostWindow;

        /// <summary>
        /// Quick Draw and dynamic notifications must stay clickable while the main
        /// WindowChrome window is whole-window click-through. Hosting them in compact
        /// layered windows gives the OS per-pixel hit testing without putting a full-screen
        /// layered surface above the GPU ink layers.
        /// </summary>
        private void EnsureFloatingChromeHostWindows()
        {
            if (_dynamicNotificationHostWindow == null && DynamicNotification != null)
            {
                DetachElementBeforeHosting(DynamicNotification);
                var host = new ChromeElementHostWindow(
                    this, DynamicNotification, "Dynamic Notification Host")
                {
                    Width = DynamicNotification.Width > 0 ? DynamicNotification.Width : 460,
                    SizeToContent = SizeToContent.Height
                };
                _dynamicNotificationHostWindow = host;
                WindowTopmostManager.ExcludeWindow(host);
                DynamicNotification.HorizontalAlignment = HorizontalAlignment.Stretch;
                DynamicNotification.VerticalAlignment = VerticalAlignment.Top;
                DynamicNotification.Margin = new Thickness(0);
                DynamicNotification.SizeChanged += (_, __) => SyncDynamicNotificationHostPlacement();
                host.SizeChanged += (_, __) => SyncDynamicNotificationHostPlacement();
            }

            if (_quickDrawHostWindow == null && QuickDrawFloatingButton != null)
            {
                DetachElementBeforeHosting(QuickDrawFloatingButton);
                var host = new ChromeElementHostWindow(
                    this, QuickDrawFloatingButton, "Quick Draw Host")
                {
                    SizeToContent = SizeToContent.WidthAndHeight
                };
                _quickDrawHostWindow = host;
                WindowTopmostManager.ExcludeWindow(host);
                QuickDrawFloatingButton.HorizontalAlignment = HorizontalAlignment.Stretch;
                QuickDrawFloatingButton.VerticalAlignment = VerticalAlignment.Stretch;
                QuickDrawFloatingButton.Margin = new Thickness(0);
                QuickDrawFloatingButton.SizeChanged += (_, __) => SyncQuickDrawHostBounds();
                host.SizeChanged += (_, __) => SyncQuickDrawHostBounds();
            }
        }

        private static void DetachElementBeforeHosting(FrameworkElement element)
        {
            if (element == null) return;
            if (element.Parent is Panel logicalParent)
            {
                logicalParent.Children.Remove(element);
                return;
            }
            if (VisualTreeHelper.GetParent(element) is Panel visualParent)
                visualParent.Children.Remove(element);
        }

        private void SyncFloatingChromeHostGeometry()
        {
            SyncDynamicNotificationHostPlacement();
            SyncQuickDrawHostBounds();
        }

        private void SyncQuickDrawHostBounds()
        {
            if (_quickDrawHostWindow == null || QuickDrawFloatingButton == null)
                return;

            double width = _quickDrawHostWindow.ActualWidth > 1
                ? _quickDrawHostWindow.ActualWidth
                : (QuickDrawFloatingButton.ActualWidth > 1
                    ? QuickDrawFloatingButton.ActualWidth
                    : (QuickDrawFloatingButton.Width > 0 ? QuickDrawFloatingButton.Width : 65));
            double height = _quickDrawHostWindow.ActualHeight > 1
                ? _quickDrawHostWindow.ActualHeight
                : (QuickDrawFloatingButton.ActualHeight > 1
                    ? QuickDrawFloatingButton.ActualHeight
                    : (QuickDrawFloatingButton.Height > 0 ? QuickDrawFloatingButton.Height : 45));

            if (_quickDrawHostWindow.IsUserPositioned)
            {
                _quickDrawHostWindow.OnOwnerGeometryChanged();
                return;
            }

            double left = Math.Max(0, ActualWidth - width);
            double top = Math.Max(
                0, ActualHeight - QuickDrawDefaultBottomOffset - height);
            _quickDrawHostWindow.SetOwnerRelativePosition(left, top);
        }

        private void ResetQuickDrawHostPosition()
        {
            _quickDrawHostWindow?.ResetUserPosition();
            SyncQuickDrawHostBounds();
        }
    }
}
