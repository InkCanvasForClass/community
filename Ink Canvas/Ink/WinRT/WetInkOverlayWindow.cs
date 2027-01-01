using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Vortice.DirectComposition;

namespace Ink_Canvas.Ink.WinRT
{
    /// <summary>
    /// Transparent overlay HWND that hosts the WinRT InkPresenter's DirectComposition
    /// visual, positioned exactly over the main window. Unlike the retired custom
    /// renderer overlay, this window MUST receive pointer input so the InkPresenter's
    /// ink-enabled area gets the pen/touch/mouse. Hit-testing is dynamic: WM_NCHITTEST
    /// returns HTCLIENT over the canvas area and HTTRANSPARENT over UI chrome / foreign
    /// windows, so the app UI stays clickable.
    ///
    /// Visibility is managed with DWM cloaking instead of parking the window off-screen:
    /// the window is created once at its final bounds, born cloaked, and the DComp
    /// surface keeps rendering while cloaked — the first uncloak reveals already
    /// composited transparent content, so entering pen mode never flashes. Cloaked
    /// windows are also skipped by hit-testing, which keeps the idle overlay inert
    /// without moving it.
    /// </summary>
    internal sealed class WetInkOverlayWindow : IDisposable
    {
        internal const string WindowClassName = "InkCanvasForClass.WinRTInkOverlay.v1";

        private const int WmNcHitTest = 0x0084;
        private const int WmNcCreate = 0x0081;
        private const int WmNcDestroy = 0x0082;
        private const int WmMouseActivate = 0x0021;
        private const int MaNoActivate = 3;
        private const int WmDestroy = 0x0002;
        private const int HtClient = 1;
        private const int HtTransparent = -1;
        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsVisible = 0x10000000;
        private const int WsExNoActivate = 0x08000000;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoRedirectionBitmap = 0x00200000;
        private const int ErrorClassAlreadyExists = 1410;
        private const int DwmwaTransitionsForcedDisabled = 3;
        private const int DwmwaCloak = 13;

        private static readonly object ClassSync = new object();
        private static bool _classRegistered;
        private static WndProcDelegate _classWndProc;

        private readonly IntPtr _ownerHwnd;
        private readonly IntPtr _hostedNativeHwnd;
        private readonly IDCompositionDevice _sharedCompositionDevice;
        private readonly IDCompositionVisual _sharedParentVisual;
        private readonly bool _hostedInNativeWindow;
        private readonly Func<int, int, bool> _hitTestCallback;
        private IntPtr _overlayHwnd;
        private GCHandle _gcHandle;
        private bool _cloaked = true;
        private bool _hostedVisible;
        private bool _skipHitTest;
        private int _boundsX;
        private int _boundsY;
        private int _boundsWidth = 1;
        private int _boundsHeight = 1;
        private bool _boundsApplied;
        private int _lastAppliedX;
        private int _lastAppliedY;
        private int _lastAppliedW = 1;
        private int _lastAppliedH = 1;
        private bool _disposed;

        private IDCompositionDevice _compositionDevice;
        private IDCompositionDevice3 _compositionDevice3;
        private IDCompositionTarget _compositionTarget;
        private IDCompositionVisual _rootContainerVisual;
        private IDCompositionVisual _compositionVisual;
        private IDCompositionEffectGroup _opacityEffectGroup;
        private float _visualOpacity = 1.0f;
        private bool _opacityApplied;
        private bool _atomicHandoffPrepared;
        private bool _atomicHandoffHidden;

        /// <summary>
        /// UI-thread dispatcher captured at EnsureCreated time. Ink-thread callbacks use this
        /// to marshal dry-commit work back onto the UI thread (WPF is not thread-affine here).
        /// </summary>
        internal System.Windows.Threading.Dispatcher UiDispatcher { get; private set; }

        public WetInkOverlayWindow(IntPtr ownerHwnd, Func<int, int, bool> hitTestCallback)
        {
            if (ownerHwnd == IntPtr.Zero)
                throw new ArgumentOutOfRangeException(nameof(ownerHwnd));
            _ownerHwnd = ownerHwnd;
            _hitTestCallback = hitTestCallback ?? throw new ArgumentNullException(nameof(hitTestCallback));
        }

