using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 为一个透明覆盖窗口维护独立的点击穿透阴影层。
    /// </summary>
    /// <remarks>
    /// 透明覆盖窗口依赖分层窗口的逐像素 alpha 命中：内容区域收输入，alpha=0 区域让给下层。
    /// 如果 DropShadowEffect 仍留在覆盖窗口里，半透明阴影像素也会被系统判为可命中，从而吞掉
    /// 画布或其它进程的点击。本类接管目标元素的阴影参数，把目标自身的 Effect 置空，并在宿主
    /// 窗口正下方、主窗口正上方维护一个 WS_EX_TRANSPARENT 的独立阴影子窗口。
    /// </remarks>
    internal sealed class ClickThroughShadowHost : IDisposable
    {
        private const int WsExTopmost = 0x00000008;
        private const int WmSize = 0x0005;
        private const int WmShowWindow = 0x0018;
        private const int WmWindowPosChanged = 0x0047;
        private const int WmDpiChanged = 0x02E0;

        private static readonly DependencyPropertyDescriptor OpacityDescriptor =
            DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(UIElement));

        private static readonly DependencyPropertyDescriptor RenderTransformDescriptor =
            DependencyPropertyDescriptor.FromProperty(UIElement.RenderTransformProperty, typeof(UIElement));

        private sealed class ShadowRegistration
        {
            internal Border Target;
            internal DropShadowEffect Effect;
            internal Func<bool> IsEnabled;
        }

        private readonly Window _shadowOwner;
        private readonly Window _hostWindow;
        private readonly FrameworkElement _layoutSource;
        private readonly List<ShadowRegistration> _registrations = new List<ShadowRegistration>();
        private readonly HashSet<UIElement> _opacityElements = new HashSet<UIElement>();
        private readonly HashSet<UIElement> _renderTransformElements = new HashSet<UIElement>();
        private readonly HashSet<Transform> _transforms = new HashSet<Transform>();

        private readonly EventHandler _opacityChangedHandler;
        private readonly EventHandler _renderTransformChangedHandler;
        private readonly EventHandler _transformChangedHandler;
        private readonly EventHandler _effectChangedHandler;
        private readonly EventHandler _layoutUpdatedHandler;
        private readonly DependencyPropertyChangedEventHandler _targetVisibleChangedHandler;

        private Visual _coordinateRoot;
        private HwndSource _hostSource;
        private IntPtr _hostHwnd;
        private ClickThroughShadowWindow _shadowWindow;
        private bool _updatePending;
        private bool _layoutHashSynced;
        private ulong _layoutHash;
        private bool _disposed;

        internal ClickThroughShadowHost(Window shadowOwner, Window hostWindow)
        {
            _shadowOwner = shadowOwner;
            _hostWindow = hostWindow;
            _coordinateRoot = hostWindow;
            _layoutSource = hostWindow;
            _opacityChangedHandler = OnVisualValueChanged;
            _renderTransformChangedHandler = OnRenderTransformChanged;
            _transformChangedHandler = OnTransformChanged;
            _effectChangedHandler = OnVisualValueChanged;
            _layoutUpdatedHandler = OnHostLayoutUpdated;
            _targetVisibleChangedHandler = OnTargetVisibleChanged;

            hostWindow.SourceInitialized += HostWindow_SourceInitialized;
            hostWindow.Loaded += HostWindow_Loaded;
            hostWindow.IsVisibleChanged += HostWindow_IsVisibleChanged;
            hostWindow.LocationChanged += HostWindow_LocationChanged;
            hostWindow.SizeChanged += HostWindow_SizeChanged;
            hostWindow.DpiChanged += HostWindow_DpiChanged;
            hostWindow.Closed += HostWindow_Closed;
            hostWindow.LayoutUpdated += _layoutUpdatedHandler;

            if (hostWindow.IsLoaded && PresentationSource.FromVisual(hostWindow) is HwndSource source)
                AttachHostSource(source);
        }

        /// <summary>为 Popup 这类没有 Window 宿主、但已有 HwndSource 的浮层创建阴影宿主。</summary>
        internal ClickThroughShadowHost(Window shadowOwner, HwndSource hostSource, FrameworkElement layoutSource)
        {
            _shadowOwner = shadowOwner;
            _layoutSource = layoutSource;
            _coordinateRoot = hostSource?.RootVisual as Visual ?? layoutSource;
            _opacityChangedHandler = OnVisualValueChanged;
            _renderTransformChangedHandler = OnRenderTransformChanged;
            _transformChangedHandler = OnTransformChanged;
            _effectChangedHandler = OnVisualValueChanged;
            _layoutUpdatedHandler = OnHostLayoutUpdated;
            _targetVisibleChangedHandler = OnTargetVisibleChanged;

            if (layoutSource != null)
                layoutSource.LayoutUpdated += _layoutUpdatedHandler;

            AttachHostSource(hostSource);
        }

        internal IntPtr ShadowHandle => _shadowWindow?.ShadowHandle ?? IntPtr.Zero;

        internal bool IsShadowActive => _shadowWindow?.IsShadowActive == true;

        internal int ShadowLayerCount => _shadowWindow?.LayerCount ?? 0;

        internal Rect ShadowGeometryBoundsDip =>
            _shadowWindow?.ShadowGeometry?.Bounds ?? Rect.Empty;

        internal Size ShadowCanvasSizeDip =>
            _shadowWindow?.ShadowCanvasSizeDip ?? Size.Empty;

        internal void RegisterBorderShadow(
            Border target,
            DropShadowEffect effect,
            Func<bool> isEnabled = null,
            FrameworkElement effectHost = null)
        {
            if (_disposed || target == null || effect == null) return;

            foreach (ShadowRegistration existing in _registrations)
            {
                if (ReferenceEquals(existing.Target, target)
                    && ReferenceEquals(existing.Effect, effect))
                    return;
            }

            FrameworkElement effectOwner = effectHost ?? target;
            if (ReferenceEquals(effectOwner.Effect, effect))
                effectOwner.Effect = null;

            var registration = new ShadowRegistration
            {
                Target = target,
                Effect = effect,
                IsEnabled = isEnabled
            };
            _registrations.Add(registration);
            target.IsVisibleChanged += _targetVisibleChangedHandler;

            try
            {
                if (!effect.IsFrozen)
                    effect.Changed += _effectChangedHandler;
            }
            catch (InvalidOperationException)
            {
            }

            RefreshVisualSubscriptions();
            _layoutHashSynced = false;
            ScheduleUpdate();
        }

        internal void Invalidate()
        {
            _layoutHashSynced = false;
            ScheduleUpdate();
        }

        internal void OnShadowSourceChanged(object sender, EventArgs e)
        {
            Invalidate();
        }

        internal void SyncShadowBounds()
        {
            if (_disposed || _shadowWindow == null || _hostHwnd == IntPtr.Zero)
                return;

            if (!PInvoke.GetWindowRect(new HWND(_hostHwnd), out RECT rect))
                return;

            _shadowWindow.SetBoundsPx(
                rect.left,
                rect.top,
                Math.Max(1, rect.right - rect.left),
                Math.Max(1, rect.bottom - rect.top));
        }

        internal void SyncShadowZOrder()
        {
            if (_disposed || _shadowWindow == null || _hostHwnd == IntPtr.Zero
                || !_shadowWindow.IsVisible)
                return;

            _shadowWindow.PlaceBelow(_hostHwnd, IsHostTopmost());
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_hostWindow != null)
            {
                _hostWindow.SourceInitialized -= HostWindow_SourceInitialized;
                _hostWindow.Loaded -= HostWindow_Loaded;
                _hostWindow.IsVisibleChanged -= HostWindow_IsVisibleChanged;
                _hostWindow.LocationChanged -= HostWindow_LocationChanged;
                _hostWindow.SizeChanged -= HostWindow_SizeChanged;
                _hostWindow.DpiChanged -= HostWindow_DpiChanged;
                _hostWindow.Closed -= HostWindow_Closed;
                _hostWindow.LayoutUpdated -= _layoutUpdatedHandler;
            }
            if (_layoutSource != null)
                _layoutSource.LayoutUpdated -= _layoutUpdatedHandler;

            DetachHostSource();

            foreach (ShadowRegistration registration in _registrations)
            {
                try
                {
                    registration.Effect.Changed -= _effectChangedHandler;
                }
                catch (InvalidOperationException)
                {
                }
                registration.Target.IsVisibleChanged -= _targetVisibleChangedHandler;
            }
            _registrations.Clear();

            if (OpacityDescriptor != null)
            {
                foreach (UIElement element in _opacityElements)
                    OpacityDescriptor.RemoveValueChanged(element, _opacityChangedHandler);
            }
            _opacityElements.Clear();

            if (RenderTransformDescriptor != null)
            {
                foreach (UIElement element in _renderTransformElements)
                    RenderTransformDescriptor.RemoveValueChanged(element, _renderTransformChangedHandler);
            }
            _renderTransformElements.Clear();

            foreach (Transform transform in _transforms)
                transform.Changed -= _transformChangedHandler;
            _transforms.Clear();

            try
            {
                _shadowWindow?.Close();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
            Helpers.WindowTopmostManager.UnexcludeWindow(_shadowWindow);
            _shadowWindow = null;
        }

        private void HostWindow_SourceInitialized(object sender, EventArgs e)
        {
            if (_hostWindow != null
                && PresentationSource.FromVisual(_hostWindow) is HwndSource source)
                AttachHostSource(source);
        }

        private void HostWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_hostSource == null
                && _hostWindow != null
                && PresentationSource.FromVisual(_hostWindow) is HwndSource source)
                AttachHostSource(source);
            EnsureShadowWindow();
            ScheduleUpdate();
        }

        private void HostWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_hostWindow != null && !_hostWindow.IsVisible)
            {
                HideNow();
                return;
            }
            ScheduleUpdate();
        }

        private void HostWindow_LocationChanged(object sender, EventArgs e)
        {
            SyncShadowBounds();
            SyncShadowZOrder();
        }

        private void HostWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            SyncShadowBounds();
            ScheduleUpdate();
        }

        private void HostWindow_DpiChanged(object sender, DpiChangedEventArgs e)
        {
            SyncShadowBounds();
            ScheduleUpdate();
        }

        private void HostWindow_Closed(object sender, EventArgs e)
        {
            Dispose();
        }

        private void AttachHostSource(HwndSource source)
        {
            if (_disposed || source == null || source.Handle == IntPtr.Zero)
                return;
            if (ReferenceEquals(_hostSource, source))
                return;

            DetachHostSource();
            _hostSource = source;
            _hostHwnd = source.Handle;
            if (_coordinateRoot == null)
                _coordinateRoot = source.RootVisual as Visual ?? _layoutSource;
            source.AddHook(HostWindowProc);

            RefreshVisualSubscriptions();
            EnsureShadowWindow();
            SyncShadowBounds();
            SyncShadowZOrder();
            ScheduleUpdate();
        }

        private void DetachHostSource()
        {
            if (_hostSource != null)
            {
                try { _hostSource.RemoveHook(HostWindowProc); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
            _hostSource = null;
            _hostHwnd = IntPtr.Zero;
        }

        private IntPtr HostWindowProc(
            IntPtr hwnd,
            int msg,
            IntPtr wParam,
            IntPtr lParam,
            ref bool handled)
        {
            if (_disposed) return IntPtr.Zero;

            switch (msg)
            {
                case WmWindowPosChanged:
                    SyncShadowBounds();
                    SyncShadowZOrder();
                    break;
                case WmSize:
                case WmDpiChanged:
                    SyncShadowBounds();
                    ScheduleUpdate();
                    break;
                case WmShowWindow:
                    if (wParam == IntPtr.Zero)
                        HideNow();
                    else
                        ScheduleUpdate();
                    break;
            }
            return IntPtr.Zero;
        }

        private void EnsureShadowWindow()
        {
            if (_disposed || _shadowWindow != null || _hostHwnd == IntPtr.Zero)
                return;
            if (_shadowOwner != null && !_shadowOwner.IsLoaded)
                return;
            if (_hostWindow != null && !_hostWindow.IsLoaded)
                return;

            _shadowWindow = new ClickThroughShadowWindow(_shadowOwner)
            {
                Topmost = IsHostTopmost()
            };
            Helpers.WindowTopmostManager.ExcludeWindow(_shadowWindow);
        }

        private void HideNow()
        {
            _shadowWindow?.ClearShadow();
            _shadowWindow?.HideShadow();
        }

        private void ScheduleUpdate()
        {
            if (_disposed || _updatePending)
                return;

            Dispatcher dispatcher = _layoutSource?.Dispatcher
                ?? _hostWindow?.Dispatcher
                ?? Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return;

            _updatePending = true;
            dispatcher.BeginInvoke(new Action(() =>
            {
                _updatePending = false;
                UpdateShadowVisual();
            }), DispatcherPriority.Render);
        }

        private void OnHostLayoutUpdated(object sender, EventArgs e)
        {
            if (_disposed || _updatePending || !IsHostVisible())
                return;

            ulong hash = ComputeLayoutHash();
            if (_layoutHashSynced && hash == _layoutHash)
                return;
            ScheduleUpdate();
        }

        private void OnVisualValueChanged(object sender, EventArgs e)
        {
            ScheduleUpdate();
        }

        private void OnRenderTransformChanged(object sender, EventArgs e)
        {
            RefreshVisualSubscriptions();
            ScheduleUpdate();
        }

        private void OnTransformChanged(object sender, EventArgs e)
        {
            ScheduleUpdate();
        }

        private void OnTargetVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            _layoutHashSynced = false;
            ScheduleUpdate();
        }

        private void RefreshVisualSubscriptions()
        {
            if (_disposed || _coordinateRoot == null)
                return;

            var activeOpacity = new HashSet<UIElement>(ReferenceEqualityComparer.Instance);
            var activeRenderTransform = new HashSet<UIElement>(ReferenceEqualityComparer.Instance);
            var activeTransforms = new HashSet<Transform>(ReferenceEqualityComparer.Instance);

            void CollectTransformTree(Transform transform)
            {
                if (transform == null || transform.IsFrozen || !activeTransforms.Add(transform))
                    return;

                if (_transforms.Add(transform))
                    transform.Changed += _transformChangedHandler;

                if (transform is TransformGroup group)
                {
                    foreach (Transform child in group.Children)
                        CollectTransformTree(child);
                }
            }

            foreach (ShadowRegistration registration in _registrations)
            {
                DependencyObject current = registration.Target;
                while (current != null)
                {
                    if (current is UIElement element)
                    {
                        activeOpacity.Add(element);
                        if (_opacityElements.Add(element) && OpacityDescriptor != null)
                            OpacityDescriptor.AddValueChanged(element, _opacityChangedHandler);
                        activeRenderTransform.Add(element);
                        if (_renderTransformElements.Add(element) && RenderTransformDescriptor != null)
                            RenderTransformDescriptor.AddValueChanged(element, _renderTransformChangedHandler);
                        CollectTransformTree(element.RenderTransform);
                        if (element is FrameworkElement frameworkElement)
                            CollectTransformTree(frameworkElement.LayoutTransform);
                    }

                    if (ReferenceEquals(current, _coordinateRoot))
                        break;

                    DependencyObject parent;
                    try { parent = VisualTreeHelper.GetParent(current); }
                    catch (InvalidOperationException) { parent = null; }
                    current = parent;
                }
            }

            // 剪枝已移出视觉树或被替换掉的旧元素与旧 Transform 订阅，防止长期保留控件引用
            if (_opacityElements.Count > activeOpacity.Count)
            {
                _opacityElements.RemoveWhere(element =>
                {
                    if (activeOpacity.Contains(element)) return false;
                    OpacityDescriptor?.RemoveValueChanged(element, _opacityChangedHandler);
                    return true;
                });
            }

            if (_renderTransformElements.Count > activeRenderTransform.Count)
            {
                _renderTransformElements.RemoveWhere(element =>
                {
                    if (activeRenderTransform.Contains(element)) return false;
                    RenderTransformDescriptor?.RemoveValueChanged(element, _renderTransformChangedHandler);
                    return true;
                });
            }

            if (_transforms.Count > activeTransforms.Count)
            {
                _transforms.RemoveWhere(transform =>
                {
                    if (activeTransforms.Contains(transform)) return false;
                    transform.Changed -= _transformChangedHandler;
                    return true;
                });
            }
        }

        private void UpdateShadowVisual()
        {
            if (_disposed) return;
            EnsureShadowWindow();
            if (_shadowWindow == null) return;

            if (!IsHostVisible()
                || !TryGetHostClientSizeDip(out double widthDip, out double heightDip))
            {
                _shadowWindow.ClearShadow();
                _shadowWindow.HideShadow();
                return;
            }

            RefreshVisualSubscriptions();
            var specs = new List<ClickThroughShadowSpec>();
            foreach (ShadowRegistration registration in _registrations)
            {
                if (!IsRegistrationEnabled(registration)) continue;

                Border target = registration.Target;
                if (target == null || !target.IsVisible || target.Visibility != Visibility.Visible
                    || target.ActualWidth <= 0.1 || target.ActualHeight <= 0.1)
                    continue;

                if (!TryBuildBorderGeometry(target, out Geometry geometry))
                    continue;

                double elementOpacity = ResolveElementOpacity(target);
                if (elementOpacity <= 0.001) continue;

                DropShadowEffect effect = registration.Effect;
                specs.Add(new ClickThroughShadowSpec(
                    geometry,
                    effect.Color,
                    effect.BlurRadius,
                    effect.ShadowDepth,
                    effect.Direction,
                    effect.Opacity,
                    elementOpacity));
            }

            _layoutHash = ComputeLayoutHash();
            _layoutHashSynced = true;
            if (specs.Count == 0)
            {
                _shadowWindow.ClearShadow();
                _shadowWindow.HideShadow();
                return;
            }

            _shadowWindow.Topmost = IsHostTopmost();
            _shadowWindow.Opacity = 1;
            _shadowWindow.UpdateShadows(specs, widthDip, heightDip);
            SyncShadowBounds();
            _shadowWindow.ShowShadow();
            SyncShadowBounds();
            SyncShadowZOrder();
        }

        private bool IsRegistrationEnabled(ShadowRegistration registration)
        {
            if (registration.IsEnabled == null) return true;
            try { return registration.IsEnabled(); }
            catch { return true; }
        }

        private bool IsHostVisible()
        {
            if (_hostHwnd == IntPtr.Zero || !PInvoke.IsWindowVisible(new HWND(_hostHwnd)))
                return false;
            if (_hostWindow != null && (!_hostWindow.IsLoaded || !_hostWindow.IsVisible))
                return false;
            return _layoutSource == null || _layoutSource.IsVisible;
        }

        private bool IsHostTopmost()
        {
            if (_hostHwnd == IntPtr.Zero) return false;
            int exStyle = PInvoke.GetWindowLong(
                new HWND(_hostHwnd), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            return (exStyle & WsExTopmost) != 0;
        }

        private bool TryGetHostClientSizeDip(out double width, out double height)
        {
            width = 0;
            height = 0;
            if (_hostHwnd == IntPtr.Zero
                || _coordinateRoot == null
                || !PInvoke.GetClientRect(new HWND(_hostHwnd), out RECT client))
                return false;

            DpiScale dpi = VisualTreeHelper.GetDpi(_coordinateRoot);
            width = client.right / dpi.DpiScaleX;
            height = client.bottom / dpi.DpiScaleY;
            return double.IsFinite(width) && double.IsFinite(height)
                && width > 0 && height > 0;
        }

        private bool TryBuildBorderGeometry(Border target, out Geometry geometry)
        {
            geometry = null;
            if (_coordinateRoot == null) return false;

            try
            {
                GeneralTransform transform = target.TransformToAncestor(_coordinateRoot);
                Point origin = transform.Transform(new Point(0, 0));
                Point unitX = transform.Transform(new Point(1, 0));
                Point unitY = transform.Transform(new Point(0, 1));
                double scaleX = (unitX - origin).Length;
                double scaleY = (unitY - origin).Length;
                if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY)
                    || scaleX <= 0 || scaleY <= 0)
                    return false;

                Rect bounds = transform.TransformBounds(new Rect(target.RenderSize));
                if (bounds.Width <= 0.1 || bounds.Height <= 0.1)
                    return false;

                CornerRadius corners = target.CornerRadius;
                double radius = Math.Max(
                    Math.Max(Math.Max(0, corners.TopLeft), Math.Max(0, corners.TopRight)),
                    Math.Max(Math.Max(0, corners.BottomLeft), Math.Max(0, corners.BottomRight)));

                geometry = new RectangleGeometry(bounds, radius * scaleX, radius * scaleY);
                if (geometry.CanFreeze) geometry.Freeze();
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private double ResolveElementOpacity(UIElement target)
        {
            double opacity = 1;
            DependencyObject current = target;
            while (current != null)
            {
                if (current is UIElement element && double.IsFinite(element.Opacity))
                    opacity *= Math.Clamp(element.Opacity, 0, 1);

                if (ReferenceEquals(current, _coordinateRoot))
                    break;

                DependencyObject parent;
                try { parent = VisualTreeHelper.GetParent(current); }
                catch (InvalidOperationException) { parent = null; }
                current = parent;
            }
            return double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0;
        }

        private ulong ComputeLayoutHash()
        {
            const ulong offsetBasis = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offsetBasis;

            void Mix(long value)
            {
                unchecked
                {
                    hash ^= (ulong)value;
                    hash *= prime;
                }
            }

            long Bits(double value)
                => BitConverter.DoubleToInt64Bits(double.IsFinite(value) ? value : 0);

            if (_hostHwnd != IntPtr.Zero
                && PInvoke.GetClientRect(new HWND(_hostHwnd), out RECT client))
            {
                Mix(client.right);
                Mix(client.bottom);
            }

            foreach (ShadowRegistration registration in _registrations)
            {
                Border target = registration.Target;
                if (target == null) continue;

                Mix(IsRegistrationEnabled(registration) ? 1 : 0);
                Mix(target.IsVisible ? 1 : 0);
                Mix(target.Visibility == Visibility.Visible ? 1 : 0);
                Mix(Bits(target.ActualWidth));
                Mix(Bits(target.ActualHeight));

                CornerRadius corners = target.CornerRadius;
                Mix(Bits(corners.TopLeft));
                Mix(Bits(corners.TopRight));
                Mix(Bits(corners.BottomRight));
                Mix(Bits(corners.BottomLeft));

                try
                {
                    if (_coordinateRoot != null)
                    {
                        GeneralTransform transform = target.TransformToAncestor(_coordinateRoot);
                        Point origin = transform.Transform(new Point(0, 0));
                        Point unitX = transform.Transform(new Point(1, 0));
                        Point unitY = transform.Transform(new Point(0, 1));
                        Mix(Bits(origin.X));
                        Mix(Bits(origin.Y));
                        Mix(Bits(unitX.X - origin.X));
                        Mix(Bits(unitX.Y - origin.Y));
                        Mix(Bits(unitY.X - origin.X));
                        Mix(Bits(unitY.Y - origin.Y));
                    }
                }
                catch (InvalidOperationException)
                {
                    Mix(-1);
                }
            }

            return hash;
        }
    }
}
