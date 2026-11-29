using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Ink_Canvas.UInk
{
    internal readonly record struct UInkBitmapFileStamp(long Length, DateTime LastWriteUtc)
    {
        internal static UInkBitmapFileStamp Read(FileStream file) => new(file.Length, File.GetLastWriteTimeUtc(file.Name));
    }

    internal sealed class UInkMediaWorkSet : IDisposable
    {
        private sealed record StagedFile(string File, byte[] Header, string HashPath);

        private readonly Dictionary<string, (StagedFile Copy, UInkBitmapFileStamp Stamp)> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, StagedFile> _stagedByHash = new(StringComparer.Ordinal);
        private readonly Dictionary<(string File, string Mime), string> _fileEntries = new();
        private readonly Dictionary<BitmapSource, string> _bitmaps = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<string> _entries = new(StringComparer.Ordinal);
        private string _directory;
        private int _serial;
        private byte[] _copyBuffer;
        private long _bytes;
        private long _stagedBytes;

        internal readonly List<(string EntryPath, string SourceFile)> Resources = new();

        internal string Add(string source, BitmapSource bitmap, string mime, UInkBitmapFileStamp? expectedStamp = null)
        {
            if (UInkMediaMapper.IsSvg(mime)) return null;
            string ext = UInkMediaRestoreCache.CanonicalExtension(mime);
            if (ext == null || (source == null && (bitmap == null || ext != ".png"))) return null;
            if (source == null && _bitmaps.TryGetValue(bitmap, out var cached)) return cached;
            _directory ??= Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "UInkSave_" + Guid.NewGuid().ToString("N"))).FullName;

            string staged, entry;
            var sourceKey = (source?.ToUpperInvariant(), mime.ToLowerInvariant());
            if (source != null)
            {
                if (!_files.TryGetValue(source, out var stagedSource))
                {
                    var stagedFile = StageSource(source, out var stamp);
                    stagedSource = (stagedFile, stamp);
                    _files.Add(source, stagedSource);
                }
                var copy = stagedSource.Copy;
                // EXTRA-10：先嗅探同一份暂存副本，再核对加载时的指纹或冻结像素。
                if (copy == null || !UInkExtraArchive.IsMimeConsistent(mime, copy.Header)) return null;
                if (bitmap != null && (expectedStamp.HasValue
                    ? expectedStamp.Value != stagedSource.Stamp : !MatchesBitmapCached(source, stagedSource.Stamp, copy.File, bitmap)))
                    return null;
                if (_fileEntries.TryGetValue(sourceKey, out var entryPath)) return entryPath;
                staged = copy.File;
                entry = Path.ChangeExtension(copy.HashPath, ext);
            }
            else
            {
                if ((long)bitmap.PixelWidth * bitmap.PixelHeight > UInkMediaMapper.MaxBitmapPixels) return null;
                staged = NewStagePath();
                using (var output = File.Create(staged)) UInkMediaMapper.EncodePng(bitmap, output);
                entry = UInkExtraArchive.ContentHashPath(staged, ext);
            }

            long length = new FileInfo(staged).Length;
            if (!_entries.Contains(entry))
            {
                if (length > UInkExtraArchive.MaxSingleEntryBytes ||
                    length > UInkExtraArchive.MaxTotalBytes - _bytes || _entries.Count >= UInkExtraArchive.MaxEntries)
                {
                    if (source == null) File.Delete(staged);
                    return null;
                }
                _entries.Add(entry);
                _bytes += length;
                Resources.Add((entry, staged));
            }
            else if (source == null) File.Delete(staged);

            if (source == null) _bitmaps.Add(bitmap, entry);
            else _fileEntries[sourceKey] = entry;
            return entry;
        }

        // 已核验通过的显示位图记住源路径与文件指纹；指纹不变时后续保存不再整图解码。
        private static readonly ConditionalWeakTable<BitmapSource, Tuple<string, UInkBitmapFileStamp>> VerifiedBitmaps = new();

        private static bool MatchesBitmapCached(string source, UInkBitmapFileStamp stamp, string staged, BitmapSource displayed)
        {
            if (VerifiedBitmaps.TryGetValue(displayed, out var verified) &&
                string.Equals(verified.Item1, source, StringComparison.OrdinalIgnoreCase) && verified.Item2 == stamp)
                return true;
            if (!MatchesBitmap(staged, displayed)) return false;
            VerifiedBitmaps.AddOrUpdate(displayed, Tuple.Create(source, stamp));
            return true;
        }

        private static bool MatchesBitmap(string staged, BitmapSource displayed)
        {
            // 普通图片入口未记录加载指纹。只在后台比较暂存副本与冻结位图，无法确认时交给 PNG 路径。
            try
            {
                var decoded = UInkMediaMapper.DecodeBitmap(staged);
                if (decoded.PixelWidth != displayed.PixelWidth || decoded.PixelHeight != displayed.PixelHeight ||
                    decoded.DpiX != displayed.DpiX || decoded.DpiY != displayed.DpiY ||
                    decoded.Format != displayed.Format || decoded.Palette != null || displayed.Palette != null)
                    return false;

                int stride = (decoded.PixelWidth * decoded.Format.BitsPerPixel + 7) / 8;
                var expected = new byte[stride];
                var actual = new byte[stride];
                for (int row = 0; row < decoded.PixelHeight; row++)
                {
                    var area = new Int32Rect(0, row, decoded.PixelWidth, 1);
                    displayed.CopyPixels(area, expected, stride, 0);
                    decoded.CopyPixels(area, actual, stride, 0);
                    if (!expected.AsSpan().SequenceEqual(actual)) return false;
                }
                return true;
            }
            catch (Exception ex) when (UInkMediaMapper.IsResourceFailure(ex))
            {
                return false;
            }
        }

        private string NewStagePath() => Path.Combine(_directory, (++_serial).ToString());

        private StagedFile StageSource(string source, out UInkBitmapFileStamp stamp)
        {
            stamp = default;
            string staged = NewStagePath();
            bool keep = false;
            try
            {
                // EXTRA-17：只打开原文件一次，嗅探、哈希与 ZIP 都读取同一份工作副本。
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
                const long limit = UInkExtraArchive.MaxSingleEntryBytes;
                stamp = UInkBitmapFileStamp.Read(input);
                if (stamp.Length > limit) return default;
                using (var output = File.Create(staged))
                {
                    _copyBuffer ??= new byte[64 * 1024];
                    int count;
                    while ((count = input.Read(_copyBuffer, 0, _copyBuffer.Length)) != 0)
                    {
                        if (count > limit - output.Length) return default;
                        output.Write(_copyBuffer, 0, count);
                    }
                }

                string hashPath = UInkExtraArchive.ContentHashPath(staged, ".bin");
                if (_stagedByHash.TryGetValue(hashPath, out var existing)) return existing;
                using var reader = new BinaryReader(File.OpenRead(staged));
                long length = reader.BaseStream.Length;
                if (length > UInkExtraArchive.MaxTotalBytes - _stagedBytes) return null;
                var copy = new StagedFile(staged, reader.ReadBytes(4096), hashPath);
                _stagedByHash.Add(hashPath, copy);
                _stagedBytes += length;
                keep = true;
                return copy;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return default;
            }
            finally
            {
                if (!keep && File.Exists(staged)) File.Delete(staged);
            }
        }

        public void Dispose()
        {
            if (_directory == null) return;
            try { Directory.Delete(_directory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
