using Ink_Canvas.Ink;
#if ICC_NATIVE_WET_INK
using Ink_Canvas.Ink.Native;
#endif
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Linq;
using System.Windows.Threading;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class TouchCalibrationPage : Handy.SettingsPage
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
        private readonly HashSet<long> _contacts = new();
        private readonly PalmEraserEngine _previewEngine = new();
        private readonly PalmEraserEngine _sourceChooser = new();
        private PalmEraserOptions _options = new();
        private IDisposable _rawSubscription;
        private string _rawDevice = "";
#if ICC_NATIVE_WET_INK
        private NativePointerInputSource _native;
#endif
        private TouchCalibrationEnvironment _environment;
        private TouchCalibrationRecord _draft;
        private int _step;
        private long? _pressId;
#if ICC_NATIVE_WET_INK
        private long _lastNativeTimestamp = -1;
#endif
        private bool _invalidPress;
        private bool _endingTouch;
        private Point? _lastErase;
        private TouchCalibrationSampler Sampler => _step == 1 ? _palm : _step == 2 ? _finger : _nib;

        private Window _host;
        private bool _simulationOnly;
        private readonly Dictionary<long, Stroke> _groupStrokes = new();
        private readonly DispatcherTimer _groupTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
        private long? _groupAnchor;
        private bool UsesPointGrouping => _step == 4;
        private double _simulationWidth;
        private double _simulationHeight;
        private bool _previousPaneMode;

        public TouchCalibrationPage()
        {
            InitializeComponent();
            BuildPalmOptions();
            SetResourceReference(PreviewInkBrushProperty, "PrimaryTextBrush");
            Loaded += PageLoaded;
            Unloaded += PageUnloaded;
            ReturnButton.Content = Text("CalibrationReturnSettings");
            SimulateButton.Content = Text("CalibrationSimulate");
            SimulationHint.Text = Text("CalibrationSimulateHint");
            SimulateErase.Content = Text("CalibrationSimulateErase");
            GroupCountLabel.Text = Text("CalibrationGroupCount");
            GroupWindowLabel.Text = Text("CalibrationGroupWindow");
            GroupToleranceLabel.Text = Text("CalibrationGroupTolerance");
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
            try { _rawSubscription = PalmRawHidSource.Subscribe(RawSample); }
            catch (Exception ex) { Ink_Canvas.Helpers.LogHelper.WriteLogToFile("[Calibration HID] " + ex.Message, Ink_Canvas.Helpers.LogHelper.LogType.Warning); }
            if (_host is Ink_Canvas.SettingsHost.ISettingsPageHost settings)
            {
                _previousPaneMode = settings.CompactNavigationEnabled;
                settings.CompactNavigationEnabled = true;
            }
#if ICC_NATIVE_WET_INK
            var dpi = VisualTreeHelper.GetDpi(_host);
            _native = new NativePointerInputSource((HwndSource)PresentationSource.FromVisual(_host),
                NativeSample, dpi.DpiScaleX, dpi.DpiScaleY, registerRawMouse: false);
#endif
            _step = 0;
            _simulationOnly = false;
            _environment = null;
            _sourceChooser.Clear();
            _draft = null;
            _palm.Reset(); _finger.Reset(); _nib.Reset();
            OutlineWidth.Clear(); OutlineHeight.Clear();
            SimulateErase.IsChecked = false;
            SizeAdjustment.Value = 1;
            LoadPalmOptions();
            ShowStep();
        }

        private void PageUnloaded(object sender, RoutedEventArgs e)
        {
            CancelPress();
            _rawSubscription?.Dispose();
            _rawSubscription = null;
#if ICC_NATIVE_WET_INK
            _native?.Dispose();
            _native = null;
#endif
            if (_host == null) return;
            _host.LocationChanged -= HostEnvironmentChanged;
            _host.DpiChanged -= HostDpiChanged;
            _host.Deactivated -= HostDeactivated;
            if (_host is Ink_Canvas.SettingsHost.ISettingsPageHost settings)
                settings.CompactNavigationEnabled = _previousPaneMode;
            _host = null;
        }

        private void HostEnvironmentChanged(object sender, EventArgs e) => CheckEnvironment();
        private void HostDpiChanged(object sender, DpiChangedEventArgs e) => CheckEnvironment();
        private void HostDeactivated(object sender, EventArgs e) => CancelPress();

        private void ReturnToSettings(object sender, RoutedEventArgs e)
        {
            CancelPress();
            if (Window.GetWindow(this) is Ink_Canvas.SettingsHost.ISettingsPageHost settings) settings.NavigateToPage("AdvancedPage");
        }

        private void ContentSizeChanged(object sender, SizeChangedEventArgs e)
        {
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
            Surface.EditingMode = _step == 0 || _step == 4 ? InkCanvasEditingMode.Ink : InkCanvasEditingMode.None;
            StepTitle.Text = string.Format(Text("CalibrationStep"), _step + 1, 5)
                + "  " + Text(new[] { "CalibrationOutline", "CalibrationPalm", "CalibrationFinger", "CalibrationNib", "CalibrationPreview" }[_step]);
            Hint.Text = Text(new[] { "CalibrationOutlineHint", "CalibrationPressHint", "CalibrationPressHint", "CalibrationNibHint", "CalibrationPreviewHint" }[_step]);
            OutlinePanel.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
            PreviewPanel.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
            SkipButton.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
            BackButton.IsEnabled = _step > 0;
            NextButton.Content = Text(_step == 4 ? "CalibrationApply" : "CalibrationNext");
            if (_simulationOnly)
            {
                StepTitle.Text = Text("CalibrationSimulate");
                Hint.Text = Text("CalibrationSimulateHint");
            }
            NextButton.Visibility = _step < 4 ? Visibility.Visible : Visibility.Collapsed;
            SaveButton.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
            SimulateErase.IsEnabled = !_simulationOnly;
            Status.Text = Text("CalibrationReady");
            UpdatePreviewPolicy();
            UpdateSimulationMode();
        }

        private bool CheckEnvironment()
        {
            if (!IsLoaded || _host == null) return true;
#if ICC_NATIVE_WET_INK
            var dpi = VisualTreeHelper.GetDpi(this);
            _native?.UpdateDpi(dpi.DpiScaleX, dpi.DpiScaleY);
#endif
            if (_environment == null) return true;
            if (_environment.Matches(TouchCalibrationDisplay.Capture(_host, _environment.Source))) return true;
            _environment = null;
            _draft = null;
            _palm.Reset(); _finger.Reset(); _nib.Reset();
            _step = 0;
            _simulationOnly = false;
            SimulateErase.IsChecked = false;
            OutlineWidth.Clear();
            OutlineHeight.Clear();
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

        private bool AcceptSource(long id, string source, Point position, double width, double height)
        {
            if (_options.Source == PalmSourceMode.RawHid && source != "RawHID") return false;
            if (_options.Source == PalmSourceMode.Software && source == "RawHID") return false;
            if (!CheckEnvironment()) return false;
            if (_environment == null && _options.Source == PalmSourceMode.Auto && !_simulationOnly)
            {
                _sourceChooser.Configure(new() { Options = _options });
                var dpi = VisualTreeHelper.GetDpi(Surface);
                var candidate = source == "RawHID" ? PalmContactSource.RawHid : PalmContactSource.Software;
                _sourceChooser.Submit(candidate, (int)id, new Rect(position.X * dpi.DpiScaleX,
                    position.Y * dpi.DpiScaleY, width * dpi.DpiScaleX, height * dpi.DpiScaleY), source != "RawHID", _rawDevice);
                if (_sourceChooser.LockedSource == PalmContactSource.None)
                { Status.Text = Text("PalmObserving"); return false; }
                if (_sourceChooser.LockedSource != candidate) return false;
            }
            if (_environment == null) _environment = TouchCalibrationDisplay.Capture(_host, source);
            return _environment.Source == source;
        }

        private void Begin(long id, string source, Point position, double width, double height)
        {
            if (_step == 0 || !Inside(position) || !AcceptSource(id, source, position, width, height)) return;
            if (!_contacts.Add(id)) return;
            if (UsesPointGrouping) { BeginPointGroup(id, position, width, height); return; }
            if (_contacts.Count > 1)
            {
                _invalidPress = true;
                Sampler.CancelPress();
                Status.Text = Text("CalibrationMultipleContacts");
                return;
            }
            _pressId = id;
            _invalidPress = false;
#if ICC_NATIVE_WET_INK
            _lastNativeTimestamp = -1;
#endif
            _previewEngine.Clear();
            _lastErase = null;
            if (_step != 4) Sampler.BeginPress(true, 1, source);
            Move(id, source, position, width, height);
        }

        private void Move(long id, string source, Point position, double width, double height)
        {
            if (_environment == null && _step > 0)
            { Begin(id, source, position, width, height); return; }
            if (UsesPointGrouping)
            {
                if (_contacts.Contains(id) && _environment?.Source == source && CheckEnvironment())
                    MovePointGroup(id, position, width, height);
                return;
            }
            if (_pressId != id || _invalidPress || _environment?.Source != source || !CheckEnvironment()) return;
            if (!Inside(position))
            {
                _invalidPress = true;
                Sampler.CancelPress();
                return;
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
                Preview((int)id, position, width, height);
                return;
            }
            Sampler.AddSample(width, height, 0, _contacts.Count, source);
            Status.Text = valid ? string.Format(Text("CalibrationLive"), width, height, width * height,
                Sampler.CompletedPresses, source) : Text("CalibrationNoArea");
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
                }
                _pressId = null;
                ContactBox.Visibility = Visibility.Collapsed;
            }
        }

        private void CancelPress()
        {
            _groupTimer.Stop();
            foreach (var stroke in _groupStrokes.Values) Surface.Strokes.Remove(stroke);
            _groupStrokes.Clear();
            _previewErasing = false;
            _previewEngine.Clear();
            _groupAnchor = null;
            _palm.CancelPress(); _finger.CancelPress(); _nib.CancelPress();
            _contacts.Clear(); _pressId = null;
            UpdateSimulationMode();
            _invalidPress = false;
#if ICC_NATIVE_WET_INK
            _lastNativeTimestamp = -1;
#endif
            _previewEngine.Clear();
            _lastErase = null;
            _endingTouch = true;
            try { Surface.ReleaseAllTouchCaptures(); }
            finally { _endingTouch = false; }
            if (ContactBox != null) ContactBox.Visibility = Visibility.Collapsed;
        }

