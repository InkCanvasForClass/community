using OSVersionExtension;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using SysPoint = System.Windows.Point;
using WinRtInkAnalyzer = global::Windows.UI.Input.Inking.Analysis.InkAnalyzer;

namespace Ink_Canvas.Helpers
{
    internal class ModernInkAnalyzer : IDisposable
    {
        public static readonly Guid ShapeStrokePropertyGuid = new Guid("11111111-2222-3333-4444-555555555555");

        private global::Windows.UI.Input.Inking.Analysis.InkAnalyzer _internalAnalyzer;
        private readonly Dictionary<Stroke, uint> _strokeIdMap = new Dictionary<Stroke, uint>();
        private readonly Dictionary<uint, Stroke> _reverseIdMap = new Dictionary<uint, Stroke>();
        private readonly object _syncLock = new object();
        private readonly SemaphoreSlim _analysisGate = new SemaphoreSlim(1, 1);

        public ModernInkAnalyzer()
        {
            if (!WinRtInkShapeRecognizer.IsApiAvailable)
                return;

            var initializationTimer = Stopwatch.StartNew();
            _internalAnalyzer = new global::Windows.UI.Input.Inking.Analysis.InkAnalyzer();
            initializationTimer.Stop();
            LogHelper.WriteLogToFile(
                "[几何语义] WinRT分析器初始化耗时=" +
                initializationTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms",
                LogHelper.LogType.Info);
        }

        private void AddStrokeInternal(Stroke stroke)
        {
            if (stroke.ContainsPropertyData(ShapeStrokePropertyGuid))
                return;

            var inkStroke = WinRtInkShapeRecognizer.CreateInkStrokeFromWpf(stroke);
            if (inkStroke == null) return;

            _internalAnalyzer.AddDataForStroke(inkStroke);
            _internalAnalyzer.SetStrokeDataKind(
                inkStroke.Id,
                global::Windows.UI.Input.Inking.Analysis.InkAnalysisStrokeKind.Drawing);

            _strokeIdMap[stroke] = inkStroke.Id;
            _reverseIdMap[inkStroke.Id] = stroke;
        }

