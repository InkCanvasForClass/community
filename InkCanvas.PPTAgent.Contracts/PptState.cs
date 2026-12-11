namespace InkCanvasPPTAgent.Contracts
{
    public sealed class PPTState
    {
        public int SlideIndex { get; set; }
        // 可选 JSON 字段；旧加载项缺省时由 ICC 按位置绑定。
        public int? SlideId { get; set; }
        public int[] SlideIds { get; set; }
        public int TotalSlides { get; set; }
        public bool IsRunning { get; set; }
        // 旧加载项省略时为 0，ICC 保留手动展开。
        public int SlideShowWindowHandle { get; set; }
        public string PresentationName { get; set; }
        public string PresentationFullName { get; set; }
        public bool HasHiddenSlides { get; set; }
        public bool HasAutoPlayTimings { get; set; }
    }
}
