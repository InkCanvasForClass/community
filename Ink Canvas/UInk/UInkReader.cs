using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MessagePack;

namespace Ink_Canvas.UInk
{
    public static class UInkReader
    {
        public const int MaxFileBytes = UInkBlockScanner.MaxFile;
        internal const int MaxTopLevelObjects = 250_000, MaxCanvasRecords = 16_384, MaxContentFrames = 200_000;

        public static UInkDocument Load(string path) => Read(path).Document;

        public static UInkReadResult Read(string path, UInkReadOptions options = null)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return Read(file, options);
            }
            catch (IOException) { return Reject("IO"); }
            catch (UnauthorizedAccessException) { return Reject("IO"); }
        }

        internal static UInkReadResult Read(Stream file, UInkReadOptions options)
        {
            if (file.Length > UInkBlockScanner.MaxFile) return Reject("file-limit", true);
            var bytes = new byte[(int)file.Length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int n = file.Read(bytes, offset, bytes.Length - offset);
                if (n == 0) return Reject("IO");
                offset += n;
            }
            return Read(bytes, options);
        }

        private static UInkReadResult Reject(string rule, bool limit = false)
        {
            var r = new UInkReadResult { Status = UInkReadStatus.Rejected, LimitExceeded = limit, FailureOffset = 0 };
            r.Note(rule);
            return r;
        }

        public static UInkReadResult Read(ReadOnlyMemory<byte> bytes, UInkReadOptions options = null)
        {
            if (bytes.Length > UInkBlockScanner.MaxFile) return Reject("file-limit", true);
            var result = new UInkReadResult { Bytes = bytes };
            var codec = new UInkDecoder(result);
            var reader = new MessagePackReader(bytes);
            var winners = new Dictionary<(string, string, string, uint), UInkCanvasRecord>();
            UInkCanvasRecord current = null;
            int ordinal = 0, canvasCount = 0, contentFrames = 0;
            while (!reader.End)
            {
                int offset = (int)reader.Consumed;
                result.Offset = offset;
                // D1.9：即使对象很小或没有有效内容，也限制全文件的工作量。
                if (ordinal == MaxTopLevelObjects)
                {
                    result.StopAtLimit("object-count-limit");
                    break;
                }
                var frame = UInkBlockScanner.Scan(bytes.Span.Slice(offset), out int length);
                if (frame != UInkFrame.Complete)
                {
                    result.TruncatedTail = frame == UInkFrame.Truncated;
                    result.StoppedOnCorruption = frame == UInkFrame.Malformed;
                    result.LimitExceeded = frame == UInkFrame.LimitExceeded;
                    result.FailureOffset = offset;
                    result.Status = UInkReadStatus.Recovered;
                    result.Note(result.TruncatedTail ? "FILE-16" : result.LimitExceeded ? "frame-limit" : "FILE-17");
                    break;
                }
                var raw = new UInkValue(reader.ReadRaw(length).First);
                try
                {
                    if (ordinal == 0)
                    {
                        var header = codec.Header(raw);
                        result.Document = new UInkDocument { Header = header };
                        if (header.Version != 11) result.Note(header.Version == 10 ? "VER-5" : "VER-4", header.Version > 11);
                    }
                    else
                    {
                        int type;
                        try { type = UInkDecoder.Type(raw); }
                        catch (UInkFieldException) when (current != null) { type = -1; }
                        switch (type)
                        {

                            case 0: result.Skip("FILE-1"); break;
                            case 1:
                                if (ordinal == 1) result.Document.HeaderExtension = codec.Extension(raw);
                                else result.Skip("HEXT-1");
                                break;
                            case 2:
                                if (canvasCount == MaxCanvasRecords)
                                {
                                    result.StopAtLimit("canvas-count-limit");
                                    break;
                                }
                                canvasCount++;
                                // FILE-3：即使新 Canvas 无效，也要先关闭前一个作用域。
                                if (current != null) current.ContentEnd = offset;
                                current = null;
                                var canvas = codec.Canvas(raw);
                                current = new UInkCanvasRecord { Canvas = canvas, StreamOrdinal = ordinal,
                                    ContentStart = offset + length, Source = result };
                                // FILE-8/23：即使 Canvas 随后被替代，也保留原流中的首次 GUID 引用。
                                if (canvas.WorkspaceGuid.Length > 0)
                                    result.FirstWorkspaceReference.TryAdd(canvas.WorkspaceGuid, ordinal);
                                if (canvas.DeviceGuid.Length > 0)
                                    result.FirstDeviceReference.TryAdd(canvas.DeviceGuid, ordinal);
                                var ext = result.Document.HeaderExtension;
                                var key = (RegistryKey(canvas.WorkspaceGuid, ext?.WorkspacesDeclared == true, ordinal, result),
                                    RegistryKey(canvas.DeviceGuid, ext?.DevicesDeclared == true, ordinal, result), canvas.PageGuid, canvas.LayerIndex);
                                if (winners.ContainsKey(key)) result.Note("FILE-8", false);
                                winners[key] = current;
                                break;
                            case -1:
                                result.Skip("FILE-19");
                                // 已分帧但类型损坏的 Map 也保留原位置，避免合并两侧的撤回组。
                                if (current == null || raw.Reader().NextMessagePackType != MessagePackType.Map) break;
                                goto case 3;
                            case 3: case 4: case 5: case 6:
                                if (current == null) result.Skip("FILE-4");
                                else if (contentFrames == MaxContentFrames) result.StopAtLimit("content-index-limit");
                                else
                                {
                                    contentFrames++;
                                    (current.Frames ??= new()).Add((offset, length, type, ordinal));
                                }
                                break;
                            default: result.UnknownBlocks++; result.Skip("TYPE-9"); break;
                        }
                    }
                }
                catch (UInkBudgetException)
                {
                    result.StopAtLimit("registry-limit");
                    break;
                }
                catch (UInkFieldException ex)
                {
                    if (ordinal == 0) break;
                    result.Skip(ex is UInkDuplicateKey ? "TYPE-7" : "FILE-19");
                }
                if (result.Status == UInkReadStatus.Recovered) break;
                if (current != null) current.ContentEnd = offset + length;
                ordinal++;
            }

            if (result.Document == null)
            {
                result.Status = UInkReadStatus.Rejected;
                result.FailureOffset = 0;
                result.Note("HDR-2");
                result.Bytes = default;
                return result;
            }
            result.Document.Canvases = winners.Values.OrderBy(c => c.StreamOrdinal).ToList();
            result.Pending = winners.Count;
            if (options?.MaterializeContent != false)
                foreach (var rec in result.Document.Canvases) MaterializeContent(rec);
            if (result.Pending == 0) result.Bytes = default;
            return result;
        }

        private static string RegistryKey(string id, bool explicitRegistry, int ordinal, UInkReadResult result)
        {
            if (!explicitRegistry)
            {
                if (id.Length > 0) result.Note("HEXT-4");
                return "";
            }
            if (id.Length > 0) return id;
            // CANVAS-24：缺失引用没有可复用的身份；索引专用临时键避免误替代，DTO 保留原始缺失状态。
            result.Note("CANVAS-24");
            return "#" + ordinal;
        }

        public static void MaterializeContent(UInkCanvasRecord record)
        {
            var result = record.Source;
            if (result == null) return;
            // 同一文档的预算与诊断共享，允许多次请求同一页而不重复追加。
            lock (result)
            {
                if (record.Source == null) return;
                var codec = new UInkDecoder(result);
                // INK-3：按物理帧递增组序号。坏块的可读 undoId 仍参与分组；读不到时断开连续组。
                var frames = record.Frames;
                uint? previousUndo = null;
                int groupOrdinal = -1;
                for (int index = 0; index < (frames?.Count ?? 0); index++)
                {
                    var (offsetInFile, length, type, ordinal) = frames[index];
                    result.Offset = offsetInFile;
                    var raw = new UInkValue(result.Bytes.Slice(offsetInFile, length));
                    UInkContentBlock block = null;
                    try
                    {
                        if (type != -1) block = codec.Content(type, raw);
                    }
                    catch (UInkFieldException ex)
                    {
                        result.Skip(ex is UInkDuplicateKey ? "TYPE-7" : type == 6 ? "CLEAR-12" : "FILE-19");
                    }
                    catch (UInkBudgetException)
                    {
                        result.LimitExceeded = true;
                        result.Status = UInkReadStatus.Recovered;
                        result.Skip("point-limit");
                        break;
                    }

                    uint? before = previousUndo;
                    uint? undo = block?.UndoId ?? UInkDecoder.ReadUndoId(raw);
                    if (!undo.HasValue || undo != before) groupOrdinal++;
                    previousUndo = undo;
                    if (block == null) continue;
                    if (block is UInkClear)
                    {
                        // CLEAR-4/12：即使相邻块体无效，仍使用其可读的物理撤回编号。
                        uint? after = AdjacentUndoId(result.Bytes, frames, index + 1);
                        if ((index == 0 && block.UndoId != 0) || before >= block.UndoId || after <= block.UndoId)
                        {
                            result.Skip("CLEAR-12");
                            continue;
                        }
                    }
                    block.PhysicalFrameOrdinal = ordinal;
                    block.PhysicalUndoGroupOrdinal = groupOrdinal;
                    block.StreamOffset = offsetInFile;
                    record.Blocks.Add(block);
                }
                record.Frames = null;
                record.Source = null;
                if (--result.Pending == 0) result.Bytes = default;
            }
        }

        // 对永不可达的 Canvas 记录（如未显示的 Workspace / 设备或超出页数上限的页面）释放帧索引与原始字节缓冲，同时保留 RequiresSaveAs=true。
        internal static void DiscardRecord(UInkCanvasRecord record)
        {
            var result = record?.Source;
            if (result == null) return;
            lock (result)
            {
                if (record.Source == null) return;
                record.Frames = null;
                record.Source = null;
                result.MarkLossy();
                if (--result.Pending == 0) result.Bytes = default;
            }
        }

        private static uint? AdjacentUndoId(ReadOnlyMemory<byte> bytes, List<(int Offset, int Length, int Type, int Ordinal)> frames, int index)
        {
            if (index < 0 || index >= frames.Count) return null;
            var (offset, length, _, _) = frames[index];
            return UInkDecoder.ReadUndoId(new UInkValue(bytes.Slice(offset, length)));
        }
    }
}
