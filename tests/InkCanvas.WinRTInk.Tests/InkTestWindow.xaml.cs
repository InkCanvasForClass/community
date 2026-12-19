using Ink_Canvas.Ink.WinRT;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Devices.Input;
using Windows.UI.Input.Inking;
using PointerEventArgs = Windows.UI.Core.PointerEventArgs;

namespace InkCanvas.WinRTInk.Tests
{
    public partial class InkTestWindow : Window
    {
        private enum TestMode { Write, PassThrough, Hidden }

        private static readonly WinRTStrokeStyleSnapshot InkStyle = new WinRTStrokeStyleSnapshot(
            Colors.DodgerBlue, 4, 4, isHighlighter: false, ignorePressure: false,
            tipRectangle: false, useVelocityBrushTip: false, isLaser: false);

        private const long DryFenceKey = 0;
        private readonly ChromeInputForwarder _forwarder = new ChromeInputForwarder();
        private volatile TestMode _mode;
        private volatile GeometrySnapshot _geometry;
        private volatile bool _overlayVisible;
        private IntPtr _ownerHwnd;
        private WetInkOverlayWindow _overlay;
        private WinRTInkHost _host;
        private WpfRenderFrameFence _frameFence;
        private Exception _failure;
        private bool _dryPending;
        private Point _lastForwardPoint; // Ink thread only.
        private int _chromeClicks;
        private int _canvasClicks;
        private int _forwardAttempts;
        private int _floatingBarClicks;
        private bool _refreshingGeometry;
        private FloatingBarWindow _floatingBar;

        public InkTestWindow()
        {
            InitializeComponent();
            UpdateCounts();
            Loaded += (_, _) => StartInk();
            LayoutUpdated += (_, _) => RefreshGeometry();
            LocationChanged += (_, _) => RefreshGeometry();
            StateChanged += (_, _) => RefreshGeometry();
            IsVisibleChanged += (_, _) => RefreshGeometry();
            DpiChanged += (_, _) => Dispatcher.InvokeAsync(RefreshGeometry, DispatcherPriority.Loaded);
        }

        private void StartInk()
        {
            if (_host != null || _failure != null)
                return;

            try
            {
                _ownerHwnd = new WindowInteropHelper(this).Handle;
                var geometry = CaptureGeometry();
                var gate = new WinRTInkInputGate(
                    classifyPointer: ClassifyPointer,
                    onChromePointerDown: ForwardDown, onChromePointerMove: ForwardMove, onChromePointerRelease: ForwardUp,
                    onTouchPointerPress: null, onTouchPointerMove: null, onTouchPointerRelease: null,
                    onInkPointerPress: null, onInkPointerMove: null, onInkPointerRelease: null,
                    onTwoFingerGestureStarted: null, onTwoFingerGestureDelta: null, onTwoFingerGestureCompleted: null,
                    onStrokeEnded: _ => { }, onStrokeCanceled: () => { });

                _frameFence = new WpfRenderFrameFence(Dispatcher);
                _overlay = new WetInkOverlayWindow(_ownerHwnd, IsInkHit);
                _host = new WinRTInkHost(_overlay, gate)
                {
                    OnDryAvailable = CommitDryStrokes,
                    OnDryFailed = ReportInkFailure
                };
                SetOverlayBounds(geometry.Surface);
                _host.Start(_ownerHwnd, geometry.CreateConfig());
                _geometry = geometry;
                StatusText.Text = Strings.Ready;
                RefreshGeometry();
            }
            catch (Exception ex)
            {
                ReportInkFailure(ex);
            }
        }

        private Int32Rect SyncFloatingBar(GeometrySnapshot geometry)
        {
            if (FloatingBarToggle.IsChecked != true)
            {
                _floatingBar?.Hide();
                return Int32Rect.Empty;
            }

            if (_floatingBar == null)
            {
                _floatingBar = new FloatingBarWindow { Owner = this, Topmost = Topmost };
                _floatingBar.ProbeClicked += (_, _) =>
                {
                    _floatingBarClicks++;
                    UpdateCounts();
                };
            }

            return _floatingBar.ShowOver(geometry.Canvas, geometry.DpiX, geometry.DpiY);
        }

