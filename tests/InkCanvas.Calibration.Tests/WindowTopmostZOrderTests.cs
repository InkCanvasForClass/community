using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;

namespace InkCanvas.Calibration.Tests
{
    internal static class WindowTopmostZOrderTests
    {
        private const uint GwHwndPrev = 3;
        private const int GwlExStyle = -20;
        private const long WsExTopmost = 0x00000008L;

        public static void RunAll()
        {
            bool previousAlwaysOnTop = SettingsManager.Settings.Advanced.IsAlwaysOnTop;
            Window main = null;
            Window companion = null;
            Window underlay = null;
            Window lateManaged = null;
            Popup popup = null;
            Action synchronizer = null;
            IntPtr companionHandle = IntPtr.Zero;
            IntPtr underlayHandle = IntPtr.Zero;
            IntPtr popupHandle = IntPtr.Zero;
            try
            {
                SettingsManager.Settings.Advanced.IsAlwaysOnTop = true;
                main = CreateTestWindow("TopmostMain");
                companion = CreateTestWindow("TopmostCompanion");
                underlay = CreateTestWindow("TopmostUnderlay");
                main.Show();
                companion.Show();
                underlay.Show();
                PumpDispatcher();

                IntPtr mainHandle = new WindowInteropHelper(main).Handle;
                companionHandle = new WindowInteropHelper(companion).Handle;
                underlayHandle = new WindowInteropHelper(underlay).Handle;
                Check(mainHandle != IntPtr.Zero && companionHandle != IntPtr.Zero
                    && underlayHandle != IntPtr.Zero,
                    "Topmost Z-order test windows must have valid HWNDs");

                WindowTopmostManager.Initialize(main, skipScan: true);
                WindowTopmostManager.ExcludeWindow(companion);
                WindowTopmostManager.RegisterMainWindowUnderlay(underlayHandle);

                lateManaged = CreateTestWindow("TopmostLateManaged");
                lateManaged.Show();
                PumpDispatcher();

                int synchronizeCount = 0;
                synchronizer = () =>
                {
                    synchronizeCount++;
                    companion.Topmost = main.Topmost;
                    if (main.Topmost)
                        NativeWindowHelper.SetTopmost(companionHandle);
                    else
                        NativeWindowHelper.SetNotTopmost(companionHandle);
                };
                WindowTopmostManager.RegisterCompanionZOrderSynchronizer(synchronizer);
                WindowTopmostManager.ApplyMainWindowTopmost(main, true);

                Check(synchronizeCount > 0,
                    "Companion synchronizer must run inside the manager's apply transaction");
                Check(IsWindowAbove(companionHandle, mainHandle),
                    "Excluded companion window must stay above the main window");
                Check(IsWindowAbove(mainHandle, underlayHandle),
                    "Native underlay must stay below the main window");
                Check(lateManaged.Topmost,
                    "Windows opened after manager initialization must be auto-registered");

                int beforeActivation = synchronizeCount;
                WindowTopmostManager.HandleWindowActivated(main);
                Check(synchronizeCount > beforeActivation,
                    "Main-window activation must synchronously restore companion layers");
                Check(IsWindowAbove(companionHandle, mainHandle),
                    "Main activation moved the companion below the main window");
                Check(IsWindowAbove(mainHandle, underlayHandle),
                    "Main activation moved the native underlay above the main window");

                var popupContent = new Border
                {
                    Width = 80,
                    Height = 40,
                    Background = Brushes.Orange
                };
                popup = new Popup
                {
                    Child = popupContent,
                    PlacementTarget = main,
                    Placement = PlacementMode.Center,
                    StaysOpen = true,
                    AllowsTransparency = true,
                    IsOpen = true
                };
                PumpDispatcher();
                if (PresentationSource.FromVisual(popupContent) is HwndSource popupSource)
                    popupHandle = popupSource.Handle;
                Check(popupHandle != IntPtr.Zero, "WPF popup did not create an HWND");

                WindowTopmostManager.ApplyMainWindowTopmost(main, true);
                Check(IsWindowAbove(popupHandle, companionHandle),
                    "A real WPF popup must remain above excluded companion windows");
                Check(IsWindowAbove(popupHandle, mainHandle),
                    "A real WPF popup must remain above the main window");

                WindowTopmostManager.ApplyMainWindowTopmost(main, false);
                Check(!main.Topmost && !companion.Topmost && !lateManaged.Topmost,
                    "Disabling topmost must release managed and companion windows");
                Check((GetWindowLongPtr(underlayHandle, GwlExStyle).ToInt64() & WsExTopmost) == 0,
                    "Disabling topmost must clear the native underlay's WS_EX_TOPMOST");
                Check(IsWindowAbove(mainHandle, underlayHandle),
                    "Native underlay must remain below the main window after leaving topmost");
            }
            finally
            {
                try { if (popup != null) popup.IsOpen = false; } catch { }
                try { WindowTopmostManager.UnregisterCompanionZOrderSynchronizer(synchronizer); } catch { }
                try { WindowTopmostManager.UnregisterMainWindowUnderlay(underlayHandle); } catch { }
                try { WindowTopmostManager.Shutdown(); } catch { }
                try { lateManaged?.Close(); } catch { }
                try { underlay?.Close(); } catch { }
                try { companion?.Close(); } catch { }
                try { main?.Close(); } catch { }
                SettingsManager.Settings.Advanced.IsAlwaysOnTop = previousAlwaysOnTop;
            }

            Console.WriteLine("  [PASS] WindowTopmostZOrderStability");
        }

        private static Window CreateTestWindow(string title)
        {
            return new Window
            {
                Title = title,
                Width = 260,
                Height = 120,
                Left = -2400,
                Top = -1600,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                WindowStyle = WindowStyle.None,
                Content = new Border { Background = Brushes.Transparent }
            };
        }

        private static void PumpDispatcher()
        {
            Dispatcher.CurrentDispatcher.Invoke(
                new Action(() => { }),
                DispatcherPriority.ApplicationIdle);
        }

        private static bool IsWindowAbove(IntPtr upper, IntPtr lower)
        {
            if (upper == IntPtr.Zero || lower == IntPtr.Zero)
                return false;
            IntPtr current = lower;
            for (int i = 0; i < 4096; i++)
            {
                current = GetWindow(current, GwHwndPrev);
                if (current == IntPtr.Zero)
                    return false;
                if (current == upper)
                    return true;
            }
            return false;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    }
}
