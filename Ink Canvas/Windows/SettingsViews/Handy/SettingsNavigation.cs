using System.Collections.Generic;
using Ink_Canvas.Properties;
using Ink_Canvas.SettingsHost;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>导航项：一个设置页。</summary>
    internal sealed class SettingsNavEntry
    {
        public SettingsNavEntry(string tag, string icon)
        {
            Tag = tag;
            Icon = icon;
        }

        public string Tag { get; }

        public string Icon { get; }

        public string Title => SettingsPageTitles.Get(Tag);
    }

    /// <summary>导航分节：文字标题 + 若干扁平页面项。</summary>
    internal sealed class SettingsNavGroup
    {
        public SettingsNavGroup(string title, string icon)
        {
            Title = title;
            Icon = icon;
        }

        public string Title { get; }

        public string Icon { get; }

        public List<SettingsNavEntry> Entries { get; } = new List<SettingsNavEntry>();

        public SettingsNavGroup Add(string tag, string icon)
        {
            Entries.Add(new SettingsNavEntry(tag, icon));
            return this;
        }
    }

    /// <summary>
    /// 新壳的导航结构。页面顺序与旧 iNKORE 壳（SettingsWindow.xaml 的 NavigationView）对齐，
    /// 页面标题来自 <see cref="SettingsPageTitles"/>，因此与旧壳共用同一份本地化资源。
    /// </summary>
    internal static class SettingsNavigation
    {
        public static List<object> CreateDefault()
        {
            return new List<object>
            {
                new SettingsNavEntry("HomePage", SettingsIcons.Home),

                new SettingsNavGroup(NavStrings.Nav_General, SettingsIcons.Settings)
                    .Add("StartupPage", SettingsIcons.Play)
                    .Add("ClockPage", SettingsIcons.Clock)
                    .Add("PrivacyPage", SettingsIcons.Lock)
                    .Add("SecurityPage", SettingsIcons.Shield)
                    .Add("AdvancedPage", SettingsIcons.Repair)
                    .Add("PerformancePage", SettingsIcons.Speed),

                new SettingsNavGroup(NavStrings.Nav_MainInterface, SettingsIcons.Window)
                    .Add("WindowPage", SettingsIcons.Window)
                    .Add("AppearancePage", SettingsIcons.Palette)
                    .Add("SidebarPage", SettingsIcons.Layout)
                    .Add("HotkeyPage", SettingsIcons.Keyboard),

                new SettingsNavGroup(NavStrings.Nav_CanvasSection, SettingsIcons.Edit)
                    .Add("CanvasPage", SettingsIcons.Edit)
                    .Add("InputPage", SettingsIcons.PointerHand)
                    .Add("PalmEraserPage", SettingsIcons.EraseTool)
                    .Add("InkRecognitionPage", SettingsIcons.Library),

                new SettingsNavEntry("PowerPointPage", SettingsIcons.Slideshow),
                new SettingsNavEntry("UpdatePage", SettingsIcons.Refresh),

                new SettingsNavGroup(NotificationStrings.DefaultTitle, SettingsIcons.Ringer)
                    .Add("NotificationPage", SettingsIcons.Ringer)
                    .Add("AnnouncementCenterPage", SettingsIcons.Megaphone),

                new SettingsNavEntry("ExperimentalPage", SettingsIcons.Beaker),

                new SettingsNavGroup(StorageStrings.Storage_NavTitle, SettingsIcons.Folder)
                    .Add("StoragePage", SettingsIcons.Folder)
                    .Add("BackupPage", SettingsIcons.Save)
                    .Add("CloudStoragePage", SettingsIcons.Cloud),

                new SettingsNavGroup(NavStrings.Nav_Toolbar, SettingsIcons.Toolbar)
                    .Add("ToolbarPage", SettingsIcons.Toolbar)
                    .Add("ToolbarAppearancePage", SettingsIcons.Palette)
                    .Add("ToolbarMenuPage", SettingsIcons.More),

                new SettingsNavGroup(NavStrings.Nav_Board, SettingsIcons.Edit)
                    .Add("BoardToolbarPage", SettingsIcons.Toolbar)
                    .Add("BoardAppearancePage", SettingsIcons.Palette)
                    .Add("BoardMenuPage", SettingsIcons.More),

                new SettingsNavEntry("AutomationWorkflowPage", SettingsIcons.Automation),
                new SettingsNavEntry("RandomDrawPage", SettingsIcons.Dice),
                new SettingsNavEntry("DebugPage", SettingsIcons.Bug),

                new SettingsNavGroup(NavStrings.Nav_FloatingBarSection, SettingsIcons.Palette)
                    .Add("FloatingBarThemePage", SettingsIcons.Palette)
                    .Add("FloatingBarThemeMarketPage", SettingsIcons.Shop),

                new SettingsNavGroup(NavStrings.Nav_Plugins, SettingsIcons.Plugin)
                    .Add("PluginPage", SettingsIcons.Plugin)
                    .Add("PluginMarketplacePage", SettingsIcons.Shop),

                new SettingsNavEntry("FriendlyLinksPage", SettingsIcons.Link),
                new SettingsNavEntry("AboutPage", SettingsIcons.Info),
            };
        }
    }
}
