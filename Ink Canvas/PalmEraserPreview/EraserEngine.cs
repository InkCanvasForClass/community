#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using Ink_Canvas.Ink;

namespace Ink_Canvas.PalmEraserPreview;

/// <summary>
/// 面积擦引擎 —— 与界面完全解耦的纯后端，尺寸单位一律用**物理像素 px**。
/// 职责链：两路来源仲裁（自适应锁定 / 手动指定）→ 中值滤波 → K 定值放大 → 形状/长宽比 → 算出擦除区大小。
/// <para>
/// K 定值 = 手掌像素面积（a1×a2，外接矩形）÷ 标定时手掌按压上报的触摸尺寸乘积（b1×b2）。
/// 系统报多少触摸像素面积，乘倍率就是手掌擦要显示的像素面积；启用压感后再按压力缩小或放大。
/// </para>
/// </summary>
public sealed class EraserEngine
{
    public const long SourceFreshMs = 300;        // 来源新鲜窗口
    public const long SourceLockObserveMs = 300;  // 自适应：连续有效达到此时长就锁定，锁后不再切换
    public const int ContactHistoryMax = 5;       // 中值滤波窗口
    public const double MinContactPx = 0.5;       // 小于此像素尺寸视为"驱动未上报有效接触面积"

    /// <summary>不启用压感时的模拟压感：原生计数 512 / 1024 = 0.5（无压感设备的中间值）。</summary>
    public const double SimulatedPressureRaw = 512;
    public static double SimulatedPressure01 => SimulatedPressureRaw / 1024.0;

    /// <summary>书写点基准直径（px）：压感倍数 = 1× 时的直径。</summary>
    public const double WritingDotBasePx = 14;

    private static readonly ContactSource[] PriorityOrder =
        { ContactSource.RawHid, ContactSource.Wpf };

    // ================= 由外部喂入：标定值（全部物理像素）=================

    /// <summary>物理像素 / DIU（= DPI 缩放）：px → 预览区 DIU 换算用。</summary>
    public double PxPerDiuX { get; set; } = 1;
    public double PxPerDiuY { get; set; } = 1;

    public double PalmWidthPx { get; set; }        // a2 宽（横向）
    public double PalmHeightPx { get; set; }       // a1 高（纵向）
    /// <summary>标定测得的手掌按压面积 b1×b2（px²）：K 的分母。0 = 未标定。</summary>
    public double PalmContactAreaPx2 { get; set; }
    /// <summary>标定测得的手指按压面积 c1×c2（px²）：切换阈值滑块的下界。</summary>
    public double FingerContactAreaPx2 { get; set; }

    private readonly Dictionary<ContactSource, (double Palm, double Finger)> _calibrationAreas = new();
    private ContactSource _calibrationSource;

    /// <summary>
    /// 写入某个输入来源自己的手掌/手指按压面积。v2 校准里 Raw 与 WPF 的量纲不同，
    /// 预览必须跟随当前锁定来源，不能一直拿 WPF 的数值算 Raw 的绿框。
    /// </summary>
    public void SetCalibrationAreas(ContactSource source, double palmArea, double fingerArea)
    {
        if (source == ContactSource.None)
            return;

        bool hasCalibration = palmArea > 0 || fingerArea > 0;
        if (hasCalibration)
            _calibrationAreas[source] = (Math.Max(0, palmArea), Math.Max(0, fingerArea));
        else
            _calibrationAreas.Remove(source);

        // 尚未收到实时样本时按默认优先级重选；已有生效来源时只更新它自己的标定值。
        if (_active == ContactSource.None && _locked == ContactSource.None)
            ApplyDefaultCalibrationAreas();
        else if (_calibrationSource == source)
            ApplyCalibrationAreas(source);
    }

    private void ApplyCalibrationAreas(ContactSource source)
    {
        _calibrationSource = source;
        if (_calibrationAreas.TryGetValue(source, out var areas))
        {
            PalmContactAreaPx2 = areas.Palm;
            FingerContactAreaPx2 = areas.Finger;
        }
        else
        {
            PalmContactAreaPx2 = 0;
            FingerContactAreaPx2 = 0;
        }
    }

    private void ApplyDefaultCalibrationAreas()
    {
        ContactSource source = Mode switch
        {
            SourceMode.RawHid => ContactSource.RawHid,
            SourceMode.SoftwareWpf => ContactSource.Wpf,
            _ => ResolveDefaultCalibrationSource()
        };
        ApplyCalibrationAreas(source);
    }

    private ContactSource ResolveDefaultCalibrationSource()
    {
        foreach (ContactSource source in PriorityOrder)
            if (_calibrationAreas.ContainsKey(source))
                return source;
        return ContactSource.None;
    }

    /// <summary>手掌像素面积（K 的分子）：固定按外接矩形 a1×a2 计算。</summary>
    public double PalmAreaPx2 => PalmWidthPx > 0 && PalmHeightPx > 0 ? PalmWidthPx * PalmHeightPx : 0;

    /// <summary>手掌外接矩形长宽比 w/h（&lt;=0 = 未设定）。</summary>
    public double PalmAspect => PalmWidthPx > 0 && PalmHeightPx > 0 ? PalmWidthPx / PalmHeightPx : 0;

    // ================= 设置（界面绑定） =================

    public SourceMode Mode { get; private set; } = SourceMode.Auto;

    /// <summary>自适应已锁定的来源（None = 还在识别中）；锁定后不再切换，另一个来源一律忽略。</summary>
    public ContactSource LockedSource => _locked;

    /// <summary>当前实际生效的来源（None = 无）。</summary>
    public ContactSource ActiveSource => _active;

    /// <summary>当前手掌/手指按压面积采用的校准来源。</summary>
    public ContactSource CalibrationSource => _calibrationSource;

    /// <summary>
    /// 指定用哪一台 HID 触摸屏（设备键 = HidReader 的设备名路径，来自下拉）。
    /// 空 = 自动：用**第一台**持续出有效接触的 HID 设备（多块触摸屏时避免两台的样本互相顶替、尺寸来回跳）。
    /// </summary>
    public string RawHidDeviceKey { get; private set; } = "";

    /// <summary>HID 宽/高计数 → 像素的换算方式（只影响擦除区**形状比例**；面积恒按各向同性算，与它无关）。</summary>
    public HidSizeScale SizeScale { get; private set; } = HidSizeScale.Stretch;

    public EraserShape Shape { get; set; } = EraserShape.Rectangle;

