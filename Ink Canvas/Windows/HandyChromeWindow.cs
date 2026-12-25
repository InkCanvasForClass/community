using Ink_Canvas.Helpers;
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
    /// Shared custom-chrome base for HandyControls windows.
    /// Owns the WindowWin10 title bar style, theme/backdrop synchronization, and native chrome hooks.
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
        private ResourceDictionary _chromeSurfaceResources;
        private Brush _chromeBackdropSurfaceBrush = Brushes.Transparent;
        private bool _chromeAppearanceInitialized;
        private bool _chromeBackdropReapplyQueued;
        private bool _chromeBackdropReapplyFromMinimized;
        private WindowState _chromeLastWindowState = WindowState.Normal;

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
            ShowNonClientArea = true;
            NonClientAreaHeight = 48.0;
            TitleMargin = new Thickness(10.0, 0.0, 0.0, 0.0);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            EnsureManagedChrome();
            CoerceValue(PaddingProperty);
            CoerceValue(BorderThicknessProperty);
        }

        /// <summary>当前窗口是否按深色主题渲染。</summary>
        public bool ChromeIsDark { get; private set; } = true;

        /// <summary>当前窗口是否成功应用了系统背景或传统亚克力。</summary>
        public bool ChromeBackdropActive { get; private set; }

        /// <summary>当前背景是否使用传统 AccentPolicy 路径。</summary>
        public bool ChromeBackdropUsesLegacyAccent { get; private set; }

        /// <summary>当前窗口记录的背景名称。</summary>
        public string ChromeBackdropName { get; private set; } = "None";

        /// <summary>窗口是否已经完成首次外观初始化。</summary>
        public bool HasChromeAppearance => _chromeAppearanceInitialized;

        /// <summary>窗口是否已经应用过至少一次背景。</summary>
        public bool HasChromeBackdrop { get; private set; }

        /// <summary>
        /// 应用窗口外观。首次调用负责主题、WindowWin10 样式和背景初始化，
        /// 后续调用按当前设置刷新主题与背景。
        /// </summary>
        protected bool ApplyChromeAppearance(Ink_Canvas.Settings settings)
        {
            return ApplyChromeAppearance(
                settings,
                settings?.Appearance?.WindowBackdrop ?? "None");
        }

        /// <summary>应用窗口外观，并指定本次要应用的背景名称。</summary>
        protected bool ApplyChromeAppearance(
            Ink_Canvas.Settings settings,
            string backdropName)
        {
            _chromeAppearanceInitialized = true;
            ApplyChromeThemeCore(settings, reapplyBackdrop: false);
            ApplyChromeBackdropCore(
                backdropName,
                WindowBackdropHelper.ResolveConfiguredBackdropOpacity(settings));
            return ChromeIsDark;
        }

        /// <summary>重新解析并应用主题，同时刷新当前背景。</summary>
        protected bool ApplyChromeTheme(Ink_Canvas.Settings settings)
        {
            return ApplyChromeThemeCore(settings, reapplyBackdrop: _chromeAppearanceInitialized);
        }

        /// <summary>
        /// 应用指定背景。只在窗口外观已初始化后调用；返回本次 DWM 应用结果。
        /// </summary>
        internal WindowBackdropHelper.WindowBackdropResult ApplyChromeBackdrop(string backdropName)
        {
            return ApplyChromeBackdropCore(backdropName);
        }

        /// <summary>
        /// 只刷新当前背景的着色透明度；原生材质无需重设 DWM 属性，
        /// 传统 AccentPolicy 也只更新 GradientColor，避免拖动设置滑杆时闪黑帧。
        /// </summary>
        internal void RefreshChromeBackdrop(double? opacity = null)
        {
            if (!_chromeAppearanceInitialized || !HasChromeBackdrop) return;

            var resolvedOpacity = WindowBackdropHelper.NormalizeBackdropOpacity(
                opacity ?? WindowBackdropHelper.ResolveConfiguredBackdropOpacity());
            if (!ChromeBackdropActive)
            {
                SyncChromeSurface();
                return;
            }

            if (!ChromeBackdropUsesLegacyAccent)
            {
                _chromeBackdropSurfaceBrush = WindowBackdropHelper.GetBackdropSurfaceBrush(
                    this,
                    ChromeBackdropName,
                    ChromeIsDark,
                    resolvedOpacity,
                    new WindowBackdropHelper.WindowBackdropResult(true, false));
                SyncChromeSurface();
                return;
            }

            var wasActive = ChromeBackdropActive;
            var applied = WindowBackdropHelper.ReapplyLegacyEffect(
                this,
                ChromeBackdropName,
                ChromeIsDark,
                resolvedOpacity,
                forceReset: false);
            ChromeBackdropActive = applied;
            ChromeBackdropUsesLegacyAccent = applied;
            _chromeBackdropSurfaceBrush = applied
                ? WindowBackdropHelper.GetBackdropSurfaceBrush(
                    this,
                    ChromeBackdropName,
                    ChromeIsDark,
                    resolvedOpacity,
                    new WindowBackdropHelper.WindowBackdropResult(true, true))
                : Brushes.Transparent;

            if (wasActive != applied)
            {
                EnsureChromeSurfaceResources(ChromeIsDark);
                SetChromeGlassMode(HandyWindowChromeHelper.GetChromeGlassMode(applied, applied));
                ApplyWindowFrameAppearance(ChromeIsDark, applied);
            }

            SyncChromeSurface();
        }

        /// <summary>
        /// 两种背景名称在当前系统/主题下对应同一底层效果时，只更新记录的名称，
        /// 不重建 WindowChrome，也不重设 DWM 属性。
        /// </summary>
        public bool UpdateChromeBackdropNameIfEquivalent(string backdropName)
        {
            var normalizedName = NormalizeBackdropName(backdropName);
            if (!string.Equals(
                    WindowBackdropHelper.GetEffectiveBackdropKey(ChromeBackdropName, ChromeIsDark),
                    WindowBackdropHelper.GetEffectiveBackdropKey(normalizedName, ChromeIsDark),
                    StringComparison.Ordinal))
            {
                return false;
            }

            ChromeBackdropName = normalizedName;
            return true;
        }

        /// <summary>派生窗口在当前主题变化后更新自身表面资源。</summary>
        protected virtual void OnChromeThemeChanged(bool isDark)
        {
        }

        /// <summary>派生窗口在当前背景变化后更新自身表面资源。</summary>
        protected virtual void OnChromeBackdropChanged()
        {
        }

        /// <summary>派生窗口在还原/最大化状态变化后执行自己的尺寸处理。</summary>
        protected virtual void OnChromeStateChanged(bool fromMinimized)
        {
        }

        private static string NormalizeBackdropName(string backdropName)
        {
            return string.IsNullOrWhiteSpace(backdropName) ? "None" : backdropName.Trim();
        }

        private bool ApplyChromeThemeCore(
            Ink_Canvas.Settings settings,
            bool reapplyBackdrop)
        {
            ChromeIsDark = HandyThemeHelper.ApplyToWindow(this, settings);
            EnsureHandyWindowStyle();
            EnsureChromeSurfaceResources(ChromeIsDark);
            OnChromeThemeChanged(ChromeIsDark);

            if (reapplyBackdrop && HasChromeBackdrop)
            {
                ApplyChromeBackdropCore(
                    ChromeBackdropName,
                    WindowBackdropHelper.ResolveConfiguredBackdropOpacity(settings));
            }
            else
            {
                SyncChromeSurface();
                ApplyWindowFrameAppearance(ChromeIsDark, ChromeBackdropActive);
                ApplyImmersiveDarkMode();
            }

            return ChromeIsDark;
        }

        private WindowBackdropHelper.WindowBackdropResult ApplyChromeBackdropCore(
            string backdropName,
            double? opacity = null)
        {
            var normalizedName = NormalizeBackdropName(backdropName);
            var resolvedOpacity = WindowBackdropHelper.NormalizeBackdropOpacity(
                opacity ?? WindowBackdropHelper.ResolveConfiguredBackdropOpacity());
            ChromeBackdropName = normalizedName;
            HasChromeBackdrop = true;

            WindowBackdropHelper.WindowBackdropResult result;
            try
            {
                result = WindowBackdropHelper.ApplyBackdrop(
                    this,
                    normalizedName,
                    ChromeIsDark,
                    resolvedOpacity);
            }
            catch (Exception ex)
            {
                result = new WindowBackdropHelper.WindowBackdropResult(false, false);
                LogHelper.WriteLogToFile(
                    $"[HandyChrome] 应用背景失败 ({normalizedName}): {ex.Message}",
                    LogHelper.LogType.Info);
            }

            ChromeBackdropActive = result.Applied;
            ChromeBackdropUsesLegacyAccent = result.UsesLegacyAccent;
            EnsureHandyWindowStyle();
            EnsureChromeSurfaceResources(ChromeIsDark);
            _chromeBackdropSurfaceBrush = WindowBackdropHelper.GetBackdropSurfaceBrush(
                this,
                normalizedName,
                ChromeIsDark,
                resolvedOpacity,
                result);

            var glassMode = HandyWindowChromeHelper.GetChromeGlassMode(
                ChromeBackdropActive,
                ChromeBackdropUsesLegacyAccent);
            SetChromeGlassMode(glassMode);
            ApplyWindowFrameAppearance(ChromeIsDark, ChromeBackdropActive);
            SyncChromeSurface();
            ApplyImmersiveDarkMode();
            HandyWindowChromeHelper.Attach(this);
            OnChromeBackdropChanged();
            return result;
        }

        private void EnsureChromeSurfaceResources(bool isDark)
        {
            if (!_chromeAppearanceInitialized) return;

            if (_chromeSurfaceResources == null)
            {
                _chromeSurfaceResources = HandyChromeSurfaceResources.Create(
                    isDark,
                    ChromeBackdropActive);
                Resources.MergedDictionaries.Add(_chromeSurfaceResources);
            }

            HandyChromeSurfaceResources.ReapplyAll(isDark, ChromeBackdropActive);
        }

        private void EnsureHandyWindowStyle()
        {
            if (TryFindResource("WindowWin10") is Style windowStyle &&
                !ReferenceEquals(Style, windowStyle))
            {
                Style = windowStyle;
            }
        }

        private void SyncChromeSurface()
        {
            if (ChromeBackdropActive)
            {
                var surfaceBrush = _chromeBackdropSurfaceBrush ?? Brushes.Transparent;
                Background = surfaceBrush;
                // 根 Border 已在整窗铺过主题着色层，标题栏再铺一次会叠成双层透明度。
                NonClientAreaBackground = Brushes.Transparent;
                return;
            }

            SetResourceReference(BackgroundProperty, "RegionBrush");
            SetResourceReference(NonClientAreaBackgroundProperty, "RegionBrush");
        }

        private void ApplyImmersiveDarkMode()
        {
            try
            {
                WindowBackdropHelper.ApplyImmersiveDarkMode(this, ChromeIsDark);
            }
            catch
            {
                // Older Windows versions do not support immersive dark mode.
            }
        }

        private void QueueChromeBackdropStateReapply(bool fromMinimized)
        {
            if (!HasChromeBackdrop || !ChromeBackdropActive ||
                WindowState == WindowState.Minimized || !IsLoaded)
            {
                return;
            }

            _chromeBackdropReapplyFromMinimized |= fromMinimized;
            if (_chromeBackdropReapplyQueued) return;
            _chromeBackdropReapplyQueued = true;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                _chromeBackdropReapplyQueued = false;
                var wasMinimized = _chromeBackdropReapplyFromMinimized;
                _chromeBackdropReapplyFromMinimized = false;

                if (!HasChromeBackdrop || !ChromeBackdropActive ||
                    WindowState == WindowState.Minimized)
                {
                    return;
                }

                if (ChromeBackdropUsesLegacyAccent)
                {
                    var opacity = WindowBackdropHelper.ResolveConfiguredBackdropOpacity();
                    var applied = WindowBackdropHelper.ReapplyLegacyEffect(
                        this,
                        ChromeBackdropName,
                        ChromeIsDark,
                        opacity,
                        forceReset: wasMinimized);
                    ChromeBackdropActive = applied;
                    ChromeBackdropUsesLegacyAccent = applied;
                    EnsureChromeSurfaceResources(ChromeIsDark);
                    _chromeBackdropSurfaceBrush = applied
                        ? WindowBackdropHelper.GetBackdropSurfaceBrush(
                            this,
                            ChromeBackdropName,
                            ChromeIsDark,
                            opacity,
                            new WindowBackdropHelper.WindowBackdropResult(true, true))
                        : Brushes.Transparent;
                    SetChromeGlassMode(HandyWindowChromeHelper.GetChromeGlassMode(
                        applied,
                        applied));
                    ApplyWindowFrameAppearance(ChromeIsDark, applied);
                    SyncChromeSurface();
                    return;
                }

                WindowBackdropHelper.ReapplyNativeEffect(this, ChromeBackdropName);
                _chromeBackdropSurfaceBrush = WindowBackdropHelper.GetBackdropSurfaceBrush(
                    this,
                    ChromeBackdropName,
                    ChromeIsDark,
                    WindowBackdropHelper.ResolveConfiguredBackdropOpacity(),
                    new WindowBackdropHelper.WindowBackdropResult(true, false));
                SyncChromeSurface();
                ApplyImmersiveDarkMode();
            }), DispatcherPriority.ContextIdle);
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
            EnsureHandyWindowStyle();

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
            var fromMinimized = _chromeLastWindowState == WindowState.Minimized;
            _chromeLastWindowState = WindowState;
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

            if (_chromeAppearanceInitialized)
            {
                SyncChromeSurface();
                ApplyWindowFrameAppearance(ChromeIsDark, ChromeBackdropActive);
                QueueChromeBackdropStateReapply(fromMinimized);
            }

            OnChromeStateChanged(fromMinimized);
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
