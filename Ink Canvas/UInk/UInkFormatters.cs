using System;
using System.Collections.Generic;
using System.IO;
using MessagePack;

namespace Ink_Canvas.UInk
{
    // TYPE-1：数值字段使用固定编码宽度。
    internal static class UInkSerializer
    {
        private static void WriteStringMap(ref MessagePackWriter w, Dictionary<string, string> map)
        {
            w.WriteMapHeader(map.Count);
            foreach (var kv in map)
            {
                w.Write(kv.Key ?? "");
                w.Write(kv.Value ?? "");
            }
        }

        private static void WriteColor(ref MessagePackWriter w, UInkColor c)
        {
            if (c == null || c.Fallback > 0xffffff) throw new InvalidDataException("COLOR-1：无效的 SDR 颜色");
            bool hasHdr = !string.IsNullOrEmpty(c.Space) && c.Components != null && c.Components.Length == 3;
            w.WriteMapHeader(hasHdr ? 3 : 1);
            w.Write("fallback");
            w.WriteUInt32(c.Fallback);
            if (hasHdr)
            {
                w.Write("space");
                w.Write(c.Space);
                w.Write("components");
                w.WriteArrayHeader(3);
                for (int i = 0; i < 3; i++) w.Write(c.Components[i]);
            }
        }

        private static void WriteViewport(ref MessagePackWriter w, UInkViewport v)
        {
            w.WriteMapHeader(3);
            w.Write("x"); w.Write(v.X);
            w.Write("y"); w.Write(v.Y);
            w.Write("scale"); w.Write(v.Scale);
        }

        private static void WriteHardware(ref MessagePackWriter w, UInkHardware h)
        {
            int n = 0;
            if (h.Name != null) n++;
            if (h.Id != null) n++;
            if (h.Identifiers?.Count > 0) n++;
            if (h.PhysicalWidth.HasValue) n++;
            if (h.PhysicalHeight.HasValue) n++;
            if (h.ScaleFactor.HasValue) n++;
            w.WriteMapHeader(n);
            if (h.Name != null) { w.Write("name"); w.Write(h.Name); }
            if (h.Id != null) { w.Write("id"); w.Write(h.Id); }
            if (h.Identifiers?.Count > 0) { w.Write("identifiers"); WriteStringMap(ref w, h.Identifiers); }
            if (h.PhysicalWidth.HasValue) { w.Write("physicalWidth"); w.WriteUInt32(h.PhysicalWidth.Value); }
            if (h.PhysicalHeight.HasValue) { w.Write("physicalHeight"); w.WriteUInt32(h.PhysicalHeight.Value); }
            if (h.ScaleFactor.HasValue) { w.Write("scaleFactor"); w.Write(h.ScaleFactor.Value); }
        }

        private static void WriteDevice(ref MessagePackWriter w, UInkDevice d)
        {
            int n = 2;
            if (d.Name != null) n++;
            if (d.Extra?.Count > 0) n++;
            bool isDisplay = d.DeviceType == (int)UInkDeviceType.Display;
            if (d.Hardware != null) n++;
            if (isDisplay) n += 4;
            else n += 5;
            w.WriteMapHeader(n);
            w.Write("guid"); w.Write(d.Guid ?? "");
            w.Write("deviceType"); w.WriteInt32(d.DeviceType);
            if (d.Name != null) { w.Write("name"); w.Write(d.Name); }
            if (d.Hardware != null) { w.Write("hardware"); WriteHardware(ref w, d.Hardware); }
            if (isDisplay)
            {
                w.Write("x"); w.WriteInt32(d.DisplayX ?? 0);
                w.Write("y"); w.WriteInt32(d.DisplayY ?? 0);
                w.Write("width"); w.WriteUInt32(d.DisplayWidth ?? 0);
                w.Write("height"); w.WriteUInt32(d.DisplayHeight ?? 0);
            }
            else
            {
                w.Write("parentDeviceGuid"); w.Write(d.ParentDeviceGuid ?? "");
                w.Write("x"); w.Write(d.WindowX ?? 0f);
                w.Write("y"); w.Write(d.WindowY ?? 0f);
                w.Write("width"); w.Write(d.WindowWidth ?? 0f);
                w.Write("height"); w.Write(d.WindowHeight ?? 0f);
                w.Write("zIndex"); w.WriteUInt32(d.ZIndex ?? 0);
            }
            if (d.Extra?.Count > 0) { w.Write("extra"); WriteStringMap(ref w, d.Extra); }
        }

