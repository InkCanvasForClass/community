using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Ink_Canvas.Ink
{
    /// <summary>RawInput 栈每帧换算成 DIP 后的单个接触尺寸。</summary>
    public readonly struct RawTouchCalibrationContact
    {
        public RawTouchCalibrationContact(double width, double height, double pressure, bool down)
        {
            Width = width;
            Height = height;
            Pressure = pressure;
            Down = down;
        }

        public double Width { get; }
        public double Height { get; }
        public double Pressure { get; }
        public bool Down { get; }
    }

    /// <summary>
    /// 把 RawInput 栈的接触尺寸送到触摸校准页。校准页未打开时没有订阅者，
    /// raw 栈发布前用 <see cref="HasSubscribers"/> 直接跳过，不产生额外开销。
    /// </summary>
    public static class RawTouchCalibrationBridge
    {
        public static event Action<IReadOnlyList<RawTouchCalibrationContact>> FrameReceived;

        public static bool HasSubscribers => FrameReceived != null;

        public static void Publish(IReadOnlyList<RawTouchCalibrationContact> contacts)
        {
            var handler = FrameReceived;
            if (handler == null) return;
            try
            {
                handler(contacts);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }
    }
}
