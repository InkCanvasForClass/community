using Ink_Canvas.Helpers;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        // 后续设置页只需改这一个选择点；采集图、共享纹理和 D3D11 呈现彼此独立。
        private BoothCameraPresentationBackend _boothCameraPresentationRequestedBackend =
            BoothCameraPresentationBackend.Direct3D11;
        private BoothCameraPresentationController _boothCameraPresentationController;
        private bool _boothCameraPresentationEventsHooked;
        private bool _boothCameraUsingDirect3D11;
        private bool _boothCameraPresentationSurfaceApplied;
        private Brush _boothCameraSavedCoverBackground;
        private Brush _boothCameraSavedContainerBackground;
        private Panel _boothRealtimeInkOriginalParent;
        private int _boothRealtimeInkOriginalIndex = -1;
        private Panel _boothMultithreadedInkOriginalParent;
        private int _boothMultithreadedInkOriginalIndex = -1;

        internal bool IsBoothCameraUsingDirect3D11 => _boothCameraUsingDirect3D11;

        /// <summary>
        /// 为当前 DirectShow 采集图选择显示后端。此方法应在 Play()/重建 FilterGraph 前调用，
        /// 这样共享 D3D9Ex 输出纹理只会在 D3D11 后端启用时创建。
        /// </summary>
        private void ConfigureBoothCameraPresentation(bool forceWpf = false)
        {
            if (VideoPresenterFullCanvasImage == null)
                return;

            EnsureBoothCameraPresentationController();
            if (_boothCameraPresentationController == null)
                return;

            var requested = forceWpf
                ? BoothCameraPresentationBackend.Wpf
                : _boothCameraPresentationRequestedBackend;
            var actual = _boothCameraPresentationController.Configure(
                VideoPresenterFullCanvasImage,
                VideoPresenterFullCanvasImage,
                this,
                _gpuInkHost,
                requested);
            _boothCameraUsingDirect3D11 =
                actual == BoothCameraPresentationBackend.Direct3D11;
            ApplyBoothCameraPresentationSurface(_boothCameraUsingDirect3D11);
            UpdateBoothCameraPresentationLiveVisibility();
        }

        /// <summary>
        /// 预留的设置入口：切换后下次启动/重建摄像头预览生效；若正在展台内，
        /// 会重建当前采集图以使共享纹理输出配置立即生效。
        /// </summary>
        internal void SetBoothCameraPresentationBackend(
            BoothCameraPresentationBackend backend)
        {
            if (_boothCameraPresentationRequestedBackend == backend)
                return;
            _boothCameraPresentationRequestedBackend = backend;
            if (!_isVideoPresenterSpecialMode || _boothProviderCameraActive)
                return;

            ConfigureBoothCameraPresentation();
            int cameraIndex = FindCurrentCameraIndex();
            if (cameraIndex >= 0)
                _ = StartVideoCaptureElementPreviewAsync(cameraIndex);
        }

        private void EnsureBoothCameraPresentationController()
        {
            if (_boothCameraPresentationController == null)
                _boothCameraPresentationController = new BoothCameraPresentationController();
            if (_boothCameraPresentationEventsHooked)
                return;
            _boothCameraPresentationEventsHooked = true;
            _boothCameraPresentationController.BackendChanged +=
                OnBoothCameraPresentationBackendChanged;
            _boothCameraPresentationController.PresentationFailed +=
                OnBoothCameraPresentationFailed;
        }

        private void OnBoothCameraPresentationBackendChanged(
            BoothCameraPresentationBackend backend)
        {
            _boothCameraUsingDirect3D11 =
                backend == BoothCameraPresentationBackend.Direct3D11;
            ApplyBoothCameraPresentationSurface(_boothCameraUsingDirect3D11);
            UpdateBoothCameraPresentationLiveVisibility();
        }

        private void OnBoothCameraPresentationFailed(string reason)
        {
            LogHelper.WriteLogToFile(
                $"[BoothCamera] {reason}",
                LogHelper.LogType.Warning);
        }

        private void UpdateBoothCameraPresentationLiveVisibility()
        {
            bool visible = _isVideoPresenterSpecialMode
                           && !_boothProviderCameraActive
                           && _boothCurrentPhotoIndex < 0;
            _boothCameraPresentationController?.SetLiveVisible(visible);
        }

        private BitmapSource CaptureCurrentBoothLiveFrame()
        {
            if (_boothCameraUsingDirect3D11)
            {
                BitmapSource d3d11Frame =
                    _gpuInkHost?.CaptureDirectCompositionVideoFrame();
                if (d3d11Frame != null)
                    return d3d11Frame;
            }
            return VideoPresenterFullCanvasImage?.CaptureCurrentFrame();
        }

        private void ReleaseBoothCameraPresentation()
        {
            if (_boothCameraPresentationController != null)
            {
                if (_boothCameraPresentationEventsHooked)
                {
                    _boothCameraPresentationController.BackendChanged -=
                        OnBoothCameraPresentationBackendChanged;
                    _boothCameraPresentationController.PresentationFailed -=
                        OnBoothCameraPresentationFailed;
                }
                _boothCameraPresentationController.Dispose();
                _boothCameraPresentationController = null;
            }
            _boothCameraPresentationEventsHooked = false;
            _boothCameraUsingDirect3D11 = false;
            _gpuInkHost?.ClearDirectCompositionVideo();
            ApplyBoothCameraPresentationSurface(false);
            if (VideoPresenterFullCanvasImage != null)
            {
                VideoPresenterFullCanvasImage.EnableSharedTextureOutput = false;
                VideoPresenterFullCanvasImage.Opacity = 1.0;
            }
        }

        private void ApplyBoothCameraPresentationSurface(bool useDirect3D11)
        {
            if (useDirect3D11)
            {
                if (!_boothCameraPresentationSurfaceApplied)
                {
                    _boothCameraPresentationSurfaceApplied = true;
                    _boothCameraSavedCoverBackground = GridBackgroundCover?.Background;
                    _boothCameraSavedContainerBackground =
                        VideoPresenterSpecialModeContainer?.Background;
                }
                if (GridBackgroundCover != null)
                    GridBackgroundCover.Background = Brushes.Transparent;
                if (VideoPresenterSpecialModeContainer != null)
                    VideoPresenterSpecialModeContainer.Background = Brushes.Transparent;
                MoveBoothWetInkLayersToScreenChrome(true);
                return;
            }

            MoveBoothWetInkLayersToScreenChrome(false);
            if (_boothCameraPresentationSurfaceApplied)
            {
                if (GridBackgroundCover != null)
                    GridBackgroundCover.Background = _boothCameraSavedCoverBackground;
                if (VideoPresenterSpecialModeContainer != null)
                {
                    VideoPresenterSpecialModeContainer.Background =
                        _boothCameraSavedContainerBackground;
                }
                _boothCameraSavedCoverBackground = null;
                _boothCameraSavedContainerBackground = null;
                _boothCameraPresentationSurfaceApplied = false;
            }
        }

        private void MoveBoothWetInkLayersToScreenChrome(bool relocate)
        {
            if (_nativeCompositionActive)
                return;
            if (relocate)
            {
                if (!_isVideoPresenterSpecialMode)
                    return;
                if (_screenChromeWindow == null)
                {
                    try { EnsureScreenChromeWindow(); }
                    catch { return; }
                }
                var overlay = _screenChromeWindow?.BoothInkWetOverlayHost;
                if (overlay == null) return;
                RelocateBoothInkLayer(
                    RealtimeInkLayer,
                    overlay,
                    relocate: true,
                    ref _boothRealtimeInkOriginalParent,
                    ref _boothRealtimeInkOriginalIndex);
                RelocateBoothInkLayer(
                    MultithreadedInkLayer,
                    overlay,
                    relocate: true,
                    ref _boothMultithreadedInkOriginalParent,
                    ref _boothMultithreadedInkOriginalIndex);
                return;
            }

            RelocateBoothInkLayer(
                RealtimeInkLayer,
                null,
                relocate: false,
                ref _boothRealtimeInkOriginalParent,
                ref _boothRealtimeInkOriginalIndex);
            RelocateBoothInkLayer(
                MultithreadedInkLayer,
                null,
                relocate: false,
                ref _boothMultithreadedInkOriginalParent,
                ref _boothMultithreadedInkOriginalIndex);
        }

        private static void RelocateBoothInkLayer(
            FrameworkElement layer,
            Panel target,
            bool relocate,
            ref Panel originalParent,
            ref int originalIndex)
        {
            if (layer == null) return;
            if (relocate)
            {
                if (originalParent != null || target == null) return;
                if (layer.Parent is not Panel parent || target.Children.Contains(layer))
                    return;
                int index = parent.Children.IndexOf(layer);
                if (index < 0) return;
                originalParent = parent;
                originalIndex = index;
                parent.Children.Remove(layer);
                target.Children.Add(layer);
                Panel.SetZIndex(layer, layer is Grid ? 900 : 901);
                return;
            }

            if (originalParent == null) return;
            if (layer.Parent is Panel current)
                current.Children.Remove(layer);
            int insertIndex = Math.Max(0,
                Math.Min(originalIndex, originalParent.Children.Count));
            originalParent.Children.Insert(insertIndex, layer);
            originalParent = null;
            originalIndex = -1;
        }
    }
}
