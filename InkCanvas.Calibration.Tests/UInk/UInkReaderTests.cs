using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ink_Canvas.UInk;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal sealed class UInkStructure
    {
        internal readonly UInkReadResult Read;
        internal readonly List<CanvasView> Canvases;
        internal UInkReadStatus Status => Read.Status;
        internal ushort? Version => Read.Version;
        internal long? FailureOffset => Read.FailureOffset;
        internal bool TruncatedTail => Read.TruncatedTail;
        internal bool StoppedOnCorruption => Read.StoppedOnCorruption;
        internal bool RequiresSaveAs => Read.RequiresSaveAs;
        internal int SkippedBlocks => Read.SkippedBlocks;
        internal int UnknownBlocks => Read.UnknownBlocks;
        internal int Superseded => Read.DiagnosticCounts.GetValueOrDefault("FILE-8");
        internal UInkStructure(UInkReadResult read)
        {
            Read = read;
            Canvases = read.Document?.Canvases.ConvertAll(r => new CanvasView(r)) ?? new();
        }

        internal sealed class CanvasView
        {
            internal readonly UInkCanvas Metadata;
            internal readonly string Types;
            internal readonly Dictionary<UInkBlockType, int> Counts = new();
            internal int ClearCount => Counts.GetValueOrDefault(UInkBlockType.Clear);
            internal (string, string, string, uint) Key =>
                (Metadata.WorkspaceGuid, Metadata.DeviceGuid, Metadata.PageGuid, Metadata.LayerIndex);
            internal CanvasView(UInkCanvasRecord rec)
            {
                Metadata = rec.Canvas;
                var types = new char[rec.Blocks.Count];
                for (int i = 0; i < types.Length; i++)
                {
                    var type = rec.Blocks[i] switch
                    {
                        UInkInk => UInkBlockType.Ink, UInkShape => UInkBlockType.Shape,
                        UInkMedia => UInkBlockType.Media, UInkClear => UInkBlockType.Clear,
                        _ => throw new InvalidDataException()
                    };
                    types[i] = type.ToString()[0];
                    Counts[type] = Counts.GetValueOrDefault(type) + 1;
                }
                Types = new string(types);
            }
        }
    }

    internal static class UInkReaderTests
    {
        internal static bool IsRequested(string[] args) => UInkSuites.IsRequested(args) || args.Contains("--uink-reader");

        internal static int Dispatch(string[] args)
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "TestData", "UInk", "v11");
            var prior = new List<string>();
            bool reader = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--uink-reader")
                {
                    reader = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) dir = args[++i];
                    continue;
                }
                if (args[i] == "--uink-fixtures" && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    dir = args[i + 1];
                prior.Add(args[i]);
            }
            return UInkSuites.Run(prior.ToArray(), () =>
            {
                int code = 0;
                bool all = prior.Contains("--uink-all");
                if (reader || all) code |= Fixtures(dir);
                if (all || prior.Contains("--uink-robust")) code |= UInkCodecCases.Run();
                if (all || prior.Contains("--uink-roundtrip")) code |= UInkTransactionTests.Run();
                return code;
            });
        }

        private readonly record struct Canvas(int Page, uint Index, string Blocks, uint Layer = 0, int Ws = 0, int Device = 0);
        private static int Fixtures(string dir)
        {
            var suite = new UInkSuite("reader");
            void Check(string name, int fileId, Canvas[] expected, int skipped = 0, int unknown = 0,
                int superseded = 0, ushort version = 11, long? tail = null, long? corrupt = null, Action<UInkChecks, UInkStructure> more = null)
            {
                suite.Test(name, c =>
                {
                    var s = UInkTestApi.ReadStructure(Path.Combine(dir, name + ".uink"));
                    var r = s;
                    c.Equal(tail.HasValue || corrupt.HasValue ? UInkReadStatus.Recovered : UInkReadStatus.Ok, r.Status, "status");
                    c.Equal<ushort?>(version, r.Version, "version");
                    c.Equal(tail.HasValue, r.TruncatedTail, "truncated");
                    c.Equal(corrupt.HasValue, r.StoppedOnCorruption, "corrupt");
                    if (tail.HasValue || corrupt.HasValue) c.Equal(tail ?? corrupt, r.FailureOffset, "first incomplete frame");
                    c.Equal(skipped, r.SkippedBlocks, "skipped");
                    c.Equal(unknown, r.UnknownBlocks, "unknown");
                    c.Equal(superseded, s.Superseded, "superseded");
                    if (skipped != 0 || tail.HasValue || corrupt.HasValue) c.That(r.RequiresSaveAs, "requires Save As");
                    c.Equal(expected.Length, s.Canvases.Count, "winning Canvas count");
                    for (int i = 0; i < Math.Min(expected.Length, s.Canvases.Count); i++)
                    {
                        var e = expected[i];
                        var a = s.Canvases[i];
                        string Id(string prefix, int n) => n == 0 ? "" : $"{prefix}-{fileId:x4}-4000-8000-{n:x12}";
                        c.Equal((Id("aaaaaaaa", e.Ws), Id("dddddddd", e.Device), Id("cccccccc", e.Page), e.Layer), a.Key, $"Canvas {i} key");
                        c.Equal(e.Index, a.Metadata.PageIndex, $"Canvas {i} pageIndex");
                        c.Equal(e.Blocks, a.Types, $"Canvas {i} content stream");
                        c.Equal(e.Blocks.Count(b => b == 'C'), a.ClearCount, $"Canvas {i} Clear count");
                    }
                    more?.Invoke(c, s);
                });
            }

            // 来自 fixtures.json.objects 的固定期望；不使用被测解码器生成标准答案。
            Check("core-pages", 1, new Canvas[] { new(1, 0, "III"), new(2, 1, "SSSSSSS"), new(3, 2, "") });
            Check("core-page-append", 2, new Canvas[] { new(10, 0, "I", 0, 1, 1), new(12, 2, "I", 0, 1, 1),
                new(11, 2, "IIS", 0, 1, 1) }, superseded: 2, more: (c, s) => c.Equal(3u, s.Canvases[2].Metadata.PageNumber, "B″"));
            Check("basic-appearance", 3, new Canvas[] { new(1, 0, "IIIISSSSSS", 0, 1, 1) },
                more: (c, s) =>
                {
                    c.Equal<int?>(1, s.Canvases[0].Metadata.Background?.Pattern, "dots");
                    var blocks = s.Read.Document.Canvases[0].Blocks;
                    var highlighter = (UInkInk)blocks[1];
                    c.Equal(1, highlighter.Nib.Shape, "rectangular nib");
                    c.Equal<float?>(0.125f, highlighter.Nib.Aspect, "nib aspect");
                    c.Equal<int?>(null, highlighter.Cap, "rectangle ignores cap");
                    c.Equal<int?>(2, ((UInkInk)blocks[3]).Cap, "butt cap");
                    c.Equal<float?>(24, ((UInkRectGeometry)((UInkShape)blocks[8]).Geometry).CornerRadiusX, "corner X");
                });
            Check("standard-ppt", 4, new Canvas[] { new(1, 0, "I", 0, 1, 1), new(2, 1, "IS", 0, 1, 1),
                new(3, 2, "I", 0, 1, 1), new(4, 3, "I", 0, 1, 1), new(5, 4, "I", 0, 1, 1) }, more: (c, s) =>
            {
                c.Equal<int?>(257, s.Canvases[1].Metadata.SlideId, "SlideID");
                c.Equal<int?>(1, s.Canvases[2].Metadata.Binding, "index binding");
                c.Equal<int?>(1, s.Canvases[3].Metadata.PageState, "retained");
                c.Equal<int?>(1, s.Canvases[4].Metadata.PageKind, "end screen");
            });
            Check("standard-media", 5, new Canvas[] { new(1, 0, "MMMMIMMM", 0, 1, 1) },
                more: (c, s) =>
                {
                    c.Near(1.5, s.Canvases[0].Metadata.Viewport?.Scale, "zoom");
                    var m = (UInkMedia)s.Read.Document.Canvases[0].Blocks[2];
                    c.Equal(16f, m.Crop.Width, "crop width");
                    c.Equal<int?>(0, m.Fit, "fit");
                    c.Floats(new float[] { 0, 1, -1, 0, 880, 100 }, m.Transform, "media transform");
                });
            suite.Test("standard-media.uink.extra", c =>
            {
                using var zip = new UInkExtraArchive(Path.Combine(dir, "standard-media.uink.extra"));
                c.Equal(4, zip.EntryCount, "ZIP entries");
                foreach (string path in new[] { "audio/chime.wav", "documents/handout.pdf", "images/badge.svg", "images/quadrants.png" })
                    c.That(zip.Contains(path), path);
                c.That(!zip.Contains("images/missing.png"), "missing reference");
            });
            Check("standard-shape-object", 6, new Canvas[] { new(1, 0, new string('S', 16) + "I") });
            Check("full-layers-devices", 7, new Canvas[] { new(1, 0, "I", 0, 1, 1), new(1, 0, "S", 1, 1, 1),
                new(1, 0, "I", 0, 1, 2), new(2, 0, "I", 0, 2, 3) });
            Check("full-hdr-advanced", 8, new Canvas[] { new(1, 0, "IIISIS") }, more: (c, s) =>
            {
                var blocks = s.Read.Document.Canvases[0].Blocks;
                var anchors = ((UInkInk)blocks[1]).StyleAnchors;
                c.Equal(2, anchors.Count, "sparse style anchors");
                c.Equal(14037892u, anchors[1].Color.Fallback, "last anchor color");
                c.Near(0.3, anchors[1].Opacity, "last anchor opacity");
                c.Equal(130, ((UInkInk)blocks[2]).Texture, "unknown texture retained");
            });
            Check("full-shape-preset", 9, new Canvas[] { new(1, 0, new string('S', 16)) });
            Check("inkeys-erase-clear", 10, new Canvas[] { new(1, 0, "ISICIIII") });
            Check("compat-v10", 11, new Canvas[] { new(1, 0, "II"), new(2, 1, "SS") }, version: 10);
            Check("fallback-unknown", 12, new Canvas[] { new(1, 0, "ISSMI", 0, 1, 1) }, skipped: 2, unknown: 1,
                more: (c, s) =>
                {
                    c.Equal<int?>(0, s.Canvases[0].Metadata.Background?.Pattern, "unknown pattern");
                    var blocks = s.Read.Document.Canvases[0].Blocks;
                    c.Equal<int?>(0, ((UInkShape)blocks[1]).Stroke.EndMarker, "unknown marker");
                    c.Equal(0, ((UInkShape)blocks[2]).Fill.FillType, "unknown fill");
                    c.Equal<int?>(0, ((UInkMedia)blocks[3]).Fit, "unknown fit");
                });
            Check("truncated-tail", 13, new Canvas[] { new(1, 0, "II") }, tail: 553);
            Check("corrupt-middle", 14, new Canvas[] { new(1, 0, "I") }, corrupt: 371);
            Check("future-minor", 15, new Canvas[] { new(1, 0, "ISI") }, skipped: 1, unknown: 1, version: 12);
            Check("core-shape-curves", 0x16, new Canvas[] { new(1, 0, "SSSSS") });
            return suite.Finish();
        }
    }
}
