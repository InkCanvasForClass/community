using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    internal sealed class BoardPreviousPageToolItem : BoardToolbarImageButtonItemBase
    {
        public override string Id => "board.previousPage";
        public override string LocalizationKey => "Board_PreviousPage";
        public override string Description => "上一页";
        public override ButtonPosition DefaultPosition => ButtonPosition.First;

        public override string IconGeometry => ToolbarSvgIcons.Current("previous-page");

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
            => host.SwitchToPreviousPage();

        protected override void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view)
            => host.RegisterView(Id, view);
    }
}
