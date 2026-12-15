using System;
using System.Collections.Generic;
using Ink_Canvas.Helpers;
using Ink_Canvas.Plugins;

namespace InkCanvas.Calibration.Tests
{
    internal static class CameraProviderRegistryTests
    {
        public static void RunAll()
        {
            SynchronousFirstFrameIsAccepted();
            UnregisteringAnotherProviderDoesNotStopTheActiveCamera();
            ReplacingProviderStopsOnlyTheOldInstance();
            InvalidFramesAreRejectedAndEventHandlersAreIsolated();
            CanceledStartDoesNotInvokePlugin();
        }

        private static void SynchronousFirstFrameIsAccepted()
        {
            var registry = CameraProviderRegistry.Instance;
            var provider = new TestProvider();
            provider.OnStart = (id, sink) =>
            {
                provider.FirstFrameAccepted = sink.Submit(new byte[12], 2, 2, 6, 123);
                return provider.FirstFrameAccepted;
            };
            try
            {
                registry.Register(provider);
                var camera = registry.Find(provider.ProviderId, "camera");
                Check(camera != null, "provider camera must be registered");
                bool started = registry.TryStartCamera(camera, 0, 0, 0, out string error);
                Check(started, "synchronous first-frame startup should succeed: " + error);
                Check(provider.FirstFrameAccepted, "Submit during StartCamera must be accepted");
                Check(registry.IsActive, "provider should remain active after synchronous Submit");
                Check(registry.TryGetLatestFrameInfo(out int width, out int height, out int stride, out long timestamp),
                    "the synchronous first frame should be cached");
                Check(width == 2 && height == 2 && stride == 6 && timestamp == 123,
                    "cached frame metadata should match the submitted frame");
            }
            finally { registry.UnregisterByProviderId(provider.ProviderId); }
        }

        private static void UnregisteringAnotherProviderDoesNotStopTheActiveCamera()
        {
            var registry = CameraProviderRegistry.Instance;
            var first = new TestProvider();
            var second = new TestProvider();
            try
            {
                registry.Register(first);
                registry.Register(second);
                var active = registry.Find(second.ProviderId, "camera");
                Check(registry.TryStartCamera(active, 0, 0, 0, out string error),
                    "second provider should start: " + error);
                registry.UnregisterByProviderId(first.ProviderId);
                Check(registry.IsActive, "unregistering a different provider must keep the active stream");
                Check(registry.ActiveCameraKey == active.Key, "the second provider must remain active");
                Check(second.StopCount == 0, "the active provider must not receive StopCamera");
                registry.UnregisterByProviderId(second.ProviderId);
                Check(!registry.IsActive, "unregistering the active provider must stop its stream");
                Check(second.StopCount == 1, "the active provider should be stopped exactly once");
            }
            finally
            {
                registry.UnregisterByProviderId(first.ProviderId);
                registry.UnregisterByProviderId(second.ProviderId);
            }
        }

        private static void ReplacingProviderStopsOnlyTheOldInstance()
        {
            var registry = CameraProviderRegistry.Instance;
            string providerId = "camera-provider-tests." + Guid.NewGuid().ToString("N");
            var oldProvider = new TestProvider(providerId);
            var replacement = new TestProvider(providerId);
            IPluginCameraFrameSink oldSink = null;
            IPluginCameraFrameSink replacementSink = null;
            long oldSessionId = 0;
            long replacementSessionId = 0;
            oldProvider.OnStart = (id, sink) => { oldSink = sink; return true; };
            replacement.OnStart = (id, sink) => { replacementSink = sink; return true; };
            try
            {
                registry.Register(oldProvider);
                Check(registry.TryStartCamera(
                    registry.Find(providerId, "camera"), 0, 0, 0, out string error,
                    sessionId => oldSessionId = sessionId),
                    "old provider should start: " + error);
                registry.Register(replacement);
                Check(!registry.IsActive, "replacing a running provider must stop its old stream");
                Check(oldProvider.StopCount == 1, "old provider should be stopped once");
                Check(ReferenceEquals(registry.Find(providerId, "camera").Provider, replacement),
                    "new provider instance should own the registration");

                Check(registry.TryStartCamera(
                    registry.Find(providerId, "camera"), 0, 0, 0, out error,
                    sessionId => replacementSessionId = sessionId),
                    "replacement provider should start: " + error);
                Check(oldSessionId > 0 && replacementSessionId > oldSessionId,
                    "each start must receive a distinct monotonic session id");
                registry.StopActiveCamera(oldSessionId);
                Check(registry.IsSessionActive(replacementSessionId),
                    "stopping an old session id must not stop the replacement session");
                Check(oldSink != null && !oldSink.IsActive,
                    "the old session sink must become inactive when its camera is replaced");
                Check(!oldSink.Submit(new byte[12], 2, 2, 6),
                    "late frames from an old session must be rejected");
                Check(replacementSink != null && replacementSink.Submit(new byte[12], 2, 2, 6),
                    "the replacement session must still accept frames");

                registry.Unregister(oldProvider);
                Check(registry.Find(providerId, "camera") != null,
                    "unregistering a stale provider instance must not remove its replacement");
            }
            finally { registry.UnregisterByProviderId(providerId); }
        }