#if ICC_NATIVE_WET_INK
        private bool NativeSample(NativePointerInputBatch batch)
        {
            if (batch.InputKind != NativeInkInputKind.Touch) return false;
            if (_environment?.Source == "WPF") return false;
            long id = batch.PointerId;
            if (batch.MessageKind == NativePointerMessageKind.CaptureLost)
            {
                bool tracked = _contacts.Contains(id);
                End(id, true);
                return tracked;
            }
            if (batch.SamplesNewestFirst.Count == 0) return _contacts.Contains(id);
            if (!CheckEnvironment()) return true;
            var sample = batch.SamplesNewestFirst[0];
            var position = _host.TranslatePoint(new Point(sample.X, sample.Y), Surface);
            if (_step == 0) return Inside(position); // Never trace the palm itself.
            if (batch.MessageKind == NativePointerMessageKind.Down)
            {
                if (!Inside(position)) return false; // Keep buttons and other chrome interactive.
                var dpi = VisualTreeHelper.GetDpi(this);
                Begin(id, "Pointer", position, TouchCalibrationPolicy.PixelsToDip(sample.ContactWidthPixels, dpi.DpiScaleX),
                    TouchCalibrationPolicy.PixelsToDip(sample.ContactHeightPixels, dpi.DpiScaleY));
            }
            if (!_contacts.Contains(id)) return false;
            bool canceled = (sample.Flags & NativeInkSampleFlags.Canceled) != 0;
            if (canceled) { End(id, true); return true; }
            var scale = VisualTreeHelper.GetDpi(this);
            for (int i = batch.SamplesNewestFirst.Count - 1; i >= 0; i--)
            {
                var point = batch.SamplesNewestFirst[i];
                if (point.TimestampMicroseconds <= _lastNativeTimestamp) continue;
                _lastNativeTimestamp = point.TimestampMicroseconds;
                Move(id, "Pointer", TranslatePoint(new Point(point.X, point.Y), Surface),
                    TouchCalibrationPolicy.PixelsToDip(point.ContactWidthPixels, scale.DpiScaleX),
                    TouchCalibrationPolicy.PixelsToDip(point.ContactHeightPixels, scale.DpiScaleY));
            }
            if (batch.MessageKind == NativePointerMessageKind.Up) End(id, false);
            return true;
        }

