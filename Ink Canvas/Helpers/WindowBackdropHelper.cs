using iNKORE.UI.WPF.Modern;
using iNKORE.UI.WPF.Modern.Helpers.Styles;
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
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
        private const int DwmwaWindowCornerPreference = 33;
        private const int DwmwaSystemBackdropType = 38;
        private const int DwmwaMicaEffect = 1029;
        private const int DwmcpRound = 2;

        /// <summary>Windows 11 22H2（22621）起 DWM 正式支持 Mica/Acrylic/Tabbed 系统背景。</summary>
        private static readonly Version Windows11SystemBackdropMinVersion = new Version(10, 0, 22621);

        /// <summary>Windows 11 21H2（22000）起支持原生 Mica。</summary>
        private static readonly Version Windows11MicaMinVersion = new Version(10, 0, 22000);

        /// <summary>Windows 10 1809（17763）起支持 AccentPolicy 亚克力。</summary>
        private static readonly Version Windows10AcrylicMinVersion = new Version(10, 0, 17763);

        /// <summary>当前系统是否支持 DWM 原生系统背景（Mica/Acrylic/Tabbed）。</summary>
        private static bool IsWindows11SystemBackdropSupported =>
            Environment.OSVersion.Version >= Windows11SystemBackdropMinVersion;

        /// <summary>
        /// 拖动/缩放期间是否保持实时效果：Win11 性能足够始终实时；
        /// Win10 默认拖动时暂停 AccentPolicy（无效果），用户在设置里开启后保持实时。
        /// </summary>
        private static bool KeepRealtimeEffectsWhileDragging =>
            Environment.OSVersion.Version >= Windows11MicaMinVersion ||
            Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings?.Appearance?.EnableRealtimeWindowEffects == true;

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
        private static extern int DwmFlush();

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
            if (window == null) return new WindowBackdropResult(false, false);

            var result = ApplyBackdropCore(window, backdropName, isDark);
            // 透明背景下系统会画一圈 1px 深色边框，看起来像难看的黑线，需要一并去掉。
            ApplyFrameChrome(window, result.Applied);
            // Win11 明确要求 DWM 圆角，Win10 没有该能力，保持直角。
            ApplyWindowCornerPreference(window);
            // 临时诊断：记录拖动期间的鼠标/窗口位移与消息间隔，便于判断是否被阻塞。
            EnsureDragProbe(window);
            return result;
        }

        /// <summary>
        /// 返回某个背景名在当前系统/主题下实际生效的底层效果标识。
        /// 亚克力（自动）在 Win11 上就是原生亚克力（等同于亚克力 11），在 Win10 上就是传统亚克力
        /// （等同于亚克力 10）。标识相同说明两个选项对应同一套 DWM 状态，
        /// 调用方可以跳过重新应用，避免重建 WindowChrome / 重铺过渡层造成的闪黑。
        /// </summary>
        public static string GetEffectiveBackdropKey(string backdropName, bool isDark)
        {
            var mode = ParseBackdropMode(backdropName);
            var version = Environment.OSVersion.Version;
            var themeSuffix = isDark ? ":dark" : ":light";

            if (mode == WindowBackdropMode.None)
            {
                return "none";
            }

            if (mode == WindowBackdropMode.Acrylic10 || mode == WindowBackdropMode.Blur)
            {
                if (version < Windows10AcrylicMinVersion)
                {
                    return "none";
                }

                return mode == WindowBackdropMode.Blur
                    ? "legacy:blur" + themeSuffix
                    : "legacy:acrylic" + themeSuffix;
            }

            var nativeSupported = version >= Windows11SystemBackdropMinVersion
                || (mode == WindowBackdropMode.Mica && version >= Windows11MicaMinVersion);

            if (nativeSupported)
            {
                var nativeType = mode == WindowBackdropMode.Mica
                    ? HandyControl.Tools.BackdropType.Mica
                    : mode == WindowBackdropMode.Tabbed
                        ? HandyControl.Tools.BackdropType.Tabbed
                        : HandyControl.Tools.BackdropType.Acrylic;
                return "native:" + (int)nativeType + themeSuffix;
            }

            return version >= Windows10AcrylicMinVersion ? "legacy:acrylic" + themeSuffix : "none";
        }

        private static WindowBackdropResult ApplyBackdropCore(Window window, string backdropName, bool isDark)
        {
            var mode = ParseBackdropMode(backdropName);

            // 本次应用可能换成原生背景或纯色，先清掉上一次的拖动暂停状态；
            // 若继续使用传统亚克力，TryApplyLegacyAccent 会重新登记。
            ClearAccentDragTracking(window);

            if (mode == WindowBackdropMode.None)
            {
                RemoveLegacyAcrylic(window);
                RemoveNativeBackdrop(window);
                if (window is Ink_Canvas.Windows.HandyChromeWindow chromeWindow)
                {
                    chromeWindow.SetChromeGlassMode(Ink_Canvas.Windows.ChromeGlassMode.ShadowOnly);
                }

                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    SetDwmGlassFrameMargins(hwnd, 0, 0, 0, 1);
                }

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
                // 从亚克力 10 / 模糊切到系统背景时，必须先撤掉传统 AccentPolicy。
                // 残留的 blur-behind 会与 DWM 系统背景叠加：窗口取得焦点时整窗会被系统强调色
                // 填满（ColorPrevalence=1 的机器上尤其明显），失焦后又恢复正常。
                // MicaHelper.Apply 只写 DWMWA_SYSTEMBACKDROP_TYPE，不会替我们清理这一步。
                RemoveLegacyAcrylic(window);

                try
                {
                    if (TryApplyNativeBackdropDirect(window, nativeType, isDark))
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

        /// <summary>
        /// 亚克力/云母生效时窗口背景透明，系统会在四边画一圈深色边框；
        /// hc:WindowWin10 模板根 Border 也带一圈 1px 边框，两者叠起来就是难看的黑线。
        /// 背景生效时去掉 DWM 边框颜色并隐藏模板根边框，恢复纯色背景时还原。
        /// </summary>
        private static void ApplyFrameChrome(Window window, bool backdropApplied)
        {
            if (window is Ink_Canvas.Windows.HandyChromeWindow)
            {
                return;
            }

            try
            {
                var state = FrameBorderStates.GetValue(window, _ => new FrameBorderState());
                if (state.TemplateBorder == null)
                {
                    state.TemplateBorder = FindTemplateRootBorder(window);
                    if (state.TemplateBorder != null)
                    {
                        state.OriginalBorderBrush = state.TemplateBorder.BorderBrush;
                    }
                }

                if (state.TemplateBorder == null) return;

                if (backdropApplied)
                {
                    if (!state.Hidden)
                    {
                        state.TemplateBorder.BorderBrush = Brushes.Transparent;
                        state.Hidden = true;
                    }
                }
                else if (state.Hidden)
                {
                    state.TemplateBorder.BorderBrush = state.OriginalBorderBrush;
                    state.Hidden = false;
                }
            }
            catch
            {
                // 模板结构变化时忽略，不影响背景本身。
            }
        }

        private sealed class FrameBorderState
        {
            public Border TemplateBorder;
            public Brush OriginalBorderBrush;
            public bool Hidden;
        }

        private static readonly ConditionalWeakTable<Window, FrameBorderState> FrameBorderStates =
            new ConditionalWeakTable<Window, FrameBorderState>();

        /// <summary>窗口模板的可视树根通常是画 1px 边框的 Border。</summary>
        private static Border FindTemplateRootBorder(Window window)
        {
            DependencyObject current = window;
            for (var depth = 0; depth < 4 && current != null; depth++)
            {
                if (VisualTreeHelper.GetChildrenCount(current) == 0) return null;
                current = VisualTreeHelper.GetChild(current, 0);
                if (current is Border border) return border;
            }

            return null;
        }

        /// <summary>
        /// Win11 21H2（22000）起 DWM 原生支持窗口圆角，亚克力/云母的模糊区域会一起被裁剪；
        /// Win10 没有该属性（调用失败即可），保持系统标准的直角。
        /// </summary>
        private static void ApplyWindowCornerPreference(Window window)
        {
            if (Environment.OSVersion.Version < Windows11MicaMinVersion) return;

            try
            {
                var hwnd = new WindowInteropHelper(window).EnsureHandle();
                if (hwnd == IntPtr.Zero) return;

                int preference = DwmcpRound;
                DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
            }
            catch
            {
                // 旧系统没有圆角属性。
            }
        }

        #endregion

        #region 拖动阻塞诊断（临时日志）

        private const int WmMoving = 0x0216;
        private const int WmEnterSizeMove = 0x0231;
        private const int WmExitSizeMove = 0x0232;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint point);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        /// <summary>
        /// 拖动期间按 WM_MOVING 逐条记录鼠标位置、窗口位置与消息间隔，
        /// 用来判断 UI 线程/合成是否被阻塞（gap 明显变大且窗口位移跟不上鼠标）。
        /// </summary>
        private sealed class DragProbe
        {
            public bool AttachScheduled;
            public bool Attached;
            public bool Moving;
            public long StartTicks;
            public long LastTicks;
            public int Samples;
            public long MaxGapMs;
            public long MovingMaxGapMs;
            public int StallCount;
            public int CursorX;
            public int CursorY;
            public int WindowLeft;
            public int WindowTop;
            public double CursorDistance;
            public double WindowDistance;
            public readonly StringBuilder SamplesLog = new StringBuilder();
        }

        private static readonly ConditionalWeakTable<Window, DragProbe> DragProbes =
            new ConditionalWeakTable<Window, DragProbe>();

        private static void EnsureDragProbe(Window window)
        {
#if DEBUG
            var probe = DragProbes.GetValue(window, _ => new DragProbe());
            if (probe.AttachScheduled) return;

            probe.AttachScheduled = true;

            void TryAttach(object sender, EventArgs e)
            {
                var source = PresentationSource.FromVisual(window) as HwndSource;
                if (source == null)
                {
                    var hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        source = HwndSource.FromHwnd(hwnd);
                    }
                }

                if (source == null) return;

                window.Loaded -= TryAttach;
                window.SourceInitialized -= TryAttach;
                if (probe.Attached) return;
                probe.Attached = true;

                HwndSourceHook hook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    HandleDragProbeMessage(window, probe, hwnd, msg);
                    return IntPtr.Zero;
                };
                source.AddHook(hook);
                window.Closed += (_, _) =>
                {
                    try { source.RemoveHook(hook); } catch { }
                    probe.SamplesLog.Clear();
                };
            }

            window.Loaded += TryAttach;
            window.SourceInitialized += TryAttach;
            TryAttach(window, EventArgs.Empty);
