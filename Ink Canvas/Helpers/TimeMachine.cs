using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using Ink_Canvas.UInk;
using System.Windows.Input;
using System.Windows.Media;

// Added for UIElement

namespace Ink_Canvas.Helpers
{
    public partial class TimeMachine
    {
        public const int MaxUndoSteps = 100;
        public const int CompactionSlack = 20;

        private readonly List<TimeMachineHistory> _currentStrokeHistory = new List<TimeMachineHistory>();

        private int _currentIndex = -1;
        private int _baselineCount;

        public int HistoryCount => _currentStrokeHistory.Count;
        public int BaselineCount => _baselineCount;

        public delegate void OnUndoStateChange(bool status);

        public event OnUndoStateChange OnUndoStateChanged;

        public delegate void OnRedoStateChange(bool status);

        public event OnRedoStateChange OnRedoStateChanged;

        private void TrimRedoBranch()
        {
            if (_currentIndex + 1 >= _currentStrokeHistory.Count) return;
            int removeStart = _currentIndex + 1;
            int removeCount = _currentStrokeHistory.Count - removeStart;
            var discarded = _currentStrokeHistory.GetRange(removeStart, removeCount);
            _currentStrokeHistory.RemoveRange(removeStart, removeCount);
            ShutdownDiscardedMediaControls(discarded, _currentStrokeHistory);
        }

        private void AppendHistoryAndCompact(TimeMachineHistory entry)
        {
            TrimRedoBranch();
            _currentStrokeHistory.Add(entry);
            _currentIndex = _currentStrokeHistory.Count - 1;
            MaybeCompactHistory();
            NotifyUndoRedoState();
        }

        public void CommitStrokeUserInputHistory(StrokeCollection stroke)
        {
            AppendHistoryAndCompact(new TimeMachineHistory(stroke, TimeMachineHistoryType.UserInput, false));
        }

        public bool TryReplaceLastUserInputHistory(StrokeCollection stroke)
        {
            if (stroke == null || _currentIndex < _baselineCount || _currentIndex >= _currentStrokeHistory.Count)
            {
                return false;
            }

            var item = _currentStrokeHistory[_currentIndex];
            if (item is UInkGroupHistory || item.IsCompactedBaseline || item.CommitType != TimeMachineHistoryType.UserInput || item.StrokeHasBeenCleared)
            {
                return false;
            }

            item.CurrentStroke = stroke;
            NotifyUndoRedoState();
            return true;
        }

        public void CommitStrokeShapeHistory(StrokeCollection strokeToBeReplaced, StrokeCollection generatedStroke)
        {
            AppendHistoryAndCompact(new TimeMachineHistory(generatedStroke,
                TimeMachineHistoryType.ShapeRecognition,
                false,
                strokeToBeReplaced));
        }

        public void CommitStrokeManipulationHistory(Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>> stylusPointDictionary)
        {
            CommitStrokeManipulationHistory(stylusPointDictionary, null, null);
        }

        public void CommitStrokeManipulationHistory(
            Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>> stylusPointDictionary,
            Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> drawingAttributes,
            Dictionary<UIElement, Tuple<Transform, Transform>> elementTransforms)
        {
            CommitStrokeManipulationHistory(stylusPointDictionary, drawingAttributes, elementTransforms, null);
        }

        internal void CommitStrokeManipulationHistory(
            Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>> stylusPointDictionary,
            Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> drawingAttributes,
            Dictionary<UIElement, Tuple<Transform, Transform>> elementTransforms,
            Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>> glyphGeometries)
        {
            AppendHistoryAndCompact(
                new TimeMachineHistory(stylusPointDictionary,
                    TimeMachineHistoryType.Manipulation)
                {
                    DrawingAttributes = drawingAttributes,
                    ElementTransforms = elementTransforms,
                    GlyphGeometries = glyphGeometries
                });
        }