        private void RefreshGeometry()
        {
            var previous = _geometry;
            if (previous == null || _refreshingGeometry)
                return;

            _refreshingGeometry = true;
            try
            {
                if (!IsVisible || WindowState == WindowState.Minimized ||
                    TestSurface.ActualWidth <= 0 || TestSurface.ActualHeight <= 0)
                {
                    SetOverlayVisible(false);
                    _floatingBar?.Hide();
                    return;
                }

                var next = CaptureGeometry();
                next = next with { FloatingBar = SyncFloatingBar(next) };
                if (next != previous)
                {
                    if (next.Surface != previous.Surface)
                        SetOverlayBounds(next.Surface);
                    _geometry = next;
                    if (next.Surface.Width != previous.Surface.Width || next.Surface.Height != previous.Surface.Height)
                        _host.SetSize(next.Surface.Width, next.Surface.Height);
                    if (next.DpiX != previous.DpiX || next.DpiY != previous.DpiY)
                        _host.UpdateDrawingAttributes(next.CreateConfig().ToInkDrawingAttributes());
                }

                SetOverlayVisible(_mode != TestMode.Hidden);
            }
            catch (Exception ex)
            {
                ReportInkFailure(ex);
            }
            finally
            {
                _refreshingGeometry = false;
            }
        }

        private GeometrySnapshot CaptureGeometry()
        {
            var dpi = VisualTreeHelper.GetDpi(DryInk);
            return new GeometrySnapshot(NativeWindow.ScreenBounds(TestSurface), NativeWindow.ScreenBounds(DryInk),
                dpi.DpiScaleX, dpi.DpiScaleY);
        }

        private void SetOverlayBounds(Int32Rect bounds) =>
            _overlay.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);

        private void SetOverlayVisible(bool visible)
        {
            if (_overlayVisible == visible)
                return;

            _overlayVisible = visible;
            _overlay.SetOnScreen(visible);
            if (!visible)
                EndDry();
        }

        private bool IsInkHit(int x, int y)
        {
            var geometry = _geometry;
            return _overlayVisible && _mode == TestMode.Write && geometry != null && geometry.IsWritingPoint(x, y);
        }

        private PointerGateResult ClassifyPointer(PointerEventArgs e)
        {
            // Only the UI thread reads WPF geometry; the ink thread uses its pixel snapshot.
            var geometry = _geometry;
            var mode = _mode;
            var result = PointerGateResult.BlockSilently;
            if (_overlayVisible && geometry != null && TryGetPointerPosition(e, out var point) &&
                NativeWindow.Contains(geometry.Surface, point.X, point.Y))
            {
                result = mode == TestMode.Write && geometry.IsWritingPoint(point.X, point.Y)
                    ? PointerGateResult.AllowInk
                    : PointerGateResult.BlockAndForward;
            }

            var device = e.CurrentPoint.PointerDevice.PointerDeviceType;
            Dispatcher.InvokeAsync(() =>
            {
                var deviceLabel = device switch
                {
                    PointerDeviceType.Mouse => Strings.MouseInput,
                    PointerDeviceType.Touch => Strings.TouchInput,
                    PointerDeviceType.Pen => Strings.PenInput,
                    _ => device.ToString()
                };
                var decision = result switch
                {
                    PointerGateResult.AllowInk => Strings.AllowInk,
                    PointerGateResult.BlockAndForward => Strings.BlockAndForward,
                    _ => Strings.BlockSilently
                };
                LastGateText.Text = Strings.Format(nameof(Strings.LastGateFormat), deviceLabel, decision);
            });
            return result;
        }

        private bool TryGetPointerPosition(PointerEventArgs e, out Point point)
        {
            var overlayHwnd = _overlay?.OverlayHandle ?? IntPtr.Zero;
            if (overlayHwnd != IntPtr.Zero && NativeWindow.TryGetBounds(overlayHwnd, out var bounds))
            {
                var position = e.CurrentPoint.Position;
                point = new Point(bounds.X + position.X, bounds.Y + position.Y);
                return true;
            }

            point = default;
            return false;
        }

