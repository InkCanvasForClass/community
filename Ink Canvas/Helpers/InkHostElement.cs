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
        private bool _startRequested;

        public InkHostElement()
        {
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
            if (VisualParent != null) EnsureRenderThread();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            EnsureRenderThread();
        }

        /// <summary>设置里打开「多线程墨迹渲染」后立即启动墨水线程，不需要重启。</summary>
        public void StartRenderThread()
        {
            if (_startRequested) return;
            if (!InkLiveRender.Enabled) return;
            _startRequested = true;
            InkLiveRender.EnsureStarted(_hostVisual);
        }

        private void EnsureRenderThread()
        {
            if (!InkLiveRender.Enabled) return;
            StartRenderThread();
        }
    }
}
