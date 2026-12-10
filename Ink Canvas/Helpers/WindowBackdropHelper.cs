using iNKORE.UI.WPF.Modern;
using iNKORE.UI.WPF.Modern.Helpers.Styles;
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace Ink_Canvas.Helpers
{
    internal static class WindowBackdropHelper
    {
        #region Windows 10 亚克力（AccentPolicy）

        private const int WcaAccentPolicy = 19;
        private const int AccentStateDisabled = 0;
        private const int AccentStateBlurBehind = 3;
        private const int AccentStateAcrylicBlurBehind = 4;
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeLegacy = 19;

        /// <summary>Windows 11 22H2（22621）起 DWM 正式支持 Mica/Acrylic/Tabbed 系统背景。</summary>
        private static readonly Version Windows11SystemBackdropMinVersion = new Version(10, 0, 22621);

        /// <summary>Windows 11 21H2（22000）起支持原生 Mica。</summary>
        private static readonly Version Windows11MicaMinVersion = new Version(10, 0, 22000);

        /// <summary>Windows 10 1809（17763）起支持 AccentPolicy 亚克力。</summary>
        private static readonly Version Windows10AcrylicMinVersion = new Version(10, 0, 17763);

        /// <summary>当前系统是否支持 DWM 原生系统背景（Mica/Acrylic/Tabbed）。</summary>
        private static bool IsWindows11SystemBackdropSupported =>
            Environment.OSVersion.Version >= Windows11SystemBackdropMinVersion;

        private static readonly Version DwmDarkModeAttributeSwitchVersion = new Version(10, 0, 18985);

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public uint GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins
        {
            public int Left;
            public int Right;
            public int Top;
            public int Bottom;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

        /// <summary>窗口背景的细分类型。比 hcs 的 BackdropType 更细，用来区分强制传统 / 强制原生亚克力。</summary>
        public enum WindowBackdropMode
        {
            None,
            Auto,
            Mica,
            AcrylicAuto,
            Acrylic10,
            Acrylic11,
            Tabbed,
            Blur
        }

        public readonly struct WindowBackdropResult
        {
            public WindowBackdropResult(bool applied, bool usesLegacyAccent)
            {
                Applied = applied;
                UsesLegacyAccent = usesLegacyAccent;
            }

            /// <summary>效果是否真正生效。</summary>
            public bool Applied { get; }

            /// <summary>是否走传统 AccentPolicy（此时 WindowChrome 玻璃框必须归零）。</summary>
            public bool UsesLegacyAccent { get; }
        }

        /// <summary>
        /// 把界面上/设置里保存的背景名称统一解析为细分类型。
        /// 两个入口（设置窗口、OOBE）必须共用同一套映射，否则同一个选项在两边表现不同。
        /// </summary>
        public static WindowBackdropMode ParseBackdropMode(string backdropName)
        {
            switch ((backdropName ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "":
                case "none":
                    return WindowBackdropMode.None;
                case "mica":
                    return WindowBackdropMode.Mica;
                case "acrylic":
                    return WindowBackdropMode.AcrylicAuto;
                case "acrylic10":
                    return WindowBackdropMode.Acrylic10;
                // hcs 的 Acrylic 在 Win11 22621+ 就是 DWMSBT_TRANSIENTWINDOW，
                // 所以 Transient 与亚克力 11 等价，保留旧设置值的兼容解析。
                case "acrylic11":
                case "transient":
                    return WindowBackdropMode.Acrylic11;
                case "tabbed":
                    return WindowBackdropMode.Tabbed;
                case "blur":
                    return WindowBackdropMode.Blur;
                default:
                    return WindowBackdropMode.Auto;
            }
        }

        /// <summary>
        /// 按系统能力为 HandyControl 窗口应用背景。
        /// 亚克力 10 / 模糊强制走传统 AccentPolicy；亚克力 11 / Tabbed 强制原生；
        /// 亚克力（自动）优先原生，不支持时降级传统亚克力。
        /// 生效时窗口自身背景应为透明；未生效时必须回退为 RegionBrush 纯色，避免透出 DWM 白底。
        /// </summary>
        public static WindowBackdropResult ApplyBackdrop(Window window, string backdropName, bool isDark)
        {
            var mode = ParseBackdropMode(backdropName);
            if (window == null) return new WindowBackdropResult(false, false);

            if (mode == WindowBackdropMode.None)
            {
                RemoveLegacyAcrylic(window);
                RemoveNativeBackdrop(window);
                return new WindowBackdropResult(false, false);
            }

            var version = Environment.OSVersion.Version;

            // 强制传统 AccentPolicy：亚克力 10 / 模糊，任何系统上都不使用 DWM 原生背景。
            if (mode == WindowBackdropMode.Acrylic10 || mode == WindowBackdropMode.Blur)
            {
                RemoveNativeBackdrop(window);

                if (version < Windows10AcrylicMinVersion)
                {
                    RemoveLegacyAcrylic(window);
                    return new WindowBackdropResult(false, false);
                }

                var applied = mode == WindowBackdropMode.Blur
                    ? TryApplyLegacyAccent(window, AccentStateBlurBehind, Colors.Transparent)
                    : TryApplyLegacyAcrylic(window, GetLegacyAcrylicTint(isDark));
                return new WindowBackdropResult(applied, true);
            }

            // 强制 / 优先原生 DWM 系统背景。
            var nativeType = mode == WindowBackdropMode.Mica
                ? HandyControl.Tools.BackdropType.Mica
                : mode == WindowBackdropMode.Tabbed
                    ? HandyControl.Tools.BackdropType.Tabbed
                    : HandyControl.Tools.BackdropType.Acrylic;

            var nativeSupported = version >= Windows11SystemBackdropMinVersion
                || (mode == WindowBackdropMode.Mica && version >= Windows11MicaMinVersion);

            if (nativeSupported)
            {
                try
                {
                    if (HandyControl.Tools.MicaHelper.Apply(window, nativeType, true))
                    {
                        return new WindowBackdropResult(true, false);
                    }
                }
                catch
                {
                    // 失败时继续尝试 Win10 亚克力。
                }
            }

            RemoveNativeBackdrop(window);

            if (version >= Windows10AcrylicMinVersion)
            {
                return new WindowBackdropResult(
                    TryApplyLegacyAcrylic(window, GetLegacyAcrylicTint(isDark)), true);
            }

            RemoveLegacyAcrylic(window);
            return new WindowBackdropResult(false, false);
        }

        /// <summary>Win10 没有 Mica，非 Disable 的系统背景统一降级为同一主题的亚克力。</summary>
        private static Color GetLegacyAcrylicTint(bool isDark)
        {
            // AccentPolicy 没有独立的材质参数：tint 的 alpha 越高越接近不透明纯色，
            // 模糊越不可见。之前固定 0xCC 并优先取 App 级 RegionBrush（浅色下接近纯白），
            // 浅色主题下窗口几乎是一块白板，看起来像亚克力没生效。
            // 这里只使用主题基色：深色保持较高 alpha 保证文字可读，浅色降低 alpha 让模糊可见。
            return isDark
                ? Color.FromArgb(0xCC, 0x1C, 0x1C, 0x1C)
                : Color.FromArgb(0x99, 0xF3, 0xF3, 0xF3);
        }

        /// <summary>效果要求的最低系统版本描述；null 表示当前系统已支持。</summary>
        public static string GetBackdropRequirement(WindowBackdropMode mode)
        {
            var version = Environment.OSVersion.Version;
            switch (mode)
            {
                case WindowBackdropMode.Mica:
                    return version >= Windows11MicaMinVersion ? null : "Windows 11 21H2 · Build 22000 及以上";
                case WindowBackdropMode.Tabbed:
                case WindowBackdropMode.Acrylic11:
                    return version >= Windows11SystemBackdropMinVersion ? null : "Windows 11 22H2 · Build 22621 及以上";
                case WindowBackdropMode.Acrylic10:
                case WindowBackdropMode.Blur:
                    return version >= Windows10AcrylicMinVersion ? null : "Windows 10 1809 · Build 17763 及以上";
                // 亚克力（自动）在旧系统上会降级为传统 AccentPolicy，因此同样要求 1809。
                case WindowBackdropMode.AcrylicAuto:
                case WindowBackdropMode.Auto:
                    return version >= Windows10AcrylicMinVersion ? null : "Windows 10 1809 · Build 17763 及以上";
                default:
                    return null;
            }
        }

        public static bool IsBackdropSupported(string backdropName)
        {
            return GetBackdropRequirement(ParseBackdropMode(backdropName)) == null;
        }

        /// <summary>当前系统名称，用于「不支持」提示，例如 Windows 10 22H2 · Build 19045。</summary>
        public static string GetCurrentOsLabel()
        {
            var version = Environment.OSVersion.Version;
            var build = version.Build;
            var name = build >= 22000 ? "Windows 11" : "Windows 10";
            var release = GetVersionReleaseName(build);
            return release == null
                ? $"{name} · Build {build}"
                : $"{name} {release} · Build {build}";
        }

        /// <summary>
        /// 按当前系统版本把 ComboBox 里不支持的效果项置灰，并给出精确到版本号的悬停提示。
        /// </summary>
        public static void ApplyBackdropSupportStates(ItemsControl comboBox)
        {
            if (comboBox == null) return;

            ComboBoxItem selectedItem = null;
            foreach (var item in comboBox.Items)
            {
                if (item is not ComboBoxItem comboBoxItem) continue;
                if (comboBoxItem.IsSelected) selectedItem = comboBoxItem;

                var supported = IsBackdropSupported(comboBoxItem.Tag as string);
                comboBoxItem.IsEnabled = supported;
                // hc 的 ComboBoxItem 模板不会给禁用项降透明度，这里手动变灰。
                comboBoxItem.Opacity = supported ? 1.0 : 0.45;
                // WPF 默认不在禁用元素上显示 ToolTip，必须显式开启，
                // 否则置灰项悬停时看不到「需要哪个版本」的说明。
                ToolTipService.SetShowOnDisabled(comboBoxItem, true);
                comboBoxItem.ToolTip = supported
                    ? null
                    : new TextBlock
                    {
                        Text = GetBackdropUnsupportedTip(comboBoxItem.Tag as string),
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 360
                    };
            }

            // 已保存但不被当前系统支持时，选中项是灰的，用 ComboBox 自身的提示说明会降级成什么。
            if (comboBox is ComboBox combo)
            {
                var current = selectedItem ?? combo.SelectedItem as ComboBoxItem;
                combo.ToolTip = current == null || current.IsEnabled
                    ? null
                    : GetBackdropUnsupportedTip(current.Tag as string);
            }
        }

        /// <summary>不支持时的悬停提示：所需版本 + 当前系统。</summary>
        public static string GetBackdropUnsupportedTip(string backdropName)
        {
            var requirement = GetBackdropRequirement(ParseBackdropMode(backdropName));
            if (requirement == null) return null;
            return string.Format(Properties.ThemeStrings.Theme_WindowBackdrop_UnsupportedTip,
                requirement, GetCurrentOsLabel());
        }

        private static string GetVersionReleaseName(int build)
        {
            switch (build)
            {
                case 22000: return "21H2";
                case 22621: return "22H2";
                case 22631: return "23H2";
                case 26100: return "24H2";
                case 26200: return "25H2";
                case 10240: return "1507";
                case 10586: return "1511";
                case 14393: return "1607";
                case 15063: return "1703";
                case 16299: return "1709";
                case 17134: return "1803";
                case 17763: return "1809";
                case 18362: return "1903";
                case 18363: return "1909";
                case 19041: return "2004";
                case 19042: return "20H2";
                case 19043: return "21H1";
                case 19044: return "21H2";
                case 19045: return "22H2";
                default: return null;
            }
        }

        public static bool TryApplyLegacyAcrylic(Window window, Color tint)
        {
            return TryApplyLegacyAccent(window, AccentStateAcrylicBlurBehind, tint);
        }

        /// <summary>传统模糊（ACCENT_ENABLE_BLURBEHIND）：Win10 老式模糊，无亚克力噪点与着色。</summary>
        public static bool TryApplyLegacyBlur(Window window)
        {
            return TryApplyLegacyAccent(window, AccentStateBlurBehind, Colors.Transparent);
        }

        private static bool TryApplyLegacyAccent(Window window, int accentState, Color tint)
        {
            if (window == null) throw new ArgumentNullException(nameof(window));

            // 必须先改 WindowChrome 再创建句柄：EnsureHandle 会触发 SourceInitialized，
            // WPF 在该时机用当时的玻璃框设置调用 DwmExtendFrameIntoClientArea；之后再改属性
            // 不会重新扩展/收回 DWM 玻璃框，会残留 Mica 的 -1，把亚克力盖成不透明边框色。
            PrepareLegacyAcrylicWindow(window);

            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            if (hwnd == IntPtr.Zero) return false;

            // WPF 只在玻璃框非零时调用 DwmExtendFrameIntoClientArea（_UpdateFrameState ->
            // _ExtendGlassFrame），把 GlassFrameThickness 从 -1 改回 0 时只重设窗口区域、
            // 不会收回 DWM 已扩展的玻璃框。运行中从「无背景/Mica」切回亚克力时，
            // 必须自己把边距清零，否则残留的 -1 会继续盖住 AccentPolicy 亚克力。
            ResetDwmGlassFrame(hwnd);

            var accent = new AccentPolicy
            {
                AccentState = accentState,
                AccentFlags = 0,
                // AccentPolicy 的 GradientColor 为 AABBGGRR 排列，alpha 为 0 时系统不会绘制任何效果
                // （模糊模式除外：AccentState=3 只用它做着色，alpha 0 即无着色）。
                GradientColor = ((uint)tint.A << 24) | ((uint)tint.B << 16) | ((uint)tint.G << 8) | tint.R
            };

            // Win10 上直接在三态之间切换（如 模糊 3 -> 亚克力 4）DWM 会忽略新策略，
            // 先重置为 Disabled 再设置目标状态，切换才会真正生效。
            SetAccentPolicy(hwnd, new AccentPolicy { AccentState = AccentStateDisabled });
            return SetAccentPolicy(hwnd, accent);
        }

        /// <summary>
        /// AccentPolicy 亚克力与 Mica 的玻璃框要求相反：Win10 可调整大小的窗口若保留
        /// GlassFrameThickness=-1（DWM 扩展玻璃框），DWM 会用不透明系统边框底色盖住整个客户区，
        /// 亚克力完全不可见。这里把玻璃框归零，并确保 WPF 合成目标背景为透明。
        /// </summary>
        private static void PrepareLegacyAcrylicWindow(Window window)
        {
            try
            {
                var chrome = WindowChrome.GetWindowChrome(window);
                if (chrome != null && chrome.GlassFrameThickness != default(Thickness))
                {
                    chrome.GlassFrameThickness = default(Thickness);
                }
            }
            catch
            {
                // 未挂 WindowChrome 的窗口不需要处理。
            }

            EnsureTransparentCompositionBackground(window);
        }

        /// <summary>把 DWM 扩展玻璃框的四个边距清零，收回之前为 Mica/系统背景设置的 -1 玻璃框。</summary>
        private static void ResetDwmGlassFrame(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;

            try
            {
                var margins = default(Margins);
                DwmExtendFrameIntoClientArea(hwnd, ref margins);
            }
            catch
            {
                // 旧系统没有 DWM，留给 AccentPolicy 自行处理。
            }
        }

        private static readonly ConditionalWeakTable<Window, object> CompositionBackgroundHooked =
            new ConditionalWeakTable<Window, object>();

        private static void EnsureTransparentCompositionBackground(Window window)
        {
            try
            {
                if (PresentationSource.FromVisual(window) is HwndSource source)
                {
                    if (source.CompositionTarget != null)
                    {
                        source.CompositionTarget.BackgroundColor = Colors.Transparent;
                    }
                    return;
                }

                // 构造阶段还没有 HwndSource，等窗口源初始化后再设。
                if (CompositionBackgroundHooked.TryGetValue(window, out _)) return;
                CompositionBackgroundHooked.Add(window, new object());

                window.SourceInitialized += (_, __) =>
                {
                    if (PresentationSource.FromVisual(window) is HwndSource initializedSource &&
                        initializedSource.CompositionTarget != null)
                    {
                        initializedSource.CompositionTarget.BackgroundColor = Colors.Transparent;
                    }
                };
            }
            catch
            {
                // 合成目标不可用时交给 WPF 默认背景。
            }
        }

        public static void RemoveLegacyAcrylic(Window window)
        {
            if (window == null) return;

            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            SetAccentPolicy(hwnd, new AccentPolicy { AccentState = AccentStateDisabled });
        }

        /// <summary>Windows 11 22523 之前被 force 应用过的系统背景需要清理，避免与亚克力叠加。</summary>
        private static void RemoveNativeBackdrop(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                int none = 1;
                DwmSetWindowAttribute(hwnd, 38, ref none, sizeof(int));
                int disabled = 0;
                DwmSetWindowAttribute(hwnd, 1029, ref disabled, sizeof(int));
            }
            catch
            {
                // 旧系统没有这些属性。
            }
        }

        public static void ApplyImmersiveDarkMode(Window window, bool isDark)
        {
            if (window == null) return;

            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            if (hwnd == IntPtr.Zero) return;

            // 18985 之前的 Win10 只认属性 19，之后才支持 20。
            int attribute = Environment.OSVersion.Version >= DwmDarkModeAttributeSwitchVersion
                ? DwmwaUseImmersiveDarkMode
                : DwmwaUseImmersiveDarkModeLegacy;

            int value = isDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        }

        private static bool SetAccentPolicy(IntPtr hwnd, AccentPolicy accent)
        {
            int size = Marshal.SizeOf(typeof(AccentPolicy));
            IntPtr accentPtr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, accentPtr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WcaAccentPolicy,
                    Data = accentPtr,
                    SizeOfData = size
                };

                return SetWindowCompositionAttribute(hwnd, ref data) != 0;
            }
            finally
            {
                Marshal.FreeHGlobal(accentPtr);
            }
        }

        #endregion

        /// <summary>
        /// 记录每个窗口的背景应用状态与首次显示后重应用所需的回调，避免重复挂载 Loaded 处理器。
        /// </summary>
        private static readonly ConditionalWeakTable<Window, BackdropRequest> Requests =
            new ConditionalWeakTable<Window, BackdropRequest>();

        private sealed class BackdropRequest
        {
            public BackdropType Type;
            public bool Hooked;
            public bool ReappliedAfterShow;
        }

        public static void Apply(Window window, Settings settings = null)
        {
            if (window == null) return;

            var backdropName = settings?.Appearance?.WindowBackdrop
                ?? MainWindow.Settings?.Appearance?.WindowBackdrop
                ?? "None";

            Apply(window, backdropName);
        }

        public static void Apply(Window window, string backdropName)
        {
            if (window == null) return;

            try
            {
                var normalizedName = string.IsNullOrWhiteSpace(backdropName) ? "None" : backdropName;
                if (!Enum.TryParse(normalizedName, true, out BackdropType backdropType))
                {
                    backdropType = BackdropType.None;
                }

                // 目标效果与窗口当前效果一致时必须走这条分支，不能再执行下面的“先移除再设置”：
                // BackdropHelper.Remove 会清掉 DWM 系统背景并移除窗口深色模式，而随后的
                // SetSystemBackdropType 传入相同值不会触发库内部的属性变更回调，于是窗口会
                // 停留在“背景已被移除”的状态。Windows 11 上系统背景生效时窗口自身背景是透明的，
                // 此时整页会直接透出桌面与 DWM 回退色，表现为发白；Win10 没有系统背景所以不复现。
                if (TryGetWindowHelperBackdropType(window, out BackdropType currentType) &&
                    currentType == backdropType)
                {
                    ApplyNativeBackdrop(window, backdropType);
                    return;
                }

                BackdropHelper.Remove(window);
                Acrylic10Helper.Remove(window);

                if (TrySetWindowHelperBackdrop(window, backdropType))
                {
                    // 属性值发生变化，库内部已完成样式重建、深色模式同步与 DWM 背景应用。
                    AttachReapplyAfterShow(window, backdropType);
                    return;
                }

                if (backdropType == BackdropType.None)
                {
                    SyncWindowDarkMode(window);
                    return;
                }

                if (string.Equals(normalizedName, "Acrylic10", StringComparison.OrdinalIgnoreCase))
                {
                    Acrylic10Helper.Apply(window, true);
                }
                else
                {
                    BackdropHelper.Apply(window, backdropType, true);
                }

                AttachReapplyAfterShow(window, backdropType);
            }
            catch
            {
                // Unsupported systems simply fall back to the normal window background.
            }
        }

        /// <summary>
        /// 只刷新 DWM 侧的系统背景与深色模式，不重建窗口样式。
        /// </summary>
        private static void ApplyNativeBackdrop(Window window, BackdropType backdropType)
        {
            try
            {
                if (backdropType.IsSupported())
                {
                    BackdropHelper.Apply(window, backdropType, true);
                }

                SyncWindowDarkMode(window);
            }
            catch
            {
            }
        }

        /// <summary>
        /// 让窗口的 DWM 深色模式与当前实际主题保持一致（BackdropHelper.Remove 会把深色模式一并清除）。
        /// </summary>
        private static void SyncWindowDarkMode(Window window)
        {
            try
            {
                var theme = ThemeManager.GetActualTheme(window);
                bool isDark = theme == ElementTheme.Dark ||
                    (theme == ElementTheme.Default && ThemeManager.Current.ActualApplicationTheme == ApplicationTheme.Dark);

                if (isDark)
                {
                    BackdropHelper.ApplyDarkMode(window);
                }
                else
                {
                    BackdropHelper.RemoveDarkMode(window);
                }
            }
            catch
            {
            }
        }

        /// <summary>
        /// 窗口显示完成后再应用一次系统背景：构造阶段窗口尚未显示时设置的 DWM 系统背景
        /// 在部分系统上不会被采纳，首帧会退回纯色回退背景，需要窗口可见后重新应用。
        /// </summary>
        private static void AttachReapplyAfterShow(Window window, BackdropType backdropType)
        {
            try
            {
                var request = Requests.GetValue(window, _ => new BackdropRequest());
                request.Type = backdropType;

                if (request.Hooked || request.ReappliedAfterShow || window.IsLoaded) return;
                request.Hooked = true;

                RoutedEventHandler onLoaded = null;
                onLoaded = (sender, e) =>
                {
                    window.Loaded -= onLoaded;
                    request.ReappliedAfterShow = true;

                    if (!window.IsVisible) return;

                    ApplyNativeBackdrop(window, request.Type);
                };
                window.Loaded += onLoaded;
            }
            catch
            {
            }
        }

        private static bool TrySetWindowHelperBackdrop(Window window, BackdropType backdropType)
        {
            try
            {
                var method = FindWindowHelperMethod(
                    "SetSystemBackdropType",
                    new[] { typeof(Window), typeof(BackdropType) });

                if (method == null)
                {
                    return false;
                }

                method.Invoke(null, new object[] { window, backdropType });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetWindowHelperBackdropType(Window window, out BackdropType backdropType)
        {
            backdropType = BackdropType.None;

            try
            {
                var method = FindWindowHelperMethod("GetSystemBackdropType", new[] { typeof(Window) });
                if (method == null)
                {
                    return false;
                }

                if (method.Invoke(null, new object[] { window }) is BackdropType value)
                {
                    backdropType = value;
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }

        private static MethodInfo FindWindowHelperMethod(string methodName, Type[] parameterTypes)
        {
            var windowHelperType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("iNKORE.UI.WPF.Modern.Controls.Helpers.WindowHelper", false))
                .FirstOrDefault(type => type != null);

            return windowHelperType?.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null,
                parameterTypes,
                null);
        }
    }
}
