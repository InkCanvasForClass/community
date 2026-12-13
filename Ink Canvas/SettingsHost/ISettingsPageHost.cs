using System.Windows;

namespace Ink_Canvas.SettingsHost
{
    /// <summary>
    /// 设置页宿主契约。设置页只依赖该接口，不再直接引用具体设置窗口类型，
    /// 从而把"设置后端（页面清单、页面实例、导航语义）"与"设置窗口（具体壳）"解耦：
    /// iNKORE 壳与 HandyControls 壳可以并存，页面按契约逐个迁移。
    /// </summary>
    public interface ISettingsPageHost
    {
        /// <summary>承载设置页的窗口本体，用于设置 Owner/Topmost、订阅 Closed 等窗口级操作。</summary>
        Window HostWindow { get; }

        /// <summary>当前显示的页面 tag；未导航时为 null。</summary>
        string CurrentPageTag { get; }

        /// <summary>为 true 时跳过壳在 Loaded 中的默认导航（用于深链接直接打开指定页）。</summary>
        bool SuppressInitialNavigation { get; set; }

        /// <summary>
        /// 导航面板的"收起"状态。触摸校准、PPT 翻页预览等页面需要临时收起导航面板，
        /// 由壳负责映射到自己的导航控件。
        /// </summary>
        bool CompactNavigationEnabled { get; set; }

        /// <summary>导航到指定 tag 的页面。</summary>
        void NavigateToPage(string pageTag);

        /// <summary>
        /// 沿设置窗口的真实导航历史返回一页。没有可返回页面时返回 false。
        /// 页面返回按钮应优先使用该接口，避免重新导航破坏历史、选中项和导航栏状态。
        /// </summary>
        bool TryGoBack();

        /// <summary>在导航控件中选中指定 tag 的项（含展开父级、底部菜单）。</summary>
        void SelectNavigationItem(string pageTag);

        /// <summary>设置待应用的高亮 key，等页面 Loaded 后触发。</summary>
        void SetPendingHighlightKey(string key);

        /// <summary>滚动到指定设置项并临时高亮。</summary>
        void HighlightSetting(string settingKey);

        /// <summary>刷新浮动栏主题管理页（若存在）。</summary>
        void RefreshFloatingBarThemePage();

        /// <summary>重新应用主题（窗口级深浅色 + 背景材质）。</summary>
        void RefreshTheme();

        /// <summary>应用指定的窗口背景材质。</summary>
        void ApplyWindowBackdrop(string backdropName);

        /// <summary>刷新公告未读徽标。</summary>
        void UpdateAnnouncementUnreadBadge();

        /// <summary>刷新「更新」导航项徽标。</summary>
        void UpdateUpdateBadgeVisibility();

        /// <summary>构造指向某个设置项的深链接 URL。</summary>
        string BuildSettingsUri(string pageTag = null, string settingKey = null);
    }
}