        /// <summary>
        /// 全画布仿射变换（双指缩放/旋转、漫游）的紧凑历史入口。
        /// 只保留链首的变换后点集与矩阵，后续连续手势由矩阵在内存中递推，避免每个手势都克隆整页数万点。
        /// </summary>
        internal bool CanChainAffineManipulation(IReadOnlyList<Stroke> strokes)
        {
            if (strokes == null || strokes.Count == 0 || _currentIndex < 0 || _currentIndex >= _currentStrokeHistory.Count)
                return false;
            var previous = _currentStrokeHistory[_currentIndex];
            if (previous.CommitType != TimeMachineHistoryType.Manipulation
                || !previous.HasAffineTransform || previous.AffineStrokes == null
                || previous.AffineStrokes.Count != strokes.Count)
                return false;
            for (int i = 0; i < strokes.Count; i++)
                if (!ReferenceEquals(previous.AffineStrokes[i], strokes[i])) return false;
            return true;
        }

        internal void CommitAffineManipulationHistory(
            IReadOnlyList<Stroke> strokes,
            Matrix matrix,
            Dictionary<Stroke, StylusPointCollection> afterPoints,
            Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> drawingAttributes,
            Dictionary<UIElement, Tuple<Transform, Transform>> elementTransforms,
            Dictionary<FilledGlyphStroke, Geometry> beforeGeometries = null,
            Dictionary<FilledGlyphStroke, Geometry> afterGeometries = null)
        {
            if (strokes == null || strokes.Count == 0 || !matrix.HasInverse) return;
            var inverse = matrix;
            inverse.Invert();
            var entry = new TimeMachineHistory((Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>)null,
                TimeMachineHistoryType.Manipulation)
            {
                DrawingAttributes = drawingAttributes,
                ElementTransforms = elementTransforms,
                HasAffineTransform = true,
                AffineMatrix = matrix,
                AffineMatrixInverse = inverse,
                AffineStrokes = new List<Stroke>(strokes),
                AffineAfterPoints = afterPoints,
                AffineBeforeGeometries = beforeGeometries,
                AffineAfterGeometries = afterGeometries
            };
            AppendHistoryAndCompact(entry);
        }

        public void CommitStrokeDrawingAttributesHistory(Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> drawingAttributes)
        {
            AppendHistoryAndCompact(
                new TimeMachineHistory(drawingAttributes,
                    TimeMachineHistoryType.DrawingAttributes));
        }

        public void CommitStrokeEraseHistory(StrokeCollection stroke, StrokeCollection sourceStroke = null)
        {
            AppendHistoryAndCompact(new TimeMachineHistory(stroke, TimeMachineHistoryType.Clear, true, sourceStroke));
        }

        public void ClearStrokeHistory()
        {
            LogHelper.WriteLogToFile($"[Ink] 撤销历史已清空 (原有 {_currentStrokeHistory.Count} 条)", LogHelper.LogType.Info);
            _currentStrokeHistory.Clear();
            _currentIndex = -1;
            _baselineCount = 0;
            NotifyUndoRedoState();
        }

        public TimeMachineHistory Undo()
        {
            if (_currentIndex < _baselineCount || _currentIndex >= _currentStrokeHistory.Count)
            {
                return null;
            }

            var item = _currentStrokeHistory[_currentIndex];
            var items = new List<TimeMachineHistory>();
            do
            {
                var entry = _currentStrokeHistory[_currentIndex--];
                entry.StrokeHasBeenCleared = !entry.StrokeHasBeenCleared;
                items.Add(entry);
            } while (item.UndoGroupId != Guid.Empty && _currentIndex >= _baselineCount &&
                     _currentStrokeHistory[_currentIndex].UndoGroupId == item.UndoGroupId);
            OnUndoStateChanged?.Invoke(CanUndo);
            OnRedoStateChanged?.Invoke(CanRedo);
            return GroupUndoResult(items);
        }

