using Ink_Canvas.Controls;
using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using OSVersionExtension;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RadioButton = System.Windows.Controls.RadioButton;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        #region Behavior


        /// <summary>
        /// 处理PowerPoint支持开关状态更改事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 当PowerPoint支持开关状态更改时：
        /// 1. 保存PowerPoint支持设置
        /// 2. 如果关闭PowerPoint支持，同时也关闭WPS支持
        /// 3. 如果开启PowerPoint支持，初始化PPT管理器并开始监控
        /// 4. 如果关闭PowerPoint支持，停止监控
        /// </remarks>

        /// <summary>
        /// 处理使用ROT PPT链接开关状态更改事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 当使用ROT PPT链接开关状态更改时：
        /// 1. 保存ROT PPT链接设置
        /// 2. 停止PPT监控
        /// 3. 如果开启ROT PPT链接且启用了PowerPoint增强，关闭PowerPoint增强
        /// 4. 初始化PPT管理器
        /// 5. 如果启用了PowerPoint支持，开始PPT监控
        /// 6. 记录切换PPT联动架构的日志
        /// </remarks>

        /// <summary>
        /// 处理新幻灯片放映时显示画布开关状态更改事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 当新幻灯片放映时显示画布开关状态更改时，保存设置到文件
        /// </remarks>

        #endregion

        #region Startup

        private void ToggleSwitchEnableNibMode_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded) return;
            if (sender == ToggleSwitchEnableNibMode)
                BoardToggleSwitchEnableNibMode.IsOn = ToggleSwitchEnableNibMode.IsOn;
            else
                ToggleSwitchEnableNibMode.IsOn = BoardToggleSwitchEnableNibMode.IsOn;
            Settings.Startup.IsEnableNibMode = ToggleSwitchEnableNibMode.IsOn;

            if (Settings.Startup.IsEnableNibMode)
                BoundsWidth = Settings.Advanced.NibModeBoundsWidth;
            else
                BoundsWidth = Settings.Advanced.FingerModeBoundsWidth;
            SaveSettingsToFile();
        }

        #endregion

        #region Appearance





        private static readonly Lazy<object> HitokotoHttpClient = new Lazy<object>(CreateHitokotoClient, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly object _hitokotoPrefetchSyncRoot = new object();
        private Task<string> _hitokotoPrefetchTask;
        private string _hitokotoPrefetchRequestUrl;
        private DispatcherTimer _chickenSoupAutoRotationTimer;

        /// <summary>
        /// 创建用于获取一言（Hitokoto）数据的HttpClient
        /// </summary>
        /// <returns>创建的HttpClient实例，如果创建失败则返回null</returns>
        /// <remarks>
        /// 创建HttpClient时：
        /// 1. 设置超时时间为5秒
        /// 2. 尝试设置User-Agent头
        /// 3. 捕获并记录创建过程中的异常
        /// </remarks>
        private static object CreateHitokotoClient()
        {
            try
            {
                var client = new HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(5)
                };
                try
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("InkCanvas-Hitokoto/1.0");
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Settings] 创建一言 HttpClient 时设置 User-Agent 头失败: {ex.Message}", LogHelper.LogType.Info);
                }
                return client;
            }
            catch (Exception ex)
            {
                try
                {
                    LogHelper.WriteLogToFile($"无法创建 HttpClient (System.Net.Http 可能缺失): {ex.Message}", LogHelper.LogType.Warning);
                }
                catch
                {
                }
                return null;
            }
        }

        private HttpClient GetHitokotoHttpClientOrNull(bool writeLog = true)
        {
            try
            {
                return HitokotoHttpClient.Value as HttpClient;
            }
            catch (Exception initEx)
            {
                if (writeLog)
                {
                    LogHelper.WriteLogToFile($"一言 HTTP 客户端初始化失败: {initEx.Message}", LogHelper.LogType.Warning);
                }
                return null;
            }
        }

        private string BuildHitokotoRequestUrl()
        {
            var cats = Settings.Appearance.HitokotoCategories;
            if (cats == null || cats.Count == 0)
                cats = new List<string> { "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l" };

            var urlBuilder = new StringBuilder("https://v1.hitokoto.cn/?encode=text");
            foreach (var category in cats)
            {
                urlBuilder.Append($"&c={category}");
            }

            return urlBuilder.ToString();
        }

        private async Task<string> FetchHitokotoTextCoreAsync(HttpClient client, string requestUrl)
        {
            using var response = await client.GetAsync(requestUrl).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
        }

        private Task<string> EnsureHitokotoPrefetchTask(HttpClient client, string requestUrl)
        {
            Task<string> task;
            var created = false;

            lock (_hitokotoPrefetchSyncRoot)
            {
                if (_hitokotoPrefetchTask == null
                    || _hitokotoPrefetchTask.IsCanceled
                    || _hitokotoPrefetchTask.IsFaulted
                    || !string.Equals(_hitokotoPrefetchRequestUrl, requestUrl, StringComparison.Ordinal))
                {
                    _hitokotoPrefetchRequestUrl = requestUrl;
                    _hitokotoPrefetchTask = FetchHitokotoTextCoreAsync(client, requestUrl);
                    created = true;
                }

                task = _hitokotoPrefetchTask;
            }

            if (created)
            {
                task.ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        LogHelper.WriteLogToFile($"一言预取失败: {t.Exception?.GetBaseException().Message}", LogHelper.LogType.Warning);
                    }
                }, TaskScheduler.Default);
            }

            return task;
        }

        private bool HasUsableHitokotoPrefetchTask(string requestUrl)
        {
            lock (_hitokotoPrefetchSyncRoot)
            {
                return _hitokotoPrefetchTask != null
                    && !_hitokotoPrefetchTask.IsFaulted
                    && !_hitokotoPrefetchTask.IsCanceled
                    && string.Equals(_hitokotoPrefetchRequestUrl, requestUrl, StringComparison.Ordinal);
            }
        }

        private void StartHitokotoPrefetch(string requestUrl)
        {
            var client = GetHitokotoHttpClientOrNull(false);
            if (client == null)
            {
                return;
            }

            _ = EnsureHitokotoPrefetchTask(client, requestUrl);
        }

        private async Task<string> ConsumePrefetchedHitokotoTextAsync(HttpClient client, string requestUrl)
        {
            var task = EnsureHitokotoPrefetchTask(client, requestUrl);
            string text;
            try
            {
                text = await task.ConfigureAwait(true);
            }
            finally
            {
                lock (_hitokotoPrefetchSyncRoot)
                {
                    if (ReferenceEquals(_hitokotoPrefetchTask, task))
                    {
                        _hitokotoPrefetchTask = null;
                    }
                }
            }

            StartHitokotoPrefetch(requestUrl);
            return text;
        }

        /// <summary>
        /// 根据当前外观设置更新白板水印的名言文本。
        /// </summary>
        /// <remarks>
        /// 汇总所有启用的来源（预设来源 + 自定义方案），从中随机选取一个：
        /// 若选中预设为 osu/mottos/gaokao/phigros，从对应数组中随机选择一条；
        /// 若选中预设为 hitokoto，则异步请求 Hitokoto API，并在请求中显示占位提示，成功时将返回文本设为水印，失败时记录警告日志并设置可读的失败提示文本；
        /// 若选中的是自定义方案，则按行拆分其 Content 并随机选取一行。
        /// 当启用列表为空时直接返回，不修改当前文本。
        /// </remarks>
        internal async Task UpdateChickenSoupTextAsync()
        {
            try
            {
                if (!Settings.Appearance.EnableChickenSoupInWhiteboardMode)
                {
                    return;
                }

                // 汇总所有启用的方案
                var enabledSchemes = new List<TipsScheme>();

                var enabledPresets = Settings.Appearance.EnabledPresetTipsSources;
                foreach (var preset in ChickenSoup.GetPresetSchemes())
                {
                    if (enabledPresets != null && enabledPresets.Contains(preset.PresetId))
                    {
                        enabledSchemes.Add(preset);
                    }
                }

                var customSchemes = Settings.Appearance.CustomTipsSchemes;
                if (customSchemes != null)
                {
                    foreach (var custom in customSchemes)
                    {
                        if (custom != null && custom.IsEnabled)
                        {
                            enabledSchemes.Add(custom);
                        }
                    }
                }

                if (enabledSchemes.Count == 0)
                {
                    return;
                }

                var rnd = new Random();
                var selected = enabledSchemes[rnd.Next(enabledSchemes.Count)];
                var hasHitokotoEnabled = enabledSchemes.Any(i => i.IsPreset && i.PresetId == "hitokoto");
                string hitokotoRequestUrl = null;
                var hadExistingHitokotoPrefetch = false;

                if (hasHitokotoEnabled)
                {
                    hitokotoRequestUrl = BuildHitokotoRequestUrl();
                    hadExistingHitokotoPrefetch = HasUsableHitokotoPrefetchTask(hitokotoRequestUrl);
                    StartHitokotoPrefetch(hitokotoRequestUrl);
                }

                // Hitokoto 预设走 HTTP API
                if (selected.IsPreset && selected.PresetId == "hitokoto")
                {
                    var client = GetHitokotoHttpClientOrNull();
                    if (client == null)
                    {
                        BlackBoardWaterMark.Text = Properties.MainWindowStrings.Main_Hitokoto_HttpUnavailable;
                        return;
                    }

                    var requestUrl = hitokotoRequestUrl ?? BuildHitokotoRequestUrl();
                    if (!hadExistingHitokotoPrefetch)
                    {
                        BlackBoardWaterMark.Text = Properties.MainWindowStrings.Main_Hitokoto_Loading;
                    }

                    try
                    {
                        var text = await ConsumePrefetchedHitokotoTextAsync(client, requestUrl).ConfigureAwait(true);
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            BlackBoardWaterMark.Text = text;
                        }
                        else
                        {
                            BlackBoardWaterMark.Text = Properties.MainWindowStrings.Main_Hitokoto_NoContent;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"一言 API 请求失败: {ex.Message}", LogHelper.LogType.Warning);
                        BlackBoardWaterMark.Text = Properties.MainWindowStrings.Main_Hitokoto_Unavailable;
                    }
                    return;
                }

                // 其它预设来源
                if (selected.IsPreset && !string.IsNullOrEmpty(selected.PresetId))
                {
                    var tips = ChickenSoup.GetTipsFromPreset(selected.PresetId);
                    if (tips != null && tips.Length > 0)
                    {
                        BlackBoardWaterMark.Text = tips[rnd.Next(tips.Length)];
                    }
                    return;
                }

                // 自定义方案
                if (!selected.IsPreset)
                {
                    if (string.IsNullOrWhiteSpace(selected.Content))
                    {
                        return;
                    }
                    var lines = selected.Content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0)
                    {
                        return;
                    }
                    BlackBoardWaterMark.Text = lines[rnd.Next(lines.Length)];
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新白板名言时出错: {ex.Message}", LogHelper.LogType.Warning);
                if (BlackBoardWaterMark != null)
                {
                    try { BlackBoardWaterMark.Text = Properties.MainWindowStrings.Main_Hitokoto_Unavailable; } catch (Exception innerEx) { System.Diagnostics.Debug.WriteLine(innerEx); }
                }
            }
        }

        /// <summary>
        /// 根据设置应用白板名言的位置。
        /// </summary>
        internal void ApplyChickenSoupPosition()
        {
            if (BlackBoardWaterMark == null) return;

            var position = Settings.Appearance.ChickenSoupPosition ?? "TopRight";
            const double margin = 25;

            // 清除旧的 Canvas 附加属性
            System.Windows.Controls.Canvas.SetLeft(BlackBoardWaterMark, double.NaN);
            System.Windows.Controls.Canvas.SetTop(BlackBoardWaterMark, double.NaN);
            System.Windows.Controls.Canvas.SetRight(BlackBoardWaterMark, double.NaN);
            System.Windows.Controls.Canvas.SetBottom(BlackBoardWaterMark, double.NaN);

            switch (position)
            {
                case "TopLeft":
                    System.Windows.Controls.Canvas.SetLeft(BlackBoardWaterMark, margin);
                    System.Windows.Controls.Canvas.SetTop(BlackBoardWaterMark, margin);
                    break;
                case "BottomRight":
                    System.Windows.Controls.Canvas.SetRight(BlackBoardWaterMark, margin);
                    System.Windows.Controls.Canvas.SetBottom(BlackBoardWaterMark, margin);
                    break;
                case "BottomLeft":
                    System.Windows.Controls.Canvas.SetLeft(BlackBoardWaterMark, margin);
                    System.Windows.Controls.Canvas.SetBottom(BlackBoardWaterMark, margin);
                    break;
                case "TopRight":
                default:
                    System.Windows.Controls.Canvas.SetRight(BlackBoardWaterMark, margin);
                    System.Windows.Controls.Canvas.SetTop(BlackBoardWaterMark, margin);
                    break;
            }
        }




        /// <summary>
        /// 根据设置更新浮动栏图标
        /// </summary>
        /// <remarks>
        /// 根据设置的浮动栏图标索引更新图标：
        /// 1. 为不同的图标索引设置不同的图标源
        /// 2. 为不同的图标设置不同的边距
        /// 3. 支持自定义图标
        /// 4. 自定义图标加载失败时使用默认图标
        /// </remarks>
        public void UpdateFloatingBarIcon()
        {
            if (FloatingbarHeadIconImg == null) return;
            int index = Settings.Appearance.FloatingBarImg;

            if (index == 0)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/icc.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(0.5);
            }
            else if (index == 1)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/icc-noshadow.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(0.5);
            }
            else if (index == 2)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/icc-dark.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(0.5);
            }
            else if (index == 3)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/icc-sharpdark.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(0.5);
            }
            else if (index == 4)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/icc-transparent-light-small.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(0.5);
            }
            else if (index == 5)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/icc-transparent-dark-small.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(1.2);
            }
            else if (index == 6)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/kuandoujiyanhuaji.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(2, 2, 2, 1.5);
            }
            else if (index == 7)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/kuanshounvhuaji.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(2, 2, 2, 1.5);
            }
            else if (index == 8)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/kuanciya.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(2, 2, 2, 1.5);
            }
            else if (index == 9)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/kuanneikuhuaji.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(2, 2, 2, 1.5);
            }
            else if (index == 10)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/kuandogeyuanliangwo.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(2, 2, 2, 1.5);
            }
            else if (index == 11)
            {
                FloatingbarHeadIconImg.Source =
                    CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/tiebahuaji.png"));
                FloatingbarHeadIconImg.Margin = new Thickness(2, 2, 2, 1);
            }
            else if (index >= 12 && index - 12 < Settings.Appearance.CustomFloatingBarImgs.Count)
            {
                // 使用自定义图标
                var customIcon = Settings.Appearance.CustomFloatingBarImgs[index - 12];
                try
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    var targetPixels = (int)Math.Round(58 * dpi.DpiScaleX);
                    var decodePixels = targetPixels * 2;
                    if (decodePixels < 64) decodePixels = 64;
                    if (decodePixels > 512) decodePixels = 512;

                    FloatingbarHeadIconImg.Source = CreateBitmapImage(new Uri(customIcon.FilePath), decodePixels);
                    FloatingbarHeadIconImg.Margin = new Thickness(2);
                }
                catch
                {
                    // 如果加载失败，使用默认图标
                    FloatingbarHeadIconImg.Source = CreateBitmapImage(new Uri("pack://application:,,,/Resources/Icons-png/icc.png"));
                    FloatingbarHeadIconImg.Margin = new Thickness(0.5);
                }
            }
        }

        private static BitmapImage CreateBitmapImage(Uri uri, int decodePixelWidth = 0)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = uri;
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (decodePixelWidth > 0)
            {
                image.DecodePixelWidth = decodePixelWidth;
            }
            image.EndInit();
            image.Freeze();
            return image;
        }

        /// <summary>
        /// 启动白板名言自动轮换计时器。
        /// </summary>
        internal void StartChickenSoupAutoRotation()
        {
            if (!Settings.Appearance.EnableChickenSoupInWhiteboardMode) return;
            if (!Settings.Appearance.EnableChickenSoupAutoRotation) return;

            if (_chickenSoupAutoRotationTimer == null)
            {
                _chickenSoupAutoRotationTimer = new DispatcherTimer();
                _chickenSoupAutoRotationTimer.Tick += async (s, e) => await UpdateChickenSoupTextAsync();
            }

            _chickenSoupAutoRotationTimer.Interval = TimeSpan.FromSeconds(Settings.Appearance.ChickenSoupAutoRotationInterval);
            _chickenSoupAutoRotationTimer.Start();
        }

        /// <summary>
        /// 停止白板名言自动轮换计时器。
        /// </summary>
        internal void StopChickenSoupAutoRotation()
        {
            if (_chickenSoupAutoRotationTimer != null)
            {
                _chickenSoupAutoRotationTimer.Stop();
            }
        }

        /// <summary>
        /// 重启白板名言自动轮换计时器。
        /// </summary>
        internal void RestartChickenSoupAutoRotation()
        {
            StopChickenSoupAutoRotation();
            StartChickenSoupAutoRotation();
        }

        /// <summary>
        /// 更新组合框中的自定义图标选项
        /// </summary>
        /// <remarks>
        /// 更新自定义图标选项时：
        /// 1. 保留前12个内置图标选项
        /// 2. 移除所有现有的自定义图标选项
        /// 3. 添加新的自定义图标选项
        /// 4. 为自定义图标选项设置字体
        /// </remarks>
        public void UpdateCustomIconsInComboBox()
        {
            var page = Application.Current.Windows.OfType<Window>()
                .SelectMany(w => FindVisualChildren<Windows.SettingsViews.Pages.ToolbarAppearancePage>(w))
                .FirstOrDefault();
            if (page == null) return;

            var comboBox = page.FindName("ComboBoxFloatingBarImg") as ComboBox;
            if (comboBox == null) return;

            // 保留前12个内置图标选项，移除所有自定义图标选项
            while (comboBox.Items.Count > 12)
            {
                comboBox.Items.RemoveAt(comboBox.Items.Count - 1);
            }

            // 添加自定义图标选项
            foreach (var customIcon in Settings.Appearance.CustomFloatingBarImgs)
            {
                comboBox.Items.Add(new ComboBoxItem { Content = customIcon.Name });
            }
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject depObj) where T : DependencyObject
        {
            if (depObj == null) yield break;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(depObj); i++)
            {
                var child = VisualTreeHelper.GetChild(depObj, i);
                if (child is T t) yield return t;
                foreach (var childOfChild in FindVisualChildren<T>(child))
                    yield return childOfChild;
            }
        }

        /// <summary>
        /// 更新PPT UI管理器设置的通用方法
        /// </summary>
        public void UpdatePPTUIManagerSettings()
        {
            if (_pptUIManager != null)
            {
                _pptUIManager.SyncSettings();

                if (IsInPPTPresentationMode)
                {
                    _pptUIManager.UpdateNavigationPanelsVisibility();
                    _pptUIManager.UpdateNavigationButtonStyles();
                }
            }
        }

        #endregion

        #region Canvas

        private bool _syncingPenStyleToggle;

        internal void SyncPenStyleToggleUi()
        {
            if (_syncingPenStyleToggle || Settings?.Canvas == null) return;
            bool isOn = Settings.Canvas.PointerBrushTipMode == 0
                && Settings.Canvas.InkStyle != 2
                && !Settings.Canvas.DisablePressure;

            _syncingPenStyleToggle = true;
            try
            {
                if (ToggleSwitchPenStyle != null) ToggleSwitchPenStyle.IsOn = isOn;
                if (BoardToggleSwitchPenStyle != null) BoardToggleSwitchPenStyle.IsOn = isOn;
            }
            finally
            {
                _syncingPenStyleToggle = false;
            }
        }

        private void ToggleSwitchPenStyle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded || _syncingPenStyleToggle || Settings?.Canvas == null) return;
            bool isOn = sender == ToggleSwitchPenStyle
                ? ToggleSwitchPenStyle.IsOn
                : BoardToggleSwitchPenStyle?.IsOn == true;

            Settings.Canvas.PointerBrushTipMode = isOn ? 0 : 1;
            if (isOn) Settings.Canvas.DisablePressure = false;
            Settings.Canvas.InkStyle = isOn ? 3 : 2;
            SyncPenStyleToggleUi();

            SyncDrawingAttributesIgnorePressure();
            EnsureRealtimeStylusPipelineBinding();
            UpdateWinRTInkStyle();
            SaveSettingsToFile();
        }

        internal void SyncDrawingAttributesIgnorePressure()
        {
            if (inkCanvas == null || Settings?.Canvas == null) return;
            inkCanvas.DefaultDrawingAttributes.IgnorePressure =
                penType == 1
                || penType == 2
                || Settings.Canvas.DisablePressure
                || (Settings.Canvas.PointerBrushTipMode == 1 && Settings.Canvas.PenPressureWidthMode == 2);
            SyncNativeCurveSmoothing();
        }



        private void EraserTypeTab_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!isLoaded) return;
            if (sender is TabControl tabControl)
            {
                Settings.Canvas.EraserShapeType = tabControl.SelectedIndex;
                SaveSettingsToFile();
                CheckEraserTypeTab();
                ApplyAdvancedEraserShape();
                inkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
            }
        }


        private void UpdateSliderText(Slider slider, TextBlock textBlock, string format)
        {
            if (slider == null || textBlock == null) return;
            textBlock.Text = string.Format(format, slider.Value);
        }

        private void PenWidthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSliderText(PenWidthSlider, PenWidthText, "{0:0.0}");
            UpdateSliderText(BoardPenWidthSlider, BoardPenWidthText, "{0:0.0}");
            if (!isLoaded) return;
            if (_isUpdatingSliders) return;

            var value = ((Slider)sender).Value;

            _isUpdatingSliders = true;
            if (sender == BoardPenWidthSlider) PenWidthSlider.Value = value;
            else if (sender == PenWidthSlider) BoardPenWidthSlider.Value = value;
            _isUpdatingSliders = false;

            if (penType == 0)
            {
                drawingAttributes.Height = value / 2;
                drawingAttributes.Width = value / 2;
                Settings.Canvas.InkWidth = value / 2;
            }
            else if (penType == 1)
            {
                drawingAttributes.Height = value;
                drawingAttributes.Width = value / 2;
                Settings.Canvas.HighlighterWidth = value;
            }
            else if (penType == 2)
            {
                drawingAttributes.Width = value;
                drawingAttributes.Height = value;
                Settings.Canvas.LaserPenWidth = value;
            }
            SaveSettingsToFile();
        }

        /// <summary>
        /// 将画笔不透明度更新为滑块的当前值，并保存到设置中。
        /// </summary>
        /// <remarks>
        /// 使用滑块的当前值作为 alpha 通道更新 drawingAttributes.Color，同时将该值写入对应的设置项并持久化配置文件。
        /// </remarks>
        private void PenAlphaSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSliderText(PenAlphaSlider, PenAlphaText, "{0:0}");
            UpdateSliderText(BoardPenAlphaSlider, BoardPenAlphaText, "{0:0}");
            if (!isLoaded) return;
            if (_isUpdatingSliders) return;

            var value = ((Slider)sender).Value;

            _isUpdatingSliders = true;
            if (sender == BoardPenAlphaSlider) PenAlphaSlider.Value = value;
            else if (sender == PenAlphaSlider) BoardPenAlphaSlider.Value = value;
            _isUpdatingSliders = false;

            var NowR = drawingAttributes.Color.R;
            var NowG = drawingAttributes.Color.G;
            var NowB = drawingAttributes.Color.B;
            drawingAttributes.Color = Color.FromArgb((byte)value, NowR, NowG, NowB);

            if (penType == 0)
            {
                Settings.Canvas.InkAlpha = value;
            }
            else if (penType == 1)
            {
                Settings.Canvas.HighlighterAlpha = value;
            }
            else if (penType == 2)
            {
                Settings.Canvas.LaserPenAlpha = (int)value;
            }
            SaveSettingsToFile();
        }

        private void LaserPenFadeTimeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (isLoaded && !_isUpdatingSliders && sender is Slider source)
            {
                _isUpdatingSliders = true;
                if (source == BoardLaserPenFadeTimeSlider && LaserPenFadeTimeSlider != null)
                    LaserPenFadeTimeSlider.Value = source.Value;
                else if (source == LaserPenFadeTimeSlider && BoardLaserPenFadeTimeSlider != null)
                    BoardLaserPenFadeTimeSlider.Value = source.Value;
                _isUpdatingSliders = false;
            }
            UpdateSliderText(LaserPenFadeTimeSlider, LaserPenFadeTimeText, "{0:0}s");
            UpdateSliderText(BoardLaserPenFadeTimeSlider, BoardLaserPenFadeTimeText, "{0:0}s");
            if (!isLoaded) return;
            if (_isUpdatingSliders) return;
            Settings.Canvas.InkFadeTime = (int)((Slider)sender).Value * 1000;
            if (_inkFadeManager != null)
            {
                _inkFadeManager.UpdateFadeTime(Settings.Canvas.InkFadeTime);
            }
            SaveSettingsToFile();
        }

        private void LaserPenFadeSpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (isLoaded && !_isUpdatingSliders && sender is Slider source)
            {
                _isUpdatingSliders = true;
                if (source == BoardLaserPenFadeSpeedSlider && LaserPenFadeSpeedSlider != null)
                    LaserPenFadeSpeedSlider.Value = source.Value;
                else if (source == LaserPenFadeSpeedSlider && BoardLaserPenFadeSpeedSlider != null)
                    BoardLaserPenFadeSpeedSlider.Value = source.Value;
                _isUpdatingSliders = false;
            }
            UpdateSliderText(LaserPenFadeSpeedSlider, LaserPenFadeSpeedText, "{0:0.0}x");
            UpdateSliderText(BoardLaserPenFadeSpeedSlider, BoardLaserPenFadeSpeedText, "{0:0.0}x");
            if (!isLoaded) return;
            if (_isUpdatingSliders) return;
            var val = Math.Round(((Slider)sender).Value, 1);
            Settings.Canvas.InkFadeSpeedMultiplier = val;
            if (_inkFadeManager != null)
            {
                _inkFadeManager.UpdateFadeSpeedMultiplier(val);
            }
            SaveSettingsToFile();
        }

        /// <summary>
        /// 根据组合框的当前选择更新双曲线渐近线选项（Settings.Canvas.HyperbolaAsymptoteOption），并将更改保存到设置文件。
        /// </summary>

        #endregion

        #region Automation

        public void StartOrStoptimerCheckAutoFold()
        {
            if (Settings.Automation.IsEnableAutoFold)
                _unifiedMainWindowTimer?.Start();
            else
                _unifiedMainWindowTimer?.Stop();
        }


        #endregion

        #region Gesture

        /// <summary>正在把设置回填到开关 UI 时忽略 Toggled，避免写回或互斥逻辑改到别的上下文。</summary>
        private bool _isApplyingGestureToggles;

        /// <summary>当前手势上下文：视频展台优先，其次白板，最后桌面批注。</summary>
        private bool IsBoothGestureContext => _isVideoPresenterSpecialMode;

        private bool IsBoardGestureContext => !_isVideoPresenterSpecialMode && currentMode == 1;

        /// <summary>
        /// 双指平移/缩放/旋转只服务笔或批注工具。选择、橡皮、形状、漫游和鼠标工具
        /// 不消费这三个开关，继续走各自的多指擦除/多指绘制路径。
        /// 某些启动态会保留 cursor + EditingMode.Ink，这时仍视为批注笔。
        /// </summary>
        private bool IsCanvasTwoFingerGestureEligibleForCurrentTool()
        {
            if (_isVideoPresenterSpecialMode || _pluginCanvasGestureHandler != null)
                return true;
            if (IsBoardRoamingMode || drawingShapeMode != 0)
                return false;
            if (string.Equals(_currentToolMode, "pen", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_currentToolMode, "color", StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(_currentToolMode)
                && !string.Equals(_currentToolMode, "cursor", StringComparison.OrdinalIgnoreCase))
                return false;
            return GetPalmLogicalEditingMode() == InkCanvasEditingMode.Ink;
        }

        private bool GestureMultiTouchEnabledForCurrentContext => IsBoothGestureContext
            ? Settings.Gesture.IsEnableMultiTouchModeBooth
            : IsBoardGestureContext ? Settings.Gesture.IsEnableMultiTouchModeBoard : Settings.Gesture.IsEnableMultiTouchMode;

        private bool GestureTwoFingerTranslateConfiguredForCurrentContext => IsBoothGestureContext
            ? Settings.Gesture.IsEnableTwoFingerTranslateBooth
            : IsBoardGestureContext ? Settings.Gesture.IsEnableTwoFingerTranslateBoard : Settings.Gesture.IsEnableTwoFingerTranslate;

        private bool GestureTwoFingerZoomConfiguredForCurrentContext => IsBoothGestureContext
            ? Settings.Gesture.IsEnableTwoFingerZoomBooth
            : IsBoardGestureContext ? Settings.Gesture.IsEnableTwoFingerZoomBoard : Settings.Gesture.IsEnableTwoFingerZoom;

        private bool GestureTwoFingerRotationConfiguredForCurrentContext => IsBoothGestureContext
            ? Settings.Gesture.IsEnableTwoFingerRotationBooth
            : IsBoardGestureContext ? Settings.Gesture.IsEnableTwoFingerRotationBoard : Settings.Gesture.IsEnableTwoFingerRotation;

        /// <summary>
        /// 三个双指开关的持久化值保持不变；多指书写开启期间只临时抑制它们生效。
        /// </summary>
        private bool TwoFingerGesturesSuppressedByMultiTouchWriting =>
            GestureMultiTouchEnabledForCurrentContext || isInMultiTouchMode;

        private bool GestureTwoFingerTranslateEnabledForCurrentContext =>
            !TwoFingerGesturesSuppressedByMultiTouchWriting
            && GestureTwoFingerTranslateConfiguredForCurrentContext;

        private bool GestureTwoFingerZoomEnabledForCurrentContext =>
            !TwoFingerGesturesSuppressedByMultiTouchWriting
            && GestureTwoFingerZoomConfiguredForCurrentContext;

        private bool GestureTwoFingerRotationEnabledForCurrentContext =>
            !TwoFingerGesturesSuppressedByMultiTouchWriting
            && GestureTwoFingerRotationConfiguredForCurrentContext;

        private void SetGestureMultiTouchEnabledForCurrentContext(bool value)
        {
            if (IsBoothGestureContext) Settings.Gesture.IsEnableMultiTouchModeBooth = value;
            else if (IsBoardGestureContext) Settings.Gesture.IsEnableMultiTouchModeBoard = value;
            else Settings.Gesture.IsEnableMultiTouchMode = value;
        }

        private void SetGestureTwoFingerTranslateEnabledForCurrentContext(bool value)
        {
            if (IsBoothGestureContext) Settings.Gesture.IsEnableTwoFingerTranslateBooth = value;
            else if (IsBoardGestureContext) Settings.Gesture.IsEnableTwoFingerTranslateBoard = value;
            else Settings.Gesture.IsEnableTwoFingerTranslate = value;
        }

        private void SetGestureTwoFingerZoomEnabledForCurrentContext(bool value)
        {
            if (IsBoothGestureContext) Settings.Gesture.IsEnableTwoFingerZoomBooth = value;
            else if (IsBoardGestureContext) Settings.Gesture.IsEnableTwoFingerZoomBoard = value;
            else Settings.Gesture.IsEnableTwoFingerZoom = value;
        }

        private void SetGestureTwoFingerRotationEnabledForCurrentContext(bool value)
        {
            if (IsBoothGestureContext) Settings.Gesture.IsEnableTwoFingerRotationBooth = value;
            else if (IsBoardGestureContext) Settings.Gesture.IsEnableTwoFingerRotationBoard = value;
            else Settings.Gesture.IsEnableTwoFingerRotation = value;
        }

        /// <summary>当前上下文对应哪一套手势菜单：桌面用浮动栏菜单，白板/展台用板工具栏菜单。</summary>
        private GesturePopupContent GesturePopupForCurrentContext
            => IsBoardGestureContext || IsBoothGestureContext
                ? BoardGesturePopupContent
                : FloatingBarGesturePopupContent;

        /// <summary>把当前上下文的手势设置回填到对应菜单的开关上（不触发写回）。</summary>
        private void RefreshGestureTogglesForCurrentContext()
        {
            var content = GesturePopupForCurrentContext;
            if (content == null) return;

            _isApplyingGestureToggles = true;
            try
            {
                bool multiTouch = GestureMultiTouchEnabledForCurrentContext;
                content.MultiTouchToggle.IsOn = multiTouch;
                bool roaming = IsVideoBoothRoamingActive;
                content.SetBoothRoamingMode(roaming);
                if (roaming)
                {
                    // 展台漫游本身就是移动：强制平移+缩放、禁用旋转，不提供移动开关。
                    content.TwoFingerTranslateToggle.IsOn = true;
                    content.TwoFingerZoomToggle.IsOn = true;
                    content.TwoFingerRotationToggle.IsOn = false;
                    content.TwoFingerTranslateToggle.IsEnabled = false;
                    content.TwoFingerZoomToggle.IsEnabled = false;
                    content.TwoFingerRotationToggle.IsEnabled = false;
                }
                else
                {
                    content.TwoFingerTranslateToggle.IsOn =
                        GestureTwoFingerTranslateConfiguredForCurrentContext;
                    content.TwoFingerZoomToggle.IsOn =
                        GestureTwoFingerZoomConfiguredForCurrentContext;
                    content.TwoFingerRotationToggle.IsOn =
                        GestureTwoFingerRotationConfiguredForCurrentContext;
                    content.TwoFingerTranslateToggle.IsEnabled = !multiTouch;
                    content.TwoFingerZoomToggle.IsEnabled = !multiTouch;
                    content.TwoFingerRotationToggle.IsEnabled = !multiTouch;
                }
                string suppressedTip = multiTouch
                    ? "多指书写开启期间暂时停用；关闭多指书写后恢复原设置。"
                    : null;
                content.TwoFingerTranslateToggle.ToolTip = suppressedTip;
                content.TwoFingerZoomToggle.ToolTip = suppressedTip;
                content.TwoFingerRotationToggle.ToolTip = suppressedTip;
            }
            finally
            {
                _isApplyingGestureToggles = false;
            }
        }

        private void ToggleSwitchEnableTwoFingerZoom_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded || _isApplyingGestureToggles) return;

            var toggle = (Ink_Canvas.Controls.SettingsSwitch)sender;
            bool isOn = toggle.IsOn;

            SetGestureTwoFingerZoomEnabledForCurrentContext(isOn);

            if (isOn)
            {
                // 同一上下文内：开双指手势会关掉多指书写（其 Toggled 负责退出运行时）。
                SetGestureMultiTouchEnabledForCurrentContext(false);
                var content = GesturePopupForCurrentContext;
                if (content?.MultiTouchToggle != null)
                    content.MultiTouchToggle.IsOn = false;
            }

            CheckEnableTwoFingerGestureBtnColorPrompt();
            PushWinRTInkGateSnapshots();
            SaveSettingsToFile();
        }

        private void ToggleSwitchEnableMultiTouchMode_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded || _isApplyingGestureToggles) return;
            var toggle = (Ink_Canvas.Controls.SettingsSwitch)sender;
            bool isOn = toggle.IsOn;

            SetGestureMultiTouchEnabledForCurrentContext(isOn);

            // 切换多指书写会改变触摸的采集方式：先清掉上一次留下的采集/捕获残余状态，
            // 否则残留的活动触点集合与触摸捕获会影响后续手势判定
            ResetTouchInputStateForMultiTouchToggle();

            ApplyMultiTouchModeRuntime(isOn);

            EnsureRealtimeStylusPipelineBinding();

            // 多指书写期间只临时抑制双指手势，不能覆盖用户原来的三个持久化开关。
            RefreshGestureTogglesForCurrentContext();

            CheckEnableTwoFingerGestureBtnColorPrompt();
            PushWinRTInkGateSnapshots();
            SaveSettingsToFile();
        }

        /// <summary>
        /// 按目标状态重建多指书写的触摸采集方式（不写开关 UI）。
        /// 触摸采集靠事件订阅切换，是全局运行时状态；三个模式的手势设置各自独立，
        /// 切换模式后必须调用此方法把运行时对齐到新模式。
        /// </summary>
        private void ApplyMultiTouchModeRuntime(bool enable)
        {
            if (inkCanvas == null || isInMultiTouchMode == enable) return;
            if (enable)
                _gpuInkHost?.SettleHeldPreviewNow();

            var currentEditingMode = inkCanvas.EditingMode;
            int currentDrawingShapeMode = drawingShapeMode;
            bool currentForceEraser = forceEraser;

            if (enable)
            {
                inkCanvas.StylusDown += MainWindow_StylusDown;
                inkCanvas.StylusMove += MainWindow_StylusMove;
                inkCanvas.StylusUp += MainWindow_StylusUp;
                inkCanvas.TouchDown += MainWindow_TouchDown;
                inkCanvas.TouchDown -= Main_Grid_TouchDown;
            }
            else
            {
                inkCanvas.StylusDown -= MainWindow_StylusDown;
                inkCanvas.StylusMove -= MainWindow_StylusMove;
                inkCanvas.StylusUp -= MainWindow_StylusUp;
                inkCanvas.TouchDown -= MainWindow_TouchDown;
                inkCanvas.TouchDown += Main_Grid_TouchDown;
            }

            // 先设为 None 再设回原来的模式，避免可能的事件冲突
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            var preservedElements = PreserveNonStrokeElements();
            inkCanvas.Children.Clear();
            RestoreNonStrokeElements(preservedElements);
            isInMultiTouchMode = enable;

            if (enable)
            {
                palmEraserWasEnabledBeforeMultiTouch = Settings.Canvas.EnablePalmEraser;
                Settings.Canvas.EnablePalmEraser = false;
            }
            else if (palmEraserWasEnabledBeforeMultiTouch)
            {
                Settings.Canvas.EnablePalmEraser = true;
            }

            inkCanvas.EditingMode = currentEditingMode;
            drawingShapeMode = currentDrawingShapeMode;
            forceEraser = currentForceEraser;
            EnsureRealtimeStylusPipelineBinding();
            SaveSettingsToFile();
        }

        /// <summary>
        /// 切换模式（桌面/白板/展台）后，把多指书写的运行时状态对齐到目标模式自己的设置。
        /// 否则会出现“开关显示开着但实际手势不生效、必须手动关一次再开”的不一致。
        /// </summary>
        private void SyncMultiTouchModeWithCurrentMode()
        {
            if (!isLoaded || inkCanvas == null) return;

            bool target = GestureMultiTouchEnabledForCurrentContext;
            if (isInMultiTouchMode == target)
            {
                RefreshGestureTogglesForCurrentContext();
                CheckEnableTwoFingerGestureBtnColorPrompt();
                return;
            }

            ResetTouchInputStateForMultiTouchToggle();
            ApplyMultiTouchModeRuntime(target);
            RefreshGestureTogglesForCurrentContext();
            CheckEnableTwoFingerGestureBtnColorPrompt();
        }

        private void ToggleSwitchEnableTwoFingerTranslate_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded || _isApplyingGestureToggles) return;

            var toggle = (Ink_Canvas.Controls.SettingsSwitch)sender;
            bool isOn = toggle.IsOn;

            SetGestureTwoFingerTranslateEnabledForCurrentContext(isOn);

            if (isOn)
            {
                SetGestureMultiTouchEnabledForCurrentContext(false);
                var content = GesturePopupForCurrentContext;
                if (content?.MultiTouchToggle != null)
                    content.MultiTouchToggle.IsOn = false;
            }

            CheckEnableTwoFingerGestureBtnColorPrompt();
            PushWinRTInkGateSnapshots();
            SaveSettingsToFile();
        }

        private void ToggleSwitchEnableTwoFingerRotation_Toggled(object sender, RoutedEventArgs e)
        {
            if (!isLoaded || _isApplyingGestureToggles) return;

            var toggle = (Ink_Canvas.Controls.SettingsSwitch)sender;
            bool isOn = toggle.IsOn;

            SetGestureTwoFingerRotationEnabledForCurrentContext(isOn);

            if (isOn)
            {
                SetGestureMultiTouchEnabledForCurrentContext(false);
                var content = GesturePopupForCurrentContext;
                if (content?.MultiTouchToggle != null)
                    content.MultiTouchToggle.IsOn = false;
            }

            CheckEnableTwoFingerGestureBtnColorPrompt();
            PushWinRTInkGateSnapshots();
            SaveSettingsToFile();
        }

        /// <summary>
        /// 多指书写开关切换时的状态清理。
        /// 多指书写依赖"每个触点独立采集"：若上一次书写有触点未正常抬手（TouchLeave / 异常路径），
        /// 活动集合、触摸捕获、dec 计数会残留，进而影响之后的手势判定
        /// （典型现象：关掉多指书写后单指触摸却仍然平移/缩放预览）。
        /// 这里统一清掉这些运行时状态；并在展台模式下丢弃"触摸前编辑模式"的保存值，
        /// 让当前工具自身决定编辑模式，避免恢复到过期状态。
        /// </summary>
        private void ResetTouchInputStateForMultiTouchToggle()
        {
            try { AbortAllActiveTouchInputs(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            try { inkCanvas?.ReleaseAllTouchCaptures(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            try { dec.Clear(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            _boothDownTouchIds.Clear();

            isMultiTouchTimerActive = false;
            isSingleFingerDragMode = false;

            // 展台模式：丢弃上一次触摸保存的编辑模式，之后由工具/设置自身保持自洽
            if (_isVideoPresenterSpecialMode)
                _boothTouchSavedInkEditingMode = null;
        }

        #endregion

        #region Reset

        /// <summary>
        /// 将应用设置重置为推荐的默认配置。
        /// </summary>
        /// <remarks>
        /// 该方法会重新创建全局 Settings 实例并应用推荐值，覆盖大部分子模块配置（如外观、画布、自动化、PPT、手势、高级选项等）。
        /// 在重置过程中会保留并恢复当前 Settings.Automation 中的 AutoDelSavedFiles 与 AutoDelSavedFilesDaysThreshold 两项值以避免意外删除策略变化。
        /// </remarks>
        public static void SetSettingsToRecommendation()
        {
            var AutoDelSavedFilesDays = Settings.Automation.AutoDelSavedFiles;
            var AutoDelSavedFilesDaysThreshold = Settings.Automation.AutoDelSavedFilesDaysThreshold;
            Settings = new Settings();
            Settings.Advanced.IsSpecialScreen = true;
            Settings.Advanced.IsQuadIR = false;
            Settings.Advanced.TouchMultiplier = 0.3;
            Settings.Advanced.NibModeBoundsWidth = 5;
            Settings.Advanced.FingerModeBoundsWidth = 20;
            Settings.Advanced.NibModeBoundsWidthThresholdValue = 2.5;
            Settings.Advanced.FingerModeBoundsWidthThresholdValue = 2.5;
            Settings.Advanced.NibModeBoundsWidthEraserSize = 0.8;
            Settings.Advanced.FingerModeBoundsWidthEraserSize = 0.8;
            Settings.Advanced.EraserBindTouchMultiplier = true;
            Settings.Advanced.IsLogEnabled = true;
            Settings.Advanced.IsSecondConfirmWhenShutdownApp = false;
            Settings.Advanced.IsEnableEdgeGestureUtil = false;
            Settings.Advanced.EdgeGestureUtilOnlyAffectBlackboardMode = false;
            Settings.Advanced.IsEnableFullScreenHelper = false;
            bool avoidFullScreenRecommended =
                OSVersion.GetOperatingSystem() >= OSVersionExtension.OperatingSystem.Windows11;
            Settings.Advanced.IsEnableAvoidFullScreenHelper = avoidFullScreenRecommended;
            Settings.Advanced.AvoidFullScreenPolicy = avoidFullScreenRecommended
                ? AvoidFullScreenPolicy.WorkArea
                : AvoidFullScreenPolicy.Disabled;
            Settings.Advanced.IsEnableForceFullScreen = false;
            Settings.Advanced.IsEnableDPIChangeDetection = false;
            Settings.Advanced.IsEnableResolutionChangeDetection = false;
            Settings.Advanced.EnableMultiScreenSupport = true;
            Settings.Advanced.FollowMouseForScreenSelection = true;

            Settings.Appearance.IsColorfulViewboxFloatingBar = false;
            Settings.Appearance.ViewboxFloatingBarScaleTransformValue = 1;
            Settings.Appearance.ViewboxBlackBoardScaleTransformValue = 0.8;
            Settings.Appearance.IsTransparentButtonBackground = true;
            Settings.Appearance.IsShowExitButton = true;
            Settings.Appearance.IsShowEraserButton = true;
            Settings.Appearance.IsShowHideControlButton = false;
            Settings.Appearance.IsShowLRSwitchButton = false;
            Settings.Appearance.IsShowModeFingerToggleSwitch = true;
            Settings.Appearance.IsShowQuickPanel = true;
            Settings.Appearance.Theme = 0;
            Settings.Appearance.EnableChickenSoupInWhiteboardMode = true;
            Settings.Appearance.EnableTimeDisplayInWhiteboardMode = true;
            Settings.Appearance.ChickenSoupSource = -1;
            Settings.Appearance.EnabledPresetTipsSources = new List<string> { "mottos" };
            Settings.Appearance.ViewboxFloatingBarOpacityValue = 1.0;
            Settings.Appearance.ViewboxFloatingBarOpacityInPPTValue = 1.0;
            Settings.Appearance.EnableTrayIcon = true;

            // 浮动栏按钮显示控制默认值
            Settings.Appearance.IsShowQuickColorPalette = false;
            Settings.Appearance.QuickColorPaletteDisplayMode = 1;
            Settings.Appearance.EraserDisplayOption = 0;

            Settings.Automation.IsAutoFoldInEasiNote = true;
            Settings.Automation.IsAutoFoldInEasiNoteIgnoreDesktopAnno = true;
            Settings.Automation.IsAutoFoldInEasiCamera = true;
            Settings.Automation.IsAutoFoldInAnyuCamera = false;
            Settings.Automation.IsAutoFoldInEasiNote3C = false;
            Settings.Automation.IsAutoFoldInEasiNote3 = false;
            Settings.Automation.IsAutoFoldInEasiNote5C = true;
            Settings.Automation.IsAutoFoldInElectronicNote = false;
            Settings.Automation.IsAutoFoldInSeewoPincoTeacher = false;
            Settings.Automation.IsAutoFoldInHiteTouchPro = false;
            Settings.Automation.IsAutoFoldInHiteCamera = false;
            Settings.Automation.IsAutoFoldInWxBoardMain = false;
            Settings.Automation.IsAutoFoldInOldZyBoard = false;
            Settings.Automation.IsAutoFoldInMSWhiteboard = false;
            Settings.Automation.IsAutoFoldInAdmoxWhiteboard = false;
            Settings.Automation.IsAutoFoldInAdmoxBooth = false;
            Settings.Automation.IsAutoFoldInQPoint = false;
            Settings.Automation.IsAutoFoldInYiYunVisualPresenter = false;
            Settings.Automation.IsAutoFoldInMaxHubWhiteboard = false;
            Settings.Automation.IsAutoFoldInPPTSlideShow = false;
            Settings.Automation.IsAutoKillPPTService = false;
            Settings.Automation.IsAutoKillEasiNote = false;
            Settings.Automation.IsAutoKillElectronicNote = false;
            Settings.Automation.IsAutoKillVComYouJiao = false;
            Settings.Automation.IsAutoKillInkCanvas = false;
            Settings.Automation.IsAutoKillICA = false;
            Settings.Automation.IsAutoKillIDT = false;
            Settings.Automation.IsAutoKillSeewoLauncher2DesktopAnnotation = false;
            Settings.Automation.IsSaveScreenshotsInDateFolders = false;
            Settings.Automation.ScreenshotSaveFormat = 0;
            Settings.Automation.ScreenshotJpegQuality = 90;
            Settings.Automation.ScreenshotScaleMode = 0;
            Settings.Automation.IsAutoSaveStrokesAtScreenshot = true;
            Settings.Automation.IsAutoSaveScreenshotAtClear = true;
            Settings.Automation.IsAutoClearWhenExitingWritingMode = false;
            Settings.Automation.MinimumAutomationStrokeNumber = 0;
            Settings.Automation.AutoDelSavedFiles = AutoDelSavedFilesDays;
            Settings.Automation.AutoDelSavedFilesDaysThreshold = AutoDelSavedFilesDaysThreshold;

            //Settings.PowerPointSettings.IsShowPPTNavigation = true;
            //Settings.PowerPointSettings.IsShowBottomPPTNavigationPanel = false;
            //Settings.PowerPointSettings.IsShowSidePPTNavigationPanel = true;
            Settings.PowerPointSettings.PowerPointSupport = true;
            Settings.PowerPointSettings.IsShowCanvasAtNewSlideShow = false;
            Settings.PowerPointSettings.IsNoClearStrokeOnSelectWhenInPowerPoint = true;
            Settings.PowerPointSettings.IsShowStrokeOnSelectInPowerPoint = false;
            Settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint = true;
            Settings.PowerPointSettings.IsAutoSaveScreenShotInPowerPoint = true;
            Settings.PowerPointSettings.IsNotifyPreviousPage = false;
            Settings.PowerPointSettings.IsNotifyHiddenPage = false;
            Settings.PowerPointSettings.IsEnableTwoFingerGestureInPresentationMode = false;
            Settings.PowerPointSettings.IsEnableFingerGestureSlideShowControl = false;
            Settings.PowerPointSettings.IsSupportWPS = false;
            Settings.PowerPointSettings.EnablePPTButtonEnhancedPreview = false;
            Settings.PowerPointSettings.ShowPPTEnhancedPreviewLoadingAnimation = true;

            Settings.Canvas.InkWidth = 2.5;
            Settings.Canvas.IsShowCursor = false;
            Settings.Canvas.MouseCursorType = 0;
            Settings.Canvas.CustomMouseCursorPath = "";
            Settings.Canvas.StylusCursorType = 0;
            Settings.Canvas.CustomStylusCursorPath = "";
            Settings.Canvas.TouchCursorType = 0;
            Settings.Canvas.CustomTouchCursorPath = "";
            Settings.Canvas.PenCursorType = 0;
            Settings.Canvas.CustomPenCursorPath = "";
            Settings.CursorSettingsMigrated = true;
            Settings.Canvas.InkStyle = 3;
            Settings.Canvas.PointerBrushTipMode = 0;
            Settings.Canvas.PenPressureWidthMode = 0;
            Settings.BrushTipModesMigrated = true;
            Settings.Canvas.HighlighterWidth = 20;
            Settings.Canvas.EraserSize = 1;
            Settings.Canvas.EraserType = 0;
            Settings.Canvas.EraserShapeType = 1;
            Settings.Canvas.HideStrokeWhenSelecting = false;
            Settings.Canvas.ClearCanvasAndClearTimeMachine = false;
            Settings.Canvas.EnablePressureTouchMode = false;
            Settings.Canvas.DisablePressure = false;
            Settings.Canvas.AutoStraightenLine = true;
            Settings.Canvas.AutoStraightenLineThreshold = 80;
            Settings.Canvas.PauseStraightenLine = false;
            Settings.Canvas.PauseStraightenDelay = 300;
            Settings.Canvas.LineEndpointSnapping = true;
            Settings.Canvas.LineEndpointSnappingThreshold = 15;
            Settings.Canvas.UsingWhiteboard = false;
            Settings.Canvas.HyperbolaAsymptoteOption = 0;
            Settings.Canvas.AutoSelectDrawnShape = false;
            Settings.Appearance.ToolbarIconStyle = 2;
            Settings.ToolbarOriginalIconDefaultMigrated = true;

            Settings.Gesture.IsEnableTwoFingerTranslate = true;
            Settings.Gesture.IsEnableTwoFingerZoom = false;
            Settings.Gesture.IsEnableTwoFingerRotation = false;
            Settings.Gesture.IsEnableTwoFingerRotationOnSelection = false;

            Settings.InkToShape.IsInkToShapeEnabled = true;
            Settings.InkToShape.IsInkToShapeNoFakePressureRectangle = false;
            Settings.InkToShape.IsInkToShapeNoFakePressureTriangle = false;
            Settings.InkToShape.IsInkToShapeTriangle = true;
            Settings.InkToShape.IsInkToShapeRectangle = true;
            Settings.InkToShape.IsInkToShapeRounded = true;
            Settings.InkToShape.EnableWinRtHandwritingStrokeBeautify = false;
            Settings.InkToShape.HandwritingCorrectionFontFamily = "Ink Free,KaiTi,Segoe Script";
            Settings.InkToShape.HandwritingLanguageOverrideLcid = 0;
            Settings.InkToShape.HandwritingBeautifyDebounceMs = 2000;

            Settings.Startup.IsEnableNibMode = false;
            Settings.Startup.IsAutoUpdate = true;
            Settings.Startup.IsAutoUpdateWithSilence = true;
            Settings.Startup.AutoUpdateWithSilenceStartTime = "06:00";
            Settings.Startup.AutoUpdateWithSilenceEndTime = "22:00";
            Settings.Startup.IsFoldAtStartup = false;
            Settings.Startup.StartupMode = StartupMode.Default;
        }

        /// <summary>
        /// 将应用设置重置为推荐的默认值，并保存与重新加载配置以应用更改。
        /// </summary>
        /// <remarks>
        /// 如果配置重置受安全密码保护，则会提示用户输入密码；在验证失败时中止重置。方法会暂时停止加载标志以避免触发事件、将“开机启动”切换置为关闭，并在完成后显示一条通知。任何内部异常将被吞噬以保证流程不中断。
        /// </remarks>
        public async void BtnResetToSuggestion_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender != null && Ink_Canvas.Helpers.SecurityManager.IsPasswordRequiredForResetConfig(Settings))
                {
                    bool ok = await Ink_Canvas.Helpers.SecurityManager.PromptAndVerifyPasswordOrTotpAsync(Settings, this, Properties.MainWindowStrings.Main_Settings_ResetVerify, Properties.MainWindowStrings.Main_Settings_ResetVerifyMessage);
                    if (!ok) return;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings] 重置为推荐设置前的密码/TOTP 校验调用失败，将继续重置: {ex.Message}", LogHelper.LogType.Info);
            }

            try
            {
                isLoaded = false;
                SetSettingsToRecommendation();
                SaveSettingsToFile();

                // 确保工具栏配置也被重置为默认值
                var configName = SettingsManager.Settings?.ToolbarConfigName ?? "default";
                ToolbarRegistry.SaveConfigFile(configName, ToolbarRegistry.CreateDefaultLayout());

                LoadSettings(isStartup: false, skipAutoUpdateCheck: true);

                // 重置后重建工具栏
                RebuildToolbar();

                isLoaded = true;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try { ShowNotification(Properties.MainWindowStrings.Main_Settings_ResetDone); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Settings] 重置为推荐设置完成后弹出「重置完成」通知失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        private async void SpecialVersionResetToSuggestion_Click()
        {
            await Task.Delay(1000);
            try
            {
                isLoaded = false;
                SetSettingsToRecommendation();
                Settings.Automation.AutoDelSavedFiles = true;
                Settings.Automation.AutoDelSavedFilesDaysThreshold = 15;
                Settings.Automation.AutoSavedStrokesLocation = System.IO.Path.Combine(App.RootPath, "Saves");
                SaveSettingsToFile();

                // 确保工具栏配置也被重置为默认值
                var configName = SettingsManager.Settings?.ToolbarConfigName ?? "default";
                ToolbarRegistry.SaveConfigFile(configName, ToolbarRegistry.CreateDefaultLayout());

                LoadSettings(isStartup: false, skipAutoUpdateCheck: true);

                // 重置后重建工具栏
                RebuildToolbar();

                isLoaded = true;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        #endregion


        public void UpdateFloatingBarIcons()
        {
            try
            {
                void SetIcon(ToolbarImageButton btn, string iconName)
                {
                    if (btn == null) return;
                    InkResourceCache.SetGeometry(btn.Icon, ToolbarSvgIcons.Current(iconName));
                }

                SetIcon(Cursor_Icon, "cursor");
                foreach (var penButton in _penToolbarButtons)
                    SetIcon(penButton.Value, GetPenIconName(penButton.Key));
                if (_penToolbarButtons.Count == 0)
                    SetIcon(Pen_Icon, "pen");
                SetIcon(EraserByStrokes_Icon, "stroke-eraser");
                SetIcon(Eraser_Icon, "eraser");
                SetIcon(SymbolIconSelect, "lasso");
                SetIcon(Roaming_Icon, "roaming");
                SetIcon(ShapeDrawFloatingBarBtn, "shapes");
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"UpdateFloatingBarIcons 失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        public string GetCorrectIcon(string iconType, bool isSolid = false)
        {
            string iconName = iconType switch
            {
                "cursor" => "cursor",
                "pen" => "pen",
                "highlight" => "highlight",
                "laserPen" => "laser-pen",
                "eraserStroke" => "stroke-eraser",
                "eraserCircle" => "eraser",
                "lassoSelect" => "lasso",
                "roaming" => "roaming",
                "shape" or "shapes" => "shapes",
                _ => null
            };

            // 图标形态由全局“工具栏图标样式”决定；选中状态由高亮背景和前景色表达。
            _ = isSolid;
            return iconName == null ? string.Empty : ToolbarSvgIcons.Current(iconName);
        }

        #region 浮动栏按钮显示控制


        internal void UpdateFloatingBarButtonsVisibility()
        {
            try
            {
                UpdateToolbarComponentVisibility();

                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        await Task.Delay(100);
                        string selectedToolMode = GetCurrentSelectedMode();
                        if (!string.IsNullOrEmpty(selectedToolMode))
                            SetFloatingBarHighlightPosition(selectedToolMode);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"重新计算高光位置失败: {ex.Message}", LogHelper.LogType.Error);
                    }
                }), DispatcherPriority.Loaded);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新浮动栏按钮可见性时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        #endregion

        /// <summary>
        /// 将当前内存中的 Settings 序列化为格式化的 JSON 并写入应用程序配置文件（位于 App.RootPath 下的 Configs 目录或根设置文件）。
        /// </summary>
        /// <remarks>
        /// 在写入前会确保目标目录/文件具有写入权限（使用 ProcessProtectionManager）。任何写入失败或异常都会被吞掉，调用方不会收到异常抛出。
        /// </remarks>
        public static void SaveSettingsToFile() => SettingsManager.SaveSettingsToFile();

        private void SCManipulationBoundaryFeedback(object sender, ManipulationBoundaryFeedbackEventArgs e)
        {
            e.Handled = true;
        }

        private void HyperlinkSourceToICCRepository_Click(object sender, RoutedEventArgs e)
        {
            Process.Start("https://gitea.bliemhax.com/kriastans/InkCanvasForClass");
            HideSubPanels();
        }

        private void HyperlinkSourceToPresentRepository_Click(object sender, RoutedEventArgs e)
        {
            Process.Start("https://github.com/ChangSakura/Ink-Canvas");
            HideSubPanels();
        }

        private void HyperlinkSourceToOringinalRepository_Click(object sender, RoutedEventArgs e)
        {
            Process.Start("https://github.com/WXRIW/Ink-Canvas");
            HideSubPanels();
        }

        private void UpdatePackageArchitectureSelector_Checked(object sender, RoutedEventArgs e)
        {
            if (!isLoaded) return;
            if (!(sender is RadioButton radioButton) || radioButton.Tag == null) return;

            if (!Enum.TryParse(radioButton.Tag.ToString(), true, out UpdatePackageArchitecture newArch) ||
                newArch == UpdatePackageArchitecture.Auto)
                return;

            if (Settings.Startup.UpdatePackageArchitecture == newArch)
                return;

            Settings.Startup.UpdatePackageArchitecture = newArch;
            SaveSettingsToFile();
            LogHelper.WriteLogToFile($"Settings | Update package architecture: {newArch}");
        }





        #region 底部按钮水平位置控制


        #endregion

        #region 文件关联管理


        #endregion

        public double QuickPanelUnfoldedMargin => 8.0;
        public double QuickPanelFoldedMargin => -60.0;

        public void ApplySidePanelSettings()
        {
            LeftSidePanel?.ApplySettings();
            RightSidePanel?.ApplySettings();
            ApplyQuickPanelLayoutSettings();
        }

        public void ApplyQuickPanelLayoutSettings()
        {
            if (LeftQuickPanelBorder != null)
            {
                LeftQuickPanelBorder.CornerRadius = new CornerRadius(6);
                LeftQuickPanelBorder.ClipToBounds = false;
            }
            if (LeftQuickPanelShadow != null)
            {
                LeftQuickPanelShadow.Opacity = 0.3;
            }

            if (RightQuickPanelBorder != null)
            {
                RightQuickPanelBorder.CornerRadius = new CornerRadius(6);
                RightQuickPanelBorder.ClipToBounds = false;
            }
            if (RightQuickPanelShadow != null)
            {
                RightQuickPanelShadow.Opacity = 0.3;
            }

            // 拖动把手会直接改这些元素的 Margin（拖拽是位置的真值来源）。
            // 先把弹簧偏移归零，否则残留的视觉位移会叠加到新 Margin 上，
            // 表现是"拖动时把手追不上鼠标 / 松手后跳一下"。
            SnapFloatingBarMotionToLayout();

            // Update unfolded/folded margins in real-time
            if (LeftUnFoldButtonQuickPanel != null)
            {
                var leftMargin = LeftUnFoldButtonQuickPanel.Margin;
                double newLeft = LeftUnFoldButtonQuickPanel.Visibility == Visibility.Visible ? QuickPanelUnfoldedMargin : QuickPanelFoldedMargin;
                LeftUnFoldButtonQuickPanel.Margin = new Thickness(newLeft, leftMargin.Top, leftMargin.Right, leftMargin.Bottom);
            }
            if (RightUnFoldButtonQuickPanel != null)
            {
                var rightMargin = RightUnFoldButtonQuickPanel.Margin;
                double newRight = RightUnFoldButtonQuickPanel.Visibility == Visibility.Visible ? QuickPanelUnfoldedMargin : QuickPanelFoldedMargin;
                RightUnFoldButtonQuickPanel.Margin = new Thickness(rightMargin.Left, rightMargin.Top, newRight, rightMargin.Bottom);
            }

            if (LeftSidePanel != null)
            {
                var leftMargin = LeftSidePanel.Margin;
                double newLeft = LeftSidePanel.Visibility == Visibility.Visible ? -10.0 : QuickPanelFoldedMargin;
                LeftSidePanel.Margin = new Thickness(newLeft, leftMargin.Top, leftMargin.Right, leftMargin.Bottom);
            }
            if (RightSidePanel != null)
            {
                var rightMargin = RightSidePanel.Margin;
                double newRight = RightSidePanel.Visibility == Visibility.Visible ? -10.0 : QuickPanelFoldedMargin;
                RightSidePanel.Margin = new Thickness(rightMargin.Left, rightMargin.Top, newRight, rightMargin.Bottom);
            }
        }

    }
}