#endif
        }

        private static void HandleDragProbeMessage(Window window, DragProbe probe, IntPtr hwnd, int msg)
        {
            switch (msg)
            {
                case WmEnterSizeMove:
                    probe.Moving = true;
                    probe.StartTicks = Stopwatch.GetTimestamp();
                    probe.LastTicks = probe.StartTicks;
                    probe.Samples = 0;
                    probe.MaxGapMs = 0;
                    probe.MovingMaxGapMs = 0;
                    probe.StallCount = 0;
                    probe.CursorDistance = 0;
                    probe.WindowDistance = 0;
                    probe.SamplesLog.Clear();
                    GetCursorPos(out var startPoint);
                    GetWindowRect(hwnd, out var startRect);
                    probe.CursorX = startPoint.X;
                    probe.CursorY = startPoint.Y;
                    probe.WindowLeft = startRect.Left;
                    probe.WindowTop = startRect.Top;
                    LogHelper.WriteLogToFile($"[Backdrop/Drag] 开始移动/缩放 window={window.GetType().Name}", LogHelper.LogType.Trace);
                    break;

                case WmMoving when probe.Moving:
                {
                    var now = Stopwatch.GetTimestamp();
                    var gapMs = (long)((now - probe.LastTicks) * 1000.0 / Stopwatch.Frequency);
                    var elapsedMs = (long)((now - probe.StartTicks) * 1000.0 / Stopwatch.Frequency);
                    probe.LastTicks = now;
                    probe.Samples++;
                    if (gapMs > probe.MaxGapMs) probe.MaxGapMs = gapMs;

                    GetCursorPos(out var point);
                    GetWindowRect(hwnd, out var rect);
                    var cursorDx = point.X - probe.CursorX;
                    var cursorDy = point.Y - probe.CursorY;
                    var windowDx = rect.Left - probe.WindowLeft;
                    var windowDy = rect.Top - probe.WindowTop;
                    var cursorStep = Math.Sqrt(cursorDx * cursorDx + cursorDy * cursorDy);
                    var windowStep = Math.Sqrt(windowDx * windowDx + windowDy * windowDy);
                    probe.CursorDistance += cursorStep;
                    probe.WindowDistance += windowStep;

                    // 消息间隔过大、或鼠标已移动但窗口明显没跟上，都视为疑似阻塞。
                    // 只有鼠标确实在动时才把大间隔算作阻塞，否则用户停手也会被误判。
                    if (cursorStep >= 5 && gapMs > probe.MovingMaxGapMs)
                    {
                        probe.MovingMaxGapMs = gapMs;
                    }

                    if ((gapMs >= 40 && cursorStep >= 5) ||
                        (cursorStep >= 8 && windowStep < cursorStep * 0.5))
                    {
                        probe.StallCount++;
                    }

                    if (probe.SamplesLog.Length < 200000)
                    {
                        probe.SamplesLog.AppendLine(
                            $"  +{elapsedMs}ms gap={gapMs} cursor=({point.X},{point.Y}) dc=({cursorDx},{cursorDy}) " +
                            $"win=({rect.Left},{rect.Top}) dw=({windowDx},{windowDy})");
                    }

                    probe.CursorX = point.X;
                    probe.CursorY = point.Y;
                    probe.WindowLeft = rect.Left;
                    probe.WindowTop = rect.Top;
                    break;
                }

                case WmExitSizeMove when probe.Moving:
                {
                    probe.Moving = false;
                    var totalMs = (long)((Stopwatch.GetTimestamp() - probe.StartTicks) * 1000.0 / Stopwatch.Frequency);
                    var averageGap = probe.Samples > 0 ? (double)totalMs / probe.Samples : 0;
                    LogHelper.WriteLogToFile(
                        $"[Backdrop/Drag] 结束移动/缩放 window={window.GetType().Name} 总时长={totalMs}ms " +
                        $"采样={probe.Samples} 平均间隔={averageGap:F1}ms 最大间隔={probe.MaxGapMs}ms " +
                        $"移动中最大间隔={probe.MovingMaxGapMs}ms " +
                        $"疑似阻塞={probe.StallCount} 鼠标总位移={probe.CursorDistance:F0}px " +
                        $"窗口总位移={probe.WindowDistance:F0}px",
                        LogHelper.LogType.Trace);

                    if (probe.SamplesLog.Length > 0)
                    {
                        LogHelper.WriteLogToFile(
                            $"[Backdrop/Drag] 逐帧数据 window={window.GetType().Name}:\n{probe.SamplesLog}",
                            LogHelper.LogType.Trace);
                    }

                    probe.SamplesLog.Clear();
                    break;
                }
            }
        }

        #endregion

        /// <summary>Win10 没有 Mica，非 Disable 的系统背景统一降级为同一主题的亚克力。</summary>
        private static Color GetLegacyAcrylicTint(bool isDark)
        {
            // AccentPolicy 没有独立的材质参数：tint 的 alpha 越高越接近不透明纯色，
            // 模糊越不可见。统一按系统亚克力的标准观感取 50% 主题基色，
            // 深浅色保持一致，避免浅色下窗口变成一块白板。
            return isDark
                ? Color.FromArgb(0x80, 0x1C, 0x1C, 0x1C)
                : Color.FromArgb(0x80, 0xF3, 0xF3, 0xF3);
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

        private const string BackdropGroupHeaderTagPrefix = "__backdrop-group__:";

        /// <summary>
        /// 按当前系统版本把 ComboBox 里不支持的效果项置灰，并给出精确到版本号的悬停提示。
        /// Windows 11 上还会把「系统级效果」与「传统兼容效果」分成两组，弱化旧效果并引导用户改用系统效果。
        /// </summary>
        public static void ApplyBackdropSupportStates(ItemsControl comboBox)
        {
            if (comboBox == null) return;

            // 云母 / 亚克力 11 / 云母 Alt 都是 Windows 11 的系统级背景，只有这类系统才值得分组。
            var groupModernEffects = Environment.OSVersion.Version >= Windows11MicaMinVersion;

            ComboBoxItem selectedItem = null;
            foreach (var item in comboBox.Items)
            {
                if (item is not ComboBoxItem comboBoxItem) continue;
                // 分组标题只负责视觉分隔，不参与可选状态与置灰逻辑，否则会被当成普通选项选中。
                if (IsBackdropGroupHeader(comboBoxItem)) continue;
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

                // Windows 11 上传统效果仍然可用，但只是兼容项：变淡并用悬停提示引导改用系统效果。
                if (supported && groupModernEffects && IsLegacyBackdropMode(comboBoxItem.Tag as string))
                {
                    comboBoxItem.Opacity = 0.72;
                    comboBoxItem.ToolTip = new TextBlock
                    {
                        Text = Properties.ThemeStrings.Theme_WindowBackdrop_LegacyTip,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 360
                    };
                }
            }

            // 已保存但不被当前系统支持时，选中项是灰的，用 ComboBox 自身的提示说明会降级成什么。
            if (comboBox is ComboBox combo)
            {
                var current = selectedItem ?? combo.SelectedItem as ComboBoxItem;
                combo.ToolTip = current == null || current.IsEnabled
                    ? null
                    : GetBackdropUnsupportedTip(current.Tag as string);
            }

            // 标题项只插一次：重复调用时按 Tag 识别，避免反复增删导致选中项抖动。
            // 另外延后到当前消息处理结束再插入：OOBE 初始化时会在 SelectionChanged 里直接走到本方法，
            // 此时改动 Items 会触发选中项重算，可能把下拉框的选中状态冲掉。
            if (groupModernEffects && !HasBackdropGroupHeaders(comboBox))
            {
                var target = comboBox;
                target.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
                {
                    if (groupModernEffects && !HasBackdropGroupHeaders(target))
                    {
                        InsertBackdropGroupHeaders(target);
                    }
                }));
            }
        }

        private static bool IsBackdropGroupHeader(ComboBoxItem item)
        {
            return item?.Tag is string tag &&
                   tag.StartsWith(BackdropGroupHeaderTagPrefix, StringComparison.Ordinal);
        }

        private static bool HasBackdropGroupHeaders(ItemsControl comboBox)
        {
            return comboBox.Items.OfType<ComboBoxItem>().Any(IsBackdropGroupHeader);
        }

        /// <summary>亚克力 10 / 模糊是传统 AccentPolicy 效果，Windows 11 上仅作为兼容项保留。</summary>
        private static bool IsLegacyBackdropMode(string backdropName)
        {
            var mode = ParseBackdropMode(backdropName);
            return mode == WindowBackdropMode.Blur || mode == WindowBackdropMode.Acrylic10;
        }

        private static void InsertBackdropGroupHeaders(ItemsControl comboBox)
        {
            var modernIndex = FindBackdropItemIndex(comboBox, "Mica");
            if (modernIndex >= 0)
            {
                comboBox.Items.Insert(modernIndex, CreateBackdropGroupHeader("modern",
                    Properties.ThemeStrings.Theme_WindowBackdrop_GroupModern));
            }

            // 插入后索引会右移，这里重新查找一次，避免位置算错。
            var legacyIndex = FindBackdropItemIndex(comboBox, "Blur");
            if (legacyIndex >= 0)
            {
                comboBox.Items.Insert(legacyIndex, CreateBackdropGroupHeader("legacy",
                    Properties.ThemeStrings.Theme_WindowBackdrop_GroupLegacy));
            }
        }

        private static int FindBackdropItemIndex(ItemsControl comboBox, string tag)
        {
            for (var i = 0; i < comboBox.Items.Count; i++)
            {
                if (comboBox.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private static ComboBoxItem CreateBackdropGroupHeader(string group, string text)
        {
            return new ComboBoxItem
            {
                Content = text,
                Tag = BackdropGroupHeaderTagPrefix + group,
                IsEnabled = false,
                Focusable = false,
                FontSize = 11,
                Opacity = 0.7,
                Margin = new Thickness(0, 6, 0, 2),
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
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

        /// <summary>
        /// 状态变化后补写 DWM 原生系统背景属性（Win11 Mica/亚克力），不动 WindowChrome、
        /// 窗口底色与表面画刷，也不走 MicaHelper.Apply（它会重建 WindowChrome）。
        /// 传统亚克力不走这里：重设 AccentPolicy 必须先清零，DWM 会合成一帧黑底。
        /// </summary>
        public static void ReapplyNativeEffect(Window window, string backdropName)
        {
            if (window == null) return;

            var mode = ParseBackdropMode(backdropName);
            if (mode == WindowBackdropMode.None) return;

            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var version = Environment.OSVersion.Version;

            // 原生系统背景：直接写 DWM 属性。Mica 在 22523 之前走独立的 MICA_EFFECT 开关。
            int hr = -1;
            if (version >= Windows11SystemBackdropMinVersion)
            {
                int type = mode == WindowBackdropMode.Mica
                    ? 2
                    : mode == WindowBackdropMode.Tabbed
                        ? 4
                        : 3;
                hr = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref type, sizeof(int));
            }
            else if (mode == WindowBackdropMode.Mica && version >= Windows11MicaMinVersion)
            {
                int enabled = 1;
                hr = DwmSetWindowAttribute(hwnd, DwmwaMicaEffect, ref enabled, sizeof(int));
            }

            if (hr == 0)
            {
                SetDwmGlassFrameMargins(hwnd, -1, -1, -1, -1);
            }
        }

        private static bool TryApplyNativeBackdropDirect(
            Window window, HandyControl.Tools.BackdropType nativeType, bool isDark)
        {
            var hwnd = new WindowInteropHelper(window).EnsureHandle();
            if (hwnd == IntPtr.Zero) return false;

            ApplyImmersiveDarkMode(window, isDark);
            EnsureTransparentCompositionBackground(window);

            if (window is Ink_Canvas.Windows.HandyChromeWindow chromeWindow)
            {
                chromeWindow.SetChromeGlassMode(Ink_Canvas.Windows.ChromeGlassMode.Complete);
            }

            var version = Environment.OSVersion.Version;
            int hr = -1;
            if (version >= Windows11SystemBackdropMinVersion)
            {
                int backdropValue = nativeType switch
                {
                    HandyControl.Tools.BackdropType.Mica => 2,
                    HandyControl.Tools.BackdropType.Tabbed => 4,
                    _ => 3
                };
                hr = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdropValue, sizeof(int));
            }
            else if (nativeType == HandyControl.Tools.BackdropType.Mica && version >= Windows11MicaMinVersion)
            {
                int enabled = 1;
                hr = DwmSetWindowAttribute(hwnd, DwmwaMicaEffect, ref enabled, sizeof(int));
            }

            if (hr != 0)
            {
                return false;
            }

            SetDwmGlassFrameMargins(hwnd, -1, -1, -1, -1);
            return true;
        }

        /// <summary>
        /// 最大化/还原会改变 HWND 区域与 WindowChrome；传统 AccentPolicy 在这种
        /// 状态迁移后可能被 DWM 丢弃，需要显式重写。返回值表示本次是否仍为传统效果。
        /// </summary>
        public static bool ReapplyLegacyEffect(
            Window window, string backdropName, bool isDark, bool forceReset = false)
        {
            if (window == null) return false;

            var mode = ParseBackdropMode(backdropName);
            bool applied = mode == WindowBackdropMode.Blur
                ? TryApplyLegacyAccent(window, AccentStateBlurBehind, Colors.Transparent, forceReset)
                : TryApplyLegacyAccent(window, AccentStateAcrylicBlurBehind, GetLegacyAcrylicTint(isDark), forceReset);

            ApplyFrameChrome(window, applied);
            ApplyWindowCornerPreference(window);
            return applied;
        }

        private static bool TryApplyLegacyAccent(
            Window window, int accentState, Color tint, bool resetFirst = true)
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
                GradientColor = ToGradientColor(tint)
            };

            bool stateChanged = !AccentDragSessions.TryGetValue(window, out var existingSession)
                || existingSession.AccentState != accentState;
            // Win10 上直接在三态之间切换（如 模糊 3 -> 亚克力 4）DWM 会忽略新策略，
            // 先重置为 Disabled 再设置目标状态，切换才会真正生效。
            if (resetFirst || stateChanged)
            {
                SetAccentPolicy(hwnd, new AccentPolicy { AccentState = AccentStateDisabled });
            }

            var applied = SetAccentPolicy(hwnd, accent);
            if (applied)
            {
                TrackAccentForDrag(window, accent);
                Ink_Canvas.Windows.HandyWindowChromeHelper.ClearWindowRegionOnWin11(hwnd);
            }

            return applied;
        }

        /// <summary>AccentPolicy.GradientColor 为 AABBGGRR 排列。</summary>
        private static uint ToGradientColor(Color tint)
        {
            return ((uint)tint.A << 24) | ((uint)tint.B << 16) | ((uint)tint.G << 8) | tint.R;
        }

        #region 拖动时暂停亚克力

        private sealed class AccentDragSession
        {
            public bool AttachScheduled;
            public bool Attached;
            public bool Suspended;
            public int AccentState;
            public uint GradientColor;
            public long SuppressDragSuspendUntil;
        }

        private static readonly ConditionalWeakTable<Window, AccentDragSession> AccentDragSessions =
            new ConditionalWeakTable<Window, AccentDragSession>();

        /// <summary>
        /// Win10 默认在拖动/缩放期间暂停 AccentPolicy（背景无效果），松手后恢复；
        /// 开启“实时窗口效果”或 Win11 则保持实时。
        /// </summary>
        private static void TrackAccentForDrag(Window window, AccentPolicy accent)
        {
            var session = AccentDragSessions.GetValue(window, _ => new AccentDragSession());
            session.AccentState = accent.AccentState;
            session.GradientColor = accent.GradientColor;
            if (session.AttachScheduled) return;

            session.AttachScheduled = true;

            void TryAttach(object sender, EventArgs e)
            {
                var source = PresentationSource.FromVisual(window) as HwndSource;
                if (source == null)
                {
                    var hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd != IntPtr.Zero)
                    {
                        source = HwndSource.FromHwnd(hwnd);
                    }
                }

                if (source == null) return;

                window.Loaded -= TryAttach;
                window.SourceInitialized -= TryAttach;
                if (session.Attached) return;
                session.Attached = true;

                source.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    const int WmSysCommand = 0x0112;
                    const int ScMaximize = 0xF030;
                    const int ScRestore = 0xF120;

                    if (msg == WmSysCommand)
                    {
                        // 最大化/还原同样会走 size-move 循环，不能当成拖动去暂停背景效果。
                        int command = wParam.ToInt32() & 0xFFF0;
                        if (command == ScMaximize || command == ScRestore)
                        {
                            session.SuppressDragSuspendUntil = Environment.TickCount64 + 1200;
                        }

                        return IntPtr.Zero;
                    }

                    if (msg == WmEnterSizeMove)
                    {
                        if (session.Suspended || KeepRealtimeEffectsWhileDragging) return IntPtr.Zero;
                        if (window.WindowState == WindowState.Maximized) return IntPtr.Zero;
                        if (Environment.TickCount64 < session.SuppressDragSuspendUntil) return IntPtr.Zero;
                        if (session.AccentState != AccentStateAcrylicBlurBehind &&
                            session.AccentState != AccentStateBlurBehind)
                        {
                            return IntPtr.Zero;
                        }

                        session.Suspended = true;
                        // 先切 WPF 层（窗口底色/表面画刷），等这一帧真正渲染上屏后再停 AccentPolicy；
                        // 否则 DWM 可能先合成一帧“无模糊 + 透明窗口”的黑底，起拖时闪一下。
                        ApplyNoneBackdropSurface(window);
                        EventHandler firstFrame = null;
                        firstFrame = (sender, args) =>
                        {
                            CompositionTarget.Rendering -= firstFrame;
                            if (!session.Suspended) return;
                            window.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (!session.Suspended) return;
                                if (window.WindowState == WindowState.Maximized)
                                {
                                    // 实际进入的是最大化，恢复实时效果，不留“无效果”帧。
                                    session.Suspended = false;
                                    RestoreBackdropSurface(window);
                                    return;
                                }

                                // 等不透明表面这一帧真正被 DWM 合成上屏后再停 AccentPolicy，
                                // 否则会先露出一帧黑底（起拖时闪黑）。
                                DwmFlush();
                                SetAccentPolicy(hwnd, new AccentPolicy { AccentState = AccentStateDisabled });
                            }), System.Windows.Threading.DispatcherPriority.Loaded);
                        };
                        CompositionTarget.Rendering += firstFrame;
                    }
                    else if (msg == WmExitSizeMove && session.Suspended)
                    {
                        session.Suspended = false;
                        SetAccentPolicy(hwnd, new AccentPolicy { AccentState = AccentStateDisabled });
                        SetAccentPolicy(hwnd, new AccentPolicy
                        {
                            AccentState = session.AccentState,
                            GradientColor = session.GradientColor
                        });
                        RestoreBackdropSurface(window);
                    }

                    return IntPtr.Zero;
                });
            }

            window.Loaded += TryAttach;
            window.SourceInitialized += TryAttach;
            TryAttach(window, EventArgs.Empty);
        }

        private static void ClearAccentDragTracking(Window window)
        {
            if (AccentDragSessions.TryGetValue(window, out var session))
            {
                session.AccentState = AccentStateDisabled;
                session.Suspended = false;
            }
        }

        internal static bool IsLegacyAccentApplied(Window window)
        {
            if (window == null) return false;
            return AccentDragSessions.TryGetValue(window, out var session)
                && (session.AccentState == AccentStateAcrylicBlurBehind
                    || session.AccentState == AccentStateBlurBehind);
        }

        /// <summary>
        /// 把窗口临时切成“无效果”选项的视觉：表面画刷回退不透明主题色，
        /// 客户区与自绘标题栏使用 RegionBrush，和手动选择“无效果”时一致。
        /// </summary>
        private static void ApplyNoneBackdropSurface(Window window)
        {
            var isDark = ResolveIsDarkTheme();
            Ink_Canvas.Windows.SettingsViews.Handy.SettingsSurfaceResources.ReapplyAll(isDark, false);
            window.SetResourceReference(Control.BackgroundProperty, "RegionBrush");
            if (window is HandyControl.Controls.Window hcWindow)
            {
                hcWindow.SetResourceReference(
                    HandyControl.Controls.Window.NonClientAreaBackgroundProperty, "RegionBrush");
            }
        }

        /// <summary>拖动结束后恢复有背景时的透明底色与半透明表面画刷。</summary>
        private static void RestoreBackdropSurface(Window window)
        {
            var isDark = ResolveIsDarkTheme();
            Ink_Canvas.Windows.SettingsViews.Handy.SettingsSurfaceResources.ReapplyAll(isDark, true);
            window.Background = Brushes.Transparent;
            if (window is HandyControl.Controls.Window hcWindow)
            {
                hcWindow.NonClientAreaBackground = Brushes.Transparent;
            }
        }

        /// <summary>与设置页同一套深浅色判定：0 浅色 / 1 深色 / 2 跟随系统。</summary>
        private static bool ResolveIsDarkTheme()
        {
            var theme = Ink_Canvas.Windows.SettingsViews.Helpers.SettingsManager.Settings?.Appearance?.Theme ?? 2;
            if (theme == 0) return false;
            if (theme == 1) return true;

            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int value) return value == 0;
            }
            catch
            {
                // 读不到就按浅色处理。
            }

            return false;
        }

        #endregion




        /// <summary>
        /// AccentPolicy 亚克力与 Mica 的玻璃框要求相反：Win10 可调整大小的窗口若保留
        /// GlassFrameThickness=-1（DWM 扩展玻璃框），DWM 会用不透明系统边框底色盖住整个客户区，
        /// 亚克力完全不可见。这里把玻璃框归零，并确保 WPF 合成目标背景为透明。
        /// </summary>
        private static void PrepareLegacyAcrylicWindow(Window window)
        {
            if (window is Ink_Canvas.Windows.HandyChromeWindow chromeWindow)
            {
                chromeWindow.SetChromeGlassMode(Ink_Canvas.Windows.ChromeGlassMode.None);
            }
            else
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
            }

            EnsureTransparentCompositionBackground(window);
        }

        /// <summary>把 DWM 扩展玻璃框的四个边距清零，收回之前为 Mica/系统背景设置的 -1 玻璃框。</summary>
        private static void ResetDwmGlassFrame(IntPtr hwnd)
        {
            SetDwmGlassFrameMargins(hwnd, 0, 0, 0, 0);
        }

        private static void SetDwmGlassFrameMargins(IntPtr hwnd, int left, int right, int top, int bottom)
        {
            if (hwnd == IntPtr.Zero) return;

            try
            {
                var margins = new Margins
                {
                    Left = left,
                    Right = right,
                    Top = top,
                    Bottom = bottom
                };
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
            ClearAccentDragTracking(window);
        }

        /// <summary>Windows 11 22523 之前被 force 应用过的系统背景需要清理，避免与亚克力叠加。</summary>
        private static void RemoveNativeBackdrop(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                int none = 1;
                DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref none, sizeof(int));
                int disabled = 0;
                DwmSetWindowAttribute(hwnd, DwmwaMicaEffect, ref disabled, sizeof(int));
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
