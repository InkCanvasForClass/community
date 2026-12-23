using HandyControl.Themes;
using System.Windows;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 非主窗口迁移到 HandyControls 后统一使用它解析并应用深浅色，
    /// 不再经过 iNKORE 的 ThemeManager/ElementTheme。
    /// </summary>
    public static class HandyThemeHelper
    {
        public static bool ResolveIsDark(Settings settings)
        {
            var theme = settings?.Appearance?.Theme ?? 2;
            if (theme == 0) return false;
            if (theme == 1) return true;
            return !ThemeHelper.IsSystemThemeLight();
        }

        public static void Apply(Settings settings)
        {
            var isDark = ResolveIsDark(settings);
            ThemeManager.Current.ApplicationTheme = isDark
                ? ApplicationTheme.Dark
                : ApplicationTheme.Light;
        }

        public static bool ApplyToWindow(FrameworkElement element, Settings settings)
        {
            var isDark = ResolveIsDark(settings);
            Apply(settings);
            if (element != null)
            {
                ThemeManager.SetRequestedTheme(
                    element,
                    isDark ? ElementTheme.Dark : ElementTheme.Light);
            }
            return isDark;
        }
    }
}
