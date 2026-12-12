using System;

namespace Ink_Canvas.PalmEraserPreview
{
    /// <summary>
    /// 主窗口 RawInput 帧到手掌擦预览页的桥。
    /// 只有预览窗打开时才发布，平时没有订阅者、不产生额外分配。
    /// </summary>
    public static class PalmEraserPreviewBridge
    {
        public static event Action<TouchSample> Sample;

        public static bool HasSubscribers => Sample != null;

        public static void Publish(TouchSample sample)
        {
            if (sample == null) return;
            Sample?.Invoke(sample);
        }
    }
}