        private static void WriteWorkspace(ref MessagePackWriter w, UInkWorkspace ws)
        {
            int n = 2; // guid, workspaceType
            if (!string.IsNullOrEmpty(ws.Name)) n++;
            if (!string.IsNullOrEmpty(ws.ParentWorkspaceGuid)) n++;
            if (!string.IsNullOrEmpty(ws.HostId)) n++;
            if (ws.CurrentPageIndex.HasValue) n++;
            if (ws.Extra != null && ws.Extra.Count > 0) n++;
            w.WriteMapHeader(n);
            w.Write("guid"); w.Write(ws.Guid ?? "");
            w.Write("workspaceType"); w.WriteInt32(ws.WorkspaceType);
            if (!string.IsNullOrEmpty(ws.Name)) { w.Write("name"); w.Write(ws.Name); }
            if (!string.IsNullOrEmpty(ws.ParentWorkspaceGuid)) { w.Write("parentWorkspaceGuid"); w.Write(ws.ParentWorkspaceGuid); }
            if (!string.IsNullOrEmpty(ws.HostId)) { w.Write("hostId"); w.Write(ws.HostId); }
            if (ws.CurrentPageIndex.HasValue) { w.Write("currentPageIndex"); w.WriteUInt32(ws.CurrentPageIndex.Value); }
            if (ws.Extra != null && ws.Extra.Count > 0) { w.Write("extra"); WriteStringMap(ref w, ws.Extra); }
        }

        private static void WriteShapePoint(ref MessagePackWriter w, UInkShapePoint p)
        {
            w.WriteMapHeader(2);
            w.Write("x"); w.Write(p.X);
            w.Write("y"); w.Write(p.Y);
        }

        private static void WriteGeometry(ref MessagePackWriter w, int shapeType, UInkShapeGeometry g)
        {
            switch (shapeType)
            {
                case (int)UInkShapeType.Line:
                case (int)UInkShapeType.Polyline:
                case (int)UInkShapeType.Polygon:
                {
                    var line = (UInkLineGeometry)g;
                    w.WriteMapHeader(1);
                    w.Write("points");
                    int count = line.Points.Count;
                    // SHAPE-2：Polygon 隐式闭合，不重复写首点。
                    if (shapeType == (int)UInkShapeType.Polygon && count > 1 &&
                        line.Points[0].X == line.Points[^1].X && line.Points[0].Y == line.Points[^1].Y) count--;
                    if (count < 2 || (shapeType == (int)UInkShapeType.Line && count != 2) ||
                        (shapeType == (int)UInkShapeType.Polygon && count < 3)) throw new InvalidDataException("SHAPE-1：几何点数无效");
                    w.WriteArrayHeader(count);
                    for (int i = 0; i < count; i++) WriteShapePoint(ref w, line.Points[i]);
                    break;
                }
                case (int)UInkShapeType.Rectangle:
                case (int)UInkShapeType.Ellipse:
                {
                    var rect = (UInkRectGeometry)g;
                    int n = rect.Rotation.HasValue ? 5 : 4;
                    if (rect.CornerRadiusX.HasValue) n++;
                    if (rect.CornerRadiusY.HasValue) n++;
                    w.WriteMapHeader(n);
                    w.Write("centerX"); w.Write(rect.CenterX);
                    w.Write("centerY"); w.Write(rect.CenterY);
                    w.Write("width"); w.Write(rect.Width);
                    w.Write("height"); w.Write(rect.Height);
                    if (rect.CornerRadiusX.HasValue) { w.Write("cornerRadiusX"); w.Write(rect.CornerRadiusX.Value); }
                    if (rect.CornerRadiusY.HasValue) { w.Write("cornerRadiusY"); w.Write(rect.CornerRadiusY.Value); }
                    if (rect.Rotation.HasValue) { w.Write("rotation"); w.Write(rect.Rotation.Value); }
                    break;
                }
                case (int)UInkShapeType.Square:
                {
                    var sq = (UInkSquareGeometry)g;
                    int n = sq.Rotation.HasValue ? 4 : 3;
                    w.WriteMapHeader(n);
                    w.Write("centerX"); w.Write(sq.CenterX);
                    w.Write("centerY"); w.Write(sq.CenterY);
                    w.Write("size"); w.Write(sq.Size);
                    if (sq.Rotation.HasValue) { w.Write("rotation"); w.Write(sq.Rotation.Value); }
                    break;
                }
                case (int)UInkShapeType.Circle:
                {
                    var ci = (UInkCircleGeometry)g;
                    w.WriteMapHeader(3);
                    w.Write("centerX"); w.Write(ci.CenterX);
                    w.Write("centerY"); w.Write(ci.CenterY);
                    w.Write("radius"); w.Write(ci.Radius);
                    break;
                }
                default:
                    w.WriteMapHeader(0);
                    break;
            }
        }