        public async Task<InkShapeRecognitionResult> AnalyzeAsync(StrokeCollection strokes, bool isWarmup = false)
        {
            if (strokes == null || strokes.Count == 0)
            {
                LogHelper.WriteLogToFile("[几何语义] WinRT分析 失败原因=" + (isWarmup ? "WarmupEmptyInput" : "EmptyInput"), LogHelper.LogType.Info);
                return InkShapeRecognitionResult.Empty;
            }

            var queueTimer = Stopwatch.StartNew();
            await _analysisGate.WaitAsync().ConfigureAwait(true);
            queueTimer.Stop();
            try
            {
                if (_internalAnalyzer == null)
                {
                    LogHelper.WriteLogToFile("[几何语义] WinRT分析 失败原因=" + (isWarmup ? "WarmupApiUnavailable" : "ApiUnavailable"), LogHelper.LogType.Info);
                    return InkShapeRecognitionResult.Empty;
                }

                var conversionTimer = Stopwatch.StartNew();
                int addedStrokeCount;
                lock (_syncLock)
                {
                    _internalAnalyzer.ClearDataForAllStrokes();
                    _strokeIdMap.Clear();
                    _reverseIdMap.Clear();
                    foreach (Stroke stroke in strokes)
                        AddStrokeInternal(stroke);
                    addedStrokeCount = _strokeIdMap.Count;
                }
                conversionTimer.Stop();

                if (addedStrokeCount == 0)
                {
                    LogHelper.WriteLogToFile(
                        "[几何语义] WinRT分析 失败原因=" + (isWarmup ? "WarmupNoStrokeAdded" : "NoStrokeAdded") + "，输入笔画=" + strokes.Count +
                        "，等待耗时=" + queueTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                        "，转换耗时=" + conversionTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms",
                        LogHelper.LogType.Info);
                    return InkShapeRecognitionResult.Empty;
                }

                var analysisTimer = Stopwatch.StartNew();
                var analysisResult = await _internalAnalyzer.AnalyzeAsync().AsTask().ConfigureAwait(true);
                analysisTimer.Stop();

                if (analysisResult == null ||
                    analysisResult.Status != global::Windows.UI.Input.Inking.Analysis.InkAnalysisStatus.Updated)
                {
                    LogHelper.WriteLogToFile(
                        "[几何语义] WinRT分析 失败原因=" + (isWarmup ? "WarmupAnalysisNotUpdated" : "AnalysisNotUpdated") + "，状态=" +
                        (analysisResult == null ? "null" : analysisResult.Status.ToString()) +
                        "，输入笔画=" + strokes.Count +
                        "，等待耗时=" + queueTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                        "，转换耗时=" + conversionTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                        "，分析耗时=" + analysisTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms",
                        LogHelper.LogType.Info);
                    return InkShapeRecognitionResult.Empty;
                }

                var candidateTimer = Stopwatch.StartNew();
                var drawing = WinRtInkShapeRecognizer.FindPrimaryDrawing(_internalAnalyzer);
                candidateTimer.Stop();
                if (drawing == null)
                {
                    LogHelper.WriteLogToFile(
                        "[几何语义] WinRT分析 失败原因=" + (isWarmup ? "WarmupNoDrawing" : "NoDrawing") + "，输入笔画=" + strokes.Count +
                        "，等待耗时=" + queueTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                        "，转换耗时=" + conversionTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                        "，分析耗时=" + analysisTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                        "，候选提取耗时=" + candidateTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms",
                        LogHelper.LogType.Info);
                    return InkShapeRecognitionResult.Empty;
                }

                Dictionary<uint, Stroke> strokeMap;
                lock (_syncLock)
                    strokeMap = new Dictionary<uint, Stroke>(_reverseIdMap);

                var mappingTimer = Stopwatch.StartNew();
                var result = WinRtInkShapeRecognizer.CreateRecognitionResult(drawing, strokeMap);
                mappingTimer.Stop();
                LogHelper.WriteLogToFile(
                    "[几何语义] WinRT分析 结果=" + (isWarmup ? "Warmup" : "") +
                    (result.IsSuccess ? "Success" : "InvalidGeometryOrNoStrokeAssociation") +
                    "，输入笔画=" + strokes.Count +
                    "，新增笔画=" + addedStrokeCount +
                    "，候选笔画=" + result.StrokesToRemove.Count +
                    "，等待耗时=" + queueTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                    "，转换耗时=" + conversionTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                    "，分析耗时=" + analysisTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                    "，候选提取耗时=" + candidateTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms" +
                    "，结果映射耗时=" + mappingTimer.Elapsed.TotalMilliseconds.ToString("F1") + "ms",
                    LogHelper.LogType.Info);
                return result;
            }
            catch (Exception exception)
            {
                LogHelper.WriteLogToFile(
                    "[几何语义] WinRT分析 失败原因=Exception，异常=" +
                    exception.GetType().Name + ": " + exception.Message,
                    LogHelper.LogType.Warning);
                return InkShapeRecognitionResult.Empty;
            }
            finally
            {
                _analysisGate.Release();
            }
        }

        public Task<StrokeCollection> AnalyzeAndCorrectAsync(
            StrokeCollection strokes,
            string handwritingFontFamilyList)
        {
            return WinRtHandwritingRecognizer.ConvertRecognizedTextToHandwritingInkAsync(
                strokes,
                handwritingFontFamilyList);
        }

        public void Dispose()
        {
            _analysisGate.Wait();
            try
            {
                lock (_syncLock)
                {
                    _internalAnalyzer = null;
                    _strokeIdMap.Clear();
                    _reverseIdMap.Clear();
                }
            }
            finally
            {
                _analysisGate.Release();
                _analysisGate.Dispose();
            }
        }

    }

    /// <summary>基于 Windows.UI.Input.Inking.Analysis 的形状识别（适用于 64 位进程等场景）。</summary>
    internal static class WinRtInkShapeRecognizer
    {
        // Reuse one analyzer for the shape-hint path. ModernInkAnalyzer serializes
        // access and clears/rebuilds both stroke-ID maps for every independent context.
        private static readonly Lazy<ModernInkAnalyzer> SharedAnalyzer =
            new Lazy<ModernInkAnalyzer>(() => new ModernInkAnalyzer(), true);
        private static int _warmupStarted;

