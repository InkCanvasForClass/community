using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    /// <summary>
    /// 视频展台开关：白板内点击进入视频展台；展台内固定显示「回到白板」，点击返回白板并保留展台状态。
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
            host.Window.HandleVideoBoothToolbarClick();
            UpdateState(sender as BoardToolbarButton, host.Window);
        }

        protected override void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view)
        {
            base.AfterBuild(host, view);
            UpdateState(view, host.Window);
            view.Loaded += (s, e) => UpdateState(view, host.Window);
        }

        /// <summary>展台组件不再使用选中高光，仅同步当前模式对应文案。</summary>
        internal static void UpdateState(BoardToolbarButton view, MainWindow window)
        {
            if (view == null || window == null) return;
            SetActiveAppearance(view, false);
            view.Label = window.GetVideoBoothToolbarLabel();
        }
    }
}
