using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 窗口 Z 序/前台变化的系统事件监听。
    /// <para>用 <c>SetWinEventHook</c> 替代 400~500ms 轮询：窗口被其他应用压下去、
    /// 主窗口激活、工具栏被重新排序时立刻收到通知，回调合并后投递到 UI 线程。</para>
    /// <para>hook 回调运行在系统线程，只做一次 Dispatcher 排队，不访问任何 WPF 对象。</para>
    /// </summary>
    internal sealed class ZOrderWatcher : IDisposable
    {
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_OBJECT_REORDER = 0x8004;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

        private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint threadId, uint eventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax,
            IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        private readonly Dispatcher _dispatcher;
        private readonly Action _onChanged;
        private WinEventDelegate _callback;
        private IntPtr _foregroundHook;
        private IntPtr _reorderHook;
        private bool _pending;
        private bool _disposed;

        public ZOrderWatcher(Dispatcher dispatcher, Action onChanged)
        {
            _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
            _onChanged = onChanged;
        }

        public void Start()
        {
            if (_disposed || _callback != null) return;

            // 委托必须由字段持有，否则 GC 后原生回调会指向已释放的 thunk。
            _callback = OnWinEvent;
            _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _callback, 0, 0, WINEVENT_OUTOFCONTEXT);
            _reorderHook = SetWinEventHook(EVENT_OBJECT_REORDER, EVENT_OBJECT_REORDER,
                IntPtr.Zero, _callback, 0, 0, WINEVENT_OUTOFCONTEXT);
        }

        private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint threadId, uint eventTime)
        {
            if (_disposed || _pending) return;

            _pending = true;
            try
            {
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    _pending = false;
                    if (_disposed) return;
                    try { _onChanged?.Invoke(); }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[ZOrderWatcher] 回调失败: {ex.Message}",
                            LogHelper.LogType.Warning);
                    }
                }), DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                _pending = false;
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_foregroundHook != IntPtr.Zero)
            {
                try { UnhookWinEvent(_foregroundHook); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                _foregroundHook = IntPtr.Zero;
            }

            if (_reorderHook != IntPtr.Zero)
            {
                try { UnhookWinEvent(_reorderHook); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                _reorderHook = IntPtr.Zero;
            }

            _callback = null;
        }
    }
}
