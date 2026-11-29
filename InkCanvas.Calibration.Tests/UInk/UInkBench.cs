using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkBench
    {
        private const int PointsPerInk = 200;
        private const int PngSize = 512;
        private static readonly DateTimeOffset ArchiveTime = new(2026, 11, 24, 0, 0, 0, TimeSpan.Zero);

        private readonly record struct Workload(string Name, uint Pages, uint InksPerPage, bool Media);
        private readonly record struct Sample(double TotalMs, UInkTestTimings Stages, long AllocatedBytes);

        public static int Run(string outDir, int rounds, ushort version)
        {
            var suite = new UInkSuite("bench");
            if (!suite.Test("OutputDirectory", _ => Directory.CreateDirectory(outDir))) return suite.Finish();

            var workloads = new[]
            {
                new Workload("A-single-page", 1, 5000, false),
                new Workload("B-whiteboard", 50, 100, false),
                new Workload("C-whiteboard-media", 50, 100, true),
            };
            var rows = new List<string>();
            foreach (var workload in workloads)
                suite.Test(workload.Name, c => Measure(c, outDir, workload, rounds, version, rows));

            Console.WriteLine(FormattableString.Invariant($"UInk {version}, {rounds} measured rounds after 1 warm-up (median / max)"));
            Console.WriteLine("| Workload | Total ms | Read bytes ms | Decode ms | Map to pages ms | Build strokes ms | Current-thread bytes |");
            Console.WriteLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");
            foreach (string row in rows) Console.WriteLine(row);
            return suite.Finish();
        }

        private static void Measure(UInkChecks c, string outDir, Workload workload, int rounds,
            ushort version, List<string> rows)
        {
            string path = Path.Combine(outDir, FormattableString.Invariant($"uink-bench-v{version}-{workload.Name}.uink"));
            Generate(path, workload, version);
            CheckLoad(c, UInkTestApi.LoadTimed(path).Result, workload, version);

            var samples = new Sample[rounds];
            for (int i = 0; i < samples.Length; i++)
            {
                var clock = new Stopwatch();
                long before = GC.GetAllocatedBytesForCurrentThread();
                clock.Start();
                var (result, stages) = UInkTestApi.LoadTimed(path);
                clock.Stop();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                samples[i] = new Sample(clock.Elapsed.TotalMilliseconds, stages, allocated);
                c.That(result.Status != UInkTestStatus.Rejected, $"round {i + 1} rejected: {result.Error}");
            }

            rows.Add($"| {workload.Name} | {Summary(samples, s => s.TotalMs)} | " +
                $"{Summary(samples, s => s.Stages.ReadBytesMs)} | {Summary(samples, s => s.Stages.DecodeMs)} | " +
                $"{Summary(samples, s => s.Stages.MapToPagesMs)} | {Summary(samples, s => s.Stages.BuildStrokesMs)} | " +
                $"{Summary(samples, s => s.AllocatedBytes, "F1")} |");
        }

        private static void CheckLoad(UInkChecks c, UInkTestLoadResult result, Workload workload, ushort version)
        {
            c.That(result.Status != UInkTestStatus.Rejected, "warm-up rejected: " + result.Error);
            c.Equal<int?>(version, result.HeaderVersion, "benchmark version");
            c.Equal((int)workload.Pages, result.Pages.Count, "benchmark page count");
            int inks = 0, points = 0, media = 0;
            foreach (var page in result.Pages)
                foreach (var item in page.Items)
                {
                    if (item.Kind == UInkTestItemKind.Ink)
                    {
                        inks++;
                        points += item.PointCount;
                    }
                    else if (item.Kind == UInkTestItemKind.Media && item.MediaResourceAvailable) media++;
                }
            c.Equal((int)(workload.Pages * workload.InksPerPage), inks, "benchmark inks");
            c.Equal(1_000_000, points, "benchmark points");
            c.Equal(workload.Media ? (int)workload.Pages : 0, media, "benchmark media resources");
        }

        private static string Summary(Sample[] samples, Func<Sample, double> value, string format = "F3")
        {
            double[] sorted = samples.Select(value).ToArray();
            Array.Sort(sorted);
            int mid = sorted.Length / 2;
            double median = (sorted.Length % 2 != 0) ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
            return median.ToString(format, System.Globalization.CultureInfo.InvariantCulture) + " / " +
                sorted[^1].ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static void Generate(string path, Workload workload, ushort version)
        {
            var resources = workload.Media ? WriteResources(path + ".extra", (int)workload.Pages) : null;
            using var stream = File.Create(path);
            var encoder = new UInkTestEncoder(stream);
            bool whiteboard = workload.Pages > 1;
            encoder.Header(version, workload.Pages);
            if (whiteboard) encoder.HeaderExtension();

            // 重用点缓冲区。每页编号从 0 开始，媒体与每条 Ink 各自一个撤回组。
            var points = new UInkTestPoint[PointsPerInk];
            for (uint page = 0; page < workload.Pages; page++)
            {
                encoder.Canvas(page, whiteboard);
                uint firstInkId = 0;
                if (resources != null)
                {
                    encoder.Media(0, 0, resources[(int)page]);
                    firstInkId = 1;
                }

                for (uint ink = 0; ink < workload.InksPerPage; ink++)
                {
                    float x0 = (ink % 16) * 50;
                    float y0 = (ink % 64) * 12;
                    for (int point = 0; point < points.Length; point++)
                        points[point] = new UInkTestPoint(x0 + point * 1.5f, y0 + point % 12, 4 + point % 5);
                    uint id = firstInkId + ink;
                    encoder.Ink(id, id, 0x3666D9, points);
                }
            }
        }

        public static void WriteResources(string path, string[] names) => WriteResources(path, names.Length, names);

        private static string[] WriteResources(string path, int count, string[] names = null)
        {
            var paths = new string[count];
            var pixels = new byte[PngSize * PngSize * 4];
            using var stream = File.Create(path);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            for (int image = 0; image < count; image++)
            {
                byte[] png = EncodePng(pixels, image);
                string name = names == null ? "media/" + Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant() + ".png" : names[image];
                paths[image] = name;
                // PNG 已压缩，固定归档时间以便重复生成同一组素材。
                var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
                entry.LastWriteTime = ArchiveTime;
                using var entryStream = entry.Open();
                entryStream.Write(png, 0, png.Length);
            }
            return paths;
        }

        private static byte[] EncodePng(byte[] pixels, int image)
        {
            for (int y = 0; y < PngSize; y++)
                for (int x = 0; x < PngSize; x++)
                {
                    int at = (y * PngSize + x) * 4;
                    pixels[at] = (byte)(x ^ y);
                    pixels[at + 1] = (byte)(y + image);
                    pixels[at + 2] = (byte)(x * 3 + image * 17);
                    pixels[at + 3] = 255;
                }

            var bitmap = BitmapSource.Create(PngSize, PngSize, 96, 96, PixelFormats.Bgra32, null, pixels, PngSize * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
    }
}