    /// <summary>长宽比来源：跟随触摸尺寸 / 自定义（<see cref="CustomAspect"/>）。</summary>
    public AspectSource Aspect { get; set; } = AspectSource.Custom;

    /// <summary>自定义长宽比 W/H（1:1 = 正圆）。</summary>
    public double CustomAspect { get; set; } = 9.0 / 14.0;

    /// <summary>手掌擦随触摸尺寸（按多大擦多大）：擦除面积 = 接触面积 × 生效 K；关闭则固定为手掌面积 × 倍率。</summary>
    public bool FollowSize { get; set; } = true;

    /// <summary>手掌擦启用压感：低于 1× 压感会缩小，高于它会放大到满压倍率。关闭则固定 1×。</summary>
    public bool PalmPressureEnabled { get; set; } = false;

    /// <summary>书写启用压感；关闭则用模拟压感 0.5（512/1024）。</summary>
    public bool WritingUsesPressure { get; set; } = true;

    /// <summary>书写是否也随接触尺寸：开启后书写点再乘 √(接触面积 ÷ 手掌按压面积)。</summary>
    public bool WritingFollowSize { get; set; } = false;

    /// <summary>锁定手掌大小：手掌擦的擦除区「只增不减」——同一次按压内取最大值，抬手后再重来。按指独立。</summary>
    public bool LockPalmSize { get; set; } = false;

    /// <summary>「擦时只增不减」实际是否生效：「随尺寸」或手掌擦压感至少开一个，同一次按压内面积才会有变化；
    /// 两个都关时面积恒定，没有可锁的量（界面同步隐藏该开关）。</summary>
    private bool LockPalmSizeActive => LockPalmSize && (FollowSize || PalmPressureEnabled);

    /// <summary>平滑抖动：对压感做指数平滑、对擦除区尺寸加死区，避免轻微抖动导致擦除区一直闪。默认开。</summary>
    public bool SmoothJitter { get; set; } = true;

    /// <summary>多触点求和（多点识别为手掌擦）：一帧里出现 ≥<see cref="MultiTouchPalmMin"/> 个接触时，整帧当一块手掌 → 判擦，并按其面积和。默认开。</summary>
    public bool MultiTouchAsPalm { get; set; } = false;

    /// <summary>判手掌的最少触点数（2~5）。调大即可放过多指书写（如 3 → ≤2 指仍走书写）。</summary>
    public int MultiTouchPalmMin { get; set; } = 3;

    /// <summary>多点判手掌的「时间窗」(ms)：先后按下相差不超过它的接触，算同一次按压（触摸屏上报有延迟）。默认 200。</summary>
    public int PalmGroupWindowMs { get; set; } = 200;

    /// <summary>多点判手掌的「大小范围」系数：把时间窗内这一组接触的所有点叠在一个坐标系里，
    /// X 方向最远两点的差 = 宽、Y 同理 = 高；宽高 ≤ 手掌标定宽高 × 该系数才算手掌。默认 1.0。</summary>
    public double PalmGroupTol { get; set; } = 1.0;

    /// <summary>随触摸尺寸时，擦除区大小相对「手掌标定面积」的限制：不限 / 下限 / 上限（默认下限）。
    /// 不限 = 接触面积×K（可小可大）；下限 = 不小于手掌（只增不减）；上限 = 不超过手掌（只减不增）。</summary>
    public PalmLimit SizeLimit { get; set; } = PalmLimit.Floor;

    /// <summary>启用面积阈值：接触面积低于阈值判为「书写」；关闭则一律按手掌擦处理。</summary>
    public bool AreaThresholdEnabled { get; set; } = true;

    /// <summary>K 倍率 ×0.5~×2：直接乘在 K 上（1.0 = 不调整）。</summary>
    public double KTrim { get; set; } = 1.0;

    // ---- 擦/写切换阈值（绝对值，px²；自动默认 = (b + c) / 2）----

    /// <summary>当前擦写切换阈值（绝对，px²）。</summary>
    public double AreaThresholdPx2 { get; set; }
    /// <summary>自动默认值 = (手掌 + 手指) / 2。</summary>
    public double AutoThresholdAreaPx2
        => PalmContactAreaPx2 > 0 && FingerContactAreaPx2 > 0
            ? (PalmContactAreaPx2 + FingerContactAreaPx2) / 2.0
            : PalmContactAreaPx2 > 0 ? PalmContactAreaPx2 : 0;
    /// <summary>滑块的绝对区间 [手指, 手掌] 是否可用。</summary>
    public bool HasThresholdRange
        => PalmContactAreaPx2 > 0 && FingerContactAreaPx2 > 0 && Math.Abs(PalmContactAreaPx2 - FingerContactAreaPx2) > 1e-9;

    /// <summary>
    /// 当前阈值在 [手指, 手掌] 区间内的归一化位置，对应设置里的 PalmAreaThresholdRatio。
    /// </summary>
    public double AreaThresholdRatio
    {
        get
        {
            if (PalmContactAreaPx2 > FingerContactAreaPx2 && FingerContactAreaPx2 >= 0)
            {
                double ratio = (AreaThresholdPx2 - FingerContactAreaPx2)
                    / (PalmContactAreaPx2 - FingerContactAreaPx2);
                return double.IsFinite(ratio) ? Math.Clamp(ratio, 0, 1) : 0.5;
            }
            return 0.5;
        }
        set => AreaThresholdPx2 = MapAreaThresholdRatio(value);
    }

    /// <summary>把归一化阈值比例映射到当前来源的绝对面积阈值。</summary>
    public double MapAreaThresholdRatio(double ratio)
    {
        if (!double.IsFinite(ratio))
            ratio = 0.5;
        ratio = Math.Clamp(ratio, 0, 1);
        if (PalmContactAreaPx2 > FingerContactAreaPx2 && FingerContactAreaPx2 >= 0)
        {
            return FingerContactAreaPx2
                + (PalmContactAreaPx2 - FingerContactAreaPx2) * ratio;
        }
        return AutoThresholdAreaPx2;
    }

    // ---- 压感缩放：p=阈值 → 1×；更低压感线性缩到 1/max，更高线性放大到 max ----

    public double PalmPressureThreshold { get; set; } = SimulatedPressure01;   // 默认 = b3（标定填入）
    public double PalmNormMax { get; set; } = 2.0;                            // 1~3
    public double WritingPressureThreshold { get; set; } = SimulatedPressure01; // 默认 = c3（标定填入）
    public double WritingNormMax { get; set; } = 2.0;                         // 1~3

    /// <summary>当前实时压力（0~1），由界面每次样本喂入。</summary>
    public double? CurrentPressure { get; set; }

