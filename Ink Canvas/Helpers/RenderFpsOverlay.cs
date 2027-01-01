using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 右上角诊断 HUD：按画布、工具栏、菜单、设置窗口和运行后端分区显示。
    /// </summary>
    internal sealed class RenderFpsOverlay : Window
    {
        private const int RefreshIntervalMs = 500;
        private const double IdleThresholdMs = 250.0;

        private static readonly Brush ActiveGreen = Frozen(0x50, 0xD1, 0x70);
        private static readonly Brush ActiveAmber = Frozen(0xFF, 0xC8, 0x4B);
        private static readonly Brush ActiveRed = Frozen(0xFF, 0x6B, 0x6B);
        private static readonly Brush IdleBrush = Frozen(0x9A, 0x9A, 0x9A);
        private static readonly Brush ValueBrush = Frozen(0xE8, 0xE8, 0xE8);
        private static readonly Brush LabelBrush = Frozen(0x9E, 0xA8, 0xB2);
        private static readonly Brush SectionBrush = Frozen(0x7B, 0xC8, 0xD8);

        private readonly Func<HudRuntimeSnapshot> _runtimeProvider;
        private readonly HudDiagnosticsRuntime _diagnostics = new HudDiagnosticsRuntime();
        private readonly DispatcherTimer _refreshTimer;
        private readonly StackPanel _panel;
        private readonly Border _root;

        private readonly TextBlock _frameSection;
        private readonly HudRow _processRow;
        private readonly HudRow _canvasRow;
        private readonly HudRow _toolbarRow;
        private readonly HudRow _menuRow;
        private readonly HudRow _settingsRow;

        private readonly TextBlock _contextSection;
        private readonly HudRow _inputRow;
        private readonly HudRow _canvasBackendRow;
        private readonly HudRow _gpuInkRow;
        private readonly HudRow _wpfSurfaceRow;
        private readonly HudRow _recognitionRow;

        private readonly TextBlock _runtimeSection;
        private readonly HudRow _environmentRow;
        private readonly HudRow _inkRuntimeRow;
        private readonly HudRow _memoryRow;
        private readonly TextBlock _inputDetailHeader;
        private readonly TextBlock _inputDetailText;
        private readonly TextBlock _emptyText;

        private bool _disposed;
        private ZOrderWatcher _zOrderWatcher;
        private long _lastZOrderEnsureTick;
        private IntPtr _handle;

        public RenderFpsOverlay(Func<HudRuntimeSnapshot> runtimeProvider)
        {
            _runtimeProvider = runtimeProvider;

            Title = "ICC HUD";
            Width = 430;
            MinWidth = 360;
            SizeToContent = SizeToContent.Height;
            MaxHeight = Math.Max(90, SystemParameters.WorkArea.Height - 32);
            ShowInTaskbar = false;
            Topmost = true;
            Focusable = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            IsHitTestVisible = false;

            SourceInitialized += OnSourceInitialized;

            _panel = new StackPanel { Orientation = Orientation.Vertical };
            _root = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(214, 18, 20, 23)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 8, 11, 8),
                Child = _panel
            };

            var title = new TextBlock
            {
                Text = "ICC HUD",
                Foreground = Brushes.White,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            };
            _panel.Children.Add(title);

            _frameSection = CreateSectionHeader("帧率");
            _panel.Children.Add(_frameSection);
            _processRow = CreateRow("进程 WPF");
            _canvasRow = CreateRow("画布");
            _toolbarRow = CreateRow("工具栏");
            _menuRow = CreateRow("菜单");
            _settingsRow = CreateRow("设置");
            _panel.Children.Add(_processRow.Root);
            _panel.Children.Add(_canvasRow.Root);
            _panel.Children.Add(_toolbarRow.Root);
            _panel.Children.Add(_menuRow.Root);
            _panel.Children.Add(_settingsRow.Root);

            _contextSection = CreateSectionHeader("路径与引擎");
            _panel.Children.Add(_contextSection);
            _inputRow = CreateRow("输入");
            _canvasBackendRow = CreateRow("画布");
            _gpuInkRow = CreateRow("GPU 干墨");
            _wpfSurfaceRow = CreateRow("WPF");
            _recognitionRow = CreateRow("识别");
            _panel.Children.Add(_inputRow.Root);
            _panel.Children.Add(_canvasBackendRow.Root);
            _panel.Children.Add(_gpuInkRow.Root);
            _panel.Children.Add(_wpfSurfaceRow.Root);
            _panel.Children.Add(_recognitionRow.Root);

            _runtimeSection = CreateSectionHeader("运行状态");
            _panel.Children.Add(_runtimeSection);
            _environmentRow = CreateRow("环境");
            _inkRuntimeRow = CreateRow("墨迹");
            _memoryRow = CreateRow("内存");
            _panel.Children.Add(_environmentRow.Root);
            _panel.Children.Add(_inkRuntimeRow.Root);
            _panel.Children.Add(_memoryRow.Root);

            _inputDetailHeader = CreateSectionHeader("输入详情");
            _inputDetailHeader.Margin = new Thickness(0, 5, 0, 0);
            _panel.Children.Add(_inputDetailHeader);
            _inputDetailText = new TextBlock
            {
                Foreground = Frozen(0x86, 0xD7, 0xE4),
                FontSize = 10,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                LineHeight = 15,
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            _panel.Children.Add(_inputDetailText);

            _emptyText = new TextBlock
            {
                Text = "未选择显示项",
                Foreground = IdleBrush,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            };
            _panel.Children.Add(_emptyText);

            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _root
            };

            _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(RefreshIntervalMs)
            };
            _refreshTimer.Tick += RefreshTimer_Tick;

            RenderFrameRateMonitor.Start();
            _diagnostics.Start();
            RefreshDiagnostics();
            _refreshTimer.Start();
            WindowTopmostManager.ExcludeWindow(this);

            Loaded += (_, _) =>
            {
                PositionTopRight();
                EnsureTopmost();
                StartZOrderGuard();
            };
            SizeChanged += (_, _) => PositionTopRight();

            Closed += (_, _) =>
            {
                if (_disposed) return;
                _disposed = true;
                _refreshTimer.Stop();
                _refreshTimer.Tick -= RefreshTimer_Tick;
                _diagnostics.Dispose();
                _zOrderWatcher?.Dispose();
                _zOrderWatcher = null;
                if (Application.Current?.MainWindow != null)
                    Application.Current.MainWindow.Activated -= OnMainWindowActivated;
                RenderFrameRateMonitor.Stop();
            };
        }

        private void RefreshTimer_Tick(object sender, EventArgs e)
        {
            if (!_disposed)
                RefreshDiagnostics();
        }

        private void RefreshDiagnostics()
        {
            var settings = SettingsManager.Settings?.Advanced?.Hud
                ?? new HudDisplaySettings();
            UpdateSectionVisibility(settings);

            _diagnostics.ScanWindows();
            var runtime = _runtimeProvider?.Invoke();
            double reference = RenderPacingController.DisplayRefreshRate;

            var process = RenderFrameRateMonitor.TakeSnapshot();
            UpdateFrameRow(
                _processRow,
                process.Fps,
                process.WorstFrameMs,
                process.FrameCount,
                process.SinceLastFrameMs,
                available: true,
                active: !process.IsIdle,
                reference);

            bool winRtCanvas = runtime?.WinRtInkActive == true;
            if (winRtCanvas)
            {
                var winRtCanvasSnapshot = _diagnostics.TakeWinRtCanvasSnapshot(
                    runtime?.WinRtInkOverlayHandle ?? IntPtr.Zero);
                UpdateWinRtCanvasFrameRow(_canvasRow, winRtCanvasSnapshot, reference);
            }
            else
            {
                var canvas = _diagnostics.TakeSnapshot(HudFrameTarget.Canvas);
                UpdateFrameRow(
                    _canvasRow,
                    canvas.Fps,
                    canvas.WorstFrameMs,
                    canvas.FrameCount,
                    canvas.SinceLastFrameMs,
                    canvas.IsAvailable,
                    canvas.IsActive,
                    reference);
            }

            UpdateWindowFrameRow(_toolbarRow, HudFrameTarget.Toolbar, reference, "未显示");
            UpdateWindowFrameRow(_menuRow, HudFrameTarget.Menu, reference, "未打开");
            UpdateWindowFrameRow(_settingsRow, HudFrameTarget.Settings, reference, "未打开");

            if (runtime == null)
            {
                SetContextValue(_inputRow, "--");
                SetContextValue(_canvasBackendRow, "--");
                SetContextValue(_gpuInkRow, "--");
                SetContextValue(_wpfSurfaceRow, "--");
                SetContextValue(_recognitionRow, "--");
                SetContextValue(_environmentRow, "--");
                SetContextValue(_inkRuntimeRow, "--");
                SetContextValue(_memoryRow, "--");
                _inputDetailHeader.Visibility = Visibility.Collapsed;
                _inputDetailText.Text = string.Empty;
                _inputDetailText.Visibility = Visibility.Collapsed;
                return;
            }

            SetContextValue(_inputRow, runtime.InputPath);
            SetBackendValue(_canvasBackendRow, runtime.CanvasInkBackend);
            SetBackendValue(_gpuInkRow, runtime.GpuInkState);
            SetContextValue(_wpfSurfaceRow, runtime.WpfSurface);
            SetBackendValue(_recognitionRow, runtime.RecognitionEngine);
            SetContextValue(_environmentRow, runtime.Environment);
            SetContextValue(_inkRuntimeRow, runtime.InkRuntime);
            SetContextValue(_memoryRow, runtime.MemoryRuntime);

            bool showInputDetails = settings.ShowInputPath
                && !string.IsNullOrWhiteSpace(runtime.InputDetails);
            _inputDetailHeader.Visibility =
                showInputDetails ? Visibility.Visible : Visibility.Collapsed;
            _inputDetailText.Text = runtime.InputDetails ?? string.Empty;
            _inputDetailText.Visibility =
                showInputDetails ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateWindowFrameRow(
            HudRow row,
            HudFrameTarget target,
            double reference,
            string unavailableText)
        {
            var snapshot = _diagnostics.TakeSnapshot(target);
            UpdateFrameRow(
                row,
                snapshot.Fps,
                snapshot.WorstFrameMs,
                snapshot.FrameCount,
                snapshot.SinceLastFrameMs,
                snapshot.IsAvailable,
                snapshot.IsActive,
                reference,
                unavailableText);
        }

        private static void UpdateWinRtCanvasFrameRow(
            HudRow row,
            HudWinRtCanvasSnapshot snapshot,
            double reference)
        {
            var commit = snapshot.Commit;
            bool idle = commit.SinceLastFrameMs > IdleThresholdMs;
            if (idle)
            {
                row.Value.Text = "空闲";
                row.Value.Foreground = IdleBrush;
                return;
            }

            if (commit.FrameCount < 2 || commit.Fps <= 0)
            {
                row.Value.Text = "采样中";
                row.Value.Foreground = IdleBrush;
                return;
            }

            if (snapshot.HasPresentedFps)
            {
                row.Value.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "上屏 {0:F1} FPS · 提交 {1:F0}/s",
                    snapshot.PresentedFps,
                    commit.Fps);
                row.Value.Foreground = GetRateBrush(snapshot.PresentedFps, reference);
            }
            else
            {
                row.Value.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "提交 {0:F0}/s · 上屏 --",
                    commit.Fps);
                row.Value.Foreground = ValueBrush;
            }
        }

        private static void UpdateFrameRow(
            HudRow row,
            double fps,
            double worstFrameMs,
            int frameCount,
            double sinceLastFrameMs,
            bool available,
            bool active,
            double reference,
            string unavailableText = "不可用")
        {
            if (!available)
            {
                row.Value.Text = unavailableText;
                row.Value.Foreground = IdleBrush;
                return;
            }

            bool idle = !active || sinceLastFrameMs > IdleThresholdMs;
            if (idle)
            {
                row.Value.Text = "空闲";
                row.Value.Foreground = IdleBrush;
                return;
            }

            if (frameCount < 2 || fps <= 0)
            {
                row.Value.Text = "采样中";
                row.Value.Foreground = IdleBrush;
                return;
            }

            string text = string.Format(
                CultureInfo.InvariantCulture,
                "FPS {0:F1}",
                fps);
            if (worstFrameMs > 0 && !double.IsInfinity(worstFrameMs))
            {
                text += string.Format(
                    CultureInfo.InvariantCulture,
                    " · 最差 {0:F1}ms",
                    worstFrameMs);
            }
            row.Value.Text = text;
            row.Value.Foreground = GetRateBrush(fps, reference);
        }

        private static Brush GetRateBrush(double fps, double reference)
        {
            if (reference > 0)
            {
                double ratio = fps / reference;
                return ratio >= 0.92 ? ActiveGreen
                    : ratio >= 0.75 ? ActiveAmber
                    : ActiveRed;
            }

            return fps >= 55 ? ActiveGreen
                : fps >= 40 ? ActiveAmber
                : ActiveRed;
        }

        private void UpdateSectionVisibility(HudDisplaySettings settings)
        {
            SetRowVisibility(_processRow, settings.ShowProcessFrameRate);
            SetRowVisibility(_canvasRow, settings.ShowCanvasFrameRate);
            SetRowVisibility(_toolbarRow, settings.ShowToolbarFrameRate);
            SetRowVisibility(_menuRow, settings.ShowMenuFrameRate);
            SetRowVisibility(_settingsRow, settings.ShowSettingsFrameRate);
            bool anyFrame = settings.ShowProcessFrameRate
                || settings.ShowCanvasFrameRate
                || settings.ShowToolbarFrameRate
                || settings.ShowMenuFrameRate
                || settings.ShowSettingsFrameRate;
            _frameSection.Visibility = anyFrame ? Visibility.Visible : Visibility.Collapsed;

            SetRowVisibility(_inputRow, settings.ShowInputPath);
            SetRowVisibility(_canvasBackendRow, settings.ShowCanvasBackend);
            SetRowVisibility(_gpuInkRow, settings.ShowGpuInk);
            SetRowVisibility(_wpfSurfaceRow, settings.ShowWpfSurface);
            SetRowVisibility(_recognitionRow, settings.ShowRecognitionEngine);
            bool anyContext = settings.ShowInputPath
                || settings.ShowCanvasBackend
                || settings.ShowGpuInk
                || settings.ShowWpfSurface
                || settings.ShowRecognitionEngine;
            _contextSection.Visibility = anyContext ? Visibility.Visible : Visibility.Collapsed;

            SetRowVisibility(_environmentRow, settings.ShowEnvironment);
            SetRowVisibility(_inkRuntimeRow, settings.ShowInkRuntime);
            SetRowVisibility(_memoryRow, settings.ShowMemory);
            bool anyRuntime = settings.ShowEnvironment
                || settings.ShowInkRuntime
                || settings.ShowMemory;
            _runtimeSection.Visibility = anyRuntime ? Visibility.Visible : Visibility.Collapsed;

            _emptyText.Visibility = anyFrame || anyContext || anyRuntime
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private static void SetRowVisibility(HudRow row, bool visible)
        {
            row.Root.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SetContextValue(HudRow row, string value)
        {
            row.Value.Text = string.IsNullOrWhiteSpace(value) ? "--" : value;
            row.Value.Foreground = ValueBrush;
        }

        private static void SetBackendValue(HudRow row, string value)
        {
            row.Value.Text = string.IsNullOrWhiteSpace(value) ? "--" : value;
            if (value == null)
            {
                row.Value.Foreground = IdleBrush;
                return;
            }
            if (value.Contains("失败") || value.Contains("缺失")
                || value.Contains("占用") || value.Contains("故障"))
            {
                row.Value.Foreground = ActiveRed;
            }
            else if (value.Contains("回退") || value.Contains("降级")
                || value.Contains("等待") || value.Contains("未启动")
                || value.Contains("未启用") || value.Contains("未初始化")
                || value.Contains("待命") || value.Contains("准备启动"))
            {
                row.Value.Foreground = ActiveAmber;
            }
            else if (value.Contains("已连接") || value.Contains("已启动")
                || value.Contains("已启用"))
            {
                row.Value.Foreground = ActiveGreen;
            }
            else
            {
                row.Value.Foreground = ValueBrush;
            }
        }

        private static TextBlock CreateSectionHeader(string text)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = SectionBrush,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 7, 0, 2)
            };
        }

        private static HudRow CreateRow(string label)
        {
            var labelText = new TextBlock
            {
                Text = label,
                Foreground = LabelBrush,
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Top
            };
            var valueText = new TextBlock
            {
                Text = "--",
                Foreground = ValueBrush,
                FontSize = 11.5,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top
            };
            var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(valueText, 1);
            grid.Children.Add(labelText);
            grid.Children.Add(valueText);
            return new HudRow(grid, valueText);
        }

        private static Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>把 HUD 提升到 TOPMOST 顶部。</summary>
        private void EnsureTopmost()
        {
            try
            {
                if (_handle == IntPtr.Zero)
                    _handle = new WindowInteropHelper(this).Handle;
                if (_handle == IntPtr.Zero) return;

                int exStyle = PInvoke.GetWindowLong(
                    new HWND(_handle),
                    WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
                bool isTopmost = (exStyle & NativeWindowHelper.WS_EX_TOPMOST) != 0;
                IntPtr above = PInvoke.GetWindow(
                    new HWND(_handle),
                    GET_WINDOW_CMD.GW_HWNDPREV);
                if (isTopmost && above == IntPtr.Zero) return;

                NativeWindowHelper.SetTopmost(_handle);
            }
            catch
            {
                // 置顶失败不应影响 HUD 显示。
            }
        }

        private void StartZOrderGuard()
        {
            _zOrderWatcher?.Dispose();
            _zOrderWatcher = new ZOrderWatcher(Dispatcher, OnZOrderChanged);
            _zOrderWatcher.Start();

            if (Application.Current?.MainWindow != null)
                Application.Current.MainWindow.Activated += OnMainWindowActivated;
        }

        private void OnZOrderChanged()
        {
            if (_disposed) return;

            long now = Environment.TickCount64;
            if (now - _lastZOrderEnsureTick < 120) return;
            _lastZOrderEnsureTick = now;
            EnsureTopmost();
        }

        private void OnMainWindowActivated(object sender, EventArgs e)
        {
            if (_disposed) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_disposed) EnsureTopmost();
            }), DispatcherPriority.Loaded);
        }

        private void PositionTopRight()
        {
            try
            {
                var workArea = SystemParameters.WorkArea;
                Left = workArea.Right - ActualWidth - 16;
                Top = workArea.Top + 16;
            }
            catch
            {
                Left = 100;
                Top = 100;
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                var exStyle = PInvoke.GetWindowLong(
                    new HWND(hwnd),
                    WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
                exStyle |= (int)(WINDOW_EX_STYLE.WS_EX_NOACTIVATE
                    | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW
                    | WINDOW_EX_STYLE.WS_EX_LAYERED
                    | WINDOW_EX_STYLE.WS_EX_TRANSPARENT);
                PInvoke.SetWindowLong(
                    new HWND(hwnd),
                    WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE,
                    exStyle);

                if (HwndSource.FromHwnd(hwnd) is HwndSource source)
                    source.AddHook(WndProcNoActivate);
            }
            catch
            {
                // 样式设置失败不影响 HUD 显示。
            }
        }

        private IntPtr WndProcNoActivate(
            IntPtr hwnd,
            int msg,
            IntPtr wParam,
            IntPtr lParam,
            ref bool handled)
        {
            const int WM_MOUSEACTIVATE = 0x0021;
            const int MA_NOACTIVATE = 3;
            const int WM_NCHITTEST = 0x0084;
            const int HTTRANSPARENT = -1;

            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            if (msg == WM_NCHITTEST)
            {
                handled = true;
                return new IntPtr(HTTRANSPARENT);
            }
            return IntPtr.Zero;
        }

        private sealed class HudRow
        {
            internal HudRow(Grid root, TextBlock value)
            {
                Root = root;
                Value = value;
            }

            internal Grid Root { get; }
            internal TextBlock Value { get; }
        }
    }
}
