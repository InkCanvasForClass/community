using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Helpers.Motion;
using Ink_Canvas.Properties;
using Ink_Canvas.WorkflowAutomation;
using iNKORE.UI.WPF.Modern;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        /// <summary>
        /// 当前工具模式
        /// </summary>
        private string _currentToolMode = "cursor";
        private int _integratedEraserType;
        private bool _isUpdatingIntegratedEraserTabs;

        #region "手勢"按鈕

        /// <summary>
        /// 用於浮動工具欄的"手勢"按鈕和白板工具欄的"手勢"按鈕的點擊事件
        /// </summary>
        internal void TwoFingerGestureBorder_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (AnimationsHelper.IsPopupTargetingOpen(TwoFingerGestureBorder)
                || AnimationsHelper.IsPopupTargetingOpen(BoardTwoFingerGestureBorder))
            {
                AnimationsHelper.HidePopupWithSlideAndFade(TwoFingerGestureBorder);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardTwoFingerGestureBorder);
            }
            else
            {
                HideSubPanels();
                if (currentMode == 0)
                {
                    AnimationsHelper.ShowPopupWithSlideAndFade(TwoFingerGestureBorder);
                    _popupManager?.BringToFront(TwoFingerGestureBorder);
                }
                else
                {
                    AnimationsHelper.ShowPopupWithSlideAndFade(BoardTwoFingerGestureBorder);
                    _popupManager?.BringToFront(BoardTwoFingerGestureBorder);
                }
            }
        }

        /// <summary>
        /// 用於更新浮動工具欄的"手勢"按鈕和白板工具欄的"手勢"按鈕的樣式（開啟和關閉狀態）
        /// </summary>
        private void CheckEnableTwoFingerGestureBtnColorPrompt()
        {
            // 根据主题选择手势图标和颜色
            bool isDarkTheme = Settings.Appearance.Theme == 1 ||
                               (Settings.Appearance.Theme == 2 && !ThemeHelper.IsSystemThemeLight());
            bool isLightTheme = !isDarkTheme;
            string gestureIconPath = isLightTheme ? "/Resources/new-icons/gesture.png" : "/Resources/new-icons/gesture_white.png";

            // 根据主题设置白板模式下的颜色
            Color boardBgColor, boardIconColor, boardTextColor, boardBorderColor;
            if (isLightTheme)
            {
                boardBgColor = Color.FromRgb(244, 244, 245);
                boardIconColor = Color.FromRgb(24, 24, 27);
                boardTextColor = Color.FromRgb(24, 24, 27);
                boardBorderColor = Color.FromRgb(161, 161, 170);
            }
            else
            {
                boardBgColor = Color.FromRgb(39, 39, 42);
                boardIconColor = Color.FromRgb(244, 244, 245);
                boardTextColor = Color.FromRgb(244, 244, 245);
                boardBorderColor = Color.FromRgb(113, 113, 122);
            }

            bool floatingBarAnyOn = Settings.Gesture.IsEnableMultiTouchMode
                || Settings.Gesture.IsEnableTwoFingerZoom
                || Settings.Gesture.IsEnableTwoFingerTranslate
                || Settings.Gesture.IsEnableTwoFingerRotation;
            // 展台与白板共用板工具栏菜单，高亮按当前上下文（白板用 Board 槽、展台用 Booth 槽）计算。
            bool boardAnyOn = IsBoothGestureContext
                ? (Settings.Gesture.IsEnableMultiTouchModeBooth
                    || Settings.Gesture.IsEnableTwoFingerZoomBooth
                    || Settings.Gesture.IsEnableTwoFingerTranslateBooth
                    || Settings.Gesture.IsEnableTwoFingerRotationBooth)
                : (Settings.Gesture.IsEnableMultiTouchModeBoard
                    || Settings.Gesture.IsEnableTwoFingerZoomBoard
                    || Settings.Gesture.IsEnableTwoFingerTranslateBoard
                    || Settings.Gesture.IsEnableTwoFingerRotationBoard);

            TwoFingerGestureSimpleStackPanel.Opacity = 1;
            TwoFingerGestureSimpleStackPanel.IsHitTestVisible = true;

            if (floatingBarAnyOn)
            {
                if (Gesture_Icon != null)
                {
                    InkResourceCache.SetGeometry(Gesture_Icon.Icon, ToolbarSvgIcons.EnabledGestureIcon);
                    InkResourceCache.SetGeometry(Gesture_Icon.Badge, "F0 M24,24z M0,0z");
                    if (!ToolbarRegistry.GetUseRedStyle(Gesture_Icon))
                    {
                        Gesture_Icon.IconBrush = InkResourceCache.GetBrush(Color.FromRgb(37, 99, 235));
                    }
                }
            }
            else
            {
                if (Gesture_Icon != null)
                {
                    InkResourceCache.SetGeometry(Gesture_Icon.Icon, ToolbarSvgIcons.DisabledGestureIcon);
                    InkResourceCache.SetGeometry(Gesture_Icon.Badge, "F0 M24,24z M0,0z");
                    if (!ToolbarRegistry.GetUseRedStyle(Gesture_Icon))
                    {
                        Gesture_Icon.IconBrush = InkResourceCache.GetBrush(isDarkTheme
                            ? Color.FromRgb(244, 244, 245)
                            : Color.FromRgb(24, 24, 27));
                    }
                }
            }

            var boardGestureBtn = FindView("board.gesture") as BoardToolbarButton;
            if (boardGestureBtn != null)
            {
                var boardThemeAccent = Application.Current.TryFindResource("FloatingBarAccentBrush") as Brush
                    ?? InkResourceCache.GetBrush(Color.FromRgb(37, 99, 235));
                if (boardAnyOn)
                {
                    var white = InkResourceCache.GetBrush(Colors.GhostWhite);
                    boardGestureBtn.Background = boardThemeAccent;
                    InkResourceCache.SetBrush(boardGestureBtn.IconGeometryDrawing, white);
                    InkResourceCache.SetBrush(boardGestureBtn.IconGeometryDrawing2, white);
                    boardGestureBtn.Foreground = white;
                    boardGestureBtn.BorderBrush = Brushes.Transparent;
                    InkResourceCache.SetGeometry(boardGestureBtn.IconGeometryDrawing, ToolbarSvgIcons.EnabledGestureIcon);
                    InkResourceCache.SetGeometry(boardGestureBtn.IconGeometryDrawing2, "F0 M24,24z M0,0z");
                }
                else
                {
                    var boardThemeNormalBackground = Application.Current.TryFindResource("FloatingBarBackgroundBrush") as Brush
                        ?? Application.Current.TryFindResource("BoardFloatBarBackground") as Brush
                        ?? InkResourceCache.GetBrush(boardBgColor);
                    var boardThemeNormalForeground = Application.Current.TryFindResource("FloatingBarForegroundBrush") as Brush
                        ?? Application.Current.TryFindResource("FloatBarForeground") as Brush
                        ?? InkResourceCache.GetBrush(boardIconColor);
                    boardGestureBtn.Background = Brushes.Transparent;
                    InkResourceCache.SetBrush(boardGestureBtn.IconGeometryDrawing, boardThemeNormalForeground);
                    InkResourceCache.SetBrush(boardGestureBtn.IconGeometryDrawing2, boardThemeNormalForeground);
                    boardGestureBtn.Foreground = boardThemeNormalForeground;
                    boardGestureBtn.BorderBrush = Brushes.Transparent;
                    InkResourceCache.SetGeometry(boardGestureBtn.IconGeometryDrawing, ToolbarSvgIcons.DisabledGestureIcon);
                    InkResourceCache.SetGeometry(boardGestureBtn.IconGeometryDrawing2, "F0 M24,24z M0,0z");
                }
            }

            UpdateBoardInkFreezeButtonStyle();
        }

        private void UpdateBoardInkFreezeButtonStyle()
        {
            var boardInkFreezeBtn = FindView("board.inkFreeze") as BoardToolbarButton;
            if (boardInkFreezeBtn != null)
            {
                var accent = Application.Current.TryFindResource("FloatingBarAccentBrush") as Brush
                    ?? InkResourceCache.GetBrush(Color.FromRgb(37, 99, 235));
                var normalBackground = Application.Current.TryFindResource("FloatingBarBackgroundBrush") as Brush
                    ?? Application.Current.TryFindResource("BoardFloatBarBackground") as Brush
                    ?? InkResourceCache.GetBrush(Color.FromRgb(42, 42, 42));
                var normalForeground = Application.Current.TryFindResource("FloatingBarForegroundBrush") as Brush
                    ?? Application.Current.TryFindResource("FloatBarForeground") as Brush
                    ?? Brushes.White;

                boardInkFreezeBtn.Background = Brushes.Transparent;
                boardInkFreezeBtn.IconGeometryDrawing.Brush = normalForeground;
                boardInkFreezeBtn.Foreground = normalForeground;
            }
        }

        /// <summary>
        /// 控制是否顯示浮動工具欄的"手勢"按鈕
        /// </summary>
        private void CheckEnableTwoFingerGestureBtnVisibility(bool isVisible)
        {
            UpdateToolbarComponentVisibility();
        }

        #endregion "手勢"按鈕

        #region 浮動工具欄的拖動實現

        /// <summary>
        /// 是否正在拖动浮动工具栏
        /// </summary>
        private bool isDragDropInEffect;
        /// <summary>
        /// 当前位置
        /// </summary>
        private Point pos;
        /// <summary>
        /// 按下鼠标时的位置
        /// </summary>
        private Point downPos;
        private Vector _floatingBarDragOffset;
        /// <summary>桌面模式的把手坐标（而非随工具栏宽度变化的左上角）。(-1,-1) 表示自动居中。</summary>
        internal Point pointDesktop = new Point(-1, -1);
        /// <summary>PPT 模式的把手坐标，与桌面模式分别保存。</summary>
        internal Point pointPPT = new Point(-1, -1);
        internal bool _userHasDraggedFloatingBar;
        private DispatcherTimer _floatingBarScreenFollowTimer;
        private string _lastFloatingBarScreenDeviceName;
        private string _lastCanvasScreenDeviceName;
        private bool _isRebuildingCanvasForScreen;

        /// <summary>
        /// Popup 管理器（负责置顶和拖动跟随）
        /// </summary>
        private double _cachedFloatingBarWidth;
        private double _cachedFloatingBarHeadWidth;
        private double _cachedScreenWidth;
        private DateTime _lastFloatingBarSizeCacheTime;

        private void RefreshFloatingBarSizeCache(bool force = false)
        {
            var now = DateTime.Now;
            if (!force && (now - _lastFloatingBarSizeCacheTime).TotalMilliseconds < 100)
                return;

            var scale = GetFloatingBarScaleX();
            // 不在这里 Settle：本方法在拖动与探测里被高频调用，
            // 一旦在里面掐断跨度补间，背景动画就永远看不到（这是上一版的真实缺陷）。
            // 居中与换边需要的"稳定宽度"改由 ExtentSettled 回调在补间收尾后再量。
            _cachedFloatingBarWidth = GetElementWidthForFloatingBar(ViewboxFloatingBar, 200) * scale;
            var dragElement = FindDragHandleInRoot();
            _cachedFloatingBarHeadWidth = GetElementWidthForFloatingBar(dragElement, 50) * scale;
            _cachedScreenWidth = GetFloatingBarScreenWidth(UseWorkingAreaForFloatingBar);
            var scaleY = GetFloatingBarScaleY();
            _cachedFloatingBarHeight = GetElementHeightForFloatingBar(ViewboxFloatingBar, 58) * scaleY;
            _cachedFloatingBarHeadHeight = GetElementHeightForFloatingBar(dragElement, 50) * scaleY;
            _cachedScreenHeight = GetFloatingBarScreenHeight(UseWorkingAreaForFloatingBar);
            _lastFloatingBarSizeCacheTime = now;
        }

        private PopupManagerHelper _popupManager;

        /// <summary>
        /// 获取 PopupManagerHelper 实例，供插件等外部组件使用
        /// </summary>
        public PopupManagerHelper GetPopupManager() => _popupManager;

        /// <summary>
        /// 关闭所有已注册的 Popup 弹窗
        /// </summary>
        public void CloseAllPopups()
        {
            HideSubPanelsImmediately();
        }

        /// <summary>
        /// 浮动工具栏移动事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标事件参数</param>
        private void SymbolIconEmoji_MouseMove(object sender, MouseEventArgs e)
        {
            if (isDragDropInEffect) DragFloatingBarTo(e.GetPosition(null));
        }

        internal void DragFloatingBarTo(Point currentPos, Point? screenPx = null)
        {
            if (isDragDropInEffect)
            {
                // 手真的把它挪开了：退出居中模式，之后的跨度变化不再自动纠回屏幕中心
                if (Math.Abs(currentPos.X - downPos.X) > 10 || Math.Abs(currentPos.Y - downPos.Y) > 10)
                {
                    _floatingBarCenteredMode = false;
                    _floatingBarRestoreCenteredAfterExpand = false;

                    // 若在收起/展开或模式切换动画尚未播完时开始拖动，立刻把把手钉在指针下方落定跨度动画，
                    // 防止拖动期间宽度继续变化把把手从指针下推走，也保证松手到边缘时能完整播放换边动画。
                    if (ToolbarRegistry.IsExtentAnimating)
                    {
                        var liveHead = currentPos - _floatingBarDragOffset;
                        SettleExtentAnimationKeepingHead(IsVerticalToolbar ? liveHead.Y : liveHead.X);
                        if (screenPx.HasValue
                            && _floatingToolbarWindow != null
                            && _floatingToolbarWindow.TryGetBarWindowPositionPx(out _floatingBarDragWindowX, out _floatingBarDragWindowY))
                        {
                            _floatingBarDragScreenAnchored = true;
                            _floatingBarDragPointerScreenX = screenPx.Value.X;
                            _floatingBarDragPointerScreenY = screenPx.Value.Y;
                        }
                    }
                }

                // 始终按按下时在把手上的抓取点定位，不累加换边或夹紧造成的位移。
                var head = currentPos - _floatingBarDragOffset;
                // 拖动中不换边、也不往屏幕里夹：把手在哪边就按哪边摆，整条栏完全跟着指针走
                //（允许拖出屏幕）。越界翻转统一推到抬手之后，由 EndFloatingBarDrag 里的
                // PlaceFloatingBarAfterHeadToggle 做一次（那边用的是默认的 constrain:true + allowFlip:true）。
                // 这样拖动期间位置恒等于指针位置，不会被换边重排打断，也才有条件把拖动交给
                // 系统的 WM_NCHITTEST→HTCAPTION 循环（系统循环没法在拖动中途改抓取锚点）。
                var origin = IsVerticalToolbar
                    ? new Point(head.X, PlaceFloatingBarFromHead(head.Y, _cachedFloatingBarHeight,
                        _cachedFloatingBarHeadHeight, _cachedScreenHeight, constrain: false, allowFlip: false))
                    : new Point(PlaceFloatingBarFromHead(head.X, _cachedFloatingBarWidth,
                        _cachedFloatingBarHeadWidth, _cachedScreenWidth, constrain: false, allowFlip: false), head.Y);
                FloatingBarTargetMargin = new Thickness(origin.X, origin.Y, -2000, -200);

                // 拖动过程按 ~120ms 抽样记一行：指针、窗口、工具栏三处真实坐标对不上时，日志里一眼能看出来
                //（以前拖动路径一行日志都没有，"往右又往左"只能靠猜）。
                long traceNow = Environment.TickCount64;
                if (traceNow - _floatingBarDragTraceTick >= 120)
                {
                    _floatingBarDragTraceTick = traceNow;
                    if (IsFloatingBarTraceEnabled)
                    {
                        FloatingBarTrace(
                            $"drag-move ptr=({currentPos.X:F1},{currentPos.Y:F1}) screenPx={(screenPx.HasValue ? $"({screenPx.Value.X:F0},{screenPx.Value.Y:F0})" : "null")} " +
                            FloatingBarGeoSnapshot());
                    }
                }

                // 拖动是纯平移：按指针的屏幕位移直接搬窗口，不做任何量测/布局。
                // 以前这里每个鼠标事件都跑一次完整几何（强制布局 + 重新量取 + SetWindowPos + 重写 Margin），
                // 笔的移动事件到 120~240Hz 时等于每秒几百次布局——那就是拖动卡顿的来源。
                if (!TryMoveFloatingBarWindowWithPointer(screenPx))
                {
                    UpdateFloatingBarWindowGeometry(force: true);
                }
                SaveFloatingBarHeadPosition(head);
                _userHasDraggedFloatingBar = true;

                _popupManager?.MarkNeedsUpdate();

                if (BorderTools.IsOpen) _popupManager?.BringToFront(BorderTools);
                if (BoardBorderToolsPopup.IsOpen) _popupManager?.BringToFront(BoardBorderToolsPopup);
                if (BorderDrawShape.IsOpen) _popupManager?.BringToFront(BorderDrawShape);
                if (BoardBorderDrawShape.IsOpen) _popupManager?.BringToFront(BoardBorderDrawShape);
            }
        }

        /// <summary>
        /// 初始化 Popup 管理器（创建实例、注册 Popup、启动跟随系统）
        /// 在 Window_Loaded 中调用一次
        /// </summary>
        internal void InitializePopupManager()
        {
            try
            {
                _popupManager = new PopupManagerHelper();

                _popupManager.ShouldBeTopmost = () => Settings.Advanced.IsAlwaysOnTop;

                _popupManager.RegisterPopup(BorderTools);
                _popupManager.RegisterPopup(BoardBorderToolsPopup);
                _popupManager.RegisterPopup(BorderDrawShape);
                _popupManager.RegisterPopup(BoardBorderDrawShape);
                _popupManager.RegisterPopup(PenPalette);
                _popupManager.RegisterPopup(BoardPenPalette);
                _popupManager.RegisterPopup(EraserSizePanel);
                _popupManager.RegisterPopup(BoardEraserSizePanel);
                _popupManager.RegisterPopup(BoardImageOptionsPanel);
                _popupManager.RegisterPopup(TwoFingerGestureBorder);
                _popupManager.RegisterPopup(BoardTwoFingerGestureBorder);
                _popupManager.RegisterPopup(BoardRoamingPopup);
                _popupManager.RegisterPopup(BackgroundPalette);
                Controls.TapClickHelper.ConfigurePopupForTouch(BoothPopup);
                if (BoothPopup?.Child != null)
                {
                    SliderTouchHelper.AddTouchSupportToAllSliders(BoothPopup.Child);
                }
                Controls.TapClickHelper.ConfigurePopupForTouch(WhiteboardModeSelectionPopup);
                Controls.TapClickHelper.ConfigurePopupForTouch(InsertToWhiteboardPopup);

                _popupManager.Initialize(this);

                System.Diagnostics.Debug.WriteLine("[PopupManager] Initialized successfully");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PopupManager] Initialize error: {ex.Message}");
            }
        }

        /// <summary>拖动起点的窗口位置 / 指针屏幕坐标（物理像素）；拖动期间只按相对位移平移窗口。</summary>
        private bool _floatingBarDragScreenAnchored;
        private int _floatingBarDragWindowX;
        private int _floatingBarDragWindowY;
        private double _floatingBarDragPointerScreenX;
        private double _floatingBarDragPointerScreenY;

        /// <summary>上一次写 drag-move 日志的时刻（Environment.TickCount64）：拖动过程按 ~120ms 抽样。</summary>
        private long _floatingBarDragTraceTick;

        /// <summary>
        /// 拖动期间只搬窗口：窗口位置 = 拖动起点位置 + 指针相对起点的位移。
        /// 尺寸、内容偏移、量测一概不碰，所以一个鼠标事件只是一次 SetWindowPos。
        /// </summary>
        private bool TryMoveFloatingBarWindowWithPointer(Point? screenPx)
        {
            if (!_floatingBarDragScreenAnchored || !screenPx.HasValue) return false;

            var window = _floatingToolbarWindow;
            if (window == null || !window.IsLoaded) return false;

            int x = _floatingBarDragWindowX + (int)Math.Round(screenPx.Value.X - _floatingBarDragPointerScreenX);
            int y = _floatingBarDragWindowY + (int)Math.Round(screenPx.Value.Y - _floatingBarDragPointerScreenY);
            window.SetBarWindowPosition(x, y);

            // 缓存就是"已提交的窗口矩形"：拖动直接搬了 HWND，这里不跟上的话，
            // 抬手那一帧的冻结路径（RepositionFloatingBarWindowOnly）会拿旧矩形把整条栏拉回起点。
            _floatingBarCachedWindowX = x;
            _floatingBarCachedWindowY = y;
            return true;
        }


        /// <summary>拖动收尾：解掉拖动锚点；若没有进行中的跨度/换边动画则补一次几何对齐。</summary>
        private void EndFloatingBarWindowDragTracking()
        {
            _floatingBarDragScreenAnchored = false;
            if (!ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching)
            {
                ScheduleFloatingBarWindowGeometryUpdate();
            }
        }

        internal void BeginFloatingBarDrag(Point pointer, Point? screenPx = null)
        {
            // 换边裁剪还没播完就又抓起来了：先把裁剪拆掉，否则半途的裁剪会被拖着一走动。
            CancelFloatingBarHeadFlipAnimation();
            // 动画落定后的"夹回屏幕"不能在拖动中途触发：拖动期间位置只听指针的。
            _floatingBarConstrainWhenSettled = false;

            if (isViewboxFloatingBarMarginAnimationRunning)
            {
                ViewboxFloatingBar.BeginAnimation(MarginProperty, null);
                isViewboxFloatingBarMarginAnimationRunning = false;
            }

            // 拖动是直接接管布局位置的交互：先把补偿和弹簧偏移清掉，
            // 否则残留的视觉偏移会和鼠标位移叠加，表现为"拖起来发飘"。
            FlushFloatingBarCenterFollow();
            // 弹簧还在飞（居中吸附 / 落位动画没播完）时，把当前视觉位置就地冻结成布局位置，
            // 而不是瞬间弹回布局终点——那是一按下把手就先跳一段的来源。
            FreezeFloatingBarSpringIntoLayout();
            // 拖动会整体改写落位：上一段补间的不动点作废，抬手落位后由落位代码重新捕获。
            _floatingBarCenterFollowHeadAnchor = double.NaN;

            downPos = pointer;
            // 先刷新尺寸缓存再算抓取偏移：否则头宽还是上一段的旧值，偏移再差半个头宽。
            RefreshFloatingBarSizeCache(true);
            _floatingBarDragOffset = downPos - new Point(GetCurrentFloatingBarHeadLeft(), GetCurrentFloatingBarHeadTop());
            isDragDropInEffect = true;
            GridForFloatingBarDraging.Visibility = Visibility.Visible;

            // 记下窗口此刻的真实位置和指针位置：之后每个移动事件只做一次相对平移。
            _floatingBarDragScreenAnchored = screenPx.HasValue
                && _floatingToolbarWindow != null
                && _floatingToolbarWindow.TryGetBarWindowPositionPx(out _floatingBarDragWindowX, out _floatingBarDragWindowY);
            if (_floatingBarDragScreenAnchored)
            {
                _floatingBarDragPointerScreenX = screenPx.Value.X;
                _floatingBarDragPointerScreenY = screenPx.Value.Y;
            }

            if (IsFloatingBarTraceEnabled)
            {
                FloatingBarTrace(
                    $"drag-begin ptr=({pointer.X:F1},{pointer.Y:F1}) screenPx={(screenPx.HasValue ? $"({screenPx.Value.X:F0},{screenPx.Value.Y:F0})" : "null")} " +
                    $"anchored={_floatingBarDragScreenAnchored} winAnchor=({_floatingBarDragWindowX},{_floatingBarDragWindowY}) " +
                    $"dragOffset=({_floatingBarDragOffset.X:F1},{_floatingBarDragOffset.Y:F1}) " +
                    $"spring=({CurrentFloatingBarSpringOffset.X:F1},{CurrentFloatingBarSpringOffset.Y:F1}) " +
                    FloatingBarGeoSnapshot());
            }
        }

        /// <summary>
        /// 浮动工具栏鼠标释放事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        internal void SymbolIconEmoji_MouseUp(object sender, MouseButtonEventArgs e)
            => EndFloatingBarDrag(e?.GetPosition(null));

        internal void EndFloatingBarDrag(Point? pointer)
        {
            isDragDropInEffect = false;

            var isClick = !pointer.HasValue || (Math.Abs(downPos.X - pointer.Value.X) <= 10 &&
                                               Math.Abs(downPos.Y - pointer.Value.Y) <= 10);

            if (isClick)
            {
                var headPos = IsVerticalToolbar ? GetCurrentFloatingBarHeadTop() : GetCurrentFloatingBarHeadLeft();
                double headExtent = IsVerticalToolbar ? GetFloatingBarHeadScaledHeight() : GetFloatingBarHeadScaledWidth();
                // 动画途中再次点击时，先把当前 RenderTransform 位移原子并入 Margin。
                // 直接 SyncBaseline 会把尚未提交的居中补偿清零，整条工具栏会瞬移半段跨度。
                FlushFloatingBarCenterFollow();
                if (TryGetFloatingBarHeadOwnerAxis(IsVerticalToolbar, out double renderedHeadAxis))
                    headPos = renderedHeadAxis;
                ToolbarRegistry.MotionTrace(
                    $"把手点击 head={headPos:F2} " +
                    $"vertical={IsVerticalToolbar} contentVisible={IsFloatingBarContentVisible()} " +
                    $"speed={Helpers.AnimationSpeed.Multiplier:0.##}x");
                SetFloatingBarAnimationPinnedHead(headPos + headExtent / 2.0);
                if (IsFloatingBarMotionEnabled)
                {
                    ToolbarRegistry.TriggerHeadClickPulse(BorderFloatingBarMoveControls);
                }
                if (IsFloatingBarContentVisible())
                {
                    // 移植自 Inkeys ClearBottomDockCenterForFold：居中态点击收起时把手留在原地，内容折入把手背后。
                    SuspendCenteredModeForHeadCollapse();
                    SetFloatingBarContentVisibility(false);
                    HideAllSelectionHighlights();
                }
                else
                {
                    // 折叠态点击展开前，按未来展开宽度预先校准方向（对齐 Inkeys：折叠也以未来展开宽度评估）：
                    // 此时只有 58×58 拖动把手可见，静默换边 0px 跳动，紧接着内容直接朝屏内扇出。
                    RefreshFloatingBarSizeCache(true);
                    if (ShouldFlipFloatingBarHead(headPos, useExpandedExtentWhenCollapsed: true))
                    {
                        SetFloatingBarHeadPlacement(!FloatingBarHeadAtEnd, suppressHighlightAndGeometry: true);
                        ViewboxFloatingBar.UpdateLayout();
                        RefreshFloatingBarSizeCache(true);
                        SyncFloatingBarCenterFollowBaseline();
                    }

                    SetFloatingBarContentVisibility(true);
                    RefreshFloatingBarHighlightPosition();
                }

                // 动画期间允许溢出屏幕：把手停在原地、内容该伸出去就伸出去，落定后若真越界再柔和拉回屏内
                // （见 Placement.cs 的 ConstrainFloatingBarToScreenAfterSettle）。
                // 关闭动画或没有可动画分段时当场落位。
                if (ToolbarRegistry.IsExtentAnimating)
                    _floatingBarConstrainWhenSettled = true;
                else
                    PlaceFloatingBarAfterHeadToggle(headPos, IsFloatingBarContentVisible(), constrain: true);
            }
            else
            {
                var headPos = IsVerticalToolbar ? GetCurrentFloatingBarHeadTop() : GetCurrentFloatingBarHeadLeft();
                var contentVisible = IsFloatingBarContentVisible();
                bool headAtEndBefore = FloatingBarHeadAtEnd;

                // 单次 400ms 关键帧换边：把手 0px 漂移、零 HWND 挪动（见 MW_FloatingBarHeadFlip.cs）。
                bool flipAnimated = TryStartFloatingBarHeadFlipAnimation(headPos, contentVisible);
                if (IsFloatingBarTraceEnabled)
                {
                    bool atEndAfter = FloatingBarHeadAtEnd;
                    FloatingBarTrace(
                        $"drag-end head={headPos:F1} contentVisible={contentVisible} atEnd={headAtEndBefore}->{atEndAfter} " +
                        $"flip={(flipAnimated ? "animation" : (atEndAfter != headAtEndBefore ? "instant" : "none"))} " +
                        FloatingBarGeoSnapshot());
                }

                if (!flipAnimated)
                {
                    PlaceFloatingBarAfterHeadToggle(
                        headPos,
                        contentVisible);
                    _popupManager?.MarkNeedsUpdate();

                    // 差不多靠近底栏且差不多居中：动画吸附回去，并重新进入居中模式
                    TrySnapFloatingBarToCenteredPosition();
                    SetFloatingBarHighlightPosition(_currentToolMode);

                    FloatingBarTraceSnapshot("drag-end-placed");
                }
            }

            GridForFloatingBarDraging.Visibility = Visibility.Collapsed;

            EndFloatingBarWindowDragTracking();
        }

        #endregion 浮動工具欄的拖動實現

        #region 隱藏子面板和按鈕背景高亮

        /// <summary>
        /// 隐藏形状绘制面板
        /// </summary>
        private void CollapseBorderDrawShape()
        {
            AnimationsHelper.HidePopupWithSlideAndFade(BorderDrawShape);
            AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderDrawShape);
        }

        /// <summary>
        /// 返回 <see cref="HideSubPanels"/> 中已由 <see cref="AnimationsHelper"/> 播放关闭动画的宿主自带弹窗。
        /// 供 <c>CloseAllRegisteredPopups</c> 跳过，避免直接置 IsOpen=false 截断动画。
        /// </summary>
        private HashSet<Popup> GetAnimatedSubPanelPopups()
        {
            return new HashSet<Popup>
            {
                BorderTools,
                BoardBorderToolsPopup,
                PenPalette,
                BoardPenPalette,
                BoardEraserSizePanel,
                EraserSizePanel,
                BorderDrawShape,
                BoardBorderDrawShape,
                BoardImageOptionsPanel,
                TwoFingerGestureBorder,
                BoardTwoFingerGestureBorder,
                BackgroundPalette,
                BoothPopup
            };
        }

        private IEnumerable<Popup> EnumerateSubPanelPopups()
        {
            foreach (var popup in GetAnimatedSubPanelPopups())
                yield return popup;
            yield return BoardRoamingPopup;
        }

        /// <summary>
        /// 外部按下即开始收起菜单，而不是等 MouseUp/Click。
        /// </summary>
        /// <remarks>
        /// 点击落在弹层内容（含 ComboBox 下拉、子菜单）内不收起；
        /// 点在打开菜单的触发按钮上也不提前收起，交给按钮自己的按下/抬起切换逻辑，
        /// 否则会出现「按下先关、抬起又打开」的闪烁。
        /// </remarks>
        internal void DismissSubPanelsOnOutsidePress(object originalSource)
        {
            if (originalSource is not DependencyObject source) return;

            bool anyOpen = false;
            foreach (var popup in EnumerateSubPanelPopups())
            {
                if (popup?.IsOpen == true) { anyOpen = true; break; }
            }
            if (!anyOpen) return;

            if (IsInsidePopupContent(source)) return;

            foreach (var popup in EnumerateSubPanelPopups())
            {
                if (popup?.PlacementTarget is FrameworkElement target && IsDescendantOf(source, target))
                    return;
            }

            HideSubPanels();
        }

        /// <summary>点击源是否位于某个 WPF 弹层（PopupRoot / Popup）的视觉或逻辑树内。</summary>
        private static bool IsInsidePopupContent(DependencyObject source)
        {
            int guard = 0;
            DependencyObject current = source;
            while (current != null && guard++ < 256)
            {
                if (current.GetType().Name == "PopupRoot" || current is Popup) return true;

                current = current is Visual
                    ? (DependencyObject)VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        /// <summary>
        /// HideSubPanels的简化版，立即隐藏所有子面板，无动画效果
        /// </summary>
        private void HideSubPanelsImmediately()
        {
            BorderTools.IsOpen = false;
            BoardBorderToolsPopup.IsOpen = false;
            PenPalette.IsOpen = false;
            BoardPenPalette.IsOpen = false;
            BoardEraserSizePanel.IsOpen = false;
            EraserSizePanel.IsOpen = false;
            HideAllPageListPanelsImmediately();
            BoardImageOptionsPanel.IsOpen = false;
            TwoFingerGestureBorder.IsOpen = false;
            BoardTwoFingerGestureBorder.IsOpen = false;
            BoardRoamingPopup.IsOpen = false;
            // 添加隐藏图形工具的二级菜单面板
            BorderDrawShape.IsOpen = false;
            BoardBorderDrawShape.IsOpen = false;

            BackgroundPalette.IsOpen = false;
            BoothPopup.IsOpen = false;

            // 上面是按名字硬编码的宿主自带面板；插件注册的弹窗不在其中，
            // 统一交给 PopupManagerHelper 兜底关闭，保证点击空白处时行为一致。
            // 本方法是「立即隐藏」语义（窗口切走、自动折叠等），所以插件弹窗也必须瞬间消失；
            // 播放收起动画只会让画面在上层已经消失之后还在空跑一段，纯属浪费。
            _popupManager?.CloseAllRegisteredPopups(animate: false);
        }

        /// <summary>
        ///     <para>
        ///         易嚴定真，這個多功能函數包括了以下的內容：
        ///     </para>
        ///     <list type="number">
        ///         <item>
        ///             隱藏浮動工具欄和白板模式下的"更多功能"面板
        ///         </item>
        ///         <item>
        ///             隱藏白板模式下和浮動工具欄的畫筆調色盤
        ///         </item>
        ///         <item>
        ///             隱藏白板模式下的"清屏"按鈕（已作廢）
        ///         </item>
        ///         <item>
        ///             負責給Settings設置面板做隱藏動畫
        ///         </item>
        ///         <item>
        ///             隱藏白板模式下和浮動工具欄的"手勢"面板
        ///         </item>
        ///         <item>
        ///             當<c>ToggleSwitchDrawShapeBorderAutoHide</c>開啟時，會自動隱藏白板模式下和浮動工具欄的"形狀"面板
        ///         </item>
        ///         <item>
        ///             按需高亮指定的浮動工具欄和白板工具欄中的按鈕，通過param：<paramref name="mode"/> 來指定
        ///         </item>
        ///         <item>
        ///             將浮動工具欄自動居中，通過param：<paramref name="autoAlignCenter"/>
        ///         </item>
        ///     </list>
        /// </summary>
        /// <param name="mode">
        ///     <para>
        ///         按需高亮指定的浮動工具欄和白板工具欄中的按鈕，有下面幾種情況：
        ///     </para>
        ///     <list type="number">
        ///         <item>
        ///             當<c><paramref name="mode"/>==null</c>時，不會執行任何有關操作
        ///         </item>
        ///         <item>
        ///             當<c><paramref name="mode"/>!="clear"</c>時，會先取消高亮所有工具欄按鈕，然後根據下面的情況進行高亮處理
        ///         </item>
        ///         <item>
        ///             當<c><paramref name="mode"/>=="color" || <paramref name="mode"/>=="pen"</c>時，會高亮浮動工具欄和白板工具欄中的"批註"，"筆"按鈕
        ///         </item>
        ///         <item>
        ///             當<c><paramref name="mode"/>=="eraser"</c>時，會高亮白板工具欄中的"橡皮"和浮動工具欄中的"面積擦"按鈕
        ///         </item>
        ///         <item>
        ///             當<c><paramref name="mode"/>=="eraserByStrokes"</c>時，會高亮白板工具欄中的"橡皮"和浮動工具欄中的"墨跡擦"按鈕
        ///         </item>
        ///         <item>
        ///             當<c><paramref name="mode"/>=="select"</c>時，會高亮浮動工具欄和白板工具欄中的"選擇"，"套索選"按鈕
        ///         </item>
        ///     </list>
        /// </param>
        /// <param name="autoAlignCenter">
        ///     是否自動居中浮動工具欄
        /// </param>
        private void ResetFloatingPenButtonIcon(ToolbarImageButton button, int variant)
        {
            if (button == null) return;
            if (!ToolbarRegistry.GetUseRedStyle(button))
                button.Icon.Brush = InkResourceCache.GetBrush(FloatBarForegroundColor);
            button.ClearIconInnerOutline();
            InkResourceCache.SetGeometry(
                button.Icon,
                GetCorrectIcon(GetPenIconType(variant), false));
        }

        private void ResetFloatingPenButtons()
        {
            foreach (var pair in _penToolbarButtons)
                ResetFloatingPenButtonIcon(pair.Value, pair.Key);
            if (_penToolbarButtons.Count == 0)
                ResetFloatingPenButtonIcon(Pen_Icon, 0);
        }

        internal async void HideSubPanels(
            string mode = null,
            bool autoAlignCenter = false,
            bool hidePopups = true)
        {
            mode = NormalizeToolModeForFreeze(mode);

            var boardPen = FindView("board.pen") as BoardToolbarButton;
            var boardHighlighter = FindView("board.highlighter") as BoardToolbarButton;
            var boardLaserPen = FindView("board.laserPen") as BoardToolbarButton;
            var boardEraser = FindView("board.eraser") as BoardToolbarButton;
            var boardStrokeEraser = FindView("board.strokeEraser") as BoardToolbarButton;
            var boardSelect = FindView("board.select") as BoardToolbarButton;
            var boardRoaming = FindView("board.roaming") as BoardToolbarButton;
            var boardShape = FindView("board.shape") as BoardToolbarButton;
            var boardThemeBackground = Application.Current.TryFindResource("FloatingBarBackgroundBrush") as Brush
                ?? Application.Current.TryFindResource("BoardFloatBarBackground") as Brush
                ?? Brushes.Transparent;
            var boardThemeForeground = Application.Current.TryFindResource("FloatingBarForegroundBrush") as Brush
                ?? Application.Current.TryFindResource("FloatBarForeground") as Brush
                ?? Brushes.White;
            var boardThemeAccent = Application.Current.TryFindResource("FloatingBarAccentBrush") as Brush
                ?? InkResourceCache.GetBrush(Color.FromRgb(37, 99, 235));

            if (hidePopups)
            {
                AnimationsHelper.HidePopupWithSlideAndFade(BorderTools);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderToolsPopup);
                AnimationsHelper.HidePopupWithSlideAndFade(PenPalette);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardPenPalette);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardEraserSizePanel);
                AnimationsHelper.HidePopupWithSlideAndFade(EraserSizePanel);
                AnimationsHelper.HidePopupWithSlideAndFade(BorderDrawShape);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderDrawShape);
                HideAllPageListPanels();
                AnimationsHelper.HidePopupWithSlideAndFade(BoardImageOptionsPanel);
                AnimationsHelper.HidePopupWithSlideAndFade(TwoFingerGestureBorder);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardTwoFingerGestureBorder);
                // 漫游弹窗同样走收起动画：硬置 IsOpen 会截断进行中的动画，画面瞬间消失。
                // 「收起完成后又把重新打开的菜单关掉」这类竞态已由进度时钟的方向判定兜住
                // （见 AnimationsHelper.HidePopupWithSlideAndFade 的 HIDE-DONE-SKIPPED 分支）。
                AnimationsHelper.HidePopupWithSlideAndFade(BoardRoamingPopup);

                AnimationsHelper.HidePopupWithSlideAndFade(BackgroundPalette);

                // 视频展台弹窗也属于"子面板"，HideSubPanels 时一并隐藏
                AnimationsHelper.HidePopupWithSlideAndFade(BoothPopup);

                // 上面是按名字硬编码的宿主自带面板；插件注册的弹窗不在其中，
                // 统一交给 PopupManagerHelper 兜底关闭，保证点击空白处时行为一致。
                // 已启动关闭动画的要跳过，否则直接置 IsOpen=false 会截断动画。
                _popupManager?.CloseAllRegisteredPopups(GetAnimatedSubPanelPopups());
            }

            if (mode != null)
            {
                if (mode != "clear")
                {
                    if (Cursor_Icon != null) { if (!ToolbarRegistry.GetUseRedStyle(Cursor_Icon)) Cursor_Icon.Icon.Brush = InkResourceCache.GetBrush(FloatBarForegroundColor); InkResourceCache.SetGeometry(Cursor_Icon.Icon, GetCorrectIcon("cursor", false)); }
                    ResetFloatingPenButtons();
                    if (EraserByStrokes_Icon != null) { if (!ToolbarRegistry.GetUseRedStyle(EraserByStrokes_Icon)) EraserByStrokes_Icon.Icon.Brush = InkResourceCache.GetBrush(FloatBarForegroundColor); InkResourceCache.SetGeometry(EraserByStrokes_Icon.Icon, GetCorrectIcon("eraserStroke", false)); }
                    if (Eraser_Icon != null) { if (!ToolbarRegistry.GetUseRedStyle(Eraser_Icon)) Eraser_Icon.Icon.Brush = InkResourceCache.GetBrush(FloatBarForegroundColor); InkResourceCache.SetGeometry(Eraser_Icon.Icon, GetCorrectIcon("eraserCircle", false)); }
                    if (SymbolIconSelect != null) { if (!ToolbarRegistry.GetUseRedStyle(SymbolIconSelect)) SymbolIconSelect.Icon.Brush = InkResourceCache.GetBrush(FloatBarForegroundColor); InkResourceCache.SetGeometry(SymbolIconSelect.Icon, GetCorrectIcon("lassoSelect", false)); }
                    if (Roaming_Icon != null) { if (!ToolbarRegistry.GetUseRedStyle(Roaming_Icon)) Roaming_Icon.Icon.Brush = InkResourceCache.GetBrush(FloatBarForegroundColor); InkResourceCache.SetGeometry(Roaming_Icon.Icon, GetCorrectIcon("roaming", false)); }

                    bool isDarkThemeForButtons = Settings.Appearance.Theme == 1 ||
                                                 (Settings.Appearance.Theme == 2 && !ThemeHelper.IsSystemThemeLight());
                    if (isDarkThemeForButtons)
                    {
                        if (boardPen != null) { boardPen.Background = Brushes.Transparent; boardPen.IconGeometryDrawing.Brush = boardThemeForeground; boardPen.Foreground = boardThemeForeground; }
                        if (boardHighlighter != null) { boardHighlighter.Background = Brushes.Transparent; boardHighlighter.IconGeometryDrawing.Brush = boardThemeForeground; boardHighlighter.Foreground = boardThemeForeground; }
                        if (boardLaserPen != null) { boardLaserPen.Background = Brushes.Transparent; boardLaserPen.IconGeometryDrawing.Brush = boardThemeForeground; boardLaserPen.Foreground = boardThemeForeground; }
                        if (boardSelect != null) { boardSelect.Background = Brushes.Transparent; boardSelect.IconGeometryDrawing.Brush = boardThemeForeground; boardSelect.Foreground = boardThemeForeground; }
                        if (boardRoaming != null) { boardRoaming.Background = Brushes.Transparent; boardRoaming.IconGeometryDrawing.Brush = boardThemeForeground; boardRoaming.Foreground = boardThemeForeground; }
                        if (boardEraser != null) { boardEraser.Background = Brushes.Transparent; boardEraser.IconGeometryDrawing.Brush = boardThemeForeground; boardEraser.Foreground = boardThemeForeground; }
                        if (boardStrokeEraser != null) { boardStrokeEraser.Background = Brushes.Transparent; boardStrokeEraser.IconGeometryDrawing.Brush = boardThemeForeground; boardStrokeEraser.Foreground = boardThemeForeground; }
                        if (boardShape != null) { boardShape.Background = Brushes.Transparent; boardShape.IconGeometryDrawing.Brush = boardThemeForeground; boardShape.Foreground = boardThemeForeground; }
                    }
                    else
                    {
                        if (boardPen != null) { boardPen.Background = Brushes.Transparent; boardPen.IconGeometryDrawing.Brush = boardThemeForeground; boardPen.Foreground = boardThemeForeground; }
                        if (boardHighlighter != null) { boardHighlighter.Background = Brushes.Transparent; boardHighlighter.IconGeometryDrawing.Brush = boardThemeForeground; boardHighlighter.Foreground = boardThemeForeground; }
                        if (boardLaserPen != null) { boardLaserPen.Background = Brushes.Transparent; boardLaserPen.IconGeometryDrawing.Brush = boardThemeForeground; boardLaserPen.Foreground = boardThemeForeground; }
                        if (boardSelect != null) { boardSelect.Background = Brushes.Transparent; boardSelect.IconGeometryDrawing.Brush = boardThemeForeground; boardSelect.Foreground = boardThemeForeground; }
                        if (boardRoaming != null) { boardRoaming.Background = Brushes.Transparent; boardRoaming.IconGeometryDrawing.Brush = boardThemeForeground; boardRoaming.Foreground = boardThemeForeground; }
                        if (boardEraser != null) { boardEraser.Background = Brushes.Transparent; boardEraser.IconGeometryDrawing.Brush = boardThemeForeground; boardEraser.Foreground = boardThemeForeground; }
                        if (boardStrokeEraser != null) { boardStrokeEraser.Background = Brushes.Transparent; boardStrokeEraser.IconGeometryDrawing.Brush = boardThemeForeground; boardStrokeEraser.Foreground = boardThemeForeground; }
                        if (boardShape != null) { boardShape.Background = Brushes.Transparent; boardShape.IconGeometryDrawing.Brush = boardThemeForeground; boardShape.Foreground = boardThemeForeground; }
                    }
                }

                // 根据主题选择高光颜色
                Color highlightColor;
                bool isDarkTheme = Settings.Appearance.Theme == 1 ||
                                   (Settings.Appearance.Theme == 2 && !ThemeHelper.IsSystemThemeLight());

                if (isDarkTheme)
                {
                    highlightColor = Color.FromRgb(102, 204, 255); // #66ccff for dark theme
                }
                else
                {
                    highlightColor = Color.FromRgb(30, 58, 138); // Keep current color for light theme
                }

                switch (mode)
                {
                    case "pen":
                    case "color":
                        {
                            var activePenButton = GetPenToolbarButton(penType);
                            if (activePenButton != null)
                            {
                                Pen_Icon = activePenButton;
                                if (PenPalette != null)
                                    PenPalette.PlacementTarget = activePenButton;
                            }
                            if (activePenButton != null && activePenButton.Icon != null)
                            {
                                if (!ToolbarRegistry.GetUseRedStyle(activePenButton))
                                {
                                    if (Settings.Appearance.ShowPenColorOnFloatingBarIcon && penType == 0)
                                        activePenButton.Icon.Brush = InkResourceCache.GetBrush(inkCanvas.DefaultDrawingAttributes.Color);
                                    else
                                        activePenButton.Icon.Brush = InkResourceCache.GetBrush(highlightColor);
                                }
                                InkResourceCache.SetGeometry(
                                    activePenButton.Icon,
                                    GetCorrectIcon(GetPenIconType(penType), true));
                                // 几何更新后再应用描边，确保描边跟随当前图标几何
                                if (Settings.Appearance.ShowPenColorOnFloatingBarIcon && penType == 0)
                                    ApplyPenIconOutlineForContrast();
                                else
                                    activePenButton.ClearIconInnerOutline();
                            }
                            var activeBoardPen = GetBoardPenToolbarButton(penType);
                            if (activeBoardPen != null)
                            {
                                activeBoardPen.Background = boardThemeAccent;
                                activeBoardPen.IconGeometryDrawing.Brush = Brushes.White;
                                activeBoardPen.Foreground = Brushes.White;
                            }

                            SetFloatingBarHighlightPosition("pen");
                            break;
                        }
                    case "eraser":
                        {
                            if (Eraser_Icon != null && Eraser_Icon.Icon != null)
                            {
                                if (!ToolbarRegistry.GetUseRedStyle(Eraser_Icon))
                                    Eraser_Icon.Icon.Brush = InkResourceCache.GetBrush(highlightColor);
                                InkResourceCache.SetGeometry(Eraser_Icon.Icon, GetCorrectIcon("eraserCircle", true));
                            }
                            if (boardEraser != null)
                            {
                                boardEraser.Background = boardThemeAccent;
                                boardEraser.IconGeometryDrawing.Brush = Brushes.White;
                                boardEraser.Foreground = Brushes.White;
                            }

                            SetFloatingBarHighlightPosition("eraser");
                            break;
                        }
                    case "eraserByStrokes":
                        {
                            var integratedEraser = Eraser_Icon != null
                                                   && ToolGroupViewProperties.GetIntegratedEraser(Eraser_Icon);
                            var floatingStrokeEraser = integratedEraser ? Eraser_Icon : EraserByStrokes_Icon;
                            if (floatingStrokeEraser != null && floatingStrokeEraser.Icon != null)
                            {
                                if (!ToolbarRegistry.GetUseRedStyle(floatingStrokeEraser))
                                    floatingStrokeEraser.Icon.Brush = InkResourceCache.GetBrush(highlightColor);
                                InkResourceCache.SetGeometry(
                                    floatingStrokeEraser.Icon,
                                    GetCorrectIcon(integratedEraser ? "eraserCircle" : "eraserStroke", true));
                            }
                            var integratedBoardEraser = boardEraser != null
                                                        && ToolGroupViewProperties.GetIntegratedEraser(boardEraser);
                            var boardStrokeTarget = integratedBoardEraser ? boardEraser : boardStrokeEraser;
                            if (boardStrokeTarget != null)
                            {
                                boardStrokeTarget.Background = boardThemeAccent;
                                boardStrokeTarget.IconGeometryDrawing.Brush = Brushes.White;
                                boardStrokeTarget.Foreground = Brushes.White;
                            }

                            SetFloatingBarHighlightPosition("eraserByStrokes");
                            break;
                        }
                    case "select":
                        {
                            if (SymbolIconSelect != null && SymbolIconSelect.Icon != null)
                            {
                                if (!ToolbarRegistry.GetUseRedStyle(SymbolIconSelect))
                                    SymbolIconSelect.Icon.Brush = InkResourceCache.GetBrush(highlightColor);
                                InkResourceCache.SetGeometry(SymbolIconSelect.Icon, GetCorrectIcon("lassoSelect", true));
                            }
                            if (boardSelect != null)
                            {
                                boardSelect.Background = boardThemeAccent;
                                boardSelect.IconGeometryDrawing.Brush = Brushes.White;
                                boardSelect.Foreground = Brushes.White;
                            }

                            SetFloatingBarHighlightPosition("select");
                            break;
                        }
                    case "roaming":
                        {
                            if (Roaming_Icon != null && Roaming_Icon.Icon != null)
                            {
                                if (!ToolbarRegistry.GetUseRedStyle(Roaming_Icon))
                                    Roaming_Icon.Icon.Brush = InkResourceCache.GetBrush(highlightColor);
                                InkResourceCache.SetGeometry(Roaming_Icon.Icon, GetCorrectIcon("roaming", true));
                            }
                            if (boardRoaming != null)
                            {
                                boardRoaming.Background = boardThemeAccent;
                                boardRoaming.IconGeometryDrawing.Brush = Brushes.White;
                                boardRoaming.Foreground = Brushes.White;
                            }

                            SetFloatingBarHighlightPosition("roaming");
                            break;
                        }
                    case "cursor":
                        {
                            if (Cursor_Icon != null && Cursor_Icon.Icon != null)
                            {
                                if (!ToolbarRegistry.GetUseRedStyle(Cursor_Icon))
                                    Cursor_Icon.Icon.Brush = InkResourceCache.GetBrush(highlightColor);
                                InkResourceCache.SetGeometry(Cursor_Icon.Icon, GetCorrectIcon("cursor", true));
                            }
                            bool isDarkThemeForCursor = Settings.Appearance.Theme == 1 ||
                                                        (Settings.Appearance.Theme == 2 && !ThemeHelper.IsSystemThemeLight());
                            if (isDarkThemeForCursor)
                            {
                                if (boardPen != null) { boardPen.Background = Brushes.Transparent; boardPen.IconGeometryDrawing.Brush = boardThemeForeground; boardPen.Foreground = boardThemeForeground; }
                                if (boardHighlighter != null) { boardHighlighter.Background = Brushes.Transparent; boardHighlighter.IconGeometryDrawing.Brush = boardThemeForeground; boardHighlighter.Foreground = boardThemeForeground; }
                                if (boardLaserPen != null) { boardLaserPen.Background = Brushes.Transparent; boardLaserPen.IconGeometryDrawing.Brush = boardThemeForeground; boardLaserPen.Foreground = boardThemeForeground; }
                                if (boardEraser != null) { boardEraser.Background = Brushes.Transparent; boardEraser.IconGeometryDrawing.Brush = boardThemeForeground; boardEraser.Foreground = boardThemeForeground; }
                                if (boardStrokeEraser != null) { boardStrokeEraser.Background = Brushes.Transparent; boardStrokeEraser.IconGeometryDrawing.Brush = boardThemeForeground; boardStrokeEraser.Foreground = boardThemeForeground; }
                                if (boardShape != null) { boardShape.Background = Brushes.Transparent; boardShape.IconGeometryDrawing.Brush = boardThemeForeground; boardShape.Foreground = boardThemeForeground; }
                                if (boardSelect != null) { boardSelect.Background = Brushes.Transparent; boardSelect.IconGeometryDrawing.Brush = boardThemeForeground; boardSelect.Foreground = boardThemeForeground; }
                                if (boardRoaming != null) { boardRoaming.Background = Brushes.Transparent; boardRoaming.IconGeometryDrawing.Brush = boardThemeForeground; boardRoaming.Foreground = boardThemeForeground; }
                                if (Roaming_Icon != null) { if (!ToolbarRegistry.GetUseRedStyle(Roaming_Icon)) Roaming_Icon.Icon.Brush = InkResourceCache.GetBrush(FloatBarForegroundColor); InkResourceCache.SetGeometry(Roaming_Icon.Icon, GetCorrectIcon("roaming", false)); }

                                if (BoardInkFreezeBtn != null)
                                {
                                    BoardInkFreezeBtn.Background = Brushes.Transparent;
                                    BoardInkFreezeBtn.IconBrush = boardThemeForeground;
                                    BoardInkFreezeBtn.Foreground = boardThemeForeground;
                                }
                            }
                            else
                            {
                                if (boardPen != null) { boardPen.Background = Brushes.Transparent; boardPen.IconGeometryDrawing.Brush = boardThemeForeground; boardPen.Foreground = boardThemeForeground; }
                                if (boardHighlighter != null) { boardHighlighter.Background = Brushes.Transparent; boardHighlighter.IconGeometryDrawing.Brush = boardThemeForeground; boardHighlighter.Foreground = boardThemeForeground; }
                                if (boardLaserPen != null) { boardLaserPen.Background = Brushes.Transparent; boardLaserPen.IconGeometryDrawing.Brush = boardThemeForeground; boardLaserPen.Foreground = boardThemeForeground; }
                                if (boardEraser != null) { boardEraser.Background = Brushes.Transparent; boardEraser.IconGeometryDrawing.Brush = boardThemeForeground; boardEraser.Foreground = boardThemeForeground; }
                                if (boardStrokeEraser != null) { boardStrokeEraser.Background = Brushes.Transparent; boardStrokeEraser.IconGeometryDrawing.Brush = boardThemeForeground; boardStrokeEraser.Foreground = boardThemeForeground; }
                                if (boardShape != null) { boardShape.Background = Brushes.Transparent; boardShape.IconGeometryDrawing.Brush = boardThemeForeground; boardShape.Foreground = boardThemeForeground; }
                                if (boardSelect != null) { boardSelect.Background = Brushes.Transparent; boardSelect.IconGeometryDrawing.Brush = boardThemeForeground; boardSelect.Foreground = boardThemeForeground; }
                                if (boardRoaming != null) { boardRoaming.Background = Brushes.Transparent; boardRoaming.IconGeometryDrawing.Brush = boardThemeForeground; boardRoaming.Foreground = boardThemeForeground; }
                                if (Roaming_Icon != null) { if (!ToolbarRegistry.GetUseRedStyle(Roaming_Icon)) Roaming_Icon.Icon.Brush = InkResourceCache.GetBrush(FloatBarForegroundColor); InkResourceCache.SetGeometry(Roaming_Icon.Icon, GetCorrectIcon("roaming", false)); }

                                if (BoardInkFreezeBtn != null)
                                {
                                    BoardInkFreezeBtn.Background = Brushes.Transparent;
                                    BoardInkFreezeBtn.IconBrush = boardThemeForeground;
                                    BoardInkFreezeBtn.Foreground = boardThemeForeground;
                                }
                            }

                            SetFloatingBarHighlightPosition("cursor");
                            break;
                        }
                    case "shape":
                        {
                            if (boardShape != null)
                            {
                                boardShape.Background = boardThemeAccent;
                                boardShape.IconGeometryDrawing.Brush = Brushes.White;
                                boardShape.Foreground = Brushes.White;
                            }
                            SetFloatingBarHighlightPosition("shape");
                            break;
                        }
                }


                // 折叠态不做居中：工具栏在屏幕外，居中既无意义，又会把折叠位置覆盖成
                // 展开位（isFloatingBarFolded 仍为 true，于是工具栏可见但隐藏按钮点不动）。
                // 退出白板时会连续触发多次切工具/隐藏面板，每次都调到这里，
                // 最后那次居中会把刚恢复的收纳覆盖掉。
                if (autoAlignCenter) // 控制居中
                {
                    // 工具栏正在播放跨度/换边动画时，居中跟随已逐帧保中心并在落定原子提交，
                    // 绝不能在 50ms 后异步调 ShowFloatingBar 打断动画造成跳闪。
                    if (!ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching
                        && !isFloatingBarFolded && !isDragDropInEffect)
                    {
                        var placement = IsInPPTPresentationMode
                            ? FloatingBarPlacement.PptExpanded
                            : Topmost
                                ? FloatingBarPlacement.DesktopExpanded
                                : FloatingBarPlacement.FullScreenExpanded;

                        // 组件显隐过渡期间宽度还在变化：此时居中会按中间宽度计算，
                        // 切回工具后工具栏就横向偏一截（PPT 底部居中尤其明显，约半个组件宽）。
                        // 等宽度稳定后再落位，避免把过渡中的中间态当成最终宽度。
                        await WaitForFloatingBarWidthStableAsync();
                        if (!ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching
                            && !isFloatingBarFolded && !isDragDropInEffect)
                        {
                            ShowFloatingBar(placement);
                        }
                    }
                }
            }

            await Task.Delay(150);
            isHidingSubPanelsWhenInking = false;
        }

        /// <summary>
        /// 等浮动工具栏组件显隐过渡结束。
        /// 工具切换会改变可见组件集合，过渡期间 ActualWidth 是中间值；
        /// 若此刻按该宽度居中，最终工具栏会横向偏移约一个组件宽度的一半。
        /// 过渡时长由 <see cref="ToolbarRegistry.ToolbarItemShowDurationMs"/> 固定，
        /// 等一个动画时长即可，不再逐帧轮询宽度。
        /// </summary>
        private async Task WaitForFloatingBarWidthStableAsync()
        {
            if (Settings?.Appearance?.DisableToolbarAnimation == true)
                return;

            await Task.Delay(ToolbarRegistry.ToolbarItemShowDurationMs + 16);
        }

        #endregion

        #region 撤銷重做按鈕

        /// <summary>
        /// 撤销按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        internal void SymbolIconUndo_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("撤销冻结页面内容")) return;
            if (!IsUndoEnabled) return;
            BtnUndo_Click(null, null);
            HideSubPanels();
        }

        /// <summary>
        /// 重做按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        internal void SymbolIconRedo_MouseUp(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("重做冻结页面内容")) return;
            if (!IsRedoEnabled) return;
            BtnRedo_Click(null, null);
            HideSubPanels();
        }

        #endregion

        #region 白板按鈕和退出白板模式按鈕

        /// <summary>
        /// 是否正在显示或隐藏黑板
        /// </summary>
        private bool isDisplayingOrHidingBlackboard;
        private bool _modeTransitionInputGuardActive;
        private long _modeTransitionInputGuardStartedTick;
        private DispatcherTimer _modeTransitionInputGuardTimer;
        private bool _modeTransitionToolStateRestorePending;
        private int _modeTransitionToolMutationDepth;

        private bool IsModeTransitionToolMutationBlocked =>
            _modeTransitionInputGuardActive && _modeTransitionToolMutationDepth == 0;

        private sealed class ModeTransitionToolMutationScope : IDisposable
        {
            private MainWindow _owner;

            public ModeTransitionToolMutationScope(MainWindow owner)
            {
                _owner = owner;
                _owner._modeTransitionToolMutationDepth++;
            }

            public void Dispose()
            {
                var owner = _owner;
                if (owner == null) return;
                _owner = null;
                owner._modeTransitionToolMutationDepth = Math.Max(
                    0, owner._modeTransitionToolMutationDepth - 1);
            }
        }

        private IDisposable BeginModeTransitionToolMutationScope()
            => new ModeTransitionToolMutationScope(this);

        /// <summary>
        /// 白板/桌面切换时阻止旧模式残留的按下事件继续进入画布。
        /// 切换期间 WPF 与 RawInput 两套输入都必须被截断；收尾时按目标模式槽做最终工具恢复。
        /// </summary>
        private void BeginModeTransitionInputGuard()
        {
            if (_modeTransitionInputGuardActive) return;

            _modeTransitionInputGuardActive = true;
            _modeTransitionInputGuardStartedTick = Environment.TickCount64;
            _modeTransitionToolStateRestorePending = true;

            try { AbortAllActiveTouchInputs(); } catch (Exception ex) { Debug.WriteLine(ex); }
            try { CancelAllRawMouseStrokes(); } catch (Exception ex) { Debug.WriteLine(ex); }
            try { TouchSuite.RawInput.RawMouseInput.ResetButtons(); } catch (Exception ex) { Debug.WriteLine(ex); }
            try { inkCanvas?.ReleaseAllTouchCaptures(); } catch (Exception ex) { Debug.WriteLine(ex); }
            try { inkCanvas?.ReleaseStylusCapture(); } catch (Exception ex) { Debug.WriteLine(ex); }
            try { inkCanvas?.ReleaseMouseCapture(); } catch (Exception ex) { Debug.WriteLine(ex); }

            if (_modeTransitionInputGuardTimer == null)
            {
                _modeTransitionInputGuardTimer = new DispatcherTimer(DispatcherPriority.Input)
                {
                    Interval = TimeSpan.FromMilliseconds(120)
                };
                _modeTransitionInputGuardTimer.Tick += (_, _) =>
                    TryCompleteModeTransitionInputGuard(force: false);
            }

            _modeTransitionInputGuardTimer.Start();
        }

        private void SuppressCanvasInputDuringModeTransition(RoutedEventArgs e)
        {
            if (!_modeTransitionInputGuardActive) return;
            e.Handled = true;
        }

        private void TryCompleteModeTransitionInputGuard(bool force)
        {
            if (!_modeTransitionInputGuardActive)
            {
                _modeTransitionInputGuardTimer?.Stop();
                return;
            }

            bool busy = CountActiveCanvasRawContacts() > 0
                        || _rawGestureActive
                        || (inkCanvas?.IsStylusCaptured ?? false)
                        || Helpers.GlobalTouchInput.HasAnyActiveContact()
                        || dec.Count > 0;
            long ageMs = Environment.TickCount64 - _modeTransitionInputGuardStartedTick;
            if (!force && ageMs < 300) return;
            if (!force && busy && ageMs < 1200) return;

            _modeTransitionInputGuardActive = false;
            _modeTransitionInputGuardTimer?.Stop();

            if (_modeTransitionToolStateRestorePending)
            {
                _modeTransitionToolStateRestorePending = false;
                _toolStateRestoreWaitingForIdle = false;
                QueueToolStateRestore();
            }
        }

        /// <summary>
        /// 进入白板后的程序性切笔是否需要抑制一次笔设置弹窗。
        /// </summary>
        private bool suppressNextPenPaletteOpen;

        private static int _toolbarTraceSequence;

        /// <summary>
        /// 诊断用：记录浮动工具栏批注形态相关的工具模式、编辑模式与调用栈。
        /// 复现问题后在本机 Logs/Log.txt 搜索 [ToolbarTrace]，即可定位是哪条路径改了状态。
        /// </summary>
        internal void TraceToolbarMode(string tag)
        {
            try
            {
                var frames = new StackTrace(1, false).GetFrames();
                var callers = frames == null
                    ? string.Empty
                    : string.Join(" <- ", frames
                        .Take(8)
                        .Select(frame =>
                        {
                            var method = frame.GetMethod();
                            if (method == null) return "?";
                            var typeName = method.DeclaringType?.Name ?? "?";
                            return typeName + "." + method.Name;
                        }));

                var sequence = Interlocked.Increment(ref _toolbarTraceSequence);
                LogHelper.WriteLogToFile(
                    $"[ToolbarTrace] #{sequence} {tag} mode={_currentToolMode} annotating={IsAnnotating} " +
                    $"editing={inkCanvas?.EditingMode} currentMode={currentMode} ppt={IsInPPTPresentationMode} " +
                    $"booth={_isVideoPresenterSpecialMode} callers={callers}",
                    // 默认日志等级是 Trace，Info 会被过滤；用 Trace 保证落盘且不淹没 Warning
                    LogHelper.LogType.Trace);
            }
            catch
            {
                // 诊断日志绝不能影响 UI 线程
            }
        }

        /// <summary>
        /// 白板按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        internal void ImageBlackboard_MouseUp(object sender, MouseButtonEventArgs e)
        {

            LeftUnFoldButtonQuickPanel.Visibility = Visibility.Collapsed;
            RightUnFoldButtonQuickPanel.Visibility = Visibility.Collapsed;
            if (isDisplayingOrHidingBlackboard || _modeTransitionInputGuardActive) return;
            isDisplayingOrHidingBlackboard = true;
            BeginModeTransitionInputGuard();
            using var modeTransitionToolMutation = BeginModeTransitionToolMutationScope();
            TraceToolbarMode("ImageBlackboard begin");

            // 必须在进入白板的副作用之前记录来源。从桌面首次进白板时，
            // BtnHideInkCanvas_Click 会先把画布切成可见批注态；退出时再看当前状态会误判。
            bool wasAnnotationCanvasActiveBeforeBoard = currentMode == 0
                ? IsAnnotationCanvasActive
                : _wasAnnotationCanvasActiveBeforeBoard;
            if (currentMode == 0)
            {
                _wasAnnotationCanvasActiveBeforeBoard = wasAnnotationCanvasActiveBeforeBoard;
                _hasAnnotationStateBeforeBoard = true;
            }

            // 退出白板时整段切换都关闭工具栏显隐动画：工具会从白板笔切回桌面工具，
            // 不关闭的话用户会看到“批注布局→鼠标布局”的组件收起动画。
            bool exitingBoard = currentMode != 0;
            if (exitingBoard)
                BeginToolbarVisibilityAnimationSuppress();

            // 本方法开头会先展开工具栏，因此必须在展开之前记录进入前的形态，
            // 退出白板时才能原样恢复（收纳的还收纳、展开的还展开）。
            if (currentMode == 0)
            {
                _floatingBarFoldedBeforeBoard = isFloatingBarFolded;
                _hasFloatingBarStateBeforeBoard = true;
            }

            // 只在进入白板时展开工具栏。退出白板时不能展开：UnFoldFloatingBar 是异步的，
            // 它的续延（写 isFloatingBarFolded=false、按展开位做 MarginAnimation）会排在
            // SwitchBackground 恢复收纳之后执行，把刚恢复好的收纳态又改回展开态——
            // 日志里表现为"退出白板后 20ms 又出现一次 浮动栏已展开"。
            if (currentMode == 0)
            {
                _ = UnFoldFloatingBarByCode();
            }

            if (currentMode == 0)
            {
                LeftBottomPanelForPPTNavigation.Visibility = Visibility.Collapsed;
                RightBottomPanelForPPTNavigation.Visibility = Visibility.Collapsed;
                LeftSidePanelForPPTNavigation.Visibility = Visibility.Collapsed;
                RightSidePanelForPPTNavigation.Visibility = Visibility.Collapsed;
                //進入黑板

                /*
                if (Not_Enter_Blackboard_fir_Mouse_Click) {// BUG-Fixed_tmp：程序启动后直接进入白板会导致后续撤销功能、退出白板无法恢复墨迹
                    BtnColorRed_Click(BorderPenColorRed, null);
                    await Task.Delay(200);
                    SimulateMouseClick.SimulateMouseClickAtTopLeft();
                    await Task.Delay(10);
                    Not_Enter_Blackboard_fir_Mouse_Click = false;
                }
                */
                // 进入黑板会把工具栏切到白板形态（宽度会变），
                // 等布局把新宽度算进去再落位；用优先级排队代替 Thread.Sleep 猜时间。
                _ = Dispatcher.InvokeAsync(() => ShowFloatingBar(FloatingBarPlacement.FullScreenExpanded),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                HideSubPanels();

                if (GridTransparencyFakeBackground.Background == Brushes.Transparent)
                {
                    if (currentMode == 1)
                    {
                        currentMode = 0;
                        AutomationBootstrap.Monitor?.NotifyInternalStateChanged();
                        GridBackgroundCover.Visibility = Visibility.Collapsed;
                        AnimationsHelper.HideWithSlideAndFade(BlackboardLeftSide);
                        AnimationsHelper.HideWithSlideAndFade(BlackboardCenterSide);
                        AnimationsHelper.HideWithSlideAndFade(BlackboardRightSide);
                    }

                    BtnHideInkCanvas_Click(null, null);
                }

                if (Settings.Appearance.EnableTimeDisplayInWhiteboardMode)
                {
                    WaterMarkTime.Visibility = Visibility.Visible;
                    WaterMarkDate.Visibility = Visibility.Visible;
                }
                else
                {
                    WaterMarkTime.Visibility = Visibility.Collapsed;
                    WaterMarkDate.Visibility = Visibility.Collapsed;
                }

                if (Settings.Appearance.EnableChickenSoupInWhiteboardMode)
                {
                    ApplyChickenSoupPosition();
                    BlackBoardWaterMark.Visibility = Visibility.Visible;
                }
                else
                {
                    BlackBoardWaterMark.Visibility = Visibility.Collapsed;
                }

                _ = UpdateChickenSoupTextAsync().ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        try
                        {
                            LogHelper.WriteLogToFile($"进入白板模式时更新名言失败: {t.Exception?.GetBaseException().Message}", LogHelper.LogType.Warning);
                        }
                        catch
                        {
                        }
                        if (Settings.Appearance.EnableChickenSoupInWhiteboardMode && Settings.Appearance.ChickenSoupSource != 3)
                        {
                            try
                            {
                                if (Settings.Appearance.ChickenSoupSource == 0)
                                {
                                    int randChickenSoupIndex = new Random().Next(ChickenSoup.OSUPlayerYuLu.Length);
                                    BlackBoardWaterMark.Text = ChickenSoup.OSUPlayerYuLu[randChickenSoupIndex];
                                }
                                else if (Settings.Appearance.ChickenSoupSource == 1)
                                {
                                    int randChickenSoupIndex = new Random().Next(ChickenSoup.MingYanJingJu.Length);
                                    BlackBoardWaterMark.Text = ChickenSoup.MingYanJingJu[randChickenSoupIndex];
                                }
                                else if (Settings.Appearance.ChickenSoupSource == 2)
                                {
                                    int randChickenSoupIndex = new Random().Next(ChickenSoup.GaoKaoPhrases.Length);
                                    BlackBoardWaterMark.Text = ChickenSoup.GaoKaoPhrases[randChickenSoupIndex];
                                }
                                else if (Settings.Appearance.ChickenSoupSource == 4)
                                {
                                    int randChickenSoupIndex = new Random().Next(ChickenSoup.PhigrosTips.Length);
                                    BlackBoardWaterMark.Text = ChickenSoup.PhigrosTips[randChickenSoupIndex];
                                }
                            }
                            catch
                            {
                                BlackBoardWaterMark.Visibility = Visibility.Collapsed;
                            }
                        }
                        else if (Settings.Appearance.EnableChickenSoupInWhiteboardMode && Settings.Appearance.ChickenSoupSource == 3)
                        {
                            BlackBoardWaterMark.Text = Properties.MainWindowStrings.Main_Hitokoto_Unavailable;
                        }
                    }
                }, TaskScheduler.FromCurrentSynchronizationContext());
                StartChickenSoupAutoRotation();
                StartWhiteboardTipsAutoHide();

                if (Settings.Canvas.UsingWhiteboard)
                {
                    ICCWaterMarkDark.Visibility = Visibility.Visible;
                    ICCWaterMarkWhite.Visibility = Visibility.Collapsed;
                }
                else
                {
                    ICCWaterMarkWhite.Visibility = Visibility.Visible;
                    ICCWaterMarkDark.Visibility = Visibility.Collapsed;
                }

                ViewboxFloatingBar.Visibility = Visibility.Collapsed;
            }
            else
            {
                //关闭黑板
                PauseAllCanvasMediaPlayback();
                HideSubPanelsImmediately();

                // 翻页条在 SwitchBackground 切回屏幕模式后统一恢复。

                if (Settings.Automation.IsAutoSaveScreenshotAtClear &&
                    inkCanvas.Strokes.Count > Settings.Automation.MinimumAutomationStrokeNumber) CaptureAndEnqueueScreenshotSave(true);

                // 这里不再延时把工具栏展开：展开动作由 SwitchBackground 收尾统一处理，
                // 否则会出现"先显示工具栏、再收进侧边栏"的两段式。

                string currentMode = GetCurrentSelectedMode();
                if (currentMode != "pen" && currentMode != "color")
                {
                    // 退出白板是程序内部的状态同步，不应触发笔设置弹窗。
                    TraceToolbarMode("whiteboard exit before forced pen");
                    suppressNextPenPaletteOpen = true;
                    PenIcon_Click(null, null);
                }

                StopChickenSoupAutoRotation();
                StopWhiteboardTipsAutoHide();
                WaterMarkTime.Visibility = Visibility.Collapsed;
                WaterMarkDate.Visibility = Visibility.Collapsed;
                BlackBoardWaterMark.Visibility = Visibility.Collapsed;
                ICCWaterMarkDark.Visibility = Visibility.Collapsed;
                ICCWaterMarkWhite.Visibility = Visibility.Collapsed;

                // 工具栏形态统一由 SwitchBackground 收尾恢复，这里不再抢先显示。
            }

            TraceToolbarMode("ImageBlackboard before SwitchBackground");
            SwitchBackground(null, null);
            TraceToolbarMode("ImageBlackboard after SwitchBackground");

            if (currentMode == 0)
            {
                // 根据当前编辑模式正确设置工具模式和高光位置
                if (inkCanvas.EditingMode == InkCanvasEditingMode.None)
                {
                    UpdateCurrentToolMode("cursor");
                    SetFloatingBarHighlightPosition("cursor");
                }
                else if (inkCanvas.EditingMode == InkCanvasEditingMode.Ink)
                {
                    UpdateCurrentToolMode("pen");
                    SetFloatingBarHighlightPosition("pen");
                }
                else if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint)
                {
                    UpdateCurrentToolMode("eraser");
                    SetFloatingBarHighlightPosition("eraser");
                }
                else if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
                {
                    UpdateCurrentToolMode("eraserByStrokes");
                    SetFloatingBarHighlightPosition("eraserByStrokes");
                }
                else if (inkCanvas.EditingMode == InkCanvasEditingMode.Select)
                {
                    UpdateCurrentToolMode("select");
                    SetFloatingBarHighlightPosition("select");
                }
            }

            if (currentMode == 0 &&
                !wasAnnotationCanvasActiveBeforeBoard &&
                inkCanvas.Strokes.Count == 0 &&
                !IsInPPTPresentationMode)
                CursorIcon_Click(null, null);

            new Thread(() =>
            {
                Thread.Sleep(200);
                Application.Current.Dispatcher.Invoke(() =>
                {
                    isDisplayingOrHidingBlackboard = false;
                    TryCompleteModeTransitionInputGuard(force: false);
                });
            }).Start();

            SwitchToDefaultPen(null, null);
            CheckColorTheme(true);

            // 进入白板模式后刷新页码按钮状态：启动时硬编码的禁用色不随主题切换，
            // 需要在此用当前主题的 IconForeground 重新计算上一页按钮的灰色画刷，否则深色主题下图标不可见
            if (currentMode != 0)
            {
                UpdateIndexInfoDisplay();

                // 进入白板时保留用户当前的工具（鼠标/橡皮/框选等），不要强行切到笔，
                // 否则浮动工具栏会在进入白板后无故进入批注形态。原生湿墨迹管线以
                // _currentToolMode 为唯一依据，这里只同步一次管线，保证从批注状态进入白板时
                // 笔输入仍走 Ink 路径。
                SetFloatingBarHighlightPosition(_currentToolMode);
                SyncWinRTInkPipelineWithLogicalTool();
                TraceToolbarMode("whiteboard entry after tool sync");
            }

            // 退出白板收尾：走到这里时 SwitchToDefaultPen / CheckColorTheme 等可能改写浮动栏位置的
            // 同步动作都已执行完。这里无条件重设一次折叠位（幂等）——不要用"是否已在屏幕外"来判断：
            // IsFloatingBarUiAbsentFromScreens 在 Visibility != Visible 时直接返回 true，
            // 自检会在位置实际仍在屏幕内时误判通过，工具栏就留在屏幕上且隐藏按钮点不动。
            if (currentMode == 0 && isFloatingBarFolded)
            {
                ViewboxFloatingBar.UpdateLayout();
                RestoreFoldedAppearance();
            }

            // 退出白板：在同一个 UI 操作内直接落定桌面模式的工具状态，
            // 让浮动栏一次性呈现桌面/鼠标布局，不再出现批注→鼠标的过渡。
            if (exitingBoard)
            {
                try
                {
                    ApplyToolState(0);
                    ApplyModeEntryToolDefault();
                }
                finally
                {
                    EndToolbarVisibilityAnimationSuppress();
                }
            }

            // 白板与桌面各自保存手势设置，但多指书写的触摸采集只有一套运行时状态：
            // 切换后必须按新模式重建，否则要手动关开一次手势开关才恢复。
            SyncMultiTouchModeWithCurrentMode();

            TraceToolbarMode("ImageBlackboard end");

            if (currentMode == 0)
                ClearAnnotationStateBeforeBoard();
        }

        #endregion
        /// <summary>
        /// 光标图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        private async void SymbolIconCursor_Click(object sender, RoutedEventArgs e)
        {
            if (currentMode != 0)
            {
                ImageBlackboard_MouseUp(null, null);
            }
            else
            {
                BtnHideInkCanvas_Click(null, null);

                if (IsInPPTPresentationMode)
                {
                    // 等一次布局（切换画布可见性会改变工具栏宽度），再落位，
                    // 不用固定延时去猜。
                    await Dispatcher.InvokeAsync(() => ShowFloatingBar(FloatingBarPlacement.PptExpanded),
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
        }

        #region 清空畫布按鈕

        /// <summary>
        /// 清空画布按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        internal void SymbolIconDelete_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryPresentationAnnotationCommand("clear")) return;
            if (TryBlockFrozenPageMutation("清除冻结页面内容")) return;
            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            bool hasStrokes = selectedStrokes != null && selectedStrokes.Count > 0;
            bool hasElements = _selectedElements != null && _selectedElements.Count > 0;

            if (hasStrokes || hasElements)
            {
                if (hasStrokes)
                {
                    timeMachine.CommitStrokeEraseHistory(selectedStrokes);
                    inkCanvas.Strokes.Remove(selectedStrokes);
                }

                if (hasElements)
                {
                    var elementsToDelete = _selectedElements.ToList();
                    foreach (var elem in elementsToDelete)
                    {
                        if (elem is CanvasMediaControl mediaControl)
                        {
                            mediaControl.PausePlayback();
                        }
                        if (inkCanvas.Children.Contains(elem))
                        {
                            timeMachine.CommitElementRemoveHistory(elem);
                            inkCanvas.Children.Remove(elem);
                        }
                    }
                    _selectedElements.Clear();
                }

                ClearAllSelection();
            }
            else if (inkCanvas.Strokes.Count > 0 || HasSecAgentSceneElementsOnCanvas())
            {
                if (Settings.Automation.IsAutoSaveScreenshotAtClear &&
                    inkCanvas.Strokes.Count > Settings.Automation.MinimumAutomationStrokeNumber)
                {
                    if (IsInPPTPresentationMode)
                    {
                        var currentSlide = _pptManager?.GetCurrentSlideNumber() ?? 0;
                        var presentationName = _pptManager?.GetPresentationName() ?? "";
                        CaptureAndEnqueueScreenshotSave(true, $"{presentationName}/{currentSlide}_{DateTime.Now:HH-mm-ss}");
                    }
                    else
                        CaptureAndEnqueueScreenshotSave(true);
                }

                BtnClear_Click(null, null);
            }
        }

        #endregion

        /// <summary>
        /// 面积擦子面板的清空墨迹按钮事件处理
        /// </summary>
        /// <param name="sender">sender</param>
        /// <param name="e">RoutedEventArgs</param>
        private void EraserPanelSymbolIconDelete_MouseUp(object sender, RoutedEventArgs e)
        {
            PenIcon_Click(null, null);
            SymbolIconDelete_MouseUp(null, null);
        }

        #region 主要的工具按鈕事件

        /// <summary>
        /// 浮动工具栏的"套索选"按钮事件，重定向到旧UI的BtnSelect_Click方法
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        internal void SymbolIconSelect_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;

            if (IsExternalAnnotationActive)
            {
                if (SetCurrentToolMode(InkCanvasEditingMode.Select))
                {
                    SetFloatingBarHighlightPosition("select");
                    HideSubPanels("select");
                }
                return;
            }

            if (lastBorderMouseDownObject is Panel panel)
                panel.Background = new SolidColorBrush(Colors.Transparent);

            if (TryEnterPresentationElementSelection()) return;

            // 如果当前不在批注模式，先切换到批注模式
            if (!IsAnnotating)
            {
                PenIcon_Click(sender, e);
            }

            BtnSelect_Click(null, null);

            // 更新模式缓存
            UpdateCurrentToolMode("select");

            HideSubPanels("select");

        }

        #endregion

        /// <summary>
        /// 浮动工具栏按钮鼠标按下反馈效果处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void FloatingBarToolBtnMouseDownFeedback_Panel(object sender, MouseButtonEventArgs e)
        {
            if (sender is Panel panel)
            {
                lastBorderMouseDownObject = sender;
                panel.Background = new SolidColorBrush(Color.FromArgb(28, 24, 24, 27));
            }
            else if (sender is Border border)
            {
                lastBorderMouseDownObject = sender;
                if (border.Name?.StartsWith("QuickColor") == true)
                {
                    if (border.Background is SolidColorBrush originalColor)
                    {
                        border.Background = new SolidColorBrush(Color.FromArgb(180, originalColor.Color.R, originalColor.Color.G, originalColor.Color.B));
                    }
                }
                else
                {
                    border.Background = new SolidColorBrush(Color.FromArgb(28, 24, 24, 27));
                }
            }
            else if (sender is Ink_Canvas.Controls.ColorPickerButton colorPicker)
            {
                lastBorderMouseDownObject = sender;
            }
        }

        /// <summary>
        /// 浮动工具栏按钮鼠标离开反馈效果处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标事件参数</param>
        private void FloatingBarToolBtnMouseLeaveFeedback_Panel(object sender, MouseEventArgs e)
        {
            if (sender is Panel panel)
            {
                lastBorderMouseDownObject = null;
                panel.Background = new SolidColorBrush(Colors.Transparent);
            }
            else if (sender is Border border)
            {
                lastBorderMouseDownObject = null;
                // 对于快捷调色板的颜色球，恢复原始颜色
                if (border.Name?.StartsWith("QuickColor") == true)
                {
                    // 根据颜色球名称恢复对应的颜色
                    switch (border.Name)
                    {
                        case "QuickColorWhite":
                        case "QuickColorWhiteSingle":
                            border.Background = new SolidColorBrush(Colors.White);
                            break;
                        case "QuickColorOrange":
                        case "QuickColorOrangeSingle":
                            border.Background = new SolidColorBrush(Color.FromRgb(251, 150, 80));
                            break;
                        case "QuickColorYellow":
                        case "QuickColorYellowSingle":
                            border.Background = new SolidColorBrush(Colors.Yellow);
                            break;
                        case "QuickColorBlack":
                        case "QuickColorBlackSingle":
                            border.Background = new SolidColorBrush(Colors.Black);
                            break;
                        case "QuickColorBlue":
                            border.Background = new SolidColorBrush(Color.FromRgb(37, 99, 235));
                            break;
                        case "QuickColorRed":
                        case "QuickColorRedSingle":
                            border.Background = new SolidColorBrush(Colors.Red);
                            break;
                        case "QuickColorGreen":
                        case "QuickColorGreenSingle":
                            border.Background = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                            break;
                        case "QuickColorPurple":
                            border.Background = new SolidColorBrush(Color.FromRgb(147, 51, 234));
                            break;
                    }
                }
                else
                {
                    border.Background = new SolidColorBrush(Colors.Transparent);
                }
            }
            else if (sender is Ink_Canvas.Controls.ColorPickerButton colorPicker)
            {
                lastBorderMouseDownObject = null;
            }
        }

        /// <summary>
        /// 设置图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void SymbolIconSettings_Click(object sender, MouseButtonEventArgs e)
        {
            HideSubPanels();
            BtnSettings_Click(null, null);
        }
        /// <summary>
        /// 截图图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal async void SymbolIconScreenshot_MouseUp(object sender, MouseButtonEventArgs e)
        {
            HideSubPanelsImmediately();
            await Task.Delay(50);

            // 白板模式下默认全屏截图到桌面；其余模式默认调用可选区截图
            if (currentMode == 1)
            {
                SaveScreenShotToDesktop();
            }
            else
            {
                await SaveAreaScreenShotToDesktop();
            }
        }

        /// <summary>
        /// 倒计时计时器图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void ImageCountdownTimer_MouseUp(object sender, MouseButtonEventArgs e)
        {
            LeftUnFoldButtonQuickPanel.Visibility = Visibility.Collapsed;
            RightUnFoldButtonQuickPanel.Visibility = Visibility.Collapsed;
            SidePannelMarginAnimation(-10);
            AnimationsHelper.HidePopupWithSlideAndFade(BorderTools);
            AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderToolsPopup);
            AnimationsHelper.HideWithSlideAndFade(BoardImageOptionsPanel);

            if (Settings.RandSettings?.UseNewStyleUI == true)
            {
                var timerWindow = new Windows.NewStyleTimerWindow
                {
                    Owner = this
                };

                // 连接 PPT 时间胶囊
                PPTTimeCapsule?.SetParentControl(timerWindow);

                // 监听计时器完成事件
                timerWindow.TimerCompleted += (s, args) =>
                {
                    if (Settings.PowerPointSettings.EnablePPTTimeCapsule &&
                        IsInPPTPresentationMode &&
                        PPTTimeCapsule != null)
                    {
                        PPTTimeCapsule.OnTimerCompleted();
                    }
                };

                timerWindow.Show();
            }
            else
            {
                if (currentMode == 1)
                {
                    Topmost = false;
                }

                var timerWindow = CountdownTimerWindow.CreateTimerWindow();
                timerWindow.Show();
                if (currentMode == 1)
                {
                    timerWindow.Topmost = true;
                }
            }
        }

        /// <summary>
        /// 操作指南窗口图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void OperatingGuideWindowIcon_MouseUp(object sender, MouseButtonEventArgs e)
        {
            AnimationsHelper.HidePopupWithSlideAndFade(BorderTools);
            AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderToolsPopup);
            AnimationsHelper.HideWithSlideAndFade(BoardImageOptionsPanel);

            new OperatingGuideWindow().Show();
        }

        /// <summary>
        /// 随机点名图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void SymbolIconRand_MouseUp(object sender, MouseButtonEventArgs e)
        {
            // 工具菜单按钮被隐藏时不处理，但允许用户直接放在工具栏上的组件正常打开。
            if (sender is FrameworkElement source && source.Visibility != Visibility.Visible) return;

            LeftUnFoldButtonQuickPanel.Visibility = Visibility.Collapsed;
            RightUnFoldButtonQuickPanel.Visibility = Visibility.Collapsed;
            SidePannelMarginAnimation(-10);
            AnimationsHelper.HidePopupWithSlideAndFade(BorderTools);
            AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderToolsPopup);
            AnimationsHelper.HideWithSlideAndFade(BoardImageOptionsPanel);

            // 根据设置决定使用哪个点名窗口
            if (Settings.RandSettings.UseNewRollCallUI)
            {
                // 使用新点名UI - 随机抽模式（非模态，可与主窗口同时操作）
                var rollCallWindow = new NewStyleRollCallWindow(Settings, false);
                rollCallWindow.Owner = this;
                rollCallWindow.Show();
            }
            else
            {
                // 使用默认的随机点名窗口
                var randWindow = new RandWindow(Settings);
                randWindow.Show();
                // WindowTopmostManager 会自动管理 RandWindow 的置顶状态
            }
        }

        /// <summary>
        /// 检查并更新橡皮擦类型标签的状态
        /// </summary>
        public void CheckEraserTypeTab()
        {
            if (EraserTypeTab != null)
                EraserTypeTab.SelectedIndex = Settings.Canvas.EraserShapeType;
            if (BoardEraserTypeTab != null)
                BoardEraserTypeTab.SelectedIndex = Settings.Canvas.EraserShapeType;
        }

        /// <summary>
        /// 单次点名图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void SymbolIconRandOne_MouseUp(object sender, MouseButtonEventArgs e)
        {
            // 工具菜单按钮被隐藏时不处理，但允许用户直接放在工具栏上的组件正常打开。
            if (sender is FrameworkElement source && source.Visibility != Visibility.Visible) return;

            LeftUnFoldButtonQuickPanel.Visibility = Visibility.Collapsed;
            RightUnFoldButtonQuickPanel.Visibility = Visibility.Collapsed;
            SidePannelMarginAnimation(-10);
            AnimationsHelper.HidePopupWithSlideAndFade(BorderTools);
            AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderToolsPopup);
            AnimationsHelper.HideWithSlideAndFade(BoardImageOptionsPanel);

            // 检查是否启用了外部点名功能
            if (Settings.RandSettings.DirectCallCiRand)
            {
                try
                {
                    string[] protocols;
                    switch (Settings.RandSettings.ExternalCallerType)
                    {
                        case 0: // ClassIsland点名
                            protocols = ExternalCallerLauncher.GetProtocolsByType(0);
                            break;
                        case 1: // SecRandom点名
                            protocols = ExternalCallerLauncher.GetProtocolsByType(1);
                            break;
                        case 2: // NamePicker点名
                            protocols = ExternalCallerLauncher.GetProtocolsByType(2);
                            break;
                        default:
                            protocols = ExternalCallerLauncher.GetProtocolsByType(0);
                            break;
                    }

                    if (!ExternalCallerLauncher.TryLaunch(protocols, out Exception lastException))
                    {
                        throw lastException ?? new InvalidOperationException("external caller protocols are unavailable");
                    }
                }
                catch (Exception ex)
                {
                    MessageBoxHelper.Show(this, string.Format(Properties.MainWindowStrings.Main_RollCall_CannotCallExternal, ex.Message));

                    // 调用失败时回退到相应的点名窗口
                    if (Settings.RandSettings.UseNewRollCallUI)
                    {
                        var rollCallWindow = new NewStyleRollCallWindow(Settings, true); // 单次抽模式（非模态）
                        rollCallWindow.Owner = this;
                        rollCallWindow.Show();
                    }
                    else
                    {
                        var randWindow = new RandWindow(Settings, true);
                        randWindow.Owner = this;
                        randWindow.ShowDialog();
                    }
                }
            }
            else
            {
                // 根据设置决定使用哪个点名窗口
                if (Settings.RandSettings.UseNewRollCallUI)
                {
                    // 使用新点名UI - 单次抽模式（非模态，可与主窗口同时操作）
                    var rollCallWindow = new NewStyleRollCallWindow(Settings, true);
                    rollCallWindow.Owner = this;
                    rollCallWindow.Show();
                }
                else
                {
                    // 使用默认的随机点名窗口
                    var randWindow = new RandWindow(Settings, true);
                    randWindow.Owner = this;
                    randWindow.ShowDialog();
                }
            }
        }

        /// <summary>
        /// 墨迹重播按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void GridInkReplayButton_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("重播冻结页面内容")) return;
            //if (lastBorderMouseDownObject != sender) return;

            AnimationsHelper.HidePopupWithSlideAndFade(BorderTools);
            AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderToolsPopup);
            AnimationsHelper.HideWithSlideAndFade(BoardImageOptionsPanel);

            CollapseBorderDrawShape();

            InkCanvasForInkReplay.Visibility = Visibility.Visible;
            InkCanvasGridForInkReplay.Visibility = Visibility.Hidden;
            InkCanvasGridForInkReplay.IsHitTestVisible = false;
            FloatingbarUIForInkReplay.Visibility = Visibility.Hidden;
            FloatingbarUIForInkReplay.IsHitTestVisible = false;
            BlackboardUIGridForInkReplay.Visibility = Visibility.Hidden;
            BlackboardUIGridForInkReplay.IsHitTestVisible = false;

            // 回放会接管整窗（整窗透明 InkCanvas + 底部工具条）。若当前是光标穿透态，
            // 触摸/点击第一下会被系统按穿透路由给桌面；回放期间强制可交互，结束时再按模式恢复。
            SetTransparentNotHitThrough();

            AnimationsHelper.ShowWithFadeIn(BorderInkReplayToolBox);
            InkReplayPanelStatusText.Text = Properties.MainWindowStrings.Main_InkReplayPlaying;
            InkReplayPlayPauseBorder.Background = new SolidColorBrush(Colors.Transparent);
            InkReplayPlayButtonImage.Visibility = Visibility.Collapsed;
            InkReplayPauseButtonImage.Visibility = Visibility.Visible;

            isStopInkReplay = false;
            isPauseInkReplay = false;
            isRestartInkReplay = false;
            inkReplaySpeed = 1;
            InkCanvasForInkReplay.Strokes.Clear();
            var strokes = inkCanvas.Strokes.Clone();
            if (inkCanvas.GetSelectedStrokes().Count != 0) strokes = inkCanvas.GetSelectedStrokes().Clone();
            int k = 1, i = 0;
            new Thread(() =>
            {
                isRestartInkReplay = true;
                while (isRestartInkReplay)
                {
                    isRestartInkReplay = false;
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        InkCanvasForInkReplay.Strokes.Clear();
                    });
                    foreach (var stroke in strokes)
                    {

                        if (isRestartInkReplay) break;

                        var stylusPoints = new StylusPointCollection();
                        if (stroke.StylusPoints.Count == 629) //圆或椭圆
                        {
                            Stroke s = null;
                            foreach (var stylusPoint in stroke.StylusPoints)
                            {

                                if (isRestartInkReplay) break;

                                while (isPauseInkReplay)
                                {
                                    Thread.Sleep(10);
                                }

                                if (i++ >= 50)
                                {
                                    i = 0;
                                    Thread.Sleep((int)(10 / inkReplaySpeed));
                                    if (isStopInkReplay) return;
                                }

                                Application.Current.Dispatcher.Invoke(() =>
                                {
                                    try
                                    {
                                        InkCanvasForInkReplay.Strokes.Remove(s);
                                    }
                                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                                    stylusPoints.Add(stylusPoint);
                                    s = new Stroke(stylusPoints.Clone())
                                    {
                                        DrawingAttributes = stroke.DrawingAttributes
                                    };
                                    InkCanvasForInkReplay.Strokes.Add(s);
                                });
                            }
                        }
                        else
                        {
                            Stroke s = null;
                            foreach (var stylusPoint in stroke.StylusPoints)
                            {

                                if (isRestartInkReplay) break;

                                while (isPauseInkReplay)
                                {
                                    Thread.Sleep(10);
                                }

                                if (i++ >= k)
                                {
                                    i = 0;
                                    Thread.Sleep((int)(10 / inkReplaySpeed));
                                    if (isStopInkReplay) return;
                                }

                                Application.Current.Dispatcher.Invoke(() =>
                                {
                                    try
                                    {
                                        InkCanvasForInkReplay.Strokes.Remove(s);
                                    }
                                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                                    stylusPoints.Add(stylusPoint);
                                    s = new Stroke(stylusPoints.Clone())
                                    {
                                        DrawingAttributes = stroke.DrawingAttributes
                                    };
                                    InkCanvasForInkReplay.Strokes.Add(s);
                                });
                            }
                        }
                    }
                }

                Thread.Sleep(100);
                Application.Current.Dispatcher.Invoke(() =>
                {
                    InkCanvasForInkReplay.Visibility = Visibility.Collapsed;
                    InkCanvasGridForInkReplay.Visibility = Visibility.Visible;
                    InkCanvasGridForInkReplay.IsHitTestVisible = true;
                    AnimationsHelper.HideWithFadeOut(BorderInkReplayToolBox);
                    FloatingbarUIForInkReplay.Visibility = Visibility.Visible;
                    FloatingbarUIForInkReplay.IsHitTestVisible = true;
                    BlackboardUIGridForInkReplay.Visibility = Visibility.Visible;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                    inkCanvas.IsHitTestVisible = true;
                    inkCanvas.IsManipulationEnabled = true;

                    if (inkCanvas.EditingMode == InkCanvasEditingMode.None)
                    {
                        inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                    }

                    ResetTouchStates();
                    ApplyTransparentHitTestForCurrentMode("ink-replay-end");
                });
            }).Start();
        }

        /// <summary>
        /// 是否停止墨迹重播
        /// </summary>
        private bool isStopInkReplay;
        /// <summary>
        /// 是否暂停墨迹重播
        /// </summary>
        private bool isPauseInkReplay;
        /// <summary>
        /// 是否重新开始墨迹重播
        /// </summary>
        private bool isRestartInkReplay;
        /// <summary>
        /// 墨迹重播速度
        /// </summary>
        private double inkReplaySpeed = 1;

        /// <summary>
        /// 墨迹重播画布鼠标按下事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkCanvasForInkReplay_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                InkCanvasForInkReplay.Visibility = Visibility.Collapsed;
                InkCanvasGridForInkReplay.Visibility = Visibility.Visible;
                InkCanvasGridForInkReplay.IsHitTestVisible = true;
                FloatingbarUIForInkReplay.Visibility = Visibility.Visible;
                FloatingbarUIForInkReplay.IsHitTestVisible = true;
                BlackboardUIGridForInkReplay.Visibility = Visibility.Visible;
                BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                AnimationsHelper.HideWithFadeOut(BorderInkReplayToolBox);
                isStopInkReplay = true;
                inkCanvas.IsHitTestVisible = true;
                inkCanvas.IsManipulationEnabled = true;

                if (inkCanvas.EditingMode == InkCanvasEditingMode.None)
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                }

                ResetTouchStates();
                ApplyTransparentHitTestForCurrentMode("ink-replay-end");
            }
        }

        /// <summary>
        /// 墨迹重播播放/暂停按钮鼠标按下事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkReplayPlayPauseBorder_OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            InkReplayPlayPauseBorder.Background = new SolidColorBrush(Color.FromArgb(34, 9, 9, 11));
        }

        /// <summary>
        /// 墨迹重播播放/暂停按钮鼠标释放事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkReplayPlayPauseBorder_OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            InkReplayPlayPauseBorder.Background = new SolidColorBrush(Colors.Transparent);
            isPauseInkReplay = !isPauseInkReplay;
            InkReplayPanelStatusText.Text = isPauseInkReplay ? Properties.MainWindowStrings.Main_InkReplay_Paused : Properties.MainWindowStrings.Main_InkReplayPlaying;
            InkReplayPlayButtonImage.Visibility = isPauseInkReplay ? Visibility.Visible : Visibility.Collapsed;
            InkReplayPauseButtonImage.Visibility = !isPauseInkReplay ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 墨迹重播停止按钮鼠标按下事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkReplayStopButtonBorder_OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            InkReplayStopButtonBorder.Background = new SolidColorBrush(Color.FromArgb(34, 9, 9, 11));
        }

        /// <summary>
        /// 墨迹重播停止按钮鼠标释放事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkReplayStopButtonBorder_OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            InkReplayStopButtonBorder.Background = new SolidColorBrush(Colors.Transparent);
            InkCanvasForInkReplay.Visibility = Visibility.Collapsed;
            InkCanvasGridForInkReplay.Visibility = Visibility.Visible;
            InkCanvasGridForInkReplay.IsHitTestVisible = true;
            FloatingbarUIForInkReplay.Visibility = Visibility.Visible;
            FloatingbarUIForInkReplay.IsHitTestVisible = true;
            BlackboardUIGridForInkReplay.Visibility = Visibility.Visible;
            BlackboardUIGridForInkReplay.IsHitTestVisible = true;
            AnimationsHelper.HideWithFadeOut(BorderInkReplayToolBox);
            isStopInkReplay = true;
        }

        /// <summary>
        /// 墨迹重播重新开始按钮鼠标按下事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkReplayReplayButtonBorder_OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            InkReplayReplayButtonBorder.Background = new SolidColorBrush(Color.FromArgb(34, 9, 9, 11));
        }

        /// <summary>
        /// 墨迹重播重新开始按钮鼠标释放事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkReplayReplayButtonBorder_OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            InkReplayReplayButtonBorder.Background = new SolidColorBrush(Colors.Transparent);
            isRestartInkReplay = true;
            isPauseInkReplay = false;
            InkReplayPanelStatusText.Text = Properties.MainWindowStrings.Main_InkReplayPlaying;
            InkReplayPlayButtonImage.Visibility = Visibility.Collapsed;
            InkReplayPauseButtonImage.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 墨迹重播速度按钮鼠标按下事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkReplaySpeedButtonBorder_OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            InkReplaySpeedButtonBorder.Background = new SolidColorBrush(Color.FromArgb(34, 9, 9, 11));
        }

        /// <summary>
        /// 墨迹重播速度按钮鼠标释放事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void InkReplaySpeedButtonBorder_OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            InkReplaySpeedButtonBorder.Background = new SolidColorBrush(Colors.Transparent);
            inkReplaySpeed = inkReplaySpeed == 0.5 ? 1 :
                inkReplaySpeed == 1 ? 2 :
                inkReplaySpeed == 2 ? 4 :
                inkReplaySpeed == 4 ? 8 : 0.5;
            InkReplaySpeedTextBlock.Text = inkReplaySpeed + "x";
        }

        /// <summary>
        /// 工具图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        internal void SymbolIconTools_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (AnimationsHelper.IsPopupTargetingOpen(BorderTools)
                || AnimationsHelper.IsPopupTargetingOpen(BoardBorderToolsPopup))
            {
                AnimationsHelper.HidePopupWithSlideAndFade(BorderTools);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderToolsPopup);
            }
            else
            {
                HideSubPanels();
                if (currentMode == 0)
                {
                    MainToolsPopupContent?.ApplyMenuLayout();
                    AnimationsHelper.ShowPopupWithSlideAndFade(BorderTools);
                    _popupManager?.BringToFront(BorderTools);
                }
                else
                {
                    BoardToolsPopupContent?.ApplyMenuLayout();
                    AnimationsHelper.ShowPopupWithSlideAndFade(BoardBorderToolsPopup);
                    _popupManager?.BringToFront(BoardBorderToolsPopup);
                }
            }
        }

        /// <summary>
        /// 浮动工具栏边距动画是否正在运行
        /// </summary>
        private bool isViewboxFloatingBarMarginAnimationRunning;
        private bool isFloatingBarHeadOnRight;
        private bool isFloatingBarHeadOnBottom;
        private double _cachedFloatingBarHeight;
        private double _cachedFloatingBarHeadHeight;
        private double _cachedScreenHeight;

        private bool IsVerticalToolbar =>
            Settings.Appearance.ToolbarPosition == ToolbarPosition.Top ||
            Settings.Appearance.ToolbarPosition == ToolbarPosition.Bottom;

        private double GetFloatingBarScaleX()
        {
            var scale = ViewboxFloatingBarScaleTransform?.ScaleX ?? 1;
            return scale > 0 && !double.IsNaN(scale) && !double.IsInfinity(scale) ? scale : 1;
        }

        private double GetElementWidthForFloatingBar(FrameworkElement element, double fallbackWidth)
        {
            if (element == null) return fallbackWidth;

            var width = element.ActualWidth;
            if (width <= 0 || double.IsNaN(width)) width = element.DesiredSize.Width;
            if (width <= 0 || double.IsNaN(width)) width = element.RenderSize.Width;
            if (width <= 0 || double.IsNaN(width)) width = element.Width;

            return width > 0 && !double.IsNaN(width) && !double.IsInfinity(width) ? width : fallbackWidth;
        }

        private double GetElementHeightForFloatingBar(FrameworkElement element, double fallbackHeight)
        {
            if (element == null) return fallbackHeight;

            var height = element.ActualHeight;
            if (height <= 0 || double.IsNaN(height)) height = element.DesiredSize.Height;
            if (height <= 0 || double.IsNaN(height)) height = element.RenderSize.Height;
            if (height <= 0 || double.IsNaN(height)) height = element.Height;

            return height > 0 && !double.IsNaN(height) && !double.IsInfinity(height) ? height : fallbackHeight;
        }

        private double GetFloatingBarScaledWidth()
        {
            var baseWidth = GetElementWidthForFloatingBar(ViewboxFloatingBar, 200);
            return baseWidth * GetFloatingBarScaleX();
        }

        private double GetFloatingBarHeadScaledWidth()
        {
            var dragElement = FindDragHandleInRoot();
            return GetElementWidthForFloatingBar(dragElement, 50) * GetFloatingBarScaleX();
        }

        private double GetFloatingBarScaledHeight()
        {
            var baseHeight = GetElementHeightForFloatingBar(ViewboxFloatingBar, 58);
            return baseHeight * GetFloatingBarScaleY();
        }

        private double GetFloatingBarHeadScaledHeight()
        {
            var dragElement = FindDragHandleInRoot();
            return GetElementHeightForFloatingBar(dragElement, 50) * GetFloatingBarScaleY();
        }

        private double GetFloatingBarScreenHeight(bool useWorkingArea)
        {
            double dpiScaleY = 1;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
            }

            var screen = GetFloatingBarTargetScreen();
            return (useWorkingArea ? screen.WorkingArea.Height : screen.Bounds.Height) / dpiScaleY;
        }

        private StackPanel GetFirstContentPanel()
        {
            if (FloatingBarRootPanel == null) return null;
            foreach (var border in FloatingBarRootPanel.Children.OfType<Border>())
            {
                if (border.Tag as string == ToolbarRegistry.ContentBorderTag && border.Child is Grid grid)
                {
                    foreach (var gridChild in grid.Children.OfType<StackPanel>())
                    {
                        if (gridChild.Tag as string == ToolbarRegistry.ContentPanelTag)
                            return gridChild;
                    }
                }
            }
            return null;
        }

        private FrameworkElement FindDragHandleInRoot()
        {
            if (FloatingBarRootPanel == null) return null;
            if (BorderFloatingBarMoveControls != null &&
                FloatingBarRootPanel.Children.Contains(BorderFloatingBarMoveControls))
                return BorderFloatingBarMoveControls;
            foreach (var child in FloatingBarRootPanel.Children.OfType<FrameworkElement>())
            {
                if (IsDragHandleElement(child))
                    return child;
            }
            return null;
        }

        private double GetFloatingBarScreenWidth(bool useWorkingArea)
        {
            double dpiScaleX = 1;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
            }

            var screen = GetFloatingBarTargetScreen();
            return (useWorkingArea ? screen.WorkingArea.Width : screen.Bounds.Width) / dpiScaleX;
        }

        private void SetFloatingBarHeadPlacement(bool headOnRight, bool suppressHighlightAndGeometry = false)
        {
            if (FloatingBarRootPanel == null) return;

            if (IsVerticalToolbar)
            {
                SetFloatingBarHeadPlacementVertical(headOnRight, suppressHighlightAndGeometry);
                return;
            }

            if (isFloatingBarHeadOnRight == headOnRight) return;

            // 换边后把手换到另一端，旧不动点不再对应同一个物理位置，等落位代码重设。
            _floatingBarCenterFollowHeadAnchor = double.NaN;

            var rootChildren = FloatingBarRootPanel.Children;
            var rootList = rootChildren.OfType<FrameworkElement>().ToList();

            var dragElement = FindDragHandleInRoot();
            var otherElements = rootList.Where(c => c != dragElement).ToList();

            rootChildren.Clear();

            var flipContentOnAutoFlip = Settings.Appearance.FlipContentOnAutoFlip;

            if (headOnRight)
            {
                if (flipContentOnAutoFlip)
                {
                    foreach (var elem in otherElements)
                    {
                        rootChildren.Add(elem);
                    }
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(3, 0, 0, 0);
                        rootChildren.Add(dragElement);
                    }
                }
                else
                {
                    foreach (var elem in otherElements.AsEnumerable().Reverse())
                    {
                        rootChildren.Add(elem);
                    }
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(3, 0, 0, 0);
                        rootChildren.Add(dragElement);
                    }

                    ReverseAllContentPanels();
                }
            }
            else
            {
                if (flipContentOnAutoFlip)
                {
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0);
                        rootChildren.Add(dragElement);
                    }
                    foreach (var elem in otherElements)
                    {
                        rootChildren.Add(elem);
                    }
                }
                else
                {
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0);
                        rootChildren.Add(dragElement);
                    }
                    foreach (var elem in otherElements.AsEnumerable().Reverse())
                    {
                        rootChildren.Add(elem);
                    }

                    RestoreAllContentPanels();
                }
            }

            NormalizeFloatingBarRootChildMargins(rootChildren, dragElement, vertical: false);
            if (dragElement != null) Panel.SetZIndex(dragElement, InkeysToolbarAnimator.HeadZIndex);

            isFloatingBarHeadOnRight = headOnRight;

            if (!suppressHighlightAndGeometry)
            {
                // 换边后把手相对工具栏起点的距离变了，窗口锚点必须重新量。
                InvalidateFloatingBarWindowMetrics();
                SetFloatingBarHighlightPosition(_currentToolMode);
            }
        }

        private void SetFloatingBarHeadPlacementVertical(bool headOnBottom, bool suppressHighlightAndGeometry = false)
        {
            if (FloatingBarRootPanel == null) return;
            if (isFloatingBarHeadOnBottom == headOnBottom) return;

            // 换边后把手换到另一端，旧不动点不再对应同一个物理位置，等落位代码重设。
            _floatingBarCenterFollowHeadAnchor = double.NaN;

            var rootChildren = FloatingBarRootPanel.Children;
            var rootList = rootChildren.OfType<FrameworkElement>().ToList();

            var dragElement = FindDragHandleInRoot();
            var otherElements = rootList.Where(c => c != dragElement).ToList();

            rootChildren.Clear();

            var flipContentOnAutoFlip = Settings.Appearance.FlipContentOnAutoFlip;

            if (headOnBottom)
            {
                if (flipContentOnAutoFlip)
                {
                    foreach (var elem in otherElements)
                    {
                        rootChildren.Add(elem);
                    }
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0, 3, 0, 0);
                        rootChildren.Add(dragElement);
                    }
                }
                else
                {
                    foreach (var elem in otherElements.AsEnumerable().Reverse())
                    {
                        rootChildren.Add(elem);
                    }
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0, 3, 0, 0);
                        rootChildren.Add(dragElement);
                    }

                    ReverseAllContentPanels();
                }
            }
            else
            {
                if (flipContentOnAutoFlip)
                {
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0);
                        rootChildren.Add(dragElement);
                    }
                    foreach (var elem in otherElements)
                    {
                        rootChildren.Add(elem);
                    }
                }
                else
                {
                    if (dragElement != null)
                    {
                        dragElement.Margin = new Thickness(0);
                        rootChildren.Add(dragElement);
                    }
                    foreach (var elem in otherElements.AsEnumerable().Reverse())
                    {
                        rootChildren.Add(elem);
                    }

                    RestoreAllContentPanels();
                }
            }

            NormalizeFloatingBarRootChildMargins(rootChildren, dragElement, vertical: true);
            if (dragElement != null) Panel.SetZIndex(dragElement, InkeysToolbarAnimator.HeadZIndex);

            isFloatingBarHeadOnBottom = headOnBottom;

            if (!suppressHighlightAndGeometry)
            {
                // 换边后把手相对工具栏起点的距离变了，窗口锚点必须重新量。
                InvalidateFloatingBarWindowMetrics();
                SetFloatingBarHighlightPosition(_currentToolMode);
            }
        }

        private static void NormalizeFloatingBarRootChildMargins(
            UIElementCollection rootChildren, FrameworkElement dragElement, bool vertical)
        {
            if (rootChildren == null) return;

            bool hasContentBorders = false;
            foreach (var elem in rootChildren.OfType<FrameworkElement>())
            {
                if (elem.Tag as string == ToolbarRegistry.ContentBorderTag)
                {
                    hasContentBorders = true;
                    break;
                }
            }

            if (!hasContentBorders)
            {
                if (dragElement != null) dragElement.Margin = new Thickness(0);
                return;
            }

            bool isFirst = true;
            foreach (var elem in rootChildren.OfType<FrameworkElement>())
            {
                bool managed = ReferenceEquals(elem, dragElement)
                    || elem.Tag as string == ToolbarRegistry.ContentBorderTag;
                if (!managed) continue;

                // 已折叠分段不占布局且不应把后方的拖动把手推偏 3px（折叠态静默换边必须 0px 跳动）。
                if (elem.Visibility != Visibility.Visible)
                {
                    elem.Margin = new Thickness(0);
                    continue;
                }

                elem.Margin = isFirst
                    ? new Thickness(0)
                    : (vertical ? new Thickness(0, 3, 0, 0) : new Thickness(3, 0, 0, 0));
                isFirst = false;
            }
        }

        internal void UpdateToolbarPosition()
        {
            _userHasDraggedFloatingBar = false;
            pointDesktop = new Point(-1, -1);
            pointPPT = new Point(-1, -1);
            // 回到自动落位：重新进入居中模式
            _floatingBarCenteredMode = true;

            RebuildToolbar();
            // 方向/布局可能变了：长边和厚度互换，窗口尺寸缓存作废后重新量取。
            ResetFloatingBarWindowSizeCache();

            // 折叠态先巩固外观：重建工具栏、切换演示源都不应把已收纳的浮动栏拉回屏幕内，
            // 也不应让侧边栏把手停留在展开流程收走的状态
            if (isFloatingBarFolded && currentMode == 0)
            {
                RestoreFoldedAppearance();
                return;
            }

            // 更新工具栏位置。用 IsPptPlacementScene：放映开始事件期间模式还没置位，
            // 此时只认 IsInPPTPresentationMode 会把工具栏按桌面档摆在任务栏上方。
            if (IsPptPlacementScene)
                ShowFloatingBar(FloatingBarPlacement.PptExpanded);
            else
                PureViewboxFloatingBarMarginAnimationInDesktopMode();
        }

        internal void UpdateToolbarDockEdge()
        {
            _userHasDraggedFloatingBar = false;
            pointDesktop = NoFloatingBarHeadPosition;
            pointPPT = NoFloatingBarHeadPosition;
            _floatingBarCenteredMode = true;
            _floatingBarRestoreCenteredAfterExpand = false;
            ApplyFloatingBarPlacementForCurrentMode();
        }

        private bool IsDragHandleElement(FrameworkElement element)
        {
            if (element is Border border)
            {
                if (border.Name == "BorderFloatingBarMoveControls") return true;
                var child = border.Child;
                if (child is Image) return true;
                if (child is StackPanel panel && panel.Children.Count > 0 && panel.Children[0] is Image)
                    return true;
            }
            return false;
        }

        private IEnumerable<StackPanel> GetAllPanelsWithContent(DependencyObject root)
        {
            if (root == null) yield break;

            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);

                if (child is StackPanel panel && (panel.Orientation == System.Windows.Controls.Orientation.Horizontal ||
                                                  panel.Orientation == System.Windows.Controls.Orientation.Vertical))
                {
                    yield return panel;
                }

                foreach (var nestedPanel in GetAllPanelsWithContent(child))
                {
                    yield return nestedPanel;
                }
            }
        }

        private Dictionary<StackPanel, List<FrameworkElement>> _normalContentOrders;

        private void ReverseAllContentPanels()
        {
            _normalContentOrders = new Dictionary<StackPanel, List<FrameworkElement>>();
            foreach (var panel in GetAllPanelsWithContent(FloatingBarRootPanel))
            {
                _normalContentOrders[panel] = panel.Children.OfType<FrameworkElement>().ToList();
                var reversed = panel.Children.OfType<FrameworkElement>().Reverse().ToList();
                panel.Children.Clear();
                foreach (var child in reversed)
                    panel.Children.Add(child);
            }
        }

        private void RestoreAllContentPanels()
        {
            if (_normalContentOrders == null) return;
            foreach (var kvp in _normalContentOrders)
            {
                var panel = kvp.Key;
                var normalOrder = kvp.Value;
                var current = panel.Children.OfType<FrameworkElement>().ToList();
                if (current.SequenceEqual(normalOrder)) continue;
                panel.Children.Clear();
                foreach (var child in normalOrder)
                {
                    if (child.Parent != null && child.Parent != panel)
                        continue;
                    if (!panel.Children.Contains(child))
                        panel.Children.Add(child);
                }
            }
            _normalContentOrders = null;
        }

        private bool IsFloatingBarContentVisible()
        {
            return !ToolbarRegistry.IsContentCollapsedByUser;
        }

        private void SetFloatingBarContentVisibility(bool visible)
        {
            // 点击折叠/展开会整段换掉内容：换边过渡正在播就先拆掉，否则两段动画会抢同一批分段。
            CancelFloatingBarHeadFlipAnimation();

            ApplyFloatingBarContentCollapsed(!visible);
        }

        /// <summary>
        /// 只改"内容收起/展开"这一件事（点击折叠与换边过渡共用）。
        /// 单独抽出来是为了让换边过渡能自己驱动收起/展开，而不会在调用
        /// <see cref="SetFloatingBarContentVisibility"/> 时把自己的状态机取消掉。
        /// </summary>
        private void ApplyFloatingBarContentCollapsed(bool collapsed)
        {
            ToolbarRegistry.IsContentCollapsedByUser = collapsed;
            TraceToolbarMode("SetFloatingBarContentVisibility(" + !collapsed + ")");
            // 换边态下抓手就是整条工具栏的不动点：给它补 FLIP 位移等于把锚点搬走，
            // 所以把抓手排除在让位动画之外（FloatingBarHeadAtEnd = 抓手在末端）。
            ToolbarRegistry.UpdateVisibilityByMode(
                FloatingBarRootPanel,
                IsAnnotating,
                IsInPPTPresentationMode,
                FloatingBarHeadAtEnd);
            RefreshFloatingBarHighlightPosition();
        }

        private double ClampFloatingBarLeft(double left, double floatingBarWidth, double screenWidth)
        {
            var maxLeft = Math.Max(0, screenWidth - floatingBarWidth);
            return Math.Max(0, Math.Min(left, maxLeft));
        }

        private bool FloatingBarHeadAtEnd => IsVerticalToolbar ? isFloatingBarHeadOnBottom : isFloatingBarHeadOnRight;
        private bool PreferredFloatingBarHeadAtEnd => Settings.Appearance.ToolbarPosition is ToolbarPosition.Top or ToolbarPosition.Left;

        private double GetFloatingBarEffectiveFlipExtent(bool vertical)
        {
            double current = vertical ? _cachedFloatingBarHeight : _cachedFloatingBarWidth;
            double headExtent = vertical ? _cachedFloatingBarHeadHeight : _cachedFloatingBarHeadWidth;
            if (!IsFloatingBarContentVisible())
            {
                double scale = vertical ? GetFloatingBarScaleY() : GetFloatingBarScaleX();
                if (!(scale > 0) || !double.IsFinite(scale)) scale = 1.0;
                double expanded = ToolbarRegistry.LastExpandedTotalExtent * scale;
                if (!double.IsFinite(expanded) || expanded <= headExtent + 1.0)
                    expanded = ToolbarRegistry.MaximumPossibleExtent * scale;
                if (double.IsFinite(expanded) && expanded > headExtent + 1.0)
                    return expanded;
            }
            return current;
        }

        // 只在确定要落位时调用：换边会重排 WPF 可视树，不能用它来试算候选位置。
        private double PlaceFloatingBarFromHead(double head, double extent, double headExtent, double screenExtent,
            bool constrain = true, bool allowFlip = true)
        {
            bool atEnd = FloatingBarHeadAtEnd;
            // 拖动过程中传 allowFlip:false —— 换边要重排可视树（SetFloatingBarHeadPlacement + UpdateLayout），
            // 而拖动快路径只按指针位移平移窗口，做不了重排；拖动中换边还会改变抓取点相对窗口的偏移，
            // 下一个事件又按旧锚点把窗口算回去，表现就是「不抬手不归位」。越界翻转统一推迟到抬手。
            if (allowFlip && Settings.Appearance.AutoFlipWhenSpaceInsufficient)
            {
                double evalExtent = IsFloatingBarContentVisible()
                    ? extent
                    : Math.Max(extent, GetFloatingBarEffectiveFlipExtent(IsVerticalToolbar));
                bool next = FloatingBarEdgeGeometry.ChooseHeadAtEnd(head, evalExtent, headExtent, screenExtent,
                    atEnd, PreferredFloatingBarHeadAtEnd,
                    Settings.Appearance.AutoFlipBackWhenSpaceSufficient);
                if (next != atEnd)
                {
                    SetFloatingBarHeadPlacement(next, suppressHighlightAndGeometry: !IsFloatingBarContentVisible());
                    // 换边会改变把手外边距，用新尺寸保持同一抓取点。
                    ViewboxFloatingBar.UpdateLayout();
                    RefreshFloatingBarSizeCache(true);
                    extent = IsVerticalToolbar ? _cachedFloatingBarHeight : _cachedFloatingBarWidth;
                    headExtent = IsVerticalToolbar ? _cachedFloatingBarHeadHeight : _cachedFloatingBarHeadWidth;
                    atEnd = next;
                }
            }

            return constrain
                ? FloatingBarEdgeGeometry.OriginForHead(head, extent, headExtent, screenExtent, atEnd)
                : head - (atEnd ? Math.Max(0, extent - headExtent) : 0);
        }

        private void PlaceFloatingBarAfterHeadToggle(double head, bool isExpanding, bool constrain = true)
        {
            ViewboxFloatingBar.UpdateLayout();
            RefreshFloatingBarSizeCache(true);
            var margin = FloatingBarTargetMargin;
            if (IsVerticalToolbar)
                margin.Top = PlaceFloatingBarFromHead(head, _cachedFloatingBarHeight, _cachedFloatingBarHeadHeight, _cachedScreenHeight, constrain);
            else
                margin.Left = PlaceFloatingBarFromHead(head, _cachedFloatingBarWidth, _cachedFloatingBarHeadWidth, _cachedScreenWidth, constrain);

            FloatingBarTargetMargin = new Thickness(margin.Left, margin.Top, -2000, -200);
            SaveFloatingBarHeadPosition(new Point(GetCurrentFloatingBarHeadLeft(), GetCurrentFloatingBarHeadTop()));
            // 展开首帧就是居中跟随的基准，不能等下一帧再取。
            if (isExpanding) SyncFloatingBarCenterFollowBaseline();

            // 展开补间已经开始、目标 Margin 又刚被改写：同步纠偏一次，别等排队的更新——
            // 否则第一帧的 RenderTransform 补偿会叠在旧的内容偏移上，整条栏瞬移一下。
            if (ToolbarRegistry.IsExtentAnimating) UpdateFloatingBarWindowGeometry();
        }

        /// <summary>抓手中心的 owner 局部 DIP 坐标（真实渲染口径，量不到返回 false）。</summary>
        private bool TryGetFloatingBarHeadOwnerPoint(out Point ownerPoint)
        {
            ownerPoint = default;
            if (!TryGetFloatingBarHeadScreenPoint(out Point screenPoint)) return false;
            try
            {
                ownerPoint = PointFromScreen(screenPoint);
                return double.IsFinite(ownerPoint.X) && double.IsFinite(ownerPoint.Y);
            }
            catch
            {
                return false;
            }
        }

        private double GetCurrentFloatingBarHeadLeft()
        {
            if (IsVerticalToolbar)
            {
                return FloatingBarTargetMargin.Left;
            }

            var floatingBarWidth = GetFloatingBarScaledWidth();
            var headWidth = GetFloatingBarHeadScaledWidth();
            var headOffset = isFloatingBarHeadOnRight
                ? Math.Max(0, floatingBarWidth - headWidth)
                : 0;
            return FloatingBarTargetMargin.Left + headOffset;
        }

        private double GetCurrentFloatingBarHeadTop()
        {
            if (!IsVerticalToolbar)
            {
                return FloatingBarTargetMargin.Top;
            }

            var floatingBarHeight = GetFloatingBarScaledHeight();
            var headHeight = GetFloatingBarHeadScaledHeight();
            var headOffset = isFloatingBarHeadOnBottom
                ? Math.Max(0, floatingBarHeight - headHeight)
                : 0;
            return FloatingBarTargetMargin.Top + headOffset;
        }

        private static readonly Point NoFloatingBarHeadPosition = new Point(-1, -1);

        private void SaveFloatingBarHeadPosition(Point head)
        {
            var position = _floatingBarCenteredMode ? NoFloatingBarHeadPosition : head;
            if (IsPptPlacementScene)
                pointPPT = position;
            else
                pointDesktop = position;
        }

        private bool RestoreCenteredFloatingBarDirection()
        {
            if (!Settings.Appearance.AutoFlipWhenSpaceInsufficient
                || !Settings.Appearance.AutoFlipBackWhenSpaceSufficient
                || FloatingBarHeadAtEnd == PreferredFloatingBarHeadAtEnd)
                return false;

            SetFloatingBarHeadPlacement(PreferredFloatingBarHeadAtEnd);
            ViewboxFloatingBar.UpdateLayout();
            return true;
        }

        private Point ResolveExpandedFloatingBarPosition(Point center, Point savedHead, double width, double height,
            double screenWidth, double screenHeight)
        {
            bool vertical = IsVerticalToolbar;
            _floatingBarCenteredMode = savedHead == NoFloatingBarHeadPosition;
            if (_floatingBarCenteredMode && RestoreCenteredFloatingBarDirection())
            {
                if (vertical) height = GetFloatingBarScaledHeight();
                else width = GetFloatingBarScaledWidth();
            }

            // 居中目标只按尺寸试算，不改方向。桌面/PPT 若有拖动记录，按该场景的把手落位。
            if (vertical) center.Y = Math.Max(0, (screenHeight - height) / 2);
            else center.X = Math.Max(0, (screenWidth - width) / 2);
            RecordFloatingBarCenterTarget(vertical, center, width, height);
            if (_floatingBarCenteredMode) return center;

            if (vertical)
                savedHead.Y = PlaceFloatingBarFromHead(savedHead.Y, height, GetFloatingBarHeadScaledHeight(), screenHeight);
            else
                savedHead.X = PlaceFloatingBarFromHead(savedHead.X, width, GetFloatingBarHeadScaledWidth(), screenWidth);
            return savedHead;
        }

        /// <summary>
        /// 浮动工具栏边距动画处理
        /// </summary>
        /// <param name="MarginFromEdge">边缘边距</param>
        /// <param name="PosXCaculatedWithTaskbarHeight">是否考虑任务栏高度计算位置</param>
        /// <param name="skipAnimation">是否跳过动画直接定位（用于启动时快速恢复位置）</param>
        public void ViewboxFloatingBarMarginAnimation(int MarginFromEdge,
            bool PosXCaculatedWithTaskbarHeight = false, bool skipAnimation = false)
        {
            _ = ViewboxFloatingBarMarginAnimationAsync(MarginFromEdge, PosXCaculatedWithTaskbarHeight, skipAnimation);
        }

        private int _marginAnimationVersion;

        /// <summary>
        /// 可等待版本：动画与最终 Margin 落地后任务才完成。
        /// 需要"位置生效后再做后续动作"的调用方（如折叠后自检）应 await 本方法，
        /// 而不是用固定延时猜测动画是否播完。
        /// </summary>
        internal async Task ViewboxFloatingBarMarginAnimationAsync(int MarginFromEdge,
            bool PosXCaculatedWithTaskbarHeight = false, bool skipAnimation = false)
        {
            if (currentMode == 1)
            {
                return;
            }

            if (MarginFromEdge == 60) MarginFromEdge = 55;

            // 折叠态否决：折叠位是负值，任何正向边距都意味着“展开/居中”。
            // 折叠期间执行会把工具栏拉回屏幕内，而 isFloatingBarFolded 仍为 true。
            if (IsExpandedEdgeDuringFold(MarginFromEdge))
            {
                return;
            }

            // 版本号：后发起的调用获胜，旧调用在延时结束后发现已被取代则放弃写值。
            // 启动早期"展开居中"（HideSubPanels 尾部）与"启动收纳折叠"会并发调用本方法，
            // 二者共享 pos 字段——没有版本控制时，先算出的展开位置会在 200ms 后
            // 覆盖后算出的折叠位置，表现为"折叠标志已置位但工具栏仍停在屏幕内"。
            int myVersion = Interlocked.Increment(ref _marginAnimationVersion);

            Task motionTask = Task.CompletedTask;
            await Dispatcher.InvokeAsync(() =>
            {
                motionTask = ViewboxFloatingBarMarginAnimationCore(
                    MarginFromEdge, PosXCaculatedWithTaskbarHeight, !skipAnimation);
            });

            // 等弹簧自然静止，而不是拍一个 200ms 的固定延时：
            // 延时短了会打断动画，长了就是白等，而且完全不受手感设置影响。
            if (!skipAnimation) await motionTask;

            if (myVersion != Volatile.Read(ref _marginAnimationVersion))
            {
                // 已被更新的位置操作取代：放弃写值，交给最新一次调用决定最终位置
                return;
            }

            if (IsExpandedEdgeDuringFold(MarginFromEdge))
            {
                // 等待期间进入了折叠态：这次"展开/居中"已经过时，不要覆盖折叠位；
                // 同时复位运行标志，否则拖动判定会一直以为位置动画还在跑
                await Dispatcher.InvokeAsync(() => { isViewboxFloatingBarMarginAnimationRunning = false; });
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                // 不再重复写 Margin：Core 已把布局属性设成终点，弹簧也已静止在同一位置。
                // 旧的"动画末尾再写一次"只会多触发一次布局，看起来像硬跳一下。
                isViewboxFloatingBarMarginAnimationRunning = false;
                if (!Topmost) ViewboxFloatingBar.Visibility = Visibility.Hidden;

                if (!string.IsNullOrEmpty(_currentToolMode))
                {
                    SetFloatingBarHighlightPosition(_currentToolMode);
                }

                // Issue #285：动画会重新显示完整浮动栏，若此时应处于迷你栏状态则重新接管
                RefreshIdleMiniBarState();
            });
        }

        private Point ComputeDefaultDockedFloatingBarPosition(
            ToolbarPosition toolbarPosition,
            double floatingBarWidth,
            double floatingBarHeight,
            double screenWidth,
            double screenHeight,
            double rightDockScreenWidth,
            double toolbarHeight,
            double topInset,
            double leftInset,
            bool isPptScene,
            double scaleX,
            double scaleY)
        {
            switch (toolbarPosition)
            {
                case ToolbarPosition.Right:
                case ToolbarPosition.Left:
                {
                    double x = (screenWidth - floatingBarWidth) / 2.0;
                    double y;
                    if (Settings.Appearance.HorizontalToolbarDockEdge == HorizontalToolbarDockEdge.Top)
                    {
                        y = (isPptScene ? 0.0 : topInset) + 3.0 * scaleY;
                    }
                    else if (isPptScene)
                    {
                        y = screenHeight - floatingBarHeight + 2.0 * scaleY;
                    }
                    else
                    {
                        y = toolbarHeight == 0
                            ? screenHeight - floatingBarHeight - 3.0 * scaleY
                            : screenHeight - floatingBarHeight - toolbarHeight - scaleY * 3.0;
                    }
                    return new Point(x, y);
                }

                case ToolbarPosition.Top:
                case ToolbarPosition.Bottom:
                {
                    double x = Settings.Appearance.VerticalToolbarDockEdge == VerticalToolbarDockEdge.Left
                        ? (isPptScene ? 0.0 : leftInset) + 3.0 * scaleX
                        : rightDockScreenWidth - floatingBarWidth - 3.0 * scaleX;
                    double y = (screenHeight - floatingBarHeight) / 2.0;
                    return new Point(x, y);
                }

                default:
                    return pos;
            }
        }

        /// <summary>
        /// 计算目标位置并落位。布局属性一次写到终点，视觉位移交给弹簧在合成线程上收敛。
        /// </summary>
        /// <returns>弹簧静止后完成的任务；同步落位时为已完成任务。</returns>
        private Task ViewboxFloatingBarMarginAnimationCore(int MarginFromEdge,
            bool PosXCaculatedWithTaskbarHeight = false, bool animate = false)
        {
            // 折叠态否决：折叠位是负值，正向边距只可能来自“展开/居中”。
            // 放在最前面，保证任何绕开状态机入口、直接调用本方法的路径也无法把折叠态拉回屏幕内。
            if (IsExpandedEdgeDuringFold(MarginFromEdge))
            {
                return Task.CompletedTask;
            }

            if (Topmost)
            {
                ViewboxFloatingBar.Visibility = Visibility.Visible;
                // 动画进行中跳过整树 UpdateLayout，避免打断当前帧的跨度补间。
                if (!ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching)
                {
                    ViewboxFloatingBar.UpdateLayout();
                }
            }
            isViewboxFloatingBarMarginAnimationRunning = true;

            double dpiScaleX = 1, dpiScaleY = 1;
            var source = PresentationSource.FromVisual(this);
            if (source != null)
            {
                dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
            }

            var screen = GetFloatingBarTargetScreen();
            double screenWidth, screenHeight;
            double toolbarHeight;
            double screenBoundsWidth = screen.Bounds.Width / dpiScaleX;
            double screenBoundsHeight = screen.Bounds.Height / dpiScaleY;
            double topInset = 0, leftInset = 0;
            if (UseWorkingAreaForFloatingBar && PosXCaculatedWithTaskbarHeight)
            {
                screenWidth = screen.WorkingArea.Width / dpiScaleX;
                screenHeight = screen.WorkingArea.Height / dpiScaleY;
                toolbarHeight = 0;
            }
            else
            {
                screenWidth = screen.Bounds.Width / dpiScaleX;
                screenHeight = screen.Bounds.Height / dpiScaleY;
                toolbarHeight = ForegroundWindowInfo.GetTaskbarHeight(screen, dpiScaleY);
                topInset = Math.Max(0, (screen.WorkingArea.Top - screen.Bounds.Top) / dpiScaleY);
                leftInset = Math.Max(0, (screen.WorkingArea.Left - screen.Bounds.Left) / dpiScaleX);
            }
            double rightDockScreenWidth = UseWorkingAreaForFloatingBar && PosXCaculatedWithTaskbarHeight
                ? screenWidth
                : screenBoundsWidth;

            // 非置顶时使用 rcWork 获取的任务栏高度，确保浮动栏完全隐藏到屏幕底部以下
            if (!Topmost)
                MarginFromEdge = -60 - (int)Math.Round(toolbarHeight);

            double baseWidth = ViewboxFloatingBar.ActualWidth;

            if (baseWidth <= 0)
            {
                baseWidth = ViewboxFloatingBar.DesiredSize.Width;
            }

            if (baseWidth <= 0)
            {
                baseWidth = ViewboxFloatingBar.RenderSize.Width;
            }

            if (baseWidth <= 0)
            {
                baseWidth = 200;
                LogHelper.WriteLogToFile($"浮动栏宽度无法获取，使用估算值: {baseWidth}");
            }

            double floatingBarWidth = baseWidth * ViewboxFloatingBarScaleTransform.ScaleX;

            double baseHeight = ViewboxFloatingBar.ActualHeight;
            if (baseHeight <= 0)
            {
                baseHeight = ViewboxFloatingBar.DesiredSize.Height;
            }
            if (baseHeight <= 0)
            {
                baseHeight = ViewboxFloatingBar.RenderSize.Height;
            }
            if (baseHeight <= 0)
            {
                baseHeight = 58;
            }
            double floatingBarHeight = baseHeight * ViewboxFloatingBarScaleTransform.ScaleY;


            if (!IsVerticalToolbar && QuickColorPalette != null &&
                (QuickColorPalette.QuickColorPalettePanel.Visibility == Visibility.Visible ||
                 QuickColorPalette.QuickColorPaletteSingleRowPanel.Visibility == Visibility.Visible))
            {
                if (Settings.Appearance.QuickColorPaletteDisplayMode == 0)
                {
                    floatingBarWidth = Math.Max(floatingBarWidth, 120 * ViewboxFloatingBarScaleTransform.ScaleX);
                }
                else
                {
                    floatingBarWidth = Math.Max(floatingBarWidth, 68 * ViewboxFloatingBarScaleTransform.ScaleX);
                }
            }

            pos.X = (screenWidth - floatingBarWidth) / 2;

            if (IsVerticalToolbar)
            {
                pos.Y = (screenHeight - floatingBarHeight) / 2;
            }
            else
            {
                if (!PosXCaculatedWithTaskbarHeight)
                {
                    if (MarginFromEdge <= -60 &&
                        Settings.Appearance.HorizontalToolbarDockEdge == HorizontalToolbarDockEdge.Top)
                    {
                        pos.Y = MarginFromEdge * ViewboxFloatingBarScaleTransform.ScaleY - floatingBarHeight;
                    }
                    else if (toolbarHeight == 0)
                    {
                        pos.Y = screenHeight - MarginFromEdge * ViewboxFloatingBarScaleTransform.ScaleY;
                    }
                    else
                    {
                        pos.Y = screenHeight - MarginFromEdge * ViewboxFloatingBarScaleTransform.ScaleY - toolbarHeight;
                    }

                    baseWidth = GetElementWidthForFloatingBar(ViewboxFloatingBar, 200);
                    if (baseWidth <= 0 && MarginFromEdge > -60)
                    {
                        pos.Y = Settings.Appearance.HorizontalToolbarDockEdge == HorizontalToolbarDockEdge.Top
                            ? topInset + 3 * ViewboxFloatingBarScaleTransform.ScaleY
                            : screenHeight - floatingBarHeight - 3 * ViewboxFloatingBarScaleTransform.ScaleY;
                    }
                    if (baseWidth > 0)
                        floatingBarWidth = baseWidth * ViewboxFloatingBarScaleTransform.ScaleX;

                    baseHeight = GetElementHeightForFloatingBar(ViewboxFloatingBar, 58);
                    if (baseHeight <= 0)
                    {
                        baseHeight = 58;
                    }
                }
            }

            if (MarginFromEdge > -60)
            {
                if (!IsVerticalToolbar && QuickColorPalette?.Visibility == Visibility.Visible)
                {
                    if (Settings.Appearance.QuickColorPaletteDisplayMode == 0)
                    {
                        floatingBarWidth = Math.Max(floatingBarWidth, 200 * ViewboxFloatingBarScaleTransform.ScaleX);
                    }
                    else
                    {
                        floatingBarWidth = Math.Max(floatingBarWidth, 108 * ViewboxFloatingBarScaleTransform.ScaleX);
                    }
                }

                var toolbarPosition = Settings.Appearance.ToolbarPosition;
                pos = ComputeDefaultDockedFloatingBarPosition(
                    toolbarPosition,
                    floatingBarWidth,
                    floatingBarHeight,
                    screenWidth,
                    screenHeight,
                    rightDockScreenWidth,
                    toolbarHeight,
                    topInset,
                    leftInset,
                    IsPptPlacementScene,
                    ViewboxFloatingBarScaleTransform.ScaleX,
                    ViewboxFloatingBarScaleTransform.ScaleY);

                if (MarginFromEdge < 0)
                {
                    if (IsVerticalToolbar)
                        pos.Y = screenHeight - MarginFromEdge * ViewboxFloatingBarScaleTransform.ScaleY;
                    else
                        pos.X = screenWidth - MarginFromEdge * ViewboxFloatingBarScaleTransform.ScaleX;
                }

                if (MarginFromEdge >= 0)
                {
                    pos = ResolveExpandedFloatingBarPosition(pos, IsPptPlacementScene ? pointPPT : pointDesktop,
                        floatingBarWidth, floatingBarHeight, screenWidth, screenHeight);
                }

                // 自动翻转启用且主按钮位于右侧时，以右侧（主按钮）为固定点重新计算水平位置。
                // 批注状态变更时工具栏组件显隐会使宽度变化，若沿用居中或保存的左侧位置，
                // 主按钮会被推出屏幕边缘造成意外遮挡；此处与拖动时的实时翻转逻辑保持一致。
                // 仅限居中模式：把手锚定模式下上面的 ResolveExpandedFloatingBarPosition 已按保存的把手位置落位。
                // 这里若再用 FloatingBarTargetMargin.Left + 缓存宽度反推把手，两者都可能是居中跟随
                // 补偿提交前的旧值：换边后切工具，跟随刚把栏向左托 240px，这里又按旧 Left 把它拉回去，
                // 宽度对不上时还会被 ClampFloatingBarLeft 夹到屏幕边。同一个不变量不该由两处各算一遍。
                if (MarginFromEdge >= 0
                    && _floatingBarCenteredMode
                    && Settings.Appearance.AutoFlipWhenSpaceInsufficient
                    && !IsVerticalToolbar
                    && isFloatingBarHeadOnRight)
                {
                    RefreshFloatingBarSizeCache(true);
                    var headLeft = FloatingBarTargetMargin.Left
                                   + Math.Max(0, _cachedFloatingBarWidth - _cachedFloatingBarHeadWidth);
                    pos.X = ClampFloatingBarLeft(
                        headLeft - Math.Max(0, floatingBarWidth - _cachedFloatingBarHeadWidth),
                        floatingBarWidth,
                        screenWidth);
                }
            }
            else if (IsVerticalToolbar)
            {
                pos.X = Settings.Appearance.VerticalToolbarDockEdge == VerticalToolbarDockEdge.Left
                    ? MarginFromEdge * ViewboxFloatingBarScaleTransform.ScaleX - floatingBarWidth
                    : screenWidth - MarginFromEdge * ViewboxFloatingBarScaleTransform.ScaleX;
            }

            ToolbarRegistry.MotionTrace(
                $"展开落位 计算 pos=({pos.X:F1},{pos.Y:F1}) 实排宽={ViewboxFloatingBar.ActualWidth:F1} 实排高={ViewboxFloatingBar.ActualHeight:F1} 置顶={Topmost}");

            // 唯一的位置写入路径：布局一次到位 + 弹簧收敛视觉位移。
            // 旧实现逐帧改 Margin（布局属性），每帧都要重新测量排列，长距离滑动就掉帧；
            // 缓动又是从零速度开始的固定曲线，被下一次操作打断只能硬切。
            var motionTask = MoveFloatingBarTo(new Thickness(pos.X, pos.Y, 0, -20), animate);

            if (!animate) isViewboxFloatingBarMarginAnimationRunning = false;
            if (!Topmost) ViewboxFloatingBar.Visibility = Visibility.Hidden;

            return motionTask;
        }

        /// <summary>
        /// 桌面模式下的浮动工具栏边距动画处理
        /// </summary>
        public async void PureViewboxFloatingBarMarginAnimationInDesktopMode()
        {
            // 在白板模式下不执行浮动栏动画
            if (currentMode == 1)
            {
                return;
            }

            // 折叠态否决：本方法只负责“展开/居中”，折叠期间执行会把折叠位置覆盖成屏幕内的位置。
            if (isFloatingBarFolded)
            {
                return;
            }

            // 与 ViewboxFloatingBarMarginAnimationAsync 共用版本号：后发起的写值获胜。
            // 本方法的最终 Margin 在 349ms 后才写，期间若有折叠过渡（或另一次居中）发起，必须作废。
            int myVersion = Interlocked.Increment(ref _marginAnimationVersion);

            Task pendingMotion = Task.CompletedTask;
            await Dispatcher.InvokeAsync(() =>
            {
                if (isFloatingBarFolded)
                {
                    return;
                }

                ViewboxFloatingBar.Visibility = Visibility.Visible;
                ViewboxFloatingBar.UpdateLayout();
                isViewboxFloatingBarMarginAnimationRunning = true;

                double dpiScaleX = 1, dpiScaleY = 1;
                var source = PresentationSource.FromVisual(this);
                if (source != null)
                {
                    dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                    dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
                }

                var screen = GetFloatingBarTargetScreen();
                double screenWidth, screenHeight;
                double toolbarHeight;
                double screenBoundsWidth = screen.Bounds.Width / dpiScaleX;
                double topInset = 0, leftInset = 0;
                if (UseWorkingAreaForFloatingBar)
                {
                    screenWidth = screen.WorkingArea.Width / dpiScaleX;
                    screenHeight = screen.WorkingArea.Height / dpiScaleY;
                    toolbarHeight = 0;
                }
                else
                {
                    screenWidth = screen.Bounds.Width / dpiScaleX;
                    screenHeight = screen.Bounds.Height / dpiScaleY;
                    toolbarHeight = ForegroundWindowInfo.GetTaskbarHeight(screen, dpiScaleY);
                    topInset = Math.Max(0, (screen.WorkingArea.Top - screen.Bounds.Top) / dpiScaleY);
                    leftInset = Math.Max(0, (screen.WorkingArea.Left - screen.Bounds.Left) / dpiScaleX);
                }
                double rightDockScreenWidth = UseWorkingAreaForFloatingBar ? screenWidth : screenBoundsWidth;

                double baseWidth = GetElementWidthForFloatingBar(ViewboxFloatingBar, 200);
                if (baseWidth <= 0)
                {
                    baseWidth = 200;
                    LogHelper.WriteLogToFile($"浮动栏宽度无法获取，使用估算值: {baseWidth}");
                }
                double floatingBarWidth = baseWidth * ViewboxFloatingBarScaleTransform.ScaleX;

                double baseHeight = GetElementHeightForFloatingBar(ViewboxFloatingBar, 58);
                if (baseHeight <= 0)
                {
                    baseHeight = 58;
                }
                double floatingBarHeight = baseHeight * ViewboxFloatingBarScaleTransform.ScaleY;


                if (!IsVerticalToolbar && QuickColorPalette?.Visibility == Visibility.Visible)
                {
                    if (Settings.Appearance.QuickColorPaletteDisplayMode == 0)
                    {
                        floatingBarWidth = Math.Max(floatingBarWidth, 140 * ViewboxFloatingBarScaleTransform.ScaleX);
                    }
                    else
                    {
                        floatingBarWidth = Math.Max(floatingBarWidth, 86 * ViewboxFloatingBarScaleTransform.ScaleX);
                    }
                }

                var toolbarPosition = Settings.Appearance.ToolbarPosition;
                pos = ComputeDefaultDockedFloatingBarPosition(
                    toolbarPosition,
                    floatingBarWidth,
                    floatingBarHeight,
                    screenWidth,
                    screenHeight,
                    rightDockScreenWidth,
                    toolbarHeight,
                    topInset,
                    leftInset,
                    isPptScene: false,
                    ViewboxFloatingBarScaleTransform.ScaleX,
                    ViewboxFloatingBarScaleTransform.ScaleY);

                pos = ResolveExpandedFloatingBarPosition(pos, pointDesktop,
                    floatingBarWidth, floatingBarHeight, screenWidth, screenHeight);

                // 布局一次落到终点，位移交给弹簧在合成线程上收敛。
                pendingMotion = MoveFloatingBarTo(new Thickness(pos.X, pos.Y, 0, -20), animate: true);
            });

            // 等弹簧自然静止，不再拍 349ms 的固定延时
            await pendingMotion;

            if (isFloatingBarFolded || myVersion != Volatile.Read(ref _marginAnimationVersion))
            {
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                isViewboxFloatingBarMarginAnimationRunning = false;

                if (!string.IsNullOrEmpty(_currentToolMode))
                {
                    SetFloatingBarHighlightPosition(_currentToolMode);
                }
            });
        }

        /// <summary>
        /// PPT模式下的浮动工具栏边距动画处理
        /// </summary>
        /// <param name="isRetry">是否为重试操作</param>
        public async void PureViewboxFloatingBarMarginAnimationInPPTMode(bool isRetry = false)
        {
            // 新增：在白板模式下不执行浮动栏动画
            if (currentMode == 1)
            {
                return;
            }

            // 折叠态否决：折叠期间不允许按 PPT 贴边位置把工具栏拉回屏幕内。
            if (isFloatingBarFolded)
            {
                return;
            }

            // 与 ViewboxFloatingBarMarginAnimationAsync 共用版本号：后发起的写值获胜。
            int myVersion = Interlocked.Increment(ref _marginAnimationVersion);

            Task pendingMotion = Task.CompletedTask;
            await Dispatcher.InvokeAsync(() =>
            {
                if (isFloatingBarFolded)
                {
                    return;
                }

                ViewboxFloatingBar.Visibility = Visibility.Visible;
                ViewboxFloatingBar.UpdateLayout();
                isViewboxFloatingBarMarginAnimationRunning = true;

                double dpiScaleX = 1, dpiScaleY = 1;
                var source = PresentationSource.FromVisual(this);
                if (source != null)
                {
                    dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                    dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
                }

                var screen = GetFloatingBarTargetScreen();
                double screenWidth = screen.Bounds.Width / dpiScaleX, screenHeight = screen.Bounds.Height / dpiScaleY;
                // 仅计算Windows任务栏高度，不考虑其他程序对工作区的影响
                var toolbarHeight = ForegroundWindowInfo.GetTaskbarHeight(screen, dpiScaleY);

                // 计算浮动栏位置，考虑快捷调色盘的显示状态
                // 使用更可靠的方法获取浮动栏宽度
                double baseWidth = GetElementWidthForFloatingBar(ViewboxFloatingBar, 200);
                if (baseWidth <= 0)
                {
                    baseWidth = 200;
                    LogHelper.WriteLogToFile($"浮动栏宽度无法获取，使用估算值: {baseWidth}");
                }
                double floatingBarWidth = baseWidth * ViewboxFloatingBarScaleTransform.ScaleX;

                double baseHeight = GetElementHeightForFloatingBar(ViewboxFloatingBar, 58);
                if (baseHeight <= 0) baseHeight = 58;
                double floatingBarHeight = baseHeight * ViewboxFloatingBarScaleTransform.ScaleY;


                if (!IsVerticalToolbar && QuickColorPalette?.Visibility == Visibility.Visible)
                {
                    if (Settings.Appearance.QuickColorPaletteDisplayMode == 0)
                    {
                        floatingBarWidth = Math.Max(floatingBarWidth, 140 * ViewboxFloatingBarScaleTransform.ScaleX);
                    }
                    else
                    {
                        floatingBarWidth = Math.Max(floatingBarWidth, 86 * ViewboxFloatingBarScaleTransform.ScaleX);
                    }
                }

                var toolbarPosition = Settings.Appearance.ToolbarPosition;
                pos = ComputeDefaultDockedFloatingBarPosition(
                    toolbarPosition,
                    floatingBarWidth,
                    floatingBarHeight,
                    screenWidth,
                    screenHeight,
                    screenWidth,
                    toolbarHeight,
                    topInset: 0,
                    leftInset: 0,
                    isPptScene: true,
                    ViewboxFloatingBarScaleTransform.ScaleX,
                    ViewboxFloatingBarScaleTransform.ScaleY);

                pos = ResolveExpandedFloatingBarPosition(pos, pointPPT,
                    floatingBarWidth, floatingBarHeight, screenWidth, screenHeight);

                // 布局一次落到终点，位移交给弹簧在合成线程上收敛。
                pendingMotion = MoveFloatingBarTo(new Thickness(pos.X, pos.Y, 0, -20), animate: true);
            });

            // 等弹簧自然静止，不再拍 349ms 的固定延时
            await pendingMotion;

            if (isFloatingBarFolded || myVersion != Volatile.Read(ref _marginAnimationVersion))
            {
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                isViewboxFloatingBarMarginAnimationRunning = false;

                if (!string.IsNullOrEmpty(_currentToolMode))
                {
                    SetFloatingBarHighlightPosition(_currentToolMode);
                }
            });

            if (Settings.ModeSettings.IsPPTOnlyMode && !isRetry)
            {
                await Task.Delay(2000); // 等待动画完成后再检查

                bool isFloatingBarVisible = false;
                await Dispatcher.InvokeAsync(() =>
                {
                    // 检查浮动栏是否真的显示了
                    isFloatingBarVisible = ViewboxFloatingBar.Visibility == Visibility.Visible &&
                                          FloatingBarTargetMargin.Left >= 0 &&
                                          FloatingBarTargetMargin.Top >= 0;
                });

                if (!isFloatingBarVisible)
                {
                    PureViewboxFloatingBarMarginAnimationInPPTMode(true);
                }
            }
        }

        private Screen GetFloatingBarTargetScreen()
        {
            try
            {
                if (Settings.Advanced.EnableMultiScreenSupport &&
                    Settings.Advanced.FollowMouseForScreenSelection &&
                    ScreenDetectionHelper.HasMultipleScreens())
                {
                    var mouseScreen = Screen.FromPoint(System.Windows.Forms.Control.MousePosition);
                    if (mouseScreen != null)
                    {
                        return mouseScreen;
                    }
                }

                var windowHandle = new WindowInteropHelper(this).Handle;
                return Screen.FromHandle(windowHandle);
            }
            catch
            {
                return Screen.PrimaryScreen;
            }
        }

        private Screen GetCurrentFloatingBarScreen()
        {
            try
            {
                if (ViewboxFloatingBar == null || !IsLoaded)
                {
                    return null;
                }

                var center = ViewboxFloatingBar.PointToScreen(new Point(
                    Math.Max(0, ViewboxFloatingBar.ActualWidth / 2),
                    Math.Max(0, ViewboxFloatingBar.ActualHeight / 2)));
                return Screen.FromPoint(new System.Drawing.Point((int)center.X, (int)center.Y));
            }
            catch
            {
                return null;
            }
        }

        internal void RefreshFloatingBarScreenFollowState()
        {
            try
            {
                var enableFollow = Settings.Advanced.EnableMultiScreenSupport &&
                                   Settings.Advanced.FollowMouseForScreenSelection &&
                                   ScreenDetectionHelper.HasMultipleScreens();

                if (!enableFollow)
                {
                    _floatingBarScreenFollowTimer?.Stop();
                    _lastFloatingBarScreenDeviceName = null;
                    return;
                }

                if (_floatingBarScreenFollowTimer == null)
                {
                    _floatingBarScreenFollowTimer = new DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(350)
                    };
                    _floatingBarScreenFollowTimer.Tick += FloatingBarScreenFollowTimer_Tick;
                }

                _lastFloatingBarScreenDeviceName = GetCurrentFloatingBarScreen()?.DeviceName;
                _lastCanvasScreenDeviceName = _lastFloatingBarScreenDeviceName;

                if (!_floatingBarScreenFollowTimer.IsEnabled)
                {
                    _floatingBarScreenFollowTimer.Start();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"刷新浮动栏多屏跟随状态失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private async void FloatingBarScreenFollowTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                if (!Settings.Advanced.EnableMultiScreenSupport ||
                    !Settings.Advanced.FollowMouseForScreenSelection ||
                    !ScreenDetectionHelper.HasMultipleScreens())
                {
                    _floatingBarScreenFollowTimer?.Stop();
                    _lastFloatingBarScreenDeviceName = null;
                    return;
                }

                if (currentMode == 1 || isFloatingBarFolded || isFloatingBarChangingHideMode ||
                    isDragDropInEffect || ViewboxFloatingBar.Visibility != Visibility.Visible)
                {
                    return;
                }

                var mouseScreen = Screen.FromPoint(System.Windows.Forms.Control.MousePosition);
                var currentFloatingBarScreen = GetCurrentFloatingBarScreen();

                if (mouseScreen == null || currentFloatingBarScreen == null)
                {
                    return;
                }

                if (mouseScreen.DeviceName == currentFloatingBarScreen.DeviceName)
                {
                    _lastFloatingBarScreenDeviceName = currentFloatingBarScreen.DeviceName;
                    return;
                }

                if (mouseScreen.DeviceName == _lastFloatingBarScreenDeviceName)
                {
                    return;
                }

                // Wait for the canvas and WPF DPI transition before placing the toolbar.
                if (!await RebuildCanvasOnTargetScreenAsync(mouseScreen))
                {
                    return;
                }

                // The pointer may have crossed another display while the transition was
                // processed. Let the next timer tick handle the newer target.
                var latestMouseScreen = Screen.FromPoint(System.Windows.Forms.Control.MousePosition);
                if (latestMouseScreen == null || latestMouseScreen.DeviceName != mouseScreen.DeviceName)
                {
                    _lastFloatingBarScreenDeviceName = GetCurrentFloatingBarScreen()?.DeviceName;
                    return;
                }

                _lastFloatingBarScreenDeviceName = mouseScreen.DeviceName;
                if (IsInPPTPresentationMode)
                {
                    PureViewboxFloatingBarMarginAnimationInPPTMode();
                }
                else
                {
                    PureViewboxFloatingBarMarginAnimationInDesktopMode();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"浮动栏跨屏跟随失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
        private static extern uint GetDpiForWindowForScreenSync(IntPtr hWnd);

        /// <summary>
        /// Move the overlay window first, then read its DPI after WPF has processed the
        /// monitor transition. Screen.Bounds is in device pixels while InkCanvas dimensions
        /// are WPF DIPs; using the source monitor's DPI mis-sizes the canvas on mixed-DPI setups.
        /// </summary>
        private async Task<bool> RebuildCanvasOnTargetScreenAsync(Screen targetScreen)
        {
            if (targetScreen == null || _isRebuildingCanvasForScreen)
            {
                return false;
            }

            if (_lastCanvasScreenDeviceName == targetScreen.DeviceName)
            {
                return true;
            }

            _isRebuildingCanvasForScreen = true;
            try
            {
                var windowHandle = new WindowInteropHelper(this).Handle;
                if (windowHandle == IntPtr.Zero)
                {
                    return false;
                }

                // MoveWindow uses physical screen coordinates and dimensions.
                MainWindow.MoveWindow(
                    windowHandle,
                    targetScreen.Bounds.X,
                    targetScreen.Bounds.Y,
                    targetScreen.Bounds.Width,
                    targetScreen.Bounds.Height,
                    true);

                // Let WM_DPICHANGED and WPF's layout invalidation run before converting
                // the target monitor's physical bounds to WPF device-independent units.
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

                double dpiScaleX = 1;
                double dpiScaleY = 1;
                bool dpiResolved = false;
                try
                {
                    uint dpi = GetDpiForWindowForScreenSync(windowHandle);
                    if (dpi > 0)
                    {
                        dpiScaleX = dpi / 96d;
                        dpiScaleY = dpi / 96d;
                        dpiResolved = true;
                    }
                }
                catch (EntryPointNotFoundException)
                {
                    // Older Windows versions may not expose GetDpiForWindow.
                }

                if (!dpiResolved)
                {
                    var source = PresentationSource.FromVisual(this);
                    if (source?.CompositionTarget != null)
                    {
                        dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                        dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
                    }
                }

                if (dpiScaleX <= 0 || double.IsNaN(dpiScaleX) || double.IsInfinity(dpiScaleX))
                    dpiScaleX = 1;
                if (dpiScaleY <= 0 || double.IsNaN(dpiScaleY) || double.IsInfinity(dpiScaleY))
                    dpiScaleY = 1;

                // Screen bounds are physical pixels; WPF element dimensions are DIPs.
                inkCanvas.Width = targetScreen.Bounds.Width / dpiScaleX;
                inkCanvas.Height = targetScreen.Bounds.Height / dpiScaleY;
                inkCanvas.InvalidateMeasure();
                inkCanvas.InvalidateArrange();

                if (GridInkCanvasSelectionCover != null)
                {
                    GridInkCanvasSelectionCover.Width = inkCanvas.Width;
                    GridInkCanvasSelectionCover.Height = inkCanvas.Height;
                    GridInkCanvasSelectionCover.InvalidateMeasure();
                    GridInkCanvasSelectionCover.InvalidateArrange();
                }

                inkCanvas.UpdateLayout();
                GridInkCanvasSelectionCover?.UpdateLayout();

                _lastCanvasScreenDeviceName = targetScreen.DeviceName;
                _lastFloatingBarSizeCacheTime = DateTime.MinValue;
                RefreshFloatingBarSizeCache(true);

                LogHelper.WriteLogToFile(
                    $"多屏画布切换完成: {targetScreen.DeviceName}, DPI={dpiScaleX:0.##}x{dpiScaleY:0.##}, " +
                    $"Canvas={inkCanvas.Width:0.##}x{inkCanvas.Height:0.##}",
                    LogHelper.LogType.Info);
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"在新屏重建画布失败: {ex.Message}", LogHelper.LogType.Warning);
                return false;
            }
            finally
            {
                _isRebuildingCanvasForScreen = false;
            }
        }

        /// <summary>
        /// 光标图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal async void CursorIcon_Click(object sender, MouseButtonEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;

            // 用户显式切到鼠标，缩略图导航的自动恢复不再需要（也不该覆盖用户的选择）
            StopPPTNavStatePolling();
            IsCommentMode = false;
            IsSlideNavigationOpen = false;

            if (lastBorderMouseDownObject is Panel panel)
                panel.Background = new SolidColorBrush(Colors.Transparent);

            // 禁用高级橡皮擦系统
            DisableEraserOverlay();
            SetCurrentToolMode(InkCanvasEditingMode.None);

            UpdateCurrentToolMode("cursor");

            SetFloatingBarHighlightPosition("cursor");

            // 切换前自动截图保存墨迹
            if (inkCanvas.Strokes.Count > 0 &&
                inkCanvas.Strokes.Count > Settings.Automation.MinimumAutomationStrokeNumber)
            {
                if (IsInPPTPresentationMode)
                {
                    var currentSlide = _pptManager?.GetCurrentSlideNumber() ?? 0;
                    var presentationName = _pptManager?.GetPresentationName() ?? "";
                    CaptureAndEnqueueScreenshotSave(true, $"{presentationName}/{currentSlide}_{DateTime.Now:HH-mm-ss}");
                }
                else CaptureAndEnqueueScreenshotSave(true);
            }

            ApplyCursorInputRouting();

            // 点击鼠标按钮退出批注模式时的全屏还原
            RestoreFullScreenOnExitAnnotationMode();

            inkCanvas.Select(new StrokeCollection());
            GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;

            // 视频展台特殊模式下不执行 SaveStrokes/RestoreStrokes，
            // 否则会清空 timeMachine 历史并 Children.Clear() 移除直播帧，
            // 导致撤销变灰色且视频预览消失
            if (currentMode != 0 && !_isVideoPresenterSpecialMode)
            {
                SaveStrokes();
                RestoreStrokes();
            }

            UpdateToolbarComponentVisibility();

            // 注意：快捷调色盘的可见性现在完全由工具栏规则集管理，不需要手动设置

            // 折叠态下不执行居中：启动初始化会以 (null, null) 程序化触发一次"切鼠标"，
            // 此时折叠动画可能尚未落地——若在这里发起展开居中，会把折叠位置覆盖掉
            // （折叠标志保持 true，但工具栏被拉回屏幕内）。
            // 折叠态外观跑偏由 IsFoldedAppearanceIntact / RestoreFoldedAppearance 负责修复，
            // 这里只按实时场景落位；50ms 内开始的折叠由 ShowFloatingBar 内部否决。
            if (!isFloatingBarFolded)
            {
                HideSubPanels("cursor", true);
                if (!ToolbarRegistry.IsExtentAnimating)
                {
                    await Task.Delay(50);
                    if (!ToolbarRegistry.IsExtentAnimating)
                        ApplyFloatingBarPlacementForCurrentMode();
                }
            }
        }

        // 鼠标入口与演示结束共用；不截图、不保存墨迹、不异步切换工具。
        internal void ApplyCursorInputRouting()
        {
            if (IsExternalAnnotationActive) { ApplyPresentationAnnotationRouting(); return; }
            // 鼠标工具下如果仍有已选中的图片/SVG，不能把整个 InkCanvas 设为不可命中。
            // 这些元素位于 InkCanvas 的子树中；否则即使元素仍显示、选框仍显示，
            // 元素本身及其透明外接矩形也都收不到拖动事件。
            bool keepSelectedCanvasElementInteractive = currentSelectedElement != null
                && IsBitmapLikeCanvasElement(currentSelectedElement);
            // SVG scenes are hosted inside InkCanvas alongside ordinary annotation strokes.
            // Collapsing InkCanvas for the cursor tool used to hide both the inserted scene
            // and all annotation immediately after the user left the pen tool.  Keep the
            // canvas visually present while a scene exists; it remains click-through unless
            // that scene is currently selected.
            bool keepSecAgentSceneVisible = HasSecAgentSceneElementsOnCanvas();

            if (!IsInPPTPresentationMode)
            {
                if (keepSelectedCanvasElementInteractive)
                {
                    inkCanvas.Visibility = Visibility.Visible;
                    inkCanvas.IsHitTestVisible = true;
                }
                else if (keepSecAgentSceneVisible)
                {
                    inkCanvas.Visibility = Visibility.Visible;
                    inkCanvas.IsHitTestVisible = false;
                }
                else if (Settings.Canvas.HideStrokeWhenSelecting)
                {
                    inkCanvas.Visibility = Visibility.Collapsed;
                }
                else
                {
                    inkCanvas.IsHitTestVisible = false;
                    inkCanvas.Visibility = Visibility.Visible;
                }
            }
            else
            {
                if (keepSelectedCanvasElementInteractive)
                {
                    inkCanvas.Visibility = Visibility.Visible;
                    inkCanvas.IsHitTestVisible = true;
                }
                else if (keepSecAgentSceneVisible)
                {
                    inkCanvas.Visibility = Visibility.Visible;
                    inkCanvas.IsHitTestVisible = false;
                }
                else if (Settings.PowerPointSettings.IsShowStrokeOnSelectInPowerPoint)
                {
                    inkCanvas.Visibility = Visibility.Visible;
                    inkCanvas.IsHitTestVisible = true;
                }
                else
                {
                    if (Settings.Canvas.HideStrokeWhenSelecting)
                    {
                        inkCanvas.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        inkCanvas.IsHitTestVisible = false;
                        inkCanvas.Visibility = Visibility.Visible;
                    }
                }
            }

            GridTransparencyFakeBackground.Opacity = 0;
            GridTransparencyFakeBackground.Background = Brushes.Transparent;
            // Keep the window interactive while an SVG is selected so a click outside its
            // full rectangular hit area can cancel the selection. Once it is cleared,
            // HandleSelectedSecAgentSceneMouseDown restores click-through for the next click.
            if (keepSelectedCanvasElementInteractive)
                SetTransparentNotHitThrough();
            else
                SetTransparentHitThrough();

            GridBackgroundCoverHolder.Visibility = Visibility.Collapsed;

        }

        private void ApplyPenVariant(int variant)
        {
            if (variant == 1)
                SwitchToHighlighterPen(null, null);
            else if (variant == 2)
                SwitchToLaserPen(null, null);
            else
                SwitchToDefaultPen(null, null);
        }

        private void TogglePenPaletteForVariant(FrameworkElement placementTarget)
        {
            var popup = currentMode == 0 ? PenPalette : BoardPenPalette;
            if (popup == null) return;
            if (placementTarget != null)
                popup.PlacementTarget = placementTarget;

            if (AnimationsHelper.IsPopupTargetingOpen(PenPalette)
                || AnimationsHelper.IsPopupTargetingOpen(BoardPenPalette))
            {
                AnimationsHelper.HidePopupWithSlideAndFade(PenPalette);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardPenPalette);
                return;
            }

            HideSubPanels();
            AnimationsHelper.ShowPopupWithSlideAndFade(popup);
            _popupManager?.BringToFront(popup);
        }

        /// <summary>
        /// 分组模式下点击具体的画笔成员时直接切换到对应笔型，不使用整合按钮的“保留上次笔型”逻辑。
        /// </summary>
        internal void PenVariantIcon_Click(int variant, object sender, MouseButtonEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryBlockFrozenPageMutation("切换到画笔")) return;

            var button = sender as ToolbarImageButton;
            if (button != null)
            {
                Pen_Icon = button;
                if (PenPalette != null)
                    PenPalette.PlacementTarget = button;
            }

            var sameVariantActive = IsAnnotating
                                    && inkCanvas.EditingMode == InkCanvasEditingMode.Ink
                                    && penType == variant
                                    && string.Equals(_currentToolMode, "pen", StringComparison.OrdinalIgnoreCase);
            if (sameVariantActive)
            {
                TogglePenPaletteForVariant(button);
                return;
            }

            if (!IsAnnotating || inkCanvas.EditingMode != InkCanvasEditingMode.Ink)
            {
                suppressNextPenPaletteOpen = true;
                PenIcon_Click(null, null);
                suppressNextPenPaletteOpen = false;
            }

            DisableEraserOverlay();
            forceEraser = false;
            forcePointEraser = false;
            drawingShapeMode = 0;
            SetCurrentToolMode(InkCanvasEditingMode.Ink);
            UpdateCurrentToolMode("pen");
            ApplyPenVariant(variant);
            if (button != null)
            {
                Pen_Icon = button;
                if (PenPalette != null)
                    PenPalette.PlacementTarget = button;
            }
            UpdateActivePenIconReference();
            HideSubPanels("pen", true);
        }

        internal void SelectBoardPenVariant(int variant, FrameworkElement sender)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryBlockFrozenPageMutation("切换到画笔")) return;

            var sameVariantActive = IsAnnotating
                                    && inkCanvas.EditingMode == InkCanvasEditingMode.Ink
                                    && penType == variant
                                    && string.Equals(_currentToolMode, "pen", StringComparison.OrdinalIgnoreCase);
            if (sameVariantActive)
            {
                TogglePenPaletteForVariant(sender);
                return;
            }

            DisableEraserOverlay();
            forceEraser = false;
            forcePointEraser = false;
            drawingShapeMode = 0;
            SetCurrentToolMode(InkCanvasEditingMode.Ink);
            UpdateCurrentToolMode("pen");
            ApplyPenVariant(variant);
            if (sender != null && BoardPenPalette != null)
                BoardPenPalette.PlacementTarget = sender;
            HideSubPanels("pen", true);
        }

        /// <summary>
        /// 画笔图标点击事件处理，用于切换到批注模式或显示画笔调色盘
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void PenIcon_Click(object sender, MouseButtonEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;

            TraceToolbarMode("PenIcon_Click begin");
            if (TryBlockFrozenPageMutation("切换到画笔")) return;

            CancelBoardRoamingInteraction();

            if (lastBorderMouseDownObject is Panel panel)
                panel.Background = new SolidColorBrush(Colors.Transparent);

            ClearAllSelection();

            // 禁用高级橡皮擦系统
            DisableEraserOverlay();

            // 停止橡皮擦自动切换计时器（如果正在运行）
            StopEraserAutoSwitchBackTimer();

            bool isRealtimePenState = inkCanvas.EditingMode == InkCanvasEditingMode.None
                                      && ShouldUseRealtimeVelocityBrushTip()
                                      && string.Equals(GetCurrentSelectedMode(), "pen", StringComparison.OrdinalIgnoreCase);
            bool wasInInkMode = inkCanvas.EditingMode == InkCanvasEditingMode.Ink
                                || isRealtimePenState
                                || (Pen_Icon.Background != null
                                    && IsAnnotating
                                    && string.Equals(GetCurrentSelectedMode(), "pen", StringComparison.OrdinalIgnoreCase));
            bool wasHighlighter = drawingAttributes.IsHighlighter;

            if (drawingShapeMode != 0 && !isLongPressSelected)
            {
                return;
            }

            if (Pen_Icon.Background == null || !IsAnnotating)
            {
                if (isLongPressSelected)
                {
                    drawingShapeMode = 0;
                    isLongPressSelected = false;
                }

                // 使用集中化的工具模式切换方法
                SetCurrentToolMode(InkCanvasEditingMode.Ink);

                // 更新模式缓存
                UpdateCurrentToolMode("pen");

                GridTransparencyFakeBackground.Opacity = 1;
                GridTransparencyFakeBackground.Background = new SolidColorBrush(StringToColor("#01FFFFFF"));
                SetTransparentNotHitThrough();

                inkCanvas.IsHitTestVisible = true;
                inkCanvas.Visibility = Visibility.Visible;

                GridBackgroundCoverHolder.Visibility = Visibility.Visible;
                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;

                /*if (forceEraser && currentMode == 0)
                    BtnColorRed_Click(sender, null);*/

                // 进入批注模式时的全屏处理（仅当未应用过全屏处理时）
                if (IsAvoidFullScreenEnabled && !isFullScreenApplied)
                {
                    // 设置为画板模式，允许全屏操作
                    AvoidFullScreenHelper.SetBoardMode(true);
                    Dispatcher.BeginInvoke(new Action(() =>
                        AvoidFullScreenHelper.ApplyBoardBounds(this)),
                        DispatcherPriority.ApplicationIdle);

                    isFullScreenApplied = true; // 标记已应用全屏处理
                }

                UpdateToolbarComponentVisibility();
                // 使用集中化的工具模式切换方法
                SetCurrentToolMode(InkCanvasEditingMode.Ink);

                UpdateCurrentToolMode("pen");

                // 注意：快捷调色盘的可见性和显示模式现在完全由工具栏系统管理
                // 不需要手动设置，UpdateToolbarComponentVisibility 会处理好

                SetFloatingBarHighlightPosition("pen");

                UpdateBoardPenIconColor();

                forceEraser = false;
                forcePointEraser = false;
                drawingShapeMode = 0;

                // 保持之前的笔类型状态，而不是强制重置
                if (!wasHighlighter && penType != 2)
                {
                    penType = 0;
                    drawingAttributes.IsHighlighter = false;
                    drawingAttributes.StylusTip = StylusTip.Ellipse;
                    Settings.Canvas.EnableInkFade = false;
                    if (_inkFadeManager != null)
                        _inkFadeManager.IsEnabled = false;
                }
                else if (penType == 1)
                {
                    drawingAttributes.IsHighlighter = !Settings.Canvas.HighlighterOverlapEnabled;
                    drawingAttributes.StylusTip = StylusTip.Rectangle;
                    drawingAttributes.Width = Settings.Canvas.HighlighterWidth / 2;
                    drawingAttributes.Height = Settings.Canvas.HighlighterWidth;
                    Settings.Canvas.EnableInkFade = false;
                    if (_inkFadeManager != null)
                        _inkFadeManager.IsEnabled = false;
                }
                // 如果之前是激光笔模式，则保持激光笔属性
                else if (penType == 2)
                {
                    ApplyLaserPenModeCore(refreshUi: false, updateIndicators: false);
                }

                ColorSwitchCheck();
                HideSubPanels("pen", true);
            }
            else
            {
                if (wasInInkMode)
                {
                    if (forceEraser)
                    {
                        // 从橡皮擦模式切换过来，保持之前的笔类型状态
                        forceEraser = false;
                        forcePointEraser = false;
                        drawingShapeMode = 0;

                        // 保持之前的笔类型状态，而不是强制重置
                        if (!wasHighlighter && penType != 2)
                        {
                            penType = 0;
                            drawingAttributes.IsHighlighter = false;
                            drawingAttributes.StylusTip = StylusTip.Ellipse;
                            Settings.Canvas.EnableInkFade = false;
                            if (_inkFadeManager != null)
                                _inkFadeManager.IsEnabled = false;
                        }
                        else if (penType == 1)
                        {
                            drawingAttributes.IsHighlighter = !Settings.Canvas.HighlighterOverlapEnabled;
                            drawingAttributes.StylusTip = StylusTip.Rectangle;
                            drawingAttributes.Width = Settings.Canvas.HighlighterWidth / 2;
                            drawingAttributes.Height = Settings.Canvas.HighlighterWidth;
                            Settings.Canvas.EnableInkFade = false;
                            if (_inkFadeManager != null)
                                _inkFadeManager.IsEnabled = false;
                        }
                        // 如果之前是激光笔模式，则保持激光笔属性
                        else if (penType == 2)
                        {
                            ApplyLaserPenModeCore(refreshUi: false, updateIndicators: false);
                        }

                        // 在非白板模式下，从线擦切换到批注时不直接弹出子面板
                        if (currentMode != 1)
                        {
                            HideSubPanels("pen", true);
                            return;
                        }
                    }

                    if (AnimationsHelper.IsPopupTargetingOpen(PenPalette)
                        || AnimationsHelper.IsPopupTargetingOpen(BoardPenPalette))
                    {
                        AnimationsHelper.HidePopupWithSlideAndFade(PenPalette);
                        AnimationsHelper.HidePopupWithSlideAndFade(BoardPenPalette);
                    }
                    else if (suppressNextPenPaletteOpen)
                    {
                        suppressNextPenPaletteOpen = false;
                        HideSubPanels("pen", true);
                    }
                    else
                    {
                        HideSubPanels();
                        if (currentMode == 0)
                        {
                            AnimationsHelper.ShowPopupWithSlideAndFade(PenPalette);
                            _popupManager?.BringToFront(PenPalette);
                        }
                        else
                        {
                            AnimationsHelper.ShowPopupWithSlideAndFade(BoardPenPalette);
                            _popupManager?.BringToFront(BoardPenPalette);
                        }
                    }
                }
                else
                {
                    // 工具模式切换只改变输入路由，不能把当前页导出到白板槽：
                    // SaveStrokes() 会清空 timeMachine，导致切回笔后撤销/重做同时失效。
                    // 使用集中化的工具模式切换方法
                    SetCurrentToolMode(InkCanvasEditingMode.Ink);

                    // 更新模式缓存
                    UpdateCurrentToolMode("pen");

                    UpdateBoardPenIconColor();

                    forceEraser = false;
                    forcePointEraser = false;
                    drawingShapeMode = 0;

                    // 保持之前的笔类型状态，而不是强制重置
                    if (!wasHighlighter && penType != 2)
                    {
                        penType = 0;
                        drawingAttributes.IsHighlighter = false;
                        drawingAttributes.StylusTip = StylusTip.Ellipse;
                        Settings.Canvas.EnableInkFade = false;
                        if (_inkFadeManager != null)
                            _inkFadeManager.IsEnabled = false;
                    }
                    else if (penType == 1)
                    {
                        drawingAttributes.IsHighlighter = !Settings.Canvas.HighlighterOverlapEnabled;
                        drawingAttributes.StylusTip = StylusTip.Rectangle;
                        drawingAttributes.Width = Settings.Canvas.HighlighterWidth / 2;
                        drawingAttributes.Height = Settings.Canvas.HighlighterWidth;
                        Settings.Canvas.EnableInkFade = false;
                        if (_inkFadeManager != null)
                            _inkFadeManager.IsEnabled = false;
                    }
                    // 如果之前是激光笔模式，则保持激光笔属性
                    else if (penType == 2)
                    {
                        drawingAttributes.IsHighlighter = false;
                        drawingAttributes.StylusTip = StylusTip.Ellipse;
                        drawingAttributes.Width = Settings.Canvas.LaserPenWidth;
                        drawingAttributes.Height = Settings.Canvas.LaserPenWidth;
                        Settings.Canvas.EnableInkFade = true;
                        if (_inkFadeManager != null)
                        {
                            _inkFadeManager.IsEnabled = true;
                            _inkFadeManager.UpdateFadeTime(Settings.Canvas.InkFadeTime);
                            _inkFadeManager.UpdateFadeSpeedMultiplier(Settings.Canvas.InkFadeSpeedMultiplier);
                        }
                    }

                    ColorSwitchCheck();
                    HideSubPanels("pen", true);
                }
            }


            forceEraser = false;
            forcePointEraser = false;
            drawingShapeMode = 0;
            EnsureRealtimeStylusPipelineBinding();
        }

        /// <summary>
        /// 颜色主题切换鼠标释放事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        private void ColorThemeSwitch_MouseUp(object sender, MouseButtonEventArgs e)
        {
            isUselightThemeColor = !isUselightThemeColor;
            if (currentMode == 0) isDesktopUselightThemeColor = isUselightThemeColor;
            CheckColorTheme();
        }

        private string ApplyIntegratedEraserTypeCore(int eraserType)
        {
            _integratedEraserType = eraserType == 1 ? 1 : 0;
            drawingShapeMode = 0;

            if (_integratedEraserType == 1)
            {
                DisableEraserOverlay();
                forceEraser = true;
                forcePointEraser = false;
                inkCanvas.EraserShape = new EllipseStylusShape(5, 5);
                SetCurrentToolMode(InkCanvasEditingMode.EraseByStroke);
                UpdateCurrentToolMode("eraserByStrokes");
                inkCanvas_EditingModeChanged(inkCanvas, null);
                CancelSingleFingerDragMode();
                return "eraserByStrokes";
            }

            forceEraser = false;
            forcePointEraser = true;
            EnableEraserOverlay();
            SetCurrentToolMode(InkCanvasEditingMode.EraseByPoint);
            UpdateCurrentToolMode("eraser");
            ApplyAdvancedEraserShape();
            SetCursorBasedOnEditingMode(inkCanvas);
            if (Settings.Canvas.EnableEraserAutoSwitchBack)
                StopEraserAutoSwitchBackTimer();
            return "eraser";
        }

        private void ConfigureIntegratedEraserPopups(bool integrated, int selectedIndex)
        {
            _isUpdatingIntegratedEraserTabs = true;
            try
            {
                EraserPopupContent?.ConfigureToolTabs(integrated, selectedIndex);
                BoardEraserPopupContent?.ConfigureToolTabs(integrated, selectedIndex);
            }
            finally
            {
                _isUpdatingIntegratedEraserTabs = false;
            }
        }

        private void SyncIntegratedEraserPopupTab(int selectedIndex)
        {
            _isUpdatingIntegratedEraserTabs = true;
            try
            {
                if (EraserPopupContent != null)
                    EraserPopupContent.SelectedToolIndex = selectedIndex;
                if (BoardEraserPopupContent != null)
                    BoardEraserPopupContent.SelectedToolIndex = selectedIndex;
            }
            finally
            {
                _isUpdatingIntegratedEraserTabs = false;
            }
        }

        private void OnIntegratedEraserTabSelectionChanged(EraserPopupContent content, int selectedIndex)
        {
            if (_isUpdatingIntegratedEraserTabs || content == null || !content.IntegratedMode) return;

            var mode = ApplyIntegratedEraserTypeCore(selectedIndex);
            HideSubPanels(mode, autoAlignCenter: false, hidePopups: false);
            SyncIntegratedEraserPopupTab(_integratedEraserType);
        }

        internal void HandleIntegratedEraserClick(FrameworkElement sender, MouseButtonEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryBlockFrozenPageMutation("切换到橡皮擦")) return;

            var popup = currentMode == 0 ? EraserSizePanel : BoardEraserSizePanel;
            var isEraserMode = inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                               || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke;
            if (isEraserMode)
            {
                if (AnimationsHelper.IsPopupTargetingOpen(popup))
                {
                    AnimationsHelper.HidePopupWithSlideAndFade(popup);
                    return;
                }

                _integratedEraserType = inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke ? 1 : 0;
                ConfigureIntegratedEraserPopups(true, _integratedEraserType);
                if (sender != null && popup != null)
                    popup.PlacementTarget = sender;
                HideSubPanels();
                AnimationsHelper.ShowPopupWithSlideAndFade(popup);
                _popupManager?.BringToFront(popup);
                return;
            }

            if (!IsAnnotating)
                PenIcon_Click(sender as ToolbarImageButton, e);

            var mode = ApplyIntegratedEraserTypeCore(_integratedEraserType);
            ConfigureIntegratedEraserPopups(true, _integratedEraserType);
            HideSubPanels(mode, true);
        }

        /// <summary>
        /// 橡皮擦图标点击事件处理，用于切换到橡皮擦模式或显示橡皮擦尺寸面板
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void EraserIcon_Click(object sender, MouseButtonEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryBlockFrozenPageMutation("切换到橡皮擦")) return;
            if (sender is DependencyObject eraserView
                && ToolGroupViewProperties.GetIntegratedEraser(eraserView))
            {
                HandleIntegratedEraserClick(sender as FrameworkElement, e);
                return;
            }

            bool isAlreadyEraser = inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint;
            bool eraserSizePanelWasOpen =
                AnimationsHelper.IsPopupTargetingOpen(EraserSizePanel)
                || AnimationsHelper.IsPopupTargetingOpen(BoardEraserSizePanel);
            _integratedEraserType = 0;
            forceEraser = false;
            forcePointEraser = true;
            drawingShapeMode = 0;

            // 如果当前不在批注模式，先切换到批注模式
            if (!IsAnnotating)
            {
                PenIcon_Click(sender, e);
            }

            if (!isAlreadyEraser)
            {
                ResetTouchStates();
            }

            // 启用新的高级橡皮擦系统
            EnableEraserOverlay();

            // 使用新的高级橡皮擦系统
            // 使用集中化的工具模式切换方法
            SetCurrentToolMode(InkCanvasEditingMode.EraseByPoint);

            // 更新模式缓存
            UpdateCurrentToolMode("eraser");

            ApplyAdvancedEraserShape(); // 使用新的橡皮擦形状应用方法
            SetCursorBasedOnEditingMode(inkCanvas);
            HideSubPanels("eraser"); // 高亮橡皮按钮
            Trace.WriteLine($"Eraser: Eraser button clicked, current size: {eraserWidth}, circle: {isEraserCircleShape}");

            // 如果启用了橡皮擦自动切换功能，停止之前的计时器（如果正在运行）
            if (Settings.Canvas.EnableEraserAutoSwitchBack)
            {
                StopEraserAutoSwitchBackTimer();
            }

            if (isAlreadyEraser && !eraserSizePanelWasOpen)
            {
                ConfigureIntegratedEraserPopups(false, 0);
                if (currentMode == 0)
                {
                    AnimationsHelper.ShowPopupWithSlideAndFade(EraserSizePanel);
                    _popupManager?.BringToFront(EraserSizePanel);
                }
                else
                {
                    AnimationsHelper.ShowPopupWithSlideAndFade(BoardEraserSizePanel);
                    _popupManager?.BringToFront(BoardEraserSizePanel);
                }
            }
        }

        /// <summary>
        /// 白板模式下的橡皮擦图标点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        private void BoardEraserIcon_Click(object sender, RoutedEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryBlockFrozenPageMutation("切换到橡皮擦")) return;

            bool isAlreadyEraser = inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint;
            bool eraserSizePanelWasOpen =
                AnimationsHelper.IsPopupTargetingOpen(BoardEraserSizePanel)
                || AnimationsHelper.IsPopupTargetingOpen(EraserSizePanel);
            _integratedEraserType = 0;
            forceEraser = false;
            forcePointEraser = true;
            drawingShapeMode = 0;

            // 启用新的高级橡皮擦系统
            EnableEraserOverlay();

            // 使用新的高级橡皮擦系统
            // 使用集中化的工具模式切换方法
            SetCurrentToolMode(InkCanvasEditingMode.EraseByPoint);

            // 更新模式缓存
            UpdateCurrentToolMode("eraser");

            ApplyAdvancedEraserShape(); // 使用新的橡皮擦形状应用方法
            SetCursorBasedOnEditingMode(inkCanvas);
            HideSubPanels("eraser"); // 高亮橡皮按钮

            // 如果启用了橡皮擦自动切换功能，停止之前的计时器（如果正在运行）
            if (Settings.Canvas.EnableEraserAutoSwitchBack)
            {
                StopEraserAutoSwitchBackTimer();
            }

            if (isAlreadyEraser && !eraserSizePanelWasOpen)
            {
                ConfigureIntegratedEraserPopups(false, 0);
                if (currentMode == 0)
                {
                    AnimationsHelper.ShowPopupWithSlideAndFade(EraserSizePanel);
                    _popupManager?.BringToFront(EraserSizePanel);
                }
                else
                {
                    AnimationsHelper.ShowPopupWithSlideAndFade(BoardEraserSizePanel);
                    _popupManager?.BringToFront(BoardEraserSizePanel);
                }
            }
        }

        /// <summary>
        /// 墨迹擦除图标点击事件处理，用于切换到按笔画擦除模式
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void EraserIconByStrokes_Click(object sender, MouseButtonEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryBlockFrozenPageMutation("切换到线擦")) return;

            // 如果当前不在批注模式，先切换到批注模式
            if (!IsAnnotating)
            {
                PenIcon_Click(sender, e);
            }

            // 禁用高级橡皮擦系统
            DisableEraserOverlay();

            _integratedEraserType = 1;
            forceEraser = true;
            forcePointEraser = false;

            inkCanvas.EraserShape = new EllipseStylusShape(5, 5);
            // 使用集中化的工具模式切换方法
            SetCurrentToolMode(InkCanvasEditingMode.EraseByStroke);

            // 更新模式缓存
            UpdateCurrentToolMode("eraserByStrokes");

            drawingShapeMode = 0;

            // 这样从线擦切换回批注时，可以恢复之前的荧光笔状态
            // penType 和 drawingAttributes 的状态将在 PenIcon_Click 中根据 wasHighlighter 来恢复

            inkCanvas_EditingModeChanged(inkCanvas, null);
            CancelSingleFingerDragMode();

            HideSubPanels("eraserByStrokes");

        }

        /// <summary>
        /// 白板模式下的墨迹擦除图标点击事件处理，用于切换到按笔画擦除模式
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void BoardEraserIconByStrokes_Click(object sender, MouseButtonEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryBlockFrozenPageMutation("切换到线擦")) return;

            // 禁用高级橡皮擦系统
            DisableEraserOverlay();

            _integratedEraserType = 1;
            forceEraser = true;
            forcePointEraser = false;

            inkCanvas.EraserShape = new EllipseStylusShape(5, 5);
            // 使用集中化的工具模式切换方法
            SetCurrentToolMode(InkCanvasEditingMode.EraseByStroke);

            // 更新模式缓存
            UpdateCurrentToolMode("eraserByStrokes");

            drawingShapeMode = 0;

            // 这样从线擦切换回批注时，可以恢复之前的荧光笔状态
            // penType 和 drawingAttributes 的状态将在 PenIcon_Click 中根据 wasHighlighter 来恢复

            inkCanvas_EditingModeChanged(inkCanvas, null);
            CancelSingleFingerDragMode();

            HideSubPanels("eraserByStrokes");
        }

        /// <summary>
        /// 光标删除图标点击事件处理，用于删除选中内容并切换到光标模式
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal void CursorWithDelIcon_Click(object sender, MouseButtonEventArgs e)
        {
            SymbolIconDelete_MouseUp(sender, null);
            CursorIcon_Click(null, null);
        }

        /// <summary>
        /// 将当前绘笔颜色设置为白色并安排在短时间后自动恢复到之前的笔刷。
        /// </summary>
        private void QuickColorWhite_Click(object sender, RoutedEventArgs e)
        {
            SetQuickColor(Colors.White);
            ScheduleBrushAutoRestore();
        }

        /// <summary>
        /// 将快速颜色设置为橙色，并安排稍后自动恢复到先前的画笔颜色。
        /// </summary>
        private void QuickColorOrange_Click(object sender, RoutedEventArgs e)
        {
            SetQuickColor(Color.FromRgb(251, 150, 80)); // 橙色
            ScheduleBrushAutoRestore();
        }

        /// <summary>
        /// 将画笔颜色切换为黄色并安排自动恢复为先前的画笔设置。
        /// </summary>
        private void QuickColorYellow_Click(object sender, RoutedEventArgs e)
        {
            SetQuickColor(Colors.Yellow);
            ScheduleBrushAutoRestore();
        }

        /// <summary>
        /// 将快速颜色设置为黑色并安排在稍后自动恢复为先前的画笔颜色。
        /// </summary>
        private void QuickColorBlack_Click(object sender, RoutedEventArgs e)
        {
            SetQuickColor(Colors.Black);
            ScheduleBrushAutoRestore();
        }

        /// <summary>
        /// 将当前画笔颜色设置为蓝色并安排在一段时间后自动恢复到之前的画笔颜色。
        /// </summary>
        private void QuickColorBlue_Click(object sender, RoutedEventArgs e)
        {
            SetQuickColor(Color.FromRgb(37, 99, 235)); // 蓝色
            ScheduleBrushAutoRestore();
        }

        /// <summary>
        /// 将快速颜色切换为红色，并安排稍后自动恢复为先前的画笔颜色。
        /// </summary>
        private void QuickColorRed_Click(object sender, RoutedEventArgs e)
        {
            SetQuickColor(Colors.Red);
            ScheduleBrushAutoRestore();
        }

        /// <summary>
        /// 将快速颜色切换为绿色并安排在一段时间后自动恢复先前画笔颜色。
        /// </summary>
        private void QuickColorGreen_Click(object sender, RoutedEventArgs e)
        {
            SetQuickColor(Color.FromRgb(22, 163, 74));
            ScheduleBrushAutoRestore();
        }

        /// <summary>
        /// 将当前画笔颜色切换为紫色快捷色并安排自动恢复先前画笔设置。
        /// </summary>
        private void QuickColorPurple_Click(object sender, RoutedEventArgs e)
        {
            SetQuickColor(Color.FromRgb(147, 51, 234));
            ScheduleBrushAutoRestore();
        }

        internal void ApplyQuickColorByName(string colorName)
        {
            var color = colorName switch
            {
                "Black" => Colors.Black,
                "White" => Colors.White,
                "Red" => Colors.Red,
                "Orange" => Color.FromRgb(251, 150, 80),
                "Yellow" => Colors.Yellow,
                "Green" => Color.FromRgb(22, 163, 74),
                "Blue" => Color.FromRgb(37, 99, 235),
                "Purple" => Color.FromRgb(147, 51, 234),
                _ => Colors.Black
            };
            SetQuickColor(color);
            ScheduleBrushAutoRestore();
            RefreshLiquidGlassBarActiveState();
        }

        /// <summary>
        /// 设置并应用快速颜色到当前画笔与相关状态，包括必要时切换到批注模式、更新荧光笔属性与颜色索引、记录桌面/白板的最近颜色，以及刷新调色盘指示器和颜色显示。
        /// </summary>
        /// <param name="color">要应用的颜色。</param>
        /// <remarks>
        /// 此方法会：
        /// - 在非批注模式时切换到绘制（Ink）模式；
        /// - 将指定颜色应用到绘图属性和 InkCanvas 的默认绘图属性；
        /// - 在荧光笔模式下更新荧光笔的内部颜色索引与绘图属性（宽度、笔尖形状、IsHighlighter 等）；
        /// - 根据当前模式（桌面或白板）记录最近使用的颜色索引；
        /// - 更新快速调色盘的选中指示器并刷新颜色显示状态。
        /// </remarks>
        private void SetQuickColor(Color color)
        {
            // 确保当前处于批注模式
            if (inkCanvas.EditingMode != InkCanvasEditingMode.Ink)
            {
                PenIcon_Click(null, null);
            }

            // 设置画笔颜色
            drawingAttributes.Color = color;
            inkCanvas.DefaultDrawingAttributes.Color = color;

            // 如果当前是荧光笔模式，同时更新荧光笔颜色和属性
            if (penType == 1)
            {
                // 根据颜色设置对应的荧光笔颜色索引
                if (color == Colors.White || IsColorSimilar(color, Color.FromRgb(250, 250, 250), 10))
                {
                    highlighterColor = 101; // 白色荧光笔
                }
                else if (color == Colors.Black)
                {
                    highlighterColor = 100; // 黑色荧光笔
                }
                else if (color == Colors.Yellow || IsColorSimilar(color, Color.FromRgb(234, 179, 8)) ||
                         IsColorSimilar(color, Color.FromRgb(250, 204, 21)) ||
                         IsColorSimilar(color, Color.FromRgb(253, 224, 71)))
                {
                    highlighterColor = 103; // 黄色荧光笔
                }
                else if (color == Color.FromRgb(255, 165, 0) || color == Color.FromRgb(251, 150, 80) || IsColorSimilar(color, Color.FromRgb(249, 115, 22), 20) ||
                         IsColorSimilar(color, Color.FromRgb(234, 88, 12), 20) ||
                         IsColorSimilar(color, Color.FromRgb(251, 146, 60), 20) ||
                         IsColorSimilar(color, Color.FromRgb(253, 126, 20), 20))
                {
                    highlighterColor = 109; // 橙色荧光笔
                }
                else if (color == Color.FromRgb(37, 99, 235))
                {
                    highlighterColor = 106; // 蓝色荧光笔
                }
                else if (color == Colors.Red || IsColorSimilar(color, Color.FromRgb(220, 38, 38)) ||
                         IsColorSimilar(color, Color.FromRgb(239, 68, 68)))
                {
                    highlighterColor = 102; // 红色荧光笔
                }
                else if (color == Colors.Green || IsColorSimilar(color, Color.FromRgb(22, 163, 74)))
                {
                    highlighterColor = 104; // 绿色荧光笔
                }
                else if (color == Color.FromRgb(147, 51, 234))
                {
                    highlighterColor = 107; // 紫色荧光笔
                }

                // 确保荧光笔属性正确设置
                drawingAttributes.Width = Settings.Canvas.HighlighterWidth / 2;
                drawingAttributes.Height = Settings.Canvas.HighlighterWidth;
                drawingAttributes.StylusTip = StylusTip.Rectangle;
                drawingAttributes.IsHighlighter = !Settings.Canvas.HighlighterOverlapEnabled;

                inkCanvas.DefaultDrawingAttributes.Width = Settings.Canvas.HighlighterWidth / 2;
                inkCanvas.DefaultDrawingAttributes.Height = Settings.Canvas.HighlighterWidth;
                inkCanvas.DefaultDrawingAttributes.StylusTip = StylusTip.Rectangle;
                inkCanvas.DefaultDrawingAttributes.IsHighlighter = !Settings.Canvas.HighlighterOverlapEnabled;

                // 确保荧光笔颜色索引正确更新
                inkCanvas.DefaultDrawingAttributes.Color = drawingAttributes.Color;
            }

            // 更新颜色状态
            if (currentMode == 0)
            {
                // 桌面模式
                if (color == Colors.White) lastDesktopInkColor = 5;
                else if (color == Color.FromRgb(251, 150, 80)) lastDesktopInkColor = 8; // 橙色
                else if (color == Colors.Yellow) lastDesktopInkColor = 4;
                else if (color == Colors.Black) lastDesktopInkColor = 0;
                else if (color == Color.FromRgb(37, 99, 235)) lastDesktopInkColor = 3; // 蓝色
                else if (color == Colors.Red) lastDesktopInkColor = 1;
                else if (color == Colors.Green || color == Color.FromRgb(22, 163, 74)) lastDesktopInkColor = 2;
                else if (color == Color.FromRgb(147, 51, 234)) lastDesktopInkColor = 6; // 紫色
            }
            else
            {
                // 白板模式
                if (color == Colors.White) lastBoardInkColor = 5;
                else if (color == Color.FromRgb(251, 150, 80)) lastBoardInkColor = 8; // 橙色
                else if (color == Colors.Yellow) lastBoardInkColor = 4;
                else if (color == Colors.Black) lastBoardInkColor = 0;
                else if (color == Color.FromRgb(37, 99, 235)) lastBoardInkColor = 3; // 蓝色
                else if (color == Colors.Red) lastBoardInkColor = 1;
                else if (color == Colors.Green || color == Color.FromRgb(22, 163, 74)) lastBoardInkColor = 2;
                else if (color == Color.FromRgb(147, 51, 234)) lastBoardInkColor = 6; // 紫色
            }

            // 更新快捷调色盘选择指示器
            UpdateQuickColorPaletteIndicator(color);

            // 更新颜色显示
            ColorSwitchCheck();

            // 如果当前是荧光笔模式，调用ColorSwitchCheck确保颜色索引正确更新
            if (penType == 1)
            {
                ColorSwitchCheck();
            }
        }

        /// <summary>
        /// 更新快速调色盘的选中指示器，根据当前选中的颜色显示对应的勾选图标
        /// </summary>
        /// <param name="selectedColor">当前选中的颜色</param>
        private void UpdateQuickColorPaletteIndicator(Color selectedColor)
        {
            var qcp = QuickColorPalette;
            if (qcp == null)
            {
                return;
            }

            int tolerance = (penType == 1) ? 25 : 15;
            qcp.ClearAllChecked();
            qcp.SetCheckedByColor(selectedColor, tolerance);
        }

        /// <summary>
        /// 检查两个颜色是否相似（允许一定的误差范围）
        /// </summary>
        private bool IsColorSimilar(Color color1, Color color2, int tolerance = 15)
        {
            int rDiff = Math.Abs(color1.R - color2.R);
            int gDiff = Math.Abs(color1.G - color2.G);
            int bDiff = Math.Abs(color1.B - color2.B);

            return rDiff <= tolerance && gDiff <= tolerance && bDiff <= tolerance;
        }

        /// <summary>
        /// 选择工具图标鼠标释放事件处理，用于切换到选择模式或选择所有墨迹
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        private void SelectIcon_MouseUp(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("切换到选择工具")) return;

            // 禁用高级橡皮擦系统
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 0;
            inkCanvas.IsManipulationEnabled = false;
            if (inkCanvas.EditingMode == InkCanvasEditingMode.Select)
            {
                var selectedStrokes = new StrokeCollection();
                foreach (var stroke in inkCanvas.Strokes)
                    if (stroke.GetBounds().Width > 0 && stroke.GetBounds().Height > 0)
                        selectedStrokes.Add(stroke);
                inkCanvas.Select(selectedStrokes);
            }
            else
            {
                // 使用集中化的工具模式切换方法
                SetCurrentToolMode(InkCanvasEditingMode.Select);
            }
        }

        /// <summary>
        /// 从图形绘制模式切换到画笔模式的提示处理
        /// </summary>
        private void DrawShapePromptToPen()
        {
            // 图形现在是独立的逻辑工具：无论临时选择还是长按固定，
            // 绘制期间都必须保持 shape 高亮，完成后由状态机决定恢复到哪里。
            HideSubPanels("shape");
        }

        /// <summary>
        /// 关闭工具面板鼠标释放事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        private void CloseBordertools_MouseUp(object sender, MouseButtonEventArgs e)
        {
            HideSubPanels();
        }

        private void CloseBordertools_Click(object sender, RoutedEventArgs e)
        {
            HideSubPanels();
        }

        #region Left Side Panel

        /// <summary>
        /// 手指拖动模式切换按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        public void ToggleFingerDragMode(object sender, RoutedEventArgs e)
        {
            isSingleFingerDragMode = !isSingleFingerDragMode;
        }

        /// <summary>
        /// 撤销按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        private void BtnUndo_Click(object sender, RoutedEventArgs e)
        {
            if (TryPresentationAnnotationCommand("undo")) return;
            ClearAllSelection();

            var item = timeMachine.Undo();
            ApplyHistoryToCanvas(item);
            if (IsBoardRoamingMode)
            {
                RefreshBoardRoamingPopup();
            }
        }

        /// <summary>
        /// 重做按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        private void BtnRedo_Click(object sender, RoutedEventArgs e)
        {
            if (TryPresentationAnnotationCommand("redo")) return;
            ClearAllSelection();

            var item = timeMachine.Redo();
            ApplyHistoryToCanvas(item);
            if (IsBoardRoamingMode)
            {
                RefreshBoardRoamingPopup();
            }
        }

        /// <summary>
        /// 按钮启用状态变更事件处理，用于更新按钮内容的透明度
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">依赖属性变更事件参数</param>
        private void Btn_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!isLoaded) return;
            try
            {
                if (((Button)sender).IsEnabled)
                    ((UIElement)((Button)sender).Content).Opacity = 1;
                else
                    ((UIElement)((Button)sender).Content).Opacity = 0.25;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        #endregion Left Side Panel

        #region Right Side Panel

        public static bool CloseIsFromButton;

        /// <summary>
        /// 退出按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        public void ExitApplication(object sender, RoutedEventArgs e)
        {
            App.IsAppExitByUser = true;
            _forceCloseFromExitOrRestartButton = false;
            // 通过主窗口 Close 进入统一的 Closing 验证流程。
            // Window_Closed 中再显式关闭 Application，确保托盘和隐藏窗口一并退出。
            Close();
        }

        /// <summary>
        /// 重启按钮点击事件处理
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        public void BtnRestart_Click(object sender, RoutedEventArgs e)
        {
            if (Settings.Advanced.IsSecondConfirmWhenShutdownApp)
            {
                if (MessageBoxHelper.Show(this, Properties.MainWindowStrings.Main_CloseConfirm_Level1, "InkCanvasForClass",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.Cancel) return;
                if (MessageBoxHelper.Show(this, Properties.MainWindowStrings.Main_CloseConfirm_Level2, "InkCanvasForClass",
                        MessageBoxButton.OKCancel, MessageBoxImage.Error) == MessageBoxResult.Cancel) return;
                if (MessageBoxHelper.Show(this, Properties.MainWindowStrings.Main_CloseConfirm_Level3, "InkCanvasForClass",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.Cancel) return;
            }

            // 统一走 AppRestartHelper 的重启时序：先释放互斥体 → 启动并观察新实例存活 → 再退出当前实例。
            // 原实现"先以 -m 启动新实例再 Close 旧实例"：新旧实例并存期互斥体无主、
            // 托盘图标/全局热键/Hook 双注册竞态，旧实例退出清理慢时表现为双开残留。
            // （CloseIsFromButton 是 static 且从不复原，原路径设置后用户后续点 X 将永远跳过二次确认。）
            _forceCloseFromExitOrRestartButton = true; // 放行后续 Shutdown 触发的 Closing 验证
            AppRestartHelper.RestartWithCurrentPrivileges();
        }

        /// <summary>
        /// 切换并打开设置面板；在需要时先进行安全密码校验，然后显示设置面板并启动打开动画，同时根据设置暂时调整无焦点模式与遮罩交互状态。
        /// </summary>
        /// <param name="sender">发送者</param>
        /// <param name="e">路由事件参数</param>
        internal async void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            if (Ink_Canvas.SettingsHost.SettingsRoute.ActivateIfOpen())
                return;


            try
            {
                if (Ink_Canvas.Helpers.SecurityManager.IsPasswordRequiredForEnterSettings(Settings))
                {
                    bool ok = await Ink_Canvas.Helpers.SecurityManager.PromptAndVerifyPasswordOrTotpAsync(Settings, this, Properties.MainWindowStrings.Main_EnterSettings, Properties.MainWindowStrings.Main_EnterSettings_Message);
                    if (!ok) return;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"安全密码校验失败: {ex}", LogHelper.LogType.Error);
                return;
            }

            HideSubPanels();
            // 打开设置前退出白板模式并切换到鼠标模式
            if (currentMode != 0) CloseWhiteboardImmediately();
            CursorIcon_Click(null, null);
            Ink_Canvas.SettingsHost.SettingsRoute.Open(null, null, this, Topmost);

        }
        private bool forceEraser;


        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            PerformCanvasClear();
        }

        /// <summary>
        /// 清空画布内容（清屏按钮与长按撤销清屏共用）。
        /// 清屏历史默认由 StrokesChanged 事件路径按 <see cref="TimeMachineHistoryType.Clear"/> 提交；
        /// 长按撤销清屏在调用前已显式提交并置 <see cref="_suppressClearHistoryCommit"/> 抑制重复提交。
        /// </summary>
        /// <param name="preserveClearHistory">
        /// true 时即使「清空墨迹时删除墨迹历史记录」开启也保留本次清屏的撤销记录
        /// （长按撤销清屏使用，保证清屏后仍可通过撤销恢复墨迹）。
        /// </param>
        private void PerformCanvasClear(bool preserveClearHistory = false)
        {
            if (TryPresentationAnnotationCommand("clear")) return;
            if (TryBlockFrozenPageMutation("清空冻结页面内容")) return;
            ClearAllSelection();
            NotifyPluginWhiteboardPageClearing();
            forceEraser = false;
            //BorderClearInDelete.Visibility = Visibility.Collapsed;

            if (currentMode == 0)
            {
                // 先回到画笔再清屏，避免 TimeMachine 的相关 bug 影响
                if (Pen_Icon.Background == null && IsAnnotating)
                    PenIcon_Click(null, null);
            }
            else
            {
                if (Pen_Icon.Background == null) PenIcon_Click(null, null);
            }

            ClearStrokes(false);
            // 保存非笔画元素（如图片）
            var preservedElements = PreserveNonStrokeElements();
            inkCanvas.Children.Clear();
            // 恢复非笔画元素
            RestoreNonStrokeElements(preservedElements);
            ClearSecAgentSceneElements();

            if (Settings.Canvas.ClearCanvasAndClearTimeMachine && !preserveClearHistory)
                timeMachine.ClearStrokeHistory();

            CancelSingleFingerDragMode();
        }

        private bool lastIsInMultiTouchMode;

        private void CancelSingleFingerDragMode()
        {
            if (ToggleSwitchDrawShapeBorderAutoHide.IsOn) CollapseBorderDrawShape();

            GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;

            if (isSingleFingerDragMode) ToggleFingerDragMode(null, null);
        }

        /// <summary>
        /// 重置所有触摸相关状态，
        /// </summary>
        private void ResetTouchStates()
        {
            try
            {
                ResetCanvasGestureInput();
                // 清空触摸点计数器
                dec.Clear();

                ResetPalmEraser();

                // 确保触摸事件能正常响应
                inkCanvas.IsHitTestVisible = true;
                inkCanvas.IsManipulationEnabled = true;

                // 释放所有触摸捕获
                inkCanvas.ReleaseAllTouchCaptures();

                // 恢复UI元素的触摸响应
                ViewboxFloatingBar.IsHitTestVisible = true;
                BlackboardUIGridForInkReplay.IsHitTestVisible = true;


            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"重置触摸状态失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }


        // 退出批注模式时的全屏还原处理
        private void RestoreFullScreenOnExitAnnotationMode()
        {
            if (IsAvoidFullScreenEnabled &&
                isFullScreenApplied &&
                currentMode == 0 && // 不在白板模式
                !IsInPPTPresentationMode) // 不在PPT放映模式
            {
                // 恢复为非画板模式，重新启用全屏限制
                AvoidFullScreenHelper.SetBoardMode(false);

                Dispatcher.BeginInvoke(new Action(() =>
                    AvoidFullScreenHelper.ApplyIdleBounds(this)),
                    DispatcherPriority.ApplicationIdle);

                isFullScreenApplied = false; // 标记全屏处理已还原
            }
        }

        /// <summary>
        /// 在屏幕模式、白板与黑板模式之间切换并同步相关的 UI 状态与资源处理。
        /// </summary>
        /// <remarks>
        /// 切换过程中会保存/清理/恢复画笔轨迹，显示或隐藏白板/黑板面板、手势面板与 PPT 控件，调整主题与悬浮工具栏可见性，处理全屏/工作区尺寸恢复或进入全屏，以及在进入白板时检查剪贴板并显示粘贴提示。该方法还会触发隐藏/显示墨迹画布的逻辑（通过调用 BtnHideInkCanvas_Click）。
        /// </remarks>
        // ================= 按模式独立的工具状态 =================
        // 0=桌面/屏幕，1=白板/黑板，2=视频展台。
        // 工具、编辑模式、几何图形、笔类型、橡皮标记与笔色各自保存，切换模式时恢复目标槽。
        private sealed class ModeToolState
        {
            public bool Valid;
            public string ToolMode = "cursor";
            public InkCanvasEditingMode EditingMode = InkCanvasEditingMode.None;
            public int DrawingShapeMode;
            public int PenType;
            public int HighlighterColor;
            public bool ForceEraser;
            public bool SingleFingerDrag;
            public int InkColor = -1;
        }

        private readonly ModeToolState[] _modeToolStates =
        {
            new ModeToolState(), new ModeToolState(), new ModeToolState()
        };
        private bool _toolStateRestoreQueued;

        /// <summary>当前工具状态属于哪个模式槽：0 桌面、1 白板/黑板、2 视频展台。</summary>
        private int CurrentToolStateSlot()
            => _isVideoPresenterSpecialMode ? 2 : (currentMode == 0 ? 0 : 1);

        /// <summary>把当前工具状态写入指定模式槽（模式切换前调用）。</summary>
        private void CaptureToolState(int slot)
        {
            if (slot < 0 || slot >= _modeToolStates.Length) return;
            var state = _modeToolStates[slot];
            state.Valid = true;
            state.ToolMode = string.IsNullOrWhiteSpace(_currentToolMode) ? "cursor" : _currentToolMode;
            state.EditingMode = inkCanvas?.EditingMode ?? InkCanvasEditingMode.None;
            state.DrawingShapeMode = drawingShapeMode;
            state.PenType = penType;
            state.HighlighterColor = highlighterColor;
            state.ForceEraser = forceEraser;
            state.SingleFingerDrag = isSingleFingerDragMode;
            state.InkColor = currentMode == 0 ? lastDesktopInkColor : lastBoardInkColor;
        }

        /// <summary>应用指定模式槽的工具状态；没有历史记录时保持现有行为（首次进入的默认态）。</summary>
        private void ApplyToolState(int slot)
        {
            if (slot < 0 || slot >= _modeToolStates.Length) return;
            var state = _modeToolStates[slot];
            if (!state.Valid || inkCanvas == null) return;

            try
            {
                if (state.InkColor >= 0)
                {
                    if (currentMode == 0) lastDesktopInkColor = state.InkColor;
                    else lastBoardInkColor = state.InkColor;
                }
                drawingShapeMode = state.DrawingShapeMode;
                penType = state.PenType;
                highlighterColor = state.HighlighterColor;
                forceEraser = state.ForceEraser;
                isSingleFingerDragMode = state.SingleFingerDrag;

                // 展台笔工具由 raw 接管时不能让 InkCanvas 回到 Ink：
                // 否则 WPF DynamicRenderer 会和 raw 自绘争用 InkPresenter，触发跨线程崩溃。
                bool boothRawPen = _isVideoPresenterSpecialMode
                    && _rawInputInitialized
                    && IsRawInputStackEnabled
                    && Settings?.Input?.UseRawInputStack == true
                    && (state.ToolMode == "pen" || state.ToolMode == "color");
                SetCurrentToolMode(boothRawPen ? InkCanvasEditingMode.None : state.EditingMode);
                UpdateCurrentToolMode(state.ToolMode);
                CheckColorTheme();
                CheckPenTypeUIState();
                SetFloatingBarHighlightPosition(state.ToolMode);
                SyncWinRTInkPipelineWithLogicalTool();
                RefreshIdleMiniBarState();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"恢复模式工具状态失败: {ex}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 进入模式时的默认工具：
        /// 白板/黑板默认笔，视频展台默认漫游（方便先拖动、缩放预览画面）。
        /// </summary>
        private void ApplyModeEntryToolDefault()
        {
            if (inkCanvas == null) return;
            try
            {
                if (_isVideoPresenterSpecialMode)
                {
                    drawingShapeMode = 0;
                    forceEraser = false;
                    ActivateBoardRoamingMode(togglePopupWhenActive: false, hideSubPanels: false);
                    // 延迟恢复会晚于进入展台时的同步高亮，最后再按实际逻辑工具落一次高光。
                    if (IsRoamingToolSelected)
                        SetFloatingBarHighlightPosition("roaming");
                    return;
                }

                if (currentMode == 1)
                {
                    drawingShapeMode = 0;
                    forceEraser = false;
                    if (_currentToolMode != "pen")
                        SetCurrentToolMode(InkCanvasEditingMode.Ink);
                    UpdateCurrentToolMode("pen");
                    SetFloatingBarHighlightPosition("pen");
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"应用模式默认工具失败: {ex}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 模式切换收尾后延迟应用目标模式的工具状态。
        /// 必须晚于 SwitchToDefaultPen / ColorSwitchCheck / CheckColorTheme 等收敛逻辑，
        /// 否则会被它们重新改成默认笔。
        /// </summary>
        /// <summary>工具状态恢复因仍在书写/手势中而挂起，等输入空闲事件再重试。</summary>
        private bool _toolStateRestoreWaitingForIdle;

        private void QueueToolStateRestore()
        {
            if (_toolStateRestoreQueued) return;
            _toolStateRestoreQueued = true;
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // 模式切换的残留事件仍可能在这几帧内到达；等输入守卫结束再由这里做最终恢复。
                    if (_modeTransitionInputGuardActive)
                    {
                        _toolStateRestoreQueued = false;
                        _toolStateRestoreWaitingForIdle = true;
                        return;
                    }

                    // 仍在书写/手势中时不要切模式：WPF DynamicRenderer 可能正在触摸线程出墨，
                    // 此时改 EditingMode 会触发跨线程异常（后台线程未处理异常会直接退出进程）。
                    if (CountActiveCanvasRawContacts() > 0 || _rawGestureActive
                        || (inkCanvas != null && inkCanvas.IsStylusCaptured))
                    {
                        // 不再起 120ms 重试定时器：挂起等待，接触结束事件（GlobalTouchInput.ContactsEnded）
                        // 到来时若已空闲就重试。
                        _toolStateRestoreQueued = false;
                        _toolStateRestoreWaitingForIdle = true;
                        return;
                    }

                    _toolStateRestoreQueued = false;
                    BeginToolbarVisibilityAnimationSuppress();
                    try
                    {
                        ApplyToolState(CurrentToolStateSlot());
                        // 恢复完该模式自己的状态后，再落进入模式的默认工具：
                        // 白板→笔，视频展台→漫游。
                        ApplyModeEntryToolDefault();
                    }
                    finally
                    {
                        EndToolbarVisibilityAnimationSuppress();
                    }
                }), DispatcherPriority.Loaded);
            }
            catch (Exception ex)
            {
                // 窗口关闭/调度器已停止时忽略：此时也不需要再恢复界面状态。
                _toolStateRestoreQueued = false;
                _toolStateRestoreWaitingForIdle = false;
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        /// <summary>输入已空闲（接触全部结束）时重试挂起的工具状态恢复。</summary>
        internal void NotifyCanvasInputIdle()
        {
            TryCompleteModeTransitionInputGuard(force: false);
            if (!_toolStateRestoreWaitingForIdle) return;
            if (CountActiveCanvasRawContacts() > 0 || _rawGestureActive
                || (inkCanvas != null && inkCanvas.IsStylusCaptured))
                return;

            _toolStateRestoreWaitingForIdle = false;
            QueueToolStateRestore();
        }

        private void SwitchBackground(object sender, RoutedEventArgs e)
        {
            // A captured desktop frame must not leak into the whiteboard background.
            if (currentMode == 0)
                ClearScreenBackgroundFreeze();

            TraceToolbarMode("SwitchBackground begin");
            CaptureAnnotationStateBeforeBoard();
            BeginModeTransitionInputGuard();
            using var modeTransitionToolMutation = BeginModeTransitionToolMutationScope();
            int toolSlotBefore = CurrentToolStateSlot();
            CaptureToolState(toolSlotBefore);
            if (IsExternalAnnotationActive)
            {
                inkCanvas.Visibility = Visibility.Visible;
                inkCanvas.IsHitTestVisible = true;
                IsUndoEnabled = _annotationUndo;
                IsRedoEnabled = _annotationRedo;
            }
            if (GridTransparencyFakeBackground.Background == Brushes.Transparent)
            {
                if (currentMode == 0)
                {
                    currentMode++;
                    AutomationBootstrap.Monitor?.NotifyInternalStateChanged();
                    GridBackgroundCover.Visibility = Visibility.Collapsed;
                    AnimationsHelper.HideWithSlideAndFade(BlackboardLeftSide);
                    AnimationsHelper.HideWithSlideAndFade(BlackboardCenterSide);
                    AnimationsHelper.HideWithSlideAndFade(BlackboardRightSide);

                    // 在PPT模式下隐藏手势面板和手势按钮
                    AnimationsHelper.HideWithSlideAndFade(TwoFingerGestureBorder);
                    AnimationsHelper.HideWithSlideAndFade(BoardTwoFingerGestureBorder);
                    UpdateToolbarComponentVisibility();

                    SaveStrokes(true);
                    ClearStrokes(true);
                    RestoreStrokes(true);


                    // 演示背景只影响画布，不改变用户配置的应用主题。

                    CheckClipboardImageAndShowPasteNotificationWhenEnteringBoard();
                }

                Topmost = true;
                BtnHideInkCanvas_Click(null, e);
            }
            else
            {
                switch (++currentMode % 2)
                {
                    case 0: //屏幕模式
                        VideoPresenter_OnExitWhiteboardMode();
                        currentMode = 0;

                        AutomationBootstrap.Monitor?.NotifyInternalStateChanged();
                        GridBackgroundCover.Visibility = Visibility.Collapsed;
                        AnimationsHelper.HideWithSlideAndFade(BlackboardLeftSide);
                        AnimationsHelper.HideWithSlideAndFade(BlackboardCenterSide);
                        AnimationsHelper.HideWithSlideAndFade(BlackboardRightSide);

                        // 在PPT模式下隐藏手势面板和手势按钮
                        AnimationsHelper.HideWithSlideAndFade(TwoFingerGestureBorder);
                        AnimationsHelper.HideWithSlideAndFade(BoardTwoFingerGestureBorder);
                        UpdateToolbarComponentVisibility();

                        SaveStrokes();
                        ClearStrokes(true);
                        RestoreStrokes(true);

                        // 退出白板时按进入前画布状态恢复：从批注来继续批注全屏，从桌面来才回 rcWork。
                        if (IsAvoidFullScreenEnabled &&
                            !IsInPPTPresentationMode) // 不在PPT放映模式
                        {
                            if (_wasAnnotationCanvasActiveBeforeBoard)
                            {
                                AvoidFullScreenHelper.SetBoardMode(true);
                                Dispatcher.BeginInvoke(new Action(() =>
                                    AvoidFullScreenHelper.ApplyBoardBounds(this)),
                                    DispatcherPriority.ApplicationIdle);
                                isFullScreenApplied = true;
                            }
                            else
                            {
                                // 恢复为非画板模式，重新启用全屏限制
                                AvoidFullScreenHelper.SetBoardMode(false);
                                Dispatcher.BeginInvoke(new Action(() =>
                                    AvoidFullScreenHelper.ApplyIdleBounds(this)),
                                    DispatcherPriority.ApplicationIdle);
                                isFullScreenApplied = false;
                            }
                        }

                        // 退出白板：按用户选定的策略恢复，且一步到位。
                        // 跟随进入前形态时：进入前收纳的 → 直接停在收纳位（不先显示工具栏再收走）；
                        // 进入前展开的 → 直接显示在离开时的位置。
                        // 进入来源未知（--board 启动、IPC 等未经过本方法）时按展开处理。
                        var exitFoldMode = Settings.Automation.ExitWhiteboardFoldMode;
                        bool restoreFolded = exitFoldMode == ExitFoldMode.Fold
                            || (exitFoldMode == ExitFoldMode.RestorePrevious
                                && _hasFloatingBarStateBeforeBoard
                                && _floatingBarFoldedBeforeBoard);

                        LogHelper.WriteLogToFile(
                            $"[Board] 退出白板: 模式={exitFoldMode}, 有记录={_hasFloatingBarStateBeforeBoard}, 进入前收纳={_floatingBarFoldedBeforeBoard}, 恢复收纳={restoreFolded}, ppt={IsInPPTPresentationMode}",
                            LogHelper.LogType.Event);

                        // 落位细节（折叠位/可见性/侧边栏/折叠标记）全部收在状态机里；
                        // 不要在这里手写 Visibility/Margin——Hidden/Collapsed 会让
                        // ActualWidth/ActualHeight 为 0，后续重建/主题刷新按 0 尺寸布局，
                        // 工具栏就会以"未初始化"的样子出现在屏幕内。
                        _ = RestoreFloatingBarAfterBoardExitAsync(restoreFolded).ContinueWith(t =>
                        {
                            LogHelper.WriteLogToFile(
                                $"[Board] 退出白板恢复浮动栏失败: {t.Exception?.GetBaseException()}",
                                LogHelper.LogType.Error);
                        }, TaskContinuationOptions.OnlyOnFaulted);

                        _hasFloatingBarStateBeforeBoard = false;

                        Topmost = true;
                        break;
                    case 1: //黑板或白板模式
                        currentMode = 1;
                        // 仅在尚未记录时兜底记录（--board 启动、IPC 等不经过 ImageBlackboard_MouseUp 的路径）。
                        // 走白板按钮时 ImageBlackboard_MouseUp 已在展开之前记录过：
                        // 那里随后会调 UnFoldFloatingBar 把 isFloatingBarFolded 置为 false，
                        // 若无条件在这里再记一次，收纳态会被覆盖成展开态，退出白板就不再收纳。
                        if (!_hasFloatingBarStateBeforeBoard)
                        {
                            _floatingBarFoldedBeforeBoard = isFloatingBarFolded;
                            _hasFloatingBarStateBeforeBoard = true;
                        }
                        AutomationBootstrap.Monitor?.NotifyInternalStateChanged();
                        GridBackgroundCover.Visibility = Visibility.Visible;
                        AnimationsHelper.ShowWithSlideFromBottomAndFade(BlackboardLeftSide);
                        AnimationsHelper.ShowWithSlideFromBottomAndFade(BlackboardCenterSide);
                        AnimationsHelper.ShowWithSlideFromBottomAndFade(BlackboardRightSide);

                        SaveStrokes(true);
                        ClearStrokes(true);

                        // 先初始化全局背景，RestoreStrokes 再恢复本页的颜色和图案。
                        if (Settings.Canvas.UsingWhiteboard && CustomBackgroundColor.HasValue)
                            GridBackgroundCover.Background = new SolidColorBrush(CustomBackgroundColor.Value);
                        RestoreStrokes();

                        // 进入白板模式时全屏（仅在非PPT模式下）
                        if (IsAvoidFullScreenEnabled &&
                            !IsInPPTPresentationMode) // 不在PPT放映模式
                        {
                            // 设置为画板模式，允许全屏操作
                            AvoidFullScreenHelper.SetBoardMode(true);
                            Dispatcher.BeginInvoke(new Action(() =>
                                AvoidFullScreenHelper.ApplyBoardBounds(this)),
                                DispatcherPriority.ApplicationIdle);

                            isFullScreenApplied = true; // 标记已应用全屏处理
                        }

                        ViewboxFloatingBar.Visibility = Visibility.Collapsed;

                        if (Settings.Canvas.UsingWhiteboard)
                        {
                            // 白板模式下设置墨迹颜色为黑色
                            CheckLastColor(0);
                            forceEraser = false;
                            ColorSwitchCheck();
                        }
                        else
                        {
                            // 黑板模式下设置墨迹颜色为白色
                            CheckLastColor(5);
                            forceEraser = false;
                            ColorSwitchCheck();
                        }

                        Topmost = Settings.Advanced.IsAlwaysOnTop;

                        CheckClipboardImageAndShowPasteNotificationWhenEnteringBoard();
                        break;
                }
            }

            // 白板与 PPT 画布共用 MainWindow，而四条翻页条位于独立的 chrome 宿主窗口。
            // 所有模式入口最终都经过这里：按切换后的状态重新广播一次层级意图，
            // 压掉切换期间排队中的展开/淡入请求。
            _pptUIManager?.UpdateNavigationPanelsVisibility();

            SyncPdfPageSidebarWithCanvas();

            // 真正发生了模式切换才恢复目标槽；未切换时保持当前状态不动。
            if (CurrentToolStateSlot() != toolSlotBefore)
                QueueToolStateRestore();

            if (currentMode == 0)
                ClearAnnotationStateBeforeBoard();
        }

        public int BoundsWidth = 5;

        // 进入白板前的浮动栏形态：退出白板时按它原样恢复（收纳的还收纳，展开的还展开）
        private bool _floatingBarFoldedBeforeBoard;
        private bool _hasFloatingBarStateBeforeBoard;
        private bool _wasAnnotationCanvasActiveBeforeBoard;
        private bool _hasAnnotationStateBeforeBoard;

        private void CaptureAnnotationStateBeforeBoard()
        {
            if (currentMode != 0 || _hasAnnotationStateBeforeBoard) return;
            _wasAnnotationCanvasActiveBeforeBoard = IsAnnotationCanvasActive;
            _hasAnnotationStateBeforeBoard = true;
        }

        private void ClearAnnotationStateBeforeBoard()
        {
            _wasAnnotationCanvasActiveBeforeBoard = false;
            _hasAnnotationStateBeforeBoard = false;
        }

        private void BtnHideInkCanvas_Click(object sender, RoutedEventArgs e)
        {
            if (GridTransparencyFakeBackground.Background == Brushes.Transparent)
            {
                // 进入批注模式
                GridTransparencyFakeBackground.Opacity = 1;
                GridTransparencyFakeBackground.Background = new SolidColorBrush(StringToColor("#01FFFFFF"));
                SetTransparentNotHitThrough();
                inkCanvas.IsHitTestVisible = true;
                inkCanvas.Visibility = Visibility.Visible;

                GridBackgroundCoverHolder.Visibility = Visibility.Visible;

                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;

                // 进入批注模式时的全屏处理（仅当未应用过全屏处理时）
                if (IsAvoidFullScreenEnabled && !isFullScreenApplied)
                {
                    // 设置为画板模式，允许全屏操作
                    AvoidFullScreenHelper.SetBoardMode(true);
                    Dispatcher.BeginInvoke(new Action(() =>
                        AvoidFullScreenHelper.ApplyBoardBounds(this)),
                        DispatcherPriority.ApplicationIdle);

                    isFullScreenApplied = true; // 标记已应用全屏处理
                }
            }
            else
            {
                // Auto-clear Strokes 要等待截图完成再清理笔记
                if (!IsInPPTPresentationMode)
                {
                    if (isLoaded && Settings.Automation.IsAutoClearWhenExitingWritingMode)
                        if (inkCanvas.Strokes.Count > 0)
                        {
                            if (Settings.Automation.IsAutoSaveScreenshotAtClear && inkCanvas.Strokes.Count >
                                Settings.Automation.MinimumAutomationStrokeNumber)
                                CaptureAndEnqueueScreenshotSave(true);

                            //BtnClear_Click(null, null);
                        }

                    inkCanvas.IsHitTestVisible = true;
                    inkCanvas.Visibility = Visibility.Visible;
                }
                else
                {
                    if (isLoaded && Settings.Automation.IsAutoClearWhenExitingWritingMode &&
                        !Settings.PowerPointSettings.IsNoClearStrokeOnSelectWhenInPowerPoint)
                        if (inkCanvas.Strokes.Count > 0)
                        {
                            if (Settings.Automation.IsAutoSaveScreenshotAtClear && inkCanvas.Strokes.Count >
                                Settings.Automation.MinimumAutomationStrokeNumber)
                                CaptureAndEnqueueScreenshotSave(true);

                            //BtnClear_Click(null, null);
                        }


                    if (Settings.PowerPointSettings.IsShowStrokeOnSelectInPowerPoint)
                    {
                        inkCanvas.Visibility = Visibility.Visible;
                        inkCanvas.IsHitTestVisible = true;
                    }
                    else
                    {
                        inkCanvas.IsHitTestVisible = true;
                        inkCanvas.Visibility = Visibility.Visible;
                    }
                }

                GridTransparencyFakeBackground.Opacity = 0;
                GridTransparencyFakeBackground.Background = Brushes.Transparent;
                SetTransparentHitThrough();

                GridBackgroundCoverHolder.Visibility = Visibility.Collapsed;

                // 退出批注模式时的全屏还原
                RestoreFullScreenOnExitAnnotationMode();

                if (currentMode != 0)
                {
                    SaveStrokes();
                    RestoreStrokes(true);
                }
            }

            if (GridTransparencyFakeBackground.Background == Brushes.Transparent)
            {
                UpdateToolbarComponentVisibility();
                HideSubPanels("cursor");

                if (currentMode == 0)
                {
                    ViewboxFloatingBar.Visibility = Visibility.Visible;
                }
            }
            else
            {
                UpdateToolbarComponentVisibility();

                if (currentMode == 0)
                {
                    ViewboxFloatingBar.Visibility = Visibility.Visible;
                }
            }
        }

        #endregion

        internal void InsertImageOptions_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation(FloatingBarStrings.Board_InsertImage)) return;
            if (sender is FrameworkElement target && BoardImageOptionsPanel != null)
                BoardImageOptionsPanel.PlacementTarget = target;
            // Check if the image options panel is currently visible
            bool isImagePanelVisible = AnimationsHelper.IsPopupTargetingOpen(BoardImageOptionsPanel);

            // Toggle the image options panel
            if (isImagePanelVisible)
            {
                // Panel was visible, so hide it with animation
                AnimationsHelper.HidePopupWithSlideAndFade(BoardImageOptionsPanel);
            }
            else
            {
                // Panel was hidden, so hide other panels and show this one
                HideSubPanels();
                AnimationsHelper.ShowPopupWithSlideAndFade(BoardImageOptionsPanel);
                _popupManager?.BringToFront(BoardImageOptionsPanel);
            }
        }

        private void CloseImageOptionsPanel_MouseUp(object sender, MouseButtonEventArgs e)
        {
            AnimationsHelper.HidePopupWithSlideAndFade(BoardImageOptionsPanel);
        }

        private async void ImageOptionScreenshot_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("插入截图")) return;
            // Hide the options panel
            AnimationsHelper.HidePopupWithSlideAndFade(BoardImageOptionsPanel);

            // Wait a bit for the panel to hide
            await Task.Delay(100);

            // Capture screenshot and insert to canvas
            await CaptureScreenshotAndInsert();
        }

        private async void ImageOptionSelectFile_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation(FloatingBarStrings.Board_InsertImage)) return;
            // Hide the options panel
            AnimationsHelper.HideWithSlideAndFade(BoardImageOptionsPanel);

            // Open file dialog to select image
            var dialog = new OpenFileDialog
            {
                Filter = MainWindowStrings.Main_FileInsert_OpenDialogFilter
            };
            if (dialog.ShowDialog() == true)
            {
                string filePath = dialog.FileName;
                string extension = System.IO.Path.GetExtension(filePath);
                FrameworkElement element = IsSupportedMediaExtension(extension)
                    ? await CreateMediaElementAsync(filePath)
                    : await CreateAndCompressImageAsync(filePath);
                if (element != null)
                {
                    string timestamp = IsCanvasMediaElement(element)
                        ? "media_" + DateTime.Now.ToString("yyyyMMdd_HH_mm_ss_fff")
                        : "img_" + DateTime.Now.ToString("yyyyMMdd_HH_mm_ss_fff");
                    if (string.IsNullOrEmpty(element.Name)) element.Name = timestamp;

                    // 初始化TransformGroup
                    var transformGroup = new TransformGroup();
                    transformGroup.Children.Add(new ScaleTransform(1, 1));
                    transformGroup.Children.Add(new TranslateTransform(0, 0));
                    transformGroup.Children.Add(new RotateTransform(0));
                    element.RenderTransform = transformGroup;

                    CenterAndScaleElement(element);

                    // 设置图片属性，避免被InkCanvas选择系统处理
                    element.IsHitTestVisible = true;
                    element.Focusable = false;

                    // 初始化InkCanvas选择设置
                    if (inkCanvas != null)
                    {
                        // 清除当前选择，避免显示控制点
                        inkCanvas.Select(new StrokeCollection());
                        // 同时通过图片的IsHitTestVisible和Focusable属性来避免InkCanvas选择系统的干扰
                        inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    }

                    inkCanvas.Children.Add(element);

                    // 绑定事件处理器
                    BindElementEvents(element);

                    timeMachine.CommitElementInsertHistory(element);

                    // 插入图片后切换到选择模式并刷新浮动栏高光显示
                    SetCurrentToolMode(InkCanvasEditingMode.Select);
                    UpdateCurrentToolMode("select");
                    HideSubPanels("select");
                    if (element is PdfEmbeddedView)
                        _pdfSidebarNextPositionUseHostTransform = true;
                    SyncPdfPageSidebarWithCanvas();
                }
            }
        }

        // 插入图片方法
        private async void InsertImage_MouseUp_New(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("插入图片")) return;
            var dialog = new OpenFileDialog
            {
                Filter = MainWindowStrings.Main_FileInsert_OpenDialogFilter
            };
            if (dialog.ShowDialog() == true)
            {
                string filePath = dialog.FileName;
                string extension = System.IO.Path.GetExtension(filePath);
                FrameworkElement element = IsSupportedMediaExtension(extension)
                    ? await CreateMediaElementAsync(filePath)
                    : await CreateAndCompressImageAsync(filePath);
                if (element != null)
                {
                    string timestamp = IsCanvasMediaElement(element)
                        ? "media_" + DateTime.Now.ToString("yyyyMMdd_HH_mm_ss_fff")
                        : "img_" + DateTime.Now.ToString("yyyyMMdd_HH_mm_ss_fff");
                    if (string.IsNullOrEmpty(element.Name)) element.Name = timestamp;

                    // 初始化TransformGroup
                    var transformGroup = new TransformGroup();
                    transformGroup.Children.Add(new ScaleTransform(1, 1));
                    transformGroup.Children.Add(new TranslateTransform(0, 0));
                    transformGroup.Children.Add(new RotateTransform(0));
                    element.RenderTransform = transformGroup;

                    CenterAndScaleElement(element);

                    // 设置图片属性，避免被InkCanvas选择系统处理
                    element.IsHitTestVisible = true;
                    element.Focusable = false;

                    // 初始化InkCanvas选择设置
                    if (inkCanvas != null)
                    {
                        // 清除当前选择，避免显示控制点
                        inkCanvas.Select(new StrokeCollection());
                        // 设置编辑模式为非选择模式
                        inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    }

                    inkCanvas.Children.Add(element);

                    // 绑定事件处理器
                    BindElementEvents(element);

                    timeMachine.CommitElementInsertHistory(element);

                    // 插入图片后切换到选择模式并刷新浮动栏高光显示
                    SetCurrentToolMode(InkCanvasEditingMode.Select);
                    UpdateCurrentToolMode("select");
                    HideSubPanels("select");
                    if (element is PdfEmbeddedView)
                        _pdfSidebarNextPositionUseHostTransform = true;
                    SyncPdfPageSidebarWithCanvas();
                }
            }
        }

        // Keep the old method for backward compatibility
        private async void InsertImage_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation(FloatingBarStrings.Board_InsertImage)) return;
            var dialog = new OpenFileDialog
            {
                Filter = MainWindowStrings.Main_FileInsert_OpenDialogFilter
            };
            if (dialog.ShowDialog() == true)
            {
                string filePath = dialog.FileName;
                string extension = System.IO.Path.GetExtension(filePath);
                FrameworkElement element = IsSupportedMediaExtension(extension)
                    ? await CreateMediaElementAsync(filePath)
                    : await CreateAndCompressImageAsync(filePath);
                if (element != null)
                {
                    string timestamp = IsCanvasMediaElement(element)
                        ? "media_" + DateTime.Now.ToString("yyyyMMdd_HH_mm_ss_fff")
                        : "img_" + DateTime.Now.ToString("yyyyMMdd_HH_mm_ss_fff");
                    if (string.IsNullOrEmpty(element.Name)) element.Name = timestamp;

                    // 初始化TransformGroup
                    var transformGroup = new TransformGroup();
                    transformGroup.Children.Add(new ScaleTransform(1, 1));
                    transformGroup.Children.Add(new TranslateTransform(0, 0));
                    transformGroup.Children.Add(new RotateTransform(0));
                    element.RenderTransform = transformGroup;

                    CenterAndScaleElement(element);

                    // 设置图片属性，避免被InkCanvas选择系统处理
                    element.IsHitTestVisible = true;
                    element.Focusable = false;

                    // 初始化InkCanvas选择设置
                    if (inkCanvas != null)
                    {
                        // 清除当前选择，避免显示控制点
                        inkCanvas.Select(new StrokeCollection());
                        // 设置编辑模式为非选择模式
                        inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    }

                    inkCanvas.Children.Add(element);

                    // 绑定事件处理器
                    BindElementEvents(element);

                    timeMachine.CommitElementInsertHistory(element);

                    // 插入图片后切换到选择模式并刷新浮动栏高光显示
                    SetCurrentToolMode(InkCanvasEditingMode.Select);
                    UpdateCurrentToolMode("select");
                    HideSubPanels("select");
                    if (element is PdfEmbeddedView)
                        _pdfSidebarNextPositionUseHostTransform = true;
                    SyncPdfPageSidebarWithCanvas();
                }
            }
        }

        #region 动态按钮位置计算和高光显示

        /// <summary>
        /// 获取浮动栏中指定按钮的位置
        /// </summary>
        /// <param name="buttonName">按钮的名称</param>
        /// <returns>按钮在浮动栏中的相对位置</returns>
        private double GetFloatingBarButtonPosition(string buttonName)
        {
            try
            {
                // 获取浮动栏容器
                var floatingBarPanel = GetFirstContentPanel();
                if (floatingBarPanel == null) return 0;

                double currentPosition = 0;

                foreach (var child in floatingBarPanel.Children)
                {
                    if (child is UIElement element)
                    {
                        // 检查是否是我们要找的按钮
                        if (IsTargetButton(element, buttonName))
                        {
                            return currentPosition;
                        }

                        // 累加当前元素的位置
                        currentPosition += GetElementWidth(element);
                    }
                }

                return 0;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"获取按钮位置失败: {ex.Message}", LogHelper.LogType.Error);
                return 0;
            }
        }

        /// <summary>
        /// 检查元素是否是目标按钮
        /// </summary>
        private bool IsTargetButton(UIElement element, string buttonName)
        {
            if (element is FrameworkElement fe)
            {
                return fe.Name == buttonName;
            }
            return false;
        }

        /// <summary>
        /// 获取元素的宽度
        /// </summary>
        private double GetElementWidth(UIElement element)
        {
            if (element is FrameworkElement fe)
            {
                return fe.ActualWidth > 0 ? fe.ActualWidth : 28;
            }
            return 28; // 默认宽度
        }

        /// <summary>
        /// 更新浮动栏批注图标颜色，使其反映当前画笔颜色（需开启 ShowPenColorOnFloatingBarIcon）
        /// </summary>
        internal void UpdatePenIconColor()
        {
            if (Pen_Icon == null || Pen_Icon.Icon == null) return;

            if (!Settings.Appearance.ShowPenColorOnFloatingBarIcon
                || (_currentToolMode != "pen" && _currentToolMode != "color"))
            {
                Pen_Icon.ClearIconInnerOutline();
                return;
            }

            try
            {
                var inkColor = inkCanvas.DefaultDrawingAttributes.Color;
                InkResourceCache.SetBrush(Pen_Icon.Icon, inkColor);
                ApplyPenIconOutlineForContrast();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Toolbar] 更新浮动栏批注图标颜色为当前画笔颜色失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 计算两个颜色之间的 WCAG 相对对比度（范围约 1~21，值越大对比越强）。
        /// </summary>
        private static double GetColorContrastRatio(Color color1, Color color2)
        {
            static double Luminance(Color c)
            {
                double Channel(double v)
                {
                    v /= 255d;
                    return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
                }

                return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
            }

            double l1 = Luminance(color1);
            double l2 = Luminance(color2);
            return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        }

        /// <summary>
        /// 获取浮动栏当前背景色（跟随主题），用于判断批注图标是否清晰可见。
        /// </summary>
        private Color GetFloatingBarBackgroundColor()
        {
            try
            {
                if (Application.Current.TryFindResource("FloatBarBackground") is SolidColorBrush backgroundBrush)
                    return backgroundBrush.Color;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Toolbar] 读取浮动栏背景色资源 FloatBarBackground 失败，将按主题推断: {ex.Message}", LogHelper.LogType.Info);
            }

            bool isDarkTheme = Settings.Appearance.Theme == 1 ||
                                (Settings.Appearance.Theme == 2 && !ThemeHelper.IsSystemThemeLight());
            return isDarkTheme ? Color.FromRgb(0x1A, 0x1C, 0x1E) : Colors.White;
        }

        /// <summary>
        /// 当批注图标使用画笔颜色且与浮动栏背景对比度过低时，为图标添加向内描边，
        /// 避免图标与背景融为一体导致“消失”；对比度足够时移除描边。
        /// 注意：需在图标 Geometry 更新之后调用，描边才能跟随当前几何。
        /// </summary>
        private void ApplyPenIconOutlineForContrast()
        {
            if (Pen_Icon == null || Pen_Icon.Icon == null) return;

            try
            {
                var inkColor = inkCanvas.DefaultDrawingAttributes.Color;
                if (GetColorContrastRatio(inkColor, GetFloatingBarBackgroundColor()) < 2.5)
                {
                    // 描边使用浮动栏前景色（浅色主题为黑色、深色主题为白色），保证与背景形成足够反差；
                    // 向内描边不会改变图标的视觉大小
                    Pen_Icon.SetIconInnerOutline(InkResourceCache.GetBrush(FloatBarForegroundColor), 1.0);
                }
                else
                {
                    Pen_Icon.ClearIconInnerOutline();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Toolbar] 按对比度为浮动栏批注图标添加/移除内描边失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 设置浮动栏高光显示位置
        /// </summary>
        /// <param name="mode">模式名称</param>
        private ToolbarImageButton _lastHighlightButton;
        private string _pendingHighlightMode;
        private int _highlightPositionVersion;
        private int _highlightLayoutRetryCount;

        private void SetFloatingBarHighlightPosition(string mode)
        {
            mode = NormalizeToolModeForFreeze(mode);

            ApplyFloatingBarIconHighlightImmediate(mode);

            _pendingHighlightMode = mode;
            RefreshFloatingBarHighlightPosition();
        }

        private void RefreshFloatingBarHighlightPosition()
        {
            if (GridFloatingBarContainer == null) return;
            _highlightLayoutRetryCount = 0;
            int version = ++_highlightPositionVersion;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_highlightPositionVersion != version) return;
                AnimateFloatingBarHighlightTo(_pendingHighlightMode ?? _currentToolMode);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void ApplyFloatingBarIconHighlightImmediate(string mode)
        {
            try
            {
                Color highlightBarColor;
                bool isDarkTheme = Settings.Appearance.Theme == 1 ||
                                   (Settings.Appearance.Theme == 2 && !ThemeHelper.IsSystemThemeLight());

                if (isDarkTheme)
                    highlightBarColor = Color.FromRgb(102, 204, 255);
                else
                    highlightBarColor = Color.FromRgb(37, 99, 235);

                if (isFloatingBarFolded || (BorderFloatingBarMoveControls != null && BorderFloatingBarMoveControls.Visibility == Visibility.Collapsed))
                {
                    return;
                }

                var foregroundBrush = InkResourceCache.GetBrush(FloatBarForegroundColor);

                void ResetIcon(ToolbarImageButton button, string iconType)
                {
                    if (button == null) return;
                    if (!ToolbarRegistry.GetUseRedStyle(button))
                        button.Icon.Brush = foregroundBrush;
                    button.ClearIconInnerOutline();
                    InkResourceCache.SetGeometry(button.Icon, GetCorrectIcon(iconType, false));
                }

                ResetIcon(Cursor_Icon, "cursor");
                foreach (var penButton in _penToolbarButtons)
                    ResetIcon(penButton.Value, GetPenIconType(penButton.Key));
                if (_penToolbarButtons.Count == 0)
                    ResetIcon(Pen_Icon, "pen");
                ResetIcon(Eraser_Icon, "eraserCircle");
                ResetIcon(EraserByStrokes_Icon, "eraserStroke");
                ResetIcon(SymbolIconSelect, "lassoSelect");
                ResetIcon(Roaming_Icon, "roaming");
                ResetIcon(ShapeDrawFloatingBarBtn, "shapes");

                string targetIconType = null;
                ToolbarImageButton targetButton = null;

                switch (mode)
                {
                    case "cursor":
                        targetButton = Cursor_Icon;
                        targetIconType = "cursor";
                        break;
                    case "pen":
                    case "color":
                        targetButton = GetPenToolbarButton(penType);
                        targetIconType = GetPenIconType(penType);
                        break;
                    case "eraser":
                        targetButton = Eraser_Icon;
                        targetIconType = "eraserCircle";
                        break;
                    case "eraserByStrokes":
                        if (Eraser_Icon != null && ToolGroupViewProperties.GetIntegratedEraser(Eraser_Icon))
                        {
                            targetButton = Eraser_Icon;
                            targetIconType = "eraserCircle";
                        }
                        else
                        {
                            targetButton = EraserByStrokes_Icon;
                            targetIconType = "eraserStroke";
                        }
                        break;
                    case "select":
                        targetButton = SymbolIconSelect;
                        targetIconType = "lassoSelect";
                        break;
                    case "roaming":
                        targetButton = Roaming_Icon;
                        targetIconType = "roaming";
                        break;
                    case "shape":
                        targetButton = ShapeDrawFloatingBarBtn;
                        targetIconType = "shapes";
                        break;
                }

                if (targetButton != null && targetIconType != null)
                {
                    if (mode == "pen" || mode == "color")
                    {
                        Pen_Icon = targetButton;
                        if (PenPalette != null)
                            PenPalette.PlacementTarget = targetButton;
                    }

                    if (!ToolbarRegistry.GetUseRedStyle(targetButton))
                    {
                        if (Settings.Appearance.ShowPenColorOnFloatingBarIcon
                            && (mode == "pen" || mode == "color")
                            && penType == 0)
                            targetButton.Icon.Brush = InkResourceCache.GetBrush(inkCanvas.DefaultDrawingAttributes.Color);
                        else
                            targetButton.Icon.Brush = InkResourceCache.GetBrush(highlightBarColor);
                    }
                    InkResourceCache.SetGeometry(targetButton.Icon, GetCorrectIcon(targetIconType, true));
                    // 几何更新后再应用描边，确保描边跟随当前图标几何
                    if (Settings.Appearance.ShowPenColorOnFloatingBarIcon
                        && (mode == "pen" || mode == "color")
                        && penType == 0)
                        ApplyPenIconOutlineForContrast();
                    else
                        targetButton.ClearIconInnerOutline();
                }
            }
            catch (Exception ex)
            {
                ExceptionHandler.HandleException(ex, "更新浮动栏图标高亮状态失败", LogHelper.LogType.Warning);
            }
        }

        /// <summary>被动画挡下的高光更新：等这一轮工具栏显隐收尾后再补一次。</summary>
        private bool _floatingBarHighlightRefreshPending;
        private bool _floatingBarHighlightRefreshHooked;

        /// <summary>跟踪工具栏排布和宿主显隐；换布局会复用同一套监听。</summary>
        internal void HookFloatingBarHighlightRefresh()
        {
            if (_floatingBarHighlightRefreshHooked || ViewboxFloatingBar == null) return;
            _floatingBarHighlightRefreshHooked = true;
            ToolbarRegistry.MotionSettled += OnFloatingBarHighlightMotionSettled;
            ViewboxFloatingBar.IsVisibleChanged += OnFloatingBarHighlightVisibilityChanged;
        }

        private void UnhookFloatingBarHighlightRefresh()
        {
            if (_floatingBarHighlightRefreshHooked)
            {
                ToolbarRegistry.MotionSettled -= OnFloatingBarHighlightMotionSettled;
                ViewboxFloatingBar.IsVisibleChanged -= OnFloatingBarHighlightVisibilityChanged;
                _floatingBarHighlightRefreshHooked = false;
            }
            _highlightPositionVersion++;
            _floatingBarHighlightRefreshPending = false;
            ResetFloatingBarSelectionTrackingState();
            StopFloatingBarIndicatorMotion(IndicatorBarFloatingBar);
            _lastHighlightButton = null;
        }

        private void OnFloatingBarHighlightVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
            => RefreshFloatingBarHighlightPosition();

        private void OnFloatingBarHighlightMotionSettled()
        {
            if (!_floatingBarHighlightRefreshPending) return;
            _floatingBarHighlightRefreshPending = false;
            RefreshFloatingBarHighlightPosition();
        }

        private void AnimateFloatingBarHighlightTo(string mode)
        {
            try
            {
                var container = GridFloatingBarContainer;

                if (container == null) return;

                // 宿主被迷你栏、白板、收纳或换边/把手折叠隐藏时不要留动画；恢复可见后会重新定位。
                if (isFloatingBarFolded || ViewboxFloatingBar?.IsVisible != true
                    || ToolbarRegistry.IsSideSwitching || ToolbarRegistry.IsContentCollapsedByUser)
                {
                    _floatingBarHighlightRefreshPending = false;
                    HideAllSelectionHighlights();
                    return;
                }

                // 即使按钮这帧没移动，后续让位也可能改变它的槽位；整批结束时再复核一次。
                _floatingBarHighlightRefreshPending = ToolbarRegistry.IsMotionActive;

                ToolbarImageButton targetButton = null;

                switch (mode)
                {
                    case "cursor":
                        targetButton = Cursor_Icon;
                        break;
                    case "pen":
                    case "color":
                        targetButton = GetPenToolbarButton(penType);
                        break;
                    case "eraser":
                        targetButton = Eraser_Icon;
                        break;
                    case "eraserByStrokes":
                        targetButton = Eraser_Icon != null
                                       && ToolGroupViewProperties.GetIntegratedEraser(Eraser_Icon)
                            ? Eraser_Icon
                            : EraserByStrokes_Icon;
                        break;
                    case "select":
                        targetButton = SymbolIconSelect;
                        break;
                    case "roaming":
                        targetButton = Roaming_Icon;
                        break;
                    case "shape":
                        targetButton = ShapeDrawFloatingBarBtn;
                        break;
                }

                // 已被配置移除、被条件隐藏或正在退场的按钮，不能留下独立的选中层。
                if (targetButton == null || !targetButton.IsVisible || !container.IsAncestorOf(targetButton)
                    || ToolbarRegistry.IsElementHiding(targetButton))
                {
                    if (ToolbarRegistry.IsExtentAnimating)
                    {
                        _floatingBarHighlightRefreshPending = true;
                        return;
                    }

                    HideAllSelectionHighlights();
                    return;
                }

                // 布局未稳定时 TransformToAncestor 会返回 (0,0)，
                // 直接摆高光就会落在容器左上角——也就是拖动图标那个位置。
                // 这里用按钮尺寸与布局有效性做判据，不达标就排队等布局。
                Size renderSize = targetButton.RenderSize;
                if (!targetButton.IsMeasureValid || !targetButton.IsArrangeValid ||
                    renderSize.Width < 8 || renderSize.Height < 8)
                {
                    DeferFloatingBarHighlightIfLayoutPending(mode);
                    return;
                }

                Color highlightBackgroundColor;
                Color highlightBarColor;
                bool isDarkTheme = Settings.Appearance.Theme == 1 ||
                                   (Settings.Appearance.Theme == 2 && !ThemeHelper.IsSystemThemeLight());

                if (isDarkTheme)
                {
                    highlightBackgroundColor = Color.FromArgb(48, 102, 204, 255);
                    highlightBarColor = Color.FromRgb(102, 204, 255);
                }
                else
                {
                    highlightBackgroundColor = Color.FromArgb(48, 59, 130, 246);
                    highlightBarColor = Color.FromRgb(37, 99, 235);
                }

                bool isVertical = IsVerticalToolbar;

                var previousButton = _lastHighlightButton;
                bool sameTool = previousButton == targetButton;
                // 动画/重排时直接同步选中框与指示条目标几何，不因旧坐标相同而跳过裁剪与透明度刷新。

                _lastHighlightButton = targetButton;
                if (!Settings.Appearance.DisableToolbarAnimation)
                {
                    if (previousButton != null && !sameTool)
                        previousButton.SetSelectedVisualOffset(false, ToolbarSpringSpec);
                    targetButton.SetSelectedVisualOffset(true, ToolbarSpringSpec);
                }

                ApplyFloatingBarSelectionVisuals(
                    container,
                    targetButton,
                    targetButton.SelectionBackgroundElement,
                    targetButton.SelectionIndicatorElement,
                    previousButton,
                    sameTool,
                    mode,
                    isVertical,
                    highlightBackgroundColor,
                    highlightBarColor);
                return;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"设置高光位置失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>停掉指示条上的残留动画变换，交回实时追踪器或静止几何。</summary>
        private void StopFloatingBarIndicatorMotion(Border indicator)
        {
            StopFloatingBarSelectionTracker();
            if (indicator == null) return;
            indicator.RenderTransform = null;
        }

        /// <summary>
        /// 通用子面板位置更新方法：根据触发按钮的位置，动态调整子面板的水平位置，
        /// 使面板水平中心对齐按钮中心。不改变面板大小，不改变上下边距。
        /// </summary>
        /// <param name="button">触发按钮元素</param>
        /// <param name="panel">需要定位的子面板</param>
        /// <param name="defaultPanelWidth">面板默认宽度（当无法从Margin计算时使用）</param>
        private void UpdateSubPanelPosition(FrameworkElement button, FrameworkElement panel, double defaultPanelWidth)
        {
            try
            {
                if (button == null || panel == null) return;

                if (panel is Popup popup)
                {
                    if (popup.PlacementTarget == null)
                    {
                        popup.PlacementTarget = button;
                    }

                    if (popup.IsOpen)
                    {
                        _popupManager?.UpdatePosition(popup);
                    }

                    return;
                }

                if (!(panel.Parent is FrameworkElement panelContainer)) return;

                var ancestor = StackPanelFloatingBarRoot;
                if (ancestor == null) return;

                var buttonTransform = button.TransformToAncestor(ancestor);
                var buttonOrigin = buttonTransform.Transform(new Point(0, 0));
                double buttonCenterX = buttonOrigin.X + button.ActualWidth / 2.0;

                var containerTransform = panelContainer.TransformToAncestor(ancestor);
                var containerOrigin = containerTransform.Transform(new Point(0, 0));
                double containerX = containerOrigin.X;

                // 计算当前面板宽度（保持不变）：panelWidth = -Margin.Left - Margin.Right
                double currentLeft = panel.Margin.Left;
                double currentRight = panel.Margin.Right;
                double panelWidth = -currentLeft - currentRight;
                if (panelWidth <= 0) panelWidth = defaultPanelWidth;

                // 计算新的左边距，使面板水平中心对齐按钮：
                //   panel_center = containerX + newLeft + panelWidth/2 = buttonCenterX
                //   => newLeft = buttonCenterX - containerX - panelWidth/2
                double newLeft = buttonCenterX - containerX - panelWidth / 2.0;

                // 保持面板宽度不变：-newLeft - newRight = panelWidth
                //   => newRight = -panelWidth - newLeft
                double newRight = -panelWidth - newLeft;

                // 清除可能残留的 Margin 动画（HoldEnd 会阻止本地值生效）
                panel.BeginAnimation(FrameworkElement.MarginProperty, null);

                // 更新边距，仅调整Left/Right，保持Top/Bottom不变
                var margin = panel.Margin;
                panel.Margin = new Thickness(newLeft, margin.Top, newRight, margin.Bottom);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新子面板位置失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 更新批注子面板（PenPalette）的弹出位置，使其水平中心对齐笔按钮。
        /// </summary>
        private void UpdatePenPalettePosition()
        {
            UpdateSubPanelPosition(GetPenToolbarButton(penType) ?? Pen_Icon, PenPalette, 193);
        }

        /// <summary>
        /// 更新工具面板（BorderTools）的弹出位置，使其水平中心对齐工具按钮。
        /// </summary>
        private void UpdateBorderToolsPosition()
        {
            UpdateSubPanelPosition(ToolsFloatingBarBtn, BorderTools, 119);
        }

        /// <summary>
        /// 更新橡皮擦尺寸面板（EraserSizePanel）的弹出位置，使其水平中心对齐橡皮擦按钮。
        /// </summary>
        private void UpdateEraserSizePanelPosition()
        {
            UpdateSubPanelPosition(Eraser_Icon, EraserSizePanel, 120);
        }

        /// <summary>
        /// 更新手势面板（TwoFingerGestureBorder）的弹出位置，使其水平中心对齐手势按钮。
        /// </summary>
        private void UpdateTwoFingerGestureBorderPosition()
        {
            UpdateSubPanelPosition(Gesture_Icon, TwoFingerGestureBorder, 119);
        }

        /// <summary>
        /// 隐藏浮动栏高光显示
        /// </summary>
        private void HideFloatingBarHighlight()
        {
            HideAllSelectionHighlights();
            _lastHighlightButton = null;
        }

        private void DeferFloatingBarHighlightIfLayoutPending(string mode)
        {
            if (string.IsNullOrEmpty(mode) || _highlightLayoutRetryCount >= 3)
            {
                HideAllSelectionHighlights();
                return;
            }

            _highlightLayoutRetryCount++;
            int version = ++_highlightPositionVersion;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_highlightPositionVersion != version) return;
                AnimateFloatingBarHighlightTo(mode);
            }), DispatcherPriority.ContextIdle);
        }

        private void HideAllSelectionHighlights()
        {
            ResetFloatingBarSelectionTrackingState();
            if (_lastHighlightButton != null)
                _lastHighlightButton.SetSelectedVisualOffset(false, ToolbarSpringSpec);
            if (SelectionBGFloatingBar != null)
            {
                SelectionBGFloatingBar.Visibility = Visibility.Hidden;
            }
            var indicator = IndicatorBarFloatingBar;
            StopFloatingBarIndicatorMotion(indicator);
            if (indicator != null) indicator.Visibility = Visibility.Hidden;
            _lastHighlightButton = null;
        }

        private (Border selectionBG, Border indicatorBar, StackPanel contentPanel) FindSelectionElementsForMode(string mode)
        {
            ToolbarImageButton targetButton = null;
            switch (mode)
            {
                case "cursor": targetButton = Cursor_Icon; break;
                case "pen":
                case "color": targetButton = GetPenToolbarButton(penType); break;
                case "eraser": targetButton = Eraser_Icon; break;
                case "eraserByStrokes":
                    targetButton = Eraser_Icon != null
                                   && ToolGroupViewProperties.GetIntegratedEraser(Eraser_Icon)
                        ? Eraser_Icon
                        : EraserByStrokes_Icon;
                    break;
                case "select": targetButton = SymbolIconSelect; break;
                case "roaming": targetButton = Roaming_Icon; break;
                case "shape": targetButton = ShapeDrawFloatingBarBtn; break;
            }
            return FindSelectionElementsForButton(targetButton);
        }

        private (Border selectionBG, Border indicatorBar, StackPanel contentPanel) FindSelectionElementsForButton(ToolbarImageButton button)
        {
            if (button == null || FloatingBarRootPanel == null) return (null, null, null);

            foreach (var border in FloatingBarRootPanel.Children.OfType<Border>())
            {
                if (border.Tag as string != ToolbarRegistry.ContentBorderTag || !(border.Child is Grid grid)) continue;

                StackPanel contentPanel = null;
                System.Windows.Controls.Canvas selectionCanvas = null;

                foreach (var gridChild in grid.Children.OfType<FrameworkElement>())
                {
                    if (gridChild is StackPanel sp && sp.Tag as string == ToolbarRegistry.ContentPanelTag)
                        contentPanel = sp;
                    else if (gridChild is System.Windows.Controls.Canvas canvas && canvas.Tag as string == ToolbarRegistry.SelectionCanvasTag)
                        selectionCanvas = canvas;
                }

                if (contentPanel == null) continue;

                bool containsButton = ContainsButton(contentPanel, button);
                if (containsButton)
                {
                    Border selectionBG = null;
                    Border indicatorBar = null;
                    if (selectionCanvas != null)
                    {
                        foreach (var canvasChild in selectionCanvas.Children.OfType<Border>())
                        {
                            if (canvasChild.Tag as string == ToolbarRegistry.SelectionBGTag)
                                selectionBG = canvasChild;
                            else if (canvasChild.Tag as string == ToolbarRegistry.IndicatorBarTag)
                                indicatorBar = canvasChild;
                        }
                    }
                    return (selectionBG, indicatorBar, contentPanel);
                }
            }

            var firstResult = GetFirstContentBorderElements();
            return firstResult;
        }

        private static bool ContainsButton(Panel panel, ToolbarImageButton button)
        {
            foreach (var child in panel.Children)
            {
                if (child == button) return true;
                if (child is Panel innerPanel && ContainsButton(innerPanel, button)) return true;
                if (child is ContentControl cc && cc.Content == button) return true;
                if (child is Decorator decorator && decorator.Child == button) return true;
            }
            return false;
        }

        private StackPanel FindContentPanelForButton(ToolbarImageButton button)
        {
            if (button == null || FloatingBarRootPanel == null) return null;

            foreach (var border in FloatingBarRootPanel.Children.OfType<Border>())
            {
                if (border.Tag as string != ToolbarRegistry.ContentBorderTag || !(border.Child is Grid grid)) continue;

                foreach (var gridChild in grid.Children.OfType<StackPanel>())
                {
                    if (gridChild.Tag as string == ToolbarRegistry.ContentPanelTag && ContainsButton(gridChild, button))
                        return gridChild;
                }
            }
            return null;
        }

        private (Border, Border, StackPanel) GetFirstContentBorderElements()
        {
            if (FloatingBarRootPanel == null) return (null, null, null);

            foreach (var border in FloatingBarRootPanel.Children.OfType<Border>())
            {
                if (border.Tag as string != ToolbarRegistry.ContentBorderTag || !(border.Child is Grid grid)) continue;

                Border selectionBG = null;
                Border indicatorBar = null;
                StackPanel contentPanel = null;

                foreach (var gridChild in grid.Children.OfType<FrameworkElement>())
                {
                    if (gridChild is StackPanel sp && sp.Tag as string == ToolbarRegistry.ContentPanelTag)
                        contentPanel = sp;
                    else if (gridChild is System.Windows.Controls.Canvas canvas && canvas.Tag as string == ToolbarRegistry.SelectionCanvasTag)
                    {
                        foreach (var canvasChild in canvas.Children.OfType<Border>())
                        {
                            if (canvasChild.Tag as string == ToolbarRegistry.SelectionBGTag)
                                selectionBG = canvasChild;
                            else if (canvasChild.Tag as string == ToolbarRegistry.IndicatorBarTag)
                                indicatorBar = canvasChild;
                        }
                    }
                }

                if (contentPanel != null)
                    return (selectionBG, indicatorBar, contentPanel);
            }
            return (null, null, null);
        }

        private static bool IsDescendantOf(DependencyObject child, DependencyObject parent)
        {
            if (child == null || parent == null) return false;
            var current = LogicalTreeHelper.GetParent(child);
            while (current != null)
            {
                if (current == parent) return true;
                current = LogicalTreeHelper.GetParent(current);
            }
            current = System.Windows.Media.VisualTreeHelper.GetParent(child);
            while (current != null)
            {
                if (current == parent) return true;
                current = System.Windows.Media.VisualTreeHelper.GetParent(current);
            }
            return false;
        }

        /// <summary>
        /// 获取当前选中的模式
        /// </summary>
        /// <returns>当前选中的模式名称</returns>
        public string GetCurrentSelectedMode()
        {
            try
            {
                // 优先使用缓存的模式，避免在浮动栏刷新时返回过时的模式信息
                if (!string.IsNullOrEmpty(_currentToolMode))
                {
                    return _currentToolMode;
                }

                // 如果缓存为空，则从inkCanvas状态推断模式
                if (inkCanvas.EditingMode == InkCanvasEditingMode.Select)
                {
                    return "select";
                }

                if (inkCanvas.EditingMode == InkCanvasEditingMode.Ink)
                {
                    // 检查是否是荧光笔模式
                    if (drawingAttributes != null && drawingAttributes.IsHighlighter)
                    {
                        return "color";
                    }

                    return "pen";
                }

                if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint)
                {
                    // 检查是面积擦还是线擦
                    if (Eraser_Icon != null && Eraser_Icon.Visibility == Visibility.Visible)
                    {
                        return "eraser";
                    }

                    if (EraserByStrokes_Icon != null && EraserByStrokes_Icon.Visibility == Visibility.Visible)
                    {
                        return "eraserByStrokes";
                    }
                }
                else if (inkCanvas.EditingMode == InkCanvasEditingMode.None)
                {
                    // Native freehand keeps physical EditingMode at None while logical
                    // tool remains pen/color. Prefer cached mode; fall back to cursor.
                    if (!string.IsNullOrEmpty(_currentToolMode)
                        && !string.Equals(_currentToolMode, "cursor", StringComparison.OrdinalIgnoreCase))
                        return _currentToolMode;
                    return "cursor";
                }
                else if (drawingShapeMode != 0)
                {
                    return "shape";
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"获取当前选中模式失败: {ex.Message}", LogHelper.LogType.Error);
            }

            return "cursor"; // 默认返回鼠标模式
        }

        /// <summary>
        /// 更新当前工具模式缓存
        /// </summary>
        /// <param name="mode">模式名称</param>
        private void UpdateCurrentToolMode(string mode)
        {
            TraceToolbarMode("UpdateCurrentToolMode(" + mode + ") begin");
            if (IsModeTransitionToolMutationBlocked)
            {
                TraceToolbarMode("UpdateCurrentToolMode(" + mode + ") blocked by mode transition");
                return;
            }
            if (!string.Equals(mode, "shape", StringComparison.OrdinalIgnoreCase))
            {
                isLongPressSelected = false;
                ResetShapeToolButtonFeedback();
                DiscardPendingShapeSelectionForToolChange();
            }
            if (_canvasGestureOwnsTouchInput && !string.Equals(_currentToolMode, mode, StringComparison.Ordinal))
                ResetCanvasGestureInput(false);
            if (mode != "select") LeavePresentationElementSelection();
            if (!string.Equals(mode, "roaming", StringComparison.Ordinal) && IsBoardRoamingMode)
            {
                EndBoardRoaming();
                ResetBoardRoamingContactState();
            }
            _currentToolMode = NormalizeToolModeForFreeze(mode);
            _globalHotkeyManager?.UpdateHotkeyStateForToolMode(
                string.Equals(_currentToolMode, "cursor", StringComparison.OrdinalIgnoreCase));
            // 单一事实来源：所有延迟的工具栏高光刷新都必须以当前工具为准，
            // 否则之前排队的“笔/选择”旧值会在切换完成后把高光又拉回去。
            _pendingHighlightMode = _currentToolMode;
            TraceToolbarMode("UpdateCurrentToolMode(" + mode + ") assigned=" + _currentToolMode);
            if (IsExternalAnnotationActive)
            {
                SyncPresentationAnnotation();
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send,
                    new Action(ApplyPresentationAnnotationRouting));
            }

            // 工具切换为非笔模式（橡皮/框选/图形/漫游/鼠标）时，扩展画布提示立即消失
            if (_currentToolMode != "pen" && _currentToolMode != "color")
            {
                HideEdgeExpandHint();
            }

            UpdateBoardRoamingButtonState();

            // Issue #285 更小批注栏：根据当前工具模式刷新迷你栏显示状态
            RefreshIdleMiniBarState();

            // 液态玻璃浮动栏：同步选中态高亮
            RefreshLiquidGlassBarActiveState();

            // 通知自动化系统：逻辑工具模式已变化。原生笔路径下物理 EditingMode 不变，
            // 触发器无法靠 EditingModeChanged 感知进/出批注，必须在此显式通知。
            AutomationBootstrap.Monitor?.NotifyInternalStateChanged();

            // 工具模式变化后同步刷新工具栏形态（批注/鼠标布局按 IsAnnotating 决定），
            // 否则会出现指示器已切到鼠标、形态仍停在批注的失步（退出白板时的两步走流程即如此）。
            UpdateToolbarComponentVisibility();

            // WindowChrome 模式下窗口没有逐像素透明，点击穿透必须显式跟随工具模式：
            // 鼠标模式放开（WS_EX_TRANSPARENT），批注/选择等模式收回，否则要么一直吞点击，
            // 要么批注时点不到画布。
            ApplyInputRoutingForCurrentTool("tool-mode");

            SyncWinRTInkPipelineWithLogicalTool();

            // 工具栏可能刚经历过重建/显隐/延迟刷新：最后统一以当前工具再落一次图标高光与指示条。
            SetFloatingBarHighlightPosition(_currentToolMode);
        }

        /// <summary>
        /// 自动化「切换批注模式」动作入口：进入/退出批注模式。
        /// 与画笔/光标按钮保持一致的 SetCurrentToolMode + UpdateCurrentToolMode 序列，
        /// 保证 _currentToolMode（逻辑工具）与原生湿墨迹管线同步。
        /// </summary>
        internal void SetAnnotationModeFromAutomation(bool enterAnnotation)
        {
            if (!SetCurrentToolMode(enterAnnotation ? InkCanvasEditingMode.Ink : InkCanvasEditingMode.None)) return;
            UpdateCurrentToolMode(enterAnnotation ? "pen" : "cursor");
            SetFloatingBarHighlightPosition(_currentToolMode);
        }

        #endregion

        /// <summary>
        /// 强制禁用所有双指手势功能（当多指书写模式启用时）
        /// </summary>
        private void ForceDisableTwoFingerGestures()
        {
            // 强制关闭所有双指手势设置
            Settings.Gesture.IsEnableTwoFingerTranslate = false;
            Settings.Gesture.IsEnableTwoFingerZoom = false;
            Settings.Gesture.IsEnableTwoFingerRotation = false;

            // 更新UI开关状态
            if (ToggleSwitchEnableTwoFingerTranslate != null)
                ToggleSwitchEnableTwoFingerTranslate.IsOn = false;
            if (ToggleSwitchEnableTwoFingerZoom != null)
                ToggleSwitchEnableTwoFingerZoom.IsOn = false;
            if (ToggleSwitchEnableTwoFingerRotation != null)
                ToggleSwitchEnableTwoFingerRotation.IsOn = false;

            // 更新设置窗口中的开关状态
            if (BoardToggleSwitchEnableTwoFingerTranslate != null)
                BoardToggleSwitchEnableTwoFingerTranslate.IsOn = false;
            if (BoardToggleSwitchEnableTwoFingerZoom != null)
                BoardToggleSwitchEnableTwoFingerZoom.IsOn = false;
            if (BoardToggleSwitchEnableTwoFingerRotation != null)
                BoardToggleSwitchEnableTwoFingerRotation.IsOn = false;
        }

    }
}
