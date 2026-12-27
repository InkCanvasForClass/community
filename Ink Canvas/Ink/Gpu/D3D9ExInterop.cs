using System;
using System.Runtime.InteropServices;

namespace Ink_Canvas.Ink.Gpu
{
    /// <summary>
    /// Minimal Direct3D9Ex shared-surface bridge for presenting a D3D11 BGRA8 texture
    /// inside a WPF <see cref="System.Windows.Interop.D3DImage"/> without CPU readback.
    /// Vtable slot indices verified against Windows SDK 10.0.26100.0 shared/d3d9.h:
    /// - IDirect3D9::GetAdapterCount = 4
    /// - IDirect3D9Ex::CreateDeviceEx = 20
    /// - IDirect3D9Ex::GetAdapterLUID = 21
    /// - IDirect3DDevice9Ex::CheckDeviceState = 128
    /// - IDirect3DDevice9Ex::CreateTexture = 23
    /// - IDirect3DTexture9::GetSurfaceLevel = 18
    /// </summary>
    internal sealed unsafe class D3D9ExSharedSurfaceBridge : IDisposable
    {
        private const uint D3D_SDK_VERSION = 32;
        private const uint D3DADAPTER_DEFAULT = 0;
        private const uint D3DDEVTYPE_HAL = 1;
        private const uint D3DCREATE_HARDWARE_VERTEXPROCESSING = 0x00000040;
        private const uint D3DCREATE_MULTITHREADED = 0x00000004;
        private const uint D3DCREATE_FPU_PRESERVE = 0x00000002;
        private const uint D3DSWAPEFFECT_DISCARD = 1;
        private const uint D3DFMT_A8R8G8B8 = 21;
        private const uint D3DFMT_UNKNOWN = 0;
        private const uint D3DUSAGE_RENDERTARGET = 0x00000001;
        private const uint D3DPOOL_DEFAULT = 0;

        private const int SlotRelease = 2;
        private const int SlotGetAdapterCount = 4;
        private const int SlotCheckDeviceState = 128;
        private const int SlotCreateDeviceEx = 20;
        private const int SlotGetAdapterLUID = 21;
        private const int SlotCreateTexture = 23;
        private const int SlotGetSurfaceLevel = 18;
        private const int S_OK = 0;
        private const int S_PRESENT_OCCLUDED = 0x08760878;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;

            public long AsInt64 => ((long)HighPart << 32) | LowPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DPRESENT_PARAMETERS
        {
            public uint BackBufferWidth;
            public uint BackBufferHeight;
            public uint BackBufferFormat;
            public uint BackBufferCount;
            public uint MultiSampleType;
            public uint MultiSampleQuality;
            public uint SwapEffect;
            public IntPtr hDeviceWindow;
            public int Windowed;
            public int EnableAutoDepthStencil;
            public uint AutoDepthStencilFormat;
            public uint Flags;
            public uint FullScreen_RefreshRateInHz;
            public uint PresentationInterval;
        }

        [DllImport("d3d9.dll", ExactSpelling = true)]
        private static extern int Direct3DCreate9Ex(uint sdkVersion, out IntPtr ppD3D);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetDesktopWindow();

        private IntPtr _d3d9;
        private IntPtr _device;
        private IntPtr _sharedTexture;
        private IntPtr _sharedSurface;
        private bool _disposed;

        public IntPtr SurfacePointer => _sharedSurface;
        public bool IsAvailable => !_disposed && _device != IntPtr.Zero;

        /// <summary>
        /// D3D9Ex 设备丢失（显示模式切换、驱动重置等）后共享表面会失效，
        /// 此时 WPF 侧的 D3DImage 会直接空掉，所以每次呈现前都要确认设备仍然可用。
        /// </summary>
        public bool IsDeviceOperational()
        {
            if (_disposed || _device == IntPtr.Zero) return false;
            try
            {
                IntPtr* vtbl = *(IntPtr**)_device;
                var checkDeviceState = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[SlotCheckDeviceState];
                int hr = checkDeviceState(_device, IntPtr.Zero);
                return hr == S_OK || hr == S_PRESENT_OCCLUDED;
            }
            catch
            {
                return false;
            }
        }

        public static D3D9ExSharedSurfaceBridge TryCreate(long? preferredAdapterLuid = null)
        {
            var bridge = new D3D9ExSharedSurfaceBridge();
            try
            {
                if (!bridge.Initialize(preferredAdapterLuid))
                {
                    bridge.Dispose();
                    return null;
                }
                return bridge;
            }
            catch
            {
                bridge.Dispose();
                return null;
            }
        }