        private static void WriteStroke(ref MessagePackWriter w, UInkStroke s)
        {
            int n = 3; // color, opacity, width
            if (s.DashArray != null && s.DashArray.Count > 0) n++;
            if (s.DashOffset.HasValue) n++;
            if (s.StartMarker.HasValue) n++;
            if (s.EndMarker.HasValue) n++;
            if (s.LineCap.HasValue) n++;
            if (s.LineJoin.HasValue) n++;
            w.WriteMapHeader(n);
            if (s.LineCap.HasValue) { w.Write("lineCap"); w.WriteInt32(s.LineCap.Value); }
            if (s.LineJoin.HasValue) { w.Write("lineJoin"); w.WriteInt32(s.LineJoin.Value); }
            w.Write("color"); WriteColor(ref w, s.Color);
            w.Write("opacity"); w.Write(s.Opacity);
            w.Write("width"); w.Write(s.Width);
            if (s.DashArray != null && s.DashArray.Count > 0)
            {
                w.Write("dashArray");
                w.WriteArrayHeader(s.DashArray.Count);
                foreach (var f in s.DashArray) w.Write(f);
            }
            if (s.DashOffset.HasValue) { w.Write("dashOffset"); w.Write(s.DashOffset.Value); }
            if (s.StartMarker.HasValue) { w.Write("startMarker"); w.WriteInt32(s.StartMarker.Value); }
            if (s.EndMarker.HasValue) { w.Write("endMarker"); w.WriteInt32(s.EndMarker.Value); }
        }

        private static void WriteFill(ref MessagePackWriter w, UInkFill f)
        {
            w.WriteMapHeader(3);
            w.Write("fillType"); w.WriteInt32(f.FillType);
            w.Write("color"); WriteColor(ref w, f.Color);
            w.Write("opacity"); w.Write(f.Opacity);
        }

        private static void Write(ref MessagePackWriter writer, UInkHeader value)
        {
            writer.WriteArrayHeader(7);
            writer.WriteUInt16(0);
            writer.WriteUInt16(11);
            writer.Write(value.Guid ?? "");
            writer.WriteUInt32(value.DeviceNum);
            writer.WriteUInt32(value.WorkspaceNum);
            writer.WriteUInt32(value.PageNum);
            writer.WriteUInt64(value.Time);
        }

        private static void Write(ref MessagePackWriter writer, UInkHeaderExtension value)
        {
            int n = 1; // type
            if (!string.IsNullOrEmpty(value.Name)) n++;
            if (!string.IsNullOrEmpty(value.Explanation)) n++;
            if (value.Devices != null && value.Devices.Count > 0) n++;
            if (value.Workspaces != null && value.Workspaces.Count > 0) n++;
            if (value.Extra != null && value.Extra.Count > 0) n++;
            writer.WriteMapHeader(n);
            writer.Write("type");
            writer.WriteUInt16((ushort)UInkBlockType.HeaderExtension);
            if (!string.IsNullOrEmpty(value.Name)) { writer.Write("name"); writer.Write(value.Name); }
            if (!string.IsNullOrEmpty(value.Explanation)) { writer.Write("explanation"); writer.Write(value.Explanation); }
            if (value.Devices != null && value.Devices.Count > 0)
            {
                writer.Write("devices");
                writer.WriteArrayHeader(value.Devices.Count);
                foreach (var d in value.Devices) WriteDevice(ref writer, d);
            }
            if (value.Workspaces != null && value.Workspaces.Count > 0)
            {
                writer.Write("workspaces");
                writer.WriteArrayHeader(value.Workspaces.Count);
                foreach (var ws in value.Workspaces) WriteWorkspace(ref writer, ws);
            }
            if (value.Extra != null && value.Extra.Count > 0) { writer.Write("extra"); WriteStringMap(ref writer, value.Extra); }
        }

