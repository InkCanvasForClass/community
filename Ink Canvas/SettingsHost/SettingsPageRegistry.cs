using System;
using System.Collections.Generic;
using Ink_Canvas.Windows.SettingsViews.Pages;

namespace Ink_Canvas.SettingsHost
{
    /// <summary>
    /// 内置设置页目录。原先硬编码在 SettingsWindow 的私有字典里，现提取为独立的后端清单，
    /// 设置窗口只负责把 tag 映射为导航项，不再持有页面清单本身。
    /// </summary>
    public static class SettingsPageRegistry
    {
        private static readonly SettingsPageDescriptor[] _builtIn =
        {
            new SettingsPageDescriptor("HomePage", typeof(HomePage)),
            new SettingsPageDescriptor("StartupPage", typeof(StartupPage)),
            new SettingsPageDescriptor("ClockPage", typeof(ClockPage)),
            new SettingsPageDescriptor("PrivacyPage", typeof(PrivacyPage)),
            new SettingsPageDescriptor("SecurityPage", typeof(SecurityPage)),
            new SettingsPageDescriptor("WindowPage", typeof(WindowPage)),
            new SettingsPageDescriptor("AppearancePage", typeof(AppearancePage)),
            new SettingsPageDescriptor("SidebarPage", typeof(SidebarPage)),
            new SettingsPageDescriptor("HotkeyPage", typeof(HotkeyPage)),
            new SettingsPageDescriptor("ToolbarPage", typeof(ToolbarPage)),
            new SettingsPageDescriptor("ToolbarAppearancePage", typeof(ToolbarAppearancePage)),
            new SettingsPageDescriptor("ThemePage", typeof(ThemePage)),
            new SettingsPageDescriptor("FloatingBarThemePage", typeof(FloatingBarThemePage)),
            new SettingsPageDescriptor("FloatingBarThemeMarketPage", typeof(FloatingBarThemeMarketPage)),
            new SettingsPageDescriptor("BoardToolbarPage", typeof(BoardToolbarPage)),
            new SettingsPageDescriptor("BoardAppearancePage", typeof(BoardAppearancePage)),
            new SettingsPageDescriptor("VideoBoothMenuPage", typeof(VideoBoothMenuPage)),
            new SettingsPageDescriptor("VideoBoothAppearancePage", typeof(VideoBoothAppearancePage)),
            new SettingsPageDescriptor("WhiteboardTipsPage", typeof(WhiteboardTipsPage)),
            new SettingsPageDescriptor("UpdatePage", typeof(UpdatePage)),
            new SettingsPageDescriptor("NotificationPage", typeof(NotificationPage)),
            new SettingsPageDescriptor("AnnouncementCenterPage", typeof(AnnouncementCenterPage)),
            new SettingsPageDescriptor("ExperimentalPage", typeof(ExperimentalPage)),
            new SettingsPageDescriptor("AdvancedPage", typeof(AdvancedPage)),
            new SettingsPageDescriptor("StoragePage", typeof(StoragePage)),
            new SettingsPageDescriptor("BackupPage", typeof(BackupPage)),
            new SettingsPageDescriptor("CloudStoragePage", typeof(CloudStoragePage)),
            new SettingsPageDescriptor("AutomationWorkflowPage", typeof(AutomationWorkflowPage)),
            new SettingsPageDescriptor("PowerPointPage", typeof(PowerPointPage)),
            new SettingsPageDescriptor("RandomDrawPage", typeof(RandomDrawPage)),
            new SettingsPageDescriptor("CanvasPage", typeof(CanvasPage)),
            new SettingsPageDescriptor("InputPage", typeof(InputPage)),
            new SettingsPageDescriptor("PalmEraserPage", typeof(PalmEraserPage)),
            new SettingsPageDescriptor("PalmEraserAdvancedPage", typeof(PalmEraserAdvancedPage)),
            new SettingsPageDescriptor("InkRecognitionPage", typeof(InkRecognitionPage)),
            new SettingsPageDescriptor("PerformancePage", typeof(PerformancePage)),
            new SettingsPageDescriptor("HudPage", typeof(HudPage)),
            new SettingsPageDescriptor("DebugPage", typeof(DebugPage)),
            new SettingsPageDescriptor("FriendlyLinksPage", typeof(FriendlyLinksPage)),
            new SettingsPageDescriptor("AboutPage", typeof(AboutPage)),
            new SettingsPageDescriptor("Settings", typeof(SettingsPage)),
            new SettingsPageDescriptor("PluginPage", typeof(PluginPage)),
            new SettingsPageDescriptor("PluginSettingsPage", typeof(PluginSettingsPage)),
            new SettingsPageDescriptor("PluginMarketplacePage", typeof(PluginMarketplacePage)),
            new SettingsPageDescriptor("PPTPageFlipPreviewPage", typeof(PPTPageFlipPreviewPage)),
            new SettingsPageDescriptor("TouchCalibrationPage", typeof(TouchCalibrationPage))
        };

        private static readonly Dictionary<string, SettingsPageDescriptor> _byTag = BuildIndex();

        /// <summary>内置页面（不含插件动态注册的页面），顺序与旧壳的导航顺序一致。</summary>
        public static IReadOnlyList<SettingsPageDescriptor> BuiltInPages => _builtIn;

        /// <summary>按 tag 查找内置页面描述。</summary>
        public static bool TryGet(string tag, out SettingsPageDescriptor descriptor)
        {
            if (string.IsNullOrEmpty(tag))
            {
                descriptor = null;
                return false;
            }

            return _byTag.TryGetValue(tag, out descriptor);
        }

        /// <summary>按 tag 查找页面类型。插件页面的 tag 不在此目录内，由设置窗口自行登记。</summary>
        public static bool TryGetPageType(string tag, out Type pageType)
        {
            if (TryGet(tag, out var descriptor))
            {
                pageType = descriptor.PageType;
                return true;
            }

            pageType = null;
            return false;
        }

        /// <summary>按页面类型反查 tag（同一类型只登记一次）。</summary>
        public static string GetTag(Type pageType)
        {
            if (pageType == null) return null;
            foreach (var descriptor in _builtIn)
            {
                if (descriptor.PageType == pageType) return descriptor.Tag;
            }

            return null;
        }

        /// <summary>生成 tag → 页面类型的可变副本，供设置窗口在其上追加插件页面。</summary>
        public static Dictionary<string, Type> CreatePageTypeMap()
        {
            var map = new Dictionary<string, Type>(_builtIn.Length, StringComparer.Ordinal);
            foreach (var descriptor in _builtIn)
            {
                map[descriptor.Tag] = descriptor.PageType;
            }

            return map;
        }

        private static Dictionary<string, SettingsPageDescriptor> BuildIndex()
        {
            var index = new Dictionary<string, SettingsPageDescriptor>(_builtIn.Length, StringComparer.Ordinal);
            foreach (var descriptor in _builtIn)
            {
                index[descriptor.Tag] = descriptor;
            }

            return index;
        }
    }
}