        private uint ResolveAdapterOrdinal(IntPtr* vtbl, long? preferredAdapterLuid)
        {
            if (!preferredAdapterLuid.HasValue)
                return D3DADAPTER_DEFAULT;
            try
            {
                var getAdapterCount = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[SlotGetAdapterCount];
                var getAdapterLuid = (delegate* unmanaged[Stdcall]<IntPtr, uint, LUID*, int>)vtbl[SlotGetAdapterLUID];
                uint count = getAdapterCount(_d3d9);
                long targetLuid = preferredAdapterLuid.Value;
                for (uint i = 0; i < count; i++)
                {
                    LUID luid;
                    if (getAdapterLuid(_d3d9, i, &luid) >= 0 && luid.AsInt64 == targetLuid)
                        return i;
                }
            }
            catch
            {
                // Fall back to default adapter if LUID enumeration fails on older drivers.
            }
            return D3DADAPTER_DEFAULT;
        }

        private bool Initialize(long? preferredAdapterLuid)
        {
            int hr = Direct3DCreate9Ex(D3D_SDK_VERSION, out _d3d9);
            if (hr < 0 || _d3d9 == IntPtr.Zero) return false;

            IntPtr hwnd = GetDesktopWindow();
            var pp = new D3DPRESENT_PARAMETERS
            {
                BackBufferWidth = 1,
                BackBufferHeight = 1,
                BackBufferFormat = D3DFMT_UNKNOWN,
                BackBufferCount = 1,
                SwapEffect = D3DSWAPEFFECT_DISCARD,
                hDeviceWindow = hwnd,
                Windowed = 1
            };

            uint behavior = D3DCREATE_HARDWARE_VERTEXPROCESSING | D3DCREATE_MULTITHREADED | D3DCREATE_FPU_PRESERVE;
            IntPtr* vtbl = *(IntPtr**)_d3d9;
            uint adapter = ResolveAdapterOrdinal(vtbl, preferredAdapterLuid);
            var createDeviceEx = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr, uint, D3DPRESENT_PARAMETERS*, IntPtr, IntPtr*, int>)vtbl[SlotCreateDeviceEx];
            IntPtr dev = IntPtr.Zero;
            hr = createDeviceEx(_d3d9, adapter, D3DDEVTYPE_HAL, hwnd, behavior, &pp, IntPtr.Zero, &dev);
            if ((hr < 0 || dev == IntPtr.Zero) && adapter != D3DADAPTER_DEFAULT)
            {
                hr = createDeviceEx(_d3d9, D3DADAPTER_DEFAULT, D3DDEVTYPE_HAL, hwnd, behavior, &pp, IntPtr.Zero, &dev);
            }
            if (hr < 0 || dev == IntPtr.Zero) return false;
            _device = dev;
            return true;
        }

        public bool OpenSharedTexture(int width, int height, IntPtr sharedHandle, out IntPtr surfacePtr)
        {
            surfacePtr = IntPtr.Zero;
            if (_disposed || _device == IntPtr.Zero || sharedHandle == IntPtr.Zero || width <= 0 || height <= 0)
                return false;

            ReleaseSharedSurface();
            try
            {
                IntPtr* devVtbl = *(IntPtr**)_device;
                var createTexture = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, uint, uint, IntPtr*, IntPtr*, int>)devVtbl[SlotCreateTexture];
                IntPtr tex = IntPtr.Zero;
                IntPtr handle = sharedHandle;
                int hr = createTexture(_device, (uint)width, (uint)height, 1, D3DUSAGE_RENDERTARGET, D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT, &tex, &handle);
                if (hr < 0 || tex == IntPtr.Zero) return false;
                _sharedTexture = tex;

                IntPtr* texVtbl = *(IntPtr**)_sharedTexture;
                var getSurfaceLevel = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)texVtbl[SlotGetSurfaceLevel];
                IntPtr surf = IntPtr.Zero;
                hr = getSurfaceLevel(_sharedTexture, 0, &surf);
                if (hr < 0 || surf == IntPtr.Zero)
                {
                    ReleaseSharedSurface();
                    return false;
                }
                _sharedSurface = surf;
                surfacePtr = surf;
                return true;
            }
            catch
            {
                ReleaseSharedSurface();
                return false;
            }
        }

        public void ReleaseSharedSurface()
        {
            ReleaseCom(ref _sharedSurface);
            ReleaseCom(ref _sharedTexture);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseSharedSurface();
            ReleaseCom(ref _device);
            ReleaseCom(ref _d3d9);
        }

        private static void ReleaseCom(ref IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return;
            IntPtr local = ptr;
            ptr = IntPtr.Zero;
            IntPtr* vtbl = *(IntPtr**)local;
            var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[SlotRelease];
            release(local);
        }
    }
}