        private static void Write(ref MessagePackWriter writer, UInkCanvas value)
        {
            int n = 6; // type, pageGuid, pageIndex, pageNumber, layerIndex, layerNumber
            if (!string.IsNullOrEmpty(value.WorkspaceGuid)) n++;
            if (!string.IsNullOrEmpty(value.DeviceGuid)) n++;
            if (value.SlideId.HasValue) n++;
            if (value.Viewport != null) n++;
            if (value.Extra != null && value.Extra.Count > 0) n++;
            if (value.PageKind.HasValue) n++;
            if (value.PageState.HasValue) n++;
            if (value.Binding.HasValue) n++;
            if (value.Background != null) n++;
            writer.WriteMapHeader(n);
            writer.Write("type");
            writer.WriteUInt16((ushort)UInkBlockType.Canvas);
            if (!string.IsNullOrEmpty(value.WorkspaceGuid)) { writer.Write("workspaceGuid"); writer.Write(value.WorkspaceGuid); }
            if (!string.IsNullOrEmpty(value.DeviceGuid)) { writer.Write("deviceGuid"); writer.Write(value.DeviceGuid); }
            writer.Write("pageGuid"); writer.Write(value.PageGuid ?? "");
            if (value.PageKind.HasValue) { writer.Write("pageKind"); writer.WriteInt32(value.PageKind.Value); }
            if (value.PageState.HasValue) { writer.Write("pageState"); writer.WriteInt32(value.PageState.Value); }
            if (value.Binding.HasValue) { writer.Write("binding"); writer.WriteInt32(value.Binding.Value); }
            if (value.Background != null) { writer.Write("background"); WriteBackground(ref writer, value.Background); }
            writer.Write("pageIndex"); writer.WriteUInt32(value.PageIndex);
            writer.Write("pageNumber"); writer.WriteUInt32(value.PageNumber);
            writer.Write("layerIndex"); writer.WriteUInt32(value.LayerIndex);
            writer.Write("layerNumber"); writer.WriteUInt32(value.LayerNumber);
            if (value.SlideId.HasValue) { writer.Write("slideId"); writer.WriteInt32(value.SlideId.Value); }
            if (value.Viewport != null) { writer.Write("viewport"); WriteViewport(ref writer, value.Viewport); }
            if (value.Extra != null && value.Extra.Count > 0) { writer.Write("extra"); WriteStringMap(ref writer, value.Extra); }
        }

        private static void Write(ref MessagePackWriter writer, UInkInk value)
        {
            int n = 8; // type, contentId, undoId, inkType, color, opacity, texture, points
            if (value.RenderOnlyWhenLatest) n++;
            if (value.Extra != null && value.Extra.Count > 0) n++;
            if (value.Nib != null) n++;
            if (value.Cap.HasValue) n++;
            writer.WriteMapHeader(n);
            writer.Write("type"); writer.WriteUInt16((ushort)UInkBlockType.Ink);
            writer.Write("contentId"); writer.WriteUInt32(value.ContentId);
            writer.Write("undoId"); writer.WriteUInt32(value.UndoId);
            writer.Write("inkType"); writer.WriteInt32(value.InkType);
            writer.Write("color"); WriteColor(ref writer, value.Color);
            writer.Write("opacity"); writer.Write(value.Opacity);
            writer.Write("texture"); writer.WriteInt32(value.Texture);
            if (value.Nib != null) { writer.Write("nib"); WriteNib(ref writer, value.Nib); }
            if (value.Cap.HasValue) { writer.Write("cap"); writer.WriteInt32(value.Cap.Value); }
            writer.Write("points");
            writer.WriteArrayHeader(value.Points.Length);
            int anchor = 0;
            for (int i = 0; i < value.Points.Length; i++)
            {
                var p = value.Points[i];
                bool hasPointColor = anchor < (value.StyleAnchors?.Count ?? 0) && value.StyleAnchors[anchor].Index == i;
                int pn = hasPointColor ? 5 : 3;
                writer.WriteMapHeader(pn);
                writer.Write("x"); writer.Write(p.X);
                writer.Write("y"); writer.Write(p.Y);
                writer.Write("width"); writer.Write(p.Width);
                if (hasPointColor)
                {
                    var style = value.StyleAnchors[anchor++];
                    writer.Write("color"); WriteColor(ref writer, style.Color);
                    writer.Write("opacity"); writer.Write(style.Opacity);
                }
            }
            if (anchor != (value.StyleAnchors?.Count ?? 0)) throw new InvalidDataException("无效的点样式锚点顺序");
            if (value.RenderOnlyWhenLatest) { writer.Write("renderOnlyWhenLatest"); writer.Write(true); }
            if (value.Extra != null && value.Extra.Count > 0) { writer.Write("extra"); WriteStringMap(ref writer, value.Extra); }
        }

