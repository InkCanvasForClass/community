using Ink_Canvas.Helpers;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Ink_Canvas.UInk
{
    public sealed class UInkExtraArchive : IDisposable
    {
        // 资源预算上限（防 zip 炸弹）
        public const int MaxEntries = 10_000;
        internal const int MaxCentralDirectoryBytes = 16 * 1024 * 1024;
        public const long MaxSingleEntryBytes = 512L * 1024 * 1024;   // 512 MiB
        public const long MaxTotalBytes = 1L * 1024 * 1024 * 1024;    // 1 GiB
        public const double MaxCompressionRatio = 1000.0;
        private static readonly uint[] _crc32Table = CreateCrc32Table();

        /// <summary>规范化 ZIP 条目/Media 相对路径。返回 null 表示非法。</summary>
        public static string NormalizeEntryPath(string rawPath)
        {
            if (string.IsNullOrEmpty(rawPath)) return null;
            string nfc;
            try { nfc = rawPath.Normalize(NormalizationForm.FormC); }
            catch (ArgumentException) { return null; }

            if (nfc.IndexOf('\\') >= 0) return null;                 // 禁止 \（规范要求 / 分隔）
            if (nfc.IndexOf('\0') >= 0) return null;                 // NUL
            int colon = nfc.IndexOf(':');
            if (colon > 0 && Uri.CheckSchemeName(nfc.Substring(0, colon))) return null;
            if (Path.IsPathRooted(nfc)) return null;                 // 绝对路径/盘符
            foreach (char c in nfc)
                if (char.IsControl(c)) return null;                  // 控制字符

            var segments = nfc.Split('/');
            foreach (var seg in segments)
            {
                if (seg.Length == 0) return null;                    // 空路径段（含前导/尾随 /）
                if (seg == "." || seg == "..") return null;          // . / ..
            }
            return nfc;
        }

        private readonly ZipArchive archive;
        private readonly Dictionary<string, ZipArchiveEntry> index = new(StringComparer.Ordinal);
        private long extracted;
        public int EntryCount => archive.Entries.Count;

        public UInkExtraArchive(string path)
            : this(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) { }

        // 接管打开时固定的句柄，后续同名替换不影响本次解码。
        internal UInkExtraArchive(FileStream stream)
        {
            try
            {
                CheckCentralDirectory(stream);
                archive = new ZipArchive(stream, ZipArchiveMode.Read);
                long declared = 0;
                foreach (var e in archive.Entries)
                {
                    string key = NormalizeEntryPath(e.FullName);
                    if (key == null) continue;
                    // EXTRA-5：即使第一次出现的条目超限，后续同名资源也不可用。
                    if (!index.TryAdd(key, null)) { index[key] = null; continue; }
                    if (e.Length < 0 || e.CompressedLength < 0 || e.Length > MaxSingleEntryBytes || e.Length > MaxTotalBytes - declared ||
                        e.Length > MaxCompressionRatio * e.CompressedLength) continue;
                    declared += e.Length;
                    index[key] = e;
                }
            }
            catch { archive?.Dispose(); stream.Dispose(); throw; }
        }

        private static void CheckCentralDirectory(FileStream stream)
        {
            const int endSize = 22, locatorSize = 20, zip64Size = 56, entryHeaderSize = 46;
            const uint endSignature = 0x06054b50, locatorSignature = 0x07064b50;
            long tailStart = Math.Max(0, stream.Length - endSize - ushort.MaxValue);
            var tail = new byte[(int)(stream.Length - tailStart)];
            ReadAt(stream, tailStart, tail);
            int i = tail.Length - endSize;
            // 取最后一个候选签名，与 .NET 6 的反向搜索一致，避免两次解析认到不同目录。
            while (i >= 0 && U32(tail, i) != endSignature) i--;
            if (i < 0 || U16(tail, i + 20) != tail.Length - i - endSize ||
                U16(tail, i + 4) != U16(tail, i + 6) || U16(tail, i + 8) != U16(tail, i + 10))
                throw BadDirectory();

            long directoryEnd = tailStart + i;
            ushort disk = U16(tail, i + 4), count16 = U16(tail, i + 10);
            uint size32 = U32(tail, i + 12), offset32 = U32(tail, i + 16);
            ulong count = count16, size = size32, offset = offset32;
            long locatorOffset = directoryEnd - locatorSize;
            Span<byte> locator = stackalloc byte[locatorSize];
            if (locatorOffset >= 0) ReadAt(stream, locatorOffset, locator);
            if (locatorOffset >= 0 && U32(locator, 0) == locatorSignature)
            {
                ulong recordOffset = U64(locator, 8);
                if (U32(locator, 4) != 0 || U32(locator, 16) != 1 || locatorOffset < zip64Size ||
                    recordOffset > (ulong)(locatorOffset - zip64Size)) throw BadDirectory();
                Span<byte> record = stackalloc byte[zip64Size];
                ReadAt(stream, (long)recordOffset, record);
                if (U32(record, 0) != 0x06064b50 || U64(record, 4) != (ulong)locatorOffset - recordOffset - 12 ||
                    U32(record, 16) != 0 || U32(record, 20) != 0 || U64(record, 24) != U64(record, 32))
                    throw BadDirectory();
                count = U64(record, 32); size = U64(record, 40); offset = U64(record, 48);
                if ((disk != 0 && disk != ushort.MaxValue) ||
                    (count16 != ushort.MaxValue && count16 != count) || (size32 != uint.MaxValue && size32 != size) ||
                    (offset32 != uint.MaxValue && offset32 != offset)) throw BadDirectory();
                directoryEnd = (long)recordOffset;
            }
            else if (disk != 0 || count16 == ushort.MaxValue || size32 == uint.MaxValue || offset32 == uint.MaxValue)
                throw BadDirectory();

            if (count > MaxEntries || size > MaxCentralDirectoryBytes)
                throw new InvalidDataException("EXTRA-7：中央目录条目数或大小超限");
            if (offset > (ulong)directoryEnd || size != (ulong)directoryEnd - offset) throw BadDirectory();

            // 声明值可能造假。逐条读固定头，确认实际条数和边界后才让 ZipArchive 分配条目。
            Span<byte> header = stackalloc byte[entryHeaderSize];
            long position = (long)offset;
            for (ulong entry = 0; entry < count; entry++)
            {
                if (directoryEnd - position < entryHeaderSize) throw BadDirectory();
                ReadAt(stream, position, header);
                if (U32(header, 0) != 0x02014b50) throw BadDirectory();
                position += entryHeaderSize + U16(header, 28) + U16(header, 30) + U16(header, 32);
                if (position > directoryEnd) throw BadDirectory();
            }
            if (position < directoryEnd)
            {
                // PKWARE 4.3.13：中央目录末尾可有数字签名记录。
                if (directoryEnd - position < 6) throw BadDirectory();
                ReadAt(stream, position, header.Slice(0, 6));
                if (U32(header, 0) != 0x05054b50 || directoryEnd - position != 6 + U16(header, 4))
                    throw BadDirectory();
            }
        }

        private static ushort U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset));
        private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset));
        private static ulong U64(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset));

        private static InvalidDataException BadDirectory() => new("EXTRA-7：ZIP 中央目录无效");

        private static void ReadAt(FileStream stream, long position, Span<byte> buffer)
        {
            stream.Position = position;
            while (!buffer.IsEmpty)
            {
                int n = stream.Read(buffer);
                if (n == 0) throw BadDirectory();
                buffer = buffer.Slice(n);
            }
        }

        public bool Contains(string path) => NormalizeEntryPath(path) is string key &&
            index.TryGetValue(key, out var entry) && entry != null;

        public bool TryExtractEntry(string entryPath, string destinationFile)
        {
            // ZipArchive 的条目共享输入流；同一实例的实际解压预算也随读取串行更新。
            lock (index) return Extract(entryPath, destinationFile);
        }

        // SAVE-1 / EXTRA-8/17：回读临时包，复用解压预算及 CRC 检查，不落第二份资源文件。
        internal bool VerifyEntry(string entryPath)
        {
            lock (index) return Extract(entryPath, null);
        }

        private static uint[] CreateCrc32Table()
        {
            // ZIP 使用反射形式的 IEEE CRC-32。
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint crc = i;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0u);
                table[i] = crc;
            }
            return table;
        }

        private bool Extract(string entryPath, string destinationFile)
        {
            string key = NormalizeEntryPath(entryPath);
            if (key == null || !index.TryGetValue(key, out var e) || e == null || e.Length > MaxTotalBytes - extracted)
                return false;
            string temp = destinationFile == null ? null : destinationFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string expected = destinationFile == null ? EntryHash(key) : null;
                using var hash = expected == null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var input = e.Open())
                using (var output = temp == null ? Stream.Null : new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    byte[] buffer = new byte[81920];
                    long size = 0;
                    uint crc = uint.MaxValue;
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        // EXTRA-8：失败的流也已消耗解压预算，不能通过重试重置。
                        extracted += n;
                        size += n;
                        if (extracted > MaxTotalBytes || size > e.Length || size > MaxSingleEntryBytes ||
                            size > e.CompressedLength * MaxCompressionRatio) return false;
                        hash?.AppendData(buffer, 0, n);
                        output.Write(buffer, 0, n);
                        for (int i = 0; i < n; i++)
                            crc = _crc32Table[(crc ^ buffer[i]) & 0xff] ^ (crc >> 8);
                    }
                    // EXTRA-8：Deflate 流可能在声明长度处停止，用中央目录 CRC 校验实际写入的字节。
                    if (size != e.Length || ~crc != e.Crc32) return false;
                }
                if (hash != null && !string.Equals(expected, Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase)) return false;
                if (temp != null) File.Move(temp, destinationFile, true);
                return true;
            }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public void Dispose() { lock (index) archive.Dispose(); }

        public static string ContentHashPath(string sourceFile, string ext)
        {
            using var input = File.OpenRead(sourceFile);
            using var sha = SHA256.Create();
            return HashPath(sha.ComputeHash(input), ext);
        }

        public static string ContentHashPath(byte[] bytes, string ext) => HashPath(SHA256.HashData(bytes), ext);

        private static string HashPath(byte[] hash, string ext)
        {
            string suffix = (ext ?? "").TrimStart('.').ToLowerInvariant();
            if (suffix.Length == 0) suffix = "bin";
            if (suffix.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
                throw new ArgumentException("资源扩展名无效", nameof(ext));
            string path = "media/" + Convert.ToHexString(hash).ToLowerInvariant() + "." + suffix;
            return NormalizeEntryPath(path) ?? throw new ArgumentException("资源路径无效", nameof(ext));
        }

        public static void WriteArchive(string zipPath, IReadOnlyList<(string entryPath, string sourceFile)> resources)
        {
            if (resources.Count > MaxEntries) throw new InvalidDataException("资源条目数超限");
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            var buffer = new byte[81920];
            foreach (var (entryPath, sourceFile) in resources)
            {
                string key = NormalizeEntryPath(entryPath);
                if (key == null || !seen.Add(key)) throw new InvalidDataException("资源路径无效或重复");
                using var input = File.OpenRead(sourceFile);
                if (input.Length > MaxSingleEntryBytes || input.Length > MaxTotalBytes - total)
                    throw new InvalidDataException("资源大小超限");
                using var output = archive.CreateEntry(key, CompressionLevel.NoCompression).Open();
                string expected = EntryHash(key);
                using var hash = expected == null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long size = 0;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    size += n;
                    total += n;
                    if (size > MaxSingleEntryBytes || total > MaxTotalBytes) throw new InvalidDataException("资源大小超限");
                    output.Write(buffer, 0, n);
                    hash?.AppendData(buffer, 0, n);
                }
                // EXTRA-17：比较实际入包字节，避免源文件在生成路径后变化。
                if (hash != null && !string.Equals(expected, Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("资源内容与路径中的 SHA-256 摘要不符：" + key);
            }
            LogHelper.WriteLogToFile(
                $"[UInk] 资源包条目已写入: {Path.GetFileName(zipPath)}, 条目 {seen.Count}",
                LogHelper.LogType.Info);
        }

        private static string EntryHash(string key)
        {
            const int start = 6, length = 64, dot = start + length;
            if (!key.StartsWith("media/", StringComparison.Ordinal) || key.Length <= dot + 1 ||
                key[dot] != '.' || key.IndexOf('/', dot + 1) >= 0) return null;
            for (int i = start; i < dot; i++)
                if (!Uri.IsHexDigit(key[i])) return null;
            return key.Substring(start, length);
        }

        private static bool Tag(ReadOnlySpan<byte> bytes, int offset, string ascii)
        {
            if (bytes.Length < offset + ascii.Length) return false;
            for (int i = 0; i < ascii.Length; i++) if (bytes[offset + i] != ascii[i]) return false;
            return true;
        }

        public static bool IsMimeConsistent(string mime, ReadOnlySpan<byte> bytes)
        {
            // EXTRA-10：只识别文件签名，最终解码结果仍由对应解码器决定。
            switch (mime?.ToLowerInvariant())
            {
                case "image/png": return Tag(bytes, 0, "\u0089PNG\r\n\u001a\n");
                case "image/jpeg": return Tag(bytes, 0, "\u00ff\u00d8\u00ff");
                case "image/gif": return Tag(bytes, 0, "GIF87a") || Tag(bytes, 0, "GIF89a");
                case "image/bmp": return Tag(bytes, 0, "BM");
                case "image/tiff": return Tag(bytes, 0, "II*\0") || Tag(bytes, 0, "MM\0*");
                case "image/webp": return Tag(bytes, 0, "RIFF") && Tag(bytes, 8, "WEBP");
                case "application/pdf": return Tag(bytes, 0, "%PDF-");
                case "audio/wav": return Tag(bytes, 0, "RIFF") && Tag(bytes, 8, "WAVE");
                case "audio/flac": return Tag(bytes, 0, "fLaC");
                case "audio/mpeg": return Tag(bytes, 0, "ID3") ||
                    (bytes.Length >= 2 && bytes[0] == 255 && (bytes[1] & 0xe0) == 0xe0 && (bytes[1] & 6) != 0);
                case "audio/aac": return bytes.Length >= 2 && bytes[0] == 255 && (bytes[1] & 0xf6) == 0xf0;
                case "video/x-msvideo": return Tag(bytes, 0, "RIFF") && Tag(bytes, 8, "AVI ");
                // WMV 使用 ASF 的 Header Object GUID；实际视频解码仍由系统处理。
                case "video/x-ms-wmv": return Tag(bytes, 0, "\u0030\u0026\u00b2\u0075\u008e\u0066\u00cf\u0011\u00a6\u00d9\0\u00aa\0\u0062\u00ce\u006c");
                case "video/x-flv": return Tag(bytes, 0, "FLV\u0001");
                case "audio/mp4": case "video/mp4": case "video/quicktime": return Tag(bytes, 4, "ftyp");
                case "video/webm": case "video/x-matroska": return Tag(bytes, 0, "\u001aE\u00df\u00a3");
                default: return false;
            }
        }

        /// <summary>按文件扩展名推断 MIME（UInk Media.mimeType）。未知回退 application/octet-stream。</summary>
        public static string MimeForPath(string path)
        {
            switch (Path.GetExtension(path)?.ToLowerInvariant())
            {
                case ".png": return "image/png";
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".bmp": return "image/bmp";
                case ".svg": return "image/svg+xml";
                case ".webp": return "image/webp";
                case ".tif": case ".tiff": return "image/tiff";
                case ".mp3": return "audio/mpeg";
                case ".wav": return "audio/wav";
                case ".m4a": return "audio/mp4";
                case ".aac": return "audio/aac";
                case ".flac": return "audio/flac";
                case ".mp4": return "video/mp4";
                case ".mov": return "video/quicktime";
                case ".webm": return "video/webm";
                case ".avi": return "video/x-msvideo";
                case ".mkv": return "video/x-matroska";
                case ".wmv": return "video/x-ms-wmv";
                case ".flv": return "video/x-flv";
                case ".pdf": return "application/pdf";
                default: return "application/octet-stream";
            }
        }
    }
}
