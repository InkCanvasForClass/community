using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using HandyControl.Controls;
using HandyControl.Data;
using HandyControl.Themes;
using Ink_Canvas.Helpers;
using AnnouncementService = Ink_Canvas.Helpers.AnnouncementService;
using Ink_Canvas.Plugins;
using Ink_Canvas.Properties;
using Ink_Canvas.SettingsHost;
using Ink_Canvas.Windows.SettingsViews.Handy;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Window = System.Windows.Window;

namespace Ink_Canvas.Windows.SettingsViews
{
    /// <summary>
    /// HandyControls 设置窗口（新壳）。
    /// 只用 WPF 原生 + HandyControls 控件：hc:Window（自绘标题栏）、文字分节导航、
    /// hc:TextBox（搜索）。页面仍由 <see cref="SettingsPageCache"/> 提供，因此与旧 iNKORE 壳共享状态。
    /// </summary>
    public partial class HandySettingsWindow : HandyControl.Controls.Window, ISettingsPageHost
    {
        private readonly Dictionary<string, SettingsNavItem> _navItems =
            new Dictionary<string, SettingsNavItem>(StringComparer.OrdinalIgnoreCase);

        // 文字分节标题 -> 分节容器（插件页动态挂到「插件」分节）。
        private readonly Dictionary<string, StackPanel> _navSections =
            new Dictionary<string, StackPanel>(StringComparer.OrdinalIgnoreCase);

        private readonly List<StackPanel> _navSectionPanels = new List<StackPanel>();

        private readonly List<string> _entryOrder = new List<string>();

        private string _currentPageTag;
        private bool _suppressInitialNavigation;
        private bool _compactNavigationEnabled;
        private bool _isNavCollapsed;
        private List<SettingsSearchEntry> _searchIndex;
        private string _pendingHighlightKey;
        private bool _updateBadgeDismissed;
        private bool _backdropActive;
        private bool _backdropUsesLegacyAccent;
        private string _backdropName;

        // 记录上一次应用的背景，用于区分“用户主动切换”和构造/状态变化时的重应用。
        private bool _backdropAppliedOnce;
        private string _lastBackdropName;

        // 覆盖整个窗口（含标题栏）的过渡层，主题/背景切换时盖住中间帧再淡出。
        private Border _windowTransitionLayer;

        // 背景切换等到过渡层渲染后再执行，避免 DWM 先合成一帧新背景。
        private EventHandler _pendingBackdropApply;

        // 当前实际生效的深浅色；换肤时用来判断要不要播过渡动画。
        private bool _isDarkTheme = true;

        // 窗口级（标题栏、导航区）的低透明度表面覆盖字典，页面各自有一份。
        private ResourceDictionary _windowSurfaceOverrides;

        // 插件设置页由 PluginSettingsNavigationRegistry 在运行期发现：tag -> 页面类型 / 插件实例。
        private readonly Dictionary<string, Type> _dynamicPageTypes =
            new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, PluginInfo> _pluginPageInfos =
            new Dictionary<string, PluginInfo>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _navTitles =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public HandySettingsWindow()
        {
            ApplyApplicationTheme();
            InitializeComponent();
            ApplyHandyWindowStyle();
            ApplySkin();
            SourceInitialized += (_, __) => EnsureWindowHooksApplied();
            ApplyWindowBackdrop(SettingsManager.Settings?.Appearance?.WindowBackdrop);

            // 传统亚克力在构造阶段就会 EnsureHandle 创建句柄，SourceInitialized 已经过去了，
            // 上面的订阅收不到，这里按已存在的句柄再补一次。
            EnsureWindowHooksApplied();

            BuildNavigation();

            AnnouncementService.UnreadCountChanged += UpdateAnnouncementUnreadBadge;
            PluginManager.Instance.PluginLoaded += PluginManager_PluginsChanged;
            PluginManager.Instance.PluginUnloaded += PluginManager_PluginsChanged;

            Loaded += OnLoaded;
            Closed += OnClosed;
            PreviewKeyDown += OnPreviewKeyDown;

            // 彻底无边框：去掉系统标题栏样式，最小化/最大化/关闭全部由 hc 模板自绘。
            // 同时接管最大化尺寸：没有 WS_CAPTION 的窗口默认会铺满整屏，连任务栏一起盖住。
            StateChanged += OnWindowStateChanged;

            // 深浅色热重载：外观页切换主题、以及跟随系统主题变化时实时刷新本窗口。
            SettingsActionHub.ThemeChangeRequested += OnThemeChangeRequested;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        }

        #region ISettingsPageHost

        /// <summary>
        /// 窗口状态变化时补回 DWM 侧背景效果，并还原 hc 的最大化补偿。
        /// hc 的 Padding / 标题栏 +8 是按“最大化矩形比屏幕外扩一圈”设计的；
        /// 本窗口的最大化矩形已收敛到工作区，必须还原这些补偿，否则四周会留出一圈空白。
        /// </summary>
        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized || !_backdropActive) return;

            if (WindowState == WindowState.Maximized)
            {
                Dispatcher.BeginInvoke(new Action(ResetMaximizedLayoutCompensation), DispatcherPriority.Send);
            }

            if (_backdropUsesLegacyAccent)
            {
                // 标准窗口样式下最大化/还原不会丢 AccentPolicy，这里不再重设：
                // AccentPolicy 重设必须先清零，DWM 会顺势合成一帧黑底（表现为闪黑）。
                return;
            }