        internal WetInkOverlayWindow(
            IntPtr ownerHwnd,
            IntPtr nativeHostHwnd,
            Func<int, int, bool> hitTestCallback,
            IDCompositionDevice sharedCompositionDevice,
            IDCompositionVisual sharedParentVisual)
            : this(ownerHwnd, hitTestCallback)
        {
            if (nativeHostHwnd == IntPtr.Zero)
                throw new ArgumentOutOfRangeException(nameof(nativeHostHwnd));
            _hostedInNativeWindow = true;
            _hostedNativeHwnd = nativeHostHwnd;
            _sharedCompositionDevice = sharedCompositionDevice
                ?? throw new ArgumentNullException(nameof(sharedCompositionDevice));
            _sharedParentVisual = sharedParentVisual
                ?? throw new ArgumentNullException(nameof(sharedParentVisual));
        }

        public IntPtr OverlayHandle =>
            _hostedInNativeWindow ? _hostedNativeHwnd : _overlayHwnd;

        internal bool IsHostedInNativeWindow => _hostedInNativeWindow;

        public IDCompositionVisual RootVisual => _compositionVisual;

        public IDCompositionDevice CompositionDevice => _compositionDevice;

        public IDCompositionDevice3 CompositionDevice3 => _compositionDevice3;

        public float VisualOpacity => _visualOpacity;

        /// <summary>
        /// Sets the DirectComposition layer opacity applied to the wet-ink container visual.
        /// WinRT InkPresenter ignores InkDrawingAttributes.Color.A (and DrawAsHighlighter uses
        /// D2D darken/multiply blending that breaks over transparent WS_EX_NOREDIRECTIONBITMAP
        /// overlays), so translucent tools such as highlighters render opaque inside the presenter
        /// and composite through this DComp effect group to match D3D11 dry ink cleanly.
        /// </summary>
        public void SetVisualOpacity(float opacity)
        {
            var clamped = float.IsFinite(opacity) ? Math.Clamp(opacity, 0f, 1f) : 1f;
            if (_opacityApplied && !_atomicHandoffHidden
                && Math.Abs(clamped - _visualOpacity) < 0.002f)
                return;

            _visualOpacity = clamped;
            if (_compositionDevice == null || _rootContainerVisual == null)
                return;

            _atomicHandoffHidden = false;
            _atomicHandoffPrepared = false;
            ApplyVisualOpacityCore(_hostedInNativeWindow && !_hostedVisible ? 0f : clamped);
            _compositionDevice.Commit().CheckError();
        }

        internal void PrepareAtomicHandoffHideWithoutCommit()
        {
            if (!_hostedInNativeWindow || _compositionDevice == null || _rootContainerVisual == null)
                throw new InvalidOperationException("Atomic wet-ink handoff requires a hosted DComp overlay.");

            _atomicHandoffPrepared = true;
            ApplyVisualOpacityCore(0f);
        }

        internal void RollbackAtomicHandoffHide()
        {
            if (!_atomicHandoffPrepared)
                return;
            _atomicHandoffPrepared = false;
            ApplyVisualOpacityCore(_hostedVisible ? _visualOpacity : 0f);
            _compositionDevice?.Commit().CheckError();
        }

        internal void MarkAtomicHandoffHiddenCommitted()
        {
            _atomicHandoffPrepared = false;
            _atomicHandoffHidden = true;
            _opacityApplied = true;
        }

        internal void RestoreWetOverlayAfterHandoff(float opacity)
        {
            if (_disposed)
                return;
            var clamped = float.IsFinite(opacity) ? Math.Clamp(opacity, 0f, 1f) : 1f;
            _visualOpacity = clamped;
            _atomicHandoffPrepared = false;
            _atomicHandoffHidden = false;
            if (_compositionDevice == null || _rootContainerVisual == null)
                return;

            ApplyVisualOpacityCore(_hostedInNativeWindow && !_hostedVisible ? 0f : clamped);
            _compositionDevice.Commit().CheckError();
        }

        private void ApplyVisualOpacityCore(float clampedOpacity)
        {
            if (clampedOpacity >= 0.999f)
            {
                _rootContainerVisual.SetEffect(null).CheckError();
            }
            else
            {
                if (_opacityEffectGroup == null)
                    _compositionDevice.CreateEffectGroup(out _opacityEffectGroup).CheckError();
                _opacityEffectGroup.SetOpacity(clampedOpacity).CheckError();
                _rootContainerVisual.SetEffect(_opacityEffectGroup).CheckError();
            }
            _opacityApplied = true;
        }

        internal void InvokeOnUiThread(Action action)
        {
            if (action == null || UiDispatcher == null)
                return;
            UiDispatcher.BeginInvoke(action);
        }

