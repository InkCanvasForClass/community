using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MessagePack;

namespace Ink_Canvas.UInk
{
    public static class UInkWriter
    {
        public static void Save(UInkDocument doc, string path) => UInkSaveService.SaveFull(doc, path, null);

        internal static IEnumerable<UInkCanvasRecord> Ordered(UInkDocument doc)
        {
            var ws = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var devices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (doc.HeaderExtension?.Workspaces != null)
                foreach (var w in doc.HeaderExtension.Workspaces) ws.Add(w.Guid, ws.Count);
            if (doc.HeaderExtension?.Devices != null)
                foreach (var d in doc.HeaderExtension.Devices) devices.Add(d.Guid, devices.Count);
            // SAVE-3：OrderBy/ThenBy 对所有排序键相同的记录保持输入顺序。
            return doc.Canvases.OrderBy(c => ws.GetValueOrDefault(c.Canvas.WorkspaceGuid ?? "", int.MaxValue))
                .ThenBy(c => c.Canvas.PageIndex)
                .ThenBy(c => devices.GetValueOrDefault(c.Canvas.DeviceGuid ?? "", int.MaxValue))
                .ThenBy(c => c.Canvas.LayerIndex);
        }

        public static void Save(UInkDocument doc, Stream stream)
        {
            // 延迟加载的文档也必须写入所有胜出内容。
            foreach (var rec in doc.Canvases)
            {
                UInkReader.MaterializeContent(rec);
                ValidateUndo(rec);
            }
            doc.Header.Type = 0;
            doc.Header.Version = 11;
            (doc.Header.DeviceNum, doc.Header.WorkspaceNum, doc.Header.PageNum) = ComputeStats(doc);
            if (doc.Header.Guid?.Length != 36 || !Guid.TryParseExact(doc.Header.Guid, "D", out _))
                throw new InvalidDataException("无效的 Header UUID");
            WriteBlocks(stream, FullBlocks(doc));
        }

        private static IEnumerable<object> FullBlocks(UInkDocument doc)
        {
            yield return doc.Header;
            if (doc.HeaderExtension != null) yield return doc.HeaderExtension;
            foreach (var rec in Ordered(doc))
            {
                yield return rec.Canvas;
                uint id = 0;
                foreach (var block in rec.Blocks)
                {
                    block.ContentId = id++;
                    yield return block;
                }
            }
        }

        private static void ValidateUndo(UInkCanvasRecord record)
        {
            IUInkContentBlock previous = null;
            foreach (var block in record.Blocks)
            {
                uint last = previous?.UndoId ?? 0;
                if ((previous == null && block.UndoId != 0) || block.UndoId < last)
                    throw new InvalidDataException("FILE-15：Canvas 撤回编号应从零开始且只增不减");
                // CLEAR-4：Clear 左右均不能与其相邻内容共用撤回组。
                if (previous != null && block.UndoId == last && (previous is UInkClear || block is UInkClear))
                    throw new InvalidDataException("CLEAR-4：Clear 必须独占撤回组");
                previous = block;
            }
        }

        internal static void WriteBlocks(Stream stream, IEnumerable<object> blocks)
        {
            var buffer = new ArrayBufferWriter<byte>(64 * 1024);
            var writer = new MessagePackWriter(buffer);
            foreach (var block in blocks)
            {
                UInkSerializer.WriteBlock(ref writer, block);
                writer.Flush();
                if (buffer.WrittenCount >= 64 * 1024)
                {
                    stream.Write(buffer.WrittenSpan);
                    buffer.Clear();
                    writer = new MessagePackWriter(buffer);
                }
            }
            stream.Write(buffer.WrittenSpan);
        }

        internal static void WriteDocument(UInkDocument doc, string path)
        {
            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            Save(doc, fs);
        }

        internal static void AppendBlocks(string path, IEnumerable<object> blocks)
        {
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write);
            WriteBlocks(fs, blocks);
        }

        /// <summary>按对象流统计 deviceNum / workspaceNum / pageNum（供完整保存重算 Header）。</summary>
        public static (uint deviceNum, uint workspaceNum, uint pageNum) ComputeStats(UInkDocument doc)
        {
            uint deviceNum = 0, workspaceNum = 0, pageNum = 0;
            if (doc.HeaderExtension != null)
            {
                deviceNum = (uint)(doc.HeaderExtension.Devices?.Count ?? 0);
                workspaceNum = (uint)(doc.HeaderExtension.Workspaces?.Count ?? 0);
            }
            if (deviceNum == 0) deviceNum = 1;   // 隐式单例 Device
            if (workspaceNum == 0) workspaceNum = 1; // 隐式单例 Workspace

            // pageNum：各 Workspace 逻辑页数之和，跨设备/跨图层共享 pageGuid 的同页只计一次
            var pageGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rec in doc.Canvases)
            {
                if (!string.IsNullOrEmpty(rec.Canvas?.PageGuid))
                    pageGuids.Add(rec.Canvas.PageGuid);
            }
            pageNum = (uint)pageGuids.Count;
            return (deviceNum, workspaceNum, pageNum);
        }
    }
}
