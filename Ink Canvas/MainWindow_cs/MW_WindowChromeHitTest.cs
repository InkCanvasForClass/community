using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        /// <summary>
        /// 主窗口在鼠标模式下要整窗穿透，但侧边栏、翻页按钮等可见内容仍需可点。
        /// 由基类用光标位置动态切换 WS_EX_TRANSPARENT 实现。
        /// </summary>
        protected override bool UseCursorAwareHitThrough => true;

        /// <summary>
        /// 媒体穿透区域的触摸扩展边距（像素），方便手指操作。
        /// </summary>
        private const double MediaTouchMargin = 15;

        /// <summary>
        /// 媒体区域在 WPF 窗口坐标系下的矩形列表。
        /// </summary>
        private List<Rect> _mediaPassthroughRects = new List<Rect>();

        /// <summary>
        /// 是否因进入媒体区域而切换到了鼠标模式。
        /// </summary>
        private bool _isMediaRegionMouseMode;

        private readonly List<Rect> _chromeHitTestRectsScreenPx = new();
        private bool _chromeHitTestCacheDirty = true;
        private bool _chromeHitTestCacheHooked;
        private bool _chromeHitTestAvailabilityCheckQueued;

        /// <summary>
        /// 媒体穿透检测定时器（切换到鼠标模式后 OnMouseMove 不再触发，需要定时轮询鼠标位置）。
        /// </summary>
        private System.Windows.Threading.DispatcherTimer _mediaPassthroughTimer;

        #region 媒体区域坐标转换

        /// <summary>
        /// 从 VSTO 获取的原始磅值 + 窗口句柄，通过 Win32 API 计算屏幕像素坐标，
        /// 再转换为 WPF 窗口坐标。必须在 UI 线程调用。
        /// </summary>
        internal void BuildSmartModeRects()
        {
            _mediaPassthroughRects.Clear();

            if (_smartModeRegions == null || _smartModeRegions.Count == 0)
            {
                return;
            }

            // 如果 VSTO 未返回 slide 尺寸，尝试多种回退
            if (_smartModeSlideWidth <= 0 || _smartModeSlideHeight <= 0)
            {
                // 回退1：通过 COM 对象
                try
                {
                    var pres = pptApplication?.ActivePresentation;
                    if (pres != null)
                    {
                        _smartModeSlideWidth = pres.PageSetup.SlideWidth;
                        _smartModeSlideHeight = pres.PageSetup.SlideHeight;
                        LogHelper.WriteLogToFile($"[SmartMode] COM 回退: Slide={_smartModeSlideWidth}x{_smartModeSlideHeight}磅", LogHelper.LogType.Info);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Settings] 智慧模式 BuildSmartModeRects 回退1 经 COM 读取幻灯片尺寸失败: {ex.Message}", LogHelper.LogType.Info);
                }

                // 回退2：通过 _pptManager
                if (_smartModeSlideWidth <= 0)
                {
                    try
                    {
                        var pres = _pptManager?.GetCurrentActivePresentation() as Microsoft.Office.Interop.PowerPoint.Presentation;
                        if (pres != null)
                        {
                            _smartModeSlideWidth = pres.PageSetup.SlideWidth;
                            _smartModeSlideHeight = pres.PageSetup.SlideHeight;
                            LogHelper.WriteLogToFile($"[SmartMode] PPTManager 回退: Slide={_smartModeSlideWidth}x{_smartModeSlideHeight}磅", LogHelper.LogType.Info);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[Settings] 智慧模式 BuildSmartModeRects 回退2 经 _pptManager 读取幻灯片尺寸失败: {ex.Message}", LogHelper.LogType.Info);
                    }
                }

                // 回退3：使用标准 16:9 尺寸
                if (_smartModeSlideWidth <= 0)
                {
                    _smartModeSlideWidth = 750;
                    _smartModeSlideHeight = 421.875f;
                    LogHelper.WriteLogToFile($"[SmartMode] 使用默认 16:9: Slide={_smartModeSlideWidth}x{_smartModeSlideHeight}磅", LogHelper.LogType.Info);
                }
            }

            if (_smartModeSlideShowHwnd == IntPtr.Zero)
            {
                // 优先通过 _pptManager 获取放映窗口 HWND（适用于 COM/ROT 模式，静态字段 pptApplication 可能为 null）
                try
                {
                    var appObj = _pptManager?.PPTApplication;
                    if (appObj != null)
                    {
                        dynamic app = appObj;
                        dynamic ssw = null;
                        try { ssw = app.ActivePresentation?.SlideShowWindow; }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"[Settings] 智慧模式 BuildSmartModeRects 经 dynamic 读取 ActivePresentation.SlideShowWindow 失败: {ex.Message}", LogHelper.LogType.Info);
                        }
                        if (ssw != null)
                        {
                            try { _smartModeSlideShowHwnd = new IntPtr(ssw.HWND); }
                            catch (Exception ex)
                            {
                                LogHelper.WriteLogToFile($"[Settings] 智慧模式 BuildSmartModeRects 读取放映窗口 HWND 失败: {ex.Message}", LogHelper.LogType.Info);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Settings] 智慧模式 BuildSmartModeRects 经 _pptManager 取 PPT 应用对象失败: {ex.Message}", LogHelper.LogType.Info);
                }

                if (_smartModeSlideShowHwnd == IntPtr.Zero)
                {
                    _smartModeSlideShowHwnd = FindActiveScreenClassWindow();
                    LogHelper.WriteLogToFile($"[SmartMode] FindActiveScreenClassWindow 回退获取 Hwnd=0x{_smartModeSlideShowHwnd.ToInt64():X}", LogHelper.LogType.Info);
                }
            }

            if (_smartModeSlideShowHwnd == IntPtr.Zero || _smartModeSlideWidth <= 0 || _smartModeSlideHeight <= 0)
            {
                LogHelper.WriteLogToFile($"[SmartMode] BuildRects: 参数仍无效 Hwnd=0x{_smartModeSlideShowHwnd.ToInt64():X} Slide={_smartModeSlideWidth}x{_smartModeSlideHeight}", LogHelper.LogType.Info);
                return;
            }

            // 通过 Win32 获取放映窗口的物理像素坐标
            if (!PInvoke.GetWindowRect(new HWND(_smartModeSlideShowHwnd), out RECT winRect))
            {
                LogHelper.WriteLogToFile("[SmartMode] BuildRects: GetWindowRect 失败", LogHelper.LogType.Warning);
                return;
            }

            uint dpi = 96;
            try { dpi = PInvoke.GetDpiForWindow(new HWND(_smartModeSlideShowHwnd)); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings] 智慧模式 BuildSmartModeRects 获取放映窗口 DPI 失败，按 96 DPI 处理: {ex.Message}", LogHelper.LogType.Info);
            }
            double dpiScale = dpi / 96.0;

            double winLeft = winRect.left;
            double winTop = winRect.top;
            double winWidthPx = winRect.right - winRect.left;
            double winHeightPx = winRect.bottom - winRect.top;

            // 将像素尺寸转为磅，与 slideWidth/slideHeight（磅）计算比例
            double winWidthPt = winWidthPx / dpiScale;
            double winHeightPt = winHeightPx / dpiScale;
            double scale = Math.Min(winWidthPt / _smartModeSlideWidth, winHeightPt / _smartModeSlideHeight);
            double offsetX = (winWidthPt - _smartModeSlideWidth * scale) / 2;
            double offsetY = (winHeightPt - _smartModeSlideHeight * scale) / 2;

            LogHelper.WriteLogToFile($"[SmartMode] BuildRects: WinRect=({winLeft},{winTop}) {winWidthPx}x{winHeightPx}px DPI={dpi} Scale={scale:F4}", LogHelper.LogType.Info);

            foreach (var region in _smartModeRegions)
            {
                try
                {
                    // shape 磅 → 窗口内磅偏移 → 乘 dpiScale → 屏幕像素
                    double screenX = winLeft + (offsetX + region.X * scale) * dpiScale;
                    double screenY = winTop + (offsetY + region.Y * scale) * dpiScale;
                    double screenW = region.Width * scale * dpiScale;
                    double screenH = region.Height * scale * dpiScale;

                    // 屏幕像素 → WPF 窗口坐标
                    var wpfTopLeft = PointFromScreen(new Point(screenX, screenY));
                    var wpfBottomRight = PointFromScreen(new Point(screenX + screenW, screenY + screenH));
                    var rect = new Rect(wpfTopLeft, wpfBottomRight);
                    rect.Inflate(MediaTouchMargin, MediaTouchMargin);
                    _mediaPassthroughRects.Add(rect);

                    LogHelper.WriteLogToFile($"  区域: 磅({region.X:F0},{region.Y:F0}) → 屏幕({screenX:F0},{screenY:F0}) {screenW:F0}x{screenH:F0}px → WPF({rect.X:F0},{rect.Y:F0}) {rect.Width:F0}x{rect.Height:F0}", LogHelper.LogType.Info);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"  坐标转换失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }
        }

        #endregion

        #region 鼠标跟踪：进入媒体区域切换鼠标模式，离开恢复批注模式

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (!Settings.PowerPointSettings.EnableSmartMode || _mediaPassthroughRects.Count == 0)
            {
                if (_isMediaRegionMouseMode)
                {
                    StopMediaPassthroughTimer();
                    LogHelper.WriteLogToFile("[SmartMode] 离开媒体区域，恢复批注模式", LogHelper.LogType.Info);
                    PenIcon_Click(null, null);
                    _isMediaRegionMouseMode = false;
                }
                return;
            }

            var pos = e.GetPosition(this);
            bool inRegion = IsPointInMediaRect(pos);

            if (inRegion && !_isMediaRegionMouseMode)
            {
                LogHelper.WriteLogToFile($"[SmartMode] 进入媒体区域 ({pos.X:F0},{pos.Y:F0})，切换鼠标模式", LogHelper.LogType.Info);
                CursorIcon_Click(null, null);
                _isMediaRegionMouseMode = true;
                StartMediaPassthroughTimer();
            }
            else if (!inRegion && _isMediaRegionMouseMode)
            {
                StopMediaPassthroughTimer();
                LogHelper.WriteLogToFile($"[SmartMode] 离开媒体区域 ({pos.X:F0},{pos.Y:F0})，恢复批注模式", LogHelper.LogType.Info);
                PenIcon_Click(null, null);
                _isMediaRegionMouseMode = false;
            }
        }

        /// <summary>
        /// 切换到鼠标模式后，OnMouseMove 不再触发（窗口穿透）。
        /// 用定时器轮询鼠标位置，检测离开媒体区域后恢复批注模式。
        /// </summary>
        private void StartMediaPassthroughTimer()
        {
            if (_mediaPassthroughTimer != null) return;
            _mediaPassthroughTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _mediaPassthroughTimer.Tick += (s, e) =>
            {
                if (!_isMediaRegionMouseMode || _mediaPassthroughRects.Count == 0)
                {
                    StopMediaPassthroughTimer();
                    return;
                }

                // 获取鼠标在窗口内的位置
                var mousePos = System.Windows.Forms.Cursor.Position;
                Point windowPoint;
                try { windowPoint = PointFromScreen(new Point(mousePos.X, mousePos.Y)); }
                catch { return; }

                if (!IsPointInMediaRect(windowPoint))
                {
                    StopMediaPassthroughTimer();
                    LogHelper.WriteLogToFile($"[SmartMode] 定时器: 鼠标离开媒体区域 ({windowPoint.X:F0},{windowPoint.Y:F0})，恢复批注模式", LogHelper.LogType.Info);
                    PenIcon_Click(null, null);
                    _isMediaRegionMouseMode = false;
                }
            };
            _mediaPassthroughTimer.Start();
        }

        private void StopMediaPassthroughTimer()
        {
            _mediaPassthroughTimer?.Stop();
            _mediaPassthroughTimer = null;
        }

        private bool IsPointInMediaRect(Point windowPoint)
        {
            foreach (var rect in _mediaPassthroughRects)
            {
                if (rect.Contains(windowPoint))
                    return true;
            }
            return false;
        }

        #endregion

        protected override bool ShouldHandleWindowChromeHitTest(Point windowPoint)
        {

            // 主窗口内的内联对话框覆盖层必须始终接收点击。
            if (InlineDialogRoot != null && InlineDialogRoot.Visibility == Visibility.Visible)
                return true;

            // 浮动工具栏、侧边栏把手/快捷面板、PPT 翻页条/胶囊/快捷面板、通知、
            // 快抽悬浮按钮都已迁到独立窗口（FloatingToolbarWindow / ScreenChromeWindow），
            // 不再参与主窗口命中；这里只剩与画布坐标强耦合的批注/白板/选择 UI。
            return ContainsPoint(ViewboxBlackboardLeftSide, windowPoint)
                   || ContainsPoint(BlackboardCenterSide, windowPoint)
                   || ContainsPoint(ViewboxBlackboardRightSide, windowPoint)
                   || ContainsPoint(BorderStrokeSelectionControl, windowPoint)
                   || ContainsPoint(BorderStrokeSelectionPropertiesFlyout, windowPoint)
                   || ContainsPoint(BorderImageSelectionControl, windowPoint)
                   || ContainsPoint(BorderPdfPageSidebar, windowPoint)
                   || ContainsPoint(ImageSelectionOverlay, windowPoint)
                   || ContainsPoint(BorderInkReplayToolBox, windowPoint);
        }

        /// <summary>
        /// WH_MOUSE_LL 回调专用：只读缓存的屏幕像素矩形，不再每次鼠标报文都遍历
        /// WPF 可视树和 TransformToAncestor。缓存只在布局、移动、缩放或 DPI 变化后重建。
        /// </summary>
        protected override bool ShouldHandleWindowChromeHitTestAtScreen(Point screenPoint)
        {
            EnsureChromeHitTestCacheHooks();

            if (InlineDialogRoot != null && InlineDialogRoot.Visibility == Visibility.Visible)
                return true;

            RefreshChromeHitTestCacheIfNeeded();
            for (int i = 0; i < _chromeHitTestRectsScreenPx.Count; i++)
            {
                if (_chromeHitTestRectsScreenPx[i].Contains(screenPoint))
                    return true;
            }
            return false;
        }

        private void EnsureChromeHitTestCacheHooks()
        {
            if (_chromeHitTestCacheHooked) return;
            _chromeHitTestCacheHooked = true;
            LayoutUpdated += (s, e) => InvalidateChromeHitTestCache();
            LocationChanged += (s, e) => InvalidateChromeHitTestCache();
            SizeChanged += (s, e) => InvalidateChromeHitTestCache();
            DpiChanged += (s, e) => InvalidateChromeHitTestCache();
            ScheduleChromeHitTestAvailabilityCheck();
        }

        private void InvalidateChromeHitTestCache()
        {
            _chromeHitTestCacheDirty = true;
            ScheduleChromeHitTestAvailabilityCheck();
        }

        private void ScheduleChromeHitTestAvailabilityCheck()
        {
            if (_chromeHitTestAvailabilityCheckQueued || Dispatcher.HasShutdownStarted) return;
            _chromeHitTestAvailabilityCheckQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                _chromeHitTestAvailabilityCheckQueued = false;
                if (Dispatcher.HasShutdownStarted) return;
                RefreshChromeHitTestCacheIfNeeded();
                bool available = (InlineDialogRoot != null && InlineDialogRoot.Visibility == Visibility.Visible)
                    || _chromeHitTestRectsScreenPx.Count > 0;
                SetCursorAwareHitRegionsAvailable(available);
            }));
        }

        private void RefreshChromeHitTestCacheIfNeeded()
        {
            if (!_chromeHitTestCacheDirty) return;
            _chromeHitTestCacheDirty = false;
            _chromeHitTestRectsScreenPx.Clear();

            Matrix dipToPixel = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice
                ?? Matrix.Identity;

            AddChromeHitTestRect(ViewboxBlackboardLeftSide, dipToPixel);
            AddChromeHitTestRect(BlackboardCenterSide, dipToPixel);
            AddChromeHitTestRect(ViewboxBlackboardRightSide, dipToPixel);
            AddChromeHitTestRect(BorderStrokeSelectionControl, dipToPixel);
            AddChromeHitTestRect(BorderStrokeSelectionPropertiesFlyout, dipToPixel);
            AddChromeHitTestRect(BorderImageSelectionControl, dipToPixel);
            AddChromeHitTestRect(BorderPdfPageSidebar, dipToPixel);
            AddChromeHitTestRect(ImageSelectionOverlay, dipToPixel);
            AddChromeHitTestRect(BorderInkReplayToolBox, dipToPixel);
        }

        private void AddChromeHitTestRect(FrameworkElement element, Matrix dipToPixel)
        {
            if (element == null || !element.IsVisible || !element.IsHitTestVisible
                || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return;

            try
            {
                Rect bounds = element.TransformToAncestor(this)
                    .TransformBounds(new Rect(element.RenderSize));
                Point topLeft = dipToPixel.Transform(
                    PointToScreen(new Point(bounds.Left, bounds.Top)));
                Point bottomRight = dipToPixel.Transform(
                    PointToScreen(new Point(bounds.Right, bounds.Bottom)));
                _chromeHitTestRectsScreenPx.Add(new Rect(topLeft, bottomRight));
            }
            catch (InvalidOperationException)
            {
            }
        }

        private bool ContainsPoint(FrameworkElement element, Point windowPoint)
        {
            if (element == null || !element.IsVisible || !element.IsHitTestVisible)
                return false;

            if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
                return false;

            try
            {
                var topLeft = element.TransformToAncestor(this).Transform(new Point(0, 0));
                var bounds = new Rect(topLeft, new Size(element.ActualWidth, element.ActualHeight));
                return bounds.Contains(windowPoint);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
}