        private static void Write(ref MessagePackWriter writer, UInkShape value)
        {
            int n = 5; // type, contentId, undoId, shapeType, geometry
            if (value.Stroke != null) n++;
            if (value.Fill != null) n++;
            if (value.RenderOnlyWhenLatest) n++;
            if (value.Extra != null && value.Extra.Count > 0) n++;
            if (value.Object != null) n++;
            writer.WriteMapHeader(n);
            writer.Write("type"); writer.WriteUInt16((ushort)UInkBlockType.Shape);
            writer.Write("contentId"); writer.WriteUInt32(value.ContentId);
            writer.Write("undoId"); writer.WriteUInt32(value.UndoId);
            writer.Write("shapeType"); writer.WriteInt32(value.ShapeType);
            if (value.Object != null) { writer.Write("object"); WriteObject(ref writer, value.Object); }
            writer.Write("geometry"); WriteGeometry(ref writer, value.ShapeType, value.Geometry);
            if (value.Stroke != null) { writer.Write("stroke"); WriteStroke(ref writer, value.Stroke); }
            if (value.Fill != null) { writer.Write("fill"); WriteFill(ref writer, value.Fill); }
            if (value.RenderOnlyWhenLatest) { writer.Write("renderOnlyWhenLatest"); writer.Write(true); }
            if (value.Extra != null && value.Extra.Count > 0) { writer.Write("extra"); WriteStringMap(ref writer, value.Extra); }
        }

        private static void Write(ref MessagePackWriter writer, UInkMedia value)
        {
            // MEDIA-2：自产视觉媒体显式写矩阵，使自检无需警告。
            var transform = value.Transform ?? (UInkMedia.IsVisualMime(value.MimeType) ? UInkMedia.IdentityMatrix() : null);
            int n = 5; // type, contentId, undoId, path, mimeType
            if (value.Width.HasValue) n++;
            if (value.Height.HasValue) n++;
            if (transform != null) n++;
            if (value.Opacity.HasValue) n++;
            // PDF 页数未知或为零时省略，字段表只允许写正数。
            bool hasPageCount = value.PageCount > 0;
            if (hasPageCount) n++;
            if (value.PageIndex.HasValue) n++;
            if (value.Autoplay) n++;
            if (value.Loop) n++;
            if (value.Volume != 1f) n++;
            if (value.StartTime != 0) n++;
            if (value.PlaybackRate != 1f) n++;
            if (value.Extra != null && value.Extra.Count > 0) n++;
            if (value.Fit.HasValue) n++;
            if (value.Crop != null) n++;
            writer.WriteMapHeader(n);
            writer.Write("type"); writer.WriteUInt16((ushort)UInkBlockType.Media);
            writer.Write("contentId"); writer.WriteUInt32(value.ContentId);
            writer.Write("undoId"); writer.WriteUInt32(value.UndoId);
            if (value.Fit.HasValue) { writer.Write("fit"); writer.WriteInt32(value.Fit.Value); }
            if (value.Crop != null) { writer.Write("crop"); WriteCrop(ref writer, value.Crop); }
            writer.Write("path"); writer.Write(UInkExtraArchive.NormalizeEntryPath(value.Path) ?? throw new InvalidDataException("EXTRA-4：非法资源路径"));
            writer.Write("mimeType"); writer.Write(value.MimeType ?? "");
            if (value.Width.HasValue) { writer.Write("width"); writer.Write(value.Width.Value); }
            if (value.Height.HasValue) { writer.Write("height"); writer.Write(value.Height.Value); }
            if (transform != null)
            {
                writer.Write("transform");
                WriteMatrix(ref writer, transform);
            }
            if (value.Opacity.HasValue) { writer.Write("opacity"); writer.Write(value.Opacity.Value); }
            if (hasPageCount) { writer.Write("pageCount"); writer.WriteUInt32(value.PageCount.Value); }
            if (value.PageIndex.HasValue) { writer.Write("pageIndex"); writer.WriteUInt32(value.PageIndex.Value); }
            if (value.Autoplay) { writer.Write("autoplay"); writer.Write(true); }
            if (value.Loop) { writer.Write("loop"); writer.Write(true); }
            if (value.Volume != 1f) { writer.Write("volume"); writer.Write(value.Volume); }
            if (value.StartTime != 0) { writer.Write("startTime"); writer.Write(value.StartTime); }
            if (value.PlaybackRate != 1f) { writer.Write("playbackRate"); writer.Write(value.PlaybackRate); }
            if (value.Extra != null && value.Extra.Count > 0) { writer.Write("extra"); WriteStringMap(ref writer, value.Extra); }
        }