        private void ForwardDown(PointerEventArgs e)
        {
            if (!TryGetPointerPosition(e, out _lastForwardPoint))
                return;

            _forwarder.ForwardDown(_lastForwardPoint.X, _lastForwardPoint.Y, _ownerHwnd, _overlay);
            // A forwarded press is only an attempt. Only the actual WPF Click increments a target counter.
            Dispatcher.InvokeAsync(() =>
            {
                _forwardAttempts++;
                UpdateCounts();
            });
        }

        private void ForwardMove(PointerEventArgs e)
        {
            if (!TryGetPointerPosition(e, out var point))
                return;

            _lastForwardPoint = point;
            _forwarder.ForwardMove(point.X, point.Y);
        }

        private void ForwardUp(PointerEventArgs e)
        {
            var point = TryGetPointerPosition(e, out var position) ? position : _lastForwardPoint;
            _forwarder.ForwardUp(point.X, point.Y);
        }

        private void CommitDryStrokes(IReadOnlyList<IReadOnlyList<InkPoint>> batch)
        {
            if (_host == null)
                return;

            _dryPending = true;
            var waitingForFrame = false;
            try
            {
                if (_mode != TestMode.Write || _geometry == null)
                    return;

                var config = _geometry.CreateConfig();
                var before = DryInk.Strokes.Count;
                foreach (var inkPoints in batch)
                {
                    if (inkPoints.Count != 0)
                        DryInk.Strokes.Add(WinRTStrokeConverter.CreateStroke(
                            inkPoints, config.Style, config.DpiScaleX, config.DpiScaleY, config.CanvasOriginDip));
                }
                UpdateCounts();

                if (DryInk.Strokes.Count > before && _overlayVisible)
                {
                    _frameFence.Arm(DryFenceKey, () =>
                    {
                        try { EndDry(); }
                        catch (Exception ex) { ReportInkFailure(ex); }
                    });
                    waitingForFrame = true;
                }
            }
            finally
            {
                if (!waitingForFrame)
                    EndDry();
            }
        }

        private void EndDry()
        {
            if (!_dryPending)
                return;

            _dryPending = false;
            _frameFence.Cancel(DryFenceKey);
            _host.QueueEndDry();
        }

