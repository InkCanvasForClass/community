using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Newtonsoft.Json;
using OSVersionExtension;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;

namespace Ink_Canvas
{
    public class Settings
    {
        [JsonProperty("realtimeInk")]
        public RealtimeInkSettings RealtimeInk { get; set; } = new RealtimeInkSettings();

        [JsonProperty("updatePackageDefaultsMigrated")]
        public bool UpdatePackageDefaultsMigrated { get; set; }

        [JsonProperty("uinkDefaultMigrated", DefaultValueHandling = DefaultValueHandling.Populate)]
        public bool UInkDefaultMigrated { get; set; } = true;

        /// <summary>
        /// 是否已把「多线程墨迹 / 实时平滑 / 笔迹预测 / WindowChrome / RawInput 输入」
        /// 一次性迁移到新版本的推荐开启状态。
        /// </summary>
        [JsonProperty("inkPerformanceDefaultsMigrated")]
        public bool InkPerformanceDefaultsMigrated { get; set; }

        /// <summary>
        /// 是否已把旧版 RawInput/WinRT 布尔开关迁移到独立的后端与输入来源字段。
        /// </summary>
        [JsonProperty("inkWetInkArchitectureMigrated")]
        public bool InkWetInkArchitectureMigrated { get; set; }

        /// <summary>
        /// 是否已把旧版“画笔光标”设置迁移到“鼠标系统指针 / 自定义光标 + 手写笔圆点”。
        /// </summary>
        [JsonProperty("cursorSettingsMigrated")]
        public bool CursorSettingsMigrated { get; set; }

        /// <summary>
        /// 是否已把旧版默认工具栏图标（镂空）迁移到原版图标。
        /// </summary>
        [JsonProperty("toolbarOriginalIconDefaultMigrated")]
        public bool ToolbarOriginalIconDefaultMigrated { get; set; }

        /// <summary>
        /// 是否已把旧版笔锋下拉与互斥压感开关迁移到 Inkeys 风格的分设备笔宽模式。
        /// </summary>
        [JsonProperty("brushTipModesMigrated")]
        public bool BrushTipModesMigrated { get; set; }

        [JsonProperty("advanced")]
        public Advanced Advanced { get; set; } = new Advanced();

        [JsonProperty("appearance")]
        public Appearance Appearance { get; set; } = new Appearance();

        [JsonProperty("automation")]
        public Automation Automation { get; set; } = new Automation();

        [JsonProperty("behavior")]
        public PowerPointSettings PowerPointSettings { get; set; } = new PowerPointSettings();

        [JsonProperty("canvas")]
        public Canvas Canvas { get; set; } = new Canvas();

        [JsonProperty("gesture")]
        public Gesture Gesture { get; set; } = new Gesture();

        private InputSettings _input = new InputSettings();

        /// <summary>触摸输入栈配置（RawInput / WPF 二选一）。旧配置缺字段或显式 null 时回退默认值。</summary>
        [JsonProperty("input")]
        public InputSettings Input
        {
            get => _input ?? (_input = new InputSettings());
            set => _input = value;
        }

        [JsonProperty("inkToShape")]
        public InkToShape InkToShape { get; set; } = new InkToShape();

        [JsonProperty("startup")]
        public Startup Startup { get; set; } = new Startup();

        [JsonProperty("randSettings")]
        public RandSettings RandSettings { get; set; } = new RandSettings();

        [JsonProperty("modeSettings")]
        public ModeSettings ModeSettings { get; set; } = new ModeSettings();

        [JsonProperty("camera")]
        public CameraSettings Camera { get; set; } = new CameraSettings();

        [JsonProperty("dlass")]
        public DlassSettings Dlass { get; set; } = new DlassSettings();

        [JsonProperty("upload")]
        public UploadSettings Upload { get; set; } = new UploadSettings();

        [JsonProperty("security")]
        public Security Security { get; set; } = new Security();

        [JsonProperty("notification")]
        public NotificationSettings Notification { get; set; } = new NotificationSettings();

        [JsonProperty("timer")]
        public TimerSettings Timer { get; set; } = new TimerSettings();

        [JsonProperty("toolbar")]
        public ToolbarLayoutSettings Toolbar { get; set; } = new ToolbarLayoutSettings();

        [JsonProperty("toolbarConfigName")]
        public string ToolbarConfigName { get; set; } = "default";

        [JsonProperty("boardToolbarConfigName")]
        public string BoardToolbarConfigName { get; set; } = "default";

        [JsonProperty("videoBoothToolbarConfigName")]
        public string VideoBoothToolbarConfigName { get; set; } = "default";

        /// <summary>
        /// 是否已把视频展台的基础书写工具（套索、漫游、笔、橡皮、撤销、重做）
        /// 补齐到视频展台工具栏配置中。只迁移一次，用户之后删除组件不会再次补回。
        /// </summary>
        [JsonProperty("videoBoothAnnotationToolsMigrated")]
        public bool VideoBoothAnnotationToolsMigrated { get; set; } = false;

        /// <summary>
        /// 是否已把视频展台专用组件（拍照/旋转/矫正/展台菜单）播种到白板工具栏右侧分组。
        /// 只播种一次：用户之后手动删除这些组件，不会再次自动加回。
        /// </summary>
        [JsonProperty("boothToolbarSeeded")]
        public bool BoothToolbarSeeded { get; set; } = false;

        /// <summary>
        /// 是否已把独立的「展开」组件播种到右侧区域最左侧（仅播一次，删除后不再补回）。
        /// </summary>
        [JsonProperty("boothExpandToolbarSeeded")]
        public bool BoothExpandToolbarSeeded { get; set; } = false;

        /// <summary>
        /// 是否已把「导入」组件播种到中间栏展台分组（仅播一次，删除后不再补回）。
        /// 与 BoothToolbarSeeded 分开，保证老用户升级后也能看到新增的展台导入按钮。
        /// </summary>
        [JsonProperty("boothImportToolbarSeeded")]
        public bool BoothImportToolbarSeeded { get; set; } = false;

        /// <summary>
        /// 是否已把独立的「扫描」组件播种到中间栏展台分组（仅播一次，老用户升级保障）。
        /// </summary>
        [JsonProperty("boothScanToolbarSeeded")]
        public bool BoothScanToolbarSeeded { get; set; } = false;

        /// <summary>
        /// 是否已把独立的「导出」组件播种到中间栏展台分组（仅播一次，老用户升级保障）。
        /// </summary>
        [JsonProperty("boothExportToolbarSeeded")]
        public bool BoothExportToolbarSeeded { get; set; } = false;

        [JsonProperty("performance")]
        public PerformanceSettings Performance { get; set; } = new PerformanceSettings();

        [JsonProperty("miniWhiteboard")]
        public MiniWhiteboardSettings MiniWhiteboard { get; set; } = new MiniWhiteboardSettings();
    }

    /// <summary>
    /// WPF 自绘湿墨的实时处理选项，独立于输入来源和湿墨后端保存。
    /// 未显式写入时回退旧版 RawInput/Advanced 字段，保证旧配置兼容。
    /// </summary>
    public class RealtimeInkSettings
    {
        private bool _smoothingEnabled = true;
        private bool _predictionEnabled;
        private bool _multithreadedRendering = true;

        [JsonProperty("smoothingEnabled")]
        public bool SmoothingEnabled
        {
            get => _smoothingEnabled;
            set
            {
                _smoothingEnabled = value;
                HasExplicitSmoothing = true;
            }
        }

        [JsonProperty("predictionEnabled")]
        public bool PredictionEnabled
        {
            get => _predictionEnabled;
            set
            {
                _predictionEnabled = value;
                HasExplicitPrediction = true;
            }
        }

        [JsonProperty("multithreadedRendering")]
        public bool MultithreadedRendering
        {
            get => _multithreadedRendering;
            set
            {
                _multithreadedRendering = value;
                HasExplicitMultithreaded = true;
            }
        }

        [JsonIgnore] internal bool HasExplicitSmoothing { get; private set; }
        [JsonIgnore] internal bool HasExplicitPrediction { get; private set; }
        [JsonIgnore] internal bool HasExplicitMultithreaded { get; private set; }
    }

    public class PerformanceSettings
    {
        [JsonProperty("isMonitoringEnabled")]
        public bool IsMonitoringEnabled { get; set; } = false;

        [JsonProperty("history")]
        public List<PerformanceRunRecord> History { get; set; } = new List<PerformanceRunRecord>();

        [JsonProperty("deviceScore")]
        public int DeviceScore { get; set; } = -1;

        [JsonProperty("cpuScore")]
        public int CpuScore { get; set; } = -1;

        [JsonProperty("memoryScore")]
        public int MemoryScore { get; set; } = -1;

        [JsonProperty("diskScore")]
        public int DiskScore { get; set; } = -1;

        [JsonProperty("lastTestTime")]
        public string LastTestTime { get; set; } = string.Empty;
    }

    /// <summary>
    /// One session record in Configs/PerformanceHistory.json.
    /// Default serialization omits zeros/nulls so normal CPU history stays compact.
    /// Super-detailed realtime-ink fields are only populated when Debug 页开关开启.
    /// </summary>
    public class PerformanceRunRecord
    {
        [JsonProperty("startTime")]
        public string StartTime { get; set; } = string.Empty;

        [JsonProperty("endTime")]
        public string EndTime { get; set; } = string.Empty;

