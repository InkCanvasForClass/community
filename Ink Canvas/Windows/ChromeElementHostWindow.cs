using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// Owns one compact, layered overlay element outside the main WindowChrome window.
    /// The host is tightly sized to its content, so the main window can keep whole-window
    /// click-through while the hosted control still receives mouse and first-touch input.
    /// </summary>
    internal sealed class ChromeElementHostWindow : PerformanceTransparentWin
    {
        private readonly MainWindow _owner;
        private readonly FrameworkElement _content;
        private readonly Grid _rootGrid;
        private readonly ClickThroughShadowHost _shadowHost;
        private readonly DependencyPropertyDescriptor _contentVisibilityDescriptor;
        private readonly EventHandler _contentVisibilityChangedHandler;

        private Point _ownerRelativePosition;
        private bool _hasOwnerRelativePosition;
        private bool _userPositioned;
        private bool _visibilityUpdatePending;
        private bool _disposed;

        internal FrameworkElement HostedContent => _content;
        internal ClickThroughShadowHost ShadowHost => _shadowHost;
        internal bool IsUserPositioned => _userPositioned;

        internal ChromeElementHostWindow(
            MainWindow owner,
            FrameworkElement content,
            string title)
            : base(preferChromeRendering: false)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _content = content ?? throw new ArgumentNullException(nameof(content));

            Title = title ?? string.Empty;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;
            ShowInTaskbar = false;
            Focusable = false;
            Topmost = owner.Topmost;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000;
            Top = -10000;

            _rootGrid = new Grid { Background = null };
            _content.HorizontalAlignment = HorizontalAlignment.Stretch;
            _content.VerticalAlignment = VerticalAlignment.Stretch;
            _content.Margin = new Thickness(0);
            _rootGrid.Children.Add(_content);
            Content = _rootGrid;

            _shadowHost = new ClickThroughShadowHost(owner, this);
            if (_content is DynamicNotificationControl dynamicNotification)
                dynamicNotification.AttachExternalShadow(_shadowHost);
            else if (_content is QuickDrawFloatingButtonControl quickDraw)
                quickDraw.AttachExternalShadow(_shadowHost);

            _contentVisibilityDescriptor = DependencyPropertyDescriptor.FromProperty(
                UIElement.VisibilityProperty,
                typeof(UIElement));
            _contentVisibilityChangedHandler = (_, __) => ScheduleVisibilityUpdate();
            _contentVisibilityDescriptor?.AddValueChanged(_content, _contentVisibilityChangedHandler);

            _owner.IsVisibleChanged += Owner_IsVisibleChanged;
            _owner.StateChanged += Owner_StateChanged;
            SourceInitialized += Host_SourceInitialized;
            Closed += Host_Closed;
        }

        /// <summary>
        /// Position the top-left corner in the owner's client coordinate space (DIP).
        /// Passing the position before making the hosted control visible prevents a flash
        /// at the previous or off-screen location.
        /// </summary>
        internal void SetOwnerRelativePosition(double left, double top)
        {
            if (_disposed) return;
            _ownerRelativePosition = new Point(left, top);
            _hasOwnerRelativePosition = true;
            ApplyOwnerRelativePosition();
            ScheduleVisibilityUpdate();
        }

        internal void ResetUserPosition()
        {
            _userPositioned = false;
        }

        internal void OnOwnerGeometryChanged()
        {
            if (_disposed) return;
            if (!_owner.IsLoaded || _owner.ActualWidth <= 0 || _owner.ActualHeight <= 0)
                return;
            ApplyOwnerRelativePosition();
        }

        /// <summary>
        /// Move the host with a physical-pixel pointer delta and remember the resulting
        /// owner-relative position. Used by draggable hosted chrome such as Quick Draw.
        /// </summary>
        internal void MoveByScreenPixels(Vector pixelDelta)
        {
            if (_disposed || !IsLoaded || !IsVisible
                || Math.Abs(pixelDelta.X) < 0.01 && Math.Abs(pixelDelta.Y) < 0.01)
                return;

            IntPtr rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero
                || !PInvoke.GetWindowRect(new HWND(rawHandle), out RECT hostRect))
                return;

            Point ownerTopLeft = _owner.PointToScreen(new Point(0, 0));
            Point ownerBottomRight = _owner.PointToScreen(
                new Point(_owner.ActualWidth, _owner.ActualHeight));
            int hostWidth = Math.Max(1, hostRect.right - hostRect.left);
            int hostHeight = Math.Max(1, hostRect.bottom - hostRect.top);
            int minX = (int)Math.Round(ownerTopLeft.X);
            int minY = (int)Math.Round(ownerTopLeft.Y);
            int maxX = Math.Max(minX, (int)Math.Round(ownerBottomRight.X) - hostWidth);
            int maxY = Math.Max(minY, (int)Math.Round(ownerBottomRight.Y) - hostHeight);
            int nextX = Math.Clamp(
                hostRect.left + (int)Math.Round(pixelDelta.X), minX, maxX);
            int nextY = Math.Clamp(
                hostRect.top + (int)Math.Round(pixelDelta.Y), minY, maxY);

            PInvoke.SetWindowPos(
                new HWND(rawHandle),
                HWND.Null,
                nextX,
                nextY,
                0,
                0,
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);

            Matrix transform = PresentationSource.FromVisual(_owner)?.CompositionTarget?.TransformToDevice
                ?? Matrix.Identity;
            double scaleX = Math.Abs(transform.M11) > 1e-6 ? Math.Abs(transform.M11) : 1.0;
            double scaleY = Math.Abs(transform.M22) > 1e-6 ? Math.Abs(transform.M22) : 1.0;
            _ownerRelativePosition = new Point(
                (nextX - ownerTopLeft.X) / scaleX,
                (nextY - ownerTopLeft.Y) / scaleY);
            _hasOwnerRelativePosition = true;
            _userPositioned = true;
            _shadowHost?.SyncShadowBounds();
        }

        internal void ApplyOwnerRelativePosition()
        {
            if (_disposed || !_hasOwnerRelativePosition || !_owner.IsLoaded
                || _owner.ActualWidth <= 0 || _owner.ActualHeight <= 0)
                return;

            IntPtr rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero)
                return;

            Matrix transform = PresentationSource.FromVisual(_owner)?.CompositionTarget?.TransformToDevice
                ?? Matrix.Identity;
            double scaleX = Math.Abs(transform.M11) > 1e-6 ? Math.Abs(transform.M11) : 1.0;
            double scaleY = Math.Abs(transform.M22) > 1e-6 ? Math.Abs(transform.M22) : 1.0;

            Point ownerTopLeft = _owner.PointToScreen(new Point(0, 0));
            Point ownerBottomRight = _owner.PointToScreen(
                new Point(_owner.ActualWidth, _owner.ActualHeight));
            int desiredX = (int)Math.Round(
                ownerTopLeft.X + _ownerRelativePosition.X * scaleX);
            int desiredY = (int)Math.Round(
                ownerTopLeft.Y + _ownerRelativePosition.Y * scaleY);

            int widthPx = 1;
            int heightPx = 1;
            if (PInvoke.GetWindowRect(new HWND(rawHandle), out RECT currentRect))
            {
                widthPx = Math.Max(1, currentRect.right - currentRect.left);
                heightPx = Math.Max(1, currentRect.bottom - currentRect.top);
            }

            int minX = (int)Math.Round(ownerTopLeft.X);
            int minY = (int)Math.Round(ownerTopLeft.Y);
            int maxX = Math.Max(minX, (int)Math.Round(ownerBottomRight.X) - widthPx);
            int maxY = Math.Max(minY, (int)Math.Round(ownerBottomRight.Y) - heightPx);
            int clampedX = Math.Clamp(desiredX, minX, maxX);
            int clampedY = Math.Clamp(desiredY, minY, maxY);

            PInvoke.SetWindowPos(
                new HWND(rawHandle),
                HWND.Null,
                clampedX,
                clampedY,
                0,
                0,
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);

            if (clampedX != desiredX || clampedY != desiredY)
            {
                _ownerRelativePosition = new Point(
                    (clampedX - ownerTopLeft.X) / scaleX,
                    (clampedY - ownerTopLeft.Y) / scaleY);
            }
            _shadowHost?.SyncShadowBounds();
        }

        internal void EnsureAboveOwner()
        {
            if (_disposed || !IsLoaded || !IsVisible)
                return;

            IntPtr rawHandle = new WindowInteropHelper(this).Handle;
            IntPtr ownerRawHandle = new WindowInteropHelper(_owner).Handle;
            if (rawHandle == IntPtr.Zero || ownerRawHandle == IntPtr.Zero)
                return;

            var handle = new HWND(rawHandle);
            var ownerHandle = new HWND(ownerRawHandle);
            if (Topmost != _owner.Topmost)
                Topmost = _owner.Topmost;

            HWND insertAfter;
            if (_owner.Topmost)
            {
                HWND prev = PInvoke.GetWindow(ownerHandle, GET_WINDOW_CMD.GW_HWNDPREV);
                if (prev == handle)
                {
                    _shadowHost?.SyncShadowZOrder();
                    return;
                }
                if (prev != IntPtr.Zero
                    && (PInvoke.GetWindowLong(prev, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)
                        & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0)
                {
                    insertAfter = prev;
                }
                else
                {
                    insertAfter = new HWND(NativeWindowHelper.HWND_TOPMOST);
                }
            }
            else
            {
                HWND prev = PInvoke.GetWindow(ownerHandle, GET_WINDOW_CMD.GW_HWNDPREV);
                if (prev == handle)
                {
                    _shadowHost?.SyncShadowZOrder();
                    return;
                }
                if (prev != IntPtr.Zero
                    && (PInvoke.GetWindowLong(prev, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE)
                        & (int)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0)
                {
                    prev = HWND.Null;
                }
                insertAfter = prev;
            }

            PInvoke.SetWindowPos(
                handle,
                insertAfter,
                0,
                0,
                0,
                0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER);
            _shadowHost?.SyncShadowZOrder();
        }

        private void Host_SourceInitialized(object sender, EventArgs e)
        {
            IntPtr rawHandle = new WindowInteropHelper(this).Handle;
            if (rawHandle == IntPtr.Zero) return;
            var handle = new HWND(rawHandle);
            int exStyle = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            PInvoke.SetWindowLong(
                handle,
                WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                exStyle | (int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE
                        | (int)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW);
        }

        private void Owner_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            => ScheduleVisibilityUpdate();

        private void Owner_StateChanged(object sender, EventArgs e)
            => ScheduleVisibilityUpdate();

        private void ScheduleVisibilityUpdate()
        {
            if (_disposed || _visibilityUpdatePending)
                return;
            _visibilityUpdatePending = true;
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() =>
                {
                    _visibilityUpdatePending = false;
                    UpdateHostVisibility();
                }));
        }

        private void UpdateHostVisibility()
        {
            if (_disposed) return;
            bool shouldShow = _hasOwnerRelativePosition
                && _content.Visibility == Visibility.Visible
                && _owner.IsLoaded
                && _owner.IsVisible
                && _owner.WindowState != WindowState.Minimized;

            if (!shouldShow)
            {
                if (IsVisible)
                    Hide();
                return;
            }

            if (!IsVisible)
            {
                if (Owner == null)
                    Owner = _owner;
                Topmost = _owner.Topmost;
                Left = -10000;
                Top = -10000;
                Show();
            }

            ApplyOwnerRelativePosition();
            _owner.EnsureChromeWindowZOrderStack();
        }

        private void Host_Closed(object sender, EventArgs e)
        {
            ReleaseHostResources();
        }

        internal void DisposeHost()
        {
            if (_disposed) return;
            try
            {
                if (IsLoaded || IsVisible)
                    Close();
            }
            catch
            {
            }
            ReleaseHostResources();
        }

        private void ReleaseHostResources()
        {
            if (_disposed) return;
            _disposed = true;
            _contentVisibilityDescriptor?.RemoveValueChanged(
                _content, _contentVisibilityChangedHandler);
            _owner.IsVisibleChanged -= Owner_IsVisibleChanged;
            _owner.StateChanged -= Owner_StateChanged;
            SourceInitialized -= Host_SourceInitialized;
            Closed -= Host_Closed;
            _shadowHost.Dispose();
        }
    }
}
