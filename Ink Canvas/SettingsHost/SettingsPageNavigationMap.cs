using Ink_Canvas.Windows.SettingsViews.Pages;
using System;
using System.Collections.Generic;

namespace Ink_Canvas.SettingsHost
{
    public sealed class SettingsNavigationTarget
    {
        public SettingsNavigationTarget(string tag, string sectionKey)
        {
            Tag = tag;
            SectionKey = sectionKey;
        }

        public string Tag { get; }

        public string SectionKey { get; }
    }

    /// <summary>
    /// 将旧页面 tag 与搜索/深链接统一映射到合并后的设置页和页内 Tab。
    /// 页面 tag 仍作为稳定入口保留，实际展示由少数工作区页面承载。
    /// </summary>
    public static class SettingsPageNavigationMap
    {
        private static readonly Dictionary<string, SettingsNavigationTarget> Aliases =
            new Dictionary<string, SettingsNavigationTarget>(StringComparer.OrdinalIgnoreCase)
            {
                ["BoardToolbarPage"] = new SettingsNavigationTarget("ToolbarPage", "board"),
                ["ToolbarMenuPage"] = new SettingsNavigationTarget("ToolbarPage", "floating-menu"),
                ["BoardMenuPage"] = new SettingsNavigationTarget("ToolbarPage", "board-menu"),
                ["BoardAppearancePage"] = new SettingsNavigationTarget("ToolbarAppearancePage", "board"),
                ["FloatingBarThemePage"] = new SettingsNavigationTarget("ThemePage", "themes"),
                ["FloatingBarThemeMarketPage"] = new SettingsNavigationTarget("ThemePage", "market"),
                ["VideoBoothPage"] = new SettingsNavigationTarget("ToolbarPage", "booth"),
                ["VideoBoothComponentsPage"] = new SettingsNavigationTarget("ToolbarPage", "booth"),
                ["VideoBoothMenuPage"] = new SettingsNavigationTarget("ToolbarPage", "booth-menu"),
                ["VideoBoothAppearancePage"] = new SettingsNavigationTarget("ToolbarAppearancePage", "booth")
            };

        public static SettingsNavigationTarget Resolve(string requestedTag, string requestedSection = null)
        {
            if (string.IsNullOrWhiteSpace(requestedTag))
                return new SettingsNavigationTarget("HomePage", null);

            var tag = requestedTag.Trim();
            if (Aliases.TryGetValue(tag, out var alias))
            {
                return new SettingsNavigationTarget(
                    alias.Tag,
                    string.IsNullOrWhiteSpace(requestedSection) ? alias.SectionKey : requestedSection);
            }

            return new SettingsNavigationTarget(
                tag,
                string.IsNullOrWhiteSpace(requestedSection) ? GetDefaultSection(tag) : requestedSection);
        }

        public static string GetDefaultSection(string canonicalTag)
        {
            return (canonicalTag ?? string.Empty).ToLowerInvariant() switch
            {
                "toolbarpage" => "floating",
                "toolbarappearancepage" => "floating",
                "themepage" => "themes",
                _ => null
            };
        }

        /// <summary>
        /// 工作区页面由多个旧页面嵌入组成；搜索索引需要覆盖各 Tab 对应的页面类型。
        /// </summary>
        public static IReadOnlyList<(Type PageType, string SectionKey)> GetSearchPageTypes(string canonicalTag)
        {
            switch ((canonicalTag ?? string.Empty).ToLowerInvariant())
            {
                case "toolbarpage":
                    return new (Type, string)[]
                    {
                        (typeof(ToolbarPage), "floating"),
                        (typeof(BoardToolbarPage), "board"),
                        (typeof(VideoBoothMenuPage), "booth-menu")
                    };
                case "toolbarappearancepage":
                    return new (Type, string)[]
                    {
                        (typeof(ToolbarAppearancePage), "floating"),
                        (typeof(BoardAppearancePage), "board"),
                        (typeof(VideoBoothAppearancePage), "booth")
                    };
                case "themepage":
                    return new (Type, string)[]
                    {
                        (typeof(FloatingBarThemePage), "themes"),
                        (typeof(FloatingBarThemeMarketPage), "market")
                    };
                default:
                    return Array.Empty<(Type, string)>();
            }
        }
    }
}