    private long _lastPressureTicks;

    /// <summary>喂入一次实时压力；null 表示该样本不带压感（保留上一值，但会随新鲜窗口过期成 0）。
    /// 开启「平滑抖动」时对压感做指数平滑（EMA），避免轻微抖动被 g² 放大成擦除区一直闪。</summary>
    public void NotePressure(double? p)
    {
        if (p is not double v)
            return;

        v = Math.Clamp(v, 0, 1);
        if (SmoothJitter)
        {
            double s = _smoothPressure is double prev ? prev + PressureSmoothAlpha * (v - prev) : v;
            if (_smoothPressure is not double || Math.Abs(s - _smoothPressure.Value) >= PressureDeadband)
                _smoothPressure = s;
            CurrentPressure = _smoothPressure;
        }
        else
        {
            _smoothPressure = v;
            CurrentPressure = v;
        }
        _lastPressureTicks = Environment.TickCount64;
    }

    private double? _smoothPressure;

    /// <summary>压感指数平滑系数（越小越稳、越滞后）。</summary>
    public const double PressureSmoothAlpha = 0.20;
    /// <summary>平滑后的压感变化小于此值就不更新（抑制闪动）。</summary>
    public const double PressureDeadband = 0.004;

    /// <summary>生效压感：只有新鲜窗口内收到过压感才算数，抬手/停报后一律按 0。</summary>
    public double EffectivePressure01 =>
        CurrentPressure is double v && Environment.TickCount64 - _lastPressureTicks <= SourceFreshMs
            ? Math.Clamp(v, 0, 1) : 0.0;

    /// <summary>手掌擦实际使用的压感：启用→实测（过期按 0）；关闭→模拟 512/1024 = 0.5。</summary>
    public double PalmPressure01 => PalmPressureEnabled ? EffectivePressure01 : SimulatedPressure01;

    /// <summary>书写实际使用的压感：启用→实测（过期按 0）；关闭→模拟 512/1024 = 0.5。</summary>
    public double WritingPressure01 => WritingUsesPressure ? EffectivePressure01 : SimulatedPressure01;

    /// <summary>压感倍数：阈值对应 1×；0 压感对应 1/max，满压对应 max。</summary>
    public static double NormGain(double p01, double threshold, double normMax)
    {
        double max = Math.Clamp(normMax, 1, 3);
        if (max <= 1)
            return 1.0;

        double min = 1 / max;
        double pressure = Math.Clamp(p01, 0, 1);
        double oneXPressure = Math.Clamp(threshold, 0, 1);
        if (oneXPressure <= 0)
            return 1 + pressure * (max - 1);
        if (pressure < oneXPressure)
            return min + (1 - min) * (pressure / oneXPressure);
        if (oneXPressure >= 1)
            return 1.0;
        return 1 + (pressure - oneXPressure) / (1 - oneXPressure) * (max - 1);
    }

    /// <summary>手掌擦当前压感倍数；关闭压感时固定 1×。</summary>
    public double PalmGain => PalmPressureEnabled
        ? NormGain(PalmPressure01, PalmPressureThreshold, PalmNormMax)
        : 1.0;

    /// <summary>书写当前压感倍数；关闭压感时固定 1×。</summary>
    public double WritingGain => WritingUsesPressure
        ? NormGain(WritingPressure01, WritingPressureThreshold, WritingNormMax)
        : 1.0;

    // ================= 结果状态 =================

    public string SizeHint { get; private set; } = "";

    /// <summary>一根手指/接触的独立状态：多指各画各的框，滤波/峰值/锁定/判定全按指分开。</summary>
    private sealed class Track
    {
        public long LastTicks;
        public long DownTicks;           // 本次按下的时刻（首次出现）：用于「时间窗」把先后到来的接触归成一组
        public readonly List<Rect> History = new();
        public Rect? Median;             // 中值滤波后的最新接触矩形（px）
        public double LastPxW, LastPxH;
        public double PeakPxW, PeakPxH;
        public double LockedAreaPx2;     // 锁定模式：本指本次按压内见过的最大擦除区面积
        public bool PalmLatched;         // 锁定模式：本指已判定为手掌擦（保持到抬手，不再退回书写）
        public bool MultiPalm;           // 多点判手掌：本指所属组被判定为手掌擦
        public bool MultiDecided;        // 多点判手掌：本指所属组已「定夺」（定完不再改，直到抬手）
        public double ShownW, ShownH;    // 平滑抖动：上次画出来的擦除区尺寸（px），微动沿用
        public double RawCx, RawCy;      // 最新一帧的**原始**中心：位置不参与滤波（滤波只用于尺寸）

        /// <summary>对外使用的当前接触矩形：<b>尺寸取中值滤波结果、位置取最新原始值</b>。
        /// 位置不滤波 → 画布的点/擦除区永远跟着手指走，没有中值滞后（末梢不再漏点）；
        /// 尺寸仍滤波 → 手掌/书写判定与擦除区大小不会因 W/H 噪声来回闪。</summary>
        public Rect? Current => Median is Rect m
            ? new Rect(RawCx - m.Width / 2, RawCy - m.Height / 2, m.Width, m.Height)
            : null;
    }

    private readonly Dictionary<int, Track> _tracks = new();

    /// <summary>按指的接触矩形（**物理像素**；尺寸=中值滤波值、位置=最新原始值；多指=多项，单指=1 项）。
    /// 抬手/超窗的指自动消失。</summary>
    public IReadOnlyList<(int Id, Rect Rect)> LastContacts
        => _tracks.Where(kv => kv.Value.Current is not null)
                  .Select(kv => (kv.Key, kv.Value.Current!.Value))
                  .ToList();

    private Track? BestTrack()
    {
        Track? best = null;
        double bestA = 0;
        foreach (Track t in _tracks.Values)
            if (t.Current is Rect r && r.Width * r.Height > bestA)
            {
                bestA = r.Width * r.Height;
                best = t;
            }
        return best;
    }

    public Rect? LastContact => BestTrack()?.Current;

    public double LastPxW => BestTrack()?.LastPxW ?? 0;
    public double LastPxH => BestTrack()?.LastPxH ?? 0;
    public double PeakPxW => BestTrack()?.PeakPxW ?? 0;
    public double PeakPxH => BestTrack()?.PeakPxH ?? 0;

    /// <summary>全部分指的峰值面积之和（px²）（未标定时的 K 退路；单指 = 单指峰值面积）。</summary>
    public double TotalPeakAreaPx2
    {
        get
        {
            double s = 0;
            foreach (Track t in _tracks.Values)
                s += t.PeakPxW * t.PeakPxH;
            return s;
        }
    }