        private void ModeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox { SelectedIndex: >= 0 } selector)
                return;

            _mode = (TestMode)selector.SelectedIndex;
            RefreshGeometry();
        }

        private void CanvasProbe_Click(object sender, RoutedEventArgs e)
        {
            _canvasClicks++;
            UpdateCounts();
        }

        private void ChromeProbe_Click(object sender, RoutedEventArgs e)
        {
            _chromeClicks++;
            UpdateCounts();
        }

        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            DryInk.Strokes.Clear();
            _chromeClicks = _canvasClicks = _forwardAttempts = 0;
            _floatingBarClicks = 0;
            LastGateText.Text = Strings.NoGateInput;
            UpdateCounts();
        }

        private void FloatingBarToggle_Toggled(object sender, RoutedEventArgs e) => RefreshGeometry();

        private void UpdateCounts() => CountsText.Text = Strings.Format(nameof(Strings.CountsFormat),
            DryInk.Strokes.Count, _chromeClicks, _canvasClicks, _forwardAttempts, _floatingBarClicks);

        private void ReportInkFailure(Exception ex)
        {
            _failure ??= ex;
            StatusText.Text = Strings.Format(nameof(Strings.InkFailureFormat), ex.GetBaseException().Message);
            StatusText.ToolTip = ex.ToString();
            Console.Error.WriteLine(ex);
            ReleaseInk();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!e.Cancel)
                ReleaseInk();
        }

        private void ReleaseInk()
        {
            if (_overlay == null)
                return;

            _geometry = null;
            try
            {
                _floatingBar?.Close();
                _floatingBar = null;
                SetOverlayVisible(false);
                EndDry();
            }
            finally
            {
                _frameFence.Dispose();
                try { _host?.Dispose(); }
                finally { _overlay.Dispose(); }
                _host = null;
                _overlay = null;
            }
        }

        internal (IntPtr Overlay, IntPtr Toolbar) VerifySmoke()
        {
            if (_host?.Presenter == null || !_overlayVisible || _floatingBar?.IsVisible != true)
                throw new InvalidOperationException(Strings.PresenterNotReady, _failure);

            var hwnd = _overlay.OverlayHandle;
            var surface = _geometry.Surface;
            if (!NativeWindow.TryGetBounds(hwnd, out var bounds) || bounds != surface)
                throw new InvalidOperationException(Strings.Format(nameof(Strings.SmokeCheckFormat), "GetWindowRect", surface, bounds));

            var toolbarHwnd = _floatingBar.Handle;
            var toolbar = _geometry.FloatingBar;
            var canvas = NativeWindow.ScreenBounds(CanvasProbeButton);
            var chrome = NativeWindow.ScreenBounds(ChromeProbeButton);
            CheckCloaking(hwnd, expected: false);
            CheckHit(hwnd, canvas, expected: NativeWindow.HtClient);
            CheckHit(hwnd, chrome, expected: NativeWindow.HtTransparent);
            CheckHit(toolbarHwnd, toolbar, expected: NativeWindow.HtClient);
            CheckHit(hwnd, toolbar, expected: NativeWindow.HtTransparent);
            var toolbarMargin = new Int32Rect(toolbar.X - 1, toolbar.Y, 1, 1);
            CheckHit(toolbarHwnd, toolbarMargin, expected: NativeWindow.HtTransparent);
            CheckHit(hwnd, toolbarMargin, expected: NativeWindow.HtClient);

            ModeSelector.SelectedIndex = (int)TestMode.PassThrough;
            CheckCloaking(hwnd, expected: false);
            CheckHit(hwnd, canvas, expected: NativeWindow.HtTransparent);
            CheckHit(hwnd, chrome, expected: NativeWindow.HtTransparent);

            ModeSelector.SelectedIndex = (int)TestMode.Hidden;
            CheckCloaking(hwnd, expected: true);
            CheckHit(toolbarHwnd, toolbar, expected: NativeWindow.HtClient);

            ModeSelector.SelectedIndex = (int)TestMode.Write;
            CheckCloaking(hwnd, expected: false);
            CheckHit(hwnd, canvas, expected: NativeWindow.HtClient);
            return (hwnd, toolbarHwnd);
        }

        private void CheckHit(IntPtr hwnd, Int32Rect bounds, int expected)
        {
            var actual = NativeWindow.HitTest(hwnd, bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            if (actual != expected)
                throw new InvalidOperationException(Strings.Format(nameof(Strings.SmokeCheckFormat),
                    $"WM_NCHITTEST ({_mode}, {bounds})", expected, actual));
        }

        private void CheckCloaking(IntPtr hwnd, bool expected)
        {
            var actual = NativeWindow.IsCloaked(hwnd);
            if (actual != expected)
                throw new InvalidOperationException(Strings.Format(nameof(Strings.SmokeCheckFormat),
                    $"DWMWA_CLOAKED ({_mode})", expected, actual));
        }

        private sealed record GeometrySnapshot(Int32Rect Surface, Int32Rect Canvas, double DpiX, double DpiY)
        {
            public Int32Rect FloatingBar { get; init; }

            public bool IsWritingPoint(double x, double y) =>
                NativeWindow.Contains(Canvas, x, y) && !NativeWindow.Contains(FloatingBar, x, y);

            public WinRTInkConfig CreateConfig() => new WinRTInkConfig(Surface.Width, Surface.Height, InkStyle,
                DpiX, DpiY, new Point((Canvas.X - Surface.X) / DpiX, (Canvas.Y - Surface.Y) / DpiY));
        }
    }
}
