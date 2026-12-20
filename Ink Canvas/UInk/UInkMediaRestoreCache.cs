using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace Ink_Canvas.UInk
{
    internal sealed class UInkMediaRestoreCache : IDisposable
    {
        // P6 的持久缓存回收入口使用同一个目录名；本阶段只清理会话的提取目录。
        internal const string CacheDirectoryName = "UInk Media";
        private readonly ConcurrentDictionary<string, (WeakReference<BitmapSource> BitmapRef, UInkBitmapFileStamp Stamp)> bitmaps = new(StringComparer.Ordinal);
        private bool missingNoticeTaken, layoutNoticeTaken;
        private long remainingBitmapPixels = 64L * 1024 * 1024;

        private readonly UInkExtraArchive archive;
        private readonly string extractDir, cacheDir;
        private readonly Dictionary<string, (string File, byte[] Header, string Hash, long Length)> extracted = new(StringComparer.Ordinal);
        private readonly HashSet<string> verified = new(StringComparer.Ordinal);

        internal UInkMediaRestoreCache(UInkExtraArchive archive, string extractDir, string cacheDir)
        {
            this.archive = archive;
            this.extractDir = extractDir;
            this.cacheDir = cacheDir;
        }

        private int references = 1;
        private bool ownsArchive;

        internal static UInkMediaRestoreCache Open(string mainPath, string cacheDir)
        {
            string path = mainPath + ".extra";
            if (!File.Exists(path)) return new UInkMediaRestoreCache(null, null, cacheDir);
            return FromStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), cacheDir);
        }

        internal static UInkMediaRestoreCache FromStream(FileStream stream, string cacheDir)
        {
            if (stream == null) return new UInkMediaRestoreCache(null, null, cacheDir);
            UInkExtraArchive archive = null;
            try
            {
                archive = new UInkExtraArchive(stream);
                string temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                    "UInkOpen_" + Guid.NewGuid().ToString("N"))).FullName;
                return new UInkMediaRestoreCache(archive, temp, cacheDir) { ownsArchive = true };
            }
            catch
            {
                archive?.Dispose();
                throw;
            }
        }

        // 离页快照可能仍在后台读取同一资源包，最后一个持有者负责关闭与清理。
        internal UInkMediaRestoreCache Retain()
        {
            System.Threading.Interlocked.Increment(ref references);
            return this;
        }

        public void Dispose()
        {
            if (System.Threading.Interlocked.Decrement(ref references) != 0 || !ownsArchive) return;
            archive?.Dispose();
            try { if (extractDir != null) Directory.Delete(extractDir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal string GetVerifiedPath(string entryPath, string mime)
        {
            // ICC 无 SVG 解码器。EXTRA-9/11：标为不可用，无需提取或预检内容。
            if (UInkMediaMapper.IsSvg(mime)) return null;
            lock (extracted) return ExtractVerified(entryPath, mime);
        }

        internal BitmapSource GetBitmap(string verifiedPath)
        {
            lock (extracted)
            {
                if (bitmaps.TryGetValue(verifiedPath, out var prepared))
                {
                    if (prepared.BitmapRef == null)
                        return null;
                    if (prepared.BitmapRef.TryGetTarget(out var live))
                        return live;
                }

                // EXTRA-7：同一会话的独立位图共同消耗解码预算，异常也记一次；仅保留弱引用以免删除后钉住位图。
                bitmaps[verifiedPath] = default;
                using var input = File.OpenRead(verifiedPath);
                var stamp = UInkBitmapFileStamp.Read(input);
                var bitmap = UInkMediaMapper.DecodeBitmap(input, remainingBitmapPixels);
                bitmaps[verifiedPath] = (new WeakReference<BitmapSource>(bitmap), stamp);
                remainingBitmapPixels -= (long)bitmap.PixelWidth * bitmap.PixelHeight;
                return bitmap;
            }
        }

        // 供 UI 取已冻结结果，避免等待另存或下一页持有的提取锁。
        internal BitmapSource GetPreparedBitmap(string verifiedPath, out UInkBitmapFileStamp stamp)
        {
            if (bitmaps.TryGetValue(verifiedPath, out var prepared)
                && prepared.BitmapRef != null
                && prepared.BitmapRef.TryGetTarget(out var live))
            {
                stamp = prepared.Stamp;
                return live;
            }
            stamp = default;
            return null;
        }

        internal bool TryTakeMissingNotice()
        {
            if (missingNoticeTaken) return false;
            missingNoticeTaken = true;
            return true;
        }

        internal bool TryTakeLayoutNotice()
        {
            if (layoutNoticeTaken) return false;
            layoutNoticeTaken = true;
            return true;
        }

        private string ExtractVerified(string entryPath, string mime)
        {
            string key = UInkExtraArchive.NormalizeEntryPath(entryPath);
            string extension = CanonicalExtension(mime);
            if (key == null || extension == null || archive == null || extractDir == null) return null;
            if (!extracted.TryGetValue(key, out var entry))
            {
                // EXTRA-7/8：同一打开会话中，规范化条目只提取一次，失败的条目也记住。
                extracted.Add(key, default);
                string temp = Path.Combine(extractDir, Guid.NewGuid().ToString("N"));
                if (!archive.TryExtractEntry(key, temp)) return null;
                using var input = new BinaryReader(File.OpenRead(temp));
                byte[] header = input.ReadBytes(4096);
                input.BaseStream.Position = 0;
                entry = (temp, header, Hash(input.BaseStream), input.BaseStream.Length);
                extracted[key] = entry;
            }

            if (entry.File == null || !UInkExtraArchive.IsMimeConsistent(mime, entry.Header)) return null;
            string cached = Path.Combine(cacheDir, entry.Hash + extension);
            if (verified.Contains(cached)) return cached;

            Directory.CreateDirectory(cacheDir);
            // EXTRA-10/17：缓存命中也核对字节，确保控件收到的文件与此次嗅探的内容一致。
            if (!HasHash(cached, entry.Hash, entry.Length))
            {
                string staging = cached + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(entry.File, staging);
                    File.Move(staging, cached, true);
                }
                finally { if (File.Exists(staging)) File.Delete(staging); }
            }
            verified.Add(cached);
            return cached;
        }

        private static bool HasHash(string path, string expected, long length)
        {
            try
            {
                using var input = File.OpenRead(path);
                return input.Length == length && Hash(input) == expected;
            }
            catch (FileNotFoundException) { return false; }
        }

        private static string Hash(Stream input)
        {
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(input)).ToLowerInvariant();
        }

        internal static string CanonicalExtension(string mime) => mime?.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/gif" => ".gif",
            "image/bmp" => ".bmp",
            "image/webp" => ".webp",
            "image/tiff" => ".tif",
            "application/pdf" => ".pdf",
            "audio/mpeg" => ".mp3",
            "audio/wav" => ".wav",
            "audio/mp4" => ".m4a",
            "audio/aac" => ".aac",
            "audio/flac" => ".flac",
            "video/mp4" => ".mp4",
            "video/quicktime" => ".mov",
            "video/webm" => ".webm",
            "video/x-msvideo" => ".avi",
            "video/x-matroska" => ".mkv",
            "video/x-ms-wmv" => ".wmv",
            "video/x-flv" => ".flv",
            _ => null
        };
    }
}
