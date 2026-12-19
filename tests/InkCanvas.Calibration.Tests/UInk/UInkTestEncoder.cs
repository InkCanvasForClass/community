using System;
using System.Buffers;
using System.IO;
using MessagePack;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal readonly record struct UInkTestPoint(float X, float Y, float Width);

    internal enum UInkTestInkFault { None, InvalidWidth, DuplicateInkType, HeterogeneousExtra }

    internal sealed class UInkTestEncoder
    {
        public const string HeaderGuid = "ffffffff-0000-4000-8000-000000000000";
        public const string WorkspaceGuid = "aaaaaaaa-0000-4000-8000-000000000001";
        private readonly Stream _stream;
        private readonly ArrayBufferWriter<byte> _buffer = new();

        public UInkTestEncoder(Stream stream) => _stream = stream;

        public static string PageGuid(uint pageIndex) =>
            FormattableString.Invariant($"cccccccc-0000-4000-8000-{pageIndex + 1:x12}");

        public void Header(ushort version, uint pages, string guid = HeaderGuid)
        {
            var writer = new MessagePackWriter(_buffer);
            // HDR-1、TYPE-1：即使值很小，整数也用字段规定的原始标记与位宽。
            writer.WriteArrayHeader(7);
            writer.WriteUInt16(0);
            writer.WriteUInt16(version);
            writer.Write(guid);
            writer.WriteUInt32(1);
            writer.WriteUInt32(1);
            writer.WriteUInt32(pages);
            writer.WriteUInt64(1795478400UL);
            Flush(ref writer);
        }

        public void HeaderExtension(string deviceGuid = null)
        {
            var writer = new MessagePackWriter(_buffer);
            Begin(ref writer, deviceGuid == null ? 2 : 3, 1);
            writer.Write("workspaces");
            writer.WriteArrayHeader(1);
            writer.WriteMapHeader(3);
            writer.Write("guid"); writer.Write(WorkspaceGuid);
            writer.Write("workspaceType"); writer.WriteInt32(1);
            writer.Write("currentPageIndex"); writer.WriteUInt32(0);
            if (deviceGuid != null)
            {
                writer.Write("devices"); writer.WriteArrayHeader(1);
                writer.WriteMapHeader(6);
                writer.Write("guid"); writer.Write(deviceGuid);
                writer.Write("deviceType"); writer.WriteInt32(0);
                writer.Write("x"); writer.WriteInt32(0);
                writer.Write("y"); writer.WriteInt32(0);
                writer.Write("width"); writer.WriteUInt32(1920);
                writer.Write("height"); writer.WriteUInt32(1080);
            }
            Flush(ref writer);
        }

        public void Canvas(uint pageIndex, bool whiteboard = false, string workspaceGuid = null, string deviceGuid = null)
        {
            var writer = new MessagePackWriter(_buffer);
            if (whiteboard) workspaceGuid ??= WorkspaceGuid;
            Begin(ref writer, 6 + (workspaceGuid != null ? 1 : 0) + (deviceGuid != null ? 1 : 0), 2);
            writer.Write("pageGuid"); writer.Write(PageGuid(pageIndex));
            writer.Write("pageIndex"); writer.WriteUInt32(pageIndex);
            writer.Write("pageNumber"); writer.WriteUInt32(pageIndex + 1);
            writer.Write("layerIndex"); writer.WriteUInt32(0);
            writer.Write("layerNumber"); writer.WriteUInt32(0);
            if (workspaceGuid != null) { writer.Write("workspaceGuid"); writer.Write(workspaceGuid); }
            if (deviceGuid != null) { writer.Write("deviceGuid"); writer.Write(deviceGuid); }
            Flush(ref writer);
        }

        public void Ink(uint contentId, uint undoId, uint rgb, ReadOnlySpan<UInkTestPoint> points,
            UInkTestInkFault fault = UInkTestInkFault.None)
        {
            var writer = new MessagePackWriter(_buffer);
            int fields = 8;
            if (fault is UInkTestInkFault.DuplicateInkType or UInkTestInkFault.HeterogeneousExtra) fields++;
            BeginContent(ref writer, fields, 3, contentId, undoId);
            writer.Write("inkType"); writer.WriteInt32(1);
            if (fault == UInkTestInkFault.DuplicateInkType)
            {
                writer.Write("inkType"); writer.WriteInt32(2);
            }
            writer.Write("color"); Color(ref writer, rgb);
            writer.Write("opacity"); writer.Write(1f);
            writer.Write("texture"); writer.WriteInt32(0);
            writer.Write("points"); writer.WriteArrayHeader(points.Length);

            // INK-4：调用方提供绝对坐标，首点之后改写为相对上一点的位移。
            float x = 0, y = 0;
            for (int i = 0; i < points.Length; i++)
            {
                var point = points[i];
                writer.WriteMapHeader(3);
                writer.Write("x"); writer.Write(point.X - x);
                writer.Write("y"); writer.Write(point.Y - y);
                writer.Write("width");
                if (i == 0 && fault == UInkTestInkFault.InvalidWidth) writer.Write(false);
                else writer.Write(point.Width);
                x = point.X;
                y = point.Y;
            }

            if (fault == UInkTestInkFault.HeterogeneousExtra)
            {
                writer.Write("extra");
                writer.WriteMapHeader(2);
                writer.Write("test:nested");
                writer.WriteMapHeader(1);
                writer.Write("value"); writer.WriteInt32(5);
                writer.Write("test:integer"); writer.WriteInt32(42);
            }
            Flush(ref writer);
        }

        public void Shape(uint contentId, uint undoId, uint rgb, float endX = 90f)
        {
            var writer = new MessagePackWriter(_buffer);
            BeginContent(ref writer, 6, 5, contentId, undoId);
            writer.Write("shapeType"); writer.WriteInt32(0);
            writer.Write("geometry"); writer.WriteMapHeader(1);
            writer.Write("points"); writer.WriteArrayHeader(2);
            ShapePoint(ref writer, 20f, 40f);
            ShapePoint(ref writer, endX, 40f);
            writer.Write("stroke"); writer.WriteMapHeader(3);
            writer.Write("color"); Color(ref writer, rgb);
            writer.Write("width"); writer.Write(4f);
            writer.Write("opacity"); writer.Write(1f);
            Flush(ref writer);
        }

        public void Media(uint contentId, uint undoId, string path, string mime = "image/png")
        {
            var writer = new MessagePackWriter(_buffer);
            BeginContent(ref writer, 8, 4, contentId, undoId);
            writer.Write("path"); writer.Write(path);
            writer.Write("mimeType"); writer.Write(mime);
            writer.Write("width"); writer.Write(512f);
            writer.Write("height"); writer.Write(512f);
            writer.Write("transform"); writer.WriteArrayHeader(6);
            writer.Write(1f); writer.Write(0f); writer.Write(0f);
            writer.Write(1f); writer.Write(100f); writer.Write(50f);
            Flush(ref writer);
        }

        public void Clear(uint contentId, uint undoId)
        {
            var writer = new MessagePackWriter(_buffer);
            BeginContent(ref writer, 3, 6, contentId, undoId);
            Flush(ref writer);
        }

        public void InkWithUnreadableField(uint contentId, bool unreadableType)
        {
            var writer = new MessagePackWriter(_buffer);
            writer.WriteMapHeader(3);
            writer.Write("type");
            if (unreadableType) writer.Write(false);
            else writer.WriteUInt16(3);
            writer.Write("contentId"); writer.WriteUInt32(contentId);
            writer.Write("undoId"); writer.Write(false);
            Flush(ref writer);
        }

        public void Unknown()
        {
            var writer = new MessagePackWriter(_buffer);
            Begin(ref writer, 2, 7);
            writer.Write("payload"); writer.WriteArrayHeader(2);
            writer.Write("unknown");
            writer.Write(true);
            Flush(ref writer);
        }

        private static void ShapePoint(ref MessagePackWriter writer, float x, float y)
        {
            writer.WriteMapHeader(2);
            writer.Write("x"); writer.Write(x);
            writer.Write("y"); writer.Write(y);
        }

        private static void Color(ref MessagePackWriter writer, uint rgb)
        {
            writer.WriteMapHeader(1);
            writer.Write("fallback"); writer.WriteUInt32(rgb);
        }

        private static void BeginContent(ref MessagePackWriter writer, int count, ushort type, uint contentId, uint undoId)
        {
            Begin(ref writer, count, type);
            writer.Write("contentId"); writer.WriteUInt32(contentId);
            writer.Write("undoId"); writer.WriteUInt32(undoId);
        }

        private static void Begin(ref MessagePackWriter writer, int count, ushort type)
        {
            writer.WriteMapHeader(count);
            writer.Write("type"); writer.WriteUInt16(type);
        }

        private void Flush(ref MessagePackWriter writer)
        {
            writer.Flush();
            _stream.Write(_buffer.WrittenSpan);
            _buffer.Clear();
        }
    }
}
