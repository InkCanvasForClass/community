using System;
using System.Numerics;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Ink_Canvas.Ink.Gpu;
using WPFMediaKit.DirectShow.MediaPlayers;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Display backend for the video-booth live camera. Capture and presentation
    /// are independent: WPF uses the CPU fallback bitmap, while D3D11 consumes
    /// the original DirectShow callback buffer directly on the capture thread.
    /// </summary>
    internal enum BoothCameraPresentationBackend
    {
        Wpf,
        Direct3D11
    }

    internal interface IBoothCameraPresentationLayer : IDisposable
    {
        BoothCameraPresentationBackend Backend { get; }
        bool IsUsingDirect3D11 { get; }
        void SetLiveVisible(bool visible);
        void UpdateTransform();
    }

    internal sealed class WpfBoothCameraPresentationLayer : IBoothCameraPresentationLayer
    {
        private readonly CapturableVideoCaptureElement _capture;

        public WpfBoothCameraPresentationLayer(CapturableVideoCaptureElement capture)
        {
            _capture = capture;
            _capture.EnableSharedTextureOutput = false;
            _capture.SuppressWpfPreviewUpdate = false;
            _capture.Opacity = 1.0;
        }

        public BoothCameraPresentationBackend Backend => BoothCameraPresentationBackend.Wpf;
        public bool IsUsingDirect3D11 => false;
        public void SetLiveVisible(bool visible) { }
        public void UpdateTransform() { }
        public void Dispose() { }
    }

    internal sealed class D3D11BoothCameraPresentationLayer : IBoothCameraPresentationLayer
    {
        private readonly CapturableVideoCaptureElement _capture;
        private readonly FrameworkElement _layoutReference;
        private readonly FrameworkElement _hostWindow;
        private readonly GpuInkCanvasHost _gpuHost;
        private long _lastPresentedFrameId;
        private int _consecutiveFailures;
        private volatile int _presentedWidth;
        private volatile int _presentedHeight;
        private volatile int _presentedOutputWidth;
        private volatile int _presentedOutputHeight;
        private volatile int _outputWidth;
        private volatile int _outputHeight;
        private volatile bool _attached;
        private volatile bool _visible;
        private volatile bool _hasPresented;
        private volatile bool _transformDirty = true;
        private volatile bool _disposed;
        private bool _failureSignaled;
        private Matrix3x2 _lastTransform = Matrix3x2.Identity;
        private bool _hasLastTransform;

        public event Action<string> Failed;

        public D3D11BoothCameraPresentationLayer(
            CapturableVideoCaptureElement capture,
            FrameworkElement layoutReference,
            FrameworkElement hostWindow,
            GpuInkCanvasHost gpuHost)
        {
            _capture = capture;
            _layoutReference = layoutReference;
            _hostWindow = hostWindow;
            _gpuHost = gpuHost;
        }

        public BoothCameraPresentationBackend Backend => BoothCameraPresentationBackend.Direct3D11;
        public bool IsUsingDirect3D11 => true;

        public bool Attach()
        {
            if (_disposed) return false;
            if (_attached) return true;
            if (_capture == null || _layoutReference == null
                || _hostWindow == null || _gpuHost == null
                || !_gpuHost.CanRenderNativeVideoPreview)
            {
                return false;
            }

            try
            {
                _capture.EnableSharedTextureOutput = false;
                _capture.SuppressWpfPreviewUpdate = true;
                _capture.Opacity = 0.0;
                _capture.SetDirectRawFrameConsumer(OnDirectRawFrame);
                UpdateOutputSize();
                CompositionTarget.Rendering += OnRendering;
                _attached = true;
                return true;
            }
            catch (Exception ex)
            {
                Failed?.Invoke("D3D11 摄像头呈现初始化失败: " + ex.Message);
                Detach();
                return false;
            }
        }

        public void SetLiveVisible(bool visible)
        {
            if (_disposed) return;
            _visible = visible;
            _gpuHost?.SetNativeVideoVisible(visible);
            if (visible)
            {
                _transformDirty = true;
            }
            else
            {
                _gpuHost?.RefreshNativeVideoPresentation();
            }
        }

        public void UpdateTransform()
        {
            if (_disposed || !_attached || !_visible || !_hasPresented)
                return;
            UpdateOutputSize();
            UpdateTransformCore();
        }

        private bool OnDirectRawFrame(
            IntPtr buffer,
            int width,
            int height,
            int stride,
            RawVideoPixelFormat rawFormat,
            bool topDown,
            long frameId)
        {
            if (_disposed || !_attached)
                return false;
            if (!_visible)
                return true;

            GpuVideoPixelFormat format = MapPixelFormat(rawFormat);
            int outputWidth = _outputWidth;
            int outputHeight = _outputHeight;
            if (format == GpuVideoPixelFormat.Unknown
                || outputWidth <= 0 || outputHeight <= 0)
            {
                return false;
            }

            bool presented = _gpuHost.PresentNativeVideoFrame(
                buffer,
                width,
                height,
                stride,
                format,
                topDown,
                outputWidth,
                outputHeight);
            if (presented)
            {
                Volatile.Write(ref _lastPresentedFrameId, frameId);
                _presentedWidth = width;
                _presentedHeight = height;
                _presentedOutputWidth = outputWidth;
                _presentedOutputHeight = outputHeight;
                _hasPresented = true;
                _transformDirty = true;
                Interlocked.Exchange(ref _consecutiveFailures, 0);
                lock (this)
                {
                    _failureSignaled = false;
                }
                return true;
            }

            RegisterFailure();
            return false;
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (_disposed || !_attached || !_visible)
                return;
            UpdateOutputSize();
            int outputWidth = _outputWidth;
            int outputHeight = _outputHeight;
            if (outputWidth <= 0 || outputHeight <= 0)
                return;

            if (!_hasPresented)
            {
                bool presented = _capture.AccessLatestRawFrame(
                    (buffer, width, height, stride, rawFormat, topDown, frameId) =>
                    {
                        GpuVideoPixelFormat format = MapPixelFormat(rawFormat);
                        if (format == GpuVideoPixelFormat.Unknown)
                            return false;
                        bool ok = _gpuHost.PresentNativeVideoFrame(
                            buffer,
                            width,
                            height,
                            stride,
                            format,
                            topDown,
                            outputWidth,
                            outputHeight);
                        if (ok)
                        {
                            Volatile.Write(ref _lastPresentedFrameId, frameId);
                            _presentedWidth = width;
                            _presentedHeight = height;
                            _presentedOutputWidth = outputWidth;
                            _presentedOutputHeight = outputHeight;
                            _hasPresented = true;
                            _transformDirty = true;
                        }
                        return ok;
                    });
                if (!presented)
                    return;
            }

            if (_hasPresented)
            {
                UpdateTransformCore();
                _gpuHost.SetNativeVideoVisible(true);
            }
        }

        private void UpdateOutputSize()
        {
            if (!TryGetOutputPixelSize(out int width, out int height))
                return;
            if (_outputWidth != width || _outputHeight != height)
            {
                _outputWidth = width;
                _outputHeight = height;
                _transformDirty = true;
            }
        }

        private void UpdateTransformCore()
        {
            int sourceWidth = _presentedWidth;
            int sourceHeight = _presentedHeight;
            int outputWidth = _presentedOutputWidth;
            int outputHeight = _presentedOutputHeight;
            if (!_transformDirty || sourceWidth <= 0 || sourceHeight <= 0
                || outputWidth <= 0 || outputHeight <= 0)
            {
                return;
            }
            if (!TryBuildPhysicalTransform(
                    sourceWidth,
                    sourceHeight,
                    outputWidth,
                    outputHeight,
                    out Matrix3x2 transform))
            {
                return;
            }
            if (_hasLastTransform && MatrixNearlyEqual(_lastTransform, transform))
            {
                _transformDirty = false;
                return;
            }
            if (_gpuHost.SetNativeVideoTransform(transform))
            {
                _lastTransform = transform;
                _hasLastTransform = true;
                _transformDirty = false;
                _gpuHost.RefreshNativeVideoPresentation();
            }
        }

        private bool TryGetOutputPixelSize(out int width, out int height)
        {
            width = 0;
            height = 0;
            if (_hostWindow == null
                || _hostWindow.ActualWidth <= 0 || _hostWindow.ActualHeight <= 0)
                return false;
            DpiScale dpi = VisualTreeHelper.GetDpi(_hostWindow);
            width = Math.Max(1, (int)Math.Round(_hostWindow.ActualWidth * dpi.DpiScaleX));
            height = Math.Max(1, (int)Math.Round(_hostWindow.ActualHeight * dpi.DpiScaleY));
            return true;
        }

        private bool TryBuildPhysicalTransform(
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight,
            out Matrix3x2 transform)
        {
            transform = Matrix3x2.Identity;
            if (sourceWidth <= 0 || sourceHeight <= 0
                || outputWidth <= 0 || outputHeight <= 0
                || _layoutReference == null || _hostWindow == null
                || _layoutReference.ActualWidth <= 0 || _layoutReference.ActualHeight <= 0)
                return false;

            try
            {
                double elementWidth = _layoutReference.ActualWidth;
                double elementHeight = _layoutReference.ActualHeight;
                double fit = Math.Min(
                    elementWidth / sourceWidth,
                    elementHeight / sourceHeight);
                if (!double.IsFinite(fit) || fit <= 0) return false;
                double offsetX = (elementWidth - sourceWidth * fit) * 0.5;
                double offsetY = (elementHeight - sourceHeight * fit) * 0.5;
                GeneralTransform localToWindow =
                    _layoutReference.TransformToAncestor(_hostWindow);
                DpiScale dpi = VisualTreeHelper.GetDpi(_hostWindow);

                Point PhysicalPoint(double sourceX, double sourceY)
                {
                    var local = new Point(
                        offsetX + sourceX * fit,
                        offsetY + sourceY * fit);
                    Point dip = localToWindow.Transform(local);
                    return new Point(dip.X * dpi.DpiScaleX, dip.Y * dpi.DpiScaleY);
                }

                Point p0 = PhysicalPoint(0, 0);
                Point px = PhysicalPoint(sourceWidth, 0);
                Point py = PhysicalPoint(0, sourceHeight);
                double sourceToOutputX = (double)sourceWidth / outputWidth;
                double sourceToOutputY = (double)sourceHeight / outputHeight;
                transform = new Matrix3x2(
                    (float)((px.X - p0.X) / sourceWidth * sourceToOutputX),
                    (float)((px.Y - p0.Y) / sourceWidth * sourceToOutputX),
                    (float)((py.X - p0.X) / sourceHeight * sourceToOutputY),
                    (float)((py.Y - p0.Y) / sourceHeight * sourceToOutputY),
                    (float)p0.X,
                    (float)p0.Y);
                return float.IsFinite(transform.M11) && float.IsFinite(transform.M12)
                       && float.IsFinite(transform.M21) && float.IsFinite(transform.M22)
                       && float.IsFinite(transform.M31) && float.IsFinite(transform.M32);
            }
            catch
            {
                return false;
            }
        }

        private void RegisterFailure()
        {
            int failures = Interlocked.Increment(ref _consecutiveFailures);
            if (failures < 3)
                return;
            lock (this)
            {
                if (_failureSignaled)
                    return;
                _failureSignaled = true;
            }
            try
            {
                _hostWindow.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_disposed)
                        Failed?.Invoke("D3D11 摄像头连续呈现失败，已退回 WPF");
                }));
            }
            catch
            {
            }
        }

        private static GpuVideoPixelFormat MapPixelFormat(RawVideoPixelFormat format)
        {
            switch (format)
            {
                case RawVideoPixelFormat.Bgrx32:
                    return GpuVideoPixelFormat.Bgrx32;
                case RawVideoPixelFormat.Yuy2:
                    return GpuVideoPixelFormat.Yuy2;
                default:
                    return GpuVideoPixelFormat.Unknown;
            }
        }

        private static bool MatrixNearlyEqual(Matrix3x2 a, Matrix3x2 b)
            => Math.Abs(a.M11 - b.M11) < 0.00001f
               && Math.Abs(a.M12 - b.M12) < 0.00001f
               && Math.Abs(a.M21 - b.M21) < 0.00001f
               && Math.Abs(a.M22 - b.M22) < 0.00001f
               && Math.Abs(a.M31 - b.M31) < 0.01f
               && Math.Abs(a.M32 - b.M32) < 0.01f;

        private void Detach()
        {
            if (!_attached) return;
            _attached = false;
            try
            {
                CompositionTarget.Rendering -= OnRendering;
                _capture.SetDirectRawFrameConsumer(null);
                _capture.EnableSharedTextureOutput = false;
                _capture.SuppressWpfPreviewUpdate = false;
                _capture.Opacity = 1.0;
                _gpuHost?.ClearNativeVideo();
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
        }
    }

    /// <summary>
    /// Owns the live preview backend choice.
    /// </summary>
    internal sealed class BoothCameraPresentationController : IDisposable
    {
        private CapturableVideoCaptureElement _capture;
        private FrameworkElement _layoutReference;
        private FrameworkElement _hostWindow;
        private GpuInkCanvasHost _gpuHost;
        private IBoothCameraPresentationLayer _active;
        private bool _liveVisible = true;
        private bool _disposed;

        public event Action<BoothCameraPresentationBackend> BackendChanged;
        public event Action<string> PresentationFailed;

        public BoothCameraPresentationBackend ActiveBackend =>
            _active?.Backend ?? BoothCameraPresentationBackend.Wpf;
        public bool IsUsingDirect3D11 => _active?.IsUsingDirect3D11 == true;

        public BoothCameraPresentationBackend Configure(
            CapturableVideoCaptureElement capture,
            FrameworkElement layoutReference,
            FrameworkElement hostWindow,
            GpuInkCanvasHost gpuHost,
            BoothCameraPresentationBackend requested)
        {
            _capture = capture;
            _layoutReference = layoutReference;
            _hostWindow = hostWindow;
            _gpuHost = gpuHost;
            DisposeActiveLayer();

            if (requested == BoothCameraPresentationBackend.Direct3D11
                && capture != null && layoutReference != null
                && hostWindow != null && gpuHost != null)
            {
                var d3d11 = new D3D11BoothCameraPresentationLayer(
                    capture, layoutReference, hostWindow, gpuHost);
                d3d11.Failed += OnD3D11Failed;
                if (d3d11.Attach())
                {
                    _active = d3d11;
                    _active.SetLiveVisible(_liveVisible);
                    BackendChanged?.Invoke(_active.Backend);
                    return _active.Backend;
                }
                d3d11.Dispose();
            }

            _active = new WpfBoothCameraPresentationLayer(capture);
            _active.SetLiveVisible(_liveVisible);
            BackendChanged?.Invoke(_active.Backend);
            return _active.Backend;
        }

        public void SetLiveVisible(bool visible)
        {
            _liveVisible = visible;
            _active?.SetLiveVisible(visible);
        }

        public void UpdateTransform()
        {
            _active?.UpdateTransform();
        }

        private void OnD3D11Failed(string reason)
        {
            if (_disposed) return;
            PresentationFailed?.Invoke(reason);
            if (_capture == null) return;
            DisposeActiveLayer();
            _active = new WpfBoothCameraPresentationLayer(_capture);
            _active.SetLiveVisible(_liveVisible);
            BackendChanged?.Invoke(_active.Backend);
        }

        private void DisposeActiveLayer()
        {
            if (_active is D3D11BoothCameraPresentationLayer d3d11)
                d3d11.Failed -= OnD3D11Failed;
            _active?.Dispose();
            _active = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DisposeActiveLayer();
            _capture = null;
            _layoutReference = null;
            _hostWindow = null;
            _gpuHost = null;
        }
    }
}
