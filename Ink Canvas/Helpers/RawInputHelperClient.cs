using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using TouchSuite.RawInput;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 父进程侧 helper 客户端：创建共享内存/事件，启动独立的 RawInput helper，
    /// 并通过独立等待线程把共享内存中的输入事件合并投递到 UI。
    /// </summary>
    internal sealed class RawInputHelperClient : IDisposable
    {
        private const string HelperFileName = "InkCanvas.RawInputHelper.exe";
        private const string HelperSwitch = "--rawinput-helper";
        private const string SharedMemoryArg = "--rawinput-shm=";
        private const string WakeEventArg = "--rawinput-wake=";
        private const string WakePendingEventArg = "--rawinput-wake-pending=";
        private const string StopEventArg = "--rawinput-stop=";
        private const string ParentPidArg = "--rawinput-parent=";
        private const string ParentWindowArg = "--rawinput-hwnd=";

        private readonly Dispatcher _dispatcher;
        private readonly Action _dataAvailable;
        private readonly Action<string> _faulted;
        private readonly IntPtr _parentWindow;
        private readonly string _sharedMemoryName;
        private readonly string _wakeEventName;
        private readonly string _wakePendingEventName;
        private readonly string _stopEventName;
        private readonly ManualResetEvent _readerStop = new(false);
        private readonly ManualResetEvent _processExit = new(false);
        private RawInputSharedRingBuffer _buffer;
        private EventWaitHandle _wakeEvent;
        private EventWaitHandle _wakePendingEvent;
        private EventWaitHandle _stopEvent;
        private Process _helper;
        private Thread _readerThread;
        private string _helperLogPath;
        private int _uiNotificationPending;
        private int _stopping;

        internal RawInputHelperClient(Dispatcher dispatcher, IntPtr parentWindow,
            Action dataAvailable, Action<string> faulted)
        {
            _dispatcher = dispatcher;
            _dataAvailable = dataAvailable;
            _faulted = faulted;
            _parentWindow = parentWindow;

            string suffix = $"{Environment.ProcessId}.{Guid.NewGuid():N}";
            _sharedMemoryName = $"Local\\ICC.RawInput.{suffix}";
            _wakeEventName = $"Local\\ICC.RawInput.Wake.{suffix}";
            _wakePendingEventName = $"Local\\ICC.RawInput.WakePending.{suffix}";
            _stopEventName = $"Local\\ICC.RawInput.Stop.{suffix}";
        }

        internal int TouchDeviceCount =>
            RawInputDeviceUsage.UnpackHelperTouchDeviceCount(_buffer?.TouchDeviceCount ?? 0);
        internal int PenDeviceCount =>
            RawInputDeviceUsage.UnpackHelperPenDeviceCount(_buffer?.TouchDeviceCount ?? 0);
        internal bool HelperElevated => _buffer?.IsHelperElevated == true;
        internal int HelperPid => _buffer?.HelperPid ?? 0;
        internal long DroppedItems => _buffer?.DroppedItems ?? 0;
        internal string HelperLogPath => _helperLogPath;

        internal static bool ShouldUseElevatedHelper(
            bool configured, bool parentElevated, bool forceLocal)
        {
            return configured && !parentElevated && !forceLocal;
        }

        internal bool TryStart(out string detail)
        {
            bool parentElevated = AppRestartHelper.IsRunningAsAdmin();
            if (parentElevated)
            {
                detail = "主进程已具有管理员权限，无需启动 helper";
                return false;
            }

            try
            {
                _buffer = RawInputSharedRingBuffer.CreateHost(_sharedMemoryName);
                _buffer.UseSystemPointerPosition = RawMouseInput.UseSystemPointerPosition;
                _wakeEvent = new EventWaitHandle(
                    false, EventResetMode.AutoReset, _wakeEventName);
                _wakePendingEvent = new EventWaitHandle(
                    false, EventResetMode.ManualReset, _wakePendingEventName);
                _stopEvent = new EventWaitHandle(
                    false, EventResetMode.AutoReset, _stopEventName);

                string exePath = Path.Combine(AppContext.BaseDirectory, HelperFileName);
                if (!File.Exists(exePath))
                {
                    detail = $"RawInput helper 不存在：{exePath}";
                    Dispose();
                    return false;
                }

                string arguments =
                    $"{HelperSwitch} "
                    + $"{SharedMemoryArg}\"{_sharedMemoryName}\" "
                    + $"{WakeEventArg}\"{_wakeEventName}\" "
                    + $"{WakePendingEventArg}\"{_wakePendingEventName}\" "
                    + $"{StopEventArg}\"{_stopEventName}\" "
                    + $"{ParentPidArg}{Environment.ProcessId} "
                    + $"{ParentWindowArg}0x{unchecked((ulong)_parentWindow.ToInt64()):X}";

                var startInfo = new ProcessStartInfo(exePath)
                {
                    Arguments = arguments,
                    WorkingDirectory = App.RootPath,
                    UseShellExecute = !parentElevated,
                    Verb = parentElevated ? null : "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true
                };

                _helper = Process.Start(startInfo);
                if (_helper == null)
                {
                    detail = "Process.Start 未返回 helper 进程";
                    Dispose();
                    return false;
                }

                _helperLogPath = Path.Combine(Path.GetTempPath(),
                    $"ICC.RawInputHelper.{Environment.ProcessId}.{_helper.Id}.log");
                _helper.EnableRaisingEvents = true;
                _helper.Exited += (_, _) => _processExit.Set();

                var deadline = Environment.TickCount64 + 15000;
                while (Environment.TickCount64 < deadline)
                {
                    if (_buffer.IsReady)
                    {
                        StartReaderThread();
                        detail =
                            $"helper pid={_buffer.HelperPid} elevated={_buffer.IsHelperElevated} "
                            + $"touchDevices={TouchDeviceCount} penDevices={PenDeviceCount} "
                            + $"wake={(_parentWindow != IntPtr.Zero ? "PostMessage" : "event")} "
                            + $"log={_helperLogPath}";
                        return true;
                    }

                    if (_helper.HasExited)
                    {
                        detail =
                            $"helper 提前退出 exit=0x{_helper.ExitCode:X8} "
                            + _buffer.GetLastError() + $" log={_helperLogPath}";
                        Dispose();
                        return false;
                    }
                    Thread.Sleep(10);
                }

                detail = $"helper 启动超时 log={_helperLogPath}";
                Dispose();
                return false;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                Dispose();
                return false;
            }
        }

        internal int Drain(List<InputItem> output)
            => _buffer?.Drain(output) ?? 0;

        internal void ResetWakePending()
        {
            try { _wakePendingEvent?.Reset(); }
            catch { }
        }

        internal void SetUseSystemPointerPosition(bool enabled)
        {
            if (_buffer != null)
                _buffer.UseSystemPointerPosition = enabled;
        }

        private void StartReaderThread()
        {
            _readerThread = new Thread(ReaderThreadProc)
            {
                IsBackground = true,
                Name = "RawInput helper shared-memory reader"
            };
            _readerThread.Start();
        }

        private void ReaderThreadProc()
        {
            WaitHandle[] waits =
            {
                _wakeEvent,
                _readerStop,
                _processExit
            };

            while (!IsStopping())
            {
                int index = WaitHandle.WaitAny(waits);
                if (index == 0)
                {
                    QueueUiNotification();
                    continue;
                }
                if (index == 1)
                    break;
                if (index == 2 && !IsStopping())
                {
                    string error = "";
                    int exitCode = 0;
                    try
                    {
                        exitCode = _helper.ExitCode;
                        error = _buffer?.GetLastError() ?? "";
                    }
                    catch
                    {
                    }
                    PostFault(
                        $"RawInput helper 已退出 exit=0x{exitCode:X8} {error} "
                        + $"log={_helperLogPath}");
                    break;
                }
            }
        }

        private void QueueUiNotification()
        {
            if (Interlocked.Exchange(ref _uiNotificationPending, 1) != 0)
                return;

            _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                Volatile.Write(ref _uiNotificationPending, 0);
                _dataAvailable?.Invoke();
            }));
        }

        private void PostFault(string message)
        {
            if (IsStopping()) return;
            try
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Input,
                    new Action(() => _faulted?.Invoke(message)));
            }
            catch
            {
            }
        }

        private bool IsStopping()
            => Volatile.Read(ref _stopping) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _stopping, 1) != 0)
                return;

            try { _stopEvent?.Set(); } catch { }
            try { _readerStop.Set(); } catch { }

            try
            {
                if (_helper != null && !_helper.HasExited)
                {
                    if (!_helper.WaitForExit(1500))
                        _helper.Kill();
                }
            }
            catch
            {
            }

            try { _readerThread?.Join(500); } catch { }

            try { _buffer?.Dispose(); } catch { }
            try { _wakeEvent?.Dispose(); } catch { }
            try { _wakePendingEvent?.Dispose(); } catch { }
            try { _stopEvent?.Dispose(); } catch { }
            try { _helper?.Dispose(); } catch { }
            _readerStop.Dispose();
            _processExit.Dispose();
        }
    }
}