        public static bool IsApiAvailable =>
            OSVersion.GetOperatingSystem() >= OSVersionExtension.OperatingSystem.Windows10;

        public static void Warmup()
        {
            if (!IsApiAvailable)
                return;

            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null || Interlocked.Exchange(ref _warmupStarted, 1) != 0)
                    return;

                Action startWarmup = () => _ = WarmupCoreAsync();
                if (dispatcher.CheckAccess())
                    startWarmup();
                else
                    dispatcher.BeginInvoke(startWarmup);
            }
            catch (Exception exception)
            {
                LogHelper.WriteLogToFile(
                    "[几何语义] WinRT预热调度失败: " + exception.GetType().Name,
                    LogHelper.LogType.Warning);
            }
        }

        private static async Task WarmupCoreAsync()
        {
            var timer = Stopwatch.StartNew();
            try
            {
                // Use a private synthetic stroke so the first user stroke does not pay
                // the WinRT analyzer activation and first AnalyzeAsync initialization cost.
                await SharedAnalyzer.Value.AnalyzeAsync(CreateMinimalWarmupStrokeCollection(), isWarmup: true).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                LogHelper.WriteLogToFile(
                    "[几何语义] WinRT预热失败: " + exception.GetType().Name,
                    LogHelper.LogType.Warning);
            }
            finally
            {
                timer.Stop();
                LogHelper.WriteLogToFile(
                    "[几何语义] WinRT预热完成，耗时=" +
                    timer.Elapsed.TotalMilliseconds.ToString("F1") + "ms",
                    LogHelper.LogType.Info);
            }
        }

        /// <summary>由 <see cref="ModernInkProcessor"/> / <see cref="InkRecognitionManager"/> 在 UI 上 await（勿在收笔回调中同步阻塞）。</summary>
        internal static Task<InkShapeRecognitionResult> RecognizeShapeAsync(StrokeCollection strokes)
        {
            if (!IsApiAvailable || strokes == null || strokes.Count == 0)
                return Task.FromResult(InkShapeRecognitionResult.Empty);

            return SharedAnalyzer.Value.AnalyzeAsync(strokes);
        }

        internal static InkShapeRecognitionResult CreateRecognitionResult(
            global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing drawing,
            IReadOnlyDictionary<uint, Stroke> idToWpf)
        {
            if (drawing == null ||
                drawing.DrawingKind == global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Drawing)
                return InkShapeRecognitionResult.Empty;

            var name = MapDrawingKindToShapeName(drawing.DrawingKind);
            if (string.IsNullOrEmpty(name) || name == "Drawing")
                return InkShapeRecognitionResult.Empty;

            var winPts = CopyWinRtPoints(drawing);
            if (!HasValidGeometry(drawing, winPts))
                return InkShapeRecognitionResult.Empty;

            var hot = ToWpfPointCollection(winPts);
            var c = drawing.Center;
            var centroid = new SysPoint(c.X, c.Y);
            BoundsFromPoints(winPts, out double w, out double h);

            var toRemove = new StrokeCollection();
            var strokeIds = drawing.GetStrokeIds();
            if (strokeIds == null || idToWpf == null)
                return InkShapeRecognitionResult.Empty;

            foreach (var id in strokeIds)
            {
                if (idToWpf.TryGetValue(id, out var stroke))
                    toRemove.Add(stroke);
            }

            if (toRemove.Count == 0)
                return InkShapeRecognitionResult.Empty;

            return new InkShapeRecognitionResult(name, centroid, hot, w, h, toRemove);
        }

        private static bool HasValidGeometry(
            global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing drawing,
            IReadOnlyList<global::Windows.Foundation.Point> points)
        {
            if (points == null || points.Count == 0 || drawing == null)
                return false;

            var requiredPointCount = drawing.DrawingKind ==
                global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Circle ||
                drawing.DrawingKind == global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Ellipse
                ? 4
                : 3;

            BoundsFromPoints(points, out double width, out double height);
            return points.Count >= requiredPointCount && width > 0 && height > 0;
        }

        /// <summary>
        /// 极短合成笔画，供 <see cref="Warmup"/> 等场景走完整 WinRT 转换与分析管线（空集合在入口处会被直接返回）。
        /// </summary>
        internal static StrokeCollection CreateMinimalWarmupStrokeCollection()
        {
            var da = new DrawingAttributes { Color = Colors.Black, Width = 2, Height = 2 };
            var pts = new StylusPointCollection
            {
                new StylusPoint(8, 8),
                new StylusPoint(14, 10),
                new StylusPoint(20, 8),
            };
            var col = new StrokeCollection();
            col.Add(new Stroke(pts, da));
            return col;
        }

        /// <summary>供 WinRT 手写等模块复用：将 WPF <see cref="Stroke"/> 转为 WinRT <see cref="global::Windows.UI.Input.Inking.InkStroke"/>。
        /// 显式保留 InkAnalysis 手写笔触的推荐配置（FitToCurve=true、IgnorePressure=false），与官方 Convert-ink-to-text 示例一致，
        /// 不附加 PencilProperties（普通笔杆场景；铅笔纹理/软边/透明不应继承到手写识别输入）。</summary>
        internal static global::Windows.UI.Input.Inking.InkStroke CreateInkStrokeFromWpf(Stroke stroke)
        {
            if (stroke?.StylusPoints == null || stroke.StylusPoints.Count == 0)
                return null;

            var da = stroke.DrawingAttributes;
            if (da == null)
                return null;

            var wda = CreateRecognizerDrawingAttributes(da);
            if (wda == null)
                return null;

            var builder = new global::Windows.UI.Input.Inking.InkStrokeBuilder();
            builder.SetDefaultDrawingAttributes(wda);

            var points = new List<global::Windows.Foundation.Point>(stroke.StylusPoints.Count);
            foreach (StylusPoint sp in stroke.StylusPoints)
            {
                var pi = sp.ToPoint();
                points.Add(new global::Windows.Foundation.Point((float)pi.X, (float)pi.Y));
            }

            if (points.Count == 0)
                return null;

            return builder.CreateStroke(points);
        }

        /// <summary>
        /// 直接构造一份标准的 WinRT <see cref="global::Windows.UI.Input.Inking.InkDrawingAttributes"/> 而不调用
        /// <c>CreateForPencil</c>。返回的对象同时供形状与手写识别共用，必须保证：
        /// <list type="bullet">
        ///   <item><description><c>FitToCurve = true</c>：让 WinRT InkAnalysis 自己进行曲线平滑。</description></item>
        ///   <item><description><c>IgnorePressure = false</c>：明确不忽略压力，与官方示例一致。</description></item>
        ///   <item><description><c>PenTip = Circle</c>：保持与既有行为兼容，普通笔画不必切到矩形笔尖。</description></item>
        /// </list>
        /// </summary>
        internal static global::Windows.UI.Input.Inking.InkDrawingAttributes CreateRecognizerDrawingAttributes(DrawingAttributes wpfDa)
        {
            if (wpfDa == null)
                return null;

            return new global::Windows.UI.Input.Inking.InkDrawingAttributes
            {
                PenTip = global::Windows.UI.Input.Inking.PenTipShape.Circle,
                Color = global::Windows.UI.Color.FromArgb(wpfDa.Color.A, wpfDa.Color.R, wpfDa.Color.G, wpfDa.Color.B),
                Size = new global::Windows.Foundation.Size((float)wpfDa.Width, (float)wpfDa.Height),
                FitToCurve = true,
                IgnorePressure = false
            };
        }

        internal static global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing FindPrimaryDrawing(
            global::Windows.UI.Input.Inking.Analysis.InkAnalyzer analyzer)
        {
            if (analyzer?.AnalysisRoot == null)
                return null;

            // 收集所有非 Drawing 的图形候选（含面积、笔画数）。
            // 仅按最大包围盒面积选主图形会把"用很多笔画凑出的大包围盒"误判为形状，
            // 因此在面积 ≥ 最大面积 60% 的候选里，优先选笔画数最少（最紧凑、最像单笔形状）的那个。
            var candidates = new List<global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing>();
            var areaByCandidate = new Dictionary<global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing, double>();
            Collect(analyzer.AnalysisRoot);
            if (candidates.Count == 0)
                return null;

            double maxArea = -1;
            foreach (var c in candidates)
            {
                var area = areaByCandidate[c];
                if (area > maxArea) maxArea = area;
            }

            global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing best = null;
            int bestStrokeCount = int.MaxValue;
            double areaThreshold = maxArea * 0.6;
            foreach (var c in candidates)
            {
                if (areaByCandidate[c] < areaThreshold) continue;
                var ids = c.GetStrokeIds();
                int sc = ids?.Count ?? 0;
                if (sc == 0) sc = int.MaxValue; // 无笔画信息时不作为紧凑度优势
                if (sc < bestStrokeCount)
                {
                    bestStrokeCount = sc;
                    best = c;
                }
            }

            // 退化兜底：没有候选达到 60% 阈值（不应发生），回退最大面积
            if (best == null)
            {
                double bestArea = -1;
                foreach (var c in candidates)
                {
                    if (areaByCandidate[c] > bestArea)
                    {
                        bestArea = areaByCandidate[c];
                        best = c;
                    }
                }
            }

            return best;

            void Collect(global::Windows.UI.Input.Inking.Analysis.IInkAnalysisNode node)
            {
                if (node == null) return;

                if (node is global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing d &&
                    d.DrawingKind != global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Drawing)
                {
                    candidates.Add(d);
                    areaByCandidate[d] = EstimateDrawingArea(d);
                }

                // WinRT IInkAnalysisNode.Children 可能为 null，不可直接 foreach。
                var children = node.Children;
                if (children == null) return;

                foreach (var child in children)
                    Collect(child);
            }
        }

        private static double EstimateDrawingArea(global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing drawing)
        {
            var pts = CopyWinRtPoints(drawing);
            BoundsFromPoints(pts, out double w, out double h);
            return w * h;
        }

        internal static global::Windows.Foundation.Point[] CopyWinRtPoints(
            global::Windows.UI.Input.Inking.Analysis.InkAnalysisInkDrawing drawing)
        {
            var src = drawing?.Points;
            if (src == null)
                return Array.Empty<global::Windows.Foundation.Point>();

            var n = src.Count;
            if (n == 0)
                return Array.Empty<global::Windows.Foundation.Point>();

            var arr = new global::Windows.Foundation.Point[n];
            for (var i = 0; i < n; i++)
                arr[i] = src[i];
            return arr;
        }

        internal static void BoundsFromPoints(
            System.Collections.Generic.IReadOnlyList<global::Windows.Foundation.Point> points,
            out double w,
            out double h)
        {
            if (points == null || points.Count == 0)
            {
                w = h = 0;
                return;
            }

            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            for (int i = 0; i < points.Count; i++)
            {
                var pt = points[i];
                minX = Math.Min(minX, pt.X);
                maxX = Math.Max(maxX, pt.X);
                minY = Math.Min(minY, pt.Y);
                maxY = Math.Max(maxY, pt.Y);
            }

            w = Math.Max(0, maxX - minX);
            h = Math.Max(0, maxY - minY);
        }

        internal static PointCollection ToWpfPointCollection(
            System.Collections.Generic.IReadOnlyList<global::Windows.Foundation.Point> points)
        {
            var hot = new PointCollection();
            if (points == null) return hot;
            for (int i = 0; i < points.Count; i++)
            {
                var pt = points[i];
                hot.Add(new SysPoint(pt.X, pt.Y));
            }

            return hot;
        }

        internal static string MapDrawingKindToShapeName(
            global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind kind)
        {
            switch (kind)
            {
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Circle:
                    return "Circle";
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Ellipse:
                    return "Ellipse";
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Triangle:
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.IsoscelesTriangle:
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.EquilateralTriangle:
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.RightTriangle:
                    return "Triangle";
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Rectangle:
                    return "Rectangle";
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Square:
                    return "Square";
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Diamond:
                    return "Diamond";
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Trapezoid:
                    return "Trapezoid";
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Parallelogram:
                    return "Parallelogram";
                case global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Quadrilateral:
                    return "Quadrilateral";
                default:
                    return kind == global::Windows.UI.Input.Inking.Analysis.InkAnalysisDrawingKind.Drawing
                        ? "Drawing"
                        : kind.ToString();
            }
        }
    }
}
