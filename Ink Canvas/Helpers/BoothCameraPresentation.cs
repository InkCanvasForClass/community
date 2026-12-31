using System;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using Ink_Canvas.Ink.Gpu;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Display backend for the video-booth live camera. The capture graph is identical for
    /// both modes; only the final composition path changes.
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
        private sealed class PendingFrame
        {
            public IntPtr SharedHandle;
            public int Width;
            public int Height;
            public long FrameId;
        }

        private readonly CapturableVideoCaptureElement _capture;
        private readonly FrameworkElement _layoutReference;
        private readonly FrameworkElement _hostWindow;
        private readonly GpuInkCanvasHost _gpuHost;
        private readonly object _frameLock = new object();
        private PendingFrame _pendingFrame;
        private long _lastPresentedFrameId;
        private int _consecutiveFailures;
        private int _presentedWidth;
        private int _presentedHeight;
        private int _presentedOutputWidth;
        private int _presentedOutputHeight;
        private bool _attached;
        private bool _visible;
        private bool _hasPresented;
        private bool _disposed;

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
                || !_gpuHost.CanRenderDirectCompositionVideoPreview)
            {
                return false;
            }

            try
            {
                _capture.EnableSharedTextureOutput = true;
                _capture.SharedTextureFrameAvailable += OnSharedTextureFrameAvailable;
                _capture.Opacity = 0.0;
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
            if (!visible)
                _gpuHost?.SetDirectCompositionVideoVisible(false);
        }

        public void UpdateTransform()
        {
            if (_disposed || !_attached || !_hasPresented || !_visible) return;
            if (TryBuildPhysicalTransform(
                    _presentedWidth, _presentedHeight,
                    _presentedOutputWidth, _presentedOutputHeight,
                    out Matrix3x2 transform))
                _gpuHost?.SetDirectCompositionVideoTransform(transform);
        }

        private void OnSharedTextureFrameAvailable(
            object sender,
            WPFMediaKit.DirectShow.MediaPlayers.SharedVideoTextureFrameEventArgs e)
        {
            if (_disposed || e == null || e.SharedHandle == IntPtr.Zero
                || e.Width <= 0 || e.Height <= 0)
                return;
            lock (_frameLock)
            {
                if (_pendingFrame == null)
                    _pendingFrame = new PendingFrame();
                if (e.FrameId <= _pendingFrame.FrameId)
                    return;
                _pendingFrame.SharedHandle = e.SharedHandle;
                _pendingFrame.Width = e.Width;
                _pendingFrame.Height = e.Height;
                _pendingFrame.FrameId = e.FrameId;
            }
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (_disposed || !_attached) return;
            if (!_visible || _capture == null || _capture.ActualWidth <= 0 || _capture.ActualHeight <= 0)
            {
                _gpuHost?.SetDirectCompositionVideoVisible(false);
                return;
            }

            PendingFrame frame = null;
            lock (_frameLock)
            {
                if (_pendingFrame != null && _pendingFrame.FrameId > _lastPresentedFrameId)
                {
                    frame = _pendingFrame;
                    _pendingFrame = null;
                }
            }

            if (frame != null)
            {
                if (!TryGetOutputPixelSize(out int outputWidth, out int outputHeight))
                {
                    _gpuHost?.SetDirectCompositionVideoVisible(false);
                    return;
                }
                bool presented = _gpuHost.PresentDirectCompositionVideoFrame(
                    frame.SharedHandle,
                    frame.Width,
                    frame.Height,
                    outputWidth,
                    outputHeight);
                if (presented)
                {
                    _lastPresentedFrameId = frame.FrameId;
                    _presentedWidth = frame.Width;
                    _presentedHeight = frame.Height;
                    _presentedOutputWidth = outputWidth;
                    _presentedOutputHeight = outputHeight;
                    _hasPresented = true;
                    _consecutiveFailures = 0;
                }
                else
                {
                    _consecutiveFailures++;
                    if (_consecutiveFailures >= 3)
                    {
                        Failed?.Invoke("D3D11 摄像头共享纹理连续呈现失败，已退回 WPF");
                        return;
                    }
                }
            }

            if (!_hasPresented) return;
            if (TryBuildPhysicalTransform(
                    _presentedWidth, _presentedHeight,
                    _presentedOutputWidth, _presentedOutputHeight,
                    out Matrix3x2 transform))
                _gpuHost.SetDirectCompositionVideoTransform(transform);
            _gpuHost.SetDirectCompositionVideoVisible(true);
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

        private void Detach()
        {
            if (!_attached) return;
            _attached = false;
            try
            {
                CompositionTarget.Rendering -= OnRendering;
                _capture.SharedTextureFrameAvailable -= OnSharedTextureFrameAvailable;
                _capture.EnableSharedTextureOutput = false;
                _capture.Opacity = 1.0;
                _gpuHost?.ClearDirectCompositionVideo();
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
            lock (_frameLock)
                _pendingFrame = null;
        }
    }

    /// <summary>
    /// Owns the live preview backend choice. Future settings only need to pass a different
    /// <see cref="BoothCameraPresentationBackend"/> into <see cref="Configure"/>.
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
