// Portions of this floating-window interception implementation are derived from and adapt
// DesktopDrawpadBlocker: https://github.com/Alan-CRL/DesktopDrawpadBlocker
// Original author: Alan-CRL (AlanCRL Studio)
// Original license: GNU General Public License v3.0 (GPL-3.0).
// Adapted portions include window-identification data and related window-matching logic.
// This file has been extended and modified for InkCanvasForClass Community Edition;
// the applicable upstream attribution and GPL-3.0 licensing are retained.
using Ink_Canvas.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 悬浮窗拦截器 - 检测和隐藏指定的悬浮窗
    /// </summary>
    public class FloatingWindowInterceptor : IDisposable
    {
        #region Windows API Declarations

        //[DllImport("user32.dll")]
        //private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

        //[DllImport("user32.dll")]
        //private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc enumProc, IntPtr lParam);

        //[DllImport("user32.dll")]
        //private static extern IntPtr GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        //[DllImport("user32.dll")]
        //private static extern bool IsWindowVisible(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        //[DllImport("user32.dll")]
        //private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        //[DllImport("user32.dll")]
        //private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        //[DllImport("user32.dll")]
        //private static extern bool IsIconic(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        //[DllImport("user32.dll")]
        //private static extern uint GetWindowLong(IntPtr hWnd, int nIndex);

        //[DllImport("user32.dll")]
        //private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        //[DllImport("user32.dll")]
        //private static extern bool IsWindow(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern bool GetWindowRect(IntPtr hWnd, out ForegroundWindowInfo.RECT lpRect);

        //[DllImport("user32.dll")]
        //private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        //[DllImport("dwmapi.dll")]
        //private static extern int DwmGetWindowAttribute(IntPtr hWnd, int dwAttribute, out ForegroundWindowInfo.RECT pvAttribute, int cbAttribute);

        //[DllImport("user32.dll")]
        //private static extern IntPtr GetDC(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        //[DllImport("gdi32.dll")]
        //private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        //[DllImport("user32.dll")]
        //private static extern bool SetForegroundWindow(IntPtr hWnd);

        //[DllImport("user32.dll")]
        //private static extern bool BringWindowToTop(IntPtr hWnd);

        //[DllImport("kernel32.dll")]
        //private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        //[DllImport("kernel32.dll")]
        //private static extern bool CloseHandle(IntPtr hObject);

        //[DllImport("kernel32.dll")]
        //private static extern int GetProcessImageFileName(IntPtr hProcess, StringBuilder lpImageFileName, int nSize);

        //private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        //private const int SW_HIDE = 0;
        //private const int SW_SHOW = 1;
        //private const int SW_SHOWNORMAL = 1;
        //private const int SW_MINIMIZE = 6;
        //private const int SW_RESTORE = 9;

        //private const int GWL_STYLE = -16;
        //private const int GWL_EXSTYLE = -20;
        //private const uint WS_EX_TOOLWINDOW = 0x00000080;
        //private const uint WS_EX_APPWINDOW = 0x00040000;

        //private const uint SWP_NOMOVE = 0x0002;
        //private const uint SWP_NOSIZE = 0x0001;
        //private const uint SWP_NOZORDER = 0x0004;
        //private const uint SWP_HIDEWINDOW = 0x0080;
        //private const uint SWP_SHOWWINDOW = 0x0040;

        //private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        //private const uint PROCESS_VM_READ = 0x0010;

        //private const uint WM_CLOSE = 0x0010;
        //private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        //private const int LOGPIXELSX = 88;
        //private const int LOGPIXELSY = 90;


        #endregion

        #region 拦截规则定义

        /// <summary>
        /// 拦截规则类型
        /// </summary>
        public enum InterceptType
        {
            /// <summary>
            /// 希沃白板3 桌面悬浮窗
            /// </summary>
            SeewoWhiteboard3Floating,
            /// <summary>
            /// 希沃白板5 桌面悬浮窗
            /// </summary>
            SeewoWhiteboard5Floating,
            /// <summary>
            /// 希沃白板5C 桌面悬浮窗
            /// </summary>
            SeewoWhiteboard5CFloating,
            /// <summary>
            /// 电子白板（鑫城OEM） 桌面悬浮窗
            /// </summary>
            ElectronicNoteFloating,
            /// <summary>
            /// 希沃品课教师端 桌面悬浮窗
            /// </summary>
            SeewoPincoSideBarFloating,
            /// <summary>
            /// 希沃品课教师端 画笔悬浮窗（包括PPT控件）
            /// </summary>
            SeewoPincoDrawingFloating,
            /// <summary>
            /// 希沃品课教师端 桌面画板
            /// </summary>
            SeewoPincoBoardService,
            /// <summary>
            /// 希沃PPT小工具
            /// </summary>
            SeewoPPTFloating,
            /// <summary>
            /// AiClass 桌面悬浮窗
            /// </summary>
            AiClassFloating,
            /// <summary>
            /// 鸿合屏幕书写
            /// </summary>
            HiteAnnotationFloating,
            /// <summary>
            /// 畅言智慧课堂 主栏悬浮窗
            /// </summary>
            ChangYanFloating,
            /// <summary>
            /// 畅言智慧课堂 画笔设置
            /// </summary>
            ChangYanBrushSettings,
            /// <summary>
            /// 畅言智慧课堂 滑动清除
            /// </summary>
            ChangYanSwipeClear,
            /// <summary>
            /// 畅言智慧课堂 互动
            /// </summary>
            ChangYanInteraction,
            /// <summary>
            /// 畅言智慧课堂 学科应用
            /// </summary>
            ChangYanSubjectApp,
            /// <summary>
            /// 畅言智慧课堂 管控
            /// </summary>
            ChangYanControl,
            /// <summary>
            /// 畅言智慧课堂 通用工具
            /// </summary>
            ChangYanCommonTools,
            /// <summary>
            /// 畅言智慧课堂 场景工具栏
            /// </summary>
            ChangYanSceneToolbar,
            /// <summary>
            /// 畅言智慧课堂 绘制窗口
            /// </summary>
            ChangYanDrawWindow,
            /// <summary>
            /// 畅言智慧课堂 PPT悬浮窗
            /// </summary>
            ChangYanPPTFloating,
            /// <summary>
            /// 畅言智慧课堂 PPT页面控制
            /// </summary>
            ChangYanPPTPageControl,
            /// <summary>
            /// 畅言智慧课堂 PPT返回
            /// </summary>
            ChangYanPPTGoBack,
            /// <summary>
            /// 畅言智慧课堂 PPT预览
            /// </summary>
            ChangYanPPTPreview,
            /// <summary>
            /// 天喻教育云互动课堂 桌面悬浮窗（包括PPT控件）
            /// </summary>
            IntelligentClassFloating,
            /// <summary>
            /// 天喻教育云互动课堂 PPT悬浮窗
            /// </summary>
            IntelligentClassPPTFloating,
            /// <summary>
            /// 希沃桌面 画笔悬浮窗
            /// </summary>
            SeewoDesktopAnnotationFloating,
            /// <summary>
            /// 希沃桌面 侧栏悬浮窗
            /// </summary>
            SeewoDesktopSideBarFloating
        }

        /// <summary>
        /// 窗口样式匹配方式
        /// </summary>
        public enum WindowStyleMatchType
        {
            Exact,
            Subset
        }

        /// <summary>
        /// 窗口尺寸匹配方式
        /// </summary>
        public enum WindowSizeMatchType
        {
            Exact,
            Scale,
            DpiScale,
            FullScreen,
            FullHeight,
            FullWidth
        }

        /// <summary>
        /// 可复用的窗口尺寸匹配项
        /// </summary>
        public class WindowSizeMatch
        {
            public WindowSizeMatchType MatchType { get; set; } = WindowSizeMatchType.Exact;
            public int Width { get; set; }
            public int Height { get; set; }
        }

        /// <summary>
        /// 拦截规则
        /// </summary>
        public class InterceptRule
        {
            public InterceptType Type { get; set; }
            public string ProcessName { get; set; }
            public List<string> ProcessNameAliases { get; set; } = new List<string>();
            public string WindowTitlePattern { get; set; }
            public string ClassNamePattern { get; set; }
            public bool IsEnabled { get; set; }
            public bool RequiresAdmin { get; set; }
            public string Description { get; set; }
            public InterceptType? ParentType { get; set; }
            public List<InterceptType> ChildTypes { get; set; } = new List<InterceptType>();

            // 新增的精确匹配字段
            public bool HasWindowStyle { get; set; }
            public uint WindowStyle { get; set; }
            public WindowStyleMatchType StyleMatchType { get; set; } = WindowStyleMatchType.Exact;
            public bool HasWindowSize { get; set; }
            public int WindowWidth { get; set; }
            public int WindowHeight { get; set; }
            public List<WindowSizeMatch> WindowSizeMatches { get; set; } = new List<WindowSizeMatch>();
            public bool ExactTitleMatch { get; set; } = false;
            public bool ExactClassNameMatch { get; set; } = false;

            // 运行时状态字段
            public bool foundHwnd { get; set; } = false;
            public IntPtr outHwnd { get; set; } = IntPtr.Zero;
            public HashSet<IntPtr> FoundWindows { get; } = new HashSet<IntPtr>();
        }

        #endregion

        #region 私有字段

        private readonly Dictionary<InterceptType, InterceptRule> _interceptRules;
        private readonly Dictionary<IntPtr, InterceptType> _interceptedWindows;
        private readonly Dictionary<IntPtr, RECT> _originalWindowBounds = new Dictionary<IntPtr, RECT>();
        private readonly Dictionary<IntPtr, FailedInterceptState> _failedWindows = new Dictionary<IntPtr, FailedInterceptState>();
        private readonly object _scanLock = new object();
        private readonly Dictionary<uint, string> _processNameCache = new Dictionary<uint, string>();
        private readonly Timer _scanTimer;
        private readonly Dispatcher _dispatcher;
        private bool _isRunning;
        private bool _disposed;

        // 简化的性能统计
        private int _consecutiveEmptyScans = 0;
        private DateTime _lastSuccessfulScan = DateTime.Now;

        private class FailedInterceptState
        {
            public int FailureCount { get; set; }
            public DateTime NextRetryUtc { get; set; }
        }

        #endregion

        #region 公共属性

        public bool IsRunning => _isRunning;

        #endregion

        #region 事件

        public event EventHandler<WindowInterceptedEventArgs> WindowIntercepted;
        public event EventHandler<WindowRestoredEventArgs> WindowRestored;

        #endregion

        #region 构造函数

        public FloatingWindowInterceptor()
        {
            _interceptRules = new Dictionary<InterceptType, InterceptRule>();
            _interceptedWindows = new Dictionary<IntPtr, InterceptType>();
            _dispatcher = Dispatcher.CurrentDispatcher;

            InitializeRules();
            _scanTimer = new Timer(ScanForWindows, null, Timeout.Infinite, Timeout.Infinite);
        }

        #endregion

        #region 初始化

        private void InitializeRules()
        {
            // 外部白板 3 桌面悬浮窗
            _interceptRules[InterceptType.SeewoWhiteboard3Floating] = new InterceptRule
            {
                Type = InterceptType.SeewoWhiteboard3Floating,
                ProcessName = "EasiNote",
                WindowTitlePattern = "Note",
                ClassNamePattern = "HwndWrapper[EasiNote.exe;;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "希沃白板3 桌面悬浮窗",
                HasWindowStyle = true,
                WindowStyle = 370081792,
                HasWindowSize = true,
                WindowWidth = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width,
                WindowHeight = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Height,
                ExactTitleMatch = true,
                ExactClassNameMatch = false
            };

            // 外部白板 5 桌面悬浮窗
            _interceptRules[InterceptType.SeewoWhiteboard5Floating] = new InterceptRule
            {
                Type = InterceptType.SeewoWhiteboard5Floating,
                ProcessName = "EasiNote",
                WindowTitlePattern = "",
                ClassNamePattern = "HwndWrapper[EasiNote;;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "希沃白板5 桌面悬浮窗",
                HasWindowStyle = true,
                // 实测（5.2.4.11451）：悬浮窗样式恰为 0x16080000（WS_VISIBLE|WS_CLIPSIBLINGS|WS_CLIPCHILDREN|WS_SYSMENU，无边框无标题栏）。
                // 必须精确匹配：若用子集匹配，全屏授课的主窗口（带 WS_CAPTION|WS_SYSMENU）同样满足子集，
                // 会被一起隐藏，表现为"白板主程序被杀"。
                WindowStyle = 0x16080000,
                StyleMatchType = WindowStyleMatchType.Exact,
                WindowSizeMatches = new List<WindowSizeMatch>
                {
                    // 实测悬浮窗物理尺寸 = 550x200 * 窗口 DPI。不要加全屏匹配，全屏尺寸是主窗口的特征。
                    new WindowSizeMatch { MatchType = WindowSizeMatchType.DpiScale, Width = 550, Height = 200 },
                    new WindowSizeMatch { MatchType = WindowSizeMatchType.Scale, Width = 550, Height = 200 }
                },
                ExactTitleMatch = false,
                ExactClassNameMatch = false
            };

            // 外部白板 5C 桌面悬浮窗
            _interceptRules[InterceptType.SeewoWhiteboard5CFloating] = new InterceptRule
            {
                Type = InterceptType.SeewoWhiteboard5CFloating,
                ProcessName = "EasiNote5C",
                WindowTitlePattern = "",
                ClassNamePattern = "HwndWrapper[EasiNote5C;;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "希沃白板5C 桌面悬浮窗",
                HasWindowStyle = true,
                // 与希沃白板5 相同：精确匹配 0x16080000，禁止子集匹配与全屏尺寸匹配，避免误伤主窗口。
                WindowStyle = 0x16080000,
                StyleMatchType = WindowStyleMatchType.Exact,
                WindowSizeMatches = new List<WindowSizeMatch>
                {
                    new WindowSizeMatch { MatchType = WindowSizeMatchType.DpiScale, Width = 550, Height = 200 },
                    new WindowSizeMatch { MatchType = WindowSizeMatchType.Scale, Width = 550, Height = 200 }
                },
                ExactTitleMatch = false,
                ExactClassNameMatch = false
            };

            // 外部白板 5 桌面悬浮窗（鑫城 OEM 换皮版，进程名 ElectronicNote），规则与希沃白板5 完全一致
            _interceptRules[InterceptType.ElectronicNoteFloating] = new InterceptRule
            {
                Type = InterceptType.ElectronicNoteFloating,
                ProcessName = "ElectronicNote",
                WindowTitlePattern = "",
                ClassNamePattern = "HwndWrapper[ElectronicNote;;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "电子白板（鑫城OEM） 桌面悬浮窗",
                HasWindowStyle = true,
                // 与希沃白板5 一致：精确匹配 0x16080000（无边框无标题栏）。必须精确匹配，
                // 若改为子集匹配，带 WS_CAPTION|WS_SYSMENU 的全屏主窗口也会命中，表现为「白板主程序被隐藏」。
                WindowStyle = 0x16080000,
                StyleMatchType = WindowStyleMatchType.Exact,
                WindowSizeMatches = new List<WindowSizeMatch>
                {
                    // 沿用希沃白板5 的实测尺寸 550x200；不要加全屏变体，全屏尺寸是主窗口的特征。
                    new WindowSizeMatch { MatchType = WindowSizeMatchType.DpiScale, Width = 550, Height = 200 },
                    new WindowSizeMatch { MatchType = WindowSizeMatchType.Scale, Width = 550, Height = 200 }
                },
                ExactTitleMatch = false,
                ExactClassNameMatch = false
            };

            // 外部课堂软件桌面悬浮窗（父规则）
            _interceptRules[InterceptType.SeewoPincoSideBarFloating] = new InterceptRule
            {
                Type = InterceptType.SeewoPincoSideBarFloating,
                ProcessName = "ClassIn",
                WindowTitlePattern = "希沃品课——appBar",
                ClassNamePattern = "Chrome_WidgetWin_1",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "希沃品课教师端 桌面悬浮窗",
                ParentType = null,
                ChildTypes = new List<InterceptType> { InterceptType.SeewoPincoDrawingFloating, InterceptType.SeewoPincoBoardService },
                HasWindowStyle = true,
                WindowStyle = 0x16CF0000,
                ExactTitleMatch = true,
                ExactClassNameMatch = true
            };

            // 外部课堂软件画笔悬浮窗（子规则）
            _interceptRules[InterceptType.SeewoPincoDrawingFloating] = new InterceptRule
            {
                Type = InterceptType.SeewoPincoDrawingFloating,
                ProcessName = "ClassIn",
                WindowTitlePattern = "希沃品课——integration",
                ClassNamePattern = "Chrome_WidgetWin_1",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "希沃品课教师端 画笔悬浮窗（包括PPT控件）",
                ParentType = InterceptType.SeewoPincoSideBarFloating,
                ChildTypes = new List<InterceptType>(),
                HasWindowStyle = true,
                WindowStyle = 335675392,
                ExactTitleMatch = true,
                ExactClassNameMatch = true
            };

            // 外部课堂软件桌面画板（子规则）
            _interceptRules[InterceptType.SeewoPincoBoardService] = new InterceptRule
            {
                Type = InterceptType.SeewoPincoBoardService,
                ProcessName = "BoardService",
                WindowTitlePattern = "",
                ClassNamePattern = "HwndWrapper[BoardService;;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "希沃品课教师端 桌面画板",
                ParentType = InterceptType.SeewoPincoSideBarFloating,
                ChildTypes = new List<InterceptType>(),
                HasWindowStyle = true,
                WindowStyle = 369623040,
                HasWindowSize = true,
                WindowWidth = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width,
                WindowHeight = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Height,
                ExactTitleMatch = false,
                ExactClassNameMatch = false
            };

            // 外部课堂软件 PPT 小工具
            _interceptRules[InterceptType.SeewoPPTFloating] = new InterceptRule
            {
                Type = InterceptType.SeewoPPTFloating,
                ProcessName = "PPTService",
                WindowTitlePattern = "",
                ClassNamePattern = "HwndWrapper[PPTService.exe;;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "希沃PPT小工具"
            };

            // AiClass 桌面悬浮窗
            _interceptRules[InterceptType.AiClassFloating] = new InterceptRule
            {
                Type = InterceptType.AiClassFloating,
                ProcessName = "ClassIn",
                WindowTitlePattern = "TransparentWindow",
                ClassNamePattern = "UIWndTransparent",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "AiClass 桌面悬浮窗"
            };

            // 鸿合屏幕书写
            _interceptRules[InterceptType.HiteAnnotationFloating] = new InterceptRule
            {
                Type = InterceptType.HiteAnnotationFloating,
                ProcessName = "HiteVision",
                WindowTitlePattern = "HiteAnnotation",
                ClassNamePattern = "Qt5QWindowToolSaveBits",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = AutomationStrings.FloatingInterceptor_App_HiteAnnotation
            };

            // 畅言智慧课堂 主栏悬浮窗（父规则）
            _interceptRules[InterceptType.ChangYanFloating] = new InterceptRule
            {
                Type = InterceptType.ChangYanFloating,
                ProcessName = "ClassIn",
                WindowTitlePattern = "ifly",
                ClassNamePattern = "Qt5QWindowOwnDCIcon",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 主栏悬浮窗",
                ParentType = null,
                ChildTypes = new List<InterceptType>
                {
                    InterceptType.ChangYanBrushSettings,
                    InterceptType.ChangYanSwipeClear,
                    InterceptType.ChangYanInteraction,
                    InterceptType.ChangYanSubjectApp,
                    InterceptType.ChangYanControl,
                    InterceptType.ChangYanCommonTools,
                    InterceptType.ChangYanSceneToolbar,
                    InterceptType.ChangYanDrawWindow
                }
            };

            // 畅言智慧课堂 画笔设置（子规则）
            _interceptRules[InterceptType.ChangYanBrushSettings] = new InterceptRule
            {
                Type = InterceptType.ChangYanBrushSettings,
                ProcessName = "ClassIn",
                WindowTitlePattern = "画笔设置",
                ClassNamePattern = "Qt5QWindowOwnDCIcon",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 画笔设置",
                ParentType = InterceptType.ChangYanFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 滑动清除（子规则）
            _interceptRules[InterceptType.ChangYanSwipeClear] = new InterceptRule
            {
                Type = InterceptType.ChangYanSwipeClear,
                ProcessName = "ClassIn",
                WindowTitlePattern = "滑动清除",
                ClassNamePattern = "Qt5QWindowOwnDCIcon",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 滑动清除",
                ParentType = InterceptType.ChangYanFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 互动（子规则）
            _interceptRules[InterceptType.ChangYanInteraction] = new InterceptRule
            {
                Type = InterceptType.ChangYanInteraction,
                ProcessName = "ClassIn",
                WindowTitlePattern = "互动",
                ClassNamePattern = "Qt5QWindowOwnDCIcon",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 互动",
                ParentType = InterceptType.ChangYanFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 学科应用（子规则）
            _interceptRules[InterceptType.ChangYanSubjectApp] = new InterceptRule
            {
                Type = InterceptType.ChangYanSubjectApp,
                ProcessName = "ClassIn",
                WindowTitlePattern = "学科应用",
                ClassNamePattern = "Qt5QWindowOwnDCIcon",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 学科应用",
                ParentType = InterceptType.ChangYanFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 管控（子规则）
            _interceptRules[InterceptType.ChangYanControl] = new InterceptRule
            {
                Type = InterceptType.ChangYanControl,
                ProcessName = "ClassIn",
                WindowTitlePattern = "管控",
                ClassNamePattern = "Qt5QWindowOwnDCIcon",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 管控",
                ParentType = InterceptType.ChangYanFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 通用工具（子规则）
            _interceptRules[InterceptType.ChangYanCommonTools] = new InterceptRule
            {
                Type = InterceptType.ChangYanCommonTools,
                ProcessName = "ClassIn",
                WindowTitlePattern = "通用工具",
                ClassNamePattern = "Qt5QWindowOwnDCIcon",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 通用工具",
                ParentType = InterceptType.ChangYanFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 场景工具栏（子规则）
            _interceptRules[InterceptType.ChangYanSceneToolbar] = new InterceptRule
            {
                Type = InterceptType.ChangYanSceneToolbar,
                ProcessName = "ClassIn",
                WindowTitlePattern = "SceneToolbar",
                ClassNamePattern = "Qt5QWindowOwnDCIcon",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 场景工具栏",
                ParentType = InterceptType.ChangYanFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 绘制窗口（子规则）
            _interceptRules[InterceptType.ChangYanDrawWindow] = new InterceptRule
            {
                Type = InterceptType.ChangYanDrawWindow,
                ProcessName = "ClassIn",
                WindowTitlePattern = "DrawWindow",
                ClassNamePattern = "Qt5QWindowToolSaveBits",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 绘制窗口",
                ParentType = InterceptType.ChangYanFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 PPT悬浮窗
            _interceptRules[InterceptType.ChangYanPPTFloating] = new InterceptRule
            {
                Type = InterceptType.ChangYanPPTFloating,
                ProcessName = "ClassIn",
                WindowTitlePattern = "Exch",
                ClassNamePattern = "Qt5QWindowToolSaveBitsOwnDC",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 PPT悬浮窗",
                ParentType = null,
                ChildTypes = new List<InterceptType> { InterceptType.ChangYanPPTPageControl, InterceptType.ChangYanPPTGoBack, InterceptType.ChangYanPPTPreview }
            };

            // 畅言智慧课堂 PPT页面控制（子规则）
            _interceptRules[InterceptType.ChangYanPPTPageControl] = new InterceptRule
            {
                Type = InterceptType.ChangYanPPTPageControl,
                ProcessName = "ClassIn",
                WindowTitlePattern = "PageCtl",
                ClassNamePattern = "Qt5QWindowToolSaveBitsOwnDC",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 PPT页面控制",
                ParentType = InterceptType.ChangYanPPTFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 PPT返回（子规则）
            _interceptRules[InterceptType.ChangYanPPTGoBack] = new InterceptRule
            {
                Type = InterceptType.ChangYanPPTGoBack,
                ProcessName = "ClassIn",
                WindowTitlePattern = "Goback",
                ClassNamePattern = "Qt5QWindowToolSaveBitsOwnDC",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 PPT返回",
                ParentType = InterceptType.ChangYanPPTFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 畅言智慧课堂 PPT预览（子规则）
            _interceptRules[InterceptType.ChangYanPPTPreview] = new InterceptRule
            {
                Type = InterceptType.ChangYanPPTPreview,
                ProcessName = "ClassIn",
                WindowTitlePattern = "Preview",
                ClassNamePattern = "Qt5QWindowToolSaveBitsOwnDC",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "畅言智慧课堂 PPT预览",
                ParentType = InterceptType.ChangYanPPTFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 天喻教育云互动课堂 桌面悬浮窗（父规则）
            _interceptRules[InterceptType.IntelligentClassFloating] = new InterceptRule
            {
                Type = InterceptType.IntelligentClassFloating,
                ProcessName = "IntelligentClassApp",
                WindowTitlePattern = "桌面小工具 - 互动课堂",
                ClassNamePattern = "HwndWrapper[IntelligentClassApp.exe;;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "天喻教育云互动课堂 桌面悬浮窗（包括PPT控件）",
                ParentType = null,
                ChildTypes = new List<InterceptType> { InterceptType.IntelligentClassPPTFloating }
            };

            // 天喻教育云互动课堂 PPT悬浮窗（子规则）
            _interceptRules[InterceptType.IntelligentClassPPTFloating] = new InterceptRule
            {
                Type = InterceptType.IntelligentClassPPTFloating,
                ProcessName = "IntelligentClass",
                ProcessNameAliases = new List<string> { "POWERPNT" },
                WindowTitlePattern = "",
                ClassNamePattern = "HwndWrapper[IntelligentClass.Office.PowerPoint.vsto|vstolocal;VSTA_Main;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "天喻教育云互动课堂 PPT悬浮窗",
                ParentType = InterceptType.IntelligentClassFloating,
                ChildTypes = new List<InterceptType>()
            };

            // 外部桌面画笔悬浮窗
            _interceptRules[InterceptType.SeewoDesktopAnnotationFloating] = new InterceptRule
            {
                Type = InterceptType.SeewoDesktopAnnotationFloating,
                ProcessName = "DesktopAnnotation",
                WindowTitlePattern = "",
                ClassNamePattern = "HwndWrapper[DesktopAnnotation.exe;;",
                IsEnabled = true,
                RequiresAdmin = false,
                Description = "希沃桌面 画笔悬浮窗"
            };

            // 外部桌面侧栏悬浮窗
            _interceptRules[InterceptType.SeewoDesktopSideBarFloating] = new InterceptRule
            {
                Type = InterceptType.SeewoDesktopSideBarFloating,
                ProcessName = "ResidentSideBar",
                WindowTitlePattern = "ResidentSideBar",
                ClassNamePattern = "HwndWrapper[ResidentSideBar.exe;;",
                IsEnabled = true,
                RequiresAdmin = true,
                Description = "希沃桌面 侧栏悬浮窗"
            };

        }

        #endregion

        #region 公共方法

        /// <summary>
        /// 启动拦截器
        /// </summary>
        public void Start(int scanIntervalMs = 5000)
        {
            if (_isRunning) return;

            _isRunning = true;
            _scanTimer.Change(0, Math.Max(scanIntervalMs, 2000));
        }

        /// <summary>
        /// 停止拦截器
        /// </summary>
        public void Stop()
        {
            if (!_isRunning) return;

            _isRunning = false;
            _scanTimer.Change(Timeout.Infinite, Timeout.Infinite);

            // 自动更新重启时由新进程接管拦截，避免旧进程退出瞬间把目标窗口恢复并抢到前台。
            if (!App.IsUpdateInstalling)
            {
                RestoreAllWindows();
            }
            else
            {
                LogHelper.WriteLogToFile("自动更新期间跳过恢复悬浮窗", LogHelper.LogType.Trace);
            }
        }

        /// <summary>
        /// 设置拦截规则
        /// </summary>
        public void SetInterceptRule(InterceptType type, bool enabled)
        {
            if (_interceptRules.ContainsKey(type))
            {
                var rule = _interceptRules[type];
                rule.IsEnabled = enabled;

                // 如果规则被禁用，恢复相关的被拦截窗口
                if (!enabled)
                {
                    RestoreWindowsByType(type);
                }

                // 如果是父规则被禁用，则禁用所有子规则
                if (!enabled && rule.ChildTypes.Count > 0)
                {
                    foreach (var childType in rule.ChildTypes)
                    {
                        if (_interceptRules.ContainsKey(childType))
                        {
                            _interceptRules[childType].IsEnabled = false;
                            RestoreWindowsByType(childType);
                        }
                    }
                }
                // 如果是父规则被启用，则启用所有子规则
                else if (enabled && rule.ChildTypes.Count > 0)
                {
                    foreach (var childType in rule.ChildTypes)
                    {
                        if (_interceptRules.ContainsKey(childType))
                        {
                            _interceptRules[childType].IsEnabled = true;
                        }
                    }
                }
                // 如果是子规则被禁用，检查是否需要禁用父规则
                else if (!enabled && rule.ParentType.HasValue)
                {
                    var parentRule = _interceptRules[rule.ParentType.Value];
                    // 检查是否还有其他启用的子规则
                    bool hasEnabledChildren = parentRule.ChildTypes.Any(childType =>
                        _interceptRules.ContainsKey(childType) && _interceptRules[childType].IsEnabled);

                    // 如果没有启用的子规则，则禁用父规则
                    if (!hasEnabledChildren)
                    {
                        parentRule.IsEnabled = false;
                    }
                }
                // 如果是子规则被启用，则启用父规则
                else if (enabled && rule.ParentType.HasValue)
                {
                    var parentRule = _interceptRules[rule.ParentType.Value];
                    parentRule.IsEnabled = true;
                }
            }
        }

        /// <summary>
        /// 获取拦截规则
        /// </summary>
        public InterceptRule GetInterceptRule(InterceptType type)
        {
            return _interceptRules.ContainsKey(type) ? _interceptRules[type] : null;
        }

        /// <summary>
        /// 获取所有拦截规则
        /// </summary>
        public Dictionary<InterceptType, InterceptRule> GetAllRules()
        {
            return new Dictionary<InterceptType, InterceptRule>(_interceptRules);
        }

        /// <summary>
        /// 获取当前被拦截的窗口数量
        /// </summary>
        public int GetInterceptedWindowsCount()
        {
            return _interceptedWindows.Count;
        }

        /// <summary>
        /// 手动扫描一次
        /// </summary>
        public void ScanOnce()
        {
            ScanForWindows(null);
        }

        /// <summary>
        /// 恢复所有被拦截的窗口
        /// </summary>
        public void RestoreAllWindows()
        {
            lock (_scanLock)
            {
                var windowsToRestore = new List<IntPtr>(_interceptedWindows.Keys);
                var restoredCount = 0;

                foreach (var hWnd in windowsToRestore)
                {
                    if (RestoreWindow(new HWND(hWnd)))
                    {
                        restoredCount++;
                    }
                }
            }
        }

        /// <summary>
        /// 恢复指定类型的被拦截窗口
        /// </summary>
        public void RestoreWindowsByType(InterceptType type)
        {
            lock (_scanLock)
            {
                var windowsToRestore = new List<IntPtr>();
                foreach (var kvp in _interceptedWindows)
                {
                    if (kvp.Value == type)
                    {
                        windowsToRestore.Add(kvp.Key);
                    }
                }

                var restoredCount = 0;
                foreach (var hWnd in windowsToRestore)
                {
                    if (RestoreWindow(new HWND(hWnd)))
                    {
                        restoredCount++;
                    }
                }
            }
        }

        /// <summary>
        /// 恢复指定窗口
        /// </summary>
        public bool RestoreWindow(IntPtr hWnd)
        {
            if (!_interceptedWindows.ContainsKey(hWnd)) return false;

            var interceptType = _interceptedWindows[hWnd];
            var hwnd = new HWND(hWnd);

            if (PInvoke.IsWindow(hwnd))
            {
                // 如果之前为了隐藏移出过屏幕可视区，恢复其原始坐标与大小
                if (_originalWindowBounds.TryGetValue(hWnd, out var origRect))
                {
                    int width = origRect.right - origRect.left;
                    int height = origRect.bottom - origRect.top;
                    PInvoke.SetWindowPos(hwnd, HWND.Null, origRect.left, origRect.top, width, height,
                        SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                        SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
                    _originalWindowBounds.Remove(hWnd);
                }

                // 恢复显示但不抢前台，也不改变窗口原有的 Z 序
                PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_RESTORE);
                PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
                PInvoke.SetWindowPos(hwnd, HWND.Null, 0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                    SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                    SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);

                _interceptedWindows.Remove(hWnd);

                WindowRestored?.Invoke(this, new WindowRestoredEventArgs
                {
                    WindowHandle = hWnd,
                    InterceptType = interceptType
                });

                return true;
            }

            _interceptedWindows.Remove(hWnd);
            _originalWindowBounds.Remove(hWnd);
            return false;
        }

        #endregion

        #region 私有方法

        /// <summary>
        /// 清理无效的窗口句柄
        /// </summary>
        private void CleanupInvalidWindows()
        {
            var invalidWindows = new List<IntPtr>();

            foreach (var kvp in _interceptedWindows)
            {
                var hWnd = kvp.Key;
                if (!PInvoke.IsWindow(new HWND(hWnd)))
                {
                    invalidWindows.Add(hWnd);
                }
            }
            foreach (var hWnd in invalidWindows)
            {
                _interceptedWindows.Remove(hWnd);
                _originalWindowBounds.Remove(hWnd);
            }

            var invalidFailed = _failedWindows.Keys.Where(h => !PInvoke.IsWindow(new HWND(h))).ToList();
            foreach (var h in invalidFailed)
            {
                _failedWindows.Remove(h);
            }
        }

        private void ScanForWindows(object state)
        {
            // Timer 会在线程池上调度回调。扫描耗时超过间隔时，不等待锁，
            // 直接丢弃重叠 tick，避免线程池线程排队等待同一把扫描锁。
            if (!_isRunning || !Monitor.TryEnter(_scanLock))
                return;

            try
            {
                if (!_isRunning) return;

                try
                {
                    var interceptedCount = 0;
                    CleanupInvalidWindows();

                    // 重置所有规则的发现状态，并清空本轮进程名缓存。
                    foreach (var rule in _interceptRules.Values)
                    {
                        rule.FoundWindows.Clear();
                        rule.foundHwnd = false;
                        rule.outHwnd = IntPtr.Zero;
                    }

                    _processNameCache.Clear();

                    // EnumWindows 仅枚举顶层窗口；每个顶层窗口的后代由独立回调枚举一次。
                    PInvoke.EnumWindows(EnumWindowsCallback, IntPtr.Zero);

                    // 处理找到的窗口
                    foreach (var rule in _interceptRules.Values)
                    {
                        if (!rule.IsEnabled || rule.FoundWindows.Count == 0) continue;

                        foreach (var hWnd in rule.FoundWindows)
                        {
                            // 若处于失败冷却期，跳过重试以防日志刷屏
                            if (_failedWindows.TryGetValue(hWnd, out var failState) && DateTime.UtcNow < failState.NextRetryUtc)
                            {
                                continue;
                            }

                            bool shouldIntercept = !_interceptedWindows.ContainsKey(hWnd) ||
                                                 (_interceptedWindows.ContainsKey(hWnd) && IsWindowVisibleToUser(new HWND(hWnd)));

                            if (shouldIntercept)
                            {
                                InterceptWindow(hWnd, rule);
                                interceptedCount++;
                            }
                        }
                    }

                    // 更新统计
                    if (interceptedCount == 0)
                    {
                        _consecutiveEmptyScans++;
                    }
                    else
                    {
                        _consecutiveEmptyScans = 0;
                        _lastSuccessfulScan = DateTime.Now;
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"扫描窗口时发生错误: {ex.Message}", LogHelper.LogType.Error);
                    _consecutiveEmptyScans++;
                }
            }
            finally
            {
                Monitor.Exit(_scanLock);
            }
        }


        private BOOL EnumWindowsCallback(HWND hWnd, LPARAM lParam)
        {
            try
            {
                // EnumChildWindows 会递归枚举该顶层窗口的全部后代。
                // 子窗口回调只处理当前句柄，不再递归调用 EnumChildWindows。
                // 保持原实现的后序处理顺序：先处理后代，再处理当前顶层窗口。
                PInvoke.EnumChildWindows(hWnd, EnumChildWindowsCallback, lParam);
                ProcessWindowForRules(hWnd);
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"枚举顶层窗口时发生错误: {ex.Message}", LogHelper.LogType.Error);
                return true;
            }
        }

        private BOOL EnumChildWindowsCallback(HWND hWnd, LPARAM lParam)
        {
            try
            {
                ProcessWindowForRules(hWnd);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"枚举子窗口时发生错误: {ex.Message}", LogHelper.LogType.Error);
            }

            return true;
        }

        private void ProcessWindowForRules(HWND hWnd)
        {
            // 基本检查
            if (!PInvoke.IsWindow(hWnd) || !PInvoke.IsWindowVisible(hWnd))
                return;

            string cachedClassName = null;
            string cachedWindowTitle = null;
            string cachedProcessName = null;
            bool hasProcessName = false;

            foreach (var rule in _interceptRules.Values)
            {
                if (!rule.IsEnabled) continue;

                if (MatchesRulePrecise(hWnd, rule, ref cachedClassName, ref cachedWindowTitle, ref cachedProcessName, ref hasProcessName))
                {
                    IntPtr windowHandle = hWnd;
                    if (rule.FoundWindows.Add(windowHandle))
                    {
                        // 保留首个命中句柄供现有诊断/调用方使用，同时收集同一规则的全部窗口。
                        rule.outHwnd = rule.outHwnd == IntPtr.Zero ? windowHandle : rule.outHwnd;
                        rule.foundHwnd = true;
                    }
                }
            }
        }

        private WindowInfo GetWindowInfo(IntPtr hWnd)
        {
            try
            {
                HWND hwnd = new HWND(hWnd);
                // 获取进程ID
                PInvoke.GetWindowThreadProcessId(hwnd, out uint processId);
                if (processId == 0) return null;

                // 获取进程信息
                using var process = Process.GetProcessById((int)processId);
                if (process == null) return null;

                // 获取窗口标题
                var windowTitle = ReadWindowText(hwnd);

                // 获取窗口类名
                var className = ReadWindowClassName(hwnd);

                return new WindowInfo
                {
                    Handle = hWnd,
                    ProcessId = processId,
                    ProcessName = process.ProcessName,
                    WindowTitle = windowTitle,
                    ClassName = className,
                    Process = null
                };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 精确匹配规则
        /// </summary>
        private bool MatchesRulePrecise(IntPtr hWnd, InterceptRule rule)
        {
            string cachedClassName = null;
            string cachedWindowTitle = null;
            string cachedProcessName = null;
            bool hasProcessName = false;
            return MatchesRulePrecise(hWnd, rule, ref cachedClassName, ref cachedWindowTitle, ref cachedProcessName, ref hasProcessName);
        }

        private bool MatchesRulePrecise(
            IntPtr hWnd,
            InterceptRule rule,
            ref string cachedClassName,
            ref string cachedWindowTitle,
            ref string cachedProcessName,
            ref bool hasProcessName)
        {
            try
            {
                HWND hwnd = new HWND(hWnd);
                if (!PInvoke.IsWindow(hwnd)) return false;

                // 先检查类名和标题，尽可能在访问进程信息前排除无关窗口。
                if (!string.IsNullOrEmpty(rule.ClassNamePattern))
                {
                    var classNameStr = cachedClassName ??= ReadWindowClassName(hwnd);

                    if (rule.ExactClassNameMatch)
                    {
                        if (!classNameStr.Equals(rule.ClassNamePattern, StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                    else if (!classNameStr.Contains(rule.ClassNamePattern, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                if (!string.IsNullOrEmpty(rule.WindowTitlePattern))
                {
                    var titleStr = cachedWindowTitle ??= ReadWindowText(hwnd);

                    if (rule.ExactTitleMatch)
                    {
                        if (!titleStr.Equals(rule.WindowTitlePattern, StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                    else if (!titleStr.Contains(rule.WindowTitlePattern, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                // 仅对通过类名/标题筛选的窗口查询进程名；同一 PID 在本轮扫描中只查询一次。
                if (!string.IsNullOrEmpty(rule.ProcessName))
                {
                    if (!hasProcessName)
                    {
                        cachedProcessName = GetWindowProcessName(hwnd);
                        hasProcessName = true;
                    }
                    var processName = cachedProcessName;
                    bool processMatched = string.Equals(processName, rule.ProcessName, StringComparison.OrdinalIgnoreCase)
                        || rule.ProcessNameAliases.Any(alias =>
                            string.Equals(processName, alias, StringComparison.OrdinalIgnoreCase));
                    if (!processMatched)
                        return false;
                }

                // 检查窗口样式
                if (rule.HasWindowStyle)
                {
                    var style = unchecked((uint)PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE));
                    if (rule.StyleMatchType == WindowStyleMatchType.Subset)
                    {
                        if ((style & rule.WindowStyle) != rule.WindowStyle)
                            return false;
                    }
                    else if (style != rule.WindowStyle)
                    {
                        return false;
                    }
                }

                // 同一规则可配置多个尺寸变体。注意：悬浮窗规则严禁加入 FullScreen 变体，
                // 全屏尺寸是主窗口的特征，加入会把主程序窗口一并隐藏。
                if (rule.WindowSizeMatches != null && rule.WindowSizeMatches.Count > 0)
                {
                    return rule.WindowSizeMatches.Any(windowSize => MatchesWindowSize(hwnd, windowSize));
                }

                // 兼容旧规则：先精确匹配，再按当前 DPI 尝试匹配。
                if (rule.HasWindowSize)
                {
                    var exactSize = new WindowSizeMatch
                    {
                        MatchType = WindowSizeMatchType.Exact,
                        Width = rule.WindowWidth,
                        Height = rule.WindowHeight
                    };
                    var dpiSize = new WindowSizeMatch
                    {
                        MatchType = WindowSizeMatchType.DpiScale,
                        Width = rule.WindowWidth,
                        Height = rule.WindowHeight
                    };
                    return MatchesWindowSize(hwnd, exactSize) || MatchesWindowSize(hwnd, dpiSize);
                }

                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"精确匹配规则时发生错误: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        private bool MatchesWindowSize(HWND hwnd, WindowSizeMatch windowSize)
        {
            if (!TryGetWindowBounds(hwnd, out var rect)) return false;

            int width = rect.right - rect.left;
            int height = rect.bottom - rect.top;
            if (width <= 0 || height <= 0) return false;

            switch (windowSize.MatchType)
            {
                case WindowSizeMatchType.Exact:
                    return width == windowSize.Width && height == windowSize.Height;

                case WindowSizeMatchType.Scale:
                    if (windowSize.Width <= 0 || windowSize.Height <= 0) return false;
                    double widthRatio = (double)width / windowSize.Width;
                    double heightRatio = (double)height / windowSize.Height;
                    return Math.Abs(widthRatio - heightRatio) <= 0.03d;

                case WindowSizeMatchType.DpiScale:
                    if (windowSize.Width <= 0 || windowSize.Height <= 0) return false;

                    var hdc = PInvoke.GetDC(hwnd);
                    if (hdc == IntPtr.Zero) return false;
                    try
                    {
                        var horizontalDpi = PInvoke.GetDeviceCaps(hdc, GET_DEVICE_CAPS_INDEX.LOGPIXELSX);
                        var verticalDpi = PInvoke.GetDeviceCaps(hdc, GET_DEVICE_CAPS_INDEX.LOGPIXELSY);
                        var scale = (horizontalDpi + verticalDpi) / 2.0f / 96.0f;
                        var scaledWidth = (int)(windowSize.Width * scale);
                        var scaledHeight = (int)(windowSize.Height * scale);
                        // 容差 2px：覆盖目标窗口 SetWindowPos 的整数取整误差。
                        return Math.Abs(scaledWidth - width) <= 2 && Math.Abs(scaledHeight - height) <= 2;
                    }
                    finally
                    {
                        PInvoke.ReleaseDC(hwnd, hdc);
                    }

                case WindowSizeMatchType.FullScreen:
                    var screen = System.Windows.Forms.Screen.FromHandle((IntPtr)hwnd);
                    return width == screen.Bounds.Width && height == screen.Bounds.Height;

                case WindowSizeMatchType.FullHeight:
                    var heightScreen = System.Windows.Forms.Screen.FromHandle((IntPtr)hwnd);
                    return height == heightScreen.Bounds.Height;

                case WindowSizeMatchType.FullWidth:
                    var widthScreen = System.Windows.Forms.Screen.FromHandle((IntPtr)hwnd);
                    return width == widthScreen.Bounds.Width;

                default:
                    return false;
            }
        }

        private static bool TryGetWindowBounds(HWND hwnd, out RECT rect)
        {
            RECT frameRect = default;
            if (PInvoke.DwmGetWindowAttribute(
                    hwnd,
                    DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS,
                    MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref frameRect, 1))) == 0)
            {
                if (frameRect.right > frameRect.left && frameRect.bottom > frameRect.top)
                {
                    rect = frameRect;
                    return true;
                }
            }

            return PInvoke.GetWindowRect(hwnd, out rect);
        }

        private string GetWindowProcessName(HWND hwnd)
        {
            PInvoke.GetWindowThreadProcessId(hwnd, out uint processId);
            if (processId == 0) return string.Empty;

            if (_processNameCache.TryGetValue(processId, out var cachedProcessName))
                return cachedProcessName;

            string processName;
            try
            {
                using var process = Process.GetProcessById((int)processId);
                processName = process.ProcessName;
            }
            catch
            {
                processName = string.Empty;
            }

            _processNameCache[processId] = processName;
            return processName;
        }

        private string ReadWindowText(HWND hwnd)
        {
            Span<char> buffer = stackalloc char[256];
            int length = PInvoke.GetWindowText(hwnd, buffer);
            if (length <= 0) return string.Empty;
            return new string(buffer.Slice(0, Math.Min(length, buffer.Length)));
        }

        private string ReadWindowClassName(HWND hwnd)
        {
            Span<char> buffer = stackalloc char[256];
            int length = PInvoke.GetClassName(hwnd, buffer);
            if (length <= 0) return string.Empty;
            return new string(buffer.Slice(0, Math.Min(length, buffer.Length)));
        }

        private bool MatchesRule(WindowInfo windowInfo, InterceptRule rule)
        {
            return MatchesRulePrecise(windowInfo.Handle, rule);
        }

        /// <summary>
        /// 判断窗口是否真正暴露给用户：需同时满足 WS_VISIBLE 且未被最小化，且未被移出屏幕可视范围。
        /// 被 SW_FORCEMINIMIZE 处理过的窗口仍保留 WS_VISIBLE，但用户已看不到它。
        /// </summary>
        private static bool IsWindowVisibleToUser(HWND hwnd)
        {
            if (!PInvoke.IsWindow(hwnd) || !PInvoke.IsWindowVisible(hwnd) || PInvoke.IsIconic(hwnd))
                return false;

            // 若窗口已被移出屏幕可视范围（如左上角小于 -10000），对用户而言已不可见
            if (TryGetWindowBounds(hwnd, out var rect))
            {
                if (rect.right <= -10000 || rect.bottom <= -10000 || rect.left <= -10000 || rect.top <= -10000)
                    return false;
            }

            return true;
        }

        private void InterceptWindow(IntPtr hWnd, InterceptRule rule)
        {
            try
            {
                HWND hwnd = new HWND(hWnd);
                if (!PInvoke.IsWindow(hwnd) || !IsWindowVisibleToUser(hwnd))
                {
                    if (_interceptedWindows.ContainsKey(hWnd))
                    {
                        _interceptedWindows.Remove(hWnd);
                        _originalWindowBounds.Remove(hWnd);
                    }
                    _failedWindows.Remove(hWnd);
                    return;
                }

                // 尝试记录原始位置供后续恢复或移出屏幕时使用
                if (!_originalWindowBounds.ContainsKey(hWnd) && TryGetWindowBounds(hwnd, out var currentBounds))
                {
                    if (currentBounds.left > -10000 && currentBounds.top > -10000)
                    {
                        _originalWindowBounds[hWnd] = currentBounds;
                    }
                }

                // 直接隐藏窗口，不发送关闭消息；如果窗口仍报告可见，再用 SetWindowPos 补一次隐藏。
                // 部分悬浮窗（如希沃白板5 的 WPF 悬浮窗）在跨进程调用 ShowWindow 时会异步处理，
                // 单次调用后立即查询 IsWindowVisible 可能仍是 true，因此这里做多次重试。
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_HIDE);
                    if (!PInvoke.IsWindowVisible(hwnd))
                        break;

                    PInvoke.SetWindowPos(hwnd, HWND.Null, 0, 0, 0, 0,
                        SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                        SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                        SET_WINDOW_POS_FLAGS.SWP_HIDEWINDOW);
                    if (!PInvoke.IsWindowVisible(hwnd))
                        break;

                    if (attempt < 2)
                        Thread.Sleep(50);
                }

                // 仍然可见：目标窗口所在线程可能无响应，ShowWindow 的隐藏请求无法完成。
                // SW_FORCEMINIMIZE 明确支持跨线程强制最小化，作为最后手段让窗口离开屏幕；
                // 随后再尝试一次隐藏，能隐藏则彻底隐藏，否则保留最小化状态（同样不可见）。
                if (IsWindowVisibleToUser(hwnd))
                {
                    PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_FORCEMINIMIZE);
                    if (PInvoke.IsIconic(hwnd))
                    {
                        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_HIDE);
                    }
                }

                // 兜底手段：如果无边框浮窗（如希沃无最小化样式的 WPF 浮窗）依然顽固可见，尝试将其移出屏幕可视范围（-32000, -32000）
                if (IsWindowVisibleToUser(hwnd))
                {
                    PInvoke.SetWindowPos(hwnd, HWND.Null, -32000, -32000, 0, 0,
                        SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
                }

                if (IsWindowVisibleToUser(hwnd))
                {
                    int win32Error = Marshal.GetLastWin32Error();
                    if (!_failedWindows.TryGetValue(hWnd, out var failState))
                    {
                        failState = new FailedInterceptState();
                        _failedWindows[hWnd] = failState;
                    }
                    failState.FailureCount++;
                    int cooldownSeconds = failState.FailureCount switch
                    {
                        1 => 30,
                        2 => 60,
                        _ => 180
                    };
                    failState.NextRetryUtc = DateTime.UtcNow.AddSeconds(cooldownSeconds);

                    // 仅在首次失败或达到退避阈值时记录警告日志，杜绝每 2 秒高频刷屏
                    if (failState.FailureCount <= 2 || failState.FailureCount % 10 == 0)
                    {
                        string reason = win32Error == 5
                            ? "拒绝访问 (Win32 Error 5)。目标窗口拥有更高的管理员权限，请尝试以管理员身份运行 Ink Canvas 以完成拦截"
                            : $"Win32错误码: {win32Error}";
                        LogHelper.WriteLogToFile($"隐藏悬浮窗失败: 0x{hWnd.ToInt64():X8} ({rule.Type})，{reason}，将在 {cooldownSeconds} 秒后重试", LogHelper.LogType.Warning);
                    }
                    return;
                }

                // 成功隐藏：清除失败记录，登记到已拦截窗口
                _failedWindows.Remove(hWnd);
                _interceptedWindows[hWnd] = rule.Type;

                // 触发事件
                WindowIntercepted?.Invoke(this, new WindowInterceptedEventArgs
                {
                    WindowHandle = hWnd,
                    InterceptType = rule.Type,
                    Rule = rule,
                    WindowTitle = GetWindowTitle(hWnd)
                });

            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"拦截窗口时发生错误: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private string GetWindowTitle(IntPtr hWnd)
        {
            try
            {
                return ReadWindowText(new HWND(hWnd));
            }
            catch
            {
                return "Unknown";
            }
        }

        private bool IsMainWindow(IntPtr hWnd)
        {
            try
            {
                HWND hwnd = new HWND(hWnd);
                // 检查是否有父窗口
                var parent = PInvoke.GetWindow(hwnd, GET_WINDOW_CMD.GW_OWNER);
                if (parent != IntPtr.Zero) return false;

                // 检查窗口样式
                var style = PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
                var exStyle = PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);

                // 主窗口通常有 WS_CAPTION 和 WS_SYSMENU
                const uint WS_CAPTION = 0x00C00000;
                const uint WS_SYSMENU = 0x00080000;

                if ((style & WS_CAPTION) != 0 && (style & WS_SYSMENU) != 0)
                {
                    return true; // 这可能是主窗口
                }

                // 检查窗口大小，主窗口通常比较大
                //var rect = new ForegroundWindowInfo.RECT();
                PInvoke.GetWindowRect(hwnd, out RECT rect);
                var width = rect.right - rect.left;
                var height = rect.bottom - rect.top;

                // 如果窗口很大，可能是主窗口
                if (width > 800 && height > 600)
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region 辅助类

        private class WindowInfo
        {
            public IntPtr Handle { get; set; }
            public uint ProcessId { get; set; }
            public string ProcessName { get; set; }
            public string WindowTitle { get; set; }
            public string ClassName { get; set; }
            public Process Process { get; set; }
        }

        #endregion

        #region 事件参数类

        public class WindowInterceptedEventArgs : EventArgs
        {
            public IntPtr WindowHandle { get; set; }
            public InterceptType InterceptType { get; set; }
            public InterceptRule Rule { get; set; }
            public string WindowTitle { get; set; }
        }

        public class WindowRestoredEventArgs : EventArgs
        {
            public IntPtr WindowHandle { get; set; }
            public InterceptType InterceptType { get; set; }
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;

            Stop();
            _scanTimer?.Dispose();

            // 自动更新时保持隐藏状态交给新进程接管，正常退出才恢复窗口。
            if (!App.IsUpdateInstalling)
            {
                RestoreAllWindows();
            }

            _disposed = true;
        }

        #endregion
    }
}