        public TimeMachineHistory Redo()
        {
            if (_currentStrokeHistory.Count == 0 || _currentIndex >= _currentStrokeHistory.Count - 1)
            {
                return null;
            }

            var item = _currentStrokeHistory[_currentIndex + 1];
            var items = new List<TimeMachineHistory>();
            do
            {
                var entry = _currentStrokeHistory[++_currentIndex];
                entry.StrokeHasBeenCleared = !entry.StrokeHasBeenCleared;
                items.Add(entry);
            } while (item.UndoGroupId != Guid.Empty && _currentIndex + 1 < _currentStrokeHistory.Count &&
                     _currentStrokeHistory[_currentIndex + 1].UndoGroupId == item.UndoGroupId);
            NotifyUndoRedoState();
            return GroupUndoResult(items);
        }

        private static TimeMachineHistory GroupUndoResult(List<TimeMachineHistory> items) => items.Count == 1
            ? items[0]
            : new TimeMachineHistory(new StrokeCollection(), TimeMachineHistoryType.UserInput, false)
                { GroupedHistories = items.ToArray() };

        // 存储仍是原有的扁平历史，切页、保存和预览无需理解新的历史类型。
        internal void CommitHistoryGroup(List<TimeMachineHistory> items)
        {
            if (items.Count == 0) return;
            TrimRedoBranch();
            var groupId = items.Count > 1 ? Guid.NewGuid() : Guid.Empty;
            foreach (var item in items) item.UndoGroupId = groupId;
            _currentStrokeHistory.AddRange(items);
            _currentIndex = _currentStrokeHistory.Count - 1;
            MaybeCompactHistory();
            NotifyUndoRedoState();
        }

        // 保存只读游标前的条目；保留 redo 分支，引用仅由 UI 线程短暂读取。
        public TimeMachineHistory[] GetAppliedHistorySnapshot()
        {
            var applied = new TimeMachineHistory[_currentIndex + 1];
            _currentStrokeHistory.CopyTo(0, applied, 0, applied.Length);
            return applied;
        }

        public TimeMachineHistory[] ExportTimeMachineHistory()
        {
            TrimRedoBranch();
            return _currentStrokeHistory.ToArray();
        }

        public bool ImportTimeMachineHistory(TimeMachineHistory[] sourceHistory)
        {
            LogHelper.WriteLogToFile($"[Ink] 撤销历史已导入: {sourceHistory?.Length ?? 0} 条", LogHelper.LogType.Info);
            _currentStrokeHistory.Clear();
            if (sourceHistory != null && sourceHistory.Length > 0)
                _currentStrokeHistory.AddRange(sourceHistory);
            _currentIndex = _currentStrokeHistory.Count - 1;
            _baselineCount = ComputeBaselineCount();
            NotifyUndoRedoState();
            return true;
        }

        private int ComputeBaselineCount()
        {
            for (int i = _currentStrokeHistory.Count - 1; i >= 0; i--)
            {
                if (_currentStrokeHistory[i].IsCompactedBaseline)
                    return i + 1;
            }
            return 0;
        }
        private void NotifyUndoRedoState()
        {
            OnUndoStateChanged?.Invoke(CanUndo);
            OnRedoStateChanged?.Invoke(CanRedo);
        }

        /// <summary>当前历史是否允许撤销。</summary>
        public bool CanUndo => _currentIndex >= _baselineCount;

        /// <summary>当前历史是否允许重做。</summary>
        public bool CanRedo => _currentStrokeHistory.Count > 0 && _currentStrokeHistory.Count - _currentIndex - 1 > 0;

