using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DXGI.AlphaMode;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace Ink_Canvas.Ink.Gpu
{
    internal interface IMultiMouseCursorOverlay : IDisposable
    {
        bool IsActive { get; }
        int ActiveCursorCount { get; }
        bool IsVisible { get; }
        string BackendName { get; }
        bool ContainsOverlayHandle(IntPtr hwnd);
        void SetCursorPosition(int pointerId, int screenX, int screenY);
        void Flush();
        void SetVisible(bool visible);
        void ClearCursors();
    }

    internal static class MultiMouseCursorOverlayFactory
    {
        public static IMultiMouseCursorOverlay TryCreate(CursorImage cursorImage = null)
        {
            var dcomp = D3D11MultiMouseCursorOverlay.TryCreate(cursorImage);
            if (dcomp?.IsActive == true)
                return dcomp;
            dcomp?.Dispose();

            var layered = Win32LayeredMultiMouseCursorOverlay.TryCreate(cursorImage);
            if (layered?.IsActive == true)
                return layered;
            layered?.Dispose();

            return null;
        }
    }

    /// <summary>
    /// Low-latency hardware-composited overlay for RawInput multi-mouse software cursors
    /// using D3D11 + DirectComposition (Windows 8+). Bypasses WPF layout, PointFromScreen,
    /// and WPF's software render pipeline; falls back to <see cref="Win32LayeredMultiMouseCursorOverlay"/>
    /// on Windows 7 or if D3D11/DComp is unavailable.
    /// </summary>
    internal sealed class D3D11MultiMouseCursorOverlay : IMultiMouseCursorOverlay
    {
        private const string WindowClassName = "InkCanvasForClass.D3D11MultiMouseCursorOverlay.v1";

        private const int WmNcHitTest = 0x0084;
        private const int WmMouseActivate = 0x0021;
        private const int MaNoActivate = 3;
        private const int HtTransparent = -1;

        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsVisible = 0x10000000;
        private const int WsExTopMost = 0x00000008;
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoRedirectionBitmap = 0x00200000;
        private const int WsExNoActivate = 0x08000000;

        private const int SwpNoSize = 0x0001;
        private const int SwpNoMove = 0x0002;
        private const int SwpNoActivate = 0x0010;
        private const int SwpShowWindow = 0x0040;
        private static readonly IntPtr HwndTopMost = new IntPtr(-1);

        private const int SmXVirtualScreen = 76;
        private const int SmYVirtualScreen = 77;
        private const int SmCxVirtualScreen = 78;
        private const int SmCyVirtualScreen = 79;

        private const int DwmwaTransitionsForcedDisabled = 3;
        private const int DwmwaCloak = 13;
        private const int ErrorClassAlreadyExists = 1410;

        private static readonly FeatureLevel[] SupportedFeatureLevels =
        {
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
            FeatureLevel.Level_10_0
        };

        private static readonly object ClassSync = new object();
        private static bool _classRegistered;
        private static WndProcDelegate _classWndProc;

        private sealed class CursorVisualEntry
        {
            public IDCompositionVisual Visual;
            public float LastX = float.NaN;
            public float LastY = float.NaN;
        }

        private readonly Dictionary<int, CursorVisualEntry> _cursorVisuals = new();

        private IntPtr _overlayHwnd;
        private ID3D11Device _d3dDevice;
        private ID3D11DeviceContext _d3dContext;
        private IDCompositionDevice _dcompDevice;
        private IDCompositionTarget _dcompTarget;
        private IDCompositionVisual _rootVisual;
        private IDCompositionSurface _cursorSurface;

        private bool _isHardware;
        private bool _isHealthy;
        private bool _cloaked = true;
        private bool _dirty;
        private bool _disposed;

        private int _originX;
        private int _originY;
        private int _width = 1;
        private int _height = 1;
        private int _cursorWidth;
        private int _cursorHeight;
        private int _hotspotX;
        private int _hotspotY;

        public bool IsActive =>
            !_disposed && _isHealthy && _overlayHwnd != IntPtr.Zero
            && _dcompDevice != null && _cursorSurface != null;

        public int ActiveCursorCount => _cursorVisuals.Count;
        public bool IsVisible => !_cloaked;
        public IntPtr OverlayHandle => _overlayHwnd;
        public bool IsHardware => _isHardware;
        public string BackendName => _isHardware
            ? "D3D11+DirectComposition(HW)"
            : "D3D11+DirectComposition(WARP)";
        public bool ContainsOverlayHandle(IntPtr hwnd)
            => hwnd != IntPtr.Zero && hwnd == _overlayHwnd;

        private D3D11MultiMouseCursorOverlay() { }

        public static D3D11MultiMouseCursorOverlay TryCreate(CursorImage cursorImage = null)
        {
            // DirectComposition requires Windows 8 (6.2) or newer; Windows 7 falls back to Win32 layered sprites.
            if (Environment.OSVersion.Version < new Version(6, 2))
                return null;

            var overlay = new D3D11MultiMouseCursorOverlay();
            try
            {
                if (!overlay.Initialize(cursorImage))
                {
                    overlay.Dispose();
                    return null;
                }
                return overlay;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                LogHelper.WriteLogToFile(
                    $"[Raw输入] 当前系统不支持 DirectComposition，回退 Win32 分层光标：{ex.Message}",
                    LogHelper.LogType.Info);
                overlay.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Raw输入] D3D11 多鼠标光标初始化失败，尝试回退：{ex.Message}",
                    LogHelper.LogType.Warning);
                overlay.Dispose();
                return null;
            }
        }

        private bool Initialize(CursorImage cursorImage)
        {
            EnsureWindowClassRegistered();
            ReadVirtualScreenBounds(out _originX, out _originY, out _width, out _height);

            // NEVER combine WS_EX_LAYERED with WS_EX_NOREDIRECTIONBITMAP.
            _overlayHwnd = CreateWindowEx(
                WsExTopMost | WsExTransparent | WsExNoActivate | WsExToolWindow | WsExNoRedirectionBitmap,
                WindowClassName,
                "ICC D3D11 Multi-Mouse Cursor Overlay",
                WsPopup | WsVisible,
                _originX,
                _originY,
                _width,
                _height,
                IntPtr.Zero,
                IntPtr.Zero,
                GetModuleHandle(null),
                IntPtr.Zero);

            if (_overlayHwnd == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowEx failed for cursor overlay.");
            WindowTopmostManager.ExcludeWindow(_overlayHwnd);

            int disableTransitions = 1;
            DwmSetWindowAttribute(_overlayHwnd, DwmwaTransitionsForcedDisabled, ref disableTransitions, sizeof(int));
            SetCloaked(true);

            // Try hardware D3D11 first, then WARP software fallback.
            if (!TryCreateD3DDevice(DriverType.Hardware, out _d3dDevice, out _d3dContext))
            {
                if (!TryCreateD3DDevice(DriverType.Warp, out _d3dDevice, out _d3dContext))
                    return false;
                _isHardware = false;
            }
            else
            {
                _isHardware = true;
            }

            using var dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();
            DComp.DCompositionCreateDevice(dxgiDevice, out _dcompDevice).CheckError();
            _dcompDevice.CreateTargetForHwnd(_overlayHwnd, true, out _dcompTarget).CheckError();
            _dcompDevice.CreateVisual(out _rootVisual).CheckError();
            _dcompTarget.SetRoot(_rootVisual).CheckError();
            _dcompDevice.Commit().CheckError();

            _isHealthy = true;

            if (!SetCursorBitmap(
                    cursorImage?.Pixels,
                    cursorImage?.PixelWidth ?? 0,
                    cursorImage?.PixelHeight ?? 0,
                    cursorImage?.HotspotX ?? 0,
                    cursorImage?.HotspotY ?? 0))
            {
                return false;
            }

            return true;
        }

        private static bool TryCreateD3DDevice(
            DriverType driverType,
            out ID3D11Device device,
            out ID3D11DeviceContext context)
        {
            device = null;
            context = null;
            var hr = D3D11.D3D11CreateDevice(
                null,
                driverType,
                DeviceCreationFlags.BgraSupport,
                SupportedFeatureLevels,
                out device,
                out context);
            if (hr.Failure || device == null || context == null)
            {
                context?.Dispose();
                device?.Dispose();
                device = null;
                context = null;
                return false;
            }
            return true;
        }

        internal static byte[] PremultiplyBgra(byte[] straightBgra)
        {
            if (straightBgra == null || straightBgra.Length == 0)
                return Array.Empty<byte>();

            var result = new byte[straightBgra.Length];
            for (int i = 0; i + 3 < straightBgra.Length; i += 4)
            {
                byte a = straightBgra[i + 3];
                if (a == 0)
                {
                    result[i] = 0;
                    result[i + 1] = 0;
                    result[i + 2] = 0;
                    result[i + 3] = 0;
                }
                else if (a == 255)
                {
                    result[i] = straightBgra[i];
                    result[i + 1] = straightBgra[i + 1];
                    result[i + 2] = straightBgra[i + 2];
                    result[i + 3] = 255;
                }
                else
                {
                    result[i] = (byte)((straightBgra[i] * a + 127) / 255);
                    result[i + 1] = (byte)((straightBgra[i + 1] * a + 127) / 255);
                    result[i + 2] = (byte)((straightBgra[i + 2] * a + 127) / 255);
                    result[i + 3] = a;
                }
            }
            return result;
        }

        public bool SetCursorBitmap(byte[] straightBgraPixels, int width, int height, int hotspotX, int hotspotY)
        {
            if (_disposed || !_isHealthy || _dcompDevice == null || _d3dContext == null)
                return false;

            if (straightBgraPixels == null || width <= 0 || height <= 0
                || straightBgraPixels.Length < width * height * 4)
            {
                straightBgraPixels = CreateFallbackArrowBitmap(out width, out height, out hotspotX, out hotspotY);
            }

            byte[] premultiplied = PremultiplyBgra(straightBgraPixels);

            IDCompositionSurface newSurface = null;
            try
            {
                _dcompDevice.CreateSurface(
                    (uint)width,
                    (uint)height,
                    Format.B8G8R8A8_UNorm,
                    AlphaMode.Premultiplied,
                    out newSurface).CheckError();

                newSurface.BeginDraw<ID3D11Texture2D>(null, out ID3D11Texture2D texture, out Int2 offset).CheckError();
                try
                {
                    var box = new Box(offset.X, offset.Y, 0, offset.X + width, offset.Y + height, 1);
                    _d3dContext.UpdateSubresource(premultiplied, texture, 0, (uint)(width * 4), 0, box);
                }
                finally
                {
                    texture?.Dispose();
                    newSurface.EndDraw().CheckError();
                }

                var previous = _cursorSurface;
                _cursorSurface = newSurface;
                newSurface = null;
                _cursorWidth = width;
                _cursorHeight = height;
                _hotspotX = hotspotX;
                _hotspotY = hotspotY;

                foreach (var entry in _cursorVisuals.Values)
                {
                    entry.Visual.SetContent(_cursorSurface).CheckError();
                    entry.LastX = float.NaN;
                    entry.LastY = float.NaN;
                }
                previous?.Dispose();
                _dirty = true;
                return true;
            }
            catch (Exception ex)
            {
                newSurface?.Dispose();
                LogHelper.WriteLogToFile(
                    $"[Raw输入] 上传 D3D11 光标纹理失败：{ex.Message}",
                    LogHelper.LogType.Warning);
                return false;
            }
        }

        public void SetCursorPosition(int pointerId, int screenX, int screenY)
        {
            if (!IsActive) return;

            if (!_cursorVisuals.TryGetValue(pointerId, out var entry))
            {
                _dcompDevice.CreateVisual(out var visual).CheckError();
                visual.SetContent(_cursorSurface).CheckError();
                visual.SetBitmapInterpolationMode(BitmapInterpolationMode.NearestNeighbor).CheckError();
                _rootVisual.AddVisual(visual, false, null).CheckError();
                entry = new CursorVisualEntry { Visual = visual };
                _cursorVisuals[pointerId] = entry;
            }

            float x = screenX - _originX - _hotspotX;
            float y = screenY - _originY - _hotspotY;
            if (entry.LastX == x && entry.LastY == y) return;

            entry.Visual.SetOffsetX(x).CheckError();
            entry.Visual.SetOffsetY(y).CheckError();
            entry.LastX = x;
            entry.LastY = y;
            _dirty = true;
        }

        public void Flush()
        {
            if (!_dirty || _disposed || !_isHealthy || _dcompDevice == null) return;

            try
            {
                if (!_dcompDevice.CheckDeviceState())
                {
                    _isHealthy = false;
                    return;
                }
                _dcompDevice.Commit().CheckError();
                _dirty = false;
                HudDiagnosticsRuntime.NotifyNativeWindowFrame(_overlayHwnd);
            }
            catch (Exception ex)
            {
                _isHealthy = false;
                LogHelper.WriteLogToFile(
                    $"[Raw输入] DirectComposition Commit 失败，准备回退 WPF：{ex.Message}",
                    LogHelper.LogType.Warning);
            }
        }

        public void SetVisible(bool visible)
        {
            if (_disposed || _overlayHwnd == IntPtr.Zero) return;

            if (visible)
            {
                UpdateVirtualScreenBounds();
                SetWindowPos(
                    _overlayHwnd,
                    HwndTopMost,
                    0, 0, 0, 0,
                    SwpNoActivate | SwpNoSize | SwpNoMove | SwpShowWindow);
                Flush();
                if (_cloaked) SetCloaked(false);
            }
            else if (!_cloaked)
            {
                SetCloaked(true);
            }
        }

        public void ClearCursors()
        {
            if (_disposed) return;

            try
            {
                _rootVisual?.RemoveAllVisuals();
            }
            catch { }

            foreach (var entry in _cursorVisuals.Values)
            {
                try { entry.Visual?.Dispose(); } catch { }
            }
            _cursorVisuals.Clear();
            _dirty = true;
            Flush();
            SetVisible(false);
        }

        private void UpdateVirtualScreenBounds()
        {
            ReadVirtualScreenBounds(out int x, out int y, out int w, out int h);
            if (x == _originX && y == _originY && w == _width && h == _height)
                return;

            _originX = x;
            _originY = y;
            _width = w;
            _height = h;
            SetWindowPos(
                _overlayHwnd,
                HwndTopMost,
                _originX,
                _originY,
                _width,
                _height,
                SwpNoActivate | SwpShowWindow);

            // Force re-offset relative to new virtual screen origin on next update.
            foreach (var entry in _cursorVisuals.Values)
            {
                entry.LastX = float.NaN;
                entry.LastY = float.NaN;
            }
        }

        private void SetCloaked(bool cloaked)
        {
            if (_overlayHwnd == IntPtr.Zero)
            {
                _cloaked = cloaked;
                return;
            }
            int value = cloaked ? 1 : 0;
            DwmSetWindowAttribute(_overlayHwnd, DwmwaCloak, ref value, sizeof(int));
            _cloaked = cloaked;
        }

        private static void ReadVirtualScreenBounds(out int x, out int y, out int width, out int height)
        {
            x = GetSystemMetrics(SmXVirtualScreen);
            y = GetSystemMetrics(SmYVirtualScreen);
            width = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
            height = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
        }

        internal static byte[] CreateFallbackArrowBitmap(out int width, out int height, out int hotspotX, out int hotspotY)
        {
            width = 16;
            height = 24;
            hotspotX = 0;
            hotspotY = 0;
            var pixels = new byte[width * height * 4];

            // Simple crisp arrow silhouette: left edge x=0, diagonal hypotenuse down-right,
            // filled white with 1px black border.
            for (int y = 0; y < height; y++)
            {
                int maxX = y <= 14 ? y : (y <= 18 ? 14 - (y - 14) : 0);
                if (y == 14) maxX = 11;
                if (y > 14 && y <= 18) maxX = Math.Min(11, 15 - (y - 13));
                if (y >= 19) maxX = -1;
                for (int x = 0; x <= maxX && x < width; x++)
                {
                    bool border = x == 0 || y == 0 || x == maxX || (y == 14 && x >= 5) || (y == 18 && x <= 4);
                    byte c = border ? (byte)0 : (byte)255;
                    int idx = (y * width + x) * 4;
                    pixels[idx] = c;
                    pixels[idx + 1] = c;
                    pixels[idx + 2] = c;
                    pixels[idx + 3] = 255;
                }
            }
            return pixels;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _isHealthy = false;

            try { _rootVisual?.RemoveAllVisuals(); } catch { }
            foreach (var entry in _cursorVisuals.Values)
            {
                try { entry.Visual?.Dispose(); } catch { }
            }
            _cursorVisuals.Clear();

            try { _cursorSurface?.Dispose(); } catch { }
            _cursorSurface = null;
            try { _rootVisual?.Dispose(); } catch { }
            _rootVisual = null;
            try { _dcompTarget?.Dispose(); } catch { }
            _dcompTarget = null;
            try { _dcompDevice?.Dispose(); } catch { }
            _dcompDevice = null;
            try { _d3dContext?.Dispose(); } catch { }
            _d3dContext = null;
            try { _d3dDevice?.Dispose(); } catch { }
            _d3dDevice = null;

            if (_overlayHwnd != IntPtr.Zero)
            {
                var hwnd = _overlayHwnd;
                _overlayHwnd = IntPtr.Zero;
                WindowTopmostManager.UnexcludeWindow(hwnd);
                try { DestroyWindow(hwnd); } catch { }
            }
        }

        private static void EnsureWindowClassRegistered()
        {
            lock (ClassSync)
            {
                if (_classRegistered) return;

                _classWndProc = OverlayWndProc;
                var wndClass = new WndClassEx
                {
                    cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                    style = 0,
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_classWndProc),
                    cbClsExtra = 0,
                    cbWndExtra = 0,
                    hInstance = GetModuleHandle(null),
                    lpszClassName = WindowClassName
                };

                ushort atom = RegisterClassEx(ref wndClass);
                if (atom == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ErrorClassAlreadyExists)
                        throw new Win32Exception(err, "RegisterClassEx failed for D3D11 cursor overlay.");
                }
                _classRegistered = true;
            }
        }

        private static IntPtr OverlayWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WmNcHitTest) return new IntPtr(HtTransparent);
            if (msg == WmMouseActivate) return new IntPtr(MaNoActivate);
            return DefWindowProc(hwnd, msg, wParam, lParam);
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

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, int uFlags);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    }

    /// <summary>
    /// Windows 7 / non-DirectComposition fast path for multi-mouse software cursors.
    /// Uses one small top-level <c>WS_EX_LAYERED | WS_EX_TRANSPARENT</c> sprite HWND per mouse:
    /// the premultiplied BGRA cursor DIB is uploaded once via <c>UpdateLayeredWindow</c>, and
    /// position updates batch all moved sprites with <c>BeginDeferWindowPos</c> / <c>DeferWindowPos</c> /
    /// <c>EndDeferWindowPos</c> so DWM moves them without touching WPF layout or redrawing pixels.
    /// </summary>
    internal sealed class Win32LayeredMultiMouseCursorOverlay : IMultiMouseCursorOverlay
    {
        private const string WindowClassName = "InkCanvasForClass.Win32LayeredCursorSprite.v1";

        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsExTopMost = 0x00000008;
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExLayered = 0x00080000;
        private const int WsExNoActivate = 0x08000000;

        private const int SwHide = 0;
        private const int SwShowNoActivate = 4;
        private const int SwpNoSize = 0x0001;
        private const int SwpNoZOrder = 0x0004;
        private const int SwpNoActivate = 0x0010;
        private const uint UlwAlpha = 0x00000002;
        private const byte AcSrcOver = 0x00;
        private const byte AcSrcAlpha = 0x01;
        private const int ErrorClassAlreadyExists = 1410;
        private static readonly IntPtr HwndTopMost = new IntPtr(-1);

        private static readonly object ClassSync = new object();
        private static bool _classRegistered;
        private static WndProcDelegate _classWndProc;

        private sealed class SpriteEntry
        {
            public IntPtr Hwnd;
            public int LastX = int.MinValue;
            public int LastY = int.MinValue;
            public bool PendingMove;
        }

        private readonly Dictionary<int, SpriteEntry> _sprites = new();
        private readonly HashSet<IntPtr> _handles = new();
        private readonly List<SpriteEntry> _pendingMoves = new();

        private IntPtr _memDc;
        private IntPtr _dibBitmap;
        private IntPtr _prevBitmap;
        private int _cursorWidth;
        private int _cursorHeight;
        private int _hotspotX;
        private int _hotspotY;
        private bool _visible;
        private bool _disposed;

        public bool IsActive => !_disposed && _memDc != IntPtr.Zero && _dibBitmap != IntPtr.Zero;
        public int ActiveCursorCount => _sprites.Count;
        public bool IsVisible => _visible;
        public string BackendName => "Win32LayeredSprites";

        public bool ContainsOverlayHandle(IntPtr hwnd)
            => hwnd != IntPtr.Zero && _handles.Contains(hwnd);

        private Win32LayeredMultiMouseCursorOverlay() { }

        public static Win32LayeredMultiMouseCursorOverlay TryCreate(CursorImage cursorImage = null)
        {
            var overlay = new Win32LayeredMultiMouseCursorOverlay();
            try
            {
                if (!overlay.Initialize(cursorImage))
                {
                    overlay.Dispose();
                    return null;
                }
                return overlay;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Raw输入] Win32 分层多鼠标光标初始化失败，回退 WPF：{ex.Message}",
                    LogHelper.LogType.Warning);
                overlay.Dispose();
                return null;
            }
        }

        private bool Initialize(CursorImage cursorImage)
        {
            EnsureWindowClassRegistered();

            byte[] straight = cursorImage?.Pixels;
            int width = cursorImage?.PixelWidth ?? 0;
            int height = cursorImage?.PixelHeight ?? 0;
            int hotspotX = cursorImage?.HotspotX ?? 0;
            int hotspotY = cursorImage?.HotspotY ?? 0;

            if (straight == null || width <= 0 || height <= 0 || straight.Length < width * height * 4)
                straight = D3D11MultiMouseCursorOverlay.CreateFallbackArrowBitmap(
                    out width, out height, out hotspotX, out hotspotY);

            byte[] premultiplied = D3D11MultiMouseCursorOverlay.PremultiplyBgra(straight);

            _memDc = CreateCompatibleDC(IntPtr.Zero);
            if (_memDc == IntPtr.Zero) return false;

            var bmi = new BitmapInfo
            {
                biSize = (uint)Marshal.SizeOf<BitmapInfo>(),
                biWidth = width,
                biHeight = -height, // top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            };

            _dibBitmap = CreateDIBSection(_memDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (_dibBitmap == IntPtr.Zero || bits == IntPtr.Zero) return false;

            Marshal.Copy(premultiplied, 0, bits, width * height * 4);
            _prevBitmap = SelectObject(_memDc, _dibBitmap);

            _cursorWidth = width;
            _cursorHeight = height;
            _hotspotX = hotspotX;
            _hotspotY = hotspotY;
            return true;
        }

        public void SetCursorPosition(int pointerId, int screenX, int screenY)
        {
            if (!IsActive) return;

            int x = screenX - _hotspotX;
            int y = screenY - _hotspotY;

            if (!_sprites.TryGetValue(pointerId, out var entry))
            {
                IntPtr hwnd = CreateWindowEx(
                    WsExLayered | WsExTransparent | WsExTopMost | WsExNoActivate | WsExToolWindow,
                    WindowClassName,
                    string.Empty,
                    WsPopup,
                    x, y,
                    _cursorWidth, _cursorHeight,
                    IntPtr.Zero, IntPtr.Zero,
                    GetModuleHandle(null), IntPtr.Zero);
                if (hwnd == IntPtr.Zero) return;
                WindowTopmostManager.ExcludeWindow(hwnd);

                var dstPt = new NativePoint { X = x, Y = y };
                var size = new NativeSize { Cx = _cursorWidth, Cy = _cursorHeight };
                var srcPt = new NativePoint { X = 0, Y = 0 };
                var blend = new BlendFunction
                {
                    BlendOp = AcSrcOver,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AcSrcAlpha
                };
                if (!UpdateLayeredWindow(hwnd, IntPtr.Zero, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, UlwAlpha))
                {
                    DestroyWindow(hwnd);
                    return;
                }

                entry = new SpriteEntry { Hwnd = hwnd, LastX = x, LastY = y };
                _sprites[pointerId] = entry;
                _handles.Add(hwnd);
                if (_visible) ShowWindow(hwnd, SwShowNoActivate);
                return;
            }

            if (entry.LastX == x && entry.LastY == y) return;
            entry.LastX = x;
            entry.LastY = y;
            if (!entry.PendingMove)
            {
                entry.PendingMove = true;
                _pendingMoves.Add(entry);
            }
        }

        public void Flush()
        {
            if (_disposed || _pendingMoves.Count == 0) return;

            if (_pendingMoves.Count == 1)
            {
                var entry = _pendingMoves[0];
                entry.PendingMove = false;
                _pendingMoves.Clear();
                if (entry.Hwnd != IntPtr.Zero)
                {
                    SetWindowPos(entry.Hwnd, HwndTopMost, entry.LastX, entry.LastY, 0, 0,
                        SwpNoSize | SwpNoZOrder | SwpNoActivate);
                    HudDiagnosticsRuntime.NotifyNativeWindowFrame(entry.Hwnd);
                }
                return;
            }

            IntPtr hdwp = BeginDeferWindowPos(_pendingMoves.Count);
            if (hdwp == IntPtr.Zero)
            {
                foreach (var entry in _pendingMoves)
                {
                    entry.PendingMove = false;
                    if (entry.Hwnd != IntPtr.Zero)
                    {
                        SetWindowPos(entry.Hwnd, HwndTopMost, entry.LastX, entry.LastY, 0, 0,
                            SwpNoSize | SwpNoZOrder | SwpNoActivate);
                        HudDiagnosticsRuntime.NotifyNativeWindowFrame(entry.Hwnd);
                    }
                }
                _pendingMoves.Clear();
                return;
            }

            foreach (var entry in _pendingMoves)
            {
                entry.PendingMove = false;
                if (entry.Hwnd == IntPtr.Zero) continue;
                hdwp = DeferWindowPos(hdwp, entry.Hwnd, HwndTopMost, entry.LastX, entry.LastY, 0, 0,
                    SwpNoSize | SwpNoZOrder | SwpNoActivate);
                if (hdwp == IntPtr.Zero) break;
            }
            if (hdwp != IntPtr.Zero)
            {
                EndDeferWindowPos(hdwp);
                foreach (SpriteEntry entry in _pendingMoves)
                {
                    if (entry.Hwnd != IntPtr.Zero)
                        HudDiagnosticsRuntime.NotifyNativeWindowFrame(entry.Hwnd);
                }
            }
            _pendingMoves.Clear();
        }

        public void SetVisible(bool visible)
        {
            if (_disposed || _visible == visible) return;
            _visible = visible;
            int cmd = visible ? SwShowNoActivate : SwHide;
            foreach (var entry in _sprites.Values)
            {
                if (entry.Hwnd != IntPtr.Zero)
                    ShowWindow(entry.Hwnd, cmd);
            }
        }

        public void ClearCursors()
        {
            _pendingMoves.Clear();
            foreach (var entry in _sprites.Values)
            {
                if (entry.Hwnd != IntPtr.Zero)
                {
                    WindowTopmostManager.UnexcludeWindow(entry.Hwnd);
                    try { DestroyWindow(entry.Hwnd); } catch { }
                }
            }
            _sprites.Clear();
            _handles.Clear();
            _visible = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ClearCursors();

            if (_memDc != IntPtr.Zero && _prevBitmap != IntPtr.Zero)
            {
                SelectObject(_memDc, _prevBitmap);
                _prevBitmap = IntPtr.Zero;
            }
            if (_dibBitmap != IntPtr.Zero)
            {
                DeleteObject(_dibBitmap);
                _dibBitmap = IntPtr.Zero;
            }
            if (_memDc != IntPtr.Zero)
            {
                DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
        }

        private static void EnsureWindowClassRegistered()
        {
            lock (ClassSync)
            {
                if (_classRegistered) return;
                _classWndProc = SpriteWndProc;
                var wndClass = new WndClassEx
                {
                    cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_classWndProc),
                    hInstance = GetModuleHandle(null),
                    lpszClassName = WindowClassName
                };
                ushort atom = RegisterClassEx(ref wndClass);
                if (atom == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ErrorClassAlreadyExists)
                        throw new Win32Exception(err, "RegisterClassEx failed for Win32 layered cursor sprite.");
                }
                _classRegistered = true;
            }
        }

        private static IntPtr SpriteWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == 0x0084 /* WM_NCHITTEST */) return new IntPtr(-1 /* HTTRANSPARENT */);
            if (msg == 0x0021 /* WM_MOUSEACTIVATE */) return new IntPtr(3 /* MA_NOACTIVATE */);
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize { public int Cx; public int Cy; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BlendFunction
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfo
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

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
            int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, int uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr BeginDeferWindowPos(int nNumWindows);

        [DllImport("user32.dll")]
        private static extern IntPtr DeferWindowPos(IntPtr hWinPosInfo, IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, int uFlags);

        [DllImport("user32.dll")]
        private static extern bool EndDeferWindowPos(IntPtr hWinPosInfo);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd, IntPtr hdcDst, ref NativePoint pptDst, ref NativeSize psize,
            IntPtr hdcSrc, ref NativePoint pptSrc, int crKey, ref BlendFunction pblend, uint dwFlags);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr ho);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
    }
}