        private static void CanceledStartDoesNotInvokePlugin()
        {
            var registry = CameraProviderRegistry.Instance;
            var provider = new TestProvider();
            bool startCalled = false;
            provider.OnStart = (id, sink) =>
            {
                startCalled = true;
                return true;
            };
            try
            {
                registry.Register(provider);
                bool started = registry.TryStartCamera(
                    registry.Find(provider.ProviderId, "camera"), 0, 0, 0, out string error,
                    sessionId => throw new OperationCanceledException("test cancellation"));
                Check(!started, "a canceled start request must fail");
                Check(!startCalled, "a canceled start request must not invoke plugin StartCamera");
                Check(!registry.IsActive, "a canceled start request must clear the pending active session");
                Check(provider.StopCount == 0,
                    "a canceled request must not call StopCamera when StartCamera was never invoked");
            }
            finally { registry.UnregisterByProviderId(provider.ProviderId); }
        }

        private static void InvalidFramesAreRejectedAndEventHandlersAreIsolated()
        {
            var registry = CameraProviderRegistry.Instance;
            var provider = new TestProvider();
            EventHandler throwingHandler = (sender, args) => throw new InvalidOperationException("expected test exception");
            int laterHandlerCalls = 0;
            EventHandler laterHandler = (sender, args) => laterHandlerCalls++;
            try
            {
                registry.Register(provider);
                Check(registry.TryStartCamera(registry.Find(provider.ProviderId, "camera"), 0, 0, 0, out string error),
                    "provider should start: " + error);
                registry.FrameSubmitted += throwingHandler;
                registry.FrameSubmitted += laterHandler;
                long sequenceBefore = registry.FrameSequence;
                Check(!registry.Submit(new byte[8], int.MaxValue, 2, int.MaxValue),
                    "overflowing dimensions must be rejected");
                Check(!registry.Submit(new byte[8], 2, 2, 6),
                    "a too-small pixel buffer must be rejected");
                Check(registry.FrameSequence == sequenceBefore,
                    "invalid frames must not advance the frame sequence");
                Check(registry.Submit(new byte[12], 2, 2, 6),
                    "a valid BGR24 frame should be accepted");
                Check(laterHandlerCalls == 1,
                    "one failing event subscriber must not prevent later subscribers from running");
            }
            finally
            {
                registry.FrameSubmitted -= throwingHandler;
                registry.FrameSubmitted -= laterHandler;
                registry.UnregisterByProviderId(provider.ProviderId);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private sealed class TestProvider : IPluginCameraProvider
        {
            public TestProvider() : this("camera-provider-tests." + Guid.NewGuid().ToString("N")) { }
            public TestProvider(string providerId) { ProviderId = providerId; }

            public string ProviderId { get; }
            public int StopCount { get; private set; }
            public bool FirstFrameAccepted { get; set; }
            public Func<string, IPluginCameraFrameSink, bool> OnStart { get; set; }

            public IReadOnlyList<PluginCameraDescriptor> GetCameras() => new[]
            {
                new PluginCameraDescriptor
                {
                    Id = "camera",
                    DisplayName = "Test camera",
                    Capabilities = new List<PluginCameraCapability>
                    {
                        new PluginCameraCapability { Width = 640, Height = 480, FrameRate = 30 }
                    }
                },
                new PluginCameraDescriptor { Id = "CAMERA", DisplayName = "Duplicate camera" }
            };

            public bool StartCamera(string cameraId, IPluginCameraFrameSink sink) =>
                OnStart?.Invoke(cameraId, sink) ?? true;
            public void StopCamera(string cameraId) => StopCount++;
            public bool SetCameraFormat(string cameraId, int width, int height, int frameRate) => true;
        }
    }
}
