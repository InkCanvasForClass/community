using System;
using System.Collections.Generic;
using MessagePack;

namespace Ink_Canvas.UInk
{
    internal sealed partial class UInkDecoder
    {
        private static readonly UInkSchema ShapeKeys = new(5, "type contentId undoId shapeType geometry stroke fill object renderOnlyWhenLatest extra");
        private static readonly UInkSchema LineKeys = new(1, "points");
        private static readonly UInkSchema RectKeys = new(4, "centerX centerY width height rotation cornerRadiusX cornerRadiusY");
        private static readonly UInkSchema SquareKeys = new(3, "centerX centerY size rotation");
        private static readonly UInkSchema CircleKeys = new(3, "centerX centerY radius");
        private static readonly UInkSchema StrokeKeys = new(3, "color width opacity dashArray dashOffset startMarker endMarker lineCap lineJoin");
        private static readonly UInkSchema FillKeys = new(3, "color opacity fillType");
        private static readonly UInkSchema ObjectKeys = new(0, "id revision preset partCount transform ref partIndex construction style aux");

        private UInkShape Shape(UInkValue raw)
        {
            var f = Fields(raw, ShapeKeys);
            int type = f["shapeType"].Int();
            var s = new UInkShape
            {
                ContentId = f["contentId"].UInt(), UndoId = f["undoId"].UInt(), ShapeType = type,
                Geometry = Geometry(f["geometry"], type), Stroke = Recover(f["stroke"], v => Stroke(v, type <= 1), "SHAPE-22"),
                Fill = Recover(f["fill"], Fill, "SHAPE-22"), Extra = Extra(f),
                RenderOnlyWhenLatest = f["renderOnlyWhenLatest"].Present && f["renderOnlyWhenLatest"].Bool()
            };
            if (type <= 1 && s.Fill != null) { s.Fill = null; result.Note("SHAPE-4"); }
            if (s.Stroke == null && s.Fill == null) throw new UInkFieldException();
            if (f["object"].Present)
            {
                // TYPE-7：重复已知键交给块级处理，其余对象层错误才按 SHAPE-14 降级。
                try { s.Object = Object(f["object"]); }
                catch (UInkFieldException ex) when (ex is not UInkDuplicateKey) { result.Note("SHAPE-14"); }
            }
            return s;
        }

        private UInkShapeGeometry Geometry(UInkValue raw, int type)
        {
            switch ((UInkShapeType)type)
            {
                case UInkShapeType.Line:
                case UInkShapeType.Polyline:
                case UInkShapeType.Polygon:
                    var line = Fields(raw, LineKeys);
                    var r = line["points"].Reader();
                    if (r.NextMessagePackType != MessagePackType.Array) throw new UInkFieldException();
                    int n = r.ReadArrayHeader();
                    if (n < 2 || (type == 0 && n != 2) || (type == 6 && n < 3)) throw new UInkFieldException();
                    result.ReservePoints(n);
                    var points = new List<UInkShapePoint>(n);
                    for (int i = 0; i < n; i++)
                    {
                        var p = Point(ref r, null, i);
                        points.Add(new UInkShapePoint { X = p.X, Y = p.Y });
                    }
                    return new UInkLineGeometry { Points = points };
                case UInkShapeType.Square:
                    var sq = Fields(raw, SquareKeys);
                    return new UInkSquareGeometry { CenterX = sq["centerX"].Float(), CenterY = sq["centerY"].Float(),
                        Size = sq["size"].Positive(), Rotation = sq.Float("rotation") };
                case UInkShapeType.Circle:
                    var c = Fields(raw, CircleKeys);
                    return new UInkCircleGeometry { CenterX = c["centerX"].Float(), CenterY = c["centerY"].Float(), Radius = c["radius"].Positive() };
                case UInkShapeType.Rectangle:
                case UInkShapeType.Ellipse:
                    var f = Fields(raw, RectKeys);
                    var rect = new UInkRectGeometry { CenterX = f["centerX"].Float(), CenterY = f["centerY"].Float(),
                        Width = f["width"].Positive(), Height = f["height"].Positive(), Rotation = f.Float("rotation") };
                    if (type == (int)UInkShapeType.Rectangle && (f["cornerRadiusX"].Present || f["cornerRadiusY"].Present))
                    {
                        try
                        {
                            float x = f["cornerRadiusX"].Float(), y = f["cornerRadiusY"].Float();
                            // SHAPE-3：保留次正规宽高除以二的精确值，避免 float32 上舍入。
                            if (!((x == 0 && y == 0) || (x > 0 && y > 0 && x <= rect.Width / 2.0 && y <= rect.Height / 2.0)))
                                throw new UInkFieldException();
                            rect.CornerRadiusX = x; rect.CornerRadiusY = y;
                        }
                        catch (UInkFieldException) { result.Note("SHAPE-3"); }
                    }
                    return rect;
                default: throw new UInkFieldException(); // SHAPE-20
            }
        }

