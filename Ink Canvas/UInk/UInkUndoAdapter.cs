using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Ink;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.UInk
{
    // 只用于构建尚未发布的集合。每个块产生全新的 Stroke；WPF 的 IEnumerable 构造器逐笔线性查重。
    internal sealed class UInkStrokeCollection : StrokeCollection
    {
        internal void AppendNew(Stroke stroke) => Items.Add(stroke);
    }

    public static class UInkUndoAdapter
    {
        // 内存直接构造的块没有物理序号，继续按相邻 undoId 分组。
        private static long GroupKey(IUInkContentBlock block) =>
            block is UInkContentBlock { PhysicalUndoGroupOrdinal: int ordinal } ? ordinal : -1L - block.UndoId;

        // SHAPE-11/14：对象 ID 重复时两处都应解除关联，因此先统计首件，再检查连续区间。
        private static void ValidateObjects(List<IUInkContentBlock> blocks, Action<string> note)
        {
            Dictionary<string, (int Heads, int Parts)> counts = null;
            foreach (var block in blocks)
                if (block is UInkShape { Object: { } obj } && (obj.Id ?? obj.Ref) is string id)
                {
                    counts ??= new Dictionary<string, (int, int)>();
                    counts.TryGetValue(id, out var count);
                    counts[id] = (count.Heads + (obj.Id == null ? 0 : 1), count.Parts + 1);
                }
            if (counts == null) return;
            for (int i = 0; i < blocks.Count; i++)
            {
                if (blocks[i] is not UInkShape { Object: { } obj } shape) continue;
                bool valid = obj.Id != null && counts.TryGetValue(obj.Id, out var count) &&
                    count.Heads == 1 && count.Parts == obj.PartCount &&
                    obj.PartCount > 0 && obj.PartCount <= blocks.Count-i;
                for (int j=1;valid && j<obj.PartCount;j++)
                    valid = blocks[i+j] is UInkShape { Object: { } part } next && part.Ref == obj.Id &&
                        part.PartIndex == j && GroupKey(next) == GroupKey(shape) &&
                        next.PhysicalFrameOrdinal == shape.PhysicalFrameOrdinal + j;
                if (valid) i+=(int)obj.PartCount-1;
                else { shape.Object=null; note("SHAPE-14"); }
            }
        }

        internal static void AppendCanvas(UInkCanvasRecord record, UInkPageData page,
            UInkStrokeCollection final, List<TimeMachineHistory> history, UInkPageConverter convert, Action<string> note,
            UInkCoordinateMap map = null, Action<int, string> offsetNote = null)
        {
            var blocks = record.Blocks;
            ValidateObjects(blocks,note);
            int start = blocks.Count;
            // CLEAR-4/7/12：P1 已按原始帧验证 Clear 的独占组；每层分别取最后一个有效切点。
            while (start > 0 && blocks[start - 1] is not UInkClear) start--;
            if (start > 0) note("CLEAR-7");

            (Stroke Stroke, List<string> Notes)[] preconvertedInk = null;
            int tailCount = blocks.Count - start;
            if (map != null && tailCount >= 64)
            {
                preconvertedInk = new (Stroke, List<string>)[tailCount];
                Parallel.For(0, tailCount, idx =>
                {
                    if (blocks[start + idx] is not UInkInk ink || ink.InkType == (int)UInkInkType.Erase) return;
                    List<string> notes = null;
                    Stroke converted = UInkConversion.InkToStroke(ink, map, rule => (notes ??= new List<string>()).Add(rule));
                    preconvertedInk[idx] = (converted, notes);
                });
            }

            for (int i = start; i < blocks.Count;)
            {
                long group = GroupKey(blocks[i]);
                int ordinal = history.Count;
                var strokes = new UInkStrokeCollection();
                int mediaCount = 0;
                StrokeCollection groupErased = null;
                StrokeCollection groupRemnants = null;
                // INK-3：先确定连续组边界，空组不会把两侧同编号的组连接起来。
                do
                {
                    int blockIndex = i++;
                    var block = blocks[blockIndex];
                    Stroke stroke = null;
                    StrokeCollection parts = null;
                    if (block is UInkMedia media)
                    {
                        page.Media.Add(media);
                        mediaCount++;
                    }
                    else if (block is UInkInk eraseInk && eraseInk.InkType == (int)UInkInkType.Erase)
                    {
                        // INK-11：按对象流顺序对同页前序 Ink/Shape 执行截断擦除，不影响 Media 和后续笔迹。
                        var erased = UInkConversion.ApplyEraseInk(eraseInk, final, map, note);
                        if (erased.HasChanges)
                        {
                            groupErased ??= new StrokeCollection();
                            groupRemnants ??= new StrokeCollection();
                            for (int r = 0; r < erased.Replacements.Count; r++)
                            {
                                var (original, fragments) = erased.Replacements[r];
                                if (groupRemnants.Contains(original))
                                    groupRemnants.Remove(original);
                                else if (!groupErased.Contains(original))
                                    groupErased.Add(original);
                                for (int f = 0; f < fragments.Count; f++)
                                    groupRemnants.Add(fragments[f]);
                                ReplacePageItemStroke(page.Items, original, fragments);
                            }
                        }
                        continue;
                    }
                    else
                    {
                        if (block is UInkInk { RenderOnlyWhenLatest: true } || block is UInkShape { RenderOnlyWhenLatest: true })
                            note("INK-15");
                        if (preconvertedInk != null && block is UInkInk)
                        {
                            var pre = preconvertedInk[blockIndex - start];
                            if (pre.Notes != null)
                            {
                                int offset = (block as UInkContentBlock)?.StreamOffset ?? -1;
                                foreach (var rule in pre.Notes)
                                {
                                    if (offsetNote != null && offset >= 0) offsetNote(offset, rule);
                                    else note(rule);
                                }
                            }
                            stroke = pre.Stroke;
                        }
                        else
                        {
                            stroke = convert(block, out parts);
                        }
                        if (stroke == null)
                        {
                            if (block is not UInkInk ink || ink.InkType != (int)UInkInkType.Erase) note("unconvertible");
                            continue;
                        }
                        if (block is UInkShape shape) page.Shapes.Add(shape);
                        strokes.AppendNew(stroke);
                        final.AppendNew(stroke);
                        if (parts != null)
                            for (int j = 1; j < parts.Count; j++)
                            {
                                strokes.AppendNew(parts[j]);
                                final.AppendNew(parts[j]);
                            }
                    }
                    page.Items.Add((block, stroke, ordinal));
                } while (i < blocks.Count && GroupKey(blocks[i]) == group);
                if (groupErased != null && groupErased.Count > 0)
                {
                    history.Add(new TimeMachineHistory(
                        groupErased,
                        TimeMachineHistoryType.Clear,
                        true,
                        groupRemnants != null && groupRemnants.Count > 0 ? groupRemnants : null));
                }
                if (strokes.Count > 0 || mediaCount > 0)
                    history.Add(new UInkGroupHistory(strokes, mediaCount));
            }
        }

        private static void ReplacePageItemStroke(
            List<(IUInkContentBlock Block, Stroke Stroke, int Group)> items,
            Stroke original,
            StrokeCollection fragments)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (!ReferenceEquals(items[i].Stroke, original)) continue;
                var (block, _, group) = items[i];
                items.RemoveAt(i);
                if (fragments != null)
                {
                    for (int f = 0; f < fragments.Count; f++)
                        items.Insert(i + f, (block, fragments[f], group));
                }
                return;
            }
        }
    }
}
