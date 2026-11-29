using System;
using System.Collections.Generic;
using System.IO;
using MessagePack;

namespace InkCanvas.Calibration.Tests.UInk
{
    internal sealed class UInkWireBlock
    {
        public ushort? Type;
        public uint? ContentId, UndoId, Color;
        public int? InkType, NibShape;
        public float? Opacity, NibAspect;
        public (float? X, float? Y, float? Width)[] Points;
    }

    internal static class UInkWireInspection
    {
        // HDR-1、TYPE-1：先看原始标记，再独立解码值，避免容错读取掩盖写入位宽错误。
        public static List<UInkWireBlock> Read(byte[] data, UInkChecks c)
        {
            var reader = new MessagePackReader(new ReadOnlyMemory<byte>(data));
            Marker(c, ref reader, 0x97, "Header array(7)");
            if (reader.ReadArrayHeader() != 7) throw new InvalidDataException("Header does not have 7 fields.");
            Marker(c, ref reader, 0xcd, "Header type uint16");
            c.Equal<ushort>(0, reader.ReadUInt16(), "Header type");
            Marker(c, ref reader, 0xcd, "Header version uint16");
            c.Equal<ushort>(11, reader.ReadUInt16(), "Header version");

            int offset = (int)reader.Consumed;
            Marker(c, ref reader, 0xd9, "Header GUID str8");
            c.That(offset + 38 <= data.Length && data[offset + 1] == 36, "Header GUID str8 length byte must be 0x24");
            string guid = reader.ReadString();
            c.That(guid?.Length == 36 && Guid.TryParseExact(guid, "D", out _), "Header GUID must be a 36-character UUID");
            for (int i = offset + 2; i < offset + 38 && i < data.Length; i++)
                c.That(data[i] < 0x80, "Header GUID contains a non-ASCII byte");

            foreach (string key in new[] { "deviceNum", "workspaceNum", "pageNum" })
            {
                Marker(c, ref reader, 0xce, "Header " + key + " uint32");
                reader.ReadUInt32();
            }
            Marker(c, ref reader, 0xcf, "Header time uint64");
            reader.ReadUInt64();

            var blocks = new List<UInkWireBlock>();
            while (!reader.End)
            {
                var block = new UInkWireBlock();
                int count = reader.ReadMapHeader();
                for (int i = 0; i < count; i++)
                {
                    string readerKey = reader.ReadString();
                    switch (readerKey)
                    {
                        case "type":
                            Marker(c, ref reader, 0xcd, "block type uint16");
                            block.Type = reader.ReadUInt16();
                            break;
                        case "contentId":
                            Marker(c, ref reader, 0xce, "contentId uint32");
                            block.ContentId = reader.ReadUInt32();
                            break;
                        case "undoId":
                            Marker(c, ref reader, 0xce, "undoId uint32");
                            block.UndoId = reader.ReadUInt32();
                            break;
                        case "inkType":
                            Marker(c, ref reader, 0xd2, "inkType int32");
                            block.InkType = reader.ReadInt32();
                            break;
                        case "color":
                            block.Color = ReadColor(ref reader, c);
                            break;
                        case "nib":
                            (block.NibShape, block.NibAspect) = ReadNib(ref reader, c);
                            break;
                        case "background": case "object": case "geometry": case "stroke": case "crop":
                            ReadNested(ref reader, c, readerKey);
                            break;
                        case "fit": case "pageState": case "pageKind": case "binding": case "cap":
                            Marker(c, ref reader, 0xd2, readerKey + " int32");
                            reader.ReadInt32();
                            break;
                        case "opacity":
                            block.Opacity = Single(ref reader, c, "opacity");
                            break;
                        case "points":
                            block.Points = ReadPoints(ref reader, c);
                            break;
                        default: reader.Skip(); break;
                    }
                }
                blocks.Add(block);
            }
            return blocks;
        }

        private static uint? ReadColor(ref MessagePackReader reader, UInkChecks c)
        {
            uint? rgb = null;
            int count = reader.ReadMapHeader();
            for (int i = 0; i < count; i++)
            {
                if (reader.ReadString() == "fallback")
                {
                    Marker(c, ref reader, 0xce, "fallback RGB uint32");
                    rgb = reader.ReadUInt32();
                }
                else reader.Skip();
            }
            return rgb;
        }

        private static (int?, float?) ReadNib(ref MessagePackReader reader, UInkChecks c)
        {
            int? shape = null;
            float? aspect = null;
            int count = reader.ReadMapHeader();
            for (int i = 0; i < count; i++)
            {
                switch (reader.ReadString())
                {
                    case "shape":
                        Marker(c, ref reader, 0xd2, "nib shape int32");
                        shape = reader.ReadInt32();
                        break;
                    case "aspect": aspect = Single(ref reader, c, "nib aspect"); break;
                    case "orientation":
                        Marker(c, ref reader, 0xd2, "nib orientation int32");
                        reader.ReadInt32();
                        break;
                    default: reader.Skip(); break;
                }
            }
            return (shape, aspect);
        }

        private static void ReadNested(ref MessagePackReader reader, UInkChecks c, string map)
        {
            int count = reader.ReadMapHeader();
            for (int i = 0; i < count; i++)
            {
                string key = reader.ReadString();
                string label = map + "." + key;
                switch (map, key)
                {
                    case ("background", "color"):
                        _ = ReadColor(ref reader, c);
                        continue;
                    case ("background", "pattern"):
                    case ("stroke", "lineCap" or "lineJoin"):
                        Marker(c, ref reader, 0xd2, label + " int32");
                        break;
                    case ("object", "partCount" or "partIndex"):
                        Marker(c, ref reader, 0xce, label + " uint32");
                        break;
                    case ("object", "revision"):
                        Marker(c, ref reader, 0xcf, label + " uint64");
                        break;
                    case ("object", "transform"):
                        int length = reader.ReadArrayHeader();
                        c.Equal(6, length, label + " length");
                        for (int j = 0; j < length; j++) _ = Single(ref reader, c, label);
                        continue;
                    case ("geometry", "cornerRadiusX" or "cornerRadiusY"):
                    case ("crop", "x" or "y" or "width" or "height"):
                        Marker(c, ref reader, 0xca, label + " float32");
                        break;
                }
                reader.Skip();
            }
        }

        private static (float? X, float? Y, float? Width)[] ReadPoints(ref MessagePackReader reader, UInkChecks c)
        {
            var points = new (float? X, float? Y, float? Width)[reader.ReadArrayHeader()];
            for (int i = 0; i < points.Length; i++)
            {
                int fields = reader.ReadMapHeader();
                for (int j = 0; j < fields; j++)
                {
                    switch (reader.ReadString())
                    {
                        case "x": points[i].X = Single(ref reader, c, "point x"); break;
                        case "y": points[i].Y = Single(ref reader, c, "point y"); break;
                        case "width": points[i].Width = Single(ref reader, c, "point width"); break;
                        default: reader.Skip(); break;
                    }
                }
            }
            return points;
        }

        private static float Single(ref MessagePackReader reader, UInkChecks c, string key)
        {
            Marker(c, ref reader, 0xca, key + " float32");
            return reader.ReadSingle();
        }

        private static void Marker(UInkChecks c, ref MessagePackReader reader, byte expected, string label)
        {
            byte actual = reader.NextCode;
            if (expected != actual)
                c.That(false, $"{label} at byte {reader.Consumed}: expected 0x{expected:x2}, got 0x{actual:x2}");
        }
    }
}