        /// <summary>
        /// 对当前页历史中所有不在画布上的 Stroke 应用变换矩阵。
        /// 用于视频展台模式：旋转/移动/缩放摄像头预览时，画布上的笔画已被
        /// inkCanvas.Strokes.Transform 变换，但历史中已移出画布的 Stroke
        /// （如形状识别的 ReplacedStroke、已撤销的 CurrentStroke）不会被变换。
        /// 撤销/重做时这些 Stroke 加回画布会出现在旧位置，因此需要同步变换。
        /// 注意：同一个 Stroke 可能出现在多个历史条目中（如条目1的 CurrentStroke
        /// 和条目2的 ReplacedStroke 是同一引用），用 HashSet 去重避免双重变换。
        /// </summary>
        public void TransformStrokesInHistory(Matrix matrix, StrokeCollection canvasStrokes)
        {
            var transformed = new HashSet<Stroke>();
            foreach (var item in _currentStrokeHistory)
            {
                TransformStrokeCollectionIfNotOnCanvas(item.ReplacedStroke, matrix, canvasStrokes, transformed);
                TransformStrokeCollectionIfNotOnCanvas(item.CurrentStroke, matrix, canvasStrokes, transformed);
            }
        }

        private static void TransformStrokeCollectionIfNotOnCanvas(StrokeCollection strokes, Matrix matrix, StrokeCollection canvasStrokes, HashSet<Stroke> transformed)
        {
            if (strokes == null) return;
            foreach (Stroke stroke in strokes)
            {
                if (!canvasStrokes.Contains(stroke) && transformed.Add(stroke))
                {
                    stroke.Transform(matrix, false);
                }
            }
        }
    }

    public class TimeMachineHistory
    {
        internal Guid UndoGroupId;
        internal bool IsCompactedBaseline;
        internal TimeMachineHistory[] GroupedHistories;
        public TimeMachineHistoryType CommitType;
        public bool StrokeHasBeenCleared;
        public StrokeCollection CurrentStroke;
        public StrokeCollection ReplacedStroke;
        public UIElement EditedElement;
        public string PreviousElementState;
        public string CurrentElementState;
        //这里说一下 Tuple的 Value1 是初始值 ; Value 2 是改变值
        public Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>> StylusPointDictionary;
        public Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> DrawingAttributes;
        public Dictionary<UIElement, Tuple<Transform, Transform>> ElementTransforms;
        internal Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>> GlyphGeometries;
        internal bool HasAffineTransform;
        internal Matrix AffineMatrix;
        internal Matrix AffineMatrixInverse;
        internal List<Stroke> AffineStrokes;
        // 链首保存变换后点集；撤销时用逆矩阵还原，连续仿射手势为 null 并由矩阵递推。
        internal Dictionary<Stroke, StylusPointCollection> AffineAfterPoints;
        // FilledGlyphStroke 的冻结几何快照（仅存引用，零拷贝），确保裁剪荧光笔与字形在撤销/重做时完全同步。
        internal Dictionary<FilledGlyphStroke, Geometry> AffineBeforeGeometries;
        internal Dictionary<FilledGlyphStroke, Geometry> AffineAfterGeometries;
        public UIElement InsertedElement; // 新增
        public string PluginId;
        public string PluginStateBefore;
        public string PluginStateAfter;
        public TimeMachineHistory(StrokeCollection currentStroke, TimeMachineHistoryType commitType, bool strokeHasBeenCleared)
        {
            CommitType = commitType;
            CurrentStroke = currentStroke;
            StrokeHasBeenCleared = strokeHasBeenCleared;
            ReplacedStroke = null;
        }
        public TimeMachineHistory(Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>> stylusPointDictionary, TimeMachineHistoryType commitType)
        {
            CommitType = commitType;
            StylusPointDictionary = stylusPointDictionary;
        }
        public TimeMachineHistory(Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> drawingAttributes, TimeMachineHistoryType commitType)
        {
            CommitType = commitType;
            DrawingAttributes = drawingAttributes;
        }
        public TimeMachineHistory(UIElement element, string previousState, string currentState)
        {
            CommitType = TimeMachineHistoryType.ElementEdit;
            EditedElement = element;
            PreviousElementState = previousState;
            CurrentElementState = currentState;
            StrokeHasBeenCleared = false;
        }

