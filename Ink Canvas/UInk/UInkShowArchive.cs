using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Ink_Canvas.UInk
{
    // 每次放映持有独立对象，结束时排队的快照只使用当时的恢复结果。
    internal sealed class UInkShowArchive
    {
        internal enum RestoreState { Pending, Complete, Failed, Lossy }
        internal RestoreState State;
        internal byte[] MainDigest;
        internal UInkPageProjection Projection;
        internal Task<byte[]> RestoredContent;

        internal static byte[] ContentDigest(UInkDocument doc)
        {
            using var hash = SHA256.Create();
            using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
            // 只比较有内容的页，当前页位置、保存时间和文件 GUID 不代表新增批注。
            foreach (var page in doc.Canvases.Where(c => c.Blocks.Count > 0).OrderBy(c => c.Canvas.PageGuid, StringComparer.Ordinal))
            {
                stream.Write(Guid.Parse(page.Canvas.PageGuid).ToByteArray());
                UInkWriter.WriteBlocks(stream, page.Blocks);
            }
            stream.FlushFinalBlock();
            return hash.Hash;
        }

        internal string Save(UInkDocument doc, string path, IReadOnlyList<(string entryPath, string sourceFile)> resources,
            string sourcePath, int droppedMedia)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            bool written = UInkSaveService.WithTargetLock(path, () =>
            {
                bool exists = File.Exists(path);
                if (exists)
                {
                    if (State != RestoreState.Complete || droppedMedia != 0 || Projection.RequiresSaveAs ||
                        !string.Equals(sourcePath, UInkSaveService.NormalizeTarget(path), StringComparison.OrdinalIgnoreCase)) return false;
                    // SAVE-1：另一个放映可能已经提交到同名目标，只允许替换实际读到的那一代。
                    using var hash = SHA256.Create();
                    using var input = File.OpenRead(path);
                    if (!hash.ComputeHash(input).AsSpan().SequenceEqual(MainDigest)) return false;
                }
                else if (File.Exists(path + ".extra") || string.Equals(sourcePath, UInkSaveService.NormalizeTarget(path),
                    StringComparison.OrdinalIgnoreCase)) return false;
                UInkSaveService.SaveFull(doc, path, resources);
                return true;
            });
            if (written) return path;
            if (!doc.Canvases.Exists(c => c.Blocks.Count > 0)) return null;
            if (RestoredContent != null && ContentDigest(doc).AsSpan().SequenceEqual(RestoredContent.GetAwaiter().GetResult())) return null;
            // TYPE-12 / COMPAT-3：复用普通另存的源保护与同目录独占选名。
            return UInkSaveService.SaveSnapshot(doc, path, resources, UInkSaveService.NormalizeTarget(path));
        }
    }
}