    private readonly Dictionary<ContactSource, (long Time, Rect Rect, bool Eligible)> _state = new();
    private readonly Dictionary<ContactSource, string> _detail = new();
    private readonly Dictionary<ContactSource, long> _validSince = new();
    private ContactSource _active = ContactSource.None;
    private ContactSource _locked = ContactSource.None;
    private string _hidDevice = "";   // 自动模式下锁定的 HID 设备键（空 = 还没锁）
    private long _lastContactTicks;
    private bool _driverSizeWarned;

    /// <summary>任何影响界面显示的状态变化后触发。</summary>
    public event Action? Changed;

    private void Raise() => Changed?.Invoke();

    // ================= 来源模式 =================

    public void SetMode(SourceMode mode)
    {
        Mode = mode;
        Log.Info($"接触来源模式 = {mode}");
        _locked = ContactSource.None;
        _active = ContactSource.None;
        _hidDevice = "";
        _validSince.Clear();
        _tracks.Clear();
        ApplyDefaultCalibrationAreas();
        Raise();
    }

    /// <summary>宽/高换算方式（只影响形状）。切换后重置滤波并重画。</summary>
    public void SetSizeScale(HidSizeScale scale)
    {
        SizeScale = scale;
        Log.Info($"宽高换算 = {scale}");
        _tracks.Clear();
        Raise();
    }

    /// <summary>指定 HID 触摸屏（空 = 自动：锁第一台出数的设备）。切换后重置滤波与设备锁定。</summary>
    public void SetRawHidDevice(string deviceKey)
    {
        RawHidDeviceKey = deviceKey ?? "";
        _hidDevice = "";   // 重新挑设备
        Log.Info($"HID 触摸屏 = {(RawHidDeviceKey.Length == 0 ? "自动（第一台出数的）" : RawHidDeviceKey)}");
        _tracks.Clear();
        Raise();
    }