        /// <summary>
        /// Resolve the mouse-message target on the overlay's owning thread. A hit test from
        /// the ink thread can see the overlay HWND even when it would return HTTRANSPARENT.
        /// </summary>
        internal IntPtr FindUnderlyingWindow(int screenX, int screenY)
        {
            if (_hostedInNativeWindow)
                return _ownerHwnd;
            var dispatcher = UiDispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                return IntPtr.Zero;

            return dispatcher.Invoke(() =>
            {
                if (_overlayHwnd == IntPtr.Zero)
                    return IntPtr.Zero;

                var previous = _skipHitTest;
                _skipHitTest = true;
                try { return WindowFromPoint(new NativePoint { X = screenX, Y = screenY }); }
                finally { _skipHitTest = previous; }
            }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromMilliseconds(300));
        }

        /// <summary>
        /// Creates the HWND and the DirectComposition tree rooted at it. Must run on the
        /// UI thread (same thread that creates windows for this app). The window is born
        /// cloaked at the bounds set via <see cref="SetBounds"/> before this call.
        /// </summary>
        public void EnsureCreated()
        {
            if (_hostedInNativeWindow)
            {
                EnsureHostedVisualCreated();
                return;
            }
            if (_overlayHwnd != IntPtr.Zero)
                return;
            UiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            EnsureWindowClassRegistered();

            var gcHandle = GCHandle.Alloc(this);
            _gcHandle = gcHandle;
            _overlayHwnd = CreateWindowEx(
                WsExNoActivate | WsExToolWindow | WsExNoRedirectionBitmap,
                WindowClassName,
                "ICC WinRT Ink Overlay",
                WsPopup | WsVisible,
                _boundsX,
                _boundsY,
                Math.Max(1, _boundsWidth),
                Math.Max(1, _boundsHeight),
                _ownerHwnd,
                IntPtr.Zero,
                GetModuleHandle(null),
                GCHandle.ToIntPtr(gcHandle));

            if (_overlayHwnd == IntPtr.Zero)
            {
                _gcHandle.Free();
                _gcHandle = default;
                throw new System.ComponentModel.Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "CreateWindowEx failed for WinRT ink overlay.");
            }
            WindowTopmostManager.ExcludeWindow(_overlayHwnd);

            // Born cloaked with DWM transitions disabled: both attribute calls happen before
            // returning to the message loop, so no un-cloaked frame can ever be composited.
            // The surface keeps rendering while cloaked — entering pen mode only uncloaks
            // already-composited transparent content instead of moving a window across the
            // screen (the source of the entry flash).
            var disableTransitions = 1; // TRUE
            DwmSetWindowAttribute(
                _overlayHwnd,
                DwmwaTransitionsForcedDisabled,
                ref disableTransitions,
                sizeof(int));
            SetCloaked(true);

            CreateCompositionTree();

            // Bottom of the owned-window stack once, at creation: popup palettes stay above
            // the overlay so WindowFromPoint resolves them for the chrome input forwarder.
            SetWindowPos(
                _overlayHwnd,
                new IntPtr(1) /* HWND_BOTTOM */,
                0,
                0,
                0,
                0,
                0x0001 /* SWP_NOSIZE */ | 0x0002 /* SWP_NOMOVE */ | 0x0010 /* SWP_NOACTIVATE */);

            ApplyBounds(force: true);
        }

        public void SetBounds(int x, int y, int width, int height)
        {
            _boundsX = x;
            _boundsY = y;
            _boundsWidth = Math.Max(1, width);
            _boundsHeight = Math.Max(1, height);
            if (_hostedInNativeWindow)
                return;
            if (_overlayHwnd != IntPtr.Zero)
                ApplyBounds(force: false);
        }

