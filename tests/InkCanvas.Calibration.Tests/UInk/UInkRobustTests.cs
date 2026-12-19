using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using static InkCanvas.Calibration.Tests.UInk.UInkTestItemKind;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkRobustTests
    {
        private const int VariantCount = 64;
        private static readonly UInkTestPoint[] Points = { new(20, 40, 4), new(90, 40, 5) };
        private const uint FirstColor = 0x2456CD, MiddleColor = 0x24623E, LastColor = 0xB52943;

        public static int Run(string directory)
        {
            var suite = new UInkSuite("robust");
            var inputs = Array.Empty<string>();
            if (suite.Test("MutationInputs", c =>
            {
                inputs = Directory.GetFiles(directory, "*.uink");
                Array.Sort(inputs, StringComparer.Ordinal);
                c.That(inputs.Length > 0, "no .uink fixtures found");
            }))
                foreach (string input in inputs)
                    suite.Test("Mutations " + Path.GetFileName(input), c => Mutations(c, input));

            suite.Test("UnknownType7", c => BetweenInks(c, e => e.Unknown(), middleVisible: false, skipped: true, lastContentId: 1));
            suite.Test("InvalidInkField", c => BetweenInks(c,
                e => e.Ink(1, 1, MiddleColor, Points, UInkTestInkFault.InvalidWidth), middleVisible: false, skipped: true));
            suite.Test("DuplicateKnownKey", c => BetweenInks(c,
                e => e.Ink(1, 1, MiddleColor, Points, UInkTestInkFault.DuplicateInkType), middleVisible: false, skipped: true));
            suite.Test("HeterogeneousExtra", c => BetweenInks(c,
                e => e.Ink(1, 1, MiddleColor, Points, UInkTestInkFault.HeterogeneousExtra), middleVisible: true, skipped: false));
            suite.Test("Version9Rejected", c => HeaderCase(c, 9, UInkTestEncoder.HeaderGuid, accepted: false));
            suite.Test("Version19Accepted", c => HeaderCase(c, 19, UInkTestEncoder.HeaderGuid, accepted: true));
            suite.Test("Version20Rejected", c => HeaderCase(c, 20, UInkTestEncoder.HeaderGuid, accepted: false));
            suite.Test("MalformedUuidRejected", c => HeaderCase(c, 10, "zfffffff-0000-4000-8000-000000000000", accepted: false));
            suite.Test("LastValidClear", LastValidClear);
            suite.Test("MixedUndoGroup", MixedUndoGroup);
            return suite.Finish();
        }

        private static void Mutations(UInkChecks c, string input)
        {
            byte[] bytes = File.ReadAllBytes(input);
            c.That(bytes.Length > 0, "fixture is empty");
            if (bytes.Length == 0) return;
            WithScratch(path =>
            {
                if (File.Exists(input + ".extra")) File.Copy(input + ".extra", path + ".extra");
                using var loader = new DeadlineLoader();
                for (int i = 0; i < VariantCount; i++)
                {
                    // 包含空文件，最大长度为原文件减 1，避免把未截断文件计入变体。
                    int length = (int)((long)(bytes.Length - 1) * i / (VariantCount - 1));
                    using (var stream = File.Create(path)) stream.Write(bytes, 0, length);
                    if (!loader.TryLoad(c, path, $"truncate at {length}", out _)) return;
                }

                var random = new Random(0x51C6);
                var visited = new HashSet<int>();
                for (int i = 0; i < VariantCount; i++)
                {
                    int position;
                    do { position = random.Next(bytes.Length); }
                    while (visited.Count < bytes.Length && !visited.Add(position));

                    byte mask = (byte)(1 << random.Next(8));
                    bytes[position] ^= mask;
                    File.WriteAllBytes(path, bytes);
                    bytes[position] ^= mask;
                    if (!loader.TryLoad(c, path, $"flip at {position}, mask 0x{mask:x2}", out _)) return;
                }
            });
        }

        private static void BetweenInks(UInkChecks c, Action<UInkTestEncoder> middle, bool middleVisible, bool skipped, uint lastContentId = 2)
        {
            Synthetic(c, 11, UInkTestEncoder.HeaderGuid, encoder =>
            {
                encoder.Ink(0, 0, FirstColor, Points);
                middle(encoder);
                encoder.Ink(lastContentId, lastContentId, LastColor, Points);
            }, result =>
            {
                CheckInks(c, result, middleVisible ? new[] { FirstColor, MiddleColor, LastColor } : new[] { FirstColor, LastColor });
                c.Equal(1, result.Pages.Count, "Canvas scope survived the middle block");
                c.Equal(skipped ? 1 : 0, result.SkippedBlocks, "skipped block count");
                if (skipped) c.That(result.RequiresSaveAs, "skipped content requires Save As");
                c.That(!result.Truncated && !result.StoppedOnCorruption, "complete block must not cause stream recovery");
            });
        }

        private static void HeaderCase(UInkChecks c, ushort version, string guid, bool accepted)
        {
            Synthetic(c, version, guid, encoder => encoder.Ink(0, 0, FirstColor, Points), result =>
            {
                if (accepted)
                {
                    c.Equal<int?>(version, result.HeaderVersion, "accepted Header version");
                    c.Equal(guid, result.HeaderGuid, "accepted Header GUID");
                    CheckInks(c, result, new[] { FirstColor });
                }
                else
                {
                    c.Equal(UInkTestStatus.Rejected, result.Status, "invalid Header status");
                    c.Equal(0, result.Pages.Count, "invalid Header does not expose pages");
                }
            });
        }

        private static void LastValidClear(UInkChecks c)
        {
            Synthetic(c, 11, UInkTestEncoder.HeaderGuid, e =>
            {
                e.Ink(0, 0, FirstColor, Points);
                e.Clear(1, 1);
                e.Shape(2, 2, MiddleColor);
                e.Clear(3, 3);
                e.Ink(4, 4, MiddleColor, Points);
                e.Clear(5, 4); // CLEAR-4/12：与上一条笔迹共组，无效。
                e.Ink(6, 5, LastColor, Points);
            }, result =>
            {
                CheckInks(c, result, new[] { MiddleColor, LastColor });
                c.That(result.RequiresSaveAs, "Clear fallback requires Save As");
            });
        }

        private static void MixedUndoGroup(UInkChecks c)
        {
            Synthetic(c, 11, UInkTestEncoder.HeaderGuid, e =>
            {
                e.Media(0, 0, "image.png");
                e.Ink(1, 1, FirstColor, Points);
                e.Shape(2, 1, MiddleColor);
                e.Media(3, 1, "image.png");
                e.Ink(4, 2, LastColor, Points);
            }, result =>
            {
                c.That(result.Status != UInkTestStatus.Rejected, "mixed group load: " + result.Error);
                c.Equal(1, result.Pages.Count, "mixed group page count");
                if (result.Pages.Count == 0) return;
                var page = result.Pages[0];
                c.Equal(3, page.UndoGroupCount, "mixed group undo count");
                var kinds = new[] { Media, Ink, Shape, Media, Ink };
                var ordinals = new[] { 0u, 1u, 1u, 1u, 2u };
                c.Equal(kinds.Length, page.Items.Count, "mixed group item count");
                for (int i = 0; i < Math.Min(kinds.Length, page.Items.Count); i++)
                {
                    c.Equal(kinds[i], page.Items[i].Kind, $"mixed item {i} kind");
                    c.Equal(ordinals[i], page.Items[i].UndoGroupOrdinal, $"mixed item {i} undo group");
                }
            }, addResource: true);
        }

        private static void Synthetic(UInkChecks c, ushort version, string guid, Action<UInkTestEncoder> content,
            Action<UInkTestLoadResult> check, bool addResource = false)
        {
            WithScratch(path =>
            {
                using (var stream = File.Create(path))
                {
                    var encoder = new UInkTestEncoder(stream);
                    encoder.Header(version, 1, guid);
                    encoder.Canvas(0);
                    content(encoder);
                }
                if (addResource) UInkBench.WriteResources(path + ".extra", new[] { "image.png" });
                using var loader = new DeadlineLoader();
                if (loader.TryLoad(c, path, "synthetic load", out var result) && result != null) check(result);
            });
        }

        private static void CheckInks(UInkChecks c, UInkTestLoadResult result, uint[] colors)
        {
            c.That(result.Status is UInkTestStatus.Ok or UInkTestStatus.Recovered, "load result: " + result.Status + " " + result.Error);
            c.Equal(1, result.Pages.Count, "page count");
            if (result.Pages.Count == 0) return;
            var items = result.Pages[0].Items;
            c.Equal(colors.Length, items.Count, "visible item count");
            for (int i = 0; i < Math.Min(colors.Length, items.Count); i++)
            {
                c.Equal(Ink, items[i].Kind, $"item {i} kind");
                c.Equal(colors[i], items[i].ColorRgb, $"item {i} RGB");
                c.Equal(Points.Length, items[i].PointCount, $"item {i} point count");
            }
        }

        private static void WithScratch(Action<string> action)
        {
            string directory = Path.Combine(Path.GetTempPath(), "ICC-UInk-robust-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "sample.uink");
            try { action(path); }
            finally
            {
                File.Delete(path);
                File.Delete(path + ".extra");
                Directory.Delete(directory);
            }
        }

        private sealed class DeadlineLoader : IDisposable
        {
            private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);
            private readonly BlockingCollection<Action> _queue = new(1);
            private readonly Thread _worker;

            public DeadlineLoader()
            {
                // WPF 物化保持在 STA。独立 watchdog 能在 Load 卡住时让套件继续。
                _worker = new Thread(Work) { IsBackground = true };
                _worker.SetApartmentState(ApartmentState.STA);
                UInkSuites.ObserveWorker(_worker);
                _worker.Start();
            }

            private void Work()
            {
                try
                {
                    foreach (var request in _queue.GetConsumingEnumerable()) request();
                }
                finally
                {
                    // WPF 解码可能在这个 STA 创建 Dispatcher，随 worker 一起释放。
                    System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
                }
            }

            public bool TryLoad(UInkChecks c, string path, string label, out UInkTestLoadResult result)
            {
                result = null;
                var completion = new TaskCompletionSource<(UInkTestLoadResult Result, Exception Error, TimeSpan Elapsed)>();
                _queue.Add(() =>
                {
                    var clock = Stopwatch.StartNew();
                    try { completion.SetResult((UInkTestApi.Load(path), null, clock.Elapsed)); }
                    catch (Exception ex) { completion.SetResult((null, ex, clock.Elapsed)); }
                });
                if (!completion.Task.Wait(Limit))
                {
                    c.That(false, label + " exceeded 2 s; remaining mutations of this fixture were stopped");
                    return false;
                }

                var timed = completion.Task.Result;
                c.That(timed.Elapsed <= Limit, label + " exceeded 2 s inside Load");
                c.That(timed.Error == null, label + " threw: " + timed.Error);
                if (timed.Error == null) c.That(timed.Result != null, label + " returned null");
                result = timed.Result;
                return true;
            }

            public void Dispose()
            {
                _queue.CompleteAdding();
                if (_worker.Join(50)) _queue.Dispose();
            }
        }
    }
}
