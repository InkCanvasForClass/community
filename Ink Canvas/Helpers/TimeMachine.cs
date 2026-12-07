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
        private readonly List<TimeMachineHistory> _currentStrokeHistory = new List<TimeMachineHistory>();

        private int _currentIndex = -1;

        public delegate void OnUndoStateChange(bool status);

        public event OnUndoStateChange OnUndoStateChanged;

        public delegate void OnRedoStateChange(bool status);

        public event OnRedoStateChange OnRedoStateChanged;

        public void CommitStrokeUserInputHistory(StrokeCollection stroke)
        {
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }
            _currentStrokeHistory.Add(new TimeMachineHistory(stroke, TimeMachineHistoryType.UserInput, false));
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
        }

        public bool TryReplaceLastUserInputHistory(StrokeCollection stroke)
        {
            if (stroke == null || _currentIndex < 0 || _currentIndex >= _currentStrokeHistory.Count)
            {
                return false;
            }

            var item = _currentStrokeHistory[_currentIndex];
            if (item is UInkGroupHistory || item.CommitType != TimeMachineHistoryType.UserInput || item.StrokeHasBeenCleared)
            {
                return false;
            }

            item.CurrentStroke = stroke;
            NotifyUndoRedoState();
            return true;
        }

        internal bool TryReplaceUserInputStroke(Stroke source, Stroke replacement)
        {
            if (source == null || replacement == null) return false;
            // Async smoothing may finish after later strokes. Match the applied
            // source entry instead of overwriting the newest user-input entry.
            for (int i = _currentIndex; i >= 0; i--)
            {
                var item = _currentStrokeHistory[i];
                if (item.CommitType != TimeMachineHistoryType.UserInput || item.StrokeHasBeenCleared
                    || item.CurrentStroke == null || !item.CurrentStroke.Contains(source)) continue;
                var strokes = new StrokeCollection(item.CurrentStroke);
                strokes.Replace(source, new StrokeCollection { replacement });
                item.CurrentStroke = strokes;
                return true;
            }
            return false;
        }

        public void CommitStrokeShapeHistory(StrokeCollection strokeToBeReplaced, StrokeCollection generatedStroke)
        {
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }
            _currentStrokeHistory.Add(new TimeMachineHistory(generatedStroke,
                TimeMachineHistoryType.ShapeRecognition,
                false,
                strokeToBeReplaced));
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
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
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }
            _currentStrokeHistory.Add(
                new TimeMachineHistory(stylusPointDictionary,
                    TimeMachineHistoryType.Manipulation)
                {
                    DrawingAttributes = drawingAttributes,
                    ElementTransforms = elementTransforms
                });
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
        }
        public void CommitStrokeDrawingAttributesHistory(Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>> drawingAttributes)
        {
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }
            _currentStrokeHistory.Add(
                new TimeMachineHistory(drawingAttributes,
                    TimeMachineHistoryType.DrawingAttributes));
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
        }

        public void CommitStrokeEraseHistory(StrokeCollection stroke, StrokeCollection sourceStroke = null)
        {
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }
            _currentStrokeHistory.Add(new TimeMachineHistory(stroke, TimeMachineHistoryType.Clear, true, sourceStroke));
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
        }

        public void ClearStrokeHistory()
        {
            LogHelper.WriteLogToFile($"[Ink] 撤销历史已清空 (原有 {_currentStrokeHistory.Count} 条)", LogHelper.LogType.Info);
            _currentStrokeHistory.Clear();
            _currentIndex = -1;
            NotifyUndoRedoState();
        }

        public TimeMachineHistory Undo()
        {
            if (_currentIndex < 0 || _currentIndex >= _currentStrokeHistory.Count)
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
            } while (item.UndoGroupId != Guid.Empty && _currentIndex >= 0 &&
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
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, _currentStrokeHistory.Count - _currentIndex - 1);
            var groupId = items.Count > 1 ? Guid.NewGuid() : Guid.Empty;
            foreach (var item in items) item.UndoGroupId = groupId;
            _currentStrokeHistory.AddRange(items);
            _currentIndex = _currentStrokeHistory.Count - 1;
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
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }
            return _currentStrokeHistory.ToArray();
        }

        public bool ImportTimeMachineHistory(TimeMachineHistory[] sourceHistory)
        {
            LogHelper.WriteLogToFile($"[Ink] 撤销历史已导入: {sourceHistory?.Length ?? 0} 条", LogHelper.LogType.Info);
            _currentStrokeHistory.Clear();
            _currentStrokeHistory.AddRange(sourceHistory);
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
            return true;
        }
        private void NotifyUndoRedoState()
        {
            OnUndoStateChanged?.Invoke(CanUndo);
            OnRedoStateChanged?.Invoke(CanRedo);
        }

        /// <summary>当前历史是否允许撤销。</summary>
        public bool CanUndo => _currentIndex > -1;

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
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }
            _currentStrokeHistory.Add(new TimeMachineHistory(element, TimeMachineHistoryType.ElementInsert));
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
        }

        public void CommitElementRemoveHistory(UIElement element)
        {
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }
            var history = new TimeMachineHistory(element, TimeMachineHistoryType.ElementInsert);
            history.StrokeHasBeenCleared = true; // 标记为已清除
            _currentStrokeHistory.Add(history);
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
        }

        public void CommitPluginStateHistory(string pluginId, string beforeState, string afterState)
        {
            if (string.IsNullOrWhiteSpace(pluginId))
                throw new ArgumentException("Plugin ID is required.", nameof(pluginId));
            if (beforeState == null) throw new ArgumentNullException(nameof(beforeState));
            if (afterState == null) throw new ArgumentNullException(nameof(afterState));

            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            }

            _currentStrokeHistory.Add(new TimeMachineHistory(pluginId, beforeState, afterState));
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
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
            if (_currentIndex + 1 < _currentStrokeHistory.Count)
                _currentStrokeHistory.RemoveRange(_currentIndex + 1, (_currentStrokeHistory.Count - 1) - _currentIndex);
            _currentStrokeHistory.Add(new TimeMachineHistory(element, previousState, currentState));
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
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

            if (_currentIndex + 1 < _currentStrokeHistory.Count)
            {
                _currentStrokeHistory.RemoveRange(
                    _currentIndex + 1,
                    (_currentStrokeHistory.Count - 1) - _currentIndex);
            }

            _currentStrokeHistory.Add(new TimeMachineHistory(
                pluginId,
                beforeState,
                afterState,
                consumedStrokes));
            _currentIndex = _currentStrokeHistory.Count - 1;
            NotifyUndoRedoState();
        }
    }
}
