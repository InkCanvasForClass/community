using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using HandyControl.Tools;

namespace Ink_Canvas.Windows
{
    /// <summary>OOBE 窗口统一使用 HandyControls 的 WindowWin10 外观，并去掉系统标题栏颜色。</summary>
    internal static class OobeWindowChrome
    {
        private const int DwmwaCaptionColor = 35;
        private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>在加载 XAML 前把 HandyControls 的应用主题对齐到用户设置，避免首帧闪成浅色。</summary>
        public static void ApplyApplicationTheme()
        {
            try
            {
                HandyControl.Themes.ThemeManager.Current.ApplicationTheme = ResolveIsDark()
                    ? HandyControl.Themes.ApplicationTheme.Dark
                    : HandyControl.Themes.ApplicationTheme.Light;
            }
            catch
            {
                // 主题服务尚未就绪时交给窗口级 RequestedTheme 兜底。
            }
        }

        public static void Apply(HandyControl.Controls.Window window)
        {
            if (window == null) return;

            var isDark = ResolveIsDark();
            ApplyApplicationTheme();

            try
            {
                HandyControl.Themes.ThemeManager.SetRequestedTheme(
                    window,
                    isDark ? HandyControl.Themes.ElementTheme.Dark : HandyControl.Themes.ElementTheme.Light);
            }
            catch
            {
                // 个别控件树尚未挂到窗口时忽略，ApplySkin 之后还会再设一次。
            }

            if (window.Style == null && window.TryFindResource("WindowWin10") is Style style)
            {
                window.Style = style;
            }

            window.WindowStyle = WindowStyle.None;

            var chrome = WindowChrome.GetWindowChrome(window);
            if (chrome == null)
            {
                chrome = new WindowChrome();
                WindowChrome.SetWindowChrome(window, chrome);
            }

            chrome.CaptionHeight = window.NonClientAreaHeight;
            chrome.GlassFrameThickness = new Thickness(-1);
            chrome.ResizeBorderThickness = new Thickness(6);

            ApplyDwmDarkMode(window, isDark);
            ApplyCaptionColor(window);
            ApplyBackdrop(window, "None");
        }

        public static void ApplyBackdrop(HandyControl.Controls.Window window, string backdropName)
        {
            if (window == null) return;

            BackdropType type;
            switch ((backdropName ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "mica": type = BackdropType.Mica; break;
                case "acrylic":
                case "acrylic10":
                case "acrylic11":
                case "transient": type = BackdropType.Acrylic; break;
                case "tabbed": type = BackdropType.Tabbed; break;
                default: type = BackdropType.Disable; break;
            }

            var isDark = ResolveIsDark();
            bool applied;
            try
            {
                // Win11 走 DWM 系统背景；Win10 没有 Mica，统一降级为亚克力。
                applied = Ink_Canvas.Helpers.WindowBackdropHelper.TryApplyBackdrop(window, type, isDark);
            }
            catch
            {
                applied = false;
            }

            var regionBrush = window.TryFindResource("RegionBrush") as Brush;
            window.Background = applied ? Brushes.Transparent : regionBrush;
            window.NonClientAreaBackground = applied ? Brushes.Transparent : regionBrush;

            ApplyDwmDarkMode(window, isDark);
            ApplyCaptionColor(window);
        }

        /// <summary>与设置窗口保持同一套深浅色判定：0 浅色 / 1 深色 / 2 跟随系统。</summary>
        public static bool ResolveIsDark()
        {
            var theme = Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings?.Appearance?.Theme ?? 2;
            if (theme == 0) return false;
            if (theme == 1) return true;
            return !IsSystemThemeLight();
        }

        private static bool IsSystemThemeLight()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int value) return value > 0;
            }
            catch
            {
                // 读不到就按浅色处理。
            }

            return true;
        }

        private static void ApplyDwmDarkMode(Window window, bool isDark)
        {
            try
            {
                Ink_Canvas.Helpers.WindowBackdropHelper.ApplyImmersiveDarkMode(window, isDark);
            }
            catch
            {
                // 旧系统不支持沉浸式深色标题栏。
            }
        }

        private static void ApplyCaptionColor(Window window)
        {
            var handle = new WindowInteropHelper(window).EnsureHandle();
            if (handle == IntPtr.Zero) return;

            int colorNone = DwmwaColorNone;
            try
            {
                DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref colorNone, sizeof(int));
            }
            catch
            {
                // 旧系统没有该属性。
            }
        }
    }
}
