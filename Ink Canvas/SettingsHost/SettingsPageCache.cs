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
        private static readonly Dictionary<string, object> _pages = new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>当前缓存的页面实例数。</summary>
        public static int Count
        {
            get { lock (_pages) { return _pages.Count; } }
        }

        public static bool TryGet(string tag, out object page)
        {
            lock (_pages)
            {
                return _pages.TryGetValue(tag ?? string.Empty, out page);
            }
        }

        /// <summary>取出缓存实例，不存在则使用无参构造函数创建并登记。</summary>
        public static object GetOrCreate(string tag, Type pageType)
        {
            if (string.IsNullOrEmpty(tag)) throw new ArgumentException("tag 不能为空", nameof(tag));
            if (pageType == null) throw new ArgumentNullException(nameof(pageType));

            lock (_pages)
            {
                if (_pages.TryGetValue(tag, out var cached) && cached != null) return cached;

                var page = Activator.CreateInstance(pageType);
                _pages[tag] = page;
                return page;
            }
        }

        /// <summary>登记一个已创建的页面实例（预加载路径使用）。</summary>
        public static void Set(string tag, object page)
        {
            if (string.IsNullOrEmpty(tag)) throw new ArgumentException("tag 不能为空", nameof(tag));

            lock (_pages)
            {
                _pages[tag] = page;
            }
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

            lock (_pages)
            {
                _pages.Remove(tag);
            }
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
            lock (_pages)
            {
                _pages.Clear();
            }
        }
    }
}