#endif

        private void TouchDownSample(object sender, TouchEventArgs e)
        {
            e.Handled = true;
            if (_step == 0 || _environment?.Source == "Pointer" || _environment?.Source == "RawHID") return;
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
            if (_environment?.Source is null or "WPF") End(e.TouchDevice.Id, false);
            _endingTouch = true;
            Surface.ReleaseTouchCapture(e.TouchDevice);
            _endingTouch = false;
        }
        private void TouchCaptureLost(object sender, TouchEventArgs e)
        {
            if (!_endingTouch && _environment?.Source is null or "WPF") End(e.TouchDevice.Id, true);
        }

        private void Preview(int id, Point position, double width, double height)
        {
            if (_environment == null) return;
            var profile = PreviewProfile();
            _previewEngine.Configure(profile);
            double x = profile.DpiX, y = profile.DpiY;
            _previewEngine.Submit(_environment.Source == "RawHID" ? PalmContactSource.RawHid : PalmContactSource.Software,
                id, new Rect((position.X - width / 2) * x, (position.Y - height / 2) * y, width * x, height * y),
                _environment.Source != "RawHID", _rawDevice);
            bool ellipse = SettingsManager.Settings.Canvas.EraserShapeType == 0;
            if (_previewEngine.TryGetEraser(id, out var frame))
            {
                if (!_previewErasing)
                {
                    _previewErasing = true;
                    foreach (var provisional in _groupStrokes.Values) Surface.Strokes.Remove(provisional);
                    _groupStrokes.Clear();
                }
                position = new Point(frame.CenterPx.X / x, frame.CenterPx.Y / y);
                double w = frame.WidthPx / x, h = frame.HeightPx / y;
                if (_groupAnchor != frame.Id) _lastErase = null;
                _groupAnchor = frame.Id;
                StylusShape shape = ellipse ? new EllipseStylusShape(w, h) : new RectangleStylusShape(w, h);
                Surface.Strokes.Erase(new[] { _lastErase ?? position, position }, shape);
                _lastErase = position;
                ContactBox.Width = w; ContactBox.Height = h;
                ContactBox.Visibility = Visibility.Visible;
                System.Windows.Controls.Canvas.SetLeft(ContactBox, position.X - w / 2); System.Windows.Controls.Canvas.SetTop(ContactBox, position.Y - h / 2);
            }
            else if (_groupStrokes.TryGetValue(id, out var stroke)) stroke.StylusPoints.Add(new StylusPoint(position.X, position.Y));
        }

        private PalmEraserProfile PreviewProfile()
        {
            var options = _options with { MultiTouch = SimulateErase.IsChecked == true,
                MinimumContacts = GroupCount.SelectedIndex + 2, GroupWindowMs = (int)GroupWindow.Value,
                GroupTolerance = GroupTolerance.Value };
            if (!_simulationOnly)
                return PalmEraserProfiles.Create(_draft, _environment, options, SettingsManager.Settings.Canvas.EraserShapeType == 0);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(Surface);
            return new() { DpiX = dpi.DpiScaleX, DpiY = dpi.DpiScaleY,
                PalmWidthPx = _simulationWidth * dpi.DpiScaleX, PalmHeightPx = _simulationHeight * dpi.DpiScaleY,
                Options = options with { AreaEnabled = false, AreaTrim = SizeAdjustment.Value },
                Ellipse = SettingsManager.Settings.Canvas.EraserShapeType == 0 };
        }

        private void StartSimulation(object sender, RoutedEventArgs e)
        {
            if (!TryOutline(out _simulationWidth, out _simulationHeight))
            { Status.Text = Text("CalibrationInvalidOutline"); return; }
            _simulationOnly = true;
            _draft = null; // Simulation is not device calibration and must never be saved.
            _step = 4;
            ShowStep();
            SimulateErase.IsChecked = true;
        }

        private void SimulationModeChanged(object sender, RoutedEventArgs e)
        {
            if (Surface == null) return;
            CancelPress();
            UpdateSimulationMode();
            if (!_loadingPalmOptions) _options = _options with { MultiTouch = SimulateErase.IsChecked == true };
        }

        private void UpdateSimulationMode()
        {
            if (_step == 4) Surface.EditingMode = _contacts.Count == 0 ? InkCanvasEditingMode.Ink : InkCanvasEditingMode.None;
        }

        private void GroupOptionsChanged(object sender, RoutedEventArgs e)
        {
            if (Surface != null) CancelPress();
            if (!_loadingPalmOptions && GroupCount != null && GroupWindow != null && GroupTolerance != null)
                _options = _options with { MinimumContacts = GroupCount.SelectedIndex + 2,
                    GroupWindowMs = (int)GroupWindow.Value, GroupTolerance = GroupTolerance.Value };
        }

        private bool _previewErasing;

        private void BeginPointGroup(long id, Point position, double width, double height)
        {
            UpdateSimulationMode();
            if (_previewErasing) { MovePointGroup(id, position, width, height); return; }
            var points = new StylusPointCollection { new StylusPoint(position.X, position.Y) };
            var stroke = new Stroke(points, Surface.DefaultDrawingAttributes.Clone());
            _groupStrokes[id] = stroke;
            Surface.Strokes.Add(stroke);
            _groupTimer.Start();
            MovePointGroup(id, position, width, height);
        }

        private void MovePointGroup(long id, Point position, double width, double height)
        {
            if (!Inside(position)) { EndPointGroup(id, true); return; }
            Preview((int)id, position, _simulationOnly ? 1 : width, _simulationOnly ? 1 : height);
        }

        private void EvaluatePointGroup()
        {
            if (!UsesPointGrouping || !CheckEnvironment()) return;
            _previewEngine.Tick();
            if (_previewEngine.Count == 0) { _lastErase = null; ContactBox.Visibility = Visibility.Collapsed; }
            Status.Text = string.Format(Text("CalibrationGroupStatus"), _previewEngine.Count,
                _options.MinimumContacts, _previewEngine.PalmIds.Any() ? Text("CalibrationGroupPalm") : Text("CalibrationGroupWriting"));
        }

        private void EndPointGroup(long id, bool canceled)
        {
            if (_groupStrokes.Remove(id, out var stroke) && canceled) Surface.Strokes.Remove(stroke);
            _previewEngine.Remove(_environment?.Source == "RawHID" ? PalmContactSource.RawHid : PalmContactSource.Software, (int)id);
            _contacts.Remove(id);
            _lastErase = null; // Lifting a contact changes the centroid; do not erase the jump.
            if (_contacts.Count == 0) { _groupTimer.Stop(); _previewErasing = false; }
            UpdateSimulationMode();
            EvaluatePointGroup();
        }

        private void UpdatePreviewPolicy()
        {
            if (PreviewPolicy == null) return;
            if (_simulationOnly) { PreviewPolicy.Text = Text("CalibrationSimulationOnly"); return; }
            if (_draft == null) return;
            var profile = PreviewProfile();
            double k = profile.PalmContactAreaPx2 > 0
                ? profile.PalmWidthPx * profile.PalmHeightPx / profile.PalmContactAreaPx2 * profile.Options.AreaTrim : 1;
            PreviewPolicy.Text = string.Format(Text("PalmPolicy"), profile.ThresholdPx2, k);
        }
        private void SizeAdjustmentChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (Surface == null) return;
            CancelPress();
            if (_draft != null) _draft.SizeAdjustment = e.NewValue;
            UpdatePreviewPolicy();
        }
        private void Retry(object sender, RoutedEventArgs e)
        {
            CancelPress();
            if (_step >= 1 && _step <= 3) Sampler.Reset();
            if (_step == 0) { OutlineWidth.Clear(); OutlineHeight.Clear(); }
            ShowStep();
        }
        private void Back(object sender, RoutedEventArgs e)
        {
            if (_contacts.Count != 0) { Status.Text = Text("CalibrationLift"); return; }
            if (_simulationOnly)
            {
                _simulationOnly = false;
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
        private async void Next(object sender, RoutedEventArgs e)
        {
            if (!_palmOptionsValid) { Status.Text = Text("PalmInvalidNumber"); return; }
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
            }
            if (_step == 4)
            {
                if (_simulationOnly)
                {
                    // Saving is explicit: preview alone does not fabricate measured
                    // contact areas. Position-only calibration feeds the TouchSuite
                    // grouping path, retaining the actual display/DPI identity.
                    _draft = new TouchCalibrationRecord
                    {
                        Environment = TouchCalibrationDisplay.Capture(_host ?? Window.GetWindow(this), "WPF"),
                        OutlineWidth = _simulationWidth, OutlineHeight = _simulationHeight,
                        UsePointGrouping = true, AreaMultiplier = 1, SizeAdjustment = SizeAdjustment.Value
                    };
                    _options = _options with { MultiTouch = true, AreaEnabled = false };
                }
                if (_draft?.IsValid() != true) { Status.Text = Text("CalibrationOverlap"); return; }
                _draft.MinimumContacts = GroupCount.SelectedIndex + 2;
                _draft.WindowMilliseconds = (int)GroupWindow.Value;
                _draft.GroupTolerance = GroupTolerance.Value;
                if (_draft.Environment.Source == "RawHID" && _rawDevice.Length > 0)
                    _options = _options with { HidDevice = _rawDevice };
                int? nib = _nib.IsComplete ? (int)Math.Clamp(Math.Round(Math.Sqrt(_nib.MedianPeak()) * 1.5), 1, 50) : null;
                if (!SaveButton.IsEnabled) return;
                SaveButton.IsEnabled = false;
                try
                {
                    if (!await SettingsManager.TrySaveCalibrationAsync(_draft, nib, _options))
                    { Status.Text = Text("CalibrationSaveFailed"); return; }
                }
                finally { SaveButton.IsEnabled = true; }
                ReturnToSettings(sender, e);
                return;
            }
            _step++; ShowStep();
        }

        private void SaveCalibration(object sender, RoutedEventArgs e)
        {
            if (_step == 4) Next(sender, e);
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
