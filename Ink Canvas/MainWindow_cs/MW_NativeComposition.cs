using Ink_Canvas.Ink.Composition;
using Ink_Canvas.Helpers;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MediaColor = System.Windows.Media.Color;
using VorticeColor4 = Vortice.Mathematics.Color4;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private bool _nativeCompositionRequested;
        private NativeCompositionWindow _nativeCompositionWindow;
        private bool _nativeCompositionActive;
        private bool _nativeCompositionEventsHooked;
        private DispatcherTimer _nativeBackgroundTimer;
        private uint _appliedNativeBackgroundRgba;
        private int _appliedNativeBackgroundPattern;
        private double _appliedNativeBackgroundDpiX = 1.0;
        private double _appliedNativeBackgroundDpiY = 1.0;
        private bool _hasAppliedNativeBackground;
        private BitmapSource _appliedNativeFreezeFrame;

        internal bool IsNativeCompositionActive => _nativeCompositionActive;

        private void TryInitializeNativeCompositionWindow()
        {
            if (_nativeCompositionWindow?.IsValid == true)
                return;
            try
            {
                _nativeCompositionWindow = NativeCompositionWindow.TryCreate();
                if (_nativeCompositionWindow == null)
                    return;
                WindowTopmostManager.RegisterMainWindowUnderlay(_nativeCompositionWindow.Handle);
                HookNativeCompositionWindowEvents();
                SyncNativeCompositionWindow();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[NativeComposition] 创建原生下层窗失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                DisposeNativeCompositionWindow();
            }
        }

        private void HookNativeCompositionWindowEvents()
        {
            if (_nativeCompositionEventsHooked)
                return;
            _nativeCompositionEventsHooked = true;
            LocationChanged += OnNativeOwnerWindowChanged;
            SizeChanged += OnNativeOwnerWindowChanged;
            DpiChanged += OnNativeOwnerDpiChanged;
            StateChanged += OnNativeOwnerWindowChanged;
            IsVisibleChanged += OnNativeOwnerVisibilityChanged;
        }

        private void UnhookNativeCompositionWindowEvents()
        {
            if (!_nativeCompositionEventsHooked)
                return;
            _nativeCompositionEventsHooked = false;
            LocationChanged -= OnNativeOwnerWindowChanged;
            SizeChanged -= OnNativeOwnerWindowChanged;
            DpiChanged -= OnNativeOwnerDpiChanged;
            StateChanged -= OnNativeOwnerWindowChanged;
            IsVisibleChanged -= OnNativeOwnerVisibilityChanged;
        }

        private void OnNativeOwnerWindowChanged(object sender, EventArgs e)
            => SyncNativeCompositionWindow();

        private void OnNativeOwnerDpiChanged(object sender, DpiChangedEventArgs e)
            => SyncNativeCompositionWindow();

        private void OnNativeOwnerVisibilityChanged(
            object sender,
            DependencyPropertyChangedEventArgs e)
            => SyncNativeCompositionWindow();

        private void SyncNativeCompositionWindow()
        {
            _nativeCompositionWindow?.SyncToOwner(this);
            if (_nativeCompositionActive)
                EnsureChromeWindowZOrderStack();
        }

        private bool ActivateNativeCompositionAfterGpuAttach()
        {
            _nativeCompositionActive = _nativeCompositionWindow?.IsValid == true
                                       && _gpuInkHost?.UsingNativeComposition == true
                                       && _gpuInkHost.NativeCompositionTargetHandle
                                       == _nativeCompositionWindow.Handle;
            if (!_nativeCompositionActive)
            {
                DisposeNativeCompositionWindow();
                return false;
            }

            // 下层原生窗已经画背景/展台/D3D11 干墨，WPF 主窗只保留覆盖内容。
            GridBackgroundCoverHolder.Opacity = 0;
            GridBackgroundCoverHolder.IsHitTestVisible = false;
            ImageScreenFreezeBackground.Opacity = 0;
            _hasAppliedNativeBackground = false;
            UpdateNativeCompositionBackground();
            StartNativeBackgroundWatch();
            SyncNativeCompositionWindow();
            EnsureChromeWindowZOrderStack();
            LogHelper.WriteLogToFile(
                $"[NativeComposition] 已启用: target=0x{_nativeCompositionWindow.Handle.ToInt64():X} " +
                $"backend={(_gpuInkHost.UsingDirectComposition ? "dcomp" : "hwnd-swapchain")}",
                LogHelper.LogType.Info);
            return true;
        }

        private void StartNativeBackgroundWatch()
        {
            if (_nativeBackgroundTimer != null)
                return;
            _nativeBackgroundTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(100),
                DispatcherPriority.Background,
                (_, _) => UpdateNativeCompositionBackground(),
                Dispatcher);
            _nativeBackgroundTimer.Start();
        }

        private void StopNativeBackgroundWatch()
        {
            _nativeBackgroundTimer?.Stop();
            _nativeBackgroundTimer = null;
        }

        private void UpdateNativeCompositionBackground()
        {
            if (!_nativeCompositionActive || _gpuInkHost == null)
                return;
            if (!_gpuInkHost.UsingNativeCompositionLayout)
            {
                // 空墨迹释放 presenter 不等于回退 WPF；只有原生布局本身失效时才销毁
                // 下垫窗并恢复主窗背景，避免下一笔拿失效 HWND 重建 DComp 而跌到 D3DImage。
                DisposeNativeCompositionWindow();
                return;
            }

            BitmapSource freezeFrame = currentMode == 0
                && ImageScreenFreezeBackground?.Visibility == Visibility.Visible
                ? ImageScreenFreezeBackground.Source as BitmapSource
                : null;
            if (freezeFrame != null)
            {
                if (!ReferenceEquals(freezeFrame, _appliedNativeFreezeFrame))
                {
                    _appliedNativeFreezeFrame = freezeFrame;
                    _hasAppliedNativeBackground = false;
                    byte[] pixels = ConvertBitmapSourceToPremultipliedBgra(freezeFrame);
                    bool freezeApplied = _gpuInkHost.SetNativeCompositionBackgroundBitmap(
                        pixels, freezeFrame.PixelWidth, freezeFrame.PixelHeight);
                    LogHelper.WriteLogToFile(
                        $"[NativeComposition] 冻结背景上传: applied={freezeApplied} " +
                        $"size={freezeFrame.PixelWidth}x{freezeFrame.PixelHeight} " +
                        $"backend={(_gpuInkHost.UsingDirectComposition ? "dcomp" : "hwnd-swapchain")}",
                        LogHelper.LogType.Trace);
                }
                return;
            }
            if (_appliedNativeFreezeFrame != null)
            {
                _appliedNativeFreezeFrame = null;
                _hasAppliedNativeBackground = false;
            }

            var background = ResolveNativeCompositionBackground();
            MediaColor color = background.Color;
            uint rgba = ((uint)color.A << 24)
                        | ((uint)color.R << 16)
                        | ((uint)color.G << 8)
                        | color.B;
            var dpi = VisualTreeHelper.GetDpi(this);
            if (_hasAppliedNativeBackground
                && rgba == _appliedNativeBackgroundRgba
                && background.Pattern == _appliedNativeBackgroundPattern
                && Math.Abs(dpi.DpiScaleX - _appliedNativeBackgroundDpiX) < 0.001
                && Math.Abs(dpi.DpiScaleY - _appliedNativeBackgroundDpiY) < 0.001)
                return;
            _appliedNativeBackgroundRgba = rgba;
            _appliedNativeBackgroundPattern = background.Pattern;
            _appliedNativeBackgroundDpiX = dpi.DpiScaleX;
            _appliedNativeBackgroundDpiY = dpi.DpiScaleY;
            _hasAppliedNativeBackground = true;
            bool applied = _gpuInkHost.SetNativeCompositionBackground(new VorticeColor4(
                color.R / 255f,
                color.G / 255f,
                color.B / 255f,
                color.A / 255f),
                background.Pattern,
                dpi.DpiScaleX,
                dpi.DpiScaleY);
            LogHelper.WriteLogToFile(
                $"[NativeComposition] 背景更新: applied={applied} mode={currentMode} " +
                $"color=#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2} " +
                $"pattern={background.Pattern} dpi={dpi.DpiScaleX:F2} " +
                $"backend={(_gpuInkHost.UsingDirectComposition ? "dcomp" : "hwnd-swapchain")} " +
                $"dcompVisible={_gpuInkHost.IsDirectCompositionVisible}",
                LogHelper.LogType.Trace);
        }

        private (MediaColor Color, int Pattern) ResolveNativeCompositionBackground()
        {
            if (_isVideoPresenterSpecialMode)
                return (MediaColor.FromArgb(255, 0x33, 0x33, 0x33), 0);

            if (currentMode == 1
                && GridBackgroundCoverHolder?.Visibility == Visibility.Visible)
            {
                int pattern = GridBackgroundCover?.Background is DrawingBrush
                    ? NormalizeBackgroundPattern(_activeBackgroundPattern)
                    : 0;
                if (_activeBackgroundColor.HasValue)
                    return (_activeBackgroundColor.Value, pattern);
                if (GridBackgroundCover?.Background is SolidColorBrush solid)
                    return (solid.Color, pattern);
                return (MediaColor.FromArgb(255, 0x1F, 0x1F, 0x1F), pattern);
            }

            // 桌面/PPT 批注：下层原生窗透明，露出后方桌面或 PPT。
            return (Colors.Transparent, 0);
        }

        private static byte[] ConvertBitmapSourceToPremultipliedBgra(BitmapSource source)
        {
            BitmapSource converted = source.Format == PixelFormats.Pbgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            int width = converted.PixelWidth;
            int height = converted.PixelHeight;
            int stride = checked(width * 4);
            var pixels = new byte[checked(stride * height)];
            converted.CopyPixels(pixels, stride, 0);
            return pixels;
        }

        private void DisposeNativeCompositionWindow()
        {
            StopNativeBackgroundWatch();
            _nativeCompositionActive = false;
            _hasAppliedNativeBackground = false;
            UnhookNativeCompositionWindowEvents();
            var window = _nativeCompositionWindow;
            _nativeCompositionWindow = null;
            if (window?.Handle is IntPtr nativeHandle && nativeHandle != IntPtr.Zero)
                WindowTopmostManager.UnregisterMainWindowUnderlay(nativeHandle);
            try { window?.Dispose(); } catch { }
            if (GridBackgroundCoverHolder != null)
            {
                GridBackgroundCoverHolder.Opacity = 1;
                GridBackgroundCoverHolder.IsHitTestVisible = true;
            }
            if (ImageScreenFreezeBackground != null)
                ImageScreenFreezeBackground.Opacity = 1;
        }
    }
}
