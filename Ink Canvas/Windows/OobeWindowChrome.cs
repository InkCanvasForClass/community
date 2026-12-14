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

            // Keep the native caption style for taskbar minimize/restore animation.
            // WindowChrome.UseAeroCaptionButtons=false suppresses the visible native buttons.
            window.WindowStyle = WindowStyle.SingleBorderWindow;

            var chrome = WindowChrome.GetWindowChrome(window);
            if (chrome == null)
            {
                chrome = new WindowChrome();
                WindowChrome.SetWindowChrome(window, chrome);
            }
            HandyWindowChromeHelper.ApplyWindowChromeFlags(chrome);

            chrome.CaptionHeight = window.NonClientAreaHeight;
            chrome.GlassFrameThickness = new Thickness(-1);
            chrome.ResizeBorderThickness = new Thickness(6);

            ApplyDwmDarkMode(window, isDark);
            HandyWindowChromeHelper.Attach(window);
            ApplyBackdrop(window, "None");
        }

        public static void ApplyBackdrop(HandyControl.Controls.Window window, string backdropName)
        {
            if (window == null) return;

            var isDark = ResolveIsDark();
            bool applied;
            bool usesLegacyAccent = false;
            try
            {
                // 与设置窗口共用同一套解析：亚克力（自动）优先原生，亚克力 10/模糊强制传统。
                var result = Ink_Canvas.Helpers.WindowBackdropHelper.ApplyBackdrop(window, backdropName, isDark);
                applied = result.Applied;
                usesLegacyAccent = result.UsesLegacyAccent;
            }
            catch
            {
                applied = false;
            }

            // 先同步表面画刷：背景未生效（无背景/系统不支持）时回退到 hc 主题的不透明色，
            // 再取 RegionBrush 作为窗口底色，避免拿到旧的半透明覆盖值。
            Ink_Canvas.Windows.SettingsViews.Handy.SettingsSurfaceResources.ReapplyAll(isDark, applied);

            var regionBrush = window.TryFindResource("RegionBrush") as Brush;
            window.Background = applied ? Brushes.Transparent : regionBrush;
            window.NonClientAreaBackground = applied ? Brushes.Transparent : regionBrush;

            // Mica 需要 DWM 扩展玻璃框（-1）；Win10 的 AccentPolicy 亚克力必须归零，
            // 否则可调整大小的窗口会被 DWM 画上一层不透明系统边框底色，亚克力不可见。
            var chrome = WindowChrome.GetWindowChrome(window);
            if (chrome != null)
            {
                HandyWindowChromeHelper.ApplyWindowChromeFlags(chrome);
                chrome.GlassFrameThickness = applied && !usesLegacyAccent
                    ? new Thickness(-1)
                    : default(Thickness);
            }

            ApplyDwmDarkMode(window, isDark);
            ApplyCaptionColor(window);
            HandyWindowChromeHelper.Attach(window);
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
