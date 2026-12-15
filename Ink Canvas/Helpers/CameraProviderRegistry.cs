using Ink_Canvas.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ink_Canvas.Helpers
{
    public sealed class ProviderCameraRegistration
    {
        internal ProviderCameraRegistration(IPluginCameraProvider provider, string providerId, PluginCameraDescriptor descriptor)
        {
            Provider = provider;
            ProviderId = providerId;
            Descriptor = descriptor;
            Id = descriptor.Id;
            Key = BuildKey(providerId, descriptor.Id);
        }

        public IPluginCameraProvider Provider { get; }
        public PluginCameraDescriptor Descriptor { get; }
        public string ProviderId { get; }
        public string Id { get; }
        public string Key { get; }
        public string DisplayName => string.IsNullOrWhiteSpace(Descriptor?.DisplayName) ? Id : Descriptor.DisplayName;
        public IReadOnlyList<PluginCameraCapability> Capabilities =>
            Descriptor?.Capabilities as IReadOnlyList<PluginCameraCapability> ?? Array.Empty<PluginCameraCapability>();
        public bool SupportsPropertyControl => Descriptor?.SupportsPropertyControl == true;

        public static string BuildKey(string providerId, string cameraId) =>
            "plugin-camera://" + (providerId ?? "") + "/" + (cameraId ?? "");
    }

    /// <summary>线程安全的插件摄像头注册表和最近帧缓存。</summary>
    public sealed class CameraProviderRegistry : IPluginCameraFrameSink
    {
        private const int MaxFrameBufferBytes = 256 * 1024 * 1024;
        public static CameraProviderRegistry Instance { get; } = new CameraProviderRegistry();

        private readonly object _lifecycleLock = new object();
        private readonly object _listLock = new object();
        private readonly object _frameLock = new object();
        private readonly List<ProviderCameraRegistration> _registrations = new List<ProviderCameraRegistration>();

        private ProviderCameraRegistration _activeCamera;
        private bool _activeStarted;
        private long _nextSessionId;
        private long _activeSessionId;
        private byte[] _frameFrontBuffer;
        private byte[] _frameBackBuffer;
        private int _frameWidth;
        private int _frameHeight;
        private int _frameStride;
        private long _frameTimestampMs;
        private long _frameSequence;

        public event EventHandler CamerasChanged;
        public event EventHandler FrameSubmitted;

        public IReadOnlyList<ProviderCameraRegistration> Cameras
        {
            get { lock (_listLock) return _registrations.ToArray(); }
        }

        public string ActiveCameraKey
        {
            get { lock (_listLock) return _activeCamera?.Key; }
        }

        public bool IsActive
        {
            get { lock (_listLock) return _activeStarted && _activeCamera != null; }
        }

        public long FrameSequence
        {
            get { lock (_frameLock) return _frameSequence; }
        }

        public ProviderCameraRegistration Find(string providerId, string cameraId)
        {
            if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(cameraId)) return null;
            lock (_listLock)
                return _registrations.FirstOrDefault(r =>
                    string.Equals(r.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.Id, cameraId, StringComparison.OrdinalIgnoreCase));
        }

        public ProviderCameraRegistration FindByKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            lock (_listLock)
                return _registrations.FirstOrDefault(r =>
                    string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        public void Register(IPluginCameraProvider provider)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            string providerId = provider.ProviderId;
            if (string.IsNullOrWhiteSpace(providerId))
                throw new ArgumentException("IPluginCameraProvider.ProviderId 不能为空", nameof(provider));
            providerId = providerId.Trim();

            List<PluginCameraDescriptor> descriptors;
            try { descriptors = SnapshotDescriptors(provider.GetCameras()); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[CameraProvider] 读取提供者 {providerId} 的摄像头列表失败，保留旧注册: {ex.Message}", LogHelper.LogType.Error);
                return;
            }

            lock (_lifecycleLock)
            {
                ProviderCameraRegistration active;
                lock (_listLock) active = _activeCamera;
                bool keepActive = active != null
                    && string.Equals(active.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)
                    && ReferenceEquals(active.Provider, provider)
                    && descriptors.Any(d => string.Equals(d.Id, active.Id, StringComparison.OrdinalIgnoreCase));

                if (active != null
                    && string.Equals(active.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)
                    && !keepActive)
                    StopActiveCameraCore();

                lock (_listLock)
                {
                    _registrations.RemoveAll(r => string.Equals(r.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
                    foreach (var descriptor in descriptors)
                        _registrations.Add(new ProviderCameraRegistration(provider, providerId, descriptor));
                    if (keepActive)
                        _activeCamera = _registrations.FirstOrDefault(r =>
                            string.Equals(r.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(r.Id, active.Id, StringComparison.OrdinalIgnoreCase));
                }
            }

            LogHelper.WriteLogToFile($"[CameraProvider] 注册提供者 {providerId}，摄像头数={descriptors.Count}", LogHelper.LogType.Info);
            RaiseCamerasChanged();
        }

        private static List<PluginCameraDescriptor> SnapshotDescriptors(IReadOnlyList<PluginCameraDescriptor> source)
        {
            var result = new List<PluginCameraDescriptor>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (source == null) return result;
            foreach (var item in source)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Id)) continue;
                string id = item.Id.Trim();
                if (!seen.Add(id)) continue;
                var caps = new List<PluginCameraCapability>();
                if (item.Capabilities != null)
                    foreach (var c in item.Capabilities)
                        if (c != null && c.Width > 0 && c.Height > 0)
                            caps.Add(new PluginCameraCapability { Width = c.Width, Height = c.Height, FrameRate = c.FrameRate > 0 ? c.FrameRate : 30 });
                result.Add(new PluginCameraDescriptor
                {
                    Id = id,
                    DisplayName = string.IsNullOrWhiteSpace(item.DisplayName) ? id : item.DisplayName.Trim(),
                    Capabilities = caps,
                    SupportsPropertyControl = item.SupportsPropertyControl
                });
            }
            return result;
        }

        public void Unregister(IPluginCameraProvider provider)
        {
            if (provider == null) return;
            lock (_lifecycleLock)
            {
                string registeredProviderId = null;
                lock (_listLock)
                {
                    // Use the immutable registration identity, not a potentially mutable property
                    // on the plugin object. Reference equality also protects a replacement instance
                    // that happens to use the same manifest Id.
                    var registration = _registrations.FirstOrDefault(r => ReferenceEquals(r.Provider, provider));
                    if (registration != null)
                        registeredProviderId = registration.ProviderId;
                    else if (_activeCamera != null && ReferenceEquals(_activeCamera.Provider, provider))
                        registeredProviderId = _activeCamera.ProviderId;
                }

                if (!string.IsNullOrWhiteSpace(registeredProviderId))
                    UnregisterByProviderIdCore(registeredProviderId);
            }
        }

        public void UnregisterByProviderId(string providerId)
        {
            if (string.IsNullOrWhiteSpace(providerId)) return;
            lock (_lifecycleLock) UnregisterByProviderIdCore(providerId.Trim());
        }

        private void UnregisterByProviderIdCore(string providerId)
        {
            bool removed;
            bool stopActive;
            lock (_listLock)
            {
                removed = _registrations.RemoveAll(r => string.Equals(r.ProviderId, providerId, StringComparison.OrdinalIgnoreCase)) > 0;
                stopActive = _activeCamera != null
                    && string.Equals(_activeCamera.ProviderId, providerId, StringComparison.OrdinalIgnoreCase);
                removed |= stopActive;
            }
            if (stopActive) StopActiveCameraCore();
            if (!removed) return;
            LogHelper.WriteLogToFile($"[CameraProvider] 注销提供者 {providerId} 的全部摄像头", LogHelper.LogType.Info);
            RaiseCamerasChanged();
        }

        public void NotifyCamerasChanged(IPluginCameraProvider provider)
        {
            if (provider != null) Register(provider);
        }

        public bool TryStartCamera(ProviderCameraRegistration camera, int width, int height, int frameRate, out string error)
        {
            return TryStartCamera(camera, width, height, frameRate, out error, null);
        }

        /// <summary>
        /// 启动摄像头并在插件 StartCamera 回调前同步报告本次会话 ID。
        /// 调用方可用该 ID 精确停止/识别自己启动的会话，不会误停后来启动的其他预览。
        /// </summary>
        public bool TryStartCamera(
            ProviderCameraRegistration camera,
            int width,
            int height,
            int frameRate,
            out string error,
            Action<long> onSessionStarting)
        {
            error = null;
            if (camera == null) { error = "摄像头未注册或已被移除"; return false; }

            lock (_lifecycleLock)
            {
                ProviderCameraRegistration current;
                lock (_listLock)
                    current = _registrations.FirstOrDefault(r => string.Equals(r.Key, camera.Key, StringComparison.OrdinalIgnoreCase));
                if (current == null) { error = "摄像头未注册或已被移除"; return false; }

                StopActiveCameraCore();

                // StartCamera 可以同步提交第一帧，因此必须在调用插件前启用 sink。
                long sessionId;
                lock (_listLock)
                {
                    _activeCamera = current;
                    _activeStarted = true;
                    if (_nextSessionId == long.MaxValue) _nextSessionId = 0;
                    sessionId = ++_nextSessionId;
                    _activeSessionId = sessionId;
                }

                // Give each StartCamera invocation a unique sink. A late callback from an older
                // session cannot submit frames into a newer active camera after a switch/restart.
                try
                {
                    onSessionStarting?.Invoke(sessionId);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    StopActiveCameraCore(notifyProvider: false);
                    return false;
                }

                var sessionSink = new ProviderFrameSink(this, current.Key, sessionId);
                bool started;
                try { started = current.Provider.StartCamera(current.Id, sessionSink); }
                catch (Exception ex)
                {
                    started = false;
                    error = ex.Message;
                    LogHelper.WriteLogToFile($"[CameraProvider] 提供者 {current.ProviderId} 启动异常: {ex.Message}", LogHelper.LogType.Error);
                }

                if (!started)
                {
                    StopActiveCameraCore();
                    if (string.IsNullOrWhiteSpace(error)) error = "插件拒绝了该摄像头的启动请求";
                    return false;
                }

                lock (_listLock)
                {
                    if (_activeCamera == null
                        || _activeSessionId != sessionId
                        || !string.Equals(_activeCamera.Key, current.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        error = "摄像头在启动过程中已被注销或停止";
                        return false;
                    }
                }

                if (width > 0 && height > 0)
                    TryApplyCameraFormatCore(current, width, height, frameRate);
                LogHelper.WriteLogToFile($"[CameraProvider] 已启动插件摄像头 {current.DisplayName}（{current.Key}），请求格式={width}×{height}@{frameRate}", LogHelper.LogType.Info);
                return true;
            }
        }

        public bool TryApplyCameraFormat(int width, int height, int frameRate)
        {
            lock (_lifecycleLock)
            {
                ProviderCameraRegistration active;
                lock (_listLock) active = _activeStarted ? _activeCamera : null;
                return TryApplyCameraFormatCore(active, width, height, frameRate);
            }
        }

        private bool TryApplyCameraFormatCore(ProviderCameraRegistration camera, int width, int height, int frameRate)
        {
            if (camera == null || width <= 0 || height <= 0) return false;
            try { return camera.Provider.SetCameraFormat(camera.Id, width, height, frameRate > 0 ? frameRate : 30); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[CameraProvider] 切换摄像头格式失败: {ex.Message}", LogHelper.LogType.Warning);
                return false;
            }
        }

        public void StopActiveCamera()
        {
            lock (_lifecycleLock) StopActiveCameraCore();
        }

        /// <summary>仅停止调用方启动的摄像头会话；若活动会话已被其他调用方替换则不操作。</summary>
        public void StopActiveCamera(long expectedSessionId)
        {
            if (expectedSessionId <= 0) return;
            lock (_lifecycleLock)
            {
                lock (_listLock)
                {
                    if (!_activeStarted || _activeSessionId != expectedSessionId)
                        return;
                }
                StopActiveCameraCore();
            }
        }

        /// <summary>判断指定启动会话是否仍是当前活动会话。</summary>
        public bool IsSessionActive(long sessionId)
        {
            if (sessionId <= 0) return false;
            lock (_listLock)
                return _activeStarted && _activeCamera != null && _activeSessionId == sessionId;
        }

        private void StopActiveCameraCore(bool notifyProvider = true)
        {
            ProviderCameraRegistration camera;
            lock (_listLock)
            {
                camera = _activeCamera;
                _activeCamera = null;
                _activeStarted = false;
                _activeSessionId = 0;
            }

            lock (_frameLock)
            {
                _frameFrontBuffer = null;
                _frameBackBuffer = null;
                _frameWidth = _frameHeight = _frameStride = 0;
                _frameTimestampMs = 0;
                // Keep sequence monotonic across camera stop/start transitions.
            }

            if (camera == null || !notifyProvider) return;
            try { camera.Provider.StopCamera(camera.Id); }
            catch (Exception ex) { LogHelper.WriteLogToFile($"[CameraProvider] 停止摄像头失败: {ex.Message}", LogHelper.LogType.Error); }
            LogHelper.WriteLogToFile($"[CameraProvider] 已停止插件摄像头 {camera.DisplayName}（{camera.Key}）", LogHelper.LogType.Info);
        }

        public bool Submit(byte[] bgr24Buffer, int width, int height, int stride, long timestampMs = 0L)
        {
            string cameraKey;
            long sessionId;
            lock (_listLock)
            {
                if (!_activeStarted || _activeCamera == null) return false;
                cameraKey = _activeCamera.Key;
                sessionId = _activeSessionId;
            }
            return SubmitForSession(cameraKey, sessionId, bgr24Buffer, width, height, stride, timestampMs);
        }

        private bool IsSessionActive(string cameraKey, long sessionId)
        {
            lock (_listLock)
            {
                return _activeStarted
                    && _activeCamera != null
                    && _activeSessionId == sessionId
                    && string.Equals(_activeCamera.Key, cameraKey, StringComparison.OrdinalIgnoreCase);
            }
        }

        private bool SubmitForSession(
            string cameraKey,
            long sessionId,
            byte[] bgr24Buffer,
            int width,
            int height,
            int stride,
            long timestampMs)
        {
            if (bgr24Buffer == null || width <= 0 || height <= 0 || width > int.MaxValue / 3) return false;
            int minimumStride = width * 3;
            if (stride < minimumStride || stride <= 0) return false;
            long bytes = (long)stride * height;
            if (bytes <= 0 || bytes > MaxFrameBufferBytes || bytes > int.MaxValue || bgr24Buffer.LongLength < bytes) return false;

            lock (_frameLock)
            {
                lock (_listLock)
                {
                    if (!_activeStarted
                        || _activeCamera == null
                        || _activeSessionId != sessionId
                        || !string.Equals(_activeCamera.Key, cameraKey, StringComparison.OrdinalIgnoreCase))
                        return false;
                }

                int count = (int)bytes;
                if (_frameBackBuffer == null || _frameBackBuffer.Length < count) _frameBackBuffer = new byte[count];
                Buffer.BlockCopy(bgr24Buffer, 0, _frameBackBuffer, 0, count);
                var swap = _frameFrontBuffer;
                _frameFrontBuffer = _frameBackBuffer;
                _frameBackBuffer = swap;
                _frameWidth = width;
                _frameHeight = height;
                _frameStride = stride;
                _frameTimestampMs = timestampMs;
                _frameSequence++;
            }
            RaiseFrameSubmitted();
            return true;
        }

        private sealed class ProviderFrameSink : IPluginCameraFrameSink
        {
            private readonly CameraProviderRegistry _registry;
            private readonly string _cameraKey;
            private readonly long _sessionId;

            public ProviderFrameSink(CameraProviderRegistry registry, string cameraKey, long sessionId)
            {
                _registry = registry;
                _cameraKey = cameraKey;
                _sessionId = sessionId;
            }

            public bool IsActive => _registry.IsSessionActive(_cameraKey, _sessionId);

            public bool Submit(byte[] bgr24Buffer, int width, int height, int stride, long timestampMs = 0L)
            {
                return _registry.SubmitForSession(
                    _cameraKey, _sessionId, bgr24Buffer, width, height, stride, timestampMs);
            }
        }

        public bool TryGetLatestFrameInfo(out int width, out int height, out int stride, out long timestampMs)
        {
            lock (_frameLock)
            {
                width = _frameWidth; height = _frameHeight; stride = _frameStride; timestampMs = _frameTimestampMs;
                return _frameFrontBuffer != null && width > 0 && height > 0;
            }
        }

        public bool RenderLatestFrame(WriteableBitmap target)
        {
            if (target == null) return false;
            lock (_frameLock)
            {
                if (_frameFrontBuffer == null || _frameWidth <= 0 || _frameHeight <= 0
                    || target.PixelWidth != _frameWidth || target.PixelHeight != _frameHeight || target.Format != PixelFormats.Bgr24)
                    return false;
                int required = _frameStride * _frameHeight;
                if (_frameFrontBuffer.Length < required) return false;
                target.WritePixels(new Int32Rect(0, 0, _frameWidth, _frameHeight), _frameFrontBuffer, _frameStride, 0);
                return true;
            }
        }

        public BitmapSource GetLatestFrameBitmapSource()
        {
            lock (_frameLock)
            {
                if (_frameFrontBuffer == null || _frameWidth <= 0 || _frameHeight <= 0) return null;
                int required = _frameStride * _frameHeight;
                if (_frameFrontBuffer.Length < required) return null;
                try
                {
                    var bitmap = BitmapSource.Create(_frameWidth, _frameHeight, 96, 96, PixelFormats.Bgr24, null, _frameFrontBuffer, _frameStride);
                    bitmap.Freeze();
                    return bitmap;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[CameraProvider] 取最近帧失败: {ex.Message}", LogHelper.LogType.Warning);
                    return null;
                }
            }
        }

        public bool TryCopyLatestFrame(out byte[] buffer, out int width, out int height, out int stride)
        {
            buffer = null;
            lock (_frameLock)
            {
                width = _frameWidth; height = _frameHeight; stride = _frameStride;
                if (_frameFrontBuffer == null || width <= 0 || height <= 0) return false;
                int required = _frameStride * _frameHeight;
                if (_frameFrontBuffer.Length < required) return false;
                buffer = new byte[required];
                Buffer.BlockCopy(_frameFrontBuffer, 0, buffer, 0, required);
                return true;
            }
        }

        private void RaiseCamerasChanged()
        {
            var handlers = CamerasChanged;
            if (handlers == null) return;
            foreach (EventHandler handler in handlers.GetInvocationList())
                try { handler(this, EventArgs.Empty); }
                catch (Exception ex) { LogHelper.WriteLogToFile($"[CameraProvider] CamerasChanged 处理异常: {ex.Message}", LogHelper.LogType.Warning); }
        }

        private void RaiseFrameSubmitted()
        {
            var handlers = FrameSubmitted;
            if (handlers == null) return;
            foreach (EventHandler handler in handlers.GetInvocationList())
                try { handler(this, EventArgs.Empty); }
                catch (Exception ex) { LogHelper.WriteLogToFile($"[CameraProvider] FrameSubmitted 处理异常: {ex.Message}", LogHelper.LogType.Warning); }
        }
    }
}