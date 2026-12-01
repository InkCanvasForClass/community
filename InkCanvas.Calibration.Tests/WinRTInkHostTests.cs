using Ink_Canvas.Ink.WinRT;
using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace InkCanvas.Calibration.Tests
{
    internal static class WinRTInkHostTests
    {
        public static void StartSystemPresenter()
        {
            // Opt-in smoke test: exercise the real Windows presenter without showing the app
            // or taking live pointer input. Dispose the ink thread before its overlay HWND.
            using var owner = new HwndSource(new HwndSourceParameters("WinRT ink test owner")
            {
                Width = 64,
                Height = 64
            });
            using var overlay = new WetInkOverlayWindow(owner.Handle, (_, _) => false);
            overlay.SetBounds(0, 0, 64, 64);
            var gate = new WinRTInkInputGate(
                classifyPointer: _ => PointerGateResult.BlockSilently,
                onChromePointerDown: null, onChromePointerMove: null, onChromePointerRelease: null,
                onTouchPointerPress: null, onTouchPointerMove: null, onTouchPointerRelease: null,
                onInkPointerPress: null, onInkPointerMove: null, onInkPointerRelease: null,
                onTwoFingerGestureStarted: null, onTwoFingerGestureDelta: null, onTwoFingerGestureCompleted: null,
                onStrokeEnded: _ => { }, onStrokeCanceled: () => { });
            using var host = new WinRTInkHost(overlay, gate);
            var style = new WinRTStrokeStyleSnapshot(Colors.Black, 2, 2, isHighlighter: false,
                ignorePressure: false, tipRectangle: false, useVelocityBrushTip: false, isLaser: false);

            host.Start(owner.Handle, new WinRTInkConfig(64, 64, style, 1, 1, new Point()));

            if (host.Presenter == null)
                throw new InvalidOperationException("The system WinRT InkPresenter did not start.");
        }
    }
}
