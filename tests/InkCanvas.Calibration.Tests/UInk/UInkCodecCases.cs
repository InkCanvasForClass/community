using System;
using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using Ink_Canvas.UInk;
using MessagePack;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal static class UInkCodecCases
    {
        private static readonly UInkTestPoint[] Points = { new(1, 2, 3) };
        private static readonly string GuidText = UInkTestEncoder.HeaderGuid;
        private static (string, object)[] Map(params (string, object)[] fields) => fields;
        private static object Color => Map(("fallback", 0xab4567u));

        // 独立写测试 wire，保留 Map 键顺序及重复项。
        private static void Pack(ref MessagePackWriter w, object value)
        {
            switch (value)
            {
                case ValueTuple<string, object>[] map:
                    w.WriteMapHeader(map.Length);
                    foreach (var (key, v) in map) { w.Write(key); Pack(ref w, v); }
                    break;
                case object[] array:
                    w.WriteArrayHeader(array.Length);
                    foreach (var v in array) Pack(ref w, v);
                    break;
                case float f: w.Write(f); break;
                case double d: w.Write(d); break;
                case ulong u: w.WriteUInt64(u); break;
                case uint u32: w.WriteUInt32(u32); break;
                case int i: w.WriteInt32(i); break;
                case string s: w.Write(s); break;
                case bool b: w.Write(b); break;
                default: throw new ArgumentException("unsupported test value");
            }
        }

        private static void Frame(Stream stream, object fields)
        {
            var buf = new ArrayBufferWriter<byte>();
            var w = new MessagePackWriter(buf);
            Pack(ref w, fields);
            w.Flush();
            stream.Write(buf.WrittenSpan);
        }

        private static byte[] FileBytes(Action<MemoryStream, UInkTestEncoder> body, bool canvas = true)
        {
            using var ms = new MemoryStream();
            var e = new UInkTestEncoder(ms);
            e.Header(11, 1);
            if (canvas) e.Canvas(0);
            body(ms, e);
            return ms.ToArray();
        }

        private static object Ink(object width, object extra, object opacity = null) => Map(
            ("points", new object[] { Map(("width", width), ("y", 2), ("x", 3)) }),
            ("contentId", 0.0), ("undoId", 0f), ("opacity", opacity ?? 1f), ("texture", 0),
            ("color", Color), ("inkType", 1), ("extra", extra), ("type", 3));

        private static object Shape(object obj, object stroke = null, object geometry = null) => Map(
            ("geometry", geometry ?? Map(("centerY", 0), ("centerX", 1), ("width", 5), ("height", 8))),
            ("stroke", stroke ?? Map(("color", Color), ("width", 2), ("opacity", 1))),
            ("shapeType", 2), ("object", obj), ("contentId", 0), ("undoId", 0), ("type", 5));

        internal static int Run()
        {
            var suite = new UInkSuite("codec robustness");
            suite.Test("ExactNumericAndExtra", ExactNumericAndExtra);
            suite.Test("ShapeOrderAndObject", ShapeOrderAndObject);
            suite.Test("RegistryOrderAndIdentifiers", RegistryOrderAndIdentifiers);
            suite.Test("File8IdentityAfterRegistryRepair", File8IdentityAfterRegistryRepair);
            suite.Test("ScopeAndLazyReplacement", ScopeAndLazyReplacement);
            suite.Test("ClearNeighbours", ClearNeighbours);
            suite.Test("ClearNeighboursWithCorruptBodies", ClearNeighboursWithCorruptBodies);
            suite.Test("DepthAndLengthLimits", DepthAndLengthLimits);
            suite.Test("DenseFramedScalarsStopAtObjectLimit", DenseFramedScalarsStopAtObjectLimit);
            suite.Test("CumulativeCanvasAndContentIndexLimits", CumulativeCanvasAndContentIndexLimits);
            suite.Test("FieldFallbacks", FieldFallbacks);
            suite.Test("VisualMediaTransformAndPageCount", VisualMediaTransformAndPageCount);
            suite.Test("InapplicableFieldsAndExactCornerBound", InapplicableFieldsAndExactCornerBound);
            suite.Test("CanvasAndNibFallbacks", CanvasAndNibFallbacks);
            suite.Test("BoundedPrivateStrings", BoundedPrivateStrings);
            return suite.Finish();
        }

        private static void ExactNumericAndExtra(UInkChecks c)
        {
            object extra = Map(("icc:keep", "yes"), ("not:icc", "no"), ("icc:object", new object[] { 7, Map(("x", 5)) }));
            foreach (var width in new object[] { 16777217, 9007199254740993UL, ulong.MaxValue, 0.1d, float.NaN,
                double.PositiveInfinity, float.NegativeInfinity, false, -1, 0f })
            {
                var bad = UInkReader.Read(FileBytes((s, e) => { Frame(s, Ink(width, extra)); e.Ink(1, 1, 1, Points); }));
                c.Equal(1, bad.SkippedBlocks, $"width {width}");
                c.That(bad.RequiresSaveAs && bad.Document.Canvases.Single().Blocks.Single().ContentId == 1, "recovery continues");
            }
            var good = UInkReader.Read(FileBytes((s, e) =>
            {
                Frame(s, Ink(16777216, extra, 1.5));
                Frame(s, Ink(0.5d, false));
                Frame(s, Map(("type", 6), ("contentId", 0.25), ("undoId", 2)));
                Frame(s, Map(("type", 6), ("contentId", -1), ("undoId", 2)));
                Frame(s, Map(("type", 6), ("contentId", 4294967296d), ("undoId", 2)));
            }));
            var inks = good.Document.Canvases.Single().Blocks.Cast<UInkInk>().ToArray();
            c.Equal(3, good.SkippedBlocks, "nonintegral/out-of-range ID");
            c.Equal(2, inks.Length, "valid widths");
            c.Equal(1, inks[0].Extra.Count, "private projection");
            c.Equal("yes", inks[0].Extra["icc:keep"], "private string");
            c.Equal(16777216f, inks[0].Points[0].Width, "exact integer to float");
            c.Equal(1f, inks[0].Opacity, "INK-18");
            c.That(inks[1].Extra == null, "wrong extra type ignored");
            foreach (object time in new object[] { (1UL << 53) + 1, ulong.MaxValue, 9223372036854775808d, 18446744073709551616d })
            {
                using var stream = new MemoryStream();
                Frame(stream, new object[] { 0, 11d, GuidText, 1, 1, 0, time });
                var read = UInkReader.Read(stream.ToArray());
                if (time is double d && d >= 18446744073709551616d) c.Equal(UInkReadStatus.Rejected, read.Status, "2^64");
                else c.Equal(time is ulong n ? n : 1UL << 63, read.Document.Header.Time, "exact uint64 time");
            }
            var media = UInkReader.Read(FileBytes((s, _) => Frame(s, Map(("path", "a"), ("mimeType", "audio/wav"),
                ("type", 4), ("undoId", 0), ("contentId", 0), ("startTime", 9007199254740993UL)))));
            c.Equal(1, media.SkippedBlocks, "2^53+1 not exact as float64");
        }

        private static void ShapeOrderAndObject(UInkChecks c)
        {
            var result = UInkReader.Read(FileBytes((s, e) =>
            {
                Frame(s, Shape(Map(("id", GuidText), ("partCount", 1), ("revision", ulong.MaxValue))));
                Frame(s, Shape(Map(("id", GuidText), ("partCount", 1), ("revision", 1), ("revision", 2))));
                Frame(s, Shape(Map(("id", GuidText), ("partCount", 1), ("revision", 1)),
                    Map(("color", Map(("fallback", 1), ("fallback", 2))), ("opacity", 1), ("width", 2))));
            }));
            var shapes = result.Document.Canvases.Single().Blocks.Cast<UInkShape>().ToArray();
            c.Equal(2, result.SkippedBlocks, "TYPE-7 nested object or color invalidates whole Shape");
            c.Equal(2, result.DiagnosticCounts["TYPE-7"], "both nested duplicates diagnosed");
            c.Equal(1, shapes.Length, "only valid Shape survives");
            c.Equal(ulong.MaxValue, shapes[0].Object.Revision, "revision");
            c.That(shapes[0].Geometry is UInkRectGeometry { Width: 5 }, "order and duplicate object");
        }

        private static void RegistryOrderAndIdentifiers(UInkChecks c)
        {
            string other = UInkTestEncoder.WorkspaceGuid;
            var result = UInkReader.Read(FileBytes((s, e) => Frame(s, Map(("devices", new object[] {
                Map(("x", -5), ("y", 0), ("width", 64), ("height", 64), ("guid", GuidText), ("deviceType", 0),
                    ("hardware", Map(("identifiers", Map(("serial", "abc"), ("number", 3)))))),
                Map(("width", 1.5), ("height", 4), ("x", -2.5d), ("y", 0), ("zIndex", 0),
                    ("guid", other), ("parentDeviceGuid", GuidText), ("deviceType", 1)) }),
                ("workspaces", new object[] { Map(("workspaceType", 99), ("guid", GuidText)), Map(("guid", GuidText), ("workspaceType", 1)) }),
                ("type", 1))), false));
            var ext = result.Document.HeaderExtension;
            c.Equal(2, ext.Devices.Count, "devices");
            c.Equal<float?>(1.5f, ext.Devices[1].WindowWidth, "discriminator last");
            c.Equal(1, ext.Devices[0].Hardware.Identifiers.Count, "identifiers");
            c.Equal("abc", ext.Devices[0].Hardware.Identifiers["serial"], "nonprivate key");
            c.Equal(1, ext.Workspaces.Single().WorkspaceType, "HEXT-14 fallback and HEXT-2 duplicate");
            c.That(result.RequiresSaveAs, "registry recovery");
        }

        private static void File8IdentityAfterRegistryRepair(UInkChecks c)
        {
            string other = UInkTestEncoder.WorkspaceGuid;
            foreach (bool varyingWorkspace in new[] { true, false })
            {
                var result = UInkReader.Read(FileBytes((s, e) =>
                {
                    Frame(s, Map(("type", 1), ("workspaces", new object[] { Map(("guid", "invalid"), ("workspaceType", 0)) }),
                        ("devices", new object[] { Map(("guid", "invalid"), ("deviceType", 0)) })));
                    void Canvas(string id, uint revision)
                    {
                        Frame(s, Map(("type", 2), ("pageGuid", UInkTestEncoder.PageGuid(0)), ("pageIndex", 0),
                            ("pageNumber", revision), ("layerIndex", 0), ("layerNumber", 0),
                            ("workspaceGuid", varyingWorkspace ? id : GuidText), ("deviceGuid", varyingWorkspace ? GuidText : id)));
                    }
                    Canvas(GuidText, 1); Canvas(other, 2); Canvas(GuidText.ToUpperInvariant(), 3);
                }, false));
                var ext = result.Document.HeaderExtension;
                c.That(ext.Workspaces.Count == 0 && ext.Devices.Count == 0, "both registries fully repaired");
                var pages = result.Document.Canvases;
                c.That(pages.Select(p => p.Canvas.PageNumber).SequenceEqual(new[] { 2u, 3u }),
                    "different GUIDs survive and a case variant supersedes its first version");
                c.Equal(1, result.DiagnosticCounts["FILE-8"], "one replacement");
                c.Equal(GuidText, varyingWorkspace ? pages[1].Canvas.WorkspaceGuid : pages[1].Canvas.DeviceGuid, "normalized GUID");
            }

            var implicitResult = UInkReader.Read(FileBytes((s, _) =>
            {
                Frame(s, Map(("type", 1), ("workspaces", Array.Empty<object>()), ("devices", Array.Empty<object>())));
                foreach (string id in new[] { GuidText, other })
                    Frame(s, Map(("type", 2), ("pageGuid", UInkTestEncoder.PageGuid(0)), ("pageIndex", 0),
                        ("pageNumber", 1), ("layerIndex", 0), ("layerNumber", 0), ("workspaceGuid", id), ("deviceGuid", id)));
            }, false));
            c.Equal(1, implicitResult.Document.Canvases.Count, "empty registries still imply an empty key");
            c.Equal(1, implicitResult.DiagnosticCounts["FILE-8"], "different GUIDs share the implicit key");
        }

        private static void ScopeAndLazyReplacement(UInkChecks c)
        {
            var bytes = FileBytes((s, e) =>
            {
                e.Clear(0, 0); e.HeaderExtension(); e.Canvas(0);
                e.Ink(0, 0, 1, Points, UInkTestInkFault.InvalidWidth);
                e.Canvas(0); e.Ink(0, 0, 3, Points);
                Frame(s, Map(("pageGuid", "bad"), ("type", 2)));
                e.Ink(0, 0, 4, Points); e.Canvas(1); e.Clear(0, 0);
            }, false);
            var result = UInkReader.Read(bytes, new UInkReadOptions { MaterializeContent = false });
            c.Equal(4, result.SkippedBlocks, "early content, late extension, bad Canvas and orphan");
            c.Equal(1, result.DiagnosticCounts["FILE-8"], "superseded");
            var pages = result.Document.Canvases;
            c.Equal(2, pages.Count, "winners");
            c.Equal(0, pages[0].Blocks.Count, "lazy index");
            UInkReader.MaterializeContent(pages[1]); UInkReader.MaterializeContent(pages[0]); UInkReader.MaterializeContent(pages[0]);
            c.Equal(3u, ((UInkInk)pages[0].Blocks.Single()).Color.Fallback, "winner contents");
            c.That(pages[1].Blocks.Single() is UInkClear, "CLEAR-11 empty Canvas Clear");
            c.Equal(4, result.SkippedBlocks, "superseded malformed points never decoded");
        }

        private static void ClearNeighbours(UInkChecks c)
        {
            var result = UInkReader.Read(FileBytes((s, e) =>
            {
                e.Ink(0, 0, 1, Points); e.Clear(1, 0); e.Clear(2, 1); e.Ink(3, 1, 2, Points); e.Clear(4, 2);
            }));
            var blocks = result.Document.Canvases[0].Blocks;
            c.Equal(2, result.SkippedBlocks, "both neighboring directions invalidate Clear");
            c.That(result.RequiresSaveAs && blocks.OfType<UInkClear>().Single().ContentId == 4, "CLEAR-12/13");
        }

        private static void ClearNeighboursWithCorruptBodies(UInkChecks c)
        {
            var result = UInkReader.Read(FileBytes((s, e) =>
            {
                e.Clear(0, 0);
                e.Ink(1, 0, 2, Points, UInkTestInkFault.InvalidWidth);
                e.Ink(2, 1, 3, Points, UInkTestInkFault.InvalidWidth);
                e.Clear(3, 1);
                e.Ink(4, 2, 4, Points);
            }));
            c.Equal(2, result.DiagnosticCounts["CLEAR-12"], "invalid body on either side still supplies its undo ID");
            c.Equal(2, result.DiagnosticCounts["FILE-19"], "invalid points were skipped");
            c.Equal(4u, result.Document.Canvases.Single().Blocks.Single().ContentId, "only unrelated valid Ink remains");

            var noCrossing = UInkReader.Read(FileBytes((s, e) =>
            {
                e.Ink(0, 0, 1, Points);
                Frame(s, Map(("type", 3), ("contentId", 1), ("undoId", false)));
                e.Clear(2, 0);
                e.Ink(3, 1, 2, Points);
            }));
            c.That(noCrossing.Document.Canvases.Single().Blocks.OfType<UInkClear>().Any(),
                "Clear must not compare against an earlier non-neighbor when the physical neighbor has no readable ID");
        }

        private static void DenseFramedScalarsStopAtObjectLimit(UInkChecks c)
        {
            byte[] prefix = FileBytes((s, e) => e.Ink(0, 0, 1, Points));
            byte[] bytes = new byte[prefix.Length + 1_000_000]; // 每个 0x00 都是完整的 MessagePack 正整数。
            prefix.CopyTo(bytes, 0);
            int exceptions = 0, thread = Environment.CurrentManagedThreadId;
            void Observe(object sender, FirstChanceExceptionEventArgs args)
            {
                if (Environment.CurrentManagedThreadId == thread) exceptions++;
            }
            _ = UInkReader.Read(prefix); // 只计密集输入本身的耗时。
            UInkReadResult result;
            var timer = new Stopwatch();
            AppDomain.CurrentDomain.FirstChanceException += Observe;
            try
            {
                timer.Start();
                result = UInkReader.Read(bytes);
                timer.Stop();
            }
            finally { AppDomain.CurrentDomain.FirstChanceException -= Observe; }
            const int expectedScalars = 250_000 - 3; // Header、Canvas 和有效 Ink 占三个顶层对象。
            c.That(result.LimitExceeded && result.RequiresSaveAs && result.Status == UInkReadStatus.Recovered, "object budget");
            c.Equal(expectedScalars, result.SkippedBlocks, "bounded scalar count");
            c.Equal<long?>(prefix.Length + expectedScalars, result.FailureOffset, "first unprocessed object");
            c.Equal(1, result.Document.Canvases.Single().Blocks.Count, "prefix retained");
            c.Equal(0, exceptions, "no exceptions during scalar classification");
            c.That(timer.Elapsed < TimeSpan.FromSeconds(2), $"scalar scan duration: {timer.Elapsed.TotalMilliseconds:F0} ms");
        }

        private static void CumulativeCanvasAndContentIndexLimits(UInkChecks c)
        {
            var canvases = FileBytes((s, e) =>
            {
                for (int i = 0; i < 16_384; i++) e.Canvas(0);
                e.Canvas(1);
            }, false);
            var result = UInkReader.Read(canvases);
            c.That(result.LimitExceeded && result.Status == UInkReadStatus.Recovered &&
                result.DiagnosticCounts.ContainsKey("canvas-count-limit"), "cumulative canvas cap counts superseded records");
            c.Equal(16_384, result.Document.Canvases.Single().StreamOrdinal, "last in-budget Canvas wins");

            long stop = 0;
            byte[] frame = { 0x81, 0xa4, (byte)'t', (byte)'y', (byte)'p', (byte)'e', 3 };
            var content = FileBytes((s, e) =>
            {
                for (int i = 0; i < 200_000; i++)
                {
                    if (i == 100_000) e.Canvas(1);
                    s.Write(frame);
                }
                stop = s.Position;
                s.Write(frame);
                e.Canvas(2);
            });
            result = UInkReader.Read(content, new UInkReadOptions { MaterializeContent = false });
            c.That(result.LimitExceeded && result.Status == UInkReadStatus.Recovered &&
                result.DiagnosticCounts.ContainsKey("content-index-limit"), "frame limit is shared across canvases");
            c.Equal<long?>(stop, result.FailureOffset, "first over-budget content frame");
            c.That(result.Document.Canvases.Select(p => p.Frames.Count).SequenceEqual(new[] { 100_000, 100_000 }), "bounded prefix index");
        }

        private static void DepthAndLengthLimits(UInkChecks c)
        {
            foreach (var tail in new[] { Enumerable.Repeat((byte)0x91, 34).Concat(new byte[] { 0 }).ToArray(),
                new byte[] { 0xdb, 0, 0x80, 0, 1 }, new byte[] { 0xdd, 0, 0x10, 0, 0 } })
            {
                var result = UInkReader.Read(FileBytes((s, e) => s.Write(tail)));
                c.That(result.LimitExceeded && result.RequiresSaveAs && !result.TruncatedTail, "budget precedes allocation");
                c.Equal(1, result.Document.Canvases.Count, "valid prefix");
            }
        }

        private static void CanvasAndNibFallbacks(UInkChecks c)
        {
            object Canvas(int layer, object viewport) => Map(("type", 2), ("pageGuid", GuidText), ("pageIndex", 0),
                ("pageNumber", 1), ("layerIndex", layer), ("layerNumber", layer), ("viewport", viewport),
                ("background", Map(("color", Map(("fallback", false))))), ("pageKind", 99), ("binding", -1), ("pageState", 50));
            var fields = ((ValueTuple<string, object>[])Ink(2, Map())).Append(("nib", (object)Map(("shape", 1), ("aspect", double.NaN)))).ToArray();
            var result = UInkReader.Read(FileBytes((s, e) =>
            {
                Frame(s, Canvas(0, Map(("scale", 1), ("x", 5))));
                Frame(s, fields);
                Frame(s, Canvas(1, Map(("scale", 1), ("x", 3), ("y", 4))));
            }, false));
            var pages = result.Document.Canvases;
            c.Equal(2, pages.Count, "two layers");
            var root = pages[0].Canvas;
            c.That(root.Viewport == null && root.Background == null, "CANVAS-22 and invalid background");
            c.That(root.PageKind == 0 && root.Binding == 0 && root.PageState == 0, "CANVAS-12");
            c.That(pages[1].Canvas.PageKind == null && pages[1].Canvas.Viewport == null, "CANVAS-8");
            c.That(((UInkInk)pages[0].Blocks.Single()).Nib == null && result.RequiresSaveAs, "NIB-6");
        }

        private static void BoundedPrivateStrings(UInkChecks c)
        {
            var extra = Map(("icc:large", new string('a', 65537)), ("icc:small", "value"));
            var read = UInkReader.Read(FileBytes((s, e) => Frame(s, Ink(1, extra))));
            c.That(read.LimitExceeded && read.RequiresSaveAs && read.SkippedBlocks == 0, "private field budget");
            var ink = (UInkInk)read.Document.Canvases.Single().Blocks.Single();
            c.Equal(1, ink.Extra.Count, "oversized value omitted");
            c.Equal("value", ink.Extra["icc:small"], "later private value");
        }

        private static void VisualMediaTransformAndPageCount(UInkChecks c)
        {
            var identity = new[] { 1f, 0f, 0f, 1f, 0f, 0f };
            var baseFields = Map(("type", 4), ("contentId", 0), ("undoId", 0), ("path", "a.pdf"),
                ("mimeType", "application/pdf"), ("width", 5), ("height", 6));
            UInkReadResult ReadMedia(params (string, object)[] extra) =>
                UInkReader.Read(FileBytes((s, _) => Frame(s, baseFields.Concat(extra).ToArray())));
            UInkMedia Media(UInkReadResult result) => (UInkMedia)result.Document.Canvases.Single().Blocks.Single();

            var absent = ReadMedia();
            c.Floats(identity, Media(absent).Transform, "missing transform defaults to identity");
            c.Equal(1, absent.DiagnosticCounts["MEDIA-2"], "missing transform note");
            c.That(!absent.RequiresSaveAs, "legal omission does not require Save As");

            var malformed = ReadMedia(("transform", false));
            c.Floats(identity, Media(malformed).Transform, "malformed transform defaults to identity");
            c.That(malformed.RequiresSaveAs && malformed.DiagnosticCounts["MEDIA-2"] == 1, "malformed transform is lossy");

            var zero = ReadMedia(("transform", new object[] { 1, 0, 0, 1, 0, 0 }), ("pageCount", 0));
            c.That(Media(zero).PageCount == null && zero.DiagnosticCounts["MEDIA-9"] == 1, "zero page count ignored and diagnosed");

            var doc = absent.Document;
            Media(absent).Transform = null;
            Media(absent).PageCount = 0;
            using var stream = new MemoryStream();
            UInkWriter.Save(doc, stream);
            var self = UInkReader.Read(stream.ToArray());
            c.Equal(0, self.Diagnostics.Count, "writer explicitly emits the default visual transform");
            c.Floats(identity, Media(self).Transform, "self-produced identity");
            c.Equal<uint?>(null, Media(self).PageCount, "writer omits an unknown PDF page count");
        }

        private static void InapplicableFieldsAndExactCornerBound(UInkChecks c)
        {
            var ink = ((ValueTuple<string, object>[])Ink(1, Map())).Concat(Map(
                ("nib", Map(("shape", 1), ("aspect", 1))), ("cap", false))).ToArray();
            var stroke = Map(("color", Color), ("width", 2), ("opacity", 1), ("startMarker", false),
                ("endMarker", Map(("unexpected", 0))));
            float epsilon = float.Epsilon;
            var geometry = Map(("width", 3 * epsilon), ("height", 3 * epsilon), ("centerX", 0), ("centerY", 0),
                ("cornerRadiusX", 2 * epsilon), ("cornerRadiusY", 2 * epsilon));
            var result = UInkReader.Read(FileBytes((s, _) =>
            {
                Frame(s, ink);
                Frame(s, Shape(Map(("id", GuidText), ("partCount", 1), ("revision", 1)), stroke, geometry));
            }));
            var blocks = result.Document.Canvases.Single().Blocks;
            c.Equal(0, result.SkippedBlocks, "irrelevant values cannot invalidate a block");
            c.That(blocks[0] is UInkInk { Cap: null, Nib.Shape: 1 }, "NIB-3 ignores even a malformed cap");
            var shape = (UInkShape)blocks[1];
            c.That(shape.Stroke is { StartMarker: null, EndMarker: null } &&
                result.DiagnosticCounts["SHAPE-9"] == 1, "SHAPE-9 keeps the stroke and skips malformed markers");
            c.That(shape.Geometry is UInkRectGeometry { CornerRadiusX: null, CornerRadiusY: null } &&
                result.DiagnosticCounts["SHAPE-3"] == 1, "exact half-width is smaller than the float-rounded half-width");
        }

        private static void FieldFallbacks(UInkChecks c)
        {
            var stroke = Map(("color", Map(("fallback", 0xffabcdefu), ("components", new object[] { 1, 2 }))),
                ("opacity", -2), ("width", 3), ("lineCap", 88), ("dashArray", new object[] { 1, -1 }));
            var geom = Map(("width", 4), ("height", 2), ("centerX", 0), ("centerY", 0), ("cornerRadiusX", 5));
            var result = UInkReader.Read(FileBytes((s, e) =>
            {
                Frame(s, Shape(Map(("id", GuidText), ("partCount", 1), ("revision", 1)), stroke, geom));
                Frame(s, Map(("type", 4), ("contentId", 1), ("undoId", 1), ("path", "x"), ("mimeType", "image/png"),
                    ("width", 4), ("height", 6), ("transform", new object[] { 1, 2 }), ("fit", 20), ("opacity", 2)));
            }));
            var blocks = result.Document.Canvases.Single().Blocks;
            var shape = (UInkShape)blocks[0];
            c.That(((UInkRectGeometry)shape.Geometry).CornerRadiusX == null && shape.Stroke.DashArray == null, "SHAPE-3/7");
            c.Equal(0xabcdefu, shape.Stroke.Color.Fallback, "COLOR-3");
            c.That(shape.Stroke.Color.Components == null && shape.Stroke.Opacity == 0 && shape.Stroke.LineCap == 0, "COLOR-2 NIB-7 SHAPE-23");
            var media = (UInkMedia)blocks[1];
            c.Floats(new float[] { 1, 0, 0, 1, 0, 0 }, media.Transform, "MEDIA-2");
            c.That(media.Fit == 0 && media.Opacity == 1 && result.RequiresSaveAs, "MEDIA-3/12");
        }
    }
}
