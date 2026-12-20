using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 软件光标用的箭头位图：直接读系统当前光标方案里的 .cur/.ani 文件（注册表
    /// <c>HKCU\Control Panel\Cursors\Arrow</c>），不是自己画 Path。
    /// 这样形状、尺寸、DPI 缩放都跟系统完全一致，用户换了指针方案也能跟着变。
    /// 移植自 TouchSuite.Ink 的同名实现，只保留裸 BGRA 缓冲，WPF 位图转换留给宿主窗口。
    /// </summary>
    internal sealed class CursorImage
    {
        private const int IDC_ARROW = 32512;
        private const uint IMAGE_CURSOR = 2;
        private const uint LR_LOADFROMFILE = 0x00000010;
        private const uint LR_DEFAULTSIZE = 0x00000040;

        [StructLayout(LayoutKind.Sequential)]
        private struct ICONINFO
        {
            public bool fIcon;
            public int xHotspot;
            public int yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP
        {
            public int bmType;
            public int bmWidth;
            public int bmHeight;
            public int bmWidthBytes;
            public ushort bmPlanes;
            public ushort bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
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

        [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadImageW(IntPtr instance, string name, uint type, int cx, int cy, uint load);
        [DllImport("user32.dll")] private static extern bool DestroyCursor(IntPtr cursor);
        [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr handle, int size, ref BITMAP bmp);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start,
            uint lines, IntPtr bits, ref BITMAPINFOHEADER header, uint usage);

        private static CursorImage _arrow = Load(IDC_ARROW);

        /// <summary>当前系统箭头光标（用户在"鼠标指针"设置里换方案后由 <see cref="Reload"/> 刷新）。</summary>
        public static CursorImage Arrow => _arrow;

        /// <summary>重新读取系统指针方案（注册表变化 / WM_SETTINGCHANGE 时调用）。</summary>
        public static void Reload() => _arrow = Load(IDC_ARROW);

        /// <summary>32 位 BGRA 像素（自上而下，行距 = PixelWidth × 4）；加载失败时为 null。</summary>
        public byte[] Pixels { get; private set; }

        /// <summary>热点（单位：位图像素，左上角为原点）。</summary>
        public int HotspotX { get; private set; }

        public int HotspotY { get; private set; }
        public int PixelWidth { get; private set; }
        public int PixelHeight { get; private set; }

        private static CursorImage Load(int id)
        {
            var result = new CursorImage();

            // 先按用户当前的指针方案加载真实的 .cur/.ani 文件；取不到再退回系统标准 IDC_ARROW。
            bool owned;
            string path = ReadArrowPath();
            IntPtr cursor = LoadFromFile(path, out owned);
            if (cursor == IntPtr.Zero)
            {
                cursor = LoadCursorW(IntPtr.Zero, new IntPtr(id));
                owned = false;
            }
            if (cursor == IntPtr.Zero || !GetIconInfo(cursor, out ICONINFO info))
            {
                if (owned && cursor != IntPtr.Zero)
                    DestroyCursor(cursor);
                return result;
            }

            try
            {
                result.HotspotX = info.xHotspot;
                result.HotspotY = info.yHotspot;
                if (ReadBitmap(info.hbmColor, info.hbmMask,
                        out byte[] pixels, out int width, out int height))
                {
                    result.Pixels = pixels;
                    result.PixelWidth = width;
                    result.PixelHeight = height;
                }
                LogHelper.WriteLogToFile(
                    $"[光标] 载入系统箭头 位图={result.PixelWidth}x{result.PixelHeight} "
                    + $"热点=({result.HotspotX},{result.HotspotY}) 来源文件={owned}",
                    LogHelper.LogType.Trace);
            }
            finally
            {
                if (info.hbmColor != IntPtr.Zero)
                    DeleteObject(info.hbmColor);
                if (info.hbmMask != IntPtr.Zero)
                    DeleteObject(info.hbmMask);
                // 从文件加载出来的 HICURSOR 归我们所有，必须销毁；共享的标准光标不能销毁。
                if (owned)
                    DestroyCursor(cursor);
            }
            return result;
        }

        private static IntPtr LoadFromFile(string path, out bool owned)
        {
            owned = false;
            if (path.Length == 0)
                return IntPtr.Zero;

            IntPtr cursor = LoadImageW(IntPtr.Zero, path, IMAGE_CURSOR, 0, 0,
                LR_LOADFROMFILE | LR_DEFAULTSIZE);
            owned = cursor != IntPtr.Zero;
            return cursor;
        }

        private static string ReadArrowPath()
        {
            try
            {
                object value = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Cursors", "Arrow", null);
                if (value is string s && s.Length > 0)
                {
                    string expanded = Environment.ExpandEnvironmentVariables(s);
                    if (File.Exists(expanded))
                        return expanded;
                }
            }
            catch
            {
                // 注册表读不到就走默认路径
            }

            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Cursors", "aero_arrow.cur");
            return File.Exists(fallback) ? fallback : "";
        }

        /// <summary>把 GDI 光标位图读成 32 位 BGRA；没有 alpha 通道的旧方案用 AND 掩码补透明度。</summary>
        private static bool ReadBitmap(IntPtr color, IntPtr mask,
            out byte[] pixels, out int width, out int height)
        {
            pixels = Array.Empty<byte>();
            width = 0;
            height = 0;
            if (color == IntPtr.Zero)
                return false;

            var bmp = new BITMAP();
            if (GetObject(color, Marshal.SizeOf<BITMAP>(), ref bmp) == 0)
                return false;
            width = bmp.bmWidth;
            height = Math.Abs(bmp.bmHeight);
            if (width <= 0 || height <= 0)
                return false;

            var header = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,   // 负数 = 自上而下（首行在缓冲区开头）
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,    // BI_RGB
            };

            int stride = width * 4;
            IntPtr bits = Marshal.AllocHGlobal(stride * height);
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            IntPtr oldObj = IntPtr.Zero;
            try
            {
                oldObj = SelectObject(dc, color);
                if (GetDIBits(dc, color, 0, (uint)height, bits, ref header, 0) == 0)
                    return false;

                var bgra = new byte[stride * height];
                Marshal.Copy(bits, bgra, 0, bgra.Length);
                if (!HasAlpha(bgra))
                    ApplyMask(bgra, width, height, mask, dc);

                pixels = bgra;
                return true;
            }
            finally
            {
                if (oldObj != IntPtr.Zero)
                    SelectObject(dc, oldObj);
                DeleteDC(dc);
                Marshal.FreeHGlobal(bits);
            }
        }

        private static bool HasAlpha(byte[] pixels)
        {
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                    return true;
            }
            return false;
        }

        private static void SetOpaque(byte[] pixels)
        {
            for (int i = 3; i < pixels.Length; i += 4)
                pixels[i] = 255;
        }

        /// <summary>AND 掩码里 1 = 透明、0 = 不透明。</summary>
        private static void ApplyMask(byte[] pixels, int width, int height, IntPtr mask, IntPtr dc)
        {
            if (mask == IntPtr.Zero)
            {
                SetOpaque(pixels);
                return;
            }

            var bmp = new BITMAP();
            if (GetObject(mask, Marshal.SizeOf<BITMAP>(), ref bmp) == 0)
            {
                SetOpaque(pixels);
                return;
            }

            int stride = ((width + 31) / 32) * 4;
            var header = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 1,
                biCompression = 0,
            };

            IntPtr bits = Marshal.AllocHGlobal(stride * height);
            IntPtr oldObj = IntPtr.Zero;
            try
            {
                oldObj = SelectObject(dc, mask);
                if (GetDIBits(dc, mask, 0, (uint)height, bits, ref header, 0) == 0)
                {
                    SetOpaque(pixels);
                    return;
                }

                byte[] rows = new byte[stride * height];
                Marshal.Copy(bits, rows, 0, rows.Length);
                for (int y = 0; y < height; y++)
                {
                    int row = y * stride;
                    for (int x = 0; x < width; x++)
                    {
                        bool transparent = (rows[row + (x >> 3)] & (0x80 >> (x & 7))) != 0;
                        pixels[(y * width + x) * 4 + 3] = transparent ? (byte)0 : (byte)255;
                    }
                }
            }
            finally
            {
                if (oldObj != IntPtr.Zero)
                    SelectObject(dc, oldObj);
                Marshal.FreeHGlobal(bits);
            }
        }
    }
}
