using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Serialization;
using System.Xml.Linq;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;
using InkCanvasPPTAgent.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InkCanvas.Calibration.Tests.UInk
{
    public class ExportShowProxy : DispatchProxy
    {
        protected override object Invoke(MethodInfo method, object[] args) => method.Name switch
        {
            "get_IsConnected" or "get_IsInSlideShow" => true,
            "get_SlidesCount" => 2,
            "GetCurrentSlideNumber" => 1,
            "get_PPTApplication" => null,
            _ => throw new NotSupportedException(method.Name)
        };
    }

    internal static class UInkPptTests
    {
        internal static void Register(UInkSuite suite)
        {
            suite.Test(nameof(SlideReorderAndDeletion), SlideReorderAndDeletion);
            suite.Test(nameof(ForeignSlideAndIndexFallback), ForeignSlideAndIndexFallback);
            suite.Test(nameof(LegacyStorageSharesSlideInk), LegacyStorageSharesSlideInk);
            suite.Test(nameof(FlipIgnoresFullMapAndStaleDecode), FlipIgnoresFullMapAndStaleDecode);
            suite.Test(nameof(PartialSlideIdCapture), PartialSlideIdCapture);
            suite.Test(nameof(LegacyExportsAfterSlideRevisit), LegacyExportsAfterSlideRevisit);
            suite.Test(nameof(EndingBeforeRestorePreservesArchive), EndingBeforeRestorePreservesArchive);
            suite.Test(nameof(FailedRestoreSavesNewInkBesideArchive), FailedRestoreSavesNewInkBesideArchive);
            suite.Test(nameof(LossyRestoreOnlyCopiesChangedContent), LossyRestoreOnlyCopiesChangedContent);
            suite.Test(nameof(ClearedRestoredArchiveCanReplaceOriginal), ClearedRestoredArchiveCanReplaceOriginal);
            suite.Test(nameof(UInkShowArchiveRestoresAfterReorder), UInkShowArchiveRestoresAfterReorder);
            suite.Test(nameof(UInkShowArchiveKeepsUnboundAndPositionPages), UInkShowArchiveKeepsUnboundAndPositionPages);
            suite.Test(nameof(UInkShowArchiveDoesNotAccumulateUnboundPages), UInkShowArchiveDoesNotAccumulateUnboundPages);
            suite.Test(nameof(LegacyOnlyShowArchiveRestores), LegacyOnlyShowArchiveRestores);
            suite.Test(nameof(UInkShowArchiveWinsOverLegacy), UInkShowArchiveWinsOverLegacy);
            suite.Test(nameof(XmlShowArchiveKeepsLegacyBehavior), XmlShowArchiveKeepsLegacyBehavior);
            suite.Test(nameof(PerSlideMediaOwnership), PerSlideMediaOwnership);
            suite.Test(nameof(AgentContractBothDirections), AgentContractBothDirections);
        }

        private static void SlideReorderAndDeletion(UInkChecks c)
        {
            var original = new PptSlideMap(new[] { 301, 302, 303 });
            var ink = new PptSlideStorage();
            ink.Write(original.Key(1), new byte[] { 12 });
            ink.Write(original.Key(2), new byte[] { 34 });
            var changed = new PptSlideMap(new[] { 303, 301 });
            var pages = changed.CaptureOrder(2, ink.InkedKeys());
            c.Equal(3, pages.Count, "two active pages and deleted page with ink");
            c.That(ink.Read(pages[0]) == null, "no ink inherited at the old position");
            c.Equal((byte)12, ink.Read(pages[1])[0], "ink follows SlideID after reorder");
            var canvases = pages.Select((key, i) => PptSlideMap.CaptureCanvas(UInkTestEncoder.WorkspaceGuid,
                "", UInkTestEncoder.PageGuid((uint)i), key, i + 1, 2)).ToArray();
            c.Equal<int?>(301, canvases[1].SlideId, "moved page keeps SlideID");
            c.Equal<int?>(0, canvases[1].Binding, "explicit SlideID binding");
            c.Equal(0, canvases[1].PageState ?? 0, "moved slide remains active");
            c.Equal<int?>(1, canvases[2].PageState, "deleted slide is Retained");
            c.Equal<int?>(302, canvases[2].SlideId, "retained slide keeps SlideID");
            c.Equal((byte)34, ink.Read(pages[2])[0], "retained ink survives deletion");
        }

        private static void ForeignSlideAndIndexFallback(UInkChecks c)
        {
            c.That(MainWindow.DifferentPptSource("ICC-PPT:A|A|3", "ICC-PPT:B|B|3"), "different ICC presentation hint");
            c.That(!MainWindow.DifferentPptSource("ICC-PPT:A|A|3", "ICC-PPT:A|A|2"), "deletion alone keeps source");
            var slides = new PptSlideMap(new[] { 42, 41, 0 });
            var indexed = PptSlideMap.CaptureCanvas("", "", UInkTestEncoder.PageGuid(2), slides.Key(3), 3, 3);
            c.Equal<int?>(1, indexed.Binding, "missing ID uses position");
            c.Equal<int?>(null, indexed.SlideId, "no synthesized SlideID");
            var byIndex = new UInkPageData { Canvas = indexed, SlideIndex = 3 };
            var moved = new UInkPageData { Canvas = new UInkCanvas { SlideId = 41 } };
            var foreign = new UInkPageData { Canvas = new UInkCanvas { SlideId = 404, PageIndex = 0 } };
            var pages = new List<UInkPageData> { foreign, moved, byIndex };
            var targets = MainWindow.BindPptPages(pages, 3, slides.Resolve);
            c.That(targets.SequenceEqual(new[] { moved, byIndex }), "only successful bindings enter storage");
            c.Equal<int?>(2, moved.SlideIndex, "resolver determines the new position");
            c.That(foreign.IsUnbound && foreign.SlideIndex == null && pages.Contains(foreign),
                "foreign page retained without falling back to pageIndex");
            c.Equal<int?>(404, foreign.SlideId, "original unbound ID is preserved");
            byIndex.Canvas.PageIndex = 1;
            targets = MainWindow.BindPptPages(pages, 3, slides.Resolve);
            c.Equal(0, targets.Count, "colliding ID and position are both excluded");
            c.That(moved.IsUnbound && byIndex.IsUnbound && moved.SlideIndex == null && byIndex.SlideIndex == null,
                "conflict pages have no target index");
        }

        internal static void PreservedPagesRoundtrip(UInkChecks c, string fixture)
        {
            ReopenedDeletedSlideKeepsBothContents(c, fixture);
            var source = UInkIccMapper.BuildPageIndex(UInkReader.Read(fixture), 1, 1, _ => null);
            var context = new UInkCaptureContext { Workspace = source.Workspace, DpiX = 1, DpiY = 1 };
            foreach (var page in source.Pages.Where(p => p.IsUnbound || p.PageKind == 1).Concat(source.RetainedPages))
            {
                // 包括已经物化的未绑定页；另存不能只保留页头。
                page.EnsureMaterialized();
                context.CapturePreservedPptPage(page, "");
            }
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).FullName;
            try
            {
                var path = Path.Combine(dir, "preserved.uink");
                context.Save(path, false);
                var result = UInkIccMapper.BuildPageIndex(UInkReader.Read(path), 1, 1);
                c.Equal(3, result.RetainedPages.Count, "two unresolved pages and the original retained page");
                c.Equal(1, result.Pages.Count, "only EndScreen remains in the display sequence");
                c.Equal(1, result.Pages[0].PageKind, "EndScreen survives save");
                c.Equal<int?>(null, result.Pages[0].SlideId, "EndScreen has no SlideID");
                foreach (var page in result.RetainedPages)
                {
                    var original = source.Pages.Concat(source.RetainedPages).Single(p => p.Canvas.PageGuid == page.Canvas.PageGuid);
                    page.EnsureMaterialized();
                    c.Equal(original.SlideId, page.SlideId, "retained ID survives save");
                    c.Equal(original.FinalStrokes.Count, page.FinalStrokes.Count, "retained ink survives save");
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void ReopenedDeletedSlideKeepsBothContents(UInkChecks c, string fixture)
        {
            int[] ids = { 256, 500 };
            var window = TestShow(new PptSlideMap(ids), out var canvas);
            var manager = typeof(MainWindow).GetField("_pptManager", fields);
            var connected = manager.GetValue(window);
            var agent = new PPTAgentLinkManager();
            PPTState State(int index, int id) => new PPTState { SlideIds = ids, SlideId = id, SlideIndex = index, TotalSlides = ids.Length };
            void Open()
            {
                manager.SetValue(window, agent);
                typeof(PPTAgentLinkManager).GetField("_lastState", fields).SetValue(agent, State(1, 500));
                var projection = UInkIccMapper.BuildPageIndex(UInkReader.Read(fixture), 1, 1);
                typeof(MainWindow).GetMethod("RestoreUInkToPPT", fields).Invoke(window,
                    new object[] { projection, null, new DpiScale(1, 1) });
                manager.SetValue(window, connected);
            }
            void Flip(int pos, int id) => WaitForFlip(window, State(pos, id));

            Open();
            Flip(2, 256);
            c.Equal(1, canvas.Strokes.Count, "imported slide 256 has one stroke");
            canvas.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(61, 14) }));
            ids = new[] { 501, 500 };
            Flip(1, 500);
            Open();
            var context = (UInkCaptureContext)typeof(MainWindow).GetMethod("CaptureUInk", fields).Invoke(window, null);
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                string path = Path.Combine(dir, "reopened.uink");
                context.Save(path, false);
                var read = UInkReader.Read(path);
                var all = read.Document.Canvases.Select(record => record.Canvas).ToList();
                c.That(all.Select(page => (int)page.PageIndex).SequenceEqual(Enumerable.Range(0, all.Count)),
                    "full save uses contiguous indices across all page kinds");
                c.Equal(all.Count, all.Select(page => page.PageGuid).Distinct().Count(), "unique Canvas keys");
                var output = UInkIccMapper.BuildPageIndex(read, 1, 1);
                c.Equal<uint?>(1, output.Workspace.CurrentPageIndex, "current slide 500 is second in final order");
                c.That(output.Pages.Any(page => page.PageKind == 1), "EndScreen survives");
                var copies = output.RetainedPages.Where(page => page.SlideId == 256).ToList();
                foreach (var copy in copies) copy.EnsureMaterialized();
                c.That(copies.Select(page => page.FinalStrokes.Count).OrderBy(n => n).SequenceEqual(new[] { 1, 2 }),
                    "edited deleted slide and reopened original both survive");
            }
            finally
            {
                context.ReleaseResources();
                Directory.Delete(dir, true);
            }
        }

        private sealed class FakeStorage : IPptSlideStorage
        {
            private readonly Dictionary<PptPageKey, byte[]> _ink = new();
            public byte[] Read(PptPageKey key) => _ink.GetValueOrDefault(key);
            public void Write(PptPageKey key, byte[] ink) => _ink[key] = ink;
            public void Clear() => _ink.Clear();
        }

        private static void LegacyStorageSharesSlideInk(UInkChecks c)
        {
            var store = new FakeStorage();
            var slides = new PptSlideMap(new[] { 41, 42 });
            using var legacy = new PPTInkManager(store, i => slides.Key(i));
            var strokes = new StrokeCollection { new Stroke(new StylusPointCollection { new StylusPoint(2, 3) }) };
            store.Write(slides.Key(1), PptSlideStorage.Encode(strokes));
            slides = new PptSlideMap(new[] { 42, 41 });
            c.Equal(0, legacy.LoadSlideStrokes(1).Count, "legacy save sees the empty new first slide");
            c.Equal(1, legacy.LoadSlideStrokes(2).Count, "legacy save sees off-slide live storage");
            legacy.ForceSaveSlideStrokes(1, strokes);
            c.Equal(1, PptSlideStorage.Decode(store.Read(slides.Key(1))).Count, "legacy open feeds page flips");
            legacy.ClearAllStrokes();
            c.That(store.Read(slides.Key(2)) == null, "legacy replacement clears shared storage");
        }

        private const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static MainWindow TestShow(PptSlideMap map, out System.Windows.Controls.InkCanvas canvas)
        {
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            void Set(string field, object value) => typeof(MainWindow).GetField(field, fields).SetValue(window, value);
            void Init(string field)
            {
                var info = typeof(MainWindow).GetField(field, fields);
                info.SetValue(window, Activator.CreateInstance(info.FieldType));
            }

            canvas = new System.Windows.Controls.InkCanvas { Width = 80, Height = 80 };
            canvas.Measure(new Size(80, 80));
            canvas.Arrange(new Rect(0, 0, 80, 80));
            Set("inkCanvas", canvas);
            Set("_pptManager", DispatchProxy.Create<IPPTLinkManager, ExportShowProxy>());
            Set("timeMachine", new TimeMachine());
            Set("_memoryStreams", new PptSlideStorage());
            Init("_archivePages");
            foreach (string name in new[] { "_observedShowKeys", "_observedPositions", "_unclaimedArchivePages", "_pptElements", "_pendingPptMedia",
                "_idsSinceConfirmedMap", "_pptPageGuids", "_preservedPptPages", "_preservedPptGuids", "_pptPageResources", "_quickPanelOwners" })
                Init(name);
            Set("_uinkWorkspaceIds", new string[3]);
            Set("_confirmedSlides", map);
            Set("_showSlides", map);
            Set("_canvasSlide", map.Key(2));
            Set("_currentSlideShowPosition", 1);
            window.IsInPPTPresentationMode = true;
            return window;
        }

        private static void FlipIgnoresFullMapAndStaleDecode(UInkChecks c) => WithShowArchive(async folder =>
        {
            int[] ids = { 41, 42, 43 };
            var show = ArchiveShow(ids, out var canvas, out var agent);
            var mapField = typeof(MainWindow).GetField("_showSlides", fields);
            object originalMap = mapField.GetValue(show);
            var store = (PptSlideStorage)typeof(MainWindow).GetField("_memoryStreams", fields).GetValue(show);
            AddArchiveStroke(canvas, 22);
            var key = PptPageKey.At(2, 42);
            store.Write(key, PptSlideStorage.Encode(canvas.Strokes));
            canvas.Strokes.Clear();
            var decoding = FlipAsync(show, SetArchiveAgentState(agent, ids, 2, null));
            // 不让 UI 泵送解码提交；下一页到达后才释放调度器。
            await FlipAsync(show, SetArchiveAgentState(agent, ids, 3, null));
            await decoding;
            c.That(ReferenceEquals(originalMap, mapField.GetValue(show)), "flips never rebuild the slide table");
            c.Equal(0, canvas.Strokes.Count, "late slide 42 decode cannot draw on slide 43");
            c.Near(22, ArchiveStrokeX(PptSlideStorage.Decode(store.Read(key))), "rapid flip preserves pending ink", 0.02);
        });

        private static void PartialSlideIdCapture(UInkChecks c)
        {
            var window = TestShow(new PptSlideMap(null), out var canvas);
            void Flip(int position, int id, int[] ids) => WaitForFlip(window, new PPTState { SlideIndex = position, SlideId = id, SlideIds = ids, TotalSlides = 2 });
            UInkCaptureContext Capture() => (UInkCaptureContext)typeof(MainWindow).GetMethod("CaptureUInk", fields).Invoke(window, null);
            Flip(1, 301, null);
            canvas.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(8, 4) }));
            Flip(2, 302, null);
            var first = Capture();
            c.That(first.Pages.Select(page => page.Canvas.SlideId).SequenceEqual(new int?[] { 301, 302 }),
                "current-only Agent preserves both observed IDs");
            c.That(first.Pages.All(page => page.Canvas.PageState != 1), "missing table cannot prove deletion");
            first.ReleaseResources();
            Flip(1, 301, new[] { 302, 301 });
            Flip(1, 301, null);
            var last = Capture();
            c.That(last.Pages.Select(page => page.Canvas.SlideId).SequenceEqual(new int?[] { 302, 301 }),
                "transient table failure keeps last confirmed presentation order");
            c.Equal<uint?>(1, last.Workspace.CurrentPageIndex, "currentPageIndex uses the confirmed order");
            last.ReleaseResources();
            c.That(MainWindow.DifferentShow("A/deck.pptx", "deck", "B/deck.pptx", "deck"),
                "equal names and SlideIDs do not imply equal presentations");
        }

        private static void LegacyExportsAfterSlideRevisit(UInkChecks c)
        {
            var window = TestShow(new PptSlideMap(new[] { 42, 41 }), out var canvas);
            var original = MainWindow.Settings;
            var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                MainWindow.Settings = new Settings();
                MainWindow.Settings.Automation.IsSaveStrokesAsUInK = false;
                MainWindow.Settings.PowerPointSettings.EnableSmartMode = false;
                void Add(int x) => canvas.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(x, 4) }));
                void Flip(int position, int? id) => WaitForFlip(window, new PPTState { SlideIndex = position, SlideId = id, TotalSlides = 2,
                        SlideIds = new[] { 42, 41 } });

                Add(10);
                Flip(2, 42);
                c.Equal(0, canvas.Strokes.Count, "B starts blank");
                Add(20);
                Flip(1, 41);
                c.Equal(1, canvas.Strokes.Count, "A restored");
                Add(30);
                // 放映顺序 A、B，文稿顺序 B、A。旧归档按放映位置；逐页导出按文稿索引。
                var folder = Path.Combine(root, "archive");
                window.SaveLegacyArchiveAsync(folder, 2).GetAwaiter().GetResult();
                c.That(Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(x => x)
                    .SequenceEqual(new[] { "0001.icstk", "0002.icstk" }), "HEAD archive file names");
                using (var page = File.OpenRead(Path.Combine(folder, "0001.icstk")))
                    c.Near(10, new StrokeCollection(page)[0].StylusPoints[0].X, "HEAD file 0001 holds A", 0.02);

                foreach (bool clear in new[] { false, true })
                {
                    if (clear) canvas.Strokes.Clear();
                    foreach (var format in new[] { "automation", "xml", "icstk", "zip" })
                    {
                        string dir = Path.Combine(root, clear.ToString(), format);
                        MainWindow.Settings.Automation.AutoSavedStrokesLocation = dir;
                        MainWindow.Settings.Automation.IsSaveStrokesAsXML = format == "xml";
                        MainWindow.Settings.Automation.IsSaveFullPageStrokes = format == "zip";
                        if (format == "automation") window.SaveStrokesForAutomation(dir, false);
                        else window.SaveInkCanvasStrokes(false, true);
                        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                        if (format == "zip")
                        {
                            using var zip = ZipFile.OpenRead(files.Single(f => f.EndsWith(".zip")));
                            c.That(zip.GetEntry("page_0001.icstk") != null, "ZIP contains B");
                            c.Equal(!clear, zip.GetEntry("page_0002.png") != null, "full-page PNG follows live A");
                            var entry = zip.GetEntry("page_0002.icstk");
                            c.Equal(!clear, entry != null, "ZIP follows live A");
                            if (entry != null)
                            {
                                using var stream = entry.Open();
                                using var bytes = new MemoryStream();
                                stream.CopyTo(bytes);
                                c.Equal(2, PptSlideStorage.Decode(bytes.ToArray()).Count, "ZIP includes added stroke");
                            }
                        }
                        else
                        {
                            string ext = format == "xml" ? ".xml" : ".icstk";
                            c.That(files.Any(f => f.EndsWith("_Page-1" + ext)), format + " preserves B");
                            var path = files.SingleOrDefault(f => f.EndsWith("_Page-2" + ext));
                            c.Equal(!clear, path != null, format + " exports live A");
                            if (path != null)
                            {
                                int count = format == "xml" ? XDocument.Load(path).Root.Elements("Stroke").Count()
                                    : PptSlideStorage.Decode(File.ReadAllBytes(path)).Count;
                                c.Equal(2, count, format + " includes added stroke");
                            }
                        }
                    }
                }
                typeof(MainWindow).GetMethod("SaveShowCanvas", fields).Invoke(window, new object[] { 1 });
                window.SaveLegacyArchiveAsync(folder, 2).GetAwaiter().GetResult();
                c.That(!File.Exists(Path.Combine(folder, "0001.icstk")) && File.Exists(Path.Combine(folder, "0002.icstk")),
                    "HEAD removes cleared show position and keeps B");
                Flip(1, null);
                c.Equal(PptPageKey.At(1, null), (PptPageKey)typeof(MainWindow).GetField("_canvasSlide", fields).GetValue(window),
                    "missing current SlideID uses show position even with a complete table");
            }
            finally
            {
                MainWindow.Settings = original;
                Directory.Delete(root, true);
            }
        }

        private static void EndingBeforeRestorePreservesArchive(UInkChecks c) => WithShowArchive(async folder =>
        {
            int[] ids = { 41 };
            var first = ArchiveShow(ids, out var canvas, out _);
            AddArchiveStroke(canvas, 10);
            await first.SavePptShowArchiveAsync(folder, 1);
            var next = ArchiveShow(ids, out _, out _);
            string path = await next.LoadPptShowArchiveAsync(folder, 0);
            byte[] before = File.ReadAllBytes(path);
            var opening = next.RestorePptShowUInkAsync(path, 1);
            typeof(MainWindow).GetField("_pptPresentationEndRequested", fields).SetValue(next, true);
            await next.SavePptShowArchiveAsync(folder, 1);
            await opening;
            c.That(File.ReadAllBytes(path).SequenceEqual(before), "immediate end preserves the previous archive bytes");
            c.Equal(1, Directory.GetFiles(folder, "*.uink").Length, "empty pending restore creates no sibling");
        });

        private static void FailedRestoreSavesNewInkBesideArchive(UInkChecks c) => WithShowArchive(async folder =>
        {
            string path = Path.Combine(folder, "slides.uink");
            byte[] invalid = { 0xff };
            File.WriteAllBytes(path, invalid);
            var show = ArchiveShow(new[] { 41 }, out var canvas, out _);
            await show.RestorePptShowUInkAsync(await show.LoadPptShowArchiveAsync(folder, 0), 1);
            AddArchiveStroke(canvas, 37);
            await show.SavePptShowArchiveAsync(folder, 1);
            c.That(File.ReadAllBytes(path).SequenceEqual(invalid), "failed restore preserves original bytes");
            string sibling = Directory.GetFiles(folder, "*.uink").Single(file => file != path);
            var dpi = VisualTreeHelper.GetDpi(canvas);
            var saved = UInkIccMapper.BuildPageIndex(UInkReader.Read(sibling), dpi.DpiScaleX, dpi.DpiScaleY);
            c.Near(37, ArchiveStrokeX(saved.Pages.Single().FinalStrokes), "sibling contains the new stroke", 0.02);
        });

        private static void LossyRestoreOnlyCopiesChangedContent(UInkChecks c) => WithShowArchive(async folder =>
        {
            int[] ids = { 41 };
            var first = ArchiveShow(ids, out var canvas, out _);
            AddArchiveStroke(canvas, 10);
            await first.SavePptShowArchiveAsync(folder, 1);
            string path = Path.Combine(folder, "slides.uink");
            // FILE-16：有效页后追加截断的 Map，可恢复旧笔迹，但不能覆盖原件。
            using (var append = File.Open(path, FileMode.Append)) append.WriteByte(0x81);
            byte[] before = File.ReadAllBytes(path);
            var next = ArchiveShow(ids, out var restored, out _);
            await next.RestorePptShowUInkAsync(await next.LoadPptShowArchiveAsync(folder, 0), 1);
            c.Equal(1, restored.Strokes.Count, "lossy archive still restores its valid ink");
            await next.SavePptShowArchiveAsync(folder, 1);
            c.Equal(1, Directory.GetFiles(folder, "*.uink").Length, "restored ink alone creates no copy");
            AddArchiveStroke(restored, 40);
            await next.SavePptShowArchiveAsync(folder, 1);
            c.Equal(2, Directory.GetFiles(folder, "*.uink").Length, "new ink creates a sibling");
            c.That(File.ReadAllBytes(path).SequenceEqual(before), "lossy archive stays byte-identical");
        });

        private static void ClearedRestoredArchiveCanReplaceOriginal(UInkChecks c) => WithShowArchive(async folder =>
        {
            int[] ids = { 41 };
            var first = ArchiveShow(ids, out var canvas, out _);
            AddArchiveStroke(canvas, 10);
            await first.SavePptShowArchiveAsync(folder, 1);
            var next = ArchiveShow(ids, out var restored, out _);
            string path = await next.LoadPptShowArchiveAsync(folder, 0);
            await next.RestorePptShowUInkAsync(path, 1);
            c.Equal(1, restored.Strokes.Count, "restore completed before clear");
            restored.Strokes.Clear();
            await next.SavePptShowArchiveAsync(folder, 1);
            c.Equal(0, UInkReader.Read(path).Document.Canvases.Sum(page => page.Blocks.Count), "explicit clear replaces old ink");
            c.Equal(1, Directory.GetFiles(folder, "*.uink").Length, "complete restore needs no sibling");
        });

        private static void UInkShowArchiveRestoresAfterReorder(UInkChecks c) => WithShowArchive(async folder =>
        {
            var show = ArchiveShow(new[] { 41, 42 }, out var canvas, out var agent);
            AddArchiveStroke(canvas, 10);
            FlipArchiveShow(show, agent, new[] { 41, 42 }, 2);
            AddArchiveStroke(canvas, 20);
            show.IsInPPTPresentationMode = false;
            await show.SavePptShowArchiveAsync(folder, 2);

            string main = Path.Combine(folder, "slides.uink");
            c.That(Directory.GetFiles(folder).Select(Path.GetFileName).SequenceEqual(new[] { "slides.uink" }),
                "one UInk file and no per-slide ICSTK");
            var projection = UInkIccMapper.BuildPageIndex(UInkReader.Read(main), 1, 1);
            c.Equal(2, projection.Workspace.WorkspaceType, "archive is a PPT workspace");
            c.That(projection.Pages.Select(page => page.SlideId).SequenceEqual(new int?[] { 41, 42 }) &&
                projection.Pages.All(page => page.Binding == 0), "both slides use SlideID binding");

            var reopened = ArchiveShow(new[] { 42, 41 }, out var restored, out var reopenedAgent);
            var archive = await reopened.LoadPptShowArchiveAsync(folder, 0);
            c.Equal(main, archive, "next show selects the archive");
            reopened.IsInPPTPresentationMode = false;
            c.That(await reopened.RestorePptShowUInkAsync(archive, 2) == PptRestoreNotice(0, 2),
                "both archive slides restored");
            c.Near(20, ArchiveStrokeX(restored.Strokes), "new first slide restores ID 42", 0.02);
            FlipArchiveShow(reopened, reopenedAgent, new[] { 42, 41 }, 2);
            c.Near(10, ArchiveStrokeX(restored.Strokes), "new second slide restores ID 41", 0.02);

            restored.Strokes.Clear();
            AddArchiveStroke(restored, 30);
            await reopened.SavePptShowArchiveAsync(folder, 2);
            var again = ArchiveShow(new[] { 41, 42 }, out var updated, out _);
            await again.RestorePptShowUInkAsync(await again.LoadPptShowArchiveAsync(folder, 0), 2);
            c.Near(30, ArchiveStrokeX(updated.Strokes), "next save replaces the same archive", 0.02);
            c.Equal(1, Directory.GetFiles(folder).Length, "no numbered UInk copies or legacy files");
        });

        private static void UInkShowArchiveKeepsUnboundAndPositionPages(UInkChecks c) => WithShowArchive(async folder =>
        {
            // INK-6 / DEV-1：固定 200% DPI，归档使用设备像素，断言比较还原后的 DIP。
            var dpi = new DpiScale(2, 2);
            int[] originalIds = { 41, 42, 0 };
            var show = ArchiveShow(originalIds, out var canvas, out var agent);
            VisualTreeHelper.SetRootDpi(canvas, dpi);
            AddArchiveStroke(canvas, 10);
            FlipArchiveShow(show, agent, originalIds, 2);
            AddArchiveStroke(canvas, 20);
            FlipArchiveShow(show, agent, originalIds, 3);
            AddArchiveStroke(canvas, 30);
            await show.SavePptShowArchiveAsync(folder, 3);

            int[] nextIds = { 91, 42, 93 };
            var reopened = ArchiveShow(nextIds, out var restored, out var reopenedAgent);
            VisualTreeHelper.SetRootDpi(restored, dpi);
            string main = await reopened.LoadPptShowArchiveAsync(folder, 0);
            string notice = await reopened.RestorePptShowUInkAsync(main, 3);
            c.That(notice?.StartsWith(PptRestoreNotice(1, 2), StringComparison.Ordinal) == true,
                "notice reports one unbound and two restored pages");
            c.Equal(0, restored.Strokes.Count, "unmatched SlideID is not rebound to its former position");
            FlipArchiveShow(reopened, reopenedAgent, nextIds, 2);
            c.Near(20, ArchiveStrokeX(restored.Strokes), "SlideID page restores to its slide", 0.02);
            FlipArchiveShow(reopened, reopenedAgent, nextIds, 3);
            c.Near(30, ArchiveStrokeX(restored.Strokes), "binding=1 restores to the matching position", 0.02);

            await reopened.SavePptShowArchiveAsync(folder, 3);
            var projection = UInkIccMapper.BuildPageIndex(UInkReader.Read(main), dpi.DpiScaleX, dpi.DpiScaleY);
            var retained = projection.RetainedPages.Single();
            c.Equal<int?>(41, retained.SlideId, "Retained page keeps its original SlideID");
            retained.EnsureMaterialized();
            c.Near(10, ArchiveStrokeX(retained.FinalStrokes), "next archive preserves unbound ink as Retained", 0.02);
            var bound = projection.Pages.Single(page => page.SlideId == 42);
            bound.EnsureMaterialized();
            c.Near(20, ArchiveStrokeX(bound.FinalStrokes), "next archive keeps slide 42 ink on its own page", 0.02);
        });

        private static void UInkShowArchiveDoesNotAccumulateUnboundPages(UInkChecks c) => WithShowArchive(async folder =>
        {
            int[] ids = { 41, 42 };
            var first = ArchiveShow(ids, out var canvas, out _);
            AddArchiveStroke(canvas, 10);
            await first.SavePptShowArchiveAsync(folder, ids.Length);

            for (int cycle = 0; cycle < 3; cycle++)
            {
                var reopened = ArchiveShow(ids, out var restored, out var agent);
                var emptyMap = new PptSlideMap(null);
                typeof(MainWindow).GetField("_showSlides", fields).SetValue(reopened, emptyMap);
                typeof(MainWindow).GetField("_confirmedSlides", fields).SetValue(reopened, emptyMap);
                typeof(PPTAgentLinkManager).GetField("_lastState", fields).SetValue(agent, new PPTState
                {
                    SlideIds = null, SlideId = 41, SlideIndex = 1, TotalSlides = ids.Length
                });

                string archive = await reopened.LoadPptShowArchiveAsync(folder, 0);
                string notice = await reopened.RestorePptShowUInkAsync(archive, ids.Length);
                c.Equal(PptRestoreNotice(0, 2), notice, $"cycle {cycle}: incomplete slide map restores both pages");
                c.Near(10, ArchiveStrokeX(restored.Strokes), $"cycle {cycle}: archived stroke survives", 0.02);

                var fullMap = new PptSlideMap(ids);
                typeof(MainWindow).GetField("_showSlides", fields).SetValue(reopened, fullMap);
                typeof(MainWindow).GetField("_confirmedSlides", fields).SetValue(reopened, fullMap);
                SetArchiveAgentState(agent, ids, 1, 41);
                await reopened.SavePptShowArchiveAsync(folder, ids.Length);

                var projection = UInkIccMapper.BuildPageIndex(
                    UInkReader.Read(Path.Combine(folder, "slides.uink")), 1, 1);
                c.Equal(0, projection.RetainedPages.Count, $"cycle {cycle}: no retained duplicates");
            }
        });

        private static void LegacyOnlyShowArchiveRestores(UInkChecks c) => WithShowArchive(async folder =>
        {
            WriteArchiveStroke(Path.Combine(folder, "0001.icstk"), 70);
            WriteArchiveStroke(Path.Combine(folder, "0002.icstk"), 80);
            int[] ids = { 42, 41 };
            var show = ArchiveShow(ids, out var canvas, out var agent);
            c.Equal<string>(null, await show.LoadPptShowArchiveAsync(folder, 0), "legacy fallback selected");
            typeof(MainWindow).GetMethod("LoadCurrentSlideInk", fields).Invoke(show, new object[] { 1 });
            c.Near(70, ArchiveStrokeX(canvas.Strokes), "legacy file 0001 maps to show position 1", 0.02);
            FlipArchiveShow(show, agent, ids, 2);
            c.Near(80, ArchiveStrokeX(canvas.Strokes), "legacy file 0002 maps to show position 2", 0.02);
        });

        private static void UInkShowArchiveWinsOverLegacy(UInkChecks c) => WithShowArchive(async folder =>
        {
            int[] ids = { 41, 42 };
            var show = ArchiveShow(ids, out var canvas, out _);
            AddArchiveStroke(canvas, 10);
            string legacy = Path.Combine(folder, "0001.icstk");
            WriteArchiveStroke(legacy, 75);
            var original = File.ReadAllBytes(legacy);
            await show.SavePptShowArchiveAsync(folder, 2);

            var reopened = ArchiveShow(ids, out var restored, out _);
            var archive = await reopened.LoadPptShowArchiveAsync(folder, 0);
            c.Equal(Path.Combine(folder, "slides.uink"), archive, "UInk wins when both formats exist");
            await reopened.RestorePptShowUInkAsync(archive, 2);
            c.Near(10, ArchiveStrokeX(restored.Strokes), "restored UInk instead of stale legacy ink", 0.02);
            c.That(original.SequenceEqual(File.ReadAllBytes(legacy)), "legacy file survives write and restore byte-for-byte");
        });

        private static void XmlShowArchiveKeepsLegacyBehavior(UInkChecks c) => WithShowArchive(async folder =>
        {
            int[] ids = { 42, 41 };
            var show = ArchiveShow(ids, out var canvas, out var agent, positionId: 41);
            AddArchiveStroke(canvas, 10);
            await show.SavePptShowArchiveAsync(folder, 2);
            string uink = Path.Combine(folder, "slides.uink");
            byte[] originalUInk = File.ReadAllBytes(uink);

            MainWindow.Settings.Automation.IsSaveStrokesAsUInK = false;
            MainWindow.Settings.Automation.IsSaveStrokesAsXML = true;
            canvas.Strokes.Clear();
            AddArchiveStroke(canvas, 30);
            FlipArchiveShow(show, agent, ids, 2, positionId: 42);
            AddArchiveStroke(canvas, 40);
            // 实际结束事件在归档入口前保存末页。
            typeof(MainWindow).GetMethod("SaveShowCanvas", fields).Invoke(show, new object[] { 2 });
            var legacyBytes = (Dictionary<int, byte[]>)typeof(MainWindow).GetField("_archivePages", fields).GetValue(show);
            await show.SavePptShowArchiveAsync(folder, 2);

            c.That(Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(x => x)
                .SequenceEqual(new[] { "0001.icstk", "0002.icstk", "slides.uink" }), "XML setting keeps HEAD archive names");
            c.That(originalUInk.SequenceEqual(File.ReadAllBytes(uink)), "legacy save leaves existing UInk untouched");
            c.That(legacyBytes[1].SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "0001.icstk"))) &&
                legacyBytes[2].SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "0002.icstk"))),
                "legacy writer preserves each position's original ISF bytes");
            var reopened = ArchiveShow(ids, out var restored, out _, positionId: 41);
            c.Equal<string>(null, await reopened.LoadPptShowArchiveAsync(folder, 0), "XML restore selects legacy despite UInk file");
            typeof(MainWindow).GetMethod("LoadCurrentSlideInk", fields).Invoke(reopened, new object[] { 1 });
            c.Near(30, ArchiveStrokeX(restored.Strokes), "XML restore follows HEAD show position", 0.02);
        });

        private static MainWindow ArchiveShow(int[] ids, out System.Windows.Controls.InkCanvas canvas,
            out PPTAgentLinkManager agent, int? positionId = null)
        {
            var map = new PptSlideMap(ids);
            var show = TestShow(map, out canvas);
            agent = new PPTAgentLinkManager();
            typeof(MainWindow).GetField("_pptManager", fields).SetValue(show, agent);
            typeof(MainWindow).GetField("_canvasSlide", fields).SetValue(show, PptPageKey.At(1, positionId ?? ids[0]));
            typeof(MainWindow).GetField("_uinkSessions", fields).SetValue(show, new MainWindow.UInkSession[3]);
            typeof(MainWindow).GetField("_uinkSaves", fields).SetValue(show, new UInkSaveQueue());
            typeof(MainWindow).GetField("frozenPages", fields).SetValue(show, new bool[101]);
            SetArchiveAgentState(agent, ids, 1, positionId);
            return show;
        }

        private static PPTState SetArchiveAgentState(PPTAgentLinkManager agent, int[] ids, int position, int? positionId)
        {
            var state = new PPTState { SlideIds = ids, SlideId = positionId ?? ids[position - 1],
                SlideIndex = position, TotalSlides = ids.Length };
            typeof(PPTAgentLinkManager).GetField("_lastState", fields).SetValue(agent, state);
            return state;
        }

        private static void FlipArchiveShow(MainWindow show, PPTAgentLinkManager agent, int[] ids, int position, int? positionId = null) =>
            WaitForFlip(show, SetArchiveAgentState(agent, ids, position, positionId));

        private static Task FlipAsync(MainWindow window, PPTState state) =>
            (Task)typeof(MainWindow).GetMethod("OnPPTSlideShowNextSlide", fields).Invoke(window, new object[] { state });

        private static void WaitForFlip(MainWindow window, PPTState state)
        {
            var task = FlipAsync(window, state);
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                var dispatcher = Dispatcher.CurrentDispatcher;
                var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                timeout.Tick += (_, _) => frame.Continue = false;
                timeout.Start();
                _ = task.ContinueWith(_ => dispatcher.InvokeAsync(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                timeout.Stop();
                if (!task.IsCompleted) throw new TimeoutException("flip decode");
            }
            task.GetAwaiter().GetResult();
        }

        private static string PptRestoreNotice(int unbound, int restored) =>
            string.Format(Ink_Canvas.Properties.CanvasStrings.GetString("Canvas_UInkPptRestored"), unbound, restored);

        private static void AddArchiveStroke(System.Windows.Controls.InkCanvas canvas, int x) =>
            canvas.Strokes.Add(new Stroke(new StylusPointCollection { new StylusPoint(x, 4) }));

        private static void WriteArchiveStroke(string path, int x)
        {
            using var stream = File.Create(path);
            new StrokeCollection { new Stroke(new StylusPointCollection { new StylusPoint(x, 4) }) }.Save(stream);
        }

        private static double? ArchiveStrokeX(StrokeCollection strokes) =>
            strokes.Count == 1 ? strokes[0].StylusPoints[0].X : (double?)null;

        private static void WithShowArchive(Func<string, Task> test)
        {
            string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
            var originalSettings = MainWindow.Settings;
            var originalContext = SynchronizationContext.Current;
            var dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                MainWindow.Settings = new Settings();
                MainWindow.Settings.Automation.AutoSavedStrokesLocation = folder;
                MainWindow.Settings.PowerPointSettings.EnableSmartMode = false;
                // 调度器仅用于 STA 续体，测试不创建窗口或连接 PowerPoint。
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var task = test(folder);
                if (!task.IsCompleted)
                {
                    var frame = new DispatcherFrame();
                    var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
                    timer.Tick += (_, _) => frame.Continue = false;
                    task.GetAwaiter().OnCompleted(() => frame.Continue = false);
                    timer.Start();
                    try { Dispatcher.PushFrame(frame); }
                    finally { timer.Stop(); }
                    if (!task.IsCompleted) throw new TimeoutException("PPT archive test did not complete.");
                }
                task.GetAwaiter().GetResult();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(originalContext);
                MainWindow.Settings = originalSettings;
                Directory.Delete(folder, true);
            }
        }

        private static void PerSlideMediaOwnership(UInkChecks c)
        {
            var slides = new PptSlideMap(new[] { 302, 301 });
            var live = new Image();
            var hidden = new Image { Visibility = Visibility.Collapsed };
            var restored = new Image();
            var owners = new Dictionary<FrameworkElement, PptPageKey> { [hidden] = slides.Key(2) };
            var detached = new Dictionary<PptPageKey, List<FrameworkElement>>
            {
                [slides.Key(1)] = new() { live }, [slides.Key(2)] = new() { restored }
            };
            var groups = MainWindow.CollectPptElements(new UIElement[] { live, hidden }, owners, detached, slides.Key(1));
            c.That(groups[slides.Key(1)].SequenceEqual(new[] { live }), "live page contains its element exactly once");
            c.That(groups[slides.Key(2)].SequenceEqual(new[] { hidden, restored }), "hidden and detached images retain ownership");
        }

        private sealed class OldState
        {
            public int SlideIndex { get; set; }
            public int TotalSlides { get; set; }
            public bool IsRunning { get; set; }
        }

        private static void AgentContractBothDirections(UInkChecks c)
        {
            var oldWire = JsonConvert.SerializeObject(new PPTPipeMessage<OldState> { Data = new OldState
                { SlideIndex = 2, TotalSlides = 3, IsRunning = true } });
            var current = JObject.Parse(oldWire)["Data"].ToObject<PPTState>();
            c.That(current.IsRunning && current.SlideIndex == 2 && current.TotalSlides == 3, "old state fields");
            c.That(current.SlideId == null && current.SlideIds == null, "old Agent omits both optional fields");
            c.Equal(PptPageKey.At(2, null), PptSlideMap.FromAgent(current).Key(2), "old Agent storage uses position");
            current.SlideId = 301;
            c.Equal(PptPageKey.At(2, null), PptSlideMap.FromAgent(current).Key(2), "show position does not locate a presentation ID");
            c.Equal<int?>(null, PptSlideMap.FromAgent(current).Resolve(301), "current-only Agent has no presentation index");
            current.SlideIds = new[] { 303, 301, 302 };
            var wire = JsonConvert.SerializeObject(new PPTPipeMessage<PPTState> { Data = current });
            var data = JObject.Parse(wire)["Data"];
            var old = data.ToObject<OldState>();
            c.That(old.IsRunning && old.SlideIndex == 2 && old.TotalSlides == 3, "old ICC ignores new JSON fields");
            var roundtrip = data.ToObject<PPTState>();
            c.Equal<int?>(301, roundtrip.SlideId, "current SlideID on wire");
            c.That(roundtrip.SlideIds.SequenceEqual(current.SlideIds), "ordered presentation mapping on wire");
            c.Equal<int?>(2, PptSlideMap.FromAgent(roundtrip).Resolve(301), "agent map resolves moved slide");
        }
    }
}
