using System.Windows.Input;

namespace Ink_Canvas.Controls.Toolbar.BoardToolbar.Items
{
    internal sealed class BoardBackgroundColorToolItem : BoardToolbarImageButtonItemBase
    {
        public override string Id => "board.backgroundColor";
        public override string LocalizationKey => "Board_Background";
        public override string Description => "背景颜色";
        public override ButtonPosition DefaultPosition => ButtonPosition.Last;

        public override string IconGeometry => ToolbarSvgIcons.Current("background-color");

        protected override void OnClick(IBoardToolbarHost host, object sender, MouseButtonEventArgs e)
            => host.ChangeBackgroundColor();

        protected override void AfterBuild(IBoardToolbarHost host, BoardToolbarButton view)
            => host.RegisterView(Id, view);
    }
}