        [JsonProperty("durationSeconds", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double DurationSeconds { get; set; }

        [JsonProperty("avgCpuPercent", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double AvgCpuPercent { get; set; }

        [JsonProperty("peakCpuPercent", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double PeakCpuPercent { get; set; }

        [JsonProperty("avgMemoryMb", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double AvgMemoryMb { get; set; }

        [JsonProperty("peakMemoryMb", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double PeakMemoryMb { get; set; }

        [JsonProperty("sampleCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int SampleCount { get; set; }

        // —— 墨迹平滑摘要（性能页历史展示用；不含逐条 stage sample）——
        [JsonProperty("smoothingSampleCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int SmoothingSampleCount { get; set; }

        [JsonProperty("smoothingAvgTotalMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double SmoothingAvgTotalMs { get; set; }

        [JsonProperty("smoothingMaxTotalMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double SmoothingMaxTotalMs { get; set; }

        [JsonProperty("smoothingAvgBezierMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double SmoothingAvgBezierMs { get; set; }

        [JsonProperty("smoothingAvgResampleMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double SmoothingAvgResampleMs { get; set; }

        [JsonProperty("smoothingAvgInputPoints", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double SmoothingAvgInputPoints { get; set; }

        [JsonProperty("smoothingAvgOutputPoints", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double SmoothingAvgOutputPoints { get; set; }

        // —— 以下字段仅 Debug 页「实时笔迹详细调试日志」开启时写入 ——
        [JsonProperty("realtimeInkStrokeCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkStrokeCount { get; set; }

        [JsonProperty("realtimeInkInputEventCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkInputEventCount { get; set; }

        [JsonProperty("realtimeInkRawInputPointCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkRawInputPointCount { get; set; }

        [JsonProperty("realtimeInkAddedPointCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkAddedPointCount { get; set; }

        [JsonProperty("realtimeInkRedrawCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkRedrawCount { get; set; }

        [JsonProperty("realtimeInkCommitCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkCommitCount { get; set; }

        [JsonProperty("realtimeInkForceRedrawCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkForceRedrawCount { get; set; }

        [JsonProperty("realtimeInkTotalInputProcessingMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkTotalInputProcessingMs { get; set; }

        [JsonProperty("realtimeInkMaxInputProcessingMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkMaxInputProcessingMs { get; set; }

        [JsonProperty("realtimeInkTotalRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkTotalRedrawMs { get; set; }

        [JsonProperty("realtimeInkMaxRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkMaxRedrawMs { get; set; }

        [JsonProperty("realtimeInkFrameWaitSampleCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkFrameWaitSampleCount { get; set; }

        [JsonProperty("realtimeInkTotalFrameWaitMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkTotalFrameWaitMs { get; set; }

        [JsonProperty("realtimeInkMaxFrameWaitMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkMaxFrameWaitMs { get; set; }

        [JsonProperty("realtimeInkSlowInputOver1MsCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkSlowInputOver1MsCount { get; set; }

        [JsonProperty("realtimeInkSlowRedrawOver1MsCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkSlowRedrawOver1MsCount { get; set; }

        [JsonProperty("realtimeInkSlowRedrawOver3MsCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkSlowRedrawOver3MsCount { get; set; }

        [JsonProperty("realtimeInkSlowRedrawOver5MsCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkSlowRedrawOver5MsCount { get; set; }

        [JsonProperty("realtimeInkNormalRedrawCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkNormalRedrawCount { get; set; }

        [JsonProperty("realtimeInkTotalNormalRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkTotalNormalRedrawMs { get; set; }

        [JsonProperty("realtimeInkMaxNormalRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkMaxNormalRedrawMs { get; set; }

        [JsonProperty("realtimeInkTotalForceRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkTotalForceRedrawMs { get; set; }

        [JsonProperty("realtimeInkMaxForceRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkMaxForceRedrawMs { get; set; }

        [JsonProperty("realtimeInkTotalCommitRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkTotalCommitRedrawMs { get; set; }

        [JsonProperty("realtimeInkMaxCommitRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkMaxCommitRedrawMs { get; set; }

        [JsonProperty("realtimeInkActiveRedrawCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long RealtimeInkActiveRedrawCount { get; set; }

        [JsonProperty("realtimeInkTotalActiveRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkTotalActiveRedrawMs { get; set; }

        [JsonProperty("realtimeInkMaxActiveRedrawMs", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double RealtimeInkMaxActiveRedrawMs { get; set; }

        [JsonProperty("realtimeInkByInputKind", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, RealtimeInkInputPerformanceSnapshot> RealtimeInkByInputKind { get; set; }

        [JsonProperty("realtimeInkSlowEvents", NullValueHandling = NullValueHandling.Ignore)]
        public List<RealtimeInkSlowEventSnapshot> RealtimeInkSlowEvents { get; set; }
    }

    public class NotificationSettings
    {
        [JsonProperty("isAnnouncementEnabled")]
        public bool IsAnnouncementEnabled { get; set; } = true;

        [JsonProperty("isDynamicNotificationEnabled")]
        public bool IsDynamicNotificationEnabled { get; set; } = true;

        [JsonProperty("isWindowsToastEnabled")]
        public bool IsWindowsToastEnabled { get; set; } = true;

        [JsonProperty("isForcePopupEnabled")]
        public bool IsForcePopupEnabled { get; set; } = true;

        [JsonIgnore]
        public string AnnouncementApiBaseUrl => "https://dev-api.dy.ci/api/announcement/client/announcements/";

        [JsonIgnore]
        public string AnnouncementWebSocketUrl => string.Empty;

        [JsonIgnore]
        public string AnnouncementSoftwareToken => "092fb28012b3985e2b84341c0643eab0";

        public const string BuiltInSoftwareToken = "492e41ea8eb61fc9a1d336b3852a4478";

        [JsonProperty("placement")]
        public string Placement { get; set; } = "TopCenter";

        [JsonProperty("animationMode")]
        public string AnimationMode { get; set; } = "Standard";

        [JsonProperty("updateDurationSeconds")]
        public int UpdateDurationSeconds { get; set; } = 3;

        [JsonProperty("urgentDurationSeconds")]
        public int UrgentDurationSeconds { get; set; } = 10;

        [JsonProperty("importantDurationSeconds")]
        public int ImportantDurationSeconds { get; set; } = 10;

        [JsonProperty("reminderDurationSeconds")]
        public int ReminderDurationSeconds { get; set; } = 10;

        [JsonProperty("otherDurationSeconds")]
        public int OtherDurationSeconds { get; set; } = 5;

        [JsonProperty("readAnnouncementIds")]
        public List<string> ReadAnnouncementIds { get; set; } = new List<string>();

        [JsonProperty("isDictationDoNotDisturbEnabled")]
        public bool IsDictationDoNotDisturbEnabled { get; set; } = false;

        [JsonProperty("isDictationDoNotDisturbInPPTEnabled")]
        public bool IsDictationDoNotDisturbInPPTEnabled { get; set; } = true;

        [JsonProperty("isDictationDoNotDisturbInWhiteboardEnabled")]
        public bool IsDictationDoNotDisturbInWhiteboardEnabled { get; set; } = true;
    }

    public class TimerSettings
    {
        [JsonProperty("isOpenTransparency")]
        public bool IsOpenTransparency { get; set; } = true;
    }

    public class Security
    {
        [JsonProperty("passwordEnabled")]
        public bool PasswordEnabled { get; set; } = false;
        [JsonProperty("passwordSalt")]
        public string PasswordSalt { get; set; } = "";
        [JsonProperty("passwordHash")]
        public string PasswordHash { get; set; } = "";
        [JsonProperty("totpEnabled")]
        public bool TotpEnabled { get; set; } = false;
        [JsonProperty("totpSecret")]
        public string TotpSecret { get; set; } = "";
        [JsonProperty("totpOnlyMode")]
        public bool TotpOnlyMode { get; set; } = false;
        [JsonProperty("requirePasswordOnExit")]
        public bool RequirePasswordOnExit { get; set; } = false;
        [JsonProperty("requirePasswordOnEnterSettings")]
        public bool RequirePasswordOnEnterSettings { get; set; } = false;
        [JsonProperty("requirePasswordOnResetConfig")]
        public bool RequirePasswordOnResetConfig { get; set; } = false;
        [JsonProperty("requirePasswordOnModifyOrClearNameList")]
        public bool RequirePasswordOnModifyOrClearNameList { get; set; } = false;
        [JsonProperty("enableProcessProtection")]
        public bool EnableProcessProtection { get; set; } = true;

        [JsonProperty("usbVerificationEnabled")]
        public bool UsbVerificationEnabled { get; set; } = false;
        [JsonProperty("usbAuthorizedSns")]
        public string UsbAuthorizedSns { get; set; } = "";
    }

    /// <summary>
    /// 触摸输入栈设置。
    /// <para>默认使用 TouchSuite.RawInput 共享库直接解析 HID 触摸报文；
    /// 关闭后整体退回 WPF 内置触摸输入（画布墨迹、工具栏点击都由 WPF 处理）。</para>
    /// </summary>
    public class InputSettings
    {
        /// <summary>是否启用 RawInput 输入栈。false = 完全使用 WPF 原生触摸。</summary>
        [JsonProperty("useRawInputStack")]
        public bool UseRawInputStack { get; set; } = true;

        /// <summary>
        /// 输入来源偏好。与湿墨后端独立保存；WinRT 生效时运行时改用 WmPointer，
        /// 但不覆盖这里保存的 WPF/RawInput 选择。
        /// </summary>
        [JsonProperty("inputProvider")]
        public InkInputProvider? InputProvider { get; set; }

        /// <summary>
        /// 使用独立 UAC helper 读取 RawInput，并通过共享内存把报文交给主进程。
        /// 关闭后回退到当前进程内 RawInput 线程。
        /// </summary>
        [JsonProperty("useRawInputHelper")]
        public bool UseRawInputHelper { get; set; } = true;

        /// <summary>
        /// 因启用 WinRT InkPresenter 而临时停用了 RawInput。
        /// 关闭 WinRT 墨迹时据此恢复用户原来的 RawInput 选择。
        /// </summary>
        [JsonProperty("rawInputSuspendedForWinRTInk")]
        public bool RawInputSuspendedForWinRTInk { get; set; } = false;

        /// <summary>输入模式（0=WPF 原生，1=RawInput）。仅用于设置页下拉框，持久化仍走 UseRawInputStack。</summary>
        [JsonIgnore]
        public int Mode
        {
            get => InputProvider.HasValue
                ? InputProvider == InkInputProvider.RawInput ? 1 : 0
                : UseRawInputStack ? 1 : 0;
            set
            {
                UseRawInputStack = value == 1;
                InputProvider = value == 1 ? InkInputProvider.RawInput : InkInputProvider.Wpf;
            }
        }

        /// <summary>
        /// 鼠标是否也由 RawInput 驱动画布落笔。关闭则鼠标完全交给 WPF。
        /// 工具栏、菜单、侧边栏始终由 WPF 处理，不受此开关影响。
        /// </summary>
        [JsonProperty("useRawInputMouse")]
        public bool UseRawInputMouse { get; set; } = true;

        /// <summary>
        /// 多鼠标同时书写：≥2 只鼠标在同一时间段活动时，每只鼠标独立落笔。
        /// 开启后会临时隐藏并钉住系统指针，退出书写状态后自动恢复。
        /// 默认关闭：多鼠标判定容易把触控板/虚拟鼠标算进来，误开启会让系统指针被钉住、
        /// 整个 UI 都点不动，需要用户明确开启。
        /// </summary>
        [JsonProperty("multiMouseWriting")]
        public bool MultiMouseWriting { get; set; }

        /// <summary>
        /// raw 输入的实时墨迹平滑（TouchSuite.Ink / Inkeys 同款：滑动平均 + 弹簧阻尼 + 固定率重采样）。
        /// 书写过程中平滑，抬手提交的就是平滑轨迹，收笔后不再整笔替换。默认开启。
        /// </summary>
        [JsonProperty("rawInputRealtimeSmoothing")]
        public bool RawInputRealtimeSmoothing { get; set; } = true;

        /// <summary>
        /// raw 实时墨迹的曲率感知前向预测：按运动趋势向前补一小段预测笔迹，进一步降低跟手延迟。
        /// 预测只画在独立的预测层，不写入提交点；关闭后只显示设备已上报的采样点。
        /// 默认关闭：预测只用于补偿平滑/合成延迟，开启前需先确认甩尾可接受。
        /// </summary>
        [JsonProperty("rawInputRealtimePrediction")]
        public bool RawInputRealtimePrediction { get; set; } = false;

        /// <summary>
        /// 忽略上层应用，画布持续输入：raw 触摸/鼠标不再判断输入点是否落在画布上
        /// （含被其他应用窗口盖住的区域），一律按画布书写落笔。
        /// 默认关闭：保留命中判定，侧边栏、工具栏、其他窗口保持各自的输入行为。
        /// </summary>
        [JsonProperty("continuousCanvasInput")]
        public bool ContinuousCanvasInput { get; set; }

        /// <summary>右上角调试 HUD 是否显示输入调试行。</summary>
        [JsonProperty("showInputDebug")]
        public bool ShowInputDebug { get; set; } = false;

        /// <summary>Raw 尺寸覆盖窗保存的快捷值。</summary>
        [JsonProperty("rawSizeOverridePresets")]
        public List<RawSizeOverridePreset> RawSizeOverridePresets { get; set; } = new List<RawSizeOverridePreset>();
    }

    public class RawSizeOverridePreset
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        /// <summary>0 = DIP，1 = raw 计数。</summary>
        [JsonProperty("mode")] public int Mode { get; set; }
        [JsonProperty("width")] public double Width { get; set; }
        [JsonProperty("height")] public double Height { get; set; }

        [JsonIgnore]
        public string Display => $"{(string.IsNullOrWhiteSpace(Name) ? "未命名" : Name)}  {Width:0.#}×{Height:0.#} {(Mode == 1 ? "raw" : "DIP")}";
    }

    public class HudDisplaySettings
    {
        [JsonProperty("showWindowFrames")]
        public bool ShowWindowFrames { get; set; } = true;

        [JsonProperty("showProcessFrameRate")]
        public bool ShowProcessFrameRate { get; set; } = true;

        [JsonProperty("showCanvasFrameRate")]
        public bool ShowCanvasFrameRate { get; set; } = true;

        [JsonProperty("showToolbarFrameRate")]
        public bool ShowToolbarFrameRate { get; set; } = true;

        [JsonProperty("showMenuFrameRate")]
        public bool ShowMenuFrameRate { get; set; } = true;

        [JsonProperty("showSettingsFrameRate")]
        public bool ShowSettingsFrameRate { get; set; } = true;

        [JsonProperty("showInputPath")]
        public bool ShowInputPath { get; set; } = true;

        [JsonProperty("showCanvasBackend")]
        public bool ShowCanvasBackend { get; set; } = true;

        [JsonProperty("showWpfSurface")]
        public bool ShowWpfSurface { get; set; } = true;

        [JsonProperty("showRecognitionEngine")]
        public bool ShowRecognitionEngine { get; set; } = true;

        [JsonProperty("showEnvironment")]
        public bool ShowEnvironment { get; set; } = true;

        [JsonProperty("showInkRuntime")]
        public bool ShowInkRuntime { get; set; } = true;

        [JsonProperty("showGpuInk")]
        public bool ShowGpuInk { get; set; } = true;

        [JsonProperty("showMemory")]
        public bool ShowMemory { get; set; } = true;
    }

    public class Canvas
    {
        /// <summary>
        /// 湿墨后端偏好。为空时由旧版 UseWinRTInk/UseRawInputStack/笔锋设置推导，
        /// 便于旧配置和测试夹具继续按旧方式工作。
        /// </summary>
        [JsonProperty("wetInkBackend")]
        public WetInkBackend? WetInkBackend { get; set; }

        /// <summary>
        /// WinRT 湿墨后端下激光笔的回退方式：WPF 自绘霓虹或 WPF InkCanvas 原生湿墨。
        /// 默认保持现有 WPF 自绘霓虹路径。
        /// </summary>
        [JsonProperty("winRtLaserWetBackend")]
        public WinRtLaserWetBackend WinRtLaserWetBackend { get; set; } = WinRtLaserWetBackend.SelfDrawn;

        [JsonProperty("inkWidth")]
        public double InkWidth { get; set; } = 2.5;

        [JsonProperty("highlighterWidth")]
        public double HighlighterWidth { get; set; } = 20;

        [JsonProperty("highlighterOverlapEnabled")]
        public bool HighlighterOverlapEnabled { get; set; } = false;

        [JsonProperty("inkAlpha")]
        public double InkAlpha { get; set; } = 255;

        [JsonProperty("highlighterAlpha")]
        public double HighlighterAlpha { get; set; } = 255;

        /// <summary>旧版统一的光标显示开关，仅保留用于首次启动迁移。</summary>
        [JsonProperty("isShowCursor")]
        public bool IsShowCursor { get; set; }

        /// <summary>
        /// 鼠标在画笔模式下的光标：0 系统鼠标指针，1 用户自定义光标，2 内置画笔图标（Pen.cur，默认）。
        /// </summary>
        [JsonProperty("mouseCursorType")]
        public int MouseCursorType { get; set; } = 2;

        /// <summary>鼠标自定义光标文件路径（MouseCursorType == 1 时使用）。</summary>
        [JsonProperty("customMouseCursorPath")]
        public string CustomMouseCursorPath { get; set; } = "";

        /// <summary>
        /// 数位板笔（手写笔）在画笔模式下的光标：
        /// 0 随笔尖圆点（默认），1 系统指针，2 内置画笔图标（Pen.cur），3 自定义光标，4 隐藏光标。
        /// </summary>
        [JsonProperty("stylusCursorType")]
        public int StylusCursorType { get; set; } = 0;

        /// <summary>数位板笔自定义光标文件路径（StylusCursorType == 3 时使用）。</summary>
        [JsonProperty("customStylusCursorPath")]
        public string CustomStylusCursorPath { get; set; } = "";

        /// <summary>
        /// 触摸屏在画笔模式下的光标：
        /// 0 隐藏光标（默认），1 随笔尖圆点，2 系统指针，3 内置画笔图标（Pen.cur），4 自定义光标。
        /// </summary>
        [JsonProperty("touchCursorType")]
        public int TouchCursorType { get; set; } = 0;

        /// <summary>触摸屏自定义光标文件路径（TouchCursorType == 4 时使用）。</summary>
        [JsonProperty("customTouchCursorPath")]
        public string CustomTouchCursorPath { get; set; } = "";

        /// <summary>旧版画笔光标类型，仅保留用于首次启动迁移。</summary>
        [JsonProperty("penCursorType")]
        public int PenCursorType { get; set; } = 1;

        /// <summary>旧版自定义画笔光标路径，仅保留用于首次启动迁移。</summary>
        [JsonProperty("customPenCursorPath")]
        public string CustomPenCursorPath { get; set; } = "";
        /// <summary>旧版笔锋存储值（兼容迁移/插件）：0 基于点集，1 基于速率，2 关闭，3 实时笔锋。</summary>
        [JsonProperty("inkStyle")]
        public int InkStyle { get; set; } = 3;

        /// <summary>鼠标与普通（无压感）触摸笔锋模式：0 模拟笔锋，1 固定粗细。</summary>
        [JsonProperty("pointerBrushTipMode")]
        public int PointerBrushTipMode { get; set; } = 0;

        /// <summary>手写笔与压感触摸屏笔宽模式：0 硬件压感（推荐），1 模拟笔锋，2 固定粗细。</summary>
        [JsonProperty("penPressureWidthMode")]
        public int PenPressureWidthMode { get; set; } = 0;
        [JsonProperty("eraserSize")]
        public int EraserSize { get; set; } = 2;
        [JsonProperty("eraserType")]
        public int EraserType { get; set; } // 0 - 图标切换模式      1 - 面积擦     2 - 线条擦
        [JsonProperty("eraserShapeType")]
        public int EraserShapeType { get; set; } = 1; // 0 - 圆形擦  1 - 黑板擦（默认）
        [JsonProperty("hideStrokeWhenSelecting")]
        public bool HideStrokeWhenSelecting { get; set; } = true;

        /// <summary>默认冻结模式：true 定格屏幕背景，false 冻结当前墨迹。</summary>
        [JsonProperty("freezeBackgroundByDefault")]
        public bool FreezeBackgroundByDefault { get; set; } = true;
        [JsonProperty("useAsyncInkSmoothing")]
        public bool UseAsyncInkSmoothing { get; set; } = true; // 默认启用异步墨迹平滑
        [JsonProperty("useHardwareAcceleration")]
        public bool UseHardwareAcceleration { get; set; } = true; // 默认启用硬件加速
        [JsonProperty("inkSmoothingQuality")]
        public int InkSmoothingQuality { get; set; } = 2; // 0-低质量高性能, 1-平衡, 2-高质量低性能，默认为高质量
        [JsonProperty("maxConcurrentSmoothingTasks")]
        public int MaxConcurrentSmoothingTasks { get; set; } // 0表示自动检测CPU核心数
        [JsonProperty("clearCanvasAndClearTimeMachine")]
        public bool ClearCanvasAndClearTimeMachine { get; set; }
        /// <summary>长按撤销按钮约 0.8 秒清空画布（默认关闭，快速点击仍是普通撤销）。</summary>
        [JsonProperty("enableLongPressUndoClear")]
        public bool EnableLongPressUndoClear { get; set; } = false;
        /// <summary>长按撤销清屏后是否在通知中心发送提示（默认开启）。</summary>
        [JsonProperty("notifyAfterLongPressUndoClear")]
        public bool NotifyAfterLongPressUndoClear { get; set; } = true;
        [JsonProperty("enablePressureTouchMode")]
        public bool EnablePressureTouchMode { get; set; } // 是否启用压感触屏模式
        [JsonProperty("disablePressure")]
        public bool DisablePressure { get; set; } // 是否屏蔽压感
        [JsonProperty("autoStraightenLine")]
        public bool AutoStraightenLine { get; set; } = true; // 是否启用直线自动拉直
        [JsonProperty("autoStraightenLineThreshold")]
        public int AutoStraightenLineThreshold { get; set; } = 80; // 直线自动拉直的长度阈值（像素）
        [JsonProperty("highPrecisionLineStraighten")]
        public bool HighPrecisionLineStraighten { get; set; } = true; // 是否启用高精度直线拉直
        [JsonProperty("pauseStraightenLine")]
        public bool PauseStraightenLine { get; set; } = false; // 是否启用停顿拉直（书写中停顿时自动拉直笔画）
        [JsonProperty("pauseStraightenDelay")]
        public int PauseStraightenDelay { get; set; } = 300; // 停顿拉直触发延迟（毫秒）
        [JsonProperty("lineEndpointSnapping")]
        public bool LineEndpointSnapping { get; set; } = true; // 是否启用直线端点吸附
        [JsonProperty("lineEndpointSnappingThreshold")]
        public int LineEndpointSnappingThreshold { get; set; } = 15; // 直线端点吸附的距离阈值（像素）
        [JsonProperty("usingWhiteboard")]
        public bool UsingWhiteboard { get; set; }
        [JsonProperty("customBackgroundColor")]
        public string CustomBackgroundColor { get; set; } = "#162924";
        /// <summary>背景样式：0=纯色，1=点阵，2=网格（对应 UInk background.pattern）。</summary>
        [JsonProperty("customBackgroundPattern")]
        public int CustomBackgroundPattern { get; set; } = 0;
        [JsonProperty("hyperbolaAsymptoteOption")]
        public OptionalOperation HyperbolaAsymptoteOption { get; set; } = OptionalOperation.Ask;
        [JsonProperty("isCompressPicturesUploaded")]
        public bool IsCompressPicturesUploaded { get; set; }
        [JsonProperty("enablePalmEraser")]
        public bool EnablePalmEraser { get; set; } = true;
        /// <summary>实验性：启用 WinRT 系统墨迹管线（CoreInkIndependentInputSource + 系统 Wet Ink），关闭时回退 WPF 原生墨迹。</summary>
        [JsonProperty("useWinRTInk")]
        public bool UseWinRTInk { get; set; } = false;
        /// <summary>
        /// 点击几何/图形工具时立即进入 shape 状态并打开图形菜单。
        /// 未选择具体图形就关闭菜单时恢复原工具；选择图形后保持 shape 状态。
        /// </summary>
        [JsonProperty("shapeButtonClickEntersShapeMode")]
        public bool ShapeButtonClickEntersShapeMode { get; set; } = false;
        [JsonProperty("palmEraserSensitivity")]
        public int PalmEraserSensitivity { get; set; } = 0; // 已废弃：仅用于兼容旧配置，运行时不再读取

        /// <summary>
        /// 手掌判定阈值的相对位置：0 = 手指面积、1 = 手掌面积、0.5 = 自动中值。
        /// 有面积校准时换算成面积阈值，没有校准时按笔宽推算。
        /// </summary>
        [JsonProperty("palmAreaThresholdRatio")]
        public double PalmAreaThresholdRatio { get; set; } = 0.5;

        /// <summary>手掌擦随触摸尺寸：开启时按接触面积擦除，关闭时使用手掌标定大小。</summary>
        [JsonProperty("palmFollowSize")]
        public bool PalmFollowSize { get; set; } = true;

        /// <summary>擦除区大小限制：0 不限、1 不小于手掌标定面积、2 不超过手掌标定面积。</summary>
        [JsonProperty("palmSizeLimit")]
        public int PalmSizeLimit { get; set; } = 1;

        /// <summary>手掌擦启用压感：低于 1× 压感缩小，高于它会放大到满压倍率。</summary>
        [JsonProperty("palmPressureEnabled")]
        public bool PalmPressureEnabled { get; set; } = false;

        [JsonProperty("palmPressureThreshold")]
        public double PalmPressureThreshold { get; set; } = 0.5;

        [JsonProperty("palmPressureMaxGain")]
        public double PalmPressureMaxGain { get; set; } = 2.0;

        /// <summary>同一次按压内擦除区只增不减。</summary>
        [JsonProperty("palmLockSize")]
        public bool PalmLockSize { get; set; } = false;

        /// <summary>在标定倍率上再乘的 K 倍率（0.5~2）。</summary>
        [JsonProperty("palmSizeMultiplier")]
        public double PalmSizeMultiplier { get; set; } = 1.0;

        /// <summary>面积判定：触摸屏上报接触宽高时，按接触面积区分手掌与手指。</summary>
        [JsonProperty("palmAreaDetectionEnabled")]
        public bool PalmAreaDetectionEnabled { get; set; } = true;

        /// <summary>多点判定：触摸屏只报坐标、不报接触尺寸时，用同时落下的多个触点判手掌。</summary>
        [JsonProperty("palmMultiTouchEnabled")]
        public bool PalmMultiTouchEnabled { get; set; } = false;

        /// <summary>高级设置：对压感和接触尺寸做平滑，减少擦除区闪动。</summary>
        [JsonProperty("palmSmoothJitter")]
        public bool PalmSmoothJitter { get; set; } = true;

        /// <summary>手掌擦长宽比来源：Contact / Trace / Custom。</summary>
        [JsonProperty("palmAspectSource")]
        public string PalmAspectSource { get; set; } = "Custom";

        /// <summary>自定义手掌擦长宽比 W。</summary>
        [JsonProperty("palmAspectW")]
        public double PalmAspectW { get; set; } = 9;

        /// <summary>自定义手掌擦长宽比 H。</summary>
        [JsonProperty("palmAspectH")]
        public double PalmAspectH { get; set; } = 14;

        /// <summary>Raw HID 宽高换算方式：Stretch（按屏幕拉伸）/ Isotropic（等比例 1:1）。</summary>
        [JsonProperty("palmHidSizeScale")]
        public string PalmHidSizeScale { get; set; } = "Stretch";

        /// <summary>多点判定的最少触点数（2~5）。</summary>
        [JsonProperty("palmMultiTouchMinimumContacts")]
        public int PalmMultiTouchMinimumContacts { get; set; } = 3;

        /// <summary>多点判定的按下时间窗（毫秒）。</summary>
        [JsonProperty("palmMultiTouchWindowMs")]
        public int PalmMultiTouchWindowMs { get; set; } = 200;

        /// <summary>多点判定的手掌范围倍率（1~2）。</summary>
        [JsonProperty("palmMultiTouchTolerance")]
        public double PalmMultiTouchTolerance { get; set; } = 1.0;
        [JsonProperty("clearCanvasAlsoClearImages")]
        public bool ClearCanvasAlsoClearImages { get; set; } = true;
        [JsonProperty("showCircleCenter")]
        public bool ShowCircleCenter { get; set; }
        [JsonProperty("autoSelectDrawnShape")]
        public bool AutoSelectDrawnShape { get; set; } = false;
        [JsonProperty("showCoordinateUnitMarks")]
        public bool ShowCoordinateUnitMarks { get; set; }
        [JsonProperty("enableInkFade")]
        public bool EnableInkFade { get; set; } = false;
        [JsonProperty("inkFadeTime")]
        public int InkFadeTime { get; set; } = 3000;
        [JsonProperty("inkFadeSpeedMultiplier")]
        public double InkFadeSpeedMultiplier { get; set; } = 1.0;
        [JsonProperty("laserPenWidth")]
        public double LaserPenWidth { get; set; } = 5;
        [JsonProperty("laserPenAlpha")]
        public int LaserPenAlpha { get; set; } = 128;
        [JsonProperty("enableBrushAutoRestore")]
        public bool EnableBrushAutoRestore { get; set; } = false;
        [JsonProperty("brushAutoRestoreDelaySeconds")]
        public int BrushAutoRestoreDelaySeconds { get; set; } = 30;
        [JsonProperty("brushAutoRestoreTimes")]
        public string BrushAutoRestoreTimes { get; set; } = "";
        [JsonProperty("brushAutoRestoreColor")]
        public string BrushAutoRestoreColor { get; set; } = "#FFFF0000";
        [JsonProperty("brushAutoRestoreWidth")]
        public double BrushAutoRestoreWidth { get; set; } = 5;
        [JsonProperty("brushAutoRestoreAlpha")]
        public int BrushAutoRestoreAlpha { get; set; } = 255;
        [JsonProperty("enableEraserAutoSwitchBack")]
        public bool EnableEraserAutoSwitchBack { get; set; } = false;
        [JsonProperty("eraserAutoSwitchBackDelaySeconds")]
        public int EraserAutoSwitchBackDelaySeconds { get; set; } = 10; // 默认10秒
        [JsonProperty("velocityBrushTipMix")]
        public double VelocityBrushTipMix { get; set; } = 0.45;
        [JsonProperty("realtimeBrushTipMinDistanceScale")]
        public double RealtimeBrushTipMinDistanceScale { get; set; } = 0.5;
        [JsonProperty("enableVelocityBrushTip")]
        public bool EnableVelocityBrushTip { get; set; }

        /// <summary>为 true 时，白板工具栏「展台」按钮启动希沃视频展台（sweclauncher），否则使用内置展台。保留作为兼容属性。</summary>
        [JsonProperty("launchSeewoVideoShowcaseForWhiteboardBooth")]
        public bool LaunchSeewoVideoShowcaseForWhiteboardBooth
        {
            get => VideoBoothMode == VideoBoothMode.Seewo;
            set
            {
                if (value && VideoBoothMode != VideoBoothMode.Custom)
                {
                    VideoBoothMode = VideoBoothMode.Seewo;
                }
                else if (!value && VideoBoothMode == VideoBoothMode.Seewo)
                {
                    VideoBoothMode = VideoBoothMode.BuiltIn;
                }
            }
        }

        /// <summary>视频展台启动模式：0=内置展台，1=希沃视频展台，2=自定义第三方展台软件。</summary>
        [JsonProperty("videoBoothMode")]
        public VideoBoothMode VideoBoothMode { get; set; } = VideoBoothMode.BuiltIn;

        /// <summary>自定义第三方视频展台软件的可执行文件路径（.exe）。</summary>
        [JsonProperty("videoBoothCustomAppPath")]
        public string VideoBoothCustomAppPath { get; set; } = string.Empty;

        /// <summary>自定义第三方视频展台软件的启动参数（可选）。</summary>
        [JsonProperty("videoBoothCustomAppArgs")]
        public string VideoBoothCustomAppArgs { get; set; } = string.Empty;

        /// <summary>
        /// 视频展台持久化：上次选中的摄像头设备名（DsDevice.Name）。
        /// 下次启动展台时优先选中同名设备；找不到则回退到第一个。
        /// 用设备名而非索引，因为索引会随设备热插拔变化。
        /// </summary>
        [JsonProperty("videoPresenterLastCameraName")]
        public string VideoPresenterLastCameraName { get; set; } = null;

        /// <summary>
        /// 视频展台持久化：上次选中的分辨率键，格式 "WxH@FPS"（例如 "1920x1080@30"）。
        /// 下次启动展台时优先选中相同键的 capability；找不到则回退到默认（最接近 1920×1080 的项）。
        /// 用字符串键而非索引，因为索引会随驱动 capability 列表顺序变化。
        /// </summary>
        [JsonProperty("videoPresenterLastResolutionKey")]
        public string VideoPresenterLastResolutionKey { get; set; } = null;

        /// <summary>
        /// 视频展台亮度（曝光度）归一化值，范围 -100..100，0 为摄像头默认。
        /// 默认通过 Manual + DefaultValue 写入 IAMVideoProcAmp.Brightness；摄像头不支持时 UI 自动禁用滑块。
        /// </summary>
        [JsonProperty("videoPresenterBrightness")]
        public int VideoPresenterBrightness { get; set; } = 0;

        /// <summary>对比度，-100..100，0=默认。IAMVideoProcAmp.Contrast。</summary>
        [JsonProperty("videoPresenterContrast")]
        public int VideoPresenterContrast { get; set; } = 0;

        /// <summary>饱和度，-100..100，0=默认。IAMVideoProcAmp.Saturation。</summary>
        [JsonProperty("videoPresenterSaturation")]
        public int VideoPresenterSaturation { get; set; } = 0;

        /// <summary>色温（白平衡），-100..100，0=默认 Auto，非 0 写入 IAMVideoProcAmp.WhiteBalance Manual。</summary>
        [JsonProperty("videoPresenterWhiteBalance")]
        public int VideoPresenterWhiteBalance { get; set; } = 0;

        /// <summary>增益（最接近手机 ISO），-100..100，0=默认。IAMVideoProcAmp.Gain。DirectShow 无 ISO 概念。</summary>
        [JsonProperty("videoPresenterGain")]
        public int VideoPresenterGain { get; set; } = 0;

        /// <summary>焦距（手动对焦），-100..100，0=默认。IAMCameraControl.Focus，需有马达的镜头。</summary>
        [JsonProperty("videoPresenterFocus")]
        public int VideoPresenterFocus { get; set; } = 0;

        /// <summary>快门（曝光时间），-100..100，0=默认。IAMCameraControl.Exposure，多数 USB 摄像头仅 Auto。</summary>
        [JsonProperty("videoPresenterExposure")]
        public int VideoPresenterExposure { get; set; } = 0;

        /// <summary>水平镜像（左右翻转）。</summary>
        [JsonProperty("videoPresenterMirrorHorizontal")]
        public bool VideoPresenterMirrorHorizontal { get; set; } = false;

        /// <summary>垂直镜像（上下翻转）。</summary>
        [JsonProperty("videoPresenterMirrorVertical")]
        public bool VideoPresenterMirrorVertical { get; set; } = false;

        /// <summary>视频展台弹窗菜单不透明度，范围 0.5..1.0。</summary>
        [JsonProperty("videoPresenterMenuOpacity")]
        public double VideoPresenterMenuOpacity { get; set; } = 1.0;

        /// <summary>
        /// 视频展台旋转角度，0/1/2/3 分别对应 0°/90°/180°/270°，0 为摄像头默认方向。
        /// 与 <see cref="CameraSettings.RotationAngle"/> 独立，仅作用于展台预览/拍照。
        /// </summary>
        [JsonProperty("videoPresenterRotationAngle")]
        public int VideoPresenterRotationAngle { get; set; } = 0;

        /// <summary>
        /// 是否在书写位置贴近画布边缘时显示"扩展画布"提示按钮。
        /// 默认关闭，避免在 PPT 演示、桌面批注等场景干扰；开启后在白板书写时贴近边缘会自动浮现提示。
        /// </summary>
        [JsonProperty("isEnableEdgeExpandHint")]
        public bool IsEnableEdgeExpandHint { get; set; } = false;

        /// <summary>
        /// "扩展画布"提示是否仅在白板模式下启用。
        /// 为 true 时，桌面批注、PPT 演示等非白板场景即使书写贴近边缘也不会浮现提示按钮。
        /// 默认开启，与功能初衷一致：扩展画布是白板场景的专用能力。
        /// </summary>
        [JsonProperty("isEnableEdgeExpandHintWhiteboardOnly")]
        public bool IsEnableEdgeExpandHintWhiteboardOnly { get; set; } = true;

        /// <summary>
        /// 触发"扩展画布"提示按钮的边缘阈值（像素）。当笔画的任意触点距画布四边的距离小于该值时，提示按钮会浮现。
        /// 默认 80 像素，便于教师日常书写时容易触发。
        /// </summary>
        [JsonProperty("edgeExpandThreshold")]
        public double EdgeExpandThreshold { get; set; } = 80;

        /// <summary>
        /// 点击"扩展画布"按钮时一次性平移墨迹的像素距离。值越大，单击腾出的书写空间越大。
        /// </summary>
        [JsonProperty("edgeExpandTranslateStep")]
        public double EdgeExpandTranslateStep { get; set; } = 220;

        /// <summary>
        /// "扩展画布"按钮在无新触发后保持可见的时长（毫秒）。超过后自动隐藏。
        /// </summary>
        [JsonProperty("edgeExpandAutoHideMs")]
        public double EdgeExpandAutoHideMs { get; set; } = 5000;

        /// <summary>
        /// 是否启用批注状态点提示：在批注模式下连续点击画布时，显示提示提醒用户当前处于批注模式。
        /// 默认关闭，避免打扰
        /// </summary>
        [JsonProperty("isEnableAnnotationDotHint")]
        public bool IsEnableAnnotationDotHint { get; set; } = false;

        /// <summary>
        /// 批注点提示的连续点击范围阈值（像素）。当连续点击的位置都在此半径范围内时触发提示。
        /// </summary>
        [JsonProperty("annotationDotHintClusterRadius")]
        public double AnnotationDotHintClusterRadius { get; set; } = 50;

        /// <summary>
        /// 单次触发笔迹长度阈值（像素）。笔迹包围盒最大边长小于此值视为"点击"而非"书写"。
        /// </summary>
        [JsonProperty("annotationDotHintStrokeLengthThreshold")]
        public double AnnotationDotHintStrokeLengthThreshold { get; set; } = 10;

        /// <summary>
        /// 触发提示的最小连续点击次数。
        /// </summary>
        [JsonProperty("annotationDotHintClickCount")]
        public int AnnotationDotHintClickCount { get; set; } = 3;

        /// <summary>
        /// 提示显示时长（秒）。超过后自动隐藏。
        /// </summary>
        [JsonProperty("annotationDotHintDisplayDurationSeconds")]
        public double AnnotationDotHintDisplayDurationSeconds { get; set; } = 3;

    }

    public enum OptionalOperation
    {
        Yes,
        No,
        Ask
    }

    public enum VideoBoothMode
    {
        BuiltIn = 0,
        Seewo = 1,
        Custom = 2
    }

    public class Gesture
    {
        [JsonIgnore]
        public bool IsEnableTwoFingerGesture => IsEnableTwoFingerZoom || IsEnableTwoFingerTranslate || IsEnableTwoFingerRotation
            || IsEnableTwoFingerZoomBoard || IsEnableTwoFingerTranslateBoard || IsEnableTwoFingerRotationBoard
            || IsEnableTwoFingerZoomBooth || IsEnableTwoFingerTranslateBooth || IsEnableTwoFingerRotationBooth;
        [JsonIgnore]
        public bool IsEnableTwoFingerGestureTranslateOrRotation => IsEnableTwoFingerTranslate || IsEnableTwoFingerRotation
            || IsEnableTwoFingerTranslateBoard || IsEnableTwoFingerRotationBoard
            || IsEnableTwoFingerTranslateBooth || IsEnableTwoFingerRotationBooth;
        [JsonProperty("isEnableMultiTouchMode")]
        public bool IsEnableMultiTouchMode { get; set; } = false;
        [JsonProperty("isEnableTwoFingerZoom")]
        public bool IsEnableTwoFingerZoom { get; set; } = true;
        [JsonProperty("isEnableTwoFingerTranslate")]
        public bool IsEnableTwoFingerTranslate { get; set; } = true;
        [JsonProperty("isEnableTwoFingerRotation")]
        public bool IsEnableTwoFingerRotation { get; set; }
        [JsonProperty("isEnableTwoFingerTranslateOnSelection")]
        public bool IsEnableTwoFingerTranslateOnSelection { get; set; } = true;
        [JsonProperty("isEnableTwoFingerZoomOnSelection")]
        public bool IsEnableTwoFingerZoomOnSelection { get; set; } = true;
        [JsonProperty("isEnableTwoFingerRotationOnSelection")]
        public bool IsEnableTwoFingerRotationOnSelection { get; set; }
        [JsonProperty("useRectangleSelection")]
        public bool UseRectangleSelection { get; set; }

        [JsonProperty("isEnableMultiTouchModeBoard")]
        public bool IsEnableMultiTouchModeBoard { get; set; } = false;
        [JsonProperty("isEnableTwoFingerZoomBoard")]
        public bool IsEnableTwoFingerZoomBoard { get; set; } = true;
        [JsonProperty("isEnableTwoFingerTranslateBoard")]
        public bool IsEnableTwoFingerTranslateBoard { get; set; } = true;
        [JsonProperty("isEnableTwoFingerRotationBoard")]
        public bool IsEnableTwoFingerRotationBoard { get; set; }

        /// <summary>视频展台的手势设置：与桌面/白板完全独立，进入展台时启用这一套。</summary>
        [JsonProperty("isEnableMultiTouchModeBooth")]
        public bool IsEnableMultiTouchModeBooth { get; set; } = false;
        [JsonProperty("isEnableTwoFingerZoomBooth")]
        public bool IsEnableTwoFingerZoomBooth { get; set; } = true;
        [JsonProperty("isEnableTwoFingerTranslateBooth")]
        public bool IsEnableTwoFingerTranslateBooth { get; set; } = true;
        [JsonProperty("isEnableTwoFingerRotationBooth")]
        public bool IsEnableTwoFingerRotationBooth { get; set; }

        [JsonProperty("isEnableTwoFingerZoomRoaming")]
        public bool IsEnableTwoFingerZoomRoaming { get; set; } = true;
        [JsonProperty("isEnableTwoFingerRotationRoaming")]
        public bool IsEnableTwoFingerRotationRoaming { get; set; }
    }

    // 更新通道枚举
    public enum UpdateChannel
    {
        Release,
        Preview,
        Beta
    }

    /// <summary>自动更新要下载的安装包架构。默认跟随当前软件进程架构；x64 与 ARM64 包在 .zip 前分别增加 -x64 / -arm64。</summary>
    public enum UpdatePackageArchitecture
    {
        /// <summary>32 位包，例如 InkCanvasForClass.CE.1.7.0.0.zip</summary>
        X86 = 0,
        /// <summary>64 位包，例如 InkCanvasForClass.CE.1.7.0.0-x64.zip</summary>
        X64 = 1,
        /// <summary>跟随当前软件架构</summary>
        Auto = 2,
        /// <summary>ARM64 包，例如 InkCanvasForClass.CE.1.7.0.0-arm64.zip</summary>
        Arm64 = 3
    }

    /// <summary>自动更新要下载的安装包运行时形态。默认跟随当前安装包：自包含包默认带运行时，框架依赖包默认不带。</summary>
    public enum UpdatePackageRuntime
    {
        /// <summary>不带运行时（框架依赖），例如 InkCanvasForClass.CE.1.7.0.0-x64.zip</summary>
        FrameworkDependent = 0,
        /// <summary>带运行时（自包含），例如 InkCanvasForClass.CE.1.7.0.0-x64-selfcontained.zip</summary>
        SelfContained = 1,
        /// <summary>跟随当前安装包</summary>
        Auto = 2
    }

    /// <summary>自动更新要跟随的 .NET 版本渠道。默认跟随当前运行的软件版本。</summary>
    public enum UpdatePackageDotNetVersion
    {
        /// <summary>跟随当前软件版本</summary>
        Auto = 0,
        /// <summary>.NET 6 分支</summary>
        Net6 = 1,
        /// <summary>.NET 10 分支</summary>
        Net10 = 2
    }

    /// <summary>
    /// 遥测上传等级
    /// </summary>
    public enum TelemetryUploadLevel
    {
        /// <summary>
        /// 不上传任何匿名使用数据
        /// </summary>
        None = 0,
        /// <summary>
        /// 仅上传基础数据
        /// </summary>
        Basic = 1,
        /// <summary>
        /// 上传基础数据 + 可选数据
        /// </summary>
        Extended = 2
    }

    public enum StartupMode
    {
        Default = 0,
        Faster = 1,
        Fastest = 2
    }

    public class Startup
    {
        private StartupMode _startupMode = StartupMode.Default;
        private bool _hasExplicitStartupMode;
        private bool _runAtStartup;
        private bool _hasExplicitRunAtStartup;
        private int _maxRetainedOldVersions = InstalledVersionManager.DefaultRetainedOldVersions;

        [JsonProperty("isAutoUpdate")]
        public bool IsAutoUpdate { get; set; } = true;
        [JsonProperty("isAutoUpdateWithSilence")]
        public bool IsAutoUpdateWithSilence { get; set; }
        [JsonProperty("isAutoUpdateWithSilenceStartTime")]
        public string AutoUpdateWithSilenceStartTime { get; set; } = "06:00";
        [JsonProperty("isAutoUpdateWithSilenceEndTime")]
        public string AutoUpdateWithSilenceEndTime { get; set; } = "22:00";
        [JsonProperty("updateChannel")]
        public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Release;
        [JsonProperty("updatePackageArchitecture")]
        public UpdatePackageArchitecture UpdatePackageArchitecture { get; set; } = UpdatePackageArchitecture.Auto;
        [JsonProperty("updatePackageRuntime")]
        public UpdatePackageRuntime UpdatePackageRuntime { get; set; } = UpdatePackageRuntime.Auto;
        [JsonProperty("updatePackageDotNetVersion")]
        public UpdatePackageDotNetVersion UpdatePackageDotNetVersion { get; set; } = UpdatePackageDotNetVersion.Auto;
        [JsonProperty("isSmartUpdate")]
        public bool IsSmartUpdate { get; set; } = true;
        [JsonProperty("skippedVersion")]
        public string SkippedVersion { get; set; } = "";
        [JsonProperty("autoUpdatePauseUntilDate")]
        public string AutoUpdatePauseUntilDate { get; set; } = "";
        [JsonProperty("maxRetainedOldVersions")]
        public int MaxRetainedOldVersions
        {
            get => _maxRetainedOldVersions;
            set => _maxRetainedOldVersions = Math.Max(
                0,
                Math.Min(InstalledVersionManager.MaxRetainedOldVersions, value));
        }
        [JsonProperty("isEnableNibMode")]
        public bool IsEnableNibMode { get; set; }
        [JsonProperty("isFoldAtStartup")]
        public bool IsFoldAtStartup { get; set; }
        [JsonProperty("runAtStartup")]
        public bool RunAtStartup
        {
            get => _runAtStartup;
            set
            {
                _runAtStartup = value;
                _hasExplicitRunAtStartup = true;
            }
        }
        [JsonIgnore]
        internal bool HasExplicitRunAtStartup => _hasExplicitRunAtStartup;

        internal void SetInferredRunAtStartup(bool value) => _runAtStartup = value;

        [JsonProperty("startupMode")]
        public StartupMode StartupMode
        {
            get => _startupMode;
            set
            {
                _startupMode = Enum.IsDefined(typeof(StartupMode), value) ? value : StartupMode.Default;
                _hasExplicitStartupMode = true;
            }
        }
        [JsonProperty("enableFastStartup", NullValueHandling = NullValueHandling.Ignore)]
        private bool? LegacyEnableFastStartup { get; set; }
        [JsonProperty("crashAction")]
        public int CrashAction { get; set; } = 2;
        [JsonProperty("telemetryUploadLevel")]
        public TelemetryUploadLevel TelemetryUploadLevel { get; set; } = TelemetryUploadLevel.None;
        [JsonProperty("hasAcceptedTelemetryPrivacy")]
        public bool HasAcceptedTelemetryPrivacy { get; set; } = false;
        [JsonProperty("hasShownOobe")]
        public bool HasShownOobe { get; set; } = false;
        [JsonProperty("enableWindowChromeRendering")]
        public bool EnableWindowChromeRendering { get; set; } = true;

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (!_hasExplicitStartupMode && LegacyEnableFastStartup.HasValue)
            {
                _startupMode = LegacyEnableFastStartup.Value ? StartupMode.Fastest : StartupMode.Faster;
            }

            LegacyEnableFastStartup = null;
        }
    }

    public enum TrayClickAction
    {
        ShowMenu = 0,
        HideShowMainWindow = 1,
        TempShowMainWindow = 2,
        OpenSettings = 3,
        DisableAllHotkeys = 4,
        ForceFullScreen = 5,
        ToggleFoldFloatingBar = 6,
        ResetFloatingBarPosition = 7,
        RestartApp = 8,
        CloseApp = 9,
        NoAction = 10
    }

    public enum ToolbarPosition
    {
        Right = 0,
        Left = 1,
        Top = 2,
        Bottom = 3
    }

    public enum ToolbarHideButtonMode
    {
        HideEntireInterface = 0,
        HideToolbarOnly = 1
    }

    public enum HorizontalToolbarDockEdge
    {
        Bottom = 0,
        Top = 1
    }

    public enum VerticalToolbarDockEdge
    {
        Right = 0,
        Left = 1
    }

    public class Appearance
    {
        [JsonProperty("isColorfulViewboxFloatingBar")]
        public bool IsColorfulViewboxFloatingBar { get; set; }
        // [JsonProperty("enableViewboxFloatingBarScaleTransform")]
        // public bool EnableViewboxFloatingBarScaleTransform { get; set; } = false;
        [JsonProperty("viewboxFloatingBarScaleTransformValue")]
        public double ViewboxFloatingBarScaleTransformValue { get; set; } = 1.0;
        [JsonProperty("floatingBarImg")]
        public int FloatingBarImg { get; set; }
        [JsonProperty("customFloatingBarImgs")]
        public List<CustomFloatingBarIcon> CustomFloatingBarImgs { get; set; } = new List<CustomFloatingBarIcon>();
        [JsonProperty("viewboxFloatingBarOpacityValue")]
        public double ViewboxFloatingBarOpacityValue { get; set; } = 1.0;
        [JsonProperty("enableTrayIcon")]
        public bool EnableTrayIcon { get; set; } = true;
        [JsonProperty("trayLeftClickAction")]
        public TrayClickAction TrayLeftClickAction { get; set; } = TrayClickAction.ShowMenu;
        [JsonProperty("trayRightClickAction")]
        public TrayClickAction TrayRightClickAction { get; set; } = TrayClickAction.ShowMenu;
        [JsonProperty("viewboxFloatingBarOpacityInPPTValue")]
        public double ViewboxFloatingBarOpacityInPPTValue { get; set; } = 0.5;
        [JsonProperty("floatingBarMenuOpacity")]
        public double FloatingBarMenuOpacity { get; set; } = 1.0;
        [JsonProperty("floatingBarMenuOpacityInPPT")]
        public double FloatingBarMenuOpacityInPPT { get; set; } = 1.0;
        [JsonProperty("boardMenuOpacity")]
        public double BoardMenuOpacity { get; set; } = 1.0;
        [JsonProperty("viewboxBlackBoardScaleTransformValue")]
        public double ViewboxBlackBoardScaleTransformValue { get; set; } = 1;
        [JsonProperty("viewboxBlackBoardLeftScaleTransformValue")]
        public double ViewboxBlackBoardLeftScaleTransformValue { get; set; } = 1;
        [JsonProperty("viewboxBlackBoardRightScaleTransformValue")]
        public double ViewboxBlackBoardRightScaleTransformValue { get; set; } = 1;
        [JsonProperty("boardToolbarLeftOpacity")]
        public double BoardToolbarLeftOpacity { get; set; } = 0.77;
        [JsonProperty("boardToolbarCenterOpacity")]
        public double BoardToolbarCenterOpacity { get; set; } = 0.77;
        [JsonProperty("boardToolbarRightOpacity")]
        public double BoardToolbarRightOpacity { get; set; } = 0.77;
        [JsonProperty("isTransparentButtonBackground")]
        public bool IsTransparentButtonBackground { get; set; } = true;
        [JsonProperty("isShowExitButton")]
        public bool IsShowExitButton { get; set; } = true;
        [JsonProperty("isShowEraserButton")]
        public bool IsShowEraserButton { get; set; } = true;
        [JsonProperty("enableTimeDisplayInWhiteboardMode")]
        public bool EnableTimeDisplayInWhiteboardMode { get; set; } = true;
        [JsonProperty("enableChickenSoupInWhiteboardMode")]
        public bool EnableChickenSoupInWhiteboardMode { get; set; } = true;
        [JsonProperty("isShowHideControlButton")]
        public bool IsShowHideControlButton { get; set; }
        [JsonProperty("unFoldButtonImageType")]
        public int UnFoldButtonImageType { get; set; }
        [JsonProperty("isShowLRSwitchButton")]
        public bool IsShowLRSwitchButton { get; set; }
        [JsonProperty("enableSplashScreen")]
        public bool EnableSplashScreen { get; set; } = false;
        [JsonProperty("splashScreenStyle")]
        public int SplashScreenStyle { get; set; } = 1; // 0-随机, 1-跟随四季, 2-春季, 3-夏季, 4-秋季, 5-冬季, 6-马年限定 
        [JsonProperty("customSplashImagePath")]
        public string CustomSplashImagePath { get; set; } = string.Empty;
        [JsonProperty("customSplashTextPosition")]
        public int CustomSplashTextPosition { get; set; } = 1; // 0-左下, 1-中下, 2-右下
        [JsonProperty("isShowQuickPanel")]
        public bool IsShowQuickPanel { get; set; } = true;
        [JsonProperty("chickenSoupSource")]
        public int ChickenSoupSource { get; set; } = 1;
        [JsonProperty("chickenSoupPosition")]
        public string ChickenSoupPosition { get; set; } = "TopRight";
        [JsonProperty("hitokotoCategories", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> HitokotoCategories { get; set; }
        [JsonProperty("enableChickenSoupAutoRotation")]
        public bool EnableChickenSoupAutoRotation { get; set; } = false;
        [JsonProperty("chickenSoupAutoRotationInterval")]
        public int ChickenSoupAutoRotationInterval { get; set; } = 60;
        [JsonProperty("enableWhiteboardTipsAutoHideOnInteraction")]
        public bool EnableWhiteboardTipsAutoHideOnInteraction { get; set; } = false;
        [JsonProperty("enableWhiteboardTipsInstantRestore")]
        public bool EnableWhiteboardTipsInstantRestore { get; set; } = false;
        [JsonProperty("whiteboardTipsAutoHideRestoreDelay")]
        public int WhiteboardTipsAutoHideRestoreDelay { get; set; } = 5;
        [JsonProperty("customTipsSchemes", NullValueHandling = NullValueHandling.Ignore)]
        public List<TipsScheme> CustomTipsSchemes { get; set; }
        [JsonProperty("enabledPresetTipsSources", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> EnabledPresetTipsSources { get; set; }
        [JsonProperty("isShowModeFingerToggleSwitch")]
        public bool IsShowModeFingerToggleSwitch { get; set; } = true;
        [JsonProperty("theme")]
        public int Theme { get; set; } = 2;
        [JsonProperty("windowBackdrop")]
        public string WindowBackdrop { get; set; } = "Mica";

        /// <summary>
        /// 窗口材质主题着色层的透明度。0 为完全透出系统材质，1 为完全覆盖为不透明主题色；
        /// 默认 0.8 对齐 Fluent 亚克力的 TintOpacity。
        /// </summary>
        [JsonProperty("windowBackdropOpacity")]
        public double WindowBackdropOpacity { get; set; } = 0.8;

        /// <summary>
        /// 拖动/缩放窗口时是否保持亚克力/模糊实时渲染。
        /// 默认关闭：Win10 拖动时暂时关闭 AccentPolicy（无效果）以降低开销；高性能设备可开启。
        /// </summary>
        [JsonProperty("enableRealtimeWindowEffects")]
        public bool EnableRealtimeWindowEffects { get; set; } = false;

        [JsonProperty("useLegacyFloatingBarUI")]
        public bool UseLegacyFloatingBarUI { get; set; } = false;

        /// <summary>
        /// 工具栏图标风格：0 = 镂空，1 = 不镂空（实心），2 = 原版图标。
        /// 统一作用于浮动工具栏、白板工具栏和视频展台工具栏。
        /// </summary>
        [JsonProperty("toolbarIconStyle")]
        public int ToolbarIconStyle { get; set; } = 2;

        [JsonProperty("compactFloatingBar")]
        public bool CompactFloatingBar { get; set; } = false;

        [JsonProperty("hideFloatingBarBorder")]
        public bool HideFloatingBarBorder { get; set; } = false;

        [JsonProperty("enableFloatingBarShadow")]
        public bool EnableFloatingBarShadow { get; set; } = true;

        [JsonProperty("floatingBarShadowSize")]
        public double FloatingBarShadowSize { get; set; } = 16;

        [JsonProperty("floatingBarBorderColor")]
        public string FloatingBarBorderColor { get; set; } = "";

        [JsonProperty("floatingBarThemeId")]
        public string FloatingBarThemeId { get; set; } = "default";

        [JsonProperty("floatingBarBorderColorMode")]
        public int FloatingBarBorderColorMode { get; set; } = 0;

        [JsonProperty("eraserDisplayOption")]
        public int EraserDisplayOption { get; set; }

        [JsonProperty("isShowQuickColorPalette")]
        public bool IsShowQuickColorPalette { get; set; }

        [JsonProperty("quickColorPaletteDisplayMode")]
        public int QuickColorPaletteDisplayMode { get; set; } = 1;

        /// <summary>
        /// 全局快捷键总开关。默认关闭；关闭时内置快捷键不会注册。
        /// </summary>
        [JsonProperty("enableGlobalHotkeys")]
        public bool EnableGlobalHotkeys { get; set; } = false;

        /// <summary>
        /// 全局快捷键总开关关闭时，是否仍允许插件通过 IHotkeyService 注册快捷键。
        /// </summary>
        [JsonProperty("allowPluginHotkeysWhenGlobalHotkeysOff")]
        public bool AllowPluginHotkeysWhenGlobalHotkeysOff { get; set; } = false;

        [JsonProperty("enableHotkeysInMouseMode")]
        public bool EnableHotkeysInMouseMode { get; set; } = false;

        [JsonProperty("keepDrawingHotkeysInMouseMode")]
        public bool KeepDrawingHotkeysInMouseMode { get; set; } = false;

        [JsonProperty("passThroughMouseWheelInDrawingMode")]
        public bool PassThroughMouseWheelInDrawingMode { get; set; } = false;

        [JsonProperty("enablePPTPageKeyHook")]
        public bool EnablePPTPageKeyHook { get; set; } = false;

        [JsonProperty("language")]
        public string Language { get; set; } = "";

        [JsonProperty("globalUIFontFamily")]
        public string GlobalUIFontFamily { get; set; } = "Microsoft YaHei UI";

        [JsonProperty("importedUIFonts")]
        public List<string> ImportedUIFonts { get; set; } = new List<string>();

        [JsonProperty("use24HourTimeFormat")]
        public bool Use24HourTimeFormat { get; set; } = false;

        [JsonProperty("quickPanelBottomOffset")]
        public double QuickPanelBottomOffset { get; set; } = -150;

        [JsonProperty("useMinimalistGrabHandle")]
        public bool UseMinimalistGrabHandle { get; set; } = true;

        [JsonProperty("showGrabHandleChevron")]
        public bool ShowGrabHandleChevron { get; set; } = false;

        [JsonProperty("useFloatingQuickPanel")]
        public bool UseFloatingQuickPanel { get; set; } = true;

        [JsonProperty("showPenColorOnFloatingBarIcon")]
        public bool ShowPenColorOnFloatingBarIcon { get; set; } = false;

        [JsonProperty("showPenColorOnBoardToolbarIcon")]
        public bool ShowPenColorOnBoardToolbarIcon { get; set; } = false;

        [JsonProperty("allowDragSidePanel")]
        public bool AllowDragSidePanel { get; set; } = true;

        [JsonProperty("quickPanelOpacity")]
        public double QuickPanelOpacity { get; set; } = 1.0;

        [JsonProperty("isAutoCollapseQuickPanel")]
        public bool IsAutoCollapseQuickPanel { get; set; } = false;

        [JsonProperty("autoCollapseQuickPanelDelay")]
        public double AutoCollapseQuickPanelDelay { get; set; } = 3.0;

        [JsonProperty("isAutoCollapseQuickPanelOnOutsideClick")]
        public bool IsAutoCollapseQuickPanelOnOutsideClick { get; set; } = true;

        [JsonProperty("toolbarPosition")]
        public ToolbarPosition ToolbarPosition { get; set; } = ToolbarPosition.Right;

        [JsonProperty("horizontalToolbarDockEdge")]
        public HorizontalToolbarDockEdge HorizontalToolbarDockEdge { get; set; } = HorizontalToolbarDockEdge.Bottom;

        [JsonProperty("verticalToolbarDockEdge")]
        public VerticalToolbarDockEdge VerticalToolbarDockEdge { get; set; } = VerticalToolbarDockEdge.Right;

        [JsonProperty("reverseToolbarContent")]
        public bool ReverseToolbarContent { get; set; } = false;

        [JsonProperty("autoFlipWhenSpaceInsufficient")]
        public bool AutoFlipWhenSpaceInsufficient { get; set; } = true;

        [JsonProperty("autoFlipBackWhenSpaceSufficient")]
        public bool AutoFlipBackWhenSpaceSufficient { get; set; } = false;

        [JsonProperty("flipContentOnAutoFlip")]
        public bool FlipContentOnAutoFlip { get; set; } = false;

        [JsonProperty("disableToolbarAnimation")]
        public bool DisableToolbarAnimation { get; set; } = false;

        /// <summary>
        /// 浮动栏位移动画的弹簧手感预设：0 = 柔和，1 = 标准，2 = 轻快。
        /// 越界值按标准处理，见 <c>SpringSpec.FromPreset</c>。
        /// </summary>
        [JsonProperty("toolbarMotionPreset")]
        public int ToolbarMotionPreset { get; set; } = 1;

        /// <summary>
        /// 浮动工具栏“隐藏”按钮的行为：退出批注并隐藏界面，或只收起工具栏。
        /// 默认沿用原有行为。
        /// </summary>
        [JsonProperty("toolbarHideButtonMode")]
        public ToolbarHideButtonMode ToolbarHideButtonMode { get; set; } = ToolbarHideButtonMode.HideEntireInterface;

        // Issue #285 —— 更小批注栏（闲置状态下的紧凑圆角批注栏）
        [JsonProperty("enableIdleMiniBar")]
        public bool EnableIdleMiniBar { get; set; } = false;

        [JsonProperty("idleMiniBarOpacity")]
        public double IdleMiniBarOpacity { get; set; } = 0.5;

        [JsonProperty("idleMiniBarAutoRestoreSeconds")]
        public double IdleMiniBarAutoRestoreSeconds { get; set; } = 60.0;

        // 液态玻璃浮动栏（独立置顶胶囊窗口，桌面截图 + 折射着色器）
        [JsonProperty("enableLiquidGlassBar")]
        public bool EnableLiquidGlassBar { get; set; } = false;

        [JsonProperty("liquidGlassBarOpacity")]
        public double LiquidGlassBarOpacity { get; set; } = 0.95;

        [JsonProperty("liquidGlassBarPositionX")]
        public double LiquidGlassBarPositionX { get; set; } = -1;

        [JsonProperty("liquidGlassBarPositionY")]
        public double LiquidGlassBarPositionY { get; set; } = -1;
    }

    public enum PPTLinkMode
    {
        Com = 0,
        Rot = 1,
        Agent = 2
    }

    public enum UIAMode
    {
        UserToken = 0,
        ProcessToken = 1
    }

    public enum AvoidFullScreenPolicy
    {
        WorkArea = 0,
        TopGap = 1,
        BottomGap = 2,
        LeftGap = 3,
        RightGap = 4,
        Disabled = 5
    }

    public class PowerPointSettings
    {
        [JsonProperty("showPPTButton")]
        public bool ShowPPTButton { get; set; } = true;

        // 每一个数位代表一个选项，2就是开启，1就是关闭
        [JsonProperty("pptButtonsDisplayOption")]
        public int PPTButtonsDisplayOption { get; set; } = 2222;

        // 0居中，+就是往上，-就是往下
        [JsonProperty("pptLSButtonPosition")]
        public int PPTLSButtonPosition { get; set; }

        // 0居中，+就是往上，-就是往下
        [JsonProperty("pptRSButtonPosition")]
        public int PPTRSButtonPosition { get; set; }

        // 0居中，+就是往右，-就是往左
        [JsonProperty("pptLBButtonPosition")]
        public int PPTLBButtonPosition { get; set; }

        // 0居中，+就是往右，-就是往左
        [JsonProperty("pptRBButtonPosition")]
        public int PPTRBButtonPosition { get; set; }

        [JsonProperty("pptSButtonsOption")]
        public int PPTSButtonsOption { get; set; } = 221;

        [JsonProperty("pptBButtonsOption")]
        public int PPTBButtonsOption { get; set; } = 121;

        [JsonProperty("enablePPTButtonPageClickable")]
        public bool EnablePPTButtonPageClickable { get; set; } = true;

        [JsonProperty("enablePPTButtonEnhancedPreview")]
        public bool EnablePPTButtonEnhancedPreview { get; set; } = false;

        [JsonProperty("showPPTEnhancedPreviewLoadingAnimation")]
        public bool ShowPPTEnhancedPreviewLoadingAnimation { get; set; } = true;

        [JsonProperty("enablePPTThumbnailDiskCache")]
        public bool EnablePPTThumbnailDiskCache { get; set; } = true;

        [JsonProperty("enablePPTButtonLongPressPageTurn")]
        public bool EnablePPTButtonLongPressPageTurn { get; set; } = true;

        [JsonProperty("pptLSButtonOpacity")]
        public double PPTLSButtonOpacity { get; set; } = 0.5;

        [JsonProperty("pptRSButtonOpacity")]
        public double PPTRSButtonOpacity { get; set; } = 0.5;

        [JsonProperty("pptLBButtonOpacity")]
        public double PPTLBButtonOpacity { get; set; } = 0.5;

        [JsonProperty("pptRBButtonOpacity")]
        public double PPTRBButtonOpacity { get; set; } = 0.5;

        [JsonProperty("pptNavBarScale")]
        public double PPTNavBarScale { get; set; } = 1.0;

        // 翻页按钮的四边投影阴影（独立于浮动栏阴影设置）
        [JsonProperty("enablePPTNavBarShadow")]
        public bool EnablePPTNavBarShadow { get; set; } = true;

        [JsonProperty("pptNavBarShadowSize")]
        public double PPTNavBarShadowSize { get; set; } = 16;

        // 旧配置没有位置阴影字段时，保留原先所有位置共用的阴影值。
        [JsonProperty("pptLSShadowEnabled")]
        public bool? PPTLSShadowEnabled { get; set; }

        [JsonProperty("pptRSShadowEnabled")]
        public bool? PPTRSShadowEnabled { get; set; }

        [JsonProperty("pptLBShadowEnabled")]
        public bool? PPTLBShadowEnabled { get; set; }

        [JsonProperty("pptRBShadowEnabled")]
        public bool? PPTRBShadowEnabled { get; set; }

        [JsonProperty("pptLSShadowSize")]
        public double? PPTLSShadowSize { get; set; }

        [JsonProperty("pptRSShadowSize")]
        public double? PPTRSShadowSize { get; set; }

        [JsonProperty("pptLBShadowSize")]
        public double? PPTLBShadowSize { get; set; }

        [JsonProperty("pptRBShadowSize")]
        public double? PPTRBShadowSize { get; set; }

        public (bool Enabled, double Size) GetPPTNavBarShadow(Controls.PPTNavBar.NavDirection direction)
        {
            var global = (Enabled: EnablePPTNavBarShadow, Size: PPTNavBarShadowSize);
            return direction switch
            {
                Controls.PPTNavBar.NavDirection.LeftSide when !PPTLSUseGlobalSettings =>
                    (PPTLSShadowEnabled ?? global.Enabled, PPTLSShadowSize ?? global.Size),
                Controls.PPTNavBar.NavDirection.RightSide when !PPTRSUseGlobalSettings =>
                    (PPTRSShadowEnabled ?? global.Enabled, PPTRSShadowSize ?? global.Size),
                Controls.PPTNavBar.NavDirection.LeftBottom when !PPTLBUseGlobalSettings =>
                    (PPTLBShadowEnabled ?? global.Enabled, PPTLBShadowSize ?? global.Size),
                Controls.PPTNavBar.NavDirection.RightBottom when !PPTRBUseGlobalSettings =>
                    (PPTRBShadowEnabled ?? global.Enabled, PPTRBShadowSize ?? global.Size),
                _ => global
            };
        }

        public void SetPPTNavBarShadow(Controls.PPTNavBar.NavDirection direction, bool enabled, double size)
        {
            switch (direction)
            {
                case Controls.PPTNavBar.NavDirection.LeftSide:
                    PPTLSShadowEnabled = enabled;
                    PPTLSShadowSize = size;
                    break;
                case Controls.PPTNavBar.NavDirection.RightSide:
                    PPTRSShadowEnabled = enabled;
                    PPTRSShadowSize = size;
                    break;
                case Controls.PPTNavBar.NavDirection.LeftBottom:
                    PPTLBShadowEnabled = enabled;
                    PPTLBShadowSize = size;
                    break;
                case Controls.PPTNavBar.NavDirection.RightBottom:
                    PPTRBShadowEnabled = enabled;
                    PPTRBShadowSize = size;
                    break;
            }
        }

        // 全局默认设置（各位置"使用全局设置"开启时引用这些值）
        [JsonProperty("pptGlobalButtonEnabled")]
        public bool PPTGlobalButtonEnabled { get; set; } = true;

        [JsonProperty("pptGlobalShowPageNumber")]
        public bool PPTGlobalShowPageNumber { get; set; } = true;

        [JsonProperty("pptGlobalBlackBackground")]
        public bool PPTGlobalBlackBackground { get; set; } = false;

        [JsonProperty("pptGlobalSideButtonPosition")]
        public int PPTGlobalSideButtonPosition { get; set; } = 0;

        [JsonProperty("pptGlobalBottomButtonPosition")]
        public int PPTGlobalBottomButtonPosition { get; set; } = 0;

        [JsonProperty("pptGlobalButtonOpacity")]
        public double PPTGlobalButtonOpacity { get; set; } = 0.5;

        // 每位置"使用全局设置"开关（默认开启，开启时该位置外观跟随全局）
        [JsonProperty("pptLSUseGlobalSettings")]
        public bool PPTLSUseGlobalSettings { get; set; } = true;

        [JsonProperty("pptRSUseGlobalSettings")]
        public bool PPTRSUseGlobalSettings { get; set; } = true;

        [JsonProperty("pptLBUseGlobalSettings")]
        public bool PPTLBUseGlobalSettings { get; set; } = true;

        [JsonProperty("pptRBUseGlobalSettings")]
        public bool PPTRBUseGlobalSettings { get; set; } = true;

        // 每位置独立缩放（"使用全局设置"关闭时可独立设置；开启时跟随 PPTNavBarScale）
        [JsonProperty("pptLSButtonScale")]
        public double PPTLSButtonScale { get; set; } = 1.0;

        [JsonProperty("pptRSButtonScale")]
        public double PPTRSButtonScale { get; set; } = 1.0;

        [JsonProperty("pptLBButtonScale")]
        public double PPTLBButtonScale { get; set; } = 1.0;

        [JsonProperty("pptRBButtonScale")]
        public double PPTRBButtonScale { get; set; } = 1.0;

        private bool? _pptLSShowPageNumber;
        [JsonProperty("pptLSShowPageNumber")]
        public bool PPTLSShowPageNumber
        {
            get
            {
                if (_pptLSShowPageNumber == null)
                {
                    string sOpt = PPTSButtonsOption.ToString();
                    _pptLSShowPageNumber = sOpt.Length > 0 && sOpt[0] == '2';
                }
                return _pptLSShowPageNumber.Value;
            }
            set => _pptLSShowPageNumber = value;
        }

        private bool? _pptRSShowPageNumber;
        [JsonProperty("pptRSShowPageNumber")]
        public bool PPTRSShowPageNumber
        {
            get
            {
                if (_pptRSShowPageNumber == null)
                {
                    string sOpt = PPTSButtonsOption.ToString();
                    _pptRSShowPageNumber = sOpt.Length > 0 && sOpt[0] == '2';
                }
                return _pptRSShowPageNumber.Value;
            }
            set => _pptRSShowPageNumber = value;
        }

        private bool? _pptLBShowPageNumber;
        [JsonProperty("pptLBShowPageNumber")]
        public bool PPTLBShowPageNumber
        {
            get
            {
                if (_pptLBShowPageNumber == null)
                {
                    string bOpt = PPTBButtonsOption.ToString();
                    _pptLBShowPageNumber = bOpt.Length > 0 && bOpt[0] == '2';
                }
                return _pptLBShowPageNumber.Value;
            }
            set => _pptLBShowPageNumber = value;
        }

        private bool? _pptRBShowPageNumber;
        [JsonProperty("pptRBShowPageNumber")]
        public bool PPTRBShowPageNumber
        {
            get
            {
                if (_pptRBShowPageNumber == null)
                {
                    string bOpt = PPTBButtonsOption.ToString();
                    _pptRBShowPageNumber = bOpt.Length > 0 && bOpt[0] == '2';
                }
                return _pptRBShowPageNumber.Value;
            }
            set => _pptRBShowPageNumber = value;
        }

        private bool? _pptLSBlackBackground;
        [JsonProperty("pptLSBlackBackground")]
        public bool PPTLSBlackBackground
        {
            get
            {
                if (_pptLSBlackBackground == null)
                {
                    string sOpt = PPTSButtonsOption.ToString();
                    _pptLSBlackBackground = sOpt.Length > 2 && sOpt[2] == '2';
                }
                return _pptLSBlackBackground.Value;
            }
            set => _pptLSBlackBackground = value;
        }

        private bool? _pptRSBlackBackground;
        [JsonProperty("pptRSBlackBackground")]
        public bool PPTRSBlackBackground
        {
            get
            {
                if (_pptRSBlackBackground == null)
                {
                    string sOpt = PPTSButtonsOption.ToString();
                    _pptRSBlackBackground = sOpt.Length > 2 && sOpt[2] == '2';
                }
                return _pptRSBlackBackground.Value;
            }
            set => _pptRSBlackBackground = value;
        }

        private bool? _pptLBBlackBackground;
        [JsonProperty("pptLBBlackBackground")]
        public bool PPTLBBlackBackground
        {
            get
            {
                if (_pptLBBlackBackground == null)
                {
                    string bOpt = PPTBButtonsOption.ToString();
                    _pptLBBlackBackground = bOpt.Length > 2 && bOpt[2] == '2';
                }
                return _pptLBBlackBackground.Value;
            }
            set => _pptLBBlackBackground = value;
        }

        private bool? _pptRBBlackBackground;
        [JsonProperty("pptRBBlackBackground")]
        public bool PPTRBBlackBackground
        {
            get
            {
                if (_pptRBBlackBackground == null)
                {
                    string bOpt = PPTBButtonsOption.ToString();
                    _pptRBBlackBackground = bOpt.Length > 2 && bOpt[2] == '2';
                }
                return _pptRBBlackBackground.Value;
            }
            set => _pptRBBlackBackground = value;
        }

        // -- new --

        [JsonProperty("powerPointSupport")]
        public bool PowerPointSupport { get; set; } = true;
        [JsonProperty("isShowCanvasAtNewSlideShow")]
        public bool IsShowCanvasAtNewSlideShow { get; set; } = false;
        [JsonProperty("isNoClearStrokeOnSelectWhenInPowerPoint")]
        public bool IsNoClearStrokeOnSelectWhenInPowerPoint { get; set; } = true;
        [JsonProperty("isShowStrokeOnSelectInPowerPoint")]
        public bool IsShowStrokeOnSelectInPowerPoint { get; set; }
        [JsonProperty("isAutoSaveStrokesInPowerPoint")]
        public bool IsAutoSaveStrokesInPowerPoint { get; set; } = true;
        [JsonProperty("isAutoSaveScreenShotInPowerPoint")]
        public bool IsAutoSaveScreenShotInPowerPoint { get; set; }
        [JsonProperty("isNotifyPreviousPage")]
        public bool IsNotifyPreviousPage { get; set; }
        [JsonProperty("isNotifyHiddenPage")]
        public bool IsNotifyHiddenPage { get; set; } = true;
        [JsonProperty("isNotifyAutoPlayPresentation")]
        public bool IsNotifyAutoPlayPresentation { get; set; } = true;
        [JsonProperty("isEnableTwoFingerGestureInPresentationMode")]
        public bool IsEnableTwoFingerGestureInPresentationMode { get; set; }
        [JsonProperty("isEnableFingerGestureSlideShowControl")]
        public bool IsEnableFingerGestureSlideShowControl { get; set; } = true;
        [JsonProperty("isSupportWPS")]
        public bool IsSupportWPS { get; set; }
        [JsonProperty("enableWppProcessKill")]
        public bool EnableWppProcessKill { get; set; } = true;
        [JsonProperty("isAlwaysGoToFirstPageOnReenter")]
        public bool IsAlwaysGoToFirstPageOnReenter { get; set; }
        [JsonProperty("enablePowerPointEnhancement")]
        public bool EnablePowerPointEnhancement { get; set; } = false;
        [JsonProperty("skipAnimationsWhenGoNext")]
        public bool SkipAnimationsWhenGoNext { get; set; } = false;
        [JsonProperty("enablePPTTimeCapsule")]
        public bool EnablePPTTimeCapsule { get; set; } = true;
        [JsonProperty("pptTimeCapsulePosition")]
        public int PPTTimeCapsulePosition { get; set; } = 1;
        [JsonProperty("pptTimeCapsuleOpacity")]
        public double PPTTimeCapsuleOpacity { get; set; } = 1.0;
        [JsonProperty("pptTimeCapsuleScale")]
        public double PPTTimeCapsuleScale { get; set; } = 1.0;
        [JsonProperty("pptTimeCapsuleOffsetX")]
        public double PPTTimeCapsuleOffsetX { get; set; } = 0;
        [JsonProperty("pptTimeCapsuleOffsetY")]
        public double PPTTimeCapsuleOffsetY { get; set; } = 0;
        [JsonProperty("pptLinkMode")]
        public PPTLinkMode PPTLinkMode { get; set; } = PPTLinkMode.Com;
        [JsonProperty("showPPTSidebarByDefault")]
        public bool ShowPPTSidebarByDefault { get; set; } = false;
        [JsonProperty("showPPTModePrompt")]
        public bool ShowPPTModePrompt { get; set; } = false;
        [JsonProperty("enableSmartMode")]
        public bool EnableSmartMode { get; set; } = false;
    }

    /// <summary>
    /// 照片矫正加速模式。CPU：纯 CPU 计算，兼容性最好。
    /// OpenCL：GPU 通用加速（NVIDIA/AMD/Intel 集显均可，需驱动支持）。
    /// CUDA：仅 NVIDIA 显卡，需 OpenCvSharp4WithCuda 包 + 本地 CUDA runtime，否则自动回退到 OpenCL。
    /// </summary>
    public enum PhotoCorrectionAccelerationMode
    {
        Cpu = 0,
        OpenCL = 1,
        CUDA = 2
    }

    /// <summary>
    /// 视频展台扫描增强方案模式：增效彩色（默认）/ 增效黑白 / 灰度模式。
    /// </summary>
    public enum ScanColorMode
    {
        EnhancedColor = 0,
        EnhancedBlackWhite = 1,
        Grayscale = 2
    }
    /// 退出白板（含黑板）或退出 PPT 放映后浮动栏的去向。
    /// </summary>
    public enum ExitFoldMode
    {
        /// <summary>跟随进入前的形态：原来收纳的还收纳，原来展开的还展开。</summary>
        RestorePrevious = 0,

        /// <summary>退出后统一收纳到侧边栏。</summary>
        Fold = 1,

        /// <summary>退出后统一保持展开显示。</summary>
        Unfold = 2
    }

    public class Automation
    {
        [JsonIgnore]
        public bool IsEnableAutoFold =>
            IsAutoFoldInEasiNote
            || IsAutoFoldInElectronicNote
            || IsAutoFoldInEasiCamera
            || IsAutoFoldInAnyuCamera
            || IsAutoFoldInEasiNote3C
            || IsAutoFoldInEasiNote5C
            || IsAutoFoldInSeewoPincoTeacher
            || IsAutoFoldInHiteTouchPro
            || IsAutoFoldInHiteCamera
            || IsAutoFoldInWxBoardMain
            || IsAutoFoldInOldZyBoard
            || IsAutoFoldInPPTSlideShow
            || IsAutoFoldInMSWhiteboard
            || IsAutoFoldInAdmoxWhiteboard
            || IsAutoFoldInAdmoxBooth
            || IsAutoFoldInQPoint
            || IsAutoFoldInYiYunVisualPresenter
            || IsAutoFoldInMaxHubWhiteboard;

        [JsonProperty("isAutoEnterAnnotationModeWhenExitFoldMode")]
        public bool IsAutoEnterAnnotationModeWhenExitFoldMode { get; set; }

        // 旧版布尔开关，仅用于迁移到 ExitWhiteboardFoldMode，迁移后置 null 不再写回。
        [JsonProperty("isAutoFoldWhenExitWhiteboard")]
        public bool? IsAutoFoldWhenExitWhiteboard { get; set; }

        /// <summary>
        /// 退出白板（含黑板）后浮动栏的去向。
        /// </summary>
        [JsonProperty("exitWhiteboardFoldMode")]
        public ExitFoldMode ExitWhiteboardFoldMode { get; set; } = ExitFoldMode.RestorePrevious;

        [JsonProperty("isAutoFoldInEasiNote")]
        public bool IsAutoFoldInEasiNote { get; set; }

        [JsonProperty("isAutoFoldInEasiNoteIgnoreDesktopAnno")]
        public bool IsAutoFoldInEasiNoteIgnoreDesktopAnno { get; set; }

        /// <summary>
        /// 电子白板（鑫城 OEM，进程名 ElectronicNote）。希沃白板 5 的换皮版本，收纳逻辑与希沃白板 5 一致。
        /// </summary>
        [JsonProperty("isAutoFoldInElectronicNote")]
        public bool IsAutoFoldInElectronicNote { get; set; }

        [JsonProperty("isAutoFoldInEasiCamera")]
        public bool IsAutoFoldInEasiCamera { get; set; }

        /// <summary>
        /// Anyu视频展台（进程名 AnyuCamera）。希沃视频展台的换壳版本，收纳逻辑与希沃视频展台一致。
        /// </summary>
        [JsonProperty("isAutoFoldInAnyuCamera")]
        public bool IsAutoFoldInAnyuCamera { get; set; }

        [JsonProperty("isAutoFoldInEasiNote3")]
        public bool IsAutoFoldInEasiNote3 { get; set; }

        [JsonProperty("isAutoFoldInEasiNote3C")]
        public bool IsAutoFoldInEasiNote3C { get; set; }

        [JsonProperty("isAutoFoldInEasiNote5C")]
        public bool IsAutoFoldInEasiNote5C { get; set; }

        [JsonProperty("isAutoFoldInSeewoPincoTeacher")]
        public bool IsAutoFoldInSeewoPincoTeacher { get; set; }

        [JsonProperty("isAutoFoldInHiteTouchPro")]
        public bool IsAutoFoldInHiteTouchPro { get; set; }
        [JsonProperty("isAutoFoldInHiteLightBoard")]
        public bool IsAutoFoldInHiteLightBoard { get; set; }

        [JsonProperty("isAutoFoldInHiteCamera")]
        public bool IsAutoFoldInHiteCamera { get; set; }

        [JsonProperty("isAutoFoldInWxBoardMain")]
        public bool IsAutoFoldInWxBoardMain { get; set; }
        /*
        [JsonProperty("isAutoFoldInZySmartBoard")]
        public bool IsAutoFoldInZySmartBoard { get; set; } = false;
        */
        [JsonProperty("isAutoFoldInOldZyBoard")]
        public bool IsAutoFoldInOldZyBoard { get; set; }

        [JsonProperty("isAutoFoldInMSWhiteboard")]
        public bool IsAutoFoldInMSWhiteboard { get; set; }

        [JsonProperty("isAutoFoldInAdmoxWhiteboard")]
        public bool IsAutoFoldInAdmoxWhiteboard { get; set; }

        [JsonProperty("isAutoFoldInAdmoxBooth")]
        public bool IsAutoFoldInAdmoxBooth { get; set; }

        [JsonProperty("isAutoFoldInQPoint")]
        public bool IsAutoFoldInQPoint { get; set; }

        [JsonProperty("isAutoFoldInYiYunVisualPresenter")]
        public bool IsAutoFoldInYiYunVisualPresenter { get; set; }

        [JsonProperty("isAutoFoldInMaxHubWhiteboard")]
        public bool IsAutoFoldInMaxHubWhiteboard { get; set; }

        [JsonProperty("isAutoFoldInPPTSlideShow")]
        public bool IsAutoFoldInPPTSlideShow { get; set; }

        [JsonProperty("ignoreBackgroundAutoFoldDuringPpt")]
        public bool IgnoreBackgroundAutoFoldDuringPpt { get; set; } = true;

        // 旧版布尔开关，仅用于迁移到 ExitPPTFoldMode，迁移后置 null 不再写回。
        [JsonProperty("isAutoFoldAfterPPTSlideShow")]
        public bool? IsAutoFoldAfterPPTSlideShow { get; set; }

        /// <summary>
        /// 退出 PPT 放映后浮动栏的去向。
        /// </summary>
        [JsonProperty("exitPPTFoldMode")]
        public ExitFoldMode ExitPPTFoldMode { get; set; } = ExitFoldMode.RestorePrevious;

        [JsonProperty("isAutoKillPPTService")]
        public bool IsAutoKillPPTService { get; set; }

        [JsonProperty("isAutoKillEasiNote")]
        public bool IsAutoKillEasiNote { get; set; }

        /// <summary>
        /// 自动查杀电子白板（鑫城 OEM，进程名 ElectronicNote）。
        /// </summary>
        [JsonProperty("isAutoKillElectronicNote")]
        public bool IsAutoKillElectronicNote { get; set; }

        [JsonProperty("isAutoKillHiteAnnotation")]
        public bool IsAutoKillHiteAnnotation { get; set; }

        [JsonProperty("isAutoKillVComYouJiao")]
        public bool IsAutoKillVComYouJiao { get; set; }

        [JsonProperty("isAutoKillSeewoLauncher2DesktopAnnotation")]
        public bool IsAutoKillSeewoLauncher2DesktopAnnotation { get; set; }

        [JsonProperty("isAutoKillInkCanvas")]
        public bool IsAutoKillInkCanvas { get; set; }

        [JsonProperty("isAutoKillICA")]
        public bool IsAutoKillICA { get; set; }

        [JsonProperty("isAutoKillIDT")]
        public bool IsAutoKillIDT { get; set; }

        [JsonProperty("isSaveScreenshotsInDateFolders")]
        public bool IsSaveScreenshotsInDateFolders { get; set; }

        [JsonProperty("screenshotSaveFormat")]
        public int ScreenshotSaveFormat { get; set; } = 0;

        [JsonProperty("screenshotJpegQuality")]
        public long ScreenshotJpegQuality { get; set; } = 90;

        [JsonProperty("screenshotScaleMode")]
        public int ScreenshotScaleMode { get; set; } = 0;

        [JsonProperty("isAutoSaveStrokesAtScreenshot")]
        public bool IsAutoSaveStrokesAtScreenshot { get; set; }

        [JsonProperty("screenshotSaveLocation")]
        public string ScreenshotSaveLocation = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        [JsonProperty("isSaveScreenshotToCustomLocation")]
        public bool IsSaveScreenshotToCustomLocation { get; set; }

        [JsonProperty("isCopyScreenshotToClipboard")]
        public bool IsCopyScreenshotToClipboard { get; set; }

        [JsonProperty("isAutoSaveStrokesAtClear")]
        public bool IsAutoSaveScreenshotAtClear { get; set; }

        [JsonProperty("isEnablePhotoCorrection")]
        public bool IsEnablePhotoCorrection { get; set; } = false;

        /// <summary>
        /// 照片矫正加速模式：CPU（兼容性最好）/ OpenCL（GPU 通用，推荐）/ CUDA（仅 NVIDIA）。
        /// 若所选模式在运行时不可用（如无 OpenCL/CUDA 驱动），自动回退到 CPU。
        /// </summary>
        [JsonProperty("photoCorrectionAcceleration")]
        public PhotoCorrectionAccelerationMode PhotoCorrectionAcceleration { get; set; } = PhotoCorrectionAccelerationMode.Cpu;

        [JsonProperty("isEnableScanMode")]
        public bool IsEnableScanMode { get; set; } = false;

        [JsonProperty("scanColorMode")]
        public ScanColorMode ScanColorMode { get; set; } = ScanColorMode.EnhancedColor;

        [JsonProperty("isAutoClearWhenExitingWritingMode")]
        public bool IsAutoClearWhenExitingWritingMode { get; set; }

        [JsonProperty("minimumAutomationStrokeNumber")]
        public int MinimumAutomationStrokeNumber { get; set; }

        [JsonProperty("autoSavedStrokesLocation")]
        public string AutoSavedStrokesLocation = Path.Combine(
            !string.IsNullOrWhiteSpace(App.RootPath) ? App.RootPath : AppDomain.CurrentDomain.BaseDirectory,
            "Saves");

        [JsonProperty("autoDelSavedFiles")]
        public bool AutoDelSavedFiles;

        [JsonProperty("autoDelSavedFilesDaysThreshold")]
        public int AutoDelSavedFilesDaysThreshold = 15;

        [JsonProperty("keepFoldAfterSoftwareExit")]
        public bool KeepFoldAfterSoftwareExit { get; set; } = false;

        [JsonProperty("isSaveFullPageStrokes")]
        public bool IsSaveFullPageStrokes;

        [JsonProperty("isUseCustomSaveFileName")]
        public bool IsUseCustomSaveFileName { get; set; } = false;

        [JsonProperty("customSaveFileNameTemplate")]
        public string CustomSaveFileNameTemplate { get; set; } = "{datetime}";

        [JsonProperty("isSaveStrokesAsXML")]
        public bool IsSaveStrokesAsXML { get; set; } = false;

        // 旧 JSON 缺键时先采用旧默认，由一次性迁移结合 XML／整页设置判定。
        [JsonProperty("isSaveStrokesAsUInK", DefaultValueHandling = DefaultValueHandling.Populate)]
        public bool IsSaveStrokesAsUInK { get; set; } = true;

        [JsonProperty("isAutoEnterAnnotationAfterKillHite")]
        public bool IsAutoEnterAnnotationAfterKillHite { get; set; }

        [JsonProperty("isEnableAutoSaveStrokes")]
        public bool IsEnableAutoSaveStrokes { get; set; } = true;

        [JsonProperty("autoSaveStrokesIntervalMinutes")]
        public int AutoSaveStrokesIntervalMinutes { get; set; } = 5;

        [JsonProperty("thoroughlyHideWhenFolded")]
        public bool ThoroughlyHideWhenFolded { get; set; } = false;

        [JsonProperty("floatingWindowInterceptor")]
        public FloatingWindowInterceptorSettings FloatingWindowInterceptor { get; set; } = new FloatingWindowInterceptorSettings();
    }

    public class FloatingWindowInterceptorSettings
    {
        [JsonProperty("isEnabled")]
        public bool IsEnabled { get; set; } = false;

        [JsonProperty("scanIntervalMs")]
        public int ScanIntervalMs { get; set; } = 5000;

        [JsonProperty("autoStart")]
        public bool AutoStart { get; set; } = false;

        [JsonProperty("showNotifications")]
        public bool ShowNotifications { get; set; } = true;

        [JsonProperty("interceptRules")]
        public Dictionary<string, bool> InterceptRules { get; set; } = new Dictionary<string, bool>
        {
            { "SeewoWhiteboard3Floating", false },
            { "SeewoWhiteboard5Floating", false },
            { "SeewoWhiteboard5CFloating", false },
            { "ElectronicNoteFloating", false },
            { "SeewoPincoSideBarFloating", false },
            { "SeewoPincoDrawingFloating", false },
            { "SeewoPincoBoardService", false },
            { "SeewoPPTFloating", false },
            { "AiClassFloating", false },
            { "HiteAnnotationFloating", false },
            { "ChangYanFloating", false },
            { "ChangYanBrushSettings", false },
            { "ChangYanSwipeClear", false },
            { "ChangYanInteraction", false },
            { "ChangYanSubjectApp", false },
            { "ChangYanControl", false },
            { "ChangYanCommonTools", false },
            { "ChangYanSceneToolbar", false },
            { "ChangYanDrawWindow", false },
            { "ChangYanPPTFloating", false },
            { "ChangYanPPTPageControl", false },
            { "ChangYanPPTGoBack", false },
            { "ChangYanPPTPreview", false },
            { "IntelligentClassFloating", false },
            { "IntelligentClassPPTFloating", false },
            { "SeewoDesktopAnnotationFloating", false },
            { "SeewoDesktopSideBarFloating", false }
        };
    }

    public class Advanced
    {
        [JsonProperty("touchCalibration")]
        [JsonConverter(typeof(Ink.TouchCalibrationRecordConverter))]
        public Ink.TouchCalibrationRecord TouchCalibration { get; set; }

        [System.Runtime.Serialization.OnDeserialized]
        private void ValidateCalibration(System.Runtime.Serialization.StreamingContext context)
        {
            // Missing records remain null; invalid/unknown versions never block old profiles.
            if (TouchCalibration?.IsValid() != true) TouchCalibration = null;
        }
        [JsonProperty("isSpecialScreen")]
        public bool IsSpecialScreen { get; set; }

        [JsonProperty("isQuadIR")]
        public bool IsQuadIR { get; set; }

        [JsonProperty("touchMultiplier")]
        public double TouchMultiplier { get; set; } = 0.25;

        [JsonProperty("nibModeBoundsWidth")]
        public int NibModeBoundsWidth { get; set; } = 10;

        [JsonProperty("fingerModeBoundsWidth")]
        public int FingerModeBoundsWidth { get; set; } = 30;

        [JsonProperty("nibModeBoundsWidthThresholdValue")]
        public double NibModeBoundsWidthThresholdValue { get; set; } = 2.5;

        [JsonProperty("fingerModeBoundsWidthThresholdValue")]
        public double FingerModeBoundsWidthThresholdValue { get; set; } = 2.5;

        [JsonProperty("nibModeBoundsWidthEraserSize")]
        public double NibModeBoundsWidthEraserSize { get; set; } = 0.8;

        [JsonProperty("fingerModeBoundsWidthEraserSize")]
        public double FingerModeBoundsWidthEraserSize { get; set; } = 0.8;

        [JsonProperty("eraserBindTouchMultiplier")]
        public bool EraserBindTouchMultiplier { get; set; }

        [JsonProperty("isLogEnabled")]
        public bool IsLogEnabled { get; set; } = true;

        [JsonProperty("isSaveLogByDate")]
        public bool IsSaveLogByDate { get; set; } = true;

        [JsonProperty("isDebugConsoleEnabled")]
        public bool IsDebugConsoleEnabled { get; set; } = false;

        [JsonProperty("logLevel")]
        public string LogLevel { get; set; } = "Trace";
        /// <summary>
        /// 显示渲染帧率 HUD：实时显示 WPF 真实出帧率、最差帧耗时与刷新率基准。
        /// </summary>
        [JsonProperty("isRenderFpsOverlayEnabled")]
        public bool IsRenderFpsOverlayEnabled { get; set; } = false;

        /// <summary>
        /// 右上角诊断 HUD 的分区显示选项。HUD 总开关仍在 Debug 页。
        /// </summary>
        [JsonProperty("hud")]
        public HudDisplaySettings Hud { get; set; } = new HudDisplaySettings();

        /// <summary>
        /// 无限帧率：取消应用侧的帧率自限速（动画不被量化到 60fps、渲染优先级不降级）。
        /// 注意显示器刷新率仍是物理上限，WPF 的呈现节奏由合成器 vsync 驱动。
        /// </summary>
        [JsonProperty("isUnlimitedFrameRateEnabled")]
        public bool IsUnlimitedFrameRateEnabled { get; set; } = false;

        /// <summary>
        /// 全局动画播放速度倍率，范围 0.1 ~ 10，默认 1.0。
        /// 数值即倍速：10 最快，0.1 最慢。仅用于调试观察动画细节。
        /// 键名带 v2：旧版语义相反（数值大=慢），改名让旧配置自然回落到默认 1.0，
        /// 避免旧值被反向解释（旧 10x 慢放会被读成 10 倍速）。
        /// </summary>
        [JsonProperty("animationPlaybackSpeedV2")]
        public double AnimationSpeedMultiplier { get; set; } = 1.0;

        [JsonProperty("isPPTComDebugProbeEnabled")]
        public bool IsPPTComDebugProbeEnabled { get; set; } = false;

        [JsonProperty("isPPTPageFlipPreviewVisible")]
        public bool IsPPTPageFlipPreviewVisible { get; set; } = false;

        /// <summary>
        /// 实时笔迹超级详细调试日志（FrameWait/Redraw/点数等），独立于性能监测开关，默认关闭。
        /// </summary>
        [JsonProperty("isRealtimeInkDebugLogEnabled")]
        public bool IsRealtimeInkDebugLogEnabled { get; set; } = false;

        /// <summary>
        /// 实时墨迹改由独立墨水线程渲染（HostVisual + VisualTarget，与希沃 DynamicRenderer 同构）。
        /// 打开后主 UI 线程不再参与实时笔迹的绘制与合成；关闭则回退主线程自绘。默认开启。
        /// </summary>
        [JsonProperty("isMultithreadedInkEnabled")]
        public bool IsMultithreadedInkEnabled { get; set; } = true;

        /// <summary>
        /// 干墨最终呈现后端偏好。默认自动选择；实际可用后端由运行时能力探测决定。
        /// </summary>
        [JsonProperty("dryInkPresenter")]
        public DryInkPresentationBackend? DryInkPresenter { get; set; }

        /// <summary>
        /// 工具栏窗口调试描边：窗口四周画一条细线、中心画一个圆点，
        /// 用于核对小窗几何、把手锚点与动画余量。
        /// </summary>
        [JsonProperty("isFloatingBarWindowDebugOverlayEnabled")]
        public bool IsFloatingBarWindowDebugOverlayEnabled { get; set; } = false;

        /// <summary>
        /// 菜单弹出/收起动画的诊断日志（AnimationLog），默认关闭。
        /// 打开后每次状态切换往日志写一条，排查菜单动画问题时用。
        /// </summary>
        [JsonProperty("isPopupAnimationLogEnabled")]
        public bool IsPopupAnimationLogEnabled { get; set; } = false;

        [JsonProperty("isEnableFullScreenHelper")]
        public bool IsEnableFullScreenHelper { get; set; }

        [JsonProperty("isEnableEdgeGestureUtil")]
        public bool IsEnableEdgeGestureUtil { get; set; }

        [JsonProperty("edgeGestureUtilOnlyAffectBlackboardMode")]
        public bool EdgeGestureUtilOnlyAffectBlackboardMode { get; set; }

        [JsonProperty("isEnableForceFullScreen")]
        public bool IsEnableForceFullScreen { get; set; }

        [JsonProperty("isEnableResolutionChangeDetection")]
        public bool IsEnableResolutionChangeDetection { get; set; }

        [JsonProperty("isEnableDPIChangeDetection")]
        public bool IsEnableDPIChangeDetection { get; set; }

        [JsonProperty("isSecondConfirmWhenShutdownApp")]
        public bool IsSecondConfirmWhenShutdownApp { get; set; }

        [JsonProperty("isEnableAvoidFullScreenHelper")]
        public bool IsEnableAvoidFullScreenHelper { get; set; } = OSVersion.GetOperatingSystem() >= OSVersionExtension.OperatingSystem.Windows11;

        [JsonProperty("avoidFullScreenPolicy")]
        public AvoidFullScreenPolicy AvoidFullScreenPolicy { get; set; }
            = OSVersion.GetOperatingSystem() >= OSVersionExtension.OperatingSystem.Windows11
                ? AvoidFullScreenPolicy.WorkArea
                : AvoidFullScreenPolicy.Disabled;

        [JsonProperty("isAutoBackupBeforeUpdate")]
        public bool IsAutoBackupBeforeUpdate { get; set; } = true;

        [JsonProperty("isAutoBackupEnabled")]
        public bool IsAutoBackupEnabled { get; set; } = true;

        [JsonProperty("autoBackupIntervalDays")]
        public int AutoBackupIntervalDays { get; set; } = 7;

        [JsonProperty("lastAutoBackupTime")]
        public DateTime LastAutoBackupTime { get; set; } = DateTime.MinValue;

        [JsonProperty("isNoFocusMode")]
        public bool IsNoFocusMode { get; set; } = true;

        [JsonProperty("isAlwaysOnTop")]
        public bool IsAlwaysOnTop { get; set; } = true;

        [JsonProperty("enableUIAccessTopMost")]
        public bool EnableUIAccessTopMost { get; set; } = false;

        [JsonProperty("uiaMode")]
        public UIAMode UIAMode { get; set; } = UIAMode.UserToken;

        [JsonProperty("isEnableUriScheme")]
        public bool IsEnableUriScheme { get; set; } = false;

        [JsonProperty("windowMode")]
        public bool WindowMode { get; set; } = true;

        [JsonProperty("enableMultiScreenSupport")]
        public bool EnableMultiScreenSupport { get; set; } = true;

        [JsonProperty("followMouseForScreenSelection")]
        public bool FollowMouseForScreenSelection { get; set; } = true;
    }

    public class InkToShape
    {
        [JsonProperty("isInkToShapeEnabled")]
        public bool IsInkToShapeEnabled { get; set; } = true;
        [JsonProperty("isInkToShapeNoFakePressureRectangle")]
        public bool IsInkToShapeNoFakePressureRectangle { get; set; }
        [JsonProperty("isInkToShapeNoFakePressureTriangle")]
        public bool IsInkToShapeNoFakePressureTriangle { get; set; }
        [JsonProperty("isInkToShapeTriangle")]
        public bool IsInkToShapeTriangle { get; set; } = true;
        [JsonProperty("isInkToShapeRectangle")]
        public bool IsInkToShapeRectangle { get; set; } = true;
        [JsonProperty("isInkToShapeRounded")]
        public bool IsInkToShapeRounded { get; set; } = true;
        /// <summary>Enable semantic recognition of hand-drawn wireframe solids.</summary>
        [JsonProperty("enableSolidGeometryRecognition")]
        public bool EnableSolidGeometryRecognition { get; set; } = true;
        /// <summary>Recent stroke context used for solid geometry recognition (5-80).</summary>
        [JsonProperty("solidGeometryContextStrokeCount")]
        public int SolidGeometryContextStrokeCount { get; set; } = 20;
        [JsonProperty("solidGeometryEnableCuboid")]
        public bool SolidGeometryEnableCuboid { get; set; } = true;
        [JsonProperty("solidGeometryEnableSquarePyramid")]
        public bool SolidGeometryEnableSquarePyramid { get; set; } = true;
        [JsonProperty("solidGeometryEnableTriangularPrism")]
        public bool SolidGeometryEnableTriangularPrism { get; set; } = true;
        [JsonProperty("solidGeometryEnableTetrahedron")]
        public bool SolidGeometryEnableTetrahedron { get; set; } = true;
        [JsonProperty("lineStraightenSensitivity")]
        public double LineStraightenSensitivity { get; set; } = 0.20;
        [JsonProperty("lineNormalizationThreshold")]
        public double LineNormalizationThreshold { get; set; } = 0.5;
        [JsonProperty("shapeRecognitionEngine")]
        public int ShapeRecognitionEngine { get; set; }
        [JsonProperty("enableWinRtHandwritingStrokeBeautify")]
        public bool EnableWinRtHandwritingStrokeBeautify { get; set; }
        [JsonProperty("handwritingCorrectionFontFamily")]
        public string HandwritingCorrectionFontFamily { get; set; } = "Ink Free,KaiTi,Segoe Script";
        /// <summary>手写识别器语言覆盖 LCID。0=跟随系统；其余值见 HandwritingRecognitionTuning 支持。</summary>
        [JsonProperty("handwritingLanguageOverrideLcid")]
        public int HandwritingLanguageOverrideLcid { get; set; }
        /// <summary>收笔后延迟识别的毫秒数（300-5000，默认 2000），多笔一字时等用户写完再识别。</summary>
        [JsonProperty("handwritingBeautifyDebounceMs")]
        public int HandwritingBeautifyDebounceMs { get; set; } = 2000;
    }

    public class RandSettings
    {
        public const int DefaultTotalStudents = 60;
        public const int MinTotalStudents = 10;
        public const int MaxTotalStudents = 200;

        private int _totalStudents = DefaultTotalStudents;

        public static int NormalizeTotalStudents(int totalStudents)
        {
            return Math.Clamp(totalStudents, MinTotalStudents, MaxTotalStudents);
        }

        [JsonProperty("displayRandWindowNamesInputBtn")]
        public bool DisplayRandWindowNamesInputBtn { get; set; }
        [JsonProperty("randWindowOnceCloseLatency")]
        public double RandWindowOnceCloseLatency { get; set; } = 2.5;
        [JsonProperty("randWindowOnceMaxStudents")]
        public int RandWindowOnceMaxStudents { get; set; } = 10;
        [JsonProperty("totalStudents")]
        public int TotalStudents
        {
            get => _totalStudents;
            set => _totalStudents = NormalizeTotalStudents(value);
        }
        [JsonProperty("showRandomAndSingleDraw")]
        public bool ShowRandomAndSingleDraw { get; set; } = true;
        [JsonProperty("directCallCiRand")]
        public bool DirectCallCiRand { get; set; }
        [JsonProperty("externalCallerType")]
        public int ExternalCallerType { get; set; } = 0;
        [JsonProperty("selectedBackgroundIndex")]
        public int SelectedBackgroundIndex { get; set; }
        [JsonProperty("customPickNameBackgrounds")]
        public List<CustomPickNameBackground> CustomPickNameBackgrounds { get; set; } = new List<CustomPickNameBackground>();
        [JsonProperty("useLegacyTimerUI")]
        public bool UseLegacyTimerUI { get; set; } = false;
        [JsonProperty("useNewStyleUI")]
        public bool UseNewStyleUI { get; set; } = true;
        [JsonProperty("timerVolume")]
        public double TimerVolume { get; set; } = 1.0;
        [JsonProperty("customTimerSoundPath")]
        public string CustomTimerSoundPath { get; set; } = "";
        [JsonProperty("enableOvertimeCountUp")]
        public bool EnableOvertimeCountUp { get; set; } = false;
        [JsonProperty("enableOvertimeRedText")]
        public bool EnableOvertimeRedText { get; set; } = false;
        [JsonProperty("enableProgressiveReminder")]
        public bool EnableProgressiveReminder { get; set; } = false;
        [JsonProperty("progressiveReminderVolume")]
        public double ProgressiveReminderVolume { get; set; } = 1.0;
        [JsonProperty("progressiveReminderSoundPath")]
        public string ProgressiveReminderSoundPath { get; set; } = "";
        [JsonProperty("useNewRollCallUI")]
        public bool UseNewRollCallUI { get; set; } = true;
        [JsonProperty("enableMLAvoidance")]
        public bool EnableMLAvoidance { get; set; } = true;
        [JsonProperty("mlAvoidanceHistoryCount")]
        public int MLAvoidanceHistoryCount { get; set; } = 50;
        [JsonProperty("mlAvoidanceWeight")]
        public double MLAvoidanceWeight { get; set; } = 1.0;
        [JsonProperty("enableQuickDraw")]
        public bool EnableQuickDraw { get; set; } = true;
        [JsonProperty("quickDrawExternalCaller")]
        public bool QuickDrawExternalCaller { get; set; }
        [JsonProperty("enableQuickDrawFinalJump")]
        public bool EnableQuickDrawFinalJump { get; set; }
        [JsonProperty("quickDrawFinalJumpProbability")]
        public double QuickDrawFinalJumpProbability { get; set; } = 0.3;
        [JsonProperty("quickDrawFinalJumpSettleDelaySeconds")]
        public double QuickDrawFinalJumpSettleDelaySeconds { get; set; } = 0.5;
        [JsonProperty("enableQuickDrawFinalJumpPulse")]
        public bool EnableQuickDrawFinalJumpPulse { get; set; } = true;
        [JsonProperty("nameRosters")]
        public List<NameRoster> NameRosters { get; set; } = new List<NameRoster>();
        [JsonProperty("selectedNameRosterGuid")]
        public string SelectedNameRosterGuid { get; set; } = "";
    }

    public class NameRoster
    {
        [JsonProperty("guid")]
        public string Guid { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        // 名单内容（每行一人），与 Names.txt 的格式保持一致
        [JsonProperty("namesContent")]
        public string NamesContent { get; set; } = "";

        // 替换规则内容（每行一条），与 Replace.txt 的格式保持一致
        [JsonProperty("replaceContent")]
        public string ReplaceContent { get; set; } = "";

        public NameRoster(string guid, string name)
        {
            Guid = guid;
            Name = name;
        }

        // 用于JSON序列化
        public NameRoster() { }
    }

    public class CustomPickNameBackground
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("filePath")]
        public string FilePath { get; set; }

        public CustomPickNameBackground(string name, string filePath)
        {
            Name = name;
            FilePath = filePath;
        }

        // 用于JSON序列化
        public CustomPickNameBackground() { }
    }

    public class CustomFloatingBarIcon
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("filePath")]
        public string FilePath { get; set; }

        public CustomFloatingBarIcon(string name, string filePath)
        {
            Name = name;
            FilePath = filePath;
        }

        // 用于JSON序列化
        public CustomFloatingBarIcon() { }
    }

    public class ModeSettings
    {
        [JsonProperty("isPPTOnlyMode")]
        public bool IsPPTOnlyMode { get; set; } = false; // 是否为仅PPT模式，默认为false（正常模式）
    }

    public class CameraSettings
    {
        [JsonProperty("rotationAngle")]
        public int RotationAngle { get; set; } = 0;

        [JsonProperty("resolutionWidth")]
        public int ResolutionWidth { get; set; } = 1920;

        [JsonProperty("resolutionHeight")]
        public int ResolutionHeight { get; set; } = 1080;

        [JsonProperty("selectedCameraIndex")]
        public int SelectedCameraIndex { get; set; } = 0;
    }

    public class DlassSettings
    {
        [JsonProperty("userToken")]
        public string UserToken { get; set; } = string.Empty;

        [JsonProperty("savedTokens")]
        public List<string> SavedTokens { get; set; } = new List<string>();

        [JsonProperty("selectedClassName")]
        public string SelectedClassName { get; set; } = string.Empty;

        [JsonProperty("apiBaseUrl")]
        public string ApiBaseUrl { get; set; } = "https://dlass.tech";

        [JsonProperty("isAutoUploadNotes")]
        public bool IsAutoUploadNotes { get; set; } = false;

        private int _autoUploadDelayMinutes = 0;
        [JsonProperty("autoUploadDelayMinutes")]
        public int AutoUploadDelayMinutes
        {
            get { return _autoUploadDelayMinutes; }
            set { _autoUploadDelayMinutes = Math.Max(0, value); }
        }

        [JsonProperty("webDavUrl")]
        public string WebDavUrl { get; set; } = string.Empty;

        [JsonProperty("webDavUsername")]
        public string WebDavUsername { get; set; } = string.Empty;

        [JsonProperty("webDavPassword")]
        public string WebDavPassword { get; set; } = string.Empty;

        [JsonProperty("webDavRootDirectory")]
        public string WebDavRootDirectory { get; set; } = string.Empty;
    }

    public class UploadSettings
    {
        [JsonProperty("uploadDelayMinutes")]
        public int UploadDelayMinutes
        {
            get { return _uploadDelayMinutes; }
            set { _uploadDelayMinutes = Math.Max(0, Math.Min(60, value)); }
        }
        private int _uploadDelayMinutes = 0;

        [JsonProperty("enabledProviders")]
        public List<string> EnabledProviders
        {
            get { return _enabledProviders; }
            set { _enabledProviders = value ?? new List<string>(); }
        }
        private List<string> _enabledProviders = new List<string>();
    }

    public class MiniWhiteboardSettings
    {
        [JsonProperty("isEnabled")]
        public bool IsEnabled { get; set; } = true;

        [JsonProperty("defaultWidth")]
        public double DefaultWidth { get; set; } = 400;

        [JsonProperty("defaultHeight")]
        public double DefaultHeight { get; set; } = 300;

        [JsonProperty("defaultOpacity")]
        public double DefaultOpacity { get; set; } = 0.95;

        [JsonProperty("backgroundColor")]
        public string BackgroundColor { get; set; } = "#FF2A2A2A";

        [JsonProperty("syncWithPPTPages")]
        public bool SyncWithPPTPages { get; set; } = true;

        [JsonProperty("penWidth")]
        public double PenWidth { get; set; } = 3;

        [JsonProperty("penColor")]
        public string PenColor { get; set; } = "#FFFFFFFF";

        [JsonProperty("currentColorIndex")]
        public int CurrentColorIndex { get; set; } = 0; // 0=White, 1=Black, 2=Red, 3=Orange, 4=Yellow, 5=Green, 6=Blue, 7=Purple
    }
}