        public TimeMachineHistory(StrokeCollection currentStroke, TimeMachineHistoryType commitType, bool strokeHasBeenCleared, StrokeCollection replacedStroke)
        {
            CommitType = commitType;
            CurrentStroke = currentStroke;
            StrokeHasBeenCleared = strokeHasBeenCleared;
            ReplacedStroke = replacedStroke;
        }
        public TimeMachineHistory(UIElement element, TimeMachineHistoryType commitType) // 新增
        {
            CommitType = commitType;
            InsertedElement = element;
        }
        public TimeMachineHistory(string pluginId, string beforeState, string afterState)
        {
            CommitType = TimeMachineHistoryType.PluginStateChange;
            PluginId = pluginId;
            PluginStateBefore = beforeState;
            PluginStateAfter = afterState;
        }
        public TimeMachineHistory(
            string pluginId,
            string beforeState,
            string afterState,
            StrokeCollection consumedStrokes)
        {
            CommitType = TimeMachineHistoryType.PluginInkConversion;
            PluginId = pluginId;
            PluginStateBefore = beforeState;
            PluginStateAfter = afterState;
            CurrentStroke = consumedStrokes;
            StrokeHasBeenCleared = true;
        }
    }

    // 保留 UserInput 分类，既有翻页快照会据此识别已经入栈的笔迹。
    public sealed class UInkGroupHistory : TimeMachineHistory
    {
        // 与本组 Media 的流序一一对应；资源缺失或尚未安装时槽位为空。
        public readonly UIElement[] Elements;

        public UInkGroupHistory(StrokeCollection strokes, int mediaCount)
            : base(strokes, TimeMachineHistoryType.UserInput, false)
        {
            Elements = mediaCount == 0 ? Array.Empty<UIElement>() : new UIElement[mediaCount];
        }

        internal void ApplyTo(InkCanvas canvas, bool includeElements) =>
            new UInkCanvasReplay(canvas, includeElements).Apply(this);
    }

    public enum TimeMachineHistoryType
    {
        ElementEdit,
        UserInput,
        ShapeRecognition,
        Clear,
        Manipulation,
        DrawingAttributes,
        ElementInsert, // 新增
        PluginStateChange,
        PluginInkConversion
    }

    public partial class TimeMachine // 新增partial，便于扩展
    {
        public void CommitElementInsertHistory(UIElement element)
        {
            AppendHistoryAndCompact(new TimeMachineHistory(element, TimeMachineHistoryType.ElementInsert));
        }

        public void CommitElementRemoveHistory(UIElement element)
        {
            var history = new TimeMachineHistory(element, TimeMachineHistoryType.ElementInsert);
            history.StrokeHasBeenCleared = true; // 标记为已清除
            AppendHistoryAndCompact(history);
        }

        public void CommitPluginStateHistory(string pluginId, string beforeState, string afterState)
        {
            if (string.IsNullOrWhiteSpace(pluginId))
                throw new ArgumentException("Plugin ID is required.", nameof(pluginId));
            if (beforeState == null) throw new ArgumentNullException(nameof(beforeState));
            if (afterState == null) throw new ArgumentNullException(nameof(afterState));

            AppendHistoryAndCompact(new TimeMachineHistory(pluginId, beforeState, afterState));
        }

        /// <summary>
        /// 把历史中保存的墨迹按 matrix 同步变换（撤销/重做时能回到正确几何），
        /// 跳过仍在画布上的笔迹（它们由 inkCanvas.Strokes.Transform 直接处理）。
        /// </summary>
        public void CommitElementEditHistory(UIElement element, string previousState, string currentState)
        {
            if (element == null || string.IsNullOrWhiteSpace(previousState) || string.IsNullOrWhiteSpace(currentState)
                || string.Equals(previousState, currentState, StringComparison.Ordinal))
                return;
            AppendHistoryAndCompact(new TimeMachineHistory(element, previousState, currentState));
        }

