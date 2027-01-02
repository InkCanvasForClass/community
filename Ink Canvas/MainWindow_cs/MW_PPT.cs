using Ink_Canvas.Helpers;
using Ink_Canvas.WorkflowAutomation;
using Ink_Canvas.UInk;
using InkCanvasPPTAgent.Contracts;
using Microsoft.Office.Core;
using Microsoft.Office.Interop.PowerPoint;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Win32;
using Application = System.Windows.Application;
using File = System.IO.File;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        #region Win32 API Declarations
        //[DllImport("user32.dll")]
        //private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        //[DllImport("user32.dll")]
        //private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        //[DllImport("user32.dll")]
        //private static extern uint GetDpiForWindow(IntPtr hWnd);

        //[StructLayout(LayoutKind.Sequential)]
        //private struct RECT
        //{
        //    public int Left, Top, Right, Bottom;
        //}

        //[DllImport("user32.dll")]
        //private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        //[DllImport("user32.dll")]
        //private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        //[DllImport("user32.dll")]
        //private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        //[DllImport("user32.dll")]
        //[return: MarshalAs(UnmanagedType.Bool)]
        //private static extern bool IsWindowVisible(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern bool IsIconic(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern bool IsZoomed(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern IntPtr GetForegroundWindow();

        //[DllImport("user32.dll")]
        //private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        //[DllImport("user32.dll")]
        //private static extern bool IsWindow(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern bool GetWindowRect(IntPtr hWnd, out ForegroundWindowInfo.RECT lpRect);

        //[DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        //private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        //private const int GWL_STYLE = -16;
        //private const int WS_VISIBLE = 0x10000000;
        //private const int WS_MINIMIZE = 0x20000000;
        //private const uint GW_HWNDNEXT = 2;
        //private const uint GW_HWNDPREV = 3;

        //private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        #endregion

        #region PPT Application Variables
        /// <summary>
        /// PowerPoint应用程序实例，用于与PowerPoint进行交互。
        /// </summary>
        public static Microsoft.Office.Interop.PowerPoint.Application pptApplication;

        /// <summary>
        /// 当前活动的PowerPoint演示文稿。
        /// </summary>
        public static Presentation presentation;

        /// <summary>
        /// 当前演示文稿的幻灯片集合。
        /// </summary>
        public static Slides slides;

        /// <summary>
        /// 当前活动的幻灯片。
        /// </summary>
        public static Slide slide;

        /// <summary>
        /// 当前演示文稿的幻灯片总数。
        /// </summary>
        public static int slidescount;
        #endregion

        #region PPT State Management
        // 进入 PPT 放映前的浮动栏形态：退出放映时按"跟随进入前形态"恢复用
        private bool _floatingBarFoldedBeforePPT;
        private bool _hasFloatingBarStateBeforePPT;

        // 长按翻页相关字段
        /// <summary>
        /// 用于处理长按翻页功能的定时器。
        /// </summary>
        private DispatcherTimer _longPressTimer;

        /// <summary>
        /// 长按翻页方向标志，true表示下一页，false表示上一页。
        /// </summary>
        private bool _isLongPressNext = true; // true为下一页，false为上一页

        /// <summary>
        /// 长按延迟时间（毫秒），即用户需要按住按钮多长时间才开始连续翻页。
        /// </summary>
        private const int LongPressDelay = 500; // 长按延迟时间（毫秒）

        /// <summary>
        /// 长按翻页间隔（毫秒），即连续翻页的时间间隔。
        /// </summary>
        private const int LongPressInterval = 50; // 长按翻页间隔（毫秒）

        // PowerPoint应用程序守护相关字段
        /// <summary>
        /// 用于监控PowerPoint应用程序状态的定时器。
        /// </summary>
        private DispatcherTimer _powerPointProcessMonitorTimer;

        /// <summary>
        /// 应用程序监控间隔（毫秒），即每隔多长时间检查一次PowerPoint应用程序状态。
        /// </summary>
        private const int ProcessMonitorInterval = 1000; // 应用程序监控间隔（毫秒）

        // 上次播放位置相关字段
        /// <summary>
        /// 上次播放的幻灯片页码。
        /// </summary>
        private int _lastPlaybackPage = 0;

        /// <summary>
        /// 是否应该导航到上次播放页码的标志。
        /// </summary>
        private bool _shouldNavigateToLastPage = false;

        // 当前播放页码跟踪
        /// <summary>
        /// 当前幻灯片放映的位置（页码）。
        /// </summary>
        private int _currentSlideShowPosition = 0;
        private string _presentationNameSnapshot;
        private string _presentationFullNameSnapshot;
        private int _presentationSlideCountSnapshot;

        /// <summary>
        /// 当前幻灯片放映位置的公开访问器（0-based）。
        /// 用于小白板等组件获取当前PPT页码。
        /// </summary>
        internal int CurrentPPTSlideIndex => _currentSlideShowPosition > 0 ? _currentSlideShowPosition - 1 : 0;

        private readonly PptSlideStorage _memoryStreams = new();
        private volatile PptSlideMap _showSlides = new(null);
        private PptPageKey _canvasSlide;
        private int _showGeneration;
        private PPTState _lastFlipWithSlideIds;
        private Task<StrokeCollection> _pendingSlideDecode;

        private PptSlideMap ReadShowSlides(SlideShowWindow window = null, PPTState state = null, Presentation presentation = null)
        {
            FinishSlideDecode();
            // Agent 已携带的页表只保留引用，到需要解析页序时才建立索引。
            PptSlideMap fallbackMap = null;
            if (_lastFlipWithSlideIds != null)
            {
                fallbackMap = PptSlideMap.FromAgent(_lastFlipWithSlideIds);
                _lastFlipWithSlideIds = null;
                if (fallbackMap.Complete) return RememberShowMap(fallbackMap);
            }
            if (state == null && _pptManager is PPTAgentLinkManager agent) state = agent.CurrentState;
            if (state != null)
            {
                fallbackMap = PptSlideMap.FromAgent(state);
                if (fallbackMap.Complete) return RememberShowMap(fallbackMap);
            }
            SlideShowWindow ownedWindow = null;
            Presentation ownedPresentation = null;
            Slides slides = null;
            try
            {
                if (presentation == null)
                {
                    if (window == null)
                    {
                        ownedWindow = GetSingleShowWindow();
                        window = ownedWindow;
                    }
                    ownedPresentation = window?.Presentation;
                    presentation = ownedPresentation;
                }
                slides = presentation?.Slides;
                if (slides != null)
                {
                    var ids = new int[slides.Count];
                    for (int i = 0; i < ids.Length; i++)
                    {
                        Slide slide = null;
                        try
                        {
                            slide = slides[i + 1];
                            ids[i] = slide.SlideID;
                        }
                        catch (COMException) { } // 单页取不到 ID 时仅该页按位置写出。
                        finally { PPTROTConnectionHelper.SafeReleaseComObject(slide); }
                    }
                    var comMap = new PptSlideMap(ids);
                    if (comMap.Complete || fallbackMap == null) return RememberShowMap(comMap);
                }
            }
            catch (COMException) { }
            finally
            {
                PPTROTConnectionHelper.SafeReleaseComObject(slides);
                PPTROTConnectionHelper.SafeReleaseComObject(ownedPresentation);
                PPTROTConnectionHelper.SafeReleaseComObject(ownedWindow);
            }
            return RememberShowMap(fallbackMap ?? new PptSlideMap(null));
        }

        // 最近一次完整表之后才观察到的新 ID，在下一次完整查询前不能判为已删。
        private readonly HashSet<int> _idsSinceConfirmedMap = new();
        private PptSlideMap _confirmedSlides = new(null);
        // 没有完整文稿页表时，保留实测的放映位置；它不参与按 SlideID 反查文稿索引。
        private readonly Dictionary<int, PptPageKey> _observedShowKeys = new();
        private readonly Dictionary<PptPageKey, int> _observedPositions = new();
        private readonly Dictionary<int, byte[]> _archivePages = new();
        private readonly HashSet<int> _unclaimedArchivePages = new();

        private PptSlideMap RememberShowMap(PptSlideMap map)
        {
            if (map.Complete)
            {
                _confirmedSlides = map;
                _idsSinceConfirmedMap.Clear();
                return _showSlides = map;
            }
            if (map.Count == 0) return _showSlides;
            if (!map.Complete && _confirmedSlides.Complete && map.AgreesWith(_confirmedSlides))
                return _showSlides = _confirmedSlides;
            return _showSlides = map;
        }

        private void ResetShowMaps()
        {
            _showArchive = null;
            _pendingSlideDecode = null;
            _lastFlipWithSlideIds = null;
            _canvasSlide = default;
            _showSlides = _confirmedSlides = new PptSlideMap(null);
            _observedShowKeys.Clear();
            _observedPositions.Clear();
            _idsSinceConfirmedMap.Clear();
            _archivePages.Clear();
            _unclaimedArchivePages.Clear();
        }

        private void ObserveShowPage(int position, PptPageKey key)
        {
            if (_observedShowKeys.TryGetValue(position, out var oldKey)) _observedPositions.Remove(oldKey);
            if (_observedPositions.TryGetValue(key, out int oldPosition)) _observedShowKeys.Remove(oldPosition);
            _observedShowKeys[position] = key;
            _observedPositions[key] = position;
            if (key.SlideId is int id && _confirmedSlides.Resolve(id) == null)
                _idsSinceConfirmedMap.Add(id);
        }

        private PptPageKey ExportSlideKey(PptSlideMap map, int index)
        {
            var key = map.Key(index);
            // 缺 ID 的当前页沿用 HEAD 放映位置；有 ID 时优先按文稿顺序定位。
            if (key == _canvasSlide || _canvasSlide.Position == index ||
                (index == _currentSlideShowPosition && _canvasSlide.SlideId is int id && map.Resolve(id) == null &&
                 (!_confirmedSlides.Complete || _idsSinceConfirmedMap.Contains(id))))
                return _canvasSlide;
            if (_unclaimedArchivePages.Contains(index) && _memoryStreams.Read(key) == null)
                return PptPageKey.At(index, null);
            if (_observedShowKeys.TryGetValue(index, out var seen))
            {
                if (seen.Position == index) return seen;
                if (!key.SlideId.HasValue && seen.SlideId is int seenId && map.Resolve(seenId) == null) return seen;
            }
            return key;
        }

        private byte[] ReadExportInk(PptPageKey key) =>
            key.Position > 0 && _unclaimedArchivePages.Contains(key.Position) ? _archivePages[key.Position] : _memoryStreams.Read(key);

        private PptPageKey LegacySlideKey(int position)
        {
            // 旧格式入口只传页码；即使重排尚未触发切页，也使用现在的顺序读取同一存储。
            if (_pptManager is PPTAgentLinkManager agent)
            {
                var ids = agent.CurrentState.SlideIds;
                if (position > 0 && position <= (ids?.Length ?? 0)) return PptPageKey.At(position, ids[position - 1]);
            }
            else
            {
                SlideShowWindow ssw = null;
                Presentation pres = null;
                Slides slides = null;
                Slide slide = null;
                try
                {
                    ssw = GetSingleShowWindow();
                    pres = ssw?.Presentation;
                    slides = pres?.Slides;
                    if (slides != null && position > 0 && position <= slides.Count)
                    {
                        slide = slides[position];
                        return PptPageKey.At(position, slide.SlideID);
                    }
                }
                catch (COMException) { }
                finally
                {
                    PPTROTConnectionHelper.SafeReleaseComObject(slide);
                    PPTROTConnectionHelper.SafeReleaseComObject(slides);
                    PPTROTConnectionHelper.SafeReleaseComObject(pres);
                    PPTROTConnectionHelper.SafeReleaseComObject(ssw);
                }
            }
            return _showSlides.Key(position);
        }

        private const string PptUInkArchiveName = "slides.uink";
        private Task _pptUInkArchiveWrite;

        internal Task SavePptShowArchiveAsync(string folder, int count, Presentation presentation = null, PPTState state = null)
        {
            if (ResolveStrokeSaveFormat(Settings.Automation) != StrokeSaveFormat.UInk)
                return SaveLegacyArchiveAsync(folder, count);

            // 放映窗口或 Agent 连接可能已结束，仍可用事件文稿或最后一次页表采集。
            ReadShowSlides(state: state, presentation: presentation);
            return _pptUInkArchiveWrite = SaveCurrentStateToUInk(Path.Combine(folder, PptUInkArchiveName),
                newNotice: false, upload: false, pptArchiveSlideCount: count);
        }

        internal async Task<string> LoadPptShowArchiveAsync(string strokePath, int openingShow)
        {
            if (ResolveStrokeSaveFormat(Settings.Automation) == StrokeSaveFormat.UInk)
            {
                // 快速重开时先等上次归档提交，再决定是否读旧逐页文件。
                if (_pptUInkArchiveWrite != null) await _pptUInkArchiveWrite;
                if (openingShow != _showGeneration) return null;
                string archive = Path.Combine(strokePath, PptUInkArchiveName);
                if (File.Exists(archive)) return archive;
            }

            if (Directory.Exists(strokePath))
            {
                var loaded = new Dictionary<int, byte[]>();
                await Task.Run(() =>
                {
                    try
                    {
                        var files = new DirectoryInfo(strokePath).GetFiles("*.icstk");
                        foreach (var file in files)
                        {
                            int pageNum = 0;
                            try
                            {
                                string name = Path.GetFileNameWithoutExtension(file.Name);
                                if (int.TryParse(name, out pageNum) && pageNum > 0)
                                {
                                    byte[] bytes = File.ReadAllBytes(file.FullName);
                                    if (bytes.Length > 8)
                                    {
                                        loaded[pageNum] = bytes;
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                LogHelper.WriteLogToFile($"加载第 {pageNum} 页墨迹文件失败: {ex}", LogHelper.LogType.Warning);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"加载PPT墨迹文件失败: {ex}", LogHelper.LogType.Error);
                    }
                });
                if (openingShow != _showGeneration) return null;
                foreach (var pair in loaded)
                {
                    if (_archivePages.TryAdd(pair.Key, pair.Value)) _unclaimedArchivePages.Add(pair.Key);
                }
                ClaimArchivePage(_currentSlideShowPosition);
            }
            return null;
        }

        internal Task SaveLegacyArchiveAsync(string folder, int count)
        {
            // 快照在调用线程完成，后台写盘只读取本场的放映位置和不可变字节数组。
            var snapshot = new Dictionary<int, byte[]>(_archivePages);
            return Task.Run(() => WriteLegacyArchive(folder, count, snapshot));
        }

        private static void WriteLegacyArchive(string folderPathForSave, int totalSlidesForSave,
            Dictionary<int, byte[]> snapshot)
        {
            try
            {
                if (!Directory.Exists(folderPathForSave))
                    Directory.CreateDirectory(folderPathForSave);

                foreach (var (page, bytes) in snapshot)
                {
                    if (page <= 0 || page > totalSlidesForSave) continue;
                    try
                    {
                        string filePath = Path.Combine(folderPathForSave, page.ToString("0000") + ".icstk");
                        if (bytes.Length > 8)
                            File.WriteAllBytes(filePath, bytes);
                        else if (File.Exists(filePath))
                            File.Delete(filePath);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"为第 {page} 页保存墨迹文件失败: {ex}", LogHelper.LogType.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"保存PPT墨迹文件失败: {ex}", LogHelper.LogType.Error);
            }
        }

        private void SaveShowCanvas(int position)
        {
            FinishSlideDecode();
            var bytes = PptSlideStorage.Encode(inkCanvas.Strokes);
            _memoryStreams.Write(_canvasSlide, bytes);
            if (position > 0) _archivePages[position] = bytes;
        }

        private void ClaimArchivePage(int position)
        {
            if (_unclaimedArchivePages.Remove(position) && _memoryStreams.Read(_canvasSlide) == null)
                _memoryStreams.Write(_canvasSlide, _archivePages[position]);
        }

        private SlideShowWindow GetSingleShowWindow()
        {
            if (_pptManager?.PPTApplication is not Microsoft.Office.Interop.PowerPoint.Application app) return null;
            SlideShowWindows windows = null;
            try
            {
                windows = app.SlideShowWindows;
                return windows != null && windows.Count == 1 ? windows[1] : null;
            }
            finally
            {
                PPTROTConnectionHelper.SafeReleaseComObject(windows);
            }
        }

        private static PptPageKey CurrentShowKey(int position, SlideShowWindow window, PPTState state)
        {
            try
            {
                int? id = state?.SlideId ?? window?.View.Slide.SlideID;
                if (id > 0) return PptPageKey.At(position, id);
            }
            catch (COMException) { }
            return PptPageKey.At(position, null);
        }
        private readonly object _pptEnhancedPreviewCacheLock = new object();
        private List<PPTEnhancedPreviewItem> _pptEnhancedPreviewCache;
        private Task<List<PPTEnhancedPreviewItem>> _pptEnhancedPreviewBuildTask;
        private CancellationTokenSource _pptEnhancedPreviewCacheCts;
        private int _pptEnhancedPreviewCacheGeneration;
        private readonly object _pptEndSlideShowTaskLock = new object();
        private Task<bool> _pptEndSlideShowTask;
        private const int PPTEnhancedPreviewPreloadDelayMs = 100;

        /// <summary>
        /// 点页码临时交出鼠标之前的批注状态：
        /// true 表示切换前处于批注（非鼠标）状态，PowerPoint 缩略图关闭后需要恢复批注。
        /// </summary>
        private bool IsCommentMode { get; set; }

        /// <summary>
        /// PowerPoint 自带缩略图导航（SlideShowWindow.SlideNavigation）当前是否展开。
        /// 打开缩略图导航后先置 true，再由轮询写入实际读取结果；轮询据此判断导航何时关闭。
        /// </summary>
        private bool IsSlideNavigationOpen { get; set; }

        /// <summary>
        /// 缩略图导航状态轮询定时器：点页码打开原生导航后启动，
        /// 发现导航关闭后自动恢复批注。Tick 在 UI（STA）线程执行，可直接调 COM。
        /// </summary>
        private DispatcherTimer _pptNavStateTimer;

        /// <summary>
        /// 连续读到“导航已关闭”的次数，用于过滤 PowerPoint 应用状态的瞬间抖动。
        /// </summary>
        private int _pptNavStateMissCount;

        /// <summary>
        /// 轮询间隔（毫秒）。用户选页通常在数秒内完成，250ms 兼顾手感与 COM 开销。
        /// </summary>
        private const int PPTNavStatePollIntervalMs = 250;

        /// <summary>
        /// 仅PPT模式下周期性探测放映界面（COM 失效时依赖 Win32），间隔不宜过小以免多余开销。
        /// </summary>
        private DispatcherTimer _pptOnlyVisibilityProbeTimer;

        private const int PPTOnlyVisibilityProbeIntervalMs = 800;

        /// <summary>
        /// PowerPoint 全屏放映顶层窗口类名（与编辑态 PPTFrameClass 区分）。
        /// </summary>
        private const string PowerPointSlideShowWindowClassName = "screenClass";

        // 智慧模式：视频控件穿透区域
        /// <summary>当前幻灯片的视频控件原始区域列表（磅值），用于鼠标进入/离开判断。</summary>
        private List<SmartRegion> _smartModeRegions;
        /// <summary>缓存的视频区域对应的幻灯片页码，避免重复查询。</summary>
        private int _smartModeSlideIndex = -1;
        /// <summary>VSTO/COM 返回的幻灯片尺寸（磅）和放映窗口句柄，用于主应用端坐标转换。</summary>
        private float _smartModeSlideWidth, _smartModeSlideHeight;
        private IntPtr _smartModeSlideShowHwnd;

        #endregion

        #region PPT Managers
        /// <summary>
        /// PPT链接管理器，用于管理与PowerPoint的连接和事件处理。
        /// </summary>
        private IPPTLinkManager _pptManager;

        /// <summary>
        /// PPT墨迹管理器，用于管理PowerPoint幻灯片上的墨迹。
        /// </summary>
        private PPTInkManager _singlePPTInkManager;

        /// <summary>
        /// PPT UI管理器，用于管理与PowerPoint相关的用户界面元素。
        /// </summary>
        private PPTUIManager _pptUIManager;

        /// <summary>
        /// 获取PPT管理器实例
        /// </summary>
        /// <remarks>
        /// 提供对内部PPT链接管理器的公共访问，用于外部代码与PowerPoint进行交互。
        /// </remarks>
        public IPPTLinkManager PPTManager => _pptManager;
        public PPTUIManager PPTUIManager => _pptUIManager;
        #endregion

        #region PPT Manager Initialization
        /// <summary>
        /// 初始化并配置用于 PowerPoint 集成的管理器与相关状态。
        /// </summary>
        /// <remarks>
        /// 清理并释放现有的 PPT 管理器与 COM/Interop 状态，创建并配置新的 PPT 管理器（ROT 或 COM 实现，取决于设置）、单一的 PPT 墨迹管理器及其自动保存行为，以及 PPT UI 管理器与其显示/按钮位置选项。方法内部会订阅必要的 PPT 事件并记录初始化过程中的错误或警告。同时初始化长按页翻页定时器以支持长按翻页功能。
        /// </remarks>
        public void InitializePPTManagers()
        {
            try
            {
                LogHelper.WriteLogToFile(
                    $"[PPT] 开始初始化管理器: linkMode={Settings.PowerPointSettings.PPTLinkMode}, supportWps={Settings.PowerPointSettings.IsSupportWPS}",
                    LogHelper.LogType.Info);
                // 初始化长按定时器
                InitializeLongPressTimer();
                WirePPTNavBars();

                // 完全清理旧模式
                try
                {
                    _pptManager?.StopMonitoring();
                    _pptManager?.Dispose();
                    _pptManager = null;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"清理旧 PPT 管理器异常: {ex}", LogHelper.LogType.Warning);
                }

                try
                {
                    StopPowerPointProcessMonitoring();
                    _powerPointProcessMonitorTimer = null;
                    ClosePowerPointApplication();
                    ClearStaticInteropState();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"清理 Interop 状态异常: {ex}", LogHelper.LogType.Warning);
                }

                // 根据设置选择 COM / ROT / Agent 架构
                switch (Settings.PowerPointSettings.PPTLinkMode)
                {
                    case PPTLinkMode.Rot:
                        _pptManager = new ROTPPTManager();
                        break;
                    case PPTLinkMode.Agent:
                        VstoRegistrationHelper.EnsureRegistered();
                        _pptManager = new PPTAgentLinkManager();
                        break;
                    default:
                        _pptManager = new ComPPTLinkManager();
                        break;
                }

                _pptManager.IsSupportWPS = Settings.PowerPointSettings.IsSupportWPS;
                _pptManager.SkipAnimationsWhenNavigating = Settings.PowerPointSettings.SkipAnimationsWhenGoNext;

                SubscribePPTManagerEvents();

                _singlePPTInkManager = new PPTInkManager(_memoryStreams, LegacySlideKey);
                _singlePPTInkManager.IsAutoSaveEnabled = Settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint;
                _singlePPTInkManager.AutoSaveLocation = Settings.Automation.AutoSavedStrokesLocation;

                // 初始化UI管理器
                _pptUIManager = new PPTUIManager(this);
                _pptUIManager.SyncSettings();

                LogHelper.WriteLogToFile(
                    $"[PPT] 管理器初始化完成: manager={_pptManager?.GetType().Name}, autoSaveInk={_singlePPTInkManager?.IsAutoSaveEnabled}",
                    LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"PPT管理器初始化失败: {ex}", LogHelper.LogType.Error);
            }
        }

        private void SubscribePPTManagerEvents()
        {
            // 注册事件。各管理器可能在 COM STA 线程、ROT 轮询线程或 Agent 监听线程上直接 raise，
            // 处理器又是 async void：在非 UI 线程上跑到第一个 await 之后，后续会落在线程池，
            // 再去访问 ViewboxFloatingBar 就是跨线程访问（日志里的“重设折叠位置失败”）。
            // 因此在事件边界统一封送回 UI 线程。
            _pptManager.PPTConnectionChanged += isConnected => DispatchPPTEvent(() => OnPPTConnectionChanged(isConnected));
            _pptManager.SlideShowBegin += payload => DispatchPPTEvent(() => OnPPTSlideShowBegin(payload));
            _pptManager.SlideShowNextSlide += payload => DispatchPPTEvent(() => OnPPTSlideShowNextSlide(payload));
            _pptManager.SlideShowEnd += payload => DispatchPPTEvent(() => OnPPTSlideShowEnd(payload));
            _pptManager.PresentationOpen += payload => DispatchPPTEvent(() => OnPPTPresentationOpen(payload));
            _pptManager.PresentationClose += payload => DispatchPPTEvent(() => OnPPTPresentationClose(payload));
            _pptManager.SlideShowStateChanged += isInSlideShow => DispatchPPTEvent(() => OnPPTSlideShowStateChanged(isInSlideShow));
        }

        /// <summary>
        /// 把 PPT 联动事件封送到 UI 线程执行。
        /// 放映结束事件尤其关键：它由 QueueEndSlideShow 的 STA 线程在 TryEndSlideShow 里直接 raise，
        /// 处理器开头又 await 了 Dispatcher.InvokeAsync，await 之后没有 SynchronizationContext
        /// 可以回去，后续代码落到线程池；那里折叠状态机对浮动栏的任何访问都会抛跨线程异常，
        /// 异常被 catch 吃掉后就是“托盘说已收纳、工具栏却还停在屏幕里、把手也不出来”。
        /// </summary>
        private void DispatchPPTEvent(Action handler)
            => PostToUiThread(handler, "PPT 联动事件");

        /// <summary>
        /// 启动PPT监控：当PowerPoint支持功能启用时，启动PPT管理器的监控功能。
        /// </summary>
        /// <remarks>
        /// 只有当Settings.PowerPointSettings.PowerPointSupport为true时才会启动监控，并记录启动事件日志。
        /// </remarks>
        public void StartPPTMonitoring()
        {
            if (Settings.PowerPointSettings.PowerPointSupport)
            {
                _pptManager?.StartMonitoring();
                LogHelper.WriteLogToFile("[PPT] 主窗口已启动 PPT 监控", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 停止 PowerPoint 相关的监控：停止并清除用于延迟退出 PPT 模式的定时器，并停止 PPT 管理器的监控，同时记录事件日志。
        /// </summary>
        public void StopPPTMonitoring()
        {
            try
            {
                ResetPPTEnhancedPreviewCache();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[PPT] 停止监控时清理延迟退出定时器/预览缓存失败: {ex.Message}", LogHelper.LogType.Info);
            }

            _pptManager?.StopMonitoring();
            LogHelper.WriteLogToFile("[PPT] 主窗口已停止 PPT 监控", LogHelper.LogType.Info);
        }

        #region PowerPoint Application Management
        /// <summary>
        /// 启动PowerPoint应用程序守护
        /// </summary>
        /// <remarks>
        /// 启动对本地 PowerPoint 应用实例的守护监控并在需要时创建应用程序实例。
        /// 仅在 PowerPoint 增强功能已启用且未使用 ROT 链接时生效；方法将创建 PowerPoint 应用（若不存在）并启动用于定期检查应用状态的定时器。
        /// </remarks>
        public void StartPowerPointProcessMonitoring()
        {
            try
            {
                if (!Settings.PowerPointSettings.EnablePowerPointEnhancement) return;
                if (Settings.PowerPointSettings.PPTLinkMode != PPTLinkMode.Com) return;

                // 创建PowerPoint应用程序实例
                CreatePowerPointApplication();

                // 启动应用程序监控定时器
                if (_powerPointProcessMonitorTimer == null)
                {
                    _powerPointProcessMonitorTimer = new DispatcherTimer();
                    _powerPointProcessMonitorTimer.Interval = TimeSpan.FromMilliseconds(ProcessMonitorInterval);
                    _powerPointProcessMonitorTimer.Tick += OnPowerPointApplicationMonitorTick;
                }
                _powerPointProcessMonitorTimer.Start();

                LogHelper.WriteLogToFile("[PPT] PowerPoint 应用程序守护已启动", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"启动PowerPoint应用程序守护失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 停止PowerPoint应用程序守护
        /// </summary>
        public void StopPowerPointProcessMonitoring(bool isShutdown = false)
        {
            try
            {
                // 停止应用程序监控定时器
                _powerPointProcessMonitorTimer?.Stop();

                // 关闭PowerPoint应用程序（包括关机时）
                ClosePowerPointApplication(isShutdown);

                LogHelper.WriteLogToFile("[PPT] PowerPoint 应用程序守护已停止", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"停止PowerPoint应用程序守护失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 创建PowerPoint应用程序实例
        /// <summary>
        /// 创建并初始化一个隐藏的 PowerPoint 应用程序 COM 实例，并在可用时将该实例注入到当前的 PPT 管理器中。
        /// </summary>
        /// <remarks>
        /// 如果配置为使用 ROT 链接或已有有效的 PowerPoint 实例，则不会创建新实例。创建的实例会被设置为不可见并最小化；在实例准备就绪后会通过延迟调用将其设置到 PPT 管理器（SetPPTManagerApplication）。任何创建或注入失败的情况会被记录日志，但不会抛出异常给调用者。
        /// </remarks>
        private void CreatePowerPointApplication()
        {
            try
            {
                if (Settings.PowerPointSettings.PPTLinkMode != PPTLinkMode.Com) return;
                // 如果应用程序已存在且有效，则不重复创建
                if (pptApplication != null && IsPowerPointApplicationValid())
                {
                    return;
                }

                // 创建新的PowerPoint应用程序实例
                pptApplication = new Microsoft.Office.Interop.PowerPoint.Application();

                // 设置为不可见，作为后台进程
                pptApplication.Visible = MsoTriState.msoFalse;

                // 设置应用程序属性
                pptApplication.WindowState = PpWindowState.ppWindowMinimized;

                // 直接设置PPTManager的PPTApplication属性，绕过COM注册问题
                Task.Delay(1000).ContinueWith(_ =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            // 直接设置PPTManager的PowerPoint应用程序实例
                            if (_pptManager != null)
                            {
                                // 使用反射或直接访问来设置PPTManager的PPTApplication
                                SetPPTManagerApplication(pptApplication);
                                LogHelper.WriteLogToFile("已直接设置PPTManager的PowerPoint应用程序实例", LogHelper.LogType.Event);
                            }
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"设置PPTManager的PowerPoint应用程序实例失败: {ex}", LogHelper.LogType.Error);
                        }
                    });
                });

                LogHelper.WriteLogToFile("PowerPoint应用程序实例已创建", LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"创建PowerPoint应用程序实例失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 设置PPTManager的PowerPoint应用程序实例
        /// </summary>
        /// <remarks>
        /// 将给定的 PowerPoint 应用实例注入到当前的 PPT 管理器中，若管理器为 null 或启用 ROT 链接则不做任何操作。
        /// 尝试使用非公开的 `ConnectToPPT` 方法进行绑定，若不可用则回退到写入公共 `PPTApplication` 属性；操作结果和异常通过日志记录。
        /// </remarks>
        /// <param name="app">要注入的 PowerPoint 应用实例（Microsoft.Office.Interop.PowerPoint.Application）。</param>
        private void SetPPTManagerApplication(Microsoft.Office.Interop.PowerPoint.Application app)
        {
            try
            {
                if (_pptManager == null) return;
                if (Settings.PowerPointSettings.PPTLinkMode != PPTLinkMode.Com) return;

                // 使用反射调用PPTManager的ConnectToPPT方法
                var pptManagerType = _pptManager.GetType();
                var connectMethod = pptManagerType.GetMethod("ConnectToPPT",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

                if (connectMethod != null)
                {
                    connectMethod.Invoke(_pptManager, new object[] { app });
                    LogHelper.WriteLogToFile("通过ConnectToPPT方法设置PowerPoint应用程序实例", LogHelper.LogType.Event);
                }
                else
                {
                    // 如果无法通过反射调用，尝试直接设置属性
                    var pptApplicationProperty = pptManagerType.GetProperty("PPTApplication",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

                    if (pptApplicationProperty != null && pptApplicationProperty.CanWrite)
                    {
                        pptApplicationProperty.SetValue(_pptManager, app);
                        LogHelper.WriteLogToFile("通过属性设置PPTManager的PowerPoint应用程序实例", LogHelper.LogType.Event);
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("无法设置PPTManager的PowerPoint应用程序实例", LogHelper.LogType.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"设置PPTManager的PowerPoint应用程序实例失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 检查PowerPoint应用程序是否有效
        /// </summary>
        private bool IsPowerPointApplicationValid()
        {
            try
            {
                if (pptApplication == null) return false;
                if (!Marshal.IsComObject(pptApplication)) return false;

                // 尝试访问一个简单的属性来验证连接是否有效
                var _ = pptApplication.Name;
                return true;
            }
            catch (COMException comEx)
            {
                var hr = (uint)comEx.HResult;
                // 如果COM对象已失效，返回false
                if (hr == 0x8001010E || hr == 0x80004005 || hr == 0x800706B5)
                {
                    return false;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 关闭PowerPoint应用程序
        /// </summary>
        /// <remarks>
        /// 关闭当前的 PowerPoint 应用程序及其所有打开的演示文稿，释放相关 COM 资源并清理静态互操作状态。</summary>
        /// 会尝试关闭所有打开的演示文稿、退出 PowerPoint 进程、释放 COM 对象引用，并将内部 PowerPoint 互操作状态重置为初始值；操作结果会被记录到日志，发生异常时会记录错误并仍然尝试清理互操作状态。
        /// </remarks>
        private void ClosePowerPointApplication(bool isShutdown = false)
        {
            try
            {
                if (pptApplication != null)
                {
                    // 关闭所有打开的演示文稿
                    try
                    {
                        if (pptApplication.Presentations.Count > 0)
                        {
                            for (int i = pptApplication.Presentations.Count; i >= 1; i--)
                            {
                                try
                                {
                                    pptApplication.Presentations[i].Close();
                                }
                                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                            }
                        }
                    }
                    catch (COMException comEx)
                    {
                        // 关机时 COM 对象可能已失效，记录但继续清理
                        LogHelper.WriteLogToFile($"关闭演示文稿时 COM 异常 (HResult: 0x{comEx.HResult:X}): {comEx.Message}",
                            isShutdown ? LogHelper.LogType.Warning : LogHelper.LogType.Error);
                    }

                    // 退出PowerPoint应用程序
                    try
                    {
                        pptApplication.Quit();
                    }
                    catch (COMException comEx)
                    {
                        // 关机时 COM 对象可能已失效，记录但继续清理
                        LogHelper.WriteLogToFile($"退出 PowerPoint 时 COM 异常 (HResult: 0x{comEx.HResult:X}): {comEx.Message}",
                            isShutdown ? LogHelper.LogType.Warning : LogHelper.LogType.Error);
                    }

                    // 释放COM对象
                    try
                    {
                        if (Marshal.IsComObject(pptApplication))
                        {
                            Marshal.ReleaseComObject(pptApplication);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"释放 PowerPoint COM 对象异常: {ex.Message}", LogHelper.LogType.Warning);
                    }

                    pptApplication = null;
                }

                ClearStaticInteropState();
                LogHelper.WriteLogToFile("PowerPoint应用程序已关闭", LogHelper.LogType.Event);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"关闭PowerPoint应用程序失败: {ex}", LogHelper.LogType.Error);
                ClearStaticInteropState();
            }
        }

        /// <summary>
        /// 释放并清理与 PowerPoint COM 互操作相关的引用（演示文稿、Slides、当前幻灯片），并将幻灯片计数重置为 0。
        /// </summary>
        /// <remarks>
        /// 在释放过程中若发生异常会被捕获并以警告级别记录日志，不会抛出异常到调用者。
        /// </remarks>
        private void ClearStaticInteropState()
        {
            try
            {
                if (presentation != null)
                {
                    try { if (Marshal.IsComObject(presentation)) Marshal.ReleaseComObject(presentation); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    presentation = null;
                }
                if (slides != null)
                {
                    try { if (Marshal.IsComObject(slides)) Marshal.ReleaseComObject(slides); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    slides = null;
                }
                if (slide != null)
                {
                    try { if (Marshal.IsComObject(slide)) Marshal.ReleaseComObject(slide); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    slide = null;
                }
                slidescount = 0;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"ClearStaticInteropState 异常: {ex}", LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// PowerPoint应用程序监控定时器事件
        /// </summary>
        /// <remarks>
        /// 周期性监控嵌入的 PowerPoint 应用实例的可用性，并在检测到失效时尝试重建实例；当增强功能被禁用时停止监控，并在使用 ROT 链接时不进行检查。
        /// </remarks>
        private void OnPowerPointApplicationMonitorTick(object sender, EventArgs e)
        {
            try
            {
                if (!Settings.PowerPointSettings.EnablePowerPointEnhancement)
                {
                    StopPowerPointProcessMonitoring();
                    return;
                }
                if (Settings.PowerPointSettings.PPTLinkMode != PPTLinkMode.Com) return;

                // 检查应用程序是否还在运行
                if (!IsPowerPointApplicationValid())
                {
                    LogHelper.WriteLogToFile("检测到PowerPoint应用程序已失效，重新创建", LogHelper.LogType.Event);
                    CreatePowerPointApplication();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"PowerPoint应用程序监控异常: {ex}", LogHelper.LogType.Error);
            }
        }
        #endregion

        /// <summary>
        /// 释放并停止所有与 PowerPoint 集成相关的管理器与资源，恢复和清理应用的 PPT 相关运行状态。
        /// </summary>
        /// <remarks>
        /// 操作包括停止并释放 PPT 管理器、墨迹管理器和长按计时器，停止 PowerPoint 进程监控，关闭 PowerPoint 应用并清除静态 COM/互操作状态；所有异常会被捕获并记录为错误日志。
        /// </remarks>
        private void DisposePPTManagers(bool isShutdown = false)
        {
            try
            {
                if (_pptManager != null)
                {
                    _pptManager.StopMonitoring(isShutdown: isShutdown);
                    _pptManager.Dispose();
                    _pptManager = null;
                }

                _singlePPTInkManager?.Dispose();
                _singlePPTInkManager = null;

                _longPressTimer?.Stop();
                _longPressTimer = null;

                _pptUIManager = null;

                StopPowerPointProcessMonitoring(isShutdown);
                _powerPointProcessMonitorTimer = null;

                ClearStaticInteropState();

                StopPPTOnlyVisibilityProbeTimer();

                LogHelper.WriteLogToFile("[PPT] PPT 管理器已释放", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"释放PPT管理器失败: {ex}", LogHelper.LogType.Error);
            }
        }

        internal void UnloadPPTModuleForShutdown()
        {
            LogHelper.WriteLogToFile("[PPT] 开始执行关机清理", LogHelper.LogType.Info);
            try
            {
                try
                {
                    _longPressTimer?.Stop();
                    _powerPointProcessMonitorTimer?.Stop();
                    StopPPTOnlyVisibilityProbeTimer();
                    LogHelper.WriteLogToFile("[PPT] 关机时已停止所有相关定时器", LogHelper.LogType.Info);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"关机时停止定时器失败: {ex}", LogHelper.LogType.Warning);
                }

                // 再处理需要 dispatcher 或 COM 的清理操作
                if (Dispatcher == null || Dispatcher.CheckAccess())
                {
                    DisposePPTManagers(isShutdown: true);
                    LogHelper.WriteLogToFile("[PPT] 关机清理完成", LogHelper.LogType.Info);
                    return;
                }

                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                {
                    LogHelper.WriteLogToFile("关机时 Dispatcher 已关闭，跳过需要 UI 线程的清理操作", LogHelper.LogType.Warning);
                    return;
                }

                Dispatcher.Invoke(() =>
                {
                    DisposePPTManagers(isShutdown: true);
                    LogHelper.WriteLogToFile("[PPT] 关机清理完成", LogHelper.LogType.Info);
                }, DispatcherPriority.Send);
            }
            catch (TaskCanceledException ex)
            {
                LogHelper.WriteLogToFile($"关机时卸载PPT模块被取消: {ex.Message}", LogHelper.LogType.Warning);
            }
            catch (ObjectDisposedException ex)
            {
                LogHelper.WriteLogToFile($"关机时卸载PPT模块对象已释放: {ex.Message}", LogHelper.LogType.Warning);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"关机时卸载PPT模块失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 初始化长按定时器
        /// </summary>
        private void InitializeLongPressTimer()
        {
            _longPressTimer = new DispatcherTimer();
            _longPressTimer.Interval = TimeSpan.FromMilliseconds(LongPressDelay);
            _longPressTimer.Tick += OnLongPressTimerTick;
        }

        /// <summary>
        /// 启动长按检测
        /// </summary>
        /// <param name="sender">触发事件的控件</param>
        /// <param name="isNext">是否为下一页按钮</param>
        private void StartLongPressDetection(object sender, bool isNext)
        {
            if (!Settings.PowerPointSettings.EnablePPTButtonLongPressPageTurn) return;

            _isLongPressNext = isNext;
            // 重置定时器间隔为初始延迟时间，确保每次长按检测都从正确的延迟开始
            _longPressTimer.Interval = TimeSpan.FromMilliseconds(LongPressDelay);
            _longPressTimer?.Start();
        }

        /// <summary>
        /// 停止长按检测
        /// </summary>
        private void StopLongPressDetection()
        {
            _longPressTimer?.Stop();
        }

        /// <summary>
        /// 长按定时器事件处理
        /// </summary>
        private void OnLongPressTimerTick(object sender, EventArgs e)
        {
            if (!Settings.PowerPointSettings.EnablePPTButtonLongPressPageTurn) return;

            _longPressTimer.Interval = TimeSpan.FromMilliseconds(LongPressInterval);

            // 执行翻页
            if (_isLongPressNext)
            {
                BtnPPTSlidesDown_Click(null, null);
            }
            else
            {
                BtnPPTSlidesUp_Click(null, null);
            }
        }
        #endregion

        #region 仅PPT模式可见性（COM + Win32 兜底）

        /// <summary>
        /// 在启用「仅PPT模式」时启动轻量探测，COM 事件延迟或失效时仍可根据全屏放映窗口显示主窗口。
        /// </summary>
        internal void EnsurePPTOnlyVisibilityProbeTimer()
        {
            try
            {
                if (!Settings.ModeSettings.IsPPTOnlyMode)
                {
                    StopPPTOnlyVisibilityProbeTimer();
                    return;
                }

                if (_pptOnlyVisibilityProbeTimer == null)
                {
                    _pptOnlyVisibilityProbeTimer = new DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(PPTOnlyVisibilityProbeIntervalMs)
                    };
                    _pptOnlyVisibilityProbeTimer.Tick += (_, __) => CheckMainWindowVisibility();
                }

                if (!_pptOnlyVisibilityProbeTimer.IsEnabled)
                    _pptOnlyVisibilityProbeTimer.Start();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"仅PPT可见性探测计时器启动失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        internal void StopPPTOnlyVisibilityProbeTimer()
        {
            try
            {
                _pptOnlyVisibilityProbeTimer?.Stop();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[PPT] 停止「仅PPT模式」可见性探测定时器失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 检测是否存在 PowerPoint 全屏放映顶层窗口（类名 screenClass，进程 powerpnt），用于 COM 不可用时的兜底。
        /// </summary>
        internal bool IsPowerPointSlideshowSurfacePresentWin32()
        {
            if (!Settings.ModeSettings.IsPPTOnlyMode)
                return false;

            try
            {
                bool found = false;
                PInvoke.EnumWindows((hWnd, _) =>
                {
                    if (!PInvoke.IsWindow(hWnd) || !PInvoke.IsWindowVisible(hWnd))
                        return true;

                    Span<char> classBuffer = stackalloc char[256];
                    int classLength = PInvoke.GetClassName(hWnd, classBuffer);
                    if (classLength == 0)
                        return true;

                    if (!string.Equals(classBuffer.Slice(0, classLength).ToString(), PowerPointSlideShowWindowClassName, StringComparison.OrdinalIgnoreCase))
                        return true;

                    try
                    {
                        PInvoke.GetWindowThreadProcessId(hWnd, out uint pid);
                        using (var proc = Process.GetProcessById((int)pid))
                        {
                            var name = proc.ProcessName;
                            if (string.Equals(name, "POWERPNT", StringComparison.OrdinalIgnoreCase))
                            {
                                found = true;
                                return false;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        // 枚举回调内：拿不到进程名就可能漏判放映窗口
                        LogHelper.WriteLogToFile($"[PPT] 读取 POWERPNT 进程信息失败，放映窗口检测可能漏判: {ex.Message}", LogHelper.LogType.Info);
                    }

                    return true;
                }, IntPtr.Zero);

                return found;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"Win32 检测 PPT 放映窗口失败: {ex.Message}", LogHelper.LogType.Trace);
                return false;
            }
        }

        #endregion

        #region New PPT Event Handlers
        /// <summary>
        /// 处理 PowerPoint 连接状态的变更：更新界面连接/放映状态，并在断开时启动一个短延迟以安全退出 PPT 模式。
        /// </summary>
        /// <param name="isConnected">指示当前是否已与 PowerPoint 建立连接；`true` 表示已连接，`false` 表示已断开。</param>
        private async void OnPPTConnectionChanged(bool isConnected)
        {
            try
            {
                if (!isConnected && IsExternalPresentationActive)
                {
                    LogHelper.WriteLogToFile(
                        "[PPT] 外部演示源激活期间忽略 PowerPoint 连接断开，避免结束错误的放映会话。",
                        LogHelper.LogType.Info);
                    return;
                }

                if (isConnected)
                {
                    _pptUIManager?.UpdateConnectionStatus(true);
                    SchedulePPTEnhancedPreviewPreload();
                    LogHelper.WriteLogToFile("[PPT] 连接已建立", LogHelper.LogType.Info);
                    return;
                }

                LogHelper.WriteLogToFile("[PPT] 连接已断开，开始统一结束放映会话", LogHelper.LogType.Info);
                StopPPTNavStatePolling();
                CollapseAllPPTNavBarPreviews();
                ResetPPTEnhancedPreviewCache();
                await RequestPowerPointPresentationEndAsync(
                    null,
                    PptPresentationEndReason.ConnectionLost);

                _singlePPTInkManager?.ClearAllStrokes();
                _pptUIManager?.UpdateConnectionStatus(false);
                _pptUIManager?.UpdateSidebarExitButtons(false);
                HideFloatingBarExitPPTBtn();
                ResetPPTStateVariables();
                CheckMainWindowVisibility();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理PPT连接状态变化失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 处理 PowerPoint 演示文稿打开事件：清理画布墨迹、初始化墨迹管理器、处理导航逻辑、检查隐藏幻灯片和自动播放设置，并更新连接状态。
        /// </summary>
        /// <param name="pres">已打开的 PowerPoint 演示文稿（Presentation）实例。</param>
        /// <remarks>
        /// 操作包括：清理画布墨迹和备份历史记录，初始化墨迹管理器，处理跳转到首页或上次播放页的逻辑，检查隐藏幻灯片和自动播放设置，更新UI连接状态，并记录事件日志。
        /// 所有操作在UI线程异步执行，异常会被捕获并记录为错误日志。
        /// </remarks>
        private void OnPPTPresentationOpen(object payload)
        {
            var pres = payload as Presentation;
            var agentState = payload as PPTState;
            try
            {
                if (IsExternalPresentationActive)
                {
                    LogHelper.WriteLogToFile(
                        "[PPT] 外部演示源激活期间忽略 PowerPoint 文稿打开事件。",
                        LogHelper.LogType.Info);
                    return;
                }

                int openedIn = _showGeneration;
                if (openedIn != _showGeneration) return;
                // 在初始化墨迹管理器之前，先清理画布上的所有墨迹
                ResetPPTEnhancedPreviewCache();

                ClearStrokes(true);

                // 清理备份历史记录，防止旧演示文稿的墨迹影响新演示文稿
                if (TimeMachineHistories != null && TimeMachineHistories.Length > 0)
                {
                    TimeMachineHistories[0] = null;
                }

                if (pres != null)
                {
                    _singlePPTInkManager?.InitializePresentation(pres);
                }

                // 处理跳转到首页或上次播放页的逻辑
                HandlePresentationOpenNavigation(pres, agentState);

                // 检查隐藏幻灯片
                if (Settings.PowerPointSettings.IsNotifyHiddenPage)
                {
                    CheckAndNotifyHiddenSlides(pres, agentState);
                }

                // 检查自动播放设置
                if (Settings.PowerPointSettings.IsNotifyAutoPlayPresentation)
                {
                    CheckAndNotifyAutoPlaySettings(pres, agentState);
                }

                _pptUIManager?.UpdateConnectionStatus(true);

                SchedulePPTEnhancedPreviewPreload();

                LogHelper.WriteLogToFile($"[PPT] 演示文稿已打开，已清理墨迹: {pres?.Name ?? agentState?.PresentationName ?? _pptManager?.GetPresentationName()}", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理演示文稿打开事件失败: {ex}", LogHelper.LogType.Error);
            }
        }

        private string GetPresentationStrokeFolderPath(Presentation presentation, string presentationName, int totalSlides, string presentationFullName = null)
        {
            string basePath = Path.Combine(Settings.Automation.AutoSavedStrokesLocation, "Auto Saved - Presentations");
            string fullName = presentationFullName;
            string name = presentationName;
            int slidesTotal = totalSlides;

            if (presentation != null)
            {
                try
                {
                    if (string.IsNullOrEmpty(fullName)) fullName = presentation.FullName;
                    if (string.IsNullOrEmpty(name)) name = presentation.Name;
                    if (slidesTotal <= 0) slidesTotal = presentation.Slides.Count;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"读取演示文稿标识失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }

            if (!string.IsNullOrEmpty(fullName))
            {
                string hash = HashHelper.GetFileHash(fullName);
                return Path.Combine(basePath, $"{name ?? ""}_{slidesTotal}_{hash}");
            }

            return Path.Combine(basePath, $"{name ?? ""}_{slidesTotal}");
        }

        internal static bool DifferentShow(string trackedPath, string trackedName, string path, string name)
        {
            if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(trackedPath))
                return !string.Equals(path, trackedPath, StringComparison.OrdinalIgnoreCase);
            return !string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(trackedName) &&
                !string.Equals(name, trackedName, StringComparison.OrdinalIgnoreCase);
        }

        private bool DifferentShow(object payload)
        {
            try
            {
                var state = payload as PPTState;
                var presentation = payload as Presentation ?? (payload as SlideShowWindow)?.Presentation;
                string path = state?.PresentationFullName;
                if (presentation != null)
                {
                    try { path = presentation.FullName; }
                    catch (COMException) { } // 未保存的文稿仍可按名称识别。
                }
                return DifferentShow(_presentationFullNameSnapshot, _presentationNameSnapshot,
                    path, state?.PresentationName ?? presentation?.Name);
            }
            catch (COMException) { return false; }
        }

        private async void OnPPTPresentationClose(object payload)
        {
            try
            {
                // 事件入口已经切回 UI 线程，关闭无需排队清理下一场放映。
                if (DifferentShow(payload)) return;
                if (IsExternalPresentationActive)
                {
                    LogHelper.WriteLogToFile(
                        "[PPT] 外部演示源激活期间忽略 PowerPoint 文稿关闭事件。",
                        LogHelper.LogType.Info);
                    return;
                }

                // Agent 可能先发布 Close 再发布 End；状态机会把两者合并为一次收尾。
                await RequestPowerPointPresentationEndAsync(
                    payload,
                    PptPresentationEndReason.PresentationClosed);

                _pptUIManager?.UpdateConnectionStatus(false);
                _singlePPTInkManager?.ClearAllStrokes();
                ResetPPTStateVariables();
            }
            catch (COMException comEx)
            {
                // COM对象已失效，这是正常情况，完全静默处理
                var hr = (uint)comEx.HResult;
                if (hr == 0x8001010E || hr == 0x80004005 || hr == 0x800706BA || hr == 0x800706BE || hr == 0x80048010)
                {
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[PPT] 处理演示文稿关闭事件时发生非 COM 异常: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 处理 PowerPoint 幻灯片放映状态变化事件：更新UI管理器的放映状态并检查主窗口可见性。
        /// </summary>
        /// <param name="isInSlideShow">指示当前是否处于幻灯片放映状态；`true` 表示正在放映，`false` 表示已退出放映。</param>
        /// <remarks>
        /// 操作包括：在UI线程异步通知UI管理器放映状态变化，检查并更新主窗口的可见性（用于仅PPT模式）。
        /// 异常会被捕获并记录为错误日志，确保方法执行不会中断。
        /// </remarks>
        private void OnPPTSlideShowStateChanged(bool isInSlideShow)
        {
            try
            {
                if (IsExternalPresentationActive) return;

                LogHelper.WriteLogToFile(
                    $"[PPT] 放映联动状态变化: manager={_pptManager?.GetType().Name ?? "none"},inSlideShow={isInSlideShow}," +
                    $"phase={PptLifecyclePhase},uiMode={IsInPPTPresentationMode},pptManager={_pptManager?.IsInSlideShow == true}," +
                    $"folded={isFloatingBarFolded},external={IsExternalPresentationActive}",
                    LogHelper.LogType.Trace);

                // 通知UI管理器放映状态变化
                _pptUIManager?.OnSlideShowStateChanged(isInSlideShow);
                NotifyPluginSlideShowStateChanged(isInSlideShow);

                if (!isInSlideShow)
                {
                    CollapseAllPPTNavBarPreviews();
                }

                // 检查主窗口可见性（用于仅PPT模式）
                CheckMainWindowVisibility();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理PPT放映状态变化失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 处理 PowerPoint 幻灯片放映开始事件：根据设置折叠或展开浮动栏，初始化放映状态，更新UI，加载当前页墨迹，并设置相关参数。
        /// </summary>
        /// <param name="wn">PowerPoint 幻灯片放映窗口（SlideShowWindow）实例，包含当前放映状态和视图信息。</param>
        /// <remarks>
        /// 操作包括：
        /// 1. 根据设置自动折叠或展开浮动栏
        /// 2. 停止墨迹重放
        /// 3. 获取当前活动演示文稿、当前幻灯片和总幻灯片数
        /// 4. 初始化墨迹管理器
        /// 5. 处理跳转到首页或上次播放位置的逻辑
        /// 6. 更新UI状态，包括放映状态、当前幻灯片编号
        /// 7. 设置浮动栏透明度和边距
        /// 8. 显示侧边栏退出按钮
        /// 9. 处理画板显示
        /// 10. 关闭白板模式（如果当前在白板模式）
        /// 11. 显示浮动栏主控件
        /// 12. 根据设置隐藏或显示手势面板和按钮
        /// 13. 如果设置了在新放映时显示画布，则进入批注模式并显示调色盘
        /// 14. 重置幻灯片放映结束事件标志
        /// 15. 加载当前页墨迹
        /// 16. 调整浮动栏边距动画
        /// 
        /// 所有UI操作在UI线程异步执行，异常会被捕获并记录为错误日志。
        /// </remarks>
        private void OnPPTSlideShowBegin(object payload)
            => RequestPowerPointPresentationBegin(payload);

        private async Task BeginPowerPointPresentationCoreAsync(object payload)
        {
            var wn = payload as SlideShowWindow;
            var agentState = payload as PPTState;
            // 放映已经开始：整个开始事件的执行期间都按放映档落位。
            // 不提前置 IsInPPTPresentationMode，避免 UpdateSlideShowStatus 误判
            // wasInSlideShow 而跳过放映提示；用短生命周期的场景标记覆盖这段窗口期。
            try
            {
                // 进入放映的收纳/展开由 IsAutoFoldInPPTSlideShow 决定，所以必须在它之前记录，
                // 退出放映时才能"从哪来，回哪去"。
                _floatingBarFoldedBeforePPT = isFloatingBarFolded;
                _hasFloatingBarStateBeforePPT = true;

                isStopInkReplay = true;

                int currentSlide = 0;
                int totalSlides = 0;
                string presentationName = null;
                string presentationFullName = null;
                Presentation activePresentation = null;

                if (wn != null)
                {
                    try
                    {
                        if (wn.View != null && wn.Presentation != null)
                        {
                            activePresentation = wn.Presentation;
                            currentSlide = wn.View.CurrentShowPosition;
                            totalSlides = activePresentation.Slides.Count;
                            presentationName = activePresentation.Name;
                            presentationFullName = activePresentation.FullName;
                        }
                    }
                    catch (COMException comEx)
                    {
                        var hr = (uint)comEx.HResult;
                        activePresentation = null;
                        currentSlide = 0;
                        totalSlides = 0;
                        presentationName = null;
                    }
                    catch (Exception)
                    {
                        activePresentation = null;
                        currentSlide = 0;
                        totalSlides = 0;
                        presentationName = null;
                    }
                }

                if (activePresentation == null)
                {
                    if (agentState == null && _pptManager is PPTAgentLinkManager agentManager)
                    {
                        agentState = agentManager.CurrentState;
                    }

                    if (agentState != null)
                    {
                        currentSlide = agentState.SlideIndex;
                        totalSlides = agentState.TotalSlides;
                        presentationName = agentState.PresentationName;
                        presentationFullName = agentState.PresentationFullName;
                    }
                    else
                    {
                        activePresentation = _pptManager?.GetCurrentActivePresentation() as Presentation;
                        currentSlide = _pptManager?.GetCurrentSlideNumber() ?? 0;
                        totalSlides = _pptManager?.SlidesCount ?? 0;
                        presentationName = _pptManager?.GetPresentationName() ?? activePresentation?.Name;
                        presentationFullName = _pptManager?.GetPresentationPath();
                    }
                }

                if (_canvasSlide != default && DifferentShow(_presentationFullNameSnapshot, _presentationNameSnapshot,
                    presentationFullName, presentationName))
                {
                    ClearStrokes(true);
                    timeMachine.ClearStrokeHistory();
                }
                _presentationNameSnapshot = presentationName;
                _presentationFullNameSnapshot = presentationFullName;
                _presentationSlideCountSnapshot = totalSlides;
                _currentSlideShowPosition = currentSlide;
                _showGeneration++;
                ResetShowMaps();
                ReadShowSlides(wn, agentState);
                _canvasSlide = CurrentShowKey(currentSlide, wn, agentState);
                ResetPptUInkPages();
                NotifyPluginSlideShowStateChanged(true);

                _memoryStreams.Clear();
                ObserveShowPage(currentSlide, _canvasSlide);
                int openingShow = _showGeneration;
                if (Settings.Automation.IsAutoFoldInPPTSlideShow)
                {
                    if (!isFloatingBarFolded)
                        await FoldFloatingBarByCode(hold: true);
                }
                else
                {
                    if (isFloatingBarFolded)
                    {
                        await UnFoldFloatingBarByCode();
                    }
                }

                if (openingShow != _showGeneration) return;

                string uinkArchivePath = null;
                if (Settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint && !string.IsNullOrEmpty(presentationName))
                {
                    string strokePath = GetPresentationStrokeFolderPath(activePresentation, presentationName, totalSlides, presentationFullName);
                    uinkArchivePath = await LoadPptShowArchiveAsync(strokePath, openingShow);
                    if (openingShow != _showGeneration) return;
                }

                if (_pptPresentationEndRequested) return;

                async Task ApplyPresentationUiAsync()
                {
                    if (openingShow != _showGeneration) return;
                    if (activePresentation != null && _singlePPTInkManager != null)
                    {
                        try
                        {
                            _singlePPTInkManager.InitializePresentation(activePresentation, false);
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"[PPT] 放映开始时初始化演示文稿墨迹管理器失败: {ex.Message}", LogHelper.LogType.Info);
                        }
                    }

                    // 处理跳转到首页或上次播放位置
                    if (Settings.PowerPointSettings.IsAlwaysGoToFirstPageOnReenter)
                    {
                        _pptManager?.TryNavigateToSlide(1);
                        if (Settings.PowerPointSettings.SkipAnimationsWhenGoNext) ExceptionHandler.TryExecute(() => this.Activate(), "激活主窗口失败（PPT 重入首页时）");
                    }
                    else if (_shouldNavigateToLastPage && _lastPlaybackPage > 0)
                    {
                        _pptManager?.TryNavigateToSlide(_lastPlaybackPage);
                        _shouldNavigateToLastPage = false;
                        if (Settings.PowerPointSettings.SkipAnimationsWhenGoNext) ExceptionHandler.TryExecute(() => this.Activate(), "激活主窗口失败（PPT 重入末页时）");
                    }

                    // 更新UI状态
                    _pptUIManager?.UpdateSlideShowStatus(true, currentSlide, totalSlides);

                    // 浮动栏透明度由 UpdateSlideShowStatus 按统一状态规则同步，这里只设置边距。
                    ApplyFloatingBarMenuOpacity();
                    _pptUIManager?.SetMainPanelMargin(new Thickness(10, 10, 10, 10));

                    // 显示侧边栏退出按钮
                    _pptUIManager?.UpdateSidebarExitButtons(true);

                    // 显示浮动栏退出PPT按钮
                    ShowFloatingBarExitPPTBtn();

                    // 处理画板显示
                    if (Settings.PowerPointSettings.IsShowCanvasAtNewSlideShow &&
                        !Settings.Automation.IsAutoFoldInPPTSlideShow &&
                        GridTransparencyFakeBackground.Background == Brushes.Transparent && !isFloatingBarFolded)
                    {
                        BtnHideInkCanvas_Click(null, null);
                    }

                    if (currentMode != 0)
                    {
                        ImageBlackboard_MouseUp(null, null);
                        BtnHideInkCanvas_Click(null, null);
                    }

                    // 白板退出后才恢复归档当前页，避免把 PPT 批注装入白板。
                    if (uinkArchivePath != null && openingShow == _showGeneration && !_pptPresentationEndRequested)
                    {
                        if (_currentSlideShowPosition == currentSlide) LoadCurrentSlideInk(currentSlide);
                        WatchUInkResourcesOnClose();
                        string notice = await RestorePptShowUInkAsync(uinkArchivePath, totalSlides);
                        if (openingShow != _showGeneration || _pptPresentationEndRequested) return;
                        if (notice != null) ShowNotification(notice);
                    }

                    SetFloatingBarContentVisibility(true);

                    // 在PPT模式下根据设置决定是否隐藏手势面板和手势按钮
                    AnimationsHelper.HideWithSlideAndFade(TwoFingerGestureBorder);
                    AnimationsHelper.HideWithSlideAndFade(BoardTwoFingerGestureBorder);

                    // 根据设置决定是否在PPT放映模式下显示手势按钮
                    UpdateToolbarComponentVisibility();

                    if (Settings.PowerPointSettings.IsShowCanvasAtNewSlideShow &&
                        !Settings.Automation.IsAutoFoldInPPTSlideShow)
                    {
                        await Task.Delay(300);
                        if (openingShow != _showGeneration) return;
                        // 先进入批注模式，这会显示调色盘
                        PenIcon_Click(null, null);
                        // 然后设置颜色
                        BtnColorRed_Click(null, null);
                        try
                        {
                            if (inkCanvas.EditingMode == InkCanvasEditingMode.Ink)
                            {
                                UpdateCurrentToolMode("pen");
                                SetFloatingBarHighlightPosition("pen");
                            }
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"PPT进入批注模式后同步浮动栏高光状态失败: {ex.Message}", LogHelper.LogType.Error);
                        }
                    }

                    // 加载当前页墨迹
                    if (openingShow != _showGeneration) return;
                    if (uinkArchivePath == null && _currentSlideShowPosition == currentSlide) LoadCurrentSlideInk(currentSlide);

                    // 仅PPT模式：放映开始立即同步主窗口可见性（勿仅依赖 SlideShowStateChanged 定时器）
                    CheckMainWindowVisibility();

                    // 刷新智慧模式区域
                    if (Settings.PowerPointSettings.EnableSmartMode)
                    {
                        System.Diagnostics.Debug.WriteLine("[SmartMode] SlideShowBegin, refreshing regions...");
                        RefreshSmartModeRegions();
                    }
                }

                await ApplyPresentationUiAsync();

                // 放映档落位只做一次，而且必须等三件事都排完：
                //   1. UpdateSlideShowStatus 应用 PPT 模式可见性（Normal 优先级，先于本续体执行）；
                //   2. 窗口全屏 MoveWindow（PPTUIManager 排在 ApplicationIdle）；
                //   3. 布局把新的可见性算进 ActualWidth（Render 优先级，早于 ApplicationIdle）。
                // 用优先级排队而不是固定延时：同优先级 FIFO 保证排在上面的 MoveWindow 之后执行，
                // 不需要用魔法数字去猜"多久算稳定"。
                await Dispatcher.InvokeAsync(() =>
                {
                    if (isFloatingBarFolded) return;

                    // 幂等对齐可见性：即使模式更新比本回调晚，也不会按旧宽度居中。
                    UpdateToolbarComponentVisibility();
                    ViewboxFloatingBar.UpdateLayout();
                    ShowFloatingBar(IsInPPTPresentationMode
                        ? FloatingBarPlacement.PptExpanded
                        : FloatingBarPlacement.DesktopExpanded);
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理幻灯片放映开始事件失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 处理幻灯片放映中的切换：在幻灯片变更时保存当前页墨迹、加载目标页墨迹并更新界面状态。
        /// </summary>
        /// <param name="wn">当前的幻灯片放映窗口；若为 null 或其 View/Presentation 无效则方法不执行。</param>
        /// <remarks>
        /// - 如果收到与当前记录相同的页码或已有切换正在处理，则忽略该事件。 
        /// - 在切换过程中会保存前一页的墨迹（如存在）、清空画布与历史、加载新页的墨迹、锁定新页墨迹并刷新当前页显示序号，同时更新内部的当前播放位置状态。
        /// </remarks>
        private Task OnPPTSlideShowNextSlide(object payload)
        {
            Task loaded = Task.CompletedTask;
            var wn = payload as SlideShowWindow;
            var agentState = payload as PPTState;
            try
            {
                int currentSlide = 0;
                int totalSlides = 0;

                if (wn != null)
                {
                    try
                    {
                        if (wn.View != null)
                        {
                            currentSlide = wn.View.CurrentShowPosition;
                        }
                    }
                    catch (COMException comEx)
                    {
                        var hr = (uint)comEx.HResult;
                        LogHelper.WriteLogToFile(
                            $"通过 SlideShowWindow.View 获取当前页失败: {comEx.Message} (HR: 0x{hr:X8})，将回退到 PPT 管理器获取",
                            LogHelper.LogType.Warning);
                        currentSlide = 0;
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"通过 SlideShowWindow.View 获取当前页时发生异常，将回退到 PPT 管理器获取: {ex}",
                            LogHelper.LogType.Warning);
                        currentSlide = 0;
                    }
                }

                if (currentSlide <= 0)
                {
                    currentSlide = agentState?.SlideIndex ?? _pptManager?.GetCurrentSlideNumber() ?? 0;
                }

                if (DifferentShow(payload))
                {
                    OnPPTSlideShowBegin(payload);
                    return Task.CompletedTask;
                }
                totalSlides = agentState?.TotalSlides ?? _pptManager?.SlidesCount ?? 0;
                if (totalSlides > 0)
                {
                    _presentationSlideCountSnapshot = totalSlides;
                }

                if (currentSlide <= 0) return Task.CompletedTask;
                RememberQuickPanelOwners();
                if (agentState?.SlideIds?.Length > 0) _lastFlipWithSlideIds = agentState;
                var next = CurrentShowKey(currentSlide, wn, agentState);

                int previousPosition = _currentSlideShowPosition;
                _currentSlideShowPosition = currentSlide;
                ObserveShowPage(currentSlide, next);
                _pptUIManager?.UpdateCurrentSlideNumber(currentSlide, totalSlides);
                if (next == _canvasSlide)
                {
                    if (previousPosition != currentSlide) SaveShowCanvas(previousPosition);
                    return Task.CompletedTask;
                }

                // 事件入口已封送到 UI 线程。先按画布原有身份保存，再加载新页。
                if (_pendingSlideDecode != null && inkCanvas.Strokes.Count == 0)
                {
                    // 快速离开尚未解码的页，保存原有 ISF，不把临时空画布写回。
                    _pendingSlideDecode = null;
                    _archivePages[previousPosition] = _memoryStreams.Read(_canvasSlide);
                }
                else SaveShowCanvas(previousPosition);
                LeavePptUInkMedia(_canvasSlide);
                _canvasSlide = next;
                ClaimArchivePage(currentSlide);
                _singlePPTInkManager?.LockInkForSlide(currentSlide);
                loaded = LoadFlipInk(next);
                EnterPptUInkMedia(next);
                NotifyPluginSlideChanged(currentSlide);

                // 刷新智慧模式区域（翻页时视频控件可能变化）
                if (Settings.PowerPointSettings.EnableSmartMode)
                    Application.Current.Dispatcher.InvokeAsync(() => RefreshSmartModeRegions());

                // 转发PPT翻页事件到小白板（如果已打开且启用了联动）
                _miniWhiteboardWindow?.OnPPTSlideChangedExternal(currentSlide - 1);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理幻灯片切换事件失败: {ex}", LogHelper.LogType.Error);
            }
            return loaded;
        }

        #region 智慧模式：视频控件区域刷新与坐标转换

        /// <summary>
        /// 从 PPT Agent / COM 获取当前幻灯片的视频控件区域，缓存后用于鼠标进入/离开判断。
        /// </summary>
        private void RefreshSmartModeRegions()
        {
            try
            {
                if (!Settings.PowerPointSettings.EnableSmartMode)
                {
                    _smartModeRegions = null;
                    _smartModeSlideIndex = -1;
                    LogHelper.WriteLogToFile("[SmartMode] 功能未开启", LogHelper.LogType.Info);
                    return;
                }

                if (_pptManager is PPTAgentLinkManager agentManager)
                {
                    var response = agentManager.GetSmartRegions();
                    if (response?.Regions != null && response.Regions.Count > 0)
                    {
                        _smartModeRegions = response.Regions;
                        _smartModeSlideIndex = response.SlideIndex;
                        _smartModeSlideWidth = response.SlideWidth;
                        _smartModeSlideHeight = response.SlideHeight;
                        _smartModeSlideShowHwnd = new IntPtr(response.SlideShowWindowHandle);
                        LogHelper.WriteLogToFile($"[SmartMode] Agent 加载了 {_smartModeRegions.Count} 个区域, 第 {_smartModeSlideIndex} 页, Slide={_smartModeSlideWidth}x{_smartModeSlideHeight}磅", LogHelper.LogType.Info);
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("[SmartMode] Agent 返回空区域列表，回退 COM 直接获取（VSTO 未加载/无加载项）", LogHelper.LogType.Info);
                        _smartModeRegions = GetVideoRegionsViaCom();
                        _smartModeSlideIndex = _currentSlideShowPosition;
                        if (_smartModeRegions != null)
                            LogHelper.WriteLogToFile($"[SmartMode] COM 回退获取到 {_smartModeRegions.Count} 个区域", LogHelper.LogType.Info);
                    }
                }
                else
                {
                    // COM/ROT 模式：直接获取视频区域
                    _smartModeRegions = GetVideoRegionsViaCom();
                    _smartModeSlideIndex = _currentSlideShowPosition;
                    if (_smartModeRegions != null && _smartModeRegions.Count > 0)
                        LogHelper.WriteLogToFile($"[SmartMode] COM 获取到 {_smartModeRegions.Count} 个区域", LogHelper.LogType.Info);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[SmartMode] 刷新失败: {ex}", LogHelper.LogType.Warning);
                _smartModeRegions = null;
            }

            // 将磅值坐标转换为 WPF 窗口坐标（必须在 UI 线程执行）。
            if (Dispatcher.CheckAccess())
            {
                BuildSmartModeRects();
            }
            else
            {
                Application.Current.Dispatcher.InvokeAsync(() => BuildSmartModeRects());
            }
        }

        /// <summary>
        /// 通过 COM interop 直接从 PowerPoint 获取当前幻灯片的视频控件区域（适用于 COM/ROT 模式）。
        /// </summary>
        /// <remarks>
        /// 优先通过 _pptManager.PPTApplication 获取应用实例（ROT 模式下静态字段 pptApplication 为 null），
        /// 再通过活动演示文稿的 SlideShowWindow 定位当前幻灯片，避免依赖静态状态。
        /// </remarks>
        private List<SmartRegion> GetVideoRegionsViaCom()
        {
            Microsoft.Office.Interop.PowerPoint.Presentation pres = null;
            Microsoft.Office.Interop.PowerPoint.SlideShowWindow ssw = null;
            dynamic view = null;
            Microsoft.Office.Interop.PowerPoint.Slide slide = null;
            Microsoft.Office.Interop.PowerPoint.PageSetup pageSetup = null;
            Microsoft.Office.Interop.PowerPoint.Shapes shapes = null;
            try
            {
                // 优先使用管理器持有的 COM 实例（ROT 模式下静态字段 pptApplication 为 null）。
                object appObj = _pptManager?.PPTApplication ?? pptApplication;
                if (appObj == null)
                {
                    LogHelper.WriteLogToFile("[SmartMode] COM 获取失败: 未找到 PowerPoint 应用程序实例", LogHelper.LogType.Warning);
                    return null;
                }

                dynamic app = appObj;

                try { pres = app.ActivePresentation as Microsoft.Office.Interop.PowerPoint.Presentation; } catch { return null; }
                if (pres == null) return null;

                try { ssw = pres.SlideShowWindow; } catch { return null; }
                if (ssw == null) return null;

                try { view = ssw.View; } catch { return null; }
                if (view == null) return null;

                try { slide = view.Slide as Microsoft.Office.Interop.PowerPoint.Slide; } catch { return null; }
                if (slide == null) return null;

                pageSetup = pres.PageSetup;
                float slideWidth = pageSetup.SlideWidth;
                float slideHeight = pageSetup.SlideHeight;

                _smartModeSlideWidth = slideWidth;
                _smartModeSlideHeight = slideHeight;
                // 优先使用放映窗口自身的 HWND，避免 FindWindow 命中陈旧窗口
                try { _smartModeSlideShowHwnd = new IntPtr(ssw.HWND); } catch { _smartModeSlideShowHwnd = IntPtr.Zero; }
                if (_smartModeSlideShowHwnd == IntPtr.Zero)
                {
                    _smartModeSlideShowHwnd = FindActiveScreenClassWindow();
                }

                var regions = new List<SmartRegion>();
                shapes = slide.Shapes;
                int shapeCount = shapes.Count;
                for (int i = 1; i <= shapeCount; i++)
                {
                    Microsoft.Office.Interop.PowerPoint.Shape shape = null;
                    try
                    {
                        shape = shapes[i];
                        if (!IsVideoShape(shape)) continue;
                        regions.Add(new SmartRegion
                        {
                            X = shape.Left,
                            Y = shape.Top,
                            Width = shape.Width,
                            Height = shape.Height,
                            ShapeName = shape.Name,
                            MediaType = (int)shape.MediaType
                        });
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[SmartMode] 读取形状视频区域信息失败，该形状会被跳过: {ex.Message}", LogHelper.LogType.Info);
                    }
                    finally
                    {
                        PPTROTConnectionHelper.SafeReleaseComObject(shape);
                    }
                }
                return regions;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[SmartMode] COM 获取失败: {ex.Message}", LogHelper.LogType.Warning);
                return null;
            }
            finally
            {
                PPTROTConnectionHelper.SafeReleaseComObject(shapes);
                PPTROTConnectionHelper.SafeReleaseComObject(pageSetup);
                PPTROTConnectionHelper.SafeReleaseComObject(slide);
                PPTROTConnectionHelper.SafeReleaseComObject(view);
                PPTROTConnectionHelper.SafeReleaseComObject(ssw);
                PPTROTConnectionHelper.SafeReleaseComObject(pres);
            }
        }

        /// <summary>
        /// 枚举顶层 screenClass 窗口，返回当前可见且非最小化的放映窗口句柄。
        /// </summary>
        /// <remarks>
        /// FindWindow("screenClass", null) 会返回 Z 序最前的窗口，可能命中陈旧或已结束的放映；
        /// 此处枚举所有顶层窗口并校验可见性，挑选最合适的放映窗口。
        /// </remarks>
        private IntPtr FindActiveScreenClassWindow()
        {
            IntPtr best = IntPtr.Zero;
            try
            {
                PInvoke.EnumWindows((hWnd, lParam) =>
                {
                    if (hWnd == IntPtr.Zero) return true;
                    if (!PInvoke.IsWindowVisible(hWnd)) return true;
                    if (PInvoke.IsIconic(hWnd)) return true;

                    Span<char> classBuffer = stackalloc char[256];
                    int classLength = PInvoke.GetClassName(hWnd, classBuffer);
                    if (classLength == 0) return true;
                    if (!string.Equals(classBuffer.Slice(0, classLength).ToString(), PowerPointSlideShowWindowClassName, StringComparison.Ordinal)) return true;

                    best = hWnd;
                    return false; // 停止枚举
                }, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[SmartMode] 枚举放映窗口失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            return best;
        }

        /// <summary>
        /// 判断一个 Shape 是否为视频控件（仅识别视频，排除纯音频与普通 ActiveX 控件）。
        /// </summary>
        /// <remarks>
        /// PpMediaType（.NET PIA）取值：ppMediaTypeMovie = 3（视频）、ppMediaTypeSound = 2（音频）、
        /// ppMediaTypeOther = 1、ppMediaTypeMixed = -2；旧代码误用 14 判等导致嵌入式视频分支永不命中。
        /// </remarks>
        private static bool IsVideoShape(Microsoft.Office.Interop.PowerPoint.Shape shape)
        {
            try
            {
                // msoWebVideo = 26：在线视频（YouTube 等），本身就是视频控件
                if (shape.Type == Microsoft.Office.Core.MsoShapeType.msoWebVideo)
                    return true;

                // msoMedia = 16：多媒体形状，用 MediaType 区分视频/音频
                if (shape.Type == Microsoft.Office.Core.MsoShapeType.msoMedia)
                {
                    try
                    {
                        int mediaType = (int)(object)shape.MediaType;
                        // ppMediaTypeMovie = 3（视频）；raw 15 为旧版 Flash（ppMediaTypeFlash），亦属视频类
                        return mediaType == 3 || mediaType == 15;
                    }
                    catch
                    {
                        // MediaType 读取失败时保守放行（保持原行为）
                        return true;
                    }
                }

                // msoOLEControlObject = 12：ActiveX 控件，仅当确认为媒体播放器时才视为视频
                if (shape.Type == Microsoft.Office.Core.MsoShapeType.msoOLEControlObject)
                {
                    try
                    {
                        string progId = shape.OLEFormat?.ProgID ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(progId))
                        {
                            progId = progId.ToUpperInvariant();
                            // Windows Media Player / VLC / Flash / RealPlayer 等媒体播放器控件
                            if (progId.StartsWith("WMPlayer.", StringComparison.Ordinal) ||
                                progId.StartsWith("VideoLAN.", StringComparison.Ordinal) ||
                                progId.StartsWith("ShockwaveFlash.", StringComparison.Ordinal) ||
                                progId.StartsWith("RealPlayer.", StringComparison.Ordinal) ||
                                progId.StartsWith("RealMedia.", StringComparison.Ordinal))
                                return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[SmartMode] 读取 OLE 控件 ProgID 失败，将按非视频处理: {ex.Message}", LogHelper.LogType.Info);
                    }
                    // 无法确认是否为媒体播放器时，不视为视频，避免把普通 ActiveX 控件误判为视频
                    return false;
                }

                // msoEmbeddedOLEObject = 7：嵌入式 OLE，旧版视频格式，MediaType 必须为 ppMediaTypeMovie = 3
                if (shape.Type == Microsoft.Office.Core.MsoShapeType.msoEmbeddedOLEObject)
                {
                    try
                    {
                        if ((int)(object)shape.MediaType == 3)  // ppMediaTypeMovie
                            return true;
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[SmartMode] 读取嵌入式 OLE 形状 MediaType 失败: {ex.Message}", LogHelper.LogType.Info);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[SmartMode] 判定形状是否为视频时发生异常: {ex.Message}", LogHelper.LogType.Info);
            }
            return false;
        }

        #endregion

        /// <summary>
        /// 处理 PowerPoint 幻灯片放映结束时的清理与界面恢复，包括保存当前幻灯片墨迹、重置墨迹管理器状态、恢复主题与工具栏显示，并根据配置折叠或展示浮动工具栏等 UI 调整。
        /// </summary>
        /// <param name="pres">触发结束事件的 PowerPoint 演示文稿（Presentation）实例，用于保存墨迹并尝试读取放映时的当前页码。</param>
        private void OnPPTSlideShowEnd(object payload)
            => _ = RequestPowerPointPresentationEndAsync(
                payload,
                PptPresentationEndReason.SlideShowEnd);

        private async Task FinalizePowerPointPresentationCoreAsync(
            object payload,
            PptPresentationEndReason reason)
        {
            var pres = payload as Presentation;
            var agentState = payload as PPTState;
            try
            {
                if (DifferentShow(payload)) return;
                int endingShow = _showGeneration;
                // 获取当前播放页码，优先使用跟踪的页码，否则尝试从PPT管理器获取
                int currentPage = _currentSlideShowPosition;
                if (currentPage <= 0)
                {
                    try
                    {
                        currentPage = _pptManager?.GetCurrentSlideNumber() ?? 0;
                    }
                    catch
                    {
                        // 如果无法获取，尝试从演示文稿的SlideShowWindow获取
                        try
                        {
                            if (pres != null && pres.SlideShowWindow != null && pres.SlideShowWindow.View != null)
                            {
                                currentPage = pres.SlideShowWindow.View.CurrentShowPosition;
                            }
                        }
                        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    }
                }

                if (currentPage > 0 && inkCanvas?.Strokes != null &&
                    (currentMode == 0 || ResolveStrokeSaveFormat(Settings.Automation) != StrokeSaveFormat.UInk))
                    SaveShowCanvas(currentPage);

                string presentationNameForSave = !string.IsNullOrEmpty(agentState?.PresentationName)
                    ? agentState.PresentationName
                    : !string.IsNullOrEmpty(_presentationNameSnapshot)
                        ? _presentationNameSnapshot
                        : _pptManager?.GetPresentationName();
                string presentationFullNameForSave = !string.IsNullOrEmpty(agentState?.PresentationFullName)
                    ? agentState.PresentationFullName
                    : _presentationFullNameSnapshot;
                int totalSlidesForSave = agentState?.TotalSlides > 0
                    ? agentState.TotalSlides
                    : _presentationSlideCountSnapshot > 0
                        ? _presentationSlideCountSnapshot
                        : _pptManager?.SlidesCount ?? 0;

                if (string.IsNullOrEmpty(presentationNameForSave) && pres != null)
                {
                    try
                    {
                        presentationNameForSave = pres.Name;
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"读取放映结束演示文稿名称失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }

                if (totalSlidesForSave <= 0 && pres != null)
                {
                    try
                    {
                        totalSlidesForSave = pres.Slides.Count;
                    }
                    catch (COMException comEx)
                    {
                        var hr = (uint)comEx.HResult;
                        if (hr != 0x80048240 && hr != 0x80010108 && hr != 0x800706BA && hr != 0x800706BE)
                            LogHelper.WriteLogToFile($"读取放映结束总页数失败: {comEx.Message}", LogHelper.LogType.Warning);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"读取放映结束总页数失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }

                if (currentPage > 0 && Settings.PowerPointSettings.IsNotifyPreviousPage && !string.IsNullOrEmpty(presentationNameForSave) && totalSlidesForSave > 0)
                {
                    try
                    {
                        string folderPathForPosition = GetPresentationStrokeFolderPath(pres, presentationNameForSave, totalSlidesForSave, presentationFullNameForSave);
                        if (!Directory.Exists(folderPathForPosition))
                            Directory.CreateDirectory(folderPathForPosition);
                        File.WriteAllText(Path.Combine(folderPathForPosition, "Position"), currentPage.ToString());
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"保存上次播放位置失败: {ex}", LogHelper.LogType.Warning);
                    }
                }

                Task archiveWrite = Task.CompletedTask;
                if (Settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint && !string.IsNullOrEmpty(presentationNameForSave) && totalSlidesForSave > 0)
                {
                    string folderPathForSave = GetPresentationStrokeFolderPath(pres, presentationNameForSave, totalSlidesForSave, presentationFullNameForSave);
                    archiveWrite = SavePptShowArchiveAsync(folderPathForSave, totalSlidesForSave, pres, agentState);
                }

                ResetPPTEnhancedPreviewCache();
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (endingShow == _showGeneration) CollapseAllPPTNavBarPreviews();
                });

                if (endingShow != _showGeneration) return;

                // 形态收敛（折叠/展开）统一交给状态机 helper；这里只描述目标形态，位置由清理段尾部统一落地。
                await SettleFloatingBarAfterPPTSlideShowAsync(applyFinalPosition: false);

                if (endingShow != _showGeneration) return;
                NotifyPluginSlideShowStateChanged(false);

                // 清除智慧模式区域
                _smartModeRegions = null;
                _smartModeSlideIndex = -1;

                // 清除WPF坐标映射和定时器
                _mediaPassthroughRects?.Clear();
                StopMediaPassthroughTimer();
                _isMediaRegionMouseMode = false;

                await archiveWrite;
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        if (endingShow != _showGeneration) return;
                        _showGeneration++;
                        ResetShowMaps();
                        _memoryStreams.Clear();
                        ResetPptUInkPages();
                        // 更新UI状态
                        _pptUIManager?.UpdateSlideShowStatus(false);
                        _pptUIManager?.UpdateSidebarExitButtons(false);

                        // 隐藏浮动栏退出PPT按钮
                        HideFloatingBarExitPPTBtn();

                        _pptUIManager?.SetMainPanelMargin(new Thickness(10, 10, 10, 55));
                        // 透明度及菜单透明度已由 SettleFloatingBarAfterPPTSlideShowAsync 统一恢复。

                        if (currentMode != 0)
                        {
                            CloseWhiteboardImmediately();
                            currentMode = 0;
                            AutomationBootstrap.Monitor?.NotifyInternalStateChanged();
                        }

                        // 菜单透明度要在 currentMode 复位后应用，避免继续选中 PPT 专用透明度。
                        ApplyFloatingBarMenuOpacity();
                        SyncPdfPageSidebarWithCanvas();

                        ClearStrokes(true);
                        // 清空备份历史记录，防止退出白板时恢复已结束PPT的墨迹
                        // 注意：这里只清空索引0的备份，不影响白板页面的墨迹（索引1及以上）
                        TimeMachineHistories[0] = null;

                        // 重置墨迹管理器的锁定状态，防止下次放映时墨迹显示错误
                        ResetInkManagerLockState();

                        // 退出PPT模式时恢复手势面板和手势按钮的显示状态
                        UpdateToolbarComponentVisibility();

                        // 注意：快捷调色盘的可见性现在完全由工具栏规则集管理
                        // 不需要手动设置，UpdateToolbarComponentVisibility 会处理好

                        if (GridTransparencyFakeBackground.Background != Brushes.Transparent)
                            BtnHideInkCanvas_Click(null, null);
                        SetCurrentToolMode(InkCanvasEditingMode.None);

                        UpdateCurrentToolMode("cursor");
                        SetFloatingBarHighlightPosition("cursor");

                        CheckMainWindowVisibility();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"处理幻灯片放映结束UI更新失败: {ex}", LogHelper.LogType.Error);
                    }
                });

                // 退出时窗口要 MoveWindow 回工作区（PPTUIManager 排在 ApplicationIdle），
                // 可见性由 UpdateSlideShowStatus 排在 Normal。这里只等一个 ApplicationIdle 空操作：
                // 同优先级 FIFO 保证窗口几何与布局都已定型，随后按折叠标志落位才是真正的最终位置。
                // 不要用固定延时去猜“多久算稳定”——猜短了会拿旧窗口尺寸居中，猜长了就是白等。
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_showGeneration == endingShow + 1 && _canvasSlide == default) ApplyFloatingBarFinalPosition();
                },
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"处理幻灯片放映结束事件失败 ({reason}): {ex}",
                    LogHelper.LogType.Error);
            }
        }
        #endregion

        #region Helper Methods
        /// <summary>
        /// 处理演示文稿打开时的导航逻辑：根据设置决定跳转到首页或显示上次播放页通知。
        /// </summary>
        /// <param name="pres">当前打开的 PowerPoint 演示文稿（Presentation）实例。</param>
        /// <remarks>
        /// 操作包括：
        /// 1. 如果设置了总是跳转到首页，则尝试导航到第1页
        /// 2. 否则，如果设置了显示上次播放页通知，则显示上次播放页通知
        /// 异常会被捕获并记录为错误日志，确保方法执行不会中断。
        /// </remarks>
        private void HandlePresentationOpenNavigation(Presentation pres, PPTState agentState = null)
        {
            try
            {
                if (Settings.PowerPointSettings.IsAlwaysGoToFirstPageOnReenter)
                {
                    _pptManager?.TryNavigateToSlide(1);
                    if (Settings.PowerPointSettings.SkipAnimationsWhenGoNext) ExceptionHandler.TryExecute(() => this.Activate(), "激活主窗口失败（PPT 重入首页时）");
                }
                else if (Settings.PowerPointSettings.IsNotifyPreviousPage)
                {
                    ShowPreviousPageNotification(pres, agentState);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"处理演示文稿导航失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 显示上次播放页通知：检查演示文稿的上次播放位置并显示跳转提示。
        /// </summary>
        /// <param name="pres">当前打开的 PowerPoint 演示文稿（Presentation）实例。</param>
        /// <remarks>
        /// 操作包括：
        /// 1. 检查演示文稿是否为null
        /// 2. 获取演示文稿路径并计算文件哈希值
        /// 3. 构建保存位置文件夹路径和位置文件路径
        /// 4. 检查位置文件是否存在
        /// 5. 尝试解析位置文件中的页码
        /// 6. 如果解析成功且页码大于0，则保存上次播放页码并显示跳转提示窗口
        /// 异常会被捕获并记录为错误日志，确保方法执行不会中断。
        private async Task<bool> ShowInlineYesNoDialog(string title, string content)
        {
            var result = await MessageBoxHelper.ShowAsync(this, content, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            return result == MessageBoxResult.Yes;
        }

        private void HideInlineDialog()
        {
            if (InlineDialogRoot != null)
            {
                InlineDialogRoot.Visibility = Visibility.Collapsed;
            }
        }

        private void InlineDialogPrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            HideInlineDialog();
        }

        private void InlineDialogSecondaryButton_Click(object sender, RoutedEventArgs e)
        {
            HideInlineDialog();
        }

        private async void ShowPreviousPageNotification(Presentation pres, PPTState agentState = null)
        {
            try
            {
                var presentationName = agentState?.PresentationName ?? pres?.Name ?? _pptManager?.GetPresentationName();
                var presentationFullName = agentState?.PresentationFullName;
                var totalSlides = agentState?.TotalSlides ?? _pptManager?.SlidesCount ?? 0;
                if (pres != null && totalSlides <= 0)
                    totalSlides = pres.Slides.Count;
                if (string.IsNullOrEmpty(presentationName) || totalSlides <= 0) return;

                var folderPath = GetPresentationStrokeFolderPath(pres, presentationName, totalSlides, presentationFullName);
                var positionFile = Path.Combine(folderPath, "Position");

                if (!File.Exists(positionFile)) return;

                if (int.TryParse(File.ReadAllText(positionFile), out var page) && page > 0)
                {
                    _lastPlaybackPage = page;
                    var result = await ShowInlineYesNoDialog("Ink Canvas For Class CE", string.Format(Properties.PPTStrings.PPT_RememberLastPage_Prompt, page));
                    if (result)
                    {
                        try
                        {
                            if (_pptManager?.TryNavigateToSlide(page) == true)
                            {
                                if (Settings.PowerPointSettings.SkipAnimationsWhenGoNext) ExceptionHandler.TryExecute(() => this.Activate(), "激活主窗口失败（PPT 翻页时）");
                            }
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"跳转到第{page}页失败: {ex}", LogHelper.LogType.Error);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"显示上次播放页通知失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 检查并通知隐藏幻灯片：扫描演示文稿中的所有幻灯片，检测隐藏幻灯片并显示取消隐藏的提示。
        /// </summary>
        /// <param name="pres">要检查的 PowerPoint 演示文稿（Presentation）实例。</param>
        /// <remarks>
        /// 操作包括：
        /// 1. 检查演示文稿及其幻灯片集合是否为null
        /// 2. 遍历所有幻灯片，检测是否存在隐藏的幻灯片
        /// 3. 如果存在隐藏幻灯片且未显示过恢复隐藏幻灯片窗口，则显示确认窗口
        /// 4. 如果用户确认，则取消所有幻灯片的隐藏状态
        /// 5. 无论用户选择如何，都会重置IsShowingRestoreHiddenSlidesWindow标志
        /// 异常会被捕获并记录为错误日志，确保方法执行不会中断。
        /// </remarks>
        private async void CheckAndNotifyHiddenSlides(Presentation pres, PPTState agentState = null)
        {
            try
            {
                bool hasHiddenSlides = agentState?.HasHiddenSlides == true;
                if (!hasHiddenSlides && pres != null)
                {
                    Slides slides = null;
                    try
                    {
                        slides = pres.Slides;
                        int count = slides?.Count ?? 0;
                        for (int i = 1; i <= count; i++)
                        {
                            Slide slide = null;
                            SlideShowTransition transition = null;
                            try
                            {
                                slide = slides[i];
                                transition = slide.SlideShowTransition;
                                if (transition.Hidden == MsoTriState.msoTrue)
                                {
                                    hasHiddenSlides = true;
                                    break;
                                }
                            }
                            finally
                            {
                                PPTROTConnectionHelper.SafeReleaseComObject(transition);
                                PPTROTConnectionHelper.SafeReleaseComObject(slide);
                            }
                        }
                    }
                    finally
                    {
                        PPTROTConnectionHelper.SafeReleaseComObject(slides);
                    }
                }

                if (hasHiddenSlides && !IsShowingRestoreHiddenSlidesWindow)
                {
                    IsShowingRestoreHiddenSlidesWindow = true;
                    var result = await ShowInlineYesNoDialog("Ink Canvas For Class CE", Properties.PPTStrings.PPT_HiddenSlides_Detected);
                    if (result)
                    {
                        try
                        {
                            if (pres != null)
                            {
                                Slides slides = null;
                                try
                                {
                                    slides = pres.Slides;
                                    int count = slides?.Count ?? 0;
                                    for (int i = 1; i <= count; i++)
                                    {
                                        Slide slide = null;
                                        SlideShowTransition transition = null;
                                        try
                                        {
                                            slide = slides[i];
                                            transition = slide.SlideShowTransition;
                                            if (transition.Hidden == MsoTriState.msoTrue)
                                                transition.Hidden = MsoTriState.msoFalse;
                                        }
                                        finally
                                        {
                                            PPTROTConnectionHelper.SafeReleaseComObject(transition);
                                            PPTROTConnectionHelper.SafeReleaseComObject(slide);
                                        }
                                    }
                                }
                                finally
                                {
                                    PPTROTConnectionHelper.SafeReleaseComObject(slides);
                                }
                            }
                            else if (_pptManager is PPTAgentLinkManager agentManager)
                            {
                                agentManager.TryUnhideHiddenSlides();
                            }
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"取消隐藏幻灯片失败: {ex}", LogHelper.LogType.Error);
                        }
                        finally
                        {
                            IsShowingRestoreHiddenSlidesWindow = false;
                        }
                    }
                    else
                    {
                        IsShowingRestoreHiddenSlidesWindow = false;
                    }
                }
            }
            catch (Exception ex)
            {
                IsShowingRestoreHiddenSlidesWindow = false;
                LogHelper.WriteLogToFile($"检查隐藏幻灯片失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 检查并通知自动播放设置：扫描演示文稿中的所有幻灯片，检测自动播放或排练计时设置并显示取消提示。
        /// </summary>
        /// <param name="pres">要检查的 PowerPoint 演示文稿（Presentation）实例。</param>
        /// <remarks>
        /// 操作包括：
        /// 1. 检查是否正在显示PPT放映结束按钮，如果是则直接返回
        /// 2. 检查演示文稿及其幻灯片集合是否为null
        /// 3. 遍历所有幻灯片，检测是否存在自动播放或排练计时设置
        /// 4. 如果存在自动播放设置且未显示过自动播放提示窗口，则显示确认窗口
        /// 5. 如果用户确认，则将演示文稿的放映设置设置为手动播放模式
        /// 6. 无论用户选择如何，都会重置IsShowingAutoplaySlidesWindow标志
        /// 异常会被捕获并记录为错误日志，确保方法执行不会中断。
        /// </remarks>
        private async void CheckAndNotifyAutoPlaySettings(Presentation pres, PPTState agentState = null)
        {
            try
            {
                if (IsInPPTPresentationMode) return;

                bool hasSlideTimings = agentState?.HasAutoPlayTimings == true;
                if (!hasSlideTimings && pres != null)
                {
                    Slides slides = null;
                    try
                    {
                        slides = pres.Slides;
                        int count = slides?.Count ?? 0;
                        for (int i = 1; i <= count; i++)
                        {
                            Slide slide = null;
                            SlideShowTransition transition = null;
                            try
                            {
                                slide = slides[i];
                                transition = slide.SlideShowTransition;
                                if (transition.AdvanceOnTime == MsoTriState.msoTrue &&
                                    transition.AdvanceTime > 0)
                                {
                                    hasSlideTimings = true;
                                    break;
                                }
                            }
                            finally
                            {
                                PPTROTConnectionHelper.SafeReleaseComObject(transition);
                                PPTROTConnectionHelper.SafeReleaseComObject(slide);
                            }
                        }
                    }
                    finally
                    {
                        PPTROTConnectionHelper.SafeReleaseComObject(slides);
                    }
                }

                if (hasSlideTimings && !IsShowingAutoplaySlidesWindow)
                {
                    IsShowingAutoplaySlidesWindow = true;
                    var result = await ShowInlineYesNoDialog("Ink Canvas For Class CE", Properties.PPTStrings.PPT_AutoPlay_Detected);
                    if (result)
                    {
                        try
                        {
                            if (pres != null)
                            {
                                SlideShowSettings settings = null;
                                try
                                {
                                    settings = pres.SlideShowSettings;
                                    settings.AdvanceMode = PpSlideShowAdvanceMode.ppSlideShowManualAdvance;
                                }
                                finally
                                {
                                    PPTROTConnectionHelper.SafeReleaseComObject(settings);
                                }
                            }
                            else if (_pptManager is PPTAgentLinkManager agentManager)
                            {
                                agentManager.TryDisableAutoPlayTimings();
                            }
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"设置手动播放模式失败: {ex}", LogHelper.LogType.Error);
                        }
                        finally
                        {
                            IsShowingAutoplaySlidesWindow = false;
                        }
                    }
                    else
                    {
                        IsShowingAutoplaySlidesWindow = false;
                    }
                }
            }
            catch (Exception ex)
            {
                IsShowingAutoplaySlidesWindow = false;
                LogHelper.WriteLogToFile($"检查自动播放设置失败: {ex}", LogHelper.LogType.Error);
            }
        }

        private async Task LoadFlipInk(PptPageKey key)
        {
            ClearStrokes(true);
            timeMachine.ClearStrokeHistory();
            byte[] bytes = _memoryStreams.Read(key);
            if (bytes == null || bytes.Length == 0) return;
            int generation = _showGeneration;
            var dispatcher = inkCanvas.Dispatcher;
            var decode = _pendingSlideDecode = Task.Run(() => PptSlideStorage.Decode(bytes));
            try { await decode.ConfigureAwait(false); }
            catch (Exception) { /* 在 UI 提交处处理解码错误。 */ }
            await dispatcher.InvokeAsync(() =>
            {
                if (_pendingSlideDecode == decode && generation == _showGeneration && _canvasSlide == key)
                    FinishSlideDecode();
            });
        }

        private void FinishSlideDecode()
        {
            var decode = _pendingSlideDecode;
            if (decode == null) return;
            _pendingSlideDecode = null;
            try { inkCanvas.Strokes.Add(decode.GetAwaiter().GetResult()); }
            catch (Exception ex) { LogHelper.WriteLogToFile($"加载翻页墨迹失败: {ex}", LogHelper.LogType.Warning); }
        }

        /// <summary>
        /// 加载当前幻灯片的墨迹：清空画布和历史记录，然后加载指定幻灯片的墨迹。
        /// </summary>
        /// <param name="slideIndex">要加载墨迹的幻灯片索引。</param>
        /// <remarks>
        /// 操作包括：
        /// 1. 清空画布上的所有墨迹
        /// 2. 清空时间机器的墨迹历史记录
        /// 3. 从墨迹管理器加载指定幻灯片的墨迹
        /// 4. 如果加载到墨迹且墨迹集合不为空，则将墨迹添加到画布
        /// 异常会被捕获并记录为错误日志，确保方法执行不会中断。
        /// </remarks>
        private void LoadCurrentSlideInk(int slideIndex)
        {
            try
            {
                _pendingSlideDecode = null;
                ClearStrokes(true);
                timeMachine.ClearStrokeHistory();

                inkCanvas.Strokes.Add(PptSlideStorage.Decode(_memoryStreams.Read(_canvasSlide)));
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"加载当前页墨迹失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 重置墨迹管理器的锁定状态，防止墨迹显示错误
        /// </summary>
        private void ResetInkManagerLockState()
        {
            try
            {
                _singlePPTInkManager?.ResetLockState();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"重置墨迹管理器锁定状态失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 重置PPT相关的状态变量，当PPT自动收纳设置变更时调用
        /// </summary>
        /// <remarks>
        /// 将与 PowerPoint 播放和状态追踪相关的内部字段重置为初始默认值。
        /// 具体重置的字段包括：
        /// 1. 放映结束请求标志（由统一生命周期状态机维护）
        /// 2. 上次播放页码（_lastPlaybackPage）
        /// 3. 导航标志（_shouldNavigateToLastPage）
        /// 4. 当前放映位置（_currentSlideShowPosition）
        /// 5. 滑动切换处理状态（_isProcessingSlideSwitch）
        /// 
        /// 该方法在执行过程中会：
        /// - 使用线程安全的方式重置滑动切换处理状态
        /// - 成功时记录追踪日志
        /// - 发生异常时记录错误日志并继续执行
        /// </remarks>
        public void ResetPPTStateVariables()
        {
            try
            {
                _pptPresentationEndRequested = false;

                // 重置上次播放位置相关字段
                _lastPlaybackPage = 0;
                _shouldNavigateToLastPage = false;

                // 重置当前播放页码跟踪
                _currentSlideShowPosition = 0;
                _showGeneration++;
                ResetShowMaps();
                ResetPptUInkPages();
                _memoryStreams.Clear();

                LogHelper.WriteLogToFile("PPT状态变量已重置", LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"重置PPT状态变量失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        #endregion

        /// <summary>
        /// 处理PowerPoint增强功能开关的切换事件
        /// </summary>
        /// <param name="sender">事件的来源对象</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 当PowerPoint增强功能被启用时：
        /// 1. 禁用WPS支持
        /// 2. 更新PPT管理器的WPS支持设置
        /// 3. 启动PowerPoint进程守护
        /// 当PowerPoint增强功能被禁用时：
        /// 1. 停止PowerPoint进程守护
        /// 无论开关状态如何变化，都会保存设置到文件
        /// </remarks>
        private void ToggleSwitchPowerPointEnhancement_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded) return;

            var toggle = sender as System.Windows.Controls.Primitives.ToggleButton;
            if (toggle != null)
                Settings.PowerPointSettings.EnablePowerPointEnhancement = toggle.IsChecked == true;

            if (Settings.PowerPointSettings.EnablePowerPointEnhancement)
            {
                Settings.PowerPointSettings.IsSupportWPS = false;

                if (_pptManager != null)
                {
                    _pptManager.IsSupportWPS = false;
                }
            }

            SaveSettingsToFile();

            if (Settings.PowerPointSettings.EnablePowerPointEnhancement)
            {
                StartPowerPointProcessMonitoring();
            }
            else
            {
                StopPowerPointProcessMonitoring();
            }
        }

        /// <summary>
        /// 处理WPS支持开关的切换事件
        /// </summary>
        /// <param name="sender">事件的来源对象</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 当WPS支持被启用时：
        /// 1. 如果PowerPoint支持未启用，则启用PowerPoint支持
        /// 2. 启动PPT监控
        /// 3. 如果PowerPoint增强功能已启用，则禁用它并停止PowerPoint进程守护
        /// 无论开关状态如何变化，都会：
        /// 1. 更新PPT管理器的WPS支持设置
        /// 2. 保存设置到文件
        /// </remarks>
        private void ToggleSwitchSupportWPS_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded) return;

            var toggle = sender as System.Windows.Controls.Primitives.ToggleButton;
            if (toggle != null)
                Settings.PowerPointSettings.IsSupportWPS = toggle.IsChecked == true;

            if (Settings.PowerPointSettings.IsSupportWPS)
            {
                if (!Settings.PowerPointSettings.PowerPointSupport)
                {
                    Settings.PowerPointSettings.PowerPointSupport = true;

                    if (_pptManager == null)
                    {
                        InitializePPTManagers();
                    }
                    StartPPTMonitoring();
                }

                if (Settings.PowerPointSettings.EnablePowerPointEnhancement)
                {
                    Settings.PowerPointSettings.EnablePowerPointEnhancement = false;
                    StopPowerPointProcessMonitoring();
                }
            }

            if (_pptManager != null)
            {
                _pptManager.IsSupportWPS = Settings.PowerPointSettings.IsSupportWPS;
                _pptManager.SkipAnimationsWhenNavigating = Settings.PowerPointSettings.SkipAnimationsWhenGoNext;
            }

            SaveSettingsToFile();
        }

        private void ToggleSwitchSkipAnimationsWhenGoNext_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded) return;

            var toggle = sender as System.Windows.Controls.Primitives.ToggleButton;
            if (toggle != null)
                Settings.PowerPointSettings.SkipAnimationsWhenGoNext = toggle.IsChecked == true;

            if (_pptManager != null)
            {
                _pptManager.SkipAnimationsWhenNavigating = Settings.PowerPointSettings.SkipAnimationsWhenGoNext;
            }

            SaveSettingsToFile();
        }

        /// <summary>
        /// 获取当前是否启用了WPS支持
        /// </summary>
        /// <value>如果启用了WPS支持，则为true；否则为false</value>
        private static bool isWPSSupportOn => Settings.PowerPointSettings.IsSupportWPS;

        /// <summary>
        /// 指示是否正在显示恢复隐藏幻灯片的窗口
        /// </summary>
        public static bool IsShowingRestoreHiddenSlidesWindow;

        /// <summary>
        /// 指示是否正在显示自动播放提示窗口
        /// </summary>
        private static bool IsShowingAutoplaySlidesWindow;

        /// <summary>
        /// 处理“上一页”按钮的点击操作：在满足自动保存条件时保存当前幻灯片截图并尝试切换到上一张幻灯片；在切换失败或发生异常时记录日志并更新连接状态。
        /// </summary>
        /// <param name="sender">事件的来源对象（通常是触发按钮）。</param>
        /// <param name="e">路由事件参数。</param>
        private void BtnPPTSlidesUp_Click(object sender, RoutedEventArgs e)
        {
            // 外部演示源（插件把自己的文档接入放映模式）优先接管翻页，
            // 此时不存在 PPT COM 会话，不能走下面的 STA COM 路径。
            if (TryRouteNavigationToPresentationSource(Plugins.PresentationNavigation.Previous)) return;

            int strokeCount = inkCanvas?.Strokes?.Count ?? 0;
            bool needScreenshot = strokeCount > Settings.Automation.MinimumAutomationStrokeNumber &&
                Settings.PowerPointSettings.IsAutoSaveScreenShotInPowerPoint;

            if (needScreenshot)
            {
                var currentSlide = _pptManager?.GetCurrentSlideNumber() ?? 0;
                if (currentSlide > 0)
                {
                    var presentationName = _pptManager?.GetPresentationName() ?? "";
                    CaptureAndEnqueueScreenshotSave(true, $"{presentationName}/{currentSlide}");
                }
            }

            // 改用 STA worker 跑 COM 翻页：Task.Run 跑到 MTA 线程池会触发 RPC_E_WRONG_THREAD，
            // COM 模式 PPTManager.TryNavigatePrevious 直接调 SlideShowWindows.View.Next()，
            // 跨单元封送在 PPT 忙于播放动画时超时或掉线。RunOnStaAsync 在文件内已定义。
            RunOnStaAsync(() =>
            {
                try
                {
                    return _pptManager?.TryNavigatePrevious() ?? false;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"PPT上一页操作异常: {ex}", LogHelper.LogType.Error);
                    return false;
                }
            }).ContinueWith(t =>
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    // IsFaulted 由前面的 if 单独处理；剩余两种终态中 RanToCompletion 才允许读 Result，
                    // Canceled 直接走"切换失败"分支，避免 t.Result 再次抛 OperationCanceledException。
                    if (t.IsFaulted) { _pptUIManager?.UpdateConnectionStatus(false); return; }
                    if (t.IsCompletedSuccessfully && t.Result)
                    {
                        if (Settings.PowerPointSettings.SkipAnimationsWhenGoNext) ExceptionHandler.TryExecute(() => this.Activate(), "激活主窗口失败（PPT 上一页时）");
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("切换到上一页失败", LogHelper.LogType.Warning);
                        _pptUIManager?.UpdateConnectionStatus(false);
                    }
                }));
            });
        }

        /// <summary>
        /// 处理“下一页”按钮点击：在满足自动保存条件时保存当前幻灯片的截图并尝试切换到下一张幻灯片。
        /// </summary>
        /// <remarks>
        /// 如果切换操作失败或发生异常，会写入日志并将 PPT 连接状态更新为断开。
        /// </remarks>
        private void BtnPPTSlidesDown_Click(object sender, RoutedEventArgs e)
        {
            // 外部演示源优先接管翻页，理由同 BtnPPTSlidesUp_Click。
            if (TryRouteNavigationToPresentationSource(Plugins.PresentationNavigation.Next)) return;

            int strokeCount = inkCanvas?.Strokes?.Count ?? 0;
            bool needScreenshot = strokeCount > Settings.Automation.MinimumAutomationStrokeNumber &&
                Settings.PowerPointSettings.IsAutoSaveScreenShotInPowerPoint;

            if (needScreenshot)
            {
                var currentSlide = _pptManager?.GetCurrentSlideNumber() ?? 0;
                if (currentSlide > 0)
                {
                    var presentationName = _pptManager?.GetPresentationName() ?? "";
                    CaptureAndEnqueueScreenshotSave(true, $"{presentationName}/{currentSlide}");
                }
            }

            // 同 BtnPPTSlidesUp_Click：用 STA worker 跑 COM 翻页，避免 MTA RPC_E_WRONG_THREAD。
            RunOnStaAsync(() =>
            {
                try
                {
                    return _pptManager?.TryNavigateNext() ?? false;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"PPT下一页操作异常: {ex}", LogHelper.LogType.Error);
                    return false;
                }
            }).ContinueWith(t =>
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    // IsFaulted 由前面的 if 单独处理；Canceled 走"切换失败"分支，
                    // 只有 RanToCompletion 才允许读 t.Result。
                    if (t.IsFaulted) { _pptUIManager?.UpdateConnectionStatus(false); return; }
                    if (t.IsCompletedSuccessfully && t.Result)
                    {
                        if (Settings.PowerPointSettings.SkipAnimationsWhenGoNext) ExceptionHandler.TryExecute(() => this.Activate(), "激活主窗口失败（PPT 下一页时）");
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("切换到下一页失败", LogHelper.LogType.Warning);
                        _pptUIManager?.UpdateConnectionStatus(false);
                    }
                }));
            });
        }

        /// <summary>
        /// 处理PPT导航按钮的鼠标按下事件
        /// </summary>
        /// <param name="sender">事件的来源对象</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 该方法在用户按下PPT导航按钮时执行以下操作：
        /// 1. 记录按下的按钮对象
        /// 2. 检查是否启用了PPT按钮页码点击功能
        /// 3. 根据按下的按钮设置相应的反馈边框透明度
        /// </remarks>
        private void PPTNavigationBtn_MouseDown(object sender, MouseButtonEventArgs e) { }
        private void PPTNavigationBtn_MouseLeave(object sender, MouseEventArgs e) { }
        private void PPTNavigationBtn_MouseUp(object sender, MouseButtonEventArgs e) { }

        /// <summary>由 PPTNavBar 控件 PageClick 事件触发的页码点击逻辑。</summary>
        private async Task OnPPTNavBarPageClickAsync(Controls.PPTNavBar bar)
        {
            if (!Settings.PowerPointSettings.EnablePPTButtonPageClickable) return;

            // 外部演示源没有幻灯片导航对话框，也没有缩略图来源；
            // 未显式允许时直接忽略点击，避免走下面依赖 PPT COM 的分支。
            if (_presentationSourceService?.IsActive == true)
            {
                if (_presentationSourceService.IsPageNumberClickDisabled()) return;
                LogHelper.WriteLogToFile("外部演示源允许页码点击，但宿主未提供跳页 UI，已忽略。",
                    LogHelper.LogType.Info);
                return;
            }

            if (_pptManager?.IsConnected != true || _pptManager?.IsInSlideShow != true)
            {
                LogHelper.WriteLogToFile("PPT未连接或未在放映状态，无法执行页码点击操作", LogHelper.LogType.Warning);
                return;
            }

            try
            {
                GridTransparencyFakeBackground.Opacity = 1;
                GridTransparencyFakeBackground.Background = new SolidColorBrush(StringToColor("#01FFFFFF"));
                SetTransparentNotHitThrough();

                if (Settings.PowerPointSettings.EnablePPTButtonEnhancedPreview && bar != null)
                {
                    // 侧边条点击时,把增强预览重定向到同侧的底部条上展开
                    var targetBar = ResolvePreviewTargetBar(bar);
                    if (targetBar == null)
                    {
                        if (_pptManager.TryShowSlideNavigation())
                        {
                            SwitchToCursorForNativeNavigation();
                        }
                    }
                    else if (targetBar.IsPreviewExpanded)
                    {
                        targetBar.IsPreviewExpanded = false;
                    }
                    else
                    {
                        var slides = await GetOrBuildPPTEnhancedPreviewItemsAsync(EnsurePPTEnhancedPreviewCacheToken());

                        if (slides == null || slides.Count == 0)
                        {
                            LogHelper.WriteLogToFile("PPT增强预览未生成可用缩略图，改用默认导航", LogHelper.LogType.Warning);
                            targetBar.IsPreviewExpanded = false;
                            if (_pptManager.TryShowSlideNavigation())
                            {
                                SwitchToCursorForNativeNavigation();
                            }
                        }
                        else
                        {
                            var items = new List<Controls.PPTNavBar.PreviewItem>(slides.Count);
                            foreach (var s in slides)
                            {
                                items.Add(new Controls.PPTNavBar.PreviewItem
                                {
                                    SlideNumber = s.SlideNumber,
                                    Thumbnail = s.Thumbnail
                                });
                            }
                            targetBar.PreviewItems = items;
                            targetBar.CurrentSlide = _currentSlideShowPosition > 0
                                ? _currentSlideShowPosition
                                : (_pptManager?.GetCurrentSlideNumber() ?? 0);
                            targetBar.IsPreviewExpanded = true;
                        }
                    }
                }
                else
                {
                    if (_pptManager.TryShowSlideNavigation())
                    {
                        SwitchToCursorForNativeNavigation(); //此处调用powerpoint自带的缩略图，所以要把批注关掉
                        if (Settings.PowerPointSettings.SkipAnimationsWhenGoNext)
                        {
                            ExceptionHandler.TryExecute(() => this.Activate(), "激活主窗口失败（PPT 导航时）");
                        }
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("显示PPT幻灯片导航失败", LogHelper.LogType.Warning);
                    }
                }

                // 翻页后工具栏要重新贴底：等布局把新的翻页条/预览面板算进去再落位，
                // 不要用固定延时猜稳定时刻。
                await Dispatcher.InvokeAsync(() => ShowFloatingBar(FloatingBarPlacement.PptExpanded),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"PPT翻页控件操作失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 临时把鼠标交还给 PowerPoint 自带的缩略图导航：
        /// 先记录当前是否处于批注（非鼠标）状态到 IsCommentMode，再切到鼠标。
        /// 缩略图关闭后可依据 IsCommentMode 决定是否恢复批注。
        /// </summary>
        private void SwitchToCursorForNativeNavigation()
        {
            // 先取状态再切鼠标：CursorIcon_Click 内部会停轮询并清理 IsCommentMode / IsSlideNavigationOpen
            var wasCommentMode = IsAnnotating;

            // 页码导航只是临时交出鼠标，关闭后还要恢复原批注工具。
            // 这段程序性切换不展示工具栏收展动画，否则页码点击会把
            // “进入批注”的组件展开动画完整重播一次。
            BeginToolbarVisibilityAnimationSuppress();
            try
            {
                CursorIcon_Click(null, null);
            }
            finally
            {
                EndToolbarVisibilityAnimationSuppress();
            }

            IsCommentMode = wasCommentMode;
            IsSlideNavigationOpen = true;   // 导航由调用方刚刚打开（TryShowSlideNavigation 已成功）
            StartPPTNavStatePolling();
        }

        /// <summary>
        /// 启动缩略图导航状态轮询。只在 TryShowSlideNavigation() 成功（导航确实打开）后调用。
        /// Agent 模式读不到导航状态（TryShowSlideNavigationState 恒为 false），开轮询会在
        /// 首个 500ms 内误判“导航已关闭”并把批注收回来挡住导航，因此直接跳过。
        /// </summary>
        private void StartPPTNavStatePolling()
        {
            if (_pptManager is PPTAgentLinkManager) return;

            if (_pptNavStateTimer == null)
            {
                _pptNavStateTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(PPTNavStatePollIntervalMs)
                };
                _pptNavStateTimer.Tick += PPTNavStateTimer_Tick;
            }

            _pptNavStateMissCount = 0;
            _pptNavStateTimer.Start();
        }

        /// <summary>
        /// 停止轮询。不清 IsCommentMode，是否恢复批注由恢复方法自行判断。
        /// </summary>
        private void StopPPTNavStatePolling()
        {
            _pptNavStateTimer?.Stop();
            _pptNavStateMissCount = 0;
        }

        private void PPTNavStateTimer_Tick(object sender, EventArgs e)
        {
            IsSlideNavigationOpen = _pptManager?.TryShowSlideNavigationState() == true;

            if (IsSlideNavigationOpen)
            {
                _pptNavStateMissCount = 0;
                return;
            }

            // 连续两次读到关闭才认为用户真的离开了缩略图页面，
            // 避免 PowerPoint 应用状态的瞬间抖动导致误恢复。
            if (++_pptNavStateMissCount < 2) return;

            StopPPTNavStatePolling();
            RestoreCommentAfterNavigation();
        }

        /// <summary>
        /// 缩略图导航关闭后把批注还给用户。只在进入导航前本处于批注状态时执行；
        /// 笔的类型/颜色/宽度都是全局状态，CursorIcon_Click 没有改过它们，因此无需额外还原。
        /// </summary>
        private void RestoreCommentAfterNavigation()
        {
            if (!IsCommentMode) return;

            IsCommentMode = false;

            BeginToolbarVisibilityAnimationSuppress();
            try
            {
                PenIcon_Click(null, null);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"恢复批注失败: {ex}", LogHelper.LogType.Warning);
            }
            finally
            {
                EndToolbarVisibilityAnimationSuppress();
            }
        }

        private void OnPPTNavBarSlideSelected(Controls.PPTNavBar bar, int slideNumber)
        {
            try { _pptManager?.TryNavigateToSlide(slideNumber); }
            catch (Exception ex) { LogHelper.WriteLogToFile($"PPT增强预览跳转异常: {ex}", LogHelper.LogType.Error); }
            finally { if (bar != null) bar.IsPreviewExpanded = false; }
        }

        /// <summary>
        /// 选择承载增强预览的底部条:
        /// - 来自侧边条的点击重定向到同侧底部条;
        /// - 若同侧底部条不可用,退化到任意可用的底部条;
        /// - 来自底部条的点击保持原行为。
        /// </summary>
        private Controls.PPTNavBar ResolvePreviewTargetBar(Controls.PPTNavBar source)
        {
            if (source == null) return null;
            switch (source.Direction)
            {
                case Controls.PPTNavBar.NavDirection.LeftSide:
                    return PickVisibleBar(LeftBottomPanelForPPTNavigation, RightBottomPanelForPPTNavigation) ?? source;
                case Controls.PPTNavBar.NavDirection.RightSide:
                    return PickVisibleBar(RightBottomPanelForPPTNavigation, LeftBottomPanelForPPTNavigation) ?? source;
                default:
                    return source;
            }
        }

        private static Controls.PPTNavBar PickVisibleBar(params Controls.PPTNavBar[] candidates)
        {
            foreach (var c in candidates)
            {
                if (c != null && c.Visibility == Visibility.Visible) return c;
            }
            return null;
        }

        private double _pptLoadingProgress;
        private DispatcherTimer _pptLoadingTimer;

        /// <summary>直接同步回调的 IProgress 实现，不走 SynchronizationContext。</summary>
        private sealed class DirectProgress : IProgress<double>
        {
            private readonly Action<double> _handler;
            public DirectProgress(Action<double> handler) => _handler = handler;
            public void Report(double value) => _handler(value);
        }

        private void UpdatePPTLoadingRing()
        {
            if (PPTLoadingRing == null) return;
            double progress = Math.Max(0, Math.Min(1, _pptLoadingProgress));

            // 像素坐标：Path Stretch="None"，Grid 64×64，StrokeThickness=4
            const double cx = 32, cy = 32, r = 30;
            const double startAngle = -Math.PI / 2; // 从 12 点方向开始

            if (progress <= 0.001)
            {
                PPTLoadingRing.Data = Geometry.Empty;
                return;
            }

            double sweepAngle = progress * 2 * Math.PI;
            double sx = cx + r * Math.Cos(startAngle);
            double sy = cy + r * Math.Sin(startAngle);

            var figure = new PathFigure { StartPoint = new System.Windows.Point(sx, sy) };

            if (sweepAngle >= 2 * Math.PI - 0.01)
            {
                // 满环：两段 180° 弧
                figure.Segments.Add(new ArcSegment(
                    new System.Windows.Point(cx, cy + r),
                    new Size(r, r), 0, false, SweepDirection.Clockwise, true));
                figure.Segments.Add(new ArcSegment(
                    new System.Windows.Point(sx, sy),
                    new Size(r, r), 0, false, SweepDirection.Clockwise, true));
            }
            else
            {
                double endAngle = startAngle + sweepAngle;
                figure.Segments.Add(new ArcSegment(
                    new System.Windows.Point(cx + r * Math.Cos(endAngle), cy + r * Math.Sin(endAngle)),
                    new Size(r, r), 0, sweepAngle > Math.PI, SweepDirection.Clockwise, true));
            }

            var geom = new PathGeometry();
            geom.Figures.Add(figure);
            PPTLoadingRing.Data = geom;
        }

        private sealed class PPTEnhancedPreviewItem : IDisposable
        {
            public int SlideNumber { get; set; }
            public MemoryStream ThumbnailStream { get; set; }
            public BitmapImage Thumbnail { get; set; }

            public void Dispose()
            {
                ThumbnailStream?.Dispose();
                ThumbnailStream = null;
                Thumbnail = null;
            }
        }

        private void CollapseAllPPTNavBarPreviews()
        {
            var bars = new[]
            {
                LeftBottomPanelForPPTNavigation,
                RightBottomPanelForPPTNavigation,
                LeftSidePanelForPPTNavigation,
                RightSidePanelForPPTNavigation,
            };
            foreach (var bar in bars)
            {
                if (bar == null) continue;
                ExceptionHandler.TryExecute(
                    () =>
                    {
                        bar.IsPreviewExpanded = false;
                        bar.PreviewItems = null;
                    },
                    "重置 PPT 导航栏预览状态失败",
                    continueOnError: true);
            }
        }

        /// <summary>
        /// 外部演示源服务（插件把自己的文档接入放映模式）。
        /// 由 App 启动时通过 <see cref="AttachPresentationSourceService"/> 注入。
        /// </summary>
        private Plugins.Services.PresentationSourceService _presentationSourceService;

        /// <summary>供 App 在创建服务实例后注入，使翻页条能路由到外部演示源。</summary>
        internal void AttachPresentationSourceService(Plugins.Services.PresentationSourceService service)
        {
            _presentationSourceService = service;
        }

        /// <summary>当前是否由外部演示源（而非真实 PowerPoint）占用放映模式。</summary>
        internal bool IsExternalPresentationActive => _presentationSourceService?.IsActive == true;

        /// <summary>外部演示源的总页数；未激活时为 0。供 PPTUIManager 判断翻页条可见性。</summary>
        internal int ExternalPresentationPageCount => _presentationSourceService?.PageCount ?? 0;

        /// <summary>
        /// 若外部演示源处于激活状态，把翻页请求交给它并返回 true；否则返回 false 让调用方走 PPT COM 路径。
        /// </summary>
        private bool TryRouteNavigationToPresentationSource(Plugins.PresentationNavigation direction)
        {
            var service = _presentationSourceService;
            if (service?.IsActive != true) return false;

            // 不 await：翻页条点击是同步事件，插件渲染完成后会通过服务回写页码。
            _ = service.HandleNavigationAsync(direction);
            return true;
        }

        /// <summary>在 MainWindow 加载完成后调用,把 4 个 PPTNavBar 的事件接到本类。</summary>
        private bool _pptNavBarsWired;

        private void WirePPTNavBars()
        {
            // InitializePPTManagers 可能被多次调用（切换 COM/ROT、设置变更等）。
            // PPTNavBar 事件若在同一控件上重复订阅，会导致翻页、长按、预览展开等逻辑成倍触发。
            if (_pptNavBarsWired) return;

            var bars = new[]
            {
                LeftBottomPanelForPPTNavigation,
                RightBottomPanelForPPTNavigation,
                LeftSidePanelForPPTNavigation,
                RightSidePanelForPPTNavigation,
            };
            foreach (var bar in bars)
            {
                if (bar == null) continue;
                bar.PreviousClick += (s, e) => BtnPPTSlidesUp_Click(null, null);
                bar.NextClick += (s, e) => BtnPPTSlidesDown_Click(null, null);
                bar.PreviousPressedDown += (s, e) =>
                {
                    if (Settings.PowerPointSettings.EnablePPTButtonLongPressPageTurn)
                        StartLongPressDetection(s, false);
                };
                bar.NextPressedDown += (s, e) =>
                {
                    if (Settings.PowerPointSettings.EnablePPTButtonLongPressPageTurn)
                        StartLongPressDetection(s, true);
                };
                bar.PressEnded += (s, e) => StopLongPressDetection();
                var captured = bar;
                bar.PageClick += async (s, e) => await OnPPTNavBarPageClickAsync(captured);
                bar.SlideSelected += (s, slideNumber) => OnPPTNavBarSlideSelected(captured, slideNumber);
                bar.PreviewExpandedChanged += (s, expanded) => OnPPTNavBarPreviewExpandedChanged(captured, expanded);
            }

            _pptNavBarsWired = true;
        }

        private bool _suppressPreviewExpandedSync;

        private void OnPPTNavBarPreviewExpandedChanged(Controls.PPTNavBar bar, bool expanded)
        {
            if (_suppressPreviewExpandedSync) return;
            try
            {
                _suppressPreviewExpandedSync = true;

                if (expanded)
                {
                    // 仅允许同时一侧展开
                    foreach (var other in new[]
                    {
                        LeftBottomPanelForPPTNavigation,
                        RightBottomPanelForPPTNavigation,
                        LeftSidePanelForPPTNavigation,
                        RightSidePanelForPPTNavigation,
                    })
                    {
                        if (other == null || ReferenceEquals(other, bar)) continue;
                        if (other.IsPreviewExpanded) other.IsPreviewExpanded = false;
                    }
                }

                // 底部条展开时,隐藏同侧的中部侧边条避免遮挡;收起后还原可见性
                ApplyBottomBarSideOcclusion();
            }
            finally
            {
                _suppressPreviewExpandedSync = false;
            }
        }

        private void ApplyBottomBarSideOcclusion()
        {
            var leftBottomExpanded = LeftBottomPanelForPPTNavigation != null && LeftBottomPanelForPPTNavigation.IsPreviewExpanded;
            var rightBottomExpanded = RightBottomPanelForPPTNavigation != null && RightBottomPanelForPPTNavigation.IsPreviewExpanded;

            // 同侧的侧边条在底部条展开时隐藏
            if (LeftSidePanelForPPTNavigation != null)
            {
                if (leftBottomExpanded)
                {
                    LeftSidePanelForPPTNavigation.Tag = LeftSidePanelForPPTNavigation.Visibility;
                    LeftSidePanelForPPTNavigation.Visibility = Visibility.Collapsed;
                }
                else if (LeftSidePanelForPPTNavigation.Tag is Visibility cached)
                {
                    LeftSidePanelForPPTNavigation.Visibility = cached;
                    LeftSidePanelForPPTNavigation.ClearValue(TagProperty);
                }
            }
            if (RightSidePanelForPPTNavigation != null)
            {
                if (rightBottomExpanded)
                {
                    RightSidePanelForPPTNavigation.Tag = RightSidePanelForPPTNavigation.Visibility;
                    RightSidePanelForPPTNavigation.Visibility = Visibility.Collapsed;
                }
                else if (RightSidePanelForPPTNavigation.Tag is Visibility cached)
                {
                    RightSidePanelForPPTNavigation.Visibility = cached;
                    RightSidePanelForPPTNavigation.ClearValue(TagProperty);
                }
            }
        }

        private CancellationToken EnsurePPTEnhancedPreviewCacheToken()
        {
            lock (_pptEnhancedPreviewCacheLock)
            {
                if (_pptEnhancedPreviewCacheCts == null)
                    _pptEnhancedPreviewCacheCts = new CancellationTokenSource();

                return _pptEnhancedPreviewCacheCts.Token;
            }
        }

        private void ResetPPTEnhancedPreviewCache()
        {
            CancellationTokenSource ctsToCancel = null;
            List<PPTEnhancedPreviewItem> cacheToDispose = null;

            lock (_pptEnhancedPreviewCacheLock)
            {
                _pptEnhancedPreviewCacheGeneration++;
                ctsToCancel = _pptEnhancedPreviewCacheCts;
                _pptEnhancedPreviewCacheCts = null;
                _pptEnhancedPreviewBuildTask = null;
                cacheToDispose = _pptEnhancedPreviewCache;
                _pptEnhancedPreviewCache = null;
            }

            try
            {
                ctsToCancel?.Cancel();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[PPT] 取消增强预览构建任务失败: {ex.Message}", LogHelper.LogType.Info);
            }

            try
            {
                ctsToCancel?.Dispose();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[PPT] 释放增强预览取消令牌失败: {ex.Message}", LogHelper.LogType.Info);
            }

            DisposePPTEnhancedPreviewItems(cacheToDispose);
            if (Dispatcher.CheckAccess())
                CollapseAllPPTNavBarPreviews();
            else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                Dispatcher.BeginInvoke(new Action(CollapseAllPPTNavBarPreviews));
        }

        private void SchedulePPTEnhancedPreviewPreload()
        {
            if (!Settings.PowerPointSettings.EnablePPTButtonEnhancedPreview) return;
            if (_pptManager?.IsConnected != true) return;

            var token = EnsurePPTEnhancedPreviewCacheToken();
            _ = PreloadPPTEnhancedPreviewAfterDelayAsync(token);
        }

        private async Task PreloadPPTEnhancedPreviewAfterDelayAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(PPTEnhancedPreviewPreloadDelayMs, cancellationToken);
                if (cancellationToken.IsCancellationRequested) return;
                if (_pptManager?.IsConnected != true) return;
                if (!Settings.PowerPointSettings.EnablePPTButtonEnhancedPreview) return;

                if (Settings.PowerPointSettings.ShowPPTEnhancedPreviewLoadingAnimation)
                {
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        _pptLoadingProgress = 0;
                        PPTLoadingRing.Data = Geometry.Empty;
                        PPTLoadingArcRotate.Angle = 0;
                        PPTEnhancedPreviewLoadingOverlay.Visibility = Visibility.Visible;
                        _pptLoadingTimer?.Stop();
                        if (_pptLoadingTimer == null)
                        {
                            _pptLoadingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                            _pptLoadingTimer.Tick += (_, _) =>
                            {
                                PPTLoadingArcRotate.Angle = (PPTLoadingArcRotate.Angle + 8) % 360;
                                UpdatePPTLoadingRing();
                            };
                        }
                        _pptLoadingTimer.Start();
                    });
                }

                // Office COM 导出运行在独立 STA 线程；进度回调不能同步等待 UI，
                // 否则 UI 同时请求结束放映时会形成 UI <-> Office STA 互等。
                var dispatcher = Application.Current.Dispatcher;
                IProgress<double> progress = new DirectProgress(v =>
                {
                    if (cancellationToken.IsCancellationRequested ||
                        dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    {
                        return;
                    }

                    try
                    {
                        dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (cancellationToken.IsCancellationRequested) return;
                            _pptLoadingProgress = v;
                            UpdatePPTLoadingRing();
                        }), DispatcherPriority.Background);
                    }
                    catch (InvalidOperationException) when (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    {
                    }
                });
                var slides = await GetOrBuildPPTEnhancedPreviewItemsAsync(cancellationToken, progress);
                if (!cancellationToken.IsCancellationRequested && slides != null && slides.Count > 0)
                {
                    LogHelper.WriteLogToFile($"PPT enhanced preview preloaded {slides.Count} thumbnails.", LogHelper.LogType.Trace);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"PPT enhanced preview preload failed: {ex}", LogHelper.LogType.Warning);
            }
            finally
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _pptLoadingTimer?.Stop();
                    _pptLoadingTimer = null;
                    PPTEnhancedPreviewLoadingOverlay.Visibility = Visibility.Collapsed;
                });
            }
        }

        private Task<List<PPTEnhancedPreviewItem>> GetOrBuildPPTEnhancedPreviewItemsAsync(CancellationToken cancellationToken, IProgress<double> progress = null)
        {
            lock (_pptEnhancedPreviewCacheLock)
            {
                if (_pptEnhancedPreviewCache != null && _pptEnhancedPreviewCache.Count > 0)
                    return Task.FromResult(_pptEnhancedPreviewCache);

                if (_pptEnhancedPreviewBuildTask != null && !_pptEnhancedPreviewBuildTask.IsCompleted)
                    return _pptEnhancedPreviewBuildTask;

                int generation = _pptEnhancedPreviewCacheGeneration;
                var task = RunOnStaAsync(() => BuildPPTPreviewItems(cancellationToken, progress), cancellationToken);
                _pptEnhancedPreviewBuildTask = task;

                task.ContinueWith(
                    completedTask => StorePPTEnhancedPreviewBuildResult(completedTask, generation),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                return task;
            }
        }

        private void StorePPTEnhancedPreviewBuildResult(Task<List<PPTEnhancedPreviewItem>> task, int generation)
        {
            List<PPTEnhancedPreviewItem> itemsToDispose = null;

            if (task.IsFaulted)
            {
                LogHelper.WriteLogToFile($"PPT enhanced preview build failed: {task.Exception?.GetBaseException()}", LogHelper.LogType.Warning);
            }

            lock (_pptEnhancedPreviewCacheLock)
            {
                if (ReferenceEquals(_pptEnhancedPreviewBuildTask, task))
                    _pptEnhancedPreviewBuildTask = null;

                // 用 IsCompletedSuccessfully 而非 Status == RanToCompletion：前者排除 Canceled，
                // 后者会读取 task.Result，对 Canceled 任务会再次抛 OperationCanceledException。
                if (task.IsCompletedSuccessfully)
                {
                    var result = task.Result;
                    if (generation == _pptEnhancedPreviewCacheGeneration && result != null && result.Count > 0)
                    {
                        itemsToDispose = _pptEnhancedPreviewCache;
                        _pptEnhancedPreviewCache = result;
                    }
                    else
                    {
                        itemsToDispose = result;
                    }
                }
            }

            DisposePPTEnhancedPreviewItems(itemsToDispose);
        }

        private static void DisposePPTEnhancedPreviewItems(List<PPTEnhancedPreviewItem> items)
        {
            if (items == null) return;
            foreach (var item in items)
                item?.Dispose();
        }

        private static Task<T> RunOnStaAsync<T>(Func<T> func, CancellationToken cancellationToken = default)
        {
            // Office interop 要求 STA + COM 单元；Task.Run 跑到 MTA 线程池里会触发 RPC_E_WRONG_THREAD。
            // 显式创建 STA worker 执行可能阻塞的 Office COM 操作，避免占用 WPF UI 线程。
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<T>(cancellationToken);

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        tcs.TrySetCanceled(cancellationToken);
                        return;
                    }

                    tcs.TrySetResult(func());
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(cancellationToken);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return tcs.Task;
        }

        private void QueueEndSlideShow()
        {
            Task<bool> endTask;
            Stopwatch stopwatch;

            lock (_pptEndSlideShowTaskLock)
            {
                if (_pptEndSlideShowTask != null && !_pptEndSlideShowTask.IsCompleted)
                {
                    LogHelper.WriteLogToFile("PPT结束放映请求仍在执行，忽略重复请求", LogHelper.LogType.Trace);
                    return;
                }

                var manager = _pptManager;
                if (manager == null)
                {
                    return;
                }

                stopwatch = Stopwatch.StartNew();
                endTask = RunOnStaAsync(() => manager.TryEndSlideShow());
                _pptEndSlideShowTask = endTask;
            }

            LogHelper.WriteLogToFile("PPT结束放映请求已转交后台 STA 线程", LogHelper.LogType.Trace);
            _ = endTask.ContinueWith(completedTask =>
            {
                stopwatch.Stop();
                lock (_pptEndSlideShowTaskLock)
                {
                    if (ReferenceEquals(_pptEndSlideShowTask, completedTask))
                    {
                        _pptEndSlideShowTask = null;
                    }
                }

                if (completedTask.IsFaulted)
                {
                    LogHelper.WriteLogToFile(
                        $"PPT结束放映后台请求失败: {completedTask.Exception?.GetBaseException()}",
                        LogHelper.LogType.Warning);
                    return;
                }

                if (completedTask.IsCanceled || !completedTask.Result)
                {
                    LogHelper.WriteLogToFile(
                        $"PPT结束放映后台请求未完成，耗时 {stopwatch.ElapsedMilliseconds} ms",
                        LogHelper.LogType.Warning);
                    return;
                }

                LogHelper.WriteLogToFile(
                    $"PPT结束放映后台请求完成，耗时 {stopwatch.ElapsedMilliseconds} ms",
                    LogHelper.LogType.Trace);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private List<PPTEnhancedPreviewItem> BuildPPTPreviewItems(CancellationToken cancellationToken, IProgress<double> progress = null)
        {
            var result = new List<PPTEnhancedPreviewItem>();

            try
            {
                // 阶段1：COM导出缩略图 → 进度 0~70%
                var exportProgress = progress != null
                    ? new Progress<double>(p => progress.Report(p * 0.7))
                    : null;
                var thumbnails = _pptManager?.ExportSlideThumbnails(
                    480,
                    270,
                    exportProgress,
                    cancellationToken);
                if (thumbnails == null || thumbnails.Count == 0) return result;

                // 阶段2：转换为 BitmapImage → 进度 70~100%
                int total = thumbnails.Count;
                int converted = 0;
                foreach (var thumbnail in thumbnails)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (thumbnail?.PngBytes == null || thumbnail.PngBytes.Length == 0) { converted++; continue; }

                    using var thumbnailStream = new MemoryStream(thumbnail.PngBytes, false);
                    var image = LoadBitmapImage(thumbnailStream);
                    if (image == null)
                    {
                        converted++;
                        continue;
                    }

                    result.Add(new PPTEnhancedPreviewItem
                    {
                        SlideNumber = thumbnail.SlideNumber,
                        Thumbnail = image
                    });
                    converted++;
                    progress?.Report(0.7 + 0.3 * converted / total);
                }
            }
            catch (OperationCanceledException)
            {
                DisposePPTEnhancedPreviewItems(result);
                throw;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"构建PPT增强预览列表失败: {ex}", LogHelper.LogType.Error);
            }

            return result;
        }

        private static BitmapImage LoadBitmapImage(MemoryStream stream)
        {
            try
            {
                if (stream == null || stream.Length == 0) return null;
                lock (stream)
                {
                    stream.Position = 0;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    stream.Position = 0;
                    return bitmap;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 处理“开始幻灯片放映”按钮的点击事件
        /// </summary>
        /// <param name="sender">事件的来源对象</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 该方法在用户点击“开始幻灯片放映”按钮时执行以下操作：
        /// 1. 在新线程中尝试启动PPT幻灯片放映
        /// 2. 如果启动失败，记录警告日志
        /// 3. 捕获并记录可能的异常
        /// </remarks>
        private void BtnPPTSlideShow_Click(object sender, RoutedEventArgs e)
        {
            // TryStartSlideShow 在 COM/ROT 模式下会调用 PPT COM 对象，必须在 STA 线程跑，
            // 否则会偶发 0x8001010E (RPC_E_WRONG_THREAD) 导致联动掉线。
            // 默认 new Thread 是 MTA，需显式 SetApartmentState。
            var t = new Thread(() =>
            {
                try
                {
                    if (_pptManager?.TryStartSlideShow() != true)
                    {
                        LogHelper.WriteLogToFile("启动幻灯片放映失败", LogHelper.LogType.Warning);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"启动幻灯片放映异常: {ex}", LogHelper.LogType.Error);
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public async Task ExitPPTPresentation()
        {
            try
            {
                // 外部演示源（插件文档，如 PDF）激活时，退出按钮等价于结束该演示源：
                // 没有 PPT COM 会话，下面的幻灯片墨迹保存与 TryEndSlideShow 全部不适用。
                if (IsExternalPresentationActive)
                {
                    if (_presentationSourceService != null)
                    {
                        await _presentationSourceService.ForceEnd("用户点击退出按钮");
                    }
                    return;
                }

                ResetPPTEnhancedPreviewCache();

                // 放映结束阶段 PowerPoint 可能已拒绝/断开 COM 调用；使用事件维护的页码快照，
                // 不在 UI 线程重新读取 SlideShowWindow.View。
                var currentSlide = _currentSlideShowPosition;
                if (currentSlide > 0)
                {
                    // ExitPPTPresentation 通常在 UI 线程上调用。直接在当前线程保存墨迹，
                    // 避免 Dispatcher.Invoke 在 UI 线程等待自身调度形成自锁。
                    if (Dispatcher.CheckAccess())
                    {
                        if (inkCanvas?.Strokes != null && inkCanvas.Strokes.Count > 0)
                        {
                            _memoryStreams.Write(_canvasSlide, PptSlideStorage.Encode(inkCanvas.Strokes));
                        }
                        timeMachine.ClearStrokeHistory();
                    }
                    else
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (inkCanvas?.Strokes != null && inkCanvas.Strokes.Count > 0)
                            {
                                _memoryStreams.Write(_canvasSlide, PptSlideStorage.Encode(inkCanvas.Strokes));
                            }
                            timeMachine.ClearStrokeHistory();
                        });
                    }
                }

                // 退出的目标形态此刻已经确定：先按目标收纳，后续 CursorIcon_Click /
                // 放映结束事件的落位都会被折叠否决，不再出现"先回到任务栏上方或
                // 放映档底部，再收起"的中间态（用户配置为"从哪来回哪去"且进入前收纳时）。
                if (ShouldFoldAfterPPTSlideShow() && !isFloatingBarFolded)
                {
                    await FoldFloatingBarByCode(hold: true);
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    CursorIcon_Click(null, null);
                });

                await Task.Delay(100);
                await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);

                QueueEndSlideShow();

                // 用户退出是明确的结束意图，不再等待 Office 事件“碰巧”先到。
                // 若放映结束事件已经启动收尾，这里会直接复用同一个结束任务。
                await RequestPowerPointPresentationEndAsync(
                    null,
                    PptPresentationEndReason.UserRequested);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"结束PPT放映操作异常: {ex}", LogHelper.LogType.Error);

                await RequestPowerPointPresentationEndAsync(
                    null,
                    PptPresentationEndReason.UserRequested);

                _pptUIManager?.UpdateSidebarExitButtons(false);
                HideFloatingBarExitPPTBtn();
                CheckMainWindowVisibility();
            }
        }

        /// <summary>
        /// PPT 放映收尾：按 ExitPPTFoldMode 收敛浮动栏形态（幂等），可选立即落地最终位置。
        /// 退出按钮、放映结束事件、连接断开三条路径共用，避免各自读一次折叠标志再决定是否居中。
        /// </summary>
        private async Task SettleFloatingBarAfterPPTSlideShowAsync(bool applyFinalPosition = true)
        {
            await SettleFloatingBarAfterExitAsync(
                ShouldFoldAfterPPTSlideShow(), applyFinalPosition, "PPT 放映退出");

            // 所有退出入口（正常事件、手动退出、连接断开及异常兜底）都经过这里。
            // 透明度必须在浮动栏形态/位置收敛后恢复，并等待 Dispatcher 真正执行，
            // 否则调用方可能已经完成“窗口上移”，而透明度写入仍留在队列中。
            if (_pptUIManager != null)
                await _pptUIManager.SetFloatingBarOpacityAsync(Settings.Appearance.ViewboxFloatingBarOpacityValue);
        }

        /// <summary>
        /// 按用户配置判断退出 PPT 放映后浮动栏是否应收纳。
        /// </summary>
        private bool ShouldFoldAfterPPTSlideShow()
        {
            switch (Settings.Automation.ExitPPTFoldMode)
            {
                case ExitFoldMode.Fold:
                    return true;
                case ExitFoldMode.Unfold:
                    return false;
                default:
                    // 跟随进入放映前的形态；未记录来源（如放映中途启动）时按展开处理
                    return _hasFloatingBarStateBeforePPT && _floatingBarFoldedBeforePPT;
            }
        }

        /// <summary>
        /// 处理PPT上一页控制按钮的鼠标按下事件
        /// </summary>
        /// <param name="sender">事件的来源对象</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 该方法在用户按下PPT上一页控制按钮时执行以下操作：
        /// 1. 记录按下的按钮对象
        /// 2. 根据按下的按钮设置相应的反馈边框透明度
        /// 3. 如果启用了PPT按钮长按翻页功能，则启动长按检测
        /// </remarks>
        private void GridPPTControlPrevious_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // 旧 XAML 入口已废弃，事件由 PPTNavBar 控件转发；保留方法签名以兼容潜在外部引用。
        }
        private void GridPPTControlPrevious_MouseLeave(object sender, MouseEventArgs e)
        {
            StopLongPressDetection();
        }
        private void GridPPTControlPrevious_MouseUp(object sender, MouseButtonEventArgs e)
        {
            StopLongPressDetection();
            BtnPPTSlidesUp_Click(null, null);
        }


        private void GridPPTControlNext_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // 旧 XAML 入口已废弃，事件由 PPTNavBar 控件转发；保留方法签名以兼容潜在外部引用。
        }
        private void GridPPTControlNext_MouseLeave(object sender, MouseEventArgs e)
        {
            StopLongPressDetection();
        }
        private void GridPPTControlNext_MouseUp(object sender, MouseButtonEventArgs e)
        {
            StopLongPressDetection();
            BtnPPTSlidesDown_Click(null, null);
        }

        /// <summary>
        /// 处理PPT结束控制按钮的鼠标释放事件
        /// </summary>
        /// <param name="sender">事件的来源对象</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 该方法在用户释放PPT结束控制按钮时调用BtnPPTSlideShowEnd_Click方法，实现结束幻灯片放映的功能
        /// </remarks>
        internal async void ImagePPTControlEnd_MouseUp(object sender, MouseButtonEventArgs e)
        {
            await ExitPPTPresentation();
        }

        private void ShowFloatingBarExitPPTBtn()
        {
            UpdateToolbarComponentVisibility();
        }

        private void HideFloatingBarExitPPTBtn()
        {
            UpdateToolbarComponentVisibility();
        }
    }
}
