using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using DirectShowLib;
using Ink_Canvas.Helpers;
using WPFMediaKit.DirectShow.MediaPlayers;

namespace InkCanvas.Calibration.Tests
{
    internal static class CameraRawElementSmokeTests
    {
        public static int Run(string[] args)
        {
            string camera = Value(args, "--camera");
            if (string.IsNullOrWhiteSpace(camera))
            {
                DsDevice[] devices =
                    DsDevice.GetDevicesOfCat(DirectShowLib.FilterCategory.VideoInputDevice);
                camera = devices.Length > 0 ? devices[0].Name : null;
            }
            if (string.IsNullOrWhiteSpace(camera))
            {
                Console.WriteLine("camera-element-smoke: no video input device");
                return 2;
            }

            int width = ParseInt(args, "--width", 3840);
            int height = ParseInt(args, "--height", 2160);
            int fps = ParseInt(args, "--fps", 60);
            int seconds = ParseInt(args, "--seconds", 3);
            bool nativeDirect = Array.IndexOf(args, "--native") >= 0;
            var element = new CapturableVideoCaptureElement
            {
                DesiredPixelWidth = width,
                DesiredPixelHeight = height,
                FPS = fps,
                LoadedBehavior = MediaState.Manual
            };

            long frames = 0;
            long frameBytes = 0;
            long directFrames = 0;
            RawVideoPixelFormat format = RawVideoPixelFormat.Unknown;
            int observedWidth = 0;
            int observedHeight = 0;
            int observedStride = 0;
            int firstFrames = 0;
            element.RawVideoFrameAvailable += (_, e) =>
            {
                Interlocked.Increment(ref frames);
                Interlocked.Add(ref frameBytes, e.BufferLength);
                format = e.PixelFormat;
                observedWidth = e.Width;
                observedHeight = e.Height;
                observedStride = e.Stride;
            };
            element.FirstFramePresented += (_, __) =>
                Interlocked.Increment(ref firstFrames);
            if (nativeDirect)
            {
                element.SuppressWpfPreviewUpdate = true;
                element.SetDirectRawFrameConsumer(
                    (buffer, w, h, stride, pixelFormat, topDown, frameId) =>
                    {
                        Interlocked.Increment(ref directFrames);
                        return true;
                    });
            }

            try
            {
                element.VideoCaptureSource = camera;
                ((System.ComponentModel.ISupportInitialize)element).BeginInit();
                element.EndInit();
                element.Play();

                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(Math.Max(1, seconds))
                };
                timer.Tick += (_, __) =>
                {
                    timer.Stop();
                    frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                try { element.Stop(); } catch { }
            }

            Console.WriteLine(
                $"camera-element-smoke: camera={camera} subtype={element.ActiveVideoSubType} " +
                $"decoder={element.ActiveDecoderName} format={format} " +
                $"size={observedWidth}x{observedHeight} stride={observedStride} " +
                $"frames={Interlocked.Read(ref frames)} directFrames={Interlocked.Read(ref directFrames)} " +
                $"firstEvents={firstFrames} " +
                $"bytes={Interlocked.Read(ref frameBytes)}");
            long evidence = nativeDirect
                ? Interlocked.Read(ref directFrames)
                : Interlocked.Read(ref frames);
            return evidence > 0 ? 0 : 1;
        }

        private static string Value(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        private static int ParseInt(string[] args, string name, int fallback)
        {
            return int.TryParse(Value(args, name), out int value) && value > 0
                ? value
                : fallback;
        }
    }
}
