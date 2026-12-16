using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    internal sealed class BoardAddNewPageToolItem : BoardToolbarImageButtonItemBase
    {
        public override string Id => "board.addNewPage";
        public override string LocalizationKey => "Board_NewPage";
        public override string Description => "新增页面";
        public override ButtonPosition DefaultPosition => ButtonPosition.Single;

        public override string IconGeometry => ToolbarSvgIcons.Current("new-page");

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
            => host.AddWhiteboardPage();

        protected override void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view)
            => host.RegisterView(Id, view);
    }
}
