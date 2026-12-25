using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        /// <summary>
        /// 处理背景颜色按钮点击事件，显示或隐藏背景颜色选项面板
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        /// <remarks>
        /// - 检查应用是否已加载
        /// - 创建背景选项面板（如果不存在）
        /// - 显示或隐藏背景选项面板
        /// - 隐藏其他可能显示的面板
        /// - 处理白板/黑板模式切换
        /// - 更新背景颜色和墨迹颜色
        /// </remarks>
        private void BoardChangeBackgroundColorBtn_MouseUp(object sender, RoutedEventArgs e)
        {
            if (!isLoaded) return;

            if (AnimationsHelper.IsPopupTargetingOpen(BackgroundPalette))
            {
                AnimationsHelper.HidePopupWithSlideAndFade(BackgroundPalette);
            }
            else
            {
                HideSubPanels();
                LoadCustomBackgroundColor(applyToCanvas: false);
                UpdateBackgroundButtonsState();
                AnimationsHelper.ShowPopupWithSlideAndFade(BackgroundPalette);
                _popupManager?.BringToFront(BackgroundPalette);
            }
        }

        private void WhiteboardModeBtn_MouseUp(object sender, MouseButtonEventArgs e)
        {
            Settings.Canvas.UsingWhiteboard = true;
            SaveSettingsToFile();
            ICCWaterMarkDark.Visibility = Visibility.Visible;
            ICCWaterMarkWhite.Visibility = Visibility.Collapsed;

            Color defaultWhiteboardColor = Color.FromRgb(255, 255, 255);

            if (currentMode == 1)
            {
                CustomBackgroundColor = defaultWhiteboardColor;
                CustomBackgroundPattern = 0;
                string colorHex = $"#{defaultWhiteboardColor.R:X2}{defaultWhiteboardColor.G:X2}{defaultWhiteboardColor.B:X2}";
                Settings.Canvas.CustomBackgroundColor = colorHex;
                Settings.Canvas.CustomBackgroundPattern = 0;
                ApplyBackgroundPresentation(defaultWhiteboardColor, 0);
                UpdateRGBSliders(defaultWhiteboardColor);
                UpdateBackgroundPatternButtonsState();
                UpdateColorPreviewFromSliders();
                SaveSettingsToFile();
            }

            CheckLastColor(0);
            forceEraser = false;
            CheckColorTheme(true);
            UpdateBackgroundButtonsState();
        }

        private void BlackboardModeBtn_MouseUp(object sender, MouseButtonEventArgs e)
        {
            Settings.Canvas.UsingWhiteboard = false;
            SaveSettingsToFile();
            ICCWaterMarkWhite.Visibility = Visibility.Visible;
            ICCWaterMarkDark.Visibility = Visibility.Collapsed;

            Color defaultBlackboardColor = Color.FromRgb(22, 41, 36);

            if (currentMode == 1)
            {
                CustomBackgroundColor = defaultBlackboardColor;
                CustomBackgroundPattern = 0;
                string colorHex = $"#{defaultBlackboardColor.R:X2}{defaultBlackboardColor.G:X2}{defaultBlackboardColor.B:X2}";
                Settings.Canvas.CustomBackgroundColor = colorHex;
                Settings.Canvas.CustomBackgroundPattern = 0;
                ApplyBackgroundPresentation(defaultBlackboardColor, 0);
                UpdateRGBSliders(defaultBlackboardColor);
                UpdateBackgroundPatternButtonsState();
                UpdateColorPreviewFromSliders();
                SaveSettingsToFile();
            }

            CheckLastColor(5);
            forceEraser = false;
            CheckColorTheme(true);
            UpdateBackgroundButtonsState();
        }

        private void DarkModeBtn_MouseUp(object sender, MouseButtonEventArgs e)
        {
            Settings.Canvas.UsingWhiteboard = false;
            SaveSettingsToFile();
            ICCWaterMarkWhite.Visibility = Visibility.Visible;
            ICCWaterMarkDark.Visibility = Visibility.Collapsed;

            Color darkModeColor = Color.FromRgb(0, 0, 0);

            if (currentMode == 1)
            {
                CustomBackgroundColor = darkModeColor;
                CustomBackgroundPattern = 0;
                string colorHex = $"#{darkModeColor.R:X2}{darkModeColor.G:X2}{darkModeColor.B:X2}";
                Settings.Canvas.CustomBackgroundColor = colorHex;
                Settings.Canvas.CustomBackgroundPattern = 0;
                ApplyBackgroundPresentation(darkModeColor, 0);
                UpdateRGBSliders(darkModeColor);
                UpdateBackgroundPatternButtonsState();
                UpdateColorPreviewFromSliders();
                SaveSettingsToFile();
            }

            CheckLastColor(5);
            forceEraser = false;
            CheckColorTheme(true);
            UpdateBackgroundButtonsState();
        }

        private void BackgroundRSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (BackgroundRValue != null)
            {
                BackgroundRValue.Text = ((int)e.NewValue).ToString();
                UpdateColorPreviewFromSliders();
            }
        }

        private void BackgroundGSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (BackgroundGValue != null)
            {
                BackgroundGValue.Text = ((int)e.NewValue).ToString();
                UpdateColorPreviewFromSliders();
            }
        }

        private void BackgroundBSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (BackgroundBValue != null)
            {
                BackgroundBValue.Text = ((int)e.NewValue).ToString();
                UpdateColorPreviewFromSliders();
            }
        }

        private void ApplyBackgroundColorBtn_Click(object sender, RoutedEventArgs e)
        {
            Color selectedColor = Color.FromRgb(
                (byte)BackgroundRSlider.Value,
                (byte)BackgroundGSlider.Value,
                (byte)BackgroundBSlider.Value
            );
            ApplyCustomBackgroundColor(selectedColor);
        }

        private void BackgroundPatternBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string tag }
                || !int.TryParse(tag, out int pattern))
                return;
            CustomBackgroundPattern = NormalizeBackgroundPattern(pattern);
            if (TryGetBackgroundPreviewColor(out var previewColor))
                ApplyCustomBackgroundColor(previewColor, showNotification: false);
            else
            {
                UpdateBackgroundPatternButtonsState();
                UpdateColorPreviewFromSliders();
            }
        }

        private void BackgroundColorPresetBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string tag }
                && BackgroundPatternVisual.TryParseHexRgb(tag, out var color))
                ApplyCustomBackgroundColor(color, showNotification: false);
        }

        private bool TryGetBackgroundPreviewColor(out Color color)
        {
            if (BackgroundRSlider != null
                && BackgroundGSlider != null
                && BackgroundBSlider != null)
            {
                color = Color.FromRgb(
                    (byte)BackgroundRSlider.Value,
                    (byte)BackgroundGSlider.Value,
                    (byte)BackgroundBSlider.Value);
                return true;
            }
            color = default;
            return false;
        }

        private void UpdateColorPreviewFromSliders()
        {
            if (TryGetBackgroundPreviewColor(out var previewColor))
            {
                if (BackgroundPalettePopupContent != null)
                    BackgroundPalettePopupContent.SetPreviewAppearance(
                        previewColor, CustomBackgroundPattern);
                else if (BackgroundColorPreview != null)
                    BackgroundColorPreview.Background =
                        CreateBackgroundBrush(previewColor, CustomBackgroundPattern);
            }
        }

        private void UpdateBackgroundButtonsState()
        {
            // 判断当前背景色最接近哪个预设
            bool isWhiteboard = Settings.Canvas.UsingWhiteboard;
            bool isDarkMode = false;
            if (!isWhiteboard && CustomBackgroundColor.HasValue)
            {
                Color c = CustomBackgroundColor.Value;
                // 如果背景色接近纯黑（RGB都很低），则认为是黑底模式
                if (c.R <= 10 && c.G <= 10 && c.B <= 10)
                    isDarkMode = true;
            }

            if (WhiteboardModeBtn != null)
            {
                WhiteboardModeBtn.Background = isWhiteboard ?
                    new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xeb)) :
                    new SolidColorBrush(Colors.LightGray);
                if (WhiteboardModeBtn.Child is TextBlock whiteboardText)
                {
                    whiteboardText.Foreground = isWhiteboard ?
                        new SolidColorBrush(Colors.White) :
                        new SolidColorBrush(Colors.Black);
                }
            }

            if (BlackboardModeBtn != null)
            {
                BlackboardModeBtn.Background = (!isWhiteboard && !isDarkMode) ?
                    new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xeb)) :
                    new SolidColorBrush(Colors.LightGray);
                if (BlackboardModeBtn.Child is TextBlock blackboardText)
                {
                    blackboardText.Foreground = (!isWhiteboard && !isDarkMode) ?
                        new SolidColorBrush(Colors.White) :
                        new SolidColorBrush(Colors.Black);
                }
            }

            if (DarkModeBtn != null)
            {
                DarkModeBtn.Background = isDarkMode ?
                    new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xeb)) :
                    new SolidColorBrush(Colors.LightGray);
                if (DarkModeBtn.Child is TextBlock darkModeText)
                {
                    darkModeText.Foreground = isDarkMode ?
                        new SolidColorBrush(Colors.White) :
                        new SolidColorBrush(Colors.Black);
                }
            }
        }

        /// <summary>
        /// 当前自定义背景色
        /// </summary>
        private Color? CustomBackgroundColor { get; set; }

        /// <summary>当前背景样式：0=纯色，1=点阵，2=网格。</summary>
        private int CustomBackgroundPattern { get; set; }

        /// <summary>
        /// 更新颜色预览框的颜色
        /// </summary>
        private void UpdateColorPreview(Border colorPreview, Slider rSlider, Slider gSlider, Slider bSlider)
        {
            Color previewColor = Color.FromRgb(
                (byte)rSlider.Value,
                (byte)gSlider.Value,
                (byte)bSlider.Value
            );
            colorPreview.Background = CreateBackgroundBrush(previewColor, CustomBackgroundPattern);
        }

        /// <summary>
        /// 应用自定义背景颜色
        /// </summary>
        private void ApplyCustomBackgroundColor(Color color, bool showNotification = true)
        {
            // 保存当前选择的颜色
            CustomBackgroundColor = color;
            CustomBackgroundPattern = NormalizeBackgroundPattern(CustomBackgroundPattern);

            // 将颜色转换为十六进制字符串并保存到设置中
            string colorHex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            Settings.Canvas.CustomBackgroundColor = colorHex;
            Settings.Canvas.CustomBackgroundPattern = CustomBackgroundPattern;

            // 只在白板或黑板模式下应用自定义背景色
            if (currentMode == 1) // 白板或黑板模式
            {
                // 设置白板/黑板模式下的背景
                ApplyBackgroundPresentation(color, CustomBackgroundPattern);
                // 背景亮度变化后同步调整时间和一言的文字颜色，避免同色看不清
                UpdateWatermarkForegroundByBackground();
            }

            // 保存设置
            SaveSettingsToFile();

            // 立即更新界面
            UpdateBackgroundButtonsState();
            UpdateRGBSliders(color);
            UpdateBackgroundPatternButtonsState();
            UpdateColorPreviewFromSliders();

            // 显示提示信息
            if (showNotification)
                ShowNotification(string.Format(MainWindowStrings.Main_Board_CustomBgApplied, colorHex));
        }

        /// <summary>
        /// 从设置中加载自定义背景色
        /// </summary>
        private void LoadCustomBackgroundColor(bool applyToCanvas = true)
        {
            CustomBackgroundPattern = NormalizeBackgroundPattern(Settings.Canvas.CustomBackgroundPattern);
            if (!string.IsNullOrEmpty(Settings.Canvas.CustomBackgroundColor))
            {
                try
                {
                    // 解析颜色字符串
                    string colorHex = Settings.Canvas.CustomBackgroundColor;
                    if (colorHex.StartsWith("#") && colorHex.Length == 7) // #RRGGBB 格式
                    {
                        byte r = Convert.ToByte(colorHex.Substring(1, 2), 16);
                        byte g = Convert.ToByte(colorHex.Substring(3, 2), 16);
                        byte b = Convert.ToByte(colorHex.Substring(5, 2), 16);

                        // 保存到内存中
                        CustomBackgroundColor = Color.FromRgb(r, g, b);
                    }
                }
                catch (Exception ex)
                {
                    // 解析失败，根据当前模式设置默认颜色
                    if (!Settings.Canvas.UsingWhiteboard)
                    {
                        // 黑板模式默认颜色
                        CustomBackgroundColor = Color.FromRgb(22, 41, 36);
                    }
                    else
                    {
                        // 白板模式默认颜色
                        CustomBackgroundColor = Color.FromRgb(234, 235, 237);
                    }

                    // 可以在这里记录日志
                    Console.WriteLine($"解析自定义背景色失败: {ex.Message}");
                }
            }
            else
            {
                // 如果没有设置自定义背景色，根据当前模式设置默认颜色
                if (!Settings.Canvas.UsingWhiteboard)
                {
                    // 黑板模式默认颜色
                    CustomBackgroundColor = Color.FromRgb(22, 41, 36);
                }
                else
                {
                    // 白板模式默认颜色
                    CustomBackgroundColor = Color.FromRgb(234, 235, 237);
                }
            }

            // 当前页可能来自 UInk，颜色/图案体现在实际画布 brush 上；
            // 打开菜单或模式切换时不能拿全局设置把它覆盖回纯色。
            if (currentMode == 1 && _activeBackgroundColor.HasValue
                && GridBackgroundCover.Background is SolidColorBrush or DrawingBrush)
            {
                CustomBackgroundColor = _activeBackgroundColor.Value;
                CustomBackgroundPattern = NormalizeBackgroundPattern(_activeBackgroundPattern);
            }

            // 只在白板或黑板模式下应用自定义背景色
            if (applyToCanvas && currentMode == 1 && CustomBackgroundColor.HasValue) // 白板或黑板模式
            {
                // 设置白板/黑板模式下的背景
                ApplyBackgroundPresentation(CustomBackgroundColor.Value, CustomBackgroundPattern);
            }

            UpdateBackgroundPatternButtonsState();
            if (CustomBackgroundColor.HasValue)
                UpdateRGBSliders(CustomBackgroundColor.Value);
            UpdateColorPreviewFromSliders();
        }

        private void UpdateBackgroundPatternButtonsState()
        {
            BackgroundPalettePopupContent?.SetBackgroundPattern(CustomBackgroundPattern);
        }

        /// <summary>
        /// 处理套索工具图标点击事件，切换到选择模式
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        /// <remarks>
        /// - 禁用橡皮擦模式
        /// - 禁用形状绘制模式
        /// - 设置当前工具模式为选择模式
        /// - 根据编辑模式设置光标
        /// </remarks>
        private void BoardLassoIcon_Click(object sender, RoutedEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryBlockFrozenPageMutation("切换到选择工具")) return;

            if (inkCanvas.EditingMode == InkCanvasEditingMode.Select)
            {
                if (_isVideoPresenterSpecialMode) return;
                ToggleSelectionOptionsPopup();
                return;
            }

            BtnSelect_Click(null, null);
            UpdateCurrentToolMode("select");
            SetCursorBasedOnEditingMode(inkCanvas);
            HideSubPanels("select");
        }

        /// <summary>
        /// 处理橡皮擦图标点击事件，切换到按笔画擦除模式
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        /// <remarks>
        /// - 禁用高级橡皮擦系统
        /// - 启用橡皮擦模式
        /// - 设置橡皮擦形状为圆形
        /// - 设置当前工具模式为按笔画擦除

        /// 处理删除图标点击事件，清空画布内容
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        /// <remarks>
        /// - 调用钢笔图标点击事件
        /// - 调用符号删除鼠标抬起事件
        /// - 根据设置决定是否清空图片
        /// - 如果设置为清空图片，则清空所有子元素
        /// - 否则，保存非笔画元素并在清空后恢复
        /// </remarks>
        private void BoardSymbolIconDelete_MouseUp(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("清除冻结页面内容")) return;
            PenIcon_Click(null, null);
            SymbolIconDelete_MouseUp(null, null);

            // Editable SecAgent rows/lines are children rather than InkCanvas strokes.
            // Remove them explicitly before the image-preservation branch.
            ClearSecAgentSceneElements();

            // 根据设置决定是否清空图片
            if (Settings.Canvas.ClearCanvasAlsoClearImages)
            {
                // 如果设置为清空图片，则直接清空所有子元素
                ShutdownAllCanvasMediaElements();
                inkCanvas.Children.Clear();
                ClearAllSelection();
            }
            if (inkCanvas.Strokes.Count == 0)
                _gpuInkHost?.ReleaseEmptySurfaceNow();
        }
        /// <summary>
        /// 处理删除墨迹和历史记录图标点击事件，清空画布内容和时间机器历史
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        /// <remarks>
        /// - 调用钢笔图标点击事件
        /// - 调用符号删除鼠标抬起事件
        /// - 根据设置决定是否清空时间机器历史
        /// - 根据设置决定是否清空图片
        /// - 如果设置为清空图片，则清空所有子元素
        /// - 否则，保存非笔画元素并在清空后恢复
        /// </remarks>
        private void BoardSymbolIconDeleteInkAndHistories_MouseUp(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("清除冻结页面内容")) return;
            PenIcon_Click(null, null);
            SymbolIconDelete_MouseUp(null, null);
            timeMachine.ClearStrokeHistory();
            if (currentMode != 0) ReleaseWhiteboardPageMemory(CurrentWhiteboardIndex);

            // Editable SecAgent rows/lines are children rather than InkCanvas strokes.
            ClearSecAgentSceneElements();

            // 根据设置决定是否清空图片
            if (Settings.Canvas.ClearCanvasAlsoClearImages)
            {
                // 如果设置为清空图片，则直接清空所有子元素
                ShutdownAllCanvasMediaElements();
                inkCanvas.Children.Clear();
                ClearAllSelection();
            }
            if (inkCanvas.Strokes.Count == 0)
            {
                _gpuInkHost?.ReleaseEmptySurfaceNow();
                ScheduleExplicitClearMemoryTrim();
            }
        }

        /// <summary>
        /// 处理启动希沃视频展台图标点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        /// <remarks>
        /// - 调用图片黑板鼠标抬起事件
        /// - 启动希沃视频展台软件
        /// </remarks>
        private void BoardLaunchEasiCamera_MouseUp(object sender, MouseButtonEventArgs e)
        {
            ImageBlackboard_MouseUp(null, null);
            SoftwareLauncher.LaunchEasiCamera("希沃视频展台");
        }

        /// <summary>
        /// 处理启动Desmos计算器图标点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        /// <remarks>
        /// - 立即隐藏所有子面板
        /// - 调用图片黑板鼠标抬起事件
        /// - 打开Desmos计算器网页
        /// </remarks>
        private void BoardLaunchDesmos_MouseUp(object sender, MouseButtonEventArgs e)
        {
            HideSubPanelsImmediately();
            ImageBlackboard_MouseUp(null, null);
            Process.Start("https://www.desmos.com/calculator?lang=zh-CN");
        }

        /// <summary>
        /// 根据当前背景颜色更新RGB滑块的值
        /// </summary>
        private void UpdateRGBSliders(Color color)
        {
            if (BackgroundRSlider != null) BackgroundRSlider.Value = color.R;
            if (BackgroundGSlider != null) BackgroundGSlider.Value = color.G;
            if (BackgroundBSlider != null) BackgroundBSlider.Value = color.B;
            if (BackgroundRValue != null) BackgroundRValue.Text = color.R.ToString();
            if (BackgroundGValue != null) BackgroundGValue.Text = color.G.ToString();
            if (BackgroundBValue != null) BackgroundBValue.Text = color.B.ToString();
        }
    }
}
