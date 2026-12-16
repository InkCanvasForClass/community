using System;
using System.Collections.Generic;
using Ink_Canvas.Properties;

namespace Ink_Canvas.SettingsHost
{
    /// <summary>
    /// 设置页标题的本地化查询。旧 iNKORE 壳把标题写在 SettingsWindow.xaml 的导航项里，
    /// 新壳与页面清单都需要这份映射，因此单独提取；资源 key 与旧壳逐条一致。
    /// 未登记的页面（隐藏页、插件页）回退到页面 tag。
    /// </summary>
    public static class SettingsPageTitles
    {
        private static readonly Dictionary<string, Func<string>> _titles =
            new Dictionary<string, Func<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["HomePage"] = () => NavStrings.Nav_Home,
                ["StartupPage"] = () => NavStrings.Nav_Startup,
                ["ClockPage"] = () => NavStrings.Nav_Clock,
                ["PrivacyPage"] = () => NavStrings.Nav_Privacy,
                ["SecurityPage"] = () => NavStrings.Settings_Nav_Security,
                ["AdvancedPage"] = () => NavStrings.Nav_Advanced,
                ["PerformancePage"] = () => NavStrings.Nav_Performance,
                ["WindowPage"] = () => NavStrings.Nav_Window,
                ["AppearancePage"] = () => ThemeStrings.Theme_GroupTitle,
                ["SidebarPage"] = () => NavStrings.Nav_Sidebar,
                ["HotkeyPage"] = () => NavStrings.Nav_Shortcuts,
                ["CanvasPage"] = () => NavStrings.Nav_CanvasSection,
                ["InputPage"] = () => "输入",
                ["PalmEraserPage"] = () => GestureStrings.Gesture_PalmEraserPageTitle,
                ["PalmEraserAdvancedPage"] = () => GestureStrings.Gesture_PalmAdvancedSettingsTitle,
                ["InkRecognitionPage"] = () => CanvasStrings.InkRecog_Title,
                ["PowerPointPage"] = () => PPTStrings.GroupTitle,
                ["UpdatePage"] = () => NotificationStrings.Type_Update,
                ["NotificationPage"] = () => NotificationStrings.SettingsTitle,
                ["AnnouncementCenterPage"] = () => AnnouncementStrings.CenterTitle,
                ["ExperimentalPage"] = () => AdvancedStrings.Experimental,
                ["StoragePage"] = () => StorageStrings.Storage_Title,
                ["BackupPage"] = () => StorageStrings.Backup_Title,
                ["CloudStoragePage"] = () => CloudStorageStrings.CloudStorage_Manage,
                ["ToolbarPage"] = () => NavStrings.Nav_ToolbarComponentsHub,
                ["ToolbarAppearancePage"] = () => NavStrings.Nav_ToolbarAppearanceHub,
                ["ToolbarMenuPage"] = () => NavStrings.Nav_ToolbarMenu,
                ["BoardToolbarPage"] = () => NavStrings.Nav_ToolbarTab_Board,
                ["BoardAppearancePage"] = () => NavStrings.Nav_ToolbarTab_Board,
                ["BoardMenuPage"] = () => NavStrings.Nav_BoardMenu,
                ["AutomationWorkflowPage"] = () => AutomationStrings.Automation_Title,
                ["RandomDrawPage"] = () => RandomStrings.Random_Title,
                ["HudPage"] = () => "HUD 设置",
                ["DebugPage"] = () => "Debug",
                ["FloatingBarThemePage"] = () => NavStrings.Nav_ToolbarTab_Themes,
                ["FloatingBarThemeMarketPage"] = () => NavStrings.Nav_ToolbarTab_Market,
                ["ThemePage"] = () => NavStrings.Nav_Theme,
                ["VideoBoothPage"] = () => NavStrings.Nav_VideoBooth,
                ["VideoBoothMenuPage"] = () => NavStrings.Nav_VideoBooth_Menu,
                ["VideoBoothAppearancePage"] = () => NavStrings.Nav_VideoBooth_Appearance,
                ["PluginPage"] = () => PluginStrings.Market_TabInstalled,
                ["PluginMarketplacePage"] = () => PluginStrings.Market_Title,
                ["Settings"] = () => NavStrings.Settings_Title,
                ["PluginSettingsPage"] = () => NavStrings.Nav_PluginSettings,
                ["FriendlyLinksPage"] = () => NavStrings.Nav_FriendlyLinks,
                ["AboutPage"] = () => NavStrings.Nav_AboutInkCanvas,
                ["WhiteboardTipsPage"] = () => NavStrings.Nav_General,
            };

        /// <summary>取页面标题；未登记时返回 tag 本身，保证导航项不会空白。</summary>
        public static string Get(string pageTag)
        {
            if (!string.IsNullOrEmpty(pageTag) && _titles.TryGetValue(pageTag, out var factory))
            {
                try
                {
                    var text = factory();
                    if (!string.IsNullOrEmpty(text)) return text;
                }
                catch
                {
                    // 资源缺失时回退到 tag，不影响导航。
                }
            }

            return pageTag;
        }
    }
}
