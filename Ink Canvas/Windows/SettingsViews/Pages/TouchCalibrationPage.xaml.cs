using Ink_Canvas.Ink;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Linq;
using System.Windows.Threading;
using Ink_Canvas.SettingsHost;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class TouchCalibrationPage : SettingsPageBase
    {
        private static readonly DependencyProperty PreviewInkBrushProperty = DependencyProperty.Register(
            "PreviewInkBrush", typeof(Brush), typeof(TouchCalibrationPage),
            new PropertyMetadata(null, OnPreviewInkBrushChanged));

        private static void OnPreviewInkBrushChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var window = (TouchCalibrationPage)sender;
            if (window.Surface == null || e.NewValue is not SolidColorBrush brush) return;
            window.Surface.DefaultDrawingAttributes.Color = brush.Color;
            foreach (var stroke in window.Surface.Strokes)
                stroke.DrawingAttributes.Color = brush.Color;
        }

        private readonly TouchCalibrationSampler _palm = new(TouchCalibrationMeasure.Area);
        private readonly TouchCalibrationSampler _finger = new(TouchCalibrationMeasure.Area);
        private readonly TouchCalibrationSampler _nib = new(TouchCalibrationMeasure.Area);
        // RawInput 栈上报的尺寸与 WPF 触摸不同，校准页在 WPF 采样时同步记录一份。
        private readonly TouchCalibrationSampler _palmRaw = new(TouchCalibrationMeasure.Area);
        private readonly TouchCalibrationSampler _fingerRaw = new(TouchCalibrationMeasure.Area);
        private double _rawWidth;
        private double _rawHeight;
        private double _rawPressure = 0.5;
        private int _rawContactCount;
        private long _rawTick;
        private bool _rawHasGeometry;
        private bool _rawMeasurementAdded;

        /// <summary>由设置页"调整参数"按钮置位：校准页打开后直接进入预览步骤。</summary>
        internal static bool StartInAdjustMode;
        private readonly HashSet<long> _contacts = new();
        private readonly PalmEraserContactTracker _previewTracker = new();
        private TouchCalibrationEnvironment _environment;
        private TouchCalibrationRecord _draft;
        private int _step;
        private long? _pressId;
        private bool _invalidPress;
        private bool _endingTouch;
        private StylusPointCollection _previewPoints;
        private Point? _lastErase;
        private Stroke _previewStroke;
        private TouchCalibrationSampler Sampler => _step == 1 ? _palm : _step == 2 ? _finger : _nib;

        private Window _host;
        private bool _initialized;
        private bool _pointOnly;
        private bool _screenRoute;
        private readonly PalmContactGroupTracker _groupTracker = new();
        private readonly Dictionary<long, Stroke> _groupStrokes = new();
        private readonly DispatcherTimer _groupTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
        private long? _groupAnchor;
        private bool _groupErasing;
        private bool UsesPointGrouping => _step == 4 && (_pointOnly || SimulateErase.IsChecked == true);
        private double _simulationWidth;
        private double _simulationHeight;
        private bool _drawingTenCm;
        private Point _tenCmStart;
        private Point _tenCmEnd;
        private double? _tenCmMmPerDipX;
        private double? _tenCmMmPerDipY;

        public TouchCalibrationPage()
        {
            InitializeComponent();
            _initialized = true;
            SetResourceReference(PreviewInkBrushProperty, "PrimaryTextBrush");
            Loaded += PageLoaded;
            Unloaded += PageUnloaded;
            ReturnButton.Content = Text("CalibrationReturnSettings");
            SimulateButton.Content = Text("CalibrationSimulate");
            SimulationHint.Text = Text("CalibrationSimulateHint");
            SimulateErase.Content = Text("CalibrationSimulateErase");
            _groupTimer.Tick += (_, _) => EvaluatePointGroup();
        }

        private void PageLoaded(object sender, RoutedEventArgs e)
        {
            if (_host != null) return;
            _host = Window.GetWindow(this);
            if (_host == null) return;
            _host.LocationChanged += HostEnvironmentChanged;
            _host.DpiChanged += HostDpiChanged;
            _host.Deactivated += HostDeactivated;
            RawTouchCalibrationBridge.FrameReceived += OnRawCalibrationFrame;
            _step = -1;
            _pointOnly = false;
            _screenRoute = false;
            _environment = null;
            _draft = null;
            _palm.Reset(); _finger.Reset(); _nib.Reset();
            _palmRaw.Reset(); _fingerRaw.Reset();
            _rawHasGeometry = false;
            _rawMeasurementAdded = false;
            OutlineWidth.Clear(); OutlineHeight.Clear();
            TenCmCalibrationPanel.Visibility = Visibility.Collapsed;
            TenCmLine.Visibility = Visibility.Collapsed;
            _tenCmMmPerDipX = _tenCmMmPerDipY = null;
            SimulateErase.IsChecked = false;
            SizeAdjustment.Value = 1;
            if (StartInAdjustMode)
            {
                StartInAdjustMode = false;
                TryEnterAdjustMode();
                return;
            }
            ShowStep();
        }

        private void PageUnloaded(object sender, RoutedEventArgs e)
        {
            RawTouchCalibrationBridge.FrameReceived -= OnRawCalibrationFrame;
            StartInAdjustMode = false;
            CancelPress();
            if (_host == null) return;
            _host.LocationChanged -= HostEnvironmentChanged;
            _host.DpiChanged -= HostDpiChanged;
            _host.Deactivated -= HostDeactivated;
            _host = null;
        }

        private void HostEnvironmentChanged(object sender, EventArgs e) => CheckEnvironment();
        private void HostDpiChanged(object sender, DpiChangedEventArgs e) => CheckEnvironment();
        private void HostDeactivated(object sender, EventArgs e) => CancelPress();

        // ---- RawInput 同步采样 -------------------------------------------------

        /// <summary>仅当 raw 帧在最近 300ms 内且只有一个接触时，才认为它与当前 WPF 按压对应。</summary>
        private bool RawSampleFresh => _rawHasGeometry && _rawContactCount <= 1
            && Environment.TickCount64 - _rawTick <= 300;

        private void OnRawCalibrationFrame(IReadOnlyList<RawTouchCalibrationContact> contacts)
        {
            int count = 0;
            double width = 0, height = 0, pressure = 0.5;
            bool has = false;
            if (contacts != null)
            {
                for (int i = 0; i < contacts.Count; i++)
                {
                    var contact = contacts[i];
                    if (!contact.Down) continue;
                    count++;
                    double area = contact.Width * contact.Height;
                    if (!has || area > width * height)
                    {
                        width = contact.Width;
                        height = contact.Height;
                        pressure = contact.Pressure > 0 ? contact.Pressure : 0.5;
                        has = true;
                    }
                }
            }
            _rawContactCount = count;
            _rawHasGeometry = has && width >= 0.5 && height >= 0.5 && width <= 4096 && height <= 4096;
            if (_rawHasGeometry)
            {
                _rawWidth = width;
                _rawHeight = height;
                _rawPressure = pressure;
            }
            _rawTick = Environment.TickCount64;
        }

        private void BeginRawSampler()
        {
            if (_step != 1 && _step != 2) return;
            // Raw frames already contain the RawInput stack's converted DIP size,
            // including any RawSizeOverride applied before publishing.
            var sampler = _step == 1 ? _palmRaw : _fingerRaw;
            sampler.BeginPress(RawSampleFresh, Math.Max(1, _rawContactCount), "Raw");
        }

        private void FeedRawSamplerMove()
        {
            if (_step != 1 && _step != 2 || !RawSampleFresh) return;
            var sampler = _step == 1 ? _palmRaw : _fingerRaw;
            if (!sampler.IsPressActive) sampler.BeginPress(true, 1, "Raw");
            sampler.AddSample(_rawWidth, _rawHeight, _rawPressure, 1, "Raw");
        }

        private void EndRawSampler(bool canceled)
        {
            if (_step != 1 && _step != 2) return;
            var sampler = _step == 1 ? _palmRaw : _fingerRaw;
            if (canceled)
            {
                sampler.CancelPress();
                return;
            }
            if (sampler.IsPressActive)
            {
                // 收尾用最近一次有效尺寸：抬起帧可能先于 WPF 的 Up 事件到达。
                if (RawSampleFresh) sampler.AddSample(_rawWidth, _rawHeight, _rawPressure, 1, "Raw");
                sampler.EndPress();
                return;
            }
            // raw 帧与 WPF 事件存在顺序差：按下时没赶上就在抬起时补一次按压。
            if (!RawSampleFresh) return;
            if (!sampler.BeginPress(true, 1, "Raw")) return;
            sampler.AddSample(_rawWidth, _rawHeight, _rawPressure, 1, "Raw");
            sampler.EndPress();
        }

        private int RawRecordedPresses => _step == 1 ? _palmRaw.CompletedPresses
            : _step == 2 ? _fingerRaw.CompletedPresses : 0;

        /// <summary>从设置页"调整参数"进入：载入现有校准，直接展示预览与调整项。</summary>
        private void TryEnterAdjustMode()
        {
            var record = SettingsManager.Settings.Advanced.TouchCalibration;
            if (record?.IsValid() != true)
            {
                ShowStep();
                return;
            }

            var source = record.Environment?.Source ?? "WPF";
            _environment = TouchCalibrationDisplay.Capture(_host, source);
            if (record.Environment?.Matches(_environment) != true)
            {
                _environment = null;
                ShowStep();
                Status.Text = Text("CalibrationEnvironmentChanged");
                return;
            }

            _pointOnly = false;
            _screenRoute = false;
            _draft = record;
            OutlineWidth.Text = record.OutlineWidth.ToString("F1", CultureInfo.CurrentCulture);
            OutlineHeight.Text = record.OutlineHeight.ToString("F1", CultureInfo.CurrentCulture);
            SizeAdjustment.Value = Math.Clamp(record.SizeAdjustment, 0.5, 2);
            SimulateErase.IsChecked = record.UsePointGrouping;
            _step = 4;
            ShowStep();
            Status.Text = Text("CalibrationAdjustHint");
        }

        private void ReturnToSettings(object sender, RoutedEventArgs e)
        {
            StartInAdjustMode = false;
            CancelPress();
            if (Window.GetWindow(this) is not ISettingsPageHost host) return;
            if (!host.TryGoBack())
                host.NavigateToPage("PalmEraserPage");
        }

        private void OpenRawSizeOverride(object sender, RoutedEventArgs e)
        {
            RawSizeOverrideWindow.ShowOrActivate();
        }

        private void ContentSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_initialized) return;
            bool narrow = e.NewSize.Width < 700;
            OptionsColumn.Width = narrow ? new GridLength(0) : new GridLength(300);
            OptionsRow.Height = narrow ? new GridLength(Math.Min(220, e.NewSize.Height * 0.45)) : new GridLength(0);
            Grid.SetColumn(OptionsPanel, narrow ? 0 : 1);
            Grid.SetRow(OptionsPanel, narrow ? 1 : 0);
            OptionsPanel.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness(20, 0, 0, 0);
        }

        private string Text(string key) => AdvancedStrings.GetString(key);
        private void ShowStep()
        {
            CancelPress();
            Surface.Strokes.Clear();

            bool choosingRoute = _step < 0;
            RoutePanel.Visibility = _step == -1 ? Visibility.Visible : Visibility.Collapsed;
            ScreenCalibrationPanel.Visibility = _step == -2 ? Visibility.Visible : Visibility.Collapsed;
            ContentGrid.Visibility = choosingRoute ? Visibility.Collapsed : Visibility.Visible;
            ActionPanel.Visibility = choosingRoute ? Visibility.Collapsed : Visibility.Visible;

            if (choosingRoute)
            {
                StepTitle.Text = _step == -1
                    ? Text("CalibrationChooseRoute")
                    : Text("CalibrationScreenTitle");
                Hint.Text = _step == -1
                    ? Text("CalibrationChooseRouteHint")
                    : Text("CalibrationScreenHint");
                Status.Text = string.Empty;
                return;
            }

            Surface.EditingMode = _step == 0 || _step == 4 ? InkCanvasEditingMode.Ink : InkCanvasEditingMode.None;
            StepTitle.Text = string.Format(Text("CalibrationStep"), _step + 1, 5)
                + "  " + Text(new[] { "CalibrationOutline", "CalibrationPalm", "CalibrationFinger", "CalibrationNib", "CalibrationPreview" }[_step]);
            Hint.Text = Text(new[] { "CalibrationOutlineHint", "CalibrationPressHint", "CalibrationPressHint", "CalibrationNibHint", "CalibrationPreviewHint" }[_step]);
            OutlinePanel.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
            PreviewPanel.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
            SkipButton.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
            BackButton.IsEnabled = true;
            if (_pointOnly)
            {
                StepTitle.Text = Text("CalibrationSimulate");
                Hint.Text = Text("CalibrationSimulateHint");
            }
            NextButton.Content = Text(_step == 0 ? "CalibrationAreaRoute" : "CalibrationNext");
            NextButton.Visibility = _step == 4 ? Visibility.Collapsed : Visibility.Visible;
            SaveButton.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
            SimulateErase.IsEnabled = !_pointOnly;
            Status.Text = Text("CalibrationReady");
            UpdatePreviewPolicy();
            UpdateSimulationMode();
        }

        private bool CheckEnvironment()
        {
            if (!IsLoaded || _host == null) return true;
            if (_environment == null) return true;
            if (_environment.Matches(TouchCalibrationDisplay.Capture(_host, _environment.Source))) return true;
            _environment = null;
            _draft = null;
            _palm.Reset(); _finger.Reset(); _nib.Reset();
            _palmRaw.Reset(); _fingerRaw.Reset();
            _rawMeasurementAdded = false;
            _step = -1;
            _pointOnly = false;
            _screenRoute = false;
            SimulateErase.IsChecked = false;
            OutlineWidth.Clear();
            OutlineHeight.Clear();
            TenCmCalibrationPanel.Visibility = Visibility.Collapsed;
            TenCmLine.Visibility = Visibility.Collapsed;
            _tenCmMmPerDipX = _tenCmMmPerDipY = null;
            ShowStep();
            Status.Text = Text("CalibrationEnvironmentChanged");
            return false;
        }

        private void OutlineCollected(object sender, InkCanvasStrokeCollectedEventArgs e)
        {
            if (_step != 0) return;
            var bounds = Surface.Strokes.GetBounds();
            OutlineWidth.Text = bounds.Width.ToString("F1", CultureInfo.CurrentCulture);
            OutlineHeight.Text = bounds.Height.ToString("F1", CultureInfo.CurrentCulture);
        }

        private bool Inside(Point position) => position.X >= 0 && position.Y >= 0
            && position.X <= Surface.ActualWidth && position.Y <= Surface.ActualHeight;

        private void ApplyRawSizeOverride(ref double width, ref double height)
        {
            RawSizeOverride.TryApplyCalibrationSize(
                ref width, ref height, RawSampleFresh, _rawWidth, _rawHeight);
        }

        private bool AcceptSource(string source)
        {
            if (!CheckEnvironment()) return false;
            if (_environment == null) _environment = TouchCalibrationDisplay.Capture(_host, source);
            return _environment.Source == source;
        }

        private void Begin(long id, string source, Point position, double width, double height)
        {
            ApplyRawSizeOverride(ref width, ref height);
            if (_step == 0 || !Inside(position) || !AcceptSource(source)) return;
            if (!_contacts.Add(id)) return;
            if (UsesPointGrouping) { BeginPointGroup(id, position); return; }
            if (_contacts.Count > 1)
            {
                _invalidPress = true;
                Sampler.CancelPress();
                Status.Text = Text("CalibrationMultipleContacts");
                return;
            }
            _pressId = id;
            _invalidPress = false;
            _previewTracker.Reset();
            _lastErase = null;
            _previewPoints = new StylusPointCollection();
            _previewStroke = null;
            bool waitingForConvertedRaw = RawSizeOverride.Enabled
                && RawSizeOverride.Mode == RawSizeOverrideMode.Raw
                && !RawSampleFresh;
            if (!waitingForConvertedRaw && _step != 4) Sampler.BeginPress(true, 1, source);
            if (!waitingForConvertedRaw && (_step == 1 || _step == 2)) BeginRawSampler();
            if (waitingForConvertedRaw) return;
            Move(id, source, position, width, height);
        }

        private void Move(long id, string source, Point position, double width, double height)
        {
            ApplyRawSizeOverride(ref width, ref height);
            if (UsesPointGrouping)
            {
                if (_contacts.Contains(id) && _environment?.Source == source && CheckEnvironment())
                    MovePointGroup(id, position);
                return;
            }
            if (_pressId != id || _invalidPress || _environment?.Source != source || !CheckEnvironment()) return;
            if (!Inside(position))
            {
                _invalidPress = true;
                Sampler.CancelPress();
                return;
            }
            if (_step != 4 && !Sampler.IsPressActive)
            {
                if (RawSizeOverride.Enabled && RawSizeOverride.Mode == RawSizeOverrideMode.Raw
                    && !RawSampleFresh)
                {
                    return;
                }
                Sampler.BeginPress(true, 1, source);
                if (_step == 1 || _step == 2) BeginRawSampler();
            }
            bool valid = double.IsFinite(width) && width >= 0.5 && double.IsFinite(height) && height >= 0.5;
            if (valid)
            {
                ContactBox.Visibility = Visibility.Visible;
                ContactBox.Width = Math.Min(width, 4096); ContactBox.Height = Math.Min(height, 4096);
                System.Windows.Controls.Canvas.SetLeft(ContactBox, position.X - width / 2);
                System.Windows.Controls.Canvas.SetTop(ContactBox, position.Y - height / 2);
            }
            if (_step == 4)
            {
                Preview(position, width, height);
                return;
            }
            Sampler.AddSample(width, height, 0, _contacts.Count, source);
            FeedRawSamplerMove();
            Status.Text = valid ? string.Format(Text("CalibrationLive"), width, height, width * height,
                Sampler.CompletedPresses, source) : Text("CalibrationNoArea");
            if (_step == 1 || _step == 2)
                Status.Text += "  " + string.Format(Text("CalibrationRawLive"), RawRecordedPresses);
        }

        private void End(long id, bool canceled)
        {
            if (UsesPointGrouping) { EndPointGroup(id, canceled); return; }
            if (!_contacts.Remove(id)) return;
            if (_pressId == id)
            {
                if (_step != 4)
                {
                    if (canceled || _invalidPress) Sampler.CancelPress();
                    else if (!Sampler.EndPress()) Status.Text = Text("CalibrationNoArea");
                    else Status.Text = string.Format(Text("CalibrationRecorded"), Sampler.CompletedPresses, Sampler.MedianPeak());
                    EndRawSampler(canceled || _invalidPress);
                }
                _pressId = null;
                ContactBox.Visibility = Visibility.Collapsed;
                _previewStroke = null;
            }
        }

        private void CancelPress()
        {
            _groupTimer.Stop();
            foreach (var stroke in _groupStrokes.Values) Surface.Strokes.Remove(stroke);
            _groupStrokes.Clear();
            _groupTracker.Reset();
            _groupAnchor = null;
            _groupErasing = false;
            _palm.CancelPress(); _finger.CancelPress(); _nib.CancelPress();
            _palmRaw.CancelPress(); _fingerRaw.CancelPress();
            _contacts.Clear(); _pressId = null;
            _invalidPress = false;
            _previewTracker.Reset();
            _lastErase = null;
            if (_previewStroke != null) Surface.Strokes.Remove(_previewStroke);
            _previewStroke = null;
            _endingTouch = true;
            try { Surface.ReleaseAllTouchCaptures(); }
            finally { _endingTouch = false; }
            if (ContactBox != null) ContactBox.Visibility = Visibility.Collapsed;
            UpdateSimulationMode();
        }

        private void TouchDownSample(object sender, TouchEventArgs e)
        {
            e.Handled = true;
            if (_step == 0) return;
            var point = e.GetTouchPoint(Surface);
            Begin(e.TouchDevice.Id, "WPF", point.Position, point.Bounds.Width, point.Bounds.Height);
            Surface.CaptureTouch(e.TouchDevice);
        }
        private void TouchMoveSample(object sender, TouchEventArgs e)
        {
            e.Handled = true;
            var point = e.GetTouchPoint(Surface);
            Move(e.TouchDevice.Id, "WPF", point.Position, point.Bounds.Width, point.Bounds.Height);
        }
        private void TouchUpSample(object sender, TouchEventArgs e)
        {
            e.Handled = true;
            End(e.TouchDevice.Id, false);
            _endingTouch = true;
            Surface.ReleaseTouchCapture(e.TouchDevice);
            _endingTouch = false;
        }
        private void TouchCaptureLost(object sender, TouchEventArgs e)
        {
            if (!_endingTouch) End(e.TouchDevice.Id, true);
        }

        private void Preview(Point position, double width, double height)
        {
            if (!TouchCalibrationPolicy.TryResolve(_draft, _environment,
                1, out var threshold, out var factor)) return;
            bool ellipse = SettingsManager.Settings.Canvas.EraserShapeType == 0;
            if (_previewTracker.Update(width, height, threshold, factor, ellipse, out var w, out var h))
            {
                if (_previewStroke != null) Surface.Strokes.Remove(_previewStroke);
                _previewStroke = null;
                StylusShape shape = ellipse ? new EllipseStylusShape(w, h) : new RectangleStylusShape(w, h);
                Surface.Strokes.Erase(new[] { _lastErase ?? position, position }, shape);
                _lastErase = position;
                ContactBox.Width = w; ContactBox.Height = h;
                System.Windows.Controls.Canvas.SetLeft(ContactBox, position.X - w / 2); System.Windows.Controls.Canvas.SetTop(ContactBox, position.Y - h / 2);
            }
            else
            {
                _previewPoints.Add(new StylusPoint(position.X, position.Y));
                if (_previewStroke == null)
                {
                    _previewStroke = new Stroke(_previewPoints, Surface.DefaultDrawingAttributes.Clone());
                    Surface.Strokes.Add(_previewStroke);
                }
            }
        }

        private void ChooseTraceRoute(object sender, RoutedEventArgs e)
        {
            _screenRoute = false;
            _pointOnly = false;
            _step = 0;
            ShowStep();
        }

        private void ChooseScreenRoute(object sender, RoutedEventArgs e)
        {
            _screenRoute = true;
            _step = -2;
            ShowStep();
        }

        private void ApplyScreenCalibration(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            if (!double.TryParse(ScreenDiagonalInput.Text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out double diagonal) || diagonal <= 0)
            {
                Status.Text = Text("CalibrationScreenInvalid");
                return;
            }

            var screen = System.Windows.Forms.Screen.FromHandle(
                new System.Windows.Interop.WindowInteropHelper(_host).Handle);
            double diagonalPx = Math.Sqrt((double)screen.Bounds.Width * screen.Bounds.Width
                + (double)screen.Bounds.Height * screen.Bounds.Height);
            double dpi = VisualTreeHelper.GetDpi(_host).DpiScaleX;
            if (!(diagonalPx > 0) || !(dpi > 0))
            {
                Status.Text = Text("CalibrationScreenInvalid");
                return;
            }

            double mmPerDip = diagonal * 25.4 / diagonalPx * dpi;
            if (!(mmPerDip > 0))
            {
                Status.Text = Text("CalibrationScreenInvalid");
                return;
            }

            ApplyScreenSize(mmPerDip, mmPerDip, "对角线");
        }

        private void ApplyEdidScreenCalibration(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;

            var screen = System.Windows.Forms.Screen.FromHandle(
                new System.Windows.Interop.WindowInteropHelper(_host).Handle);
            var edid = EdidReader.PickBest(
                EdidReader.ReadAll(), screen.Bounds.Width, screen.Bounds.Height);
            if (edid == null)
            {
                Status.Text = "未读取到当前显示器的 EDID，请改用画 10cm 或手填对角线。";
                return;
            }

            var dpi = VisualTreeHelper.GetDpi(_host);
            double mmPerDipX = edid.WidthMm / (double)screen.Bounds.Width * dpi.DpiScaleX;
            double mmPerDipY = edid.HeightMm / (double)screen.Bounds.Height * dpi.DpiScaleY;
            ApplyScreenSize(mmPerDipX, mmPerDipY,
                $"EDID {edid.WidthMm}×{edid.HeightMm} mm");
        }

        private void ToggleTenCmCalibration(object sender, RoutedEventArgs e)
        {
            bool show = TenCmCalibrationPanel.Visibility != Visibility.Visible;
            TenCmCalibrationPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void TenCmCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _drawingTenCm = true;
            _tenCmStart = _tenCmEnd = e.GetPosition(TenCmCanvas);
            TenCmCanvas.CaptureMouse();
            TenCmLine.X1 = _tenCmStart.X;
            TenCmLine.Y1 = _tenCmStart.Y;
            TenCmLine.X2 = _tenCmStart.X;
            TenCmLine.Y2 = _tenCmStart.Y;
            TenCmLine.Visibility = Visibility.Visible;
            TenCmInfo.Text = "正在画线……";
            e.Handled = true;
        }

        private void TenCmCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_drawingTenCm || e.LeftButton != MouseButtonState.Pressed) return;
            _tenCmEnd = e.GetPosition(TenCmCanvas);
            TenCmLine.X2 = _tenCmEnd.X;
            TenCmLine.Y2 = _tenCmEnd.Y;
            e.Handled = true;
        }

        private void TenCmCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_drawingTenCm) return;
            _drawingTenCm = false;
            _tenCmEnd = e.GetPosition(TenCmCanvas);
            TenCmLine.X2 = _tenCmEnd.X;
            TenCmLine.Y2 = _tenCmEnd.Y;
            TenCmCanvas.ReleaseMouseCapture();
            UpdateTenCmMeasurement();
            e.Handled = true;
        }

        private void UpdateTenCmMeasurement()
        {
            if (_host == null) return;
            var dpi = VisualTreeHelper.GetDpi(_host);
            double dxPx = (_tenCmEnd.X - _tenCmStart.X) * dpi.DpiScaleX;
            double dyPx = (_tenCmEnd.Y - _tenCmStart.Y) * dpi.DpiScaleY;
            double lengthPx = Math.Sqrt(dxPx * dxPx + dyPx * dyPx);
            if (!(lengthPx >= 20))
            {
                _tenCmMmPerDipX = _tenCmMmPerDipY = null;
                TenCmInfo.Text = "线太短，请重新拖一条接近 10cm 的线。";
                return;
            }

            double mmPerPx = 100.0 / lengthPx;
            _tenCmMmPerDipX = mmPerPx * dpi.DpiScaleX;
            _tenCmMmPerDipY = mmPerPx * dpi.DpiScaleY;
            TenCmInfo.Text =
                $"已量得：10 cm = {lengthPx:0.#} 物理像素，"
                + $"每 DIP = {_tenCmMmPerDipX:0.####} × {_tenCmMmPerDipY:0.####} mm。";
        }

        private void ApplyDrawnTenCmCalibration(object sender, RoutedEventArgs e)
        {
            if (_tenCmMmPerDipX is not double mmPerDipX
                || _tenCmMmPerDipY is not double mmPerDipY
                || !(mmPerDipX > 0) || !(mmPerDipY > 0))
            {
                Status.Text = "请先在灰框中拖一条 10cm 线。";
                return;
            }
            ApplyScreenSize(mmPerDipX, mmPerDipY, "10cm 标尺");
        }

        private void ApplyScreenSize(double mmPerDipX, double mmPerDipY, string source)
        {
            if (!double.TryParse(PalmWidthCmInput.Text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out double palmCmWidth)
                || !double.TryParse(PalmHeightCmInput.Text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out double palmCmHeight)
                || !(palmCmWidth > 0) || !(palmCmHeight > 0)
                || !(mmPerDipX > 0) || !(mmPerDipY > 0))
            {
                Status.Text = Text("CalibrationScreenInvalid");
                return;
            }

            double width = palmCmWidth * 10 / mmPerDipX;
            double height = palmCmHeight * 10 / mmPerDipY;
            if (!TouchCalibrationRecord.Positive(width) || width > 4096
                || !TouchCalibrationRecord.Positive(height) || height > 4096)
            {
                Status.Text = Text("CalibrationScreenInvalid");
                return;
            }

            OutlineWidth.Text = width.ToString("F1", CultureInfo.CurrentCulture);
            OutlineHeight.Text = height.ToString("F1", CultureInfo.CurrentCulture);
            ScreenCalibrationInfo.Text =
                string.Format(Text("CalibrationScreenReady"), width, height)
                + $"（{source}）";
            _step = 1;
            ShowStep();
        }

        private void StartSimulation(object sender, RoutedEventArgs e)
        {            if (!TryOutline(out _simulationWidth, out _simulationHeight))
            { Status.Text = Text("CalibrationInvalidOutline"); return; }
            _pointOnly = true;
            _environment = TouchCalibrationDisplay.Capture(_host, "WPF");
            _draft = new TouchCalibrationRecord
            {
                UsePointGrouping = true,
                OutlineWidth = _simulationWidth,
                OutlineHeight = _simulationHeight,
                Environment = _environment
            };
            _step = 4;
            ShowStep();
            SimulateErase.IsChecked = true;
        }

        private void SimulationModeChanged(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;
            CancelPress();
            UpdateSimulationMode();
        }

        private void UpdateSimulationMode()
        {
            if (_step == 4)
                Surface.EditingMode = UsesPointGrouping && _contacts.Count > 0
                    ? InkCanvasEditingMode.None : InkCanvasEditingMode.Ink;
        }

        private void BeginPointGroup(long id, Point position)
        {
            // 触摸由分组预览手动采集，不能同时启用 InkCanvas 的内建采墨。
            UpdateSimulationMode();
            var canvas = SettingsManager.Settings.Canvas;
            _groupTracker.MinimumContacts =
                Math.Clamp(canvas.PalmMultiTouchMinimumContacts, 2, 5);
            _groupTracker.WindowMilliseconds =
                Math.Clamp(canvas.PalmMultiTouchWindowMs, 0, 1000);
            _groupTracker.Tolerance =
                Math.Clamp(canvas.PalmMultiTouchTolerance, 1, 2);
            _groupTracker.Width = _pointOnly ? _simulationWidth : _draft?.OutlineWidth ?? 0;
            _groupTracker.Height = _pointOnly ? _simulationHeight : _draft?.OutlineHeight ?? 0;
            _groupTracker.Down(id, position.X, position.Y, Environment.TickCount64);
            if (!_groupErasing)
            {
                var points = new StylusPointCollection { new StylusPoint(position.X, position.Y) };
                var stroke = new Stroke(points, Surface.DefaultDrawingAttributes.Clone());
                _groupStrokes[id] = stroke;
                Surface.Strokes.Add(stroke);
            }
            _groupTimer.Start();
            EvaluatePointGroup();
        }

        private void MovePointGroup(long id, Point position)
        {
            if (!Inside(position)) { EndPointGroup(id, true); return; }
            _groupTracker.Move(id, position.X, position.Y);
            if (!_groupTracker.IsPalm(id) && _groupStrokes.TryGetValue(id, out var stroke))
                stroke.StylusPoints.Add(new StylusPoint(position.X, position.Y));
            EvaluatePointGroup();
        }

        private void EvaluatePointGroup()
        {
            if (!UsesPointGrouping || !CheckEnvironment()) return;
            _groupTracker.Evaluate(Environment.TickCount64);
            var ids = _groupTracker.PalmIds.ToArray();
            long? anchor = ids.Length == 0 ? null : ids.Min();
            if (anchor != _groupAnchor) _lastErase = null;
            _groupAnchor = anchor;
            if (_groupTracker.TryGetCenter(out var x, out var y))
            {
                // 与主画布一致：识别为手掌后，整轮触摸都不能留下笔迹。
                _groupErasing = true;
                foreach (var stroke in _groupStrokes.Values) Surface.Strokes.Remove(stroke);
                _groupStrokes.Clear();
                SimulateAt(new Point(x, y));
            }
            else { _lastErase = null; ContactBox.Visibility = Visibility.Collapsed; }
            Status.Text = string.Format(Text("CalibrationGroupStatus"), _groupTracker.Count,
                _groupTracker.MinimumContacts, anchor.HasValue ? Text("CalibrationGroupPalm") : Text("CalibrationGroupWriting"));
        }

        private void EndPointGroup(long id, bool canceled)
        {
            if (_groupStrokes.Remove(id, out var stroke) && canceled) Surface.Strokes.Remove(stroke);
            _groupTracker.Up(id);
            _contacts.Remove(id);
            UpdateSimulationMode();
            _lastErase = null; // Lifting a contact changes the centroid; do not erase the jump.
            if (_groupTracker.Count == 0)
            {
                _groupTimer.Stop();
                _groupErasing = false;
            }
            EvaluatePointGroup();
        }

        private void SimulateAt(Point point)
        {
            if (!Inside(point)) { _lastErase = null; ContactBox.Visibility = Visibility.Collapsed; return; }
            double width = _pointOnly ? _simulationWidth : _draft?.OutlineWidth ?? 0;
            double height = _pointOnly ? _simulationHeight : _draft?.OutlineHeight ?? 0;
            bool ellipse = SettingsManager.Settings.Canvas.EraserShapeType == 0;
            if (!PalmEraserContactTracker.TryGetEraserSize(width, height, 0.01,
                Math.Sqrt(SizeAdjustment.Value), ellipse, out var w, out var h)) return;
            StylusShape shape = ellipse ? new EllipseStylusShape(w, h) : new RectangleStylusShape(w, h);
            Surface.Strokes.Erase(new[] { _lastErase ?? point, point }, shape);
            _lastErase = point;
            ContactBox.Width = w; ContactBox.Height = h;
            System.Windows.Controls.Canvas.SetLeft(ContactBox, point.X - w / 2);
            System.Windows.Controls.Canvas.SetTop(ContactBox, point.Y - h / 2);
            ContactBox.Visibility = Visibility.Visible;
        }

        private void UpdatePreviewPolicy()
        {
            if (PreviewPolicy == null) return;
            if (_pointOnly) { PreviewPolicy.Text = Text("CalibrationSimulationOnly"); return; }
            if (_draft == null) return;
            TouchCalibrationPolicy.TryResolve(_draft, _environment, 1,
                out var threshold, out var factor);
            PreviewPolicy.Text = string.Format(Text("CalibrationPolicy"), threshold * threshold, factor * factor);
            if (_rawMeasurementAdded)
                PreviewPolicy.Text += "  " + Text("CalibrationRawRecorded");
        }
        private void SizeAdjustmentChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_initialized) return;
            CancelPress();
            if (_draft != null) _draft.SizeAdjustment = e.NewValue;
            UpdatePreviewPolicy();
        }
        private void Retry(object sender, RoutedEventArgs e)
        {
            CancelPress();
            if (_step >= 1 && _step <= 3)
            {
                Sampler.Reset();
                if (_step == 1) _palmRaw.Reset();
                else if (_step == 2) _fingerRaw.Reset();
            }
            if (_step == 0) { OutlineWidth.Clear(); OutlineHeight.Clear(); }
            ShowStep();
        }
        private void Back(object sender, RoutedEventArgs e)
        {
            if (_contacts.Count != 0) { Status.Text = Text("CalibrationLift"); return; }
            if (_step == 0 || (_step == 1 && _screenRoute))
            {
                _pointOnly = false;
                _screenRoute = false;
                SimulateErase.IsChecked = false;
                _step = -1;
                ShowStep();
                return;
            }
            if (_pointOnly)
            {
                _pointOnly = false;
                _step = 0;
                SimulateErase.IsChecked = false;
                ShowStep();
                return;
            }
            if (_step > 0) { _step--; ShowStep(); }
        }
        private void Skip(object sender, RoutedEventArgs e)
        {
            if (_contacts.Count != 0) { Status.Text = Text("CalibrationLift"); return; }
            _nib.Reset();
            _step = 4; ShowStep();
        }
        private void Next(object sender, RoutedEventArgs e)
        {
            if (_step >= 4) return;
            if (_contacts.Count != 0) { Status.Text = Text("CalibrationLift"); return; }
            if (!CheckEnvironment()) return;
            if (_step == 0 && (!TryOutline(out _, out _)))
            { Status.Text = Text("CalibrationInvalidOutline"); return; }
            if (_step >= 1 && _step <= 3 && !Sampler.IsComplete)
            { Status.Text = Text("CalibrationNeedThree"); return; }
            if (_step == 2)
            {
                TryOutline(out var width, out var height);
                var error = TouchCalibrationCalculator.TryBuild(_finger, _palm, width, height, _environment, out _draft);
                if (error != TouchCalibrationBuildError.None)
                { Status.Text = Text("CalibrationOverlap"); return; }
                _draft.SizeAdjustment = SizeAdjustment.Value;

                // 校准同时记录 WPF 与 RawInput 两套尺寸；raw 采样不完整时只保留 WPF。
                var rawEnvironment = TouchCalibrationDisplay.Capture(_host, "Raw");
                _rawMeasurementAdded = TouchCalibrationCalculator.TryAddMeasurement(
                    _draft, _fingerRaw, _palmRaw, width, height, rawEnvironment)
                    == TouchCalibrationBuildError.None;
            }
            _step++; ShowStep();
        }

        private void SaveCalibration(object sender, RoutedEventArgs e)
        {
            if (_step != 4) return;
            if (_contacts.Count != 0) { Status.Text = Text("CalibrationLift"); return; }
            if (!CheckEnvironment()) return;
            if (_draft == null) { Status.Text = Text("CalibrationOverlap"); return; }
            var canvas = SettingsManager.Settings.Canvas;
            _draft.UsePointGrouping = UsesPointGrouping;
            _draft.MinimumContacts =
                Math.Clamp(canvas.PalmMultiTouchMinimumContacts, 2, 5);
            _draft.WindowMilliseconds =
                Math.Clamp(canvas.PalmMultiTouchWindowMs, 0, 1000);
            _draft.GroupTolerance =
                Math.Clamp(canvas.PalmMultiTouchTolerance, 1, 2);
            _draft.SizeAdjustment = SizeAdjustment.Value;
            if (!_draft.IsValid()) { Status.Text = Text("CalibrationOverlap"); return; }
            int? nib = !_pointOnly && _nib.IsComplete
                ? (int)Math.Clamp(Math.Round(Math.Sqrt(_nib.MedianPeak()) * 1.5), 1, 50) : null;
            if (!SettingsManager.TrySaveCalibration(_draft, nib))
            { Status.Text = Text("CalibrationSaveFailed"); return; }
            Status.Text = Text("CalibrationSaved");
            ReturnToSettings(sender, e);
        }

        private bool TryOutline(out double width, out double height)
        {
            bool w = double.TryParse(OutlineWidth.Text, out width);
            bool h = double.TryParse(OutlineHeight.Text, out height);
            return w && h && TouchCalibrationRecord.Positive(width) && width <= 4096
                && TouchCalibrationRecord.Positive(height) && height <= 4096;
        }
    }
}
