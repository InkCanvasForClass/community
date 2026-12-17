using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    /// <summary>
    /// 视频展台开关：点击进入/退出视频展台；展台内按进入来源显示「返回白板」或「最小化」。
    /// </summary>
    internal sealed class BoardVideoBoothToolItem : BoardBoothSvgIconItemBase
    {
        public override string Id => "board.videoBooth";
        public override string LocalizationKey => "Board_VideoBooth";
        public override string Description => "视频展台";
        public override ButtonPosition DefaultPosition => ButtonPosition.Single;

        protected override string IconName => "video-booth";

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
        {
            // 未开启：进入展台；已开启：从白板进入的返回白板（保留照片），其他入口进入的最小化到任务栏
            host.Window.HandleVideoBoothToolbarClick();
            UpdateState(sender as BoardToolbarButton, host.Window);
        }

        protected override void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view)
        {
            base.AfterBuild(host, view);
            UpdateState(view, host.Window);
            view.Loaded += (s, e) => UpdateState(view, host.Window);
        }

        /// <summary>展台组件不再使用选中高光，仅同步进入来源对应的文案。</summary>
        internal static void UpdateState(BoardToolbarButton view, MainWindow window)
        {
            if (view == null || window == null) return;
            SetActiveAppearance(view, false);
            // 展台内动态文案：返回白板 / 最小化；白板内保持「视频展台」
            view.Label = window.GetVideoBoothToolbarLabel();
        }
    }
}
