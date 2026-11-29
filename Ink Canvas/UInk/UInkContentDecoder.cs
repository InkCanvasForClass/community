using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using MessagePack;

namespace Ink_Canvas.UInk
{
    internal sealed partial class UInkDecoder
    {
        private static readonly UInkSchema InkKeys = new(8, "type contentId undoId inkType color opacity texture points nib cap renderOnlyWhenLatest extra");
        private static readonly UInkSchema PointKeys = new(3, "x y width color opacity");
        private static readonly UInkSchema XYKeys = new(2, "x y");
        private static readonly UInkSchema ColorKeys = new(1, "fallback space components");
        private static readonly UInkSchema NibKeys = new(0, "shape aspect orientation");
        private static readonly UInkSchema ClearKeys = new(3, "type contentId undoId extra");
        private static readonly UInkSchema MediaKeys = new(5, "type contentId undoId path mimeType width height transform opacity fit crop pageCount pageIndex autoplay loop volume startTime playbackRate extra");
        private static readonly UInkSchema CropKeys = new(4, "x y width height");

        private static readonly UInkSchema UndoIdKey = new(1, "undoId");

        internal static uint? ReadUndoId(UInkValue raw)
        {
            var r = raw.Reader();
            int count = r.ReadMapHeader();
            uint? undo = null;
            for (int i = 0; i < count; i++)
            {
                if (UndoIdKey.Key(ref r) == 0)
                {
                    // TYPE-7：重复 undoId 无法确定物理组，按不可读处理。
                    if (undo.HasValue) return null;
                    try { undo = (uint)UInkNumeric.Unsigned(ref r, uint.MaxValue); }
                    catch (UInkFieldException) { return null; }
                }
                else r.Skip();
            }
            return undo;
        }

        internal UInkContentBlock Content(int type, UInkValue raw)
        {
            switch ((UInkBlockType)type)
            {
                case UInkBlockType.Ink: return Ink(raw);
                case UInkBlockType.Shape: return Shape(raw);
                case UInkBlockType.Media: return Media(raw);
                case UInkBlockType.Clear:
                    var f = Fields(raw, ClearKeys);
                    return new UInkClear { ContentId = f["contentId"].UInt(), UndoId = f["undoId"].UInt(), Extra = Extra(f) };
                default: throw new UInkFieldException();
            }
        }

        private UInkColor Color(UInkValue raw)
        {
            var f = Fields(raw, ColorKeys);
            uint rgb = f["fallback"].UInt();
            if (rgb > 0xffffff) result.Note("COLOR-3");
            var color = new UInkColor { Fallback = rgb & 0xffffff };
            if (f["space"].Present || f["components"].Present)
            {
                try
                {
                    string space = f["space"].Text();
                    var components = f["components"].Vector(3);
                    if (space != "scrgb" && (space != "srgb" || Array.Exists(components, c => c < 0 || c > 1)))
                        throw new UInkFieldException();
                    color.Space = space; color.Components = components;
                }
                catch (UInkFieldException) { result.Note("COLOR-2"); }
            }
            return color;
        }

        private UInkNib Nib(UInkValue raw)
        {
            var f = Fields(raw, NibKeys);
            var nib = new UInkNib { Shape = f["shape"].Enum(result, 1, "NIB-7") ?? 0,
                Orientation = f["orientation"].Enum(result, 1, "NIB-7") ?? 0 };
            if (nib.Shape == 1) nib.Aspect = f["aspect"].Positive();
            return nib;
        }

        private UInkInk Ink(UInkValue raw)
        {
            var f = Fields(raw, InkKeys);
            var ink = new UInkInk { ContentId = f["contentId"].UInt(), UndoId = f["undoId"].UInt(),
                InkType = f["inkType"].Int(), Texture = f["texture"].Int(), Color = Color(f["color"]),
                Opacity = f["opacity"].Unit(result, "INK-18"), Extra = Extra(f),
                Nib = Recover(f["nib"], Nib, "NIB-6"),
                RenderOnlyWhenLatest = f["renderOnlyWhenLatest"].Present && f["renderOnlyWhenLatest"].Bool() };
            // NIB-3：矩形笔尖的端帽字段不适用，连字段类型也无需解释。
            if (ink.Nib?.Shape != 1) ink.Cap = f["cap"].Enum(result, 2, "NIB-7");
            if (ink.InkType < 0 || ink.InkType > 3) result.Note("INK-13");
            if (ink.Texture != 0) result.Note("INK-14"); // 留存原值供映射层识别。
            var r = f["points"].Reader();
            if (r.NextMessagePackType != MessagePackType.Array) throw new UInkFieldException();
            int n = r.ReadArrayHeader();
            if (n == 0) throw new UInkFieldException();
            result.ReservePoints(n);
            ink.Points = new UInkPoint[n];
            if (!ReadSimplePoints(f["points"].Span.Slice((int)r.Consumed), ink.Points))
                for (int i = 0; i < n; i++) ink.Points[i] = Point(ref r, ink, i);
            return ink;
        }

