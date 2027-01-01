using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SharpGen.Runtime;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DXGI.AlphaMode;
using Usage = Vortice.DXGI.Usage;

namespace InkCanvas.Calibration.Tests
{
    internal static class SyntheticVideoPipelineBenchmark
    {
        private const uint WsPopup = 0x80000000;
        private const uint WsExNoRedirectionBitmap = 0x00200000;

        public static void Run(string[] args)
        {
            int width = ParseInt(args, "--width", 3840);
            int height = ParseInt(args, "--height", 2160);
            double fps = ParseDouble(args, "--fps", 60d);
            int seconds = ParseInt(args, "--seconds", 5);
            string presenterKind = Argument(args, "--presenter") ?? "auto";
            if (string.Equals(presenterKind, "auto", StringComparison.OrdinalIgnoreCase))
            {
                presenterKind = Environment.OSVersion.Version >= new Version(6, 2)
                    ? "dcomp"
                    : "hwnd";
            }
            string selectedVariant = Argument(args, "--variant");
            string featureLevelArg = Argument(args, "--feature-level") ?? "auto";

            FeatureLevel? requestedLevel =
                featureLevelArg.StartsWith("10", StringComparison.Ordinal)
                    ? FeatureLevel.Level_10_0
                    : featureLevelArg.StartsWith("11", StringComparison.Ordinal)
                        ? FeatureLevel.Level_11_0
                        : null;
            using BenchmarkDevice device = BenchmarkDevice.TryCreate(requestedLevel);
            if (device == null)
            {
                Console.WriteLine("D3D11 hardware device creation failed.");
                return;
            }

            Console.WriteLine(
                $"== synthetic pipeline: adapter={device.AdapterName} featureLevel={device.Device.FeatureLevel} ==");
            ReportFormatSupport(device.Device);
            BenchmarkSurface surface = BenchmarkSurface.TryCreate(
                device.Device, width, height, presenterKind);
            if (surface == null
                && string.Equals(presenterKind, "dcomp", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("  DComp surface unavailable; retrying HWND swap chain.");
                presenterKind = "hwnd";
                surface = BenchmarkSurface.TryCreate(
                    device.Device, width, height, presenterKind);
            }
            if (surface == null)
            {
                Console.WriteLine($"Could not create {presenterKind} presentation surface.");
                return;
            }

            using (surface)
            {
            string fpsText = fps.ToString("0.###", CultureInfo.InvariantCulture);
            Console.WriteLine(
                $"  surface={surface.Kind} size={width}x{height} target={fpsText} fps duration={seconds}s");
            int yuy2Stride = checked(width * 2);
            int bgrxStride = checked(width * 4);
            IntPtr yuy2Source = AllocateFilled(
                checked(yuy2Stride * height), 128);
            IntPtr bgrxSource = AllocateFilled(
                checked(bgrxStride * height), 128);
            IntPtr yuy2Ring = Marshal.AllocHGlobal(checked(yuy2Stride * height));
            IntPtr bgrxRing = Marshal.AllocHGlobal(checked(bgrxStride * height));
            try
            {
                var variants = BuildVariants(selectedVariant);
                foreach (VariantSpec variant in variants)
                {
                    IntPtr source = variant.Format == SourceFormat.Yuy2
                        ? yuy2Source
                        : bgrxSource;
                    IntPtr ring = variant.Format == SourceFormat.Yuy2
                        ? yuy2Ring
                        : bgrxRing;
                    int stride = variant.Format == SourceFormat.Yuy2
                        ? yuy2Stride
                        : bgrxStride;
                    RunVariant(
                        device,
                        surface,
                        variant,
                        source,
                        ring,
                        width,
                        height,
                        stride,
                        fps,
                        seconds);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(yuy2Source);
                Marshal.FreeHGlobal(bgrxSource);
                Marshal.FreeHGlobal(yuy2Ring);
                Marshal.FreeHGlobal(bgrxRing);
            }
            }
        }

        private static void ReportFormatSupport(ID3D11Device device)
        {
            Format[] formats =
            {
                Format.B8G8R8A8_UNorm,
                Format.YUY2,
                Format.NV12,
                Format.R8G8_UNorm,
                Format.R8_UNorm
            };
            foreach (Format format in formats)
            {
                try
                {
                    FormatSupport support = device.CheckFormatSupport(format);
                    Console.WriteLine($"  format[{format}]={support}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  format[{format}]=error:{ex.Message}");
                }
            }
        }

        private static void RunVariant(
            BenchmarkDevice device,
            BenchmarkSurface surface,
            VariantSpec variant,
            IntPtr source,
            IntPtr ring,
            int width,
            int height,
            int stride,
            double fps,
            int seconds)
        {
            Console.WriteLine();
            Console.WriteLine($"== {variant.Name} ==");
            FramePipeline pipeline = null;
            try
            {
                pipeline = FramePipeline.TryCreate(
                    device.Device,
                    device.Context,
                    surface,
                    variant,
                    width,
                    height,
                    stride);
                if (pipeline == null)
                {
                    Console.WriteLine("  unsupported");
                    return;
                }

                pipeline.UploadAndRender(source);
                string pixel = pipeline.ReadCenterPixel();
                Console.WriteLine($"  path={pipeline.Description} centerPixel={pixel}");
                surface.Present(0);

                for (int i = 0; i < 8; i++)
                {
                    pipeline.UploadAndRender(source);
                    surface.Present(0);
                }

                if (variant.Dispatch == DispatchMode.Worker)
                    RunWorkerVariant(
                        device, surface, pipeline, variant, source, stride,
                        width, height, fps, seconds);
                else
                    RunInlineVariant(device, surface, pipeline, variant, source, ring, fps, seconds);
            }
            catch (Exception ex)
            {
                Console.WriteLine("  failed: " + ex.GetBaseException().Message);
            }
            finally
            {
                pipeline?.Dispose();
            }
        }

        private static void RunInlineVariant(
            BenchmarkDevice device,
            BenchmarkSurface surface,
            FramePipeline pipeline,
            VariantSpec variant,
            IntPtr source,
            IntPtr ring,
            double fps,
            int seconds)
        {
            var cpuTimes = new ConcurrentQueue<double>();
            var copyTimes = new ConcurrentQueue<double>();
            var uploadTimes = new ConcurrentQueue<double>();
            var renderCommandTimes = new ConcurrentQueue<double>();
            var presentTimes = new ConcurrentQueue<double>();
            long submitted = 0;
            long failures = 0;
            long scheduleMisses = 0;
            long totalBytes = checked(pipeline.BufferBytes);

            using var observer = new GpuLatencyObserver(device.Context, pipeline);
            var process = Process.GetCurrentProcess();
            TimeSpan cpuStart = process.TotalProcessorTime;
            long wallStart = Stopwatch.GetTimestamp();
            long nextTick = wallStart;
            long intervalTicks = Math.Max(
                1L,
                (long)Math.Round(
                    Stopwatch.Frequency / Math.Max(1d, fps)));
            long durationTicks = (long)(Stopwatch.Frequency * (double)seconds);
            long endTick = wallStart + durationTicks;

            while (true)
            {
                long now = Stopwatch.GetTimestamp();
                if (now >= endTick)
                    break;
                if (now < nextTick)
                {
                    SleepUntil(nextTick);
                    now = Stopwatch.GetTimestamp();
                }
                else if (now - nextTick > intervalTicks)
                {
                    scheduleMisses++;
                    nextTick = now;
                }

                long captureTick = Stopwatch.GetTimestamp();
                double copyMs = 0d;
                if (variant.Dispatch == DispatchMode.Ring)
                {
                    long copyStart = Stopwatch.GetTimestamp();
                    CopyMemory(ring, source, (nuint)totalBytes);
                    copyMs = ElapsedMs(copyStart);
                    copyTimes.Enqueue(copyMs);
                }
                IntPtr uploadSource = variant.Dispatch == DispatchMode.Ring ? ring : source;

                long uploadStart = Stopwatch.GetTimestamp();
                ID3D11Query query = pipeline.CreateEndQuery();
                pipeline.Upload(uploadSource);
                double uploadMs = ElapsedMs(uploadStart);
                uploadTimes.Enqueue(uploadMs);
                long renderStart = Stopwatch.GetTimestamp();
                pipeline.Render();
                pipeline.EndQuery(query);
                observer.Enqueue(query, captureTick);
                renderCommandTimes.Enqueue(ElapsedMs(renderStart));

                long presentStart = Stopwatch.GetTimestamp();
                Result present = surface.Present(0);
                double presentMs = ElapsedMs(presentStart);
                presentTimes.Enqueue(presentMs);
                if (present.Failure)
                    failures++;
                submitted++;
                double totalMs = ElapsedMs(captureTick);
                cpuTimes.Enqueue(totalMs);
                nextTick += intervalTicks;
            }

            long wallEnd = Stopwatch.GetTimestamp();
            double elapsedMs = (wallEnd - wallStart) * 1000d / Stopwatch.Frequency;
            device.Context.Flush();
            observer.CompleteAndWait();
            process.Refresh();
            double cpuMs = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
            PrintStats(
                submitted,
                submitted,
                scheduleMisses,
                elapsedMs,
                cpuMs,
                failures,
                cpuTimes,
                copyTimes,
                uploadTimes,
                renderCommandTimes,
                presentTimes,
                observer.Latencies);
        }

        private static void RunWorkerVariant(
            BenchmarkDevice device,
            BenchmarkSurface surface,
            FramePipeline pipeline,
            VariantSpec variant,
            IntPtr source,
            int stride,
            int width,
            int height,
            double fps,
            int seconds)
        {
            int totalBytes = checked(stride * height);
            var slots = new WorkerSlot[3];
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = new WorkerSlot
                {
                    Buffer = Marshal.AllocHGlobal(totalBytes)
                };
            }

            var cpuTimes = new ConcurrentQueue<double>();
            var copyTimes = new ConcurrentQueue<double>();
            var uploadTimes = new ConcurrentQueue<double>();
            var renderCommandTimes = new ConcurrentQueue<double>();
            var presentTimes = new ConcurrentQueue<double>();
            var gate = new object();
            using var observer = new GpuLatencyObserver(device.Context, pipeline);
            var workerDone = new ManualResetEventSlim(false);
            bool stop = false;
            long sequence = 0;
            long submitted = 0;
            long failures = 0;
            long scheduleMisses = 0;

            var workerThread = new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        WorkerSlot slot = null;
                        long captureTick = 0;
                        lock (gate)
                        {
                            while (true)
                            {
                                if (stop && slots.All(s => !s.Pending))
                                    return;
                                slot = slots
                                    .Where(s => s.Pending)
                                    .OrderByDescending(s => s.Sequence)
                                    .FirstOrDefault();
                                if (slot != null)
                                {
                                    foreach (WorkerSlot pending in slots)
                                    {
                                        if (pending.Pending && !ReferenceEquals(pending, slot))
                                        {
                                            pending.Pending = false;
                                            pending.Dropped = true;
                                        }
                                    }
                                    slot.Pending = false;
                                    slot.WorkerBusy = true;
                                    captureTick = slot.CaptureTick;
                                    break;
                                }
                                Monitor.Wait(gate);
                            }
                        }

                        long uploadStart = Stopwatch.GetTimestamp();
                        ID3D11Query query = pipeline.CreateEndQuery();
                        pipeline.Upload(slot.Buffer);
                        uploadTimes.Enqueue(ElapsedMs(uploadStart));
                        long renderStart = Stopwatch.GetTimestamp();
                        pipeline.Render();
                        pipeline.EndQuery(query);
                        observer.Enqueue(query, captureTick);
                        renderCommandTimes.Enqueue(ElapsedMs(renderStart));
                        long presentStart = Stopwatch.GetTimestamp();
                        Result present = surface.Present(0);
                        presentTimes.Enqueue(ElapsedMs(presentStart));
                        if (present.Failure)
                            Interlocked.Increment(ref failures);
                        cpuTimes.Enqueue(ElapsedMs(captureTick));
                        Interlocked.Increment(ref submitted);

                        lock (gate)
                        {
                            slot.WorkerBusy = false;
                            slot.Pending = false;
                            Monitor.PulseAll(gate);
                        }
                    }
                }
                finally
                {
                    workerDone.Set();
                }
            }, 16 * 1024 * 1024)
            {
                IsBackground = true,
                Name = "SyntheticVideoWorker"
            };
            workerThread.Start();

            var process = Process.GetCurrentProcess();
            TimeSpan cpuStart = process.TotalProcessorTime;
            long wallStart = Stopwatch.GetTimestamp();
            long nextTick = wallStart;
            long intervalTicks = Math.Max(
                1L,
                (long)Math.Round(
                    Stopwatch.Frequency / Math.Max(1d, fps)));
            long endTick = wallStart + (long)(Stopwatch.Frequency * (double)seconds);
            try
            {
                while (true)
                {
                    long now = Stopwatch.GetTimestamp();
                    if (now >= endTick)
                        break;
                    if (now < nextTick)
                    {
                        SleepUntil(nextTick);
                        now = Stopwatch.GetTimestamp();
                    }
                    else if (now - nextTick > intervalTicks)
                    {
                        scheduleMisses++;
                        nextTick = now;
                    }

                    WorkerSlot slot = null;
                    lock (gate)
                    {
                        slot = slots.FirstOrDefault(s => !s.WorkerBusy && !s.Pending);
                    }
                    if (slot == null)
                    {
                        scheduleMisses++;
                        nextTick += intervalTicks;
                        continue;
                    }

                    long captureTick = Stopwatch.GetTimestamp();
                    long copyStart = Stopwatch.GetTimestamp();
                    CopyMemory(slot.Buffer, source, (nuint)totalBytes);
                    copyTimes.Enqueue(ElapsedMs(copyStart));
                    lock (gate)
                    {
                        slot.CaptureTick = captureTick;
                        slot.Sequence = ++sequence;
                        slot.Pending = true;
                        Monitor.PulseAll(gate);
                    }
                    nextTick += intervalTicks;
                }
            }
            finally
            {
                lock (gate)
                {
                    stop = true;
                    Monitor.PulseAll(gate);
                }
                workerDone.Wait(TimeSpan.FromSeconds(10));
            }

            long wallEnd = Stopwatch.GetTimestamp();
            double elapsedMs = (wallEnd - wallStart) * 1000d / Stopwatch.Frequency;
            device.Context.Flush();
            observer.CompleteAndWait();
            process.Refresh();
            double cpuMs = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
            long dropped = slots.Sum(s => s.Dropped ? 1L : 0L);
            PrintStats(
                submitted + dropped,
                submitted,
                scheduleMisses,
                elapsedMs,
                cpuMs,
                failures,
                cpuTimes,
                copyTimes,
                uploadTimes,
                renderCommandTimes,
                presentTimes,
                observer.Latencies);

            foreach (WorkerSlot slot in slots)
                Marshal.FreeHGlobal(slot.Buffer);
        }

        private static void PrintStats(
            long captured,
            long presented,
            long scheduleMisses,
            double elapsedMs,
            double cpuMs,
            long failures,
            IEnumerable<double> cpuTimes,
            IEnumerable<double> copyTimes,
            IEnumerable<double> uploadTimes,
            IEnumerable<double> renderCommandTimes,
            IEnumerable<double> presentTimes,
            IEnumerable<double> gpuLatencies)
        {
            double[] cpu = cpuTimes.ToArray();
            double[] copy = copyTimes.ToArray();
            double[] upload = uploadTimes.ToArray();
            double[] render = renderCommandTimes.ToArray();
            double[] present = presentTimes.ToArray();
            double[] gpu = gpuLatencies.ToArray();
            Console.WriteLine(
                $"  captured={captured} presented={presented} achieved={presented * 1000d / Math.Max(1d, elapsedMs):F2} fps " +
                $"scheduleMisses={scheduleMisses} presentFailures={failures} cpuCoreUse={cpuMs / Math.Max(1d, elapsedMs):F2}");
            PrintRow("capture->presentReturn", cpu);
            if (copy.Length > 0)
                PrintRow("ringCopy", copy);
            PrintRow("upload", upload);
            PrintRow("renderCommand", render);
            PrintRow("presentCall", present);
            PrintRow("capture->gpuDone", gpu);
        }

        private static void PrintRow(string name, double[] values)
        {
            if (values.Length == 0)
                return;
            Array.Sort(values);
            Console.WriteLine(
                $"  {name,-22} p50={Percentile(values, 50):F3} " +
                $"p95={Percentile(values, 95):F3} p99={Percentile(values, 99):F3} " +
                $"max={values[^1]:F3} ms");
        }

        private static double Percentile(double[] sorted, double percentile)
        {
            if (sorted.Length == 0)
                return 0d;
            int index = (int)Math.Round(
                (sorted.Length - 1) * percentile / 100d,
                MidpointRounding.AwayFromZero);
            return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
        }

        private static List<VariantSpec> BuildVariants(string selected)
        {
            var variants = new List<VariantSpec>
            {
                new VariantSpec
                {
                    Name = "bgrx-current-ring",
                    Format = SourceFormat.Bgrx,
                    Upload = UploadMode.MapDynamic,
                    Render = RenderMode.CopyViaIntermediate,
                    Dispatch = DispatchMode.Ring
                },
                new VariantSpec
                {
                    Name = "bgrx-direct-map",
                    Format = SourceFormat.Bgrx,
                    Upload = UploadMode.MapDynamic,
                    Render = RenderMode.CopyDirect,
                    Dispatch = DispatchMode.Direct
                },
                new VariantSpec
                {
                    Name = "bgrx-worker-ring",
                    Format = SourceFormat.Bgrx,
                    Upload = UploadMode.MapDynamic,
                    Render = RenderMode.CopyDirect,
                    Dispatch = DispatchMode.Worker
                },
                new VariantSpec
                {
                    Name = "yuy2-sm4-direct-map",
                    Format = SourceFormat.Yuy2,
                    Upload = UploadMode.MapDynamic,
                    Render = RenderMode.ShaderYuy2,
                    Dispatch = DispatchMode.Direct
                },
                new VariantSpec
                {
                    Name = "yuy2-sm4-ring-map",
                    Format = SourceFormat.Yuy2,
                    Upload = UploadMode.MapDynamic,
                    Render = RenderMode.ShaderYuy2,
                    Dispatch = DispatchMode.Ring
                },
                new VariantSpec
                {
                    Name = "yuy2-sm4-worker-map",
                    Format = SourceFormat.Yuy2,
                    Upload = UploadMode.MapDynamic,
                    Render = RenderMode.ShaderYuy2,
                    Dispatch = DispatchMode.Worker
                },
                new VariantSpec
                {
                    Name = "yuy2-sm4-direct-update",
                    Format = SourceFormat.Yuy2,
                    Upload = UploadMode.UpdateSubresource,
                    Render = RenderMode.ShaderYuy2,
                    Dispatch = DispatchMode.Direct
                },
                new VariantSpec
                {
                    Name = "yuy2-sm4-ring-update",
                    Format = SourceFormat.Yuy2,
                    Upload = UploadMode.UpdateSubresource,
                    Render = RenderMode.ShaderYuy2,
                    Dispatch = DispatchMode.Ring
                },
                new VariantSpec
                {
                    Name = "yuy2-sm4-worker-update",
                    Format = SourceFormat.Yuy2,
                    Upload = UploadMode.UpdateSubresource,
                    Render = RenderMode.ShaderYuy2,
                    Dispatch = DispatchMode.Worker
                },
                new VariantSpec
                {
                    Name = "yuy2-vp-direct-update",
                    Format = SourceFormat.Yuy2,
                    Upload = UploadMode.UpdateSubresource,
                    Render = RenderMode.VideoProcessorYuy2,
                    Dispatch = DispatchMode.Direct
                },
                new VariantSpec
                {
                    Name = "yuy2-vp-worker-update",
                    Format = SourceFormat.Yuy2,
                    Upload = UploadMode.UpdateSubresource,
                    Render = RenderMode.VideoProcessorYuy2,
                    Dispatch = DispatchMode.Worker
                }
            };
            if (string.Equals(selected, "core", StringComparison.OrdinalIgnoreCase))
            {
                return variants.Where(v =>
                    v.Name == "bgrx-current-ring"
                    || v.Name == "bgrx-direct-map"
                    || v.Name == "yuy2-sm4-direct-map"
                    || v.Name == "yuy2-sm4-ring-map"
                    || v.Name == "yuy2-sm4-worker-map"
                    || v.Name == "yuy2-sm4-direct-update"
                    || v.Name == "yuy2-vp-direct-update"
                    || v.Name == "yuy2-vp-worker-update").ToList();
            }
            if (string.IsNullOrWhiteSpace(selected)
                || string.Equals(selected, "all", StringComparison.OrdinalIgnoreCase))
                return variants;
            return variants
                .Where(v => string.Equals(v.Name, selected, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static IntPtr AllocateFilled(int bytes, byte value)
        {
            IntPtr pointer = Marshal.AllocHGlobal(bytes);
            FillMemory(pointer, (UIntPtr)(uint)bytes, value);
            return pointer;
        }

        private static void SleepUntil(long targetTick)
        {
            while (true)
            {
                long remaining = targetTick - Stopwatch.GetTimestamp();
                if (remaining <= 0)
                    return;
                double remainingMs = remaining * 1000d / Stopwatch.Frequency;
                if (remainingMs > 1.5)
                    Thread.Sleep(1);
                else
                    Thread.Yield();
            }
        }

        private static double ElapsedMs(long startTick) =>
            (Stopwatch.GetTimestamp() - startTick) * 1000d / Stopwatch.Frequency;

        private static string Argument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        private static int ParseInt(string[] args, string name, int fallback)
        {
            return int.TryParse(
                Argument(args, name),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int value) && value > 0
                ? value
                : fallback;
        }

        private static double ParseDouble(
            string[] args,
            string name,
            double fallback)
        {
            return double.TryParse(
                       Argument(args, name),
                       NumberStyles.Float,
                       CultureInfo.InvariantCulture,
                       out double value)
                   && value > 0
                   && double.IsFinite(value)
                ? value
                : fallback;
        }

        private enum SourceFormat
        {
            Bgrx,
            Yuy2
        }

        private enum UploadMode
        {
            MapDynamic,
            UpdateSubresource
        }

        private enum RenderMode
        {
            CopyDirect,
            CopyViaIntermediate,
            ShaderYuy2,
            VideoProcessorYuy2
        }

        private enum DispatchMode
        {
            Direct,
            Ring,
            Worker
        }

        private sealed class VariantSpec
        {
            public string Name;
            public SourceFormat Format;
            public UploadMode Upload;
            public RenderMode Render;
            public DispatchMode Dispatch;
        }

        private sealed class WorkerSlot
        {
            public IntPtr Buffer;
            public bool Pending;
            public bool WorkerBusy;
            public bool Dropped;
            public long Sequence;
            public long CaptureTick;
        }

        private sealed class BenchmarkDevice : IDisposable
        {
            private BenchmarkDevice(
                ID3D11Device device,
                ID3D11DeviceContext context,
                string adapterName)
            {
                Device = device;
                Context = context;
                AdapterName = adapterName;
            }

            public ID3D11Device Device { get; }
            public ID3D11DeviceContext Context { get; }
            public string AdapterName { get; }

            public static BenchmarkDevice TryCreate(FeatureLevel? forcedLevel)
            {
                FeatureLevel[] levels = forcedLevel.HasValue
                    ? new[] { forcedLevel.Value }
                    : new[]
                    {
                        FeatureLevel.Level_11_1,
                        FeatureLevel.Level_11_0,
                        FeatureLevel.Level_10_1,
                        FeatureLevel.Level_10_0
                    };
                Result hr = D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    levels,
                    out ID3D11Device device,
                    out _,
                    out ID3D11DeviceContext context);
                if (hr.Failure && !forcedLevel.HasValue && levels[0] == FeatureLevel.Level_11_1)
                {
                    // Windows 7 returns E_INVALIDARG if 11_1 is present in the list.
                    hr = D3D11.D3D11CreateDevice(
                        null,
                        DriverType.Hardware,
                        DeviceCreationFlags.BgraSupport,
                        levels.Skip(1).ToArray(),
                        out device,
                        out _,
                        out context);
                }
                if (hr.Failure || device == null || context == null)
                    return null;

                string adapterName = "unknown";
                try
                {
                    using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
                    using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
                    adapterName = adapter.Description.Description.TrimEnd('\0');
                }
                catch
                {
                }

                try
                {
                    using ID3D11Multithread multithread =
                        device.QueryInterface<ID3D11Multithread>();
                    multithread.SetMultithreadProtected(true);
                }
                catch
                {
                    // Windows 7 exposes ID3D10Multithread instead; tests target the local runtime.
                }

                return new BenchmarkDevice(device, context, adapterName);
            }

            public void Dispose()
            {
                try { Context.Flush(); }
                catch { }
                Context.Dispose();
                Device.Dispose();
            }
        }

        private sealed class BenchmarkSurface : IDisposable
        {
            private readonly IntPtr _hwnd;
            private IDCompositionDevice _compositionDevice;
            private IDCompositionTarget _compositionTarget;
            private IDCompositionVisual _rootVisual;
            private IDCompositionVisual _videoVisual;
            private IDXGISwapChain1 _swapChain;
            private IDXGISwapChain2 _swapChain2;
            private ID3D11Texture2D _backBuffer;
            private ID3D11RenderTargetView _backBufferRtv;

            private BenchmarkSurface(
                IntPtr hwnd,
                string kind,
                IDXGISwapChain1 swapChain,
                ID3D11Texture2D backBuffer)
            {
                _hwnd = hwnd;
                Kind = kind;
                _swapChain = swapChain;
                _backBuffer = backBuffer;
                _backBufferRtv = null;
            }

            public string Kind { get; }
            public ID3D11Texture2D BackBuffer => _backBuffer;
            public ID3D11RenderTargetView BackBufferRtv => _backBufferRtv;

            public static BenchmarkSurface TryCreate(
                ID3D11Device device,
                int width,
                int height,
                string presenterKind)
            {
                bool dcomp = string.Equals(
                    presenterKind, "dcomp", StringComparison.OrdinalIgnoreCase);
                uint exStyle = dcomp ? WsExNoRedirectionBitmap : 0u;
                IntPtr hwnd = CreateWindowExW(
                    exStyle,
                    "STATIC",
                    "InkCanvasVideoBenchmark",
                    WsPopup,
                    0,
                    0,
                    width,
                    height,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero);
                if (hwnd == IntPtr.Zero)
                    return null;

                IDXGISwapChain1 swapChain = null;
                IDCompositionDevice compositionDevice = null;
                IDCompositionTarget compositionTarget = null;
                IDCompositionVisual rootVisual = null;
                IDCompositionVisual videoVisual = null;
                try
                {
                    using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
                    using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
                    using IDXGIFactory2 factory = adapter.GetParent<IDXGIFactory2>();
                    bool flip = Environment.OSVersion.Version >= new Version(6, 2);
                    var description = new SwapChainDescription1
                    {
                        Width = (uint)width,
                        Height = (uint)height,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        BufferUsage = Usage.RenderTargetOutput,
                        BufferCount = flip ? 2u : 1u,
                        Scaling = Scaling.Stretch,
                        SwapEffect = flip ? SwapEffect.FlipSequential : SwapEffect.Sequential,
                        AlphaMode = dcomp ? AlphaMode.Premultiplied : AlphaMode.Unspecified,
                        Flags = dcomp ? SwapChainFlags.None : SwapChainFlags.None
                    };

                    if (dcomp)
                    {
                        DComp.DCompositionCreateDevice(dxgiDevice, out compositionDevice)
                            .CheckError();
                        compositionDevice.CreateTargetForHwnd(hwnd, true, out compositionTarget)
                            .CheckError();
                        compositionDevice.CreateVisual(out rootVisual).CheckError();
                        compositionDevice.CreateVisual(out videoVisual).CheckError();
                        compositionTarget.SetRoot(rootVisual).CheckError();
                        rootVisual.AddVisual(videoVisual, false, null).CheckError();
                        swapChain = factory.CreateSwapChainForComposition(device, description, null);
                    }
                    else
                    {
                        swapChain = factory.CreateSwapChainForHwnd(
                            device, hwnd, description, null, null);
                    }
                    if (swapChain == null)
                        throw new InvalidOperationException("CreateSwapChain returned null.");
                    videoVisual?.SetContent(swapChain).CheckError();
                    compositionDevice?.Commit().CheckError();

                    ID3D11Texture2D backBuffer = swapChain.GetBuffer<ID3D11Texture2D>(0);
                    var surface = new BenchmarkSurface(
                        hwnd,
                        dcomp ? "dcomp" : "hwnd",
                        swapChain,
                        backBuffer);
                    surface._compositionDevice = compositionDevice;
                    surface._compositionTarget = compositionTarget;
                    surface._rootVisual = rootVisual;
                    surface._videoVisual = videoVisual;
                    surface._backBufferRtv = device.CreateRenderTargetView(backBuffer);
                    try
                    {
                        using IDXGISwapChain2 swapChain2 =
                            swapChain.QueryInterface<IDXGISwapChain2>();
                        swapChain2.MaximumFrameLatency = 1;
                        surface._swapChain2 = swapChain2.QueryInterface<IDXGISwapChain2>();
                    }
                    catch
                    {
                    }
                    return surface;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  surface init failed: " + ex.Message);
                    videoVisual?.Dispose();
                    rootVisual?.Dispose();
                    compositionTarget?.Dispose();
                    compositionDevice?.Dispose();
                    swapChain?.Dispose();
                    DestroyWindow(hwnd);
                    return null;
                }
            }

            public Result Present(uint syncInterval)
            {
                Result result;
                if (_compositionDevice != null)
                {
                    result = _swapChain.Present1(
                        syncInterval,
                        PresentFlags.None,
                        new PresentParameters());
                    if (result.Success)
                        _compositionDevice.Commit();
                }
                else
                {
                    result = _swapChain.Present(syncInterval, PresentFlags.None);
                }
                return result;
            }

            public void Dispose()
            {
                _backBufferRtv?.Dispose();
                _backBufferRtv = null;
                _backBuffer?.Dispose();
                _backBuffer = null;
                _swapChain2?.Dispose();
                _swapChain2 = null;
                _swapChain?.Dispose();
                _swapChain = null;
                _videoVisual?.Dispose();
                _videoVisual = null;
                _rootVisual?.Dispose();
                _rootVisual = null;
                _compositionTarget?.Dispose();
                _compositionTarget = null;
                _compositionDevice?.Dispose();
                _compositionDevice = null;
                if (_hwnd != IntPtr.Zero)
                    DestroyWindow(_hwnd);
            }
        }

        private sealed class FramePipeline : IDisposable
        {
            private readonly ID3D11Device _device;
            private readonly ID3D11DeviceContext _context;
            private readonly BenchmarkSurface _surface;
            private readonly VariantSpec _variant;
            private readonly int _width;
            private readonly int _height;
            private readonly int _sourceStride;
            private ID3D11Texture2D _uploadTexture;
            private ID3D11ShaderResourceView _uploadSrv;
            private ID3D11Texture2D _intermediateTexture;
            private ID3D11VertexShader _shaderVs;
            private ID3D11PixelShader _shaderPs;
            private ID3D11RasterizerState _rasterizer;
            private ID3D11VideoProcessorEnumerator _videoEnumerator;
            private ID3D11VideoProcessor _videoProcessor;
            private ID3D11VideoProcessorInputView _videoInput;
            private ID3D11VideoProcessorOutputView _videoOutput;
            private ID3D11VideoContext _videoContext;

            private FramePipeline(
                ID3D11Device device,
                ID3D11DeviceContext context,
                BenchmarkSurface surface,
                VariantSpec variant,
                int width,
                int height,
                int sourceStride)
            {
                _device = device;
                _context = context;
                _surface = surface;
                _variant = variant;
                _width = width;
                _height = height;
                _sourceStride = sourceStride;
            }

            public int BufferBytes => checked(_sourceStride * _height);
            public string Description =>
                $"{_variant.Format}/{_variant.Upload}/{_variant.Render}/{_variant.Dispatch}";

            public static FramePipeline TryCreate(
                ID3D11Device device,
                ID3D11DeviceContext context,
                BenchmarkSurface surface,
                VariantSpec variant,
                int width,
                int height,
                int sourceStride)
            {
                var pipeline = new FramePipeline(
                    device, context, surface, variant, width, height, sourceStride);
                if (!pipeline.Initialize())
                {
                    pipeline.Dispose();
                    return null;
                }
                return pipeline;
            }

            private bool Initialize()
            {
                bool videoProcessorInput =
                    _variant.Render == RenderMode.VideoProcessorYuy2;
                if (videoProcessorInput
                    && _variant.Upload != UploadMode.UpdateSubresource)
                {
                    return false;
                }
                ResourceUsage usage = _variant.Upload == UploadMode.MapDynamic
                    ? ResourceUsage.Dynamic
                    : ResourceUsage.Default;
                CpuAccessFlags cpuAccess = _variant.Upload == UploadMode.MapDynamic
                    ? CpuAccessFlags.Write
                    : CpuAccessFlags.None;
                Format uploadFormat;
                if (_variant.Format == SourceFormat.Bgrx)
                    uploadFormat = Format.B8G8R8A8_UNorm;
                else if (_variant.Render == RenderMode.VideoProcessorYuy2)
                    uploadFormat = Format.YUY2;
                else
                    uploadFormat = Format.R8G8_UNorm;

                _uploadTexture = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)_width,
                    Height = (uint)_height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = uploadFormat,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = usage,
                    BindFlags = videoProcessorInput
                        ? BindFlags.None
                        : BindFlags.ShaderResource,
                    CPUAccessFlags = cpuAccess,
                    MiscFlags = ResourceOptionFlags.None
                });
                if (_variant.Render == RenderMode.ShaderYuy2)
                    _uploadSrv = _device.CreateShaderResourceView(_uploadTexture);

                if (_variant.Render == RenderMode.CopyViaIntermediate)
                {
                    _intermediateTexture = _device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = (uint)_width,
                        Height = (uint)_height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                        CPUAccessFlags = CpuAccessFlags.None,
                        MiscFlags = ResourceOptionFlags.None
                    });
                }

                if (_variant.Render == RenderMode.ShaderYuy2)
                {
                    if (!InitializeShader())
                        return false;
                }
                else if (_variant.Render == RenderMode.VideoProcessorYuy2)
                {
                    if (!InitializeVideoProcessor())
                        return false;
                }
                else if (_variant.Format == SourceFormat.Yuy2)
                {
                    return false;
                }
                return true;
            }

            private bool InitializeShader()
            {
                const string shaderSource = @"
Texture2D<float2> gSource : register(t0);

struct VSOutput
{
    float4 Position : SV_Position;
    float2 TexCoord : TEXCOORD0;
};

VSOutput VSMain(uint vertexId : SV_VertexID)
{
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    VSOutput output;
    output.TexCoord = uv;
    output.Position = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return output;
}

float4 PSMain(VSOutput input) : SV_Target
{
    uint width = __WIDTH__;
    uint height = __HEIGHT__;
    uint x = min((uint)(input.TexCoord.x * width), width - 1);
    uint y = min((uint)(input.TexCoord.y * height), height - 1);
    uint px = x & ~1u;
    float yv = gSource.Load(int3(x, y, 0)).x;
    float uv = gSource.Load(int3(px, y, 0)).y;
    float vv = gSource.Load(int3(px + 1, y, 0)).y;
    float yy = (yv - 16.0 / 255.0) * 1.164;
    float u = uv - 0.5;
    float v = vv - 0.5;
    float3 rgb = float3(
        yy + 1.596 * v,
        yy - 0.391 * u - 0.813 * v,
        yy + 2.018 * u);
    return float4(saturate(rgb), 1.0);
}
";
                string source = shaderSource
                    .Replace("__WIDTH__", _width.ToString(CultureInfo.InvariantCulture))
                    .Replace("__HEIGHT__", _height.ToString(CultureInfo.InvariantCulture));
                byte[] vs = Compiler.Compile(
                    source, "VSMain", "SyntheticYuy2.hlsl", "vs_4_0").ToArray();
                byte[] ps = Compiler.Compile(
                    source, "PSMain", "SyntheticYuy2.hlsl", "ps_4_0").ToArray();
                _shaderVs = _device.CreateVertexShader(vs);
                _shaderPs = _device.CreatePixelShader(ps);
                _rasterizer = _device.CreateRasterizerState(new RasterizerDescription
                {
                    FillMode = FillMode.Solid,
                    CullMode = CullMode.None,
                    DepthClipEnable = false,
                    ScissorEnable = false
                });
                return true;
            }

            private bool InitializeVideoProcessor()
            {
                string stage = "query";
                try
                {
                    using ID3D11VideoDevice videoDevice =
                        _device.QueryInterface<ID3D11VideoDevice>();
                    _videoContext = _context.QueryInterface<ID3D11VideoContext>();
                    stage = "enumerator";
                    var content = new VideoProcessorContentDescription
                    {
                        InputFrameFormat = VideoFrameFormat.Progressive,
                        InputFrameRate = new Rational(60, 1),
                        InputWidth = (uint)_width,
                        InputHeight = (uint)_height,
                        OutputFrameRate = new Rational(60, 1),
                        OutputWidth = (uint)_width,
                        OutputHeight = (uint)_height,
                        Usage = VideoUsage.PlaybackNormal
                    };
                    _videoEnumerator = videoDevice.CreateVideoProcessorEnumerator(content);
                    stage = "format-check";
                    VideoProcessorFormatSupport inputSupport =
                        _videoEnumerator.CheckVideoProcessorFormat(Format.YUY2);
                    VideoProcessorFormatSupport outputSupport =
                        _videoEnumerator.CheckVideoProcessorFormat(Format.B8G8R8A8_UNorm);
                    if ((inputSupport & VideoProcessorFormatSupport.Input) == 0
                        || (outputSupport & VideoProcessorFormatSupport.Output) == 0)
                    {
                        return false;
                    }
                    stage = "processor";
                    _videoProcessor = videoDevice.CreateVideoProcessor(_videoEnumerator, 0);
                    stage = "input-view";
                    var inputDesc = new VideoProcessorInputViewDescription
                    {
                        ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                        Texture2D = new Texture2DVideoProcessorInputView
                        {
                            MipSlice = 0,
                            ArraySlice = 0
                        }
                    };
                    _videoInput = videoDevice.CreateVideoProcessorInputView(
                        _uploadTexture, _videoEnumerator, inputDesc);
                    stage = "output-view";
                    var outputDesc = new VideoProcessorOutputViewDescription
                    {
                        ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                        Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 }
                    };
                    _videoOutput = videoDevice.CreateVideoProcessorOutputView(
                        _surface.BackBuffer, _videoEnumerator, outputDesc);
                    stage = "source-rect";
                    _videoContext.VideoProcessorSetStreamFrameFormat(
                        _videoProcessor, 0, VideoFrameFormat.Progressive);
                    _videoContext.VideoProcessorSetStreamSourceRect(
                        _videoProcessor, 0, true,
                        new RawRect(0, 0, _width, _height));
                    _videoContext.VideoProcessorSetStreamDestRect(
                        _videoProcessor, 0, true,
                        new RawRect(0, 0, _width, _height));
                    stage = "output-rect";
                    _videoContext.VideoProcessorSetOutputTargetRect(
                        _videoProcessor, true,
                        new RawRect(0, 0, _width, _height));
                    return true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine(
                        $"  VideoProcessor disabled at {stage}: " +
                        ex.GetBaseException().Message);
                    return false;
                }
            }

            public void UploadAndRender(IntPtr source)
            {
                Upload(source);
                Render();
            }

            public void Upload(IntPtr source)
            {
                if (_variant.Upload == UploadMode.MapDynamic)
                {
                    MappedSubresource mapped = _context.Map(
                        _uploadTexture, 0, MapMode.WriteDiscard);
                    try
                    {
                        int rowBytes = _variant.Format == SourceFormat.Yuy2
                            ? _width * 2
                            : _width * 4;
                        for (int y = 0; y < _height; y++)
                        {
                            CopyMemory(
                                IntPtr.Add(mapped.DataPointer, checked((int)mapped.RowPitch * y)),
                                IntPtr.Add(source, y * _sourceStride),
                                (nuint)rowBytes);
                        }
                    }
                    finally
                    {
                        _context.Unmap(_uploadTexture, 0);
                    }
                }
                else
                {
                    _context.UpdateSubresource(
                        _uploadTexture,
                        0,
                        null,
                        source,
                        (uint)_sourceStride,
                        0);
                }
            }

            public void Render()
            {
                switch (_variant.Render)
                {
                    case RenderMode.CopyDirect:
                        _context.CopyResource(_surface.BackBuffer, _uploadTexture);
                        break;
                    case RenderMode.CopyViaIntermediate:
                        _context.CopyResource(_intermediateTexture, _uploadTexture);
                        _context.CopyResource(_surface.BackBuffer, _intermediateTexture);
                        break;
                    case RenderMode.ShaderYuy2:
                        DrawYuy2Shader();
                        break;
                    case RenderMode.VideoProcessorYuy2:
                        BlitYuy2VideoProcessor();
                        break;
                }
            }

            public ID3D11Query CreateEndQuery() =>
                _device.CreateQuery(new QueryDescription { QueryType = QueryType.Event });

            public void EndQuery(ID3D11Query query) => _context.End(query);

            private void DrawYuy2Shader()
            {
                _context.OMSetRenderTargets(_surface.BackBufferRtv);
                _context.RSSetViewport(0, 0, _width, _height);
                _context.RSSetState(_rasterizer);
                _context.IASetInputLayout(null);
                _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                _context.VSSetShader(_shaderVs);
                _context.PSSetShader(_shaderPs);
                _context.PSSetShaderResource(0, _uploadSrv);
                _context.Draw(3, 0);
                _context.PSSetShaderResource(0, null);
                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
            }

            private void BlitYuy2VideoProcessor()
            {
                var stream = new VideoProcessorStream
                {
                    Enable = true,
                    InputSurface = _videoInput
                };
                _videoContext.VideoProcessorBlt(
                    _videoProcessor,
                    _videoOutput,
                    0,
                    1,
                    new[] { stream });
            }

            public string ReadCenterPixel()
            {
                using ID3D11Texture2D staging = _device.CreateTexture2D(
                    new Texture2DDescription
                    {
                        Width = 1,
                        Height = 1,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Staging,
                        BindFlags = BindFlags.None,
                        CPUAccessFlags = CpuAccessFlags.Read,
                        MiscFlags = ResourceOptionFlags.None
                    });
                _context.CopySubresourceRegion(
                    staging,
                    0,
                    0,
                    0,
                    0,
                    _surface.BackBuffer,
                    0,
                    new Box(_width / 2, _height / 2, 0, _width / 2 + 1, _height / 2 + 1, 1));
                MappedSubresource mapped = _context.Map(staging, 0, MapMode.Read);
                try
                {
                    byte b = Marshal.ReadByte(mapped.DataPointer, 0);
                    byte g = Marshal.ReadByte(mapped.DataPointer, 1);
                    byte r = Marshal.ReadByte(mapped.DataPointer, 2);
                    byte a = Marshal.ReadByte(mapped.DataPointer, 3);
                    return $"({b},{g},{r},{a})";
                }
                finally
                {
                    _context.Unmap(staging, 0);
                }
            }

            public void Dispose()
            {
                _videoOutput?.Dispose();
                _videoInput?.Dispose();
                _videoProcessor?.Dispose();
                _videoEnumerator?.Dispose();
                _videoContext?.Dispose();
                _rasterizer?.Dispose();
                _shaderPs?.Dispose();
                _shaderVs?.Dispose();
                _intermediateTexture?.Dispose();
                _uploadSrv?.Dispose();
                _uploadTexture?.Dispose();
            }
        }

        private sealed class GpuLatencyObserver : IDisposable
        {
            private readonly ID3D11DeviceContext _context;
            private readonly ConcurrentQueue<PendingQuery> _pending = new();
            private readonly Thread _thread;
            private readonly List<double> _latencies = new();
            private readonly object _latencyLock = new();
            private readonly ManualResetEventSlim _finished = new(false);
            private volatile bool _completed;

            public GpuLatencyObserver(
                ID3D11DeviceContext context,
                FramePipeline pipeline)
            {
                _context = context;
                _thread = new Thread(Run)
                {
                    IsBackground = true,
                    Name = "SyntheticGpuLatencyObserver"
                };
                _thread.Start();
            }

            public IEnumerable<double> Latencies
            {
                get
                {
                    lock (_latencyLock)
                        return _latencies.ToArray();
                }
            }

            public void Enqueue(ID3D11Query query, long captureTick)
            {
                _pending.Enqueue(new PendingQuery
                {
                    Query = query,
                    CaptureTick = captureTick
                });
            }

            private void Run()
            {
                try
                {
                    while (true)
                    {
                        if (_pending.TryDequeue(out PendingQuery pending))
                        {
                            while (true)
                            {
                                bool ready = _context.GetData(
                                    pending.Query,
                                    AsyncGetDataFlags.DoNotFlush,
                                    out int done);
                                if (ready && done != 0)
                                    break;
                                Thread.Sleep(1);
                            }
                            double latency = ElapsedMs(pending.CaptureTick);
                            lock (_latencyLock)
                                _latencies.Add(latency);
                            pending.Query.Dispose();
                            continue;
                        }

                        if (_completed)
                            break;
                        Thread.Yield();
                    }
                }
                finally
                {
                    _finished.Set();
                }
            }

            public void CompleteAndWait()
            {
                if (_completed)
                    return;
                _completed = true;
                _finished.Wait(TimeSpan.FromSeconds(10));
            }

            public void Dispose()
            {
                CompleteAndWait();
                while (_pending.TryDequeue(out PendingQuery pending))
                    pending.Query.Dispose();
                _finished.Dispose();
            }

            private struct PendingQuery
            {
                public ID3D11Query Query;
                public long CaptureTick;
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        private static extern void CopyMemory(
            IntPtr destination,
            IntPtr source,
            nuint length);

        [DllImport("kernel32.dll", EntryPoint = "RtlFillMemory")]
        private static extern void FillMemory(
            IntPtr destination,
            UIntPtr length,
            byte fill);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            uint exStyle,
            string className,
            string windowName,
            uint style,
            int x,
            int y,
            int width,
            int height,
            IntPtr parent,
            IntPtr menu,
            IntPtr instance,
            IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hwnd);
    }
}