        public void CommitPluginInkConversionHistory(
            string pluginId,
            string beforeState,
            string afterState,
            StrokeCollection consumedStrokes)
        {
            if (string.IsNullOrWhiteSpace(pluginId))
                throw new ArgumentException("Plugin ID is required.", nameof(pluginId));
            if (beforeState == null) throw new ArgumentNullException(nameof(beforeState));
            if (afterState == null) throw new ArgumentNullException(nameof(afterState));
            if (consumedStrokes == null) throw new ArgumentNullException(nameof(consumedStrokes));
            if (consumedStrokes.Count == 0)
                throw new ArgumentException("At least one consumed stroke is required.", nameof(consumedStrokes));

            AppendHistoryAndCompact(new TimeMachineHistory(
                pluginId,
                beforeState,
                afterState,
                consumedStrokes));
        }

        private static bool IsBarrierEntry(TimeMachineHistory entry) =>
            entry.CommitType == TimeMachineHistoryType.ElementEdit
            || entry.CommitType == TimeMachineHistoryType.PluginStateChange
            || entry.CommitType == TimeMachineHistoryType.PluginInkConversion;

        private void MaybeCompactHistory()
        {
            int appliedCount = _currentIndex + 1;
            int undoableCount = appliedCount - _baselineCount;
            if (undoableCount <= MaxUndoSteps + CompactionSlack)
                return;

            // 严禁跨过或移位任何 UInkGroupHistory（UInk 媒体恢复按索引引用该条目）
            int lastUInkGroupIndex = -1;
            for (int i = 0; i < appliedCount; i++)
            {
                if (_currentStrokeHistory[i] is UInkGroupHistory)
                    lastUInkGroupIndex = i;
            }

            // 严禁跨过或移位任何 UInkGroupHistory（UInk 媒体恢复按索引引用该条目）；
            // 从 lastUInkGroupIndex + 1 起折叠，使既有基线条目也能与新淘汰区间合并，避免基线随多次压缩线性增长。
            int startIndex = lastUInkGroupIndex + 1;
            int targetEvictEnd = appliedCount - MaxUndoSteps;
            if (targetEvictEnd <= Math.Max(_baselineCount, startIndex))
                return;

            // 保持 UndoGroupId 事务组完整，不从组中间截断
            int evictEnd = targetEvictEnd;
            while (evictEnd > startIndex &&
                   evictEnd < _currentStrokeHistory.Count &&
                   _currentStrokeHistory[evictEnd - 1].UndoGroupId != Guid.Empty &&
                   _currentStrokeHistory[evictEnd].UndoGroupId == _currentStrokeHistory[evictEnd - 1].UndoGroupId)
            {
                evictEnd--;
            }

            if (evictEnd <= startIndex)
                return;

            var discarded = _currentStrokeHistory.GetRange(startIndex, evictEnd - startIndex);

            // 若 startIndex 之后没有既有基线，则先用 [0..startIndex-1] 初始化可见成员集合（仅用于跨 barrier 生成精确差量）
            var aliveStrokes = new HashSet<Stroke>(ReferenceEqualityComparer.Instance);
            var aliveElements = new HashSet<UIElement>(ReferenceEqualityComparer.Instance);
            if (startIndex > 0)
            {
                var prior = new TimeMachineHistory[startIndex];
                _currentStrokeHistory.CopyTo(0, prior, 0, startIndex);
                var priorSnap = new UInkHistorySnapshot(prior);
                foreach (var s in priorSnap.Visible<Stroke>()) aliveStrokes.Add(s);
                foreach (var el in priorSnap.Visible<UIElement>()) aliveElements.Add(el);
            }

            var newBaselineEntries = new List<TimeMachineHistory>();
            int segStart = startIndex;

            void FlushSegment(int segEndExclusive)
            {
                if (segEndExclusive <= segStart) return;
                int segLen = segEndExclusive - segStart;
                var replayInput = new List<TimeMachineHistory>(segLen + aliveStrokes.Count + aliveElements.Count);
                if (aliveStrokes.Count > 0)
                {
                    var seedStrokes = new StrokeCollection();
                    foreach (var s in aliveStrokes) seedStrokes.Add(s);
                    replayInput.Add(new TimeMachineHistory(seedStrokes, TimeMachineHistoryType.UserInput, false));
                }
                foreach (var el in aliveElements)
                    replayInput.Add(new TimeMachineHistory(el, TimeMachineHistoryType.ElementInsert));
                for (int k = segStart; k < segEndExclusive; k++)
                    replayInput.Add(_currentStrokeHistory[k]);

                var snap = new UInkHistorySnapshot(replayInput.ToArray());
                var afterStrokes = new HashSet<Stroke>(ReferenceEqualityComparer.Instance);
                var addedStrokes = new StrokeCollection();
                foreach (var s in snap.Visible<Stroke>())
                {
                    afterStrokes.Add(s);
                    if (!aliveStrokes.Contains(s))
                        addedStrokes.Add(s);
                }

                var removedStrokes = new StrokeCollection();
                foreach (var s in aliveStrokes)
                {
                    if (!afterStrokes.Contains(s))
                        removedStrokes.Add(s);
                }

                if (addedStrokes.Count > 0)
                {
                    newBaselineEntries.Add(new TimeMachineHistory(addedStrokes, TimeMachineHistoryType.UserInput, false)
                    {
                        IsCompactedBaseline = true
                    });
                }
                if (removedStrokes.Count > 0)
                {
                    newBaselineEntries.Add(new TimeMachineHistory(removedStrokes, TimeMachineHistoryType.Clear, true)
                    {
                        IsCompactedBaseline = true
                    });
                }

                // 保留仍存活笔画在被压缩区间内的最终点集、绘制属性与实心几何
                Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>> pointUpdates = null;
                Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> attrUpdates = null;
                Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>> glyphUpdates = null;
                foreach (var s in afterStrokes)
                {
                    if (snap.TryGetPoints(s, out var pts))
                    {
                        pointUpdates ??= new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>();
                        pointUpdates[s] = Tuple.Create(pts, pts);
                    }
                    if (snap.TryGetAttributes(s, out var da))
                    {
                        attrUpdates ??= new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>();
                        var finalDa = da.NeedsClone ? da.Value.Clone() : da.Value;
                        attrUpdates[s] = Tuple.Create(finalDa, finalDa);
                    }
                    if (s is FilledGlyphStroke glyph && snap.TryGetGeometry(glyph, out var geom) && geom != null)
                    {
                        glyphUpdates ??= new Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>>();
                        glyphUpdates[glyph] = Tuple.Create(geom, geom);
                    }
                }

                var afterElements = new HashSet<UIElement>(ReferenceEqualityComparer.Instance);
                var addedElements = new List<UIElement>();
                foreach (var el in snap.Visible<UIElement>())
                {
                    afterElements.Add(el);
                    if (!aliveElements.Contains(el))
                        addedElements.Add(el);
                }
                var removedElements = new List<UIElement>();
                foreach (var el in aliveElements)
                {
                    if (!afterElements.Contains(el))
                        removedElements.Add(el);
                }

                foreach (var el in addedElements)
                {
                    newBaselineEntries.Add(new TimeMachineHistory(el, TimeMachineHistoryType.ElementInsert)
                    {
                        IsCompactedBaseline = true
                    });
                }
                foreach (var el in removedElements)
                {
                    newBaselineEntries.Add(new TimeMachineHistory(el, TimeMachineHistoryType.ElementInsert)
                    {
                        StrokeHasBeenCleared = true,
                        IsCompactedBaseline = true
                    });
                }

                Dictionary<UIElement, Tuple<Transform, Transform>> transformUpdates = null;
                if (snap.ElementTransforms.Count > 0)
                {
                    foreach (var pair in snap.ElementTransforms)
                    {
                        if (!afterElements.Contains(pair.Key)) continue;
                        transformUpdates ??= new Dictionary<UIElement, Tuple<Transform, Transform>>();
                        transformUpdates[pair.Key] = Tuple.Create(pair.Value, pair.Value);
                    }
                }

                if (pointUpdates != null || attrUpdates != null || transformUpdates != null || glyphUpdates != null)
                {
                    newBaselineEntries.Add(new TimeMachineHistory(pointUpdates, TimeMachineHistoryType.Manipulation)
                    {
                        DrawingAttributes = attrUpdates,
                        ElementTransforms = transformUpdates,
                        GlyphGeometries = glyphUpdates,
                        IsCompactedBaseline = true
                    });
                }

                aliveStrokes = afterStrokes;
                aliveElements = afterElements;
            }

            for (int i = startIndex; i < evictEnd; i++)
            {
                var entry = _currentStrokeHistory[i];
                if (!IsBarrierEntry(entry)) continue;

                FlushSegment(i);
                entry.IsCompactedBaseline = true;
                entry.UndoGroupId = Guid.Empty;
                newBaselineEntries.Add(entry);

                if (entry.CommitType == TimeMachineHistoryType.PluginInkConversion && entry.CurrentStroke != null)
                {
                    foreach (Stroke s in entry.CurrentStroke)
                    {
                        if (entry.StrokeHasBeenCleared) aliveStrokes.Remove(s);
                        else aliveStrokes.Add(s);
                    }
                }
                segStart = i + 1;
            }
            FlushSegment(evictEnd);

            int removedCount = evictEnd - startIndex;
            _currentStrokeHistory.RemoveRange(startIndex, removedCount);
            _currentStrokeHistory.InsertRange(startIndex, newBaselineEntries);

            int delta = newBaselineEntries.Count - removedCount;
            _currentIndex += delta;
            _baselineCount = ComputeBaselineCount();

            ShutdownDiscardedMediaControls(discarded, _currentStrokeHistory);
        }