        // 常见 wire 是 fixmap(3) + x/y/width 三个 float32（每点 26 字节）。
        // 只有键、编码和边界全部匹配才走直读；乱序、锚点及其他合法数值编码走通用路径。
        private static bool ReadSimplePoints(ReadOnlySpan<byte> data, UInkPoint[] points)
        {
            if (data.Length != points.Length * 26) return false;
            for (int i = 0; i < points.Length; i++, data = data.Slice(26))
            {
                if (data[0] != 0x83 || data[1] != 0xa1 || data[2] != 'x' || data[3] != 0xca ||
                    data[8] != 0xa1 || data[9] != 'y' || data[10] != 0xca || data[15] != 0xa5 ||
                    !data.Slice(16, 5).SequenceEqual(PointKeys.Keys[2]) || data[21] != 0xca)
                    return false;
                float x = BinaryPrimitives.ReadSingleBigEndian(data.Slice(4));
                float y = BinaryPrimitives.ReadSingleBigEndian(data.Slice(11));
                float width = BinaryPrimitives.ReadSingleBigEndian(data.Slice(22));
                if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(width) || width <= 0)
                    throw new UInkFieldException();
                points[i] = new UInkPoint(x, y, width);
            }
            return true;
        }

        // 点的基本字段在栈上直接解码，只有 INK-12 成对锚点才创建样式对象。
        private UInkPoint Point(ref MessagePackReader r, UInkInk ink, int index)
        {
            if (r.NextMessagePackType != MessagePackType.Map) throw new UInkFieldException();
            int n = r.ReadMapHeader(), seenMask = 0;
            float x = 0, y = 0, width = 0, opacity = 0;
            UInkColor color = null;
            var keys = ink == null ? XYKeys : PointKeys;
            for (int j = 0; j < n; j++)
            {
                int key = keys.Key(ref r);
                if (key < 0) { r.Skip(); result.Note("TYPE-8"); continue; }
                int bit = 1 << key;
                if ((seenMask & bit) != 0) throw new UInkDuplicateKey();
                seenMask |= bit;
                switch (key)
                {
                    case 0: x = UInkNumeric.Single(ref r); break;
                    case 1: y = UInkNumeric.Single(ref r); break;
                    case 2: width = UInkNumeric.Single(ref r); break;
                    case 3: color = Color(UInkValue.Take(ref r)); break;
                    case 4: opacity = UInkValue.Take(ref r).Unit(result, "INK-18"); break;
                }
            }
            if ((seenMask & keys.RequiredMask) != keys.RequiredMask || (ink != null && width <= 0)) throw new UInkFieldException();
            if ((seenMask & 24) != 0)
            {
                if ((seenMask & 24) != 24) throw new UInkFieldException();
                (ink.StyleAnchors ??= new()).Add((index, color, opacity));
            }
            return new UInkPoint(x, y, width);
        }

        private UInkCrop Crop(UInkValue raw)
        {
            var f = Fields(raw, CropKeys);
            return new UInkCrop { X = f["x"].Float(), Y = f["y"].Float(), Width = f["width"].Positive(), Height = f["height"].Positive() };
        }

        private UInkMedia Media(UInkValue raw)
        {
            var f = Fields(raw, MediaKeys);
            var m = new UInkMedia { ContentId = f["contentId"].UInt(), UndoId = f["undoId"].UInt(),
                Path = f["path"].Text(), MimeType = f["mimeType"].Text(), Extra = Extra(f),
                Fit = f["fit"].Enum(result, 3, "MEDIA-3"), Crop = Recover(f["crop"], Crop, "MEDIA-3"),
                PageCount = f.UInt("pageCount"), PageIndex = f.UInt("pageIndex") };
            if (m.Path.Length == 0 || m.MimeType.Length == 0) throw new UInkFieldException();
            bool visual = UInkMedia.IsVisualMime(m.MimeType);
            if (visual || f["width"].Present) m.Width = f["width"].Positive();
            if (visual || f["height"].Present) m.Height = f["height"].Positive();
            if (f["transform"].Present)
            {
                try { m.Transform = f["transform"].Vector(6); }
                catch (UInkFieldException) { m.Transform = UInkMedia.IdentityMatrix(); result.Note("MEDIA-2"); }
            }
            else if (visual)
            {
                // MEDIA-2：合法省略使用单位矩阵并提示，不触发另存。
                m.Transform = UInkMedia.IdentityMatrix();
                result.Note("MEDIA-2", false);
            }
            // PDF 字段表要求页数为正；MEDIA-9 仍允许从实际文档获取页数。
            if (m.PageCount == 0) { m.PageCount = null; result.Note("MEDIA-9"); }
            if (f["opacity"].Present) m.Opacity = f["opacity"].Unit(result, "MEDIA-12");
            if (f["volume"].Present) m.Volume = f["volume"].Unit(result, "MEDIA-12");
            if (f["loop"].Present) m.Loop = f["loop"].Bool();
            if (f["autoplay"].Present) m.Autoplay = f["autoplay"].Bool();
            if (f["startTime"].Present)
            {
                m.StartTime = f["startTime"].Double();
                if (m.StartTime < 0) { m.StartTime = 0; result.Note("MEDIA-10"); }
            }
            if (f["playbackRate"].Present)
            {
                try { m.PlaybackRate = f["playbackRate"].Positive(); }
                catch (UInkFieldException) { result.Note("MEDIA-10"); }
            }
            return m;
        }
    }
}
