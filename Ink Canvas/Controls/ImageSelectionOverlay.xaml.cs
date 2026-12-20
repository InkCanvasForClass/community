using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Ink_Canvas.Controls
{
    public enum ImageResizeCorner
    {
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight,
        Top,
        Bottom,
        Left,
        Right
    }

    public enum SelectionOverlayMode
    {
        Element,
        Stroke
    }

    public class ImageResizeDeltaEventArgs : EventArgs
    {
        public ImageResizeCorner Corner { get; }
        public Vector CanvasDelta { get; }
        public bool LockAspectRatio { get; }

        public ImageResizeDeltaEventArgs(ImageResizeCorner corner, Vector canvasDelta, bool lockAspect)
        {
            Corner = corner;
            CanvasDelta = canvasDelta;
            LockAspectRatio = lockAspect;
        }
    }

    public class ImageMoveDeltaEventArgs : EventArgs
    {
        public Vector CanvasDelta { get; }
        public ImageMoveDeltaEventArgs(Vector delta) { CanvasDelta = delta; }
    }

    public class ImageRotateDeltaEventArgs : EventArgs
    {
        public double AngleDelta { get; }
        public ImageRotateDeltaEventArgs(double angleDelta) { AngleDelta = angleDelta; }
    }

    public class SelectionTwoFingerDeltaEventArgs : EventArgs
    {
        public Vector Translation { get; }
        public double Scale { get; }
        public double RotationDegrees { get; }
        public Point PivotCanvas { get; }

        public SelectionTwoFingerDeltaEventArgs(Vector translation, double scale, double rotationDegrees, Point pivotCanvas)
        {
            Translation = translation;
            Scale = scale;
            RotationDegrees = rotationDegrees;
            PivotCanvas = pivotCanvas;
        }
    }

    public partial class ImageSelectionOverlay : UserControl
    {
        private const double HandleSize = 12;
        private const double HorizontalEdgeHandleHitWidth = 24;
        private const double HorizontalEdgeHandleHitHeight = 18;
        private const double VerticalEdgeHandleHitWidth = 18;
        private const double VerticalEdgeHandleHitHeight = 24;
        // RotationHandle 的命中区是 XAML 中 28×28 的 Grid（内部才是 14×14 的视觉圆点）。
        // 定位必须用命中区尺寸取中心：若误用视觉点尺寸的一半去定位 Grid 左上角，
        // Grid（连同内部圆点）的中心会相对连线端点右偏/下偏各 7px —— 即"旋转手柄与连线错位"。
        // 注意：修改 ImageSelectionOverlay.xaml 中该 Grid 的 Width/Height 时必须同步此常量。
        private const double RotationHandleHitAreaSize = 28;
        private const double RotationHandleOffset = 28;

        public event EventHandler<ImageResizeDeltaEventArgs> ResizeDelta;
        public event EventHandler<ImageMoveDeltaEventArgs> MoveDelta;
        public event EventHandler<ImageRotateDeltaEventArgs> RotateDelta;
        public event EventHandler<SelectionTwoFingerDeltaEventArgs> TwoFingerTransformDelta;
        public event EventHandler InteractionStarted;
        public event EventHandler InteractionEnded;

        public IInputElement CoordinateSource { get; set; }

        internal bool IsTouchMoving => _moveTouches.Count > 0;
        internal double CurrentAngle => _overlayRotation.Angle;
        internal double CurrentFrameWidth => Width;
        internal double CurrentFrameHeight => Height;
        internal bool AreCornerHandlesVisible =>
            TopLeftHandle.Visibility == Visibility.Visible
            && TopRightHandle.Visibility == Visibility.Visible
            && BottomLeftHandle.Visibility == Visibility.Visible
            && BottomRightHandle.Visibility == Visibility.Visible;
        internal bool AreEdgeHandlesVisible =>
            TopHandle.Visibility == Visibility.Visible
            && BottomHandle.Visibility == Visibility.Visible
            && LeftHandle.Visibility == Visibility.Visible
            && RightHandle.Visibility == Visibility.Visible;
        internal bool IsRotationHandleVisible =>
            RotationHandle.Visibility == Visibility.Visible
            && RotationLine.Visibility == Visibility.Visible;

        internal static bool IsCornerHandle(ImageResizeCorner corner) =>
            corner == ImageResizeCorner.TopLeft
            || corner == ImageResizeCorner.TopRight
            || corner == ImageResizeCorner.BottomLeft
            || corner == ImageResizeCorner.BottomRight;

        private bool _showCornerScaleHandles = true;
        private bool _showEdgeStretchHandles = true;
        private bool _showRotationHandle = true;

        internal bool TryJoinMoveTouch(TouchDevice device, Point canvasPoint)
        {
            if (device == null || _isMouseInteracting || !_isMoving || _moveTouches.Count == 0)
                return false;
            if (_moveTouches.ContainsKey(device.Id)) return false;
            RegisterMoveTouch(device, canvasPoint);
            return true;
        }

        private Point _rotationCenterCanvas;
        private readonly RotateTransform _overlayRotation = new RotateTransform(0);

        private bool _isResizing;
        private bool _isRotating;
        private bool _isMoving;
        private ImageResizeCorner _activeCorner;
        private Point _lastPoint;
        private double _lastRotationAngle;

        // 触摸与鼠标互斥状态，防止触摸屏上系统同时派发 Touch 事件和合成的虚拟 Mouse 事件导致抖动/抽搐
        private int? _activeTouchDeviceId;
        private bool _isMouseInteracting;
        private readonly System.Collections.Generic.Dictionary<int, Point> _moveTouches = new();
        private readonly System.Collections.Generic.List<int> _moveTouchOrder = new();

        public ImageSelectionOverlay()
        {
            InitializeComponent();
            RenderTransform = _overlayRotation;

            TopLeftHandle.MouseLeftButtonDown += (s, e) => BeginResize(ImageResizeCorner.TopLeft, e, TopLeftHandle);
            TopRightHandle.MouseLeftButtonDown += (s, e) => BeginResize(ImageResizeCorner.TopRight, e, TopRightHandle);
            BottomLeftHandle.MouseLeftButtonDown += (s, e) => BeginResize(ImageResizeCorner.BottomLeft, e, BottomLeftHandle);
            BottomRightHandle.MouseLeftButtonDown += (s, e) => BeginResize(ImageResizeCorner.BottomRight, e, BottomRightHandle);
            TopHandle.MouseLeftButtonDown += (s, e) => BeginResize(ImageResizeCorner.Top, e, TopHandle);
            BottomHandle.MouseLeftButtonDown += (s, e) => BeginResize(ImageResizeCorner.Bottom, e, BottomHandle);
            LeftHandle.MouseLeftButtonDown += (s, e) => BeginResize(ImageResizeCorner.Left, e, LeftHandle);
            RightHandle.MouseLeftButtonDown += (s, e) => BeginResize(ImageResizeCorner.Right, e, RightHandle);

            TopLeftHandle.MouseMove += ResizeMove;
            TopRightHandle.MouseMove += ResizeMove;
            BottomLeftHandle.MouseMove += ResizeMove;
            BottomRightHandle.MouseMove += ResizeMove;
            TopHandle.MouseMove += ResizeMove;
            BottomHandle.MouseMove += ResizeMove;
            LeftHandle.MouseMove += ResizeMove;
            RightHandle.MouseMove += ResizeMove;

            TopLeftHandle.MouseLeftButtonUp += EndResize;
            TopRightHandle.MouseLeftButtonUp += EndResize;
            BottomLeftHandle.MouseLeftButtonUp += EndResize;
            BottomRightHandle.MouseLeftButtonUp += EndResize;
            TopHandle.MouseLeftButtonUp += EndResize;
            BottomHandle.MouseLeftButtonUp += EndResize;
            LeftHandle.MouseLeftButtonUp += EndResize;
            RightHandle.MouseLeftButtonUp += EndResize;

            RotationHandle.MouseLeftButtonDown += BeginRotate;
            RotationHandle.MouseMove += RotateMove;
            RotationHandle.MouseLeftButtonUp += EndRotate;

            MoveSurface.MouseLeftButtonDown += BeginMove;
            MoveSurface.MouseMove += MoveMove;
            MoveSurface.MouseLeftButtonUp += EndMove;

            TopLeftHandle.TouchDown += (s, e) => BeginResizeTouch(ImageResizeCorner.TopLeft, e, TopLeftHandle);
            TopRightHandle.TouchDown += (s, e) => BeginResizeTouch(ImageResizeCorner.TopRight, e, TopRightHandle);
            BottomLeftHandle.TouchDown += (s, e) => BeginResizeTouch(ImageResizeCorner.BottomLeft, e, BottomLeftHandle);
            BottomRightHandle.TouchDown += (s, e) => BeginResizeTouch(ImageResizeCorner.BottomRight, e, BottomRightHandle);
            TopHandle.TouchDown += (s, e) => BeginResizeTouch(ImageResizeCorner.Top, e, TopHandle);
            BottomHandle.TouchDown += (s, e) => BeginResizeTouch(ImageResizeCorner.Bottom, e, BottomHandle);
            LeftHandle.TouchDown += (s, e) => BeginResizeTouch(ImageResizeCorner.Left, e, LeftHandle);
            RightHandle.TouchDown += (s, e) => BeginResizeTouch(ImageResizeCorner.Right, e, RightHandle);

            TopLeftHandle.TouchMove += ResizeMoveTouch;
            TopRightHandle.TouchMove += ResizeMoveTouch;
            BottomLeftHandle.TouchMove += ResizeMoveTouch;
            BottomRightHandle.TouchMove += ResizeMoveTouch;
            TopHandle.TouchMove += ResizeMoveTouch;
            BottomHandle.TouchMove += ResizeMoveTouch;
            LeftHandle.TouchMove += ResizeMoveTouch;
            RightHandle.TouchMove += ResizeMoveTouch;

            TopLeftHandle.TouchUp += EndResizeTouch;
            TopRightHandle.TouchUp += EndResizeTouch;
            BottomLeftHandle.TouchUp += EndResizeTouch;
            BottomRightHandle.TouchUp += EndResizeTouch;
            TopHandle.TouchUp += EndResizeTouch;
            BottomHandle.TouchUp += EndResizeTouch;
            LeftHandle.TouchUp += EndResizeTouch;
            RightHandle.TouchUp += EndResizeTouch;

            RotationHandle.TouchDown += BeginRotateTouch;
            RotationHandle.TouchMove += RotateMoveTouch;
            RotationHandle.TouchUp += EndRotateTouch;

            MoveSurface.TouchDown += BeginMoveTouch;
            MoveSurface.TouchMove += MoveMoveTouch;
            MoveSurface.TouchUp += EndMoveTouch;
            MoveSurface.LostTouchCapture += MoveSurface_LostTouchCapture;
            OverlayRoot.PreviewTouchDown += OverlayRoot_PreviewTouchDown;
        }

        /// <summary>
        /// Position overlay so its logical rect (width × height) is centered at centerCanvas,
        /// then rotated by rotationAngleDegrees around that center to match the target element.
        /// </summary>
        public void SetMode(SelectionOverlayMode mode)
        {
            bool isElementMode = true;
            MoveSurface.Visibility = Visibility.Visible;

            OverlayRoot.Background = isElementMode ? Brushes.Transparent : null;
            MoveSurface.IsHitTestVisible = isElementMode;
            FrameBorder.Visibility = isElementMode ? Visibility.Visible : Visibility.Collapsed;
            ApplyHandleVisibility();
        }

        public void SetHandleVisibility(bool showCornerScaleHandles, bool showEdgeStretchHandles, bool showRotationHandle)
        {
            _showCornerScaleHandles = showCornerScaleHandles;
            _showEdgeStretchHandles = showEdgeStretchHandles;
            _showRotationHandle = showRotationHandle;
            ApplyHandleVisibility();
        }

        private void ApplyHandleVisibility()
        {
            var cornerVis = _showCornerScaleHandles ? Visibility.Visible : Visibility.Collapsed;
            var edgeVis = _showEdgeStretchHandles ? Visibility.Visible : Visibility.Collapsed;
            var rotateVis = _showRotationHandle ? Visibility.Visible : Visibility.Collapsed;

            TopLeftHandle.Visibility = cornerVis;
            TopRightHandle.Visibility = cornerVis;
            BottomLeftHandle.Visibility = cornerVis;
            BottomRightHandle.Visibility = cornerVis;

            TopHandle.Visibility = edgeVis;
            BottomHandle.Visibility = edgeVis;
            LeftHandle.Visibility = edgeVis;
            RightHandle.Visibility = edgeVis;

            RotationHandle.Visibility = rotateVis;
            RotationLine.Visibility = rotateVis;
        }

        public void UpdateFrame(Point centerCanvas, double width, double height, double rotationAngleDegrees)
        {
            if (width <= 0 || height <= 0) return;

            _rotationCenterCanvas = centerCanvas;

            double left = centerCanvas.X - width / 2;
            double top = centerCanvas.Y - height / 2;
            Margin = new Thickness(left, top, 0, 0);
            Width = width;
            Height = height;

            RenderTransformOrigin = new Point(0, 0);
            _overlayRotation.Angle = rotationAngleDegrees;
            _overlayRotation.CenterX = width / 2;
            _overlayRotation.CenterY = height / 2;

            FrameBorder.Width = width;
            FrameBorder.Height = height;
            System.Windows.Controls.Canvas.SetLeft(FrameBorder, 0);
            System.Windows.Controls.Canvas.SetTop(FrameBorder, 0);

            MoveSurface.Width = width;
            MoveSurface.Height = height;
            System.Windows.Controls.Canvas.SetLeft(MoveSurface, 0);
            System.Windows.Controls.Canvas.SetTop(MoveSurface, 0);

            double h = HandleSize / 2;
            System.Windows.Controls.Canvas.SetLeft(TopLeftHandle, -h);
            System.Windows.Controls.Canvas.SetTop(TopLeftHandle, -h);
            System.Windows.Controls.Canvas.SetLeft(TopRightHandle, width - h);
            System.Windows.Controls.Canvas.SetTop(TopRightHandle, -h);
            System.Windows.Controls.Canvas.SetLeft(BottomLeftHandle, -h);
            System.Windows.Controls.Canvas.SetTop(BottomLeftHandle, height - h);
            System.Windows.Controls.Canvas.SetLeft(BottomRightHandle, width - h);
            System.Windows.Controls.Canvas.SetTop(BottomRightHandle, height - h);

            double midX = width / 2;
            double midY = height / 2;
            System.Windows.Controls.Canvas.SetLeft(TopHandle, midX - HorizontalEdgeHandleHitWidth / 2);
            System.Windows.Controls.Canvas.SetTop(TopHandle, -HorizontalEdgeHandleHitHeight / 2);
            System.Windows.Controls.Canvas.SetLeft(BottomHandle, midX - HorizontalEdgeHandleHitWidth / 2);
            System.Windows.Controls.Canvas.SetTop(BottomHandle, height - HorizontalEdgeHandleHitHeight / 2);
            System.Windows.Controls.Canvas.SetLeft(LeftHandle, -VerticalEdgeHandleHitWidth / 2);
            System.Windows.Controls.Canvas.SetTop(LeftHandle, midY - VerticalEdgeHandleHitHeight / 2);
            System.Windows.Controls.Canvas.SetLeft(RightHandle, width - VerticalEdgeHandleHitWidth / 2);
            System.Windows.Controls.Canvas.SetTop(RightHandle, midY - VerticalEdgeHandleHitHeight / 2);

            double rh = RotationHandleHitAreaSize / 2;
            System.Windows.Controls.Canvas.SetLeft(RotationHandle, midX - rh);
            System.Windows.Controls.Canvas.SetTop(RotationHandle, -RotationHandleOffset - rh);

            RotationLine.X1 = midX;
            RotationLine.Y1 = 0;
            RotationLine.X2 = midX;
            RotationLine.Y2 = -RotationHandleOffset;
        }

        private IInputElement GetSource() => CoordinateSource ?? (IInputElement)Parent;

        private void BeginResize(ImageResizeCorner corner, MouseButtonEventArgs e, UIElement handle)
        {
            if (_activeTouchDeviceId.HasValue) return; // 忽略触摸提升的合成鼠标点击
            var source = GetSource();
            if (source == null) return;
            _isMouseInteracting = true;
            _isResizing = true;
            _activeCorner = corner;
            _lastPoint = e.GetPosition(source);
            handle.CaptureMouse();
            InteractionStarted?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void ResizeMove(object sender, MouseEventArgs e)
        {
            if (_activeTouchDeviceId.HasValue) return;
            if (!_isResizing || !(sender is UIElement handle) || !handle.IsMouseCaptured) return;
            var source = GetSource();
            if (source == null) return;
            var current = e.GetPosition(source);
            var delta = current - _lastPoint;
            bool lockAspect = IsCornerHandle(_activeCorner);
            _lastPoint = current;
            ResizeDelta?.Invoke(this, new ImageResizeDeltaEventArgs(_activeCorner, delta, lockAspect));
            e.Handled = true;
        }

        private void EndResize(object sender, MouseButtonEventArgs e)
        {
            if (_activeTouchDeviceId.HasValue) return;
            if (!_isResizing) return;
            if (sender is UIElement handle) handle.ReleaseMouseCapture();
            _isResizing = false;
            _isMouseInteracting = false;
            InteractionEnded?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void BeginRotate(object sender, MouseButtonEventArgs e)
        {
            if (_activeTouchDeviceId.HasValue) return;
            var source = GetSource();
            if (source == null) return;
            _isMouseInteracting = true;
            _isRotating = true;
            var p = e.GetPosition(source);
            _lastRotationAngle = AngleFromCenter(p);
            RotationHandle.CaptureMouse();
            InteractionStarted?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void RotateMove(object sender, MouseEventArgs e)
        {
            if (_activeTouchDeviceId.HasValue) return;
            if (!_isRotating || !RotationHandle.IsMouseCaptured) return;
            var source = GetSource();
            if (source == null) return;
            var p = e.GetPosition(source);
            double angle = AngleFromCenter(p);
            double delta = angle - _lastRotationAngle;
            if (delta > 180) delta -= 360;
            else if (delta < -180) delta += 360;
            _lastRotationAngle = angle;
            RotateDelta?.Invoke(this, new ImageRotateDeltaEventArgs(delta));
            e.Handled = true;
        }

        private void EndRotate(object sender, MouseButtonEventArgs e)
        {
            if (_activeTouchDeviceId.HasValue) return;
            if (!_isRotating) return;
            RotationHandle.ReleaseMouseCapture();
            _isRotating = false;
            _isMouseInteracting = false;
            InteractionEnded?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void BeginResizeTouch(ImageResizeCorner corner, TouchEventArgs e, UIElement handle)
        {
            if (_isMouseInteracting) return;
            var source = GetSource();
            if (source == null) return;
            _activeTouchDeviceId = e.TouchDevice.Id;
            _isResizing = true;
            _activeCorner = corner;
            _lastPoint = e.GetTouchPoint(source).Position;
            handle.CaptureTouch(e.TouchDevice);
            InteractionStarted?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void ResizeMoveTouch(object sender, TouchEventArgs e)
        {
            if (!_isResizing || _activeTouchDeviceId != e.TouchDevice.Id) return;
            if (!(sender is UIElement handle) || !handle.AreAnyTouchesCaptured) return;
            var source = GetSource();
            if (source == null) return;
            var current = e.GetTouchPoint(source).Position;
            var delta = current - _lastPoint;
            bool lockAspect = IsCornerHandle(_activeCorner);
            _lastPoint = current;
            ResizeDelta?.Invoke(this, new ImageResizeDeltaEventArgs(_activeCorner, delta, lockAspect));
            e.Handled = true;
        }

        private void EndResizeTouch(object sender, TouchEventArgs e)
        {
            if (!_isResizing || _activeTouchDeviceId != e.TouchDevice.Id) return;
            if (sender is UIElement handle) handle.ReleaseTouchCapture(e.TouchDevice);
            _isResizing = false;
            _activeTouchDeviceId = null;
            InteractionEnded?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void BeginRotateTouch(object sender, TouchEventArgs e)
        {
            if (_isMouseInteracting) return;
            var source = GetSource();
            if (source == null) return;
            _activeTouchDeviceId = e.TouchDevice.Id;
            _isRotating = true;
            var p = e.GetTouchPoint(source).Position;
            _lastRotationAngle = AngleFromCenter(p);
            RotationHandle.CaptureTouch(e.TouchDevice);
            InteractionStarted?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void RotateMoveTouch(object sender, TouchEventArgs e)
        {
            if (!_isRotating || _activeTouchDeviceId != e.TouchDevice.Id) return;
            if (!RotationHandle.AreAnyTouchesCaptured) return;
            var source = GetSource();
            if (source == null) return;
            var p = e.GetTouchPoint(source).Position;
            double angle = AngleFromCenter(p);
            double delta = angle - _lastRotationAngle;
            if (delta > 180) delta -= 360;
            else if (delta < -180) delta += 360;
            _lastRotationAngle = angle;
            RotateDelta?.Invoke(this, new ImageRotateDeltaEventArgs(delta));
            e.Handled = true;
        }

        private void EndRotateTouch(object sender, TouchEventArgs e)
        {
            if (!_isRotating || _activeTouchDeviceId != e.TouchDevice.Id) return;
            RotationHandle.ReleaseTouchCapture(e.TouchDevice);
            _isRotating = false;
            _activeTouchDeviceId = null;
            InteractionEnded?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void OverlayRoot_PreviewTouchDown(object sender, TouchEventArgs e)
        {
            // 若单指已在 MoveSurface 上移动/缩放，第二指落在选框任意位置（如边缘/旋转杆附近）
            // 也直接加入双指变换，避免被角手柄抢走。
            if (!_isMoving || _isMouseInteracting || _moveTouches.Count == 0) return;
            if (_moveTouches.ContainsKey(e.TouchDevice.Id)) return;
            var source = GetSource();
            if (source == null) return;
            RegisterMoveTouch(e.TouchDevice, e.GetTouchPoint(source).Position);
            e.Handled = true;
        }

        private void RegisterMoveTouch(TouchDevice device, Point position)
        {
            int id = device.Id;
            if (!_moveTouches.ContainsKey(id))
            {
                _moveTouchOrder.Add(id);
            }
            _moveTouches[id] = position;
            _activeTouchDeviceId = _moveTouchOrder[0];
            _lastPoint = _moveTouches[_moveTouchOrder[0]];
            MoveSurface.CaptureTouch(device);

            if (!_isMoving)
            {
                _isMoving = true;
                InteractionStarted?.Invoke(this, EventArgs.Empty);
            }
        }

        private void RemoveMoveTouch(TouchDevice device, bool releaseCapture)
        {
            int id = device.Id;
            if (releaseCapture)
            {
                try { MoveSurface.ReleaseTouchCapture(device); } catch { }
            }
            if (!_moveTouches.Remove(id)) return;
            _moveTouchOrder.Remove(id);

            if (_moveTouchOrder.Count == 0)
            {
                _isMoving = false;
                _activeTouchDeviceId = null;
                InteractionEnded?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                int remainingId = _moveTouchOrder[0];
                _activeTouchDeviceId = remainingId;
                _lastPoint = _moveTouches[remainingId];
            }
        }

        private void MoveSurface_LostTouchCapture(object sender, TouchEventArgs e)
        {
            if (!_moveTouches.ContainsKey(e.TouchDevice.Id)) return;
            RemoveMoveTouch(e.TouchDevice, releaseCapture: false);
        }

        private void BeginMoveTouch(object sender, TouchEventArgs e)
        {
            if (_isMouseInteracting) return;
            var source = GetSource();
            if (source == null) return;
            RegisterMoveTouch(e.TouchDevice, e.GetTouchPoint(source).Position);
            e.Handled = true;
        }

        private void MoveMoveTouch(object sender, TouchEventArgs e)
        {
            if (!_isMoving || !_moveTouches.ContainsKey(e.TouchDevice.Id)) return;
            var source = GetSource();
            if (source == null) return;
            var current = e.GetTouchPoint(source).Position;

            if (_moveTouchOrder.Count >= 2)
            {
                int id1 = _moveTouchOrder[0];
                int id2 = _moveTouchOrder[1];
                int movedId = e.TouchDevice.Id;
                if (movedId != id1 && movedId != id2)
                {
                    _moveTouches[movedId] = current;
                    e.Handled = true;
                    return;
                }

                Point prev1 = _moveTouches[id1];
                Point prev2 = _moveTouches[id2];
                _moveTouches[movedId] = current;
                Point curr1 = _moveTouches[id1];
                Point curr2 = _moveTouches[id2];

                Point prevMid = new Point((prev1.X + prev2.X) * 0.5, (prev1.Y + prev2.Y) * 0.5);
                Point currMid = new Point((curr1.X + curr2.X) * 0.5, (curr1.Y + curr2.Y) * 0.5);
                Vector prevVec = prev2 - prev1;
                Vector currVec = curr2 - curr1;
                double prevDist = prevVec.Length;
                double currDist = currVec.Length;
                double scale = prevDist > 1.0 && currDist > 1.0 ? currDist / prevDist : 1.0;
                double angleDelta = prevDist > 1.0 && currDist > 1.0
                    ? Vector.AngleBetween(prevVec, currVec)
                    : 0.0;
                if (angleDelta > 180) angleDelta -= 360;
                else if (angleDelta < -180) angleDelta += 360;

                TwoFingerTransformDelta?.Invoke(this,
                    new SelectionTwoFingerDeltaEventArgs(currMid - prevMid, scale, angleDelta, prevMid));
                e.Handled = true;
                return;
            }

            Point prev = _moveTouches[e.TouchDevice.Id];
            var delta = current - prev;
            _moveTouches[e.TouchDevice.Id] = current;
            _lastPoint = current;
            MoveDelta?.Invoke(this, new ImageMoveDeltaEventArgs(delta));
            e.Handled = true;
        }

        private void EndMoveTouch(object sender, TouchEventArgs e)
        {
            if (!_moveTouches.ContainsKey(e.TouchDevice.Id)) return;
            RemoveMoveTouch(e.TouchDevice, releaseCapture: true);
            e.Handled = true;
        }

        private void BeginMove(object sender, MouseButtonEventArgs e)
        {
            if (_activeTouchDeviceId.HasValue) return;
            var source = GetSource();
            if (source == null) return;
            _isMouseInteracting = true;
            _isMoving = true;
            _lastPoint = e.GetPosition(source);
            MoveSurface.CaptureMouse();
            InteractionStarted?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private void MoveMove(object sender, MouseEventArgs e)
        {
            if (_activeTouchDeviceId.HasValue) return;
            if (!_isMoving || !MoveSurface.IsMouseCaptured) return;
            var source = GetSource();
            if (source == null) return;
            var current = e.GetPosition(source);
            var delta = current - _lastPoint;
            _lastPoint = current;
            MoveDelta?.Invoke(this, new ImageMoveDeltaEventArgs(delta));
            e.Handled = true;
        }

        private void EndMove(object sender, MouseButtonEventArgs e)
        {
            if (_activeTouchDeviceId.HasValue) return;
            if (!_isMoving) return;
            MoveSurface.ReleaseMouseCapture();
            _isMoving = false;
            _isMouseInteracting = false;
            InteractionEnded?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }

        private double AngleFromCenter(Point p)
        {
            double dx = p.X - _rotationCenterCanvas.X;
            double dy = p.Y - _rotationCenterCanvas.Y;
            return Math.Atan2(dy, dx) * 180.0 / Math.PI;
        }
    }
}