        private UInkStroke Stroke(UInkValue raw, bool markersApply)
        {
            var f = Fields(raw, StrokeKeys);
            var s = new UInkStroke { Color = Color(f["color"]), Width = f["width"].Positive(),
                Opacity = f["opacity"].Unit(result, "SHAPE-23"), LineCap = f["lineCap"].Enum(result, 2, "NIB-7"),
                LineJoin = f["lineJoin"].Enum(result, 2, "NIB-7") };
            if (markersApply)
            {
                s.StartMarker = f["startMarker"].Enum(result, 1, "SHAPE-21");
                s.EndMarker = f["endMarker"].Enum(result, 1, "SHAPE-21");
                s.UnknownMarker = (f["startMarker"].Present && f["startMarker"].Int() != s.StartMarker) ||
                    (f["endMarker"].Present && f["endMarker"].Int() != s.EndMarker);
            }
            // SHAPE-9：闭合图形上的 Marker 整个字段被忽略，不影响描边。
            else if (f["startMarker"].Present || f["endMarker"].Present) result.Note("SHAPE-9");
            try
            {
                s.DashOffset = f.Float("dashOffset");
                if (f["dashArray"].Present)
                {
                    var r = f["dashArray"].Reader();
                    if (r.NextMessagePackType != MessagePackType.Array) throw new UInkFieldException();
                    int n = r.ReadArrayHeader();
                    if ((n & 1) != 0) throw new UInkFieldException();
                    var dash = new List<float>(n);
                    bool positive = false;
                    for (int i = 0; i < n; i++)
                    {
                        float d = UInkNumeric.Single(ref r);
                        if (d < 0) throw new UInkFieldException();
                        positive |= d > 0;
                        dash.Add(d);
                    }
                    if (n > 0 && !positive) throw new UInkFieldException();
                    s.DashArray = dash;
                }
            }
            catch (UInkFieldException) { s.DashArray = null; s.DashOffset = null; result.Note("SHAPE-7"); }
            return s;
        }

        private UInkFill Fill(UInkValue raw)
        {
            var f = Fields(raw, FillKeys);
            return new UInkFill { Color = Color(f["color"]), Opacity = f["opacity"].Unit(result, "SHAPE-23"),
                FillType = f["fillType"].Enum(result, 0, "SHAPE-21").Value };
        }

        private UInkShapeObject Object(UInkValue raw)
        {
            var f = Fields(raw, ObjectKeys);
            if (f["ref"].Present)
            {
                var part = new UInkShapeObject { Ref = f["ref"].GuidText(), PartIndex = f["partIndex"].UInt() };
                if (part.PartIndex == 0 || f["id"].Present) throw new UInkFieldException();
                return part;
            }
            var head = new UInkShapeObject { Id = f["id"].GuidText(), Revision = f["revision"].ULong(),
                Preset = f.Text("preset"), PartCount = f["partCount"].UInt() };
            if (head.Id == Guid.Empty.ToString() || head.Revision == 0 || head.PartCount == 0) throw new UInkFieldException();
            if (f["transform"].Present) head.Transform = f["transform"].Vector(6);
            if (f["construction"].Present || f["style"].Present || f["aux"].Present) result.Note("SHAPE-15");
            return head;
        }
    }
}
