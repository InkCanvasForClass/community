using System;

namespace Ink_Canvas.Helpers
{
    /// <summary>沿工具栏排布轴计算换边；所有距离均为已经缩放的屏幕 DIP。</summary>
    internal static class FloatingBarEdgeGeometry
    {
        private const double FlipHysteresis = 20;

        public static bool ChooseHeadAtEnd(double head, double extent, double headExtent, double screenExtent,
            bool headAtEnd, bool preferEnd, bool flipBackWhenSpaceSufficient = false)
        {
            double tools = Math.Max(0, extent - headExtent);
            if (tools == 0) return headAtEnd;

            double before = head;
            double after = screenExtent - head - headExtent;
            double current = headAtEnd ? before : after;
            double opposite = headAtEnd ? after : before;

            if (current < tools)
            {
                // 两边都放不下时，除非另一侧明显更宽，否则保持原方向，避免来回跳。
                return opposite >= tools || opposite > current + FlipHysteresis ? !headAtEnd : headAtEnd;
            }

            // 当前一侧放得下：仅开启「空间充足时自动翻回」且预设方向留足余量时才翻回，否则保持当前方向。
            return flipBackWhenSpaceSufficient && headAtEnd != preferEnd && opposite >= tools + FlipHysteresis
                ? preferEnd
                : headAtEnd;
        }

        public static double OriginForHead(double head, double extent, double headExtent, double screenExtent,
            bool headAtEnd)
        {
            double offset = headAtEnd ? Math.Max(0, extent - headExtent) : 0;
            // 整条比屏幕还长时无法两端都留在屏内，优先保住可拖动的把手。
            if (extent > screenExtent)
                return Math.Clamp(head, 0, Math.Max(0, screenExtent - headExtent)) - offset;

            return Math.Clamp(head - offset, 0, screenExtent - extent);
        }
    }
}
