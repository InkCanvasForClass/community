using System;

namespace Ink_Canvas.SettingsHost
{
    /// <summary>
    /// 设置页描述。设置页面目录与具体设置窗口解耦：旧 iNKORE 壳与后续 HandyControls 壳读取同一份
    /// <see cref="SettingsPageRegistry"/> 清单，壳层只负责把这些描述渲染成导航项。
    /// </summary>
    public sealed class SettingsPageDescriptor
    {
        public SettingsPageDescriptor(string tag, Type pageType)
        {
            if (string.IsNullOrEmpty(tag)) throw new ArgumentException("设置页 tag 不能为空", nameof(tag));
            Tag = tag;
            PageType = pageType ?? throw new ArgumentNullException(nameof(pageType));
        }

        /// <summary>导航用的稳定 tag，同时也是 <c>icc://settings/&lt;tag&gt;</c> 深链接的路径段。</summary>
        public string Tag { get; }

        /// <summary>页面类型（WPF UserControl）。</summary>
        public Type PageType { get; }

        /// <summary>
        /// 导航项标题的资源 key。旧 iNKORE 壳的标题写在 SettingsWindow.xaml 里，故此处为 null；
        /// 由新壳在渲染导航项时使用，null 时以 <see cref="Tag"/> 兜底。
        /// </summary>
        public string TitleKey { get; init; }

        /// <summary>导航项图标（Segoe Fluent Icons 字形）。同样由新壳使用，null 表示壳自行决定或不显示图标。</summary>
        public string Glyph { get; init; }
    }
}
