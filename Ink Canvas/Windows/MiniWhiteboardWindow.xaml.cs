using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Ink_Canvas
{
    /// <summary>
    /// MiniWhiteboardWindow.xaml 的交互逻辑
    /// 浮窗小白板，提供简易的书写和绘图功能，支持多页管理和PPT联动
    /// </summary>
    public partial class MiniWhiteboardWindow : HandyControl.Controls.Window
    {

        // Page management
        private const int MaxPages = 99;
        private readonly List<StrokeCollection> _pageStrokes = new List<StrokeCollection>();
        private readonly List<TimeMachineHistory[]> _pageHistories = new List<TimeMachineHistory[]>();
        private int _currentPageIndex = 0; // 0-based internal index
        private int _totalCount = 1;
        private WindowBackdropHelper.WindowBackdropResult _lastWindowBackdropResult;
        private string _lastWindowBackdropName = "None";
        private bool _lastWindowBackdropIsDark;
        private bool _hasWindowBackdropState;

        // Undo/redo per page
        private readonly List<bool> _pageLastModeIsRedo = new List<bool>();

        public MiniWhiteboardWindow()
        {
            InitializeComponent();

            // Initialize first page
            _pageStrokes.Add(new StrokeCollection());
            _pageHistories.Add(new TimeMachineHistory[] { });
            _pageLastModeIsRedo.Add(false);

            UpdatePageInfo();
            UpdateToolButtonsState();
        }

        #region Window Events

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // Apply settings
            var settings = MainWindow.Settings.MiniWhiteboard ??= new MiniWhiteboardSettings();
            Width = settings.DefaultWidth;
            Height = settings.DefaultHeight;
            Opacity = settings.DefaultOpacity;

            HandyThemeHelper.Apply(MainWindow.Settings);
            ApplyWindowBackdrop();

            // Apply pen settings
            ApplyPenSettings();

            LogHelper.WriteLogToFile("小白板窗口已打开", LogHelper.LogType.Event);
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (IsLoaded && WindowState != WindowState.Minimized)
            {
                ApplyWindowBackdrop();
            }
        }

        private void ApplyWindowBackdrop() => ApplyWindowBackdropWithOpacity(null);

        private void ApplyWindowBackdropWithOpacity(double? opacityOverride)
        {
            var settings = MainWindow.Settings;
            var isDark = HandyThemeHelper.ResolveIsDark(settings);
            var backdropName = settings?.Appearance?.WindowBackdrop ?? "None";
            var opacity = WindowBackdropHelper.NormalizeBackdropOpacity(
                opacityOverride ?? WindowBackdropHelper.ResolveConfiguredBackdropOpacity(settings));
            var result = WindowBackdropHelper.ApplyBackdrop(
                this,
                backdropName,
                isDark,
                opacity);
            _lastWindowBackdropResult = result;
            _lastWindowBackdropName = backdropName;
            _lastWindowBackdropIsDark = isDark;
            _hasWindowBackdropState = true;
            Background = WindowBackdropHelper.GetBackdropSurfaceBrush(
                this,
                backdropName,
                isDark,
                opacity,
                result);
        }

        internal void RefreshWindowBackdrop(double? opacity = null)
        {
            var settings = MainWindow.Settings;
            var isDark = HandyThemeHelper.ResolveIsDark(settings);
            var backdropName = settings?.Appearance?.WindowBackdrop ?? "None";
            var resolvedOpacity = WindowBackdropHelper.NormalizeBackdropOpacity(
                opacity ?? WindowBackdropHelper.ResolveConfiguredBackdropOpacity(settings));

            if (!_hasWindowBackdropState ||
                isDark != _lastWindowBackdropIsDark ||
                !string.Equals(
                    backdropName,
                    _lastWindowBackdropName,
                    StringComparison.OrdinalIgnoreCase))
            {
                ApplyWindowBackdropWithOpacity(resolvedOpacity);
                return;
            }

            var result = _lastWindowBackdropResult;
            if (result.Applied && result.UsesLegacyAccent)
            {
                var applied = WindowBackdropHelper.ReapplyLegacyEffect(
                    this,
                    backdropName,
                    isDark,
                    resolvedOpacity,
                    forceReset: false);
                result = new WindowBackdropHelper.WindowBackdropResult(applied, true);
                _lastWindowBackdropResult = result;
            }

            Background = WindowBackdropHelper.GetBackdropSurfaceBrush(
                this,
                backdropName,
                isDark,
                resolvedOpacity,
                result);
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            // Save current page strokes before closing
            SaveCurrentPage();

            LogHelper.WriteLogToFile("小白板窗口已关闭", LogHelper.LogType.Event);
        }

        private void MiniTitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
                return;

            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // The window can be closing or temporarily unavailable for dragging.
            }

            e.Handled = true;
        }

        #endregion

        #region Tool Buttons

        private void PenBtn_Click(object sender, MouseButtonEventArgs e)
        {
            MiniInkCanvas.EditingMode = InkCanvasEditingMode.Ink;
            UpdateToolButtonsState();
        }

        private void EraserBtn_Click(object sender, MouseButtonEventArgs e)
        {
            MiniInkCanvas.EditingMode = InkCanvasEditingMode.EraseByStroke;
            UpdateToolButtonsState();
        }

        private void UndoBtn_Click(object sender, MouseButtonEventArgs e)
        {
            if (MiniInkCanvas.Strokes.Count == 0) return;

            SaveCurrentPage();

            // Simple undo: remove last stroke
            var lastStroke = MiniInkCanvas.Strokes[MiniInkCanvas.Strokes.Count - 1];
            MiniInkCanvas.Strokes.Remove(lastStroke);

            // Store in redo history
            var history = _pageHistories[_currentPageIndex];
            if (history == null)
            {
                history = new TimeMachineHistory[] { };
                _pageHistories[_currentPageIndex] = history;
            }
        }

        private void ClearBtn_Click(object sender, MouseButtonEventArgs e)
        {
            if (MiniInkCanvas.Strokes.Count == 0) return;

            SaveCurrentPage();
            MiniInkCanvas.Strokes.Clear();
        }

        private static readonly Brush SelectedBrush = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));

        private void UpdateToolButtonsState()
        {
            bool isInkMode = MiniInkCanvas.EditingMode == InkCanvasEditingMode.Ink;

            var iconFg = FindResource("IconForeground") as Brush ?? Brushes.White;
            var selected = FindResource("FloatingBarAccentBrush") as Brush ?? SelectedBrush;

            // Update pen button visual
            if (PenBtn != null)
            {
                PenBtn.Background = isInkMode ? selected : Brushes.Transparent;
            }

            // Update eraser button visual
            if (EraserBtn != null)
            {
                EraserBtn.Background = !isInkMode ? selected : Brushes.Transparent;
            }
        }

        #endregion

        #region Page Management

        private void PrevPageBtn_Click(object sender, MouseButtonEventArgs e)
        {
            if (_currentPageIndex <= 0) return;
            SwitchToPage(_currentPageIndex - 1);
        }

        private void NextPageBtn_Click(object sender, MouseButtonEventArgs e)
        {
            if (_currentPageIndex >= _totalCount - 1)
            {
                // Add new page
                AddNewPage();
            }
            else
            {
                SwitchToPage(_currentPageIndex + 1);
            }
        }

        private void AddPageBtn_Click(object sender, MouseButtonEventArgs e)
        {
            if (_totalCount >= MaxPages) return;
            AddNewPage();
        }

        private void AddNewPage()
        {
            if (_totalCount >= MaxPages) return;

            SaveCurrentPage();

            _pageStrokes.Add(new StrokeCollection());
            _pageHistories.Add(new TimeMachineHistory[] { });
            _pageLastModeIsRedo.Add(false);
            _totalCount++;

            SwitchToPage(_totalCount - 1);
        }

        private void SwitchToPage(int targetIndex)
        {
            if (targetIndex < 0 || targetIndex >= _totalCount) return;

            // Save current page
            SaveCurrentPage();

            // Switch
            _currentPageIndex = targetIndex;

            // Restore strokes for target page
            MiniInkCanvas.Strokes.Clear();
            if (_pageStrokes[targetIndex] != null && _pageStrokes[targetIndex].Count > 0)
            {
                foreach (var stroke in _pageStrokes[targetIndex])
                {
                    MiniInkCanvas.Strokes.Add(stroke.Clone());
                }
            }

            UpdatePageInfo();
        }

        private void SaveCurrentPage()
        {
            if (_currentPageIndex < 0 || _currentPageIndex >= _pageStrokes.Count) return;

            // Clone current strokes to storage
            var strokes = new StrokeCollection();
            foreach (var stroke in MiniInkCanvas.Strokes)
            {
                strokes.Add(stroke.Clone());
            }
            _pageStrokes[_currentPageIndex] = strokes;
        }

        private void UpdatePageInfo()
        {
            if (PageInfoText != null)
            {
                PageInfoText.Text = $"{_currentPageIndex + 1}/{_totalCount}";
            }
        }

        #endregion

        #region PPT Integration

        // PPT 翻页事件由 MainWindow (MW_PPT.cs) 统一转发到 OnPPTSlideChangedExternal
        // 不再直接订阅 PPTManager.SlideShowNextSlide，避免双重触发

        #endregion

        #region Pen Settings

        // 调色盘颜色索引：0=White, 1=Black, 2=Red, 3=Orange, 4=Yellow, 5=Green, 6=Blue, 7=Purple
        private static readonly Color[] PaletteColors = new Color[]
        {
            Colors.White,
            Colors.Black,
            Color.FromRgb(0xFF, 0x00, 0x00), // Red
            Color.FromRgb(0xFF, 0xA5, 0x00), // Orange
            Color.FromRgb(0xFF, 0xFF, 0x00), // Yellow
            Color.FromRgb(0x16, 0xA3, 0x4A), // Green
            Color.FromRgb(0x25, 0x63, 0xEB), // Blue
            Color.FromRgb(0x93, 0x33, 0xEA), // Purple
        };

        private void ApplyPenSettings()
        {
            var settings = MainWindow.Settings.MiniWhiteboard ??= new MiniWhiteboardSettings();

            // 优先使用 colorIndex，兼容旧的 penColor 字符串
            int colorIdx = settings.CurrentColorIndex;
            if (colorIdx >= 0 && colorIdx < PaletteColors.Length)
            {
                MiniInkCanvas.DefaultDrawingAttributes.Color = PaletteColors[colorIdx];
            }
            else if (!string.IsNullOrEmpty(settings.PenColor) && settings.PenColor.StartsWith("#"))
            {
                try
                {
                    MiniInkCanvas.DefaultDrawingAttributes.Color = (Color)ColorConverter.ConvertFromString(settings.PenColor);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"[MiniBoard] 迷你白板按颜色字符串设置笔色失败: {ex.Message}", LogHelper.LogType.Info);
                }
            }

            MiniInkCanvas.DefaultDrawingAttributes.Width = settings.PenWidth;
            MiniInkCanvas.DefaultDrawingAttributes.Height = settings.PenWidth;

            // 同步三个粗细预设按钮的选中高亮（不需重建按钮，只更新视觉）
            UpdatePenWidthPresetHighlight(settings.PenWidth);

            UpdateColorIndicator();
        }

        private void UpdateColorIndicator()
        {
            var settings = MainWindow.Settings.MiniWhiteboard ??= new MiniWhiteboardSettings();
            int idx = settings.CurrentColorIndex;
            if (idx >= 0 && idx < PaletteColors.Length)
            {
                ColorIndicator.Fill = new SolidColorBrush(PaletteColors[idx]);
            }
        }

        #endregion

        #region Color Palette

        private void ColorBtn_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 拦截 ColorBtn 自己的 MouseLeftButtonDown 事件：
            // 1. e.Handled = true 避免 WPF Popup 的 Outside-MouseDown 自动关掉 Popup 导致的「关-再开」循环
            // 2. StaysOpen=True 后我们自己管理关闭，第二次点 ColorBtn 也能干净地切换 IsOpen
            e.Handled = true;
            ColorPalettePopup.IsOpen = !ColorPalettePopup.IsOpen;
        }

        private void ColorPalettePopup_Closed(object sender, EventArgs e)
        {
            // Popup 关闭时清掉任何高亮态（目前没有视觉态，但留作未来扩展）
        }

        private void ColorSwatch_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is Ellipse ellipse && ellipse.Fill is SolidColorBrush brush)
            {
                Color selectedColor = brush.Color;
                MiniInkCanvas.DefaultDrawingAttributes.Color = selectedColor;
                ColorIndicator.Fill = new SolidColorBrush(selectedColor);

                // 保存颜色索引到 settings
                var settings = MainWindow.Settings.MiniWhiteboard ??= new MiniWhiteboardSettings();
                int idx = Array.IndexOf(PaletteColors, selectedColor);
                if (idx >= 0)
                {
                    settings.CurrentColorIndex = idx;
                    settings.PenColor = selectedColor.ToString();
                }

                ColorPalettePopup.IsOpen = false;
                e.Handled = true;
            }
        }

        #endregion

        #region Pen Width Preset Buttons (in-window)

        // Tag 值与 DrawingAttributes.Width 一致：2.5 / 5 / 10
        private void PenWidthPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string tag } &&
                double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var width))
            {
                ApplyPenWidthPreset(width);
            }
        }

        private void ApplyPenWidthPreset(double width)
        {
            MiniInkCanvas.DefaultDrawingAttributes.Width = width;
            MiniInkCanvas.DefaultDrawingAttributes.Height = width;

            var settings = MainWindow.Settings.MiniWhiteboard ??= new MiniWhiteboardSettings();
            settings.PenWidth = width;

            UpdatePenWidthPresetHighlight(width);
        }

        private void UpdatePenWidthPresetHighlight(double width)
        {
            // 让点高亮显示（背景变色），未点保持透明
            var presets = new[] { PenWidthBtnSmall, PenWidthBtnMid, PenWidthBtnLarge };
            foreach (var btn in presets)
            {
                if (btn == null) continue;
                if (btn.Tag is string s &&
                    double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) &&
                    Math.Abs(v - width) < 0.01)
                {
                    btn.Background = new SolidColorBrush(Color.FromArgb(0x55, 0x88, 0x88, 0x88));
                }
                else
                {
                    btn.Background = Brushes.Transparent;
                }
            }
        }

        #endregion

        #region Fold Button

        private void FoldBtn_Click(object _, MouseButtonEventArgs e)
        {
            e.Handled = true;
            SaveCurrentPage();
            Hide();
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// 外部调用：PPT页面切换时通知小白板（由 MainWindow 转发）
        /// </summary>
        public void OnPPTSlideChangedExternal(int slideIndex)
        {
            if (!MainWindow.Settings.MiniWhiteboard.SyncWithPPTPages) return;
            if (slideIndex < 0 || slideIndex >= MaxPages) return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                while (_totalCount <= slideIndex && _totalCount < MaxPages)
                {
                    _pageStrokes.Add(new StrokeCollection());
                    _pageHistories.Add(new TimeMachineHistory[] { });
                    _pageLastModeIsRedo.Add(false);
                    _totalCount++;
                }

                SwitchToPage(Math.Min(slideIndex, _totalCount - 1));
            }));
        }

        /// <summary>
        /// 获取当前页面索引（0-based）
        /// </summary>
        public int CurrentPageIndex => _currentPageIndex;

        /// <summary>
        /// 获取总页数
        /// </summary>
        public int TotalPageCount => _totalCount;

        /// <summary>
        /// 外部调用：将墨迹插入当前小白板页面，自动缩放至可见范围内
        /// </summary>
        /// <param name="strokes">要插入的墨迹集合（坐标基于主画布全屏坐标系，会被克隆并缩放）</param>
        public void InsertStrokes(StrokeCollection strokes)
        {
            if (strokes == null || strokes.Count == 0) return;

            SaveCurrentPage();

            var cloned = strokes.Clone();

            // 将墨迹坐标从主画布（全屏）映射到小白板（缩放+居中）
            TransformStrokesToMiniCanvas(cloned);

            MiniInkCanvas.Strokes.Add(cloned);

            // 确保新插入的墨迹不处于选中态（参考ICA克隆模式）
            MiniInkCanvas.Select((StrokeCollection)null);

            SaveCurrentPage();
        }

        /// <summary>
        /// 将墨迹坐标从全屏主画布映射到小白板画布（等比缩放+居中）
        /// </summary>
        private void TransformStrokesToMiniCanvas(StrokeCollection strokes)
        {
            if (strokes.Count == 0) return;

            // 主画布尺寸 = 屏幕分辨率（墨迹坐标基于此）
            var screen = System.Windows.Forms.Screen.PrimaryScreen;
            if (screen == null) return;
            double mainWidth = screen.Bounds.Width;
            double mainHeight = screen.Bounds.Height;
            if (mainWidth <= 0 || mainHeight <= 0) return;

            // 小白板画布实际渲染尺寸
            double miniWidth = MiniInkCanvas.ActualWidth;
            double miniHeight = MiniInkCanvas.ActualHeight;
            if (miniWidth <= 0 || miniHeight <= 0) return;

            // 避免与屏幕尺寸完全相同时不做无意义变换
            if (Math.Abs(mainWidth - miniWidth) < 1 && Math.Abs(mainHeight - miniHeight) < 1) return;

            // 等比缩放因子（取较小比，确保完全可见）
            double scaleX = miniWidth / mainWidth;
            double scaleY = miniHeight / mainHeight;
            double scale = Math.Min(scaleX, scaleY);

            // 偏移量：缩放后居中
            double scaledWidth = mainWidth * scale;
            double scaledHeight = mainHeight * scale;
            double offsetX = (miniWidth - scaledWidth) / 2.0;
            double offsetY = (miniHeight - scaledHeight) / 2.0;

            var m = new Matrix();
            m.Scale(scale, scale);
            m.Translate(offsetX, offsetY);

            foreach (var stroke in strokes)
            {
                var pts = stroke.StylusPoints;
                var newPts = new StylusPointCollection();
                foreach (var pt in pts)
                {
                    var transformed = m.Transform(new Point(pt.X, pt.Y));
                    newPts.Add(new StylusPoint(transformed.X, transformed.Y, pt.PressureFactor));
                }
                stroke.StylusPoints = newPts;
            }
        }

        #endregion
    }
}
