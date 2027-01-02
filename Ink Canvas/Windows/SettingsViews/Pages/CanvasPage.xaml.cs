using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class CanvasPage : SettingsPageBase
    {
        private bool _isLoaded = false;

        public CanvasPage()
        {
            InitializeComponent();
            Loaded += CanvasPage_Loaded;
        }

        private void CanvasPage_Loaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;

            try
            {
                var settings = SettingsManager.Settings;

                if (settings.Canvas != null)
                {
                    ComboBoxPointerBrushTipMode.SelectedIndex = Math.Clamp(settings.Canvas.PointerBrushTipMode, 0, 1);
                    ComboBoxPenPressureWidthMode.SelectedIndex = Math.Clamp(settings.Canvas.PenPressureWidthMode, 0, 2);
                    var requestedWetBackend = InkWetInkRouteResolver.GetRequestedWetInkBackend(settings);
                    ComboBoxWetInkBackend.SelectedIndex = WetInkBackendToIndex(requestedWetBackend);
                    if (ComboBoxItemWetInkBackendWinRt != null)
                    {
                        ComboBoxItemWetInkBackendWinRt.IsEnabled =
                            MainWindow.IsWinRtInkPlatformSupported;
                        if (!ComboBoxItemWetInkBackendWinRt.IsEnabled
                            && requestedWetBackend == WetInkBackend.WinRtInk)
                        {
                            ComboBoxWetInkBackend.SelectedIndex =
                                WetInkBackendToIndex(ResolveEffectiveWetBackend(settings));
                        }
                    }
                    ComboBoxWinRtLaserWetBackend.SelectedIndex =
                        WinRtLaserWetBackendToIndex(settings.Canvas.WinRtLaserWetBackend);
                    ComboBoxDryInkPresenter.SelectedIndex =
                        DryInkPresenterToIndex(
                            settings.Advanced?.DryInkPresenter
                            ?? DryInkPresentationBackend.Auto);
                    UpdateInkBackendDependentControls();

                    BrushAutoRestoreTimesTextBox.Text = settings.Canvas.BrushAutoRestoreTimes ?? string.Empty;
                    LoadBrushAutoRestoreColor(settings.Canvas.BrushAutoRestoreColor);

                    // 鼠标 / 数位板笔 / 触摸屏光标分别独立配置。
                    ComboBoxMouseCursorType.SelectedIndex = MouseCursorTypeToComboIndex(settings.Canvas.MouseCursorType);
                    CustomMouseCursorPathText.Text = settings.Canvas.CustomMouseCursorPath ?? string.Empty;
                    UpdateCustomMouseCursorPathVisibility();

                    ComboBoxStylusCursorType.SelectedIndex = Math.Clamp(settings.Canvas.StylusCursorType, 0, 4);
                    CustomStylusCursorPathText.Text = settings.Canvas.CustomStylusCursorPath ?? string.Empty;
                    UpdateCustomStylusCursorPathVisibility();

                    ComboBoxTouchCursorType.SelectedIndex = Math.Clamp(settings.Canvas.TouchCursorType, 0, 4);
                    CustomTouchCursorPathText.Text = settings.Canvas.CustomTouchCursorPath ?? string.Empty;
                    UpdateCustomTouchCursorPathVisibility();

                    // 加载扩展画布提示自动隐藏延时（设置存储为毫秒，界面以秒为单位）
                    if (settings.Canvas.EdgeExpandAutoHideMs < 1000 || settings.Canvas.EdgeExpandAutoHideMs > 30000)
                    {
                        settings.Canvas.EdgeExpandAutoHideMs = 5000;
                        SettingsManager.SaveSettingsToFile();
                    }
                    EdgeExpandHintAutoHideDelaySlider.Value = settings.Canvas.EdgeExpandAutoHideMs / 1000.0;
                    EdgeExpandHintAutoHideDelayText.Text =
                        string.Format(CanvasStrings.Canvas_SecondsFormat, EdgeExpandHintAutoHideDelaySlider.Value);

                    // 加载批注状态点提示设置
                    AnnotationDotHintClusterRadiusSlider.Value = settings.Canvas.AnnotationDotHintClusterRadius;
                    AnnotationDotHintClusterRadiusText.Text = $"{settings.Canvas.AnnotationDotHintClusterRadius:F0} px";
                    AnnotationDotHintStrokeLengthSlider.Value = settings.Canvas.AnnotationDotHintStrokeLengthThreshold;
                    AnnotationDotHintStrokeLengthText.Text = $"{settings.Canvas.AnnotationDotHintStrokeLengthThreshold:F0} px";
                    AnnotationDotHintClickCountSlider.Value = settings.Canvas.AnnotationDotHintClickCount;
                    AnnotationDotHintClickCountText.Text = $"{settings.Canvas.AnnotationDotHintClickCount} 次";
                    AnnotationDotHintDisplayDurationSlider.Value = settings.Canvas.AnnotationDotHintDisplayDurationSeconds;
                    AnnotationDotHintDisplayDurationText.Text = $"{settings.Canvas.AnnotationDotHintDisplayDurationSeconds:F0} 秒";

                    // 更新触发区域预览
                    UpdateAnnotationDotHintPreview(settings.Canvas.AnnotationDotHintClusterRadius);

                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"加载画板设置时出错: {ex.Message}");
            }

            _isLoaded = true;
            SliderTouchHelper.AddTouchSupportToAllSliders(this);
        }

        private void ToggleSwitchMultithreadedInk_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;

            bool isOn = ToggleSwitchMultithreadedInk.IsOn;
            SettingsManager.Settings.RealtimeInk.MultithreadedRendering = isOn;
            // 兼容旧版本配置读取字段。
            SettingsManager.Settings.Advanced.IsMultithreadedInkEnabled = isOn;
            SettingsManager.SaveSettingsToFile();

            if (isOn)
                (Application.Current.MainWindow as MainWindow)?.MultithreadedInkLayer?.StartRenderThread();
        }

        private void LoadBrushAutoRestoreColor(string hex)
        {
            try
            {
                foreach (var item in ComboBoxBrushAutoRestoreColor.Items)
                {
                    if (item is ComboBoxItem cbi && cbi.Tag != null &&
                        string.Equals(cbi.Tag.ToString(), hex, StringComparison.OrdinalIgnoreCase))
                    {
                        ComboBoxBrushAutoRestoreColor.SelectedItem = cbi;
                        return;
                    }
                }
                ComboBoxBrushAutoRestoreColor.SelectedIndex = 0;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"加载画笔恢复颜色时出错: {ex.Message}");
            }
        }

        private void ComboBoxPointerBrushTipMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || ComboBoxPointerBrushTipMode.SelectedIndex < 0) return;
            SettingsManager.Settings.Canvas.PointerBrushTipMode = ComboBoxPointerBrushTipMode.SelectedIndex;
            SettingsActionHub.OnBrushTipModesChanged();
            SettingsManager.SaveSettingsToFile();
        }

        private void ComboBoxPenPressureWidthMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || ComboBoxPenPressureWidthMode.SelectedIndex < 0) return;
            SettingsManager.Settings.Canvas.PenPressureWidthMode = ComboBoxPenPressureWidthMode.SelectedIndex;
            SettingsActionHub.OnBrushTipModesChanged();
            SettingsManager.SaveSettingsToFile();
        }

        private void ComboBoxWetInkBackend_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            var selected = IndexToWetInkBackend(ComboBoxWetInkBackend.SelectedIndex);
            if (selected == WetInkBackend.WinRtInk && !MainWindow.IsWinRtInkPlatformSupported)
                return;

            SettingsManager.Settings.Canvas.WetInkBackend = selected;
            // 兼容旧版本读取字段；二者不再互相修改。
            SettingsManager.Settings.Canvas.UseWinRTInk = selected == WetInkBackend.WinRtInk;
            SettingsManager.SaveSettingsToFile();
            UpdateInkBackendDependentControls();

            var mainWindow = Application.Current.MainWindow as MainWindow;
            if (mainWindow == null) return;

            if (selected == WetInkBackend.WinRtInk)
                mainWindow.ResetWinRTInkFailure();
            mainWindow.ApplyRawInputModeChange();
            mainWindow.EnsureRealtimeStylusPipelineBinding();
        }

        private void ComboBoxWinRtLaserWetBackend_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!_isLoaded || ComboBoxWinRtLaserWetBackend.SelectedIndex < 0)
                return;

            var mode = IndexToWinRtLaserWetBackend(ComboBoxWinRtLaserWetBackend.SelectedIndex);
            SettingsManager.Settings.Canvas.WinRtLaserWetBackend = mode;
            SettingsManager.SaveSettingsToFile();
            UpdateInkBackendDependentControls();

            var mainWindow = Application.Current.MainWindow as MainWindow;
            if (mainWindow == null)
                return;

            if (mode == WinRtLaserWetBackend.WpfInkCanvas
                && InkWetInkRouteResolver.GetRequestedWetInkBackend(SettingsManager.Settings)
                    == WetInkBackend.WinRtInk)
            {
                mainWindow.ResetWinRTInkFailure();
            }
            mainWindow.ApplyRawInputModeChange();
            mainWindow.EnsureRealtimeStylusPipelineBinding();
        }

        private void ComboBoxDryInkPresenter_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!_isLoaded || ComboBoxDryInkPresenter.SelectedIndex < 0) return;
            SettingsManager.Settings.Advanced.DryInkPresenter =
                IndexToDryInkPresenter(ComboBoxDryInkPresenter.SelectedIndex);
            SettingsManager.SaveSettingsToFile();
        }

        private void UpdateInkBackendDependentControls()
        {
            var settings = SettingsManager.Settings;
            var route = InkWetInkRouteResolver.Resolve(
                settings,
                MainWindow.IsWinRtInkPlatformSupported
                && InkWetInkRouteResolver.GetRequestedWetInkBackend(settings) == WetInkBackend.WinRtInk);
            bool enabled = route.UsesWpfCustomWetInk;
            string smoothingTip = route.UsesWinRtInk
                ? "WinRT 原生湿墨使用系统曲线平滑（FitToCurve），并同步到干墨。"
                : route.UsesWpfInkCanvas
                    ? "WPF InkCanvas 原生湿墨使用 WPF 曲线拟合（FitToCurve），并同步到干墨。"
                    : route.HasFallback
                        ? route.FallbackReason
                        : null;
            string tip = route.UsesWinRtInk
                ? "WinRT InkPresenter 的预测和墨迹线程由系统管理。"
                : route.UsesWpfInkCanvas
                    ? "WPF InkCanvas 原生湿墨不使用应用自绘的笔迹预测和墨迹线程。"
                    : route.HasFallback
                        ? route.FallbackReason
                        : null;

            if (CardRawInputSmoothing != null)
            {
                CardRawInputSmoothing.IsEnabled = true;
                CardRawInputSmoothing.ToolTip = smoothingTip;
            }
            if (CardRawInputPrediction != null)
            {
                CardRawInputPrediction.IsEnabled = enabled;
                CardRawInputPrediction.ToolTip = tip;
            }
            if (ToggleSwitchMultithreadedInk != null)
            {
                ToggleSwitchMultithreadedInk.IsEnabled = enabled;
                ToggleSwitchMultithreadedInk.ToolTip = tip;
            }

            if (CardWinRtLaserWetBackend != null)
            {
                bool winRtSelected =
                    InkWetInkRouteResolver.GetRequestedWetInkBackend(settings)
                        == WetInkBackend.WinRtInk
                    && MainWindow.IsWinRtInkPlatformSupported;
                CardWinRtLaserWetBackend.IsEnabled = winRtSelected;
                CardWinRtLaserWetBackend.ToolTip = winRtSelected
                    ? null
                    : "仅当湿墨后端选择 WinRT InkPresenter 时生效。";
            }
        }

        private static int WetInkBackendToIndex(WetInkBackend backend) => backend switch
        {
            WetInkBackend.WpfInkCanvas => 0,
            WetInkBackend.WpfCustom => 1,
            WetInkBackend.WinRtInk => 2,
            _ => 1
        };

        private static WetInkBackend IndexToWetInkBackend(int index) => index switch
        {
            0 => WetInkBackend.WpfInkCanvas,
            2 => WetInkBackend.WinRtInk,
            _ => WetInkBackend.WpfCustom
        };

        private static int WinRtLaserWetBackendToIndex(WinRtLaserWetBackend backend) =>
            backend == WinRtLaserWetBackend.WpfInkCanvas ? 1 : 0;

        private static WinRtLaserWetBackend IndexToWinRtLaserWetBackend(int index) =>
            index == 1 ? WinRtLaserWetBackend.WpfInkCanvas : WinRtLaserWetBackend.SelfDrawn;

        private static int DryInkPresenterToIndex(DryInkPresentationBackend backend) =>
            backend switch
            {
                DryInkPresentationBackend.DirectComposition => 1,
                DryInkPresentationBackend.HwndSwapChain => 2,
                DryInkPresentationBackend.LayeredWindow => 2,
                DryInkPresentationBackend.WpfFallback => 3,
                _ => 0
            };

        private static DryInkPresentationBackend IndexToDryInkPresenter(int index) =>
            index switch
            {
                1 => DryInkPresentationBackend.DirectComposition,
                2 => DryInkPresentationBackend.HwndSwapChain,
                3 => DryInkPresentationBackend.WpfFallback,
                _ => DryInkPresentationBackend.Auto
            };

        private static WetInkBackend ResolveEffectiveWetBackend(Settings settings)
        {
            var requestedInput = InkWetInkRouteResolver.GetRequestedInputProvider(settings);
            return requestedInput == InkInputProvider.RawInput
                ? WetInkBackend.WpfCustom
                : WetInkBackend.WpfInkCanvas;
        }

        private void BrushAutoRestoreTimesTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.Canvas.BrushAutoRestoreTimes = BrushAutoRestoreTimesTextBox.Text ?? string.Empty;
            SettingsManager.SaveSettingsToFile();
        }

        private void ComboBoxBrushAutoRestoreColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            if (ComboBoxBrushAutoRestoreColor.SelectedItem is ComboBoxItem item)
            {
                string hex = item.Tag as string ?? string.Empty;
                SettingsManager.Settings.Canvas.BrushAutoRestoreColor = hex;
                SettingsManager.SaveSettingsToFile();
            }
        }

        private static int MouseCursorTypeToComboIndex(int cursorType) => cursorType switch
        {
            2 => 1,
            1 => 2,
            _ => 0
        };

        private static int ComboIndexToMouseCursorType(int selectedIndex) => selectedIndex switch
        {
            1 => 2,
            2 => 1,
            _ => 0
        };

        private void ComboBoxMouseCursorType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            int cursorType = ComboIndexToMouseCursorType(ComboBoxMouseCursorType.SelectedIndex);
            SettingsManager.Settings.Canvas.MouseCursorType = cursorType;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnMouseCursorTypeChanged(cursorType);
            UpdateCustomMouseCursorPathVisibility();
        }

        private void ComboBoxStylusCursorType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || ComboBoxStylusCursorType.SelectedIndex < 0) return;
            int cursorType = Math.Clamp(ComboBoxStylusCursorType.SelectedIndex, 0, 4);
            SettingsManager.Settings.Canvas.StylusCursorType = cursorType;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnStylusCursorTypeChanged(cursorType);
            UpdateCustomStylusCursorPathVisibility();
        }

        private void ComboBoxTouchCursorType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || ComboBoxTouchCursorType.SelectedIndex < 0) return;
            int cursorType = Math.Clamp(ComboBoxTouchCursorType.SelectedIndex, 0, 4);
            SettingsManager.Settings.Canvas.TouchCursorType = cursorType;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnTouchCursorTypeChanged(cursorType);
            UpdateCustomTouchCursorPathVisibility();
        }

        private void EdgeExpandHintAutoHideDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_isLoaded) return;
            double seconds = Math.Round(e.NewValue);
            EdgeExpandHintAutoHideDelayText.Text = string.Format(CanvasStrings.Canvas_SecondsFormat, seconds);
            SettingsManager.Settings.Canvas.EdgeExpandAutoHideMs = seconds * 1000;
            SettingsManager.SaveSettingsToFile();
        }

        private void AnnotationDotHintClusterRadiusSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_isLoaded) return;
            double value = Math.Round(e.NewValue);
            AnnotationDotHintClusterRadiusText.Text = $"{value:F0} px";
            SettingsManager.Settings.Canvas.AnnotationDotHintClusterRadius = value;
            UpdateAnnotationDotHintPreview(value);
            SettingsManager.SaveSettingsToFile();
        }

        private void AnnotationDotHintStrokeLengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_isLoaded) return;
            double value = Math.Round(e.NewValue);
            AnnotationDotHintStrokeLengthText.Text = $"{value:F0} px";
            SettingsManager.Settings.Canvas.AnnotationDotHintStrokeLengthThreshold = value;
            SettingsManager.SaveSettingsToFile();
        }

        private void AnnotationDotHintClickCountSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_isLoaded) return;
            int value = (int)Math.Round(e.NewValue);
            AnnotationDotHintClickCountText.Text = $"{value} 次";
            SettingsManager.Settings.Canvas.AnnotationDotHintClickCount = value;
            UpdateAnnotationDotHintPreview(SettingsManager.Settings.Canvas.AnnotationDotHintClusterRadius);
            SettingsManager.SaveSettingsToFile();
        }

        private void AnnotationDotHintDisplayDurationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_isLoaded) return;
            double value = Math.Round(e.NewValue);
            AnnotationDotHintDisplayDurationText.Text = $"{value:F0} 秒";
            SettingsManager.Settings.Canvas.AnnotationDotHintDisplayDurationSeconds = value;
            SettingsManager.SaveSettingsToFile();
        }

        // 预览板：点击画点追踪
        private readonly Queue<System.Windows.Point> _previewDotQueue = new Queue<System.Windows.Point>();
        private System.Windows.Point _previewMouseDownPoint;
        private bool _previewHintShown;

        private void UpdateAnnotationDotHintPreview(double radius)
        {
            if (AnnotationDotHintPreviewZone == null) return;

            // 预览圆圈大小：半径映射到圆圈直径（最小 16px，最大 120px）
            double circleSize = Math.Min(radius * 2, 120);
            circleSize = Math.Max(circleSize, 16);
            AnnotationDotHintPreviewZone.Width = circleSize;
            AnnotationDotHintPreviewZone.Height = circleSize;

            if (AnnotationDotHintPreviewLabel != null)
            {
                int clickCount = SettingsManager.Settings.Canvas.AnnotationDotHintClickCount;
                AnnotationDotHintPreviewLabel.Text = string.Format(Properties.FloatingBarStrings.Canvas_AnnotationDotHint_Settings_PreviewLabel, clickCount);
            }
        }

        private void AnnotationDotHintPreviewBoard_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var board = sender as System.Windows.UIElement;
            if (board == null) return;
            _previewMouseDownPoint = e.GetPosition(board);
        }

        private void AnnotationDotHintPreviewBoard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var board = sender as System.Windows.UIElement;
            if (board == null) return;

            var upPoint = e.GetPosition(board);
            double dx = upPoint.X - _previewMouseDownPoint.X;
            double dy = upPoint.Y - _previewMouseDownPoint.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);

            // 视为点击（移动 < 5px）
            if (dist > 5) return;

            DrawPreviewDot(_previewMouseDownPoint);
            TrackPreviewDot(_previewMouseDownPoint);
        }

        private void DrawPreviewDot(System.Windows.Point position)
        {
            if (AnnotationDotHintPreviewCanvas == null) return;

            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(200, 37, 99, 235)),
                IsHitTestVisible = false
            };
            System.Windows.Controls.Canvas.SetLeft(dot, position.X - 3);
            System.Windows.Controls.Canvas.SetTop(dot, position.Y - 3);
            AnnotationDotHintPreviewCanvas.Children.Add(dot);

            // 10 秒后渐隐消失
            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(10)
            };
            EventHandler tick = null;
            tick = (s, args) =>
            {
                timer.Stop();
                timer.Tick -= tick;
                var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(500));
                EventHandler completed = null;
                completed = (_, _) =>
                {
                    fadeOut.Completed -= completed;
                    AnnotationDotHintPreviewCanvas.Children.Remove(dot);
                };
                fadeOut.Completed += completed;
                dot.BeginAnimation(System.Windows.UIElement.OpacityProperty, fadeOut);
            };
            timer.Tick += tick;
            timer.Start();
        }

        private void TrackPreviewDot(System.Windows.Point position)
        {
            double boardW = AnnotationDotHintPreviewBoard?.ActualWidth ?? 300;
            double boardH = AnnotationDotHintPreviewBoard?.ActualHeight ?? 180;
            if (double.IsNaN(boardW) || boardW <= 0) boardW = 300;
            if (double.IsNaN(boardH) || boardH <= 0) boardH = 180;

            // 判断点是否在圆圈内
            double cx = boardW / 2;
            double cy = boardH / 2;
            double circleRadius = (AnnotationDotHintPreviewZone?.Width ?? 60) / 2;

            double distFromCenter = Math.Sqrt((position.X - cx) * (position.X - cx) + (position.Y - cy) * (position.Y - cy));
            if (distFromCenter > circleRadius) return; // 圈外点击不追踪

            _previewDotQueue.Enqueue(position);
            while (_previewDotQueue.Count > 10)
                _previewDotQueue.Dequeue();

            int clickCount = SettingsManager.Settings.Canvas.AnnotationDotHintClickCount;
            if (_previewDotQueue.Count < clickCount) return;

            // 检查最近 clickCount 个点是否都在圆圈内
            var arr = _previewDotQueue.ToArray();
            int start = arr.Length - clickCount;
            bool allInCircle = true;
            for (int i = start; i < arr.Length; i++)
            {
                double d = Math.Sqrt((arr[i].X - cx) * (arr[i].X - cx) + (arr[i].Y - cy) * (arr[i].Y - cy));
                if (d > circleRadius)
                {
                    allInCircle = false;
                    break;
                }
            }

            if (allInCircle && !_previewHintShown)
            {
                _previewHintShown = true;
                ShowPreviewHintFlash();
            }
        }

        private void ShowPreviewHintFlash()
        {
            if (AnnotationDotHintPreviewZone == null) return;

            // 圆圈闪烁表示触发（绿色）
            var flash = new System.Windows.Media.Animation.ColorAnimation
            {
                From = System.Windows.Media.Color.FromArgb(16, 34, 197, 94),
                To = System.Windows.Media.Color.FromArgb(160, 34, 197, 94),
                Duration = TimeSpan.FromMilliseconds(200),
                AutoReverse = true,
                RepeatBehavior = new System.Windows.Media.Animation.RepeatBehavior(3)
            };
            var brush = AnnotationDotHintPreviewZone.Fill as System.Windows.Media.SolidColorBrush;
            if (brush == null)
            {
                brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(16, 34, 197, 94));
                AnnotationDotHintPreviewZone.Fill = brush;
            }
            brush.BeginAnimation(System.Windows.Media.SolidColorBrush.ColorProperty, flash);

            // 圆边框也变绿
            AnnotationDotHintPreviewZone.Stroke = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(160, 34, 197, 94));

            // 在提示文字中显示"已触发"
            if (AnnotationDotHintPreviewLabel != null)
            {
                var origText = AnnotationDotHintPreviewLabel.Text;
                AnnotationDotHintPreviewLabel.Text = Properties.FloatingBarStrings.Canvas_AnnotationDotHint_Settings_PreviewTriggered;
                AnnotationDotHintPreviewLabel.Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(200, 37, 99, 235));

                // 3 秒后恢复
                var displaySeconds = SettingsManager.Settings.Canvas.AnnotationDotHintDisplayDurationSeconds;
                var timer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(displaySeconds)
                };
                EventHandler tick = null;
                tick = (s, args) =>
                {
                    timer.Stop();
                    timer.Tick -= tick;
                    _previewHintShown = false;
                    _previewDotQueue.Clear();
                    AnnotationDotHintPreviewLabel.Text = origText;
                    AnnotationDotHintPreviewLabel.Foreground = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromArgb(96, 0, 0, 0));
                    // 恢复圆圈原始颜色
                    AnnotationDotHintPreviewZone.Fill = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromArgb(16, 37, 99, 235));
                    AnnotationDotHintPreviewZone.Stroke = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromArgb(128, 37, 99, 235));
                };
                timer.Tick += tick;
                timer.Start();
            }
        }

        private void UpdateCustomMouseCursorPathVisibility()
        {
            if (CardCustomMouseCursorPath == null) return;
            // 不折叠隐藏卡片（保留分隔线语义一致），非自定义模式时置灰禁用。
            CardCustomMouseCursorPath.IsEnabled =
                ComboIndexToMouseCursorType(ComboBoxMouseCursorType.SelectedIndex) == 1;
        }

        private void UpdateCustomStylusCursorPathVisibility()
        {
            if (CardCustomStylusCursorPath == null) return;
            CardCustomStylusCursorPath.IsEnabled = ComboBoxStylusCursorType.SelectedIndex == 3;
        }

        private void UpdateCustomTouchCursorPathVisibility()
        {
            if (CardCustomTouchCursorPath == null) return;
            CardCustomTouchCursorPath.IsEnabled = ComboBoxTouchCursorType.SelectedIndex == 4;
        }

        private static string BrowseCustomCursorFile()
        {
            var filter = CanvasStrings.Canvas_CustomPenCursorFilter;
            if (string.IsNullOrWhiteSpace(filter))
                filter = "Cursor files|*.cur;*.ani";

            var dialog = new OpenFileDialog
            {
                Filter = filter,
                Title = CanvasStrings.Canvas_SelectCustomPenCursor
            };

            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        private void SelectCustomMouseCursor_Click(object sender, RoutedEventArgs e)
        {
            var path = BrowseCustomCursorFile();
            if (path == null) return;
            SettingsManager.Settings.Canvas.CustomMouseCursorPath = path;
            CustomMouseCursorPathText.Text = path;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnCustomMouseCursorPathChanged();
        }

        private void SelectCustomStylusCursor_Click(object sender, RoutedEventArgs e)
        {
            var path = BrowseCustomCursorFile();
            if (path == null) return;
            SettingsManager.Settings.Canvas.CustomStylusCursorPath = path;
            CustomStylusCursorPathText.Text = path;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnCustomStylusCursorPathChanged();
        }

        private void SelectCustomTouchCursor_Click(object sender, RoutedEventArgs e)
        {
            var path = BrowseCustomCursorFile();
            if (path == null) return;
            SettingsManager.Settings.Canvas.CustomTouchCursorPath = path;
            CustomTouchCursorPathText.Text = path;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnCustomTouchCursorPathChanged();
        }

    }
}
