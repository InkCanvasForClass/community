using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using static InkCanvas.Calibration.Tests.UInk.UInkTestItemKind;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkFixtureTests
    {
        private const uint Blue = 1989375, Red = 15026253, Green = 2269291, Black = 2042167;
        private const string Annotation = "ScreenAnnotation", Board = "Whiteboard", Ppt = "Presentation";

        private static readonly (string Name, Action<UInkChecks, string> Check)[] Fixtures =
        {
            ("core-pages", CorePages),
            ("core-page-append", CorePageAppend),
            ("basic-appearance", BasicAppearance),
            ("standard-ppt", StandardPpt),
            ("standard-media", StandardMedia),
            ("standard-shape-object", StandardShapeObject),
            ("full-layers-devices", FullLayersDevices),
            ("full-hdr-advanced", FullHdrAdvanced),
            ("full-shape-preset", FullShapePreset),
            ("inkeys-erase-clear", InkeysEraseClear),
            ("compat-v10", CompatV10),
            ("fallback-unknown", FallbackUnknown),
            ("truncated-tail", TruncatedTail),
            ("corrupt-middle", CorruptMiddle),
            ("future-minor", FutureMinor),
            ("core-shape-curves", CoreShapeCurves),
        };

        public static int Run(string directory)
        {
            var suite = new UInkSuite("fixtures");
            if (suite.Test("SHA256SUMS", c => VerifyHashes(c, directory)))
                foreach (var (name, check) in Fixtures)
                    suite.Test(name, c => check(c, Path.Combine(directory, name + ".uink")));
            return suite.Finish();
        }

        private static void VerifyHashes(UInkChecks c, string directory)
        {
            var expected = new HashSet<string>(StringComparer.Ordinal) { "standard-media.uink.extra" };
            foreach (var (name, _) in Fixtures) expected.Add(name + ".uink");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string line in File.ReadLines(Path.Combine(directory, "SHA256SUMS.txt")))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var fields = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 2 || fields[0].Length != 64)
                {
                    c.That(false, "invalid SHA256SUMS row: " + line);
                    continue;
                }
                string name = fields[1].TrimStart('*');
                if (Path.GetFileName(name) != name || name.Contains(':'))
                {
                    c.That(false, "invalid SHA256SUMS file name: " + name);
                    continue;
                }
                c.That(seen.Add(name), "duplicate SHA256SUMS entry: " + name);
                string path = Path.Combine(directory, name);
                if (!File.Exists(path))
                {
                    c.That(false, "missing fixture: " + name);
                    continue;
                }
                using var stream = File.OpenRead(path);
                using var sha = SHA256.Create();
                string actual = Convert.ToHexString(sha.ComputeHash(stream));
                c.That(string.Equals(fields[0], actual, StringComparison.OrdinalIgnoreCase),
                    $"SHA-256 mismatch for {name}: expected {fields[0]}, got {actual}");
            }
            foreach (string name in expected) c.That(seen.Contains(name), "checksum missing for " + name);
            string[] paths = Directory.GetFiles(directory, "*.uink*");
            Array.Sort(paths, StringComparer.Ordinal);
            foreach (string path in paths)
            {
                string name = Path.GetFileName(path);
                c.That(seen.Contains(name), "unlisted fixture: " + name);
                c.That(expected.Contains(name), "fixture has no structural test: " + name);
            }
        }

        private static void CorePages(UInkChecks c, string path)
        {
            var result = Read(c, path, "0001", Annotation, 3);
            var p = Page(c, result, "0001", 0, 1, 0, 1, 3, 3);
            InkItem(c, p, 0, Blue, 8, (240, 300, 4), (660, 320, 4));
            c.Floats(new[] { 4f, 6, 8, 10, 10, 8, 6, 4 }, At(p, 0)?.Width, "wave widths");
            InkItem(c, p, 1, Red, 1, (800, 300, 16), (800, 300, 16));
            InkItem(c, p, 2, Black, 3, (960, 320, 5), (1080, 260, 5));
            c.Equal<uint?>(null, p?.BackgroundRgb, "annotation background");
            Viewport(c, p, 0, 0, 1, implicitIdentity: true);

            p = Page(c, result, "0001", 1, 2, 1, 2, 7, 7);
            ShapeItem(c, p, 0, 0, Black, 4);
            ShapeItem(c, p, 1, 1, Black, 4);
            ShapeItem(c, p, 2, 2, Black, 4, fill: 16769162);
            ShapeItem(c, p, 3, 3, Black, 4);
            ShapeItem(c, p, 4, 4, 9425919, null, fill: 9425919);
            ShapeItem(c, p, 5, 5, Blue, 6);
            ShapeItem(c, p, 6, 6, Black, 4, fill: 16757683);
            Page(c, result, "0001", 2, 3, 2, 3, 0, 0);
        }

        private static void CorePageAppend(UInkChecks c, string path)
        {
            var result = Read(c, path, "0002", Board, 3);
            // FILE-8、SAVE-14：旧 B 整体替换，同 pageIndex 按最后 Canvas 的位置排序。
            var p = Page(c, result, "0002", 0, 0xa, 0, 1, 1, 1);
            InkItem(c, p, 0, Blue, 3, (300, 400, 6), (540, 400, 6));
            p = Page(c, result, "0002", 1, 0xc, 2, 3, 1, 1);
            InkItem(c, p, 0, Green, 3, (300, 500, 6), (540, 500, 6));
            p = Page(c, result, "0002", 2, 0xb, 2, 3, 3, 3);
            InkItem(c, p, 0, Red, 2, (300, 300, 6), (600, 300, 6));
            InkItem(c, p, 1, Red, 2, (300, 380, 6), (600, 380, 6));
            ShapeItem(c, p, 2, 5, Red, 4);
        }

        private static void BasicAppearance(UInkChecks c, string path)
        {
            var result = Read(c, path, "0003", Board, 1);
            var p = Page(c, result, "0003", 0, 1, 0, 1, 10, 10);
            c.Equal<uint?>(16447472, p?.BackgroundRgb, "background RGB");
            c.Equal<int?>(1, p?.BackgroundPattern, "dotted background");
            InkItem(c, p, 0, Blue, 4, (200, 200, 8), (560, 180, 8), opacity: 0.5f);
            // NIB-3：矩形笔尖忽略显式 cap；圆笔尖保留方头和平头。
            InkItem(c, p, 1, 16770560, 4, (200, 320, 24), (600, 332, 24), inkType: 2, opacity: 0.4f, aspect: 0.125f);
            InkItem(c, p, 2, Black, 2, (200, 460, 16), (560, 460, 16), cap: 1);
            InkItem(c, p, 3, Red, 2, (200, 540, 16), (560, 540, 16), cap: 2);
            ShapeItem(c, p, 4, 0, Blue, 4, dash: new[] { 16f, 8 }, start: 1, end: 1);
            ShapeItem(c, p, 5, 0, Black, 6, dash: new[] { 0f, 18 });
            ShapeItem(c, p, 6, 1, Green, 14, end: 1, lineCap: 2, lineJoin: 1);
            ShapeItem(c, p, 7, 1, Green, 14, lineCap: 1, lineJoin: 2);
            ShapeItem(c, p, 8, 2, Black, 4, fill: Blue, fillOpacity: 0.3f);
            c.Near(24, At(p, 8)?.CornerRadiusX, "rectangle corner X");
            c.Near(16, At(p, 8)?.CornerRadiusY, "rectangle corner Y");
            ShapeItem(c, p, 9, 4, Red, 6, opacity: 0.6f, dash: new[] { 24f, 12 });
            c.Near(6, At(p, 9)?.DashOffset, "ellipse dash offset");
            void Fallback(int index, string reason) =>
                c.That(Array.IndexOf(At(p, index)?.DisplayDiagnostics ?? Array.Empty<string>(), reason) >= 0, reason);
            Fallback(2, "capApprox");
            Fallback(6, "shapeCapApprox");
            Fallback(7, "shapeJoinApprox");
            Fallback(8, "shapeCornerApprox");
            Fallback(8, "shapeFillOutline");
        }

        private static void StandardPpt(UInkChecks c, string path)
        {
            var result = Read(c, path, "0004", Ppt, 4, current: 1, retained: 1,
                resolveSlide: new Ink_Canvas.UInk.PptSlideMap(new[] { 257, 999, 256 }).Resolve);
            c.Equal("INKEYS-PPT-7B58E2A1", result.HostId, "PPT host ID");
            var p = Page(c, result, "0004", 0, 1, 0, 1, 1, 1);
            Binding(c, p, 0, 256);
            c.Equal<int?>(3, p?.SlideIndex, "resolved 1-based slide index");
            InkItem(c, p, 0, Red, 3, (400, 620, 6), (1000, 618, 6));

            p = Page(c, result, "0004", 1, 2, 1, 2, 2, 2);
            Binding(c, p, 0, 257);
            c.Equal<int?>(1, p?.SlideIndex, "reordered slide index");
            InkItem(c, p, 0, Blue, 7, (900, 300, 5), (900, 310, 5));
            ShapeItem(c, p, 1, 0, Blue, 4, end: 1);

            p = Page(c, result, "0004", 2, 3, 2, 3, 1, 1);
            Binding(c, p, 1, null);
            c.Equal<int?>(3, p?.SlideIndex, "index-bound slide");
            InkItem(c, p, 0, Green, 3, (1400, 500, 8), (1520, 440, 8));

            p = Page(c, result, "0004", 3, 5, 4, 5, 1, 1);
            c.Equal<int?>(1, p?.PageKind, "EndScreen page kind");
            c.Equal<int?>(null, p?.SlideId, "EndScreen SlideID");
            InkItem(c, p, 0, 16765952, 7, (800, 520, 8), (1120, 540, 8));

            p = Page(c, result, "0004", 0, 4, 3, 4, 1, 1, retained: true);
            c.Equal<int?>(1, p?.PageState, "Retained page state");
            c.Equal<int?>(258, p?.SlideId, "Retained SlideID");
            InkItem(c, p, 0, 7041664, 2, (500, 540, 6), (1400, 540, 6));

            // CANVAS-14：查询失败时，保持 PageGuid 与 SlideID，严禁退回按页码绑定。
            var missing = Read(c, path, "0004", Ppt, 4, current: 1, retained: 1, resolveSlide: _ => null);
            Binding(c, Page(c, missing, "0004", 0, 1, 0, 1, 1, 1), 0, 256, unbound: true);
            Binding(c, Page(c, missing, "0004", 1, 2, 1, 2, 2, 2), 0, 257, unbound: true);
            Binding(c, Page(c, missing, "0004", 2, 3, 2, 3, 1, 1), 1, null);
            UInkPptTests.PreservedPagesRoundtrip(c, path);
        }

        private static void StandardMedia(UInkChecks c, string path)
        {
            var result = Read(c, path, "0005", Board, 1, saveAs: true);
            var p = Page(c, result, "0005", 0, 1, 0, 1, 8, groups: null);
            Viewport(c, p, 100, 50, 1.5f);
            MediaItem(c, p, 0, "images/quadrants.png", "image/png", 1, true, 320, 320, new[] { 1.5f, 0, 0, 1.5f, 60, 75 });
            MediaItem(c, p, 1, "images/quadrants.png", "image/png", 2, true, 160, 160, new[] { 1.5f, 0, 0, 1.5f, 630, 75 });
            MediaItem(c, p, 2, "images/quadrants.png", "image/png", 0, true, 160, 160, new[] { 0f, 1.5f, -1.5f, 0, 1170, 75 });
            c.Floats(new[] { 0f, 0, 16, 16 }, At(p, 2)?.MediaCrop, "media crop in resource pixels");
            MediaItem(c, p, 3, "images/badge.svg", "image/svg+xml", 3, false, 64, 64,
                new[] { 1.5f, 0, 0, 1.5f, 1290, 75 }, 0.6f);
            c.That(At(p, 3)?.MediaPlaceholder == true, "unsupported SVG keeps a placeholder slot");
            InkItem(c, p, 4, Red, 2, (75, 315, 9), (525, 315, 9), ordinal: 4);
            MediaItem(c, p, 5, "images/missing.png", "image/png", 0, false, 240, 135,
                new[] { 1.5f, 0, 0, 1.5f, 60, 615 });
            c.That(At(p, 5)?.MediaPlaceholder == true, "missing image keeps a placeholder slot");
            // R5：ICC 保留 PDF/音频能力。资源可用性与是否能播放或显现分开验证。
            MediaItem(c, p, 6, "documents/handout.pdf", "application/pdf", 0, true, 320, 180,
                new[] { 1.5f, 0, 0, 1.5f, 510, 615 });
            MediaItem(c, p, 7, "audio/chime.wav", "audio/wav", 0, true, null, null, null);
            UInkMediaTests.AssertStandardMediaCropIgnored(c, path);
        }

        private static void StandardShapeObject(UInkChecks c, string path)
        {
            var result = Read(c, path, "0006", Annotation, 1, saveAs: true);
            var p = Page(c, result, "0006", 0, 1, 0, 1, 17, 4);
            ShapeItem(c, p, 0, 0, Black, 4, ordinal: 0);
            ShapeItem(c, p, 1, 1, Black, 4, ordinal: 0);
            Group(c, p, "0006", 1, 0, 2);
            for (int i = 0; i < 12; i++)
                ShapeItem(c, p, i + 2, 0, Black, 3, dash: i is 6 or 9 or 11 ? new[] { 12f, 18 } : null, ordinal: 1);
            Group(c, p, "0006", 2, 2, 12);
            ShapeItem(c, p, 14, 0, Red, 4, ordinal: 2);
            ShapeItem(c, p, 15, 0, Red, 4, ordinal: 2);
            Independent(c, p, 14);
            Independent(c, p, 15);
            InkItem(c, p, 16, Blue, 3, (1300, 500, 5), (1500, 500, 5), ordinal: 3);
        }

        private static void FullLayersDevices(UInkChecks c, string path)
        {
            // CP0 裁定②：Pages 只含 W1，W2 的页面数来自独立索引。
            var result = Read(c, path, "0007", Board, 1, saveAs: true);
            c.Equal(1, result.UndisplayedWorkspaces.Count, "undisplayed Workspace count");
            if (result.UndisplayedWorkspaces.Count == 1)
                c.Equal(("aaaaaaaa-0007-4000-8000-000000000002", 1, 1), result.UndisplayedWorkspaces[0], "undisplayed W2");
            var p = Page(c, result, "0007", 0, 1, 0, 1, 2, 2);
            c.Equal<uint?>(0xFFFFFF, p?.BackgroundRgb, "layer-0 background");
            c.Equal<int?>(2, p?.BackgroundPattern, "grid background");
            InkItem(c, p, 0, Blue, 2, (200, 400, 10), (800, 400, 10));
            ShapeItem(c, p, 1, 2, 16769162, null, fill: 16769162);
            foreach (var page in result.Pages)
                foreach (var item in page.Items)
                    c.That(item.Kind != Ink || item.ColorRgb != Red, "second-device red ink leaked into the display");
        }

        private static void FullHdrAdvanced(UInkChecks c, string path)
        {
            var result = Read(c, path, "0008", Annotation, 1, saveAs: true);
            var p = Page(c, result, "0008", 0, 1, 0, 1, 6, 6);
            InkItem(c, p, 0, 0xFFCC00, 3, (200, 200, 10), (600, 220, 10));
            InkItem(c, p, 1, 8180991, 5, (200, 360, 24), (680, 360, 24), inkType: 2, opacity: 0.5f, aspect: 0.125f);
            InkItem(c, p, 2, Green, 3, (200, 480, 8), (600, 480, 8));
            ShapeItem(c, p, 3, 2, 0x3366FF, 6);
            InkItem(c, p, 4, Black, 13, (1320, 400, 5), (1316, 396, 5));
            ShapeItem(c, p, 5, 5, Black, 5);
        }

        private static void FullShapePreset(UInkChecks c, string path)
        {
            var result = Read(c, path, "0009", Annotation, 1, saveAs: true);
            var p = Page(c, result, "0009", 0, 1, 0, 1, 16, 3);
            for (int i = 0; i < 12; i++)
                ShapeItem(c, p, i, 0, Black, 3, dash: i is 3 or 6 or 8 ? new[] { 12f, 18 } : null, ordinal: 0);
            // SHAPE-12/15：几何已经是最终部件坐标，不再应用 object.transform。
            Endpoints(c, At(p, 0), (563.23566f, 682.6581f), (877.36115f, 631.8073f), "cuboid first edge");
            ShapeItem(c, p, 12, 5, Blue, 4, fill: 14477567, ordinal: 1);
            ShapeItem(c, p, 13, 5, Blue, null, fill: Blue, ordinal: 1);
            ShapeItem(c, p, 14, 6, 14037892, 3, fill: 16769162, ordinal: 2);
            ShapeItem(c, p, 15, 0, 14037892, 3, ordinal: 2);
            Group(c, p, "0009", 1, 0, 12);
            Group(c, p, "0009", 2, 12, 2);
            Group(c, p, "0009", 3, 14, 2);
        }

        private static void InkeysEraseClear(UInkChecks c, string path)
        {
            var result = Read(c, path, "000a", Annotation, 1, saveAs: true);
            var p = Page(c, result, "000a", 0, 1, 0, 1, 4, 4);
            // INK-11、CLEAR-7：Clear 之前的 A/矩形/首条橡皮不可见；Clear 之后的第二条橡皮按对象流顺序截断红线 B
            // 为左右两段（200..426 与 474..700），绿线与橡皮之后新画的蓝紫线保持完整。
            InkItem(c, p, 0, Red, 2, (200, 760, 8), (426, 760, 8), ordinal: 0);
            InkItem(c, p, 1, Red, 2, (474, 760, 8), (700, 760, 8), ordinal: 0);
            InkItem(c, p, 2, Green, 2, (900, 300, 8), (1300, 300, 8), ordinal: 1);
            InkItem(c, p, 3, 8141549, 2, (410, 720, 6), (490, 800, 6), ordinal: 3);
        }

        private static void CompatV10(UInkChecks c, string path)
        {
            var result = Read(c, path, "000b", Annotation, 2, version: 10);
            var p = Page(c, result, "000b", 0, 1, 0, 1, 2, 2);
            Viewport(c, p, 0, 0, 1, implicitIdentity: true);
            InkItem(c, p, 0, Blue, 3, (200, 240, 6), (600, 240, 6));
            c.Floats(new[] { 6f, 6.5f, 6 }, At(p, 0)?.Width, "v10 pen visible widths");
            InkItem(c, p, 1, 16770560, 2, (200, 360, 20), (600, 360, 20), inkType: 2, opacity: 0.4f);
            p = Page(c, result, "000b", 1, 2, 1, 2, 2, 2);
            Viewport(c, p, 0, 0, 1, implicitIdentity: true);
            ShapeItem(c, p, 0, 0, Black, 4, dash: new[] { 12f, 6 }, end: 1);
            ShapeItem(c, p, 1, 4, Green, null, fill: Green);
        }

        private static void FallbackUnknown(UInkChecks c, string path)
        {
            var result = Read(c, path, "000c", Board, 1, saveAs: true, minimumSkipped: 2);
            var p = Page(c, result, "000c", 0, 1, 0, 1, 5, groups: null);
            Viewport(c, p, 0, 0, 1, implicitIdentity: true);
            c.Equal<uint?>(0xFFFFFF, p?.BackgroundRgb, "fallback background");
            c.Equal<int?>(0, p?.BackgroundPattern, "fallback Blank pattern");
            InkItem(c, p, 0, Blue, 3, (200, 300, 6), (440, 300, 8));
            c.Floats(new[] { 6f, 7, 8 }, At(p, 0)?.Width, "losslessly decoded widths");
            ShapeItem(c, p, 1, 0, Black, 6, ordinal: null);
            ShapeItem(c, p, 2, 2, Black, 4, fill: 16769162, ordinal: null);
            MediaItem(c, p, 3, "images/future.png", "image/png", 0, false, 320, 180,
                new[] { 1f, 0, 0, 1, 1200, 200 });
            InkItem(c, p, 4, Red, 3, (1200, 600, 6), (1600, 600, 6), ordinal: null);
        }

        private static void TruncatedTail(UInkChecks c, string path)
        {
            var result = Read(c, path, "000d", Annotation, 1, saveAs: true, truncated: true);
            var p = Page(c, result, "000d", 0, 1, 0, 1, 2, 2);
            InkItem(c, p, 0, Blue, 3, (200, 300, 6), (600, 300, 6));
            InkItem(c, p, 1, Green, 3, (200, 400, 6), (600, 400, 6));
        }

        private static void CorruptMiddle(UInkChecks c, string path)
        {
            var result = Read(c, path, "000e", Annotation, 1, saveAs: true, corrupt: true);
            var p = Page(c, result, "000e", 0, 1, 0, 1, 1, 1);
            InkItem(c, p, 0, Blue, 3, (200, 300, 6), (600, 300, 6));
        }

        private static void FutureMinor(UInkChecks c, string path)
        {
            var result = Read(c, path, "000f", Annotation, 1, version: 12, saveAs: true, minimumSkipped: 1);
            var p = Page(c, result, "000f", 0, 1, 0, 1, 3, 3);
            InkItem(c, p, 0, Blue, 3, (200, 300, 6), (600, 300, 6));
            ShapeItem(c, p, 1, 2, Black, 4, fill: 16769162);
            InkItem(c, p, 2, Red, 3, (800, 520, 6), (1200, 540, 6));
        }

        private static void CoreShapeCurves(UInkChecks c, string path)
        {
            var result = Read(c, path, "0016", Annotation, 1);
            var p = Page(c, result, "0016", 0, 1, 0, 1, 5, 2);
            ShapeItem(c, p, 0, 1, Black, 4, ordinal: 0);
            ShapeItem(c, p, 1, 1, Black, 4, ordinal: 0);
            for (int i = 2; i <= 3; i++)
                ShapeItem(c, p, i, 0, 9080728, 2, dash: new[] { 12f, 8 }, ordinal: 0);
            Endpoints(c, At(p, 0), (349.87f, 834.13f), (349.87f, 245.87f), "left branch");
            Endpoints(c, At(p, 1), (1170.13f, 834.13f), (1170.13f, 245.87f), "right branch");
            Endpoints(c, At(p, 2), (349.87f, 847.6f), (1170.13f, 232.4f), "rising asymptote");
            Endpoints(c, At(p, 3), (349.87f, 232.4f), (1170.13f, 847.6f), "falling asymptote");
            ShapeItem(c, p, 4, 6, Red, 3, fill: 16766680, ordinal: 1);
            Group(c, p, "0016", 1, 0, 4);
            Independent(c, p, 4);
        }

        private static UInkTestLoadResult Read(UInkChecks c, string path, string id, string workspace, int? pages,
            int current = 0, int retained = 0, int version = 11, bool saveAs = false, bool truncated = false,
            bool corrupt = false, int minimumSkipped = 0, Func<int, int?> resolveSlide = null)
        {
            var result = UInkTestApi.Load(path, resolveSlide);
            c.That(result.Status is UInkTestStatus.Ok or UInkTestStatus.Recovered, "load result: " + result.Status + " " + result.Error);
            if (truncated || corrupt) c.Equal(UInkTestStatus.Recovered, result.Status, "recovery status");
            c.Equal<int?>(version, result.HeaderVersion, "Header version");
            c.Equal($"ffffffff-{id}-4000-8000-000000000000", result.HeaderGuid, "Header GUID");
            c.Equal(workspace, result.SelectedWorkspaceType, "selected Workspace type");
            c.Equal(current, result.CurrentPageDisplayIndex, "current display index");
            if (pages.HasValue) c.Equal(pages.Value, result.Pages.Count, "display page count");
            c.Equal(retained, result.RetainedPages.Count, "retained page count");
            c.Equal(truncated, result.Truncated, "truncated");
            c.Equal(corrupt, result.StoppedOnCorruption, "stopped on corruption");
            c.That(result.SkippedBlocks >= minimumSkipped, $"skipped {result.SkippedBlocks} blocks, expected at least {minimumSkipped}");
            if (saveAs) c.That(result.RequiresSaveAs, "requires Save As");
            return result;
        }

        private static UInkTestPage Page(UInkChecks c, UInkTestLoadResult result, string id, int position,
            int guidSuffix, uint originalIndex, uint pageNumber, int items, int? groups, bool retained = false)
        {
            var pages = retained ? result.RetainedPages : result.Pages;
            string label = (retained ? "retained page " : "page ") + position;
            if (position >= pages.Count)
            {
                c.That(false, label + " is missing");
                return null;
            }
            var page = pages[position];
            c.Equal($"cccccccc-{id}-4000-8000-{guidSuffix:x12}", page.PageGuid, label + " GUID");
            c.Equal(originalIndex, page.OriginalPageIndex, label + " original index");
            if (!retained) c.Equal(position, page.DisplayIndex, label + " display index");
            c.Equal(pageNumber, page.PageNumber, label + " page number");
            c.Equal(items, page.Items.Count, label + " item count");
            if (groups.HasValue) c.Equal(groups.Value, page.UndoGroupCount, label + " undo group count");
            return page;
        }

        private static void Viewport(UInkChecks c, UInkTestPage page, float x, float y, float scale, bool implicitIdentity = false)
        {
            if (page == null) return;
            var actual = page.Viewport;
            if (!actual.HasValue && implicitIdentity) return;
            c.Near(x, actual?.x, "viewport x");
            c.Near(y, actual?.y, "viewport y");
            c.Near(scale, actual?.scale, "viewport scale");
        }

        private static void Binding(UInkChecks c, UInkTestPage page, int binding, int? slideId, bool unbound = false)
        {
            if (page == null) return;
            c.Equal<int?>(binding, page.Binding, "binding for " + page.PageGuid);
            c.Equal(slideId, page.SlideId, "SlideID for " + page.PageGuid);
            c.Equal(unbound, page.Unbound, "unbound flag for " + page.PageGuid);
            c.Equal<int?>(0, page.PageKind, "PPT slide page kind");
            c.Equal<int?>(0, page.PageState, "PPT normal page state");
        }

        private static UInkTestItem At(UInkTestPage p, int i) =>
            p != null && i < p.Items.Count ? p.Items[i] : null;

        private static UInkTestItem Item(UInkChecks c, UInkTestPage p, int i, UInkTestItemKind kind, uint? ordinal)
        {
            var item = At(p, i);
            if (p == null) return null;
            string label = $"page {p.PageGuid}, item {i}";
            if (item == null) c.That(false, label + " is missing");
            else
            {
                c.Equal(kind, item.Kind, label + " kind");
                if (ordinal.HasValue) c.Equal(ordinal.Value, item.UndoGroupOrdinal, label + " undo ordinal");
            }
            return item;
        }

        private static void InkItem(UInkChecks c, UInkTestPage p, int i, uint rgb, int points,
            (float x, float y, float width) first, (float x, float y, float width) last,
            int inkType = 1, float opacity = 1, float? aspect = null, int cap = 0, int? ordinal = -1)
        {
            var item = Item(c, p, i, Ink, GroupOrdinal(i, ordinal));
            if (item == null) return;
            string label = $"{p.PageGuid} ink {i}";
            c.Equal(rgb, item.ColorRgb, label + " RGB");
            c.Equal(inkType, item.InkType, label + " inkType");
            c.Near(opacity, item.Opacity, label + " opacity", 0.5 / 255 + 1e-6);
            c.Equal(points, item.PointCount, label + " point count");
            Endpoints(c, item, (first.x, first.y), (last.x, last.y), label);
            c.Equal(points, item.Width?.Length ?? 0, label + " width count");
            c.Near(first.width, First(item.Width), label + " first width");
            c.Near(last.width, Last(item.Width), label + " last width");
            c.Equal<int?>(aspect.HasValue ? 1 : 0, item.NibShape, label + " nib shape");
            if (aspect.HasValue) c.Near(aspect.Value, item.NibAspect, label + " nib aspect");
            else c.Equal(cap, item.Cap, label + " cap");
        }

        private static void ShapeItem(UInkChecks c, UInkTestPage p, int i, int type, uint rgb, float? width,
            uint? fill = null, float opacity = 1, float fillOpacity = 1, float[] dash = null, int start = 0,
            int end = 0, int lineCap = 0, int lineJoin = 0, int? ordinal = -1)
        {
            var item = Item(c, p, i, Shape, GroupOrdinal(i, ordinal));
            if (item == null) return;
            string label = $"{p.PageGuid} shape {i}";
            c.Equal(type, item.ShapeType, label + " type");
            c.Equal(rgb, item.ColorRgb, label + " RGB");
            c.Near(opacity, item.Opacity, label + " opacity", 0.5 / 255 + 1e-6);
            c.Equal(width.HasValue, item.HasStroke, label + " has stroke");
            c.Equal(fill.HasValue, item.HasFill, label + " has fill");
            if (width.HasValue) c.Near(width.Value, item.StrokeWidth, label + " stroke width");
            if (fill.HasValue)
            {
                c.Equal(fill, item.FillColorRgb, label + " fill RGB");
                c.Near(fillOpacity, item.FillOpacity, label + " fill opacity");
            }
            c.Floats(dash, item.Dash, label + " dash");
            c.Equal(start, item.StartMarker, label + " start marker");
            c.Equal(end, item.EndMarker, label + " end marker");
            c.Equal(lineCap, item.LineCap, label + " line cap");
            c.Equal(lineJoin, item.LineJoin, label + " line join");
        }

        private static void MediaItem(UInkChecks c, UInkTestPage p, int i, string path, string mime, int fit,
            bool available, float? width, float? height, float[] matrix, float opacity = 1)
        {
            var item = Item(c, p, i, Media, null);
            if (item == null) return;
            string label = $"{p.PageGuid} media {i}";
            c.Equal(path, item.MediaPath, label + " path");
            c.Equal(mime, item.MediaMime, label + " MIME");
            c.Equal(fit, item.MediaFit, label + " fit");
            c.Equal(available, item.MediaResourceAvailable, label + " resource available");
            c.Equal(width, item.MediaWidth, label + " local frame width");
            c.Equal(height, item.MediaHeight, label + " local frame height");
            c.Near(opacity, item.MediaOpacity, label + " opacity");
            c.Floats(matrix, item.MediaTransform, label + " device matrix");
        }

        private static void Group(UInkChecks c, UInkTestPage p, string id, int suffix, int start, int count)
        {
            for (int j = 0; j < count; j++)
            {
                var item = At(p, start + j);
                if (item == null) continue;
                c.Equal($"eeeeeeee-{id}-4000-8000-{suffix:x12}", item.ObjectId, $"item {start + j} object ID");
                c.Equal(j, item.ObjectPartIndex, $"item {start + j} part index");
            }
        }

        private static void Independent(UInkChecks c, UInkTestPage p, int i)
        {
            var item = At(p, i);
            if (item != null) c.That(string.IsNullOrEmpty(item.ObjectId), $"item {i} must be an independent shape");
        }

        private static void Endpoints(UInkChecks c, UInkTestItem item,
            (float x, float y) first, (float x, float y) last, string label)
        {
            if (item == null) return;
            c.Near(first.x, First(item.AbsX), label + " first X");
            c.Near(first.y, First(item.AbsY), label + " first Y");
            c.Near(last.x, Last(item.AbsX), label + " last X");
            c.Near(last.y, Last(item.AbsY), label + " last Y");
        }

        private static float? First(float[] values) => values?.Length > 0 ? values[0] : null;
        private static float? Last(float[] values) => values?.Length > 0 ? values[^1] : null;
        private static uint? GroupOrdinal(int position, int? ordinal) =>
            ordinal.HasValue ? (uint)(ordinal.Value < 0 ? position : ordinal.Value) : null;
    }
}