        private static void WriteBackground(ref MessagePackWriter w, UInkBackground b)
        {
            w.WriteMapHeader(b.Pattern.HasValue ? 2 : 1);
            w.Write("color"); WriteColor(ref w, b.Color);
            if (b.Pattern.HasValue) { w.Write("pattern"); w.WriteInt32(b.Pattern.Value); }
        }

        private static void WriteNib(ref MessagePackWriter w, UInkNib nib)
        {
            w.WriteMapHeader(nib.Aspect.HasValue ? 3 : 2);
            w.Write("shape"); w.WriteInt32(nib.Shape);
            w.Write("orientation"); w.WriteInt32(nib.Orientation);
            if (nib.Aspect.HasValue) { w.Write("aspect"); w.Write(nib.Aspect.Value); }
        }

        private static void WriteMatrix(ref MessagePackWriter w, float[] matrix)
        {
            if (matrix.Length != 6) throw new InvalidDataException("仿射矩阵应包含六个元素");
            w.WriteArrayHeader(6);
            foreach (float v in matrix) w.Write(v);
        }

        private static void WriteObject(ref MessagePackWriter w, UInkShapeObject obj)
        {
            if (obj.Ref != null)
            {
                w.WriteMapHeader(2);
                w.Write("ref"); w.Write(obj.Ref);
                w.Write("partIndex"); w.WriteUInt32(obj.PartIndex);
                return;
            }
            w.WriteMapHeader(3 + (obj.Preset == null ? 0 : 1) + (obj.Transform == null ? 0 : 1));
            w.Write("id"); w.Write(obj.Id);
            w.Write("revision"); w.WriteUInt64(obj.Revision);
            w.Write("partCount"); w.WriteUInt32(obj.PartCount);
            if (obj.Preset != null) { w.Write("preset"); w.Write(obj.Preset); }
            if (obj.Transform != null) { w.Write("transform"); WriteMatrix(ref w, obj.Transform); }
        }

        private static void WriteCrop(ref MessagePackWriter w, UInkCrop crop)
        {
            w.WriteMapHeader(4);
            w.Write("x"); w.Write(crop.X);
            w.Write("y"); w.Write(crop.Y);
            w.Write("width"); w.Write(crop.Width);
            w.Write("height"); w.Write(crop.Height);
        }

        private static void Write(ref MessagePackWriter w, UInkClear clear)
        {
            bool extra = clear.Extra?.Count > 0;
            w.WriteMapHeader(extra ? 4 : 3);
            w.Write("type"); w.WriteUInt16(6);
            w.Write("contentId"); w.WriteUInt32(clear.ContentId);
            w.Write("undoId"); w.WriteUInt32(clear.UndoId);
            if (extra) { w.Write("extra"); WriteStringMap(ref w, clear.Extra); }
        }

        internal static void WriteBlock(ref MessagePackWriter w, object block)
        {
            switch (block)
            {
                case UInkHeader header: Write(ref w, header); break;
                case UInkHeaderExtension headerextension: Write(ref w, headerextension); break;
                case UInkCanvas canvas: Write(ref w, canvas); break;
                case UInkInk ink: Write(ref w, ink); break;
                case UInkShape shape: Write(ref w, shape); break;
                case UInkMedia media: Write(ref w, media); break;
                case UInkClear clear: Write(ref w, clear); break;
                default: throw new InvalidDataException("未知的 UInk 块类型");
            }
        }
    }
}
