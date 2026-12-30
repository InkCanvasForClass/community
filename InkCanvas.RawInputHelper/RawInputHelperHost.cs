using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Ink_Canvas.Helpers;
using TouchSuite.RawInput;

namespace InkCanvas.RawInputHelper
{
    internal static class RawInputHelperHost
    {
        internal const string HelperSwitch = "--rawinput-helper";
        internal const string SharedMemoryArg = "--rawinput-shm=";
        internal const string WakeEventArg = "--rawinput-wake=";
        internal const string WakePendingEventArg = "--rawinput-wake-pending=";
        internal const string StopEventArg = "--rawinput-stop=";
        internal const string ParentPidArg = "--rawinput-parent=";
        internal const string ParentWindowArg = "--rawinput-hwnd=";

        // PROCESS_INFORMATION_CLASS.ProcessPowerThrottling = 4
        private const int ProcessPowerThrottling = 4;
        private const uint ProcessPowerThrottlingCurrentVersion = 1;
        private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;

        private static readonly long WakeFallbackIntervalTicks =
            Math.Max(1L, Stopwatch.Frequency * 16 / 1000);

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessPowerThrottlingState
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        private static readonly object LogGate = new();
        private static readonly List<RawHidTouch.RawFrame> AnnotatedFrames = new();
        private static readonly Dictionary<IntPtr, (string Source, ushort Page, ushort Usage, string Encoded)> EncodedDeviceNames = new();
        private static string _logPath;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg,
            IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(
            IntPtr process,
            int processInformationClass,
            ref ProcessPowerThrottlingState processInformation,
            int processInformationSize);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        /// <summary>
        /// Absolute mice and GetCursorPos are converted to screen pixels inside this process.
        /// Keep the helper on the same physical-pixel coordinate space as the PMv2 main app.
        /// </summary>
        private static void EnsurePerMonitorV2Awareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                    return;
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }

            try
            {
                if (SetProcessDpiAwareness(2) == 0)
                    return;
            }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }

            try { SetProcessDPIAware(); }
            catch (EntryPointNotFoundException) { }
            catch (DllNotFoundException) { }
        }

        internal static bool IsHelperCommand(string[] args)
        {
            foreach (string arg in args)
            {
                if (string.Equals(arg, HelperSwitch, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        internal static int Run(string[] args)
        {
            RawInputSharedRingBuffer buffer = null;
            EventWaitHandle wakeEvent = null;
            EventWaitHandle wakePendingEvent = null;
            EventWaitHandle stopEvent = null;
            bool highResTimerEnabled = false;
            EncodedDeviceNames.Clear();
            AnnotatedFrames.Clear();
            try
            {
                string sharedMemoryName = ReadArg(args, SharedMemoryArg);
                string wakeEventName = ReadArg(args, WakeEventArg);
                string wakePendingEventName = ReadArg(args, WakePendingEventArg);
                string stopEventName = ReadArg(args, StopEventArg);
                string parentPidText = ReadArg(args, ParentPidArg);
                IntPtr parentWindow = ReadWindowHandle(args, ParentWindowArg);
                if (string.IsNullOrWhiteSpace(sharedMemoryName)
                    || string.IsNullOrWhiteSpace(wakeEventName)
                    || string.IsNullOrWhiteSpace(stopEventName)
                    || !int.TryParse(parentPidText, out int parentPid)
                    || parentPid <= 0)
                {
                    return 2;
                }

                EnsurePerMonitorV2Awareness();

                _logPath = Path.Combine(Path.GetTempPath(),
                    $"ICC.RawInputHelper.{parentPid}.{Environment.ProcessId}.log");
                AppendLog("helper starting");
                highResTimerEnabled = ApplyHelperPerformanceMode();

                buffer = RawInputSharedRingBuffer.OpenProducer(sharedMemoryName);
                wakeEvent = EventWaitHandle.OpenExisting(wakeEventName);
                if (!string.IsNullOrWhiteSpace(wakePendingEventName))
                {
                    try { wakePendingEvent = EventWaitHandle.OpenExisting(wakePendingEventName); }
                    catch (Exception ex) { AppendLog("open wakePendingEvent failed: " + ex.Message); }
                }
                stopEvent = EventWaitHandle.OpenExisting(stopEventName);

                RawInputDiagnostics.Sink = AppendLog;
                RawHidTouch.RequireContactSize = false;
                RawMouseInput.UseSystemPointerPositionProvider =
                    () => buffer.UseSystemPointerPosition;

                long dropped = 0;
                int postMessageFailures = 0;
                int inputThreadPriorityApplied = 0;
                long lastWakePostTicks = 0;
                InputThread.ItemSink = item =>
                {
                    if (Interlocked.Exchange(ref inputThreadPriorityApplied, 1) == 0)
                    {
                        try { Thread.CurrentThread.Priority = ThreadPriority.Highest; }
                        catch { }
                    }

                    bool published;
                    try
                    {
                        published = buffer.TryPublish(AnnotateDeviceUsage(item));
                    }
                    finally
                    {
                        // The reusable frame list only needs to live for the synchronous publish.
                        AnnotatedFrames.Clear();
                    }
                    if (published)
                    {
                        long nowTicks = Stopwatch.GetTimestamp();
                        bool shouldPost = wakePendingEvent == null
                            || !wakePendingEvent.WaitOne(0)
                            || nowTicks - lastWakePostTicks >= WakeFallbackIntervalTicks;
                        if (!shouldPost)
                            return;

                        if (wakePendingEvent != null)
                        {
                            try { wakePendingEvent.Set(); }
                            catch { }
                        }
                        lastWakePostTicks = nowTicks;

                        bool posted = parentWindow != IntPtr.Zero
                            && PostMessageW(parentWindow, (uint)InputThread.WakeMessage,
                                IntPtr.Zero, IntPtr.Zero);
                        if (!posted)
                        {
                            // HWND invalidation is expected during shutdown. The event
                            // remains as a compatibility fallback for callers without one.
                            if (Interlocked.Increment(ref postMessageFailures) <= 3)
                                AppendLog("parent wake PostMessage failed, using event");
                            wakeEvent.Set();
                        }
                    }
                    else if (Interlocked.Increment(ref dropped) <= 20)
                    {
                        AppendLog($"shared ring full or item too large: dropped={dropped}");
                    }
                };

                if (!InputThread.Start(IntPtr.Zero, registerMouse: true,
                        out string detail, out List<RawHidTouch.HidDeviceInfo> devices))
                {
                    buffer.SetLastError("InputThread.Start failed: " + detail);
                    AppendLog("InputThread.Start failed: " + detail);
                    return 3;
                }

                int touchDeviceCount = 0;
                int penDeviceCount = 0;
                foreach (var device in devices)
                {
                    if (RawInputDeviceUsage.IsTouchUsage(device.UsagePage, device.Usage))
                    {
                        touchDeviceCount++;
                    }
                    else if (RawInputDeviceUsage.IsPenUsage(device.UsagePage, device.Usage))
                    {
                        penDeviceCount++;
                    }
                    AppendLog(
                        $"device usage=0x{device.UsagePage:X2}:0x{device.Usage:X2} "
                        + $"handle=0x{device.Handle.ToInt64():X} {device.Name}");
                }

                bool elevated = IsElevated();
                buffer.MarkReady(
                    RawInputDeviceUsage.PackHelperDeviceCounts(touchDeviceCount, penDeviceCount),
                    Environment.ProcessId,
                    elevated);
                AppendLog(
                    $"ready touchDevices={touchDeviceCount} penDevices={penDeviceCount} "
                    + $"elevated={elevated} "
                    + $"parent={parentPid}");

                using var parent = Process.GetProcessById(parentPid);
                while (!buffer.StopRequested)
                {
                    if (parent.HasExited || stopEvent.WaitOne(100))
                        break;
                }

                AppendLog("stop requested");
                return 0;
            }
            catch (Exception ex)
            {
                try { buffer?.SetLastError(ex.ToString()); }
                catch { }
                AppendLog("helper failed: " + ex);
                return 1;
            }
            finally
            {
                InputThread.ItemSink = null;
                RawMouseInput.UseSystemPointerPositionProvider = null;
                try { InputThread.Stop(); }
                catch { }
                RawInputDiagnostics.Sink = null;
                EncodedDeviceNames.Clear();
                AnnotatedFrames.Clear();
                if (highResTimerEnabled)
                {
                    try { timeEndPeriod(1); }
                    catch { }
                }
                stopEvent?.Dispose();
                wakePendingEvent?.Dispose();
                wakeEvent?.Dispose();
                buffer?.Dispose();
            }
        }

        /// <summary>
        /// 退出 Windows EcoQoS 效率模式节流、提升计时器精度并将进程设为 High 优先级
        /// （搭配采集线程 Highest，总基优先级 15；不用 RealTime 避免抢占内核/DWM/HID 驱动导致整机卡死）。
        /// </summary>
        private static bool ApplyHelperPerformanceMode()
        {
            bool highResTimer = false;
            try
            {
                var state = new ProcessPowerThrottlingState
                {
                    Version = ProcessPowerThrottlingCurrentVersion,
                    ControlMask = ProcessPowerThrottlingExecutionSpeed,
                    StateMask = 0
                };
                bool ok = SetProcessInformation(
                    GetCurrentProcess(),
                    ProcessPowerThrottling,
                    ref state,
                    Marshal.SizeOf<ProcessPowerThrottlingState>());
                AppendLog($"ecoQosOptOut={ok}");
            }
            catch (Exception ex)
            {
                AppendLog("ecoQosOptOut failed: " + ex.Message);
            }

            try
            {
                using var current = Process.GetCurrentProcess();
                current.PriorityClass = ProcessPriorityClass.High;
                AppendLog($"priorityClass={current.PriorityClass}");
            }
            catch (Exception ex)
            {
                AppendLog("set PriorityClass=High failed: " + ex.Message);
            }

            try
            {
                highResTimer = timeBeginPeriod(1) == 0;
                AppendLog($"highResTimer={highResTimer}");
            }
            catch (Exception ex)
            {
                AppendLog("timeBeginPeriod failed: " + ex.Message);
            }

            return highResTimer;
        }

        private static string ReadArg(string[] args, string prefix)
        {
            foreach (string arg in args)
            {
                if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return arg.Substring(prefix.Length);
            }
            return "";
        }

        private static InputItem AnnotateDeviceUsage(InputItem item)
        {
            if (item.IsMouse || item.Frames == null || item.Frames.Count == 0)
                return item;

            // Bound the hot-plug cache in a long-running helper; encoding is cheap to rebuild.
            if (EncodedDeviceNames.Count > 64)
                EncodedDeviceNames.Clear();

            bool changed = false;
            AnnotatedFrames.Clear();
            for (int i = 0; i < item.Frames.Count; i++)
            {
                RawHidTouch.RawFrame frame = item.Frames[i];
                if (frame.DeviceHandle == IntPtr.Zero
                    || !RawHidTouch.TryGetUsage(frame.DeviceHandle, out ushort usagePage, out ushort usage))
                {
                    AnnotatedFrames.Add(frame);
                    continue;
                }

                if (!EncodedDeviceNames.TryGetValue(frame.DeviceHandle, out var cached)
                    || !string.Equals(cached.Source, frame.DeviceName, StringComparison.Ordinal)
                    || cached.Page != usagePage || cached.Usage != usage)
                {
                    cached = (frame.DeviceName, usagePage, usage,
                        RawInputDeviceUsage.Encode(frame.DeviceName, usagePage, usage));
                    EncodedDeviceNames[frame.DeviceHandle] = cached;
                }

                AnnotatedFrames.Add(frame with { DeviceName = cached.Encoded });
                changed = true;
            }

            return changed ? new InputItem(AnnotatedFrames, item.Ticks) : item;
        }

        private static IntPtr ReadWindowHandle(string[] args, string prefix)
        {
            string text = ReadArg(args, prefix);
            if (string.IsNullOrWhiteSpace(text))
                return IntPtr.Zero;

            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(2);
            if (!ulong.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out ulong value))
                return IntPtr.Zero;
            return new IntPtr(unchecked((long)value));
        }

        private static bool IsElevated()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity)
                    .IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private static void AppendLog(string message)
        {
            if (string.IsNullOrWhiteSpace(_logPath))
                return;

            try
            {
                lock (LogGate)
                {
                    File.AppendAllText(
                        _logPath,
                        $"{DateTime.Now:O} [T{Thread.CurrentThread.ManagedThreadId}] {message}{Environment.NewLine}",
                        Encoding.UTF8);
                }
            }
            catch
            {
            }
        }
    }
}