            // 原生系统背景（Win11）不会随状态变化丢失，只轻量补写一次 DWM 属性。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (WindowState != WindowState.Minimized && _backdropActive)
                {
                    Ink_Canvas.Helpers.WindowBackdropHelper.ReapplyNativeEffect(this, _backdropName);
                }
            }), DispatcherPriority.Loaded);
        }

        /// <summary>
        /// hc 在最大化时会把内容按系统不可见边框厚度内缩，并给标题栏加 8px；
        /// 这里最大化矩形就是工作区本身，需要把这两项补偿还原。
        /// </summary>
        private void ResetMaximizedLayoutCompensation()
        {
            if (WindowState != WindowState.Maximized) return;

            if (Padding != default(Thickness))
            {
                Padding = default(Thickness);
            }

            var normalCaptionHeight = 48.0;
            if (!double.IsNaN(NonClientAreaHeight) && Math.Abs(NonClientAreaHeight - normalCaptionHeight) > 0.5)
            {
                NonClientAreaHeight = normalCaptionHeight;
            }
        }

        public Window HostWindow => this;

        public string CurrentPageTag => _currentPageTag;

        public bool SuppressInitialNavigation
        {
            get => _suppressInitialNavigation;
            set => _suppressInitialNavigation = value;
        }

        public bool CompactNavigationEnabled
        {
            get => _compactNavigationEnabled;
            set
            {
                if (_compactNavigationEnabled == value) return;
                _compactNavigationEnabled = value;
                UpdateNavPaneLayout();
            }
        }

        /// <summary>
        /// 导航栏布局唯一出口：页面要求隐藏时列宽归零真正腾出空间；
        /// 否则按用户折叠状态显示 264px 全量导航或 64px 仅图标导航。
        /// </summary>
        private void UpdateNavPaneLayout()
        {
            if (NavColumn == null || NavPanel == null) return;

            if (_compactNavigationEnabled)
            {
                NavColumn.Width = new GridLength(0);
                NavPanel.Visibility = Visibility.Collapsed;
                return;
            }

            NavPanel.Visibility = Visibility.Visible;
            NavColumn.Width = new GridLength(_isNavCollapsed ? 64 : 264);

            if (SearchBox != null)
                SearchBox.Visibility = _isNavCollapsed ? Visibility.Collapsed : Visibility.Visible;

            foreach (var section in _navSectionPanels)
            {
                if (section.Children.Count > 0 && section.Children[0] is TextBlock header)
                    header.Visibility = _isNavCollapsed ? Visibility.Collapsed : Visibility.Visible;
            }

            foreach (var item in _navItems.Values)
                item.IsCompact = _isNavCollapsed;
            if (FriendlyLinksNavItem != null) FriendlyLinksNavItem.IsCompact = _isNavCollapsed;
            if (AboutNavItem != null) AboutNavItem.IsCompact = _isNavCollapsed;

            NavToggleButton.ToolTip = _isNavCollapsed ? "展开导航栏" : "折叠导航栏";
        }

        private void NavToggleButton_Click(object sender, RoutedEventArgs e)
        {
            _isNavCollapsed = !_isNavCollapsed;
            if (_isNavCollapsed && SearchBox != null && !string.IsNullOrEmpty(SearchBox.Text))
                SearchBox.Text = string.Empty;
            UpdateNavPaneLayout();
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (RootFrame != null && RootFrame.CanGoBack)
                RootFrame.GoBack();
            else
                Close();
        }

        public void NavigateToPage(string pageTag)
        {
            if (string.IsNullOrEmpty(pageTag)) return;
            if (string.Equals(_currentPageTag, pageTag, StringComparison.OrdinalIgnoreCase)) return;

            if (!TryGetPageType(pageTag, out var pageType))
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 找不到页面类型 [{pageTag}]", LogHelper.LogType.Warning);
                return;
            }

            try
            {
                var page = SettingsPageCache.GetOrCreate(pageTag, pageType);
                if (page is Ink_Canvas.Windows.SettingsViews.Pages.PluginSettingsPage pluginSettingsPage &&
                    _pluginPageInfos.TryGetValue(pageTag, out var pluginInfo))
                {
                    pluginSettingsPage.CurrentPlugin = pluginInfo;
                }

                _currentPageTag = pageTag;
                RootFrame.Navigate(page);

                SelectNavigationItem(pageTag);

                if (string.Equals(pageTag, "UpdatePage", StringComparison.OrdinalIgnoreCase) && !_updateBadgeDismissed)
                {
                    _updateBadgeDismissed = true;
                    UpdateUpdateBadgeVisibility();
                }

                ApplyPendingHighlight();

                if (page is Ink_Canvas.Windows.SettingsViews.Pages.FloatingBarThemePage)
                {
                    RefreshFloatingBarThemePage();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 导航到 {pageTag} 失败: {ex}", LogHelper.LogType.Error);
            }
        }

        public void SelectNavigationItem(string pageTag)
        {
            if (string.IsNullOrEmpty(pageTag) || _navItems.Count == 0) return;

            SettingsNavItem selectedItem = null;
            foreach (var pair in _navItems)
            {
                var selected = string.Equals(pair.Key, pageTag, StringComparison.OrdinalIgnoreCase);
                if (pair.Value.IsSelected != selected)
                {
                    pair.Value.IsSelected = selected;
                }

                if (selected)
                {
                    selectedItem = pair.Value;
                }
            }

            // 页面可能在滚动区外（尤其触摸屏），导航时把选中项带回可视区。
            selectedItem?.BringIntoView();
        }

        public void SetPendingHighlightKey(string key)
        {
            _pendingHighlightKey = key;
            if (IsLoaded)
            {
                ApplyPendingHighlight();
            }
        }

        /// <summary>
        /// 滚动到目标设置项并临时高亮：先按 <see cref="SettingsNavigator.SettingsKey"/> 匹配，
        /// 再退回元素名/Tag 与卡片标题。深链接 icc://settings/&lt;Page&gt;?key=... 走这里。
        /// </summary>
        public void HighlightSetting(string settingKey)
        {
            if (string.IsNullOrEmpty(settingKey) || RootFrame?.Content is not FrameworkElement root)
            {
                return;
            }

            try
            {
                FrameworkElement match = null;
                foreach (var node in EnumerateLogicalDescendants(root))
                {
                    if (node is not FrameworkElement element) continue;

                    var key = SettingsNavigator.GetSettingsKey(element);
                    if (string.Equals(key, settingKey, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(element.Name, settingKey, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(element.Tag as string, settingKey, StringComparison.OrdinalIgnoreCase))
                    {
                        match = element;
                        break;
                    }
                }

                match ??= FindSettingsElementByHeader(root, settingKey);

                if (match != null)
                {
                    HighlightHelper.Flash(match);
                }
                else
                {
                    LogHelper.WriteLogToFile($"[Settings/Handy] 未在当前页找到设置项 [{settingKey}]", LogHelper.LogType.Info);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 高亮设置项失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        private static FrameworkElement FindSettingsElementByHeader(DependencyObject root, string settingKey)
        {
            foreach (var node in EnumerateLogicalDescendants(root))
            {
                if (node is SettingsCard card &&
                    string.Equals((card.Header as string)?.Trim(), settingKey, StringComparison.OrdinalIgnoreCase))
                {
                    return card;
                }

                if (node is SettingsExpander expander &&
                    string.Equals((expander.Header as string)?.Trim(), settingKey, StringComparison.OrdinalIgnoreCase))
                {
                    return expander;
                }
            }

            return null;
        }

        private static IEnumerable<DependencyObject> EnumerateLogicalDescendants(DependencyObject root)
        {
            if (root == null) yield break;

            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                yield return node;
                foreach (var child in LogicalTreeHelper.GetChildren(node))
                {
                    if (child is DependencyObject dependencyObject)
                    {
                        stack.Push(dependencyObject);
                    }
                }
            }
        }

        /// <summary>外部（主题市场）安装/删除主题后，刷新当前显示的浮动栏主题页。</summary>
        public void RefreshFloatingBarThemePage()
        {
            try
            {
                if (RootFrame?.Content is Ink_Canvas.Windows.SettingsViews.Pages.FloatingBarThemePage page)
                {
                    page.RefreshThemes();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 刷新浮动栏主题页失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        public void RefreshTheme()
        {
            ApplySkin();
        }

        /// <summary>
        /// 应用窗口系统背景：HandyControls 自带 DWM 背景支持（BackdropType）；
        /// 非 Disable 时把窗口自身背景设为透明，让 Mica/Acrylic 透出来。
        /// </summary>
        public void ApplyWindowBackdrop(string backdropName)
        {
            var normalizedName = string.IsNullOrWhiteSpace(backdropName) ? "None" : backdropName;

            // 亚克力（自动）在 Win11 实际就是原生亚克力（= 亚克力 11），在 Win10 实际是传统亚克力
            // （= 亚克力 10）。底层效果完全一样时只同步选项名，不重铺过渡层、不重建 WindowChrome，
            // 否则每次切换都会闪一下黑帧。
            if (_backdropAppliedOnce &&
                !string.IsNullOrEmpty(_backdropName) &&
                string.Equals(
                    Ink_Canvas.Helpers.WindowBackdropHelper.GetEffectiveBackdropKey(_backdropName, _isDarkTheme),
                    Ink_Canvas.Helpers.WindowBackdropHelper.GetEffectiveBackdropKey(normalizedName, _isDarkTheme),
                    StringComparison.Ordinal))
            {
                _backdropName = normalizedName;
                _lastBackdropName = normalizedName;
                return;
            }

            // 背景样式涉及 DWM 背景、窗口底色、页面表面画刷三层同时变化，不同步时会出现硬切。
            // 只有用户主动切换样式时才铺一层旧底色淡出；构造、状态变化的重应用不做动画。
            if (_backdropAppliedOnce &&
                !string.Equals(_lastBackdropName, normalizedName, StringComparison.OrdinalIgnoreCase))
            {
                _lastBackdropName = normalizedName;
                ShowWindowTransition(GetThemeTransitionTint(_isDarkTheme));

                // 等过渡层真正渲染上屏后再切换背景，切换完立刻开始淡出：
                // Rendering 在渲染前触发，再排一个低于渲染优先级的任务，保证执行时层已可见。
                if (_pendingBackdropApply != null)
                {
                    CompositionTarget.Rendering -= _pendingBackdropApply;
                }

                _pendingBackdropApply = (sender, args) =>
                {
                    CompositionTarget.Rendering -= _pendingBackdropApply;
                    _pendingBackdropApply = null;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        ApplyWindowBackdropCore(normalizedName);
                        FadeWindowTransition();
                    }), DispatcherPriority.Loaded);
                };
                CompositionTarget.Rendering += _pendingBackdropApply;
                return;
            }

            _backdropAppliedOnce = true;
            _lastBackdropName = normalizedName;
            ApplyWindowBackdropCore(normalizedName);
        }

        private void ApplyWindowBackdropCore(string backdropName)
        {
            try
            {
                // 与 OOBE 共用同一套名称映射：亚克力（自动）优先原生，亚克力 10/模糊强制传统。
                // 只有效果真正生效时才把窗口背景设为透明，否则半透明表面会直接透出 DWM 白底。
                var result = Ink_Canvas.Helpers.WindowBackdropHelper.ApplyBackdrop(
                    this, backdropName, _isDarkTheme);
                _backdropName = backdropName;
                _backdropActive = result.Applied;
                _backdropUsesLegacyAccent = result.UsesLegacyAccent;
                NormalizeWindowChrome();
                EnsureWindowChromeCaption();
                if (!_backdropActive)
                {
                    SetResourceReference(BackgroundProperty, "RegionBrush");
                }
                else
                {
                    Background = Brushes.Transparent;
                }

                RemoveSystemCaption();
                UpdateNavigationBackdrop();
                // 无背景时必须让表面画刷回退到 hc 主题的不透明色，
                // 否则深色主题会叠在半透明层上，窗口颜色发灰。
                SettingsSurfaceResources.ReapplyAll(_isDarkTheme, _backdropActive);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 应用窗口背景失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// hc:Window 的默认样式来自 WindowWin10，而它依赖窗口级 hc:Theme；
        /// XAML 解析时 Style 先于 Window.Resources 求值，静态构造阶段也可能拿不到资源。
        /// 这里在资源加载完成后显式套用一次，避免退回系统标题栏。
        /// </summary>
        private void ApplyHandyWindowStyle()
        {
            if (Style != null) return;
            if (TryFindResource("WindowWin10") is Style windowStyle)
            {
                Style = windowStyle;
                EnsureWindowChromeCaption();
                LogHelper.WriteLogToFile("[Settings/Handy] 已应用 WindowWin10 自定义窗口样式", LogHelper.LogType.Info);
            }
            else
            {
                LogHelper.WriteLogToFile("[Settings/Handy] 未找到 WindowWin10 样式，窗口将使用系统标题栏", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// hc 的 MicaHelper/ApplyWindowChrome 会重建 WindowChrome，可能丢掉 CaptionHeight 绑定；
        /// 这里按 48px 标题栏重新固定标题栏命中高度，并保持玻璃框 -1 让 Mica 生效。
        /// </summary>
        private void EnsureWindowChromeCaption()
        {
            if (Style == null) return;
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            if (chrome == null) return;
            System.Windows.Data.BindingOperations.ClearBinding(chrome, System.Windows.Shell.WindowChrome.CaptionHeightProperty);
            chrome.CaptionHeight = NonClientAreaHeight;
            // Mica 需要 DWM 扩展玻璃框（-1），而 Win10 的 AccentPolicy 亚克力必须把玻璃框归零，
            // 否则 DWM 会为可调整大小的窗口画一层不透明系统边框底色，把亚克力整个盖住。
            chrome.GlassFrameThickness = _backdropActive && _backdropUsesLegacyAccent
                ? default(Thickness)
                : new Thickness(-1);
            chrome.ResizeBorderThickness = new Thickness(6);
            // 系统标题栏已经去掉（RemoveSystemCaption），但 DWM 默认仍会在扩展框顶部画一层
            // 标题栏颜色（激活态就是系统强调色 #2475D1，半透明画刷叠上去得到 #225FA4）。
            // 把 DWMWA_CAPTION_COLOR 设成 DWMWA_COLOR_NONE 后 DWM 不再画这层颜色，
            // 标题栏区域就能和正文一样透出 Mica；此时背景画刷必须透明，否则会把 Mica 盖住。
            ApplyCaptionColor();
            if (_backdropActive)
            {
                NonClientAreaBackground = Brushes.Transparent;
            }
            else
            {
                SetResourceReference(NonClientAreaBackgroundProperty, "RegionBrush");
            }
        }

        /// <summary>
        /// 告诉 DWM 不要给标题栏区域画颜色（DWMWA_COLOR_NONE），
        /// 否则窗口激活时扩展框顶部会出现一条系统强调色蓝带，且会把 Mica 挡住。
        /// </summary>
        private void ApplyCaptionColor()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                int colorNone = DWMWA_COLOR_NONE;
                int hr = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref colorNone, sizeof(int));
                if (hr != 0)
                {
                    LogHelper.WriteLogToFile($"[Settings/Handy] 关闭标题栏颜色失败: hr=0x{hr:X8}", LogHelper.LogType.Info);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 关闭标题栏颜色异常: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        /// <summary>
        /// 让 DWM 的深色标志跟着当前主题走。HandyControls 的 MicaHelper 只在
        /// ApplicationTheme 为深色时写 DWMWA_USE_IMMERSIVE_DARK_MODE=1，切回浅色时不会清掉，
        /// Mica 就一直是深色，浅色主题的深色文字压在深色背景上几乎看不见。
        /// </summary>
        private void ApplyDwmDarkMode(bool isDark)
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                int value = isDark ? 1 : 0;
                // 18985 之前的 Win10 只认属性 19，之后才支持 20。
                int attribute = Environment.OSVersion.Version >= new Version(10, 0, 18985)
                    ? DWMWA_USE_IMMERSIVE_DARK_MODE
                    : DWMWA_USE_IMMERSIVE_DARK_MODE_LEGACY;
                int hr = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
                if (hr != 0)
                {
                    LogHelper.WriteLogToFile($"[Settings/Handy] 设置 DWM 深色标志失败: hr=0x{hr:X8}", LogHelper.LogType.Info);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 设置 DWM 深色标志异常: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        private static SolidColorBrush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// 取主题画刷的颜色、替换 alpha，用于让标题栏/导航区域半透明透出 Mica。
        /// </summary>
        private Brush CreateTranslucentBrush(string key, byte alpha)
        {
            if (TryFindResource(key) is SolidColorBrush brush)
            {
                var c = brush.Color;
                return FreezeBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            }

            return Brushes.Transparent;
        }

        /// <summary>
        /// 卡片/展开分组的半透明表面。写在 App 级资源里，Frame 内的设置页才能解析到；
        /// 深浅色切换时重算，让 Mica 从卡片背后透出来。
        /// </summary>
        private static void UpdateSurfaceBrushes(bool isDark)
        {
            var app = Application.Current;
            if (app == null) return;

            // 卡片也压到很低的不透明度：深色 5%/10%，浅色 18%/28%，让 Mica 从卡片背后透出来。
            app.Resources["SettingsCardSurfaceBrush"] = isDark
                ? FreezeBrush(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF))
                : FreezeBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
            app.Resources["SettingsCardHoverBrush"] = isDark
                ? FreezeBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))
                : FreezeBrush(Color.FromArgb(0x47, 0xFF, 0xFF, 0xFF));
            app.Resources["SettingsCardBorderBrush"] = isDark
                ? FreezeBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF))
                : FreezeBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00));
        }

        #region 无系统标题栏

        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_LEGACY = 19;
        private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        #region 最大化工作区约束

        private const int WM_GETMINMAXINFO = 0x0024;
        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct WorkAreaPoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WorkAreaRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public WorkAreaPoint Reserved;
            public WorkAreaPoint MaxSize;
            public WorkAreaPoint MaxPosition;
            public WorkAreaPoint MinTrackSize;
            public WorkAreaPoint MaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public WorkAreaRect Monitor;
            public WorkAreaRect Work;
            public int Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        private bool _windowHooksApplied;

        /// <summary>
        /// 句柄就绪后挂上最大化尺寸钩子并去掉系统标题栏样式。
        /// 不依赖 SourceInitialized：传统亚克力在构造函数里就会 EnsureHandle，事件早已过去。
        /// </summary>
        private void EnsureWindowHooksApplied()
        {
            if (_windowHooksApplied) return;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            _windowHooksApplied = true;

            try
            {
                var source = HwndSource.FromHwnd(hwnd);
                source?.AddHook(ClampMaximizeToWorkArea);
                LogHelper.WriteLogToFile(
                    $"[Settings/Handy] 最大化尺寸钩子 source={(source == null ? "null" : "ok")}",
                    LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 挂接最大化尺寸钩子失败: {ex.Message}", LogHelper.LogType.Info);
            }

            RemoveSystemCaption();
        }

        private bool _maximizeHookLogged;

        /// <summary>
        /// 设置窗口可能跟随主窗口置顶，最大化时窗口矩形会覆盖整块显示器并盖住任务栏。
        /// 这里把最大化矩形收敛到当前显示器工作区（物理像素，和 MINMAXINFO 同单位）；
        /// 不设置 handled，让 WPF 继续用 MinWidth/MinHeight 约束最小尺寸。
        /// </summary>
        private IntPtr ClampMaximizeToWorkArea(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_WINDOWPOSCHANGED)
            {
                // hc 会在每次位置变化时重新套用最大化 Padding，这里在消息处理完后抵消。
                if (WindowState == WindowState.Maximized)
                {
                    Dispatcher.BeginInvoke(new Action(ResetMaximizedLayoutCompensation), DispatcherPriority.Send);
                }

                return IntPtr.Zero;
            }

            if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;

            try
            {
                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor == IntPtr.Zero) return IntPtr.Zero;

                var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                if (!GetMonitorInfo(monitor, ref monitorInfo)) return IntPtr.Zero;

                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                info.MaxPosition.X = monitorInfo.Work.Left - monitorInfo.Monitor.Left;
                info.MaxPosition.Y = monitorInfo.Work.Top - monitorInfo.Monitor.Top;
                info.MaxSize.X = monitorInfo.Work.Right - monitorInfo.Work.Left;
                info.MaxSize.Y = monitorInfo.Work.Bottom - monitorInfo.Work.Top;
                Marshal.StructureToPtr(info, lParam, false);

                if (!_maximizeHookLogged)
                {
                    _maximizeHookLogged = true;
                    LogHelper.WriteLogToFile(
                        $"[Settings/Handy] 已收敛最大化区域: monitor=({monitorInfo.Monitor.Left},{monitorInfo.Monitor.Top})-({monitorInfo.Monitor.Right},{monitorInfo.Monitor.Bottom}) " +
                        $"work=({monitorInfo.Work.Left},{monitorInfo.Work.Top})-({monitorInfo.Work.Right},{monitorInfo.Work.Bottom})",
                        LogHelper.LogType.Trace);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 计算最大化区域失败: {ex.Message}", LogHelper.LogType.Info);
            }

            return IntPtr.Zero;
        }

        #endregion

        /// <summary>
        /// 去掉 WS_CAPTION：DWM 不再绘制系统标题栏（激活态是强调色），窗口只剩自绘边框与标题栏。
        /// 窗口状态变化（最大化/还原）时 WPF 可能把样式加回来，所以状态变化时再执行一次。
        /// </summary>
        private void RemoveSystemCaption()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                int style = GetWindowLong(hwnd, GWL_STYLE);
                if ((style & WS_CAPTION) == 0) return;

                int newStyle = style & ~WS_CAPTION;
                SetWindowLong(hwnd, GWL_STYLE, newStyle);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                LogHelper.WriteLogToFile($"[Settings/Handy] 已去掉系统标题栏样式: 0x{style:X8} -> 0x{newStyle:X8}", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 去掉系统标题栏失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        #endregion

        /// <summary>
        /// 兜底：只有没拿到 hc 窗口样式时才把玻璃框恢复成普通边框，
        /// 否则 GlassFrameThickness=-1 叠在系统标题栏上会让客户区不绘制、点击穿透。
        /// 正常应用 WindowWin10 后保留 -1，Mica 才能生效。
        /// </summary>
        private void NormalizeWindowChrome()
        {
            if (Style != null) return;
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            if (chrome != null)
            {
                chrome.GlassFrameThickness = new Thickness(0, 0, 0, 1);
            }
        }

        /// <summary>
        /// 窗口完成首次渲染后再应用一次 DWM 背景。HandyControls 在构造阶段（窗口尚未显示）
        /// 调用 DwmSetWindowAttribute，部分系统会在首帧丢弃该设置，导致 Mica 失效、窗口全透明。
        /// </summary>
        private void ReapplyWindowBackdrop()
        {
            if (!_backdropActive) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!IsVisible) return;

                try
                {
                    var result = Ink_Canvas.Helpers.WindowBackdropHelper.ApplyBackdrop(
                        this, _backdropName, _isDarkTheme);
                    _backdropActive = result.Applied;
                    _backdropUsesLegacyAccent = result.UsesLegacyAccent;
                    ApplyDwmDarkMode(_isDarkTheme);
                    NormalizeWindowChrome();
                    EnsureWindowChromeCaption();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Settings/Handy] 重新应用窗口背景失败: {ex.Message}", LogHelper.LogType.Info);
                }
            }), DispatcherPriority.Loaded);
        }

        public void UpdateAnnouncementUnreadBadge()
        {
            Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    var count = AnnouncementService.GetUnreadCount(SettingsManager.Settings);
                    SetNavBadge("AnnouncementCenterPage", count > 0);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Settings/Handy] 更新公告未读徽标失败: {ex.Message}", LogHelper.LogType.Info);
                }
            });
        }

        public void UpdateUpdateBadgeVisibility()
        {
            try
            {
                var mainWindow = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
                var hasUpdate = mainWindow != null && !string.IsNullOrEmpty(mainWindow.AvailableLatestVersion);
                SetNavBadge("UpdatePage", hasUpdate && !_updateBadgeDismissed);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 更新「更新」导航项徽标失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        public string BuildSettingsUri(string pageTag = null, string settingKey = null)
        {
            pageTag = string.IsNullOrEmpty(pageTag) ? _currentPageTag : pageTag;
            if (string.IsNullOrEmpty(pageTag)) pageTag = "HomePage";

            var url = "icc://settings/" + Uri.EscapeDataString(pageTag);
            if (!string.IsNullOrEmpty(settingKey))
            {
                url += "?key=" + Uri.EscapeDataString(settingKey);
            }

            return url;
        }

        #endregion

        #region 窗口初始化

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            LoadPluginSettingsPages();
            UpdateAnnouncementUnreadBadge();
            UpdateUpdateBadgeVisibility();
            ReapplyWindowBackdrop();

            if (!_suppressInitialNavigation)
            {
                NavigateToPage("HomePage");
            }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            Loaded -= OnLoaded;
            Closed -= OnClosed;
            PreviewKeyDown -= OnPreviewKeyDown;

            AnnouncementService.UnreadCountChanged -= UpdateAnnouncementUnreadBadge;
            PluginManager.Instance.PluginLoaded -= PluginManager_PluginsChanged;
            PluginManager.Instance.PluginUnloaded -= PluginManager_PluginsChanged;

            SettingsActionHub.ThemeChangeRequested -= OnThemeChangeRequested;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;

            _navItems.Clear();
            _navSections.Clear();
            _navSectionPanels.Clear();
            _navTitles.Clear();
            _dynamicPageTypes.Clear();
            _pluginPageInfos.Clear();
            _entryOrder.Clear();
            SettingsPageCache.Clear();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
        }

        #endregion

        #region 导航

        private void BuildNavigation()
        {
            if (NavStack == null) return;

            _navItems.Clear();
            _navSections.Clear();
            _navSectionPanels.Clear();
            _navTitles.Clear();
            _entryOrder.Clear();

            var otherEntries = new List<SettingsNavEntry>();

            foreach (var entry in SettingsNavigation.CreateDefault())
            {
                if (entry is SettingsNavGroup group)
                {
                    AddNavSection(group.Title, group.Entries);
                }
                else if (entry is SettingsNavEntry single)
                {
                    if (string.Equals(single.Tag, "AboutPage", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(single.Tag, "FriendlyLinksPage", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (string.Equals(single.Tag, "HomePage", StringComparison.OrdinalIgnoreCase))
                    {
                        AddNavSection(null, new[] { single });
                    }
                    else
                    {
                        otherEntries.Add(single);
                    }
                }
            }

            if (otherEntries.Count > 0)
            {
                AddNavSection(NavStrings.Nav_Other, otherEntries);
            }

            ConfigureFixedNavItems();
        }

        private void AddNavSection(string title, IEnumerable<SettingsNavEntry> entries)
        {
            var section = new StackPanel();

            if (!string.IsNullOrEmpty(title))
            {
                section.Children.Add(new TextBlock
                {
                    Text = title,
                    Style = TryFindResource("SettingsNavSectionHeaderStyle") as Style,
                });
                _navSections[title] = section;
            }

            foreach (var entry in entries)
            {
                AddNavItem(entry.Tag, entry.Title, entry.Icon, section);
            }

            NavStack.Children.Add(section);
            _navSectionPanels.Add(section);
        }

        private SettingsNavItem AddNavItem(string tag, string title, string icon, StackPanel section)
        {
            return AddNavItem(tag, title, CreateIcon(icon), section);
        }

        private SettingsNavItem AddNavItem(string tag, string title, object icon, StackPanel section)
        {
            if (string.IsNullOrEmpty(tag)) return null;

            var item = new SettingsNavItem
            {
                Content = title ?? tag,
                Icon = icon,
                Tag = tag,
            };

            RegisterNavItem(tag, title, item, section);
            return item;
        }

        private void RegisterNavItem(string tag, string title, SettingsNavItem item, StackPanel section)
        {
            item.Click += NavItem_Click;

            if (section != null)
            {
                section.Children.Add(item);
            }
            else
            {
                NavStack.Children.Add(item);
            }

            _navItems[tag] = item;
            _navTitles[tag] = title ?? tag;

            if (!_entryOrder.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                _entryOrder.Add(tag);
            }
        }

        private void ConfigureFixedNavItems()
        {
            if (FriendlyLinksNavItem != null)
            {
                FriendlyLinksNavItem.Tag = "FriendlyLinksPage";
                FriendlyLinksNavItem.Content = SettingsPageTitles.Get("FriendlyLinksPage");
                _navItems["FriendlyLinksPage"] = FriendlyLinksNavItem;
                _navTitles["FriendlyLinksPage"] = SettingsPageTitles.Get("FriendlyLinksPage");
                _entryOrder.Add("FriendlyLinksPage");
            }

            if (AboutNavItem == null) return;

            AboutNavItem.Tag = "AboutPage";
            AboutNavItem.Content = SettingsPageTitles.Get("AboutPage");
            _navItems["AboutPage"] = AboutNavItem;
            _navTitles["AboutPage"] = SettingsPageTitles.Get("AboutPage");
            _entryOrder.Add("AboutPage");
        }

        private static TextBlock CreateIcon(string glyph)
        {
            return new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        private void NavItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is SettingsNavItem item &&
                item.Tag is string tag &&
                !string.IsNullOrEmpty(tag))
            {
                NavigateToPage(tag);
            }
        }

        private void NavScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (NavScrollViewer == null || e.Delta == 0) return;

            // 导航栏自己处理滚轮，避免 ScrollViewer 在触摸/内嵌控件上丢失滚动。
            NavScrollViewer.ScrollToVerticalOffset(NavScrollViewer.VerticalOffset - e.Delta * 0.5);
            e.Handled = true;
        }

        private void SetNavBadge(string pageTag, bool visible)
        {
            if (!_navItems.TryGetValue(pageTag, out var item)) return;
            item.BadgeVisible = visible;
        }

        private Brush TryFindBrush(string key, Brush fallback)
        {
            try
            {
                return TryFindResource(key) as Brush ?? fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private void ApplyPendingHighlight()
        {
            var key = _pendingHighlightKey;
            if (string.IsNullOrEmpty(key)) return;
            _pendingHighlightKey = null;
            HighlightSetting(key);
        }

        private void PluginManager_PluginsChanged(object sender, PluginInfo e)
        {
            Dispatcher.BeginInvoke(
                new Action(LoadPluginSettingsPages),
                System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>
        /// 发现插件提供的设置页，挂到左侧「插件」分节；tag 与旧壳一致（PluginSettings_{id}），
        /// 因此 SettingsRoute 深链接、页面缓存对两套壳通用。
        /// </summary>
        private void LoadPluginSettingsPages()
        {
            RemovePluginNavItems();
            _dynamicPageTypes.Clear();
            _pluginPageInfos.Clear();

            _navSections.TryGetValue(NavStrings.Nav_Plugins, out var parent);

            var pluginManager = PluginManager.Instance;
            IReadOnlyList<PluginSettingsNavigationEntry> entries;
            try
            {
                entries = PluginSettingsNavigationRegistry.Discover(
                    pluginManager.Plugins,
                    (plugin, ex) => pluginManager.LogError(string.Format(
                        NavStrings.Nav_LoadPluginSettingsFailed,
                        $"{plugin?.Id}: {ex.Message}"), ex));
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 枚举插件设置页失败: {ex.Message}", LogHelper.LogType.Info);
                return;
            }

            foreach (var entry in entries)
            {
                var plugin = entry.Plugin;
                var pageTag = entry.PageTag;
                _dynamicPageTypes[pageTag] = typeof(Ink_Canvas.Windows.SettingsViews.Pages.PluginSettingsPage);
                _pluginPageInfos[pageTag] = plugin;

                var title = string.Format(NavStrings.Nav_PluginSettingsFormat, plugin.Name);
                AddNavItem(pageTag, title, CreatePluginIcon(plugin), parent);
            }

            var keyword = (SearchBox.Text ?? string.Empty).Trim();
            if (keyword.Length > 0)
                ShowSearchResults(keyword);
        }

        private void RemovePluginNavItems()
        {
            _navSections.TryGetValue(NavStrings.Nav_Plugins, out var parent);

            var currentRemoved = false;
            foreach (var tag in _pluginPageInfos.Keys.ToList())
            {
                if (_navItems.TryGetValue(tag, out var item))
                {
                    item.Click -= NavItem_Click;

                    if (parent != null && parent.Children.Contains(item))
                    {
                        parent.Children.Remove(item);
                    }
                    else if (NavStack.Children.Contains(item))
                    {
                        NavStack.Children.Remove(item);
                    }

                    _navItems.Remove(tag);
                    _navTitles.Remove(tag);
                    _entryOrder.Remove(tag);
                }

                if (SettingsPageCache.TryGet(tag, out var page) && page is Ink_Canvas.Windows.SettingsViews.Pages.PluginSettingsPage settingsPage)
                {
                    settingsPage.CurrentPlugin = null;
                }

                SettingsPageCache.Remove(tag);

                if (string.Equals(_currentPageTag, tag, StringComparison.OrdinalIgnoreCase))
                {
                    currentRemoved = true;
                }
            }

            if (currentRemoved && IsLoaded)
            {
                _currentPageTag = null;
                NavigateToPage("HomePage");
            }
        }

        /// <summary>插件设置页 tag -&gt; 类型；先查运行期注册表，再查内置页面表。</summary>
        private bool TryGetPageType(string pageTag, out Type pageType)
        {
            if (_dynamicPageTypes.TryGetValue(pageTag, out pageType))
            {
                return true;
            }

            return SettingsPageRegistry.TryGetPageType(pageTag, out pageType);
        }

        private static object CreatePluginIcon(PluginInfo plugin)
        {
            try
            {
                if (plugin != null && !string.IsNullOrEmpty(plugin.PluginFolderPath))
                {
                    var iconRelativePath = plugin.Manifest?.Icon;
                    string iconPath = null;
                    if (!string.IsNullOrEmpty(iconRelativePath))
                    {
                        var candidate = System.IO.Path.Combine(plugin.PluginFolderPath, iconRelativePath);
                        if (System.IO.File.Exists(candidate)) iconPath = candidate;
                    }

                    if (iconPath == null)
                    {
                        var candidateMono = System.IO.Path.Combine(plugin.PluginFolderPath, "icon_mono.png");
                        if (System.IO.File.Exists(candidateMono))
                        {
                            iconPath = candidateMono;
                        }
                        else
                        {
                            var candidatePng = System.IO.Path.Combine(plugin.PluginFolderPath, "icon.png");
                            if (System.IO.File.Exists(candidatePng)) iconPath = candidatePng;
                        }
                    }

                    if (iconPath != null)
                    {
                        return new System.Windows.Controls.Image
                        {
                            Source = new BitmapImage(new Uri(iconPath, UriKind.Absolute)),
                            Width = 18,
                            Height = 18,
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = HorizontalAlignment.Center,
                        };
                    }
                }
            }
            catch
            {
                // 插件图标不可用时回落到默认齿轮。
            }

            return CreateIcon(SettingsIcons.Settings);
        }

        #endregion

        #region 搜索

        private sealed class SettingsSearchEntry
        {
            public string Title { get; set; }
            public string PageTag { get; set; }
            public string HighlightKey { get; set; }
            public List<string> Keywords { get; } = new List<string>();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (SearchResultsViewer == null) return;

            var keyword = (SearchBox.Text ?? string.Empty).Trim();
            if (keyword.Length == 0)
            {
                ExitSearchMode();
                return;
            }

            ShowSearchResults(keyword);
        }

        private void SearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            var first = SearchResultsStack?.Children.OfType<SettingsNavItem>().FirstOrDefault();
            if (first?.Tag is SettingsSearchEntry entry)
            {
                ActivateSearchResult(entry);
                e.Handled = true;
            }
        }

        /// <summary>
        /// 搜索范围为全部设置页里的 SettingsCard / SettingsExpander 标题，
        /// 以及卡片内 ComboBox 的候选项文本；结果在左侧列表展示，点击跳到对应设置项。
        /// </summary>
        private void ShowSearchResults(string keyword)
        {
            EnsureSearchIndex();

            var matches = _searchIndex
                .Where(entry =>
                    entry.Title.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    entry.Keywords.Any(text => text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0))
                .GroupBy(entry => entry.PageTag + "\n" + entry.Title, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(80)
                .ToList();

            SearchResultsStack.Children.Clear();
            foreach (var entry in matches)
            {
                var item = new SettingsNavItem
                {
                    Content = entry.Title,
                    Tag = entry,
                    Icon = new Icon { Glyph = SettingsIcons.Search, FontSize = 16 },
                    ToolTip = _navTitles.TryGetValue(entry.PageTag, out var pageTitle) ? pageTitle : entry.PageTag,
                };
                item.Click += SearchResult_Click;
                SearchResultsStack.Children.Add(item);
            }

            NavScrollViewer.Visibility = Visibility.Collapsed;
            SearchResultsViewer.Visibility = Visibility.Visible;
            if (FixedNavPanel != null) FixedNavPanel.Visibility = Visibility.Collapsed;

            SetNavEmptyState(matches.Count == 0);
            SearchResultsViewer.ScrollToTop();
        }

        private void ExitSearchMode()
        {
            if (SearchResultsViewer == null) return;

            SearchResultsViewer.Visibility = Visibility.Collapsed;
            NavScrollViewer.Visibility = Visibility.Visible;
            if (FixedNavPanel != null) FixedNavPanel.Visibility = Visibility.Visible;
            SearchResultsStack.Children.Clear();

            foreach (var item in _navItems.Values) item.Visibility = Visibility.Visible;
            foreach (var section in _navSectionPanels) section.Visibility = Visibility.Visible;
            if (FriendlyLinksNavItem != null) FriendlyLinksNavItem.Visibility = Visibility.Visible;
            if (AboutNavItem != null) AboutNavItem.Visibility = Visibility.Visible;

            SetNavEmptyState(false);

            if (!string.IsNullOrEmpty(_currentPageTag) && _navItems.ContainsKey(_currentPageTag))
                SelectNavigationItem(_currentPageTag);
        }

        private void SearchResult_Click(object sender, RoutedEventArgs e)
        {
            if (sender is SettingsNavItem { Tag: SettingsSearchEntry entry })
                ActivateSearchResult(entry);
        }

        private void ActivateSearchResult(SettingsSearchEntry entry)
        {
            if (entry == null) return;

            if (SearchBox != null && SearchBox.Text.Length > 0)
                SearchBox.Text = string.Empty;

            if (string.Equals(_currentPageTag, entry.PageTag, StringComparison.OrdinalIgnoreCase))
            {
                HighlightSetting(entry.HighlightKey);
                return;
            }

            _pendingHighlightKey = entry.HighlightKey;
            NavigateToPage(entry.PageTag);
        }

        /// <summary>
        /// 搜索索引来自开发期生成的 <see cref="SettingsSearchCatalog"/>（见 build/generate-settings-search-catalog.ps1）：
        /// 启动/搜索时不再实例化任何设置页，只按页面类型映射导航 tag，并把资源键解析成当前语言文案。
        /// 修改设置卡片标题或 ComboBoxItem 文案后需重新运行生成脚本。
        /// </summary>
        private void EnsureSearchIndex()
        {
            if (_searchIndex != null) return;

            var entriesByPageType = new Dictionary<string, List<SettingsSearchCatalog.Entry>>(StringComparer.Ordinal);
            foreach (var catalogEntry in SettingsSearchCatalog.Entries)
            {
                if (string.IsNullOrEmpty(catalogEntry.PageTypeName)) continue;
                if (!entriesByPageType.TryGetValue(catalogEntry.PageTypeName, out var list))
                {
                    list = new List<SettingsSearchCatalog.Entry>();
                    entriesByPageType[catalogEntry.PageTypeName] = list;
                }
                list.Add(catalogEntry);
            }

            var index = new List<SettingsSearchEntry>();
            foreach (var tag in _entryOrder)
            {
                if (_pluginPageInfos.ContainsKey(tag)) continue;
                if (!TryGetPageType(tag, out var pageType)) continue;
                if (pageType.FullName == null || !entriesByPageType.TryGetValue(pageType.FullName, out var pageEntries))
                    continue;

                foreach (var catalogEntry in pageEntries)
                {
                    var title = ResolveCatalogText(catalogEntry.LiteralTitle, catalogEntry.ResourceTypeName, catalogEntry.ResourceProperty);
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    var entry = new SettingsSearchEntry
                    {
                        Title = title,
                        PageTag = tag,
                        HighlightKey = title,
                    };

                    foreach (var keyword in catalogEntry.LiteralKeywords)
                    {
                        if (!string.IsNullOrWhiteSpace(keyword) && !entry.Keywords.Contains(keyword))
                            entry.Keywords.Add(keyword);
                    }

                    foreach (var keywordRef in catalogEntry.KeywordRefs)
                    {
                        var text = ResolveCatalogText(null, keywordRef.TypeName, keywordRef.Property);
                        if (!string.IsNullOrWhiteSpace(text) && !entry.Keywords.Contains(text))
                            entry.Keywords.Add(text);
                    }

                    index.Add(entry);
                }
            }

            _searchIndex = index;
        }

        private static readonly Dictionary<string, PropertyInfo> CatalogResourceProperties =
            new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);

        /// <summary>解析静态目录里的文案：字面量直接用，资源键按属性反射取当前语言的值。</summary>
        private static string ResolveCatalogText(string literal, string typeName, string propertyName)
        {
            if (!string.IsNullOrEmpty(literal)) return literal;
            if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(propertyName)) return null;

            if (!CatalogResourceProperties.TryGetValue(typeName + "." + propertyName, out var property))
            {
                var type = typeof(NavStrings).Assembly.GetType(typeName, false);
                property = type?.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static);
                CatalogResourceProperties[typeName + "." + propertyName] = property;
            }

            return property?.GetValue(null) as string;
        }

        private void SetNavEmptyState(bool isEmpty)
        {
            if (NavEmptyText != null)
            {
                NavEmptyText.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        #endregion

        /// <summary>
        /// 导航栏始终与窗口背景同色（透明），页面区始终使用次级表面色：
        /// 有系统背景时该色为半透明覆盖（透出 Mica/亚克力），无背景时回退为主题不透明色。
        /// 具体色值由 SettingsSurfaceResources 按深浅色/背景状态统一切换。
        /// </summary>
        private void UpdateNavigationBackdrop()
        {
            if (NavPanel == null) return;

            NavPanel.Background = Brushes.Transparent;

            if (RootFrame != null)
                RootFrame.SetResourceReference(BackgroundProperty, "SecondaryRegionBrush");
        }

        #region 主题

        private static bool ResolveIsDark()
        {
            var theme = SettingsManager.Settings?.Appearance?.Theme ?? 2;
            if (theme == 0) return false;
            if (theme == 1) return true;
            return !IsSystemThemeLight();
        }

        private static void ApplyApplicationTheme()
        {
            ThemeManager.Current.ApplicationTheme = ResolveIsDark()
                ? HandyControl.Themes.ApplicationTheme.Dark
                : HandyControl.Themes.ApplicationTheme.Light;
        }

        private void ApplySkin()
        {
            try
            {
                bool isDark = ResolveIsDark();
                _isDarkTheme = isDark;

                // 窗口级也要有一份低透明度表面（标题栏里的按钮、导航项、搜索框），
                // 页面各自在 OnInitialized 里合并一份，换肤时统一原地换值。
                if (_windowSurfaceOverrides == null)
                {
                    _windowSurfaceOverrides = SettingsSurfaceResources.Create(isDark);
                    Resources.MergedDictionaries.Add(_windowSurfaceOverrides);
                }

                // 最大化期间传统亚克力会被 DWM 丢掉，表面必须保持不透明主题色。
                SettingsSurfaceResources.ReapplyAll(isDark, _backdropActive);

                // 页面在 Frame 里拿不到窗口级 hc:Theme 的隐式控件样式，
                // 会退回 App 级 iNKORE 样式（浅色下按钮白字、输入框白底）。把窗口解析到的
                // hc 隐式样式交给 SettingsPage，页面初始化时放进自己的 Resources。
                SettingsPage.CaptureControlStyles(this);

                // HandyControls 3.7.0 没有 Skin 概念：走 WinUI 式的 RequestedTheme。
                // App 级已合并 <hc:ThemeResources/>，改 ApplicationTheme 会让页面里的
                // DynamicResource 画刷跟着切；窗口级再设一次保证 hc:Window 自身模板同步。
                ThemeManager.Current.ApplicationTheme = isDark
                    ? HandyControl.Themes.ApplicationTheme.Dark
                    : HandyControl.Themes.ApplicationTheme.Light;
                ThemeManager.SetRequestedTheme(this, isDark ? ElementTheme.Dark : ElementTheme.Light);
                UpdateSurfaceBrushes(isDark);
                if (_backdropActive)
                {
                    // 传统亚克力的着色取当前主题色，换肤后必须重新应用。
                    var result = Ink_Canvas.Helpers.WindowBackdropHelper.ApplyBackdrop(this, _backdropName, isDark);
                    _backdropActive = result.Applied;
                    _backdropUsesLegacyAccent = result.UsesLegacyAccent;
                }
                UpdateNavigationBackdrop();
                EnsureWindowChromeCaption();
                ApplyDwmDarkMode(isDark);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings/Handy] 应用主题失败: {ex.Message}", LogHelper.LogType.Info);
            }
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

        #region 主题热重载

        /// <summary>
        /// 外观页切换深/浅色后由 <see cref="SettingsActionHub"/> 通知，本窗口立即换肤。
        /// </summary>
        private void OnThemeChangeRequested(int themeIndex)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnThemeChangeRequested(themeIndex)));
                return;
            }

            RefreshThemeWithAnimation();
        }

        /// <summary>
        /// 主题设置为「跟随系统」时，系统深浅色变化也要实时生效。
        /// </summary>
        private void OnSystemUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if ((SettingsManager.Settings?.Appearance?.Theme ?? 2) != 2) return;
            if (e.Category != Microsoft.Win32.UserPreferenceCategory.General &&
                e.Category != Microsoft.Win32.UserPreferenceCategory.VisualStyle &&
                e.Category != Microsoft.Win32.UserPreferenceCategory.Color)
            {
                return;
            }

            Dispatcher.BeginInvoke(new Action(RefreshThemeWithAnimation));
        }

        /// <summary>
        /// 重新解析主题并带一段颜色过渡：先用旧主题底色盖住整窗，换肤后淡出，
        /// 避免深/浅色瞬间硬切。公开出来也方便探针/自测调用。
        /// </summary>
        public void RefreshThemeWithAnimation()
        {
            bool wasDark = _isDarkTheme;
            PlayThemeTransition(wasDark);
            ApplySkin();
        }

        private void PlayThemeTransition(bool wasDark)
        {
            PlayWindowTransition(GetThemeTransitionTint(wasDark));
        }

        private static Color GetThemeTransitionTint(bool isDark)
        {
            // 完全不透明：切换期间 DWM 背景/窗口底色/表面画刷同时变化，任何一帧都不透出底层。
            return isDark
                ? Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C)
                : Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3);
        }

        /// <summary>
        /// 在窗口模板最上层铺一层底色再淡出。优先覆盖整个窗口（含自绘标题栏），
        /// 拿不到模板根 Grid 时退回 XAML 里只覆盖内容区的过渡层。
        /// </summary>
        private void PlayWindowTransition(Color tint)
        {
            ShowWindowTransition(tint);
            FadeWindowTransition();
        }

        /// <summary>只铺过渡层、不开始淡出；用于切换完成后再淡出的场景。</summary>
        private void ShowWindowTransition(Color tint)
        {
            var rootGrid = FindWindowRootGrid();
            if (rootGrid == null)
            {
                ShowContentTransition(tint);
                return;
            }

            RemoveWindowTransitionLayer();

            var layer = new Border
            {
                Background = FreezeBrush(tint),
                IsHitTestVisible = false,
                Opacity = 1
            };
            Grid.SetRowSpan(layer, Math.Max(2, rootGrid.RowDefinitions.Count));
            Panel.SetZIndex(layer, int.MaxValue);
            rootGrid.Children.Add(layer);
            _windowTransitionLayer = layer;
        }

        private void FadeWindowTransition()
        {
            var layer = _windowTransitionLayer;
            if (layer == null)
            {
                FadeContentTransition();
                return;
            }

            var rootGrid = layer.Parent as Grid;
            var animation = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            animation.Completed += (_, __) =>
            {
                if (ReferenceEquals(_windowTransitionLayer, layer))
                {
                    rootGrid?.Children.Remove(layer);
                    _windowTransitionLayer = null;
                }
            };
            layer.BeginAnimation(OpacityProperty, animation);
        }

        private void RemoveWindowTransitionLayer()
        {
            var layer = _windowTransitionLayer;
            _windowTransitionLayer = null;
            if (layer == null) return;

            layer.BeginAnimation(OpacityProperty, null);
            if (layer.Parent is Panel parent)
            {
                parent.Children.Remove(layer);
            }
        }

        private Grid FindWindowRootGrid()
        {
            DependencyObject current = this;
            for (var depth = 0; depth < 4 && current != null; depth++)
            {
                if (VisualTreeHelper.GetChildrenCount(current) == 0) return null;
                current = VisualTreeHelper.GetChild(current, 0);
                if (current is Border border) return border.Child as Grid;
            }

            return null;
        }

        /// <summary>回退路径：过渡层只能覆盖窗口内容区（不含自绘标题栏）。</summary>
        private void ShowContentTransition(Color tint)
        {
            var layer = ThemeTransitionLayer;
            if (layer == null) return;

            layer.BeginAnimation(OpacityProperty, null);

            layer.Background = FreezeBrush(tint);
            layer.Opacity = 1;
            layer.Visibility = Visibility.Visible;
        }

        private void FadeContentTransition()
        {
            var layer = ThemeTransitionLayer;
            if (layer == null || layer.Visibility != Visibility.Visible) return;

            var animation = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            animation.Completed += (_, __) =>
            {
                layer.Visibility = Visibility.Collapsed;
                layer.Background = null;
            };
            layer.BeginAnimation(OpacityProperty, animation);
        }

        #endregion

        #endregion
    }
}
