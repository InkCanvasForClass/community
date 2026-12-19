using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// Base class for custom-chrome HandyControls windows (Settings, OOBE, OOBE Preset).
    /// Prevents HandyControl.Controls.Window from inflating maximized Padding / NonClientAreaHeight,
    /// keeps a single managed WindowChrome instance, strips WS_SYSMENU so native caption buttons
    /// never duplicate the custom WPF buttons, clamps maximized bounds to rcWork, and fixes
    /// Windows 11 Snap Layouts hit-testing for Per-Monitor V2 DPI and negative monitor coordinates.
    /// </summary>
    public class HandyChromeWindow : HandyControl.Controls.Window
    {
        private const int WM_GETMINMAXINFO = 0x0024;
        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const int WM_STYLECHANGING = 0x007C;
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int WM_NCMOUSELEAVE = 0x02A2;
        private const int HTCLIENT = 1;
        private const int HTCAPTION = 2;
        private const int HTMAXBUTTON = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct StyleStruct
        {
            public int StyleOld;
            public int StyleNew;
        }

        private static readonly Brush Win10DarkBackdropBorderBrush = CreateFrozenBrush(0x2E, 0xFF, 0xFF, 0xFF);
        private static readonly Brush Win10LightBackdropBorderBrush = CreateFrozenBrush(0x33, 0x00, 0x00, 0x00);
        private static readonly Brush Win10DarkSolidBorderBrush = CreateFrozenBrush(0xFF, 0x3F, 0x3F, 0x3F);
        private static readonly Brush Win10LightSolidBorderBrush = CreateFrozenBrush(0xFF, 0xB8, 0xB8, 0xB8);

        private WindowChrome _managedChrome;
        private ChromeGlassMode _chromeGlassMode = ChromeGlassMode.ShadowOnly;
        private double _baseNonClientAreaHeight = 48.0;
        private bool _inBaseStateChanged;
        private bool _regionClearQueued;
        private HwndSource _chromeHwndSource;
        private Button _maxButton;
        private Button _restoreButton;
        private Button _hoveredSnapButton;

        static HandyChromeWindow()
        {
            Control.PaddingProperty.OverrideMetadata(
                typeof(HandyChromeWindow),
                new FrameworkPropertyMetadata(default(Thickness), null, CoercePadding));

            NonClientAreaHeightProperty.OverrideMetadata(
                typeof(HandyChromeWindow),
                new PropertyMetadata(48.0, null, CoerceNonClientAreaHeight));

            Control.BorderThicknessProperty.OverrideMetadata(
                typeof(HandyChromeWindow),
                new FrameworkPropertyMetadata(default(Thickness), null, CoerceBorderThickness));

            WindowChrome.WindowChromeProperty.OverrideMetadata(
                typeof(HandyChromeWindow),
                new PropertyMetadata(null, null, CoerceWindowChrome));
        }

        public HandyChromeWindow()
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            EnsureManagedChrome();
            CoerceValue(PaddingProperty);
            CoerceValue(BorderThicknessProperty);
        }

        private static Brush CreateFrozenBrush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static object CoercePadding(DependencyObject d, object baseValue)
        {
            return default(Thickness);
        }

        private static object CoerceNonClientAreaHeight(DependencyObject d, object baseValue)
        {
            if (d is not HandyChromeWindow window)
            {
                return baseValue;
            }

            if (!window.ShowNonClientArea || window.IsFullScreen)
            {
                return 0.0;
            }

            if (window._inBaseStateChanged)
            {
                return window._baseNonClientAreaHeight > 0.0
                    ? window._baseNonClientAreaHeight
                    : 48.0;
            }

            if (window.WindowState == WindowState.Maximized &&
                baseValue is double maximizedHeight &&
                window._baseNonClientAreaHeight > 0.0 &&
                Math.Abs(maximizedHeight - (window._baseNonClientAreaHeight + 8.0)) < 0.5)
            {
                return window._baseNonClientAreaHeight;
            }

            if (baseValue is double height && double.IsFinite(height) && height > 0.0)
            {
                window._baseNonClientAreaHeight = height;
                return height;
            }

            return window._baseNonClientAreaHeight > 0.0
                ? window._baseNonClientAreaHeight
                : 48.0;
        }

        private static object CoerceBorderThickness(DependencyObject d, object baseValue)
        {
            if (HandyWindowChromeHelper.IsWindows11OrGreater)
            {
                return default(Thickness);
            }

            if (d is HandyChromeWindow window && window.WindowState == WindowState.Maximized)
            {
                return default(Thickness);
            }

            return new Thickness(1);
        }

        private static object CoerceWindowChrome(DependencyObject d, object baseValue)
        {
            if (d is HandyChromeWindow window)
            {
                return window.EnsureManagedChrome();
            }

            return baseValue;
        }

        internal void SetChromeGlassMode(ChromeGlassMode mode)
        {
            _chromeGlassMode = mode;
            EnsureManagedChrome();

            if (mode == ChromeGlassMode.None)
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    ScheduleClearRegionIfNeeded(hwnd);
                }
            }
        }

        internal void EnsureChromeSynced()
        {
            CoerceValue(PaddingProperty);
            CoerceValue(NonClientAreaHeightProperty);
            CoerceValue(BorderThicknessProperty);
            EnsureManagedChrome();
            CoerceValue(WindowChrome.WindowChromeProperty);
        }

        internal void ApplyWindowFrameAppearance(bool isDark, bool backdropApplied)
        {
            CoerceValue(BorderThicknessProperty);

            if (!HandyWindowChromeHelper.IsWindows11OrGreater)
            {
                BorderBrush = isDark
                    ? (backdropApplied ? Win10DarkBackdropBorderBrush : Win10DarkSolidBorderBrush)
                    : (backdropApplied ? Win10LightBackdropBorderBrush : Win10LightSolidBorderBrush);
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                HandyWindowChromeHelper.ApplyNativeChromeAttributes(
                    hwnd, ResizeMode, triggerFrameChanged: false);
            }
        }

        private WindowChrome EnsureManagedChrome()
        {
            // Called via CoerceWindowChrome during base HandyControl.Controls.Window() ctor
            // before field initializers would matter on non-static defaults; guard safely.
            if (_managedChrome == null)
            {
                _managedChrome = new WindowChrome();
            }

            double captionHeight = 0.0;
            if (ShowNonClientArea && !IsFullScreen)
            {
                double currentHeight = NonClientAreaHeight;
                if (double.IsFinite(currentHeight) && currentHeight > 0.0)
                {
                    captionHeight = currentHeight;
                }
                else
                {
                    captionHeight = _baseNonClientAreaHeight > 0.0
                        ? _baseNonClientAreaHeight
                        : 48.0;
                }
            }

            var resizeBorder =
                WindowState == WindowState.Maximized ||
                ResizeMode == ResizeMode.NoResize ||
                ResizeMode == ResizeMode.CanMinimize
                    ? default(Thickness)
                    : new Thickness(6.0);

            var glassFrame = HandyWindowChromeHelper.ToGlassFrameThickness(_chromeGlassMode);

            if (_managedChrome.UseAeroCaptionButtons)
                _managedChrome.UseAeroCaptionButtons = false;
            if (_managedChrome.NonClientFrameEdges != NonClientFrameEdges.None)
                _managedChrome.NonClientFrameEdges = NonClientFrameEdges.None;
            if (_managedChrome.CornerRadius != default(CornerRadius))
                _managedChrome.CornerRadius = default(CornerRadius);
            if (Math.Abs(_managedChrome.CaptionHeight - captionHeight) > 0.01)
                _managedChrome.CaptionHeight = captionHeight;
            if (_managedChrome.ResizeBorderThickness != resizeBorder)
                _managedChrome.ResizeBorderThickness = resizeBorder;
            if (_managedChrome.GlassFrameThickness != glassFrame)
                _managedChrome.GlassFrameThickness = glassFrame;

            return _managedChrome;
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _maxButton = GetTemplateChild("ButtonMax") as Button;
            _restoreButton = GetTemplateChild("ButtonRestore") as Button;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            // Let HandyControl.Controls.Window attach its hook first, then attach ours
            // so WPF's LIFO HwndSource hook dispatch calls ChromeWndProc first.
            base.OnSourceInitialized(e);

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            var source = HwndSource.FromHwnd(hwnd);
            if (source != null && !ReferenceEquals(_chromeHwndSource, source))
            {
                _chromeHwndSource?.RemoveHook(ChromeWndProc);
                _chromeHwndSource = source;
                _chromeHwndSource.AddHook(ChromeWndProc);
            }

            HandyWindowChromeHelper.ApplyNativeChromeAttributes(
                hwnd, ResizeMode, triggerFrameChanged: true);
            EnsureChromeSynced();
            ScheduleClearRegionIfNeeded(hwnd);
        }

        protected override void OnStateChanged(EventArgs e)
        {
            ClearSnapButtonHover();

            double savedNonClientHeight = _baseNonClientAreaHeight;
            _inBaseStateChanged = true;
            try
            {
                base.OnStateChanged(e);
            }
            finally
            {
                _inBaseStateChanged = false;
            }

            if (ShowNonClientArea && !IsFullScreen && savedNonClientHeight > 0.0 &&
                Math.Abs(NonClientAreaHeight - savedNonClientHeight) > 0.01)
            {
                SetCurrentValue(NonClientAreaHeightProperty, savedNonClientHeight);
            }

            EnsureChromeSynced();

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                HandyWindowChromeHelper.ApplyNativeChromeAttributes(
                    hwnd, ResizeMode, triggerFrameChanged: false);
                ScheduleClearRegionIfNeeded(hwnd);
            }
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);

            if (e.Property == ResizeModeProperty)
            {
                EnsureChromeSynced();
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    HandyWindowChromeHelper.ApplyNativeChromeAttributes(
                        hwnd, ResizeMode, triggerFrameChanged: true);
                }
            }
            else if (e.Property == ShowNonClientAreaProperty ||
                     e.Property == IsFullScreenProperty ||
                     e.Property == NonClientAreaHeightProperty)
            {
                EnsureManagedChrome();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            ClearSnapButtonHover();
            if (_chromeHwndSource != null)
            {
                _chromeHwndSource.RemoveHook(ChromeWndProc);
                _chromeHwndSource = null;
            }

            base.OnClosed(e);
        }

        private void ScheduleClearRegionIfNeeded(IntPtr hwnd)
        {
            if (!HandyWindowChromeHelper.IsWindows11OrGreater || hwnd == IntPtr.Zero)
            {
                return;
            }

            if (_regionClearQueued) return;
            _regionClearQueued = true;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                _regionClearQueued = false;
                var currentHwnd = new WindowInteropHelper(this).Handle;
                if (currentHwnd != IntPtr.Zero)
                {
                    HandyWindowChromeHelper.ClearWindowRegionOnWin11(currentHwnd);
                }
            }), DispatcherPriority.Send);
        }

        private IntPtr ChromeWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (msg)
            {
                case WM_STYLECHANGING:
                    if (wParam.ToInt32() == HandyWindowChromeHelper.GWL_STYLE && lParam != IntPtr.Zero)
                    {
                        var styleStruct = Marshal.PtrToStructure<StyleStruct>(lParam);
                        int target = HandyWindowChromeHelper.ComputeTargetWindowStyle(
                            styleStruct.StyleNew, ResizeMode);
                        if (target != styleStruct.StyleNew)
                        {
                            styleStruct.StyleNew = target;
                            Marshal.StructureToPtr(styleStruct, lParam, false);
                        }
                    }
                    return IntPtr.Zero;

                case WM_GETMINMAXINFO:
                    HandyWindowChromeHelper.ApplyAutoHideWorkAreaMinMaxInfo(hwnd, lParam);
                    // Never mark handled: WPF's Window.WmGetMinMaxInfo still needs to run.
                    return IntPtr.Zero;

                case WM_NCCALCSIZE:
                    if (wParam != IntPtr.Zero &&
                        HandyWindowChromeHelper.TryApplyMaximizedNcCalcSize(hwnd, lParam))
                    {
                        handled = true;
                        return IntPtr.Zero;
                    }
                    return IntPtr.Zero;

                case WM_WINDOWPOSCHANGED:
                    if (HandyWindowChromeHelper.IsWindows11OrGreater &&
                        _chromeGlassMode == ChromeGlassMode.None)
                    {
                        ScheduleClearRegionIfNeeded(hwnd);
                    }
                    return IntPtr.Zero;

                case WM_NCHITTEST:
                    return HandleNcHitTest(hwnd, lParam, ref handled);

                case WM_NCLBUTTONDOWN:
                    return HandleSnapLayoutButtonDown(lParam, ref handled);

                case WM_NCMOUSELEAVE:
                    ClearSnapButtonHover();
                    return IntPtr.Zero;
            }

            return IntPtr.Zero;
        }

        private Button GetActiveSnapButton()
        {
            if (!HandyWindowChromeHelper.IsWindows11OrGreater || !ShowNonClientArea || !ShowMaxButton)
            {
                return null;
            }

            if (ResizeMode != ResizeMode.CanResize && ResizeMode != ResizeMode.CanResizeWithGrip)
            {
                return null;
            }

            var button = WindowState == WindowState.Maximized ? _restoreButton : _maxButton;
            if (button == null || !button.IsVisible || button.ActualWidth <= 0 || button.ActualHeight <= 0)
            {
                return null;
            }

            return button;
        }

        private bool IsPointInButton(Button button, IntPtr lParam)
        {
            try
            {
                long raw = lParam.ToInt64();
                int x = unchecked((short)(raw & 0xFFFF));
                int y = unchecked((short)((raw >> 16) & 0xFFFF));

                var topLeft = button.PointToScreen(new Point(0, 0));
                var bottomRight = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
                var bounds = new Rect(topLeft, bottomRight);
                return bounds.Contains(new Point(x, y));
            }
            catch
            {
                return false;
            }
        }

        private IntPtr HandleNcHitTest(IntPtr hwnd, IntPtr lParam, ref bool handled)
        {
            IntPtr snapResult = HandleSnapLayoutHitTest(lParam, ref handled);
            if (handled)
            {
                return snapResult;
            }

            if (!HandyWindowChromeHelper.IsWindowMaximized(hwnd))
            {
                return IntPtr.Zero;
            }

            long raw = lParam.ToInt64();
            int x = unchecked((short)(raw & 0xFFFF));
            int y = unchecked((short)((raw >> 16) & 0xFFFF));

            Point clientPoint;
            try
            {
                clientPoint = PointFromScreen(new Point(x, y));
            }
            catch
            {
                return IntPtr.Zero;
            }

            var hit = InputHitTest(clientPoint);
            for (var current = hit as DependencyObject;
                 current != null;
                 current = current is Visual
                     ? VisualTreeHelper.GetParent(current)
                     : LogicalTreeHelper.GetParent(current))
            {
                if (current is IInputElement inputElement &&
                    WindowChrome.GetIsHitTestVisibleInChrome(inputElement))
                {
                    handled = true;
                    return new IntPtr(HTCLIENT);
                }
            }

            double captionHeight = ShowNonClientArea && !IsFullScreen ? NonClientAreaHeight : 0.0;
            handled = true;
            return clientPoint.Y >= 0 && clientPoint.Y < captionHeight
                ? new IntPtr(HTCAPTION)
                : new IntPtr(HTCLIENT);
        }

        private IntPtr HandleSnapLayoutHitTest(IntPtr lParam, ref bool handled)
        {
            var button = GetActiveSnapButton();
            if (button == null)
            {
                ClearSnapButtonHover();
                return IntPtr.Zero;
            }

            if (IsPointInButton(button, lParam))
            {
                SetSnapButtonHover(button);
                handled = true;
                return new IntPtr(HTMAXBUTTON);
            }

            ClearSnapButtonHover();
            return IntPtr.Zero;
        }

        private IntPtr HandleSnapLayoutButtonDown(IntPtr lParam, ref bool handled)
        {
            var button = GetActiveSnapButton();
            if (button == null || !IsPointInButton(button, lParam))
            {
                return IntPtr.Zero;
            }

            ClearSnapButtonHover();
            handled = true;
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            return IntPtr.Zero;
        }

        private void SetSnapButtonHover(Button button)
        {
            if (ReferenceEquals(_hoveredSnapButton, button)) return;
            ClearSnapButtonHover();
            _hoveredSnapButton = button;
            button.Background = OtherButtonHoverBackground;
            button.Foreground = OtherButtonHoverForeground ?? OtherButtonForeground;
        }

        private void ClearSnapButtonHover()
        {
            var button = _hoveredSnapButton;
            if (button == null) return;
            _hoveredSnapButton = null;
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.ForegroundProperty);
        }
    }
}
