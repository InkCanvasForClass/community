using System;
using System.Collections.Generic;

namespace Ink_Canvas.SettingsHost
{
    /// <summary>
    /// 设置页实例缓存（设置后端状态）。原先由 SettingsWindow 的私有字典持有，
    /// 提取为独立服务后，设置壳只负责导航与呈现，页面实例的生命周期由后端统一管理。
    /// 所有访问都发生在 UI 线程；内部仍加锁，避免诊断代码从其他线程读取计数时抛异常。
    /// </summary>
    public static class SettingsPageCache
    {
        public const int MaxCachedPages = 8;

        private static readonly Dictionary<string, LinkedListNode<(string Tag, object Page)>> _pages =
            new Dictionary<string, LinkedListNode<(string Tag, object Page)>>(StringComparer.Ordinal);
        private static readonly LinkedList<(string Tag, object Page)> _lru =
            new LinkedList<(string Tag, object Page)>();

        /// <summary>当前缓存的页面实例数。</summary>
        public static int Count
        {
            get { lock (_pages) { return _pages.Count; } }
        }

        public static bool TryGet(string tag, out object page)
        {
            lock (_pages)
            {
                if (_pages.TryGetValue(tag ?? string.Empty, out var node))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                    page = node.Value.Page;
                    return true;
                }
                page = null;
                return false;
            }
        }

        /// <summary>取出缓存实例，不存在则使用无参构造函数创建并登记（超出 LRU 上限时淘汰最久未访问页）。</summary>
        public static object GetOrCreate(string tag, Type pageType)
        {
            if (string.IsNullOrEmpty(tag)) throw new ArgumentException("tag 不能为空", nameof(tag));
            if (pageType == null) throw new ArgumentNullException(nameof(pageType));

            List<object> evicted = null;
            object result;
            lock (_pages)
            {
                if (_pages.TryGetValue(tag, out var node) && node.Value.Page != null)
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                    return node.Value.Page;
                }

                result = Activator.CreateInstance(pageType);
                evicted = InsertLocked(tag, result);
            }

            DetachEvicted(evicted);
            return result;
        }

        /// <summary>登记一个已创建的页面实例（预加载路径使用）。</summary>
        public static void Set(string tag, object page)
        {
            if (string.IsNullOrEmpty(tag)) throw new ArgumentException("tag 不能为空", nameof(tag));

            List<object> evicted;
            lock (_pages)
            {
                evicted = InsertLocked(tag, page);
            }
            DetachEvicted(evicted);
        }

        public static bool Contains(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return false;

            lock (_pages)
            {
                return _pages.ContainsKey(tag);
            }
        }

        public static void Remove(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return;

            object removed = null;
            lock (_pages)
            {
                if (_pages.TryGetValue(tag, out var node))
                {
                    _pages.Remove(tag);
                    _lru.Remove(node);
                    removed = node.Value.Page;
                }
            }
            DetachPage(removed);
        }

        /// <summary>已缓存页面的 tag 快照。</summary>
        public static IReadOnlyList<string> Tags
        {
            get
            {
                lock (_pages)
                {
                    return new List<string>(_pages.Keys);
                }
            }
        }

        /// <summary>清空缓存（设置窗口关闭时调用，与旧行为一致）。</summary>
        public static void Clear()
        {
            List<object> removed;
            lock (_pages)
            {
                removed = new List<object>(_pages.Count);
                foreach (var node in _lru)
                    removed.Add(node.Page);
                _pages.Clear();
                _lru.Clear();
            }
            DetachEvicted(removed);
        }

        private static List<object> InsertLocked(string tag, object page)
        {
            List<object> evicted = null;
            if (_pages.TryGetValue(tag, out var existing))
            {
                var oldPage = existing.Value.Page;
                _lru.Remove(existing);
                _pages.Remove(tag);
                if (!ReferenceEquals(oldPage, page) && oldPage != null)
                {
                    evicted ??= new List<object>();
                    evicted.Add(oldPage);
                }
            }

            var node = _lru.AddFirst((tag, page));
            _pages[tag] = node;

            while (_pages.Count > MaxCachedPages && _lru.Last != null)
            {
                var tail = _lru.Last;
                _lru.RemoveLast();
                _pages.Remove(tail.Value.Tag);
                if (tail.Value.Page != null)
                {
                    evicted ??= new List<object>();
                    evicted.Add(tail.Value.Page);
                }
            }
            return evicted;
        }

        private static void DetachEvicted(List<object> evicted)
        {
            if (evicted == null) return;
            foreach (var page in evicted)
                DetachPage(page);
        }

        private static void DetachPage(object page)
        {
            if (page is Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage settingsPage)
                settingsPage.DetachSharedTheme();
        }
    }
}
