using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using DirectShowLib;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace InkCanvas.Calibration.Tests
{
    public static class CameraPipelineBenchmarkTests
    {
        private static readonly Guid[] MjpegDecoderProfiles =
        {
            new Guid("725cb506-0c29-43c4-9440-8e9397903a04"), // D3D11_DECODER_PROFILE_MJPEG_VLD_420
            new Guid("5b77b9cd-1a35-4c30-9fd8-ef4b60c035dd"), // D3D11_DECODER_PROFILE_MJPEG_VLD_422
            new Guid("d95161f9-0d44-47e6-bcf5-1bfbfb268f97"), // D3D11_DECODER_PROFILE_MJPEG_VLD_444
            new Guid("c91748d5-fd18-4aca-9db3-3a6634ab547d"), // D3D11_DECODER_PROFILE_MJPEG_VLD_4444
            new Guid("33fcfe41-de46-4a49-861b-ac71110649d5"), // NVIDIA MJPEG
            new Guid("d1c20509-ae7b-4e72-ae3b-49f88d58992f")  // AMD MJPEG
        };

        private static readonly Format[] DecoderOutputFormats =
        {
            Format.NV12,
            Format.P010,
            Format.YUY2,
            Format.B8G8R8A8_UNorm
        };

        private static readonly Format[] VideoProcessorFormats =
        {
            Format.NV12,
            Format.P010,
            Format.YUY2,
            Format.B8G8R8A8_UNorm,
            Format.B8G8R8X8_UNorm
        };
        private const long MaxAutoSyntheticPixels = 4096L * 2160L;
        private const int MaxAutoSyntheticDimension = 4096;
        private static bool _forceManualExposure;

        public static bool TryDispatch(string[] args, out int exitCode)
        {
            exitCode = 0;
            if (Array.IndexOf(args, "--camera-pipeline-benchmark") < 0)
                return false;

            try
            {
                Run(args);
                return true;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                exitCode = 1;
                return true;
            }
        }

        public static void RunStandalone(string[] args)
        {
            Run(args);
        }

        private static void Run(string[] args)
        {
            int? requestedWidth = ParseOptionalIntArgument(args, "--width");
            int? requestedHeight = ParseOptionalIntArgument(args, "--height");
            double? requestedFps = ParseOptionalDoubleArgument(args, "--fps");
            int width = requestedWidth ?? 3840;
            int height = requestedHeight ?? 2160;
            double fps = requestedFps ?? 60d;
            int seconds = ParseIntArgument(args, "--seconds", 5);
            string mode = ArgumentValue(args, "--mode") ?? "probe";
            _forceManualExposure =
                Array.IndexOf(args, "--auto-exposure") < 0;

            if (string.Equals(mode, "synthetic", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "synthetic-matrix", StringComparison.OrdinalIgnoreCase))
            {
                SyntheticVideoPipelineBenchmark.Run(args);
                return;
            }
            if (string.Equals(mode, "full", StringComparison.OrdinalIgnoreCase))
            {
                RunFullSuite(
                    args,
                    requestedWidth,
                    requestedHeight,
                    requestedFps,
                    seconds);
                return;
            }

            string camera = ArgumentValue(args, "--camera");
            if (string.IsNullOrWhiteSpace(camera)
                || string.Equals(camera, "auto", StringComparison.OrdinalIgnoreCase))
            {
                camera = AutoSelectCamera();
            }

            ProbeD3D11Video();
            ProbeMediaFoundationMjpeg();
            Console.WriteLine();
            HashSet<string> advertised = string.IsNullOrWhiteSpace(camera)
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : EnumerateDirectShowFormats(camera);
            Console.WriteLine();

            if (string.Equals(mode, "probe", StringComparison.OrdinalIgnoreCase))
                return;
            if (string.IsNullOrWhiteSpace(camera))
            {
                Console.WriteLine("No DirectShow camera selected; skipping capture matrix.");
                return;
            }

            string[] modes = mode == "matrix"
                ? new[]
                {
                    "samplecb-noop",
                    "samplecb-copy",
                    "buffercb-noop",
                    "buffercb-copy"
                }
                : new[] { mode };
            string[] formats = ArgumentValue(args, "--format") is { } requestedFormat
                ? new[] { requestedFormat }
                : GetCaptureFormats(advertised);

            foreach (string formatName in formats)
            {
                Guid? subtype = ParseSubtype(formatName);
                if (subtype == null)
                    continue;

                foreach (string captureMode in modes)
                {
                    RunCapture(camera, width, height, fps, subtype.Value,
                        formatName, captureMode, seconds);
                }
            }
        }

        private static void RunFullSuite(
            string[] args,
            int? requestedWidth,
            int? requestedHeight,
            double? requestedFps,
            int seconds)
        {
            ProbeD3D11Video();
            ProbeMediaFoundationMjpeg();
            Console.WriteLine();

            string requestedCamera = ArgumentValue(args, "--camera");
            List<string> cameras = GetRealCameraNames();
            if (!string.IsNullOrWhiteSpace(requestedCamera)
                && !string.Equals(requestedCamera, "all", StringComparison.OrdinalIgnoreCase))
            {
                cameras = string.Equals(
                    requestedCamera, "auto", StringComparison.OrdinalIgnoreCase)
                    ? cameras.Take(1).ToList()
                    : new List<string> { requestedCamera };
            }

            var cameraTopModes =
                new List<(string Camera, CameraFormatCapability Mode)>();
            var cameraMaxFrames =
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int captureSeconds = Math.Clamp(seconds, 2, 3);
            string formatFilter = ArgumentValue(args, "--format");
            foreach (string camera in cameras)
            {
                List<CameraFormatCapability> capabilities =
                    EnumerateDirectShowCapabilities(camera);
                if (capabilities.Count == 0)
                    continue;
                Console.WriteLine();
                if (!string.IsNullOrWhiteSpace(formatFilter))
                {
                    capabilities = capabilities
                        .Where(c => string.Equals(
                            c.FormatName, formatFilter,
                            StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }

                CameraFormatCapability topMode = capabilities
                    .Where(c => c.Width > 0 && c.Height > 0
                        && c.Fps > 0 && double.IsFinite(c.Fps))
                    .OrderByDescending(c => (long)c.Width * c.Height)
                    .ThenByDescending(c => c.Fps)
                    .FirstOrDefault();
                if (topMode != null)
                {
                    cameraTopModes.Add((camera, topMode));
                }

                int maxFrames = 0;
                foreach (CameraFormatCapability capability in capabilities)
                {
                    CaptureStats stats = RunCapture(
                        camera,
                        capability.Width,
                        capability.Height,
                        capability.Fps,
                        capability.SubType,
                        capability.FormatName,
                        "samplecb-noop",
                        captureSeconds);
                    if (stats != null)
                    {
                        maxFrames = (int)Math.Min(
                            int.MaxValue,
                            Math.Max(maxFrames, stats.Frames));
                    }
                }
                cameraMaxFrames[camera] = maxFrames;

                CameraFormatCapability heaviest = capabilities
                    .OrderByDescending(c => (double)c.Width * c.Height * c.Fps)
                    .ThenByDescending(c => c.FormatName == "YUY2")
                    .FirstOrDefault();
                if (heaviest != null)
                {
                    RunCapture(
                        camera,
                        heaviest.Width,
                        heaviest.Height,
                        heaviest.Fps,
                        heaviest.SubType,
                        heaviest.FormatName,
                        "samplecb-copy",
                        captureSeconds);
                    RunCapture(
                        camera,
                        heaviest.Width,
                        heaviest.Height,
                        heaviest.Fps,
                        heaviest.SubType,
                        heaviest.FormatName,
                        "buffercb-copy",
                        captureSeconds);
                }
            }

            if (Array.IndexOf(args, "--camera-only") >= 0)
                return;

            bool hasExplicitTarget = requestedWidth.HasValue
                || requestedHeight.HasValue
                || requestedFps.HasValue;
            var presentationTargets = new List<PresentationTarget>();
            if (hasExplicitTarget)
            {
                (string Camera, CameraFormatCapability Mode) singleCameraMode =
                    cameraTopModes.Count == 1
                        ? cameraTopModes[0]
                        : default;
                int presentationWidth =
                    requestedWidth ?? singleCameraMode.Mode?.Width ?? 3840;
                int presentationHeight =
                    requestedHeight ?? singleCameraMode.Mode?.Height ?? 2160;
                double presentationFps =
                    requestedFps ?? singleCameraMode.Mode?.Fps ?? 60d;
                string targetSource = "explicit --width/--height/--fps";
                if (singleCameraMode.Mode != null
                    && (!requestedWidth.HasValue
                        || !requestedHeight.HasValue
                        || !requestedFps.HasValue))
                {
                    targetSource +=
                        $" + camera-top \"{singleCameraMode.Camera}\"";
                }
                presentationTargets.Add(new PresentationTarget(
                    presentationWidth,
                    presentationHeight,
                    presentationFps,
                    targetSource));
            }
            else
            {
                presentationTargets.Add(new PresentationTarget(
                    3840, 2160, 60d, "baseline 4K60"));
                foreach (var (camera, mode) in cameraTopModes)
                {
                    if (mode.Width > MaxAutoSyntheticDimension
                        || mode.Height > MaxAutoSyntheticDimension
                        || (long)mode.Width * mode.Height > MaxAutoSyntheticPixels)
                    {
                        Console.WriteLine();
                        Console.WriteLine(
                            $"  [skip GPU target] camera-top \"{camera}\" " +
                            $"{mode.Width}x{mode.Height}@{mode.Fps:F3} exceeds the " +
                            "automatic 4K matrix limit; all capture modes for this " +
                            "camera were still tested.");
                        continue;
                    }

                    cameraMaxFrames.TryGetValue(camera, out int maxFrames);
                    if (maxFrames < 2)
                    {
                        Console.WriteLine();
                        Console.WriteLine(
                            $"  [skip GPU target] camera-top \"{camera}\" " +
                            $"delivered at most {maxFrames} frame(s) during capture; " +
                            "treated as inactive.");
                        continue;
                    }

                    PresentationTarget existing = presentationTargets
                        .FirstOrDefault(t => t.Matches(
                            mode.Width, mode.Height, mode.Fps));
                    if (existing != null)
                    {
                        existing.AddCameraTop(camera, mode.FormatName);
                        continue;
                    }

                    var target = new PresentationTarget(
                        mode.Width,
                        mode.Height,
                        mode.Fps,
                        "camera-top");
                    target.AddCameraTop(camera, mode.FormatName);
                    presentationTargets.Add(target);
                }
            }

            string syntheticVariant =
                ArgumentValue(args, "--variant") ?? "all";
            int synthSeconds = Math.Clamp(seconds, 2, 3);
            string commonSeconds = synthSeconds.ToString(CultureInfo.InvariantCulture);

            foreach (PresentationTarget target in presentationTargets)
            {
                string targetDimensions =
                    $"{target.Width}x{target.Height}@";
                string targetFpsText = target.Fps.ToString(
                    "0.###", CultureInfo.InvariantCulture);
                string widthText =
                    target.Width.ToString(CultureInfo.InvariantCulture);
                string heightText =
                    target.Height.ToString(CultureInfo.InvariantCulture);

                Console.WriteLine();
                Console.WriteLine(
                    $"== presentation target: {targetDimensions}{targetFpsText} fps " +
                    $"({target.Description}) ==");
                Console.WriteLine(
                    $"== synthetic presentation matrix: " +
                    $"{targetDimensions}{targetFpsText} fps " +
                    $"variants={syntheticVariant} ==");
                if (Environment.OSVersion.Version >= new Version(6, 2))
                {
                    SyntheticVideoPipelineBenchmark.Run(new[]
                    {
                        "--mode", "synthetic",
                        "--presenter", "dcomp",
                        "--variant", syntheticVariant,
                        "--feature-level", "auto",
                        "--width", widthText,
                        "--height", heightText,
                        "--fps", targetFpsText,
                        "--seconds", commonSeconds
                    });
                    SyntheticVideoPipelineBenchmark.Run(new[]
                    {
                        "--mode", "synthetic",
                        "--presenter", "hwnd",
                        "--variant", syntheticVariant,
                        "--feature-level", "auto",
                        "--width", widthText,
                        "--height", heightText,
                        "--fps", targetFpsText,
                        "--seconds", commonSeconds
                    });
                }
                else
                {
                    SyntheticVideoPipelineBenchmark.Run(new[]
                    {
                        "--mode", "synthetic",
                        "--presenter", "hwnd",
                        "--variant", syntheticVariant,
                        "--feature-level", "auto",
                        "--width", widthText,
                        "--height", heightText,
                        "--fps", targetFpsText,
                        "--seconds", commonSeconds
                    });
                }

                SyntheticVideoPipelineBenchmark.Run(new[]
                {
                    "--mode", "synthetic",
                    "--presenter", "hwnd",
                    "--variant", syntheticVariant,
                    "--feature-level", "10",
                    "--width", widthText,
                    "--height", heightText,
                    "--fps", targetFpsText,
                    "--seconds", commonSeconds
                });
            }
        }

        private static string AutoSelectCamera()
        {
            return GetRealCameraNames().FirstOrDefault();
        }

        private static List<string> GetRealCameraNames()
        {
            DsDevice[] devices = DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice);
            Console.WriteLine("== DirectShow video devices ==");
            foreach (DsDevice device in devices)
                Console.WriteLine("  " + device.Name);
            return devices.Select(d => d.Name).ToList();
        }

        private static string[] GetCaptureFormats(HashSet<string> advertised)
        {
            string[] order = { "YUY2", "MJPG", "RGB24", "RGB32" };
            var selected = new List<string>();
            foreach (string format in order)
            {
                if (advertised == null || advertised.Count == 0
                    || advertised.Contains(format))
                {
                    selected.Add(format);
                }
            }
            return selected.Count == 0 ? new[] { "YUY2", "RGB32" } : selected.ToArray();
        }

        private static void ProbeD3D11Video()
        {
            Console.WriteLine("== D3D11 video capabilities ==");
            FeatureLevel[] levels =
            {
                FeatureLevel.Level_11_1,
                FeatureLevel.Level_11_0,
                FeatureLevel.Level_10_1,
                FeatureLevel.Level_10_0
            };
            Result hr = Vortice.Direct3D11.D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                levels,
                out ID3D11Device device,
                out _,
                out ID3D11DeviceContext context);
            if (hr.Failure)
            {
                hr = Vortice.Direct3D11.D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    levels.Skip(1).ToArray(),
                    out device,
                    out _,
                    out context);
            }
            if (hr.Failure || device == null || context == null)
            {
                Console.WriteLine($"  D3D11 device creation failed: 0x{hr.Code:X8}");
                return;
            }

            using (device)
            using (context)
            {
                try
                {
                    using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
                    using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
                    AdapterDescription desc = adapter.Description;
                    Console.WriteLine(
                        $"  adapter={desc.Description.TrimEnd('\0')} " +
                        $"featureLevel={device.FeatureLevel} " +
                        $"vendor=0x{desc.VendorId:X4} device=0x{desc.DeviceId:X4}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  adapter probe failed: " + ex.Message);
                }

                try
                {
                    using ID3D11VideoDevice videoDevice =
                        device.QueryInterface<ID3D11VideoDevice>();
                    Console.WriteLine(
                        $"  videoDecoderProfiles={videoDevice.VideoDecoderProfileCount}");
                    for (uint i = 0; i < videoDevice.VideoDecoderProfileCount; i++)
                    {
                        Guid profile = videoDevice.GetVideoDecoderProfile(i);
                        string tag = MjpegDecoderProfiles.Contains(profile) ? " [MJPEG]" : string.Empty;
                        var supported = new List<string>();
                        foreach (Format outputFormat in DecoderOutputFormats)
                        {
                            try
                            {
                                Result check = videoDevice.CheckVideoDecoderFormat(
                                    profile, outputFormat, out RawBool ok);
                                if (check.Success && ok)
                                    supported.Add(outputFormat.ToString());
                            }
                            catch
                            {
                                // Some drivers reject unsupported profiles instead of returning FALSE.
                            }
                        }
                        Console.WriteLine(
                            $"    profile[{i}]={profile:D}{tag} outputs=[{string.Join(", ", supported)}]");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  ID3D11VideoDevice unavailable: " + ex.Message);
                }

                try
                {
                    using ID3D11VideoDevice videoDevice =
                        device.QueryInterface<ID3D11VideoDevice>();
                    var content = new VideoProcessorContentDescription
                    {
                        InputFrameFormat = VideoFrameFormat.Progressive,
                        InputFrameRate = new Rational(60, 1),
                        InputWidth = 3840,
                        InputHeight = 2160,
                        OutputFrameRate = new Rational(60, 1),
                        OutputWidth = 3840,
                        OutputHeight = 2160,
                        Usage = VideoUsage.PlaybackNormal
                    };
                    using ID3D11VideoProcessorEnumerator enumerator =
                        videoDevice.CreateVideoProcessorEnumerator(content);
                    var formats = new List<string>();
                    foreach (Format format in VideoProcessorFormats)
                    {
                        try
                        {
                            VideoProcessorFormatSupport support =
                                enumerator.CheckVideoProcessorFormat(format);
                            if ((support & VideoProcessorFormatSupport.Input) != 0)
                                formats.Add(format.ToString());
                        }
                        catch
                        {
                            // Treat driver rejection as unsupported.
                        }
                    }
                    VideoProcessorCaps caps = enumerator.VideoProcessorCaps;
                    Console.WriteLine(
                        $"  videoProcessorInputs=[{string.Join(", ", formats)}] " +
                        $"deviceCaps=0x{(uint)caps.DeviceCaps:X} " +
                        $"featureCaps=0x{(uint)caps.FeatureCaps:X}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  video processor unavailable: " + ex.Message);
                }
            }
        }

        private static void ProbeMediaFoundationMjpeg()
        {
            Console.WriteLine();
            Console.WriteLine("== Media Foundation MJPEG decoder MFTs ==");
            int coHr = CoInitializeEx(IntPtr.Zero, 0);
            bool shouldUninitializeCom = coHr >= 0;
            const uint mfVersion = 0x00020070;
            int hr = MFStartup(mfVersion, 0);
            if (hr < 0)
            {
                Console.WriteLine($"  MFStartup failed: 0x{hr:X8}");
                if (shouldUninitializeCom)
                    CoUninitialize();
                return;
            }

            IntPtr activateArray = IntPtr.Zero;
            ID3D11Device handshakeDevice = null;
            ID3D11DeviceContext handshakeContext = null;
            IntPtr deviceManager = IntPtr.Zero;
            try
            {
                if (TryCreateHandshakeD3DDevice(
                        out handshakeDevice, out handshakeContext))
                {
                    try
                    {
                        int managerHr = MFCreateDXGIDeviceManager(
                            out uint resetToken, out deviceManager);
                        if (managerHr >= 0 && deviceManager != IntPtr.Zero)
                        {
                            int resetHr = GetComResetDevice(deviceManager)(
                                deviceManager,
                                handshakeDevice.NativePointer,
                                resetToken);
                            if (resetHr < 0)
                            {
                                Console.WriteLine(
                                    $"  D3D11 device manager ResetDevice failed: 0x{resetHr:X8}");
                                ReleaseComPointer(deviceManager);
                                deviceManager = IntPtr.Zero;
                            }
                        }
                        else
                        {
                            Console.WriteLine(
                                $"  MFCreateDXGIDeviceManager failed: 0x{managerHr:X8}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(
                            "  D3D11 device manager unavailable: " + ex.Message);
                    }
                }
                Console.WriteLine(
                    $"  d3d11DeviceManager={(deviceManager != IntPtr.Zero ? "ready" : "unavailable")}");

                Guid category = MftCategoryVideoDecoder;
                hr = MFTEnumEx(
                    ref category,
                    0x3F, // MFT_ENUM_FLAG_ALL
                    IntPtr.Zero,
                    IntPtr.Zero,
                    out activateArray,
                    out uint count);
                if (hr < 0 || activateArray == IntPtr.Zero)
                {
                    Console.WriteLine($"  MFTEnumEx failed: 0x{hr:X8}");
                    return;
                }

                int jpegCandidates = 0;
                int d3d11Candidates = 0;
                for (uint i = 0; i < count; i++)
                {
                    IntPtr activate = Marshal.ReadIntPtr(
                        activateArray, checked((int)i * IntPtr.Size));
                    if (activate == IntPtr.Zero)
                        continue;
                    try
                    {
                        string name = GetComAttributeString(
                            activate, MftFriendlyNameAttribute);
                        if (string.IsNullOrEmpty(name)
                            || (name.IndexOf("MJPEG", StringComparison.OrdinalIgnoreCase) < 0
                                && name.IndexOf("JPEG", StringComparison.OrdinalIgnoreCase) < 0))
                        {
                            continue;
                        }

                        jpegCandidates++;
                        uint d3d11Aware = 0;
                        uint isAsync = 0;
                        TryGetComAttributeUInt32(
                            activate, MfSaD3D11Aware, out d3d11Aware);
                        TryGetComAttributeUInt32(
                            activate, MfTransformAsync, out isAsync);
                        if (d3d11Aware != 0)
                            d3d11Candidates++;
                        Console.WriteLine(
                            $"  MFT={name} d3d11Aware={d3d11Aware} async={isAsync} " +
                            ProbeTransformD3D11Handshake(activate, deviceManager));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("  MFT probe entry failed: " + ex.Message);
                    }
                    finally
                    {
                        ReleaseComPointer(activate);
                    }
                }

                Console.WriteLine(
                    $"  jpegMftCount={jpegCandidates} d3d11AwareJpegCount={d3d11Candidates} " +
                    $"hardwareMjpegCandidate={(d3d11Candidates > 0 ? "yes" : "no")}");
            }
            finally
            {
                if (activateArray != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(activateArray);
                ReleaseComPointer(deviceManager);
                handshakeContext?.Dispose();
                handshakeDevice?.Dispose();
                MFShutdown();
                if (shouldUninitializeCom)
                    CoUninitialize();
            }
        }

        private static bool TryCreateHandshakeD3DDevice(
            out ID3D11Device device,
            out ID3D11DeviceContext context)
        {
            FeatureLevel[] levels =
            {
                FeatureLevel.Level_11_1,
                FeatureLevel.Level_11_0,
                FeatureLevel.Level_10_1,
                FeatureLevel.Level_10_0
            };
            Result hr = Vortice.Direct3D11.D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                levels,
                out device,
                out _,
                out context);
            if (hr.Failure)
            {
                hr = Vortice.Direct3D11.D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    levels.Skip(1).ToArray(),
                    out device,
                    out _,
                    out context);
            }
            if (hr.Success && device != null && context != null)
                return true;
            context?.Dispose();
            device?.Dispose();
            context = null;
            device = null;
            return false;
        }

        private static string ProbeTransformD3D11Handshake(
            IntPtr activate,
            IntPtr deviceManager)
        {
            if (deviceManager == IntPtr.Zero)
                return "d3d11Handshake=unavailable";
            IntPtr transform = IntPtr.Zero;
            IntPtr attributes = IntPtr.Zero;
            try
            {
                Guid iidTransform = MftTransformIid;
                int hr = GetComActivateObject(activate)(
                    activate, ref iidTransform, out transform);
                if (hr < 0 || transform == IntPtr.Zero)
                    return $"d3d11Handshake=activate-0x{hr:X8}";

                hr = GetComGetAttributes(transform)(transform, out attributes);
                if (hr >= 0 && attributes != IntPtr.Zero)
                {
                    Guid unlock = MfTransformAsyncUnlock;
                    GetComSetUInt32(attributes)(attributes, ref unlock, 1);
                    ReleaseComPointer(attributes);
                    attributes = IntPtr.Zero;
                }

                int messageHr = GetComProcessMessage(transform)(
                    transform,
                    2, // MFT_MESSAGE_SET_D3D_MANAGER
                    (UIntPtr)deviceManager);
                return messageHr >= 0
                    ? $"d3d11Handshake=ok(0x{messageHr:X8})"
                    : $"d3d11Handshake=failed(0x{messageHr:X8})";
            }
            catch (Exception ex)
            {
                return "d3d11Handshake=exception:" + ex.Message;
            }
            finally
            {
                ReleaseComPointer(attributes);
                ReleaseComPointer(transform);
            }
        }

        private static string GetComAttributeString(IntPtr comObject, Guid key)
        {
            IntPtr value = IntPtr.Zero;
            try
            {
                int hr = GetComGetAllocatedString(comObject)(comObject, ref key, out value, out _);
                return hr >= 0 && value != IntPtr.Zero
                    ? Marshal.PtrToStringUni(value)
                    : null;
            }
            finally
            {
                if (value != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(value);
            }
        }

        private static bool TryGetComAttributeUInt32(
            IntPtr comObject,
            Guid key,
            out uint value)
        {
            return GetComGetUInt32(comObject)(comObject, ref key, out value) >= 0;
        }

        private static ComGetUInt32Delegate GetComGetUInt32(IntPtr comObject)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObject);
            IntPtr function = Marshal.ReadIntPtr(vtbl, 7 * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<ComGetUInt32Delegate>(function);
        }

        private static ComGetAllocatedStringDelegate GetComGetAllocatedString(
            IntPtr comObject)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObject);
            IntPtr function = Marshal.ReadIntPtr(vtbl, 13 * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<ComGetAllocatedStringDelegate>(
                function);
        }

        private static void ReleaseComPointer(IntPtr comObject)
        {
            if (comObject == IntPtr.Zero)
                return;
            try
            {
                IntPtr vtbl = Marshal.ReadIntPtr(comObject);
                IntPtr function = Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size);
                var release = Marshal.GetDelegateForFunctionPointer<ComReleaseDelegate>(
                    function);
                release(comObject);
            }
            catch
            {
            }
        }

        private static HashSet<string> EnumerateDirectShowFormats(string cameraName)
        {
            List<CameraFormatCapability> capabilities =
                EnumerateDirectShowCapabilities(cameraName);
            return new HashSet<string>(
                capabilities.Select(c => c.FormatName),
                StringComparer.OrdinalIgnoreCase);
        }

        private static List<CameraFormatCapability> EnumerateDirectShowCapabilities(
            string cameraName)
        {
            var capabilities = new List<CameraFormatCapability>();
            Console.WriteLine($"== DirectShow formats: {cameraName} ==");
            var device = DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice)
                .FirstOrDefault(d => string.Equals(
                    d.Name, cameraName, StringComparison.OrdinalIgnoreCase));
            if (device == null)
            {
                Console.WriteLine("  camera not found");
                return capabilities;
            }

            IGraphBuilder graph = null;
            IBaseFilter capture = null;
            try
            {
                graph = (IGraphBuilder)new FilterGraphNoThread();
                int addHr = ((IFilterGraph2)graph).AddSourceFilterForMoniker(
                    device.Mon, null, device.Name, out capture);
                if (addHr < 0)
                {
                    Console.WriteLine($"  AddSourceFilterForMoniker failed: 0x{addHr:X8}");
                    return capabilities;
                }

                var config = GetStreamConfig(graph, capture);
                if (config == null)
                {
                    Console.WriteLine("  IAMStreamConfig unavailable");
                    return capabilities;
                }

                int hr = config.GetNumberOfCapabilities(out int count, out int size);
                if (hr < 0 || count <= 0)
                {
                    Console.WriteLine($"  GetNumberOfCapabilities failed: 0x{hr:X8}");
                    return capabilities;
                }

                IntPtr caps = Marshal.AllocHGlobal(size);
                try
                {
                    var unique = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < count; i++)
                    {
                        AMMediaType media = null;
                        try
                        {
                            hr = config.GetStreamCaps(i, out media, caps);
                            if (hr < 0 || media == null)
                                continue;
                            FormatInfo info = ReadFormatInfo(media);
                            string formatName = FormatName(media.subType);
                            var fpsCandidates = new List<double> { info.Fps };
                            string rangeText = string.Empty;
                            if (TryReadFrameIntervalRange(
                                    caps,
                                    size,
                                    out long minInterval,
                                    out long maxInterval))
                            {
                                double highFps = 10_000_000d / minInterval;
                                double lowFps = 10_000_000d / maxInterval;
                                fpsCandidates.Add(highFps);
                                fpsCandidates.Add(lowFps);
                                rangeText =
                                    $" rangeFps=[{lowFps:F3},{highFps:F3}]";
                            }

                            foreach (double candidateFps in fpsCandidates
                                         .Where(f => f > 0 && double.IsFinite(f))
                                         .Select(f => Math.Round(f, 3))
                                         .Distinct())
                            {
                                string key = string.Create(
                                    CultureInfo.InvariantCulture,
                                    $"{media.subType}|{info.Width}|{info.Height}|" +
                                    $"{candidateFps:F3}|{info.Stride}|{info.TopDown}");
                                if (!unique.Add(key))
                                    continue;
                                capabilities.Add(new CameraFormatCapability
                                {
                                    SubType = media.subType,
                                    FormatName = formatName,
                                    Width = info.Width,
                                    Height = info.Height,
                                    Fps = candidateFps,
                                    Stride = info.Stride,
                                    TopDown = info.TopDown
                                });
                                Console.WriteLine(
                                    $"  {formatName,-8} " +
                                    $"{info.Width,-5}x{info.Height,-5} " +
                                    $"{candidateFps,-8:F3} fps stride={info.Stride} " +
                                    $"topDown={info.TopDown}{rangeText}");
                            }
                        }
                        finally
                        {
                            if (media != null)
                                DsUtils.FreeAMMediaType(media);
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(caps);
                }
            }
            finally
            {
                ReleaseCom(null, graph, capture);
            }
            Console.WriteLine($"  enumeratedModes={capabilities.Count}");
            return capabilities;
        }

        private static CaptureStats RunCapture(
            string cameraName,
            int requestedWidth,
            int requestedHeight,
            double requestedFps,
            Guid subtype,
            string formatName,
            string mode,
            int seconds)
        {
            CaptureStats result = null;
            Console.WriteLine(
                $"== capture: camera={cameraName} target={requestedWidth}x{requestedHeight}@" +
                $"{requestedFps:F3} format={formatName} mode={mode} ==");
            using (var session = DirectShowCaptureSession.TryCreate(
                cameraName,
                requestedWidth,
                requestedHeight,
                requestedFps,
                subtype,
                mode.StartsWith("buffercb", StringComparison.OrdinalIgnoreCase),
                mode.EndsWith("-copy", StringComparison.OrdinalIgnoreCase),
                _forceManualExposure))
            {
                if (session == null)
                {
                    Console.WriteLine("  capture graph failed");
                    Console.WriteLine(
                        $"  RESULT camera=\"{cameraName}\" format={formatName} " +
                        $"mode={mode} requested={requestedWidth}x{requestedHeight}@" +
                        $"{requestedFps:F3} status=failed");
                    return null;
                }

                Console.WriteLine(
                    $"  negotiated={session.Width}x{session.Height} " +
                    $"{session.Fps:F3} fps subtype={FormatName(session.NegotiatedSubtype)} " +
                    $"stride={session.Stride} ringCapacity={session.BufferBytes} bytes");
                Console.WriteLine("  " + session.ExposureDescription);
                session.Start();
                Thread.Sleep(TimeSpan.FromSeconds(Math.Max(1, seconds)));
                CaptureStats stats = session.StopAndSnapshot();
                result = stats;
                Console.WriteLine(
                    $"  frames={stats.Frames} elapsed={stats.ElapsedMs:F1} ms " +
                    $"startup={stats.StartupMs:F1} ms " +
                    $"active={stats.ActiveSpanMs:F1} ms " +
                    $"delivered={stats.DeliveredFps:F2} fps " +
                    $"steady={stats.ActiveFps:F2} fps");
                Console.WriteLine(
                    $"  interval ms p50={stats.P50IntervalMs:F2} " +
                    $"p95={stats.P95IntervalMs:F2} p99={stats.P99IntervalMs:F2} " +
                    $"max={stats.MaxIntervalMs:F2}");
                Console.WriteLine(
                    $"  callback ms p50={stats.P50CallbackMs:F3} " +
                    $"p95={stats.P95CallbackMs:F3} p99={stats.P99CallbackMs:F3} " +
                    $"max={stats.MaxCallbackMs:F3} " +
                    $"copied={stats.CopiedBytes / (1024d * 1024d):F1} MiB " +
                    $"bandwidth={stats.CopyMiBps:F1} MiB/s");
                Console.WriteLine(
                    $"  sample-time mismatches={stats.NonMonotonicTimestamps} " +
                    $"discontinuities={stats.Discontinuities}");
                Console.WriteLine(
                    $"  RESULT camera=\"{cameraName}\" format={FormatName(session.NegotiatedSubtype)} " +
                    $"mode={mode} requested={requestedWidth}x{requestedHeight}@" +
                    $"{requestedFps:F3} negotiated={session.Width}x{session.Height}@" +
                    $"{session.Fps:F3} delivered={stats.DeliveredFps:F2} " +
                    $"steady={stats.ActiveFps:F2} " +
                    $"startupMs={stats.StartupMs:F1} " +
                    $"intervalP95={stats.P95IntervalMs:F2} " +
                    $"callbackP95={stats.P95CallbackMs:F3} " +
                    $"copyBandwidthMiBs={stats.CopyMiBps:F1}");
            }
            Thread.Sleep(150);
            return result;
        }

        private static string ArgumentValue(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0 || index + 1 >= args.Length)
                return null;
            return args[index + 1];
        }

        private static int ParseIntArgument(string[] args, string name, int fallback)
        {
            return ParseOptionalIntArgument(args, name) ?? fallback;
        }

        private static int? ParseOptionalIntArgument(string[] args, string name)
        {
            string value = ArgumentValue(args, name);
            return int.TryParse(
                       value,
                       NumberStyles.Integer,
                       CultureInfo.InvariantCulture,
                       out int parsed)
                   && parsed > 0
                ? parsed
                : null;
        }

        private static double? ParseOptionalDoubleArgument(
            string[] args,
            string name)
        {
            string value = ArgumentValue(args, name);
            return double.TryParse(
                       value,
                       NumberStyles.Float,
                       CultureInfo.InvariantCulture,
                       out double parsed)
                   && parsed > 0
                   && double.IsFinite(parsed)
                ? parsed
                : null;
        }

        private static Guid? ParseSubtype(string name)
        {
            switch (name.ToUpperInvariant())
            {
                case "YUY2":
                case "YUYV":
                    return MediaSubType.YUY2;
                case "UYVY":
                    return MediaSubType.UYVY;
                case "YVYU":
                    return MediaSubType.YVYU;
                case "RGB24":
                case "BGR24":
                    return MediaSubType.RGB24;
                case "RGB32":
                case "BGRX":
                case "BGRA":
                    return MediaSubType.RGB32;
                case "MJPG":
                case "MJPEG":
                    return MediaSubType.MJPG;
                case "NV12":
                    return MediaSubType.NV12;
                default:
                    return null;
            }
        }

        private static IAMStreamConfig GetStreamConfig(
            IGraphBuilder graph,
            IBaseFilter capture)
        {
            var builder = (ICaptureGraphBuilder2)new CaptureGraphBuilder2();
            try
            {
                builder.SetFiltergraph(graph);
                int hr = builder.FindInterface(
                    PinCategory.Capture,
                    MediaType.Video,
                    capture,
                    typeof(IAMStreamConfig).GUID,
                    out object result);
                return hr >= 0 ? result as IAMStreamConfig : null;
            }
            finally
            {
                Marshal.ReleaseComObject(builder);
            }
        }

        private static FormatInfo ReadFormatInfo(AMMediaType media)
        {
            if (media.formatPtr == IntPtr.Zero)
                return default;

            long avgTimePerFrame;
            BitmapInfoHeader header;
            if (media.formatType == FormatType.VideoInfo2)
            {
                var video = Marshal.PtrToStructure<VideoInfoHeader2>(media.formatPtr);
                avgTimePerFrame = video.AvgTimePerFrame;
                header = video.BmiHeader;
            }
            else
            {
                var video = Marshal.PtrToStructure<VideoInfoHeader>(media.formatPtr);
                avgTimePerFrame = video.AvgTimePerFrame;
                header = video.BmiHeader;
            }

            int width = header.Width;
            int height = Math.Abs(header.Height);
            int stride = CalculateStride(media.subType, width, header.BitCount);
            double fps = avgTimePerFrame > 0
                ? 10_000_000d / avgTimePerFrame
                : 0d;
            return new FormatInfo
            {
                Width = width,
                Height = height,
                Stride = stride,
                Fps = fps,
                TopDown = header.Height < 0
            };
        }

        private static bool TryReadFrameIntervalRange(
            IntPtr caps,
            int size,
            out long minInterval,
            out long maxInterval)
        {
            minInterval = 0;
            maxInterval = 0;
            if (caps == IntPtr.Zero || size <= 0)
                return false;

            const long minReasonable = 10_000;
            const long maxReasonable = 100_000_000;
            try
            {
                if (size != Marshal.SizeOf<VideoStreamConfigCaps>())
                {
                    int[] minOffsets = { 92, 96 };
                    int[] maxOffsets = { 100, 104 };
                    for (int i = 0; i < minOffsets.Length; i++)
                    {
                        int minOffset = minOffsets[i];
                        int maxOffset = maxOffsets[i];
                        if (minOffset + 8 > size || maxOffset + 8 > size)
                            continue;
                        long minValue = Marshal.ReadInt64(caps, minOffset);
                        long maxValue = Marshal.ReadInt64(caps, maxOffset);
                        if (minValue >= minReasonable
                            && minValue <= maxReasonable
                            && maxValue >= minValue
                            && maxValue <= maxReasonable)
                        {
                            minInterval = minValue;
                            maxInterval = maxValue;
                            return true;
                        }
                    }
                    return false;
                }

                var config = Marshal.PtrToStructure<VideoStreamConfigCaps>(caps);
                if (config.MinFrameInterval >= minReasonable
                    && config.MinFrameInterval <= maxReasonable
                    && config.MaxFrameInterval >= config.MinFrameInterval
                    && config.MaxFrameInterval <= maxReasonable)
                {
                    minInterval = config.MinFrameInterval;
                    maxInterval = config.MaxFrameInterval;
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private static int CalculateStride(Guid subtype, int width, int bitCount)
        {
            if (subtype == MediaSubType.YUY2
                || subtype == MediaSubType.UYVY
                || subtype == MediaSubType.YVYU)
                return ((width * 16 + 31) / 32) * 4;
            if (subtype == MediaSubType.NV12)
                return ((width + 1) / 2) * 2;
            int bits = subtype == MediaSubType.MJPG ? 0 : Math.Max(8, bitCount);
            return bits == 0 ? 0 : ((width * bits + 31) / 32) * 4;
        }

        private static string FormatName(Guid subtype)
        {
            if (subtype == MediaSubType.YUY2) return "YUY2";
            if (subtype == MediaSubType.UYVY) return "UYVY";
            if (subtype == MediaSubType.YVYU) return "YVYU";
            if (subtype == MediaSubType.RGB24) return "RGB24";
            if (subtype == MediaSubType.RGB32) return "RGB32";
            if (subtype == MediaSubType.MJPG) return "MJPG";
            if (subtype == MediaSubType.NV12) return "NV12";
            return subtype.ToString();
        }

        private static void ReleaseCom(params object[] objects)
        {
            foreach (object value in objects)
            {
                if (value != null && Marshal.IsComObject(value))
                {
                    try { Marshal.FinalReleaseComObject(value); }
                    catch { }
                }
            }
        }

        private struct FormatInfo
        {
            public int Width;
            public int Height;
            public int Stride;
            public double Fps;
            public bool TopDown;
        }

        private sealed class CameraFormatCapability
        {
            public Guid SubType;
            public string FormatName;
            public int Width;
            public int Height;
            public double Fps;
            public int Stride;
            public bool TopDown;
        }

        private sealed class PresentationTarget
        {
            public PresentationTarget(
                int width,
                int height,
                double fps,
                string description)
            {
                Width = width;
                Height = height;
                Fps = fps;
                Description = description;
            }

            public int Width { get; }
            public int Height { get; }
            public double Fps { get; }
            public string Description { get; private set; }
            public List<string> CameraNames { get; } = new();

            public bool Matches(int width, int height, double fps)
            {
                return Width == width
                    && Height == height
                    && Math.Abs(Fps - fps) < 0.01d;
            }

            public void AddCameraTop(string camera, string formatName)
            {
                if (!CameraNames.Contains(camera))
                    CameraNames.Add(camera);
                string entry =
                    $"camera-top \"{camera}\" ({formatName} mode)";
                if (Description == "camera-top")
                    Description = entry;
                else
                    Description += "; " + entry;
            }
        }

        private sealed class CaptureStats
        {
            public long Frames;
            public double ElapsedMs;
            public double StartupMs;
            public double ActiveSpanMs;
            public double DeliveredFps;
            public double ActiveFps;
            public double P50IntervalMs;
            public double P95IntervalMs;
            public double P99IntervalMs;
            public double MaxIntervalMs;
            public double P50CallbackMs;
            public double P95CallbackMs;
            public double P99CallbackMs;
            public double MaxCallbackMs;
            public long CopiedBytes;
            public double CopyMiBps;
            public long NonMonotonicTimestamps;
            public long Discontinuities;
        }

        private sealed class ExposureState : IDisposable
        {
            private object _controlObject;
            private IAMCameraControl _control;
            private int _originalValue;
            private CameraControlFlags _originalFlags;
            private bool _changed;
            private bool _disposed;

            public string Description { get; private set; } = "exposure=unavailable";

            internal static ExposureState Configure(
                IGraphBuilder graph,
                IBaseFilter capture,
                bool forceManual)
            {
                var state = new ExposureState();
                ICaptureGraphBuilder2 builder = null;
                try
                {
                    builder = (ICaptureGraphBuilder2)new CaptureGraphBuilder2();
                    builder.SetFiltergraph(graph);
                    int hr = builder.FindInterface(
                        PinCategory.Capture,
                        MediaType.Video,
                        capture,
                        typeof(IAMCameraControl).GUID,
                        out object controlObject);
                    if (hr < 0 || controlObject == null)
                    {
                        state.Description =
                            $"exposure=unavailable(0x{hr:X8})";
                        return state;
                    }

                    state._controlObject = controlObject;
                    state._control = controlObject as IAMCameraControl;
                    if (state._control == null)
                    {
                        state.Description = "exposure=interface-missing";
                        return state;
                    }

                    hr = state._control.Get(
                        CameraControlProperty.Exposure,
                        out state._originalValue,
                        out state._originalFlags);
                    if (hr < 0)
                    {
                        state.Description =
                            $"exposure=get-failed(0x{hr:X8})";
                        return state;
                    }

                    string rangeText = string.Empty;
                    if (state._control.GetRange(
                            CameraControlProperty.Exposure,
                            out int minimum,
                            out int maximum,
                            out int step,
                            out int defaultValue,
                            out CameraControlFlags rangeFlags) >= 0)
                    {
                        rangeText =
                            $" range=[{minimum},{maximum}] step={step} " +
                            $"default={defaultValue} caps={rangeFlags}";
                        if (forceManual)
                        {
                            int setHr = state._control.Set(
                                CameraControlProperty.Exposure,
                                minimum,
                                CameraControlFlags.Manual);
                            if (setHr >= 0)
                            {
                                state._changed = true;
                                state._control.Get(
                                    CameraControlProperty.Exposure,
                                    out int actual,
                                    out CameraControlFlags actualFlags);
                                state.Description =
                                    $"exposure=manual/{actual}[{actualFlags}] " +
                                    $"original={state._originalValue}[{state._originalFlags}]" +
                                    rangeText;
                                return state;
                            }
                            state.Description =
                                $"exposure=manual-set-failed(0x{setHr:X8}) " +
                                $"original={state._originalValue}[{state._originalFlags}]" +
                                rangeText;
                            return state;
                        }
                    }

                    state.Description =
                        $"exposure={state._originalValue}[{state._originalFlags}]" +
                        rangeText;
                    return state;
                }
                catch (Exception ex)
                {
                    state.Description = "exposure=error:" + ex.Message;
                    return state;
                }
                finally
                {
                    if (builder != null)
                        Marshal.ReleaseComObject(builder);
                }
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                if (_changed && _control != null)
                {
                    try
                    {
                        _control.Set(
                            CameraControlProperty.Exposure,
                            _originalValue,
                            _originalFlags);
                    }
                    catch
                    {
                    }
                }
                _control = null;
                ReleaseCom(_controlObject);
                _controlObject = null;
            }
        }

        private sealed class DirectShowCaptureSession : IDisposable
        {
            private readonly IGraphBuilder _graph;
            private readonly IMediaControl _control;
            private readonly IBaseFilter _capture;
            private readonly IBaseFilter _sampleGrabberFilter;
            private readonly ISampleGrabber _sampleGrabber;
            private readonly IBaseFilter _nullRenderer;
            private readonly CaptureCallback _callback;
            private readonly ExposureState _exposure;
            private readonly Stopwatch _clock = new();
            private long _startTick;
            private bool _started;
            private bool _disposed;

            private DirectShowCaptureSession(
                IGraphBuilder graph,
                IBaseFilter capture,
                IBaseFilter sampleGrabberFilter,
                ISampleGrabber sampleGrabber,
                IBaseFilter nullRenderer,
                CaptureCallback callback,
                ExposureState exposure,
                int width,
                int height,
                double fps,
                int stride,
                int bufferBytes,
                Guid negotiatedSubtype)
            {
                _graph = graph;
                _control = (IMediaControl)graph;
                _capture = capture;
                _sampleGrabberFilter = sampleGrabberFilter;
                _sampleGrabber = sampleGrabber;
                _nullRenderer = nullRenderer;
                _callback = callback;
                _exposure = exposure;
                Width = width;
                Height = height;
                Fps = fps;
                Stride = stride;
                BufferBytes = bufferBytes;
                NegotiatedSubtype = negotiatedSubtype;
            }

            internal int Width { get; }
            internal int Height { get; }
            internal double Fps { get; }
            internal int Stride { get; }
            internal int BufferBytes { get; }
            internal Guid NegotiatedSubtype { get; }
            internal string ExposureDescription =>
                _exposure?.Description ?? "exposure=unavailable";

            internal static DirectShowCaptureSession TryCreate(
                string cameraName,
                int requestedWidth,
                int requestedHeight,
                double requestedFps,
                Guid subtype,
                bool bufferCallback,
                bool copyFrame,
                bool forceManualExposure)
            {
                DsDevice device = DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice)
                    .FirstOrDefault(d => string.Equals(
                        d.Name, cameraName, StringComparison.OrdinalIgnoreCase));
                if (device == null)
                {
                    Console.WriteLine("  camera not found");
                    return null;
                }

                IGraphBuilder graph = null;
                IBaseFilter capture = null;
                IBaseFilter grabberFilter = null;
                ISampleGrabber grabber = null;
                IBaseFilter nullRenderer = null;
                AMMediaType selectedType = null;
                ExposureState exposure = null;
                try
                {
                    graph = (IGraphBuilder)new FilterGraphNoThread();
                    int hr = ((IFilterGraph2)graph).AddSourceFilterForMoniker(
                        device.Mon, null, device.Name, out capture);
                    if (hr < 0)
                    {
                        Console.WriteLine($"  AddSourceFilterForMoniker failed: 0x{hr:X8}");
                        return null;
                    }

                    IAMStreamConfig config = GetStreamConfig(graph, capture);
                    if (config == null)
                    {
                        Console.WriteLine("  IAMStreamConfig unavailable");
                        return null;
                    }

                    selectedType = FindBestFormat(
                        config, requestedWidth, requestedHeight, requestedFps, subtype,
                        out FormatInfo selectedInfo);
                    if (selectedType == null)
                    {
                        Console.WriteLine("  requested format not advertised");
                        return null;
                    }

                    TrySetFrameRate(selectedType, requestedFps);
                    hr = config.SetFormat(selectedType);
                    if (hr < 0)
                    {
                        // Some drivers expose a single nominal capability but accept a range.
                        AMMediaType fallbackType = CloneMediaType(selectedType);
                        try
                        {
                            FormatInfo fallbackInfo = new FormatInfo
                            {
                                Width = selectedInfo.Width,
                                Height = selectedInfo.Height,
                                Fps = selectedInfo.Fps,
                                Stride = selectedInfo.Stride,
                                TopDown = selectedInfo.TopDown
                            };
                            WriteFrameRate(fallbackType, fallbackInfo.Fps);
                            hr = config.SetFormat(fallbackType);
                            if (hr >= 0)
                            {
                                DsUtils.FreeAMMediaType(selectedType);
                                selectedType = fallbackType;
                                fallbackType = null;
                                selectedInfo = fallbackInfo;
                            }
                        }
                        finally
                        {
                            if (fallbackType != null)
                                DsUtils.FreeAMMediaType(fallbackType);
                        }
                    }
                    if (hr < 0)
                    {
                        Console.WriteLine(
                            $"  SetFormat failed for {selectedInfo.Width}x{selectedInfo.Height}@" +
                            $"{selectedInfo.Fps:F3} {FormatName(subtype)}: 0x{hr:X8}");
                        DsUtils.FreeAMMediaType(selectedType);
                        selectedType = null;
                        return null;
                    }
                    AMMediaType actualType = null;
                    try
                    {
                        actualType = new AMMediaType();
                        if (config.GetFormat(out actualType) >= 0 && actualType != null)
                        {
                            FormatInfo actualInfo = ReadFormatInfo(actualType);
                            if (actualInfo.Width > 0 && actualInfo.Height > 0)
                                selectedInfo = actualInfo;
                        }
                    }
                    finally
                    {
                        if (actualType != null)
                            DsUtils.FreeAMMediaType(actualType);
                    }
                    Marshal.ReleaseComObject(config);

                    grabberFilter = (IBaseFilter)new SampleGrabber();
                    grabber = (ISampleGrabber)grabberFilter;
                    hr = grabber.SetMediaType(selectedType);
                    if (hr < 0)
                    {
                        Console.WriteLine($"  SampleGrabber.SetMediaType failed: 0x{hr:X8}");
                        return null;
                    }
                    hr = grabber.SetBufferSamples(bufferCallback);
                    if (hr < 0)
                    {
                        Console.WriteLine($"  SampleGrabber.SetBufferSamples failed: 0x{hr:X8}");
                        return null;
                    }
                    grabber.SetOneShot(false);

                    int bufferBytes = subtype == MediaSubType.MJPG
                        ? 32 * 1024 * 1024
                        : Math.Max(1, selectedInfo.Stride * selectedInfo.Height);
                    var callback = new CaptureCallback(copyFrame, bufferBytes);
                    hr = grabber.SetCallback(callback, bufferCallback ? 1 : 0);
                    if (hr < 0)
                    {
                        Console.WriteLine($"  SampleGrabber.SetCallback failed: 0x{hr:X8}");
                        return null;
                    }

                    hr = graph.AddFilter(grabberFilter, "SampleGrabber");
                    if (hr < 0)
                    {
                        Console.WriteLine($"  AddFilter(SampleGrabber) failed: 0x{hr:X8}");
                        return null;
                    }

                    nullRenderer = (IBaseFilter)new NullRenderer();
                    hr = graph.AddFilter(nullRenderer, "NullRenderer");
                    if (hr < 0)
                    {
                        Console.WriteLine($"  AddFilter(NullRenderer) failed: 0x{hr:X8}");
                        return null;
                    }

                    IPin capturePin = FindPin(capture, PinDirection.Output);
                    IPin grabberIn = FindPin(grabberFilter, PinDirection.Input);
                    IPin grabberOut = FindPin(grabberFilter, PinDirection.Output);
                    IPin rendererIn = FindPin(nullRenderer, PinDirection.Input);
                    try
                    {
                        hr = graph.Connect(capturePin, grabberIn);
                        if (hr < 0)
                        {
                            Console.WriteLine($"  Connect(capture -> grabber) failed: 0x{hr:X8}");
                            return null;
                        }
                        hr = graph.Connect(grabberOut, rendererIn);
                        if (hr < 0)
                        {
                            Console.WriteLine($"  Connect(grabber -> null) failed: 0x{hr:X8}");
                            return null;
                        }
                    }
                    finally
                    {
                        ReleaseCom(capturePin, grabberIn, grabberOut, rendererIn);
                    }

                    AMMediaType connected = null;
                    try
                    {
                        connected = new AMMediaType();
                        hr = grabber.GetConnectedMediaType(connected);
                        if (hr >= 0)
                        {
                            FormatInfo connectedInfo = ReadFormatInfo(connected);
                            selectedInfo = connectedInfo;
                        }
                    }
                    finally
                    {
                        if (connected != null)
                            DsUtils.FreeAMMediaType(connected);
                    }

                    DsUtils.FreeAMMediaType(selectedType);
                    selectedType = null;
                    exposure = ExposureState.Configure(
                        graph, capture, forceManualExposure);
                    var session = new DirectShowCaptureSession(
                        graph,
                        capture,
                        grabberFilter,
                        grabber,
                        nullRenderer,
                        callback,
                        exposure,
                        selectedInfo.Width,
                        selectedInfo.Height,
                        selectedInfo.Fps,
                        selectedInfo.Stride,
                        bufferBytes,
                        subtype);
                    exposure = null;
                    return session;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  graph build exception: " + ex.Message);
                    exposure?.Dispose();
                    ReleaseCom(nullRenderer, grabber, grabberFilter, capture, graph);
                    return null;
                }
                finally
                {
                    if (selectedType != null)
                        DsUtils.FreeAMMediaType(selectedType);
                }
            }

            internal void Start()
            {
                if (_started || _disposed)
                    return;
                _clock.Restart();
                _startTick = Stopwatch.GetTimestamp();
                int hr = _control.Run();
                if (hr < 0)
                    throw new InvalidOperationException($"IMediaControl.Run failed: 0x{hr:X8}");
                _started = true;
            }

            internal CaptureStats StopAndSnapshot()
            {
                _clock.Stop();
                if (_started)
                {
                    try { _control.Stop(); }
                    catch { }
                    _started = false;
                }
                return _callback.Snapshot(
                    _clock.Elapsed.TotalMilliseconds,
                    _startTick);
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                try { _control.Stop(); }
                catch { }
                try { _sampleGrabber.SetCallback(null, 0); }
                catch { }
                try { _exposure?.Dispose(); }
                catch { }
                ReleaseCom(
                    _nullRenderer,
                    _sampleGrabber,
                    _sampleGrabberFilter,
                    _capture,
                    _graph);
            }

            private static AMMediaType FindBestFormat(
                IAMStreamConfig config,
                int width,
                int height,
                double fps,
                Guid subtype,
                out FormatInfo info)
            {
                info = default;
                int hr = config.GetNumberOfCapabilities(out int count, out int size);
                if (hr < 0 || count <= 0 || size <= 0)
                    return null;

                AMMediaType best = null;
                double bestScore = double.MaxValue;
                IntPtr caps = Marshal.AllocHGlobal(size);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        AMMediaType candidate = null;
                        try
                        {
                            hr = config.GetStreamCaps(i, out candidate, caps);
                            if (hr < 0 || candidate == null || candidate.subType != subtype)
                                continue;
                            FormatInfo candidateInfo = ReadFormatInfo(candidate);
                            if (candidateInfo.Width <= 0 || candidateInfo.Height <= 0)
                                continue;
                            double score =
                                Math.Abs(candidateInfo.Width - width) * 1000d +
                                Math.Abs(candidateInfo.Height - height) * 1000d +
                                Math.Abs(candidateInfo.Fps - fps);
                            if (score >= bestScore)
                                continue;
                            if (best != null)
                                DsUtils.FreeAMMediaType(best);
                            best = CloneMediaType(candidate);
                            bestScore = score;
                            info = candidateInfo;
                        }
                        finally
                        {
                            if (candidate != null)
                                DsUtils.FreeAMMediaType(candidate);
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(caps);
                }
                return best;
            }

            private static AMMediaType CloneMediaType(AMMediaType source)
            {
                var clone = new AMMediaType
                {
                    majorType = source.majorType,
                    subType = source.subType,
                    fixedSizeSamples = source.fixedSizeSamples,
                    temporalCompression = source.temporalCompression,
                    sampleSize = source.sampleSize,
                    formatType = source.formatType,
                    formatSize = source.formatSize
                };
                if (source.formatPtr != IntPtr.Zero && source.formatSize > 0)
                {
                    clone.formatPtr = Marshal.AllocHGlobal(source.formatSize);
                    CopyMemory(clone.formatPtr, source.formatPtr, source.formatSize);
                }
                return clone;
            }

            private static void TrySetFrameRate(AMMediaType media, double fps)
            {
                if (media == null || fps <= 0)
                    return;
                WriteFrameRate(media, fps);
            }

            private static void WriteFrameRate(AMMediaType media, double fps)
            {
                if (media == null || media.formatPtr == IntPtr.Zero || fps <= 0)
                    return;
                long ticks = Math.Max(1L, (long)Math.Round(10_000_000d / fps));
                if (media.formatType == FormatType.VideoInfo2)
                {
                    var video = Marshal.PtrToStructure<VideoInfoHeader2>(media.formatPtr);
                    video.AvgTimePerFrame = ticks;
                    Marshal.StructureToPtr(video, media.formatPtr, false);
                }
                else if (media.formatType == FormatType.VideoInfo)
                {
                    var video = Marshal.PtrToStructure<VideoInfoHeader>(media.formatPtr);
                    video.AvgTimePerFrame = ticks;
                    Marshal.StructureToPtr(video, media.formatPtr, false);
                }
            }

            private static IPin FindPin(IBaseFilter filter, PinDirection direction)
            {
                int hr = filter.EnumPins(out IEnumPins enumerator);
                if (hr < 0 || enumerator == null)
                    return null;
                try
                {
                    var pins = new IPin[1];
                    while (enumerator.Next(1, pins, IntPtr.Zero) == 0)
                    {
                        IPin pin = pins[0];
                        if (pin == null)
                            continue;
                        hr = pin.QueryDirection(out PinDirection pinDirection);
                        if (hr >= 0 && pinDirection == direction)
                            return pin;
                        Marshal.ReleaseComObject(pin);
                    }
                    return null;
                }
                finally
                {
                    Marshal.ReleaseComObject(enumerator);
                }
            }

            [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
            private static extern void CopyMemory(IntPtr destination, IntPtr source, int length);
        }

        private sealed class CaptureCallback : ISampleGrabberCB
        {
            private readonly bool _copyFrame;
            private readonly byte[] _ring;
            private readonly List<long> _arrivalTicks = new(4096);
            private readonly List<long> _callbackTicks = new(4096);
            private readonly object _lock = new();
            private long _lastTimestamp;
            private long _lastArrival;
            private long _nonMonotonic;
            private long _discontinuities;
            private long _copiedBytes;
            private int _ringIndex;
            private int _frames;

            internal CaptureCallback(bool copyFrame, int bufferBytes)
            {
                _copyFrame = copyFrame;
                _ring = copyFrame
                    ? new byte[checked(bufferBytes * 2)]
                    : Array.Empty<byte>();
            }

            int ISampleGrabberCB.SampleCB(double sampleTime, IMediaSample pSample)
            {
                long start = Stopwatch.GetTimestamp();
                long timestamp = 0;
                long discontinuity = 0;
                int copied = 0;
                try
                {
                    if (pSample == null)
                        return 0;
                    int hr = pSample.GetPointer(out IntPtr pointer);
                    int length = pSample.GetActualDataLength();
                    if (hr < 0 || pointer == IntPtr.Zero || length <= 0)
                        return 0;
                    if (pSample.GetTime(out long startTime, out _) >= 0)
                    {
                        timestamp = startTime;
                        if (pSample.IsDiscontinuity() == 0)
                            discontinuity = 1;
                    }
                    if (_copyFrame)
                    {
                        int copyLength = Math.Min(length, _ring.Length / 2);
                        int offset = (_ringIndex++ & 1) == 0 ? 0 : _ring.Length / 2;
                        Marshal.Copy(pointer, _ring, offset, copyLength);
                        copied = copyLength;
                    }
                }
                finally
                {
                    if (pSample != null)
                        Marshal.ReleaseComObject(pSample);
                }

                Record(start, timestamp, discontinuity, copied);
                return 0;
            }

            int ISampleGrabberCB.BufferCB(double sampleTime, IntPtr pBuffer, int bufferLen)
            {
                long start = Stopwatch.GetTimestamp();
                int copied = 0;
                if (_copyFrame && pBuffer != IntPtr.Zero && bufferLen > 0)
                {
                    int copyLength = Math.Min(bufferLen, _ring.Length / 2);
                    int offset = (_ringIndex++ & 1) == 0 ? 0 : _ring.Length / 2;
                    Marshal.Copy(pBuffer, _ring, offset, copyLength);
                    copied = copyLength;
                }
                Record(start, 0, 0, copied);
                return 0;
            }

            private void Record(long start, long timestamp, long discontinuity, int copied)
            {
                long end = Stopwatch.GetTimestamp();
                long now = Stopwatch.GetTimestamp();
                lock (_lock)
                {
                    _frames++;
                    _arrivalTicks.Add(now);
                    _callbackTicks.Add(end - start);
                    _copiedBytes += copied;
                    if (timestamp > 0 && _lastTimestamp > 0 && timestamp < _lastTimestamp)
                        _nonMonotonic++;
                    if (timestamp > 0)
                        _lastTimestamp = timestamp;
                    _discontinuities += discontinuity;
                    _lastArrival = now;
                }
            }

            internal CaptureStats Snapshot(double elapsedMs, long startTick)
            {
                lock (_lock)
                {
                    double tickToMs = 1000d / Stopwatch.Frequency;
                    double startupMs = _frames > 0 && startTick > 0
                        ? Math.Max(0d, (_arrivalTicks[0] - startTick) * tickToMs)
                        : 0d;
                    double activeSpanMs = _frames > 1
                        ? (_arrivalTicks[^1] - _arrivalTicks[0]) * tickToMs
                        : 0d;
                    double activeFps = _frames > 1 && activeSpanMs > 0
                        ? (_frames - 1) * 1000d / activeSpanMs
                        : 0d;
                    var intervals = new List<double>(Math.Max(0, _arrivalTicks.Count - 1));
                    for (int i = 1; i < _arrivalTicks.Count; i++)
                        intervals.Add((_arrivalTicks[i] - _arrivalTicks[i - 1]) * tickToMs);
                    var callbacks = _callbackTicks
                        .Select(t => t * tickToMs)
                        .ToList();
                    return new CaptureStats
                    {
                        Frames = _frames,
                        ElapsedMs = elapsedMs,
                        StartupMs = startupMs,
                        ActiveSpanMs = activeSpanMs,
                        DeliveredFps = elapsedMs > 0 ? _frames * 1000d / elapsedMs : 0d,
                        ActiveFps = activeFps,
                        P50IntervalMs = Percentile(intervals, 50),
                        P95IntervalMs = Percentile(intervals, 95),
                        P99IntervalMs = Percentile(intervals, 99),
                        MaxIntervalMs = intervals.Count > 0 ? intervals.Max() : 0d,
                        P50CallbackMs = Percentile(callbacks, 50),
                        P95CallbackMs = Percentile(callbacks, 95),
                        P99CallbackMs = Percentile(callbacks, 99),
                        MaxCallbackMs = callbacks.Count > 0 ? callbacks.Max() : 0d,
                        CopiedBytes = _copiedBytes,
                        CopyMiBps = elapsedMs > 0
                            ? _copiedBytes / (1024d * 1024d) / (elapsedMs / 1000d)
                            : 0d,
                        NonMonotonicTimestamps = _nonMonotonic,
                        Discontinuities = _discontinuities
                    };
                }
            }

            private static double Percentile(List<double> values, double percentile)
            {
                if (values.Count == 0)
                    return 0d;
                values.Sort();
                int index = (int)Math.Round(
                    (values.Count - 1) * percentile / 100d,
                    MidpointRounding.AwayFromZero);
                return values[Math.Clamp(index, 0, values.Count - 1)];
            }
        }

        private static readonly Guid MftCategoryVideoDecoder =
            new Guid("d6c02d4b-6833-45b4-971a-05a4b04bab91");
        private static readonly Guid MftFriendlyNameAttribute =
            new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");
        private static readonly Guid MfSaD3D11Aware =
            new Guid("206b4fc8-fcf9-4c51-afe3-9764369e33a0");
        private static readonly Guid MfTransformAsync =
            new Guid("f81a699a-649a-497d-8c73-29f8fed6ad7a");
        private static readonly Guid MftTransformIid =
            new Guid("bf94c121-5b05-4e6f-8000-ba598961414d");
        private static readonly Guid MfTransformAsyncUnlock =
            new Guid("e5666d6b-3422-4eb6-a421-da7db1f8e207");

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ComGetUInt32Delegate(
            IntPtr self,
            ref Guid key,
            out uint value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ComGetAllocatedStringDelegate(
            IntPtr self,
            ref Guid key,
            out IntPtr value,
            out uint length);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ComReleaseDelegate(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ComResetDeviceDelegate(
            IntPtr self,
            IntPtr device,
            uint resetToken);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ComActivateObjectDelegate(
            IntPtr self,
            ref Guid iid,
            out IntPtr instance);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ComGetAttributesDelegate(
            IntPtr self,
            out IntPtr attributes);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ComSetUInt32Delegate(
            IntPtr self,
            ref Guid key,
            uint value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ComProcessMessageDelegate(
            IntPtr self,
            uint message,
            UIntPtr parameter);

        private static ComResetDeviceDelegate GetComResetDevice(IntPtr comObject)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObject);
            IntPtr function = Marshal.ReadIntPtr(vtbl, 7 * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<ComResetDeviceDelegate>(
                function);
        }

        private static ComActivateObjectDelegate GetComActivateObject(
            IntPtr comObject)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObject);
            IntPtr function = Marshal.ReadIntPtr(vtbl, 33 * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<ComActivateObjectDelegate>(
                function);
        }

        private static ComGetAttributesDelegate GetComGetAttributes(
            IntPtr comObject)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObject);
            IntPtr function = Marshal.ReadIntPtr(vtbl, 8 * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<ComGetAttributesDelegate>(
                function);
        }

        private static ComSetUInt32Delegate GetComSetUInt32(IntPtr comObject)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObject);
            IntPtr function = Marshal.ReadIntPtr(vtbl, 21 * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<ComSetUInt32Delegate>(
                function);
        }

        private static ComProcessMessageDelegate GetComProcessMessage(
            IntPtr comObject)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(comObject);
            IntPtr function = Marshal.ReadIntPtr(vtbl, 23 * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<ComProcessMessageDelegate>(
                function);
        }

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(uint version, uint flags);

        [DllImport("mfplat.dll")]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        private static extern int MFTEnumEx(
            ref Guid category,
            uint flags,
            IntPtr inputType,
            IntPtr outputType,
            out IntPtr activateArray,
            out uint count);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateDXGIDeviceManager(
            out uint resetToken,
            out IntPtr deviceManager);

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(
            IntPtr reserved,
            uint coInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();
    }
}
