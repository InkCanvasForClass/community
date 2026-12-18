using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    internal sealed class BoardNextPageToolItem : BoardToolbarImageButtonItemBase
    {
        public override string Id => "board.nextPage";
        public override string LocalizationKey => "Board_NextPage";
        public override string Description => "下一页";
        public override ButtonPosition DefaultPosition => ButtonPosition.Last;

        public override string IconGeometry => ToolbarSvgIcons.Current("next-page");

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
            => host.SwitchToNextPage();

        protected override void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view)
            => host.RegisterView(Id, view);
    }
}
