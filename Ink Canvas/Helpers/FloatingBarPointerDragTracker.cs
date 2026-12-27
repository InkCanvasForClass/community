using System;
using System.Windows;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 浮动工具栏拖动把手的绝对屏幕坐标输入源。
    /// <para>
    /// WPF 在禁用 <c>EnablePointerSupport</c> 时走旧版 WISP（wisptis/PenIMC）触摸栈：
    /// 数据包在后台线程里按历史窗口位置换算为窗口客户区相对坐标，回到 UI 线程后再用此刻的
    /// <c>ClientToScreen</c> 还原屏幕坐标。拖动窗口本身移动时，这会把窗口位移二次计入坐标，
    /// 形成延迟正反馈振荡（严重抖动、快速划过时像弹簧一样过冲）。
    /// 直接使用 Win8+ <c>WM_POINTER*</c> 或 Win7 <c>RawInput</c> 的绝对物理屏幕像素可彻底切断该闭环。
    /// </para>
    /// </summary>
    internal enum FloatingBarDirectDragSource
    {
        None = 0,
        Win32Pointer = 1,
        RawInput = 2
    }

    /// <summary>
    /// 绝对屏幕像素拖动会话状态机：管理点击/拖动阈值、起点锚定、抬手最终落位以及
    /// 并发 WISP 触摸与提升鼠标的精确去重。
    /// </summary>
    internal sealed class FloatingBarPointerDragTracker
    {
        internal const long SuppressionWindowMs = 500;
        private const int RawZeroFallbackThresholdPx = 32;

        private bool _active;
        private bool _dragStarted;
        private FloatingBarDirectDragSource _source;
        private long _contactId = -1;
        private Point _downScreenPx;
        private Point _downOwnerDip;
        private Point _lastScreenPx;
        private Point _lastOwnerDip;
        private long _suppressPromotedMouseUntil;
        private long _suppressWpfTouchUntil;
        private int _suppressedWpfTouchDeviceId = -1;

        internal bool IsActive => _active;
        internal bool IsDragStarted => _dragStarted;
        internal FloatingBarDirectDragSource Source => _source;
        internal long ContactId => _contactId;
        internal Point DownScreenPx => _downScreenPx;
        internal Point DownOwnerDip => _downOwnerDip;
        internal Point LastScreenPx => _lastScreenPx;
        internal Point LastOwnerDip => _lastOwnerDip;
        internal int SuppressedWpfTouchDeviceId => _suppressedWpfTouchDeviceId;

        internal bool TryBegin(
            FloatingBarDirectDragSource source,
            long contactId,
            Point screenPx,
            Point ownerDip,
            long nowTick)
        {
            if (source == FloatingBarDirectDragSource.None || _active)
                return false;

            _active = true;
            _dragStarted = false;
            _source = source;
            _contactId = contactId;
            _downScreenPx = screenPx;
            _downOwnerDip = ownerDip;
            _lastScreenPx = screenPx;
            _lastOwnerDip = ownerDip;
            _suppressedWpfTouchDeviceId = -1;
            ExtendSuppression(nowTick);
            return true;
        }

        internal bool TryUpdate(
            FloatingBarDirectDragSource source,
            long contactId,
            Point screenPx,
            Point ownerDip,
            double minHorizontalDragDip,
            double minVerticalDragDip,
            long nowTick,
            out bool startedNow,
            out Point beginOwnerDip,
            out Point beginScreenPx,
            out bool shouldMove)
        {
            startedNow = false;
            beginOwnerDip = default;
            beginScreenPx = default;
            shouldMove = false;

            if (!_active || _source != source || _contactId != contactId)
                return false;

            ExtendSuppression(nowTick);

            if (!_dragStarted)
            {
                if (!ExceedsDragThreshold(_downOwnerDip, ownerDip, minHorizontalDragDip, minVerticalDragDip))
                    return true;

                _dragStarted = true;
                startedNow = true;
                beginOwnerDip = _downOwnerDip;
                beginScreenPx = _downScreenPx;
            }

            _lastScreenPx = screenPx;
            _lastOwnerDip = ownerDip;
            shouldMove = true;
            return true;
        }

        internal bool TryEnd(
            FloatingBarDirectDragSource source,
            long contactId,
            Point? screenPx,
            Point? ownerDip,
            bool canceled,
            long nowTick,
            out bool wasDragStarted,
            out Point finalOwnerDip,
            out Point finalScreenPx)
        {
            wasDragStarted = false;
            finalOwnerDip = default;
            finalScreenPx = default;

            if (!_active || _source != source || _contactId != contactId)
                return false;

            wasDragStarted = _dragStarted;
            finalScreenPx = screenPx ?? _lastScreenPx;
            finalOwnerDip = ownerDip ?? _lastOwnerDip;

            ClearActiveSession(nowTick);
            return true;
        }

        internal bool Cancel(long nowTick, out bool wasDragStarted)
        {
            wasDragStarted = false;
            if (!_active) return false;

            wasDragStarted = _dragStarted;
            ClearActiveSession(nowTick);
            return true;
        }

        internal bool ShouldSuppressWpfTouchDown(long nowTick)
            => _active || nowTick < _suppressWpfTouchUntil;

        internal void MarkSuppressedWpfTouchDevice(int touchDeviceId)
        {
            _suppressedWpfTouchDeviceId = touchDeviceId;
        }

        internal bool ConsumeSuppressedWpfTouchMoveOrUp(int touchDeviceId, bool isUp)
        {
            if (_suppressedWpfTouchDeviceId < 0 || touchDeviceId != _suppressedWpfTouchDeviceId)
                return false;

            if (isUp)
                _suppressedWpfTouchDeviceId = -1;
            return true;
        }

        internal bool ShouldSuppressPromotedMouse(long nowTick)
            => _active || nowTick < _suppressPromotedMouseUntil;

        internal static bool ExceedsDragThreshold(
            Point startOwnerDip,
            Point currentOwnerDip,
            double minHorizontalDragDip,
            double minVerticalDragDip)
        {
            return Math.Abs(currentOwnerDip.X - startOwnerDip.X) >= minHorizontalDragDip
                || Math.Abs(currentOwnerDip.Y - startOwnerDip.Y) >= minVerticalDragDip;
        }

        /// <summary>
        /// 解析 <c>WM_POINTER*</c> 的绝对屏幕物理像素：优先使用未预测的原始硬件坐标
        /// <c>ptPixelLocationRaw</c>（消除系统触摸预测在急停时带来的过冲），仅在原始坐标无效时回退。
        /// </summary>
        internal static Point ResolvePointerScreenPoint(
            int rawX,
            int rawY,
            int predictedX,
            int predictedY,
            IntPtr lParam,
            bool hasPointerInfo)
        {
            if (hasPointerInfo)
            {
                bool rawLooksMissing = rawX == 0 && rawY == 0
                    && (Math.Abs(predictedX) > RawZeroFallbackThresholdPx
                        || Math.Abs(predictedY) > RawZeroFallbackThresholdPx);
                return rawLooksMissing
                    ? new Point(predictedX, predictedY)
                    : new Point(rawX, rawY);
            }

            return ExtractLParamScreenPoint(lParam);
        }

        internal static Point ExtractLParamScreenPoint(IntPtr lParam)
        {
            long packed = lParam.ToInt64();
            int x = unchecked((short)(packed & 0xFFFF));
            int y = unchecked((short)((packed >> 16) & 0xFFFF));
            return new Point(x, y);
        }

        private void ExtendSuppression(long nowTick)
        {
            long until = nowTick + SuppressionWindowMs;
            if (until > _suppressPromotedMouseUntil) _suppressPromotedMouseUntil = until;
            if (until > _suppressWpfTouchUntil) _suppressWpfTouchUntil = until;
        }

        private void ClearActiveSession(long nowTick)
        {
            _active = false;
            _dragStarted = false;
            _source = FloatingBarDirectDragSource.None;
            _contactId = -1;
            ExtendSuppression(nowTick);
        }
    }
}
