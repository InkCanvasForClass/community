using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 全局触摸/笔输入管线：只做与具体控件无关的基础设施。
    /// </summary>
    /// <remarks>
    /// 1. 新接触按下时，释放挂在**别的窗口**上的鼠标捕获（WPF 的 MouseDevice 是进程级单例，
    ///    画布/笔某次丢了 Up 的残留捕获会把后续触摸提升出的鼠标送回旧元素）。
    /// 2. 在 Win32 消息层最早的时刻释放别的窗口遗留的原生捕获。
    /// 3. 所有接触结束后，清理主窗口（画布）残留的捕获。
    /// 4. 记录笔输入栈内的异常（Up 事件里抛异常会中断 WPF 的触摸复位逻辑）。
    ///
    /// 不再包含任何 ComboBox / 具体控件的行为改写：实测那些拦截会把正常点击吃掉。
    /// </remarks>
    internal static class GlobalTouchInput
    {
        private const int WM_TOUCH = 0x0240;
        private const int WM_POINTERDOWN = 0x0246;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;

        private const uint GA_ROOT = 2;
        private const int VK_LBUTTON = 0x01;
        private const long ContactStaleMs = 5000;

        private static bool _initialized;

        private static readonly ConditionalWeakTable<PresentationSource, object> GestureDisabledSources = new();

        private static readonly Dictionary<int, long> ActiveTouchContacts = new();
        private static readonly Dictionary<int, long> ActiveStylusContacts = new();

        /// <summary>一次接触完全结束（触摸/笔抬起、状态已复位）后触发，供上层做空闲收尾。</summary>
        internal static event Action ContactsEnded;

        internal static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            InputManager.Current.PreProcessInput += OnPreProcessInput;
            ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;

            AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
        }

        #region 接触状态

        /// <summary>供模式切换收尾判断是否仍有物理接触，包含已被上层吞掉的事件。</summary>
        internal static bool HasAnyActiveContact() => HasActiveContact();

        private static bool HasActiveContact()
        {
            long now = Environment.TickCount64;
            return HasFreshContact(ActiveTouchContacts, now) || HasFreshContact(ActiveStylusContacts, now);
        }

        private static bool HasFreshContact(Dictionary<int, long> contacts, long now)
        {
            if (contacts.Count == 0) return false;

            List<int> stale = null;
            bool fresh = false;
            foreach (var pair in contacts)
            {
                if (now - pair.Value <= ContactStaleMs) fresh = true;
                else (stale ??= new List<int>()).Add(pair.Key);
            }

            if (stale != null)
            {
                foreach (int id in stale) contacts.Remove(id);
            }

            return fresh;
        }

        private static bool HasContactSeenWithin(long windowMs)
        {
            long now = Environment.TickCount64;
            foreach (var pair in ActiveTouchContacts)
            {
                if (now - pair.Value <= windowMs) return true;
            }
            foreach (var pair in ActiveStylusContacts)
            {
                if (now - pair.Value <= windowMs) return true;
            }
            return false;
        }

        #endregion

        #region WPF 输入预处理

        private static void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
        {
            var input = e.StagingItem?.Input;
            if (input == null) return;

            TrackContacts(input);

            // 接触结束是天然的空闲点：在这里清理画布上因丢失 Up 残留的鼠标捕获，
            // 不再靠 1 秒一次的定时轮询（没有输入时本来也没有可清理的对象）。
            if (IsContactEnd(input))
            {
                NotifyContactsEnded(input);
                return;
            }

            if (!IsContactStart(input)) return;

            try
            {
                ReleaseStaleMouseCapture(input);
                DisableSystemGestures(input);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        private static bool IsContactStart(InputEventArgs input)
        {
            return input is TouchEventArgs && input.RoutedEvent == UIElement.PreviewTouchDownEvent
                || input is StylusEventArgs && input.RoutedEvent == Stylus.PreviewStylusDownEvent;
        }

        private static bool IsContactEnd(InputEventArgs input)
        {
            return input is TouchEventArgs && input.RoutedEvent == UIElement.PreviewTouchUpEvent
                || input is StylusEventArgs && input.RoutedEvent == Stylus.PreviewStylusUpEvent;
        }

        /// <summary>
        /// 接触结束后的空闲收尾：释放残留捕获并通知上层（替代原来的 1 秒轮询定时器）。
        /// 排到输入路由之后执行，此时捕获与 IsStylusCaptured 才是最终值。
        /// </summary>
        private static void NotifyContactsEnded(InputEventArgs input)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            dispatcher.BeginInvoke(new Action(() =>
            {
                try { ReleaseCaptureWhenIdle(); }
                catch (Exception ex) { Debug.WriteLine(ex); }

                try { ContactsEnded?.Invoke(); }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }), DispatcherPriority.Background);
        }

        private static void TrackContacts(InputEventArgs input)
        {
            long now = Environment.TickCount64;

            if (input is TouchEventArgs touch)
            {
                int id = touch.TouchDevice?.Id ?? -1;
                if (id < 0) return;

                if (input.RoutedEvent == UIElement.PreviewTouchDownEvent
                    || input.RoutedEvent == UIElement.PreviewTouchMoveEvent)
                    ActiveTouchContacts[id] = now;
                else if (input.RoutedEvent == UIElement.PreviewTouchUpEvent)
                    ActiveTouchContacts.Remove(id);
                return;
            }

            if (input is StylusEventArgs stylus)
            {
                int id = stylus.StylusDevice?.Id ?? -1;
                if (id < 0) return;

                if (input.RoutedEvent == Stylus.PreviewStylusDownEvent
                    || input.RoutedEvent == Stylus.PreviewStylusMoveEvent)
                    ActiveStylusContacts[id] = now;
                else if (input.RoutedEvent == Stylus.PreviewStylusUpEvent)
                    ActiveStylusContacts.Remove(id);
            }
        }

        /// <summary>
        /// 新接触落在新窗口上时，旧窗口残留的 WPF 鼠标捕获已经无效，直接释放。
        /// 同一窗口内的捕获保留；弹层（PopupRoot）的捕获是下拉框/菜单自己的，不能动。
        /// </summary>
        private static void ReleaseStaleMouseCapture(InputEventArgs input)
        {
            var captured = Mouse.Captured;
            if (captured == null) return;

            PresentationSource inputSource = null;
            try { inputSource = input.Device?.ActiveSource; }
            catch (Exception ex) { Debug.WriteLine(ex); }

            if (inputSource == null) return;
            if (captured is not DependencyObject capturedElement) return;
            if (IsPopupRootElement(capturedElement)) return;

            // 滑块/滚动条拖动拇指（Thumb）的捕获：新接触按下说明上一次拖动已经结束，
            // 残留捕获会抢走本次点击（典型现象：触摸屏拖完滑块后要点两下其他控件才有反应）。
            if (capturedElement is System.Windows.Controls.Primitives.Thumb)
            {
                LogHelper.WriteLogToFile(
                    $"[触摸全局] 新接触释放拖动拇指残留捕获 {capturedElement.GetType().Name}",
                    LogHelper.LogType.Trace);
                Mouse.Capture(null);
                return;
            }

            var capturedSource = PresentationSource.FromDependencyObject(capturedElement);
            if (capturedSource != null && ReferenceEquals(capturedSource, inputSource))
                return;

            // 捕获与新接触都位于弹层（PopupRoot）：ComboBox 展开时会用子捕获维持下拉，
            // 而下拉项落在另一个 Popup 窗口里。若在这里释放 ComboBox 的捕获，下拉会立即收起，
            // 本次触摸继续命中下层控件，表现为点到弹层下面的开关/按钮。弹层之间的交互不动捕获。
            if (IsPopupRootSource(capturedSource) && IsPopupRootSource(inputSource))
                return;

            // 普通窗口（设置页、OOBE）里的 ComboBox：捕获握在 ComboBox 自身（捕获源是窗口，
            // 命不中上面的“弹层↔弹层”豁免），而手指点的下拉项在独立 Popup 窗口里。
            // 此时若释放捕获，ComboBox 会当作失焦立即收起下拉，触摸永远选不中任何选项
            // （工具栏弹层内的 ComboBox 因为两者都是 PopupRoot 所以不受影响）。
            if (IsPopupRootSource(inputSource) && HasOpenComboBoxInChain(capturedElement))
            {
                LogHelper.WriteLogToFile(
                    $"[触摸全局] 保留展开中 ComboBox 的捕获 captured={capturedElement.GetType().Name}",
                    LogHelper.LogType.Trace);
                return;
            }

            LogHelper.WriteLogToFile(
                $"[触摸全局] 接触按下释放捕获 captured={capturedElement.GetType().Name} " +
                $"capturedHwnd=0x{((capturedSource as HwndSource)?.Handle ?? IntPtr.Zero).ToInt64():X} " +
                $"contactHwnd=0x{((inputSource as HwndSource)?.Handle ?? IntPtr.Zero).ToInt64():X}",
                LogHelper.LogType.Trace);

            Mouse.Capture(null);
        }

        /// <summary>只清理主窗口（画布）残留的捕获，其它窗口的捕获归各自控件管理。</summary>
        private static void ReleaseCaptureWhenIdle()
        {
            try
            {
                var captured = Mouse.Captured;
                if (captured == null) return;
                if (captured is not DependencyObject element) return;
                if (!IsMainWindowCapture(element)) return;

                string typeName = element.GetType().Name;
                if (typeName == "ComboBox" || typeName == "ComboBoxItem") return;

                if (HasActiveContact()) return;
                if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0) return;

                LogHelper.WriteLogToFile(
                    $"[触摸全局] 无活动接触，释放主窗口残留捕获 {typeName}",
                    LogHelper.LogType.Trace);
                Mouse.Capture(null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        private static bool IsMainWindowCapture(DependencyObject element)
        {
            try
            {
                return PresentationSource.FromDependencyObject(element)?.RootVisual is MainWindow;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                return false;
            }
        }

        #endregion

        #region Win32 消息层

        /// <summary>
        /// 触控提升出的鼠标消息会先于 WPF 的触摸事件到达。在消息层最早期把别的窗口遗留的
        /// 原生捕获清掉，本次接触的提升鼠标才会落到手指真正所在的窗口。
        /// </summary>
        private static void OnThreadFilterMessage(ref MSG msg, ref bool handled)
        {
            if (msg.hwnd == IntPtr.Zero) return;

            int message = msg.message;
            if (message != WM_POINTERDOWN && message != WM_TOUCH
                && message != WM_LBUTTONDOWN && message != WM_RBUTTONDOWN) return;

            try
            {
                ReleaseForeignNativeCapture(msg.hwnd, message);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        private static void ReleaseForeignNativeCapture(IntPtr messageHwnd, int message)
        {
            // 已有接触仍在活动（例如笔正在书写，另一根手指碰了菜单）：不能抢走进行中的捕获。
            if (HasContactSeenWithin(400)) return;

            // 落在 Popup 弹层上的消息不在这里处理：下拉框/菜单靠自己的捕获维持展开与选中。
            if (IsPopupRootWindow(messageHwnd)) return;

            var capture = GetCapture();
            if (capture == IntPtr.Zero || capture == messageHwnd) return;

            uint threadId = GetWindowThreadProcessId(capture, out uint processId);
            if (processId != (uint)Environment.ProcessId) return;

            if (GetAncestor(capture, GA_ROOT) == GetAncestor(messageHwnd, GA_ROOT)) return;
            if (threadId != GetCurrentThreadId()) return;

            if (!ReleaseCapture()) return;

            LogHelper.WriteLogToFile(
                $"[触摸全局] msg=0x{message:X} 新接触释放遗留原生捕获 0x{capture.ToInt64():X}（接触窗口 0x{messageHwnd.ToInt64():X}）",
                LogHelper.LogType.Trace);
        }

        private static bool IsPopupRootElement(DependencyObject element)
        {
            return element?.GetType().Name == "PopupRoot";
        }

        /// <summary>捕获元素是否属于一个正在展开下拉的 ComboBox（含其模板内部元素）。</summary>
        private static bool HasOpenComboBoxInChain(DependencyObject element)
        {
            try
            {
                int guard = 0;
                while (element != null && guard++ < 16)
                {
                    if (element is System.Windows.Controls.ComboBox combo && combo.IsDropDownOpen)
                    {
                        return true;
                    }

                    element = element is System.Windows.Media.Visual
                        || element is System.Windows.Media.Media3D.Visual3D
                        ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                        : LogicalTreeHelper.GetParent(element);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }

            return false;
        }

        /// <summary>
        /// 该呈现源是否是一个弹层（PopupRoot）窗口。
        /// 下拉框列表、子菜单都宿主在独立的 Popup 窗口中，与母弹层分属不同 HwndSource。
        /// </summary>
        private static bool IsPopupRootSource(PresentationSource source)
        {
            try
            {
                return source?.RootVisual != null && IsPopupRootElement(source.RootVisual as DependencyObject);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                return false;
            }
        }

        private static bool IsPopupRootWindow(IntPtr hwnd)
        {
            try
            {
                return HwndSource.FromHwnd(hwnd)?.RootVisual?.GetType().Name == "PopupRoot";
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                return false;
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetCapture();

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        #endregion

        #region 诊断与手势

        private static int _inputExceptionLogCount;

        /// <summary>
        /// WPF 在 Up 事件里抛异常会中断 StylusLogic.PostProcessInput 的复位逻辑，
        /// 导致之后触摸事件与触控转鼠标失效。只记录命中 WISP/Stylus 栈的异常。
        /// </summary>
        private static void OnFirstChanceException(object sender, FirstChanceExceptionEventArgs e)
        {
            if (_inputExceptionLogCount >= 20) return;

            try
            {
                var ex = e.Exception;
                string stack = ex?.StackTrace;
                if (string.IsNullOrEmpty(stack)) return;
                if (!stack.Contains("WispLogic") && !stack.Contains("StylusLogic")
                    && !stack.Contains("StylusTouchDevice") && !stack.Contains("PenThreadWorker"))
                    return;

                _inputExceptionLogCount++;
                LogHelper.WriteLogToFile(
                    $"[触摸全局] 笔输入栈内异常 {ex.GetType().Name}: {ex.Message} | {stack}",
                    LogHelper.LogType.Error);
            }
            catch
            {
            }
        }

        private static void DisableSystemGestures(InputEventArgs input)
        {
            DependencyObject originalSource = null;
            PresentationSource source = null;

            if (input is TouchEventArgs touch)
            {
                originalSource = touch.OriginalSource as DependencyObject;
                source = touch.TouchDevice?.ActiveSource;
            }
            else if (input is StylusEventArgs stylus
                && stylus.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch)
            {
                originalSource = stylus.OriginalSource as DependencyObject;
                source = stylus.StylusDevice?.ActiveSource;
            }

            DisableGestures(originalSource);

            var root = source?.RootVisual;
            if (root != null && source != null && GestureDisabledSources.TryAdd(source, new object()))
            {
                DisableGestures(root);
            }
        }

        private static void DisableGestures(DependencyObject element)
        {
            if (element == null) return;

            Stylus.SetIsPressAndHoldEnabled(element, false);
            Stylus.SetIsFlicksEnabled(element, false);
            Stylus.SetIsTapFeedbackEnabled(element, false);
            Stylus.SetIsTouchFeedbackEnabled(element, false);
        }

        #endregion
    }
}
