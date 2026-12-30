using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Ink_Canvas.Helpers;
using TouchSuite.RawInput;

namespace InkCanvas.Calibration.Tests
{
    internal static partial class CanvasGestureTests
    {
        private const string RawInputHelperSwitch = "--rawinput-helper";
        private const string RawInputShmArg = "--rawinput-shm=";
        private const string RawInputWakeArg = "--rawinput-wake=";
        private const string RawInputStopArg = "--rawinput-stop=";
        private const string RawInputParentArg = "--rawinput-parent=";

        private static void RawInputHelperPolicySkipsElevatedParent()
        {
            Check(RawInputHelperClient.ShouldUseElevatedHelper(
                    configured: true, parentElevated: false, forceLocal: false),
                "Non-admin RawInput helper was disabled unexpectedly");
            Check(!RawInputHelperClient.ShouldUseElevatedHelper(
                    configured: true, parentElevated: true, forceLocal: false),
                "Elevated parent should not start a redundant RawInput helper");
            Check(!RawInputHelperClient.ShouldUseElevatedHelper(
                    configured: false, parentElevated: false, forceLocal: false),
                "Disabled RawInput helper setting was ignored");
            Check(!RawInputHelperClient.ShouldUseElevatedHelper(
                    configured: true, parentElevated: false, forceLocal: true),
                "RawInput helper force-local fallback was ignored");
        }

        private static void RawInputSharedRingRoundTripsTouchAndMouse()
        {
            string name = $"Local\\ICC.RawInput.Test.{Guid.NewGuid():N}";
            using var host = RawInputSharedRingBuffer.CreateHost(name, 8, 4096);
            using var producer = RawInputSharedRingBuffer.OpenProducer(name);

            var contacts = new List<RawHidTouch.RawContact>
            {
                new(4, true, 7, true, 123, 456, 1000, 2000,
                    22, 18, 0.625, 10, 20, 25, 30)
            };
            var frame = new RawHidTouch.RawFrame(
                1, 2, false, contacts, 98765, "VIRTUAL",
                contacts.Count, new IntPtr(0x1234), @"\\?\HID#test");
            long touchTicks = 111222333;
            Check(producer.TryPublish(new InputItem(new[] { frame }, touchTicks)),
                "Shared ring rejected a valid HID input item");

            var mouse = new RawMouseInput.Event(
                new IntPtr(0x2345), 3, 800, 600,
                true, false, false, 0x0001, 0x55, true,
                0x0003, 12, -8, false, false);
            long mouseTicks = 444555666;
            Check(producer.TryPublish(new InputItem(mouse, mouseTicks)),
                "Shared ring rejected a valid mouse input item");

            producer.MarkReady(1, 4242, true);
            Check(host.IsReady, "Shared ring ready flag was not published");
            Check(host.TouchDeviceCount == 1, "Shared ring touch-device count was not published");
            Check(host.HelperPid == 4242 && host.IsHelperElevated,
                "Shared ring helper identity was not published");

            var output = new List<InputItem>();
            Check(host.Drain(output) == 2, "Shared ring did not return both input items");
            Check(output[0].Ticks == touchTicks && !output[0].IsMouse,
                "Shared ring changed the HID item order/type");
            Check(output[1].Ticks == mouseTicks && output[1].IsMouse,
                "Shared ring changed the mouse item order/type");

            var roundTripFrame = output[0].Frames[0];
            Check(roundTripFrame.DeviceHandle == new IntPtr(0x1234)
                && roundTripFrame.Device == "VIRTUAL"
                && roundTripFrame.ScanTime == 98765
                && roundTripFrame.Contacts.Count == 1,
                "Shared ring did not preserve RawFrame metadata");
            var roundTripContact = roundTripFrame.Contacts[0];
            Check(roundTripContact.Link == 4
                && roundTripContact.HasCid
                && roundTripContact.ContactId == 7
                && roundTripContact.Down
                && roundTripContact.XLogical == 123
                && roundTripContact.YLogical == 456
                && roundTripContact.Pressure01 == 0.625,
                "Shared ring did not preserve RawContact values");

            var roundTripMouse = output[1].Mouse;
            Check(roundTripMouse.Device == new IntPtr(0x2345)
                && roundTripMouse.PointerId == 3
                && roundTripMouse.X == 800
                && roundTripMouse.Y == 600
                && roundTripMouse.Down
                && roundTripMouse.LeftDown
                && roundTripMouse.RawX == 12
                && roundTripMouse.RawY == -8,
                "Shared ring did not preserve RawMouseInput.Event values");
            Check(host.DroppedItems == 0, "Shared ring unexpectedly dropped an input item");
        }

        private static void RawInputHelperModeStartsAndStops()
        {
            if (!OperatingSystem.IsWindows())
                return;

            string exe = Path.Combine(
                AppContext.BaseDirectory, "InkCanvas.RawInputHelper.exe");
            if (!File.Exists(exe))
                throw new InvalidOperationException("RawInput helper exe is missing: " + exe);

            string suffix = $"{Environment.ProcessId}.{Guid.NewGuid():N}";
            string sharedMemoryName = $"Local\\ICC.RawInput.HelperTest.{suffix}";
            string wakeEventName = $"Local\\ICC.RawInput.HelperTest.Wake.{suffix}";
            string stopEventName = $"Local\\ICC.RawInput.HelperTest.Stop.{suffix}";

            using var host = RawInputSharedRingBuffer.CreateHost(sharedMemoryName);
            using var wake = new EventWaitHandle(
                false, EventResetMode.AutoReset, wakeEventName);
            using var stop = new EventWaitHandle(
                false, EventResetMode.AutoReset, stopEventName);

            string arguments =
                $"{RawInputHelperSwitch} "
                + $"{RawInputShmArg}\"{sharedMemoryName}\" "
                + $"{RawInputWakeArg}\"{wakeEventName}\" "
                + $"{RawInputStopArg}\"{stopEventName}\" "
                + $"{RawInputParentArg}{Environment.ProcessId}";
            using var helper = Process.Start(new ProcessStartInfo(exe)
            {
                Arguments = arguments,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            Check(helper != null, "RawInput helper process did not start");

            try
            {
                long deadline = Environment.TickCount64 + 10000;
                while (Environment.TickCount64 < deadline && !host.IsReady && !helper.HasExited)
                    Thread.Sleep(10);

                Check(host.IsReady,
                    $"RawInput helper did not become ready; exit={SafeExitCode(helper)} "
                    + host.GetLastError());
                Check(host.HelperPid == helper.Id,
                    "RawInput helper published the wrong PID");
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0))
                {
                    Check(QueryProcessDpiAwareness(helper.Id) == 2,
                        "RawInput helper did not start in PerMonitor V2 DPI awareness");
                }
            }
            finally
            {
                host.StopRequested = true;
                stop.Set();
                if (!helper.WaitForExit(3000))
                    helper.Kill();
            }

            Check(helper.HasExited && helper.ExitCode == 0,
                $"RawInput helper did not stop cleanly; exit={SafeExitCode(helper)}");
        }

        private static string SafeExitCode(Process process)
        {
            try
            {
                return process.HasExited ? $"0x{process.ExitCode:X8}" : "running";
            }
            catch
            {
                return "unknown";
            }
        }

        private static int QueryProcessDpiAwareness(int processId)
        {
            IntPtr handle = OpenProcess(0x1000, false, processId);
            if (handle == IntPtr.Zero)
                return -1;
            try
            {
                return GetProcessDpiAwareness(handle, out int awareness) == 0
                    ? awareness
                    : -2;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("shcore.dll")]
        private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);
    }
}