    /// <summary>HID 设备闸门：手动指定则只认那一台；自动则锁第一台出数的，其余忽略。
    /// 宿主与预览页共用同一把闸门，保证「标定采样」和「预览」用同一台触摸屏。</summary>
    public bool AcceptHidDevice(string deviceKey)
    {
        if (RawHidDeviceKey.Length > 0)
            return string.Equals(deviceKey, RawHidDeviceKey, StringComparison.OrdinalIgnoreCase);

        if (deviceKey.Length == 0)
            return true;   // 未带设备信息（旧通路）不拦

        if (_hidDevice.Length == 0)
        {
            _hidDevice = deviceKey;
            Log.Info($"HID 自动锁定触摸屏 = {deviceKey}");
        }
        return string.Equals(deviceKey, _hidDevice, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>当前生效的 HID 设备键（手动指定的那台，或自动锁定的那台；空 = 未定）。</summary>
    public string EffectiveHidDevice => RawHidDeviceKey.Length > 0 ? RawHidDeviceKey : _hidDevice;

    /// <summary>设备键的短名（取路径末段，够区分是哪台即可）。</summary>
    public static string ShortDevice(string key)
    {
        if (string.IsNullOrEmpty(key))
            return "—";
        string[] parts = key.Split('#');
        return parts.Length >= 3 ? $"{parts[1]}#{parts[2]}" : (key.Length <= 40 ? key : "…" + key[^40..]);
    }

    // ================= 统一入口：两路来源仲裁 =================

    /// <summary>提交一根接触的矩形（**物理像素**）。contactId 标识是哪根手指，
    /// 多根手指各调各的、各画各的框。applyThreshold=false 时不套尺寸阈值（原始 HID 的真值）。
    /// deviceKey = 该样本来自哪台 HID 触摸屏（见 <see cref="RawHidDeviceKey"/>）。
    /// 「多点判手掌」由引擎按「时间窗 + 大小范围」自行判定，不由此处传入。</summary>
    public void Submit(ContactSource src, int contactId, Rect rectPx, bool applyThreshold, string detail,
        string deviceKey = "")
    {
        long now = Environment.TickCount64;

        // 退化接触框（0×0）不携带任何尺寸信息：设备即使没抬手也会周期夹带这种"空槽位"帧。
        // 若把它记成"该来源不可用"，高优先来源会被短暂降级，与低优先来源反复横跳，而每次切换都会
        // 清空中值滤波窗 → 擦除区尺寸抖动。故直接忽略，保留上次有效值直到自然过期。
        if (rectPx.Width <= 0 || rectPx.Height <= 0)
            return;

        // 多块触摸屏：手动指定就只认那一台；自动模式就锁在第一台出数的设备上（再来的算另一台，忽略）
        if (src == ContactSource.RawHid && !AcceptHidDevice(deviceKey))
            return;

        bool eligible = true;
        if (applyThreshold)
            eligible = rectPx.Width >= MinContactPx && rectPx.Height >= MinContactPx;

        _state[src] = (now, rectPx, eligible);
        _detail[src] = detail;

        if (eligible)
        {
            if (!_validSince.ContainsKey(src))
                _validSince[src] = now;

            // 距上次有效接触超过新鲜窗口 → 视为一次新的按压，重置全部分指的峰值、滤波窗与「锁定大小」
            if (now - _lastContactTicks > SourceFreshMs)
                _tracks.Clear();
            _lastContactTicks = now;
        }
        else
        {
            _validSince.Remove(src);
        }

        // 分指过期：先抬的那根清掉（它的样本停更了），其余的框保持
        if (_tracks.Count > 0)
        {
            List<int> gone = _tracks.Where(kv => now - kv.Value.LastTicks > SourceFreshMs)
                .Select(kv => kv.Key).ToList();
            foreach (int k in gone)
                _tracks.Remove(k);
        }

        ContactSource eff = ResolveSource(now);
        if (eff == ContactSource.None)
        {
            Raise();
            return;
        }

        // 只有"生效来源"的样本才写尺寸轨道：同一次按下 HID 与 WPF 两路都会出帧，
        // 若都写，尺寸/位置会在两路之间来回跳。非生效来源只更新状态后返回。
        if (src != eff)
        {
            Raise();
            return;
        }

        if (eff != _active)
        {
            _active = eff;
            ApplyCalibrationAreas(eff);
            _tracks.Clear(); // 换来源就重置滤波，避免不同量纲互相污染
        }

        UpdateFromContact(contactId, rectPx, applyThreshold);
        RecomputeMultiPalm();
        Raise();
    }

    private bool IsUsable(ContactSource s, long now)
        => _state.TryGetValue(s, out var st) && st.Eligible && now - st.Time <= SourceFreshMs;

    /// <summary>手动指定则只认那一路；自适应则稳定识别后**永久锁定**（锁定后另一个来源直接忽略，不再切换）。</summary>
    private ContactSource ResolveSource(long now)
    {
        if (Mode != SourceMode.Auto)
        {
            ContactSource want = Mode switch
            {
                SourceMode.RawHid => ContactSource.RawHid,
                SourceMode.SoftwareWpf => ContactSource.Wpf,
                _ => ContactSource.None,
            };
            return want != ContactSource.None && IsUsable(want, now) ? want : ContactSource.None;
        }

        // 已锁定：一直用它，绝不再切换（另一个来源直接忽略；抬手/静默也不解锁，
        // 想换来源只能手动改模式或点「清除预览」）
        if (_locked != ContactSource.None)
            return _locked;

        // 未锁定：按优先级找"连续有效 ≥ 观察期"的来源并锁定
        foreach (ContactSource s in PriorityOrder)
            if (IsUsable(s, now) && _validSince.TryGetValue(s, out long since) && now - since >= SourceLockObserveMs)
            {
                _locked = s;
                return s;
            }

        // 观察期内先用当前最高优先的可用来源垫着显示
        foreach (ContactSource s in PriorityOrder)
            if (IsUsable(s, now))
                return s;

        return ContactSource.None;
    }

    /// <summary>定时刷新：所有来源过期后把生效来源归零；分指过期后该指的框消失，其余的保持。</summary>
    public void Tick()
    {
        long now = Environment.TickCount64;
        bool anyFresh = false;
        foreach (ContactSource s in PriorityOrder)
            if (IsUsable(s, now)) { anyFresh = true; break; }

        if (!anyFresh && _active != ContactSource.None)
            _active = ContactSource.None;

        if (_tracks.Count > 0)
        {
            List<int> gone = _tracks.Where(kv => now - kv.Value.LastTicks > SourceFreshMs)
                .Select(kv => kv.Key).ToList();
            foreach (int k in gone)
                _tracks.Remove(k);
        }

        Raise();
    }

    // ================= 滤波 + 计算（按指独立）=================

    private void UpdateFromContact(int id, Rect b, bool applyThreshold)
    {
        bool tooSmall = b.Width <= 0 || b.Height <= 0;
        if (!tooSmall && applyThreshold)
            tooSmall = b.Width < MinContactPx || b.Height < MinContactPx;

        if (tooSmall)
        {
            SizeHint = "驱动未上报接触尺寸（只给位置或占位值）。";
            if (!_driverSizeWarned)
            {
                _driverSizeWarned = true;
                SizeHint += " 面积擦需要能上报接触尺寸的数字化器（真触摸屏/笔）。";
            }
            return;
        }

        if (!_tracks.TryGetValue(id, out Track? track))
        {
            track = new Track { DownTicks = Environment.TickCount64 };
            _tracks[id] = track;
        }

        // 同一帧可能被元素事件和全局帧事件重复喂入：相同值只算一次，避免滤波窗被占满
        if (track.History.Count > 0)
        {
            Rect last = track.History[^1];
            if (Math.Abs(last.X - b.X) < 0.01 && Math.Abs(last.Y - b.Y) < 0.01 &&
                Math.Abs(last.Width - b.Width) < 0.01 && Math.Abs(last.Height - b.Height) < 0.01)
                return;
        }

        track.History.Add(b);
        if (track.History.Count > ContactHistoryMax)
            track.History.RemoveAt(0);

        // 中值滤波只作用于**尺寸**（Width/Height）；位置用最新一帧的原始中心，
        // 由 Track.Current 把两者组合起来 —— 位置因此没有滤波滞后。
        track.Median = MedianRect(track.History);
        track.RawCx = b.X + b.Width / 2;
        track.RawCy = b.Y + b.Height / 2;
        track.LastTicks = Environment.TickCount64;
        Rect cur = track.Median.Value;   // 仅供尺寸/面积类计算使用

        // 锁定手掌大小（按指独立）：①本指擦除面积只增不减 ②本指一旦判为手掌擦就保持到抬手
        if (LockPalmSizeActive)
        {
            double raw = EraserAreaRawPx2(cur);
            if (raw > track.LockedAreaPx2)
                track.LockedAreaPx2 = raw;

            if (AreaThresholdEnabled && AreaThresholdPx2 > 0
                && cur.Width * cur.Height >= AreaThresholdPx2)
                track.PalmLatched = true;
        }

        track.LastPxW = cur.Width;
        track.LastPxH = cur.Height;

        // 峰值取"面积最大"那一帧（手掌接触面积取峰值，而非松手瞬间缩小的值）
        if (track.LastPxW * track.LastPxH > track.PeakPxW * track.PeakPxH)
        {
            track.PeakPxW = track.LastPxW;
            track.PeakPxH = track.LastPxH;
        }

        SizeHint = "";
    }

    /// <summary>多点判手掌（时间窗 + 大小范围）。关键在「定夺一次」：把「按下时刻相差 ≤
    /// PalmGroupWindowMs」的接触归成一组，等整组都按满一个窗口后，用这组**所有点**的宽高跨度
    /// 一次性判定是手掌还是书写，并**锁死到抬手**——避免落笔瞬间被误判成手掌（把墨撤销）之后
    /// 又翻来翻去，导致手指书写只剩一个点。</summary>
    private void RecomputeMultiPalm()
    {
        long now = Environment.TickCount64;
        var live = new List<Track>();
        foreach (Track t in _tracks.Values)
            if (t.Current is not null && now - t.LastTicks <= SourceFreshMs)
                live.Add(t);

        if (!MultiTouchAsPalm)
        {
            foreach (Track t in live)
            {
                t.MultiPalm = false;
                t.MultiDecided = false;
            }
            return;
        }

        int min = Math.Max(2, MultiTouchPalmMin);
        int win = Math.Max(0, PalmGroupWindowMs);

        foreach (Track a in live)
        {
            if (a.MultiDecided)
                continue;                       // 本组已定夺 → 保持

            var group = new List<Track>();
            foreach (Track t in live)
                if (Math.Abs(t.DownTicks - a.DownTicks) <= win)
                    group.Add(t);

            if (group.Count < min)
                continue;                       // 不够 N 根 → 暂不定夺（按书写）

            // 锚点按下满一个窗口再定夺（躲开落笔瞬间的抖动）。用**锚点自身**的年龄判定，
            // 不会被"不断新来的接触"无限推迟——触摸屏会频繁增删接触，用组内最晚时刻会永远定不了。
            if (now - a.DownTicks < win)
                continue;

            bool palm = GroupWithinPalm(group);
            GroupSpan(group, out double spanW, out double spanH);
            Log.Info($"[多点判手掌] 组 {group.Count} 根，跨度 {spanW:0.0}×{spanH:0.0}px ／ 手掌 {PalmWidthPx:0.0}×{PalmHeightPx:0.0}px ×{PalmGroupTol:0.00} → {(palm ? "手掌擦" : "书写")}");
            foreach (Track t in group)
            {
                t.MultiDecided = true;
                t.MultiPalm = palm;
            }
        }
    }

    /// <summary>本指是否被「多点判手掌」判为手掌擦。</summary>
    public bool IsPalmMulti(int id) => _tracks.TryGetValue(id, out Track? t) && t.MultiPalm;

    /// <summary>本指所属多点组是否已定夺。</summary>
    public bool IsPalmDecided(int id) => _tracks.TryGetValue(id, out Track? t) && t.MultiDecided;

    /// <summary>这组接触是否落在手掌标定宽高范围内：把组内**所有点**叠在一个坐标系里，
    /// 宽 = X 最远两点的差、高 = Y 最远两点的差，与手掌标定宽高 × 容差比较。没标定手掌尺寸则不约束。</summary>
    private bool GroupWithinPalm(List<Track> group)
    {
        GroupSpan(group, out double spanW, out double spanH);
        if (PalmWidthPx <= 0 || PalmHeightPx <= 0)
            return true;
        double tol = PalmGroupTol > 0 ? PalmGroupTol : 1.0;
        return spanW <= PalmWidthPx * tol && spanH <= PalmHeightPx * tol;
    }

    /// <summary>组内所有点（各接触的历史采样中心）叠起来的外接宽 / 高（px）。</summary>
    private static void GroupSpan(List<Track> group, out double spanW, out double spanH)
    {
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (Track t in group)
            foreach (Rect p in t.History)
            {
                double cx = p.X + p.Width / 2;
                double cy = p.Y + p.Height / 2;
                if (cx < minX) minX = cx;
                if (cx > maxX) maxX = cx;
                if (cy < minY) minY = cy;
                if (cy > maxY) maxY = cy;
            }
        spanW = maxX >= minX ? maxX - minX : 0;
        spanH = maxY >= minY ? maxY - minY : 0;
    }

    private static Rect MedianRect(List<Rect> items) => new(
        Median(items.Select(r => r.X)),
        Median(items.Select(r => r.Y)),
        Median(items.Select(r => r.Width)),
        Median(items.Select(r => r.Height)));

    private static double Median(IEnumerable<double> values)
    {
        double[] a = values.OrderBy(v => v).ToArray();
        int n = a.Length;
        if (n == 0) return 0;
        return n % 2 == 1 ? a[n / 2] : (a[n / 2 - 1] + a[n / 2]) / 2.0;
    }

    // ================= K 定值 =================

    /// <summary>K = 手掌像素面积 ÷ 标定手掌按压的触摸尺寸乘积（面积比）。
    /// 未标定才退回"本次按压峰值"（多指 = 全部分指峰值面积之和）。数据不足返回 0。</summary>
    public double ComputeK()
    {
        double palm = PalmAreaPx2;
        if (!(palm > 0))
            return 0;
        double b = PalmContactAreaPx2 > 0 ? PalmContactAreaPx2 : TotalPeakAreaPx2;
        if (!(b > 0))
            return 0;
        double k = palm / b;
        return double.IsFinite(k) && k > 0 ? k : 0;
    }

    /// <summary>当前实际生效的 K：标定 K（数据不足按 1 计）× K 倍率。</summary>
    public double EffectiveK()
    {
        double k = ComputeK();
        if (!(k > 0))
            k = 1.0;
        return k * Math.Clamp(KTrim, 0.5, 2.0);
    }

    /// <summary>生效 K 开到边长上的倍数（√K）：触摸报的 w/h 各乘它 = 擦除区 w/h。</summary>
    public double LinearFactor() => Math.Sqrt(EffectiveK());

    /// <summary>擦除区面积（px²）。随尺寸 = max(接触面积 × 生效 K, 手掌面积 × K 倍率) × 压感倍数²
    /// ——达到阈值判为手掌擦后「不能比手掌小」。
    /// <para>「不缩小」的下限 = 手掌面积 × K 倍率 = **(标定时手掌按压尺寸乘积 b1×b2) × 生效 K**，
    /// 也就是"当时校准按手掌时算出来的那个值"，与当前接触多大无关；
    /// 所以接触刚过阈值（甚至阈值压到手指按压面积以下）时也不会显示成当前接触那一小块。</para>
    /// 否则固定手掌面积 × 倍率 × 压感倍数²。</summary>
    private double EraserAreaRawPx2(Rect c)
    {
        return PalmEraserSizePolicy.ResolveArea(
            c.Width, c.Height,
            PalmWidthPx, PalmHeightPx,
            PalmContactAreaPx2,
            FollowSize,
            (int)SizeLimit,
            PalmGain,
            KTrim);
    }

    /// <summary>某根接触的擦除区面积（px²）：开启「锁定手掌大小」时返回本指本次按压内见过的最大值（只增不减）。</summary>
    public double EraserAreaPx2(int id, Rect c)
        => LockPalmSizeActive && _tracks.TryGetValue(id, out Track? t) && t.LockedAreaPx2 > 0
            ? t.LockedAreaPx2
            : EraserAreaRawPx2(c);

    /// <summary>该接触当前的长宽比 W/H：
    /// 自定义优先；否则「手掌描摹」（用掌心宽高比）；否则**跟随触摸尺寸**（与「随尺寸」开关无关——那个只管面积）；
    /// 量不到接触尺寸时才退回手掌比例。</summary>
    private double AspectFor(Rect? c)
    {
        double aspect;
        if (Aspect == AspectSource.Custom && CustomAspect > 0)
            aspect = CustomAspect;
        else if (Aspect == AspectSource.Trace && PalmAspect > 0)
            aspect = PalmAspect;
        else if (c is Rect cc && cc.Height > 0)
            aspect = cc.Width / cc.Height;
        else if (PalmAspect > 0)
            aspect = PalmAspect;
        else
            aspect = 1;
        return aspect > 0 && double.IsFinite(aspect) ? aspect : 1;
    }

    /// <summary>某根接触的擦除区尺寸（DIU）：矩形 = W×H 面积即目标面积；椭圆 = π/4×W×H = 目标面积。
    /// 与 <see cref="SizePx"/> 共用同一套抖动死区（同一帧内两者结果一致）。</summary>
    public (double w, double h) SizeDiu(int id, Rect c)
    {
        if (PxPerDiuX <= 0 || PxPerDiuY <= 0)
            return (0, 0);

        (double wPx, double hPx) = SizePx(id, c);
        if (!(wPx > 0) || !(hPx > 0))
            return (0, 0);

        double w = wPx / PxPerDiuX;
        double h = hPx / PxPerDiuY;
        return double.IsFinite(w) && double.IsFinite(h) && w > 0 && h > 0 ? (w, h) : (0, 0);
    }

    /// <summary>多点判手掌：在组**重心**处画的那「一个」与标定手掌同大的擦除区尺寸（DIU）。
    /// = 标定手掌面积 × K 倍率 × 压感倍数²，再按当前形状 / 长宽比换算。手掌未标定时返回 (0,0)。</summary>
    public (double w, double h) PalmSizeDiu()
    {
        if (PxPerDiuX <= 0 || PxPerDiuY <= 0)
            return (0, 0);

        double trim = Math.Clamp(KTrim, 0.5, 2.0);
        double g = PalmGain;
        double areaPx2 = PalmAreaPx2 * trim * g * g;
        if (!(areaPx2 > 0))
            return (0, 0);

        double aspect = AspectFor(null);
        (double wPx, double hPx) = PalmEraserSizePolicy.ResolveDimensions(
            areaPx2, aspect, Shape == EraserShape.Circle);
        if (!(wPx > 0) || !(hPx > 0))
            return (0, 0);

        double w = wPx / PxPerDiuX;
        double h = hPx / PxPerDiuY;
        return double.IsFinite(w) && double.IsFinite(h) && w > 0 && h > 0 ? (w, h) : (0, 0);
    }

    /// <summary>擦除区尺寸（物理像素）。开启「平滑抖动」时加尺寸死区：
    /// 新尺寸和上一次画出来的差不到 <see cref="SizeHysteresisTol"/> 就保持不变，避免一直闪。</summary>
    public (double w, double h) SizePx(int id, Rect c)
    {
        double areaPx2 = EraserAreaPx2(id, c);
        if (!(areaPx2 > 0))
            return (0, 0);

        double aspect = AspectFor(c);
        (double wPx, double hPx) = PalmEraserSizePolicy.ResolveDimensions(
            areaPx2, aspect, Shape == EraserShape.Circle);
        if (!(wPx > 0) || !(hPx > 0))
            return (0, 0);

        if (SmoothJitter && _tracks.TryGetValue(id, out Track? t))
        {
            if (t.ShownW > 0 && t.ShownH > 0
                && Math.Abs(wPx - t.ShownW) <= t.ShownW * SizeHysteresisTol
                && Math.Abs(hPx - t.ShownH) <= t.ShownH * SizeHysteresisTol)
            {
                wPx = t.ShownW;          // 抖动太小 → 沿用上次画出来的尺寸
                hPx = t.ShownH;
            }
            else
            {
                t.ShownW = wPx;
                t.ShownH = hPx;
            }
        }
        return (wPx, hPx);
    }

    /// <summary>擦除区尺寸死区：相对变化小于它就不改（抑制闪动）。</summary>
    public const double SizeHysteresisTol = 0.015;

    /// <summary>界面改了形状/倍率/压感等设置后，通知重画。</summary>
    public void NotifyChanged() => Raise();

    public void Clear()
    {
        _tracks.Clear();
        _lastContactTicks = 0;
        CurrentPressure = null;
        _smoothPressure = null;
        _lastPressureTicks = 0;
        _driverSizeWarned = false;
        _state.Clear();
        _detail.Clear();
        _active = ContactSource.None;
        _locked = ContactSource.None;
        _hidDevice = "";
        _validSince.Clear();
        _calibrationSource = ContactSource.None;
        ApplyDefaultCalibrationAreas();
        SizeHint = "已清除。用真触摸屏按一下手掌即可实时显示擦除区。";
        Raise();
    }

    // ================= 书写点 =================

    /// <summary>书写点直径（px）= 基准 14px × 压感倍数（1×~max×）；
    /// 开启「书写随尺寸」再乘 √(接触面积 ÷ 手掌按压面积)。</summary>
    public double WritingDotDiameterOfPx(Rect? contact)
    {
        double d = WritingDotBasePx * WritingGain;
        if (!WritingFollowSize || contact is not Rect c)
            return d;
        double a = c.Width * c.Height;
        if (!(a > 0) || !(PalmContactAreaPx2 > 0))
            return d;
        double k = Math.Sqrt(a / PalmContactAreaPx2);
        return double.IsFinite(k) && k > 0 ? d * k : d;
    }

    /// <summary>是否还有"新鲜"的接触（抬手/静默过期后为 false）。</summary>
    public bool HasLiveContact => _active != ContactSource.None && _tracks.Count > 0;

    /// <summary>按指判定「书写 / 手掌擦」。手掌判定有两类（可同时启用）：①靠多点（本指落在多点组里）
    /// ②靠面积（接触面积 ≥ 阈值）。两类都没命中才算书写；两类都关 → 没有手掌判定（全按书写）。</summary>
    public bool IsWriting(int id)
    {
        if (!_tracks.TryGetValue(id, out Track? t) || t.Current is not Rect c)
            return false;

        // ① 靠多点
        if (MultiTouchAsPalm && t.MultiPalm)
            return false;

        // ② 靠面积
        if (AreaThresholdEnabled && AreaThresholdPx2 > 0 && c.Width * c.Height >= AreaThresholdPx2)
            return false;

        // 锁定模式：本指已判手掌擦则保持到抬手
        if (LockPalmSizeActive && t.PalmLatched)
            return false;

        return true;
    }

    // ================= 文字（界面直接显示） =================

    /// <summary>来源状态文字（只用稳定信息，避免刷屏闪动）。</summary>
    public string SourceInfo()
    {
        long now = Environment.TickCount64;
        var sb = new StringBuilder();
        string mode = Mode != SourceMode.Auto
            ? $"手动 · {SourceNames.OfMode(Mode)}"
            : _locked != ContactSource.None ? $"自适应 · 锁定 {SourceNames.Of(_locked)}" : "自适应 · 识别中";
        sb.Append(mode).Append("｜生效 ").Append(SourceNames.Of(_active));
        if (EffectiveHidDevice.Length > 0)
            sb.Append("｜屏 ").Append(ShortDevice(EffectiveHidDevice))
              .Append(RawHidDeviceKey.Length > 0 ? "(指定)" : "(自动)");

        foreach (ContactSource s in PriorityOrder)
        {
            if (_locked != ContactSource.None && s != _locked)
                continue;

            bool fresh = _state.TryGetValue(s, out var st) && now - st.Time <= SourceFreshMs;
            sb.Append('\n').Append(s == _active ? "▶ " : "  ").Append(SourceNames.Of(s))
              .Append(fresh ? " 有数据" : " 无数据");
        }
        return sb.ToString();
    }

    /// <summary>大小换算框文字：手掌面积 / 按压面积 / 换算倍率。</summary>
    public string KInfo()
    {
        double k = ComputeK();
        double palm = PalmAreaPx2;
        double b = PalmContactAreaPx2 > 0 ? PalmContactAreaPx2 : TotalPeakAreaPx2;

        var sb = new StringBuilder();
        sb.Append($"手掌 a1×a2 = {(palm > 0 ? Precision.Fmt(palm, 0) + " px²" : "—")}");
        sb.Append($"\n按压 b1×b2 = {(b > 0 ? Precision.Fmt(b, 0) + " px²" : "待第 5 步")}");
        if (k > 0)
        {
            double eff = k * Math.Clamp(KTrim, 0.5, 2.0);
            sb.Append($"\n换算倍率 = {Precision.Fmt(k)}"
                    + $"（每边 ×{Precision.Fmt(Math.Sqrt(k))}）｜大小倍率 ×{Precision.Fmt(KTrim, 2)}"
                    + $" → 生效 {Precision.Fmt(eff)}");
        }
        else
        {
            sb.Append("\n换算倍率 = —（未标定，按 1 计）");
        }
        return sb.ToString();
    }

    /// <summary>擦/写切换阈值框文字。</summary>
    public string AreaThresholdInfo()
    {
        if (!HasThresholdRange)
            return "自动 =（手掌 + 手指）÷ 2（待第 5、6 步）";
        double hi = Math.Max(PalmContactAreaPx2, FingerContactAreaPx2);
        return $"自动中值 = {Precision.Fmt(AutoThresholdAreaPx2, 0)} px²｜范围 0 ~ {Precision.Fmt(hi, 0)}\n"
             + $"当前 = {Precision.Fmt(AreaThresholdPx2, 0)} px²";
    }

    /// <summary>压感归一框文字：两侧的开关 / 阈值 / max / 现行倍数。</summary>
    public string PressureInfo()
    {
        var sb = new StringBuilder();
        sb.Append($"手掌擦 {(PalmPressureEnabled ? "启用" : "关闭")} p={Precision.Fmt(PalmPressure01, 3)} → ×{Precision.Fmt(PalmGain, 3)}"
                + $"（1× 压感 {Precision.Fmt(PalmPressureThreshold, 2)}，"
                + $"范围 {Precision.Fmt(1 / Math.Max(1, PalmNormMax), 2)}×~{Precision.Fmt(PalmNormMax, 2)}×）");
        return sb.ToString();
    }

    /// <summary>手掌擦 / 书写 判定说明（多指 = 每指各判各的）。</summary>
    public string JudgeInfo()
    {
        IReadOnlyList<(int Id, Rect Rect)> list = LastContacts;
        if (list.Count == 0)
            return "判定：—";
        if (!AreaThresholdEnabled)
            return "判定：手掌擦（阈值已关）";
        if (AreaThresholdPx2 <= 0)
            return "判定：手掌擦（阈值未标定）";

        var parts = new List<string>(list.Count);
        foreach ((int id, Rect c) in list)
        {
            double area = c.Width * c.Height;
            string tag = list.Count > 1 ? $"#{id} " : "";
            parts.Add($"{tag}{Precision.FmtFixed(area, 0)} px²"
                    + $" → {(IsWriting(id) ? "未判手掌" : "手掌擦")}");
        }

        return $"判定：阈值 {Precision.FmtFixed(AreaThresholdPx2, 0)} px² → "
             + string.Join(" ｜ ", parts);
    }

    public string EraserInfo()
    {
        IReadOnlyList<(int Id, Rect Rect)> list = LastContacts;
        if (list.Count == 0 || PxPerDiuX <= 0)
            return "无接触数据（需真触摸屏）。";

        double contactSum = 0, eraseSum = 0;
        var per = new List<string>(list.Count);
        foreach ((int id, Rect c) in list)
        {
            (double w, double h) = SizePx(id, c);
            contactSum += c.Width * c.Height;
            eraseSum += EraserAreaPx2(id, c);
            string tag = list.Count > 1 ? $"#{id} " : "";
            per.Add($"{tag}{Precision.FmtFixed(c.Width, 0)}×{Precision.FmtFixed(c.Height, 0)} → 擦 {Precision.FmtFixed(w, 0)}×{Precision.FmtFixed(h, 0)} px");
        }

        double k = ComputeK();
        double effK = k > 0 ? k * Math.Clamp(KTrim, 0.5, 2.0) : 1.0;
        string aspectText = Aspect switch
        {
            AspectSource.Custom => $" 比例{Precision.Fmt(CustomAspect, 2)}:1",
            AspectSource.Trace => " 比例手掌",
            _ => " 比例触摸",
        };
        string mode = (FollowSize ? "随尺寸" : "固定手掌")
            + (LockPalmSizeActive ? " 只增不减" : "")
            + aspectText
            + (SmoothJitter ? " 平滑" : "");
        string shape = Shape == EraserShape.Circle ? "椭圆" : "矩形";
        string limitText = SizeLimit switch
        {
            PalmLimit.Floor => "（下限）",
            PalmLimit.Cap => "（上限）",
            _ => "（不限）"
        };
        string body = FollowSize
            ? $"接触 Σ {Precision.Fmt(contactSum, 0)} → 擦除 Σ {Precision.Fmt(eraseSum, 0)} px²{limitText}"
            : $"固定手掌 → 擦除 Σ {Precision.Fmt(eraseSum, 0)} px²";
        return $"{mode}｜{shape}｜大小倍率×{Precision.Fmt(KTrim, 2)}={Precision.Fmt(effK)}"
             + $"（每边 ×{Precision.Fmt(Math.Sqrt(effK))}）"
             + $"\n{body}\n" + string.Join(" ｜ ", per);
    }
}
