using System.Windows;
using System.Windows.Media;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 独立墨水线程渲染结果的宿主元素。
    /// HostVisual 必须挂在主窗口视觉树里才能参与 DWM 合成，这个元素就是它的挂载点；
    /// 它的坐标系与 inkCanvas 完全重合，所以墨迹可以直接用画布坐标绘制。
    /// </summary>
    public class InkHostElement : FrameworkElement
    {
        private readonly HostVisual _hostVisual = new HostVisual();

        public InkHostElement()
        {
            // HostVisual 是 Visual 而不是 UIElement，必须用 AddVisualChild 登记到渲染子列表；
            // 只重写 GetVisualChild/VisualChildrenCount 只够布局枚举，渲染树里没有它，
            // 墨水线程画出来的内容就永远不会合成（表现为实时墨迹要抬笔后才出现）。
            AddVisualChild(_hostVisual);
            IsHitTestVisible = false;
            CacheMode = null;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality);
            RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
            RenderOptions.SetCachingHint(this, CachingHint.Unspecified);
            Loaded += OnLoaded;
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _hostVisual;

        protected override void OnVisualParentChanged(DependencyObject oldParent)
        {
            base.OnVisualParentChanged(oldParent);
            // 只在窗口已经建立 PresentationSource（HWND 就绪）后再挂接独立 VisualTarget，
            // 避免 InitializeComponent 阶段抢跑启动墨水线程并与主窗口创建竞争超时。
            if (VisualParent != null && PresentationSource.FromVisual(this) != null)
                EnsureRenderThread();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            EnsureRenderThread();
        }

        /// <summary>
        /// 设置里打开「多线程墨迹渲染」后立即启动墨水线程，不需要重启。
        /// 不做一次性锁存：若上一次启动失败/超时，用户再次打开开关时允许重试。
        /// </summary>
        public void StartRenderThread()
        {
            if (InkLiveRender.IsReady) return;
            if (!InkLiveRender.Enabled) return;
            InkLiveRender.EnsureStarted(_hostVisual, forceRetry: true);
        }

        private void EnsureRenderThread()
        {
            if (!InkLiveRender.Enabled) return;
            StartRenderThread();
        }
    }
}
