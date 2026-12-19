using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Ink_Canvas.Helpers;

namespace Ink_Canvas.Windows
{
    /// <summary>OOBE 窗口统一使用 HandyControls 的 WindowWin10 外观，并保持 Win10/Win11 边框与背景一致。</summary>
    internal static class OobeWindowChrome
    {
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

            // Keep WS_CAPTION/WS_THICKFRAME for DWM minimize/restore animation and Aero Snap.
            // HandyWindowChromeHelper strips WS_SYSMENU so native caption buttons never appear.
            window.WindowStyle = WindowStyle.SingleBorderWindow;

            if (window is HandyChromeWindow chromeWindow)
            {
                chromeWindow.SetChromeGlassMode(ChromeGlassMode.ShadowOnly);
                chromeWindow.ApplyWindowFrameAppearance(isDark, backdropApplied: false);
            }
            else
            {
                var chrome = WindowChrome.GetWindowChrome(window);
                if (chrome == null)
                {
                    chrome = new WindowChrome();
                    WindowChrome.SetWindowChrome(window, chrome);
                }
                HandyWindowChromeHelper.ApplyWindowChromeFlags(chrome);
                chrome.CaptionHeight = window.NonClientAreaHeight;
                chrome.GlassFrameThickness = HandyWindowChromeHelper.ToGlassFrameThickness(ChromeGlassMode.ShadowOnly);
                chrome.ResizeBorderThickness = new Thickness(6);
            }

            ApplyDwmDarkMode(window, isDark);
            HandyWindowChromeHelper.Attach(window);
            ApplyBackdrop(window, "None");
        }

        public static WindowBackdropHelper.WindowBackdropResult ApplyBackdrop(
            HandyControl.Controls.Window window, string backdropName)
        {
            if (window == null) return new WindowBackdropHelper.WindowBackdropResult(false, false);

            var isDark = ResolveIsDark();
            WindowBackdropHelper.WindowBackdropResult result;
            try
            {
                // 与设置窗口共用同一套解析：亚克力（自动）优先原生，亚克力 10/模糊强制传统。
                result = WindowBackdropHelper.ApplyBackdrop(window, backdropName, isDark);
            }
            catch
            {
                result = new WindowBackdropHelper.WindowBackdropResult(false, false);
            }

            bool applied = result.Applied;
            bool usesLegacyAccent = result.UsesLegacyAccent;

            // 先同步表面画刷：背景未生效（无背景/系统不支持）时回退到 hc 主题的不透明色，
            // 再取 RegionBrush 作为窗口底色，避免拿到旧的半透明覆盖值。
            Ink_Canvas.Windows.SettingsViews.Handy.SettingsSurfaceResources.ReapplyAll(isDark, applied);

            var regionBrush = window.TryFindResource("RegionBrush") as Brush;
            window.Background = applied ? Brushes.Transparent : regionBrush;
            window.NonClientAreaBackground = applied ? Brushes.Transparent : regionBrush;

            var glassMode = HandyWindowChromeHelper.GetChromeGlassMode(applied, usesLegacyAccent);
            if (window is HandyChromeWindow chromeWindow)
            {
                chromeWindow.SetChromeGlassMode(glassMode);
                chromeWindow.ApplyWindowFrameAppearance(isDark, applied);
            }
            else
            {
                var chrome = WindowChrome.GetWindowChrome(window);
                if (chrome != null)
                {
                    HandyWindowChromeHelper.ApplyWindowChromeFlags(chrome);
                    chrome.GlassFrameThickness = HandyWindowChromeHelper.ToGlassFrameThickness(glassMode);
                }
            }

            ApplyDwmDarkMode(window, isDark);
            HandyWindowChromeHelper.Attach(window);
            return result;
        }

        public static void ReapplyBackdropAfterStateChange(
            HandyChromeWindow window,
            string backdropName,
            bool applied,
            bool usesLegacyAccent,
            bool fromMinimized)
        {
            if (window == null || !applied) return;

            var isDark = ResolveIsDark();
            if (usesLegacyAccent)
            {
                WindowBackdropHelper.ReapplyLegacyEffect(window, backdropName, isDark, forceReset: fromMinimized);
                var glassMode = HandyWindowChromeHelper.GetChromeGlassMode(backdropApplied: true, usesLegacyAccent: true);
                window.SetChromeGlassMode(glassMode);
                window.ApplyWindowFrameAppearance(isDark, backdropApplied: true);
                window.Background = Brushes.Transparent;
                window.NonClientAreaBackground = Brushes.Transparent;
            }
            else
            {
                WindowBackdropHelper.ReapplyNativeEffect(window, backdropName);
                ApplyDwmDarkMode(window, isDark);
            }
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
                WindowBackdropHelper.ApplyImmersiveDarkMode(window, isDark);
            }
            catch
            {
                // 旧系统不支持沉浸式深色标题栏。
            }
        }
    }
}