        /// <summary>
        /// Reveals (uncloaks) or hides (cloaks) the overlay. Cloaking keeps the DComp
        /// surface rendering, avoids any window move, and makes the window invisible to
        /// hit-testing so the idle overlay cannot intercept input.
        /// </summary>
        public void SetOnScreen(bool visible)
        {
            if (_hostedInNativeWindow)
            {
                _hostedVisible = visible;
                if (_atomicHandoffHidden || _rootContainerVisual == null || _compositionDevice == null)
                    return;
                try
                {
                    ApplyVisualOpacityCore(visible ? _visualOpacity : 0f);
                    _compositionDevice.Commit().CheckError();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"[WinRTInk] 切换原生宿主湿墨可见性失败: {ex.Message}",
                        LogHelper.LogType.Info);
                }
                return;
            }
            if (_overlayHwnd == IntPtr.Zero)
                return;
            if (visible)
            {
                if (_cloaked)
                    SetCloaked(false);
                ApplyBounds(force: false);
            }
            else if (!_cloaked)
            {
                SetCloaked(true);
            }
        }

        private void SetCloaked(bool cloaked)
        {
            if (_overlayHwnd == IntPtr.Zero)
            {
                _cloaked = cloaked;
                return;
            }
            var value = cloaked ? 1 : 0;
            DwmSetWindowAttribute(_overlayHwnd, DwmwaCloak, ref value, sizeof(int));
            _cloaked = cloaked;
        }

        private void ApplyBounds(bool force)
        {
            if (_hostedInNativeWindow)
                return;
            if (_overlayHwnd == IntPtr.Zero)
                return;

            var w = Math.Max(1, _boundsWidth);
            var h = Math.Max(1, _boundsHeight);
            if (!force && _boundsApplied
                && _lastAppliedX == _boundsX && _lastAppliedY == _boundsY
                && _lastAppliedW == w && _lastAppliedH == h)
                return;

            SetWindowPos(
                _overlayHwnd,
                IntPtr.Zero,
                _boundsX,
                _boundsY,
                w,
                h,
                0x0010 /* SWP_NOACTIVATE */ | 0x0004 /* SWP_NOZORDER */ | 0x0040 /* SWP_SHOWWINDOW */);
            _lastAppliedX = _boundsX;
            _lastAppliedY = _boundsY;
            _lastAppliedW = w;
            _lastAppliedH = h;
            _boundsApplied = true;
        }

        private void CreateCompositionTree()
        {
            // Custom drying requires the DComp 3 device to be supplied to
            // IInkPresenterDesktop.SetRootVisual and committed by IInkCommitRequestHandler.
            _compositionDevice = DComp.DCompositionCreateDevice3<IDCompositionDevice>(null);
            _compositionDevice3 = _compositionDevice.QueryInterface<IDCompositionDevice3>();
            _compositionDevice.CreateTargetForHwnd(_overlayHwnd, true, out _compositionTarget)
                .CheckError();
            _compositionDevice.CreateVisual(out _rootContainerVisual).CheckError();
            _compositionDevice.CreateVisual(out _compositionVisual).CheckError();
            _rootContainerVisual.AddVisual(_compositionVisual, false, null).CheckError();
            if (_visualOpacity < 0.999f)
                ApplyVisualOpacityCore(_visualOpacity);
            else
                _opacityApplied = true;
            _compositionTarget.SetRoot(_rootContainerVisual).CheckError();
            _compositionDevice.Commit().CheckError();
        }

        private void EnsureHostedVisualCreated()
        {
            if (_rootContainerVisual != null)
                return;
            UiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            _compositionDevice = _sharedCompositionDevice;
            _compositionDevice3 = _sharedCompositionDevice.QueryInterface<IDCompositionDevice3>();
            _compositionDevice.CreateVisual(out _rootContainerVisual).CheckError();
            _compositionDevice.CreateVisual(out _compositionVisual).CheckError();
            _rootContainerVisual.AddVisual(_compositionVisual, false, null).CheckError();
            _sharedParentVisual.AddVisual(_rootContainerVisual, true, null).CheckError();
            ApplyVisualOpacityCore(0f);
            _compositionDevice.Commit().CheckError();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            var hwndForEntry = _overlayHwnd;
            if (_hostedInNativeWindow
                && _sharedParentVisual != null
                && _rootContainerVisual != null)
            {
                try
                {
                    _sharedParentVisual.RemoveVisual(_rootContainerVisual);
                    _compositionDevice?.Commit();
                }
                catch { }
            }

            if (_opacityEffectGroup != null)
            {
                try { _opacityEffectGroup.Dispose(); } catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 释放合成透明度效果组失败: {ex.Message}", LogHelper.LogType.Info);
                }
                _opacityEffectGroup = null;
            }
            if (_compositionVisual != null)
            {
                try { _compositionVisual.Dispose(); } catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 释放合成视觉对象失败: {ex.Message}", LogHelper.LogType.Info);
                }
                _compositionVisual = null;
            }
            if (_rootContainerVisual != null)
            {
                try { _rootContainerVisual.Dispose(); } catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 释放合成容器视觉对象失败: {ex.Message}", LogHelper.LogType.Info);
                }
                _rootContainerVisual = null;
            }
            if (_compositionTarget != null)
            {
                try { _compositionTarget.Dispose(); } catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 释放合成目标失败: {ex.Message}", LogHelper.LogType.Info);
                }
                _compositionTarget = null;
            }
            if (_compositionDevice3 != null)
            {
                try { _compositionDevice3.Dispose(); } catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 释放合成设备(D3D11)失败: {ex.Message}", LogHelper.LogType.Info);
                }
                _compositionDevice3 = null;
            }
            if (_compositionDevice != null)
            {
                try
                {
                    if (!_hostedInNativeWindow)
                        _compositionDevice.Dispose();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[WinRTInk] 释放合成设备失败: {ex.Message}", LogHelper.LogType.Info);
                }
                _compositionDevice = null;
            }

            if (!_hostedInNativeWindow && _overlayHwnd != IntPtr.Zero)
            {
                var hwnd = _overlayHwnd;
                _overlayHwnd = IntPtr.Zero;
                WindowTopmostManager.UnexcludeWindow(hwnd);
                DestroyWindow(hwnd);
            }

            if (_gcHandle.IsAllocated)
            {
                _gcHandle.Free();
                _gcHandle = default;
            }
            WindowsByHwnd.Remove(hwndForEntry);
        }

        private static void EnsureWindowClassRegistered()
        {
            lock (ClassSync)
            {
                if (_classRegistered)
                    return;

                _classWndProc = OverlayWndProc;
                var wndClass = new WndClassEx
                {
                    cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                    style = 0,
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_classWndProc),
                    cbClsExtra = 0,
                    cbWndExtra = 0,
                    hInstance = GetModuleHandle(null),
                    hIcon = IntPtr.Zero,
                    hCursor = IntPtr.Zero,
                    hbrBackground = IntPtr.Zero,
                    lpszMenuName = null,
                    lpszClassName = WindowClassName,
                    hIconSm = IntPtr.Zero
                };

                var atom = RegisterClassEx(ref wndClass);
                if (atom == 0)
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error != ErrorClassAlreadyExists)
                        throw new System.ComponentModel.Win32Exception(
                            error,
                            "RegisterClassEx failed for WinRT ink overlay.");
                }

                _classRegistered = true;
            }
        }

        private static IntPtr OverlayWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WmNcHitTest)
            {
                // lParam is screen coordinates packed: LOWORD = x, HIWORD = y.
                var x = (short)((uint)lParam & 0xFFFF);
                var y = (short)((uint)lParam >> 16);
                var window = GetWindowInstance(hwnd);
                if (window != null && !window._skipHitTest && window._hitTestCallback(x, y))
                    return new IntPtr(HtClient);
                return new IntPtr(HtTransparent);
            }
            if (msg == WmNcCreate)
            {
                // GWLP_USERDATA does not support a per-instance value in a static class
                // window proc. Store the managed instance on the class and look it up by
                // HWND so WM_NCHITTEST can reach the per-window hit-test callback.
                var createStruct = (CREATESTRUCT)Marshal.PtrToStructure(lParam, typeof(CREATESTRUCT));
                if (createStruct.lpCreateParams != IntPtr.Zero)
                {
                    var handle = GCHandle.FromIntPtr(createStruct.lpCreateParams);
                    WindowsByHwnd[hwnd] = handle.Target as WetInkOverlayWindow;
                }
                return new IntPtr(1);
            }
            if (msg == WmNcDestroy)
            {
                WindowsByHwnd.Remove(hwnd);
                return IntPtr.Zero;
            }
            if (msg == WmMouseActivate)
            {
                // WS_EX_NOACTIVATE already prevents activation; returning MA_NOACTIVATE
                // additionally stops the first click from being eaten by activation.
                return new IntPtr(MaNoActivate);
            }
            if (msg == WmDestroy)
                return IntPtr.Zero;
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static WetInkOverlayWindow GetWindowInstance(IntPtr hwnd)
        {
            return WindowsByHwnd.TryGetValue(hwnd, out var window) ? window : null;
        }

        private static readonly Dictionary<IntPtr, WetInkOverlayWindow> WindowsByHwnd =
            new Dictionary<IntPtr, WetInkOverlayWindow>();

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(NativePoint point);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CREATESTRUCT
        {
            public IntPtr lpCreateParams;
            public IntPtr hInstance;
            public IntPtr hMenu;
            public IntPtr hwndParent;
            public int cy;
            public int cx;
            public int y;
            public int x;
            public int style;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszClass;
            public uint dwExStyle;
        }

        private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WndClassEx
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszMenuName;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WndClassEx lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            int dwExStyle,
            string lpClassName,
            string lpWindowName,
            int dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int cx,
            int cy,
            uint uFlags);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd,
            int attribute,
            ref int value,
            int size);
    }
}
