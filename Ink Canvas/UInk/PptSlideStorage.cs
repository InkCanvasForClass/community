using System;
using System.Collections.Generic;
using System.IO;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Ink;
using InkCanvasPPTAgent.Contracts;

namespace Ink_Canvas.UInk
{
    // 有 ID 时位置不参与身份比较，旧 Agent / WPS 只使用位置。
    internal readonly record struct PptPageKey(int Position, int? SlideId)
    {
        internal static PptPageKey At(int position, int? id) =>
            id > 0 ? new PptPageKey(0, id) : new PptPageKey(position, null);
    }

    internal sealed class PptSlideMap
    {
        private readonly Dictionary<int, int> _indices = new();
        private readonly int[] _ids;
        internal PptSlideMap(int[] ids)
        {
            _ids = ids == null ? Array.Empty<int>() : (int[])ids.Clone();
            for (int i = 0; i < _ids.Length; i++)
                if (_ids[i] > 0) _indices[_ids[i]] = i + 1;
        }

        internal static PptSlideMap FromAgent(PPTState state) => new PptSlideMap(state.SlideIds);

        internal bool Complete => Count > 0 && _indices.Count == Count;

        internal bool AgreesWith(PptSlideMap confirmed)
        {
            if (Count != confirmed.Count) return false;
            foreach (var pair in _indices)
                if (confirmed.Resolve(pair.Key) != pair.Value) return false;
            return true;
        }

        internal PptPageKey Key(int position) => PptPageKey.At(position,
            position > 0 && position <= _ids.Length ? _ids[position - 1] : null);
        internal int? Resolve(int id) => _indices.TryGetValue(id, out int position) ? position : null;
        internal int Count => _ids.Length;

        internal static UInkCanvas CaptureCanvas(string workspace, string device, string guid,
            PptPageKey key, int position, int slideCount)
        {
            var canvas = UInkIccMapper.BuildPptCanvas(workspace, device, guid, (uint)(position - 1), key.SlideId);
            if (position > slideCount) canvas.PageState = 1;
            return canvas;
        }

        // CANVAS-11：正常页按放映当前顺序输出，已消失但仍有内容的 ID 单独保留。
        internal List<PptPageKey> CaptureOrder(int count, IEnumerable<PptPageKey> occupied,
            Func<int, PptPageKey> pageKey = null)
        {
            var pages = new List<PptPageKey>(count);
            for (int i = 1; i <= count; i++) pages.Add(pageKey == null ? Key(i) : pageKey(i));
            var seen = pages.ToHashSet();
            foreach (var key in occupied)
                if (seen.Add(key)) pages.Add(key);
            return pages;
        }
    }

    internal interface IPptSlideStorage
    {
        byte[] Read(PptPageKey key);
        void Write(PptPageKey key, byte[] ink);
        void Clear();
    }

    internal sealed class PptSlideStorage : ReadOnlyDictionary<PptPageKey, MemoryStream>, IPptSlideStorage
    {
        private readonly Dictionary<PptPageKey, MemoryStream> _streams;
        internal PptSlideStorage() : this(new Dictionary<PptPageKey, MemoryStream>()) { }
        private PptSlideStorage(Dictionary<PptPageKey, MemoryStream> streams) : base(streams) => _streams = streams;

        public byte[] Read(PptPageKey key)
        {
            lock (_streams) return _streams.GetValueOrDefault(key)?.GetBuffer();
        }

        public void Write(PptPageKey key, byte[] ink)
        {
            lock (_streams)
            {
                if (_streams.TryGetValue(key, out var old)) old.Dispose();
                // 只发布完整 ISF 数组，读取方可在锁外解码，内存统计仍可枚举原始流。
                _streams[key] = new MemoryStream(ink, 0, ink.Length, false, true);
            }
        }

        public void Clear()
        {
            lock (_streams)
            {
                foreach (var stream in _streams.Values) stream.Dispose();
                _streams.Clear();
            }
        }

        internal PptPageKey[] InkedKeys()
        {
            lock (_streams) return _streams.Where(pair => pair.Value.Length > 0).Select(pair => pair.Key).ToArray();
        }

        internal static byte[] Encode(StrokeCollection strokes)
        {
            if (strokes.Count == 0) return Array.Empty<byte>();
            using var stream = new MemoryStream();
            strokes.Save(stream);
            return stream.ToArray();
        }

        internal static StrokeCollection Decode(byte[] ink)
        {
            if (ink == null || ink.Length == 0) return new StrokeCollection();
            using var stream = new MemoryStream(ink, false);
            return new StrokeCollection(stream);
        }
    }
}
