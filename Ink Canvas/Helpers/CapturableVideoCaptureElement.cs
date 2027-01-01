using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WPFMediaKit.DirectShow.Controls;
using WPFMediaKit.DirectShow.MediaPlayers;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// DirectShow capture element with a format-aware raw frame path. Native D3D11
    /// consumers can synchronously upload the DirectShow buffer from the callback
    /// thread; the double buffer is only used for the WPF fallback and photo APIs.
    /// </summary>
    public class CapturableVideoCaptureElement : VideoCaptureElement
    {
        private readonly object _rawFrameLock = new object();
        private int _videoFrameGeneration;
        private int _firstFramePending;
        private int _videoFrameReady;
        private int _rawPreviewPending;
        private int _suppressRawPreview;

        private IntPtr _rawBuffer0;
        private IntPtr _rawBuffer1;
        private IntPtr _directConvertBuffer;
        private int _rawBufferCapacity;
        private int _directConvertCapacity;
        private int _rawLatestSlot = -1;
        private int _rawWidth;
        private int _rawHeight;
        private int _rawStride;
        private int _rawBufferLength;
        private RawVideoPixelFormat _rawPixelFormat = RawVideoPixelFormat.Unknown;
        private long _rawFrameId;
        private bool _hasRawFrame;
        private bool _rawTopDown;
        private WriteableBitmap _rawPreviewBitmap;
        private byte[] _previewSnapshot;
        private byte[] _convertedPreview;

        private Func<IntPtr, int, int, int, RawVideoPixelFormat, bool, long, bool>
            _directRawFrameConsumer;

        public event EventHandler FirstFramePresented;
        public event EventHandler<RawVideoFrameEventArgs> RawVideoFrameAvailable;

        public bool IsVideoFrameReady => Volatile.Read(ref _videoFrameReady) != 0;

        internal bool SuppressWpfPreviewUpdate
        {
            get => Volatile.Read(ref _suppressRawPreview) != 0;
            set => Interlocked.Exchange(ref _suppressRawPreview, value ? 1 : 0);
        }

        internal void SetDirectRawFrameConsumer(
            Func<IntPtr, int, int, int, RawVideoPixelFormat, bool, long, bool> consumer)
        {
            Volatile.Write(ref _directRawFrameConsumer, consumer);
        }

        public void ResetVideoFrameTracking()
        {
            Interlocked.Increment(ref _videoFrameGeneration);
            Interlocked.Exchange(ref _firstFramePending, 0);
            Interlocked.Exchange(ref _videoFrameReady, 0);
            lock (_rawFrameLock)
            {
                _hasRawFrame = false;
                _rawLatestSlot = -1;
                _rawFrameId = 0;
                _rawPixelFormat = RawVideoPixelFormat.Unknown;
            }
        }

        public override void Stop()
        {
            ResetVideoFrameTracking();
            base.Stop();
        }

        protected override MediaPlayerBase OnRequestMediaPlayer()
        {
            return new VideoCapturePlayer
            {
                EnableRawFrameOutput = true,
                PreferNativeRawFormat = true
            };
        }

        protected override void InitializeMediaPlayer()
        {
            base.InitializeMediaPlayer();
            if (VideoCapturePlayer != null)
                VideoCapturePlayer.RawVideoFrameAvailable += PlayerRawVideoFrameAvailable;
        }

        protected override void OnMediaPlayerOpened()
        {
            Interlocked.Increment(ref _videoFrameGeneration);
            Interlocked.Exchange(ref _firstFramePending, 1);
            Interlocked.Exchange(ref _videoFrameReady, 0);
            base.OnMediaPlayerOpened();
        }

        protected override void OnMediaPlayerNewAllocatorFrame()
        {
            base.OnMediaPlayerNewAllocatorFrame();
            if (Interlocked.Exchange(ref _firstFramePending, 0) != 1)
                return;

            int generation = Volatile.Read(ref _videoFrameGeneration);
            Interlocked.Exchange(ref _videoFrameReady, 1);
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Volatile.Read(ref _videoFrameGeneration) != generation
                        || !IsVideoFrameReady)
                    {
                        return;
                    }
                    FirstFramePresented?.Invoke(this, EventArgs.Empty);
                }));
            }
            catch
            {
                // Window/dispatcher may already be shutting down.
            }
        }

        protected override void OnMediaPlayerClosed()
        {
            ResetVideoFrameTracking();
            ReleaseRawBuffers();
            base.OnMediaPlayerClosed();
        }

        private void PlayerRawVideoFrameAvailable(
            object sender,
            RawVideoFrameEventArgs e)
        {
            if (e == null || e.Buffer == IntPtr.Zero
                || e.Width <= 0 || e.Height <= 0 || e.Stride <= 0
                || e.PixelFormat == RawVideoPixelFormat.Unknown)
            {
                return;
            }

            Func<IntPtr, int, int, int, RawVideoPixelFormat, bool, long, bool> direct =
                Volatile.Read(ref _directRawFrameConsumer);
            bool topDown = VideoCapturePlayer?.RawFrameOutputTopDown == true;
            if (direct != null)
            {
                bool consumed = false;
                try
                {
                    IntPtr directBuffer = e.Buffer;
                    RawVideoPixelFormat directFormat = e.PixelFormat;
                    int directStride = e.Stride;
                    bool directTopDown = topDown;
                    if (e.PixelFormat == RawVideoPixelFormat.Bgr24)
                    {
                        int directRequired = checked(e.Width * 4 * e.Height);
                        lock (_rawFrameLock)
                        {
                            EnsureDirectConvertBufferLocked(directRequired);
                            ConvertBgr24ToBgrx(
                                e.Buffer,
                                _directConvertBuffer,
                                e.Width,
                                e.Height,
                                e.Stride,
                                topDown);
                        }
                        directBuffer = _directConvertBuffer;
                        directFormat = RawVideoPixelFormat.Bgrx32;
                        directStride = e.Width * 4;
                        directTopDown = true;
                    }
                    consumed = direct(
                        directBuffer,
                        e.Width,
                        e.Height,
                        directStride,
                        directFormat,
                        directTopDown,
                        e.FrameId);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(
                        "[CapturableVideoCaptureElement] direct consumer failed: " + ex.Message);
                }

                if (consumed && SuppressWpfPreviewUpdate)
                    return;
            }

            int bufferLength = e.BufferLength > 0
                ? e.BufferLength
                : checked(e.Stride * e.Height);
            int required = e.PixelFormat == RawVideoPixelFormat.Mjpeg
                ? bufferLength
                : checked(e.Stride * e.Height);
            lock (_rawFrameLock)
            {
                EnsureRawBufferCapacityLocked(required);
                int slot = _rawLatestSlot == 0 ? 1 : 0;
                IntPtr destination = slot == 0 ? _rawBuffer0 : _rawBuffer1;
                CopyRawFrame(
                    e.Buffer,
                    destination,
                    e.Width,
                    e.Height,
                    e.Stride,
                    e.PixelFormat,
                    bufferLength,
                    topDown);
                _rawLatestSlot = slot;
                _rawWidth = e.Width;
                _rawHeight = e.Height;
                _rawStride = e.Stride;
                _rawBufferLength = required;
                _rawPixelFormat = e.PixelFormat;
                _rawFrameId = e.FrameId;
                _rawTopDown = topDown;
                _hasRawFrame = true;
            }

            try { RawVideoFrameAvailable?.Invoke(this, e); }
            catch (Exception ex) { Debug.WriteLine(ex); }

            if (SuppressWpfPreviewUpdate)
                return;
            if (Interlocked.Exchange(ref _rawPreviewPending, 1) == 0)
            {
                try
                {
                    Dispatcher.BeginInvoke(
                        new Action(RenderRawPreview),
                        System.Windows.Threading.DispatcherPriority.Render);
                }
                catch
                {
                    Interlocked.Exchange(ref _rawPreviewPending, 0);
                }
            }
        }

        private void EnsureRawBufferCapacityLocked(int required)
        {
            if (_rawBuffer0 != IntPtr.Zero
                && _rawBuffer1 != IntPtr.Zero
                && _rawBufferCapacity >= required)
            {
                return;
            }

            ReleaseRawBuffersLocked();
            _rawBuffer0 = Marshal.AllocHGlobal(required);
            _rawBuffer1 = Marshal.AllocHGlobal(required);
            _rawBufferCapacity = required;
        }

        private void ReleaseRawBuffers()
        {
            lock (_rawFrameLock)
            {
                ReleaseRawBuffersLocked();
                if (_directConvertBuffer != IntPtr.Zero)
                    Marshal.FreeHGlobal(_directConvertBuffer);
                _directConvertBuffer = IntPtr.Zero;
                _directConvertCapacity = 0;
            }
        }

        private void EnsureDirectConvertBufferLocked(int required)
        {
            if (_directConvertBuffer != IntPtr.Zero
                && _directConvertCapacity >= required)
                return;
            if (_directConvertBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(_directConvertBuffer);
            _directConvertBuffer = Marshal.AllocHGlobal(required);
            _directConvertCapacity = required;
        }

        private static void ConvertBgr24ToBgrx(
            IntPtr source,
            IntPtr destination,
            int width,
            int height,
            int sourceStride,
            bool topDown)
        {
            int targetStride = width * 4;
            for (int y = 0; y < height; y++)
            {
                int sourceY = topDown ? y : height - 1 - y;
                IntPtr sourceRow = IntPtr.Add(source, sourceY * sourceStride);
                IntPtr targetRow = IntPtr.Add(destination, y * targetStride);
                for (int x = 0; x < width; x++)
                {
                    int s = x * 3;
                    int d = x * 4;
                    Marshal.WriteByte(targetRow, d, Marshal.ReadByte(sourceRow, s));
                    Marshal.WriteByte(targetRow, d + 1, Marshal.ReadByte(sourceRow, s + 1));
                    Marshal.WriteByte(targetRow, d + 2, Marshal.ReadByte(sourceRow, s + 2));
                    Marshal.WriteByte(targetRow, d + 3, 255);
                }
            }
        }

        private void ReleaseRawBuffersLocked()
        {
            if (_rawBuffer0 != IntPtr.Zero)
                Marshal.FreeHGlobal(_rawBuffer0);
            if (_rawBuffer1 != IntPtr.Zero)
                Marshal.FreeHGlobal(_rawBuffer1);
            _rawBuffer0 = IntPtr.Zero;
            _rawBuffer1 = IntPtr.Zero;
            _rawBufferCapacity = 0;
            _rawLatestSlot = -1;
            _hasRawFrame = false;
        }

        private static void CopyRawFrame(
            IntPtr source,
            IntPtr destination,
            int width,
            int height,
            int stride,
            RawVideoPixelFormat format,
            int bufferLength,
            bool topDown)
        {
            if (format == RawVideoPixelFormat.Mjpeg)
            {
                CopyMemory(destination, source, bufferLength);
                return;
            }

            int rowBytes;
            switch (format)
            {
                case RawVideoPixelFormat.Yuy2:
                    rowBytes = width * 2;
                    break;
                case RawVideoPixelFormat.Bgr24:
                    rowBytes = width * 3;
                    break;
                case RawVideoPixelFormat.Bgrx32:
                    rowBytes = width * 4;
                    break;
                case RawVideoPixelFormat.Nv12:
                    rowBytes = width;
                    break;
                default:
                    rowBytes = width * 4;
                    break;
            }

            if (format == RawVideoPixelFormat.Nv12 && topDown)
            {
                CopyMemory(destination, source, checked(stride * height * 3 / 2));
                return;
            }

            for (int y = 0; y < height; y++)
            {
                int sourceRow = topDown ? y : height - 1 - y;
                CopyMemory(
                    IntPtr.Add(destination, y * stride),
                    IntPtr.Add(source, sourceRow * stride),
                    rowBytes);
            }
            if (format == RawVideoPixelFormat.Nv12)
            {
                int chromaHeight = (height + 1) / 2;
                for (int y = 0; y < chromaHeight; y++)
                {
                    CopyMemory(
                        IntPtr.Add(destination, (height + y) * stride),
                        IntPtr.Add(source, (height + y) * stride),
                        rowBytes);
                }
            }
        }

        private void RenderRawPreview()
        {
            try
            {
                if (SuppressWpfPreviewUpdate)
                    return;
                RawVideoPixelFormat format;
                int width;
                int height;
                int stride;
                byte[] snapshot;
                lock (_rawFrameLock)
                {
                    if (!_hasRawFrame || _rawLatestSlot < 0
                        || _rawWidth <= 0 || _rawHeight <= 0)
                    {
                        return;
                    }
                    format = _rawPixelFormat;
                    width = _rawWidth;
                    height = _rawHeight;
                    stride = _rawStride;
                    IntPtr buffer = _rawLatestSlot == 0 ? _rawBuffer0 : _rawBuffer1;
                    int length = checked(stride * height);
                    if (_previewSnapshot == null || _previewSnapshot.Length < length)
                        _previewSnapshot = new byte[length];
                    Marshal.Copy(buffer, _previewSnapshot, 0, length);
                    snapshot = _previewSnapshot;
                }

                if (_rawPreviewBitmap == null
                    || _rawPreviewBitmap.PixelWidth != width
                    || _rawPreviewBitmap.PixelHeight != height)
                {
                    _rawPreviewBitmap = new WriteableBitmap(
                        width,
                        height,
                        96,
                        96,
                        PixelFormats.Bgr32,
                        null);
                }

                if (format == RawVideoPixelFormat.Bgrx32)
                {
                    _rawPreviewBitmap.WritePixels(
                        new Int32Rect(0, 0, width, height),
                        snapshot,
                        stride,
                        0);
                }
                else if (format == RawVideoPixelFormat.Yuy2
                         || format == RawVideoPixelFormat.Bgr24)
                {
                    ConvertPreviewToBgrx(
                        snapshot, format, width, height, stride);
                    _rawPreviewBitmap.WritePixels(
                        new Int32Rect(0, 0, width, height),
                        _convertedPreview,
                        width * 4,
                        0);
                }
                else
                {
                    return;
                }
                SetVideoBitmapSource(_rawPreviewBitmap);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[CapturableVideoCaptureElement] raw preview failed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _rawPreviewPending, 0);
            }
        }

        private unsafe void ConvertPreviewToBgrx(
            byte[] source,
            RawVideoPixelFormat format,
            int width,
            int height,
            int sourceStride)
        {
            int targetStride = width * 4;
            int targetSize = checked(targetStride * height);
            if (_convertedPreview == null || _convertedPreview.Length < targetSize)
                _convertedPreview = new byte[targetSize];

            fixed (byte* sourceBase = source)
            fixed (byte* targetBase = _convertedPreview)
            {
                if (format == RawVideoPixelFormat.Bgr24)
                {
                    for (int y = 0; y < height; y++)
                    {
                        byte* sourceRow = sourceBase + (long)y * sourceStride;
                        byte* targetRow = targetBase + (long)y * targetStride;
                        for (int x = 0; x < width; x++)
                        {
                            int s = x * 3;
                            int d = x * 4;
                            targetRow[d] = sourceRow[s];
                            targetRow[d + 1] = sourceRow[s + 1];
                            targetRow[d + 2] = sourceRow[s + 2];
                            targetRow[d + 3] = 255;
                        }
                    }
                    return;
                }

                for (int y = 0; y < height; y++)
                {
                    byte* sourceRow = sourceBase + (long)y * sourceStride;
                    byte* targetRow = targetBase + (long)y * targetStride;
                    for (int x = 0; x < width; x += 2)
                    {
                        int s = x * 2;
                        int y0 = sourceRow[s];
                        int u = sourceRow[s + 1] - 128;
                        int y1 = sourceRow[s + 2];
                        int v = sourceRow[s + 3] - 128;
                        int c0 = Math.Max(0, y0 - 16) * 298;
                        int c1 = Math.Max(0, y1 - 16) * 298;
                        int r0 = ClampToByte((c0 + 409 * v + 128) >> 8);
                        int g0 = ClampToByte((c0 - 100 * u - 208 * v + 128) >> 8);
                        int b0 = ClampToByte((c0 + 516 * u + 128) >> 8);
                        int r1 = ClampToByte((c1 + 409 * v + 128) >> 8);
                        int g1 = ClampToByte((c1 - 100 * u - 208 * v + 128) >> 8);
                        int b1 = ClampToByte((c1 + 516 * u + 128) >> 8);
                        int d = x * 4;
                        targetRow[d] = (byte)b0;
                        targetRow[d + 1] = (byte)g0;
                        targetRow[d + 2] = (byte)r0;
                        targetRow[d + 3] = 255;
                        if (x + 1 < width)
                        {
                            targetRow[d + 4] = (byte)b1;
                            targetRow[d + 5] = (byte)g1;
                            targetRow[d + 6] = (byte)r1;
                            targetRow[d + 7] = 255;
                        }
                    }
                }
            }
        }

        private static int ClampToByte(int value) =>
            value < 0 ? 0 : value > 255 ? 255 : value;

        internal bool AccessLatestRawFrame(
            Func<IntPtr, int, int, int, RawVideoPixelFormat, bool, long, bool> consumer)
        {
            if (consumer == null)
                return false;
            lock (_rawFrameLock)
            {
                if (!_hasRawFrame || _rawLatestSlot < 0
                    || _rawWidth <= 0 || _rawHeight <= 0)
                {
                    return false;
                }
                IntPtr buffer = _rawLatestSlot == 0 ? _rawBuffer0 : _rawBuffer1;
                return consumer(
                    buffer,
                    _rawWidth,
                    _rawHeight,
                    _rawStride,
                    _rawPixelFormat,
                    _rawTopDown,
                    _rawFrameId);
            }
        }

        public BitmapSource CaptureCurrentFrame()
        {
            RawVideoPixelFormat format;
            int width;
            int height;
            int stride;
            byte[] snapshot;
            lock (_rawFrameLock)
            {
                if (!_hasRawFrame || _rawLatestSlot < 0
                    || _rawWidth <= 0 || _rawHeight <= 0)
                {
                    return null;
                }
                format = _rawPixelFormat;
                width = _rawWidth;
                height = _rawHeight;
                stride = _rawStride;
                IntPtr buffer = _rawLatestSlot == 0 ? _rawBuffer0 : _rawBuffer1;
                int length = checked(stride * height);
                snapshot = new byte[length];
                Marshal.Copy(buffer, snapshot, 0, length);
            }
            try
            {
                if (format == RawVideoPixelFormat.Bgrx32)
                {
                    BitmapSource source = BitmapSource.Create(
                        width,
                        height,
                        96,
                        96,
                        PixelFormats.Bgr32,
                        null,
                        snapshot,
                        stride);
                    if (source.CanFreeze)
                        source.Freeze();
                    return source;
                }
                if (format == RawVideoPixelFormat.Yuy2
                    || format == RawVideoPixelFormat.Bgr24)
                {
                    ConvertPreviewToBgrx(
                        snapshot, format, width, height, stride);
                    int previewStride = width * 4;
                    BitmapSource source = BitmapSource.Create(
                        width,
                        height,
                        96,
                        96,
                        PixelFormats.Bgr32,
                        null,
                        _convertedPreview,
                        previewStride);
                    if (source.CanFreeze)
                        source.Freeze();
                    return source;
                }
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[CapturableVideoCaptureElement] capture failed: " + ex.Message);
                return null;
            }
        }

        public bool IsFrontBufferAvailable => _hasRawFrame;

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(IntPtr destination, IntPtr source, int length);
    }
}
