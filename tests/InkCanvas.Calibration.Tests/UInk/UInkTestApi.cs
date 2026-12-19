using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Ink_Canvas;
using System.Windows.Ink;
using System.Windows.Media;
using Ink_Canvas.UInk;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal enum UInkTestStatus { Ok, Rejected, Recovered }
    internal enum UInkTestItemKind { Ink, Shape, Media }

    internal sealed class UInkTestLoadResult
    {
        public UInkTestStatus Status { get; set; }
        public int? HeaderVersion { get; set; }
        public string HeaderGuid { get; set; }
        public string Error { get; set; }
        public bool Truncated { get; set; }
        public bool StoppedOnCorruption { get; set; }
        public int SkippedBlocks { get; set; }
        public bool RequiresSaveAs { get; set; }
        public string SelectedWorkspaceType { get; set; }
        public string HostId { get; set; }
        public int CurrentPageDisplayIndex { get; set; }
        public List<UInkTestPage> Pages = new();
        public List<UInkTestPage> RetainedPages = new();
        public List<(string Guid, int WorkspaceType, int PageCount)> UndisplayedWorkspaces = new();
    }

    internal sealed class UInkTestPage
    {
        public string PageGuid { get; set; }
        public uint OriginalPageIndex { get; set; }
        public int DisplayIndex { get; set; }
        public uint PageNumber { get; set; }
        public int? SlideId { get; set; }
        public int? Binding { get; set; }
        public int? PageState { get; set; }
        public int? PageKind { get; set; }
        public bool Unbound { get; set; }
        public int? SlideIndex { get; set; }
        public uint? BackgroundRgb { get; set; }
        public int? BackgroundPattern { get; set; }
        public (float x, float y, float scale)? Viewport { get; set; }
        public List<UInkTestItem> Items = new();
        public int UndoGroupCount { get; set; }
    }

    internal sealed class UInkTestItem
    {
        public UInkTestItemKind Kind { get; set; }
        public int FileInkType { get; set; }
        public float FileOpacity { get; set; }
        public int InkType { get; set; }
        public uint ColorRgb { get; set; }
        public float Opacity { get; set; }
        public int PointCount { get; set; }
        public float[] AbsX { get; set; }
        public float[] AbsY { get; set; }
        public float[] Width { get; set; }
        public int? NibShape { get; set; }
        public float? NibAspect { get; set; }
        public string[] DisplayDiagnostics { get; set; } = Array.Empty<string>();
        public int Cap { get; set; }
        public int ShapeType { get; set; }
        public bool HasFill { get; set; }
        public bool HasStroke { get; set; }
        public uint? FillColorRgb { get; set; }
        public float? FillOpacity { get; set; }
        public float? StrokeWidth { get; set; }
        public float? DashOffset { get; set; }
        public float? CornerRadiusX { get; set; }
        public float? CornerRadiusY { get; set; }
        public int LineCap { get; set; }
        public int LineJoin { get; set; }
        public float[] Dash { get; set; }
        public int StartMarker { get; set; }
        public int EndMarker { get; set; }
        public string ObjectId { get; set; }
        public int ObjectPartIndex { get; set; }
        public string MediaPath { get; set; }
        public string MediaMime { get; set; }
        // 局部框是应用 viewport 前的尺寸，矩阵保存合成 viewport 后的 Device 变换。
        public float[] MediaTransform { get; set; }
        public float? MediaWidth { get; set; }
        public float? MediaHeight { get; set; }
        public float[] MediaCrop { get; set; }
        public float MediaOpacity { get; set; }
        public int MediaFit { get; set; }
        public bool MediaResourceAvailable { get; set; }
        public bool MediaPlaceholder { get; set; }
        public uint UndoGroupOrdinal { get; set; }
    }

    internal readonly record struct UInkTestTimings(
        double ReadBytesMs, double DecodeMs, double MapToPagesMs, double BuildStrokesMs);

    internal static class UInkTestApi
    {
        public static UInkStructure ReadStructure(string path) => new(UInkReader.Read(path));

        public static UInkTestLoadResult Load(string path) => LoadTimed(path).Result;

        public static UInkTestLoadResult Load(string path, Func<int, int?> resolveSlide) => LoadTimed(path, resolveSlide).Result;

        public static (UInkTestLoadResult Result, UInkTestTimings Timings) LoadTimed(string path, Func<int, int?> resolveSlide = null)
        {
            var result = new UInkTestLoadResult { Status = UInkTestStatus.Rejected };
            double readMs = 0, decodeMs = 0, mapMs = 0;
            var clock = Stopwatch.StartNew();
            var build = new Stopwatch();
            var decodeContent = new Stopwatch();
            try
            {
                if (new FileInfo(path).Length > UInkReader.MaxFileBytes)
                {
                    result.RequiresSaveAs = true;
                    result.Error = "UInk file exceeds the read budget.";
                    return (result, new UInkTestTimings(clock.Elapsed.TotalMilliseconds, 0, 0, 0));
                }
                byte[] bytes = File.ReadAllBytes(path);
                readMs = clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                var decoded = UInkReader.Read(bytes, new UInkReadOptions { MaterializeContent = false });
                var document = decoded.Document;
                result.Truncated = decoded.TruncatedTail;
                result.StoppedOnCorruption = decoded.StoppedOnCorruption;
                result.SkippedBlocks = decoded.SkippedBlocks;
                result.RequiresSaveAs = decoded.RequiresSaveAs;
                decodeMs = clock.Elapsed.TotalMilliseconds;
                if (document?.Header == null)
                {
                    result.Error = "UInkReader rejected the header or document.";
                    return (result, new UInkTestTimings(readMs, decodeMs, 0, 0));
                }

                result.HeaderVersion = document.Header.Version;
                result.HeaderGuid = document.Header.Guid;
                clock.Restart();
                MapPages(path, decoded, result, build, decodeContent, resolveSlide);
                result.SkippedBlocks = decoded.SkippedBlocks;
                result.RequiresSaveAs = decoded.RequiresSaveAs;
                // 延迟解码仍计入 Decode，使 Bench A 的 Map 阶段与基线可比。
                decodeMs += decodeContent.Elapsed.TotalMilliseconds;
                mapMs = clock.Elapsed.TotalMilliseconds - build.Elapsed.TotalMilliseconds - decodeContent.Elapsed.TotalMilliseconds;
                result.Status = decoded.Status == UInkReadStatus.Recovered ? UInkTestStatus.Recovered : UInkTestStatus.Ok;
            }
            catch (Exception ex)
            {
                result.Pages.Clear();
                result.RetainedPages.Clear();
                result.Error = ex.ToString();
            }
            return (result, new UInkTestTimings(readMs, decodeMs, mapMs, build.Elapsed.TotalMilliseconds));
        }

        private static void MapPages(string path, UInkReadResult read, UInkTestLoadResult result, Stopwatch build,
            Stopwatch decodeContent, Func<int, int?> resolveSlide)
        {
            void Decode(UInkCanvasRecord record)
            {
                decodeContent.Start();
                try { UInkReader.MaterializeContent(record); }
                finally { decodeContent.Stop(); }
            }
            var diagnostics = new Dictionary<IUInkContentBlock, List<string>>();
            IUInkContentBlock displayBlock = null;
            Action<string> addNote = null;
            void DisplayNote(string reason)
            {
                if (!diagnostics.TryGetValue(displayBlock, out var notes))
                    diagnostics.Add(displayBlock, notes = new List<string>());
                notes.Add(reason);
                addNote(reason);
            }
            Action<string> recordDisplayNote = DisplayNote;
            Stroke Convert(IUInkContentBlock block, UInkCoordinateMap map, Action<string> note, out StrokeCollection parts)
            {
                build.Start();
                displayBlock = block;
                addNote = note;
                try { return UInkConversion.BlockToStroke(block, map, recordDisplayNote, out parts); }
                finally { build.Stop(); }
            }
            var projection = UInkPageProjection.Build(read, 1, 1, resolveSlide, Convert, Decode);
            result.SelectedWorkspaceType = ((UInkWorkspaceType)(projection.Workspace?.WorkspaceType ?? 0)).ToString();
            result.HostId = projection.Workspace?.HostId;
            result.CurrentPageDisplayIndex = projection.CurrentPageDisplayIndex;
            result.UndisplayedWorkspaces.AddRange(projection.UndisplayedWorkspaces);
            string cachePath = Path.Combine(Path.GetTempPath(), "UInkFixture_" + Guid.NewGuid().ToString("N"));
            try
            {
                using var resources = UInkMediaRestoreCache.Open(path, cachePath);
                foreach (var page in projection.Pages) result.Pages.Add(Inspect(page, resources));
                foreach (var page in projection.RetainedPages) result.RetainedPages.Add(Inspect(page, resources));
            }
            finally
            {
                if (Directory.Exists(cachePath)) Directory.Delete(cachePath, true);
            }

            UInkTestPage Inspect(UInkPageData data, UInkMediaRestoreCache resources)
            {
                data.EnsureMaterialized();
                var canvas = data.Canvas;
                var page = new UInkTestPage
                {
                    PageGuid = canvas.PageGuid, OriginalPageIndex = canvas.PageIndex,
                    DisplayIndex = data.DisplayIndex, PageNumber = canvas.PageNumber,
                    PageState = canvas.PageState ?? 0, PageKind = data.PageKind, Binding = data.Binding,
                    SlideId = data.SlideId, SlideIndex = data.SlideIndex, Unbound = data.IsUnbound,
                    BackgroundRgb = canvas.Background?.Color?.Fallback, BackgroundPattern = canvas.Background?.Pattern ?? 0,
                    Viewport = canvas.Viewport == null ? null : (canvas.Viewport.X, canvas.Viewport.Y, canvas.Viewport.Scale),
                    UndoGroupCount = data.History.Length
                };
                MainWindow.PrepareUInkMediaFiles(data, resources);
                var coordinates = UInkMediaMapper.PageCoordinates(canvas, 1, 1);
                int mediaIndex = 0;
                foreach (var (block, stroke, ordinal) in data.Items)
                {
                    var item = block is UInkMedia media
                        ? MediaItem(media, coordinates, data.MediaFiles[mediaIndex++] != null)
                        : StrokeItem(block, stroke, (uint)ordinal);
                    if (block is UInkShape { Geometry: UInkLineGeometry line })
                    {
                        item.PointCount = line.Points.Count;
                        item.AbsX = new float[line.Points.Count];
                        item.AbsY = new float[line.Points.Count];
                        for (int j = 0; j < line.Points.Count; j++)
                        {
                            var point = coordinates.ToDip(line.Points[j].X, line.Points[j].Y);
                            item.AbsX[j] = (float)point.X;
                            item.AbsY[j] = (float)point.Y;
                        }
                    }
                    item.UndoGroupOrdinal = (uint)ordinal;
                    if (diagnostics.TryGetValue(block, out var notes)) item.DisplayDiagnostics = notes.ToArray();
                    page.Items.Add(item);
                }
                return page;
            }
        }

        private static UInkTestItem MediaItem(UInkMedia media, UInkCoordinateMap coordinates, bool available)
        {
            var crop = media.Crop;
            return new UInkTestItem
            {
                Kind = UInkTestItemKind.Media,
                MediaPath = media.Path,
                MediaMime = media.MimeType,
                MediaTransform = media.Transform == null ? null : UInkCoordinateMap.Identity.MediaMatrixFromDip(
                    coordinates.MapMediaMatrix(media.Transform)),
                MediaWidth = media.Width,
                MediaHeight = media.Height,
                MediaFit = media.Fit ?? 0,
                MediaCrop = crop == null ? null : new[] { crop.X, crop.Y, crop.Width, crop.Height },
                MediaOpacity = media.Opacity ?? 1f,
                MediaResourceAvailable = available,
                MediaPlaceholder = !available
            };
        }

        private static UInkTestItem StrokeItem(IUInkContentBlock block, Stroke stroke, uint ordinal)
        {
            var da = stroke.DrawingAttributes;
            var item = new UInkTestItem
            {
                ColorRgb = Rgb(da.Color),
                Opacity = da.Color.A / 255f,
                UndoGroupOrdinal = ordinal,
            };
            if (block is UInkInk ink)
            {
                item.FileInkType = ink.InkType;
                item.FileOpacity = ink.Opacity;
                item.Cap = ink.Cap ?? 0;
                item.Kind = UInkTestItemKind.Ink;
                item.InkType = da.IsHighlighter ? 2 : 1;
                item.NibShape = da.StylusTip == StylusTip.Rectangle ? 1 : 0;
                if (item.NibShape == 1) item.NibAspect = (float)(da.Width / da.Height);
                item.Width = new float[stroke.StylusPoints.Count];
            }
            else if (block is UInkShape shape)
            {
                // SHAPE-3/4/7/9/11：从已解码的公共字段检查文件，显示回退另行记录。
                item.Kind = UInkTestItemKind.Shape;
                item.ShapeType = shape.ShapeType;
                item.HasStroke = shape.Stroke != null;
                item.HasFill = shape.Fill != null;
                item.ColorRgb = (shape.Stroke?.Color ?? shape.Fill?.Color)?.Fallback ?? 0;
                item.Opacity = shape.Stroke?.Opacity ?? shape.Fill?.Opacity ?? 1;
                item.StrokeWidth = shape.Stroke?.Width;
                item.FillColorRgb = shape.Fill?.Color?.Fallback;
                item.FillOpacity = shape.Fill?.Opacity;
                item.Dash = shape.Stroke?.DashArray?.ToArray();
                item.DashOffset = shape.Stroke?.DashOffset;
                item.StartMarker = shape.Stroke?.StartMarker ?? 0;
                item.EndMarker = shape.Stroke?.EndMarker ?? 0;
                item.LineCap = shape.Stroke?.LineCap ?? 0;
                item.LineJoin = shape.Stroke?.LineJoin ?? 0;
                item.CornerRadiusX = (shape.Geometry as UInkRectGeometry)?.CornerRadiusX;
                item.CornerRadiusY = (shape.Geometry as UInkRectGeometry)?.CornerRadiusY;
                item.ObjectId = shape.Object?.Id ?? shape.Object?.Ref;
                item.ObjectPartIndex = (int)(shape.Object?.PartIndex ?? 0);
            }

            var points = stroke.StylusPoints;
            item.PointCount = points.Count;
            item.AbsX = new float[points.Count];
            item.AbsY = new float[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                var point = points[i];
                item.AbsX[i] = (float)point.X;
                item.AbsY[i] = (float)point.Y;
                if (item.Width != null)
                {
                    double q = da.IgnorePressure ? 1 : 0.25 + 1.5 * point.PressureFactor;
                    item.Width[i] = (float)(q * da.Height);
                }
            }
            return item;
        }

        private static uint Rgb(Color color) => (uint)((color.R << 16) | (color.G << 8) | color.B);

        public static (StrokeCollection Strokes, byte[] Bytes) SaveStrokesAndReload(StrokeCollection strokes, double dpiScale)
        {
            var (pages, bytes) = SavePagesAndReload(new[] { strokes }, dpiScale);
            return (pages.Count == 0 ? new StrokeCollection() : pages[0], bytes);
        }

        public static (List<StrokeCollection> Pages, byte[] Bytes) SavePagesAndReload(
            IReadOnlyList<StrokeCollection> pages, double dpiScale)
        {
            var inputs = new List<UInkPageInput>(pages.Count);
            for (int i = 0; i < pages.Count; i++)
            {
                string pageGuid = FormattableString.Invariant($"cccccccc-0000-4000-8000-{i + 1:x12}");
                inputs.Add(new UInkPageInput
                {
                    Canvas = UInkIccMapper.BuildCanvas("", "", pageGuid, (uint)i, (uint)i + 1, null, null),
                    Strokes = pages[i],
                });
            }

            var document = UInkIccMapper.BuildDocument("ffffffff-0000-4000-8000-000000000000", null, null, inputs, 0, dpiScale, dpiScale);
            using var stream = new MemoryStream();
            UInkWriter.Save(document, stream);
            byte[] bytes = stream.ToArray();
            var loaded = UInkReader.Read(bytes, new UInkReadOptions { MaterializeContent = false });
            // 读回失败时保留原始字节，使测试仍能定位写入标记或字段的错误。
            if (loaded.Document == null) return (new List<StrokeCollection>(), bytes);
            var mapped = UInkIccMapper.BuildPageIndex(loaded, dpiScale, dpiScale);
            foreach (var page in mapped.Pages) page.EnsureMaterialized();
            return (mapped.Pages.ConvertAll(page => page.FinalStrokes), bytes);
        }
    }
}
