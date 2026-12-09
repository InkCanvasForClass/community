using iNKORE.UI.WPF.Modern;
using iNKORE.UI.WPF.Modern.Helpers.Styles;
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Ink_Canvas.Helpers
{
    internal static class WindowBackdropHelper
    {
        #region Windows 10 亚克力（AccentPolicy）

        private const int WcaAccentPolicy = 19;
        private const int AccentStateDisabled = 0;
        private const int AccentStateAcrylicBlurBehind = 4;
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const int DwmwaUseImmersiveDarkModeLegacy = 19;

        /// <summary>Windows 11 22H2（22523）起 DWM 原生支持 Mica/Acrylic/Tabbed 系统背景。</summary>
        private static readonly Version Windows11SystemBackdropMinVersion = new Version(10, 0, 22523);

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

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>
        /// 按系统能力为 HandyControl 窗口应用背景，返回是否真正生效。
        /// 生效时窗口自身背景应为透明；未生效时必须回退为 RegionBrush 纯色，避免透出 DWM 白底。
        /// </summary>
        public static bool TryApplyBackdrop(Window window, HandyControl.Tools.BackdropType type, bool isDark)
        {
            if (window == null) return false;

            if (type == HandyControl.Tools.BackdropType.Disable)
            {
                RemoveLegacyAcrylic(window);
                if (IsWindows11SystemBackdropSupported)
                {
                    try
                    {
                        HandyControl.Tools.MicaHelper.Apply(window, type, true);
                    }
                    catch
                    {
                        // 旧系统不支持系统背景。
                    }
                }
                return false;
            }

            var version = Environment.OSVersion.Version;
            bool useNativeSystemBackdrop = version >= Windows11SystemBackdropMinVersion
                || (version >= Windows11MicaMinVersion && type == HandyControl.Tools.BackdropType.Mica);

            if (useNativeSystemBackdrop)
            {
                try
                {
                    if (HandyControl.Tools.MicaHelper.Apply(window, type, true)) return true;
                }
                catch
                {
                    // 失败时继续尝试 Win10 亚克力。
                }
            }

            RemoveNativeBackdrop(window);

            if (version >= Windows10AcrylicMinVersion)
            {
                var tint = GetLegacyAcrylicTint(isDark);
                return TryApplyLegacyAcrylic(window, tint);
            }

            RemoveLegacyAcrylic(window);
            return false;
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

        public static bool TryApplyLegacyAcrylic(Window window, Color tint)
        {
            var hwnd = new WindowInteropHelper(window ?? throw new ArgumentNullException(nameof(window))).EnsureHandle();
            if (hwnd == IntPtr.Zero) return false;

            var accent = new AccentPolicy
            {
                AccentState = AccentStateAcrylicBlurBehind,
                AccentFlags = 0,
                // AccentPolicy 的 GradientColor 为 AABBGGRR 排列，alpha 为 0 时系统不会绘制任何效果。
                GradientColor = ((uint)tint.A << 24) | ((uint)tint.B << 16) | ((uint)tint.G << 8) | tint.R
            };

            return SetAccentPolicy(hwnd, accent);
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
