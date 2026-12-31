using OpenCvSharp;
using OpenCvSharp.Extensions;
using Point = OpenCvSharp.Point;
using Size = OpenCvSharp.Size;
using Point2f = OpenCvSharp.Point2f;
using DirectShowLib;
using Ink_Canvas.Helpers;
using Ink_Canvas.Models;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.Graphics.Gdi;
using WPFMediaKit.DirectShow.Controls;
using WPFMediaKit.DirectShow.MediaPlayers;
using WpfMediaKitMediaState = WPFMediaKit.DirectShow.MediaPlayers.MediaState;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        // 标记：用于在保存/恢复白板内容时排除“展台实时上屏”画面
        private const string VideoPresenterLiveFrameTag = "__VideoPresenterLiveFrame";

        private ICameraService _cameraService;
        private readonly object _videoPresenterFrameLock = new object();
        private Bitmap _lastFrame;

        // === 插件摄像头（camera provider）预览状态 ===
        // 插件摄像头不经过 DirectShow：由插件通过 IPluginCameraFrameSink 推 BGR24 帧，
        // 宿主在 VideoPresenterProviderImage 上渲染（与 VideoCaptureElement 共享变换实例），
        // 拍照直接取 CameraProviderRegistry 缓存的最近一帧。
        private volatile bool _boothProviderCameraActive;
        private long _boothProviderSessionId;
        private int _boothProviderStartGeneration;
        private WriteableBitmap _boothProviderWriteableBitmap;
        // 帧到达通知合并标志：插件推帧频率可能高于 UI 渲染，已有一次渲染排队时丢弃后续通知
        private int _boothProviderFrameRenderPending;
        // 是否已订阅 CameraProviderRegistry.CamerasChanged（避免重复订阅/重复刷新）
        private bool _cameraProviderListChangedHooked;

        // 视频展台特殊模式：开启后整个白板进入深色背景模式，预览铺满画布
        private bool _isVideoPresenterSpecialMode;
        // 视频展台虚拟分页：当前所在的页。-1=直播页，0..N-1=_capturedPhotos 中的照片索引
        private int _boothCurrentPhotoIndex = -1;
        private bool _isBoothCameraComboBoxUpdating;
        // 亮度滑块程序化赋值保护，避免回写设置/触发硬件写入的反馈循环
        private bool _isBoothBrightnessSliderUpdating;
        // 首帧落属性/切换设备期间作废旧属性应用，避免旧请求落到新采集图。
        private int _boothCameraPropertyRefreshGeneration;
        // 摄像头属性设置保存防抖：拖动滑块时 ValueChanged 高频触发，
        // SaveSettingsToFile 是同步序列化+写盘的阻塞操作，每次都写会卡 UI。
        // 用 DispatcherTimer debounce：拖动停止后 400ms 才写一次。
        private DispatcherTimer _boothPropsSaveDebounceTimer;
        // 镜像状态（水平/垂直），影响实时预览和拍照
        private bool _boothMirrorHorizontal;
        private bool _boothMirrorVertical;
        // 进入特殊模式前 inkCanvas 的 EditingMode，退出时恢复
        private InkCanvasEditingMode _inkEditingModeBeforeSpecialMode = InkCanvasEditingMode.Ink;
        // 进入特殊模式前的逻辑工具模式（cursor/pen/select/...），退出时恢复，
        // 避免展台内部根据 EditingMode 推导出的 pen 状态带回白板，导致浮动工具栏误入批注形态。
        private string _toolModeBeforeSpecialMode = "cursor";
        // 特殊模式 + 非笔模式下，触摸期间临时切到 None 避免 InkCanvas 内部框选；手指抬起后恢复
        // （不能改用 e.Handled=true 抑制 PreviewTouchDown，否则 WPF 不会把触摸提升为 Manipulation，
        //  导致 VideoPresenterSpecialMode_ManipulationDelta 收不到拖动/缩放事件）
        private InkCanvasEditingMode? _boothTouchSavedInkEditingMode;
        // 鼠标拖动相关：触摸通过 Manipulation 处理，但鼠标事件不会提升为 Manipulation，
        // 需要单独处理鼠标拖动来移动摄像头预览画面
        private bool _isBoothMouseDragging;
        private System.Windows.Point _boothMouseDragStartOrigin;
        private double _boothMouseDragStartTranslateX;
        private double _boothMouseDragStartTranslateY;
        // 上一帧的 translate，用于计算鼠标移动增量（同步墨迹平移）
        private double _boothMouseLastTranslateX;
        private double _boothMouseLastTranslateY;
        // 特殊模式下当前画面的缩放比例和位移
        private double _boothPreviewScale = 1.0;
        private double _boothPreviewTranslateX = 0;
        private double _boothPreviewTranslateY = 0;
        private bool _boothInkPreviewActive;
        private bool _boothInkPreviewGpuOnly;
        private UIElement _boothInkPreviewTarget;
        private Transform _boothInkPreviewOriginalTransform;
        private CacheMode _boothInkPreviewOriginalCacheMode;
        private Matrix _boothInkPreviewMatrix = Matrix.Identity;
        private double _boothInkPreviewStartScale = 1.0;
        private double _boothInkPreviewStartTranslateX;
        private double _boothInkPreviewStartTranslateY;
        // 展台直接触点手势（不依赖 WPF Manipulation 会话，抬起一指再按回可立即继续缩放/平移）
        private readonly List<KeyValuePair<int, System.Windows.Point>> _boothTouchContacts = new List<KeyValuePair<int, System.Windows.Point>>();
        private bool _isBoothDirectTouchGestureActive;
        private bool _boothDirectTouchEventsAttached;
        // 直播页独立的缩放与平移状态记忆（切页或退出展台后保留）
        private double _boothLiveScale = 1.0;
        private double _boothLiveTranslateX = 0;
        private double _boothLiveTranslateY = 0;
        // 展台最后阅读的页面（-1=直播页，0..N-1=照片页）。退出展台时不重置，再次进入时恢复
        private int _boothLastViewedPhotoIndex = -1;
        // 全屏预览：WriteableBitmap 复用后已不再需要节流字段
        // （OnFrameArrived 直接 WritePixels 更新内容，Image.Source 始终指向同一个 WriteableBitmap，
        //  WPF 合成器通过 AddDirtyRect 自动重绘，不会重新分配 GPU 纹理，不再有 DUCE.Channel.SyncFlush 堆积 OOM 风险）

        private readonly List<CapturedImage> _capturedPhotos = new List<CapturedImage>();
        private const int MaxCapturedPhotos = 50; // 容量上限：比 UI 显示的 30 项多一些，避免频繁清理

        // 直播页墨迹快照：与每张照片的 CapturedImage.Strokes 对应，
        // 切换页码时把当前 inkCanvas.Strokes 保存到当前槽位，再从目标槽位恢复。
        // 直播页的墨迹槽位独立存放（不与任何照片绑定），用户在直播页画的批注不会因切到照片页而丢失。
        private System.Windows.Ink.StrokeCollection _liveStrokesSnapshot = new System.Windows.Ink.StrokeCollection();

        // 照片预览页：把 FillImage 的 LayoutTransform/RenderTransform 替换为 VideoCaptureElement 的同名实例，
        // 让照片预览完全复用实时画面的变换管线（旋转/缩放/移动走同一条代码路径）。
        // _frozenFrameOriginalRenderTransform 保存照片 Image 原始的 RenderTransform，返回直播页时恢复。
        private System.Windows.Media.TransformGroup _frozenFrameOriginalRenderTransform = null;

        // 按页绑定：每一页对应一个“实时画面”元素与布局/设备信息
        private readonly Dictionary<int, System.Windows.Controls.Image> _liveFrameImageByPage = new Dictionary<int, System.Windows.Controls.Image>();
        private readonly HashSet<int> _liveEnabledPages = new HashSet<int>();
        private readonly Dictionary<int, int> _cameraIndexByPage = new Dictionary<int, int>();
        private readonly Dictionary<int, (double left, double top, double width)> _liveFrameLayoutByPage =
            new Dictionary<int, (double left, double top, double width)>();

        // 旋转基准：保存首次旋转前的画布快照，下次旋转用 M_baseline⁻¹ · M_target 直接重放，
        // 避免每次旋转都叠加 fit 缩放导致墨迹持续缩小。
        private System.Windows.Ink.StrokeCollection _rotationBaselineStrokes;
        private int _rotationBaselineAngle;
        // 旋转过程中（程序在变换墨迹）设为 true，避免 StrokesChanged 把基准当作用户编辑重置。
        private bool _isApplyingRotationToStrokes;

        private DateTime _lastCaptureTime = DateTime.MinValue;
        private const int VideoPresenterCaptureCooldownMs = 1000;

        /// <summary>
        /// 展台热路径（逐帧回调 / 拖动缩放中的鼠标移动 / 200ms 纸框检测 Tick）的异常计数。
        /// 坏摄像头或坏设备下这些回调可能每次都抛异常，直接写 Info 会瞬间刷爆 5MB 日志，
        /// 触发 LogHelper 的整目录清理把现场证据清掉。
        /// </summary>
        private static int _boothDiagExceptionCount;

        /// <summary>展台热路径异常节流日志：只写第 1 次与每第 100 次，并带上累计次数。</summary>
        private static void LogBoothCallbackException(string what, Exception ex)
        {
            var n = System.Threading.Interlocked.Increment(ref _boothDiagExceptionCount);
            if (n == 1 || n % 100 == 0)
                LogHelper.WriteLogToFile(
                    $"[Booth] {what} 异常（累计 {n} 次）: {ex.Message}",
                    LogHelper.LogType.Info);
        }

        // A4 纸实时识别框：定时检测间隔与矫正框动画时长对齐到 200ms，
        // 动画能完整跑完不被打断，避免拖影感。检测仍由 Interlocked 防重入保证不会堆积。
        private DispatcherTimer _paperDetectTimer;
        private const int PaperDetectIntervalMs = 200;
        // 上一次实时检测到的角点（已映射到 overlay 坐标），null 表示未检测到
        private System.Windows.Point[] _lastOverlayCorners;
        // 实时检测任务防重入标志（上一次后台检测未完成时不启动新的）
        private int _paperDetectRunning;
        private int _paperDetectStableCount = 0;
        private const int PaperDetectIdleIntervalMs = 1200;

        // 预览兜底重启次数上限：
        // StartVideoCaptureElementPreviewAsync 内的 1.5s 兜底定时器在 MediaOpened 未触发时会
        // 再次调用 StartVideoCaptureElementPreviewAsync，而后者又会创建新的兜底定时器，
        // 形成"每 1.75s 重启一次 DirectShow 图"的无限自循环 —— 设备能枚举到但打不开
        // （虚拟摄像头、驱动异常、设备被占用）时既不 MediaOpened 也不 MediaFailed，
        // 循环永不停止，反复重建 FilterGraph 与 D3DImage，最终 CPU 打满 / COM 资源耗尽卡死。
        private int _boothPreviewRestartRetryCount;
        private const int MaxBoothPreviewRestartRetries = 2;
        // 预览是否真的起来过（MediaOpened 触发过）。用于判断展台是否处于"空壳"状态。
        private bool _boothMediaOpened;

        // 矫正框移动动画：检测到新角点时，从上一帧位置平滑过渡到新位置，避免跳变。
        // 动画期间 _lastOverlayCorners 实时记录"当前显示的中间位置"，新目标到来时以此为新起点，自然衔接。
        private DispatcherTimer _overlayAnimTimer;
        private System.Windows.Point[] _animFromCorners;
        private System.Windows.Point[] _animToCorners;
        private DateTime _animStartTime;
        // 动画时长与抓帧间隔对齐到 200ms：每次新角点到来时上一次动画已刚好跑完，
        // 不会被频繁打断，框平滑过渡且能跟上纸张移动。
        private const int OverlayAnimDurationMs = 200;
        // 复用元素：动画过程中不 Clear+重建，直接更新 Points/位置，避免闪烁
        private System.Windows.Shapes.Polygon _overlayPolygon;
        private System.Windows.Shapes.Ellipse[] _overlayEllipses;
        // 诊断日志：记录新角点到来间隔，用于验证实际帧间隔与定时器间隔是否吻合
        private DateTime? _lastOverlayDrawTime;
        // 诊断日志：动画完成(正常结束)与被打断重启的计数，便于观察动画是否总在被截断
        private int _overlayAnimCompletedCount;
        private int _overlayAnimInterruptedCount;

        /// <summary>
        /// 切换视频呈现侧边栏的显示状态（显示或隐藏）。
        /// </summary>
        /// <param name="sender">触发事件的源对象。</param>
        /// <param name="e">鼠标按钮事件的参数。</param>
        private void LaunchConfiguredVideoBooth(Action onBuiltInLaunch)
        {
            var mode = Settings?.Canvas?.VideoBoothMode ?? VideoBoothMode.BuiltIn;
            if (mode == VideoBoothMode.Seewo || (mode == VideoBoothMode.BuiltIn && Settings?.Canvas?.LaunchSeewoVideoShowcaseForWhiteboardBooth == true))
            {
                // 与主窗口「希沃视频展台」入口（BoardLaunchEasiCamera_MouseUp）一致：先走黑板/白板入口逻辑再启动
                ImageBlackboard_MouseUp(null, null);
                SoftwareLauncher.LaunchEasiCamera("希沃视频展台");
                return;
            }

            if (mode == VideoBoothMode.Custom)
            {
                ImageBlackboard_MouseUp(null, null);
                SoftwareLauncher.LaunchCustomBooth(
                    Settings?.Canvas?.VideoBoothCustomAppPath,
                    Settings?.Canvas?.VideoBoothCustomAppArgs);
                return;
            }

            onBuiltInLaunch?.Invoke();
        }

        private void BtnToggleVideoPresenter_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            LaunchConfiguredVideoBooth(() => ToggleVideoPresenterSidebar());
        }

        public void ToggleVideoPresenterSidebarPublic()
        {
            LaunchConfiguredVideoBooth(() => ToggleVideoPresenterSidebar());
        }

        /// <summary>
        /// 打开/收起视频展台菜单（不改动展台开关状态）。
        /// 供工具栏「展台菜单」组件调用；首次点击且展台未开启时会顺带进入展台预览。
        /// </summary>
        public void VideoBoothShowMenu(FrameworkElement placementTarget)
        {
            if (BoothPopup == null) return;

            // 把按钮自身作为菜单定位目标，避免菜单跑到屏幕顶部
            if (placementTarget != null)
                SetBoothPopupPlacementTarget(placementTarget);

            LaunchConfiguredVideoBooth(() => ToggleVideoPresenterSidebar());
        }

        /// <summary>
        /// 设置页修改视频展台选项后调用：把已保存状态同步到弹窗菜单和工具栏高亮。
        /// 视频展台未打开时也只更新控件，不启动摄像头或改变当前模式。
        /// </summary>
        public void RefreshVideoBoothSettingsFromSettings()
        {
            SyncPhotoCorrectionAccelerationComboBox();
            SyncBoothScanControls();
            SyncBoothPhotoCorrectionControl();
            SyncBoothBrightnessSlider();
            SyncBoothMirrorToggles();
            ApplyVideoBoothMenuOpacity();
            UpdateBoothToolbarItemStates();
        }

        public void ApplyVideoBoothMenuOpacity()
        {
            if (BoothPopupContent == null) return;
            var opacity = Settings?.Canvas?.VideoPresenterMenuOpacity ?? 1.0;
            BoothPopupContent.Opacity = Math.Clamp(opacity, 0.5, 1.0);
        }

        /// <summary>
        /// 视频展台模式下展开/收起右侧页码预览面板（等同点击右侧页码按钮）。
        /// 供右侧工具栏的「展开」按钮调用，须在 UI 线程。
        /// </summary>
        public void ToggleBoothPageListPanel()
        {
            var rightPanel = FindView("board.pageList.rightBorder") as Border;
            if (rightPanel != null && rightPanel.Visibility == Visibility.Visible)
            {
                AnimationsHelper.HideWithSlideAndFade(rightPanel);
                return;
            }

            ShowPageListRightPanel();
        }

        /// <summary>
        /// 切换视频演示菜单的显示状态并在显示时初始化相关控件与状态。
        /// </summary>
        /// <remarks>
        /// 当菜单被显示时：确保摄像头服务已初始化、暂时禁用拍照按钮、刷新可用摄像头列表，并将"照片校正"开关同步为保存的设置；
        /// 当菜单被隐藏时：将其关闭并停止进一步初始化操作。
        /// 弹出 BoothPopupContent 菜单（VideoPresenterSidebar 已移除）。
        /// </remarks>
        private void ToggleVideoPresenterSidebar()
        {
            if (BoothPopup == null) return;

            RefreshVideoBoothSettingsFromSettings();

            if (AnimationsHelper.IsPopupTargetingOpen(BoothPopup))
            {
                // 菜单可见时点击视频展台按钮 = 仅关闭菜单（与右上角 X 一致），
                // 不退出视频展台模式。完全退出由菜单内"关闭"按钮（BtnExitVideoPresenter_Click）负责。
                AnimationsHelper.HidePopupWithSlideAndFade(BoothPopup);
                // 例外：预览从未成功启动（没摄像头 / 设备打不开）时，收起菜单会把特殊模式的
                // 全屏遮罩留在原地，白板彻底无法操作。此时直接完整退出展台。
                if (!_boothMediaOpened)
                {
                    BtnExitVideoPresenter_Click(null, null);
                }
                return;
            }

            // 菜单不可见：两种情况
            //  1. 完全没进入特殊模式（首次打开） -> 进入特殊模式 + 启动预览
            //  2. 已在特殊模式但菜单被关闭按钮折叠 -> 只展开菜单，不重启预览（避免设备抖动）
            if (_isVideoPresenterSpecialMode)
            {
                AnimationsHelper.ShowPopupWithSlideAndFade(BoothPopup);
                _popupManager?.BringToFront(BoothPopup);
                return;
            }

            // 此入口（浮动栏、展台菜单、URL 等）一律显示「最小化」；
            // 只有白板工具栏的视频展台组件打开时才显示「返回白板」。
            _boothOpenedFromWhiteboardToolbar = false;

            AnimationsHelper.ShowPopupWithSlideAndFade(BoothPopup);
            _popupManager?.BringToFront(BoothPopup);
            EnsureCameraService();
            if (BtnCapturePhoto != null) BtnCapturePhoto.IsEnabled = false;

            // 先进入特殊模式（设置 _isVideoPresenterSpecialMode = true 并切到 Select），
            // 再刷新设备列表/启动预览 —— 否则 StartVideoPresenterPreview 会以为非特殊模式
            // 而走 _cameraService.StartPreviewAsync 路径，与 VideoCaptureElement 抢占摄像头。
            EnterVideoPresenterSpecialMode();

            RefreshVideoPresenterDeviceList();
            // ComboBox 会在 StartVideoPresenterPreview 完成后被填充
            RefreshBoothResolutionComboBox();

            if (ToggleBtnPhotoCorrection != null)
            {
                ToggleBtnPhotoCorrection.IsChecked = Settings?.Automation?.IsEnablePhotoCorrection ?? false;
            }
        }

        /// <summary>
        /// 视频展台虚拟分页页码显示覆盖。
        /// 在特殊模式下把白板页码显示从正常的"当前页/总页数"改为虚拟分页：
        ///   进入特殊模式(无照片)：0/0
        ///   拍照后(直播页)：0/1
        ///   切换到照片页：1/1
        ///   返回直播页：0/1
        /// 该方法直接覆盖 TextBlockWhiteBoardIndexInfo 和 board.pageInfo.* 三个 TextBlock 的文本，
        /// 不修改 CurrentWhiteboardIndex/WhiteboardTotalCount（避免破坏正常白板分页状态）。
        /// </summary>
        private void UpdateBoothPageInfoDisplay()
        {
            if (!_isVideoPresenterSpecialMode) return;

            int current = _boothCurrentPhotoIndex >= 0 ? _boothCurrentPhotoIndex + 1 : 0;
            int total = _capturedPhotos.Count;
            string text = $"{current}/{total}";

            // 立即同步更新一次（覆盖 UpdateIndexInfoDisplay 中 TextBlockWhiteBoardIndexInfo.Text = "x/x" 的设置）
            ApplyBoothPageText(text);

            // 特殊模式下隐藏"新页面/删除"按钮，按位置启用/禁用"上一页/下一页"
            UpdateBoothPagingButtonsState();

            // 异步再覆盖一次：UpdateBoardToolbarState() 内部用 Dispatcher.BeginInvoke 异步调用 UpdatePageInfo()，
            // 会把文本设回 "CurrentWhiteboardIndex/WhiteboardTotalCount"。
            // 这里用 DispatcherPriority.Background 确保在 UpdatePageInfo 之后执行，
            // 最终页码文本一定是虚拟分页格式（0/0、0/1、1/1）。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyBoothPageText(text);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>把虚拟分页文本应用到所有页码 TextBlock（TextBlockWhiteBoardIndexInfo + board.pageInfo.*）。</summary>
        private void ApplyBoothPageText(string text)
        {
            if (TextBlockWhiteBoardIndexInfo != null)
            {
                TextBlockWhiteBoardIndexInfo.Text = text;
            }

            // board.pageInfo.* 在 BoardToolbarRegistry 中会被覆盖注册为 Border（不是 TextBlock），
            // 需要用 FindTextBlockInVisualTree 在视觉树中查找实际的 TextBlock（与 UpdatePageInfo 逻辑一致）。
            // 页码区域可以是 left / right / center 等任意位置，按实际注册的区域遍历。
            foreach (var areaId in GetPageInfoAreaIds())
            {
                var view = FindView(PageInfoViewKey(areaId));
                if (view == null) continue;
                if (view is System.Windows.Controls.TextBlock tb)
                {
                    tb.Text = text;
                }
                else
                {
                    var innerTb = FindTextBlockInVisualTree(view);
                    if (innerTb != null)
                    {
                        innerTb.Text = text;
                    }
                }
            }
        }

        /// <summary>视频展台特殊模式下更新翻页按钮状态：
        /// 隐藏"新页面"按钮（board.addNewPage），按位置启用/禁用"上一页/下一页"。
        /// 0/x(直播页)上一页灰色，x/x(最后一张照片)下一页灰色。删除按钮保留（0页由 ShowDeleteButton 控制）。</summary>
        private void UpdateBoothPagingButtonsState()
        {
            bool prevEnabled = _boothCurrentPhotoIndex >= 0; // 不在直播页才能上一页
            bool nextEnabled = _boothCurrentPhotoIndex < _capturedPhotos.Count - 1; // 不在最后一张才能下一页

            ApplyBoothPagingButtonsState(prevEnabled, nextEnabled);

            // 异步再覆盖一次：UpdateBoardToolbarState() 内部异步调 UpdatePageInfo() 会重置按钮 IsEnabled，
            // 这里用 DispatcherPriority.Background 确保在它之后执行
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyBoothPagingButtonsState(prevEnabled, nextEnabled);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void ApplyBoothPagingButtonsState(bool prevEnabled, bool nextEnabled)
        {
            // 获取正常前景画刷和禁用画刷（50%透明），与 UpdateIndexInfoDisplay 逻辑一致
            var iconBrush = Application.Current?.TryFindResource("IconForeground") as SolidColorBrush;
            SolidColorBrush disabledBrush = null;
            if (iconBrush != null)
            {
                disabledBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(127, iconBrush.Color.R, iconBrush.Color.G, iconBrush.Color.B));
            }

            // 旧版 MainWindow 中的按钮
            if (BtnWhiteBoardSwitchPrevious != null) BtnWhiteBoardSwitchPrevious.IsEnabled = prevEnabled;
            if (BtnWhiteBoardSwitchNext != null) BtnWhiteBoardSwitchNext.IsEnabled = nextEnabled;
            if (BtnWhiteBoardAdd != null) BtnWhiteBoardAdd.Visibility = Visibility.Collapsed;

            // 新版 BoardToolbar 中的按钮
            // 用 IsEnabledBinding 触发 UpdateIconOpacity，同时恢复 IconGeometryDrawing.Brush
            // （UpdateIndexInfoDisplay 进特殊模式前可能把画刷设成了 disabledBrush，不恢复会残留半透明色）
            foreach (var key in new[] { "board.previousPage.left", "board.previousPage.right" })
            {
                if (FindView(key) is Controls.BoardToolbarButton btn)
                {
                    btn.IsEnabledBinding = prevEnabled;
                    if (btn.IconGeometryDrawing != null && iconBrush != null)
                        btn.IconGeometryDrawing.Brush = prevEnabled ? iconBrush : disabledBrush;
                }
            }
            foreach (var key in new[] { "board.nextPage.left", "board.nextPage.right" })
            {
                if (FindView(key) is Controls.BoardToolbarButton btn)
                {
                    btn.IsEnabledBinding = nextEnabled;
                    if (btn.IconGeometryDrawing != null && iconBrush != null)
                        btn.IconGeometryDrawing.Brush = nextEnabled ? iconBrush : disabledBrush;
                    // 强制文字为"下一页"，防止 UpdateIndexInfoDisplay 在 isLastPage 时改成"新页面"
                    if (btn.LabelTextBlockControl != null)
                        btn.LabelTextBlockControl.Text = Properties.FloatingBarStrings.Board_NextPage;
                }
            }
            // "新页面"组件 Id 是 board.addNewPage（不是 board.addPage）
            // 展台模式下隐藏"新页面"，该位置由独立的展台组件「展开」占位
            foreach (var key in new[] { "board.addNewPage.left", "board.addNewPage.right" })
            {
                if (FindView(key) is Controls.BoardToolbarButton btn) btn.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>退出特殊模式时恢复翻页按钮：显示"新页面"按钮，全部启用。</summary>
        private void RestoreBoothPagingButtons()
        {
            if (BtnWhiteBoardSwitchPrevious != null) BtnWhiteBoardSwitchPrevious.IsEnabled = true;
            if (BtnWhiteBoardSwitchNext != null) BtnWhiteBoardSwitchNext.IsEnabled = true;
            if (BtnWhiteBoardAdd != null) BtnWhiteBoardAdd.Visibility = Visibility.Visible;

            foreach (var key in new[] {
                "board.previousPage.left", "board.previousPage.right",
                "board.nextPage.left", "board.nextPage.right",
                "board.addNewPage.left", "board.addNewPage.right"
            })
            {
                if (FindView(key) is Controls.BoardToolbarButton btn)
                {
                    btn.IsEnabledBinding = true;
                    btn.Visibility = Visibility.Visible;
                }
            }
        }

        /// <summary>
        /// 是否启用多指书写（桌面/白板各自取对应设置，临时多指模式优先）。
        /// 普通模式与视频展台模式共用：开启时每个触点独立成笔，双指手势让位给书写。
        /// </summary>
        private bool MultiTouchWritingEnabled => isInMultiTouchMode
            || GestureMultiTouchEnabledForCurrentContext;

        /// <summary>展台漫游工具是否激活：展台漫游强制开启移动与双指缩放（不受手势菜单/多指书写限制），禁用旋转。</summary>
        private bool IsVideoBoothRoamingActive => _isVideoPresenterSpecialMode && IsRoamingToolSelected;

        /// <summary>展台模式：是否允许双指移动预览（漫游强制开启，其余遵循展台手势设置）。</summary>
        private bool BoothTwoFingerTranslateEnabled =>
            IsVideoBoothRoamingActive || GestureTwoFingerTranslateEnabledForCurrentContext;

        /// <summary>展台模式：是否允许双指缩放预览（漫游强制开启，其余遵循展台手势设置）。</summary>
        private bool BoothTwoFingerZoomEnabled =>
            IsVideoBoothRoamingActive || GestureTwoFingerZoomEnabledForCurrentContext;

        /// <summary>
        /// 展台手势判定用的"当前手指数量"。
        /// 以我们自己记账的触点数（<see cref="_boothDownTouchIds"/>）与 WPF 上报的 manipulator 数取较小者。
        /// 原因：多指书写收笔后 WPF 的操纵会话可能残留接触，单指会被上报成 2 个 manipulator；
        /// 取较小者可确保"单指写字"不会被误判成"双指平移/缩放"。
        /// </summary>
        private int ResolveBoothGestureFingerCount(int reportedCount)
        {
            int downCount = _boothDownTouchIds.Count;
            if (downCount <= 0) return reportedCount;
            return Math.Min(reportedCount, downCount);
        }

        /// <summary>
        /// 展台：单指触摸是否应驱动预览的平移/缩放。
        /// 判定取"保守并集"——只要任一信号表明当前是书写/擦除，就禁止单指驱动预览：
        ///   1. 画布处于书写/擦除编辑模式（EditingMode = Ink / 点擦 / 线擦）；
        ///   2. 多指书写正在采集笔迹（该触点属于书写，不是手势）；
        ///   3. 逻辑工具是笔 / 橡皮 / 图形（Cursor 亦不允许，见下方说明）。
        /// 只有明确的"漫游"工具才允许单指拖动预览；套索选择保留给画布原生选择，
        /// 避免单指既选择又把摄像头画面拖走。
        /// 之所以要多个信号取并集：实测存在"工具模式与编辑模式不一致"的启动态
        /// （逻辑工具报 Cursor，但 EditingMode 已是 Ink，用户看到的就是笔模式），
        /// 只看逻辑工具会让单指既写字又把画面拖走。
        /// </summary>
        private bool AllowBoothSingleFingerPreview()
        {
            if (inkCanvas == null) return false;

            // 1. 画布处于书写/擦除模式：单指一定用于书写或擦除
            var mode = inkCanvas.EditingMode;
            if (mode == InkCanvasEditingMode.Ink
                || mode == InkCanvasEditingMode.EraseByPoint
                || mode == InkCanvasEditingMode.EraseByStroke)
                return false;

            // 2. 多指书写正在采集笔迹（非漫游）：该触点归属书写
            if (!IsVideoBoothRoamingActive && MultiTouchWritingEnabled
                && (_activeTouchStrokeIds.Count > 0 || _activeRealtimeTouchStrokeIds.Count > 0))
                return false;

            // 3. 逻辑工具：只有明确的漫游工具才允许单指拖动预览。
            //    注意这里**不接受 Cursor**：_currentToolMode 的初始值就是 "cursor"，
            //    在用户没点过任何工具时它会与真实画布状态不一致（画布已是笔模式、工具却报 Cursor），
            //    之前正是这个不一致让"笔下单指"被当成可拖动预览。
            switch (ResolveLogicalInkTool())
            {
                case LogicalInkTool.BoardRoam:
                    return true;
                default:
                    // Select（套索选择）/ Pen / PointEraser / StrokeEraser / Shape / Cursor：不驱动预览
                    return false;
            }
        }

        /// <summary>
        /// 视频展台内，当前逻辑工具是否允许 WPF InkCanvas 保持笔编辑模式。
        /// 漫游、套索、光标、橡皮和图形都不能被"自动恢复"成 Ink，
        /// 否则展台漫游会落回 WPF 输入栈并在拖动画面的同时写出墨迹。
        /// </summary>
        private bool CanUseWpfInkEditingModeInBooth()
            => _isVideoPresenterSpecialMode
               && drawingShapeMode == 0
               && ResolveLogicalInkTool() == LogicalInkTool.Pen
               && !RawBoothWpfInkMustStayNone
               && !IsWinRTInkPipelineAvailable;

        /// <summary>
        /// 展台内漫游/光标工具不应进入 WPF 手写笔采集。
        /// </summary>
        private bool IsBoothPreviewPointerTool()
            => _isVideoPresenterSpecialMode
               && ResolveLogicalInkTool() is LogicalInkTool.BoardRoam or LogicalInkTool.Cursor;

        /// <summary>
        /// 展台模式不支持双指旋转手势（画面旋转请用展台菜单的旋转按钮），
        /// 进入/退出展台时把手势面板里的"双指旋转"开关置灰禁用。
        /// </summary>
        private void SetBoothGestureRotationUiEnabled(bool enabled)
        {
            SetRow(FloatingBarGesturePopupContent);
            SetRow(BoardGesturePopupContent);

            void SetRow(Ink_Canvas.Controls.GesturePopupContent content)
            {
                if (content == null) return;
                content.SetRotationRowAvailable(enabled);
            }
        }

        /// <summary>进入视频展台特殊模式：白板背景变 #333333，隐藏所有选择框，准备全屏预览。</summary>
        private void EnterVideoPresenterSpecialMode(bool capturePreviousSlot = true)
        {
            if (_isVideoPresenterSpecialMode) return;
            using var modeTransitionToolMutation = BeginModeTransitionToolMutationScope();
            // 进入展台前保存桌面/白板自己的工具状态；展台使用独立槽。
            // 若是从桌面经 ImageBlackboard_MouseUp 临时切进白板再立即进展台，
            // 白板槽位尚在切换途中，不要用半成品状态覆盖它。
            if (capturePreviousSlot)
                CaptureToolState(CurrentToolStateSlot());
            _isVideoPresenterSpecialMode = true;
            // 首次进入展台没有历史状态，保持现有默认（红色笔）；再次进入恢复展台上次的工具。
            QueueToolStateRestore();
            _toolModeBeforeSpecialMode = string.IsNullOrWhiteSpace(_currentToolMode)
                ? "cursor"
                : _currentToolMode;
            // 任何入口进入展台时，先移除任务栏占位窗口
            CloseBoothTaskbarPlaceholder();
            // 进入展台即开始新的展台会话，清除「返回白板后待最小化」的状态
            _boothReturnedToWhiteboard = false;
            // 清空触点记账，避免上一次展台会话残留影响手势判定
            _boothDownTouchIds.Clear();
            // 展台不支持双指旋转手势，置灰对应开关
            SetBoothGestureRotationUiEnabled(false);
            // 每次进入展台都重置预览成功标记与兜底重试计数
            _boothMediaOpened = false;
            _boothPreviewRestartRetryCount = 0;
            LogHelper.WriteLogToFile(
                $"[Booth] 进入视频展台拍摄模式: 页面={_boothCurrentPhotoIndex}, 编辑模式={inkCanvas?.EditingMode}",
                LogHelper.LogType.Info);

            // 虚拟分页：优先保持上次阅读的页面（若上次在照片页且该照片仍有效，则进入后恢复该照片）
            int restorePhotoIndex = -1;
            if (_boothLastViewedPhotoIndex >= 0 && _boothLastViewedPhotoIndex < _capturedPhotos.Count)
            {
                restorePhotoIndex = _boothLastViewedPhotoIndex;
            }
            _boothCurrentPhotoIndex = restorePhotoIndex;
            ConfigureBoothCameraPresentation();

            // 墨迹物理隔离：进入展台前，若处于白板模式，先保存白板当前页的墨迹与内容，
            // 并清空画布与撤销重做历史，确保展台启动时画布干净，绝不吸附或串入白板墨迹。
            try
            {
                if (currentMode != 0)
                {
                    SaveStrokes();
                }
                if (inkCanvas != null)
                {
                    inkCanvas.Strokes.Clear();
                    timeMachine?.ClearStrokeHistory();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] 进入展台前保存并清理白板墨迹失败: {ex.Message}", LogHelper.LogType.Warning);
            }

            try
            {
                // 保存当前 inkCanvas EditingMode，退出时恢复
                _inkEditingModeBeforeSpecialMode = inkCanvas?.EditingMode ?? InkCanvasEditingMode.Ink;

                // 显示深色背景容器
                if (VideoPresenterSpecialModeContainer != null)
                {
                    VideoPresenterSpecialModeContainer.Visibility = Visibility.Visible;
                }

                // 确保 GridBackgroundCover 可见（让其他深色背景元素也显示）
                if (GridBackgroundCover != null)
                {
                    GridBackgroundCover.Visibility = Visibility.Visible;
                }

                // 隐藏所有选择框与残余橡皮/漫游交互状态（清空进入前的残留状态）
                DisableEraserOverlay();
                HideAllSelectionOverlays();
                CancelBoardRoamingInteraction();

                // 特殊模式下必须开启 IsManipulationEnabled，否则触摸不会被 WPF 提升为 Manipulation 事件，
                // VideoPresenterSpecialMode_ManipulationDelta 收不到拖动/缩放（BtnSelect_Click 在普通模式下
                // 会把 IsManipulationEnabled 设为 false，进入特殊模式时必须强制改回 true）。
                if (inkCanvas != null)
                {
                    inkCanvas.IsManipulationEnabled = true;
                }

                // 展台笔工具书写已经交给 raw：立即关掉 WPF 内建墨迹采集，
                // 避免 DynamicRenderer 在触摸线程起湿墨后与 raw 自绘争用 InkPresenter（会崩进程）。
                if (RawBoothInkKeepsWpfEditingNone && inkCanvas != null)
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                }

                // 展台批注默认使用红色笔：只改笔色与颜色指示器，不强制切到笔模式，
                // 避免破坏进入展台前选择的工具状态。
                try
                {
                    if (currentMode != 0) lastBoardInkColor = 1;
                    else lastDesktopInkColor = 1;
                    CheckColorTheme();
                    UpdateBoardPenIconColor();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Booth] 设置展台默认红色笔失败: {ex.Message}", LogHelper.LogType.Info);
                }

                // 不强制切 EditingMode：保留用户当前模式。
                //   - 笔模式（Ink）：用户可在预览画面上绘制墨迹批注，触摸手势不会拖动预览
                //     （Main_Grid_ManipulationDelta 在 Ink 模式下走正常墨迹绘制路径，不走特殊模式缩放）
                //   - 漫游模式：触摸手势用于拖动/缩放摄像头预览画面
                //   - 套索选择模式（Select）：正常套索选择墨迹与对象，不拖动预览
                // 用户可以在视频展台期间随时切换笔/套索选择/漫游工具来改变行为。

                // 显示占位文字（直到摄像头找到并开始预览）
                // 仅当恢复到直播页时才显示正在查找设备；若恢复到照片页，直接隐藏占位文字，严禁启动摄像头
                if (VideoPresenterSearchingText != null)
                {
                    if (restorePhotoIndex >= 0)
                    {
                        VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        VideoPresenterSearchingText.Text = "正在查找展台设备...";
                        VideoPresenterSearchingText.Visibility = Visibility.Visible;
                    }
                }
                // VideoCaptureElement 自己管理渲染（VMR9 + D3DImage），不需要清空 Source
                // 若之前的预览仍在运行，先停止避免设备占用
                try { VideoPresenterFullCanvasImage?.Stop(); }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Booth] 进入展台特殊模式前停止上一次的实时预览失败: {ex.Message}", LogHelper.LogType.Info);
                }

                if (restorePhotoIndex >= 0)
                {
                    // 恢复上次阅读的照片页（isInternalSwitch: false 跳过切换前的保存）
                    SwitchBoothToPhotoPage(restorePhotoIndex, isInternalSwitch: false);
                }
                else
                {
                    // 恢复直播页缩放与平移（保留上次直播页的缩放位置）
                    _boothPreviewScale = _boothLiveScale > 0 ? _boothLiveScale : 1.0;
                    _boothPreviewTranslateX = _boothLiveTranslateX;
                    _boothPreviewTranslateY = _boothLiveTranslateY;
                    ApplyBoothPreviewTransform();

                    // 恢复直播页墨迹
                    RestoreBoothStrokesFromSlot(-1);

                    // 虚拟分页：更新页码与侧边栏
                    UpdateBoothPageInfoDisplay();
                    RefreshBoothPageListView();
                }

                // 若矫正开关已开启且当前在直播页，启动实时识别框定时器
                if (Settings?.Automation?.IsEnablePhotoCorrection == true && restorePhotoIndex < 0)
                {
                    StartPaperDetectTimer();
                }

                // 重建白板工具栏：让"仅视频展台显示"的展台组件出现
                RebuildBoardToolbar();

                // 重建后按钮是全新的，需要重新套用展台分页状态
                // （"新页面"按钮在此位置复用为"展开页码预览"）
                UpdateBoothPageInfoDisplay();

                // 刷新侧栏页码列表：填充第 0 项（直播页，文字"再次点击返回直播画面"）
                RefreshBoothPageListView();

                // 摄像头画面可能是白纸等亮背景，先按深色占位背景显示浅色文字，
                // 待首帧到达后再按画面实际亮度校正（避免白字落在白纸上看不清）
                UpdateWatermarkForegroundByBackground();
                ScheduleBoothWatermarkColorRefresh();

                // 同步逻辑工具与工具栏高亮。必须放在 RebuildBoardToolbar() 之后：
                // 重建会生成全新的按钮实例，之前套用的选中背景会丢失。
                // 进入展台默认使用漫游：先同步落定，避免先用白板笔高亮，
                // 同时把套索选择保留为真正的选择工具。
                if (inkCanvas != null)
                {
                    drawingShapeMode = 0;
                    forceEraser = false;
                    ActivateBoardRoamingMode(togglePopupWhenActive: false, hideSubPanels: false);
                }
                RefreshGestureTogglesForCurrentContext();

                // 展台沿用进入前模式的手势设置；进入后按当前模式重建多指书写运行时，
                // 避免“开关显示开着但手势不生效、要手动关开一次”。
                SyncMultiTouchModeWithCurrentMode();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"EnterVideoPresenterSpecialMode 异常: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>退出视频展台特殊模式：恢复白板背景，保留展台拍照供下次进入继续查看。</summary>
        private void ExitVideoPresenterSpecialMode(bool exitingToDesktop = false)
        {
            if (!_isVideoPresenterSpecialMode) return;
            using var modeTransitionToolMutation = BeginModeTransitionToolMutationScope();
            ResetBoothDirectTouchContacts();
            CommitBoothInkPreview();
            // 保存方法依赖展台模式标志，必须在退出模式前调用。
            SaveCurrentBoothState();
            // 记录展台自己的工具状态，退出后恢复桌面/白板的独立槽。
            CaptureToolState(CurrentToolStateSlot());
            _isVideoPresenterSpecialMode = false;
            ReleaseBoothCameraPresentation();
            // 退出展台后恢复双指旋转开关
            SetBoothGestureRotationUiEnabled(true);
            BoardGesturePopupContent?.SetBoothRoamingMode(false);
            FloatingBarGesturePopupContent?.SetBoothRoamingMode(false);
            RefreshGestureTogglesForCurrentContext();
            _boothMediaOpened = false;
            _boothPreviewRestartRetryCount = 0;
            LogHelper.WriteLogToFile(
                $"[Booth] 退出视频展台拍摄模式 (exitingToDesktop={exitingToDesktop}, currentMode={currentMode})，保留拍摄态墨迹、缩放位置与旋转状态",
                LogHelper.LogType.Info);

            // 停止 A4 纸实时识别定时器并隐藏覆盖层
            StopPaperDetectTimer();

            try
            {
                // 彻底清理活动触摸/鼠标/捕获与临时工具状态，防止选择框、橡皮擦层或漫游残留锁死输入
                try { AbortAllActiveTouchInputs(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                try { CancelAllRawMouseStrokes(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                try { TouchSuite.RawInput.RawMouseInput.ResetButtons(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                _boothDownTouchIds.Clear();
                _boothTouchSavedInkEditingMode = null;
                _rawSavedEditingModeValid = false;
                _isBoothMouseDragging = false;
                try { inkCanvas?.ReleaseAllTouchCaptures(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                try { inkCanvas?.ReleaseStylusCapture(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                try { inkCanvas?.ReleaseMouseCapture(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                ClearAllSelection();
                DisableEraserOverlay();
                CancelBoardRoamingInteraction();
                EndBoardRoaming();
                drawingShapeMode = 0;
                forceEraser = false;
                forcePointEraser = false;
                isSingleFingerDragMode = false;

                // 隐藏特殊模式容器
                if (VideoPresenterSpecialModeContainer != null)
                {
                    VideoPresenterSpecialModeContainer.Visibility = Visibility.Collapsed;
                }

                // 清除冻结画面（恢复实时预览）
                ClearFrozenFrame();

                // 留在白板时必须保持白板背景幕布可见；回到桌面时才收起幕布。
                if (GridBackgroundCover != null)
                {
                    GridBackgroundCover.Visibility = (!exitingToDesktop && currentMode == 1)
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }

                // 清空画布当前呈现的墨迹以恢复普通白板，展台墨迹安全封存在各槽位中
                if (inkCanvas != null)
                {
                    inkCanvas.Strokes.Clear();
                    timeMachine?.ClearStrokeHistory();
                }
                // 重置旋转基准
                ResetRotationBaseline();

                if (exitingToDesktop)
                {
                    if (inkCanvas != null)
                        inkCanvas.IsManipulationEnabled = true;
                }
                else
                {
                    // 退出展台回到白板：重建白板工具栏，移除展台专用组件
                    RebuildBoardToolbar();
                    TraceToolbarMode("booth exit restore tool mode");
                }

                // 停止 VideoCaptureElement 预览，释放 DirectShow 图
                Interlocked.Increment(ref _boothCameraPropertyRefreshGeneration);
                VideoPresenterFullCanvasImage?.ResetVideoFrameTracking();
                try { VideoPresenterFullCanvasImage?.Stop(); }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Booth] 退出特殊模式时停止展台实时预览失败: {ex.Message}", LogHelper.LogType.Info);
                }
                // 释放摄像头属性控制占用的常驻 FilterGraphNoThread 资源。
                // 必须延迟到后台线程执行：VideoCaptureElement.Stop() 是异步的（WPFMediaKit 内部异步清理 FilterGraph），
                // 立即同步释放 source filter 的 COM 对象会与 VideoCaptureElement 的 DirectShow 图清理竞争设备锁，
                // 导致 UI 线程死锁（打开设置窗口时 ExitVideoPresenterSpecialMode 卡死）。
                // 延迟 500ms 让 VideoCaptureElement 先完全释放设备，再在后台线程释放 COM 对象。
                var svcForRelease = _cameraService;
                if (svcForRelease != null)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Task.Delay(500);
                            svcForRelease.ReleaseCameraPropertyControl();
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"延迟释放摄像头属性控制资源失败: {ex.Message}", LogHelper.LogType.Warning);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ExitVideoPresenterSpecialMode 异常: {ex.Message}", LogHelper.LogType.Error);
            }

            if (exitingToDesktop)
            {
                return;
            }

            // 退出特殊模式后恢复白板正常页码显示。
            // 这三个恢复动作都在 try 之外（上面 catch 只包住清理逻辑），
            // 展台期间页码列表被换成虚拟分页项，CurrentWhiteboardIndex / 集合长度可能不一致，
            // 任一步抛异常都会从 Click 处理器冒泡成 UI 线程未处理异常 —— 必须兜住。
            try
            {
                UpdateIndexInfoDisplay();
                // 恢复白板侧栏页码列表（覆盖视频展台虚拟分页项，重新填充实际白板页）
                RefreshBlackBoardSidePageListView();

                // 恢复翻页按钮（显示"新页面"按钮，全部启用）
                RestoreBoothPagingButtons();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ExitVideoPresenterSpecialMode 恢复白板状态异常: {ex.Message}", LogHelper.LogType.Error);
            }

            // 退出特殊模式后按白板/黑板（含自定义背景色）重新计算水印文字颜色
            UpdateWatermarkForegroundByBackground();

            // 墨迹隔离：若退出特殊模式后依然停留在白板中，将白板原本的墨迹与子元素完整恢复到画布
            if (currentMode == 1)
            {
                try
                {
                    RestoreStrokes();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Booth] 退出展台后恢复白板墨迹失败: {ex.Message}", LogHelper.LogType.Warning);
                }

                if (_modeToolStates[1].Valid)
                {
                    ApplyToolState(1);
                }
                ApplyModeEntryToolDefault();
                try
                {
                    CheckColorTheme();
                    UpdateBoardPenIconColor();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Booth] 退出展台后刷新白板笔色失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }
            else
            {
                if (_modeToolStates[0].Valid)
                {
                    ApplyToolState(0);
                }
                else
                {
                    SetCurrentToolMode(InkCanvasEditingMode.None);
                    UpdateCurrentToolMode("cursor");
                }
            }

            // 退出展台后把多指书写运行时对齐到当前（白板/桌面）模式自己的设置。
            SyncMultiTouchModeWithCurrentMode();
            QueueToolStateRestore();
        }

        /// <summary>隐藏所有选择框（墨迹选择框、图片选择框、图片缩放手柄）。</summary>
        private void HideAllSelectionOverlays()
        {
            ClearAllSelection();
        }

        /// <summary>把当前 _boothPreviewScale / Translate 应用到全屏预览 Image 的 RenderTransform。</summary>
        private void ApplyBoothPreviewTransform()
        {
            ClampBoothPreviewTranslation();
            if (VideoPresenterFullCanvasScale == null || VideoPresenterFullCanvasTranslate == null) return;
            VideoPresenterFullCanvasScale.ScaleX = _boothPreviewScale;
            VideoPresenterFullCanvasScale.ScaleY = _boothPreviewScale;
            VideoPresenterFullCanvasTranslate.X = _boothPreviewTranslateX;
            VideoPresenterFullCanvasTranslate.Y = _boothPreviewTranslateY;

            // 同步冻结画面 Image 的变换（与 VideoCaptureElement 对齐，确保批注与画面一致）
            if (VideoPresenterFrozenFrameScale != null) VideoPresenterFrozenFrameScale.ScaleX = _boothPreviewScale;
            if (VideoPresenterFrozenFrameScale != null) VideoPresenterFrozenFrameScale.ScaleY = _boothPreviewScale;
            if (VideoPresenterFrozenFrameTranslate != null) VideoPresenterFrozenFrameTranslate.X = _boothPreviewTranslateX;
            if (VideoPresenterFrozenFrameTranslate != null) VideoPresenterFrozenFrameTranslate.Y = _boothPreviewTranslateY;
            _boothCameraPresentationController?.UpdateTransform();

            // 视口自适应采样控制（EasiCamera 策略）：
            // 缩小时 (_boothPreviewScale <= 1.0) 开启 LowQuality 双线性降采样，节省显卡纹理下采样带宽与计算量；
            // 放大时 (_boothPreviewScale > 1.2) 提升为 HighQuality 呈现精细细节。
            var mode = _boothPreviewScale > 1.2
                ? System.Windows.Media.BitmapScalingMode.HighQuality
                : System.Windows.Media.BitmapScalingMode.LowQuality;

            if (VideoPresenterFullCanvasImage != null
                && System.Windows.Media.RenderOptions.GetBitmapScalingMode(VideoPresenterFullCanvasImage) != mode)
            {
                System.Windows.Media.RenderOptions.SetBitmapScalingMode(VideoPresenterFullCanvasImage, mode);
            }

            if (VideoPresenterFrozenFrameImage != null
                && System.Windows.Media.RenderOptions.GetBitmapScalingMode(VideoPresenterFrozenFrameImage) != mode)
            {
                System.Windows.Media.RenderOptions.SetBitmapScalingMode(VideoPresenterFrozenFrameImage, mode);
            }

            // 外部导入/拍摄的照片动态分辨率切换（EasiCamera 策略）：
            // 缩小时 (_boothPreviewScale <= 1.0) 使用降低分辨率的 PreviewImage 节省显存与采样负载；
            // 放大时 (_boothPreviewScale > 1.2) 动态提升为高清原图 Image；
            // 1.0 ~ 1.2 为防抖滞后区间，保持当前使用的图源不变。
            if (_boothCurrentPhotoIndex >= 0 && _boothCurrentPhotoIndex < _capturedPhotos.Count)
            {
                var currentPhoto = _capturedPhotos[_boothCurrentPhotoIndex];
                if (currentPhoto != null && VideoPresenterFrozenFrameImage != null)
                {
                    if (_boothPreviewScale <= 1.0 && currentPhoto.PreviewImage != null)
                    {
                        if (!ReferenceEquals(VideoPresenterFrozenFrameImage.Source, currentPhoto.PreviewImage))
                        {
                            VideoPresenterFrozenFrameImage.Source = currentPhoto.PreviewImage;
                        }
                    }
                    else if (_boothPreviewScale > 1.2)
                    {
                        if (!ReferenceEquals(VideoPresenterFrozenFrameImage.Source, currentPhoto.Image))
                        {
                            VideoPresenterFrozenFrameImage.Source = currentPhoto.Image;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 展台捏合时只对墨迹层做一次缓存后的 RenderTransform 预览。真实 Stroke 点位、笔宽
        /// 和历史统一在本次手势结束时提交，避免每个触摸帧重算整页墨迹。
        /// </summary>
        private bool EnsureBoothInkPreview()
        {
            if (_boothInkPreviewActive) return true;
            if (!_isVideoPresenterSpecialMode || inkCanvas == null
                || inkCanvas.Strokes.Count == 0 || InkCanvasGridForInkReplay == null)
                return false;

            var target = InkCanvasGridForInkReplay;
            var originalTransform = target.RenderTransform;
            if (originalTransform != null && !originalTransform.Value.IsIdentity)
                return false;

            _boothInkPreviewGpuOnly = IsGpuInkActive;
            _boothInkPreviewTarget = target;
            _boothInkPreviewOriginalTransform = originalTransform;
            _boothInkPreviewOriginalCacheMode = target.CacheMode;
            _boothInkPreviewMatrix = Matrix.Identity;
            _boothInkPreviewStartScale = _boothPreviewScale > 0 ? _boothPreviewScale : 1;
            _boothInkPreviewStartTranslateX = _boothPreviewTranslateX;
            _boothInkPreviewStartTranslateY = _boothPreviewTranslateY;
            _committedGestureMatrix = Matrix.Identity;
            if (CommittedInkLayer != null)
                CommittedInkLayer.RenderTransform = Transform.Identity;
            if (!_boothInkPreviewGpuOnly)
            {
                target.SetCurrentValue(UIElement.RenderTransformProperty, new MatrixTransform(Matrix.Identity));
                target.SetCurrentValue(UIElement.CacheModeProperty, new BitmapCache
                {
                    RenderAtScale = 1,
                    SnapsToDevicePixels = false,
                    EnableClearType = false
                });
            }
            _boothInkPreviewActive = true;
            return true;
        }

        private void UpdateBoothInkPreviewFromState()
        {
            if (!_boothInkPreviewActive) return;

            double scaleRatio = _boothInkPreviewStartScale > 0
                ? _boothPreviewScale / _boothInkPreviewStartScale
                : 1;
            double translateX = _boothPreviewTranslateX
                - _boothInkPreviewStartTranslateX * scaleRatio;
            double translateY = _boothPreviewTranslateY
                - _boothInkPreviewStartTranslateY * scaleRatio;
            var previousMatrix = _boothInkPreviewMatrix;
            _boothInkPreviewMatrix = new Matrix(
                scaleRatio, 0, 0, scaleRatio, translateX, translateY);

            if (_boothInkPreviewGpuOnly)
            {
                // DComp/GPU 墨迹不跟随 WPF 根节点的 RenderTransform，必须直接变换 GPU host；
                // 图片等 WPF 子元素按帧增量同步，避免与 GPU 预览叠加。
                _gpuInkHost?.SetPreviewTransform(_boothInkPreviewMatrix);
                if (inkCanvas != null && inkCanvas.Children.Count > 0)
                {
                    var delta = _boothInkPreviewMatrix;
                    if (previousMatrix.HasInverse)
                    {
                        var inverse = previousMatrix;
                        inverse.Invert();
                        delta = Matrix.Multiply(inverse, _boothInkPreviewMatrix);
                    }
                    if (!delta.IsIdentity)
                        TransformCanvasImages(delta);
                }
            }
            else
            {
                var transform = new MatrixTransform(_boothInkPreviewMatrix);
                if (transform.CanFreeze) transform.Freeze();
                _boothInkPreviewTarget?.SetCurrentValue(
                    UIElement.RenderTransformProperty, transform);
            }
        }

        private void CommitBoothInkPreview()
        {
            if (!_boothInkPreviewActive) return;

            var target = _boothInkPreviewTarget;
            var originalTransform = _boothInkPreviewOriginalTransform;
            var originalCacheMode = _boothInkPreviewOriginalCacheMode;
            var matrix = _boothInkPreviewMatrix;
            double scaleRatio = _boothInkPreviewStartScale > 0
                ? _boothPreviewScale / _boothInkPreviewStartScale
                : 1;
            bool changed = !matrix.IsIdentity;
            bool gpuOnly = _boothInkPreviewGpuOnly;
            bool wasSelfRendering = _committedInkSelfRender;
            bool previousApplying = _isApplyingCanvasGesture;

            _boothInkPreviewActive = false;
            _boothInkPreviewGpuOnly = false;
            _boothInkPreviewTarget = null;
            _boothInkPreviewOriginalTransform = null;
            _boothInkPreviewOriginalCacheMode = null;
            _boothInkPreviewMatrix = Matrix.Identity;

            _isApplyingCanvasGesture = true;
            bool gpuBatch = gpuOnly && changed && _gpuInkHost != null;
            if (gpuBatch) _gpuInkHost.BeginBatchUpdate();
            try
            {
                if (changed && inkCanvas != null && inkCanvas.Strokes.Count > 0)
                {
                    if (wasSelfRendering) _committedInkSelfRender = false;
                    inkCanvas.Strokes.Transform(matrix, false);

                    if (Math.Abs(scaleRatio - 1) >= 0.0001)
                    {
                        foreach (var stroke in inkCanvas.Strokes)
                        {
                            var attributes = stroke.DrawingAttributes;
                            if (attributes == null) continue;
                            attributes.Width = Math.Max(0.5,
                                Math.Min(100.0, attributes.Width * scaleRatio));
                            attributes.Height = Math.Max(0.5,
                                Math.Min(100.0, attributes.Height * scaleRatio));
                        }
                    }

                    timeMachine?.TransformStrokesInHistory(matrix, inkCanvas.Strokes);
                    if (!gpuOnly)
                        TransformCanvasImages(matrix);
                    UpdateGestureCircleGeometry();
                    ResetRotationBaseline();
                    _committedGestureMatrix = Matrix.Identity;
                    _committedRebuildNeeded = true;
                }
                if (gpuBatch)
                    _gpuInkHost.ClearPreviewTransform();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Booth] 提交展台墨迹缩放失败: {ex}", LogHelper.LogType.Warning);
            }
            finally
            {
                if (gpuBatch)
                    _gpuInkHost.EndBatchUpdate(flushImmediately: true);
                _isApplyingCanvasGesture = previousApplying;
                _committedInkSelfRender = wasSelfRendering;
                if (!gpuOnly && target != null)
                {
                    target.SetCurrentValue(UIElement.RenderTransformProperty, originalTransform);
                    target.SetCurrentValue(UIElement.CacheModeProperty, originalCacheMode);
                }
                if (CommittedInkLayer != null && changed)
                {
                    CommittedInkLayer.RenderTransform = Transform.Identity;
                    if (wasSelfRendering && CommittedInkLayer.Visibility == Visibility.Visible)
                    {
                        RebuildCommittedStrokeVisuals();
                        _committedRebuildNeeded = false;
                    }
                }
            }
        }

        /// <summary>
        /// 离开展台漫游/手势工具前先提交预览并清掉 DComp 预览矩阵。
        /// 否则残留的预览变换会让新工具的首笔无法进入 D3D11 湿墨覆盖层，只能退回 WPF 实时层。
        /// </summary>
        private void FinalizeBoothPreviewBeforeToolChange()
        {
            if (!_isVideoPresenterSpecialMode) return;
            StopBoothRoamInertia(commitPreview: true);
            if (_boothTouchContacts.Count > 0 || _isBoothDirectTouchGestureActive)
                ResetBoothDirectTouchContacts();
            else
                CommitBoothInkPreview();
            if (_gpuInkHost?.HasPreviewTransform == true)
                _gpuInkHost.ClearPreviewTransform(flushIfNeeded: true);
        }

        private System.Windows.Point MapBoothInkPreviewInputPoint(System.Windows.Point point)
            => _boothInkPreviewActive && !_boothInkPreviewGpuOnly
                ? _boothInkPreviewMatrix.Transform(point)
                : point;

        private System.Windows.Point MapBoothInkPreviewPointToTransformedLocal(
            System.Windows.Point point)
        {
            if (!_boothInkPreviewActive || _boothInkPreviewGpuOnly
                || !_boothInkPreviewMatrix.HasInverse)
                return point;
            var inverse = _boothInkPreviewMatrix;
            inverse.Invert();
            return inverse.Transform(point);
        }

        /// <summary>
        /// 保存当前展台页面的全部状态（墨迹、缩放、位移、旋转及最后阅读页码）。
        /// 在切换页面（照片之间切换、照片与直播切换）或退出展台前调用。
        /// </summary>
        private void SaveCurrentBoothState()
        {
            if (!_isVideoPresenterSpecialMode) return;
            ResetBoothDirectTouchContacts();
            CommitBoothInkPreview();
            try
            {
                // 1. 保存当前画布墨迹
                SaveCurrentBoothStrokesToSlot();

                // 2. 保存当前画面的缩放、平移与旋转
                if (_boothCurrentPhotoIndex >= 0 && _boothCurrentPhotoIndex < _capturedPhotos.Count)
                {
                    var photo = _capturedPhotos[_boothCurrentPhotoIndex];
                    if (photo != null)
                    {
                        photo.Scale = _boothPreviewScale > 0 ? _boothPreviewScale : 1.0;
                        photo.TranslateX = _boothPreviewTranslateX;
                        photo.TranslateY = _boothPreviewTranslateY;
                        photo.RotationAngle = VideoPresenterFullCanvasRotation?.Angle ?? 0.0;
                    }
                }
                else
                {
                    _boothLiveScale = _boothPreviewScale > 0 ? _boothPreviewScale : 1.0;
                    _boothLiveTranslateX = _boothPreviewTranslateX;
                    _boothLiveTranslateY = _boothPreviewTranslateY;
                }

                // 3. 记录最后浏览的页码
                _boothLastViewedPhotoIndex = _boothCurrentPhotoIndex;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(string.Format("[Booth] 保存当前展台页面状态失败: {0}", ex.Message), LogHelper.LogType.Warning);
            }
        }


        /// <summary>
        /// 把当前 inkCanvas.Strokes 保存到当前槽位：
        /// 若当前在照片预览页（_boothCurrentPhotoIndex >= 0），保存到对应 CapturedImage.Strokes；
        /// 若当前在直播页（_boothCurrentPhotoIndex == -1），保存到 _liveStrokesSnapshot。
        /// 切换页码前调用，避免墨迹串台。
        /// </summary>
        private void SaveCurrentBoothStrokesToSlot()
        {
            if (inkCanvas == null) return;
            try
            {
                var current = inkCanvas.Strokes;
                System.Windows.Ink.StrokeCollection target;
                if (_boothCurrentPhotoIndex >= 0 && _boothCurrentPhotoIndex < _capturedPhotos.Count)
                {
                    target = _capturedPhotos[_boothCurrentPhotoIndex].Strokes;
                }
                else
                {
                    target = _liveStrokesSnapshot;
                }
                target.Clear();
                if (current != null && current.Count > 0)
                {
                    // Clone 避免后续 inkCanvas.Strokes.Clear() 影响快照
                    foreach (var s in current) target.Add(s.Clone());
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存当前页墨迹失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 从指定槽位恢复墨迹到 inkCanvas.Strokes：
        /// photoIndex >= 0 时从对应照片的 Strokes 恢复；&lt; 0 时从直播页快照恢复。
        /// 切换页码后调用，让墨迹跟着照片切换。
        /// </summary>
        private void RestoreBoothStrokesFromSlot(int photoIndex)
        {
            if (inkCanvas == null) return;
            try
            {
                System.Windows.Ink.StrokeCollection source;
                if (photoIndex >= 0 && photoIndex < _capturedPhotos.Count)
                {
                    source = _capturedPhotos[photoIndex].Strokes;
                }
                else
                {
                    source = _liveStrokesSnapshot;
                }
                inkCanvas.Strokes.Clear();
                if (source != null && source.Count > 0)
                {
                    // Clone 避免后续编辑影响快照
                    foreach (var s in source) inkCanvas.Strokes.Add(s.Clone());
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"恢复页墨迹失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 计算指定角度下视频画面的变换矩阵（绕画面视觉中心旋转 + 90/270 缩小 fit 容器）。
        /// 画面视觉中心 = 容器中心经 RenderTransform 缩放和平移后的位置：
        ///   cx = containerW/2 * previewScale + previewTranslateX
        ///   cy = containerH/2 * previewScale + previewTranslateY
        /// 墨迹在 inkCanvas 坐标系（容器坐标），移动时已同步平移，所以旋转中心必须用画面视觉中心，
        /// 否则移动后旋转墨迹会绕容器中心转，与画面不同步。
        /// 0°/180°：scale=1.0；90°/270°：scale=min(H/imgW, W/imgH)/min(W/imgW, H/imgH)。
        /// 当 imgW/imgH=0 时回退到老公式 min(W/H, H/W)（适用于横屏视频，video=1920x1080）。
        /// </summary>
        private System.Windows.Media.Matrix GetBoothRotationMatrix(double angleDegrees, double containerW, double containerH, double imgW = 0, double imgH = 0)
        {
            // 画面视觉中心：考虑 RenderTransform 的缩放和平移
            double cx = (containerW / 2.0) * _boothPreviewScale + _boothPreviewTranslateX;
            double cy = (containerH / 2.0) * _boothPreviewScale + _boothPreviewTranslateY;
            double angle = angleDegrees % 360.0;
            if (angle < 0) angle += 360.0;
            bool rotated = Math.Abs(angle - 90.0) < 0.01 || Math.Abs(angle - 270.0) < 0.01;
            double scale = 1.0;
            if (rotated && containerW > 0 && containerH > 0)
            {
                if (imgW > 0 && imgH > 0)
                {
                    // 按图像实际比例算缩放：
                    // 0° 时 Stretch scale = min(W/iw, H/ih)
                    // 90° 时（容器交换 HxW）Stretch scale = min(H/iw, W/ih)
                    // delta scale = s_90 / s_0
                    double s0 = Math.Min(containerW / imgW, containerH / imgH);
                    double s90 = Math.Min(containerH / imgW, containerW / imgH);
                    if (s0 > 0) scale = s90 / s0;
                }
                else
                {
                    // 老公式：适用于横屏视频（image aspect ≈ container aspect）
                    scale = Math.Min(containerW / containerH, containerH / containerW);
                }
            }

            var m = System.Windows.Media.Matrix.Identity;
            m.RotateAt(angle, cx, cy);
            var s = System.Windows.Media.Matrix.Identity;
            s.ScaleAt(scale, scale, cx, cy);
            return m * s;
        }

        /// <summary>
        /// 在旋转前保存当前墨迹为基准（若尚未保存），并记录当前角度。
        /// 必须在修改 Rotation.Angle 之前调用，否则记录的基准角度会是目标角度导致 delta=Identity。
        /// </summary>
        private void EnsureRotationBaseline()
        {
            if (_rotationBaselineStrokes != null) return;
            if (inkCanvas == null || inkCanvas.Strokes.Count == 0) return;
            _rotationBaselineStrokes = inkCanvas.Strokes.Clone();
            // 记录墨迹当前对应的"实时画面视觉角度"：
            // - 实时画面：VideoPresenterFullCanvasRotation.Angle（= cameraRotation*90）
            // - 照片预览：照片内容是实时画面旋转 cameraRotation*90° 后的样子，
            //   Angle 被重置为 0，但墨迹对应实时 cameraRotation*90° 状态，
            //   所以视觉角度 = cameraRotation*90 + Angle（照片预览旋转的增量）
            _rotationBaselineAngle = GetBoothVisualAngle();
        }

        /// <summary>
        /// 获取墨迹当前对应的"实时画面视觉角度"。
        /// 实时画面：= VideoPresenterFullCanvasRotation.Angle。
        /// 照片预览：照片内容是实时画面旋转 cameraRotation*90° 后的样子，
        ///   Angle 从 0 开始（照片预览自身的旋转增量），视觉角度 = cameraRotation*90 + Angle。
        /// </summary>
        /// <summary>
        /// 获取墨迹当前对应的旋转角度。
        /// 照片预览页：照片位图在拍照时已 RotateFlip 旋转到正向，Angle=0 即"正向显示"，
        ///   所以缩放系数只取决于 Angle（LayoutTransform 旋转角）和照片实际比例，与 cameraService 无关。
        /// 实时画面：Angle = cameraService.RotationAngle*90（由旋转按钮同步设置）。
        /// 两种场景都直接返回 VideoPresenterFullCanvasRotation.Angle。
        /// </summary>
        private int GetBoothVisualAngle()
        {
            double angle = VideoPresenterFullCanvasRotation?.Angle ?? 0;
            return (int)(angle % 360.0 + 360.0) % 360;
        }

        /// <summary>
        /// 从基准墨迹重新变换到目标角度，避免 delta 累积导致越来越小。
        /// 基准墨迹在保存时记录对应角度，每次旋转从基准重新算：
        /// delta = Transform(baselineAngle)^(-1) * Transform(targetAngle)
        /// 用户画新墨迹后基准重置（StrokesChanged 触发 ResetRotationBaseline）。
        /// 调用前必须先 EnsureRotationBaseline()（在修改角度前）。
        /// </summary>
        private void RotateBoothStrokesFromBaseline(double targetAngleDegrees)
        {
            if (inkCanvas == null) return;
            if (inkCanvas.Strokes.Count == 0) return;
            try
            {
                double containerW = VideoPresenterSpecialModeContainer?.ActualWidth ?? inkCanvas.ActualWidth;
                double containerH = VideoPresenterSpecialModeContainer?.ActualHeight ?? inkCanvas.ActualHeight;
                if (containerW <= 0 || containerH <= 0) return;

                // 获取当前图像实际尺寸（照片预览页用照片位图尺寸，实时画面用 0 走老公式回退）
                double imgW = 0, imgH = 0;
                bool photoVisible = VideoPresenterFrozenFrameImage != null
                    && VideoPresenterFrozenFrameImage.Visibility == Visibility.Visible;
                if (photoVisible && VideoPresenterFrozenFrameImage.Source is BitmapSource bs)
                {
                    imgW = bs.PixelWidth;
                    imgH = bs.PixelHeight;
                }

                // 从当前角度变换到目标角度：delta = M_current^(-1) * M_target
                // _rotationBaselineAngle 在每次旋转后更新为当前画布墨迹对应的角度
                var currentMatrix = GetBoothRotationMatrix(_rotationBaselineAngle, containerW, containerH, imgW, imgH);
                var targetMatrix = GetBoothRotationMatrix(targetAngleDegrees, containerW, containerH, imgW, imgH);
                if (!currentMatrix.HasInverse) return;
                var currentInv = currentMatrix;
                currentInv.Invert();
                var delta = currentInv * targetMatrix;

                // 诊断日志：照片预览页时记录墨迹变换矩阵
                try
                {
                    if (photoVisible)
                    {
                        LogHelper.WriteLogToFile(
                            $"[BoothDiag] RotateStrokesFromBaseline: baselineAngle={_rotationBaselineAngle}, targetAngle={targetAngleDegrees}, " +
                            $"container={containerW}x{containerH}, imgSize={imgW}x{imgH}, scale={_boothPreviewScale}, translate=({_boothPreviewTranslateX},{_boothPreviewTranslateY}), " +
                            $"currentM22={currentMatrix.M22}, targetM22={targetMatrix.M22}, " +
                            $"delta=[{delta.M11},{delta.M12},{delta.M21},{delta.M22}|{delta.OffsetX},{delta.OffsetY}], " +
                            $"strokesCount={inkCanvas.Strokes.Count}",
                            LogHelper.LogType.Info);
                    }
                }
                catch { }

                _isApplyingRotationToStrokes = true;
                var prevCommitType = _currentCommitType;
                _currentCommitType = CommitReason.CodeInput;
                try
                {
                    // 旋转前墨迹 bbox（容器坐标）
                    System.Windows.Rect beforeBBox = inkCanvas.Strokes.GetBounds();
                    // 旋转前照片视觉中心
                    double cx = (containerW / 2.0) * _boothPreviewScale + _boothPreviewTranslateX;
                    double cy = (containerH / 2.0) * _boothPreviewScale + _boothPreviewTranslateY;

                    // 原地变换：保留 Stroke 对象引用，使 TimeMachine 历史中的 Stroke 引用与画布一致
                    inkCanvas.Strokes.Transform(delta, false);
                    // 同步变换历史中不在画布上的笔画（如形状识别的 ReplacedStroke）
                    timeMachine?.TransformStrokesInHistory(delta, inkCanvas.Strokes);

                    // 更新 StrokeInitialHistory 为旋转后的状态，避免后续用户操作（拖动/缩放墨迹）
                    // 时用旋转前的旧坐标作为初始值，导致撤销恢复到错误位置
                    foreach (var stroke in inkCanvas.Strokes)
                    {
                        StrokeInitialHistory[stroke] = stroke.StylusPoints.Clone();
                    }

                    // 旋转后墨迹 bbox
                    System.Windows.Rect afterBBox = inkCanvas.Strokes.GetBounds();
                    try
                    {
                        LogHelper.WriteLogToFile(
                            $"[BoothDiag] StrokesBBox: before=[{beforeBBox.X:F1},{beforeBBox.Y:F1},{beforeBBox.Width:F1}x{beforeBBox.Height:F1}], " +
                            $"after=[{afterBBox.X:F1},{afterBBox.Y:F1},{afterBBox.Width:F1}x{afterBBox.Height:F1}], " +
                            $"visualCenter=({cx:F1},{cy:F1}), beforeCenter=({beforeBBox.X+beforeBBox.Width/2:F1},{beforeBBox.Y+beforeBBox.Height/2:F1}), " +
                            $"afterCenter=({afterBBox.X+afterBBox.Width/2:F1},{afterBBox.Y+afterBBox.Height/2:F1})",
                            LogHelper.LogType.Info);
                    }
                    catch { }
                }
                finally
                {
                    _isApplyingRotationToStrokes = false;
                    _currentCommitType = prevCommitType;
                }

                // 更新当前角度，供下次旋转计算 delta
                _rotationBaselineAngle = (int)(targetAngleDegrees % 360.0 + 360.0) % 360;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"从基准变换墨迹失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 重置旋转基准（用户在非 0° 画新墨迹后，或切换页面/退出展台时调用）。
        /// 下次旋转会重新保存基准。
        /// </summary>
        private void ResetRotationBaseline()
        {
            _rotationBaselineStrokes = null;
        }

        /// <summary>
        /// 在视频展台预览层上短暂显示一条提示消息（2.5s 后自动隐藏）。
        /// 复用 VideoPresenterSearchingText 元素：临时改写 Text 并显示，计时后恢复"正在查找展台设备..."文本并隐藏。
        /// 用于拍照失败等场景给用户可见反馈。
        /// </summary>
        private void ShowBoothTransientMessage(string message)
        {
            if (VideoPresenterSearchingText == null) return;
            try
            {
                VideoPresenterSearchingText.Text = message;
                VideoPresenterSearchingText.Visibility = Visibility.Visible;
                // 2.5s 后恢复并隐藏
                var timer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(2500)
                };
                timer.Tick += (s, args) =>
                {
                    try
                    {
                        timer.Stop();
                        // 仅当仍显示同一消息时才隐藏，避免覆盖"未检测到摄像头设备"等持续状态
                        if (VideoPresenterSearchingText != null
                            && VideoPresenterSearchingText.Text == message)
                        {
                            VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
                            VideoPresenterSearchingText.Text = "正在查找展台设备...";
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[Booth] 展台临时提示 2.5s 后自动隐藏失败: {ex.Message}", LogHelper.LogType.Info);
                    }
                };
                timer.Start();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] 显示展台临时提示失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 底部"关闭"按钮：彻底退出视频展台模式（退出特殊模式 + 关闭菜单 + 停止预览 + 清空照片/墨迹）。
        /// 白板工具栏进入的展台退出后留在白板，其余入口回到桌面。调用后 _isVideoPresenterSpecialMode = false。
        /// </summary>
        private void BtnExitVideoPresenter_Click(object sender, RoutedEventArgs e)
        {
            // 展台菜单「关闭」= 彻底退出：清空照片与墨迹、释放资源；是否退出白板由入口来源决定
            if (IsVideoBoothActive)
                ExitVideoBoothAndClear();
            else
                CloseVideoPresenterSidebarAndReleaseResources();
        }

        private void CloseVideoPresenterSidebarAndReleaseResources()
        {
            if (BoothPopup != null)
            {
                AnimationsHelper.HidePopupWithSlideAndFade(BoothPopup);
            }

            // 退出展台前 flush 防抖队列里待保存的摄像头属性设置，避免最后一次拖动丢失
            FlushBoothPropsSaveDebounced();

            StopVideoPresenterPreviewAndFrameCache(clearPreviewImage: true);
        }

        private void StopVideoPresenterPreviewAndFrameCache(bool clearPreviewImage)
        {
            if (BtnCapturePhoto != null)
            {
                BtnCapturePhoto.IsEnabled = false;
            }

            // 左上角侧栏预览已移除（VideoPresenterPreviewImage 已从 XAML 删除），
            // 不再需要清理 Image.Source。clearPreviewImage 参数保留用于调用方语义兼容。

            // 插件摄像头：停止插件侧推流并清空画面（非 DirectShow 路径）
            StopBoothProviderCamera();

            try { VideoPresenterFullCanvasImage?.Stop(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            try { _cameraService?.StopPreview(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            lock (_videoPresenterFrameLock)
            {
                _lastFrame?.Dispose();
                _lastFrame = null;
            }
        }

        /// <summary>
        /// 延迟初始化摄像头服务并订阅其帧和错误事件；如果服务已存在则不做任何操作。
        /// </summary>
        private void EnsureCameraService()
        {
            if (_cameraService != null) return;

            _cameraService = CameraServiceFactory.Create();
            _cameraService.FrameReceived += CameraService_FrameReceived;
            _cameraService.ErrorOccurred += CameraService_ErrorOccurred;
            if (_cameraService is DirectShowCameraService directShowCamera)
            {
                directShowCamera.ActivePreviewPropertyWriter = TryWriteBoothCameraPropertyToActivePreview;
            }
            // 恢复上次退出时保存的展台旋转角度（0..3），使预览/拍照方向与应用保持一致
            _cameraService.RotationAngle = NormalizeBoothRotationAngle(Settings?.Canvas?.VideoPresenterRotationAngle ?? 0);
            SyncBoothResolutionToCameraService();

            // 订阅插件摄像头列表变化：插件在展台打开期间注册/注销/增删虚拟摄像头时即时刷新下拉框
            if (!_cameraProviderListChangedHooked)
            {
                try
                {
                    CameraProviderRegistry.Instance.CamerasChanged += CameraProviderRegistry_CamerasChanged;
                    _cameraProviderListChangedHooked = true;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[CameraProvider] 订阅摄像头列表变化失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }
        }

        internal void SyncBoothResolutionToCameraService()
        {
            // 接口已改为通过 SelectedResolutionIndex 切换分辨率，
            // 这里把底层枚举的 native 分辨率同步到 UI ComboBox
            RefreshBoothResolutionComboBox();
        }

        /// <summary>把当前摄像头的所有 (W, H, FPS) 组合填充到分辨率 ComboBox。
        /// 单 ComboBox 显示 "1920×1080@60fps" 格式，替代之前的双 ComboBox 分开选择。</summary>
        private void RefreshBoothResolutionComboBox()
        {
            if (BoothResolutionComboBox == null) return;
            if (_cameraService == null) return;

            try
            {
                _isBoothComboBoxUpdating = true;
                BoothResolutionComboBox.Items.Clear();

                var combos = _cameraService.AllResolutionFpsCombos;
                if (combos == null || combos.Count == 0)
                {
                    // 回退到 UniqueResolutions（某些摄像头可能不区分帧率）
                    var unique = _cameraService.UniqueResolutions;
                    if (unique == null || unique.Count == 0)
                    {
                        BoothResolutionComboBox.Items.Add("加载中…");
                        BoothResolutionComboBox.SelectedIndex = 0;
                        LogHelper.WriteLogToFile(
                            "RefreshBoothResolutionComboBox: AllResolutionFpsCombos 和 UniqueResolutions 均为空，显示占位文本",
                            LogHelper.LogType.Warning);
                        return;
                    }

                    foreach (var r in unique)
                    {
                        BoothResolutionComboBox.Items.Add(r);
                    }
                    int selFallback = _cameraService.SelectedUniqueResolutionIndex;
                    if (selFallback < 0 || selFallback >= unique.Count) selFallback = 0;
                    BoothResolutionComboBox.SelectedIndex = selFallback;

                    var cur = unique[selFallback];
                    _boothResolutionWidth = cur.Width;
                    _boothResolutionHeight = cur.Height;
                    return;
                }

                foreach (var r in combos)
                {
                    BoothResolutionComboBox.Items.Add(r);
                }

                int sel = _cameraService.SelectedComboIndex;
                if (sel < 0 || sel >= combos.Count) sel = 0;
                BoothResolutionComboBox.SelectedIndex = sel;

                var current = combos[sel];
                _boothResolutionWidth = current.Width;
                _boothResolutionHeight = current.Height;

                LogHelper.WriteLogToFile(
                    $"RefreshBoothResolutionComboBox: 填充 {combos.Count} 项 (W,H,FPS) 组合，选中索引 {sel} ({current.Width}×{current.Height}@{current.FrameRate}fps)",
                    LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"RefreshBoothResolutionComboBox 异常: {ex.Message}", LogHelper.LogType.Error);
            }
            finally
            {
                _isBoothComboBoxUpdating = false;
            }
        }

        /// <summary>
        /// 在相机服务发生错误时将错误信息写入错误日志文件。
        /// </summary>
        /// <param name="e">来自相机服务的错误描述，会被写入错误日志。</param>
        private void CameraService_ErrorOccurred(object sender, string e)
        {
            try
            {
                LogHelper.WriteLogToFile($"视频展台摄像头错误: {e}", LogHelper.LogType.Error);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>
        /// 处理来自摄像头的单帧图像，用于更新预览、缓存最新帧并刷新当前页的实时画面显示。
        /// </summary>
        /// <param name="e">来自摄像头服务的帧事件参数；Frame 为 null 时忽略。</param>
        /// <remarks>
        /// 通过 ICameraService.GetCurrentFrameAsBitmap 拉取一份 Bitmap 用于拍照缓存，
        /// 通过 e.Frame 更新预览与实时上屏。
        /// </remarks>
        private void CameraService_FrameReceived(object sender, FrameEventArgs e)
        {
            if (e?.Frame == null) return;

            try
            {
                // 拉取一份 GDI+ Bitmap 副本作为拍照缓存
                var photoCache = _cameraService?.GetCurrentFrameAsBitmap();
                if (photoCache != null)
                {
                    lock (_videoPresenterFrameLock)
                    {
                        _lastFrame?.Dispose();
                        _lastFrame = photoCache;
                    }
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // 左上角侧栏预览已移除（VideoPresenterPreviewImage 已从 XAML 删除），
                    // 不再需要把 e.Frame 同步到侧栏 Image。

                    // 特殊模式：全屏预览由 VideoCaptureElement 自己 D3D 渲染（VMR9 + D3DImage 零拷贝），
                    // 不再走 SetSource 路径（彻底解决 DUCE.Channel.SyncFlush OOM）。
                    // 这里只需要隐藏占位文字、启用拍照按钮
                    if (_isVideoPresenterSpecialMode)
                    {
                        if (VideoPresenterSearchingText != null
                            && VideoPresenterSearchingText.Visibility == Visibility.Visible)
                        {
                            VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
                        }
                    }

                    if (BtnCapturePhoto != null)
                    {
                        BtnCapturePhoto.IsEnabled = true;
                    }

                    // 实时上屏：刷新当前页的画面元素
                    TryUpdateLiveFrameOnCanvas(e.Frame);
                }));
            }
            catch
            {
                // 忽略预览刷新异常
            }
        }

        /// <summary>
        /// VideoCaptureElement.MediaOpened 事件处理器：媒体（摄像头）成功打开时触发。
        /// 此时 D3DImage 即将开始渲染，可以安全隐藏"正在查找展台设备"占位文字。
        /// 比依赖 NewVideoSample 事件更可靠：某些 VMR9 Renderless 配置下 SampleGrabber 可能不连入图，
        /// 但 MediaOpened 一定会触发（除非设备打开失败，那时由 MediaFailed 兜底）。
        /// </summary>
        private void VideoPresenterFullCanvasImage_MediaOpened(object sender, RoutedEventArgs e)
        {
            try
            {
                if (VideoPresenterSearchingText != null
                    && VideoPresenterSearchingText.Visibility == Visibility.Visible)
                {
                    VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
                }
                if (BtnCapturePhoto != null) BtnCapturePhoto.IsEnabled = true;
                // 预览真的起来了：标记成功并清零兜底重试计数
                _boothMediaOpened = true;
                _boothPreviewRestartRetryCount = 0;
                LogHelper.WriteLogToFile(
                    "[VideoPresenter] MediaOpened: 摄像头已打开，"
                    + $"subtype={VideoPresenterFullCanvasImage.ActiveVideoSubType} "
                    + $"decoder={VideoPresenterFullCanvasImage.ActiveDecoderName}",
                    LogHelper.LogType.Info);

                // 首帧就绪后按画面亮度校正水印文字颜色
                ScheduleBoothWatermarkColorRefresh();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] MediaOpened 处理失败（隐藏占位文字/启用拍照按钮）: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 首个真实采集帧到达后，再把当前属性写入正在出图的采集 Filter。
        /// 部分摄像头驱动会在 Start() 时重置 IAMVideoProcAmp / IAMCameraControl，
        /// 因此仅依赖预览启动前的独立探测图会留下驱动自己的偏亮/偏暗默认状态。
        /// </summary>
        private async void VideoPresenterFullCanvasImage_FirstFramePresented(object sender, EventArgs e)
        {
            var service = _cameraService;
            if (!_isVideoPresenterSpecialMode
                || _boothProviderCameraActive
                || service == null
                || sender != VideoPresenterFullCanvasImage)
                return;

            int generation = Interlocked.Increment(ref _boothCameraPropertyRefreshGeneration);
            try
            {
                foreach (var binding in BoothPropBindings)
                {
                    if (generation != Volatile.Read(ref _boothCameraPropertyRefreshGeneration)
                        || !_isVideoPresenterSpecialMode
                        || service != _cameraService)
                        return;
                    if (!service.IsCameraPropertySupported(binding.prop)) continue;
                    await service.ApplyCameraPropertyAsync(binding.prop);
                }
                LogHelper.WriteLogToFile("[Booth] 首帧后已重新应用摄像头属性", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] 首帧后重应用摄像头属性失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 延迟采样展台画面亮度并刷新左上角时间、右上角一言的文字颜色。
        /// VMR9 的 D3D 前缓冲通常晚于 MediaOpened 就绪，因此分两次尝试（首次可能取不到帧）。
        /// </summary>
        private async void ScheduleBoothWatermarkColorRefresh()
        {
            try
            {
                await Task.Delay(400);
                if (!_isVideoPresenterSpecialMode) return;
                UpdateWatermarkForegroundByBackground();

                await Task.Delay(1400);
                if (!_isVideoPresenterSpecialMode) return;
                UpdateWatermarkForegroundByBackground();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"刷新展台水印文字颜色失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// VideoCaptureElement.MediaFailed 事件处理器：摄像头打开失败或运行中出错时触发。
        /// 显示失败提示，便于用户和日志诊断。
        /// </summary>
        private void VideoPresenterFullCanvasImage_MediaFailed(object sender, WPFMediaKit.DirectShow.MediaPlayers.MediaFailedEventArgs e)
        {
            try
            {
                // WPFMediaKit 的 MediaFailedEventArgs 可能包含 Exception 字段（不同版本结构略有差异），
                // 用反射兜底避免编译时绑定到不存在的成员。
                string msg = "未知错误";
                if (e != null)
                {
                    var exProp = e.GetType().GetProperty("Exception");
                    var ex = exProp?.GetValue(e) as Exception;
                    if (ex != null) msg = ex.Message;
                    else msg = e.ToString();
                }
                LogHelper.WriteLogToFile(
                    $"[VideoPresenter] MediaFailed: {msg}",
                    LogHelper.LogType.Error);
                ErrorOccurredRelay?.Invoke(this, $"摄像头打开失败: {msg}");
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] MediaFailed 处理失败（写日志/抛出失败通知）: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// VideoCaptureElement.NewVideoSample 事件处理器：特殊模式下从 DirectShow 拿到 System.Drawing.Bitmap，
        /// 用于驱动侧栏预览、拍照缓存、隐藏占位文字。
        /// 注意：VideoCaptureElement 已通过 D3DImage 自己渲染全屏预览，这里只处理"额外"需求。
        /// </summary>
        private void VideoPresenterFullCanvasImage_NewVideoSample(object sender, VideoSampleArgs e)
        {
            if (!_isVideoPresenterSpecialMode) return;
            if (e?.VideoFrame == null) return;

            try
            {
                // 拍照缓存：克隆一份 Bitmap（VideoSampleArgs.VideoFrame 归 SampleGrabber 所有，事件后会被复用/释放）
                Bitmap photoCache;
                lock (_videoPresenterFrameLock)
                {
                    _lastFrame?.Dispose();
                    try
                    {
                        photoCache = (Bitmap)e.VideoFrame.Clone();
                        // 应用旋转：保证拍照出来的图像已正（VideoCaptureElement 的 LayoutTransform 只影响渲染，不影响帧内容）
                        if (photoCache != null && _cameraService != null)
                        {
                            int rot = _cameraService.RotationAngle;
                            if (rot != 0)
                            {
                                var rotationType = rot switch
                                {
                                    1 => System.Drawing.RotateFlipType.Rotate90FlipNone,
                                    2 => System.Drawing.RotateFlipType.Rotate180FlipNone,
                                    3 => System.Drawing.RotateFlipType.Rotate270FlipNone,
                                    _ => System.Drawing.RotateFlipType.RotateNoneFlipNone
                                };
                                photoCache.RotateFlip(rotationType);
                            }
                        }
                        // 应用镜像：与 LayoutTransform 显示顺序一致（旋转→镜像）
                        if (photoCache != null)
                        {
                            if (_boothMirrorHorizontal)
                                photoCache.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipX);
                            if (_boothMirrorVertical)
                                photoCache.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipY);
                        }
                    }
                    catch { photoCache = null; }
                    _lastFrame = photoCache;
                }

                // 左上角侧栏预览已移除（VideoPresenterPreviewImage 已从 XAML 删除），
                // 不再需要把 Bitmap 转 BitmapSource 同步到侧栏 Image。
                // photoCache 仍然保留为 _lastFrame，供拍照使用。

                // 隐藏占位文字、启用拍照按钮
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (VideoPresenterSearchingText != null
                        && VideoPresenterSearchingText.Visibility == Visibility.Visible)
                    {
                        VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
                    }
                    if (BtnCapturePhoto != null) BtnCapturePhoto.IsEnabled = true;
                }));
            }
            catch
            {
                // 忽略单帧异常
            }
        }

        /// <summary>System.Drawing.Bitmap 转 BitmapSource（Freeze 后可跨线程）。</summary>
        private static BitmapSource BitmapToBitmapSource(Bitmap bmp)
        {
            if (bmp == null) return null;
            IntPtr hBmp = IntPtr.Zero;
            try
            {
                hBmp = bmp.GetHbitmap();
                var bs = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBmp, IntPtr.Zero, System.Windows.Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                bs.Freeze();
                return bs;
            }
            finally
            {
                if (hBmp != IntPtr.Zero) PInvoke.DeleteObject(new HGDIOBJ(hBmp));
            }
        }

        //[System.Runtime.InteropServices.DllImport("gdi32.dll")]
        //private static extern bool DeleteObject(IntPtr hObject);

        /// <summary>
        /// 获取当前白板页索引（确保返回值至少为 1）。
        /// </summary>
        /// <returns>当前白板页索引；如果内部索引小于 1，则返回 1。</returns>
        private int GetCurrentPageIndex()
        {
            return Math.Max(1, CurrentWhiteboardIndex);
        }

        /// <summary>
        /// 在当前白板页面（若已启用）将给定预览图像应用到页面上的实时摄像框元素，并确保该元素已添加到画布且可见。
        /// </summary>
        /// <remarks>
        /// 如果当前页面未启用实时显示，或画布/对应图像元素不可用，则函数不执行任何操作。
        /// </remarks>
        private void TryUpdateLiveFrameOnCanvas(ImageSource preview)
        {
            try
            {
                if (preview == null) return;

                int page = GetCurrentPageIndex();
                if (!_liveEnabledPages.Contains(page)) return;
                if (inkCanvas == null) return;
                if (!_liveFrameImageByPage.TryGetValue(page, out var img) || img == null) return;

                if (!inkCanvas.Children.Contains(img))
                {
                    inkCanvas.Children.Add(img);
                }

                // WinRT 复用 WriteableBitmap：同一页每帧 Source 引用不变时跳过赋值，避免触发 Source 变更通知
                if (!ReferenceEquals(img.Source, preview))
                {
                    img.Source = preview;
                }
                img.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private const double VideoPresenterLiveFrameScreenRatio = 0.75;

        /// <summary>
        /// 获取或创建并缓存用于指定白板页的实时视频帧 Image 元素。
        /// </summary>
        /// <param name="page">白板页索引（页面编号，用于在每页间区分并缓存元素）。</param>
        /// <returns>返回指定页对应的 Image 元素；若已存在则返回已缓存实例，否则创建新的 Image（根据画布大小设置默认宽高、标记为实时帧并初始化变换与交互绑定）并将其缓存后返回。</returns>
        private System.Windows.Controls.Image EnsureLiveFrameElementForPage(int page)
        {
            if (_liveFrameImageByPage.TryGetValue(page, out var existing) && existing != null) return existing;

            double canvasW = inkCanvas?.ActualWidth ?? 0;
            double canvasH = inkCanvas?.ActualHeight ?? 0;
            double w = canvasW > 10 && canvasH > 10
                ? canvasW * VideoPresenterLiveFrameScreenRatio
                : 520;
            double h = canvasW > 10 && canvasH > 10
                ? canvasH * VideoPresenterLiveFrameScreenRatio
                : 390;

            var img = new System.Windows.Controls.Image
            {
                Tag = VideoPresenterLiveFrameTag,
                Stretch = System.Windows.Media.Stretch.Uniform,
                Width = w,
                Height = h,
                Visibility = Visibility.Visible,
                Opacity = 1.0
            };
            try
            {
                InitializeElementTransform(img);
                BindElementEvents(img);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            _liveFrameImageByPage[page] = img;
            return img;
        }

        /// <summary>
        /// 将已保存的布局（或默认布局）应用到指定白板页面上的直播帧 Image 元素，设置其位置和尺寸并确保坐标有效。
        /// </summary>
        /// <param name="page">目标白板页面的索引。</param>
        /// <param name="img">要应用布局的 Image 元素；为 null 时不执行任何操作。</param>
        /// <remarks>
        /// 如果存在为该页面保存的布局则使用其宽度和左/上坐标；否则将 Image 调整为画布尺寸的 75% 并居中。最终位置会限制为不小于 0 的坐标，且对无效计算结果使用合理的默认偏移。
        /// </remarks>
        private void ApplyLiveFrameLayoutForPage(int page, System.Windows.Controls.Image img)
        {
            if (img == null) return;

            if (_liveFrameLayoutByPage.TryGetValue(page, out var layout))
            {
                if (!double.IsNaN(layout.width) && layout.width > 10) img.Width = layout.width;
                InkCanvas.SetLeft(img, Math.Max(0, layout.left));
                InkCanvas.SetTop(img, Math.Max(0, layout.top));
                return;
            }

            // 默认尺寸：画布宽高的 75%；位置居中
            double cw = inkCanvas?.ActualWidth ?? 0;
            double ch = inkCanvas?.ActualHeight ?? 0;
            if (cw > 10 && ch > 10)
            {
                img.Width = cw * VideoPresenterLiveFrameScreenRatio;
                img.Height = ch * VideoPresenterLiveFrameScreenRatio;
            }
            double x = (inkCanvas?.ActualWidth ?? 0) / 2 - img.Width / 2;
            double y = (inkCanvas?.ActualHeight ?? 0) / 2 - img.Height / 2;
            if (double.IsNaN(x) || double.IsInfinity(x)) x = 100;
            if (double.IsNaN(y) || double.IsInfinity(y)) y = 100;
            InkCanvas.SetLeft(img, Math.Max(0, x));
            InkCanvas.SetTop(img, Math.Max(0, y));
        }

        /// <summary>
        /// 刷新视频呈现器侧栏中的摄像头设备列表并在界面上显示可选项。
        /// </summary>
        /// <remarks>
        /// 若未检测到摄像头，会在面板中显示提示文本；若存在设备，则为每个设备创建一个用于选择的单选按钮，选择某项会启动对应的摄像头预览。函数在列表生成后会尝试恢复并启动当前页面在 _cameraIndexByPage 中存储的摄像头索引，仅当没有保存的索引时才会选择并启动第一个可用设备。保存的每页选择优先于默认选择第一个设备。
        /// </remarks>
        private async void RefreshVideoPresenterDeviceList()
        {
            // async void 里未捕获的异常会直接打到 UI Dispatcher（不会沿调用栈传播），
            // 表现为"点一下展台程序就没了"。整体兜一层，异常只记日志不外抛。
            try
            {
                await RefreshVideoPresenterDeviceListCoreAsync();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"RefreshVideoPresenterDeviceList 异常: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private async System.Threading.Tasks.Task RefreshVideoPresenterDeviceListCoreAsync()
        {
            if (_cameraService == null) return;
            if (CameraDevicesComboBox == null) return;

            _isBoothCameraComboBoxUpdating = true;
            CameraDevicesComboBox.Items.Clear();
            CameraDevicesComboBox.Items.Add("正在检测摄像头…");
            CameraDevicesComboBox.SelectedIndex = 0;
            _isBoothCameraComboBoxUpdating = false;

            try
            {
                await _cameraService.RefreshCameraListAsync();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"RefreshVideoPresenterDeviceList: 刷新摄像头列表失败: {ex.Message}", LogHelper.LogType.Error);
            }

            _isBoothCameraComboBoxUpdating = true;
            CameraDevicesComboBox.Items.Clear();

            if (_cameraService.AvailableCameras == null || _cameraService.AvailableCameras.Count == 0)
            {
                CameraDevicesComboBox.Items.Add("未检测到摄像头设备");
                CameraDevicesComboBox.SelectedIndex = 0;
                _isBoothCameraComboBoxUpdating = false;
                // 没找到摄像头：把占位文字改成"未检测到摄像头设备"并保持显示，
                // 让用户清楚知道为什么预览没起来（而不是一直卡在"正在查找展台设备..."）
                if (VideoPresenterSearchingText != null)
                {
                    VideoPresenterSearchingText.Text = "未检测到摄像头设备";
                    VideoPresenterSearchingText.Visibility = Visibility.Visible;
                }
                return;
            }

            // 检测到摄像头：不在这里隐藏 SearchingText！
            // 之前立即隐藏会导致用户看到"正在查找..."闪一下消失，然后纯黑屏直到 MediaOpened 触发。
            // 现在改为：StartVideoCaptureElementPreviewAsync 会把文字改为"正在启动摄像头..."，
            // 直到 MediaOpened 事件触发（画面真的出来）才隐藏。
            // 只把文字从"正在查找..."改为"已找到，正在启动..."让用户知道进度。
            // 特殊情况：若当前处于展台特殊模式且正在浏览照片页，严禁显示"正在启动摄像头..."
            if (VideoPresenterSearchingText != null)
            {
                if (_isVideoPresenterSpecialMode && _boothCurrentPhotoIndex >= 0)
                {
                    VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    VideoPresenterSearchingText.Text = "正在启动摄像头...";
                    VideoPresenterSearchingText.Visibility = Visibility.Visible;
                }
            }

            for (int i = 0; i < _cameraService.AvailableCameras.Count; i++)
            {
                CameraDevicesComboBox.Items.Add(_cameraService.AvailableCameras[i].Name);
            }

            // 预选摄像头优先级：
            //   1. Settings.Canvas.VideoPresenterLastCameraName（跨会话持久化，用 DsDevice.Name 匹配）
            //   2. _cameraIndexByPage[当前页]（会话级按页保存的索引）
            //   3. 第一个摄像头（默认）
            int currentPage = GetCurrentPageIndex();
            int cameraToSelect = 0;
            string savedName = Settings?.Canvas?.VideoPresenterLastCameraName;
            if (!string.IsNullOrWhiteSpace(savedName))
            {
                for (int i = 0; i < _cameraService.AvailableCameras.Count; i++)
                {
                    if (string.Equals(_cameraService.AvailableCameras[i].Name, savedName, StringComparison.OrdinalIgnoreCase))
                    {
                        cameraToSelect = i;
                        break;
                    }
                }
            }
            if (cameraToSelect == 0
                && _cameraIndexByPage.TryGetValue(currentPage, out int savedIdx)
                && savedIdx >= 0 && savedIdx < _cameraService.AvailableCameras.Count)
            {
                cameraToSelect = savedIdx;
            }

            CameraDevicesComboBox.SelectedIndex = cameraToSelect;
            _isBoothCameraComboBoxUpdating = false;

            // 先独立枚举 native 分辨率（不启动预览、不抢占设备）：
            // 特殊模式下 StartVideoPresenterPreview 会启动 VideoCaptureElement（占用设备），
            // 此时 _cameraService.StartPreviewAsync 未被调用，NativeResolutions 仍为空，
            // 导致分辨率 ComboBox 显示"加载中…"、FindCapabilityIndex 返回 -1、ApplyBoothPreviewTransform 也拿不到尺寸。
            // 用 EnumerateResolutionsAsync（内部 FilterGraphNoThread 不调用 Run）先填充分辨率列表，
            // 再启动 VideoCaptureElement 预览。
            try
            {
                await _cameraService.EnumerateResolutionsAsync(cameraToSelect);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"RefreshVideoPresenterDeviceList: EnumerateResolutionsAsync 失败: {ex.Message}",
                    LogHelper.LogType.Warning);
            }

            // 枚举分辨率后探测亮度支持（FilterGraphNoThread 不抢占设备）并应用保存的亮度
            await ProbeAndApplyBoothBrightnessAsync();

            // 持久化恢复分辨率：从 Settings.Canvas.VideoPresenterLastResolutionKey 读取，
            // 用 "WxH@FPS" 格式匹配 NativeResolutions 中的项，找不到则保持默认（最接近 1920×1080）
            TryRestoreResolutionFromSettings();

            // 若当前处于展台特殊模式且正在浏览照片页（_boothCurrentPhotoIndex >= 0），
            // 则不启动摄像头预览，保持静默，只有切到第 0 页直播页才按需启动
            if (_isVideoPresenterSpecialMode && _boothCurrentPhotoIndex >= 0)
            {
                if (VideoPresenterSearchingText != null)
                {
                    VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
                }
                return;
            }

            // 立即启动预览
            StartVideoPresenterPreview(cameraToSelect);
        }

        /// <summary>
        /// 从 Settings.Canvas.VideoPresenterLastResolutionKey 恢复上次选中的分辨率。
        /// 用 "WxH@FPS" 格式匹配 NativeResolutions，找到则通过 SetSelectedResolutionIndexSilent
        /// 更新 _cameraService.SelectedResolutionIndex（不触发 RestartWithNewResolutionAsync 抢占设备），
        /// 并同步 BoothResolutionComboBox 选中项。
        /// 找不到则保持 EnumerateResolutionsAsync 设置的默认值（最接近 1920×1080）。
        /// </summary>
        private void TryRestoreResolutionFromSettings()
        {
            try
            {
                string key = Settings?.Canvas?.VideoPresenterLastResolutionKey;
                if (string.IsNullOrWhiteSpace(key)) return;
                var resolutions = _cameraService?.NativeResolutions;
                if (resolutions == null || resolutions.Count == 0) return;

                // 解析 "WxH@FPS"
                int parsedW = 0, parsedH = 0, parsedFps = 0;
                int atIdx = key.IndexOf('@');
                string whPart = atIdx > 0 ? key.Substring(0, atIdx) : key;
                string fpsPart = atIdx > 0 && atIdx < key.Length - 1 ? key.Substring(atIdx + 1) : null;
                int xIdx = whPart.IndexOf('x', StringComparison.OrdinalIgnoreCase);
                if (xIdx <= 0 || xIdx >= whPart.Length - 1) return;
                if (!int.TryParse(whPart.Substring(0, xIdx), out parsedW) || parsedW <= 0) return;
                if (!int.TryParse(whPart.Substring(xIdx + 1), out parsedH) || parsedH <= 0) return;
                if (fpsPart != null && !int.TryParse(fpsPart, out parsedFps)) parsedFps = 0;

                // 在 NativeResolutions 中查找匹配项
                int matchedIdx = -1;
                for (int i = 0; i < resolutions.Count; i++)
                {
                    var r = resolutions[i];
                    if (r.Width == parsedW && r.Height == parsedH)
                    {
                        if (parsedFps <= 0 || r.FrameRate == parsedFps)
                        {
                            matchedIdx = i;
                            break;
                        }
                    }
                }
                if (matchedIdx < 0) return;

                // 用 Silent 版本更新索引（不触发 RestartWithNewResolutionAsync 抢占设备），
                // 因为特殊模式下预览由 VideoCaptureElement 接管，_cameraService 不应启动预览
                _cameraService.SetSelectedResolutionIndexSilent(matchedIdx);

                // 同步 BoothResolutionComboBox 选中项（在 _isBoothComboBoxUpdating 保护下，避免触发 SelectionChanged）
                if (BoothResolutionComboBox != null)
                {
                    bool prevUpdating = _isBoothComboBoxUpdating;
                    _isBoothComboBoxUpdating = true;
                    try
                    {
                        // BoothResolutionComboBox 的项是 ResolutionInfo，需要按 W/H/FPS 匹配
                        for (int i = 0; i < BoothResolutionComboBox.Items.Count; i++)
                        {
                            if (BoothResolutionComboBox.Items[i] is ResolutionInfo ri)
                            {
                                if (ri.Width == parsedW && ri.Height == parsedH
                                    && (parsedFps <= 0 || ri.FrameRate == parsedFps))
                                {
                                    BoothResolutionComboBox.SelectedIndex = i;
                                    break;
                                }
                            }
                        }
                    }
                    finally
                    {
                        _isBoothComboBoxUpdating = prevUpdating;
                    }
                }

                LogHelper.WriteLogToFile(
                    $"[VideoPresenter] TryRestoreResolutionFromSettings: 恢复 {key} 成功（matchedIdx={matchedIdx}）",
                    LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"TryRestoreResolutionFromSettings 异常: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private async void CameraDevicesComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isBoothCameraComboBoxUpdating) return;
            if (_cameraService == null) return;
            int idx = CameraDevicesComboBox.SelectedIndex;
            if (idx < 0 || idx >= _cameraService.AvailableCameras.Count) return;

            // 持久化：保存选中的摄像头设备名到 Settings，下次启动时自动恢复
            try
            {
                string camName = _cameraService.AvailableCameras[idx].Name;
                if (Settings?.Canvas != null && Settings.Canvas.VideoPresenterLastCameraName != camName)
                {
                    Settings.Canvas.VideoPresenterLastCameraName = camName;
                    SettingsManager.SaveSettingsToFile();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存摄像头设备名到 Settings 失败: {ex.Message}", LogHelper.LogType.Warning);
            }

            // 切换摄像头时先重新枚举新设备的分辨率（不抢占设备），再启动预览，
            // 确保分辨率 ComboBox 能立刻反映新设备的能力。
            try
            {
                await _cameraService.EnumerateResolutionsAsync(idx);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"CameraDevicesComboBox_SelectionChanged: EnumerateResolutionsAsync 失败: {ex.Message}",
                    LogHelper.LogType.Warning);
            }

            // 新设备亮度支持情况不同，重新探测并应用保存的亮度
            await ProbeAndApplyBoothBrightnessAsync();

            // 切换摄像头后，新设备的 NativeResolutions 不同，旧分辨率 key 不再适用，
            // 尝试用持久化的分辨率 key 在新设备上匹配；匹配不到则用默认（最接近 1920×1080）
            TryRestoreResolutionFromSettings();

            StartVideoPresenterPreview(idx);
        }

        /// <summary>Manipulation 起始事件：配置允许 平移 + 缩放 + 旋转。
        /// 之前只允许 Scale 导致单指拖动无法触发 Translation（dx/dy 始终为 0）。
        /// - 单指拖动：Translation（移动预览图 + 同步墨迹）
        /// - 双指捏合：Scale（缩放预览图 + 同步墨迹）
        /// - 双指旋转：Rotation（暂不处理，丢弃避免误操作）</summary>
        private void VideoPresenterSpecialMode_ManipulationStarting(object sender, ManipulationStartingEventArgs e)
        {
            StopBoothRoamInertia(commitPreview: true);
            ResetBoothRoamMotionTracker();
            CommitBoothInkPreview();
            int manipulatorCount = ResolveBoothGestureFingerCount(e.Manipulators?.Count() ?? 0);
            // 这里只配置"允许哪些手势"，不做单指禁用。
            // 原因：ManipulationStarting 每个手势会话只在第一根手指落下时触发一次，
            // 此时 e.Mode 就被固定下来。若在这里按"单指 + 书写工具"把 Mode 设为 None，
            // 那么"单指起手、随后补第二指"的双指平移/缩放会整场失效。
            // 真正的单指抑制放在每帧都会重新评估触点数的地方
            // （Main_Grid_ManipulationDelta 与 VideoPresenterSpecialMode_ManipulationDelta）。
            // 多指书写开启且非漫游时，双指留给墨迹，不接管预览手势
            if (!IsVideoBoothRoamingActive && manipulatorCount >= 2 && MultiTouchWritingEnabled)
            {
                e.Mode = ManipulationModes.None;
                e.Handled = true;
                return;
            }

            // 双指移动/缩放由手势开关控制；单指拖动预览不受"双指"开关限制
            var modes = ManipulationModes.None;
            if (manipulatorCount < 2 || BoothTwoFingerTranslateEnabled)
                modes |= ManipulationModes.Translate;
            if (BoothTwoFingerZoomEnabled)
                modes |= ManipulationModes.Scale;
            // 展台不支持双指旋转（画面旋转用展台菜单的旋转按钮）
            e.Mode = modes;
            // ManipulationContainer 默认是 e.Source，即 VideoPresenterSpecialModeContainer，
            // 这样 e.ManipulationOrigin 已经是容器坐标，可以直接用于缩放锚点。
            e.Handled = true;
        }

        /// <summary>视频展台特殊模式触摸手势：
        /// - 单指拖动：平移预览图（同步平移 inkCanvas 墨迹）
        /// - 双指捏合：以 2 指线段中心为锚点等比缩放预览图（同步缩放 inkCanvas 墨迹）
        /// 这是 WPF 图片查看器的常见行为（如 Windows 照片查看器、Photoshop），符合用户直觉。
        /// 单指仅在漫游工具下操作预览图；双指手势用于平移/缩放预览图。</summary>
        private void VideoPresenterSpecialMode_ManipulationDelta(object sender, ManipulationDeltaEventArgs e)
        {
            if (!_isVideoPresenterSpecialMode) return;
            if (_isBoothDirectTouchGestureActive)
            {
                e.Handled = true;
                return;
            }

            // 展台双指捏合/拖动接管预览变换：取消 WinRT 墨迹在途湿墨。
            // 多指书写开启（且非漫游）时不取消——双指仍用于写字。
            if (!IsVideoBoothRoamingActive && !MultiTouchWritingEnabled && (e.Manipulators?.Count() ?? 0) >= 2)
                CancelActiveWinRTInk();

            try
            {
                var delta = e.DeltaManipulation;
                double dx = delta.Translation.X;
                double dy = delta.Translation.Y;
                double scaleFactor = delta.Scale.Length > 0
                    ? (delta.Scale.X + delta.Scale.Y) / 2.0
                    : 1.0;
                StabilizeBoothManipulationDelta(ref dx, ref dy, ref scaleFactor);
                int manipulatorCount = ResolveBoothGestureFingerCount(e.Manipulators?.Count() ?? 0);

                // 单指 + 书写/擦除工具：预览不平移/缩放（兜底 ManipulationStarting 的守门）
                if (manipulatorCount < 2 && !AllowBoothSingleFingerPreview()) return;

                // 多指书写开启（且非漫游）：双指留给墨迹，不操作预览
                if (!IsVideoBoothRoamingActive && manipulatorCount >= 2 && MultiTouchWritingEnabled) return;

                // 双指移动/缩放由手势开关控制（单指拖动预览始终可用）
                bool translateEnabled = manipulatorCount < 2 || BoothTwoFingerTranslateEnabled;
                bool zoomEnabled = manipulatorCount >= 2 && BoothTwoFingerZoomEnabled;

                // 锚点：ManipulationOrigin（容器坐标）
                // - 单指时是手指位置
                // - 双指时是 2 指线段中心
                System.Windows.Point origin = e.ManipulationOrigin;
                bool deferInk = EnsureBoothInkPreview();

                // === 1. 处理平移（单指拖动 或 双指平移）===
                if (translateEnabled && (Math.Abs(dx) > 0.001 || Math.Abs(dy) > 0.001))
                {
                    _boothPreviewTranslateX += dx;
                    _boothPreviewTranslateY += dy;
                    ApplyBoothPreviewTransform();

                    if (!deferInk)
                    {
                        // 同步平移 inkCanvas 上的墨迹
                        var translateMatrix = new Matrix();
                        translateMatrix.Translate(dx, dy);
                        try
                        {
                            foreach (var stroke in inkCanvas.Strokes)
                            {
                                stroke.Transform(translateMatrix, false);
                            }
                            // 同步变换历史中不在画布上的笔画（如形状识别的 ReplacedStroke）
                            timeMachine?.TransformStrokesInHistory(translateMatrix, inkCanvas.Strokes);
                            // 墨迹位置已改变，旋转基准过期，重置以便下次旋转重新保存
                            ResetRotationBaseline();
                        }
                        catch (Exception ex)
                        {
                            LogBoothCallbackException("展台触摸拖动平移后同步变换画布墨迹与历史", ex);
                        }
                    }
                }

                // === 2. 处理缩放（仅双指）===
                double appliedScale = 1;
                if (zoomEnabled && Math.Abs(scaleFactor - 1.0) >= 0.001)
                {
                    // 限制缩放范围 0.1 - 10.0
                    double newScale = Math.Max(0.1, Math.Min(10.0, _boothPreviewScale * scaleFactor));

                    // 以 origin 为锚点做缩放，需要同步调整 translate
                    // 数学：translate_new = origin - (origin - translate_old) * (newScale / oldScale)
                    double ratio = newScale / _boothPreviewScale;
                    double newTranslateX = origin.X - (origin.X - _boothPreviewTranslateX) * ratio;
                    double newTranslateY = origin.Y - (origin.Y - _boothPreviewTranslateY) * ratio;

                    _boothPreviewScale = newScale;
                    _boothPreviewTranslateX = newTranslateX;
                    _boothPreviewTranslateY = newTranslateY;
                    ApplyBoothPreviewTransform();
                    appliedScale = ratio;

                    if (!deferInk)
                    {
                        // 同步缩放 inkCanvas 上的墨迹（在像素坐标系下对每条 Stroke 做矩阵变换）
                        ScaleInkCanvasStrokes(origin, ratio);
                    }
                }

                if (deferInk) UpdateBoothInkPreviewFromState();
                if (IsVideoBoothRoamingActive
                    && (Math.Abs(dx) > 0.001 || Math.Abs(dy) > 0.001 || Math.Abs(appliedScale - 1) > 0.0001))
                {
                    RecordBoothRoamMotion(origin,
                        translateEnabled ? dx : 0,
                        translateEnabled ? dy : 0,
                        zoomEnabled ? appliedScale : 1);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"VideoPresenterSpecialMode_ManipulationDelta 异常: {ex.Message}", LogHelper.LogType.Error);
            }
            finally
            {
                e.Handled = true;
            }
        }

        /// <summary>鼠标滚轮缩放：以鼠标位置为锚点等比缩放预览图，同步缩放 inkCanvas 墨迹。
        /// 这是 WPF 图片查看器的常见行为（如 Windows 照片查看器、Photoshop），符合用户直觉。</summary>
        private void VideoPresenterSpecialMode_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!_isVideoPresenterSpecialMode) return;
            ResetBoothDirectTouchContacts();
            CommitBoothInkPreview();

            try
            {
                // 每 120 一个刻度，放大/缩小 1.1 倍
                double scaleFactor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;

                double newScale = Math.Max(0.1, Math.Min(10.0, _boothPreviewScale * scaleFactor));

                // 锚点：鼠标位置（容器坐标）—— 符合"鼠标哪里就放大哪里"的直觉
                System.Windows.Point origin = e.GetPosition(VideoPresenterSpecialModeContainer);

                double ratio = newScale / _boothPreviewScale;
                double newTranslateX = origin.X - (origin.X - _boothPreviewTranslateX) * ratio;
                double newTranslateY = origin.Y - (origin.Y - _boothPreviewTranslateY) * ratio;

                _boothPreviewScale = newScale;
                _boothPreviewTranslateX = newTranslateX;
                _boothPreviewTranslateY = newTranslateY;
                ApplyBoothPreviewTransform();

                ScaleInkCanvasStrokes(origin, ratio);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"VideoPresenterSpecialMode_MouseWheel 异常: {ex.Message}", LogHelper.LogType.Error);
            }
            finally
            {
                e.Handled = true;
            }
        }

        /// <summary>鼠标拖动处理：在特殊模式 + 漫游工具下，鼠标左键拖动移动摄像头预览画面。
        /// 触摸通过 Manipulation 事件处理，但鼠标事件不会提升为 Manipulation，需要单独处理。
        /// 此方法在 inkCanvas_PreviewMouseDown 中调用，设置 e.Handled=true 阻止 InkCanvas 内部框选。</summary>
        private bool VideoPresenterSpecialMode_HandleMouseDown(MouseButtonEventArgs e)
        {
            if (!_isVideoPresenterSpecialMode) return false;
            if (e.ChangedButton != MouseButton.Left) return false;
            if (inkCanvas == null) return false;
            // 漫游模式交给漫游路径处理（会同步移动预览画面与墨迹）
            if (IsBoardRoamingMode) return false;
            // 图形绘制模式下让正常绘制流程处理（不拦截为拖动）
            if (drawingShapeMode != 0) return false;
            // 书写/擦除工具下一律不拖动预览。
            // 注意：不能只看 EditingMode == Ink —— 多指书写、实时笔锋等管线会把 EditingMode 压成 None，
            // 而触摸会被 WPF 提升成鼠标事件；只看 EditingMode 的话，"单指写字"会同时把预览画面拖走。
            if (!AllowBoothSingleFingerPreview()) return false;

            // 漫游工具：阻止 InkCanvas 框选，启动鼠标拖动
            StopBoothRoamInertia(commitPreview: true);
            ResetBoothRoamMotionTracker();
            CommitBoothInkPreview();
            _isBoothMouseDragging = true;
            _boothMouseDragStartOrigin = e.GetPosition(VideoPresenterSpecialModeContainer);
            _boothMouseDragStartTranslateX = _boothPreviewTranslateX;
            _boothMouseDragStartTranslateY = _boothPreviewTranslateY;
            // 初始化上一帧 translate，用于增量计算
            _boothMouseLastTranslateX = _boothPreviewTranslateX;
            _boothMouseLastTranslateY = _boothPreviewTranslateY;

            // 临时切到 None 防止 MouseMove 触发 InkCanvas 内部框选
            if (inkCanvas.EditingMode != InkCanvasEditingMode.None)
            {
                _boothTouchSavedInkEditingMode = inkCanvas.EditingMode;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
            }
            // 捕获鼠标，确保 Move/Up 事件能收到
            inkCanvas.CaptureMouse();
            SetCursorBasedOnEditingMode(inkCanvas);
            e.Handled = true;
            return true;
        }

        /// <summary>鼠标移动处理：每帧计算与上一帧的差值，同步移动预览画面和墨迹（增量方式）。</summary>
        private void VideoPresenterSpecialMode_HandleMouseMove(MouseEventArgs e)
        {
            if (!_isBoothMouseDragging) return;

            try
            {
                var currentPos = e.GetPosition(VideoPresenterSpecialModeContainer);
                double beforeTranslateX = _boothPreviewTranslateX;
                double beforeTranslateY = _boothPreviewTranslateY;
                double newTranslateX = _boothMouseDragStartTranslateX + (currentPos.X - _boothMouseDragStartOrigin.X);
                double newTranslateY = _boothMouseDragStartTranslateY + (currentPos.Y - _boothMouseDragStartOrigin.Y);

                bool deferInk = EnsureBoothInkPreview();
                _boothPreviewTranslateX = newTranslateX;
                _boothPreviewTranslateY = newTranslateY;
                ApplyBoothPreviewTransform();
                double deltaX = _boothPreviewTranslateX - beforeTranslateX;
                double deltaY = _boothPreviewTranslateY - beforeTranslateY;
                _boothMouseLastTranslateX = _boothPreviewTranslateX;
                _boothMouseLastTranslateY = _boothPreviewTranslateY;

                // 同步平移 inkCanvas 上的墨迹（增量方式）
                if (!deferInk && (Math.Abs(deltaX) > 0.001 || Math.Abs(deltaY) > 0.001))
                {
                    var translateMatrix = new Matrix();
                    translateMatrix.Translate(deltaX, deltaY);
                    try
                    {
                        foreach (var stroke in inkCanvas.Strokes)
                        {
                            stroke.Transform(translateMatrix, false);
                        }
                        // 同步变换历史中不在画布上的笔画（如形状识别的 ReplacedStroke）
                        timeMachine?.TransformStrokesInHistory(translateMatrix, inkCanvas.Strokes);
                        // 墨迹位置已改变，旋转基准过期，重置以便下次旋转重新保存
                        ResetRotationBaseline();
                    }
                    catch (Exception ex)
                    {
                        LogBoothCallbackException("展台鼠标拖动平移预览后同步变换画布墨迹与历史", ex);
                    }
                }
                if (deferInk) UpdateBoothInkPreviewFromState();
                if (IsVideoBoothRoamingActive && (Math.Abs(deltaX) > 0.001 || Math.Abs(deltaY) > 0.001))
                    RecordBoothRoamMotion(currentPos, deltaX, deltaY, 1.0);
            }
            catch (Exception ex)
            {
                LogBoothCallbackException("展台鼠标拖动移动（更新预览平移量）", ex);
            }
        }

        /// <summary>
        /// 恢复进入视频展台特殊模式前保存的画布编辑模式。
        /// </summary>
        /// <remarks>
        /// 进入特殊模式时 EditingMode 被临时压成 None（用于抑制 InkCanvas 内部框选），退出时靠这里恢复。
        /// EditingMode 的 setter 会同步跑 <c>inkCanvas_EditingModeChanged</c>，其中包含插件回调
        /// (<c>NotifyPluginPenModeChanged</c>)、光标加载与橡皮擦覆盖层初始化，任一处抛异常都会让赋值整体失败。
        /// 若在此静默吞掉，画布会永久停在 None —— 表现为画不了、输入落到 manipulation 上变成拖动。
        /// 因此：先消费保存值（避免重复恢复同一份状态），失败留 Warning 并尝试一次保底恢复，两次都留痕以便区分
        /// 「插件回调抛异常（重试无意义）」与「瞬时状态导致（重试可救）」。
        /// </remarks>
        private void RestoreBoothInkEditingMode(string source)
        {
            if (inkCanvas == null) return;
            // 展台笔工具已经交给 raw 书写：任何“兜底恢复 Ink”都会重新启动 WPF DynamicRenderer，
            // 与 raw 自绘争用 InkPresenter 导致进程崩溃。保持 None。
            if (RawBoothInkKeepsWpfEditingNone) return;

            InkCanvasEditingMode targetMode;
            if (_boothTouchSavedInkEditingMode.HasValue)
            {
                targetMode = _boothTouchSavedInkEditingMode.Value;
                _boothTouchSavedInkEditingMode = null;
                // 手势开始时第一指可能正在用 WPF 书写，但用户随后已切到漫游/套索等工具。
                // 此时绝不能把陈旧的 Ink 快照恢复回来，否则漫游会重新变成 WPF 书写。
                if (targetMode == InkCanvasEditingMode.Ink && !CanUseWpfInkEditingModeInBooth())
                    return;
            }
            else if (_isVideoPresenterSpecialMode && inkCanvas.EditingMode == InkCanvasEditingMode.None
                     && drawingShapeMode == 0 && !_isBoothMouseDragging && CanUseWpfInkEditingModeInBooth())
            {
                // 兜底：只有当前确实是用 WPF 输入栈的笔工具时，才把异常停留的 None 恢复为 Ink。
                // 漫游/套索/光标/橡皮必须保持各自模式，不能被这里改回书写。
                targetMode = InkCanvasEditingMode.Ink;
            }
            else
            {
                return;
            }

            try
            {
                inkCanvas.EditingMode = targetMode;
                if (targetMode == InkCanvasEditingMode.Select)
                    inkCanvas.IsManipulationEnabled = false;
                return;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Booth] 恢复画布编辑模式失败，尝试保底恢复 (source={source}, saved={targetMode}, current={inkCanvas.EditingMode}): {ex}",
                    LogHelper.LogType.Warning);
            }

            if (!CanUseWpfInkEditingModeInBooth())
            {
                LogHelper.WriteLogToFile(
                    $"[Booth] 当前不是 WPF 笔工具，跳过保底 Ink 恢复 (source={source}, current={inkCanvas.EditingMode})",
                    LogHelper.LogType.Info);
                return;
            }

            try
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                LogHelper.WriteLogToFile(
                    $"[Booth] 已保底恢复到批注模式 (source={source})",
                    LogHelper.LogType.Info);
            }
            catch (Exception fallbackEx)
            {
                LogHelper.WriteLogToFile(
                    $"[Booth] 保底恢复同样失败，画布可能停在 {inkCanvas.EditingMode} (source={source}): {fallbackEx}",
                    LogHelper.LogType.Error);
            }
        }

        /// <summary>鼠标松开处理：结束拖动，恢复 EditingMode。</summary>
        private void VideoPresenterSpecialMode_HandleMouseUp(MouseButtonEventArgs e)
        {
            if (!_isBoothMouseDragging) return;

            _isBoothMouseDragging = false;
            bool inertiaStarted = TryStartBoothRoamInertia();
            if (!inertiaStarted)
                CommitBoothInkPreview();
            inkCanvas?.ReleaseMouseCapture();

            // 恢复用户选择的 EditingMode（失败时保证不会把画布留在 None）
            RestoreBoothInkEditingMode("mouse-up");
            SetCursorBasedOnEditingMode(inkCanvas);
            e.Handled = true;
        }

        /// <summary>
        /// 在 inkCanvas 像素坐标系下，以 origin 为锚点对每条 Stroke 应用 ratio 倍缩放。
        /// 注意：因为预览图和 inkCanvas 在同一容器内，origin 直接用容器坐标即可，
        /// inkCanvas 与容器尺寸一致时坐标无需转换。
        /// </summary>
        private void ScaleInkCanvasStrokes(System.Windows.Point origin, double ratio)
        {
            if (inkCanvas == null || inkCanvas.Strokes.Count == 0) return;
            try
            {
                // inkCanvas 与 VideoPresenterSpecialModeContainer 在同一尺寸下，直接转换坐标
                var inkOrigin = inkCanvas.PointFromScreen(VideoPresenterSpecialModeContainer.PointToScreen(origin));
                var matrix = new System.Windows.Media.Matrix();
                matrix.ScaleAt(ratio, ratio, inkOrigin.X, inkOrigin.Y);
                inkCanvas.Strokes.Transform(matrix, false);

                // 同步调整每条笔画的粗细尺寸（DrawingAttributes.Width / Height），
                // 确保内容放大时墨迹大小也等比跟随放大，真实贴合画面内容
                if (Math.Abs(ratio - 1.0) >= 0.0001)
                {
                    foreach (var stroke in inkCanvas.Strokes)
                    {
                        var da = stroke.DrawingAttributes;
                        if (da != null)
                        {
                            da.Width = Math.Max(0.5, Math.Min(100.0, da.Width * ratio));
                            da.Height = Math.Max(0.5, Math.Min(100.0, da.Height * ratio));
                        }
                    }
                }

                // 同步变换历史中不在画布上的笔画（如形状识别的 ReplacedStroke）
                timeMachine?.TransformStrokesInHistory(matrix, inkCanvas.Strokes);
                // 墨迹大小已改变，旋转基准过期，重置以便下次旋转重新保存
                ResetRotationBaseline();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScaleInkCanvasStrokes 异常: {ex.Message}");
            }
        }

        /// <summary>
        /// 视频展台下的 raw 双指手势：作用于摄像头预览画面（平移/缩放），并同步变换画布墨迹。
        /// <para>与 <see cref="VideoPresenterSpecialMode_ManipulationDelta"/> 保持同一套数学，
        /// 只是数据源从 WPF Manipulation 换成 raw 触点；展台旋转按约定禁用。</para>
        /// </summary>
        /// <param name="originX">两指中点（inkCanvas 坐标）。</param>
        /// <param name="originY">两指中点（inkCanvas 坐标）。</param>
        /// <param name="deltaX">本帧中点位移。</param>
        /// <param name="deltaY">本帧中点位移。</param>
        /// <param name="scale">本帧两指距离比。</param>
        private void UpdateRawBoothGesture(double originX, double originY,
            double deltaX, double deltaY, double scale)
        {
            if (!_isVideoPresenterSpecialMode) return;

            bool translateEnabled = BoothTwoFingerTranslateEnabled;
            bool zoomEnabled = BoothTwoFingerZoomEnabled;
            if (!translateEnabled && !zoomEnabled) return;

            try
            {
                bool deferInk = EnsureBoothInkPreview();
                if (translateEnabled && (Math.Abs(deltaX) > 0.01 || Math.Abs(deltaY) > 0.01))
                {
                    _boothPreviewTranslateX += deltaX;
                    _boothPreviewTranslateY += deltaY;
                    ApplyBoothPreviewTransform();

                    if (!deferInk)
                    {
                        var translateMatrix = new System.Windows.Media.Matrix();
                        translateMatrix.Translate(deltaX, deltaY);
                        foreach (var stroke in inkCanvas.Strokes)
                            stroke.Transform(translateMatrix, false);
                        timeMachine?.TransformStrokesInHistory(translateMatrix, inkCanvas.Strokes);
                        ResetRotationBaseline();
                    }
                }

                if (zoomEnabled && Math.Abs(scale - 1.0) > 0.0001)
                {
                    double newScale = Math.Max(0.1, Math.Min(10.0, _boothPreviewScale * scale));
                    double ratio = _boothPreviewScale > 0 ? newScale / _boothPreviewScale : 1.0;
                    if (Math.Abs(ratio - 1.0) >= 0.0001)
                    {
                        // 预览变换与墨迹缩放都用容器坐标；raw 给的是 inkCanvas 坐标，先换算一次。
                        System.Windows.Point origin;
                        try
                        {
                            var localInkPoint = MapBoothInkPreviewPointToTransformedLocal(
                                new System.Windows.Point(originX, originY));
                            origin = VideoPresenterSpecialModeContainer.PointFromScreen(
                                inkCanvas.PointToScreen(localInkPoint));
                        }
                        catch
                        {
                            origin = new System.Windows.Point(originX, originY);
                        }

                        _boothPreviewTranslateX = origin.X - (origin.X - _boothPreviewTranslateX) * ratio;
                        _boothPreviewTranslateY = origin.Y - (origin.Y - _boothPreviewTranslateY) * ratio;
                        _boothPreviewScale = newScale;
                        ApplyBoothPreviewTransform();
                        if (!deferInk)
                            ScaleInkCanvasStrokes(origin, ratio);
                    }
                }

                if (deferInk) UpdateBoothInkPreviewFromState();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UpdateRawBoothGesture 异常: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void AttachBoothDirectTouchEvents()
        {
            if (_boothDirectTouchEventsAttached || inkCanvas == null) return;
            inkCanvas.LostTouchCapture += (s, e) =>
            {
                if (_isVideoPresenterSpecialMode
                    && _boothTouchContacts.FindIndex(c => c.Key == e.TouchDevice.Id) >= 0)
                    EndBoothDirectTouchContact(e.TouchDevice.Id);
            };
            _boothDirectTouchEventsAttached = true;
        }

        internal bool BeginBoothDirectTouchContact(int contactId, System.Windows.Point containerPoint)
        {
            if (!_isVideoPresenterSpecialMode || drawingShapeMode != 0) return false;
            if (!double.IsFinite(containerPoint.X) || !double.IsFinite(containerPoint.Y)) return false;

            bool roaming = IsVideoBoothRoamingActive;
            bool allowTwoFinger = roaming || (!MultiTouchWritingEnabled && (BoothTwoFingerTranslateEnabled || BoothTwoFingerZoomEnabled));
            if (!roaming && !allowTwoFinger) return false;

            StopBoothRoamInertia(commitPreview: true);
            bool wasEmpty = _boothTouchContacts.Count == 0;
            if (wasEmpty)
            {
                DirectBoothGestureStabilizer.Reset();
                ResetBoothRoamMotionTracker();
                _boothDirectGestureHasMoved = false;
            }
            AttachBoothDirectTouchEvents();
            if (_boothTouchContacts.FindIndex(c => c.Key == contactId) < 0)
                _boothTouchContacts.Add(new KeyValuePair<int, System.Windows.Point>(contactId, containerPoint));

            if (roaming)
            {
                _isBoothDirectTouchGestureActive = true;
                if (!_boothDirectGestureHasMoved)
                    AnchorDirectBoothGestureStabilizer();
                return true;
            }

            // 非漫游展台：第一指不拦截（保留书写/套索）；第二指落下立即接管预览平移/缩放，
            // 且单指抬起再按回时 _isBoothDirectTouchGestureActive 保持为 true，直接续缩。
            if (_boothTouchContacts.Count >= 2 && !_isBoothDirectTouchGestureActive)
            {
                _isBoothDirectTouchGestureActive = true;
                _boothDirectGestureHasMoved = false;
                DirectBoothGestureStabilizer.Reset();
                AnchorDirectBoothGestureStabilizer();
                CancelActiveWinRTInk();
                AbortAllActiveTouchInputs();
                if (inkCanvas != null
                    && inkCanvas.EditingMode != InkCanvasEditingMode.None
                    && !_boothTouchSavedInkEditingMode.HasValue)
                {
                    _boothTouchSavedInkEditingMode = inkCanvas.EditingMode;
                }
                if (inkCanvas != null && inkCanvas.EditingMode != InkCanvasEditingMode.None)
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                return true;
            }

            return _isBoothDirectTouchGestureActive;
        }

        internal bool MoveBoothDirectTouchContact(int contactId, System.Windows.Point containerPoint)
        {
            int index = _boothTouchContacts.FindIndex(c => c.Key == contactId);
            if (index < 0 || !double.IsFinite(containerPoint.X) || !double.IsFinite(containerPoint.Y))
                return false;

            if (!_isVideoPresenterSpecialMode)
            {
                ResetBoothDirectTouchContacts();
                return false;
            }

            if (!_isBoothDirectTouchGestureActive)
            {
                _boothTouchContacts[index] = new KeyValuePair<int, System.Windows.Point>(contactId, containerPoint);
                return false;
            }

            _boothTouchContacts[index] = new KeyValuePair<int, System.Windows.Point>(contactId, containerPoint);
            bool roaming = IsVideoBoothRoamingActive;
            bool translateEnabled = roaming || BoothTwoFingerTranslateEnabled;
            bool zoomEnabled = roaming || BoothTwoFingerZoomEnabled;

            var frame = SampleDirectBoothGesture();
            if (translateEnabled || zoomEnabled)
            {
                ApplyBoothDirectTouchDelta(frame.Origin, frame.DeltaX, frame.DeltaY,
                    frame.Scale, translateEnabled, zoomEnabled);
                if (frame.DeltaX != 0 || frame.DeltaY != 0 || Math.Abs(frame.Scale - 1) > 0.0001)
                    _boothDirectGestureHasMoved = true;
            }

            return true;
        }

        internal void EndBoothDirectTouchContact(int contactId)
        {
            int index = _boothTouchContacts.FindIndex(c => c.Key == contactId);
            if (index >= 0) _boothTouchContacts.RemoveAt(index);

            if (_boothTouchContacts.Count == 0 && _isBoothDirectTouchGestureActive)
            {
                _isBoothDirectTouchGestureActive = false;
                _boothDirectGestureHasMoved = false;
                DirectBoothGestureStabilizer.Reset();
                bool inertiaStarted = TryStartBoothRoamInertia();
                if (!inertiaStarted)
                    CommitBoothInkPreview();
                RestoreBoothInkEditingMode("booth-direct-touch-up");
                if (ViewboxFloatingBar != null) ViewboxFloatingBar.IsHitTestVisible = true;
                if (BlackboardUIGridForInkReplay != null) BlackboardUIGridForInkReplay.IsHitTestVisible = true;
            }
            else if (_isBoothDirectTouchGestureActive
                     && (!_boothDirectGestureHasMoved
                         || _boothTouchContacts.Count == 1 || _boothTouchContacts.Count == 2))
            {
                AnchorDirectBoothGestureStabilizer();
            }
        }

        internal void ResetBoothDirectTouchContacts()
        {
            StopBoothRoamInertia(commitPreview: true);
            bool wasActive = _isBoothDirectTouchGestureActive;
            _boothTouchContacts.Clear();
            _isBoothDirectTouchGestureActive = false;
            _boothDirectGestureHasMoved = false;
            DirectBoothGestureStabilizer.Reset();
            ResetBoothRoamMotionTracker();
            if (wasActive)
            {
                CommitBoothInkPreview();
                RestoreBoothInkEditingMode("booth-direct-touch-reset");
            }
        }

        private void ApplyBoothDirectTouchDelta(
            System.Windows.Point origin,
            double dx,
            double dy,
            double scaleFactor,
            bool translateEnabled,
            bool zoomEnabled)
        {
            bool deferInk = EnsureBoothInkPreview();
            double appliedScale = 1;
            if (translateEnabled && (Math.Abs(dx) > 0.001 || Math.Abs(dy) > 0.001))
            {
                _boothPreviewTranslateX += dx;
                _boothPreviewTranslateY += dy;
                ApplyBoothPreviewTransform();

                if (!deferInk && inkCanvas != null)
                {
                    var translateMatrix = new Matrix();
                    translateMatrix.Translate(dx, dy);
                    try
                    {
                        foreach (var stroke in inkCanvas.Strokes)
                            stroke.Transform(translateMatrix, false);
                        timeMachine?.TransformStrokesInHistory(translateMatrix, inkCanvas.Strokes);
                        ResetRotationBaseline();
                    }
                    catch (Exception ex)
                    {
                        LogBoothCallbackException("展台直接触控平移同步墨迹", ex);
                    }
                }
            }

            if (zoomEnabled && double.IsFinite(scaleFactor) && Math.Abs(scaleFactor - 1.0) >= 0.0005)
            {
                double newScale = Math.Max(0.1, Math.Min(10.0, _boothPreviewScale * scaleFactor));
                double ratio = _boothPreviewScale > 0 ? newScale / _boothPreviewScale : 1.0;
                if (Math.Abs(ratio - 1.0) >= 0.0001)
                {
                    _boothPreviewTranslateX = origin.X - (origin.X - _boothPreviewTranslateX) * ratio;
                    _boothPreviewTranslateY = origin.Y - (origin.Y - _boothPreviewTranslateY) * ratio;
                    _boothPreviewScale = newScale;
                    ApplyBoothPreviewTransform();
                    appliedScale = ratio;

                    if (!deferInk)
                        ScaleInkCanvasStrokes(origin, ratio);
                }
            }

            if (deferInk) UpdateBoothInkPreviewFromState();
            if (IsVideoBoothRoamingActive
                && (Math.Abs(dx) > 0.001 || Math.Abs(dy) > 0.001 || Math.Abs(appliedScale - 1) > 0.0001))
            {
                RecordBoothRoamMotion(origin,
                    translateEnabled ? dx : 0,
                    translateEnabled ? dy : 0,
                    zoomEnabled ? appliedScale : 1);
            }
        }

        /// <summary>
        /// 为当前白板页开始指定摄像头的预览并保存该页的摄像头选择。
        /// </summary>
        /// <param name="cameraIndex">要启动的摄像头在设备列表中的索引。</param>
        /// <remarks>预览成功时会允许拍照按钮可用，并刷新分辨率 ComboBox。
        /// 特殊模式下用 VideoCaptureElement 直接 D3D 渲染（VMR9 + D3DImage 零拷贝）；
        /// 非特殊模式（如旧版"上屏"）回退到 _cameraService。</remarks>
        private async void StartVideoPresenterPreview(int cameraIndex)
        {
            try
            {
                EnsureCameraService();
                _cameraIndexByPage[GetCurrentPageIndex()] = cameraIndex;
                LogHelper.WriteLogToFile(
                    $"StartVideoPresenterPreview: cameraIndex={cameraIndex}，IsCapturing={_cameraService.IsCapturing}，SpecialMode={_isVideoPresenterSpecialMode}",
                    LogHelper.LogType.Info);

                // 处于展台特殊模式且正在查看照片时，不启动摄像头预览，避免设备抢占和透光
                if (_isVideoPresenterSpecialMode && _boothCurrentPhotoIndex >= 0)
                {
                    return;
                }

                if (_isVideoPresenterSpecialMode)
                {
                    // 特殊模式：DirectShow 摄像头走 VideoCaptureElement（VMR9 + D3DImage 零拷贝）；
                    // 插件摄像头（camera provider）走非 DirectShow 路径（WPF Image + 插件推帧）。
                    bool ok;
                    if (IsProviderCameraIndex(cameraIndex))
                    {
                        ok = await StartProviderCameraPreviewAsync(cameraIndex);
                    }
                    else
                    {
                        ok = await StartVideoCaptureElementPreviewAsync(cameraIndex);
                    }
                    if (ok)
                    {
                        // 不在此处启用拍照按钮 —— Play() 返回 true 不代表 D3DImage 已分配表面，
                        // 此时 CopyBackBuffer 仍可能返回 null。改为在 MediaOpened / 插件首帧事件中启用按钮
                        // （VideoPresenterFullCanvasImage_MediaOpened 与 RenderBoothProviderFrame 已实现）。
                        RefreshBoothResolutionComboBox();
                    }
                    else
                    {
                        LogHelper.WriteLogToFile(
                            $"StartVideoPresenterPreview: 预览启动失败（插件摄像头={IsProviderCameraIndex(cameraIndex)}）",
                            LogHelper.LogType.Warning);
                    }
                }
                else
                {
                    // 非特殊模式：回退到 _cameraService（旧"上屏"路径）
                    if (await _cameraService.StartPreviewAsync(cameraIndex))
                    {
                        if (BtnCapturePhoto != null) BtnCapturePhoto.IsEnabled = true;
                        RefreshBoothResolutionComboBox();
                    }
                    else
                    {
                        LogHelper.WriteLogToFile(
                            "StartVideoPresenterPreview: StartPreview 返回 false",
                            LogHelper.LogType.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"启动视频展台预览失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>当前摄像头索引是否为插件摄像头（camera provider，非 DirectShow）。</summary>
        private bool IsProviderCameraIndex(int cameraIndex)
        {
            var cameras = _cameraService?.AvailableCameras;
            return cameras != null
                && cameraIndex >= 0
                && cameraIndex < cameras.Count
                && cameras[cameraIndex] != null
                && cameras[cameraIndex].IsProviderCamera;
        }

        /// <summary>
        /// 启动插件摄像头（camera provider）预览。非 DirectShow 路径：
        /// 插件通过 <see cref="Ink_Canvas.Plugins.IPluginCameraFrameSink"/> 推 BGR24 帧，
        /// 宿主在 VideoPresenterProviderImage 上渲染（与 VideoCaptureElement 共享变换实例），
        /// 拍照取 CameraProviderRegistry 缓存的最近一帧。
        /// 返回是否成功启动（首帧是否到达由 RenderBoothProviderFrame 处理）。
        /// </summary>
        private async Task<bool> StartProviderCameraPreviewAsync(int cameraIndex)
        {
            try
            {
                if (VideoPresenterProviderImage == null)
                {
                    LogHelper.WriteLogToFile(
                        "[VideoPresenter] StartProviderCameraPreviewAsync: VideoPresenterProviderImage 为 null",
                        LogHelper.LogType.Warning);
                    return false;
                }
                if (!IsProviderCameraIndex(cameraIndex))
                {
                    return false;
                }

                ConfigureBoothCameraPresentation(forceWpf: true);

                var camera = _cameraService.AvailableCameras[cameraIndex];
                var registry = CameraProviderRegistry.Instance;
                var registration = registry.Find(camera.ProviderId, camera.ProviderCameraId);
                if (registration == null)
                {
                    LogHelper.WriteLogToFile(
                        $"[VideoPresenter] StartProviderCameraPreviewAsync: 插件摄像头未注册 {camera.Name}（{camera.MonikerString}）",
                        LogHelper.LogType.Warning);
                    if (VideoPresenterSearchingText != null)
                    {
                        VideoPresenterSearchingText.Text = "插件摄像头不可用";
                        VideoPresenterSearchingText.Visibility = Visibility.Visible;
                    }
                    return false;
                }

                // 1) 停掉 DirectShow 预览（若正在播放），避免两路画面叠加
                Interlocked.Increment(ref _boothCameraPropertyRefreshGeneration);
                VideoPresenterFullCanvasImage?.ResetVideoFrameTracking();
                try { VideoPresenterFullCanvasImage?.Stop(); }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[VideoPresenter] 启动插件摄像头前停止 DirectShow 预览失败: {ex.Message}", LogHelper.LogType.Info);
                }
                try { VideoPresenterFullCanvasImage.VideoCaptureDevice = null; }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[VideoPresenter] 启动插件摄像头前释放 DirectShow 设备失败: {ex.Message}", LogHelper.LogType.Info);
                }
                if (VideoPresenterFullCanvasImage != null)
                {
                    VideoPresenterFullCanvasImage.Visibility = Visibility.Collapsed;
                }

                // 2) 准备插件画面 Image：共享 VideoCaptureElement 的变换实例，保证缩放/旋转/镜像/批注一致
                //    注意：必须先停掉上一路插件推流（StopBoothProviderCamera 会把 Image 复位为 Collapsed），
                //    再让它可见，否则画面会渲染到一个 Collapsed 的 Image 上（用户看不到预览）。
                StopBoothProviderCamera();
                PrepareProviderImageView();
                if (VideoPresenterFullCanvasRotation != null && _cameraService != null)
                {
                    VideoPresenterFullCanvasRotation.Angle = _cameraService.RotationAngle * 90.0;
                }
                ApplyBoothPreviewTransform();

                // 3) 清掉其它路径的拍照缓存：插件摄像头拍照改走最近帧
                lock (_videoPresenterFrameLock)
                {
                    _lastFrame?.Dispose();
                    _lastFrame = null;
                }

                // 4) 目标分辨率：分辨率下拉框当前选中的能力项（也是 EnumerateResolutionsAsync 的默认项）
                int width = 0, height = 0, frameRate = 0;
                int selIdx = _cameraService.SelectedResolutionIndex;
                var resolutions = _cameraService.NativeResolutions;
                if (selIdx >= 0 && selIdx < (resolutions?.Count ?? 0))
                {
                    var resolution = resolutions[selIdx];
                    width = resolution.Width;
                    height = resolution.Height;
                    frameRate = resolution.FrameRate;
                }

                // Stop/切换后，尚未进入插件回调的旧启动请求也必须失效。
                int startGeneration = System.Threading.Interlocked.Increment(ref _boothProviderStartGeneration);

                // 5) 订阅必须在 StartCamera 之前：插件可能在 StartCamera 内部就同步推出第一帧
                registry.FrameSubmitted += CameraProviderRegistry_FrameSubmitted;
                _boothProviderCameraActive = true;
                System.Threading.Interlocked.Exchange(ref _boothProviderFrameRenderPending, 0);

                if (VideoPresenterSearchingText != null)
                {
                    VideoPresenterSearchingText.Text = "正在启动摄像头...";
                    VideoPresenterSearchingText.Visibility = Visibility.Visible;
                }
                if (BtnCapturePhoto != null) BtnCapturePhoto.IsEnabled = false;

                // 插件 StartCamera 可能同步做网络连接，放到后台线程避免卡住 UI
                string startError = null;
                bool started = false;
                await Task.Run(() =>
                {
                    try
                    {
                        started = registry.TryStartCamera(
                            registration, width, height, frameRate, out startError,
                            sessionId =>
                            {
                                if (!_boothProviderCameraActive
                                    || System.Threading.Volatile.Read(ref _boothProviderStartGeneration) != startGeneration)
                                    throw new OperationCanceledException("视频展台预览启动已取消。");

                                System.Threading.Interlocked.Exchange(ref _boothProviderSessionId, sessionId);
                                if (!_boothProviderCameraActive
                                    || System.Threading.Volatile.Read(ref _boothProviderStartGeneration) != startGeneration)
                                {
                                    System.Threading.Interlocked.CompareExchange(ref _boothProviderSessionId, 0L, sessionId);
                                    throw new OperationCanceledException("视频展台预览启动已取消。");
                                }
                            });
                    }
                    catch (Exception ex)
                    {
                        startError = ex.Message;
                    }
                });

                if (!started)
                {
                    StopBoothProviderCamera();
                    LogHelper.WriteLogToFile(
                        $"[VideoPresenter] 插件摄像头启动失败: {camera.Name}，原因={startError}",
                        LogHelper.LogType.Warning);
                    if (VideoPresenterSearchingText != null)
                    {
                        VideoPresenterSearchingText.Text = "插件摄像头启动失败";
                        VideoPresenterSearchingText.Visibility = Visibility.Visible;
                    }
                    ShowBoothTransientMessage("插件摄像头启动失败");
                    return false;
                }

                _cameraIndexByPage[GetCurrentPageIndex()] = cameraIndex;
                LogHelper.WriteLogToFile(
                    $"[VideoPresenter] 插件摄像头预览已启动: {camera.Name}，请求格式={width}×{height}@{frameRate}",
                    LogHelper.LogType.Info);
                return true;
            }
            catch (Exception ex)
            {
                StopBoothProviderCamera();
                LogHelper.WriteLogToFile(
                    $"[VideoPresenter] StartProviderCameraPreviewAsync 异常: {ex.Message}",
                    LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 准备插件摄像头画面 Image：把它与 VideoCaptureElement 的 LayoutTransform/RenderTransform
        /// 指向同一批实例。这样：
        /// <list type="bullet">
        /// <item>镜像：SyncBoothMirrorToggles 改 VideoPresenterFullCanvasMirror；</item>
        /// <item>旋转：VideoPresenterFullCanvasRotation.Angle = RotationAngle * 90；</item>
        /// <item>缩放/平移：ApplyBoothPreviewTransform 改 VideoPresenterFullCanvasScale/Translate；</item>
        /// </list>
        /// 都会同时作用于插件画面，批注缩放/旋转中心与 DirectShow 预览完全一致。
        /// </summary>
        private void PrepareProviderImageView()
        {
            if (VideoPresenterProviderImage == null) return;
            if (VideoPresenterFullCanvasImage != null)
            {
                if (!ReferenceEquals(VideoPresenterProviderImage.LayoutTransform, VideoPresenterFullCanvasImage.LayoutTransform))
                {
                    VideoPresenterProviderImage.LayoutTransform = VideoPresenterFullCanvasImage.LayoutTransform;
                }
                if (!ReferenceEquals(VideoPresenterProviderImage.RenderTransform, VideoPresenterFullCanvasImage.RenderTransform))
                {
                    VideoPresenterProviderImage.RenderTransform = VideoPresenterFullCanvasImage.RenderTransform;
                }
                VideoPresenterProviderImage.RenderTransformOrigin = VideoPresenterFullCanvasImage.RenderTransformOrigin;
            }
            VideoPresenterProviderImage.Visibility = Visibility.Visible;
        }

        /// <summary>停止插件摄像头预览并清理 UI/订阅（幂等）。</summary>
        private bool IsBoothProviderSessionActive()
        {
            return _boothProviderCameraActive
                && CameraProviderRegistry.Instance.IsSessionActive(
                    System.Threading.Interlocked.Read(ref _boothProviderSessionId));
        }

        private void StopBoothProviderCamera()
        {
            System.Threading.Interlocked.Increment(ref _boothProviderStartGeneration);
            bool wasActive = _boothProviderCameraActive;
            _boothProviderCameraActive = false;
            long sessionId = System.Threading.Interlocked.Exchange(ref _boothProviderSessionId, 0L);
            System.Threading.Interlocked.Exchange(ref _boothProviderFrameRenderPending, 0);

            try
            {
                CameraProviderRegistry.Instance.FrameSubmitted -= CameraProviderRegistry_FrameSubmitted;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[CameraProvider] 取消插件帧订阅失败: {ex.Message}", LogHelper.LogType.Info);
            }

            if (wasActive)
            {
                try
                {
                    CameraProviderRegistry.Instance.StopActiveCamera(sessionId);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[CameraProvider] 停止插件摄像头失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }

            _boothProviderWriteableBitmap = null;
            UpdateBoothCameraPresentationLiveVisibility();
            try
            {
                if (VideoPresenterProviderImage != null)
                {
                    VideoPresenterProviderImage.Source = null;
                    VideoPresenterProviderImage.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[CameraProvider] 清理插件摄像头画面失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 插件推帧线程回调：合并高频帧通知，只在 UI 线程渲染最近一帧。
        /// 插件推帧频率可能高于渲染帧率，这里用 _boothProviderFrameRenderPending 去重。
        /// </summary>
        private void CameraProviderRegistry_FrameSubmitted(object sender, EventArgs e)
        {
            if (!IsBoothProviderSessionActive()) return;
            if (System.Threading.Interlocked.Exchange(ref _boothProviderFrameRenderPending, 1) != 0) return;
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    System.Threading.Interlocked.Exchange(ref _boothProviderFrameRenderPending, 0);
                    RenderBoothProviderFrame();
                }), DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                System.Threading.Interlocked.Exchange(ref _boothProviderFrameRenderPending, 0);
                LogHelper.WriteLogToFile($"[CameraProvider] 排队渲染插件帧失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 在 UI 线程把插件摄像头最近一帧渲染到 VideoPresenterProviderImage。
        /// 首帧到达时隐藏占位文字、启用拍照按钮（与 DirectShow 的 MediaOpened 语义对齐）。
        /// </summary>
        private void RenderBoothProviderFrame()
        {
            if (!IsBoothProviderSessionActive()) return;
            if (VideoPresenterProviderImage == null) return;
            // 照片预览页不渲染直播帧（与 VideoCaptureElement 在照片页被 Collapsed 的行为一致）
            if (_boothCurrentPhotoIndex >= 0) return;

            try
            {
                var registry = CameraProviderRegistry.Instance;
                if (!registry.TryGetLatestFrameInfo(out int width, out int height, out int stride, out _))
                {
                    return;
                }

                if (_boothProviderWriteableBitmap == null
                    || _boothProviderWriteableBitmap.PixelWidth != width
                    || _boothProviderWriteableBitmap.PixelHeight != height)
                {
                    _boothProviderWriteableBitmap = new WriteableBitmap(
                        width, height, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null);
                    VideoPresenterProviderImage.Source = _boothProviderWriteableBitmap;
                }

                if (!registry.RenderLatestFrame(_boothProviderWriteableBitmap))
                {
                    return;
                }

                if (VideoPresenterSearchingText != null
                    && VideoPresenterSearchingText.Visibility == Visibility.Visible)
                {
                    VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
                }
                if (BtnCapturePhoto != null) BtnCapturePhoto.IsEnabled = true;
                if (!_boothMediaOpened)
                {
                    _boothMediaOpened = true;
                    _boothPreviewRestartRetryCount = 0;
                    LogHelper.WriteLogToFile(
                        "[VideoPresenter] 插件摄像头首帧已到达，隐藏占位文字",
                        LogHelper.LogType.Info);
                }
            }
            catch (Exception ex)
            {
                LogBoothCallbackException("渲染插件摄像头帧", ex);
            }
        }

        /// <summary>
        /// 插件摄像头列表变化（注册/注销/增删摄像头）：展台打开期间刷新设备下拉框。
        /// 事件可能在插件线程触发，这里切到 UI 线程执行。
        /// </summary>
        private void CameraProviderRegistry_CamerasChanged(object sender, EventArgs e)
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!_isVideoPresenterSpecialMode) return;
                        LogHelper.WriteLogToFile(
                            "[CameraProvider] 插件摄像头列表变化，刷新展台设备下拉框",
                            LogHelper.LogType.Info);
                        RefreshVideoPresenterDeviceList();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[CameraProvider] 刷新展台设备列表失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }));
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[CameraProvider] 调度设备列表刷新失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 启动 VideoCaptureElement 预览（DirectShow + VMR9 Renderless + D3DImage 自动渲染）。
        /// 返回是否成功启动。所有调用必须在 UI 线程上。
        /// </summary>
        private Task<bool> StartVideoCaptureElementPreviewAsync(int cameraIndex)
        {
            // 兜底：若调用方拿到的是插件摄像头索引（如 1.5s 重启定时器、旋转后恢复预览、
            // 分辨率下拉框切换等），转发到非 DirectShow 路径，避免去 MultimediaUtil 里找不存在的 DsDevice。
            if (IsProviderCameraIndex(cameraIndex))
            {
                return StartProviderCameraPreviewAsync(cameraIndex);
            }

            // 若当前是插件摄像头预览，先停掉插件推流并隐藏插件画面，避免两路画面叠加
            StopBoothProviderCamera();
            ConfigureBoothCameraPresentation();

            // 不要在这里隐藏 SearchingText：
            // Play() 后到 MediaOpened 触发前有 500-1500ms 的 D3DImage 分配/FilterGraph 构建延迟，
            // 这段时间用户看到的是纯深色背景，没有任何提示，会以为卡住了。
            // 改为把提示文字改为"正在启动摄像头..."（设备已找到，只是启动预览），
            // 只在 MediaOpened 事件触发时（画面真的出来）才隐藏提示。
            if (VideoPresenterSearchingText != null)
            {
                VideoPresenterSearchingText.Text = "正在启动摄像头...";
                VideoPresenterSearchingText.Visibility = Visibility.Visible;
            }

            if (VideoPresenterFullCanvasImage == null)
            {
                LogHelper.WriteLogToFile("[VideoPresenter] StartVideoCaptureElementPreviewAsync: VideoPresenterFullCanvasImage 为 null", LogHelper.LogType.Warning);
                return Task.FromResult(false);
            }
            if (cameraIndex < 0 || cameraIndex >= _cameraService.AvailableCameras.Count)
            {
                LogHelper.WriteLogToFile(
                    $"[VideoPresenter] StartVideoCaptureElementPreviewAsync: cameraIndex={cameraIndex} 越界（AvailableCameras.Count={_cameraService.AvailableCameras.Count}）",
                    LogHelper.LogType.Warning);
                return Task.FromResult(false);
            }

            VideoPresenterFullCanvasImage.ResetVideoFrameTracking();
            Interlocked.Increment(ref _boothCameraPropertyRefreshGeneration);

            // 确保 VideoCaptureElement 可见：
            // InsertPhotoToCanvas 拍照后会把 VideoCaptureElement.Visibility 设为 Collapsed（替换为冻结照片）。
            // 如果用户在冻结状态下直接切换摄像头/分辨率，而不先点击侧栏缩略图返回实时画面，
            // VideoCaptureElement 仍是 Collapsed —— 即使 StartVideoCaptureElementPreviewAsync 成功启动预览、
            // MediaOpened 触发，用户也看不到画面（被 Collapsed 隐藏）。
            // 这里在启动预览前强制恢复可见性，并清除冻结状态，确保预览画面能显示。
            if (VideoPresenterFullCanvasImage.Visibility != Visibility.Visible)
            {
                LogHelper.WriteLogToFile(
                    "[VideoPresenter] StartVideoCaptureElementPreviewAsync: VideoCaptureElement 当前不可见，先清除冻结画面并恢复可见性",
                    LogHelper.LogType.Info);
                ClearFrozenFrame();
                VideoPresenterFullCanvasImage.Visibility = Visibility.Visible;
                // 重置缩放/平移为默认状态（照片上的缩放不继承到实时画面）
                _boothPreviewScale = 1.0;
                _boothPreviewTranslateX = 0;
                _boothPreviewTranslateY = 0;
                ApplyBoothPreviewTransform();
            }

            var tcs = new TaskCompletionSource<bool>();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 再次设置提示文字（保证 BeginInvoke 排队期间不会被其他代码改回）
                if (VideoPresenterSearchingText != null)
                {
                    VideoPresenterSearchingText.Text = "正在启动摄像头...";
                    VideoPresenterSearchingText.Visibility = Visibility.Visible;
                }

                try
                {
                    // 用 MonikerString 匹配 MultimediaUtil 中的 DsDevice，避免两套枚举顺序不一致
                    // （_cameraService 用 DsDevice.GetDevicesOfCat，MultimediaUtil 也用同一 API，
                    //  但顺序不能假设一致；通过 MonikerString/DevicePath 精确匹配更稳）
                    var curCamera = _cameraService.AvailableCameras[cameraIndex];
                    var devices = MultimediaUtil.VideoInputDevices;
                    DsDevice device = null;
                    for (int i = 0; i < devices.Length; i++)
                    {
                        if (string.Equals(devices[i].DevicePath, curCamera.MonikerString, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(devices[i].Name, curCamera.Name, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(devices[i].Name, curCamera.MonikerString, StringComparison.OrdinalIgnoreCase))
                        {
                            device = devices[i];
                            break;
                        }
                    }
                    if (device == null && cameraIndex < devices.Length)
                    {
                        // 索引兜底
                        device = devices[cameraIndex];
                    }
                    if (device == null)
                    {
                        LogHelper.WriteLogToFile(
                            $"[VideoPresenter] StartVideoCaptureElementPreviewAsync: 找不到摄像头 {curCamera.Name}（MonikerString={curCamera.MonikerString}），MultimediaUtil 共 {devices.Length} 项",
                            LogHelper.LogType.Warning);
                        tcs.SetResult(false);
                        return;
                    }

                    // 若已在播放同一设备，先停止
                    try { VideoPresenterFullCanvasImage.Stop(); }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[Booth] 重建预览图前停止同设备的实时预览失败: {ex.Message}", LogHelper.LogType.Info);
                    }
                    // 关键：显式将 VideoCaptureDevice 置为 null，强制依赖属性变化回调触发 CleanUp()。
                    // 否则后续 VideoCaptureDevice = device（同一个 DsDevice 引用）会被 WPF 依赖属性系统判定为
                    // "未变化"，OnVideoCaptureDeviceChanged 不触发，WPFMediaKit 不会重建 FilterGraph，
                    // 导致切换分辨率/帧率时 DesiredPixelWidth/Height/FPS 不生效（仍是旧分辨率）。
                    try { VideoPresenterFullCanvasImage.VideoCaptureDevice = null; }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[Booth] 重建预览图前把 VideoCaptureDevice 置空以强制 CleanUp 失败: {ex.Message}", LogHelper.LogType.Info);
                    }
                    // 等待 FilterGraph 完全释放设备占用：
                    // WPFMediaKit 的 Stop() + CleanUp() 是异步的，FilterGraph 释放需要时间。
                    // 立即 BeginInit/EndInit/Play 会导致设备仍被占用，新图构建失败，
                    // MediaOpened 不触发，SearchingText 卡在"正在启动摄像头..."。
                    // 用 DispatcherTimer 异步延迟 250ms，避免阻塞 UI 线程。
                    var stopDelayTimer = new System.Windows.Threading.DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(250)
                    };
                    stopDelayTimer.Tick += (senderDelay, argsDelay) =>
                    {
                        stopDelayTimer.Stop();
                        try
                        {
                            // ISupportInitialize 模式设置设备和参数
                            // 此时 VideoCaptureDevice 已为 null，下面 device 赋值会触发
                            // OnVideoCaptureDeviceChanged（null → device），强制 Setup() 重建 FilterGraph，
                            // 并使用当前 DesiredPixelWidth/Height/FPS 进行新图协商。
                            ((System.ComponentModel.ISupportInitialize)VideoPresenterFullCanvasImage).BeginInit();
                            VideoPresenterFullCanvasImage.VideoCaptureDevice = device;
                            // EnableSampleGrabbing=false：VMR9 Renderless 模式下 SampleGrabber 无法连入图，
                            //  启用反而可能导致图构建失败或 NewVideoSample 不触发。
                            //  拍照路径改用 CaptureCurrentFrame() 从 D3DImage.CopyBackBuffer 直接拿帧。
                            VideoPresenterFullCanvasImage.EnableSampleGrabbing = false;
                            VideoPresenterFullCanvasImage.UseYuv = false;
                            // 对齐 EasiCamera：优先让摄像头输出压缩帧（MJPG/H264），
                            // 再手工插入 LAV Video Decoder 接 VMR9，避免 4K YUY2 的
                            // 高 USB 带宽和系统解码/色彩转换开销。
                            VideoPresenterFullCanvasImage.DisableMjpegAsDefault = false;
                            VideoPresenterFullCanvasImage.EnableLavDecoder = true;
                            VideoPresenterFullCanvasImage.LoadedBehavior = WpfMediaKitMediaState.Manual;

                            // 应用当前选中的 native capability（W,H,FPS 组合）
                            int selIdx = _cameraService?.SelectedResolutionIndex ?? -1;
                            var resolutions = _cameraService?.NativeResolutions;
                            if (selIdx >= 0 && selIdx < (resolutions?.Count ?? 0))
                            {
                                var r = resolutions[selIdx];
                                VideoPresenterFullCanvasImage.DesiredPixelWidth = r.Width;
                                VideoPresenterFullCanvasImage.DesiredPixelHeight = r.Height;
                                VideoPresenterFullCanvasImage.FPS = r.FrameRate > 0 ? r.FrameRate : 30;
                                VideoPresenterFullCanvasImage.PreferH264 =
                                    (long)r.Width * r.Height >= 2560L * 1440L;
                            }
                            else
                            {
                                // 默认 1280×720@30
                                VideoPresenterFullCanvasImage.DesiredPixelWidth = 1280;
                                VideoPresenterFullCanvasImage.DesiredPixelHeight = 720;
                                VideoPresenterFullCanvasImage.FPS = 30;
                                VideoPresenterFullCanvasImage.PreferH264 = false;
                            }

                            // 同步旋转（LayoutTransform）—— 旋转角度跟随 _cameraService.RotationAngle
                            if (VideoPresenterFullCanvasRotation != null && _cameraService != null)
                            {
                                VideoPresenterFullCanvasRotation.Angle = _cameraService.RotationAngle * 90.0;
                            }

                            ((System.ComponentModel.ISupportInitialize)VideoPresenterFullCanvasImage).EndInit();
                            VideoPresenterFullCanvasImage.Play();

                            // 拍照按钮启用策略（双重保险）：
                            // 主路径：MediaOpened 事件在 D3D 表面分配完成时触发，立即启用按钮
                            // 兜底路径：Play() 后 1500ms 检查 —— 防止 MediaOpened 在某些场景不触发
                            // （WPFMediaKit 的 VideoCaptureElement 在 Stop→Play 快速切换、Visibility 变更、
                            //   设备抢占恢复等情况下可能跳过 MediaOpened 事件，导致按钮一直禁用 + SearchingText 卡住）
                            // 延迟时长 1500ms 足以让 D3DImage 完成分配（实测 < 500ms）+ 设备驱动恢复缓冲
                            // 兜底逻辑：
                            //   - 如果 SearchingText 已隐藏（MediaOpened 触发过）→ 只启用按钮
                            //   - 如果 SearchingText 仍可见（MediaOpened 没触发，预览可能卡住）→ 重试一次重启
                            var btnRef = BtnCapturePhoto;
                            if (btnRef != null)
                            {
                                var fallbackTimer = new System.Windows.Threading.DispatcherTimer
                                {
                                    Interval = TimeSpan.FromMilliseconds(1500)
                                };
                                fallbackTimer.Tick += (senderFallback, argsFallback) =>
                                {
                                    try
                                    {
                                        fallbackTimer.Stop();
                                        if (VideoPresenterFullCanvasImage == null
                                            || VideoPresenterFullCanvasImage.Visibility != Visibility.Visible)
                                            return;

                                        // MediaOpened 已触发：SearchingText 已隐藏，只需启用按钮
                                        if (VideoPresenterSearchingText != null
                                            && VideoPresenterSearchingText.Visibility != Visibility.Visible)
                                        {
                                            _boothPreviewRestartRetryCount = 0;
                                            btnRef.IsEnabled = true;
                                            return;
                                        }

                                        // MediaOpened 没触发（SearchingText 仍可见）：有限次重试重启预览
                                        // 首次 Stop→Play 可能因为设备占用/FILTER_GRAPH 状态不稳导致 MediaOpened 丢失。
                                        // 必须限制次数：重试会再次进入本方法并创建新的兜底定时器，
                                        // 若无上限且设备始终打不开（既不 MediaOpened 也不 MediaFailed），
                                        // 就会变成每 1.75s 重建一次 FilterGraph + D3DImage 的无限循环，最终卡死。
                                        if (_boothPreviewRestartRetryCount >= MaxBoothPreviewRestartRetries)
                                        {
                                            LogHelper.WriteLogToFile(
                                                $"[VideoPresenter] 兜底重试已达上限({MaxBoothPreviewRestartRetries})，停止重启预览；设备可能不可用",
                                                LogHelper.LogType.Warning);
                                            if (VideoPresenterSearchingText != null)
                                            {
                                                VideoPresenterSearchingText.Text = "摄像头启动失败，请检查设备后重试";
                                            }
                                            return;
                                        }
                                        _boothPreviewRestartRetryCount++;
                                        LogHelper.WriteLogToFile(
                                            $"[VideoPresenter] 兜底定时器：MediaOpened 1.5s 未触发，重试重启预览（{_boothPreviewRestartRetryCount}/{MaxBoothPreviewRestartRetries}）",
                                            LogHelper.LogType.Warning);
                                        int camIdx = FindCurrentCameraIndex();
                                        if (camIdx >= 0)
                                        {
                                            _ = StartVideoCaptureElementPreviewAsync(camIdx).ConfigureAwait(false);
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        LogHelper.WriteLogToFile($"[Booth] MediaOpened 兜底定时器（1.5s 未触发则重启预览）处理失败: {ex.Message}", LogHelper.LogType.Info);
                                    }
                                };
                                fallbackTimer.Start();
                            }

                            LogHelper.WriteLogToFile(
                                $"[VideoPresenter] StartVideoCaptureElementPreviewAsync 成功: {curCamera.Name}, selIdx={selIdx}, resolutions={resolutions?.Count ?? 0}",
                                LogHelper.LogType.Info);

                            tcs.SetResult(true);
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"StartVideoCaptureElementPreviewAsync 异常: {ex.Message}",
                                LogHelper.LogType.Error);
                            ErrorOccurredRelay?.Invoke(this, $"VideoCaptureElement 启动失败: {ex.Message}");
                            tcs.SetResult(false);
                        }
                    };
                    stopDelayTimer.Start();
                    return; // stopDelayTimer.Tick 内会设置 tcs.SetResult
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"StartVideoCaptureElementPreviewAsync 异常: {ex.Message}",
                        LogHelper.LogType.Error);
                    ErrorOccurredRelay?.Invoke(this, $"VideoCaptureElement 启动失败: {ex.Message}");
                    tcs.SetResult(false);
                }
            }));
            return tcs.Task;
        }

        /// <summary>错误转发事件（供内部使用）。</summary>
        private event EventHandler<string> ErrorOccurredRelay;

        // 「上屏」按钮（BtnToggleVideoPresenterLiveOnCanvas）已移除：
        // 视频展台特殊模式（EnterVideoPresenterSpecialMode）会自动把预览铺满整张白板，
        // 不再需要手动在画布上添加一个小的实时画面 Image 元素。
        // 下列按页绑定字段（_liveFrameImageByPage / _liveEnabledPages / _liveFrameLayoutByPage / _cameraIndexByPage）
        // 及辅助方法（EnsureLiveFrameElementForPage / ApplyLiveFrameLayoutForPage /
        // VideoPresenter_BeforePageLeave / VideoPresenter_OnPageChanged 中的相关分支）保留为空运行：
        // _liveEnabledPages 永远为空集，对应分支自然不会执行，便于将来回滚或迁移。

        private async void StartVideoPresenterPreviewForCurrentPageIfNeeded()
        {
            try
            {
                EnsureCameraService();
                if (_cameraService == null || _cameraService.IsCapturing) return;
                // 特殊模式下预览由 VideoCaptureElement 接管，不应再启动 _cameraService（会抢占摄像头）
                if (_isVideoPresenterSpecialMode) return;

                int page = GetCurrentPageIndex();
                int idx = 0;
                if (_cameraIndexByPage.TryGetValue(page, out int savedIdx))
                {
                    idx = savedIdx;
                }

                if (_cameraService.AvailableCameras == null || _cameraService.AvailableCameras.Count == 0)
                {
                    await _cameraService.RefreshCameraListAsync();
                }

                if (_cameraService.AvailableCameras == null || _cameraService.AvailableCameras.Count == 0)
                {
                    return;
                }

                idx = Math.Max(0, Math.Min(idx, _cameraService.AvailableCameras.Count - 1));
                await _cameraService.StartPreviewAsync(idx);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"启动视频展台预览失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 在离开当前白板页之前保存该页实时视频画面在画布上的位置和宽度（按页索引进行存储）。
        /// </summary>
        /// <remarks>
        /// 若画面元素的 Left 或 Top 为 NaN，则按 0 处理；保存的数据格式为 (left, top, width) 到页面布局映射中供后续恢复使用。
        /// </remarks>
        private void VideoPresenter_BeforePageLeave()
        {
            try
            {
                int page = GetCurrentPageIndex();
                if (!_liveFrameImageByPage.TryGetValue(page, out var img) || img == null) return;

                double left = InkCanvas.GetLeft(img);
                double top = InkCanvas.GetTop(img);
                if (double.IsNaN(left)) left = 0;
                if (double.IsNaN(top)) top = 0;

                _liveFrameLayoutByPage[page] = (left, top, img.Width);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>
        /// 在页面切换后恢复该页的实时画面状态并同步相关设备与 UI 控件状态。
        /// </summary>
        /// <remarks>
        /// 「上屏」按钮已移除（特殊模式自动铺满画布）；这里只保留按页摄像头索引恢复逻辑：
        /// 在展台侧栏可见时，切页后自动切回该页保存的摄像头。
        /// </remarks>
        private void VideoPresenter_OnPageChanged()
        {
            try
            {
                int page = GetCurrentPageIndex();

                // 按页摄像头索引：仅在展台菜单可见时，切页后自动切回该页的摄像头
                if (BoothPopup?.IsOpen == true
                    && _cameraIndexByPage.TryGetValue(page, out int idx))
                {
                    EnsureCameraService();
                    _ = _cameraService?.StartPreviewAsync(idx);
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>
        /// 处理“拍照”按钮的点击：捕获当前视频帧并将照片加入捕获列表，随后刷新捕获照片的显示。
        /// </summary>
        /// <remarks>
        /// - 在拍照前会检查并强制执行最小冷却时间，防止短时间内重复拍照。
        /// - 如果用户已启用照片纠正，会尝试检测纸张轮廓并对照片做透视校正再保存。  
        /// - 照片处理在后台线程完成，最终的列表更新和 UI 刷新在 UI 线程上执行。  
        /// - 发生异常时会记录错误日志，不会向上抛出异常。
        /// </remarks>
        private void BtnCapturePhoto_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if ((DateTime.Now - _lastCaptureTime).TotalMilliseconds < VideoPresenterCaptureCooldownMs) return;
                _lastCaptureTime = DateTime.Now;

                bool correctionEnabled = Settings?.Automation?.IsEnablePhotoCorrection == true;
                int rotationAngle = _cameraService?.RotationAngle ?? 0;
                LogHelper.WriteLogToFile(
                    $"视频展台拍照: 开始 (矫正开关={correctionEnabled}, 旋转角度={rotationAngle * 90}°, 特殊模式={_isVideoPresenterSpecialMode})",
                    LogHelper.LogType.Trace);

                // 两条拍照路径（互为兜底）：
                //   1. _lastFrame：由 NewVideoSample 事件（SampleGrabber）填充 —— 可能不触发
                //   2. CaptureCurrentFrame()：从 D3DImage.CopyBackBuffer 拿 BitmapSource（GPU 内存拷贝）
                // 优先用 _lastFrame（System.Drawing.Bitmap，已应用旋转）；
                // 若为 null（NewVideoSample 未触发），用 CaptureCurrentFrame 直接拿 BitmapSource。
                bool providerSessionActive = IsBoothProviderSessionActive();
                Bitmap frame = null;
                // 插件摄像头：始终走第二条路径（取最近帧），避免复用其它路径留下的 _lastFrame
                // 而漏掉下面的旋转/镜像处理（路径1 假定帧内容已由采样回调旋转好）。
                if (!providerSessionActive)
                {
                    lock (_videoPresenterFrameLock)
                    {
                        if (_lastFrame != null)
                            frame = (Bitmap)_lastFrame.Clone();
                    }
                }

                BitmapSource fallbackBitmapSource = null;
                if (frame == null && _isVideoPresenterSpecialMode)
                {
                    // SampleGrabber 路径未填充 _lastFrame，走第二条路径拿帧：
                    //   - 插件摄像头（camera provider）：直接取宿主缓存的最近一帧（不依赖 D3DImage）
                    //   - DirectShow 摄像头：从 D3DImage.CopyBackBuffer 回读
                    if (providerSessionActive)
                    {
                        fallbackBitmapSource = CameraProviderRegistry.Instance.GetLatestFrameBitmapSource();
                    }
                    else
                    {
                        fallbackBitmapSource = CaptureCurrentBoothLiveFrame();
                    }
                    if (fallbackBitmapSource == null)
                    {
                        LogHelper.WriteLogToFile(
                            "视频展台拍照: _lastFrame 为 null 且第二条路径拿不到帧，无法拍照"
                            + $"（插件摄像头={providerSessionActive}）",
                            LogHelper.LogType.Warning);
                        // 给用户可见反馈（按钮可能被过早点击，或预览未真正就绪）
                        ShowBoothTransientMessage("预览未就绪，请稍后再试");
                        return;
                    }
                    LogHelper.WriteLogToFile(
                        $"视频展台拍照: 走路径2 BitmapSource={fallbackBitmapSource.PixelWidth}x{fallbackBitmapSource.PixelHeight}"
                        + $"（插件摄像头={providerSessionActive}）",
                        LogHelper.LogType.Trace);
                }
                else if (frame == null)
                {
                    return;
                }
                else
                {
                    LogHelper.WriteLogToFile(
                        $"视频展台拍照: 走路径1(_lastFrame) Bitmap={frame.Width}x{frame.Height}",
                        LogHelper.LogType.Trace);
                }

                Bitmap toSave = null;
                bool ownsToSave = false;
                Task.Run(() =>
                {
                    try
                    {
                        // 统一两条路径：都拿到一个 System.Drawing.Bitmap (toSave)，再做矫正，最后转 BitmapSource

                        if (frame != null)
                        {
                            // 路径 1：使用 _lastFrame（System.Drawing.Bitmap，已应用旋转）
                            toSave = frame;
                            ownsToSave = false;
                        }
                        else
                        {
                            // 路径 2：D3DImage → BitmapSource → Bitmap
                            // 应用旋转（D3DImage 是预览状态，未经过 LayoutTransform 旋转）
                            BitmapSource directBitmapSource = fallbackBitmapSource;
                            if (rotationAngle != 0)
                            {
                                directBitmapSource = ApplyRotationToBitmapSource(directBitmapSource, rotationAngle);
                            }
                            // 应用镜像（D3DImage 也未经过 LayoutTransform 镜像）
                            if (directBitmapSource != null && (_boothMirrorHorizontal || _boothMirrorVertical))
                            {
                                directBitmapSource = ApplyMirrorToBitmapSource(directBitmapSource, _boothMirrorHorizontal, _boothMirrorVertical);
                            }
                            if (directBitmapSource == null)
                            {
                                LogHelper.WriteLogToFile("视频展台拍照: 路径2 旋转后 BitmapSource 为 null", LogHelper.LogType.Warning);
                                return;
                            }
                            toSave = BitmapSourceToBitmap(directBitmapSource);
                            if (toSave == null)
                            {
                                LogHelper.WriteLogToFile("视频展台拍照: 路径2 BitmapSource→Bitmap 转换失败", LogHelper.LogType.Warning);
                                return;
                            }
                            ownsToSave = true;
                            LogHelper.WriteLogToFile(
                                $"视频展台拍照: 路径2 转换为 Bitmap={toSave.Width}x{toSave.Height}",
                                LogHelper.LogType.Trace);
                        }

                        // 1. 照片矫正（独立控制）：检测纸张角点 → 透视矫正
                        bool corrected = false;
                        if (correctionEnabled)
                        {
                            if (TryDetectPaperCorners(toSave, out List<OpenCvSharp.Point> corners))
                            {
                                var correctedBitmap = ApplyPerspectiveCorrection(toSave, corners);
                                if (correctedBitmap != null)
                                {
                                    if (ownsToSave) toSave.Dispose();
                                    toSave = correctedBitmap;
                                    ownsToSave = true;
                                    corrected = true;
                                }
                                else
                                {
                                    LogHelper.WriteLogToFile("照片矫正: ApplyPerspectiveCorrection 返回 null，使用原图", LogHelper.LogType.Trace);
                                }
                            }
                            else
                            {
                                LogHelper.WriteLogToFile("照片矫正: TryDetectPaperCorners 未检测到纸张，使用原图", LogHelper.LogType.Trace);
                            }
                        }

                        // 2. 文档扫描增强（独立控制）：去阴影、增白底、彩色/黑白/灰度增强
                        bool scanEnabled = Settings?.Automation?.IsEnableScanMode == true;
                        var scanMode = Settings?.Automation?.ScanColorMode ?? ScanColorMode.EnhancedColor;
                        bool scanned = false;
                        if (scanEnabled)
                        {
                            var scannedBitmap = Helpers.DocumentScanEnhancer.Enhance(toSave, scanMode);
                            if (scannedBitmap != null)
                            {
                                if (ownsToSave) toSave.Dispose();
                                toSave = scannedBitmap;
                                ownsToSave = true;
                                scanned = true;
                                LogHelper.WriteLogToFile($"视频展台拍照: 扫描增强处理完成 (模式={scanMode})", LogHelper.LogType.Trace);
                            }
                        }

                        var bmpImage = ConvertBitmapToBitmapImage(toSave);

                        if (bmpImage == null)
                        {
                            LogHelper.WriteLogToFile("视频展台拍照: Bitmap→BitmapSource 转换失败", LogHelper.LogType.Warning);
                            return;
                        }

                        LogHelper.WriteLogToFile(
                            $"视频展台拍照: 完成 输出 BitmapSource={bmpImage.PixelWidth}x{bmpImage.PixelHeight} (矫正应用={corrected}, 扫描应用={scanned})",
                            LogHelper.LogType.Trace);

                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            var ci = new CapturedImage(bmpImage);
                            // 追加到列表末尾：让照片按拍摄时间顺序排列，
                            // 第一张拍 → 1/1，第二张拍 → 2/2（新照片在最后，符合自然页码递增直觉）
                            _capturedPhotos.Add(ci);

                            while (_capturedPhotos.Count > MaxCapturedPhotos)
                            {
                                _capturedPhotos.RemoveAt(0);
                            }

                            // 视频展台特殊模式：直接把照片插入到白板右下角页码预览（RefreshBoothPageListView），
                            // 不再走已废弃的侧栏照片列表（UpdateCapturedPhotosDisplay / CapturedPhotosStackPanel）
                            if (_isVideoPresenterSpecialMode)
                                InsertPhotoToCanvas(ci);
                        }));
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"视频展台拍照失败: {ex.Message}", LogHelper.LogType.Error);
                    }
                    finally
                    {
                        if (ownsToSave && toSave != null)
                        {
                            try { toSave.Dispose(); } catch { }
                        }
                        if (frame != null)
                        {
                            try { frame.Dispose(); } catch { }
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"视频展台拍照失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        #region 视频展台导入图片到相册

        /// <summary>展台导入支持的图片扩展名（小写）。</summary>
        private static readonly string[] BoothImportImageExtensions =
            { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".gif", ".tif", ".tiff" };

        /// <summary>导入图片解码的最大宽度（像素）：原图更宽时等比下采样，防止超大图片内存暴涨。</summary>
        private const int BoothImportMaxDecodeWidth = 4096;

        /// <summary>
        /// 展台导入图片：弹出文件选择对话框（可多选），把选中的图片导入展台相册。
        /// 导入的照片与拍照的照片完全同权（页码预览、翻页、独立批注、删除）。
        /// 须在 UI 线程调用。
        /// </summary>
        public void VideoBoothImportPhotos()
        {
            try
            {
                if (!_isVideoPresenterSpecialMode) return;

                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "导入图片到展台相册",
                    CheckFileExists = true,
                    Multiselect = true,
                    Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.gif;*.tif;*.tiff|所有文件|*.*"
                };
                if (dialog.ShowDialog(this) != true) return;

                ImportPhotosToBoothAlbum(dialog.FileNames);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"展台导入图片失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 把指定图片文件导入展台相册（与拍照照片同权）。须在 UI 线程调用。
        /// 管线：后台线程逐张解码（失败跳过）→ UI 线程追加到 _capturedPhotos →
        /// 容量裁剪（从头移除最旧）→ 索引保护 → 刷新页码列表并自动展开。
        /// </summary>
        public void ImportPhotosToBoothAlbum(string[] filePaths)
        {
            if (filePaths == null || filePaths.Length == 0) return;
            if (!_isVideoPresenterSpecialMode) return;

            var ordered = filePaths
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                .Where(p => BoothImportImageExtensions.Contains(Path.GetExtension(p)?.ToLowerInvariant()))
                .ToArray();

            if (ordered.Length == 0)
            {
                ShowBoothTransientMessage("没有可导入的图片");
                return;
            }

            LogHelper.WriteLogToFile($"展台导入: 开始 ({ordered.Length} 张)", LogHelper.LogType.Info);

            Task.Run(() =>
            {
                var loaded = new List<BitmapImage>();
                foreach (var path in ordered)
                {
                    try
                    {
                        var bmp = LoadBitmapImageForBoothImport(path);
                        if (bmp != null)
                        {
                            loaded.Add(bmp);
                        }
                        else
                        {
                            LogHelper.WriteLogToFile(
                                $"展台导入: 解码失败(结果为空) {Path.GetFileName(path)}", LogHelper.LogType.Warning);
                        }
                    }
                    catch (Exception ex)
                    {
                        // 单张失败不拖累其余：跳过并记日志
                        LogHelper.WriteLogToFile(
                            $"展台导入: 解码失败 {Path.GetFileName(path)}: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }

                if (loaded.Count == 0)
                {
                    Dispatcher.BeginInvoke(new Action(() => ShowBoothTransientMessage("没有可导入的图片")));
                    return;
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        // 预先计算裁剪数（容量上限，从头移除最旧），用于当前照片索引保护
                        int removed = Math.Max(0, _capturedPhotos.Count + loaded.Count - MaxCapturedPhotos);

                        // 被裁掉的照片包含当前正在看的：先切回直播页再裁剪（与删除照片流程同款防护，
                        // 避免 SaveCurrentBoothStrokesToSlot 把当前墨迹写进已移除的槽位/错误槽位）
                        if (_boothCurrentPhotoIndex >= 0 && _boothCurrentPhotoIndex < removed)
                        {
                            SwitchBoothToLivePage();
                        }

                        foreach (var bmp in loaded)
                        {
                            // filePath 传 null：与拍照照片保持一致（不持有外部文件引用），时间戳取导入时刻
                            _capturedPhotos.Add(new CapturedImage(bmp, null));
                        }

                        while (_capturedPhotos.Count > MaxCapturedPhotos)
                        {
                            _capturedPhotos.RemoveAt(0);
                        }

                        // 当前停留在照片页且列表头部被裁剪：索引同步前移，保证仍指向同一张照片
                        if (_boothCurrentPhotoIndex >= 0 && removed > 0)
                        {
                            _boothCurrentPhotoIndex -= removed;
                        }

                        LogHelper.WriteLogToFile(
                            $"展台导入: 完成 新增={loaded.Count}, 裁剪={removed}, 总数={_capturedPhotos.Count}, 当前页={_boothCurrentPhotoIndex}",
                            LogHelper.LogType.Info);

                        UpdateBoothPageInfoDisplay();
                        RefreshBoothPageListView();
                        // 与拍照一致：自动展开页码面板并滚动到最后一张（面板已展开时该方法直接返回）
                        ShowPageListRightPanel(scrollToLastPhoto: true);
                        ShowBoothTransientMessage($"已导入 {loaded.Count} 张图片");
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"展台导入: UI 刷新失败: {ex.Message}", LogHelper.LogType.Error);
                    }
                }));
            });
        }

        /// <summary>
        /// 为展台导入加载图片文件：OnLoad 一次读完即关闭（不锁源文件）、Freeze 后可跨线程使用、
        /// 忽略 ICC 颜色配置（与拍照管线一致，且加快解码）；原图宽于上限时等比下采样解码。
        /// </summary>
        private static BitmapImage LoadBitmapImageForBoothImport(string path)
        {
            int pixelWidth = 0;
            try
            {
                // 延迟创建只读文件头探测原始尺寸（不整图解码），用于决定是否需要下采样
                using (var probeStream = File.OpenRead(path))
                {
                    var probe = BitmapFrame.Create(
                        probeStream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    pixelWidth = probe.PixelWidth;
                }
            }
            catch
            {
                // 探测失败不阻断导入：按未知尺寸走无下采样解码，由外层 catch 兜底
            }

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            if (pixelWidth > BoothImportMaxDecodeWidth)
            {
                bmp.DecodePixelWidth = BoothImportMaxDecodeWidth;
            }
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        #endregion

        /// <summary>
        /// 对 BitmapSource 应用旋转（0/90/180/270）。
        /// 用于从 D3DImage 直接拍照时（绕过 LayoutTransform，需要手动应用旋转）。
        /// </summary>
        private static BitmapSource ApplyRotationToBitmapSource(BitmapSource src, int rotationAngle)
        {
            if (src == null) return null;
            try
            {
                var rotated = new TransformedBitmap(src, new RotateTransform(rotationAngle * 90.0));
                rotated.Freeze();
                return rotated;
            }
            catch { return src; }
        }

        /// <summary>
        /// 对 BitmapSource 应用镜像（水平/垂直）。
        /// 用于 D3DImage 拍照路径（绕过 LayoutTransform，需手动应用镜像）。
        /// </summary>
        private static BitmapSource ApplyMirrorToBitmapSource(BitmapSource src, bool mirrorHorizontal, bool mirrorVertical)
        {
            if (src == null) return null;
            try
            {
                double scaleX = mirrorHorizontal ? -1 : 1;
                double scaleY = mirrorVertical ? -1 : 1;
                var mirrored = new TransformedBitmap(src, new ScaleTransform(scaleX, scaleY));
                mirrored.Freeze();
                return mirrored;
            }
            catch { return src; }
        }

        /// <summary>
        /// 把 BitmapSource 转 BitmapImage（PNG 编码再解码，可跨线程冻结）。
        /// 用于 D3DImage 拍照路径：CopyBackBuffer 返回 BitmapSource，
        /// 但 CapturedImage 构造函数需要 BitmapImage。
        /// </summary>
        private static BitmapSource ConvertBitmapSourceToBitmapImage(BitmapSource src)
        {
            if (src == null) return null;
            try
            {
                if (src.IsFrozen) return src;
                var wb = new WriteableBitmap(src);
                wb.Freeze();
                return wb;
            }
            catch { return null; }
        }

        /// <summary>
/// 把 WPF BitmapSource 转换为 System.Drawing.Bitmap（直接像素拷贝，无 PNG 编解码）。
        /// 用于 D3DImage 拍照路径需要做照片矫正时：OpenCvSharp 的 BitmapConverter.ToMat 只接受 System.Drawing.Bitmap。
        /// 性能：相比 PNG 编解码省 15-25ms（4K 帧从 ~30ms 降到 ~5ms），实时检测关键路径。
        /// 原理：BitmapSource.CopyPixels 直接拷贝 GPU→CPU 的像素数据，用 Stride 对齐构造 Bitmap。
        /// </summary>
        private static Bitmap BitmapSourceToBitmap(BitmapSource src)
        {
            if (src == null) return null;
            try
            {
                int w = src.PixelWidth;
                int h = src.PixelHeight;
                if (w <= 0 || h <= 0) return null;

                var dstFormat = System.Drawing.Imaging.PixelFormat.Format32bppPArgb;
                var sourceToCopy = src;
                if (src.Format != System.Windows.Media.PixelFormats.Bgra32 &&
                    src.Format != System.Windows.Media.PixelFormats.Pbgra32)
                {
                    var converted = new FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    converted.Freeze();
                    sourceToCopy = converted;
                }

                var bmp = new Bitmap(w, h, dstFormat);
                var data = bmp.LockBits(
                    new System.Drawing.Rectangle(0, 0, w, h),
                    System.Drawing.Imaging.ImageLockMode.WriteOnly,
                    dstFormat);
                try
                {
                    sourceToCopy.CopyPixels(
                        new Int32Rect(0, 0, w, h),
                        data.Scan0,
                        data.Stride * h,
                        data.Stride);
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
                return bmp;
            }
            catch { return null; }
        }

        /// <summary>把任意旋转角度归一化到 0..3（对应 0°/90°/180°/270°）。</summary>
        private static int NormalizeBoothRotationAngle(int angle)
        {
            return ((angle % 4) + 4) % 4;
        }

        /// <summary>把当前展台旋转角度（_cameraService.RotationAngle）持久化到设置文件。</summary>
        private void PersistBoothRotation()
        {
            try
            {
                if (_cameraService == null || Settings?.Canvas == null) return;
                int angle = NormalizeBoothRotationAngle(_cameraService.RotationAngle);
                if (Settings.Canvas.VideoPresenterRotationAngle == angle) return;
                Settings.Canvas.VideoPresenterRotationAngle = angle;
                ScheduleBoothPropsSaveDebounced();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存展台旋转角度失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 旋转按钮入口：把预览 LayoutTransform 与画布墨迹一起转到目标角度，
        /// 走基准重放管线避免持续缩小。冻结照片先回退到实时画面再旋转。
        /// </summary>
        private void HandleBoothRotation(double targetAngleDegrees)
        {
            if (!_isVideoPresenterSpecialMode || VideoPresenterFullCanvasRotation == null)
                return;

            // 冻结照片内容已被 RotateFlip 转正，再用 LayoutTransform 旋转会双重旋转；先回实时画面。
            if (VideoPresenterFrozenFrameImage != null
                && VideoPresenterFrozenFrameImage.Visibility == Visibility.Visible)
            {
                ClearFrozenFrame();
                if (VideoPresenterFullCanvasImage != null)
                {
                    int page = GetCurrentPageIndex();
                    int camIdx = -1;
                    if (_cameraIndexByPage.TryGetValue(page, out int savedIdx)
                        && savedIdx >= 0 && savedIdx < _cameraService.AvailableCameras.Count)
                        camIdx = savedIdx;
                    if (camIdx < 0 && _cameraService.AvailableCameras.Count > 0)
                        camIdx = 0;

                    bool providerCamera = IsProviderCameraIndex(camIdx);
                    VideoPresenterFullCanvasImage.Visibility = providerCamera
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                    if (providerCamera && VideoPresenterProviderImage != null)
                        VideoPresenterProviderImage.Visibility = Visibility.Visible;

                    if (camIdx >= 0)
                    {
                        if (providerCamera)
                            _ = StartProviderCameraPreviewAsync(camIdx);
                        else
                            _ = StartVideoCaptureElementPreviewAsync(camIdx);
                    }
                }
            }

            EnsureRotationBaseline();
            VideoPresenterFullCanvasRotation.Angle = targetAngleDegrees;
            RotateBoothStrokesFromBaseline(targetAngleDegrees);

            if (VideoPresenterFrozenFrameRotation != null)
                VideoPresenterFrozenFrameRotation.Angle = 0;

            lock (_videoPresenterFrameLock)
            {
                _lastFrame?.Dispose();
                _lastFrame = null;
            }
        }

        /// <summary>
        /// 将当前相机预览的显示角度顺时针旋转 90°（在四个方向间切换）。
        /// </summary>
        /// <remarks>
        /// 更新内部 CameraService 的旋转状态以切换到下一个方向；在错误发生时会记录日志但不会抛出异常到调用者。
        /// </remarks>
        /// <param name="sender">触发该事件的控件（通常为旋转按钮）。</param>
        /// <param name="e">事件参数。</param>
        private void BtnRotateImage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 图片预览状态：直接旋转冻结照片，不返回直播
                // （冻结照片内容已通过拍照时 RotateFlip 旋转到正向，这里仅旋转 LayoutTransform 即可）
                // 照片预览页已共享 VideoPresenterFullCanvasRotation，旋转它即可同时旋转照片。
                if (_isVideoPresenterSpecialMode
                    && VideoPresenterFrozenFrameImage != null
                    && VideoPresenterFrozenFrameImage.Visibility == Visibility.Visible
                    && VideoPresenterFullCanvasRotation != null)
                {
                    // 与直播页逻辑完全一致：只设 Rotation.Angle，不重置缩放/平移。
                    // 照片用 FillImage 填满容器，LayoutTransform 旋转后 WPF 自动用交换的 constraint 重算 fit，
                    // 行为与 VideoCaptureElement 一致。
                    double beforeAngle = VideoPresenterFullCanvasRotation.Angle;
                    EnsureRotationBaseline();
                    // 诊断日志：旋转前状态
                    try
                    {
                        double containerW = VideoPresenterSpecialModeContainer?.ActualWidth ?? 0;
                        double containerH = VideoPresenterSpecialModeContainer?.ActualHeight ?? 0;
                        double imgW = 0, imgH = 0;
                        if (VideoPresenterFrozenFrameImage.Source is BitmapSource bs)
                        { imgW = bs.PixelWidth; imgH = bs.PixelHeight; }
                        LogHelper.WriteLogToFile(
                            $"[BoothDiag] BtnRotate BEFORE: beforeAngle={beforeAngle}, " +
                            $"container={containerW}x{containerH}, imgSize={imgW}x{imgH}, " +
                            $"baselineAngle={_rotationBaselineAngle}, baselineStrokes={_rotationBaselineStrokes?.Count ?? 0}, " +
                            $"canvasStrokes={inkCanvas?.Strokes?.Count ?? 0}, " +
                            $"scale={_boothPreviewScale}, translate=({_boothPreviewTranslateX},{_boothPreviewTranslateY})",
                            LogHelper.LogType.Info);
                    }
                    catch { }
                    VideoPresenterFullCanvasRotation.Angle = (VideoPresenterFullCanvasRotation.Angle + 90.0) % 360.0;
                    // 同步更新当前照片对象的旋转角度状态
                    if (_boothCurrentPhotoIndex >= 0 && _boothCurrentPhotoIndex < _capturedPhotos.Count)
                    {
                        var currentPhoto = _capturedPhotos[_boothCurrentPhotoIndex];
                        if (currentPhoto != null)
                        {
                            currentPhoto.RotationAngle = VideoPresenterFullCanvasRotation.Angle;
                        }
                    }
                    // 传视觉角度（cameraRotation*90 + Angle）给墨迹变换，
                    // 因为 GetBoothRotationMatrix 按"实时画面 0° 基准"算缩放，照片预览需用视觉角度
                    RotateBoothStrokesFromBaseline(GetBoothVisualAngle());
                    // 诊断日志：旋转后状态
                    try
                    {
                        LogHelper.WriteLogToFile(
                            $"[BoothDiag] BtnRotate AFTER: afterAngle={VideoPresenterFullCanvasRotation.Angle}, " +
                            $"photo.ActualSize={VideoPresenterFrozenFrameImage.ActualWidth}x{VideoPresenterFrozenFrameImage.ActualHeight}",
                            LogHelper.LogType.Info);
                    }
                    catch { }
                    return;
                }

                EnsureCameraService();
                _cameraService.RotationAngle = (_cameraService.RotationAngle + 1) % 4;
                // 持久化旋转角度，下次启动展台时恢复同一方向
                PersistBoothRotation();

                if (_isVideoPresenterSpecialMode)
                {
                    // 基准重放管线：墨迹与预览一起旋转/缩小，不会每转一次都叠加缩放。
                    HandleBoothRotation(_cameraService.RotationAngle * 90.0);
                    return;
                }

                // 旋转后清空 _lastFrame，下一帧会用新角度重新填充
                // （保证拍照时拿到的就是已旋转的帧）
                lock (_videoPresenterFrameLock)
                {
                    _lastFrame?.Dispose();
                    _lastFrame = null;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"视频展台旋转失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 在启用照片校正的切换按钮被选中时，将该偏好设置为开启并保存到设置文件。
        /// 同时启动实时识别框定时器，在直播画面上叠加 A4 纸检测框。
        /// </summary>
        private void ToggleBtnPhotoCorrection_Checked(object sender, RoutedEventArgs e)
        {
            if (Settings?.Automation == null) return;
            Settings.Automation.IsEnablePhotoCorrection = true;
            SaveSettingsToFile();
            StartPaperDetectTimer();
            // 展台菜单里的开关变化也要同步到展台工具栏的矫正组件（背景高亮）
            UpdateBoothToolbarItemStates();
        }

        /// <summary>
        /// 关闭“相片校正”设置并将变更持久化到设置文件。
        /// 同时停止实时识别框定时器并隐藏覆盖层。
        /// </summary>
        private void ToggleBtnPhotoCorrection_Unchecked(object sender, RoutedEventArgs e)
        {
            if (Settings?.Automation == null) return;
            Settings.Automation.IsEnablePhotoCorrection = false;
            SaveSettingsToFile();
            StopPaperDetectTimer();
            // 同步展台工具栏矫正组件的背景高亮
            UpdateBoothToolbarItemStates();
        }

        private void SyncBoothPhotoCorrectionControl()
        {
            if (ToggleBtnPhotoCorrection == null) return;
            var enabled = Settings?.Automation?.IsEnablePhotoCorrection == true;
            if (ToggleBtnPhotoCorrection.IsChecked != enabled)
                ToggleBtnPhotoCorrection.IsChecked = enabled;
        }

        /// <summary>
        /// 从 Settings 同步加速模式 ComboBox 选中项。
        /// 因 WireUpBoothPopupContentEvents 早于 LoadSettings 执行，需在 BoothPopup 打开时补同步。
        /// SelectionChanged 处理函数内有 early return（Settings == newMode 时不保存），故设置 SelectedIndex 安全。
        /// </summary>
        private void SyncPhotoCorrectionAccelerationComboBox()
        {
            try
            {
                var cb = BoothPopupContent?.PhotoCorrectionAccelerationComboBox;
                if (cb == null) return;
                int accelIdx = (int)(Settings?.Automation?.PhotoCorrectionAcceleration ?? PhotoCorrectionAccelerationMode.Cpu);
                if (accelIdx >= 0 && accelIdx < cb.Items.Count && cb.SelectedIndex != accelIdx)
                    cb.SelectedIndex = accelIdx;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] 同步相片校正加速度下拉框选中项失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        // ====================================================================
        // 摄像头属性控制（手机专业模式）：IAMVideoProcAmp + IAMCameraControl
        // ====================================================================

        /// <summary>每个 BoothCameraProperty 对应的 (prop, 支持时的 tooltip key, 不支持时的 tooltip key)。</summary>
        private static readonly (BoothCameraProperty prop,
            string supportedTooltipKey, string notSupportedTooltipKey)[] BoothPropBindings =
        {
            (BoothCameraProperty.Brightness,   nameof(Ink_Canvas.Properties.BoothStrings.Brightness_Tooltip),   nameof(Ink_Canvas.Properties.BoothStrings.BrightnessNotSupported)),
            (BoothCameraProperty.Contrast,     nameof(Ink_Canvas.Properties.BoothStrings.Brightness_Tooltip),   nameof(Ink_Canvas.Properties.BoothStrings.PropNotSupported)),
            (BoothCameraProperty.Saturation,   nameof(Ink_Canvas.Properties.BoothStrings.Brightness_Tooltip),   nameof(Ink_Canvas.Properties.BoothStrings.PropNotSupported)),
            (BoothCameraProperty.WhiteBalance, nameof(Ink_Canvas.Properties.BoothStrings.WhiteBalance_Tooltip), nameof(Ink_Canvas.Properties.BoothStrings.PropNotSupported)),
            (BoothCameraProperty.Gain,         nameof(Ink_Canvas.Properties.BoothStrings.Gain_Tooltip),         nameof(Ink_Canvas.Properties.BoothStrings.PropNotSupported)),
            (BoothCameraProperty.Focus,        nameof(Ink_Canvas.Properties.BoothStrings.Focus_Tooltip),         nameof(Ink_Canvas.Properties.BoothStrings.PropNotSupported)),
            (BoothCameraProperty.Exposure,     nameof(Ink_Canvas.Properties.BoothStrings.Exposure_Tooltip),     nameof(Ink_Canvas.Properties.BoothStrings.PropNotSupported)),
        };

        /// <summary>取 BoothPopupContent 内指定属性对应的 Slider 控件。</summary>
        private Slider GetBoothPropSlider(BoothCameraProperty prop)
        {
            var content = BoothPopupContent;
            if (content == null) return null;
            switch (prop)
            {
                case BoothCameraProperty.Brightness:   return content.BrightnessSlider;
                case BoothCameraProperty.Contrast:     return content.ContrastSlider;
                case BoothCameraProperty.Saturation:   return content.SaturationSlider;
                case BoothCameraProperty.WhiteBalance: return content.WhiteBalanceSlider;
                case BoothCameraProperty.Gain:         return content.GainSlider;
                case BoothCameraProperty.Focus:        return content.FocusSlider;
                case BoothCameraProperty.Exposure:     return content.ExposureSlider;
            }
            return null;
        }

        /// <summary>取 BoothPopupContent 内指定属性对应的 ValueText 控件。</summary>
        private TextBlock GetBoothPropValueText(BoothCameraProperty prop)
        {
            var content = BoothPopupContent;
            if (content == null) return null;
            switch (prop)
            {
                case BoothCameraProperty.Brightness:   return content.BrightnessValueText;
                case BoothCameraProperty.Contrast:     return content.ContrastValueText;
                case BoothCameraProperty.Saturation:   return content.SaturationValueText;
                case BoothCameraProperty.WhiteBalance: return content.WhiteBalanceValueText;
                case BoothCameraProperty.Gain:         return content.GainValueText;
                case BoothCameraProperty.Focus:        return content.FocusValueText;
                case BoothCameraProperty.Exposure:     return content.ExposureValueText;
            }
            return null;
        }

        /// <summary>取 Settings.Canvas 中指定属性的当前值。</summary>
        private int GetBoothPropFromSettings(BoothCameraProperty prop)
        {
            var canvas = Settings?.Canvas;
            if (canvas == null) return 0;
            switch (prop)
            {
                case BoothCameraProperty.Brightness:   return canvas.VideoPresenterBrightness;
                case BoothCameraProperty.Contrast:     return canvas.VideoPresenterContrast;
                case BoothCameraProperty.Saturation:   return canvas.VideoPresenterSaturation;
                case BoothCameraProperty.WhiteBalance: return canvas.VideoPresenterWhiteBalance;
                case BoothCameraProperty.Gain:         return canvas.VideoPresenterGain;
                case BoothCameraProperty.Focus:        return canvas.VideoPresenterFocus;
                case BoothCameraProperty.Exposure:     return canvas.VideoPresenterExposure;
            }
            return 0;
        }

        /// <summary>写 Settings.Canvas 中指定属性的值。</summary>
        private void SetBoothPropToSettings(BoothCameraProperty prop, int value)
        {
            var canvas = Settings?.Canvas;
            if (canvas == null) return;
            switch (prop)
            {
                case BoothCameraProperty.Brightness:   canvas.VideoPresenterBrightness = value; break;
                case BoothCameraProperty.Contrast:     canvas.VideoPresenterContrast = value; break;
                case BoothCameraProperty.Saturation:   canvas.VideoPresenterSaturation = value; break;
                case BoothCameraProperty.WhiteBalance: canvas.VideoPresenterWhiteBalance = value; break;
                case BoothCameraProperty.Gain:         canvas.VideoPresenterGain = value; break;
                case BoothCameraProperty.Focus:        canvas.VideoPresenterFocus = value; break;
                case BoothCameraProperty.Exposure:     canvas.VideoPresenterExposure = value; break;
            }
        }

        /// <summary>
        /// 从 Settings 同步全部属性滑块值，并按摄像头支持情况启用/禁用滑块。
        /// 在 BoothPopup 打开时调用。
        /// </summary>
        private void SyncBoothBrightnessSlider()
        {
            try
            {
                _isBoothBrightnessSliderUpdating = true;
                try
                {
                    foreach (var b in BoothPropBindings)
                    {
                        var slider = GetBoothPropSlider(b.prop);
                        var valueText = GetBoothPropValueText(b.prop);
                        if (slider == null) continue;
                        int saved = GetBoothPropFromSettings(b.prop);
                        slider.Value = Math.Max(-100, Math.Min(100, saved));
                        if (valueText != null) valueText.Text = ((int)slider.Value).ToString();
                    }
                }
                finally
                {
                    _isBoothBrightnessSliderUpdating = false;
                }

                RefreshBoothPropSlidersEnabled();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] 刷新摄像头属性滑块取值失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>按 _cameraService 支持情况启用/禁用全部属性滑块并刷新 tooltip。</summary>
        private void RefreshBoothPropSlidersEnabled()
        {
            try
            {
                foreach (var b in BoothPropBindings)
                {
                    var slider = GetBoothPropSlider(b.prop);
                    if (slider == null) continue;
                    bool supported = _cameraService?.IsCameraPropertySupported(b.prop) ?? false;
                    slider.IsEnabled = supported;
                    slider.ToolTip = supported
                        ? (object)Ink_Canvas.Properties.BoothStrings.ResourceManager.GetString(b.supportedTooltipKey, Ink_Canvas.Properties.BoothStrings.Culture)
                        : Ink_Canvas.Properties.BoothStrings.ResourceManager.GetString(b.notSupportedTooltipKey, Ink_Canvas.Properties.BoothStrings.Culture);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] 按摄像头支持情况刷新属性滑块启用状态与 tooltip 失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 展台全屏预览由另一条 FilterGraph 出图时，把属性写入转发给正在预览的采集 Filter。
        /// 写入请求来自后台任务，因此先切回 UI 线程再访问 WPFMediaKit 控件。
        /// </summary>
        private bool TryWriteBoothCameraPropertyToActivePreview(
            BoothCameraProperty property,
            CameraHardwareWrite write)
        {
            if (!Dispatcher.CheckAccess())
            {
                try
                {
                    return (bool)Dispatcher.Invoke(
                        new Func<bool>(() => TryWriteBoothCameraPropertyToActivePreview(property, write)));
                }
                catch
                {
                    return false;
                }
            }

            if (!_isVideoPresenterSpecialMode
                || _boothProviderCameraActive
                || VideoPresenterFullCanvasImage?.IsVideoFrameReady != true)
                return false;

            if (write.IsVideoProcAmp)
            {
                return VideoPresenterFullCanvasImage.QueueVideoProcAmp(
                    (VideoProcAmpProperty)write.NativeProperty,
                    write.HardwareValue,
                    write.UseAuto ? VideoProcAmpFlags.Auto : VideoProcAmpFlags.Manual);
            }

            return VideoPresenterFullCanvasImage.QueueCameraControl(
                (CameraControlProperty)write.NativeProperty,
                write.HardwareValue,
                write.UseAuto ? CameraControlFlags.Auto : CameraControlFlags.Manual);
        }

        /// <summary>
        /// 探测当前摄像头支持的属性，把保存的属性值应用到硬件，并刷新滑块启用状态。
        /// 在摄像头枚举/切换后调用。FilterGraphNoThread 不抢占设备，可与 VideoCaptureElement 流式预览共存。
        /// </summary>
        private async Task ProbeAndApplyBoothBrightnessAsync()
        {
            if (_cameraService == null) return;
            try
            {
                Interlocked.Increment(ref _boothCameraPropertyRefreshGeneration);
                VideoPresenterFullCanvasImage?.ResetVideoFrameTracking();

                // 先探测新设备的能力与范围，再把保存值写进去。反过来做会在切换摄像头时
                // 先把新设置打到旧设备的属性图上，随后 Probe 又释放旧图，形成无意义的竞争。
                await _cameraService.ProbeCameraPropertiesAsync();

                foreach (var b in BoothPropBindings)
                {
                    int saved = GetBoothPropFromSettings(b.prop);
                    _cameraService.SetCameraPropertyValue(b.prop, saved);
                }

                // 探测后统一落一次当前值，确保驱动范围变化后仍使用当前设置。
                foreach (var b in BoothPropBindings)
                {
                    if (_cameraService.IsCameraPropertySupported(b.prop))
                    {
                        await _cameraService.ApplyCameraPropertyAsync(b.prop);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ProbeAndApplyBoothCameraProperties 异常: {ex.Message}", LogHelper.LogType.Warning);
            }

            // 回到 UI 线程刷新滑块启用状态与 tooltip
            _ = Dispatcher.BeginInvoke(new Action(RefreshBoothPropSlidersEnabled));
        }

        /// <summary>
        /// 亮度滑块值变化（保留旧名兼容）：更新数值文本，保存到设置，写入摄像头硬件。
        /// </summary>
        private void BoothBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isBoothBrightnessSliderUpdating) return;
            var valueText = BoothPopupContent?.BrightnessValueText;
            int value = (int)Math.Round(e.NewValue);
            if (valueText != null) valueText.Text = value.ToString();

            if (_cameraService != null && _cameraService.IsCameraPropertySupported(BoothCameraProperty.Brightness))
            {
                _cameraService.SetCameraPropertyValue(BoothCameraProperty.Brightness, value);
            }

            // 持久化用防抖：SaveSettingsToFile 同步序列化+写盘，拖动时高频触发会卡 UI
            try
            {
                if (Settings?.Canvas != null && Settings.Canvas.VideoPresenterBrightness != value)
                {
                    Settings.Canvas.VideoPresenterBrightness = value;
                    ScheduleBoothPropsSaveDebounced();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存亮度设置失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 通用属性滑块值变化：更新数值文本，写入摄像头硬件，持久化到 Settings。
        /// 由 WireUpBoothPopupContentEvents 为每个 ProMode 滑块订阅。
        /// </summary>
        private void BoothCameraPropSlider_ValueChanged(BoothCameraProperty prop, double newValue, TextBlock valueText)
        {
            if (_isBoothBrightnessSliderUpdating) return;
            int value = (int)Math.Round(newValue);
            if (valueText != null) valueText.Text = value.ToString();

            if (_cameraService != null && _cameraService.IsCameraPropertySupported(prop))
            {
                _cameraService.SetCameraPropertyValue(prop, value);
            }

            // 持久化用防抖：避免拖动期间高频写盘卡 UI
            try
            {
                if (Settings?.Canvas != null && GetBoothPropFromSettings(prop) != value)
                {
                    SetBoothPropToSettings(prop, value);
                    ScheduleBoothPropsSaveDebounced();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存 {prop} 设置失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 重置按钮点击：把指定属性的滑块设回 0（默认值）。
        /// 设 Value=0 会触发 ValueChanged，自动更新数值文本、写硬件、保存设置。
        /// 若滑块已在 0，WPF 不触发 ValueChanged——此时强制写一次硬件确保回到默认。
        /// </summary>
        private void ResetBoothCameraPropSlider(BoothCameraProperty prop)
        {
            var slider = GetBoothPropSlider(prop);
            if (slider == null) return;

            if (slider.Value != 0)
            {
                // 值非 0：设回 0，ValueChanged 会自动处理一切
                slider.Value = 0;
            }
            else
            {
                // 已在 0：ValueChanged 不触发，手动写一次硬件确保回到默认
                if (_cameraService != null && _cameraService.IsCameraPropertySupported(prop))
                {
                    _cameraService.SetCameraPropertyValue(prop, 0);
                    _ = _cameraService.ApplyCameraPropertyAsync(prop);
                }
            }
        }

        // ====================================================================
        // 镜像控制（水平/垂直）
        // ====================================================================

        /// <summary>
        /// 设置镜像状态并应用到显示层。
        /// null 表示不改变该方向的状态。
        /// </summary>
        private void SetBoothMirror(bool? horizontal, bool? vertical)
        {
            if (horizontal.HasValue) _boothMirrorHorizontal = horizontal.Value;
            if (vertical.HasValue) _boothMirrorVertical = vertical.Value;
            ApplyBoothMirror();

            // 持久化
            try
            {
                if (Settings?.Canvas != null)
                {
                    bool changed = false;
                    if (Settings.Canvas.VideoPresenterMirrorHorizontal != _boothMirrorHorizontal)
                    {
                        Settings.Canvas.VideoPresenterMirrorHorizontal = _boothMirrorHorizontal;
                        changed = true;
                    }
                    if (Settings.Canvas.VideoPresenterMirrorVertical != _boothMirrorVertical)
                    {
                        Settings.Canvas.VideoPresenterMirrorVertical = _boothMirrorVertical;
                        changed = true;
                    }
                    if (changed) ScheduleBoothPropsSaveDebounced();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存镜像设置失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>把镜像状态应用到 VideoCaptureElement 和 FillImage 的 LayoutTransform。</summary>
        private void ApplyBoothMirror()
        {
            double scaleX = _boothMirrorHorizontal ? -1 : 1;
            double scaleY = _boothMirrorVertical ? -1 : 1;
            if (VideoPresenterFullCanvasMirror != null)
            {
                VideoPresenterFullCanvasMirror.ScaleX = scaleX;
                VideoPresenterFullCanvasMirror.ScaleY = scaleY;
            }
            if (VideoPresenterFrozenFrameMirror != null)
            {
                VideoPresenterFrozenFrameMirror.ScaleX = scaleX;
                VideoPresenterFrozenFrameMirror.ScaleY = scaleY;
            }
        }

        /// <summary>从 Settings 恢复镜像状态并同步 ToggleButton。在 BoothPopup 打开时调用。</summary>
        private void SyncBoothMirrorToggles()
        {
            _boothMirrorHorizontal = Settings?.Canvas?.VideoPresenterMirrorHorizontal ?? false;
            _boothMirrorVertical = Settings?.Canvas?.VideoPresenterMirrorVertical ?? false;
            ApplyBoothMirror();

            var hToggle = BoothPopupContent?.MirrorHorizontalToggle;
            var vToggle = BoothPopupContent?.MirrorVerticalToggle;
            if (hToggle != null && hToggle.IsChecked != _boothMirrorHorizontal)
                hToggle.IsChecked = _boothMirrorHorizontal;
            if (vToggle != null && vToggle.IsChecked != _boothMirrorVertical)
                vToggle.IsChecked = _boothMirrorVertical;
        }

        /// <summary>
        /// 防抖调度一次 Settings 保存：拖动停止后 400ms 才真正写盘。
        /// 拖动期间反复触发只会重置定时器，不会堆积写盘操作。
        /// </summary>
        private void ScheduleBoothPropsSaveDebounced()
        {
            if (_boothPropsSaveDebounceTimer == null)
            {
                _boothPropsSaveDebounceTimer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(400)
                };
                _boothPropsSaveDebounceTimer.Tick += (s, e) =>
                {
                    try
                    {
                        _boothPropsSaveDebounceTimer.Stop();
                        SaveSettingsToFile();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"防抖保存摄像头属性设置失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                };
            }
            // 重置计时：每次 ValueChanged 都重新开始 400ms 倒计时
            _boothPropsSaveDebounceTimer.Stop();
            _boothPropsSaveDebounceTimer.Start();
        }

        /// <summary>立即 flush 防抖队列里的待保存设置（退出展台/关闭弹窗时调用，避免最后那次丢失）。</summary>
        private void FlushBoothPropsSaveDebounced()
        {
            if (_boothPropsSaveDebounceTimer != null && _boothPropsSaveDebounceTimer.IsEnabled)
            {
                try
                {
                    _boothPropsSaveDebounceTimer.Stop();
                    SaveSettingsToFile();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"Flush 摄像头属性设置失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }
        }


        /// <summary>
        /// 加速模式 ComboBox 选择变化：保存到设置并立即应用（运行时检测可用性，不可用则回退）。
        /// ComboBox 索引与 <see cref="PhotoCorrectionAccelerationMode"/> 枚举值一致：0=CPU, 1=OpenCL, 2=CUDA。
        /// </summary>
        private void PhotoCorrectionAccelerationComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Settings?.Automation == null) return;
            // 初始化期间 ComboBox 还在绑定，跳过
            if (BoothPopupContent?.PhotoCorrectionAccelerationComboBox == null) return;
            int idx = BoothPopupContent.PhotoCorrectionAccelerationComboBox.SelectedIndex;
            if (idx < 0 || idx > 2) return;
            ApplyVideoBoothPhotoCorrectionAccelerationMode((PhotoCorrectionAccelerationMode)idx);
        }

        /// <summary>
        /// 保存并校验照片矫正加速模式；运行环境不支持所选模式时自动回退到可用模式。
        /// </summary>
        public PhotoCorrectionAccelerationMode ApplyVideoBoothPhotoCorrectionAccelerationMode(
            PhotoCorrectionAccelerationMode newMode)
        {
            if (Settings?.Automation == null) return newMode;
            if (Settings.Automation.PhotoCorrectionAcceleration == newMode) return newMode;
            Settings.Automation.PhotoCorrectionAcceleration = newMode;
            SaveSettingsToFile();

            // 立即检测可用性，不可用则回退（避免下次检测时才发现不可用导致卡顿）
            var effective = PaperDetectAccelerationResolver.ResolveEffective(newMode);
            if (effective != newMode)
            {
                LogHelper.WriteLogToFile(
                    $"照片矫正: 加速模式 {newMode} 不可用，回退到 {effective}",
                    LogHelper.LogType.Warning);
                // 把回退结果也写回设置，避免下次启动重复尝试
                Settings.Automation.PhotoCorrectionAcceleration = effective;
                SaveSettingsToFile();
                // 同步 ComboBox 显示（避免显示与实际不符）
                var popupCombo = BoothPopupContent?.PhotoCorrectionAccelerationComboBox;
                if (popupCombo != null && popupCombo.SelectedIndex != (int)effective)
                    popupCombo.SelectedIndex = (int)effective;
                if (_isVideoPresenterSpecialMode)
                {
                    ShowBoothTransientMessage(
                        $"{newMode} 不可用，已回退到 {effective}" +
                        (newMode == PhotoCorrectionAccelerationMode.CUDA
                            ? "（未检测到 NVIDIA 显卡）"
                            : string.Empty));
                }
            }
            else
            {
                LogHelper.WriteLogToFile(
                    $"照片矫正: 加速模式切换到 {newMode}",
                    LogHelper.LogType.Trace);
                // CUDA 模式下 OPENCV_OPENCL_DEVICE 环境变量必须进程启动时设置，
                // 运行时切换不会重置已初始化的 OpenCL 上下文。提示用户下次启动生效。
                if (newMode == PhotoCorrectionAccelerationMode.CUDA
                    || Settings.Automation.PhotoCorrectionAcceleration == PhotoCorrectionAccelerationMode.CUDA
                    || (effective == PhotoCorrectionAccelerationMode.CUDA && newMode != PhotoCorrectionAccelerationMode.CUDA))
                {
                    if (_isVideoPresenterSpecialMode)
                        ShowBoothTransientMessage("加速模式切换将在下次启动后完全生效");
                }
            }

            return effective;
        }

        /// <summary>
        /// 启动 A4 纸实时识别定时器。仅在视频展台特殊模式 + 矫正开关开启 + 非冻结状态时有效。
        /// 定时器在后台线程做检测，结果回到 UI 线程画框，不影响直播渲染性能。
        /// </summary>
        private void StartPaperDetectTimer()
        {
            if (PaperDetectOverlayCanvas == null) return;
            // 显示覆盖层（即使还没检测到角点，也保持可见，检测到时再画框）
            PaperDetectOverlayCanvas.Visibility = Visibility.Visible;

            if (_paperDetectTimer == null)
            {
                _paperDetectTimer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(PaperDetectIntervalMs)
                };
                _paperDetectTimer.Tick += PaperDetectTimer_Tick;
            }
            if (!_paperDetectTimer.IsEnabled)
                _paperDetectTimer.Start();
        }

        /// <summary>
        /// 停止 A4 纸实时识别定时器并清空覆盖层。
        /// </summary>
        private void StopPaperDetectTimer()
        {
            if (_paperDetectTimer != null)
            {
                if (_paperDetectTimer.IsEnabled)
                    _paperDetectTimer.Stop();
                _paperDetectTimer.Interval = TimeSpan.FromMilliseconds(PaperDetectIntervalMs);
            }
            _paperDetectStableCount = 0;
            StopOverlayAnim();
            if (PaperDetectOverlayCanvas != null)
            {
                PaperDetectOverlayCanvas.Children.Clear();
                PaperDetectOverlayCanvas.Visibility = Visibility.Collapsed;
            }
            _overlayPolygon = null;
            _overlayEllipses = null;
            _lastOverlayCorners = null;
            _lastOverlayDrawTime = null;
            _overlayAnimCompletedCount = 0;
            _overlayAnimInterruptedCount = 0;
        }

        /// <summary>
        /// 实时识别定时器 Tick：从 D3DImage 拿当前帧 → 后台线程检测角点 → UI 线程画框。
        /// 用 Interlocked 防重入（上一次检测未完成时跳过本次）。
        /// </summary>
        private void PaperDetectTimer_Tick(object sender, EventArgs e)
        {
            // 仅在特殊模式 + 非冻结状态 + VideoCaptureElement 可见时检测
            if (!_isVideoPresenterSpecialMode) return;
            if (VideoPresenterFullCanvasImage == null) return;
            if (VideoPresenterFullCanvasImage.Visibility != Visibility.Visible) return;
            // 冻结状态（拍照后显示冻结照片）：清空覆盖层，不检测
            if (VideoPresenterFrozenFrameImage != null
                && VideoPresenterFrozenFrameImage.Visibility == Visibility.Visible)
            {
                if (PaperDetectOverlayCanvas != null && PaperDetectOverlayCanvas.Children.Count > 0)
                {
                    StopOverlayAnim();
                    PaperDetectOverlayCanvas.Children.Clear();
                    _overlayPolygon = null;
                    _overlayEllipses = null;
                    _lastOverlayCorners = null;
                }
                return;
            }

            // 书写/擦除进行中不做检测：
            // CopyBackBuffer 是 GPU→CPU 的全帧同步拷贝（4K 一帧约 33MB，且在 UI 线程执行），
            // 与墨迹渲染抢 UI 线程会造成笔迹卡顿。分辨率越高拷贝越贵，所以只在空闲时检测。
            if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed
                || _boothDownTouchIds.Count > 0
                || dec.Count > 0
                || isTouchDown
                || _activeTouchStrokeIds.Count > 0
                || _activeRealtimeTouchStrokeIds.Count > 0
                || _activeRealtimeStylusStrokeIds.Count > 0
                || (DateTime.UtcNow - _boothLastStrokeEndTime).TotalMilliseconds < 400)
            {
                StopOverlayAnim();
                return;
            }

            // 防重入：上一次后台检测还在跑就跳过
            if (System.Threading.Interlocked.CompareExchange(ref _paperDetectRunning, 1, 0) != 0) return;

            // 拿当前帧（D3DImage.CopyBackBuffer）
            BitmapSource frameSrc = null;
            try { frameSrc = CaptureCurrentBoothLiveFrame(); }
            catch (Exception ex)
            {
                LogBoothCallbackException("纸框实时检测 Tick 中抓取当前帧", ex);
            }
            if (frameSrc == null)
            {
                System.Threading.Interlocked.Exchange(ref _paperDetectRunning, 0);
                return;
            }

            // 注意：这里必须用原始帧（未旋转）做检测，角点也保持原始帧坐标。
            // 旋转/镜像不在这里应用——否则会和 MapFramePointToOverlay 里的元素变换叠加，
            // 导致 180° 转两次（看起来没转）、90°/270° 多转 90°（框偏到左下）。
            int frameW = frameSrc.PixelWidth;
            int frameH = frameSrc.PixelHeight;

            // CPU/OpenCL/CUDA 三套检测器内部都只把图缩到 500px 宽（PaperDetectTargetWidth）再做检测，
            // 所以先在 WPF 侧用 TransformedBitmap 等比缩小，避免把 4K 帧完整复制成托管 Bitmap 再交给 OpenCV 缩放。
            // 这一步只减少拷贝/传输量，不改变检测分辨率与精度。
            BitmapSource detectSrc = frameSrc;
            double detectScale = 1.0;
            int maxSide = Math.Max(frameW, frameH);
            if (maxSide > PaperDetectTargetWidth)
            {
                detectScale = (double)PaperDetectTargetWidth / maxSide;
                var scaled = new TransformedBitmap(frameSrc, new ScaleTransform(detectScale, detectScale));
                scaled.Freeze();
                detectSrc = scaled;
            }

            // 后台线程做检测（~30ms）
            System.Threading.Tasks.Task.Run(() =>
            {
                Bitmap bmp = null;
                List<OpenCvSharp.Point> corners = null;
                try
                {
                    bmp = BitmapSourceToBitmap(detectSrc);
                    if (bmp != null)
                    {
                        // verbose=false：实时检测不输出日志/不保存诊断图，避免每 400ms 刷屏
                        TryDetectPaperCorners(bmp, out corners, verbose: false);
                    }
                }
                catch { corners = null; }
                finally
                {
                    bmp?.Dispose();
                }

                // 回到 UI 线程映射角点并画框（映射依赖 WPF 元素布局，必须在 UI 线程执行）
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // 期间可能已切到照片页或退出展台：丢弃这次结果，
                    // 避免检测任务晚于 StopPaperDetectTimer 返回、把红色框又画回照片上。
                    if (!_isVideoPresenterSpecialMode
                        || VideoPresenterFullCanvasImage == null
                        || VideoPresenterFullCanvasImage.Visibility != Visibility.Visible
                        || (VideoPresenterFrozenFrameImage != null
                            && VideoPresenterFrozenFrameImage.Visibility == Visibility.Visible))
                    {
                        System.Threading.Interlocked.Exchange(ref _paperDetectRunning, 0);
                        return;
                    }

                    System.Windows.Point[] overlayPts = null;
                    if (corners != null && corners.Count == 4)
                    {
                        overlayPts = new System.Windows.Point[4];
                        for (int i = 0; i < 4; i++)
                        {
                            // 角点是缩小后图像的坐标，先还原回原始帧坐标
                            overlayPts[i] = MapFramePointToOverlay(
                                corners[i].X / detectScale, corners[i].Y / detectScale, frameW, frameH);
                        }
                    }

                    // 静止降频：如果角点连续稳定（纸张静止未被移动），降频到 1200ms 减少 GPU 显存拷贝与 CPU 开销；
                    // 一旦纸张移动或角点丢失，立即恢复为 200ms 高灵敏跟随
                    if (_paperDetectTimer != null)
                    {
                        if (overlayPts != null && overlayPts.Length == 4 && _lastOverlayCorners != null && _lastOverlayCorners.Length == 4)
                        {
                            double maxDelta = 0;
                            for (int i = 0; i < 4; i++)
                            {
                                double dx = overlayPts[i].X - _lastOverlayCorners[i].X;
                                double dy = overlayPts[i].Y - _lastOverlayCorners[i].Y;
                                double dist = Math.Sqrt(dx * dx + dy * dy);
                                if (dist > maxDelta) maxDelta = dist;
                            }
                            if (maxDelta < 6.0)
                            {
                                _paperDetectStableCount++;
                                if (_paperDetectStableCount >= 2)
                                {
                                    _paperDetectTimer.Interval = TimeSpan.FromMilliseconds(PaperDetectIdleIntervalMs);
                                }
                                // 防抖平滑：当微小漂移小于 3.0 像素时锁定上一帧角点，彻底消除高频微跳
                                if (maxDelta < 3.0)
                                {
                                    overlayPts = _lastOverlayCorners;
                                }
                            }
                            else
                            {
                                _paperDetectStableCount = 0;
                                _paperDetectTimer.Interval = TimeSpan.FromMilliseconds(PaperDetectIntervalMs);
                            }
                        }
                        else
                        {
                            _paperDetectStableCount = 0;
                            _paperDetectTimer.Interval = TimeSpan.FromMilliseconds(PaperDetectIntervalMs);
                        }
                    }

                    DrawPaperDetectOverlay(overlayPts);
                    System.Threading.Interlocked.Exchange(ref _paperDetectRunning, 0);
                }));
            });
        }

        /// <summary>
        /// 把原始帧坐标 (frameX, frameY) 映射到 PaperDetectOverlayCanvas 的坐标空间。
        /// 复用墨迹跟随画面的同一套变换：
        ///   1. 原始帧 → 0° 时的画面坐标（Uniform 铺满容器并居中，与墨迹画布坐标一致）
        ///   2. 应用预览的 RenderTransform（缩放 + 平移，RenderTransformOrigin=(0,0)）
        ///   3. 应用 <see cref="GetBoothRotationMatrix"/>（绕画面视觉中心旋转 + 90/270 的 fit 缩放），
        ///      与 RotateBoothStrokesFromBaseline 中墨迹使用的矩阵完全相同。
        /// 注意：传入的必须是未旋转的原始帧坐标；本方法读取 WPF 元素尺寸，须在 UI 线程调用。
        /// </summary>
        private System.Windows.Point MapFramePointToOverlay(double frameX, double frameY, int frameW, int frameH)
        {
            if (PaperDetectOverlayCanvas == null) return new System.Windows.Point(0, 0);

            double containerW = VideoPresenterSpecialModeContainer?.ActualWidth ?? PaperDetectOverlayCanvas.ActualWidth;
            double containerH = VideoPresenterSpecialModeContainer?.ActualHeight ?? PaperDetectOverlayCanvas.ActualHeight;
            if (containerW <= 0 || containerH <= 0 || frameW <= 0 || frameH <= 0)
                return new System.Windows.Point(0, 0);

            // 1. 原始帧 → 0° 画面坐标（Uniform 铺满容器并居中，与墨迹同一坐标系）
            double fit = Math.Min(containerW / frameW, containerH / frameH);
            double x0 = frameX * fit + (containerW - frameW * fit) / 2.0;
            double y0 = frameY * fit + (containerH - frameH * fit) / 2.0;

            // 2. 预览缩放/平移（与 VideoPresenterFullCanvasScale/Translate 一致，origin=(0,0)）
            double px = x0 * _boothPreviewScale + _boothPreviewTranslateX;
            double py = y0 * _boothPreviewScale + _boothPreviewTranslateY;

            // 3. 旋转：直接复用墨迹跟随画面的矩阵，保证红框与墨迹/画面完全同步
            var matrix = GetBoothRotationMatrix(GetBoothVisualAngle(), containerW, containerH, frameW, frameH);
            return matrix.Transform(new System.Windows.Point(px, py));
        }

        /// <summary>
        /// 在覆盖 Canvas 上绘制 A4 纸检测框（红色四边形 + 4 个角点圆）。
        /// overlayPts 为 null 时清空覆盖层。
        /// 有上一帧角点时，启动移动动画从上一帧位置平滑过渡到当前帧，避免框跳变；
        /// 动画进行中又来新目标时，以当前中间位置为新起点继续追赶，自然衔接。
        /// </summary>
        private void DrawPaperDetectOverlay(System.Windows.Point[] overlayPts)
        {
            if (PaperDetectOverlayCanvas == null) return;

            if (overlayPts == null || overlayPts.Length != 4)
            {
                // 丢失检测：停止动画，清空覆盖层与复用元素引用
                StopOverlayAnim();
                PaperDetectOverlayCanvas.Children.Clear();
                _overlayPolygon = null;
                _overlayEllipses = null;
                _lastOverlayCorners = null;
                _lastOverlayDrawTime = null;
                // 若有动画统计，输出汇总后重置
                if (_overlayAnimCompletedCount > 0 || _overlayAnimInterruptedCount > 0)
                {
                    LogHelper.WriteLogToFile(
                        $"矫正框: 丢失检测 本次统计 完成={_overlayAnimCompletedCount} 打断={_overlayAnimInterruptedCount}",
                        LogHelper.LogType.Trace);
                    _overlayAnimCompletedCount = 0;
                    _overlayAnimInterruptedCount = 0;
                }
                return;
            }

            // 诊断：记录新角点到来间隔（验证实际间隔 ≠ 16ms 定时器间隔，受检测耗时限制约 30-50ms）
            var now = DateTime.UtcNow;
            if (_lastOverlayDrawTime.HasValue)
            {
                double intervalMs = (now - _lastOverlayDrawTime.Value).TotalMilliseconds;
                bool animRunning = _overlayAnimTimer != null && _overlayAnimTimer.IsEnabled;
                LogHelper.WriteLogToFile(
                    $"矫正框: 新角点到来 间隔={intervalMs:F1}ms 动画运行中={animRunning} (完成={_overlayAnimCompletedCount},打断={_overlayAnimInterruptedCount})",
                    LogHelper.LogType.Trace);
            }
            _lastOverlayDrawTime = now;

            if (_lastOverlayCorners == null)
            {
                // 首次检测到（或丢失后重新检测到）：直接绘制，无动画
                StopOverlayAnim();
                EnsureOverlayElements();
                ApplyOverlayPoints(overlayPts);
                _lastOverlayCorners = (System.Windows.Point[])overlayPts.Clone();
            }
            else
            {
                // 有上一帧：启动动画从 _lastOverlayCorners（当前显示位置）过渡到 overlayPts
                StartOverlayAnim(_lastOverlayCorners, overlayPts);
            }
        }

        /// <summary>确保复用的 Polygon 与 4 个 Ellipse 已创建并加入覆盖层（动画中只更新属性，不重建）。</summary>
        private void EnsureOverlayElements()
        {
            if (_overlayPolygon == null)
            {
                _overlayPolygon = new System.Windows.Shapes.Polygon
                {
                    Stroke = System.Windows.Media.Brushes.Red,
                    StrokeThickness = 3,
                    Fill = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromArgb(40, 255, 0, 0)) // 半透明红色填充
                };
                PaperDetectOverlayCanvas.Children.Add(_overlayPolygon);
            }
            if (_overlayEllipses == null)
            {
                _overlayEllipses = new System.Windows.Shapes.Ellipse[4];
                for (int i = 0; i < 4; i++)
                {
                    _overlayEllipses[i] = new System.Windows.Shapes.Ellipse
                    {
                        Width = 12,
                        Height = 12,
                        Fill = System.Windows.Media.Brushes.Red,
                        Stroke = System.Windows.Media.Brushes.White,
                        StrokeThickness = 1
                    };
                    PaperDetectOverlayCanvas.Children.Add(_overlayEllipses[i]);
                }
            }
        }

        /// <summary>把给定 4 点应用到复用的 Polygon.Points 与 4 个 Ellipse 的位置。</summary>
        private void ApplyOverlayPoints(System.Windows.Point[] pts)
        {
            if (_overlayPolygon == null || _overlayEllipses == null) return;
            _overlayPolygon.Points = new System.Windows.Media.PointCollection(pts);
            for (int i = 0; i < 4; i++)
            {
                System.Windows.Controls.Canvas.SetLeft(_overlayEllipses[i], pts[i].X - 6);
                System.Windows.Controls.Canvas.SetTop(_overlayEllipses[i], pts[i].Y - 6);
            }
        }

        /// <summary>启动矫正框移动动画：from→to，时长 OverlayAnimDurationMs，ease-out 缓动。</summary>
        private void StartOverlayAnim(System.Windows.Point[] from, System.Windows.Point[] to)
        {
            EnsureOverlayElements();

            // 诊断：若动画正在运行，说明上一次还没跑完就被新目标打断，记录打断进度
            if (_overlayAnimTimer != null && _overlayAnimTimer.IsEnabled
                && _animFromCorners != null && _animToCorners != null)
            {
                double prevT = (DateTime.UtcNow - _animStartTime).TotalMilliseconds / OverlayAnimDurationMs;
                if (prevT > 1.0) prevT = 1.0;
                double prevEased = 1.0 - (1.0 - prevT) * (1.0 - prevT);
                _overlayAnimInterruptedCount++;
                LogHelper.WriteLogToFile(
                    $"矫正框: 动画被打断重启 上次进度={prevT:F2}(eased={prevEased:F2}) 时长={OverlayAnimDurationMs}ms",
                    LogHelper.LogType.Trace);
            }

            _animFromCorners = (System.Windows.Point[])from.Clone();
            _animToCorners = (System.Windows.Point[])to.Clone();
            _animStartTime = DateTime.UtcNow;
            // _lastOverlayCorners 由 OverlayAnimTimer_Tick 实时更新为当前插值位置，
            // 动画未结束又来新目标时，新一轮 from 即此中间位置，自然衔接。

            if (_overlayAnimTimer == null)
            {
                _overlayAnimTimer = new DispatcherTimer(DispatcherPriority.Render)
                {
                    Interval = TimeSpan.FromMilliseconds(16)
                };
                _overlayAnimTimer.Tick += OverlayAnimTimer_Tick;
            }
            if (!_overlayAnimTimer.IsEnabled)
                _overlayAnimTimer.Start();
            // 立即触发一次，避免起点停顿
            OverlayAnimTimer_Tick(null, EventArgs.Empty);
        }

        /// <summary>停止矫正框移动动画并清空起止角点。</summary>
        private void StopOverlayAnim()
        {
            if (_overlayAnimTimer != null && _overlayAnimTimer.IsEnabled)
                _overlayAnimTimer.Stop();
            _animFromCorners = null;
            _animToCorners = null;
        }

        /// <summary>动画定时器 Tick：按 progress 插值 4 个角点并更新覆盖层，progress≥1 时停止。</summary>
        private void OverlayAnimTimer_Tick(object sender, EventArgs e)
        {
            if (_animFromCorners == null || _animToCorners == null)
            {
                StopOverlayAnim();
                return;
            }
            double t = (DateTime.UtcNow - _animStartTime).TotalMilliseconds / OverlayAnimDurationMs;
            if (t > 1.0) t = 1.0;
            // ease-out：起步快、末段慢，贴合检测框"追上纸张"的直觉
            double eased = 1.0 - (1.0 - t) * (1.0 - t);

            var pts = new System.Windows.Point[4];
            for (int i = 0; i < 4; i++)
            {
                pts[i] = new System.Windows.Point(
                    _animFromCorners[i].X + (_animToCorners[i].X - _animFromCorners[i].X) * eased,
                    _animFromCorners[i].Y + (_animToCorners[i].Y - _animFromCorners[i].Y) * eased);
            }
            ApplyOverlayPoints(pts);
            // 实时记录当前显示位置：动画未结束时新目标到来，以此为新起点
            _lastOverlayCorners = (System.Windows.Point[])pts.Clone();

            if (t >= 1.0)
            {
                _overlayAnimCompletedCount++;
                LogHelper.WriteLogToFile(
                    $"矫正框: 动画正常完成 实际耗时={(DateTime.UtcNow - _animStartTime).TotalMilliseconds:F1}ms (累计完成={_overlayAnimCompletedCount},打断={_overlayAnimInterruptedCount})",
                    LogHelper.LogType.Trace);
                StopOverlayAnim();
            }
        }

        /// <summary>
        /// 将选定的捕获图片插入到画布或全屏预览（特殊模式下）。
        /// </summary>
        /// <param name="photo">要插入的捕获图片；若为 null 或其 Image 为 null，则不进行任何操作。</param>
        /// <remarks>
        /// 视频展台特殊模式下：将照片显示在 VideoPresenterFrozenFrameImage 上，覆盖实时预览，
        ///   让用户在冻结画面上批注（而不是把图片当作 inkCanvas 子元素插入，避免被当成普通图片元素选择/缩放）。
        /// 普通模式下：在画布上创建并配置一个 Image 元素（设置 Source、Stretch、默认宽度及位置），
        ///   初始化其变换与事件绑定，提交插入历史记录，添加到 inkCanvas，并将当前工具切换为“选择”。
        /// </remarks>
        private void InsertPhotoToCanvas(CapturedImage photo)
        {
            if (photo?.Image == null) return;

            // 特殊模式：虚拟分页 - 拍照后不立即显示冻结照片，继续显示直播画面。
            // 照片已由拍照流程加入 _capturedPhotos，这里只刷新页码列表（白板右下角预览）。
            // 用户点击页码列表中对应照片项才切换到照片预览页。
            if (_isVideoPresenterSpecialMode)
            {
                try
                {
                    // 拍照后仍在直播页，页码显示 0/N（N=照片数）
                    UpdateBoothPageInfoDisplay();
                    // 刷新页码列表：第 0 项（直播页文字）+ 第 1..N 项（各照片缩略图）
                    RefreshBoothPageListView();
                    // 拍照后自动展开右侧页码面板并滚动到最新照片：
                    // 无论通过展台菜单拍照按钮还是硬件按键热键（最后都走 BtnCapturePhoto_Click），
                    // 用户都能立即看到新照片缩略图；面板已展开时该方法直接返回。
                    ShowPageListRightPanel(scrollToLastPhoto: true);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"拍照后刷新页码列表失败: {ex.Message}", LogHelper.LogType.Error);
                }
                return;
            }

            try
            {
                var img = new System.Windows.Controls.Image
                {
                    Source = photo.Image,
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    Width = 500
                };

                double x = (inkCanvas?.ActualWidth ?? 0) / 2 - img.Width / 2;
                double y = (inkCanvas?.ActualHeight ?? 0) / 2 - 200;
                if (double.IsNaN(x) || double.IsInfinity(x)) x = 100;
                if (double.IsNaN(y) || double.IsInfinity(y)) y = 100;

                InkCanvas.SetLeft(img, Math.Max(0, x));
                InkCanvas.SetTop(img, Math.Max(0, y));
                InitializeElementTransform(img);
                BindElementEvents(img);
                timeMachine.CommitElementInsertHistory(img);

                inkCanvas?.Children.Add(img);

                SetCurrentToolMode(InkCanvasEditingMode.Select);
                UpdateCurrentToolMode("select");
                HideSubPanels("select");
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"插入展台照片失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>清除冻结画面（恢复实时预览）。</summary>
        private void ClearFrozenFrame()
        {
            if (VideoPresenterFrozenFrameImage == null) return;
            try
            {
                VideoPresenterFrozenFrameImage.Source = null;
                VideoPresenterFrozenFrameImage.Visibility = Visibility.Collapsed;
                // 清除 InsertPhotoToCanvas 设置的 Width/Height 和对齐方式，
                // 恢复为 Stretch="Uniform" + Stretch 对齐（默认行为）
                VideoPresenterFrozenFrameImage.Width = double.NaN;
                VideoPresenterFrozenFrameImage.Height = double.NaN;
                VideoPresenterFrozenFrameImage.HorizontalAlignment = HorizontalAlignment.Stretch;
                VideoPresenterFrozenFrameImage.VerticalAlignment = VerticalAlignment.Stretch;
                // 解除与 VideoCaptureElement 的变换共享，恢复照片 Image 自己的变换实例
                if (VideoPresenterFrozenFrameRotation != null)
                    VideoPresenterFrozenFrameImage.LayoutTransform = VideoPresenterFrozenFrameRotation;
                if (_frozenFrameOriginalRenderTransform != null)
                    VideoPresenterFrozenFrameImage.RenderTransform = _frozenFrameOriginalRenderTransform;
                // VideoPresenterFrozenOverlay（旧全屏蒙版）和 VideoPresenterFrozenThumbnail（侧栏小预览）均已从 XAML 移除
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Booth] 清除展台冻结画面（恢复实时预览）失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 从直播页切换到照片预览页。
        /// 显示指定照片、停止实时预览、页码 (photoIndex+1)/N、拍照按钮变灰。
        /// </summary>
        /// <param name="photoIndex">_capturedPhotos 中的索引（0-based）。</param>
        /// <param name="isInternalSwitch">是否为展台内部切换（若由进入展台恢复上次照片触发，传 false 跳过保存）。</param>
        private void SwitchBoothToPhotoPage(int photoIndex, bool isInternalSwitch = true)
        {
            if (photoIndex < 0 || photoIndex >= _capturedPhotos.Count)
            {
                ShowBoothTransientMessage("还没有可查看的照片");
                return;
            }

            var photo = _capturedPhotos[photoIndex];
            if (photo?.Image == null)
            {
                ShowBoothTransientMessage("照片数据异常");
                return;
            }

            // 切换前保存当前展台页面全部状态（仅在页面间内部切换时保存；首次进入展台恢复照片时不保存，避免误覆盖）
            if (isInternalSwitch)
            {
                SaveCurrentBoothState();
            }
            // 确保正在启动/查找设备的文字在照片页绝对隐藏
            if (VideoPresenterSearchingText != null)
            {
                VideoPresenterSearchingText.Visibility = Visibility.Collapsed;
            }
            // 切换页面重置旋转基准（新页面的墨迹需要新的基准）
            ResetRotationBaseline();
            _boothCurrentPhotoIndex = photoIndex;
            _boothLastViewedPhotoIndex = photoIndex;
            UpdateBoothCameraPresentationLiveVisibility();

            // 照片预览页直接复用实时画面的变换管线：把 FillImage 的 LayoutTransform/RenderTransform
            // 替换为 VideoCaptureElement 的同名实例（VideoPresenterFullCanvasRotation/Scale/Translate）。
            // FillImage 重写了 MeasureOverride 返回 availableSize，与 VideoCaptureElement 行为一致
            // （填满容器，Stretch=Uniform 内部按比例缩放居中），所以旋转/缩放/移动与实时画面走完全相同代码路径。
            if (VideoPresenterFrozenFrameImage != null)
            {
                // 诊断日志：进入照片预览页前的状态
                try
                {
                    double containerW = VideoPresenterSpecialModeContainer?.ActualWidth ?? 0;
                    double containerH = VideoPresenterSpecialModeContainer?.ActualHeight ?? 0;
                    double imgW = 0, imgH = 0;
                    if (photo.Image is BitmapSource bs) { imgW = bs.PixelWidth; imgH = bs.PixelHeight; }
                    LogHelper.WriteLogToFile(
                        $"[BoothDiag] SwitchBoothToPhotoPage ENTER: photoIndex={photoIndex}, " +
                        $"container={containerW}x{containerH}, imgSize={imgW}x{imgH}, " +
                        $"liveRotation.Angle={VideoPresenterFullCanvasRotation?.Angle ?? -1}, " +
                        $"cameraService.RotationAngle={_cameraService?.RotationAngle ?? -1}, " +
                        $"strokesCount={inkCanvas?.Strokes?.Count ?? 0}",
                        LogHelper.LogType.Info);
                }
                catch { }

                var initialPhotoSource = (_boothPreviewScale <= 1.0 && photo.PreviewImage != null)
                    ? photo.PreviewImage
                    : photo.Image;
                VideoPresenterFrozenFrameImage.Source = initialPhotoSource;
                VideoPresenterFrozenFrameImage.Visibility = Visibility.Visible;
                // FillImage 填满容器，不需要显式 Width/Height 和对齐方式
                VideoPresenterFrozenFrameImage.Width = double.NaN;
                VideoPresenterFrozenFrameImage.Height = double.NaN;
                VideoPresenterFrozenFrameImage.HorizontalAlignment = HorizontalAlignment.Stretch;
                VideoPresenterFrozenFrameImage.VerticalAlignment = VerticalAlignment.Stretch;

                // 保存照片 Image 原始的 RenderTransform（仅首次），返回直播页时恢复
                if (_frozenFrameOriginalRenderTransform == null)
                    _frozenFrameOriginalRenderTransform = VideoPresenterFrozenFrameImage.RenderTransform as System.Windows.Media.TransformGroup;
                // 共享实时画面的变换实例：LayoutTransform + RenderTransform 都指向 VideoCaptureElement 的同名对象
                if (VideoPresenterFullCanvasRotation != null)
                    VideoPresenterFrozenFrameImage.LayoutTransform = VideoPresenterFullCanvasRotation;
                if (VideoPresenterFullCanvasImage?.RenderTransform != null)
                    VideoPresenterFrozenFrameImage.RenderTransform = VideoPresenterFullCanvasImage.RenderTransform;

                // 恢复该照片的旋转角度（保留上次阅读旋转状态）
                if (VideoPresenterFullCanvasRotation != null)
                    VideoPresenterFullCanvasRotation.Angle = photo.RotationAngle;

                // 恢复该照片的缩放与平移（保留上次阅读缩放位置）
                _boothPreviewScale = photo.Scale > 0 ? photo.Scale : 1.0;
                _boothPreviewTranslateX = photo.TranslateX;
                _boothPreviewTranslateY = photo.TranslateY;

                ApplyBoothPreviewTransform();

                // 诊断日志：共享变换后的状态
                try
                {
                    LogHelper.WriteLogToFile(
                        $"[BoothDiag] SwitchBoothToPhotoPage SHARED: " +
                        $"photo.LayoutTransform={VideoPresenterFrozenFrameImage.LayoutTransform?.GetType().Name ?? "null"}, " +
                        $"photo.RenderTransform={VideoPresenterFrozenFrameImage.RenderTransform?.GetType().Name ?? "null"}, " +
                        $"isSharedWithLive={(VideoPresenterFrozenFrameImage.RenderTransform == VideoPresenterFullCanvasImage?.RenderTransform)}, " +
                        $"photo.ActualSize={VideoPresenterFrozenFrameImage.ActualWidth}x{VideoPresenterFrozenFrameImage.ActualHeight}",
                        LogHelper.LogType.Info);
                }
                catch { }
            }

            // 停止并隐藏 VideoCaptureElement，只显示冻结照片
            // （Stretch=Uniform 留黑边处会看到底层实时画面，必须停止+隐藏）
            if (VideoPresenterFullCanvasImage != null)
            {
                try { VideoPresenterFullCanvasImage.Stop(); }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Booth] 切换到照片预览页时停止展台实时预览失败: {ex.Message}", LogHelper.LogType.Info);
                }
                VideoPresenterFullCanvasImage.Visibility = Visibility.Collapsed;
            }
            // 插件摄像头：照片预览页同样隐藏实时画面（推流不断，返回直播页时再恢复）
            if (VideoPresenterProviderImage != null)
            {
                VideoPresenterProviderImage.Visibility = Visibility.Collapsed;
            }

            // 照片页没有实时帧可检测：停掉识别定时器并清空红色识别框，
            // 否则最后一帧的框会残留在照片上（返回直播页时再重新启动）。
            StopPaperDetectTimer();

            // 拍照按钮变灰（在照片预览页不允许拍照）
            if (BtnCapturePhoto != null)
            {
                BtnCapturePhoto.IsEnabled = false;
            }

            // 页码显示 (photoIndex+1)/N
            UpdateBoothPageInfoDisplay();
            // 同步页码列表 SelectedIndex 到照片项（index=photoIndex+1）
            int selectedIndex = photoIndex + 1;
            SyncPageListSelection(selectedIndex);

            // 切换后恢复该照片的墨迹（每张照片独立保存，互不干扰）
            RestoreBoothStrokesFromSlot(photoIndex);

            // 拍照按钮变为「返回拍照」
            UpdateBoothToolbarItemStates();

            // 照片内容可能比直播画面更亮/更暗，按冻结照片亮度重新选择水印文字颜色
            UpdateWatermarkForegroundByBackground();
        }

        /// <summary>
        /// 从照片预览页返回直播页。
        /// 清除冻结照片、恢复实时预览、页码 0/1、拍照按钮恢复。
        /// </summary>
        private void SwitchBoothToLivePage()
        {
            // 切换前保存当前展台页面全部状态（墨迹、缩放、位移、旋转、最后浏览页）
            SaveCurrentBoothState();
            // 切换页面重置旋转基准
            ResetRotationBaseline();
            _boothCurrentPhotoIndex = -1;
            _boothLastViewedPhotoIndex = -1;
            UpdateBoothCameraPresentationLiveVisibility();

            // 清除冻结照片，并恢复照片 Image 原始的变换实例（解除与 VideoCaptureElement 的共享）
            if (VideoPresenterFrozenFrameImage != null)
            {
                VideoPresenterFrozenFrameImage.Visibility = Visibility.Collapsed;
                // 恢复照片 Image 自己的 LayoutTransform / RenderTransform，
                // 避免后续直播页操作通过共享实例意外影响照片 Image
                if (VideoPresenterFrozenFrameRotation != null)
                    VideoPresenterFrozenFrameImage.LayoutTransform = VideoPresenterFrozenFrameRotation;
                if (_frozenFrameOriginalRenderTransform != null)
                    VideoPresenterFrozenFrameImage.RenderTransform = _frozenFrameOriginalRenderTransform;
            }

            // 恢复实时预览：DirectShow 使用 VideoCaptureElement，插件摄像头使用 ProviderImage。
            if (VideoPresenterFullCanvasImage != null && _cameraService != null)
            {
                int page = GetCurrentPageIndex();
                int camIdx = -1;
                if (_cameraIndexByPage.TryGetValue(page, out int savedIdx)
                    && savedIdx >= 0 && savedIdx < _cameraService.AvailableCameras.Count)
                {
                    camIdx = savedIdx;
                }
                if (camIdx < 0 && _cameraService.AvailableCameras.Count > 0)
                    camIdx = 0;

                bool providerCamera = IsProviderCameraIndex(camIdx);
                if (providerCamera)
                {
                    VideoPresenterFullCanvasImage.Visibility = Visibility.Collapsed;
                    if (VideoPresenterProviderImage != null)
                        VideoPresenterProviderImage.Visibility = Visibility.Visible;
                }
                else
                {
                    VideoPresenterFullCanvasImage.Visibility = Visibility.Visible;
                    if (VideoPresenterProviderImage != null)
                        VideoPresenterProviderImage.Visibility = Visibility.Collapsed;
                }

                if (VideoPresenterFullCanvasRotation != null)
                    VideoPresenterFullCanvasRotation.Angle = _cameraService.RotationAngle * 90.0;
                // 恢复直播页独立保存的缩放/平移（照片页缩放不覆盖直播页状态）。
                _boothPreviewScale = _boothLiveScale > 0 ? _boothLiveScale : 1.0;
                _boothPreviewTranslateX = _boothLiveTranslateX;
                _boothPreviewTranslateY = _boothLiveTranslateY;
                ApplyBoothPreviewTransform();

                if (camIdx >= 0)
                {
                    if (providerCamera)
                        _ = StartProviderCameraPreviewAsync(camIdx);
                    else
                        _ = StartVideoCaptureElementPreviewAsync(camIdx);
                    ScheduleBoothWatermarkColorRefresh();
                }
            }

            // 拍照按钮恢复可用（MediaOpened 事件会再次设置 IsEnabled=true，这里先恢复）
            if (BtnCapturePhoto != null && _cameraService != null && !IsBoothProviderSessionActive())
            {
                BtnCapturePhoto.IsEnabled = true;
            }

            // 页码显示 0/1
            UpdateBoothPageInfoDisplay();
            // 同步各区域页码列表 SelectedIndex 到直播页项（index=0）
            SyncPageListSelection(0);

            // 恢复直播页墨迹快照（与照片页墨迹相互独立）
            RestoreBoothStrokesFromSlot(-1);

            // 回到直播页后恢复 A4 纸实时识别框（进入照片页时已停止）
            if (IsBoothPhotoCorrectionEnabled)
            {
                StartPaperDetectTimer();
            }

            // 拍照按钮恢复为「拍照」
            UpdateBoothToolbarItemStates();
        }

        /// <summary>
        /// 在离开白板模式时关闭并清理视频呈现器相关的 UI 与运行状态。
        /// </summary>
        /// <remarks>
        /// 隐藏视频呈现侧栏、从画布中移除并隐藏所有每页的实时帧图像实例（历史遗留；
        /// 「上屏」按钮移除后 _liveFrameImageByPage 已不再有新增项，这里仅作幂等清理），
        /// 并尝试停止相机预览。该方法在执行过程中会吞并内部异常以避免抛出至调用方。
        /// </remarks>
        private void VideoPresenter_OnExitWhiteboardMode()
        {
            try
            {
                // 退出白板时必须调用 ExitVideoPresenterSpecialMode，否则：
                //  - _isVideoPresenterSpecialMode 仍为 true
                //  - VideoPresenterSpecialModeContainer / GridBackgroundCover 仍可见（白板背景持续显示 #333333）
                //  - 重新打开白板时 ToggleVideoPresenterSidebar 会以为"已在特殊模式"，
                //    只展开侧栏而不重新启动预览，导致用户进入"空黑屏 + 占位文字"状态
                // 若先从白板进入展台、点「返回白板」保留了照片，则退出白板时保留展台会话，
                // 并创建一个「视频展台」任务栏占位窗口；主窗口本身不最小化。
                // 只要是从展台「返回白板」保留的会话，无论有没有照片，都应视为展台仍独立存在。
                if (_boothReturnedToWhiteboard)
                {
                    _boothReturnedToWhiteboard = false;
                    LogHelper.WriteLogToFile(
                        $"[BoothTaskbar] 白板退出，保留展台会话: photos={_capturedPhotos.Count}, currentMode={currentMode}",
                        LogHelper.LogType.Info);
                    ExitVideoPresenterSpecialMode(exitingToDesktop: true);
                    CloseVideoPresenterSidebarAndReleaseResources();
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        new Action(ShowRetainedBoothTaskbarPlaceholder));
                }
                else if (IsVideoBoothActive)
                {
                    // 展台仍在：离开白板即离开展台，清空本次照片与墨迹；
                    // 此处白板已经在退出流程中，不再回退去调用 ImageBlackboard_MouseUp
                    ExitVideoBoothAndClear(exitWhiteboard: false, exitingToDesktop: true);
                }
                else
                {
                    // 没开过展台/展台已退出：保持原有白板退出清理，不触碰展台数据
                    ExitVideoPresenterSpecialMode(exitingToDesktop: true);
                    CloseVideoPresenterSidebarAndReleaseResources();
                }

                if (inkCanvas != null)
                {
                    foreach (var kv in _liveFrameImageByPage.ToList())
                    {
                        var img = kv.Value;
                        if (img == null) continue;
                        try
                        {
                            if (inkCanvas.Children.Contains(img))
                            {
                                inkCanvas.Children.Remove(img);
                            }
                            img.Visibility = Visibility.Collapsed;
                        }
                        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    }
                }

            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>
        /// 将一个 System.Drawing.Bitmap 转换为可跨线程使用的 WPF BitmapImage。
        /// </summary>
        /// <param name="bitmap">要转换的源位图；若为 <see langword="null"/> 则直接返回 <see langword="null"/>。</param>
        /// <returns>转换得到的 <see cref="BitmapImage"/>；若输入为 <see langword="null"/> 或转换失败则返回 <see langword="null"/>。</returns>
        private static BitmapSource ConvertBitmapToBitmapImage(Bitmap bitmap)
        {
            try
            {
                if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0) return null;

                var rect = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
                var data = bitmap.LockBits(
                    rect,
                    System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                try
                {
                    var source = BitmapSource.Create(
                        bitmap.Width,
                        bitmap.Height,
                        bitmap.HorizontalResolution > 0 ? bitmap.HorizontalResolution : 96,
                        bitmap.VerticalResolution > 0 ? bitmap.VerticalResolution : 96,
                        System.Windows.Media.PixelFormats.Pbgra32,
                        null,
                        data.Scan0,
                        data.Stride * bitmap.Height,
                        data.Stride);
                    source.Freeze();
                    return source;
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }
            }
            catch
            {
                return null;
            }
        }

        // 照片矫正：检测下采样目标宽度（性能与精度平衡，>500px 缩放后检测，角点再按比例还原）
        // 500 而非 640：x86 进程下 4K 帧 BitmapConverter.ToMat + MedianBlur 易 OOM，更小的下采样尺寸可显著降低峰值内存
        private const int PaperDetectTargetWidth = 500;
        // 矫正后输出尺寸上限（避免角点检测异常时生成超大位图导致 OOM）
        private const int CorrectedPaperMaxSide = 2400;

        /// <summary>
        /// 在给定帧中尝试检测纸张（四边形）角点，按 (左上、右上、右下、左下) 顺序返回。
        /// 实现按用户选择的加速模式（CPU/OpenCL/CUDA）由 <see cref="Helpers.PaperDetectorFactory"/> 实例化对应检测器。
        /// 算法参考 CSDN 博客思路：灰度 → 高斯模糊 → Canny → dilate → findContours → convexHull → approxPolyDP → 角度筛选 → boundingRect 最大。
        /// </summary>
        /// <param name="frame">要检测的输入位图帧。</param>
        /// <param name="cornersOut">检测到的四个角点（按顺序：左上、右上、右下、左下），坐标以输入帧的像素空间为准；检测失败时为 null。</param>
        /// <param name="verbose">true 时输出详细日志（含角点、Canny 阈值、候选数）；实时检测传 false 避免刷屏。</param>
        /// <returns>true 如果成功检测到四个角点并填充 cornersOut，false 否则。</returns>
        private static bool TryDetectPaperCorners(Bitmap frame, out List<OpenCvSharp.Point> cornersOut, bool verbose = true)
        {
            cornersOut = null;
            try
            {
                if (frame == null) return false;
                var mode = Settings?.Automation?.PhotoCorrectionAcceleration ?? PhotoCorrectionAccelerationMode.Cpu;
                var detector = Helpers.PaperDetectorFactory.Get(mode);
                if (detector.TryDetect(frame, out var pts, verbose))
                {
                    cornersOut = pts.Select(p => new OpenCvSharp.Point(p.X, p.Y)).ToList();
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                if (verbose) LogHelper.WriteLogToFile($"照片矫正: 调度异常 {ex.Message}", LogHelper.LogType.Warning);
                return false;
            }
        }

        /// <summary>
        /// 将源图像中由四个角点定义的纸张区域进行透视矫正并裁切。输出尺寸由四个角点的几何关系决定（取上下边宽、左右边高的平均值）以保持原纸张比例，
        /// 并限制最大边长 CorrectedPaperMaxSide 以防角点异常时生成超大位图导致 OOM。
        /// </summary>
        /// <param name="frame">包含待矫正纸张的源位图。</param>
        /// <param name="corners">纸张在源图像中的四个角点，按顺序提供：左上 (top-left)、右上 (top-right)、右下 (bottom-right)、左下 (bottom-left)。坐标为图像像素坐标系。</param>
        /// <returns>透视矫正并裁切后的位图；在输入无效或矫正失败时返回 <see langword="null"/>。</returns>
        private static Bitmap ApplyPerspectiveCorrection(Bitmap frame, List<OpenCvSharp.Point> corners)
        {
            try
            {
                if (frame == null || corners == null || corners.Count != 4) return null;
                using var src = BitmapConverter.ToMat(frame);
                if (src.Empty()) return null;

                // c[0]=tl, c[1]=tr, c[2]=br, c[3]=bl
                // 1. 亚像素角点精细化（保留并提升精度）：在原始全分辨率图像上做局部邻域亚像素优化
                Point2f[] srcPts = PaperCornerRefiner.RefineCornersSubPix(src, corners);
                if (srcPts == null || srcPts.Length != 4)
                {
                    srcPts = corners.Select(p => new Point2f(p.X, p.Y)).ToArray();
                }

                double topW = Dist(srcPts[0], srcPts[1]);
                double bottomW = Dist(srcPts[2], srcPts[3]);
                double leftH = Dist(srcPts[0], srcPts[3]);
                double rightH = Dist(srcPts[1], srcPts[2]);
                int w = (int)Math.Round((topW + bottomW) / 2.0);
                int h = (int)Math.Round((leftH + rightH) / 2.0);
                if (w < 1) w = 1;
                if (h < 1) h = 1;

                // 输出尺寸上限：防止角点检测异常（如散落很远）时生成超大位图
                double maxSide = Math.Max(w, h);
                if (maxSide > CorrectedPaperMaxSide)
                {
                    double r = CorrectedPaperMaxSide / maxSide;
                    w = (int)Math.Round(w * r);
                    h = (int)Math.Round(h * r);
                    if (w < 1) w = 1;
                    if (h < 1) h = 1;
                }

                Point2f[] dstPts =
                {
                    new Point2f(0, 0),
                    new Point2f(w, 0),
                    new Point2f(w, h),
                    new Point2f(0, h),
                };
                using var m = Cv2.GetPerspectiveTransform(srcPts, dstPts);
                using var dst = new Mat();

                // 2. GPU/OpenCL 并行透视变换（性能极致）：
                // 使用 UMat 在 GPU 上执行双三次插值（Cubic 插值提升抗锯齿与文字清晰度）
                bool gpuSuccess = false;
                try
                {
                    using var srcU = src.GetUMat(AccessFlag.READ, UMatUsageFlags.None);
                    using var dstU = new UMat();
                    Cv2.WarpPerspective(srcU, dstU, m, new Size(w, h),
                        InterpolationFlags.Cubic, BorderTypes.Constant, Scalar.Black);
                    dstU.CopyTo(dst);
                    gpuSuccess = true;
                }
                catch (Exception gpuEx)
                {
                    gpuSuccess = false;
                    LogHelper.WriteLogToFile($"照片矫正: GPU/OpenCL 透视变换异常，自动回退到 CPU: {gpuEx.Message}", LogHelper.LogType.Trace);
                }

                if (!gpuSuccess)
                {
                    Cv2.WarpPerspective(src, dst, m, new Size(w, h),
                        InterpolationFlags.Cubic, BorderTypes.Constant, Scalar.Black);
                }

                LogHelper.WriteLogToFile(
                    $"照片矫正: 透视矫正完成 输出尺寸 {w}x{h} (GPU={gpuSuccess}, 上边 {topW:F1}, 下边 {bottomW:F1}, 左 {leftH:F1}, 右 {rightH:F1})",
                    LogHelper.LogType.Trace);
                return BitmapConverter.ToBitmap(dst);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"照片矫正: 透视矫正异常 {ex.Message}", LogHelper.LogType.Warning);
                return null;
            }
        }

        /// <summary>
        /// 将无序的 4 个角点排序为 左上 (tl)、右上 (tr)、右下 (br)、左下 (bl)。
        /// 直接用四对角点的几何特征判定，对纸张倾斜/旋转场景比按 Y 排序更鲁棒：
        ///   tl = (x+y) 最小      br = (x+y) 最大
        ///   tr = (y-x) 最小（x 大 y 小，右上角）   bl = (y-x) 最大（x 小 y 大，左下角）
        /// 注意：OrderBy 是升序（取最小），OrderByDescending 是降序（取最大）。
        /// 之前版本 tr/bl 的查询方向写反了，导致输出水平镜像。
        /// </summary>
        private static OpenCvSharp.Point[] OrderCorners(OpenCvSharp.Point[] pts)
        {
            var tl = pts.OrderBy(p => p.X + p.Y).First();              // 左上：x+y 最小
            var br = pts.OrderByDescending(p => p.X + p.Y).First();    // 右下：x+y 最大
            var tr = pts.OrderBy(p => p.Y - p.X).First();              // 右上：y-x 最小（x-y 最大）
            var bl = pts.OrderByDescending(p => p.Y - p.X).First();    // 左下：y-x 最大
            return new[] { tl, tr, br, bl };
        }

        private static double Dist(Point2f a, Point2f b)
            => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        private static double Dist(OpenCvSharp.Point a, OpenCvSharp.Point b)
            => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        #region 视频展台插件服务包装（IVideoBoothService 后端入口）

        /// <summary>
        /// 当前是否处于视频展台特殊模式（全屏预览激活）。供 IVideoBoothService 读取。
        /// </summary>
        public bool IsVideoBoothActive => _isVideoPresenterSpecialMode;

        public bool IsVideoBoothPhotoPage => _isVideoPresenterSpecialMode && _boothCurrentPhotoIndex >= 0;

        /// <summary>
        /// 当前是否处于展台照片预览页（特殊模式下正在查看已拍照片，而非直播画面）。
        /// 供 IVideoBoothService 读取。
        /// </summary>
        public bool IsVideoBoothPhotoPreviewActive => _isVideoPresenterSpecialMode && _boothCurrentPhotoIndex >= 0;

        /// <summary>
        /// 从照片预览页返回直播（摄像头）画面。未处于照片预览页时为空操作。
        /// 供 IVideoBoothService 调用，须在 UI 线程。
        /// </summary>
        public void VideoBoothSwitchToLiveView()
        {
            if (!_isVideoPresenterSpecialMode || _boothCurrentPhotoIndex < 0) return;
            SwitchBoothToLivePage();
        }

        /// <summary>当前展台预览缩放倍率（未激活时为 1.0）。供 IVideoBoothService 读取。</summary>
        public double VideoBoothZoomScale => _isVideoPresenterSpecialMode ? _boothPreviewScale : 1.0;

        /// <summary>记录展台是否由白板工具栏的「视频展台」组件打开：只有该入口显示「返回白板」，其余入口显示「最小化」。</summary>
        private bool _boothOpenedFromWhiteboardToolbar;

        /// <summary>
        /// 开关视频展台：未激活时进入白板并打开展台（不弹菜单，直接进全屏预览）；
        /// 已激活时完全退出（等同展台菜单「关闭」按钮）：白板工具栏进入的留在白板，其余入口回到桌面。
        /// 供 IVideoBoothService 调用，须在 UI 线程。
        /// </summary>
        public void ToggleVideoBooth()
        {
            ToggleVideoBoothCore(openedFromWhiteboardToolbar: false);
        }

        /// <summary>实际开关逻辑；只有白板工具栏的「视频展台」组件入口传 true。</summary>
        private void ToggleVideoBoothCore(bool openedFromWhiteboardToolbar)
        {
            if (_isVideoPresenterSpecialMode)
            {
                // 再次调用 = 彻底退出展台：清空本次照片与墨迹、释放资源并回到入口位置
                ExitVideoBoothAndClear();
                return;
            }

            // 记录入口来源：只有白板工具栏的视频展台组件会显示「返回白板」
            _boothOpenedFromWhiteboardToolbar = openedFromWhiteboardToolbar;
            bool enteredWhiteboardForBooth = currentMode != 1;
            if (enteredWhiteboardForBooth)
            {
                // ImageBlackboard_MouseUp 是切换语义：只在非白板时调用一次进入白板
                ImageBlackboard_MouseUp(null, null);
            }

            // 与白板工具栏「视频展台」按钮不同：插件入口直接进内置展台全屏预览，
            // 不弹 BoothPopup 菜单，也不检查 LaunchSeewoVideoShowcaseForWhiteboardBooth
            EnterVideoBoothDirect(capturePreviousSlot: !enteredWhiteboardForBooth);
        }

        /// <summary>
        /// 直接进入视频展台特殊模式并启动预览，不弹出展台菜单。
        /// 与 ToggleVideoPresenterSidebar 的「首次打开」分支一致，仅省略 ShowPopup。
        /// 进入前若存在残留状态（_isVideoPresenterSpecialMode 但预览已停，或 BoothPopup 还开着），
        /// 先硬清理再进入，保证「手动退出后再次按 P」也能重新启动预览。
        /// </summary>
        private void EnterVideoBoothDirect(bool capturePreviousSlot = true)
        {
            if (BoothPopup == null) return;

            // 清理残留：菜单可能处于淡出动画中（IsOpen 仍为 true）；模式标志可能残留导致
            // EnterVideoPresenterSpecialMode 提前 return、预览不再启动（表现为再次按 P 后按键失效）
            if (_isVideoPresenterSpecialMode)
            {
                ExitVideoPresenterSpecialMode();
                CloseVideoPresenterSidebarAndReleaseResources();
            }
            else if (BoothPopup.IsOpen)
            {
                AnimationsHelper.HidePopupWithSlideAndFade(BoothPopup);
            }

            SyncPhotoCorrectionAccelerationComboBox();
            SyncBoothScanControls();
            SyncBoothBrightnessSlider();
            SyncBoothMirrorToggles();

            EnsureCameraService();
            if (BtnCapturePhoto != null) BtnCapturePhoto.IsEnabled = false;

            EnterVideoPresenterSpecialMode(capturePreviousSlot);

            RefreshVideoPresenterDeviceList();
            // ComboBox 会在 StartVideoPresenterPreview 完成后被填充
            RefreshBoothResolutionComboBox();

            if (ToggleBtnPhotoCorrection != null)
            {
                ToggleBtnPhotoCorrection.IsChecked = Settings?.Automation?.IsEnablePhotoCorrection ?? false;
            }
        }

        /// <summary>展台拍照（复用菜单拍照按钮完整管线）。供 IVideoBoothService 调用，须在 UI 线程。</summary>
        public void VideoBoothCapturePhoto()
        {
            if (!_isVideoPresenterSpecialMode) return;
            BtnCapturePhoto_Click(null, null);
        }

        /// <summary>展台旋转 90°（复用菜单旋转按钮，直播页/照片页自适应）。供 IVideoBoothService / 工具栏调用，须在 UI 线程。</summary>
        public void VideoBoothRotate90()
        {
            if (!_isVideoPresenterSpecialMode) return;
            BtnRotateImage_Click(null, null);
        }

        /// <summary>当前是否开启照片矫正。供展台工具栏按钮反映开/关状态。</summary>
        public bool IsBoothScanEnabled => Settings?.Automation?.IsEnableScanMode == true;
        public ScanColorMode BoothScanColorMode => Settings?.Automation?.ScanColorMode ?? ScanColorMode.EnhancedColor;

        public void VideoBoothToggleScanMode()
        {
            if (!_isVideoPresenterSpecialMode) return;

            bool next = !IsBoothScanEnabled;
            if (ToggleBtnScan != null)
            {
                ToggleBtnScan.IsChecked = next;
                return;
            }

            if (Settings?.Automation != null)
            {
                Settings.Automation.IsEnableScanMode = next;
                SaveSettingsToFile();
            }
            UpdateBoothToolbarItemStates();
        }

        private void ToggleBtnScan_Checked(object sender, RoutedEventArgs e)
        {
            if (Settings?.Automation == null) return;
            Settings.Automation.IsEnableScanMode = true;
            SaveSettingsToFile();
            UpdateBoothToolbarItemStates();
        }

        private void ToggleBtnScan_Unchecked(object sender, RoutedEventArgs e)
        {
            if (Settings?.Automation == null) return;
            Settings.Automation.IsEnableScanMode = false;
            SaveSettingsToFile();
            UpdateBoothToolbarItemStates();
        }

        private void ScanModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Settings?.Automation == null) return;
            if (ScanModeComboBox == null) return;

            var selected = (ScanColorMode)Math.Max(0, ScanModeComboBox.SelectedIndex);
            Settings.Automation.ScanColorMode = selected;
            SaveSettingsToFile();
        }

        private void SyncBoothScanControls()
        {
            if (ToggleBtnScan != null)
            {
                ToggleBtnScan.IsChecked = Settings?.Automation?.IsEnableScanMode ?? false;
            }
            if (ScanModeComboBox != null)
            {
                int index = (int)(Settings?.Automation?.ScanColorMode ?? ScanColorMode.EnhancedColor);
                if (index >= 0 && index < ScanModeComboBox.Items.Count)
                {
                    ScanModeComboBox.SelectedIndex = index;
                }
            }
        }

        public bool IsBoothPhotoCorrectionEnabled => Settings?.Automation?.IsEnablePhotoCorrection == true;

        /// <summary>
        /// 切换照片矫正开关（复用菜单里的矫正开关，包含实时识别框定时器的启停与设置持久化）。
        /// 供展台工具栏按钮调用，须在 UI 线程。
        /// </summary>
        public void VideoBoothTogglePhotoCorrection()
        {
            if (!_isVideoPresenterSpecialMode) return;

            bool next = !IsBoothPhotoCorrectionEnabled;

            // 优先走菜单开关：它的 Checked/Unchecked 处理器会同步设置、持久化并启停识别定时器
            if (ToggleBtnPhotoCorrection != null)
            {
                ToggleBtnPhotoCorrection.IsChecked = next;
                return;
            }

            Settings.Automation.IsEnablePhotoCorrection = next;
            SaveSettingsToFile();
            if (next) StartPaperDetectTimer();
            else StopPaperDetectTimer();
        }

        /// <summary>
        /// 以画面中心为锚点按 <paramref name="scaleFactor"/> 缩放预览（与滚轮缩放同管线，含墨迹同步）。
        /// 供 IVideoBoothService 调用，须在 UI 线程。
        /// </summary>
        public void VideoBoothZoom(double scaleFactor)
        {
            if (!_isVideoPresenterSpecialMode) return;
            ResetBoothDirectTouchContacts();
            CommitBoothInkPreview();
            try
            {
                double newScale = Math.Max(0.1, Math.Min(10.0, _boothPreviewScale * scaleFactor));
                if (Math.Abs(newScale - _boothPreviewScale) < 0.0001) return;

                double containerW = VideoPresenterSpecialModeContainer?.ActualWidth ?? 0;
                double containerH = VideoPresenterSpecialModeContainer?.ActualHeight ?? 0;
                var origin = new System.Windows.Point(containerW / 2.0, containerH / 2.0);

                double ratio = newScale / _boothPreviewScale;
                _boothPreviewTranslateX = origin.X - (origin.X - _boothPreviewTranslateX) * ratio;
                _boothPreviewTranslateY = origin.Y - (origin.Y - _boothPreviewTranslateY) * ratio;
                _boothPreviewScale = newScale;
                ApplyBoothPreviewTransform();

                // 与滚轮缩放一致：同步缩放画布墨迹
                ScaleInkCanvasStrokes(origin, ratio);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"VideoBoothZoom 异常: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>重置展台缩放/平移到默认状态，并同步逆变换画布墨迹。供 IVideoBoothService 调用，须在 UI 线程。</summary>
        public void VideoBoothResetZoom()
        {
            if (!_isVideoPresenterSpecialMode) return;
            ResetBoothDirectTouchContacts();
            CommitBoothInkPreview();
            try
            {
                double oldScale = _boothPreviewScale;
                double oldTx = _boothPreviewTranslateX;
                double oldTy = _boothPreviewTranslateY;

                _boothPreviewScale = 1.0;
                _boothPreviewTranslateX = 0;
                _boothPreviewTranslateY = 0;
                ApplyBoothPreviewTransform();

                // 同步重置墨迹：把墨迹从放大平移后的位置逆变换回 1.0 原始位置
                if (inkCanvas != null && inkCanvas.Strokes.Count > 0 && oldScale > 0)
                {
                    // 1. 逆平移
                    if (Math.Abs(oldTx) > 0.001 || Math.Abs(oldTy) > 0.001)
                    {
                        var translateMatrix = new Matrix();
                        translateMatrix.Translate(-oldTx, -oldTy);
                        foreach (var stroke in inkCanvas.Strokes)
                        {
                            stroke.Transform(translateMatrix, false);
                        }
                        timeMachine?.TransformStrokesInHistory(translateMatrix, inkCanvas.Strokes);
                    }

                    // 2. 逆缩放（以容器中心为锚点）
                    if (Math.Abs(oldScale - 1.0) >= 0.001)
                    {
                        double containerW = VideoPresenterSpecialModeContainer?.ActualWidth ?? inkCanvas.ActualWidth;
                        double containerH = VideoPresenterSpecialModeContainer?.ActualHeight ?? inkCanvas.ActualHeight;
                        var center = new System.Windows.Point(containerW / 2.0, containerH / 2.0);
                        double invRatio = 1.0 / oldScale;
                        ScaleInkCanvasStrokes(center, invRatio);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(string.Format("[Booth] 重置展台缩放失败: {0}", ex.Message), LogHelper.LogType.Warning);
            }
        }

        #endregion
    }
}
