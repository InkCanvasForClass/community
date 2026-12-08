using System;

namespace Ink_Canvas.Ink
{
    /// <summary>
    /// 调试用：强制替换 raw 触点换算后的宽/高（DIP）。
    /// 由置顶调试窗写入，RawInput 栈在 TryConvertRawContact 末尾读取。
    /// </summary>
    public static class RawSizeOverride
    {
        public static bool Enabled { get; set; }
        public static double Width { get; set; }
        public static double Height { get; set; }

        public static bool TryApply(ref double width, ref double height)
        {
            if (!Enabled) return false;
            if (!(Width > 0) || !double.IsFinite(Width)) return false;
            if (!(Height > 0) || !double.IsFinite(Height)) return false;
            width = Width;
            height = Height;
            return true;
        }
    }
}
