using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using TouchSuite.RawInput;

namespace Ink_Canvas.Helpers
{
    internal static class RawInputHelperHost
    {
        internal const string HelperSwitch = "--rawinput-helper";
        internal const string SharedMemoryArg = "--rawinput-shm=";
        internal const string WakeEventArg = "--rawinput-wake=";
        internal const string StopEventArg = "--rawinput-stop=";
        internal const string ParentPidArg = "--rawinput-parent=";
        internal const string ParentWindowArg = "--rawinput-hwnd=";

        private static readonly object LogGate = new();
        private static string _logPath;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg,
            IntPtr wParam, IntPtr lParam);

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
            EventWaitHandle stopEvent = null;
            try
            {
                string sharedMemoryName = ReadArg(args, SharedMemoryArg);
                string wakeEventName = ReadArg(args, WakeEventArg);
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

                _logPath = Path.Combine(Path.GetTempPath(),
                    $"ICC.RawInputHelper.{parentPid}.{Environment.ProcessId}.log");
                AppendLog("helper starting");

                buffer = RawInputSharedRingBuffer.OpenProducer(sharedMemoryName);
                wakeEvent = EventWaitHandle.OpenExisting(wakeEventName);
                stopEvent = EventWaitHandle.OpenExisting(stopEventName);

                RawInputDiagnostics.Sink = AppendLog;
                RawHidTouch.RequireContactSize = false;
                RawMouseInput.UseSystemPointerPositionProvider =
                    () => buffer.UseSystemPointerPosition;

                long dropped = 0;
                int postMessageFailures = 0;
                InputThread.ItemSink = item =>
                {
                    if (buffer.TryPublish(AnnotateDeviceUsage(item)))
                    {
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
                foreach (var device in devices)
                {
                    if (device.UsagePage == 0x0D
                        && (device.Usage == 0x04 || device.Usage == 0x22 || device.Usage == 0x05))
                    {
                        touchDeviceCount++;
                    }
                    AppendLog(
                        $"device usage=0x{device.UsagePage:X2}:0x{device.Usage:X2} "
                        + $"handle=0x{device.Handle.ToInt64():X} {device.Name}");
                }

                bool elevated = IsElevated();
                buffer.MarkReady(touchDeviceCount, Environment.ProcessId, elevated);
                AppendLog(
                    $"ready touchDevices={touchDeviceCount} elevated={elevated} "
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
                stopEvent?.Dispose();
                wakeEvent?.Dispose();
                buffer?.Dispose();
            }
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

            List<RawHidTouch.RawFrame> annotated = null;
            for (int i = 0; i < item.Frames.Count; i++)
            {
                RawHidTouch.RawFrame frame = item.Frames[i];
                if (frame.DeviceHandle == IntPtr.Zero
                    || !RawHidTouch.TryGetUsage(frame.DeviceHandle, out ushort usagePage, out ushort usage))
                    continue;

                annotated ??= new List<RawHidTouch.RawFrame>(item.Frames);
                annotated[i] = frame with
                {
                    DeviceName = RawInputDeviceUsage.Encode(frame.DeviceName, usagePage, usage)
                };
            }

            return annotated == null ? item : new InputItem(annotated, item.Ticks);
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