        private static void ShutdownDiscardedMediaControls(
            IEnumerable<TimeMachineHistory> discarded,
            IEnumerable<TimeMachineHistory> remaining)
        {
            HashSet<UIElement> retainedElements = null;
            foreach (var entry in remaining)
                CollectReferencedElements(entry, ref retainedElements);

            HashSet<UIElement> candidateElements = null;
            foreach (var entry in discarded)
                CollectReferencedElements(entry, ref candidateElements);

            if (candidateElements == null) return;
            foreach (var element in candidateElements)
            {
                if (retainedElements != null && retainedElements.Contains(element)) continue;
                if (element is Ink_Canvas.Controls.CanvasMediaControl mediaControl)
                {
                    try { mediaControl.Shutdown(); }
                    catch (Exception ex) { LogHelper.WriteLogToFile($"[TimeMachine] 释放废弃媒体控件失败: {ex.Message}", LogHelper.LogType.Warning); }
                }
            }
        }

        private static void CollectReferencedElements(TimeMachineHistory entry, ref HashSet<UIElement> set)
        {
            if (entry == null) return;
            if (entry.InsertedElement != null)
                (set ??= new HashSet<UIElement>(ReferenceEqualityComparer.Instance)).Add(entry.InsertedElement);
            if (entry.EditedElement != null)
                (set ??= new HashSet<UIElement>(ReferenceEqualityComparer.Instance)).Add(entry.EditedElement);
            if (entry.ElementTransforms != null)
            {
                foreach (var key in entry.ElementTransforms.Keys)
                    if (key != null) (set ??= new HashSet<UIElement>(ReferenceEqualityComparer.Instance)).Add(key);
            }
            if (entry is UInkGroupHistory group && group.Elements != null)
            {
                foreach (var el in group.Elements)
                    if (el != null) (set ??= new HashSet<UIElement>(ReferenceEqualityComparer.Instance)).Add(el);
            }
            if (entry.GroupedHistories != null)
            {
                foreach (var child in entry.GroupedHistories)
                    CollectReferencedElements(child, ref set);
            }
        }
    }
}
